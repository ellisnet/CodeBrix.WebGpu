using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Graphics.Water;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>What one <see cref="WaterRenderer.Draw" /> is seen and lit by.</summary>
public readonly record struct WaterFrame
{
    /// <summary>A water frame.</summary>
    /// <param name="camera">The camera the scene was drawn with.</param>
    /// <param name="lighting">The scene's lighting, or null for the <see cref="SceneLighting" /> defaults.</param>
    /// <param name="time">The frame's clock time in seconds.</param>
    /// <param name="sunShadow">The sun's shadow map (<see cref="ModelRenderer.SunShadowMap" />), or null.</param>
    public WaterFrame(Camera camera, SceneLighting lighting = null, double time = 0, SunShadowMap sunShadow = null)
    {
        Camera = camera;
        Lighting = lighting;
        Time = time;
        SunShadow = sunShadow;
    }

    /// <summary>The camera the scene was drawn with.</summary>
    public Camera Camera { get; init; }

    /// <summary>The scene's lighting; null for the <see cref="SceneLighting" /> defaults (as <see cref="ModelRenderer.Begin" /> takes it).</summary>
    public SceneLighting Lighting { get; init; }

    /// <summary>The frame's clock time in seconds: the detail ripples, caustics, sheen and open-water waves are exact functions of it (pause and seek are exact).</summary>
    public double Time { get; init; }

    /// <summary>
    /// The sun's shadow map (<see cref="ModelRenderer.SunShadowMap" /> after <see cref="ModelRenderer.EndOpaque" />); null
    /// for no shadow on the water. With the sun's cascades the water picks between them as the models do.
    /// </summary>
    public SunShadowMap SunShadow { get; init; }
}

/// <summary>What a <see cref="WaterRenderer" /> did in the current frame (from the frame's capture on).</summary>
public struct WaterRenderStats
{
    /// <summary>Scene captures taken.</summary>
    public int Captures { get; internal set; }

    /// <summary>Surfaces drawn.</summary>
    public int Surfaces { get; internal set; }

    /// <summary>Vertices drawn (six per grid quad).</summary>
    public long Vertices { get; internal set; }

    /// <summary>The width of the capture in pixels.</summary>
    public int CaptureWidth { get; internal set; }

    /// <summary>The height of the capture in pixels.</summary>
    public int CaptureHeight { get; internal set; }

    /// <summary>The local lights whose highlights the last surface drew.</summary>
    public int LocalLights { get; internal set; }
}

