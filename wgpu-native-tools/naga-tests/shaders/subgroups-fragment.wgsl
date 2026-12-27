enable subgroups;
diagnostic(off, subgroup_uniformity);

@fragment
fn main(
    @builtin(position) position: vec4f,
    @builtin(subgroup_invocation_id) invocation: u32,
    @builtin(subgroup_size) size: u32,
) -> @location(0) vec4f {
    if position.x < 8.0 {
        return vec4f(subgroupAdd(position.x), quadSwapX(position.y), 0.0, 1.0);
    }
    return vec4f(f32(invocation), f32(size), select(0.0, 1.0, subgroupElect()), 1.0);
}
