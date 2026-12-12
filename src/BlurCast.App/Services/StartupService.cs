using BlurCast.Core.Services;
using Microsoft.Win32;

namespace BlurCast.App.Services;

/// <summary>Manages the per-user Windows "Run at login" entry (no admin rights required).</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BlurCast";

    public static string Command
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return string.Empty;
            return $"\"{exe}\" --startup";
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;
            if (enabled)
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            AppLog.Info(enabled
                ? "Windows startup entry enabled."
                : "Windows startup entry disabled.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not update the Windows startup entry: {ex.Message}");
        }
    }
}