/// <summary>
/// The WATER RENDERER: draws <see cref="WaterSurface" />s into a pass of a <see cref="HeadlessRenderTarget" />, reading
/// the scene drawn before them through a per-frame capture (<see cref="CaptureScene" />). Made by
/// <see cref="GraphicsContext.CreateWaterRenderer" />.
/// </summary>
/// <remarks>
/// <para>THE FRAME (the offscreen path is required - the HDR target, or an 8-bit one; depth Depth32Float):</para>
/// <code>
/// using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))      // pass A
/// {
///     models.Begin(pass, camera, lighting);
///     foreach (ModelInstance instance in instances) models.Draw(instance);
///     models.EndOpaque();
///     sky.Draw(pass, camera, lighting);
/// }
/// water.CaptureScene(frame, hdr);                                             // outside any pass
/// using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null))        // pass B: LOADS colour and depth
/// {
///     water.Draw(pass, new WaterFrame(camera, lighting, time, models.SunShadowMap), pond);
///     models.EndBlended(pass);                                                // the same pair, a later pass
///     // glows, particles ...
/// }
/// bloom.Apply(frame, hdr.Color);                                              // optional
/// toneMapper.Apply(frame, hdr.Color, final.View);
/// </code>
/// <para>Several surfaces share one capture (they do not see each other).</para>
/// <para>
/// WHAT EACH PIXEL OF WATER IS: the scene behind it (the capture), REFRACTED by the surface's slopes (a screen-space shift
/// scaled by the path through the water; where the shifted view finds something in front of the water, the unshifted
/// view); TINTED BY THE REAL DEPTH OF WATER (<c>bottom * exp(-absorption * path) + scattering * (1 - exp(-turbidity *
/// path))</c>, the path from the surface to the bottom found in the captured depth); with CAUSTICS on the bottom
/// (<see cref="WaterCaustics" />, seen through the water only); a Fresnel REFLECTION (Schlick, F0 0.02) of the environment
/// (its prefiltered cube at the look's roughness, or the hemisphere; or <see cref="ReflectionEnvironment" /> whatever the
/// ambient) and, with <see cref="WaterLook.ScreenReflections" /> (on by default), of what is ON SCREEN (a 24-step march of
/// the reflected ray against the captured depth, 4 refinement steps); HIGHLIGHTS of the key light (GGX; HDR, so they
/// bloom) and of up to 16 local lights; the sun's SHADOW on the glints and caustics through
/// <see cref="WaterFrame.SunShadow" /> (with the sun's cascades, the one each point's depth picks, blended as the model
/// shader blends them); an optional thin-film SHEEN (<see cref="WaterSheen" />, off by default); and a SOFT SHORE where
/// the water is thin. The surface writes its depth (things drawn after it - blended parts, glows, particles - are hidden
/// under it or drawn over it correctly). A <see cref="WaterMask" /> shapes it inside its rectangle (no colour or depth
/// where it leaves no water, a soft edge); <see cref="WaterSurface.Flow" /> carries the detail ripples, caustics and sheen
/// downstream. Without local lights or the sun's shadow the water binds placeholders and counts of zero.
/// </para>
/// <para>
/// MULTISAMPLING: 1 or 4 samples (pipelines by the pass's <see cref="TargetFormats" />); the capture reads the resolved
/// colour and depth sample 0, and the water's fragment stage runs once per pixel.
/// </para>
/// <para>
/// LIMITS: only on a <see cref="HeadlessRenderTarget" /> (a window surface or a shared Skia texture cannot be read: draw
/// into a headless target and tone map onto the window); TRANSLUCENT THINGS UNDER THE WATER ARE HIDDEN (they are drawn
/// after the capture, and the water's depth covers them - make them opaque or alpha-tested); NO PLANAR REFLECTION
/// (screen-space only: things off screen, behind the camera or hidden behind other things are not reflected and fall back
/// to the environment; the water is not reflected in itself; the march can show a ragged edge where an object's
/// reflection is cut off); NO SPOTLIGHT SHADOWS ON THE WATER (only the sun's); A SURFACE, NOT A FLUID (no splashes,
/// spray, foam, breaking waves or flow around objects); LEVEL WATER ONLY; the camera must be ABOVE the water (no
/// underwater view); refraction is a screen-space shift (just outside the screen's edge nothing is seen through the
/// water); caustics are seen only through the water; the plane is finite. Not thread-safe.
/// </para>
/// </remarks>
public sealed class WaterRenderer : GraphicsResource
{
    private const int KeptGroups = 8;

    private readonly GpuShader shader;
    private readonly SceneCapture capture;
    private readonly GpuBindGroupLayout uniformLayout;
    private readonly GpuBindGroupLayout captureLayout;
    private readonly GpuBindGroupLayout sceneLayout;
    private readonly GpuBindGroupLayout maskedSceneLayout;
    private readonly GpuBindGroupLayout shadowLayout;
    private readonly GpuBindGroupLayout cascadedShadowLayout;
    private readonly Dictionary<(TargetFormats Formats, bool Masked, bool Cascaded), GpuRenderPipeline> pipelines = new Dictionary<(TargetFormats, bool, bool), GpuRenderPipeline>();
    private readonly GpuSampler linearSampler;
    private readonly GpuSampler comparisonSampler;
    private readonly GpuTexture placeholderCubeTexture;
    private readonly GpuTexture placeholderCube;
    private readonly GpuTexture placeholderField;
    private readonly GpuTexture placeholderSun;
    private readonly List<(EnvironmentMap Environment, GpuTexture Field, GpuTexture Mask, GpuBindGroup Group)> sceneGroups = new List<(EnvironmentMap, GpuTexture, GpuTexture, GpuBindGroup)>();
    private readonly List<KeptShadowGroup> shadowGroups = new List<KeptShadowGroup>();
    private readonly SceneLighting defaultLighting = new SceneLighting();
    private GpuShader cascadedShader;
    private GpuBuffer uniforms;
    private GpuBindGroup uniformGroup;
    private int capacity;
    private int slot;
    private long frameId = -1;
    private GpuBindGroup captureGroup;
    private long captureGeneration = -1;
    private WaterRenderStats stats;

