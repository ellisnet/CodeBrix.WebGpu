using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>Where a shadow pass draws: a layer of the sun's map (a cascade; 0 for the single map), or a layer of the spotlights' map.</summary>
/// <param name="Sun">True for the sun's map.</param>
/// <param name="Layer">The layer.</param>
internal readonly record struct ShadowTarget(bool Sun, int Layer);

/// <summary>
/// The GPU half of the model renderer's shadows (the WebPlatform graphics crate's model_shadows.rs): the shadow maps (the
/// sun's - one layer per cascade - and one layer per shadow-casting spotlight), the depth-only pipelines the casters are
/// drawn with, the light matrices' uniform slots, and the comparison sampler and placeholders the PBR frame group binds.
/// What each pass draws is worked out by the draw plan; the matrices by <see cref="Lighting.Shadows" />. No shadow map is
/// made until a pair first has shadows.
/// </summary>
internal sealed class ModelShadows : IDisposable
{
    /// <summary>The format of every shadow map: core WebGPU, sampled with a comparison sampler.</summary>
    public const TextureFormat ShadowFormat = TextureFormat.Depth32Float;

    /// <summary>The samples per texel of every shadow map and depth pipeline: one, whatever the scene's target uses (a comparison sampler cannot read a multisampled texture).</summary>
    public const int ShadowSampleCount = 1;

    /// <summary>The layers of the spotlights' shadow map.</summary>
    public const int SpotLayers = 4;

    /// <summary>The bytes of one light-matrix slot (the largest WebGPU dynamic-offset alignment).</summary>
    public const int SlotSize = 256;

    /// <summary>The slope-scaled depth bias of the shadow passes (against shadow acne on sloped surfaces).</summary>
    public const float SlopeBias = 2f;

    private readonly GraphicsContext context;
    private readonly GpuBindGroupLayout layout;
    private readonly Dictionary<PbrFeatures, GpuRenderPipeline> pipelines = new Dictionary<PbrFeatures, GpuRenderPipeline>();
    private readonly Dictionary<PbrFeatures, GpuShader> shaders = new Dictionary<PbrFeatures, GpuShader>();
    private readonly List<ShadowSet> sets = new List<ShadowSet>();
    private GpuBuffer uniforms;
    private GpuBindGroup group;
    private int capacity;
    private int cursor;
    private int setCursor;
    private long nextId = 1;
    private long frameId = -1;

    public ModelShadows(GraphicsContext context)
    {
        this.context = context;
        layout = context.CreateBindGroupLayout("model shadow pass", BindingLayoutEntry.Uniform(0, ShaderStage.Vertex, true, 64));
        Sampler = context.CreateSampler(new SamplerDescription { Compare = CompareFunction.LessEqual, MipmapFilter = MipmapFilterMode.Nearest, MaxLod = 0, Label = "model shadow comparison" });
        PlaceholderSunTexture = context.CreateTextureArray(1, 1, 1, ShadowFormat, TextureUsage.TextureBinding, 1, "model sun shadow placeholder");
        PlaceholderSun = PlaceholderSunTexture.CreateArrayView("model sun shadow placeholder array");
        PlaceholderSpotsTexture = context.CreateTextureArray(1, 1, 1, ShadowFormat, TextureUsage.TextureBinding, 1, "model spot shadow placeholder");
        PlaceholderSpots = PlaceholderSpotsTexture.CreateArrayView("model spot shadow placeholder array");
    }

    /// <summary>The comparison sampler the PBR shader tests the maps with (LessEqual).</summary>
    public GpuSampler Sampler { get; }

    /// <summary>The 1 x 1 placeholder of the sun's map (pairs without shadows).</summary>
    public GpuTexture PlaceholderSun { get; }

    /// <summary>The 1 x 1 placeholder of the spotlights' map.</summary>
    public GpuTexture PlaceholderSpots { get; }

    /// <summary>The bind group of the light matrices (group 0 of the depth pipelines).</summary>
    public GpuBindGroup Group => group;

    /// <summary>The depth pipelines made so far (at most sixteen).</summary>
    public int PipelineCount => pipelines.Count;

    /// <summary>The shadow-map sets made so far.</summary>
    public int SetCount => sets.Count;

    private GpuTexture PlaceholderSunTexture { get; }

    private GpuTexture PlaceholderSpotsTexture { get; }

