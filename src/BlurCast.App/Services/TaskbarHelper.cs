using System.Runtime.InteropServices;
using BlurCast.Core.Services;

namespace BlurCast.App.Services;

/// <summary>Removes the Stream Window's taskbar button while keeping it a normal top-level window
/// for Discord's window picker.</summary>
internal static class TaskbarHelper
{
    private static readonly Guid TaskbarListClsid = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static bool _failed;

    [ComImport]
    [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    public static void RemoveTab(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _failed) return;
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(TaskbarListClsid);
            if (type is null) return;
            instance = Activator.CreateInstance(type);
            if (instance is not ITaskbarList list) return;
            list.HrInit();
            list.DeleteTab(hwnd);
        }
        catch (Exception ex)
        {
            _failed = true;
            AppLog.Debug($"Taskbar tab removal unavailable: {ex.Message}");
        }
        finally
        {
            if (instance is not null) Marshal.FinalReleaseComObject(instance);
        }
    }
}
