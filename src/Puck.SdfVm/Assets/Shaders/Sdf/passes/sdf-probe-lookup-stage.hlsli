// The probe lookup pass (SdfWorldPackage.Parts.ViewsProbes): one invocation a cell of SDF_VIEWS_PROBE_RATE by
// SDF_VIEWS_PROBE_RATE pixels of the render extent, in 8x8 groups. Each cell's representative is its first pixel, from
// the cell's centre outward, whose hit shades with the volume (sdfViewsProbesWanted); a group finds its own cells' and
// those of the ring of cells about it, each the same function of the visibility records whichever group asks. The group
// then writes its pixels' mixes (sdf-views-probes.hlsli), a lane a pixel along rows of the records: a pixel's shares of
// the representatives of the four cells about it, each cell's bilinear share weighed by how nearly the pixel lies on the
// representative's surface (sdfProbeBlend). A pixel none of them serves is left to its cell's lane, which takes such
// pixels in the order of their places: each joins one of the cell's extras, a gather of its own that the cell's later
// unserved pixels compatible with it share.
// The group then takes every job its cells asked for (a representative's gather and each extra's), a job a lane: where
// the view's preceding render kept a gather that stands for the receiver (sdf-probe-history.hlsli) the lane resolves it
// into its slot at once, the representative's in its cell's record and every extra's in the pool, which views reads in
// place of gathering; every other job joins the view's misses. The gathers kernel (SDF_PROBE_GATHERS_PASS), dispatched
// after the lookup, gathers each miss and resolves it into its slot alike, a miss a lane over the whole view, so the
// gather's registers bind that kernel alone and a frame whose history served most jobs runs the lookup at the occupancy
// of its resolve. Each representative's gather is written into the history for the next render.
// A pixel of a tile no pass shades this frame (sdfViewsRateTileShades) takes no mix and asks for no extra, since
// nothing reads either; every cell keeps its representative, which the shaded pixels of the cells about it blend and
// whose gather the next render's history holds.
// The glass lookup (SDF_GLASS_PROBES_PASS) keeps its records and history in the glass pool (SDF_VIEWS_PROBES_POOLED) and
// runs a group for each block of tiles the glass tiles pass listed, a block a group's cells, so it costs the blocks the
// glass covers; a cell of a tile the pool holds no slot for has no record and writes nothing, and its pixels read none.
#define SDF_VIEWS_PROBES_PASS
#if defined(SDF_GLASS_PROBES_PASS)
#define SDF_VIEWS_PROBES_POOLED
// The pass's glass-bounds detail row, after its others (SdfWorldPassRecorder.GlassProbeDetails;
// frame/sdf-glass-bounds.hlsli).
#define SDF_GLASS_BOUNDS_DETAIL 14u
#endif
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-probes.hlsli"
#include "sdf-probe-history.hlsli"
#include "../frame/sdf-view-tiles.hlsli"
#include "Shared/ordered-float.hlsli"
#include "Shared/wave-fold.hlsli"
#if defined(SDF_GLASS_PROBES_PASS)
#include "../frame/sdf-glass-front.hlsli"

// The first cell of the group of the glass tiles' listed block `entry` (frame/sdf-glass-tiles.hlsli).
uint2 sdfGlassProbeBlockCell(uint entry) {
    uint words;
    uint stride;

    sdfGlassTiles.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint block = ((entry < capacity) ? SDF_CHECKED(sdfGlassTiles, sdfGlassBlockListWord(capacity, entry), SdfGlassSiteBlockList) : 0u);

    return (sdfGlassBlockPixel(block, passGroup.imageExtent) / SDF_VIEWS_PROBE_RATE);
}

// The glass lookup's receiver at a pixel: its nearest visible glass front face's ray distance and packed shading normal,
// as the glass tiles pass resolved them into the sums' front words (frame/sdf-glass-front.hlsli); false for a pixel of a
// tile the pool holds no slot for, or one with no glass face before its opaque hit.
bool sdfGlassProbeFront(uint2 pixel, out float t, out uint packedNormal) {
    uint word;

    t = 0.0;
    packedNormal = SDF_VISIBILITY_ZERO_NORMAL;
    if (!sdfGlassPixelWord(pixel, passGroup.imageExtent, word) || !sdfGlassFrontDistanceOf(word, 0.0, t)) {
        return false;
    }
    packedNormal = sdfGlassFrontPackedNormalAt(word);
    return true;
}
#endif

#if SDF_VIEWS_PROBE_RATE != 4
#error The centre-outward order of a cell's pixels (sdfProbeOrder) and a job's place are a four-pixel cell's.
#endif
static const uint SdfProbeCellPixels = (SDF_VIEWS_PROBE_RATE * SDF_VIEWS_PROBE_RATE);
static const uint SdfProbeGroupCells = (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE);
// A cell's gathers at most: its representative's and its extras'.
static const uint SdfProbeCellJobs = (1u + SdfViewsProbeExtras);
// The group's cells with the ring of cells about them, whose representatives the group's pixels blend.
static const uint SdfProbeRingEdge = (SDF_VISIBILITY_GROUP_EDGE + 2u);
static const uint SdfProbeRingCells = (SdfProbeRingEdge * SdfProbeRingEdge);

