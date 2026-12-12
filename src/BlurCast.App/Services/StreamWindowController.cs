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
    private long _primeUntilTicks;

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
        _power.OutputReady += OnOutputReady;
    }

    private void OnOutputReady(object? sender, OutputInfo output)
    {
        if (_window is null) return;
        // Always create/start the prime timer on the WPF dispatcher; OutputReady can be raised
        // from a worker thread, where a DispatcherTimer would never tick.
        _window.Dispatcher.InvokeAsync(() =>
        {
            if (_window is null) return;
            _primeUntilTicks = Environment.TickCount64 + 16;
            ParkAtScreenEdge(_window);
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(24)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_window is not null) ParkAtScreenEdge(_window);
            };
            timer.Start();
        });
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

    private void ParkAtScreenEdge(Window window)
    {
        if (!window.IsVisible) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Use physical virtual-screen metrics + Win32 positioning. WPF Window.Left and
        // MonitorService bounds are in different DPI spaces; mixing them placed the window
        // inside the second monitor. GetSystemMetrics returns physical pixels for this
        // PerMonitorV2 process, and SetWindowPos expects physical pixels.
        //
        // WGC/DWM does not build a usable surface for a window that is parked almost entirely
        // outside the desktop (Discord would receive black frames). One short frame with a
        // 100px strip visible primes the compositor; immediately afterwards only the 2px
        // sliver remains. The 24ms prime is effectively imperceptible but essential.
        var prime = Environment.TickCount64 < _primeUntilTicks;
        var right = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN) +
                    NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var x = prime ? right - 100 : right - 2;
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        TaskbarHelper.RemoveTab(hwnd);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _parkTimer.Stop();
        try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { /* ignore */ }
        try { _power.OutputReady -= OnOutputReady; } catch { /* ignore */ }
        if (_window is not null)
        {
            _window.Loaded -= OnWindowLoaded;
            try { _window.Shutdown(); } catch { /* ignore */ }
            _window = null;
        }
    }
}











