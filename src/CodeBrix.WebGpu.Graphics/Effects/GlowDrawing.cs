using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Effects;

/// <summary>One instance record of the glow shader (48 bytes; the particle step writes the same layout).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GlowInstance : IEquatable<GlowInstance>
{
    /// <summary>The bytes of one record.</summary>
    public const int Size = 48;

    /// <summary>xyz: the centre in scene units; w: the size (the quad's width) in scene units.</summary>
    public Vector4 PositionSize;

    /// <summary>rgb: linear colour; a: opacity 0..1.</summary>
    public Vector4 Color;

    /// <summary>x: intensity; y: pulse rate (cycles per second); z: pulse depth 0..1; w: pulse phase (cycles). For particles yzw are the velocity.</summary>
    public Vector4 Pulse;

    /// <summary>A record.</summary>
    /// <param name="positionSize">The centre and size.</param>
    /// <param name="color">The colour and opacity.</param>
    /// <param name="pulse">The intensity and pulse (or velocity).</param>
    public GlowInstance(Vector4 positionSize, Vector4 color, Vector4 pulse)
    {
        PositionSize = positionSize;
        Color = color;
        Pulse = pulse;
    }

    /// <inheritdoc />
    public readonly bool Equals(GlowInstance other) => PositionSize == other.PositionSize && Color == other.Color && Pulse == other.Pulse;

    /// <inheritdoc />
    public override readonly bool Equals(object obj) => obj is GlowInstance other && Equals(other);

    /// <inheritdoc />
    public override readonly int GetHashCode() => HashCode.Combine(PositionSize, Color, Pulse);
}

/// <summary>The second instance stream of an oriented glow (24 bytes, read by <c>vs_oriented</c>): the axes the quad's corners are offset along, each times half the glow's size.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct GlowAxes(Vector3 Right, Vector3 Up)
{
    /// <summary>The bytes of one record.</summary>
    public const int Size = 24;
}

/// <summary>The glow shader's uniforms (240 bytes; one 256-byte dynamic-offset slot).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GlowGlobals
{
    /// <summary>The bytes of the record.</summary>
    public const int Size = 240;

    /// <summary>The camera's view matrix.</summary>
    public Matrix4x4 View;

    /// <summary>The camera's projection matrix.</summary>
    public Matrix4x4 Projection;

    /// <summary>Time, 1 = encode to sRGB, 1 = textured, 1 = particles (no pulse; the pulse's yzw are the velocity).</summary>
    public Vector4 Params;

    /// <summary>The near fade's start and end in glow sizes (end 0: off); the stretch's factor and longest length in sizes (0: off).</summary>
    public Vector4 Effects;

    /// <summary>The ambient's sky colour (view-space lit terms).</summary>
    public Vector4 AmbientSky;

    /// <summary>The ambient's ground colour.</summary>
    public Vector4 AmbientGround;

    /// <summary>The ambient's up direction in view space.</summary>
    public Vector4 AmbientUp;

    /// <summary>The direction the key light travels, in view space.</summary>
    public Vector4 LightDirection;

    /// <summary>The key light's colour times intensity; w: the exposure.</summary>
    public Vector4 LightColor;
}

/// <summary>The vertex entry point of a glow pipeline and the instance streams it reads.</summary>
internal enum GlowVertex
{
    /// <summary><c>vs_main</c>: camera-facing quads (the glow layer's glows, particles), the record alone.</summary>
    Facing,

    /// <summary><c>vs_lit</c>: camera-facing quads lit by the key light and the ambient (lit particles).</summary>
    Lit,

    /// <summary><c>vs_oriented</c>: quads fixed in the scene by the <see cref="GlowAxes" /> stream (oriented glows).</summary>
    Oriented,
}

