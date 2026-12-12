using System.Diagnostics;
using BlurCast.Core.Capture;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using SharpDX.Direct3D11;

namespace BlurCast.Core.Services;

public sealed class StreamStateChangedEventArgs : EventArgs
{
    public StreamStateChangedEventArgs(StreamState oldState, StreamState newState, string? message)
    {
        OldState = oldState;
        NewState = newState;
        Message = message;
    }

    public StreamState OldState { get; }
    public StreamState NewState { get; }
    public string? Message { get; }
}

public sealed class PowerErrorEventArgs : EventArgs
{
    public PowerErrorEventArgs(string message, Exception? exception, bool recoverable)
    {
        Message = message;
        Exception = exception;
        Recoverable = recoverable;
    }

    public string Message { get; }
    public Exception? Exception { get; }
    public bool Recoverable { get; }
}

public sealed record StreamMetrics(
    StreamState State,
    bool IsStarting,
    int Width,
    int Height,
    double CaptureFps,
    long FramesCaptured,
    long FramesDropped,
    int BlurPercent,
    bool BlurEnabled,
    int BlurIntensity,
    TimeSpan LastFrameAge,
    string? AdapterName,
    string? MonitorName,
    string? LastError);

/// <summary>
/// Central lifecycle state machine. It owns capture, GPU blur and the D3D device for exactly as
/// long as streaming is active. IDLE releases all of them, so there is no background capture loop.
/// </summary>
public sealed class PowerManager : IDisposable
{
    private readonly SettingsService _settings;
    private readonly SynchronizationContext? _ui;
    private readonly object _sync = new();
    private readonly Stopwatch _renderClock = Stopwatch.StartNew();

    private GpuContext? _gpu;
    private CaptureService? _capture;
    private BlurService? _blur;
    private MonitorDescriptor? _monitor;
    private MonitorDescriptor? _lastMonitor;
    private StreamState _state = StreamState.Idle;
    private string? _lastError;
    private CaptureErrorEventArgs? _pendingStartError;
    private CancellationTokenSource? _retryCts;

    private bool _blurEnabled;
    private int _blurIntensity;
    private bool _starting;
    private bool _renderActive;
    private bool _needsRender = true;
    private bool _restarting;
    private bool _disposed;
    private int _generation;
    private int _retryAttempt;
    private long _lastRenderedGeneration = -1;

    public PowerManager(SettingsService settings)
    {
        _settings = settings;
        _ui = SynchronizationContext.Current;
        var current = settings.Current;
        _blurEnabled = current.BlurEnabled;
        _blurIntensity = current.BlurIntensity;
        AppLog.Info($"PowerManager initialized in IDLE. blur={( _blurEnabled ? "on" : "off")}, intensity={_blurIntensity}%.");
    }

    public event EventHandler<StreamStateChangedEventArgs>? StateChanged;
    public event EventHandler<OutputInfo>? OutputReady;
    public event EventHandler? OutputReleased;
    public event EventHandler<PowerErrorEventArgs>? ErrorOccurred;
    public event EventHandler<string>? ToastRequested;
    public event EventHandler? StartingChanged;
    public event EventHandler? DisplaysChanged;

    public StreamState State
    {
        get { lock (_sync) return _state; }
    }

    public bool IsStarting
    {
        get { lock (_sync) return _starting; }
    }

    public bool IsStreamActive => State is StreamState.Capturing or StreamState.Blurred or StreamState.Paused;
    public bool IsCapturing => State is StreamState.Capturing or StreamState.Blurred;
    public bool IsBlurEnabled => _blurEnabled;
    public int BlurIntensity => _blurIntensity;
    public MonitorDescriptor? Monitor => _monitor;
    public MonitorDescriptor? LastMonitor => _lastMonitor;
    public string? LastError => _lastError;
    public bool IsRenderActive => _renderActive;
    public string? AdapterName => _gpu?.AdapterName;
    public GpuContext? PresentationGpu => _gpu;
    public Texture2D? OutputTexture => _blur?.OutputTexture;
    public int OutputWidth => _blur?.Width ?? 0;
    public int OutputHeight => _blur?.Height ?? 0;

