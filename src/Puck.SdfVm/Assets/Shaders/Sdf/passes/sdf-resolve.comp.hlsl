// The view's one path from its render extent to its output extent (SdfWorldPackage.Resolve), one invocation an output
// pixel. It resolves the lit image, color premultiplied by coverage and fog transmittance with coverage in alpha, which
// views wrote for every render sample, and beside it each output pixel's surface transport (shade/sdf-transport.hlsli):
// the resolved coverage times the air views stored for one render sample (SdfWorldPackage.SampleAir), the nearest surface
// the pixel's footprint sees, so the composite's atmosphere and media see the coverage the color has and the air of the
// surface nearest the eye there. Spatial, it reconstructs the active render grid without sampling unrendered ceiling
// pixels (reconstruction.hlsli). Temporal (passGroup.temporal, with no debug view), the history holds, per output pixel,
// the weighted mean of every jittered sample the pixel has gathered, coverage with color, and their summed weight:
// - this frame's samples are the 3x3 render samples nearest the output pixel's center, each weighted by a Gaussian of
//   its distance in output pixels;
// - the pixel's motion is the nearest-depth sample's, reprojected through sdfReprojection's modules, or, where the 3x3
//   saw no surface, the camera's rotation alone;
// - the history at the moved position is rejected when the receiver the history surface there names matches no 3x3 tap's
//   identity within SdfHistoryDepthTolerance of its ray distance; the pixel then shows this frame's samples and its history
//   restarts from them, unless the view keeps a trail, when it keeps a share of the colour that stood there and fades it
//   render by render (the trail, in sdfResolveTemporal);
// - surviving history is clipped to the 3x3's YCoCg box narrowed to its mean within a multiple of its deviation
//   (sdfResolveVarianceBox) and to its coverage box, its weight lowered by the reactivity, and joined by
//   this frame's samples; until a full sample's weight is gathered the spatial path shows through, and a reactive pixel
//   shows it by its reactivity;
// - a stationary, nonreactive receiver with a complete phase window instead shows that window's mean, the supersampled
//   image of its eight jitter phases, replacing each phase within a period and retaining the samples this phase's
//   neighborhood misses.
// The first frame of an epoch reads no history and shows the spatial path's color, computed at the one site below that
// both paths run, so it is the spatial path's frame exactly. Where the output has the render grid's extent and no jitter,
// each pixel is its render sample copied whole, and its transport word carries that sample's ray distance, which the
// composite turns into transport with a native view's own arithmetic. The sky never enters the history: the sky and
// composite passes follow this one. In a temporal view the history color this pass writes is what the pixel shows, and the
// composite reads it as the view's lit image unless this view has glass. The glass image contains several receivers
// with different motion, so those pixels use current samples in the lit output. Only opaque colour enters history.
#define SDF_DYNAMIC_TRANSFORMS
#include "../isa/sdf-resolve.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../frame/sdf-reprojection.hlsli"
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "Shared/reconstruction.hlsli"
#include "Shared/shared-exponent.hlsli"
#include "Shared/half-code.hlsli"

// The stationary window (historyWindowRW, SDF_HISTORY_WINDOW_WORDS a pixel in planes, as the history surface's are) is one
// buffer the resolve updates in place, not history in two copies. Word p of the first SDF_TEMPORAL_PERIOD holds jitter
// phase p's color over its coverage, a shared-exponent word (Shared/shared-exponent.hlsli); whether the window holds the
// phase, and its coverage, are the phase's nibble of the history surface's phases word (frame/sdf-history-surface.hlsli),
// which the pixel's own history carries from frame to frame. A phase's coverage and color are each held once at their
// own precision, and the window's premultiplied color is their product, so its color and its coverage agree exactly. The
// last word holds the air of the nearest surface the footprint last saw (sdfPackWindowAir), which a footprint that sees
// no surface this phase still composites its window's coverage with. Every phase weighs one eighth: the window is the
// mean of its phases' gathers, each the Gaussian-weighted mean of its nine samples, so it holds the supersampled image of
// the eight phases and its sum is invariant when the jitter repeats; an exponential mean capped at one period instead
// keeps favoring the latest phase, and clipping to its neighborhood destroys unsighted features. A complete window is
// summed in full once a period and otherwise keeps its mean and replaces one phase's term in it (sdfResolveTemporal).
// Every window access names the invocation's own pixel (sdfHistoryWindowWord takes no other), and a pixel keeps its window
// only while its history comes from that same pixel, so no invocation reads a word another invocation of the dispatch
// writes; a pixel whose history comes from elsewhere restarts its window at this frame's phase, and the phases its
// phases word leaves out are never read.
static const uint SdfWindowAirWord = SDF_TEMPORAL_PERIOD;
#if SDF_HISTORY_WINDOW_WORDS != (SDF_TEMPORAL_PERIOD + 1)
#error The stationary window holds a word a phase and the air word.
#endif
// The falloff of the Gaussian a sample is weighted by, over its squared distance in output pixels from the output
// pixel's center: 1 / (2 * 0.35^2), a reconstruction about as wide as one output pixel's box.
static const float SdfResolveFilterFalloff = 4.08;
// The most, in output pixels, a pixel's history may have moved and still count as standing on its own pixel.
static const float SdfResolveStillTravel = 0.05;
// The share of a stationary phase's light, or of its coverage, it may change by from the window's stored phase and still
// be the same picture: a phase is one eighth of the window, so a change below it moves the window's mean by under a
// sixty-fourth of the light.
static const float SdfResolvePhaseChange = 0.125;

uint2 sdfResolveClamp(int2 pixel, uint2 dims) {
    return (uint2)clamp(pixel, int2(0, 0), (int2(dims) - 1));
}

