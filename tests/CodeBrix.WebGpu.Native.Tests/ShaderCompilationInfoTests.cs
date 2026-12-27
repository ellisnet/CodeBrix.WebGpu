using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <c>ShaderModuleGetCompilationInfo</c> (wgpu-native-tools/patches/0023): no message for a shader that compiled, at
/// least one for every shader that did not, and a failed SPIR-V or GLSL module that can be used without ending the
/// process. Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class ShaderCompilationInfoTests : IClassFixture<GpuFixture>
{
    private const string GoodGlsl = "#version 450\nlayout(local_size_x = 1) in;\nvoid main() {}\n";
    private const string BadGlsl = "#version 450\nlayout(local_size_x = 1) in;\nvoid main() { int a = missing; }\n";

    private readonly GpuSession gpu;

    public ShaderCompilationInfoTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0023");
        gpu.ClearUncapturedErrors();
    }

    private ShaderModule CreateGlsl(string code)
    {
        using WgpuUtf8String text = new WgpuUtf8String(code);
        ShaderSourceGLSL source = new ShaderSourceGLSL { Stage = ShaderStage.Compute, Code = text.View };
        source.Chain.SType = ShaderSourceGLSL.StructType;
        ShaderModuleDescriptor descriptor = new ShaderModuleDescriptor { NextInChain = &source.Chain };
        return WebGpu.DeviceCreateShaderModule(gpu.Device, &descriptor);
    }

    private ShaderModule CreateSpirV(uint[] words)
    {
        fixed (uint* code = words)
        {
            ShaderSourceSPIRV source = new ShaderSourceSPIRV { CodeSize = (uint)words.Length, Code = code };
            source.Chain.SType = ShaderSourceSPIRV.StructType;
            ShaderModuleDescriptor descriptor = new ShaderModuleDescriptor { NextInChain = &source.Chain };
            return WebGpu.DeviceCreateShaderModule(gpu.Device, &descriptor);
        }
    }

    // The messages of a module, which it releases; null when the callback did not run or reported no success.
    private static List<Message> Messages(ShaderModule module)
    {
        List<Message> result = new List<Message>();
        GCHandle handle = GCHandle.Alloc(result);
        CompilationInfoRequestStatus status = default;
        CompilationInfoCallbackInfo info = new CompilationInfoCallbackInfo
        {
            Mode = CallbackMode.AllowSpontaneous,
            Callback = &OnInfo,
            Userdata1 = (void*)GCHandle.ToIntPtr(handle),
            Userdata2 = &status,
        };
        WebGpu.ShaderModuleGetCompilationInfo(module, info);
        handle.Free();
        WebGpu.ShaderModuleRelease(module);
        return status == CompilationInfoRequestStatus.Success ? result : null;
    }

    [Fact]
    public void a_shader_that_compiled_has_no_messages()
    {
        //Arrange
        RequireGpu();

        //Assert
        Messages(gpu.CreateWgslModule(WgslSources.DoubleEveryElement)).Should().BeEmpty();
        Messages(CreateSpirV(WgslSources.EmptyComputeSpirV)).Should().BeEmpty();
        Messages(CreateGlsl(GoodGlsl)).Should().BeEmpty();
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void a_WGSL_syntax_error_has_its_place_in_the_source()
    {
        //Arrange
        RequireGpu();
        const string code = "// é\n  fn broken( {}\n";

        //Act
        List<Message> messages = Messages(gpu.CreateWgslModule(code));

        //Assert
        messages.Should().ContainSingle();
        messages[0].Type.Should().Be(CompilationMessageType.Error);
        messages[0].Text.Should().NotBeNullOrEmpty();
        messages[0].LineNum.Should().Be(2UL);
        messages[0].LinePos.Should().Be(14UL);
        messages[0].Offset.Should().Be(19UL, "offsets count UTF-8 bytes");
        messages[0].Length.Should().Be(1UL);
        gpu.UncapturedErrors.Should().ContainSingle();
    }

    [Fact]
    public void a_WGSL_validation_error_has_a_message()
    {
        //Arrange
        RequireGpu();

        //Act
        List<Message> messages = Messages(gpu.CreateWgslModule("@compute @workgroup_size(0) fn main() {}\n"));

        //Assert
        messages.Should().ContainSingle();
        messages[0].Type.Should().Be(CompilationMessageType.Error);
        messages[0].Text.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void a_failed_GLSL_module_has_messages_and_its_pipeline_is_a_validation_error()
    {
        //Arrange
        RequireGpu();
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        ShaderModule module = CreateGlsl(BadGlsl);
        ErrorType creation = gpu.PopErrorScope().Type;

        //Act
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        WebGpu.ComputePipelineRelease(gpu.CreateComputePipeline(module, PipelineLayout.Null));
        ErrorType pipeline = gpu.PopErrorScope().Type;
        List<Message> messages = Messages(module);

        //Assert
        creation.Should().Be(ErrorType.Validation);
        pipeline.Should().Be(ErrorType.Validation);
        messages.Should().NotBeEmpty();
        messages[0].Type.Should().Be(CompilationMessageType.Error);
        messages[0].Text.Should().Contain("missing");
        messages[0].LineNum.Should().Be(3UL);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void a_failed_SPIRV_module_has_a_message_and_its_pipeline_is_a_validation_error()
    {
        //Arrange
        RequireGpu();
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        ShaderModule module = CreateSpirV(new uint[] { 0x07230203, 0x00010000, 0, 5, 0, 0xFFFFFFFF });
        ErrorType creation = gpu.PopErrorScope().Type;

        //Act
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        WebGpu.ComputePipelineRelease(gpu.CreateComputePipeline(module, PipelineLayout.Null));
        ErrorType pipeline = gpu.PopErrorScope().Type;
        List<Message> messages = Messages(module);

        //Assert
        creation.Should().Be(ErrorType.Validation);
        pipeline.Should().Be(ErrorType.Validation);
        messages.Should().ContainSingle();
        messages[0].Text.Should().NotBeNullOrEmpty();
        messages[0].LineNum.Should().Be(0UL, "binary code has no lines");
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnInfo(CompilationInfoRequestStatus status, CompilationInfo* info, void* userdata1, void* userdata2)
    {
        *(CompilationInfoRequestStatus*)userdata2 = status;
        List<Message> result = (List<Message>)GCHandle.FromIntPtr((IntPtr)userdata1).Target;
        for (nuint index = 0; index < info->MessageCount; index++)
        {
            CompilationMessage message = info->Messages[index];
            result.Add(new Message(message.Type, WgpuString.ToManaged(message.Message), message.LineNum, message.LinePos, message.Offset, message.Length));
        }
    }

    private sealed record Message(CompilationMessageType Type, string Text, ulong LineNum, ulong LinePos, ulong Offset, ulong Length);
}