    public async Task<bool> StartAsync(MonitorDescriptor monitor)
    {
        if (_disposed || _starting) return false;

        if (IsStreamActive) Stop("Restarting stream.");
        CancelRetry();
        _retryAttempt = 0;
        _lastError = null;

        var fresh = MonitorService.FindByDeviceName(monitor.DeviceName);
        if (fresh is null)
        {
            var message = $"Display '{monitor.DisplayName}' is not available.";
            SetError(message, null, recoverable: false);
            return false;
        }

        var ok = await StartCoreAsync(fresh).ConfigureAwait(true);
        if (!ok && !_disposed && _settings.Current.AutoRetryCapture)
            ScheduleRetry();
        return ok;
    }

    public async Task<bool> RetryAsync()
    {
        if (_disposed || _starting) return false;
        CancelRetry();
        var monitor = _lastMonitor ?? (_monitor is null ? null : MonitorService.FindByDeviceName(_monitor.DeviceName));
        if (monitor is null)
        {
            SetError("No display is available for capture.", null, recoverable: false);
            return false;
        }
        if (IsStreamActive) Stop("Retrying stream.");
        _retryAttempt = 0;
        _lastError = null;
        var fresh = MonitorService.FindByDeviceName(monitor.DeviceName);
        if (fresh is null)
        {
            SetError($"Display '{monitor.DisplayName}' is not available.", null, recoverable: false);
            return false;
        }
        var ok = await StartCoreAsync(fresh).ConfigureAwait(true);
        if (!ok && !_disposed) ScheduleRetry();
        return ok;
    }

    private async Task<bool> StartCoreAsync(MonitorDescriptor monitor)
    {
        var generation = Interlocked.Increment(ref _generation);
        lock (_sync) { _starting = true; _pendingStartError = null; }
        RaiseStartingChanged();
        GpuContext? gpu = null;
        CaptureService? capture = null;
        BlurService? blur = null;

        try
        {
            var settings = _settings.Current;
            var engine = Enum.TryParse<CaptureEngine>(settings.CaptureEngine, true, out var parsedEngine) ? parsedEngine : CaptureEngine.Auto;
            var options = new CaptureOptions(settings.TargetFps, settings.CaptureCursor, settings.AutoParkStreamWindow, engine);

            (GpuContext Gpu, CaptureService Capture, BlurService Blur) built;
            try
            {
                built = await Task.Run(() =>
                {
                    var g = GpuContext.Create(monitor.DeviceName);
                    CaptureService? c = null;
                    BlurService? b = null;
                    try
                    {
                        c = new CaptureService(g, monitor, options);
                        c.Error += OnCaptureError;
                        c.Start();
                        b = new BlurService(g, c.Width, c.Height);
                        b.SetBlurState(_blurEnabled, _blurIntensity);
                        return (g, c, b);
                    }
                    catch
                    {
                        if (c is not null) { c.Error -= OnCaptureError; c.Dispose(); }
                        b?.Dispose();
                        g.Dispose();
                        throw;
                    }
                }).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                if (generation == Volatile.Read(ref _generation) && !_disposed)
                    SetError("Could not start screen capture.", ex, recoverable: true);
                return false;
            }

            gpu = built.Gpu;
            capture = built.Capture;
            blur = built.Blur;

            if (generation != Volatile.Read(ref _generation) || _disposed)
            {
                capture.Error -= OnCaptureError;
                capture.Dispose();
                blur.Dispose();
                gpu.Dispose();
                return false;
            }

            lock (_sync)
            {
                _gpu = gpu;
                _capture = capture;
                _blur = blur;
                _monitor = monitor;
                _lastMonitor = monitor;
                _lastError = null;
                _renderActive = true;
                _needsRender = true;
                _lastRenderedGeneration = -1;
            }

            if (_pendingStartError is { } pending)
            {
                CleanupPipeline(notifyReleased: false);
                SetError(pending.Message, pending.Exception, pending.Recoverable);
                return false;
            }

            try
            {
                OutputReady?.Invoke(this, blur.OutputInfo);
            }
            catch (Exception ex)
            {
                CleanupPipeline(notifyReleased: true);
                SetError("The stream window could not attach to the GPU output.", ex, recoverable: true);
                return false;
            }

            SetActiveStateForBlur();
            RaiseToast($"Streaming {monitor.DisplayName} · {settings.TargetFps} FPS · capture active.");
            AppLog.Info($"PowerManager state={State}, capture={capture.Width}x{capture.Height}, adapter={gpu.AdapterName}.");
            if (generation == _generation) _retryAttempt = 0;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Unexpected start failure.", ex);
            if (generation == Volatile.Read(ref _generation) && !_disposed)
            {
                CleanupPipeline(notifyReleased: true);
                SetError("Unexpected error while starting the stream.", ex, recoverable: true);
            }
            return false;
        }
        finally
        {
            lock (_sync) _starting = false;
            RaiseStartingChanged();
        }
    }