// The address of stationary window word `word` of the invocation at `id` in an output of `extent`. The window is
// updated in place, so it is addressed only by the invocation's own pixel, never a reprojected one.
uint sdfHistoryWindowWord(uint3 id, uint word, uint2 extent) {
    return sdfHistoryWord(((id.y * extent.x) + id.x), word, extent);
}
// The window's air word: a surface's in-scatter weights and its scaled inverse distance per unit of coverage, as the
// sample air holds them (sdfPackSampleAir): the inverse distance in twelve bits (Shared/half-code.hlsli, a relative 2^-7),
// then the fog's weight in eight, the haze's in six and the medium's in six. A zero inverse distance is no surface. It is
// read only where the footprint sees no surface this phase, so its rounding never reaches a pixel whose own samples hit
// one.
static const uint SdfWindowAirDistanceBits = 12u;
uint sdfPackWindowAir(float4 air) {
    return (puckHalfCode(air.y, SdfWindowAirDistanceBits) | ((uint)round(saturate(air.x) * 255.0) << 12u) |
        ((uint)round(saturate(air.z) * 63.0) << 20u) | ((uint)round(saturate(air.w) * 63.0) << 26u));
}
float4 sdfUnpackWindowAir(uint packed) {
    return float4((float((packed >> 12u) & 0xFFu) / 255.0), puckHalfDecode((packed & 0xFFFu), SdfWindowAirDistanceBits),
        (float((packed >> 20u) & 0x3Fu) / 63.0), (float(packed >> 26u) / 63.0));
}

float3 sdfToYCoCg(float3 color) {
    return float3(
        ((0.25 * color.r) + (0.5 * color.g) + (0.25 * color.b)),
        ((0.5 * color.r) - (0.5 * color.b)),
        ((-0.25 * color.r) + (0.5 * color.g) - (0.25 * color.b))
    );
}
float3 sdfFromYCoCg(float3 color) {
    float t = (color.x - color.z);

    return float3((t + color.y), (color.x + color.z), (t - color.y));
}
// Projects each component to its measured interval. A thin chroma interval must not amplify a half-float rounding
// difference into a luminance change: moving toward the box's center couples those otherwise independent corrections.
float3 sdfClipToBox(float3 color, float3 boxMin, float3 boxMax) {
    return clamp(color, boxMin, boxMax);
}
// How many of the neighbourhood's standard deviations about its mean the history may stand at (Salvi's variance
// clipping): a box of the neighbourhood's extremes is as wide as its brightest sample, so one bright reflected or
// emissive sample among dark ones lets a stale reflection the size of that sample survive across the whole
// neighbourhood, while the deviation of one sample in nine is about a third of its height.
static const float SdfResolveVarianceDeviations = 1.25;
// Narrows a neighbourhood's YCoCg box (`boxMin`, `boxMax`, its extremes) to its mean `mean` within
// SdfResolveVarianceDeviations of its deviation, from its mean of squares `square`: what light the history carries
// must be what this frame's samples support, not only what the brightest of them reaches. The pixel's receiver
// carries its history by the receiver's own motion, so light that moves otherwise (a reflection, whose own history the
// reflection pass reads at the mirrored hit's motion) stands in it only as far as this box admits.
void sdfResolveVarianceBox(float3 mean, float3 square, inout float3 boxMin, inout float3 boxMax) {
    float3 deviation = (SdfResolveVarianceDeviations * sqrt(max((square - (mean * mean)), 0.0)));

    boxMin = max(boxMin, (mean - deviation));
    boxMax = min(boxMax, (mean + deviation));
}
// Whether a phase's gather (its coverage code and its color over its coverage) changed from the window's stored phase past
// SdfResolvePhaseChange, in coverage or in the light of its premultiplied term.
bool sdfResolvePhaseChanged(uint code, uint packed, uint storedCode, uint storedColor) {
    float coverage = sdfHistoryPhaseCoverage(code);
    float storedCoverage = sdfHistoryPhaseCoverage(storedCode);
    float light = sdfToYCoCg(coverage * puckUnpackSharedExponent(packed)).x;
    float storedLight = sdfToYCoCg(storedCoverage * puckUnpackSharedExponent(storedColor)).x;

    return ((abs(coverage - storedCoverage) > SdfResolvePhaseChange) ||
        (abs(light - storedLight) > (SdfResolvePhaseChange * max(max(light, storedLight), 1.0e-4))));
}
// What the resolve reads of one render sample, at a render-grid position clamped to the grid, formed once a sample for
// every footprint that reads it: its lit color, its reactivity, and its surface (the identity, zero for a sample with no
// surface, the ray distance, and the tangent plane: the normal with the distance times the cosine its own jittered ray
// meets it at, which carries the plane to any other ray, sdfResolveReceiverDistance).
struct SdfResolveSample {
    float4 color;
    float reactive;
    bool hit;
    uint identity;
    float t;
    float4 plane;
};
// The render samples an output group's footprints read, loaded once for the group (sdfResolveTileFill): the samples from
// sdfResolveTileOrigin, SdfResolveTileEdge a side. The tile holds every sample any footprint of the group reads whenever
// the render grid is no larger than the output on either axis: the group's 3x3 centers lie from floor(low) to eight
// samples past it at any jitter, their taps one sample about them, and the spatial path's 4x4 taps reach from two before
// floor(low) to nine past it. The host never renders above the output (RenderGraphExtent.Quantize caps every render
// fraction at one), so the resolve reads its samples from the tile alone and never from their resources, which keeps one
// copy of the sample load in the kernel rather than one a tap.
static const int SdfResolveTileEdge = 12;
static const uint SdfResolveTileSamples = (uint)(SdfResolveTileEdge * SdfResolveTileEdge);
groupshared uint2 sdfResolveTileColor[SdfResolveTileSamples];
// A slot plus one for a sample with glass image data, with the high bit set for a shaded interface or medium.
static const uint SdfResolveGlassCovered = 0x80000000u;
groupshared uint sdfResolveTileGlass[SdfResolveTileSamples];
groupshared float4 sdfResolveTilePlane[SdfResolveTileSamples];
// A sample's identity, zero with no surface, and its ray distance's bits.
groupshared uint2 sdfResolveTileSurface[SdfResolveTileSamples];
groupshared float sdfResolveTileReactive[SdfResolveTileSamples];
static int2 sdfResolveTileOrigin = int2(0, 0);

