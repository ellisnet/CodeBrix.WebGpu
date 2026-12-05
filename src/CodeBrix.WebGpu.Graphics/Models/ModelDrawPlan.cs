using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Shaders;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>Which faces a draw draws: all the material allows, or - for a blended double-sided part drawn twice - only the back faces first, then only the front faces.</summary>
internal enum FaceSide
{
    /// <summary>As the material says (one draw).</summary>
    Both,

    /// <summary>The first draw of a two-pass part: front faces culled.</summary>
    Back,

    /// <summary>The second draw of a two-pass part: back faces culled.</summary>
    Front,
}

/// <summary>One draw item of a model as the renderer draws it.</summary>
internal readonly record struct PbrDraw
{
    /// <summary>The material's index in <see cref="Model.Materials" />, -1 for the default material.</summary>
    public int Material { get; init; }

    /// <summary>The shader features of the draw (material, skinning, morphing).</summary>
    public PbrFeatures Features { get; init; }

    /// <summary>The mesh node the draw item belongs to.</summary>
    public int Node { get; init; }

    /// <summary>True when the primitive is skinned (its vertices are in model space, moved by the joints).</summary>
    public bool Skinned { get; init; }

    /// <summary>The skin's first joint in the instance's palette, when skinned.</summary>
    public int SkinPaletteStart { get; init; }

    /// <summary>The skin's joint count, when skinned.</summary>
    public int SkinJointCount { get; init; }

    /// <summary>True for an alpha-blended material.</summary>
    public bool Blend { get; init; }

    /// <summary>The centre of the primitive's bounds as stored (default morph weights, rest pose).</summary>
    public Vector3 Center { get; init; }

    /// <summary>The first centre shift of the draw in the model's shift list (<see cref="PlanModel.MorphShifts" />).</summary>
    public int MorphShiftStart { get; init; }

    /// <summary>The draw's first morph weight in an instance's weights.</summary>
    public int MorphWeightStart { get; init; }

    /// <summary>The morph targets that move the centre (0: none).</summary>
    public int MorphTargets { get; init; }

    /// <summary>The primitive's first index.</summary>
    public uint FirstIndex { get; init; }

    /// <summary>The primitive's index count.</summary>
    public uint IndexCount { get; init; }

    /// <summary>The primitive's first vertex.</summary>
    public int BaseVertex { get; init; }
}

/// <summary>What one instance looks like beyond its pose: tint (rgb) and alpha (a), emissive strength, whether it receives shadows, and a level-of-detail fade's dither code (0: none).</summary>
/// <param name="Tint">The tint (rgb) and alpha (a).</param>
/// <param name="Emissive">The emissive strength.</param>
/// <param name="ReceivesShadows">True when shadows fall on it.</param>
/// <param name="Dither">The dither code, 0 for none.</param>
internal readonly record struct InstanceLook(Vector4 Tint, float Emissive, bool ReceivesShadows, uint Dither)
{
    /// <summary>The look that changes nothing.</summary>
    public static InstanceLook Plain => new InstanceLook(Vector4.One, 1f, true, 0);

    /// <summary>True when the instance is drawn with blending whatever its materials (alpha below 1).</summary>
    public bool Faded => Tint.W < 1f;

    /// <summary>True when the instance is a fading level of detail: its draws use the dither variants.</summary>
    public bool Dithered => Dither != 0;
}

/// <summary>What the plan needs to know of a bucket's model.</summary>
/// <param name="Draws">The model's draw items.</param>
/// <param name="NodeCount">Its nodes.</param>
/// <param name="PaletteSize">Its joint matrices per instance.</param>
/// <param name="WeightCount">Its morph weights per instance.</param>
/// <param name="MorphShifts">How far each morph target moves a primitive's centre at weight 1 (see <see cref="PbrDraw.MorphShiftStart" />).</param>
internal readonly record struct PlanModel(PbrDraw[] Draws, int NodeCount, int PaletteSize, int WeightCount, Vector3[] MorphShifts);

