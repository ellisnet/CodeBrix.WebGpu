using System;
using System.Collections.Concurrent;
using System.Threading;

namespace CodeBrix.WebGpu.Skia.Interop;

/// <summary>
/// Maps the integer ids handed to native callbacks as user data back to their devices. An id never dangles: another
/// holder of the native device (a <c>GraphicsContext</c> that wraps it) may keep it after the
/// <see cref="WebGpuSkiaDevice" /> is disposed, and its last release still runs the device-lost callback.
/// </summary>
internal static class DeviceRegistry
{
    private static readonly ConcurrentDictionary<long, WeakReference<WebGpuSkiaDevice>> Devices = new ConcurrentDictionary<long, WeakReference<WebGpuSkiaDevice>>();
    private static long nextId;

    /// <summary>Registers a device.</summary>
    /// <param name="device">The device.</param>
    /// <returns>Its id (never zero).</returns>
    public static long Register(WebGpuSkiaDevice device)
    {
        long id = Interlocked.Increment(ref nextId);
        Devices[id] = new WeakReference<WebGpuSkiaDevice>(device);
        return id;
    }

    /// <summary>Removes a device.</summary>
    /// <param name="id">Its id.</param>
    public static void Unregister(long id) => Devices.TryRemove(id, out _);

    /// <summary>Finds a live device.</summary>
    /// <param name="id">Its id.</param>
    /// <returns>The device, or null.</returns>
    public static WebGpuSkiaDevice Find(long id) =>
        Devices.TryGetValue(id, out WeakReference<WebGpuSkiaDevice> reference) && reference.TryGetTarget(out WebGpuSkiaDevice device) ? device : null;
}
