// The probe lookup pass (SdfWorldPackage.Parts.ViewsProbes): one invocation a cell of SDF_VIEWS_PROBE_RATE by
// SDF_VIEWS_PROBE_RATE pixels of the render extent, in 8x8 groups. Each cell's representative is its first pixel, from
// the cell's centre outward, whose hit shades with the volume (sdfViewsProbesWanted); a group finds its own cells' and
// those of the ring of cells about it, each the same function of the visibility records whichever group asks. Each
// invocation then writes its cell's pixels' mixes (sdf-views-probes.hlsli): a pixel's shares of the representatives of
// the four cells about it, each cell's bilinear share weighed by how nearly the pixel lies on the representative's
// surface (sdfProbeBlend), or, for a pixel none of them serves, one of the cell's extras, a gather of its own that the
// cell's later unserved pixels compatible with it share.
// The group then runs every gather its cells asked for as one list, a gather a lane: the view first reuses its
// preceding render's gather where one stands for the receiver (sdf-probe-history.hlsli), and the gathers no entry
// serves run as a second list, so a cell of foliage with four gathers costs the group four lanes rather than one lane
// four gathers while its neighbours wait. Either way a job's gather lands in group memory, and one last list resolves
// every job's into a slot, a job a lane: the representative's in its cell's record and every extra's in the pool, which
// views reads in place of gathering. The kernel therefore holds the resolve once, and a lane that reused a gather
// resolves beside one that gathered. Each representative's gather is written into the history for the next render.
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
#include "Shared/ordered-float.hlsli"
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
// A cell's gathers at most: its representative plus one extra (enough to separate any two-surface depth edge,
// silhouette, or corner inside a 4x4 cell without running 3 uncached foliage gathers per frame; halves SMEM).
static const uint SdfProbeCellExtras = 1u;
static const uint SdfProbeCellJobs = (1u + SdfProbeCellExtras);
// The group's cells with the ring of cells about them, whose representatives the group's pixels blend.
static const uint SdfProbeRingEdge = (SDF_VISIBILITY_GROUP_EDGE + 2u);
static const uint SdfProbeRingCells = (SdfProbeRingEdge * SdfProbeRingEdge);

// The group's gathers: each names its cell's lane in the group in bits 0 to 5, its pixel's place in the cell in bits 6 to
// 9, and, for an extra, one more than its place among the cell's extras in bits 10 to 11 (zero for the representative).
groupshared uint sdfProbeJobs[SdfProbeGroupCells * SdfProbeCellJobs];
groupshared uint sdfProbeJobCount;
// The gathers no preceding entry served, each its place in sdfProbeJobs.
groupshared uint sdfProbeMisses[SdfProbeGroupCells * SdfProbeCellJobs];
groupshared uint sdfProbeMissCount;
// Each job's gather, as a history entry holds one (sdf-probe-history.hlsli): its two cages, its sixteen UNORM16 weights
// in eight words, then its share and measured flags (sdfViewsProbesFlags).
static const uint SdfProbeGatherWords = 11u;
groupshared uint sdfProbeGathers[(SdfProbeGroupCells * SdfProbeCellJobs) * SdfProbeGatherWords];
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
// Packed octahedral normal word (400 B vs 1200 B for float3).
groupshared uint sdfProbeRingNormal[SdfProbeRingCells];
groupshared uint sdfProbeRingPlace[SdfProbeRingCells];

// Whether a pixel shades with the irradiance volume: a hit of an ordinary material in a view that shades finally, or any
// hit under the indirect debug view, which shows the volume's light on every surface, or the shadow debug view, which
// shows the key light's visibility where the probes answer it (sdfDebugKeyShadow).
bool sdfViewsProbesWanted(int viewMode, int material) {
    return (((material < SDF_SCREEN_MATERIAL) && worldFinalShadingMode(viewMode)) || (viewMode == SDF_DEBUG_VIEW_INDIRECT)
        || (viewMode == SDF_DEBUG_VIEW_SHADOW));
}

