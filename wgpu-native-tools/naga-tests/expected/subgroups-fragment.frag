#version 450 core
#extension GL_KHR_shader_subgroup_basic : require
#extension GL_KHR_shader_subgroup_vote : require
#extension GL_KHR_shader_subgroup_arithmetic : require
#extension GL_KHR_shader_subgroup_ballot : require
#extension GL_KHR_shader_subgroup_shuffle : require
#extension GL_KHR_shader_subgroup_shuffle_relative : require
#extension GL_KHR_shader_subgroup_quad : require
layout(location = 0) out vec4 _fs2p_location0;

void main() {
    vec4 position = gl_FragCoord;
    uint invocation = gl_SubgroupInvocationID;
    uint size = gl_SubgroupSize;
    if ((position.x < 8.0)) {
        float _e7 = subgroupAdd(position.x);
        float _e9 = subgroupQuadSwapHorizontal(position.y);
        _fs2p_location0 = vec4(_e7, _e9, 0.0, 1.0);
        return;
    }
    bool _e16 = subgroupElect();
    _fs2p_location0 = vec4(float(invocation), float(size), (_e16 ? 1.0 : 0.0), 1.0);
    return;
}

