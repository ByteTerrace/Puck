// The views pass's depth-clustered light lists: each 8x8 tile of the render extent splits its shaded hits at the
// midpoint of the tile's ray-distance span into a near box and a far box, queries the frame's spatial light directory
// (sdfLightGrid, frame/sdf-lights.hlsli) for each non-empty box, culls against reach, photometric cutoff, indirect-light
// floor and tile-wide probe occlusion, and compacts two ascending light-index lists (sdfLightWalkStart). Every light kind
// — directional, rim, point, spot, line, and screen or emitter face area light (SDF_LIGHT_FACE) — is an index in one
// table, with no table-width mask anywhere in the tile; a pixel that walks no tile list walks its view's selection, the
// pass block's light masks (sdfViewLightList).
//
// One workgroup decides a tile (sdfViewsTileLights): the unsplit views kernels hold the two cluster lists in the tile's
// group memory (sdf-views-tile.hlsli), and for a binned view the filter pass allocates slices in the view's light-index pool in
// sdfShadeTiles and writes the nine cluster header words at sdfShadeTileLightsWord; the binned views kernels read them
// there (SDF_VIEWS_BINNED) with no barrier and no group state of their own. The pool holds a light both lists keep once: a
// tile's run is the near list's other lights, the lights both keep, then the far list's other lights, each part ascending,
// and the near header names the run's first nearCount words and the far header its last farCount. A tile the pool has no
// room for walks the view's selection instead (SdfShadeTileUnpooled), and the host grows the pool to what the tiles asked
// for.
//
// A tile also leaves out a traced ranged light (sdfLightTraces) that every answering probe slot blended by the tile's lit
// pixels marks completely occluded: a slot's occluded-light list holds every reaching light whose share is zero at a
// measured gather (sdfViewsProbesStoreSlot), so any light occluded across the whole tile is an entry of any measured
// slot's 12-word list, intersected across the tile's ring cells and pixel extras in group memory without a table-width
// mask.
//
// A binned view's filter pass also resolves up to SDF_SHADE_TILE_SHARED_LIGHTS traced lights' shares once for the tile
// (sdfViewsStoreTileShares): four words of packed 16-bit (lightIndex + 1) identifiers followed by four UNORM16-pair words
// for each of the four by four cells the tile's pixels blend (sdfViewsLightVisibility).
#ifndef PASSES_SDF_VIEWS_LIGHTS_HLSLI
#define PASSES_SDF_VIEWS_LIGHTS_HLSLI
#include "Shared/ordered-float.hlsli"
#include "Shared/prefix-sum.hlsli"
#include "Shared/wave-fold.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../shade/sdf-light.hlsli"
#include "sdf-views-probes.hlsli"
#include "sdf-views-filter.hlsli"

static const uint SdfShadeTileShareHeaderWords = (SDF_SHADE_TILE_SHARED_LIGHTS / 2u);
// The filter pass's detail rows, in SdfWorldPassRecorder.FilterDetails' order.
static const uint SdfViewsFilterDroppedDetail = 0u;
static const uint SdfViewsFilterClustersDetail = 1u;
static const uint SdfViewsFilterUnpooledDetail = 2u;
// The rate decision's row (sdf-world-views-filter.comp.hlsl).
static const uint SdfViewsFilterRateDetail = 3u;

#if SDF_SHADE_TILE_CLUSTER_WORDS != 9
#error A tile's cluster words are near (offset, count), far (offset, count), split depth, and four occluder-mask words.
#endif
#if (SDF_SHADE_TILE_SHARED_LIGHTS != 8) || ((SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE) != 2) || (SDF_SHADE_TILE_SHARE_WORDS != (4 + (16 * (SDF_SHADE_TILE_SHARED_LIGHTS / 2))))
#error A tile's shares are four packed-ID words and four words for each of the four by four cells its pixels blend.
#endif

// The most lights a view's table may hold for its pixels to walk their view's selection rather than their tiles' lists.
// Without tiles a pixel visits each light its view selects (sdfViewLightList: the pass block's masks, every light that
// may reach what the view shows), one visit a light of each side and none for a light the view leaves out; its tile's
// lists would narrow that to the lights reaching the tile's near or far box and seen by its probes. Building a tile's
// lists costs about the same whatever the lights (about 1 ms of the filter pass at 1920x1080 on the RTX 4070, and 0.3 ms
// of views reading them, at the waystation's five lights), so tiles pay only where the selected lights that cannot reach
// a tile's points cost a pixel more than that: a visit to such a light costs about 34 µs a light at full coverage (the
// lights lab's 512 lamps, walked whole: views 1.1 against 9.5 ms over its lit half). The threshold counts the
// table. The count is the pass block's, uniform across a dispatch,
// so every lane of a group takes the same side of the tile's barriers, and the filter pass and views decide alike.
static const uint SdfViewsTiledLights = 32u;

// Whether the view's pixels walk their tiles' light lists (sdfViewsTileLights): only a table past SdfViewsTiledLights.
bool sdfViewsTilesLights() {
    return (worldLightCount() > SdfViewsTiledLights);
}

#if defined(SDF_VIEWS_BINNED)
// Points a binned views pixel's probes at its tile's traced-light shares, which its filter pass stored for its tile's
// lists (sdfViewsStoreTileShares) or, in a view whose lights are not tiled, its view's selection
// (sdfViewsStoreSelectionShares), so its walk reads a resolved traced light's share of its slots from the tile's words
// (sdfViewsLightVisibility); a pixel that reads an extra, or none, keeps its slots' own words.
void sdfViewsProbesTile(inout SdfMeshProbes probes, SdfPixel p) {
#if !defined(SDF_VIEWS_OMIT_LIGHTS) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    if (sdfMeshAnswers(probes) && (probes.slotCells.x != 0u)) {
        probes.tileShares = (sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel)) + SdfShadeTileShareHeaderWords);
    }
