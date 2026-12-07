#define SDF_VIEWS_BINNED
#define SDF_SHADE_EMPTY
#define sdfFrameSampled unusedFrameSampled
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-pixel-pass.hlsli"
#undef sdfFrameSampled

[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfFrameSampled : register(t0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<float4> probes : register(t1, space3);
[[vk::binding(2, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> differences : register(u2, space3);

#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-stage.hlsli"

[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    float4 probe = probes[id.x];
    uint key = asuint(probe.w);
    float4 sample = sdfShadeFieldSample(key, probe.xyz, true);
    float3 difference;
    const float step = 1.0 / 256.0;

    [unroll] for (uint axis = 0u; axis < 3u; axis++) {
        float3 offset = step * float3(axis == 0u, axis == 1u, axis == 2u);
        difference[axis] = (sdfShadeField(key, probe.xyz + offset) - sdfShadeField(key, probe.xyz - offset)) / (2.0 * step);
    }

    differences[uint2(id.x, 0u)] = sample - float4(sdfShadeField(key, probe.xyz), difference);
}
