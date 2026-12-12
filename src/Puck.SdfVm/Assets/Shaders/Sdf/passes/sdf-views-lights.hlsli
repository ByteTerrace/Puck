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
// A binned view's filter resolves eight lights' UNORM16 shares for the tile's sixteen cells. The
// pool entry or view mask gives the rank. Only a tile that exhausted the pool stores its IDs.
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
// The rate decision's row (sdf-views-filter-stage.hlsli).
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
static const uint SdfViewsTiledLights = SDF_VIEWS_UNTILED_LIGHTS;

// Whether the view's pixels walk their tiles' light lists (sdfViewsTileLights): only a table past SdfViewsTiledLights.
bool sdfViewsTilesLights() {
#if defined(SDF_SHADE_UNTILED)
    return false;
#else
    return (worldLightCount() > SdfViewsTiledLights);
#endif
}

#if defined(SDF_VIEWS_BINNED)
// The light walk keeps the address of the tile, not four cell addresses.
void sdfViewsProbesTile(inout SdfMeshProbes probes, SdfPixel p) {
    probes.tileShares = sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel));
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

// A full group owns one tile. Compact groups own four independent sets of reductions.
// Restrict each wave operation to lanes naming the same counter, even on wave64.
#define SDF_TILE_FOLD(fold, target, value, holds) { \
    [unroll] for (uint slotIndex = 0u; slotIndex < SDF_LIGHT_TILES_PER_GROUP; slotIndex++) { \
        if (sdfViewsTileSlot == slotIndex) { fold(target, value, holds); } \
    } \
}
// The tile's nearest and farthest hit distance, each the bits of a non-negative float.
groupshared uint sdfViewsLightDepths[SDF_LIGHT_TILES_PER_GROUP][2];
// The two boxes in ordered bits (puckOrderedFromFloat): the near hits' low corner and high corner, then the far hits'.
groupshared uint sdfViewsLightBoxes[SDF_LIGHT_TILES_PER_GROUP][12];
// The least indirect luminance any lit pixel of the tile receives, as the bits of a non-negative float.
groupshared uint sdfViewsLightReceived[SDF_LIGHT_TILES_PER_GROUP];
// Tile-wide probe occlusion intersection over at most SdfViewsProbeListedLights (12) 16-bit (lightIndex + 1) IDs.
groupshared uint sdfViewsRefSlot[SDF_LIGHT_TILES_PER_GROUP];
groupshared uint sdfViewsMissingZeros[SDF_LIGHT_TILES_PER_GROUP];
groupshared uint sdfViewsReferenceMask[SDF_LIGHT_TILES_PER_GROUP];
groupshared uint sdfViewsVisibleMask[SDF_LIGHT_TILES_PER_GROUP];
groupshared uint sdfViewsOccludedIds[SDF_LIGHT_TILES_PER_GROUP][SdfViewsProbeListedLights];
#if defined(SDF_VIEWS_FILTER_PASS)
groupshared uint sdfViewsPoolOffset[SDF_LIGHT_TILES_PER_GROUP];
// A bit an entry of each sorted cluster list the other list also holds (a light both clusters keep): the near list's
// entries in the first SdfViewsListMaskWords words, the far list's in the next.
static const uint SdfViewsListMaskWords = (SDF_MAX_CLUSTER_LIGHTS / 32u);
groupshared uint sdfViewsSharedMasks[SDF_LIGHT_TILES_PER_GROUP][2u * SdfViewsListMaskWords];
#endif

static const uint SdfViewsRingEdge = SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE + 2u;
static const uint SdfViewsRingCells = SdfViewsRingEdge * SdfViewsRingEdge;
int2 sdfViewsRingCell(uint2 pixel, uint index) {
    int2 origin = int2(pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE) - 1;
    return origin + int2(index % SdfViewsRingEdge, index / SdfViewsRingEdge);
}

