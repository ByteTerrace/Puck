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
//   saw no surface, the camera's rotation alone; a sample in a render tile whose survey shows one unmoved draw
//   (frame/sdf-view-tiles.hlsli) stands where it stood in the preceding frame, which the survey says without the draw
//   being read again;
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
#include "../frame/sdf-view-tiles.hlsli"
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
// last two words hold one sample's air (sdfPackSampleAir's packing), which every phase composites its window's coverage
// with (sdfResolveTemporal). Every phase weighs one eighth: the window is the
// mean of its phases' gathers, each the Gaussian-weighted mean of its nine samples, so it holds the supersampled image of
// the eight phases and its sum is invariant when the jitter repeats; an exponential mean capped at one period instead
// keeps favoring the latest phase, and clipping to its neighborhood destroys unsighted features. A complete window is
// summed in full once a period and otherwise keeps its mean and replaces one phase's term in it (sdfResolveTemporal).
// Every window access names the invocation's own pixel (sdfHistoryWindowWord takes no other), and a pixel keeps its window
// only while its history comes from that same pixel, so no invocation reads a word another invocation of the dispatch
// writes; a pixel whose history comes from elsewhere restarts its window at this frame's phase, and the phases its
// phases word leaves out are never read.
static const uint SdfWindowAirWord = SDF_TEMPORAL_PERIOD;
#if SDF_HISTORY_WINDOW_WORDS != (SDF_TEMPORAL_PERIOD + 2)
#error The stationary window holds a word a phase and the air's two words.
#endif
// The falloff of the Gaussian a sample is weighted by, over its squared distance in output pixels from the output
// pixel's center: 1 / (2 * 0.35^2), a reconstruction about as wide as one output pixel's box.
static const float SdfResolveFilterFalloff = 4.08;
// SdfResolveFilterFalloff * log2(e) so Gaussian weights execute a single SFU exp2 instruction.
static const float SdfResolveFilterFalloffLog2 = 5.88619577;
// Full-window re-summation cadence in frames (every 4 periods bounds half-float drift while cutting 7-plane reads 4x).
static const uint SdfResolveWindowTurnPeriod = (4u * SDF_TEMPORAL_PERIOD);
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
// Whether this frame is the turn of the invocation at `id`'s group of 8x8 pixels, one frame of each period, the same jitter
// phase every period: the frame its windows are summed in full and their air refreshed. The turn is the group's, never
// the pixel's, so a wave takes one path; groups take theirs on different frames, so no frame sums every window.
bool sdfResolveWindowTurn(uint3 id) {
    uint2 group = (id.xy / 8u);

    return ((((passGroup.historyFrames + group.x) + (3u * group.y)) % SdfResolveWindowTurnPeriod) == 0u);
}
// Uniform constant-buffer equality against sdfCurrentViewRows without materializing float4[6] in registers or local memory.
bool sdfResolveCameraStill() {
    return ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0) &&
        all(passGroup.viewPosition == passGroup.previousView[0].xyz) &&
        all(float4(passGroup.viewRight, passGroup.tanHalfFieldOfView) == passGroup.previousView[1]) &&
        all(float4(passGroup.viewUp, passGroup.aspectRatio) == passGroup.previousView[2]) &&
        all(passGroup.viewForward == passGroup.previousView[3].xyz) &&
        all(float2(passGroup.imageExtent) == passGroup.previousView[4].xy) &&
        all(float3(passGroup.nearDistance, passGroup.frustumOffset) == passGroup.previousView[5].xyz));
}
// How far, as a share of its scaled inverse distance, a phase's nearest surface may lie from the window's air and still be
// the surface the air is of: a still surface's nearest tap moves with the jitter by a pixel's footprint, which at a
// grazing angle changes its distance by a percent or so, while the two sides of a depth edge lie far further apart.
static const float SdfResolveAirSurface = 0.02;

float sdfYCoCgLuma(float3 color) {
    return ((0.25 * color.r) + (0.5 * color.g) + (0.25 * color.b));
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
// The weight a sample takes in the blend of a pixel without a complete stationary window: one over one plus its
// luminance on the display (`storedLuma`, its YCoCg luma at the stored light scale, carried to the display by the view's
// exposure). In linear light an edge's bright samples carry each frame's mean wherever the jitter puts them, and the
// history, clipped to that neighbourhood, follows, so a lit edge flickers while the view moves; weighed so, the blend
// is the mean of the samples' display brightness, which the jitter moves far less. A complete window is the exact mean
// of its phases and takes none of it.
float sdfResolveBrightnessWeight(float storedLuma) {
    float exposed = (max(storedLuma, 0.0) * (max(passGroup.exposure, 0.0) / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale)));

    return (1.0 / (1.0 + exposed));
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
// The render samples an output group's footprints read, loaded once for the group (sdfResolveTileFill): a rectangle from
// sdfResolveTileOrigin, sdfResolveTileSize samples a side and at most SdfResolveTileEdge, stored SdfResolveTileEdge to a
// row. The resolve reads its samples from the tile alone and never from their resources, which keeps one copy of the
// sample load in the kernel rather than one a tap; so the tile is the union of what every path of the dispatch reads
// for any pixel of the group this frame (sdfResolveTileBounds). A fixed tile of SdfResolveTileEdge from two samples
// before the first center holds every sample any footprint of the group reads whenever the render grid is no larger than
// the output on either axis (the group's 3x3 centers lie from floor(low) to eight samples past it at any jitter, their
// taps one sample about them, and the spatial path's 4x4 taps reach from two before floor(low) to nine past it), and the
// host never renders above the output (RenderGraphExtent.Quantize caps every render fraction at one).
static const uint SdfResolveGroupX = 8u;
static const uint SdfResolveGroupY = 8u;
static const uint SdfResolveGroupThreads = 64u;
static const int SdfResolveTileEdgeX = 12;
static const int SdfResolveTileEdgeY = 12;
static const uint SdfResolveSurveyX = 3u;
static const uint SdfResolveSurveyY = 3u;
static const uint SdfResolveTileSamples = (uint)(SdfResolveTileEdgeX * SdfResolveTileEdgeY);
static const uint SdfResolveSurveyCount = (SdfResolveSurveyX * SdfResolveSurveyY);
groupshared uint2 sdfResolveTileColor[SdfResolveTileSamples];
// A slot plus one for a sample with glass image data, with the high bit set for a shaded interface or medium.
static const uint SdfResolveGlassCovered = 0x80000000u;
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
groupshared uint sdfResolveTileGlass[SdfResolveTileSamples];
#else
groupshared uint sdfResolveOpaqueGlassMask;
#endif
// Packed normal word in x, asuint(t * dot(normal, rayDir)) in y (8 bytes vs 16 bytes for float4).
groupshared uint2 sdfResolveTilePlane[SdfResolveTileSamples];
// A sample's identity, zero with no surface, and its ray distance's bits.
groupshared uint2 sdfResolveTileSurface[SdfResolveTileSamples];
// Low 16 bits: f32tof16(reactive); bits 16..17: base smooth-rate mask; bits 18..19: held (1.5x) smooth-rate mask;
// bits 20..28: draw generation tag (9 bits).
groupshared uint sdfResolveTileMeta[SdfResolveTileSamples];
static const uint SdfResolveMetaGenShift = 20u;
static int2 sdfResolveTileOrigin = int2(0, 0);
static int2 sdfResolveTileSize = int2(SdfResolveTileEdgeX, SdfResolveTileEdgeY);
// The survey words (frame/sdf-view-tiles.hlsli) covering the tile's render-tile footprint.
groupshared uint sdfResolveTileSurvey[SdfResolveSurveyCount];
static uint2 sdfResolveSurveyOrigin = uint2(0u, 0u);
// Non-zero when any sample in the loaded tile holds a surface hit, non-zero color, or reactivity.
groupshared uint sdfResolveTileAnyHit;
// Non-zero when at least one survey cell overlapping this tile can qualify for quarter-rate shading.
groupshared uint sdfResolveTileCanRate;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
// Non-zero when any inner sample in this tile is reactive or lies on a non-static/non-rigid draw.
groupshared uint sdfResolveTileNeedsFallback;
#endif
#if defined(SDF_RESOLVE_NO_WINDOW)
// Scratch layout inside the unused historyWindowRW buffer during temporal final resolve:
// [0..2]: DispatchIndirect args for deferred moving/reactive opaque 8x8 tiles (ResolveOpaque);
// [3..5]: DispatchIndirect args for glass-touched 8x8 tiles (ResolveGlass);
// [8 .. 8+totalTiles-1]: packed (groupX | (groupY << 16)) moving/reactive opaque tile list;
// [8+totalTiles .. 8+2*totalTiles-1]: packed (groupX | (groupY << 16)) glass tile list.
static const uint SdfResolveMovingArgsWord = 0u;
static const uint SdfResolveGlassArgsWord = 3u;
static const uint SdfResolveListBaseWord = 8u;

uint sdfResolveTotalTiles(uint2 extent) {
    uint2 groups = ((extent + 7u) / 8u);
    return (groups.x * groups.y);
}
void sdfResolveAppendTile(uint argsWord, uint listOffset, uint2 tileGroup) {
    uint words;
    uint stride;

    historyWindowRW.GetDimensions(words, stride);

    uint slot;
    InterlockedAdd(historyWindowRW[argsWord], 1u, slot);
    if (slot == 0u) {
        historyWindowRW[argsWord + 1u] = 1u;
        historyWindowRW[argsWord + 2u] = 1u;
    }
    if ((listOffset + slot) < words) {
        historyWindowRW[listOffset + slot] = (tileGroup.x | (tileGroup.y << 16u));
    }
}
#endif
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
// Conservative zero-motion proof for static rigid mesh draws without pulling bend, skin, thin, or displacement code.
bool sdfResolveDrawStaticRigid(uint identity) {
    if (sdfVisibilityKind(identity) != SDF_VISIBILITY_KIND_MESH) {
        return false;
    }
    uint draw = sdfVisibilitySource(identity);
    if (draw >= passGroup.meshDraws) {
        return false;
    }
    uint record = sdfMeshRecord(draw);
    if ((sdfMeshRecordWord((record + SDF_MESH_SELECTION_WORD) + 3u) & SDF_MESH_ABSENT_FLAG) != 0u) {
        return false;
    }
    uint flags = sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD);
    if ((flags & SDF_MESH_SKIN_FLAG) != 0u) {
        return false;
    }
    if (((flags & SDF_MESH_BEND_FLAG) != 0u) &&
        ((asuint(passGroup.previousView[3].w) != asuint(passGroup.flowClock)) ||
         any(asuint(passGroup.previousFlowLanes) != asuint(passGroup.worldLanes)))) {
        return false;
    }
    if (((flags & SDF_MESH_THIN_FLAG) != 0u) &&
        (SDF_THIN_VIEWER.w != 0.0) &&
        any(asuint(SDF_THIN_VIEWER.xyz) != asuint(passGroup.previousView[0].xyz))) {
        return false;
    }
    if (sdfMeshDisplacementEntry(record) != SDF_FRAME_SAMPLED_NONE) {
        return false;
    }
    if (asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD)) != SDF_TRANSFORM_SLOT_NONE) {
        return false;
    }
    uint word = sdfMeshPreviousPoseWord(record);
    [loop] for (uint at = 0u; (at < SDF_MESH_POSE_WORDS); at++) {
        if (sdfMeshRecordWord(record + at) != sdfPreviousMeshTransforms[word + at]) {
            return false;
        }
    }
    return true;
}
#endif

