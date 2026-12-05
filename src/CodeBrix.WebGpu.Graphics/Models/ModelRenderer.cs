using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// Draws <see cref="ModelInstance" />s. <see cref="Begin" /> with a camera and lighting, <see cref="Draw" /> any number
/// of instances (of any models), then <see cref="End" />: instances of the same model are batched, so each primitive
/// becomes ONE instanced draw for all of them. Opaque and alpha-tested primitives draw first, blended ones after
/// (depth read-only, sorted back to front). Per-frame drawing allocates nothing once the renderer has seen the models
/// (a pair with shadows makes a few small objects for its shadow passes).
/// </summary>
/// <remarks>
/// <para>
/// THE FINISHING STEP IN TWO HALVES: <see cref="End" /> is <see cref="EndOpaque" /> (the opaque and alpha-tested parts
/// of everything queued) then <see cref="EndBlended()" /> (the blended parts, back to front). Call the two yourself to
/// draw something between them - the skybox, so that blended parts with only sky behind them blend over the sky
/// instead of being covered by it: <c>Begin</c>, <c>Draw</c>..., <c>EndOpaque()</c>, the skybox, <c>EndBlended()</c>.
/// One model may mix opaque and blended parts.
/// </para>
/// <para>
/// PER INSTANCE: <see cref="ModelInstance.Tint" />, <see cref="ModelInstance.Alpha" /> (below 1 the whole instance
/// draws with the blended parts) and <see cref="ModelInstance.EmissiveStrength" />; <see cref="ModelInstance.SetNodeVisible" />
/// hides single nodes. Plain instances of a model stay one draw per primitive; an instance with a hidden node or alpha
/// below 1 leaves the shared draw only for the parts concerned.
/// </para>
/// <para>
/// TWO OPTIONS MATCH THE WEBPLATFORM RENDERER (both off by default, which keeps this renderer's established picture):
/// <see cref="SortBlendedByCurrentPose" /> sorts blended parts of animated models where they are NOW, and
/// <see cref="TwoPassDoubleSided" /> draws a blended double-sided part twice, back faces then front faces. Set both to
/// true (and finish with EndOpaque / skybox / EndBlended) to draw as the WebPlatform graphics crate does.
/// </para>
/// <para>
/// Shading is glTF 2.0 metallic-roughness (Lambert diffuse, GGX, height-correlated Smith, Schlick Fresnel): base
/// colour factor and texture (sRGB), metallic-roughness texture (B = metal, G = rough) and factors, normal map with
/// scale (tangents from the file or generated at load; screen-space derivatives otherwise), occlusion with strength,
/// emissive factor, strength and texture, vertex colours, KHR_texture_transform and the texture-coordinate set per
/// texture, KHR_materials_unlit, alpha modes OPAQUE, MASK (cutoff) and BLEND (sorted back to front per instance and
/// primitive, depth writes off), doubleSided (back faces shade with flipped normals). KHR_materials_ior and
/// KHR_materials_specular set the dielectric reflectance (factors only), KHR_materials_clearcoat adds an approximate
/// coat lobe on the geometric normal, KHR_materials_transmission is not rendered (the surface draws as an opaque
/// dielectric). Skinned primitives are skinned on the GPU from each instance's joint palette
/// (<see cref="ModelInstance.GetJointPalette" />); morph targets use each instance's weights
/// (<see cref="ModelInstance.GetMorphWeights" />). Mirroring node or instance transforms (negative determinant) draw
/// with clockwise front faces, as glTF requires (a skinned primitive follows its instance's World). Lighting comes from <see cref="SceneLighting" />: up to
/// <see cref="SceneLighting.MaxDirectionalLights" /> directional lights, an exposure and an ambient term: image-based
/// lighting from <see cref="SceneLighting.Environment" /> (the context's procedural
/// <see cref="GraphicsContext.DefaultEnvironment" /> sky when none is set; diffuse irradiance, GGX-prefiltered
/// reflections, split-sum BRDF LUT, multiple-scattering energy compensation) or, with
/// <see cref="AmbientLighting.Hemisphere" />, a sky/ground colour gradient - and up to
/// <see cref="SceneLighting.MaxLocalLights" /> point lights and spotlights (<see cref="SceneLighting.LocalLights" />), the
/// ones that matter most to the view when there are more.
/// </para>
/// <para>
/// SHADOWS (off unless the lighting asks): the key light's (<see cref="SceneLighting.SunShadows" />, one map over a region
/// or 2 to 4 cascades) and those of up to <see cref="SceneLighting.MaxShadowedSpotlights" /> spotlights
/// (<see cref="SpotLight.CastsShadows" />). NOTHING CHANGES IN HOW THE RENDERER IS CALLED. The pair's first finishing call
/// (<see cref="EndOpaque" />, <see cref="EndBlended()" /> or <see cref="End" />) draws the shadow passes from the queued
/// instances - depth only, each culled against its own light's volume (when <see cref="FrustumCulling" /> is on), so a
/// caster outside the camera's view still casts - on a frame of the renderer's own, and SUBMITS it at once, before it
/// records the pair's own draws into the application's pass; the application's frame is submitted later, so its draws
/// read finished maps. Each pair with shadows has its own set of maps. Per instance:
/// <see cref="ModelInstance.CastsShadows" />, <see cref="ModelInstance.ReceivesShadows" />; blended parts, hidden nodes and
/// instances whose alpha is below 1 never cast; alpha-tested parts cast through their cut-out; casters are drawn in their
/// current skinned and morphed pose. A pair without shadows draws with shader variants that have no shadow code and makes
/// no shadow maps. Submit each frame before the next frame's first Begin.
/// </para>
/// <para>
/// FRUSTUM CULLING (<see cref="FrustumCulling" />, OFF by default - turn it on to match the WebPlatform renderer, where it
/// is on): an instance whose <see cref="Model.CullingBoundsMin" />..<see cref="Model.CullingBoundsMax" /> (its rest bounds
/// grown at load to hold every pose its clips reach), placed by its world matrix, lie entirely outside the camera's view
/// is left out - nothing of it is copied, uploaded or drawn. It was not visible, so the picture is the same; only the
/// counts change (<see cref="LastCulledInstanceCount" />, <see cref="ModelRenderStats.CulledInstances" />).
/// <see cref="ModelInstance.NeverCull" /> exempts one instance.
/// </para>
/// <para>
/// LEVEL OF DETAIL: <see cref="DrawLod" /> draws a <see cref="LodInstance" /> - several levels of one object, the one the
/// camera's distance calls for, with a dither cross-fade in a band at every switch and at the final cut-off (the same
/// per-pixel pattern at 1 and 4 samples; blended parts fade by alpha; shadows fade with the same pattern). Distances
/// scale by <see cref="LodDistanceScale" />; the object reports what it showed (<see cref="LodInstance.State" />), so the
/// application animates only that.
/// </para>
/// <para>
/// Colour output: shading happens in linear space. An sRGB target (<c>RGBA8UnormSrgb</c>, <c>BGRA8UnormSrgb</c>)
/// encodes in hardware; an 8- or 10-bit UNORM target (<c>RGBA8Unorm</c>, <c>BGRA8Unorm</c>, <c>RGB10A2Unorm</c>) gets
/// the same encoding from the shader, so both show the same picture; float targets receive linear values. Blending
/// on a UNORM target happens on encoded values (on an sRGB target in linear light).
/// </para>
/// <para>
/// GPU data: the renderer packs every drawn instance's world matrix, look, node matrices, joint palettes and morph
/// weights into storage buffers once per Begin/End pair (read in the vertex shader), so the device needs storage
/// buffers in the vertex stage (every Vulkan, Metal and Direct3D 12 device has them).
/// </para>
/// <para>Several Begin/End pairs may run in one <see cref="GraphicsFrame" />. Not thread-safe.</para>
/// </remarks>
public sealed class ModelRenderer : GraphicsResource
{
    private readonly PbrModelRenderPath path;
    private readonly Dictionary<Model, List<QueuedInstance>> buckets = new Dictionary<Model, List<QueuedInstance>>();
    private readonly List<Model> order = new List<Model>();
    private readonly Stack<List<QueuedInstance>> spareLists = new Stack<List<QueuedInstance>>();
    private float lodDistanceScale = 1f;
    private bool drawing;
    private bool prepared;
    private bool opaqueDone;
    private RenderPass beganPass;

