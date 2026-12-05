using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Effects;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>What kind of shape an <see cref="EmitterShape" /> is.</summary>
public enum EmitterShapeKind
{
    /// <summary>At the emitter's position.</summary>
    Point = 0,

    /// <summary>Anywhere in a ball around the position (evenly in volume).</summary>
    Sphere = 1,

    /// <summary>Anywhere in a box around the position, aligned with the scene's axes.</summary>
    Box = 2,

    /// <summary>On a disc around the position, facing the emitter's direction, moving within the cone's angle.</summary>
    Cone = 3,
}

/// <summary>Where an emitter starts its particles: <see cref="Point" /> (also <c>default</c>), <see cref="Sphere" />, <see cref="Box" /> or <see cref="Cone" />.</summary>
public readonly record struct EmitterShape
{
    private EmitterShape(EmitterShapeKind kind, float radius, Vector3 halfExtents, float angle)
    {
        Kind = kind;
        Radius = radius;
        HalfExtents = halfExtents;
        Angle = angle;
    }

    /// <summary>At the emitter's position.</summary>
    public static EmitterShape Point => default;

    /// <summary>The kind of shape.</summary>
    public EmitterShapeKind Kind { get; }

    /// <summary>The sphere's radius, or the cone's base-disc radius (0: a point), in scene units.</summary>
    public float Radius { get; }

    /// <summary>Half the box's size on each axis, in scene units.</summary>
    public Vector3 HalfExtents { get; }

    /// <summary>The cone's half-angle in radians (the emitter's spread is not used for a cone).</summary>
    public float Angle { get; }

    /// <summary>Anywhere in a ball of <paramref name="radius" /> around the position (evenly in volume).</summary>
    /// <param name="radius">The radius in scene units.</param>
    /// <returns>The shape.</returns>
    public static EmitterShape Sphere(float radius) => new EmitterShape(EmitterShapeKind.Sphere, radius, Vector3.Zero, 0f);

    /// <summary>Anywhere in a box around the position, aligned with the scene's axes.</summary>
    /// <param name="halfExtents">Half the box's size on each axis.</param>
    /// <returns>The shape.</returns>
    public static EmitterShape Box(Vector3 halfExtents) => new EmitterShape(EmitterShapeKind.Box, 0f, halfExtents, 0f);

    /// <summary>On a disc of <paramref name="radius" /> around the position, facing the emitter's direction, and moving within <paramref name="angle" /> of it (the emitter's spread is not used).</summary>
    /// <param name="radius">The base disc's radius (0: a point).</param>
    /// <param name="angle">The half-angle in radians.</param>
    /// <returns>The shape.</returns>
    public static EmitterShape Cone(float radius, float angle) => new EmitterShape(EmitterShapeKind.Cone, radius, Vector3.Zero, angle);
}

/// <summary>
/// An emitter of a <see cref="ParticleSystem" />: where, how many and how fast. It may move every frame (set its
/// properties before <see cref="ParticleSystem.Update" />); particles of a moving emitter start along its path through the
/// step, not in clumps.
/// </summary>
public sealed class ParticleEmitter
{
    /// <summary>The shape particles start in. Default <see cref="EmitterShape.Point" />.</summary>
    public EmitterShape Shape { get; set; } = EmitterShape.Point;

    /// <summary>The centre, in scene units.</summary>
    public Vector3 Position { get; set; }

    /// <summary>The main direction particles move in (normalised for use; zero means +Y). Default +Y.</summary>
    public Vector3 Direction { get; set; } = Vector3.UnitY;

    /// <summary>How far starting directions may stray from <see cref="Direction" />, in radians (0: all along it; pi: every direction). Default 0.3.</summary>
    public float Spread { get; set; } = 0.3f;

    /// <summary>Particles per second (0: only bursts). Default 50.</summary>
    public float Rate { get; set; } = 50f;

    /// <summary>The slowest starting speed, in scene units per second. Default 1.</summary>
    public float SpeedMin { get; set; } = 1f;

    /// <summary>The fastest starting speed. Default 2.</summary>
    public float SpeedMax { get; set; } = 2f;

    /// <summary>The shortest life in seconds. Default 1.</summary>
    public float LifetimeMin { get; set; } = 1f;

    /// <summary>The longest life in seconds. Default 2.</summary>
    public float LifetimeMax { get; set; } = 2f;

    /// <summary>The direction as the step uses it: unit length, +Y for a zero vector.</summary>
    internal Vector3 Axis
    {
        get
        {
            float length = Direction.Length();
            return length > 1e-12f && float.IsFinite(length) ? Direction / length : Vector3.UnitY;
        }
    }

