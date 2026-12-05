using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// A glTF 2.0 model loaded onto the GPU (<see cref="GraphicsContext.LoadModel(string, ModelLoadOptions)" />):
/// data shared by any number of <see cref="ModelInstance" />s, fixed once loaded except for its materials, which may
/// change right after loading, before the model is first drawn (<see cref="ModelMaterial" />'s setters,
/// <see cref="SetMaterialTexture" />). Every primitive's vertices live in ONE
/// vertex buffer (<see cref="ModelVertex" />), every index in ONE index buffer (16-bit when every primitive has at
/// most 65 536 vertices, else 32-bit), skinning data in one <see cref="SkinBuffer" />. The model also holds its
/// materials (complete metallic-roughness parameters), textures and samplers, node hierarchy, skins (joints and
/// inverse bind matrices), morph targets and decoded animation clips. Draw instances with a
/// <see cref="ModelRenderer" />.
/// </summary>
/// <remarks>Disposing the model releases its buffers and the textures and samplers it owns (not those of a <see cref="ModelTextureCache" />).</remarks>
public sealed class Model : GraphicsResource
{
    private readonly List<GraphicsResource> owned;
    private readonly List<GpuTexture> textures;
    private ModelBoundsParts boundsParts;
    private bool cullingBoundsKnown;
    private Vector3 cullingBoundsMin;
    private Vector3 cullingBoundsMax;

    internal Model(GraphicsContext context, ModelContent content, List<GraphicsResource> owned)
        : base(context, content.Label)
    {
        this.owned = owned;
        Name = content.Name;
        SourcePath = content.SourcePath;
        Meshes = content.Meshes;
        Materials = content.Materials;
        DefaultMaterial = content.DefaultMaterial;
        Nodes = content.Nodes;
        RootNodes = content.RootNodes;
        Skins = content.Skins;
        Animations = content.Animations;
        textures = new List<GpuTexture>(content.Textures);
        Samplers = content.Samplers;
        VertexBuffer = content.VertexBuffer;
        IndexBuffer = content.IndexBuffer;
        IndexFormat = content.IndexFormat;
        SkinBuffer = content.SkinBuffer;
        VertexCount = content.VertexCount;
        IndexCount = content.IndexCount;
        Warnings = content.Warnings;
        NodeOrder = content.NodeOrder;
        DrawItems = content.DrawItems;
        MorphWeightOffsets = content.MorphWeightOffsets;
        MorphWeightCount = content.MorphWeightCount;
        foreach (ModelMaterial material in Materials) material.Owner = this;
        DefaultMaterial.Owner = this;
        ComputeBounds();
        ComputePaletteAndMorphLayout();
        boundsParts = ModelBounds.Measure(CreateBoundsSource(content.Vertices, content.SkinVertices));
        foreach (ModelAnimation animation in content.Animations)
        {
            MaxAnimationChannels = Math.Max(MaxAnimationChannels, animation.ChannelArray.Length);
            foreach (ModelAnimationChannel channel in animation.ChannelArray) MaxAnimationComponents = Math.Max(MaxAnimationComponents, channel.ComponentCount);
        }
    }

    /// <summary>The file name without its extension (or the label for a stream).</summary>
    public string Name { get; }

    /// <summary>The file the model was loaded from, or null for a stream.</summary>
    public string SourcePath { get; }

    /// <summary>The meshes (glTF mesh order).</summary>
    public IReadOnlyList<ModelMesh> Meshes { get; }

    /// <summary>The materials (glTF material order).</summary>
    public IReadOnlyList<ModelMaterial> Materials { get; }

    /// <summary>The glTF default material, used by primitives that name none.</summary>
    public ModelMaterial DefaultMaterial { get; }

    /// <summary>Every node (glTF node order).</summary>
    public IReadOnlyList<ModelNode> Nodes { get; }

    /// <summary>The root nodes of the model's scene (the file's default scene, else its first).</summary>
    public IReadOnlyList<int> RootNodes { get; }

    /// <summary>The skins.</summary>
    public IReadOnlyList<ModelSkin> Skins { get; }

    /// <summary>The animation clips (names and durations on each; play them per instance with <see cref="ModelInstance.Animation" />).</summary>
    public IReadOnlyList<ModelAnimation> Animations { get; }

