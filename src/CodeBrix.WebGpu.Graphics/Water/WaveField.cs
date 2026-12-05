using System;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Graphics.Water;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// A WAVE FIELD: a 2D grid of water heights stepped on the GPU by the wave equation (one leapfrog step per simulation
/// tick), disturbed by drops (<see cref="Drop" />), moving wakes (<see cref="SetWake" />), seeded rain
/// (<see cref="SetRain" />) and a pointer (<see cref="StirPress" /> / <see cref="StirMove" /> /
/// <see cref="StirRelease" />), optionally walled by a mask of shores and islands (<see cref="SetMask" />), and read by
/// anything as ONE picture, <see cref="Surface" />. Made by <see cref="GraphicsContext.CreateWaveField" />.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>THE PICTURE is the whole interface: an RGBA16Float texture of columns x rows texels - R the height (field units,
/// 0 = still water), G dh/dx and B dh/dy (per field unit), A the Laplacian of the height (per field unit squared;
/// positive in troughs, where waves focus light). Texel (column, row) is the cell whose centre is at
/// <c>((column + 0.5) * cell.X, (row + 0.5) * cell.Y)</c> in field units; row 0 is field y = 0. It is filterable (sample
/// it with a linear sampler and <c>textureSampleLevel</c>), and it is the same texture every frame, rewritten by each
/// update that moves the clock. The water surface (<see cref="WaterField.Of" />) and the application's own shaders read
/// the same texture.</item>
/// <item>THE CLOCK: <see cref="Update" /> takes the frame's DELTA in clock seconds and steps at a FIXED RATE
/// (<see cref="WaveFieldOptions.StepsPerSecond" />): a paused clock (delta 0) freezes the water, a scaled clock scales
/// it, every display rate shows the same water, and the picture is INTERPOLATED between the last two steps by the time
/// left over, so slow motion stays smooth. A long frame runs at most <see cref="WaveFieldOptions.MaxStepsPerFrame" />
/// steps; the time beyond is dropped.</item>
/// <item>IT CANNOT BE REWOUND: going back in time (a delta of 0) leaves the field as it is. An application that wants
/// water as an exact function of time uses <see cref="OpenWaterWaves" />.</item>
/// <item>DETERMINISTIC for the same options, rain seed, sequence of deltas and inputs, ON ONE GPU (two GPUs may differ in
/// the last bits of floating point; a damped linear equation does not amplify that). <see cref="CpuWaveField" /> runs the
/// same arithmetic on the CPU.</item>
/// <item>STIRRING TAKES PLAIN VALUES: the application feeds pointer presses, moves and releases with a point in FIELD
/// UNITS (null off the water) - in 3D for example
/// <c>surface.FieldPoint(camera.ScreenToRay(x, y, width, height))</c> (<see cref="WaterSurface.FieldPoint" />); for a
/// field shown straight on screen, a scale.</item>
/// </list>
/// LIMITS: a height field - no splashes, breaking waves, spray or flow (nothing streams around objects); the waves are
/// non-dispersive (a drop makes one clean ring, not a train of rings); one height per cell; the grid is fixed in place;
/// heights are read on the GPU (on the CPU only by reading the texture back). ONE <see cref="Update" /> per frame: its
/// uniform block is written once per frame. Not thread-safe.
/// </remarks>
public sealed class WaveField : GraphicsResource
{
    /// <summary>The most drops pressed by one update (queued drops and rain together); more wait for the next update. The queue holds at most twice as many; drops beyond it are discarded.</summary>
    public const int MaxDropsPerUpdate = 32;

    /// <summary>The number of wake slots (<see cref="SetWake" />); stirring uses the last.</summary>
    public const int MaxWakes = 8;

    /// <summary>The fewest cells on a side.</summary>
    public const int MinGridSize = 8;

    /// <summary>The most cells on a side.</summary>
    public const int MaxGridSize = 2048;

    private const int Workgroup = 8;

    private readonly WaveCore core;
    private readonly GpuShader shader;
    private readonly GpuBindGroupLayout layout;
    private readonly GpuComputePipeline disturb;
    private readonly GpuComputePipeline step;
    private readonly GpuComputePipeline publish;
    private readonly GpuBuffer parameters;
    private readonly GpuBuffer[] heights = new GpuBuffer[2];
    private readonly GpuBindGroup[] groups = new GpuBindGroup[2];
    private readonly string label;
    private GpuBuffer mask;
    private int current;
    private long lastFrame = -1;

