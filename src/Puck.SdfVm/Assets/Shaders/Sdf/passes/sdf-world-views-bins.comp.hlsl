// The bins pass of a binned view (SdfWorldPackage.Parts.ViewsBins): two dispatches the pushed index chooses between,
// over the shade bins the filter pass counted (sdf-views-filter.hlsli). Step zero, one group, turns each bin's tile count
// into its first entry in the tile list and zeroes the scatter's cursors. Step one, an invocation a tile, writes each tile
// into its bin's range of the tile list (the bin the filter pass wrote for it), in no particular order within a bin, and
// writes the indirect arguments of the job of each bin its index names, a job of a bin's tiles past its count dispatching
// nothing.
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-filter.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID) {
    uint viewIndex = worldViewOf(0u);
    uint base = sdfShadeBinsBase(viewIndex);

    if (pushedIndex.index == 0u) {
        uint tiles = sdfShadeTileCount();
        sdfShadeTilesRW[(base + SDF_SHADE_PROG_CURSOR_WORD) + lane.x] = 0u;
        if (lane.x == 0u) {
            uint offset = 0u;

            for (uint bin = 0u; (bin < SDF_SHADE_BINS); bin++) {
                uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + bin];

                sdfShadeTilesRW[(base + SdfShadeOffsetWord) + bin] = offset;
                sdfShadeTilesRW[(base + SdfShadeCursorWord) + bin] = 0u;
                offset += count;
            }

            uint progOffset = 0u;
            for (uint p = 0u; (p < SDF_SHADE_PROG_LISTS); p++) {
                uint pCount = sdfShadeTilesRW[(base + SDF_SHADE_PROG_COUNT_WORD) + p];

                sdfShadeTilesRW[(base + SDF_SHADE_PROG_OFFSET_WORD) + p] = progOffset;
                progOffset += pCount;
            }
            sdfShadeTilesRW[base + SDF_SHADE_PROG_OVERFLOW_WORD] = ((progOffset > (SDF_SHADE_PROG_TILE_FACTOR * tiles)) ? 1u : 0u);
        }
        DeviceMemoryBarrierWithGroupSync();
        // Compacted per-program-bit single-job indirect arguments (0..31 full-rate shaded, 32..63 quarter-rate shaded).
        {
            bool quarter = (lane.x >= SDF_SHADE_PROG_BITS);
            uint bin = (quarter ? (SdfShadeBinShaded | SDF_SHADE_BIN_QUARTER) : SdfShadeBinShaded);
            uint perGroup = (quarter ? SDF_SHADE_QUARTER_TILES : 1u);
            uint overflow = sdfShadeTilesRW[base + SDF_SHADE_PROG_OVERFLOW_WORD];
            uint count = ((overflow != 0u)
                ? sdfShadeTilesRW[(base + SdfShadeCountWord) + bin]
                : sdfShadeTilesRW[(base + SDF_SHADE_PROG_COUNT_WORD) + lane.x]);
            uint width = sdfShadeBinWidth(bin);
            uint word = sdfShadeProgArgumentWord(viewIndex, lane.x);

            sdfShadeArgumentsRW[word] = (((width != 0u) && (count > 0u)) ? min((((count + perGroup) - 1u) / perGroup), width) : 0u);
            sdfShadeArgumentsRW[word + 1u] = 1u;
            sdfShadeArgumentsRW[word + 2u] = 1u;
        }
        // Each recorded bin's tiles, and the pixels they cover, into the pass's detail row of that bin
        // (SdfWorldPassRecorder.WorkDetails labels a row for every bin).
        if ((lane.x < SDF_SHADE_BINS) && (sdfShadeBinWidth(lane.x) != 0u)) {
            uint count = sdfShadeTilesRW[(base + SdfShadeCountWord) + lane.x];

            puckCountDetail(lane.x, count, (count * (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)), 0u, 0u, 0u);
        }
        return;
    }

    uint tiles = sdfShadeTileCount();

    uint progOverflow = sdfShadeTilesRW[base + SDF_SHADE_PROG_OVERFLOW_WORD];

    // A tile an invocation, striding by the most invocations one dispatch axis may hold (65535 groups of 64), so an
    // extent past that many tiles still scatters every tile; the host dispatches at most that many groups.
    for (uint tile = id.x; (tile < tiles); tile += (65535u * 64u)) {
        uint tileBin = sdfShadeTilesRW[sdfShadeTileBinWord(viewIndex, tile)];
        uint slot;

        InterlockedAdd(sdfShadeTilesRW[(base + SdfShadeCursorWord) + tileBin], 1u, slot);
        sdfShadeTilesRW[sdfShadeListWord(viewIndex, (sdfShadeTilesRW[(base + SdfShadeOffsetWord) + tileBin] + slot))] = tile;
        if (((tileBin & 1u) != 0u) && (progOverflow == 0u)) {
            uint qOff = (((tileBin & SDF_SHADE_BIN_QUARTER) != 0u) ? SDF_SHADE_PROG_BITS : 0u);
            uint bits = sdfShadeTilesRW[sdfShadeTileProgramsWord(viewIndex, tile)];
            [loop] while (bits != 0u) {
                uint b = firstbitlow(bits);
                bits &= (bits - 1u);
                uint list = (qOff + b);
                uint pSlot;

                InterlockedAdd(sdfShadeTilesRW[(base + SDF_SHADE_PROG_CURSOR_WORD) + list], 1u, pSlot);
                sdfShadeTilesRW[sdfShadeProgListWord(viewIndex, (sdfShadeTilesRW[(base + SDF_SHADE_PROG_OFFSET_WORD) + list] + pSlot))] = tile;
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