// Walk only the positions the writer marked zero. A candidate missing from any
// measured slot stays visible, even if another ID shares its residue.
uint sdfViewsSlotZeroMask(uint2 slot, uint candidates) {
    uint first;
    uint stride;
    sdfViewsDecodeSlotRef(slot.x, first, stride);
    uint matched = 0u;
    [loop] for (uint visit = 0u; visit < SdfViewsProbeListedLights && slot.y != 0u && candidates != 0u; visit++) {
        uint rank = firstbitlow(slot.y);
        slot.y &= slot.y - 1u;
        uint id = sdfViewsProbeRecordBuffer[first + ((SdfViewsProbeListedWord + rank) * stride)];
        [loop] for (uint skip = 0u; skip < SdfViewsProbeListedLights && candidates != 0u; skip++) {
            uint bit = firstbitlow(candidates);
            uint target = sdfViewsOccludedIds[sdfViewsTileSlot][bit];
            if (target > id) { break; }
            candidates &= candidates - 1u;
            if (target == id) { matched |= 1u << bit; break; }
        }
    }
    return matched;
}

void sdfViewsIntersectSlots(uint lane, uint2 cell, uint2 extra) {
    uint refSlot = sdfViewsRefSlot[sdfViewsTileSlot];
    uint surviving = ~sdfViewsMissingZeros[sdfViewsTileSlot];
    bool test = and(surviving != 0u, refSlot != SdfViewsSlotNone);
#ifndef SDF_VIEWS_QUARTER
    // Only the full group shares the decision to skip both barriers.
    if (!test) { return; }
#endif
    if (test && lane < SdfViewsProbeListedLights) {
        uint refFirst;
        uint refStride;
        sdfViewsDecodeSlotRef(refSlot, refFirst, refStride);
        uint entry = sdfViewsProbeRecordBuffer[refFirst + ((SdfViewsProbeListedWord + lane) * refStride)];
        if ((entry != 0u) && ((entry >> 16u) == 0u) && ((surviving & sdfViewsZeroBit(entry)) != 0u)) {
            sdfViewsOccludedIds[sdfViewsTileSlot][lane] = entry;
            InterlockedOr(sdfViewsReferenceMask[sdfViewsTileSlot], 1u << lane);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    uint common = sdfViewsReferenceMask[sdfViewsTileSlot];
    if (common != 0u && cell.y != 0u && cell.x != refSlot) {
        common = sdfViewsSlotZeroMask(cell, common);
    }
    if (common != 0u && extra.y != 0u && extra.x != refSlot) {
        common = sdfViewsSlotZeroMask(extra, common);
    }
    // A single answering slot can rule out a rejection. The reference stays immutable
    // until every wave has voted, even when a wave spans multiple compact tiles.
    SDF_TILE_FOLD(PUCK_WAVE_FOLD_OR, sdfViewsVisibleMask[sdfViewsTileSlot], ~common, true);
    GroupMemoryBarrierWithGroupSync();
}

bool sdfViewsTileOccludesTraced(uint lightIndex) {
    uint mask = sdfViewsReferenceMask[sdfViewsTileSlot] & ~sdfViewsVisibleMask[sdfViewsTileSlot];

    if ((mask == 0u) || (lightIndex >= SdfViewsProbeMaxLightIndex)) {
        return false;
    }

    uint id = (lightIndex + 1u);

    [loop]
    for (uint visit = 0u; visit < SdfViewsProbeListedLights && mask != 0u; visit++) {
        uint bit = firstbitlow(mask);

        mask &= (mask - 1u);
        if (sdfViewsOccludedIds[sdfViewsTileSlot][bit] == id) {
            return true;
        }
    }
    return false;
}

// The near list's and the far list's counts, which every light the tile keeps adds to (sdfViewsListAppend): each wave
// appends its kept lights of a chunk with one atomic and no barrier, in no fixed order, and the lists are sorted once
// built (sdfClusterLightsSort), so a list that holds every light it keeps is the same whatever order its lights came in.
// A list keeps at most SDF_MAX_CLUSTER_LIGHTS, and past that, which ones it keeps follows the waves' order.
groupshared uint sdfViewsListCounts[2u * SDF_LIGHT_TILES_PER_GROUP];
PUCK_DEFINE_GROUP_APPEND(sdfViewsAppendForSlot, sdfViewsListCounts)
uint sdfViewsListAppend(uint list, bool keep) {
    uint rank = 0u;
    [unroll] for (uint slot = 0u; slot < SDF_LIGHT_TILES_PER_GROUP; slot++) {
        if (sdfViewsTileSlot == slot) {
            rank = sdfViewsAppendForSlot(2u * slot + list, keep);
        }
    }
    return rank;
}

// Globals and both depth clusters use the same reach test and append. When the clusters
// cover the same cells, resolve each grid entry once for both boxes. Otherwise walk just
// their two ranges, never the potentially empty space between them.
void sdfViewsAppendClusterCells(uint lane, uint lightLimit, float floorNits,
    bool nearHeld, float3 nearLow, float3 nearHigh, bool farHeld, float3 farLow, float3 farHigh) {
    SdfLightGridInfo grid = sdfLightGridLoad();
    uint3 low = sdfLightGridCellOf(grid, nearHeld ? nearLow : farLow);
    uint3 high = sdfLightGridCellOf(grid, nearHeld ? nearHigh : farHigh);
    uint3 secondLow = sdfLightGridCellOf(grid, farLow);
    uint3 secondHigh = sdfLightGridCellOf(grid, farHigh);
    bool split = farHeld && (any(low != secondLow) || any(high != secondHigh));

    uint globals = grid.globalCount;
    bool oneRow = !split && all(low.yz == high.yz);
    [loop] for (uint run = 0u; run <= uint(split); run++) {
        uint3 queryLow = run == 0u ? low : secondLow;
        uint3 queryHigh = run == 0u ? high : secondHigh;
        bool testNear = nearHeld && run == 0u;

        [loop] for (uint z = queryLow.z; z <= queryHigh.z; z++) {
            [loop] for (uint y = queryLow.y; y <= queryHigh.y; y++) {
                uint row = ((z * grid.dims.y) + y) * grid.dims.x;
                uint start;
                uint end;
                sdfLightGridCellRangeSpan(grid, row + queryLow.x, row + queryHigh.x, start, end);
                uint count = end - min(start, end);
                // Fill idle lanes beside the globals with the first row. Keep the original
                // chunk boundaries if overflow could make wave order affect membership.
                uint upper = oneRow ? globals + count : lightLimit;
                uint prefix = upper <= SDF_MAX_CLUSTER_LIGHTS ? globals :
                    ((globals + SDF_LIGHT_TILE_LANES - 1u) & ~(SDF_LIGHT_TILE_LANES - 1u));
#if defined(SDF_VIEWS_FILTER_PASS)
                // One step per directory entry read, even if it serves both boxes.
                if (lane == 0u && sdfViewsTileActive) { sdfWorkSteps += globals + count; }
#endif
                [loop] for (uint chunk = 0u; chunk < prefix + count; chunk += SDF_LIGHT_TILE_LANES) {
                    uint offset = chunk + lane;
                    bool global = offset < globals;
                    bool testFar = farHeld && (global || !split || run != 0u);
                    uint index = lightLimit;
                    if (global) {
                        index = sdfLightGrid[8u + offset];
                    } else if (offset - prefix < count) {
                        uint entry = start + (offset - prefix);
                        if (!sdfLightGridEntryFirstInRow(grid, entry, sdfLightGrid[entry], queryLow, queryHigh.x, y, z, index)) {
                            index = lightLimit;
                        }
                    }
                    bool keepNear = false;
                    bool keepFar = false;
                    uint encoded = 0u;
                    if (index < lightLimit) {
                        SdfLight light = sdfLights[index];
                        bool traces = sdfLightTraces(light);
                        if (!sdfLightRanged(light.Kind)) {
                            keepNear = testNear;
                            keepFar = testFar;
                        } else if (!(traces && sdfViewsTileOccludesTraced(index))) {
                            float3 position = sdfLightPlace(light);
                            keepNear = testNear && sdfLightReachesBox(light, position, nearLow, nearHigh, floorNits);
                            keepFar = testFar && sdfLightReachesBox(light, position, farLow, farHigh, floorNits);
                        }
                        bool shareable = traces || (light.Kind == SDF_LIGHT_DIRECTIONAL && light.Shadows != 0u);
                        encoded = (index << 1u) | uint(shareable);
                    }

                    uint nearSlot = sdfViewsListAppend(0u, keepNear);
                    uint farSlot = sdfViewsListAppend(1u, keepFar);
                    if (keepNear && nearSlot < SDF_MAX_CLUSTER_LIGHTS) {
                        SDF_CLUSTER_LIGHTS_BUFFER[nearSlot] = encoded;
                    }
                    if (keepFar && farSlot < SDF_MAX_CLUSTER_LIGHTS) {
                        SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + farSlot] = encoded;
                    }
                }
                globals = 0u;
            }
        }
    }
}

#if defined(SDF_VIEWS_FILTER_PASS)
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
// Merge the two sorted lists once per tile, preserving the first eight eligible lights in index
// order. The pool writer and the share writer consume the same result after the pool barrier.
groupshared uint4 sdfViewsShareIds[SDF_LIGHT_TILES_PER_GROUP];
void sdfViewsChooseShares(uint nearCount, uint farCount) {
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

        // Both list producers mark the lights that can read a share.
        if ((lightIndex >= SdfViewsProbeMaxLightIndex) || ((chosen & 1u) == 0u)) {
            continue;
        }
        sdfViewsShareAdd(packedIds, count, lightIndex);
    }
    sdfViewsShareIds[sdfViewsTileSlot] = packedIds;
}
uint sdfViewsPoolEntry(uint encoded) {
    uint index = (encoded >> 1u);
    uint rank = sdfViewsShareRank(sdfViewsShareIds[sdfViewsTileSlot], index);

    return ((rank != 0u) ? (SdfLightRanked | (rank << 16u) | index) : index);
}
// One compact lane owns a ring cell. A full tile splits the same walk across four
// lanes per cell. Both ID producers pack ranks densely, so the first empty pair ends it.
void sdfViewsStoreShares(SdfPixel p, uint lane, uint4 ids) {
    uint firstPair = lane / SdfViewsRingCells;
    if (puckComponent(ids, firstPair) == 0u) { return; }

    uint index = lane % SdfViewsRingCells;
    int2 cell = sdfViewsRingCell(p.pixel, index);
    // Match the clamped corner in sdfViewsProbesAt at a view boundary.
    uint record = sdfViewsProbeRecord(uint2(clamp(cell, int2(0, 0), int2(sdfViewsProbeCells()) - 1)), p.viewIndex);
    uint stride = sdfViewsProbePlane();
    float weight = 0.0;
    if ((sdfViewsProbeRecordBuffer[record + SdfViewsProbeStateWord * stride] & SdfViewsProbeAnswered) != 0u) {
        weight = sdfViewsSlotWeight(record, stride);
    }

    uint first = sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel)) + (index + 1u) * SdfShadeTileShareHeaderWords;
    uint fallback = weight > 0.0 ? uint(round(saturate(weight) * 65535.0)) : 0u;
    uint cursor = 0u;
    uint previous = 0u;
    [loop] for (uint pair = firstPair; pair < SdfShadeTileShareHeaderWords; pair += SDF_LIGHT_TILE_LANES / SdfViewsRingCells) {
        uint packed = puckComponent(ids, pair);
        if (packed == 0u) { break; }

        uint shares = 0u;
        [unroll] for (uint shift = 0u; shift < 32u; shift += 16u) {
            uint id = (packed >> shift) & 0xFFFFu;
            if (id != 0u && weight > 0.0) {
                // The untiled selection can restart at the boundary between light kinds.
                if (id <= previous) { cursor = 0u; }
                previous = id;
                uint entry = sdfViewsListFind(record, stride, id, false, cursor);
                shares |= (entry != 0u ? entry >> 16u : fallback) << shift;
            }
        }
        sdfShadeTilesRW[first + pair] = shares;
    }
}
// The grid visits each index once per cluster. A match therefore names both mask
// bits. Search from the shorter list and mark the two positions together.
void sdfViewsMarkShared(uint lane, uint nearCount, uint farCount) {
    uint shorter = uint(farCount < nearCount);
    uint other = 1u - shorter;
    uint limit = max(nearCount, farCount);

    [loop] for (uint i = lane; i < min(nearCount, farCount); i += SDF_LIGHT_TILE_LANES) {
        uint entry = SDF_CLUSTER_LIGHTS_BUFFER[shorter * SDF_MAX_CLUSTER_LIGHTS + i];
        uint low = 0u;
        uint high = limit;

        [loop] while (low < high) {
            uint mid = (low + high) >> 1u;
            uint candidate = SDF_CLUSTER_LIGHTS_BUFFER[other * SDF_MAX_CLUSTER_LIGHTS + mid];

            if (candidate == entry) {
                InterlockedOr(sdfViewsSharedMasks[sdfViewsTileSlot][shorter * SdfViewsListMaskWords + (i >> 5u)], 1u << (i & 31u));
                InterlockedOr(sdfViewsSharedMasks[sdfViewsTileSlot][other * SdfViewsListMaskWords + (mid >> 5u)], 1u << (mid & 31u));
                break;
            }
            if (candidate < entry) { low = mid + 1u; }
            else { high = mid; }
        }
    }
}
// The entries of a list before entry `index` that the other list also holds, from the list's mask words at `maskBase`.
uint sdfViewsSharedBefore(uint maskBase, uint index) {
    uint word = (index >> 5u);
    uint before = countbits(sdfViewsSharedMasks[sdfViewsTileSlot][maskBase + word] & ((1u << (index & 31u)) - 1u));

    [loop]
    for (uint w = 0u; (w < word); w++) {
        before += countbits(sdfViewsSharedMasks[sdfViewsTileSlot][maskBase + w]);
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
        sdfViewsLightBoxes[sdfViewsTileSlot][lane] = ((lane < 3u) ? PuckOrderedHighest : PuckOrderedLowest);
    }
    if (lane < 4u) {
        sdfClusterOccluders[lane] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    [unroll]
    for (uint axis = 0u; (axis < 3u); axis++) {
        uint ordered = puckOrderedFromFloat(surfacePoint[axis]);

        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsLightBoxes[sdfViewsTileSlot][axis], ordered, lit);
        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MAX, sdfViewsLightBoxes[sdfViewsTileSlot][3u + axis], ordered, lit);
    }
    GroupMemoryBarrierWithGroupSync();
    // Read from group memory after its barrier, so uniform across the group.