    /// <summary>A water renderer; its pipelines are made when first needed, one per target format combination and sample count.</summary>
    /// <param name="context">The context.</param>
    public WaterRenderer(GraphicsContext context)
        : base(context, "water")
    {
        const ShaderStage Both = ShaderStage.Vertex | ShaderStage.Fragment;
        const ShaderStage Fragment = ShaderStage.Fragment;
        shader = context.CreateShader(WaterShaders.Surface, "water surface");
        capture = new SceneCapture(context);
        uniformLayout = context.CreateBindGroupLayout("water uniforms", BindingLayoutEntry.Uniform(0, Both, true, WaterMath.UniformSize));
        captureLayout = context.CreateBindGroupLayout(
            "water capture",
            BindingLayoutEntry.Texture(0, Fragment),
            BindingLayoutEntry.Texture(1, Fragment, TextureSampleType.UnfilterableFloat),
            BindingLayoutEntry.Sampler(2, Both));
        sceneLayout = context.CreateBindGroupLayout(
            "water scene",
            BindingLayoutEntry.Texture(0, Fragment, TextureSampleType.Float, TextureViewDimension.Cube),
            BindingLayoutEntry.Texture(1, Both));
        maskedSceneLayout = context.CreateBindGroupLayout(
            "water scene masked",
            BindingLayoutEntry.Texture(0, Fragment, TextureSampleType.Float, TextureViewDimension.Cube),
            BindingLayoutEntry.Texture(1, Both),
            BindingLayoutEntry.Texture(2, Fragment));
        shadowLayout = context.CreateBindGroupLayout("water sun shadow", SunLayoutEntries());
        cascadedShadowLayout = context.CreateBindGroupLayout("water sun cascades", SunLayoutEntries());
        capacity = 4;
        uniforms = context.CreateBuffer((ulong)(capacity * WaterMath.SlotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "water uniforms");
        uniformGroup = CreateUniformGroup();
        linearSampler = context.CreateSampler(new SamplerDescription { Label = "water linear" });
        comparisonSampler = context.CreateSampler(new SamplerDescription { Compare = CompareFunction.LessEqual, MipmapFilter = MipmapFilterMode.Nearest, MaxLod = 0, Label = "water sun shadow" });
        placeholderCubeTexture = context.CreateTextureArray(1, 1, 6, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding, 1, "water environment placeholder");
        placeholderCube = placeholderCubeTexture.CreateCubeView("water environment placeholder cube");

        // A flat field (a new texture reads 0): height, slopes and Laplacian all 0.
        placeholderField = context.CreateTexture2D(1, 1, TextureFormat.RGBA16Float, TextureUsage.TextureBinding, 1, "water field placeholder");
        placeholderSun = context.CreateTexture2D(1, 1, TextureFormat.Depth32Float, TextureUsage.TextureBinding | TextureUsage.RenderAttachment, 1, "water sun shadow placeholder");
    }

    /// <summary>
    /// The environment the water REFLECTS, whatever the lighting's ambient mode: a sky in the water under
    /// <see cref="AmbientLighting.Hemisphere" />. Its prefiltered cube is sampled at the look's roughness, turned and scaled
    /// by the lighting's <see cref="SceneLighting.EnvironmentRotation" /> and <see cref="SceneLighting.EnvironmentIntensity" />,
    /// for the off-screen part of the reflection (the screen-space part is unchanged). Under the hemisphere the water's own
    /// light (what its scattering colour is lit by) stays the hemisphere's; under <see cref="AmbientLighting.Environment" />
    /// it is read from this map too (the water binds one cube). Null (the default): the lighting's environment, or the
    /// hemisphere. Not owned.
    /// </summary>
    public EnvironmentMap ReflectionEnvironment { get; set; }

    /// <summary>What the renderer did in the current frame.</summary>
    public WaterRenderStats LastStats => stats;

    /// <summary>The pipelines made so far: the surface's (per target formats, masked or not, cascaded or not) plus the capture's.</summary>
    internal int PipelineCount => pipelines.Count + capture.PipelineCount;

    /// <summary>The scene capture (tests read its copies).</summary>
    internal SceneCapture Capture => capture;

    /// <summary>
    /// Copies what <paramref name="target" /> holds so far - the colour as resolved and the depth - for the surfaces drawn
    /// after it this frame. Call it outside any pass, after the pass with the opaque parts and the sky (and before the pass
    /// that draws the water: a pass on the same target that LOADS colour and depth). Records a texture copy and one small
    /// full-screen pass into <paramref name="frame" />.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="target">The target the scene was drawn into.</param>
    /// <exception cref="ArgumentException">The target has no Depth32Float depth (the message says how to make one).</exception>
    public void CaptureScene(GraphicsFrame frame, HeadlessRenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfDisposed();
        target.ThrowIfDisposed();
        StartFrame(frame.Id);
        capture.Capture(frame, target);
        stats.Captures++;
        stats.CaptureWidth = target.Width;
        stats.CaptureHeight = target.Height;
    }

    /// <summary>
    /// Draws one surface into <paramref name="renderPass" /> (a pass on the target captured this frame): one draw call of
    /// <c>6 * Grid * Grid</c> vertices (with a mask, its pixels where the mask leaves no water stop after one read of the
    /// mask).
    /// </summary>
    /// <param name="renderPass">The pass.</param>
    /// <param name="frame">The camera, lighting, time and sun's shadow.</param>
    /// <param name="surface">The surface.</param>
    /// <exception cref="InvalidOperationException">No capture this frame, or a pass on another target than the captured one.</exception>
    /// <exception cref="ArgumentException">The surface's grid is outside 1 to <see cref="WaterSurface.MaxGrid" />, or the frame has no camera.</exception>
    public void Draw(RenderPass renderPass, WaterFrame frame, WaterSurface surface)
    {
        ArgumentNullException.ThrowIfNull(renderPass);
        ArgumentNullException.ThrowIfNull(surface);
        ThrowIfDisposed();
        if (frame.Camera == null) throw new ArgumentException("A WaterFrame needs the camera the scene was drawn with.", nameof(frame));
        string refusal = WaterMath.DrawRefusal(capture.CapturedFrame, renderPass.Frame.Id, capture.IsTarget(renderPass.Target));
        if (refusal != null) throw new InvalidOperationException(refusal);
        if (surface.Grid < 1 || surface.Grid > WaterSurface.MaxGrid)
        {
            throw new ArgumentException("A water surface's grid is 1 to " + WaterSurface.MaxGrid + " quads per side; this one has " + surface.Grid + ".", nameof(surface));
        }

        StartFrame(renderPass.Frame.Id);
        SceneLighting lighting = frame.Lighting ?? defaultLighting;
        EnvironmentMap ambient = lighting.Ambient == AmbientLighting.Environment ? lighting.Environment ?? Context.DefaultEnvironment : null;
        ambient?.ThrowIfDisposed();
        EnvironmentMap reflection = ReflectionEnvironment;
        reflection?.ThrowIfDisposed();
        (int? ambientLevels, int? reflectionLevels) = EnvironmentLevels(ambient?.PrefilteredMipLevels, reflection?.PrefilteredMipLevels);

        // One cube is bound: the reflection environment when there is one, else the ambient's.
        EnvironmentMap environment = reflection ?? ambient;
        RenderTargetView target = renderPass.Target;
        SunShadowMap sun = frame.SunShadow;
        SunShadowNumbers? sunNumbers = sun?.ToNumbers();
        WaterUniforms data = PackUniforms(frame.Camera, lighting, ambientLevels, reflectionLevels, surface.Mask?.ShaderThreshold, surface, frame.Time, sunNumbers, target.ColorFormat, target.Width, target.Height, out int localLights);
        bool cascaded = data.Extra.X > 1;
        bool masked = surface.Mask != null;
        if (slot >= capacity)
        {
            // Work already recorded keeps the old buffer alive until it is submitted.
            capacity *= 2;
            uniformGroup.Dispose();
            uniforms.Dispose();
            uniforms = Context.CreateBuffer((ulong)(capacity * WaterMath.SlotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "water uniforms");
            uniformGroup = CreateUniformGroup();
            slot = 0;
        }

        uint offset = (uint)(slot * WaterMath.SlotSize);
        uniforms.WriteValue(in data, offset);
        slot++;
        GpuRenderPipeline pipeline = Pipeline(target.Formats, masked, cascaded);
        GpuBindGroup captureBindings = CaptureGroup();
        GpuBindGroup sceneBindings = SceneGroup(environment, surface.Field?.Texture, surface.Mask?.Texture);
        GpuBindGroup shadowBindings = ShadowGroup(cascaded ? sun.ArrayView : sun?.View, cascaded);
        Span<uint> offsets = stackalloc uint[1] { offset };
        renderPass.SetPipeline(pipeline);
        renderPass.SetBindGroup(0, uniformGroup, offsets);
        renderPass.SetBindGroup(1, captureBindings);
        renderPass.SetBindGroup(2, sceneBindings);
        renderPass.SetBindGroup(3, shadowBindings);
        uint vertices = (uint)(6 * surface.Grid * surface.Grid);
        renderPass.Draw(vertices);
        stats.Surfaces++;
        stats.Vertices += vertices;
        stats.LocalLights = localLights;
    }

    /// <summary>
    /// The prefiltered mip counts the packing is given, from the ambient environment's (null: the hemisphere) and the
    /// reflection environment's (null: none set): ONE cube is bound - the reflection environment when there is one - so
    /// under the environment ambient the water's own light is read from it too.
    /// </summary>
    /// <param name="ambient">The ambient environment's mip count, or null.</param>
    /// <param name="reflection">The reflection environment's mip count, or null.</param>
    /// <returns>The counts for the packing.</returns>
    internal static (int? Ambient, int? Reflection) EnvironmentLevels(int? ambient, int? reflection) => (ambient.HasValue ? reflection ?? ambient : null, reflection);

    /// <summary>
    /// The uniforms of one surface's draw, and how many local lights it highlights. <paramref name="environment" /> is the
    /// bound cube's prefiltered mip count under the environment ambient (null: the hemispheric ambient);
    /// <paramref name="reflection" /> the reflection environment's (null: none set); <paramref name="mask" /> the surface's
    /// mask threshold as the shader uses it (null: no mask).
    /// </summary>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting.</param>
    /// <param name="environment">The environment's mip count, or null.</param>
    /// <param name="reflection">The reflection environment's mip count, or null.</param>
    /// <param name="mask">The mask threshold, or null.</param>
    /// <param name="surface">The surface.</param>
    /// <param name="time">The time.</param>
    /// <param name="sun">The sun's shadow numbers, or null.</param>
    /// <param name="format">The target's colour format.</param>
    /// <param name="width">The target's width.</param>
    /// <param name="height">The target's height.</param>
    /// <param name="localLights">Receives the local lights highlighted.</param>
    /// <returns>The uniforms.</returns>
    internal static WaterUniforms PackUniforms(Camera camera, SceneLighting lighting, int? environment, int? reflection, float? mask, WaterSurface surface, double time, SunShadowNumbers? sun, TextureFormat format, int width, int height, out int localLights)
    {
        float aspect = height == 0 ? 1f : width / (float)height;
        PbrFrameUniforms pbr = PbrData.CreateFrame(camera, lighting, aspect);
        Matrix4x4 viewProjection = pbr.ViewProjection;
        WaterLook look = surface.Look ?? new WaterLook();
        Span<int> chosen = stackalloc int[SceneLighting.MaxLocalLights];
        Span<float> importance = stackalloc float[SceneLighting.MaxLocalLights];
        int chosenCount = look.LocalLightHighlights ? LocalLightShading.Select(lighting.LocalLights, camera.Position, CullVolume.FromViewProjection(viewProjection), chosen, importance) : 0;
        PbrData.SetLocalLights(ref pbr, lighting.LocalLights, chosen[..chosenCount], ReadOnlySpan<int>.Empty, ReadOnlySpan<float>.Empty);
        Matrix4x4.Invert(viewProjection, out Matrix4x4 inverse);
        WaterUniforms u = default;
        u.ViewProjection = viewProjection;
        u.InverseViewProjection = inverse;
        u.Camera = new Vector4(camera.Position, lighting.Exposure);
        float w = Math.Max(width, 1);
        float h = Math.Max(height, 1);
        u.Viewport = new Vector4(w, h, 1f / w, 1f / h);
        if (PbrData.KeyLightShades(lighting))
        {
            u.KeyDirection = new Vector4(Vector3.Normalize(lighting.LightDirection), 1f);
            u.KeyColor = pbr.Lights[1];
        }

        u.Environment = environment.HasValue
            ? new Vector4(1f, lighting.EnvironmentIntensity, Math.Max(environment.Value - 1, 0), lighting.EnvironmentRotation)
            : new Vector4(0f, 0f, 0f, lighting.EnvironmentRotation);
        u.AmbientSky = pbr.AmbientSky;
        u.AmbientGround = pbr.AmbientGround;
        u.AmbientUp = new Vector4(pbr.AmbientUp.X, pbr.AmbientUp.Y, pbr.AmbientUp.Z, 0f);
        u.Surface = new Vector4(surface.Center, surface.Rotation);
        u.Extent = new Vector4(surface.Size.X, surface.Size.Y, Math.Max(surface.Grid, 1), surface.GridCell);
        if (surface.Field != null)
        {
            u.Field = new Vector4(1f, surface.Field.HeightScale, surface.Field.Displace ? 1f : 0f, 0f);
            u.FieldExtent = new Vector4(surface.Field.Size, 0f, 0f);
        }
        else
        {
            u.FieldExtent = new Vector4(surface.Size, 0f, 0f);
        }

        u.Absorption = new Vector4(look.Absorption, look.Turbidity);
        u.Scattering = new Vector4(look.ScatteringColor, look.Refraction);
        u.Look = new Vector4(look.Reflectivity, look.Roughness, look.SunGlint, look.SoftShore);

        // A flow that is not finite does not flow.
        Vector2 flow = float.IsFinite(surface.Flow.X) && float.IsFinite(surface.Flow.Y) ? surface.Flow : Vector2.Zero;
        u.Flow = new Vector4(flow.X, flow.Y, 0f, 0f);
        uint cellX = 0;
        uint cellY = 0;
        WaterCaustics caustics = look.Caustics;
        if (caustics != null)
        {
            u.Caustics = new Vector4(MathF.Max(caustics.Strength, 0f), caustics.Scale, caustics.Focus, caustics.DepthFade);
            (float a, float b) = WaterMath.CausticPhases(time, caustics.Speed);
            CausticFlowOffset moved = WaterMath.CausticFlow(flow, caustics.Scale, time);
            u.CausticPhase = new Vector4(a, b, moved.Shifts.X, moved.Shifts.Y);
            u.Flow.Z = moved.Fraction.X;
            u.Flow.W = moved.Fraction.Y;
            cellX = unchecked((uint)moved.CellX);
            cellY = unchecked((uint)moved.CellY);
        }

        WaterDetail detail = surface.Detail ?? new WaterDetail { Strength = 0f };
        Vector4[] detailWaves = WaterMath.DetailWaves(detail.Strength, detail.Wavelength, detail.Seed);
        for (int index = 0; index < WaterMath.DetailWaveCount; index++) u.DetailWaves[index] = detailWaves[index];
        u.DetailPhase = WaterMath.DetailPhasesFlowing(detailWaves, detail.Speed, flow, time);
        WaterSheen sheen = look.Sheen ?? new WaterSheen();
        u.Sheen = new Vector4(MathF.Max(sheen.Strength, 0f), sheen.Scale, sheen.SlopeGain, sheen.HeightGain);
        (float drift, float band) = WaterMath.SheenPhasesFlowing(time, sheen.Drift, WaterMath.SheenFlowRate(flow, sheen.Scale));
        u.SheenPhase = new Vector4(drift, band, 0f, 0f);
        bool shadowed = look.ReceivesShadows && sun.HasValue;
        u.Switches = new UInt4(look.ScreenReflections ? 1u : 0u, look.LocalLightHighlights ? 1u : 0u, shadowed ? 1u : 0u, PbrData.NeedsShaderEncoding(format) ? 1u : 0u);
        int waveCount = 0;
        if (surface.OpenWaves != null)
        {
            Span<GerstnerWaveRecord> records = stackalloc GerstnerWaveRecord[OpenWaterWaves.MaxWaves];
            waveCount = surface.OpenWaves.WriteRecords(time, records);
            for (int index = 0; index < waveCount; index++)
            {
                u.Waves[index * 2] = records[index].Direction;
                u.Waves[(index * 2) + 1] = records[index].Motion;
            }
        }

        localLights = (int)pbr.Local.X;
        u.LocalLights = pbr.LocalLights;
        uint sunGrid = 0;
        uint cascades = 0;
        if (shadowed)
        {
            SunShadowNumbers numbers = sun.Value;
            sunGrid = (uint)Math.Clamp(numbers.Softness, 1, 5);
            u.SunMatrix = numbers.Matrix;
            u.SunShadow = new Vector4(Math.Clamp(numbers.Strength, 0f, 1f), numbers.Texel, numbers.DepthBias, numbers.NormalOffset);
            SunShadowCascades sunCascades = numbers.Cascades;
            if (sunCascades != null && sunCascades.Count > 1)
            {
                cascades = (uint)Math.Min(sunCascades.Count, 4);
                u.SunView = new Vector4(sunCascades.ViewAxis, sunCascades.Blend);
                u.SunSplits = Vector(sunCascades.Splits);
                u.SunBiases = Vector(sunCascades.DepthBiases);
                u.SunOffsets = Vector(sunCascades.NormalOffsets);
                for (int index = 0; index < 4 && index < sunCascades.Matrices.Count; index++) u.SunCascadeMatrices[index] = sunCascades.Matrices[index];
            }
        }

        u.Counts = new UInt4((uint)waveCount, (uint)localLights, sunGrid, detail.Seed);
        u.Extra = new UInt4(cascades, cellX, cellY, 0);
        if (mask.HasValue) u.Mask = new Vector4(1f, mask.Value, 0f, 0f);
        if (reflection.HasValue) u.Reflection = new Vector4(1f, lighting.EnvironmentIntensity, Math.Max(reflection.Value - 1, 0), lighting.EnvironmentRotation);
        return u;
    }

    private static Vector4 Vector(IReadOnlyList<float> values) =>
        new Vector4(values.Count > 0 ? values[0] : 0f, values.Count > 1 ? values[1] : 0f, values.Count > 2 ? values[2] : 0f, values.Count > 3 ? values[3] : 0f);

    private protected override void ReleaseNative()
    {
        foreach ((EnvironmentMap _, GpuTexture _, GpuTexture _, GpuBindGroup group) in sceneGroups) group.Dispose();
        sceneGroups.Clear();
        foreach (KeptShadowGroup kept in shadowGroups) kept.Release();
        shadowGroups.Clear();
        captureGroup?.Dispose();
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        capture.Release();
        uniformGroup.Dispose();
        uniforms.Dispose();
        placeholderSun.Dispose();
        placeholderField.Dispose();
        placeholderCube.Dispose();
        placeholderCubeTexture.Dispose();
        comparisonSampler.Dispose();
        linearSampler.Dispose();
        cascadedShadowLayout.Dispose();
        shadowLayout.Dispose();
        maskedSceneLayout.Dispose();
        sceneLayout.Dispose();
        captureLayout.Dispose();
        uniformLayout.Dispose();
        cascadedShader?.Dispose();
        shader.Dispose();
    }

    private GpuBindGroup CreateUniformGroup() =>
        Context.CreateBindGroup(uniformLayout, "water uniforms", BindingEntry.ForBuffer(0, uniforms, 0, WaterMath.UniformSize));

    private void StartFrame(long id)
    {
        if (frameId == id) return;
        frameId = id;
        slot = 0;
        stats = default;
    }

    private GpuRenderPipeline Pipeline(TargetFormats formats, bool masked, bool cascaded)
    {
        if (pipelines.TryGetValue((formats, masked, cascaded), out GpuRenderPipeline pipeline)) return pipeline;
        if (cascaded && cascadedShader == null) cascadedShader = Context.CreateShader(WaterShaders.SurfaceCascaded, "water surface cascaded");
        RenderPipelineBuilder builder = Context.CreateRenderPipeline(cascaded ? cascadedShader : shader)
            .WithLabel("water surface " + formats + (masked ? " masked" : string.Empty) + (cascaded ? " cascaded" : string.Empty))
            .WithColorTarget(formats.Color)
            .WithBindGroupLayouts(uniformLayout, captureLayout, masked ? maskedSceneLayout : sceneLayout, cascaded ? cascadedShadowLayout : shadowLayout)
            .WithSampleCount(formats.SampleCount);
        if (masked) builder.WithFragmentEntry("fs_masked");

        // The water hides what lies under it and is hidden by what is above it; it writes its depth, so things drawn
        // after it sort against it.
        if (formats.HasDepth) builder.WithDepth(formats.Depth, DepthPreset.ReadWriteLessEqual);
        pipeline = builder.Build();
        pipelines[(formats, masked, cascaded)] = pipeline;
        return pipeline;
    }

    private GpuBindGroup CaptureGroup()
    {
        if (captureGroup != null && captureGeneration == capture.Generation) return captureGroup;
        captureGroup?.Dispose();
        captureGroup = Context.CreateBindGroup(
            captureLayout,
            "water capture",
            BindingEntry.ForTexture(0, capture.Color),
            BindingEntry.ForTexture(1, capture.Depth),
            BindingEntry.ForSampler(2, linearSampler));
        captureGeneration = capture.Generation;
        return captureGroup;
    }

    private GpuBindGroup SceneGroup(EnvironmentMap environment, GpuTexture field, GpuTexture mask)
    {
        for (int index = sceneGroups.Count - 1; index >= 0; index--)
        {
            (EnvironmentMap e, GpuTexture f, GpuTexture m, GpuBindGroup group) = sceneGroups[index];
            if ((e != null && e.IsDisposed) || (f != null && f.IsDisposed) || (m != null && m.IsDisposed))
            {
                group.Dispose();
                sceneGroups.RemoveAt(index);
            }
            else if (ReferenceEquals(e, environment) && ReferenceEquals(f, field) && ReferenceEquals(m, mask))
            {
                return group;
            }
        }

        GpuTexture cube = environment?.Prefiltered ?? placeholderCube;
        GpuTexture fieldTexture = field ?? placeholderField;
        field?.ThrowIfDisposed();
        mask?.ThrowIfDisposed();
        GpuBindGroup made = mask == null
            ? Context.CreateBindGroup(sceneLayout, "water scene", BindingEntry.ForTexture(0, cube), BindingEntry.ForTexture(1, fieldTexture))
            : Context.CreateBindGroup(maskedSceneLayout, "water scene masked", BindingEntry.ForTexture(0, cube), BindingEntry.ForTexture(1, fieldTexture), BindingEntry.ForTexture(2, mask));
        if (sceneGroups.Count >= KeptGroups)
        {
            sceneGroups[0].Group.Dispose();
            sceneGroups.RemoveAt(0);
        }

        sceneGroups.Add((environment, field, mask, made));
        return made;
    }

    /// <summary>
    /// The sun's group: with <paramref name="cascaded" /> the map's 2D-array view of every layer; else the ONE layer that
    /// <paramref name="sun" /> (the map's 2D view, or the placeholder) shows, bound as an array of one layer.
    /// </summary>
    private GpuBindGroup ShadowGroup(GpuTexture sun, bool cascaded)
    {
        GpuTexture view = sun ?? placeholderSun;
        for (int index = shadowGroups.Count - 1; index >= 0; index--)
        {
            KeptShadowGroup kept = shadowGroups[index];
            if (kept.Sun.IsDisposed)
            {
                kept.Release();
                shadowGroups.RemoveAt(index);
            }
            else if (ReferenceEquals(kept.Sun, view) && kept.Cascaded == cascaded)
            {
                return kept.Group;
            }
        }

        GpuTexture layer = cascaded ? null : view.CreateArrayView(view.ViewLayer, 1, "water sun shadow");
        GpuBindGroup made = Context.CreateBindGroup(
            cascaded ? cascadedShadowLayout : shadowLayout,
            cascaded ? "water sun cascades" : "water sun shadow",
            BindingEntry.ForTexture(0, layer ?? view),
            BindingEntry.ForSampler(1, comparisonSampler));
        if (shadowGroups.Count >= KeptGroups)
        {
            shadowGroups[0].Release();
            shadowGroups.RemoveAt(0);
        }

        shadowGroups.Add(new KeptShadowGroup(view, cascaded, layer, made));
        return made;
    }

    /// <summary>
    /// The entries of the sun's group, the same for one map and for cascades: the map as a 2D ARRAY of depth layers, and the
    /// comparison sampler. One map is an array of one layer, never a plain 2D depth texture (the shader's sun map says why).
    /// </summary>
    /// <returns>The entries.</returns>
    internal static BindingLayoutEntry[] SunLayoutEntries() => new[]
    {
        BindingLayoutEntry.Texture(0, ShaderStage.Fragment, TextureSampleType.Depth, TextureViewDimension.Dimension2DArray),
        BindingLayoutEntry.Sampler(1, ShaderStage.Fragment, SamplerBindingType.Comparison),
    };

    /// <summary>A shadow bind group kept with what it binds: the map's view it was asked for, and the array view of one layer made for it (null with cascades).</summary>
    private readonly record struct KeptShadowGroup(GpuTexture Sun, bool Cascaded, GpuTexture Layer, GpuBindGroup Group)
    {
        public void Release()
        {
            Group.Dispose();
            Layer?.Dispose();
        }
    }
}
