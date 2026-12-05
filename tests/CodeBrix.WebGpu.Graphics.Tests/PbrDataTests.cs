using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The model shader's records as the WGSL lays them out (host tests ported from the WebPlatform graphics crate's
/// pbr_data.rs and material_textures.rs): frame-uniform and instance offsets, the frame's lights, the material uniforms
/// and their texture rows, morph packing, the pipeline culling of the two-pass draws, mirroring and encoding.
/// </summary>
public class PbrDataTests
{
    private static int Offset<TStruct, TField>(ref TStruct value, ref TField field) =>
        (int)Unsafe.ByteOffset(ref Unsafe.As<TStruct, byte>(ref value), ref Unsafe.As<TField, byte>(ref field));

    [Fact]
    public void CreateFrame_carries_the_key_light_then_the_additional_ones()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting { LightIntensity = 2f, Exposure = 1.5f };
        lighting.AdditionalLights.Add(new DirectionalLight(Vector3.Zero, Color4.White, 1f));
        lighting.AdditionalLights.Add(new DirectionalLight(Vector3.UnitX, new Color4(1f, 0.5f, 0f, 1f), 1f));

        //Act
        PbrFrameUniforms frame = PbrData.CreateFrame(new Camera(), lighting, 1f);

        //Assert
        frame.AmbientUp.W.Should().Be(2f);
        frame.Lights[1].Should().Be(new Vector4(2f, 2f, 2f, 0f));
        frame.Lights[2].Should().Be(new Vector4(1f, 0f, 0f, 0f));
        frame.Lights[3].Should().Be(new Vector4(1f, 0.5f, 0f, 0f));
        frame.CameraPosition.W.Should().Be(1.5f);
        frame.Environment.X.Should().Be(0f);
        frame.AmbientGround.Should().Be(lighting.AmbientColor.ToVector4());
    }

    [Fact]
    public void without_local_lights_or_shadows_the_frame_after_the_directional_lights_is_empty()
    {
        //Act
        PbrFrameUniforms frame = PbrData.CreateFrame(new Camera(), new SceneLighting(), 1f);

        //Assert - the shader variants without LOCAL_LIGHTS / SHADOWS do not read it
        frame.Local.Should().Be(Vector4.Zero);
        frame.SunShadow.Should().Be(Vector4.Zero);
        for (int index = 0; index < 64; index++) frame.LocalLights[index].Should().Be(Vector4.Zero);
        frame.SunMatrix.Should().Be(Matrix4x4.Identity);
        Offset(ref frame, ref frame.Local).Should().Be(400);
        PbrData.KeyLightShades(new SceneLighting()).Should().BeTrue();
        PbrData.KeyLightShades(new SceneLighting { LightIntensity = 0f }).Should().BeFalse();
    }

    [Fact]
    public void the_frame_uniforms_follow_the_wgsl_order_and_offsets()
    {
        //Arrange
        PbrFrameUniforms frame = default;
        string body = PbrBodyShader.Body;
        int start = body.IndexOf("struct FrameUniforms {", StringComparison.Ordinal);
        string wgsl = body.Substring(start, body.IndexOf("};", start, StringComparison.Ordinal) - start);
        string[] order = { "view_projection:", "camera_position:", "lights:", "local:", "sun_shadow:", "spot_shadow:", "sun_matrix:", "spot_matrices:", "local_lights:", "sun_view:", "sun_splits:", "sun_biases:", "sun_offsets:", "sun_cascade_matrices: array<vec4<f32>, 12>" };

        //Act
        int[] offsets =
        {
            Offset(ref frame, ref frame.ViewProjection), Offset(ref frame, ref frame.CameraPosition), Offset(ref frame, ref frame.Lights), Offset(ref frame, ref frame.Local),
            Offset(ref frame, ref frame.SunShadow), Offset(ref frame, ref frame.SpotShadow), Offset(ref frame, ref frame.SunMatrix), Offset(ref frame, ref frame.SpotMatrices),
            Offset(ref frame, ref frame.LocalLights), Offset(ref frame, ref frame.SunView), Offset(ref frame, ref frame.SunSplits), Offset(ref frame, ref frame.SunBiases),
            Offset(ref frame, ref frame.SunOffsets), Offset(ref frame, ref frame.SunCascadeMatrices),
        };
        int[] at = order.Select(field => wgsl.IndexOf(field, StringComparison.Ordinal)).ToArray();

        //Assert
        offsets.Should().Equal(0, 64, 144, 400, 416, 432, 448, 512, 768, 1792, 1808, 1824, 1840, 1856);
        Unsafe.SizeOf<PbrFrameUniforms>().Should().Be(2048);
        PbrData.FrameUniformSize.Should().Be(2048);
        (PbrData.FrameUniformSize % 256).Should().Be(0, "each frame's uniforms take whole dynamic-offset slots");
        at.All(position => position >= 0).Should().BeTrue();
        at.Zip(at.Skip(1), (a, b) => a < b).All(ordered => ordered).Should().BeTrue("the WGSL declares the fields in this order");
    }

    [Fact]
    public void the_instance_record_is_112_bytes_in_the_wgsl_order()
    {
        //Arrange
        PbrInstance record = default;
        string body = PbrBodyShader.Body;
        int start = body.IndexOf("struct Instance {", StringComparison.Ordinal);
        string wgsl = body.Substring(start, body.IndexOf("};", start, StringComparison.Ordinal) - start);

        //Act
        int[] offsets = { Offset(ref record, ref record.World), Offset(ref record, ref record.NodeBase), Offset(ref record, ref record.JointBase), Offset(ref record, ref record.WeightBase), Offset(ref record, ref record.Emissive), Offset(ref record, ref record.Tint), Offset(ref record, ref record.Flags), Offset(ref record, ref record.Dither) };

        //Assert
        Unsafe.SizeOf<PbrInstance>().Should().Be(PbrData.InstanceSize);
        PbrData.InstanceSize.Should().Be(112);
        offsets.Should().Equal(0, 64, 68, 72, 76, 80, 96, 100);
        wgsl.Should().Contain("emissive_scale: f32").And.Contain("tint: vec4<f32>").And.Contain("flags: vec4<u32>");
        Unsafe.SizeOf<PbrDrawUniforms>().Should().Be(PbrData.DrawUniformSize);
        Unsafe.SizeOf<PbrMaterialUniforms>().Should().Be(PbrData.MaterialUniformSize);
    }

    [Fact]
    public void CreateMaterial_follows_the_shader_layout()
    {
        //Arrange
        ModelMaterial material = new ModelMaterial(0, null)
        {
            BaseColorTexture = new ModelTextureSlot(null, null, 0, new Matrix3x2(2f, 0f, 0f, 3f, 0.5f, 0.25f), true, 0),
            NormalTexture = new ModelTextureSlot(null, null, 1, Matrix3x2.Identity, false, 1),
            EmissiveFactor = new Vector3(1f, 0.5f, 0.25f),
            EmissiveStrength = 2f,
        };

        //Act
        PbrMaterialUniforms uniforms = PbrData.CreateMaterial(material);
        material.EmissiveVertexColor = true;
        PbrMaterialUniforms withVertexColor = PbrData.CreateMaterial(material);
        material.AlphaMode = MaterialAlphaMode.Blend;
        material.DoubleSided = true;

        //Assert
        uniforms.Uv[0].Should().Be(new Vector4(2f, 0f, 0.5f, 0f));
        uniforms.Uv[1].Should().Be(new Vector4(0f, 3f, 0.25f, 0f));
        uniforms.TexCoordSets.Should().Be(1u << 2);
        uniforms.Emissive.Should().Be(new Vector4(2f, 1f, 0.5f, 0f));
        uniforms.EmissiveVertexColor.Should().Be(0u);
        withVertexColor.EmissiveVertexColor.Should().Be(1u);
        Math.Abs(uniforms.Extra.Y - 0.04f).Should().BeLessThan(1e-6f);
        PbrData.MaterialFeatures(material).Should().Be(PbrFeatures.AlphaBlend | PbrFeatures.DoubleSided, "a normal map counts only with a loaded texture");
    }

    [Fact]
    public void each_slots_rows_are_where_the_material_uniforms_have_them()
    {
        //Arrange - every slot with a transform of its own
        ModelMaterial material = new ModelMaterial(0, null);
        ModelTextureKind[] kinds = Enum.GetValues<ModelTextureKind>();
        foreach (ModelTextureKind kind in kinds)
        {
            float offset = (int)kind;
            Matrix3x2 transform = Matrix3x2.CreateScale(1f + offset) * Matrix3x2.CreateRotation(offset * 0.1f) * Matrix3x2.CreateTranslation(offset, -offset);
            material.SetTextureSlot(kind, new ModelTextureSlot(null, null, 0, transform, true, -1));
        }

        //Act
        PbrMaterialUniforms uniforms = PbrData.CreateMaterial(material);
        byte[] bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<PbrMaterialUniforms>(in uniforms)).ToArray();

        //Assert - the rows written in place are the bytes the whole uniforms hold at that offset
        foreach (ModelTextureKind kind in kinds)
        {
            PbrData.UvRows(material.GetTextureSlot(kind).Transform, out Vector4 row0, out Vector4 row1);
            int at = PbrData.UvRowsOffset(kind);
            MemoryMarshal.Read<Vector4>(bytes.AsSpan(at)).Should().Be(row0, "slot " + kind);
            MemoryMarshal.Read<Vector4>(bytes.AsSpan(at + 16)).Should().Be(row1, "slot " + kind);
        }

        Offset(ref uniforms, ref uniforms.Uv).Should().Be(PbrData.UvRowsBase);
        PbrData.UvRowsOffset(ModelTextureKind.BaseColor).Should().Be(96);
        (PbrData.UvRowsOffset(ModelTextureKind.Emissive) + 32).Should().Be(256);
    }

    [Fact]
    public void UvRows_give_the_shaders_texture_coordinates()
    {
        //Arrange - a river: turned a quarter, then scrolled by 0.1 along u
        Matrix3x2 flow = Matrix3x2.CreateRotation(MathF.PI / 2f) * Matrix3x2.CreateTranslation(0.1f, 0f);
        Vector3 source = new Vector3(0.25f, 0.5f, 1f);

        //Act
        PbrData.UvRows(flow, out Vector4 row0, out Vector4 row1);
        Vector2 shader = new Vector2(Vector3.Dot(new Vector3(row0.X, row0.Y, row0.Z), source), Vector3.Dot(new Vector3(row1.X, row1.Y, row1.Z), source));

        //Assert
        (shader - Vector2.Transform(new Vector2(0.25f, 0.5f), flow)).Length().Should().BeLessThan(1e-6f);
    }

    [Fact]
    public void PipelineCulling_of_the_two_draws_of_a_blended_double_sided_part_cull_opposite_faces_mirrored_or_not()
    {
        //Arrange
        PbrFeatures part = PbrFeatures.AlphaBlend | PbrFeatures.DoubleSided;

        //Act / Assert - mirrored: clockwise triangles are the front, so culling "front" still drops the near side
        PbrData.PipelineCulling(part).Should().Be((CullPreset.None, FrontFace.CCW));
        PbrData.PipelineCulling(part | PbrFeatures.BackFaces).Should().Be((CullPreset.Front, FrontFace.CCW));
        PbrData.PipelineCulling(part | PbrFeatures.FrontFaces).Should().Be((CullPreset.Back, FrontFace.CCW));
        PbrData.PipelineCulling(part | PbrFeatures.BackFaces | PbrFeatures.Mirrored).Should().Be((CullPreset.Front, FrontFace.CW));
        PbrData.PipelineCulling(part | PbrFeatures.FrontFaces | PbrFeatures.Mirrored).Should().Be((CullPreset.Back, FrontFace.CW));
        PbrData.PipelineCulling(PbrFeatures.None).Should().Be((CullPreset.Back, FrontFace.CCW));
        PbrData.PipelineCulling(PbrFeatures.DoubleSided | PbrFeatures.Mirrored).Should().Be((CullPreset.None, FrontFace.CW));
    }

    [Fact]
    public void the_pipeline_only_features_sit_above_the_shader_features_and_change_no_shader()
    {
        //Assert
        ((int)PbrFeatures.PipelineOnly).Should().Be(0xF000);
        ((int)PbrFeatures.Faded).Should().Be(1 << 13);
        ((int)PbrFeatures.BackFaces).Should().Be(1 << 14);
        ((int)PbrFeatures.FrontFaces).Should().Be(1 << 15);
        PbrBodyShader.Source(PbrFeatures.Faded | PbrFeatures.BackFaces | PbrFeatures.FrontFaces | PbrFeatures.Unlit).Should().Be(PbrBodyShader.Source(PbrFeatures.Unlit));
        ((int)(PbrFeatures)0xFFFF & ~(int)PbrFeatures.PipelineOnly).Should().Be(0xFFF);
    }

    [Fact]
    public void PackMorph_packs_target_major_with_only_the_channels_present()
    {
        //Arrange
        ModelMorphTarget Target(float p) => new ModelMorphTarget(new[] { new Vector3(p), new Vector3(p + 1f) }, Array.Empty<Vector3>(), new[] { Vector3.UnitX, Vector3.UnitX });
        ModelPrimitive primitive = new ModelPrimitive { VertexCount = 2, IndexCount = 3, MorphTargets = new[] { Target(1f), Target(10f) } };
        List<Vector4> deltas = new List<Vector4> { Vector4.One };

        //Act
        (uint Base, uint Channels, uint Stride) packed = PbrData.PackMorph(primitive, deltas);

        //Assert
        packed.Should().Be((1u, 5u, 2u));
        deltas.Count.Should().Be(1 + (2 * 2 * 2));
        deltas[1].Should().Be(new Vector4(1f, 1f, 1f, 0f));
        deltas[2].Should().Be(new Vector4(1f, 0f, 0f, 0f));
        deltas[5].Should().Be(new Vector4(10f, 10f, 10f, 0f));
    }

    [Fact]
    public void mirroring_and_encoding()
    {
        //Assert
        PbrData.Determinant3(Matrix4x4.CreateScale(-1f, 1f, 1f)).Should().BeLessThan(0f);
        PbrData.NeedsShaderEncoding(TextureFormat.BGRA8Unorm).Should().BeTrue();
        PbrData.NeedsShaderEncoding(TextureFormat.BGRA8UnormSrgb).Should().BeFalse();
    }

    [Fact]
    public void SetLocalLights_writes_the_chosen_lights_in_the_shader_s_layout()
    {
        //Arrange - chosen: the spot first, then the point light
        SceneLighting lighting = new SceneLighting();
        lighting.LocalLights.Add(new PointLight(new Vector3(1, 2, 3), Color4.White, 3f, float.PositiveInfinity));
        lighting.LocalLights.Add(new SpotLight(new Vector3(0, 4, 0), new Vector3(0, -2, 0), new Color4(1f, 0.5f, 0.25f), 2f, 10f, 0.2f, 0.4f) { CastsShadows = true });
        PbrFrameUniforms frame = PbrData.CreateFrame(new Camera(), lighting, 1f);
        PbrFrameUniforms untouched = frame;

        //Act
        PbrData.SetLocalLights(ref frame, lighting.LocalLights, new[] { 1, 0 }, ReadOnlySpan<int>.Empty, ReadOnlySpan<float>.Empty);

        //Assert - the spot: position + 1 / range, colour x intensity + spot flag, unit axis + cos(outer), cos(inner) + no shadow layer
        frame.Local.X.Should().Be(2f);
        frame.LocalLights[0].Should().Be(new Vector4(0, 4, 0, 0.1f));
        frame.LocalLights[1].Should().Be(new Vector4(2f, 1f, 0.5f, 1f));
        frame.LocalLights[2].Should().Be(new Vector4(0, -1, 0, MathF.Cos(0.4f)));
        frame.LocalLights[3].Should().Be(new Vector4(MathF.Cos(0.2f), -1f, 0f, 0f));

        // The point light: no end (inverse range 0), no spot flag, no shadow layer.
        frame.LocalLights[4].Should().Be(new Vector4(1, 2, 3, 0));
        frame.LocalLights[5].Should().Be(new Vector4(3, 3, 3, 0));
        frame.LocalLights[6].Should().Be(new Vector4(0, -1, 0, -1));
        frame.LocalLights[7].Should().Be(new Vector4(1, -1, 0, 0));

        // Without local lights the frame after the directional lights is as CreateFrame made it: "none".
        untouched.Local.Should().Be(Vector4.Zero);
        for (int index = 0; index < 64; index++) untouched.LocalLights[index].Should().Be(Vector4.Zero);
        Unsafe.ByteOffset(ref Unsafe.As<PbrFrameUniforms, byte>(ref frame), ref Unsafe.As<Vector4, byte>(ref frame.LocalLights[0])).Should().Be((nint)768);
    }

    [Fact]
    public void SetLocalLights_carries_a_casting_spot_s_shadow_layer_and_offset()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting();
        lighting.LocalLights.Add(new SpotLight(Vector3.Zero, -Vector3.UnitY, Color4.White, 1f, 5f, 0.2f, 0.4f));
        PbrFrameUniforms frame = default;

        //Act
        PbrData.SetLocalLights(ref frame, lighting.LocalLights, new[] { 0 }, new[] { 2 }, new[] { 0.015f });

        //Assert
        frame.LocalLights[3].Should().Be(new Vector4(MathF.Cos(0.2f), 2f, 0.015f, 0f));
    }

    [Fact]
    public void SetShadows_writes_the_sun_and_the_spotlights_with_their_settings()
    {
        //Arrange - the spot first, then the point light; the spot casts into layer 0
        SceneLighting lighting = new SceneLighting();
        SpotLight spot = new SpotLight(new Vector3(0, 4, 0), new Vector3(0, -2, 0), new Color4(1f, 0.5f, 0.25f), 2f, 10f, 0.2f, 0.4f) { CastsShadows = true };
        lighting.LocalLights.Add(new PointLight(new Vector3(1, 2, 3), Color4.White, 3f, float.PositiveInfinity));
        lighting.LocalLights.Add(spot);
        lighting.SunShadows = SunShadowSettings.Covering(new Vector3(-5f), new Vector3(5f));
        lighting.SunShadows.Softness = 16;
        lighting.SunShadows.Strength = 0.75f;
        PbrFrameUniforms frame = PbrData.CreateFrame(new Camera(), lighting, 1f);
        ShadowView spotView = Shadows.SpotShadowView(spot, 1000f, 1024);
        ShadowView sun = Shadows.SunShadowView(lighting.LightDirection, new Vector3(-5f), new Vector3(5f), 2048);

        //Act
        PbrData.SetLocalLights(ref frame, lighting.LocalLights, new[] { 1, 0 }, new[] { 0, -1 }, new[] { spotView.Texel * 1.5f, 0f });
        PbrData.SetShadows(ref frame, lighting, sun, new[] { spotView });

        //Assert - the spot's layer and offset, the point light without one
        frame.Local.X.Should().Be(2f);
        (frame.LocalLights[3].X, frame.LocalLights[3].Y).Should().Be((MathF.Cos(0.2f), 0f));
        MathF.Abs(frame.LocalLights[3].Z - (spotView.Texel * 1.5f)).Should().BeLessThan(1e-9f);
        frame.LocalLights[7].Y.Should().Be(-1f);

        // The shadows: the sun on (light 0 is the key light), its matrix and settings; the spot's matrix.
        frame.Local.Y.Should().Be(1f);
        MathF.Abs(frame.Local.Z - (sun.Texel * 1.5f)).Should().BeLessThan(1e-9f);
        (frame.SunMatrix == sun.ViewProjection).Should().BeTrue();
        (frame.SunShadow.X, frame.SunShadow.Y, frame.SunShadow.Z).Should().Be((0.75f, 4f, 1f / 2048f));
        (frame.SpotMatrices[0] == spotView.ViewProjection).Should().BeTrue();
        (frame.SpotShadow.X, frame.SpotShadow.Y, frame.SpotShadow.Z).Should().Be((1f, 3f, 1f / 1024f));
        PbrData.KeyLightShades(lighting).Should().BeTrue();
        lighting.LightIntensity = 0f;
        PbrData.KeyLightShades(lighting).Should().BeFalse("without the key light the sun's shadow has no light to darken");
    }

    [Fact]
    public void SetSunCascades_leaves_one_cascade_s_frame_as_the_single_map_wrote_it_and_more_carry_their_numbers()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting();
        Camera camera = new Camera { Position = new Vector3(3f, 2f, 40f), Target = Vector3.Zero };
        lighting.SunShadows = SunShadowSettings.Covering(new Vector3(-200f, -5f, -200f), new Vector3(200f, 30f, 200f));
        SunCascades one = Shadows.SunCascadesFor(lighting.SunShadows, lighting.LightDirection, camera, 1.5f);
        PbrFrameUniforms frame = PbrData.CreateFrame(camera, lighting, 1.5f);
        PbrData.SetShadows(ref frame, lighting, one.Views[0], ReadOnlySpan<ShadowView>.Empty);
        PbrFrameUniforms single = frame;

        //Act
        PbrData.SetSunCascades(ref frame, one);

        //Assert - one cascade: the single map's frame, byte for byte
        MemoryMarshal.AsBytes(new ReadOnlySpan<PbrFrameUniforms>(in frame)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<PbrFrameUniforms>(in single))).Should().BeTrue();
        (frame.Local.W, frame.SunView, frame.SunSplits).Should().Be((0f, Vector4.Zero, Vector4.Zero));
        frame.SunShadow.W.Should().Be(PbrData.SunDepthBias);

        //Act - four cascades: their count, axis, band, ends, biases, offsets and matrices
        lighting.SunShadows.WithCascades(4, 300f);
        SunCascades four = Shadows.SunCascadesFor(lighting.SunShadows, lighting.LightDirection, camera, 1.5f);
        frame = PbrData.CreateFrame(camera, lighting, 1.5f);
        PbrData.SetShadows(ref frame, lighting, four.Views[0], ReadOnlySpan<ShadowView>.Empty);
        PbrData.SetSunCascades(ref frame, four);

        //Assert
        frame.Local.W.Should().Be(4f);
        frame.SunView.Should().Be(new Vector4(four.Forward, 0.1f));
        frame.SunSplits.Should().Be(new Vector4(four.Splits[0], four.Splits[1], four.Splits[2], four.Splits[3]));
        frame.SunSplits.W.Should().Be(300f);
        (frame.SunMatrix == four.Views[0].ViewProjection).Should().BeTrue();
        for (int cascade = 1; cascade < 4; cascade++) (frame.SunCascadeMatrices[cascade - 1] == four.Views[cascade].ViewProjection).Should().BeTrue();
        float[] biases = { frame.SunBiases.X, frame.SunBiases.Y, frame.SunBiases.Z, frame.SunBiases.W };
        float[] offsets = { frame.SunOffsets.X, frame.SunOffsets.Y, frame.SunOffsets.Z, frame.SunOffsets.W };
        for (int cascade = 0; cascade < 4; cascade++)
        {
            biases[cascade].Should().Be(PbrData.SunDepthBias * four.TexelScales[cascade]);
            offsets[cascade].Should().Be(four.Views[cascade].Texel * 1.5f);
            (four.TexelScales[cascade] > 0f && four.TexelScales[cascade] <= 1f).Should().BeTrue();
        }

        (frame.SunShadow.W, frame.Local.Z).Should().Be((frame.SunBiases.X, frame.SunOffsets.X), "the first cascade's numbers where the single map's were");
        (frame.SunOffsets.X < frame.SunOffsets.Y && frame.SunBiases.X < frame.SunBiases.W).Should().BeTrue("the nearest cascade is the finest");
    }
}
