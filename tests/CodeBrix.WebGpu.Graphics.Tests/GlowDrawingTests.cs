using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Effects;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The drawing the glow layer and the particle system share (ported from the crate's glow_drawing.rs): the falloff, the
/// pulse, the blends, the pipeline keys, the vertex entry points and their streams, the uniform record, the lit terms, the
/// near fade and the stretch - the shader's arithmetic on the CPU.
/// </summary>
public class GlowDrawingTests
{
    private static GlowGlobals GlobalsOf(Camera camera, GlowLook look) => GlowDrawing.Globals(camera.ViewMatrix, camera.GetProjectionMatrix(1.5f), 2.5f, false, look);

    private static GlowLook Plain => GlowLook.Plain(GlowBlend.Additive, null);

    [Fact]
    public void Falloff_is_round_brightest_at_the_centre_and_smoothly_zero_at_the_edge()
    {
        //Arrange
        float previous = 1f;

        //Act / Assert
        GlowDrawing.Falloff(0f).Should().Be(1f);
        GlowDrawing.Falloff(1f).Should().Be(0f);
        GlowDrawing.Falloff(1.5f).Should().Be(0f);
        MathF.Abs(GlowDrawing.Falloff(0.5f) - 0.421875f).Should().BeLessThan(1e-6f);
        for (int step = 1; step <= 100; step++)
        {
            float value = GlowDrawing.Falloff(step / 100f);
            value.Should().BeLessThanOrEqualTo(previous);
            previous = value;
        }

        GlowDrawing.Falloff(0.99f).Should().BeLessThan(1e-5f);
    }

    [Fact]
    public void PulseFactor_dips_by_its_depth_once_per_cycle()
    {
        //Act / Assert
        MathF.Abs(GlowDrawing.PulseFactor(2f, 0.6f, 0f, 0f) - 1f).Should().BeLessThan(1e-6f);
        MathF.Abs(GlowDrawing.PulseFactor(2f, 0.6f, 0f, 0.25f) - 0.4f).Should().BeLessThan(1e-5f);
        MathF.Abs(GlowDrawing.PulseFactor(2f, 0.6f, 0f, 0.5f) - 1f).Should().BeLessThan(1e-5f);
        MathF.Abs(GlowDrawing.PulseFactor(1f, 1f, 0.5f, 0f)).Should().BeLessThan(1e-6f);
        GlowDrawing.PulseFactor(3f, 0f, 0.2f, 7.3f).Should().Be(1f);
        MathF.Abs(GlowDrawing.PulseFactor(1f, 5f, 0.5f, 0f)).Should().BeLessThan(1e-6f);
    }

    [Fact]
    public void BlendStateOf_adds_colour_and_keeps_the_targets_alpha()
    {
        //Act
        BlendState additive = GlowDrawing.BlendStateOf(GlowBlend.Additive);
        BlendState transparent = GlowDrawing.BlendStateOf(GlowBlend.Transparent);

        //Assert
        (additive.Color.SrcFactor, additive.Color.DstFactor).Should().Be((BlendFactor.One, BlendFactor.One));
        (additive.Alpha.SrcFactor, additive.Alpha.DstFactor).Should().Be((BlendFactor.Zero, BlendFactor.One));
        (transparent.Color.SrcFactor, transparent.Color.DstFactor, transparent.Alpha.SrcFactor, transparent.Alpha.DstFactor).Should().Be((BlendFactor.One, BlendFactor.OneMinusSrcAlpha, BlendFactor.One, BlendFactor.OneMinusSrcAlpha));
        default(GlowBlend).Should().Be(GlowBlend.Additive);
    }

    [Fact]
    public void glow_and_particle_pipelines_are_kept_per_sample_count()
    {
        //Arrange
        static (TargetFormats, GlowBlend, GlowVertex) Key(int samples) => (new TargetFormats(TextureFormat.RGBA16Float, TextureFormat.Depth32Float, samples), GlowBlend.Additive, GlowVertex.Facing);

        //Act
        HashSet<(TargetFormats, GlowBlend, GlowVertex)> keys = Multisampling.SampleCounts.Select(Key).ToHashSet();

        //Assert
        Key(1).Should().NotBe(Key(4));
        keys.Count.Should().Be(2);
    }

    [Fact]
    public void the_vertex_entry_point_is_chosen_by_the_axes_stream_and_the_lighting()
    {
        //Act
        VertexLayout[] facing = GlowDrawing.Layouts(GlowVertex.Facing);
        VertexLayout[] oriented = GlowDrawing.Layouts(GlowVertex.Oriented);

        //Assert
        GlowDrawing.Select(false, false).Should().Be(GlowVertex.Facing);
        GlowDrawing.Select(false, true).Should().Be(GlowVertex.Lit);
        GlowDrawing.Select(true, false).Should().Be(GlowVertex.Oriented);
        GlowDrawing.Select(true, true).Should().Be(GlowVertex.Oriented);
        new[] { GlowVertex.Facing, GlowVertex.Lit, GlowVertex.Oriented }.Select(GlowDrawing.EntryPoint).Should().Equal("vs_main", "vs_lit", "vs_oriented");
        foreach (GlowVertex vertex in new[] { GlowVertex.Facing, GlowVertex.Lit, GlowVertex.Oriented }) EffectShaders.Glow.Should().Contain("fn " + GlowDrawing.EntryPoint(vertex) + "(");
        facing.Length.Should().Be(1);
        facing[0].ArrayStride.Should().Be((uint)GlowInstance.Size);
        facing[0].NextLocation.Should().Be(3);
        facing[0].Elements.Count.Should().Be(3);
        oriented.Length.Should().Be(2);
        oriented[1].ArrayStride.Should().Be(24u);
        oriented[1].StepMode.Should().Be(VertexStepMode.Instance);
        oriented[1].Elements.Select(e => (e.Location, e.Offset)).Should().Equal((3, 0u), (4, 12u));
        Marshal.OffsetOf<GlowAxes>("<Up>k__BackingField").ToInt32().Should().Be(12);
        Marshal.SizeOf<GlowAxes>().Should().Be(GlowAxes.Size);
        Marshal.SizeOf<GlowInstance>().Should().Be(GlowInstance.Size);
    }

    [Fact]
    public void the_globals_record_matches_the_shaders_struct()
    {
        //Arrange
        string wgsl = EffectShaders.Glow;
        string[] order = { "view:", "projection:", "params:", "effects:", "ambient_sky:", "ambient_ground:", "ambient_up:", "light_direction:", "light_color:" };
        int start = wgsl.IndexOf("struct Globals {", StringComparison.Ordinal);
        string body = wgsl.Substring(start, wgsl.IndexOf("};", start, StringComparison.Ordinal) - start);
        int at = 0;

        //Act / Assert
        Marshal.SizeOf<GlowGlobals>().Should().Be(GlowGlobals.Size);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.Params)).ToInt32().Should().Be(128);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.Effects)).ToInt32().Should().Be(144);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.AmbientSky)).ToInt32().Should().Be(160);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.AmbientGround)).ToInt32().Should().Be(176);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.AmbientUp)).ToInt32().Should().Be(192);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.LightDirection)).ToInt32().Should().Be(208);
        Marshal.OffsetOf<GlowGlobals>(nameof(GlowGlobals.LightColor)).ToInt32().Should().Be(224);
        foreach (string name in order)
        {
            int found = body.IndexOf("    " + name, at, StringComparison.Ordinal);
            found.Should().BeGreaterThanOrEqualTo(0, name + " in order");
            at = found + name.Length;
        }
    }

    [Fact]
    public void Globals_of_a_plain_draw_packs_what_it_always_has_and_nothing_else()
    {
        //Arrange
        Camera camera = new Camera();
        GlowLook particles = GlowLook.Plain(GlowBlend.Transparent, null) with { Particles = true, NearFade = new Vector2(0.5f, 2f), Stretch = new Vector2(0.05f, 4f) };

        //Act
        GlowGlobals globals = GlobalsOf(camera, Plain);
        GlowGlobals encoded = GlowDrawing.Globals(Matrix4x4.Identity, Matrix4x4.Identity, 0f, true, particles);

        //Assert
        globals.View.Should().Be(camera.ViewMatrix);
        globals.Params.Should().Be(new Vector4(2.5f, 0f, 0f, 0f));
        foreach (Vector4 value in new[] { globals.Effects, globals.AmbientSky, globals.AmbientGround, globals.AmbientUp, globals.LightDirection, globals.LightColor }) value.Should().Be(Vector4.Zero);
        encoded.Params.Should().Be(new Vector4(0f, 1f, 0f, 1f));
        encoded.Effects.Should().Be(new Vector4(0.5f, 2f, 0.05f, 4f));
    }

    [Fact]
    public void Globals_follow_the_scene_lighting_in_view_space()
    {
        //Arrange - the default camera looks down -Z from (0, 0, 5): its view turns nothing
        Camera camera = new Camera();
        SceneLighting lighting = new SceneLighting { LightDirection = new Vector3(0f, -2f, 0f), LightColor = new Color4(1f, 0.5f, 0.25f), LightIntensity = 2f, AmbientColor = new Color4(0.2f, 0.3f, 0.4f), AmbientGroundColor = new Color4(0.1f, 0f, 0f) };
        GlowGlobals Lit(SceneLighting l, Camera c = null) => GlobalsOf(c ?? camera, Plain with { Lighting = l, Particles = true });
        Camera side = new Camera { Position = Vector3.Zero, Target = Vector3.UnitX };

        //Act
        GlowGlobals globals = Lit(lighting);
        GlowGlobals exposed = Lit(new SceneLighting { LightDirection = lighting.LightDirection, LightColor = lighting.LightColor, LightIntensity = 2f, Exposure = 1.5f });

        //Assert
        (globals.LightDirection - new Vector4(0f, -1f, 0f, 0f)).Length().Should().BeLessThan(1e-6f);
        globals.LightColor.Should().Be(new Vector4(2f, 1f, 0.5f, 1f));
        exposed.LightColor.Should().Be(new Vector4(2f, 1f, 0.5f, 1.5f));
        lighting.Ambient.Should().Be(AmbientLighting.Environment);
        globals.AmbientSky.Should().Be(new Vector4(0.2f, 0.3f, 0.4f, 0f));
        globals.AmbientGround.Should().Be(globals.AmbientSky);
        lighting.Ambient = AmbientLighting.Hemisphere;
        globals = Lit(lighting);
        globals.AmbientGround.Should().Be(new Vector4(0.1f, 0f, 0f, 0f));
        (globals.AmbientUp - new Vector4(0f, 1f, 0f, 0f)).Length().Should().BeLessThan(1e-6f);
        lighting.LightDirection = Vector3.Zero;
        (Lit(lighting, side).LightDirection - new Vector4(0f, -1f, 0f, 0f)).Length().Should().BeLessThan(1e-6f);
        lighting.LightDirection = Vector3.UnitX;
        (Lit(lighting, side).LightDirection - new Vector4(0f, 0f, -1f, 0f)).Length().Should().BeLessThan(1e-6f);
    }

    [Fact]
    public void LightingAt_gives_a_lit_particle_the_ambient_and_a_half_lambert_key_light()
    {
        //Arrange
        Camera camera = new Camera();
        SceneLighting Light(Vector3 direction, float exposure = 1f) => new SceneLighting { LightDirection = direction, LightColor = Color4.White, LightIntensity = 1f, AmbientColor = new Color4(0.25f, 0.25f, 0.25f), Exposure = exposure };
        GlowGlobals Of(SceneLighting l, Camera c = null) => GlobalsOf(c ?? camera, Plain with { Lighting = l });
        Vector3 ahead = new Vector3(0f, 0f, -5f);
        GlowGlobals side = Of(Light(Vector3.UnitX));
        Camera orthographic = new Camera { Projection = ProjectionKind.Orthographic };
        SceneLighting hemisphere = new SceneLighting { Ambient = AmbientLighting.Hemisphere, AmbientColor = Color4.White, AmbientGroundColor = Color4.Black, LightIntensity = 0f, LightDirection = -Vector3.UnitZ };

        //Act / Assert
        (GlowDrawing.LightingAt(ahead, Of(Light(-Vector3.UnitZ))) - new Vector3(1.25f)).Length().Should().BeLessThan(1e-5f);
        (GlowDrawing.LightingAt(ahead, Of(Light(Vector3.UnitZ))) - new Vector3(0.25f)).Length().Should().BeLessThan(1e-5f);
        (GlowDrawing.LightingAt(ahead, side) - new Vector3(0.5f)).Length().Should().BeLessThan(1e-5f);
        GlowDrawing.LightingAt(new Vector3(3f, 0f, -4f), side).X.Should().BeGreaterThan(0.6f);
        GlowDrawing.LightingAt(new Vector3(-3f, 0f, -4f), side).X.Should().BeLessThan(0.4f);
        (GlowDrawing.LightingAt(new Vector3(3f, 0f, -4f), Of(Light(Vector3.UnitX), orthographic)) - new Vector3(0.5f)).Length().Should().BeLessThan(1e-5f);
        (GlowDrawing.LightingAt(ahead, Of(Light(-Vector3.UnitZ, 2f))) - new Vector3(2.5f)).Length().Should().BeLessThan(1e-5f);
        GlowDrawing.LightingAt(ahead, Of(Light(-Vector3.UnitZ, 0f))).Should().Be(Vector3.Zero);
        (GlowDrawing.LightingAt(ahead, Of(hemisphere)) - new Vector3(0.5f)).Length().Should().BeLessThan(1e-5f);
        GlowDrawing.LightingAt(new Vector3(0f, -4f, -3f), Of(hemisphere)).X.Should().BeGreaterThan(0.8f);
    }

    [Fact]
    public void NearFade_is_off_by_default_and_fades_a_glow_the_camera_comes_close_to()
    {
        //Arrange
        Vector4 pulse = new Vector4(3f, 2f, 0.6f, 0f);
        Vector3 near = new Vector3(0f, 0f, -0.5f);
        GlowGlobals off = GlobalsOf(new Camera(), Plain);
        GlowGlobals on = off;
        on.Effects = new Vector4(0.5f, 2f, 0f, 0f);
        GlowGlobals particles = off;
        particles.Params = new Vector4(2.5f, 0f, 0f, 1f);

        //Act / Assert
        GlowDrawing.NearFade(0f, 0.5f, 2f).Should().Be(0f);
        GlowDrawing.NearFade(0.5f, 0.5f, 2f).Should().Be(0f);
        GlowDrawing.NearFade(1.25f, 0.5f, 2f).Should().Be(0.5f);
        GlowDrawing.NearFade(2f, 0.5f, 2f).Should().Be(1f);
        GlowDrawing.NearFade(9f, 0.5f, 2f).Should().Be(1f);
        GlowDrawing.StrengthOf(pulse, near, 1f, off).Should().Be(3f * GlowDrawing.PulseFactor(2f, 0.6f, 0f, 2.5f));
        GlowDrawing.StrengthOf(pulse, near, 1f, on).Should().Be(0f);
        MathF.Abs(GlowDrawing.StrengthOf(new Vector4(1f, 0f, 0f, 0f), new Vector3(0f, 0f, -0.125f), 0.1f, on) - 0.5f).Should().BeLessThan(1e-5f);
        GlowDrawing.StrengthOf(pulse, new Vector3(0f, 0f, -20f), 1f, on).Should().Be(GlowDrawing.StrengthOf(pulse, near, 1f, off));
        GlowDrawing.StrengthOf(new Vector4(1f, 4f, 0.3f, 0.7f), near, 1f, particles).Should().Be(1f);
        GlowDrawing.StrengthOf(new Vector4(1f, 0f, 0f, 0f), near, 1f, off).Should().Be(1f);
    }

    [Fact]
    public void FacingOffset_lengthens_a_particle_along_its_motion_on_the_screen()
    {
        //Arrange
        Camera camera = new Camera();
        GlowGlobals off = GlobalsOf(camera, Plain with { Particles = true });
        GlowGlobals on = off;
        on.Effects = new Vector4(0f, 0f, 0.05f, 4f);
        GlowGlobals flat = GlobalsOf(new Camera { Projection = ProjectionKind.Orthographic }, Plain with { Particles = true });
        flat.Effects = on.Effects;
        Vector2 corner = new Vector2(1f, -1f);
        Vector3 at = new Vector3(0f, 0f, -5f);
        Vector3 aside = new Vector3(1f, 0f, -5f);

        //Act / Assert
        GlowDrawing.FacingOffset(corner, at, 0.2f, new Vector3(5f, 0f, 0f), off).Should().Be(corner * 0.1f);
        GlowDrawing.FacingOffset(corner, at, 0.2f, Vector3.Zero, on).Should().Be(corner * 0.1f);
        (GlowDrawing.FacingOffset(Vector2.UnitX, at, 0.2f, new Vector3(2f, 0f, 0f), on) - new Vector2(0.15f, 0f)).Length().Should().BeLessThan(1e-6f);
        (GlowDrawing.FacingOffset(Vector2.UnitY, at, 0.2f, new Vector3(2f, 0f, 0f), on) - new Vector2(0f, 0.1f)).Length().Should().BeLessThan(1e-6f);
        (GlowDrawing.FacingOffset(Vector2.UnitX, at, 0.2f, new Vector3(0f, 2f, 0f), on) - new Vector2(0f, 0.15f)).Length().Should().BeLessThan(1e-6f);
        MathF.Abs(GlowDrawing.FacingOffset(Vector2.UnitX, at, 0.2f, new Vector3(1000f, 0f, 0f), on).Length() - 0.4f).Should().BeLessThan(1e-5f);
        GlowDrawing.FacingOffset(corner, at, 0.2f, new Vector3(0f, 0f, 3f), on).Should().Be(corner * 0.1f);
        (GlowDrawing.FacingOffset(Vector2.UnitX, aside, 0.2f, new Vector3(0f, 0f, 5f), on) - new Vector2(0.125f, 0f)).Length().Should().BeLessThan(1e-5f);
        GlowDrawing.FacingOffset(Vector2.UnitX, aside, 0.2f, new Vector3(0f, 0f, 5f), flat).Should().Be(new Vector2(0.1f, 0f));
    }
}