    /// <summary>Starts a frame's counting over when <paramref name="id" /> is a new frame.</summary>
    /// <param name="id">The frame id.</param>
    public void StartFrame(long id)
    {
        if (frameId == id) return;
        frameId = id;
        setCursor = 0;
        cursor = 0;
    }

    /// <summary>
    /// The set for the next pair with shadows, with a sun map of <paramref name="sunSize" /> texels and
    /// <paramref name="sunLayers" /> layers (one per cascade; 0: not needed by this pair, any kept one stays) and a spot map
    /// of <paramref name="spotSize" /> texels (0: not needed); returns its index. A map is made again when its size or the
    /// sun's layer count changes; the set's id then changes, and <paramref name="replacedId" /> is the old id (0 if none).
    /// </summary>
    public int TakeSet(int sunSize, int sunLayers, int spotSize, out long replacedId)
    {
        replacedId = 0;
        if (setCursor == sets.Count)
        {
            sets.Add(new ShadowSet { Id = nextId++ });
        }

        int index = setCursor++;
        ShadowSet set = sets[index];
        bool changed = false;
        if (sunLayers > 0 && (set.Sun == null || set.Sun.Size != sunSize || set.Sun.Layers.Length != sunLayers))
        {
            set.Sun?.Dispose();
            set.Sun = new ShadowTexture(context, sunSize, sunLayers, "model sun shadow map");
            changed = true;
        }

        if (spotSize > 0 && (set.Spots == null || set.Spots.Size != spotSize))
        {
            set.Spots?.Dispose();
            set.Spots = new ShadowTexture(context, spotSize, SpotLayers, "model spot shadow maps");
            changed = true;
        }

        if (changed)
        {
            replacedId = set.Id;
            set.Id = nextId++;
        }

        return index;
    }

    /// <summary>The identity of what a frame bind group samples: 0 for the placeholders, else the set's id (it changes when a map is made again).</summary>
    /// <param name="set">The set index, or -1.</param>
    /// <returns>The id.</returns>
    public long SetId(int set) => set < 0 ? 0 : sets[set].Id;

    /// <summary>The views a frame bind group binds for a set (-1: the placeholders).</summary>
    /// <param name="set">The set index, or -1.</param>
    /// <param name="sun">The sun's map (2D-array view).</param>
    /// <param name="spots">The spotlights' map (2D-array view).</param>
    public void SampledViews(int set, out GpuTexture sun, out GpuTexture spots)
    {
        ShadowSet chosen = set < 0 ? null : sets[set];
        sun = chosen?.Sun?.Sampled ?? PlaceholderSun;
        spots = chosen?.Spots?.Sampled ?? PlaceholderSpots;
    }

    /// <summary>The view a pass draws into (one layer), or null.</summary>
    /// <param name="set">The set index.</param>
    /// <param name="target">The target.</param>
    /// <returns>The layer view.</returns>
    public GpuTexture TargetView(int set, ShadowTarget target)
    {
        ShadowTexture texture = target.Sun ? sets[set].Sun : sets[set].Spots;
        return texture != null && target.Layer < texture.Layers.Length ? texture.Layers[target.Layer] : null;
    }

    /// <summary>The sun map's 2D-array view of a set, or null.</summary>
    /// <param name="set">The set index.</param>
    /// <returns>The view.</returns>
    public GpuTexture SunArrayView(int set) => sets[set].Sun?.Sampled;