    /// <summary>Creates a renderer.</summary>
    /// <param name="context">The context.</param>
    public ModelRenderer(GraphicsContext context)
        : base(context, "model renderer")
    {
        path = new PbrModelRenderPath(context);
    }

    /// <summary>The shading path (tests and the environment-lighting work reach its internals).</summary>
    internal PbrModelRenderPath Path => path;

    /// <summary>True between <see cref="Begin" /> and the end of the pair (<see cref="End" /> or <see cref="EndBlended()" />).</summary>
    public bool IsDrawing => drawing;

    /// <summary>How many draw calls the last Begin/End pair issued (both halves; a blended double-sided part drawn in two passes counts two).</summary>
    public int LastDrawCallCount => path.LastDrawCallCount;

    /// <summary>How many primitive instances the last Begin/End pair drew (both halves; a part drawn in two passes counts once).</summary>
    public int LastInstanceCount => path.LastInstanceCount;

    /// <summary>
    /// How many instances the last Begin/End pair culled (<see cref="FrustumCulling" />): queued with <see cref="Draw" />
    /// but entirely outside the camera's view, so not drawn. Reset by <see cref="Begin" />, counted at the pair's first
    /// finishing call.
    /// </summary>
    public int LastCulledInstanceCount => path.LastCulledInstanceCount;

