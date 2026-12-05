using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Effects;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>How glows and particles combine with what is drawn.</summary>
public enum GlowBlend
{
    /// <summary>Light is ADDED to the target (order-independent; the target's alpha is kept). The glow layer's look, and the usual one for sparks, fire and magic.</summary>
    Additive = 0,

    /// <summary>Ordinary transparency: premultiplied colour blended OVER the target (smoke, dust). Not sorted: where such sprites overlap, the later one in the buffer covers the earlier.</summary>
    Transparent = 1,
}

/// <summary>
/// A pulse of a <see cref="Glow" />'s brightness, evaluated on the GPU from the clock time given to
/// <see cref="GlowLayer.Begin" />: a raised cosine that is at full brightness at the start of each cycle and at
/// <c>1 - Depth</c> halfway through.
/// </summary>
/// <param name="Rate">Cycles per second.</param>
/// <param name="Depth">How far the brightness dips, 0 (no pulse) to 1 (down to dark).</param>
/// <param name="Phase">Where in its cycle the pulse is at time 0, in cycles (0..1): glows with different phases pulse out of step.</param>
public readonly record struct GlowPulse(float Rate, float Depth, float Phase)
{
    /// <summary>The default pulse: once a second, half deep, phase 0.</summary>
    public GlowPulse()
        : this(1f, 0.5f, 0f)
    {
    }
}

/// <summary>
/// One glow: a round soft light seen from every side - brightest at its centre, falling smoothly to nothing at half its
/// size from the centre.
/// </summary>
/// <param name="Position">The centre, in scene units.</param>
/// <param name="Size">The width of the glow in scene units (it fades to nothing at half this distance from the centre).</param>
/// <param name="Color">The colour, LINEAR (not sRGB-encoded).</param>
/// <param name="Intensity">Multiplies the colour; above 1 on the HDR path makes the glow bright enough for bloom.</param>
public readonly record struct Glow(Vector3 Position, float Size, Vector3 Color, float Intensity)
{
    /// <summary>An optional pulse of the brightness (null: steady).</summary>
    public GlowPulse? Pulse { get; init; }

    /// <summary>The same glow with a pulse.</summary>
    /// <param name="pulse">The pulse.</param>
    /// <returns>The glow.</returns>
    public Glow WithPulse(GlowPulse pulse) => this with { Pulse = pulse };

    /// <summary>The instance record the shader reads.</summary>
    internal GlowInstance ToInstance()
    {
        GlowPulse pulse = Pulse ?? new GlowPulse(0f, 0f, 0f);
        return new GlowInstance(
            new Vector4(Position, MathF.Max(Size, 0f)),
            new Vector4(Vector3.Max(Color, Vector3.Zero), 1f),
            new Vector4(MathF.Max(Intensity, 0f), pulse.Rate, Math.Clamp(pulse.Depth, 0f, 1f), pulse.Phase));
    }
}

