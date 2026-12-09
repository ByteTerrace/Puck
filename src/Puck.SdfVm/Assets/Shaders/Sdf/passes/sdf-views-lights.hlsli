// The views pass's depth-clustered light lists: each 8x8 tile of the render extent splits its shaded hits at the
// midpoint of the tile's ray-distance span into a near box and a far box, queries the frame's spatial light directory
// (sdfLightGrid, frame/sdf-lights.hlsli) for each non-empty box, culls against reach, photometric cutoff, indirect-light
// floor and tile-wide probe occlusion, and compacts two ascending light-index lists (sdfLightWalkStart). Every light kind
// — directional, rim, point, spot, line, and screen or emitter face area light (SDF_LIGHT_FACE) — is an index in one
// table, with no fixed-width bitmask anywhere in the tile or walk.
//
// One workgroup decides a tile (sdfViewsTileLights): the unsplit views kernels hold the two cluster lists in the tile's
// group memory (sdf-views-tile.hlsli), and for a binned view the filter pass allocates slices in the view's light-index pool in
// sdfShadeTiles and writes the nine cluster header words at sdfShadeTileLightsWord; the binned views kernels read them
// there (SDF_VIEWS_BINNED) with no barrier and no group state of their own. The pool holds a light both lists keep once: a
// tile's run is the near list's other lights, the lights both keep, then the far list's other lights, each part ascending,
// and the near header names the run's first nearCount words and the far header its last farCount. A tile the pool has no
// room for walks the view's whole light table instead (SdfShadeTileUnpooled), and the host grows the pool to what the
// tiles asked for.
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

#if defined(SDF_VIEWS_BINNED)
// Points a binned views pixel's probes at its tile's traced-light shares (sdfViewsStoreTileShares), so its walk reads a
// resolved traced light's share of its slots from the tile's words (sdfViewsLightVisibility); a pixel that reads an extra,
// or none, keeps its slots' own words.
void sdfViewsProbesTile(inout SdfMeshProbes probes, SdfPixel p) {
#if !defined(SDF_VIEWS_OMIT_LIGHTS) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    if (sdfMeshAnswers(probes) && (probes.slotCells.x != 0u)) {
        uint first = sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel));

        probes.tileTraced = uint4(sdfShadeTiles[first], sdfShadeTiles[first + 1u], sdfShadeTiles[first + 2u], sdfShadeTiles[first + 3u]);
        probes.tileShares = (first + SdfShadeTileShareHeaderWords);
    }
#endif
}
// A binned kernel's depth-cluster light list and narrowed occluder mask, as the filter pass stored them for the pixel's
// tile and ray distance `t`; the view's whole table for a tile whose lists found no room in the pool
// (SdfShadeTileUnpooled), under the same mask, which the tile narrowed by every light its lists keep.
SdfLightList sdfViewsTileLights(SdfPixel p, bool shades, bool lit, float3 surfacePoint, float t) {
    SdfLightList list = sdfViewLightList();

#if !defined(SDF_VIEWS_OMIT_LIGHTS) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    if (!shades) {
        return list;
    }

    uint word = sdfShadeTileLightsWord(p.viewIndex, sdfShadeTileOf(p.pixel));
    float split = asfloat(sdfShadeTiles[word + 4u]);
    bool farCluster = (max(t, 0.0) > split);
    uint count = sdfShadeTiles[word + (farCluster ? 3u : 1u)];

    if (count != SdfShadeTileUnpooled) {
        list.offset = sdfShadeTiles[word + (farCluster ? 2u : 0u)];
        list.count = count;
        list.direct = 0u;
    }
    list.occluders = uint4(sdfShadeTiles[word + 5u], sdfShadeTiles[word + 6u], sdfShadeTiles[word + 7u], sdfShadeTiles[word + 8u]);
#endif
    return list;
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