// The render-grid position an output pixel's center falls on, the first sample's center at zero: where the spatial path
// reconstructs, before the jitter.
float2 sdfResolvePosition(uint2 pixel, uint2 extent, uint2 render) {
    return ((((float2(pixel) + 0.5) * float2(render)) / float2(extent)) - 0.5);
}
// How far, in render samples, a position the kernel computes may lie from the same position in exact arithmetic: a few
// float ulps at the largest extent, well inside this.
static const float SdfResolveTileSlack = (1.0 / 32.0);
// The range of render samples along one axis that the group of output pixels from `first` to `last` reads, both ends
// included: the temporal path's 3x3 about each pixel's nearest sample under the jitter `jitter`, and the 5x5 of the axis
// contrast in a view that marks smooth axes (`reach` two, else one); the spatial path's 4x4 at the jittered and the
// unjittered position; and the glass footprints within both, and the 3x3 about each center that sdfResolveGlassNear reads
// where `glassNear`. `center` and `centerLast` are the first and last pixels' centers on the render grid; each end
// widens by SdfResolveTileSlack, so every position a pixel computes lies inside whatever its rounding. A spatial view
// (`temporal` false) reads the unjittered 4x4 alone.
int2 sdfResolveTileBounds(float center, float centerLast, float jitter, int reach, bool temporal, bool glassNear, uint dims) {
    float low = (center - SdfResolveTileSlack);
    float high = (centerLast + SdfResolveTileSlack);
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    // Static temporal resolve executes neither the 4x4 spatial filter nor glass reads, only the jittered neighborhood.
    return int2(((int)floor(low - jitter) - reach), ((int)floor(high - jitter) + reach));
#else
    float top = (float(dims) - 1.0);
    // The spatial path's footprint origin is its clamped position's floor, and its taps reach one before it and two past.
    int first = ((int)floor(clamp((low - 0.5), 0.0, top)) - 1);
    int last = ((int)floor(clamp((high - 0.5), 0.0, top)) + 2);

    if (temporal) {
        first = min(first, ((int)floor(clamp(((low - 0.5) - jitter), 0.0, top)) - 1));
        last = max(last, ((int)floor(clamp(((high - 0.5) - jitter), 0.0, top)) + 2));
        first = min(first, ((int)floor(low - jitter) - reach));
        last = max(last, ((int)floor(high - jitter) + reach));
        if (glassNear) {
            first = min(first, (int)floor(low - 1.0));
            last = max(last, ((int)floor(high - 1.0) + 2));
        }
    }
    return int2(first, last);
#endif
}

#if defined(SDF_RESOLVE_OPAQUE_ONLY) || defined(SDF_RESOLVE_GLASS_ONLY)
bool sdfResolveGroupHasGlass(uint2 first, uint2 extent, uint2 render) {
    return sdfGlassOutputTileActive(sdfGlassTiles, first, extent, render);
}
#endif

// Reads one render sample from its own resources into packed LDS representation, caching draw generation once per sample.
void sdfResolveSampleLoadPacked(int2 position, uint2 render, float2 invRender, ViewportData view, bool temporal, bool loadSurface,
    out uint2 outColor, out uint2 outSurface, out uint2 outPlane, out uint outMeta
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    , out bool outNeedsFallback
#endif
    ) {
    uint2 pixel = sdfResolveClamp(position, render);

    outColor = puckPackHalf4(currentColor.Load(int3(pixel, 0)));
    outSurface = uint2(0u, 0u);
    outPlane = uint2(0u, 0u);
    outMeta = 0u;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    outNeedsFallback = false;
#endif
    if (loadSurface) {
        uint record = sdfVisibilityRecord(pixel, 0u, render);
        SdfVisibility visibility = sdfLoadVisibility(record);
        uint sampleIdx = sdfReactivityIndex(pixel, 0u, render);
        float reactive = (temporal ? reactivity[sampleIdx] : 0.0);
        bool hit = sdfVisibilityHit(visibility);

        outMeta = (f32tof16(reactive) & 0xFFFFu);
        outSurface = uint2((hit ? visibility.identity : 0u), asuint(visibility.t));
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
        if (reactive > 0.0) {
            outNeedsFallback = true;
        }
#endif
        if (and(temporal, hit)) {
            bool waveSameId = WaveActiveAllEqual(visibility.identity);
            uint gen;
            if (waveSameId) {
                uint firstGen = (WaveIsFirstLane() ? (sdfHistoryIdentityGeneration(visibility.identity) & SdfHistoryGenMask) : 0u);
                gen = WaveReadLaneFirst(firstGen);
            } else {
                gen = (sdfHistoryIdentityGeneration(visibility.identity) & SdfHistoryGenMask);
            }
            outMeta |= (gen << SdfResolveMetaGenShift);
            float3 direction = cameraRayDirection(view, ((float2(pixel) + 0.5) * invRender));
            uint packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
            float3 normal = sdfVisibilityUnpackNormal(packedNormal);

            outPlane = uint2(packedNormal, asuint(visibility.t * dot(normal, direction)));
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
            if ((passGroup.temporalMoved != 0u) && !outNeedsFallback) {
                bool rigid;
                if (waveSameId) {
                    bool firstRigid = (WaveIsFirstLane() ? sdfResolveDrawStaticRigid(visibility.identity) : false);
                    rigid = WaveReadLaneFirst(firstRigid);
                } else {
                    rigid = sdfResolveDrawStaticRigid(visibility.identity);
                }
                if (!rigid) {
                    outNeedsFallback = true;
                }
            }
#endif
        }
    }
}
uint sdfResolveTileEntry(int2 position);
float4 sdfResolveTileColorAt(int2 position);
bool sdfResolveTileMayRate(int2 position, uint2 render, bool surveys, bool cameraStill);
static const float SdfResolveSmoothHold = 1.5;