bool sdfProbeWantedReceiver(ViewportData view, uint2 pixel, uint viewIndex, int viewMode, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance);

// The surface point, the geometric normal (and its packed word), the pixel's footprint at the hit, and the reuse tolerances,
// formed exactly as the views stage forms them.
void sdfProbeReceiverBox(ViewportData view, uint2 pixel, uint viewIndex, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance, out float3 low, out float3 high) {
#if defined(SDF_GLASS_PROBES_PASS)
    sdfProbeWantedReceiver(view, pixel, viewIndex, 0, surfacePoint, normal, packedNormal, tolerance);
    float footprint = 0.0;
    float gt;
    uint gn;
    if (sdfGlassProbeFront(pixel, gt, gn)) {
        footprint = (sdfPixelAt(view, pixel, viewIndex).pixelFootprint * max(gt, 0.0));
    }
    float3 reach = ((SdfViewsProbeReachPixels * footprint) + SDF_MESH_IRRADIANCE_NORMAL_BIAS).xxx;
    low = (surfacePoint - reach);
    high = (surfacePoint + reach);
#else
    SdfPixel p = sdfPixelAt(view, pixel, viewIndex);
    uint record = worldVisibilityRecord(pixel, viewIndex);
    float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);

    surfacePoint = sdfPixelSurfacePoint(p, t);
    packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance((p.pixelFootprint * t), abs(dot(p.rayDirection, normal)));
    float3 reach = ((SdfViewsProbeReachPixels * p.pixelFootprint * max(t, 0.0)) + SDF_MESH_IRRADIANCE_NORMAL_BIAS).xxx;
    low = (surfacePoint - reach);
    high = (surfacePoint + reach);
#endif
}
void sdfProbeReceiver(ViewportData view, uint2 pixel, uint viewIndex, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance) {
    float3 low;
    float3 high;

    sdfProbeReceiverBox(view, pixel, viewIndex, surfacePoint, normal, packedNormal, tolerance, low, high);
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
// Lightweight receiver query for representative search and the 16-pixel mix loop using a hoisted linear ray basis.
bool sdfProbeWantedReceiverBasis(ViewportData view, float3 baseDir, float3 stepX, float3 stepY, float footprint, uint2 pixel,
    uint viewIndex, int viewMode, out float3 surfacePoint, out float3 normal, out uint packedNormal, out float2 tolerance) {
#if defined(SDF_GLASS_PROBES_PASS)
    surfacePoint = 0.0;
    normal = 0.0;
    packedNormal = 0u;
    tolerance = 0.0;
    if (!sdfDebugComposesFinal(passGroup.debugMode)) { return false; }
    float t;
    if (!sdfGlassProbeFront(pixel, t, packedNormal)) { return false; }
    float2 coord = (float2(pixel) + 0.5);
    float3 rayDir = normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY));
    surfacePoint = (view.position.xyz + (rayDir * t));
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance((footprint * t), abs(dot(rayDir, normal)));
    return true;
#else
    uint record = worldVisibilityRecord(pixel, viewIndex);
    uint identity = sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord];

    surfacePoint = float3(0.0, 0.0, 0.0);
    normal = float3(0.0, 0.0, 0.0);
    packedNormal = 0u;
    tolerance = float2(0.0, 0.0);
    if (sdfVisibilityKind(identity) == SDF_VISIBILITY_KIND_BACKGROUND) {
        return false;
    }
    int material = asint(sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask);
    if (!sdfViewsProbesWanted(viewMode, material)) {
        return false;
    }
    float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);
    float2 coord = (float2(pixel) + 0.5);
    float3 rayDir = normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY));

    surfacePoint = (view.position.xyz + (rayDir * t));
    packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    normal = sdfVisibilityUnpackNormal(packedNormal);
    tolerance = sdfViewsProbeTolerance((footprint * t), abs(dot(rayDir, normal)));
    return true;
