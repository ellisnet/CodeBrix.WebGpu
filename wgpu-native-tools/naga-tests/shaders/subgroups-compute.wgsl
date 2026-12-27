// Every built-in value and function of the WGSL standard's subgroups, in a three-dimensional workgroup.
enable f16;
enable subgroups;
requires subgroup_id;

@group(0) @binding(0) var<storage, read_write> out_u: array<u32>;
@group(0) @binding(1) var<storage, read_write> out_i: array<i32>;
@group(0) @binding(2) var<storage, read_write> out_f: array<f32>;
@group(0) @binding(3) var<uniform> index: i32;

var<workgroup> shared_total: atomic<u32>;

@compute @workgroup_size(4, 3, 2)
fn main(
    @builtin(local_invocation_index) local_index: u32,
    @builtin(subgroup_invocation_id) invocation: u32,
    @builtin(subgroup_size) size: u32,
    @builtin(subgroup_id) id: u32,
    @builtin(num_subgroups) count: u32,
) {
    let u = local_index + 1u;
    let i = -i32(local_index);
    let f = f32(local_index) * 0.5;
    let h = f16(local_index);
    let even = (local_index & 1u) == 0u;

    var ru = vec4u(size, id, count, invocation);
    ru += vec4u(subgroupAdd(u), subgroupExclusiveAdd(u), subgroupInclusiveAdd(u), subgroupMul(u));
    ru += vec4u(subgroupExclusiveMul(u), subgroupInclusiveMul(u), subgroupMin(u), subgroupMax(u));
    ru += vec4u(subgroupAnd(u), subgroupOr(u), subgroupXor(u), 0u);
    ru += subgroupBallot(even);
    if subgroupElect() {
        atomicAdd(&shared_total, 1u);
    }
    if subgroupAll(even) || subgroupAny(even) {
        ru.x += 1u;
    }

    var ri = vec4i(subgroupAdd(i), subgroupAnd(i), subgroupOr(i), subgroupXor(i));
    ri += subgroupAnd(vec4i(i));
    ri.x += subgroupMin(i) + subgroupMax(i);
    ri.y += subgroupBroadcast(i, 0) + subgroupBroadcast(i, 0u) + subgroupBroadcast(i, 0i);
    ri.z += subgroupBroadcastFirst(i);

    var rf = vec4f(subgroupShuffle(f, index), subgroupShuffle(f, 1), subgroupShuffle(f, u), 0.0);
    rf += vec4f(subgroupShuffleUp(f, 1), subgroupShuffleDown(f, 1u), subgroupShuffleXor(f, 1), 0.0);
    rf += vec4f(quadBroadcast(f, 3), quadSwapX(f), quadSwapY(f), quadSwapDiagonal(f));
    rf += vec4f(f32(subgroupAdd(h)), f32(subgroupMax(vec2h(h)).x), subgroupAdd(1.5), f32(subgroupAdd(2)));

    let at = local_index * 4u;
    out_u[at] = dot(ru, ru);
    out_i[at] = dot(ri, ri);
    out_f[at] = dot(rf, rf);
}