/// <summary>How one glow draw looks: the blend, the shape texture (null: the round falloff), whether the instances are particles (no pulse), the near fade and the stretch as the shader reads them ((0, 0): off) and, for lit particles, the lighting.</summary>
/// <param name="Blend">The blend.</param>
/// <param name="Texture">The shape texture, or null.</param>
/// <param name="Particles">True for particle records.</param>
/// <param name="NearFade">The near fade's shader terms.</param>
/// <param name="Stretch">The stretch's shader terms.</param>
/// <param name="Lighting">The lighting of lit particles, or null.</param>
internal readonly record struct GlowLook(GlowBlend Blend, GpuTexture Texture, bool Particles, Vector2 NearFade, Vector2 Stretch, SceneLighting Lighting)
{
    /// <summary>A look with only a blend and a texture: no pulse change, no near fade, no stretch, unlit.</summary>
    /// <param name="blend">The blend.</param>
    /// <param name="texture">The texture, or null.</param>
    /// <returns>The look.</returns>
    public static GlowLook Plain(GlowBlend blend, GpuTexture texture) => new GlowLook(blend, texture, false, Vector2.Zero, Vector2.Zero, null);
}

/// <summary>
/// The drawing the glow layer and the particle system share: instanced quads from a buffer of <see cref="GlowInstance" />
/// records - camera-facing, camera-facing and lit, or fixed in the scene by a second stream of <see cref="GlowAxes" />
/// records -, one draw call per <see cref="Draw" />, with pipelines kept per target formats (sample count included), blend
/// and vertex entry point.
/// </summary>
internal sealed class GlowDrawing : IDisposable
{
    private const int KeptGroups = 4;

    private readonly GraphicsContext context;
    private readonly GpuShader shader;
    private readonly GpuBindGroupLayout globalsLayout;
    private readonly GpuBindGroupLayout textureLayout;
    private readonly GpuTexture white;
    private readonly GpuBindGroup whiteGroup;
    private readonly List<(GpuTexture Texture, GpuBindGroup Group)> textureGroups = new List<(GpuTexture, GpuBindGroup)>();
    private readonly Dictionary<(TargetFormats Formats, GlowBlend Blend, GlowVertex Vertex), GpuRenderPipeline> pipelines = new Dictionary<(TargetFormats, GlowBlend, GlowVertex), GpuRenderPipeline>();
    private readonly int slotSize;
    private GpuBuffer uniforms;
    private GpuBindGroup uniformGroup;
    private int capacity;
    private int slot;
    private long frameId = -1;

    /// <summary>The drawing, with its shader, layouts and the 1 x 1 white placeholder texture.</summary>
    /// <param name="context">The context.</param>
    /// <param name="label">The label of its objects.</param>
    public GlowDrawing(GraphicsContext context, string label)
    {
        this.context = context;
        shader = context.CreateShader(EffectShaders.Glow, label);
        globalsLayout = context.CreateBindGroupLayout(label, BindingLayoutEntry.Uniform(0, ShaderStage.Vertex | ShaderStage.Fragment, true, GlowGlobals.Size));
        textureLayout = context.CreateBindGroupLayout(label, BindingLayoutEntry.Texture(0, ShaderStage.Fragment), BindingLayoutEntry.Sampler(1, ShaderStage.Fragment));
        white = context.CreateTexture2D(1, 1, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, 1, label + " placeholder");
        white.WriteRgba(stackalloc byte[4] { 255, 255, 255, 255 });
        whiteGroup = context.CreateBindGroup(textureLayout, label, BindingEntry.ForTexture(0, white), BindingEntry.ForSampler(1, context.LinearClampSampler));
        slotSize = Math.Max(256, (int)context.Limits.MinUniformBufferOffsetAlignment);
        CreateUniforms(4);
    }

    /// <summary>The pipelines made so far.</summary>
    public int PipelineCount => pipelines.Count;

    /// <summary>The entry point for a draw: oriented when it has an axes stream (never lit), lit when it has a lighting, camera-facing otherwise.</summary>
    /// <param name="oriented">True with an axes stream.</param>
    /// <param name="lit">True with a lighting.</param>
    /// <returns>The entry point.</returns>
    public static GlowVertex Select(bool oriented, bool lit) => oriented ? GlowVertex.Oriented : lit ? GlowVertex.Lit : GlowVertex.Facing;

