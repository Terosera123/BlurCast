using BlurCast.Core.Models;
using BlurCast.Core.Services;
using static BlurCast.Core.Interop.NativeMethods;

namespace BlurCast.Core.Interop;

/// <summary>Enumerates physical monitors and converts Win32 monitor data into app models.</summary>
public static class MonitorService
{
    public static IReadOnlyList<MonitorDescriptor> Enumerate()
    {
        var result = new List<MonitorDescriptor>();
        try
        {
            MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data) =>
            {
                try
                {
                    var info = new MONITORINFOEX
                    {
                        cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>(),
                        szDevice = string.Empty
                    };
                    if (GetMonitorInfo(hMonitor, ref info))
                    {
                        var displayName = GetFriendlyName(info.szDevice) ?? $"Display {result.Count + 1}";
                        result.Add(new MonitorDescriptor(
                            hMonitor,
                            info.szDevice,
                            displayName,
                            new PixelRect(
                                info.rcMonitor.Left,
                                info.rcMonitor.Top,
                                info.rcMonitor.Width,
                                info.rcMonitor.Height),
                            new PixelRect(
                                info.rcWork.Left,
                                info.rcWork.Top,
                                info.rcWork.Width,
                                info.rcWork.Height),
                            (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                            0));
                    }
                }
                catch
                {
                    // Never let a weird adapter break enumeration.
                }
                return true;
            };

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
        }
        catch (Exception ex)
        {
            AppLog.Error("Monitor enumeration failed.", ex);
        }

        return result
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.X)
            .ThenBy(m => m.Bounds.Y)
            .ToArray();
    }

    public static MonitorDescriptor? FindByDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return null;
        return Enumerate().FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
    }

    public static MonitorDescriptor? Primary() => Enumerate().FirstOrDefault(m => m.IsPrimary);

    public static MonitorDescriptor? FromWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var handle = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        return Enumerate().FirstOrDefault(m => m.Handle == handle);
    }

    public static MonitorDescriptor? ContainingPoint(int x, int y)
    {
        var handle = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return Enumerate().FirstOrDefault(m => m.Handle == handle);
    }

    private static string? GetFriendlyName(string deviceName)
    {
        try
        {
            var dd = new DISPLAY_DEVICE
            {
                cb = System.Runtime.InteropServices.Marshal.SizeOf<DISPLAY_DEVICE>(),
                DeviceName = string.Empty,
                DeviceString = string.Empty,
                DeviceID = string.Empty,
                DeviceKey = string.Empty
            };
            if (EnumDisplayDevices(deviceName, 0, ref dd, 0) && !string.IsNullOrWhiteSpace(dd.DeviceString))
                return dd.DeviceString.Trim();
        }
        catch { /* ignore */ }
        return null;
    }
}