// Reads one render sample from its own resources.
SdfResolveSample sdfResolveSampleLoad(int2 position, uint2 render) {
    uint2 pixel = sdfResolveClamp(position, render);
    uint record = sdfVisibilityRecord(pixel, 0u, render);
    SdfVisibility visibility = sdfLoadVisibility(record);
    SdfResolveSample sample;

    sample.color = currentColor.Load(int3(pixel, 0));
    sample.reactive = reactivity[sdfReactivityIndex(pixel, 0u, render)];
    sample.hit = sdfVisibilityHit(visibility);
    sample.identity = (sample.hit ? visibility.identity : 0u);
    sample.t = visibility.t;
    sample.plane = float4(0.0, 0.0, 0.0, 0.0);
    if (sample.hit) {
        float3 direction = cameraRayDirection(worldView(), ((float2(pixel) + 0.5) / float2(render)));
        float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);

        sample.plane = float4(normal, (sample.t * dot(normal, direction)));
    }
    return sample;
}
// Loads the group's tile. Every lane of the group calls it before any lane reads the tile, and it ends with the group
// barrier that publishes it. `first` is the group's first output pixel.
void sdfResolveTileFill(uint2 first, uint lane, uint2 extent, uint2 render) {
    float2 scale = (float2(render) / float2(extent));
    float2 low = (((float2(first) + 0.5) * scale) - 0.5);

    sdfResolveTileOrigin = (int2(floor(low)) - 2);
    [loop] for (uint entry = lane; entry < SdfResolveTileSamples; entry += 64u) {
        int2 at = (sdfResolveTileOrigin + int2((int)(entry % (uint)SdfResolveTileEdge), (int)(entry / (uint)SdfResolveTileEdge)));
        SdfResolveSample sample = sdfResolveSampleLoad(at, render);

        sdfResolveTileColor[entry] = puckPackHalf4(sample.color);
        uint2 pixel = sdfResolveClamp(at, render);
        uint slot;
        uint glass = 0u;
        if (sdfGlassTileShownSlot(sdfGlassTiles, pixel, render, slot)) {
            uint filter = sdfGlassImage[sdfGlassImageFilterWord(slot, sdfGlassTilePlace(pixel))];
            glass = (slot + 1u) | (((filter & SdfGlassSkyFilterWritten) != 0u) ? SdfResolveGlassCovered : 0u);
        }
        sdfResolveTileGlass[entry] = glass;
        sdfResolveTilePlane[entry] = sample.plane;
        sdfResolveTileSurface[entry] = uint2(sample.identity, asuint(sample.t));
        sdfResolveTileReactive[entry] = sample.reactive;
    }
    GroupMemoryBarrierWithGroupSync();
}
// The tile entry of a render-grid position. The tile holds every position the group reads; the clamp keeps an index in
// the tile whatever a caller passes.
uint sdfResolveTileEntry(int2 position) {
    int2 local = clamp((position - sdfResolveTileOrigin), int2(0, 0), int2((SdfResolveTileEdge - 1), (SdfResolveTileEdge - 1)));

    return (uint)((local.y * SdfResolveTileEdge) + local.x);
}
// One render sample's lit color from the group's tile. The lit image is half-float
// (RenderGraphPackageCatalog.WorkingFormat), so the tile's packed color is the color loaded.
float4 sdfResolveTileColorAt(int2 position) {
    return puckUnpackHalf4(sdfResolveTileColor[sdfResolveTileEntry(position)]);
}
// One render sample at a render-grid position, from the group's tile.
SdfResolveSample sdfResolveSampleAt(int2 position) {
    uint entry = sdfResolveTileEntry(position);
    uint2 surface = sdfResolveTileSurface[entry];
    SdfResolveSample sample;

    sample.color = sdfResolveTileColorAt(position);
    sample.reactive = sdfResolveTileReactive[entry];
    sample.identity = surface.x;
    sample.t = asfloat(surface.y);
    sample.hit = (surface.x != 0u);
    sample.plane = sdfResolveTilePlane[entry];
    return sample;
}
// The air views stored for the render sample at a grid position (sdfPackSampleAir): its in-scatter weights and scaled
// inverse distance per unit of coverage, zero for a sample with no surface.
float4 sdfResolveAirAt(int2 position, uint2 render) {
    return sdfUnpackTransport(sampleAir[sdfReactivityIndex(sdfResolveClamp(position, render), 0u, render)]);
}
// A sample's receiver distance along `receiverDirection` (sdfHistoryReceiverDistance): its tangent plane carried to that
// ray, or its own ray distance where the ray has no finite, forward intersection within the view's reach.
float sdfResolveReceiverDistance(SdfResolveSample sample, float3 receiverDirection) {
    float facing = dot(sample.plane.xyz, receiverDirection);

    if (abs(facing) <= 1.0e-6) {
        return sample.t;
    }

    float t = (sample.plane.w / facing);

    return ((isfinite(t) && (t > 0.0) && (t <= passGroup.farDistance)) ? t : sample.t);
}
// The history color at a continuous output position, the first texel's center at zero, each texel clamped to the image:
// Catmull-Rom over the sixteen nearest texels.
float4 sdfHistoryAt(float2 position, uint2 dims) {
    float2 origin = floor(position);
    float2 f = (position - origin);
    float4 wx = puckCatmullRomWeights(f.x);
    float4 wy = puckCatmullRomWeights(f.y);
    int2 corner = (int2(origin) - 1);
    float4 color = float4(0.0, 0.0, 0.0, 0.0);

    [unroll] for (int y = 0; y < 4; y++) {
        float4 rowColor = float4(0.0, 0.0, 0.0, 0.0);

        [unroll] for (int x = 0; x < 4; x++) {
            rowColor += (wx[x] * historyColor.Load(int3(sdfResolveClamp((corner + int2(x, y)), dims), 0)));
        }
        color += (wy[y] * rowColor);
    }
    return color;
}
// The output pixel's unjittered ray, as the composite's sdfSkyPassDirection takes it: the ray each tap's receiver plane is
// measured along, and an exact copy's transport.
float3 sdfResolveAirDirection(uint2 pixel, uint2 extent) {
    ViewportData view = worldView();

    view.lens.yz = passGroup.frustumOffset;

    return cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
}
// The spatial path: the lit color at a continuous render-grid position, reconstructed from the tile, and the air of the
// nearest surface among its central four taps, per unit of coverage; or, where the output has the grid's extent and no
// jitter, the render pixel itself, whose transport word is its sample's ray distance (sdfTransportSampleWord), read from
// the record exactly where a native view's composite reads it.
void sdfResolveSpatial(uint2 pixel, float2 position, bool exact, bool glass, float sharpness, uint2 render, out float4 color, out float4 air, out bool copied, out uint2 word) {
    air = float4(0.0, 0.0, 0.0, 0.0);
    copied = exact;
    word = uint2(0u, 0u);
    if (exact) {
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, render));

        uint slot;
        color = ((glass && sdfGlassTileShownSlot(sdfGlassTiles, pixel, render, slot))
            ? sdfGlassImageColor(sdfGlassImage, slot, pixel) : currentColor.Load(int3(pixel, 0)));
        word = sdfTransportSampleWord(sdfVisibilityHit(visibility) ? visibility.t : 0.0);
        return;
    }

    PuckReconstructionFootprint footprint = puckReconstructionFootprintAt(position, render, sharpness);
    PuckReconstructionSum colors = puckReconstructionSumStart();
    float nearest = 3.402823e+38;
    int2 nearestAt = int2(0, 0);
    bool seen = false;

    [unroll] for (uint tap = 0u; tap < 16u; tap++) {
        float4 tapColor = float4(0.0, 0.0, 0.0, 0.0);

        if (puckReconstructionReads(footprint, tap)) {
            int2 at = (footprint.origin + puckReconstructionTapOffset(tap));
            uint entry = sdfResolveTileEntry(at);
            uint2 surface = sdfResolveTileSurface[entry];
            uint2 cell = uint2((tap & 3u), (tap >> 2u));
            uint slot = (glass ? (sdfResolveTileGlass[entry] & ~SdfResolveGlassCovered) : 0u);

            // The whole grid is current, so the tap's color is its clamped sample's (puckReconstructionTapWithin).
            tapColor = ((slot > 0u) ? sdfGlassImageColor(sdfGlassImage, (slot - 1u), sdfResolveClamp(at, render)) : puckUnpackHalf4(sdfResolveTileColor[entry]));
            if (all(cell >= 1u) && all(cell <= 2u) && (surface.x != 0u) && (asfloat(surface.y) < nearest)) {
                nearest = asfloat(surface.y);
                nearestAt = at;
                seen = true;
            }
        }
        puckReconstructionAdd(footprint, tap, tapColor, colors);
    }
    color = puckReconstructionFinish(footprint, colors);
    if (seen) {
        air = sdfResolveAirAt(nearestAt, render);
    }
}