    /// <summary>
    /// The distinct GPU textures the materials use (shared between materials and slots), with any texture put in by
    /// <see cref="SetMaterialTexture" />.
    /// </summary>
    public IReadOnlyList<GpuTexture> Textures => textures;

    /// <summary>The distinct samplers the materials use.</summary>
    public IReadOnlyList<GpuSampler> Samplers { get; }

    /// <summary>The shared vertex buffer of <see cref="ModelVertex" />.</summary>
    public GpuBuffer VertexBuffer { get; }

    /// <summary>The shared index buffer.</summary>
    public GpuBuffer IndexBuffer { get; }

    /// <summary>The index format (<see cref="Native.IndexFormat.Uint16" /> or <see cref="Native.IndexFormat.Uint32" />).</summary>
    public IndexFormat IndexFormat { get; }

    /// <summary>The shared buffer of <see cref="ModelSkinVertex" /> for skinned primitives, or null.</summary>
    public GpuBuffer SkinBuffer { get; }

    /// <summary>The number of vertices in <see cref="VertexBuffer" />.</summary>
    public int VertexCount { get; }

    /// <summary>The number of indices in <see cref="IndexBuffer" />.</summary>
    public int IndexCount { get; }

    /// <summary>The number of triangles one instance draws.</summary>
    public int TriangleCount { get; private set; }

    /// <summary>The minimum corner of the model-space bounds in the rest pose (skinned primitives in their bind pose).</summary>
    public Vector3 BoundsMin { get; private set; }

    /// <summary>The maximum corner of the model-space bounds in the rest pose.</summary>
    public Vector3 BoundsMax { get; private set; }

    /// <summary>The centre of the rest-pose bounds.</summary>
    public Vector3 BoundsCenter => (BoundsMin + BoundsMax) * 0.5f;

    /// <summary>
    /// The minimum corner of the model's CULLING BOUNDS: the rest-pose bounds (<see cref="BoundsMin" />..<see cref="BoundsMax" />)
    /// grown to hold every pose the model's own clips reach - every clip sampled over the rest pose (often enough that no
    /// rotation turns more than 10 degrees between samples), skinned parts round each moving joint, every morph target at
    /// any weight from 0 to 1 - plus a margin of 2% of the diagonal for a model with clips. A model without clips keeps
    /// its exact box. What <see cref="ModelRenderer.FrustumCulling" /> tests, and the box to frame or pick an animated
    /// model by. Not covered: a pose set by hand beyond the clips (give such an instance
    /// <see cref="ModelInstance.NeverCull" />). Worked out once: the vertex part at load, the clips the first time either
    /// corner is read. (0, 0, 0) for a model that draws nothing.
    /// </summary>
    public Vector3 CullingBoundsMin
    {
        get
        {
            EnsureCullingBounds();
            return cullingBoundsMin;
        }
    }

    /// <summary>The maximum corner of the model's culling bounds (see <see cref="CullingBoundsMin" />).</summary>
    public Vector3 CullingBoundsMax
    {
        get
        {
            EnsureCullingBounds();
            return cullingBoundsMax;
        }
    }

    /// <summary>What was skipped or approximated while loading (unsupported primitive modes, undecodable images, approximated material extensions ...). Empty for a fully supported file.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>The nodes in an order where every parent precedes its children.</summary>
    internal int[] NodeOrder { get; }

    /// <summary>What one instance draws: every (node, primitive) of the scene's mesh nodes.</summary>
    internal ModelDrawItem[] DrawItems { get; }

    /// <summary>Where each node's morph weights start in an instance's weight array (-1 for none).</summary>
    internal int[] MorphWeightOffsets { get; }

    /// <summary>The total number of per-instance morph weights.</summary>
    internal int MorphWeightCount { get; }

    /// <summary>Where each skin's joints start in an instance's joint palette (index = skin index).</summary>
    internal int[] SkinPaletteOffsets { get; private set; }

    /// <summary>The most channels any clip has (sizes each playing state's key cursors).</summary>
    internal int MaxAnimationChannels { get; }

    /// <summary>The most floats one key value of any channel has (sizes the sampling buffer).</summary>
    internal int MaxAnimationComponents { get; }

    /// <summary>The number of joint matrices in an instance's palette (all skins).</summary>
    internal int PaletteSize { get; private set; }

