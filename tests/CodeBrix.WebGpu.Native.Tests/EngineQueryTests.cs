using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The questions wgpu-native-tools/patches/0020 answers: a device's adapter information, the instance and WGSL
/// language features, a function's address by name, and the instance requests this engine refuses. Tests that need a
/// device skip, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class EngineQueryTests : IClassFixture<GpuFixture>
{
    // WGSL's name of every language feature webgpu.h knows.
    private static readonly Dictionary<WGSLLanguageFeatureName, string> WgslNames = new Dictionary<WGSLLanguageFeatureName, string>
    {
        [WGSLLanguageFeatureName.ReadonlyAndReadwriteStorageTextures] = "readonly_and_readwrite_storage_textures",
        [WGSLLanguageFeatureName.Packed4x8IntegerDotProduct] = "packed_4x8_integer_dot_product",
        [WGSLLanguageFeatureName.UnrestrictedPointerParameters] = "unrestricted_pointer_parameters",
        [WGSLLanguageFeatureName.PointerCompositeAccess] = "pointer_composite_access",
        [WGSLLanguageFeatureName.UniformBufferStandardLayout] = "uniform_buffer_standard_layout",
        [WGSLLanguageFeatureName.SubgroupId] = "subgroup_id",
        [WGSLLanguageFeatureName.TextureAndSamplerLet] = "texture_and_sampler_let",
        [WGSLLanguageFeatureName.SubgroupUniformity] = "subgroup_uniformity",
        [WGSLLanguageFeatureName.TextureFormatsTier1] = "texture_formats_tier1",
        [WGSLLanguageFeatureName.LinearIndexing] = "linear_indexing",
    };

    private readonly GpuSession gpu;

    public EngineQueryTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0020");
    }

    private static object Describe(AdapterInfo info)
    {
        object result = (
            WgpuString.ToManaged(info.Vendor), WgpuString.ToManaged(info.Architecture), WgpuString.ToManaged(info.Device), WgpuString.ToManaged(info.Description),
            info.BackendType, info.AdapterType, (info.VendorID, info.DeviceID, info.SubgroupMinSize, info.SubgroupMaxSize));
        WebGpu.AdapterInfoFreeMembers(info);
        return result;
    }

    [Fact]
    public void DeviceGetAdapterInfo_is_the_adapters_own_information()
    {
        //Arrange
        RequireGpu();
        AdapterInfo ofAdapter = default;
        AdapterInfo ofDevice = default;

        //Act
        WebGpu.AdapterGetInfo(gpu.Adapter, &ofAdapter).Should().Be(Status.Success);
        Status status = WebGpu.DeviceGetAdapterInfo(gpu.Device, &ofDevice);

        //Assert
        status.Should().Be(Status.Success);
        ofDevice.BackendType.Should().Be(GpuSession.ExpectedBackendType);
        ofDevice.SubgroupMinSize.Should().BeGreaterThan(0u);
        ofDevice.SubgroupMaxSize.Should().BeGreaterThanOrEqualTo(ofDevice.SubgroupMinSize);
        Describe(ofDevice).Should().Be(Describe(ofAdapter));
        WebGpu.DeviceGetAdapterInfo(gpu.Device, null).Should().Be(Status.Error);
        WebGpu.DeviceGetAdapterInfo(Device.Null, &ofDevice).Should().Be(Status.Error);
    }

    [Fact]
    public void DeviceGetAdapterInfo_answers_for_an_adopted_device()
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Adoption is exercised on Linux (Vulkan).");
        RequireGpu();
        Device device = EngineProbe.AdoptVulkanDevice(gpu, out Instance instance, out Adapter adapter);
        AdapterInfo source = default;
        AdapterInfo adopted = default;

        //Act
        WebGpu.DeviceGetAdapterInfo(gpu.Device, &source).Should().Be(Status.Success);
        Status status = WebGpu.DeviceGetAdapterInfo(device, &adopted);

        //Assert
        status.Should().Be(Status.Success);
        adopted.VendorID.Should().Be(source.VendorID);
        adopted.DeviceID.Should().Be(source.DeviceID);
        WgpuString.ToManaged(adopted.Device).Should().Be(WgpuString.ToManaged(source.Device));
        WebGpu.AdapterInfoFreeMembers(source);
        WebGpu.AdapterInfoFreeMembers(adopted);
        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }

    [Fact]
    public void GetInstanceFeatures_lists_what_HasInstanceFeature_confirms()
    {
        //Arrange
        EngineProbe.RequirePatch("0020");
        SupportedInstanceFeatures supported = default;

        //Act
        WebGpu.GetInstanceFeatures(&supported);
        InstanceFeatureName[] listed = new ReadOnlySpan<InstanceFeatureName>(supported.Features, (int)supported.FeatureCount).ToArray();
        WebGpu.SupportedInstanceFeaturesFreeMembers(supported);

        //Assert
        listed.Should().Equal(InstanceFeatureName.ShaderSourceSPIRV, InstanceFeatureName.MultipleDevicesPerAdapter);
        foreach (InstanceFeatureName feature in Enum.GetValues<InstanceFeatureName>())
        {
            (WebGpu.HasInstanceFeature(feature) != 0).Should().Be(Array.IndexOf(listed, feature) >= 0, feature.ToString());
        }
    }

    [Fact]
    public void one_adapter_makes_several_devices_as_the_instance_feature_says()
    {
        //Arrange
        RequireGpu();

        //Act
        Device second = GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, null, out string _);
        Device third = GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, null, out string _);

        //Assert
        second.IsNull.Should().BeFalse();
        third.IsNull.Should().BeFalse();
        WebGpu.DeviceRelease(second);
        WebGpu.DeviceRelease(third);
    }

    [Fact]
    public void CreateInstance_refuses_timed_waits_and_unknown_instance_features()
    {
        //Arrange
        EngineProbe.RequirePatch("0020");
        InstanceLimits limits = new InstanceLimits { TimedWaitAnyMaxCount = 1 };
        InstanceDescriptor timed = new InstanceDescriptor { RequiredLimits = &limits };
        InstanceFeatureName* lacking = stackalloc InstanceFeatureName[] { InstanceFeatureName.ShaderSourceSPIRV, InstanceFeatureName.TimedWaitAny };
        InstanceDescriptor unsupported = new InstanceDescriptor { RequiredFeatureCount = 2, RequiredFeatures = lacking };
        InstanceLimits none = default;
        InstanceFeatureName* offered = stackalloc InstanceFeatureName[] { InstanceFeatureName.ShaderSourceSPIRV, InstanceFeatureName.MultipleDevicesPerAdapter };
        InstanceDescriptor supported = new InstanceDescriptor { RequiredFeatureCount = 2, RequiredFeatures = offered, RequiredLimits = &none };

        //Act
        Instance timedInstance = WebGpu.CreateInstance(&timed);
        Instance unsupportedInstance = WebGpu.CreateInstance(&unsupported);
        Instance supportedInstance = WebGpu.CreateInstance(&supported);

        //Assert
        timedInstance.IsNull.Should().BeTrue();
        unsupportedInstance.IsNull.Should().BeTrue();
        supportedInstance.IsNull.Should().BeFalse();
        EngineProbe.Logged("wgpuCreateInstance", "timed waits").Should().BeTrue();
        EngineProbe.Logged("wgpuCreateInstance", "0x00000001").Should().BeTrue();
        WebGpu.InstanceRelease(supportedInstance);
    }

    [Fact]
    public void the_WGSL_language_features_are_exactly_those_the_compiler_accepts()
    {
        //Arrange
        RequireGpu();
        SupportedWGSLLanguageFeatures supported = default;
        WebGpu.InstanceGetWGSLLanguageFeatures(gpu.Instance, &supported);
        WGSLLanguageFeatureName[] listed = new ReadOnlySpan<WGSLLanguageFeatureName>(supported.Features, (int)supported.FeatureCount).ToArray();
        WebGpu.SupportedWGSLLanguageFeaturesFreeMembers(supported);
        List<string> problems = new List<string>();

        //Act
        foreach (WGSLLanguageFeatureName feature in Enum.GetValues<WGSLLanguageFeatureName>())
        {
            WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
            WebGpu.ShaderModuleRelease(gpu.CreateWgslModule("requires " + WgslNames[feature] + ";\n" + WgslSources.DoubleEveryElement));
            bool compiles = gpu.PopErrorScope().Type == ErrorType.NoError;
            bool has = WebGpu.InstanceHasWGSLLanguageFeature(gpu.Instance, feature) != 0;
            bool isListed = Array.IndexOf(listed, feature) >= 0;
            if (has != compiles || isListed != compiles) problems.Add(feature + ": compiles " + compiles + ", has " + has + ", listed " + isListed);
        }

        //Assert
        listed.Should().NotBeEmpty();
        problems.Should().BeEmpty();
        WebGpu.InstanceHasWGSLLanguageFeature(gpu.Instance, (WGSLLanguageFeatureName)0x7FFF).Should().Be(0u);
    }

    [Fact]
    public void GetProcAddress_finds_every_exported_function_and_nothing_else()
    {
        //Arrange
        EngineProbe.RequirePatch("0020");
        CodebrixProcTable* table = CodeBrixWebGpuNative.GetProcTable();
        IntPtr* entries = (IntPtr*)((byte*)table + CodebrixProcTable.HeaderSize);
        List<string> problems = new List<string>();

        //Act
        for (int ordinal = 0; ordinal < CodebrixProcTable.Symbols.Count; ordinal++)
        {
            using WgpuUtf8String name = new WgpuUtf8String(CodebrixProcTable.Symbols[ordinal]);
            IntPtr address = (IntPtr)WebGpu.GetProcAddress(name.View);
            if (address == IntPtr.Zero || address != entries[ordinal]) problems.Add(CodebrixProcTable.Symbols[ordinal]);
        }

        using WgpuUtf8String version = new WgpuUtf8String("wgpuGetVersion");
        uint viaAddress = ((delegate* unmanaged[Cdecl]<uint>)WebGpu.GetProcAddress(version.View))();
        using WgpuUtf8String unknown = new WgpuUtf8String("wgpuNoSuchFunction");
        using WgpuUtf8String empty = new WgpuUtf8String(string.Empty);

        //Assert
        problems.Should().BeEmpty();
        viaAddress.Should().Be(WebGpu.GetVersion());
        ((IntPtr)WebGpu.GetProcAddress(unknown.View)).Should().Be(IntPtr.Zero);
        ((IntPtr)WebGpu.GetProcAddress(empty.View)).Should().Be(IntPtr.Zero);
        ((IntPtr)WebGpu.GetProcAddress(WgpuString.Null)).Should().Be(IntPtr.Zero);
    }
}
