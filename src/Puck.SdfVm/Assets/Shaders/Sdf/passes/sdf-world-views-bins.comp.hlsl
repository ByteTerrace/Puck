// The bins pass classifies one tile per group, prefixes its counts, then scatters one tile
// per invocation. The filter and views consume the same ranges and indirect jobs.
#define SDF_VIEWS_FILTER_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-light-stage.hlsli"
#include "sdf-views-filter.hlsli"
#include "sdf-views-rate.hlsli"
#include "Shared/wave-fold.hlsli"

groupshared uint sdfViewsTilePrograms;
groupshared uint sdfViewsTileEdges;
// The half the surface pass's survey left the tile this frame (frame/sdf-view-tiles.hlsli), zero in a view that does
// not survey, which binds the tables' dummy at the rate tiles.
groupshared uint sdfViewsTileSurvey;

// A tile that holds this frame (sdfViewsRateHolds, the survey's decision) is classified no further: it enters no bin,
// and its pixels' programs are read on its turn. A tile whose survey found one material takes its owner and its ink
// demand from its first pixel; any other, and every tile of a view that does not survey, reads every pixel's.
void sdfViewsClassify(uint2 group, uint index, uint viewIndex) {
    uint2 origin = group * SDF_VISIBILITY_GROUP_EDGE;
    uint2 lane = uint2(index % SDF_VISIBILITY_GROUP_EDGE, index / SDF_VISIBILITY_GROUP_EDGE);
    SdfPixel p = sdfPixelAt(worldView(), origin + lane, viewIndex);
    bool first = index == 0u;
    bool surveys = sdfViewsRateSurveys(p.viewMode);
    bool decides = sdfViewsRateDecides(p.viewMode);
    if (first) {
        uint half = 0u;

        [branch] if (surveys) {
            half = sdfViewsRateHalfOf(sdfViewsRateTiles[sdfViewsRateTileWord(viewIndex, sdfShadeTileOf(origin))]);
        }
        sdfViewsTilePrograms = 0u;
        sdfViewsTileEdges = 0u;
        sdfViewsTileSurvey = half;
    }
    GroupMemoryBarrierWithGroupSync();

    uint survey = sdfViewsTileSurvey;
    bool holds = and(decides, sdfViewsRateHolds(survey, group));
    bool whole = or(!surveys, ((survey & SdfViewsRateMixed) != 0u));
    uint owners = 0u;
    bool readsEdges = false;
    if (!holds && p.active && (first || whole)) {
        SdfVisibility visible = sdfLoadVisibility(worldVisibilityRecord(p.pixel, viewIndex));
        int material = sdfVisibilityHit(visible) ? visible.material : -1;
        SdfShadeBinding binding = sdfShadeBinding(material);
        if (sdfShadeBound(binding)) {
            uint identity = sdfShadeRead(binding.range.xy, SDF_SHADE_IDENTITY_VECTOR).x;
            owners = 1u << (identity % 30u);
            if (sdfShadeOwnsMaterial(material, SDF_SHADE_READY_VIEWS_BINNED)) { owners |= SDF_SHADE_TILE_INTERPRETED; }
            readsEdges = sdfViewsSearchesEdges(p.viewMode) &&
                (((sdfShadeReadsOf(binding) & SDF_SHADE_READ_EDGES) != 0u) || sdfShadeHas(binding, 3u));
        } else {
            owners = SDF_SHADE_TILE_PLAIN;
        }
    }
    PUCK_WAVE_FOLD_OR(sdfViewsTilePrograms, owners, true);
    PUCK_WAVE_FOLD_OR(sdfViewsTileEdges, 1u, readsEdges);
    GroupMemoryBarrierWithGroupSync();

    if (first) {
        uint tileBin = (((sdfViewsTilePrograms & SDF_SHADE_TILE_PROGRAMS) == 0u) ? SdfShadeBinPlain : SdfShadeBinShaded);
        uint tile = sdfShadeTileOf(p.pixel);
        uint flags = ((holds ? SdfShadeTileHeld : 0u)
            | (and(surveys, ((survey & SdfViewsRateMoved) == 0u)) ? SdfShadeTileUnmoved : 0u)
            | (and(decides, sdfViewsRateStarved(survey, group)) ? SdfShadeTileStarved : 0u)
            | ((sdfViewsTileEdges != 0u) ? SdfShadeTileSearches : 0u));

        sdfShadeTilesRW[sdfShadeTileProgramsWord(p.viewIndex, tile)] = sdfViewsTilePrograms;
        sdfShadeTilesRW[sdfShadeTileBinWord(p.viewIndex, tile)] = sdfShadeTileDecision(tileBin, flags);
        if (!holds) {
            InterlockedAdd(sdfShadeTilesRW[(sdfShadeBinsBase(p.viewIndex) + SdfShadeCountWord) + tileBin], 1u);
        }
        // Each tile of a view that decides into its one row.
        if (decides) {
            puckCountDetail(sdfViewsRateRow(survey, group), 1u, 0u, 0u, 0u, 0u);
        }
        // A shaded bin's tile counts once for each owner its program mask marks (SdfWorldPackage.ShadeOwners), which the
        // bins pass lists it under; at most one pass a bit of the mask. A held tile's mask is empty.
        if ((tileBin & SdfShadeBinShaded) != 0u) {
            uint mask = sdfViewsTilePrograms;

            for (uint visit = 0u; (visit < SDF_SHADE_OWNERS) && (mask != 0u); visit++) {
                uint owner = firstbitlow(mask);

                mask &= (mask - 1u);
                InterlockedAdd(sdfShadeTilesRW[((sdfShadeBinsBase(p.viewIndex) + SDF_SHADE_OWNER_COUNT_WORD) + owner)], 1u);
            }
        }
    }
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
    uint viewIndex = worldViewOf(0u);
    uint base = sdfShadeBinsBase(viewIndex);

    if (pushedIndex.index == 2u) {
        sdfViewsClassify(group.xy, lane.x, viewIndex);
        return;
    }
    if (pushedIndex.index == 0u) {
        if (lane.x == 0u) {
            uint offset = 0u;

            for (uint bin = 0u; (bin < SDF_SHADE_BINS); bin++) {
                uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + bin];

                sdfShadeTilesRW[(base + SdfShadeOffsetWord) + bin] = offset;
                sdfShadeTilesRW[(base + SdfShadeCursorWord) + bin] = 0u;
                offset += count;
            }

            uint owned = 0u;

            for (uint slot = 0u; (slot < SDF_SHADE_OWNERS); slot++) {
                uint count = sdfShadeTilesRW[(base + SDF_SHADE_OWNER_COUNT_WORD) + slot];

                sdfShadeTilesRW[(base + SDF_SHADE_OWNER_OFFSET_WORD) + slot] = owned;
                sdfShadeTilesRW[(base + SDF_SHADE_OWNER_CURSOR_WORD) + slot] = 0u;
                owned += count;
            }
            sdfShadeTilesRW[base + SDF_SHADE_OWNER_OVERFLOW_WORD] = ((owned > sdfShadeOwnerCapacity()) ? 1u : 0u);
        }
        DeviceMemoryBarrierWithGroupSync();
        // Each recorded bin's tiles, and the pixels they cover, into the pass's detail row of that bin
        // (SdfWorldPassRecorder.WorkDetails labels a row for every bin).
        if ((lane.x < SDF_SHADE_BINS) && (sdfShadeBinWidth(lane.x) != 0u)) {
            uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + lane.x];

            puckCountDetail(lane.x, count, (count * (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)), 0u, 0u, 0u);
        }
        return;
    }

    uint tiles = sdfShadeTileCount();
    bool overflowed = (sdfShadeTilesRW[base + SDF_SHADE_OWNER_OVERFLOW_WORD] != 0u);

    // A tile an invocation, striding by the most invocations one dispatch axis may hold (65535 groups of 64), so an
    // extent past that many tiles still scatters every tile; the host dispatches at most that many groups.
    for (uint tile = id.x; (tile < tiles); tile += (65535u * 64u)) {
        uint decision = sdfShadeTilesRW[sdfShadeTileBinWord(viewIndex, tile)];
        uint tileBin = sdfShadeTileBin(decision);
        bool listed = !sdfShadeTileHeld(decision);

        // A held tile enters no list, as it entered no count.
        if (listed) {
            uint slot;

            InterlockedAdd(sdfShadeTilesRW[(base + SdfShadeCursorWord) + tileBin], 1u, slot);
            sdfShadeTilesRW[sdfShadeListWord(viewIndex, (sdfShadeTilesRW[(base + SdfShadeOffsetWord) + tileBin] + slot))] = tile;
        }
        // A shaded tile under each owner its program mask marks, using the counts from classification; at most
        // one pass a bit of the mask.
        if (listed && ((tileBin & SdfShadeBinShaded) != 0u) && !overflowed) {
            uint owners = sdfShadeTilesRW[sdfShadeTileProgramsWord(viewIndex, tile)];

            for (uint visit = 0u; (visit < SDF_SHADE_OWNERS) && (owners != 0u); visit++) {
                uint owner = firstbitlow(owners);
                uint entry;

                owners &= (owners - 1u);
                InterlockedAdd(sdfShadeTilesRW[(base + SDF_SHADE_OWNER_CURSOR_WORD) + owner], 1u, entry);
                sdfShadeTilesRW[sdfShadeOwnerListWord(viewIndex, (sdfShadeTilesRW[(base + SDF_SHADE_OWNER_OFFSET_WORD) + owner] + entry))] = tile;
            }
        }
        // The invocation's index is a job of every listed bin's owners too, at most SDF_SHADE_OWNER_JOBS of them: its
        // group count is the groups the owner's tiles past the job's first fill, or its whole bin's past an overflow.
        uint ownerTiles = sdfShadeBinWidth(SdfShadeBinShaded);

        if ((tile < SDF_SHADE_OWNER_JOBS) && (ownerTiles != 0u) && (tile < (((tiles + ownerTiles) - 1u) / ownerTiles))) {
            uint first = (tile * ownerTiles);
            uint binCount = sdfShadeTilesRW[(base + SdfShadeCountWord) + SdfShadeBinShaded];

            for (uint owner = 0u; (owner < SDF_SHADE_OWNERS); owner++) {
                uint count = (overflowed ? binCount : sdfShadeTilesRW[(base + SDF_SHADE_OWNER_COUNT_WORD) + owner]);
                uint word = sdfShadeOwnerArgumentWord(viewIndex, owner, tile);

                sdfShadeArgumentsRW[word] = ((count > first) ? min((count - first), ownerTiles) : 0u);
                sdfShadeArgumentsRW[word + 1u] = 1u;
                sdfShadeArgumentsRW[word + 2u] = 1u;
            }
        }

        // The invocation's index is a job of every bin: its group count is the groups the bin's tiles past the job's first
        // fill, at most the bin's width. The host records each bin's jobs up to the extent's tiles at the tiles one of the
        // bin's jobs shades (SdfShadeDispatch).
        for (uint bin = 0u; (bin < SDF_SHADE_BINS); bin++) {
            uint jobTiles = sdfShadeBinWidth(bin);

            if ((jobTiles == 0u) || (tile >= (((tiles + jobTiles) - 1u) / jobTiles))) {
                continue;
            }

            uint first = (tile * jobTiles);
            uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + bin];
            uint word = sdfShadeArgumentWord(viewIndex, bin, tile);

            sdfShadeArgumentsRW[word] = ((count > first) ? min((count - first), jobTiles) : 0u);
            sdfShadeArgumentsRW[word + 1u] = 1u;
            sdfShadeArgumentsRW[word + 2u] = 1u;
        }
    }
}