/// <summary>
/// One draw call of the plan: draw item <paramref name="Draw" /> of bucket <paramref name="Bucket" />'s model, for
/// <paramref name="Count" /> instance records from <paramref name="FirstInstance" /> (counted from the plan's first record).
/// </summary>
/// <param name="Bucket">The bucket.</param>
/// <param name="Draw">The draw item.</param>
/// <param name="FirstInstance">The first instance record.</param>
/// <param name="Count">The instance records.</param>
/// <param name="Mirrored">The draw's model matrix mirrors (clockwise front faces).</param>
/// <param name="Faded">An opaque or alpha-tested part drawn blended because its instance's alpha is below 1.</param>
/// <param name="Side">The faces it draws.</param>
/// <param name="Dithered">The instances are a fading level of detail.</param>
internal readonly record struct PlannedDraw(int Bucket, int Draw, uint FirstInstance, uint Count, bool Mirrored, bool Faded, FaceSide Side, bool Dithered);

/// <summary>
/// The instances of one model queued between Begin and the first finishing call, copied from the instances then: world
/// matrices, node matrices, joint palettes, morph weights (minus those baked into the vertex buffer), looks, hidden-node
/// masks, and where each is drawn. Grow-only arrays, reused frame after frame (no allocation once warm).
/// </summary>
internal sealed class ModelBucket
{
    /// <summary>An empty bucket for a model's sizes.</summary>
    /// <param name="nodeCount">Nodes per instance.</param>
    /// <param name="paletteSize">Joint matrices per instance.</param>
    /// <param name="weightCount">Morph weights per instance.</param>
    public ModelBucket(int nodeCount, int paletteSize, int weightCount)
    {
        NodeCount = nodeCount;
        PaletteSize = paletteSize;
        WeightCount = weightCount;
        Resize(4);
    }

    /// <summary>Nodes per instance.</summary>
    public int NodeCount { get; }

    /// <summary>Joint matrices per instance.</summary>
    public int PaletteSize { get; }

    /// <summary>Morph weights per instance.</summary>
    public int WeightCount { get; }

    /// <summary>The instances queued.</summary>
    public int Count { get; private set; }

    /// <summary>Per instance: the world matrix.</summary>
    public Matrix4x4[] Worlds { get; private set; }

    /// <summary>Per instance: its node matrices (<see cref="NodeCount" /> each).</summary>
    public Matrix4x4[] NodeMatrices { get; private set; }

    /// <summary>Per instance: its joint palettes (<see cref="PaletteSize" /> each).</summary>
    public Matrix4x4[] Palettes { get; private set; }

    /// <summary>Per instance: its morph weights minus the baked ones (<see cref="WeightCount" /> each).</summary>
    public float[] Weights { get; private set; }

    /// <summary>Per instance: its look.</summary>
    public InstanceLook[] Looks { get; private set; }

    /// <summary>Per instance: true when some node is hidden (its flags are in <see cref="HiddenNodes" />).</summary>
    public bool[] HasHidden { get; private set; }

    /// <summary>Per instance: the hidden flag of every node (a hidden node's descendants included), read when <see cref="HasHidden" />.</summary>
    public bool[] HiddenNodes { get; private set; }

    /// <summary>Per instance: true when the camera's pass draws it (false: only shadow passes do).</summary>
    public bool[] InView { get; private set; }

    /// <summary>Per instance: bit k set when shadow pass k draws it.</summary>
    public byte[] ShadowMask { get; private set; }

    /// <summary>Forgets the queued instances (keeps the arrays).</summary>
    public void Clear() => Count = 0;

    /// <summary>Queues an instance; its node matrices, palettes, weights and hidden flags are written by the caller into the spans of the returned index.</summary>
    /// <param name="world">The world matrix.</param>
    /// <param name="look">The look.</param>
    /// <param name="inView">True when the camera's pass draws it.</param>
    /// <param name="shadowMask">The shadow passes that draw it.</param>
    /// <returns>The instance's index in the bucket.</returns>
    public int Add(Matrix4x4 world, InstanceLook look, bool inView = true, byte shadowMask = 0)
    {
        if (Count == Worlds.Length) Resize(Worlds.Length * 2);
        int index = Count++;
        Worlds[index] = world;
        Looks[index] = look;
        HasHidden[index] = false;
        InView[index] = inView;
        ShadowMask[index] = shadowMask;
        NodeMatrixSpan(index).Fill(Matrix4x4.Identity);
        PaletteSpan(index).Fill(Matrix4x4.Identity);
        WeightSpan(index).Clear();
        return index;
    }

