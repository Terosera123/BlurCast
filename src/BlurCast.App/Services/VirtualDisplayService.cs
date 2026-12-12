using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BlurCast.Core.Interop;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>
/// Prepares the private virtual display used as the invisible Discord-capture surface.
/// The Amyuni usbmmidd driver must be installed once (requires admin); after that the app
/// enables it when missing and switches it to 1920x1080 so the hidden Stream Window is crisp.
/// </summary>
public static class VirtualDisplayService
{
    private const int DmPelsWidth = 0x80000;
    private const int DmPelsHeight = 0x100000;
    private const int DmDisplayFrequency = 0x400000;
    private const int DmBitsPerPel = 0x40000;

    public static void Ensure()
    {
        try
        {
            var virtualMonitor = MonitorService.Enumerate().FirstOrDefault(m => m.IsVirtual);
            if (virtualMonitor is null)
            {
                AppLog.Warn("No virtual display is active; trying to enable the bundled usbmmidd driver.");
                if (!TryEnableDriver())
                {
                    AppLog.Warn("Virtual display is unavailable. The Stream Window will fall back to a physical monitor.");
                    return;
                }
                virtualMonitor = MonitorService.Enumerate().FirstOrDefault(m => m.IsVirtual);
            }

            if (virtualMonitor is null) return;
            if (virtualMonitor.Width != 1920 || virtualMonitor.Height != 1080)
                SetMode(virtualMonitor.DeviceName, 1920, 1080);
            AppLog.Info($"Virtual display ready: {virtualMonitor.DeviceName} {virtualMonitor.ResolutionText}.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Virtual display preparation failed.", ex);
        }
    }

    private static bool TryEnableDriver()
    {
        try
        {
            var toolDir = Path.Combine(AppContext.BaseDirectory, "Tools", "usbmmidd");
            var installer = Path.Combine(toolDir, "deviceinstaller64.exe");
            if (!File.Exists(installer))
            {
                AppLog.Warn($"usbmmidd control tool not found at {installer}.");
                return false;
            }

            var arguments = $"/c \"\"{installer}\" install usbmmidd.inf usbmmidd && \"{installer}\" enableidd 1\"";
            var psi = new ProcessStartInfo("cmd.exe", arguments)
            {
                WorkingDirectory = toolDir,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(psi);
            process?.WaitForExit(30000);

            for (var i = 0; i < 20; i++)
            {
                if (MonitorService.Enumerate().Any(m => m.IsVirtual)) return true;
                Thread.Sleep(500);
            }
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not enable the virtual display: {ex.Message}");
            return false;
        }
    }

    private static void SetMode(string deviceName, int width, int height)
    {
        try
        {
            var dm = new DevMode
            {
                dmDeviceName = deviceName,
                dmSize = (short)Marshal.SizeOf<DevMode>(),
                dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency | DmBitsPerPel,
                dmPelsWidth = width,
                dmPelsHeight = height,
                dmDisplayFrequency = 60,
                dmBitsPerPel = 32
            };
            var result = ChangeDisplaySettingsEx(deviceName, ref dm, IntPtr.Zero, 0, IntPtr.Zero);
            AppLog.Info($"Virtual display mode {width}x{height}: result={result}.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not set virtual display mode: {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd, int flags, IntPtr param);
}
