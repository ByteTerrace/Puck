// Calls the production K-word packer, decoder and queried mask with independent expected words supplied by the law.
[[vk::binding(0, 3)]] StructuredBuffer<float4> visibilityCases : register(t0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<uint> expectedWords : register(t1, space3);
[[vk::binding(2, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> visibilityResults : register(u2, space3);
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-shadow-visibility.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-shadow-blocks.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-mesh-pyramid.hlsli"

[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint packed = sdfPackShadowVisibility(visibilityCases[id.x]);
    float4 decoded = sdfUnpackShadowVisibility(expectedWords[id.x]);
    uint repacked = sdfPackShadowVisibility(decoded);

    // Two exactly representable halves preserve every packed bit through a floating-point readback image.
    visibilityResults[uint2(id.x, 0u)] = float4(packed & 0xFFFFu, packed >> 16u, repacked & 0xFFFFu, repacked >> 16u);
    visibilityResults[uint2(id.x, 1u)] = decoded;
    visibilityResults[uint2(id.x, 2u)] = sdfShadowQueried(expectedWords[id.x]);

    // Exercise both shortcuts and the undecided band with the same sweep of input values.
    float4 sample = visibilityCases[id.x];
    float share = sdfShadowPlaneShare(3.0 * sample.x, 0.25 * sample.yz, float2(-0.25, 0.25) * abs(sample.w), 1.0, 0.0001);

    visibilityResults[uint2(id.x, 3u)] = float4(share, sdfMeshSamplePhase(id.x, 14u),
        sdfMeshCellTurn(id.x, 14u, 4u), sdfMeshCellTurn(id.x, 8u, 16u));
}
