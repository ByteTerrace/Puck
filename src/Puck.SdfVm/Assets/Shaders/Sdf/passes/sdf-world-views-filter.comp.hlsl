// The views filter pass of a binned view (SdfWorldPackage.Parts.ViewsFilter): each 8x8 group searches its tile for edges
// and filters its window, one phase after the other in the same group memory (sdf-views-tile.hlsli), writes every hit's
// edges and filtered occlusion, shadows and key light colour into the filter record, as its view's mode searches and
// filters, decides the tile's shading rate (sdf-views-rate.hlsli), and writes the tile's bin and light lists into the
// shade bins and counts the bin there (sdf-views-filter.hlsli, sdf-views-lights.hlsli).
// A tile no pixel of which has a program is a plain bin's; every other tile is a shading selection's bin; a tile whose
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

void sdfViewsFilterStage(SdfPixel p) {
    // The levers, the view's mode and the tile's rate decision are uniform across the group, so every lane reaches every
    // barrier or none does.
    bool ambientFilter = sdfViewsFiltersAmbient(p.viewMode);
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);
    bool edgeSearch = sdfViewsSearchesEdges(p.viewMode);
    bool rate = sdfViewsRateOpens(p);
    bool windowed = (ambientFilter || shadowFilter || rate);
    bool first = all((p.pixel % SDF_VISIBILITY_GROUP_EDGE) == 0u);
    uint visibilityRecord = worldVisibilityRecord(p.pixel, p.viewIndex);
    // Whether the pixel holds a hit, which the edge search needs before the rest of its sample is live.
    bool hit = (p.active && sdfVisibilityHit(sdfLoadVisibility(visibilityRecord)));
    uint record = sdfViewsFilterRecord(p.pixel, p.viewIndex);

    if (first) {
        sdfViewsTilePrograms = 0u;
    }
    bool anchored = sdfViewsRateOpen(p, rate);
    // A phase's barriers, or this one, order the initializations before any lane's bin or narrowing.
    if (!(windowed || edgeSearch)) {
        GroupMemoryBarrierWithGroupSync();
    }
    uint edges = SdfViewsEdgesNone;

    if (edgeSearch) {
        edges = sdfViewsSearchEdges(p, hit);

        if (hit) {
            sdfViewsFilterRecordsRW[record + 2u] = edges;
            sdfWorkTexels = 1u;
        }
    }

    SdfSurfaceSample s = (SdfSurfaceSample)0;

    if (p.active) {
        s = sdfLoadSurfaceSample(visibilityRecord);
    }

    float3 surfacePoint = sdfPixelSurfacePoint(p, s.t);

    // The filter's window serves the taps and the rate decision; the barrier after the program bits frees it.
    if (windowed) {
        sdfViewsFilterLoad(p, shadowFilter, rate);
        if (ambientFilter || shadowFilter) {
            float ambient;
            float4 shadows;
            float3 tint;

            sdfViewsFilterTaps(p, hit, surfacePoint, s.normal, s.t, ambient, shadows, tint);
            if (hit) {
                uint2 words = sdfViewsFilterPack(ambient, shadows);

                sdfViewsFilterRecordsRW[record] = words.x;
                sdfViewsFilterRecordsRW[record + 1u] = words.y;
                if (shadowFilter) {
                    sdfViewsFilterRecordsRW[record + 3u] = sdfPackShadowTint(tint);
                }
                sdfWorkTexels = 1u;
            }
        }
        sdfViewsRateNarrow(p, rate, edges, surfacePoint);
    }
    if (hit) {
        SdfShadeBinding binding = sdfShadeBinding(s.material);
        if (sdfShadeBound(binding)) {
            uint identity = sdfShadeRead(binding.range.xy, SDF_SHADE_IDENTITY_VECTOR).x;
            InterlockedOr(sdfViewsTilePrograms, 1u << (identity & 31u));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // The tile's depth-clustered light lists and occluder mask, which sdfViewsTileLights stores into the shade bins and
    // the binned views kernels walk by: every lane joins the tile's boxes with the point and the material the views stage
    // shades its pixel by. The view's mode is uniform across the group, so every lane reaches the tile's barriers.
    sdfViewsTileLights(p, worldFinalShadingMode(p.viewMode), (s.hit && (s.material < SDF_SCREEN_MATERIAL)), surfacePoint, s.t);

    if (first) {
        uint tileBin = ((sdfViewsTilePrograms == 0u ? SdfShadeBinPlain : SdfShadeBinShaded)
            | ((sdfViewsRateQualifies != 0u) ? SDF_SHADE_BIN_QUARTER : 0u));
        uint tile = sdfShadeTileOf(p.pixel);

        sdfShadeTilesRW[sdfShadeTileProgramsWord(p.viewIndex, tile)] = sdfViewsTilePrograms;
        sdfShadeTilesRW[sdfShadeTileBinWord(p.viewIndex, tile)] = tileBin;
        InterlockedAdd(sdfShadeTilesRW[(sdfShadeBinsBase(p.viewIndex) + SdfShadeCountWord) + tileBin], 1u);
    }

    // The tiles that decided, as steps, and those the anchor held open, as texels; the bins pass counts those that
    // qualified.
    uint opened = ((first && rate) ? 1u : 0u);

    if (WaveActiveAnyTrue(opened != 0u)) {
        puckCountDetail(SdfViewsFilterRateDetail, opened, (anchored ? 1u : 0u), 0u, 0u, 0u);
    }
}

#include "sdf-pixel-entry.hlsli"
