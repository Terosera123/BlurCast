using System.Diagnostics;
using System.Runtime.InteropServices;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using ShaderResourceView = SharpDX.Direct3D11.ShaderResourceView;
using Device11 = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Resource = SharpDX.DXGI.Resource;
using ResourceUsage = SharpDX.Direct3D11.ResourceUsage;
using ResultCode = SharpDX.DXGI.ResultCode;

namespace BlurCast.Core.Capture;

/// <summary>
/// Real desktop capture with a Windows Graphics Capture primary path and two fallbacks:
///
/// * Windows Graphics Capture — free-threaded WGC frame pool; each frame is drawn by a shader
///   into a stable GPU texture (CopyResource from shared WGC frames caused a driver TDR on the
///   tested NVIDIA/HDR machine).
/// * DXGI Desktop Duplication — used when WGC is unavailable; black frames automatically switch
///   to the GDI path.
/// * GDI BitBlt compatibility path — used on HDR/advanced-color outputs and problematic drivers.
///   The desktop is captured into a DIB and uploaded to a dynamic D3D11 texture; GPU blur remains
///   unchanged.
///
/// A separate background thread owns capture so the WPF UI thread never blocks. No screen data
/// leaves the machine.
/// </summary>
public sealed class CaptureService : IDisposable
{
    private readonly GpuContext _gpu;
    private readonly MonitorDescriptor _monitor;
    private readonly CaptureOptions _options;
    private readonly object _lifecycleLock = new();
    private readonly object _copyLock = new();

    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private ManualResetEventSlim? _ready;
    private Exception? _startupError;
    private Texture2D? _frameCache;
    private bool _frameCacheDynamic;
    private bool _frameCacheRenderTarget;
    private bool _running;
    private bool _disposed;
    private long _framesCaptured;
    private long _framesDropped;
    private long _generation;
    private long _lastFrameUtcTicks;
    private long _fpsWindowStartTicks;
    private int _fpsWindowCount;
    private double _captureFps;
    private int _width;
    private int _height;
    private long _lastAcceptedTimestamp;
    private readonly long _minFrameIntervalTicks;
    private string _activeEngine = "None";
    private GpuBlitter? _wgcBlitter;
    private IDirect3DDevice? _wgcDevice;
    private GraphicsCaptureItem? _wgcItem;
    private Direct3D11CaptureFramePool? _wgcPool;
    private GraphicsCaptureSession? _wgcSession;

    public CaptureService(GpuContext gpu, MonitorDescriptor monitor, CaptureOptions options)
    {
        _gpu = gpu;
        _monitor = monitor;
        _options = options;
        _minFrameIntervalTicks = (long)(Stopwatch.Frequency / (double)Math.Clamp(options.TargetFps, 1, 240)) * 9 / 10;
    }

    public MonitorDescriptor Monitor => _monitor;
    public int Width => Volatile.Read(ref _width);
    public int Height => Volatile.Read(ref _height);
    public string ActiveEngine => _activeEngine;
    public bool IsRunning => _running;
    public long FramesCaptured => Interlocked.Read(ref _framesCaptured);
    public long FramesDropped => Interlocked.Read(ref _framesDropped);
    public double CaptureFps => Volatile.Read(ref _captureFps);
    public long Generation => Interlocked.Read(ref _generation);
    public DateTime? LastFrameUtc => Interlocked.Read(ref _lastFrameUtcTicks) is var ticks && ticks == 0
        ? null
        : new DateTime(ticks, DateTimeKind.Utc);
    public TimeSpan LastFrameAge => LastFrameUtc is { } t ? DateTime.UtcNow - t : TimeSpan.MaxValue;
    public Texture2D? FrameTexture => _frameCache;

