RWByteAddressBuffer out_u : register(u0);
RWByteAddressBuffer out_i : register(u1);
RWByteAddressBuffer out_f : register(u2);
cbuffer index : register(b3) { int index; }
groupshared uint shared_total;

struct ComputeInput_main {
    uint local_index_1 : SV_GroupIndex;
};

groupshared uint subgroup_counter;

int naga_neg(int val) {
    return asint(-asuint(val));
}

[numthreads(4, 3, 2)]
void main(ComputeInput_main computeinput_main)
{
    if (computeinput_main.local_index_1 == 0u) { subgroup_counter = 0u; }
    GroupMemoryBarrierWithGroupSync();
    uint subgroup_id = 0u;
    if (WaveIsFirstLane()) { InterlockedAdd(subgroup_counter, 1u, subgroup_id); }
    subgroup_id = WaveReadLaneFirst(subgroup_id);
    GroupMemoryBarrierWithGroupSync();
    const uint num_subgroups = subgroup_counter;
    uint local_index = computeinput_main.local_index_1;
    uint invocation = WaveGetLaneIndex();
    uint size = WaveGetLaneCount();
    uint id = subgroup_id;
    uint count = num_subgroups;
    uint4 ru = (uint4)0;
    bool local = (bool)0;
    int4 ri = (int4)0;
    float4 rf = (float4)0;

    uint u = (local_index + 1u);
    int i = naga_neg(int(local_index));
    float f = (float(local_index) * 0.5);
    half h = half(local_index);
    bool even = ((local_index & 1u) == 0u);
    ru = uint4(size, id, count, invocation);
    uint4 _e19 = ru;
    const uint _e20 = WaveActiveSum(u);
    const uint _e21 = WavePrefixSum(u);
    const uint _e22 = u + WavePrefixSum(u);
    const uint _e23 = WaveActiveProduct(u);
    ru = (_e19 + uint4(_e20, _e21, _e22, _e23));
    uint4 _e26 = ru;
    const uint _e27 = WavePrefixProduct(u);
    const uint _e28 = u * WavePrefixProduct(u);
    const uint _e29 = WaveActiveMin(u);
    const uint _e30 = WaveActiveMax(u);
    ru = (_e26 + uint4(_e27, _e28, _e29, _e30));
    uint4 _e33 = ru;
    const uint _e34 = WaveActiveBitAnd(u);
    const uint _e35 = WaveActiveBitOr(u);
    const uint _e36 = WaveActiveBitXor(u);
    ru = (_e33 + uint4(_e34, _e35, _e36, 0u));
    uint4 _e40 = ru;
    const uint4 _e41 = WaveActiveBallot(even);
    ru = (_e40 + _e41);
    const bool _e44 = WaveIsFirstLane();
    if (_e44) {
        uint _e47; InterlockedAdd(shared_total, 1u, _e47);
    }
    const bool _e48 = WaveActiveAllTrue(even);
    if (!(_e48)) {
        const bool _e52 = WaveActiveAnyTrue(even);
        local = _e52;
    } else {
        local = true;
    }
    bool _e54 = local;
    if (_e54) {
        uint _e56 = ru.x;
        ru.x = (_e56 + 1u);
    }
    const int _e59 = WaveActiveSum(i);
    const int _e60 = int(WaveActiveBitAnd(uint(i)));
    const int _e61 = int(WaveActiveBitOr(uint(i)));
    const int _e62 = int(WaveActiveBitXor(uint(i)));
    ri = int4(_e59, _e60, _e61, _e62);
    int4 _e65 = ri;
    const int4 _e67 = int4(WaveActiveBitAnd(uint4((i).xxxx)));
    ri = asint(asuint(_e65) + asuint(_e67));
    int _e70 = ri.x;
    const int _e71 = WaveActiveMin(i);
    const int _e72 = WaveActiveMax(i);
    ri.x = asint(asuint(_e70) + asuint(asint(asuint(_e71) + asuint(_e72))));
    int _e76 = ri.y;
    const int _e78 = WaveReadLaneAt(i, 0u);
    const int _e80 = WaveReadLaneAt(i, 0u);
    const int _e83 = WaveReadLaneAt(i, 0u);
    ri.y = asint(asuint(_e76) + asuint(asint(asuint(asint(asuint(_e78) + asuint(_e80))) + asuint(_e83))));
    int _e87 = ri.z;
    const int _e88 = WaveReadLaneFirst(i);
    ri.z = asint(asuint(_e87) + asuint(_e88));
    int _e91 = index;
    const float _e93 = WaveReadLaneAt(f, uint(_e91));
    const float _e95 = WaveReadLaneAt(f, 1u);
    const float _e96 = WaveReadLaneAt(f, u);
    rf = float4(_e93, _e95, _e96, 0.0);
    float4 _e100 = rf;
    const float _e102 = WaveReadLaneAt(f, WaveGetLaneIndex() - 1u);
    const float _e104 = WaveReadLaneAt(f, WaveGetLaneIndex() + 1u);
    const float _e106 = WaveReadLaneAt(f, WaveGetLaneIndex() ^ 1u);
    rf = (_e100 + float4(_e102, _e104, _e106, 0.0));
    float4 _e110 = rf;
    const float _e112 = QuadReadLaneAt(f, 3u);
    const float _e113 = QuadReadAcrossX(f);
    const float _e114 = QuadReadAcrossY(f);
    const float _e115 = QuadReadAcrossDiagonal(f);
    rf = (_e110 + float4(_e112, _e113, _e114, _e115));
    float4 _e118 = rf;
    const half _e119 = WaveActiveSum(h);
    const half2 _e122 = WaveActiveMax((h).xx);
    const float _e126 = WaveActiveSum(1.5);
    const int _e128 = WaveActiveSum(int(2));
    rf = (_e118 + float4(float(_e119), float(_e122.x), _e126, float(_e128)));
    uint at = (local_index * 4u);
    uint4 _e136 = ru;
    uint4 _e137 = ru;
    out_u.Store(at*4, asuint(dot(_e136, _e137)));
    int4 _e141 = ri;
    int4 _e142 = ri;
    out_i.Store(at*4, asuint(dot(_e141, _e142)));
    float4 _e146 = rf;
    float4 _e147 = rf;
    out_f.Store(at*4, asuint(dot(_e146, _e147)));
    return;
}
