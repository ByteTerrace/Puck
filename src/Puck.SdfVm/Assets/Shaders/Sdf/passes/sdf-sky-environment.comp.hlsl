// The sky's candidate environment map, one invocation a texel: the layers the lighting sees at the texel's centre
// direction, but a disc, composed over black in their authored order (sdfSkyEnvironmentColor), packed as four half
// floats (sdf-sky-environment.hlsli). sdfSkyEnvironmentRW is bound to the candidate map, never to the map the views
// read (SdfSkyEnvironmentRecorder). The residency's graph producer dispatches it after acquiring its panorama reads,
// only for a candidate its host owes (SdfSkyEnvironmentRefresh), then the reduction whose coefficients decide whether
// the candidate is published (sdf-sky-environment-reduce.comp.hlsl, sdf-sky-environment-publish.comp.hlsl). Each layer
// counts its own evaluations (gpu.sky.evaluations) in its detail row, and each texel one texel written.
#include "../isa/sdf-sky-environment.interface.hlsli"
#include "../isa/sdf-render.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-screen-mapping.hlsli"
#define SDF_SKY_SCREENS
#include "../sky/sdf-sky.hlsli"
#include "../shade/sdf-sky-environment.hlsli"

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (all(id.xy < passGroup.extent)) {
        uint texel = id.y * (uint)SDF_SKY_ENVIRONMENT_SIZE + id.x;
        float3 reflection;
        float3 color = sdfSkyEnvironmentColor(sdfSkyEnvironmentDirection(id.xy), reflection);
        sdfSkyEnvironmentRW[texel] = sdfSkyEnvironmentPack(color);
        sdfSkyEnvironmentRW[texel + (uint)(SDF_SKY_ENVIRONMENT_SIZE * SDF_SKY_ENVIRONMENT_SIZE)] = sdfSkyEnvironmentPack(reflection);
        sdfWorkTexels = 2u;
    }

    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
