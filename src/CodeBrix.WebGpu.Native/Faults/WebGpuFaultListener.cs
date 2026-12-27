using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace CodeBrix.WebGpu.Native;

/// <summary>
/// A fault subscription on a device another library owns (<c>wgpuCodebrixDeviceAddFaultListener</c>): raises
/// <see cref="UncapturedError" /> and <see cref="DeviceLost" /> AFTER the device's own callbacks, which keep working
/// unchanged. Dispose it to unsubscribe; when <see cref="Dispose" /> returns no handler is running or will run again.
/// </summary>
/// <remarks>
/// <para>
/// The events are raised on the thread that discovers the fault, while the device's error sink is locked: keep the
/// handlers small, never call <see cref="WebGpu" /> functions on that device (or create / dispose listeners) from
/// inside them - post the work elsewhere. An exception a handler throws is swallowed (it cannot cross the native
/// frame). When the device has wgpu's DEFAULT uncaptured-error handler (no callback given at creation, or an adopted
/// device), that handler only logs; the listener then runs just before it. <see cref="DeviceLost" /> fires once per
/// device, for a loss, for <c>DeviceDestroy</c> and for the device's last release, with nothing locked; a listener
/// attached after that hears it when <see cref="WebGpu.PollDevice(Device, bool, TimeSpan, ulong?)" /> observes the
/// device lost. The errors of a lost device go to the listeners alone, and to the engine's log when there is none.
/// </para>
/// <para>
/// A listener holds NO reference to the device and does not keep it alive. It may be disposed at any time: before the
/// device's last release, after it (so that it hears <see cref="DeviceLost" /> for that release), and while another
/// thread makes it. Only <see cref="Attach" /> needs a device that is alive: a library that listens on somebody else's
/// device calls <see cref="WebGpu.DeviceAddRef" /> when its owner may release the device meanwhile.
/// </para>
/// </remarks>
public sealed unsafe class WebGpuFaultListener : IDisposable
{
    // What the engine gets as userdata is a key of this table, not a pointer: it refuses to remove a listener inside a
    // fault callback (the device owner's own, for example) and then still calls back for a disposed one, which finds
    // nothing here.
    private static readonly ConcurrentDictionary<long, WebGpuFaultListener> Attached = new ConcurrentDictionary<long, WebGpuFaultListener>();
    private static long lastKey;

    private readonly long key = Interlocked.Increment(ref lastKey);
    private ulong id;

    private WebGpuFaultListener()
    {
    }

    /// <summary>Raised for every error no error scope captures: the error type and message.</summary>
    public event Action<ErrorType, string> UncapturedError;

    /// <summary>Raised when the device is reported lost: the reason and message.</summary>
    public event Action<DeviceLostReason, string> DeviceLost;

    /// <summary>The native listener id (zero once disposed).</summary>
    public ulong Id => id;

    /// <summary>Subscribes to a device's faults.</summary>
    /// <param name="device">The device (borrowed: the listener takes no reference, see the remarks of the class).</param>
    /// <returns>The subscription.</returns>
    /// <exception cref="ArgumentException"><paramref name="device" /> is null.</exception>
    /// <exception cref="WgpuException">The library refused (for example when called from inside a fault callback).</exception>
    public static WebGpuFaultListener Attach(Device device)
    {
        if (device.IsNull) throw new ArgumentException("The device is null.", nameof(device));
        CodeBrixWebGpuNative.EnsureLoaded();
        WebGpuFaultListener listener = new WebGpuFaultListener();
        Attached[listener.key] = listener;
        CodebrixFaultCallbacks callbacks = default;
        callbacks.UncapturedErrorCallbackInfo.Callback = &OnUncapturedError;
        callbacks.UncapturedErrorCallbackInfo.Userdata1 = (void*)(nint)listener.key;
        callbacks.DeviceLostCallbackInfo.Callback = &OnDeviceLost;
        callbacks.DeviceLostCallbackInfo.Userdata1 = (void*)(nint)listener.key;
        listener.id = WebGpu.CodebrixDeviceAddFaultListener(device, &callbacks);
        if (listener.id == 0)
        {
            Attached.TryRemove(listener.key, out _);
            throw new WgpuException("wgpuCodebrixDeviceAddFaultListener refused the listener (see the log callback).");
        }

        return listener;
    }

    /// <summary>
    /// Unsubscribes. Must not be called from inside a fault handler. Safe at any time otherwise, also after the device's
    /// last release and while another thread makes it.
    /// </summary>
    /// <exception cref="WgpuException">Called from inside a fault callback.</exception>
    public void Dispose()
    {
        if (id == 0) return;
        if (InFaultCallback) throw new WgpuException("A WebGpuFaultListener cannot be disposed from inside a fault callback.");

        // By the id alone: the device may have been released.
        WebGpu.CodebrixDeviceRemoveFaultListener(Device.Null, id);
        Attached.TryRemove(key, out _);
        id = 0;
    }

    [ThreadStatic]
    private static bool InFaultCallback;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnUncapturedError(Device* faulted, ErrorType type, StringView message, void* userdata1, void* userdata2)
    {
        InFaultCallback = true;
        try
        {
            if (Attached.TryGetValue((long)(nint)userdata1, out WebGpuFaultListener listener))
            {
                listener.UncapturedError?.Invoke(type, WgpuString.ToManaged(message) ?? string.Empty);
            }
        }
        catch (Exception)
        {
            // A handler's exception cannot cross the native frame; it is dropped (see the remarks).
        }
        finally
        {
            InFaultCallback = false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnDeviceLost(Device* lost, DeviceLostReason reason, StringView message, void* userdata1, void* userdata2)
    {
        InFaultCallback = true;
        try
        {
            if (Attached.TryGetValue((long)(nint)userdata1, out WebGpuFaultListener listener))
            {
                listener.DeviceLost?.Invoke(reason, WgpuString.ToManaged(message) ?? string.Empty);
            }
        }
        catch (Exception)
        {
            // A handler's exception cannot cross the native frame; it is dropped (see the remarks).
        }
        finally
        {
            InFaultCallback = false;
        }
    }
}
