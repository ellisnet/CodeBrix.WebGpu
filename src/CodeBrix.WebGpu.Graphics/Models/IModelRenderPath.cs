using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>
/// How a <see cref="ModelRenderer" /> turns batched instances into GPU work. The renderer groups instances by model;
/// a path owns the shading (materials, pipelines, per-instance data such as joint palettes or morph weights). A pair is
/// Begin, DrawModel per model, Prepare (once, at the first finishing call), RecordOpaque and/or RecordBlended, Finish.
/// </summary>
internal interface IModelRenderPath : IDisposable
{
    /// <summary>The draw calls of the last pair (both halves).</summary>
    int LastDrawCallCount { get; }

    /// <summary>The primitive instances of the last pair (both halves).</summary>
    int LastInstanceCount { get; }

    /// <summary>What the current frame drew so far, over every pair.</summary>
    ModelRenderStats FrameStats { get; }

    /// <summary>The instances the last pair culled.</summary>
    int LastCulledInstanceCount { get; }

    /// <summary>The local lights the last pair shades.</summary>
    int LastLocalLightCount { get; }

    /// <summary>The camera's view volume of the last Begin (the path's own object, updated in place at every Begin).</summary>
    CullVolume ViewVolume { get; }

    /// <summary>Starts a pair in a pass.</summary>
    /// <param name="pass">The pass.</param>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting, or null.</param>
    void Begin(RenderPass pass, Camera camera, SceneLighting lighting);

    /// <summary>Queues every instance of one model (their poses and looks are copied now), leaving out those culled.</summary>
    /// <param name="model">The model.</param>
    /// <param name="instances">Its queued instances (at least one), each with its level-of-detail place and dither code.</param>
    /// <param name="frustumCulling">True to leave out the instances entirely outside the camera's view (unless they never cull).</param>
    void DrawModel(Model model, List<QueuedInstance> instances, bool frustumCulling);

    /// <summary>Works out the draws of everything queued and uploads the instance data (once per pair).</summary>
    /// <param name="twoPassDoubleSided">Draw blended double-sided parts twice, back faces then front faces.</param>
    /// <param name="currentPoseSort">Sort blended parts by their current pose.</param>
    void Prepare(bool twoPassDoubleSided, bool currentPoseSort);

    /// <summary>Records the opaque and alpha-tested parts.</summary>
    /// <param name="pass">The pass to record into.</param>
    void RecordOpaque(RenderPass pass);

    /// <summary>Records the blended parts, back to front.</summary>
    /// <param name="pass">The pass to record into.</param>
    void RecordBlended(RenderPass pass);

    /// <summary>Ends the pair.</summary>
    void Finish();

    /// <summary>Drops cached state for a model.</summary>
    /// <param name="model">The model.</param>
    void Forget(Model model);
}

/// <summary>
/// One queued instance: the instance, and - for a level of a <see cref="LodInstance" /> - the object's World it is placed
/// within (drawn at <c>Instance.World * Parent</c>) and the level's dither code (0: whole).
/// </summary>
/// <param name="Instance">The instance.</param>
/// <param name="Parent">The level-of-detail object's World (used when <paramref name="HasParent" />).</param>
/// <param name="HasParent">True for a level of a level-of-detail object.</param>
/// <param name="Dither">The level-of-detail dither code, 0 for none.</param>
internal readonly record struct QueuedInstance(ModelInstance Instance, Matrix4x4 Parent, bool HasParent, uint Dither)
{
    /// <summary>The world matrix the instance is drawn at (read now).</summary>
    public Matrix4x4 World => HasParent ? Instance.World * Parent : Instance.World;
}