    /// <summary>
    /// How many local lights (<see cref="SceneLighting.LocalLights" />) the last <see cref="Begin" /> chose to shade: at
    /// most <see cref="SceneLighting.MaxLocalLights" />, those that matter most to its camera among the lights whose reach
    /// gets into its view. The frame's figure is <see cref="ModelRenderStats.LocalLights" />.
    /// </summary>
    public int LastLocalLightCount => path.LastLocalLightCount;

    /// <summary>
    /// How many draw calls the last Begin/End pair issued in its shadow passes (0 without shadows). Reset by
    /// <see cref="Begin" />, counted at the pair's first finishing call. The frame's figures are
    /// <see cref="ModelRenderStats.ShadowPasses" /> and <see cref="ModelRenderStats.ShadowDrawCalls" />.
    /// </summary>
    public int LastShadowDrawCallCount => path.LastShadowDrawCallCount;

    /// <summary>
    /// How many spotlights cast shadows in the last <see cref="Begin" /> (each drawn into a layer of the spotlights' shadow
    /// map): at most <see cref="SceneLighting.MaxShadowedSpotlights" />. The frame's figure is
    /// <see cref="ModelRenderStats.ShadowedSpotlights" />.
    /// </summary>
    public int LastShadowedSpotlightCount => path.LastShadowedSpotlightCount;

    /// <summary>
    /// The sun's shadow map of the pair being finished, for receivers of the application's own: set from the pair's first
    /// finishing call (which draws the shadow passes) until the next <see cref="Begin" />, when the pair has the sun's
    /// shadow (<see cref="SceneLighting.SunShadows" /> on, a lit key light) and drew something; null otherwise. With cascades
    /// it is the last cascade's layer and numbers (that cascade covers the whole view out to the reach), with every
    /// cascade's numbers in <see cref="SunShadowMap.Cascades" />. Valid until the renderer's next shadow passes overwrite the
    /// map; use it in the same frame.
    /// </summary>
    public SunShadowMap SunShadowMap => path.SunShadowMap;

    /// <summary>
    /// False (default): every visible instance queued with <see cref="Draw" /> is drawn, the behaviour this renderer has
    /// always had. True: an instance whose model's culling bounds (<see cref="Model.CullingBoundsMin" />..
    /// <see cref="Model.CullingBoundsMax" />), placed by its world matrix, lie entirely outside the camera's view - behind
    /// it, beyond <see cref="Camera.FarPlane" />, off to a side - is left out: its pose is not copied, nothing of it is
    /// uploaded or drawn, and it is counted (<see cref="LastCulledInstanceCount" />,
    /// <see cref="ModelRenderStats.CulledInstances" />). The picture is the same either way; turn it on to match the
    /// WebPlatform renderer, where it is on by default. <see cref="ModelInstance.NeverCull" /> exempts an instance (a pose
    /// set by hand beyond the model's clips, a vertex an application shader moves). Read at the pair's first finishing
    /// call.
    /// </summary>
    public bool FrustumCulling { get; set; }

