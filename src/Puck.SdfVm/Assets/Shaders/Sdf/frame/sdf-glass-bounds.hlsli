// The glass kernels' bounds check, a diagnostic that is off unless SDF_GLASS_BOUNDS_CHECK is 1 (set below, or passed to
// dxc as -D SDF_GLASS_BOUNDS_CHECK=1). A kernel takes part by defining SDF_GLASS_BOUNDS_DETAIL, its pass's glass-bounds
// detail row, before its first include: the glass probe lookup (sdf-probe-lookup-stage.hlsli), the glass shading
// (sdf-glass-stage.hlsli) and the glass reflections it records first (sdf-glass-reflections.comp.hlsl). In such a kernel
// with the check on, every access spelled SDF_CHECKED(buffer, index, site) compares the index with the length its
// buffer's descriptor gives (GetDimensions); an index at or past it is counted and clamped to the last element, so the
// device survives the access and the frame goes on. The first such access of a frame writes what it was into the
// pass's glass-bounds row of the kernel counters, which the GPU work readers (`world.counters gpu`,
// `world.pipeline inspect`) show among the pass's detail rows, each field in one count's low word, under the kernel kind
// whose words it borrows (GpuWork.KernelKinds):
// - gpu.march.steps: the out-of-range accesses the frame made;
// - gpu.texels.written: the first one's site (SdfGlassSite* below);
// - gpu.sky.evaluations: its index;
// - gpu.sky.hashes: its buffer's length;
// - gpu.sky.texture-loads: the pixel it was made for, x in the low 16 bits and y in the high (SDF_GLASS_BOUNDS_AT), or
//   0xFFFFFFFF where the kernel had named none;
// - gpu.shapes.evaluated: the last slot a slot word named before it (sdfGlassSlotOf), or 0xFFFFFFFF.
// Only the access whose count found zero writes the fields, and the counters clear every frame. A detail row adds into
// its pass's totals, so with the check on those totals carry the fields too. Off, SDF_CHECKED is the plain access and
// nothing is compiled in.
#ifndef FRAME_SDF_GLASS_BOUNDS_HLSLI
#define FRAME_SDF_GLASS_BOUNDS_HLSLI

#ifndef SDF_GLASS_BOUNDS_CHECK
#define SDF_GLASS_BOUNDS_CHECK 0
#endif

// The sites an access names, which the glass-bounds row's texels column reports.
static const uint SdfGlassSiteTileSlot = 1u;
static const uint SdfGlassSiteTileList = 2u;
static const uint SdfGlassSiteTileShown = 3u;
static const uint SdfGlassSiteTilePrevious = 4u;
static const uint SdfGlassSiteBlockList = 5u;
static const uint SdfGlassSiteSumsThickness = 10u;
static const uint SdfGlassSiteSumsDepth = 11u;
static const uint SdfGlassSiteSumsLayer = 12u;
static const uint SdfGlassSiteSumsLayerDistance = 13u;
static const uint SdfGlassSiteSumsBack = 14u;
static const uint SdfGlassSiteSumsWinding = 15u;
static const uint SdfGlassSiteSumsMaterial = 16u;
static const uint SdfGlassSiteImage = 20u;
static const uint SdfGlassSiteReactivity = 21u;
static const uint SdfGlassSiteReflectionRead = 22u;
static const uint SdfGlassSiteReflectionWrite = 23u;
static const uint SdfGlassSiteVisibility = 24u;
static const uint SdfGlassSiteReflectionDepth = 25u;
static const uint SdfGlassSiteReflectionColor = 26u;
static const uint SdfGlassSiteHistorySurface = 27u;
static const uint SdfGlassSiteProbeRecordRead = 30u;
static const uint SdfGlassSiteProbeRecordWrite = 31u;
static const uint SdfGlassSiteProbeMixRead = 32u;
static const uint SdfGlassSiteProbeMixWrite = 33u;
static const uint SdfGlassSiteProbePoolRead = 34u;
static const uint SdfGlassSiteProbePoolCount = 35u;
static const uint SdfGlassSiteProbeSlotRead = 36u;
static const uint SdfGlassSiteProbeSlotWrite = 37u;
static const uint SdfGlassSiteHistoryRead = 40u;
static const uint SdfGlassSiteHistoryWrite = 41u;
static const uint SdfGlassSiteMeshDraws = 50u;
static const uint SdfGlassSiteTransforms = 51u;
static const uint SdfGlassSiteFrameSampled = 52u;

#if SDF_GLASS_BOUNDS_CHECK && defined(SDF_GLASS_BOUNDS_DETAIL)
static uint sdfGlassBoundsWhere = 0xFFFFFFFFu;
static uint sdfGlassBoundsSlot = 0xFFFFFFFFu;

uint sdfGlassBoundsWords(StructuredBuffer<uint> buffer) {
    uint count;
    uint stride;

    buffer.GetDimensions(count, stride);
    return count;
}
uint sdfGlassBoundsWords(RWStructuredBuffer<uint> buffer) {
    uint count;
    uint stride;

    buffer.GetDimensions(count, stride);
    return count;
}
uint sdfGlassBoundsWords(RWStructuredBuffer<float> buffer) {
    uint count;
    uint stride;

    buffer.GetDimensions(count, stride);
    return count;
}
uint sdfGlassBoundsWords(StructuredBuffer<float4> buffer) {
    uint count;
    uint stride;

    buffer.GetDimensions(count, stride);
    return count;
}
// The index an access makes: `index` where it lies inside a buffer of `words` elements, else the last element, after the
// access is counted and, as the frame's first, recorded in the pass's glass-bounds row.
uint sdfGlassBoundsIndex(uint index, uint words, uint site) {
    if (index < words) {
        return index;
    }
    if (passGroup.workCounterRowDetail != 0u) {
        uint row = ((passGroup.workCounterRowDetail + SDF_GLASS_BOUNDS_DETAIL) * PuckWorkRowWords);
        uint before;

        InterlockedAdd(workCounters[row + PuckWorkStepsWord], 1u, before);
        if (before == 0u) {
            workCounters[row + PuckWorkTexelsWord] = site;
            workCounters[row + PuckWorkSkyWord] = index;
            workCounters[row + PuckWorkSkyHashesWord] = words;
            workCounters[row + PuckWorkSkyTextureLoadsWord] = sdfGlassBoundsWhere;
            workCounters[row + PuckWorkShapesWord] = sdfGlassBoundsSlot;
        }
    }
    return ((words > 0u) ? (words - 1u) : 0u);
}
#define SDF_CHECKED(buffer, index, site) buffer[sdfGlassBoundsIndex((index), sdfGlassBoundsWords(buffer), (site))]
// Names the pixel the kernel's next accesses are made for, and the slot a slot word last named.
#define SDF_GLASS_BOUNDS_AT(pixel) sdfGlassBoundsWhere = ((pixel).x | ((pixel).y << 16u))
#define SDF_GLASS_BOUNDS_SLOT(slot) sdfGlassBoundsSlot = (slot)
#else
#define SDF_CHECKED(buffer, index, site) buffer[(index)]
#define SDF_GLASS_BOUNDS_AT(pixel)
#define SDF_GLASS_BOUNDS_SLOT(slot)
#endif

#endif