    /// <summary>
    /// Places the emitter by a world transform - for example a model node's (<see cref="ModelInstance.GetNodeWorldMatrix" />),
    /// so the emitter follows the node: the position is the transform's translation and the direction its +Y axis.
    /// </summary>
    /// <param name="world">The transform.</param>
    public void Place(Matrix4x4 world)
    {
        Position = world.Translation;
        Vector3 direction = Vector3.TransformNormal(Vector3.UnitY, world);
        if (direction.LengthSquared() > 0f) Direction = Vector3.Normalize(direction);
    }

    /// <summary>A copy of the emitter.</summary>
    /// <returns>The copy.</returns>
    public ParticleEmitter Clone() => (ParticleEmitter)MemberwiseClone();
}

/// <summary>How particles move and look over their life (read at every <see cref="ParticleSystem.Update" />).</summary>
public sealed class ParticleSettings
{
    /// <summary>A constant acceleration in scene units per second squared (gravity, a draught). Default zero.</summary>
    public Vector3 Acceleration { get; set; }

    /// <summary>Air drag: the velocity falls by <c>exp(-Drag * dt)</c> each step (0: none). Default 0.</summary>
    public float Drag { get; set; }

    /// <summary>The size (width, in scene units) at birth. Default 0.2.</summary>
    public float SizeAtBirth { get; set; } = 0.2f;

    /// <summary>The size at death. Default 0.05.</summary>
    public float SizeAtDeath { get; set; } = 0.05f;

    /// <summary>The linear colour at birth. Default warm white (1, 0.9, 0.7).</summary>
    public Vector3 ColorAtBirth { get; set; } = new Vector3(1f, 0.9f, 0.7f);

    /// <summary>The linear colour at death. Default orange-red (1, 0.3, 0.05).</summary>
    public Vector3 ColorAtDeath { get; set; } = new Vector3(1f, 0.3f, 0.05f);

    /// <summary>The opacity at birth, 0..1. Default 1.</summary>
    public float OpacityAtBirth { get; set; } = 1f;

    /// <summary>The opacity at death, 0..1. Default 1.</summary>
    public float OpacityAtDeath { get; set; } = 1f;

    /// <summary>Multiplies the colour; above 1 on the HDR path makes particles bloom. Default 1.</summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>The last part of the life (0..1) over which a particle fades out smoothly. Default 0.3.</summary>
    public float FadeOut { get; set; } = 0.3f;
}

/// <summary>
/// VELOCITY-STRETCHED SPRITES (<see cref="ParticleSystem.Stretch" />, off by default): each particle is drawn longer along
/// its motion as seen on the screen - sparks become streaks, rain becomes lines - and keeps its width. The length is the
/// size plus the distance the particle moves across the screen in <see cref="Factor" /> seconds, never more than
/// <see cref="Max" /> sizes; a particle standing still, or coming straight at the camera, stays round. The texture's
/// horizontal runs along the motion.
/// </summary>
/// <param name="Factor">The seconds of motion the sprite spans (0: no stretch). Default 0.05.</param>
/// <param name="Max">The longest a sprite gets, in sizes (at least 1). Default 4.</param>
public readonly record struct ParticleStretch(float Factor, float Max)
{
    /// <summary>The default stretch: 0.05 seconds of motion, at most 4 sizes.</summary>
    public ParticleStretch()
        : this(0.05f, 4f)
    {
    }

    /// <summary>The shader's terms: the factor at least 0, the longest length at least 1 size (so a longest length above 0 means "on").</summary>
    internal Vector2 ShaderTerms => new Vector2(float.IsFinite(Factor) ? MathF.Max(Factor, 0f) : 0f, float.IsFinite(Max) ? MathF.Max(Max, 1f) : 1f);
}

/// <summary>The settings fixed when a <see cref="ParticleSystem" /> is made.</summary>
public sealed class ParticleSystemOptions
{
    /// <summary>The most particles alive at once (1 to <see cref="ParticleSystem.MaxCapacity" />). When more are emitted, the OLDEST emitted are replaced. Default 1024.</summary>
    public int Capacity { get; set; } = 1024;

    /// <summary>The seed of the GPU's random numbers: the same seed and the same sequence of frame deltas (and of emitter settings and bursts) give the same particles. Default 1.</summary>
    public uint Seed { get; set; } = 1;

    /// <summary>Additive (order-independent; the default) or ordinary transparency (NOT sorted).</summary>
    public GlowBlend Blend { get; set; } = GlowBlend.Additive;