    /// <summary>An instance's node matrices.</summary>
    /// <param name="index">The instance.</param>
    /// <returns>The writable span.</returns>
    public Span<Matrix4x4> NodeMatrixSpan(int index) => NodeMatrices.AsSpan(index * NodeCount, NodeCount);

    /// <summary>An instance's joint palettes.</summary>
    /// <param name="index">The instance.</param>
    /// <returns>The writable span.</returns>
    public Span<Matrix4x4> PaletteSpan(int index) => Palettes.AsSpan(index * PaletteSize, PaletteSize);

    /// <summary>An instance's morph weights (minus the baked ones).</summary>
    /// <param name="index">The instance.</param>
    /// <returns>The writable span.</returns>
    public Span<float> WeightSpan(int index) => Weights.AsSpan(index * WeightCount, WeightCount);

    /// <summary>An instance's hidden-node flags (set <see cref="HasHidden" /> when writing any).</summary>
    /// <param name="index">The instance.</param>
    /// <returns>The writable span.</returns>
    public Span<bool> HiddenSpan(int index) => HiddenNodes.AsSpan(index * NodeCount, NodeCount);

    /// <summary>True when the instance does not draw a node (hidden itself or under a hidden node).</summary>
    /// <param name="index">The instance.</param>
    /// <param name="node">The node.</param>
    /// <returns>True when hidden.</returns>
    public bool IsHidden(int index, int node) => HasHidden[index] && (uint)node < (uint)NodeCount && HiddenNodes[(index * NodeCount) + node];

    private void Resize(int capacity)
    {
        Worlds = Grow(Worlds, capacity);
        NodeMatrices = Grow(NodeMatrices, capacity * NodeCount);
        Palettes = Grow(Palettes, capacity * PaletteSize);
        Weights = Grow(Weights, capacity * WeightCount);
        Looks = Grow(Looks, capacity);
        HasHidden = Grow(HasHidden, capacity);
        HiddenNodes = Grow(HiddenNodes, capacity * NodeCount);
        InView = Grow(InView, capacity);
        ShadowMask = Grow(ShadowMask, capacity);
    }

    private static T[] Grow<T>(T[] array, int length)
    {
        T[] grown = new T[length];
        array?.AsSpan().CopyTo(grown);
        return grown;
    }
}

/// <summary>
/// The CPU half of the model renderer's finishing step (the WebPlatform graphics crate's model_draw_plan.rs): which
/// instance records, matrices and weights are uploaded, which instanced draws the opaque parts become, in which order
/// the blended parts are drawn - optionally a blended double-sided part twice, back faces then front faces - and what
/// each shadow pass draws. Reused frame after frame; no allocation once its arrays have grown. Host-tested.
/// </summary>
internal sealed class ModelDrawPlan
{
    private static readonly IComparer<BlendKey> StableOrder = new BlendKeyComparer();

    private int[] order = new int[16];
    private int[] orderKeys = new int[16];
    private byte[] opaqueFlags = new byte[64];
    private sbyte[] shadowFlags = new sbyte[16];
    private float[] blendKeys = new float[64];
    private BlendKey[] stableKeys = new BlendKey[64];
    private PlannedDraw[][] shadows = Array.Empty<PlannedDraw[]>();
    private int[] shadowCounts = Array.Empty<int>();

    /// <summary>The instance records to upload (<see cref="InstanceCount" /> of them).</summary>
    public PbrInstance[] Instances { get; private set; } = new PbrInstance[64];

    /// <summary>The records in <see cref="Instances" />.</summary>
    public int InstanceCount { get; private set; }