#endif
}
bool sdfProbeRepresentativeAt(ViewportData view, float3 baseDir, float3 stepX, float3 stepY, uint2 pixel, uint viewIndex,
    int viewMode, out float3 surfacePoint, out uint packedNormal) {
#if defined(SDF_GLASS_PROBES_PASS)
    surfacePoint = 0.0;
    packedNormal = 0u;
    if (!sdfDebugComposesFinal(passGroup.debugMode)) { return false; }
    float t;
    if (!sdfGlassProbeFront(pixel, t, packedNormal)) { return false; }
    float2 coord = (float2(pixel) + 0.5);
    surfacePoint = (view.position.xyz + (normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY)) * t));
    return true;
#else
    uint record = worldVisibilityRecord(pixel, viewIndex);
    uint identity = sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord];

    surfacePoint = float3(0.0, 0.0, 0.0);
    packedNormal = 0u;
    if (sdfVisibilityKind(identity) == SDF_VISIBILITY_KIND_BACKGROUND) {
        return false;
    }
    int material = asint(sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask);
    if (!sdfViewsProbesWanted(viewMode, material)) {
        return false;
    }
    float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);
    float2 coord = (float2(pixel) + 0.5);

    surfacePoint = (view.position.xyz + (normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY)) * t));
    packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    return true;
