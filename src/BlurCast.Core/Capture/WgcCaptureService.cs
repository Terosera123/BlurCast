using System.Diagnostics;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;
using SharpDX.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace BlurCast.Core.Capture;

/// <summary>
/// Windows Graphics Capture based desktop capture. Frames are received on a free-threaded WGC
/// worker, copied into one stable GPU texture, and announced via FrameReady. No CPU readback is
/// performed during normal streaming.
/// </summary>
public sealed class WgcCaptureService : IDisposable
{
    private readonly GpuContext _gpu;
    private readonly MonitorDescriptor _monitor;
    private readonly CaptureOptions _options;
    private readonly object _copyLock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private Texture2D? _frameCache;
    private long _lastFrameTimestamp;
    private long _minFrameIntervalTicks;
    private long _fpsWindowStartTicks;
    private int _fpsWindowCount;
    private double _captureFps;
    private long _framesCaptured;
    private long _framesDropped;
    private long _generation;
    private long _lastFrameUtcTicks;
    private bool _running;
    private bool _faulted;
    private bool _disposed;
    private int _sizeChangeReported;

    public WgcCaptureService(GpuContext gpu, MonitorDescriptor monitor, CaptureOptions options)
    {
        _gpu = gpu;
        _monitor = monitor;
        _options = options;
        _minFrameIntervalTicks = (long)(Stopwatch.Frequency / (double)Math.Clamp(options.TargetFps, 1, 240)) * 9 / 10;
    }

    public MonitorDescriptor Monitor => _monitor;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsRunning => _running;
    public long FramesCaptured => Interlocked.Read(ref _framesCaptured);
    public long FramesDropped => Interlocked.Read(ref _framesDropped);
    public double CaptureFps => Volatile.Read(ref _captureFps);
    public long Generation => Interlocked.Read(ref _generation);
    public DateTime? LastFrameUtc => _lastFrameUtcTicks == 0 ? null : new DateTime(Interlocked.Read(ref _lastFrameUtcTicks), DateTimeKind.Utc);
    public TimeSpan LastFrameAge => LastFrameUtc is { } t ? DateTime.UtcNow - t : TimeSpan.MaxValue;
    public Texture2D? FrameTexture => _frameCache;