    /// <summary>The matrices to upload: per record its node matrices, then its joint palettes.</summary>
    public Matrix4x4[] Matrices { get; private set; } = new Matrix4x4[256];

    /// <summary>The matrices in <see cref="Matrices" />.</summary>
    public int MatrixCount { get; private set; }

    /// <summary>The morph weights to upload (minus the baked ones).</summary>
    public float[] Weights { get; private set; } = new float[64];

    /// <summary>The weights in <see cref="Weights" />.</summary>
    public int WeightCount { get; private set; }

    /// <summary>The opaque and alpha-tested parts: one instanced draw per draw item and run of instances that draw it alike.</summary>
    public PlannedDraw[] Opaque { get; private set; } = new PlannedDraw[32];

    /// <summary>The draws in <see cref="Opaque" />.</summary>
    public int OpaqueCount { get; private set; }

    /// <summary>The blended parts (and the parts of faded instances), one instance each, back to front.</summary>
    public PlannedDraw[] Blended { get; private set; } = new PlannedDraw[32];

    /// <summary>The draws in <see cref="Blended" />.</summary>
    public int BlendedCount { get; private set; }

    /// <summary>The shadow passes the plan was made for.</summary>
    public int ShadowPassCount { get; private set; }

    /// <summary>True when nothing is drawn (no opaque and no blended draw).</summary>
    public bool IsEmpty => OpaqueCount == 0 && BlendedCount == 0;

    /// <summary>The opaque draws.</summary>
    public ReadOnlySpan<PlannedDraw> OpaqueDraws => Opaque.AsSpan(0, OpaqueCount);

    /// <summary>The blended draws in drawing order.</summary>
    public ReadOnlySpan<PlannedDraw> BlendedDraws => Blended.AsSpan(0, BlendedCount);

    /// <summary>The draws of one shadow pass: the casting opaque and alpha-tested parts, both faces, one instanced draw per draw item and run of casting instances.</summary>
    /// <param name="pass">The shadow pass.</param>
    /// <returns>Its draws.</returns>
    public ReadOnlySpan<PlannedDraw> ShadowDraws(int pass) => shadows[pass].AsSpan(0, shadowCounts[pass]);

