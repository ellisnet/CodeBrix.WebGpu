// language: metal2.4
#include <metal_stdlib>
#include <simd/simd.h>

using metal::uint;

struct _mslBufferSizes {
    uint size0;
};

struct Input {
    uint invocation;
    char _pad1[12];
    metal::packed_uint3 local;
    uint id;
};
typedef uint type_2[1];

struct main_Input {
};
kernel void main_(
  uint invocation [[thread_index_in_simdgroup]]
, metal::uint3 local [[thread_position_in_threadgroup]]
, uint id [[simdgroup_index_in_threadgroup]]
, device type_2& out_u [[user(fake0)]]
, constant _mslBufferSizes& _buffer_sizes [[user(fake0)]]
) {
    const Input in = { invocation, {}, local, id };
    out_u[in.local[0] + (in.local[1] * 8u)] = (in.id * 128u) + in.invocation;
    return;
}
