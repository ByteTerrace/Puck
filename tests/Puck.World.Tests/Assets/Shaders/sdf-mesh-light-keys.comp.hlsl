// Runs the production list-to-mask conversion (sdfProbeLightsKey) over a published irradiance volume the law hands it,
// one slot a thread: the volume's table words with their list plane, and the masks' keyed words, whose masks it writes.
[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfMeshIrradiance : register(t0, space3);
[[vk::binding(1, 3)]] RWStructuredBuffer<uint> sdfProbeLightsRW : register(u1, space3);
// The law keys only the masks being keyed, never a trailing buffer.
#define sdfProbeTrailingLightsRW sdfProbeLightsRW
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/isa/sdf-render.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-probe-lights.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint words;
    uint stride;

    sdfMeshIrradiance.GetDimensions(words, stride);
    sdfProbeLightsKey(id.x, (words / (SDF_MESH_IRRADIANCE_PROBE_WORDS + SDF_MESH_IRRADIANCE_LIGHT_WORDS)), false);
}