    /// <summary>
    /// The camera's view the current pair culls against (<see cref="CullVolume.FromCamera" /> of Begin's camera on the
    /// pass's target), between <see cref="Begin" /> and the end of the pair; null otherwise. It is the renderer's own
    /// object, updated in place at every Begin: use it during the pair (<c>volume.IntersectsTransformedBox(min, max,
    /// world)</c>), or make your own with <see cref="CullVolume.FromCamera" /> to keep one.
    /// </summary>
    public CullVolume ViewVolume => drawing ? path.ViewVolume : null;

    /// <summary>
    /// The draw calls and instances of the current frame (the frame of the last <see cref="Begin" />), summed over all its
    /// Begin/End pairs and split into the opaque and blended halves. Read it after the frame's last pair.
    /// </summary>
    public ModelRenderStats FrameStats => path.FrameStats;

    /// <summary>
    /// False (default): a part whose material is both blended and double-sided is ONE draw of both faces in triangle
    /// order, the picture this renderer has always drawn. True: such a part is drawn twice at its place in the
    /// back-to-front order - first only its back faces, then only its front faces - so its far side blends under its
    /// near side (exact for convex shapes such as a glass ball or a bottle). Set it to true to match the WebPlatform
    /// renderer, where it is on by default. Read when the draws are worked out (the pair's first finishing call).
    /// </summary>
    public bool TwoPassDoubleSided { get; set; }

    /// <summary>
    /// False (default): blended parts are sorted by the centre of their rest-pose, default-weight bounds moved by their
    /// node, the picture this renderer has always drawn. True: by where each part is NOW - its centre moved by the
    /// instance's current morph weights and, for a skinned part, by the average of its skin's current joint matrices - so
    /// the translucent parts of an animated model keep the right order as it moves. Set it to true to match the
    /// WebPlatform renderer, which always sorts this way. It is a key per part and instance, not a per-triangle sort:
    /// interpenetrating translucent parts can still sort wrongly. Read when the draws are worked out.
    /// </summary>
    public bool SortBlendedByCurrentPose { get; set; }

    /// <summary>Starts drawing into a pass.</summary>
    /// <param name="renderPass">The pass (depth testing happens when its target has a depth view).</param>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting, or null for the defaults.</param>
    /// <exception cref="InvalidOperationException">The renderer is already drawing.</exception>
    public void Begin(RenderPass renderPass, Camera camera, SceneLighting lighting = null)
    {
        ArgumentNullException.ThrowIfNull(renderPass);
        ArgumentNullException.ThrowIfNull(camera);
        ThrowIfDisposed();
        if (drawing) throw new InvalidOperationException("Begin was called twice without End.");
        path.Begin(renderPass, camera, lighting);
        beganPass = renderPass;
        drawing = true;
        prepared = false;
        opaqueDone = false;
    }

    /// <summary>
    /// Queues an instance (skipped when <see cref="ModelInstance.Visible" /> is false or its <see cref="ModelInstance.Alpha" />
    /// is 0 or less). Its world matrix, pose and look are read at the pair's first finishing call - where, with
    /// <see cref="FrustumCulling" /> on, an instance entirely outside the view is culled.
    /// </summary>
    /// <param name="instance">The instance.</param>
    /// <exception cref="ObjectDisposedException">The instance's model has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The renderer is not drawing, <see cref="EndOpaque" /> was already called (queue every instance first), or the
    /// instance has an open pose edit (<see cref="ModelInstance.BeginPoseEdit" />).
    /// </exception>
    public void Draw(ModelInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ThrowIfNotDrawing();
        if (prepared) throw new InvalidOperationException("Draw was called after EndOpaque; queue every instance before EndOpaque, or Begin a new pair after EndBlended.");
        Queue(instance, default, false, 0);
    }

    /// <summary>
    /// The multiplier of every level-of-detail distance (default 1): above 1 keeps the detailed levels out to further
    /// distances (higher quality), below 1 switches to the simpler ones sooner (faster). It scales the switching
    /// distances, the fade bands with them, and the final cut-offs. A value that is not a positive number is taken as 1.
    /// Read at the next <see cref="DrawLod" /> / <see cref="SelectLod" />.
    /// </summary>
    public float LodDistanceScale
    {
        get => lodDistanceScale;
        set => lodDistanceScale = float.IsFinite(value) && value > 0f ? value : 1f;
    }