void sdfResolveTileFill(uint2 first, uint lane, uint2 extent, uint2 render, float2 jitter, bool temporal, bool glassRead,
    bool glassNear, bool surveys) {
    float2 scale = (float2(render) / float2(extent));
    float2 low = (((float2(first) + 0.5) * scale) - 0.5);
    float2 center = ((float2(first) + 0.5) * scale);
    float2 centerLast = ((float2(first + uint2((SdfResolveGroupX - 1u), (SdfResolveGroupY - 1u))) + 0.5) * scale);
    int reach = ((passGroup.viewsRate.x > 1u) ? 2 : 1);
    int2 x = sdfResolveTileBounds(center.x, centerLast.x, jitter.x, reach, temporal, glassNear, render.x);
    int2 y = sdfResolveTileBounds(center.y, centerLast.y, jitter.y, reach, temporal, glassNear, render.y);
    int2 fixedOrigin = (int2(floor(low)) - 2);
    bool2 fits = bool2(((x.y - x.x) < SdfResolveTileEdgeX), ((y.y - y.x) < SdfResolveTileEdgeY));

    sdfResolveTileOrigin = int2((fits.x ? x.x : fixedOrigin.x), (fits.y ? y.x : fixedOrigin.y));
    sdfResolveTileSize = int2((fits.x ? ((x.y - x.x) + 1) : SdfResolveTileEdgeX), (fits.y ? ((y.y - y.x) + 1) : SdfResolveTileEdgeY));
    sdfResolveSurveyOrigin = (sdfResolveClamp(sdfResolveTileOrigin, render) / SDF_VISIBILITY_GROUP_EDGE);
    bool cameraStill = sdfResolveCameraStill();
    if (lane == 0u) {
        sdfResolveTileAnyHit = 0u;
        sdfResolveTileCanRate = 0u;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
        sdfResolveTileNeedsFallback = 0u;
#endif
    }
    bool laneCanRate = false;
    if (lane < SdfResolveSurveyCount) {
        uint2 tile = (sdfResolveSurveyOrigin + uint2((lane % SdfResolveSurveyX), (lane / SdfResolveSurveyX)));
        uint2 tiles = ((render + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE);
        uint survey = 0u;

        // A view that does not survey binds the tables' dummy at the rate tiles, which no lane may read past.
        [branch] if (and(surveys, all(tile < tiles))) {
            survey = sdfViewsRateTiles[sdfViewsRateTileWord(0u, ((tile.y * tiles.x) + tile.x))];
        }
        sdfResolveTileSurvey[lane] = survey;
        bool singleUnmoved = ((survey & (SdfViewsRateSurface | SdfViewsRateUnmoved)) == (SdfViewsRateSurface | SdfViewsRateUnmoved));
        laneCanRate = (!surveys || (singleUnmoved ? ((survey & SdfViewsRateNoGlint) != 0u) : !cameraStill));
    }
    if (WaveActiveAnyTrue(laneCanRate) && WaveIsFirstLane()) {
        sdfResolveTileCanRate = 1u;
    }

    // The outer reach-2 ring is read only for luma contrast, never for visibility, normal, reactivity, or air.
    int2 innerX = ((reach > 1) ? sdfResolveTileBounds(center.x, centerLast.x, jitter.x, 1, temporal, glassNear, render.x) : x);
    int2 innerY = ((reach > 1) ? sdfResolveTileBounds(center.y, centerLast.y, jitter.y, 1, temporal, glassNear, render.y) : y);
    ViewportData fillView = worldView();
    float2 invRender = (1.0 / float2(render));
    uint tileW = (uint)sdfResolveTileSize.x;
    uint tileCount = (tileW * (uint)sdfResolveTileSize.y);
    bool laneAnyHit = false;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    bool laneNeedsFallback = false;
#endif
    [loop] for (uint idx = lane; idx < tileCount; idx += SdfResolveGroupThreads) {
        int2 local = int2((int)(idx % tileW), (int)(idx / tileW));
        uint entry = (uint)((local.y * SdfResolveTileEdgeX) + local.x);
        int2 at = (sdfResolveTileOrigin + local);
        bool loadSurface = ((at.x >= innerX.x) && (at.x <= innerX.y) && (at.y >= innerY.x) && (at.y <= innerY.y));
        uint2 color;
        uint2 surface;
        uint2 plane;
        uint meta;
        uint glass = 0u;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
        bool sampleFallback = false;
        sdfResolveSampleLoadPacked(at, render, invRender, fillView, temporal, loadSurface, color, surface, plane, meta, sampleFallback);
        laneNeedsFallback = (laneNeedsFallback || sampleFallback);
#else
        sdfResolveSampleLoadPacked(at, render, invRender, fillView, temporal, loadSurface, color, surface, plane, meta);
#endif
        laneAnyHit = (laneAnyHit || (surface.x != 0u) || any(color != 0u) || ((meta & 0xFFFFu) != 0u));
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
        uint2 pixel = sdfResolveClamp(at, render);
        uint slot;

        if (glassRead && sdfGlassTileShownSlot(sdfGlassTiles, pixel, render, slot)) {
            uint filter = sdfGlassImage[sdfGlassImageFilterWord(slot, sdfGlassTilePlace(pixel))];

            glass = ((slot + 1u) | (((filter & SdfGlassSkyFilterWritten) != 0u) ? SdfResolveGlassCovered : 0u));
        }
#endif
        sdfResolveTileColor[entry] = color;
        sdfResolveTileSurface[entry] = surface;
        sdfResolveTilePlane[entry] = plane;
        sdfResolveTileMeta[entry] = meta;
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
        sdfResolveTileGlass[entry] = glass;
#endif
    }
    if (WaveActiveAnyTrue(laneAnyHit) && WaveIsFirstLane()) {
        sdfResolveTileAnyHit = 1u;
    }
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    if (WaveActiveAnyTrue(laneNeedsFallback) && WaveIsFirstLane()) {
        sdfResolveTileNeedsFallback = 1u;
    }
#endif
    GroupMemoryBarrierWithGroupSync();

#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    if (sdfResolveTileNeedsFallback != 0u) {
        return;
    }
#endif
    // Precompute smooth-rate bits once per candidate render sample over only the active [rateMin..rateMax] box;
    // skip the entire loop and barrier on pure-sky tiles and when every overlapping survey cell disqualifies rating.
    if (and(and(temporal, (passGroup.viewsRate.x > 1u)), and((sdfResolveTileAnyHit != 0u), (sdfResolveTileCanRate != 0u)))) {
        int2 rateMin = max(int2(floor((center - SdfResolveTileSlack) - jitter)), sdfResolveTileOrigin);
        int2 rateMax = min(int2(floor((centerLast + SdfResolveTileSlack) - jitter)), ((sdfResolveTileOrigin + sdfResolveTileSize) - 1));
        int2 rateSpan = max(((rateMax - rateMin) + 1), int2(0, 0));
        uint rateW = (uint)rateSpan.x;
        uint rateCount = (rateW * (uint)rateSpan.y);

        [loop] for (uint rIdx = lane; rIdx < rateCount; rIdx += SdfResolveGroupThreads) {
            int2 at = (rateMin + int2((int)(rIdx % rateW), (int)(rIdx / rateW)));
            uint entry = sdfResolveTileEntry(at);

            if ((sdfResolveTileSurface[entry].x != 0u) && sdfResolveTileMayRate(at, render, surveys, cameraStill)) {
                float3 bMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
                float3 bMax = -bMin;
                uint id0 = sdfResolveTileSurface[entry].x;
                bool same = true;

                [loop] for (int dy = -1; dy <= 1; dy++) {
                    [unroll] for (int dx = -1; dx <= 1; dx++) {
                        uint e = sdfResolveTileEntry(at + int2(dx, dy));
                        float4 c = puckUnpackHalf4(sdfResolveTileColor[e]);
                        float3 ycc = sdfToYCoCg(c.rgb);

                        same = (same && (sdfResolveTileSurface[e].x == id0) && (c.a == 1.0));
                        bMin = min(bMin, ycc);
                        bMax = max(bMax, ycc);
                    }
                    if (!same) {
                        break;
                    }
                }

                float baseTol = max(0.001, (0.06 * bMax.x));
                float heldTol = (baseTol * SdfResolveSmoothHold);

                if (same && all((bMax - bMin) <= heldTol)) {
                    float2 contrast = float2(0.0, 0.0);

                    [loop] for (int a = -1; a <= 1; a++) {
                        float rx0 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(-2, a)).rgb);
                        float rx1 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(-1, a)).rgb);
                        float rx2 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(0, a)).rgb);
                        float rx3 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(1, a)).rgb);
                        float rx4 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(2, a)).rgb);

                        contrast.x = max(contrast.x, max(abs(rx2 - rx0), max(abs(rx3 - rx1), abs(rx4 - rx2))));
                    }
                    [loop] for (int c = -1; c <= 1; c++) {
                        float cy0 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(c, -2)).rgb);
                        float cy1 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(c, -1)).rgb);
                        float cy2 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(c, 0)).rgb);
                        float cy3 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(c, 1)).rgb);
                        float cy4 = sdfYCoCgLuma(sdfResolveTileColorAt(at + int2(c, 2)).rgb);

                        contrast.y = max(contrast.y, max(abs(cy2 - cy0), max(abs(cy3 - cy1), abs(cy4 - cy2))));
                    }

                    uint baseBits = (all((bMax - bMin) <= baseTol)
                        ? (((contrast.x <= baseTol) ? 1u : 0u) | ((contrast.y <= baseTol) ? 2u : 0u)) : 0u);
                    uint heldBits = (((contrast.x <= heldTol) ? 1u : 0u) | ((contrast.y <= heldTol) ? 2u : 0u));

                    sdfResolveTileMeta[entry] |= ((baseBits | (heldBits << 2u)) << 16u);
                }
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
}
// The tile entry of a render-grid position. The tile holds every position the group reads; the clamp keeps an index in
// the tile whatever a caller passes.
uint sdfResolveTileEntry(int2 position) {
    int2 local = clamp((position - sdfResolveTileOrigin), int2(0, 0), (sdfResolveTileSize - 1));

    return (uint)((local.y * SdfResolveTileEdgeX) + local.x);
}
bool sdfResolveSampleUnmoved(int2 position, uint2 render) {
    int2 tile = clamp((int2(sdfResolveClamp(position, render) / SDF_VISIBILITY_GROUP_EDGE) - int2(sdfResolveSurveyOrigin)),
        int2(0, 0), int2((int)(SdfResolveSurveyX - 1u), (int)(SdfResolveSurveyY - 1u)));
    uint survey = sdfResolveTileSurvey[((uint)tile.y * SdfResolveSurveyX) + (uint)tile.x];

    return ((survey & (SdfViewsRateSurface | SdfViewsRateUnmoved)) == (SdfViewsRateSurface | SdfViewsRateUnmoved));
}
// Whether the sample's render tile can qualify for quarter-rate shading, from its surface-pass survey: skips glossy
// single-surface tiles unconditionally, and mixed/moved tiles while the camera stands still.
bool sdfResolveTileMayRate(int2 position, uint2 render, bool surveys, bool cameraStill) {
    if (!surveys) {
        return true;
    }
    int2 tile = clamp((int2(sdfResolveClamp(position, render) / SDF_VISIBILITY_GROUP_EDGE) - int2(sdfResolveSurveyOrigin)),
        int2(0, 0), int2((int)(SdfResolveSurveyX - 1u), (int)(SdfResolveSurveyY - 1u)));
    uint survey = sdfResolveTileSurvey[((uint)tile.y * SdfResolveSurveyX) + (uint)tile.x];
    bool singleUnmoved = ((survey & (SdfViewsRateSurface | SdfViewsRateUnmoved)) == (SdfViewsRateSurface | SdfViewsRateUnmoved));

    if (singleUnmoved) {
        return ((survey & SdfViewsRateNoGlint) != 0u);
    }
    return !cameraStill;
}
// One render sample's lit color from the group's tile. The lit image is half-float
// (RenderGraphPackageCatalog.WorkingFormat), so the tile's packed color is the color loaded.
float4 sdfResolveTileColorAt(int2 position) {
    return puckUnpackHalf4(sdfResolveTileColor[sdfResolveTileEntry(position)]);
}
// The air views stored for the render sample at a grid position (sdfPackSampleAir).
float4 sdfResolveAirAt(int2 position, uint2 render) {
    return sdfUnpackTransport(sampleAir[sdfReactivityIndex(sdfResolveClamp(position, render), 0u, render)]);
}
// A sample's receiver distance along `receiverDirection` from its packed tangent plane (normal word + plane.w bits).
float sdfResolveReceiverDistancePacked(float sampleT, uint2 packedPlane, float3 receiverDirection) {
    float3 normal = sdfVisibilityUnpackNormal(packedPlane.x);
    float facing = dot(normal, receiverDirection);

    if (abs(facing) <= 1.0e-6) {
        return sampleT;
    }

    float t = (asfloat(packedPlane.y) / facing);

    return ((isfinite(t) && (t > 0.0) && (t <= passGroup.farDistance)) ? t : sampleT);
}
// The history color at a continuous output position, the first texel's center at zero, each texel clamped to the image:
// exact single texel load when aligned, and 5-tap bilinear Catmull-Rom when sub-pixel shifted.
float4 sdfHistoryAt(float2 position, uint2 dims) {
    float2 origin = floor(position);
    float2 f = (position - origin);

    if (all(abs(f) < 1.0e-4)) {
        return historyColor.Load(int3(sdfResolveClamp(int2(origin), dims), 0));
    }

#if defined(SDF_RESOLVE_NO_WINDOW)
    float2 invDims = (1.0 / float2(dims));
    float2 halfTexel = (0.5 * invDims);
    float2 uv = clamp(((position + 0.5) * invDims), halfTexel, (1.0 - halfTexel));
    return historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], uv, 0.0);
#else
    float2 invDims = (1.0 / float2(dims));
    float2 halfTexel = (0.5 * invDims);
    float2 maxUv = (1.0 - halfTexel);
    float4 wx = puckCatmullRomWeights(f.x);
    float4 wy = puckCatmullRomWeights(f.y);
    float2 w0 = float2(wx.x, wy.x);
    float2 w12 = float2((wx.y + wx.z), (wy.y + wy.z));
    float2 w3 = float2(wx.w, wy.w);
    float2 offset12 = (float2(wx.z, wy.z) / max(w12, 1.0e-6));
    float2 tc0 = clamp(((origin - 0.5) * invDims), halfTexel, maxUv);
    float2 tc12 = clamp((((origin + 0.5) + offset12) * invDims), halfTexel, maxUv);
    float2 tc3 = clamp(((origin + 2.5) * invDims), halfTexel, maxUv);

    float s0 = (w12.x * w0.y);
    float s1 = (w0.x * w12.y);
    float s2 = (w12.x * w12.y);
    float s3 = (w3.x * w12.y);
    float s4 = (w12.x * w3.y);
    float4 color = (s0 * historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], float2(tc12.x, tc0.y), 0.0))
        + (s1 * historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], float2(tc0.x, tc12.y), 0.0))
        + (s2 * historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], float2(tc12.x, tc12.y), 0.0))
        + (s3 * historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], float2(tc3.x, tc12.y), 0.0))
        + (s4 * historyColor.SampleLevel(samplers[SDF_FILTER_LINEAR], float2(tc12.x, tc3.y), 0.0));

    return (color / (s0 + s1 + s2 + s3 + s4));
