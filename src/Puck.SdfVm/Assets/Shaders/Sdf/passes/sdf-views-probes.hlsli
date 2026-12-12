// The probe lookup at a rate coarser than the view's (SdfWorldPackage.Parts.ViewsProbes): the irradiance volume's gather
// (sdfMeshProbesAt) evaluated for each cell of SDF_VIEWS_PROBE_RATE by SDF_VIEWS_PROBE_RATE pixels at one representative
// pixel of the cell, and every pixel blending the representatives of the four cells about it. The lookup resolves each
// gather into a slot: everything a shading sample reads of the volume, so views reads its pixel's slots
// (sdfViewsProbesAt) and never holds a gather, a corner or a weight. The gather is the expensive part of the lookup (each
// corner's angular surface test) and the largest code in the volume, and a wave of the shading kernel runs whatever any
// of its lanes runs, so one pixel that read its corners made its whole wave pay for sixteen; the lookup's own lean kernel
// runs each gather and each resolve a lane.
//
// Which representatives a pixel blends is the reuse test (sdf-probe-reuse.hlsli): the lookup weighs each of the four by
// its bilinear share and by how nearly the pixel's receiver lies on the representative's surface (sdfProbeBlend in the
// lookup's kernel), so a blend never steps across a depth or crease edge the record shows, and a surface's pixels
// read the volume's light interpolated between its cells, never a cell's edge. A pixel no representative about it
// serves joins one of its cell's extras, a gather taken at the first such pixel that every later pixel of the cell
// compatible with it shares; a cell holds at most SdfViewsProbeExtras, and a pixel past them blends the cells about it
// by their bilinear shares alone.
//
// The lookup writes each pixel's choice as its mix, one word a pixel: bit 31 set where the pixel reads the volume at all;
// with bit 30 clear, four seven-bit shares in bits 0 to 27, of the cells at the pixel's base cell (sdfViewsProbeMixBase)
// and beside it along x, along y and along both; with bit 30 set, the cell's extra in bits 0 to 1.
//
// A slot is SDF_VIEWS_PROBE_SLOT_WORDS words:
// 0: the gather's chosen stage's share as UNORM16 in bits 0 to 15, its measured flag in bit 16 and the remainder's in bit
//     17 (sdfViewsProbesFlags). A cell's representative's slot also holds, in bits 18 to 25, the representative's pixel
//     within the cell (x + SDF_VIEWS_PROBE_RATE * y); in bit 26 whether a representative was gathered at all (a cell with
//     no pixel that wants the lookup holds none); and in bits 29 to 30 how many extras the cell holds.
// 1 to 14: the gather's six-axis cubes blended by its weights (sdfMeshProbeCubeAxis), packed for what a shading sample reads
//     of them, a word a face (+X, -X, +Y, -Y, +Z, -Z): in 1 to 6 the light a surface receives, the sky light and the
//     surfaces' radiance summed, and in 7 to 12 the radiance alone, which a reflection adds to its share of the sky, each
//     a shared-exponent colour (Shared/shared-exponent.hlsli); in 13 and 14 the sky shares as UNORM10, three faces a word.
//     The cube is linear in its faces, so its value about a direction is the corners' up to the order of the sums and the
//     packing's rounding.
// 15: the sum of the measured answering corners' weights as a float, which every unoccluded traced light takes.
// 16 to 27: the reaching traced lights occluded by at least one measured answering corner, at most
//     SdfViewsProbeListedLights of them, a word each: `(lightIndex + 1)` in bits 0 to 15 (0 = empty) and the light's
//     visible share (sdfMeshLightVisibility) as UNORM16 in bits 16 to 31. Any traced light absent from the list (or past
//     SdfViewsProbeListedLights, counted in `lights-rounded`) evaluates to word 15's weight, never dropped silently.
//
// The buffer holds four regions, each sized by the cells: every cell of the view, or for the glass lookup the cells of
// the tiles the glass pool holds a slot for, a run of a tile's cells a slot (SDF_VIEWS_PROBES_POOLED,
// sdfViewsProbeRecordAt). The records: a slot a cell, the representative's, each word in
// a plane of its own (sdfViewsProbeWord): a plane holds one word of every cell, so the lanes of a wave, which take
// neighbouring cells or pixels, read and write each word in one run of the buffer rather than one sector a lane. A
// record's last word (SdfViewsProbeExtrasWord) names the first of the cell's extra slots in the pool. The pool follows the
// planes: a count of the slots taken this render (which the recorder zeroes before the lookup's dispatch), then the
// slots, each whole. A cell's extra slots are adjacent in the pool; a group whose extras the pool has no room for keeps
// none, and its pixels read their representatives'. The mixes follow the pool, a word a pixel in raster order
// (sdfViewsProbeMixWord). The misses follow the mixes: a count of the lookup's jobs no history entry served (which the
// recorder zeroes too), then a word a job, which the gathers kernel gathers and resolves (sdfViewsProbeMissWord).
#ifndef PASSES_SDF_VIEWS_PROBES_HLSLI
#define PASSES_SDF_VIEWS_PROBES_HLSLI
#include "../shade/sdf-mesh-irradiance.hlsli"
#include "../shade/sdf-mesh-light-masks.hlsli"
#include "../frame/sdf-glass-bounds.hlsli"
#include "sdf-probe-reuse.hlsli"
#include "Shared/shared-exponent.hlsli"
// A kernel whose records are the glass pool's defines SDF_VIEWS_PROBES_POOLED and binds the glass sums and tiles.
#if defined(SDF_VIEWS_PROBES_POOLED)
#include "../frame/sdf-glass.hlsli"
#endif

#if defined(SDF_VIEWS_PROBES_PASS)
#define sdfViewsProbeRecordBuffer sdfViewsProbeRecordsRW
#else
#define sdfViewsProbeRecordBuffer sdfViewsProbeRecords
#include "../shade/sdf-light.hlsli"
#endif

