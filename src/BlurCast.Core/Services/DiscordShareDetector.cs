using System.Diagnostics;
using Microsoft.Win32;

namespace BlurCast.Core.Services;

/// <summary>
/// Detects a live Discord screen-capture session through the Windows capability-access privacy
/// records. Windows stores a start/stop timestamp for each Windows Graphics Capture session under
/// HKCU\...\CapabilityAccessManager\ConsentStore\graphicsCaptureProgrammatic and
/// graphicsCaptureWithoutBorder. A missing/zero stop time means the session is still live.
///
/// This is a best-effort, documented Windows privacy record — not process inspection or injection.
/// If Discord changes its capture stack the detector simply stays quiet; the tray and F10 remain
/// manual fallbacks.
/// </summary>
public sealed class DiscordShareDetector : IDisposable
{
    private const string ConsentRoot =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    private static readonly string[] Stores =
    {
        "graphicsCaptureProgrammatic",
        "graphicsCaptureWithoutBorder"
    };

    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;
    private bool _disposed;
    private bool _lastState;

    public event EventHandler<bool>? SharingChanged;

    public bool IsSharing => Volatile.Read(ref _lastState);
    public bool IsSupported => true;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread is not null) return;
        _thread = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "BlurCast.DiscordShareDetector",
            Priority = ThreadPriority.BelowNormal
        };
        _thread.Start();
    }

    private void PollLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            var state = false;
            try
            {
                state = HasLiveDiscordCapture();
            }
            catch (Exception ex)
            {
                AppLog.Debug($"Discord share detector: {ex.Message}");
            }

            if (state != _lastState)
            {
                _lastState = state;
                AppLog.Info(state
                    ? "Discord screen-capture session detected."
                    : "Discord screen-capture session ended.");
                try { SharingChanged?.Invoke(this, state); } catch (Exception ex) { AppLog.Warn($"Discord share handler failed: {ex.Message}"); }
            }

            try { token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(1200)); }
            catch (ObjectDisposedException) { break; }
        }
    }

    private static bool HasLiveDiscordCapture()
    {
        // A live timestamp can survive a crashed Discord update; only trust it while Discord runs.
        if (Process.GetProcessesByName("Discord").Length == 0) return false;

        using var root = Registry.CurrentUser.OpenSubKey(ConsentRoot);
        if (root is null) return false;

        foreach (var storeName in Stores)
        {
            using var store = root.OpenSubKey(storeName);
            if (store is null) continue;

            foreach (var name in store.GetSubKeyNames())
            {
                using var entry = store.OpenSubKey(name);
                if (entry is null) continue;

                if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var program in entry.GetSubKeyNames())
                    {
                        if (!program.Contains("discord", StringComparison.OrdinalIgnoreCase)) continue;
                        using var programKey = entry.OpenSubKey(program);
                        if (programKey is not null && IsLive(programKey)) return true;
                    }
                    continue;
                }

                // Packaged Discord (if Microsoft Store build) stores its state directly on the key.
                if (name.Contains("discord", StringComparison.OrdinalIgnoreCase) && IsLive(entry))
                    return true;
            }
        }

        return false;
    }

    private static bool IsLive(RegistryKey key)
    {
        try
        {
            var start = ReadTimestamp(key.GetValue("LastUsedTimeStart"));
            var stop = ReadTimestamp(key.GetValue("LastUsedTimeStop"));
            return start > 0 && stop == 0;
        }
        catch
        {
            return false;
        }
    }

    private static long ReadTimestamp(object? value) => value switch
    {
        long l => l,
        int i => i,
        byte[] bytes when bytes.Length == 8 => BitConverter.ToInt64(bytes, 0),
        _ => 0
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _thread?.Join(1500); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

