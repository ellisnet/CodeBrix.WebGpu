using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The Vulkan extensions an application needs to take frames from another Vulkan device
/// (wgpu-native-tools/patches/0046): enabled on the engine's own devices, and not demanded of an adopted one. Linux with
/// Vulkan; hardware buffers need a device (wgpu-native-tools/android/frame-sharing-check.c).
/// </summary>
public unsafe class FrameSharingExtensionTests : IClassFixture<GpuFixture>
{
    private const string SemaphoreFd = "VK_KHR_external_semaphore_fd";
    private const string ForeignQueue = "VK_EXT_queue_family_foreign";
    private const int OpaqueFd = 1;

    private readonly GpuSession gpu;

    public FrameSharingExtensionTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExportSemaphoreInfo
    {
        public int Type;
        public void* Next;
        public int HandleTypes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SemaphoreInfo
    {
        public int Type;
        public void* Next;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SemaphoreGetFdInfo
    {
        public int Type;
        public void* Next;
        public ulong Semaphore;
        public int HandleType;
    }

    [DllImport("libc", EntryPoint = "close")]
    private static extern int CloseFile(int file);

    private CodebrixVulkanDeviceInfo VulkanInfo()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The Vulkan extras are exercised on Linux.");
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0046");
        CodebrixVulkanDeviceInfo info = default;
        WebGpu.CodebrixDeviceGetVulkanInfo(gpu.Device, &info).Should().Be(Status.Success);
        return info;
    }

    private static List<string> Enabled(CodebrixVulkanDeviceInfo info)
    {
        List<string> names = new List<string>();
        for (nuint index = 0; index < info.EnabledDeviceExtensionCount; index++) names.Add(WgpuString.ToManaged(info.EnabledDeviceExtensions[index].Name));
        return names;
    }

    private static void* InstanceFunction(CodebrixVulkanDeviceInfo info, ReadOnlySpan<byte> name)
    {
        fixed (byte* text = name) return ((delegate* unmanaged[Cdecl]<void*, byte*, void*>)info.GetInstanceProcAddr)(info.Instance, text);
    }

    private static void* DeviceFunction(CodebrixVulkanDeviceInfo info, ReadOnlySpan<byte> name)
    {
        fixed (byte* text = name) return ((delegate* unmanaged[Cdecl]<void*, byte*, void*>)InstanceFunction(info, "vkGetDeviceProcAddr"u8))(info.Device, text);
    }

    // The names the driver offers: VkExtensionProperties is a name of 256 bytes and a version.
    private static HashSet<string> Offered(CodebrixVulkanDeviceInfo info)
    {
        delegate* unmanaged[Cdecl]<void*, byte*, uint*, byte*, int> enumerate =
            (delegate* unmanaged[Cdecl]<void*, byte*, uint*, byte*, int>)InstanceFunction(info, "vkEnumerateDeviceExtensionProperties"u8);
        uint count = 0;
        enumerate(info.PhysicalDevice, null, &count, null).Should().Be(0);
        byte[] properties = new byte[count * 260];
        fixed (byte* first = properties) enumerate(info.PhysicalDevice, null, &count, first).Should().Be(0);
        HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
        fixed (byte* first = properties)
        {
            for (uint index = 0; index < count; index++) names.Add(Marshal.PtrToStringUTF8((nint)(first + (index * 260))));
        }

        return names;
    }

    [Fact]
    public void the_engines_own_device_has_every_sharing_extension_the_driver_offers()
    {
        //Arrange
        CodebrixVulkanDeviceInfo info = VulkanInfo();
        string[] wanted = { SemaphoreFd, ForeignQueue };
        HashSet<string> offered = Offered(info);

        //Act
        List<string> enabled = Enabled(info);

        //Assert
        enabled.Intersect(wanted).Should().BeEquivalentTo(wanted.Where(offered.Contains));
        enabled.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void a_semaphore_of_the_engines_device_can_be_given_away_as_a_file()
    {
        //Arrange
        CodebrixVulkanDeviceInfo info = VulkanInfo();
        Assert.SkipUnless(Offered(info).Contains(SemaphoreFd), "The driver does not offer " + SemaphoreFd + ".");
        void* getFile = DeviceFunction(info, "vkGetSemaphoreFdKHR"u8);
        Assert.True(getFile != null, "vkGetSemaphoreFdKHR exists only where its extension is enabled.");
        ExportSemaphoreInfo export = new ExportSemaphoreInfo { Type = 1000077000, HandleTypes = OpaqueFd };
        SemaphoreInfo create = new SemaphoreInfo { Type = 9, Next = &export };
        ulong semaphore = 0;
        int file = -1;

        //Act
        int created = ((delegate* unmanaged[Cdecl]<void*, SemaphoreInfo*, void*, ulong*, int>)DeviceFunction(info, "vkCreateSemaphore"u8))(info.Device, &create, null, &semaphore);
        SemaphoreGetFdInfo get = new SemaphoreGetFdInfo { Type = 1000079001, Semaphore = semaphore, HandleType = OpaqueFd };
        int given = ((delegate* unmanaged[Cdecl]<void*, SemaphoreGetFdInfo*, int*, int>)getFile)(info.Device, &get, &file);

        //Assert
        created.Should().Be(0);
        given.Should().Be(0);
        file.Should().BeGreaterThanOrEqualTo(0);

        //Cleanup
        CloseFile(file);
        ((delegate* unmanaged[Cdecl]<void*, ulong, void*, void>)DeviceFunction(info, "vkDestroySemaphore"u8))(info.Device, semaphore, null);
    }

    [Fact]
    public void an_adopted_device_does_not_need_the_sharing_extensions()
    {
        //Arrange
        CodebrixVulkanDeviceInfo info = VulkanInfo();
        List<CodebrixName> others = new List<CodebrixName>();
        for (nuint index = 0; index < info.EnabledDeviceExtensionCount; index++)
        {
            string name = WgpuString.ToManaged(info.EnabledDeviceExtensions[index].Name);
            if (name != SemaphoreFd && name != ForeignQueue) others.Add(info.EnabledDeviceExtensions[index]);
        }

        InstanceExtras extras = new InstanceExtras { Backends = InstanceBackend.Vulkan };
        extras.Chain.SType = InstanceExtras.StructType;
        InstanceDescriptor instanceDescriptor = new InstanceDescriptor { NextInChain = &extras.Chain };
        Instance instance = WebGpu.CreateInstance(&instanceDescriptor);
        Adapter adapter = default;
        Device device = default;
        Status status;

        //Act
        fixed (CodebrixName* names = others.ToArray())
        {
            CodebrixVulkanAdoptDescriptor adopt = new CodebrixVulkanAdoptDescriptor
            {
                Instance = info.Instance,
                PhysicalDevice = info.PhysicalDevice,
                Device = info.Device,
                QueueFamilyIndex = info.QueueFamilyIndex,
                QueueIndex = info.QueueIndex,
                InstanceApiVersion = info.InstanceApiVersion,
                GetInstanceProcAddr = info.GetInstanceProcAddr,
                EnabledInstanceExtensionCount = info.EnabledInstanceExtensionCount,
                EnabledInstanceExtensions = info.EnabledInstanceExtensions,
                EnabledDeviceExtensionCount = (nuint)others.Count,
                EnabledDeviceExtensions = names,
            };
            using (VulkanAdoptRequirements requirements = VulkanAdoptRequirements.Query(&adopt))
            {
                requirements.RequiredDeviceExtensions.Should().NotContain(SemaphoreFd).And.NotContain(ForeignQueue);
            }

            status = WebGpu.CodebrixInstanceAdoptVulkanDevice(instance, &adopt, &adapter, &device);
        }

        //Assert
        status.Should().Be(Status.Success, "a device that was accepted before the patch still is");
        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }
}