static const uint SdfViewsProbeStateWord = 0u;
static const uint SdfViewsProbeReceivedWord = 1u;
static const uint SdfViewsProbeRadianceWord = 7u;
static const uint SdfViewsProbeSkyWord = 13u;
static const uint SdfViewsProbeLightsWeightWord = 15u;
static const uint SdfViewsProbeListedWord = 16u;
static const uint SdfViewsProbeListedLights = 12u;
static const uint SdfViewsProbeMaxLightIndex = 65535u;
static const uint SdfViewsProbeLaneShift = 18u;
static const uint SdfViewsProbePresent = (1u << 26u);
static const uint SdfViewsProbeExtraShift = 29u;
// The most extras a cell holds, and a mix's flags.
static const uint SdfViewsProbeExtras = 3u;
static const uint SdfViewsProbeMixServed = (1u << 31u);
static const uint SdfViewsProbeMixExtra = (1u << 30u);
// Encoded slot references for tile-level occlusion culling (sdfViewsTileLights).
static const uint SdfViewsSlotNone = 0u;
static const uint SdfViewsSlotPoolBit = 0x40000000u;
static const uint SdfViewsSlotUnmeasured = 0xFFFFFFFEu;
static const uint SdfViewsSlotUnoccluded = 0xFFFFFFFFu;
// The lookup's detail rows (SdfWorldPassRecorder.ProbeDetails), which count what the slots gave up: the reaching occluded
// lights a slot's list had no room for and left unoccluded, and the groups of cells the pool had no room for, with the
// extra gathers they asked for.
static const uint SdfViewsProbeRoundedDetail = 0u;
static const uint SdfViewsProbeNoExtrasDetail = 1u;
#if SDF_VIEWS_PROBE_SLOT_WORDS != 28
#error A slot's layout holds twenty-eight words.
#endif
// The record's word past its slot: the pool slot of the cell's first extra.
static const uint SdfViewsProbeExtrasWord = SDF_VIEWS_PROBE_SLOT_WORDS;
#if SDF_VIEWS_PROBE_RECORD_WORDS != (SDF_VIEWS_PROBE_SLOT_WORDS + 1)
#error A record is its representative's slot and the cell's first extra slot.
#endif
#if SDF_VIEWS_PROBE_WORDS != (((SDF_VIEWS_PROBE_RECORD_WORDS + SDF_VIEWS_PROBE_POOL_WORDS) + (SDF_VIEWS_PROBE_RATE * SDF_VIEWS_PROBE_RATE)) + SDF_VIEWS_PROBE_MISS_WORDS)
#error A cell's words are its record, its share of the pool, a mix a pixel and its share of the misses.
#endif

#if defined(SDF_VIEWS_PROBES_POOLED)
// The glass lookup's records are the glass pool's (SdfWorldPackage.Parts.GlassProbes): a run of its tile's cells for each
// slot, so a cell's record is its tile's slot's run, then its place among the tile's cells, and a cell of a tile no slot
// holds has none. The glass shades one view.
static const uint SdfViewsProbeTileCellEdge = (SDF_GLASS_TILE_EDGE / SDF_VIEWS_PROBE_RATE);
static const uint SdfViewsProbeTileCells = (SdfViewsProbeTileCellEdge * SdfViewsProbeTileCellEdge);

// A cell's place among its tile's cells, row-major.
uint sdfViewsProbeCellPlace(uint2 cell) {
    return (((cell.y % SdfViewsProbeTileCellEdge) * SdfViewsProbeTileCellEdge) + (cell.x % SdfViewsProbeTileCellEdge));
}
// A cell's record, false for a cell outside the view or of a tile no slot holds.
bool sdfViewsProbeRecordAt(uint2 cell, uint viewIndex, out uint record) {
    uint slot = 0u;
    bool held = (all(cell < sdfViewsProbeCells()) && sdfGlassPixelSlot((cell * SDF_VIEWS_PROBE_RATE), passGroup.imageExtent, slot));

    record = (held ? ((slot * SdfViewsProbeTileCells) + sdfViewsProbeCellPlace(cell)) : 0u);
    return held;
}
#else
// A cell's record: its place among every view's cells, raster order within a view.
uint sdfViewsProbeRecord(uint2 cell, uint viewIndex) {
    uint2 cells = sdfViewsProbeCells();

    return ((((viewIndex * cells.y) + cell.y) * cells.x) + cell.x);
}
// A cell's record, which every cell of the view holds.
bool sdfViewsProbeRecordAt(uint2 cell, uint viewIndex, out uint record) {
    record = sdfViewsProbeRecord(cell, viewIndex);
    return true;
}
#endif
// The cells the records hold: the length of one plane.
uint sdfViewsProbePlane() {
    uint count;
    uint stride;

    sdfViewsProbeRecordBuffer.GetDimensions(count, stride);
    return (count / SDF_VIEWS_PROBE_WORDS);
}
// The buffer index of word `word` of record `record`.
uint sdfViewsProbeWord(uint record, uint word) {
    return ((word * sdfViewsProbePlane()) + record);
}
// The buffer index of the pool's count of slots taken, which its slots follow, and the slots it has room for.
uint sdfViewsProbePoolWord() {
    return (SDF_VIEWS_PROBE_RECORD_WORDS * sdfViewsProbePlane());
}
uint sdfViewsProbePoolCapacity() {
    uint words = (SDF_VIEWS_PROBE_POOL_WORDS * sdfViewsProbePlane());

    return ((words > 0u) ? ((words - 1u) / SDF_VIEWS_PROBE_SLOT_WORDS) : 0u);
}
#if defined(SDF_VIEWS_PROBES_POOLED)
// The buffer index of a pixel's mix, false for a pixel whose cell holds no record: the mixes follow the pool, a cell's
// pixels' mixes at its record, in raster order within the cell.
bool sdfViewsProbeMixWordAt(uint2 pixel, uint viewIndex, out uint word) {
    uint record;
    bool held = sdfViewsProbeRecordAt((pixel / SDF_VIEWS_PROBE_RATE), viewIndex, record);
    uint2 inCell = (pixel % SDF_VIEWS_PROBE_RATE);

    word = ((((SDF_VIEWS_PROBE_RECORD_WORDS + SDF_VIEWS_PROBE_POOL_WORDS) * sdfViewsProbePlane()) + (record * (SDF_VIEWS_PROBE_RATE * SDF_VIEWS_PROBE_RATE)))
        + ((inCell.y * SDF_VIEWS_PROBE_RATE) + inCell.x));
    return held;
}
#else
// The buffer index of a pixel's mix: the mixes follow the pool, every view's pixels in raster order over the extent the
// cells cover.
uint sdfViewsProbeMixWord(uint2 pixel, uint viewIndex) {
    uint2 extent = (sdfViewsProbeCells() * SDF_VIEWS_PROBE_RATE);

    return (((SDF_VIEWS_PROBE_RECORD_WORDS + SDF_VIEWS_PROBE_POOL_WORDS) * sdfViewsProbePlane()) + ((((viewIndex * extent.y) + pixel.y) * extent.x) + pixel.x));
}
// The buffer index of a pixel's mix, which every pixel of the view holds.
bool sdfViewsProbeMixWordAt(uint2 pixel, uint viewIndex, out uint word) {
    word = sdfViewsProbeMixWord(pixel, viewIndex);
    return true;
}
#endif
// The buffer index of the view's misses' count (which the recorder zeroes before the lookup's dispatch), which its
// entries follow, and the entries it has room for: every cell's representative and every slot of the pool, the most
// jobs one dispatch can send to the gathers kernel.
uint sdfViewsProbeMissWord() {
    return ((((SDF_VIEWS_PROBE_RECORD_WORDS + SDF_VIEWS_PROBE_POOL_WORDS) + (SDF_VIEWS_PROBE_RATE * SDF_VIEWS_PROBE_RATE))) * sdfViewsProbePlane());
}
uint sdfViewsProbeMissCapacity() {
    return (max((SDF_VIEWS_PROBE_MISS_WORDS * sdfViewsProbePlane()), 1u) - 1u);
}
// The groups the recorder dispatches the gathers kernel with, whose lanes stride the misses: as many as the capacity
// needs, at most SDF_VIEWS_PROBE_GATHER_GROUPS. KEEP IN SYNC with SdfWorldPackage.ViewsProbeGatherGroupsOf.
uint sdfViewsProbeGatherGroups() {
    return clamp(((sdfViewsProbeMissCapacity() + (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE) - 1u) / (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)), 1u, SDF_VIEWS_PROBE_GATHER_GROUPS);
}
// The lower cell on each axis of the four a pixel blends, which is one before the first cell for the first pixels of an
// axis, and in `fraction` the pixel's share of the cell after it: the bilinear shares of cells whose centres lie a cell
// apart, each cell's representative taken as standing at its centre.
int2 sdfViewsProbeMixBase(uint2 pixel, out float2 fraction) {
    uint2 shifted = (pixel + (SDF_VIEWS_PROBE_RATE / 2u));

    fraction = ((float2(shifted % SDF_VIEWS_PROBE_RATE) + 0.5) / float(SDF_VIEWS_PROBE_RATE));
    return (int2(shifted / SDF_VIEWS_PROBE_RATE) - 1);
}
// A slot's words in the buffer: word w lies at `first` + w * `stride`. A record's slot strides a plane; a pool slot's
// words are adjacent.
struct SdfViewsProbeSlot {
    uint first;
    uint stride;
};
SdfViewsProbeSlot sdfViewsProbeRecordSlot(uint record) {
    SdfViewsProbeSlot slot;

    slot.first = record;
    slot.stride = sdfViewsProbePlane();
    return slot;
}
SdfViewsProbeSlot sdfViewsProbePoolSlot(uint entry) {
    SdfViewsProbeSlot slot;

    slot.first = ((sdfViewsProbePoolWord() + 1u) + (entry * SDF_VIEWS_PROBE_SLOT_WORDS));
    slot.stride = 1u;
    return slot;
}

