using System.Text.Json;
using BlurCast.Core.Models;

namespace BlurCast.Core.Services;

/// <summary>
/// Loads and persists user settings in %LOCALAPPDATA%\BlurCast\settings.json.
/// Writes are debounced and atomic (temp file + move) to avoid corrupting the file on crash.
/// </summary>
public sealed class SettingsService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly object _sync = new();
    private readonly CancellationTokenSource _cts = new();
    private AppSettings _current;
    private Timer? _saveTimer;
    private bool _disposed;
    private bool _dirty;

    public SettingsService(string? baseDirectory = null)
    {
        BaseDirectory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlurCast");
        SettingsPath = Path.Combine(BaseDirectory, "settings.json");
        Directory.CreateDirectory(BaseDirectory);
        _current = Load();
    }

    public string BaseDirectory { get; }
    public string SettingsPath { get; }

    public AppSettings Current
    {
        get { lock (_sync) return _current; }
    }

    public event Action<AppSettings>? Changed;
    public event Action? Saved;

    public void Update(Action<AppSettings> mutate)
    {
        AppSettings next;
        lock (_sync)
        {
            next = _current.Clone();
            mutate(next);
            Normalize(next);
            if (JsonSerializer.Serialize(next, JsonOptions) == JsonSerializer.Serialize(_current, JsonOptions))
                return;
            _current = next;
            _dirty = true;
        }
        Changed?.Invoke(next);
        ScheduleSave();
    }

    public void Replace(AppSettings settings)
    {
        lock (_sync)
        {
            Normalize(settings);
            _current = settings;
            _dirty = true;
        }
        Changed?.Invoke(settings);
        ScheduleSave();
    }

    public void SaveNow()
    {
        AppSettings snapshot;
        lock (_sync)
        {
            if (!_dirty) return;
            snapshot = _current;
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(BaseDirectory);
            var temp = SettingsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(temp, SettingsPath, true);
            AppLog.Info($"Settings saved to {SettingsPath}.");
            Saved?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not save settings.", ex);
            lock (_sync) _dirty = true;
        }
    }

    private void ScheduleSave()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _saveTimer ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
            _saveTimer.Change(500, Timeout.Infinite);
        }
    }

    private AppSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            AppLog.Info("No settings file found; using defaults.");
            return new AppSettings();
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            Normalize(settings);
            AppLog.Info($"Settings loaded from {SettingsPath}.");
            return settings;
        }
        catch (Exception ex)
        {
            AppLog.Error("Settings file is unreadable; defaults will be used.", ex);
            try
            {
                var backup = SettingsPath + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(SettingsPath, backup, true);
                AppLog.Warn($"Corrupt settings backed up to {backup}.");
            }
            catch { /* ignore */ }
            return new AppSettings();
        }
    }

    public static void Normalize(AppSettings settings)
    {
        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        settings.BlurIntensity = Math.Clamp(settings.BlurIntensity, 0, 100);
        if (settings.TargetFps is not (30 or 60)) settings.TargetFps = 60;
        if (string.IsNullOrWhiteSpace(settings.SelectedMonitorDevice)) settings.SelectedMonitorDevice = null;
        if (!Enum.TryParse<CaptureEngine>(settings.CaptureEngine, true, out _)) settings.CaptureEngine = CaptureEngine.Auto.ToString();

        NormalizeHotkey(settings.Hotkeys, nameof(settings.Hotkeys.ToggleBlur), HotkeySettings.DefaultToggleBlur);
        NormalizeHotkey(settings.Hotkeys, nameof(settings.Hotkeys.ToggleStream), HotkeySettings.DefaultToggleStream);
        NormalizeHotkey(settings.Hotkeys, nameof(settings.Hotkeys.MaxBlur), HotkeySettings.DefaultMaxBlur);

        // Duplicate global hotkeys are impossible to register twice; restore the defaults for duplicates.
        var toggleStream = ParseOrDefault(settings.Hotkeys.ToggleStream, HotkeySettings.DefaultToggleStream);
        var maxBlur = ParseOrDefault(settings.Hotkeys.MaxBlur, HotkeySettings.DefaultMaxBlur);
        var toggleBlur = ParseOrDefault(settings.Hotkeys.ToggleBlur, HotkeySettings.DefaultToggleBlur);
        if (toggleBlur == toggleStream)
            settings.Hotkeys.ToggleStream = HotkeySettings.DefaultToggleStream.ToString();
        toggleStream = ParseOrDefault(settings.Hotkeys.ToggleStream, HotkeySettings.DefaultToggleStream);
        if (toggleBlur == maxBlur)
            settings.Hotkeys.MaxBlur = HotkeySettings.DefaultMaxBlur.ToString();
        maxBlur = ParseOrDefault(settings.Hotkeys.MaxBlur, HotkeySettings.DefaultMaxBlur);
        if (toggleStream == maxBlur)
            settings.Hotkeys.MaxBlur = HotkeySettings.DefaultMaxBlur.ToString();

        var w = settings.Windows;
        if (w.ControlWidth is < 900 or > 4000) w.ControlWidth = 1180;
        if (w.ControlHeight is < 640 or > 3000) w.ControlHeight = 800;
        if (w.StreamWidth is < 320 or > 7680) w.StreamWidth = 1280;
        if (w.StreamHeight is < 200 or > 4320) w.StreamHeight = 720;
        if (w.ControlLeft is < -20000 or > 20000) w.ControlLeft = null;
        if (w.ControlTop is < -20000 or > 20000) w.ControlTop = null;
        if (w.StreamLeft is < -20000 or > 20000) w.StreamLeft = null;
        if (w.StreamTop is < -20000 or > 20000) w.StreamTop = null;
    }

    private static void NormalizeHotkey(HotkeySettings h, string property, HotkeyBinding fallback)
    {
        var text = property switch
        {
            nameof(HotkeySettings.ToggleBlur) => h.ToggleBlur,
            nameof(HotkeySettings.ToggleStream) => h.ToggleStream,
            _ => h.MaxBlur
        };
        if (!HotkeyBinding.TryParse(text, out var binding) || !binding.IsSafeGlobalHotkey)
        {
            var value = fallback.ToString();
            switch (property)
            {
                case nameof(HotkeySettings.ToggleBlur): h.ToggleBlur = value; break;
                case nameof(HotkeySettings.ToggleStream): h.ToggleStream = value; break;
                default: h.MaxBlur = value; break;
            }
        }
    }

    private static HotkeyBinding ParseOrDefault(string text, HotkeyBinding fallback) =>
        HotkeyBinding.TryParse(text, out var b) ? b : fallback;

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        SaveNow();
        _saveTimer?.Dispose();
        _cts.Cancel();
        _cts.Dispose();
    }
}


