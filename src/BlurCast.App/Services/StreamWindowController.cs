using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>Owns the independent Stream Window, its placement and its saved geometry.</summary>
public sealed class StreamWindowController : IDisposable
{
    private readonly PowerManager _power;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _saveTimer;
    private Views.StreamWindow? _window;
    private bool _disposed;
    private bool _suppressGeometrySave;

    public StreamWindowController(PowerManager power, SettingsService settings)
    {
        _power = power;
        _settings = settings;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) => SaveGeometryNow();
    }

    public event EventHandler? ClosedByUser;

    public bool IsVisible => _window?.IsVisible == true;

    public Views.StreamWindow EnsureWindow()
    {
        if (_window is not null) return _window;

        _window = new Views.StreamWindow(_power, _settings);
        var w = _settings.Current.Windows;
        if (w.StreamWidth is >= 320 and <= 7680) _window.Width = w.StreamWidth;
        if (w.StreamHeight is >= 200 and <= 4320) _window.Height = w.StreamHeight;
        if (w.StreamLeft is { } left && w.StreamTop is { } top)
        {
            _window.WindowStartupLocation = WindowStartupLocation.Manual;
            _window.Left = left;
            _window.Top = top;
        }
        _window.Loaded += OnWindowLoaded;
        _window.LocationChanged += OnGeometryChanged;
        _window.SizeChanged += OnGeometryChanged;
        _window.ClosedByUser += OnClosedByUser;
        return _window;
    }

    public void Show(bool activate = true)
    {
        if (_disposed) return;
        var window = EnsureWindow();
        if (!window.IsVisible)
        {
            window.Show();
            if (activate) window.Activate();
        }
        else if (activate)
        {
            window.Activate();
        }
        RemoveTaskbarTab(window);
    }

    public void Hide()
    {
        _window?.Hide();
    }

    /// <summary>
    /// Fully releases the WPF Stream Window while idle. It is recreated on the next attach,
    /// which saves tens of megabytes of WPF/render resources between streams.
    /// </summary>
    public void DestroyWindow()
    {
        _saveTimer.Stop();
        var window = _window;
        if (window is null) return;
        SaveGeometryNow();
        _window = null;
        try
        {
            window.Loaded -= OnWindowLoaded;
            window.LocationChanged -= OnGeometryChanged;
            window.SizeChanged -= OnGeometryChanged;
            window.ClosedByUser -= OnClosedByUser;
            window.AllowClose = true;
            window.Shutdown();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Stream Window destruction warning: {ex.Message}");
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is null) return;
        var virtualMonitor = MonitorService.Enumerate().FirstOrDefault(m => m.IsVirtual);
        if (virtualMonitor is not null)
        {
            MoveToMonitor(_window, virtualMonitor);
            SaveGeometryNow();
            return;
        }
        var w = _settings.Current.Windows;
        if (w.StreamLeft is null || w.StreamTop is null)
            CenterOnMonitor(ChooseInitialMonitor());
        SaveGeometryNow();
    }

    /// <summary>
    /// Keeps the Stream Window off the captured monitor when another monitor exists, avoiding a
    /// recursive mirror of the stream inside the source desktop. Windows offers no public API to
    /// exclude an arbitrary capturable window from monitor capture, so placement is the mitigation.
    /// </summary>
    public bool ParkAwayFrom(MonitorDescriptor captureMonitor)
    {
        Show(activate: false);
        var window = _window;
        if (window is null) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;

        var current = MonitorService.FromWindow(hwnd);
        if (current is null || current.Handle != captureMonitor.Handle) return true;

        var monitors = MonitorService.Enumerate();
        var virtualTarget = monitors.FirstOrDefault(m => m.IsVirtual && m.Handle != captureMonitor.Handle);
        if (virtualTarget is not null)
        {
            MoveToMonitor(window, virtualTarget);
            AppLog.Info($"Stream Window placed on virtual display {virtualTarget.DeviceName}; it is not visible to the operator.");
            return true;
        }

        var target = monitors.FirstOrDefault(m => !m.IsVirtual && m.Handle != captureMonitor.Handle);
        if (target is null)
        {
            AppLog.Warn("Stream Window is on the captured display and no second monitor is available; recursive mirroring is unavoidable.");
            return false;
        }

        MoveToMonitor(window, target);
        AppLog.Info($"Stream Window parked on {target.DeviceName} to avoid self-capture.");
        return true;
    }

    public bool IsOnMonitor(MonitorDescriptor monitor)
    {
        if (_window is null) return false;
        var hwnd = new WindowInteropHelper(_window).Handle;
        return hwnd != IntPtr.Zero && MonitorService.FromWindow(hwnd)?.Handle == monitor.Handle;
    }

    /// <summary>Shows the Stream Window and places it on the currently attached virtual monitor.</summary>
    public bool PlaceOnVirtualDisplay()
    {
        var monitor = MonitorService.Enumerate().FirstOrDefault(m => m.IsVirtual);
        if (monitor is null) return false;
        Show(activate: false);
        if (_window is null) return false;
        MoveToMonitor(_window, monitor);
        return true;
    }

    private MonitorDescriptor? ChooseInitialMonitor()
    {
        var selected = MonitorService.FindByDeviceName(_settings.Current.SelectedMonitorDevice);
        var monitors = MonitorService.Enumerate();
        return monitors.FirstOrDefault(m => m.IsVirtual) ??
               monitors.FirstOrDefault(m => m.Handle != selected?.Handle && !m.IsPrimary) ??
               monitors.FirstOrDefault(m => m.Handle != selected?.Handle) ??
               monitors.FirstOrDefault(m => !m.IsPrimary) ??
               monitors.FirstOrDefault();
    }

    private void CenterOnMonitor(MonitorDescriptor? monitor)
    {
        if (_window is null || monitor is null) return;
        MoveToMonitor(_window, monitor);
    }

    private void MoveToMonitor(Window window, MonitorDescriptor monitor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var width = Math.Max(640, rect.Width);
        var height = Math.Max(360, rect.Height);
        var maxWidth = monitor.IsVirtual ? monitor.Bounds.Width : (int)(monitor.WorkArea.Width * 0.9);
        var maxHeight = monitor.IsVirtual ? monitor.Bounds.Height : (int)(monitor.WorkArea.Height * 0.9);
        if (monitor.IsVirtual)
        {
            // Fill the private virtual monitor for the best quality; the operator cannot see it.
            width = maxWidth;
            height = maxHeight;
        }
        else
        {
            if (width > maxWidth) width = maxWidth;
            if (height > maxHeight) height = maxHeight;
        }
        var x = monitor.WorkArea.X + (monitor.WorkArea.Width - width) / 2;
        var y = monitor.WorkArea.Y + (monitor.WorkArea.Height - height) / 2;
        _suppressGeometrySave = true;
        try
        {
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            TaskbarHelper.RemoveTab(hwnd);
        }
        finally
        {
            _suppressGeometrySave = false;
        }
    }

    private static void RemoveTaskbarTab(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) TaskbarHelper.RemoveTab(hwnd);
    }

    private void OnGeometryChanged(object? sender, EventArgs e)
    {
        if (_suppressGeometrySave || _window is null || _window.WindowState == WindowState.Minimized) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveGeometryNow()
    {
        if (_window is null) return;
        var window = _window;
        var w = window.RestoreBounds;
        if (w.Width <= 0 || w.Height <= 0) return;
        _settings.Update(s =>
        {
            s.Windows.StreamLeft = w.Left;
            s.Windows.StreamTop = w.Top;
            s.Windows.StreamWidth = w.Width;
            s.Windows.StreamHeight = w.Height;
            s.Windows.StreamMaximized = window.WindowState == WindowState.Maximized;
        });
    }

    private void OnClosedByUser(object? sender, EventArgs e)
    {
        ClosedByUser?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _saveTimer.Stop();
        if (_window is not null)
        {
            _window.Loaded -= OnWindowLoaded;
            _window.LocationChanged -= OnGeometryChanged;
            _window.SizeChanged -= OnGeometryChanged;
            _window.ClosedByUser -= OnClosedByUser;
            try { _window.Shutdown(); } catch { /* ignore */ }
            _window = null;
        }
    }
}