/// <summary>
/// How a glow added with <see cref="GlowLayer.AddOriented" /> faces: <see cref="Camera" /> (what
/// <see cref="GlowLayer.Add" /> draws; also <c>default</c>), or FIXED in the scene (<see cref="Fixed" />,
/// <see cref="Flat" />).
/// </summary>
public readonly record struct GlowFacing
{
    private GlowFacing(bool isFixed, Vector3 right, Vector3 up)
    {
        IsFixed = isFixed;
        Right = right;
        Up = up;
    }

    /// <summary>Facing the camera from every side, round - what <see cref="GlowLayer.Add" /> draws.</summary>
    public static GlowFacing Camera => default;

    /// <summary>True for a glow fixed in the scene; false for a camera-facing one.</summary>
    public bool IsFixed { get; }

    /// <summary>The direction of the glow's width, in scene units per half size (fixed glows only).</summary>
    public Vector3 Right { get; }

    /// <summary>The direction of the glow's height, in scene units per half size (fixed glows only; the top of the layer's texture is at its end).</summary>
    public Vector3 Up { get; }

    /// <summary>
    /// FIXED IN THE SCENE: the glow spans <paramref name="right" /> and <paramref name="up" /> from its centre, each times
    /// half its size, so it lies or stands where it is put and is seen at an angle. Unit axes give a glow as wide as a
    /// camera-facing one; LONGER OR SHORTER AXES STRETCH OR SQUEEZE IT (the round falloff becomes an ellipse). Seen from
    /// both sides; edge-on it vanishes. Axes that are not at right angles give a slanted shape; a zero axis draws nothing.
    /// </summary>
    /// <param name="right">The width direction.</param>
    /// <param name="up">The height direction.</param>
    /// <returns>The facing.</returns>
    public static GlowFacing Fixed(Vector3 right, Vector3 up) => new GlowFacing(true, right, up);

    /// <summary>
    /// A glow fixed flat across <paramref name="normal" /> (it faces along it; zero means +Y), its height
    /// <paramref name="aspect" /> times its width: <c>Flat(Vector3.UnitY, 1)</c> lies round on the ground (width along +X,
    /// height along -Z), <c>Flat(Vector3.UnitZ, 3)</c> stands upright facing +Z, three times as tall as it is wide (width
    /// along +X, height along +Y). Any normal that is not straight up or down gives an upright glow.
    /// </summary>
    /// <param name="normal">The direction the glow faces.</param>
    /// <param name="aspect">Height over width (negative counts as 0).</param>
    /// <returns>The facing.</returns>
    public static GlowFacing Flat(Vector3 normal, float aspect)
    {
        float length = normal.Length();
        normal = length > 1e-12f && float.IsFinite(length) ? normal / length : Vector3.UnitY;
        Vector3 right = MathF.Abs(normal.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        Vector3 up = Vector3.Normalize(Vector3.Cross(normal, right));
        return Fixed(right, up * MathF.Max(aspect, 0f));
    }

    /// <summary>The axes record of the second instance stream (fixed glows).</summary>
    internal GlowAxes Axes => new GlowAxes(Right, Up);
}

/// <summary>
/// The NEAR FADE of a <see cref="GlowLayer" />: a glow fades out as the camera comes close to it, so that a glow the
/// camera is inside does not wash over the whole view. Distances are the camera's distance from the glow's centre IN GLOW
/// SIZES (a 2-wide glow 3 units away is 1.5 sizes away): no change from <see cref="End" /> on, gone at
/// <see cref="Start" /> and closer, a smooth step between. One setting for the layer's camera-facing and oriented glows
/// alike.
/// </summary>
/// <param name="Start">Where the glow is gone, in sizes (at least 0). Default 0.5 (the camera at the glow's edge).</param>
/// <param name="End">Where the fade begins, in sizes (taken as just beyond Start when it is not). Default 2.</param>
public readonly record struct GlowNearFade(float Start, float End)
{
    /// <summary>The default near fade: gone at 0.5 sizes, untouched from 2.</summary>
    public GlowNearFade()
        : this(0.5f, 2f)
    {
    }

    /// <summary>The shader's terms: start at least 0, end beyond start (so end above 0 means "on").</summary>
    internal Vector2 ShaderTerms
    {
        get
        {
            float start = float.IsFinite(Start) && Start > 0f ? Start : 0f;
            float end = float.IsFinite(End) ? MathF.Max(End, start + 1e-3f) : start + 1e-3f;
            return new Vector2(start, end);
        }
    }
}

/// <summary>
/// SOFT ADDITIVE GLOWS IN THE 3D SCENE - lamps, sparks, markers, the light of windows at night. Used like the
/// <see cref="ModelRenderer" />: <see cref="Begin" /> with the pass, the camera and the clock time, <see cref="Add" /> each
/// glow, <see cref="End" /> - which draws every glow of the pair in ONE instanced draw call. Draw it after the opaque
/// parts and the skybox, alongside the blended parts (EndOpaque, skybox, EndBlended, glows).
/// </summary>
/// <remarks>
/// <para>
/// The look: round, brightest at the centre, a smooth falloff to zero, ADDED to what is there (order-independent; the
/// target's alpha is kept); or <see cref="Texture" /> gives every glow of the layer another shape (its colour and straight
/// alpha times the glow's colour, the texture's top at the top of the glow). Each glow faces the camera - or, added with
/// <see cref="AddOriented" />, lies or stands fixed in the scene, stretched as its <see cref="GlowFacing" /> says (those
/// are drawn in a second instanced draw). An opt-in NEAR FADE (<see cref="NearFade" />, off by default) fades glows the
/// camera comes close to. Glows are tested against the pass's depth (hidden behind solid things) and never write depth. A
/// pulse (<see cref="GlowPulse" />) is evaluated on the GPU from the time given to Begin - nothing reads a clock, so a
/// paused or seeked clock drives it. On the HDR path a glow's intensity above the bloom threshold makes it BLOOM
/// (<see cref="BloomRenderer" />).
/// </para>
/// <para>
/// Colour output follows the other renderers: linear values into float and sRGB targets, shader encoding into 8/10-bit
/// UNORM targets (where additive blending of encoded values is only approximate: prefer an sRGB or float target). Its
/// pipelines are kept per <see cref="TargetFormats" /> (sample count included): it draws at 1 and 4 samples.
/// </para>
/// <para>
/// LIMITS: where a glow meets a surface its edge is cut hard (no soft-particle depth read); a glow is a LOOK, not a light
/// - it lights nothing around it. Several layers, or several Begin/End pairs in one frame, each keep their glows in their
/// own region of the layer's buffer, started over when a new frame begins. Not thread-safe.
/// </para>
/// </remarks>
public sealed class GlowLayer : GraphicsResource
{
    /// <summary>The glows the buffer holds before it grows, when none is given.</summary>
    public const int DefaultCapacity = 256;

    private readonly GlowDrawing drawing;
    private readonly List<GlowInstance> glows = new List<GlowInstance>();
    private readonly List<GlowInstance> oriented = new List<GlowInstance>();
    private readonly List<GlowAxes> orientedAxes = new List<GlowAxes>();
    private GpuBuffer buffer;
    private int capacity;
    private int cursor;
    private GpuBuffer axesBuffer;
    private int axesCapacity;
    private int axesCursor;
    private long frameId = -1;
    private RenderPass beganPass;
    private double beganTime;
    private Matrix4x4 view;
    private Matrix4x4 projection;
    private int ignored;

    /// <summary>Creates a glow layer with room for <paramref name="capacity" /> glows (at least 16) per frame before its buffer grows.</summary>
    /// <param name="context">The context.</param>
    /// <param name="capacity">The initial capacity.</param>
    public GlowLayer(GraphicsContext context, int capacity = DefaultCapacity)
        : base(context, "glow layer")
    {
        this.capacity = Math.Max(capacity, 16);
        drawing = new GlowDrawing(context, "glow layer");
        buffer = context.CreateBuffer((ulong)(this.capacity * GlowInstance.Size), BufferUsage.Vertex | BufferUsage.CopyDst, "glow layer");
    }

    /// <summary>The near fade (null, the default: glows never fade near the camera). Applies from the next <see cref="End" />.</summary>
    public GlowNearFade? NearFade { get; set; }

    /// <summary>The shape texture every glow of the layer uses (null: the round falloff). Not owned by the layer.</summary>
    public GpuTexture Texture { get; set; }

    /// <summary>True between <see cref="Begin" /> and <see cref="End" />.</summary>
    public bool IsDrawing => beganPass != null;

    /// <summary>The glows the last <see cref="End" /> drew.</summary>
    public int LastGlowCount { get; private set; }

    /// <summary>The draw calls the last End recorded: 1 when it had glows (2 when some were camera-facing and some oriented), 0 when it had none.</summary>
    public int LastDrawCallCount { get; private set; }

    /// <summary>The pipelines made so far.</summary>
    internal int PipelineCount => drawing.PipelineCount;

    /// <summary>
    /// Starts collecting glows for <paramref name="renderPass" />, seen by <paramref name="camera" />, at the clock
    /// <paramref name="time" /> in seconds (what pulses are evaluated at; the application passes its own clock).
    /// </summary>
    /// <param name="renderPass">The pass the glows are drawn into.</param>
    /// <param name="camera">The camera (its matrices are taken now).</param>
    /// <param name="time">The clock time in seconds.</param>
    /// <exception cref="InvalidOperationException">The layer is already between Begin and End, or the pass has ended.</exception>
    public void Begin(RenderPass renderPass, Camera camera, double time)
    {
        ArgumentNullException.ThrowIfNull(renderPass);
        ArgumentNullException.ThrowIfNull(camera);
        ThrowIfDisposed();
        if (beganPass != null) throw new InvalidOperationException("The glow layer is already drawing; call End before Begin again.");
        if (renderPass.IsEnded) throw new InvalidOperationException("The render pass has ended.");
        if (renderPass.Frame.Id != frameId)
        {
            frameId = renderPass.Frame.Id;
            cursor = 0;
            axesCursor = 0;
        }

        glows.Clear();
        oriented.Clear();
        orientedAxes.Clear();

        // Glows added outside Begin/End are counted until the next End reports them (not reset here).
        view = camera.ViewMatrix;
        projection = camera.GetProjectionMatrix(renderPass.Target.AspectRatio);
        beganTime = time;
        beganPass = renderPass;
    }

    /// <summary>Adds a camera-facing glow (one of size or intensity 0 or less draws nothing). Outside Begin/End it is ignored, and the next End reports it.</summary>
    /// <param name="glow">The glow.</param>
    public void Add(in Glow glow)
    {
        if (beganPass == null)
        {
            ignored++;
            return;
        }

        if (glow.Size > 0f && glow.Intensity > 0f) glows.Add(glow.ToInstance());
    }

    /// <summary>
    /// Adds a glow that faces as <paramref name="facing" /> says: <see cref="GlowFacing.Camera" /> is <see cref="Add" />;
    /// a fixed facing lies or stands fixed in the scene, stretched by its axes. Oriented glows are drawn after the
    /// camera-facing ones of the pair, in one more instanced draw. Outside Begin/End it is ignored, and the next End
    /// reports it.
    /// </summary>
    /// <param name="glow">The glow.</param>
    /// <param name="facing">How it faces.</param>
    public void AddOriented(in Glow glow, GlowFacing facing)
    {
        if (!facing.IsFixed)
        {
            Add(glow);
            return;
        }

        if (beganPass == null)
        {
            ignored++;
            return;
        }

        if (glow.Size > 0f && glow.Intensity > 0f)
        {
            oriented.Add(glow.ToInstance());
            orientedAxes.Add(facing.Axes);
        }
    }

    /// <summary>Adds several camera-facing glows.</summary>
    /// <param name="glows">The glows.</param>
    public void AddAll(IEnumerable<Glow> glows)
    {
        ArgumentNullException.ThrowIfNull(glows);
        foreach (Glow glow in glows) Add(glow);
    }

    /// <summary>Draws the glows added since <see cref="Begin" /> into the pass Begin was given: one instanced draw for the camera-facing glows, one for the oriented ones.</summary>
    /// <exception cref="InvalidOperationException">Begin was not called, the pass has ended, or glows were added outside Begin/End (they were not drawn; the others were).</exception>
    public void End()
    {
        ThrowIfDisposed();
        RenderPass pass = beganPass;
        if (pass == null) throw new InvalidOperationException("The glow layer's End was called without Begin; call Begin(pass, camera, time) first.");
        beganPass = null;
        LastGlowCount = 0;
        LastDrawCallCount = 0;
        int skipped = ignored;
        ignored = 0;
        if (pass.IsEnded) throw new InvalidOperationException("The render pass ended before the glow layer's End; end the layer inside the pass Begin was given.");
        int count = glows.Count;
        int orientedCount = oriented.Count;
        if (count + orientedCount > 0)
        {
            int needed = cursor + count + orientedCount;
            if (needed > capacity)
            {
                // Work already recorded keeps the old buffer alive until it is submitted.
                capacity = Math.Max((int)BitOperations.RoundUpToPowerOf2((uint)needed), capacity * 2);
                buffer.Dispose();
                buffer = Context.CreateBuffer((ulong)(capacity * GlowInstance.Size), BufferUsage.Vertex | BufferUsage.CopyDst, "glow layer");
                cursor = 0;
            }

            GlowLook look = GlowLook.Plain(GlowBlend.Additive, Texture) with { NearFade = NearFade?.ShaderTerms ?? Vector2.Zero };
            if (count > 0)
            {
                ulong offset = (ulong)(cursor * GlowInstance.Size);
                buffer.Write<GlowInstance>(CollectionsMarshal.AsSpan(glows), offset);
                drawing.Draw(pass, view, projection, beganTime, buffer, offset, count, null, 0, look);
                cursor += count;
                LastDrawCallCount++;
            }

            if (orientedCount > 0)
            {
                int axesNeeded = axesCursor + orientedCount;
                if (axesBuffer == null || axesNeeded > axesCapacity)
                {
                    axesCapacity = Math.Max(Math.Max((int)BitOperations.RoundUpToPowerOf2((uint)axesNeeded), axesCapacity * 2), 16);
                    axesBuffer?.Dispose();
                    axesBuffer = Context.CreateBuffer((ulong)(axesCapacity * GlowAxes.Size), BufferUsage.Vertex | BufferUsage.CopyDst, "glow layer axes");
                    axesCursor = 0;
                }

                ulong offset = (ulong)(cursor * GlowInstance.Size);
                ulong axesOffset = (ulong)(axesCursor * GlowAxes.Size);
                buffer.Write<GlowInstance>(CollectionsMarshal.AsSpan(oriented), offset);
                axesBuffer.Write<GlowAxes>(CollectionsMarshal.AsSpan(orientedAxes), axesOffset);
                drawing.Draw(pass, view, projection, beganTime, buffer, offset, orientedCount, axesBuffer, axesOffset, look);
                cursor += orientedCount;
                axesCursor += orientedCount;
                LastDrawCallCount++;
            }

            LastGlowCount = count + orientedCount;
        }

        if (skipped > 0) throw new InvalidOperationException(skipped + " glow(s) were added outside Begin/End and were not drawn; add glows between Begin and End.");
    }

    private protected override void ReleaseNative()
    {
        drawing.Dispose();
        axesBuffer?.Dispose();
        buffer?.Dispose();
    }
}
