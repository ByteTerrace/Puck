// The glass tiles' upkeep (SdfKernel.GlassTiles) on the glass interface, three steps the pushed index chooses
// (SdfGlassTilesRecorder), each costing the tiles the glass covers rather than the image:
// - SdfGlassTilesClearSums, from the glass clear: each group zeroes the glass sums slot and the slot word of listed tiles,
//   a tile a group at a time striding by the groups dispatched (passGroup.glassJobs.y in the clear's block), so every
//   slot no listed tile holds is zero again, owner word included, and every slot word is zero before the raster claims
//   (frame/sdf-glass-tiles.hlsli). A lane counts a texel for each pixel it clears.
// - SdfGlassTilesClearMasks, from the glass clear once the first step has read the list: zeroes the header and both
//   masks, an invocation a word, so the raster marks from nothing and no tile shows before the shading pass says so. The
//   list keeps its words, which nothing reads past the count.
// - SdfGlassTilesList, from the glass tiles pass, one group: compacts the marked mask into the tile list in increasing
//   tile order, a chunk of mask words at a time (a word a lane, its bits placed after the earlier lanes' by a group scan
//   of the words' bit counts), writes the count, then the glass shading pass's indirect arguments, a record a job of the
//   plan (passGroup.glassJobs: the tiles a job dispatches at most and the jobs), each the listed tiles past the job's
//   first, at most a job's width, so the shading pass dispatches a group for each listed tile and none for any other.
//   It counts a texel for each pixel of a listed tile, and in its detail rows (SdfGlassTilesRecorder.ListDetails) the
//   pool's slots, the listed tiles a slot holds and those the pool held none for, each as steps.
#define SDF_GLASS_TILES_WRITTEN
#include "../isa/sdf-glass.interface.hlsli"
#include "../frame/sdf-glass.hlsli"

static const uint SdfGlassTilesClearSums = 0u;
static const uint SdfGlassTilesClearMasks = 1u;
static const uint SdfGlassTilesList = 2u;
// The invocations of a group, SdfGlassTilesRecorder.GroupSize on the host.
static const uint SdfGlassTilesGroupSize = 256u;
// The list step's detail rows, in SdfGlassTilesRecorder.ListDetails' order.
static const uint SdfGlassTilesSlotsDetail = 0u;
static const uint SdfGlassTilesClaimedDetail = 1u;
static const uint SdfGlassTilesUnslottedDetail = 2u;

// The list step's scan of a chunk's bit counts, and the clear's slot of the tile its group zeroes.
groupshared uint sdfGlassTilesScan[SdfGlassTilesGroupSize];
groupshared uint sdfGlassTilesSlotWord;

