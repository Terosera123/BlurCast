namespace BlurCast.Core.Models;

/// <summary>The five user-visible states required by the BlurCast specification.</summary>
public enum StreamState
{
    Idle,
    Capturing,
    Blurred,
    Paused,
    Error
}

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error
}

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
    public override string ToString() => $"{Width}x{Height} @ {X},{Y}";
}

public sealed record MonitorDescriptor(
    IntPtr Handle,
    string DeviceName,
    string DisplayName,
    PixelRect Bounds,
    PixelRect WorkArea,
    bool IsPrimary,
    int RefreshRate)
{
    public int Width => Bounds.Width;
    public int Height => Bounds.Height;
    public bool IsVirtual =>
        DisplayName.Contains("Non-PnP", StringComparison.OrdinalIgnoreCase) ||
        DisplayName.Contains("USB Mobile", StringComparison.OrdinalIgnoreCase);

    public string ResolutionText => $"{Width} × {Height}";
    public string Summary => $"{DisplayName} · {ResolutionText}" + (IsPrimary ? " · Primary" : "");
}

