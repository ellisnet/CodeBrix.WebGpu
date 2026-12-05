using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The CPU planning of the model renderer's finishing step (host tests ported from the WebPlatform graphics crate's
/// model_draw_plan.rs, plus this renderer's rest-pose sort and one-pass default): runs of plain instances, mirrored,
/// faded, hidden-node and dithered instances, the back-to-front blend list with its two-pass back/front draws, the
/// current-pose sort keys and the shadow-pass draws.
/// </summary>
public class ModelDrawPlanTests
{
    private static PbrDraw Part(int node, bool blend, Vector3 center) => new PbrDraw
    {
        Material = -1,
        Features = blend ? PbrFeatures.AlphaBlend : PbrFeatures.None,
        Node = node,
        Blend = blend,
        Center = center,
        IndexCount = 3,
    };

    private static PbrDraw TwoSided(int node, Vector3 center) => Part(node, true, center) with { Features = PbrFeatures.AlphaBlend | PbrFeatures.DoubleSided };

    /// <summary>A bucket of instances of a model with <paramref name="nodes" /> nodes at the given worlds (identity nodes, no skin, no weights).</summary>
    private static ModelBucket Bucket(int nodes, params Matrix4x4[] worlds) => Bucket(nodes, 0, 0, worlds);

    private static ModelBucket Bucket(int nodes, int palette, int weights, params Matrix4x4[] worlds)
    {
        ModelBucket bucket = new ModelBucket(nodes, palette, weights);
        foreach (Matrix4x4 world in worlds) bucket.Add(world, InstanceLook.Plain);
        return bucket;
    }

    private static PlanModel Model(PbrDraw[] draws, int nodes, int palette = 0, int weights = 0, Vector3[] shifts = null) =>
        new PlanModel(draws, nodes, palette, weights, shifts ?? Array.Empty<Vector3>());

    /// <summary>Plans one bucket with the camera at the origin looking down -Z (depth = -z).</summary>
    private static ModelDrawPlan Plan(ModelBucket bucket, PlanModel model, bool twoPass = true, bool currentPose = true, int shadowPasses = 0)
    {
        ModelDrawPlan plan = new ModelDrawPlan();
        plan.Make(new List<ModelBucket> { bucket }, new List<PlanModel> { model }, 1, Vector3.Zero, -Vector3.UnitZ, twoPass, currentPose, shadowPasses);
        return plan;
    }

    private static Matrix4x4 At(float x, float y, float z) => Matrix4x4.CreateTranslation(x, y, z);

