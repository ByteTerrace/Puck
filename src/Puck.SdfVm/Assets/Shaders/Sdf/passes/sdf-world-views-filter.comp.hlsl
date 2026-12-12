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
#include "Shared/wave-fold.hlsli"

// Each program contributes one bit from its immutable identity, below the two top bits (SdfShadeHlsl.TileBit); collisions
// only keep extra groups alive. The top bits mark a pixel the interpreter owns (SDF_SHADE_TILE_INTERPRETED) and one no
// program shades (SDF_SHADE_TILE_PLAIN), neither of which alone makes a tile a shaded bin's.
groupshared uint sdfViewsTilePrograms;
// Whether a pixel the tile's bin shades wears a program that reads its edges: one whose edge members read the search
// (SDF_SHADE_READ_EDGES) or one with an ink phase, which runs only where an edge lies within the search's reach
// (sdfShadeInkPhase). The edges are read nowhere else (sdf-views-stage.hlsli, sdf-light-stage.hlsli), so a tile with
// none searches no edge and stores none.
groupshared uint sdfViewsTileEdges;
groupshared uint sdfViewsTileVerdict;

void sdfViewsFilterStage(SdfPixel p) {
    // The levers, the view's mode and the tile's rate are uniform across the group, so every lane reaches every barrier
    // or none does.
    bool ambientFilter = sdfViewsFiltersAmbient(p.viewMode);
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);
    bool edgeSearch = sdfViewsSearchesEdges(p.viewMode);
    bool windowed = or(ambientFilter, shadowFilter);
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    bool first = all(lane == 0u);
    uint visibilityRecord = worldVisibilityRecord(p.pixel, p.viewIndex);
    // Whether the pixel holds a hit and the material it shows, which the edge search and its demand need before the rest
    // of its sample is live: the rest is loaded after the search, so the search's registers hold none of it.
    SdfVisibility visible = (SdfVisibility)0;

    if (p.active) {
        visible = sdfLoadVisibility(visibilityRecord);
    }

    bool hit = (p.active && sdfVisibilityHit(visible));
    uint record = sdfViewsFilterRecord(p.pixel, p.viewIndex);

    if (first) {
        sdfViewsTilePrograms = 0u;
        sdfViewsTileEdges = 0u;
        sdfViewsTileVerdict = sdfViewsRateVerdictOf(p);
    }
    // Orders the initializations before any lane's bin or edge demand.
    GroupMemoryBarrierWithGroupSync();

    uint verdict = sdfViewsTileVerdict;
    bool quarter = (verdict == SdfViewsRateQuarter);
    // Whether the pass filters this lane's pixel: every pixel of a full-rate tile, and of a quarter tile the one of each
    // 2x2 cell its quarter bin shades.
    bool filters = (!quarter || all(p.pixel == sdfShadeQuarterSample((p.pixel - lane), (((lane.y / 2u) * 4u) + (lane.x / 2u)))));
    bool stores = (hit && filters);
    bool searching = and(edgeSearch, !quarter);
    uint edges = SdfViewsEdgesNone;

    if (searching) {
        bool reads = false;

        if (stores) {
            SdfShadeBinding binding = sdfShadeBinding(visible.material);

            reads = (sdfShadeBound(binding) && (((sdfShadeReadsOf(binding) & SDF_SHADE_READ_EDGES) != 0u) || sdfShadeHas(binding, 3u)));
        }
        PUCK_WAVE_FOLD_OR(sdfViewsTileEdges, 1u, reads);
        GroupMemoryBarrierWithGroupSync();
        // Read from group memory after its barrier, so uniform across the group.
        if (sdfViewsTileEdges != 0u) {
            edges = sdfViewsSearchEdges(p, hit);
        }
    }
    if (edgeSearch && stores) {
        sdfViewsFilterRecordsRW[record + 2u] = edges;
        sdfWorkTexels = 1u;
    }

    SdfSurfaceSample s = (SdfSurfaceSample)0;

    if (p.active) {
        s = sdfLoadSurfaceSample(visibilityRecord);
    }

    float3 surfacePoint = sdfPixelSurfacePoint(p, s.t);

    // The filter's window serves the taps; the barrier after the program bits frees it.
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
    }
    // The tile's programs are those of the pixels its bin shades, a quarter tile's sampled pixels alone, and whether the
    // interpreter owns one of them, as the views stage decides it (sdfShadeOwnsMaterial, a miss included).
    if (stores) {
        SdfShadeBinding binding = sdfShadeBinding(s.material);
        if (sdfShadeBound(binding)) {
            uint identity = sdfShadeRead(binding.range.xy, SDF_SHADE_IDENTITY_VECTOR).x;
            InterlockedOr(sdfViewsTilePrograms, (1u << (identity % 30u)));
        }
    }
    if (p.active && filters) {
        // The pixel's owner is decided as the binned views stage decides it (sdfShadeOwnsBinned). Views shades a hit its
        // mesh hit door rejects as a miss, but the surface pass wrote the hit only through the same door over the same
        // frame's draws, so every hit of a record passes it.
        int shaded = (s.hit ? s.material : -1);

        if (sdfShadeMaterialRange(shaded).y == 0u) {
            InterlockedOr(sdfViewsTilePrograms, SDF_SHADE_TILE_PLAIN);
        } else if (sdfShadeOwnsMaterial(shaded, SDF_SHADE_READY_VIEWS_BINNED)) {
            InterlockedOr(sdfViewsTilePrograms, SDF_SHADE_TILE_INTERPRETED);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // The tile's depth-clustered light lists and occluder mask, which sdfViewsTileLights stores into the shade bins and
    // the binned views kernels walk by: every lane joins the tile's boxes with the point and the material the views stage
    // shades its pixel by, a quarter tile's with its shaded pixels' alone. The view's mode is uniform across the group, so
    // every lane reaches the tile's barriers.
    sdfViewsTileLights(p, worldFinalShadingMode(p.viewMode), (s.hit && (s.material < SDF_SCREEN_MATERIAL) && filters), surfacePoint, s.t);

    if (first) {
        uint tileBin = ((((sdfViewsTilePrograms & SDF_SHADE_TILE_PROGRAMS) == 0u) ? SdfShadeBinPlain : SdfShadeBinShaded) | (quarter ? SDF_SHADE_BIN_QUARTER : 0u));
        uint tile = sdfShadeTileOf(p.pixel);

        sdfShadeTilesRW[sdfShadeTileProgramsWord(p.viewIndex, tile)] = sdfViewsTilePrograms;
        uint survey = 0u;
        [branch] if (verdict != SdfViewsRateDisabled) {
            survey = sdfViewsRateTiles[sdfViewsRateTileWord(p.viewIndex, tile)];
        }
        sdfShadeTilesRW[sdfShadeTileBinWord(p.viewIndex, tile)] = sdfShadeTileDecision(tileBin, survey);
        InterlockedAdd(sdfShadeTilesRW[(sdfShadeBinsBase(p.viewIndex) + SdfShadeCountWord) + tileBin], 1u);
        // A shaded bin's tile counts once for each owner its program mask marks (SdfWorldPackage.ShadeOwners), which the
        // bins pass lists it under; at most one pass a bit of the mask.
        if ((tileBin & SdfShadeBinShaded) != 0u) {
            uint owners = sdfViewsTilePrograms;

            for (uint visit = 0u; (visit < SDF_SHADE_OWNERS) && (owners != 0u); visit++) {
                uint owner = firstbitlow(owners);

                owners &= (owners - 1u);
                InterlockedAdd(sdfShadeTilesRW[((sdfShadeBinsBase(p.viewIndex) + SDF_SHADE_OWNER_COUNT_WORD) + sdfShadeOwnerSlot(tileBin, owner))], 1u);
            }
        }
    }

    if (first && (verdict != SdfViewsRateDisabled)) {
        puckCountDetail(SdfViewsFilterRateDetail, (verdict >= SdfViewsRateOwnFailed), (verdict >= SdfViewsRateNeighbours), 0u, 0u, 0u);
        puckCountDetail(verdict, 1u, ((sdfViewsTilePrograms & SDF_SHADE_TILE_PROGRAMS) != 0u), 0u, 0u, 0u);
    }
}

#include "sdf-pixel-entry.hlsli"
