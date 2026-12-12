using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BlurCast.Core.Interop;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>
/// Controls the private virtual display used as the invisible Discord-capture surface.
/// Attach/detach is done through the signed Amyuni usbmmidd control tool and does not need
/// administrator rights once the driver is installed; only the first driver installation does.
/// </summary>
public static class VirtualDisplayService
{
    private const int DmPelsWidth = 0x80000;
    private const int DmPelsHeight = 0x100000;
    private const int DmDisplayFrequency = 0x400000;
    private const int DmBitsPerPel = 0x40000;
    private static readonly object Gate = new();
    private static string? _toolDirectory;

    public static bool IsAttached => MonitorService.Enumerate().Any(m => m.IsVirtual);

    /// <summary>Prepares the tool path and starts from a detached baseline.</summary>
    public static void Initialize()
    {
        try
        {
            _toolDirectory = Path.Combine(AppContext.BaseDirectory, "Tools", "usbmmidd");
            if (!File.Exists(Path.Combine(_toolDirectory, "deviceinstaller64.exe")))
            {
                AppLog.Warn($"Virtual-display control tool is missing under {_toolDirectory}.");
                return;
            }

            if (IsAttached)
            {
                AppLog.Info("Detaching virtual display left over from a previous run.");
                Detach();
            }
            AppLog.Info("Virtual display initialized detached; it will attach when needed.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Virtual display initialization failed.", ex);
        }
    }

    /// <summary>Attaches the virtual monitor and sets its native 1920x1080 mode.</summary>
    public static bool Attach()
    {
        lock (Gate)
        {
            if (IsAttached)
            {
                SetMode();
                return true;
            }
            if (_toolDirectory is null) return false;

            if (!RunTool("enableidd 1", elevate: false))
            {
                AppLog.Warn("Attaching the virtual display failed; retrying with an elevated install.");
                if (!RunTool("install usbmmidd.inf usbmmidd", elevate: true)) return false;
                if (!RunTool("enableidd 1", elevate: true)) return false;
            }

            if (!WaitFor(() => IsAttached, 6000))
            {
                AppLog.Warn("Virtual display did not appear after enableidd 1.");
                return false;
            }
            SetMode();
            AppLog.Info("Virtual display attached.");
            return true;
        }
    }

    /// <summary>Detaches the virtual monitor so the desktop returns to two physical screens.</summary>
    public static bool Detach()
    {
        lock (Gate)
        {
            if (!IsAttached) return true;
            if (_toolDirectory is null) return false;
            RunTool("enableidd 0", elevate: false);
            var detached = WaitFor(() => !IsAttached, 5000);
            if (detached) AppLog.Info("Virtual display detached.");
            else AppLog.Warn("Virtual display is still attached after enableidd 0.");
            return detached;
        }
    }

    private static bool RunTool(string arguments, bool elevate)
    {
        try
        {
            if (_toolDirectory is null) return false;
            var installer = Path.Combine(_toolDirectory, "deviceinstaller64.exe");
            var psi = new ProcessStartInfo(installer, arguments)
            {
                WorkingDirectory = _toolDirectory,
                UseShellExecute = elevate,
                CreateNoWindow = !elevate,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (elevate) psi.Verb = "runas";
            else
            {
                // The control tool carries a requireAdministrator manifest, but the actual
                // attach/detach operations only need the driver's device interface. Running it
                // as the current user avoids a UAC prompt for every stream.
                psi.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
            }

            using var process = Process.Start(psi);
            if (process is null) return false;
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(true); } catch { /* ignore */ }
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Virtual-display command failed: {ex.Message}");
            return false;
        }
    }

    private static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(150);
        }
        return condition();
    }

    private static void SetMode()
    {
        try
        {
            var virtualMonitor = MonitorService.Enumerate().FirstOrDefault(m => m.IsVirtual);
            if (virtualMonitor is null) return;
            if (virtualMonitor.Width == 1920 && virtualMonitor.Height == 1080) return;

            var dm = new DevMode
            {
                dmDeviceName = virtualMonitor.DeviceName,
                dmSize = (short)Marshal.SizeOf<DevMode>(),
                dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency | DmBitsPerPel,
                dmPelsWidth = 1920,
                dmPelsHeight = 1080,
                dmDisplayFrequency = 60,
                dmBitsPerPel = 32
            };
            var result = ChangeDisplaySettingsEx(virtualMonitor.DeviceName, ref dm, IntPtr.Zero, 0, IntPtr.Zero);
            AppLog.Info($"Virtual display mode 1920x1080: result={result}.");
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