#ifndef SDF_VIEWS_QUARTER
    if (!(sdfViewsLightBoxes[sdfViewsTileSlot][0] <= sdfViewsLightBoxes[sdfViewsTileSlot][3])) {
        return uint4(0u, 0u, 0u, 0u);
    }

#endif
    float3 low = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][0]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][1]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][2]));
    float3 high = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][3]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][4]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][5]));
    uint occluderCount = worldOccluderCount();

    [loop]
    for (uint occluder = lane; (occluder < occluderCount); occluder += SDF_LIGHT_TILE_LANES) {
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
#ifdef SDF_VIEWS_QUARTER
    uint lane = (corner.y / 2u) * 4u + corner.x / 2u;
#else
    uint lane = ((corner.y * SDF_VISIBILITY_GROUP_EDGE) + corner.x);
#endif

    if (or(!shades, !sdfViewsTilesLights())) {
        // The mode, the levers and the view's masks are uniform across the dispatch, so every lane reaches the
        // narrowing's barriers or none does.
        if (and(shades, any(viewList.occluders != 0u))) {
            viewList.occluders = sdfViewsNarrowSelectionOccluders(lane, viewList.occluders, lit, surfacePoint);
#if defined(SDF_VIEWS_FILTER_PASS)
            if (lane == 0u && sdfViewsTileActive) {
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
        if (shades && sdfViewsTileActive) {
            // SdfViewLights packs the first eight indices once for the view, four per word.
            uint4 ids = passGroup.viewBlendLights.xxyy >> uint4(0u, 16u, 0u, 16u);
            sdfViewsStoreShares(p, lane, (ids & 255u) | ((ids & 0xFF00u) << 8u));
        }
#endif
        return viewList;
    }

    if (lane < 12u) {
        sdfViewsLightBoxes[sdfViewsTileSlot][lane] = (((lane % 6u) < 3u) ? PuckOrderedHighest : PuckOrderedLowest);
    }
    if (lane < 2u) {
        sdfViewsLightDepths[sdfViewsTileSlot][lane] = ((lane == 0u) ? 0xFFFFFFFFu : 0u);
        sdfViewsListCounts[2u * sdfViewsTileSlot + lane] = 0u;
    }
#if defined(SDF_VIEWS_FILTER_PASS)
    if (lane < (2u * SdfViewsListMaskWords)) {
        sdfViewsSharedMasks[sdfViewsTileSlot][lane] = 0u;
    }
#endif
    if (lane == 0u) {
        sdfViewsLightReceived[sdfViewsTileSlot] = asuint(3.0e38);
        sdfViewsRefSlot[sdfViewsTileSlot] = 0xFFFFFFFFu;
        sdfViewsMissingZeros[sdfViewsTileSlot] = 0u;
        sdfViewsReferenceMask[sdfViewsTileSlot] = 0u;
        sdfViewsVisibleMask[sdfViewsTileSlot] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    float clampedT = max(t, 0.0);

    // Every lane reaches the folds below, which take one atomic a wave (Shared/wave-fold.hlsli).
    SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsLightDepths[sdfViewsTileSlot][0], asuint(clampedT), lit);
    SDF_TILE_FOLD(PUCK_WAVE_FOLD_MAX, sdfViewsLightDepths[sdfViewsTileSlot][1], asuint(clampedT), lit);
    GroupMemoryBarrierWithGroupSync();

    float split = (0.5 * (asfloat(sdfViewsLightDepths[sdfViewsTileSlot][0]) + asfloat(sdfViewsLightDepths[sdfViewsTileSlot][1])));

    // A tile no lane of which is lit (all sky, or past the extent) leaves the nearest depth as initialized, since a lit
    // lane's depth is a non-negative float's bits and never all ones; every lane reads it alike after the barrier. Such
    // a tile holds neither cluster, so it keeps no light, no occluder and no share, and it writes and returns what the
    // walk below would for it without reading the probe ring or the light grid.
#ifndef SDF_VIEWS_QUARTER
    if (sdfViewsLightDepths[sdfViewsTileSlot][0] == 0xFFFFFFFFu) {
        return sdfViewsUnlitTileLights(p, lane, viewList, (clampedT > split), split);
    }

#endif
    // A lit lane joins the near box (words 0..5) or the far one (6..11) by its depth against the split.
    bool nearLit = (lit && !(clampedT > split));
    bool farLit = (lit && (clampedT > split));

    [unroll]
    for (uint axis = 0u; (axis < 3u); axis++) {
        uint ordered = puckOrderedFromFloat(surfacePoint[axis]);

        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsLightBoxes[sdfViewsTileSlot][axis], ordered, nearLit);
        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MAX, sdfViewsLightBoxes[sdfViewsTileSlot][3u + axis], ordered, nearLit);
        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsLightBoxes[sdfViewsTileSlot][6u + axis], ordered, farLit);
        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MAX, sdfViewsLightBoxes[sdfViewsTileSlot][9u + axis], ordered, farLit);
    }

