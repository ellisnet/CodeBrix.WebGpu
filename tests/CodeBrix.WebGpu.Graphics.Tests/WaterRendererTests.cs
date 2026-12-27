using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Graphics.Water;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The water renderer's CPU half (ported from the WebPlatform graphics crate's water/tests_surface.rs and
/// tests_shape_flow.rs): the uniform record against the WGSL struct, the packing of waves, look, switches, mask,
/// reflection environment, flow and the sun's cascades, and the cascade pick against the model shader's.
/// </summary>
public class WaterRendererTests
{
    private const int Width = 1280;
    private const int Height = 720;

    private static int Offset<TField>(ref WaterUniforms value, ref TField field) =>
        (int)Unsafe.ByteOffset(ref Unsafe.As<WaterUniforms, byte>(ref value), ref Unsafe.As<TField, byte>(ref field));

    private static byte[] Bytes(WaterUniforms u) => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref u, 1)).ToArray();

    private static WaterUniforms Pack(SceneLighting lighting, WaterSurface surface, double time, int? environment = null, int? reflection = null, float? mask = null, SunShadowNumbers? sun = null, Camera camera = null, TextureFormat format = TextureFormat.RGBA16Float, int width = Width, int height = Height) =>
        WaterRenderer.PackUniforms(camera ?? WaterMathTests.TestCamera(), lighting, environment, reflection, mask, surface, time, sun, format, width, height, out _);

    /// <summary>A surface with every older part in use (waves, caustics, sheen, detail), none of the new ones.</summary>
    private static WaterSurface BusySurface() => new WaterSurface
    {
        Center = new Vector3(1f, -0.5f, 2f),
        Size = new Vector2(14f, 6f),
        Rotation = 0.7f,
        Grid = 100,
        OpenWaves = OpenWaterWaves.FromWind(0.3f, 5f, 8, 2),
        Detail = new WaterDetail { Strength = 0.08f, Wavelength = 0.5f, Speed = 0.7f, Seed = 9 },
        Look = new WaterLook { Caustics = new WaterCaustics { Strength = 0.5f }, Sheen = new WaterSheen { Strength = 0.4f } },
    };

    [Fact]
    public void the_suns_group_binds_an_array_of_depth_layers()
    {
        //Act
        BindingLayoutEntry[] entries = WaterRenderer.SunLayoutEntries();

        //Assert - one layout for one map and for cascades; one map is an array of one layer, never a plain 2D depth texture
        entries.Should().HaveCount(2);
        entries[0].Should().Be(BindingLayoutEntry.Texture(0, ShaderStage.Fragment, TextureSampleType.Depth, TextureViewDimension.Dimension2DArray));
        entries[1].Should().Be(BindingLayoutEntry.Sampler(1, ShaderStage.Fragment, SamplerBindingType.Comparison));
    }

    [Fact]
    public unsafe void WaterUniforms_has_the_shaders_offsets()
    {
        //Arrange
        WaterUniforms u = default;
        string[] order = { "view_projection:", "inverse_view_projection:", "camera:", "viewport:", "key_direction:", "key_color:", "environment:", "ambient_sky:", "ambient_ground:", "ambient_up:", "surface:", "extent:", "field:", "field_extent:", "absorption:", "scattering:", "look:", "caustics:", "caustic_phase:", "detail_phase:", "detail_waves:", "sheen:", "sheen_phase:", "switches:", "counts:", "sun_matrix:", "sun_shadow:", "waves:", "local_lights:", "mask:", "reflection:", "flow:", "extra:", "sun_view:", "sun_splits:", "sun_biases:", "sun_offsets:", "sun_cascade_matrices:" };
        string wgsl = WaterShaders.Surface;
        int start = wgsl.IndexOf("struct Water {", StringComparison.Ordinal);
        string body = wgsl.Substring(start, wgsl.IndexOf("};", start, StringComparison.Ordinal) - start);
        string cascaded = WaterShaders.SurfaceCascaded;
        int other = cascaded.IndexOf("struct Water {", StringComparison.Ordinal);

        //Act
        int at = 0;
        bool inOrder = true;
        foreach (string name in order)
        {
            int found = body.IndexOf("    " + name, at, StringComparison.Ordinal);
            if (found < 0) inOrder = false;
            else at = found + name.Length;
        }

        //Assert
        sizeof(WaterUniforms).Should().Be(2544);
        WaterMath.UniformSize.Should().Be(2544);
        WaterMath.SlotSize.Should().Be(2560);
        Offset(ref u, ref u.InverseViewProjection).Should().Be(64);
        Offset(ref u, ref u.Camera).Should().Be(128);
        Offset(ref u, ref u.Surface).Should().Be(256);
        Offset(ref u, ref u.DetailPhase).Should().Be(400);
        Offset(ref u, ref u.DetailWaves).Should().Be(416);
        Offset(ref u, ref u.Switches).Should().Be(512);
        Offset(ref u, ref u.Counts).Should().Be(528);
        Offset(ref u, ref u.SunMatrix).Should().Be(544);
        Offset(ref u, ref u.SunShadow).Should().Be(608);
        Offset(ref u, ref u.Waves).Should().Be(624);
        Offset(ref u, ref u.LocalLights).Should().Be(1136);
        Offset(ref u, ref u.Mask).Should().Be(WaterMath.SurfacePart);
        Offset(ref u, ref u.Mask).Should().Be(2160);
        Offset(ref u, ref u.Reflection).Should().Be(2176);
        Offset(ref u, ref u.Flow).Should().Be(2192);
        Offset(ref u, ref u.Extra).Should().Be(2208);
        Offset(ref u, ref u.SunView).Should().Be(2224);
        Offset(ref u, ref u.SunSplits).Should().Be(2240);
        Offset(ref u, ref u.SunBiases).Should().Be(2256);
        Offset(ref u, ref u.SunOffsets).Should().Be(2272);
        Offset(ref u, ref u.SunCascadeMatrices).Should().Be(2288);
        cascaded.Substring(other, body.Length).Should().Be(body);
        inOrder.Should().BeTrue();
    }

    [Fact]
    public void PackUniforms_writes_the_open_water_waves_the_look_and_the_switches()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting { Exposure = 1.25f };
        lighting.LocalLights.Add(new PointLight(new Vector3(0f, 1f, -2f), Color4.White, 5f, 10f));
        OpenWaterWaves waves = OpenWaterWaves.FromWind(0.3f, 5f, 8, 2);
        WaterSurface surface = new WaterSurface { Grid = 128, OpenWaves = waves, Look = new WaterLook { Caustics = new WaterCaustics { Strength = 0.5f }, ScreenReflections = false } };

        //Act
        WaterUniforms u = WaterRenderer.PackUniforms(WaterMathTests.TestCamera(), lighting, 6, null, null, surface, 12.5, null, TextureFormat.RGBA16Float, 800, 400, out int lights);
        WaterUniforms u8 = WaterRenderer.PackUniforms(WaterMathTests.TestCamera(), lighting, null, null, null, surface, 0.0, null, TextureFormat.RGBA8Unorm, 800, 400, out _);
        GerstnerWaveRecord[] records = waves.GetRecords(12.5);

        //Assert
        lights.Should().Be(1);
        u.Counts.X.Should().Be(8u);
        u.Waves[0].Should().Be(records[0].Direction);
        u.Waves[15].Should().Be(records[7].Motion);
        u.Waves[16].Should().Be(Vector4.Zero);
        u.Camera.W.Should().Be(1.25f);
        u.Viewport.Should().Be(new Vector4(800f, 400f, 1f / 800f, 1f / 400f));
        u.Extent.Z.Should().Be(128f);
        u.Extent.W.Should().BeApproximately(10f / 128f, 1e-7f);
        u.Environment.Z.Should().Be(5f);
        u.Caustics.X.Should().Be(0.5f);
        u.Switches.Should().Be(new UInt4(0, 1, 0, 0));
        u.Counts.Z.Should().Be(0u);
        u.KeyDirection.W.Should().BeGreaterThan(0.5f);
        Matrix4x4 product = u.InverseViewProjection * u.ViewProjection;
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++) product[row, column].Should().BeApproximately(row == column ? 1f : 0f, 1e-4f);
        }

        u8.Switches.W.Should().Be(1u);
        u8.Environment.X.Should().Be(0f);
    }

    [Fact]
    public void a_surface_using_none_of_the_new_parts_packs_zeros_after_its_own_fields()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting { Exposure = 1.1f };
        lighting.LocalLights.Add(new PointLight(new Vector3(0f, 1f, -2f), Color4.White, 5f, 10f));

        //Act and Assert
        foreach (WaterSurface surface in new[] { new WaterSurface(), BusySurface() })
        {
            foreach ((int? environment, double time) in new[] { ((int?)null, 0.0), (7, 12.5), (null, (3600.0 * 9) + 0.3) })
            {
                WaterUniforms u = Pack(lighting, surface, time, environment);
                Bytes(u).Skip(WaterMath.SurfacePart).Should().OnlyContain(b => b == 0);
                Vector4[] waves = new Vector4[4];
                for (int i = 0; i < 4; i++) waves[i] = u.DetailWaves[i];
                u.DetailPhase.Should().Be(WaterMath.DetailPhases(waves, surface.Detail.Speed, time));
                (float drift, float band) = WaterMath.SheenPhases(time, surface.Look.Sheen.Drift);
                u.SheenPhase.Should().Be(new Vector4(drift, band, 0f, 0f));
                (float a, float b) = WaterMath.CausticPhases(time, surface.Look.Caustics.Speed);
                u.CausticPhase.Should().Be(new Vector4(a, b, 0f, 0f));
            }
        }
    }

    [Fact]
    public void each_new_part_writes_only_its_own_fields()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting();
        WaterSurface plain = BusySurface();
        byte[] before = Bytes(Pack(lighting, plain, 40.0));
        List<int> Differing(WaterUniforms after)
        {
            byte[] bytes = Bytes(after);
            return Enumerable.Range(0, bytes.Length).Where(i => bytes[i] != before[i]).ToList();
        }

        //Act
        WaterUniforms masked = Pack(lighting, plain, 40.0, mask: 0.2f);
        WaterUniforms reflected = Pack(lighting, plain, 40.0, reflection: 6);
        plain.Flow = new Vector2(0.8f, -0.3f);
        WaterUniforms flowing = Pack(lighting, plain, 40.0);
        plain.Flow = new Vector2(float.NaN, 1f);
        WaterUniforms broken = Pack(lighting, plain, 40.0);

        //Assert
        masked.Mask.Should().Be(new Vector4(1f, 0.2f, 0f, 0f));
        Differing(masked).Should().OnlyContain(i => i >= 2160 && i < 2176);
        reflected.Reflection.Should().Be(new Vector4(1f, lighting.EnvironmentIntensity, 5f, lighting.EnvironmentRotation));
        Differing(reflected).Should().OnlyContain(i => i >= 2176 && i < 2192);
        Differing(flowing).Should().OnlyContain(i => (i >= 400 && i < 416) || (i >= 500 && i < 504) || (i >= 392 && i < 400) || (i >= 2192 && i < 2208) || (i >= 2212 && i < 2220));
        (flowing.Flow.X, flowing.Flow.Y).Should().Be((0.8f, -0.3f));
        Differing(broken).Should().BeEmpty();
    }

    [Fact]
    public void EnvironmentLevels_binds_the_reflection_environment_in_place_of_the_ambients_and_none_changes_nothing()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting { Ambient = AmbientLighting.Hemisphere, EnvironmentIntensity = 0.8f, EnvironmentRotation = 1.25f };

        //Act
        WaterUniforms withReflection = Pack(lighting, new WaterSurface(), 0.0, null, 5);
        WaterUniforms without = Pack(lighting, new WaterSurface(), 0.0);

        //Assert
        WaterRenderer.EnvironmentLevels(null, null).Should().Be(((int?)null, (int?)null));
        WaterRenderer.EnvironmentLevels(7, null).Should().Be(((int?)7, (int?)null));
        WaterRenderer.EnvironmentLevels(null, 5).Should().Be(((int?)null, (int?)5));
        WaterRenderer.EnvironmentLevels(7, 5).Should().Be(((int?)5, (int?)5));
        withReflection.Environment.X.Should().Be(0f);
        withReflection.Reflection.Should().Be(new Vector4(1f, 0.8f, 4f, 1.25f));
        without.Reflection.Should().Be(Vector4.Zero);
    }

    /// <summary>A frame of the model renderer with <paramref name="count" /> sun cascades, its camera and its cascades' matrices.</summary>
    private static (PbrFrameUniforms Frame, Camera Camera, Matrix4x4[] Matrices) CascadedFrame(int count)
    {
        Camera camera = new Camera { Position = new Vector3(10f, 3f, 20f), Target = new Vector3(30f, 0f, -10f), FarPlane = 4000f };
        SceneLighting lighting = new SceneLighting { SunShadows = SunShadowSettings.Covering(new Vector3(-1000f, -10f, -1000f), new Vector3(1000f, 100f, 1000f)) };
        if (count > 1) lighting.SunShadows.WithCascades(count, 600f);
        SunCascades cascades = Shadows.SunCascadesFor(lighting.SunShadows, lighting.LightDirection, camera, 1.5f);
        PbrFrameUniforms frame = PbrData.CreateFrame(camera, lighting, 1.5f);
        PbrData.SetShadows(ref frame, lighting, cascades.Views[0], ReadOnlySpan<ShadowView>.Empty);
        PbrData.SetSunCascades(ref frame, cascades);
        Matrix4x4[] matrices = Enumerable.Range(0, cascades.Count).Select(i => cascades.Views[i].ViewProjection).ToArray();
        return (frame, camera, matrices);
    }

    [Fact]
    public void one_cascade_packs_the_single_map_and_more_pack_every_cascade()
    {
        //Arrange
        SceneLighting lighting = new SceneLighting();
        (PbrFrameUniforms frame1, Camera camera1, Matrix4x4[] matrices1) = CascadedFrame(1);
        PbrData.SunShadowNumbers(frame1, out SunShadowNumbers single).Should().BeTrue();

        //Act
        WaterUniforms u = Pack(lighting, new WaterSurface(), 0.0, sun: single, camera: camera1);

        //Assert - one cascade: the new fields stay zero
        single.Cascades.Should().BeNull();
        Bytes(u).Skip(WaterMath.SurfacePart).Should().OnlyContain(b => b == 0);
        u.SunMatrix.Should().Be(matrices1[0]);
        u.SunShadow.Should().Be(new Vector4(single.Strength, single.Texel, single.DepthBias, single.NormalOffset));
        u.Counts.Z.Should().Be((uint)single.Softness);
        foreach (int count in new[] { 2, 3, 4 })
        {
            (PbrFrameUniforms frame, Camera camera, Matrix4x4[] matrices) = CascadedFrame(count);
            PbrData.SunShadowNumbers(frame, out SunShadowNumbers numbers);
            WaterUniforms c = Pack(lighting, new WaterSurface(), 0.0, sun: numbers, camera: camera);
            c.Extra.X.Should().Be((uint)count);
            c.SunMatrix.Should().Be(matrices[count - 1]);
            c.SunView.Should().Be(frame.SunView);
            c.SunSplits.Should().Be(frame.SunSplits);
            c.SunBiases.Should().Be(frame.SunBiases);
            c.SunOffsets.Should().Be(frame.SunOffsets);
            for (int i = 0; i < matrices.Length; i++) c.SunCascadeMatrices[i].Should().Be(matrices[i]);
            WaterSurface unshadowed = new WaterSurface { Look = new WaterLook { ReceivesShadows = false } };
            WaterUniforms none = Pack(lighting, unshadowed, 0.0, sun: numbers, camera: camera);
            (none.Extra.X, none.Counts.Z).Should().Be((0u, 0u));
        }
    }

    [Fact]
    public void the_waters_cascade_pick_is_the_model_shaders()
    {
        //Arrange - the WGSL: the same function text but for the uniform's name
        static string Function(string source, string name)
        {
            int start = source.IndexOf("fn " + name + "(", StringComparison.Ordinal);
            int end = source.IndexOf("\n}\n", start, StringComparison.Ordinal) + 3;
            return source.Substring(start, end - start);
        }

        string water = Function(WaterShaders.SurfaceCascaded, "cascade_pick");
        string model = Function(PbrBodyShader.Body, "cascade_pick");

        //Act and Assert
        water.Replace("water.", "frame.", StringComparison.Ordinal).Should().Be(model);
        foreach (int count in new[] { 2, 3, 4 })
        {
            (PbrFrameUniforms frame, Camera camera, Matrix4x4[] _) = CascadedFrame(count);
            PbrData.SunShadowNumbers(frame, out SunShadowNumbers numbers);
            WaterUniforms u = Pack(new SceneLighting(), new WaterSurface(), 0.0, sun: numbers, camera: camera);
            Vector3 modelView = new Vector3(frame.SunView.X, frame.SunView.Y, frame.SunView.Z);
            Vector3 waterView = new Vector3(u.SunView.X, u.SunView.Y, u.SunView.Z);
            float[] modelSplits = { frame.SunSplits.X, frame.SunSplits.Y, frame.SunSplits.Z, frame.SunSplits.W };
            float[] waterSplits = { u.SunSplits.X, u.SunSplits.Y, u.SunSplits.Z, u.SunSplits.W };
            for (int i = 0; i < 400; i++)
            {
                Vector3 world = camera.Position + (camera.Forward * (i * 1.7f)) + new Vector3(3f, -1f, 2f);
                float modelDepth = Vector3.Dot(world - new Vector3(frame.CameraPosition.X, frame.CameraPosition.Y, frame.CameraPosition.Z), modelView);
                float waterDepth = Vector3.Dot(world - new Vector3(u.Camera.X, u.Camera.Y, u.Camera.Z), waterView);
                waterDepth.Should().Be(modelDepth);
                (int Index, float Weight)? modelPick = Shadows.CascadePick(modelDepth, modelSplits, (int)frame.Local.W, frame.SunView.W);
                (int Index, float Weight)? waterPick = Shadows.CascadePick(waterDepth, waterSplits, (int)u.Extra.X, u.SunView.W);
                waterPick.Should().Be(modelPick);
                if (waterPick.HasValue)
                {
                    int cascade = waterPick.Value.Index;
                    Matrix4x4 modelMatrix = cascade == 0 ? frame.SunMatrix : frame.SunCascadeMatrices[cascade - 1];
                    u.SunCascadeMatrices[cascade].Should().Be(modelMatrix);
                    WaterMath.Lane(u.SunBiases, cascade).Should().Be(WaterMath.Lane(frame.SunBiases, cascade));
                    WaterMath.Lane(u.SunOffsets, cascade).Should().Be(WaterMath.Lane(frame.SunOffsets, cascade));
                }
            }
        }
    }

    [Fact]
    public void the_water_pipelines_are_kept_per_target_formats()
    {
        //Arrange
        HashSet<TargetFormats> keys = new HashSet<TargetFormats>();

        //Act
        foreach (int count in Multisampling.SampleCounts)
        {
            keys.Add(new TargetFormats(TextureFormat.RGBA16Float, TextureFormat.Depth32Float, count));
            keys.Add(new TargetFormats(TextureFormat.RGBA8Unorm, TextureFormat.Depth32Float, count));
        }

        //Assert
        keys.Should().HaveCount(4);
    }
}
