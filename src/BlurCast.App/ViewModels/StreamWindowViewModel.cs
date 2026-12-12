using System.Windows.Media;
using System.Windows.Threading;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.ViewModels;

public sealed class StreamWindowViewModel : ObservableObject
{
    private static readonly SolidColorBrush IdleAccent = Freeze(Color.FromRgb(0x7D, 0x85, 0x9E));
    private static readonly SolidColorBrush CaptureAccent = Freeze(Color.FromRgb(0x3D, 0xDC, 0x97));
    private static readonly SolidColorBrush BlurAccent = Freeze(Color.FromRgb(0x94, 0x88, 0xFF));
    private static readonly SolidColorBrush PauseAccent = Freeze(Color.FromRgb(0xFF, 0xB4, 0x54));
    private static readonly SolidColorBrush ErrorAccent = Freeze(Color.FromRgb(0xFF, 0x5C, 0x7A));

    private readonly PowerManager _power;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _timer;
    private StreamState _state;
    private bool _attached;
    private string _stateText = "IDLE";
    private string _statusDetail = "Waiting for the stream";
    private string _errorText = string.Empty;
    private string _fpsText = "—";
    private string _resolutionText = "—";
    private string _blurText = "CLEAR";
    private string _monitorText = "—";
    private bool _isBlurred;
    private bool _isPaused;
    private bool _isError;
    private bool _isStarting;

    public StreamWindowViewModel(PowerManager power, SettingsService settings)
    {
        _power = power;
        _settings = settings;
        _state = power.State;
        _isStarting = power.IsStarting;
        SyncFromPower();
        power.StateChanged += OnStateChanged;
        power.StartingChanged += OnStartingChanged;
        power.ErrorOccurred += OnError;
        settings.Changed += OnSettingsChanged;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _timer.Tick += (_, _) => UpdateMetrics();
    }

    public bool IsAttached
    {
        get => _attached;
        set
        {
            if (!SetProperty(ref _attached, value)) return;
            if (value)
            {
                UpdateMetrics();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
            OnPropertyChanged(nameof(IsLive));
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(IsOverlayVisible));
        }
    }

    public bool IsLive => IsAttached;
    public bool IsReady => !IsAttached && !IsError;
    public bool IsError
    {
        get => _isError;
        private set
        {
            if (!SetProperty(ref _isError, value)) return;
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(IsOverlayVisible));
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    public bool IsBlurred
    {
        get => _isBlurred;
        private set => SetProperty(ref _isBlurred, value);
    }

    public bool IsStarting
    {
        get => _isStarting;
        private set => SetProperty(ref _isStarting, value);
    }

    public StreamState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public string StateText
    {
        get => _stateText;
        private set => SetProperty(ref _stateText, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    public string FpsText
    {
        get => _fpsText;
        private set => SetProperty(ref _fpsText, value);
    }

    public string ResolutionText
    {
        get => _resolutionText;
        private set => SetProperty(ref _resolutionText, value);
    }

    public string BlurText
    {
        get => _blurText;
        private set => SetProperty(ref _blurText, value);
    }

    public string MonitorText
    {
        get => _monitorText;
        private set => SetProperty(ref _monitorText, value);
    }

    public bool ShowOverlay
    {
        get => _settings.Current.ShowStreamOverlay;
        set
        {
            _settings.Update(s => s.ShowStreamOverlay = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOverlayVisible));
        }
    }

    public bool IsOverlayVisible => IsAttached && ShowOverlay;

    public bool IsAlwaysOnTop
    {
        get => _settings.Current.StreamAlwaysOnTop;
        set
        {
            _settings.Update(s => s.StreamAlwaysOnTop = value);
            OnPropertyChanged();
        }
    }

    public Brush AccentBrush => State switch
    {
        StreamState.Capturing => CaptureAccent,
        StreamState.Blurred => BlurAccent,
        StreamState.Paused => PauseAccent,
        StreamState.Error => ErrorAccent,
        _ => IdleAccent
    };

    public Brush AccentSoftBrush => State switch
    {
        StreamState.Capturing => Freeze(Color.FromArgb(0x28, 0x3D, 0xDC, 0x97)),
        StreamState.Blurred => Freeze(Color.FromArgb(0x2A, 0x94, 0x88, 0xFF)),
        StreamState.Paused => Freeze(Color.FromArgb(0x28, 0xFF, 0xB4, 0x54)),
        StreamState.Error => Freeze(Color.FromArgb(0x28, 0xFF, 0x5C, 0x7A)),
        _ => Freeze(Color.FromArgb(0x22, 0x7D, 0x85, 0x9E))
    };

    private void OnStateChanged(object? sender, StreamStateChangedEventArgs e)
    {
        _state = e.NewState;
        SyncFromPower();
        if (e.NewState == StreamState.Error)
            ErrorText = _power.LastError ?? e.Message ?? "Capture error.";
    }

    private void OnStartingChanged(object? sender, EventArgs e)
    {
        IsStarting = _power.IsStarting;
        StatusDetail = !IsAttached && IsStarting ? "Starting capture…" : StatusDetail;
    }

    private void OnError(object? sender, PowerErrorEventArgs e)
    {
        ErrorText = e.Message;
        IsError = true;
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        OnPropertyChanged(nameof(ShowOverlay));
        OnPropertyChanged(nameof(IsOverlayVisible));
        OnPropertyChanged(nameof(IsAlwaysOnTop));
    }

    private void SyncFromPower()
    {
        var state = _power.State;
        State = state;
        IsBlurred = state == StreamState.Blurred;
        IsPaused = state == StreamState.Paused;
        IsError = state == StreamState.Error;
        StateText = state switch
        {
            StreamState.Idle => "IDLE",
            StreamState.Capturing => "LIVE",
            StreamState.Blurred => "BLURRED",
            StreamState.Paused => "PAUSED",
            StreamState.Error => "ERROR",
            _ => "IDLE"
        };
        StatusDetail = state switch
        {
            StreamState.Idle => "Waiting for START STREAM in BlurCast",
            StreamState.Capturing => "Desktop is live — original screen unchanged",
            StreamState.Blurred => "Viewers see a blurred desktop",
            StreamState.Paused => "Capture paused — last frame is frozen",
            StreamState.Error => _power.LastError ?? "Capture error",
            _ => string.Empty
        };
        if (state != StreamState.Error) ErrorText = string.Empty;
        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(AccentSoftBrush));
        UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        var m = _power.GetMetrics();
        FpsText = m.State is StreamState.Capturing or StreamState.Blurred
            ? $"{m.CaptureFps:0} FPS"
            : m.State == StreamState.Paused ? "PAUSED" : "—";
        ResolutionText = m.Width > 0 && m.Height > 0 ? $"{m.Width} × {m.Height}" : "—";
        MonitorText = m.MonitorName ?? "—";
        BlurText = m.BlurEnabled
            ? (m.State == StreamState.Idle ? $"BLUR {m.BlurIntensity}%" : $"BLUR {m.BlurPercent}%")
            : "CLEAR";
        IsBlurred = _power.State == StreamState.Blurred;
        if (_power.State == StreamState.Error && string.IsNullOrEmpty(ErrorText))
            ErrorText = _power.LastError ?? "Capture error.";
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Shutdown()
    {
        _timer.Stop();
        _power.StateChanged -= OnStateChanged;
        _power.StartingChanged -= OnStartingChanged;
        _power.ErrorOccurred -= OnError;
        _settings.Changed -= OnSettingsChanged;
    }
}