    /// <summary>The WGSL entry point's name.</summary>
    /// <param name="vertex">The entry point.</param>
    /// <returns>The name.</returns>
    public static string EntryPoint(GlowVertex vertex) => vertex switch
    {
        GlowVertex.Lit => "vs_lit",
        GlowVertex.Oriented => "vs_oriented",
        _ => "vs_main",
    };

    /// <summary>The vertex buffer slots: the instance record (locations 0 to 2), and for oriented quads the axes (locations 3 and 4).</summary>
    /// <param name="vertex">The entry point.</param>
    /// <returns>The layouts.</returns>
    public static VertexLayout[] Layouts(GlowVertex vertex)
    {
        VertexLayout record = VertexLayout.Describe(VertexStepMode.Instance, 0).Add(VertexFormat.Float32x4).Add(VertexFormat.Float32x4).Add(VertexFormat.Float32x4).Build(GlowInstance.Size);
        if (vertex != GlowVertex.Oriented) return new[] { record };
        return new[] { record, VertexLayout.Describe(VertexStepMode.Instance, 3).Add(VertexFormat.Float32x3).Add(VertexFormat.Float32x3).Build(GlowAxes.Size) };
    }

    /// <summary>The blend state of a pipeline: additive adds colour and keeps the target's alpha; transparent is premultiplied-alpha blending.</summary>
    /// <param name="blend">The blend.</param>
    /// <returns>The state.</returns>
    public static BlendState BlendStateOf(GlowBlend blend) => blend == GlowBlend.Transparent
        ? Presets.Blend(BlendPreset.PremultipliedAlpha).Value
        : BloomRenderer.AddKeepingAlpha;

    /// <summary>
    /// The glow shader's uniforms of a draw: the camera's matrices, the clock time, the sRGB encoding, the texture switch
    /// and the look's terms. The lighting's terms are in view space; with no lighting they are zero. AMBIENT: under
    /// <see cref="AmbientLighting.Hemisphere" /> the model renderer's hemisphere; under <see cref="AmbientLighting.Environment" />
    /// the flat <see cref="SceneLighting.AmbientColor" />. The KEY LIGHT: its direction (straight down when it has none) and
    /// colour times intensity. The EXPOSURE scales the whole lit colour.
    /// </summary>
    /// <param name="view">The view matrix.</param>
    /// <param name="projection">The projection matrix.</param>
    /// <param name="time">The clock time in seconds.</param>
    /// <param name="encode">True when the shader encodes sRGB.</param>
    /// <param name="look">The look.</param>
    /// <returns>The uniforms.</returns>
    public static GlowGlobals Globals(in Matrix4x4 view, in Matrix4x4 projection, float time, bool encode, in GlowLook look)
    {
        GlowGlobals globals = new GlowGlobals
        {
            View = view,
            Projection = projection,
            Params = new Vector4(time, encode ? 1f : 0f, look.Texture != null ? 1f : 0f, look.Particles ? 1f : 0f),
            Effects = new Vector4(look.NearFade.X, look.NearFade.Y, look.Stretch.X, look.Stretch.Y),
        };
        SceneLighting lighting = look.Lighting;
        if (lighting == null) return globals;
        Color4 sky = lighting.AmbientColor;
        Color4 ground = lighting.Ambient == AmbientLighting.Hemisphere ? lighting.AmbientGroundColor ?? sky : sky;
        Vector3 up = NormalizeOr(lighting.AmbientUp, Vector3.UnitY);
        Vector3 direction = NormalizeOr(lighting.LightDirection, -Vector3.UnitY);
        globals.AmbientSky = new Vector4(sky.R, sky.G, sky.B, 0f);
        globals.AmbientGround = new Vector4(ground.R, ground.G, ground.B, 0f);
        globals.AmbientUp = new Vector4(NormalizeOr(Vector3.TransformNormal(up, view), Vector3.Zero), 0f);
        globals.LightDirection = new Vector4(NormalizeOr(Vector3.TransformNormal(direction, view), Vector3.Zero), 0f);
        Color4 color = lighting.LightColor;
        float intensity = lighting.LightIntensity;
        globals.LightColor = new Vector4(color.R * intensity, color.G * intensity, color.B * intensity, lighting.Exposure);
        return globals;
    }