#if defined(SDF_VIEWS_PROBES_PASS)
// One stage's occluded-light masks as the store walks them in light-index order: its level's table and mask width, each
// of its eight corners' mask (SdfMeshLightNoMask for a corner it does not read), the mask word the walk stands at and
// the bits of the corners' union there it has not taken, with each corner's word there held so a light's take reads no
// memory. Its lights are its level's table entries, ascending, so the walk visits each distinct light once.
struct SdfViewsLightWalk {
    uint tableBase;
    uint words;
    uint masks[8];
    uint held[8];
    uint word;
    uint bits;
};
// Reads each corner's mask word at the walk's word into `held`, and their union into `bits`.
void sdfViewsWalkLoad(inout SdfViewsLightWalk walk) {
    walk.bits = 0u;
    [unroll] for (uint corner = 0u; (corner < 8u); corner++) {
        walk.held[corner] = ((walk.masks[corner] != SdfMeshLightNoMask) ? sdfMeshIrradianceLights[walk.masks[corner] + walk.word] : 0u);
        walk.bits |= walk.held[corner];
    }
}
// Moves a walk to its next word holding a set bit, past its last word where none is left.
void sdfViewsWalkSettle(inout SdfViewsLightWalk walk) {
    [loop] while ((walk.bits == 0u) && ((walk.word + 1u) < walk.words)) {
        walk.word++;
        sdfViewsWalkLoad(walk);
    }
}
// A stage's walk: `first` is its first corner (0 for the chosen stage, 8 for the remainder), read where the stage
// answers and is measured.
SdfViewsLightWalk sdfViewsWalkOf(SdfMeshProbes probes, SdfMeshProbeStages stages, SdfMeshLightLevel keyed, uint first, bool measured) {
    SdfViewsLightWalk walk;

    walk.tableBase = keyed.tableBase;
    walk.words = keyed.maskWords;
    walk.word = 0u;
    [unroll] for (uint corner = 0u; (corner < 8u); corner++) {
        uint address;

        walk.masks[corner] = ((measured && sdfMeshProbeAt(probes, stages, (first + corner), address)) ? sdfMeshLightMaskOf(keyed, address) : SdfMeshLightNoMask);
    }
    [unroll] for (uint clear = 0u; (clear < 8u); clear++) {
        walk.held[clear] = 0u;
    }
    walk.bits = 0u;
    if (walk.words != 0u) {
        sdfViewsWalkLoad(walk);
    }
    sdfViewsWalkSettle(walk);
    return walk;
}
// The light index a walk stands at, 0xFFFFFFFF once it has none left.
uint sdfViewsWalkLight(SdfViewsLightWalk walk) {
    return ((walk.bits != 0u) ? sdfMeshIrradianceLights[walk.tableBase + ((walk.word * 32u) + firstbitlow(walk.bits))] : 0xFFFFFFFFu);
}
// The summed weight of a walk's corners that hold its current light occluded, and the walk moved past that light.
float sdfViewsWalkTake(inout SdfViewsLightWalk walk, SdfMeshProbes probes, uint first) {
    uint bit = (1u << firstbitlow(walk.bits));
    float occluded = 0.0;

    [unroll] for (uint corner = 0u; (corner < 8u); corner++) {
        if ((walk.held[corner] & bit) != 0u) {
            occluded += sdfMeshProbeWeight(probes, (first + corner));
        }
    }
    walk.bits &= ~bit;
    sdfViewsWalkSettle(walk);
    return occluded;
}
// The display pixels about a slot's receiver within which every pixel that reads the slot lies, taken along a surface
// turned up to about 75 degrees from the ray: a pixel blends the representatives of the four cells about it, each within
// two cells of it on each axis, and an extra is read only within its own cell.
static const float SdfViewsProbeReachPixels = (4.0 * 1.41421356 * (2.0 * SDF_VIEWS_PROBE_RATE));
// The lights that can reach some slot the lookup's group resolves, a bit a light index below SdfProbeGroupLightBits,
// which the group marks before any slot judges its own (sdfProbeGroupCull in sdf-probe-lookup-stage.hlsli): a slot tests
// only the lights its group admits. A light at or past SdfProbeGroupLightBits is tested by each slot alone.
// The gathers kernel (SDF_PROBE_GATHERS_PASS) resolves its jobs in no group of cells, so it marks none and tests each
// light alone: the group's mark only skips a light no slot of the group reaches, so a slot lists the same lights either way.
static const uint SdfProbeGroupLightWords = 64u;
static const uint SdfProbeGroupLightBits = (SdfProbeGroupLightWords * 32u);
#if defined(SDF_PROBE_GATHERS_PASS)
bool sdfProbeGroupAdmits(uint lightIndex) {
    return true;
}
#else
groupshared uint sdfProbeGroupLights[SdfProbeGroupLightWords];
bool sdfProbeGroupAdmits(uint lightIndex) {
    return ((lightIndex >= SdfProbeGroupLightBits) || ((sdfProbeGroupLights[lightIndex >> 5u] & (1u << (lightIndex & 31u))) != 0u));
}
#endif