    public event EventHandler? FrameReady;
    public event EventHandler<CaptureErrorEventArgs>? Error;
    public event EventHandler<CaptureSizeChangedEventArgs>? SizeChanged;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running) return;
        if (!WgcInterop.IsSupported())
            throw new PlatformNotSupportedException("Windows Graphics Capture is not supported on this Windows version.");

        _gpu.ThrowIfDeviceRemoved();
        _winrtDevice = WgcInterop.CreateWinRtDevice(_gpu);
        _item = WgcInterop.CreateItemForMonitor(_monitor.Handle);
        Width = _item.Size.Width;
        Height = _item.Size.Height;
        if (Width <= 0 || Height <= 0)
            throw new InvalidOperationException("The selected display reported an invalid capture size.");

        if (_frameCache is null ||
            _frameCache.Description.Width != Width ||
            _frameCache.Description.Height != Height)
        {
            lock (_copyLock)
            {
                _frameCache?.Dispose();
                _frameCache = new Texture2D(_gpu.Device, new Texture2DDescription
                {
                    Width = Width,
                    Height = Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                    SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource,
                    CpuAccessFlags = CpuAccessFlags.None,
                    OptionFlags = ResourceOptionFlags.None
                });
            }
        }

        _item.Closed += OnItemClosed;
        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _item.Size);
        _framePool.FrameArrived += OnFrameArrived;
        _session = _framePool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = _options.CaptureCursor;
        _session.StartCapture();

        _running = true;
        _faulted = false;
        _sizeChangeReported = 0;
        _fpsWindowStartTicks = Stopwatch.GetTimestamp();
        _fpsWindowCount = 0;
        _captureFps = 0;
        _lastFrameTimestamp = 0;
        _lastFrameUtcTicks = 0;
        AppLog.Info($"Capture started: {_monitor.DeviceName} '{_monitor.DisplayName}', {Width}x{Height}, target {_options.TargetFps} fps, cursor={_options.CaptureCursor}.");
    }

    public void Stop()
    {
        ReleaseSession();
        lock (_copyLock)
        {
            _frameCache?.Dispose();
            _frameCache = null;
        }
        Width = 0;
        Height = 0;
        _captureFps = 0;
        AppLog.Info("Capture stopped; WGC session, frame pool and frame texture released.");
    }

    /// <summary>
    /// Stops WGC delivery but deliberately keeps the last frame texture so PAUSED can display the
    /// frozen frame without any ongoing capture. Start() reuses the texture when the size matches.
    /// </summary>
    public void PauseSession()
    {
        ReleaseSession();
        _captureFps = 0;
        AppLog.Info("Capture paused; WGC session released, last frame retained.");
    }

    private void ReleaseSession()
    {
        _running = false;
        try
        {
            if (_item is not null) _item.Closed -= OnItemClosed;
            if (_framePool is not null) _framePool.FrameArrived -= OnFrameArrived;
            _session?.Dispose();
            _session = null;
            _framePool?.Dispose();
            _framePool = null;
            // GraphicsCaptureItem's projection has no public Dispose; closing the pool/session releases it.
            _item = null;
            _winrtDevice?.Dispose();
            _winrtDevice = null;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Capture session cleanup warning: {ex.Message}");
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (!_running || _faulted) return;
        Direct3D11CaptureFrame? frame = null;
        try
        {
            frame = sender.TryGetNextFrame();
            if (frame is null) return;

            if (!_running) return;

            var content = frame.ContentSize;
            if ((content.Width != Width || content.Height != Height) && Interlocked.Exchange(ref _sizeChangeReported, 1) == 0)
            {
                AppLog.Warn($"Capture size changed from {Width}x{Height} to {content.Width}x{content.Height}.");
                SizeChanged?.Invoke(this, new CaptureSizeChangedEventArgs(content.Width, content.Height));
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastFrameTimestamp != 0 && now - _lastFrameTimestamp < _minFrameIntervalTicks)
            {
                Interlocked.Increment(ref _framesDropped);
                return;
            }
            _lastFrameTimestamp = now;

            using var surface = frame.Surface;
            if (surface is null) return;
            using var texture = WgcInterop.GetFrameTexture(surface);
            AppLog.Debug($"WGC frame {texture.Description.Width}x{texture.Description.Height} fmt={texture.Description.Format}.");

            lock (_copyLock)
            {
                if (!_running || _frameCache is null) return;
                _gpu.Context.CopyResource(_frameCache, texture);
            }

            Interlocked.Increment(ref _framesCaptured);
            Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _lastFrameUtcTicks, DateTime.UtcNow.Ticks);
            _fpsWindowCount++;
            var sinceWindow = now - _fpsWindowStartTicks;
            if (sinceWindow >= Stopwatch.Frequency / 2)
            {
                var fps = _fpsWindowCount * (double)Stopwatch.Frequency / sinceWindow;
                Volatile.Write(ref _captureFps, Math.Round(fps, 1));
                _fpsWindowCount = 0;
                _fpsWindowStartTicks = now;
            }

            FrameReady?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Fail("Capture frame processing failed.", ex);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        if (!_running) return;
        Fail("The captured display was disconnected or capture was closed by Windows.", null, recoverable: true);
    }

    private void Fail(string message, Exception? exception, bool recoverable = true)
    {
        if (_faulted) return;
        _faulted = true;
        AppLog.Error(message, exception);
        try { Error?.Invoke(this, new CaptureErrorEventArgs(message, exception, recoverable)); }
        catch (Exception ex) { AppLog.Error("Capture error handler threw.", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}








