using System.Diagnostics;

namespace BlurCast.Core.Services;

/// <summary>
/// Discord integration uses only supported public mechanisms: launching Discord and presenting the
/// user with exact steps. The tray build keeps the capture window off-screen and uses the Windows
/// screen-capture privacy records to detect when Discord starts/stops a WGC session; no injection
/// or hidden Discord process monitoring is performed. If Discord changes its capture internals,
/// the manual F10/tray controls remain available.
/// </summary>
public sealed class DiscordIntegration
{
    public IReadOnlyList<string> ShareSteps { get; } = new[]
    {
        "BlurCast is already running hidden in the notification area.",
        "Open Discord and join a voice channel or call.",
        "Press the screen-share button, then choose \"Window\".",
        "Select \"BlurCast Stream Window\" — it is invisible on your desktop.",
        "Click Share; capture auto-starts when Discord's share is detected (or press F10).",
        "Use F9 to blur, F11 for maximum blur, F10 to start or stop capture."
    };

    public bool IsShareConfirmed { get; private set; }

    public event EventHandler<bool>? ShareConfirmedChanged;

    public void SetShareConfirmed(bool confirmed)
    {
        if (IsShareConfirmed == confirmed) return;
        IsShareConfirmed = confirmed;
        AppLog.Info($"Discord share manually confirmed={confirmed}.");
        ShareConfirmedChanged?.Invoke(this, confirmed);
    }

    public bool TryOpenDiscord(out string? error)
    {
        error = null;
        try
        {
            Process.Start(new ProcessStartInfo("discord://") { UseShellExecute = true });
            AppLog.Info("Discord opened via discord:// URI.");
            return true;
        }
        catch (Exception ex)
        {
            error = "Could not launch Discord. Open it manually and select BlurCast Stream Window as a window share.";
            AppLog.Warn($"Opening Discord failed: {ex.Message}");
            return false;
        }
    }
}

