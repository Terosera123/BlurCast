using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BlurCast.App.Services;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.ViewModels;

public sealed record FpsOption(int Value, string Label);
public sealed record CaptureEngineOption(CaptureEngine Value, string Label, string Description);

public sealed class MainViewModel : ObservableObject
{
    private static readonly SolidColorBrush IdleAccent = MakeBrush(0x7D, 0x85, 0x9E);
    private static readonly SolidColorBrush CaptureAccent = MakeBrush(0x3D, 0xDC, 0x97);
    private static readonly SolidColorBrush BlurAccent = MakeBrush(0x94, 0x88, 0xFF);
    private static readonly SolidColorBrush PauseAccent = MakeBrush(0xFF, 0xB4, 0x54);
    private static readonly SolidColorBrush ErrorAccent = MakeBrush(0xFF, 0x5C, 0x7A);
    private static readonly SolidColorBrush CyanAccent = MakeBrush(0x4C, 0xC9, 0xF0);

    private readonly SettingsService _settings;
    private readonly HotkeyService _hotkeys;
    private readonly PowerManager _power;
    private readonly DiscordIntegration _discord;
    private readonly StreamWindowController _streams;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _metricsTimer;
    private readonly DispatcherTimer _toastTimer;

    private StreamState _state;
    private bool _isStarting;
    private bool _isStreamActive;
    private bool _isPaused;
    private bool _isError;
    private bool _syncing;
    private bool _applyingHotkeys;
    private bool _hotkeysSuspended;
    private string _settingsSavedText = "Settings ready";
    private string _errorBannerText = string.Empty;
    private bool _hasError;
    private string _toastMessage = string.Empty;
    private bool _isToastVisible;
    private string _logText = string.Empty;
    private string _hotkeyStatusText = "Global hotkeys not registered yet.";
    private bool _hasHotkeyConflicts;
    private string _fpsDisplay = "—";
    private string _resolutionDisplay = "—";
    private string _framesDisplay = "0";
    private string _droppedDisplay = "0";
    private string _lastFrameDisplay = "—";
    private string _adapterDisplay = "No GPU device (IDLE)";
    private string _engineDisplay = "Inactive";
    private string _streamWindowStatus = "Opening…";
    private string _discordStatus = "Not confirmed";
    private bool _discordShareConfirmed;
    private string _captureEngineLabel = "Auto";
    private MonitorDescriptor? _selectedMonitor;
    private FpsOption _selectedFps = new(60, "60 FPS");
    private CaptureEngineOption _selectedCaptureEngine;
    private HotkeyBinding _hotkeyBlur;
    private HotkeyBinding _hotkeyStream;
    private HotkeyBinding _hotkeyMax;
    private int _blurIntensity;
    private bool _blurEnabled;
    private bool _captureCursor;
    private bool _autoPark;
    private bool _autoRetry;
    private bool _showOverlay;
    private bool _startMinimized;

