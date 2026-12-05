using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>
/// The metallic-roughness shading path of <see cref="ModelRenderer" /> (see <see cref="PbrBodyShader" /> for the shader
/// and <see cref="PbrData" /> for its records). Each model drawn in a Begin/End pair fills its <see cref="ModelBucket" />
/// (the instances' poses and looks, copied at the first finishing call); <see cref="Prepare" /> works out the draws with
/// a <see cref="ModelDrawPlan" /> and packs, for every instance, one instance record, the instance's node matrices and
/// joint palettes and its morph weights into three storage buffers (grow-only, written once per pair);
/// <see cref="RecordOpaque" /> then records the opaque and alpha-tested parts (ONE instanced draw per draw item and run
/// of instances drawn alike) and <see cref="RecordBlended" /> the blended parts, one instance at a time, back to front.
/// Pipelines are cached per (shader and pipeline-only features, target formats); per model it caches one material bind
/// group per material (and the groups of texture overrides), a draw-uniform slot per draw item, the morph-delta buffer
/// and the model bind group.
/// </summary>
internal sealed class PbrModelRenderPath : IModelRenderPath
{
    private const int MatrixSize = 64;

    private readonly GraphicsContext context;
    private readonly Dictionary<PbrFeatures, GpuShader> shaders = new Dictionary<PbrFeatures, GpuShader>();
    private readonly Dictionary<(PbrFeatures Features, TargetFormats Formats), GpuRenderPipeline> pipelines = new Dictionary<(PbrFeatures, TargetFormats), GpuRenderPipeline>();
    private readonly Dictionary<Model, PbrModelState> models = new Dictionary<Model, PbrModelState>();
    private readonly GpuBindGroupLayout frameLayout;
    private readonly GpuBindGroupLayout materialLayout;
    private readonly GpuBindGroupLayout instanceLayout;
    private readonly GpuBindGroupLayout modelLayout;
    private readonly GpuSampler defaultSampler;
    private readonly GpuBuffer emptyStorage;
    private readonly GpuTexture placeholderCubeTexture;
    private readonly GpuTexture placeholderCube;
    private readonly GpuTexture placeholderLut;
    private readonly ModelShadows shadows;
    private readonly VertexLayout vertexLayout;
    private readonly int frameSlotSize;
    private readonly int drawSlotSize;

    private readonly Dictionary<(object Key, long Shadows), GpuBindGroup> frameGroups = new Dictionary<(object, long), GpuBindGroup>();
    private readonly List<(object Key, long Shadows)> staleGroups = new List<(object, long)>();
    private GpuTexture overrideIrradiance;
    private GpuTexture overridePrefiltered;
    private GpuTexture overrideLut;
    private GpuSampler overrideSampler;
    private float overrideIntensity;

    private GpuBuffer frameUniforms;
    private GpuBindGroup frameGroup;
    private object frameKey;
    private GpuTexture frameIrradiance;
    private GpuTexture framePrefiltered;
    private GpuTexture frameLut;
    private GpuSampler frameSampler;
    private int frameCapacity;
    private int frameSlot;

    private GpuBuffer instanceBuffer;
    private GpuBuffer matrixBuffer;
    private GpuBuffer weightBuffer;
    private GpuBindGroup instanceGroup;
    private int instanceCursor;
    private int matrixCursor;
    private int weightCursor;

    private readonly ModelDrawPlan plan = new ModelDrawPlan();
    private readonly List<ModelBucket> buckets = new List<ModelBucket>();
    private readonly List<PlanModel> planModels = new List<PlanModel>();
    private readonly List<PbrModelState> bucketStates = new List<PbrModelState>();
    private bool prepared;
    private bool planEmpty;
    private uint frameOffset;
    private uint baseInstance;

    private long frameId = -1;
    private RenderPass pass;
    private PbrFrameUniforms frameData;
    private Vector3 cameraPosition;
    private Vector3 cameraForward;
    private ModelRenderStats frameStats;
    private readonly CullVolume viewVolume = CullVolume.FromViewProjection(Matrix4x4.Identity);
    private readonly int[] chosenLights = new int[SceneLighting.MaxLocalLights];
    private readonly float[] lightImportance = new float[SceneLighting.MaxLocalLights];
    private PbrFeatures frameFeatures;

    // The pair's shadow passes (the sun's cascades first, then the spotlights'), reused in place.
    private const int MaxShadowPasses = SunShadowSettings.MaxCascades + SceneLighting.MaxShadowedSpotlights;
    private readonly SunCascades sunCascades = new SunCascades();
    private readonly ShadowView[] spotViews = { new ShadowView(), new ShadowView(), new ShadowView(), new ShadowView() };
    private readonly int[] spotPositions = new int[SceneLighting.MaxShadowedSpotlights];
    private readonly int[] spotLayers = new int[SceneLighting.MaxLocalLights];
    private readonly float[] spotNormalOffsets = new float[SceneLighting.MaxLocalLights];
    private readonly ShadowView[] passViews = new ShadowView[MaxShadowPasses];
    private readonly ShadowTarget[] passTargets = new ShadowTarget[MaxShadowPasses];
    private readonly CullVolume[] shadowVolumes = new CullVolume[MaxShadowPasses];
    private readonly Matrix4x4[] passMatrices = new Matrix4x4[MaxShadowPasses];
    private readonly uint[] passOffsets = new uint[MaxShadowPasses];
    private static readonly SpotShadowSettings DefaultSpotShadows = new SpotShadowSettings();
    private int shadowPassCount;
    private int shadowSet = -1;
    private bool sunCasts;

