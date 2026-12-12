using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Application = System.Windows.Application;
using Microsoft.Win32;
using BlurCast.App.Services;
using BlurCast.App.ViewModels;
using BlurCast.App.Views;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private EventWaitHandle? _showUiEvent;
    private EventWaitHandle? _exitEvent;
    private Thread? _showUiListener;
    private SettingsService? _settings;
    private HotkeyService? _hotkeys;
    private PowerManager? _power;
    private DiscordIntegration? _discord;
    private DiscordShareDetector? _shareDetector;
    private StreamWindowController? _streams;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private TrayIconService? _tray;
    private bool _shuttingDown;
    private bool _ownsMutex;
    private bool _autoStarted;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _showUiEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\BlurCast.ShowUi");
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\BlurCast.Exit");
        _singleInstance = new Mutex(true, "Local\\BlurCast.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                if (e.Args.Any(a => string.Equals(a, "--exit", StringComparison.OrdinalIgnoreCase)))
                    _exitEvent.Set();
                else
                    _showUiEvent.Set();
            }
            catch { /* ignore */ }
            _showUiEvent.Dispose();
            _exitEvent.Dispose();
            _singleInstance.Dispose();
            Shutdown();
            return;
        }
        _ownsMutex = true;

        AppLog.Initialize();
        AppLog.Info("=== BlurCast starting (tray mode) ===");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        try
        {
            _settings = new SettingsService();
            _power = new PowerManager(_settings);
            _hotkeys = new HotkeyService();
            _discord = new DiscordIntegration();
            _streams = new StreamWindowController(_power, _settings);
            _viewModel = new MainViewModel(_settings, _hotkeys, _power, _discord, _streams);
            _mainWindow = new MainWindow(_viewModel);
            MainWindow = _mainWindow;

            // The tray is the primary UI. The Control Panel stays hidden until the user opens it.
            _streams.PrepareForDiscord();
            StartupService.SetEnabled(_settings.Current.LaunchAtStartup);
            _tray = new TrayIconService(
                open: ShowControlPanel,
                toggleStream: ToggleStream,
                pauseResume: TogglePause,
                toggleBlur: () => _viewModel?.ToggleBlurCommand.Execute(null),
                maxBlur: () => _viewModel?.MaxBlurCommand.Execute(null),
                openLogs: () => _viewModel?.OpenLogsCommand.Execute(null),
                exit: RequestExit,
                setLaunchAtStartup: SetLaunchAtStartup,
                setAutoShare: SetAutoShare);

            _power.StateChanged += (_, _) =>
            {
                if (_power is not null && !_power.IsStreamActive) _autoStarted = false;
                UpdateTray();
            };
            _power.StartingChanged += (_, _) => UpdateTray();
            _settings.Changed += _ => UpdateTray();

            _shareDetector = new DiscordShareDetector();
            _shareDetector.SharingChanged += OnDiscordSharingChanged;
            _shareDetector.Start();

            _showUiListener = new Thread(ShowUiListenerLoop)
            {
                IsBackground = true,
                Name = "BlurCast.ShowUi"
            };
            _showUiListener.Start();

            SessionEnding += OnSessionEnding;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            UpdateTray();

            if (e.Args.Any(a => string.Equals(a, "--open", StringComparison.OrdinalIgnoreCase)))
                Dispatcher.BeginInvoke(ShowControlPanel, DispatcherPriority.ApplicationIdle);

            if (e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase)))
            {
                Dispatcher.BeginInvoke(async () =>
                {
                    AppLog.Info("--autostart requested.");
                    await _viewModel.StartStreamAsync();
                    var ok = _viewModel.CanStop;
                    _autoStarted = false;
                    AppLog.Info(ok ? "--autostart stream started." : "--autostart stream failed.");
                    UpdateTray();
                }, DispatcherPriority.ApplicationIdle);
            }

            AppLog.Info("Application startup complete; Control Panel hidden, tray icon active.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Fatal startup failure.", ex);
            System.Windows.MessageBox.Show($"BlurCast could not start.\n\n{ex.Message}\n\nLogs: {AppLog.DirectoryPath}",
                "BlurCast startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ShowUiListenerLoop()
    {
        while (!_shuttingDown)
        {
            try
            {
                var handles = new WaitHandle?[] { _showUiEvent, _exitEvent };
                var signalled = WaitHandle.WaitAny(handles!, 500);
                if (signalled == 0)
                    Dispatcher.BeginInvoke(ShowControlPanel);
                else if (signalled == 1)
                    Dispatcher.BeginInvoke(RequestExit);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLog.Debug($"Show-UI listener: {ex.Message}");
                return;
            }
        }
    }

    private void ShowControlPanel()
    {
        if (_shuttingDown || _mainWindow is null) return;
        try
        {
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not show Control Panel: {ex.Message}");
        }
    }

    private void ToggleStream()
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await _viewModel!.ToggleStreamAsync();
                _autoStarted = false;
                UpdateTray();
            }
            catch (Exception ex)
            {
                AppLog.Error("Tray stream toggle failed.", ex);
            }
        });
    }

    private void TogglePause()
    {
        if (_power is null) return;
        if (_power.State == StreamState.Paused)
            _viewModel?.ResumeCommand.Execute(null);
        else
            _viewModel?.PauseCommand.Execute(null);
        UpdateTray();
    }

    private void SetLaunchAtStartup(bool enabled)
    {
        if (_settings is null) return;
        _settings.Update(s => s.LaunchAtStartup = enabled);
        StartupService.SetEnabled(enabled);
        _viewModel?.OnExternalSettingsChanged();
        UpdateTray();
    }

    private void SetAutoShare(bool enabled)
    {
        if (_settings is null) return;
        _settings.Update(s => s.AutoStartOnDiscordShare = enabled);
        _viewModel?.OnExternalSettingsChanged();
        UpdateTray();
    }

    private void OnDiscordSharingChanged(object? sender, bool sharing)
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                AppLog.Info($"Discord share state: {(sharing ? "started" : "ended")}.");
                if (sharing)
                {
                    if (_settings?.Current.AutoStartOnDiscordShare != true) return;
                    if (_power is null || _power.IsStreamActive || _power.IsStarting) return;
                    _streams?.PrepareForDiscord();
                    await _viewModel!.StartStreamAsync();
                    var ok = _power?.IsStreamActive == true;
                    _autoStarted = ok;
                    AppLog.Info(ok
                        ? "Capture auto-started because a Discord share was detected."
                        : "Discord share detected, but capture could not start.");
                }
                else if (_autoStarted)
                {
                    if (_power?.IsStreamActive == true)
                        _power.Stop("Discord share ended.");
                    _autoStarted = false;
                }
                UpdateTray();
            }
            catch (Exception ex)
            {
                AppLog.Error("Discord share automation failed.", ex);
            }
        });
    }

    private void UpdateTray()
    {
        if (_tray is null || _power is null || _settings is null) return;
        var state = _power.State switch
        {
            StreamState.Idle => "idle",
            StreamState.Capturing => "live",
            StreamState.Blurred => "blurred",
            StreamState.Paused => "paused",
            StreamState.Error => "error",
            _ => "idle"
        };
        _tray.Update(new TrayState(
            StreamActive: _power.IsStreamActive,
            Paused: _power.State == StreamState.Paused,
            BlurEnabled: _power.IsBlurEnabled,
            BlurIntensity: _settings.Current.BlurIntensity,
            LaunchAtStartup: _settings.Current.LaunchAtStartup,
            AutoStartOnDiscordShare: _settings.Current.AutoStartOnDiscordShare,
            StateText: state,
            DiscordSharing: _shareDetector?.IsSharing == true));
    }

    private void RequestExit()
    {
        AppLog.Info("Exit requested from tray.");
        if (_mainWindow is not null) _mainWindow.AllowClose = true;
        Shutdown();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _power?.HandleDisplaySettingsChanged();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (_mainWindow is not null) _mainWindow.AllowClose = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { /* ignore */ }
        try { _shareDetector?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Discord detector shutdown warning: {ex.Message}"); }
        try { _tray?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Tray shutdown warning: {ex.Message}"); }
        try { _viewModel?.Shutdown(); } catch (Exception ex) { AppLog.Warn($"View-model shutdown warning: {ex.Message}"); }
        try
        {
            if (_mainWindow is not null)
            {
                _mainWindow.AllowClose = true;
                _mainWindow.Close();
            }
        }
        catch (Exception ex) { AppLog.Warn($"Control Panel shutdown warning: {ex.Message}"); }
        try { _streams?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Stream shutdown warning: {ex.Message}"); }
        try { _power?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Power shutdown warning: {ex.Message}"); }
        try { _hotkeys?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Hotkey shutdown warning: {ex.Message}"); }
        try { _settings?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Settings shutdown warning: {ex.Message}"); }
        try { _showUiEvent?.Dispose(); } catch { /* ignore */ }
        try { _exitEvent?.Dispose(); } catch { /* ignore */ }
        try { if (_ownsMutex) _singleInstance?.ReleaseMutex(); } catch { /* ignore */ }
        _singleInstance?.Dispose();
        AppLog.Info("=== BlurCast exited ===");
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception.", e.Exception);
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled background exception.", e.ExceptionObject as Exception);
    }
}






