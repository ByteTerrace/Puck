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
groupshared uint sdfViewsTileVerdict;

// A surveyed surface has one material, so its anchor gives the same owner and ink demand
// as every sample, including a quarter phase that omits the anchor. Mixed tiles shade in full.
void sdfViewsClassify(uint2 group, uint index, uint viewIndex) {
    uint2 origin = group * SDF_VISIBILITY_GROUP_EDGE;
    uint2 lane = uint2(index % SDF_VISIBILITY_GROUP_EDGE, index / SDF_VISIBILITY_GROUP_EDGE);
    SdfPixel p = sdfPixelAt(worldView(), origin + lane, viewIndex);
    bool first = index == 0u;
    if (first) {
        sdfViewsTilePrograms = 0u;
        sdfViewsTileEdges = 0u;
        sdfViewsTileVerdict = SdfViewsRateQuarter;
    }
    GroupMemoryBarrierWithGroupSync();

    uint survey;
    uint vote = sdfViewsRateVerdictOf(p, index, survey);
    PUCK_WAVE_FOLD_MIN(sdfViewsTileVerdict, vote, index < 8u);
    uint owners = 0u;
    bool readsEdges = false;
    if (p.active && (first || (survey & SdfViewsRateSurface) == 0u)) {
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
        uint verdict = sdfViewsTileVerdict;
        bool quarter = verdict == SdfViewsRateQuarter;
        uint tileBin = ((((sdfViewsTilePrograms & SDF_SHADE_TILE_PROGRAMS) == 0u) ? SdfShadeBinPlain : SdfShadeBinShaded) | (quarter ? SDF_SHADE_BIN_QUARTER : 0u));
        uint tile = sdfShadeTileOf(p.pixel);

        sdfShadeTilesRW[sdfShadeTileProgramsWord(p.viewIndex, tile)] = sdfViewsTilePrograms;
        sdfShadeTilesRW[sdfShadeTileBinWord(p.viewIndex, tile)] = sdfShadeTileDecision(tileBin, survey, verdict, quarter ? 0u : sdfViewsTileEdges);
        InterlockedAdd(sdfShadeTilesRW[(sdfShadeBinsBase(p.viewIndex) + SdfShadeCountWord) + tileBin], 1u);
        // A shaded bin's tile counts once for each owner its program mask marks (SdfWorldPackage.ShadeOwners), which the
        // bins pass lists it under; at most one pass a bit of the mask.
        if ((tileBin & SdfShadeBinShaded) != 0u) {
            uint mask = sdfViewsTilePrograms;

            for (uint visit = 0u; (visit < SDF_SHADE_OWNERS) && (mask != 0u); visit++) {
                uint owner = firstbitlow(mask);

                mask &= (mask - 1u);
                InterlockedAdd(sdfShadeTilesRW[((sdfShadeBinsBase(p.viewIndex) + SDF_SHADE_OWNER_COUNT_WORD) + sdfShadeOwnerSlot(tileBin, owner))], 1u);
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

            for (uint slot = 0u; (slot < (SDF_SHADE_OWNER_BINS * SDF_SHADE_OWNERS)); slot++) {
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
        uint tileBin = sdfShadeTileBin(sdfShadeTilesRW[sdfShadeTileBinWord(viewIndex, tile)]);
        uint slot;

        InterlockedAdd(sdfShadeTilesRW[(base + SdfShadeCursorWord) + tileBin], 1u, slot);
        sdfShadeTilesRW[sdfShadeListWord(viewIndex, (sdfShadeTilesRW[(base + SdfShadeOffsetWord) + tileBin] + slot))] = tile;
        // A shaded tile under each owner its program mask marks, using the counts from classification; at most
        // one pass a bit of the mask.
        if (((tileBin & SdfShadeBinShaded) != 0u) && !overflowed) {
            uint owners = sdfShadeTilesRW[sdfShadeTileProgramsWord(viewIndex, tile)];

            for (uint visit = 0u; (visit < SDF_SHADE_OWNERS) && (owners != 0u); visit++) {
                uint owner = firstbitlow(owners);
                uint ownerSlot = sdfShadeOwnerSlot(tileBin, owner);
                uint entry;

                owners &= (owners - 1u);
                InterlockedAdd(sdfShadeTilesRW[(base + SDF_SHADE_OWNER_CURSOR_WORD) + ownerSlot], 1u, entry);
                sdfShadeTilesRW[sdfShadeOwnerListWord(viewIndex, (sdfShadeTilesRW[(base + SDF_SHADE_OWNER_OFFSET_WORD) + ownerSlot] + entry))] = tile;
            }
        }
        // The invocation's index is a job of every listed bin's owners too, at most SDF_SHADE_OWNER_JOBS of them: its
        // group count is the groups the owner's tiles past the job's first fill, or its whole bin's past an overflow.
        for (uint ownerBin = 1u; ((ownerBin < SDF_SHADE_BINS) && (tile < SDF_SHADE_OWNER_JOBS)); ownerBin += 2u) {
            uint perGroup = sdfShadeBinTilesPerGroup(ownerBin);
            uint jobTiles = (sdfShadeBinWidth(ownerBin) * perGroup);

            if ((jobTiles == 0u) || (tile >= (((tiles + jobTiles) - 1u) / jobTiles))) {
                continue;
            }

            uint first = (tile * jobTiles);
            uint binCount = sdfShadeTilesRW[(base + SdfShadeCountWord) + ownerBin];

            for (uint owner = 0u; (owner < SDF_SHADE_OWNERS); owner++) {
                uint count = (overflowed ? binCount : sdfShadeTilesRW[(base + SDF_SHADE_OWNER_COUNT_WORD) + sdfShadeOwnerSlot(ownerBin, owner)]);
                uint word = sdfShadeOwnerArgumentWord(viewIndex, ownerBin, owner, tile);

                sdfShadeArgumentsRW[word] = ((count > first) ? (((min((count - first), jobTiles) + perGroup) - 1u) / perGroup) : 0u);
                sdfShadeArgumentsRW[word + 1u] = 1u;
                sdfShadeArgumentsRW[word + 2u] = 1u;
            }
        }

        // The invocation's index is a job of every bin: its group count is the groups the bin's tiles past the job's first
        // fill, at most the bin's width. The host records each bin's jobs up to the extent's tiles at the tiles one of the
        // bin's jobs shades (SdfShadeDispatch).
        for (uint bin = 0u; (bin < SDF_SHADE_BINS); bin++) {
            uint perGroup = sdfShadeBinTilesPerGroup(bin);
            uint jobTiles = (sdfShadeBinWidth(bin) * perGroup);

            if ((jobTiles == 0u) || (tile >= (((tiles + jobTiles) - 1u) / jobTiles))) {
                continue;
            }

            uint first = (tile * jobTiles);
            uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + bin];
            uint word = sdfShadeArgumentWord(viewIndex, bin, tile);

            sdfShadeArgumentsRW[word] = ((count > first) ? (((min((count - first), jobTiles) + perGroup) - 1u) / perGroup) : 0u);
            sdfShadeArgumentsRW[word + 1u] = 1u;
            sdfShadeArgumentsRW[word + 2u] = 1u;
        }
    }
}
