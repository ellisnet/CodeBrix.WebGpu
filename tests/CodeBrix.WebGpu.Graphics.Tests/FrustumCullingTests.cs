using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The model renderer's frustum culling on the GPU: off by default; on, an instance outside the view is counted culled
/// and the picture is unchanged; an animated model whose clip brings it into view is NOT culled thanks to its grown
/// bounds; NeverCull is respected; all of it at one and four samples.
/// </summary>
public class FrustumCullingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public FrustumCullingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    private static SceneLighting Dark => new SceneLighting { Ambient = AmbientLighting.Hemisphere, LightIntensity = 0f, AmbientColor = Color4.Black };

    /// <summary>Orthographic, 4 units high, from z = 20 towards the origin.</summary>
    private static Camera Front => ModelPbrTests.Front(4, Vector3.Zero);

    private Model UnlitQuad(Vector4 color, Vector3 translation = default, Action<Gltf.ModelRoot> configure = null)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "quad", color, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        TestGltf.AddMesh(root, "quad", material, TestGltf.Quad(), translation);
        configure?.Invoke(root);
        return TestGltf.Load(gpu.Context, root, "quad");
    }

    private byte[] Render(ModelRenderer renderer, int samples, params ModelInstance[] instances)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA8UnormSrgb);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                renderer.Begin(pass, Front, Dark);
                renderer.ViewVolume.Should().NotBeNull("the pair's view volume exists between Begin and the end of the pair");
                foreach (ModelInstance instance in instances) renderer.Draw(instance);
                renderer.End();
                renderer.ViewVolume.Should().BeNull();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void FrustumCulling_is_off_by_default_and_on_leaves_out_an_instance_outside_the_view_with_the_same_picture(int samples)
    {
        //Arrange - one quad in the middle, one 20 units to the right (outside the 4-unit view)
        gpu.RequireDevice();
        using Model quad = UnlitQuad(new Vector4(1f, 0.5f, 0.25f, 1f));
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        ModelInstance inside = quad.CreateInstance();
        ModelInstance outside = quad.CreateInstance(Matrix4x4.CreateTranslation(20, 0, 0));

        //Act
        bool defaultCulling = renderer.FrustumCulling;
        byte[] unculled = Render(renderer, samples, inside, outside);
        (int Instances, int Culled, int FrameCulled) off = (renderer.LastInstanceCount, renderer.LastCulledInstanceCount, renderer.FrameStats.CulledInstances);
        renderer.FrustumCulling = true;
        byte[] culled = Render(renderer, samples, inside, outside);
        (int Instances, int Culled, int FrameCulled) on = (renderer.LastInstanceCount, renderer.LastCulledInstanceCount, renderer.FrameStats.CulledInstances);

        //Assert
        defaultCulling.Should().BeFalse("nothing changes by default");
        off.Should().Be((2, 0, 0));
        on.Should().Be((1, 1, 1));
        culled.Should().Equal(unculled);
        TestPixels.At(culled, Size, Size / 2, Size / 2).A.Should().Be((byte)255);
        TestPixels.At(culled, Size, Size / 2, Size / 2).R.Should().Be((byte)255);
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void NeverCull_keeps_an_instance_outside_the_view(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        renderer.FrustumCulling = true;
        ModelInstance inside = quad.CreateInstance();
        ModelInstance outside = quad.CreateInstance(Matrix4x4.CreateTranslation(20, 0, 0));
        outside.NeverCull = true;

        //Act
        Render(renderer, samples, inside, outside);

        //Assert
        (renderer.LastInstanceCount, renderer.LastCulledInstanceCount).Should().Be((2, 0));
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void an_animated_model_whose_clip_brings_it_into_view_is_not_culled_thanks_to_its_grown_bounds(int samples)
    {
        //Arrange - the quad's node rests 20 units to the right (outside the view); its clip slides it to the middle
        gpu.RequireDevice();
        using Model slider = UnlitQuad(new Vector4(0.25f, 1f, 0.5f, 1f), new Vector3(20, 0, 0), root =>
            root.CreateAnimation("slide").CreateTranslationChannel(root.LogicalNodes[0], new Dictionary<float, Vector3> { [0f] = new Vector3(20, 0, 0), [1f] = Vector3.Zero }));
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        renderer.FrustumCulling = true;
        ModelInstance instance = slider.CreateInstance();
        instance.Animation.Play("slide", AnimationLoopMode.Once, 1f, 1f);
        instance.Animation.Evaluate();
        CullVolume view = CullVolume.FromCamera(Front, 1f);

        //Act
        byte[] pixels = Render(renderer, samples, instance);

        //Assert - the rest-pose box alone would have been culled; the grown box is not, and the quad is drawn in the middle
        view.IntersectsTransformedBox(slider.BoundsMin, slider.BoundsMax, instance.World).Should().BeFalse("the rest pose is out of view");
        view.IntersectsTransformedBox(slider.CullingBoundsMin, slider.CullingBoundsMax, instance.World).Should().BeTrue();
        (renderer.LastInstanceCount, renderer.LastCulledInstanceCount).Should().Be((1, 0));
        TestPixels.Near(TestPixels.At(pixels, Size, Size / 2, Size / 2), ModelPbrTests.Encode(0.25), 255, ModelPbrTests.Encode(0.5), 1).Should().BeTrue();
    }

    [Fact]
    public void a_model_whose_every_instance_is_culled_makes_no_GPU_state_and_the_frame_counts_every_pair()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        renderer.FrustumCulling = true;
        ModelInstance outside = quad.CreateInstance(Matrix4x4.CreateTranslation(0, -30, 0));
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb);

        //Act - two pairs in one frame, each culling the one instance
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                for (int pair = 0; pair < 2; pair++)
                {
                    renderer.Begin(pass, Front, Dark);
                    renderer.Draw(outside);
                    renderer.End();
                }
            }

            frame.Submit();
        }

        //Assert
        renderer.Path.ModelStateCount.Should().Be(0);
        renderer.LastCulledInstanceCount.Should().Be(1);
        renderer.FrameStats.CulledInstances.Should().Be(2);
        renderer.LastDrawCallCount.Should().Be(0);
        context.TakeErrors().Should().BeEmpty();
    }
}