    /// <summary>
    /// Works out the upload and the draws of the queued buckets (<paramref name="models" />[i] describes bucket i's
    /// model). Instances of a model whose world mirrors go after the others, and instances with a hidden node or alpha
    /// below 1 after the plain ones, so the plain instances of a model stay ONE run per draw item. Instances outside the
    /// camera's view (kept for a shadow pass) go after all the others; a fading level of detail forms runs of its own.
    /// </summary>
    /// <param name="buckets">The buckets.</param>
    /// <param name="models">Each bucket's model.</param>
    /// <param name="bucketCount">The buckets to plan (the first ones of the lists).</param>
    /// <param name="cameraPosition">The camera position.</param>
    /// <param name="cameraForward">The camera's view direction.</param>
    /// <param name="twoPass">Draw a part whose material is both blended and double-sided twice, back faces then front faces, at its place in the back-to-front order.</param>
    /// <param name="currentPoseSort">
    /// Sort blended parts by where each is in the CURRENT pose (morph weights, skin joints) instead of the rest-pose,
    /// default-weight centre moved by its node.
    /// </param>
    /// <param name="shadowPasses">The shadow passes to plan.</param>
    public void Make(List<ModelBucket> buckets, List<PlanModel> models, int bucketCount, Vector3 cameraPosition, Vector3 cameraForward, bool twoPass, bool currentPoseSort, int shadowPasses)
    {
        InstanceCount = 0;
        MatrixCount = 0;
        WeightCount = 0;
        OpaqueCount = 0;
        BlendedCount = 0;
        int blendCount = 0;
        PrepareShadows(shadowPasses);
        for (int bucketIndex = 0; bucketIndex < bucketCount; bucketIndex++)
        {
            ModelBucket bucket = buckets[bucketIndex];
            PlanModel model = models[bucketIndex];
            int nodes = model.NodeCount;
            int palette = model.PaletteSize;
            int weightCount = model.WeightCount;
            PbrDraw[] draws = model.Draws;
            int drawCount = draws.Length;
            int first = InstanceCount;
            int count = bucket.Count;
            Ensure(ref order, count);
            Ensure(ref orderKeys, count);
            Ensure(ref opaqueFlags, count * drawCount);
            Ensure(ref shadowFlags, count);
            SortInstances(bucket, count);
            EnsureOutput(count, count * (nodes + palette), count * weightCount);

            for (int position = 0; position < count; position++)
            {
                int index = order[position];
                Matrix4x4 world = bucket.Worlds[index];
                bool worldMirrored = PbrData.Determinant3(world) < 0f;
                ReadOnlySpan<Matrix4x4> nodeMatrices = bucket.NodeMatrices.AsSpan(index * nodes, nodes);
                ReadOnlySpan<Matrix4x4> palettes = bucket.Palettes.AsSpan(index * palette, palette);
                ReadOnlySpan<float> instanceWeights = bucket.Weights.AsSpan(index * weightCount, weightCount);
                InstanceLook look = bucket.Looks[index];
                bool faded = look.Faded;
                bool dithered = look.Dithered;
                ref PbrInstance record = ref Instances[InstanceCount++];
                record = default;
                record.World = world;
                record.NodeBase = (uint)MatrixCount;
                record.JointBase = (uint)(MatrixCount + nodes);
                record.WeightBase = (uint)WeightCount;
                record.Emissive = look.Emissive;
                record.Tint = look.Tint;
                record.Flags = look.ReceivesShadows ? PbrData.InstanceReceivesShadows : 0u;
                record.Dither = look.Dither;
                nodeMatrices.CopyTo(Matrices.AsSpan(MatrixCount, nodes));
                MatrixCount += nodes;
                palettes.CopyTo(Matrices.AsSpan(MatrixCount, palette));
                MatrixCount += palette;
                instanceWeights.CopyTo(Weights.AsSpan(WeightCount, weightCount));
                WeightCount += weightCount;
                bool viewed = bucket.InView[index];
                for (int drawIndex = 0; drawIndex < drawCount; drawIndex++)
                {
                    PbrDraw draw = draws[drawIndex];
                    ref byte flag = ref opaqueFlags[(drawIndex * count) + position];
                    if (!viewed || bucket.IsHidden(index, draw.Node))
                    {
                        flag = 0;
                        continue;
                    }

                    bool mirrored = draw.Skinned ? worldMirrored : worldMirrored != (PbrData.Determinant3(nodeMatrices[draw.Node]) < 0f);
                    if (draw.Blend || faded)
                    {
                        flag = 0;
                        Vector3 center = currentPoseSort ? BlendCenter(draw, nodeMatrices, palettes, instanceWeights, model.MorphShifts) : (draw.Skinned ? draw.Center : Vector3.Transform(draw.Center, nodeMatrices[draw.Node]));
                        Vector3 worldCenter = Vector3.Transform(center, world);
                        float key = -Vector3.Dot(worldCenter - cameraPosition, cameraForward);
                        PlannedDraw planned = new PlannedDraw(bucketIndex, drawIndex, (uint)(first + position), 1, mirrored, faded && !draw.Blend, FaceSide.Both, dithered);
                        if (twoPass && draw.Blend && (draw.Features & PbrFeatures.DoubleSided) != 0)
                        {
                            // The far side first; the stable sort keeps the two together, in order.
                            AddBlend(ref blendCount, key, planned with { Side = FaceSide.Back });
                            AddBlend(ref blendCount, key, planned with { Side = FaceSide.Front });
                        }
                        else
                        {
                            AddBlend(ref blendCount, key, planned);
                        }
                    }
                    else
                    {
                        flag = (byte)(1 + (mirrored ? 1 : 0) + (dithered ? 2 : 0));
                    }
                }
            }

            for (int drawIndex = 0; drawIndex < drawCount; drawIndex++)
            {
                ReadOnlySpan<byte> flags = opaqueFlags.AsSpan(drawIndex * count, count);
                int start = 0;
                while (start < count)
                {
                    int end = RunEnd(flags, start);
                    byte flag = flags[start];
                    if (flag != 0)
                    {
                        int kind = flag - 1;
                        AddOpaque(new PlannedDraw(bucketIndex, drawIndex, (uint)(first + start), (uint)(end - start), (kind & 1) != 0, false, FaceSide.Both, (kind & 2) != 0));
                    }

                    start = end;
                }
            }

            // The shadow passes: the casting instances' parts that are neither blended nor hidden (both faces - the
            // pipelines cull nothing - so mirroring does not split a run; a fading level of detail does).
            for (int pass = 0; pass < shadowPasses; pass++)
            {
                for (int drawIndex = 0; drawIndex < drawCount; drawIndex++)
                {
                    PbrDraw draw = draws[drawIndex];
                    if (draw.Blend) continue;
                    Span<sbyte> flags = shadowFlags.AsSpan(0, count);
                    for (int position = 0; position < count; position++)
                    {
                        int index = order[position];
                        bool casts = (bucket.ShadowMask[index] & (1 << pass)) != 0 && !bucket.Looks[index].Faded;
                        bool drawn = casts && !bucket.IsHidden(index, draw.Node);
                        flags[position] = drawn ? (sbyte)(bucket.Looks[index].Dithered ? 1 : 0) : (sbyte)-1;
                    }

                    int start = 0;
                    while (start < count)
                    {
                        int end = RunEnd<sbyte>(flags, start);
                        if (flags[start] >= 0) AddShadow(pass, new PlannedDraw(bucketIndex, drawIndex, (uint)(first + start), (uint)(end - start), false, false, FaceSide.Both, flags[start] == 1));
                        start = end;
                    }
                }
            }
        }

        SortBlends(blendCount, twoPass);
    }