    public void Stop(string? reason = null)
    {
        if (_disposed) return;
        Interlocked.Increment(ref _generation);
        CancelRetry();
        _retryAttempt = 0;
        var wasActive = State != StreamState.Idle;
        CleanupPipeline(notifyReleased: true);
        _lastError = null;
        SetState(StreamState.Idle, reason);
        if (wasActive && !string.IsNullOrWhiteSpace(reason))
            RaiseToast(reason);
        AppLog.Info("Stream stopped; IDLE resources released.");
    }

    public void Pause()
    {
        if (State is not (StreamState.Capturing or StreamState.Blurred)) return;
        try
        {
            _capture?.PauseSession();
            lock (_sync) { _needsRender = true; }
            SetState(StreamState.Paused, "Capture paused; last frame retained.");
            RaiseToast("Capture paused. Discord keeps showing the frozen frame.");
        }
        catch (Exception ex)
        {
            HandleRuntimeFailure("Could not pause capture.", ex, recoverable: true);
        }
    }

    public async Task ResumeAsync()
    {
        if (State != StreamState.Paused || _capture is null || _disposed || _starting) return;
        lock (_sync) { _starting = true; }
        RaiseStartingChanged();
        try
        {
            var capture = _capture;
            await Task.Run(() => capture.Start()).ConfigureAwait(true);
            if (_disposed) return;
            lock (_sync) { _renderActive = true; _needsRender = true; }
            SetActiveStateForBlur();
            RaiseToast("Capture resumed.");
        }
        catch (Exception ex)
        {
            HandleRuntimeFailure("Could not resume capture.", ex, recoverable: true);
        }
        finally
        {
            lock (_sync) _starting = false;
            RaiseStartingChanged();
        }
    }

    public void ToggleBlur()
    {
        if (_disposed) return;
        SetBlurEnabled(!_blurEnabled);
        ApplyBlurToPipeline();
        RaiseToast(_blurEnabled
            ? $"BLUR ON · {_blurIntensity}%"
            : "BLUR OFF · showing the clear desktop.");
        AppLog.Info($"Blur toggled to {(_blurEnabled ? "ON" : "OFF")} at {_blurIntensity}%.");
    }

    public void SetBlurEnabled(bool enabled)
    {
        _blurEnabled = enabled;
        _settings.Update(s => s.BlurEnabled = enabled);
        ApplyBlurToPipeline();
        UpdateStateForBlurIfActive();
    }

    public void SetBlurIntensity(int percent)
    {
        _blurIntensity = Math.Clamp(percent, 0, 100);
        _settings.Update(s => s.BlurIntensity = _blurIntensity);
        ApplyBlurToPipeline();
        UpdateStateForBlurIfActive();
    }

    public void ApplyMaxBlur()
    {
        if (_disposed) return;
        _blurEnabled = true;
        _blurIntensity = 100;
        _settings.Update(s => { s.BlurEnabled = true; s.BlurIntensity = 100; });
        _blur?.SetBlurState(true, 100);
        _blur?.SnapToTarget();
        lock (_sync) _needsRender = true;
        UpdateStateForBlurIfActive();
        RaiseToast("MAXIMUM BLUR active · 100% (F11).");
        AppLog.Info("Max blur applied.");
    }

    public void RequestRender()
    {
        lock (_sync) _needsRender = true;
    }

    /// <summary>Called from WPF's CompositionTarget.Rendering on the UI thread.</summary>
    public bool RenderFrame()
    {
        if (_disposed || !_renderActive) return false;
        var capture = _capture;
        var blur = _blur;
        if (capture is null || blur is null) return false;
        var texture = capture.FrameTexture;
        if (texture is null) return false;

        var animating = blur.IsAnimating;
        var generation = capture.Generation;
        bool needsRender;
        lock (_sync) needsRender = _needsRender;

        if (!needsRender && !animating && generation == Interlocked.Read(ref _lastRenderedGeneration))
        {
            return false;
        }

        try
        {
            blur.Render(texture, _renderClock.Elapsed.TotalSeconds);
            Interlocked.Exchange(ref _lastRenderedGeneration, generation);
            lock (_sync) _needsRender = false;
            return true;
        }
        catch (Exception ex)
        {
            HandleRuntimeFailure("GPU processing failed.", ex, recoverable: true);
            return false;
        }
    }