    public PbrModelRenderPath(GraphicsContext context)
    {
        this.context = context;
        Limits limits = context.Limits;
        uint alignment = Math.Max(limits.MinUniformBufferOffsetAlignment, 16u);
        frameSlotSize = Align(PbrData.FrameUniformSize, (int)alignment);
        drawSlotSize = Align(PbrData.DrawUniformSize, (int)alignment);

        frameLayout = context.CreateBindGroupLayout(
            "model frame",
            BindingLayoutEntry.Uniform(0, ShaderStage.Vertex | ShaderStage.Fragment, true, PbrData.FrameUniformSize),
            BindingLayoutEntry.Texture(1, ShaderStage.Fragment, TextureSampleType.Float, TextureViewDimension.Cube),
            BindingLayoutEntry.Texture(2, ShaderStage.Fragment, TextureSampleType.Float, TextureViewDimension.Cube),
            BindingLayoutEntry.Texture(3, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(4, ShaderStage.Fragment),
            BindingLayoutEntry.Texture(5, ShaderStage.Fragment, TextureSampleType.Depth, TextureViewDimension.Dimension2DArray),
            BindingLayoutEntry.Texture(6, ShaderStage.Fragment, TextureSampleType.Depth, TextureViewDimension.Dimension2DArray),
            BindingLayoutEntry.Sampler(7, ShaderStage.Fragment, SamplerBindingType.Comparison));
        vertexLayout = VertexLayout.Describe()
            .Add(VertexFormat.Float32x3, 0)
            .Add(VertexFormat.Float32x3, 1)
            .Add(VertexFormat.Float32x4, 2)
            .Add(VertexFormat.Float32x2, 3)
            .Add(VertexFormat.Float32x2, 4)
            .Add(VertexFormat.Unorm16x4, 5)
            .Build(ModelVertex.Size);
        materialLayout = context.CreateBindGroupLayout(
            "model material",
            BindingLayoutEntry.Uniform(0, ShaderStage.Fragment, false, PbrData.MaterialUniformSize),
            BindingLayoutEntry.Texture(1, ShaderStage.Fragment),
            BindingLayoutEntry.Texture(2, ShaderStage.Fragment),
            BindingLayoutEntry.Texture(3, ShaderStage.Fragment),
            BindingLayoutEntry.Texture(4, ShaderStage.Fragment),
            BindingLayoutEntry.Texture(5, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(6, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(7, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(8, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(9, ShaderStage.Fragment),
            BindingLayoutEntry.Sampler(10, ShaderStage.Fragment));
        instanceLayout = context.CreateBindGroupLayout(
            "model instances",
            BindingLayoutEntry.Storage(0, ShaderStage.Vertex, true),
            BindingLayoutEntry.Storage(1, ShaderStage.Vertex, true),
            BindingLayoutEntry.Storage(2, ShaderStage.Vertex, true));
        modelLayout = context.CreateBindGroupLayout(
            "model draws",
            BindingLayoutEntry.Uniform(0, ShaderStage.Vertex, true, PbrData.DrawUniformSize),
            BindingLayoutEntry.Storage(1, ShaderStage.Vertex, true),
            BindingLayoutEntry.Storage(2, ShaderStage.Vertex, true));

        defaultSampler = context.CreateSampler(SamplerDescription.LinearRepeat);
        emptyStorage = context.CreateBuffer(64, BufferUsage.Storage, "model empty storage");
        placeholderCubeTexture = context.CreateTextureArray(1, 1, 6, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding, 1, "model environment placeholder");
        placeholderCube = placeholderCubeTexture.CreateCubeView("model environment placeholder cube");
        placeholderLut = context.CreateTexture2D(1, 1, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding, 1, "model BRDF LUT placeholder");
        shadows = new ModelShadows(context);

        CreateFrameUniforms(4);
        instanceBuffer = context.CreateBuffer((ulong)(PbrData.InstanceSize * 256), BufferUsage.Storage | BufferUsage.CopyDst, "model instances");
        matrixBuffer = context.CreateBuffer((ulong)(MatrixSize * 1024), BufferUsage.Storage | BufferUsage.CopyDst, "model matrices");
        weightBuffer = context.CreateBuffer(sizeof(float) * 256, BufferUsage.Storage | BufferUsage.CopyDst, "model morph weights");
        CreateInstanceGroup();
    }

    public int LastDrawCallCount { get; private set; }

    public int LastInstanceCount { get; private set; }

    public ModelRenderStats FrameStats => frameStats;

    public int LastCulledInstanceCount { get; private set; }

    public int LastLocalLightCount { get; private set; }

    public int LastShadowDrawCallCount { get; private set; }

    public int LastShadowedSpotlightCount { get; private set; }

    /// <summary>The sun's shadow map of the pair being finished (from its first finishing call until the next Begin), or null.</summary>
    public SunShadowMap SunShadowMap { get; private set; }

    /// <summary>The depth pipelines of the shadow passes made so far.</summary>
    internal int ShadowPipelineCount => shadows.PipelineCount;

    /// <summary>The shadow-map sets made so far (0 until a pair first has shadows).</summary>
    internal int ShadowSetCount => shadows.SetCount;

    /// <summary>The shadow passes of the current (or last) pair.</summary>
    internal int ShadowPassCount => shadowPassCount;

    public CullVolume ViewVolume => viewVolume;

    /// <summary>The camera position of the current pair (level-of-detail distances are measured from it).</summary>
    internal Vector3 CameraPosition => cameraPosition;

    /// <summary>The current pair's shadow passes' volumes (level-of-detail objects are culled against them too).</summary>
    internal ReadOnlySpan<CullVolume> ShadowVolumes => shadowVolumes.AsSpan(0, shadowPassCount);

    /// <summary>Counts a level-of-detail object's selection in the frame statistics.</summary>
    /// <param name="state">What the object shows.</param>
    internal void CountLod(LodState state)
    {
        if (state.Kind == LodStateKind.Culled) frameStats.CulledLods++;
        else if (state.Kind == LodStateKind.Fading) frameStats.FadingLods++;
    }

    /// <summary>The cached pipelines (one per shader and pipeline-only features and target formats in use).</summary>
    internal int PipelineCount => pipelines.Count;

    /// <summary>The cached shader variants.</summary>
    internal int ShaderCount => shaders.Count;

    /// <summary>The models with cached GPU state.</summary>
    internal int ModelStateCount => models.Count;

    /// <summary>Test switch: draw skinned primitives with their node transform instead of skinning them.</summary>
    internal bool SkinningDisabled { get; set; }

    /// <summary>True when a test override environment is set (<see cref="SetEnvironment" />).</summary>
    internal bool HasEnvironmentOverride => overrideIrradiance != null;

    /// <summary>The frame bind groups cached per environment (tests: one per environment in use, plus one without).</summary>
    internal int FrameGroupCount => frameGroups.Count;

    /// <summary>The plan of the last prepared pair (tests read its draws).</summary>
    internal ModelDrawPlan LastPlan => plan;

    /// <summary>
    /// Test hook: image-based lighting from raw textures that takes precedence over <see cref="SceneLighting.Environment" />
    /// whenever <see cref="SceneLighting.Ambient" /> is <see cref="AmbientLighting.Environment" />: a diffuse irradiance cube,
    /// a prefiltered specular cube (roughness 0..1 maps onto its mips) and a BRDF LUT (RG = scale and bias of F0, indexed
    /// by (N.V, roughness)). The textures are not owned. Null textures remove the override.
    /// </summary>
    /// <param name="irradiance">The irradiance cube view.</param>
    /// <param name="prefiltered">The prefiltered cube view.</param>
    /// <param name="lut">The BRDF LUT.</param>
    /// <param name="sampler">A filtering sampler (linear, clamp; mipmap linear), or null for the context's linear clamp sampler.</param>
    /// <param name="intensity">Scales both environment terms.</param>
    internal void SetEnvironment(GpuTexture irradiance, GpuTexture prefiltered, GpuTexture lut, GpuSampler sampler, float intensity)
    {
        bool set = irradiance != null && prefiltered != null && lut != null;
        overrideIrradiance = set ? irradiance : null;
        overridePrefiltered = set ? prefiltered : null;
        overrideLut = set ? lut : null;
        overrideSampler = sampler;
        overrideIntensity = intensity;
        DropFrameGroups(OverrideKey, 0, false);
    }

    private object OverrideKey => frameGroups;

    public void Begin(RenderPass renderPass, Camera camera, SceneLighting lighting)
    {
        if (renderPass.IsEnded) throw new InvalidOperationException("The render pass has ended.");
        lighting ??= new SceneLighting();
        pass = renderPass;
        if (renderPass.Frame.Id != frameId)
        {
            frameId = renderPass.Frame.Id;
            frameSlot = 0;
            instanceCursor = 0;
            matrixCursor = 0;
            weightCursor = 0;
            frameStats = default;
        }

        shadows.StartFrame(frameId);
        cameraPosition = camera.Position;
        cameraForward = camera.Forward;
        float aspectRatio = renderPass.Target.AspectRatio;
        frameData = PbrData.CreateFrame(camera, lighting, aspectRatio);
        viewVolume.SetViewProjection(frameData.ViewProjection);

        // Local lights: the most important of those whose reach gets into the view (none: the variants without the loop).
        int lights = lighting.LocalLights.Count == 0 ? 0 : LocalLightShading.Select(lighting.LocalLights, camera.Position, viewVolume, chosenLights, lightImportance);

        // Shadows: the sun's cascades (its shadow on and the key light lit) and the casting spotlights among the chosen
        // lights. None: nothing below runs, and the frame and its bind group are the ones without shadows.
        SunShadowSettings sun = lighting.SunShadows;
        sunCasts = sun != null && sun.Enabled && PbrData.KeyLightShades(lighting) && Shadows.ComputeSunCascades(sun, lighting.LightDirection, camera, aspectRatio, sunCascades);
        int spots = lights == 0 ? 0 : SelectSpotShadows(lighting, camera, lights);
        if (lights > 0)
        {
            ReadOnlySpan<int> layers = spots > 0 ? spotLayers.AsSpan(0, lights) : ReadOnlySpan<int>.Empty;
            ReadOnlySpan<float> offsets = spots > 0 ? spotNormalOffsets.AsSpan(0, lights) : ReadOnlySpan<float>.Empty;
            PbrData.SetLocalLights(ref frameData, lighting.LocalLights, chosenLights.AsSpan(0, lights), layers, offsets);
        }

        PlanShadowPasses(lighting, spots);
        SelectEnvironment(lighting);
        frameFeatures = lights > 0 ? PbrFeatures.LocalLights : PbrFeatures.None;
        if (shadowPassCount > 0) frameFeatures |= PbrFeatures.Shadows;
        LastLocalLightCount = lights;
        LastShadowedSpotlightCount = spots;
        LastShadowDrawCallCount = 0;
        SunShadowMap = null;
        LastCulledInstanceCount = 0;
        frameStats.CountLights(lights, spots);
        buckets.Clear();
        planModels.Clear();
        bucketStates.Clear();
        prepared = false;
        planEmpty = true;
    }

    public void DrawModel(Model model, List<QueuedInstance> instances, bool frustumCulling)
    {
        PbrModelState state = null;
        ModelBucket bucket = null;
        Vector3 cullMin = default;
        Vector3 cullMax = default;
        if (frustumCulling)
        {
            cullMin = model.CullingBoundsMin;
            cullMax = model.CullingBoundsMax;
        }

        int weights = model.MorphWeightCount;
        int palette = model.PaletteSize;
        ReadOnlySpan<float> baked = model.BakedMorphWeights;
        for (int index = 0; index < instances.Count; index++)
        {
            QueuedInstance queued = instances[index];
            ModelInstance instance = queued.Instance;
            Matrix4x4 world = queued.World;

            // Culled: counted, and - unless it casts into one of the pair's shadow maps (each pass culls against its own
            // light's volume) - nothing of it is copied, posed or uploaded.
            bool inView;
            byte shadowMask = 0;
            if (shadowPassCount == 0)
            {
                inView = !ModelDrawPlan.IsCulled(viewVolume, frustumCulling, instance.NeverCull, cullMin, cullMax, world);
            }
            else
            {
                bool casts = instance.CastsShadows && instance.Alpha >= 1f;
                (inView, shadowMask) = ModelDrawPlan.CullPasses(viewVolume, shadowVolumes.AsSpan(0, shadowPassCount), frustumCulling, instance.NeverCull, casts, cullMin, cullMax, world);
            }

            if (!inView)
            {
                LastCulledInstanceCount++;
                frameStats.CulledInstances++;
                if (shadowMask == 0) continue;
            }

            if (state == null)
            {
                state = StateFor(model);
                bucket = state.Bucket;
                bucket.Clear();
            }

            InstanceLook look = new InstanceLook(new Vector4(instance.Tint, Math.Min(instance.Alpha, 1f)), instance.EmissiveStrength, instance.ReceivesShadows, queued.Dither);
            int at = bucket.Add(world, look, inView, shadowMask);
            instance.NodeMatrices.CopyTo(bucket.NodeMatrixSpan(at));
            if (palette > 0) instance.JointPalettes.CopyTo(bucket.PaletteSpan(at));
            if (weights > 0)
            {
                ReadOnlySpan<float> source = instance.MorphWeights;
                Span<float> destination = bucket.WeightSpan(at);
                for (int weight = 0; weight < weights; weight++) destination[weight] = source[weight] - baked[weight];
            }

            if (instance.WriteHiddenMask(bucket.HiddenSpan(at))) bucket.HasHidden[at] = true;
        }

        if (state == null) return;
        buckets.Add(bucket);
        planModels.Add(state.PlanModel);
        bucketStates.Add(state);
    }

    public void Prepare(bool twoPassDoubleSided, bool currentPoseSort)
    {
        if (prepared) return;
        prepared = true;
        LastDrawCallCount = 0;
        LastInstanceCount = 0;
        plan.Make(buckets, planModels, buckets.Count, cameraPosition, cameraForward, twoPassDoubleSided, currentPoseSort, shadowPassCount);
        planEmpty = plan.IsEmpty;
        if (planEmpty) return;
        if (pass.IsEnded) throw new InvalidOperationException("The render pass ended before the renderer.");

        if (frameSlot >= frameCapacity)
        {
            CreateFrameUniforms(frameCapacity * 2);
            frameGroup = FrameGroup(frameKey, frameIrradiance, framePrefiltered, frameLut, frameSampler);
        }

        frameUniforms.WriteValue(in frameData, (ulong)(frameSlot * frameSlotSize));
        frameOffset = (uint)(frameSlot * frameSlotSize);
        UploadInstances();
        baseInstance = (uint)instanceCursor;
        frameSlot++;
        instanceCursor += plan.InstanceCount;
        matrixCursor += plan.MatrixCount;
        weightCursor += plan.WeightCount;
        if (shadowPassCount == 0) return;
        DrawShadowPasses();

        // The sun's map, now drawn, for receivers of the application's: the single map, or the last cascade's layer (it
        // covers the whole view out to the reach).
        if (PbrData.SunShadowNumbers(frameData, out SunShadowNumbers numbers))
        {
            GpuTexture view = shadows.TargetView(shadowSet, new ShadowTarget(true, numbers.Layer));
            if (view != null) SunShadowMap = new SunShadowMap(view, shadows.SunArrayView(shadowSet), shadows.Sampler, numbers);
        }
    }

    public void RecordOpaque(RenderPass renderPass) => RecordHalf(renderPass, false);

    public void RecordBlended(RenderPass renderPass) => RecordHalf(renderPass, true);

    public void Finish()
    {
        pass = null;
        buckets.Clear();
        planModels.Clear();
        bucketStates.Clear();
    }

    public void Forget(Model model)
    {
        if (!models.Remove(model, out PbrModelState state)) return;
        state.Dispose();
    }

    /// <summary>Writes a texture slot's transform rows into a material's uniforms in place.</summary>
    /// <param name="model">The model.</param>
    /// <param name="material">The material index, -1 for the default material.</param>
    /// <param name="kind">The slot.</param>
    /// <param name="transform">The transform.</param>
    public void SetTextureTransform(Model model, int material, ModelTextureKind kind, Matrix3x2 transform)
    {
        PbrMaterial target = StateFor(model).Material(material);
        Span<Vector4> rows = stackalloc Vector4[2];
        PbrData.UvRows(transform, out rows[0], out rows[1]);
        target.Uniforms.Write<Vector4>(rows, (ulong)PbrData.UvRowsOffset(kind));
    }

    /// <summary>Makes a material slot sample another texture (null: its own again), keeping a group per combination.</summary>
    /// <param name="model">The model.</param>
    /// <param name="material">The material index, -1 for the default material.</param>
    /// <param name="kind">The slot.</param>
    /// <param name="texture">The texture, or null.</param>
    public void SetTextureOverride(Model model, int material, ModelTextureKind kind, GpuTexture texture)
    {
        PbrModelState state = StateFor(model);
        PbrMaterial target = state.Material(material);
        target.Overrides.Set((int)kind, texture);
        if (target.Overrides.IsEmpty)
        {
            target.Group = target.OwnGroup;
            return;
        }

        if (target.Overrides.TryFind(out GpuBindGroup group))
        {
            target.Group = group;
            return;
        }

        group = CreateMaterialGroup(target.Source, target.Uniforms, target.Overrides.Slots, target.Label + " textures");
        if (target.Overrides.Keep(group, out GpuBindGroup dropped)) dropped.Dispose();
        target.Group = group;
    }

    public void Dispose()
    {
        foreach (PbrModelState state in models.Values) state.Dispose();
        models.Clear();
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        foreach (GpuShader shader in shaders.Values) shader.Dispose();
        shaders.Clear();
        foreach (GpuBindGroup group in frameGroups.Values) group.Dispose();
        frameGroups.Clear();
        frameUniforms?.Dispose();
        instanceGroup?.Dispose();
        instanceBuffer?.Dispose();
        matrixBuffer?.Dispose();
        weightBuffer?.Dispose();
        shadows.Dispose();
        placeholderLut.Dispose();
        placeholderCube.Dispose();
        placeholderCubeTexture.Dispose();
        emptyStorage.Dispose();
        defaultSampler.Dispose();
        modelLayout.Dispose();
        instanceLayout.Dispose();
        materialLayout.Dispose();
        frameLayout.Dispose();
    }

    /// <summary>True for 8- and 10-bit UNORM colour formats: the shader encodes to sRGB itself (sRGB formats encode in hardware; float formats stay linear).</summary>
    /// <param name="format">The target format.</param>
    /// <returns>True when the shader encodes.</returns>
    internal static bool NeedsShaderEncoding(TextureFormat format) => PbrData.NeedsShaderEncoding(format);

    /// <summary>The determinant of a matrix's upper 3 x 3 (negative = the transform mirrors).</summary>
    /// <param name="m">The matrix.</param>
    /// <returns>The determinant.</returns>
    internal static float Determinant3(in Matrix4x4 m) => PbrData.Determinant3(m);

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

    private void RecordHalf(RenderPass renderPass, bool blended)
    {
        if (planEmpty) return;
        if (renderPass.IsEnded) throw new InvalidOperationException("The render pass ended before the renderer.");
        RenderTargetView target = renderPass.Target;
        PbrFeatures encode = PbrData.NeedsShaderEncoding(target.ColorFormat) ? PbrFeatures.EncodeSrgb : PbrFeatures.None;
        Span<uint> frameOffsets = stackalloc uint[1] { frameOffset };
        Span<uint> drawOffset = stackalloc uint[1];
        PbrRecorder recorder = new PbrRecorder { Pass = renderPass, Formats = target.Formats, Encode = encode };
        int drawCallsBefore = frameStats.DrawCalls;
        int instancesBefore = frameStats.Instances;
        ReadOnlySpan<PlannedDraw> draws = blended ? plan.BlendedDraws : plan.OpaqueDraws;
        for (int index = 0; index < draws.Length; index++) Record(ref recorder, frameOffsets, drawOffset, draws[index]);
        frameStats.CountHalf(blended, drawCallsBefore, instancesBefore);
    }

    private void UploadInstances()
    {
        int instanceCount = plan.InstanceCount;
        int matrixCount = plan.MatrixCount;
        int weightCount = plan.WeightCount;
        bool regroup = false;
        if (instanceCursor + instanceCount > (int)(instanceBuffer.Size / (ulong)PbrData.InstanceSize))
        {
            instanceBuffer = Grow(instanceBuffer, (ulong)(Math.Max(instanceCount, (int)(instanceBuffer.Size / (ulong)PbrData.InstanceSize)) * 2 * PbrData.InstanceSize), "model instances");
            instanceCursor = 0;
            regroup = true;
        }

        if (matrixCursor + matrixCount > (int)(matrixBuffer.Size / MatrixSize))
        {
            matrixBuffer = Grow(matrixBuffer, (ulong)(Math.Max(matrixCount, (int)(matrixBuffer.Size / MatrixSize)) * 2 * MatrixSize), "model matrices");
            matrixCursor = 0;
            regroup = true;
        }

        if (weightCursor + weightCount > (int)(weightBuffer.Size / sizeof(float)))
        {
            weightBuffer = Grow(weightBuffer, (ulong)(Math.Max(weightCount, (int)(weightBuffer.Size / sizeof(float))) * 2 * sizeof(float)), "model morph weights");
            weightCursor = 0;
            regroup = true;
        }

        if (regroup) CreateInstanceGroup();
        uint matrixBase = (uint)matrixCursor;
        uint weightBase = (uint)weightCursor;
        PbrInstance[] records = plan.Instances;
        if (matrixBase != 0 || weightBase != 0)
        {
            for (int index = 0; index < instanceCount; index++)
            {
                ref PbrInstance record = ref records[index];
                record.NodeBase += matrixBase;
                record.JointBase += matrixBase;
                record.WeightBase += weightBase;
            }
        }

        if (instanceCount > 0) instanceBuffer.Write(new ReadOnlySpan<PbrInstance>(records, 0, instanceCount), (ulong)(instanceCursor * PbrData.InstanceSize));
        if (matrixCount > 0) matrixBuffer.Write(new ReadOnlySpan<Matrix4x4>(plan.Matrices, 0, matrixCount), (ulong)(matrixCursor * MatrixSize));
        if (weightCount > 0) weightBuffer.Write(new ReadOnlySpan<float>(plan.Weights, 0, weightCount), (ulong)(weightCursor * sizeof(float)));
    }

    private GpuBuffer Grow(GpuBuffer buffer, ulong size, string label)
    {
        buffer.Dispose();
        return context.CreateBuffer(size, BufferUsage.Storage | BufferUsage.CopyDst, label);
    }

    private void Record(ref PbrRecorder recorder, Span<uint> frameOffsets, Span<uint> drawOffset, in PlannedDraw planned)
    {
        PbrModelState state = bucketStates[planned.Bucket];
        PbrDraw draw = state.Draws[planned.Draw];
        PbrFeatures features = SkinningDisabled ? draw.Features & ~PbrFeatures.Skinned : draw.Features;
        features |= recorder.Encode;

        // The frame's local lights (an unlit part needs none).
        if ((draw.Features & PbrFeatures.Unlit) == 0) features |= frameFeatures;
        if (planned.Mirrored) features |= PbrFeatures.Mirrored;
        if (planned.Faded) features |= PbrFeatures.Faded;
        if (planned.Dithered) features |= PbrFeatures.DitherFade;
        if (planned.Side == FaceSide.Back) features |= PbrFeatures.BackFaces;
        else if (planned.Side == FaceSide.Front) features |= PbrFeatures.FrontFaces;
        GpuRenderPipeline pipeline = Pipeline(features, recorder.Formats);
        RenderPass current = recorder.Pass;
        if (!ReferenceEquals(pipeline, recorder.Pipeline))
        {
            current.SetPipeline(pipeline);
            current.SetBindGroup(0, frameGroup, frameOffsets);
            current.SetBindGroup(2, instanceGroup);
            recorder.Pipeline = pipeline;
            recorder.MaterialGroup = null;
        }

        if (!ReferenceEquals(state, recorder.State))
        {
            current.SetVertexBuffer(0, state.Model.VertexBuffer);
            current.SetIndexBuffer(state.Model.IndexBuffer, state.Model.IndexFormat);
            recorder.State = state;
        }

        GpuBindGroup materialGroup = state.Material(draw.Material).Group;
        if (!ReferenceEquals(materialGroup, recorder.MaterialGroup))
        {
            current.SetBindGroup(1, materialGroup);
            recorder.MaterialGroup = materialGroup;
        }

        drawOffset[0] = (uint)(planned.Draw * drawSlotSize);
        current.SetBindGroup(3, state.Group, drawOffset);
        current.DrawIndexed(draw.IndexCount, planned.Count, draw.FirstIndex, draw.BaseVertex, baseInstance + planned.FirstInstance);
        LastDrawCallCount++;
        frameStats.DrawCalls++;

        // A two-pass part's instances count once (with its second draw).
        if (planned.Side != FaceSide.Back)
        {
            LastInstanceCount += (int)planned.Count;
            frameStats.Instances += (int)planned.Count;
        }
    }

    /// <summary>The pipeline for a feature set and a target's formats and sample count (one per combination, kept).</summary>
    private GpuRenderPipeline Pipeline(PbrFeatures features, TargetFormats formats)
    {
        if (pipelines.TryGetValue((features, formats), out GpuRenderPipeline pipeline)) return pipeline;
        PbrFeatures shaderFeatures = features & ~PbrFeatures.PipelineOnly;
        if (!shaders.TryGetValue(shaderFeatures, out GpuShader shader))
        {
            shader = context.CreateShader(PbrBodyShader.Source(shaderFeatures), "model pbr " + shaderFeatures);
            shaders[shaderFeatures] = shader;
        }

        bool blend = (features & (PbrFeatures.AlphaBlend | PbrFeatures.Faded)) != 0;
        (CullPreset cull, FrontFace front) = PbrData.PipelineCulling(features);
        RenderPipelineBuilder builder = context.CreateRenderPipeline(shader)
            .WithLabel("model pbr " + features + " " + formats.Color + (formats.IsMultisampled ? " x" + formats.SampleCount : string.Empty))
            .WithVertexBuffer(vertexLayout)
            .WithColorTarget(formats.Color, blend ? BlendPreset.AlphaBlend : BlendPreset.Opaque)
            .WithCulling(cull, front)
            .WithSampleCount(formats.SampleCount)
            .WithBindGroupLayouts(frameLayout, materialLayout, instanceLayout, modelLayout);
        if (formats.HasDepth) builder.WithDepth(formats.Depth, blend ? DepthPreset.ReadOnly : DepthPreset.ReadWrite);
        pipeline = builder.Build();
        pipelines[(features, formats)] = pipeline;
        return pipeline;
    }

    private void CreateFrameUniforms(int slots)
    {
        foreach (GpuBindGroup group in frameGroups.Values) group.Dispose();
        frameGroups.Clear();
        frameUniforms?.Dispose();
        frameUniforms = context.CreateBuffer((ulong)(slots * frameSlotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "model frame");
        frameCapacity = slots;
        frameSlot = 0;
    }

    /// <summary>Chooses this Begin's environment (or the hemispheric ambient) and its cached frame bind group.</summary>
    private void SelectEnvironment(SceneLighting lighting)
    {
        float rotation = lighting.EnvironmentRotation;
        if (lighting.Ambient == AmbientLighting.Environment && overrideIrradiance != null)
        {
            frameData.Environment = new Vector4(1f, overrideIntensity, Math.Max(0, overridePrefiltered.MipLevelCount - 1), rotation);
            UseFrameGroup(OverrideKey, overrideIrradiance, overridePrefiltered, overrideLut, overrideSampler);
        }
        else if (lighting.Ambient == AmbientLighting.Environment)
        {
            EnvironmentMap environment = lighting.Environment ?? context.DefaultEnvironment;
            environment.ThrowIfDisposed();
            frameData.Environment = new Vector4(1f, lighting.EnvironmentIntensity, environment.PrefilteredMipLevels - 1, rotation);
            UseFrameGroup(environment, environment.Irradiance, environment.Prefiltered, null, null);
        }
        else
        {
            frameData.Environment = new Vector4(0f, 0f, 0f, rotation);
            UseFrameGroup(this, null, null, null, null);
        }
    }

    private void UseFrameGroup(object key, GpuTexture irradiance, GpuTexture prefiltered, GpuTexture lut, GpuSampler sampler)
    {
        frameKey = key;
        frameIrradiance = irradiance;
        framePrefiltered = prefiltered;
        frameLut = lut;
        frameSampler = sampler;
        frameGroup = FrameGroup(key, irradiance, prefiltered, lut, sampler);
    }

    /// <summary>
    /// The frame bind group for an environment (cached until the frame buffer grows; disposed environments are dropped):
    /// the frame uniforms, the environment's cubes and LUT (placeholders for the hemispheric ambient), and the shadow
    /// maps of the pair's shadow-map set with their comparison sampler (1 x 1 placeholders for a pair without shadows) -
    /// cached per (environment, shadow-map set).
    /// </summary>
    private GpuBindGroup FrameGroup(object key, GpuTexture irradiance, GpuTexture prefiltered, GpuTexture lut, GpuSampler sampler)
    {
        (object, long) fullKey = (key, shadows.SetId(shadowSet));
        if (frameGroups.TryGetValue(fullKey, out GpuBindGroup group)) return group;
        foreach (KeyValuePair<(object Key, long Shadows), GpuBindGroup> pair in frameGroups)
        {
            if (pair.Key.Key is EnvironmentMap stale && stale.IsDisposed) staleGroups.Add(pair.Key);
        }

        foreach ((object, long) stale in staleGroups)
        {
            frameGroups.Remove(stale, out GpuBindGroup old);
            old.Dispose();
        }

        staleGroups.Clear();
        shadows.SampledViews(shadowSet, out GpuTexture sunMap, out GpuTexture spotMap);
        bool environment = irradiance != null;
        group = context.CreateBindGroup(
            frameLayout,
            "model frame",
            BindingEntry.ForBuffer(0, frameUniforms, 0, PbrData.FrameUniformSize),
            BindingEntry.ForTexture(1, irradiance ?? placeholderCube),
            BindingEntry.ForTexture(2, prefiltered ?? placeholderCube),
            BindingEntry.ForTexture(3, environment ? lut ?? context.BrdfLut : placeholderLut),
            BindingEntry.ForSampler(4, sampler ?? context.LinearClampSampler),
            BindingEntry.ForTexture(5, sunMap),
            BindingEntry.ForTexture(6, spotMap),
            BindingEntry.ForSampler(7, shadows.Sampler));
        frameGroups[fullKey] = group;
        return group;
    }

    /// <summary>Drops the cached frame groups of an environment key, or (byShadows) of a shadow-map set id.</summary>
    private void DropFrameGroups(object key, long shadowId, bool byShadows)
    {
        foreach (KeyValuePair<(object Key, long Shadows), GpuBindGroup> pair in frameGroups)
        {
            if (byShadows ? pair.Key.Shadows == shadowId : ReferenceEquals(pair.Key.Key, key)) staleGroups.Add(pair.Key);
        }

        foreach ((object, long) stale in staleGroups)
        {
            frameGroups.Remove(stale, out GpuBindGroup old);
            old.Dispose();
        }

        staleGroups.Clear();
    }

    /// <summary>
    /// Chooses the spotlights that cast shadows in this pair (the first casting spotlights among the chosen lights, at most
    /// <see cref="SceneLighting.MaxShadowedSpotlights" />), works out their views and writes each chosen light's layer (-1:
    /// none) and normal offset; returns how many cast.
    /// </summary>
    private int SelectSpotShadows(SceneLighting lighting, Camera camera, int lights)
    {
        int casting = Shadows.SelectShadowedSpots(lighting.LocalLights, chosenLights.AsSpan(0, lights), spotPositions);
        if (casting == 0) return 0;
        SpotShadowSettings settings = lighting.SpotShadows ?? DefaultSpotShadows;
        int texels = Shadows.Texels(settings.MapSize);
        spotLayers.AsSpan(0, lights).Fill(-1);
        spotNormalOffsets.AsSpan(0, lights).Clear();
        int spots = 0;
        for (int index = 0; index < casting; index++)
        {
            int position = spotPositions[index];
            SpotLight spot = (SpotLight)lighting.LocalLights[chosenLights[position]];
            if (!Shadows.SpotShadowView(spot, camera.FarPlane, texels, spotViews[spots])) continue;
            spotLayers[position] = spots;
            spotNormalOffsets[position] = spotViews[spots].Texel * PbrData.NormalOffsetTexels;
            spots++;
        }

        return spots;
    }

    /// <summary>
    /// Writes the pair's shadows into the frame uniforms, lists its shadow passes (the sun's cascades first, then the
    /// spotlights') with the volumes they cull against, and takes a shadow-map set for them. No shadows: no passes, no set.
    /// </summary>
    private void PlanShadowPasses(SceneLighting lighting, int spots)
    {
        shadowPassCount = 0;
        shadowSet = -1;
        if (!sunCasts && spots == 0) return;
        PbrData.SetShadows(ref frameData, lighting, sunCasts ? sunCascades.Views[0] : null, spotViews.AsSpan(0, spots));
        int sunLayers = 0;
        if (sunCasts)
        {
            PbrData.SetSunCascades(ref frameData, sunCascades);
            sunLayers = sunCascades.Count;
            for (int layer = 0; layer < sunLayers; layer++) AddPass(sunCascades.Views[layer], new ShadowTarget(true, layer));
        }

        for (int layer = 0; layer < spots; layer++) AddPass(spotViews[layer], new ShadowTarget(false, layer));
        int sunTexels = sunCasts ? Shadows.Texels(lighting.SunShadows.MapSize) : 0;
        int spotTexels = spots > 0 ? Shadows.Texels((lighting.SpotShadows ?? DefaultSpotShadows).MapSize) : 0;
        shadowSet = shadows.TakeSet(sunTexels, sunLayers, spotTexels, out long replaced);
        if (replaced != 0) DropFrameGroups(null, replaced, true);
    }

    private void AddPass(ShadowView view, ShadowTarget target)
    {
        passViews[shadowPassCount] = view;
        passTargets[shadowPassCount] = target;
        shadowVolumes[shadowPassCount] = view.Volume;
        shadowPassCount++;
    }

    /// <summary>
    /// Draws the pair's shadow passes, each into its map's layer, cleared first (also when no caster is in it), on a frame
    /// of the renderer's own that is SUBMITTED AT ONCE: the application's frame (and with it the pass that samples the maps)
    /// is submitted later, so the maps are complete before any draw reads them - whatever kind of frame the application
    /// records into. The instance records drawn are those just uploaded for the pair (queue writes made so far are flushed
    /// with this submission).
    /// </summary>
    private void DrawShadowPasses()
    {
        int passes = shadowPassCount;
        for (int index = 0; index < passes; index++) passMatrices[index] = passViews[index].ViewProjection;
        shadows.WriteMatrices(passMatrices.AsSpan(0, passes), passOffsets);

        // The pipelines first (made on first use), then the recording.
        for (int pass = 0; pass < passes; pass++)
        {
            ReadOnlySpan<PlannedDraw> draws = plan.ShadowDraws(pass);
            for (int index = 0; index < draws.Length; index++) ShadowPipeline(draws[index]);
        }

        Span<uint> matrixOffset = stackalloc uint[1];
        Span<uint> drawOffset = stackalloc uint[1];
        RenderPassOptions options = new RenderPassOptions { Label = "model shadow pass" };
        int drawCalls = 0;
        using (GraphicsFrame frame = context.BeginFrame())
        {
            for (int pass = 0; pass < passes; pass++)
            {
                GpuTexture view = shadows.TargetView(shadowSet, passTargets[pass]);
                if (view == null) continue;
                matrixOffset[0] = passOffsets[pass];
                using RenderPass renderPass = frame.BeginRenderPass(RenderTargetView.FromDepth(view), null, 1f, in options);
                GpuRenderPipeline bound = null;
                PbrModelState boundState = null;
                GpuBindGroup boundMaterial = null;
                ReadOnlySpan<PlannedDraw> draws = plan.ShadowDraws(pass);
                for (int index = 0; index < draws.Length; index++)
                {
                    PlannedDraw planned = draws[index];
                    PbrModelState state = bucketStates[planned.Bucket];
                    PbrDraw draw = state.Draws[planned.Draw];
                    GpuRenderPipeline pipeline = ShadowPipeline(planned);
                    if (!ReferenceEquals(pipeline, bound))
                    {
                        renderPass.SetPipeline(pipeline);
                        renderPass.SetBindGroup(0, shadows.Group, matrixOffset);
                        renderPass.SetBindGroup(2, instanceGroup);
                        bound = pipeline;
                        boundMaterial = null;
                    }

                    if (!ReferenceEquals(state, boundState))
                    {
                        renderPass.SetVertexBuffer(0, state.Model.VertexBuffer);
                        renderPass.SetIndexBuffer(state.Model.IndexBuffer, state.Model.IndexFormat);
                        boundState = state;
                        boundMaterial = null;
                    }

                    GpuBindGroup materialGroup = state.Material(draw.Material).Group;
                    if (!ReferenceEquals(materialGroup, boundMaterial))
                    {
                        renderPass.SetBindGroup(1, materialGroup);
                        boundMaterial = materialGroup;
                    }

                    drawOffset[0] = (uint)(planned.Draw * drawSlotSize);
                    renderPass.SetBindGroup(3, state.Group, drawOffset);
                    renderPass.DrawIndexed(draw.IndexCount, planned.Count, draw.FirstIndex, draw.BaseVertex, baseInstance + planned.FirstInstance);
                    drawCalls++;
                }
            }

            frame.Submit();
        }

        LastShadowDrawCallCount += drawCalls;
        frameStats.ShadowDrawCalls += drawCalls;
        frameStats.ShadowPasses += passes;
    }

    /// <summary>The depth pipeline of a caster draw: its part's features (skinning, morphing, alpha test) and its level-of-detail dither.</summary>
    private GpuRenderPipeline ShadowPipeline(in PlannedDraw planned)
    {
        PbrFeatures features = bucketStates[planned.Bucket].Draws[planned.Draw].Features;
        if (SkinningDisabled) features &= ~PbrFeatures.Skinned;
        if (planned.Dithered) features |= PbrFeatures.DitherFade;
        return shadows.Pipeline(features, vertexLayout, materialLayout, instanceLayout, modelLayout);
    }

    private void CreateInstanceGroup()
    {
        instanceGroup?.Dispose();
        instanceGroup = context.CreateBindGroup(
            instanceLayout,
            "model instances",
            BindingEntry.ForBuffer(0, instanceBuffer),
            BindingEntry.ForBuffer(1, matrixBuffer),
            BindingEntry.ForBuffer(2, weightBuffer));
    }

    private PbrModelState StateFor(Model model)
    {
        if (models.TryGetValue(model, out PbrModelState state)) return state;
        state = new PbrModelState(this, model);
        models[model] = state;
        return state;
    }

    /// <summary>Builds a material's uniforms and bind group (the textures stay owned by the model, its texture cache or the application).</summary>
    private PbrMaterial CreateMaterial(ModelMaterial source, string label)
    {
        PbrMaterialUniforms data = PbrData.CreateMaterial(source);
        GpuBuffer uniforms = context.CreateBuffer((ulong)PbrData.MaterialUniformSize, BufferUsage.Uniform | BufferUsage.CopyDst, label + " uniforms");
        uniforms.WriteValue(in data);
        GpuBindGroup group = CreateMaterialGroup(source, uniforms, ReadOnlySpan<GpuTexture>.Empty, label);
        return new PbrMaterial(source, label, uniforms, group, PbrData.MaterialFeatures(source));
    }

    /// <summary>A material's bind group: its uniforms, each slot's texture - an override when there is one, else the material's, else the context's white texture - and each slot's sampler.</summary>
    private GpuBindGroup CreateMaterialGroup(ModelMaterial source, GpuBuffer uniforms, ReadOnlySpan<GpuTexture> overrides, string label)
    {
        GpuTexture white = context.WhiteTexture;
        ModelTextureSlot[] slots = { source.BaseColorTexture, source.MetallicRoughnessTexture, source.NormalTexture, source.OcclusionTexture, source.EmissiveTexture };
        GpuTexture Texture(int slot, ReadOnlySpan<GpuTexture> chosen) => (slot < chosen.Length ? chosen[slot] : null) ?? slots[slot].Texture ?? white;
        return context.CreateBindGroup(
            materialLayout,
            label,
            BindingEntry.ForBuffer(0, uniforms),
            BindingEntry.ForTexture(1, Texture(0, overrides)),
            BindingEntry.ForTexture(2, Texture(1, overrides)),
            BindingEntry.ForTexture(3, Texture(2, overrides)),
            BindingEntry.ForTexture(4, Texture(3, overrides)),
            BindingEntry.ForTexture(5, Texture(4, overrides)),
            BindingEntry.ForSampler(6, slots[0].Sampler ?? defaultSampler),
            BindingEntry.ForSampler(7, slots[1].Sampler ?? defaultSampler),
            BindingEntry.ForSampler(8, slots[2].Sampler ?? defaultSampler),
            BindingEntry.ForSampler(9, slots[3].Sampler ?? defaultSampler),
            BindingEntry.ForSampler(10, slots[4].Sampler ?? defaultSampler));
    }

    /// <summary>What the path keeps per model: materials, draw items with their uniforms, morph deltas, the model bind group and the bucket its instances are queued in.</summary>
    private sealed class PbrModelState : IDisposable
    {
        private readonly PbrMaterial[] materials;
        private readonly PbrMaterial fallback;
        private readonly GpuBuffer drawUniforms;
        private readonly GpuBuffer morphDeltas;

        public PbrModelState(PbrModelRenderPath path, Model model)
        {
            Model = model;
            model.LockMaterials();
            string label = model.Label ?? model.Name ?? "model";
            materials = new PbrMaterial[model.Materials.Count];
            for (int index = 0; index < materials.Length; index++) materials[index] = path.CreateMaterial(model.Materials[index], label + " material " + index);
            fallback = path.CreateMaterial(model.DefaultMaterial, label + " default material");

            Dictionary<ModelPrimitive, (uint Base, uint Channels, uint Stride)> morphLayout = new Dictionary<ModelPrimitive, (uint, uint, uint)>();
            List<Vector4> deltas = new List<Vector4>();
            List<Vector3> morphShifts = new List<Vector3>();
            ModelDrawItem[] items = model.DrawItems;
            Draws = new PbrDraw[items.Length];
            byte[] slots = new byte[Math.Max(1, items.Length) * path.drawSlotSize];
            for (int index = 0; index < items.Length; index++)
            {
                ModelDrawItem item = items[index];
                ModelPrimitive primitive = model.Meshes[item.Mesh].Primitives[item.Primitive];
                int skin = model.Nodes[item.Node].SkinIndex;
                bool skinned = primitive.IsSkinned && skin >= 0 && skin < model.Skins.Count;
                int materialIndex = primitive.Material.Index >= 0 && primitive.Material.Index < materials.Length ? primitive.Material.Index : -1;
                PbrMaterial material = Material(materialIndex);
                PbrDrawUniforms uniforms = new PbrDrawUniforms
                {
                    Node = (uint)item.Node,
                    BaseVertex = (uint)primitive.BaseVertex,
                    SkinBase = skinned ? (uint)primitive.SkinBaseVertex : 0u,
                    JointOffset = skinned ? (uint)model.SkinPaletteOffsets[skin] : 0u,
                };
                PbrFeatures features = material.Features;
                if (skinned) features |= PbrFeatures.Skinned;
                int morphShiftStart = 0;
                int morphWeightStart = 0;
                int morphTargets = 0;
                int weightOffset = model.MorphWeightOffsets[item.Node];
                if (primitive.MorphTargets.Count > 0 && weightOffset >= 0)
                {
                    if (!morphLayout.TryGetValue(primitive, out (uint Base, uint Channels, uint Stride) layout))
                    {
                        layout = PbrData.PackMorph(primitive, deltas);
                        morphLayout[primitive] = layout;
                    }

                    if (layout.Stride > 0)
                    {
                        features |= PbrFeatures.Morphed;
                        uniforms.MorphTargets = (uint)Math.Min(primitive.MorphTargets.Count, model.Nodes[item.Node].DefaultMorphWeights.Length);
                        uniforms.MorphWeightOffset = (uint)weightOffset;
                        uniforms.MorphDeltaBase = layout.Base;
                        uniforms.MorphVertexCount = (uint)primitive.VertexCount;
                        uniforms.MorphChannels = layout.Channels;
                        uniforms.MorphStride = layout.Stride;
                        Vector3[] shifts = primitive.MorphCenterShifts;
                        int targets = Math.Min((int)uniforms.MorphTargets, shifts.Length);
                        bool moves = false;
                        for (int target = 0; target < targets; target++) moves |= shifts[target] != Vector3.Zero;
                        if (moves)
                        {
                            morphShiftStart = morphShifts.Count;
                            morphWeightStart = weightOffset;
                            morphTargets = targets;
                            for (int target = 0; target < targets; target++) morphShifts.Add(shifts[target]);
                        }
                    }
                }

                MemoryMarshal.Write(slots.AsSpan(index * path.drawSlotSize), in uniforms);
                Draws[index] = new PbrDraw
                {
                    Material = materialIndex,
                    Features = features,
                    Node = item.Node,
                    Skinned = skinned,
                    SkinPaletteStart = skinned ? model.SkinPaletteOffsets[skin] : 0,
                    SkinJointCount = skinned ? model.Skins[skin].JointCount : 0,
                    Blend = (features & PbrFeatures.AlphaBlend) != 0,
                    Center = (primitive.BoundsMin + primitive.BoundsMax) * 0.5f,
                    MorphShiftStart = morphShiftStart,
                    MorphWeightStart = morphWeightStart,
                    MorphTargets = morphTargets,
                    FirstIndex = primitive.FirstIndex,
                    IndexCount = primitive.IndexCount,
                    BaseVertex = primitive.BaseVertex,
                };
            }

            drawUniforms = path.context.CreateBuffer<byte>(slots, BufferUsage.Uniform | BufferUsage.CopyDst, label + " draws");
            if (deltas.Count > 0) morphDeltas = path.context.CreateBuffer<Vector4>(CollectionsMarshal.AsSpan(deltas), BufferUsage.Storage, label + " morph deltas");
            GpuBuffer skinStream = model.SkinBuffer ?? path.emptyStorage;
            Group = path.context.CreateBindGroup(
                path.modelLayout,
                label + " draws",
                BindingEntry.ForBuffer(0, drawUniforms, 0, PbrData.DrawUniformSize),
                BindingEntry.ForBuffer(1, skinStream),
                BindingEntry.ForBuffer(2, morphDeltas ?? path.emptyStorage));
            Bucket = new ModelBucket(model.Nodes.Count, model.PaletteSize, model.MorphWeightCount);
            PlanModel = new PlanModel(Draws, model.Nodes.Count, model.PaletteSize, model.MorphWeightCount, morphShifts.ToArray());
        }

        public Model Model { get; }

        public PbrDraw[] Draws { get; }

        public GpuBindGroup Group { get; }

        public ModelBucket Bucket { get; }

        public PlanModel PlanModel { get; }

        /// <summary>A material by index, -1 for the default material.</summary>
        public PbrMaterial Material(int index) => index >= 0 ? materials[index] : fallback;

        public void Dispose()
        {
            Group.Dispose();
            drawUniforms.Dispose();
            morphDeltas?.Dispose();
            foreach (PbrMaterial material in materials) material.Dispose();
            fallback.Dispose();
        }
    }

    /// <summary>A material's GPU state: its uniforms, its own bind group, the group draws use now (its own, or one of the texture overrides') and the override bookkeeping.</summary>
    private sealed class PbrMaterial : IDisposable
    {
        public PbrMaterial(ModelMaterial source, string label, GpuBuffer uniforms, GpuBindGroup group, PbrFeatures features)
        {
            Source = source;
            Label = label;
            Uniforms = uniforms;
            OwnGroup = group;
            Group = group;
            Features = features;
        }

        public ModelMaterial Source { get; }

        public string Label { get; }

        public GpuBuffer Uniforms { get; }

        public GpuBindGroup OwnGroup { get; }

        public GpuBindGroup Group { get; set; }

        public PbrFeatures Features { get; }

        public MaterialTextureOverrides<GpuTexture, GpuBindGroup> Overrides { get; } = new MaterialTextureOverrides<GpuTexture, GpuBindGroup>();

        public void Dispose()
        {
            foreach (GpuBindGroup kept in Overrides.KeptGroups()) kept.Dispose();
            OwnGroup.Dispose();
            Uniforms.Dispose();
        }
    }

    /// <summary>What is bound while recording.</summary>
    private struct PbrRecorder
    {
        public RenderPass Pass;
        public TargetFormats Formats;
        public PbrFeatures Encode;
        public GpuRenderPipeline Pipeline;
        public GpuBindGroup MaterialGroup;
        public PbrModelState State;
    }
}
