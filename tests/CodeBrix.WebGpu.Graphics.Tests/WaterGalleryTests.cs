using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Opt-in renders for a visual check of the water (set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder): a pond stirred by drops
/// in a lit scene with models, the sky and the sun's shadow at three times and as a numbered frame sequence, open water
/// with a floating buoy at two times, masked pools (an ellipse and an outline), flowing water and rain. HDR, 4 samples,
/// bloom, Khronos PBR Neutral tone mapping; the library's default water look unless a scene says otherwise.
/// </summary>
public class WaterGalleryTests : IClassFixture<GraphicsGpuFixture>
{
    private const int W = 640;
    private const int H = 400;
    private readonly GraphicsGpuFixture gpu;

    public WaterGalleryTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private static string Asset(string set, string file) => Path.Combine(AppContext.BaseDirectory, "Assets", set, file);

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 extent = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(extent.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }

    /// <summary>A terrain of <paramref name="height" />(x, z) over a <paramref name="size" /> square, coloured sand below the water and grass above.</summary>
    private Model Terrain(float size, int cells, Func<float, float, float> height)
    {
        int n = cells + 1;
        Vector3[] positions = new Vector3[n * n];
        Vector3[] normals = new Vector3[n * n];
        Vector2[] uvs = new Vector2[n * n];
        Vector4[] colors = new Vector4[n * n];
        float step = size / cells;
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                float x = (i * step) - (size / 2f);
                float z = (j * step) - (size / 2f);
                float y = height(x, z);
                int index = (j * n) + i;
                positions[index] = new Vector3(x, y, z);
                float dx = height(x + 0.01f, z) - height(x - 0.01f, z);
                float dz = height(x, z + 0.01f) - height(x, z - 0.01f);
                normals[index] = Vector3.Normalize(new Vector3(-dx / 0.02f, 1f, -dz / 0.02f));
                uvs[index] = new Vector2(i / (float)cells, j / (float)cells);
                Vector3 sand = new Vector3(0.72f, 0.62f, 0.45f);
                Vector3 grass = new Vector3(0.28f, 0.45f, 0.18f);
                float pebbles = MathF.Sin(x * 5.3f) * MathF.Sin(z * 5.9f) > 0f ? 1f : 0.82f;
                float shade = (0.85f + (0.15f * MathF.Sin((x * 3.1f) + (z * 2.3f)) * MathF.Sin(z * 4.7f))) * (y < 0f ? pebbles : 1f);
                Vector3 color = Vector3.Lerp(sand, grass, SmoothStep(0.02f, 0.18f, y)) * shade;
                colors[index] = new Vector4(color, 1f);
            }
        }

        List<int> indices = new List<int>();
        for (int j = 0; j < cells; j++)
        {
            for (int i = 0; i < cells; i++)
            {
                int a = (j * n) + i;
                int b = a + n;
                int c = a + 1;
                int d = b + 1;
                indices.AddRange(new[] { a, b, c, c, b, d });
            }
        }

        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(root, "terrain", TestGltf.Material(root, "terrain", Vector4.One, 0f, 0.95f), new TestGltf.Geometry { Positions = positions, Normals = normals, TexCoords = uvs, Colors = colors, Indices = indices.ToArray() });
        return TestGltf.Load(gpu.Context, root, "terrain");
    }

    private Model Plain(string name, Vector4 color, TestGltf.Geometry geometry, float roughness = 0.8f)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(root, name, TestGltf.Material(root, name, color, 0f, roughness), geometry);
        return TestGltf.Load(gpu.Context, root, name);
    }

    private Model Checker(float size, int tiles)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "tiles", Vector4.One, 0f, 0.9f);
        CodeBrix.Imaging.PixelFormats.Rgba32[] pixels = new CodeBrix.Imaging.PixelFormats.Rgba32[tiles * tiles];
        for (int index = 0; index < pixels.Length; index++)
        {
            bool dark = ((index % tiles) + (index / tiles)) % 2 == 0;
            pixels[index] = dark ? new CodeBrix.Imaging.PixelFormats.Rgba32(70, 110, 150, 255) : new CodeBrix.Imaging.PixelFormats.Rgba32(235, 230, 215, 255);
        }

        material.FindChannel("BaseColor").Value.SetTexture(0, TestGltf.Texture(root, tiles, tiles, pixels));
        TestGltf.AddMesh(root, "tiles", material, TestGltf.Quad(size));
        return TestGltf.Load(gpu.Context, root, "tiles");
    }

    /// <summary>The mean of blue minus red (0..255) over the pond's open middle in an RGBA8 picture: above zero where the water is drawn, below zero on the bare sand.</summary>
    private static double PondBlueness(byte[] rgba)
    {
        double sum = 0;
        int count = 0;
        for (int y = 200; y < 260; y++)
        {
            for (int x = 150; x < 330; x++)
            {
                int index = ((y * W) + x) * 4;
                sum += rgba[index + 2] - rgba[index];
                count++;
            }
        }

        return sum / count;
    }

    /// <summary>
    /// Opt-in stress (CODEBRIX_WEBGPU_WATER_STRESS = rounds; CODEBRIX_WEBGPU_WATER_STRESS_LOG = an optional file for one
    /// line per frame): the gallery's pond sequence with FRESH targets every frame, as the gallery renders it. Every frame
    /// must show the water (blue over the pond's middle) and match the first round's frame (the scene is a function of
    /// time). Made for the one broken saved pond frame: the capture's depth groups were kept by native view handle, which a
    /// new target's view can reuse, and a few frames in a hundred copied the previous frame's depth.
    /// </summary>
    [Fact]
    public void water_is_drawn_in_every_frame_of_a_stressed_pond_sequence()
    {
        //Arrange
        string setting = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_WATER_STRESS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(setting), "Opt-in: set CODEBRIX_WEBGPU_WATER_STRESS to a number of rounds of the pond's 24-frame sequence to render (fresh targets every frame, as the water gallery).");
        gpu.RequireDevice();
        int rounds = Math.Max(1, int.Parse(setting, CultureInfo.InvariantCulture));
        string log = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_WATER_STRESS_LOG");
        GraphicsContext context = gpu.Context;
        using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
        using Model rock = Plain("rock", new Vector4(0.42f, 0.4f, 0.38f, 1f), TestGltf.Sphere(1f, 24, 12), 0.95f);
        using ModelRenderer models = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        using BloomRenderer bloom = context.CreateBloomRenderer();
        using WaterRenderer water = context.CreateWaterRenderer();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;

        static float Basin(float x, float z)
        {
            float r = MathF.Sqrt(((x / 6f) * (x / 6f)) + ((z / 4f) * (z / 4f)));
            return (-0.9f + (1.15f * SmoothStep(0.45f, 1.05f, r))) + (0.05f * MathF.Sin(x * 1.3f) * MathF.Cos(z * 1.7f));
        }

        using Model pondTerrain = Terrain(22f, 160, Basin);
        Vector3 island = new Vector3(1.6f, -0.25f, -0.9f);
        List<ModelInstance> pondScene = new List<ModelInstance>
        {
            pondTerrain.CreateInstance(),
            rock.CreateInstance(Matrix4x4.CreateScale(0.75f, 0.5f, 0.6f) * Matrix4x4.CreateTranslation(island)),
            tree.CreateInstance(Standing(tree, new Vector3(-6.2f, Basin(-6.2f, -3.2f), -3.2f), 3.2f, 0.3f)),
            tree.CreateInstance(Standing(tree, new Vector3(5.8f, Basin(5.8f, -3.8f), -3.8f), 2.8f, 1.2f)),
            tree.CreateInstance(Standing(tree, new Vector3(0.5f, Basin(0.5f, -5.2f), -5.2f), 3.6f, 2f)),
            archer.CreateInstance(Standing(archer, new Vector3(-4.6f, Basin(-4.6f, 2.6f), 2.6f), 1.6f, 2.4f)),
            archer.CreateInstance(Standing(archer, new Vector3(4.4f, Basin(4.4f, 2.4f), 2.4f), 1.6f, -2.2f)),
        };
        SceneLighting light = new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(0.45f, -0.8f, 0.4f)), LightIntensity = 2.6f, EnvironmentIntensity = 0.8f };
        light.SunShadows = SunShadowSettings.Covering(new Vector3(-11f, -2f, -11f), new Vector3(11f, 5f, 11f));
        Camera camera = new Camera { Position = new Vector3(0f, 5.2f, 9.5f), Target = new Vector3(0f, -0.4f, -0.5f), FieldOfView = 0.9f, FarPlane = 200f };
        using WaveField field = context.CreateWaveField(new WaveFieldOptions { Columns = 288, Rows = 192, Size = new Vector2(12f, 8f), WaveSpeed = 1.4f, Damping = 0.7f, Label = "pond" });
        WaterSurface pond = new WaterSurface { Size = new Vector2(12f, 8f), Grid = 192, Field = WaterField.Of(field) };
        WaveMask shores = WaveMask.FromFunction(288, 192, (u, v) => SmoothStep(-0.18f, 0f, Basin((u - 0.5f) * 12f, (v - 0.5f) * 8f)));
        shores.AddDisc(new Vector2((island.X + 6f) / 12f, (island.Z + 4f) / 8f), 0.04f, 1f);
        field.SetMask(shores);
        byte[][] first = new byte[24][];
        List<string> failures = new List<string>();
        List<string> lines = new List<string>();
        double lowest = double.MaxValue;

        //Act
        for (int round = 0; round < rounds; round++)
        {
            using (GraphicsFrame frame = context.BeginFrame())
            {
                field.Reset(frame);
                frame.Submit();
            }

            field.Drop(new WaveDrop(pond.ToField(new Vector3(-2.2f, 0f, 0.4f)), 0.35f, 0.22f));
            field.Drop(new WaveDrop(pond.ToField(new Vector3(2.4f, 0f, 1.6f)), 0.3f, 0.18f));
            field.Drop(new WaveDrop(pond.ToField(new Vector3(-0.3f, 0f, -1.8f)), 0.25f, 0.15f));
            for (int index = 0; index < 24; index++)
            {
                double at = (index + 1) / 24.0;
                byte[] pixels;
                using (HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA16Float))
                using (HeadlessRenderTarget final = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false))
                {
                    using (GraphicsFrame frame = context.BeginFrame())
                    {
                        field.Update(frame, 1.0 / 24.0);
                        using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
                        {
                            models.Begin(pass, camera, light);
                            foreach (ModelInstance instance in pondScene) models.Draw(instance);
                            models.EndOpaque();
                            sky.Draw(pass, camera, light);
                        }

                        water.CaptureScene(frame, hdr);
                        using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null))
                        {
                            water.Draw(pass, new WaterFrame(camera, light, at, models.SunShadowMap), pond);
                            models.EndBlended(pass);
                        }

                        bloom.Apply(frame, hdr.Color);
                        toneMapper.Apply(frame, hdr.Color, final.View);
                        frame.Submit();
                    }

                    pixels = final.ReadRgba();
                }

                GraphicsError[] errors = context.TakeErrors();
                double blueness = PondBlueness(pixels);
                lowest = Math.Min(lowest, blueness);
                int differing = 0;
                if (first[index] == null)
                {
                    first[index] = pixels;
                }
                else
                {
                    for (int byteIndex = 0; byteIndex < pixels.Length; byteIndex++)
                    {
                        if (Math.Abs(pixels[byteIndex] - first[index][byteIndex]) > 2) differing++;
                    }
                }

                string line = "round " + round + " frame " + index.ToString("00", CultureInfo.InvariantCulture) + " blueness " + blueness.ToString("0.00", CultureInfo.InvariantCulture) + " differing " + differing + " errors " + errors.Length;
                lines.Add(line);
                if (blueness <= 0 || differing > 100 || errors.Length > 0) failures.Add(line + (errors.Length > 0 ? " " + string.Join(" | ", errors) : string.Empty));
            }
        }

        if (!string.IsNullOrWhiteSpace(log)) File.WriteAllLines(log, lines);

        //Assert
        failures.Should().BeEmpty("every frame of " + rounds + " rounds should show the water (lowest blueness " + lowest.ToString("0.00", CultureInfo.InvariantCulture) + ")");
    }

    [Fact]
    public void renders_water_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of the water.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        string frames = Path.Combine(folder, "pond-frames");
        Directory.CreateDirectory(frames);
        GraphicsContext context = gpu.Context;
        using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
        using Model rock = Plain("rock", new Vector4(0.42f, 0.4f, 0.38f, 1f), TestGltf.Sphere(1f, 24, 12), 0.95f);
        using Model buoy = Plain("buoy", new Vector4(0.9f, 0.25f, 0.15f, 1f), TestGltf.Sphere(1f, 24, 12), 0.5f);
        using Model pole = Plain("pole", new Vector4(0.95f, 0.95f, 0.9f, 1f), TestGltf.Sphere(1f, 12, 6), 0.6f);
        using ModelRenderer models = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        using BloomRenderer bloom = context.CreateBloomRenderer();
        using WaterRenderer water = context.CreateWaterRenderer();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
        int saved = 0;

        void Render(string path, Camera camera, SceneLighting lighting, IEnumerable<ModelInstance> instances, IEnumerable<WaterSurface> surfaces, double time, Action<GraphicsFrame> outside = null)
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                outside?.Invoke(frame);
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
                {
                    models.Begin(pass, camera, lighting);
                    foreach (ModelInstance instance in instances) models.Draw(instance);
                    models.EndOpaque();
                    sky.Draw(pass, camera, lighting);
                }

                water.CaptureScene(frame, hdr);
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, null, null))
                {
                    WaterFrame view = new WaterFrame(camera, lighting, time, models.SunShadowMap);
                    foreach (WaterSurface surface in surfaces) water.Draw(pass, view, surface);
                    models.EndBlended(pass);
                }

                bloom.Apply(frame, hdr.Color);
                toneMapper.Apply(frame, hdr.Color, final.View);
                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            final.SaveAsPng(path);
            saved++;
        }

        SceneLighting Day(Vector3 regionMin, Vector3 regionMax)
        {
            SceneLighting lighting = new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(0.45f, -0.8f, 0.4f)), LightIntensity = 2.6f, EnvironmentIntensity = 0.8f };
            lighting.SunShadows = SunShadowSettings.Covering(regionMin, regionMax);
            return lighting;
        }

        // THE POND - a basin in grassy banks, an island rock, trees and archers on the bank; a wave field over the pond
        // (its shores damp waves, the island reflects them) stirred by three drops.
        static float Basin(float x, float z)
        {
            float r = MathF.Sqrt(((x / 6f) * (x / 6f)) + ((z / 4f) * (z / 4f)));
            return (-0.9f + (1.15f * SmoothStep(0.45f, 1.05f, r))) + (0.05f * MathF.Sin(x * 1.3f) * MathF.Cos(z * 1.7f));
        }

        using Model pondTerrain = Terrain(22f, 160, Basin);
        Vector3 island = new Vector3(1.6f, -0.25f, -0.9f);
        List<ModelInstance> pondScene = new List<ModelInstance>
        {
            pondTerrain.CreateInstance(),
            rock.CreateInstance(Matrix4x4.CreateScale(0.75f, 0.5f, 0.6f) * Matrix4x4.CreateTranslation(island)),
            tree.CreateInstance(Standing(tree, new Vector3(-6.2f, Basin(-6.2f, -3.2f), -3.2f), 3.2f, 0.3f)),
            tree.CreateInstance(Standing(tree, new Vector3(5.8f, Basin(5.8f, -3.8f), -3.8f), 2.8f, 1.2f)),
            tree.CreateInstance(Standing(tree, new Vector3(0.5f, Basin(0.5f, -5.2f), -5.2f), 3.6f, 2f)),
            archer.CreateInstance(Standing(archer, new Vector3(-4.6f, Basin(-4.6f, 2.6f), 2.6f), 1.6f, 2.4f)),
            archer.CreateInstance(Standing(archer, new Vector3(4.4f, Basin(4.4f, 2.4f), 2.4f), 1.6f, -2.2f)),
        };
        SceneLighting pondLight = Day(new Vector3(-11f, -2f, -11f), new Vector3(11f, 5f, 11f));
        Camera pondCamera = new Camera { Position = new Vector3(0f, 5.2f, 9.5f), Target = new Vector3(0f, -0.4f, -0.5f), FieldOfView = 0.9f, FarPlane = 200f };
        WaveFieldOptions pondOptions = new WaveFieldOptions { Columns = 288, Rows = 192, Size = new Vector2(12f, 8f), WaveSpeed = 1.4f, Damping = 0.7f, Label = "pond" };
        using WaveField pondField = context.CreateWaveField(pondOptions);
        WaterSurface pond = new WaterSurface { Size = new Vector2(12f, 8f), Grid = 192, Field = WaterField.Of(pondField) };
        WaveMask shores = WaveMask.FromFunction(288, 192, (u, v) => SmoothStep(-0.18f, 0f, Basin((u - 0.5f) * 12f, (v - 0.5f) * 8f)));
        shores.AddDisc(new Vector2((island.X + 6f) / 12f, (island.Z + 4f) / 8f), 0.04f, 1f);
        pondField.SetMask(shores);

        void Drops(WaveField field)
        {
            field.Drop(new WaveDrop(pond.ToField(new Vector3(-2.2f, 0f, 0.4f)), 0.35f, 0.22f));
            field.Drop(new WaveDrop(pond.ToField(new Vector3(2.4f, 0f, 1.6f)), 0.3f, 0.18f));
            field.Drop(new WaveDrop(pond.ToField(new Vector3(-0.3f, 0f, -1.8f)), 0.25f, 0.15f));
        }

        Drops(pondField);
        double clock = 0;
        void Advance(WaveField field, double until)
        {
            while (clock + (1.0 / 60.0) < until - 1e-9)
            {
                using GraphicsFrame frame = context.BeginFrame();
                field.Update(frame, 1.0 / 60.0);
                frame.Submit();
                clock += 1.0 / 60.0;
            }
        }

        foreach (double at in new[] { 0.5, 1.5, 3.0 })
        {
            Advance(pondField, at);
            double delta = at - clock;
            clock = at;
            Render(Path.Combine(folder, "pond-" + at.ToString("0.0", CultureInfo.InvariantCulture) + "s.png"), pondCamera, pondLight, pondScene, new[] { pond }, at, frame => pondField.Update(frame, delta));
            if (at == 1.5)
            {
                // The same moment with the look of the WebPlatform sample's "Water pond" scene (its control defaults).
                WaterSurface demoLook = new WaterSurface
                {
                    Size = pond.Size,
                    Grid = pond.Grid,
                    Field = new WaterField(pondField.Surface, pondField.Size) { HeightScale = 2f },
                    Detail = new WaterDetail { Strength = 0.045f, Wavelength = 2.19f, Speed = 0.4f },
                    Look = new WaterLook { Refraction = 0.95f, Reflectivity = 2.5f, Roughness = 0.24f, SunGlint = 0.35f, Sheen = new WaterSheen { Strength = 0.4f, Scale = 0.125f, HeightGain = 7.5f } },
                };
                Render(Path.Combine(folder, "pond-1.5s-sample-scene-look.png"), pondCamera, pondLight, pondScene, new[] { demoLook }, at);
            }
        }

        // The pond as a frame sequence: fresh drops, then 24 frames at 1/24 s.
        using (GraphicsFrame frame = context.BeginFrame())
        {
            pondField.Reset(frame);
            frame.Submit();
        }

        Drops(pondField);
        clock = 0;
        for (int index = 0; index < 24; index++)
        {
            double at = (index + 1) / 24.0;
            Render(Path.Combine(frames, "pond-" + index.ToString("00", CultureInfo.InvariantCulture) + ".png"), pondCamera, pondLight, pondScene, new[] { pond }, at, frame => pondField.Update(frame, 1.0 / 24.0));
        }

        // RAIN on the pond.
        using (GraphicsFrame frame = context.BeginFrame())
        {
            pondField.Reset(frame);
            frame.Submit();
        }

        pondField.SetRain(new WaveRain { Rate = 10f, Seed = 7, Radius = (0.08f, 0.14f), Depth = (0.03f, 0.06f) });
        clock = 0;
        Advance(pondField, 3.0);
        Render(Path.Combine(folder, "rain-3.0s.png"), pondCamera, pondLight, pondScene, new[] { pond }, 3.0, frame => pondField.Update(frame, 1.0 / 60.0));
        pondField.SetRain(null);

        // OPEN WATER - a wind sea to the horizon and a buoy that floats on it (HeightAt / NormalAt).
        OpenWaterWaves sea = OpenWaterWaves.FromWind(-1.2f, 9f, 12, 3);
        WaterSurface ocean = new WaterSurface { Size = new Vector2(260f), Grid = 400, OpenWaves = sea };
        Camera seaCamera = new Camera { Position = new Vector3(0f, 3.2f, 14f), Target = new Vector3(0f, 0.4f, -6f), FieldOfView = 0.85f, FarPlane = 600f };
        SceneLighting seaLight = Day(new Vector3(-20f, -6f, -20f), new Vector3(20f, 8f, 20f));
        seaLight.LightDirection = Vector3.Normalize(new Vector3(0.25f, -0.3f, 0.9f));
        List<string> buoyNotes = new List<string>();
        foreach (double at in new[] { 2.0, 4.5 })
        {
            Vector3 place = new Vector3(0.6f, 0f, 2f);
            float height = ocean.HeightAt(place.X, place.Z, at);
            Vector3 normal = ocean.NormalAt(place.X, place.Z, at);
            Vector3 axis = Vector3.Cross(Vector3.UnitY, normal);
            Quaternion tilt = axis.LengthSquared() > 1e-8f ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(normal.Y, -1f, 1f))) : Quaternion.Identity;
            Matrix4x4 floating = Matrix4x4.CreateFromQuaternion(tilt) * Matrix4x4.CreateTranslation(place.X, height, place.Z);
            List<ModelInstance> floats = new List<ModelInstance>
            {
                buoy.CreateInstance(Matrix4x4.CreateScale(0.45f, 0.35f, 0.45f) * floating),
                pole.CreateInstance(Matrix4x4.CreateScale(0.05f, 0.7f, 0.05f) * Matrix4x4.CreateTranslation(0f, 0.6f, 0f) * floating),
            };
            Render(Path.Combine(folder, "open-water-" + at.ToString("0.0", CultureInfo.InvariantCulture) + "s.png"), seaCamera, seaLight, floats, new[] { ocean }, at);
            buoyNotes.Add("open-water-" + at.ToString("0.0", CultureInfo.InvariantCulture) + "s.png: the buoy at (0.6, 2) rides at height " + height.ToString("0.000", CultureInfo.InvariantCulture) + ", tilted to the normal (" + normal.X.ToString("0.000", CultureInfo.InvariantCulture) + ", " + normal.Y.ToString("0.000", CultureInfo.InvariantCulture) + ", " + normal.Z.ToString("0.000", CultureInfo.InvariantCulture) + ").");
        }

        // SHAPED SURFACES - an elliptical pool and an outline-shaped pool over a sunken tiled floor.
        using Model tiles = Checker(18f, 18);
        using WaterMask ellipse = context.CreateWaterMask(WaterCoverage.Ellipse(160, 128, 3f));
        Vector2[] outline = { new Vector2(0.08f, 0.1f), new Vector2(0.62f, 0.06f), new Vector2(0.92f, 0.38f), new Vector2(0.7f, 0.55f), new Vector2(0.9f, 0.9f), new Vector2(0.3f, 0.94f), new Vector2(0.12f, 0.6f) };
        using WaterMask polygon = context.CreateWaterMask(WaterCoverage.Polygon(160, 160, outline, 3f));
        WaterSurface oval = new WaterSurface { Center = new Vector3(-3.4f, 0f, 0f), Size = new Vector2(6f, 4.8f), Grid = 96, Mask = ellipse, OpenWaves = new OpenWaterWaves(new[] { new GerstnerWave { Wavelength = 1.6f, Amplitude = 0.02f, Direction = 0.6f } }) };
        WaterSurface pond2 = new WaterSurface { Center = new Vector3(3.4f, 0f, 0f), Size = new Vector2(5.2f, 5.2f), Grid = 96, Mask = polygon, OpenWaves = oval.OpenWaves };
        Camera poolCamera = new Camera { Position = new Vector3(0f, 7.5f, 7.5f), Target = new Vector3(0f, -0.5f, 0f), FieldOfView = 0.8f };
        SceneLighting poolLight = Day(new Vector3(-9f, -2f, -9f), new Vector3(9f, 3f, 9f));
        List<ModelInstance> poolScene = new List<ModelInstance>
        {
            tiles.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(0f, -0.7f, 0f)),
            archer.CreateInstance(Standing(archer, new Vector3(0f, -0.7f, -1.5f), 1.6f, 0.2f)),
        };
        Render(Path.Combine(folder, "masked-ellipse-and-outline.png"), poolCamera, poolLight, poolScene, new WaterSurface[] { oval, pond2 }, 1.0);

        // FLOWING WATER - a river channel, its flow carrying the ripples and the caustic net along +x.
        static float Channel(float x, float z) => -0.75f + (1.05f * SmoothStep(1.1f, 2.6f, MathF.Abs(z + (0.4f * MathF.Sin(x * 0.35f))))) + (0.04f * MathF.Sin(x * 2.1f) * MathF.Cos(z * 3.3f));
        using Model riverTerrain = Terrain(40f, 240, Channel);
        WaterSurface river = new WaterSurface { Size = new Vector2(40f, 6f), Grid = 160, Flow = new Vector2(1.4f, 0f), Detail = new WaterDetail { Strength = 0.09f, Wavelength = 0.6f, Speed = 0.3f } };
        Camera riverCamera = new Camera { Position = new Vector3(-5f, 3.4f, 6.5f), Target = new Vector3(1f, -0.4f, 0f), FieldOfView = 0.9f, FarPlane = 200f };
        SceneLighting riverLight = Day(new Vector3(-20f, -2f, -12f), new Vector3(20f, 5f, 12f));
        List<ModelInstance> riverScene = new List<ModelInstance>
        {
            riverTerrain.CreateInstance(),
            tree.CreateInstance(Standing(tree, new Vector3(2f, Channel(2f, -3.6f), -3.6f), 3f, 0.7f)),
            archer.CreateInstance(Standing(archer, new Vector3(5.5f, Channel(5.5f, 3.4f), 3.4f), 1.6f, 2.8f)),
        };
        foreach (double at in new[] { 0.0, 1.0 })
        {
            Render(Path.Combine(folder, "flowing-" + at.ToString("0.0", CultureInfo.InvariantCulture) + "s.png"), riverCamera, riverLight, riverScene, new[] { river }, at);
        }

        //Act and Assert
        saved.Should().Be(3 + 1 + 24 + 1 + 2 + 1 + 2);
        File.WriteAllText(
            Path.Combine(folder, "README.txt"),
            "pond-*.png: a wave field (288 x 192, Reflect edge, shores and the island from a WaveMask) stirred by three drops at 0 s (radius 0.25-0.35, depth 0.15-0.22); frames at 0.5, 1.5 and 3.0 s." + Environment.NewLine
            + "pond-1.5s-sample-scene-look.png: the 1.5 s moment with the look of the WebPlatform sample's Water pond scene (refraction 0.95, reflectivity 2.5, roughness 0.24, sun glint 0.35, sheen 0.4, the field's height scale 2, its swell as the detail ripples)." + Environment.NewLine
            + "pond-frames/pond-00..23.png: the same drops again, 24 frames 1/24 s apart (the first second)." + Environment.NewLine
            + "rain-3.0s.png: the pond after 3 s of rain (10 drops a second, radius 0.08-0.14, depth 0.03-0.06, seed 7)." + Environment.NewLine
            + "open-water-*.png: OpenWaterWaves.FromWind(-1.2, 9 m/s, 12 waves, seed 3) on a 260 x 260 surface, the sun ahead; the buoy is placed by HeightAt and tilted by NormalAt." + Environment.NewLine
            + string.Join(Environment.NewLine, buoyNotes) + Environment.NewLine
            + "masked-ellipse-and-outline.png: two surfaces over a sunken tiled floor, shaped by WaterCoverage.Ellipse and WaterCoverage.Polygon (feather 3 cells)." + Environment.NewLine
            + "flowing-*.png: a river with Flow (1.4, 0) at 0 s and 1 s - the ripples and the caustic net move downstream." + Environment.NewLine
            + "Every scene: HDR, 4 samples, the sun's shadow, the default sky, bloom, Khronos PBR Neutral; the water's look is WaterLook's defaults." + Environment.NewLine);
    }
}