#endif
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
    bool allOpaque = true;
    bool allEmpty = true;

    [loop] for (uint tap = 0u; tap < 16u; tap++) {
        float4 tapColor = float4(0.0, 0.0, 0.0, 0.0);

        if (puckReconstructionReads(footprint, tap)) {
            int2 at = (footprint.origin + puckReconstructionTapOffset(tap));
            uint entry = sdfResolveTileEntry(at);
            uint2 surface = sdfResolveTileSurface[entry];
            uint2 cell = uint2((tap & 3u), (tap >> 2u));
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
            tapColor = puckUnpackHalf4(sdfResolveTileColor[entry]);
#else
            uint slot = (glass ? (sdfResolveTileGlass[entry] & ~SdfResolveGlassCovered) : 0u);

            // The whole grid is current, so the tap's color is its clamped sample's (puckReconstructionTapWithin).
            tapColor = ((slot > 0u) ? sdfGlassImageColor(sdfGlassImage, (slot - 1u), sdfResolveClamp(at, render)) : puckUnpackHalf4(sdfResolveTileColor[entry]));
#endif
            allOpaque = (allOpaque && (tapColor.a >= 1.0));
            allEmpty = (allEmpty && (tapColor.a <= 0.0));
            if (all(cell >= 1u) && all(cell <= 2u) && (surface.x != 0u) && (asfloat(surface.y) < nearest)) {
                nearest = asfloat(surface.y);
                nearestAt = at;
                seen = true;
            }
        }
        puckReconstructionAdd(footprint, tap, tapColor, colors);
    }
    color = puckReconstructionFinish(footprint, colors);
    if (allOpaque) {
        color.a = 1.0;
    } else if (allEmpty) {
        color.a = 0.0;
    }
    if (seen) {
        air = sdfResolveAirAt(nearestAt, render);
    }
}

#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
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
// Whether the current output footprint shows glass at any jitter: the union of sdfResolveGlassFootprint's four taps over
// every offset in the jitter's half-sample square, the 3x3 samples about the unjittered position. A silhouette's pixel
// whose own footprint meets the glass on some phases and not others is near it on every phase, so its glass window
// keeps all of them and shows their mean.
bool sdfResolveGlassNear(float2 position) {
    int2 at = int2(floor(position - 0.5));
    uint covered = 0u;

    [unroll] for (uint tap = 0u; tap < 9u; tap++) {
        covered |= sdfResolveTileGlass[sdfResolveTileEntry(at + int2((int)(tap % 3u), (int)(tap / 3u)))];
    }
    return ((covered & SdfResolveGlassCovered) != 0u);
}
#endif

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
    // Whether the pixel's footprint stands still with a valid, unreactive sample this frame, the condition a stationary
    // window, the opaque one or the glass one (sdfResolveGlassWindow), keeps its phases under.
    bool stationary;
    // Whether the pixel trails (passGroup.historyTrail): it shows its mean whole, and writes the trail mark with the share
    // of the earlier surface left as its total.
    bool trail;
};

