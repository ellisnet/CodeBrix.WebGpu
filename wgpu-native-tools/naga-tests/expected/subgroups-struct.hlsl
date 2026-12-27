struct Input {
    uint invocation;
    uint3 local : SV_GroupThreadID;
    uint id;
};

RWByteAddressBuffer out_u : register(u0);

struct ComputeInput_main {
    uint3 local : SV_GroupThreadID;
    uint local_invocation_index : SV_GroupIndex;
};

groupshared uint subgroup_counter;

[numthreads(8, 8, 1)]
void main(ComputeInput_main computeinput_main)
{
    if (computeinput_main.local_invocation_index == 0u) { subgroup_counter = 0u; }
    GroupMemoryBarrierWithGroupSync();
    uint subgroup_id = 0u;
    if (WaveIsFirstLane()) { InterlockedAdd(subgroup_counter, 1u, subgroup_id); }
    subgroup_id = WaveReadLaneFirst(subgroup_id);
    Input in_ = { WaveGetLaneIndex(), computeinput_main.local, subgroup_id };
    out_u.Store((in_.local.x + (in_.local.y * 8u))*4, asuint(((in_.id * 128u) + in_.invocation)));
    return;
}