    /// <summary>
    /// The mesh default weight baked into the vertex buffer for every per-instance morph weight slot (laid out like
    /// <see cref="MorphWeightOffsets" />): renderers apply <c>(weight - baked) * delta</c>.
    /// </summary>
    internal float[] BakedMorphWeights { get; private set; }

    /// <summary>True when at least one part the model draws has an alpha-blended material (drawn by <see cref="ModelRenderer.EndBlended()" />).</summary>
    public bool HasBlendedParts
    {
        get
        {
            foreach (ModelDrawItem item in DrawItems)
            {
                if (Meshes[item.Mesh].Primitives[item.Primitive].Material.IsTranslucent) return true;
            }

            return false;
        }
    }

    /// <summary>True when at least one part the model draws is opaque or alpha-tested (drawn by <see cref="ModelRenderer.EndOpaque" />).</summary>
    public bool HasOpaqueParts
    {
        get
        {
            foreach (ModelDrawItem item in DrawItems)
            {
                if (!Meshes[item.Mesh].Primitives[item.Primitive].Material.IsTranslucent) return true;
            }

            return false;
        }
    }

    /// <summary>The name of every animation clip in clip order (the index is the clip's index); null for an unnamed clip.</summary>
    public IReadOnlyList<string> AnimationNames
    {
        get
        {
            string[] names = new string[Animations.Count];
            for (int index = 0; index < names.Length; index++) names[index] = Animations[index].Name;
            return names;
        }
    }

    /// <summary>The name of every node in node order (the index is the node's index); null for an unnamed node.</summary>
    public IReadOnlyList<string> NodeNames
    {
        get
        {
            string[] names = new string[Nodes.Count];
            for (int index = 0; index < names.Length; index++) names[index] = Nodes[index].Name;
            return names;
        }
    }

    /// <summary>
    /// The nodes at least one animation clip moves (translation, rotation, scale or morph weights), each once, in node
    /// order. Read where they are on an instance with <see cref="ModelInstance.GetNodeWorldMatrix" />.
    /// </summary>
    public IReadOnlyList<int> AnimatedNodes
    {
        get
        {
            bool[] animated = new bool[Nodes.Count];
            foreach (ModelAnimation animation in Animations)
            {
                foreach (ModelAnimationChannel channel in animation.ChannelArray)
                {
                    if ((uint)channel.Node < (uint)animated.Length) animated[channel.Node] = true;
                }
            }

            List<int> nodes = new List<int>();
            for (int node = 0; node < animated.Length; node++)
            {
                if (animated[node]) nodes.Add(node);
            }

            return nodes;
        }
    }

    /// <summary>True once a renderer has made its GPU copy of the materials: from then on materials cannot change.</summary>
    internal bool MaterialsLocked { get; private set; }

    /// <summary>Marks the materials as read by a renderer (they cannot change any more).</summary>
    internal void LockMaterials() => MaterialsLocked = true;

    /// <summary>
    /// Puts a texture of the application's into one slot of a material, right after loading: the slot's sampler,
    /// texture-coordinate set and transform stay (an empty slot samples with linear filtering and repeat). The texture is
    /// added to <see cref="Textures" /> (once, however many slots use it) but NOT owned: dispose it after the model.
    /// Make base colour and emissive textures sRGB, the normal, metallic-roughness and occlusion textures linear; a
    /// normal texture turns normal mapping on, and an ORM texture goes into both
    /// <see cref="ModelTextureKind.MetallicRoughness" /> and <see cref="ModelTextureKind.Occlusion" />.
    /// </summary>
    /// <param name="material">The material's index in <see cref="Materials" />, or -1 for <see cref="DefaultMaterial" />.</param>
    /// <param name="kind">The slot.</param>
    /// <param name="texture">The texture (a single-sampled 2D texture with <see cref="TextureUsage.TextureBinding" />).</param>
    /// <exception cref="ArgumentOutOfRangeException">The material index is out of range, or the kind is not a slot.</exception>
    /// <exception cref="InvalidOperationException">A renderer has already drawn the model (its materials are read once, then fixed).</exception>
    public void SetMaterialTexture(int material, ModelTextureKind kind, GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        ThrowIfDisposed();
        ModelMaterial target = GetMaterial(material);
        if (MaterialsLocked)
        {
            throw new InvalidOperationException("Model.SetMaterialTexture on model '" + Label + "': a model renderer has drawn the model and holds its own copy of the materials. Put textures in right after loading, before the model is first drawn (to change a texture while drawing, use ModelRenderer.SetMaterialTextureOverride).");
        }

        if (!textures.Contains(texture)) textures.Add(texture);
        target.SetTextureSlot(kind, target.GetTextureSlot(kind).WithTexture(texture));
    }