    /// <summary>
    /// Chooses a level-of-detail object's levels for this pair's camera WITHOUT drawing it, and returns what it will show
    /// (<see cref="LodInstance.State" />): culled first (with <see cref="FrustumCulling" /> on and the object's bounds
    /// outside the camera's view and every shadow map's volume: <see cref="LodStateKind.Culled" />, no distance
    /// measured), then by distance. Use it between <see cref="Begin" /> and <see cref="DrawLod" /> to advance the
    /// animation of exactly the levels about to be drawn (<see cref="LodInstance.GetShownLevels" />); DrawLod chooses
    /// again and finds the same.
    /// </summary>
    /// <param name="lod">The object.</param>
    /// <returns>The state.</returns>
    /// <exception cref="InvalidOperationException">The renderer is not drawing, or <see cref="EndOpaque" /> was already called.</exception>
    public LodState SelectLod(LodInstance lod)
    {
        ArgumentNullException.ThrowIfNull(lod);
        ThrowIfNotDrawing();
        if (prepared) throw new InvalidOperationException("SelectLod was called after EndOpaque; queue every instance before EndOpaque, or Begin a new pair after EndBlended.");
        Matrix4x4 world = lod.World;
        if (LodInstance.LodCulled(path.ViewVolume, path.ShadowVolumes, FrustumCulling, lod.NeverCull, lod.Bounds, world))
        {
            lod.MarkCulled();
            return LodState.Culled;
        }

        return lod.Select(path.CameraPosition, lodDistanceScale);
    }

    /// <summary>
    /// Queues a level-of-detail object: chooses its levels as <see cref="SelectLod" /> does, then queues the instances of
    /// the shown level(s), each at <c>instance.World * lod.World</c> - in a fade band both levels, the one going out and
    /// the one coming in with complementary dither patterns (blended parts fade by alpha); at the final cut-off the last
    /// level alone, fading out. Every queued instance then goes through <see cref="Draw" />'s own rules (its visibility,
    /// alpha, its own culling, shadows: a fading level casts through the same pattern). Counted in
    /// <see cref="ModelRenderStats.CulledLods" /> and <see cref="ModelRenderStats.FadingLods" />. The first fade of an
    /// object compiles its dithered shader variant.
    /// </summary>
    /// <param name="lod">The object.</param>
    /// <returns>The state, also kept as <see cref="LodInstance.State" />.</returns>
    /// <exception cref="InvalidOperationException">
    /// The renderer is not drawing, <see cref="EndOpaque" /> was already called, or a level instance has an open pose edit.
    /// </exception>
    /// <exception cref="ObjectDisposedException">A level instance's model has been disposed.</exception>
    public LodState DrawLod(LodInstance lod)
    {
        LodState state = SelectLod(lod);
        path.CountLod(state);
        (int first, uint firstCode, int second, uint secondCode) = state.Draws();
        Matrix4x4 world = lod.World;
        QueueLevel(lod, first, world, firstCode);
        QueueLevel(lod, second, world, secondCode);
        return state;
    }

    /// <summary>
    /// Records ALL the queued instances' draws into the pass: <see cref="EndOpaque" /> then <see cref="EndBlended()" />
    /// (only the blended half when EndOpaque was already called). The pair ends either way.
    /// </summary>
    /// <exception cref="InvalidOperationException">The renderer is not drawing.</exception>
    public void End()
    {
        ThrowIfNotDrawing();
        try
        {
            PrepareQueued();
            if (!opaqueDone) path.RecordOpaque(beganPass);
            opaqueDone = true;
            path.RecordBlended(beganPass);
        }
        finally
        {
            FinishPair();
        }
    }

    /// <summary>
    /// The first half of <see cref="End" />: works out the queued instances' draws, uploads them and records the draws
    /// of their OPAQUE and alpha-tested parts into the pass. The pair stays open: no more <see cref="Draw" /> calls; draw
    /// the skybox (or anything else that belongs between the halves), then call <see cref="EndBlended()" />.
    /// </summary>
    /// <exception cref="InvalidOperationException">The renderer is not drawing, or EndOpaque was already called in this pair.</exception>
    public void EndOpaque()
    {
        ThrowIfNotDrawing();
        if (opaqueDone) throw new InvalidOperationException("EndOpaque was called twice in one Begin/End pair; call EndBlended to finish the pair.");
        try
        {
            PrepareQueued();
            path.RecordOpaque(beganPass);
            opaqueDone = true;
        }
        catch
        {
            FinishPair();
            throw;
        }
    }

