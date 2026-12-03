// Runs the production pixel gather (sdfMeshProbesAt) and the occluded-light mask reader (sdfMeshLightVisibility) over a
// published irradiance volume and its keyed masks the law hands it, one receiver a thread: row r of the results holds the
// visibility of the law's light r at each receiver.
[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfMeshIrradiance : register(t0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<float4> gatherReceivers : register(t1, space3);
[[vk::binding(2, 3)]] StructuredBuffer<uint4> gatherParameters : register(t2, space3);
[[vk::binding(3, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> gatherResults : register(u3, space3);
[[vk::binding(4, 3)]] StructuredBuffer<uint> sdfMeshIrradianceLights : register(t4, space3);
[[vk::binding(5, 3)]] StructuredBuffer<uint> maskLights : register(t5, space3);
struct GatherPass {
    int4 meshIrradianceLevels[3];
    float4 meshIrradianceSpacings[3];
    uint indirectSources;
    float4 indirectSourceGains;
};
static GatherPass passGroup;
float3 sdfSkyPhysicalIrradiance(float3 normal) { return 0.0; }
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-mesh-light-masks.hlsli"

[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    [unroll] for (uint level = 0u; (level < 3u); level++) {
        passGroup.meshIrradianceLevels[level] = asint(gatherParameters[1u + level]);
        passGroup.meshIrradianceSpacings[level] = asfloat(gatherParameters[4u + level]);
    }
    passGroup.indirectSources = 0u;
    passGroup.indirectSourceGains = 0.0;

    SdfMeshProbes probes = sdfMeshProbesAt(gatherReceivers[2u * id.x].xyz, gatherReceivers[(2u * id.x) + 1u].xyz);
    uint lights;
    uint stride;

    maskLights.GetDimensions(lights, stride);
    for (uint row = 0u; (row < lights); row++) {
        gatherResults[uint2(id.x, row)] = float4(sdfMeshLightVisibility(probes, maskLights[row]), 0.0, 0.0, 0.0);
    }
}
