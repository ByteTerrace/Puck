// The surface pass's occlusion kernel (sdf-surface-stage.hlsli, SDF_SURFACE_OCCLUSION): one 16x16 group a tile answers every
// hit's ambient occlusion and shadow roles at the rates the quality sets, over the records the record kernel
// (sdf-world-surface.comp.hlsl) wrote just before, and stores them into the records. It calls no field query.
#define SDF_SURFACE_PASS
#define SDF_SURFACE_OCCLUSION
#include "sdf-pixel-pass.hlsli"
#include "sdf-surface-stage.hlsli"

[numthreads(SDF_SURFACE_TILE_EDGE, SDF_SURFACE_TILE_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupLocal : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

    sdfSurfaceOcclusionStage(id.xy, groupLocal.xy, lane, viewIndex);
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