// The temporal path: this frame's 3x3 samples joined by the history the pixel's motion reaches.
SdfResolveTemporalResult sdfResolveTemporal(uint3 id, uint2 extent, uint2 render, float2 jitter, bool hasAir) {
    SdfResolveTemporalResult result;
    ViewportData view = worldView();
    float2 scale = (float2(extent) / float2(render));
    float2 center = ((float2(id.xy) + 0.5) / scale);
    int2 nearest = int2(floor(center - jitter));
    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    float weightSum = 0.0;
    float coverageMin = 1.0;
    float coverageMax = 0.0;
    bool hit = false;
    float hitT = 0.0;
    int2 hitAt = int2(0, 0);
    bool cameraStill = sdfResolveCameraStill();
    bool footprintStill = cameraStill;
    float nearestWeight = -1.0;
    uint centerEntry = 0u;
    uint centerIdentity = 0u;
    float centerT = 0.0;
    uint firstIdentity = 0u;
    bool allSameIdentity = true;
    bool interior = (all(nearest >= 1) && all((nearest + 1) < int2(render)));
    float2 baseOffset = (((float2(nearest) + 0.5 + jitter) - center) * scale);
    float3 gaussX = float3(
        exp2(-SdfResolveFilterFalloffLog2 * ((baseOffset.x - scale.x) * (baseOffset.x - scale.x))),
        exp2(-SdfResolveFilterFalloffLog2 * (baseOffset.x * baseOffset.x)),
        exp2(-SdfResolveFilterFalloffLog2 * ((baseOffset.x + scale.x) * (baseOffset.x + scale.x))));
    float3 gaussY = float3(
        exp2(-SdfResolveFilterFalloffLog2 * ((baseOffset.y - scale.y) * (baseOffset.y - scale.y))),
        exp2(-SdfResolveFilterFalloffLog2 * (baseOffset.y * baseOffset.y)),
        exp2(-SdfResolveFilterFalloffLog2 * ((baseOffset.y + scale.y) * (baseOffset.y + scale.y))));

    result.reactive = 0.0;
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    float3 rgbMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
    float3 rgbMax = -rgbMin;
#endif
    [unroll] for (int dy = -1; dy <= 1; dy++) {
        [unroll] for (int dx = -1; dx <= 1; dx++) {
            int2 position = (nearest + int2(dx, dy));
            uint2 pixel = (interior ? uint2(position) : sdfResolveClamp(position, render));
            uint entry = sdfResolveTileEntry(position);
            float4 color = puckUnpackHalf4(sdfResolveTileColor[entry]);
            uint2 surf = sdfResolveTileSurface[entry];
            uint tapIdentity = surf.x;
            float tapT = asfloat(surf.y);
            bool tapHit = (tapIdentity != 0u);
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
            // Tile fill already deferred any tile containing a reactive inner sample.
            const float tapReactive = 0.0;
            rgbMin = min(rgbMin, color.rgb);
            rgbMax = max(rgbMax, color.rgb);
#else
            float tapReactive = f16tof32(sdfResolveTileMeta[entry] & 0xFFFFu);
#endif
            float weight;
            if (interior) {
                weight = (gaussX[dx + 1] * gaussY[dy + 1]);
            } else {
                float2 offset = (((float2(pixel) + 0.5 + jitter) - center) * scale);
                weight = exp2(-SdfResolveFilterFalloffLog2 * dot(offset, offset));
            }
            footprintStill = (footprintStill && (tapReactive <= 0.0));
            if ((dx == -1) && (dy == -1)) {
                firstIdentity = tapIdentity;
            } else {
                allSameIdentity = (allSameIdentity && (tapIdentity == firstIdentity));
            }
            if (weight > nearestWeight) {
                nearestWeight = weight;
                centerEntry = entry;
                result.reactive = saturate(tapReactive);
                centerIdentity = tapIdentity;
                centerT = tapT;
            }
            if (tapHit && (!hit || (tapT < hitT))) {
                hit = true;
                hitT = tapT;
                hitAt = position;
            }
            sum += (weight * color);
            weightSum += weight;
            coverageMin = min(coverageMin, color.a);
            coverageMax = max(coverageMax, color.a);
        }
    }
    if (centerIdentity != 0u) {
        centerT = sdfResolveReceiverDistancePacked(centerT, sdfResolveTilePlane[centerEntry], sdfResolveAirDirection(id.xy, extent));
    } else {
        centerT = 0.0;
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
    // The smooth-direction bits the history carries, which hold the pixel's marks (sdfResolveSmoothRate).
    uint historyRate = 0u;
    uint receiverIdentity = 0u;
    float receiverT = 0.0;
    uint centerGen = ((centerIdentity != 0u) ? ((sdfResolveTileMeta[centerEntry] >> SdfResolveMetaGenShift) & SdfHistoryGenMask) : 0u);
    uint receiverGen = centerGen;
    // How far, in output pixels, the history moved to reach the pixel.
    float travel = 1.0e9;
    bool zeroMotion = false;

    if ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0)) {
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
        const bool moved = true;
        zeroMotion = true;
        historyPosition = float2(id.xy);
        travel = 0.0;
        const float shift = 0.0;
#else
        bool moved = false;
        float2 previousPixel = float2(0.0, 0.0);
        float2 currentPixel = float2(0.0, 0.0);
        float previousT = hitT;
        zeroMotion = (cameraStill && (!hit || sdfResolveSampleUnmoved(hitAt, render)));

        if (zeroMotion) {
            moved = true;
            historyPosition = float2(id.xy);
            travel = 0.0;
        } else {
            if (hit) {
                // The point the nearest-depth sample's own jittered ray reached, carried by its shape or triangle.
                uint2 hitPixel = (interior ? uint2(hitAt) : sdfResolveClamp(hitAt, render));
                float3 direction = cameraRayDirection(view, ((float2(hitPixel) + 0.5) / float2(render)));
                float3 surfacePoint = (view.position.xyz + (direction * hitT));
                float3 previousPoint = surfacePoint;
                uint hitRecord = sdfVisibilityRecord(hitPixel, 0u, render);
                bool carried = (sdfResolveSampleUnmoved(hitAt, render) ||
                    sdfPreviousPoint(hitRecord, sdfLoadVisibility(hitRecord), surfacePoint, previousPoint));

                if (carried) {
                    float3 relative = (previousPoint - passGroup.previousView[0].xyz);

                    previousT = length(relative);
                    moved = (sdfProjectPreviousView(relative, previousPixel) &&
                        sdfProjectCurrentView((surfacePoint - view.position.xyz), currentPixel));
                }
            } else {
                // An uncovered pixel holds nothing the camera's translation moves, so it moves with the camera's rotation alone.
                ViewportData unjittered = view;
                unjittered.lens.yz = passGroup.frustumOffset;
                float3 direction = (cameraRayDirection(unjittered, ((float2(id.xy) + 0.5) / float2(extent))) * passGroup.farDistance);

                moved = (sdfProjectPreviousView(direction, previousPixel) &&
                    sdfProjectCurrentView(direction, currentPixel));
            }
            if (moved) {
                float2 motion = ((previousPixel / passGroup.previousView[4].xy) - (currentPixel / float2(render)));

                historyPosition = (((float2(id.xy) + 0.5) + (motion * float2(extent))) - 0.5);
                travel = length(motion * float2(extent));
            }
        }
        float shift = ((hit && !zeroMotion) ? (previousT - hitT) : 0.0);
#endif
        if (moved) {
            if (all(historyPosition >= -0.5) && all(historyPosition <= (float2(extent) - 0.5))) {
                uint2 texel = (zeroMotion ? id.xy : sdfResolveClamp(int2(floor(historyPosition + 0.5)), extent));

                historyPixel = ((texel.y * extent.x) + texel.x);

                uint historyIdentity = historySurface[sdfHistoryWord(historyPixel, SdfHistoryIdentityWord, extent)];
                uint historyReceiver = historySurface[sdfHistoryWord(historyPixel, SdfHistoryReceiverWord, extent)];
                float historyT = sdfHistoryDistanceOf(historyReceiver);
                // History written for a draw that has since vanished or whose slot a new draw took is never accepted.
                uint historyGeneration = sdfHistoryGenerationOf(historyReceiver);
                bool historyAlive = ((historyIdentity == 0u) ||
                    ((historyGeneration != 0u) && (((historyIdentity == centerIdentity) ? centerGen : sdfHistoryIdentityGeneration(historyIdentity)) == historyGeneration)));

                historyWeightGathered = sdfHistoryWeightOf(historyReceiver);
                historyRate = sdfHistoryRateOf(historyReceiver);
                reached = true;
                historyTrailed = sdfHistoryTrailOf(historyReceiver);
                historyTrailShare = sdfHistoryTrailShareOf(historyReceiver);
                // Check the center tap first (hits almost all interior pixels); only re-read the 3x3 groupshared tile
                // identities/planes on a mismatch or edge, eliminating 18 live VGPRs across sdfResolveTemporal.
                [branch] if (historyAlive) {
                    bool centerMatches = ((centerIdentity == 0u)
                        ? (historyIdentity == 0u)
                        : sdfHistoryReceiverMatches(centerIdentity, historyIdentity, (centerT + shift), historyT));
                    if (centerMatches) {
                        result.accepted = true;
                        receiverIdentity = centerIdentity;
                        receiverT = centerT;
                        receiverGen = centerGen;
                    } else if (!allSameIdentity || (centerIdentity == historyIdentity)) {
                        float3 edgeAirDir = ((historyIdentity != 0u) ? sdfResolveAirDirection(id.xy, extent) : float3(0.0, 0.0, 1.0));
                        [loop] for (uint tap = 0u; tap < 9u; tap++) {
                            int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
                            uint entry = sdfResolveTileEntry(position);
                            uint2 surface = sdfResolveTileSurface[entry];
                            uint tapIdentity = surface.x;
                            if (tapIdentity != historyIdentity) { continue; }
                            float tapDist = ((tapIdentity != 0u)
                                ? sdfResolveReceiverDistancePacked(asfloat(surface.y), sdfResolveTilePlane[entry], edgeAirDir)
                                : 0.0);
                            bool matches = ((tapIdentity == 0u)
                                || sdfHistoryReceiverMatches(tapIdentity, historyIdentity, (tapDist + shift), historyT));

                            if (matches && (!result.accepted || (abs((tapDist + shift) - historyT) < abs((receiverT + shift) - historyT)))) {
                                receiverIdentity = tapIdentity;
                                receiverT = tapDist;
                                receiverGen = ((tapIdentity == 0u) ? 0u : historyGeneration);
                            }
                            result.accepted = (result.accepted || matches);
                        }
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

#if defined(SDF_RESOLVE_NO_WINDOW)
    bool stationary = (!result.trail && result.accepted && (travel <= SdfResolveStillTravel) && (reactive <= 0.0) && (historyPixel == pixelIndex));
    if (stationary && result.accepted) {
        centerIdentity = receiverIdentity;
        centerT = receiverT;
        centerGen = receiverGen;
    }

    result.gathered = ((weightSum > 1.0e-6) && isfinite(weightSum) && all(isfinite(sum)));
    result.current = (result.gathered ? (sum / weightSum) : float4(0.0, 0.0, 0.0, 0.0));
    result.current.a = clamp(result.current.a, coverageMin, coverageMax);
    uint2 cachedAir = ((hasAir && hit) ? sampleAir[sdfReactivityIndex(sdfResolveClamp(hitAt, render), 0u, render)] : uint2(0u, 0u));
    result.air = ((hasAir && hit) ? sdfUnpackTransport(cachedAir) : float4(0.0, 0.0, 0.0, 0.0));
    result.aired = (hasAir && hit);

    bool sampleValid = ((reactive <= 0.0) && result.gathered);
    result.stationary = (stationary && sampleValid);
    result.phases = 0u;
    if (!hit && allSameIdentity && result.accepted && zeroMotion && sampleValid) {
        // Pure steady sky: skip historyColor read completely.
        result.complete = true;
        result.accumulated = float4(0.0, 0.0, 0.0, 0.0);
        result.total = SDF_HISTORY_WEIGHT_CAP;
    } else {
        float4 previous = float4(0.0, 0.0, 0.0, 0.0);
        if (result.accepted || result.trail) {
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
            previous = historyColor.Load(int3(id.xy, 0));
#else
            previous = sdfHistoryAt(historyPosition, extent);
#endif
            bool finite = all(isfinite(previous));
            result.accepted = (result.accepted && finite);
            result.trail = (result.trail && finite);
        }
        if (result.trail) {
            result.accumulated = lerp(result.current, previous, trailShare);
            result.total = (trailLeft * SDF_HISTORY_WEIGHT_CAP);
        } else if (!result.accepted) {
            result.accumulated = result.current;
            result.total = weightSum;
        } else if (stationary && sampleValid && (!allSameIdentity || (coverageMin < 1.0))) {
            // Stationary silhouette or multi-surface edge: unclipped running mean over SDF_TEMPORAL_PERIOD phases.
            // Snap alpha past FP16 rounding ceiling (0.99951 / 0x3BFF) so opaque edges never stick below 1.0.
            float prevW = clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP);
            float alpha = ((prevW >= (SDF_HISTORY_WEIGHT_CAP - 0.25)) ? (1.0 / float(SDF_TEMPORAL_PERIOD)) : (1.0 / (prevW + 1.0)));
            result.accumulated = lerp(max(previous, 0.0), result.current, alpha);
            result.accumulated.a = ((coverageMin >= 1.0)
                ? ((previous.a >= 0.995) ? 1.0 : saturate(result.accumulated.a))
                : (((coverageMax <= 0.0) && (previous.a <= 0.005)) ? 0.0 : saturate(result.accumulated.a)));
            result.total = min((prevW + 1.0), SDF_HISTORY_WEIGHT_CAP);
            result.complete = (historyWeightGathered >= 4.0);
        } else {
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
            float maxChan = max(rgbMax.r, max(rgbMax.g, rgbMax.b));
            if (stationary && sampleValid && !all((rgbMax - rgbMin) <= max(0.004, (0.10 * maxChan)))) {
                // High-contrast stationary single-surface feature (painted text, ink lines): unclipped running mean.
                float prevW = clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP);
                float alpha = ((prevW >= (SDF_HISTORY_WEIGHT_CAP - 0.25)) ? (1.0 / float(SDF_TEMPORAL_PERIOD)) : (1.0 / (prevW + 1.0)));
                result.accumulated = lerp(max(previous, 0.0), result.current, alpha);
                result.accumulated.a = 1.0;
                result.total = min((prevW + 1.0), SDF_HISTORY_WEIGHT_CAP);
            } else {
                float historyWeight = clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP);
                float4 history = float4(
                    clamp(max(previous.rgb, 0.0), rgbMin, rgbMax),
                    clamp(previous.a, coverageMin, coverageMax)
                );
                float historyToned = (historyWeight * sdfResolveBrightnessWeight(sdfToYCoCg(history.rgb).x));
                float currentToned = (weightSum * sdfResolveBrightnessWeight(sdfToYCoCg(result.current.rgb).x));

                result.total = (historyWeight + weightSum);
                result.accumulated = (((history * historyToned) + (result.current * currentToned)) / max((historyToned + currentToned), 1.0e-6));
                result.accumulated.a = clamp(result.accumulated.a, coverageMin, coverageMax);
            }
            result.complete = (stationary && sampleValid && (historyWeightGathered >= 4.0));
#else
            // Keep YCoCg variance accumulators out of the primary 3x3 loop so registers stay compact across reprojection.
            float3 boxMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
            float3 boxMax = -boxMin;
            float3 momentOne = float3(0.0, 0.0, 0.0);
            float3 momentTwo = float3(0.0, 0.0, 0.0);

            [loop] for (uint tap = 0u; (tap < 9u); tap++) {
                int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
                float3 ycocg = sdfToYCoCg(sdfResolveTileColorAt(position).rgb);
                boxMin = min(boxMin, ycocg);
                boxMax = max(boxMax, ycocg);
                momentOne += ycocg;
                momentTwo += (ycocg * ycocg);
            }
            if (stationary && sampleValid && !all((boxMax - boxMin) <= max(0.002, (0.08 * boxMax.x)))) {
                // High-contrast stationary single-surface feature (painted text, ink lines): unclipped running mean.
                float prevW = clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP);
                float alpha = ((prevW >= (SDF_HISTORY_WEIGHT_CAP - 0.25)) ? (1.0 / float(SDF_TEMPORAL_PERIOD)) : (1.0 / (prevW + 1.0)));
                result.accumulated = lerp(max(previous, 0.0), result.current, alpha);
                result.accumulated.a = 1.0;
                result.total = min((prevW + 1.0), SDF_HISTORY_WEIGHT_CAP);
            } else {
                float3 clipMin = boxMin;
                float3 clipMax = boxMax;

                sdfResolveVarianceBox((momentOne / 9.0), (momentTwo / 9.0), clipMin, clipMax);
                float historyWeight = (clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP) * (1.0 - reactive));
                float4 history = float4(
                    sdfFromYCoCg(sdfClipToBox(sdfToYCoCg(max(previous.rgb, 0.0)), clipMin, clipMax)),
                    clamp(previous.a, coverageMin, coverageMax)
                );
                float historyToned = (historyWeight * sdfResolveBrightnessWeight(sdfToYCoCg(history.rgb).x));
                float currentToned = (weightSum * sdfResolveBrightnessWeight(sdfToYCoCg(result.current.rgb).x));

                result.total = (historyWeight + weightSum);
                result.accumulated = (((history * historyToned) + (result.current * currentToned)) / max((historyToned + currentToned), 1.0e-6));
                result.accumulated.a = clamp(result.accumulated.a, coverageMin, coverageMax);
            }
            result.complete = (stationary && sampleValid && (historyWeightGathered >= 4.0));
#endif
        }
    }
