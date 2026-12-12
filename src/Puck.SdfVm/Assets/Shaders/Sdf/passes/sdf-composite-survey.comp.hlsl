#define SDF_COMPOSITE_CLASSIFY
#include "sdf-composite-stage.hlsli"

groupshared uint sdfCompositeHasSky;
groupshared uint sdfCompositeExceptionalSky;

// Each output tile owns one class record and can append at most once. The graph sizes the list to the output tile count,
// plus its count word, and orders both the list read and the indirect arguments after this dispatch.
[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    if (pushedIndex.index == 0u) {
        if (lane == 0u) {
            compositeListRW[0] = 0u;
            compositeArgumentsRW[0] = 0u;
            compositeArgumentsRW[1] = 0u;
            compositeArgumentsRW[2] = 1u;
        }
        return;
    }

    bool inside = all(id.xy < passGroup.extent);
    SdfCompositeSurface read = sdfCompositeSurfaceOf(min(id.xy, (passGroup.extent - 1u)));
    uint2 volumes = sdfCompositeVolumeMask(id.xy, group.xy, lane, (inside ? read.span : 0.0));

    if (lane == 0u) {
        sdfCompositeHasSky = 0u;
        sdfCompositeExceptionalSky = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    PUCK_WAVE_FOLD_OR(sdfCompositeHasSky, 1u, and(inside, (read.lit.a < 1.0)));
    GroupMemoryBarrierWithGroupSync();
    if (and(and((sdfCompositeHasSky != 0u), (passGroup.geometryOnly == 0u)), (lane < sdfSky[0].LayerCount))) {
        SdfSkyLayer layer = sdfSkyLayers[lane];
        if (sdfSkyLayerSeen(layer)) {
            ViewportData view = sdfSkyPassView();
            uint2 first = (group.xy * 8u);
            uint2 last = min(first + 7u, passGroup.extent - 1u);

            if (sdfSkyKindNeedsFull(layer, lane, sdfSkyPassDirection(view, first), sdfSkyPassDirection(view, uint2(first.x, last.y)),
                sdfSkyPassDirection(view, uint2(last.x, first.y)), sdfSkyPassDirection(view, last))) {
                InterlockedOr(sdfCompositeExceptionalSky, 1u);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    if (lane == 0u) {
        bool marks = and(and((passGroup.geometryOnly == 0u), (passGroup.exposeShare >= 1.0)), or(sdfGridShown(), sdfFieldShown()));
        bool deferred = or(or(any(volumes != 0u), (sdfCompositeExceptionalSky != 0u)), marks);
        uint flags = ((sdfCompositeHasSky == 0u) ? SdfCompositeOpaque : 0u);
        uint tile = sdfOutputTileIndex(group.xy, passGroup.extent);

        compositeTilesRW[tile] = uint4((flags | (deferred ? SdfCompositeDeferred : 0u)), volumes, 0u);
        if (deferred) {
            uint entry;
            InterlockedAdd(compositeListRW[0], 1u, entry);
            compositeListRW[1u + entry] = tile;
            InterlockedMax(compositeArgumentsRW[0], min(entry + 1u, SDF_MAX_DISPATCH_GROUPS));
            if ((entry % SDF_MAX_DISPATCH_GROUPS) == 0u) {
                InterlockedMax(compositeArgumentsRW[1], (1u + (entry / SDF_MAX_DISPATCH_GROUPS)));
            }
        }
        puckCountDetail((deferred ? 1u : 0u), 1u, 0u, 0u, 0u, 0u);
    }
    puckCountWork(0u, (lane == 0u ? 1u : 0u));
}
