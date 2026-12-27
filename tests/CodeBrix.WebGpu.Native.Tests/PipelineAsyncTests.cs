using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <c>DeviceCreateComputePipelineAsync</c> and <c>DeviceCreateRenderPipelineAsync</c>
/// (wgpu-native-tools/patches/0022): the callback gets the pipeline, or the failure and nobody else does. Every test
/// skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class PipelineAsyncTests : IClassFixture<GpuFixture>
{
    private const string Triangle =
        "@vertex fn vs(@builtin(vertex_index) i: u32) -> @builtin(position) vec4<f32> { return vec4<f32>(f32(i), 0.0, 0.0, 1.0); }\n"
        + "@fragment fn fs() -> @location(0) vec4<f32> { return vec4<f32>(1.0); }\n";

    // Valid WGSL that the GL backend's shader writer cannot express: a backend (internal) error. See ErrorScopeTests.
    private const string TextureWithTwoSamplers =
        "@group(0) @binding(0) var image: texture_2d<f32>;\n"
        + "@group(0) @binding(1) var first: sampler;\n"
        + "@group(0) @binding(2) var second: sampler;\n"
        + "@group(0) @binding(3) var<storage, read_write> result: array<vec4<f32>>;\n"
        + "@compute @workgroup_size(1)\n"
        + "fn main() {\n"
        + "    result[0] = textureSampleLevel(image, first, vec2<f32>(0.5), 0.0) + textureSampleLevel(image, second, vec2<f32>(0.5), 0.0);\n"
        + "}\n";

    private readonly GpuSession gpu;

    public PipelineAsyncTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0022");
        gpu.ClearUncapturedErrors();
    }

    private static (int Calls, CreatePipelineAsyncStatus Status, IntPtr Pipeline, string Message) CreateCompute(GpuSession session, string code, string entryPoint, string label)
    {
        ShaderModule module = session.CreateWgslModule(code);
        using WgpuUtf8String entry = new WgpuUtf8String(entryPoint);
        using WgpuUtf8String name = new WgpuUtf8String(label);
        ComputePipelineDescriptor descriptor = new ComputePipelineDescriptor { Label = name.View };
        descriptor.Compute.Module = module;
        descriptor.Compute.EntryPoint = entry.View;
        Outcome outcome = default;
        CreateComputePipelineAsyncCallbackInfo info = new CreateComputePipelineAsyncCallbackInfo
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnCompute,
            Userdata1 = &outcome,
        };
        Future future = WebGpu.DeviceCreateComputePipelineAsync(session.Device, &descriptor, info);
        WebGpu.InstanceProcessEvents(session.Instance);
        WebGpu.ShaderModuleRelease(module);
        Assert.Equal(0UL, future.Id);
        return outcome.Take();
    }

    private (int Calls, CreatePipelineAsyncStatus Status, IntPtr Pipeline, string Message) CreateRender(string fragmentEntryPoint, string label)
    {
        ShaderModule module = gpu.CreateWgslModule(Triangle);
        using WgpuUtf8String vertexEntry = new WgpuUtf8String("vs");
        using WgpuUtf8String fragmentEntry = new WgpuUtf8String(fragmentEntryPoint);
        using WgpuUtf8String name = new WgpuUtf8String(label);
        ColorTargetState target = new ColorTargetState { Format = TextureFormat.RGBA8Unorm, WriteMask = ColorWriteMask.All };
        FragmentState fragment = new FragmentState { Module = module, EntryPoint = fragmentEntry.View, TargetCount = 1, Targets = &target };
        RenderPipelineDescriptor descriptor = new RenderPipelineDescriptor { Label = name.View, Fragment = &fragment };
        descriptor.Vertex.Module = module;
        descriptor.Vertex.EntryPoint = vertexEntry.View;
        descriptor.Primitive.Topology = PrimitiveTopology.TriangleList;
        descriptor.Multisample.Count = 1;
        descriptor.Multisample.Mask = uint.MaxValue;
        Outcome outcome = default;
        CreateRenderPipelineAsyncCallbackInfo info = new CreateRenderPipelineAsyncCallbackInfo
        {
            Mode = CallbackMode.AllowSpontaneous,
            Callback = &OnRender,
            Userdata1 = &outcome,
        };
        WebGpu.DeviceCreateRenderPipelineAsync(gpu.Device, &descriptor, info);
        WebGpu.ShaderModuleRelease(module);
        return outcome.Take();
    }

    [Fact]
    public void DeviceCreateComputePipelineAsync_gives_a_pipeline_that_works()
    {
        //Arrange
        RequireGpu();

        //Act
        (int calls, CreatePipelineAsyncStatus status, IntPtr handle, string message) = CreateCompute(gpu, WgslSources.DoubleEveryElement, "main", "async compute");
        ComputePipeline pipeline = new ComputePipeline(handle);
        BindGroupLayout layout = pipeline.IsNull ? BindGroupLayout.Null : WebGpu.ComputePipelineGetBindGroupLayout(pipeline, 0);

        //Assert
        calls.Should().Be(1);
        status.Should().Be(CreatePipelineAsyncStatus.Success);
        message.Should().BeEmpty();
        layout.IsNull.Should().BeFalse();
        gpu.UncapturedErrors.Should().BeEmpty();
        WebGpu.BindGroupLayoutRelease(layout);
        WebGpu.ComputePipelineRelease(pipeline);
    }

    [Fact]
    public void DeviceCreateRenderPipelineAsync_gives_a_pipeline()
    {
        //Arrange
        RequireGpu();

        //Act
        (int calls, CreatePipelineAsyncStatus status, IntPtr handle, string message) = CreateRender("fs", "async render");

        //Assert
        calls.Should().Be(1);
        status.Should().Be(CreatePipelineAsyncStatus.Success, message);
        handle.Should().NotBe(IntPtr.Zero);
        gpu.UncapturedErrors.Should().BeEmpty();
        WebGpu.RenderPipelineRelease(new RenderPipeline(handle));
    }

    [Fact]
    public void a_validation_error_goes_to_the_callback_only()
    {
        //Arrange
        RequireGpu();
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);

        //Act
        (int computeCalls, CreatePipelineAsyncStatus computeStatus, IntPtr compute, string computeMessage) = CreateCompute(gpu, WgslSources.DoubleEveryElement, "missing", "async compute without entry");
        (int renderCalls, CreatePipelineAsyncStatus renderStatus, IntPtr render, string renderMessage) = CreateRender("missing", "async render without entry");
        ErrorType captured = gpu.PopErrorScope().Type;

        //Assert
        computeCalls.Should().Be(1);
        computeStatus.Should().Be(CreatePipelineAsyncStatus.ValidationError);
        compute.Should().Be(IntPtr.Zero);
        computeMessage.Should().Contain("async compute without entry").And.Contain("missing");
        renderCalls.Should().Be(1);
        renderStatus.Should().Be(CreatePipelineAsyncStatus.ValidationError);
        render.Should().Be(IntPtr.Zero);
        renderMessage.Should().Contain("async render without entry").And.Contain("missing");
        captured.Should().Be(ErrorType.NoError);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void a_backend_error_is_an_InternalError()
    {
        //Arrange
        EngineProbe.RequirePatch("0022");
        using GpuSession gl = GpuSession.CreateFor(InstanceBackend.GL);
        Assert.SkipWhen(gl.SkipReason != null, "No OpenGL adapter for the internal-error test: " + gl.SkipReason);

        //Act
        (int calls, CreatePipelineAsyncStatus status, IntPtr handle, string message) = CreateCompute(gl, TextureWithTwoSamplers, "main", "two samplers");

        //Assert
        calls.Should().Be(1);
        status.Should().Be(CreatePipelineAsyncStatus.InternalError);
        handle.Should().Be(IntPtr.Zero);
        message.Should().StartWith("Internal Error");
        gl.UncapturedErrors.Should().BeEmpty();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnCompute(CreatePipelineAsyncStatus status, ComputePipeline pipeline, StringView message, void* userdata1, void* userdata2)
        => ((Outcome*)userdata1)->Store(status, pipeline.Handle, message);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnRender(CreatePipelineAsyncStatus status, RenderPipeline pipeline, StringView message, void* userdata1, void* userdata2)
        => ((Outcome*)userdata1)->Store(status, pipeline.Handle, message);

    private struct Outcome
    {
        private int calls;
        private CreatePipelineAsyncStatus status;
        private IntPtr pipeline;
        private IntPtr message;

        public void Store(CreatePipelineAsyncStatus newStatus, IntPtr newPipeline, StringView newMessage)
        {
            calls++;
            status = newStatus;
            pipeline = newPipeline;
            message = GCHandle.ToIntPtr(GCHandle.Alloc(WgpuString.ToManaged(newMessage) ?? string.Empty));
        }

        public readonly (int Calls, CreatePipelineAsyncStatus Status, IntPtr Pipeline, string Message) Take()
        {
            Assert.True(calls > 0, "The callback did not run.");
            GCHandle handle = GCHandle.FromIntPtr(message);
            string text = (string)handle.Target;
            handle.Free();
            return (calls, status, pipeline, text);
        }
    }
}