#if !defined(SDF_VIEWS_OMIT_PROBES)
    uint2 cell = uint2(SdfViewsSlotNone, 0u);
    uint2 extra = cell;
    float least = 3.0e38;
    uint possible = SdfViewsProbeRanks;
    if (lane < SdfViewsRingCells) {
        cell = sdfViewsCellSlotRef(sdfViewsRingCell(p.pixel, lane), p.viewIndex, least, possible);
    }
    if (lit) {
        extra = sdfViewsPixelExtraSlotRef(p, least, possible);
    }

    uint measured = min(cell.x, extra.x);
    SDF_TILE_FOLD(PUCK_WAVE_FOLD_OR, sdfViewsMissingZeros[sdfViewsTileSlot], ~possible, true);
    SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsRefSlot[sdfViewsTileSlot], measured, measured != SdfViewsSlotNone);
    if (passGroup.indirectApply.w > 0.0) {
        least = max(least, 0.0);
        SDF_TILE_FOLD(PUCK_WAVE_FOLD_MIN, sdfViewsLightReceived[sdfViewsTileSlot], asuint(least), (least < 3.0e38));
    }
#else
    if (lane == 0u) {
        sdfViewsLightReceived[sdfViewsTileSlot] = 0u;
    }
#endif
    GroupMemoryBarrierWithGroupSync();

    bool nearHeld = (sdfViewsLightBoxes[sdfViewsTileSlot][0] <= sdfViewsLightBoxes[sdfViewsTileSlot][3]);
    bool farHeld = (sdfViewsLightBoxes[sdfViewsTileSlot][6] <= sdfViewsLightBoxes[sdfViewsTileSlot][9]);