#else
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
    // body that moved off the pixel would leave its samples in the window. A tap's identity comes from the tile, and a tap
    // its tile's survey shows on an unmoved draw reads no draw (sdfResolveSampleUnmoved).
    [branch] if (footprintStill) {
        footprintStill = sdfHistoryReceiverStill(historySurface[sdfHistoryWord(pixelIndex, SdfHistoryIdentityWord, extent)]);
        [loop] for (uint tap = 0u; ((tap < 9u) && footprintStill); tap++) {
            int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
            uint identity = sdfResolveTileSurface[sdfResolveTileEntry(position)].x;
            SdfMeshHit tapHit;

            if ((identity != 0u) && !sdfResolveSampleUnmoved(position, render)) {
                uint record = sdfVisibilityRecord(sdfResolveClamp(position, render), 0u, render);

                footprintStill = (footprintStill &&
                    sdfMeshResolveHit(sdfVisibilitySource(identity), sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord], tapHit) &&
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
        centerGen = receiverGen;
    }

    result.gathered = ((weightSum > 1.0e-6) && isfinite(weightSum) && all(isfinite(sum)));
    result.current = (result.gathered ? (sum / weightSum) : float4(0.0, 0.0, 0.0, 0.0));
    result.current.a = clamp(result.current.a, coverageMin, coverageMax);
    // The nearest surface the footprint sees this phase supplies the air its coverage composites with. Across a depth edge
    // that surface follows the jitter, which moves the edge's samples from one side to the other; a stationary window
    // holds one air for every phase instead (below).
    uint2 cachedAir = ((hasAir && hit) ? sampleAir[sdfReactivityIndex(sdfResolveClamp(hitAt, render), 0u, render)] : uint2(0u, 0u));
    result.air = ((hasAir && hit) ? sdfUnpackTransport(cachedAir) : float4(0.0, 0.0, 0.0, 0.0));
    result.aired = (hasAir && hit);

    // A pixel that is not stationary keeps no phase, this frame's included: its window starts from the first frame it
    // stands still, so a pixel in motion writes an empty phases word and no word of the window.
    bool sampleValid = ((reactive <= 0.0) && result.gathered);
    result.stationary = (stationary && sampleValid);
    uint storedPhases = (stationary ? historySurface[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] : 0u);

    result.phases = 0u;
    if (stationary && sampleValid) {
        // The phase's coverage and its color over its coverage, the mean of the covered samples' colors.
        uint code = sdfHistoryCoverageCode(result.current.a);
        if (!hit && allSameIdentity && (code == 1u) && (storedPhases == 0x11111111u)) {
            // Pure steady sky across all 8 phases: skip historyWindowRW and historyColor traffic completely.
            result.phases = 0x11111111u;
            result.complete = true;
            result.accumulated = float4(0.0, 0.0, 0.0, 0.0);
            result.accepted = true;
            result.total = SDF_HISTORY_WEIGHT_CAP;
        } else {
            uint packed = puckPackSharedExponent((sum.a > 1.0e-6) ? (sum.rgb / sum.a) : float3(0.0, 0.0, 0.0));
            uint storedCode = sdfHistoryPhaseCode(storedPhases, phase);
            uint storedColor = ((storedCode != 0u) ? historyWindowRW[sdfHistoryWindowWord(id, phase, extent)] : 0u);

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

            bool turn = sdfResolveWindowTurn(id);
            // Skip 29.5 MB/frame SdfWindowAirWord reads on atmosphere-free views and single-surface interior pixels.
            if (hasAir && (!allSameIdentity || (storedPhases == 0u) || turn)) {
                uint2 storedAir = ((storedPhases != 0u)
                    ? uint2(historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)], historyWindowRW[sdfHistoryWindowWord(id, (SdfWindowAirWord + 1u), extent)])
                    : uint2(0u, 0u));
                uint2 air = cachedAir;
                float storedInverse = sdfUnpackTransport(storedAir).y;
                float inverse = result.air.y;
                bool nearer = (inverse > (storedInverse * (1.0 + SdfResolveAirSurface)));
                bool alike = (abs(inverse - storedInverse) <= (SdfResolveAirSurface * storedInverse));
                bool writes = ((storedPhases == 0u) || (hit && (nearer || (alike && turn))));

                if (writes && ((storedPhases == 0u) || any(storedAir != air))) {
                    historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)] = air.x;
                    historyWindowRW[sdfHistoryWindowWord(id, (SdfWindowAirWord + 1u), extent)] = air.y;
                }
                if (!writes) {
                    result.air = sdfUnpackTransport(storedAir);
                }
                result.aired = (result.air.y > 0.0);
            }

            result.complete = sdfHistoryPhasesComplete(result.phases);
            if (result.complete) {
                float coverage = (float(sdfHistoryCoverageSteps(result.phases)) / float(SDF_TEMPORAL_PERIOD * SDF_HISTORY_COVERAGE_STEPS));

                [branch] if (sdfHistoryPhasesComplete(storedPhases) && !turn) {
                    float3 prevRgb = historyColor.Load(int3(id.xy, 0)).rgb;

                    if ((code == storedCode) && (packed == storedColor)) {
                        result.accumulated = float4(prevRgb, coverage);
                    } else {
                        float3 term = (sdfHistoryPhaseCoverage(code) * puckUnpackSharedExponent(packed));
                        float3 storedTerm = (sdfHistoryPhaseCoverage(storedCode) * puckUnpackSharedExponent(storedColor));

                        result.accumulated = float4((prevRgb + ((term - storedTerm) / float(SDF_TEMPORAL_PERIOD))), coverage);
                    }
                } else {
                    float3 windowColor = float3(0.0, 0.0, 0.0);
                    float3 windowMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
                    float3 windowMax = -windowMin;

                    [unroll] for (uint sample = 0u; sample < SDF_TEMPORAL_PERIOD; sample++) {
                        uint word = ((sample == phase) ? packed : historyWindowRW[sdfHistoryWindowWord(id, sample, extent)]);
                        float3 term = (sdfHistoryPhaseCoverage(sdfHistoryPhaseCode(result.phases, sample)) * puckUnpackSharedExponent(word));

                        windowColor += term;
                        windowMin = min(windowMin, term);
                        windowMax = max(windowMax, term);
                    }
                    result.accumulated = float4(clamp((windowColor / float(SDF_TEMPORAL_PERIOD)), windowMin, windowMax), coverage);
                }
                result.accepted = true;
                result.total = SDF_HISTORY_WEIGHT_CAP;
            }
        }
    }
    [branch] if (!result.complete) {
        // Defer YCoCg variance box, moments, and brightness-weighted blend sums out of the primary 3x3 gather loop.
        float3 boxMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
        float3 boxMax = -boxMin;
        float historyWeight = 0.0;
        float4 history = float4(0.0, 0.0, 0.0, 0.0);
        float4 previous = float4(0.0, 0.0, 0.0, 0.0);

        if (result.accepted || result.trail) {
            previous = sdfHistoryAt(historyPosition, extent);

            bool finite = all(isfinite(previous));

            result.accepted = (result.accepted && finite);
            result.trail = (result.trail && finite);
        }
        if (result.trail) {
            result.accumulated = lerp(result.current, previous, trailShare);
            result.total = (trailLeft * SDF_HISTORY_WEIGHT_CAP);
        } else {
            float4 tonedSum = float4(0.0, 0.0, 0.0, 0.0);
            float tonedWeightSum = 0.0;
            float3 momentOne = float3(0.0, 0.0, 0.0);
            float3 momentTwo = float3(0.0, 0.0, 0.0);

            [loop] for (uint tap = 0u; tap < 9u; tap++) {
                int dx = ((int)(tap % 3u) - 1);
                int dy = ((int)(tap / 3u) - 1);
                int2 position = (nearest + int2(dx, dy));
                float4 color = sdfResolveTileColorAt(position);
                uint2 pixel = (interior ? uint2(position) : sdfResolveClamp(position, render));
                float2 offset = (((float2(pixel) + 0.5 + jitter) - center) * scale);
                float weight = exp2(-SdfResolveFilterFalloffLog2 * dot(offset, offset));
                float3 ycocg = sdfToYCoCg(color.rgb);
                float toned = (weight * sdfResolveBrightnessWeight(ycocg.x));

                tonedSum += (toned * color);
                tonedWeightSum += toned;
                boxMin = min(boxMin, ycocg);
                boxMax = max(boxMax, ycocg);
                momentOne += ycocg;
                momentTwo += (ycocg * ycocg);
            }
            if (result.accepted) {
                float3 clipMin = boxMin;
                float3 clipMax = boxMax;

                sdfResolveVarianceBox((momentOne / 9.0), (momentTwo / 9.0), clipMin, clipMax);
                historyWeight = (clamp(historyWeightGathered, 0.0, SDF_HISTORY_WEIGHT_CAP) * (1.0 - reactive));
                history = float4(
                    sdfFromYCoCg(sdfClipToBox(sdfToYCoCg(max(previous.rgb, 0.0)), clipMin, clipMax)),
                    clamp(previous.a, coverageMin, coverageMax)
                );
            }
            float historyToned = (historyWeight * sdfResolveBrightnessWeight(sdfToYCoCg(history.rgb).x));

            result.total = (historyWeight + weightSum);
            result.accumulated = (((history * historyToned) + tonedSum) / max((historyToned + tonedWeightSum), 1.0e-6));
            // Keep opaque footprints at exact 1.0 so float division rounding never drops RGBA16F alpha to 0x3BFF
            // (0.99951) and triggers spurious sky-fallback tiles in composite.
            result.accumulated.a = clamp(result.accumulated.a, coverageMin, coverageMax);
        }
    }
#endif
    // The working history is half-float. A non-finite current sample contributes no reusable history, and a finite
    // reconstruction must remain representable when stored, so one bright transient cannot poison later frames.
    result.reusable = (all(isfinite(result.accumulated)) && isfinite(result.total));
    if (!result.reusable) {
        result.phases = 0u;
    }
    result.identity = centerIdentity;
    result.distance = centerT;
    result.generation = centerGen;
    // Read the smooth-direction mask precomputed once per render sample in sdfResolveTileFill.
    result.rate = 0u;
    if ((passGroup.viewsRate.x > 1u) && !result.trail && result.reusable && result.accepted && sampleValid && (coverageMin == 1.0) &&
        allSameIdentity && (result.complete || ((travel > SdfResolveStillTravel) && (historyWeightGathered >= 1.0)))) {
        uint packedRate = (sdfResolveTileMeta[sdfResolveTileEntry(nearest)] >> 16u);
        result.rate = ((historyRate == 3u) ? ((packedRate >> 2u) & 3u) : (packedRate & 3u));
    }
    return result;
}