#endif
}
// A binned kernel's depth-cluster light list and narrowed occluder mask, as the filter pass stored them for the pixel's
// tile and ray distance `t`; the view's whole table for a tile whose lists found no room in the pool
// (SdfShadeTileUnpooled), under the same mask, which the tile narrowed by every light its lists keep, and for every pixel of
// a view whose lights are not tiled (sdfViewsTilesLights), under the mask its filter pass narrowed to the tile for its
// selection (sdfViewsNarrowSelectionOccluders), where the view's mask holds any occluder.
SdfLightList sdfViewsTileLights(SdfPixel p, bool shades, bool lit, float3 surfacePoint, float t) {
    SdfLightList list = sdfViewLightList();

#if !defined(SDF_VIEWS_OMIT_LIGHTS) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    bool tiled = sdfViewsTilesLights();

    if (!shades || (!tiled && !any(list.occluders != 0u))) {
        return list;
    }

    uint word = sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel));

    if (tiled) {
        float split = asfloat(sdfShadeTiles[word + 4u]);
        bool farCluster = (max(t, 0.0) > split);
        uint count = sdfShadeTiles[word + (farCluster ? 3u : 1u)];

        if (count != SdfShadeTileUnpooled) {
            list.offset = sdfShadeTiles[word + (farCluster ? 2u : 0u)];
            list.count = count;
            list.direct = 0u;
        }
    }
    // The wave's union of its tiles' masks: an occluder a tile's mask leaves out adds nothing at its points
    // (frame/sdf-occluders.hlsli), so walking it there changes nothing, and the union is the wave's, one record load an
    // occluder for every lane.
    list.occluders = WaveActiveBitOr(uint4(sdfShadeTiles[word + 5u], sdfShadeTiles[word + 6u], sdfShadeTiles[word + 7u], sdfShadeTiles[word + 8u]));
#endif
    return list;
}
// The run a binned pixel's tile list lies in (SdfLightVisits): its tile's pool run, which starts at its near list, so the
// tile's near and far lanes walk it in one visit; the list's own first entry for a list of the view's selection.
uint sdfViewsTileRun(SdfPixel p, SdfLightList list) {
    if (list.direct != 0u) {
        return list.offset;
    }
    return sdfShadeTiles[sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel))];
}
#else

// The tile's nearest and farthest hit distance, each the bits of a non-negative float.
groupshared uint sdfViewsLightDepths[2];
// The two boxes in ordered bits (puckOrderedFromFloat): the near hits' low corner and high corner, then the far hits'.
groupshared uint sdfViewsLightBoxes[12];
// The least indirect luminance any lit pixel of the tile receives, as the bits of a non-negative float.
groupshared uint sdfViewsLightReceived;
// Tile-wide probe occlusion intersection over at most SdfViewsProbeListedLights (12) 16-bit (lightIndex + 1) IDs.
groupshared uint sdfViewsRefSlot;
groupshared uint sdfViewsHasUnoccluded;
groupshared uint sdfViewsOccludedMask;
groupshared uint sdfViewsOccludedIds[SdfViewsProbeListedLights];
#if defined(SDF_VIEWS_FILTER_PASS)
groupshared uint sdfViewsPoolOffset;
// A bit an entry of each sorted cluster list the other list also holds (a light both clusters keep): the near list's
// entries in the first SdfViewsListMaskWords words, the far list's in the next.
static const uint SdfViewsListMaskWords = (SDF_MAX_CLUSTER_LIGHTS / 32u);
groupshared uint sdfViewsSharedMasks[2u * SdfViewsListMaskWords];
#endif

void sdfViewsIntersectSlotZeroMask(uint slotRef) {
    uint first;
    uint stride;

    sdfViewsDecodeSlotRef(slotRef, first, stride);

    uint slotZeroMask = 0u;
    bool listed = true;

    // Every word of the list is loaded whatever the words before it hold, and the loop holds no branch, so it unrolls on
    // both targets and its loads wait on memory once rather than once a rank.
    [unroll]
    for (uint rank = 0u; (rank < SdfViewsProbeListedLights); rank++) {
        uint entry = sdfViewsProbeRecordBuffer[first + ((SdfViewsProbeListedWord + rank) * stride)];

        listed = (listed && ((entry & 0xFFFFu) != 0u));

        bool zero = (listed && ((entry >> 16u) == 0u));

        [unroll]
        for (uint b = 0u; (b < SdfViewsProbeListedLights); b++) {
            slotZeroMask |= ((zero && (sdfViewsOccludedIds[b] == entry)) ? (1u << b) : 0u);
        }
    }
    InterlockedAnd(sdfViewsOccludedMask, slotZeroMask);
}

bool sdfViewsTileOccludesTraced(uint lightIndex) {
    uint mask = sdfViewsOccludedMask;

    if ((mask == 0u) || (lightIndex >= SdfViewsProbeMaxLightIndex)) {
        return false;
    }

    uint id = (lightIndex + 1u);

    [loop]
    while (mask != 0u) {
        uint bit = firstbitlow(mask);

        mask &= (mask - 1u);
        if (sdfViewsOccludedIds[bit] == id) {
            return true;
        }
    }
    return false;
}

// The near list's and the far list's counts, which every light the tile keeps adds to (sdfViewsListAppend): each wave
// appends its kept lights of a chunk with one atomic and no barrier, in no fixed order, and the lists are sorted once
// built (sdfClusterLightsSort), so a list that holds every light it keeps is the same whatever order its lights came in.
// A list keeps at most SDF_MAX_CLUSTER_LIGHTS, and past that, which ones it keeps follows the waves' order.
groupshared uint sdfViewsListCounts[2];
PUCK_DEFINE_GROUP_APPEND(sdfViewsListAppend, sdfViewsListCounts)