    /// <summary>The longest step in seconds: a longer frame delta is simulated as this much. Default 0.1.</summary>
    public float MaxStep { get; set; } = 0.1f;

    /// <summary>The label of the system's buffers, or null.</summary>
    public string Label { get; set; }
}

/// <summary>
/// A GPU PARTICLE SYSTEM: a fixed number of particles simulated on the GPU - a compute step per frame
/// (<see cref="Update" />) - and drawn as camera-facing sprites with the glow layer's drawing (<see cref="Draw" />): round
/// and soft, or the shape of <see cref="Texture" />. Made by <see cref="GraphicsContext.CreateParticleSystem" />.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The EMITTER (<see cref="Emitter" />): a shape (<see cref="EmitterShape" />: point, sphere, box, cone), a rate per
/// second and bursts (<see cref="Burst" />), a lifetime range, a starting speed range and direction with a spread. It may
/// move every frame, and follow a node (<see cref="ParticleEmitter.Place" />).</item>
/// <item>MORE EMITTERS (<see cref="AddEmitter" />, up to <see cref="MaxEmitters" /> together): one system - one compute
/// step and one draw - for many sources of the same kind of particle. Each has its own place, shape, rate, bursts
/// (<see cref="BurstFrom" />), speeds and lives, and leaves its own trail when it moves; the forces, the look over life, the
/// capacity and the drawing are shared. When the emitters together spawn more than the capacity in a step, the later
/// emitters' share is cut.</item>
/// <item>FORCES and the LOOK OVER LIFE (<see cref="Settings" />): constant acceleration and drag; size, colour and opacity
/// at birth and death, and a fade-out at the end of the life.</item>
/// <item>DRAWING (<see cref="ParticleSystemOptions.Blend" />): additive (order-independent) or ordinary transparency;
/// depth-tested against solid things, never writing depth; at 1 and 4 samples. Draw after the opaque parts and the
/// skybox, like the glow layer. Opt-in: LIT particles (<see cref="DrawLit" />) and sprites STRETCHED along their motion
/// (<see cref="Stretch" />).</item>
/// <item>THE CLOCK: <see cref="Update" /> takes the frame's DELTA in seconds - a delta of 0 (paused) simulates and spawns
/// nothing; a delta above <see cref="ParticleSystemOptions.MaxStep" /> is simulated as MaxStep (so an application that
/// drives a system with a sped-up delta must raise MaxStep).</item>
/// <item>DETERMINISTIC: the random numbers are an integer hash of the seed and the particle's number, computed on the GPU,
/// so the same seed and the same deltas, emitter changes and bursts give the same particles on one GPU.</item>
/// </list>
/// LIMITS: transparent particles are NOT sorted; there are NO COLLISIONS; ONE <see cref="Update" /> per frame (a second one throws); spawns are spread along the
/// emitter's path through a step, so a burst right after moving the emitter is smeared along that path too; every frame
/// draws the whole capacity (dead particles cost a vertex stage each and no pixels): choose the capacity to fit the rate
/// times the longest life. Not thread-safe.
/// </remarks>
public sealed class ParticleSystem : GraphicsResource
{
    /// <summary>The most particles a system may hold.</summary>
    public const int MaxCapacity = 1 << 20;

    /// <summary>The most emitters a system may have, its first emitter included.</summary>
    public const int MaxEmitters = 256;

    private const int ParticleSize = 32;
    private const int Workgroup = 64;

    private readonly GlowDrawing drawing;
    private readonly GpuShader shader;
    private readonly GpuComputePipeline step;
    private readonly GpuBindGroupLayout layout;
    private readonly GpuBuffer parameters;
    private readonly GpuBuffer particles;
    private readonly GpuBuffer instances;
    private readonly uint seed;
    private readonly float maxStep;
    private readonly string label;
    private readonly List<ParticleEmitter> moreEmitters = new List<ParticleEmitter>();
    private readonly List<EmitterState> states = new List<EmitterState> { new EmitterState() };
    private readonly List<SpawnBatch> batches = new List<SpawnBatch>();
    private GpuBindGroup group;
    private GpuBuffer emitterRecords;
    private int emitterRecordCapacity;
    private uint cursor;
    private long lastFrame = -1;
    private ParticleEmitter emitter = new ParticleEmitter();
    private ParticleSettings settings = new ParticleSettings();

