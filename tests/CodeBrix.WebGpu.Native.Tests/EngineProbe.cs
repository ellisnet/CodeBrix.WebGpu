using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// What the tests of the engine's failure paths share: the check that the loaded native has the fix under test
/// (without it the call would end the test process), the engine's log, and an adopted device.
/// </summary>
internal static unsafe class EngineProbe
{
    private static readonly ConcurrentQueue<string> Log = new ConcurrentQueue<string>();

    static EngineProbe()
    {
        CodeBrixWebGpuNative.EnsureLoaded();
        WebGpu.SetLogCallback(&OnLog, null);
    }

    /// <summary>
    /// Fails the test, instead of letting it end the process, when the loaded native was built without a patch of
    /// wgpu-native-tools/patches.
    /// </summary>
    /// <param name="number">The patch number, for example <c>0016</c>.</param>
    public static void RequirePatch(string number)
        => Assert.True(
            CodeBrixWebGpuNative.BuildInfo.Patches.Split(',').Any(name => name.StartsWith(number + "-", StringComparison.Ordinal)),
            "The loaded native was built without wgpu-native-tools/patches/" + number + ": rebuild it.");

    /// <summary>Whether the engine has logged a message that contains every one of the given texts.</summary>
    /// <param name="parts">The texts.</param>
    /// <returns>True when one message has them all.</returns>
    public static bool Logged(params string[] parts)
        => Log.Any(message => parts.All(part => message.Contains(part, StringComparison.Ordinal)));

    /// <summary>Provokes a validation error on a device by creating an impossible buffer.</summary>
    /// <param name="device">The device.</param>
    /// <param name="label">The buffer's label, which the error message names.</param>
    public static void ProvokeValidationError(Device device, string label)
    {
        using WgpuUtf8String text = new WgpuUtf8String(label);
        BufferDescriptor descriptor = new BufferDescriptor { Label = text.View, Usage = BufferUsage.MapRead | BufferUsage.MapWrite, Size = 16 };
        WebGpu.BufferRelease(WebGpu.DeviceCreateBuffer(device, &descriptor));
    }

    /// <summary>Waits until a device's queue is empty.</summary>
    /// <param name="device">The device.</param>
    /// <returns>What the bounded poll reports.</returns>
    public static CodebrixPollResult Poll(Device device)
    {
        CodebrixPollResult result = default;
        WebGpu.CodebrixDevicePoll(device, 1, 10_000_000_000, null, &result);
        return result;
    }

    /// <summary>Skips the test when a session's machine cannot lose a device through the engine's memory budget.</summary>
    /// <param name="gpu">The session.</param>
    public static void RequireMemoryBudget(GpuSession gpu)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The memory budget is exercised on Linux (Vulkan).");
        CodebrixVulkanDeviceInfo info = default;
        Assert.Equal(Status.Success, WebGpu.CodebrixDeviceGetVulkanInfo(gpu.Device, &info));
        bool offered = false;
        for (nuint index = 0; index < info.EnabledDeviceExtensionCount; index++)
        {
            offered |= WgpuString.ToManaged(info.EnabledDeviceExtensions[index].Name) == "VK_EXT_memory_budget";
        }

        Assert.SkipUnless(offered, "The driver has no VK_EXT_memory_budget.");
    }

    /// <summary>
    /// Requests a device that its first submission or poll really loses: its instance has a memory budget of 0 percent.
    /// Needs patches 0024 and 0025, and <see cref="RequireMemoryBudget" />.
    /// </summary>
    /// <param name="descriptor">The device descriptor, or null.</param>
    /// <param name="instance">The device's instance.</param>
    /// <param name="adapter">The device's adapter.</param>
    /// <returns>The device.</returns>
    public static Device RequestDoomedDevice(DeviceDescriptor* descriptor, out Instance instance, out Adapter adapter)
    {
        byte budget = 0;
        InstanceExtras extras = new InstanceExtras { Backends = GpuSession.PlatformBackend, BudgetForDeviceLoss = &budget };
        extras.Chain.SType = InstanceExtras.StructType;
        InstanceDescriptor instanceDescriptor = new InstanceDescriptor { NextInChain = &extras.Chain };
        instance = WebGpu.CreateInstance(&instanceDescriptor);
        adapter = GpuSession.RequestAdapter(instance, out string _);
        Device device = GpuSession.RequestDevice(instance, adapter, descriptor, out string message);
        Assert.False(device.IsNull, message);
        return device;
    }

    /// <summary>How many messages with every one of the given texts the engine has logged.</summary>
    /// <param name="parts">The texts.</param>
    /// <returns>The number of messages.</returns>
    public static int CountLogged(params string[] parts)
        => Log.Count(message => parts.All(part => message.Contains(part, StringComparison.Ordinal)));

    /// <summary>Adopts a session's VkDevice into a second instance; Linux only.</summary>
    /// <param name="gpu">The session, which must outlive the result.</param>
    /// <param name="instance">The second instance.</param>
    /// <param name="adapter">The adopted device's adapter.</param>
    /// <returns>The adopted device.</returns>
    public static Device AdoptVulkanDevice(GpuSession gpu, out Instance instance, out Adapter adapter) => AdoptVulkanDevice(gpu.Device, out instance, out adapter);

    /// <summary>Adopts a device's VkDevice into a second instance; Linux only.</summary>
    /// <param name="owner">The device, whose VkDevice must outlive the result.</param>
    /// <param name="instance">The second instance.</param>
    /// <param name="adapter">The adopted device's adapter.</param>
    /// <param name="getInstanceProcAddr">The <c>vkGetInstanceProcAddr</c> the adopted device's Vulkan functions come from; null = the owner's.</param>
    /// <returns>The adopted device.</returns>
    public static Device AdoptVulkanDevice(Device owner, out Instance instance, out Adapter adapter, void* getInstanceProcAddr = null)
    {
        CodebrixVulkanDeviceInfo source = default;
        Assert.Equal(Status.Success, WebGpu.CodebrixDeviceGetVulkanInfo(owner, &source));
        InstanceExtras extras = new InstanceExtras { Backends = InstanceBackend.Vulkan };
        extras.Chain.SType = InstanceExtras.StructType;
        InstanceDescriptor instanceDescriptor = new InstanceDescriptor { NextInChain = &extras.Chain };
        instance = WebGpu.CreateInstance(&instanceDescriptor);
        CodebrixVulkanAdoptDescriptor adopt = new CodebrixVulkanAdoptDescriptor
        {
            Instance = source.Instance,
            PhysicalDevice = source.PhysicalDevice,
            Device = source.Device,
            QueueFamilyIndex = source.QueueFamilyIndex,
            QueueIndex = source.QueueIndex,
            InstanceApiVersion = source.InstanceApiVersion,
            GetInstanceProcAddr = getInstanceProcAddr == null ? source.GetInstanceProcAddr : getInstanceProcAddr,
            EnabledInstanceExtensionCount = source.EnabledInstanceExtensionCount,
            EnabledInstanceExtensions = source.EnabledInstanceExtensions,
            EnabledDeviceExtensionCount = source.EnabledDeviceExtensionCount,
            EnabledDeviceExtensions = source.EnabledDeviceExtensions,
        };
        Adapter adoptedAdapter = default;
        Device device = default;
        Assert.Equal(Status.Success, WebGpu.CodebrixInstanceAdoptVulkanDevice(instance, &adopt, &adoptedAdapter, &device));
        adapter = adoptedAdapter;
        return device;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnLog(LogLevel level, StringView message, void* userdata) => Log.Enqueue(WgpuString.ToManaged(message) ?? string.Empty);
}