    /// <summary>A calm wave field.</summary>
    /// <param name="context">The context.</param>
    /// <param name="options">The options (copied), or null for the defaults.</param>
    /// <exception cref="ArgumentException">
    /// A grid outside <see cref="MinGridSize" /> to <see cref="MaxGridSize" />, a size that is not positive, a rate or step
    /// cap out of range, or a wave speed too fast for the rate (the message names the lowest StepsPerSecond that holds it).
    /// </exception>
    public WaveField(GraphicsContext context, WaveFieldOptions options = null)
        : base(context, options?.Label ?? "wave field")
    {
        core = new WaveCore(options ?? new WaveFieldOptions());
        label = core.Options.Label ?? "wave field";
        shader = context.CreateShader(WaterShaders.WaveField, label);
        layout = context.CreateBindGroupLayout(
            label,
            BindingLayoutEntry.Uniform(0, ShaderStage.Compute, false, WaveMath.ParamsSize),
            BindingLayoutEntry.Storage(1, ShaderStage.Compute, false),
            BindingLayoutEntry.Storage(2, ShaderStage.Compute, false),
            BindingLayoutEntry.Storage(3, ShaderStage.Compute, true),
            BindingLayoutEntry.StorageTexture(4, ShaderStage.Compute, TextureFormat.RGBA16Float));
        disturb = Pipeline("disturb_field");
        step = Pipeline("step_field");
        publish = Pipeline("publish_field");
        parameters = context.CreateBuffer(WaveMath.ParamsSize, BufferUsage.Uniform | BufferUsage.CopyDst, label);
        ulong cells = (ulong)core.Options.Columns * (ulong)core.Options.Rows * 4;
        BufferUsage usage = BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc;
        heights[0] = context.CreateBuffer(cells, usage, label);
        heights[1] = context.CreateBuffer(cells, usage, label);
        mask = context.CreateBuffer(4, BufferUsage.Storage | BufferUsage.CopyDst, label);
        Surface = context.CreateTexture2D(core.Options.Columns, core.Options.Rows, TextureFormat.RGBA16Float, TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc, 1, label);
        CreateGroups();
    }

    /// <summary>
    /// THE PICTURE OF THE SURFACE (see the class remarks): RGBA16Float, columns x rows, with StorageBinding, TextureBinding
    /// and CopySrc usage. Bind it for reading after this frame's <see cref="Update" />. Owned by the field.
    /// </summary>
    public GpuTexture Surface { get; }

    /// <summary>A copy of the options as they are now (speed, damping and edge as last set).</summary>
    public WaveFieldOptions Options => core.Options.Clone();

    /// <summary>The field's extent in field units.</summary>
    public Vector2 Size => core.Options.Size;

    /// <summary>The size of one cell in field units (size / (columns, rows)).</summary>
    public Vector2 CellSize => core.Coefficients.Cell;

    /// <summary>The rain as set, or null.</summary>
    public WaveRain? Rain => core.Rain;

    /// <summary>The pointer that stirs now (between its <see cref="StirPress" /> and <see cref="StirRelease" />), or null.</summary>
    public int? StirringPointer => core.StirringPointer;

    /// <summary>The simulated seconds since creation or the last reset (the steps taken times the step).</summary>
    public double SimulatedTime => core.SimulatedTime;

    /// <summary>The steps taken since creation or the last reset.</summary>
    public long StepsTaken => core.StepsTaken;

    /// <summary>The steps the last update ran (0 for an update that did not step), for a read-out.</summary>
    public int LastStepCount => core.LastStepCount;

    /// <summary>
    /// Changes how fast waves travel. Nothing changes when it throws.
    /// </summary>
    /// <param name="unitsPerSecond">The speed.</param>
    /// <exception cref="ArgumentException">
    /// The speed is negative or too fast for the rate: the message gives the highest speed the rate allows and the lowest
    /// StepsPerSecond that would hold this one.
    /// </exception>
    public void SetWaveSpeed(float unitsPerSecond) => core.SetWaveSpeed(unitsPerSecond);

