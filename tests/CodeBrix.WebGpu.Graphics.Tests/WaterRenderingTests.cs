using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The water surface on the GPU: it draws over a simple scene and nothing changes when it is not drawn; refraction shifts
/// what lies beneath only where the surface slopes; deep water is darker and bluer than shallow water; the sun's shadow
/// darkens the caustics; a local light adds a highlight; a mask shapes the surface; a flow moves the detail with time; a
/// wave field shapes it; at 1 and 4 samples; and the frame-order refusals.
/// </summary>
/// <remarks>
/// The scene: a matte ground (8 x 8) at y = -depth below a water surface 8 x 8 at y = 0, seen from straight above through
/// an orthographic camera (x = -4..4 to pixels 0..64 left to right, z = -4..4 top to bottom); a hemispheric ambient and
/// the key light travelling along (1, -1, 0). The HDR target is read back as halves.
/// </remarks>
public class WaterRenderingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private static readonly Vector3 SunDirection = Vector3.Normalize(new Vector3(1f, -1f, 0f));
    private readonly GraphicsGpuFixture gpu;

    public WaterRenderingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    private static Camera Above() => new Camera
    {
        Projection = ProjectionKind.Orthographic,
        OrthographicHeight = 8f,
        Position = new Vector3(0f, 20f, 0f),
        Target = Vector3.Zero,
        Up = -Vector3.UnitZ,
        NearPlane = 0.1f,
        FarPlane = 100f,
    };

    private static SceneLighting Lighting(bool shadows = false)
    {
        SceneLighting lighting = new SceneLighting
        {
            Ambient = AmbientLighting.Hemisphere,
            AmbientColor = new Color4(0.3f, 0.3f, 0.3f),
            LightDirection = SunDirection,
            LightIntensity = 1.5f,
        };
        if (shadows) lighting.SunShadows = SunShadowSettings.Covering(new Vector3(-6f, -5f, -4f), new Vector3(4f, 4f, 4f));
        return lighting;
    }

    /// <summary>A still, plain surface (no ripples, no caustics), so a test turns on only what it checks.</summary>
    private static WaterSurface Plain() => new WaterSurface
    {
        Size = new Vector2(8f),
        Grid = 32,
        Detail = new WaterDetail { Strength = 0f },
        Look = new WaterLook { Caustics = null },
    };

    private static int Pixel(float world) => Math.Clamp((int)((world + 4f) / 8f * Size), 0, Size - 1);

    /// <summary>The linear RGB at the pixel over world (x, z).</summary>
    private static Vector3 At(float[] rgba, float x, float z)
    {
        int index = ((Pixel(z) * Size) + Pixel(x)) * 4;
        return new Vector3(rgba[index], rgba[index + 1], rgba[index + 2]);
    }

    /// <summary>The mean brightness over the world rectangle (x0..x1, z0..z1).</summary>
    private static double MeanLuma(float[] rgba, float x0, float x1, float z0, float z1)
    {
        double sum = 0;
        int count = 0;
        for (int py = Pixel(z0); py <= Pixel(z1); py++)
        {
            for (int px = Pixel(x0); px <= Pixel(x1); px++)
            {
                int index = ((py * Size) + px) * 4;
                sum += (0.2126 * rgba[index]) + (0.7152 * rgba[index + 1]) + (0.0722 * rgba[index + 2]);
                count++;
            }
        }

        return sum / count;
    }

    private static float LargestDifference(float[] a, float[] b)
    {
        float largest = 0f;
        for (int index = 0; index < a.Length; index++) largest = MathF.Max(largest, MathF.Abs(a[index] - b[index]));
        return largest;
    }

    private Model Ground(bool checker = false)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "ground", new Vector4(0.9f, 0.8f, 0.6f, 1f), 0f, 1f);
        if (checker)
        {
            Rgba32 dark = new Rgba32(40, 40, 40, 255);
            Rgba32 light = new Rgba32(230, 230, 230, 255);
            Rgba32[] pixels = new Rgba32[64];
            for (int index = 0; index < 64; index++) pixels[index] = ((index % 8) + (index / 8)) % 2 == 0 ? dark : light;
            Gltf.Toolkit.WithChannelColor(material, "BaseColor", Vector4.One);
            material.FindChannel("BaseColor").Value.SetTexture(0, TestGltf.Texture(root, 8, 8, pixels));
        }

        TestGltf.AddMesh(root, "ground", material, TestGltf.Quad(8f));
        return TestGltf.Load(gpu.Context, root, "ground");
    }

    private Model Ball()
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(root, "ball", TestGltf.Material(root, "ball", new Vector4(0.8f, 0.2f, 0.2f, 1f), 0f, 0.8f), TestGltf.Sphere(0.5f, 24, 12));
        return TestGltf.Load(gpu.Context, root, "ball");
    }

    private static Matrix4x4 Lying(float y) => Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(0f, y, 0f);

    /// <summary>What one render does.</summary>
    private sealed class Setup
    {
        public int Samples { get; init; } = 1;

        public float GroundDepth { get; init; } = 1f;

        public bool Checker { get; init; }

        public bool Shadows { get; init; }

        public SceneLighting Lighting { get; init; }

        public WaterSurface Surface { get; init; }

        public bool CaptureWithoutDrawing { get; init; }

        public bool PassSunShadow { get; init; } = true;

        public double Time { get; init; }

        public Vector3? Ball { get; init; }

        public bool GroundReceivesShadows { get; init; } = true;

        public WaterRenderer Renderer { get; init; }
    }

    /// <summary>Renders the scene (and the water) and reads the HDR target back as floats.</summary>
    private float[] Render(Setup setup)
    {
        GraphicsContext context = gpu.Context;
        using Model ground = Ground(setup.Checker);
        using Model ball = setup.Ball.HasValue ? Ball() : null;
        using ModelRenderer models = context.CreateModelRenderer();
        using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(Size, Size, setup.Samples, TextureFormat.RGBA16Float);
        WaterRenderer water = setup.Renderer;
        Camera camera = Above();
        SceneLighting lighting = setup.Lighting ?? Lighting(setup.Shadows);
        ModelInstance floor = ground.CreateInstance(Lying(-setup.GroundDepth));
        floor.ReceivesShadows = setup.GroundReceivesShadows;
        ModelInstance caster = setup.Ball.HasValue ? ball.CreateInstance(Matrix4x4.CreateTranslation(setup.Ball.Value)) : null;
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
            {
                models.Begin(pass, camera, lighting);
                models.Draw(floor);
                if (caster != null) models.Draw(caster);
                models.EndOpaque();
                if (water == null) models.EndBlended();
            }

            if (water != null)
            {
                water.CaptureScene(frame, hdr);
                using RenderPass pass = frame.BeginRenderPass(hdr.View, null, null);
                if (!setup.CaptureWithoutDrawing) water.Draw(pass, new WaterFrame(camera, lighting, setup.Time, setup.PassSunShadow ? models.SunShadowMap : null), setup.Surface ?? Plain());
                models.EndBlended(pass);
            }

            frame.Submit();
        }

        gpu.Context.TakeErrors().Should().BeEmpty();
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(hdr.Color.ReadPixels());
        float[] values = new float[halves.Length];
        for (int index = 0; index < values.Length; index++) values[index] = (float)halves[index];
        return values;
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void the_water_draws_over_the_scene_and_nothing_changes_when_it_is_not_drawn(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();

        //Act
        float[] scene = Render(new Setup { Samples = samples });
        float[] captured = Render(new Setup { Samples = samples, Renderer = water, CaptureWithoutDrawing = true });
        float[] watered = Render(new Setup { Samples = samples, Renderer = water });
        WaterRenderStats stats = water.LastStats;

        //Assert
        captured.Should().Equal(scene);
        LargestDifference(watered, scene).Should().BeGreaterThan(0.01f);
        stats.Captures.Should().Be(1);
        stats.Surfaces.Should().Be(1);
        stats.Vertices.Should().Be(6 * 32 * 32);
        stats.CaptureWidth.Should().Be(Size);
        water.PipelineCount.Should().Be(2);
    }

    [Fact]
    public void deep_water_is_darker_and_bluer_than_shallow_water()
    {
        //Arrange
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();

        //Act
        Vector3 shallow = At(Render(new Setup { Renderer = water, GroundDepth = 0.3f }), -2f, 2f);
        Vector3 deep = At(Render(new Setup { Renderer = water, GroundDepth = 4f }), -2f, 2f);

        //Assert - red is absorbed first
        deep.X.Should().BeLessThan(0.5f * shallow.X);
        (deep.Z / deep.X).Should().BeGreaterThan(shallow.Z / shallow.X);
    }

    [Fact]
    public void refraction_shifts_what_lies_beneath_only_where_the_surface_slopes()
    {
        //Arrange - a checker ground; strong open-water waves for the slopes
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        WaterSurface Surface(float refraction, bool waves)
        {
            WaterSurface surface = Plain();
            surface.Look.Refraction = refraction;
            if (waves) surface.OpenWaves = new OpenWaterWaves(new[] { new GerstnerWave { Wavelength = 2f, Amplitude = 0.12f, Steepness = 0.3f, Direction = 0.4f } });
            return surface;
        }

        //Act
        float[] flatStraight = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(0f, false) });
        float[] flatBent = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(0.95f, false) });
        float[] wavyStraight = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(0f, true) });
        float[] wavyBent = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(0.95f, true) });

        //Assert - a level surface bends nothing; a sloping one moves the checker's edges
        LargestDifference(flatStraight, flatBent).Should().BeLessThan(0.01f);
        LargestDifference(wavyStraight, wavyBent).Should().BeGreaterThan(0.1f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void the_suns_shadow_darkens_the_caustics(int cascades)
    {
        //Arrange - a ball 1.5 above the water and the key light along (1, -1, 0): the light that reaches the ground 1 below
        // the water around x = 1 entered the water in the ball's shadow (around x = 0). The ground itself does not receive
        // the models' shadow, so only the water's caustics can show it.
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        WaterSurface surface = Plain();
        surface.Look.Caustics = new WaterCaustics { Strength = 3f, Focus = 0f };
        surface.Look.SunGlint = 0f;
        SceneLighting Lit()
        {
            SceneLighting lighting = Lighting(true);
            if (cascades > 1) lighting.SunShadows.WithCascades(cascades, 40f);
            return lighting;
        }

        Setup Scene(bool passShadow) => new Setup { Renderer = water, Lighting = Lit(), GroundReceivesShadows = false, Ball = new Vector3(-1.5f, 1.5f, 0f), Surface = surface, PassSunShadow = passShadow, Time = 1.0 };

        //Act
        float[] unshadowed = Render(Scene(false));
        float[] shadowed = Render(Scene(true));

        //Assert - darker where the light entered in the shadow, the same in the sun (with cascades: the cascaded variant)
        water.PipelineCount.Should().Be(cascades > 1 ? 3 : 2);
        MeanLuma(shadowed, 0.7f, 1.3f, -0.3f, 0.3f).Should().BeLessThan(0.9 * MeanLuma(unshadowed, 0.7f, 1.3f, -0.3f, 0.3f));
        MeanLuma(shadowed, 2f, 3.5f, 1.5f, 3.5f).Should().BeApproximately(MeanLuma(unshadowed, 2f, 3.5f, 1.5f, 3.5f), 0.01 * MeanLuma(unshadowed, 2f, 3.5f, 1.5f, 3.5f));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void water_that_receives_no_shadow_binds_one_layer_of_the_suns_map(int cascades)
    {
        //Arrange - without the shadow the water is drawn in its one-map form, which binds the layer SunShadowMap.View shows:
        // with cascades the last one, a layer other than the first
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        WaterSurface surface = Plain();
        surface.Look.Caustics = new WaterCaustics { Strength = 3f, Focus = 0f };
        surface.Look.ReceivesShadows = false;
        SceneLighting Lit()
        {
            SceneLighting lighting = Lighting(true);
            if (cascades > 1) lighting.SunShadows.WithCascades(cascades, 40f);
            return lighting;
        }

        Setup Scene(bool passShadow) => new Setup { Renderer = water, Lighting = Lit(), GroundReceivesShadows = false, Ball = new Vector3(-1.5f, 1.5f, 0f), Surface = surface, PassSunShadow = passShadow, Time = 1.0 };

        //Act - each render checks that WebGPU reported no error
        float[] without = Render(Scene(false));
        float[] with = Render(Scene(true));

        //Assert - the same picture, and no cascaded variant made
        with.Should().Equal(without);
        water.PipelineCount.Should().Be(2);
    }

    [Fact]
    public void a_local_light_adds_a_highlight()
    {
        //Arrange - a point light just above the water
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        SceneLighting lit = Lighting();
        lit.LocalLights.Add(new PointLight(new Vector3(0.5f, 0.6f, 0.5f), new Color4(1f, 0.8f, 0.5f), 6f, 5f));
        WaterSurface with = Plain();
        with.Look.Roughness = 0.3f;
        WaterSurface without = Plain();
        without.Look.Roughness = 0.3f;
        without.Look.LocalLightHighlights = false;

        //Act
        float[] off = Render(new Setup { Renderer = water, Lighting = lit, Surface = without });
        int offLights = water.LastStats.LocalLights;
        float[] on = Render(new Setup { Renderer = water, Lighting = lit, Surface = with });
        int onLights = water.LastStats.LocalLights;

        //Assert
        offLights.Should().Be(0);
        onLights.Should().Be(1);
        MeanLuma(on, -0.5f, 1.5f, -0.5f, 1.5f).Should().BeGreaterThan(1.02 * MeanLuma(off, -0.5f, 1.5f, -0.5f, 1.5f));
        LargestDifference(on, off).Should().BeGreaterThan(0.1f);
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void a_mask_shapes_the_surface(int samples)
    {
        //Arrange - a round pool in the square
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        using WaterMask mask = gpu.Context.CreateWaterMask(WaterCoverage.Ellipse(64, 64, 2f));
        WaterSurface pool = Plain();
        pool.Mask = mask;

        //Act
        float[] scene = Render(new Setup { Samples = samples });
        float[] masked = Render(new Setup { Samples = samples, Renderer = water, Surface = pool });

        //Assert - the corners show the scene unchanged, the middle shows water
        At(masked, -3.8f, -3.8f).Should().Be(At(scene, -3.8f, -3.8f));
        At(masked, 3.8f, 3.8f).Should().Be(At(scene, 3.8f, 3.8f));
        Vector3.Distance(At(masked, 0f, 0f), At(scene, 0f, 0f)).Should().BeGreaterThan(0.01f);
        pool.OpacityAt(-3.8f, -3.8f).Should().Be(0f);
        pool.OpacityAt(0f, 0f).Should().Be(1f);
        water.PipelineCount.Should().Be(2);
    }

    [Fact]
    public void a_flow_moves_the_detail_with_time()
    {
        //Arrange
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        WaterSurface Surface(Vector2 flow)
        {
            WaterSurface surface = Plain();
            surface.Detail = new WaterDetail { Strength = 0.15f, Wavelength = 0.8f };
            surface.Look.Caustics = new WaterCaustics { Strength = 2f };
            surface.Flow = flow;
            return surface;
        }

        //Act
        float[] stillAtStart = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(Vector2.Zero), Time = 0.0 });
        float[] flowingAtStart = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(new Vector2(1.2f, 0f)), Time = 0.0 });
        float[] stillLater = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(Vector2.Zero), Time = 2.0 });
        float[] flowingLater = Render(new Setup { Renderer = water, Checker = true, Surface = Surface(new Vector2(1.2f, 0f)), Time = 2.0 });

        //Assert - at time 0 the flow has carried nothing yet; two seconds later it has
        flowingAtStart.Should().Equal(stillAtStart);
        LargestDifference(flowingLater, stillLater).Should().BeGreaterThan(0.02f);
    }

    [Fact]
    public void a_wave_field_shapes_the_surface()
    {
        //Arrange
        gpu.RequireDevice();
        using WaterRenderer water = gpu.Context.CreateWaterRenderer();
        using WaveField field = gpu.Context.CreateWaveField(new WaveFieldOptions { Columns = 64, Rows = 64, Size = new Vector2(8f), WaveSpeed = 1.5f });
        field.Drop(new WaveDrop(new Vector2(4f), 0.4f, 0.15f));
        for (int index = 0; index < 20; index++)
        {
            using GraphicsFrame frame = gpu.Context.BeginFrame();
            field.Update(frame, 1.0 / 60.0);
            frame.Submit();
        }

        WaterSurface rippled = Plain();
        rippled.Field = WaterField.Of(field);

        //Act
        float[] flat = Render(new Setup { Renderer = water, Checker = true });
        float[] ringed = Render(new Setup { Renderer = water, Checker = true, Surface = rippled });

        //Assert - the ring around the middle shows; far corners stay as the flat water
        LargestDifference(flat, ringed).Should().BeGreaterThan(0.05f);
        Vector3.Distance(At(ringed, -3.7f, -3.7f), At(flat, -3.7f, -3.7f)).Should().BeLessThan(0.01f);
    }

    [Fact]
    public void Draw_refuses_without_this_frames_capture_another_target_or_a_bad_grid()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using WaterRenderer water = context.CreateWaterRenderer();
        using HeadlessRenderTarget hdr = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float);
        using HeadlessRenderTarget other = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float);
        using HeadlessRenderTarget noDepth = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float, false);
        WaterFrame view = new WaterFrame(Above(), Lighting());
        Exception uncaptured;
        Exception wrongTarget;
        Exception badGrid;
        Exception depthless;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null)) uncaptured = Record.Exception(() => water.Draw(pass, view, Plain()));
            depthless = Record.Exception(() => water.CaptureScene(frame, noDepth));
            water.CaptureScene(frame, hdr);
            using (RenderPass pass = frame.BeginRenderPass(other.View, Color4.Black)) wrongTarget = Record.Exception(() => water.Draw(pass, view, Plain()));
            using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null))
            {
                WaterSurface huge = Plain();
                huge.Grid = WaterSurface.MaxGrid + 1;
                badGrid = Record.Exception(() => water.Draw(pass, view, huge));
            }

            frame.Submit();
        }

        //Assert
        uncaptured.Should().BeOfType<InvalidOperationException>();
        uncaptured.Message.Should().Contain("CaptureScene");
        wrongTarget.Should().BeOfType<InvalidOperationException>();
        wrongTarget.Message.Should().Contain("another target");
        badGrid.Should().BeOfType<ArgumentException>();
        depthless.Should().BeOfType<ArgumentException>();
        depthless.Message.Should().Contain("has none");
        context.TakeErrors().Should().BeEmpty();
    }
}
