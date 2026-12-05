using System;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// Where a render pass draws: a colour texture view with its format and size, and optionally a depth view. Any view
/// works - a <see cref="HeadlessRenderTarget" />'s, a <see cref="WindowSurface" /> frame's, a <see cref="GpuTexture" />'s,
/// or one another library shares through <see cref="IWebGpuTextureTarget" /> (<see cref="From" />, for example a
/// <c>WebGpuSkiaTarget</c>). The view holds raw handles and takes no references: use it only while their owner is alive.
/// </summary>
/// <remarks>
/// <para>
/// MULTISAMPLED TARGETS: a target with a <see cref="SampleCount" /> of 4 has a multisampled colour view (and a
/// multisampled depth view, if it has depth) and an ordinary single-sampled <see cref="ResolveView" />; every render
/// pass begun on it ends by resolving the colour into the resolve view. A 4-sample
/// <see cref="HeadlessRenderTarget" />, a 4-sample <see cref="WindowSurface" /> and
/// <see cref="GraphicsContext.BeginMultisampledFrame" /> hand out such views; <see cref="WithResolve" /> makes one from
/// views of your own (multisampled textures from <see cref="GraphicsContext.CreateMultisampledTexture" />).
/// </para>
/// <para>
/// A view made with the constructor is taken as single-sampled (<see cref="SampleCount" /> 1) and its formats are taken
/// on trust: <see cref="RenderPass.SetPipeline" /> checks a pipeline against the target only for views whose formats
/// and sample count the library knows - those of headless targets, window surfaces, shared texture targets and
/// <see cref="WithResolve" />.
/// </para>
/// </remarks>
public readonly struct RenderTargetView
{
    /// <summary>The declared sample count; 0 for a view made with the public constructor (taken as 1, not checked).</summary>
    private readonly int declaredSampleCount;

    /// <summary>Creates a target.</summary>
    /// <param name="colorView">The colour view.</param>
    /// <param name="colorFormat">Its format.</param>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="height">Its height in pixels.</param>
    /// <param name="depthView">A depth view of the same size, or null.</param>
    /// <param name="depthFormat">The depth view's format, or <see cref="TextureFormat.Undefined" />.</param>
    public RenderTargetView(TextureView colorView, TextureFormat colorFormat, int width, int height, TextureView depthView = default, TextureFormat depthFormat = TextureFormat.Undefined)
        : this(colorView, colorFormat, width, height, depthView, depthFormat, 0, TextureView.Null)
    {
    }

    /// <summary>Creates a target whose sample count (and resolve view) the library knows.</summary>
    /// <param name="colorView">The colour view (multisampled for a sample count of 4).</param>
    /// <param name="colorFormat">Its format.</param>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="height">Its height in pixels.</param>
    /// <param name="depthView">A depth view of the same size and sample count, or null.</param>
    /// <param name="depthFormat">The depth view's format.</param>
    /// <param name="sampleCount">1 or 4; 0 = not declared (taken as 1).</param>
    /// <param name="resolveView">The single-sampled view a multisampled target resolves into, or null.</param>
    internal RenderTargetView(TextureView colorView, TextureFormat colorFormat, int width, int height, TextureView depthView, TextureFormat depthFormat, int sampleCount, TextureView resolveView)
    {
        ColorView = colorView;
        ColorFormat = colorFormat;
        Width = width;
        Height = height;
        DepthView = depthView;
        DepthFormat = depthView.IsNull ? TextureFormat.Undefined : depthFormat;
        declaredSampleCount = sampleCount;
        ResolveView = resolveView;
    }

    /// <summary>
    /// The view of a shared texture target (for example a <c>WebGpuSkiaTarget</c>), optionally with a depth texture.
    /// Render into it only inside the target's WebGPU pass - <see cref="GraphicsContext.BeginFrame(IWebGpuTextureTarget, GpuTexture)" />
    /// opens that pass and hands out this same view as <see cref="GraphicsFrame.Target" />.
    /// </summary>
    /// <param name="target">The target.</param>
    /// <param name="depth">A depth texture of the target's size and sample count, or null for none.</param>
    /// <returns>The view.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target" /> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The target has no texture (it is unavailable or disposed), or <paramref name="depth" /> is not a depth texture
    /// of the target's size and sample count.
    /// </exception>
    public static RenderTargetView From(IWebGpuTextureTarget target, GpuTexture depth = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.TextureView.IsNull) throw new ArgumentException("The texture target has no texture view (it is unavailable or disposed).", nameof(target));
        if (depth != null && depth.SampleCount != target.SampleCount) throw new ArgumentException("The depth texture has " + depth.SampleCount + " samples per pixel; the target has " + target.SampleCount + ".", nameof(depth));
        return new RenderTargetView(target.TextureView, target.Format, target.Width, target.Height, TextureView.Null, TextureFormat.Undefined, Math.Max(1, target.SampleCount), TextureView.Null).WithDepth(depth);
    }

    /// <summary>
    /// A MULTISAMPLED view over a shared texture target (for example a <c>WebGpuSkiaTarget</c>): the passes draw into
    /// <paramref name="multisampledColor" /> (and <paramref name="multisampledDepth" />) and every pass resolves into the
    /// target's own single-sampled texture view. The shared texture itself stays single-sampled and owned by the other
    /// library; the multisampled textures are yours (<see cref="GraphicsContext.CreateMultisampledTexture" />, made once
    /// per target size). Render into it only inside the target's WebGPU pass -
    /// <see cref="GraphicsContext.BeginMultisampledFrame" /> opens that pass and hands out this same view as
    /// <see cref="GraphicsFrame.Target" />. The resolve REPLACES the shared texture's pixels: draw the WebGPU picture
    /// first (its first pass clearing) and anything the other library adds afterwards.
    /// </summary>
    /// <param name="target">The target (single-sampled).</param>
    /// <param name="multisampledColor">A 4-sample colour texture of the target's size and format.</param>
    /// <param name="multisampledDepth">A 4-sample depth texture of the target's size, or null for none.</param>
    /// <returns>The view (<see cref="SampleCount" /> 4, <see cref="ResolveView" /> the target's view).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target" /> or <paramref name="multisampledColor" /> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The target has no texture view or is itself multisampled, or a texture does not match the target's size, the
    /// colour format or the 4-sample count.
    /// </exception>
    public static RenderTargetView FromMultisampled(IWebGpuTextureTarget target, GpuTexture multisampledColor, GpuTexture multisampledDepth = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(multisampledColor);
        if (target.TextureView.IsNull) throw new ArgumentException("The texture target has no texture view (it is unavailable or disposed).", nameof(target));
        if (target.SampleCount > 1) throw new ArgumentException("The texture target is itself multisampled (" + target.SampleCount + " samples); a multisampled view resolves into a single-sampled target.", nameof(target));
        int samples = multisampledColor.SampleCount;
        if (samples != 4) throw new ArgumentException("The colour texture has " + samples + " sample(s) per pixel; a multisampled view needs 4 (GraphicsContext.CreateMultisampledTexture).", nameof(multisampledColor));
        if (multisampledColor.Format != target.Format) throw new ArgumentException("The colour texture is " + multisampledColor.Format + "; the target is " + target.Format + " (a resolve needs the same format).", nameof(multisampledColor));
        if (multisampledColor.Width != target.Width || multisampledColor.Height != target.Height) throw new ArgumentException("The colour texture is " + multisampledColor.Width + " x " + multisampledColor.Height + "; the target is " + target.Width + " x " + target.Height + ".", nameof(multisampledColor));
        RenderTargetView view = new RenderTargetView(multisampledColor.View, multisampledColor.Format, target.Width, target.Height, TextureView.Null, TextureFormat.Undefined, 4, target.TextureView);
        return view.WithDepth(multisampledDepth);
    }

    /// <summary>
    /// A DEPTH-ONLY target over a depth texture - or one layer of a depth array texture
    /// (<see cref="GpuTexture.CreateLayerView" />) - for passes that write depth and no colour: a shadow map, a depth
    /// pre-pass. <see cref="GraphicsFrame.BeginRenderPass(RenderTargetView, Color4?, float?)" /> opens a pass with no colour
    /// attachment on it (the clear colour is ignored); its pipelines have no colour target
    /// (<see cref="RenderPipelineBuilder.WithoutFragment" />, or a fragment stage that only discards) and the texture's
    /// depth format (<see cref="RenderPass.SetPipeline" /> checks both). The texture's sample count is the target's.
    /// </summary>
    /// <param name="depth">A depth texture (or a layer view of one) made with <see cref="TextureUsage.RenderAttachment" />.</param>
    /// <returns>The target (<see cref="HasColor" /> false).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="depth" /> is null.</exception>
    /// <exception cref="ArgumentException">The texture is not a depth format, or was made without RenderAttachment.</exception>
    public static RenderTargetView FromDepth(GpuTexture depth)
    {
        ArgumentNullException.ThrowIfNull(depth);
        depth.ThrowIfDisposed();
        if (!TextureFormats.IsDepth(depth.Format)) throw new ArgumentException("The texture is " + depth.Format + ", not a depth format; a depth-only target needs a depth texture.", nameof(depth));
        if ((depth.Usage & TextureUsage.RenderAttachment) == 0) throw new ArgumentException("The depth texture was made without TextureUsage.RenderAttachment, so no pass can draw into it.", nameof(depth));
        return new RenderTargetView(TextureView.Null, TextureFormat.Undefined, depth.Width, depth.Height, depth.View, depth.Format, Math.Max(1, depth.SampleCount), TextureView.Null);
    }

    /// <summary>True when the target has a colour view (false for a <see cref="FromDepth" /> target).</summary>
    public bool HasColor => !ColorView.IsNull;

    /// <summary>The colour view.</summary>
    public TextureView ColorView { get; }

    /// <summary>The colour format.</summary>
    public TextureFormat ColorFormat { get; }

    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>The depth view, or null.</summary>
    public TextureView DepthView { get; }

    /// <summary>The depth format, or <see cref="TextureFormat.Undefined" /> when there is no depth view.</summary>
    public TextureFormat DepthFormat { get; }

    /// <summary>True when the target has a depth view.</summary>
    public bool HasDepth => !DepthView.IsNull;

    /// <summary>
    /// The samples per pixel the passes draw with: 1, or 4 for a multisampled target (whose <see cref="ColorView" /> and
    /// <see cref="DepthView" /> are multisampled and whose passes resolve into <see cref="ResolveView" />). A view made
    /// with the constructor reports 1.
    /// </summary>
    public int SampleCount => Math.Max(1, declaredSampleCount);

    /// <summary>True for a multisampled target (<see cref="SampleCount" /> above 1).</summary>
    public bool IsMultisampled => declaredSampleCount > 1;

    /// <summary>The single-sampled view every pass on a multisampled target resolves into; null for a 1-sample target.</summary>
    public TextureView ResolveView { get; }

    /// <summary>
    /// What a pipeline must agree with to draw into this target: colour format, depth format and sample count. The
    /// library's renderers key their pipelines by it.
    /// </summary>
    public TargetFormats Formats => new TargetFormats(ColorFormat, DepthFormat, SampleCount);

    /// <summary>True when the library knows this target's sample count and formats (see the remarks).</summary>
    internal bool IsDeclared => declaredSampleCount > 0;

    /// <summary>Width / height.</summary>
    public float AspectRatio => Height == 0 ? 1f : (float)Width / Height;

    /// <summary>The same target with a depth texture (sample count and resolve view kept).</summary>
    /// <param name="depth">The depth texture (same size; on a multisampled target the same sample count), or null for none.</param>
    /// <returns>The target.</returns>
    /// <exception cref="ArgumentException">The depth texture is not a depth format, has another size, or (on a multisampled target) another sample count.</exception>
    public RenderTargetView WithDepth(GpuTexture depth)
    {
        if (depth == null) return new RenderTargetView(ColorView, ColorFormat, Width, Height, TextureView.Null, TextureFormat.Undefined, declaredSampleCount, ResolveView);
        if (!TextureFormats.IsDepth(depth.Format)) throw new ArgumentException("The texture is " + depth.Format + ", not a depth format.", nameof(depth));
        if (depth.Width != Width || depth.Height != Height) throw new ArgumentException("The depth texture is " + depth.Width + " x " + depth.Height + "; the target is " + Width + " x " + Height + ".", nameof(depth));
        if (IsMultisampled && depth.SampleCount != SampleCount) throw new ArgumentException("The depth texture has " + depth.SampleCount + " sample(s) per pixel; the target has " + SampleCount + ".", nameof(depth));
        return new RenderTargetView(ColorView, ColorFormat, Width, Height, depth.View, depth.Format, declaredSampleCount, ResolveView);
    }

    /// <summary>The same target without its depth view (colour, sample count and resolve view kept) - what <see cref="ToneMapper.Apply(GraphicsFrame, GpuTexture, RenderTargetView)" /> draws into.</summary>
    /// <returns>The target.</returns>
    public RenderTargetView WithoutDepth() => new RenderTargetView(ColorView, ColorFormat, Width, Height, TextureView.Null, TextureFormat.Undefined, declaredSampleCount, ResolveView);

    /// <summary>
    /// The same target drawn with <paramref name="sampleCount" /> samples per pixel: its colour view (and depth view, if
    /// any) must be views of textures made with that sample count
    /// (<see cref="GraphicsContext.CreateMultisampledTexture" />), and every pass begun on it resolves the colour into
    /// <paramref name="resolveView" /> (a single-sampled view of the same size and format).
    /// </summary>
    /// <param name="sampleCount">The multisampled count: 4.</param>
    /// <param name="resolveView">The single-sampled view to resolve into.</param>
    /// <returns>The multisampled target.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The count is not 1 or 4.</exception>
    /// <exception cref="ArgumentException">The count is 1 (a 1-sample target has nothing to resolve), or <paramref name="resolveView" /> is null.</exception>
    public RenderTargetView WithResolve(int sampleCount, TextureView resolveView)
    {
        Multisampling.CheckSampleCount(sampleCount, "a render target", nameof(sampleCount));
        if (sampleCount == 1) throw new ArgumentException("A 1-sample target has nothing to resolve; WithResolve takes the multisampled count (4). Use the target as it is for 1 sample.", nameof(sampleCount));
        if (resolveView.IsNull) throw new ArgumentException("The resolve view is null.", nameof(resolveView));
        return new RenderTargetView(ColorView, ColorFormat, Width, Height, DepthView, DepthFormat, sampleCount, resolveView);
    }

    /// <summary>Describes the target.</summary>
    /// <returns>For example <c>640x480 BGRA8Unorm + Depth32Float</c>, with <c> x4 (resolved)</c> for a multisampled target.</returns>
    public override string ToString() => Width + "x" + Height + " " + (HasColor ? ColorFormat.ToString() : "depth only") + (HasDepth ? " + " + DepthFormat : string.Empty) + (IsMultisampled ? " x" + SampleCount + " (resolved)" : string.Empty);
}