    /// <summary>
    /// The second half of <see cref="End" />: records the draws of the BLENDED parts of everything queued (and every
    /// part of an instance whose alpha is below 1), back to front, into the pass Begin was given, and ends the pair.
    /// Without an <see cref="EndOpaque" /> before it, the opaque parts are NOT drawn (the pair draws only its blended
    /// parts).
    /// </summary>
    /// <exception cref="InvalidOperationException">The renderer is not drawing.</exception>
    public void EndBlended()
    {
        ThrowIfNotDrawing();
        EndBlended(beganPass);
    }

    /// <summary>
    /// <see cref="EndBlended()" /> into a LATER pass of the same frame on the same target: end the first pass after
    /// <see cref="EndOpaque" /> (and the skybox), do work outside any pass, then begin a pass on the same target that
    /// LOADS colour and depth and finish the pair there. Only the frame is checked; the target must be the same (same
    /// formats and size: the pair's camera aspect ratio is the first pass's).
    /// </summary>
    /// <param name="renderPass">The pass to record the blended parts into.</param>
    /// <exception cref="InvalidOperationException">The renderer is not drawing, or the pass belongs to another frame than Begin's (the pair stays open).</exception>
    public void EndBlended(RenderPass renderPass)
    {
        ArgumentNullException.ThrowIfNull(renderPass);
        ThrowIfNotDrawing();
        if (renderPass.Frame.Id != beganPass.Frame.Id)
        {
            throw new InvalidOperationException("EndBlended was given a pass of another frame than Begin; end the renderer with a pass of the frame it began in (the same pass, or a later one on the same target).");
        }

        try
        {
            PrepareQueued();
            path.RecordBlended(renderPass);
        }
        finally
        {
            FinishPair();
        }
    }

    /// <summary>Drops the GPU state the renderer keeps for a model (its materials, texture transforms and overrides); call after disposing a model you will not draw again.</summary>
    /// <param name="model">The model.</param>
    public void Forget(Model model)
    {
        ArgumentNullException.ThrowIfNull(model);
        path.Forget(model);
    }

    /// <summary>
    /// Sets the texture-coordinate transform of one texture slot of a model's material IN PLACE, for animated textures -
    /// a river's water scrolling and turning, a conveyor belt, a flickering sign. The transform takes the slot's texture
    /// coordinates to the ones sampled, as <see cref="ModelTextureSlot.Transform" /> holds the file's
    /// KHR_texture_transform, and REPLACES it (compose with it yourself to keep it: <c>slot.Transform * scroll</c>; pass
    /// <c>slot.Transform</c> to restore it).
    /// </summary>
    /// <remarks>
    /// What changes is THIS renderer's copy of the material (the <see cref="Model" /> is not changed): every instance of
    /// that model drawn by this renderer shows the change; another model, even one loaded from the same file, is not
    /// changed, nor is the model in another renderer. <see cref="Forget" /> drops the change with the rest of the
    /// model's state. ONE VALUE PER FRAME: the transform is written into the material's uniform buffer, which the GPU
    /// reads when the frame is submitted - set it once per frame, before the frame's first Begin. Callable before the
    /// model is first drawn (the model's materials are then fixed, as after a draw).
    /// </remarks>
    /// <param name="model">The model.</param>
    /// <param name="material">The material's index in <see cref="Model.Materials" />, or -1 for <see cref="Model.DefaultMaterial" />.</param>
    /// <param name="kind">The slot; it must HAVE a texture.</param>
    /// <param name="transform">The transform (<c>Vector2.Transform(uv, transform)</c>), finite.</param>
    /// <exception cref="ArgumentOutOfRangeException">The material index is out of range, or the kind is not a slot.</exception>
    /// <exception cref="ArgumentException">The transform is not finite.</exception>
    /// <exception cref="InvalidOperationException">The slot has no texture.</exception>
    public void SetMaterialTextureTransform(Model model, int material, ModelTextureKind kind, Matrix3x2 transform)
    {
        ArgumentNullException.ThrowIfNull(model);
        ThrowIfDisposed();
        model.ThrowIfDisposed();
        if (!float.IsFinite(transform.M11) || !float.IsFinite(transform.M12) || !float.IsFinite(transform.M21) || !float.IsFinite(transform.M22) || !float.IsFinite(transform.M31) || !float.IsFinite(transform.M32))
        {
            throw new ArgumentException("SetMaterialTextureTransform was given a transform that is not finite (" + transform + "); pass a transform of finite numbers, for example Matrix3x2.CreateTranslation(time * speed, 0).", nameof(transform));
        }

        CheckTextureSlot(model, material, kind, nameof(SetMaterialTextureTransform));
        path.SetTextureTransform(model, material, kind, transform);
    }

