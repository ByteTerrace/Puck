// The views filter pass of a binned view (SdfWorldPackage.Parts.ViewsFilter): each 8x8 group decides its tile's shading
// rate from the surface pass's surveys (sdf-views-rate.hlsli), then searches its tile for edges and filters its window,
// one phase after the other in the same group memory (sdf-views-tile.hlsli), writes every filtered hit's edges and
// filtered occlusion, shadows and key light colour into the filter record, as its view's mode searches and filters, and
// writes the tile's bin and light lists into the shade bins and counts the bin there (sdf-views-filter.hlsli,
// sdf-views-lights.hlsli). A tile whose rate qualifies filters only the pixels its quarter bin shades
// (sdfShadeQuarterSample), searches no edges, since no edge reaches it, and lists the lights of those pixels alone.
// A tile no shaded pixel of which has a program is a plain bin's; every other tile is a shading selection's bin; a tile whose
// rate qualifies takes the quarter twin of its bin. It dispatches over the extent as views does, jobs of whole groups in
// raster order, and binds the shading selection's binding rules (sdfShadeBinding) without running a program.
#define SDF_VIEWS_FILTER_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-light-stage.hlsli"
#include "sdf-views-filter.hlsli"
#include "sdf-views-lights.hlsli"
#include "sdf-views-rate.hlsli"

// Each program contributes one bit from its immutable identity. Collisions only keep extra groups alive.
groupshared uint sdfViewsTilePrograms;
// Non-zero when at least one sampled hit in the tile binds a program reading edge.* (SDF_SHADE_READ_EDGES).
groupshared uint sdfViewsTileNeedsEdges;
// Non-zero when at least one filtered lane in the tile hits a surface (sky-only tiles skip filter window loads).
groupshared uint sdfViewsTileHasHit;