uint sdfViewsSlotZeroMask(uint slotRef, uint activeMask) {
    uint first;
    uint stride;

    sdfViewsDecodeSlotRef(slotRef, first, stride);

    uint slotZeroMask = 0u;

    [loop]
    for (uint rank = 0u; (rank < SdfViewsProbeListedLights); rank++) {
        uint entry = sdfViewsProbeRecordBuffer[first + ((SdfViewsProbeListedWord + rank) * stride)];

        if ((entry & 0xFFFFu) == 0u) {
            break;
        }
        if ((entry >> 16u) != 0u) {
            continue;
        }

        uint pending = (activeMask & ~slotZeroMask);
        [loop]
        while (pending != 0u) {
            uint b = firstbitlow(pending);

            pending &= (pending - 1u);
            if (sdfViewsOccludedIds[b] == entry) {
                slotZeroMask |= (1u << b);
                break;
            }
        }
    }
    return slotZeroMask;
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

        if (((chosen & 1u) == 0u) || (lightIndex >= SdfViewsProbeMaxLightIndex)) {
            continue;
        }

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

    uint first = sdfShadeTileSharesWord(p.viewIndex, sdfShadeTileOf(p.pixel));

    if (lane < SdfShadeTileShareHeaderWords) {
        sdfShadeTilesRW[first + lane] = puckComponent(packedIds, lane);
    }

    uint cellIndex = (lane / 4u);
    uint pair = (lane % 4u);

    // Unused light pairs are never read because packedIds holds zero at ranks >= count.
    if ((2u * pair) >= count) {
        return;
    }

    int2 cell = (((int2(p.pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE)) - 1) + int2((cellIndex % 4u), (cellIndex / 4u)));
    float2 shares = float2(0.0, 0.0);

    if (all(cell >= 0) && all(cell < int2(sdfViewsProbeCells()))) {
        uint record = sdfViewsProbeRecord(uint2(cell), p.viewIndex);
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

// Decides the tile's near and far depth-clustered light lists and narrowed occluder mask. Every lane of the 8x8 group
// calls it, lanes past the render extent included, since it holds the group's barriers.
SdfLightList sdfViewsTileLights(SdfPixel p, bool shades, bool lit, float3 surfacePoint, float t) {
    SdfLightList viewList = sdfViewLightList();

#if defined(SDF_VIEWS_OMIT_LIGHTS) || defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    return viewList;
#endif
    if (!shades) {
        return viewList;
    }

    uint2 corner = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint lane = ((corner.y * SDF_VISIBILITY_GROUP_EDGE) + corner.x);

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
    uint tBits = asuint(clampedT);
    uint waveMinT = WaveActiveMin(lit ? tBits : 0xFFFFFFFFu);
    uint waveMaxT = WaveActiveMax(lit ? tBits : 0u);

    if (WaveIsFirstLane()) {
        if (waveMinT != 0xFFFFFFFFu) { InterlockedMin(sdfViewsLightDepths[0], waveMinT); }
        if (waveMaxT != 0u) { InterlockedMax(sdfViewsLightDepths[1], waveMaxT); }
    }
    GroupMemoryBarrierWithGroupSync();

    float split = (0.5 * (asfloat(sdfViewsLightDepths[0]) + asfloat(sdfViewsLightDepths[1])));
    bool isNear = (lit && (clampedT <= split));
    bool isFar = (lit && (clampedT > split));
    uint ox = (lit ? puckOrderedFromFloat(surfacePoint.x) : 0u);
    uint oy = (lit ? puckOrderedFromFloat(surfacePoint.y) : 0u);
    uint oz = (lit ? puckOrderedFromFloat(surfacePoint.z) : 0u);

    if (WaveActiveAnyTrue(isNear)) {
        uint nx0 = WaveActiveMin(isNear ? ox : PuckOrderedHighest);
        uint ny0 = WaveActiveMin(isNear ? oy : PuckOrderedHighest);
        uint nz0 = WaveActiveMin(isNear ? oz : PuckOrderedHighest);
        uint nx1 = WaveActiveMax(isNear ? ox : PuckOrderedLowest);
        uint ny1 = WaveActiveMax(isNear ? oy : PuckOrderedLowest);
        uint nz1 = WaveActiveMax(isNear ? oz : PuckOrderedLowest);

        if (WaveIsFirstLane()) {
            InterlockedMin(sdfViewsLightBoxes[0], nx0);
            InterlockedMin(sdfViewsLightBoxes[1], ny0);
            InterlockedMin(sdfViewsLightBoxes[2], nz0);
            InterlockedMax(sdfViewsLightBoxes[3], nx1);
            InterlockedMax(sdfViewsLightBoxes[4], ny1);
            InterlockedMax(sdfViewsLightBoxes[5], nz1);
        }
    }
    if (WaveActiveAnyTrue(isFar)) {
        uint fx0 = WaveActiveMin(isFar ? ox : PuckOrderedHighest);
        uint fy0 = WaveActiveMin(isFar ? oy : PuckOrderedHighest);
        uint fz0 = WaveActiveMin(isFar ? oz : PuckOrderedHighest);
        uint fx1 = WaveActiveMax(isFar ? ox : PuckOrderedLowest);
        uint fy1 = WaveActiveMax(isFar ? oy : PuckOrderedLowest);
        uint fz1 = WaveActiveMax(isFar ? oz : PuckOrderedLowest);

        if (WaveIsFirstLane()) {
            InterlockedMin(sdfViewsLightBoxes[6], fx0);
            InterlockedMin(sdfViewsLightBoxes[7], fy0);
            InterlockedMin(sdfViewsLightBoxes[8], fz0);
            InterlockedMax(sdfViewsLightBoxes[9], fx1);
            InterlockedMax(sdfViewsLightBoxes[10], fy1);
            InterlockedMax(sdfViewsLightBoxes[11], fz1);
        }
    }

    uint cellSlotRef = SdfViewsSlotNone;
    uint extraSlotRef = SdfViewsSlotNone;

#if !defined(SDF_VIEWS_OMIT_PROBES)
    uint ringEdge = ((SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE) + 2u);
    int2 ringCell = ((int2(p.pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE))
        + (int2((lane % ringEdge), (lane / ringEdge)) - 1));
    bool laneUnoccluded = false;
    uint laneRefSlot = 0xFFFFFFFFu;

    if (lane < (ringEdge * ringEdge)) {
        cellSlotRef = sdfViewsCellSlotRef(ringCell, p.viewIndex);
        if (cellSlotRef == SdfViewsSlotUnoccluded) {
            laneUnoccluded = true;
        } else if (sdfViewsSlotRefIsMeasured(cellSlotRef)) {
            laneRefSlot = min(laneRefSlot, cellSlotRef);
        }
    }
    if (lit) {
        extraSlotRef = sdfViewsPixelExtraSlotRef(p);
        if (extraSlotRef == SdfViewsSlotUnoccluded) {
            laneUnoccluded = true;
        } else if (sdfViewsSlotRefIsMeasured(extraSlotRef)) {
            laneRefSlot = min(laneRefSlot, extraSlotRef);
        }
    }
    if (WaveActiveAnyTrue(laneUnoccluded) && WaveIsFirstLane()) {
        sdfViewsHasUnoccluded = 1u;
    }
    uint waveRefSlot = WaveActiveMin(laneRefSlot);
    if ((waveRefSlot != 0xFFFFFFFFu) && WaveIsFirstLane()) {
        InterlockedMin(sdfViewsRefSlot, waveRefSlot);
    }
    if (passGroup.indirectApply.w > 0.0) {
        float least = 3.0e38;

        if (lane < (ringEdge * ringEdge)) {
            least = sdfViewsCellLeastReceived(ringCell, p.viewIndex);
        }
        if (lit) {
            least = min(least, sdfViewsPixelLeastReceived(p));
        }
        uint waveLeast = WaveActiveMin(asuint(least));
        if ((waveLeast < asuint(3.0e38)) && WaveIsFirstLane()) {
            InterlockedMin(sdfViewsLightReceived, waveLeast);
        }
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
        uint initBit = 0u;

        if (lane < SdfViewsProbeListedLights) {
            uint refFirst;
            uint refStride;

            sdfViewsDecodeSlotRef(refSlot, refFirst, refStride);

            uint entry = sdfViewsProbeRecordBuffer[refFirst + ((SdfViewsProbeListedWord + lane) * refStride)];

            if ((entry != 0u) && ((entry >> 16u) == 0u)) {
                sdfViewsOccludedIds[lane] = entry;
                initBit = (1u << lane);
            } else {
                sdfViewsOccludedIds[lane] = 0u;
            }
        }
        uint waveInit = WaveActiveBitOr(initBit);
        if ((waveInit != 0u) && WaveIsFirstLane()) {
            InterlockedOr(sdfViewsOccludedMask, waveInit);
        }
        GroupMemoryBarrierWithGroupSync();

        uint activeMask = sdfViewsOccludedMask;
        if (activeMask != 0u) {
            uint laneMask = 0xFFFFFFFFu;

            if (sdfViewsSlotRefIsMeasured(cellSlotRef) && (cellSlotRef != refSlot)) {
                laneMask &= sdfViewsSlotZeroMask(cellSlotRef, activeMask);
            }
            if (sdfViewsSlotRefIsMeasured(extraSlotRef) && (extraSlotRef != refSlot)) {
                laneMask &= sdfViewsSlotZeroMask(extraSlotRef, activeMask);
            }
            uint waveMask = WaveActiveBitAnd(laneMask);
            if ((waveMask != 0xFFFFFFFFu) && WaveIsFirstLane()) {
                InterlockedAnd(sdfViewsOccludedMask, waveMask);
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
    uint sharedCount = 0u;

    if ((nearBuffered > 0u) && (farBuffered > 0u)) {
        [loop]
        for (uint nearChunk = 0u; (nearChunk < nearBuffered); nearChunk += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            uint nearIndex = (nearChunk + lane);
            uint bit = (((nearIndex < nearBuffered) && sdfViewsListHolds(SDF_MAX_CLUSTER_LIGHTS, farBuffered, SDF_CLUSTER_LIGHTS_BUFFER[nearIndex]))
                ? (1u << (nearIndex & 31u)) : 0u);
            uint wIdx = (nearIndex >> 5u);
            uint baseWord = (nearChunk >> 5u);

            [unroll]
            for (uint sub = 0u; (sub < 2u); sub++) {
                if (wIdx == (baseWord + sub)) {
                    uint wb = WaveActiveBitOr(bit);
                    if ((wb != 0u) && WaveIsFirstLane()) {
                        InterlockedOr(sdfViewsSharedMasks[baseWord + sub], wb);
                    }
                }
            }
        }
        [loop]
        for (uint farChunk = 0u; (farChunk < farBuffered); farChunk += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            uint farIndex = (farChunk + lane);
            uint bit = (((farIndex < farBuffered) && sdfViewsListHolds(0u, nearBuffered, SDF_CLUSTER_LIGHTS_BUFFER[SDF_MAX_CLUSTER_LIGHTS + farIndex]))
                ? (1u << (farIndex & 31u)) : 0u);
            uint wIdx = (farIndex >> 5u);
            uint baseWord = (farChunk >> 5u);

            [unroll]
            for (uint sub = 0u; (sub < 2u); sub++) {
                if (wIdx == (baseWord + sub)) {
                    uint wb = WaveActiveBitOr(bit);
                    if ((wb != 0u) && WaveIsFirstLane()) {
                        InterlockedOr(sdfViewsSharedMasks[SdfViewsListMaskWords + (baseWord + sub)], wb);
                    }
                }
            }
        }
        GroupMemoryBarrierWithGroupSync();

        [loop]
        for (uint maskWord = 0u; (maskWord < ((nearBuffered + 31u) >> 5u)); maskWord++) {
            sharedCount += countbits(sdfViewsSharedMasks[maskWord]);
        }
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
