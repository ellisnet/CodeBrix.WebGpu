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
/// The model renderer's per-instance look (tint, alpha, emissive strength), node visibility, the two finishing halves
/// with a skybox between them, the two WebPlatform-matching options (two-pass double-sided blending, current-pose
/// sort), texture transforms and overrides, frame statistics, and all of it at four samples.
/// </summary>
public class ModelRendererTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 96;
    private readonly GraphicsGpuFixture gpu;

    public ModelRendererTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private static SceneLighting Dark => new SceneLighting { Ambient = AmbientLighting.Hemisphere, LightIntensity = 0f, AmbientColor = Color4.Black };

    private byte[] Render(ModelRenderer renderer, params ModelInstance[] instances) =>
        ModelPbrTests.Render(gpu.Context, renderer, ModelPbrTests.Front(4, Vector3.Zero), Dark, Size, TextureFormat.RGBA8UnormSrgb, Color4.Black, instances);

    private (byte R, byte G, byte B, byte A) Center(byte[] pixels) => TestPixels.At(pixels, Size, Size / 2, Size / 2);

    private Model UnlitQuad(Vector4 color, Action<Gltf.ModelRoot, Gltf.Material> configure = null, TestGltf.Geometry geometry = null)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "quad", color, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        configure?.Invoke(root, material);
        TestGltf.AddMesh(root, "quad", material, geometry ?? TestGltf.Quad());
        return TestGltf.Load(gpu.Context, root, "quad");
    }

    private Model BlendedQuad(Vector4 color) => UnlitQuad(color, (_, material) => material.Alpha = Gltf.AlphaMode.BLEND);

    /// <summary>
    /// A blended, double-sided, unlit "box" of two parallel quads in ONE primitive, like the near and far sides of a
    /// closed shape: the near side (z = +0.5, red, facing the camera) comes first in triangle order, the far side
    /// (z = -0.5, blue, facing away) second. Alpha 0.5.
    /// </summary>
    private Model GlassBox()
    {
        Vector4 red = new Vector4(1, 0, 0, 1);
        Vector4 blue = new Vector4(0, 0, 1, 1);
        TestGltf.Geometry geometry = new TestGltf.Geometry
        {
            Positions = new[] { new Vector3(-1, -1, 0.5f), new Vector3(1, -1, 0.5f), new Vector3(1, 1, 0.5f), new Vector3(-1, 1, 0.5f), new Vector3(-1, -1, -0.5f), new Vector3(1, -1, -0.5f), new Vector3(1, 1, -0.5f), new Vector3(-1, 1, -0.5f) },
            Normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ },
            TexCoords = new Vector2[8],
            Colors = new[] { red, red, red, red, blue, blue, blue, blue },
            Indices = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 },
        };
        return UnlitQuad(new Vector4(1, 1, 1, 0.5f), (_, material) =>
        {
            material.Alpha = Gltf.AlphaMode.BLEND;
            material.DoubleSided = true;
        }, geometry);
    }

    [Fact]
    public void Tint_and_Alpha_change_the_picture_and_the_defaults_change_nothing()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance plain = quad.CreateInstance();
        ModelInstance tinted = quad.CreateInstance();
        tinted.Tint = new Vector3(1f, 0.5f, 0f);
        ModelInstance faded = quad.CreateInstance();
        faded.Alpha = 0.5f;
        ModelInstance gone = quad.CreateInstance();
        gone.Alpha = 0f;

        //Act
        byte[] plainPixels = Render(renderer, plain);
        byte[] tintedPixels = Render(renderer, tinted);
        byte[] fadedPixels = Render(renderer, faded);
        ModelRenderStats fadedStats = renderer.FrameStats;
        byte[] gonePixels = Render(renderer, gone);

        //Assert - an opaque model fading below 1 is drawn among the blended parts (blending in linear light on the sRGB target)
        Center(plainPixels).Should().Be(((byte)255, (byte)255, (byte)255, (byte)255));
        TestPixels.Near(Center(tintedPixels), 255, ModelPbrTests.Encode(0.5), 0, 1).Should().BeTrue();
        TestPixels.Near(Center(fadedPixels), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.5), 2).Should().BeTrue();
        (fadedStats.OpaqueDrawCalls, fadedStats.BlendedDrawCalls, fadedStats.BlendedInstances).Should().Be((0, 1, 1));
        Center(gonePixels).Should().Be(((byte)0, (byte)0, (byte)0, (byte)255));
        renderer.LastDrawCallCount.Should().Be(0, "alpha 0 skips the instance");
    }

    [Fact]
    public void EmissiveStrength_scales_the_emissive_and_EmissiveVertexColor_multiplies_it_by_the_vertex_colour()
    {
        //Arrange
        gpu.RequireDevice();
        Model Emissive(TestGltf.Geometry geometry)
        {
            Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
            Gltf.Material material = TestGltf.Material(root, "lamp", new Vector4(0, 0, 0, 1), 0f, 1f);
            Gltf.Toolkit.WithChannelColor(material, "Emissive", new Vector4(1f, 0.5f, 0.25f, 1f));
            TestGltf.AddMesh(root, "lamp", material, geometry);
            return TestGltf.Load(gpu.Context, root, "lamp");
        }

        TestGltf.Geometry colored = TestGltf.Quad();
        colored.Colors = new[] { new Vector4(0.5f, 1f, 1f, 1f), new Vector4(0.5f, 1f, 1f, 1f), new Vector4(0.5f, 1f, 1f, 1f), new Vector4(0.5f, 1f, 1f, 1f) };
        using Model lamp = Emissive(TestGltf.Quad());
        using Model coloredLamp = Emissive(colored);
        coloredLamp.Materials[0].EmissiveVertexColor = true;
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance dimmed = lamp.CreateInstance();
        dimmed.EmissiveStrength = 0.5f;

        //Act
        byte[] full = Render(renderer, lamp.CreateInstance());
        byte[] half = Render(renderer, dimmed);
        byte[] byVertex = Render(renderer, coloredLamp.CreateInstance());

        //Assert
        TestPixels.Near(Center(full), ModelPbrTests.Encode(1), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.25), 2).Should().BeTrue();
        TestPixels.Near(Center(half), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.25), ModelPbrTests.Encode(0.125), 2).Should().BeTrue();
        TestPixels.Near(Center(byVertex), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.5), ModelPbrTests.Encode(0.25), 2).Should().BeTrue();
    }

    [Fact]
    public void SetNodeVisible_hides_a_node_and_its_descendants_on_one_instance_only()
    {
        //Arrange - nodes: "left" at x = -2 with a child "top" one unit above it, "right" at x = 2; two instances, one above the other
        gpu.RequireDevice();
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material white = TestGltf.Material(root, "white", Vector4.One, 0f, 1f);
        Gltf.Toolkit.WithUnlit(white);
        TestGltf.AddMesh(root, "left", white, TestGltf.Quad(0.8f), new Vector3(-2, 0, 0));
        TestGltf.AddMesh(root, "top", white, TestGltf.Quad(0.8f), new Vector3(0, 1, 0), root.LogicalNodes[0]);
        TestGltf.AddMesh(root, "right", white, TestGltf.Quad(0.8f), new Vector3(2, 0, 0));
        using Model model = TestGltf.Load(gpu.Context, root, "nodes");
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        Camera camera = ModelPbrTests.Front(8, Vector3.Zero);
        ModelInstance upper = model.CreateInstance(Matrix4x4.CreateTranslation(0, 1.5f, 0));
        ModelInstance lower = model.CreateInstance(Matrix4x4.CreateTranslation(0, -2.5f, 0));
        bool Lit(byte[] pixels, float x, float y)
        {
            Vector3 screen = camera.WorldToScreen(new Vector3(x, y, 0), Size, Size);
            return TestPixels.Luma(pixels, Size, (int)screen.X, (int)screen.Y) > 200;
        }

        byte[] Draw() => ModelPbrTests.Render(gpu.Context, renderer, camera, Dark, Size, TextureFormat.RGBA8UnormSrgb, Color4.Black, upper, lower);

        //Act
        upper.SetNodeVisible(model.FindNode("top"), false);
        byte[] childHidden = Draw();
        bool found = upper.SetNodeVisibleNamed("left", false);
        upper.SetNodeVisible(model.FindNode("top"), true);
        byte[] parentHidden = Draw();
        int instances = renderer.LastInstanceCount;
        upper.ShowAllNodes();
        byte[] allShown = Draw();

        //Assert
        found.Should().BeTrue();
        upper.SetNodeVisibleNamed("no such node", false).Should().BeFalse();
        (Lit(childHidden, -2, 1.5f), Lit(childHidden, -2, 2.5f), Lit(childHidden, 2, 1.5f)).Should().Be((true, false, true));
        (Lit(parentHidden, -2, 1.5f), Lit(parentHidden, -2, 2.5f), Lit(parentHidden, 2, 1.5f)).Should().Be((false, false, true), "a shown node under a hidden one is not drawn");
        (Lit(parentHidden, -2, -2.5f), Lit(parentHidden, -2, -1.5f), Lit(parentHidden, 2, -2.5f)).Should().Be((true, true, true), "the other instance is not affected");
        instances.Should().Be(1 + 3);
        (Lit(allShown, -2, 1.5f), Lit(allShown, -2, 2.5f)).Should().Be((true, true));
        upper.HasHiddenNodes.Should().BeFalse();
    }

    [Fact]
    public void EndOpaque_skybox_EndBlended_shows_a_blended_part_against_the_sky_where_End_lets_the_sky_cover_it()
    {
        //Arrange - a blended red pane at the origin, an opaque green quad beside it, the default sky behind both
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model pane = BlendedQuad(new Vector4(1, 0, 0, 0.5f));
        using Model block = UnlitQuad(new Vector4(0, 1, 0, 1));
        using ModelRenderer renderer = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
        Camera camera = new Camera { Position = new Vector3(0, 0, 5), Target = Vector3.Zero };
        SceneLighting lighting = new SceneLighting();
        ModelInstance glass = pane.CreateInstance(Matrix4x4.CreateScale(0.6f));
        ModelInstance green = block.CreateInstance(Matrix4x4.CreateScale(0.3f) * Matrix4x4.CreateTranslation(1.2f, 0, 0));
        Vector3 blockScreen = camera.WorldToScreen(new Vector3(1.2f, 0, 0), Size, Size);
        byte[] Draw(int mode)
        {
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
                {
                    if (mode == 0)
                    {
                        sky.Draw(pass, camera, lighting);
                    }
                    else
                    {
                        renderer.Begin(pass, camera, lighting);
                        renderer.Draw(glass);
                        renderer.Draw(green);
                        if (mode == 1)
                        {
                            renderer.End();
                            sky.Draw(pass, camera, lighting);
                        }
                        else
                        {
                            renderer.EndOpaque();
                            sky.Draw(pass, camera, lighting);
                            renderer.EndBlended();
                        }
                    }
                }

                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            return target.ReadRgba();
        }

        //Act
        byte[] skyOnly = Draw(0);
        byte[] endThenSky = Draw(1);
        ModelRenderStats endStats = renderer.FrameStats;
        byte[] split = Draw(2);
        ModelRenderStats splitStats = renderer.FrameStats;

        //Assert - End() then the sky: the sky covers the pane (it wrote no depth); EndOpaque / sky / EndBlended: red over the sky
        Center(endThenSky).Should().Be(Center(skyOnly));
        (byte R, byte G, byte B, byte A) skyPixel = Center(skyOnly);
        (byte R, byte G, byte B, byte A) splitPixel = Center(split);
        ModelPbrTests.Decode(splitPixel.R).Should().BeApproximately(0.5 + (0.5 * ModelPbrTests.Decode(skyPixel.R)), 0.02);
        ModelPbrTests.Decode(splitPixel.G).Should().BeApproximately(0.5 * ModelPbrTests.Decode(skyPixel.G), 0.02);
        ModelPbrTests.Decode(splitPixel.B).Should().BeApproximately(0.5 * ModelPbrTests.Decode(skyPixel.B), 0.02);
        TestPixels.At(split, Size, (int)blockScreen.X, (int)blockScreen.Y).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255), "the opaque part is drawn by EndOpaque");
        TestPixels.At(endThenSky, Size, (int)blockScreen.X, (int)blockScreen.Y).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        (endStats.OpaqueDrawCalls, endStats.BlendedDrawCalls).Should().Be((1, 1));
        (splitStats.OpaqueDrawCalls, splitStats.BlendedDrawCalls, splitStats.DrawCalls, splitStats.Instances).Should().Be((1, 1, 2, 2));
        renderer.IsDrawing.Should().BeFalse();
    }

    [Fact]
    public void the_finishing_halves_refuse_the_wrong_order()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        using HeadlessRenderTarget target = gpu.Context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
        Action drawAfterOpaque = null;
        Action opaqueTwice = null;

        //Act
        using (GraphicsFrame frame = gpu.Context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, ModelPbrTests.Front(4, Vector3.Zero), Dark);
                renderer.Draw(quad.CreateInstance());
                renderer.EndOpaque();
                drawAfterOpaque = () => renderer.Draw(quad.CreateInstance());
                opaqueTwice = () => renderer.EndOpaque();
                drawAfterOpaque.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("after EndOpaque");
                opaqueTwice.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("twice");
                renderer.IsDrawing.Should().BeTrue();
                renderer.EndBlended();
            }

            frame.Submit();
        }

        //Assert
        Action blendedWithoutBegin = () => renderer.EndBlended();
        blendedWithoutBegin.Should().Throw<InvalidOperationException>();
        TestPixels.Luma(target.ReadRgba(), Size, Size / 2, Size / 2).Should().BeGreaterThan(250);
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void TwoPassDoubleSided_draws_the_far_side_of_a_blended_double_sided_part_first()
    {
        //Arrange
        gpu.RequireDevice();
        using Model box = GlassBox();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();

        //Act
        byte[] onePass = Render(renderer, box.CreateInstance());
        (int Calls, int Instances, int Pipelines) one = (renderer.LastDrawCallCount, renderer.LastInstanceCount, renderer.Path.PipelineCount);
        renderer.TwoPassDoubleSided = true;
        byte[] twoPass = Render(renderer, box.CreateInstance());
        (int Calls, int Instances, int Pipelines) two = (renderer.LastDrawCallCount, renderer.LastInstanceCount, renderer.Path.PipelineCount);

        //Assert - one pass: triangle order (near red, then far blue on top); two passes: far blue, then near red on top
        TestPixels.Near(Center(onePass), ModelPbrTests.Encode(0.25), 0, ModelPbrTests.Encode(0.5), 2).Should().BeTrue();
        TestPixels.Near(Center(twoPass), ModelPbrTests.Encode(0.5), 0, ModelPbrTests.Encode(0.25), 2).Should().BeTrue();
        one.Should().Be((1, 1, one.Pipelines));
        (two.Calls, two.Instances).Should().Be((2, 1), "a two-pass part's instances count once");
        two.Pipelines.Should().Be(one.Pipelines + 2, "back-face and front-face pipelines");
        renderer.FrameStats.BlendedDrawCalls.Should().Be(2);
    }

    [Fact]
    public void SortBlendedByCurrentPose_follows_a_morph_that_moves_a_blended_part()
    {
        //Arrange - one model: a red pane at z = -1 whose morph target moves it to z = +1, a blue pane at z = 0; weight 1
        gpu.RequireDevice();
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material Pane(string name, Vector4 color)
        {
            Gltf.Material material = TestGltf.Material(root, name, color, 0f, 1f);
            Gltf.Toolkit.WithUnlit(material);
            Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
            material.Alpha = Gltf.AlphaMode.BLEND;
            return material;
        }

        Gltf.MeshPrimitive moving = TestGltf.AddMesh(root, "red", Pane("red", new Vector4(1, 0, 0, 0.5f)), TestGltf.Quad(), new Vector3(0, 0, -1));
        TestGltf.AddMesh(root, "blue", Pane("blue", new Vector4(0, 0, 1, 0.5f)), TestGltf.Quad());
        Gltf.Accessor forward = root.CreateAccessor("forward");
        forward.SetZeros(4, CodeBrix.Graphics3D.Gltf2.Memory.AttributeFormat.Float3);
        Vector3 delta = new Vector3(0, 0, 2);
        forward.CreateSparseData(new Dictionary<int, Vector3> { [0] = delta, [1] = delta, [2] = delta, [3] = delta });
        moving.SetMorphTargetAccessors(0, new Dictionary<string, Gltf.Accessor> { ["POSITION"] = forward });
        moving.LogicalParent.SetMorphWeights(new[] { 0f });
        using Model model = TestGltf.Load(gpu.Context, root, "moving panes");
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance instance = model.CreateInstance();
        instance.SetMorphWeight(model.FindNode("red"), 0, 1f);

        //Act
        byte[] restPose = Render(renderer, instance);
        renderer.SortBlendedByCurrentPose = true;
        byte[] currentPose = Render(renderer, instance);

        //Assert - rest pose (default): red sorted as the farther, drawn first, blue on top; current pose: red, now nearer, on top
        model.Meshes[0].Primitives[0].MorphCenterShifts[0].Should().Be(delta);
        TestPixels.Near(Center(restPose), ModelPbrTests.Encode(0.25), 0, ModelPbrTests.Encode(0.5), 2).Should().BeTrue();
        TestPixels.Near(Center(currentPose), ModelPbrTests.Encode(0.5), 0, ModelPbrTests.Encode(0.25), 2).Should().BeTrue();
    }

    /// <summary>An unlit quad textured with a 2 x 1 texture: red on the left half, green on the right (nearest, clamp).</summary>
    private Model TexturedQuad() => UnlitQuad(Vector4.One, (root, material) =>
        material.FindChannel("BaseColor").Value.SetTexture(0, TestGltf.Texture(root, 2, 1, new CodeBrix.Imaging.PixelFormats.Rgba32(255, 0, 0, 255), new CodeBrix.Imaging.PixelFormats.Rgba32(0, 255, 0, 255))));

    [Fact]
    public void SetMaterialTextureTransform_scrolls_a_texture_and_restores_it()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = TexturedQuad();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance instance = quad.CreateInstance();
        int x = Size / 2 - 12;

        //Act
        byte[] before = Render(renderer, instance);
        renderer.SetMaterialTextureTransform(quad, 0, ModelTextureKind.BaseColor, quad.Materials[0].BaseColorTexture.Transform * Matrix3x2.CreateTranslation(0.5f, 0f));
        byte[] scrolled = Render(renderer, instance);
        renderer.SetMaterialTextureTransform(quad, 0, ModelTextureKind.BaseColor, quad.Materials[0].BaseColorTexture.Transform);
        byte[] restored = Render(renderer, instance);

        //Assert
        TestPixels.At(before, Size, x, Size / 2).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        TestPixels.At(scrolled, Size, x, Size / 2).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        TestPixels.At(restored, Size, x, Size / 2).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
    }

    [Fact]
    public void SetMaterialTextureOverride_swaps_a_slot_for_a_texture_or_a_layer_view_and_back()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model quad = TexturedQuad();
        using ModelRenderer renderer = context.CreateModelRenderer();
        using GpuTexture blue = context.CreateTextureFromRgba(1, 1, new byte[] { 0, 0, 255, 255 }, srgb: true);
        using GpuTexture frames = context.CreateTextureArray(1, 1, 2, TextureFormat.RGBA8UnormSrgb, TextureUsage.TextureBinding | TextureUsage.CopyDst, 1, "flipbook");
        using GpuTexture frame0 = frames.CreateLayerView(0);
        using GpuTexture frame1 = frames.CreateLayerView(1);
        frame0.Write(new byte[] { 255, 255, 0, 255 });
        frame1.Write(new byte[] { 255, 0, 255, 255 });
        ModelInstance instance = quad.CreateInstance();
        (byte R, byte G, byte B, byte A) Shown(GpuTexture texture)
        {
            renderer.SetMaterialTextureOverride(quad, 0, ModelTextureKind.BaseColor, texture);
            return TestPixels.At(Render(renderer, instance), Size, Size / 2 - 12, Size / 2);
        }

        //Act / Assert
        Shown(blue).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        for (int round = 0; round < 2; round++)
        {
            Shown(frame0).Should().Be(((byte)255, (byte)255, (byte)0, (byte)255));
            Shown(frame1).Should().Be(((byte)255, (byte)0, (byte)255, (byte)255));
        }

        Shown(null).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void the_texture_calls_refuse_a_slot_without_texture_a_bad_index_a_bad_transform_and_an_unsamplable_texture()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = TexturedQuad();
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        using GpuTexture multisampled = gpu.Context.CreateMultisampledTexture(4, 4, TextureFormat.RGBA8Unorm);
        using GpuTexture array = gpu.Context.CreateTextureArray(1, 1, 2, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding);
        using GpuTexture depth = gpu.Context.CreateTexture2D(1, 1, TextureFormat.Depth32Float, TextureUsage.TextureBinding);

        //Act
        Action noTexture = () => renderer.SetMaterialTextureTransform(quad, 0, ModelTextureKind.Emissive, Matrix3x2.Identity);
        Action badIndex = () => renderer.SetMaterialTextureOverride(quad, 3, ModelTextureKind.BaseColor, null);
        Action notFinite = () => renderer.SetMaterialTextureTransform(quad, 0, ModelTextureKind.BaseColor, Matrix3x2.CreateTranslation(float.NaN, 0f));
        Action samples = () => renderer.SetMaterialTextureOverride(quad, 0, ModelTextureKind.BaseColor, multisampled);
        Action layers = () => renderer.SetMaterialTextureOverride(quad, 0, ModelTextureKind.BaseColor, array);
        Action depthFormat = () => renderer.SetMaterialTextureOverride(quad, 0, ModelTextureKind.BaseColor, depth);

        //Assert
        noTexture.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("has no texture");
        badIndex.Should().Throw<ArgumentOutOfRangeException>();
        notFinite.Should().Throw<ArgumentException>().Which.Message.Should().Contain("not finite");
        samples.Should().Throw<ArgumentException>().Which.Message.Should().Contain("multisampled");
        layers.Should().Throw<ArgumentException>().Which.Message.Should().Contain("array layers");
        depthFormat.Should().Throw<ArgumentException>().Which.Message.Should().Contain("filtering");
    }

    [Fact]
    public void FrameStats_sum_every_pair_of_a_frame_and_start_again_with_the_next_frame()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using Model quad = UnlitQuad(Vector4.One);
        using Model pane = BlendedQuad(new Vector4(1, 0, 0, 0.5f));
        using ModelRenderer renderer = context.CreateModelRenderer();
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);
        Camera camera = ModelPbrTests.Front(4, Vector3.Zero);
        ModelRenderStats afterFirst = default;

        //Act
        for (int round = 0; round < 2; round++)
        {
            using GraphicsFrame frame = context.BeginFrame();
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, camera, Dark);
                renderer.Draw(quad.CreateInstance());
                renderer.Draw(quad.CreateInstance());
                renderer.Draw(pane.CreateInstance());
                renderer.End();
                renderer.Begin(pass, camera, Dark);
                renderer.Draw(pane.CreateInstance());
                renderer.EndBlended();
            }

            frame.Submit();
            afterFirst = renderer.FrameStats;
        }

        //Assert - per frame: pair 1 = one opaque draw of 2 + one blended; pair 2 = one blended
        (afterFirst.DrawCalls, afterFirst.OpaqueDrawCalls, afterFirst.BlendedDrawCalls).Should().Be((3, 1, 2));
        (afterFirst.Instances, afterFirst.OpaqueInstances, afterFirst.BlendedInstances).Should().Be((4, 2, 2));
        (afterFirst.CulledInstances, afterFirst.ShadowPasses, afterFirst.ShadowDrawCalls, afterFirst.LocalLights).Should().Be((0, 0, 0, 0));
        renderer.LastDrawCallCount.Should().Be(1);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void the_new_looks_options_and_halves_draw_into_a_four_sample_target()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, 4, TextureFormat.RGBA8UnormSrgb);
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using Model box = GlassBox();
        using ModelRenderer renderer = context.CreateModelRenderer();
        renderer.TwoPassDoubleSided = true;
        renderer.SortBlendedByCurrentPose = true;
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        Camera camera = new Camera { Position = new Vector3(0, 0.6f, 4f), Target = new Vector3(0, 0.4f, 0) };
        ModelInstance faded = archer.CreateInstance(Matrix4x4.CreateTranslation(-0.6f, 0, 0));
        faded.Alpha = 0.5f;
        faded.Tint = new Vector3(1f, 0.6f, 0.6f);
        ModelInstance glass = box.CreateInstance(Matrix4x4.CreateScale(0.4f) * Matrix4x4.CreateTranslation(0.6f, 0.4f, 0));

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, camera);
                renderer.Draw(faded);
                renderer.Draw(glass);
                renderer.EndOpaque();
                sky.Draw(pass, camera);
                renderer.EndBlended();
            }

            frame.Submit();
        }

        //Assert
        context.TakeErrors().Should().BeEmpty();
        target.SampleCount.Should().Be(4);
        renderer.FrameStats.BlendedDrawCalls.Should().Be(archer.DrawItems.Length + 2);
        renderer.FrameStats.OpaqueDrawCalls.Should().Be(0);
        byte[] pixels = target.ReadRgba();
        Vector3 glassScreen = camera.WorldToScreen(new Vector3(0.6f, 0.4f, 0.2f), Size, Size);
        ((int)TestPixels.At(pixels, Size, (int)glassScreen.X, (int)glassScreen.Y).R).Should().BeGreaterThan(TestPixels.At(pixels, Size, (int)glassScreen.X, (int)glassScreen.Y).B, "the near red side over the far blue side");
    }

    /// <summary>A placement that stands a model on the ground at <paramref name="at" />, scaled to <paramref name="height" />.</summary>
    private static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 size = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(size.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }

    [Fact]
    public void renders_looks_two_pass_glass_and_the_skybox_order_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of instance looks, two-pass glass and the skybox order.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        const int W = 480;
        const int H = 320;
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "tree.glb"));
        Gltf.ModelRoot glassRoot = Gltf.ModelRoot.CreateModel();
        Gltf.Material glassMaterial = TestGltf.Material(glassRoot, "glass", new Vector4(0.55f, 0.75f, 1f, 0.45f), 0f, 0.08f);
        glassMaterial.Alpha = Gltf.AlphaMode.BLEND;
        glassMaterial.DoubleSided = true;
        TestGltf.AddMesh(glassRoot, "ball", glassMaterial, TestGltf.Sphere(1f, 48, 24));
        using Model ball = TestGltf.Load(context, glassRoot, "glass ball");
        using Model redPane = BlendedQuad(new Vector4(1f, 0.25f, 0.2f, 0.45f));
        using Model bluePane = BlendedQuad(new Vector4(0.2f, 0.45f, 1f, 0.45f));
        using ModelRenderer models = context.CreateModelRenderer();
        using MeshRenderer meshes = context.CreateMeshRenderer();
        using Mesh ground = context.CreateMesh(MeshShapes.Plane(10f, 10f, new Color4(0.3f, 0.32f, 0.34f)));
        LitMaterial groundMaterial = meshes.CreateMaterial(Color4.White);
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
        Camera camera = new Camera { Position = new Vector3(0f, 1.0f, 3.4f), Target = new Vector3(0f, 0.6f, 0f), FieldOfView = 0.75f };
        SceneLighting lighting = new SceneLighting { LightIntensity = 1.4f };

        void Save(string name, Action<RenderPass> scene)
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
                {
                    meshes.Begin(pass, camera, lighting);
                    meshes.Draw(ground, groundMaterial, Matrix4x4.Identity);
                    meshes.End();
                    scene(pass);
                }

                toneMapper.Apply(frame, hdr.Color, final.View);
                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            final.SaveAsPng(Path.Combine(folder, name));
        }

        //Act 1 - three archers: as loaded, tinted red, faded to 40 % (in front of a tree); the ground first in every scene
        ModelInstance normal = archer.CreateInstance(Standing(archer, new Vector3(-1.1f, 0f, 0.3f), 1.1f, 0.3f));
        ModelInstance tinted = archer.CreateInstance(Standing(archer, new Vector3(0f, 0f, 0.3f), 1.1f, 0f));
        tinted.Tint = new Vector3(1f, 0.35f, 0.35f);
        ModelInstance faded = archer.CreateInstance(Standing(archer, new Vector3(1.1f, 0f, 0.3f), 1.1f, -0.3f));
        faded.Alpha = 0.4f;
        ModelInstance backTree = tree.CreateInstance(Standing(tree, new Vector3(1.3f, 0f, -1.2f), 1.8f, 0f));
        Save("looks-normal-tinted-faded.png", pass =>
        {
            models.Begin(pass, camera, lighting);
            models.Draw(normal);
            models.Draw(tinted);
            models.Draw(faded);
            models.Draw(backTree);
            models.EndOpaque();
            sky.Draw(pass, camera, lighting);
            models.EndBlended();
        });

        //Act 2 - a double-sided glass ball in front of an archer, drawn in one pass (default) and in two passes
        ModelInstance behind = archer.CreateInstance(Standing(archer, new Vector3(0f, 0f, -0.9f), 1.3f, 0f));
        ModelInstance glass = ball.CreateInstance(Matrix4x4.CreateScale(0.55f) * Matrix4x4.CreateTranslation(0f, 0.75f, 0.4f));
        foreach (bool twoPass in new[] { false, true })
        {
            models.TwoPassDoubleSided = twoPass;
            Save(twoPass ? "glass-two-pass-on.png" : "glass-two-pass-off.png", pass =>
            {
                models.Begin(pass, camera, lighting);
                models.Draw(behind);
                models.Draw(glass);
                models.EndOpaque();
                    sky.Draw(pass, camera, lighting);
                models.EndBlended();
            });
        }

        models.TwoPassDoubleSided = false;

        //Act 3 - two blended panes with only sky behind their upper halves: End() then the sky, and EndOpaque / sky / EndBlended
        ModelInstance left = redPane.CreateInstance(Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(-0.6f, 0.9f, 0.5f));
        ModelInstance right = bluePane.CreateInstance(Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(0.6f, 0.9f, 0.5f));
        ModelInstance middleTree = tree.CreateInstance(Standing(tree, new Vector3(0f, 0f, -1f), 1.4f, 0f));
        foreach (bool split in new[] { false, true })
        {
            Save(split ? "skybox-endopaque-sky-endblended.png" : "skybox-end-then-sky.png", pass =>
            {
                models.Begin(pass, camera, lighting);
                models.Draw(left);
                models.Draw(right);
                models.Draw(middleTree);
                if (split)
                {
                    models.EndOpaque();
                    sky.Draw(pass, camera, lighting);
                    models.EndBlended();
                }
                else
                {
                    models.End();
                    sky.Draw(pass, camera, lighting);
                }
            });
        }

        //Assert
        File.Exists(Path.Combine(folder, "skybox-endopaque-sky-endblended.png")).Should().BeTrue();
    }
}
