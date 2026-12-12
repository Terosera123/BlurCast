using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Device = SharpDX.Direct3D11.Device;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? c, string t);
    private static long _frames; private static Device? _dev; private static DeviceContext? _ctx;
    private static Texture2D? _out; private static GpuBlitter? _blit; private static int _w, _h;
    private static readonly object Gate = new();

    private static void Main()
    {
        var h = FindWindow(null, "BlurCast Stream Window");
        Console.WriteLine("hwnd=" + h);
        if (h == IntPtr.Zero) return;
        using var gpu = GpuContext.Create();
        _dev = gpu.Device; _ctx = gpu.Context;
        using var winrt = WgcInterop.CreateWinRtDevice(gpu);
        var item = WgcInterop.CreateItemForWindow(h);
        _w = item.Size.Width; _h = item.Size.Height;
        Console.WriteLine("item=" + _w + "x" + _h);
        _out = new Texture2D(_dev, new Texture2DDescription
        {
            Width = _w, Height = _h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CpuAccessFlags = CpuAccessFlags.None, OptionFlags = ResourceOptionFlags.None
        });
        _blit = new GpuBlitter(gpu);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrt, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
        pool.FrameArrived += (_, _) => OnFrame(pool);
        using var session = pool.CreateCaptureSession(item);
        session.StartCapture();
        Thread.Sleep(2000);
        session.Dispose();
        Thread.Sleep(100);
        Console.WriteLine("frames=" + _frames + " reason=" + _dev.DeviceRemovedReason);
        Dump();
    }

    private static void OnFrame(Direct3D11CaptureFramePool pool)
    {
        try
        {
            using var frame = pool.TryGetNextFrame();
            if (frame is null) return;
            using var surface = frame.Surface;
            using var texture = WgcInterop.GetFrameTexture(surface);
            using var view = new ShaderResourceView(_dev, texture);
            lock (Gate) { _blit!.Blit(view, _out!); _ctx!.Flush(); }
            Interlocked.Increment(ref _frames);
        }
        catch (Exception ex) { Console.WriteLine("ERR " + ex.Message); }
    }

    private static void Dump()
    {
        lock (Gate)
        {
            using var staging = new Texture2D(_dev, new Texture2DDescription
            {
                Width = _w, Height = _h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None, CpuAccessFlags = CpuAccessFlags.Read,
                OptionFlags = ResourceOptionFlags.None
            });
            _ctx!.CopyResource(_out, staging);
            var box = _ctx.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            var bytes = new byte[(long)_w * _h * 4];
            Marshal.Copy(box.DataPointer, bytes, 0, bytes.Length);
            long sum = 0; var count = 0;
            for (var i = 0; i + 2 < bytes.Length; i += 4) { sum += bytes[i] + bytes[i + 1] + bytes[i + 2]; count += 3; }
            Console.WriteLine("mean=" + (count == 0 ? 0 : sum / (double)count).ToString("F2"));
            _ctx.UnmapSubresource(staging, 0);

            var source = BitmapSource.Create(_w, _h, 96, 96, PixelFormats.Bgra32, null, bytes, _w * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = File.Create("H:\\BlurCast\\streamwindow.png");
            encoder.Save(fs);
            Console.WriteLine("saved");
        }
    }
}