    /// <summary>
    /// True when an instance is CULLED: culling is on, the instance does not ask never to be culled, and its model's
    /// culling bounds (model space), placed by its world matrix, are entirely outside <paramref name="volume" />. A culled
    /// instance is not queued: no pose copy, no upload, no draw.
    /// </summary>
    /// <param name="volume">The view volume.</param>
    /// <param name="culling">True when culling is on.</param>
    /// <param name="neverCull">The instance's <see cref="ModelInstance.NeverCull" />.</param>
    /// <param name="boundsMin">The model's culling bounds, minimum.</param>
    /// <param name="boundsMax">The model's culling bounds, maximum.</param>
    /// <param name="world">The instance's world matrix.</param>
    /// <returns>True when culled.</returns>
    public static bool IsCulled(CullVolume volume, bool culling, bool neverCull, Vector3 boundsMin, Vector3 boundsMax, in Matrix4x4 world) =>
        culling && !neverCull && !volume.IntersectsTransformedBox(boundsMin, boundsMax, world);

    /// <summary>
    /// Where an instance is drawn: in the camera's pass (not culled against <paramref name="view" />), and bit k of the
    /// mask: in shadow pass k (it casts, and is not culled against <paramref name="shadowVolumes" />[k], the light's own
    /// volume). Each pass culls against its own volume, so a caster outside the camera's view still casts.
    /// </summary>
    /// <param name="view">The camera's volume.</param>
    /// <param name="shadowVolumes">The shadow passes' volumes (at most eight are looked at).</param>
    /// <param name="culling">True when culling is on.</param>
    /// <param name="neverCull">The instance's <see cref="ModelInstance.NeverCull" />.</param>
    /// <param name="casts">True when the instance casts shadows.</param>
    /// <param name="boundsMin">The model's culling bounds, minimum.</param>
    /// <param name="boundsMax">The model's culling bounds, maximum.</param>
    /// <param name="world">The instance's world matrix.</param>
    /// <returns>In the camera's pass, and the shadow passes that draw it.</returns>
    public static (bool InView, byte ShadowMask) CullPasses(CullVolume view, ReadOnlySpan<CullVolume> shadowVolumes, bool culling, bool neverCull, bool casts, Vector3 boundsMin, Vector3 boundsMax, in Matrix4x4 world)
    {
        bool inView = !IsCulled(view, culling, neverCull, boundsMin, boundsMax, world);
        byte mask = 0;
        if (casts)
        {
            int passes = Math.Min(shadowVolumes.Length, 8);
            for (int pass = 0; pass < passes; pass++)
            {
                if (!IsCulled(shadowVolumes[pass], culling, neverCull, boundsMin, boundsMax, world)) mask |= (byte)(1 << pass);
            }
        }

        return (inView, mask);
    }

