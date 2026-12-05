using System;
using CodeBrix.WebGpu.Native;
using SilverAssertions;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Helpers for the shader tests that prove the WebPlatform graphics crate's WGSL (written for its newer wgpu) is
/// accepted by the engine this package ships: compile a source, then build the pipelines its entry points make.
/// </summary>
internal static class ShaderProof
{
    /// <summary>The vertex layout of <c>ModelVertex</c> (locations 0-5), as the model renderer declares it.</summary>
    public static VertexLayout ModelVertexLayout => VertexLayout.Describe()
        .Add(VertexFormat.Float32x3, 0)
        .Add(VertexFormat.Float32x3, 1)
        .Add(VertexFormat.Float32x4, 2)
        .Add(VertexFormat.Float32x2, 3)
        .Add(VertexFormat.Float32x2, 4)
        .Add(VertexFormat.Unorm16x4, 5)
        .Build(64);

    /// <summary>Compiles a source and asserts the engine accepted it (the diagnostics are the failure message).</summary>
    /// <param name="context">The context.</param>
    /// <param name="wgsl">The source.</param>
    /// <param name="label">What it is.</param>
    /// <returns>The shader; dispose it.</returns>
    public static GpuShader Compile(GraphicsContext context, string wgsl, string label)
    {
        bool compiled = context.TryCreateShader(wgsl, label, out GpuShader shader, out string diagnostics);
        compiled.Should().BeTrue(label + " must compile on the shipped engine: " + diagnostics);
        return shader;
    }

    /// <summary>Builds a compute pipeline for an entry point with the layout WebGPU derives from the shader.</summary>
    /// <param name="context">The context.</param>
    /// <param name="shader">The shader.</param>
    /// <param name="entry">The entry point.</param>
    public static void ComputeEntry(GraphicsContext context, GpuShader shader, string entry)
    {
        Action build = () =>
        {
            using GpuComputePipeline pipeline = context.CreateComputePipeline(shader).WithEntry(entry).WithLabel(shader.Label + " " + entry).Build();
        };
        build.Should().NotThrow(shader.Label + " must have the compute entry point " + entry);
    }

    /// <summary>Builds a render pipeline (a full-screen-triangle style vertex stage and one fragment entry into one colour target).</summary>
    /// <param name="context">The context.</param>
    /// <param name="shader">The shader.</param>
    /// <param name="vertexEntry">The vertex entry point.</param>
    /// <param name="fragmentEntry">The fragment entry point.</param>
    /// <param name="color">The colour target's format.</param>
    /// <param name="configure">More pipeline state (vertex buffers, depth), or null.</param>
    public static void RenderEntries(GraphicsContext context, GpuShader shader, string vertexEntry, string fragmentEntry, TextureFormat color, Action<RenderPipelineBuilder> configure = null)
    {
        Action build = () =>
        {
            RenderPipelineBuilder builder = context.CreateRenderPipeline(shader).WithVertexEntry(vertexEntry).WithFragmentEntry(fragmentEntry).WithColorTarget(color).WithLabel(shader.Label + " " + vertexEntry + "/" + fragmentEntry);
            configure?.Invoke(builder);
            using GpuRenderPipeline pipeline = builder.Build();
        };
        build.Should().NotThrow(shader.Label + " must have the entry points " + vertexEntry + " and " + fragmentEntry);
    }
}