#if !defined(SDF_VIEWS_OMIT_PROBES)
    sdfViewsIntersectSlots(lane, cell, extra);
#endif

    float received = asfloat(sdfViewsLightReceived[sdfViewsTileSlot]);
    float3 gains = passGroup.indirectApply.rgb;
    float floorNits = (((passGroup.indirectApply.w > 0.0) && (received < 3.0e38)) ? sdfLightFloorOf(received * max(min(gains.x, min(gains.y, gains.z)), 0.0)) : 0.0);
    float3 nearLow = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][0]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][1]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][2]));
    float3 nearHigh = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][3]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][4]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][5]));
    float3 farLow = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][6]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][7]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][8]));
    float3 farHigh = float3(puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][9]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][10]), puckFloatFromOrdered(sdfViewsLightBoxes[sdfViewsTileSlot][11]));
    uint lightLimit = worldLightCount();
    if ((nearHeld || farHeld) && (lightLimit > 0u)) {
        sdfViewsAppendClusterCells(lane, lightLimit, floorNits, nearHeld, nearLow, nearHigh, farHeld, farLow, farHigh);
    }
    GroupMemoryBarrierWithGroupSync();
    uint nearCount = sdfViewsListCounts[2u * sdfViewsTileSlot];
    uint farCount = sdfViewsListCounts[2u * sdfViewsTileSlot + 1u];

    uint nearBuffered = min(nearCount, SDF_MAX_CLUSTER_LIGHTS);
    uint farBuffered = min(farCount, SDF_MAX_CLUSTER_LIGHTS);

    sdfClusterLightsSort(lane, nearBuffered, farBuffered);

    uint4 occluders = sdfClusterNarrowOccluders(
        lane,
        viewList.occluders,
        nearHeld, 0u, nearBuffered, nearLow, nearHigh,
        farHeld, SDF_MAX_CLUSTER_LIGHTS, farBuffered, farLow, farHigh,
        1u
    );

