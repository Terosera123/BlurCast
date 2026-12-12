using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private SettingsService? _settings;
    private HotkeyService? _hotkeys;
    private PowerManager? _power;
    private DiscordIntegration? _discord;
    private StreamWindowController? _streams;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private bool _shuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _singleInstance = new Mutex(true, "Local\\BlurCast.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("BlurCast is already running. Open its Control Panel from the taskbar.",
                "BlurCast", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        AppLog.Initialize();
        AppLog.Info("=== BlurCast starting ===");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        try
        {
            _settings = new SettingsService();
            _power = new PowerManager(_settings);
            _hotkeys = new HotkeyService();
            _discord = new DiscordIntegration();
            VirtualDisplayService.Ensure();
            _streams = new StreamWindowController(_power, _settings);
            _viewModel = new MainViewModel(_settings, _hotkeys, _power, _discord, _streams);
            _mainWindow = new MainWindow(_viewModel);
            MainWindow = _mainWindow;
            _mainWindow.Closed += OnMainWindowClosed;

            _mainWindow.Show();
            _streams.Show(activate: false);
            _mainWindow.Activate();
            if (_settings.Current.StartMinimized)
                _mainWindow.WindowState = WindowState.Minimized;

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            if (e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase)))
            {
                Dispatcher.BeginInvoke(async () =>
                {
                    AppLog.Info("--autostart requested.");
                    await _viewModel.StartStreamAsync();
                }, DispatcherPriority.ApplicationIdle);
            }
            AppLog.Info("Application startup complete.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Fatal startup failure.", ex);
            MessageBox.Show($"BlurCast could not start.\n\n{ex.Message}\n\nLogs: {AppLog.DirectoryPath}",
                "BlurCast startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _power?.HandleDisplaySettingsChanged();
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (!_shuttingDown) Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;
        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch { /* ignore */ }
        try { _streams?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Stream shutdown warning: {ex.Message}"); }
        try { _power?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Power shutdown warning: {ex.Message}"); }
        try { _hotkeys?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Hotkey shutdown warning: {ex.Message}"); }
        try { _settings?.Dispose(); } catch (Exception ex) { AppLog.Warn($"Settings shutdown warning: {ex.Message}"); }
        try { _singleInstance?.ReleaseMutex(); } catch { /* ignore */ }
        _singleInstance?.Dispose();
        AppLog.Info("=== BlurCast exited ===");
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception.", e.Exception);
        try
        {
            MessageBox.Show($"BlurCast encountered an error.\n\n{e.Exception.Message}\n\nThe diagnostic log is in {AppLog.DirectoryPath}.",
                "BlurCast error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* ignore */ }
        e.Handled = true;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled background exception.", e.ExceptionObject as Exception);
    }
}