// The four taps of the current output footprint. A pixel sharing any glass coverage cannot be reprojected by the
// opaque receiver's motion. Check actual coverage so opaque pixels sharing only a storage tile keep their history.
bool sdfResolveGlassFootprint(float2 position, uint2 render) {
    PuckReconstructionFootprint footprint = puckReconstructionFootprintAt(position, render, 0.0);
    int2 at = footprint.origin;
    uint a = sdfResolveTileGlass[sdfResolveTileEntry(at)];
    uint b = (footprint.f.x > 0.0) ? sdfResolveTileGlass[sdfResolveTileEntry(at + int2(1, 0))] : 0u;
    uint c = (footprint.f.y > 0.0) ? sdfResolveTileGlass[sdfResolveTileEntry(at + int2(0, 1))] : 0u;
    uint d = all(footprint.f > 0.0) ? sdfResolveTileGlass[sdfResolveTileEntry(at + int2(1, 1))] : 0u;

    return (((a | b | c | d) & SdfResolveGlassCovered) != 0u);
}

// What the temporal path resolves for one output pixel.
struct SdfResolveTemporalResult {
    // Whether the history survived, whether the pixel shows a complete stationary window, the weight the mean gathered,
    // and the reactivity of the tap nearest the pixel's center: the pixel's own, so a steady pixel beside a reactive one
    // keeps its history.
    bool accepted;
    bool complete;
    float total;
    float reactive;
    float4 accumulated;
    // Whether this frame's samples gathered a finite weight, and their mean.
    bool gathered;
    float4 current;
    // The air the pixel's coverage composites with, per unit of coverage, and whether any surface supplied it.
    float4 air;
    bool aired;
    // The history surface's words the pixel writes, but for the gathered weight its caller settles.
    uint identity;
    float distance;
    uint generation;
    uint rate;
    uint phases;
    // Whether the history this pixel writes may be read: its mean is finite.
    bool reusable;
    // Whether the pixel trails (passGroup.historyTrail): it shows its mean whole, and writes the trail mark with the share
    // of the earlier surface left as its total.
    bool trail;
};