#endif
}
// Finds cell `cell`'s representative and leaves it in the ring's entry `ring`: none for a cell outside the view or with
// no pixel that wants the lookup.
void sdfProbeRepresentative(ViewportData view, float3 baseDir, float3 stepX, float3 stepY, uint viewIndex, int2 cell, uint2 dims, int viewMode, uint ring) {
    float4 found = float4(0.0, 0.0, 0.0, 0.0);
    uint facing = SDF_VISIBILITY_ZERO_NORMAL;
    uint place = 0u;

#if !defined(SDF_VIEWS_OMIT_PROBES)
    if (all(cell >= 0) && all(cell < int2(sdfViewsProbeCells()))) {
        uint2 origin = (uint2(cell) * SDF_VIEWS_PROBE_RATE);

        [loop] for (uint rank = 0u; ((rank < SdfProbeCellPixels) && (found.w == 0.0)); rank++) {
            uint candidate = sdfProbeOrder(rank);
            uint2 pixel = (origin + uint2((candidate % SDF_VIEWS_PROBE_RATE), (candidate / SDF_VIEWS_PROBE_RATE)));
            float3 surfacePoint;
            uint packedNormal;

            if (all(pixel < dims) && sdfProbeRepresentativeAt(view, baseDir, stepX, stepY, pixel, viewIndex, viewMode, surfacePoint, packedNormal)) {
                found = float4(surfacePoint, 1.0);
                facing = packedNormal;
                place = candidate;
            }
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

// A job's cell, pixel and record.
struct SdfProbeJob {
    uint cellLane;
    uint extra;
    uint2 cell;
    uint2 pixel;
    uint record;
};
SdfProbeJob sdfProbeJobOf(uint job, uint2 firstCell, uint viewIndex) {
    SdfProbeJob decoded;
    uint place = ((job >> 6u) & 15u);

    decoded.cellLane = (job & 63u);
    decoded.extra = ((job >> 10u) & 3u);
    decoded.cell = (firstCell + uint2((decoded.cellLane % SDF_VISIBILITY_GROUP_EDGE), (decoded.cellLane / SDF_VISIBILITY_GROUP_EDGE)));
    decoded.pixel = ((decoded.cell * SDF_VIEWS_PROBE_RATE) + uint2((place % SDF_VIEWS_PROBE_RATE), (place / SDF_VIEWS_PROBE_RATE)));
    // A job's cell holds a representative, so it holds a record.
    sdfViewsProbeRecordAt(decoded.cell, viewIndex, decoded.record);
    return decoded;
}
// Leaves job `at`'s gather in group memory, its weights quantized as a history entry holds them.
void sdfProbeGatherKeep(uint at, SdfMeshProbes probes) {
    uint first = (at * SdfProbeGatherWords);

    sdfProbeGathers[first] = probes.cage;
    sdfProbeGathers[first + 1u] = probes.remainderCage;
    [unroll] for (uint pair = 0u; (pair < 8u); pair++) {
        uint low = (uint)round(saturate(probes.weight[2u * pair]) * 65535.0);
        uint high = (uint)round(saturate(probes.weight[(2u * pair) + 1u]) * 65535.0);

        sdfProbeGathers[(first + 2u) + pair] = (low | (high << 16u));
    }
    sdfProbeGathers[first + 10u] = sdfViewsProbesFlags(probes);
}
// Leaves in job `at`'s place the gather preceding entry `previous` of `history` holds, word for word.
void sdfProbeGatherCarry(uint at, StructuredBuffer<uint> history, uint previous) {
    uint first = (at * SdfProbeGatherWords);

    [loop] for (uint word = 0u; (word < 10u); word++) {
        sdfProbeGathers[first + word] = sdfProbeHistoryRead(history, previous, (SdfProbeHistoryGatherWord + word));
    }
    sdfProbeGathers[first + 10u] = (sdfProbeHistoryRead(history, previous, SdfProbeHistoryFlagsWord) & ((1u << SdfProbeHistoryHoldShift) - 1u));
}
// Job `at`'s gather from group memory.
SdfMeshProbes sdfProbeGatherOf(uint at) {
    SdfMeshProbes probes = sdfMeshProbesNone();
    uint first = (at * SdfProbeGatherWords);
    uint flags = sdfProbeGathers[first + 10u];

    probes.cage = sdfProbeGathers[first];
    probes.remainderCage = sdfProbeGathers[first + 1u];
    [unroll] for (uint pair = 0u; (pair < 8u); pair++) {
        uint word = sdfProbeGathers[(first + 2u) + pair];

        probes.weight[2u * pair] = (float(word & 0xFFFFu) / 65535.0);
        probes.weight[(2u * pair) + 1u] = (float(word >> 16u) / 65535.0);
    }
    probes.share = (float(flags & 0xFFFFu) / 65535.0);
    probes.measured = ((flags & SdfViewsProbeMeasured) != 0u);
    probes.remainderMeasured = ((flags & SdfViewsProbeRemainderMeasured) != 0u);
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
// The box holding every job's box (sdfProbeJobBox), as ordered bits (Shared/ordered-float.hlsli) each lane widens with
// atomics, and the lights that box admits (sdfProbeGroupLights in sdf-views-probes.hlsli).
groupshared uint sdfProbeGroupLow[3];
groupshared uint sdfProbeGroupHigh[3];
void sdfProbeGroupWiden(float3 low, float3 high) {
    uint lx = WaveActiveMin(puckOrderedFromFloat(low.x));
    uint ly = WaveActiveMin(puckOrderedFromFloat(low.y));
    uint lz = WaveActiveMin(puckOrderedFromFloat(low.z));
    uint hx = WaveActiveMax(puckOrderedFromFloat(high.x));
    uint hy = WaveActiveMax(puckOrderedFromFloat(high.y));
    uint hz = WaveActiveMax(puckOrderedFromFloat(high.z));

    if (WaveIsFirstLane()) {
        InterlockedMin(sdfProbeGroupLow[0], lx);
        InterlockedMin(sdfProbeGroupLow[1], ly);
        InterlockedMin(sdfProbeGroupLow[2], lz);
        InterlockedMax(sdfProbeGroupHigh[0], hx);
        InterlockedMax(sdfProbeGroupHigh[1], hy);
        InterlockedMax(sdfProbeGroupHigh[2], hz);
    }
}
// Marks the lights that can reach the group's box, a lane a light, striding by the group's lanes: a light not ranged
// reaches every box. The reach test (sdfLightReachesBox) only narrows as its box shrinks to a job's, so a light it refuses
// for the group's box reaches no job's.
void sdfProbeGroupCull(uint groupLane) {
    float3 low = float3(puckFloatFromOrdered(sdfProbeGroupLow[0]), puckFloatFromOrdered(sdfProbeGroupLow[1]), puckFloatFromOrdered(sdfProbeGroupLow[2]));
    float3 high = float3(puckFloatFromOrdered(sdfProbeGroupHigh[0]), puckFloatFromOrdered(sdfProbeGroupHigh[1]), puckFloatFromOrdered(sdfProbeGroupHigh[2]));
    uint lights = min(worldLightCount(), SdfProbeGroupLightBits);

    [loop] for (uint chunk = 0u; (chunk < lights); chunk += SdfProbeGroupCells) {
        uint light = (chunk + groupLane);
        uint bit = 0u;

        if (light < lights) {
            SdfLight record = sdfLights[light];

            if (!sdfLightRanged(record.Kind) || sdfLightReachesBox(record, sdfLightPlace(record), low, high, 0.0)) {
                bit = (1u << (light & 31u));
            }
        }
        uint wIdx = (light >> 5u);
        uint baseWord = (chunk >> 5u);

        [unroll] for (uint sub = 0u; (sub < 2u); sub++) {
            if (wIdx == (baseWord + sub)) {
                uint wb = WaveActiveBitOr(bit);
                if ((wb != 0u) && WaveIsFirstLane()) {
                    InterlockedOr(sdfProbeGroupLights[baseWord + sub], wb);
                }
            }
        }
    }
}
// Resolves a job's gather into its slot: the representative's in its cell's record, or an extra's in the pool. A group
// the pool has no room for stores no extra, and its records name none.
void sdfProbeStoreJob(SdfProbeJob job, SdfMeshProbes probes, ViewportData view, uint viewIndex) {
    uint state = sdfProbeCellState[job.cellLane];
    uint extras = ((state >> 8u) & 0xFFu);
    uint base = sdfProbeExtraBase;
    uint first = ((base == SdfProbeNoExtras) ? 0u : (base + sdfProbeCellExtras[job.cellLane]));
    float3 low;
    float3 high;

    sdfProbeJobBox(job, view, viewIndex, low, high);
    // One sdfViewsProbesStoreSlot call site avoids inlining the full cube + light-walk store loop twice.
    if ((job.extra == 0u) || (base != SdfProbeNoExtras)) {
        SdfViewsProbeSlot slot;
        uint slotState;
        if (job.extra == 0u) {
            uint keptExtras = ((base == SdfProbeNoExtras) ? 0u : extras);
            slot = sdfViewsProbeRecordSlot(job.record);
            slotState = (((state & 0xFFu) << SdfViewsProbeLaneShift) | SdfViewsProbePresent | (keptExtras << SdfViewsProbeExtraShift));
        } else {
            slot = sdfViewsProbePoolSlot(first + (job.extra - 1u));
            slotState = 0u;
        }
        sdfViewsProbesStoreSlot(slot, probes, slotState, low, high);
        if (job.extra == 0u) {
            SDF_CHECKED(sdfViewsProbeRecordBuffer, sdfViewsProbeWord(job.record, SdfViewsProbeExtrasWord), SdfGlassSiteProbeRecordWrite) = first;
        }
    }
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

    if (groupLane == 0u) {
        sdfProbeJobCount = 0u;
        sdfProbeMissCount = 0u;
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

    float2 invDims = (1.0 / float2(dims));
    float tanHalfFov = view.right.w;
    float aspect = view.up.w;
    float3 baseDir = ((view.forward.xyz + (((-aspect * tanHalfFov) + view.lens.y) * view.right.xyz)) + ((tanHalfFov + view.lens.z) * view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invDims.x) * view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invDims.y) * view.up.xyz);
    float footprint = ((2.0 * tanHalfFov) * invDims.y);

    // Every cell's representative: each lane its own cell's, and the first lanes a cell of the ring each.
    sdfProbeRepresentative(view, baseDir, stepX, stepY, viewIndex, int2(cell), dims, viewMode, sdfProbeRingEntry(local));
    if (groupLane < (SdfProbeRingCells - SdfProbeGroupCells)) {
        int2 ring = sdfProbeRingCell(groupLane);

        sdfProbeRepresentative(view, baseDir, stepX, stepY, viewIndex, (int2(firstCell) + ring), dims, viewMode, sdfProbeRingEntry(ring));
    }
    GroupMemoryBarrierWithGroupSync();
    bool cellActive = (all(origin < dims) && all(cell < sdfViewsProbeCells()) && recorded);
    bool cellPresent = false;
    uint cellLanePlace = 0u;
    uint cellExtras = 0u;
    uint cellExtraPlaces = 0u;

    if (cellActive) {
        uint own = sdfProbeRingEntry(local);
        bool present = (sdfProbeRingPoint[own].w != 0.0);
        uint lane = sdfProbeRingPlace[own];
        // The cell's extras: how many and each one's pixel's place in four bits. Their positions and packed normals
        // reuse sdfProbeGathers (idle until after the group barrier below: 64 * 3 * 4 = 768 <= 2816 words), freeing
        // 18 live VGPRs across the 16-pixel mix loop.
        uint extras = 0u;
        uint extraPlaces = 0u;
        uint extraLdsBase = (groupLane * (SdfProbeCellExtras * 4u));

        [loop] for (uint place = 0u; place < SdfProbeCellPixels; place++) {
            uint2 pixel = (origin + uint2((place % SDF_VIEWS_PROBE_RATE), (place / SDF_VIEWS_PROBE_RATE)));

            if (any(pixel >= dims)) {
                continue;
            }

            uint mix = 0u;
            float3 surfacePoint;
            float3 normal;
            uint packedNormal;
            float2 tolerance;

            // A cell with no representative holds no pixel that wants the lookup.
            if (present && sdfProbeWantedReceiverBasis(view, baseDir, stepX, stepY, footprint, pixel, viewIndex, viewMode, surfacePoint, normal, packedNormal, tolerance)) {
                float2 fraction;
                int2 base = (sdfViewsProbeMixBase(pixel, fraction) - int2(firstCell));
                float4 bilinear = float4(((1.0 - fraction.x) * (1.0 - fraction.y)), (fraction.x * (1.0 - fraction.y)), ((1.0 - fraction.x) * fraction.y), (fraction.x * fraction.y));
                float4 weights = float4(0.0, 0.0, 0.0, 0.0);
                float4 held = float4(0.0, 0.0, 0.0, 0.0);

                [unroll] for (uint corner = 0u; (corner < 4u); corner++) {
                    uint ring = sdfProbeRingEntry(base + int2((corner & 1u), (corner >> 1u)));
                    float4 representative = sdfProbeRingPoint[ring];

                    if (representative.w != 0.0) {
                        uint rNormWord = sdfProbeRingNormal[ring];
                        float3 rNormal = ((rNormWord == packedNormal) ? normal : sdfVisibilityUnpackNormal(rNormWord));

                        held[corner] = bilinear[corner];
                        weights[corner] = (bilinear[corner] * sdfProbeBlend((surfacePoint - representative.xyz), rNormal, normal, tolerance));
                    }
                }
                if (dot(weights, float4(1.0, 1.0, 1.0, 1.0)) > 1.0e-4) {
                    mix = sdfProbeMixOf(weights);
                } else {
                    // No representative about the pixel serves it: an extra of the cell it is compatible with, a new one
                    // while the cell has room, or the cells about it by their bilinear shares alone.
                    uint extra = SdfProbeCellExtras;

                    [loop] for (uint candidate = 0u; (candidate < extras); candidate++) {
                        uint eWord = (extraLdsBase + (candidate * 4u));
                        float3 ePoint = asfloat(uint3(sdfProbeGathers[eWord], sdfProbeGathers[eWord + 1u], sdfProbeGathers[eWord + 2u]));
                        float3 eNormal = sdfVisibilityUnpackNormal(sdfProbeGathers[eWord + 3u]);

                        if (sdfViewsProbesCompatible((surfacePoint - ePoint), eNormal, normal, tolerance)) {
                            extra = candidate;
                            break;
                        }
                    }
                    if ((extra == SdfProbeCellExtras) && (extras < SdfProbeCellExtras)) {
                        extra = extras;
                        uint eWord = (extraLdsBase + (extras * 4u));

                        sdfProbeGathers[eWord] = asuint(surfacePoint.x);
                        sdfProbeGathers[eWord + 1u] = asuint(surfacePoint.y);
                        sdfProbeGathers[eWord + 2u] = asuint(surfacePoint.z);
                        sdfProbeGathers[eWord + 3u] = packedNormal;
                        extraPlaces |= (place << (4u * extras));
                        extras++;
                    }
                    mix = ((extra < SdfProbeCellExtras) ? (SdfViewsProbeMixServed | SdfViewsProbeMixExtra | extra) : sdfProbeMixOf(held));
                }
            }
            uint mixWord;

            // The cell holds a record, so each of its pixels holds a mix beside it.
            sdfViewsProbeMixWordAt(pixel, viewIndex, mixWord);
            SDF_CHECKED(sdfViewsProbeRecordsRW, mixWord, SdfGlassSiteProbeMixWrite) = mix;
        }

        if (!present) {
            sdfViewsProbesStoreEmpty(ownRecord);
            if (keeps) {
                uint entry;

                sdfProbeHistoryEntryAt(cell, viewIndex, entry);
                sdfProbeHistoryStore(sdfViewsProbeHistoryRW, entry, false, float3(0.0, 0.0, 0.0), 0u, 0u, sdfMeshProbesNone());
            }
        } else {
            cellPresent = true;
            cellLanePlace = lane;
            cellExtras = extras;
            cellExtraPlaces = extraPlaces;
        }
    }
    uint jobAdd = (cellPresent ? (1u + cellExtras) : 0u);
    uint extraAdd = (cellPresent ? cellExtras : 0u);
    uint waveJobs = WaveActiveSum(jobAdd);
    uint waveJobOff = WavePrefixSum(jobAdd);
    uint waveJobBase = 0u;
    if ((waveJobs != 0u) && WaveIsFirstLane()) {
        InterlockedAdd(sdfProbeJobCount, waveJobs, waveJobBase);
    }
    uint firstJob = (WaveReadLaneFirst(waveJobBase) + waveJobOff);

    uint waveExtras = WaveActiveSum(extraAdd);
    uint waveExtraOff = WavePrefixSum(extraAdd);
    uint waveExtraBase = 0u;
    if ((waveExtras != 0u) && WaveIsFirstLane()) {
        InterlockedAdd(sdfProbeExtraCount, waveExtras, waveExtraBase);
    }
    uint firstExtra = (WaveReadLaneFirst(waveExtraBase) + waveExtraOff);

    if (cellPresent) {
        sdfProbeCellState[groupLane] = (cellLanePlace | (cellExtras << 8u));
        sdfProbeCellExtras[groupLane] = ((cellExtras != 0u) ? firstExtra : 0u);
        sdfProbeJobs[firstJob] = (groupLane | (cellLanePlace << 6u));
        [loop] for (uint extra = 0u; extra < cellExtras; extra++) {
            sdfProbeJobs[(firstJob + 1u) + extra] = (groupLane | (((cellExtraPlaces >> (4u * extra)) & 15u) << 6u) | ((extra + 1u) << 10u));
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

    // The group's gathers a preceding entry serves, a lane each, striding by the group's lanes; every other goes to the
    // misses. A view that reads no history sends every gather there.
    [loop] for (uint at = groupLane; at < jobs; at += SdfProbeGroupCells) {
        uint job = sdfProbeJobs[at];
        SdfProbeJob decoded = sdfProbeJobOf(job, firstCell, viewIndex);
        float3 surfacePoint;
        float3 normal;
        uint packedNormal;
        float2 tolerance;
        uint previous;

        float3 low;
        float3 high;

        sdfProbeReceiverBox(view, decoded.pixel, viewIndex, surfacePoint, normal, packedNormal, tolerance, low, high);
        sdfProbeGroupWiden(low, high);
        if (reads && sdfProbeHistoryFind(sdfViewsProbeHistory, viewIndex, surfacePoint, normal, tolerance, previous)) {
            sdfProbeGatherCarry(at, sdfViewsProbeHistory, previous);
#if defined(SDF_GLASS_PROBES_PASS)
            puckCountDetail(SdfGlassNearReusedDetail, 1u, 0u, 0u, 0u, 0u);
#endif
            if (decoded.extra == 0u) {
                uint entry;

                sdfProbeHistoryEntryAt(decoded.cell, viewIndex, entry);
                sdfProbeHistoryCarry(sdfViewsProbeHistory, sdfViewsProbeHistoryRW, entry, previous);
            }
        } else {
            if (!reads) { sdfProbeHistoryReject(SdfGlassHistoryCameraDetail); }
            uint waveBase = 0u;
            uint waveTotal = WaveActiveCountBits(true);
            uint waveOffset = WavePrefixCountBits(true);

            if (WaveIsFirstLane()) {
                InterlockedAdd(sdfProbeMissCount, waveTotal, waveBase);
            }
            sdfProbeMisses[WaveReadLaneFirst(waveBase) + waveOffset] = at;
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // The lights the group's box admits, before any job's slot judges its own (the barrier after the misses orders them).
    if (jobs != 0u) {
        sdfProbeGroupCull(groupLane);
    }

    // The gathers no entry served, a lane each.
    uint misses = sdfProbeMissCount;

    [loop] for (uint missed = groupLane; missed < misses; missed += SdfProbeGroupCells) {
        uint missedJob = sdfProbeMisses[missed];
        SdfProbeJob decoded = sdfProbeJobOf(sdfProbeJobs[missedJob], firstCell, viewIndex);
        float3 surfacePoint;
        float3 normal;
        uint packedNormal;
        float2 tolerance;
        bool complete;
        bool windowBound;

        sdfProbeReceiver(view, decoded.pixel, viewIndex, surfacePoint, normal, packedNormal, tolerance);

        SdfMeshProbes probes = sdfMeshProbesAtComplete(surfacePoint, normal, complete, windowBound);

        sdfProbeGatherKeep(missedJob, probes);
#if defined(SDF_GLASS_PROBES_PASS)
        puckCountDetail(SdfGlassNearGatheredDetail, 1u, 0u, 0u, 0u, 0u);
        if (keeps && (decoded.extra == 0u)) {
            if (!complete) { sdfProbeHistoryReject(SdfGlassHistoryIncompleteDetail); }
            if (probes.share <= 0.0) { sdfProbeHistoryReject(SdfGlassHistoryEmptyStoreDetail); }
        }
#endif
        if (keeps && (decoded.extra == 0u)) {
            // A gather no probe answers names no cage to keep; an incomplete one would stand past the probe that lands.
            uint hold = sdfProbeHistoryHoldOf((surfacePoint + (normal * SDF_MESH_IRRADIANCE_NORMAL_BIAS)), windowBound);
            uint entry;

            sdfProbeHistoryEntryAt(decoded.cell, viewIndex, entry);
            sdfProbeHistoryStore(sdfViewsProbeHistoryRW, entry, (complete && (probes.share > 0.0)), surfacePoint, packedNormal, hold, probes);
        }
        sdfWorkTexels += 1u;
    }
    GroupMemoryBarrierWithGroupSync();

    // Every job's gather into its slot, a job a lane.
    [loop] for (uint resolved = groupLane; resolved < jobs; resolved += SdfProbeGroupCells) {
        sdfProbeStoreJob(sdfProbeJobOf(sdfProbeJobs[resolved], firstCell, viewIndex), sdfProbeGatherOf(resolved), view, viewIndex);
    }

    // The pass counts each gather it ran, never one it reused.
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
