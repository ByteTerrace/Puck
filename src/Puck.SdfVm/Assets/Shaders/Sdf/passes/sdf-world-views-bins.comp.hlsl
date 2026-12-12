// The bins pass of a binned view (SdfWorldPackage.Parts.ViewsBins): two dispatches the pushed index chooses between,
// over the shade bins the filter pass counted (sdf-views-filter.hlsli). Step zero, one group, turns each bin's tile count
// into its first entry in the tile list, and each listed bin's owner's count into its first entry in the owner list,
// zeroes the scatters' cursors, and marks the owner list overflowed where its tiles outnumber it. Step one, an invocation
// a tile, writes each tile into its bin's range of the tile list (the bin the filter pass wrote for it), and a shaded
// bin's tile into the range of each owner its program mask marks, in no particular order within a range, and writes the
// indirect arguments of the job of each bin and each listed owner its index names, a job past its range's count
// dispatching nothing. An overflowed owner list lists no tile, and every owner's jobs then cover their whole bin.
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-filter.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID) {
    uint viewIndex = worldViewOf(0u);
    uint base = sdfShadeBinsBase(viewIndex);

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
        // A shaded tile under each owner its program mask marks, the filter pass's count of which it is one of; at most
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
