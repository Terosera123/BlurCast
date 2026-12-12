using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BlurCast.Core.Capture;
using BlurCast.Core.Graphics;
using BlurCast.Core.Interop;
using BlurCast.Core.Models;
using BlurCast.Core.Services;

internal static class Program
{
    private const int CaptureSeconds = 2;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private static int Main(string[] args)
    {
        AppLog.Initialize();
        AppLog.EntryAdded += entry =>
        {
            Console.WriteLine(entry.Format());
        };

        Console.WriteLine("BlurCast self-test: real screen capture + GPU blur + resource release");
        Console.WriteLine($"WGC supported: {WgcInterop.IsSupported()}");

        var monitors = MonitorService.Enumerate();
        foreach (var m in monitors) Console.WriteLine($"Monitor: {m.DeviceName} {m.DisplayName} {m.ResolutionText} primary={m.IsPrimary}");
        var monitor = args.Length > 0 && int.TryParse(args[0], out var monitorIndex)
            ? monitors.ElementAtOrDefault(monitorIndex)
            : monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        if (monitor is null)
        {
            Console.Error.WriteLine("FAIL: no monitor found.");
            return 1;
        }

        var outDir = Path.Combine(Environment.CurrentDirectory, "artifacts", "selftest");
        Directory.CreateDirectory(outDir);
        var cursorStop = false;
        var cursorThread = new Thread(() =>
        {
            var i = 0;
            while (!Volatile.Read(ref cursorStop))
            {
                SetCursorPos(monitor.Bounds.X + 200 + (i % 20) * 20, monitor.Bounds.Y + 200 + (i % 10) * 20);
                i++;
                Thread.Sleep(40);
            }
        }) { IsBackground = true, Name = "SelfTestCursor" };
        cursorThread.Start();

        GpuContext? gpu = null;
        CaptureService? capture = null;
        BlurService? blur = null;
        try
        {
            gpu = GpuContext.Create();
            var engine = args.Length > 1 && Enum.TryParse<CaptureEngine>(args[1], true, out var parsedEngine)
                ? parsedEngine : CaptureEngine.Auto;
            capture = new CaptureService(gpu, monitor, new CaptureOptions(60, true, true, engine));
            capture.Start();
            Console.WriteLine($"Capture item: {capture.Width}x{capture.Height}, engine={capture.ActiveEngine}");

            var wait = Stopwatch.StartNew();
            while (capture.FramesCaptured == 0 && wait.Elapsed < TimeSpan.FromSeconds(8))
                Thread.Sleep(50);
            if (capture.FramesCaptured == 0)
            {
                Console.Error.WriteLine("FAIL: no frames arrived from the capture engine.");
                return 2;
            }

            Thread.Sleep(TimeSpan.FromSeconds(CaptureSeconds));
            var texture = capture.FrameTexture;
            if (texture is null)
            {
                Console.Error.WriteLine("FAIL: frame cache is null while capture is running.");
                return 3;
            }

            var framesCaptured = capture.FramesCaptured;
            var fps = capture.CaptureFps;
            Console.WriteLine($"Frames captured: {framesCaptured}, measured capture fps: {fps:F1}, dropped: {capture.FramesDropped}");
            Console.WriteLine($"D3D device removed reason before blur init: {gpu.Device.DeviceRemovedReason}");
            var raw = capture.ReadFrameBgra();
            if (raw is not null)
            {
                var rawPath = Path.Combine(outDir, "capture-raw.png");
                SavePng(rawPath, raw, capture.Width, capture.Height);
                Console.WriteLine($"Saved raw capture: {rawPath}; raw mean={Mean(raw):F2}, variance={Variance(raw):F2}");
            }

            blur = new BlurService(gpu, capture.Width, capture.Height);
            blur.SetBlurState(false, 0);
            blur.Render(texture, 0.016);
            var sharp = blur.ReadOutputBgra();
            var sharpEdge = EdgeEnergy(sharp, capture.Width, capture.Height);

            blur.SetBlurState(true, 55);
            blur.SnapToTarget();
            blur.Render(texture, 0.5);
            var blurred = blur.ReadOutputBgra();
            var half = blur.ReadHalfBgra();
            SavePng(Path.Combine(outDir, "capture-halfblur.png"), half, blur.HalfWidth, blur.HalfHeight);
            Console.WriteLine($"Half blur mean: {Mean(half):F2}, variance: {Variance(half):F2}");
            var blurredEdge = EdgeEnergy(blurred, capture.Width, capture.Height);
            var meanDiff = MeanAbsoluteDifference(sharp, blurred);

            var sharpPath = Path.Combine(outDir, "capture-sharp.png");
            var blurPath = Path.Combine(outDir, "capture-blur55.png");
            SavePng(sharpPath, sharp, capture.Width, capture.Height);
            SavePng(blurPath, blurred, capture.Width, capture.Height);
            Console.WriteLine($"Sharp edge energy: {sharpEdge:F1}; blurred edge energy: {blurredEdge:F1}; mean pixel delta: {meanDiff:F2}");
            Console.WriteLine($"Saved diagnostics: {sharpPath}");
            Console.WriteLine($"Saved diagnostics: {blurPath}");

            if (sharpEdge <= 0 || blurredEdge <= 0)
            {
                Console.Error.WriteLine("FAIL: empty frame (all pixels identical); capture did not produce a real desktop image.");
                return 4;
            }
            if (meanDiff < 2.0 || blurredEdge > sharpEdge * 0.85)
            {
                Console.Error.WriteLine("FAIL: GPU blur did not measurably alter the output.");
                return 5;
            }

            capture.Stop();
            var afterStop = capture.FramesCaptured;
            Thread.Sleep(700);
            if (capture.IsRunning || capture.FramesCaptured != afterStop || capture.FrameTexture is not null)
            {
                Console.Error.WriteLine("FAIL: capture did not fully stop or kept resources alive.");
                return 6;
            }
            Console.WriteLine("PASS: capture stopped, capture session released, frame texture released, no frames after stop.");

            blur.Dispose();
            blur = null;
            capture.Dispose();
            capture = null;
            gpu.Dispose();
            gpu = null;
            Console.WriteLine("PASS: GPU resources disposed without exceptions.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex}");
            AppLog.Error("Self-test failed.", ex);
            return 10;
        }
        finally
        {
            Volatile.Write(ref cursorStop, true);
            try { blur?.Dispose(); } catch { /* ignore */ }
            try { capture?.Dispose(); } catch { /* ignore */ }
            try { gpu?.Dispose(); } catch { /* ignore */ }
        }
    }

