using BlurCast.Core.Services;
using BlurCast.Core.Interop;
using static BlurCast.Core.Interop.NativeMethods;

namespace BlurCast.Core.Interop;

public static class WindowUtilities
{
    /// <summary>
    /// Asks Windows to omit this window from screen captures (Windows 10 2004+).
    /// Used for the Control Panel so BlurCast never mirrors its own UI.
    /// </summary>
    public static bool ExcludeFromCapture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
            {
                AppLog.Info("Control Panel excluded from screen capture (WDA_EXCLUDEFROMCAPTURE).");
                return true;
            }
            AppLog.Warn($"WDA_EXCLUDEFROMCAPTURE failed (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}); trying WDA_MONITOR.");
            if (SetWindowDisplayAffinity(hwnd, WDA_MONITOR))
            {
                AppLog.Info("Control Panel hidden from captures with WDA_MONITOR.");
                return true;
            }
            AppLog.Warn("Could not set capture exclusion on the Control Panel.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Capture exclusion failed.", ex);
        }
        return false;
    }

    public static void ApplyDarkWindowFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            var corners = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
        }
        catch (Exception ex)
        {
            AppLog.Debug($"DWM attributes unavailable: {ex.Message}");
        }
    }

    public static void MoveWindowPixels(IntPtr hwnd, int x, int y, int width, int height, bool show = true)
    {
        if (hwnd == IntPtr.Zero) return;
        uint flags = SWP_NOZORDER | SWP_NOACTIVATE | (show ? (uint)SWP_SHOWWINDOW : 0);
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, flags);
    }

    public static double GetWindowScale(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }
}