// The glass window (glassWindowRW, SdfWorldPackage.GlassWindowWritten): a stationary window for the footprints that show
// glass, whose image the opaque window cannot hold since the history color must stay the opaque image (reprojection and
// reflections read it). It keeps the filtered glass image's phases, pooled by output tile: a word an output tile of the
// extent naming its slot plus one, then the slots, each its owner word and its tile's pixels' words in planes
// (SDF_GLASS_WINDOW_SLOT_WORDS): a phase's premultiplied color a shared-exponent word, its alpha a half float two phases a
// word, and the mask of the phases held. The alpha is kept exactly rather than as the opaque window's coverage code: the
// glass image's alpha is not a coverage, and rounding it to a code's step moves a pane's mean. A dispatch group is one
// output tile, so the group claims its tile's slot once, and each invocation touches only its own pixel's words.
//
// The owner word holds the owning tile plus one above the frame it last held the slot (passGroup.historyFrames, in
// SdfGlassWindowStampBits bits). A tile keeps its slot by moving the stamp to this frame, and claims one whose stamp is
// zero or lapsed (SdfGlassWindowLapse frames or more old, which an epoch's restart of historyFrames makes of every stamp);
// every change of an owner word is a compare-exchange, so two tiles never both win one slot. A slot the tile held on the
// preceding frame keeps its window; any other, a claimed one or one its tile held before a gap, starts empty, so a window
// never mixes samples across frames its pixels did not see. A tile's slot word may name a slot another tile has since
// claimed, or one past a pool that was reallocated: the owner word decides, never the slot word.
static const uint SdfGlassWindowStampBits = 15u;
static const uint SdfGlassWindowStampMask = ((1u << SdfGlassWindowStampBits) - 1u);
static const uint SdfGlassWindowLapse = SDF_TEMPORAL_PERIOD;
// The slots a tile without one tries, from one its index hashes to, before it shows the current glass this frame.
static const uint SdfGlassWindowProbes = 8u;
static const uint SdfGlassWindowPixels = 64u;

groupshared uint sdfGlassWindowWanted;
// The group's slot plus one, or zero, and whether its window starts empty this frame.
groupshared uint sdfGlassWindowHeld;
groupshared uint sdfGlassWindowFresh;

uint sdfGlassWindowTiles(uint2 extent) {
    uint2 tiles = ((extent + 7u) / 8u);

    return (tiles.x * tiles.y);
}
uint sdfGlassWindowCapacity(uint tiles) {
    uint words;
    uint stride;

    glassWindowRW.GetDimensions(words, stride);
    return ((words > tiles) ? ((words - tiles) / SDF_GLASS_WINDOW_SLOT_WORDS) : 0u);
}
// The first word of slot `slot` of a pool after `tiles` slot words.
uint sdfGlassWindowSlotBase(uint tiles, uint slot) {
    return (tiles + (slot * SDF_GLASS_WINDOW_SLOT_WORDS));
}
// The words of a pixel's glass window after its phases' colors: the alphas, two phases a word, then the mask.
static const uint SdfGlassWindowAlphaWord = SDF_TEMPORAL_PERIOD;
static const uint SdfGlassWindowMaskWord = (SdfGlassWindowAlphaWord + (SDF_TEMPORAL_PERIOD / 2u));
#if SDF_GLASS_WINDOW_SLOT_WORDS != (1 + ((SDF_TEMPORAL_PERIOD + (SDF_TEMPORAL_PERIOD / 2) + 1) * 64))
#error A glass window slot holds its owner word and each of 64 pixels' phase colors, alphas and mask.
#endif
// Word `word` of pixel `pixel` of the slot at `base`.
uint sdfGlassWindowWord(uint base, uint word, uint pixel) {
    return ((base + 1u) + ((word * SdfGlassWindowPixels) + pixel));
}
// Claims or keeps tile `tile`'s slot for this frame (the head of this section): the slot plus one, or zero when the pool
// has none to give; `fresh` says the slot's window starts empty.
uint sdfGlassWindowClaim(uint tile, uint tiles, uint frame, out bool fresh) {
    uint capacity = sdfGlassWindowCapacity(tiles);
    uint owner = (tile + 1u);
    uint mine = ((owner << SdfGlassWindowStampBits) | (frame & SdfGlassWindowStampMask));

    fresh = true;
    if ((capacity == 0u) || (owner >= (1u << (32u - SdfGlassWindowStampBits)))) {
        return 0u;
    }

    uint named = glassWindowRW[tile];

    if ((named != 0u) && (named <= capacity)) {
        uint at = sdfGlassWindowSlotBase(tiles, (named - 1u));
        uint word = glassWindowRW[at];

        if ((word >> SdfGlassWindowStampBits) == owner) {
            uint prior;

            InterlockedCompareExchange(glassWindowRW[at], word, mine, prior);
            if (prior == word) {
                fresh = ((word & SdfGlassWindowStampMask) != ((frame - 1u) & SdfGlassWindowStampMask));
                return named;
            }
        }
    }
    [loop] for (uint probe = 0u; probe < SdfGlassWindowProbes; probe++) {
        uint slot = (((tile * 2654435761u) + probe) % capacity);
        uint at = sdfGlassWindowSlotBase(tiles, slot);
        uint word = glassWindowRW[at];
        bool lapsed = ((word == 0u) || (((frame - word) & SdfGlassWindowStampMask) >= SdfGlassWindowLapse));

        if (lapsed) {
            uint prior;

            InterlockedCompareExchange(glassWindowRW[at], word, mine, prior);
            if (prior == word) {
                glassWindowRW[tile] = (slot + 1u);
                return (slot + 1u);
            }
        }
    }
    return 0u;
}
// The glass window's update for one pixel of a held slot: keeps this phase of `resolved` (the filtered glass image,
// premultiplied) while the footprint stands still, and returns its window's mean once every phase is held, else
// `resolved`. A pixel that does not stand still empties its window, so its next stillness starts afresh.
float4 sdfResolveGlassWindow(uint base, uint pixel, uint phase, bool keeps, bool fresh, float4 resolved) {
    uint maskAt = sdfGlassWindowWord(base, SdfGlassWindowMaskWord, pixel);

    if (!keeps) {
        glassWindowRW[maskAt] = 0u;
        return resolved;
    }

    uint bit = (1u << phase);
    uint stored = (fresh ? 0u : glassWindowRW[maskAt]);
    uint packed = puckPackSharedExponent(max(resolved.rgb, 0.0));
    uint colorAt = sdfGlassWindowWord(base, phase, pixel);
    uint alphaAt = sdfGlassWindowWord(base, (SdfGlassWindowAlphaWord + (phase >> 1u)), pixel);
    uint shift = ((phase & 1u) * 16u);
    uint alphas = glassWindowRW[alphaAt];
    uint alpha = (f32tof16(resolved.a) & 0xFFFFu);

    // As the opaque window does: under draws that moved, a phase that changed past SdfResolvePhaseChange (in its alpha or
    // the light of its color) restarts the window from this frame's sample (sdfResolveTemporal).
    if ((passGroup.temporalMoved != 0u) && ((stored & bit) != 0u)) {
        float storedAlpha = f16tof32((alphas >> shift) & 0xFFFFu);
        float light = sdfToYCoCg(puckUnpackSharedExponent(packed)).x;
        float storedLight = sdfToYCoCg(puckUnpackSharedExponent(glassWindowRW[colorAt])).x;

        if ((abs(resolved.a - storedAlpha) > SdfResolvePhaseChange) ||
            (abs(light - storedLight) > (SdfResolvePhaseChange * max(max(light, storedLight), 1.0e-4)))) {
            stored = 0u;
        }
    }

    uint mask = (stored | bit);

    glassWindowRW[colorAt] = packed;
    glassWindowRW[alphaAt] = ((alphas & ~(0xFFFFu << shift)) | (alpha << shift));
    if (mask != stored) {
        glassWindowRW[maskAt] = mask;
    }
    if (mask != ((1u << SDF_TEMPORAL_PERIOD) - 1u)) {
        return resolved;
    }

    float4 windowColor = float4(0.0, 0.0, 0.0, 0.0);
    float4 windowMin = float4(3.402823e+38, 3.402823e+38, 3.402823e+38, 3.402823e+38);
    float4 windowMax = -windowMin;

    [unroll] for (uint sample = 0u; sample < SDF_TEMPORAL_PERIOD; sample++) {
        uint pair = ((sample == phase) ? 0u : glassWindowRW[sdfGlassWindowWord(base, (SdfGlassWindowAlphaWord + (sample >> 1u)), pixel)]);
        float4 term = ((sample == phase)
            ? float4(puckUnpackSharedExponent(packed), f16tof32(alpha))
            : float4(puckUnpackSharedExponent(glassWindowRW[sdfGlassWindowWord(base, sample, pixel)]), f16tof32((pair >> ((sample & 1u) * 16u)) & 0xFFFFu)));

        windowColor += term;
        windowMin = min(windowMin, term);
        windowMax = max(windowMax, term);
    }
    return clamp((windowColor / float(SDF_TEMPORAL_PERIOD)), windowMin, windowMax);
}

#if defined(SDF_RESOLVE_GLASS_ONLY)
groupshared uint sdfGlassSuperMask;
#endif