    /// <summary>
    /// Draws <paramref name="count" /> records of <paramref name="instances" /> from byte <paramref name="offset" /> into the
    /// pass, as seen through <paramref name="view" /> and <paramref name="projection" />, at clock <paramref name="time" />,
    /// as <paramref name="look" /> says (oriented when <paramref name="axes" /> is given). One instanced draw call.
    /// </summary>
    /// <param name="pass">The pass.</param>
    /// <param name="view">The view matrix.</param>
    /// <param name="projection">The projection matrix.</param>
    /// <param name="time">The clock time in seconds.</param>
    /// <param name="instances">The instance buffer.</param>
    /// <param name="offset">The byte offset of the first record.</param>
    /// <param name="count">The records.</param>
    /// <param name="axes">The axes buffer of oriented glows, or null.</param>
    /// <param name="axesOffset">The byte offset of the first record's axes.</param>
    /// <param name="look">The look.</param>
    public void Draw(RenderPass pass, in Matrix4x4 view, in Matrix4x4 projection, double time, GpuBuffer instances, ulong offset, int count, GpuBuffer axes, ulong axesOffset, in GlowLook look)
    {
        if (count <= 0) return;
        if (pass.Frame.Id != frameId)
        {
            frameId = pass.Frame.Id;
            slot = 0;
        }

        if (slot >= capacity) CreateUniforms(capacity * 2);
        RenderTargetView target = pass.Target;
        GlowGlobals globals = Globals(view, projection, (float)time, PbrModelRenderPath.NeedsShaderEncoding(target.ColorFormat), look);
        uint uniformOffset = (uint)(slot * slotSize);
        uniforms.WriteValue(in globals, uniformOffset);
        slot++;
        GlowVertex vertex = Select(axes != null, look.Lighting != null);
        GpuRenderPipeline pipeline = Pipeline(target.Formats, look.Blend, vertex);
        Span<uint> offsets = stackalloc uint[1] { uniformOffset };
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, uniformGroup, offsets);
        pass.SetBindGroup(1, look.Texture != null ? TextureGroup(look.Texture) : whiteGroup);
        pass.SetVertexBuffer(0, instances, offset, (ulong)count * GlowInstance.Size);
        if (axes != null) pass.SetVertexBuffer(1, axes, axesOffset, (ulong)count * GlowAxes.Size);
        pass.Draw(6, (uint)count);
    }

    /// <summary>Releases the drawing's GPU objects.</summary>
    public void Dispose()
    {
        foreach ((GpuTexture _, GpuBindGroup group) in textureGroups) group.Dispose();
        textureGroups.Clear();
        foreach (GpuRenderPipeline pipeline in pipelines.Values) pipeline.Dispose();
        pipelines.Clear();
        uniformGroup?.Dispose();
        uniforms?.Dispose();
        whiteGroup.Dispose();
        white.Dispose();
        textureLayout.Dispose();
        globalsLayout.Dispose();
        shader.Dispose();
    }

    private static Vector3 NormalizeOr(Vector3 value, Vector3 fallback)
    {
        float length = value.Length();
        return length > 1e-12f && float.IsFinite(length) ? value / length : fallback;
    }

    private void CreateUniforms(int slots)
    {
        // Work already recorded keeps the old buffer alive until it is submitted (WebGPU reference counting).
        uniformGroup?.Dispose();
        uniforms?.Dispose();
        uniforms = context.CreateBuffer((ulong)(slots * slotSize), BufferUsage.Uniform | BufferUsage.CopyDst, "glow");
        uniformGroup = context.CreateBindGroup(globalsLayout, "glow", BindingEntry.ForBuffer(0, uniforms, 0, GlowGlobals.Size));
        capacity = slots;
        slot = 0;
    }

    private GpuBindGroup TextureGroup(GpuTexture texture)
    {
        for (int index = textureGroups.Count - 1; index >= 0; index--)
        {
            if (textureGroups[index].Texture.IsDisposed)
            {
                textureGroups[index].Group.Dispose();
                textureGroups.RemoveAt(index);
            }
            else if (ReferenceEquals(textureGroups[index].Texture, texture))
            {
                return textureGroups[index].Group;
            }
        }

        GpuBindGroup group = context.CreateBindGroup(textureLayout, "glow texture", BindingEntry.ForTexture(0, texture), BindingEntry.ForSampler(1, context.LinearClampSampler));
        if (textureGroups.Count >= KeptGroups)
        {
            textureGroups[0].Group.Dispose();
            textureGroups.RemoveAt(0);
        }

        textureGroups.Add((texture, group));
        return group;
    }

    private GpuRenderPipeline Pipeline(TargetFormats formats, GlowBlend blend, GlowVertex vertex)
    {
        if (pipelines.TryGetValue((formats, blend, vertex), out GpuRenderPipeline pipeline)) return pipeline;
        RenderPipelineBuilder builder = context.CreateRenderPipeline(shader)
            .WithLabel("glow " + vertex + " " + formats.Color + " " + blend + (formats.IsMultisampled ? " x" + formats.SampleCount : string.Empty))
            .WithVertexEntry(EntryPoint(vertex));
        foreach (VertexLayout layout in Layouts(vertex)) builder.WithVertexBuffer(layout);
        builder.WithColorTarget(formats.Color, BlendStateOf(blend))
            .WithBindGroupLayouts(globalsLayout, textureLayout)
            .WithSampleCount(formats.SampleCount);

        // Tested against what is solid, never written: glows and particles hide behind surfaces and never hide each other.
        if (formats.HasDepth) builder.WithDepth(formats.Depth, DepthPreset.ReadOnly);
        pipeline = builder.Build();
        pipelines[(formats, blend, vertex)] = pipeline;
        return pipeline;
    }

    /// <summary>The glow shader's round falloff on the CPU (for tests): <c>(1 - r^2)^3</c> of the distance r from the centre in half-sizes, 0 from r = 1 on.</summary>
    /// <param name="r">The distance in half-sizes.</param>
    /// <returns>The falloff.</returns>
    internal static float Falloff(float r)
    {
        float f = MathF.Max(1f - (r * r), 0f);
        return f * f * f;
    }

    /// <summary>The glow shader's pulse on the CPU: 1 at the peak, <c>1 - depth</c> at the trough.</summary>
    /// <param name="rate">Cycles per second.</param>
    /// <param name="depth">The depth.</param>
    /// <param name="phase">The phase in cycles.</param>
    /// <param name="time">The time in seconds.</param>
    /// <returns>The factor.</returns>
    internal static float PulseFactor(float rate, float depth, float phase, float time)
    {
        float wave = 0.5f - (0.5f * MathF.Cos(MathF.Tau * ((rate * time) + phase)));
        return 1f - (Math.Clamp(depth, 0f, 1f) * wave);
    }

    /// <summary>The glow shader's near fade on the CPU: 0 up to <paramref name="start" /> glow sizes from the centre, 1 from <paramref name="end" /> on, a smooth step between.</summary>
    /// <param name="sizes">The distance in sizes.</param>
    /// <param name="start">The start.</param>
    /// <param name="end">The end.</param>
    /// <returns>The fade.</returns>
    internal static float NearFade(float sizes, float start, float end)
    {
        float t = Math.Clamp((sizes - start) / (end - start), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>The glow shader's <c>strength_of</c> on the CPU: intensity times the pulse (none for particles), times the near fade when it is on.</summary>
    /// <param name="pulse">The record's pulse.</param>
    /// <param name="viewPosition">The centre in view space.</param>
    /// <param name="size">The size.</param>
    /// <param name="globals">The uniforms.</param>
    /// <returns>The strength.</returns>
    internal static float StrengthOf(Vector4 pulse, Vector3 viewPosition, float size, in GlowGlobals globals)
    {
        float pulsing = globals.Params.W > 0.5f ? 1f : PulseFactor(pulse.Y, pulse.Z, pulse.W, globals.Params.X);
        float strength = MathF.Max(pulse.X, 0f) * pulsing;
        if (globals.Effects.Y > 0f) strength *= NearFade(viewPosition.Length() / MathF.Max(size, 1e-6f), globals.Effects.X, globals.Effects.Y);
        return strength;
    }

    /// <summary>The glow shader's <c>facing_offset</c> on the CPU: the camera-facing corner's offset in view space, stretched along the motion seen on the screen when the stretch is on.</summary>
    /// <param name="corner">The corner, -1..1.</param>
    /// <param name="viewPosition">The centre in view space.</param>
    /// <param name="size">The size.</param>
    /// <param name="velocity">The velocity in scene units.</param>
    /// <param name="globals">The uniforms.</param>
    /// <returns>The offset.</returns>
    internal static Vector2 FacingOffset(Vector2 corner, Vector3 viewPosition, float size, Vector3 velocity, in GlowGlobals globals)
    {
        float half = size * 0.5f;
        if (globals.Effects.W <= 0f) return corner * half;
        Vector3 v = Vector3.TransformNormal(velocity, globals.View);
        float depth = MathF.Max(-viewPosition.Z, 1e-4f);
        Vector2 seen = IsPerspective(globals) ? new Vector2(v.X, v.Y) + (new Vector2(viewPosition.X, viewPosition.Y) * (v.Z / depth)) : new Vector2(v.X, v.Y);
        float speed = seen.Length();
        Vector2 along = speed > 1e-6f ? seen / MathF.Max(speed, 1e-12f) : Vector2.UnitX;
        Vector2 across = new Vector2(-along.Y, along.X);
        float lengthAlong = Math.Clamp(size + (globals.Effects.Z * speed), size, globals.Effects.W * size);
        return (along * (corner.X * lengthAlong * 0.5f)) + (across * (corner.Y * half));
    }

    /// <summary>The glow shader's <c>lighting_at</c> on the CPU: the ambient's hemisphere and the key light's half-Lambert term on the normal that faces the camera from the particle, times the exposure.</summary>
    /// <param name="viewPosition">The particle in view space.</param>
    /// <param name="globals">The uniforms.</param>
    /// <returns>The light.</returns>
    internal static Vector3 LightingAt(Vector3 viewPosition, in GlowGlobals globals)
    {
        float toCamera = viewPosition.Length();
        Vector3 normal = IsPerspective(globals) && toCamera > 1e-6f ? -viewPosition / MathF.Max(toCamera, 1e-6f) : Vector3.UnitZ;
        Vector3 up = new Vector3(globals.AmbientUp.X, globals.AmbientUp.Y, globals.AmbientUp.Z);
        float t = Math.Clamp((Vector3.Dot(normal, up) * 0.5f) + 0.5f, 0f, 1f);
        Vector3 ambient = Vector3.Lerp(new Vector3(globals.AmbientGround.X, globals.AmbientGround.Y, globals.AmbientGround.Z), new Vector3(globals.AmbientSky.X, globals.AmbientSky.Y, globals.AmbientSky.Z), t);
        float wrap = (Vector3.Dot(normal, -new Vector3(globals.LightDirection.X, globals.LightDirection.Y, globals.LightDirection.Z)) * 0.5f) + 0.5f;
        return (ambient + (new Vector3(globals.LightColor.X, globals.LightColor.Y, globals.LightColor.Z) * (wrap * wrap))) * globals.LightColor.W;
    }

    /// <summary>True for a perspective projection (its w column is (0, 0, -1, 0)), as the shader tests it.</summary>
    private static bool IsPerspective(in GlowGlobals globals) => globals.Projection.M44 < 0.5f;
}