    [Fact]
    public void plain_opaque_instances_of_a_model_are_one_draw_per_primitive()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero), Part(1, false, Vector3.Zero) };
        Matrix4x4[] worlds = Enumerable.Range(0, 5).Select(i => At(i, 0, -5)).ToArray();

        //Act
        ModelDrawPlan plan = Plan(Bucket(2, worlds), Model(draws, 2));

        //Assert
        plan.InstanceCount.Should().Be(5);
        plan.OpaqueCount.Should().Be(2);
        plan.Opaque[0].Should().Be(new PlannedDraw(0, 0, 0, 5, false, false, FaceSide.Both, false));
        plan.BlendedCount.Should().Be(0);
    }

    [Fact]
    public void a_model_that_mixes_both_has_opaque_and_blended_draws()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero), Part(0, true, Vector3.Zero) };

        //Act
        ModelDrawPlan plan = Plan(Bucket(1, Matrix4x4.Identity, At(0, 0, -3)), Model(draws, 1));

        //Assert
        plan.OpaqueCount.Should().Be(1);
        plan.Opaque[0].Draw.Should().Be(0);
        plan.Opaque[0].Count.Should().Be(2u);
        plan.BlendedCount.Should().Be(2);
        plan.BlendedDraws.ToArray().All(d => d.Draw == 1 && d.Count == 1 && !d.Faded).Should().BeTrue();
        plan.Blended[0].FirstInstance.Should().Be(1u, "back to front: the instance at z = -3 first");
    }

    [Fact]
    public void a_hidden_node_drops_its_draws_and_its_descendants_for_that_instance_only()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero), Part(1, false, Vector3.Zero), Part(1, true, Vector3.Zero) };
        ModelBucket bucket = Bucket(2, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity);
        bucket.HiddenSpan(0)[1] = true;
        bucket.HasHidden[0] = true;

        //Act
        ModelDrawPlan plan = Plan(bucket, Model(draws, 2));

        //Assert - node 0's part: all three in one run; node 1's: the two others, still one run (the instance with a hidden node goes last)
        PlannedDraw[] node0 = plan.OpaqueDraws.ToArray().Where(d => d.Draw == 0).ToArray();
        PlannedDraw[] node1 = plan.OpaqueDraws.ToArray().Where(d => d.Draw == 1).ToArray();
        node0.Length.Should().Be(1);
        node0[0].Count.Should().Be(3u);
        node1.Length.Should().Be(1);
        (node1[0].FirstInstance, node1[0].Count).Should().Be((0u, 2u));
        plan.BlendedCount.Should().Be(2);
        plan.BlendedDraws.ToArray().All(d => d.FirstInstance != 2).Should().BeTrue();
    }

    [Fact]
    public void an_instance_below_alpha_one_is_drawn_with_the_blended_parts()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero) };
        ModelBucket bucket = Bucket(1, At(0, 0, -2), At(0, 0, -9));
        bucket.Looks[0] = new InstanceLook(new Vector4(1, 1, 1, 0.5f), 2f, true, 0);

        //Act
        ModelDrawPlan plan = Plan(bucket, Model(draws, 1));

        //Assert - the faded instance went after the plain one; its record carries the look
        plan.OpaqueCount.Should().Be(1);
        plan.Opaque[0].Count.Should().Be(1u);
        plan.BlendedCount.Should().Be(1);
        plan.Blended[0].Faded.Should().BeTrue();
        PbrInstance record = plan.Instances[plan.Blended[0].FirstInstance];
        record.Tint.W.Should().Be(0.5f);
        record.Emissive.Should().Be(2f);
    }

    [Fact]
    public void mirrored_instances_run_after_the_others()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero) };
        Matrix4x4 mirror = Matrix4x4.CreateScale(-1, 1, 1);

        //Act
        ModelDrawPlan plan = Plan(Bucket(1, mirror, Matrix4x4.Identity, mirror, Matrix4x4.Identity), Model(draws, 1));

        //Assert
        plan.OpaqueDraws.ToArray().Should().Equal(new PlannedDraw(0, 0, 0, 2, false, false, FaceSide.Both, false), new PlannedDraw(0, 0, 2, 2, true, false, FaceSide.Both, false));
    }

    [Fact]
    public void a_morph_that_moves_a_part_changes_the_draw_order()
    {
        //Arrange - two blended parts at z = -5 (A) and z = -4 (B); A's one morph target moves its centre 3 m towards the camera
        PbrDraw a = Part(0, true, new Vector3(0, 0, -5)) with { MorphTargets = 1 };
        PbrDraw b = Part(0, true, new Vector3(0, 0, -4));
        PbrDraw[] draws = { a, b };
        Vector3[] shifts = { new Vector3(0, 0, 3) };
        int[] Order(float weight)
        {
            ModelBucket bucket = Bucket(1, 0, 1, Matrix4x4.Identity);
            bucket.WeightSpan(0)[0] = weight;
            return Plan(bucket, Model(draws, 1, 0, 1, shifts)).BlendedDraws.ToArray().Select(d => d.Draw).ToArray();
        }

        //Act / Assert - at weight 1 A sits at z = -2, in front of B
        Order(0f).Should().Equal(0, 1);
        Order(1f).Should().Equal(1, 0);
    }

    [Fact]
    public void a_skinned_part_follows_the_average_of_its_joints()
    {
        //Arrange - a skinned blended part (rest centre z = -5) and a plain blended part at z = -4
        PbrDraw skinned = Part(0, true, new Vector3(0, 0, -5)) with { Skinned = true, SkinPaletteStart = 0, SkinJointCount = 2 };
        PbrDraw plain = Part(0, true, new Vector3(0, 0, -4));
        PbrDraw[] draws = { skinned, plain };
        int[] Order(Matrix4x4 first, Matrix4x4 second)
        {
            ModelBucket bucket = Bucket(1, 2, 0, Matrix4x4.Identity);
            bucket.PaletteSpan(0)[0] = first;
            bucket.PaletteSpan(0)[1] = second;
            return Plan(bucket, Model(draws, 1, 2)).BlendedDraws.ToArray().Select(d => d.Draw).ToArray();
        }

        Matrix4x4 moved = At(0, 0, 4);

        //Act / Assert - rest pose: the skinned part is further; both joints moved 4 m: z = -1; one joint moved: z = -3, still in front
        Order(Matrix4x4.Identity, Matrix4x4.Identity).Should().Equal(0, 1);
        Order(moved, moved).Should().Equal(1, 0);
        Order(moved, Matrix4x4.Identity).Should().Equal(1, 0);
    }

    [Fact]
    public void the_rest_pose_sort_ignores_morph_weights_and_joints()
    {
        //Arrange - the two cases above, sorted with the current-pose option OFF (this renderer's default)
        PbrDraw morphing = Part(0, true, new Vector3(0, 0, -5)) with { MorphTargets = 1 };
        PbrDraw skinned = Part(0, true, new Vector3(0, 0, -5)) with { Skinned = true, SkinPaletteStart = 0, SkinJointCount = 1 };
        PbrDraw plain = Part(0, true, new Vector3(0, 0, -4));
        ModelBucket morphBucket = Bucket(1, 0, 1, Matrix4x4.Identity);
        morphBucket.WeightSpan(0)[0] = 1f;
        ModelBucket skinBucket = Bucket(1, 1, 0, Matrix4x4.Identity);
        skinBucket.PaletteSpan(0)[0] = At(0, 0, 4);

        //Act
        int[] morphOrder = Plan(morphBucket, Model(new[] { morphing, plain }, 1, 0, 1, new[] { new Vector3(0, 0, 3) }), currentPose: false).BlendedDraws.ToArray().Select(d => d.Draw).ToArray();
        int[] skinOrder = Plan(skinBucket, Model(new[] { skinned, plain }, 1, 1), currentPose: false).BlendedDraws.ToArray().Select(d => d.Draw).ToArray();

        //Assert - both still sorted by their rest centres (z = -5 first)
        morphOrder.Should().Equal(0, 1);
        skinOrder.Should().Equal(0, 1);
    }

    [Fact]
    public void BlendCenter_combines_morph_shift_and_node_matrix()
    {
        //Arrange
        PbrDraw draw = Part(1, true, new Vector3(1, 0, 0)) with { MorphShiftStart = 1, MorphWeightStart = 2, MorphTargets = 2 };
        Matrix4x4[] nodes = { Matrix4x4.Identity, At(0, 10, 0) };
        Vector3[] shifts = { new Vector3(100), Vector3.UnitX, Vector3.UnitZ };
        float[] weights = { 9f, 9f, 0.5f, 2f };

        //Act
        Vector3 center = ModelDrawPlan.BlendCenter(draw, nodes, ReadOnlySpan<Matrix4x4>.Empty, weights, shifts);

        //Assert
        center.Should().Be(new Vector3(1.5f, 10, 2));
    }

    private static (int Draw, FaceSide Side)[] Sides(ModelDrawPlan plan) => plan.BlendedDraws.ToArray().Select(d => (d.Draw, d.Side)).ToArray();

    [Fact]
    public void a_blended_double_sided_part_is_drawn_back_faces_then_front_faces_in_its_place()
    {
        //Arrange - far (z = -9) and near (z = -1) two-sided parts, a one-sided blended part between, an opaque double-sided part
        PbrDraw opaqueTwoSided = Part(0, false, Vector3.Zero) with { Features = PbrFeatures.DoubleSided };
        PbrDraw[] draws = { TwoSided(0, new Vector3(0, 0, -1)), Part(0, true, new Vector3(0, 0, -5)), TwoSided(0, new Vector3(0, 0, -9)), opaqueTwoSided };

        //Act
        ModelDrawPlan twoPass = Plan(Bucket(1, Matrix4x4.Identity), Model(draws, 1), twoPass: true);
        ModelDrawPlan onePass = Plan(Bucket(1, Matrix4x4.Identity), Model(draws, 1), twoPass: false);

        //Assert - with the option off: one draw each, as this renderer has always drawn them
        Sides(twoPass).Should().Equal((2, FaceSide.Back), (2, FaceSide.Front), (1, FaceSide.Both), (0, FaceSide.Back), (0, FaceSide.Front));
        twoPass.OpaqueCount.Should().Be(1);
        twoPass.Opaque[0].Side.Should().Be(FaceSide.Both);
        Sides(onePass).Should().Equal((2, FaceSide.Both), (1, FaceSide.Both), (0, FaceSide.Both));
    }

    [Fact]
    public void two_pass_parts_of_several_instances_keep_each_pair_together_back_to_front()
    {
        //Arrange - three instances of a model with one two-sided part, queued near, far, middle
        PbrDraw[] draws = { TwoSided(0, Vector3.Zero) };

        //Act
        ModelDrawPlan plan = Plan(Bucket(1, At(0, 0, -2), At(0, 0, -8), At(0, 0, -5)), Model(draws, 1));

        //Assert
        plan.BlendedDraws.ToArray().Select(d => (d.FirstInstance, d.Side)).Should().Equal((1u, FaceSide.Back), (1u, FaceSide.Front), (2u, FaceSide.Back), (2u, FaceSide.Front), (0u, FaceSide.Back), (0u, FaceSide.Front));
    }

    [Fact]
    public void two_pass_pairs_stay_together_among_more_than_sixteen_equal_depths()
    {
        //Arrange - twenty instances at one depth: the stable sort keeps every back/front pair adjacent and in queue order
        PbrDraw[] draws = { TwoSided(0, Vector3.Zero) };
        Matrix4x4[] worlds = Enumerable.Repeat(At(0, 0, -4), 20).ToArray();

        //Act
        ModelDrawPlan plan = Plan(Bucket(1, worlds), Model(draws, 1));

        //Assert
        PlannedDraw[] blended = plan.BlendedDraws.ToArray();
        blended.Length.Should().Be(40);
        for (int index = 0; index < 20; index++)
        {
            (blended[index * 2].FirstInstance, blended[index * 2].Side).Should().Be(((uint)index, FaceSide.Back));
            (blended[(index * 2) + 1].FirstInstance, blended[(index * 2) + 1].Side).Should().Be(((uint)index, FaceSide.Front));
        }
    }

    [Fact]
    public void a_mirrored_instance_s_two_draws_are_both_mirrored_back_faces_first()
    {
        //Arrange
        PbrDraw[] draws = { TwoSided(0, Vector3.Zero) };
        Matrix4x4 mirror = Matrix4x4.CreateScale(-1, 1, 1) * At(0, 0, -3);
        ModelBucket nodeMirrored = Bucket(1, Matrix4x4.Identity);
        nodeMirrored.NodeMatrixSpan(0)[0] = Matrix4x4.CreateScale(1, -1, 1);

        //Act
        ModelDrawPlan plan = Plan(Bucket(1, At(0, 0, -6), mirror), Model(draws, 1));
        ModelDrawPlan byNode = Plan(nodeMirrored, Model(draws, 1));

        //Assert - the mirrored instance went after the plain one (record 1) and is nearer: drawn last; a mirroring NODE flips it the same way
        plan.BlendedDraws.ToArray().Select(d => (d.FirstInstance, d.Mirrored, d.Side)).Should().Equal((0u, false, FaceSide.Back), (0u, false, FaceSide.Front), (1u, true, FaceSide.Back), (1u, true, FaceSide.Front));
        byNode.BlendedCount.Should().Be(2);
        byNode.BlendedDraws.ToArray().All(d => d.Mirrored).Should().BeTrue();
    }

    [Fact]
    public void a_faded_instance_s_opaque_double_sided_part_is_not_drawn_twice()
    {
        //Arrange
        PbrDraw[] draws = { Part(0, false, Vector3.Zero) with { Features = PbrFeatures.DoubleSided } };
        ModelBucket bucket = Bucket(1, Matrix4x4.Identity);
        bucket.Looks[0] = new InstanceLook(new Vector4(1, 1, 1, 0.5f), 1f, true, 0);

        //Act
        ModelDrawPlan plan = Plan(bucket, Model(draws, 1));

        //Assert
        plan.BlendedCount.Should().Be(1);
        (plan.Blended[0].Faded, plan.Blended[0].Side).Should().Be((true, FaceSide.Both));
    }

    [Fact]
    public void the_shadow_passes_draw_the_casting_opaque_parts_and_the_camera_pass_only_what_it_sees()
    {
        //Arrange - parts: opaque on node 0, blended on node 0, opaque on node 1; five instances:
        // 0 seen, casts into both passes; 1 behind the camera, casts into pass 0; 2 seen, casts nowhere;
        // 3 seen, faded (never casts); 4 seen, casts into pass 1, node 1 hidden, does not receive shadows
        PbrDraw[] draws = { Part(0, false, Vector3.Zero), Part(0, true, Vector3.Zero), Part(1, false, Vector3.Zero) };
        ModelBucket bucket = new ModelBucket(2, 0, 0);
        byte[] masks = { 0b11, 0b01, 0, 0b11, 0b10 };
        bool[] inView = { true, false, true, true, true };
        for (int index = 0; index < 5; index++) bucket.Add(Matrix4x4.Identity, InstanceLook.Plain, inView[index], masks[index]);
        bucket.Looks[3] = new InstanceLook(new Vector4(1, 1, 1, 0.5f), 1f, true, 0);
        bucket.HiddenSpan(4)[1] = true;
        bucket.HasHidden[4] = true;
        bucket.Looks[4] = bucket.Looks[4] with { ReceivesShadows = false };

        //Act
        ModelDrawPlan plan = Plan(bucket, Model(draws, 2), shadowPasses: 2);

        //Assert - record order: seen and plain (0, 2), seen with a fade or hidden node (3, 4), then unseen (1)
        uint Record(int instance) => (uint)Array.IndexOf(new[] { 0, 2, 3, 4, 1 }, instance);
        uint[] Covered(ReadOnlySpan<PlannedDraw> list, int draw) => list.ToArray().Where(d => d.Draw == draw).SelectMany(d => Enumerable.Range((int)d.FirstInstance, (int)d.Count).Select(i => (uint)i)).ToArray();
        plan.OpaqueDraws.ToArray().Concat(plan.BlendedDraws.ToArray()).All(d => Record(1) < d.FirstInstance || Record(1) >= d.FirstInstance + d.Count).Should().BeTrue("the camera's pass never draws instance 1");
        Covered(plan.ShadowDraws(0), 0).Should().Equal(Record(0), Record(1));
        Covered(plan.ShadowDraws(0), 2).Should().Equal(Record(0), Record(1));
        Enumerable.Range(0, 2).SelectMany(p => plan.ShadowDraws(p).ToArray()).All(d => d.Draw != 1 && d.Side == FaceSide.Both && !d.Mirrored).Should().BeTrue();
        Covered(plan.ShadowDraws(1), 0).Should().Equal(Record(0), Record(4));
        Covered(plan.ShadowDraws(1), 2).Should().Equal(Record(0));
        plan.Instances[Record(4)].Flags.Should().Be(0u);
        plan.Instances[Record(0)].Flags.Should().Be(PbrData.InstanceReceivesShadows);

        //Act / Assert - no shadow passes: no shadow draws, and the camera's draws are what they were
        PlannedDraw[] opaque = plan.OpaqueDraws.ToArray();
        ModelDrawPlan plain = Plan(bucket, Model(draws, 2), shadowPasses: 0);
        plain.ShadowPassCount.Should().Be(0);
        plain.OpaqueDraws.ToArray().Should().Equal(opaque);
    }

    [Fact]
    public void a_fading_level_of_detail_draws_in_runs_of_its_own_with_its_code_in_the_record()
    {
        //Arrange - five instances, all casting into one shadow pass: 0, 2, 4 plain; 1, 3 a level fading in at step 32 (code 0x120)
        PbrDraw[] draws = { Part(0, false, Vector3.Zero), Part(0, true, Vector3.Zero) };
        ModelBucket bucket = new ModelBucket(1, 0, 0);
        for (int index = 0; index < 5; index++) bucket.Add(Matrix4x4.Identity, InstanceLook.Plain with { Dither = index % 2 == 1 ? 0x120u : 0u }, true, 1);

        //Act
        ModelDrawPlan plan = Plan(bucket, Model(draws, 1), shadowPasses: 1);

        //Assert - the plain instances first (records 0..2), then the fading ones (records 3, 4)
        (uint, uint, bool)[] Runs(ReadOnlySpan<PlannedDraw> list) => list.ToArray().Where(d => d.Draw == 0).Select(d => (d.FirstInstance, d.Count, d.Dithered)).ToArray();
        Runs(plan.OpaqueDraws).Should().Equal((0u, 3u, false), (3u, 2u, true));
        Runs(plan.ShadowDraws(0)).Should().Equal((0u, 3u, false), (3u, 2u, true));
        plan.Instances.Take(plan.InstanceCount).Select(r => r.Dither).Should().Equal(0u, 0u, 0u, 0x120u, 0x120u);
        plan.BlendedCount.Should().Be(5);
        plan.BlendedDraws.ToArray().All(d => d.Dithered == (d.FirstInstance >= 3)).Should().BeTrue("the blended part of a fading instance fades by alpha");
        Runs(Plan(Bucket(1, Enumerable.Repeat(Matrix4x4.Identity, 5).ToArray()), Model(draws, 1)).OpaqueDraws).Should().Equal((0u, 5u, false));
    }

    [Fact]
    public void RunEnd_groups_equal_values()
    {
        //Arrange
        bool[] flags = { false, true, true, false };

        //Act
        int first = ModelDrawPlan.RunEnd<bool>(flags, 0);
        int second = ModelDrawPlan.RunEnd<bool>(flags, first);
        int third = ModelDrawPlan.RunEnd<bool>(flags, second);

        //Assert
        (first, second, third).Should().Be((1, 3, 4));
    }

    [Fact]
    public void instance_records_point_at_their_node_matrices_palettes_and_weights()
    {
        //Arrange - two models, the second with a palette and weights
        ModelBucket first = Bucket(2, Matrix4x4.Identity, Matrix4x4.Identity);
        ModelBucket second = Bucket(1, 3, 2, At(1, 0, 0));
        second.WeightSpan(0)[1] = 0.25f;
        ModelDrawPlan plan = new ModelDrawPlan();

        //Act
        plan.Make(new List<ModelBucket> { first, second }, new List<PlanModel> { Model(new[] { Part(0, false, Vector3.Zero) }, 2), Model(new[] { Part(0, false, Vector3.Zero) }, 1, 3, 2) }, 2, Vector3.Zero, -Vector3.UnitZ, false, false, 0);

        //Assert
        plan.InstanceCount.Should().Be(3);
        plan.MatrixCount.Should().Be(2 + 2 + 1 + 3);
        plan.WeightCount.Should().Be(2);
        plan.Instances[2].NodeBase.Should().Be(4u);
        plan.Instances[2].JointBase.Should().Be(5u);
        plan.Instances[2].WeightBase.Should().Be(0u);
        plan.Weights[1].Should().Be(0.25f);
        plan.Instances[0].Tint.Should().Be(Vector4.One);
        plan.Instances[0].Emissive.Should().Be(1f);
        plan.OpaqueDraws.ToArray().Should().Equal(new PlannedDraw(0, 0, 0, 2, false, false, FaceSide.Both, false), new PlannedDraw(1, 0, 2, 1, false, false, FaceSide.Both, false));
    }

    [Fact]
    public void IsCulled_leaves_out_the_instances_outside_the_camera_s_view()
    {
        //Arrange - the default camera at z = 5 looking at the origin, 60 degrees, square target; culling bounds a 1 m cube round the origin
        CullVolume volume = CullVolume.FromCamera(new Camera(), 1f);
        Vector3 min = new Vector3(-0.5f);
        Vector3 max = new Vector3(0.5f);
        Matrix4x4[] worlds = { At(0, 0, 0), At(2, 0, 0), At(0, 0, 7), At(30, 0, 0), At(0, -30, -10), At(0, 0, -2000) };

        //Act
        bool[] culled = worlds.Select(world => ModelDrawPlan.IsCulled(volume, true, false, min, max, world)).ToArray();

        //Assert - in view; in view; behind the camera; far right; far below; beyond the far plane
        culled.Should().Equal(false, false, true, true, true, true);
        ModelDrawPlan.IsCulled(volume, true, false, min, max, Matrix4x4.CreateScale(60f) * At(30, 0, 0)).Should().BeFalse("scaled up, it reaches back into the view");
        ModelDrawPlan.IsCulled(volume, true, true, min, max, At(30, 0, 0)).Should().BeFalse("never cull");
        ModelDrawPlan.IsCulled(volume, false, false, min, max, At(30, 0, 0)).Should().BeFalse("culling off");
    }

    [Fact]
    public void IsCulled_tests_the_grown_bounds_not_the_rest_pose()
    {
        //Arrange - a model whose clip swings a cube round a half circle: its culling bounds reach beyond its rest bounds;
        // an instance whose rest box is just out of view but whose clip brings it into view stays
        ModelBoundsSource arm = ModelBoundsTests.Arm(AnimationInterpolation.Linear);
        (Vector3 Min, Vector3 Max) grown = ModelBounds.CullingBounds(arm);
        CullVolume volume = CullVolume.FromPlanes(new Vector4(-1, 0, 0, 0)); // keeps x <= 0
        float reach = arm.BoundsMin.X - grown.Min.X;
        Matrix4x4 world = At(-arm.BoundsMin.X + (reach * 0.5f), 0, 0);

        //Act
        bool restCulled = ModelDrawPlan.IsCulled(volume, true, false, arm.BoundsMin, arm.BoundsMax, world);
        bool grownCulled = ModelDrawPlan.IsCulled(volume, true, false, grown.Min, grown.Max, world);

        //Assert
        reach.Should().BeGreaterThan(0f, arm.BoundsMin + " " + grown);
        restCulled.Should().BeTrue();
        grownCulled.Should().BeFalse();
    }

    [Fact]
    public void CullPasses_culls_each_pass_against_its_own_volume_so_a_caster_behind_the_camera_still_casts()
    {
        //Arrange - the default camera at z = 5 looking at -Z; a sun's volume straight down over a 40 m region round the
        // origin (reaching behind the camera, to z = +20, and up towards the sun); a spotlight's box far off to the side
        CullVolume view = CullVolume.FromCamera(new Camera(), 1f);
        CullVolume sun = CullVolume.FromPlanes(new Vector4(1, 0, 0, 20), new Vector4(-1, 0, 0, 20), new Vector4(0, 0, 1, 20), new Vector4(0, 0, -1, 20), new Vector4(0, 1, 0, 20));
        CullVolume spot = CullVolume.FromPlanes(new Vector4(1, 0, 0, -290), new Vector4(-1, 0, 0, 310), new Vector4(0, 0, 1, -2), new Vector4(0, 0, -1, 22), new Vector4(0, 1, 0, 5), new Vector4(0, -1, 0, 5));
        CullVolume[] volumes = { sun };
        Vector3 min = new Vector3(-0.5f);
        Vector3 max = new Vector3(0.5f);
        (bool, byte) Passes(CullVolume[] shadows, bool culling, bool neverCull, bool casts, Matrix4x4 world) => ModelDrawPlan.CullPasses(view, shadows, culling, neverCull, casts, min, max, world);

        //Act and Assert - in front of the camera: both passes
        Passes(volumes, true, false, true, At(0, 0, 0)).Should().Be((true, (byte)0b1));

        // Behind the camera, inside the sun's region: the shadow pass only; high above the region: still casts into it.
        Passes(volumes, true, false, true, At(0, 0, 12)).Should().Be((false, (byte)0b1));
        Passes(volumes, true, false, true, At(0, 60, 12)).Item2.Should().Be((byte)0b1);

        // Beside the region and behind the camera: in no pass; not casting: in no shadow pass, wherever it is.
        Passes(volumes, true, false, true, At(300, 0, 12)).Should().Be((false, (byte)0));
        Passes(volumes, true, false, false, At(0, 0, 0)).Should().Be((true, (byte)0));

        // Never cull / culling off: every pass; several passes: one bit each.
        Passes(volumes, true, true, true, At(300, 0, 12)).Should().Be((true, (byte)0b1));
        Passes(volumes, false, false, true, At(300, 0, 12)).Should().Be((true, (byte)0b1));
        Passes(new[] { sun, spot }, true, false, true, At(300, 0, 12)).Should().Be((false, (byte)0b10));
    }
}
