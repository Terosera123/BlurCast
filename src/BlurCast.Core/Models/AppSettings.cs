using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlurCast.Core.Models;

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string? SelectedMonitorDevice { get; set; }
    public int BlurIntensity { get; set; } = 55;
    public bool BlurEnabled { get; set; } = true;
    public int TargetFps { get; set; } = 60;
    public string CaptureEngine { get; set; } = "Auto";
    public bool CaptureCursor { get; set; } = true;
    public bool AutoParkStreamWindow { get; set; } = true;
    public bool StreamAlwaysOnTop { get; set; }
    public bool ShowStreamOverlay { get; set; } = true;
    public bool AutoRetryCapture { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool LaunchAtStartup { get; set; } = true;
    public bool AutoStartOnDiscordShare { get; set; } = true;
    public HotkeySettings Hotkeys { get; set; } = new();
    public WindowSettings Windows { get; set; } = new();

    [JsonIgnore]
    public HotkeyBinding ToggleBlurKey => HotkeyBinding.TryParse(Hotkeys.ToggleBlur, out var b) ? b : HotkeySettings.DefaultToggleBlur;

    [JsonIgnore]
    public HotkeyBinding ToggleStreamKey => HotkeyBinding.TryParse(Hotkeys.ToggleStream, out var b) ? b : HotkeySettings.DefaultToggleStream;

    [JsonIgnore]
    public HotkeyBinding MaxBlurKey => HotkeyBinding.TryParse(Hotkeys.MaxBlur, out var b) ? b : HotkeySettings.DefaultMaxBlur;

    [JsonIgnore]
    public HotkeyBinding ToggleVirtualDisplayKey => HotkeyBinding.TryParse(Hotkeys.ToggleVirtualDisplay, out var b) ? b : HotkeySettings.DefaultToggleVirtualDisplay;

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!;
}

public sealed class HotkeySettings
{
    public static readonly HotkeyBinding DefaultToggleBlur = new(0x78, HotkeyModifiers.None);   // F9
    public static readonly HotkeyBinding DefaultToggleStream = new(0x79, HotkeyModifiers.None); // F10
    public static readonly HotkeyBinding DefaultMaxBlur = new(0x7A, HotkeyModifiers.None);      // F11
    public static readonly HotkeyBinding DefaultToggleVirtualDisplay = new(0x77, HotkeyModifiers.None); // F8

    public string ToggleBlur { get; set; } = "F9";
    public string ToggleStream { get; set; } = "F10";
    public string MaxBlur { get; set; } = "F11";
    public string ToggleVirtualDisplay { get; set; } = "F8";
}

public sealed class WindowSettings
{
    public double? ControlLeft { get; set; }
    public double? ControlTop { get; set; }
    public double ControlWidth { get; set; } = 1180;
    public double ControlHeight { get; set; } = 800;
    public bool ControlMaximized { get; set; }

    public double? StreamLeft { get; set; }
    public double? StreamTop { get; set; }
    public double StreamWidth { get; set; } = 1120;
    public double StreamHeight { get; set; } = 700;
    public bool StreamMaximized { get; set; }
}



