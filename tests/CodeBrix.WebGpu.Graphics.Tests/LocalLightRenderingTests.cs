using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Point lights and spotlights in the model renderer on the GPU: a point light brightens a surface near it and nothing
/// beyond its range, a spotlight lights inside its cone only, more than sixteen lights keep the important ones, unlit
/// parts and the other renderers ignore them, and a lighting without local lights draws exactly as before - at one and
/// four samples.
/// </summary>
public class LocalLightRenderingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public LocalLightRenderingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    /// <summary>No key light, black hemispheric ambient: only local lights light anything.</summary>
    private static SceneLighting Dark() => new SceneLighting { Ambient = AmbientLighting.Hemisphere, LightIntensity = 0f, AmbientColor = Color4.Black };

    /// <summary>Orthographic, 4 units high, from z = 20 towards the origin: x = -2..2 maps onto pixels 0..64.</summary>
    private static Camera Front => ModelPbrTests.Front(4, Vector3.Zero);

    private static int Pixel(float world) => (int)((world + 2f) / 4f * Size);

    /// <summary>A white matte wall (4 x 4 quad at z = 0 facing the camera), lit or unlit.</summary>
    private Model Wall(bool unlit = false)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "wall", Vector4.One, 0f, 1f);
        if (unlit)
        {
            Gltf.Toolkit.WithUnlit(material);
            Gltf.Toolkit.WithChannelColor(material, "BaseColor", new Vector4(0.2f, 0.2f, 0.2f, 1f));
        }

        TestGltf.AddMesh(root, "wall", material, TestGltf.Quad(4f));
        return TestGltf.Load(gpu.Context, root, "wall");
    }

    private byte[] Render(ModelRenderer renderer, SceneLighting lighting, int samples, params ModelInstance[] instances)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA8UnormSrgb);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, Front, lighting);
                foreach (ModelInstance instance in instances) renderer.Draw(instance);
                renderer.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    private static double Luma(byte[] pixels, float worldX, float worldY) => TestPixels.Luma(pixels, Size, Pixel(worldX), Size - 1 - Pixel(worldY));

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void a_point_light_brightens_the_surface_near_it_and_nothing_beyond_its_range(int samples)
    {
        //Arrange - a red point light half a metre in front of the wall's left side, reaching 1.5 m
        gpu.RequireDevice();
        using Model wall = Wall();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance instance = wall.CreateInstance();
        SceneLighting lighting = Dark();
        lighting.LocalLights.Add(new PointLight(new Vector3(-1f, 0f, 0.5f), new Color4(1f, 0.2f, 0.1f), 0.15f, 1.5f));

        //Act
        byte[] dark = Render(renderer, Dark(), samples, instance);
        byte[] lit = Render(renderer, lighting, samples, instance);

        //Assert - bright (red) under the light, fading with distance, black where the light's range ends
        Luma(dark, -1f, 0f).Should().Be(0);
        (byte R, byte G, byte B, byte A) under = TestPixels.At(lit, Size, Pixel(-1f), Size / 2);
        under.R.Should().BeGreaterThan((byte)150);
        under.R.Should().BeGreaterThan(under.G);
        Luma(lit, -1f, 0f).Should().BeGreaterThan(Luma(lit, -0.4f, 0f));
        Luma(lit, -0.4f, 0f).Should().BeGreaterThan(0);
        TestPixels.At(lit, Size, Pixel(1f), Size / 2).Should().Be(((byte)0, (byte)0, (byte)0, (byte)255), "beyond the range nothing is lit");
        renderer.LastLocalLightCount.Should().Be(1);
        renderer.FrameStats.LocalLights.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void a_spotlight_lights_inside_its_cone_only(int samples)
    {
        //Arrange - 2 m in front of the wall's centre, pointing at it: full within 0.2 rad, nothing beyond 0.3 rad (0.62 m on the wall)
        gpu.RequireDevice();
        using Model wall = Wall();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance instance = wall.CreateInstance();
        SceneLighting lighting = Dark();
        lighting.LocalLights.Add(new SpotLight(new Vector3(0f, 0f, 2f), new Vector3(0f, 0f, -1f), Color4.White, 2f, 10f, 0.2f, 0.3f));

        //Act
        byte[] lit = Render(renderer, lighting, samples, instance);

        //Assert
        Luma(lit, 0f, 0f).Should().BeGreaterThan(100);
        Luma(lit, 0.3f, 0f).Should().BeGreaterThan(100, "inside the inner cone (0.15 rad)");
        Luma(lit, 1f, 0f).Should().Be(0, "outside the outer cone (0.46 rad)");
        Luma(lit, 0f, -1.2f).Should().Be(0);
    }

    [Fact]
    public void more_than_sixteen_lights_keep_the_most_important_ones()
    {
        //Arrange - sixteen bright lights behind the wall (they light nothing the camera sees) and one dim light in front of its right side
        gpu.RequireDevice();
        using Model wall = Wall();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance instance = wall.CreateInstance();
        SceneLighting lighting = Dark();
        for (int index = 0; index < 16; index++) lighting.LocalLights.Add(new PointLight(new Vector3(-1.5f + (index * 0.2f), 0f, -0.5f), Color4.White, 100f, 3f));
        lighting.LocalLights.Add(new PointLight(new Vector3(1f, 0f, 0.5f), Color4.White, 0.1f, 2f));

        //Act
        byte[] seventeen = Render(renderer, lighting, 1, instance);
        int chosen = renderer.LastLocalLightCount;
        lighting.LocalLights.RemoveAt(0);
        byte[] sixteen = Render(renderer, lighting, 1, instance);

        //Assert - with seventeen the dim one is the least important and skipped; with sixteen it shades
        chosen.Should().Be(SceneLighting.MaxLocalLights);
        Luma(seventeen, 1f, 0f).Should().Be(0);
        Luma(sixteen, 1f, 0f).Should().BeGreaterThan(50);
        renderer.LastLocalLightCount.Should().Be(16);
    }

    [Fact]
    public void a_lighting_without_local_lights_draws_byte_identically_with_the_plain_shader_variants()
    {
        //Arrange - the archer under the default sky and key light
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using ModelRenderer renderer = context.CreateModelRenderer();
        ModelInstance instance = archer.CreateInstance(Matrix4x4.CreateTranslation(-archer.BoundsCenter));
        Camera camera = new Camera { Position = new Vector3(0, 0, 3), Target = Vector3.Zero };
        SceneLighting plain = new SceneLighting();
        SceneLighting outOfView = new SceneLighting();
        outOfView.LocalLights.Add(new PointLight(new Vector3(0, 0, 500), Color4.White, 50f, 5f));
        SceneLighting switchedOff = new SceneLighting();
        switchedOff.LocalLights.Add(new PointLight(Vector3.Zero, Color4.White, 0f, 5f));
        byte[] Draw(SceneLighting lighting) => ModelPbrTests.Render(context, renderer, camera, lighting, Size, TextureFormat.RGBA8UnormSrgb, Color4.Black, instance);

        //Act
        byte[] reference = Draw(plain);
        int pipelines = renderer.Path.PipelineCount;
        byte[] withOutOfView = Draw(outOfView);
        int outOfViewCount = renderer.LastLocalLightCount;
        byte[] withSwitchedOff = Draw(switchedOff);

        //Assert - no light chosen: the variants without the loop, the same bytes, no new pipeline
        withOutOfView.Should().Equal(reference);
        withSwitchedOff.Should().Equal(reference);
        outOfViewCount.Should().Be(0);
        renderer.LastLocalLightCount.Should().Be(0);
        renderer.Path.PipelineCount.Should().Be(pipelines);
    }

    [Fact]
    public void unlit_parts_the_mesh_renderer_and_the_skybox_ignore_local_lights()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model unlitWall = Wall(unlit: true);
        using ModelRenderer models = context.CreateModelRenderer();
        using MeshRenderer meshes = context.CreateMeshRenderer();
        using Mesh cube = context.CreateMesh(MeshShapes.Cube(1.5f));
        LitMaterial material = meshes.CreateMaterial(Color4.White);
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        SceneLighting plain = new SceneLighting();
        SceneLighting lit = new SceneLighting();
        lit.LocalLights.Add(new PointLight(new Vector3(0, 0, 1), new Color4(1f, 0f, 0f), 20f, 10f));
        Camera camera = new Camera { Position = new Vector3(2, 2, 4), Target = Vector3.Zero };
        byte[] Draw(SceneLighting lighting)
        {
            using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
                {
                    meshes.Begin(pass, camera, lighting);
                    meshes.Draw(cube, material, Matrix4x4.CreateTranslation(0, 0, 1));
                    meshes.End();
                    models.Begin(pass, camera, lighting);
                    models.Draw(unlitWall.CreateInstance());
                    models.End();
                    sky.Draw(pass, camera, lighting);
                }

                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            return target.ReadRgba();
        }

        //Act
        byte[] without = Draw(plain);
        byte[] with = Draw(lit);

        //Assert - the light was chosen, and changed nothing these draw
        models.LastLocalLightCount.Should().Be(1);
        with.Should().Equal(without);
    }

    [Fact]
    public void FrameStats_keep_the_most_local_lights_any_pair_of_the_frame_chose()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model wall = Wall();
        using ModelRenderer renderer = context.CreateModelRenderer();
        ModelInstance instance = wall.CreateInstance();
        SceneLighting three = Dark();
        for (int index = 0; index < 3; index++) three.LocalLights.Add(new PointLight(new Vector3(index - 1f, 0f, 0.5f), Color4.White, 0.1f, 2f));
        SceneLighting one = Dark();
        one.LocalLights.Add(new PointLight(new Vector3(0f, 0f, 0.5f), Color4.White, 0.1f, 2f));
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                foreach (SceneLighting lighting in new[] { three, one })
                {
                    renderer.Begin(pass, Front, lighting);
                    renderer.Draw(instance);
                    renderer.End();
                }
            }

            frame.Submit();
        }

        //Assert - a later pair with fewer does not lower the frame's figure
        renderer.LastLocalLightCount.Should().Be(1);
        renderer.FrameStats.LocalLights.Should().Be(3);
        context.TakeErrors().Should().BeEmpty();
    }
}