void sdfViewsAppendClusterCells(uint lane, SdfLightGridInfo grid, uint lightLimit, float3 boxLow, float3 boxHigh,
    float floorNits, uint list) {
    uint3 queryLow = sdfLightGridCellOf(grid, boxLow);
    uint3 queryHigh = sdfLightGridCellOf(grid, boxHigh);

    [loop]
    for (uint z = queryLow.z; (z <= queryHigh.z); z++) {
        [loop]
        for (uint y = queryLow.y; (y <= queryHigh.y); y++) {
            uint row = (((z * grid.dims.y) + y) * grid.dims.x);
            uint start;
            uint end;

            sdfLightGridCellRangeSpan(grid, (row + queryLow.x), (row + queryHigh.x), start, end);
            [loop]
            for (uint chunk = start; (chunk < end); chunk += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
                uint entryWord = (chunk + lane);
                bool keep = false;
                uint encoded = 0u;

                if (entryWord < end) {
                    uint lightIndex;

                    if (sdfLightGridEntryFirstInRow(grid, entryWord, sdfLightGrid[entryWord], queryLow, y, z, lightIndex)
                        && (lightIndex < lightLimit)) {
                        SdfLight light = sdfLights[lightIndex];
                        bool traces = sdfLightTraces(light);

                        if (!(traces && sdfViewsTileOccludesTraced(lightIndex))
                            && sdfLightReachesBox(light, sdfLightPlace(light), boxLow, boxHigh, floorNits)) {
                            keep = true;
                            encoded = ((lightIndex << 1u) | (traces ? 1u : 0u));
                        }
                    }
                }

                uint slot = sdfViewsListAppend(list, keep);

                if (keep && (slot < SDF_MAX_CLUSTER_LIGHTS)) {
                    SDF_CLUSTER_LIGHTS_BUFFER[(list * SDF_MAX_CLUSTER_LIGHTS) + slot] = encoded;
                }
            }
        }
    }
}

#if defined(SDF_VIEWS_FILTER_PASS)
// Whether a light's share of the probes about a surface is read where it shades (sdfLightInputs' `traced`), so a tile
// may resolve it once (sdfViewsStoreShares): a traced ranged light (sdfLightTraces), and a directional whose record asks
// for shadows, which the probes answer wherever no cascade holds the point.
bool sdfViewsLightShared(SdfLight record) {
    return (sdfLightTraces(record) || ((record.Kind == SDF_LIGHT_DIRECTIONAL) && (record.Shadows != 0u)));
}
// Adds a traced light to the tile's shared identifiers (sdfViewsStoreShares), the `count`th of them.
void sdfViewsShareAdd(inout uint4 packedIds, inout uint count, uint lightIndex) {
    uint id = (lightIndex + 1u);
    uint wordIdx = (count >> 1u);
    uint shift = ((count & 1u) * 16u);

    [unroll]
    for (uint w = 0u; (w < SdfShadeTileShareHeaderWords); w++) {
        if (wordIdx == w) {
            packedIds[w] |= (id << shift);
        }
    }
    count++;
}
void sdfViewsStoreShares(SdfPixel p, uint lane, uint4 packedIds, uint count);
// Stores the shared lights' shares of a tile of a view whose lights are not tiled (sdfViewsTilesLights), which walks its
// view's selection: up to SDF_SHADE_TILE_SHARED_LIGHTS of the selection's shared lights (sdfViewsLightShared), the
// masks' directional lights and then their ranged lights, each side in ascending order, as a tiled view's tile stores its
// lists' (sdfViewsStoreTileShares). The choice reads only the pass block and the lights table, so every lane makes it
// alike.
void sdfViewsStoreSelectionShares(SdfPixel p, uint lane) {
    uint4 packedIds = uint4(0u, 0u, 0u, 0u);
    uint count = 0u;
    uint words = sdfLightMaskWords();

    [unroll]
    for (uint sides = SdfLightSidesDirectional; sides <= SdfLightSidesRanged; sides++) {
        [loop]
        for (uint word = 0u; (word < words) && (count < SDF_SHADE_TILE_SHARED_LIGHTS); word++) {
            uint bits = sdfLightMaskWord(sides, word);

            [loop]
            while ((bits != 0u) && (count < SDF_SHADE_TILE_SHARED_LIGHTS)) {
                uint lightIndex = ((word * 32u) + firstbitlow(bits));

                bits &= (bits - 1u);
                if ((lightIndex < SdfViewsProbeMaxLightIndex) && sdfViewsLightShared(sdfLights[lightIndex])) {
                    sdfViewsShareAdd(packedIds, count, lightIndex);
                }
            }
        }
    }
    sdfViewsStoreShares(p, lane, packedIds, count);
}
// Stores the tile's traced-light shares into the shade bins (SDF_SHADE_TILE_SHARE_WORDS words at sdfShadeTileSharesWord):
// up to SDF_SHADE_TILE_SHARED_LIGHTS distinct traced lights from the tile's sorted near and far cluster lists as four
// words of packed 16-bit (lightIndex + 1) identifiers, then for each cell of the four by four the tile's pixels blend
// that cell's representative's share of each resolved light (sdfViewsSlotLightVisibility), two UNORM16 a word.
void sdfViewsStoreTileShares(SdfPixel p, uint lane, uint nearCount, uint farCount) {
    uint4 packedIds = uint4(0u, 0u, 0u, 0u);
    uint count = 0u;
    uint iNear = 0u;
    uint iFar = 0u;

    [loop]
    while ((count < SDF_SHADE_TILE_SHARED_LIGHTS) && ((iNear < nearCount) || (iFar < farCount))) {
        uint nearEntry = ((iNear < nearCount) ? SDF_CLUSTER_LIGHTS_BUFFER[iNear] : 0xFFFFFFFFu);
        uint farEntry = ((iFar < farCount) ? SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + iFar] : 0xFFFFFFFFu);
        uint chosen;

        if (nearEntry < farEntry) {
            chosen = nearEntry;
            iNear++;
        } else if (farEntry < nearEntry) {
            chosen = farEntry;
            iFar++;
        } else {
            chosen = nearEntry;
            iNear++;
            iFar++;
        }

        uint lightIndex = (chosen >> 1u);

        // An entry's low bit marks a traced ranged light; a shadowing directional is shared as well.
        if ((lightIndex >= SdfViewsProbeMaxLightIndex) || (((chosen & 1u) == 0u) && !sdfViewsLightShared(sdfLights[lightIndex]))) {
            continue;
        }
        sdfViewsShareAdd(packedIds, count, lightIndex);
    }
    sdfViewsStoreShares(p, lane, packedIds, count);
}
// Writes a tile's shared identifiers and, a word a lane, each of its cells' shares of them (sdfViewsStoreTileShares).
void sdfViewsStoreShares(SdfPixel p, uint lane, uint4 packedIds, uint count) {
    uint first = sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel));

    if (lane < SdfShadeTileShareHeaderWords) {
        sdfShadeTilesRW[first + lane] = puckComponent(packedIds, lane);
    }

    uint cellIndex = (lane / 4u);
    uint pair = (lane % 4u);
    int2 cell = (((int2(p.pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE)) - 1) + int2((cellIndex % 4u), (cellIndex / 4u)));
    float2 shares = float2(0.0, 0.0);

    // A cell outside the view reads the nearest one inside it, as the probe lookup reads a pixel's corner there
    // (sdfViewsProbesAt), so a tile at the view's edge answers its pixels as their own slots would.
    if ((2u * pair) < count) {
        uint record = sdfViewsProbeRecord(uint2(clamp(cell, int2(0, 0), (int2(sdfViewsProbeCells()) - 1))), p.viewIndex);
        uint stride = sdfViewsProbePlane();

        if ((sdfViewsProbeRecordBuffer[record + (SdfViewsProbeStateWord * stride)] & 0xFFFFu) != 0u) {
            uint pairIds = puckComponent(packedIds, pair);
            uint id0 = (pairIds & 0xFFFFu);
            uint id1 = (pairIds >> 16u);

            if (id0 != 0u) {
                shares.x = sdfViewsSlotLightVisibility(record, stride, (id0 - 1u));
            }
            if (id1 != 0u) {
                shares.y = sdfViewsSlotLightVisibility(record, stride, (id1 - 1u));
            }
        }
    }

    uint2 bits = (uint2)round(saturate(shares) * 65535.0);

    sdfShadeTilesRW[(first + SdfShadeTileShareHeaderWords) + ((cellIndex * (SDF_SHADE_TILE_SHARED_LIGHTS / 2u)) + pair)] = (bits.x | (bits.y << 16u));
}

