using System.Collections.Generic;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Water;

/// <summary>
/// The water's per-frame SCENE CAPTURE (the WebPlatform graphics crate's scene_capture.rs): what a
/// <see cref="HeadlessRenderTarget" /> holds after the pass with the opaque parts and the sky - its colour as resolved (a
/// texture copy) and its depth (one full-screen pass writing the raw depth into an R32Float texture, from a 1-sample
/// <c>texture_depth_2d</c> or sample 0 of a 4-sample <c>texture_depth_multisampled_2d</c>). The water pass then reads only
/// these copies, so no texture is bound and attached at once. The copies are made per target size and format and kept.
/// </summary>
/// <remarks>
/// The depth-reading bind groups are kept per depth TEXTURE OBJECT (and dropped once it is disposed), never per native
/// view handle: a released view's handle is freed memory that the next view made may reuse (Rust's capture keeps a
/// clone of the view, which holds it alive; a raw handle holds nothing). Keyed by handle, a target made after another
/// was disposed could be handed the old target's group and the capture would copy the OLD depth - under a pond, the
/// last frame's water surface, so the water found no depth below it and vanished.
/// </remarks>
internal sealed class SceneCapture
{
    private const int KeptGroups = 4;

    private readonly GraphicsContext context;
    private readonly GpuShader shader;
    private readonly GpuBindGroupLayout singleLayout;
    private readonly GpuBindGroupLayout multiLayout;
    private readonly Dictionary<DepthRead, GpuRenderPipeline> pipelines = new Dictionary<DepthRead, GpuRenderPipeline>();
    private readonly List<(GpuTexture Depth, GpuBindGroup Group)> depthGroups = new List<(GpuTexture, GpuBindGroup)>();
    private HeadlessRenderTarget capturedTarget;

    /// <summary>The capture, with its shader and layouts (no copies until the first capture).</summary>
    /// <param name="context">The context.</param>
    public SceneCapture(GraphicsContext context)
    {
        this.context = context;
        shader = context.CreateShader(WaterShaders.Capture, "water capture");
        singleLayout = context.CreateBindGroupLayout("water capture 1 sample", BindingLayoutEntry.Texture(0, ShaderStage.Fragment, TextureSampleType.Depth));
        multiLayout = context.CreateBindGroupLayout("water capture 4 samples", BindingLayoutEntry.Texture(1, ShaderStage.Fragment, TextureSampleType.Depth, TextureViewDimension.Dimension2D, true));
    }

    /// <summary>The colour copy, once a capture has made it.</summary>
    public GpuTexture Color { get; private set; }

    /// <summary>The depth copy (R32Float), once a capture has made it.</summary>
    public GpuTexture Depth { get; private set; }

    /// <summary>Changes whenever the copies are made again (the water's bind group follows it).</summary>
    public long Generation { get; private set; }

    /// <summary>The frame of the last capture, or null.</summary>
    public long? CapturedFrame { get; private set; }

    /// <summary>The pipelines made so far (at most two: 1 and 4 samples).</summary>
    public int PipelineCount => pipelines.Count;

    /// <summary>The depth-reading bind groups kept (tests check that a disposed target's group is dropped).</summary>
    public int KeptDepthGroups => depthGroups.Count;

    /// <summary>
    /// True when <paramref name="target" /> is the target last captured: that target is still alive and its CURRENT colour
    /// view is the pass's (a disposed target's freed view handle may be reused by a later target's view).
    /// </summary>
    /// <param name="target">The pass's target.</param>
    /// <returns>True when it is.</returns>
    public bool IsTarget(RenderTargetView target) =>
        CapturedFrame.HasValue && capturedTarget != null && !capturedTarget.IsDisposed && target.ColorView == capturedTarget.View.ColorView;

    /// <summary>Copies what <paramref name="target" /> holds so far: the resolved colour and the depth.</summary>
    /// <param name="frame">The frame (outside any pass).</param>
    /// <param name="target">The target.</param>
    public void Capture(GraphicsFrame frame, HeadlessRenderTarget target)
    {
        GpuTexture depth = target.Depth;
        DepthRead read = WaterMath.CapturePlan(target.SampleCount, depth?.Format ?? TextureFormat.Undefined);
        int width = target.Width;
        int height = target.Height;
        TextureFormat format = target.Format;
        if (Color == null || Color.Width != width || Color.Height != height || Color.Format != format)
        {
            Color?.Dispose();
            Depth?.Dispose();
            Color = null;
            Depth = null;
            Color = context.CreateTexture2D(width, height, format, TextureUsage.TextureBinding | TextureUsage.CopyDst, 1, "water scene colour");
            Depth = context.CreateTexture2D(width, height, WaterMath.DepthCopyFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc, 1, "water scene depth");
            Generation++;
        }

        GpuRenderPipeline pipeline = Pipeline(read);
        GpuBindGroup group = DepthGroup(read, depth);
        frame.CopyTextureToTexture(target.Color, Color);
        using (RenderPass pass = frame.BeginRenderPass(Depth.AsRenderTarget(), new Color4(1f, 0f, 0f, 1f), null))
        {
            pass.SetPipeline(pipeline);
            pass.SetBindGroup(0, group);
            pass.Draw(3);
        }

        CapturedFrame = frame.Id;
        capturedTarget = target;
    }

    /// <summary>Releases the capture's GPU objects.</summary>
    public void Release()
    {
        foreach ((GpuTexture _, GpuBindGroup group) in depthGroups) group.Dispose();
        depthGroups.Clear();
        capturedTarget = null;
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        Color?.Dispose();
        Depth?.Dispose();
        multiLayout.Dispose();
        singleLayout.Dispose();
        shader.Dispose();
    }

    private GpuRenderPipeline Pipeline(DepthRead read)
    {
        if (pipelines.TryGetValue(read, out GpuRenderPipeline pipeline)) return pipeline;
        string entry = read == DepthRead.Single ? "fs_single" : "fs_multi";
        pipeline = context.CreateRenderPipeline(shader)
            .WithLabel("water capture " + entry)
            .WithFragmentEntry(entry)
            .WithColorTarget(WaterMath.DepthCopyFormat)
            .WithBindGroupLayouts(read == DepthRead.Single ? singleLayout : multiLayout)
            .Build();
        pipelines[read] = pipeline;
        return pipeline;
    }

    /// <summary>
    /// The bind group that reads <paramref name="depth" />: kept per texture object; the groups of disposed textures are
    /// dropped first (they also hold those textures alive on the GPU side).
    /// </summary>
    /// <param name="read">How the depth is read (1 sample or sample 0 of 4).</param>
    /// <param name="depth">The target's depth texture.</param>
    /// <returns>The group.</returns>
    internal GpuBindGroup DepthGroup(DepthRead read, GpuTexture depth)
    {
        for (int index = depthGroups.Count - 1; index >= 0; index--)
        {
            (GpuTexture kept, GpuBindGroup group) = depthGroups[index];
            if (kept.IsDisposed)
            {
                group.Dispose();
                depthGroups.RemoveAt(index);
            }
            else if (ReferenceEquals(kept, depth))
            {
                return group;
            }
        }

        GpuBindGroup made = read == DepthRead.Single
            ? context.CreateBindGroup(singleLayout, "water capture", BindingEntry.ForTexture(0, depth))
            : context.CreateBindGroup(multiLayout, "water capture", BindingEntry.ForTexture(1, depth));
        if (depthGroups.Count >= KeptGroups)
        {
            depthGroups[0].Group.Dispose();
            depthGroups.RemoveAt(0);
        }

        depthGroups.Add((depth, made));
        return made;
    }
}