    /// <summary>
    /// Makes one texture slot of a model's material sample <paramref name="texture" /> instead of the model's own
    /// texture, or the model's own again with null - for flipbooks: pass an <see cref="AnimatedTexture" />'s
    /// <see cref="AnimatedTexture.GetFrameTexture(TimeSpan)" /> every frame. The slot keeps its sampler,
    /// texture-coordinate set and transform. The renderer keeps a material bind group per combination of textures it was
    /// given for the material (the last thirty-two, enough for the frames of a flipbook: going round the frames makes no
    /// new groups).
    /// </summary>
    /// <remarks>
    /// The material is identified as for <see cref="SetMaterialTextureTransform" />: the model and the material's index,
    /// in this renderer; every instance of the model shows the texture, and the <see cref="Model" /> itself is not
    /// changed. ONE TEXTURE PER FRAME: the texture is bound when the material's draws are recorded; set it once per
    /// frame, before the frame's first Begin, and keep the texture alive and its pixels unchanged until the frame is
    /// submitted. Only for a slot that HAS a texture: whether a slot has a texture can decide the shader (a normal map),
    /// so it is not changed here. Use a filterable colour texture - sRGB for the base colour and emissive slots, linear
    /// for the others, as for <see cref="Model.SetMaterialTexture" />.
    /// </remarks>
    /// <param name="model">The model.</param>
    /// <param name="material">The material's index in <see cref="Model.Materials" />, or -1 for <see cref="Model.DefaultMaterial" />.</param>
    /// <param name="kind">The slot; it must HAVE a texture.</param>
    /// <param name="texture">A single-sampled 2D texture of one layer (or a layer view) with <see cref="TextureUsage.TextureBinding" /> and a filterable colour format, or null for the model's own texture.</param>
    /// <exception cref="ArgumentOutOfRangeException">The material index is out of range, or the kind is not a slot.</exception>
    /// <exception cref="ArgumentException">The texture cannot be sampled by a material.</exception>
    /// <exception cref="InvalidOperationException">The slot has no texture.</exception>
    public void SetMaterialTextureOverride(Model model, int material, ModelTextureKind kind, GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(model);
        ThrowIfDisposed();
        model.ThrowIfDisposed();
        if (texture != null) CheckOverrideTexture(texture);
        CheckTextureSlot(model, material, kind, nameof(SetMaterialTextureOverride));
        path.SetTextureOverride(model, material, kind, texture);
    }

    private protected override void ReleaseNative() => path.Dispose();

    private static void CheckTextureSlot(Model model, int material, ModelTextureKind kind, string call)
    {
        ModelMaterial source = model.GetMaterial(material);
        if (source.GetTextureSlot(kind).Texture == null)
        {
            throw new InvalidOperationException(call + ": the " + kind + " slot of " + source + " has no texture, and only a slot with a texture can be changed here (whether a slot has a texture decides the shader). Put a texture in right after loading with Model.SetMaterialTexture.");
        }
    }