void sdfResolveTileRun(uint3 id, uint3 groupId, uint3 localId, uint lane) {
    uint2 extent = passGroup.extent;
    uint2 render = passGroup.imageExtent;
    float2 jitter = passGroup.jitter;
    bool keeps = (passGroup.temporal != 0u);
    bool temporal = and(keeps, sdfDebugPreservesScene(passGroup.debugMode));
    bool glassOutput = ((passGroup.resolveGlassOutput & 1u) != 0u);
    bool hasAir = sdfAirActive();
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
    // Temporal final composite reads render-resolution sampleAir directly on opaque tiles (resolvedSurface == 2u),
    // eliminating ResolveOpaque's sampleAir reads and full-output transportRW writes (-44.2 MB/frame at 1440p).
    bool skipTransport = ((passGroup.resolveGlassOutput & 2u) != 0u);
#else
    bool skipTransport = and(((passGroup.resolveGlassOutput & 2u) != 0u), !hasAir);
#endif
    bool activeHalf = true;
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
    uint2 groupOrigin = (groupId.xy * 8u);
#if !defined(SDF_RESOLVE_OPAQUE_STATIC)
    bool indirectOpaque = ((passGroup.resolveGlassOutput & 4u) != 0u);
#else
    const bool indirectOpaque = false;
#endif
    if (and(glassOutput, !indirectOpaque)) {
        if (lane == 0u) {
            sdfResolveOpaqueGlassMask = (sdfResolveGroupHasGlass(groupOrigin, extent, render) ? 1u : 0u);
        }
        GroupMemoryBarrierWithGroupSync();
        if (sdfResolveOpaqueGlassMask != 0u) {
#if defined(SDF_RESOLVE_NO_WINDOW)
            if (and((lane == 0u), ((passGroup.resolveGlassOutput & 8u) != 0u))) {
                sdfResolveAppendTile(SdfResolveGlassArgsWord, (SdfResolveListBaseWord + sdfResolveTotalTiles(extent)), groupId.xy);
            }
#endif
            return;
        }
    }
    keeps = true;
    temporal = true;
    sdfResolveTileFill(groupOrigin, lane, extent, render, jitter, true, false, false,
        sdfViewsRateDecides(sdfViewMode(worldView())));
#if defined(SDF_RESOLVE_OPAQUE_STATIC)
    if (sdfResolveTileNeedsFallback != 0u) {
        if (lane == 0u) {
            sdfResolveAppendTile(SdfResolveMovingArgsWord, SdfResolveListBaseWord, groupId.xy);
        }
        return;
    }
#endif
#if defined(SDF_RESOLVE_NO_WINDOW)
    if (and((sdfResolveTileAnyHit == 0u), (passGroup.historyTrail.x <= 0.0))) {
        if (all(id.xy < extent)) {
            uint skyPixel = ((id.y * extent.x) + id.x);
            historyColorRW[id.xy] = float4(0.0, 0.0, 0.0, 0.0);
            historySurfaceRW[sdfHistoryWord(skyPixel, SdfHistoryIdentityWord, extent)] = 0u;
            historySurfaceRW[sdfHistoryWord(skyPixel, SdfHistoryReceiverWord, extent)] =
                sdfHistoryPackReceiver(0.0, SDF_HISTORY_WEIGHT_CAP, 0u, 0u, false);
            if (!skipTransport) {
                transportRW[skyPixel] = uint2(0u, 0u);
            }
            sdfWorkTexels += 1u;
        }
        return;
    }
#endif
#else
    bool glassWindowed = and(temporal, glassOutput);
    uint glassTiles = sdfGlassWindowTiles(extent);
    uint glassBase = 0u;
    bool glassFresh = true;
    bool glassFootprint = false;
    bool glassNear = false;

    if (and(glassWindowed, (lane == 0u))) {
        sdfGlassWindowWanted = 0u;
    }
    if (or(temporal, any(render != extent))) {
        sdfResolveTileFill((groupId.xy * 8u), lane, extent, render, jitter, temporal, or(!keeps, glassOutput), glassWindowed,
            and(temporal, sdfViewsRateDecides(sdfViewMode(worldView()))));
    }
    if (glassWindowed) {
        if (all(id.xy < extent)) {
            float2 position = sdfResolvePosition(id.xy, extent, render);

            glassFootprint = sdfResolveGlassFootprint((position - jitter), render);
            glassNear = (glassFootprint || sdfResolveGlassNear(position));
        }
        if (WaveActiveAnyTrue(glassNear) && WaveIsFirstLane()) {
            sdfGlassWindowWanted = 1u;
        }
        GroupMemoryBarrierWithGroupSync();
        // Lane 0 claims for the group, and a group near no glass claims nothing; no barrier waits on a branch over the
        // group's memory.
        if (lane == 0u) {
            bool fresh = true;
            uint tilesAcross = ((extent.x + 7u) / 8u);

            sdfGlassWindowHeld = ((sdfGlassWindowWanted != 0u)
                ? sdfGlassWindowClaim(((groupId.y * tilesAcross) + groupId.x), glassTiles, passGroup.historyFrames, fresh)
                : 0u);
            sdfGlassWindowFresh = (fresh ? 1u : 0u);
        }
        GroupMemoryBarrierWithGroupSync();
        glassBase = ((sdfGlassWindowHeld != 0u) ? sdfGlassWindowSlotBase(glassTiles, (sdfGlassWindowHeld - 1u)) : 0u);
        glassFresh = (sdfGlassWindowFresh != 0u);
    }
#endif
    if (activeHalf && all(id.xy < extent)) {
        // The spatial path at this frame's sample grid: the sample of render pixel i lies at i + 0.5 + jitter.
        bool unjittered = (!temporal || all(jitter == 0.0));
        float2 position = sdfResolvePosition(id.xy, extent, render);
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
        history.stationary = false;
        history.trail = false;
        if (temporal) {
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
            history = sdfResolveTemporal(id, extent, render, jitter, !skipTransport);
#else
            history = sdfResolveTemporal(id, extent, render, jitter, or(hasAir, !skipTransport));
#endif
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
#if !defined(SDF_RESOLVE_OPAQUE_STATIC)
                float4 spatialAir;

                sdfResolveSpatial(id.xy, (position - (still ? float2(0.0, 0.0) : jitter)),
                    (still && all(render == extent)), !keeps, passGroup.upscaleSharpness, render, spatial, spatialAir, copied, copyWord);
                if (!aired) {
                    air = spatialAir;
                }
#endif
            }
            // A history shown not at all contributes nothing, not even a non-finite mean through the blend.
            resolved = ((shown > 0.0) ? lerp(spatial, resolved, shown) : spatial);
            if ((spatial.a >= 1.0) && ((shown <= 0.0) || (history.accumulated.a >= 1.0))) {
                resolved.a = 1.0;
            }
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
#if !defined(SDF_RESOLVE_NO_WINDOW)
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] = (reusable ? history.phases : 0u);
#endif
            }
        }
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
        if (glassOutput) {
            float2 at = (position - (unjittered ? float2(0.0, 0.0) : jitter));
            // A held window filters every pixel near the glass, so the window's phases agree whichever side of a
            // silhouette the jitter samples; without one, only the footprints that meet the glass this frame.
            bool footprint = (glassWindowed ? ((glassBase != 0u) ? glassNear : glassFootprint) : (!temporal || sdfResolveGlassFootprint(at, render)));

            if (footprint) {
                // Use a positive filter for the current multilayer image at its actual jittered positions, kept over the
                // jitter period in the glass window while the footprint stands still. A windowed pixel filters on every
                // phase, the unjittered one included: an exact copy carries no air, and the window's mean composites with
                // the air of whichever phase shows it.
                sdfResolveSpatial(id.xy, at, (unjittered && all(render == extent) && (glassBase == 0u)), true, 0.0, render, resolved, air, copied, copyWord);
                shows = all(isfinite(resolved));
            }
            if (glassBase != 0u) {
                uint phase = (passGroup.historyFrames % SDF_TEMPORAL_PERIOD);
                float4 windowed = sdfResolveGlassWindow(glassBase, (((id.y & 7u) * 8u) + (id.x & 7u)), phase,
                    (footprint && history.stationary && shows), glassFresh, resolved);

                copied = (copied && all(windowed == resolved));
                resolved = windowed;
                // The spatial filter's air is its nearest tap's, which flips across a depth edge with the jitter; a
                // stationary pixel composites with the air its opaque window holds, as an opaque pixel does.
                if (history.stationary && history.aired) {
                    air = history.air;
                }
            }
        }
#endif
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
        if (!keeps || glassOutput) {
            output[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : 0.0);
        }
#endif

        // The transport follows the colour shown; skip writing 29.5 MB/frame when neither atmosphere nor volumes need it.
        if (!skipTransport) {
            transportRW[pixelIndex] = (copied ? copyWord : (shows ? sdfPackTransport(resolved.a * air) : uint2(0u, 0u)));
        }
        sdfWorkTexels += 1u;
    }
}

[numthreads(SdfResolveGroupX, SdfResolveGroupY, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID, uint lane : SV_GroupIndex) {
#if defined(SDF_RESOLVE_GLASS_ONLY)
    uint2 extent = passGroup.extent;
    if ((passGroup.resolveGlassOutput & 8u) != 0u) {
        uint packedTile = historyWindowRW[(SdfResolveListBaseWord + sdfResolveTotalTiles(extent)) + groupId.x];
        uint2 tileGroup = uint2((packedTile & 0xFFFFu), (packedTile >> 16u));
        uint3 tileId = uint3(((tileGroup * 8u) + localId.xy), id.z);

        sdfResolveTileRun(tileId, uint3(tileGroup, groupId.z), localId, lane);
        puckCountWork(sdfWorkSteps, sdfWorkTexels);
        return;
    }

    // Fallback 2x2 super-tile dispatch when historyWindowRW cannot hold the indirect tile list.
    uint2 render = passGroup.imageExtent;

    if (lane == 0u) {
        uint mask = 0u;
        [unroll] for (uint sub = 0u; (sub < 4u); sub++) {
            uint2 subTile = ((groupId.xy * 2u) + uint2((sub & 1u), (sub >> 1u)));

            if (all((subTile * 8u) < extent) && sdfResolveGroupHasGlass((subTile * 8u), extent, render)) {
                mask |= (1u << sub);
            }
        }
        sdfGlassSuperMask = mask;
    }
    GroupMemoryBarrierWithGroupSync();

    uint superMask = sdfGlassSuperMask;

    if (superMask == 0u) {
        return;
    }
    [loop] for (uint iter = 0u; ((iter < 4u) && (superMask != 0u)); iter++) {
        uint bit = firstbitlow(superMask);

        superMask &= (superMask - 1u);

        uint2 tileGroup = ((groupId.xy * 2u) + uint2((bit & 1u), (bit >> 1u)));
        uint3 tileId = uint3(((tileGroup * 8u) + localId.xy), id.z);

        sdfResolveTileRun(tileId, uint3(tileGroup, groupId.z), localId, lane);
        GroupMemoryBarrierWithGroupSync();
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
#elif defined(SDF_RESOLVE_OPAQUE_ONLY) && !defined(SDF_RESOLVE_OPAQUE_STATIC)
    if ((passGroup.resolveGlassOutput & 4u) != 0u) {
        uint packedTile = historyWindowRW[SdfResolveListBaseWord + groupId.x];
        uint2 tileGroup = uint2((packedTile & 0xFFFFu), (packedTile >> 16u));
        uint3 tileId = uint3(((tileGroup * 8u) + localId.xy), id.z);

        sdfResolveTileRun(tileId, uint3(tileGroup, groupId.z), localId, lane);
    } else {
        sdfResolveTileRun(id, groupId, localId, lane);
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
#else
    sdfResolveTileRun(id, groupId, localId, lane);
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
#endif
}