// Whether the sorted list SDF_CLUSTER_LIGHTS_BUFFER[base .. base + count - 1] holds `entry`.
bool sdfViewsListHolds(uint base, uint count, uint entry) {
    uint low = 0u;
    uint high = count;

    [loop]
    while (low < high) {
        uint mid = ((low + high) >> 1u);

        if (SDF_CLUSTER_LIGHTS_BUFFER[base + mid] < entry) {
            low = (mid + 1u);
        } else {
            high = mid;
        }
    }
    return ((low < count) && (SDF_CLUSTER_LIGHTS_BUFFER[base + low] == entry));
}
// The entries of a list before entry `index` that the other list also holds, from the list's mask words at `maskBase`.
uint sdfViewsSharedBefore(uint maskBase, uint index) {
    uint word = (index >> 5u);
    uint before = countbits(sdfViewsSharedMasks[maskBase + word] & ((1u << (index & 31u)) - 1u));

    [loop]
    for (uint w = 0u; (w < word); w++) {
        before += countbits(sdfViewsSharedMasks[maskBase + w]);
    }
    return before;
}
#endif

// Whether an occluder's shadow toward a ranged light of the view's selection (sdfViewLightList: the masks' ranged lights,
// then every light of the table past them) can darken a point of the box `low`..`high`, as the tile's cluster lists test
// theirs (sdfClusterNarrowOccluders).
bool sdfViewsSelectionShadows(SdfOccluder record, float3 low, float3 high) {
    uint words = sdfLightMaskWords();

    [loop]
    for (uint word = 0u; (word < words); word++) {
        uint bits = sdfLightMaskWord(SdfLightSidesRanged, word);

        [loop]
        while (bits != 0u) {
            uint index = ((word * 32u) + firstbitlow(bits));

            bits &= (bits - 1u);
            if (sdfOccluderReachesLight(record, sdfLights[index], low, high)) {
                return true;
            }
        }
    }

    uint tableCount = worldLightCount();

    [loop]
    for (uint index = SdfLightMaskLights; (index < tableCount); index++) {
        if (sdfOccluderReachesLight(record, sdfLights[index], low, high)) {
            return true;
        }
    }
    return false;
}
// The view's occluder mask narrowed to a tile that walks its view's selection: the occluders whose ambient sphere, or whose
// shadow toward a light of the selection, reaches the box of the tile's lit points (frame/sdf-occluders.hlsli's
// invariant), none where no lit point lies in it. Every lane of the group calls it, since it holds the group's barriers.
uint4 sdfViewsNarrowSelectionOccluders(uint lane, uint4 viewOccluders, bool lit, float3 surfacePoint) {
    if (lane < 6u) {
        sdfViewsLightBoxes[lane] = ((lane < 3u) ? PuckOrderedHighest : PuckOrderedLowest);
    }
    if (lane < 4u) {
        sdfClusterOccluders[lane] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    [unroll]
    for (uint axis = 0u; (axis < 3u); axis++) {
        uint ordered = puckOrderedFromFloat(surfacePoint[axis]);

        PUCK_WAVE_FOLD_MIN(sdfViewsLightBoxes[axis], ordered, lit);
        PUCK_WAVE_FOLD_MAX(sdfViewsLightBoxes[3u + axis], ordered, lit);
    }
    GroupMemoryBarrierWithGroupSync();
    // Read from group memory after its barrier, so uniform across the group.
    if (!(sdfViewsLightBoxes[0] <= sdfViewsLightBoxes[3])) {
        return uint4(0u, 0u, 0u, 0u);
    }

    float3 low = float3(puckFloatFromOrdered(sdfViewsLightBoxes[0]), puckFloatFromOrdered(sdfViewsLightBoxes[1]), puckFloatFromOrdered(sdfViewsLightBoxes[2]));
    float3 high = float3(puckFloatFromOrdered(sdfViewsLightBoxes[3]), puckFloatFromOrdered(sdfViewsLightBoxes[4]), puckFloatFromOrdered(sdfViewsLightBoxes[5]));
    uint occluderCount = worldOccluderCount();

    [loop]
    for (uint occluder = lane; (occluder < occluderCount); occluder += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        uint word = (occluder / 32u);
        uint bit = (1u << (occluder % 32u));

        if ((puckComponent(viewOccluders, word) & bit) == 0u) {
            continue;
        }

        SdfOccluder record = sdfOccluders[occluder];

        if (sdfOccluderReachesBox(record, low, high) || ((record.Shadow > 0.0) && sdfViewsSelectionShadows(record, low, high))) {
            InterlockedOr(sdfClusterOccluders[word], bit);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    return uint4(sdfClusterOccluders[0], sdfClusterOccluders[1], sdfClusterOccluders[2], sdfClusterOccluders[3]);
}
// What sdfViewsTileLights stores and returns for a tile no lane of which is lit, word for word as its walk does for two
// empty clusters: no light, no occluder and no shared light, both lists at the pool's base (an empty tile takes no room,
// so it is always pooled), and the split as the walk computed it. `farPixel` and `split` are the walk's own.
SdfLightList sdfViewsUnlitTileLights(SdfPixel p, uint lane, SdfLightList viewList, bool farPixel, float split) {
#if defined(SDF_VIEWS_FILTER_PASS)
    sdfViewsStoreShares(p, lane, uint4(0u, 0u, 0u, 0u), 0u);

    uint bufferWords;
    uint bufferStride;

    sdfShadeTilesRW.GetDimensions(bufferWords, bufferStride);

    uint poolWord = sdfShadeLightPoolBase(p.viewIndex, sdfShadeLightPoolCapacity(bufferWords));

    if (lane == 0u) {
        uint word = sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel));

        sdfShadeTilesRW[word] = poolWord;
        sdfShadeTilesRW[word + 1u] = 0u;
        sdfShadeTilesRW[word + 2u] = poolWord;
        sdfShadeTilesRW[word + 3u] = 0u;
        sdfShadeTilesRW[word + 4u] = asuint(split);
        sdfShadeTilesRW[word + 5u] = 0u;
        sdfShadeTilesRW[word + 6u] = 0u;
        sdfShadeTilesRW[word + 7u] = 0u;
        sdfShadeTilesRW[word + 8u] = 0u;
    }

    SdfLightList outList = viewList;

    outList.offset = poolWord;
#else
    SdfLightList outList;

    outList.offset = (farPixel ? SDF_MAX_CLUSTER_LIGHTS : 0u);
#endif
    outList.count = 0u;
    outList.direct = 0u;
    outList.occluders = uint4(0u, 0u, 0u, 0u);
    return outList;
}
// Decides the tile's near and far depth-clustered light lists and narrowed occluder mask. Every lane of the 8x8 group
// calls it, lanes past the render extent included, since it holds the group's barriers. A view whose lights are not tiled
// (sdfViewsTilesLights) walks its selection and decides no lists: its group narrows the view's occluders to the tile
// (sdfViewsNarrowSelectionOccluders) and, in the filter pass, stores them in the tile's words with its traced-light
// shares, which the binned views kernels read (sdfViewsTileLights).
SdfLightList sdfViewsTileLights(SdfPixel p, bool shades, bool lit, float3 surfacePoint, float t) {
    SdfLightList viewList = sdfViewLightList();

#if defined(SDF_VIEWS_OMIT_LIGHTS) || defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    return viewList;
#endif
    uint2 corner = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint lane = ((corner.y * SDF_VISIBILITY_GROUP_EDGE) + corner.x);

    if (or(!shades, !sdfViewsTilesLights())) {
        // The mode, the levers and the view's masks are uniform across the dispatch, so every lane reaches the
        // narrowing's barriers or none does.
        if (and(shades, any(viewList.occluders != 0u))) {
            viewList.occluders = sdfViewsNarrowSelectionOccluders(lane, viewList.occluders, lit, surfacePoint);
#if defined(SDF_VIEWS_FILTER_PASS)
            if (lane == 0u) {
                uint word = sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel));

                sdfShadeTilesRW[word + 5u] = viewList.occluders.x;
                sdfShadeTilesRW[word + 6u] = viewList.occluders.y;
                sdfShadeTilesRW[word + 7u] = viewList.occluders.z;
                sdfShadeTilesRW[word + 8u] = viewList.occluders.w;
            }
#endif
        }
#if defined(SDF_VIEWS_FILTER_PASS) && !defined(SDF_VIEWS_OMIT_PROBES)
        // A binned view walking its selection still reads its tile's traced-light shares (sdfViewsProbesTile).
        if (shades) {
            sdfViewsStoreSelectionShares(p, lane);
        }
#endif
        return viewList;
    }


    if (lane < 12u) {
        sdfViewsLightBoxes[lane] = (((lane % 6u) < 3u) ? PuckOrderedHighest : PuckOrderedLowest);
    }
    if (lane < 2u) {
        sdfViewsLightDepths[lane] = ((lane == 0u) ? 0xFFFFFFFFu : 0u);
        sdfViewsListCounts[lane] = 0u;
    }
