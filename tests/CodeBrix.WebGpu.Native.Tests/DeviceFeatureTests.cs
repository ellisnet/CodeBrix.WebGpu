using System;
using System.Collections.Generic;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Required features of a device request (wgpu-native-tools/patches/0017): a feature the engine does not know fails
/// the request, and the feature questions agree with each other. Every test skips, with the reason, when the machine
/// has no adapter.
/// </summary>
public unsafe class DeviceFeatureTests : IClassFixture<GpuFixture>
{
    // A value of another WebGPU engine (Dawn's HostMappedPointer).
    private const FeatureName Foreign = (FeatureName)0x0005000F;

    private readonly GpuSession gpu;

    public DeviceFeatureTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0017");
    }

    private Device Request(out string message, params FeatureName[] features)
    {
        fixed (FeatureName* required = features)
        {
            DeviceDescriptor descriptor = new DeviceDescriptor { RequiredFeatureCount = (nuint)features.Length, RequiredFeatures = required };
            return GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, &descriptor, out message);
        }
    }

    private static List<FeatureName> Take(SupportedFeatures supported)
    {
        List<FeatureName> features = new ReadOnlySpan<FeatureName>(supported.Features, (int)supported.FeatureCount).ToArray().ToList();
        WebGpu.SupportedFeaturesFreeMembers(supported);
        return features;
    }

    private bool AdapterIsCore()
    {
        CodebrixDownlevelCapabilities capabilities = default;
        WebGpu.CodebrixAdapterGetDownlevelCapabilities(gpu.Adapter, &capabilities).Should().Be(Status.Success);
        return capabilities.WebgpuCompliant != 0;
    }

    [Fact]
    public void a_request_for_a_feature_the_engine_does_not_know_fails_and_names_it()
    {
        //Arrange
        RequireGpu();

        //Act
        Device alone = Request(out string aloneMessage, Foreign);
        Device mixed = Request(out string mixedMessage, (FeatureName)NativeFeature.TextureAdapterSpecificFormatFeatures, Foreign, (FeatureName)0x7001);

        //Assert
        alone.IsNull.Should().BeTrue();
        aloneMessage.Should().Contain("0x0005000F");
        mixed.IsNull.Should().BeTrue();
        mixedMessage.Should().Contain("0x0005000F, 0x00007001");
        mixedMessage.Should().NotContain("0x00030002");
        WebGpu.AdapterHasFeature(gpu.Adapter, Foreign).Should().Be(0u);
        WebGpu.DeviceHasFeature(gpu.Device, Foreign).Should().Be(0u);
    }

    [Fact]
    public void a_request_for_a_known_feature_the_adapter_lacks_fails()
    {
        //Arrange
        RequireGpu();
        FeatureName[] lacking = Enum.GetValues<FeatureName>().Where(f => WebGpu.AdapterHasFeature(gpu.Adapter, f) == 0).ToArray();

        //Assert
        lacking.Should().NotBeEmpty();
        foreach (FeatureName feature in lacking)
        {
            Device device = Request(out string message, feature);
            device.IsNull.Should().BeTrue("the adapter does not have " + feature);
            message.Should().NotBeNullOrEmpty();
        }
    }

    [Fact]
    public void CoreFeaturesAndLimits_says_whether_the_adapter_is_a_core_one()
    {
        //Arrange
        RequireGpu();
        bool core = AdapterIsCore();

        //Act
        Device device = Request(out string message, FeatureName.CoreFeaturesAndLimits);
        SupportedFeatures deviceFeatures = default;
        uint deviceHas = 0;
        if (!device.IsNull)
        {
            deviceHas = WebGpu.DeviceHasFeature(device, FeatureName.CoreFeaturesAndLimits);
            WebGpu.DeviceGetFeatures(device, &deviceFeatures);
            WebGpu.DeviceRelease(device);
        }

        //Assert
        (WebGpu.AdapterHasFeature(gpu.Adapter, FeatureName.CoreFeaturesAndLimits) != 0).Should().Be(core);
        device.IsNull.Should().Be(!core, message);
        (deviceHas != 0).Should().Be(core);
        Take(deviceFeatures).Contains(FeatureName.CoreFeaturesAndLimits).Should().Be(core);
    }

    [Fact]
    public void the_feature_list_and_the_feature_question_agree()
    {
        //Arrange
        RequireGpu();
        SupportedFeatures supported = default;
        WebGpu.AdapterGetFeatures(gpu.Adapter, &supported);
        List<FeatureName> listed = Take(supported);

        //Act
        List<FeatureName> answered = Enum.GetValues<FeatureName>()
            .Concat(Enum.GetValues<NativeFeature>().Select(f => (FeatureName)f))
            .Where(f => WebGpu.AdapterHasFeature(gpu.Adapter, f) != 0)
            .ToList();

        //Assert
        listed.Should().OnlyHaveUniqueItems();
        listed.OrderBy(f => (uint)f).Should().Equal(answered.OrderBy(f => (uint)f));
    }
}
