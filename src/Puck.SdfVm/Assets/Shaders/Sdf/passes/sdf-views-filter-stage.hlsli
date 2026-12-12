// The two filter kernels share the views job's tile order. Padding slots read the last valid
// tile and participate in every barrier, without writing records or reserving light storage.
#define SDF_VIEWS_FILTER_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-light-stage.hlsli"
#include "sdf-views-filter.hlsli"
#include "sdf-views-lights.hlsli"
#include "Shared/wave-fold.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint index : SV_GroupIndex) {
    uint viewIndex = worldViewOf(0u);
    uint bin = pushedIndex.index & (SDF_SHADE_BINS - 1u);
    uint base = sdfShadeBinsBase(viewIndex);
    uint count = sdfShadeTilesRW[base + SdfShadeCountWord + bin];
    if (count == 0u) { return; }

    uint lane = index % SDF_LIGHT_TILE_LANES;
    sdfViewsTileSlot = index / SDF_LIGHT_TILE_LANES;
    uint entry = (pushedIndex.index >> SDF_SHADE_ENTRY_SHIFT) + group.x * SDF_LIGHT_TILES_PER_GROUP + sdfViewsTileSlot;
    sdfViewsTileActive = entry < count;
    uint offset = sdfShadeTilesRW[base + SdfShadeOffsetWord + bin];
    uint tile = sdfShadeTilesRW[sdfShadeListWord(viewIndex, offset + min(entry, count - 1u))];
    uint decision = sdfShadeTilesRW[sdfShadeTileBinWord(viewIndex, tile)];
    uint across = sdfShadeTilesAcross();
    uint2 origin = uint2(tile % across, tile / across) * SDF_VISIBILITY_GROUP_EDGE;
#ifdef SDF_VIEWS_QUARTER
    uint2 pixel = sdfShadeQuarterSample(origin, lane);
#else
    uint2 pixel = origin + uint2(lane % SDF_VISIBILITY_GROUP_EDGE, lane / SDF_VISIBILITY_GROUP_EDGE);
#endif
    SdfPixel p = sdfPixelAt(worldView(), pixel, viewIndex);
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);
    bool windowed = or(sdfViewsFiltersAmbient(p.viewMode), shadowFilter);
    uint visibility = worldVisibilityRecord(pixel, viewIndex);
    uint edges = SdfViewsEdgesNone;
#ifndef SDF_VIEWS_QUARTER
    // Keep only the hit bit live across the search. Every lane participates, including the apron.
    if (sdfShadeTileSearches(decision)) {
        bool hit = false;
        if (p.active) { hit = sdfVisibilityHit(sdfLoadVisibility(visibility)); }
        edges = sdfViewsSearchEdges(p, hit);
    }
#endif
    SdfSurfaceSample s = (SdfSurfaceSample)0;
    if (p.active) { s = sdfLoadSurfaceSample(visibility); }
    bool stores = s.hit && sdfViewsTileActive;
    uint record = sdfViewsFilterRecord(pixel, viewIndex);
    if (sdfViewsSearchesEdges(p.viewMode) && stores) {
        sdfViewsFilterRecordsRW[record + 2u] = edges;
        sdfWorkTexels = 1u;
    }

    float3 surfacePoint = sdfPixelSurfacePoint(p, s.t);
    if (windowed) {
        sdfViewsFilterLoad(p, shadowFilter);
        if (stores) {
            float ambient;
            float4 shadows;
            float3 tint;
            uint2 words;

            sdfViewsFilterTaps(p, true, surfacePoint, s.normal, s.t, ambient, shadows, tint);
            words = sdfViewsFilterPack(ambient, shadows);
            sdfViewsFilterRecordsRW[record] = words.x;
            sdfViewsFilterRecordsRW[record + 1u] = words.y;
            if (shadowFilter) {
                sdfViewsFilterRecordsRW[record + 3u] = sdfPackShadowTint(tint);
            }
            sdfWorkTexels = 1u;
        }
        GroupMemoryBarrierWithGroupSync();
    }

    sdfViewsTileLights(p, worldFinalShadingMode(p.viewMode), s.hit && (s.material < SDF_SCREEN_MATERIAL), surfacePoint, s.t);
    uint verdict = sdfShadeTileVerdict(decision);
    if ((lane == 0u) && sdfViewsTileActive && (verdict != SdfViewsRateDisabled)) {
        puckCountDetail(SdfViewsFilterRateDetail, (verdict >= SdfViewsRateOwnFailed), (verdict >= SdfViewsRateNeighbours), 0u, 0u, 0u);
        puckCountDetail(verdict, 1u, bin & SdfShadeBinShaded, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