// Resolves a gather into `slot`: its share and flags with `state` (a representative's cell bits, zero for an extra), its
// blended cubes, the measured corners' summed weight (`allWeight`) and up to SdfViewsProbeListedLights reaching traced
// lights occluded by at least one measured corner (`allWeight - occludedWeight`). Any traced light absent from the list
// evaluates to `allWeight`.
void sdfViewsProbesStoreSlot(SdfViewsProbeSlot slot, SdfMeshProbes probes, uint state, float3 low, float3 high) {
    SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + (SdfViewsProbeStateWord * slot.stride)), SdfGlassSiteProbeSlotWrite) = (sdfViewsProbesFlags(probes) | state);

    SdfMeshProbeStages stages = sdfMeshProbeStagesOf(probes);
    // The sky shares' two words, faces 0 to 2 and 3 to 5, filled an axis at a time.
    uint2 skyWords = uint2(0u, 0u);

    // An axis at a time, so the slot's resolve holds two faces' sums rather than six (sdfMeshProbeCubeAxis).
    [loop] for (uint axis = 0u; (axis < 3u); axis++) {
        float2 sky;
        float3 radiance[2];
        float3 skyLight[2];

        sdfMeshProbeCubeAxis(probes, stages, axis, sky, radiance, skyLight);
        [unroll] for (uint side = 0u; (side < 2u); side++) {
            uint face = ((2u * axis) + side);
            uint share = (uint)round(saturate(sky[side]) * 1023.0);

            SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + ((SdfViewsProbeReceivedWord + face) * slot.stride)), SdfGlassSiteProbeSlotWrite) = puckPackSharedExponent(skyLight[side] + radiance[side]);
            SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + ((SdfViewsProbeRadianceWord + face) * slot.stride)), SdfGlassSiteProbeSlotWrite) = puckPackSharedExponent(radiance[side]);
            skyWords |= (uint2((face < 3u), (face >= 3u)) * (share << (10u * (face % 3u))));
        }
    }
    SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + (SdfViewsProbeSkyWord * slot.stride)), SdfGlassSiteProbeSlotWrite) = skyWords.x;
    SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + ((SdfViewsProbeSkyWord + 1u) * slot.stride)), SdfGlassSiteProbeSlotWrite) = skyWords.y;

    uint count = 0u;
    uint rounded = 0u;
    float allWeight = 0.0;
    uint lightLimit = worldLightCount();

    [unroll] for (uint corner = 0u; (corner < 16u); corner++) {
        uint address;

        if (sdfMeshProbeAt(probes, stages, corner, address) && ((corner < 8u) ? probes.measured : probes.remainderMeasured)) {
            allWeight += sdfMeshProbeWeight(probes, corner);
        }
    }

    // Each stage's corners' masks ORed, their set bits walked: the two stages' walks merge in light-index order (their
    // levels' tables may differ), so each distinct light is weighed, admitted and reach-tested once, and the slot lists
    // the lowest-indexed reaching lights.
    SdfViewsLightWalk chosen = sdfViewsWalkOf(probes, stages, sdfMeshLightLevelOf(probes.cage >> 30u), 0u, probes.measured);
    SdfViewsLightWalk remainder = sdfViewsWalkOf(probes, stages, sdfMeshLightLevelOf(probes.remainderCage >> 30u), 8u, probes.remainderMeasured);

    [loop] while (true) {
        uint chosenLight = sdfViewsWalkLight(chosen);
        uint remainderLight = sdfViewsWalkLight(remainder);
        uint lightIndex = min(chosenLight, remainderLight);

        if (lightIndex == 0xFFFFFFFFu) {
            break;
        }

        float occluded = 0.0;

        if (chosenLight == lightIndex) {
            occluded += sdfViewsWalkTake(chosen, probes, 0u);
        }
        if (remainderLight == lightIndex) {
            occluded += sdfViewsWalkTake(remainder, probes, 8u);
        }
        if ((lightIndex >= SdfViewsProbeMaxLightIndex) || !sdfProbeGroupAdmits(lightIndex)) {
            continue;
        }

        bool reaches = (lightIndex < lightLimit);

        if (reaches) {
            SdfLight record = sdfLights[lightIndex];

            reaches = (!sdfLightRanged(record.Kind) || sdfLightReachesBox(record, sdfLightPlace(record), low, high, 0.0));
        }
        if (!reaches) {
            continue;
        }
        // A light's every occluding corner is taken in the iteration that lists it, so its word is final here.
        if (count < SdfViewsProbeListedLights) {
            float visibleShare = max((allWeight - occluded), 0.0);

            SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + ((SdfViewsProbeListedWord + count) * slot.stride)), SdfGlassSiteProbeSlotWrite) =
                (((lightIndex + 1u) & 0xFFFFu) | ((uint)round(saturate(visibleShare) * 65535.0) << 16u));
            count++;
        } else {
            rounded++;
        }
    }

    if (rounded != 0u) {
        puckCountDetail(SdfViewsProbeRoundedDetail, rounded, 0u, 0u, 0u, 0u);
    }
    SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + (SdfViewsProbeLightsWeightWord * slot.stride)), SdfGlassSiteProbeSlotWrite) = asuint(allWeight);
    [loop] for (uint rank = count; (rank < SdfViewsProbeListedLights); rank++) {
        SDF_CHECKED(sdfViewsProbeRecordBuffer, (slot.first + ((SdfViewsProbeListedWord + rank) * slot.stride)), SdfGlassSiteProbeSlotWrite) = 0u;
    }
}
// Writes the state of a cell with no representative: no pixel of it wants the lookup, and its slot's other words stay
// as they were.
void sdfViewsProbesStoreEmpty(uint record) {
    SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeStateWord), SdfGlassSiteProbeRecordWrite) = 0u;
}
// The state bits a cell's representative's slot holds beside its gather's (sdfViewsProbesStoreSlot): the
// representative's pixel within the cell and how many extras the cell holds. The pool slot of the cell's first extra
// (SdfViewsProbeExtrasWord) the lookup writes apart (sdfViewsProbesStoreExtras).
uint sdfViewsProbeRecordState(uint lane, uint extras) {
    return ((lane << SdfViewsProbeLaneShift) | SdfViewsProbePresent | (extras << SdfViewsProbeExtraShift));
}
// Writes the pool slot of a cell's first extra into its record.
void sdfViewsProbesStoreExtras(uint record, uint firstExtra) {
    SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeExtrasWord), SdfGlassSiteProbeRecordWrite) = firstExtra;
}
#else
float4 sdfViewsMixWeights(uint mix) {
    return float4(float(mix & 0x7Fu), float((mix >> 7u) & 0x7Fu), float((mix >> 14u) & 0x7Fu), float((mix >> 21u) & 0x7Fu));
}