    public event EventHandler? FrameReady;
    public event EventHandler<CaptureErrorEventArgs>? Error;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_lifecycleLock)
        {
            if (_running) return;
            _startupError = null;
            _ready = new ManualResetEventSlim(false);
            _cts = new CancellationTokenSource();
            _running = true;
            _lastAcceptedTimestamp = 0;
            _fpsWindowStartTicks = Stopwatch.GetTimestamp();
            _fpsWindowCount = 0;
            _captureFps = 0;
            _lastFrameUtcTicks = 0;
            var token = _cts.Token;
            var ready = _ready;
            _thread = new Thread(() => CaptureLoop(token, ready))
            {
                IsBackground = true,
                Name = "BlurCast Capture",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }

        var readyEvent = _ready;
        if (readyEvent is null || !readyEvent.Wait(TimeSpan.FromSeconds(10)))
        {
            Stop();
            throw new TimeoutException("The desktop capture thread did not initialize in time.");
        }
        if (_startupError is { } error)
        {
            Stop();
            throw new InvalidOperationException("Desktop capture could not start.", error);
        }
        AppLog.Info($"Capture started: {_monitor.DeviceName}, {Width}x{Height}, engine={_activeEngine}, target {_options.TargetFps} fps.");
    }

    private void CaptureLoop(CancellationToken token, ManualResetEventSlim ready)
    {
        var announcedReady = false;
        try
        {
            if (_options.Engine is CaptureEngine.Auto or CaptureEngine.Wgc)
            {
                if (!WgcInterop.IsSupported())
                {
                    if (_options.Engine == CaptureEngine.Wgc)
                        throw new PlatformNotSupportedException("Windows Graphics Capture is not supported on this Windows version.");
                    AppLog.Warn("Windows Graphics Capture is not supported; falling back to Direct3D capture.");
                }
                else
                {
                    try
                    {
                        RunWgcLoop(token, ready);
                        return;
                    }
                    catch (Exception ex) when (_options.Engine == CaptureEngine.Auto)
                    {
                        AppLog.Warn($"Windows Graphics Capture failed to initialize ({ex.Message}); falling back to DXGI/GDI.");
                    }
                }
            }
            DxgiResources? dxgi = null;
            var useGdi = _options.Engine == CaptureEngine.Gdi;
            PixelRect gdiBounds = _monitor.Bounds;

            if (!useGdi)
            {
                try
                {
                    dxgi = OpenDxgi(out var dxgiBounds, out var reason);
                    gdiBounds = dxgiBounds;
                    if (dxgi is null)
                    {
                        if (_options.Engine == CaptureEngine.DesktopDuplication)
                            throw new InvalidOperationException(reason ?? "DXGI Desktop Duplication is unavailable.");
                        AppLog.Warn($"{reason} Falling back to the GDI capture engine.");
                        useGdi = true;
                    }
                }
                catch (Exception ex) when (_options.Engine == CaptureEngine.Auto)
                {
                    AppLog.Warn($"Desktop Duplication unavailable ({ex.Message}); falling back to GDI.");
                    useGdi = true;
                }
            }

            if (!useGdi && dxgi is not null)
            {
                var width = dxgi.Width;
                var height = dxgi.Height;
                EnsureFrameCache(width, height, dynamic: false);
                Volatile.Write(ref _width, width);
                Volatile.Write(ref _height, height);
                _activeEngine = "DXGI Desktop Duplication";
                announcedReady = true;
                ready.Set();
                var fallbackToGdi = false;
                try
                {
                    fallbackToGdi = RunDxgiLoop(token, dxgi);
                }
                finally
                {
                    dxgi.Dispose();
                }
                if (!fallbackToGdi || token.IsCancellationRequested) return;
                EnsureFrameCache(gdiBounds.Width, gdiBounds.Height, dynamic: true);
                _activeEngine = "GDI BitBlt (DXGI black-frame fallback)";
                AppLog.Warn($"Capture engine switched to {_activeEngine} at {gdiBounds.Width}x{gdiBounds.Height}.");
                RunGdiLoop(token, gdiBounds);
                return;
            }

            if (gdiBounds.Width <= 0 || gdiBounds.Height <= 0)
                throw new InvalidOperationException("The selected display has invalid bounds for GDI capture.");
            EnsureFrameCache(gdiBounds.Width, gdiBounds.Height, dynamic: true);
            Volatile.Write(ref _width, gdiBounds.Width);
            Volatile.Write(ref _height, gdiBounds.Height);
            _activeEngine = "GDI BitBlt (HDR-compatible)";
            announcedReady = true;
            ready.Set();
            RunGdiLoop(token, gdiBounds);
        }
        catch (Exception ex)
        {
            if (!announcedReady)
            {
                _startupError = ex;
                ready.Set();
            }
            else if (!token.IsCancellationRequested)
            {
                _running = false;
                var recoverable = ex is CaptureAccessLostException or SharpDXException;
                var message = ex is CaptureAccessLostException
                    ? ex.Message
                    : "Desktop capture failed. Check the display and try again.";
                AppLog.Error(message, ex);
                try { Error?.Invoke(this, new CaptureErrorEventArgs(message, ex, recoverable)); }
                catch (Exception handlerEx) { AppLog.Error("Capture error handler failed.", handlerEx); }
            }
        }
        finally
        {
            _running = false;
            ready.Set();
            AppLog.Info($"Capture thread exited (engine={_activeEngine}).");
        }
    }

    private void RunWgcLoop(CancellationToken token, ManualResetEventSlim ready)
    {
        var readyAnnounced = false;
        try
        {
            _wgcDevice = WgcInterop.CreateWinRtDevice(_gpu);
            _wgcItem = WgcInterop.CreateItemForMonitor(_monitor.Handle);
            var width = _wgcItem.Size.Width;
            var height = _wgcItem.Size.Height;
            if (width <= 0 || height <= 0)
                throw new InvalidOperationException("WGC reported an invalid capture size.");

            EnsureFrameCache(width, height, dynamic: false, renderTarget: true);
            Volatile.Write(ref _width, width);
            Volatile.Write(ref _height, height);
            _activeEngine = "Windows Graphics Capture";
            _wgcBlitter = new GpuBlitter(_gpu);
            _wgcPool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _wgcDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                4,
                _wgcItem.Size);
            _wgcPool.FrameArrived += OnWgcFrameArrived;
            _wgcItem.Closed += OnWgcItemClosed;
            _wgcSession = _wgcPool.CreateCaptureSession(_wgcItem);
            _wgcSession.IsCursorCaptureEnabled = _options.CaptureCursor;
            _wgcSession.StartCapture();
            readyAnnounced = true;
            ready.Set();
            AppLog.Info($"WGC capture started: {_monitor.DeviceName}, {width}x{height}, target {_options.TargetFps} fps, cursor={_options.CaptureCursor}.");

            while (!token.IsCancellationRequested)
                Thread.Sleep(25);
        }
        catch (Exception ex)
        {
            if (!readyAnnounced)
                throw new InvalidOperationException("Windows Graphics Capture initialization failed.", ex);
            FailWgc("Windows Graphics Capture stopped unexpectedly.", ex);
        }
        finally
        {
            _running = false;
            if (_wgcPool is not null) _wgcPool.FrameArrived -= OnWgcFrameArrived;
            if (_wgcItem is not null) _wgcItem.Closed -= OnWgcItemClosed;
            try { _wgcSession?.Dispose(); } catch { /* ignore */ }
            _wgcSession = null;
            try { _wgcPool?.Dispose(); } catch { /* ignore */ }
            _wgcPool = null;
            _wgcItem = null;
            _wgcBlitter?.Dispose();
            _wgcBlitter = null;
            try { _wgcDevice?.Dispose(); } catch { /* ignore */ }
            _wgcDevice = null;
            AppLog.Info("WGC capture session released.");
        }
    }

    private void OnWgcFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (!_running) return;
        Direct3D11CaptureFrame? frame = null;
        try
        {
            frame = sender.TryGetNextFrame();
            if (frame is null) return;
            var content = frame.ContentSize;
            if (content.Width != Width || content.Height != Height)
            {
                FailWgc("The captured display changed size. Restart the stream.", null);
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_lastAcceptedTimestamp != 0 && now - _lastAcceptedTimestamp < _minFrameIntervalTicks)
            {
                Interlocked.Increment(ref _framesDropped);
                return;
            }
            _lastAcceptedTimestamp = now;

            using var surface = frame.Surface;
            var texture = WgcInterop.GetFrameTexture(surface);
            ShaderResourceView? view = null;
            try
            {
                view = new ShaderResourceView(_gpu.Device, texture);
                lock (_copyLock)
                {
                    if (!_running || _frameCache is null || _wgcBlitter is null)
                        return;
                    lock (_gpu.Gate)
                    {
                        _gpu.ThrowIfDeviceRemoved();
                        _wgcBlitter.Blit(view, _frameCache);
                        _gpu.Context.Flush();
                    }
                }
            }
            catch
            {
                view?.Dispose();
                texture.Dispose();
                throw;
            }

            // The blit commands have been submitted. Release our frame reference now; WGC owns
            // the underlying buffer until the next frame is acquired.
            view.Dispose();
            texture.Dispose();

            RegisterFrame(now);
        }
        catch (Exception ex)
        {
            FailWgc("WGC frame processing failed.", ex);
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private void OnWgcItemClosed(GraphicsCaptureItem sender, object args)
    {
        if (_running) FailWgc("The captured display was disconnected or WGC capture was closed.", null);
    }

    private void FailWgc(string message, Exception? exception)
    {
        _running = false;
        AppLog.Error(message, exception);
        try { Error?.Invoke(this, new CaptureErrorEventArgs(message, exception, recoverable: true)); }
        catch (Exception ex) { AppLog.Error("WGC error handler threw.", ex); }
    }
    private DxgiResources? OpenDxgi(out PixelRect bounds, out string? fallbackReason)
    {
        bounds = _monitor.Bounds;
        fallbackReason = null;
        Factory1? factory = null;
        Output? output = null;
        Output1? output1 = null;
        OutputDuplication? duplication = null;
        try
        {
            factory = new Factory1();
            var adapterIndex = -1;
            var outputIndex = -1;
            for (var a = 0; a < factory.GetAdapterCount1() && adapterIndex < 0; a++)
            {
                using var adapter = factory.GetAdapter1(a);
                for (var o = 0; o < adapter.GetOutputCount(); o++)
                {
                    using var candidate = adapter.GetOutput(o);
                    if (string.Equals(candidate.Description.DeviceName, _monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        adapterIndex = a;
                        outputIndex = o;
                        break;
                    }
                }
            }

            if (adapterIndex < 0 || outputIndex < 0)
            {
                fallbackReason = $"DXGI output for {_monitor.DeviceName} was not found.";
                return null;
            }

            using var selectedAdapter = factory.GetAdapter1(adapterIndex);
            output = selectedAdapter.GetOutput(outputIndex);
            var d = output.Description;
            bounds = new PixelRect(d.DesktopBounds.Left, d.DesktopBounds.Top,
                d.DesktopBounds.Right - d.DesktopBounds.Left, d.DesktopBounds.Bottom - d.DesktopBounds.Top);
            output1 = output.QueryInterface<Output1>();
            duplication = output1.DuplicateOutput(_gpu.Device);
            var modeFormat = duplication.Description.ModeDescription.Format;
            if (modeFormat != Format.B8G8R8A8_UNorm)
            {
                fallbackReason = $"The output is in advanced-color/HDR mode ({modeFormat}); DXGI duplication cannot provide a displayable SDR frame.";
                duplication.Dispose();
                duplication = null;
                return null;
            }

            var resources = new DxgiResources(factory, output, output1, duplication);
            factory = null;
            output = null;
            output1 = null;
            duplication = null;
            return resources;
        }
        catch (SharpDXException ex) when (ex.ResultCode == ResultCode.Unsupported || ex.ResultCode == ResultCode.AccessLost)
        {
            fallbackReason = ex.ResultCode == ResultCode.AccessLost
                ? "Desktop duplication access was lost."
                : "Desktop duplication is not supported on this display.";
            return null;
        }
        finally
        {
            try { duplication?.Dispose(); } catch { /* ignore */ }
            try { output1?.Dispose(); } catch { /* ignore */ }
            try { output?.Dispose(); } catch { /* ignore */ }
            try { factory?.Dispose(); } catch { /* ignore */ }
        }
    }

    private bool RunDxgiLoop(CancellationToken token, DxgiResources resources)
    {
        var duplication = resources.Duplication;
        var timeoutMs = Math.Clamp(1000 / Math.Max(1, _options.TargetFps), 5, 40);
        while (!token.IsCancellationRequested)
        {
            SharpDX.Result result;
            OutputDuplicateFrameInformation frameInfo;
            Resource? desktopResource = null;
            try
            {
                result = duplication.TryAcquireNextFrame(timeoutMs, out frameInfo, out desktopResource);
            }
            catch (SharpDXException ex) when (ex.ResultCode == ResultCode.AccessLost || ex.ResultCode == ResultCode.DeviceRemoved || ex.ResultCode == ResultCode.DeviceReset)
            {
                throw new CaptureAccessLostException("The desktop capture was lost (display change, secure desktop or driver reset).", ex);
            }

            if (result == ResultCode.WaitTimeout) continue;
            if (token.IsCancellationRequested) return false;
            if (result.Failure) throw new SharpDXException(result, "AcquireNextFrame failed.");

            try
            {
                if (desktopResource is null) continue;
                using var texture = desktopResource.QueryInterface<Texture2D>();
                var now = Stopwatch.GetTimestamp();
                if (_lastAcceptedTimestamp != 0 && now - _lastAcceptedTimestamp < _minFrameIntervalTicks)
                {
                    Interlocked.Increment(ref _framesDropped);
                    continue;
                }
                _lastAcceptedTimestamp = now;

                lock (_gpu.Gate)
                {
                    var cache = _frameCache;
                    if (cache is null || token.IsCancellationRequested) return false;
                    _gpu.ThrowIfDeviceRemoved();
                    _gpu.Context.CopyResource(cache, texture);
                }

                if (_options.Engine == CaptureEngine.Auto && Interlocked.Read(ref _framesCaptured) >= 4 && IsFrameBlack())
                {
                    AppLog.Warn("DXGI Desktop Duplication is returning all-black frames; switching to the GDI capture path.");
                    return true;
                }

                RegisterFrame(now);
            }
            finally
            {
                desktopResource?.Dispose();
                try { duplication.ReleaseFrame(); } catch { /* ignore */ }
            }
        }
        return false;
    }

    private bool IsFrameBlack()
    {
        try
        {
            var data = ReadFrameBgra();
            if (data is null) return false;
            // Sample a sparse grid; a real desktop has some non-zero pixels here.
            var step = Math.Max(4, data.Length / 4 / 2048) * 4;
            for (var i = 0; i + 2 < data.Length; i += step)
            {
                if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 0) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Black-frame probe failed: {ex.Message}");
            return false;
        }
    }
    private void RunGdiLoop(CancellationToken token, PixelRect bounds)
    {
        var screenDc = GdiCaptureNative.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("Could not acquire the screen device context.");
        IntPtr memoryDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        IntPtr bits = IntPtr.Zero;
        try
        {
            memoryDc = GdiCaptureNative.CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero) throw new InvalidOperationException("Could not create a GDI memory DC.");

            var bmi = new GdiCaptureNative.BITMAPINFO
            {
                bmiHeader = new GdiCaptureNative.BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<GdiCaptureNative.BITMAPINFOHEADER>(),
                    biWidth = bounds.Width,
                    biHeight = -bounds.Height, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = GdiCaptureNative.BI_RGB,
                    biSizeImage = (uint)(bounds.Width * bounds.Height * 4)
                }
            };
            dib = GdiCaptureNative.CreateDIBSection(screenDc, ref bmi, GdiCaptureNative.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("Could not create the GDI capture bitmap.");
            oldBitmap = GdiCaptureNative.SelectObject(memoryDc, dib);

            var targetTicks = (long)(Stopwatch.Frequency / (double)Math.Max(1, _options.TargetFps));
            var frameIndex = 0;
            while (!token.IsCancellationRequested)
            {
                var frameStart = Stopwatch.GetTimestamp();
                if (!GdiCaptureNative.BitBlt(memoryDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y,
                        GdiCaptureNative.SRCCOPY | GdiCaptureNative.CAPTUREBLT))
                {
                    throw new InvalidOperationException($"BitBlt failed (error {Marshal.GetLastWin32Error()}).");
                }

                if (_options.CaptureCursor) DrawCursor(memoryDc, bounds);

                lock (_gpu.Gate)
                {
                    var cache = _frameCache;
                    if (cache is null || token.IsCancellationRequested) return;
                    var box = _gpu.Context.MapSubresource(cache, 0, SharpDX.Direct3D11.MapMode.WriteDiscard, MapFlags.None);
                    try
                    {
                        unsafe
                        {
                            var src = (byte*)bits;
                            var dst = (byte*)box.DataPointer;
                            var rowBytes = bounds.Width * 4;
                            for (var y = 0; y < bounds.Height; y++)
                                System.Buffer.MemoryCopy(src + y * rowBytes, dst + y * box.RowPitch, box.RowPitch, rowBytes);
                        }
                    }
                    finally
                    {
                        _gpu.Context.UnmapSubresource(cache, 0);
                    }
                }

                var now = Stopwatch.GetTimestamp();
                RegisterFrame(now);

                frameIndex++;
                var elapsed = Stopwatch.GetTimestamp() - frameStart;
                var remaining = targetTicks - elapsed;
                if (remaining > 0)
                {
                    var ms = (int)Math.Floor(remaining * 1000.0 / Stopwatch.Frequency);
                    if (ms > 1) Thread.Sleep(ms - 1);
                    else Thread.SpinWait(200);
                }
            }
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memoryDc != IntPtr.Zero) GdiCaptureNative.SelectObject(memoryDc, oldBitmap);
            if (dib != IntPtr.Zero) GdiCaptureNative.DeleteObject(dib);
            if (memoryDc != IntPtr.Zero) GdiCaptureNative.DeleteDC(memoryDc);
            GdiCaptureNative.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void DrawCursor(IntPtr memoryDc, PixelRect bounds)
    {
        try
        {
            var ci = new GdiCaptureNative.CURSORINFO { cbSize = Marshal.SizeOf<GdiCaptureNative.CURSORINFO>() };
            if (!GdiCaptureNative.GetCursorInfo(ref ci) || ci.flags != 1 || ci.hCursor == IntPtr.Zero) return;
            var icon = new GdiCaptureNative.ICONINFO();
            if (!GdiCaptureNative.GetIconInfo(ci.hCursor, ref icon)) return;
            try
            {
                var x = ci.ptScreenPos.X - bounds.X - icon.xHotspot;
                var y = ci.ptScreenPos.Y - bounds.Y - icon.yHotspot;
                GdiCaptureNative.DrawIconEx(memoryDc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, GdiCaptureNative.DI_NORMAL);
            }
            finally
            {
                if (icon.hbmMask != IntPtr.Zero) GdiCaptureNative.DeleteObject(icon.hbmMask);
                if (icon.hbmColor != IntPtr.Zero) GdiCaptureNative.DeleteObject(icon.hbmColor);
            }
        }
        catch
        {
            // Cursor is cosmetic; never fail a frame because of it.
        }
    }

    private void RegisterFrame(long timestamp)
    {
        Interlocked.Increment(ref _framesCaptured);
        Interlocked.Increment(ref _generation);
        Interlocked.Exchange(ref _lastFrameUtcTicks, DateTime.UtcNow.Ticks);
        _fpsWindowCount++;
        var sinceWindow = timestamp - _fpsWindowStartTicks;
        if (sinceWindow >= Stopwatch.Frequency / 2)
        {
            Volatile.Write(ref _captureFps, Math.Round(_fpsWindowCount * (double)Stopwatch.Frequency / sinceWindow, 1));
            _fpsWindowCount = 0;
            _fpsWindowStartTicks = timestamp;
        }
        FrameReady?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureFrameCache(int width, int height, bool dynamic, bool renderTarget = false)
    {
        lock (_gpu.Gate)
        {
            if (_frameCache is not null &&
                _frameCache.Description.Width == width &&
                _frameCache.Description.Height == height &&
                _frameCacheDynamic == dynamic &&
                _frameCacheRenderTarget == renderTarget)
                return;
            _frameCache?.Dispose();
            _frameCache = new Texture2D(_gpu.Device, new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = dynamic ? ResourceUsage.Dynamic : ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | (renderTarget ? BindFlags.RenderTarget : BindFlags.None),
                CpuAccessFlags = dynamic ? CpuAccessFlags.Write : CpuAccessFlags.None,
                OptionFlags = ResourceOptionFlags.None
            });
            _frameCacheDynamic = dynamic;
            _frameCacheRenderTarget = renderTarget;
        }
    }

    /// <summary>Reads back the raw captured frame for diagnostics and the self-test.</summary>
    public byte[]? ReadFrameBgra()
    {
        var texture = _frameCache;
        if (texture is null) return null;
        lock (_gpu.Gate)
        {
            var width = texture.Description.Width;
            var height = texture.Description.Height;
            using var staging = new Texture2D(_gpu.Device, new Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read,
                OptionFlags = ResourceOptionFlags.None
            });
            _gpu.Context.CopyResource(texture, staging);
            var box = _gpu.Context.MapSubresource(staging, 0, SharpDX.Direct3D11.MapMode.Read, MapFlags.None);
            try
            {
                var bytes = new byte[width * height * 4];
                unsafe
                {
                    var src = (byte*)box.DataPointer;
                    for (var y = 0; y < height; y++)
                        Marshal.Copy((IntPtr)(src + y * box.RowPitch), bytes, y * width * 4, width * 4);
                }
                return bytes;
            }
            finally
            {
                _gpu.Context.UnmapSubresource(staging, 0);
            }
        }
    }

    /// <summary>Stops capture but keeps the last GPU frame for PAUSED.</summary>
    public void PauseSession()
    {
        ReleaseCaptureThread(keepFrame: true);
        Volatile.Write(ref _captureFps, 0);
        AppLog.Info("Capture paused; last frame retained.");
    }

    public void Stop()
    {
        ReleaseCaptureThread(keepFrame: false);
        Volatile.Write(ref _captureFps, 0);
        Volatile.Write(ref _width, 0);
        Volatile.Write(ref _height, 0);
        AppLog.Info("Capture stopped; GPU frame cache released.");
    }

    private void ReleaseCaptureThread(bool keepFrame)
    {
        CancellationTokenSource? cts;
        Thread? thread;
        lock (_lifecycleLock)
        {
            _running = false;
            cts = _cts;
            thread = _thread;
            _cts = null;
            _thread = null;
        }
        try { cts?.Cancel(); } catch { /* ignore */ }
        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(TimeSpan.FromSeconds(3)); }
            catch (Exception ex) { AppLog.Warn($"Capture thread join warning: {ex.Message}"); }
        }
        cts?.Dispose();
        if (!keepFrame)
        {
            lock (_gpu.Gate)
            {
                _frameCache?.Dispose();
                _frameCache = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private sealed class DxgiResources : IDisposable
    {
        public DxgiResources(Factory1 factory, Output output, Output1 output1, OutputDuplication duplication)
        {
            Factory = factory;
            Output = output;
            Output1 = output1;
            Duplication = duplication;
            var d = output.Description;
            Width = d.DesktopBounds.Right - d.DesktopBounds.Left;
            Height = d.DesktopBounds.Bottom - d.DesktopBounds.Top;
        }

        public Factory1 Factory { get; }
        public Output Output { get; }
        public Output1 Output1 { get; }
        public OutputDuplication Duplication { get; }
        public int Width { get; }
        public int Height { get; }

        public void Dispose()
        {
            try { Duplication.Dispose(); } catch { /* ignore */ }
            try { Output1.Dispose(); } catch { /* ignore */ }
            try { Output.Dispose(); } catch { /* ignore */ }
            try { Factory.Dispose(); } catch { /* ignore */ }
        }
    }

    private sealed class CaptureAccessLostException : Exception
    {
        public CaptureAccessLostException(string message, Exception inner) : base(message, inner) { }
    }
}













