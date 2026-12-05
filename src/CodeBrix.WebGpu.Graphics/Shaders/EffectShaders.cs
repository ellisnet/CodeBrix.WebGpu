namespace CodeBrix.WebGpu.Graphics.Shaders;

/// <summary>
/// The WGSL of the effect renderers: the glow layer (also how particles are drawn), bloom and the particle system's
/// compute step. Copied verbatim from the shader files of the WebPlatform graphics crate, which are the master copy;
/// change them there first. No renderer of this library uses them yet: <c>EffectShadersTests</c> compiles each one on
/// the shipped engine.
/// </summary>
internal static class EffectShaders
{
    /// <summary>
    /// The glow layer's instanced quads (also how particles are drawn): vertex entry points <c>vs_main</c>
    /// (camera-facing), <c>vs_lit</c> (camera-facing and lit) and <c>vs_oriented</c> (fixed in the scene by a second
    /// instance stream of axes), fragment entry point <c>fs_main</c>.
    /// </summary>
    public const string Glow = @"
// The glow layer's and the particle system's drawing (Not in C#): one quad per instance, all
// instances of a draw in one instanced draw. Instance record (48 bytes, three vec4): position +
// size (scene units, the quad's width), linear colour + opacity, and intensity, pulse rate (cycles
// per second), pulse depth (0..1), pulse phase (cycles) - for particles (params.w = 1) the pulse's
// yzw are the particle's velocity instead (scene units per second) and there is no pulse.
// Three vertex entry points, one per pipeline: vs_main (camera-facing, as it has always been),
// vs_lit (camera-facing, lit by the key light and the ambient) and vs_oriented (a quad fixed in the
// scene by a right and an up axis, from a second instance stream of 24 bytes: right.xyz, up.xyz).

struct Globals {
    view: mat4x4<f32>,
    projection: mat4x4<f32>,
    // x: clock time in seconds; y: 1 = encode to sRGB in the shader; z: 1 = shape from the
    // texture instead of the round falloff; w: 1 = the instances are particles (no pulse; the
    // pulse's yzw are the velocity).
    params: vec4<f32>,
    // x, y: the near fade's start and end, in glow sizes of the camera's distance from the
    // centre (y = 0: no near fade); z: the stretch's seconds of motion; w: the stretch's longest
    // length in sizes (0: no stretch).
    effects: vec4<f32>,
    // vs_lit only, all in VIEW space: the ambient's sky and ground colours, the up direction of
    // the ambient's hemisphere, the direction the key light travels (unit), the key light's colour
    // times its intensity (w: the lighting's exposure, which scales the lit result as the model
    // renderer's does).
    ambient_sky: vec4<f32>,
    ambient_ground: vec4<f32>,
    ambient_up: vec4<f32>,
    light_direction: vec4<f32>,
    light_color: vec4<f32>,
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(1) @binding(0) var shape_texture: texture_2d<f32>;
@group(1) @binding(1) var shape_sampler: sampler;

struct VertexOutput {
    @builtin(position) clip: vec4<f32>,
    // The corner of the quad, -1..1 on both axes.
    @location(0) corner: vec2<f32>,
    // Linear colour times intensity and pulse; alpha = opacity.
    @location(1) color: vec4<f32>,
};

fn quad_corner(index: u32) -> vec2<f32> {
    // Two triangles, counter-clockwise: (-1,-1) (1,-1) (1,1) / (-1,-1) (1,1) (-1,1).
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(-1.0, -1.0), vec2<f32>(1.0, -1.0), vec2<f32>(1.0, 1.0),
        vec2<f32>(-1.0, -1.0), vec2<f32>(1.0, 1.0), vec2<f32>(-1.0, 1.0));
    return corners[index % 6u];
}

// 1 at the pulse's peak, 1 - depth at its trough; a raised cosine over each cycle.
fn pulse_factor(rate: f32, depth: f32, phase: f32, time: f32) -> f32 {
    let wave = 0.5 - 0.5 * cos(6.28318530718 * (rate * time + phase));
    return 1.0 - clamp(depth, 0.0, 1.0) * wave;
}

// The round soft shape: 1 at the centre, falling smoothly to exactly 0 at the quad's inscribed
// circle (r = 1) with a flat edge, (1 - r^2)^3.
fn glow_falloff(corner: vec2<f32>) -> f32 {
    let f = max(1.0 - dot(corner, corner), 0.0);
    return f * f * f;
}

fn encode_srgb(value: vec3<f32>) -> vec3<f32> {
    let c = clamp(value, vec3<f32>(0.0), vec3<f32>(1.0));
    let low = c * 12.92;
    let high = 1.055 * pow(c, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return select(high, low, c <= vec3<f32>(0.0031308));
}

// The near fade: 0 up to `start` glow sizes from the centre, 1 from `end` on, a smooth step
// between (the CPU makes end > start).
fn near_fade(sizes: f32, start: f32, end: f32) -> f32 {
    let t = clamp((sizes - start) / (end - start), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

// Intensity times the pulse (none for particles), times the near fade when it is on.
fn strength_of(pulse: vec4<f32>, view_position: vec3<f32>, size: f32) -> f32 {
    let pulsing = select(pulse_factor(pulse.y, pulse.z, pulse.w, globals.params.x), 1.0, globals.params.w > 0.5);
    var strength = max(pulse.x, 0.0) * pulsing;
    if (globals.effects.y > 0.0) {
        strength = strength * near_fade(length(view_position) / max(size, 1e-6), globals.effects.x, globals.effects.y);
    }
    return strength;
}

fn is_perspective() -> bool {
    return globals.projection[3][3] < 0.5;
}

// The camera-facing corner's offset in view space: a square of the size, or - with the stretch on
// - longer along the particle's motion as seen on the screen (`velocity` in scene units).
fn facing_offset(corner: vec2<f32>, view_position: vec3<f32>, size: f32, velocity: vec3<f32>) -> vec2<f32> {
    let half = size * 0.5;
    if (globals.effects.w <= 0.0) {
        return corner * half;
    }
    let v = (globals.view * vec4<f32>(velocity, 0.0)).xyz;
    let depth = max(-view_position.z, 1e-4);
    let seen = select(v.xy, v.xy + view_position.xy * (v.z / depth), is_perspective());
    let speed = length(seen);
    let along = select(vec2<f32>(1.0, 0.0), seen / max(speed, 1e-12), speed > 1e-6);
    let across = vec2<f32>(-along.y, along.x);
    let length_along = clamp(size + globals.effects.z * speed, size, globals.effects.w * size);
    return along * (corner.x * length_along * 0.5) + across * (corner.y * half);
}

// The light on a camera-facing particle: the ambient's hemisphere and the key light's half-Lambert
// term ((n.l / 2 + 1/2)^2), on the normal that faces the camera from the particle, times the
// exposure.
fn lighting_at(view_position: vec3<f32>) -> vec3<f32> {
    let to_camera = length(view_position);
    let normal = select(vec3<f32>(0.0, 0.0, 1.0), -view_position / max(to_camera, 1e-6), is_perspective() && to_camera > 1e-6);
    let t = clamp(dot(normal, globals.ambient_up.xyz) * 0.5 + 0.5, 0.0, 1.0);
    let ambient = mix(globals.ambient_ground.rgb, globals.ambient_sky.rgb, t);
    let wrap = dot(normal, -globals.light_direction.xyz) * 0.5 + 0.5;
    return (ambient + globals.light_color.rgb * (wrap * wrap)) * globals.light_color.w;
}

fn facing_vertex(index: u32, position_size: vec4<f32>, color: vec4<f32>, pulse: vec4<f32>, lit: bool) -> VertexOutput {
    let corner = quad_corner(index);
    // Camera-facing: the corner is offset in view space, so the quad always faces the camera
    // (also under an orthographic projection). A size of 0 collapses the quad: nothing is drawn.
    let view_position = globals.view * vec4<f32>(position_size.xyz, 1.0);
    let offset = vec4<f32>(facing_offset(corner, view_position.xyz, position_size.w, pulse.yzw), 0.0, 0.0);
    var output: VertexOutput;
    output.clip = globals.projection * (view_position + offset);
    output.corner = corner;
    let strength = strength_of(pulse, view_position.xyz, position_size.w);
    var rgb = max(color.rgb, vec3<f32>(0.0)) * strength;
    if (lit) {
        rgb = rgb * lighting_at(view_position.xyz);
    }
    output.color = vec4<f32>(rgb, clamp(color.a, 0.0, 1.0));
    return output;
}

@vertex
fn vs_main(@builtin(vertex_index) index: u32, @location(0) position_size: vec4<f32>, @location(1) color: vec4<f32>, @location(2) pulse: vec4<f32>) -> VertexOutput {
    return facing_vertex(index, position_size, color, pulse, false);
}

@vertex
fn vs_lit(@builtin(vertex_index) index: u32, @location(0) position_size: vec4<f32>, @location(1) color: vec4<f32>, @location(2) pulse: vec4<f32>) -> VertexOutput {
    return facing_vertex(index, position_size, color, pulse, true);
}

@vertex
fn vs_oriented(@builtin(vertex_index) index: u32, @location(0) position_size: vec4<f32>, @location(1) color: vec4<f32>, @location(2) pulse: vec4<f32>, @location(3) right: vec3<f32>, @location(4) up: vec3<f32>) -> VertexOutput {
    let corner = quad_corner(index);
    // Fixed in the scene: the corner is offset along the glow's own axes (their lengths stretch
    // it), so the quad lies or stands where it was put and is seen at an angle.
    let half = position_size.w * 0.5;
    let world = position_size.xyz + (right * corner.x + up * corner.y) * half;
    let view_position = globals.view * vec4<f32>(position_size.xyz, 1.0);
    var output: VertexOutput;
    output.clip = globals.projection * (globals.view * vec4<f32>(world, 1.0));
    output.corner = corner;
    let strength = strength_of(pulse, view_position.xyz, position_size.w);
    output.color = vec4<f32>(max(color.rgb, vec3<f32>(0.0)) * strength, clamp(color.a, 0.0, 1.0));
    return output;
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    // The texture's texel at this corner (top of the texture at the top of the quad), as
    // premultiplied colour; or the round falloff.
    let uv = vec2<f32>(input.corner.x * 0.5 + 0.5, 0.5 - input.corner.y * 0.5);
    let texel = textureSample(shape_texture, shape_sampler, uv);
    let falloff = glow_falloff(input.corner);
    let shape = select(vec4<f32>(falloff), vec4<f32>(texel.rgb * texel.a, texel.a), globals.params.z > 0.5);
    let alpha = shape.a * input.color.a;
    var rgb = input.color.rgb * shape.rgb * input.color.a;
    if (globals.params.y > 0.5) {
        rgb = encode_srgb(rgb);
    }
    // Premultiplied: the additive pipeline adds rgb (and keeps the target's alpha); the
    // transparent pipeline blends it over what is there.
    return vec4<f32>(rgb, alpha);
}
";

    /// <summary>Bloom's steps: <c>vs_main</c> (a full-screen triangle) with <c>fs_bright</c>, <c>fs_down</c> and <c>fs_up</c>.</summary>
    public const string Bloom = @"
// Bloom on the HDR path (Not in C#): a bright pass with a soft knee into the first (half-size)
// level of a chain, a 13-tap downsample into each smaller level, a 3 x 3 tent upsample added
// back up the chain, and the largest level added to the scene. One full-screen triangle per step.

struct Params {
    // x: threshold; y: soft knee (0..1, a fraction of the threshold); z: scale of what is
    // written (the composite's intensity / levels; 1 otherwise); w: unused.
    params: vec4<f32>,
    // xy: one texel of the source; zw: 1 / the destination's size in pixels.
    texel: vec4<f32>,
};

@group(0) @binding(0) var<uniform> bloom: Params;
@group(0) @binding(1) var source: texture_2d<f32>;
@group(0) @binding(2) var source_sampler: sampler;

@vertex
fn vs_main(@builtin(vertex_index) index: u32) -> @builtin(position) vec4<f32> {
    let uv = vec2<f32>(f32((index << 1u) & 2u), f32(index & 2u));
    return vec4<f32>(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
}

// One tap; values are kept finite (half-float infinities and NaNs would spread over the screen).
fn tap(uv: vec2<f32>) -> vec3<f32> {
    let c = textureSampleLevel(source, source_sampler, uv, 0.0).rgb;
    return clamp(select(c, vec3<f32>(0.0), c != c), vec3<f32>(0.0), vec3<f32>(60000.0));
}

// The 13-tap downsample (a 4 x 4 texel box with overlapping 2 x 2 boxes weighted towards the
// centre): smooth, and stable under motion.
fn downsample(uv: vec2<f32>) -> vec3<f32> {
    let t = bloom.texel.xy;
    let a = tap(uv + t * vec2<f32>(-2.0, -2.0));
    let b = tap(uv + t * vec2<f32>(0.0, -2.0));
    let c = tap(uv + t * vec2<f32>(2.0, -2.0));
    let d = tap(uv + t * vec2<f32>(-1.0, -1.0));
    let e = tap(uv + t * vec2<f32>(1.0, -1.0));
    let f = tap(uv + t * vec2<f32>(-2.0, 0.0));
    let g = tap(uv);
    let h = tap(uv + t * vec2<f32>(2.0, 0.0));
    let i = tap(uv + t * vec2<f32>(-1.0, 1.0));
    let j = tap(uv + t * vec2<f32>(1.0, 1.0));
    let k = tap(uv + t * vec2<f32>(-2.0, 2.0));
    let l = tap(uv + t * vec2<f32>(0.0, 2.0));
    let m = tap(uv + t * vec2<f32>(2.0, 2.0));
    return (d + e + i + j) * 0.125 + (a + c + k + m) * 0.03125 + (b + f + h + l) * 0.0625 + g * 0.125;
}

// The 3 x 3 tent upsample (weights 1 2 1 / 2 4 2 / 1 2 1, over 16), one source texel apart.
fn upsample(uv: vec2<f32>) -> vec3<f32> {
    let t = bloom.texel.xy;
    var sum = tap(uv) * 4.0;
    sum += (tap(uv + vec2<f32>(-t.x, 0.0)) + tap(uv + vec2<f32>(t.x, 0.0)) + tap(uv + vec2<f32>(0.0, -t.y)) + tap(uv + vec2<f32>(0.0, t.y))) * 2.0;
    sum += tap(uv + vec2<f32>(-t.x, -t.y)) + tap(uv + vec2<f32>(t.x, -t.y)) + tap(uv + vec2<f32>(-t.x, t.y)) + tap(uv + vec2<f32>(t.x, t.y));
    return sum * (1.0 / 16.0);
}

// The bright pass: what lies above the threshold, eased in over the soft knee (a quadratic from
// threshold - knee to threshold + knee, then linear), so there is no hard edge where bloom starts.
fn bright(color: vec3<f32>) -> vec3<f32> {
    let threshold = bloom.params.x;
    let knee = threshold * clamp(bloom.params.y, 0.0, 1.0);
    let brightness = max(color.r, max(color.g, color.b));
    var soft = clamp(brightness - threshold + knee, 0.0, 2.0 * knee);
    soft = soft * soft / (4.0 * knee + 1e-5);
    let contribution = max(soft, brightness - threshold) / max(brightness, 1e-5);
    return color * contribution;
}

fn destination_uv(position: vec4<f32>) -> vec2<f32> {
    return position.xy * bloom.texel.zw;
}

@fragment
fn fs_bright(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    return vec4<f32>(bright(downsample(destination_uv(position))), 1.0);
}

@fragment
fn fs_down(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    return vec4<f32>(downsample(destination_uv(position)), 1.0);
}

// Added (blend one + one) to the level above; also the composite into the scene, scaled. The
// alpha written is 0 and the pipelines keep the destination's alpha.
@fragment
fn fs_up(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    return vec4<f32>(upsample(destination_uv(position)) * bloom.params.z, 0.0);
}
";

    /// <summary>The particle system's compute step: entry point <c>step_particles</c>.</summary>
    public const string Particles = @"
// The particle system's step (Not in C#): one invocation per particle slot. Slots in the spawn
// range are given new particles, every other live particle is moved and aged, and each slot's
// glow-instance record (the glow shader's layout, the velocity in the pulse's yzw) is written for
// drawing. The spawn range is shared by the emitters that spawn in this step: each has a record
// with its first order in the range (the prefix sum of the counts before it) and its count, and a
// spawned slot finds its emitter by a binary search of those firsts. The arithmetic is the crate's
// effects/particle_math.rs (the same formulas; the random bits exactly): keep the two in step.

struct Params {
    forces: vec4<f32>,
    size: vec4<f32>,
    birth: vec4<f32>,
    death: vec4<f32>,
    step: vec4<f32>,
    // First slot, count (of every emitter together), index of the first spawned particle, seed.
    spawn: vec4<u32>,
    // x: capacity; y: the emitter records of this step (those that spawn).
    counts: vec4<u32>,
};

struct Emitter {
    // xyz: the centre now; w: the shape (0 point, 1 sphere, 2 box, 3 cone).
    center: vec4<f32>,
    previous: vec4<f32>,
    direction: vec4<f32>,
    shape: vec4<f32>,
    speed_life: vec4<f32>,
    // x: the emitter's first order in the spawn range; y: its count.
    spawn: vec4<u32>,
};

struct Particle {
    position_age: vec4<f32>,
    velocity_life: vec4<f32>,
};

struct Instance {
    position_size: vec4<f32>,
    color: vec4<f32>,
    pulse: vec4<f32>,
};

@group(0) @binding(0) var<uniform> p: Params;
@group(0) @binding(1) var<storage, read_write> particles: array<Particle>;
@group(0) @binding(2) var<storage, read_write> instances: array<Instance>;
@group(0) @binding(3) var<storage, read> emitters: array<Emitter>;

const PI: f32 = 3.14159265358979;
const TAU: f32 = 6.28318530718;

fn pcg(value: u32) -> u32 {
    let state = value * 747796405u + 2891336453u;
    let word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

fn random(seed: u32, index: u32, dimension: u32) -> f32 {
    let h = pcg(pcg(index ^ pcg(seed)) ^ (dimension * 0x9E3779B9u));
    return f32(h >> 8u) * (1.0 / 16777216.0);
}

struct Basis {
    t: vec3<f32>,
    b: vec3<f32>,
};

fn basis(axis: vec3<f32>) -> Basis {
    let sign = select(-1.0, 1.0, axis.z >= 0.0);
    let a = -1.0 / (sign + axis.z);
    let b = axis.x * axis.y * a;
    return Basis(vec3<f32>(1.0 + sign * axis.x * axis.x * a, sign * b, -sign * axis.x), vec3<f32>(b, sign + axis.y * axis.y * a, -axis.y));
}

fn direction_in_cone(axis: vec3<f32>, spread: f32, u: f32, v: f32) -> vec3<f32> {
    let cos_theta = 1.0 + (cos(clamp(spread, 0.0, PI)) - 1.0) * u;
    let sin_theta = sqrt(max(1.0 - cos_theta * cos_theta, 0.0));
    let phi = TAU * v;
    let frame = basis(axis);
    return frame.t * (sin_theta * cos(phi)) + frame.b * (sin_theta * sin(phi)) + axis * cos_theta;
}

fn sample_position(e: Emitter, center: vec3<f32>, axis: vec3<f32>, r0: f32, r1: f32, r2: f32) -> vec3<f32> {
    let kind = u32(e.center.w + 0.5);
    switch kind {
        case 1u: {
            return center + direction_in_cone(vec3<f32>(0.0, 1.0, 0.0), PI, r0, r1) * (max(e.shape.x, 0.0) * pow(r2, 1.0 / 3.0));
        }
        case 2u: {
            return center + vec3<f32>(2.0 * r0 - 1.0, 2.0 * r1 - 1.0, 2.0 * r2 - 1.0) * max(e.shape.xyz, vec3<f32>(0.0));
        }
        case 3u: {
            let frame = basis(axis);
            let distance = max(e.shape.x, 0.0) * sqrt(r0);
            let angle = TAU * r1;
            return center + (frame.t * cos(angle) + frame.b * sin(angle)) * distance;
        }
        default: {
            return center;
        }
    }
}

struct Motion {
    position: vec3<f32>,
    velocity: vec3<f32>,
};

fn integrate(position: vec3<f32>, velocity: vec3<f32>, dt: f32) -> Motion {
    let v = (velocity + p.forces.xyz * dt) * exp(-max(p.forces.w, 0.0) * dt);
    return Motion(position + v * dt, v);
}

// The emitter record of the spawn order `order`: the last whose first order is at most `order`
// (records with no particles are never written, so it is the one whose range holds it).
fn find_emitter(order: u32) -> u32 {
    var low = 0u;
    var high = p.counts.y;
    loop {
        if (low >= high) {
            break;
        }
        let middle = (low + high) / 2u;
        if (emitters[middle].spawn.x <= order) {
            low = middle + 1u;
        } else {
            high = middle;
        }
    }
    return max(low, 1u) - 1u;
}

fn spawn(index: u32, total_order: u32, dt: f32) -> Particle {
    let e = emitters[find_emitter(total_order)];
    let order = total_order - e.spawn.x;
    let count = e.spawn.y;
    let seed = p.spawn.w;
    let birth = (f32(order) + 0.5) / f32(max(count, 1u));
    let center = mix(e.previous.xyz, e.center.xyz, birth);
    let axis = e.direction.xyz;
    let position = sample_position(e, center, axis, random(seed, index, 0u), random(seed, index, 1u), random(seed, index, 2u));
    let direction = direction_in_cone(axis, e.direction.w, random(seed, index, 3u), random(seed, index, 4u));
    let velocity = direction * (e.speed_life.x + (e.speed_life.y - e.speed_life.x) * random(seed, index, 5u));
    let lifetime = max(e.speed_life.z + (e.speed_life.w - e.speed_life.z) * random(seed, index, 6u), 1e-3);
    let remaining = dt * (1.0 - birth);
    let motion = integrate(position, velocity, remaining);
    return Particle(vec4<f32>(motion.position, remaining), vec4<f32>(motion.velocity, lifetime));
}

@compute @workgroup_size(64)
fn step_particles(@builtin(global_invocation_id) id: vec3<u32>) {
    let capacity = p.counts.x;
    let slot = id.x;
    if (slot >= capacity) {
        return;
    }
    let dt = p.step.x;
    var particle = particles[slot];
    let order = (slot + capacity - p.spawn.x) % capacity;
    let count = p.spawn.y;
    if (order < count) {
        particle = spawn(p.spawn.z + order, order, dt);
    } else if (particle.velocity_life.w > 0.0 && particle.position_age.w < particle.velocity_life.w) {
        let motion = integrate(particle.position_age.xyz, particle.velocity_life.xyz, dt);
        particle.position_age = vec4<f32>(motion.position, particle.position_age.w + dt);
        particle.velocity_life = vec4<f32>(motion.velocity, particle.velocity_life.w);
    }
    particles[slot] = particle;

    var instance: Instance;
    let alive = particle.velocity_life.w > 0.0 && particle.position_age.w < particle.velocity_life.w;
    if (alive) {
        let t = clamp(particle.position_age.w / particle.velocity_life.w, 0.0, 1.0);
        let size = max(p.size.x + (p.size.y - p.size.x) * t, 0.0);
        let color = max(mix(p.birth.rgb, p.death.rgb, t) * max(p.size.w, 0.0), vec3<f32>(0.0));
        let opacity = p.birth.a + (p.death.a - p.birth.a) * t;
        let fade = clamp(p.size.z, 0.0, 1.0);
        let x = select(1.0, clamp((1.0 - t) / max(fade, 1e-6), 0.0, 1.0), fade > 0.0);
        instance.position_size = vec4<f32>(particle.position_age.xyz, size);
        instance.color = vec4<f32>(color, clamp(opacity, 0.0, 1.0) * x * x * (3.0 - 2.0 * x));
        instance.pulse = vec4<f32>(1.0, particle.velocity_life.xyz);
    } else {
        instance.position_size = vec4<f32>(0.0);
        instance.color = vec4<f32>(0.0);
        instance.pulse = vec4<f32>(0.0);
    }
    instances[slot] = instance;
}
";
}
