namespace BlurCast.Core.Models;

public sealed record CaptureOptions(
    int TargetFps,
    bool CaptureCursor,
    bool AutoParkStreamWindow,
    CaptureEngine Engine = CaptureEngine.Auto)
{
    public static CaptureOptions Default { get; } = new(60, true, true);
}

public sealed record OutputInfo(int Width, int Height, IntPtr SharedHandle);