#if defined(SDF_VIEWS_FILTER_PASS)
    if (lane < (2u * SdfViewsListMaskWords)) {
        sdfViewsSharedMasks[lane] = 0u;
    }
#endif
    if (lane == 0u) {
        sdfViewsLightReceived = asuint(3.0e38);
        sdfViewsRefSlot = 0xFFFFFFFFu;
        sdfViewsHasUnoccluded = 0u;
        sdfViewsOccludedMask = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    float clampedT = max(t, 0.0);

    // Every lane reaches the folds below, which take one atomic a wave (Shared/wave-fold.hlsli).
    PUCK_WAVE_FOLD_MIN(sdfViewsLightDepths[0], asuint(clampedT), lit);
    PUCK_WAVE_FOLD_MAX(sdfViewsLightDepths[1], asuint(clampedT), lit);
    GroupMemoryBarrierWithGroupSync();

    float split = (0.5 * (asfloat(sdfViewsLightDepths[0]) + asfloat(sdfViewsLightDepths[1])));

    // A tile no lane of which is lit (all sky, or past the extent) leaves the nearest depth as initialized, since a lit
    // lane's depth is a non-negative float's bits and never all ones; every lane reads it alike after the barrier. Such
    // a tile holds neither cluster, so it keeps no light, no occluder and no share, and it writes and returns what the
    // walk below would for it without reading the probe ring or the light grid.
    if (sdfViewsLightDepths[0] == 0xFFFFFFFFu) {
        return sdfViewsUnlitTileLights(p, lane, viewList, (clampedT > split), split);
    }

    // A lit lane joins the near box (words 0..5) or the far one (6..11) by its depth against the split.
    bool nearLit = (lit && !(clampedT > split));
    bool farLit = (lit && (clampedT > split));

    [unroll]
    for (uint axis = 0u; (axis < 3u); axis++) {
        uint ordered = puckOrderedFromFloat(surfacePoint[axis]);

        PUCK_WAVE_FOLD_MIN(sdfViewsLightBoxes[axis], ordered, nearLit);
        PUCK_WAVE_FOLD_MAX(sdfViewsLightBoxes[3u + axis], ordered, nearLit);
        PUCK_WAVE_FOLD_MIN(sdfViewsLightBoxes[6u + axis], ordered, farLit);
        PUCK_WAVE_FOLD_MAX(sdfViewsLightBoxes[9u + axis], ordered, farLit);
    }

    uint cellSlotRef = SdfViewsSlotNone;
    uint extraSlotRef = SdfViewsSlotNone;

#if !defined(SDF_VIEWS_OMIT_PROBES)
    uint ringEdge = ((SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE) + 2u);
    int2 ringCell = ((int2(p.pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE))
        + (int2((lane % ringEdge), (lane / ringEdge)) - 1));

    if (lane < (ringEdge * ringEdge)) {
        cellSlotRef = sdfViewsCellSlotRef(ringCell, p.viewIndex);
    }
    if (lit) {
        extraSlotRef = sdfViewsPixelExtraSlotRef(p);
    }

    // A ring cell's slot and the lane's own extra slot each mark the tile unoccluded or offer their measured slot.
    bool unoccluded = ((cellSlotRef == SdfViewsSlotUnoccluded) || (extraSlotRef == SdfViewsSlotUnoccluded));
    uint measured = min((sdfViewsSlotRefIsMeasured(cellSlotRef) ? cellSlotRef : 0xFFFFFFFFu),
        (sdfViewsSlotRefIsMeasured(extraSlotRef) ? extraSlotRef : 0xFFFFFFFFu));

    PUCK_WAVE_FOLD_OR(sdfViewsHasUnoccluded, 1u, unoccluded);
    PUCK_WAVE_FOLD_MIN(sdfViewsRefSlot, measured, (measured != 0xFFFFFFFFu));
    if (passGroup.indirectApply.w > 0.0) {
        float least = 3.0e38;

        if (lane < (ringEdge * ringEdge)) {
            least = sdfViewsCellLeastReceived(ringCell, p.viewIndex);
        }
        if (lit) {
            least = min(least, sdfViewsPixelLeastReceived(p));
        }
        PUCK_WAVE_FOLD_MIN(sdfViewsLightReceived, asuint(least), (least < 3.0e38));
    }
#else
    if (lane == 0u) {
        sdfViewsLightReceived = 0u;
    }
#endif
    GroupMemoryBarrierWithGroupSync();

    bool nearHeld = (sdfViewsLightBoxes[0] <= sdfViewsLightBoxes[3]);
    bool farHeld = (sdfViewsLightBoxes[6] <= sdfViewsLightBoxes[9]);

#if !defined(SDF_VIEWS_OMIT_PROBES)
    uint refSlot = sdfViewsRefSlot;

    if ((nearHeld || farHeld) && (sdfViewsHasUnoccluded == 0u) && sdfViewsSlotRefIsMeasured(refSlot)) {
        if (lane < SdfViewsProbeListedLights) {
            uint refFirst;
            uint refStride;

            sdfViewsDecodeSlotRef(refSlot, refFirst, refStride);

            uint entry = sdfViewsProbeRecordBuffer[refFirst + ((SdfViewsProbeListedWord + lane) * refStride)];

            if ((entry != 0u) && ((entry >> 16u) == 0u)) {
                sdfViewsOccludedIds[lane] = entry;
                InterlockedOr(sdfViewsOccludedMask, (1u << lane));
            } else {
                sdfViewsOccludedIds[lane] = 0u;
            }
        }
        GroupMemoryBarrierWithGroupSync();

        if (sdfViewsOccludedMask != 0u) {
            if (sdfViewsSlotRefIsMeasured(cellSlotRef) && (cellSlotRef != refSlot)) {
                sdfViewsIntersectSlotZeroMask(cellSlotRef);
            }
            if (sdfViewsSlotRefIsMeasured(extraSlotRef) && (extraSlotRef != refSlot)) {
                sdfViewsIntersectSlotZeroMask(extraSlotRef);
            }
            GroupMemoryBarrierWithGroupSync();
        }
    }
#endif

    float received = asfloat(sdfViewsLightReceived);
    float3 gains = passGroup.indirectApply.rgb;
    float floorNits = (((passGroup.indirectApply.w > 0.0) && (received < 3.0e38)) ? sdfLightFloorOf(received * max(min(gains.x, min(gains.y, gains.z)), 0.0)) : 0.0);
    float3 nearLow = float3(puckFloatFromOrdered(sdfViewsLightBoxes[0]), puckFloatFromOrdered(sdfViewsLightBoxes[1]), puckFloatFromOrdered(sdfViewsLightBoxes[2]));
    float3 nearHigh = float3(puckFloatFromOrdered(sdfViewsLightBoxes[3]), puckFloatFromOrdered(sdfViewsLightBoxes[4]), puckFloatFromOrdered(sdfViewsLightBoxes[5]));
    float3 farLow = float3(puckFloatFromOrdered(sdfViewsLightBoxes[6]), puckFloatFromOrdered(sdfViewsLightBoxes[7]), puckFloatFromOrdered(sdfViewsLightBoxes[8]));
    float3 farHigh = float3(puckFloatFromOrdered(sdfViewsLightBoxes[9]), puckFloatFromOrdered(sdfViewsLightBoxes[10]), puckFloatFromOrdered(sdfViewsLightBoxes[11]));
    uint lightLimit = worldLightCount();
    uint nearCount = 0u;
    uint farCount = 0u;

    if ((nearHeld || farHeld) && (lightLimit > 0u)) {
        SdfLightGridInfo grid = sdfLightGridLoad();

        [loop]
        for (uint gBase = 0u; (gBase < grid.globalCount); gBase += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            uint gIdx = (gBase + lane);
            bool keepNear = false;
            bool keepFar = false;
            uint encoded = 0u;

            if (gIdx < grid.globalCount) {
                uint lightIndex = sdfLightGrid[8u + gIdx];

                if (lightIndex < lightLimit) {
                    SdfLight light = sdfLights[lightIndex];
                    bool traces = sdfLightTraces(light);

                    if (!sdfLightRanged(light.Kind)) {
                        keepNear = nearHeld;
                        keepFar = farHeld;
                    } else if (!(traces && sdfViewsTileOccludesTraced(lightIndex))) {
                        float3 position = sdfLightPlace(light);

                        keepNear = (nearHeld && sdfLightReachesBox(light, position, nearLow, nearHigh, floorNits));
                        keepFar = (farHeld && sdfLightReachesBox(light, position, farLow, farHigh, floorNits));
                    }
                    encoded = ((lightIndex << 1u) | (traces ? 1u : 0u));
                }
            }

            uint nearSlot = sdfViewsListAppend(0u, keepNear);
            uint farSlot = sdfViewsListAppend(1u, keepFar);

            if (keepNear && (nearSlot < SDF_MAX_CLUSTER_LIGHTS)) {
                SDF_CLUSTER_LIGHTS_BUFFER[nearSlot] = encoded;
            }
            if (keepFar && (farSlot < SDF_MAX_CLUSTER_LIGHTS)) {
                SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + farSlot] = encoded;
            }
        }

        if (nearHeld) {
            sdfViewsAppendClusterCells(lane, grid, lightLimit, nearLow, nearHigh, floorNits, 0u);
        }
        if (farHeld) {
            sdfViewsAppendClusterCells(lane, grid, lightLimit, farLow, farHigh, floorNits, 1u);
        }
        GroupMemoryBarrierWithGroupSync();
        nearCount = sdfViewsListCounts[0];
        farCount = sdfViewsListCounts[1];
    }

    uint nearBuffered = min(nearCount, SDF_MAX_CLUSTER_LIGHTS);
    uint farBuffered = min(farCount, SDF_MAX_CLUSTER_LIGHTS);

    sdfClusterLightsSort(lane, 0u, nearBuffered);
    sdfClusterLightsSort(lane, SDF_MAX_CLUSTER_LIGHTS, farBuffered);

    uint4 occluders = sdfClusterNarrowOccluders(
        lane,
        viewList.occluders,
        nearHeld, 0u, nearBuffered, nearLow, nearHigh,
        farHeld, SDF_MAX_CLUSTER_LIGHTS, farBuffered, farLow, farHigh,
        1u
    );

