using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Level of detail on the GPU: the level the distance calls for, the distance scale and the hysteresis through the
/// renderer, a cross-fade whose two levels cover every pixel exactly once (1 and 4 samples), blended parts fading by
/// alpha, a fading level's shadow thinning out with it, culling of the whole object and the frame statistics.
/// </summary>
public class LodRenderingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public LodRenderingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    private static SceneLighting Dark => new SceneLighting { Ambient = AmbientLighting.Hemisphere, LightIntensity = 0f, AmbientColor = Color4.Black };

    /// <summary>An orthographic camera on +Z at <paramref name="distance" /> looking at the origin, 2 units high.</summary>
    private static Camera Front(float distance) => new Camera
    {
        Projection = ProjectionKind.Orthographic,
        OrthographicHeight = 2f,
        Position = new Vector3(0f, 0f, distance),
        Target = Vector3.Zero,
        NearPlane = 0.1f,
        FarPlane = 1000f,
    };

    private Model UnlitQuad(Vector4 color, bool blend = false)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "quad", color, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        if (blend) material.Alpha = Gltf.AlphaMode.BLEND;
        TestGltf.AddMesh(root, "quad", material, TestGltf.Quad(4f));
        return TestGltf.Load(gpu.Context, root, "quad");
    }

    private byte[] Render(ModelRenderer renderer, Camera camera, SceneLighting lighting, int samples, LodInstance lod, out LodState state, params ModelInstance[] instances)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA8UnormSrgb);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, camera, lighting);
                foreach (ModelInstance instance in instances) renderer.Draw(instance);
                state = renderer.DrawLod(lod);
                renderer.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    [Fact]
    public void DrawLod_draws_the_level_the_distance_calls_for_and_follows_the_distance_scale()
    {
        //Arrange - red out to 5, green out to 10, blue out to 20 (a cut-off), hard switches
        gpu.RequireDevice();
        using Model red = UnlitQuad(new Vector4(1, 0, 0, 1));
        using Model green = UnlitQuad(new Vector4(0, 1, 0, 1));
        using Model blue = UnlitQuad(new Vector4(0, 0, 1, 1));
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        LodInstance Make() => new LodInstance(Matrix4x4.Identity, new[] { new LodLevel(red.CreateInstance(), 5f), new LodLevel(green.CreateInstance(), 10f), new LodLevel(blue.CreateInstance(), 20f) }) { FadeBand = 0f };
        (byte, byte, byte, byte) Center(float distance, LodInstance lod, out LodState state) => TestPixels.At(Render(renderer, Front(distance), Dark, 1, lod, out state), Size, Size / 2, Size / 2);

        //Act / Assert - each distance with a fresh object (no hysteresis carried over)
        Center(3f, Make(), out LodState near).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        near.Should().Be(LodState.Whole(0));
        Center(7f, Make(), out _).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        Center(15f, Make(), out _).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        Center(25f, Make(), out LodState far).Should().Be(((byte)0, (byte)0, (byte)0, (byte)255));
        far.Should().Be(LodState.BeyondCutOff);
        renderer.LodDistanceScale = 2f;
        Center(7f, Make(), out LodState scaled).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        scaled.Should().Be(LodState.Whole(0));
        renderer.LodDistanceScale = -1f;
        renderer.LodDistanceScale.Should().Be(1f);

        // The hysteresis through the renderer: coming from 9.9, a camera at 10.1 still sees level 1 (2 % slack).
        LodInstance hovering = Make();
        Center(9.9f, hovering, out _).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        Center(10.1f, hovering, out LodState held).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        held.Should().Be(LodState.Whole(1));
        Center(10.3f, hovering, out _).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void a_cross_fade_covers_every_pixel_exactly_once_with_the_two_levels(int samples)
    {
        //Arrange - red (level 0) in front of green (level 1, 0.1 behind): a pixel drawn by both would show red, so the red
        // count is exactly level 0's share only when no pixel is covered twice; no black pixel means no hole
        gpu.RequireDevice();
        using Model red = UnlitQuad(new Vector4(1, 0, 0, 1));
        using Model green = UnlitQuad(new Vector4(0, 1, 0, 1));
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        LodInstance lod = new LodInstance(Matrix4x4.Identity, new[]
        {
            new LodLevel(red.CreateInstance(), 10f / 0.95f),
            new LodLevel(green.CreateInstance(Matrix4x4.CreateTranslation(0f, 0f, -0.1f)), float.PositiveInfinity),
        });

        //Act
        byte[] pixels = Render(renderer, Front(10f), Dark, samples, lod, out LodState state);

        //Assert
        state.Kind.Should().Be(LodStateKind.Fading);
        state.Progress.Should().BeApproximately(0.5f, 1f / 64f);
        int reds = 0;
        int greens = 0;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                (byte r, byte g, byte b, _) = TestPixels.At(pixels, Size, x, y);
                if (r == 255 && g == 0 && b == 0) reds++;
                else if (r == 0 && g == 255 && b == 0) greens++;
                else Assert.Fail("pixel (" + x + ", " + y + ") is neither level's colour: " + (r, g, b));
            }
        }

        reds.Should().Be((int)MathF.Round(Size * Size * (1f - state.Progress)));
        greens.Should().Be((int)MathF.Round(Size * Size * state.Progress));
        renderer.FrameStats.FadingLods.Should().Be(1);
    }

    [Fact]
    public void a_blended_part_of_a_fading_level_fades_by_alpha_without_holes()
    {
        //Arrange - one blended white level fading out towards its cut-off, half way
        gpu.RequireDevice();
        using Model glass = UnlitQuad(new Vector4(1, 1, 1, 1), blend: true);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        LodInstance lod = new LodInstance(Matrix4x4.Identity, new[] { new LodLevel(glass.CreateInstance(), 10f / 0.95f) });

        //Act
        byte[] pixels = Render(renderer, Front(10f), Dark, 1, lod, out LodState state);

        //Assert - 0.5 linear white over black everywhere, sRGB-encoded (188)
        state.Should().Be(LodState.Fade(0, -1, 0.5f));
        for (int y = 0; y < Size; y += 3)
        {
            for (int x = 0; x < Size; x += 3) TestPixels.Near(TestPixels.At(pixels, Size, x, y), 188, 188, 188, 3).Should().BeTrue();
        }
    }

    [Fact]
    public void a_fading_levels_shadow_thins_out_with_it()
    {
        //Arrange - the shadow scene of ShadowRenderingTests: a ball 2 m up casts onto the ground at (2, 0, 0)
        gpu.RequireDevice();
        Gltf.ModelRoot groundRoot = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(groundRoot, "ground", TestGltf.Material(groundRoot, "ground", Vector4.One, 0f, 1f), TestGltf.Quad(8f));
        using Model ground = TestGltf.Load(gpu.Context, groundRoot, "ground");
        Gltf.ModelRoot ballRoot = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(ballRoot, "ball", TestGltf.Material(ballRoot, "ball", new Vector4(0.8f, 0.2f, 0.2f, 1f), 0f, 0.8f), TestGltf.Sphere(0.5f, 24, 12));
        using Model ball = TestGltf.Load(gpu.Context, ballRoot, "ball");
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance floor = ground.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f));
        Camera above = new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 8f, Position = new Vector3(0f, 20f, 0f), Target = Vector3.Zero, Up = -Vector3.UnitZ, NearPlane = 0.1f, FarPlane = 100f };
        SceneLighting lighting = new SceneLighting
        {
            Ambient = AmbientLighting.Hemisphere,
            AmbientColor = new Color4(0.2f, 0.2f, 0.2f),
            LightDirection = Vector3.Normalize(new Vector3(1f, -1f, 0f)),
            LightIntensity = 1f,
            SunShadows = SunShadowSettings.Covering(new Vector3(-6f, -1f, -4f), new Vector3(4f, 4f, 4f)),
        };

        // The object is 18 m from the camera: a whole level (out to 100), and a level fading out half way to its cut-off.
        LodInstance Lod(float maxDistance) => new LodInstance(Matrix4x4.CreateTranslation(0f, 2f, 0f), new[] { new LodLevel(ball.CreateInstance(), maxDistance) });
        double ShadowLuma(byte[] pixels)
        {
            double sum = 0;
            int count = 0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float wx = (((x + 0.5f) / Size) * 8f) - 4f;
                    float wz = (((y + 0.5f) / Size) * 8f) - 4f;
                    if (((wx - 2f) * (wx - 2f)) + (wz * wz) > 0.3f * 0.3f) continue;
                    sum += TestPixels.Luma(pixels, Size, x, y);
                    count++;
                }
            }

            return sum / count;
        }

        //Act
        double whole = ShadowLuma(Render(renderer, above, lighting, 1, Lod(100f), out LodState wholeState, floor));
        double faded = ShadowLuma(Render(renderer, above, lighting, 1, Lod(18f / 0.95f), out LodState fadedState, floor));
        double gone = ShadowLuma(Render(renderer, above, lighting, 1, Lod(10f), out LodState goneState, floor));

        //Assert - half the shadow map's texels keep the caster: the shadow is about half as dark
        wholeState.Should().Be(LodState.Whole(0));
        fadedState.Should().Be(LodState.Fade(0, -1, 0.5f));
        goneState.Should().Be(LodState.BeyondCutOff);
        (gone - whole).Should().BeGreaterThan(30.0);
        double share = (faded - whole) / (gone - whole);
        share.Should().BeInRange(0.25, 0.75);
    }

    [Fact]
    public void SelectLod_culls_the_whole_object_first_and_counts_it()
    {
        //Arrange - culling on, the object far to the side of the view
        gpu.RequireDevice();
        using Model red = UnlitQuad(new Vector4(1, 0, 0, 1));
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        renderer.FrustumCulling = true;
        LodInstance lod = new LodInstance(Matrix4x4.CreateTranslation(50f, 0f, 0f), new[] { new LodLevel(red.CreateInstance(), 100f) });
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
        LodState selected;
        LodState drawn;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, Front(10f), Dark);
                selected = renderer.SelectLod(lod);
                drawn = renderer.DrawLod(lod);
                renderer.EndOpaque();
                Action late = () => renderer.SelectLod(lod);
                late.Should().Throw<InvalidOperationException>();
                renderer.EndBlended();
            }

            frame.Submit();
        }

        //Assert
        selected.Should().Be(LodState.Culled);
        drawn.Should().Be(LodState.Culled);
        lod.State.Should().Be(LodState.Culled);
        renderer.FrameStats.CulledLods.Should().Be(1);
        renderer.LastInstanceCount.Should().Be(0);
        Action outside = () => renderer.DrawLod(lod);
        outside.Should().Throw<InvalidOperationException>();
    }
}