// The group's gathers: each names its cell's lane in the group in bits 0 to 5, its pixel's place in the cell in bits 6 to
// 9, and, for an extra, one more than its place among the cell's extras in bits 10 to 11 (zero for the representative).
groupshared uint sdfProbeJobs[SdfProbeGroupCells * SdfProbeCellJobs];
groupshared uint sdfProbeJobCount;
// Each cell's state for its representative's record: the representative's place in bits 0 to 7 and the extras' count in
// bits 8 to 15.
groupshared uint sdfProbeCellState[SdfProbeGroupCells];
// The group's extras: how many its cells hold, each cell's first among them, and the pool slot of the group's first, or
// SdfProbeNoExtras for a group the pool has no room for, whose cells then keep none.
groupshared uint sdfProbeExtraCount;
groupshared uint sdfProbeCellExtras[SdfProbeGroupCells];
groupshared uint sdfProbeExtraBase;
static const uint SdfProbeNoExtras = 0xFFFFFFFFu;
// The representatives of the group's cells and its ring, a row of SdfProbeRingEdge cells from the cell before the
// group's first: each one's surface point with one in W where the cell holds one, and its geometric normal, decoded once
// for the sixteen pixels of each of the four cells that weigh it.
groupshared float4 sdfProbeRingPoint[SdfProbeRingCells];
groupshared float3 sdfProbeRingNormal[SdfProbeRingCells];
groupshared uint sdfProbeRingPlace[SdfProbeRingCells];

// Whether a pixel shades with the irradiance volume: a hit of an ordinary material in a view that shades finally, or any
// hit under the indirect debug view, which shows the volume's light on every surface, or the shadow debug view, which
// shows the key light's visibility where the probes answer it (sdfDebugKeyShadow).
bool sdfViewsProbesWanted(int viewMode, int material) {
    return (((material < SDF_SCREEN_MATERIAL) && worldFinalShadingMode(viewMode)) || (viewMode == SDF_DEBUG_VIEW_INDIRECT)
        || (viewMode == SDF_DEBUG_VIEW_SHADOW));
}

bool sdfProbeWantedReceiver(ViewportData view, uint2 pixel, uint viewIndex, int viewMode, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance);

// The surface point, the geometric normal (and its packed word) and the metres the pixel spans at its hit, formed exactly
// as the views stage forms them.
void sdfProbeReceiver(ViewportData view, uint2 pixel, uint viewIndex, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance) {
#if defined(SDF_GLASS_PROBES_PASS)
    sdfProbeWantedReceiver(view, pixel, viewIndex, 0, surfacePoint, normal, packedNormal, tolerance);
#else
    SdfPixel p = sdfPixelAt(view, pixel, viewIndex);
    uint record = worldVisibilityRecord(pixel, viewIndex);
    float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);

    surfacePoint = sdfPixelSurfacePoint(p, t);
    packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance((p.pixelFootprint * t), abs(dot(p.rayDirection, normal)));
#endif
}
// A cell's pixels from its centre outward: the place (x + SDF_VIEWS_PROBE_RATE * y) of the pixel at `rank`, the four
// about the centre first, then the edges' middles, then the corners.
uint sdfProbeOrder(uint rank) {
    return ((((rank < 8u) ? 0x7421A965u : 0xFC30EDB8u) >> (4u * (rank & 7u))) & 15u);
}
// Whether a pixel is a hit that shades with the volume and, where it is, its receiver as sdfProbeReceiver forms it, from
// one read of its record: the test and the receiver share the record's distance.
bool sdfProbeWantedReceiver(ViewportData view, uint2 pixel, uint viewIndex, int viewMode, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance) {
#if defined(SDF_GLASS_PROBES_PASS)
    surfacePoint = 0.0;
    normal = 0.0;
    packedNormal = 0u;
    tolerance = 0.0;
    if (!sdfDebugComposesFinal(passGroup.debugMode)) { return false; }
    float t;
    if (!sdfGlassProbeFront(pixel, t, packedNormal)) { return false; }
    SdfPixel p = sdfPixelAt(view, pixel, viewIndex);
    surfacePoint = sdfPixelSurfacePoint(p, t);
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance(p.pixelFootprint * t, abs(dot(p.rayDirection, normal)));
    return true;
#else
    uint record = worldVisibilityRecord(pixel, viewIndex);
    SdfVisibility visibility = sdfLoadVisibility(record);

    surfacePoint = float3(0.0, 0.0, 0.0);
    normal = float3(0.0, 0.0, 0.0);
    packedNormal = 0u;
    tolerance = float2(0.0, 0.0);
    if (!(sdfVisibilityHit(visibility) && sdfViewsProbesWanted(viewMode, visibility.material))) {
        return false;
    }

    SdfPixel p = sdfPixelAt(view, pixel, viewIndex);

    surfacePoint = sdfPixelSurfacePoint(p, visibility.t);
    packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance((p.pixelFootprint * visibility.t), abs(dot(p.rayDirection, normal)));
    return true;
#endif
}
// Finds cell `cell`'s representative and leaves it in the ring's entry `ring`: none for a cell outside the view or with
// no pixel that wants the lookup.
void sdfProbeRepresentative(ViewportData view, uint viewIndex, int2 cell, uint2 dims, int viewMode, uint ring) {
    float4 found = float4(0.0, 0.0, 0.0, 0.0);
    float3 facing = float3(0.0, 0.0, 0.0);
    uint place = 0u;

#if !defined(SDF_VIEWS_OMIT_PROBES)
    if (all(cell >= 0) && all(cell < int2(sdfViewsProbeCells()))) {
        uint2 origin = (uint2(cell) * SDF_VIEWS_PROBE_RATE);
        // Which of the cell's pixels want the lookup, a bit a rank from the centre outward: every pixel is tested at once,
        // so a cell whose centre wants none (sky, a screen) waits on its records once rather than once a pixel.
        uint wanting = 0u;

        [unroll] for (uint rank = 0u; (rank < SdfProbeCellPixels); rank++) {
            uint candidate = sdfProbeOrder(rank);
            uint2 pixel = (origin + uint2((candidate % SDF_VIEWS_PROBE_RATE), (candidate / SDF_VIEWS_PROBE_RATE)));
            float3 surfacePoint;
            float3 normal;
            uint packedNormal;
            float2 tolerance;

            if (all(pixel < dims) && sdfProbeWantedReceiver(view, pixel, viewIndex, viewMode, surfacePoint, normal, packedNormal, tolerance)) {
                wanting |= (1u << rank);
            }
        }
        if (wanting != 0u) {
            uint2 pixel;
            float3 surfacePoint;
            float3 normal;
            uint packedNormal;
            float2 tolerance;

            place = sdfProbeOrder(firstbitlow(wanting));
            pixel = (origin + uint2((place % SDF_VIEWS_PROBE_RATE), (place / SDF_VIEWS_PROBE_RATE)));
            sdfProbeWantedReceiver(view, pixel, viewIndex, viewMode, surfacePoint, normal, packedNormal, tolerance);
            found = float4(surfacePoint, 1.0);
            facing = normal;
        }
    }
#endif
    sdfProbeRingPoint[ring] = found;
    sdfProbeRingNormal[ring] = facing;
    sdfProbeRingPlace[ring] = place;
}
// The ring's cell `ring` (0 to 35) as an offset from the group's first cell: the row before the group, the row after it,
// then the column before and the column after.
int2 sdfProbeRingCell(uint ring) {
    int edge = (int)SDF_VISIBILITY_GROUP_EDGE;

    if (ring < SdfProbeRingEdge) { return int2(((int)ring - 1), -1); }
    if (ring < (2u * SdfProbeRingEdge)) { return int2(((int)(ring - SdfProbeRingEdge) - 1), edge); }
    if (ring < ((2u * SdfProbeRingEdge) + SDF_VISIBILITY_GROUP_EDGE)) { return int2(-1, (int)(ring - (2u * SdfProbeRingEdge))); }
    return int2(edge, (int)(ring - ((2u * SdfProbeRingEdge) + SDF_VISIBILITY_GROUP_EDGE)));
}
// The ring entry of the cell at `offset` from the group's first cell, each axis from -1 to SDF_VISIBILITY_GROUP_EDGE.
uint sdfProbeRingEntry(int2 offset) {
    return (uint)(((offset.y + 1) * (int)SdfProbeRingEdge) + (offset.x + 1));
}

