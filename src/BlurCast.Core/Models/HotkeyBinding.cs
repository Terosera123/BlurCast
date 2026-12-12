using System.Globalization;

namespace BlurCast.Core.Models;

/// <summary>
/// A global hotkey described without a dependency on WPF. VirtualKey is a Win32 virtual-key code.
/// </summary>
public readonly record struct HotkeyBinding(uint VirtualKey, HotkeyModifiers Modifiers)
{
    public static HotkeyBinding None => new(0, HotkeyModifiers.None);
    public bool IsEmpty => VirtualKey == 0;
    public bool HasModifier => Modifiers != HotkeyModifiers.None;

    public string DisplayName
    {
        get
        {
            if (IsEmpty) return "Not set";
            var parts = new List<string>(5);
            if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
            parts.Add(KeyName(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    /// <summary>
    /// Keys such as letters and digits must be combined with a modifier; otherwise registering them
    /// globally would swallow normal typing in every application.
    /// </summary>
    public bool IsSafeGlobalHotkey
    {
        get
        {
            if (IsEmpty) return true;
            if (HasModifier) return true;
            // Function keys, navigation keys and media keys are acceptable on their own.
            return VirtualKey is >= 0x70 and <= 0x87 // F1..F24
                or 0x2C      // Print Screen
                or 0x91      // Scroll Lock
                or 0x13      // Pause
                or 0xAD or 0xAE or 0xAF // volume keys
                or 0xB0 or 0xB1 or 0xB2 or 0xB3; // media keys
        }
    }

    public override string ToString() => DisplayName;

    public static string KeyName(uint vk) => vk switch
    {
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x13 => "Pause",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2C => "Print Screen",
        0x2D => "Insert",
        0x2E => "Delete",
        0x5B => "Win",
        0x5C => "Win",
        0x5D => "Menu",
        0x6A => "Numpad *",
        0x6B => "Numpad +",
        0x6D => "Numpad -",
        0x6E => "Numpad .",
        0x6F => "Numpad /",
        0x90 => "Num Lock",
        0x91 => "Scroll Lock",
        0xAD => "Volume Mute",
        0xAE => "Volume Down",
        0xAF => "Volume Up",
        0xB0 => "Next Track",
        0xB1 => "Previous Track",
        0xB2 => "Stop Media",
        0xB3 => "Play / Pause",
        >= 0x30 and <= 0x39 => ((char)('0' + (vk - 0x30))).ToString(),
        >= 0x41 and <= 0x5A => ((char)('A' + (vk - 0x41))).ToString(),
        >= 0x60 and <= 0x69 => $"Numpad {vk - 0x60}",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        _ => $"VK 0x{vk:X2}"
    };

    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        var modifiers = HotkeyModifiers.None;
        uint vk = 0;
        foreach (var raw in parts)
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= HotkeyModifiers.Control;
                    continue;
                case "alt":
                    modifiers |= HotkeyModifiers.Alt;
                    continue;
                case "shift":
                    modifiers |= HotkeyModifiers.Shift;
                    continue;
                case "win":
                case "windows":
                case "meta":
                    modifiers |= HotkeyModifiers.Win;
                    continue;
            }
            if (vk != 0) return false;
            if (!TryParseKey(part, out vk)) return false;
        }
        if (vk == 0) return false;
        binding = new HotkeyBinding(vk, modifiers);
        return true;
    }

    private static bool TryParseKey(string text, out uint vk)
    {
        vk = 0;
        var t = text.Trim();
        if (t.Length == 1)
        {
            var c = char.ToUpperInvariant(t[0]);
            if (c is >= 'A' and <= 'Z') { vk = c; return true; }
            if (c is >= '0' and <= '9') { vk = c; return true; }
        }
        var upper = t.ToUpperInvariant().Replace(" ", string.Empty);
        if (upper.StartsWith('F') && int.TryParse(upper[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
        {
            vk = (uint)(0x6F + f);
            return true;
        }
        if (upper.StartsWith("NUMPAD", StringComparison.Ordinal) &&
            int.TryParse(upper["NUMPAD".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 9)
        {
            vk = (uint)(0x60 + n);
            return true;
        }
        vk = upper switch
        {
            "BACKSPACE" or "BACK" => 0x08,
            "TAB" => 0x09,
            "ENTER" or "RETURN" => 0x0D,
            "PAUSE" => 0x13,
            "ESC" or "ESCAPE" => 0x1B,
            "SPACE" => 0x20,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "END" => 0x23,
            "HOME" => 0x24,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "PRINTSCREEN" or "PRTSC" => 0x2C,
            "INSERT" or "INS" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "MENU" => 0x5D,
            "NUMLOCK" => 0x90,
            "SCROLLLOCK" => 0x91,
            "VOLUMEMUTE" or "MUTE" => 0xAD,
            "VOLUMEDOWN" => 0xAE,
            "VOLUMEUP" => 0xAF,
            "NEXTTRACK" or "MEDIANEXT" => 0xB0,
            "PREVIOUSTRACK" or "MEDIAPREV" => 0xB1,
            "STOPMEDIA" or "MEDIASTOP" => 0xB2,
            "PLAYPAUSE" or "MEDIAPLAY" => 0xB3,
            _ => 0
        };
        return vk != 0;
    }
}
