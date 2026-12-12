using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BlurCast.App.Services;

/// <summary>Tells whether a Discord client currently owns the foreground window.</summary>
public static class DiscordActivity
{
    private static readonly string[] ProcessNames = { "Discord", "DiscordPTB", "DiscordCanary" };

    public static bool IsForeground()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;

            using var process = Process.GetProcessById((int)pid);
            return IsDiscordProcessName(process.ProcessName);
        }
        catch
        {
            // Foreground detection is best-effort; a failure just keeps the display detached.
        }
        return false;
    }

    public static bool IsDiscordProcessName(string name) =>
        ProcessNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Title of the current foreground window, used to notice Discord opening its share picker.</summary>
    public static string ForegroundTitle()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return string.Empty;
            var buffer = new System.Text.StringBuilder(256);
            GetWindowText(hwnd, buffer, buffer.Capacity);
            return buffer.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