// A job: its cell (and the cell's lane in the lookup's group), its pixel's place in the cell, one more than its place
// among the cell's extras (zero for the representative), its pixel and its cell's record.
struct SdfProbeJob {
    uint cellLane;
    uint place;
    uint extra;
    uint2 cell;
    uint2 pixel;
    uint record;
};
SdfProbeJob sdfProbeJobAt(uint2 cell, uint place, uint extra, uint viewIndex) {
    SdfProbeJob decoded;

    decoded.cellLane = (((cell.y % SDF_VISIBILITY_GROUP_EDGE) * SDF_VISIBILITY_GROUP_EDGE) + (cell.x % SDF_VISIBILITY_GROUP_EDGE));
    decoded.place = place;
    decoded.extra = extra;
    decoded.cell = cell;
    decoded.pixel = ((cell * SDF_VIEWS_PROBE_RATE) + uint2((place % SDF_VIEWS_PROBE_RATE), (place / SDF_VIEWS_PROBE_RATE)));
    // A job's cell holds a representative, so it holds a record.
    sdfViewsProbeRecordAt(cell, viewIndex, decoded.record);
    return decoded;
}
// A job of the lookup's group from its word (sdfProbeJobs): its cell's lane in the group in bits 0 to 5, its place in
// bits 6 to 9 and its extra in bits 10 to 11.
SdfProbeJob sdfProbeJobOf(uint job, uint2 firstCell, uint viewIndex) {
    uint cellLane = (job & 63u);
    SdfProbeJob decoded = sdfProbeJobAt((firstCell + uint2((cellLane % SDF_VISIBILITY_GROUP_EDGE), (cellLane / SDF_VISIBILITY_GROUP_EDGE))), ((job >> 6u) & 15u), ((job >> 10u) & 3u), viewIndex);

    decoded.cellLane = cellLane;
    return decoded;
}
// A job of the view's misses (sdfViewsProbeMissWord), with the extras its cell's record names: its cell in bits 0 to 11
// (x) and 12 to 23 (y), its place in bits 24 to 27, its extra in bits 28 to 29 and the cell's extras in bits 30 to 31.
// Twelve bits a cell axis hold 16384 pixels.
uint sdfProbeMissEntry(SdfProbeJob job, uint extras) {
    return (job.cell.x | (job.cell.y << 12u) | (job.place << 24u) | (job.extra << 28u) | (extras << 30u));
}
SdfProbeJob sdfProbeMissJob(uint entry, uint viewIndex, out uint extras) {
    extras = (entry >> 30u);
    return sdfProbeJobAt(uint2((entry & 0xFFFu), ((entry >> 12u) & 0xFFFu)), ((entry >> 24u) & 15u), ((entry >> 28u) & 3u), viewIndex);
}
// A fresh gather as a kept one reads: its weights and share quantized as a history entry holds them
// (sdfProbeHistoryStore, sdfProbeHistoryLoad), so a slot resolves the same gather whether its job gathered or reused it.
SdfMeshProbes sdfProbeGatherQuantized(SdfMeshProbes gathered) {
    SdfMeshProbes probes = sdfMeshProbesNone();
    uint flags = sdfViewsProbesFlags(gathered);

    probes.cage = gathered.cage;
    probes.remainderCage = gathered.remainderCage;
    [unroll] for (uint corner = 0u; (corner < 16u); corner++) {
        probes.weight[corner] = (float((uint)round(saturate(gathered.weight[corner]) * 65535.0)) / 65535.0);
    }
    probes.share = (float(flags & 0xFFFFu) / 65535.0);
    probes.measured = gathered.measured;
    probes.remainderMeasured = gathered.remainderMeasured;
    return probes;
}
// The box over which a job's slot's lights are judged: SdfViewsProbeReachPixels display pixels about the job's receiver,
// along its own surface, within which every pixel that reads the slot lies.
void sdfProbeJobBox(SdfProbeJob job, ViewportData view, uint viewIndex, out float3 low, out float3 high) {
    SdfPixel p = sdfPixelAt(view, job.pixel, viewIndex);
#if defined(SDF_GLASS_PROBES_PASS)
    float t;
    uint packedNormal;

    // A job's pixel is a receiver, which holds a front face (sdfProbeWantedReceiver).
    sdfGlassProbeFront(job.pixel, t, packedNormal);
#else
    float t = asfloat(sdfVisibilityRecordBuffer[worldVisibilityRecord(job.pixel, viewIndex) + SdfVisibilityTWord]);
#endif
    float3 receiver = sdfPixelSurfacePoint(p, t);
    float3 reach = ((SdfViewsProbeReachPixels * p.pixelFootprint * max(t, 0.0)) + SDF_MESH_IRRADIANCE_NORMAL_BIAS).xxx;

    low = (receiver - reach);
    high = (receiver + reach);
}
// The box holding every job's box (sdfProbeJobBox), as ordered bits (Shared/ordered-float.hlsli) the lanes widen a wave at
// a time (Shared/wave-fold.hlsli), and the lights that box admits (sdfProbeGroupLights in sdf-views-probes.hlsli).
groupshared uint sdfProbeGroupLow[3];
groupshared uint sdfProbeGroupHigh[3];
// Every lane of the group calls it on each of the same visits, a lane with no job's box passing `holds` false.
void sdfProbeGroupWiden(float3 low, float3 high, bool holds) {
    PUCK_WAVE_FOLD_MIN(sdfProbeGroupLow[0], puckOrderedFromFloat(low.x), holds);
    PUCK_WAVE_FOLD_MIN(sdfProbeGroupLow[1], puckOrderedFromFloat(low.y), holds);
    PUCK_WAVE_FOLD_MIN(sdfProbeGroupLow[2], puckOrderedFromFloat(low.z), holds);
    PUCK_WAVE_FOLD_MAX(sdfProbeGroupHigh[0], puckOrderedFromFloat(high.x), holds);
    PUCK_WAVE_FOLD_MAX(sdfProbeGroupHigh[1], puckOrderedFromFloat(high.y), holds);
    PUCK_WAVE_FOLD_MAX(sdfProbeGroupHigh[2], puckOrderedFromFloat(high.z), holds);
}
// Marks the lights that can reach the group's box, a lane a light, striding by the group's lanes: a light not ranged
// reaches every box. The reach test (sdfLightReachesBox) only narrows as its box shrinks to a job's, so a light it refuses
// for the group's box reaches no job's.
#if !defined(SDF_PROBE_GATHERS_PASS)
void sdfProbeGroupCull(uint groupLane) {
    float3 low = float3(puckFloatFromOrdered(sdfProbeGroupLow[0]), puckFloatFromOrdered(sdfProbeGroupLow[1]), puckFloatFromOrdered(sdfProbeGroupLow[2]));
    float3 high = float3(puckFloatFromOrdered(sdfProbeGroupHigh[0]), puckFloatFromOrdered(sdfProbeGroupHigh[1]), puckFloatFromOrdered(sdfProbeGroupHigh[2]));
    uint lights = min(worldLightCount(), SdfProbeGroupLightBits);

    [loop] for (uint light = groupLane; (light < lights); light += SdfProbeGroupCells) {
        SdfLight record = sdfLights[light];

        if (!sdfLightRanged(record.Kind) || sdfLightReachesBox(record, sdfLightPlace(record), low, high, 0.0)) {
            InterlockedOr(sdfProbeGroupLights[light >> 5u], (1u << (light & 31u)));
        }
    }
}
#endif
// Resolves a job's gather into its slot: the representative's in its cell's record, with the cell's `extras` (none where
// its group kept none), or an extra's in the pool, its cell's first extra slot `firstExtra` on.
void sdfProbeStoreJob(SdfProbeJob job, SdfMeshProbes probes, ViewportData view, uint viewIndex, uint extras, uint firstExtra) {
    float3 low;
    float3 high;

    sdfProbeJobBox(job, view, viewIndex, low, high);
    // One resolve for either slot, so the kernel holds its code once.
    SdfViewsProbeSlot slot = sdfViewsProbeRecordSlot(job.record);

    if (job.extra != 0u) {
        slot = sdfViewsProbePoolSlot(firstExtra + (job.extra - 1u));
    }
    uint state = job.extra == 0u ? SdfViewsProbePresent | (extras << SdfViewsProbeExtraShift) : 0u;
    sdfViewsProbesStoreSlot(slot, probes, state, low, high);
}
// The share, zero to one, with which a receiver blends the gather of a representative of one of the four cells about it,
// which it lies at `offset` from: by how far it stands off the representative's tangent plane and how far their normals
// turn, each falling to zero over the outer half of what is allowed, so a representative leaves a pixel's blend
// gradually rather than at a step. The reuse test's reach takes no part: the four cells stand within a cell and a half
// of the pixel on the screen however far that is along a surface seen at a grazing angle, and blending them is the
// lookup's resolution there. The distance allowed off the plane is the normal bias every receiver is already pushed by,
// or a cell's pixels where those are wider, or what a smooth surface leaves its own tangent plane by over the distance
// between the two: that distance along the surface times the sine of the turn between their normals, with
// SdfProbeBlendSlope for the relief a baked surface carries. A depth edge between parallel surfaces has no turn to
// allow it, so its two sides blend only where they stand within the bias of one plane.
static const float SdfProbeBlendSlope = 0.02;
float sdfProbeBlend(float3 offset, float3 representativeNormal, float3 normal, float2 tolerance) {
    float plane = abs(dot(offset, representativeNormal));
    float along = sqrt(max((dot(offset, offset) - (plane * plane)), 0.0));
    float allowed = max(max(SdfViewsProbeReach, (float(SDF_VIEWS_PROBE_RATE) * tolerance.y)), (along * (SdfProbeBlendSlope + length(cross(normal, representativeNormal)))));
    float facing = ((dot(normal, representativeNormal) - SdfViewsProbeFacing) / (0.5 * (1.0 - SdfViewsProbeFacing)));

    return (saturate(2.0 * (1.0 - (plane / allowed))) * saturate(facing));
}
// The mix of a pixel that blends the four cells from `base`, by `weights`, which hold a positive share: each cell's share
// of their sum in seven bits, the largest never rounding to nothing.
uint sdfProbeMixOf(float4 weights) {
    uint4 shares = (uint4)round((weights / dot(weights, float4(1.0, 1.0, 1.0, 1.0))) * 127.0);

    return (SdfViewsProbeMixServed | shares.x | (shares.y << 7u) | (shares.z << 14u) | (shares.w << 21u));
}
// The shares with which a receiver at `pixel` blends the representatives of the four cells about it: each present one's
// bilinear share times sdfProbeBlend, and in `held` each present one's bilinear share alone.
float4 sdfProbeServing(uint2 pixel, uint2 firstCell, float3 surfacePoint, float3 normal, float2 tolerance, out float4 held) {
    float2 fraction;
    int2 base = (sdfViewsProbeMixBase(pixel, fraction) - int2(firstCell));
    float4 bilinear = float4(((1.0 - fraction.x) * (1.0 - fraction.y)), (fraction.x * (1.0 - fraction.y)), ((1.0 - fraction.x) * fraction.y), (fraction.x * fraction.y));
    float4 weights = float4(0.0, 0.0, 0.0, 0.0);

    held = float4(0.0, 0.0, 0.0, 0.0);
    [unroll] for (uint corner = 0u; (corner < 4u); corner++) {
        uint ring = sdfProbeRingEntry(base + int2((corner & 1u), (corner >> 1u)));
        float4 representative = sdfProbeRingPoint[ring];

        if (representative.w != 0.0) {
            held[corner] = bilinear[corner];
            weights[corner] = (bilinear[corner] * sdfProbeBlend((surfacePoint - representative.xyz), sdfProbeRingNormal[ring], normal, tolerance));
        }
    }
    return weights;
}
// Each of the group's cells' pixels that no representative about them serves, a bit a place (x + SDF_VIEWS_PROBE_RATE * y),
// which the cell's own lane takes in the order of their places.
groupshared uint sdfProbeUnserved[SdfProbeGroupCells];
// The group's pixels along each axis.
static const uint SdfProbeBlockEdge = (SDF_VISIBILITY_GROUP_EDGE * SDF_VIEWS_PROBE_RATE);

