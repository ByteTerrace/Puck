// The reflection pass's tile survey (SdfKernel.ViewsReflectionsTiles), its first dispatch, one group a render tile: it marks
// the tile listed when any of its pixels may reflect the screen (sdfReflectMayReflect, the first half of the one question
// the tracing and answering kernels ask a pixel, sdfReflectSurfaceAt), and the view's header when any tile is listed
// (sdfReflectTileWord, passes/sdf-views-reflections.hlsli). A tile it does not list holds no pixel either kernel
// would trace or answer, so it writes what they would there: every cell's record traced nothing and every pixel's answer
// is none. The prefilter then runs only for a view with a listed tile or glass that reads its levels, and the tracing and
// answering kernels only over listed tiles.
#include "sdf-views-reflections-stage.hlsli"

// Whether any pixel of the group's tile may reflect.
groupshared uint sdfReflectTileAny;

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);
    uint2 dims = passGroup.imageExtent;
    bool inside = all(id.xy < dims);

    // The view and the extent are uniform over the group, so every lane reaches both barriers.
    if (lane == 0u) {
        sdfReflectTileAny = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    if (inside && sdfReflectMayReflect(worldVisibilityRecord(id.xy, viewIndex))) {
        InterlockedOr(sdfReflectTileAny, 1u);
    }
    GroupMemoryBarrierWithGroupSync();

    bool listed = (sdfReflectTileAny != 0u);
    uint tile = sdfShadeTileOf(group.xy * SDF_VISIBILITY_GROUP_EDGE);

    if (lane == 0u) {
        sdfReflectionTilesRW[sdfReflectTileWord(viewIndex, tile)] = (listed ? 1u : 0u);
        // A header another group has set already needs no atomic of this one, so most listed tiles skip it.
        if (listed && (sdfReflectionTilesRW[sdfReflectTilesHeaderWord(viewIndex)] == 0u)) {
            InterlockedOr(sdfReflectionTilesRW[sdfReflectTilesHeaderWord(viewIndex)], 1u);
        }
    }
    if (!listed) {
        uint cellEdge = max(passGroup.screenReflections, 1u);
        uint cellsAcross = (SDF_VISIBILITY_GROUP_EDGE / cellEdge);

        if (inside) {
            sdfReflectionPixelsRW[sdfViewsReflectionCell(id.xy, viewIndex, 1u)] = uint2(0u, 0u);
        }
        if (lane < (cellsAcross * cellsAcross)) {
            uint2 cell = ((group.xy * cellsAcross) + uint2((lane % cellsAcross), (lane / cellsAcross)));

            sdfViewsReflectionsRW[sdfViewsReflectionCell(cell, viewIndex, cellEdge)] = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
        }
    }
}
