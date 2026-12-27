namespace CodeBrix.WebGpu.Native;

/// <summary>
/// An object that owns a WebGPU device and lets other code use it - the contract through which two libraries that
/// both build on this binding share ONE device without referencing each other. The owner implements it (for example
/// <c>WebGpuSkiaDevice</c>); a consumer accepts it (for example <c>GraphicsContext.Wrap</c>).
/// </summary>
/// <remarks>
/// <para>
/// Ownership: every handle stays owned by the source. Reading a property takes NO reference. The handles are valid
/// until the source is disposed (or otherwise releases its device). A consumer that keeps ANY of them longer than one
/// call always takes a reference of the DEVICE (<see cref="WebGpu.DeviceAddRef" />), and one of every other handle it
/// keeps (<see cref="WebGpu.QueueAddRef" />, <see cref="WebGpu.AdapterAddRef" />,
/// <see cref="WebGpu.InstanceAddRef" />), and later releases exactly those, the device after the queue and the
/// instance last. Then the source and the consumer may be disposed in either order.
/// </para>
/// <para>
/// The last <see cref="WebGpu.DeviceRelease" /> destroys the device, and only references of the device count: with a
/// reference of the queue, a buffer or a texture alone the handle stays valid but stops working when the source lets
/// the device go (its errors are then only logged). A source that ends the device for everybody
/// (<see cref="WebGpu.DeviceDestroy" />) leaves the consumer with a lost device.
/// </para>
/// <para>
/// Threading and ordering: the source and its consumers submit to the same <see cref="Queue" />, so the order of
/// their calls orders their GPU work. Use the device from one thread unless the source says otherwise.
/// </para>
/// <para>
/// Errors: a consumer installs no callbacks of its own on a device it did not create; it listens with a
/// <see cref="WebGpuFaultListener" /> or uses error scopes. No uncaptured error ends the process. Check
/// <see cref="HasUncapturedErrorHandler" /> before relying on the source to hear them: when it is false they are only
/// logged (<see cref="WebGpu.SetLogCallback" />), and once the source has been disposed nobody may hear them at all.
/// </para>
/// </remarks>
public interface IWebGpuDeviceSource
{
    /// <summary>
    /// The instance the adapter and device belong to (needed to create window surfaces on the device). May be null
    /// when the source does not have one.
    /// </summary>
    Instance Instance { get; }

    /// <summary>The adapter the device was created on (needed for surface capabilities). May be null when the source does not have one.</summary>
    Adapter Adapter { get; }

    /// <summary>The device. Null when the source has no usable device (for example it could not create one or has been disposed).</summary>
    Device Device { get; }

    /// <summary>The device's queue (the one the source itself submits to). Null exactly when <see cref="Device" /> is null.</summary>
    Queue Queue { get; }

    /// <summary>The native GPU API the device runs on; <see cref="BackendType.Undefined" /> when there is no device.</summary>
    BackendType Backend { get; }

    /// <summary>
    /// True when the source installed an uncaptured-error callback on the device (so validation errors that no error
    /// scope catches are reported to the source). False when it did not - for example a device adopted over a native
    /// device the application created: the engine's default handler then only logs an uncaptured error,
    /// so a consumer checks risky work inside error scopes (<see cref="WebGpu.DevicePushErrorScope" /> /
    /// <see cref="WebGpu.DevicePopErrorScope" />).
    /// </summary>
    bool HasUncapturedErrorHandler { get; }
}
