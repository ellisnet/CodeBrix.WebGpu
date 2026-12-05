using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Effects;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The glow layer: the records, the axes, the flat facings and the near fade's terms (ported from the crate's
/// glow_layer.rs); on the GPU, glows added to the target keeping its alpha, hidden behind solid things, oriented and
/// stretched, pulsing as a function of the time given to Begin, at 1 and 4 samples, and the misuse errors.
/// </summary>
public class GlowLayerTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private static readonly Color4 Background = new Color4(0.1f, 0.1f, 0.1f, 0.5f);
    private readonly GraphicsGpuFixture gpu;

    public GlowLayerTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    /// <summary>An orthographic camera on +Z looking at the origin: x and y from -1 to 1 across the 64 x 64 target.</summary>
    private static Camera Front => new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 2f, Position = new Vector3(0f, 0f, 5f), Target = Vector3.Zero, NearPlane = 0.1f, FarPlane = 100f };

    private static int Pixel(float world) => Math.Clamp((int)((world + 1f) / 2f * Size), 0, Size - 1);

    [Fact]
    public void ToInstance_packs_a_glow_into_the_shaders_record()
    {
        //Arrange
        Glow glow = new Glow(new Vector3(1f, 2f, 3f), 0.5f, new Vector3(1f, 0.5f, -0.2f), 4f).WithPulse(new GlowPulse(2f, 1.5f, 0.25f));

        //Act
        GlowInstance record = glow.ToInstance();
        GlowInstance steady = new Glow(Vector3.Zero, 1f, Vector3.One, 1f).ToInstance();

        //Assert
        record.PositionSize.Should().Be(new Vector4(1f, 2f, 3f, 0.5f));
        record.Color.Should().Be(new Vector4(1f, 0.5f, 0f, 1f));
        record.Pulse.Should().Be(new Vector4(4f, 2f, 1f, 0.25f));
        steady.Pulse.Should().Be(new Vector4(1f, 0f, 0f, 0f));
        new GlowPulse().Should().Be(new GlowPulse(1f, 0.5f, 0f));
    }

    [Fact]
    public void an_oriented_glow_packs_its_axes_into_the_second_stream()
    {
        //Arrange
        GlowFacing facing = GlowFacing.Fixed(new Vector3(2f, 0f, 0f), new Vector3(0f, 0.5f, 0f));

        //Act
        GlowAxes axes = facing.Axes;
        Vector3 corner = new Vector3(1f, 0f, 0f) + ((axes.Right + axes.Up) * (2f * 0.5f));

        //Assert
        default(GlowFacing).Should().Be(GlowFacing.Camera);
        GlowFacing.Camera.IsFixed.Should().BeFalse();
        axes.Should().Be(new GlowAxes(new Vector3(2f, 0f, 0f), new Vector3(0f, 0.5f, 0f)));
        corner.Should().Be(new Vector3(3f, 0.5f, 0f));
    }

    [Fact]
    public void Flat_lies_on_the_ground_or_stands_up_with_its_aspect()
    {
        //Arrange
        static bool Close(Vector3 a, Vector3 b) => (a - b).Length() < 1e-5f;
        GlowFacing ground = GlowFacing.Flat(Vector3.UnitY, 1f);
        GlowFacing upright = GlowFacing.Flat(Vector3.UnitZ, 3f);

        //Act / Assert
        (Close(ground.Right, Vector3.UnitX) && Close(ground.Up, -Vector3.UnitZ)).Should().BeTrue();
        Close(Vector3.Cross(ground.Right, ground.Up), Vector3.UnitY).Should().BeTrue();
        (Close(upright.Right, Vector3.UnitX) && Close(upright.Up, new Vector3(0f, 3f, 0f))).Should().BeTrue();
        foreach (Vector3 normal in new[] { new Vector3(1f, 0f, 1f), new Vector3(-0.3f, 0.2f, 0.9f), -Vector3.UnitY, new Vector3(0f, -1f, 0.0001f) })
        {
            GlowFacing facing = GlowFacing.Flat(normal, 2f);
            MathF.Abs(facing.Right.Length() - 1f).Should().BeLessThan(1e-5f);
            MathF.Abs(facing.Up.Length() - 2f).Should().BeLessThan(1e-5f);
            MathF.Abs(Vector3.Dot(facing.Right, facing.Up)).Should().BeLessThan(1e-5f);
            Close(Vector3.Cross(facing.Right, facing.Up / 2f), Vector3.Normalize(normal)).Should().BeTrue(normal.ToString());
        }

        GlowFacing.Flat(Vector3.Zero, -1f).Up.Should().Be(Vector3.Zero);
    }

    [Fact]
    public void the_near_fade_is_off_by_default_and_its_terms_are_kept_in_order()
    {
        //Act
        Vector2 flipped = new GlowNearFade(2f, 1f).ShaderTerms;
        Vector2 zero = new GlowNearFade(0f, 0f).ShaderTerms;
        Vector2 odd = new GlowNearFade(float.NaN, float.PositiveInfinity).ShaderTerms;

        //Assert
        new GlowNearFade().Should().Be(new GlowNearFade(0.5f, 2f));
        new GlowNearFade().ShaderTerms.Should().Be(new Vector2(0.5f, 2f));
        new GlowNearFade(-1f, 1f).ShaderTerms.Should().Be(new Vector2(0f, 1f));
        (flipped.X == 2f && flipped.Y > 2f).Should().BeTrue();
        zero.Y.Should().BeGreaterThan(0f);
        (odd.X == 0f && float.IsFinite(odd.Y) && odd.Y > 0f).Should().BeTrue();
    }

    private float[] Render(int samples, Action<GlowLayer> add, double time = 0, Action<RenderPass> before = null)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA16Float);
        using GlowLayer glows = context.CreateGlowLayer();
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Background))
            {
                before?.Invoke(pass);
                glows.Begin(pass, Front, time);
                add(glows);
                glows.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        byte[] bytes = target.Color.ReadPixels();
        float[] values = new float[bytes.Length / 2];
        for (int index = 0; index < values.Length; index++) values[index] = (float)BitConverter.ToHalf(bytes, index * 2);
        return values;
    }

    private static Vector4 At(float[] values, float x, float y)
    {
        int index = ((Pixel(-y) * Size) + Pixel(x)) * 4;
        return new Vector4(values[index], values[index + 1], values[index + 2], values[index + 3]);
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void End_adds_camera_facing_glows_to_the_target_and_keeps_its_alpha(int samples)
    {
        //Arrange
        gpu.RequireDevice();

        //Act - a 1.6-wide orange glow of intensity 2 at the centre
        float[] values = Render(samples, glows => glows.Add(new Glow(Vector3.Zero, 1.6f, new Vector3(1f, 0.5f, 0f), 2f)));

        //Assert - centre: background plus about 2 x colour; edge (0.4 away = r 0.5): plus 2 x colour x 0.42; outside untouched
        Vector4 centre = At(values, 0.02f, 0.02f);
        centre.X.Should().BeApproximately(0.1f + 2f, 0.06f);
        centre.Y.Should().BeApproximately(0.1f + 1f, 0.03f);
        centre.Z.Should().BeApproximately(0.1f, 0.003f);
        centre.W.Should().Be(0.5f);
        At(values, 0.4f, 0f).X.Should().BeApproximately(0.1f + (2f * GlowDrawing.Falloff(0.5f)), 0.08f);
        At(values, 0.9f, 0.9f).Should().Be(new Vector4((float)(Half)0.1f, (float)(Half)0.1f, (float)(Half)0.1f, 0.5f));
    }

    [Fact]
    public void End_hides_glows_behind_solid_things_and_never_writes_depth()
    {
        //Arrange - an unlit grey card in front of the glow covering the left half (x below 0)
        gpu.RequireDevice();
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "card", new Vector4(0.5f, 0.5f, 0.5f, 1f), 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", new Vector4(0.5f, 0.5f, 0.5f, 1f));
        TestGltf.AddMesh(root, "card", material, TestGltf.Quad(4f));
        using Model card = TestGltf.Load(gpu.Context, root, "card");
        using ModelRenderer models = gpu.Context.CreateModelRenderer();
        ModelInstance instance = card.CreateInstance(Matrix4x4.CreateTranslation(-2f, 0f, 1f));
        void Solid(RenderPass pass)
        {
            models.Begin(pass, Front, new SceneLighting { Ambient = AmbientLighting.Hemisphere, AmbientColor = Color4.Black, LightIntensity = 0f });
            models.Draw(instance);
            models.End();
        }

        //Act - two glows at the same place: if the first wrote depth, the second would be hidden by it
        float[] values = Render(1, glows =>
        {
            glows.Add(new Glow(Vector3.Zero, 1.6f, Vector3.One, 1f));
            glows.Add(new Glow(Vector3.Zero, 1.6f, Vector3.One, 1f));
        }, 0, Solid);

        //Assert
        At(values, -0.3f, 0f).X.Should().BeApproximately(0.5f, 0.01f);
        At(values, 0.3f, 0f).X.Should().BeApproximately(0.1f + (2f * GlowDrawing.Falloff(0.3f / 0.8f)), 0.08f);
    }

    [Fact]
    public void AddOriented_lays_fixed_glows_along_their_axes_in_a_second_draw()
    {
        //Arrange
        gpu.RequireDevice();
        GlowLayer used = null;

        //Act - a glow stretched twice as wide and squeezed to a quarter as tall; one lying on the ground (edge-on: nothing)
        float[] values = Render(1, glows =>
        {
            used = glows;
            glows.AddOriented(new Glow(Vector3.Zero, 1f, Vector3.One, 1f), GlowFacing.Fixed(new Vector3(2f, 0f, 0f), new Vector3(0f, 0.5f, 0f)));
            glows.AddOriented(new Glow(new Vector3(0f, 0.7f, 0f), 1f, Vector3.One, 1f), GlowFacing.Flat(Vector3.UnitY, 1f));
            glows.AddOriented(new Glow(new Vector3(0.7f, -0.7f, 0f), 0.2f, Vector3.One, 1f), GlowFacing.Camera);
        });

        //Assert
        At(values, 0.6f, 0f).X.Should().BeApproximately(0.1f + GlowDrawing.Falloff(0.6f), 0.05f);
        At(values, 0f, 0.35f).X.Should().BeApproximately(0.1f, 0.003f);
        At(values, 0f, 0.7f).X.Should().BeApproximately(0.1f, 0.003f);
        At(values, 0.7f, -0.7f).X.Should().BeGreaterThan(0.5f);
        used.LastGlowCount.Should().Be(3);
        used.LastDrawCallCount.Should().Be(2);
    }

    [Fact]
    public void a_pulse_is_a_function_of_the_time_given_to_Begin()
    {
        //Arrange
        gpu.RequireDevice();
        Glow glow = new Glow(Vector3.Zero, 1.6f, Vector3.One, 1f).WithPulse(new GlowPulse(1f, 1f, 0f));
        float Centre(double time) => At(Render(1, glows => glows.Add(glow), time), 0.02f, 0.02f).X - 0.1f;

        //Act
        float peak = Centre(0.0);
        float quarter = Centre(0.25);
        float trough = Centre(0.5);
        float again = Centre(3.0);

        //Assert
        peak.Should().BeApproximately(1f, 0.03f);
        quarter.Should().BeApproximately(0.5f, 0.03f);
        trough.Should().BeApproximately(0f, 0.003f);
        again.Should().Be(peak);
    }

    [Fact]
    public void the_near_fade_dims_a_glow_the_camera_is_inside()
    {
        //Arrange - a glow 5 wide at the origin, the camera 5 away (one size): half way through the default fade
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float);
        using GlowLayer glows = context.CreateGlowLayer();
        float Centre(GlowNearFade? fade)
        {
            glows.NearFade = fade;
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
                {
                    glows.Begin(pass, Front, 0);
                    glows.Add(new Glow(Vector3.Zero, 5f, Vector3.One, 1f));
                    glows.End();
                }

                frame.Submit();
            }

            byte[] bytes = target.Color.ReadPixels();
            return (float)BitConverter.ToHalf(bytes, ((Size / 2 * Size) + (Size / 2)) * 8);
        }

        //Act
        float off = Centre(null);
        float on = Centre(new GlowNearFade());

        //Assert - one size away: smoothstep((1 - 0.5) / 1.5) = 0.259
        off.Should().BeApproximately(1f, 0.02f);
        on.Should().BeApproximately(GlowDrawing.NearFade(1f, 0.5f, 2f), 0.02f);
    }

    [Fact]
    public void the_layer_reports_misuse()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float);
        using GlowLayer glows = context.CreateGlowLayer();
        Action endWithoutBegin = () => glows.End();

        //Act / Assert
        endWithoutBegin.Should().Throw<InvalidOperationException>().WithMessage("*without Begin*");
        glows.Add(new Glow(Vector3.Zero, 1f, Vector3.One, 1f));
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                glows.Begin(pass, Front, 0);
                Action twice = () => glows.Begin(pass, Front, 0);
                twice.Should().Throw<InvalidOperationException>();
                glows.Add(new Glow(Vector3.Zero, 1f, Vector3.One, 1f));
                Action end = () => glows.End();
                end.Should().Throw<InvalidOperationException>().WithMessage("1 glow(s) were added outside Begin/End*");
            }

            frame.Submit();
        }

        glows.LastGlowCount.Should().Be(1);
        glows.IsDrawing.Should().BeFalse();
        context.TakeErrors().Should().BeEmpty();
    }
}