    /// <summary>Changes the fraction of a wave's height left after one second (0 to 1).</summary>
    /// <param name="keptPerSecond">The damping.</param>
    /// <exception cref="ArgumentException">Outside 0 to 1.</exception>
    public void SetDamping(float keptPerSecond) => core.SetDamping(keptPerSecond);

    /// <summary>Changes what the edges do (an absorbing band's width is kept between 1 and half the smaller side).</summary>
    /// <param name="edge">The edge.</param>
    public void SetEdge(WaveEdge edge) => core.SetEdge(edge);

    /// <summary>
    /// Shores and islands (<see cref="WaveMask" />): solid cells (1) hold the water at 0 and reflect waves exactly like a
    /// wall; values between 0 and 1 are shallows that damp waves (absorbing shores). Null removes the mask. Uploaded once
    /// per call.
    /// </summary>
    /// <param name="waveMask">The mask, or null.</param>
    /// <exception cref="ArgumentException">The mask's grid is not the field's.</exception>
    public void SetMask(WaveMask waveMask)
    {
        ThrowIfDisposed();
        core.SetMask(waveMask);
        GpuBuffer old = mask;
        mask = waveMask != null
            ? Context.CreateStorageBuffer<float>(waveMask.Cells, label)
            : Context.CreateBuffer(4, BufferUsage.Storage | BufferUsage.CopyDst, label);
        old.Dispose();
        CreateGroups();
    }

    /// <summary>Queues a drop, pressed at the next update that steps (at most <see cref="MaxDropsPerUpdate" /> per update; the rest wait).</summary>
    /// <param name="drop">The drop.</param>
    public void Drop(WaveDrop drop) => core.Drop(drop);

    /// <summary>
    /// Wake <paramref name="slot" /> (0 to <see cref="MaxWakes" /> - 1) follows <paramref name="wake" />; null stops it.
    /// Call it every frame with the moving thing's position. A wake that starts does not press a trough from where it last
    /// was.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="wake">The wake, or null.</param>
    /// <exception cref="ArgumentOutOfRangeException">The slot is out of range.</exception>
    public void SetWake(int slot, WaveWake? wake) => core.SetWake(slot, wake);

    /// <summary>
    /// Rain: <see cref="WaveRain.Rate" /> drops per simulated second at seeded places, sizes and depths; null stops it. The
    /// drops are numbered from the last reset, so the same seed and the same sequence of deltas give the same rain.
    /// </summary>
    /// <param name="rain">The rain, or null.</param>
    public void SetRain(WaveRain? rain) => core.SetRain(rain);

    /// <summary>
    /// A pointer goes down to stir the water (call it for a PRIMARY press only - a finger, a pen tip, the left mouse
    /// button): when no pointer stirs yet, it presses <see cref="WaveStir.Drop" /> at <paramref name="fieldPoint" /> and
    /// starts wake slot <see cref="MaxWakes" /> - 1 there. One pointer stirs at a time; another pointer's press is
    /// ignored. <paramref name="fieldPoint" /> is in field units, null when the press is off the water (the wake then
    /// starts where the pointer comes onto the water).
    /// </summary>
    /// <param name="pointerId">The pointer's id (any number the application uses to tell pointers apart).</param>
    /// <param name="fieldPoint">Where, in field units, or null off the water.</param>
    /// <param name="stir">How it stirs, or null for the defaults.</param>
    public void StirPress(int pointerId, Vector2? fieldPoint, WaveStir? stir = null) => core.StirPress(pointerId, fieldPoint, stir ?? new WaveStir());

    /// <summary>
    /// The stirring pointer moved: the wake follows it to <paramref name="fieldPoint" /> (null off the water: the wake stops
    /// and starts again where the pointer comes back). Moves of other pointers are ignored.
    /// </summary>
    /// <param name="pointerId">The pointer's id.</param>
    /// <param name="fieldPoint">Where, in field units, or null off the water.</param>
    /// <param name="stir">How it stirs, or null for the defaults.</param>
    public void StirMove(int pointerId, Vector2? fieldPoint, WaveStir? stir = null) => core.StirMove(pointerId, fieldPoint, stir ?? new WaveStir());