void sdfViewsFilterStage(SdfPixel p) {
    // The levers, the view's mode and the tile's rate are uniform across the group, so every lane reaches every barrier
    // or none does.
    bool ambientFilter = sdfViewsFiltersAmbient(p.viewMode);
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);
    bool edgeSearch = sdfViewsSearchesEdges(p.viewMode);
    bool rate = sdfViewsRateOpens(p);
    bool windowed = or(ambientFilter, shadowFilter);
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    bool first = all(lane == 0u);
    uint visibilityRecord = worldVisibilityRecord(p.pixel, p.viewIndex);
    // Load lightweight visibility header first to decide hit, tile programs, and whether any pixel in this tile reads edges.
    SdfVisibility vis = (SdfVisibility)0;

    if (p.active) {
        vis = sdfLoadVisibility(visibilityRecord);
    }
    bool hit = (p.active && sdfVisibilityHit(vis));
    uint record = sdfViewsFilterRecord(p.pixel, p.viewIndex);

    if (first) {
        sdfViewsTilePrograms = 0u;
        sdfViewsTileNeedsEdges = 0u;
        sdfViewsTileHasHit = 0u;
        sdfViewsFilterShadowAnd = 0xFFFFFFFFu;
        sdfViewsFilterShadowOr = 0u;
        sdfViewsFilterTintOr = 0u;
        sdfViewsFilterNormalAnd = 0xFFFFFFFFu;
        sdfViewsFilterNormalOr = 0u;
        sdfViewsFilterOccAnd = 0xFFFFFFFFu;
        sdfViewsFilterOccOr = 0u;
    }
    sdfViewsRateDecide(p, rate);
    // Wait for sdfViewsRateVerdict and cleared tile flags before testing per-pixel edge demand.
    GroupMemoryBarrierWithGroupSync();

    bool quarter = (rate && ((sdfViewsRateVerdict & SdfViewsRateQuarter) != 0u));
    // Whether the pass filters this lane's pixel: every pixel of a full-rate tile, and of a quarter tile the one of each
    // 2x2 cell its quarter bin shades.
    bool filters = (!quarter || all(p.pixel == sdfShadeQuarterSample((p.pixel - lane), (((lane.y / 2u) * 4u) + (lane.x / 2u)))));
    bool stores = (hit && filters);

    // Classify the tile's programs and edge demand before running the expensive edge search, so tiles containing no
    // ink/edge-reading material skip sdfViewsSearchEdges completely.
    uint laneProgramBits = 0u;
    bool laneNeedsEdges = false;
    if (p.active && filters) {
        if (!hit) {
            laneProgramBits = SDF_SHADE_TILE_FALLBACK_BIT;
        } else {
            SdfShadeBinding binding = sdfShadeBinding(vis.material);
            if (sdfShadeBound(binding)) {
                laneNeedsEdges = ((sdfShadeReadsOf(binding) & SDF_SHADE_READ_EDGES) != 0u);
                if (sdfShadeOwnsMaterial(vis.material, SDF_SHADE_READY_VIEWS_BINNED)) {
                    laneProgramBits = SDF_SHADE_TILE_FALLBACK_BIT;
                } else {
                    uint identity = sdfShadeRead(binding.range.xy, SDF_SHADE_IDENTITY_VECTOR).x;
                    laneProgramBits = (1u << (identity % 31u));
                }
            } else {
                laneProgramBits = SDF_SHADE_TILE_FALLBACK_BIT;
            }
        }
    }
    uint waveProgramBits = WaveActiveBitOr(laneProgramBits);
    if (WaveIsFirstLane() && (waveProgramBits != 0u)) {
        InterlockedOr(sdfViewsTilePrograms, waveProgramBits);
    }
    if (WaveActiveAnyTrue(stores) && WaveIsFirstLane()) {
        sdfViewsTileHasHit = 1u;
    }
    if (edgeSearch && !quarter && WaveActiveAnyTrue(laneNeedsEdges) && WaveIsFirstLane()) {
        sdfViewsTileNeedsEdges = 1u;
    }
    GroupMemoryBarrierWithGroupSync();

    uint edges = SdfViewsEdgesNone;

    if (and(edgeSearch, and(!quarter, (sdfViewsTileNeedsEdges != 0u)))) {
        edges = sdfViewsSearchEdges(p, hit);
    }
    if (edgeSearch && stores) {
        sdfViewsFilterRecordsRW[record + 2u] = edges;
        sdfWorkTexels = 1u;
    }

    float3 surfacePoint = (stores ? sdfPixelSurfacePoint(p, vis.t) : float3(0.0, 0.0, 0.0));
    float3 normal = (stores ? sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[visibilityRecord + SdfVisibilityNormalWord]) : float3(0.0, 0.0, 0.0));

    // The filter's window serves the taps; the barrier below frees sdfViewsTile for the light-list phase.
    if (and(windowed, (sdfViewsTileHasHit != 0u))) {
        sdfViewsFilterLoad(p, shadowFilter);
        if (stores) {
            float ambient;
            float4 shadows;
            float3 tint;
            uint2 words;

            sdfViewsFilterTaps(p, shadowFilter, true, surfacePoint, normal, vis.t, ambient, shadows, tint);
            words = sdfViewsFilterPack(ambient, shadows);
            sdfViewsFilterRecordsRW[record] = words.x;
            sdfViewsFilterRecordsRW[record + 1u] = words.y;
            if (shadowFilter) {
                sdfViewsFilterRecordsRW[record + 3u] = ((sdfViewsFilterTintOr != 0u) ? sdfPackShadowTint(tint) : 0u);
            }
            sdfWorkTexels = 1u;
        }
        GroupMemoryBarrierWithGroupSync();
    }

    // Pure-sky tiles hold no lit surface pixel: write empty cluster and share headers directly without running tile
    // barriers, probe ring loads or light-grid queries.
    bool finalShading = worldFinalShadingMode(p.viewMode);
    if (and(finalShading, (sdfViewsTileHasHit == 0u))) {
        uint groupLane = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);
        uint tile = sdfShadeTileOf(p.pixel);
        if (groupLane < SDF_SHADE_TILE_CLUSTER_WORDS) {
            sdfShadeTilesRW[sdfShadeTileLightsWord(p.viewIndex, tile) + groupLane] = 0u;
        }
        if (groupLane < SdfShadeTileShareHeaderWords) {
            sdfShadeTilesRW[sdfShadeTileSharesWord(p.viewIndex, tile) + groupLane] = 0u;
        }
    } else {
        sdfViewsTileLights(p, finalShading, (stores && (vis.material < SDF_SCREEN_MATERIAL)), surfacePoint, vis.t);
    }

    if (first) {
        uint shaded = (((sdfViewsTilePrograms & ~SDF_SHADE_TILE_FALLBACK_BIT) == 0u) ? 0u : 1u);
        uint tileBin = ((shaded != 0u ? SdfShadeBinShaded : SdfShadeBinPlain) | (quarter ? SDF_SHADE_BIN_QUARTER : 0u));
        uint tile = sdfShadeTileOf(p.pixel);
        uint base = sdfShadeBinsBase(p.viewIndex);

        sdfShadeTilesRW[sdfShadeTileProgramsWord(p.viewIndex, tile)] = sdfViewsTilePrograms;
        sdfShadeTilesRW[sdfShadeTileBinWord(p.viewIndex, tile)] = tileBin;
        InterlockedAdd(sdfShadeTilesRW[(base + SdfShadeCountWord) + tileBin], 1u);
        if (shaded != 0u) {
            uint qOff = (quarter ? SDF_SHADE_PROG_BITS : 0u);
            uint bits = sdfViewsTilePrograms;
            [loop] while (bits != 0u) {
                uint b = firstbitlow(bits);
                bits &= (bits - 1u);
                InterlockedAdd(sdfShadeTilesRW[(base + SDF_SHADE_PROG_COUNT_WORD) + (qOff + b)], 1u);
            }
        }
    }

    // The tiles that decided, as steps, and those whose own survey qualified, as texels; the bins pass counts those that
    // qualified with their neighbours too.
    uint opened = ((first && rate) ? 1u : 0u);

    if (WaveActiveAnyTrue(opened != 0u)) {
        puckCountDetail(SdfViewsFilterRateDetail, opened, (((opened != 0u) && ((sdfViewsRateVerdict & SdfViewsRateOwn) != 0u)) ? 1u : 0u), 0u, 0u, 0u);
    }
}

#include "sdf-pixel-entry.hlsli"