    public StreamMetrics GetMetrics()
    {
        var state = State;
        var capture = _capture;
        var blur = _blur;
        return new StreamMetrics(
            state,
            IsStarting,
            capture?.Width ?? 0,
            capture?.Height ?? 0,
            capture?.CaptureFps ?? 0,
            capture?.FramesCaptured ?? 0,
            capture?.FramesDropped ?? 0,
            blur?.EffectiveBlurPercent ?? (_blurEnabled ? _blurIntensity : 0),
            _blurEnabled,
            _blurIntensity,
            capture?.LastFrameAge ?? TimeSpan.MaxValue,
            _gpu?.AdapterName,
            _monitor?.Summary,
            _lastError);
    }

    /// <summary>Called when WPF/D3DImage cannot present the GPU output; tears the pipeline down.</summary>
    public void HandlePresentationFailure(string message)
    {
        PostUi(() =>
        {
            if (_disposed) return;
            Interlocked.Increment(ref _generation);
            CleanupPipeline(notifyReleased: true);
            SetError(message, null, recoverable: true);
        });
    }

    public void HandleDisplaySettingsChanged()
    {
        PostUi(() =>
        {
            if (_disposed) return;
            DisplaysChanged?.Invoke(this, EventArgs.Empty);
            if (!IsStreamActive || _monitor is null) return;

            var current = MonitorService.FindByDeviceName(_monitor.DeviceName);
            if (current is null)
            {
                HandleRuntimeFailure("The captured display was disconnected. Select another monitor and retry.", null, recoverable: false);
                return;
            }

            _monitor = current;
            if (_capture is not null &&
                (current.Width != _capture.Width || current.Height != _capture.Height))
            {
                AppLog.Warn($"Display resolution changed ({_capture.Width}x{_capture.Height} -> {current.Width}x{current.Height}); restarting capture.");
                _ = RestartPipelineAsync(current);
            }
        });
    }

    private async Task RestartPipelineAsync(MonitorDescriptor monitor)
    {
        if (_disposed || _starting || _restarting) return;
        _restarting = true;
        try
        {
            AppLog.Info("Restarting capture pipeline after display change.");
            CleanupPipeline(notifyReleased: true);
            var ok = await StartCoreAsync(monitor).ConfigureAwait(true);
            if (!ok && !_disposed && _settings.Current.AutoRetryCapture)
                ScheduleRetry();
        }
        finally
        {
            _restarting = false;
        }
    }

    private void ApplyBlurToPipeline()
    {
        _blur?.SetBlurState(_blurEnabled, _blurIntensity);
        lock (_sync) _needsRender = true;
    }

    private void UpdateStateForBlurIfActive()
    {
        if (State is StreamState.Capturing or StreamState.Blurred)
            SetStateForBlur();
    }

    private void SetActiveStateForBlur()
    {
        SetState(_blurEnabled && _blurIntensity > 0 ? StreamState.Blurred : StreamState.Capturing,
            _blurEnabled && _blurIntensity > 0
                ? $"Image blurred at {_blurIntensity}%."
                : "Capture running; output is sharp.");
    }

    private void SetStateForBlur()
    {
        if (!IsStreamActive) return;
        if (State == StreamState.Paused) return;
        SetState(_blurEnabled && _blurIntensity > 0 ? StreamState.Blurred : StreamState.Capturing,
            _blurEnabled && _blurIntensity > 0
                ? $"Image blurred at {_blurIntensity}%."
                : "Capture running; output is sharp.");
    }

    private void OnCaptureError(object? sender, CaptureErrorEventArgs e)
    {
        var generation = Volatile.Read(ref _generation);
        PostUi(() =>
        {
            if (_disposed || generation != _generation) return;
            if (IsStarting)
            {
                _pendingStartError = e;
                return;
            }
            HandleRuntimeFailure(e.Message, e.Exception, e.Recoverable);
        });
    }

    private void HandleRuntimeFailure(string message, Exception? exception, bool recoverable)
    {
        if (_disposed) return;
        AppLog.Error(message, exception);
        Interlocked.Increment(ref _generation);
        CleanupPipeline(notifyReleased: true);
        SetError(message, exception, recoverable);
        if (recoverable && _settings.Current.AutoRetryCapture)
            ScheduleRetry();
    }