// Ignore corners whose gather found no answer. A binned pixel retains the four masked integer
// weights. The sparse table of a glass view requires an explicit address for each surviving corner.
SdfMeshProbes sdfViewsProbesAt(SdfPixel p) {
    SdfMeshProbes probes = sdfMeshProbesNone();

#if !defined(SDF_VIEWS_OMIT_PROBES)
    uint mixWord;

    if (!sdfViewsProbeMixWordAt(p.pixel, p.viewIndex, mixWord)) {
        return probes;
    }

    uint mix = SDF_CHECKED(sdfViewsProbeRecordBuffer, mixWord, SdfGlassSiteProbeMixRead);

    if ((mix & SdfViewsProbeMixServed) == 0u) {
        return probes;
    }
    if ((mix & SdfViewsProbeMixExtra) != 0u) {
        uint record;

        // The pixel's own cell holds the record its mix was written beside (sdfViewsProbeMixWordAt).
        sdfViewsProbeRecordAt((p.pixel / SDF_VIEWS_PROBE_RATE), p.viewIndex, record);
        uint state = SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeStateWord), SdfGlassSiteProbeRecordRead);
        SdfViewsProbeSlot slot = sdfViewsProbeRecordSlot(record);

        // A cell whose group the pool had no room for kept no extra, and its pixels read its representative's slot.
        if ((mix & 3u) < ((state >> SdfViewsProbeExtraShift) & 3u)) {
            slot = sdfViewsProbePoolSlot(SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeExtrasWord), SdfGlassSiteProbeRecordRead) + (mix & 3u));
            state = SDF_CHECKED(sdfViewsProbeRecordBuffer, slot.first, SdfGlassSiteProbePoolRead);
        }
        if ((state & 0xFFFFu) != 0u) {
            probes.share = 1.0;
#if defined(SDF_VIEWS_BINNED)
            // A zero weight word identifies a single slot. Keep its actual stride even when the pool was full.
            probes.baseRecord = slot.first;
            probes.mix = ((slot.stride == 1u) ? SdfViewsProbeMixExtra : 0u);
#else
            probes.slots = (slot.first + 1u).xxxx;
            probes.slotStride = slot.stride;
            probes.slotWeights.x = 1.0;
#endif
        }
        return probes;
    }

    float2 fraction;
    int2 base = sdfViewsProbeMixBase(p.pixel, fraction);
#if !defined(SDF_VIEWS_BINNED)
    uint4 slots;
#endif
    int2 last = (int2(sdfViewsProbeCells()) - 1);

    // The lookup gives a share only to a cell inside the view that holds a representative. Each corner's state is read,
    // a cell outside the view at the nearest one inside it, whose share is zero, and a cell with no record (of a tile the
    // glass pool holds no slot for) at the first record, its share zero likewise.
    [unroll] for (uint corner = 0u; (corner < 4u); corner++) {
        int2 cell = (base + int2((corner & 1u), (corner >> 1u)));
        uint record;
        bool held = sdfViewsProbeRecordAt(uint2(clamp(cell, int2(0, 0), last)), p.viewIndex, record);

        if (!held || ((SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeStateWord), SdfGlassSiteProbeRecordRead) & 0xFFFFu) == 0u)) {
            mix &= ~(0x7Fu << (7u * corner));
        }
#if !defined(SDF_VIEWS_BINNED)
        slots[corner] = (record + 1u);
#endif
    }

    // Seven-bit weights are nonnegative, so a positive sum is exactly a nonempty weight field.
    if ((mix & 0x0FFFFFFFu) != 0u) {
        probes.share = 1.0;
#if defined(SDF_VIEWS_BINNED)
        // The four nonnegative seven-bit integers survive masking exactly. The high nibble names
        // the top left corner in the 4x4 tile ring. Its other corners are always +1, +4 and +5.
        int2 ring = ((int2(p.pixel / SDF_VISIBILITY_GROUP_EDGE) * int(SDF_VISIBILITY_GROUP_EDGE / SDF_VIEWS_PROBE_RATE)) - 1);
        uint2 cell = uint2(base - ring);

        probes.mix = ((mix & 0x0FFFFFFFu) | ((cell.x + (4u * cell.y)) << 28u));
        // A base on the top or left edge may wrap. Only positive corners address memory, and
        // sdfProbeServing gives those exclusively to representatives inside the view.
        probes.baseRecord = sdfViewsProbeRecord(uint2(base), p.viewIndex);
#else
        float4 weights = sdfViewsMixWeights(mix);
        float total = dot(weights, float4(1.0, 1.0, 1.0, 1.0));
        uint answering = ((weights.x > 0.0) ? 0u : ((weights.y > 0.0) ? 1u : ((weights.z > 0.0) ? 2u : 3u)));
        uint answeringSlot = puckComponent(slots, answering);

        probes.slots = uint4(((weights.x > 0.0) ? slots.x : answeringSlot), ((weights.y > 0.0) ? slots.y : answeringSlot),
            ((weights.z > 0.0) ? slots.z : answeringSlot), ((weights.w > 0.0) ? slots.w : answeringSlot));
        probes.slotStride = sdfViewsProbePlane();
        probes.slotWeights = (weights / total);
#endif
    }
