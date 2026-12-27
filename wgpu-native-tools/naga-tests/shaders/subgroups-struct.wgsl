// The built-in values as members of a struct, without the directive.
struct Input {
    @builtin(subgroup_invocation_id) invocation: u32,
    @builtin(local_invocation_id) local: vec3u,
    @builtin(subgroup_id) id: u32,
}

@group(0) @binding(0) var<storage, read_write> out_u: array<u32>;

@compute @workgroup_size(8, 8)
fn main(in: Input) {
    out_u[in.local.x + in.local.y * 8u] = in.id * 128u + in.invocation;
}
