// The surface pass's record kernel (sdf-surface-stage.hlsli): one 16x16 group a tile builds every pixel's visibility record
// from the mesh target, all but its occlusion and shadows, which the occlusion kernel (sdf-world-surface-occlusion.comp.hlsl)
// answers next, and surveys a deciding view's shading rate. It calls no field query, so the interpreter compiles out of it.
#define SDF_SURFACE_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-surface-stage.hlsli"

[numthreads(SDF_SURFACE_TILE_EDGE, SDF_SURFACE_TILE_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupLocal : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

    sdfSurfaceRecordStage(id.xy, groupLocal.xy, lane, viewIndex);
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