#if defined(SDF_VIEWS_FILTER_PASS)
    sdfViewsStoreTileShares(p, lane, nearBuffered, farBuffered);

    // A light both lists keep (every directional light, and a ranged light reaching both boxes) is stored once. The tile's
    // run holds the near list's other lights, then the lights both keep, then the far list's other lights, each in
    // ascending order: the near list is the run's first nearBuffered words and the far list its last farBuffered.
    [loop]
    for (uint nearIndex = lane; (nearIndex < nearBuffered); nearIndex += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        if (sdfViewsListHolds(SDF_MAX_CLUSTER_LIGHTS, farBuffered, SDF_CLUSTER_LIGHTS_BUFFER[nearIndex])) {
            InterlockedOr(sdfViewsSharedMasks[nearIndex >> 5u], (1u << (nearIndex & 31u)));
        }
    }
    [loop]
    for (uint farIndex = lane; (farIndex < farBuffered); farIndex += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        if (sdfViewsListHolds(0u, nearBuffered, SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + farIndex])) {
            InterlockedOr(sdfViewsSharedMasks[SdfViewsListMaskWords + (farIndex >> 5u)], (1u << (farIndex & 31u)));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    uint sharedCount = 0u;

    [loop]
    for (uint maskWord = 0u; (maskWord < ((nearBuffered + 31u) >> 5u)); maskWord++) {
        sharedCount += countbits(sdfViewsSharedMasks[maskWord]);
    }

    uint nearOnlyCount = (nearBuffered - sharedCount);
    uint totalBuffered = ((nearBuffered + farBuffered) - sharedCount);

    if (lane == 0u) {
        uint poolOffset = 0u;

        if (totalBuffered > 0u) {
            InterlockedAdd(sdfShadeTilesRW[sdfShadeBinsBase(p.viewIndex) + SdfShadeLightPoolCursorWord], totalBuffered, poolOffset);
        }
        sdfViewsPoolOffset = poolOffset;
    }
    GroupMemoryBarrierWithGroupSync();

    uint bufferWords;
    uint bufferStride;

    sdfShadeTilesRW.GetDimensions(bufferWords, bufferStride);

    // A tile holds both its lists or neither. The cursor has counted the tile's words either way, so the host fits the
    // pool to every word its tiles asked for (SdfShadeLightPool), and a tile past the pool walks the view's whole light
    // table this frame rather than losing any light its lists keep.
    uint poolCap = sdfShadeLightPoolCapacity(bufferWords);
    uint poolOffset = sdfViewsPoolOffset;
    bool pooled = ((poolOffset <= poolCap) && (totalBuffered <= (poolCap - poolOffset)));
    uint nearPoolWord = (sdfShadeLightPoolBase(p.viewIndex, poolCap) + poolOffset);
    uint farPoolWord = (nearPoolWord + nearOnlyCount);

    if (pooled) {
        [loop]
        for (uint i = lane; (i < nearBuffered); i += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            bool both = (((sdfViewsSharedMasks[i >> 5u] >> (i & 31u)) & 1u) != 0u);
            uint before = sdfViewsSharedBefore(0u, i);

            sdfShadeTilesRW[nearPoolWord + (both ? (nearOnlyCount + before) : (i - before))] = (SDF_CLUSTER_LIGHTS_BUFFER[i] >> 1u);
        }
        [loop]
        for (uint j = lane; (j < farBuffered); j += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            if (((sdfViewsSharedMasks[SdfViewsListMaskWords + (j >> 5u)] >> (j & 31u)) & 1u) == 0u) {
                uint before = sdfViewsSharedBefore(SdfViewsListMaskWords, j);

                sdfShadeTilesRW[nearPoolWord + (nearBuffered + (j - before))] = (SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + j] >> 1u);
            }
        }
    }
    if (lane == 0u) {
        uint word = sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel));

        sdfShadeTilesRW[word] = (pooled ? nearPoolWord : 0u);
        sdfShadeTilesRW[word + 1u] = (pooled ? nearBuffered : SdfShadeTileUnpooled);
        sdfShadeTilesRW[word + 2u] = (pooled ? farPoolWord : 0u);
        sdfShadeTilesRW[word + 3u] = (pooled ? farBuffered : SdfShadeTileUnpooled);
        sdfShadeTilesRW[word + 4u] = asuint(split);
        sdfShadeTilesRW[word + 5u] = occluders.x;
        sdfShadeTilesRW[word + 6u] = occluders.y;
        sdfShadeTilesRW[word + 7u] = occluders.z;
        sdfShadeTilesRW[word + 8u] = occluders.w;
    }

    // Entries past the group's lists (SDF_MAX_CLUSTER_LIGHTS a cluster) are dropped; a tile past the pool drops none.
    uint dropped = ((lane == 0u) ? ((nearCount - nearBuffered) + (farCount - farBuffered)) : 0u);
    uint written = (((lane == 0u) && pooled) ? totalBuffered : 0u);
    uint unpooled = (((lane == 0u) && !pooled) ? totalBuffered : 0u);
    uint litClusters = ((lane == 0u) ? ((nearHeld ? 1u : 0u) + (farHeld ? 1u : 0u)) : 0u);

    if (WaveActiveAnyTrue(dropped != 0u)) {
        puckCountDetail(SdfViewsFilterDroppedDetail, dropped, ((dropped != 0u) ? 1u : 0u), 0u, 0u, 0u);
    }
    if (WaveActiveAnyTrue(litClusters != 0u)) {
        puckCountDetail(SdfViewsFilterClustersDetail, written, litClusters, 0u, 0u, 0u);
    }
    if (WaveActiveAnyTrue(unpooled != 0u)) {
        puckCountDetail(SdfViewsFilterUnpooledDetail, unpooled, ((unpooled != 0u) ? 1u : 0u), 0u, 0u, 0u);
    }

    SdfLightList outList = viewList;
    bool farPixel = (clampedT > split);

    if (pooled) {
        outList.offset = (farPixel ? farPoolWord : nearPoolWord);
        outList.count = (farPixel ? farBuffered : nearBuffered);
        outList.direct = 0u;
    }
    outList.occluders = occluders;
    return outList;
#else
    [loop]
    for (uint i = lane; (i < nearBuffered); i += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        SDF_CLUSTER_LIGHTS_BUFFER[i] >>= 1u;
    }
    [loop]
    for (uint j = lane; (j < farBuffered); j += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + j] >>= 1u;
    }
    GroupMemoryBarrierWithGroupSync();

    SdfLightList outList;
    bool farPixel = (clampedT > split);

    outList.offset = (farPixel ? SDF_MAX_CLUSTER_LIGHTS : 0u);
    outList.count = (farPixel ? farBuffered : nearBuffered);
    outList.direct = 0u;
    outList.occluders = occluders;
    return outList;
#endif
}
#endif

#endif