    /// <summary>
    /// Where a blended part is in the CURRENT pose, model space: the stored centre moved by the morph targets' centre
    /// shifts scaled by the instance's weights, then by the node's matrix - or, for a skinned part, by the AVERAGE of its
    /// skin's current joint matrices (the rest-pose palette is the identity, so an unanimated skin leaves the centre where
    /// it is).
    /// </summary>
    /// <param name="draw">The draw item.</param>
    /// <param name="nodeMatrices">The instance's node matrices.</param>
    /// <param name="palettes">The instance's joint palettes.</param>
    /// <param name="weights">The instance's morph weights (minus the baked ones).</param>
    /// <param name="shifts">The model's centre shifts.</param>
    /// <returns>The centre.</returns>
    public static Vector3 BlendCenter(in PbrDraw draw, ReadOnlySpan<Matrix4x4> nodeMatrices, ReadOnlySpan<Matrix4x4> palettes, ReadOnlySpan<float> weights, ReadOnlySpan<Vector3> shifts)
    {
        Vector3 center = draw.Center;
        for (int target = 0; target < draw.MorphTargets; target++)
        {
            int weight = draw.MorphWeightStart + target;
            int shift = draw.MorphShiftStart + target;
            if ((uint)weight < (uint)weights.Length && (uint)shift < (uint)shifts.Length) center += shifts[shift] * weights[weight];
        }

        if (draw.Skinned)
        {
            int start = draw.SkinPaletteStart;
            int count = draw.SkinJointCount;
            if (count <= 0 || start < 0 || start + count > palettes.Length) return center;
            Matrix4x4 sum = default;
            for (int joint = 0; joint < count; joint++) sum += palettes[start + joint];
            return Vector3.Transform(center, sum * (1f / count));
        }

        return (uint)draw.Node < (uint)nodeMatrices.Length ? Vector3.Transform(center, nodeMatrices[draw.Node]) : center;
    }

    /// <summary>The end of the run of values equal to <c>flags[start]</c>.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="flags">The values.</param>
    /// <param name="start">Where the run starts.</param>
    /// <returns>The index after the run.</returns>
    public static int RunEnd<T>(ReadOnlySpan<T> flags, int start)
        where T : IEquatable<T>
    {
        int end = start + 1;
        while (end < flags.Length && flags[end].Equals(flags[start])) end++;
        return end;
    }

    private static int RunEnd<T>(Span<T> flags, int start)
        where T : IEquatable<T> => RunEnd((ReadOnlySpan<T>)flags, start);

    private static void Ensure<T>(ref T[] array, int needed)
    {
        if (needed > array.Length) Array.Resize(ref array, Math.Max(array.Length * 2, needed));
    }

    /// <summary>
    /// The instances in drawing order: a stable sort by (outside the view, mirrored, dithered, faded or with a hidden
    /// node) - with every flag false, queue order.
    /// </summary>
    private void SortInstances(ModelBucket bucket, int count)
    {
        Span<int> starts = stackalloc int[17];
        for (int index = 0; index < count; index++)
        {
            InstanceLook look = bucket.Looks[index];
            int key = (!bucket.InView[index] ? 8 : 0) | (PbrData.Determinant3(bucket.Worlds[index]) < 0f ? 4 : 0) | (look.Dithered ? 2 : 0) | (look.Faded || bucket.HasHidden[index] ? 1 : 0);
            orderKeys[index] = key;
            starts[key + 1]++;
        }

        for (int key = 1; key < 17; key++) starts[key] += starts[key - 1];
        for (int index = 0; index < count; index++) order[starts[orderKeys[index]]++] = index;
    }

