using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The glTF loader on documents built in-test for one feature each: a rotation (quaternion) animation channel whose
/// output accessor is SPARSE (dense identity keys, two keys overridden by the sparse substitution); node extras;
/// KHR_animation_pointer channels (node, non-node and out-of-range pointers); the texture size limit; shared vertices.
/// </summary>
public class GltfModelLoaderTests : IClassFixture<GraphicsGpuFixture>
{
    private static readonly Quaternion Quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
    private static readonly Quaternion Half = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);

    private readonly GraphicsGpuFixture gpu;

    public GltfModelLoaderTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    /// <summary>
    /// A quad (node 0) and a "spinner" node (node 1) with one clip "spin": keys at 0, 1 and 2 s whose output accessor
    /// holds identity three times densely and replaces keys 1 and 2 sparsely with 90 and 180 degrees about Y.
    /// </summary>
    /// <param name="sparse">True when the output accessor came out sparse in the document (checked by the test).</param>
    private Model BuildSparseRotationModel(out bool sparse)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        TestGltf.AddMesh(root, "quad", TestGltf.Material(root, "white", Vector4.One, 0f, 1f), TestGltf.Quad());
        Gltf.Node spinner = root.UseScene(0).CreateNode("spinner");
        int before = root.LogicalAccessors.Count;
        root.CreateAnimation("spin").CreateRotationChannel(spinner, new Dictionary<float, Quaternion>
        {
            [0f] = Quaternion.Identity,
            [1f] = Quaternion.Identity,
            [2f] = Quaternion.Identity,
        });
        Gltf.Accessor output = root.LogicalAccessors.Skip(before).Single(accessor => accessor.Dimensions == Gltf.DimensionType.VEC4);
        output.CreateSparseData(new Dictionary<int, Quaternion> { [1] = Quarter, [2] = Half });
        Model model = TestGltf.Load(gpu.Context, root, "sparse-rotation");
        sparse = output.IsSparse;
        return model;
    }

    private static void ShouldBeRotation(Quaternion actual, Quaternion expected, float tolerance = 1e-4f) =>
        Math.Abs(Quaternion.Dot(actual, expected)).Should().BeApproximately(1f, tolerance, "expected " + expected + " but found " + actual);

    [Fact]
    public void sparse_rotation_channel_loads_with_the_substituted_keys()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using Model model = BuildSparseRotationModel(out bool sparse);

        //Assert
        sparse.Should().BeTrue();
        ModelAnimation spin = model.Animations[model.FindAnimation("spin")];
        spin.Channels.Count.Should().Be(1);
        ModelAnimationChannel channel = spin.Channels[0];
        channel.Path.Should().Be(AnimationPath.Rotation);
        channel.Interpolation.Should().Be(AnimationInterpolation.Linear);
        channel.ComponentCount.Should().Be(4);
        channel.KeyCount.Should().Be(3);
        spin.Duration.Should().Be(2f);
        float[] values = channel.Values.ToArray();
        ShouldBeRotation(new Quaternion(values[0], values[1], values[2], values[3]), Quaternion.Identity);
        ShouldBeRotation(new Quaternion(values[4], values[5], values[6], values[7]), Quarter);
        ShouldBeRotation(new Quaternion(values[8], values[9], values[10], values[11]), Half);
    }

    [Fact]
    public void sparse_rotation_channel_samples_between_the_substituted_keys()
    {
        //Arrange
        gpu.RequireDevice();
        using Model model = BuildSparseRotationModel(out _);
        ModelAnimationChannel channel = model.Animations[model.FindAnimation("spin")].Channels[0];
        ModelInstance instance = model.CreateInstance();
        int spinner = channel.Node;
        Span<float> sampled = stackalloc float[4];

        //Act
        channel.Sample(1.5f, sampled);
        instance.Animation.Play("spin");
        instance.Animation.Update(0.5f);
        Quaternion atHalfSecond = instance.LocalTransforms[spinner].Rotation;
        instance.Animation.Update(1f);
        Quaternion atOneAndAHalf = instance.LocalTransforms[spinner].Rotation;

        //Assert
        ShouldBeRotation(new Quaternion(sampled[0], sampled[1], sampled[2], sampled[3]), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.75f));
        ShouldBeRotation(atHalfSecond, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4f));
        ShouldBeRotation(atOneAndAHalf, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.75f));
    }
    /// <summary>
    /// Three nodes in a hierarchy, as the Rust side's NODES_WITH_EXTRAS: node 0 (a parent with extras of every JSON
    /// kind), node 1 (the mesh, without extras) and node 2 (extras null).
    /// </summary>
    private const string NodesWithExtras = "\"nodes\":[{\"name\":\"gate\",\"children\":[1,2],\"extras\":{ \"zone\" : \"river\", \"speed\": 2.50, \"tags\":[\"a\", 1, true, null], \"nested\":{\"b\":1,\"a\":0} }},{\"name\":\"mesh\",\"mesh\":0},{\"name\":\"empty\",\"extras\":null}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0";

    /// <summary>A .gltf document (JSON with one data-URI buffer) built from typed arrays, for documents the toolkit cannot make.</summary>
    private sealed class RawGltf
    {
        private readonly List<byte> bytes = new List<byte>();
        private readonly List<string> views = new List<string>();
        private readonly List<string> accessors = new List<string>();

        /// <summary>Adds a float accessor and returns its index.</summary>
        public int Floats(float[] values, string type, string minMax = "")
        {
            int offset = bytes.Count;
            foreach (float value in values) bytes.AddRange(BitConverter.GetBytes(value));
            int components = type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, _ => 4 };
            return Add(offset, values.Length * 4, 5126, values.Length / components, type, minMax);
        }

        /// <summary>Adds an unsigned-short index accessor and returns its index.</summary>
        public int Shorts(params ushort[] values)
        {
            int offset = bytes.Count;
            foreach (ushort value in values) bytes.AddRange(BitConverter.GetBytes(value));
            while (bytes.Count % 4 != 0) bytes.Add(0);
            return Add(offset, values.Length * 2, 5123, values.Length, "SCALAR", string.Empty);
        }

        private int Add(int offset, int length, int componentType, int count, string type, string minMax)
        {
            views.Add("{\"buffer\":0,\"byteOffset\":" + offset + ",\"byteLength\":" + length + "}");
            accessors.Add("{\"bufferView\":" + (views.Count - 1) + ",\"componentType\":" + componentType + ",\"count\":" + count + ",\"type\":\"" + type + "\"" + minMax + "}");
            return accessors.Count - 1;
        }

        /// <summary>The whole document with <paramref name="rest" /> (meshes, nodes, ...) added.</summary>
        public string Document(string rest) =>
            "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":" + bytes.Count + ",\"uri\":\"data:application/octet-stream;base64," + Convert.ToBase64String(bytes.ToArray()) + "\"}],\"bufferViews\":[" + string.Join(",", views) + "],\"accessors\":[" + string.Join(",", accessors) + "]," + rest + "}";
    }

    private Model LoadRaw(string json, ModelLoadOptions options = null)
    {
        using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return gpu.Context.LoadModel(stream, null, options ?? new ModelLoadOptions());
    }

    private static string TriangleWithNodeExtras(RawGltf buffer)
    {
        int positions = buffer.Floats(new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f }, "VEC3", ",\"min\":[0,0,0],\"max\":[1,1,0]");
        int indices = buffer.Shorts(0, 1, 2);
        return "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":" + positions + "},\"indices\":" + indices + "}]}]," + NodesWithExtras;
    }

    [Fact]
    public void ExtrasText_gives_compact_json_with_sorted_members_and_shortest_numbers()
    {
        //Arrange
        JsonNode extras = JsonNode.Parse("{ \"zone\" : \"river\", \"speed\": 2.50, \"tags\":[\"a\", 1, true, null], \"nested\":{\"b\":1,\"a\":0}, \"who\":\"N\u00f6ldeke <b>&\", \"big\": 1e2 }");

        //Act
        string text = GltfModelLoader.ExtrasText(extras);

        //Assert
        text.Should().Be("{\"big\":100.0,\"nested\":{\"a\":0,\"b\":1},\"speed\":2.5,\"tags\":[\"a\",1,true,null],\"who\":\"N\u00f6ldeke <b>&\",\"zone\":\"river\"}");
        GltfModelLoader.ExtrasText(null).Should().BeNull();
        GltfModelLoader.ExtrasText(JsonNode.Parse("\"plain text\"")).Should().Be("\"plain text\"");
        GltfModelLoader.ExtrasText(JsonNode.Parse("-3")).Should().Be("-3");
        extras.ToJsonString().Should().Contain("\"zone\"", "the document's node is only read");
    }

    [Fact]
    public void node_extras_are_read_from_each_node_as_compact_json()
    {
        //Arrange
        gpu.RequireDevice();
        RawGltf buffer = new RawGltf();
        string json = buffer.Document(TriangleWithNodeExtras(buffer));

        //Act
        using Model model = LoadRaw(json);

        //Assert
        model.Nodes.Select(node => node.Name).Should().Equal("gate", "mesh", "empty");
        model.Nodes[0].ExtrasJson.Should().Be("{\"nested\":{\"a\":0,\"b\":1},\"speed\":2.5,\"tags\":[\"a\",1,true,null],\"zone\":\"river\"}");
        model.Nodes[1].ExtrasJson.Should().BeNull();
        model.Nodes[2].ExtrasJson.Should().BeNull();
        model.Nodes[1].ParseExtras().Should().BeNull();
    }

    [Fact]
    public void ParseExtras_hands_out_a_new_detached_value_every_call()
    {
        //Arrange
        gpu.RequireDevice();
        RawGltf buffer = new RawGltf();
        using Model model = LoadRaw(buffer.Document(TriangleWithNodeExtras(buffer)));

        //Act
        JsonNode first = model.Nodes[0].ParseExtras();
        first["zone"] = "desert";
        JsonNode second = model.Nodes[0].ParseExtras();

        //Assert
        ((string)second["zone"]).Should().Be("river");
        ((double)second["speed"]).Should().Be(2.5);
        model.Nodes[0].ExtrasJson.Should().Contain("\"zone\":\"river\"");
    }

    [Fact]
    public void NodeIndexOf_reads_the_node_of_a_nodes_pointer_only()
    {
        //Arrange
        string[] pointers = { "/nodes/3/rotation", "/nodes/12", "/nodes/99/weights", "/materials/0/pbrMetallicRoughness/baseColorFactor", "/nodes/-1/scale", "/nodes/first/scale", null };

        //Act
        int[] indices = pointers.Select(GltfModelLoader.NodeIndexOf).ToArray();

        //Assert
        indices.Should().Equal(3, 12, 99, -1, -1, -1, -1);
    }

    /// <summary>
    /// Four nodes and one clip with KHR_animation_pointer channels: node 0's translation (LINEAR), node 1's rotation
    /// (STEP), a material colour (not a node), node 2's scale as an ordinary channel, and node 99's rotation (the
    /// document has four nodes).
    /// </summary>
    private static string PointerDocument(bool withMissingNode)
    {
        RawGltf buffer = new RawGltf();
        int times = buffer.Floats(new[] { 0f, 1f }, "SCALAR", ",\"min\":[0],\"max\":[1]");
        int translations = buffer.Floats(new[] { 0f, 0f, 0f, 1f, 2f, 3f }, "VEC3");
        int rotations = buffer.Floats(new[] { 0f, 0f, 0f, 1f, 0f, 0.70710677f, 0f, 0.70710677f }, "VEC4");
        int colors = buffer.Floats(new[] { 1f, 0f, 0f, 1f, 0f, 1f, 0f, 1f }, "VEC4");
        int scales = buffer.Floats(new[] { 1f, 1f, 1f, 2f, 2f, 2f }, "VEC3");
        string pointer(string path) => "{\"path\":\"pointer\",\"extensions\":{\"KHR_animation_pointer\":{\"pointer\":\"" + path + "\"}}}";
        string channels = "{\"sampler\":0,\"target\":" + pointer("/nodes/0/translation") + "},"
            + "{\"sampler\":1,\"target\":" + pointer("/nodes/1/rotation") + "},"
            + "{\"sampler\":2,\"target\":" + pointer("/materials/0/pbrMetallicRoughness/baseColorFactor") + "},"
            + "{\"sampler\":3,\"target\":{\"node\":2,\"path\":\"scale\"}}"
            + (withMissingNode ? ",{\"sampler\":1,\"target\":" + pointer("/nodes/99/rotation") + "}" : string.Empty);
        string samplers = "{\"input\":" + times + ",\"output\":" + translations + "},{\"input\":" + times + ",\"output\":" + rotations + ",\"interpolation\":\"STEP\"},{\"input\":" + times + ",\"output\":" + colors + "},{\"input\":" + times + ",\"output\":" + scales + "}";
        return buffer.Document("\"extensionsUsed\":[\"KHR_animation_pointer\"],\"materials\":[{\"pbrMetallicRoughness\":{}}],\"nodes\":[{\"name\":\"a\"},{\"name\":\"b\"},{\"name\":\"c\"},{\"name\":\"d\"}],\"scenes\":[{\"nodes\":[0,1,2,3]}],\"scene\":0,\"animations\":[{\"name\":\"move\",\"channels\":[" + channels + "],\"samplers\":[" + samplers + "]}]");
    }

    [Fact]
    public void pointer_channels_to_node_properties_load_and_other_pointers_are_left_out_with_a_warning()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using Model model = LoadRaw(PointerDocument(false));

        //Assert
        ModelAnimation move = model.Animations[0];
        move.Channels.Select(channel => (channel.Node, channel.Path)).Should().Equal((0, AnimationPath.Translation), (1, AnimationPath.Rotation), (2, AnimationPath.Scale));
        move.Channels[1].Interpolation.Should().Be(AnimationInterpolation.Step);
        move.Channels[0].Values.ToArray().Should().Equal(0f, 0f, 0f, 1f, 2f, 3f);
        model.Warnings.Should().Contain("Animation 0 'move' channel 2 targets '/materials/0/pbrMetallicRoughness/baseColorFactor' (KHR_animation_pointer); only node channels are loaded.");
    }

    [Theory]
    [InlineData(ModelValidation.Strict)]
    [InlineData(ModelValidation.TryFix)]
    [InlineData(ModelValidation.Skip)]
    public void a_pointer_channel_to_a_missing_node_is_left_out_with_a_warning(ModelValidation validation)
    {
        //Arrange
        gpu.RequireDevice();
        string json = PointerDocument(true);

        //Act
        Func<Model> load = () => LoadRaw(json, new ModelLoadOptions { Validation = validation });

        //Assert
        if (validation == ModelValidation.Strict)
        {
            // The glTF library's own validation refuses the document (or, if it lets it through, the loader leaves the
            // channel out) - either way never an index exception from deep inside the loader.
            Model strict = null;
            try
            {
                strict = load();
            }
            catch (InvalidDataException)
            {
                return;
            }

            using (strict) strict.Animations[0].Channels.Count.Should().Be(3);
            return;
        }

        using Model model = load();
        model.Animations[0].Channels.Count.Should().Be(3);
        model.Warnings.Should().Contain("Animation 0 'move' channel 4 targets '/nodes/99/rotation', but the document has 4 node(s); it is left out.");
    }

    [Fact]
    public void FittedSize_halves_both_sides_until_they_fit_as_the_rust_loader_does()
    {
        //Arrange
        (int, int, int)[] cases = { (2048, 2048, 0), (2048, 2048, 2048), (4096, 1024, 2048), (8, 4, 3), (4000, 3000, 1000), (1, 64, 8), (5, 5, -1) };

        //Act
        (int Width, int Height)[] sizes = cases.Select(c => GltfModelLoader.FittedSize(c.Item1, c.Item2, c.Item3)).ToArray();

        //Assert
        sizes.Should().Equal((2048, 2048), (2048, 2048), (2048, 512), (2, 1), (1000, 750), (1, 64), (5, 5));
    }

    [Fact]
    public void MaxTextureSize_halves_a_larger_texture_and_the_default_keeps_its_size()
    {
        //Arrange
        gpu.RequireDevice();
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, "textured", Vector4.One, 0f, 1f);
        Rgba32[] pixels = Enumerable.Repeat(new Rgba32(200, 200, 200, 255), 32).ToArray();
        Gltf.Toolkit.WithChannelTexture(material, "BaseColor", 0, TestGltf.Texture(root, 8, 4, pixels).PrimaryImage);
        TestGltf.AddMesh(root, "quad", material, TestGltf.Quad());

        //Act
        using Model limited = TestGltf.Load(gpu.Context, root, "limited", new ModelLoadOptions { MaxTextureSize = 3 });
        using Model full = TestGltf.Load(gpu.Context, root, "full");

        //Assert
        limited.Textures.Select(texture => (texture.Width, texture.Height)).Should().Equal((2, 1));
        full.Textures.Select(texture => (texture.Width, texture.Height)).Should().Equal((8, 4));
    }

    /// <summary>One square mesh of TWO unlit primitives that name the same POSITION and NORMAL accessors (left triangle red, right triangle green).</summary>
    private static string TwoMaterialSquare()
    {
        RawGltf buffer = new RawGltf();
        int positions = buffer.Floats(new[] { -1f, -1f, 0f, 1f, -1f, 0f, 1f, 1f, 0f, -1f, 1f, 0f }, "VEC3", ",\"min\":[-1,-1,0],\"max\":[1,1,0]");
        int normals = buffer.Floats(new[] { 0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f }, "VEC3");
        int first = buffer.Shorts(0, 1, 2);
        int second = buffer.Shorts(0, 2, 3);
        string attributes = "{\"POSITION\":" + positions + ",\"NORMAL\":" + normals + "}";
        string material(string color) => "{\"pbrMetallicRoughness\":{\"baseColorFactor\":[" + color + "]},\"extensions\":{\"KHR_materials_unlit\":{}}}";
        return buffer.Document("\"extensionsUsed\":[\"KHR_materials_unlit\"],\"materials\":[" + material("1,0,0,1") + "," + material("0,1,0,1") + "],\"meshes\":[{\"primitives\":[{\"attributes\":" + attributes + ",\"indices\":" + first + ",\"material\":0},{\"attributes\":" + attributes + ",\"indices\":" + second + ",\"material\":1}]}],\"nodes\":[{\"mesh\":0}],\"scenes\":[{\"nodes\":[0]}],\"scene\":0");
    }

    [Fact]
    public void ShareVertexData_stores_shared_vertices_once_and_draws_the_same_picture()
    {
        //Arrange
        gpu.RequireDevice();
        string json = TwoMaterialSquare();
        SceneLighting dark = new SceneLighting { Ambient = AmbientLighting.Hemisphere, LightIntensity = 0f, AmbientColor = Color4.Black };
        using ModelRenderer renderer = gpu.Context.CreateModelRenderer();

        //Act
        using Model copied = LoadRaw(json);
        using Model shared = LoadRaw(json, new ModelLoadOptions { ShareVertexData = true });
        byte[] copiedPixels = ModelPbrTests.Render(gpu.Context, renderer, ModelPbrTests.Front(4, Vector3.Zero), dark, 48, TextureFormat.RGBA8UnormSrgb, Color4.Black, copied.CreateInstance());
        byte[] sharedPixels = ModelPbrTests.Render(gpu.Context, renderer, ModelPbrTests.Front(4, Vector3.Zero), dark, 48, TextureFormat.RGBA8UnormSrgb, Color4.Black, shared.CreateInstance());

        //Assert
        copied.VertexCount.Should().Be(8);
        shared.VertexCount.Should().Be(4);
        shared.Meshes[0].Primitives[1].BaseVertex.Should().Be(shared.Meshes[0].Primitives[0].BaseVertex);
        copied.Meshes[0].Primitives[1].BaseVertex.Should().Be(4);
        shared.TriangleCount.Should().Be(copied.TriangleCount);
        sharedPixels.Should().Equal(copiedPixels);
        TestPixels.At(sharedPixels, 48, 34, 34).Should().NotBe(TestPixels.At(sharedPixels, 48, 14, 14));
    }

    [Fact]
    public void ShareVertexData_never_shares_primitives_whose_normals_are_generated()
    {
        //Arrange
        gpu.RequireDevice();
        string json = TwoMaterialSquare().Replace(",\"NORMAL\":1", string.Empty);

        //Act
        using Model model = LoadRaw(json, new ModelLoadOptions { ShareVertexData = true });

        //Assert
        model.VertexCount.Should().Be(8);
    }
}