    public MainViewModel(
        SettingsService settings,
        HotkeyService hotkeys,
        PowerManager power,
        DiscordIntegration discord,
        StreamWindowController streams)
    {
        _settings = settings;
        _hotkeys = hotkeys;
        _power = power;
        _discord = discord;
        _streams = streams;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _state = power.State;
        _isStarting = power.IsStarting;

        var s = settings.Current;
        _blurEnabled = s.BlurEnabled;
        _blurIntensity = s.BlurIntensity;
        _captureCursor = s.CaptureCursor;
        _autoPark = s.AutoParkStreamWindow;
        _autoRetry = s.AutoRetryCapture;
        _showOverlay = s.ShowStreamOverlay;
        _startMinimized = s.StartMinimized;
        _hotkeyBlur = s.ToggleBlurKey;
        _hotkeyStream = s.ToggleStreamKey;
        _hotkeyMax = s.MaxBlurKey;
        _discordShareConfirmed = discord.IsShareConfirmed;

        CaptureEngines = new ObservableCollection<CaptureEngineOption>
        {
            new(CaptureEngine.Auto, "Auto (recommended)", "Windows Graphics Capture first; DXGI/GDI fallback if unavailable."),
            new(CaptureEngine.Wgc, "Windows Graphics Capture", "Native WGC frames, displayed and blurred on the GPU."),
            new(CaptureEngine.Gdi, "GDI compatibility", "Most compatible. Works on HDR displays; uploads frames to the GPU for blur."),
            new(CaptureEngine.DesktopDuplication, "DXGI Desktop Duplication", "Lowest latency on SDR displays.")
        };
        FpsOptions = new ObservableCollection<FpsOption> { new(30, "30 FPS"), new(60, "60 FPS") };
        _selectedCaptureEngine = CaptureEngines.FirstOrDefault(o => o.Value.ToString() == s.CaptureEngine) ?? CaptureEngines[0];
        _captureEngineLabel = _selectedCaptureEngine.Label;
        _selectedFps = FpsOptions.FirstOrDefault(o => o.Value == s.TargetFps) ?? FpsOptions[1];

        Monitors = new ObservableCollection<MonitorDescriptor>();
        DiscordSteps = new ObservableCollection<string>(discord.ShareSteps);
        LogLines = new ObservableCollection<string>();

        RefreshMonitors(selectSaved: true);

        StartStreamCommand = new AsyncRelayCommand(StartStreamAsync, () => CanStart);
        StopStreamCommand = new RelayCommand(StopStream, () => CanStop);
        PauseCommand = new RelayCommand(() => _power.Pause(), () => CanPause);
        ResumeCommand = new AsyncRelayCommand(ResumeAsync, () => CanResume);
        ToggleBlurCommand = new RelayCommand(ToggleBlur);
        MaxBlurCommand = new RelayCommand(() => _power.ApplyMaxBlur());
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => CanRetry);
        ToggleStreamCommand = new AsyncRelayCommand(ToggleStreamAsync);
        ShowStreamWindowCommand = new RelayCommand(() => _streams.Show(true));
        OpenDiscordCommand = new RelayCommand(OpenDiscord);
        ResetHotkeysCommand = new RelayCommand(ResetHotkeys);
        OpenLogsCommand = new RelayCommand(OpenLogs);
        CopyDiagnosticsCommand = new RelayCommand(CopyDiagnostics);
        OpenSettingsFolderCommand = new RelayCommand(OpenSettingsFolder);
        ExitCommand = new RelayCommand(() => Application.Current.Shutdown());
        SaveSettingsCommand = new RelayCommand(() => { _settings.SaveNow(); });

        _power.StateChanged += OnStateChanged;
        _power.StartingChanged += OnStartingChanged;
        _power.ErrorOccurred += OnErrorOccurred;
        _power.ToastRequested += OnToastRequested;
        _power.DisplaysChanged += OnDisplaysChanged;
        _settings.Changed += OnSettingsChanged;
        _settings.Saved += OnSettingsSaved;
        _hotkeys.HotkeyPressed += OnHotkeyPressed;
        _streams.ClosedByUser += OnStreamWindowClosed;
        AppLog.EntryAdded += OnLogEntry;
        _discord.ShareConfirmedChanged += OnDiscordShareChanged;

        foreach (var entry in AppLog.ReadRecent(80)) AppendLogLine(entry.Format());