// Appends a job to the view's misses where `missed`, with its entry (sdfProbeMissEntry): a wave's lanes take their
// places with one atomic. Every lane of the wave calls it. The misses hold every job a dispatch can send
// (sdfViewsProbeMissCapacity), so none is refused.
void sdfProbeMissAppend(bool missed, uint entry) {
    uint count = WaveActiveCountBits(missed);

    if (count != 0u) {
        uint first = 0u;

        if (WaveIsFirstLane()) {
            InterlockedAdd(SDF_CHECKED(sdfViewsProbeRecordsRW, sdfViewsProbeMissWord(), SdfGlassSiteProbePoolCount), count, first);
        }
        first = (WaveReadLaneFirst(first) + WavePrefixCountBits(missed));
        if (missed && (first < sdfViewsProbeMissCapacity())) {
            SDF_CHECKED(sdfViewsProbeRecordsRW, ((sdfViewsProbeMissWord() + 1u) + first), SdfGlassSiteProbeSlotWrite) = entry;
        }
    }
}

#if defined(SDF_PROBE_GATHERS_PASS)
// The gathers kernel: sdfViewsProbeGatherGroups() groups whose lanes stride the view's misses, a job a lane, each
// gathered (sdfMeshProbesAtComplete), kept in the history where it is a representative's, and resolved into its slot. It
// holds no group state, so its lanes run apart and its registers are the gather's alone.
[numthreads(SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE, 1, 1)]
void CSMain(uint3 groupId : SV_GroupID, uint groupLane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(0u);

    // Uniform across the dispatch.
    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

    ViewportData view = worldView();
    bool keeps = sdfProbeHistoryKeeps(sdfViewsProbeHistoryRW, viewIndex);
    uint capacity = sdfViewsProbeMissCapacity();
    // At most the capacity, so each lane's loop ends within capacity / stride visits.
    uint count = min(SDF_CHECKED(sdfViewsProbeRecordsRW, sdfViewsProbeMissWord(), SdfGlassSiteProbePoolCount), capacity);
    uint stride = (sdfViewsProbeGatherGroups() * SdfProbeGroupCells);

    [loop] for (uint at = ((groupId.x * SdfProbeGroupCells) + groupLane); (at < count); at += stride) {
        uint extras;
        SdfProbeJob job = sdfProbeMissJob(SDF_CHECKED(sdfViewsProbeRecordsRW, ((sdfViewsProbeMissWord() + 1u) + at), SdfGlassSiteProbeSlotRead), viewIndex, extras);
        float3 surfacePoint;
        float3 normal;
        uint packedNormal;
        float2 tolerance;
        bool complete;
        bool windowBound;

        SDF_GLASS_BOUNDS_AT(job.pixel);
        sdfProbeReceiver(view, job.pixel, viewIndex, surfacePoint, normal, packedNormal, tolerance);

        SdfMeshProbes probes = sdfMeshProbesAtComplete(surfacePoint, normal, complete, windowBound);

#if defined(SDF_GLASS_PROBES_PASS)
        puckCountDetail(SdfGlassNearGatheredDetail, 1u, 0u, 0u, 0u, 0u);
        if (keeps && (job.extra == 0u)) {
            if (!complete) { sdfProbeHistoryReject(SdfGlassHistoryIncompleteDetail); }
            if (probes.share <= 0.0) { sdfProbeHistoryReject(SdfGlassHistoryEmptyStoreDetail); }
        }
#endif
        if (keeps && (job.extra == 0u)) {
            // A gather no probe answers names no cage to keep; an incomplete one would stand past the probe that lands.
            uint hold = sdfProbeHistoryHoldOf((surfacePoint + (normal * SDF_MESH_IRRADIANCE_NORMAL_BIAS)), windowBound);
            uint entry;

            sdfProbeHistoryEntryAt(job.cell, viewIndex, entry);
            sdfProbeHistoryStore(sdfViewsProbeHistoryRW, entry, (complete && (probes.share > 0.0)), surfacePoint, packedNormal, hold, probes);
        }
        // An extra's cell's record names its first extra slot, which the lookup wrote in the dispatch before.
        uint firstExtra = ((job.extra == 0u) ? 0u : SDF_CHECKED(sdfViewsProbeRecordsRW, sdfViewsProbeWord(job.record, SdfViewsProbeExtrasWord), SdfGlassSiteProbeRecordRead));

        sdfProbeStoreJob(job, sdfProbeGatherQuantized(probes), view, viewIndex, extras, firstExtra);
        sdfWorkTexels += 1u;
    }

    // The pass counts each gather it ran, never one it reused.
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
#else
[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint3 groupThread : SV_GroupThreadID, uint groupLane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);

    // Uniform across the group: every lane of it shares id.z.
    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

    ViewportData view = worldView();
    uint2 dims = worldViewDims(view);
    int viewMode = sdfViewMode(view);
#if defined(SDF_GLASS_PROBES_PASS)
    uint2 firstCell = sdfGlassProbeBlockCell(groupId.x);
#else
    uint2 firstCell = (groupId.xy * SDF_VISIBILITY_GROUP_EDGE);
#endif
    uint2 cell = (firstCell + groupThread.xy);

    SDF_GLASS_BOUNDS_AT((cell * SDF_VIEWS_PROBE_RATE));
    uint2 origin = (cell * SDF_VIEWS_PROBE_RATE);
    int2 local = int2(groupThread.xy);
    uint ownRecord;
    bool recorded = sdfViewsProbeRecordAt(cell, viewIndex, ownRecord);
    // Uniform across the view.
    bool keeps = sdfProbeHistoryKeeps(sdfViewsProbeHistoryRW, viewIndex);
    bool reads = sdfProbeHistoryReads(sdfViewsProbeHistory, keeps, dims, viewIndex);
    bool surveys = sdfViewsRateSurveys(viewMode);
    bool decides = sdfViewsRateDecides(viewMode);

    if (groupLane == 0u) {
        sdfProbeJobCount = 0u;
        sdfProbeExtraCount = 0u;
        sdfProbeExtraBase = SdfProbeNoExtras;
        [unroll] for (uint axis = 0u; (axis < 3u); axis++) {
            sdfProbeGroupLow[axis] = PuckOrderedHighest;
            sdfProbeGroupHigh[axis] = PuckOrderedLowest;
        }
    }
    [loop] for (uint lightWord = groupLane; (lightWord < SdfProbeGroupLightWords); lightWord += SdfProbeGroupCells) {
        sdfProbeGroupLights[lightWord] = 0u;
    }
    sdfProbeUnserved[groupLane] = 0u;

    // Every cell's representative: each lane its own cell's, and the first lanes a cell of the ring each, through one call
    // site so the kernel holds the search once.
    [loop] for (uint searched = 0u; (searched < 2u); searched++) {
        int2 offset = ((searched == 0u) ? local : sdfProbeRingCell(groupLane));

        if ((searched == 0u) || (groupLane < (SdfProbeRingCells - SdfProbeGroupCells))) {
            sdfProbeRepresentative(view, viewIndex, (int2(firstCell) + offset), dims, viewMode, sdfProbeRingEntry(offset));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // Every pixel's mix, a lane a pixel: each round takes two rows of the group's pixels, a row a half of the group, so
    // the group's loads and stores run along rows of the records and mixes rather than down a cell a lane. A pixel no
    // representative about it serves is marked for its cell's own lane, which takes its extras below.
    [loop] for (uint round = 0u; (round < SdfProbeCellPixels); round++) {
        uint2 offset = uint2((groupLane % SdfProbeBlockEdge), ((round * (SdfProbeGroupCells / SdfProbeBlockEdge)) + (groupLane / SdfProbeBlockEdge)));
        uint2 pixel = ((firstCell * SDF_VIEWS_PROBE_RATE) + offset);
        uint2 inGroup = (offset / SDF_VIEWS_PROBE_RATE);
        uint2 pixelCell = (firstCell + inGroup);
        uint pixelRecord;

        SDF_GLASS_BOUNDS_AT(pixel);
        if (all(pixel < dims) && all(pixelCell < sdfViewsProbeCells()) && sdfViewsProbeRecordAt(pixelCell, viewIndex, pixelRecord)
            && sdfViewsRateTileShades(surveys, decides, viewIndex, int2(pixel / SDF_VISIBILITY_GROUP_EDGE))) {
            uint mix = 0u;
            bool unserved = false;
            float3 surfacePoint;
            float3 normal;
            uint packedNormal;
            float2 tolerance;

            // A cell with no representative holds no pixel that wants the lookup.
            if ((sdfProbeRingPoint[sdfProbeRingEntry(int2(inGroup))].w != 0.0)
                && sdfProbeWantedReceiver(view, pixel, viewIndex, viewMode, surfacePoint, normal, packedNormal, tolerance)) {
                float4 held;
                float4 weights = sdfProbeServing(pixel, firstCell, surfacePoint, normal, tolerance, held);

                unserved = !(dot(weights, float4(1.0, 1.0, 1.0, 1.0)) > 1.0e-4);
                mix = (unserved ? 0u : sdfProbeMixOf(weights));
            }
            if (unserved) {
                uint2 inCell = (offset % SDF_VIEWS_PROBE_RATE);

                InterlockedOr(sdfProbeUnserved[(inGroup.y * SDF_VISIBILITY_GROUP_EDGE) + inGroup.x], (1u << ((inCell.y * SDF_VIEWS_PROBE_RATE) + inCell.x)));
            } else {
                uint mixWord;

                // The cell holds a record, so each of its pixels holds a mix beside it.
                sdfViewsProbeMixWordAt(pixel, viewIndex, mixWord);
                SDF_CHECKED(sdfViewsProbeRecordsRW, mixWord, SdfGlassSiteProbeMixWrite) = mix;
            }
        }
    }
    SDF_GLASS_BOUNDS_AT(origin);
    GroupMemoryBarrierWithGroupSync();

    if (all(origin < dims) && all(cell < sdfViewsProbeCells()) && recorded) {
        uint own = sdfProbeRingEntry(local);
        bool present = (sdfProbeRingPoint[own].w != 0.0);
        uint lane = sdfProbeRingPlace[own];
        uint unserved = sdfProbeUnserved[groupLane];
        // The cell's extras: how many, each one's pixel's place in four bits, and each one's receiver.
        uint extras = 0u;
        uint extraPlaces = 0u;
        float3 extraPoint[SdfViewsProbeExtras] = { float3(0.0, 0.0, 0.0), float3(0.0, 0.0, 0.0), float3(0.0, 0.0, 0.0) };
        float3 extraNormal[SdfViewsProbeExtras] = { float3(0.0, 0.0, 0.0), float3(0.0, 0.0, 0.0), float3(0.0, 0.0, 0.0) };

        // The cell's unserved pixels in the order of their places: each joins an extra of the cell it is compatible
        // with, a new one while the cell has room, or blends the cells about it by their bilinear shares alone.
        [loop] for (uint visit = 0u; ((visit < SdfProbeCellPixels) && (unserved != 0u)); visit++) {
            uint place = firstbitlow(unserved);
            uint2 pixel = (origin + uint2((place % SDF_VIEWS_PROBE_RATE), (place / SDF_VIEWS_PROBE_RATE)));
            float3 surfacePoint;
            float3 normal;
            uint packedNormal;
            float2 tolerance;
            float4 held;
            uint extra = SdfViewsProbeExtras;
            uint mixWord;

            unserved &= (unserved - 1u);
            // An unserved pixel wants the lookup (the mix above).
            sdfProbeWantedReceiver(view, pixel, viewIndex, viewMode, surfacePoint, normal, packedNormal, tolerance);
            sdfProbeServing(pixel, firstCell, surfacePoint, normal, tolerance, held);
            [unroll] for (uint candidate = 0u; (candidate < SdfViewsProbeExtras); candidate++) {
                if ((extra == SdfViewsProbeExtras) && (candidate < extras)
                    && sdfViewsProbesCompatible((surfacePoint - extraPoint[candidate]), extraNormal[candidate], normal, tolerance)) {
                    extra = candidate;
                }
            }
            if ((extra == SdfViewsProbeExtras) && (extras < SdfViewsProbeExtras)) {
                extra = extras;
                [unroll] for (uint added = 0u; (added < SdfViewsProbeExtras); added++) {
                    if (added == extras) {
                        extraPoint[added] = surfacePoint;
                        extraNormal[added] = normal;
                    }
                }
                extraPlaces |= (place << (4u * extras));
                extras++;
            }
            // The cell holds a record, so each of its pixels holds a mix beside it.
            sdfViewsProbeMixWordAt(pixel, viewIndex, mixWord);
            SDF_CHECKED(sdfViewsProbeRecordsRW, mixWord, SdfGlassSiteProbeMixWrite) =
                ((extra < SdfViewsProbeExtras) ? (SdfViewsProbeMixServed | SdfViewsProbeMixExtra | extra) : sdfProbeMixOf(held));
        }

        if (!present) {
            sdfViewsProbesStoreEmpty(ownRecord);
            if (keeps) {
                uint entry;

                sdfProbeHistoryEntryAt(cell, viewIndex, entry);
                sdfProbeHistoryStore(sdfViewsProbeHistoryRW, entry, false, float3(0.0, 0.0, 0.0), 0u, 0u, sdfMeshProbesNone());
            }
        } else {
            uint first;

            InterlockedAdd(sdfProbeJobCount, (1u + extras), first);
            sdfProbeCellState[groupLane] = (lane | (extras << 8u));
            sdfProbeCellExtras[groupLane] = 0u;
            if (extras != 0u) {
                uint firstExtra;

                InterlockedAdd(sdfProbeExtraCount, extras, firstExtra);
                sdfProbeCellExtras[groupLane] = firstExtra;
            }
            sdfProbeJobs[first] = (groupLane | (lane << 6u));
            [loop] for (uint extra = 0u; extra < extras; extra++) {
                sdfProbeJobs[(first + 1u) + extra] = (groupLane | (((extraPlaces >> (4u * extra)) & 15u) << 6u) | ((extra + 1u) << 10u));
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // The group takes its extras' pool slots together, so its cells' slots are adjacent and one lane counts them.
    if ((groupLane == 0u) && (sdfProbeExtraCount != 0u)) {
        uint taken;

        InterlockedAdd(SDF_CHECKED(sdfViewsProbeRecordsRW, sdfViewsProbePoolWord(), SdfGlassSiteProbePoolCount), sdfProbeExtraCount, taken);
        if ((taken + sdfProbeExtraCount) <= sdfViewsProbePoolCapacity()) {
            sdfProbeExtraBase = taken;
        } else {
            puckCountDetail(SdfViewsProbeNoExtrasDetail, 1u, sdfProbeExtraCount, 0u, 0u, 0u);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    uint jobs = sdfProbeJobCount;

    // Each cell holding a representative names the pool slot of its first extra in its record before any of its jobs
    // resolves, here or in the gathers kernel (sdfProbeStoreJob); a group the pool has no room for names none.
    if (all(origin < dims) && all(cell < sdfViewsProbeCells()) && recorded && (sdfProbeRingPoint[sdfProbeRingEntry(local)].w != 0.0)) {
        sdfViewsProbesStoreExtras(ownRecord, ((sdfProbeExtraBase == SdfProbeNoExtras) ? 0u : (sdfProbeExtraBase + sdfProbeCellExtras[groupLane])));
    }

    // Every job's box widens the group's, before any job's slot judges its lights against the lights the group's box
    // admits (sdfProbeGroupCull). The visits are uniform across the group, as the jobs' below are, so every lane reaches
    // each widening's wave fold.
    [loop] for (uint widen = 0u; and((widen < SdfProbeCellJobs), ((widen * SdfProbeGroupCells) < jobs)); widen++) {
        uint boxed = ((widen * SdfProbeGroupCells) + groupLane);
        float3 low = float3(0.0, 0.0, 0.0);
        float3 high = float3(0.0, 0.0, 0.0);

        if (boxed < jobs) {
            sdfProbeJobBox(sdfProbeJobOf(sdfProbeJobs[boxed], firstCell, viewIndex), view, viewIndex, low, high);
        }
        sdfProbeGroupWiden(low, high, (boxed < jobs));
    }
    GroupMemoryBarrierWithGroupSync();
    // The lights the group's box admits, marked before any job's slot judges its own.
    if (jobs != 0u) {
        sdfProbeGroupCull(groupLane);
    }
    GroupMemoryBarrierWithGroupSync();

    // The jobs a lane at a time, striding by the group's lanes: a preceding entry serves a job's gather, which the lane
    // resolves into its slot at once, or the job joins the view's misses, which the gathers kernel gathers and resolves.
    // A group of the pool has no room for keeps no extra, so its extras' jobs store nothing and are dropped here. The
    // visits are uniform across the group (`jobs` is read after a barrier), so each one's wave count meets every lane.
    uint base = sdfProbeExtraBase;

    [loop] for (uint visit = 0u; and((visit < SdfProbeCellJobs), ((visit * SdfProbeGroupCells) < jobs)); visit++) {
        uint at = ((visit * SdfProbeGroupCells) + groupLane);
        bool missed = false;
        uint missEntry = 0u;

        if (at < jobs) {
            SdfProbeJob job = sdfProbeJobOf(sdfProbeJobs[at], firstCell, viewIndex);
            uint extras = ((base == SdfProbeNoExtras) ? 0u : ((sdfProbeCellState[job.cellLane] >> 8u) & 0xFFu));

            if ((job.extra == 0u) || (base != SdfProbeNoExtras)) {
                float3 surfacePoint;
                float3 normal;
                uint packedNormal;
                float2 tolerance;
                uint previous;

                sdfProbeReceiver(view, job.pixel, viewIndex, surfacePoint, normal, packedNormal, tolerance);
                // A view that reads no history sends every gather to the misses.
                if (reads && sdfProbeHistoryFind(sdfViewsProbeHistory, viewIndex, surfacePoint, normal, tolerance, previous)) {
#if defined(SDF_GLASS_PROBES_PASS)
                    puckCountDetail(SdfGlassNearReusedDetail, 1u, 0u, 0u, 0u, 0u);
#endif
                    if (job.extra == 0u) {
                        uint entry;

                        sdfProbeHistoryEntryAt(job.cell, viewIndex, entry);
                        sdfProbeHistoryCarry(sdfViewsProbeHistory, sdfViewsProbeHistoryRW, entry, previous);
                    }
                    // The group's own memory names the cell's first extra slot: the record's copy is another lane's write.
                    sdfProbeStoreJob(job, sdfProbeHistoryLoad(sdfViewsProbeHistory, previous), view, viewIndex, extras, (base + sdfProbeCellExtras[job.cellLane]));
                } else {
                    if (!reads) { sdfProbeHistoryReject(SdfGlassHistoryCameraDetail); }
                    missed = true;
                    missEntry = sdfProbeMissEntry(job, extras);
                }
            }
        }
        sdfProbeMissAppend(missed, missEntry);
    }
}
#endif
