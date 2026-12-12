using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BlurCast.App.ViewModels;
using BlurCast.Core.Interop;
using BlurCast.Core.Services;

namespace BlurCast.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _geometrySaveTimer;

    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        _settings = viewModel.Settings;
        InitializeComponent();
        DataContext = viewModel;
        Loaded += OnLoaded;
        Closing += OnClosing;
        LocationChanged += OnGeometryChanged;
        SizeChanged += OnGeometryChanged;
        _geometrySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _geometrySaveTimer.Tick += (_, _) => SaveGeometry();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowUtilities.ApplyDarkWindowFrame(hwnd);
        WindowUtilities.ExcludeFromCapture(hwnd);
        RestoreGeometry();
        if (_settings.Current.Windows.ControlLeft is null || _settings.Current.Windows.ControlTop is null)
            CenterOnPrimaryMonitor(hwnd);
        AppLog.Info("Control Panel loaded and excluded from screen capture.");
    }

    private static void CenterOnPrimaryMonitor(IntPtr hwnd)
    {
        try
        {
            var primary = MonitorService.Primary();
            if (primary is null || !NativeMethods.GetWindowRect(hwnd, out var rect)) return;
            var width = rect.Width;
            var height = rect.Height;
            var x = primary.WorkArea.X + (primary.WorkArea.Width - width) / 2;
            var y = primary.WorkArea.Y + (primary.WorkArea.Height - height) / 2;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not center Control Panel on primary monitor: {ex.Message}");
        }
    }

    private void RestoreGeometry()
    {
        var w = _settings.Current.Windows;
        if (w.ControlWidth is >= 900 and <= 4000) Width = w.ControlWidth;
        if (w.ControlHeight is >= 640 and <= 3000) Height = w.ControlHeight;
        if (w.ControlLeft is { } left && w.ControlTop is { } top)
        {
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
            if (left > virtualLeft - Width + 80 && left < virtualRight - 80 &&
                top > virtualTop - 40 && top < virtualBottom - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }
        if (w.ControlMaximized) WindowState = WindowState.Maximized;
    }

    private void OnGeometryChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized) return;
        _geometrySaveTimer.Stop();
        _geometrySaveTimer.Start();
    }

    private void SaveGeometry()
    {
        if (!IsLoaded) return;
        var bounds = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, ActualWidth, ActualHeight);
        if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
            return;
        _settings.Update(s =>
        {
            s.Windows.ControlLeft = bounds.Left;
            s.Windows.ControlTop = bounds.Top;
            s.Windows.ControlWidth = bounds.Width;
            s.Windows.ControlHeight = bounds.Height;
            s.Windows.ControlMaximized = WindowState == WindowState.Maximized;
        });
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _geometrySaveTimer.Stop();
        SaveGeometry();
        _settings.SaveNow();
        if (AllowClose)
        {
            AppLog.Info("Control Panel closing for application exit.");
            return;
        }
        // Closing the panel only hides it; BlurCast keeps running in the notification area.
        e.Cancel = true;
        Hide();
        AppLog.Info("Control Panel hidden to tray.");
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void HotkeyBox_CaptureStarted(object sender, EventArgs e) => _viewModel.BeginHotkeyCapture();

    private void HotkeyBox_CaptureEnded(object sender, EventArgs e) => _viewModel.EndHotkeyCapture();
}


