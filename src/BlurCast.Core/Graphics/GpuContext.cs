using BlurCast.Core.Services;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device11 = SharpDX.Direct3D11.Device;
using D3D11Multithread = SharpDX.Direct3D11.Multithread;

namespace BlurCast.Core.Graphics;

/// <summary>
/// Owns a single Direct3D 11 device and immediate context shared by screen capture and GPU blur.
/// The immediate context is protected by ID3D11Multithread because WGC raises frames on a
/// worker thread while WPF presents on the UI thread.
/// </summary>
public sealed class GpuContext : IDisposable
{
    private readonly D3D11Multithread? _multithread;
    private bool _disposed;

    private GpuContext(Device11 device, DeviceContext context, string adapterName)
    {
        Device = device;
        Context = context;
        AdapterName = adapterName;
        try
        {
            _multithread = Context.QueryInterface<D3D11Multithread>();
            _multithread.SetMultithreadProtected(true);
            AppLog.Info("D3D11 immediate context multithread protection enabled.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"D3D11 multithread protection unavailable: {ex.Message}");
        }
    }

    public Device11 Device { get; }
    public DeviceContext Context { get; }
    public string AdapterName { get; }
    public object Gate { get; } = new();

    public static GpuContext Create(string? outputDeviceName = null)
    {
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;

        Device11? device = null;
        Exception? hardwareError = null;
        try
        {
            var adapter = FindAdapterForOutput(outputDeviceName);
            if (adapter is not null)
            {
                try
                {
                    device = new Device11(adapter, flags);
                }
                finally
                {
                    adapter.Dispose();
                }
            }
            else
            {
                device = new Device11(DriverType.Hardware, flags);
            }
        }
        catch (Exception ex)
        {
            hardwareError = ex;
            AppLog.Error("Hardware D3D11 device creation failed; trying WARP.", ex);
        }

        if (device is null)
        {
            try
            {
                device = new Device11(DriverType.Warp, flags & ~DeviceCreationFlags.Debug);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Could not create a Direct3D 11 device (hardware or WARP).", new AggregateException(hardwareError!, ex));
            }
        }

        string adapterName;
        try
        {
            using var dxgiDevice = device.QueryInterface<SharpDX.DXGI.Device>();
            using var adapter = dxgiDevice.Adapter;
            adapterName = adapter.Description.Description.Trim();
        }
        catch
        {
            adapterName = "Unknown adapter";
        }

        AppLog.Info($"D3D11 device created: {adapterName}, feature level {device.FeatureLevel}.");
        return new GpuContext(device, device.ImmediateContext, adapterName);
    }

    public void ThrowIfDeviceRemoved()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuContext));
        var reason = Device.DeviceRemovedReason;
        if (reason.Failure) throw new SharpDX.SharpDXException(reason, "The Direct3D device was removed.");
    }

    private static SharpDX.DXGI.Adapter1? FindAdapterForOutput(string? outputDeviceName)
    {
        if (string.IsNullOrWhiteSpace(outputDeviceName)) return null;
        try
        {
            using var factory = new SharpDX.DXGI.Factory1();
            for (var a = 0; a < factory.GetAdapterCount1(); a++)
            {
                var adapter = factory.GetAdapter1(a);
                try
                {
                    for (var o = 0; o < adapter.GetOutputCount(); o++)
                    {
                        using var output = adapter.GetOutput(o);
                        if (string.Equals(output.Description.DeviceName, outputDeviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            AppLog.Info($"Using D3D11 adapter '{adapter.Description.Description}' for {outputDeviceName}.");
                            return adapter;
                        }
                    }
                }
                catch
                {
                    // Adapter may disappear during enumeration.
                }
                adapter.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not match a DXGI adapter to {outputDeviceName}: {ex.Message}");
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (Gate)
        {
            try { Context.ClearState(); } catch { /* ignore */ }
            try { Context.Flush(); } catch { /* ignore */ }
            _multithread?.Dispose();
            try { Context.Dispose(); } catch { /* ignore */ }
            try { Device.Dispose(); } catch { /* ignore */ }
        }
        AppLog.Info("D3D11 device disposed.");
    }
}