    private static double Mean(byte[] bgra)
    {
        if (bgra.Length == 0) return 0;
        double sum = 0;
        var count = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            sum += bgra[i] + bgra[i + 1] + bgra[i + 2];
            count += 3;
        }
        return sum / count;
    }

    private static double Variance(byte[] bgra)
    {
        if (bgra.Length == 0) return 0;
        var mean = Mean(bgra);
        double sum = 0;
        var count = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            sum += Math.Pow(bgra[i] - mean, 2) + Math.Pow(bgra[i + 1] - mean, 2) + Math.Pow(bgra[i + 2] - mean, 2);
            count += 3;
        }
        return count == 0 ? 0 : sum / count;
    }

    private static double MeanAbsoluteDifference(byte[] a, byte[] b)
    {
        var count = Math.Min(a.Length, b.Length);
        double sum = 0;
        for (var i = 0; i < count; i += 4)
        {
            sum += Math.Abs(a[i] - b[i]);
            sum += Math.Abs(a[i + 1] - b[i + 1]);
            sum += Math.Abs(a[i + 2] - b[i + 2]);
        }
        return sum / (count / 4.0 * 3.0);
    }

    private static double EdgeEnergy(byte[] bgra, int width, int height)
    {
        double sum = 0;
        var count = 0;
        for (var y = 1; y < height - 1; y += 2)
        {
            for (var x = 1; x < width - 1; x += 2)
            {
                var i = (y * width + x) * 4;
                var right = i + 4;
                var down = i + width * 4;
                var l = Luma(bgra[i + 2], bgra[i + 1], bgra[i]);
                var lr = Luma(bgra[right + 2], bgra[right + 1], bgra[right]);
                var ld = Luma(bgra[down + 2], bgra[down + 1], bgra[down]);
                sum += Math.Abs(l - lr) + Math.Abs(l - ld);
                count += 2;
            }
        }
        return count == 0 ? 0 : sum / count;
    }

    private static double Luma(byte r, byte g, byte b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    private static void SavePng(string path, byte[] bgra, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}