    /// <summary>The stirring pointer went up (or was cancelled): its wake stops. Releases of other pointers are ignored.</summary>
    /// <param name="pointerId">The pointer's id.</param>
    public void StirRelease(int pointerId) => core.StirRelease(pointerId);

    /// <summary>
    /// Steps the field by <paramref name="delta" /> CLOCK seconds in one compute pass of its own on
    /// <paramref name="frame" />, outside any render pass and before anything reads the surface this frame: the queued
    /// disturbances, then the steps the fixed rate calls for, then the picture. A delta of 0 (a paused clock, the first
    /// frame) records nothing and keeps the picture.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="delta">The clock seconds since the last update.</param>
    /// <exception cref="InvalidOperationException">Called a second time in the same frame.</exception>
    public void Update(GraphicsFrame frame, double delta)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        if (double.IsNaN(delta) || delta <= 0)
        {
            core.Idle();
            return;
        }

        if (lastFrame == frame.Id)
        {
            throw new InvalidOperationException("WaveField.Update was already called in this frame: call it once per frame (its uniform block is written once per frame).");
        }

        WaveUpdatePlan plan = core.Plan(delta);
        if (plan == null) return;
        lastFrame = frame.Id;
        WaveParams data = core.Params(plan);
        parameters.WriteValue(in data);
        Record(frame, plan.Steps, !plan.IsCalm);
    }

    /// <summary>
    /// Calm water again: records a clear of the heights and a fresh (flat) picture into <paramref name="frame" />; queued
    /// drops are discarded, wakes keep following but press nothing from where they were, and the rain starts over from its
    /// seed.
    /// </summary>
    /// <param name="frame">The frame (outside any pass).</param>
    public void Reset(GraphicsFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        frame.ClearBuffer(heights[0]);
        frame.ClearBuffer(heights[1]);
        core.Reset();
        WaveParams data = core.Params(new WaveUpdatePlan());
        parameters.WriteValue(in data);
        Record(frame, 0, false);
    }

    private protected override void ReleaseNative()
    {
        foreach (GpuBindGroup group in groups) group?.Dispose();
        Surface.Dispose();
        mask.Dispose();
        heights[0].Dispose();
        heights[1].Dispose();
        parameters.Dispose();
        publish.Dispose();
        step.Dispose();
        disturb.Dispose();
        layout.Dispose();
        shader.Dispose();
    }

    private GpuComputePipeline Pipeline(string entry) =>
        Context.CreateComputePipeline(shader).WithEntry(entry).WithBindGroupLayouts(layout).WithLabel(label + " " + entry).Build();

    /// <summary>The two bind groups: group i reads state i as the current heights and overwrites the other (the older state) with the next.</summary>
    private void CreateGroups()
    {
        for (int index = 0; index < 2; index++)
        {
            groups[index]?.Dispose();
            groups[index] = Context.CreateBindGroup(
                layout,
                label,
                BindingEntry.ForBuffer(0, parameters),
                BindingEntry.ForBuffer(1, heights[index]),
                BindingEntry.ForBuffer(2, heights[1 - index]),
                BindingEntry.ForBuffer(3, mask),
                BindingEntry.ForTexture(4, Surface));
        }
    }

    /// <summary>Records the disturbance, <paramref name="steps" /> steps and the picture into one compute pass.</summary>
    private void Record(GraphicsFrame frame, int steps, bool disturbFirst)
    {
        uint x = (uint)((core.Options.Columns + Workgroup - 1) / Workgroup);
        uint y = (uint)((core.Options.Rows + Workgroup - 1) / Workgroup);
        ComputePassOptions options = new ComputePassOptions { Label = label };
        using ComputePass pass = frame.BeginComputePass(in options);
        if (disturbFirst)
        {
            pass.SetPipeline(disturb);
            pass.SetBindGroup(0, groups[current]);
            pass.Dispatch(x, y);
        }

        if (steps > 0)
        {
            pass.SetPipeline(step);
            for (int index = 0; index < steps; index++)
            {
                pass.SetBindGroup(0, groups[current]);
                pass.Dispatch(x, y);
                current = 1 - current;
            }
        }

        pass.SetPipeline(publish);
        pass.SetBindGroup(0, groups[current]);
        pass.Dispatch(x, y);
    }
}