#endif
    return probes;
}

#if defined(SDF_VIEWS_BINNED)
static uint sdfWorkShareHits = 0u;
static uint sdfWorkSlotFallbacks = 0u;
static uint sdfWorkListScans = 0u;
static uint sdfWorkScannedSlots = 0u;
// Low half: one four-bit cursor per corner, each at most SdfViewsProbeListedLights (12).
// High half: the last target, saturated at the largest ID any slot can hold. The slot writer
// merges the two stages in ascending order. Each invocation consumes one pixel's mix.
static uint sdfViewsSlotCursors = 0u;
#if !defined(SDF_SHADE_UNTILED) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
static uint sdfViewsUnpooledCursor = 0u;
#endif
#endif

// Merge a run of increasing queries with a slot or an unpooled tile's sorted header. Leave
// the cursor on the first entry the next query might need. A result's high half is the slot's
// visibility or the header's one-based rank. The zero terminator exhausts the list.
uint sdfViewsListFind(uint first, uint stride, uint target, bool header, inout uint cursor) {
    uint count = SdfViewsProbeListedLights;
#if defined(SDF_VIEWS_BINNED) && !defined(SDF_SHADE_UNTILED) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    if (header) { count = SDF_SHADE_TILE_SHARED_LIGHTS; }
#endif
    [loop] while (cursor < count) {
        uint entry;
#if defined(SDF_VIEWS_BINNED) && !defined(SDF_SHADE_UNTILED) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
        if (header) {
            uint pair = sdfShadeTiles[first + (cursor >> 1u)];

            entry = (((cursor + 1u) << 16u) | ((pair >> ((cursor & 1u) * 16u)) & 0xFFFFu));
        } else
#endif
        {
            entry = SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + ((SdfViewsProbeListedWord + cursor) * stride)), SdfGlassSiteProbeSlotRead);
        }
        uint id = (entry & 0xFFFFu);

        if (id == 0u) {
            cursor = count;
            break;
        }
        if (id > target) { break; }
        cursor++;
        if (id == target) { return entry; }
    }
    return 0u;
}
// The share of the probes about one slot's receiver that see a traced light (sdfMeshLightVisibility), from the slot's
// measured weight `allWeight` and occluded-light list (`first`, `stride`): `allWeight` for any light absent from the list,
// and the listed UNORM16 share for one in it.
float sdfViewsSlotLightVisibility(uint first, uint stride, uint lightIndex, uint slot = 0u) {
    float allWeight = asfloat(SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + (SdfViewsProbeLightsWeightWord * stride)), SdfGlassSiteProbeSlotRead));

    if (!(allWeight > 0.0)) {
        return 0.0;
    }
    if (lightIndex >= SdfViewsProbeMaxLightIndex) {
        return allWeight;
    }

    uint cursor = 0u;
#if defined(SDF_VIEWS_BINNED)
    uint shift = (slot * 4u);

    cursor = ((sdfViewsSlotCursors >> shift) & 15u);
    if (cursor == 0u) {
        sdfWorkListScans++;
        sdfWorkScannedSlots |= (1u << slot);
    }
#endif
    uint entry = sdfViewsListFind(first, stride, lightIndex + 1u, false, cursor);
#if defined(SDF_VIEWS_BINNED)
    sdfViewsSlotCursors = ((sdfViewsSlotCursors & ~(15u << shift)) | (cursor << shift));
