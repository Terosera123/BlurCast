using System.Diagnostics;

namespace BlurCast.Core.Services;

/// <summary>
/// Discord integration deliberately uses only supported public mechanisms: launching Discord and
/// presenting the user with exact manual steps. Discord does not expose a public API that reports
/// whether another application's window is currently being screen-shared, so there is no reliable
/// way to detect the start/end of a share. We do not inspect processes or inject into Discord.
/// </summary>
public sealed class DiscordIntegration
{
    public IReadOnlyList<string> ShareSteps { get; } = new[]
    {
        "Open Discord and join a voice channel or call.",
        "Press the screen-share button, then choose \"Window\".",
        "Select \"BlurCast Stream Window\" from the window list.",
        "Click Share. BlurCast keeps the original desktop untouched.",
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