    private static void CheckOverrideTexture(GpuTexture texture)
    {
        texture.ThrowIfDisposed();
        string name = texture.Label == null ? string.Empty : " '" + texture.Label + "'";
        int samples = texture.SampleCount;
        if (samples > 1) throw new ArgumentException("SetMaterialTextureOverride: the texture" + name + " is multisampled (" + samples + " samples); a material samples a single-sampled texture - give it the resolved texture.", nameof(texture));
        int layers = texture.DepthOrArrayLayers;
        if (texture.Dimension != TextureDimension.Dimension2D || (layers != 1 && !texture.IsLayerView))
        {
            throw new ArgumentException("SetMaterialTextureOverride: the texture" + name + " has " + layers + " array layers; a material samples a 2D texture of one layer - give it one layer's view (CreateLayerView, or an animated texture's GetFrameTexture).", nameof(texture));
        }

        if ((texture.Usage & TextureUsage.TextureBinding) == 0) throw new ArgumentException("SetMaterialTextureOverride: the texture" + name + " was made without TextureBinding, so no shader can sample it; make it with that usage.", nameof(texture));
        if (!IsFilterableColor(texture.Format))
        {
            throw new ArgumentException("SetMaterialTextureOverride: the texture" + name + " has the format " + texture.Format + ", which a material cannot sample with filtering; use a colour format such as RGBA8UnormSrgb (base colour, emissive) or RGBA8Unorm (the others).", nameof(texture));
        }
    }

    /// <summary>True for a colour format every device samples with filtering (not depth or stencil, not integer, not 32-bit float).</summary>
    private static bool IsFilterableColor(TextureFormat format) => format switch
    {
        TextureFormat.Undefined or TextureFormat.Stencil8 or TextureFormat.Depth16Unorm or TextureFormat.Depth24Plus or TextureFormat.Depth24PlusStencil8 or TextureFormat.Depth32Float or TextureFormat.Depth32FloatStencil8 => false,
        TextureFormat.R8Uint or TextureFormat.R8Sint or TextureFormat.R16Uint or TextureFormat.R16Sint or TextureFormat.RG8Uint or TextureFormat.RG8Sint or TextureFormat.R32Uint or TextureFormat.R32Sint => false,
        TextureFormat.RG16Uint or TextureFormat.RG16Sint or TextureFormat.RGBA8Uint or TextureFormat.RGBA8Sint or TextureFormat.RGB10A2Uint or TextureFormat.RG32Uint or TextureFormat.RG32Sint => false,
        TextureFormat.RGBA16Uint or TextureFormat.RGBA16Sint or TextureFormat.RGBA32Uint or TextureFormat.RGBA32Sint => false,
        TextureFormat.R32Float or TextureFormat.RG32Float or TextureFormat.RGBA32Float => false,
        _ => true,
    };

    /// <summary>Hands the queued instances to the path and works out the pair's draws (once per pair).</summary>
    private void PrepareQueued()
    {
        if (prepared) return;
        prepared = true;
        foreach (Model model in order) path.DrawModel(model, buckets[model], FrustumCulling);
        ReleaseQueue();
        path.Prepare(TwoPassDoubleSided, SortBlendedByCurrentPose);
    }

    private void FinishPair()
    {
        drawing = false;
        prepared = true;
        beganPass = null;
        ReleaseQueue();
        path.Finish();
    }

    private void ReleaseQueue()
    {
        foreach (Model model in order)
        {
            List<QueuedInstance> bucket = buckets[model];
            bucket.Clear();
            spareLists.Push(bucket);
        }

        buckets.Clear();
        order.Clear();
    }

    /// <summary>Queues every instance of one level of a level-of-detail object (nothing for -1 or an empty level).</summary>
    private void QueueLevel(LodInstance lod, int level, in Matrix4x4 world, uint dither)
    {
        if (level < 0 || level >= lod.Levels.Count) return;
        List<ModelInstance> instances = lod.Levels[level].Instances;
        for (int index = 0; index < instances.Count; index++)
        {
            if (instances[index] != null) Queue(instances[index], world, true, dither);
        }
    }

    /// <summary>Queues an instance (with its level-of-detail place and dither code): Draw's rules.</summary>
    private void Queue(ModelInstance instance, in Matrix4x4 parent, bool hasParent, uint dither)
    {
        instance.Model.ThrowIfDisposed();
        instance.ThrowIfEditing();
        if (!instance.Visible || instance.Alpha <= 0f) return;
        if (!buckets.TryGetValue(instance.Model, out List<QueuedInstance> bucket))
        {
            bucket = spareLists.Count > 0 ? spareLists.Pop() : new List<QueuedInstance>();
            buckets[instance.Model] = bucket;
            order.Add(instance.Model);
        }

        bucket.Add(new QueuedInstance(instance, parent, hasParent, dither));
    }

    private void ThrowIfNotDrawing()
    {
        ThrowIfDisposed();
        if (!drawing) throw new InvalidOperationException("Call Begin first.");
    }
}
