// language: metal2.4
#include <metal_stdlib>
#include <simd/simd.h>

using metal::uint;

struct _mslBufferSizes {
    uint size0;
    uint size1;
    uint size2;
};

typedef uint type_1[1];
typedef int type_3[1];
typedef float type_5[1];
int naga_neg(int val) {
    return as_type<int>(-as_type<uint>(val));
}

uint naga_dot_uint4(metal::uint4 a, metal::uint4 b) {
    return ( + a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w);
}

int naga_dot_int4(metal::int4 a, metal::int4 b) {
    return ( + a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w);
}


struct main_Input {
};
kernel void main_(
  uint local_index [[thread_index_in_threadgroup]]
, uint invocation [[thread_index_in_simdgroup]]
, uint size [[threads_per_simdgroup]]
, uint id [[simdgroup_index_in_threadgroup]]
, uint count [[simdgroups_per_threadgroup]]
, device type_1& out_u [[user(fake0)]]
, device type_3& out_i [[user(fake0)]]
, device type_5& out_f [[user(fake0)]]
, constant int& index [[user(fake0)]]
, threadgroup metal::atomic_uint& shared_total
, constant _mslBufferSizes& _buffer_sizes [[user(fake0)]]
) {
    metal::uint4 ru = {};
    bool local = {};
    metal::int4 ri = {};
    metal::float4 rf = {};
    uint u = local_index + 1u;
    int i = naga_neg(static_cast<int>(local_index));
    float f = static_cast<float>(local_index) * 0.5;
    half h = static_cast<half>(local_index);
    bool even = (local_index & 1u) == 0u;
    ru = metal::uint4(size, id, count, invocation);
    metal::uint4 _e19 = ru;
    uint unnamed = metal::simd_sum(u);
    uint unnamed_1 = metal::simd_prefix_exclusive_sum(u);
    uint unnamed_2 = metal::simd_prefix_inclusive_sum(u);
    uint unnamed_3 = metal::simd_product(u);
    ru = _e19 + metal::uint4(unnamed, unnamed_1, unnamed_2, unnamed_3);
    metal::uint4 _e26 = ru;
    uint unnamed_4 = metal::simd_prefix_exclusive_product(u);
    uint unnamed_5 = metal::simd_prefix_inclusive_product(u);
    uint unnamed_6 = metal::simd_min(u);
    uint unnamed_7 = metal::simd_max(u);
    ru = _e26 + metal::uint4(unnamed_4, unnamed_5, unnamed_6, unnamed_7);
    metal::uint4 _e33 = ru;
    uint unnamed_8 = metal::simd_and(u);
    uint unnamed_9 = metal::simd_or(u);
    uint unnamed_10 = metal::simd_xor(u);
    ru = _e33 + metal::uint4(unnamed_8, unnamed_9, unnamed_10, 0u);
    metal::uint4 _e40 = ru;
    metal::uint4 unnamed_11 = metal::uint4(as_type<metal::uint2>((uint64_t)metal::simd_ballot(even)), 0u, 0u);
    ru = _e40 + unnamed_11;
    bool unnamed_12 = metal::simd_is_first();
    if (unnamed_12) {
        uint _e47 = metal::atomic_fetch_add_explicit(&shared_total, 1u, metal::memory_order_relaxed);
    }
    bool unnamed_13 = metal::simd_all(even);
    if (!(unnamed_13)) {
        bool unnamed_14 = metal::simd_any(even);
        local = unnamed_14;
    } else {
        local = true;
    }
    bool _e54 = local;
    if (_e54) {
        uint _e56 = ru.x;
        ru.x = _e56 + 1u;
    }
    int unnamed_15 = metal::simd_sum(i);
    int unnamed_16 = metal::simd_and(i);
    int unnamed_17 = metal::simd_or(i);
    int unnamed_18 = metal::simd_xor(i);
    ri = metal::int4(unnamed_15, unnamed_16, unnamed_17, unnamed_18);
    metal::int4 _e65 = ri;
    metal::int4 unnamed_19 = metal::simd_and(metal::int4(i));
    ri = as_type<metal::int4>(as_type<metal::uint4>(_e65) + as_type<metal::uint4>(unnamed_19));
    int _e70 = ri.x;
    int unnamed_20 = metal::simd_min(i);
    int unnamed_21 = metal::simd_max(i);
    ri.x = as_type<int>(as_type<uint>(_e70) + as_type<uint>(as_type<int>(as_type<uint>(unnamed_20) + as_type<uint>(unnamed_21))));
    int _e76 = ri.y;
    int unnamed_22 = metal::simd_broadcast(i, 0u);
    int unnamed_23 = metal::simd_broadcast(i, 0u);
    int unnamed_24 = metal::simd_broadcast(i, 0u);
    ri.y = as_type<int>(as_type<uint>(_e76) + as_type<uint>(as_type<int>(as_type<uint>(as_type<int>(as_type<uint>(unnamed_22) + as_type<uint>(unnamed_23))) + as_type<uint>(unnamed_24))));
    int _e87 = ri.z;
    int unnamed_25 = metal::simd_broadcast_first(i);
    ri.z = as_type<int>(as_type<uint>(_e87) + as_type<uint>(unnamed_25));
    int _e91 = index;
    float unnamed_26 = metal::simd_shuffle(f, static_cast<uint>(_e91));
    float unnamed_27 = metal::simd_shuffle(f, 1u);
    float unnamed_28 = metal::simd_shuffle(f, u);
    rf = metal::float4(unnamed_26, unnamed_27, unnamed_28, 0.0);
    metal::float4 _e100 = rf;
    float unnamed_29 = metal::simd_shuffle_up(f, 1u);
    float unnamed_30 = metal::simd_shuffle_down(f, 1u);
    float unnamed_31 = metal::simd_shuffle_xor(f, 1u);
    rf = _e100 + metal::float4(unnamed_29, unnamed_30, unnamed_31, 0.0);
    metal::float4 _e110 = rf;
    float unnamed_32 = metal::quad_broadcast(f, 3u);
    float unnamed_33 = metal::quad_shuffle_xor(f, 1u);
    float unnamed_34 = metal::quad_shuffle_xor(f, 2u);
    float unnamed_35 = metal::quad_shuffle_xor(f, 3u);
    rf = _e110 + metal::float4(unnamed_32, unnamed_33, unnamed_34, unnamed_35);
    metal::float4 _e118 = rf;
    half unnamed_36 = metal::simd_sum(h);
    metal::half2 unnamed_37 = metal::simd_max(metal::half2(h));
    float unnamed_38 = metal::simd_sum(1.5);
    int unnamed_39 = metal::simd_sum(2);
    rf = _e118 + metal::float4(static_cast<float>(unnamed_36), static_cast<float>(unnamed_37.x), unnamed_38, static_cast<float>(unnamed_39));
    uint at = local_index * 4u;
    metal::uint4 _e136 = ru;
    metal::uint4 _e137 = ru;
    out_u[at] = naga_dot_uint4(_e136, _e137);
    metal::int4 _e141 = ri;
    metal::int4 _e142 = ri;
    out_i[at] = naga_dot_int4(_e141, _e142);
    metal::float4 _e146 = rf;
    metal::float4 _e147 = rf;
    out_f[at] = metal::dot(_e146, _e147);
    return;
}
