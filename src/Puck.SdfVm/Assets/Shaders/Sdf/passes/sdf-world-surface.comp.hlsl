// The surface pass (sdf-surface-stage.hlsli): one 16x16 workgroup a tile builds every pixel's visibility record from the
// mesh target, and answers its hits' screen-space occlusion and shadows as jobs compacted onto its lanes, one a cell of
// each answer's rate and one for each pixel no cell matches, blended back over the pixels with edge-aware weights. It
// calls no field query, so the interpreter compiles out of it.
#define SDF_SURFACE_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-surface-stage.hlsli"

[numthreads(SDF_SURFACE_TILE_EDGE, SDF_SURFACE_TILE_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupLocal : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

    sdfSurfaceTileStage(id.xy, groupLocal.xy, lane, viewIndex);
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
