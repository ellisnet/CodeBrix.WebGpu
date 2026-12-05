using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Picking and framing checked against real renders: a ray through a pixel hits the instance drawn at that pixel,
/// WorldToScreenPoint lands on the instance's pixels, and OrbitController.FrameBox brings a whole model into view; plus
/// an opt-in render of local lights, framing and picking for a visual check.
/// </summary>
public class PickingAndFramingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Width = 160;
    private const int Height = 96;
    private readonly GraphicsGpuFixture gpu;

    public PickingAndFramingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private static string Asset(params string[] parts) => Path.Combine(new[] { AppContext.BaseDirectory, "Assets" }.Concat(parts).ToArray());

    private Model UnlitQuad(Vector4 color)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "quad", color, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        TestGltf.AddMesh(root, "quad", material, TestGltf.Quad());
        return TestGltf.Load(gpu.Context, root, "quad");
    }

    private byte[] Render(Camera camera, int samples, params ModelInstance[] instances)
    {
        GraphicsContext context = gpu.Context;
        using ModelRenderer renderer = context.CreateModelRenderer();
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Width, Height, samples, TextureFormat.RGBA8UnormSrgb);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, camera, new SceneLighting());
                foreach (ModelInstance instance in instances) renderer.Draw(instance);
                renderer.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void ScreenToRay_through_a_pixel_hits_the_instance_drawn_at_that_pixel(int samples)
    {
        //Arrange - a red quad on the left near the camera, a blue one on the right further away, seen at an angle
        gpu.RequireDevice();
        using Model red = UnlitQuad(new Vector4(1, 0, 0, 1));
        using Model blue = UnlitQuad(new Vector4(0, 0, 1, 1));
        ModelInstance left = red.CreateInstance(Matrix4x4.CreateRotationY(0.4f) * Matrix4x4.CreateTranslation(-1.4f, 0.2f, 0.5f));
        ModelInstance right = blue.CreateInstance(Matrix4x4.CreateRotationY(-0.3f) * Matrix4x4.CreateTranslation(1.6f, -0.3f, -1.5f));
        Camera camera = new Camera { Position = new Vector3(0.5f, 1f, 6f), Target = new Vector3(0, 0, -0.5f), FieldOfView = 0.9f };
        ModelInstance[] instances = { left, right };
        (Vector3, Vector3, Matrix4x4)[] Boxes() => instances.Select(i => (i.Model.BoundsMin, i.Model.BoundsMax, i.World)).ToArray();

        //Act
        byte[] pixels = Render(camera, samples, instances);
        ScreenPoint onLeft = camera.WorldToScreenPoint(Vector3.Transform(Vector3.Zero, left.World), Width, Height);
        ScreenPoint onRight = camera.WorldToScreenPoint(Vector3.Transform(Vector3.Zero, right.World), Width, Height);
        (int Index, float Distance)? pickLeft = camera.ScreenToRay(onLeft.X, onLeft.Y, Width, Height).NearestBoxHit(Boxes());
        (int Index, float Distance)? pickRight = camera.ScreenToRay(onRight.X, onRight.Y, Width, Height).NearestBoxHit(Boxes());
        (int Index, float Distance)? pickCorner = camera.ScreenToRay(2, 2, Width, Height).NearestBoxHit(Boxes());

        //Assert - the projected centre lands on the instance's own colour, and the ray through it picks that instance
        (onLeft.InView && onRight.InView).Should().BeTrue();
        TestPixels.At(pixels, Width, (int)onLeft.X, (int)onLeft.Y).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        TestPixels.At(pixels, Width, (int)onRight.X, (int)onRight.Y).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        pickLeft.HasValue.Should().BeTrue();
        pickLeft.Value.Index.Should().Be(0);
        pickLeft.Value.Distance.Should().BeApproximately(onLeft.ViewDistance / Vector3.Dot(camera.ScreenToRay(onLeft.X, onLeft.Y, Width, Height).Direction, camera.Forward), 0.01f);
        pickRight.HasValue.Should().BeTrue();
        pickRight.Value.Index.Should().Be(1);
        TestPixels.At(pixels, Width, 2, 2).Should().Be(((byte)0, (byte)0, (byte)0, (byte)255));
        pickCorner.HasValue.Should().BeFalse();
    }

    [Fact]
    public void FrameBox_brings_the_whole_model_into_view_from_every_side()
    {
        //Arrange - the archer far off to one side of a camera looking elsewhere
        gpu.RequireDevice();
        using Model archer = gpu.Context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        Matrix4x4 world = Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(30, 2, -12);
        ModelInstance instance = archer.CreateInstance(world);
        Camera camera = new Camera();
        OrbitController controller = new OrbitController();
        BoundsInWorld(archer, world, out Vector3 min, out Vector3 max);
        int before = CountDrawn(Render(camera, 1, instance));

        //Act and Assert
        controller.FrameBox(min, max, camera, (float)Width / Height).Should().BeTrue();
        foreach (float yaw in new[] { 0f, 1.5f, 3f, 4.5f })
        {
            controller.Orbit.Yaw = yaw;
            controller.Apply(camera);
            byte[] pixels = Render(camera, 1, instance);
            int drawn = CountDrawn(pixels);
            drawn.Should().BeGreaterThan(Width * Height / 50, "yaw " + yaw + ": the model fills a good part of the view");
            TouchesEdge(pixels).Should().BeFalse("yaw " + yaw + ": the whole model is in view");
        }

        before.Should().Be(0, "before framing the model is out of view");
    }

    /// <summary>The world-space box round a model's culling bounds placed by a world matrix.</summary>
    private static void BoundsInWorld(Model model, Matrix4x4 world, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = Vector3.Transform(new Vector3(
                (corner & 1) == 0 ? model.CullingBoundsMin.X : model.CullingBoundsMax.X,
                (corner & 2) == 0 ? model.CullingBoundsMin.Y : model.CullingBoundsMax.Y,
                (corner & 4) == 0 ? model.CullingBoundsMin.Z : model.CullingBoundsMax.Z), world);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
    }

    private static bool IsDrawn(byte[] pixels, int x, int y)
    {
        (byte r, byte g, byte b, _) = TestPixels.At(pixels, Width, x, y);
        return r + g + b > 0;
    }

    private static int CountDrawn(byte[] pixels)
    {
        int count = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++) count += IsDrawn(pixels, x, y) ? 1 : 0;
        }

        return count;
    }

    private static bool TouchesEdge(byte[] pixels)
    {
        for (int x = 0; x < Width; x++)
        {
            if (IsDrawn(pixels, x, 0) || IsDrawn(pixels, x, Height - 1)) return true;
        }

        for (int y = 0; y < Height; y++)
        {
            if (IsDrawn(pixels, 0, y) || IsDrawn(pixels, Width - 1, y)) return true;
        }

        return false;
    }

    [Fact]
    public void renders_local_lights_framing_and_picking_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of local lights, FrameBox and picking.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        const int W = 640;
        const int H = 400;
        using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
        using Model sign = context.LoadModel(Asset("polyhaven-wet-floor-sign", "WetFloorSign_01_2k.gltf"));
        Gltf.ModelRoot floorRoot = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(floorRoot, "floor", TestGltf.Material(floorRoot, "floor", new Vector4(0.55f, 0.55f, 0.58f, 1f), 0f, 0.7f), TestGltf.Quad(12f));
        using Model floor = TestGltf.Load(context, floorRoot, "floor");
        using ModelRenderer models = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        using SpriteBatch batch = context.CreateSpriteBatch();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;

        Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
        {
            Vector3 size = model.BoundsMax - model.BoundsMin;
            float scale = height / MathF.Max(size.Y, 1e-3f);
            Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
            return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
        }

        void Save(string name, Camera camera, SceneLighting lighting, IReadOnlyList<ModelInstance> instances, Action<SpriteBatch> overlay = null)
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
                if (overlay != null)
                {
                    using RenderPass pass = frame.BeginRenderPass(final.View, null, null);
                    batch.Begin(pass);
                    overlay(batch);
                    batch.End();
                }

                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            final.SaveAsPng(Path.Combine(folder, name));
        }

        ModelInstance floorInstance = floor.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f));
        List<ModelInstance> scene = new List<ModelInstance>
        {
            floorInstance,
            archer.CreateInstance(Standing(archer, new Vector3(-1.6f, 0f, 0.2f), 1.1f, 0.5f)),
            archer.CreateInstance(Standing(archer, new Vector3(0f, 0f, -0.4f), 1.1f, 0f)),
            sign.CreateInstance(Standing(sign, new Vector3(1.5f, 0f, 0.4f), 0.9f, -0.6f)),
            tree.CreateInstance(Standing(tree, new Vector3(-0.4f, 0f, -2.4f), 2.2f, 0f)),
            tree.CreateInstance(Standing(tree, new Vector3(2.4f, 0f, -2.0f), 1.8f, 1f)),
        };

        //Act 1 - dusk: a dim key light and sky, then two coloured point lights and a warm spotlight from above
        Camera camera = new Camera { Position = new Vector3(0f, 1.9f, 4.6f), Target = new Vector3(0f, 0.6f, -0.4f), FieldOfView = 0.85f };
        SceneLighting dusk = new SceneLighting { LightIntensity = 0.12f, EnvironmentIntensity = 0.12f };
        Save("lights-off.png", camera, dusk, scene);
        SceneLighting lit = new SceneLighting { LightIntensity = 0.12f, EnvironmentIntensity = 0.12f };
        lit.LocalLights.Add(new PointLight(new Vector3(-1.2f, 0.9f, 0.9f), new Color4(1f, 0.25f, 0.15f), 1.6f, 4f));
        lit.LocalLights.Add(new PointLight(new Vector3(1.0f, 0.7f, 1.2f), new Color4(0.2f, 0.45f, 1f), 1.6f, 4f));
        lit.LocalLights.Add(new SpotLight(new Vector3(0f, 3.2f, 0.4f), new Vector3(0f, -1f, -0.25f), new Color4(1f, 0.85f, 0.6f), 9f, 8f, 0.22f, 0.36f));
        Save("lights-on.png", camera, lit, scene);

        //Act 2 - FrameBox: an archer standing far off to the side, before and after framing its culling bounds
        Matrix4x4 farWorld = Standing(archer, new Vector3(6f, 0f, -5f), 1.2f, -0.8f);
        ModelInstance lone = archer.CreateInstance(farWorld);
        lone.Animation.Play("walk", AnimationLoopMode.Loop, 1f, 0.3f);
        lone.Animation.Evaluate();
        List<ModelInstance> framingScene = new List<ModelInstance> { floor.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(5f, 0f, -4f)), lone };
        SceneLighting daylight = new SceneLighting();
        Camera framed = new Camera { Position = new Vector3(0f, 1.6f, 4f), Target = new Vector3(-1f, 0.8f, 0f), FieldOfView = 0.85f };
        Save("framing-before.png", framed, daylight, framingScene);
        BoundsInWorld(archer, farWorld, out Vector3 boxMin, out Vector3 boxMax);
        OrbitController controller = new OrbitController();
        controller.Orbit.Yaw = 0.5f;
        controller.Orbit.Pitch = 0.25f;
        controller.FrameBox(boxMin, boxMax, framed, (float)W / H);
        controller.Apply(framed);
        Save("framing-after.png", framed, daylight, framingScene);

        //Act 3 - picking: the instance under a pixel (the middle archer's chest) is tinted red, the pixel marked
        Camera pickCamera = new Camera { Position = new Vector3(0f, 1.9f, 4.6f), Target = new Vector3(0f, 0.6f, -0.4f), FieldOfView = 0.85f };
        ModelInstance middle = scene[2];
        ScreenPoint chest = pickCamera.WorldToScreenPoint(Vector3.Transform(new Vector3(archer.BoundsCenter.X, archer.BoundsMin.Y + ((archer.BoundsMax.Y - archer.BoundsMin.Y) * 0.6f), archer.BoundsCenter.Z), middle.World), W, H);
        Ray ray = pickCamera.ScreenToRay(chest.X, chest.Y, W, H);
        List<ModelInstance> pickable = scene.Skip(1).ToList();
        (int Index, float Distance)? hit = ray.NearestBoxHit(pickable.Select(i => (i.Model.BoundsMin, i.Model.BoundsMax, i.World)));
        hit.HasValue.Should().BeTrue();
        pickable[hit.Value.Index].Should().BeSameAs(middle);
        pickable[hit.Value.Index].Tint = new Vector3(1f, 0.3f, 0.3f);
        Save("picking-tinted.png", pickCamera, daylight, scene, sprites =>
        {
            Vector2 at = new Vector2(chest.X, chest.Y);
            sprites.DrawCircle(at, 9f, Color4.Yellow, 2f);
            sprites.DrawLine(at - new Vector2(14, 0), at + new Vector2(14, 0), Color4.Yellow, 2f);
            sprites.DrawLine(at - new Vector2(0, 14), at + new Vector2(0, 14), Color4.Yellow, 2f);
        });
        pickable[hit.Value.Index].Tint = Vector3.One;

        //Assert
        File.Exists(Path.Combine(folder, "picking-tinted.png")).Should().BeTrue();
    }
}
