// The glass tiles' upkeep (SdfKernel.GlassTiles) on the glass interface, three steps the pushed index chooses
// (SdfGlassTilesRecorder), each costing the tiles the glass covers rather than the image:
// - SdfGlassTilesClearSums, from the glass clear: each group takes a listed tile at a time, striding by the groups
//   dispatched (passGroup.glassJobs.y in the clear's block), keeps its slot word as its previous one, which the glass
//   probe lookup finds the tile's history by, then zeroes its slot's owner word and run of sums and its slot word, so
//   every slot no listed tile holds is zero again and every slot word is zero before the raster claims
//   (frame/sdf-glass-tiles.hlsli). A lane counts a texel for each pixel it clears.
// - SdfGlassTilesClearMasks, from the glass clear once the first step has read the list: zeroes the header and the three
//   masks, an invocation a word, so the raster marks from nothing and no tile shows before the shading pass says so. The
//   lists keep their words, which nothing reads past the counts.
// - SdfGlassTilesList, from the glass tiles pass, one group: compacts the marked mask into the tile list and the block
//   mask into the block list, each in increasing order, a chunk of mask words at a time (a word a lane, its bits placed
//   after the earlier lanes' by a group scan of the words' bit counts), writes the counts, then the glass passes'
//   indirect arguments: a record a job of the shading plan (passGroup.glassJobs: the tiles a job dispatches at most and
//   the jobs), each the listed tiles past the job's first, at most a job's width, so the shading pass dispatches a group
//   for each listed tile and none for any other; and in the buffer's last record a group for each listed block, which
//   the glass probe lookup dispatches by. It counts a texel for each pixel of a listed tile, and in its detail rows
//   (SdfGlassTilesRecorder.ListDetails) the pool's slots, the listed tiles a slot holds and those the pool held none for,
//   each as steps.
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

// The list step's scan of a chunk's bit counts, and the clear's slot word of the tile its group zeroes.
groupshared uint sdfGlassTilesScan[SdfGlassTilesGroupSize];
groupshared uint sdfGlassTilesSlotWord;

// Compacts the mask whose words start at `maskFirst` into the list whose entries start at `listFirst`, in increasing
// order, and returns the entries; for the tile mask (`tiles`, its capacity `capacity`) counts in `claimed` and
// `unslotted` the listed tiles a slot holds and those it does not. Uniform across the group.
uint sdfGlassTilesCompact(uint maskFirst, uint maskWords, uint listFirst, uint lane, bool tiles, uint capacity, inout uint claimed, inout uint unslotted) {
    uint listed = 0u;

    [loop]
    for (uint base = 0u; (base < maskWords); base += SdfGlassTilesGroupSize) {
        uint word = (base + lane);
        uint bits = ((word < maskWords) ? sdfGlassTilesRW[(maskFirst + word)] : 0u);
        uint bitCount = countbits(bits);

        // An inclusive scan of the chunk's bit counts, uniform across the group.
        sdfGlassTilesScan[lane] = bitCount;
        GroupMemoryBarrierWithGroupSync();
        [unroll]
        for (uint reach = 1u; (reach < SdfGlassTilesGroupSize); reach <<= 1u) {
            uint before = ((lane >= reach) ? sdfGlassTilesScan[(lane - reach)] : 0u);

            GroupMemoryBarrierWithGroupSync();
            sdfGlassTilesScan[lane] += before;
            GroupMemoryBarrierWithGroupSync();
        }

        uint entry = ((listed + sdfGlassTilesScan[lane]) - bitCount);

        [loop]
        while (bits != 0u) {
            uint member = ((word * 32u) + firstbitlow(bits));
            uint slot;

            sdfGlassTilesRW[(listFirst + entry)] = member;
            if (tiles) {
                if (sdfGlassSlotOf(sdfGlassTilesRW[sdfGlassTileSlotWord(capacity, member)], slot)) { claimed++; } else { unslotted++; }
            }
            entry++;
            bits &= (bits - 1u);
        }
        listed += sdfGlassTilesScan[(SdfGlassTilesGroupSize - 1u)];
        // The next chunk's scan overwrites what every lane has just read.
        GroupMemoryBarrierWithGroupSync();
    }
    return listed;
}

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
        uint count = min(sdfGlassTilesRW[SdfGlassTilesListedWord], capacity);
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

            if (held) {
                uint first = sdfGlassSumWord(slots, slot, 0u);

                [loop]
                for (uint word = lane.x; (word < (SDF_GLASS_SLOT_WORDS - SDF_GLASS_SLOT_HEADER_WORDS)); word += SdfGlassTilesGroupSize) {
                    sdfGlassSumsClearRW[(first + word)] = 0u;
                }
                if (lane.x == 0u) {
                    sdfGlassSumsClearRW[sdfGlassOwnerWord(slot)] = 0u;
                }
                texels += ((lane.x < SDF_GLASS_TILE_PIXELS) ? 1u : 0u);
            }
            if ((lane.x == 0u) && (tile < capacity)) {
                sdfGlassTilesRW[sdfGlassTilePreviousWord(capacity, tile)] = sdfGlassTilesSlotWord;
                sdfGlassTilesRW[sdfGlassTileSlotWord(capacity, tile)] = 0u;
            }
            // The next entry's slot word overwrites what every lane has just read.
            GroupMemoryBarrierWithGroupSync();
        }
    } else if (step == SdfGlassTilesClearMasks) {
        // The host dispatches an invocation a word the clear zeroes (SdfWorldPackage.GlassTileClearWords).
        if (id.x < sdfGlassTileClearWords(capacity)) {
            sdfGlassTilesRW[sdfGlassTileClearWord(capacity, id.x)] = 0u;
        }
    } else if (step == SdfGlassTilesList) {
        uint maskWords = sdfGlassTileMaskWords(capacity);
        uint claimed = 0u;
        uint unslotted = 0u;
        uint listed = sdfGlassTilesCompact(sdfGlassTileMarkedWord(0u), maskWords, sdfGlassTileListWord(capacity, 0u), lane.x, true, capacity, claimed, unslotted);
        uint blocks = sdfGlassTilesCompact(sdfGlassBlockMarkedWord(capacity, 0u), maskWords, sdfGlassBlockListWord(capacity, 0u), lane.x, false, capacity, claimed, unslotted);

        if (lane.x == 0u) {
            uint sums;
            uint arguments;

            sdfGlassSums.GetDimensions(sums, stride);
            sdfGlassArgumentsRW.GetDimensions(arguments, stride);
            sdfGlassTilesRW[SdfGlassTilesListedWord] = listed;
            sdfGlassTilesRW[SdfGlassBlocksListedWord] = blocks;
            texels = (listed * SDF_GLASS_TILE_PIXELS);
            puckCountDetail(SdfGlassTilesSlotsDetail, sdfGlassSlotCapacity(sums), 0u, 0u, 0u, 0u);

            // The probe lookup's record, the buffer's last (SdfWorldPackage.GlassProbeArgumentsRecord).
            uint record = ((arguments / 3u) - 1u) * 3u;

            sdfGlassArgumentsRW[record] = blocks;
            sdfGlassArgumentsRW[(record + 1u)] = 1u;
            sdfGlassArgumentsRW[(record + 2u)] = 1u;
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