#endif
    return ((entry != 0u) ? (float(entry >> 16u) / 65535.0) : allWeight);
}
#if defined(SDF_VIEWS_FILTER_PASS)
// The producer stores the one-based rank beside each pooled index.
uint sdfViewsShareRank(uint4 ids, uint lightIndex) {
    uint target = (lightIndex + 1u);
    uint rank = 0u;

    [unroll] for (uint pair = 0u; (pair < 4u); pair++) {
        if ((ids[pair] & 0xFFFFu) == target) { rank = (2u * pair + 1u); }
        if ((ids[pair] >> 16u) == target) { rank = (2u * pair + 2u); }
    }
    return rank;
}
#endif
#if defined(SDF_VIEWS_BINNED)
float4 sdfViewsBlendWeights(uint mix) {
    float4 weights = sdfViewsMixWeights(((mix & 0x0FFFFFFFu) == 0u) ? 1u : mix);

    return (weights / dot(weights, float4(1.0, 1.0, 1.0, 1.0)));
}
uint sdfViewsBlendStride(uint mix) {
    return ((mix == SdfViewsProbeMixExtra) ? 1u : sdfViewsProbePlane());
}
uint sdfViewsBlendRecord(uint baseRecord, uint slot) {
    return (baseRecord + (slot & 1u) + ((slot >> 1u) * sdfViewsProbeCells().x));
}
float sdfViewsLightVisibility(SdfMeshProbes probes, uint lightIndex, uint rank) {
    uint mix = probes.mix;
    bool single = ((mix & 0x0FFFFFFFu) == 0u);
    float4 weights = sdfViewsBlendWeights(mix);
    float share = 0.0;
    // A side change or a change of part in a pool run can restart the ordered merge.
    [branch] if (single || (rank == 0u) || (rank == ~0u)) {
        uint target = (lightIndex + 1u);

        if (target <= (sdfViewsSlotCursors >> 16u)) {
            sdfViewsSlotCursors = 0u;
#if !defined(SDF_SHADE_UNTILED) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
            sdfViewsUnpooledCursor = 0u;
#endif
        }
        sdfViewsSlotCursors = ((sdfViewsSlotCursors & 0xFFFFu) | (min(target, 0xFFFFu) << 16u));
#if !defined(SDF_SHADE_UNTILED) && !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
        // Pool exhaustion replaces the tile lists with the selection. Preserve the tile's
        // rounded shares on the intersection, and the original slot precision everywhere else.
        [branch] if (!single && (rank == ~0u)) {
            rank = (sdfViewsListFind(probes.tileShares, 0u, target, true, sdfViewsUnpooledCursor) >> 16u);
        }
#endif
    }
#if !defined(SDF_VIEWS_OMIT_LIGHT_TILES)
    if (!single && (rank != 0u)) {
        uint pair = ((rank - 1u) >> 1u);
        uint shift = (16u * ((rank - 1u) & 1u));
        uint first = (probes.tileShares + (((mix >> 28u) + 1u) * (SDF_SHADE_TILE_SHARED_LIGHTS / 2u)) + pair);

        [unroll] for (uint slot = 0u; (slot < 4u); slot++) {
            uint cell = ((slot & 1u) + ((slot >> 1u) * 4u));
            uint pairWord = sdfShadeTiles[first + (cell * (SDF_SHADE_TILE_SHARED_LIGHTS / 2u))];

            share += (weights[slot] * (float((pairWord >> shift) & 0xFFFFu) / 65535.0));
        }
        sdfWorkShareHits++;
        return share;
    }
#endif
    // One lookup body on both targets. A zero corner used to repeat a live slot with weight zero.
    sdfWorkSlotFallbacks++;
    uint stride = sdfViewsBlendStride(mix);

    [loop] for (uint slot = 0u; (slot < (single ? 1u : 4u)); slot++) {
        float weight = puckComponent(weights, slot);

        if (weight > 0.0) {
            uint record = sdfViewsBlendRecord(probes.baseRecord, slot);

            share += (weight * sdfViewsSlotLightVisibility(record, stride, lightIndex, slot));
        }
    }
    return share;
}
#else
float sdfViewsLightVisibility(SdfMeshProbes probes, uint lightIndex) {
    float share = 0.0;

    // The slot's search loops, so the SPIR-V compiler keeps this loop rolled: its components are chosen, never indexed,
    // or the vectors go to function memory, which NVIDIA's Vulkan driver places in the group's shared memory.
    [unroll] for (uint slot = 0u; (slot < 4u); slot++) {
        share += (puckComponent(probes.slotWeights, slot) * sdfViewsSlotLightVisibility((puckComponent(probes.slots, slot) - 1u), probes.slotStride, lightIndex));
    }
    return share;
}
#endif
#if !defined(SDF_VIEWS_BINNED)
bool sdfViewsSlotRefIsMeasured(uint slotRef) {
    return ((slotRef != SdfViewsSlotNone) && (slotRef < SdfViewsSlotUnmeasured));
}
void sdfViewsDecodeSlotRef(uint slotRef, out uint first, out uint stride) {
    first = ((slotRef & ~SdfViewsSlotPoolBit) - 1u);
    stride = (((slotRef & SdfViewsSlotPoolBit) != 0u) ? 1u : sdfViewsProbePlane());
}
// Encoded slot reference for a cell's representative (sdfViewsTileLights): SdfViewsSlotNone outside the view, without a
// record or without a representative, SdfViewsSlotUnoccluded when unanswered (lights unoccluded), SdfViewsSlotUnmeasured
// when allWeight == 0, or the measured slot reference.
uint sdfViewsCellSlotRef(int2 cell, uint viewIndex) {
    uint record;

    if (any(cell < 0) || any(cell >= int2(sdfViewsProbeCells())) || !sdfViewsProbeRecordAt(uint2(cell), viewIndex, record)) {
        return SdfViewsSlotNone;
    }

    uint state = SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeStateWord), SdfGlassSiteProbeRecordRead);

    if ((state & SdfViewsProbePresent) == 0u) {
        return SdfViewsSlotNone;
    }
    if ((state & 0xFFFFu) == 0u) {
        return SdfViewsSlotUnoccluded;
    }
    if (!(asfloat(SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeLightsWeightWord), SdfGlassSiteProbeRecordRead)) > 0.0)) {
        return SdfViewsSlotUnmeasured;
    }
    return (record + 1u);
}
// Encoded slot reference for a lit pixel beyond the ring's cells: SdfViewsSlotUnoccluded for a pixel reading no slot,
// SdfViewsSlotNone for a pixel blending cells, or its extra slot's reference.
uint sdfViewsPixelExtraSlotRef(SdfPixel p) {
    uint mixWord;
    uint mix = (sdfViewsProbeMixWordAt(p.pixel, p.viewIndex, mixWord) ? SDF_CHECKED(sdfViewsProbeRecordBuffer, mixWord, SdfGlassSiteProbeMixRead) : 0u);

    if ((mix & SdfViewsProbeMixServed) == 0u) {
        return SdfViewsSlotUnoccluded;
    }
    if ((mix & SdfViewsProbeMixExtra) == 0u) {
        return SdfViewsSlotNone;
    }

    SdfMeshProbes probes = sdfViewsProbesAt(p);

    if (!sdfMeshAnswers(probes)) {
        return SdfViewsSlotUnoccluded;
    }

    uint first = (probes.slots.x - 1u);
    uint stride = probes.slotStride;

    if (!(asfloat(SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + (SdfViewsProbeLightsWeightWord * stride)), SdfGlassSiteProbeSlotRead)) > 0.0)) {
        return SdfViewsSlotUnmeasured;
    }
    return ((first + 1u) | ((stride == 1u) ? SdfViewsSlotPoolBit : 0u));
}

