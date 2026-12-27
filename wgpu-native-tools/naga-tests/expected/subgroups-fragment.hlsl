struct FragmentInput_main {
    float4 position_1 : SV_Position;
};

float4 main(FragmentInput_main fragmentinput_main) : SV_Target0
{
    float4 position = fragmentinput_main.position_1;
    uint invocation = WaveGetLaneIndex();
    uint size = WaveGetLaneCount();
    if ((position.x < 8.0)) {
        const float _e7 = WaveActiveSum(position.x);
        const float _e9 = QuadReadAcrossX(position.y);
        return float4(_e7, _e9, 0.0, 1.0);
    }
    const bool _e16 = WaveIsFirstLane();
    return float4(float(invocation), float(size), (_e16 ? 1.0 : 0.0), 1.0);
}
