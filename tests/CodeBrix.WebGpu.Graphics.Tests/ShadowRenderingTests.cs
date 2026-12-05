using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The model renderer's shadows on the GPU: a caster darkens the ground under the sun (and not with shadows off), the
/// per-instance switches, alpha-tested cut-outs, skinned poses, cascades near and far, a spotlight's shadow, culling
/// against each light's own volume, two pairs in one frame, 1 and 4 samples, frames on someone else's encoder, the sun's
/// map handed on - and a lighting without shadows draws exactly as before and makes no shadow map.
/// </summary>
/// <remarks>
/// The scene: a white matte ground (8 x 8, y = 0) seen from straight above through an orthographic camera (x = -4..4 to
/// pixels 0..64 left to right, z = -4..4 top to bottom); a hemispheric grey ambient and the key light travelling along
/// (1, -1, 0), so a caster at height h throws its shadow h further along +x.
/// </remarks>
public class ShadowRenderingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private static readonly Vector3 SunDirection = Vector3.Normalize(new Vector3(1f, -1f, 0f));
    private readonly GraphicsGpuFixture gpu;

    public ShadowRenderingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    private static Camera Above(float height = 8f) => new Camera
    {
        Projection = ProjectionKind.Orthographic,
        OrthographicHeight = height,
        Position = new Vector3(0f, 20f, 0f),
        Target = Vector3.Zero,
        Up = -Vector3.UnitZ,
        NearPlane = 0.1f,
        FarPlane = 100f,
    };

    /// <summary>Grey ambient, the key light along (1, -1, 0), and (optionally) the sun's shadow over the scene.</summary>
    private static SceneLighting Lighting(bool shadows)
    {
        SceneLighting lighting = new SceneLighting
        {
            Ambient = AmbientLighting.Hemisphere,
            AmbientColor = new Color4(0.2f, 0.2f, 0.2f),
            LightDirection = SunDirection,
            LightIntensity = 1f,
        };
        if (shadows) lighting.SunShadows = SunShadowSettings.Covering(new Vector3(-6f, -1f, -4f), new Vector3(4f, 4f, 4f));
        return lighting;
    }

    private static int Pixel(float world) => Math.Clamp((int)((world + 4f) / 8f * Size), 0, Size - 1);

    private static double Luma(byte[] pixels, float x, float z) => TestPixels.Luma(pixels, Size, Pixel(x), Pixel(z));

    private Model Ground(float size = 8f)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(root, "ground", TestGltf.Material(root, "ground", Vector4.One, 0f, 1f), TestGltf.Quad(size));
        return TestGltf.Load(gpu.Context, root, "ground");
    }

    private Model Ball(Action<Gltf.Material> configure = null)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "ball", new Vector4(0.8f, 0.2f, 0.2f, 1f), 0f, 0.8f);
        configure?.Invoke(material);
        TestGltf.AddMesh(root, "ball", material, TestGltf.Sphere(0.5f, 24, 12));
        return TestGltf.Load(gpu.Context, root, "ball");
    }

    /// <summary>A 2 x 2 card, alpha-tested: its -x half fully transparent, its +x half opaque.</summary>
    private Model Card()
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "card", Vector4.One, 0f, 1f);
        material.Alpha = Gltf.AlphaMode.MASK;
        material.AlphaCutoff = 0.5f;
        material.FindChannel("BaseColor").Value.SetTexture(0, TestGltf.Texture(root, 2, 1, new Rgba32(255, 255, 255, 0), new Rgba32(255, 255, 255, 255)));
        TestGltf.AddMesh(root, "card", material, TestGltf.Quad(2f));
        return TestGltf.Load(gpu.Context, root, "card");
    }

    private static Matrix4x4 Flat(Vector3 at) => Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(at);

    private byte[] Render(ModelRenderer renderer, SceneLighting lighting, int samples, params ModelInstance[] instances) =>
        Render(renderer, Above(), lighting, samples, Size, instances);

    private byte[] Render(ModelRenderer renderer, Camera camera, SceneLighting lighting, int samples, int size, params ModelInstance[] instances)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(size, size, samples, TextureFormat.RGBA8UnormSrgb);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, camera, lighting);
                foreach (ModelInstance instance in instances) renderer.Draw(instance);
                renderer.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void a_caster_darkens_the_ground_under_the_sun_and_not_with_shadows_off(int samples)
    {
        //Arrange - a ball 2 m up: its shadow centre lands at (2, 0, 0)
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));

        //Act
        byte[] off = Render(renderer, Lighting(false), samples, floor, caster);
        byte[] on = Render(renderer, Lighting(true), samples, floor, caster);

        //Assert - dark (ambient only) under the shadow, lit elsewhere; nothing darker without shadows
        Luma(off, 2f, 0f).Should().BeGreaterThan(200);
        Math.Abs(Luma(off, 2f, 0f) - Luma(off, 3.5f, 3f)).Should().BeLessThan(2);
        Luma(on, 2f, 0f).Should().BeLessThan(Luma(on, 3.5f, 3f) - 80);
        Math.Abs(Luma(on, 3.5f, 3f) - Luma(off, 3.5f, 3f)).Should().BeLessThan(2, "the lit ground is as bright as without shadows");
        renderer.FrameStats.ShadowPasses.Should().Be(1);
        renderer.FrameStats.ShadowDrawCalls.Should().BeGreaterThan(0);
        renderer.LastShadowDrawCallCount.Should().Be(renderer.FrameStats.ShadowDrawCalls);
        renderer.LastShadowedSpotlightCount.Should().Be(0);
    }

    [Fact]
    public void shadow_pipelines_and_maps_are_single_sampled_whatever_the_scene_target()
    {
        //Arrange
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));

        //Act
        Render(renderer, Lighting(true), 1, floor, caster);
        int pipelines = renderer.Path.ShadowPipelineCount;
        int sets = renderer.Path.ShadowSetCount;
        Render(renderer, Lighting(true), 4, floor, caster);

        //Assert - the 4-sample frame reuses the depth pipelines and the maps (the next frame takes the same set)
        pipelines.Should().Be(1);
        renderer.Path.ShadowPipelineCount.Should().Be(pipelines);
        renderer.Path.ShadowSetCount.Should().Be(sets);
        renderer.SunShadowMap.View.SampleCount.Should().Be(1);
    }

    [Fact]
    public void ReceivesShadows_false_and_CastsShadows_false_are_respected()
    {
        //Arrange
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        byte[] off = Render(renderer, Lighting(false), 1, floor, caster);

        //Act
        floor.ReceivesShadows = false;
        byte[] notReceiving = Render(renderer, Lighting(true), 1, floor, caster);
        floor.ReceivesShadows = true;
        caster.CastsShadows = false;
        byte[] notCasting = Render(renderer, Lighting(true), 1, floor, caster);
        int notCastingDraws = renderer.LastShadowDrawCallCount;

        //Assert
        Math.Abs(Luma(notReceiving, 2f, 0f) - Luma(off, 2f, 0f)).Should().BeLessThan(2);
        Math.Abs(Luma(notCasting, 2f, 0f) - Luma(off, 2f, 0f)).Should().BeLessThan(2);
        notCastingDraws.Should().Be(1, "only the ground casts (into nothing below it)");
        renderer.FrameStats.ShadowPasses.Should().Be(1);
    }

    [Fact]
    public void blended_parts_and_instances_below_alpha_one_never_cast()
    {
        //Arrange
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using Model glass = Ball(material => material.Alpha = Gltf.AlphaMode.BLEND);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance faded = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        faded.Alpha = 0.5f;
        ModelInstance blended = glass.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        byte[] off = Render(renderer, Lighting(false), 1, floor);

        //Act
        byte[] withFaded = Render(renderer, Lighting(true), 1, floor, faded);
        byte[] withBlended = Render(renderer, Lighting(true), 1, floor, blended);

        //Assert
        Math.Abs(Luma(withFaded, 2f, 0f) - Luma(off, 2f, 0f)).Should().BeLessThan(2);
        Math.Abs(Luma(withBlended, 2f, 0f) - Luma(off, 2f, 0f)).Should().BeLessThan(2);
        renderer.LastShadowDrawCallCount.Should().Be(1, "only the ground casts");
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void an_alpha_masked_caster_casts_a_cut_out_shadow(int samples)
    {
        //Arrange - a flat card 2 m up over x = -1..1: only its +x half is solid, so only ground x = 2..3 is shaded
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model card = Card();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = card.CreateInstance(Flat(new Vector3(0f, 2f, 0f)));

        //Act
        byte[] on = Render(renderer, Lighting(true), samples, floor, caster);

        //Assert
        Luma(on, 2.5f, 0f).Should().BeLessThan(Luma(on, 3.5f, 3f) - 80, "under the solid half");
        Math.Abs(Luma(on, 1.5f, 0f) - Luma(on, 3.5f, 3f)).Should().BeLessThan(2, "light passes the cut-out half");
        renderer.Path.ShadowPipelineCount.Should().Be(2, "the plain depth pipeline and the alpha-tested one with its fragment stage");
    }

    [Fact]
    public void a_skinned_caster_s_shadow_follows_its_current_pose()
    {
        //Arrange - the archer, 2 m tall, its left arm raised (turned a quarter about its z axis); the light along (0, -1, 1) throws shadows towards +z
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model ground = Ground();
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using ModelRenderer renderer = context.CreateModelRenderer();
        Vector3 size = archer.BoundsMax - archer.BoundsMin;
        Vector3 foot = new Vector3(archer.BoundsCenter.X, archer.BoundsMin.Y, archer.BoundsCenter.Z);
        Matrix4x4 world = Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(2f / size.Y) * Matrix4x4.CreateTranslation(0f, 0f, -2f);
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance posed = archer.CreateInstance(world);
        ModelInstance rest = archer.CreateInstance(world);
        int arm = archer.FindNode("arm-left");
        NodeTransform original = posed.GetLocalTransform(arm);
        posed.SetLocalTransform(arm, new NodeTransform(original.Translation, Quaternion.Concatenate(original.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f)), original.Scale));
        SceneLighting lighting = Lighting(true);
        lighting.LightDirection = Vector3.Normalize(new Vector3(0f, -1f, 1f));
        Vector3 hand = Vector3.Transform(ModelSkinningTests.SkinnedCentroid(archer, posed, arm), world);
        Vector3 shadowOfHand = new Vector3(hand.X, 0f, hand.Z + hand.Y);
        Vector3 restHand = Vector3.Transform(ModelSkinningTests.SkinnedCentroid(archer, rest, arm), world);
        Vector3 shadowOfRestHand = new Vector3(restHand.X, 0f, restHand.Z + restHand.Y);

        //Act
        byte[] posedPixels = Render(renderer, lighting, 1, floor, posed);
        byte[] restPixels = Render(renderer, lighting, 1, floor, rest);

        //Assert - where CPU skinning puts the raised arm its shadow is; where the hanging arm's shadow was, light now
        Luma(posedPixels, shadowOfHand.X, shadowOfHand.Z).Should().BeLessThan(150);
        Luma(restPixels, shadowOfRestHand.X, shadowOfRestHand.Z).Should().BeLessThan(150, "the hanging arm casts at rest");
        Luma(posedPixels, shadowOfRestHand.X, shadowOfRestHand.Z).Should().BeGreaterThan(200, "the raised arm no longer casts there");
        renderer.Path.ShadowPipelineCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public void a_morphed_caster_s_shadow_follows_its_weights()
    {
        //Arrange - a flat card 2 m up whose morph target moves it 1 m along -x (its shadow from ground x = 1..3 to 0..2)
        gpu.RequireDevice();
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.MeshPrimitive primitive = TestGltf.AddMesh(root, "card", TestGltf.Material(root, "card", Vector4.One, 0f, 1f), TestGltf.Quad(2f));
        Gltf.Accessor shift = root.CreateAccessor("shift");
        shift.SetZeros(4, CodeBrix.Graphics3D.Gltf2.Memory.AttributeFormat.Float3);
        shift.CreateSparseData(new Dictionary<int, Vector3> { [0] = -Vector3.UnitX, [1] = -Vector3.UnitX, [2] = -Vector3.UnitX, [3] = -Vector3.UnitX });
        primitive.SetMorphTargetAccessors(0, new Dictionary<string, Gltf.Accessor> { ["POSITION"] = shift });
        primitive.LogicalParent.SetMorphWeights(new[] { 0f });
        using Model card = TestGltf.Load(gpu.Context, root, "morph card");
        using Model ground = Ground();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = card.CreateInstance(Flat(new Vector3(0f, 2f, 0f)));

        //Act
        byte[] rest = Render(renderer, Lighting(true), 1, floor, caster);
        caster.SetMorphWeight(card.FindNode("card"), 0, 1f);
        byte[] moved = Render(renderer, Lighting(true), 1, floor, caster);

        //Assert - ground x = 2.5 is shaded at rest and lit once the card has moved
        Luma(rest, 2.5f, 0f).Should().BeLessThan(Luma(rest, 3.5f, 3f) - 80);
        Math.Abs(Luma(moved, 2.5f, 0f) - Luma(moved, 3.5f, 3f)).Should().BeLessThan(2);
        Luma(moved, 1.5f, 0f).Should().BeLessThan(Luma(moved, 3.5f, 3f) - 80);
    }

    [Fact]
    public void cascades_cover_near_and_far()
    {
        //Arrange - a long ground seen low from its near end, a ball near the camera and a big one 80 m away
        gpu.RequireDevice();
        const int size = 128;
        using Model ground = Ground(240f);
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        Camera camera = new Camera { Position = new Vector3(0f, 4f, 10f), Target = new Vector3(0f, 0f, -30f), FieldOfView = 0.9f, FarPlane = 500f };
        ModelInstance floor = ground.CreateInstance(Flat(new Vector3(0f, 0f, -80f)));
        ModelInstance near = ball.CreateInstance(Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(-1f, 2f, 0f));
        ModelInstance far = ball.CreateInstance(Matrix4x4.CreateScale(8f) * Matrix4x4.CreateTranslation(-3f, 5f, -80f));
        SceneLighting off = Lighting(false);
        SceneLighting on = Lighting(false);
        on.SunShadows = SunShadowSettings.Covering(new Vector3(-120f, -1f, -200f), new Vector3(120f, 12f, 40f)).WithCascades(4, 150f);
        Vector3 nearShadow = camera.WorldToScreen(new Vector3(1f, 0f, 0f), size, size);
        Vector3 farShadow = camera.WorldToScreen(new Vector3(2f, 0f, -80f), size, size);
        double At(byte[] pixels, Vector3 screen) => TestPixels.Luma(pixels, size, (int)screen.X, (int)screen.Y);

        //Act
        byte[] without = Render(renderer, camera, off, 1, size, floor, near, far);
        byte[] with = Render(renderer, camera, on, 1, size, floor, near, far);
        SunShadowMap map = renderer.SunShadowMap;

        //Assert - both shadows are there; four passes, the last cascade handed on with every cascade's numbers
        At(with, nearShadow).Should().BeLessThan(At(without, nearShadow) - 60);
        At(with, farShadow).Should().BeLessThan(At(without, farShadow) - 60);
        renderer.FrameStats.ShadowPasses.Should().Be(4);
        map.Should().NotBeNull();
        map.Layer.Should().Be(3);
        map.Cascades.Count.Should().Be(4);
        map.Cascades.Splits[3].Should().Be(150f);
        map.ArrayView.DepthOrArrayLayers.Should().Be(4);
    }

    [Fact]
    public void a_spotlight_s_shadow_falls_away_from_the_light()
    {
        //Arrange - no sun, no ambient; a spotlight up and to the left aiming through the ball at the ground's (2, 0, 0)
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        SceneLighting Spot(bool casts)
        {
            SceneLighting lighting = new SceneLighting { Ambient = AmbientLighting.Hemisphere, AmbientColor = Color4.Black, LightIntensity = 0f };
            lighting.LocalLights.Add(new SpotLight(new Vector3(-2f, 4f, 0f), new Vector3(2f, -4f, 0f), Color4.White, 30f, 12f, 0.6f, 0.75f) { CastsShadows = casts });
            return lighting;
        }

        //Act
        byte[] plain = Render(renderer, Spot(false), 1, floor, caster);
        int plainPasses = renderer.FrameStats.ShadowPasses;
        byte[] shadowed = Render(renderer, Spot(true), 1, floor, caster);

        //Assert
        Luma(plain, 2f, 0f).Should().BeGreaterThan(80);
        Luma(shadowed, 2f, 0f).Should().BeLessThan(Luma(plain, 2f, 0f) - 60);
        Math.Abs(Luma(shadowed, 2f, 1.5f) - Luma(plain, 2f, 1.5f)).Should().BeLessThan(2, "beside the shadow the spot lights as before");
        plainPasses.Should().Be(0);
        renderer.FrameStats.ShadowPasses.Should().Be(1);
        renderer.FrameStats.ShadowedSpotlights.Should().Be(1);
        renderer.LastShadowedSpotlightCount.Should().Be(1);
        renderer.SunShadowMap.Should().BeNull("no sun's shadow");
    }

    [Fact]
    public void a_caster_outside_the_view_still_casts_with_frustum_culling_on()
    {
        //Arrange - a ball beyond the view's left edge (x = -5.5) throws its shadow into the view (x = -3.5)
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        renderer.FrustumCulling = true;
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance outside = ball.CreateInstance(Matrix4x4.CreateTranslation(-5.5f, 2f, 0f));

        //Act
        byte[] on = Render(renderer, Lighting(true), 1, floor, outside);

        //Assert - culled from the camera's pass, drawn in the shadow pass
        Luma(on, -3.5f, 0f).Should().BeLessThan(Luma(on, 3.5f, 3f) - 80);
        renderer.LastCulledInstanceCount.Should().Be(1);
        renderer.LastShadowDrawCallCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public void each_pair_of_a_frame_keeps_its_own_shadow_maps()
    {
        //Arrange - two pairs in one pass, each a half of the ground with its own ball
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model ground = Ground(4f);
        using Model ball = Ball();
        using ModelRenderer renderer = context.CreateModelRenderer();
        ModelInstance left = ground.CreateInstance(Flat(new Vector3(-2f, 0f, 0f)));
        ModelInstance right = ground.CreateInstance(Flat(new Vector3(2f, 0f, 0f)));
        ModelInstance leftBall = ball.CreateInstance(Matrix4x4.CreateTranslation(-3f, 2f, 0f));
        ModelInstance rightBall = ball.CreateInstance(Matrix4x4.CreateTranslation(1f, 2f, 0f));
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, Above(), Lighting(true));
                renderer.Draw(left);
                renderer.Draw(leftBall);
                renderer.End();
                renderer.Begin(pass, Above(), Lighting(true));
                renderer.Draw(right);
                renderer.Draw(rightBall);
                renderer.End();
            }

            frame.Submit();
        }

        byte[] pixels = target.ReadRgba();

        //Assert - the first pair's ground still shows its own ball's shadow, though the second pair's passes ran after it
        context.TakeErrors().Should().BeEmpty();
        Luma(pixels, -1f, 0f).Should().BeLessThan(Luma(pixels, -1f, 1.5f) - 80);
        Luma(pixels, 3f, 0f).Should().BeLessThan(Luma(pixels, 3f, 1.5f) - 80);
        renderer.Path.ShadowSetCount.Should().Be(2);
        renderer.FrameStats.ShadowPasses.Should().Be(2);
    }

    [Fact]
    public unsafe void shadows_are_finished_before_a_frame_on_a_borrowed_encoder_reads_them()
    {
        //Arrange - the application's own encoder, submitted by the application after the renderer's shadow submission
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
        CommandEncoder encoder = Native.WebGpu.DeviceCreateCommandEncoder(context.Device, null);

        //Act
        using (GraphicsFrame frame = context.BeginFrame(encoder))
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, Above(), Lighting(true));
                renderer.Draw(floor);
                renderer.Draw(caster);
                renderer.End();
            }

            frame.Submit();
        }

        CommandBuffer commands = Native.WebGpu.CommandEncoderFinish(encoder, null);
        Native.WebGpu.QueueSubmit(context.Queue, 1, &commands);
        Native.WebGpu.CommandBufferRelease(commands);
        Native.WebGpu.CommandEncoderRelease(encoder);
        byte[] pixels = target.ReadRgba();

        //Assert
        context.TakeErrors().Should().BeEmpty();
        Luma(pixels, 2f, 0f).Should().BeLessThan(Luma(pixels, 3.5f, 3f) - 80);
        renderer.FrameStats.ShadowPasses.Should().Be(1);
    }

    [Fact]
    public void SunShadowMap_hands_on_the_sun_s_map_until_the_next_Begin()
    {
        //Arrange
        gpu.RequireDevice();
        using Model ground = Ground();
        using Model ball = Ball();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance caster = ball.CreateInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f));
        SceneLighting soft = Lighting(true);
        soft.SunShadows.Softness = 16;
        soft.SunShadows.Strength = 0.6f;
        soft.SunShadows.MapSize = ShadowMapSize.Size1024;

        //Act
        Render(renderer, soft, 1, floor, caster);
        SunShadowMap single = renderer.SunShadowMap;
        Render(renderer, Lighting(false), 1, floor, caster);
        SunShadowMap afterPlain = renderer.SunShadowMap;

        //Assert
        single.Should().NotBeNull();
        single.View.Format.Should().Be(TextureFormat.Depth32Float);
        (single.View.Width, single.View.Height).Should().Be((1024, 1024));
        single.ArrayView.DepthOrArrayLayers.Should().Be(1);
        single.Sampler.Should().NotBeNull();
        (single.Layer, single.Softness, single.Strength, single.Texel).Should().Be((0, 4, 0.6f, 1f / 1024f));
        single.DepthBias.Should().BeGreaterThan(0f);
        single.NormalOffset.Should().BeGreaterThan(0f);
        single.Cascades.Should().BeNull();
        Vector4 clip = Vector4.Transform(new Vector4(0f, 0f, 0f, 1f), single.Matrix);
        (MathF.Abs(clip.X / clip.W) < 1f && MathF.Abs(clip.Y / clip.W) < 1f).Should().BeTrue("the region's centre is inside the map");
        afterPlain.Should().BeNull();
    }

    [Fact]
    public void a_lighting_without_shadows_draws_byte_identically_and_makes_no_shadow_map()
    {
        //Arrange - the archer and the ground under the default sky; lightings that ask for nothing that casts
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model ground = Ground();
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using ModelRenderer renderer = context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Flat(Vector3.Zero));
        ModelInstance figure = archer.CreateInstance(Matrix4x4.CreateTranslation(-archer.BoundsCenter + new Vector3(0f, 1f, 0f)));
        Camera camera = new Camera { Position = new Vector3(1f, 2f, 4f), Target = new Vector3(0f, 0.5f, 0f) };
        SceneLighting plain = new SceneLighting();
        SceneLighting disabled = new SceneLighting { SunShadows = SunShadowSettings.Covering(new Vector3(-4f), new Vector3(4f)) };
        disabled.SunShadows.Enabled = false;
        disabled.LocalLights.Add(new SpotLight(new Vector3(0f, 30f, 200f), -Vector3.UnitY, Color4.White, 1f, 2f, 0.2f, 0.3f) { CastsShadows = true });
        SceneLighting nullSettings = new SceneLighting { SunShadows = null, SpotShadows = null };
        SceneLighting noKeyLight = new SceneLighting { SunShadows = SunShadowSettings.Covering(new Vector3(-4f), new Vector3(4f)), LightIntensity = 0f };
        SceneLighting noKeyLightPlain = new SceneLighting { LightIntensity = 0f };
        byte[] Draw(SceneLighting lighting) => Render(renderer, camera, lighting, 1, Size, floor, figure);

        //Act
        byte[] reference = Draw(plain);
        int pipelines = renderer.Path.PipelineCount;
        int groups = renderer.Path.FrameGroupCount;
        byte[] withDisabled = Draw(disabled);
        byte[] withNull = Draw(nullSettings);
        byte[] withoutKeyLight = Draw(noKeyLight);
        byte[] withoutKeyLightReference = Draw(noKeyLightPlain);

        //Assert - the same bytes, the same pipelines and frame groups, no map, no pass
        withDisabled.Should().Equal(reference);
        withNull.Should().Equal(reference);
        withoutKeyLight.Should().Equal(withoutKeyLightReference);
        renderer.Path.PipelineCount.Should().Be(pipelines);
        renderer.Path.FrameGroupCount.Should().Be(groups);
        renderer.Path.ShadowSetCount.Should().Be(0);
        renderer.Path.ShadowPipelineCount.Should().Be(0);
        renderer.FrameStats.ShadowPasses.Should().Be(0);
        renderer.FrameStats.ShadowDrawCalls.Should().Be(0);
        renderer.SunShadowMap.Should().BeNull();
        renderer.LastShadowedSpotlightCount.Should().Be(0);
    }

    [Fact]
    public void renders_shadows_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of the sun's and a spotlight's shadows, cascades and an animated caster.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        const int W = 640;
        const int H = 400;
        string Asset(string set, string file) => Path.Combine(AppContext.BaseDirectory, "Assets", set, file);
        using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
        using Model sign = context.LoadModel(Asset("polyhaven-wet-floor-sign", "WetFloorSign_01_2k.gltf"));
        Gltf.ModelRoot floorRoot = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(floorRoot, "floor", TestGltf.Material(floorRoot, "floor", new Vector4(0.55f, 0.55f, 0.58f, 1f), 0f, 0.7f), TestGltf.Quad(12f));
        using Model floor = TestGltf.Load(context, floorRoot, "floor");
        Gltf.ModelRoot fieldRoot = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(fieldRoot, "field", TestGltf.Material(fieldRoot, "field", new Vector4(0.42f, 0.5f, 0.36f, 1f), 0f, 0.9f), TestGltf.Quad(240f));
        using Model field = TestGltf.Load(context, fieldRoot, "field");
        using ModelRenderer models = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;

        Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
        {
            Vector3 extent = model.BoundsMax - model.BoundsMin;
            float scale = height / MathF.Max(extent.Y, 1e-3f);
            Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
            return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
        }

        void Save(string name, Camera camera, SceneLighting lighting, IReadOnlyList<ModelInstance> instances)
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
                {
                    models.Begin(pass, camera, lighting);
                    foreach (ModelInstance instance in instances) models.Draw(instance);
                    models.EndOpaque();
                    sky.Draw(pass, camera, lighting);
                    models.EndBlended();
                }

                toneMapper.Apply(frame, hdr.Color, final.View);
                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            final.SaveAsPng(Path.Combine(folder, name));
        }

        List<ModelInstance> scene = new List<ModelInstance>
        {
            floor.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f)),
            archer.CreateInstance(Standing(archer, new Vector3(-1.6f, 0f, 0.2f), 1.1f, 0.5f)),
            archer.CreateInstance(Standing(archer, new Vector3(0f, 0f, -0.4f), 1.1f, 0f)),
            sign.CreateInstance(Standing(sign, new Vector3(1.5f, 0f, 0.4f), 0.9f, -0.6f)),
            tree.CreateInstance(Standing(tree, new Vector3(-0.4f, 0f, -2.4f), 2.2f, 0f)),
            tree.CreateInstance(Standing(tree, new Vector3(2.4f, 0f, -2.0f), 1.8f, 1f)),
        };
        Camera camera = new Camera { Position = new Vector3(0f, 1.9f, 4.6f), Target = new Vector3(0f, 0.6f, -0.4f), FieldOfView = 0.85f };
        Vector3 regionMin = new Vector3(-6f, -0.5f, -6f);
        Vector3 regionMax = new Vector3(6f, 3.5f, 6f);
        SceneLighting Day(int softness, bool shadows)
        {
            SceneLighting lighting = new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(-0.6f, -1f, -0.45f)), LightIntensity = 2.2f, EnvironmentIntensity = 0.6f };
            if (shadows)
            {
                lighting.SunShadows = SunShadowSettings.Covering(regionMin, regionMax);
                lighting.SunShadows.Softness = softness;
            }

            return lighting;
        }

        //Act 1 - the sun: off, hard (one sample), the default softness (nine), soft (twenty-five)
        Save("shadows-off.png", camera, Day(9, false), scene);
        Save("sun-hard.png", camera, Day(1, true), scene);
        Save("sun-default.png", camera, Day(9, true), scene);
        Save("sun-soft.png", camera, Day(25, true), scene);

        //Act 2 - a long view over a 240 m field: one map over the whole region, then four cascades
        List<ModelInstance> longScene = new List<ModelInstance> { field.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(0f, 0f, -90f)) };
        for (int row = 0; row < 12; row++)
        {
            float z = 2f - (row * row * 1.3f);
            longScene.Add(tree.CreateInstance(Standing(tree, new Vector3(-3f - (row * 0.4f), 0f, z), 2.6f + (row * 0.3f), row)));
            longScene.Add(tree.CreateInstance(Standing(tree, new Vector3(3.5f + (row * 0.5f), 0f, z - 3f), 2.4f + (row * 0.3f), -row)));
            longScene.Add(archer.CreateInstance(Standing(archer, new Vector3(0.4f * ((row % 3) - 1), 0f, z - 1.5f), 1.2f, row * 0.7f)));
        }

        Camera longCamera = new Camera { Position = new Vector3(0f, 2.2f, 6f), Target = new Vector3(0f, 0.8f, -30f), FieldOfView = 0.9f, FarPlane = 400f };
        SceneLighting longSingle = Day(9, false);
        longSingle.SunShadows = SunShadowSettings.Covering(new Vector3(-30f, -0.5f, -200f), new Vector3(30f, 8f, 10f));
        Save("long-view-single-map.png", longCamera, longSingle, longScene);
        SceneLighting longCascades = Day(9, false);
        longCascades.SunShadows = SunShadowSettings.Covering(new Vector3(-30f, -0.5f, -200f), new Vector3(30f, 8f, 10f)).WithCascades(4, float.PositiveInfinity);
        Save("long-view-cascades.png", longCamera, longCascades, longScene);

        //Act 3 - dusk: a warm spotlight from above-left that casts, the sun dim and without shadows
        SceneLighting dusk = new SceneLighting { LightIntensity = 0.12f, EnvironmentIntensity = 0.12f };
        dusk.LocalLights.Add(new SpotLight(new Vector3(-2.2f, 3.4f, 1.6f), new Vector3(0.55f, -1f, -0.45f), new Color4(1f, 0.85f, 0.6f), 14f, 9f, 0.45f, 0.62f) { CastsShadows = true });
        Save("spotlight.png", camera, dusk, scene);

        //Act 4 - an archer walking, its shadow at two moments of the clip
        ModelInstance walker = archer.CreateInstance(Standing(archer, new Vector3(0f, 0f, 0.6f), 1.4f, 0.9f));
        List<ModelInstance> walking = new List<ModelInstance> { scene[0], walker };
        string clip = archer.AnimationNames.Contains("walk") ? "walk" : archer.AnimationNames[0];
        walker.Animation.Play(clip, AnimationLoopMode.Loop, 1f, 0f);
        walker.Animation.Evaluate();
        Save("animated-pose-a.png", camera, Day(9, true), walking);
        walker.Animation.Play(clip, AnimationLoopMode.Loop, 1f, 0.45f);
        walker.Animation.Evaluate();
        Save("animated-pose-b.png", camera, Day(9, true), walking);

        //Assert
        File.Exists(Path.Combine(folder, "animated-pose-b.png")).Should().BeTrue();
    }
}
