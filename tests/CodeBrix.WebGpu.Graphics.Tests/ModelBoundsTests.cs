using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Models;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The culling bounds hold EVERY pose an independent poser makes (the renderer's vertex arithmetic: morph, then the node
/// matrix or the weighted joint palette) at many more times than the bounds were sampled at - for made-up models that
/// move far (a long turn, a bending skin, a morph; host tests ported from the WebPlatform graphics crate's
/// model_bounds_tests.rs) and for this repository's glTF test models (GPU: read back from the loaded model).
/// </summary>
public class ModelBoundsTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public ModelBoundsTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    // ---- the independent poser ---------------------------------------------------------------------------------------

    /// <summary>The instance's morph weights at rest (each node's defaults), laid out as an instance does.</summary>
    private static float[] DefaultWeights(ModelBoundsSource source)
    {
        float[] weights = new float[source.MorphWeightCount];
        for (int node = 0; node < source.Nodes.Count; node++)
        {
            int offset = source.MorphWeightOffsets[node];
            if (offset < 0) continue;
            ReadOnlySpan<float> defaults = source.Nodes[node].DefaultMorphWeights.Span;
            for (int target = 0; target < defaults.Length && offset + target < weights.Length; target++) weights[offset + target] = defaults[target];
        }

        return weights;
    }

    /// <summary>The defaults with a clip's weight channels sampled at a time over them.</summary>
    private static float[] ClipWeights(ModelBoundsSource source, ModelAnimation clip, float time)
    {
        float[] weights = DefaultWeights(source);
        foreach (ModelAnimationChannel channel in clip.Channels.Where(c => c.Path == AnimationPath.Weights))
        {
            int offset = source.MorphWeightOffsets[channel.Node];
            if (offset < 0) continue;
            float[] value = new float[channel.ComponentCount];
            channel.Sample(time, value);
            for (int target = 0; target < value.Length && offset + target < weights.Length; target++) weights[offset + target] = value[target];
        }

        return weights;
    }

    /// <summary>
    /// Every vertex the renderer draws for these local transforms and morph weights, in model space: position + (weight
    /// - baked) x delta per target, then the node's matrix, or for a skinned primitive the weighted sum of its joints'
    /// palette matrices.
    /// </summary>
    private static List<Vector3> PosedVertices(ModelBoundsSource source, NodeTransform[] locals, float[] weights)
    {
        Matrix4x4[] matrices = new Matrix4x4[source.Nodes.Count];
        ModelBounds.PoseMatrices(source.Nodes, source.NodeOrder, locals, matrices);
        Matrix4x4[] palette = new Matrix4x4[source.PaletteSize];
        for (int skin = 0; skin < source.Skins.Count; skin++)
        {
            ModelSkin data = source.Skins[skin];
            for (int joint = 0; joint < data.JointCount; joint++)
            {
                Matrix4x4 inverseBind = joint < data.InverseBindMatrices.Length ? data.InverseBindMatrices.Span[joint] : Matrix4x4.Identity;
                palette[source.SkinPaletteOffsets[skin] + joint] = inverseBind * matrices[data.Joints.Span[joint]];
            }
        }

        ReadOnlySpan<ModelVertex> vertices = source.Vertices.Span;
        ReadOnlySpan<ModelSkinVertex> influences = source.SkinVertices.Span;
        List<Vector3> points = new List<Vector3>();
        foreach (ModelDrawItem item in source.DrawItems)
        {
            ModelPrimitive primitive = source.Meshes[item.Mesh].Primitives[item.Primitive];
            ModelNode node = source.Nodes[item.Node];
            int offset = source.MorphWeightOffsets[item.Node];
            for (int vertex = 0; vertex < primitive.VertexCount; vertex++)
            {
                Vector3 point = vertices[primitive.BaseVertex + vertex].Position;
                if (offset >= 0)
                {
                    int targets = Math.Min(primitive.MorphTargets.Count, node.DefaultMorphWeights.Length);
                    for (int target = 0; target < targets; target++)
                    {
                        ReadOnlySpan<Vector3> deltas = primitive.MorphTargets[target].PositionDeltas.Span;
                        if (vertex < deltas.Length) point += deltas[vertex] * (weights[offset + target] - source.BakedMorphWeights[offset + target]);
                    }
                }

                int skin = node.SkinIndex;
                if (skin >= 0 && skin < source.Skins.Count && primitive.IsSkinned)
                {
                    ModelSkinVertex influence = influences[primitive.SkinBaseVertex + vertex];
                    int[] joints = { influence.Joint0, influence.Joint1, influence.Joint2, influence.Joint3 };
                    float[] jointWeights = { influence.Weights.X, influence.Weights.Y, influence.Weights.Z, influence.Weights.W };
                    Vector3 skinned = Vector3.Zero;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        if (jointWeights[slot] > 0f) skinned += Vector3.Transform(point, palette[source.SkinPaletteOffsets[skin] + joints[slot]]) * jointWeights[slot];
                    }

                    point = skinned;
                }
                else
                {
                    point = Vector3.Transform(point, matrices[item.Node]);
                }

                points.Add(point);
            }
        }

        return points;
    }

    /// <summary>
    /// Asserts that the model's culling bounds hold every vertex of the rest pose and of every clip sampled
    /// <paramref name="samples" /> times evenly (and at every key), each with the clip's own weights, every weight 0 and
    /// every weight 1. Returns the bounds and the box of everything posed.
    /// </summary>
    private static (BoundsBox Bounds, BoundsBox Reached) AssertHoldsEveryPose(ModelBoundsSource source, int samples, string name)
    {
        (Vector3 min, Vector3 max) = ModelBounds.CullingBounds(source);
        float tolerance = 1e-4f * (1f + (max - min).Length());
        BoundsBox reached = BoundsBox.Empty;
        void Check(List<Vector3> points, string what)
        {
            foreach (Vector3 point in points)
            {
                reached.AddPoint(point);
                bool inside = point.X >= min.X - tolerance && point.Y >= min.Y - tolerance && point.Z >= min.Z - tolerance && point.X <= max.X + tolerance && point.Y <= max.Y + tolerance && point.Z <= max.Z + tolerance;
                inside.Should().BeTrue("model '" + name + "': " + what + " puts a vertex at " + point + ", outside the culling bounds " + min + ".." + max);
            }
        }

        NodeTransform[] rest = source.Nodes.Select(n => n.DefaultTransform).ToArray();
        float[] ones = Enumerable.Repeat(1f, source.MorphWeightCount).ToArray();
        float[] zeros = new float[source.MorphWeightCount];
        // Without morph targets the three weight sets are the same (empty): one pose each is enough.
        float[][] restWeights = source.MorphWeightCount == 0 ? new[] { zeros } : new[] { DefaultWeights(source), ones, zeros };
        foreach (float[] weights in restWeights) Check(PosedVertices(source, rest, weights), "the rest pose");
        foreach (ModelAnimation clip in source.Animations)
        {
            float duration = clip.Duration;
            List<float> times = Enumerable.Range(0, samples + 1).Select(i => duration * i / samples).ToList();
            foreach (ModelAnimationChannel channel in clip.Channels) times.AddRange(channel.Times.ToArray());
            foreach (float time in times)
            {
                NodeTransform[] locals = (NodeTransform[])rest.Clone();
                ModelBounds.ApplyClip(clip, time, locals);
                float[][] clipWeights = source.MorphWeightCount == 0 ? new[] { zeros } : new[] { ClipWeights(source, clip, time), ones, zeros };
                foreach (float[] weights in clipWeights) Check(PosedVertices(source, locals, weights), "clip " + clip.Index + " at " + time + " s");
            }
        }

        return (new BoundsBox(min, max), reached);
    }

    // ---- made-up models ----------------------------------------------------------------------------------------------

    private static ModelVertex Vertex(Vector3 position) => new ModelVertex { Position = position };

    private static ModelPrimitive Primitive(int baseVertex, Vector3[] positions, bool skinned, ModelMorphTarget[] morphTargets = null)
    {
        BoundsBox bounds = BoundsBox.Empty;
        foreach (Vector3 position in positions) bounds.AddPoint(position);
        return new ModelPrimitive { IndexCount = 3, BaseVertex = baseVertex, VertexCount = positions.Length, SkinBaseVertex = skinned ? 0 : -1, BoundsMin = bounds.Min, BoundsMax = bounds.Max, MorphTargets = morphTargets ?? Array.Empty<ModelMorphTarget>() };
    }

    private static ModelNode Node(int index, int parent, int mesh, int skin, NodeTransform transform, float[] morphWeights = null) => new ModelNode(index, null)
    {
        Parent = parent,
        MeshIndex = mesh,
        SkinIndex = skin,
        DefaultTransform = transform,
        LocalMatrix = transform.ToMatrix(),
        DefaultMorphWeights = morphWeights ?? Array.Empty<float>(),
        InScene = true,
    };

    /// <summary>A bounds source for made-up data, with the layout worked out as the loader and <see cref="Model" /> do.</summary>
    private static ModelBoundsSource Source(ModelNode[] nodes, ModelMesh[] meshes, ModelSkin[] skins, ModelAnimation[] clips, ModelVertex[] vertices, ModelSkinVertex[] skinVertices)
    {
        List<int> order = new List<int>();
        while (order.Count < nodes.Length)
        {
            foreach (ModelNode node in nodes)
            {
                if (!order.Contains(node.Index) && (node.Parent < 0 || order.Contains(node.Parent))) order.Add(node.Index);
            }
        }

        List<ModelDrawItem> draws = new List<ModelDrawItem>();
        int[] morphOffsets = Enumerable.Repeat(-1, nodes.Length).ToArray();
        int morphCount = 0;
        foreach (int index in order)
        {
            ModelNode node = nodes[index];
            if (node.MeshIndex < 0) continue;
            ModelMesh mesh = meshes[node.MeshIndex];
            if (mesh.MorphTargetCount > 0)
            {
                morphOffsets[index] = morphCount;
                morphCount += mesh.MorphTargetCount;
            }

            for (int primitive = 0; primitive < mesh.Primitives.Count; primitive++) draws.Add(new ModelDrawItem(index, mesh.Index, primitive));
        }

        float[] baked = new float[morphCount];
        for (int index = 0; index < nodes.Length; index++)
        {
            if (morphOffsets[index] >= 0) meshes[nodes[index].MeshIndex].DefaultMorphWeights.Span.CopyTo(baked.AsSpan(morphOffsets[index]));
        }

        int[] paletteOffsets = new int[skins.Length];
        int palette = 0;
        for (int skin = 0; skin < skins.Length; skin++)
        {
            paletteOffsets[skin] = palette;
            palette += skins[skin].JointCount;
        }

        int[] orderArray = order.ToArray();
        ModelDrawItem[] drawArray = draws.ToArray();
        int triangles = Model.ComputeRestBounds(nodes, meshes, orderArray, drawArray, out Vector3 min, out Vector3 max);
        return new ModelBoundsSource
        {
            Nodes = nodes,
            Meshes = meshes,
            Skins = skins,
            Animations = clips,
            NodeOrder = orderArray,
            DrawItems = drawArray,
            MorphWeightOffsets = morphOffsets,
            MorphWeightCount = morphCount,
            BakedMorphWeights = baked,
            SkinPaletteOffsets = paletteOffsets,
            PaletteSize = palette,
            BoundsMin = min,
            BoundsMax = max,
            TriangleCount = triangles,
            Vertices = vertices,
            SkinVertices = skinVertices,
        };
    }

    private static ModelAnimationChannel RotationChannel(int node, AnimationInterpolation interpolation, float[] times, params Quaternion[] rotations)
    {
        float[] values = interpolation == AnimationInterpolation.CubicSpline
            ? rotations.SelectMany(q => new[] { 0f, 0f, 0f, 0f, q.X, q.Y, q.Z, q.W, 0f, 0f, 0f, 0f }).ToArray()
            : rotations.SelectMany(q => new[] { q.X, q.Y, q.Z, q.W }).ToArray();
        return new ModelAnimationChannel(node, AnimationPath.Rotation, interpolation, times, values, 4);
    }

    private static Vector3[] Cube(Vector3 center, float half) =>
        Enumerable.Range(0, 8).Select(c => center + new Vector3((c & 1) == 0 ? -half : half, (c & 2) == 0 ? -half : half, (c & 4) == 0 ? -half : half)).ToArray();

    /// <summary>
    /// A root that turns 170 degrees about z between two keys carries a cube 2 m out on x round a half circle: the cube
    /// passes y = 2.5 at 90 degrees, which neither key reaches. Public for the culling tests of the draw plan.
    /// </summary>
    internal static ModelBoundsSource Arm(AnimationInterpolation interpolation)
    {
        Vector3[] positions = Cube(Vector3.Zero, 0.5f);
        ModelMesh mesh = new ModelMesh(0, null, new[] { Primitive(0, positions, false) }, Array.Empty<float>());
        ModelNode[] nodes = { Node(0, -1, -1, -1, NodeTransform.Identity), Node(1, 0, 0, -1, new NodeTransform(new Vector3(2, 0, 0), Quaternion.Identity, Vector3.One)) };
        nodes[0].Children = new[] { 1 };
        ModelAnimationChannel turn = RotationChannel(0, interpolation, new[] { 0f, 1f }, Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 170f * MathF.PI / 180f));
        ModelAnimation clip = new ModelAnimation(0, "turn", new[] { turn });
        return Source(nodes, new[] { mesh }, Array.Empty<ModelSkin>(), new[] { clip }, positions.Select(Vertex).ToArray(), Array.Empty<ModelSkinVertex>());
    }

    [Fact]
    public void CullingBounds_of_a_model_without_clips_or_morph_targets_are_its_rest_bounds()
    {
        //Arrange
        Vector3[] positions = { Vector3.Zero, Vector3.UnitX, Vector3.UnitY };
        ModelMesh mesh = new ModelMesh(0, null, new[] { Primitive(0, positions, false) }, Array.Empty<float>());
        ModelBoundsSource source = Source(new[] { Node(0, -1, 0, -1, new NodeTransform(new Vector3(1, 2, 3), Quaternion.Identity, Vector3.One)) }, new[] { mesh }, Array.Empty<ModelSkin>(), Array.Empty<ModelAnimation>(), positions.Select(Vertex).ToArray(), Array.Empty<ModelSkinVertex>());

        //Act
        (Vector3 Min, Vector3 Max) bounds = ModelBounds.CullingBounds(source);

        //Assert
        bounds.Should().Be((source.BoundsMin, source.BoundsMax));
        AssertHoldsEveryPose(source, 1, "triangle");
    }

    [Fact]
    public void CullingBounds_follow_a_long_turn_between_two_keys_round_its_arc()
    {
        foreach (AnimationInterpolation interpolation in new[] { AnimationInterpolation.Linear, AnimationInterpolation.CubicSpline })
        {
            //Arrange
            ModelBoundsSource source = Arm(interpolation);

            //Act
            List<float> times = ModelBounds.SampleTimes(source.Animations[0]);
            (BoundsBox bounds, BoundsBox reached) = AssertHoldsEveryPose(source, 1000, "arm");

            //Assert - the interval is split so that no step turns more than the limit
            ((float)times.Count).Should().BeGreaterThanOrEqualTo(170f * MathF.PI / 180f / ModelBounds.MaxSampleTurn);
            reached.Max.Y.Should().BeGreaterThan(2.49f);
            bounds.Max.Y.Should().BeLessThan(2.5f * 1.1f, bounds.ToString());
        }
    }

    [Fact]
    public void CullingBounds_cover_a_skin_that_bends_round_its_moving_joints()
    {
        //Arrange - a column of vertices from y = 0 to 2 on a two-joint skin: joint 0 (node 1) at the origin, joint 1
        // (node 2) at y = 1 under it. Clip 0 bends joint 1 by 150 degrees; clip 1 moves the skeleton 3 m along x by STEP.
        Vector3[] positions = Enumerable.Range(0, 9).SelectMany(i => new[] { new Vector3(-0.1f, i * 0.25f, 0), new Vector3(0.1f, i * 0.25f, 0) }).ToArray();
        ModelSkinVertex[] influences = positions.Select(p => p.Y < 0.9f
            ? new ModelSkinVertex { Joint0 = 0, Weights = new Vector4(1, 0, 0, 0) }
            : p.Y < 1.1f ? new ModelSkinVertex { Joint0 = 0, Joint1 = 1, Weights = new Vector4(0.5f, 0.5f, 0, 0) } : new ModelSkinVertex { Joint0 = 1, Weights = new Vector4(1, 0, 0, 0) }).ToArray();
        ModelMesh mesh = new ModelMesh(0, null, new[] { Primitive(0, positions, true) }, Array.Empty<float>());
        ModelNode[] nodes = { Node(0, -1, 0, 0, NodeTransform.Identity), Node(1, -1, -1, -1, NodeTransform.Identity), Node(2, 1, -1, -1, new NodeTransform(Vector3.UnitY, Quaternion.Identity, Vector3.One)) };
        nodes[1].Children = new[] { 2 };
        ModelSkin skin = new ModelSkin(0, null, new[] { 1, 2 }, new[] { Matrix4x4.Identity, Matrix4x4.CreateTranslation(-Vector3.UnitY) }, 1);
        ModelAnimation bend = new ModelAnimation(0, "bend", new[] { RotationChannel(2, AnimationInterpolation.Linear, new[] { 0f, 0.5f, 1f }, Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 150f * MathF.PI / 180f), Quaternion.Identity) });
        ModelAnimation slide = new ModelAnimation(1, "slide", new[] { new ModelAnimationChannel(1, AnimationPath.Translation, AnimationInterpolation.Step, new[] { 0f, 1f }, new[] { 0f, 0f, 0f, 3f, 0f, 0f }, 3) });
        ModelBoundsSource source = Source(nodes, new[] { mesh }, new[] { skin }, new[] { bend, slide }, positions.Select(Vertex).ToArray(), influences);

        //Act
        (BoundsBox bounds, BoundsBox reached) = AssertHoldsEveryPose(source, 600, "bending");

        //Assert - the bent tip reaches to the left and the slide 3 m to the right
        (reached.Min.X < -0.4f && reached.Max.X > 3f).Should().BeTrue(reached.ToString());
        (bounds.Max.X < 3.1f * 1.2f && bounds.Min.X > -2f).Should().BeTrue(bounds.ToString());
    }

    [Fact]
    public void CullingBounds_count_morph_targets_at_full_weight_and_no_clips_means_no_margin()
    {
        //Arrange - a quad whose one target lifts vertex 3 by 2 m along z; the default weight 0.25 is baked into the vertex buffer (vertex 3 stored at z = 0.5)
        Vector3[] positions = { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new Vector3(1, 1, 0.5f) };
        ModelMorphTarget target = new ModelMorphTarget(new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero, new Vector3(0, 0, 2) }, Array.Empty<Vector3>(), Array.Empty<Vector3>());
        ModelMesh mesh = new ModelMesh(0, null, new[] { Primitive(0, positions, false, new[] { target }) }, new[] { 0.25f });
        ModelBoundsSource source = Source(new[] { Node(0, -1, 0, -1, NodeTransform.Identity, new[] { 0.25f }) }, new[] { mesh }, Array.Empty<ModelSkin>(), Array.Empty<ModelAnimation>(), positions.Select(Vertex).ToArray(), Array.Empty<ModelSkinVertex>());

        //Act
        AssertHoldsEveryPose(source, 1, "lift");
        (Vector3 Min, Vector3 Max) bounds = ModelBounds.CullingBounds(source);

        //Assert - weight 1: z = 0.5 + 0.75 * 2 = 2; weight 0: z = 0.5 - 0.25 * 2 = 0. Exact: no clips, no margin.
        bounds.Should().Be((Vector3.Zero, new Vector3(1, 1, 2)));
        (source.BoundsMin, source.BoundsMax).Should().Be((Vector3.Zero, new Vector3(1, 1, 0.5f)));
    }

    [Fact]
    public void Measure_without_vertices_falls_back_to_the_stored_bounds_and_still_holds_every_pose()
    {
        //Arrange - the morphed quad again, its vertices not at hand: the stored box widened by every target's reach
        Vector3[] positions = { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new Vector3(1, 1, 0.5f) };
        ModelMorphTarget target = new ModelMorphTarget(new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero, new Vector3(0, 0, 2) }, Array.Empty<Vector3>(), Array.Empty<Vector3>());
        ModelMesh mesh = new ModelMesh(0, null, new[] { Primitive(0, positions, false, new[] { target }) }, new[] { 0.25f });
        ModelBoundsSource source = Source(new[] { Node(0, -1, 0, -1, NodeTransform.Identity, new[] { 0.25f }) }, new[] { mesh }, Array.Empty<ModelSkin>(), Array.Empty<ModelAnimation>(), positions.Select(Vertex).ToArray(), Array.Empty<ModelSkinVertex>());
        ModelBoundsSource withoutVertices = Source(new[] { Node(0, -1, 0, -1, NodeTransform.Identity, new[] { 0.25f }) }, new[] { mesh }, Array.Empty<ModelSkin>(), Array.Empty<ModelAnimation>(), Array.Empty<ModelVertex>(), Array.Empty<ModelSkinVertex>());

        //Act
        (Vector3 Min, Vector3 Max) exact = ModelBounds.CullingBounds(source);
        (Vector3 Min, Vector3 Max) coarse = ModelBounds.CullingBounds(withoutVertices);

        //Assert - the coarse box holds the exact one
        (coarse.Min.X <= exact.Min.X && coarse.Min.Y <= exact.Min.Y && coarse.Min.Z <= exact.Min.Z).Should().BeTrue();
        (coarse.Max.X >= exact.Max.X && coarse.Max.Y >= exact.Max.Y && coarse.Max.Z >= exact.Max.Z).Should().BeTrue();
        coarse.Should().Be((new Vector3(0, 0, -0.5f), new Vector3(1, 1, 2)));
    }

    [Fact]
    public void BoundsBox_places_and_grows_as_boxes()
    {
        //Arrange
        BoundsBox bounds = BoundsBox.Empty;

        //Act and Assert
        bounds.IsEmpty.Should().BeTrue();
        bounds.Add(BoundsBox.Empty);
        bounds.IsEmpty.Should().BeTrue();
        bounds.AddPoint(Vector3.One);
        bounds.Add(new BoundsBox(Vector3.Zero, new Vector3(0.5f)));
        bounds.Should().Be(new BoundsBox(Vector3.Zero, Vector3.One));

        // A quarter turn about z of the unit box at the origin: x from -1 to 0.
        BoundsBox turned = bounds.Transformed(Matrix4x4.CreateRotationZ(MathF.PI / 2f));
        Vector3.Distance(turned.Min, new Vector3(-1, 0, 0)).Should().BeLessThan(1e-6f, turned.ToString());
        Vector3.Distance(turned.Max, new Vector3(0, 1, 1)).Should().BeLessThan(1e-6f, turned.ToString());
        BoundsBox.Empty.Transformed(Matrix4x4.Identity).IsEmpty.Should().BeTrue();
    }

    // ---- this repository's glTF test models (GPU: loaded, then read back) --------------------------------------------

    private static IEnumerable<string> TestModelFiles()
    {
        string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        return Directory.EnumerateFiles(assets, "*.glb", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(assets, "*.gltf", SearchOption.AllDirectories)).OrderBy(f => f, StringComparer.Ordinal);
    }

    [Fact]
    public void CullingBoundsMin_and_Max_of_the_test_models_hold_every_pose_and_equal_the_one_step_result()
    {
        //Arrange
        gpu.RequireDevice();
        int checkedModels = 0;
        int moving = 0;
        foreach (string file in TestModelFiles())
        {
            using Model model = gpu.Context.LoadModel(file, new ModelLoadOptions { LoadTextures = false });
            ModelVertex[] vertices = model.VertexCount > 0 ? model.VertexBuffer.Read<ModelVertex>(model.VertexCount) : Array.Empty<ModelVertex>();
            ModelSkinVertex[] skin = model.SkinBuffer != null ? model.SkinBuffer.Read<ModelSkinVertex>() : Array.Empty<ModelSkinVertex>();
            ModelBoundsSource source = model.CreateBoundsSource(vertices, skin);

            //Act
            (BoundsBox bounds, BoundsBox reached) = AssertHoldsEveryPose(source, 60, Path.GetFileName(file));

            //Assert - the two-step result (vertex pass at load, clips on first use) is the one-step result exactly
            (model.CullingBoundsMin, model.CullingBoundsMax).Should().Be((bounds.Min, bounds.Max), file);
            (bounds.Min.X <= model.BoundsMin.X && bounds.Min.Y <= model.BoundsMin.Y && bounds.Min.Z <= model.BoundsMin.Z).Should().BeTrue(file);
            (bounds.Max.X >= model.BoundsMax.X && bounds.Max.Y >= model.BoundsMax.Y && bounds.Max.Z >= model.BoundsMax.Z).Should().BeTrue(file);
            if (model.Animations.Count > 0)
            {
                // Conservative, not absurd: no wider than twice what the poses reach, per axis (plus the margin's share of
                // the diagonal, for a flat model).
                moving++;
                Vector3 size = reached.Max - reached.Min;
                Vector3 grown = bounds.Max - bounds.Min;
                float slack = size.Length() * 0.1f;
                (grown.X <= (size.X * 2f) + slack && grown.Y <= (size.Y * 2f) + slack && grown.Z <= (size.Z * 2f) + slack).Should().BeTrue(file + ": " + bounds + " against " + reached);
            }
            else if (model.Skins.Count == 0 && model.MorphWeightCount == 0)
            {
                // Its exact box, up to the rounding of placing a part's box by its node matrix.
                Vector3.Distance(model.CullingBoundsMin, model.BoundsMin).Should().BeLessThan(1e-5f, file + " has no clips, skins or morph targets");
                Vector3.Distance(model.CullingBoundsMax, model.BoundsMax).Should().BeLessThan(1e-5f, file + " has no clips, skins or morph targets");
            }

            checkedModels++;
        }

        checkedModels.Should().BeGreaterThan(3);
        moving.Should().BeGreaterThan(0, "the archer plays clips");
        gpu.Context.TakeErrors().Should().BeEmpty();
    }
}
