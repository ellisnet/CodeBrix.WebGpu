// language: metal2.4
#include <metal_stdlib>
#include <simd/simd.h>

using metal::uint;


struct main_Input {
};
struct main_Output {
    metal::float4 member [[color(0)]];
};
fragment main_Output main_(
  metal::float4 position [[position]]
, uint invocation [[thread_index_in_simdgroup]]
, uint size [[threads_per_simdgroup]]
) {
    if (position.x < 8.0) {
        float unnamed = metal::simd_sum(position.x);
        float unnamed_1 = metal::quad_shuffle_xor(position.y, 1u);
        return main_Output { metal::float4(unnamed, unnamed_1, 0.0, 1.0) };
    }
    bool unnamed_2 = metal::simd_is_first();
    return main_Output { metal::float4(static_cast<float>(invocation), static_cast<float>(size), unnamed_2 ? 1.0 : 0.0, 1.0) };
}