// The temporal path: this frame's 3x3 samples joined by the history the pixel's motion reaches.
SdfResolveTemporalResult sdfResolveTemporal(uint3 id, uint2 extent, uint2 render, float2 jitter, float3 airDirection) {
    SdfResolveTemporalResult result;
    ViewportData view = worldView();
    float2 scale = (float2(extent) / float2(render));
    float2 center = ((float2(id.xy) + 0.5) / scale);
    int2 nearest = int2(floor(center - jitter));
    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    float weightSum = 0.0;
    float3 boxMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
    float3 boxMax = -boxMin;
    // The 3x3's first and second moments in YCoCg, which bound what the history may carry (sdfResolveVarianceBox).
    float3 momentOne = float3(0.0, 0.0, 0.0);
    float3 momentTwo = float3(0.0, 0.0, 0.0);
    float coverageMin = 1.0;
    float coverageMax = 0.0;
    bool hit = false;
    float hitT = 0.0;
    uint hitRecord = 0u;
    int2 hitAt = int2(0, 0);
    uint2 hitPixel = uint2(0u, 0u);
    // Each 3x3 tap's identity (0 on a miss) and tangent-plane distance along the output ray, and the tap nearest the
    // pixel's center, whose receiver the history keeps. Validating against every tap keeps an edge's history whichever side
    // of it the jitter puts the nearest-depth tap on; the clip below still bounds what the history contributes.
    float4 currentRows[6];
    sdfCurrentViewRows(currentRows);
    // Jitter changes which side of a static silhouette the footprint samples. Such a footprint has no single
    // receiver identity shared by every phase. Prove that the camera and every visible tap stand still instead.
    bool footprintStill = ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0) &&
        all(currentRows[0].xyz == passGroup.previousView[0].xyz) &&
        all(currentRows[1] == passGroup.previousView[1]) && all(currentRows[2] == passGroup.previousView[2]) &&
        all(currentRows[3].xyz == passGroup.previousView[3].xyz) &&
        all(currentRows[4].xy == passGroup.previousView[4].xy) && all(currentRows[5].xyz == passGroup.previousView[5].xyz));
    uint identities[9];
    float distances[9];
    float nearestWeight = -1.0;
    uint centerIdentity = 0u;
    float centerT = 0.0;
    float2 axisContrast = 0.0;

    result.reactive = 0.0;
    [unroll] for (int dy = -1; dy <= 1; dy++) {
        [unroll] for (int dx = -1; dx <= 1; dx++) {
            int2 position = (nearest + int2(dx, dy));
            uint2 pixel = sdfResolveClamp(position, render);
            uint tap = ((uint)((dy + 1) * 3) + (uint)(dx + 1));
            SdfResolveSample sample = sdfResolveSampleAt(position);
            float4 color = sample.color;
            float2 offset = (((float2(pixel) + 0.5 + jitter) - center) * scale);
            float weight = exp(-SdfResolveFilterFalloff * dot(offset, offset));
            float3 ycocg = sdfToYCoCg(color.rgb);

            if (passGroup.viewsRate.x > 1u) {
                axisContrast = max(axisContrast, abs(ycocg.x - float2(sdfToYCoCg(sdfResolveTileColorAt(position + int2(1, 0)).rgb).x,
                    sdfToYCoCg(sdfResolveTileColorAt(position + int2(0, 1)).rgb).x)));
            }
            footprintStill = (footprintStill && (sample.reactive <= 0.0));
            identities[tap] = sample.identity;
            distances[tap] = (sample.hit ? sdfResolveReceiverDistance(sample, airDirection) : 0.0);
            if (weight > nearestWeight) {
                nearestWeight = weight;
                result.reactive = saturate(sample.reactive);
                centerIdentity = identities[tap];
                centerT = distances[tap];
            }
            if (sample.hit && (!hit || (sample.t < hitT))) {
                hit = true;
                hitT = sample.t;
                hitRecord = sdfVisibilityRecord(pixel, 0u, render);
                hitAt = position;
                hitPixel = pixel;
            }
            sum += (weight * color);
            weightSum += weight;
            boxMin = min(boxMin, ycocg);
            boxMax = max(boxMax, ycocg);
            momentOne += ycocg;
            momentTwo += (ycocg * ycocg);
            coverageMin = min(coverageMin, color.a);
            coverageMax = max(coverageMax, color.a);
        }
    }

    float reactive = result.reactive;

    result.accepted = false;
    result.complete = false;
    result.trail = false;
    uint pixelIndex = ((id.y * extent.x) + id.x);
    // Whether the motion reached a history texel, and whether that texel trails and with what share left.
    bool reached = false;
    bool historyTrailed = false;
    float historyTrailShare = 0.0;
    uint historyPixel = pixelIndex;
    float2 historyPosition = float2(0.0, 0.0);
    float historyWeightGathered = 0.0;
    uint receiverIdentity = 0u;
    float receiverT = 0.0;
    // How far, in output pixels, the history moved to reach the pixel.
    float travel = 1.0e9;

    if ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0)) {
        bool moved = false;
        float2 previousPixel = float2(0.0, 0.0);
        float2 currentPixel = float2(0.0, 0.0);
        float previousT = 0.0;

        if (hit) {
            // The point the nearest-depth sample's own jittered ray reached, carried by its shape or triangle.
            float3 direction = cameraRayDirection(view, ((float2(hitPixel) + 0.5) / float2(render)));
            float3 surfacePoint = (view.position.xyz + (direction * hitT));
            float3 previousPoint;

            if (sdfPreviousPoint(hitRecord, sdfLoadVisibility(hitRecord), surfacePoint, previousPoint)) {
                float3 relative = (previousPoint - passGroup.previousView[0].xyz);

                previousT = length(relative);
                moved = (sdfProjectView(passGroup.previousView, relative, previousPixel) &&
                    sdfProjectView(currentRows, (surfacePoint - view.position.xyz), currentPixel));
            }
        } else {
            // An uncovered pixel holds nothing the camera's translation moves, so it moves with the camera's rotation alone.
            view.lens.yz = passGroup.frustumOffset;
            float3 direction = (cameraRayDirection(view, ((float2(id.xy) + 0.5) / float2(extent))) * passGroup.farDistance);

            moved = (sdfProjectView(passGroup.previousView, direction, previousPixel) &&
                sdfProjectView(currentRows, direction, currentPixel));
        }
        if (moved) {
            float2 motion = ((previousPixel / passGroup.previousView[4].xy) - (currentPixel / float2(render)));

            historyPosition = (((float2(id.xy) + 0.5) + (motion * float2(extent))) - 0.5);
            travel = length(motion * float2(extent));
            if (all(historyPosition >= -0.5) && all(historyPosition <= (float2(extent) - 0.5))) {
                uint2 texel = sdfResolveClamp(int2(floor(historyPosition + 0.5)), extent);

                historyPixel = ((texel.y * extent.x) + texel.x);

                uint historyIdentity = historySurface[sdfHistoryWord(historyPixel, SdfHistoryIdentityWord, extent)];
                uint historyReceiver = historySurface[sdfHistoryWord(historyPixel, SdfHistoryReceiverWord, extent)];
                float historyT = sdfHistoryDistanceOf(historyReceiver);
                // A receiver-plane distance in the preceding view, shifted by the camera's move along the nearest hit.
                float shift = (hit ? (previousT - hitT) : 0.0);
                // History written for a draw that has since vanished or whose slot a new draw took is never accepted.
                uint historyGeneration = sdfHistoryGenerationOf(historyReceiver);
                bool historyAlive = ((historyIdentity == 0u) ||
                    ((historyGeneration != 0u) && (sdfHistoryIdentityGeneration(historyIdentity) == historyGeneration)));

                historyWeightGathered = sdfHistoryWeightOf(historyReceiver);
                reached = true;
                historyTrailed = sdfHistoryTrailOf(historyReceiver);
                historyTrailShare = sdfHistoryTrailShareOf(historyReceiver);
                [branch] if (historyAlive) {
                    [unroll] for (uint tap = 0u; tap < 9u; tap++) {
                        bool matches = ((identities[tap] == 0u)
                            ? (historyIdentity == 0u)
                            : sdfHistoryReceiverMatches(identities[tap], historyIdentity, (distances[tap] + shift), historyT));

                        if (matches && (!result.accepted || (abs((distances[tap] + shift) - historyT) < abs((receiverT + shift) - historyT)))) {
                            receiverIdentity = identities[tap];
                            receiverT = distances[tap];
                        }
                        result.accepted = (result.accepted || matches);
                    }
                }
            }
        }
    }

    // The trail (passGroup.historyTrail, SdfViewTrail), in a view that keeps one: a pixel whose history the receiver check
    // rejects (a surface the view's clip or a moved body uncovered) keeps x of the colour that stood there rather than
    // restarting, and a trailing pixel keeps y of what it carried each render. The trail's history is never clipped to
    // this frame's neighbourhood, since keeping what the neighbourhood no longer holds is its point, and it never enters the
    // stationary window. Once the share left falls below the mark's least step the pixel resolves as any other. A view that
    // keeps no trail pays this one compare and reads nothing more.
    float trailShare = 0.0;
    float trailLeft = 0.0;

    [branch] if ((passGroup.historyTrail.x > 0.0) && reached && (reactive <= 0.0)) {
        if (!result.accepted && (historyTrailed || (historyWeightGathered > 0.0))) {
            trailShare = passGroup.historyTrail.x;
            trailLeft = trailShare;
        } else if (result.accepted && historyTrailed) {
            trailShare = passGroup.historyTrail.y;
            trailLeft = (historyTrailShare * passGroup.historyTrail.y);
            // The share sat in the weight bits; the trail's end restarts the gathered weight from this frame's samples.
            historyWeightGathered = 0.0;
        }
        if ((trailLeft * float(SdfHistoryWeightMask)) < 0.5) {
            trailShare = 0.0;
            trailLeft = 0.0;
        }
    }
    result.trail = (trailShare > 0.0);

    // Stationary receivers retain one bounded window, not an ever older history. This also follows changes in lighting:
    // every phase is replaced within a period, without clamping its other phases to a neighborhood that jitter moved.
    // Moving or reactive receivers restart the window and keep the ordinary clipped, reprojected resolve while it fills.
    uint phase = (passGroup.historyFrames % SDF_TEMPORAL_PERIOD);
    // The ordinary receiver check already covers the interior. Only a rejected footprint needs the more expensive
    // proof that every tap is stationary before retaining a window across a phase's different receiver selection.
    footprintStill = (footprintStill && !result.accepted);
    // A tap stands still when its draw has not moved since the preceding frame (sdfMeshDrawUnmoved), which proves its
    // previous point is its current one without reading the triangle: a moved draw counts as moving even where one of
    // its triangles held still, which only declines the window there. The receiver the window was kept for must stand
    // too (sdfHistoryReceiverStill): still taps under an unchanged camera say nothing of what left the footprint, and a
    // body that moved off the pixel would leave its samples in the window.
    [branch] if (footprintStill) {
        footprintStill = sdfHistoryReceiverStill(historySurface[sdfHistoryWord(pixelIndex, SdfHistoryIdentityWord, extent)]);
        [loop] for (uint tap = 0u; tap < 9u; tap++) {
            uint2 pixel = sdfResolveClamp((nearest + int2((int)(tap % 3u) - 1, (int)(tap / 3u) - 1)), render);
            uint record = sdfVisibilityRecord(pixel, 0u, render);
            SdfVisibility visibility = sdfLoadVisibility(record);
            SdfMeshHit tapHit;

            if (sdfVisibilityHit(visibility)) {
                footprintStill = (footprintStill &&
                    sdfMeshResolveHit(sdfVisibilitySource(visibility.identity), sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord], tapHit) &&
                    sdfMeshDrawUnmoved(tapHit.record));
            }
        }
    }
    // The window is this pixel's own, updated in place: it carries over only while the history comes from this pixel.
    bool stationary = (!result.trail && (footprintStill || (result.accepted && (travel <= SdfResolveStillTravel) && (reactive <= 0.0))) && (historyPixel == pixelIndex));
    // Keep the receiver that carries a stationary window while the footprint still sees it. Picking the nearest tap anew
    // every phase can switch to a thin adjoining surface that the following phase misses entirely, rejecting a valid
    // window at an otherwise stationary edge.
    if (stationary && result.accepted) {
        centerIdentity = receiverIdentity;
        centerT = receiverT;
    }

    result.gathered = ((weightSum > 1.0e-6) && isfinite(weightSum) && all(isfinite(sum)));
    result.current = (result.gathered ? (sum / weightSum) : float4(0.0, 0.0, 0.0, 0.0));
    result.current.a = clamp(result.current.a, coverageMin, coverageMax);
    // The nearest surface the footprint sees supplies the air its coverage composites with: one surface's, whichever side
    // of a depth edge the jitter samples, so the air of a still edge stands.
    result.air = (hit ? sdfResolveAirAt(hitAt, render) : float4(0.0, 0.0, 0.0, 0.0));
    result.aired = hit;

    // A pixel that is not stationary keeps no phase, this frame's included: its window starts from the first frame it
    // stands still, so a pixel in motion writes an empty phases word and no word of the window.
    bool sampleValid = ((reactive <= 0.0) && result.gathered);
    uint storedPhases = (stationary ? historySurface[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] : 0u);

    result.phases = 0u;
    if (stationary && sampleValid) {
        // The phase's coverage and its color over its coverage, the mean of the covered samples' colors.
        uint code = sdfHistoryCoverageCode(result.current.a);
        uint packed = puckPackSharedExponent((sum.a > 1.0e-6) ? (sum.rgb / sum.a) : float3(0.0, 0.0, 0.0));
        uint storedCode = sdfHistoryPhaseCode(storedPhases, phase);
        uint storedColor = ((storedCode != 0u) ? historyWindowRW[sdfHistoryWindowWord(id, phase, extent)] : 0u);

        // While the view settles from a change that moved only draws (passGroup.temporalMoved), which it stands on after two
        // renders rather than a period, a still pixel whose phase changed past SdfResolvePhaseChange (a shadow edge a moved
        // draw carried across it, a body that left it) holds what stood there in every other phase: its window and its
        // history restart from this frame's samples, as a disoccluded pixel's do. A phase that holds its bits, as every
        // phase of a still pixel under steady light does, keeps both; any other change replaces the phases over a period.
        if ((passGroup.temporalMoved != 0u) && (storedCode != 0u) && sdfResolvePhaseChanged(code, packed, storedCode, storedColor)) {
            storedPhases = 0u;
            storedCode = 0u;
            storedColor = 0u;
            result.accepted = false;
        }

        result.phases = ((storedPhases & ~(0xFu << (4u * phase))) | (code << (4u * phase)));
        if ((storedCode == 0u) || (storedColor != packed)) {
            historyWindowRW[sdfHistoryWindowWord(id, phase, extent)] = packed;
        }
        // The air word holds the air the window's footprint last saw, from the window's first phase on, so a footprint
        // that sees no surface this phase composites its window's coverage with it, never with an older window's.
        if (hit || (storedPhases == 0u)) {
            uint air = sdfPackWindowAir(result.air);

            if (historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)] != air) {
                historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)] = air;
            }
        } else {
            result.air = sdfUnpackWindowAir(historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)]);
            result.aired = (result.air.y > 0.0);
        }

        // The window's mean: its coverage the phases' codes summed, exact; its premultiplied color the mean of each
        // phase's coverage times its color. A window that was complete before this frame keeps that mean, stored at this
        // pixel by the frame before (the history color; a complete stored phases word says that frame stored it
        // unzeroed), and replacing one phase changes it by an eighth of the phase's new term less its old one, which costs
        // the pixel one phase's word where summing the window again costs all eight:
        // - a phase whose word and coverage stand is carried exactly, since its difference is zero, so a still pixel under
        //   steady light shows the same bits every frame;
        // - the stored mean is a half float, so a phase that did change leaves the mean within an ulp of the full sum's.
        //   Every group of pixels sums its windows in full once a period, on its own frame of the period, so that rounding
        //   never gathers past a period. The turn is the group's, never the pixel's: a wave runs both paths when its lanes
        //   differ, and a turn that differed by pixel would put a summing lane in nearly every wave.
        result.complete = sdfHistoryPhasesComplete(result.phases);
        if (result.complete) {
            uint2 group = (id.xy / 8u);
            bool turn = ((((passGroup.historyFrames + group.x) + (3u * group.y)) % SDF_TEMPORAL_PERIOD) == 0u);
            float coverage = (float(sdfHistoryCoverageSteps(result.phases)) / float(SDF_TEMPORAL_PERIOD * SDF_HISTORY_COVERAGE_STEPS));

            [branch] if (sdfHistoryPhasesComplete(storedPhases) && !turn) {
                float3 term = (sdfHistoryPhaseCoverage(code) * puckUnpackSharedExponent(packed));
                float3 storedTerm = (sdfHistoryPhaseCoverage(storedCode) * puckUnpackSharedExponent(storedColor));

                result.accumulated = float4((historyColor.Load(int3(id.xy, 0)).rgb + ((term - storedTerm) / float(SDF_TEMPORAL_PERIOD))), coverage);
            } else {
                float3 windowColor = float3(0.0, 0.0, 0.0);
                float3 windowMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
                float3 windowMax = -windowMin;

                [unroll] for (uint sample = 0u; sample < SDF_TEMPORAL_PERIOD; sample++) {
                    // Decode the new phase too: using its unrounded gather while the other phases use their packed words
                    // would itself pulse.
                    uint word = ((sample == phase) ? packed : historyWindowRW[sdfHistoryWindowWord(id, sample, extent)]);
                    float3 term = (sdfHistoryPhaseCoverage(sdfHistoryPhaseCode(result.phases, sample)) * puckUnpackSharedExponent(word));

                    windowColor += term;
                    windowMin = min(windowMin, term);
                    windowMax = max(windowMax, term);
                }
                // A convex mean stays inside its terms' bounds: a constant component is preserved exactly even when the
                // division rounds just past it.
                result.accumulated = float4(clamp((windowColor / float(SDF_TEMPORAL_PERIOD)), windowMin, windowMax), coverage);
            }
            result.accepted = true;
            result.total = SDF_HISTORY_WEIGHT_CAP;
        }
    }
    if (!result.complete) {
        // The weighted mean of every sample the pixel has gathered: history clipped to this frame's neighbourhood and
        // weighed down by reactivity, then this frame's samples. While less than one sample's full weight is gathered, the
        // spatial path shows through. A complete window shows its own mean, so only an incomplete one reads the
        // reprojected history.
        float historyWeight = 0.0;
        float4 history = float4(0.0, 0.0, 0.0, 0.0);
        float4 previous = float4(0.0, 0.0, 0.0, 0.0);

        if (result.accepted || result.trail) {
            previous = sdfHistoryAt(historyPosition, extent);

            // Clipping infinity can produce NaN, and even zero history weight cannot remove it (NaN * 0 is NaN).
            bool finite = all(isfinite(previous));

            result.accepted = (result.accepted && finite);
            result.trail = (result.trail && finite);
            if (result.accepted && !result.trail) {
                float3 clipMin = boxMin;
                float3 clipMax = boxMax;

                sdfResolveVarianceBox((momentOne / 9.0), (momentTwo / 9.0), clipMin, clipMax);
                historyWeight = (clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP) * (1.0 - reactive));
                history = float4(
                    sdfFromYCoCg(sdfClipToBox(sdfToYCoCg(max(previous.rgb, 0.0)), clipMin, clipMax)),
                    clamp(previous.a, coverageMin, coverageMax)
                );
            }
        }
        if (result.trail) {
            // The trail's colour, its share of what the history carried laid over this frame's samples; its total is the
            // share left, which the receiver word holds under the trail mark.
            result.accumulated = lerp(result.current, previous, trailShare);
            result.total = (trailLeft * SDF_HISTORY_WEIGHT_CAP);
        } else {
            result.total = (historyWeight + weightSum);
            result.accumulated = (((history * historyWeight) + sum) / max(result.total, 1.0e-6));
        }
    }
    // The working history is half-float. A non-finite current sample contributes no reusable history, and a finite
    // reconstruction must remain representable when stored, so one bright transient cannot poison later frames.
    result.reusable = (all(isfinite(result.accumulated)) && isfinite(result.total));
    if (!result.reusable) {
        result.phases = 0u;
    }
    result.identity = centerIdentity;
    result.distance = centerT;
    result.generation = sdfHistoryIdentityGeneration(centerIdentity);
    // Use the same neighborhood and motion acceptance that reconstructed this pixel. A moving receiver needs accumulated
    // weight; a stationary one must have completed its jitter window.
    result.rate = 0u;
    if ((passGroup.viewsRate.x > 1u) && !result.trail && result.reusable && result.accepted && sampleValid && (coverageMin == 1.0) &&
        (result.complete || ((travel > SdfResolveStillTravel) && (historyWeightGathered >= 1.0)))) {
        float tolerance = max(0.001, (0.06 * boxMax.x));
        bool smooth = all((boxMax - boxMin) <= tolerance);

        [unroll] for (uint tap = 0u; tap < 9u; tap++) {
            smooth = (smooth && (identities[tap] == centerIdentity));
        }
        if (smooth) {
            result.rate = (((axisContrast.x <= (0.5 * tolerance)) ? 1u : 0u) | ((axisContrast.y <= (0.5 * tolerance)) ? 2u : 0u));
        }
    }
    return result;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint lane : SV_GroupIndex) {
    uint2 extent = passGroup.extent;
    uint2 render = passGroup.imageExtent;
    float2 jitter = passGroup.jitter;
    // Whether the view runs the temporal fragment, whose history color is the picture the composite reads, and whether
    // this frame resolves over it: a debug view that does not preserve the scene shows the spatial path alone.
    bool keeps = (passGroup.temporal != 0u);
    bool temporal = (keeps && sdfDebugPreservesScene(passGroup.debugMode));
    bool glassOutput = (passGroup.resolveGlassOutput != 0u);

    // Every pixel but an exact copy of its own sample reads its footprint's samples from the group's tile; the choice is
    // the dispatch's, so the whole group reaches the tile's barrier.
    if (temporal || any(render != extent)) {
        sdfResolveTileFill((groupId.xy * 8u), lane, extent, render);
    }
    if (all(id.xy < extent)) {
        // The spatial path at this frame's sample grid: the sample of render pixel i lies at i + 0.5 + jitter.
        bool unjittered = (!temporal || all(jitter == 0.0));
        float2 position = ((((float2(id.xy) + 0.5) * float2(render)) / float2(extent)) - 0.5);
        float3 airDirection = sdfResolveAirDirection(id.xy, extent);
        SdfResolveTemporalResult history;

        history.accepted = false;
        history.complete = false;
        history.total = 0.0;
        history.reactive = 0.0;
        history.accumulated = float4(0.0, 0.0, 0.0, 0.0);
        history.gathered = false;
        history.current = float4(0.0, 0.0, 0.0, 0.0);
        history.air = float4(0.0, 0.0, 0.0, 0.0);
        history.aired = false;
        history.trail = false;
        if (temporal) {
            history = sdfResolveTemporal(id, extent, render, jitter, airDirection);
        }

        // The spatial path shows where the history is rejected or holds less than one sample's weight, and by its
        // reactivity where the pixel is reactive; a pixel whose gathered weight covers it shows the mean alone and
        // reconstructs nothing. A reactive pixel gathers this frame's samples alone, whose weight swings about one sample's
        // as the jitter moves, so it takes the spatial path whatever it gathered (weighing the two by that weight would
        // switch a whole reactive screen between the two filters frame by frame), and it takes it on the unjittered grid, as
        // a view with no temporal path does: a screen reads its image along the unjittered ray, so that sample holds still.
        // Reactivity is the pixel's own sample's, so a jittered edge beside a screen keeps its history.
        float shown = (history.trail ? 1.0 : (history.accepted ? ((history.complete ? 1.0 : saturate(history.total)) * (1.0 - history.reactive)) : 0.0));
        bool still = (unjittered || (history.reactive > 0.0));
        float4 resolved = history.accumulated;
        float4 air = history.air;
        bool aired = history.aired;
        bool copied = false;
        uint2 copyWord = uint2(0u, 0u);

        if (shown < 1.0) {
            // A steady pixel whose history is rejected or still gathering shows this frame's gathered samples, the mean
            // its history restarts from, which costs it nothing more; only a reactive pixel, and a view with no temporal
            // path, reconstructs the grid.
            float4 spatial = history.current;

            if (!history.gathered || (history.reactive > 0.0)) {
                float4 spatialAir;

                sdfResolveSpatial(id.xy, (position - (still ? float2(0.0, 0.0) : jitter)),
                    (still && all(render == extent)), !keeps, passGroup.upscaleSharpness, render, spatial, spatialAir, copied, copyWord);
                if (!aired) {
                    air = spatialAir;
                }
            }
            // A history shown not at all contributes nothing, not even a non-finite mean through the blend.
            resolved = ((shown > 0.0) ? lerp(spatial, resolved, shown) : spatial);
            copied = (copied && (shown <= 0.0));
        }

        bool shows = all(isfinite(resolved));
        uint pixelIndex = ((id.y * extent.x) + id.x);
        if (keeps) {
            // This colour and its receiver always come from the same opaque image, for both reprojection and SSR.
            bool reusable = (temporal && history.reusable && shows);

            historyColorRW[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : float4(0.0, 0.0, 0.0, 0.0));
            if (temporal) {
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryIdentityWord, extent)] = history.identity;
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryReceiverWord, extent)] =
                    sdfHistoryPackReceiver(history.distance, (reusable ? history.total : 0.0), history.generation, history.rate, (reusable && history.trail));
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] = (reusable ? history.phases : 0u);
            }
        }
        if (glassOutput) {
            float2 at = (position - (unjittered ? float2(0.0, 0.0) : jitter));
            if (!temporal || sdfResolveGlassFootprint(at, render)) {
                // Use a positive filter for the current multilayer image at its actual jittered positions.
                sdfResolveSpatial(id.xy, at, (unjittered && all(render == extent)), true, 0.0, render, resolved, air, copied, copyWord);
                shows = all(isfinite(resolved));
            }
        }
        if (!keeps || glassOutput) {
            output[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : 0.0);
        }

        // The transport follows the colour shown, from the same current footprint when it contains glass.
        transportRW[pixelIndex] = (copied ? copyWord : (shows ? sdfPackTransport(resolved.a * air) : uint2(0u, 0u)));
        sdfWorkTexels = 1u;
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
