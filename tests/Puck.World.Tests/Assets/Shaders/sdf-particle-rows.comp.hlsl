// One group per input number, each lane a different particle. Read the phase's
// inputs back by runtime index just as a bytecode operand names them.
#define SDF_VIEWS_BINNED
#define SDF_SHADE_PARTICLE
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-pixel-pass.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-stage.hlsli"

[[vk::binding(0, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> results : register(u0, space3);

[numthreads(SDF_SHADE_PARTICLE_LANES, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    sdfParticleLane = lane;
    [loop]
    for (uint at = 0u; at < SDF_SHADE_INPUTS; at++) {
        sdfShadeStampWrite(at, uint4(1u + at, lane + 1u, SDF_PARTICLE_STAMP_WORDS, SDF_SHADE_MAX_REGISTERS));
    }
    results[uint2(group.x, lane)] = float4(sdfShadeStampRead(group.x));
}