    /// <summary>Creates a particle system with the default emitter and settings.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options, or null for the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">The capacity is outside 1 to <see cref="MaxCapacity" />.</exception>
    public ParticleSystem(GraphicsContext context, ParticleSystemOptions options = null)
        : base(context, options?.Label ?? "particles")
    {
        options ??= new ParticleSystemOptions();
        CheckCapacity(options.Capacity);
        label = options.Label ?? "particles";
        Capacity = options.Capacity;
        seed = options.Seed;
        Blend = options.Blend;
        maxStep = options.MaxStep;
        shader = context.CreateShader(EffectShaders.Particles, label);
        layout = context.CreateBindGroupLayout(
            label,
            BindingLayoutEntry.Uniform(0, ShaderStage.Compute, false, ParticleParams.Size),
            BindingLayoutEntry.Storage(1, ShaderStage.Compute, false),
            BindingLayoutEntry.Storage(2, ShaderStage.Compute, false),
            BindingLayoutEntry.Storage(3, ShaderStage.Compute, true));
        step = context.CreateComputePipeline(shader).WithEntry("step_particles").WithBindGroupLayouts(layout).WithLabel(label).Build();
        parameters = context.CreateBuffer(ParticleParams.Size, BufferUsage.Uniform | BufferUsage.CopyDst, label);
        particles = context.CreateBuffer((ulong)Capacity * ParticleSize, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, label);
        instances = context.CreateBuffer((ulong)Capacity * GlowInstance.Size, BufferUsage.Storage | BufferUsage.Vertex | BufferUsage.CopyDst | BufferUsage.CopySrc, label);
        emitterRecords = context.CreateBuffer(EmitterRecord.Size, BufferUsage.Storage | BufferUsage.CopyDst, label);
        emitterRecordCapacity = 1;
        group = StepGroup();
        drawing = new GlowDrawing(context, label);
    }

    /// <summary>The most particles alive at once.</summary>
    public int Capacity { get; }

    /// <summary>How particles are drawn.</summary>
    public GlowBlend Blend { get; }

    /// <summary>The particles spawned since creation or the last reset (wrapping at 2^32).</summary>
    public uint SpawnedCount { get; private set; }

    /// <summary>The simulated seconds since creation or the last reset (the sum of the steps).</summary>
    public double SimulatedTime { get; private set; }

    /// <summary>
    /// AT MOST how many particles are alive now: those spawned by the steps whose particles may still live (a step's
    /// particles are counted until its end plus the longest life the emitter gave them), never more than the capacity. An
    /// UPPER BOUND worked out on the CPU without reading the GPU back - exact when LifetimeMin equals LifetimeMax.
    /// </summary>
    public int AliveAtMost => (int)ParticleMath.AliveAtMost(batches, SimulatedTime, (uint)Capacity);

    /// <summary>The shape texture of the particles (null: the round soft falloff), as <see cref="GlowLayer.Texture" />. Not owned by the system.</summary>
    public GpuTexture Texture { get; set; }

    /// <summary>The velocity stretch (null, the default: round sprites). Applies from the next draw.</summary>
    public ParticleStretch? Stretch { get; set; }