// The least luminance of a slot's received cube over its six faces (SdfViewsProbeReceivedWord): no direction a pixel reads
// the cube along (sdfViewsCubeAt, the faces weighted by the direction's squared components, which sum to one) reads less.
float sdfViewsSlotLeastReceived(uint first, uint stride) {
    float least = 3.0e38;

    [unroll] for (uint face = 0u; (face < 6u); face++) {
        least = min(least, dot(puckUnpackSharedExponent(SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + ((SdfViewsProbeReceivedWord + face) * stride)), SdfGlassSiteProbeSlotRead)), PuckRec709Luminance));
    }
    return max(least, 0.0);
}
// The bound below the indirect light every pixel that blends a cell receives through it (sdfViewsIndirectSeen), on the
// cells' rule (sdfViewsCellSlotRef): no bound (the largest float) for a cell outside the view or without a
// representative, which no pixel blends; zero for one whose representative no probe answers, since a pixel left with no
// answering slot reads the camera sample's light; and its slot's least received luminance otherwise. A pixel's slots'
// shares sum to one, so it receives no less than the least of the cells it blends.
float sdfViewsCellLeastReceived(int2 cell, uint viewIndex) {
    uint record;

    if (any(cell < 0) || any(cell >= int2(sdfViewsProbeCells())) || !sdfViewsProbeRecordAt(uint2(cell), viewIndex, record)) {
        return 3.0e38;
    }

    uint state = SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(record, SdfViewsProbeStateWord), SdfGlassSiteProbeRecordRead);

    if ((state & SdfViewsProbePresent) == 0u) {
        return 3.0e38;
    }
    return (((state & 0xFFFFu) == 0u) ? 0.0 : sdfViewsSlotLeastReceived(record, sdfViewsProbePlane()));
}
// The bound below a views pixel's indirect light beyond the cells about it (sdfViewsCellLeastReceived), on the pixels'
// rule (sdfViewsPixelExtraSlotRef): zero for a pixel that reads no slot, its extra's least for one that reads an extra, and
// no bound for one that blends cells.
float sdfViewsPixelLeastReceived(SdfPixel p) {
    uint mixWord;
    uint mix = (sdfViewsProbeMixWordAt(p.pixel, p.viewIndex, mixWord) ? SDF_CHECKED(sdfViewsProbeRecordBuffer, mixWord, SdfGlassSiteProbeMixRead) : 0u);

    if ((mix & SdfViewsProbeMixServed) == 0u) {
        return 0.0;
    }
    if ((mix & SdfViewsProbeMixExtra) == 0u) {
        return 3.0e38;
    }

    SdfMeshProbes probes = sdfViewsProbesAt(p);

    return (sdfMeshAnswers(probes) ? sdfViewsSlotLeastReceived((probes.slots.x - 1u), probes.slotStride) : 0.0);
}
#endif

// Cube readers issue all four loads together. Repeat the first answering slot on a zero-weight
// corner so an edge or a pool slot can never cause a speculative read outside the view.
void sdfViewsCubeSlots(SdfMeshProbes probes, out uint4 records, out uint stride, out float4 weights) {
#if defined(SDF_VIEWS_BINNED)
    uint mix = probes.mix;
    uint fields = (mix & 0x0FFFFFFFu);
    uint answering = firstbitlow((fields != 0u) ? fields : 1u) / 7u;

    weights = sdfViewsBlendWeights(mix);
    stride = sdfViewsBlendStride(mix);
    [unroll] for (uint slot = 0u; slot < 4u; slot++) {
        records[slot] = sdfViewsBlendRecord(probes.baseRecord, ((weights[slot] > 0.0) ? slot : answering));
    }
#else
    records = (probes.slots - 1u);
    stride = probes.slotStride;
    weights = probes.slotWeights;
#endif
}

// One of a pixel's slots' two six-face colour cubes, whose first word is `word`, about a direction: each axis's face
// toward the direction (sdfMeshCubeFace), weighted by the direction's squared component, as sdfMeshCubeRead weighs a
// probe's, the slots blended by their shares.
float3 sdfViewsCubeAt(SdfMeshProbes probes, uint word, float3 direction) {
    uint4 records;
    uint stride;
    float4 weights;
    sdfViewsCubeSlots(probes, records, stride, weights);
    float3 squared = (direction * direction);
    uint3 faces = uint3(sdfMeshCubeFace(direction, 0u), sdfMeshCubeFace(direction, 1u), sdfMeshCubeFace(direction, 2u));
    float3 value = 0.0;

    [unroll] for (uint slot = 0u; (slot < 4u); slot++) {
        uint first = (records[slot] + (word * stride));
        float3 cube = 0.0;

        [unroll] for (uint axis = 0u; (axis < 3u); axis++) {
            cube += (squared[axis] * puckUnpackSharedExponent(SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + (faces[axis] * stride)), SdfGlassSiteProbeSlotRead)));
        }
        value += (weights[slot] * cube);
    }
    return value;
}
// A pixel's slots' sky share about a direction, from each one's two words of UNORM10 faces.
float sdfViewsSkyShareAt(SdfMeshProbes probes, float3 direction) {
    uint4 records;
    uint stride;
    float4 weights;
    sdfViewsCubeSlots(probes, records, stride, weights);
    float3 squared = (direction * direction);
    uint3 faces = uint3(sdfMeshCubeFace(direction, 0u), sdfMeshCubeFace(direction, 1u), sdfMeshCubeFace(direction, 2u));
    float sky = 0.0;

    [unroll] for (uint slot = 0u; (slot < 4u); slot++) {
        uint first = (records[slot] + (SdfViewsProbeSkyWord * stride));
        uint2 words = uint2(SDF_CHECKED(sdfViewsProbeRecordBuffer, first, SdfGlassSiteProbeSlotRead), SDF_CHECKED(sdfViewsProbeRecordBuffer, (first + stride), SdfGlassSiteProbeSlotRead));
        float share = 0.0;

        [unroll] for (uint axis = 0u; (axis < 3u); axis++) {
            share += (squared[axis] * (float((((faces[axis] < 3u) ? words.x : words.y) >> (10u * (faces[axis] % 3u))) & 0x3FFu) / 1023.0));
        }
        sky += (weights[slot] * share);
    }
    return sky;
}
// The views pass's indirect light and reflection under the irradiance volume (sdfMeshIndirectSeen, sdfMeshReflectionShare):
// from the pixel's slots where the volume answers it, and otherwise the camera sample's, which reads no probe.
float3 sdfViewsIndirectSeen(SdfMeshProbes probes, float3 normal) {
    if (sdfMeshAnswers(probes)) {
        return sdfViewsCubeAt(probes, SdfViewsProbeReceivedWord, normal);
    }
    return sdfMeshIndirectUnanswered(normal);
}
// The reflection's split: the share of the environment the volume leaves visible along the direction, and the radiance it
// adds. Where the volume measured nothing, the camera sample's.
SdfReflectionShare sdfViewsReflectionShare(SdfMeshProbes probes, float3 direction) {
    if (sdfMeshAnswers(probes)) {
        SdfReflectionShare share;

        share.sky = sdfViewsSkyShareAt(probes, direction);
        share.added = sdfViewsCubeAt(probes, SdfViewsProbeRadianceWord, direction);
        return share;
    }
    return sdfMeshReflectionUnansweredShare();
}
#endif

#endif
