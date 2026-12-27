using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using CodeBrix.WebGpu.Native;
using Buffer = CodeBrix.WebGpu.Native.Buffer;

namespace CodeBrix.WebGpu.Graphics.Interop;

/// <summary>
/// The asynchronous WebGPU requests the library needs (adapter, device, buffer map, error scope), driven to
/// completion synchronously with <see cref="CallbackMode.AllowProcessEvents" /> callbacks pumped by
/// <c>wgpuInstanceProcessEvents</c> or <c>wgpuDevicePoll</c>.
/// </summary>
internal static unsafe class GpuRequests
{
    private const int PumpAttempts = 5000;

    /// <summary>Requests an adapter.</summary>
    /// <param name="instance">The instance.</param>
    /// <param name="backend">The backend type the adapter must have (<see cref="BackendType.Undefined" /> for any).</param>
    /// <param name="power">The power preference.</param>
    /// <param name="forceFallback">Ask for the fallback (software) adapter.</param>
    /// <param name="compatibleSurface">A surface the adapter must be able to present to, or null.</param>
    /// <param name="message">The callback's message (empty when none).</param>
    /// <returns>The adapter, or null.</returns>
    public static Adapter RequestAdapter(Instance instance, BackendType backend, PowerPreference power, bool forceFallback, Surface compatibleSurface, out string message)
    {
        RequestState result = default;
        RequestAdapterOptions options = new RequestAdapterOptions
        {
            BackendType = backend,
            PowerPreference = power,
            ForceFallbackAdapter = forceFallback ? 1u : 0u,
            CompatibleSurface = compatibleSurface,
        };
        RequestAdapterCallbackInfo info = new RequestAdapterCallbackInfo
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnAdapter,
            Userdata1 = &result,
        };

