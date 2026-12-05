using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// The settings of a <see cref="BloomRenderer" />, with defaults that leave ordinary lit surfaces alone and make emissive
/// surfaces, glows, the sun and strong highlights bloom.
/// </summary>
public sealed class BloomSettings
{
    /// <summary>
    /// The brightness (the largest of red, green and blue, linear, as the scene target holds it) above which a pixel
    /// blooms. Default 1.5 - above a white surface lit by the default key light (about 1).
    /// </summary>
    public float Threshold { get; set; } = 1.5f;

    /// <summary>
    /// How softly bloom starts, 0 (a hard edge at the threshold) to 1 (eased in from 0 up to twice the threshold), as a
    /// fraction of the threshold. Default 0.25 (eased in from 1.125 to 1.875 with the default threshold).
    /// </summary>
    public float SoftKnee { get; set; } = 0.25f;

    /// <summary>How strongly the halo is added back; 1 adds the bright part's light once more, spread out. 0 switches bloom off (nothing is drawn). Default 0.8.</summary>
    public float Intensity { get; set; } = 0.8f;

    /// <summary>
    /// The RADIUS as the number of levels of the chain of progressively smaller copies (1 to
    /// <see cref="BloomRenderer.MaxLevels" />): each level doubles the reach of the halo. Default 6. A small target gets
    /// fewer levels (none smaller than 2 x 2).
    /// </summary>
    public int Radius { get; set; } = 6;
}

/// <summary>
/// BLOOM ON THE HDR PATH: what is brighter than <see cref="BloomSettings.Threshold" /> spreads a soft halo around itself.
/// Create one (<see cref="GraphicsContext.CreateBloomRenderer" />) and call <see cref="Apply" /> on the scene's
/// RGBA16Float colour texture AFTER the target's last scene pass and BEFORE tone mapping:
/// <code>
/// // scene passes into hdr.View ... then, outside any pass:
/// bloom.Apply(frame, hdr.Color);
/// toneMapper.Apply(frame, hdr.Color, final.View);
/// </code>
/// </summary>
/// <remarks>
/// <para>
/// It works in render passes of its own on the frame: a BRIGHT PASS (what lies above the threshold, eased in over the soft
/// knee) into a half-size copy, a chain of PROGRESSIVELY SMALLER copies (each half the size of the one before,
/// <see cref="BloomSettings.Radius" /> of them), each blurred on the way down (a 13-tap filter) and added back on the way
/// up (a 3 x 3 tent), and the result ADDED TO THE SCENE texture itself (its alpha is kept), so the tone mapper maps it as
/// before. The chain is ONE RGBA16Float texture with a mip level per step, made at the first Apply for a scene size and
/// kept; scenes that never call it pay nothing.
/// </para>
/// <para>
/// LIMITS: HDR path only - the scene texture must be a float format with RenderAttachment and TextureBinding usage (an
/// 8-bit target holds nothing above 1 to bloom, and Apply refuses it with a message); RGBA32Float only on a device with
/// both <see cref="FeatureName.Float32Filterable" /> and <see cref="FeatureName.Float32Blendable" />. At 4 samples give it
/// the RESOLVED <see cref="HeadlessRenderTarget.Color" /> (a multisampled texture is refused); its own passes are always
/// single-sampled. Bloom makes bright things LOOK bright; it lights no surface. With
/// <see cref="ToneMapper.PreserveAlpha" /> the halo shows only over what the scene drew. Not thread-safe.
/// </para>
/// </remarks>
public sealed unsafe class BloomRenderer : GraphicsResource
{
    /// <summary>The most levels the chain may have.</summary>
    public const int MaxLevels = 8;

    private const int UniformSize = 32;
    private const int KeptGroups = 4;
    private const TextureFormat ChainFormat = TextureFormat.RGBA16Float;

    private readonly GpuShader shader;
    private readonly GpuBindGroupLayout layout;
    private readonly int slotSize;
    private readonly Dictionary<(BloomStep Step, TargetFormats Formats), GpuRenderPipeline> pipelines = new Dictionary<(BloomStep, TargetFormats), GpuRenderPipeline>();
    private readonly List<(GpuTexture Scene, GpuBindGroup Group)> sceneGroups = new List<(GpuTexture, GpuBindGroup)>();
    private readonly List<(int Width, int Height)> chainSizes = new List<(int, int)>();
    private readonly List<TextureView> chainViews = new List<TextureView>();
    private readonly List<GpuBindGroup> chainGroups = new List<GpuBindGroup>();
    private GpuTexture chain;
    private (int Width, int Height) chainSceneSize;
    private GpuBuffer uniforms;
    private int capacity;
    private int slot;
    private long frameId = -1;