    /// <summary>A material by index, -1 for the default material.</summary>
    /// <param name="material">The index.</param>
    /// <returns>The material.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is out of range.</exception>
    internal ModelMaterial GetMaterial(int material)
    {
        if (material == -1) return DefaultMaterial;
        if ((uint)material >= (uint)Materials.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(material), material, "The model has " + Materials.Count + " material(s), so there is no material " + material + "; pass an index below that, or -1 for the default material.");
        }

        return Materials[material];
    }

    /// <summary>Creates an instance in the rest pose.</summary>
    /// <returns>The instance.</returns>
    public ModelInstance CreateInstance()
    {
        ThrowIfDisposed();
        return new ModelInstance(this);
    }

    /// <summary>Creates an instance in the rest pose with a world transform.</summary>
    /// <param name="world">The model-to-world matrix.</param>
    /// <returns>The instance.</returns>
    public ModelInstance CreateInstance(Matrix4x4 world)
    {
        ModelInstance instance = CreateInstance();
        instance.World = world;
        return instance;
    }

    /// <summary>The index of the first animation with a name, or -1.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The index.</returns>
    public int FindAnimation(string name)
    {
        for (int index = 0; index < Animations.Count; index++)
        {
            if (string.Equals(Animations[index].Name, name, StringComparison.Ordinal)) return index;
        }

        return -1;
    }

    /// <summary>The index of the first node with a name, or -1.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The index.</returns>
    public int FindNode(string name)
    {
        for (int index = 0; index < Nodes.Count; index++)
        {
            if (string.Equals(Nodes[index].Name, name, StringComparison.Ordinal)) return index;
        }

        return -1;
    }

    /// <summary>The data the culling bounds are worked out from, with the given vertices and skin influences (empty: the parts' stored bounds stand in).</summary>
    /// <param name="vertices">The model's vertices as uploaded (all primitives).</param>
    /// <param name="skinVertices">The model's skin influences as uploaded.</param>
    /// <returns>The source.</returns>
    internal ModelBoundsSource CreateBoundsSource(ReadOnlyMemory<ModelVertex> vertices, ReadOnlyMemory<ModelSkinVertex> skinVertices) => new ModelBoundsSource
    {
        Nodes = Nodes,
        Meshes = Meshes,
        Skins = Skins,
        Animations = Animations,
        NodeOrder = NodeOrder,
        DrawItems = DrawItems,
        MorphWeightOffsets = MorphWeightOffsets,
        MorphWeightCount = MorphWeightCount,
        BakedMorphWeights = BakedMorphWeights,
        SkinPaletteOffsets = SkinPaletteOffsets,
        PaletteSize = PaletteSize,
        BoundsMin = BoundsMin,
        BoundsMax = BoundsMax,
        TriangleCount = TriangleCount,
        Vertices = vertices,
        SkinVertices = skinVertices,
    };

    /// <summary>
    /// The rest-pose bounds of a model's draw items (non-skinned primitives placed by their node's rest matrix, skinned
    /// ones as stored) and its triangle count; (0, 0, 0) twice when it draws no triangles.
    /// </summary>
    /// <param name="nodes">The nodes.</param>
    /// <param name="meshes">The meshes.</param>
    /// <param name="order">The nodes, parents first.</param>
    /// <param name="drawItems">The draw items.</param>
    /// <param name="min">The minimum corner.</param>
    /// <param name="max">The maximum corner.</param>
    /// <returns>The triangle count.</returns>
    internal static int ComputeRestBounds(IReadOnlyList<ModelNode> nodes, IReadOnlyList<ModelMesh> meshes, int[] order, ModelDrawItem[] drawItems, out Vector3 min, out Vector3 max)
    {
        Matrix4x4[] matrices = new Matrix4x4[nodes.Count];
        foreach (int node in order)
        {
            ModelNode data = nodes[node];
            Matrix4x4 local = data.HasFixedMatrix ? data.LocalMatrix : data.DefaultTransform.ToMatrix();
            matrices[node] = data.Parent >= 0 ? local * matrices[data.Parent] : local;
        }

        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        int triangles = 0;
        foreach (ModelDrawItem item in drawItems)
        {
            ModelPrimitive primitive = meshes[item.Mesh].Primitives[item.Primitive];
            triangles += primitive.TriangleCount;
            Matrix4x4 matrix = primitive.IsSkinned ? Matrix4x4.Identity : matrices[item.Node];
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = new Vector3(
                    (corner & 1) == 0 ? primitive.BoundsMin.X : primitive.BoundsMax.X,
                    (corner & 2) == 0 ? primitive.BoundsMin.Y : primitive.BoundsMax.Y,
                    (corner & 4) == 0 ? primitive.BoundsMin.Z : primitive.BoundsMax.Z);
                Vector3 transformed = Vector3.Transform(point, matrix);
                min = Vector3.Min(min, transformed);
                max = Vector3.Max(max, transformed);
            }
        }

        if (triangles == 0)
        {
            min = Vector3.Zero;
            max = Vector3.Zero;
        }

        return triangles;
    }

    private void EnsureCullingBounds()
    {
        if (cullingBoundsKnown) return;
        (cullingBoundsMin, cullingBoundsMax) = ModelBounds.Sample(CreateBoundsSource(default, default), boundsParts);
        boundsParts = null;
        cullingBoundsKnown = true;
    }

    private protected override void ReleaseNative()
    {
        for (int index = owned.Count - 1; index >= 0; index--) owned[index].Dispose();
        owned.Clear();
    }

    private void ComputePaletteAndMorphLayout()
    {
        int[] offsets = new int[Skins.Count];
        int size = 0;
        for (int skin = 0; skin < offsets.Length; skin++)
        {
            offsets[skin] = size;
            size += Skins[skin].JointCount;
        }

        SkinPaletteOffsets = offsets;
        PaletteSize = size;
        float[] baked = new float[MorphWeightCount];
        for (int node = 0; node < Nodes.Count; node++)
        {
            int offset = MorphWeightOffsets[node];
            if (offset < 0) continue;
            ReadOnlySpan<float> defaults = Meshes[Nodes[node].MeshIndex].DefaultMorphWeights.Span;
            defaults.CopyTo(baked.AsSpan(offset, defaults.Length));
        }

        BakedMorphWeights = baked;
    }

    private void ComputeBounds()
    {
        TriangleCount = ComputeRestBounds(Nodes, Meshes, NodeOrder, DrawItems, out Vector3 min, out Vector3 max);
        BoundsMin = min;
        BoundsMax = max;
    }
}

