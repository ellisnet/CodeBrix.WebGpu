using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The functions this engine cannot implement (wgpu-native-tools/patches/0019) fail as webgpu.h says, or do nothing;
/// none of them ends the process. Tests that need a device skip, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class UnsupportedFunctionTests : IClassFixture<GpuFixture>
{
    private readonly GpuSession gpu;

    public UnsupportedFunctionTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0019");
    }

    [Fact]
    public void no_function_is_marked_as_ending_the_process()
    {
        //Arrange
        EngineProbe.RequirePatch("0030");

        //Act
        string[] symbols = CodebrixProcTable.Symbols
            .Where(symbol => CodeBrixWebGpuNative.GetProcStatus(symbol) is CodebrixProcStatus.AbortsUnimplemented or CodebrixProcStatus.AbortsOnError)
            .ToArray();

        //Assert
        symbols.Should().BeEmpty();
    }

    [Fact]
    public void every_SetLabel_function_does_nothing()
    {
        //Arrange
        RequireGpu();
        gpu.ClearUncapturedErrors();
        using WgpuUtf8String text = new WgpuUtf8String("a label");
        StringView label = text.View;
        Buffer buffer = gpu.CreateBuffer(BufferUsage.CopyDst, 16);
        ShaderModule module = gpu.CreateWgslModule(WgslSources.DoubleEveryElement);
        ComputePipeline pipeline = gpu.CreateComputePipeline(module, PipelineLayout.Null);
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);

        //Act
        WebGpu.DeviceSetLabel(gpu.Device, label);
        WebGpu.QueueSetLabel(gpu.Queue, label);
        WebGpu.BufferSetLabel(buffer, label);
        WebGpu.ShaderModuleSetLabel(module, label);
        WebGpu.ComputePipelineSetLabel(pipeline, label);
        WebGpu.CommandEncoderSetLabel(encoder, label);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.CommandBufferSetLabel(commands, label);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);

        // They read neither the object nor the label, so the rest needs no object.
        WebGpu.BindGroupSetLabel(BindGroup.Null, label);
        WebGpu.BindGroupLayoutSetLabel(BindGroupLayout.Null, label);
        WebGpu.ComputePassEncoderSetLabel(ComputePassEncoder.Null, label);
        WebGpu.ExternalTextureSetLabel(ExternalTexture.Null, label);
        WebGpu.PipelineLayoutSetLabel(PipelineLayout.Null, label);
        WebGpu.QuerySetSetLabel(QuerySet.Null, label);
        WebGpu.RenderBundleSetLabel(RenderBundle.Null, label);
        WebGpu.RenderBundleEncoderSetLabel(RenderBundleEncoder.Null, label);
        WebGpu.RenderPassEncoderSetLabel(RenderPassEncoder.Null, label);
        WebGpu.RenderPipelineSetLabel(RenderPipeline.Null, label);
        WebGpu.SamplerSetLabel(Sampler.Null, label);
        WebGpu.SurfaceSetLabel(Surface.Null, label);
        WebGpu.TextureSetLabel(Texture.Null, label);
        WebGpu.TextureViewSetLabel(TextureView.Null, label);

        //Assert
        gpu.UncapturedErrors.Should().BeEmpty();
        CodebrixProcTable.Symbols.Where(symbol => symbol.EndsWith("SetLabel", System.StringComparison.Ordinal))
            .Should().AllSatisfy(symbol => CodeBrixWebGpuNative.GetProcStatus(symbol).Should().Be(CodebrixProcStatus.Unsupported));
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.ComputePipelineRelease(pipeline);
        WebGpu.ShaderModuleRelease(module);
        WebGpu.BufferRelease(buffer);
    }

    [Fact]
    public void InstanceWaitAny_and_DeviceGetLostFuture_say_that_there_are_no_futures()
    {
        //Arrange
        RequireGpu();
        FutureWaitInfo wait = default;

        //Act
        Future lost = WebGpu.DeviceGetLostFuture(gpu.Device);
        wait.Future = lost;
        WaitStatus polled = WebGpu.InstanceWaitAny(gpu.Instance, 1, &wait, 0);
        WaitStatus waited = WebGpu.InstanceWaitAny(gpu.Instance, 1, &wait, 1_000_000);

        //Assert
        lost.Id.Should().Be(0UL);
        polled.Should().Be(WaitStatus.Error);
        waited.Should().Be(WaitStatus.Error);
        wait.Completed.Should().Be(0u);
        EngineProbe.Logged("wgpuInstanceWaitAny").Should().BeTrue();
        EngineProbe.Logged("wgpuDeviceGetLostFuture").Should().BeTrue();
    }

    [Fact]
    public void ExternalTexture_reference_counting_does_nothing()
    {
        //Arrange
        EngineProbe.RequirePatch("0019");

        //Act
        WebGpu.ExternalTextureAddRef(ExternalTexture.Null);
        WebGpu.ExternalTextureRelease(ExternalTexture.Null);

        //Assert
        EngineProbe.Logged("wgpuExternalTextureAddRef").Should().BeTrue();
        EngineProbe.Logged("wgpuExternalTextureRelease").Should().BeTrue();
    }

    [Fact]
    public void TextureGetTextureBindingViewDimension_is_undefined_as_on_every_core_device()
    {
        //Arrange
        RequireGpu();
        TextureDescriptor descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.TextureBinding,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D { Width = 8, Height = 8, DepthOrArrayLayers = 6 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        Texture texture = WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);

        //Act
        TextureViewDimension dimension = WebGpu.TextureGetTextureBindingViewDimension(texture);

        //Assert
        dimension.Should().Be(TextureViewDimension.Undefined);
        WebGpu.TextureRelease(texture);
    }
}