    /// <summary>Creates a bloom renderer with <see cref="BloomSettings" /> defaults. Pipelines are made on first use, the chain at the first Apply for a scene size.</summary>
    /// <param name="context">The context.</param>
    public BloomRenderer(GraphicsContext context)
        : base(context, "bloom")
    {
        shader = context.CreateShader(EffectShaders.Bloom, "bloom");
        layout = context.CreateBindGroupLayout(
            "bloom",
            BindingLayoutEntry.Uniform(0, ShaderStage.Fragment, true, UniformSize),
            BindingLayoutEntry.Texture(1, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(2, ShaderStage.Fragment));
        slotSize = Math.Max(256, (int)context.Limits.MinUniformBufferOffsetAlignment);
        capacity = 2 * MaxLevels;
        uniforms = context.CreateBuffer((ulong)(capacity * slotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "bloom");
    }

    /// <summary>The settings, read at every <see cref="Apply" />.</summary>
    public BloomSettings Settings { get; set; } = new BloomSettings();

    /// <summary>The levels of the chain the last Apply used (0 when it drew nothing).</summary>
    public int LastLevelCount { get; private set; }

    /// <summary>The pipelines made so far.</summary>
    internal int PipelineCount => pipelines.Count;

    /// <summary>
    /// Adds bloom to <paramref name="scene" /> - the HDR colour texture the scene was drawn into (for example
    /// <see cref="HeadlessRenderTarget.Color" />) - in render passes of its own on <paramref name="frame" />, outside any
    /// pass. Call it after the target's last scene pass and before tone mapping. An intensity of 0, or a scene smaller
    /// than 4 x 4, draws nothing.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="scene">The scene's colour texture.</param>
    /// <exception cref="ArgumentException">
    /// The scene texture is multisampled (give the RESOLVED texture), is not a float format, is RGBA32Float on a device
    /// without both float32-filterable and float32-blendable, or lacks RenderAttachment and TextureBinding usage.
    /// </exception>
    public void Apply(GraphicsFrame frame, GpuTexture scene)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(scene);
        ThrowIfDisposed();
        scene.ThrowIfDisposed();
        LastLevelCount = 0;
        CheckSceneSampleCount(scene.SampleCount);
        CheckScene(scene.Format, scene.Usage, Context.HasFeature(FeatureName.Float32Filterable), Context.HasFeature(FeatureName.Float32Blendable));
        BloomSettings settings = Settings ?? new BloomSettings();
        if (!(settings.Intensity > 0f)) return;
        List<(int Width, int Height)> sizes = ChainSizes(scene.Width, scene.Height, settings.Radius);
        if (sizes.Count == 0) return;
        EnsureChain(scene.Width, scene.Height, sizes);
        if (frame.Id != frameId)
        {
            frameId = frame.Id;
            slot = 0;
        }

        int levels = chainSizes.Count;
        int needed = 2 * levels;
        if (slot + needed > capacity)
        {
            // The old buffer stays alive for the work already recorded in this frame until the frame is submitted.
            capacity = Math.Max((int)BitOperations.RoundUpToPowerOf2((uint)(slot + needed)), capacity * 2);
            GpuBuffer old = uniforms;
            uniforms = Context.CreateBuffer((ulong)(capacity * slotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "bloom");
            old.Dispose();
            DropSceneGroups();
            foreach (GpuBindGroup group in chainGroups) group.Dispose();
            chainGroups.Clear();
            foreach (TextureView view in chainViews) chainGroups.Add(CreateGroup(view));
            slot = 0;
        }

        float threshold = MathF.Max(settings.Threshold, 0f);
        float knee = Math.Clamp(settings.SoftKnee, 0f, 1f);
        GpuBindGroup sceneGroup = SceneGroup(scene);
        (int Width, int Height) sceneSize = (scene.Width, scene.Height);

        // The bright pass: the scene into the first (half-size) level.
        uint offset = WriteSlot(new BloomUniforms(threshold, knee, 1f, Texel(sceneSize, chainSizes[0])));
        Run(frame, BloomStep.Bright, 0, sceneGroup, offset, false);

        // Down the chain.
        for (int level = 1; level < levels; level++)
        {
            offset = WriteSlot(new BloomUniforms(threshold, knee, 1f, Texel(chainSizes[level - 1], chainSizes[level])));
            Run(frame, BloomStep.Down, level, chainGroups[level - 1], offset, false);
        }

        // Back up, each level added into the one above.
        for (int level = levels - 2; level >= 0; level--)
        {
            offset = WriteSlot(new BloomUniforms(threshold, knee, 1f, Texel(chainSizes[level + 1], chainSizes[level])));
            Run(frame, BloomStep.Up, level, chainGroups[level + 1], offset, true);
        }

        // Into the scene: the sum of the levels, averaged and scaled by the intensity.
        float scale = CompositeScale(settings.Intensity, levels);
        offset = WriteSlot(new BloomUniforms(threshold, knee, scale, Texel(chainSizes[0], sceneSize)));
        RenderTargetView target = scene.AsRenderTarget();
        GpuRenderPipeline pipeline = Pipeline(BloomStep.Up, target.Formats);
        Span<uint> offsets = stackalloc uint[1] { offset };
        using (RenderPass pass = frame.BeginRenderPass(target, null, null))
        {
            pass.SetPipeline(pipeline);
            pass.SetBindGroup(0, chainGroups[0], offsets);
            pass.Draw(3);
        }

        LastLevelCount = levels;
    }

    /// <summary>
    /// The bright pass on the CPU, the shader's arithmetic: what of a LINEAR colour blooms under
    /// <paramref name="threshold" /> and <paramref name="softKnee" />. For tuning the settings against known colours.
    /// </summary>
    /// <param name="color">The linear colour.</param>
    /// <param name="threshold">The threshold.</param>
    /// <param name="softKnee">The soft knee.</param>
    /// <returns>What blooms.</returns>
    public static Vector3 BrightPass(Vector3 color, float threshold, float softKnee)
    {
        threshold = MathF.Max(threshold, 0f);
        float knee = threshold * Math.Clamp(softKnee, 0f, 1f);
        float brightness = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        float soft = Math.Clamp(brightness - threshold + knee, 0f, 2f * knee);
        soft = soft * soft / ((4f * knee) + 1e-5f);
        float contribution = MathF.Max(soft, brightness - threshold) / MathF.Max(brightness, 1e-5f);
        return color * contribution;
    }

    /// <summary>
    /// The sizes of the chain's levels for a scene of <paramref name="width" /> x <paramref name="height" /> pixels and a
    /// <see cref="BloomSettings.Radius" />: the first is half the scene, each next one half the one before, none smaller
    /// than 2 pixels on a side; at most <paramref name="radius" /> (clamped to 1 to <see cref="MaxLevels" />) levels.
    /// Empty for a scene smaller than 4 x 4.
    /// </summary>
    /// <param name="width">The scene's width.</param>
    /// <param name="height">The scene's height.</param>
    /// <param name="radius">The radius in levels.</param>
    /// <returns>The sizes.</returns>
    public static List<(int Width, int Height)> ChainSizes(int width, int height, int radius)
    {
        radius = Math.Clamp(radius, 1, MaxLevels);
        int w = Math.Max(width, 0) / 2;
        int h = Math.Max(height, 0) / 2;
        List<(int, int)> sizes = new List<(int, int)>();
        while (sizes.Count < radius && w >= 2 && h >= 2)
        {
            sizes.Add((w, h));
            w /= 2;
            h /= 2;
        }

        return sizes;
    }

    /// <summary>What the composite multiplies the summed levels by: the intensity over the number of levels.</summary>
    /// <param name="intensity">The intensity.</param>
    /// <param name="levels">The levels.</param>
    /// <returns>The scale.</returns>
    internal static float CompositeScale(float intensity, int levels) => MathF.Max(intensity, 0f) / Math.Max(levels, 1);

    /// <summary>Bloom works on the RESOLVED picture: a multisampled scene texture is refused.</summary>
    /// <param name="sampleCount">The scene texture's sample count.</param>
    /// <exception cref="ArgumentException">More than one sample.</exception>
    internal static void CheckSceneSampleCount(int sampleCount)
    {
        if (sampleCount > 1)
        {
            throw new ArgumentException("Bloom works on the resolved scene, and this scene texture is multisampled; give it the HeadlessRenderTarget's Color (what its 4-sample passes resolve into), not MultisampledColor, after the target's last scene pass.", "scene");
        }
    }

    /// <summary>
    /// The checks of the scene texture Apply is given. Bloom samples the scene with a linear filter and adds the halo into
    /// it by blending, which RGBA32Float allows only with float32-filterable and float32-blendable. (An RG11B10Ufloat
    /// texture that can be drawn into exists only on a device with rg11b10ufloat-renderable, and is filterable and
    /// blendable there, so its usage check is enough.)
    /// </summary>
    /// <param name="format">The scene's format.</param>
    /// <param name="usage">The scene's usage.</param>
    /// <param name="float32Filterable">The device has float32-filterable.</param>
    /// <param name="float32Blendable">The device has float32-blendable.</param>
    /// <exception cref="ArgumentException">The texture cannot be bloomed (the message says why and what to use).</exception>
    internal static void CheckScene(TextureFormat format, TextureUsage usage, bool float32Filterable, bool float32Blendable)
    {
        bool isFloat = format == TextureFormat.RGBA16Float || format == TextureFormat.RGBA32Float || format == TextureFormat.RG11B10Ufloat;
        if (!isFloat)
        {
            throw new ArgumentException("Bloom works on the HDR path: the scene texture is " + format + ", which holds nothing brighter than 1. Draw the scene into an RGBA16Float target (context.CreateHeadlessTarget(width, height, TextureFormat.RGBA16Float)), bloom it, then tone map it into the final target.", "scene");
        }

        if (format == TextureFormat.RGBA32Float && !(float32Filterable && float32Blendable))
        {
            throw new ArgumentException("Bloom samples the scene with a linear filter and adds the halo into it by blending, which an RGBA32Float texture allows only on a device with the float32-filterable and float32-blendable features (FeatureName.Float32Filterable, FeatureName.Float32Blendable), and this device does not have both. Draw the scene into an RGBA16Float target, or ask for both features where the adapter offers them.", "scene");
        }

        if ((usage & (TextureUsage.RenderAttachment | TextureUsage.TextureBinding)) != (TextureUsage.RenderAttachment | TextureUsage.TextureBinding))
        {
            throw new ArgumentException("The scene texture given to bloom must be drawable and sampled (TextureUsage.RenderAttachment and TextureUsage.TextureBinding): use the Color of a HeadlessRenderTarget or a texture from CreateRenderTexture.", "scene");
        }
    }

    private protected override void ReleaseNative()
    {
        DropChain();
        DropSceneGroups();
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        uniforms?.Dispose();
        layout.Dispose();
        shader.Dispose();
    }

    private static Vector4 Texel((int Width, int Height) source, (int Width, int Height) destination) =>
        new Vector4(1f / source.Width, 1f / source.Height, 1f / destination.Width, 1f / destination.Height);

    private uint WriteSlot(in BloomUniforms data)
    {
        uint offset = (uint)(slot * slotSize);
        uniforms.WriteValue(in data, offset);
        slot++;
        return offset;
    }

    private void Run(GraphicsFrame frame, BloomStep step, int level, GpuBindGroup group, uint offset, bool load)
    {
        (int width, int height) = chainSizes[level];
        RenderTargetView target = new RenderTargetView(chainViews[level], ChainFormat, width, height);
        GpuRenderPipeline pipeline = Pipeline(step, target.Formats);
        Span<uint> offsets = stackalloc uint[1] { offset };
        using RenderPass pass = frame.BeginRenderPass(target, load ? null : Color4.Transparent, null);
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group, offsets);
        pass.Draw(3);
    }

    private void EnsureChain(int width, int height, List<(int Width, int Height)> sizes)
    {
        if (chain != null && chainSceneSize == (width, height) && chainSizes.Count == sizes.Count)
        {
            bool same = true;
            for (int index = 0; index < sizes.Count && same; index++) same = chainSizes[index] == sizes[index];
            if (same) return;
        }

        DropChain();
        chain = Context.CreateTexture2D(sizes[0].Width, sizes[0].Height, ChainFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding, sizes.Count, "bloom chain");
        chainSceneSize = (width, height);
        chainSizes.AddRange(sizes);
        for (int level = 0; level < sizes.Count; level++)
        {
            TextureViewDescriptor descriptor = new TextureViewDescriptor
            {
                Format = ChainFormat,
                Dimension = TextureViewDimension.Dimension2D,
                BaseMipLevel = (uint)level,
                MipLevelCount = 1,
                BaseArrayLayer = 0,
                ArrayLayerCount = 1,
                Aspect = TextureAspect.All,
            };
            Context.BeginGuard();
            TextureView view = Native.WebGpu.TextureCreateView(chain.Handle, &descriptor);
            string error = Context.EndGuard();
            if (error != null || view.IsNull)
            {
                if (!view.IsNull) Native.WebGpu.TextureViewRelease(view);
                DropChain();
                throw new GraphicsException("A bloom level view could not be created: " + (error ?? "wgpuTextureCreateView returned null."));
            }

            chainViews.Add(view);
            chainGroups.Add(CreateGroup(view));
        }
    }

    private void DropChain()
    {
        foreach (GpuBindGroup group in chainGroups) group.Dispose();
        chainGroups.Clear();
        foreach (TextureView view in chainViews) Native.WebGpu.TextureViewRelease(view);
        chainViews.Clear();
        chainSizes.Clear();
        chain?.Dispose();
        chain = null;
    }

    private void DropSceneGroups()
    {
        foreach ((GpuTexture _, GpuBindGroup group) in sceneGroups) group.Dispose();
        sceneGroups.Clear();
    }

    private GpuBindGroup CreateGroup(TextureView view) => Context.CreateBindGroup(
        layout,
        "bloom",
        BindingEntry.ForBuffer(0, uniforms, 0, UniformSize),
        BindingEntry.ForTextureView(1, view),
        BindingEntry.ForSampler(2, Context.LinearClampSampler));

    private GpuBindGroup SceneGroup(GpuTexture scene)
    {
        for (int index = sceneGroups.Count - 1; index >= 0; index--)
        {
            if (sceneGroups[index].Scene.IsDisposed)
            {
                sceneGroups[index].Group.Dispose();
                sceneGroups.RemoveAt(index);
            }
            else if (ReferenceEquals(sceneGroups[index].Scene, scene))
            {
                return sceneGroups[index].Group;
            }
        }

        GpuBindGroup group = CreateGroup(scene.View);
        if (sceneGroups.Count >= KeptGroups)
        {
            sceneGroups[0].Group.Dispose();
            sceneGroups.RemoveAt(0);
        }

        sceneGroups.Add((scene, group));
        return group;
    }

    /// <summary>The pipeline of a step for a target's formats; kept.</summary>
    private GpuRenderPipeline Pipeline(BloomStep step, TargetFormats formats)
    {
        if (pipelines.TryGetValue((step, formats), out GpuRenderPipeline pipeline)) return pipeline;
        string entry = step switch
        {
            BloomStep.Bright => "fs_bright",
            BloomStep.Down => "fs_down",
            _ => "fs_up",
        };
        RenderPipelineBuilder builder = Context.CreateRenderPipeline(shader)
            .WithLabel("bloom " + step + " " + formats.Color)
            .WithFragmentEntry(entry)
            .WithSampleCount(formats.SampleCount)
            .WithBindGroupLayouts(layout);
        if (step == BloomStep.Up) builder.WithColorTarget(formats.Color, AddKeepingAlpha);
        else builder.WithColorTarget(formats.Color);
        pipeline = builder.Build();
        pipelines[(step, formats)] = pipeline;
        return pipeline;
    }

    /// <summary>One plus one on colour; the destination's alpha kept.</summary>
    internal static BlendState AddKeepingAlpha => new BlendState
    {
        Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One },
        Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.Zero, DstFactor = BlendFactor.One },
    };

    /// <summary>The step a pipeline draws.</summary>
    private enum BloomStep
    {
        Bright,
        Down,
        Up,
    }

    /// <summary>The bloom uniforms (32 bytes): threshold, knee, scale; one texel of the source and 1 / the destination's size.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct BloomUniforms
    {
        public readonly Vector4 Params;
        public readonly Vector4 Texel;

        public BloomUniforms(float threshold, float knee, float scale, Vector4 texel)
        {
            Params = new Vector4(threshold, knee, scale, 0f);
            Texel = texel;
        }
    }
}