    private void SetError(string message, Exception? exception, bool recoverable)
    {
        _lastError = message;
        SetState(StreamState.Error, message);
        try { ErrorOccurred?.Invoke(this, new PowerErrorEventArgs(message, exception, recoverable)); }
        catch (Exception ex) { AppLog.Error("Error event handler threw.", ex); }
    }

    private void ScheduleRetry()
    {
        if (_disposed || _retryAttempt >= 3) return;
        if (_retryCts is not null) return;
        var cts = new CancellationTokenSource();
        _retryCts = cts;
        AppLog.Info($"Scheduling automatic capture retry ({_retryAttempt + 1}/3).");
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1800, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_retryCts, cts)) _retryCts = null;
                cts.Dispose();
            }

            if (cts.IsCancellationRequested) return;
            PostUi(async () =>
            {
                if (_disposed || _starting || IsStreamActive) return;
                var monitor = _lastMonitor;
                if (monitor is null) return;
                _retryAttempt++;
                RaiseToast($"Automatic recovery attempt {_retryAttempt}/3…");
                var fresh = MonitorService.FindByDeviceName(monitor.DeviceName);
                if (fresh is null)
                {
                    SetError($"Display '{monitor.DisplayName}' is unavailable.", null, recoverable: false);
                    return;
                }
                var ok = await StartCoreAsync(fresh).ConfigureAwait(true);
                if (ok)
                {
                    _retryAttempt = 0;
                    RaiseToast("Capture recovered automatically.");
                }
                else if (_retryAttempt < 3 && _settings.Current.AutoRetryCapture)
                {
                    ScheduleRetry();
                }
                else
                {
                    RaiseToast("Automatic recovery failed. Check the display and press RETRY.");
                }
            });
        });
    }

    private void CancelRetry()
    {
        var cts = _retryCts;
        _retryCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* ignore */ }
        try { cts.Dispose(); } catch { /* ignore */ }
    }

    private void CleanupPipeline(bool notifyReleased)
    {
        _renderActive = false;
        var capture = _capture;
        var blur = _blur;
        var gpu = _gpu;
        _capture = null;
        _blur = null;
        _gpu = null;
        Interlocked.Exchange(ref _lastRenderedGeneration, -1);
        lock (_sync) { _needsRender = true; }

        if (notifyReleased)
        {
            try { OutputReleased?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { AppLog.Error("OutputReleased handler threw.", ex); }
        }

        // Wait for the WGC callback to leave the frame texture before disposing it.
        try { capture?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Capture dispose warning: {ex.Message}"); }
        try { blur?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Blur dispose warning: {ex.Message}"); }
        try { gpu?.Dispose(); } catch (Exception ex) { AppLog.Warn($"GPU dispose warning: {ex.Message}"); }
    }

    private void SetState(StreamState next, string? message = null)
    {
        StreamState old;
        lock (_sync)
        {
            old = _state;
            if (old == next) return;
            _state = next;
        }
        AppLog.Info($"State: {old} -> {next}{(message is null ? string.Empty : $" ({message})")}.");
        try { StateChanged?.Invoke(this, new StreamStateChangedEventArgs(old, next, message)); }
        catch (Exception ex) { AppLog.Error("StateChanged handler threw.", ex); }
    }

    private void RaiseStartingChanged()
    {
        try { StartingChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { AppLog.Error("StartingChanged handler threw.", ex); }
    }

    private void RaiseToast(string message)
    {
        try { ToastRequested?.Invoke(this, message); }
        catch (Exception ex) { AppLog.Error("Toast handler threw.", ex); }
    }

    private void PostUi(Action action)
    {
        if (_disposed) return;
        if (_ui is null || ReferenceEquals(SynchronizationContext.Current, _ui))
        {
            action();
            return;
        }
        _ui.Post(_ =>
        {
            if (_disposed) return;
            try { action(); }
            catch (Exception ex) { AppLog.Error("Posted UI action failed.", ex); }
        }, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _generation);
        CancelRetry();
        CleanupPipeline(notifyReleased: true);
        SetState(StreamState.Idle, "Application shutting down.");
        AppLog.Info("PowerManager disposed; IDLE with no capture resources.");
    }
}