/// <summary>One (node, mesh primitive) pair an instance draws.</summary>
/// <param name="Node">The node index.</param>
/// <param name="Mesh">The mesh index.</param>
/// <param name="Primitive">The primitive index within the mesh.</param>
internal readonly record struct ModelDrawItem(int Node, int Mesh, int Primitive);

/// <summary>Everything the loader produces for a <see cref="Model" />.</summary>
internal sealed class ModelContent
{
    public string Name;
    public string Label;
    public string SourcePath;
    public ModelMesh[] Meshes;
    public ModelMaterial[] Materials;
    public ModelMaterial DefaultMaterial;
    public ModelNode[] Nodes;
    public int[] RootNodes;
    public ModelSkin[] Skins;
    public ModelAnimation[] Animations;
    public GpuTexture[] Textures;
    public GpuSampler[] Samplers;
    public GpuBuffer VertexBuffer;
    public GpuBuffer IndexBuffer;
    public IndexFormat IndexFormat;
    public GpuBuffer SkinBuffer;
    public int VertexCount;
    public int IndexCount;
    public string[] Warnings;
    public int[] NodeOrder;
    public ModelDrawItem[] DrawItems;
    public int[] MorphWeightOffsets;
    public int MorphWeightCount;
    public ReadOnlyMemory<ModelVertex> Vertices;
    public ReadOnlyMemory<ModelSkinVertex> SkinVertices;
}