        Native.WebGpu.InstanceRequestAdapter(instance, &options, info);
        Pump(instance, Device.Null, &result.Called);
        message = TakeMessage(result.Message);
        if (result.Called == 0) message = "the adapter request did not complete";
        return result.Status == (uint)RequestAdapterStatus.Success ? new Adapter(result.Handle) : Adapter.Null;
    }

    /// <summary>Requests a device with the uncaptured-error and device-lost callbacks pointed at a context.</summary>
    /// <param name="instance">The instance that owns the adapter.</param>
    /// <param name="adapter">The adapter.</param>
    /// <param name="contextId">The <see cref="ContextRegistry" /> id of the context that receives the callbacks.</param>
    /// <param name="label">The device label, or null.</param>
    /// <param name="message">The callback's message (empty when none).</param>
    /// <returns>The device, or null.</returns>
    public static Device RequestDevice(Instance instance, Adapter adapter, long contextId, string label, out string message) =>
        RequestDevice(instance, adapter, contextId, label, null, 0, null, out message);

    /// <summary>Requests a device with required features and limits, its callbacks pointed at a context.</summary>
    /// <param name="instance">The instance that owns the adapter.</param>
    /// <param name="adapter">The adapter.</param>
    /// <param name="contextId">The <see cref="ContextRegistry" /> id of the context that receives the callbacks.</param>
    /// <param name="label">The device label, or null.</param>
    /// <param name="features">The required features, or null.</param>
    /// <param name="featureCount">How many.</param>
    /// <param name="limits">The required limits, or null for the defaults.</param>
    /// <param name="message">The callback's message (empty when none).</param>
    /// <returns>The device, or null.</returns>
    public static Device RequestDevice(Instance instance, Adapter adapter, long contextId, string label, FeatureName* features, int featureCount, Limits* limits, out string message)
    {
        RequestState result = default;
        using Utf8Text text = new Utf8Text();
        DeviceDescriptor descriptor = default;
        descriptor.Label = text.View(label);
        descriptor.RequiredFeatureCount = (nuint)featureCount;
        descriptor.RequiredFeatures = features;
        descriptor.RequiredLimits = limits;
        descriptor.UncapturedErrorCallbackInfo.Callback = &OnUncapturedError;
        descriptor.UncapturedErrorCallbackInfo.Userdata1 = (void*)(IntPtr)contextId;
        descriptor.DeviceLostCallbackInfo.Mode = CallbackMode.AllowSpontaneous;
        descriptor.DeviceLostCallbackInfo.Callback = &OnDeviceLost;
        descriptor.DeviceLostCallbackInfo.Userdata1 = (void*)(IntPtr)contextId;
        RequestDeviceCallbackInfo info = new RequestDeviceCallbackInfo
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnDevice,
            Userdata1 = &result,
        };

        Native.WebGpu.AdapterRequestDevice(adapter, &descriptor, info);
        Pump(instance, Device.Null, &result.Called);
        message = TakeMessage(result.Message);
        if (result.Called == 0) message = "the device request did not complete";
        return result.Status == (uint)RequestDeviceStatus.Success ? new Device(result.Handle) : Device.Null;
    }

    /// <summary>Maps a buffer for reading and waits for it, polling the device.</summary>
    /// <param name="device">The device.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="size">Bytes to map.</param>
    /// <param name="message">The callback's message (empty when none).</param>
    /// <returns>True when the buffer is mapped.</returns>
    public static bool MapRead(Device device, Buffer buffer, nuint size, out string message) => Map(device, buffer, MapMode.Read, 0, size, out message);

    /// <summary>Maps a staging buffer for reading, waits for it and returns its bytes (unmap or release it afterwards).</summary>
    /// <param name="context">The context whose device owns the buffer.</param>
    /// <param name="staging">The buffer.</param>
    /// <param name="size">Bytes to map.</param>
    /// <returns>The mapped bytes, never null.</returns>
    /// <exception cref="GraphicsException">The buffer could not be mapped, or the device was lost meanwhile.</exception>
    public static byte* MapReadback(GraphicsContext context, Buffer staging, nuint size)
    {
        if (!MapRead(context.Device, staging, size, out string message)) throw new GraphicsException("The readback buffer could not be mapped: " + message);
        byte* mapped = (byte*)Native.WebGpu.BufferGetConstMappedRange(staging, 0, size);
        if (mapped == null) throw NoMappedMemory(context, "The readback buffer");
        return mapped;
    }

    /// <summary>
    /// The error for a buffer that is mapped without memory to read or write: a lost device frees its buffers, mapped
    /// ones included, and the engine then returns null for their mapped range.
    /// </summary>
    /// <param name="context">The context whose device owns the buffer.</param>
    /// <param name="what">The buffer, as the message's first words.</param>
    /// <returns>The exception to throw.</returns>
    public static GraphicsException NoMappedMemory(GraphicsContext context, string what) =>
        new GraphicsException(what + " was mapped, but the engine has no mapped memory for it: the device is lost" + (context.IsLost ? " (" + context.LostReason + ")." : ", destroyed or released."));

    /// <summary>Maps a range of a buffer and waits for it, polling the device.</summary>
    /// <param name="device">The device.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="mode">Read or write.</param>
    /// <param name="offset">The byte offset (multiple of 8).</param>
    /// <param name="size">Bytes to map (multiple of 4).</param>
    /// <param name="message">The callback's message (empty when none).</param>
    /// <returns>True when the buffer is mapped.</returns>
    public static bool Map(Device device, Buffer buffer, MapMode mode, nuint offset, nuint size, out string message)
    {
        // In native memory, not on this stack: a device that is really lost never lets a wait succeed, and the engine
        // then calls back when the buffer is released, long after this method has returned.
        RequestState* result = (RequestState*)NativeMemory.AllocZeroed((nuint)sizeof(RequestState));
        BufferMapCallbackInfo info = new BufferMapCallbackInfo
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnMapped,
            Userdata1 = result,
        };

        Native.WebGpu.BufferMapAsync(buffer, mode, offset, size, info);
        for (int attempt = 0; attempt < PumpAttempts && Volatile.Read(ref result->Called) == 0; attempt++)
        {
            Native.WebGpu.DevicePoll(device, 1, null);
        }

        if (Interlocked.CompareExchange(ref result->Called, RequestState.Abandoned, 0) == 0)
        {
            Native.WebGpu.BufferUnmap(buffer);
            message = "the buffer map did not complete";
            return false;
        }

        message = TakeMessage(result->Message);
        bool mapped = result->Status == (uint)MapAsyncStatus.Success;
        NativeMemory.Free(result);
        return mapped;
    }

    /// <summary>Opens a validation error scope on the device.</summary>
    /// <param name="device">The device.</param>
    public static void PushValidationScope(Device device) => Native.WebGpu.DevicePushErrorScope(device, ErrorFilter.Validation);

    /// <summary>Closes the innermost error scope and returns the error it caught.</summary>
    /// <param name="instance">The instance (pumped when not null).</param>
    /// <param name="device">The device (polled when there is no instance).</param>
    /// <returns>The error message, or null when the scope caught nothing.</returns>
    public static string PopErrorScope(Instance instance, Device device)
    {
        RequestState result = default;
        PopErrorScopeCallbackInfo info = new PopErrorScopeCallbackInfo
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnPopped,
            Userdata1 = &result,
        };

        Native.WebGpu.DevicePopErrorScope(device, info);
        Pump(instance, device, &result.Called);
        string message = TakeMessage(result.Message);
        if (result.Called == 0) return null;
        if (result.Status != (uint)PopErrorScopeStatus.Success) return null;
        return result.Handle == (IntPtr)(int)ErrorType.NoError ? null : (string.IsNullOrEmpty(message) ? "WebGPU reported an error with no message." : message);
    }

    private static void Pump(Instance instance, Device device, int* called)
    {
        for (int attempt = 0; attempt < PumpAttempts && Volatile.Read(ref *called) == 0; attempt++)
        {
            if (!instance.IsNull) Native.WebGpu.InstanceProcessEvents(instance);
            else if (!device.IsNull) Native.WebGpu.DevicePoll(device, 0, null);
            if (Volatile.Read(ref *called) == 0) Thread.Sleep(1);
        }
    }

    // Callback messages are only valid during the callback; copy them out into a GCHandle'd string.
    private static IntPtr KeepMessage(StringView view) => GCHandle.ToIntPtr(GCHandle.Alloc(WgpuString.ToManaged(view) ?? string.Empty));

    private static string TakeMessage(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return string.Empty;
        GCHandle message = GCHandle.FromIntPtr(handle);
        string text = (string)message.Target;
        message.Free();
        return text ?? string.Empty;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnAdapter(RequestAdapterStatus status, Adapter adapter, StringView message, void* userdata1, void* userdata2)
    {
        RequestState* result = (RequestState*)userdata1;
        result->Status = (uint)status;
        result->Handle = adapter.Handle;
        result->Message = KeepMessage(message);
        Volatile.Write(ref result->Called, 1);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnDevice(RequestDeviceStatus status, Device device, StringView message, void* userdata1, void* userdata2)
    {
        RequestState* result = (RequestState*)userdata1;
        result->Status = (uint)status;
        result->Handle = device.Handle;
        result->Message = KeepMessage(message);
        Volatile.Write(ref result->Called, 1);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnMapped(MapAsyncStatus status, StringView message, void* userdata1, void* userdata2)
    {
        RequestState* result = (RequestState*)userdata1;
        result->Status = (uint)status;
        result->Message = KeepMessage(message);
        if (Interlocked.CompareExchange(ref result->Called, 1, 0) == 0) return;

        // Nobody waits any more: the state is this callback's to free.
        TakeMessage(result->Message);
        NativeMemory.Free(result);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnPopped(PopErrorScopeStatus status, ErrorType type, StringView message, void* userdata1, void* userdata2)
    {
        RequestState* result = (RequestState*)userdata1;
        result->Status = (uint)status;
        result->Handle = (IntPtr)(int)type;
        result->Message = KeepMessage(message);
        Volatile.Write(ref result->Called, 1);
    }

    // The native library calls these while it holds the device's error lock: copy the message and return, never
    // call back into WebGPU from here.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnUncapturedError(Device* device, ErrorType type, StringView message, void* userdata1, void* userdata2)
    {
        GraphicsContext owner = ContextRegistry.Find((long)(IntPtr)userdata1);
        owner?.ReportUncapturedError(type, WgpuString.ToManaged(message) ?? string.Empty);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnDeviceLost(Device* device, DeviceLostReason reason, StringView message, void* userdata1, void* userdata2)
    {
        GraphicsContext owner = ContextRegistry.Find((long)(IntPtr)userdata1);
        owner?.ReportDeviceLost(reason, WgpuString.ToManaged(message) ?? string.Empty);
    }

    private struct RequestState
    {
        /// <summary>The value of <see cref="Called" /> when the wait gave up before the callback ran.</summary>
        public const int Abandoned = 2;

        /// <summary>0 until the callback has run, then 1.</summary>
        public int Called;
        public uint Status;
        public IntPtr Handle;
        public IntPtr Message;
    }
}
