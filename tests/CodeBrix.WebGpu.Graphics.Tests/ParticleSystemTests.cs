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
/// The GPU particle system: options, emitter placement, the step shader's records, one and several emitters' steps and
/// the stretch's terms (ported from the crate's particle_system.rs); on the GPU, the same particles for a seed (and the
/// CPU twin's), emitting and expiring, bursts and reset, one update per frame, several emitters, and drawing plain, lit and stretched at 1 and 4
/// samples.
/// </summary>
public class ParticleSystemTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public ParticleSystemTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    private static void AssertStructOrder(string wgsl, string header, params string[] order)
    {
        int start = wgsl.IndexOf(header, StringComparison.Ordinal);
        string body = wgsl.Substring(start, wgsl.IndexOf("};", start, StringComparison.Ordinal) - start);
        int at = 0;
        foreach (string name in order)
        {
            int found = body.IndexOf("    " + name, at, StringComparison.Ordinal);
            found.Should().BeGreaterThanOrEqualTo(0, name + " in order");
            at = found + name.Length;
        }
    }

    [Fact]
    public void the_options_have_defaults_and_the_capacity_is_checked()
    {
        //Arrange
        ParticleSystemOptions options = new ParticleSystemOptions();
        Action none = () => ParticleSystem.CheckCapacity(0);
        Action tooMany = () => ParticleSystem.CheckCapacity((1 << 20) + 1);

        //Act / Assert
        (options.Capacity, options.Seed, options.MaxStep, options.Blend).Should().Be((1024, 1u, 0.1f, GlowBlend.Additive));
        ParticleSystem.CheckCapacity(1);
        ParticleSystem.CheckCapacity(1 << 20);
        none.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*1 to 1048576*");
        tooMany.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Place_makes_an_emitter_follow_a_transform()
    {
        //Arrange
        ParticleEmitter emitter = new ParticleEmitter();

        //Act
        emitter.Place(Matrix4x4.CreateRotationZ(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(1f, 2f, 3f));

        //Assert
        emitter.Position.Should().Be(new Vector3(1f, 2f, 3f));
        (emitter.Direction - Vector3.UnitX).Length().Should().BeLessThan(1e-5f);
        emitter.Direction = Vector3.Zero;
        emitter.Axis.Should().Be(Vector3.UnitY);
    }

    [Fact]
    public void Create_packs_an_emitter_into_the_step_shaders_emitter_record()
    {
        //Arrange
        ParticleEmitter emitter = new ParticleEmitter { Shape = EmitterShape.Cone(-1f, 0.4f), Position = new Vector3(1f, 2f, 3f), Direction = new Vector3(0f, 0f, 2f), Spread = 0.9f, Rate = 10f, SpeedMin = 2f, SpeedMax = 1f, LifetimeMin = 0f, LifetimeMax = 3f };

        //Act
        EmitterRecord record = EmitterRecord.Create(emitter, new Vector3(0f, 2f, 3f), 5, 7);
        EmitterRecord still = EmitterRecord.Create(new ParticleEmitter { Shape = EmitterShape.Box(new Vector3(1f, -1f, 2f)) }, null, 0, 1);

        //Assert
        record.Center.Should().Be(new Vector4(1f, 2f, 3f, 3f));
        record.Previous.Should().Be(new Vector4(0f, 2f, 3f, 0f));
        record.Direction.Should().Be(new Vector4(0f, 0f, 1f, 0.4f));
        record.Shape.Should().Be(Vector4.Zero);
        record.SpeedLife.Should().Be(new Vector4(2f, 2f, 1e-3f, 3f));
        record.Spawn.Should().Be(new UInt4(5, 7, 0, 0));
        still.Previous.Should().Be(Vector4.Zero);
        (still.Center.W, still.Shape).Should().Be((2f, new Vector4(1f, 0f, 2f, 0f)));
        EmitterRecord.Create(new ParticleEmitter { Shape = EmitterShape.Sphere(0.5f) }, null, 0, 1).Shape.Should().Be(new Vector4(0.5f, 0f, 0f, 0f));
        EmitterRecord.Create(new ParticleEmitter(), null, 0, 1).Direction.W.Should().Be(0.3f);
        Marshal.SizeOf<EmitterRecord>().Should().Be(EmitterRecord.Size);
        (Marshal.OffsetOf<EmitterRecord>(nameof(EmitterRecord.SpeedLife)).ToInt32(), Marshal.OffsetOf<EmitterRecord>(nameof(EmitterRecord.Spawn)).ToInt32()).Should().Be((64, 80));
        AssertStructOrder(EffectShaders.Particles, "struct Emitter {", "center:", "previous:", "direction:", "shape:", "speed_life:", "spawn:");
    }

    [Fact]
    public void Params_pack_the_shared_settings_into_the_step_shaders_uniforms()
    {
        //Arrange
        ParticleSettings settings = new ParticleSettings { Acceleration = new Vector3(0f, -9.81f, 0f), Drag = -1f, SizeAtBirth = 0.3f, SizeAtDeath = -0.1f, FadeOut = 2f, Intensity = 3f, OpacityAtBirth = 1.5f };

        //Act
        ParticleParams parameters = ParticleSystem.Params(settings, 0.016f, new UInt4(10, 20, 30, 7), new UInt4(1024, 3, 0, 0));

        //Assert
        parameters.Forces.Should().Be(new Vector4(0f, -9.81f, 0f, 0f));
        parameters.SizeTerms.Should().Be(new Vector4(0.3f, 0f, 1f, 3f));
        parameters.Birth.W.Should().Be(1f);
        parameters.Step.Should().Be(new Vector4(0.016f, 0f, 0f, 0f));
        (parameters.Spawn, parameters.Counts).Should().Be((new UInt4(10, 20, 30, 7), new UInt4(1024, 3, 0, 0)));
        Marshal.SizeOf<ParticleParams>().Should().Be(ParticleParams.Size);
        (Marshal.OffsetOf<ParticleParams>(nameof(ParticleParams.Spawn)).ToInt32(), Marshal.OffsetOf<ParticleParams>(nameof(ParticleParams.Counts)).ToInt32()).Should().Be((80, 96));
        AssertStructOrder(EffectShaders.Particles, "struct Params {", "forces:", "size:", "birth:", "death:", "step:", "spawn:", "counts:");
    }

    [Fact]
    public void PlanStep_of_one_emitter_steps_exactly_as_a_system_always_has()
    {
        //Arrange
        ParticleEmitter emitter = new ParticleEmitter { Rate = 30f };
        List<EmitterState> states = new List<EmitterState> { new EmitterState() };
        double carried = 0;
        Vector3? previous = null;

        for (int step = 0; step < 20; step++)
        {
            //Act
            emitter.Position = new Vector3(step * 0.1f, 0f, 0f);
            uint burst = step == 5 ? 7u : 0u;
            states[0].PendingBurst += burst;
            (uint count, double rest, _) = ParticleMath.SpawnCount(carried, emitter.Rate, 1f / 60f, burst, 64);
            carried = rest;
            (List<SpawnRange> ranges, List<EmitterRecord> records) = ParticleSystem.PlanStep(new[] { emitter }, states, 1f / 60f, 64);

            //Assert
            if (count == 0)
            {
                (ranges.Count == 0 && records.Count == 0).Should().BeTrue();
            }
            else
            {
                ranges.Should().Equal(new SpawnRange(0, 0, count));
                records.Should().Equal(EmitterRecord.Create(emitter, previous, 0, count));
            }

            states[0].Carried.Should().Be(carried);
            previous = emitter.Position;
            states[0].PreviousPosition.Should().Be(previous);
        }
    }

    [Fact]
    public void PlanStep_keeps_each_emitters_own_fractions_bursts_and_trails()
    {
        //Arrange
        ParticleEmitter a = new ParticleEmitter { Rate = 30f, Position = Vector3.UnitX, LifetimeMax = 3f };
        ParticleEmitter b = new ParticleEmitter { Rate = 90f, Position = Vector3.UnitY };
        ParticleEmitter quiet = new ParticleEmitter { Rate = 0f, Position = Vector3.UnitZ };
        List<EmitterState> states = new List<EmitterState> { new EmitterState(), new EmitterState(), new EmitterState { PendingBurst = 4 } };

        //Act
        (List<SpawnRange> ranges, List<EmitterRecord> records) = ParticleSystem.PlanStep(new[] { a, b, quiet }, states, 1f / 60f, 100);

        //Assert
        ranges.Should().Equal(new SpawnRange(1, 0, 1), new SpawnRange(2, 1, 4));
        (Math.Abs(states[0].Carried - 0.5) < 1e-6 && Math.Abs(states[1].Carried - 0.5) < 1e-6).Should().BeTrue();
        states[2].PendingBurst.Should().Be(0u);
        (records[0].Center.Y, records[0].Spawn).Should().Be((1f, new UInt4(0, 1, 0, 0)));
        (records[1].Center.Z, records[1].Spawn).Should().Be((1f, new UInt4(1, 4, 0, 0)));
        ParticleSystem.SpawnBatches(new[] { a, b, quiet }, ranges).Should().Equal((1u, 2f), (4u, 2f));

        //Act - moved: each trail starts where that emitter was
        b.Position = new Vector3(0f, 5f, 0f);
        (ranges, records) = ParticleSystem.PlanStep(new[] { a, b, quiet }, states, 1f / 60f, 100);

        //Assert
        ranges.Should().Equal(new SpawnRange(0, 0, 1), new SpawnRange(1, 1, 2));
        records[0].Previous.Should().Be(new Vector4(1f, 0f, 0f, 0f));
        (records[1].Previous, records[1].Center).Should().Be((new Vector4(0f, 1f, 0f, 0f), new Vector4(0f, 5f, 0f, 0f)));
        ParticleSystem.SpawnBatches(new[] { a, b, quiet }, ranges).Should().Equal((1u, 3f), (2u, 2f));
        (_, records) = ParticleSystem.PlanStep(new[] { b }, new List<EmitterState> { new EmitterState() }, 0.1f, 100);
        records[0].Previous.Should().Be(records[0].Center with { W = 0f });
    }

    [Fact]
    public void the_stretch_is_off_by_default_and_its_terms_are_kept_in_range()
    {
        //Act / Assert
        new ParticleStretch().Should().Be(new ParticleStretch(0.05f, 4f));
        new ParticleStretch().ShaderTerms.Should().Be(new Vector2(0.05f, 4f));
        new ParticleStretch(-1f, 0.5f).ShaderTerms.Should().Be(new Vector2(0f, 1f));
        new ParticleStretch(float.NaN, float.PositiveInfinity).ShaderTerms.Should().Be(new Vector2(0f, 1f));
    }

    private void Step(ParticleSystem system, params double[] deltas)
    {
        foreach (double delta in deltas)
        {
            using GraphicsFrame frame = gpu.Context.BeginFrame();
            system.Update(frame, delta);
            frame.Submit();
        }
    }

    private static int Live(ParticleSystem system) => system.InstanceBuffer.Read<GlowInstance>().Count(record => record.PositionSize.W > 0f);

    [Fact]
    public void the_same_seed_and_deltas_give_the_same_particles_and_the_cpu_twins()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        ParticleSystem Make(uint seed)
        {
            ParticleSystem system = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 256, Seed = seed });
            system.Emitter.Shape = EmitterShape.Sphere(0.5f);
            system.Emitter.Rate = 100f;
            system.Settings.Acceleration = new Vector3(0f, -9.81f, 0f);
            system.Settings.Drag = 0.5f;
            return system;
        }

        using ParticleSystem first = Make(7);
        using ParticleSystem again = Make(7);
        using ParticleSystem other = Make(8);
        using ParticleSystem single = Make(7);

        //Act
        double[] deltas = Enumerable.Repeat(1.0 / 60.0, 12).ToArray();
        Step(first, deltas);
        Step(again, deltas);
        Step(other, deltas);
        Step(single, 0.1);
        float[] a = first.ParticleBuffer.Read<float>();
        float[] b = again.ParticleBuffer.Read<float>();
        float[] c = other.ParticleBuffer.Read<float>();
        Vector4[] spawned = single.ParticleBuffer.Read<Vector4>(20);

        //Assert - bit for bit on one GPU; a different seed differs; the first step's ten particles as the CPU twin says
        a.Should().Equal(b);
        a.Should().NotEqual(c);
        single.SpawnedCount.Should().Be(10u);
        for (uint slot = 0; slot < 10; slot++)
        {
            ParticleState expected = ParticleMath.Spawn(7, slot, slot, 10, 0.1f, EmitterShape.Sphere(0.5f), Vector3.Zero, Vector3.Zero, Vector3.UnitY, 0.3f, 1f, 2f, 1f, 2f, single.Settings);
            (spawned[slot * 2] - expected.PositionAge).Length().Should().BeLessThan(1e-4f);
            (spawned[(slot * 2) + 1] - expected.VelocityLife).Length().Should().BeLessThan(1e-4f);
        }

        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void particles_are_emitted_at_the_rate_and_expire_after_their_life()
    {
        //Arrange
        gpu.RequireDevice();
        using ParticleSystem system = gpu.Context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 128 });
        system.Emitter.Rate = 64f;
        system.Emitter.LifetimeMin = 0.5f;
        system.Emitter.LifetimeMax = 0.5f;

        //Act / Assert - ten steps of 1/32 s (exact in binary): two a step, those older than 0.5 s gone
        Step(system, Enumerable.Repeat(1.0 / 32.0, 10).ToArray());
        system.SpawnedCount.Should().Be(20u);
        Live(system).Should().Be(20);
        system.AliveAtMost.Should().Be(20);
        Step(system, Enumerable.Repeat(1.0 / 32.0, 10).ToArray());
        Live(system).Should().Be(32);
        system.AliveAtMost.Should().Be(32);
        system.Emitter.Rate = 0f;
        Step(system, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1);
        Live(system).Should().Be(0);
        system.AliveAtMost.Should().Be(0);
        system.SimulatedTime.Should().BeApproximately(1.225, 1e-6);

        // A longer delta is simulated as MaxStep; a paused clock does nothing.
        Step(system, 5.0, 0.0);
        system.SimulatedTime.Should().BeApproximately(1.325, 1e-6);
    }

    [Fact]
    public void Burst_waits_for_a_moving_clock_and_Reset_starts_over_with_the_same_particles()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using ParticleSystem system = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 64, Seed = 3 });
        system.Emitter.Rate = 0f;
        Action negative = () => system.Burst(-1);

        //Act
        system.Burst(10);
        Step(system, 0.0);
        uint waited = system.SpawnedCount;
        Step(system, 1.0 / 60.0);
        float[] firstTime = system.ParticleBuffer.Read<float>();
        using (GraphicsFrame frame = context.BeginFrame())
        {
            system.Reset(frame);
            frame.Submit();
        }

        int liveAfterReset = Live(system);
        system.Burst(10);
        Step(system, 1.0 / 60.0);
        float[] secondTime = system.ParticleBuffer.Read<float>();

        //Assert
        waited.Should().Be(0u);
        liveAfterReset.Should().Be(0);
        system.SpawnedCount.Should().Be(10u);
        secondTime.Should().Equal(firstTime);
        negative.Should().Throw<ArgumentOutOfRangeException>();
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void Update_runs_once_per_frame_and_a_second_clock_moving_call_in_the_same_frame_throws()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using ParticleSystem system = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 64 });
        system.Emitter.Rate = 60f;
        Action twice = null;
        Action pausedAfter = null;

        //Act - a paused update does not count; the first moving one does; a second moving one throws and changes nothing
        using (GraphicsFrame frame = context.BeginFrame())
        {
            system.Update(frame, 0.0);
            system.Update(frame, 1.0 / 60.0);
            twice = () => system.Update(frame, 1.0 / 60.0);
            twice.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("once per frame");
            pausedAfter = () => system.Update(frame, 0.0);
            pausedAfter.Should().NotThrow();
            frame.Submit();
        }

        uint spawnedAfterFirstFrame = system.SpawnedCount;
        double timeAfterFirstFrame = system.SimulatedTime;
        Step(system, 1.0 / 60.0);

        //Assert - the next frame steps again
        spawnedAfterFirstFrame.Should().Be(1u);
        timeAfterFirstFrame.Should().BeApproximately(1.0 / 60.0, 1e-6);
        system.SpawnedCount.Should().Be(2u);
        system.SimulatedTime.Should().BeApproximately(2.0 / 60.0, 1e-6);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void several_emitters_spawn_their_own_particles_in_one_step()
    {
        //Arrange
        gpu.RequireDevice();
        using ParticleSystem system = gpu.Context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 64 });
        system.Emitter.Rate = 0f;
        system.Emitter.SpeedMin = 0f;
        system.Emitter.SpeedMax = 0f;
        int second = system.AddEmitter(new ParticleEmitter { Position = new Vector3(5f, 0f, 0f), Rate = 0f, SpeedMin = 0f, SpeedMax = 0f });
        Action removeFirst = () => system.RemoveEmitter(0);
        Action burstMissing = () => system.BurstFrom(5, 1);
        Action getMissing = () => system.GetEmitter(2);

        //Act
        system.Burst(3);
        system.BurstFrom(second, 4);
        Step(system, 0.01);
        GlowInstance[] records = system.InstanceBuffer.Read<GlowInstance>(7);

        //Assert
        second.Should().Be(1);
        system.EmitterCount.Should().Be(2);
        system.GetEmitter(1).Position.Should().Be(new Vector3(5f, 0f, 0f));
        records.Count(r => r.PositionSize.X < 1f).Should().Be(3);
        records.Count(r => r.PositionSize.X > 4f).Should().Be(4);
        removeFirst.Should().Throw<ArgumentOutOfRangeException>();
        burstMissing.Should().Throw<ArgumentOutOfRangeException>();
        getMissing.Should().Throw<ArgumentOutOfRangeException>();
        system.RemoveEmitter(1).Position.Should().Be(new Vector3(5f, 0f, 0f));
        system.EmitterCount.Should().Be(1);
    }

    /// <summary>One particle at the origin moving along +x at <paramref name="speed" />, drawn into a 64 x 64 RGBA16Float target seen from +Z (x and y from -1 to 1).</summary>
    private float[] DrawOne(int samples, float speed, Action<ParticleSystem> configure, Action<ParticleSystem, RenderPass, Camera> draw)
    {
        GraphicsContext context = gpu.Context;
        using ParticleSystem system = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 16 });
        system.Emitter.Rate = 0f;
        system.Emitter.Direction = Vector3.UnitX;
        system.Emitter.Spread = 0f;
        system.Emitter.SpeedMin = speed;
        system.Emitter.SpeedMax = speed;
        system.Emitter.LifetimeMin = 10f;
        system.Emitter.LifetimeMax = 10f;
        system.Settings.SizeAtBirth = 0.4f;
        system.Settings.SizeAtDeath = 0.4f;
        system.Settings.ColorAtBirth = Vector3.One;
        system.Settings.ColorAtDeath = Vector3.One;
        configure?.Invoke(system);
        system.Burst(1);
        Camera camera = new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 2f, Position = new Vector3(0f, 0f, 5f), Target = Vector3.Zero };
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA16Float);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            system.Update(frame, 1e-4);
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                draw(system, pass, camera);
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        byte[] bytes = target.Color.ReadPixels();
        float[] values = new float[bytes.Length / 2];
        for (int index = 0; index < values.Length; index++) values[index] = (float)BitConverter.ToHalf(bytes, index * 2);
        return values;
    }

    private static float Red(float[] values, float x, float y) => values[((Math.Clamp((int)((1f - y) / 2f * Size), 0, Size - 1) * Size) + Math.Clamp((int)((x + 1f) / 2f * Size), 0, Size - 1)) * 4];

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void Draw_draws_round_soft_sprites_lit_and_stretched(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        SceneLighting dark = new SceneLighting { AmbientColor = Color4.Black, LightIntensity = 0f };
        SceneLighting bright = new SceneLighting { AmbientColor = new Color4(0.5f, 0.5f, 0.5f), LightDirection = -Vector3.UnitZ, LightIntensity = 1f };

        //Act
        float[] plain = DrawOne(samples, 0f, null, (s, p, c) => s.Draw(p, c));
        float[] unlitDark = DrawOne(samples, 0f, null, (s, p, c) => s.DrawLit(p, c, dark));
        float[] lit = DrawOne(samples, 0f, null, (s, p, c) => s.DrawLit(p, c, bright));
        float[] round = DrawOne(samples, 20f, null, (s, p, c) => s.Draw(p, c));
        float[] streak = DrawOne(samples, 20f, s => s.Stretch = new ParticleStretch(0.05f, 4f), (s, p, c) => s.Draw(p, c));

        //Assert - a soft disc 0.4 wide: bright at the centre, nothing at 0.25 away
        Red(plain, 0f, 0f).Should().BeApproximately(1f, 0.05f);
        Red(plain, 0.25f, 0f).Should().Be(0f);
        Red(unlitDark, 0f, 0f).Should().Be(0f);
        Red(lit, 0f, 0f).Should().BeApproximately(1.5f, 0.08f);
        Red(round, 0.4f, 0f).Should().Be(0f);
        Red(streak, 0.4f, 0f).Should().BeGreaterThan(0.05f);
        Red(streak, 0f, 0.25f).Should().Be(0f);
    }
}