#if defined(SDF_VIEWS_FILTER_PASS)
    // A light both lists keep (every directional light, and a ranged light reaching both boxes) is stored once. The tile's
    // run holds the near list's other lights, then the lights both keep, then the far list's other lights, each in
    // ascending order: the near list is the run's first nearBuffered words and the far list its last farBuffered.
    sdfViewsMarkShared(lane, nearBuffered, farBuffered);
    GroupMemoryBarrierWithGroupSync();

    uint sharedCount = 0u;

    [loop]
    for (uint maskWord = 0u; (maskWord < ((nearBuffered + 31u) >> 5u)); maskWord++) {
        sharedCount += countbits(sdfViewsSharedMasks[sdfViewsTileSlot][maskWord]);
    }

    uint nearOnlyCount = (nearBuffered - sharedCount);
    uint totalBuffered = ((nearBuffered + farBuffered) - sharedCount);

    if (lane == 0u) {
        uint poolOffset = 0u;

        if (sdfViewsTileActive && totalBuffered > 0u) {
            InterlockedAdd(sdfShadeTilesRW[sdfShadeBinsBase(p.viewIndex) + SdfShadeLightPoolCursorWord], totalBuffered, poolOffset);
        }
        sdfViewsPoolOffset[sdfViewsTileSlot] = poolOffset;
        sdfViewsChooseShares(nearBuffered, farBuffered);
    }
    GroupMemoryBarrierWithGroupSync();

    if (!sdfViewsTileActive) { return viewList; }
    sdfViewsStoreShares(p, lane, sdfViewsShareIds[sdfViewsTileSlot]);

    uint bufferWords;
    uint bufferStride;

    sdfShadeTilesRW.GetDimensions(bufferWords, bufferStride);

    // A tile holds both its lists or neither. The cursor has counted the tile's words either way, so the host fits the
    // pool to every word its tiles asked for (SdfShadeLightPool), and a tile past the pool walks the view's whole light
    // table this frame rather than losing any light its lists keep.
    uint poolCap = sdfShadeLightPoolCapacity(bufferWords);
    uint poolOffset = sdfViewsPoolOffset[sdfViewsTileSlot];
    bool pooled = ((poolOffset <= poolCap) && (totalBuffered <= (poolCap - poolOffset)));
    uint nearPoolWord = (sdfShadeLightPoolBase(p.viewIndex, poolCap) + poolOffset);
    uint farPoolWord = (nearPoolWord + nearOnlyCount);

    if (pooled) {
        [loop]
        for (uint i = lane; (i < nearBuffered); i += SDF_LIGHT_TILE_LANES) {
            bool both = (((sdfViewsSharedMasks[sdfViewsTileSlot][i >> 5u] >> (i & 31u)) & 1u) != 0u);
            uint before = sdfViewsSharedBefore(0u, i);

            sdfShadeTilesRW[nearPoolWord + (both ? (nearOnlyCount + before) : (i - before))] = sdfViewsPoolEntry(SDF_CLUSTER_LIGHTS_BUFFER[i]);
        }
        [loop]
        for (uint j = lane; (j < farBuffered); j += SDF_LIGHT_TILE_LANES) {
            if (((sdfViewsSharedMasks[sdfViewsTileSlot][SdfViewsListMaskWords + (j >> 5u)] >> (j & 31u)) & 1u) == 0u) {
                uint before = sdfViewsSharedBefore(SdfViewsListMaskWords, j);

                sdfShadeTilesRW[nearPoolWord + (nearBuffered + (j - before))] = sdfViewsPoolEntry(SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + j]);
            }
        }
    } else if (lane < SdfShadeTileShareHeaderWords) {
        sdfShadeTilesRW[sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel)) + lane] = puckComponent(sdfViewsShareIds[sdfViewsTileSlot], lane);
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
    for (uint i = lane; (i < nearBuffered); i += SDF_LIGHT_TILE_LANES) {
        SDF_CLUSTER_LIGHTS_BUFFER[i] >>= 1u;
    }
    [loop]
    for (uint j = lane; (j < farBuffered); j += SDF_LIGHT_TILE_LANES) {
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
