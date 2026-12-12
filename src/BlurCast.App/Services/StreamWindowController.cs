using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>
/// Owns the Stream Window that Discord uses as a window-capture source. The window is kept
/// visible to DWM/WGC (Discord's picker needs a normal top-level window) but only a 1-pixel
/// sliver is on-screen, so the operator never sees the demo window.
/// </summary>
public sealed class StreamWindowController : IDisposable
{
    private readonly PowerManager _power;
    private readonly SettingsService _settings;
    private readonly System.Windows.Threading.DispatcherTimer _parkTimer;
    private Views.StreamWindow? _window;
    private bool _disposed;

    public StreamWindowController(PowerManager power, SettingsService settings)
    {
        _power = power;
        _settings = settings;
        _parkTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _parkTimer.Tick += (_, _) =>
        {
            if (_window is { IsVisible: true } window) ParkAtScreenEdge(window);
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public bool IsVisible => _window?.IsVisible == true;

    public Views.StreamWindow EnsureWindow()
    {
        if (_window is not null) return _window;
        _window = new Views.StreamWindow(_power, _settings)
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000
        };
        _window.Loaded += OnWindowLoaded;
        return _window;
    }

    /// <summary>Creates/shows the captureable window at the screen edge. Safe to call repeatedly.</summary>
    public void PrepareForDiscord()
    {
        if (_disposed) return;
        var window = EnsureWindow();
        if (!window.IsVisible)
        {
            window.Show();
        }
        ParkAtScreenEdge(window);
        _parkTimer.Start();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) TaskbarHelper.RemoveTab(hwnd);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null) ParkAtScreenEdge(_window);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_window is null) return;
        _window.Dispatcher.BeginInvoke(() => ParkAtScreenEdge(_window));
    }

    private static void ParkAtScreenEdge(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var monitor = MonitorService.Primary();
        if (monitor is null) return;
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var width = Math.Max(640, rect.Width);
        var height = Math.Max(360, rect.Height);
        // One pixel of the window remains at the right edge; the rest is outside the desktop.
        // DWM still composes it, so WGC/Discord receive live frames while the operator sees only
        // an inconspicuous 1px sliver.
        var x = monitor.Bounds.Right - 1;
        var y = monitor.Bounds.Y;
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        TaskbarHelper.RemoveTab(hwnd);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _parkTimer.Stop();
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { /* ignore */ }
        if (_window is not null)
        {
            _window.Loaded -= OnWindowLoaded;
            try { _window.Shutdown(); } catch { /* ignore */ }
            _window = null;
        }
    }
}