    private void EnsureOutput(int instances, int matrices, int weights)
    {
        if (InstanceCount + instances > Instances.Length)
        {
            PbrInstance[] grown = Instances;
            Array.Resize(ref grown, Math.Max(grown.Length * 2, InstanceCount + instances));
            Instances = grown;
        }

        if (MatrixCount + matrices > Matrices.Length)
        {
            Matrix4x4[] grown = Matrices;
            Array.Resize(ref grown, Math.Max(grown.Length * 2, MatrixCount + matrices));
            Matrices = grown;
        }

        if (WeightCount + weights > Weights.Length)
        {
            float[] grown = Weights;
            Array.Resize(ref grown, Math.Max(grown.Length * 2, WeightCount + weights));
            Weights = grown;
        }
    }

    private void AddOpaque(PlannedDraw draw)
    {
        if (OpaqueCount == Opaque.Length)
        {
            PlannedDraw[] grown = Opaque;
            Array.Resize(ref grown, grown.Length * 2);
            Opaque = grown;
        }

        Opaque[OpaqueCount++] = draw;
    }

    private void AddBlend(ref int blendCount, float key, PlannedDraw draw)
    {
        if (blendCount == Blended.Length)
        {
            PlannedDraw[] grown = Blended;
            Array.Resize(ref grown, grown.Length * 2);
            Blended = grown;
        }

        Ensure(ref blendKeys, blendCount + 1);
        Ensure(ref stableKeys, blendCount + 1);
        blendKeys[blendCount] = key;
        stableKeys[blendCount] = new BlendKey(key, blendCount);
        Blended[blendCount++] = draw;
    }

    /// <summary>
    /// Back to front. With <paramref name="stable" /> (the two-pass drawing) equal depths keep their queue order, so a
    /// part's back-face and front-face draws stay together and in order (the WebPlatform renderer's stable sort);
    /// without it the sort is <see cref="Array.Sort{TKey, TValue}(TKey[], TValue[], int, int)" /> on the depths alone,
    /// exactly as the renderer has always sorted (equal depths of more than sixteen blended draws in no promised order).
    /// </summary>
    private void SortBlends(int blendCount, bool stable)
    {
        BlendedCount = blendCount;
        if (blendCount < 2) return;
        if (stable) Array.Sort(stableKeys, Blended, 0, blendCount, StableOrder);
        else Array.Sort(blendKeys, Blended, 0, blendCount);
    }

    private void PrepareShadows(int passes)
    {
        ShadowPassCount = passes;
        if (shadows.Length < passes)
        {
            PlannedDraw[][] grown = new PlannedDraw[passes][];
            shadows.AsSpan().CopyTo(grown);
            for (int pass = shadows.Length; pass < passes; pass++) grown[pass] = new PlannedDraw[16];
            shadows = grown;
            int[] counts = new int[passes];
            shadowCounts = counts;
        }

        for (int pass = 0; pass < passes; pass++) shadowCounts[pass] = 0;
    }

    private void AddShadow(int pass, PlannedDraw draw)
    {
        PlannedDraw[] draws = shadows[pass];
        if (shadowCounts[pass] == draws.Length)
        {
            Array.Resize(ref draws, draws.Length * 2);
            shadows[pass] = draws;
        }

        draws[shadowCounts[pass]++] = draw;
    }

    /// <summary>A blend draw's sort key: the negated view depth, then its queue position.</summary>
    private readonly record struct BlendKey(float Key, int Sequence);

    /// <summary>Orders blend keys by depth key, then by queue position (a total order: any sort gives the stable result).</summary>
    private sealed class BlendKeyComparer : IComparer<BlendKey>
    {
        public int Compare(BlendKey x, BlendKey y)
        {
            int order = x.Key.CompareTo(y.Key);
            return order != 0 ? order : x.Sequence.CompareTo(y.Sequence);
        }
    }
}
