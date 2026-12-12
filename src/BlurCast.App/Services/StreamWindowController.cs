using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>
/// Owns the Stream Window that Discord uses as a window-capture source. The window is kept
/// visible to DWM/WGC (Discord's picker needs a normal top-level window) but only a tiny
/// sliver remains at the far right edge of the virtual desktop, so the operator never sees
/// the demo window itself.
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

    /// <summary>Creates/shows the captureable window at the far screen edge. Safe to call repeatedly.</summary>
    public void PrepareForDiscord()
    {
        if (_disposed) return;
        var window = EnsureWindow();
        if (!window.IsVisible) window.Show();
        ParkAtScreenEdge(window);
        _parkTimer.Start();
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
        if (!window.IsVisible) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // WPF coordinates are DIPs and convert correctly for per-monitor DPI. The earlier
        // Win32 SetWindowPos used physical coordinates together with DIP-computed monitor
        // bounds; that placed the large window inside the second monitor, where the operator
        // could see it. Compute the far-right edge of the virtual desktop in WPF coordinates
        // instead and leave only a 2-DIP sliver visible. The rest is outside every monitor.
        var right = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        var top = SystemParameters.VirtualScreenTop;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = right - 2;
        window.Top = top;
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
