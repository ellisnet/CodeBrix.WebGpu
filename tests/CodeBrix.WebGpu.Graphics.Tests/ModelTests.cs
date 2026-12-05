using System;
using System.IO;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// A loaded model's facts (blended and opaque parts, clip and node names, animated nodes) and the changes allowed right
/// after loading (material factors, flags and textures), refused once a renderer has drawn the model.
/// </summary>
public class ModelTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public ModelTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private Model LoadArcher() => gpu.Context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));

    private Model UnlitQuad(Vector4 color, bool blend)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "quad", color, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        if (blend) material.Alpha = Gltf.AlphaMode.BLEND;
        TestGltf.AddMesh(root, "quad", material, TestGltf.Quad());
        return TestGltf.Load(gpu.Context, root, "quad");
    }

    private byte[] Render(ModelRenderer renderer, ModelInstance instance) =>
        ModelPbrTests.Render(gpu.Context, renderer, ModelPbrTests.Front(4, Vector3.Zero), null, Size, TextureFormat.RGBA8UnormSrgb, Color4.Black, instance);

    [Fact]
    public void HasBlendedParts_and_HasOpaqueParts_follow_the_materials_of_the_drawn_parts()
    {
        //Arrange
        gpu.RequireDevice();
        using Model opaque = UnlitQuad(Vector4.One, false);
        using Model blended = UnlitQuad(new Vector4(1, 1, 1, 0.5f), true);

        //Assert
        (opaque.HasOpaqueParts, opaque.HasBlendedParts).Should().Be((true, false));
        (blended.HasOpaqueParts, blended.HasBlendedParts).Should().Be((false, true));
    }

    [Fact]
    public void AnimationNames_NodeNames_and_AnimatedNodes_list_the_clips_and_nodes()
    {
        //Arrange
        gpu.RequireDevice();
        using Model archer = LoadArcher();

        //Act
        string[] clips = archer.AnimationNames.ToArray();
        string[] nodes = archer.NodeNames.ToArray();
        int[] animated = archer.AnimatedNodes.ToArray();

        //Assert
        clips.Length.Should().Be(archer.Animations.Count);
        clips.Length.Should().BeGreaterThan(0);
        for (int index = 0; index < clips.Length; index++) clips[index].Should().Be(archer.Animations[index].Name);
        nodes.Length.Should().Be(archer.Nodes.Count);
        nodes.Should().Contain("arm-left");
        animated.Length.Should().BeGreaterThan(0);
        animated.Should().BeInAscendingOrder();
        animated.Distinct().Count().Should().Be(animated.Length);
        int channelNode = archer.Animations[0].Channels[0].Node;
        animated.Should().Contain(channelNode);
    }

    [Fact]
    public void a_material_changed_right_after_loading_is_drawn_and_locked_once_drawn()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One, false);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        quad.Materials[0].BaseColorFactor = new Vector4(0f, 1f, 0f, 1f);

        //Act
        byte[] pixels = Render(renderer, quad.CreateInstance());
        Action later = () => quad.Materials[0].BaseColorFactor = Vector4.One;
        Action laterDefault = () => quad.DefaultMaterial.Unlit = false;

        //Assert
        TestPixels.At(pixels, Size, Size / 2, Size / 2).Should().Be(((byte)0, (byte)255, (byte)0, (byte)255));
        later.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("before the model is first drawn");
        laterDefault.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void SetMaterialTexture_puts_an_application_texture_into_a_slot_and_is_refused_once_drawn()
    {
        //Arrange
        gpu.RequireDevice();
        using Model quad = UnlitQuad(Vector4.One, false);
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();
        using GpuTexture red = gpu.Context.CreateTextureFromRgba(1, 1, new byte[] { 255, 0, 0, 255 }, srgb: true);
        int texturesBefore = quad.Textures.Count;

        //Act
        quad.SetMaterialTexture(0, ModelTextureKind.BaseColor, red);
        quad.SetMaterialTexture(-1, ModelTextureKind.Emissive, red);
        byte[] pixels = Render(renderer, quad.CreateInstance());
        Action later = () => quad.SetMaterialTexture(0, ModelTextureKind.Normal, red);
        Action badIndex = () => quad.SetMaterialTexture(5, ModelTextureKind.BaseColor, red);

        //Assert
        TestPixels.At(pixels, Size, Size / 2, Size / 2).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
        quad.Textures.Count.Should().Be(texturesBefore + 1, "a texture is listed once however many slots use it");
        quad.Materials[0].BaseColorTexture.IsPresent.Should().BeTrue();
        quad.Materials[0].BaseColorTexture.TextureIndex.Should().Be(-1, "the file named no texture for the slot");
        quad.DefaultMaterial.GetTextureSlot(ModelTextureKind.Emissive).Texture.Should().BeSameAs(red);
        later.Should().Throw<InvalidOperationException>();
        badIndex.Should().Throw<ArgumentOutOfRangeException>();
    }
}