    /// <summary>The first emitter (emitter 0 of <see cref="GetEmitter" />); change it any time before an <see cref="Update" />.</summary>
    /// <exception cref="ArgumentNullException">Set to null.</exception>
    public ParticleEmitter Emitter
    {
        get => emitter;
        set => emitter = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The forces and the look over life; change them any time (they apply from the next <see cref="Update" />).</summary>
    /// <exception cref="ArgumentNullException">Set to null.</exception>
    public ParticleSettings Settings
    {
        get => settings;
        set => settings = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The emitters, the first one included: 1 or more.</summary>
    public int EmitterCount => 1 + moreEmitters.Count;

    /// <summary>The pipelines the drawing made so far.</summary>
    internal int PipelineCount => drawing.PipelineCount;

    /// <summary>The particle buffer (tests read it back).</summary>
    internal GpuBuffer ParticleBuffer => particles;

    /// <summary>The instance-record buffer (tests read it back).</summary>
    internal GpuBuffer InstanceBuffer => instances;

    /// <summary>Emits <paramref name="count" /> particles from the first emitter at the next step that moves the clock (on top of the rate; a paused clock keeps them waiting).</summary>
    /// <param name="count">The particles.</param>
    /// <exception cref="ArgumentOutOfRangeException">The count is negative.</exception>
    public void Burst(int count) => BurstFrom(0, count);

    /// <summary>Emits <paramref name="count" /> particles from the emitter at <paramref name="index" /> at the next step that moves the clock (on top of its rate).</summary>
    /// <param name="index">The emitter's index.</param>
    /// <param name="count">The particles.</param>
    /// <exception cref="ArgumentOutOfRangeException">There is no such emitter, or the count is negative.</exception>
    public void BurstFrom(int index, int count)
    {
        if (index < 0 || index >= states.Count) throw new ArgumentOutOfRangeException(nameof(index), "A particle system's BurstFrom was given emitter " + index + "; the system has emitters 0 to " + (EmitterCount - 1) + ".");
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        EmitterState state = states[index];
        state.PendingBurst = (uint)Math.Min((ulong)state.PendingBurst + (ulong)count, uint.MaxValue);
    }

    /// <summary>Adds an emitter and returns its index: it spawns from the next <see cref="Update" /> (its first step's trail starts where it is), with the system's settings, capacity and drawing.</summary>
    /// <param name="added">The emitter (the system keeps this object: change it later to move it).</param>
    /// <returns>Its index.</returns>
    /// <exception cref="InvalidOperationException">The system already has <see cref="MaxEmitters" />.</exception>
    public int AddEmitter(ParticleEmitter added)
    {
        ArgumentNullException.ThrowIfNull(added);
        if (EmitterCount >= MaxEmitters) throw new InvalidOperationException("A particle system has at most " + MaxEmitters + " emitters; remove one before adding another, or use a second system.");
        moreEmitters.Add(added);
        states.Add(new EmitterState());
        return EmitterCount - 1;
    }

    /// <summary>The emitter at <paramref name="index" /> (0 is <see cref="Emitter" />).</summary>
    /// <param name="index">The index.</param>
    /// <returns>The emitter.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such emitter.</exception>
    public ParticleEmitter GetEmitter(int index)
    {
        if (index == 0) return emitter;
        if (index < 0 || index >= EmitterCount) throw new ArgumentOutOfRangeException(nameof(index), "The particle system has emitters 0 to " + (EmitterCount - 1) + ".");
        return moreEmitters[index - 1];
    }

    /// <summary>Removes the emitter at <paramref name="index" /> and returns it; the emitters after it move down one index. Its particles alive now live out their lives; its waiting burst is dropped.</summary>
    /// <param name="index">The index (not 0).</param>
    /// <returns>The emitter.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is 0 (the first emitter stays: set its rate to 0 to quiet it) or past the last.</exception>
    public ParticleEmitter RemoveEmitter(int index)
    {
        if (index <= 0 || index >= EmitterCount) throw new ArgumentOutOfRangeException(nameof(index), "A particle system's emitter " + index + " cannot be removed: the system has emitters 0 to " + (EmitterCount - 1) + ", and emitter 0 always stays (set its rate to 0 to quiet it).");
        states.RemoveAt(index);
        ParticleEmitter removed = moreEmitters[index - 1];
        moreEmitters.RemoveAt(index - 1);
        return removed;
    }

    /// <summary>
    /// Kills every particle and starts over as if just created (the same seed gives the same particles again; the emitters
    /// are kept, their waiting bursts dropped). Records a clear of the system's buffers into <paramref name="frame" />.
    /// </summary>
    /// <param name="frame">The frame (outside any pass).</param>
    public void Reset(GraphicsFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        frame.ClearBuffer(particles);
        frame.ClearBuffer(instances);
        cursor = 0;
        SpawnedCount = 0;
        for (int index = 0; index < states.Count; index++) states[index] = new EmitterState();
        SimulatedTime = 0;
        batches.Clear();
    }

    /// <summary>
    /// Runs one simulation step of <paramref name="delta" /> clock seconds in a compute pass of its own on
    /// <paramref name="frame" />, outside any render pass and before the pass that draws the particles: spawns what each
    /// emitter's rate and any burst call for, then moves and ages every particle. A delta of 0 records nothing. ONE update
    /// per frame: a second one that moves the clock in the same frame throws.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="delta">The frame's delta in seconds (the step is at most <see cref="ParticleSystemOptions.MaxStep" />).</param>
    /// <exception cref="InvalidOperationException">Called a second time in the same frame.</exception>
    public void Update(GraphicsFrame frame, double delta)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        float dt = ParticleMath.StepSeconds(delta, maxStep);
        if (!(dt > 0f)) return;
        if (lastFrame == frame.Id)
        {
            throw new InvalidOperationException("ParticleSystem.Update was already called in this frame: call it once per frame (its uniform block is written once per frame).");
        }

        lastFrame = frame.Id;
        List<ParticleEmitter> emitters = new List<ParticleEmitter>(EmitterCount) { emitter };
        emitters.AddRange(moreEmitters);
        (List<SpawnRange> ranges, List<EmitterRecord> records) = PlanStep(emitters, states, dt, (uint)Capacity);
        uint count = 0;
        foreach (SpawnRange range in ranges) count += range.Count;
        if (records.Count > emitterRecordCapacity)
        {
            // Work already recorded keeps the old buffer alive until it is submitted.
            emitterRecordCapacity = (int)BitOperations.RoundUpToPowerOf2((uint)records.Count);
            group.Dispose();
            emitterRecords.Dispose();
            emitterRecords = Context.CreateBuffer((ulong)(emitterRecordCapacity * EmitterRecord.Size), BufferUsage.Storage | BufferUsage.CopyDst, "particle emitters");
            group = StepGroup();
        }

        if (records.Count > 0) emitterRecords.Write<EmitterRecord>(CollectionsMarshal.AsSpan(records), 0);
        ParticleParams data = Params(settings, dt, new UInt4(cursor, count, SpawnedCount, seed), new UInt4((uint)Capacity, (uint)records.Count, 0, 0));
        parameters.WriteValue(in data, 0);
        ComputePassOptions options = new ComputePassOptions { Label = label };
        using (ComputePass pass = frame.BeginComputePass(in options))
        {
            pass.SetPipeline(step);
            pass.SetBindGroup(0, group);
            pass.Dispatch((uint)((Capacity + Workgroup - 1) / Workgroup));
        }

        cursor = (uint)(((ulong)cursor + count) % (ulong)Capacity);
        SpawnedCount = unchecked(SpawnedCount + count);
        SimulatedTime += dt;
        foreach ((uint batchCount, float longestLife) in SpawnBatches(emitters, ranges)) batches.Add(new SpawnBatch(SimulatedTime, batchCount, longestLife));
        ParticleMath.PruneBatches(batches, SimulatedTime);
    }

    /// <summary>
    /// Draws the particles into <paramref name="renderPass" /> as seen by <paramref name="camera" />: one instanced draw of
    /// the whole capacity (dead particles draw nothing), depth-tested, never writing depth; stretched when
    /// <see cref="Stretch" /> says so.
    /// </summary>
    /// <param name="renderPass">The pass.</param>
    /// <param name="camera">The camera.</param>
    public void Draw(RenderPass renderPass, Camera camera) => DrawCore(renderPass, camera, null);

    /// <summary>
    /// Draws the particles as <see cref="Draw" /> does, LIT by <paramref name="lighting" />: each particle's colour times
    /// the ambient plus the key light times a half-Lambert term (<c>(n.l / 2 + 1/2)^2</c>) on a normal facing the camera
    /// from the particle. The ambient is the model renderer's hemisphere under <see cref="AmbientLighting.Hemisphere" /> and
    /// the flat <see cref="SceneLighting.AmbientColor" /> under <see cref="AmbientLighting.Environment" /> (no environment
    /// light is read); the key light is <see cref="SceneLighting.LightDirection" />, LightColor times LightIntensity; the
    /// whole is scaled by <see cref="SceneLighting.Exposure" />. Additional lights, local lights and shadows are not applied.
    /// </summary>
    /// <param name="renderPass">The pass.</param>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting.</param>
    public void DrawLit(RenderPass renderPass, Camera camera, SceneLighting lighting)
    {
        ArgumentNullException.ThrowIfNull(lighting);
        DrawCore(renderPass, camera, lighting);
    }

    /// <summary>
    /// The CPU half of a step of <paramref name="dt" /> seconds for every emitter (<paramref name="states" />[i] is
    /// <paramref name="emitters" />[i]'s): each emitter's count from its rate, its carried fraction and its waiting burst;
    /// the step's range split across them (at most <paramref name="capacity" />); the records of those that spawn, moving
    /// from their centre at the last step; and then each emitter's centre kept for the next.
    /// </summary>
    /// <param name="emitters">The emitters.</param>
    /// <param name="states">Their states.</param>
    /// <param name="dt">The step.</param>
    /// <param name="capacity">The capacity.</param>
    /// <returns>The ranges and the records.</returns>
    internal static (List<SpawnRange> Ranges, List<EmitterRecord> Records) PlanStep(IReadOnlyList<ParticleEmitter> emitters, IReadOnlyList<EmitterState> states, float dt, uint capacity)
    {
        uint[] counts = new uint[emitters.Count];
        for (int index = 0; index < emitters.Count; index++)
        {
            EmitterState state = states[index];
            (uint count, double carried, uint pending) = ParticleMath.SpawnCount(state.Carried, emitters[index].Rate, dt, state.PendingBurst, capacity);
            state.Carried = carried;
            state.PendingBurst = pending;
            counts[index] = count;
        }

        List<SpawnRange> ranges = ParticleMath.SplitSpawns(counts, capacity);
        List<EmitterRecord> records = new List<EmitterRecord>(ranges.Count);
        foreach (SpawnRange range in ranges) records.Add(EmitterRecord.Create(emitters[range.Emitter], states[range.Emitter].PreviousPosition, range.First, range.Count));
        for (int index = 0; index < emitters.Count; index++) states[index].PreviousPosition = emitters[index].Position;
        return (ranges, records);
    }

    /// <summary>The live-particle bound's batches of a step, one per emitter that spawned: its count and the longest life it gives.</summary>
    /// <param name="emitters">The emitters.</param>
    /// <param name="ranges">The step's ranges.</param>
    /// <returns>The batches.</returns>
    internal static List<(uint Count, float LongestLife)> SpawnBatches(IReadOnlyList<ParticleEmitter> emitters, IReadOnlyList<SpawnRange> ranges)
    {
        List<(uint, float)> result = new List<(uint, float)>(ranges.Count);
        foreach (SpawnRange range in ranges)
        {
            ParticleEmitter source = emitters[range.Emitter];
            result.Add((range.Count, MathF.Max(MathF.Max(source.LifetimeMax, source.LifetimeMin), 1e-3f)));
        }

        return result;
    }

    /// <summary>The step shader's uniforms from the settings, the step, the spawn word (first slot, count, first particle index, seed) and the counts (capacity, emitter records).</summary>
    /// <param name="s">The settings.</param>
    /// <param name="dt">The step.</param>
    /// <param name="spawn">The spawn word.</param>
    /// <param name="counts">The counts.</param>
    /// <returns>The uniforms.</returns>
    internal static ParticleParams Params(ParticleSettings s, float dt, UInt4 spawn, UInt4 counts) => new ParticleParams
    {
        Forces = new Vector4(s.Acceleration, MathF.Max(s.Drag, 0f)),
        SizeTerms = new Vector4(MathF.Max(s.SizeAtBirth, 0f), MathF.Max(s.SizeAtDeath, 0f), Math.Clamp(s.FadeOut, 0f, 1f), MathF.Max(s.Intensity, 0f)),
        Birth = new Vector4(Vector3.Max(s.ColorAtBirth, Vector3.Zero), Math.Clamp(s.OpacityAtBirth, 0f, 1f)),
        Death = new Vector4(Vector3.Max(s.ColorAtDeath, Vector3.Zero), Math.Clamp(s.OpacityAtDeath, 0f, 1f)),
        Step = new Vector4(dt, 0f, 0f, 0f),
        Spawn = spawn,
        Counts = counts,
    };

    /// <summary>The check of <see cref="ParticleSystemOptions.Capacity" />.</summary>
    /// <param name="capacity">The capacity.</param>
    /// <exception cref="ArgumentOutOfRangeException">Outside 1 to <see cref="MaxCapacity" />.</exception>
    internal static void CheckCapacity(int capacity)
    {
        if (capacity < 1 || capacity > MaxCapacity) throw new ArgumentOutOfRangeException(nameof(capacity), "A particle system holds 1 to " + MaxCapacity + " particles; ParticleSystemOptions.Capacity is " + capacity + ".");
    }

    private protected override void ReleaseNative()
    {
        drawing?.Dispose();
        group?.Dispose();
        emitterRecords?.Dispose();
        instances?.Dispose();
        particles?.Dispose();
        parameters?.Dispose();
        step?.Dispose();
        layout?.Dispose();
        shader?.Dispose();
    }

    private void DrawCore(RenderPass renderPass, Camera camera, SceneLighting lighting)
    {
        ArgumentNullException.ThrowIfNull(renderPass);
        ArgumentNullException.ThrowIfNull(camera);
        ThrowIfDisposed();
        if (renderPass.IsEnded) throw new InvalidOperationException("The render pass has ended.");
        GlowLook look = new GlowLook(Blend, Texture, true, Vector2.Zero, Stretch?.ShaderTerms ?? Vector2.Zero, lighting);
        Matrix4x4 view = camera.ViewMatrix;
        Matrix4x4 projection = camera.GetProjectionMatrix(renderPass.Target.AspectRatio);
        drawing.Draw(renderPass, view, projection, 0.0, instances, 0, Capacity, null, 0, look);
    }

    private GpuBindGroup StepGroup() => Context.CreateBindGroup(
        layout,
        label,
        BindingEntry.ForBuffer(0, parameters),
        BindingEntry.ForBuffer(1, particles),
        BindingEntry.ForBuffer(2, instances),
        BindingEntry.ForBuffer(3, emitterRecords));
}

/// <summary>Four unsigned words (a WGSL <c>vec4&lt;u32&gt;</c>).</summary>
/// <param name="X">The first word.</param>
/// <param name="Y">The second word.</param>
/// <param name="Z">The third word.</param>
/// <param name="W">The fourth word.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct UInt4(uint X, uint Y, uint Z, uint W);

/// <summary>The step shader's uniforms (112 bytes): what the emitters share.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ParticleParams
{
    /// <summary>The bytes of the record.</summary>
    public const int Size = 112;

    /// <summary>xyz: acceleration; w: drag.</summary>
    public Vector4 Forces;

    /// <summary>Size at birth, at death; fade-out; intensity.</summary>
    public Vector4 SizeTerms;

    /// <summary>rgb: colour at birth; a: opacity at birth.</summary>
    public Vector4 Birth;

    /// <summary>rgb: colour at death; a: opacity at death.</summary>
    public Vector4 Death;

    /// <summary>x: the step in seconds.</summary>
    public Vector4 Step;

    /// <summary>The first slot spawned into, the count spawned (by every emitter together), the index of the first spawned particle, the seed.</summary>
    public UInt4 Spawn;

    /// <summary>x: the capacity; y: the emitter records of the step.</summary>
    public UInt4 Counts;
}

/// <summary>One emitter's record in the step shader's emitter buffer (96 bytes; the WGSL struct <c>Emitter</c>), written for each emitter that spawns in a step, in emitter order.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct EmitterRecord
{
    /// <summary>The bytes of the record.</summary>
    public const int Size = 96;

    /// <summary>xyz: the emitter's centre now; w: the shape (0 point, 1 sphere, 2 box, 3 cone).</summary>
    public Vector4 Center;

    /// <summary>xyz: the emitter's centre at the previous step.</summary>
    public Vector4 Previous;

    /// <summary>xyz: the unit direction; w: the spread of the directions (the cone's angle for a cone).</summary>
    public Vector4 Direction;

    /// <summary>Sphere: x radius; box: xyz half extents; cone: x radius.</summary>
    public Vector4 Shape;

    /// <summary>Speed min, max; lifetime min, max.</summary>
    public Vector4 SpeedLife;

    /// <summary>x: the emitter's first order in the step's spawn range; y: its count.</summary>
    public UInt4 Spawn;

    /// <summary>The record of <paramref name="emitter" />, whose centre at the previous step was <paramref name="previous" /> (null: where it is now), spawning <paramref name="count" /> particles from order <paramref name="first" />.</summary>
    /// <param name="emitter">The emitter.</param>
    /// <param name="previous">Its previous centre, or null.</param>
    /// <param name="first">Its first order.</param>
    /// <param name="count">Its count.</param>
    /// <returns>The record.</returns>
    public static EmitterRecord Create(ParticleEmitter emitter, Vector3? previous, uint first, uint count)
    {
        EmitterShape shape = emitter.Shape;
        (float kind, Vector4 terms, float spread) = shape.Kind switch
        {
            EmitterShapeKind.Sphere => (1f, new Vector4(MathF.Max(shape.Radius, 0f), 0f, 0f, 0f), emitter.Spread),
            EmitterShapeKind.Box => (2f, new Vector4(Vector3.Max(shape.HalfExtents, Vector3.Zero), 0f), emitter.Spread),
            EmitterShapeKind.Cone => (3f, new Vector4(MathF.Max(shape.Radius, 0f), 0f, 0f, 0f), shape.Angle),
            _ => (0f, Vector4.Zero, emitter.Spread),
        };
        return new EmitterRecord
        {
            Center = new Vector4(emitter.Position, kind),
            Previous = new Vector4(previous ?? emitter.Position, 0f),
            Direction = new Vector4(emitter.Axis, Math.Clamp(spread, 0f, MathF.PI)),
            Shape = terms,
            SpeedLife = new Vector4(emitter.SpeedMin, MathF.Max(emitter.SpeedMax, emitter.SpeedMin), MathF.Max(emitter.LifetimeMin, 1e-3f), MathF.Max(MathF.Max(emitter.LifetimeMax, emitter.LifetimeMin), 1e-3f)),
            Spawn = new UInt4(first, count, 0, 0),
        };
    }
}

/// <summary>What the CPU keeps per emitter between steps: the fraction of a particle carried to the next step, the burst waiting for the next step that moves the clock, and the centre at the last step.</summary>
internal sealed class EmitterState
{
    /// <summary>The fraction carried.</summary>
    public double Carried { get; set; }

    /// <summary>The burst waiting.</summary>
    public uint PendingBurst { get; set; }

    /// <summary>The centre at the last step, or null before the first.</summary>
    public Vector3? PreviousPosition { get; set; }
}