        _metricsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _metricsTimer.Tick += (_, _) => RefreshMetrics();
        _metricsTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.4) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); IsToastVisible = false; };

        ApplyHotkeys(showToast: false);
        RefreshMetrics();
        UpdateCommands();
        SettingsSavedText = "Loaded from disk";
    }

    public ObservableCollection<MonitorDescriptor> Monitors { get; }
    public ObservableCollection<FpsOption> FpsOptions { get; }
    public ObservableCollection<CaptureEngineOption> CaptureEngines { get; }
    public ObservableCollection<string> DiscordSteps { get; }
    public ObservableCollection<string> LogLines { get; }

    public AsyncRelayCommand StartStreamCommand { get; }
    public RelayCommand StopStreamCommand { get; }
    public RelayCommand PauseCommand { get; }
    public AsyncRelayCommand ResumeCommand { get; }
    public RelayCommand ToggleBlurCommand { get; }
    public RelayCommand MaxBlurCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }
    public AsyncRelayCommand ToggleStreamCommand { get; }
    public RelayCommand ShowStreamWindowCommand { get; }
    public RelayCommand OpenDiscordCommand { get; }
    public RelayCommand ResetHotkeysCommand { get; }
    public RelayCommand OpenLogsCommand { get; }
    public RelayCommand CopyDiagnosticsCommand { get; }
    public RelayCommand OpenSettingsFolderCommand { get; }
    public RelayCommand ExitCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }

    public MonitorDescriptor? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (!SetProperty(ref _selectedMonitor, value) || value is null || _syncing) return;
            _settings.Update(s => s.SelectedMonitorDevice = value.DeviceName);
            if (_power.IsStreamActive && !_isStarting)
                _ = RestartForMonitorAsync();
        }
    }

    public FpsOption SelectedFps
    {
        get => _selectedFps;
        set
        {
            if (!SetProperty(ref _selectedFps, value) || _syncing) return;
            _settings.Update(s => s.TargetFps = value.Value);
            if (_power.IsStreamActive && !_isStarting)
                _ = RestartForMonitorAsync();
            else
                ShowToast($"Target frame rate: {value.Label}. Takes effect on the next start.");
        }
    }

    public CaptureEngineOption SelectedCaptureEngine
    {
        get => _selectedCaptureEngine;
        set
        {
            if (!SetProperty(ref _selectedCaptureEngine, value) || _syncing) return;
            _settings.Update(s => s.CaptureEngine = value.Value.ToString());
            CaptureEngineLabel = value.Label;
            if (_power.IsStreamActive && !_isStarting)
                _ = RestartForMonitorAsync();
        }
    }

    public HotkeyBinding HotkeyBlur
    {
        get => _hotkeyBlur;
        set
        {
            if (!SetProperty(ref _hotkeyBlur, value) || _applyingHotkeys || _syncing) return;
            _settings.Update(s => s.Hotkeys.ToggleBlur = value.ToString());
            ApplyHotkeys(showToast: true);
        }
    }

    public HotkeyBinding HotkeyStream
    {
        get => _hotkeyStream;
        set
        {
            if (!SetProperty(ref _hotkeyStream, value) || _applyingHotkeys || _syncing) return;
            _settings.Update(s => s.Hotkeys.ToggleStream = value.ToString());
            ApplyHotkeys(showToast: true);
        }
    }

    public HotkeyBinding HotkeyMax
    {
        get => _hotkeyMax;
        set
        {
            if (!SetProperty(ref _hotkeyMax, value) || _applyingHotkeys || _syncing) return;
            _settings.Update(s => s.Hotkeys.MaxBlur = value.ToString());
            ApplyHotkeys(showToast: true);
        }
    }

    public int BlurIntensity
    {
        get => _blurIntensity;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (!SetProperty(ref _blurIntensity, clamped)) return;
            _power.SetBlurIntensity(clamped);
            OnPropertyChanged(nameof(BlurIntensityText));
        }
    }

    public string BlurIntensityText => $"{_blurIntensity}%";

    public bool BlurEnabled
    {
        get => _blurEnabled;
        set
        {
            if (!SetProperty(ref _blurEnabled, value)) return;
            _power.SetBlurEnabled(value);
            OnPropertyChanged(nameof(BlurToggleText));
        }
    }

    public string BlurToggleText => _blurEnabled ? "BLUR ON" : "BLUR OFF";

    public bool CaptureCursor
    {
        get => _captureCursor;
        set
        {
            if (!SetProperty(ref _captureCursor, value)) return;
            _settings.Update(s => s.CaptureCursor = value);
            ShowToast(value ? "Cursor will be included in captures." : "Cursor hidden from captures.");
        }
    }

    public bool AutoPark
    {
        get => _autoPark;
        set
        {
            if (!SetProperty(ref _autoPark, value)) return;
            _settings.Update(s => s.AutoParkStreamWindow = value);
        }
    }

    public bool AutoRetry
    {
        get => _autoRetry;
        set
        {
            if (!SetProperty(ref _autoRetry, value)) return;
            _settings.Update(s => s.AutoRetryCapture = value);
        }
    }

    public bool StreamAlwaysOnTop
    {
        get => _settings.Current.StreamAlwaysOnTop;
        set
        {
            _settings.Update(s => s.StreamAlwaysOnTop = value);
            OnPropertyChanged();
            ShowToast(value ? "Stream Window will stay on top." : "Stream Window normal z-order.");
        }
    }

    public bool ShowOverlay
    {
        get => _showOverlay;
        set
        {
            if (!SetProperty(ref _showOverlay, value)) return;
            _settings.Update(s => s.ShowStreamOverlay = value);
        }
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (!SetProperty(ref _startMinimized, value)) return;
            _settings.Update(s => s.StartMinimized = value);
        }
    }

    public Func<Task>? EnsureStreamSurface { get; set; }

    public bool LaunchAtStartup
    {
        get => _settings.Current.LaunchAtStartup;
        set
        {
            if (_settings.Current.LaunchAtStartup == value) return;
            _settings.Update(s => s.LaunchAtStartup = value);
            StartupService.SetEnabled(value);
            OnPropertyChanged();
            ShowToast(value ? "BlurCast will start hidden in the tray with Windows." : "Windows startup entry removed.");
        }
    }

    public bool AutoStartOnDiscordShare
    {
        get => _settings.Current.AutoStartOnDiscordShare;
        set
        {
            if (_settings.Current.AutoStartOnDiscordShare == value) return;
            _settings.Update(s => s.AutoStartOnDiscordShare = value);
            OnPropertyChanged();
            ShowToast(value ? "Capture will auto-start when a Discord share is detected." : "Discord share auto-start disabled.");
        }
    }

    public void OnExternalSettingsChanged()
    {
        OnPropertyChanged(nameof(LaunchAtStartup));
        OnPropertyChanged(nameof(AutoStartOnDiscordShare));
    }

    public bool DiscordShareConfirmed
    {
        get => _discordShareConfirmed;
        set
        {
            if (!SetProperty(ref _discordShareConfirmed, value)) return;
            _discord.SetShareConfirmed(value);
            DiscordStatus = value ? "Window share confirmed by you" : "Not confirmed";
        }
    }

    public string DiscordStatus
    {
        get => _discordStatus;
        private set => SetProperty(ref _discordStatus, value);
    }

    public string CaptureEngineLabel
    {
        get => _captureEngineLabel;
        private set => SetProperty(ref _captureEngineLabel, value);
    }


    public StreamState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value)) return;
            OnPropertyChanged(nameof(StatePillText));
            OnPropertyChanged(nameof(StatusHeadline));
            OnPropertyChanged(nameof(StatusDescription));
            OnPropertyChanged(nameof(AccentBrush));
            OnPropertyChanged(nameof(AccentSoftBrush));
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsLive));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            OnPropertyChanged(nameof(CanRetry));
            UpdateCommands();
        }
    }

    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (!SetProperty(ref _isStarting, value)) return;
            OnPropertyChanged(nameof(StatusHeadline));
            OnPropertyChanged(nameof(StatusDescription));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            UpdateCommands();
        }
    }

    public bool IsStreamActive
    {
        get => _isStreamActive;
        private set
        {
            if (!SetProperty(ref _isStreamActive, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsLive));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanStop));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            UpdateCommands();
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (!SetProperty(ref _isPaused, value)) return;
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            UpdateCommands();
        }
    }

    public bool IsError
    {
        get => _isError;
        private set
        {
            if (!SetProperty(ref _isError, value)) return;
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanStart));
            UpdateCommands();
        }
    }

    public bool IsIdle => _state == StreamState.Idle;
    public bool IsLive => _state is StreamState.Capturing or StreamState.Blurred or StreamState.Paused;
    public bool CanStart => !_isStreamActive && !_isStarting;
    public bool CanStop => _isStreamActive && !_isStarting;
    public bool CanPause => _state is StreamState.Capturing or StreamState.Blurred;
    public bool CanResume => _state == StreamState.Paused;
    public bool CanRetry => _state == StreamState.Error && !_isStarting;

    public string StatePillText => _state switch
    {
        StreamState.Capturing => "CAPTURING",
        StreamState.Blurred => "BLURRED",
        StreamState.Paused => "PAUSED",
        StreamState.Error => "ERROR",
        _ => "IDLE"
    };

    public string StatusHeadline => _isStarting
        ? "Starting capture"
        : _state switch
        {
            StreamState.Capturing => "Desktop is live",
            StreamState.Blurred => "Privacy blur is active",
            StreamState.Paused => "Capture is paused",
            StreamState.Error => "Capture error",
            _ => "Sleeping quietly"
        };

    public string StatusDescription => _isStarting
        ? "Initializing Windows capture and the GPU blur pipeline…"
        : _state switch
        {
            StreamState.Capturing => "Capture is running; the original desktop is untouched.",
            StreamState.Blurred => "Viewers of the Stream Window see a blurred desktop.",
            StreamState.Paused => "Capture is stopped, the last processed frame is held for viewers.",
            StreamState.Error => _errorBannerText.Length > 0 ? _errorBannerText : "Capture stopped. Check the display and retry.",
            _ => "No capture, no frame processing, no GPU resources held. Stream Window shows the READY screen."
        };

    public Brush AccentBrush => _state switch
    {
        StreamState.Capturing => CaptureAccent,
        StreamState.Blurred => BlurAccent,
        StreamState.Paused => PauseAccent,
        StreamState.Error => ErrorAccent,
        _ => IdleAccent
    };

    public Brush AccentSoftBrush => _state switch
    {
        StreamState.Capturing => Freeze(Color.FromArgb(0x24, 0x3D, 0xDC, 0x97)),
        StreamState.Blurred => Freeze(Color.FromArgb(0x26, 0x94, 0x88, 0xFF)),
        StreamState.Paused => Freeze(Color.FromArgb(0x24, 0xFF, 0xB4, 0x54)),
        StreamState.Error => Freeze(Color.FromArgb(0x26, 0xFF, 0x5C, 0x7A)),
        _ => Freeze(Color.FromArgb(0x1E, 0x7D, 0x85, 0x9E))
    };

    public string ErrorBannerText
    {
        get => _errorBannerText;
        private set
        {
            if (!SetProperty(ref _errorBannerText, value)) return;
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(StatusDescription));
        }
    }

    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    public string ToastMessage
    {
        get => _toastMessage;
        private set => SetProperty(ref _toastMessage, value);
    }

    public bool IsToastVisible
    {
        get => _isToastVisible;
        private set => SetProperty(ref _isToastVisible, value);
    }

    public string LogText
    {
        get => _logText;
        private set => SetProperty(ref _logText, value);
    }

    public string HotkeyStatusText
    {
        get => _hotkeyStatusText;
        private set => SetProperty(ref _hotkeyStatusText, value);
    }

    public bool HasHotkeyConflicts
    {
        get => _hasHotkeyConflicts;
        private set => SetProperty(ref _hasHotkeyConflicts, value);
    }

    public string SettingsSavedText
    {
        get => _settingsSavedText;
        private set => SetProperty(ref _settingsSavedText, value);
    }

    public string FpsDisplay
    {
        get => _fpsDisplay;
        private set => SetProperty(ref _fpsDisplay, value);
    }

    public string ResolutionDisplay
    {
        get => _resolutionDisplay;
        private set => SetProperty(ref _resolutionDisplay, value);
    }

    public string FramesDisplay
    {
        get => _framesDisplay;
        private set => SetProperty(ref _framesDisplay, value);
    }

    public string DroppedDisplay
    {
        get => _droppedDisplay;
        private set => SetProperty(ref _droppedDisplay, value);
    }

    public string LastFrameDisplay
    {
        get => _lastFrameDisplay;
        private set => SetProperty(ref _lastFrameDisplay, value);
    }

    public string AdapterDisplay
    {
        get => _adapterDisplay;
        private set => SetProperty(ref _adapterDisplay, value);
    }

    public string EngineDisplay
    {
        get => _engineDisplay;
        private set => SetProperty(ref _engineDisplay, value);
    }

    public string StreamWindowStatus
    {
        get => _streamWindowStatus;
        private set => SetProperty(ref _streamWindowStatus, value);
    }

    public SettingsService Settings => _settings;
    public string SettingsPath => _settings.SettingsPath;
    public string Version => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public void BeginHotkeyCapture()
    {
        if (_hotkeysSuspended) return;
        _hotkeysSuspended = true;
        _hotkeys.Suspend();
    }

    public void EndHotkeyCapture()
    {
        if (!_hotkeysSuspended) return;
        _hotkeysSuspended = false;
        _hotkeys.Resume();
        ApplyHotkeys(showToast: false);
    }

    public async Task StartStreamAsync()
    {
        if (!CanStart) return;
        if (EnsureStreamSurface is not null) await EnsureStreamSurface();
        var monitor = SelectedMonitor ?? Monitors.FirstOrDefault();
        if (monitor is null)
        {
            ShowToast("No display is available for capture.");
            return;
        }

        _streams.Show(activate: false);
        if (AutoPark)
        {
            if (!_streams.ParkAwayFrom(monitor))
            {
                ShowToast("No second monitor: the Stream Window may appear inside its own capture.");
            }
        }
        else if (_streams.IsOnMonitor(monitor))
        {
            ShowToast("Stream Window is on the captured display; recursive mirroring may appear.");
        }

        _settings.Update(s => s.SelectedMonitorDevice = monitor.DeviceName);
        var ok = await _power.StartAsync(monitor);
        if (!ok)
            ShowToast(_power.LastError ?? "Could not start capture. See diagnostics.");
    }

    public async Task ToggleStreamAsync()
    {
        if (_isStarting) return;
        if (_power.IsStreamActive)
        {
            _power.Stop("Stream stopped by hotkey.");
            return;
        }
        await StartStreamAsync();
    }

    private async Task RestartForMonitorAsync()
    {
        if (_isStarting || _syncing) return;
        var monitor = SelectedMonitor;
        if (monitor is null) return;
        ShowToast("Applying capture settings…");
        _streams.Show(activate: false);
        if (AutoPark) _streams.ParkAwayFrom(monitor);
        await _power.StartAsync(monitor);
    }

    private async Task ResumeAsync() => await _power.ResumeAsync();

    private async Task RetryAsync()
    {
        _streams.Show(activate: false);
        var ok = await _power.RetryAsync();
        if (!ok) ShowToast(_power.LastError ?? "Retry failed.");
    }

    private void StopStream()
    {
        _power.Stop("Stream stopped. Capture resources released.");
    }

    private void ToggleBlur()
    {
        _power.ToggleBlur();
    }

    private void ApplyHotkeys(bool showToast)
    {
        if (_hotkeysSuspended) return;
        _syncing = true;
        try
        {
            var settings = _settings.Current;
            var results = _hotkeys.RegisterAll(settings);
            var failures = results.Where(r => !r.Registered).ToArray();
            HasHotkeyConflicts = failures.Length > 0;
            HotkeyStatusText = failures.Length == 0
                ? "All three global hotkeys are active."
                : _hotkeys.FallbackActive
                    ? "Compatibility fallback active for: " + string.Join(", ", failures.Select(f => f.Binding.DisplayName))
                    : string.Join("  ·  ", failures.Select(f => $"{f.Binding.DisplayName}: {f.Error}"));
            if (showToast)
            {
                ShowToast(failures.Length == 0
                    ? $"Hotkeys saved: {HotkeyBlur.DisplayName}, {HotkeyStream.DisplayName}, {HotkeyMax.DisplayName}"
                    : "Hotkey conflict — use the on-screen buttons or choose another combination.");
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ResetHotkeys()
    {
        _applyingHotkeys = true;
        try
        {
            HotkeyBlur = HotkeySettings.DefaultToggleBlur;
            HotkeyStream = HotkeySettings.DefaultToggleStream;
            HotkeyMax = HotkeySettings.DefaultMaxBlur;
            _settings.Update(s =>
            {
                s.Hotkeys.ToggleBlur = HotkeySettings.DefaultToggleBlur.ToString();
                s.Hotkeys.ToggleStream = HotkeySettings.DefaultToggleStream.ToString();
                s.Hotkeys.MaxBlur = HotkeySettings.DefaultMaxBlur.ToString();
            });
        }
        finally
        {
            _applyingHotkeys = false;
        }
        ApplyHotkeys(showToast: true);
    }

    private void OnHotkeyPressed(HotkeyAction action)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnHotkeyPressed(action));
            return;
        }
        switch (action)
        {
            case HotkeyAction.ToggleStream:
                _ = ToggleStreamAsync();
                break;
            case HotkeyAction.ToggleBlur:
                _power.ToggleBlur();
                break;
            case HotkeyAction.MaxBlur:
                _power.ApplyMaxBlur();
                break;
        }
    }

    private void OnStateChanged(object? sender, StreamStateChangedEventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            State = e.NewState;
            IsStreamActive = _power.IsStreamActive;
            IsPaused = e.NewState == StreamState.Paused;
            IsError = e.NewState == StreamState.Error;
            if (e.NewState == StreamState.Error)
                ErrorBannerText = _power.LastError ?? e.Message ?? "Capture error.";
            else if (e.NewState != StreamState.Idle)
                ErrorBannerText = string.Empty;
            HasError = e.NewState == StreamState.Error;
            OnPropertyChanged(nameof(StatePillText));
        });
    }

    private void OnStartingChanged(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            IsStarting = _power.IsStarting;
            IsStreamActive = _power.IsStreamActive;
        });
    }

    private void OnErrorOccurred(object? sender, PowerErrorEventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            ErrorBannerText = e.Message;
            HasError = true;
            IsError = true;
            ShowToast("Capture error: " + e.Message);
            if (!_streams.IsVisible) _streams.Show(activate: false);
        });
    }

    private void OnToastRequested(object? sender, string message)
    {
        _dispatcher.BeginInvoke(() => ShowToast(message));
    }

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            RefreshMonitors(selectSaved: false);
            ShowToast("Display configuration changed.");
        });
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnSettingsChanged(settings));
            return;
        }
        if (_syncing) return;
        _syncing = true;
        try
        {
            _blurEnabled = settings.BlurEnabled;
            _blurIntensity = settings.BlurIntensity;
            OnPropertyChanged(nameof(BlurEnabled));
            OnPropertyChanged(nameof(BlurToggleText));
            OnPropertyChanged(nameof(BlurIntensity));
            OnPropertyChanged(nameof(BlurIntensityText));
            _captureCursor = settings.CaptureCursor;
            OnPropertyChanged(nameof(CaptureCursor));
            _autoPark = settings.AutoParkStreamWindow;
            OnPropertyChanged(nameof(AutoPark));
            _autoRetry = settings.AutoRetryCapture;
            OnPropertyChanged(nameof(AutoRetry));
            OnPropertyChanged(nameof(LaunchAtStartup));
            OnPropertyChanged(nameof(AutoStartOnDiscordShare));
            _showOverlay = settings.ShowStreamOverlay;
            OnPropertyChanged(nameof(ShowOverlay));
            _hotkeyBlur = settings.ToggleBlurKey;
            _hotkeyStream = settings.ToggleStreamKey;
            _hotkeyMax = settings.MaxBlurKey;
            OnPropertyChanged(nameof(HotkeyBlur));
            OnPropertyChanged(nameof(HotkeyStream));
            OnPropertyChanged(nameof(HotkeyMax));
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnSettingsSaved()
    {
        _dispatcher.BeginInvoke(() => SettingsSavedText = $"Saved {DateTime.Now:HH:mm:ss}");
    }

    private void OnDiscordShareChanged(object? sender, bool confirmed)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _discordShareConfirmed = confirmed;
            OnPropertyChanged(nameof(DiscordShareConfirmed));
            DiscordStatus = confirmed ? "Window share confirmed by you" : "Not confirmed";
        });
    }

    private void OnStreamWindowClosed(object? sender, EventArgs e)
    {
        _dispatcher.BeginInvoke(() =>
        {
            ShowToast("Stream Window closed. Capture stopped to release resources.");
            if (!_dispatcher.HasShutdownStarted) Application.Current.MainWindow?.Show();
        });
    }

    private void OnLogEntry(LogEntry entry)
    {
        _dispatcher.BeginInvoke(() => AppendLogLine(entry.Format()));
    }

    private void AppendLogLine(string line)
    {
        LogLines.Add(line);
        while (LogLines.Count > 120) LogLines.RemoveAt(0);
        LogText = string.Join(Environment.NewLine, LogLines);
    }

    private void OpenDiscord()
    {
        if (_discord.TryOpenDiscord(out var error))
            ShowToast("Discord opened. Choose Window → BlurCast Stream Window.");
        else
            ShowToast(error!);
    }

    private void OpenLogs()
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppLog.DirectoryPath);
            Process.Start(new ProcessStartInfo("explorer.exe", AppLog.DirectoryPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open logs: {ex.Message}");
        }
    }

    private void OpenSettingsFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_settings.SettingsPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"Could not open settings folder: {ex.Message}");
        }
    }

    private void CopyDiagnostics()
    {
        var text = string.Join(Environment.NewLine, new[]
        {
            "BlurCast diagnostics",
            $"Version: {Version}",
            $"Time: {DateTimeOffset.Now:O}",
            $"OS: {Environment.OSVersion}",
            $"State: {StatePillText}",
            $"Telemetry: none — local processing only",
            $"Adapter: {AdapterDisplay}",
            $"Capture engine: {EngineDisplay}",
            $"Resolution: {ResolutionDisplay}",
            $"Capture FPS: {FpsDisplay}",
            $"Frames: {FramesDisplay} (dropped {DroppedDisplay})",
            $"Monitor: {SelectedMonitor?.Summary ?? "(none)"}",
            $"Stream Window: {StreamWindowStatus}",
            $"Hotkeys: {HotkeyStatusText}",
            $"Settings: {_settings.SettingsPath}",
            $"Logs: {AppLog.DirectoryPath}",
            $"Last error: {ErrorBannerText}",
            string.Empty,
            "--- recent log ---",
            LogText
        });
        try
        {
            Clipboard.SetText(text);
            ShowToast("Diagnostics copied to the clipboard (no screen data included).");
        }
        catch (Exception ex)
        {
            ShowToast($"Clipboard error: {ex.Message}");
        }
    }

    private void RefreshMetrics()
    {
        var metrics = _power.GetMetrics();
        State = metrics.State;
        IsStreamActive = _power.IsStreamActive;
        IsStarting = metrics.IsStarting;
        IsPaused = metrics.State == StreamState.Paused;
        IsError = metrics.State == StreamState.Error;

        FpsDisplay = metrics.Width <= 0
            ? "—"
            : metrics.State == StreamState.Paused
                ? "PAUSED"
                : $"{metrics.CaptureFps:0.0} FPS";
        ResolutionDisplay = metrics.Width > 0 ? $"{metrics.Width} × {metrics.Height}" : "—";
        FramesDisplay = metrics.FramesCaptured.ToString("N0");
        DroppedDisplay = metrics.FramesDropped.ToString("N0");
        LastFrameDisplay = metrics.LastFrameAge == TimeSpan.MaxValue
            ? "—"
            : metrics.LastFrameAge.TotalSeconds < 1
                ? $"{metrics.LastFrameAge.TotalMilliseconds:0} ms ago"
                : $"{metrics.LastFrameAge.TotalSeconds:0.0} s ago";
        AdapterDisplay = metrics.AdapterName ?? "No GPU device (IDLE)";
        EngineDisplay = metrics.State == StreamState.Idle ? "Inactive" : (_power.AdapterName is null ? "—" : CaptureEngineLabel);
        StreamWindowStatus = _streams.IsVisible ? "Visible — selectable in Discord" : "Hidden";
        OnPropertyChanged(nameof(IsStreamWindowVisible));
        if (metrics.State == StreamState.Error && string.IsNullOrEmpty(ErrorBannerText))
        {
            ErrorBannerText = metrics.LastError ?? "Capture error.";
            HasError = true;
        }
        if (metrics.State != StreamState.Error && metrics.State != StreamState.Idle)
        {
            HasError = false;
        }

        // Keep the blur UI truthful when hotkeys or F11 changed state outside the Control Panel.
        if (metrics.BlurEnabled != _blurEnabled)
        {
            _blurEnabled = metrics.BlurEnabled;
            OnPropertyChanged(nameof(BlurEnabled));
            OnPropertyChanged(nameof(BlurToggleText));
        }
        if (metrics.BlurIntensity != _blurIntensity)
        {
            _blurIntensity = metrics.BlurIntensity;
            OnPropertyChanged(nameof(BlurIntensity));
            OnPropertyChanged(nameof(BlurIntensityText));
        }
    }

    public bool IsStreamWindowVisible => _streams.IsVisible;

    private void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ToastMessage = message;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void UpdateCommands()
    {
        StartStreamCommand.RaiseCanExecuteChanged();
        StopStreamCommand.RaiseCanExecuteChanged();
        PauseCommand.RaiseCanExecuteChanged();
        ResumeCommand.RaiseCanExecuteChanged();
        RetryCommand.RaiseCanExecuteChanged();
    }

    private void RefreshMonitors(bool selectSaved)
    {
        var previous = _selectedMonitor;
        var saved = _settings.Current.SelectedMonitorDevice;
        var monitors = MonitorService.Enumerate().Where(m => !m.IsVirtual).ToArray();
        _syncing = true;
        try
        {
            Monitors.Clear();
            foreach (var monitor in monitors) Monitors.Add(monitor);
            var desired = (previous is not null ? monitors.FirstOrDefault(m => m.DeviceName == previous.DeviceName) : null)
                          ?? (selectSaved && saved is not null ? monitors.FirstOrDefault(m => m.DeviceName == saved) : null)
                          ?? monitors.FirstOrDefault();
            _selectedMonitor = desired;
            OnPropertyChanged(nameof(SelectedMonitor));
        }
        finally
        {
            _syncing = false;
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush MakeBrush(byte r, byte g, byte b) => Freeze(Color.FromRgb(r, g, b));

    public void SetPanelActive(bool active)
    {
        if (active) _metricsTimer.Start();
        else _metricsTimer.Stop();
    }

    public void Shutdown()
    {
        _metricsTimer.Stop();
        _toastTimer.Stop();
        _power.StateChanged -= OnStateChanged;
        _power.StartingChanged -= OnStartingChanged;
        _power.ErrorOccurred -= OnErrorOccurred;
        _power.ToastRequested -= OnToastRequested;
        _power.DisplaysChanged -= OnDisplaysChanged;
        _settings.Changed -= OnSettingsChanged;
        _settings.Saved -= OnSettingsSaved;
        _hotkeys.HotkeyPressed -= OnHotkeyPressed;
        _streams.ClosedByUser -= OnStreamWindowClosed;
        AppLog.EntryAdded -= OnLogEntry;
        _discord.ShareConfirmedChanged -= OnDiscordShareChanged;
    }
}









