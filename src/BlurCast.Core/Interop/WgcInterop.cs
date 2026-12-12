using BlurCast.Core.Services;
using System.Runtime.InteropServices;
using BlurCast.Core.Graphics;
using SharpDX.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using static BlurCast.Core.Interop.NativeMethods;

namespace BlurCast.Core.Interop;

/// <summary>
/// Low-level Windows Graphics Capture interop. WGC's WinRT projection is used for capture,
/// while the frame texture is handed to SharpDX through IDirect3DDxgiInterfaceAccess.
/// </summary>
public static class WgcInterop
{
    private const string GraphicsCaptureItemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
    private static readonly Guid GraphicsCaptureItemIid = Guid.Parse("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid GraphicsCaptureItemInteropIid = Guid.Parse("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid Texture2DIid = Guid.Parse("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    public static bool IsSupported()
    {
        try { return GraphicsCaptureSession.IsSupported(); }
        catch (Exception ex)
        {
            AppLog.Error("Windows Graphics Capture support check failed.", ex);
            return false;
        }
    }

    public static IDirect3DDevice CreateWinRtDevice(GpuContext gpu)
    {
        using var dxgiDevice = gpu.Device.QueryInterface<SharpDX.DXGI.Device>();
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var inspectable);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            if (inspectable != IntPtr.Zero) Marshal.Release(inspectable);
        }
    }

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitorHandle)
    {
        if (monitorHandle == IntPtr.Zero) throw new ArgumentException("Monitor handle is zero.", nameof(monitorHandle));

        var hr = WindowsCreateString(GraphicsCaptureItemClass, GraphicsCaptureItemClass.Length, out var className);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        IntPtr factoryPtr = IntPtr.Zero;
        try
        {
            var interopIid = GraphicsCaptureItemInteropIid;
            hr = RoGetActivationFactory(className, ref interopIid, out factoryPtr);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            try
            {
                var itemIid = GraphicsCaptureItemIid;
                hr = interop.CreateForMonitor(monitorHandle, ref itemIid, out var itemPtr);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    return GraphicsCaptureItem.FromAbi(itemPtr);
                }
                finally
                {
                    if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(interop);
            }
        }
        finally
        {
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            WindowsDeleteString(className);
        }
    }

    public static GraphicsCaptureItem CreateItemForWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero) throw new ArgumentException("Window handle is zero.", nameof(windowHandle));

        var hr = WindowsCreateString(GraphicsCaptureItemClass, GraphicsCaptureItemClass.Length, out var className);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        IntPtr factoryPtr = IntPtr.Zero;
        try
        {
            var interopIid = GraphicsCaptureItemInteropIid;
            hr = RoGetActivationFactory(className, ref interopIid, out factoryPtr);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            try
            {
                var itemIid = GraphicsCaptureItemIid;
                hr = interop.CreateForWindow(windowHandle, ref itemIid, out var itemPtr);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    return GraphicsCaptureItem.FromAbi(itemPtr);
                }
                finally
                {
                    if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(interop);
            }
        }
        finally
        {
            if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
            WindowsDeleteString(className);
        }
    }
    /// <summary>
    /// Returns an owning SharpDX texture for the frame's IDirect3DSurface. The caller must dispose it.
    /// </summary>
    public static Texture2D GetFrameTexture(IDirect3DSurface surface)
    {
        var surfaceObject = (IWinRTObject)surface;
        var surfacePtr = surfaceObject.NativeObject.ThisPtr;

        var accessIid = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        var hr = Marshal.QueryInterface(surfacePtr, ref accessIid, out var accessPtr);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        try
        {
            var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(accessPtr);
            try
            {
                var textureIid = Texture2DIid;
                hr = access.GetInterface(ref textureIid, out var texturePtr);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                return new Texture2D(texturePtr);
            }
            finally
            {
                Marshal.ReleaseComObject(access);
            }
        }
        finally
        {
            Marshal.Release(accessPtr);
        }
    }
}



