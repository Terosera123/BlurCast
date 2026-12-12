namespace BlurCast.Core.Models;

public enum CaptureEngine
{
    /// <summary>Desktop Duplication when supported, otherwise the GDI compatibility path.</summary>
    Auto,
    /// <summary>DXGI Desktop Duplication (Direct3D, lowest latency).</summary>
    DesktopDuplication,
    /// <summary>GDI BitBlt compatibility path (works on HDR displays and problematic drivers).</summary>
    Gdi,
    /// <summary>Windows Graphics Capture (Direct3D GPU frames).</summary>
    Wgc
}