    /// <summary>
    /// Writes the passes' light matrices into consecutive slots after what earlier pairs of the frame wrote (growing the
    /// buffer when needed) and returns each pass's dynamic offset in <paramref name="offsets" />.
    /// </summary>
    /// <param name="matrices">The matrices.</param>
    /// <param name="offsets">Receives the offsets.</param>
    public void WriteMatrices(ReadOnlySpan<Matrix4x4> matrices, Span<uint> offsets)
    {
        if (uniforms == null || cursor + matrices.Length > capacity)
        {
            capacity = uniforms == null ? Math.Max(8, matrices.Length) : Math.Max(capacity * 2, cursor + matrices.Length);
            group?.Dispose();
            uniforms?.Dispose();
            uniforms = context.CreateBuffer((ulong)(capacity * SlotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "model shadow matrices");
            group = context.CreateBindGroup(layout, "model shadow pass", BindingEntry.ForBuffer(0, uniforms, 0, 64));
            cursor = 0;
        }

        for (int index = 0; index < matrices.Length; index++)
        {
            ulong offset = (ulong)(cursor * SlotSize);
            uniforms.WriteValue(in matrices[index], offset);
            offsets[index] = (uint)offset;
            cursor++;
        }
    }

    /// <summary>
    /// The depth pipeline for a part's features (only skinning, morphing, alpha testing and a level-of-detail fade's dither
    /// matter), made on first use: no colour target, both faces, a slope-scaled depth bias, a fragment stage only for
    /// alpha-tested and fading parts, and ALWAYS ONE SAMPLE, whatever the target the scene is drawn into (the maps are read
    /// with a comparison sampler, which a multisampled texture does not allow). Groups 1 to 3 are the PBR pipelines'
    /// material, instance and draw layouts.
    /// </summary>
    /// <param name="features">The part's features.</param>
    /// <param name="vertexLayout">The model vertex layout.</param>
    /// <param name="material">The material layout.</param>
    /// <param name="instances">The instance layout.</param>
    /// <param name="draws">The draw layout.</param>
    /// <returns>The pipeline.</returns>
    public GpuRenderPipeline Pipeline(PbrFeatures features, VertexLayout vertexLayout, GpuBindGroupLayout material, GpuBindGroupLayout instances, GpuBindGroupLayout draws)
    {
        PbrFeatures key = ShadowDepthShader.FeaturesOf(features);
        if (pipelines.TryGetValue(key, out GpuRenderPipeline pipeline)) return pipeline;
        string label = "model shadow depth " + key;
        if (!shaders.TryGetValue(key, out GpuShader shader))
        {
            shader = context.CreateShader(ShadowDepthShader.Source(key), label);
            shaders[key] = shader;
        }

        RenderPipelineBuilder builder = context.CreateRenderPipeline(shader)
            .WithLabel(label)
            .WithVertexEntry("vs_shadow")
            .WithVertexBuffer(vertexLayout)
            .WithBindGroupLayouts(layout, material, instances, draws)
            .WithCulling(CullPreset.None, FrontFace.CCW)
            .WithDepth(ShadowFormat, DepthPreset.ReadWrite, 0, SlopeBias)
            .WithSampleCount(ShadowSampleCount);

        // A depth-only pipeline: alpha-tested and fading parts keep a fragment stage that only discards.
        if (ShadowDepthShader.NeedsFragment(key)) builder.WithFragmentEntry("fs_shadow");
        else builder.WithoutFragment();
        pipeline = builder.Build();
        pipelines[key] = pipeline;
        return pipeline;
    }

    public void Dispose()
    {
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        foreach (GpuShader shader in shaders.Values) shader.Dispose();
        shaders.Clear();
        foreach (ShadowSet set in sets)
        {
            set.Sun?.Dispose();
            set.Spots?.Dispose();
        }

        sets.Clear();
        group?.Dispose();
        uniforms?.Dispose();
        PlaceholderSpots.Dispose();
        PlaceholderSpotsTexture.Dispose();
        PlaceholderSun.Dispose();
        PlaceholderSunTexture.Dispose();
        Sampler.Dispose();
        layout.Dispose();
    }

    /// <summary>The maps one Begin/End pair draws into and its frame bind group samples. A frame uses one set per pair that has shadows, so that a later pair's passes never overwrite what an earlier pair's draws still read.</summary>
    private sealed class ShadowSet
    {
        public long Id;
        public ShadowTexture Sun;
        public ShadowTexture Spots;
    }

    /// <summary>One depth texture of a shadow set: its size, the texture, the 2D-array view the PBR shader samples, and one view per layer the passes draw into.</summary>
    private sealed class ShadowTexture : IDisposable
    {
        public ShadowTexture(GraphicsContext context, int size, int layers, string label)
        {
            Size = size;
            Texture = context.CreateTextureArray(size, size, layers, ShadowFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding, 1, label);
            Sampled = Texture.CreateArrayView(label + " array");
            Layers = new GpuTexture[layers];
            for (int layer = 0; layer < layers; layer++) Layers[layer] = Texture.CreateLayerView(layer, label + " layer " + layer);
        }

        public int Size { get; }

        public GpuTexture Texture { get; }

        public GpuTexture Sampled { get; }

        public GpuTexture[] Layers { get; }

        public void Dispose()
        {
            foreach (GpuTexture layer in Layers) layer.Dispose();
            Sampled.Dispose();
            Texture.Dispose();
        }
    }
}