[numthreads(256, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID) {
    uint step = pushedIndex.index;
    uint words;
    uint stride;

    sdfGlassTilesRW.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint texels = 0u;

    if (step == SdfGlassTilesClearSums) {
        uint dispatched = max(passGroup.glassJobs.y, 1u);
        uint count = min(sdfGlassTilesRW[0], capacity);
        uint sums;

        sdfGlassSumsClearRW.GetDimensions(sums, stride);

        uint slots = sdfGlassSlotCapacity(sums);

        // Uniform across the group: every lane takes the same entries.
        [loop]
        for (uint entry = group.x; (entry < count); entry += dispatched) {
            uint tile = sdfGlassTilesRW[sdfGlassTileListWord(capacity, entry)];

            // The list names no tile past the capacity; one the pool held no slot for has no sums to zero.
            if (lane.x == 0u) {
                sdfGlassTilesSlotWord = ((tile < capacity) ? sdfGlassTilesRW[sdfGlassTileSlotWord(capacity, tile)] : 0u);
            }
            GroupMemoryBarrierWithGroupSync();

            uint slot;
            bool held = (sdfGlassSlotOf(sdfGlassTilesSlotWord, slot) && (slot < slots));

            GroupMemoryBarrierWithGroupSync();
            if (held) {
                uint first = (slot * SDF_GLASS_SLOT_WORDS);

                [loop]
                for (uint word = lane.x; (word < SDF_GLASS_SLOT_WORDS); word += SdfGlassTilesGroupSize) {
                    sdfGlassSumsClearRW[(first + word)] = 0u;
                }
                texels += ((lane.x < SDF_GLASS_TILE_PIXELS) ? 1u : 0u);
            }
            if ((lane.x == 0u) && (tile < capacity)) {
                sdfGlassTilesRW[sdfGlassTileSlotWord(capacity, tile)] = 0u;
            }
        }
    } else if (step == SdfGlassTilesClearMasks) {
        // The host dispatches an invocation a word the clear zeroes (SdfWorldPackage.GlassTileClearWords).
        if (id.x < sdfGlassTileClearWords(capacity)) {
            sdfGlassTilesRW[sdfGlassTileClearWord(capacity, id.x)] = 0u;
        }
    } else if (step == SdfGlassTilesList) {
        uint maskWords = sdfGlassTileMaskWords(capacity);
        uint listed = 0u;
        uint claimed = 0u;
        uint unslotted = 0u;

        [loop]
        for (uint base = 0u; (base < maskWords); base += SdfGlassTilesGroupSize) {
            uint word = (base + lane.x);
            uint bits = ((word < maskWords) ? sdfGlassTilesRW[sdfGlassTileMarkedWord(word * 32u)] : 0u);
            uint bitCount = countbits(bits);

            // An inclusive scan of the chunk's bit counts, uniform across the group.
            sdfGlassTilesScan[lane.x] = bitCount;
            GroupMemoryBarrierWithGroupSync();
            [unroll]
            for (uint reach = 1u; (reach < SdfGlassTilesGroupSize); reach <<= 1u) {
                uint before = ((lane.x >= reach) ? sdfGlassTilesScan[(lane.x - reach)] : 0u);

                GroupMemoryBarrierWithGroupSync();
                sdfGlassTilesScan[lane.x] += before;
                GroupMemoryBarrierWithGroupSync();
            }

            uint entry = ((listed + sdfGlassTilesScan[lane.x]) - bitCount);

            [loop]
            while (bits != 0u) {
                uint tile = ((word * 32u) + firstbitlow(bits));

                sdfGlassTilesRW[sdfGlassTileListWord(capacity, entry)] = tile;
                if (sdfGlassTilesRW[sdfGlassTileSlotWord(capacity, tile)] != 0u) { claimed++; } else { unslotted++; }
                entry++;
                bits &= (bits - 1u);
            }
            listed += sdfGlassTilesScan[(SdfGlassTilesGroupSize - 1u)];
            // The next chunk's scan overwrites what every lane has just read.
            GroupMemoryBarrierWithGroupSync();
        }
        if (lane.x == 0u) {
            uint sums;

            sdfGlassSums.GetDimensions(sums, stride);
            sdfGlassTilesRW[0] = listed;
            texels = (listed * SDF_GLASS_TILE_PIXELS);
            puckCountDetail(SdfGlassTilesSlotsDetail, sdfGlassSlotCapacity(sums), 0u, 0u, 0u, 0u);
        }
        puckCountDetail(SdfGlassTilesClaimedDetail, claimed, 0u, 0u, 0u, 0u);
        puckCountDetail(SdfGlassTilesUnslottedDetail, unslotted, 0u, 0u, 0u, 0u);

        uint width = max(passGroup.glassJobs.x, 1u);
        uint jobs = passGroup.glassJobs.y;

        [loop]
        for (uint job = lane.x; (job < jobs); job += SdfGlassTilesGroupSize) {
            uint firstTile = (job * width);

            sdfGlassArgumentsRW[(3u * job)] = ((listed > firstTile) ? min((listed - firstTile), width) : 0u);
            sdfGlassArgumentsRW[((3u * job) + 1u)] = 1u;
            sdfGlassArgumentsRW[((3u * job) + 2u)] = 1u;
        }
    }
    puckCountWork(0u, texels);
}
