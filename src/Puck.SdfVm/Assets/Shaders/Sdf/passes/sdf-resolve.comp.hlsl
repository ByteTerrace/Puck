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
//   saw no surface, the camera's rotation alone; a sample in a render tile whose survey shows no moved draw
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
//   image of its jitter phases, retaining the samples this phase's
//   neighborhood misses;
// - in a view whose tiles may hold (passes/sdf-views-rate.hlsli), no pass shaded a held tile this frame, so the lit
//   image and the air there are an earlier frame's. A stationary pixel whose 3x3 reaches one keeps no phase and, with a
//   whole window, shows the window as the frame before stored it. Any other pixel gathers the samples of its 3x3 that
//   were shaded; one whose own sample, the nearest its center, was not is carried: it shows the history its motion
//   reaches as it stands, unclipped, with a transport taken from its surface's distance alone. What proves a carried
//   pixel's history is the receiver check every pixel runs, against this frame's visibility records, which every tile
//   has; the survey held its tile because the same check passed for each of its samples the frame before. Every pixel
//   writes a settle mark and its detail (frame/sdf-history-surface.hlsli), which tell the next frame's survey whether
//   its history may stand.
// The first frame of an epoch reads no history and shows the spatial path's color, computed at the one site below that
// both paths run, so it is the spatial path's frame exactly. Where the output has the render grid's extent and no jitter,
// each pixel is its render sample copied whole, and its transport word carries that sample's ray distance, which the
// composite turns into transport with a native view's own arithmetic. The sky never enters the history: the sky and
// composite passes follow this one. In a temporal view the history color this pass writes is what the pixel shows, and the
// composite reads it as the lit image where the resolve marks no glass overlay. The glass image contains several
// receivers with different motion, so those pixels use current samples in the overlay. Only opaque colour enters history.
#define SDF_DYNAMIC_TRANSFORMS
#include "../isa/sdf-resolve.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../frame/sdf-reprojection.hlsli"
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-view-tiles.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../frame/sdf-output-tiles.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "Shared/display-transform.hlsli"
#include "Shared/reconstruction.hlsli"
#include "Shared/transfer.hlsli"
#include "Shared/shared-exponent.hlsli"
#include "Shared/half-code.hlsli"
#include "Shared/wave-fold.hlsli"

// The stationary window (historyWindowRW, SDF_HISTORY_WINDOW_WORDS a pixel in planes, as the history surface's are) is one
// buffer the resolve updates in place. When a cycle fits, word p of the first SDF_TEMPORAL_PERIOD holds jitter
// phase p's color over its coverage, a shared-exponent word (Shared/shared-exponent.hlsli); whether the window holds the
// phase, and its coverage, are the phase's nibble of the history surface's phases word (frame/sdf-history-surface.hlsli),
// which the pixel's own history carries from frame to frame. A phase's coverage and color are each held once at their
// own precision, and the window's premultiplied color is their product, so its color and its coverage agree exactly. The
// last two words hold one sample's air (sdfPackSampleAir's packing), which every phase composites its window's coverage
// with (sdfResolveTemporal). Every phase weighs equally: the window is the
// mean of its phases' gathers, each the Gaussian-weighted mean of its nine samples, so it holds the supersampled image of
// the phases and its sum is invariant when the jitter repeats; an exponential mean capped at one period instead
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
// The most, in output pixels, a pixel's history may have moved and still count as standing on its own pixel.
static const float SdfResolveStillTravel = 0.05;

uint2 sdfResolveClamp(int2 pixel, uint2 dims) {
    return (uint2)clamp(pixel, int2(0, 0), (int2(dims) - 1));
}

// The address of stationary window word `word` of the invocation at `id` in an output of `extent`. The window is
// updated in place, so it is addressed only by the invocation's own pixel, never a reprojected one.
uint sdfHistoryWindowWord(uint3 id, uint word, uint2 extent) {
    return sdfHistoryWord(((id.y * extent.x) + id.x), word, extent);
}
// A longer jitter sequence than the physical window (a reduced grid or a compact resolve) sums a whole cycle
// in four words and publishes that mean at the cycle boundary. The previous complete mean stands between
// boundaries. A sliding subset of a longer sequence would pulse as the omitted phases changed.
static const uint SdfCycleComplete = 0x80000000u;
uint sdfResolvePeriod() { return (uint)sdfHistoryWeightCap(); }
bool sdfResolveSumsCycle() { return sdfResolvePeriod() > SDF_TEMPORAL_PERIOD; }
// Glass and opaque periods above 31 use a count in the low byte followed by the expected next
// phase. An opaque cycle of at most 31 phases uses a membership mask instead.
uint sdfCycleCount(uint state, uint phase) {
    return (((state >> 8u) & 255u) == phase) ? (state & 255u) : 0u;
}
uint sdfCycleState(uint previous, uint count, uint phase) {
    uint period = sdfResolvePeriod();
    uint next = ((phase + 1u) % period);
    return (count == period ? SdfCycleComplete : ((previous & SdfCycleComplete) | count)) | (next << 8u);
}
// Whether this frame is the turn of the invocation at `id`'s group of 8x8 pixels, one frame of each period, the same jitter
// phase every period: the frame its windows are summed in full and their air refreshed. The turn is the group's, never
// the pixel's, so a wave takes one path; groups take theirs on different frames, so no frame sums every window.
bool sdfResolveWindowTurn(uint3 id) {
    uint2 group = (id.xy / 8u);

    return ((((passGroup.historyFrames + group.x) + (3u * group.y)) % sdfResolvePeriod()) == 0u);
}
// How far, as a share of its scaled inverse distance, a phase's nearest surface may lie from the window's air and still be
// the surface the air is of: a still surface's nearest tap moves with the jitter by a pixel's footprint, which at a
// grazing angle changes its distance by a percent or so, while the two sides of a depth edge lie far further apart.
static const float SdfResolveAirSurface = 0.02;

float sdfResolveLuma(float3 color) {
    return ((0.25 * color.r) + (0.5 * color.g) + (0.25 * color.b));
}
float3 sdfToYCoCg(float3 color, float luma) {
    return float3(
        luma,
        ((0.5 * color.r) - (0.5 * color.b)),
        ((-0.25 * color.r) + (0.5 * color.g) - (0.25 * color.b))
    );
}
float3 sdfToYCoCg(float3 color) {
    return sdfToYCoCg(color, sdfResolveLuma(color));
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
// The level of 255 the display shows a stored luma at: exposed as the brightness weight exposes it, through the curve
// the display pass applies (passGroup.viewsRateTone, the display transform's own puckToneCurve) and its sRGB encode.
float sdfResolveDisplayLevel(float storedLuma) {
    float exposed = (max(storedLuma, 0.0) * (max(passGroup.exposure, 0.0) / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale)));
    float toned = puckToneCurve(float3(exposed, exposed, exposed), passGroup.viewsRateTone, passGroup.viewsRateToe).x;

    return (255.0 * puckLinearToSrgbExtended(saturate(toned)));
}
// Whether a pixel's light moved past what its history stands within. A view that holds tiles weighs the move on the
// display, in levels (passGroup.viewsRateBounds.x, SdfTolerance.Value), so a change restarts a window only where the
// display would show it; any other view, whose first bound is zero, restarts at the share of the light in the last.
bool sdfResolveLightChanged(float light, float stored) {
    float levels = passGroup.viewsRateBounds.x;

    return ((levels > 0.0)
        ? (abs(sdfResolveDisplayLevel(light) - sdfResolveDisplayLevel(stored)) > levels)
        : (abs(light - stored) > (passGroup.viewsRateBounds.w * max(max(light, stored), 1.0e-4))));
}
// Whether a coverage moved past what its history stands within: the share of full coverage a level is where the view
// weighs changes in levels, since coverage scales a pixel's light by at most the whole of it, and otherwise the share in
// the last bound.
bool sdfResolveCoverageChanged(float coverage, float stored) {
    float levels = passGroup.viewsRateBounds.x;

    return (abs(coverage - stored) > ((levels > 0.0) ? (levels / 255.0) : passGroup.viewsRateBounds.w));
}
// Whether a phase's gather (its coverage code and its color over its coverage) changed from the window's stored phase past
// the view's bounds, in coverage or in the light of its premultiplied term.
bool sdfResolvePhaseChanged(uint code, uint packed, uint storedCode, uint storedColor) {
    float coverage = sdfHistoryPhaseCoverage(code);
    float storedCoverage = sdfHistoryPhaseCoverage(storedCode);
    float light = sdfToYCoCg(coverage * puckUnpackSharedExponent(packed)).x;
    float storedLight = sdfToYCoCg(storedCoverage * puckUnpackSharedExponent(storedColor)).x;

    return (sdfResolveCoverageChanged(coverage, storedCoverage) || sdfResolveLightChanged(light, storedLight));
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
static const int SdfResolveTileEdge = 12;
static const uint SdfResolveTileSamples = (uint)(SdfResolveTileEdge * SdfResolveTileEdge);
groupshared uint2 sdfResolveTileColor[SdfResolveTileSamples];
// A slot plus one for a sample with glass image data, with the high bit set for a shaded interface or medium.
static const uint SdfResolveGlassCovered = 0x80000000u;
groupshared uint sdfResolveTileGlass[SdfResolveTileSamples];
groupshared uint sdfResolveHaloContent;
groupshared uint sdfResolveOutputRejected;
static const uint SdfResolveHaloNonEmpty = 1u;
static int2 sdfResolveTileOrigin = int2(0, 0);
static int2 sdfResolveTileSize = int2(SdfResolveTileEdge, SdfResolveTileEdge);
// The core of the tile (sdfResolveTileCore): the samples whose surface the group reads, a rectangle from
// sdfResolveCoreOrigin stored SdfResolveCoreEdge to a row. Along an axis it spans the 3x3 about the nearest samples of
// eight output pixels, at most seven render samples apart since the render grid is no larger than the output, and
// SdfResolveTileSlack's rounding may add one. Each sample keeps its identity, zero with no surface, and its ray distance's
// bits; its tangent plane's normal as three half floats with its reactivity as the fourth; and the plane's distance term.
// The group's occupancy is bounded by its shared memory, which the surface held for every tile entry would double.
static const int SdfResolveCoreEdge = 11;
static const uint SdfResolveCoreSamples = (uint)(SdfResolveCoreEdge * SdfResolveCoreEdge);
groupshared uint2 sdfResolveCoreSurface[SdfResolveCoreSamples];
groupshared uint2 sdfResolveCoreNormal[SdfResolveCoreSamples];
groupshared float sdfResolveCorePlane[SdfResolveCoreSamples];
static int2 sdfResolveCoreOrigin = int2(0, 0);
// The decision words (sdfShadeTileDecision) of the 3x3 render tiles from sdfResolveSurveyOrigin, which hold every
// sample of a tile at most SdfResolveTileEdge a side; zero for a tile past the grid, and every word zero on a frame whose
// view does not survey.
groupshared uint sdfResolveTileSurvey[9];
// The glass slot plus one of each of the same 3x3 tiles that the glass tiles show (sdfGlassTileShownSlot), zero for any
// other and in a dispatch that reads no glass.
groupshared uint sdfResolveTileGlassSlot[9];
static uint2 sdfResolveSurveyOrigin = uint2(0u, 0u);
// The index in the 3x3 survey and glass tiles of the tile holding a render pixel the tile holds.
uint sdfResolveTileOf(uint2 pixel) {
    int2 tile = clamp((int2(pixel / SDF_VISIBILITY_GROUP_EDGE) - int2(sdfResolveSurveyOrigin)), int2(0, 0), int2(2, 2));

    return (uint)((tile.y * 3) + tile.x);
}

// The render-grid position an output pixel's center falls on, the first sample's center at zero: where the spatial path
// reconstructs, before the jitter.
float2 sdfResolvePosition(uint2 pixel, uint2 extent, uint2 render) {
    return ((((float2(pixel) + 0.5) * float2(render)) / float2(extent)) - 0.5);
}
// How far, in render samples, a position the kernel computes may lie from the same position in exact arithmetic: a few
// float ulps at the largest extent, well inside this.
static const float SdfResolveTileSlack = (1.0 / 32.0);
// The range of render samples along one axis that the group of output pixels from `first` to `last` reads, both ends
// included: the temporal path's 3x3 about each pixel's nearest sample under the jitter `jitter`; the spatial path's 4x4
// at the jittered and the unjittered position; and the glass footprints within both, and the 3x3 about each center that
// sdfResolveGlassNear reads where `glassNear`. `center` and `centerLast` are the first and last pixels' centers on the
// render grid; each end widens by SdfResolveTileSlack, so every position a pixel computes lies inside whatever its
// rounding. A spatial view (`temporal` false) reads the unjittered 4x4 alone.
int2 sdfResolveTileBounds(float center, float centerLast, float jitter, bool temporal, bool glassNear, uint dims) {
    float top = (float(dims) - 1.0);
    float low = (center - SdfResolveTileSlack);
    float high = (centerLast + SdfResolveTileSlack);
    // The spatial path's footprint origin is its clamped position's floor, and its taps reach one before it and two past.
    int first = ((int)floor(clamp((low - 0.5), 0.0, top)) - 1);
    int last = ((int)floor(clamp((high - 0.5), 0.0, top)) + 2);

    if (temporal) {
        first = min(first, ((int)floor(clamp(((low - 0.5) - jitter), 0.0, top)) - 1));
        last = max(last, ((int)floor(clamp(((high - 0.5) - jitter), 0.0, top)) + 2));
        first = min(first, ((int)floor(low - jitter) - 1));
        last = max(last, ((int)floor(high - jitter) + 1));
        if (glassNear) {
            first = min(first, (int)floor(low - 1.0));
            last = max(last, ((int)floor(high - 1.0) + 2));
        }
    }
    return int2(first, last);
}
// The range of render samples along one axis whose surface (identity, ray distance, tangent plane and reactivity) the
// group reads, both ends included: the temporal path's 3x3 about each pixel's nearest sample, and the central four of the
// spatial path's footprint at the unjittered position and, in a temporal view, the jittered one, which alone of the
// spatial taps decide its nearest surface. Every other sample of the tile is read for its color and glass alone (the
// spatial path's outer taps, the glass footprints). Arguments as sdfResolveTileBounds'.
int2 sdfResolveTileCore(float center, float centerLast, float jitter, bool temporal, uint dims) {
    float top = (float(dims) - 1.0);
    float low = (center - SdfResolveTileSlack);
    float high = (centerLast + SdfResolveTileSlack);
    int first = (int)floor(clamp((low - 0.5), 0.0, top));
    int last = ((int)floor(clamp((high - 0.5), 0.0, top)) + 1);

    if (temporal) {
        first = min(first, (int)floor(clamp(((low - 0.5) - jitter), 0.0, top)));
        last = max(last, ((int)floor(clamp(((high - 0.5) - jitter), 0.0, top)) + 1));
        first = min(first, ((int)floor(low - jitter) - 1));
        last = max(last, ((int)floor(high - jitter) + 1));
    }
    return int2(first, last);
}

// Reads one render sample's surface from its own resources: its identity, ray distance and, in a temporal dispatch, its
// reactivity and tangent plane (sdfResolveTemporal), which only it reads. Only a temporal dispatch binds a reactivity
// buffer: a spatial view's binding is the tables' small filler, which a read at the render extent would run past, so a
// spatial load leaves both zero. The color is the caller's, which every sample of the tile loads.
SdfResolveSample sdfResolveSampleLoad(uint2 pixel, uint2 render, bool temporal) {
    uint record = sdfVisibilityRecord(pixel, 0u, render);
    SdfVisibility visibility = sdfLoadVisibility(record);
    SdfResolveSample sample;

    sample.color = float4(0.0, 0.0, 0.0, 0.0);
    sample.reactive = (temporal ? reactivity[sdfReactivityIndex(pixel, 0u, render)] : 0.0);
    sample.hit = sdfVisibilityHit(visibility);
    sample.identity = (sample.hit ? visibility.identity : 0u);
    sample.t = visibility.t;
    sample.plane = float4(0.0, 0.0, 0.0, 0.0);
    if (and(temporal, sample.hit)) {
        float3 direction = cameraRayDirection(worldView(), ((float2(pixel) + 0.5) / float2(render)));
        float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);

        sample.plane = float4(normal, (sample.t * dot(normal, direction)));
    }
    return sample;
}
// Loads the group's tile. Every lane of the group calls it before any lane reads the tile, and it ends with the group
// barrier that publishes it. `first` is the group's first output pixel. `temporal` says the dispatch runs the temporal
// path, which alone reads the entries' reactivity and tangent planes (sdfResolveSampleLoad). `glassRead` says whether
// any path of the dispatch reads the tile's glass words (sdfResolveSpatial's glass taps, sdfResolveGlassFootprint,
// sdfResolveGlassNear): without it every entry's glass word is zero and its glass tiles go unread; `glassNear` whether
// sdfResolveGlassNear reads them; `surveys` whether the view surveyed its render tiles this frame (sdfViewsRateSurveys).
// Every flag is the dispatch's, combined with and() and or() by the caller (docs/upstream/nvidia-turing-resolve-fill.md).
void sdfResolveTileFill(uint2 first, uint lane, uint2 extent, uint2 render, float2 jitter, bool temporal, bool glassRead,
    bool glassNear, bool surveys) {
    float2 scale = (float2(render) / float2(extent));
    float2 low = (((float2(first) + 0.5) * scale) - 0.5);
    float2 center = ((float2(first) + 0.5) * scale);
    float2 centerLast = ((float2(first + 7u) + 0.5) * scale);
    int2 x = sdfResolveTileBounds(center.x, centerLast.x, jitter.x, temporal, glassNear, render.x);
    int2 y = sdfResolveTileBounds(center.y, centerLast.y, jitter.y, temporal, glassNear, render.y);
    // An axis whose reads span more than the tile holds keeps the fixed tile from two samples before the first center,
    // which a render grid no larger than the output fills.
    int2 fixedOrigin = (int2(floor(low)) - 2);
    bool2 fits = bool2(((x.y - x.x) < SdfResolveTileEdge), ((y.y - y.x) < SdfResolveTileEdge));

    sdfResolveTileOrigin = int2((fits.x ? x.x : fixedOrigin.x), (fits.y ? y.x : fixedOrigin.y));
    sdfResolveTileSize = int2((fits.x ? ((x.y - x.x) + 1) : SdfResolveTileEdge), (fits.y ? ((y.y - y.x) + 1) : SdfResolveTileEdge));
    sdfResolveSurveyOrigin = (sdfResolveClamp(sdfResolveTileOrigin, render) / SDF_VISIBILITY_GROUP_EDGE);
    if (lane < 9u) {
        uint2 tile = (sdfResolveSurveyOrigin + uint2((lane % 3u), (lane / 3u)));
        uint2 tiles = ((render + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE);
        uint survey = 0u;

        // A view that does not survey binds the tables' dummy at the rate tiles, which no lane may read past.
        [branch] if (and(surveys, all(tile < tiles))) {
            survey = sdfViewsRateTiles[sdfShadeTileBinWord(0u, ((tile.y * tiles.x) + tile.x))];
        }
        sdfResolveTileSurvey[lane] = survey;
    } else if (lane < 18u) {
        // The glass tiles are the render tiles (SDF_GLASS_TILE_EDGE), so the same 3x3 holds every entry's: each is read
        // once for the group, and an entry reads only its own filter word.
        uint index = (lane - 9u);
        uint2 tile = (sdfResolveSurveyOrigin + uint2((index % 3u), (index / 3u)));
        uint2 tiles = ((render + (SDF_GLASS_TILE_EDGE - 1u)) / SDF_GLASS_TILE_EDGE);
        uint held = 0u;
        uint slot;

        [branch] if (and(glassRead, all(tile < tiles))) {
            held = (sdfGlassTileShownSlot(sdfGlassTiles, (tile * SDF_GLASS_TILE_EDGE), render, slot) ? (slot + 1u) : 0u);
        }
        sdfResolveTileGlassSlot[index] = held;
    }
    GroupMemoryBarrierWithGroupSync();

    // The core's rectangle (sdfResolveTileCore), within the tile, at most SdfResolveCoreEdge a side.
    int2 coreX = sdfResolveTileCore(center.x, centerLast.x, jitter.x, temporal, render.x);
    int2 coreY = sdfResolveTileCore(center.y, centerLast.y, jitter.y, temporal, render.y);
    int2 coreSize = min((int2((coreX.y - coreX.x), (coreY.y - coreY.x)) + 1), int2(SdfResolveCoreEdge, SdfResolveCoreEdge));

    sdfResolveCoreOrigin = int2(coreX.x, coreY.x);

    // Every entry of the tile is written on every pass of a fixed-count loop, the rectangle's from its samples and the rest
    // as zero, which no read reaches (sdfResolveTileEntry): the rectangle saves the loads, not the stores. A loop whose
    // count was the rectangle's area, indexed by a division by its width, crawled on NVIDIA's Turing at -O3
    // (docs/upstream/nvidia-turing-resolve-fill.md). The core is filled alike by a loop of its own.
    uint content = 0u;
    [loop] for (uint entry = lane; entry < SdfResolveTileSamples; entry += 64u) {
        int2 local = int2((int)(entry % (uint)SdfResolveTileEdge), (int)(entry / (uint)SdfResolveTileEdge));
        uint2 color = uint2(0u, 0u);
        uint glass = 0u;

        if (all(local < sdfResolveTileSize)) {
            uint2 pixel = sdfResolveClamp((sdfResolveTileOrigin + local), render);
            uint held = (glassRead ? sdfResolveTileGlassSlot[sdfResolveTileOf(pixel)] : 0u);

            color = puckPackHalf4(currentColor.Load(int3(pixel, 0)));
            if (held != 0u) {
                uint filter = sdfGlassImage[sdfGlassImageFilterWord((held - 1u), sdfGlassTilePlace(pixel))];

                glass = (held | (((filter & SdfGlassSkyFilterWritten) != 0u) ? SdfResolveGlassCovered : 0u));
            }
        }
        sdfResolveTileColor[entry] = color;
        sdfResolveTileGlass[entry] = glass;
        content |= (((color.x | color.y | glass) != 0u) ? SdfResolveHaloNonEmpty : 0u);
    }
    [loop] for (uint entry = lane; entry < SdfResolveCoreSamples; entry += 64u) {
        int2 local = int2((int)(entry % (uint)SdfResolveCoreEdge), (int)(entry / (uint)SdfResolveCoreEdge));
        uint2 surface = uint2(0u, 0u);
        uint2 normal = uint2(0u, 0u);
        float plane = 0.0;

        if (all(local < coreSize)) {
            SdfResolveSample sample = sdfResolveSampleLoad(sdfResolveClamp((sdfResolveCoreOrigin + local), render), render, temporal);

            surface = uint2(sample.identity, asuint(sample.t));
            normal = puckPackHalf4(float4(sample.plane.xyz, sample.reactive));
            plane = sample.plane.w;
        }
        sdfResolveCoreSurface[entry] = surface;
        sdfResolveCoreNormal[entry] = normal;
        sdfResolveCorePlane[entry] = plane;
        content |= (((surface.x | (normal.y >> 16u)) != 0u) ? SdfResolveHaloNonEmpty : 0u);
    }
    PUCK_WAVE_FOLD_OR(sdfResolveHaloContent, content, temporal);
    GroupMemoryBarrierWithGroupSync();
}
// The tile entry of a render-grid position. The tile holds every position the group reads; the clamp keeps an index in
// the tile whatever a caller passes.
uint sdfResolveTileEntry(int2 position) {
    int2 local = clamp((position - sdfResolveTileOrigin), int2(0, 0), (sdfResolveTileSize - 1));

    return (uint)((local.y * SdfResolveTileEdge) + local.x);
}
// Whether the render sample at `position` stands where it stood: its tile's decision says every pixel of the tile that
// hits shows a draw that has not moved since the preceding frame (SdfShadeTileUnmoved), which is what sdfPreviousPoint
// would find there by reading the sample's draw. False wherever the view did not survey. A decision a standing bins pass
// left from an earlier frame answers alike: the pass stands only while its scope's poses are those its render read
// (SdfWorldPasses' cadence bumps the sample revision otherwise), so then no draw has moved and sdfPreviousPoint finds
// every hit unmoved.
bool sdfResolveSampleUnmoved(int2 position, uint2 render) {
    return sdfShadeTileUnmoved(sdfResolveTileSurvey[sdfResolveTileOf(sdfResolveClamp(position, render))]);
}
// Whether the render sample at `position` lies in a tile that holds this frame (SdfShadeTileHeld), which no pass shaded:
// the lit image and the sample air there are what an earlier frame wrote, at that frame's jitter and view.
bool sdfResolveSampleHeld(int2 position, uint2 render) {
    return sdfShadeTileHeld(sdfResolveTileSurvey[sdfResolveTileOf(sdfResolveClamp(position, render))]);
}
// Whether a sample of the 3x3 about render sample `nearest` lies in a tile a stationary window takes no phase from: one
// that holds this frame, or one that shades it without its held neighbours' margins (SdfShadeTileStarved), whose
// filtered light is not what shading every tile stores. The 3x3's corners name every tile it touches.
bool sdfResolveHeld(int2 nearest, uint2 render) {
    bool held = false;

    [unroll] for (uint corner = 0u; corner < 4u; corner++) {
        int2 position = (nearest + int2((((corner & 1u) != 0u) ? 1 : -1), (((corner & 2u) != 0u) ? 1 : -1)));
        uint decision = sdfResolveTileSurvey[sdfResolveTileOf(sdfResolveClamp(position, render))];

        held = (held || sdfShadeTileHeld(decision) || sdfShadeTileStarved(decision));
    }
    return held;
}
// One render sample's lit color from the group's tile. The lit image is half-float
// (RenderGraphPackageCatalog.WorkingFormat), so the tile's packed color is the color loaded.
float4 sdfResolveTileColorAt(int2 position) {
    return puckUnpackHalf4(sdfResolveTileColor[sdfResolveTileEntry(position)]);
}
// The core entry of a render-grid position the core holds; the clamp keeps an index in the core whatever a caller passes.
uint sdfResolveCoreEntry(int2 position) {
    int2 local = clamp((position - sdfResolveCoreOrigin), int2(0, 0), int2((SdfResolveCoreEdge - 1), (SdfResolveCoreEdge - 1)));

    return (uint)((local.y * SdfResolveCoreEdge) + local.x);
}
// The surface identity of the render sample at a position the core holds: zero for a sample with no surface.
uint sdfResolveIdentityAt(int2 position) {
    return sdfResolveCoreSurface[sdfResolveCoreEntry(position)].x;
}
// One render sample at a render-grid position the core holds, from the group's tile.
SdfResolveSample sdfResolveSampleAt(int2 position) {
    uint entry = sdfResolveCoreEntry(position);
    uint2 surface = sdfResolveCoreSurface[entry];
    float4 normal = puckUnpackHalf4(sdfResolveCoreNormal[entry]);
    SdfResolveSample sample;

    sample.color = sdfResolveTileColorAt(position);
    sample.reactive = normal.w;
    sample.identity = surface.x;
    sample.t = asfloat(surface.y);
    sample.hit = (surface.x != 0u);
    sample.plane = float4(normal.xyz, sdfResolveCorePlane[entry]);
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
// Catmull-Rom over the sixteen nearest texels, read as nine bilinear taps (puckCatmullRomBilinear).
float4 sdfHistoryAt(float2 position, uint2 dims) {
    uint2 size;

    historyColor.GetDimensions(size.x, size.y);
    return puckCatmullRomBilinear(historyColor, samplers[SDF_FILTER_LINEAR], position, dims, float2(size));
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
            uint2 cell = uint2((tap & 3u), (tap >> 2u));
            uint slot = (glass ? (sdfResolveTileGlass[entry] & ~SdfResolveGlassCovered) : 0u);

            // The whole grid is current, so the tap's color is its clamped sample's (puckReconstructionTapWithin).
            tapColor = ((slot > 0u) ? sdfGlassImageColor(sdfGlassImage, (slot - 1u), sdfResolveClamp(at, render)) : puckUnpackHalf4(sdfResolveTileColor[entry]));
            // The central four lie in the core (sdfResolveTileCore).
            if (all(cell >= 1u) && all(cell <= 2u)) {
                uint2 surface = sdfResolveCoreSurface[sdfResolveCoreEntry(at)];

                if ((surface.x != 0u) && (asfloat(surface.y) < nearest)) {
                    nearest = asfloat(surface.y);
                    nearestAt = at;
                    seen = true;
                }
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
    uint phases;
    // The settle mark the pixel writes and its detail's code (frame/sdf-history-surface.hlsli), which the next frame's
    // rate survey reads.
    uint settle;
    uint detail;
    // Whether the pixel is carried, its own sample unshaded this frame and its history shown as it stands, and whether
    // it stands under such a sample with no history to show (the survey held a tile the receiver check then refused).
    bool carried;
    bool missed;
    // The ray distance of the surface a carried pixel shows, zero for none, which its transport is taken from.
    float surfaceT;
    // Whether the history this pixel writes may be read: its mean is finite.
    bool reusable;
    // Whether the pixel's footprint stands still with a valid, unreactive sample this frame, the condition a stationary
    // window, the opaque one or the glass one (sdfResolveGlassWindow), keeps its phases under.
    bool stationary;
    bool coherent;
    // Whether the pixel trails (passGroup.historyTrail): it shows its mean whole, and writes the trail mark with the share
    // of the earlier surface left as its total.
    bool trail;
};

// The temporal path: this frame's 3x3 samples joined by the history the pixel's motion reaches.
SdfResolveTemporalResult sdfResolveTemporal(uint3 id, uint2 extent, uint2 render, float2 jitter, float3 airDirection, bool skyHalo) {
    SdfResolveTemporalResult result;
    ViewportData view = worldView();
    float2 scale = (float2(extent) / float2(render));
    float2 center = ((float2(id.xy) + 0.5) / scale);
    int2 nearest = int2(floor(center - jitter));
    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    float weightSum = 0.0;
    float4 tonedSum = float4(0.0, 0.0, 0.0, 0.0);
    float tonedWeightSum = 0.0;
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
    uint hitIdentity = 0u;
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
    // The taps are read twice from the tile, their surfaces before the history is reached and their colors after it, so
    // neither the taps' receivers nor the colors' sums are held across the history's reads.
    uint firstIdentity = 0u;
    bool oneReceiver = true;
    // Whether no tap of the 3x3 shows a picture that changes by itself.
    bool tapsQuiet = true;
    bool ink = false;
    // A tap's weight is the Gaussian of its squared distance from the center, the product of each axis's, so each axis's
    // three are evaluated once; and the tap nearest the center is the one nearest along each axis, the first in tap order
    // on a tie. A tap's position is its clamped sample's.
    float3 weightsX = float3(0.0, 0.0, 0.0);
    float3 weightsY = float3(0.0, 0.0, 0.0);
    int2 closest = int2(-1, -1);
    float2 closestSquare = float2(3.402823e+38, 3.402823e+38);

    [unroll] for (int d = -1; d <= 1; d++) {
        float2 offset = ((((float2(sdfResolveClamp((nearest + int2(d, d)), render)) + 0.5) + jitter) - center) * scale);
        float2 square = (offset * offset);
        float2 weight = exp(-SdfResolveFilterFalloff * square);

        weightsX = ((d < 0) ? float3(weight.x, weightsX.yz) : ((d == 0) ? float3(weightsX.x, weight.x, weightsX.z) : float3(weightsX.xy, weight.x)));
        weightsY = ((d < 0) ? float3(weight.y, weightsY.yz) : ((d == 0) ? float3(weightsY.x, weight.y, weightsY.z) : float3(weightsY.xy, weight.y)));
        closest = int2(((square.x < closestSquare.x) ? d : closest.x), ((square.y < closestSquare.y) ? d : closest.y));
        closestSquare = min(closestSquare, square);
    }
    SdfResolveSample centerSample = (SdfResolveSample)0;

    [branch] if (!skyHalo) {
        firstIdentity = sdfResolveIdentityAt(nearest - 1);
        [unroll] for (int sy = -1; sy <= 1; sy++) {
            [unroll] for (int sx = -1; sx <= 1; sx++) {
                int2 position = (nearest + int2(sx, sy));
                uint entry = sdfResolveCoreEntry(position);
                uint2 surface = sdfResolveCoreSurface[entry];
                float tapReactive = f16tof32(sdfResolveCoreNormal[entry].y >> 16u);
                ink = ink || tapReactive < 0.0;
                if (tapReactive < 0.0) { tapReactive = -tapReactive - 1.0; }
                float t = asfloat(surface.y);

                tapsQuiet = (tapsQuiet && (tapReactive <= 0.0));
                oneReceiver = (oneReceiver && (surface.x == firstIdentity));
                if ((surface.x != 0u) && (!hit || (t < hitT))) {
                    hit = true;
                    hitT = t;
                    hitIdentity = surface.x;
                    hitAt = position;
                }
            }
        }
        centerSample = sdfResolveSampleAt(nearest + closest);
    }
    footprintStill = (footprintStill && tapsQuiet);

    // The tap nearest the center supplies the pixel's own reactivity and the receiver the history keeps.
    uint centerIdentity = centerSample.identity;
    float centerT = (centerSample.hit ? sdfResolveReceiverDistance(centerSample, airDirection) : 0.0);

    hitPixel = sdfResolveClamp(hitAt, render);
    hitRecord = sdfVisibilityRecord(hitPixel, 0u, render);
    result.reactive = saturate(centerSample.reactive < 0.0 ? -centerSample.reactive - 1.0 : centerSample.reactive);

    float reactive = result.reactive;

    result.accepted = false;
    result.complete = false;
    result.trail = false;
    result.carried = false;
    result.missed = false;
    uint pixelIndex = ((id.y * extent.x) + id.x);
    // Whether the motion reached a history texel, whether that texel trails and with what share left, and its settle
    // mark and detail.
    bool reached = false;
    bool historyTrailed = false;
    float historyTrailShare = 0.0;
    uint historySettle = SdfHistoryGathering;
    uint historyDetail = SdfHistoryWeightMask;
    uint historyPixel = pixelIndex;
    float2 historyPosition = float2(0.0, 0.0);
    float historyWeightGathered = 0.0;
    uint receiverIdentity = 0u;
    float receiverT = 0.0;
    // How far, in output pixels, the history moved to reach the pixel.
    float travel = 1.0e9;
    // The identity the reached history names, and its draw's generation this frame (sdfHistoryIdentityGeneration), which
    // the receiver the pixel keeps usually shares.
    uint historyIdentity = 0u;
    uint historyIdentityGeneration = 0u;

    if ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0)) {
        bool moved = false;
        float2 previousPixel = float2(0.0, 0.0);
        float2 currentPixel = float2(0.0, 0.0);
        float previousT = 0.0;

        if (hit) {
            // The point the nearest-depth sample's own jittered ray reached, carried by its shape or triangle.
            float3 direction = cameraRayDirection(view, ((float2(hitPixel) + 0.5) / float2(render)));
            float3 surfacePoint = (view.position.xyz + (direction * hitT));
            float3 previousPoint = surfacePoint;
            // A sample whose tile's survey shows no moved draw stands where it stood, as reading its draw would find. The
            // tile holds the record's identity and distance, which are all sdfPreviousPoint reads of its visibility.
            SdfVisibility hitVisibility;

            hitVisibility.t = hitT;
            hitVisibility.identity = hitIdentity;
            hitVisibility.material = 0;

            bool carried = (sdfResolveSampleUnmoved(hitAt, render) ||
                sdfPreviousPoint(hitRecord, hitVisibility, surfacePoint, previousPoint));

            if (carried) {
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

                historyIdentity = historySurface[sdfHistoryWord(historyPixel, SdfHistoryIdentityWord, extent)];
                uint historyReceiver = historySurface[sdfHistoryWord(historyPixel, SdfHistoryReceiverWord, extent)];
                float historyT = sdfHistoryDistanceOf(historyReceiver);
                // A receiver-plane distance in the preceding view, shifted by the camera's move along the nearest hit.
                float shift = (hit ? (previousT - hitT) : 0.0);
                // History written for a draw that has since vanished or whose slot a new draw took is never accepted.
                uint historyGeneration = sdfHistoryGenerationOf(historyReceiver);

                // Each lane reads its own draw's generation. A read the wave's first lane makes for the others is unsafe
                // here: the accept below branches on the identity the read branches on, and the compiler then moves the
                // wave's read into the first lane's own paths (the rendering skill's rule for a first-lane read).
                historyIdentityGeneration = sdfHistoryIdentityGeneration(historyIdentity);

                bool historyAlive = ((historyIdentity == 0u) ||
                    ((historyGeneration != 0u) && (historyIdentityGeneration == historyGeneration)));

                historyWeightGathered = sdfHistoryWeightOf(historyReceiver);
                reached = true;
                historySettle = sdfHistorySettleOf(historyReceiver);
                historyDetail = ((historySettle == SdfHistorySettled) ? sdfHistoryDetailOf(historyReceiver) : SdfHistoryWeightMask);
                historyTrailed = sdfHistoryTrailOf(historyReceiver);
                historyTrailShare = sdfHistoryTrailShareOf(historyReceiver);
                if (skyHalo) {
                    result.accepted = (historyIdentity == 0u);
                } else if (historyAlive) {
                    // Each tap's identity (0 on a miss) and tangent-plane distance along the output ray. Validating against
                    // every tap keeps an edge's history whichever side of it the jitter puts the nearest-depth tap on; the
                    // clip below still bounds what the history contributes.
                    [loop] for (uint tap = 0u; tap < 9u; tap++) {
                        SdfResolveSample sample = sdfResolveSampleAt(nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
                        float distance = (sample.hit ? sdfResolveReceiverDistance(sample, airDirection) : 0.0);
                        bool matches = ((sample.identity == 0u)
                            ? (historyIdentity == 0u)
                            : sdfHistoryReceiverMatches(sample.identity, historyIdentity, (distance + shift), historyT));

                        if (matches && (!result.accepted || (abs((distance + shift) - historyT) < abs((receiverT + shift) - historyT)))) {
                            receiverIdentity = sample.identity;
                            receiverT = distance;
                        }
                        result.accepted = (result.accepted || matches);
                    }
                }
            }
        }
    }

    // A stationary footprint that reaches a tile whose samples are not this frame's whole shading keeps no phase
    // (sdfResolveHeld).
    bool held = sdfResolveHeld(nearest, render);
    // Whether no pass shaded the pixel's own sample this frame, the tap nearest its center. Such a pixel is carried
    // (below), and the taps stand in only where its history is refused. Any other pixel leaves the unshaded taps of its
    // 3x3 out of everything it gathers, so its mean, box and moments are this frame's samples alone.
    bool staleCenter = sdfResolveSampleHeld((nearest + closest), render);
    // Moving ink is a display-width coverage signal. Reconstruct it in linear light at the unjittered output
    // center with a unit-sum tent. A brightness weight would widen dark lines and shrink light ones.
    bool lockInk = ink && !staleCenter && travel > SdfResolveStillTravel;
    if (lockInk) {
        float2 offset = center - jitter - (float2(nearest) + 0.5);
        weightsX = saturate(1.0 - abs(float3(-1.0, 0.0, 1.0) - offset.x));
        weightsY = saturate(1.0 - abs(float3(-1.0, 0.0, 1.0) - offset.y));
    }
    float taps = 0.0;
    // The taps' colors: their weighted mean, the same weighted by each tap's brightness, and their YCoCg box, moments and
    // coverage range.
    [unroll] for (int dy = -1; dy <= 1; dy++) {
        [unroll] for (int dx = -1; dx <= 1; dx++) {
            float4 color = 0.0;
            float luma = 0.0;
            [branch] if (!skyHalo) {
                uint entry = sdfResolveTileEntry(nearest + int2(dx, dy));
                color = puckUnpackHalf4(sdfResolveTileColor[entry]);
                luma = sdfResolveLuma(color.rgb);
            }
            bool present = (staleCenter || !sdfResolveSampleHeld((nearest + int2(dx, dy)), render));
            float weight = (present
                ? (((dx < 0) ? weightsX.x : ((dx == 0) ? weightsX.y : weightsX.z)) * ((dy < 0) ? weightsY.x : ((dy == 0) ? weightsY.y : weightsY.z)))
                : 0.0);
            float3 ycocg = sdfToYCoCg(color.rgb, luma);

            sum += (weight * color);
            weightSum += weight;
            // The moving blend's sums, each tap also weighed by its brightness on the display (sdfResolveBrightnessWeight).
            float toned = (weight * sdfResolveBrightnessWeight(ycocg.x));

            tonedSum += (toned * color);
            tonedWeightSum += toned;
            boxMin = (present ? min(boxMin, ycocg) : boxMin);
            boxMax = (present ? max(boxMax, ycocg) : boxMax);
            momentOne += (present ? ycocg : float3(0.0, 0.0, 0.0));
            momentTwo += (present ? (ycocg * ycocg) : float3(0.0, 0.0, 0.0));
            coverageMin = (present ? min(coverageMin, color.a) : coverageMin);
            coverageMax = (present ? max(coverageMax, color.a) : coverageMax);
            taps += (present ? 1.0 : 0.0);
        }
    }
    // The detail of what the pixel gathered (sdfHistoryDetailCode): its samples' range in brightness over their sum, and
    // a full step where their coverage differs.
    uint detail = ((coverageMax > coverageMin) ? SdfHistoryWeightMask
        : sdfHistoryDetailCode((boxMax.x - boxMin.x) / max((boxMax.x + boxMin.x), 1.0e-6)));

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
    uint phase = (passGroup.historyFrames % sdfResolvePeriod());
    // The ordinary receiver check already covers the interior. Only a rejected footprint needs the more expensive
    // proof that every tap is stationary before retaining a window across a phase's different receiver selection.
    footprintStill = (footprintStill && !result.accepted);
    // A tap stands still when its draw has not moved since the preceding frame (sdfMeshDrawUnmoved), which proves its
    // previous point is its current one without reading the triangle: a moved draw counts as moving even where one of
    // its triangles held still, which only declines the window there. The receiver the window was kept for must stand
    // too (sdfHistoryReceiverStill): still taps under an unchanged camera say nothing of what left the footprint, and a
    // body that moved off the pixel would leave its samples in the window. A tap's identity comes from the tile, and a tap
    // whose tile's survey shows no moved draw reads no draw (sdfResolveSampleUnmoved).
    [branch] if (footprintStill) {
        footprintStill = sdfHistoryReceiverStill(historySurface[sdfHistoryWord(pixelIndex, SdfHistoryIdentityWord, extent)]);
        [loop] for (uint tap = 0u; (tap < 9u) && !skyHalo; tap++) {
            int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
            uint identity = sdfResolveIdentityAt(position);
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
    }

    // At quarter scale the closest tap can be two output pixels away on both axes. Its
    // Gaussian weight is tiny but still finite, and its normalized sample is valid.
    result.gathered = ((weightSum > 0.0) && isfinite(weightSum) && all(isfinite(sum)));
    result.current = (result.gathered ? (sum / weightSum) : float4(0.0, 0.0, 0.0, 0.0));
    result.current.a = clamp(result.current.a, coverageMin, coverageMax);
    // The nearest surface the footprint sees this phase supplies the air its coverage composites with. Across a depth edge
    // that surface follows the jitter, which moves the edge's samples from one side to the other; a stationary window
    // holds one air for every phase instead (below).
    result.air = (hit ? sdfResolveAirAt(hitAt, render) : float4(0.0, 0.0, 0.0, 0.0));
    result.aired = hit;

    // A pixel that is not stationary keeps no phase, this frame's included: its window starts from the first frame it
    // stands still, so a pixel in motion writes an empty phases word and no word of the window.
    bool sampleValid = ((reactive <= 0.0) && result.gathered);
    result.stationary = (stationary && sampleValid);
    bool sameGrid = all(currentRows[4].xy == passGroup.previousView[4].xy);
    uint storedPhases = ((stationary && sameGrid) ? historySurface[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] : 0u);

    result.phases = 0u;
    // A stationary pixel whose footprint reaches a held tile holds: its window keeps every phase it has, and a whole one
    // shows the mean and the air the frame before stored at this pixel, which are what shading the tile this frame would
    // store again while nothing it reads has changed. A window not yet whole gathers no phase this frame, shows the
    // moving blend below (or its history, carried) and marks itself gathering, so the tile shades from the next frame
    // until it is whole.
    bool cycle = sdfResolveSumsCycle();
    bool hold = (stationary && held && (cycle ? (storedPhases & SdfCycleComplete) != 0u : sdfHistoryPhasesComplete(storedPhases)));
    if (hold) {
        result.phases = storedPhases;
        result.complete = true;
        result.stationary = true;
        result.accepted = true;
        result.accumulated = historyColor.Load(int3(id.xy, 0));
        result.total = sdfHistoryWeightCap();
        result.air = sdfUnpackTransport(uint2(historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)],
            historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord + 1u, extent)]));
        result.aired = (result.air.y > 0.0);
    } else if (stationary && held) {
        result.phases = storedPhases;
    } else if (stationary && sampleValid && cycle) {
        // A thin feature can disappear from all nine taps on one phase. Testing the published
        // mean against that phase's bounds throws away the very coverage we reconstructed.
        // Instead replace the standing mean only with a whole new cycle. A held tile can skip
        // phases, so track which distinct phases have contributed, regardless of their order.
        uint period = sdfResolvePeriod();
        bool maskFits = period <= 31u;
        uint mask = storedPhases & ~SdfCycleComplete;
        uint bit = 1u << (phase & 31u);
        bool fresh = !maskFits || ((mask & bit) == 0u);
        uint count = maskFits ? countbits(mask) : sdfCycleCount(storedPhases, phase);
        bool publish = fresh && (count + 1u == period);
        float4 accumulated = result.current;
        result.phases = storedPhases;
        if (fresh) {
            [unroll] for (uint component = 0u; component < 4u; component++) {
                uint address = sdfHistoryWindowWord(id, component, extent);
                if (count != 0u) { accumulated[component] += asfloat(historyWindowRW[address]); }
                historyWindowRW[address] = asuint(accumulated[component]);
            }
            result.phases = maskFits ? (publish ? SdfCycleComplete : (storedPhases | bit))
                : sdfCycleState(storedPhases, count + 1u, phase);
        }
        result.complete = (result.phases & SdfCycleComplete) != 0u;
        if (result.complete) {
            result.accumulated = publish ? accumulated / sdfHistoryWeightCap() : historyColor.Load(int3(id.xy, 0));
            result.accepted = true;
            result.total = sdfHistoryWeightCap();
        }
        // Preserve the nearest sample's transport throughout this cycle, even on phases that miss it.
        uint firstAir = sdfHistoryWindowWord(id, SdfWindowAirWord, extent);
        uint lastAir = sdfHistoryWindowWord(id, SdfWindowAirWord + 1u, extent);
        float4 storedAir = storedPhases != 0u ? sdfUnpackTransport(uint2(historyWindowRW[firstAir], historyWindowRW[lastAir])) : 0.0;
        if (storedPhases == 0u || result.air.y > storedAir.y * (1.0 + SdfResolveAirSurface) ||
            (hit && sdfResolveWindowTurn(id) && abs(result.air.y - storedAir.y) <= SdfResolveAirSurface * storedAir.y)) {
            uint2 air = sdfPackTransport(result.air);
            historyWindowRW[firstAir] = air.x;
            historyWindowRW[lastAir] = air.y;
        } else {
            result.air = storedAir;
        }
        result.aired = result.air.y > 0.0;
    } else if (stationary && sampleValid) {
        // The phase's coverage and its color over its coverage, the mean of the covered samples' colors.
        uint code = sdfHistoryCoverageCode(result.current.a);
        uint packed = puckPackSharedExponent((sum.a > 1.0e-6) ? (sum.rgb / sum.a) : float3(0.0, 0.0, 0.0));
        uint storedCode = sdfHistoryPhaseCode(storedPhases, phase);
        uint storedColor = ((storedCode != 0u) ? historyWindowRW[sdfHistoryWindowWord(id, phase, extent)] : 0u);

        // The same-phase comparison restarts the window on a light change. A view whose tiles may hold compares on
        // every frame, not only those the host says something moved in: a restart leaves the window short of whole, which
        // drops the pixel's settle mark, so its tile shades until the window is whole again.
        if (((passGroup.temporalMoved != 0u) || (passGroup.viewsRate.x > 1u)) && (storedCode != 0u) && sdfResolvePhaseChanged(code, packed, storedCode, storedColor)) {
            storedPhases = 0u;
            storedCode = 0u;
            storedColor = 0u;
            result.accepted = false;
        }

        result.phases = ((storedPhases & ~(0xFu << (4u * phase))) | (code << (4u * phase)));
        if ((storedCode == 0u) || (storedColor != packed)) {
            historyWindowRW[sdfHistoryWindowWord(id, phase, extent)] = packed;
        }
        // The air words hold one sample's air for the window, as the sample air packs it, and every phase composites the
        // window's coverage with it: phases whose nearest taps differ (the two sides of a still depth edge, or one
        // surface's taps at the jitter's offsets) composite alike, at the sample's own precision. The window's first phase
        // writes it; a phase that sees a surface nearer than the air's by more than SdfResolveAirSurface replaces it, so an
        // edge keeps its near surface's air; and once a period the group's turn (sdfResolveWindowTurn) writes its phase's
        // air where that is of the air's surface, so the words follow that surface's air and stand still while it does.
        uint2 storedAir = ((storedPhases != 0u)
            ? uint2(historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)], historyWindowRW[sdfHistoryWindowWord(id, (SdfWindowAirWord + 1u), extent)])
            : uint2(0u, 0u));
        uint2 air = sdfPackTransport(result.air);
        float storedInverse = sdfUnpackTransport(storedAir).y;
        float inverse = sdfUnpackTransport(air).y;
        bool nearer = (inverse > (storedInverse * (1.0 + SdfResolveAirSurface)));
        bool alike = (abs(inverse - storedInverse) <= (SdfResolveAirSurface * storedInverse));
        bool writes = ((storedPhases == 0u) || (hit && (nearer || (alike && sdfResolveWindowTurn(id)))));

        if (writes && ((storedPhases == 0u) || any(storedAir != air))) {
            historyWindowRW[sdfHistoryWindowWord(id, SdfWindowAirWord, extent)] = air.x;
            historyWindowRW[sdfHistoryWindowWord(id, (SdfWindowAirWord + 1u), extent)] = air.y;
        }
        result.air = sdfUnpackTransport(writes ? air : storedAir);
        result.aired = (result.air.y > 0.0);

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
            bool turn = sdfResolveWindowTurn(id);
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
            result.total = sdfHistoryWeightCap();
        }
    }
    bool agreed = false;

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
                float3 carriedColor = sdfToYCoCg(max(previous.rgb, 0.0));

                sdfResolveVarianceBox((momentOne / taps), (momentTwo / taps), clipMin, clipMax);

                float3 clipped = sdfClipToBox(carriedColor, clipMin, clipMax);
                float coverage = clamp(previous.a, coverageMin, coverageMax);

                historyWeight = (clamp(historyWeightGathered, 0.0, sdfHistoryWeightCap()) * (1.0 - reactive));
                history = float4(sdfFromYCoCg(clipped), coverage);
                // Whether this frame's samples leave the history where it stood, within the share of its light a window
                // restarts past where no display value applies (passGroup.viewsRateBounds.w), and it is gathered whole.
                agreed = ((historyWeightGathered >= (sdfHistoryWeightCap() * (1.0 - (0.5 / float(SdfHistoryWeightMask))))) &&
                    all(abs(clipped - carriedColor) <= (passGroup.viewsRateBounds.w * max(carriedColor.x, 1.0e-4))) &&
                    (abs(coverage - previous.a) <= passGroup.viewsRateBounds.w));
            }
        }
        result.carried = (staleCenter && result.accepted && !result.trail);
        result.missed = (staleCenter && !result.carried);
        if (result.trail) {
            // The trail's colour, its share of what the history carried laid over this frame's samples; its total is the
            // share left, which the receiver word holds under the trail mark.
            result.accumulated = lerp(result.current, previous, trailShare);
            result.total = (trailLeft * sdfHistoryWeightCap());
        } else if (result.carried) {
            // A carried pixel shows its history as it stands: the taps about it are an earlier frame's, so they neither
            // clip it nor join it, and it keeps the weight and the detail its history had.
            result.accumulated = float4(max(previous.rgb, 0.0), saturate(previous.a));
            result.total = historyWeightGathered;
            detail = historyDetail;
        } else {
            // A moving receiver earns one phase for a fresh gather. A stale center that failed
            // reprojection can show its fallback, but has no validated sample to carry forward.
            float earned = (result.gathered && !result.missed) ? sdfHistorySampleWeight(phase) : 0.0;
            result.total = historyWeight + (stationary ? weightSum : earned);
            if (lockInk) {
                // Keep at most one reprojected sample in the line's colour, independently of
                // the receiver's age. The short response preserves the authored width in motion.
                float prior = min(weightSum, historyWeight);
                result.accumulated = (sum + prior * history) / max(prior + weightSum, 1.0e-6);
            } else {
                // Normalize the moving gather to one frame while retaining brightness weighting
                // inside it. The stationary window's provisional blend retains its spatial mass.
                float normalization = (!stationary && result.gathered) ? rcp(weightSum) : 1.0;
                float historyToned = (historyWeight * sdfResolveBrightnessWeight(sdfToYCoCg(history.rgb).x));
                result.accumulated = ((history * historyToned) + tonedSum * normalization)
                    / max(historyToned + tonedWeightSum * normalization, 1.0e-6);
            }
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
    // A pixel that keeps the receiver its history named, as nearly every pixel of a still view does, stores the
    // generation read for it above; only a pixel whose receiver changed reads its draw.
    result.generation = historyIdentityGeneration;
    [branch] if (!reached || (centerIdentity != historyIdentity)) {
        result.generation = sdfHistoryIdentityGeneration(centerIdentity);
    }
    result.coherent = (oneReceiver && (firstIdentity == centerIdentity) && (centerIdentity != 0u));
    // The settle mark: settled while the pixel's history may stand for its shading; changing where a sample of its
    // footprint shows a picture that changes by itself, which keeps no window; and gathering otherwise. A stationary
    // pixel's history may stand once its window is whole, which is when the window shows what shading the pixel's samples
    // again would store. A pixel that keeps no window (its history comes from another pixel) may let its history stand
    // while this frame's samples agree with it gathered whole (`agreed`), and a carried pixel, which has no sample to
    // ask, keeps the mark its history carried.
    // Periods too long for the mask need consecutive renders while rebuilding a partial sum.
    bool partial = cycle && sdfResolvePeriod() > 31u && (result.phases & 255u) != 0u;
    bool whole = (stationary
        ? (result.stationary && result.complete && !partial)
        : (result.carried ? (historySettle == SdfHistorySettled) : agreed));

    result.settle = ((!tapsQuiet || (reactive > 0.0)) ? SdfHistoryChanging
        : ((whole && result.reusable) ? SdfHistorySettled : SdfHistoryGathering));
    // A pixel some of whose samples no pass shaded this frame saw part of its detail, so it keeps what its history saw
    // where that is more.
    result.detail = ((held && !result.carried) ? max(detail, historyDetail) : detail);
    result.surfaceT = (centerSample.hit ? centerT : (hit ? hitT : 0.0));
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
    uint2 tiles = sdfOutputTileGrid(extent);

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

    // A grid switch can change the window encoding while retaining the screen-sized allocation.
    fresh = fresh || any(passGroup.previousView[4].xy != float2(passGroup.imageExtent));
    if (sdfResolveSumsCycle()) {
        uint state = fresh ? 0u : glassWindowRW[maskAt];
        uint count = sdfCycleCount(state, phase);
        float4 sum = resolved;
        [unroll] for (uint component = 0u; component < 4u; component++) {
            uint address = sdfGlassWindowWord(base, component, pixel);
            if (count != 0u) { sum[component] += asfloat(glassWindowRW[address]); }
            glassWindowRW[address] = asuint(sum[component]);
        }
        state = sdfCycleState(state, count + 1u, phase);
        glassWindowRW[maskAt] = state;
        if ((state & SdfCycleComplete) == 0u) { return resolved; }
        // The glass overlay is separate from opaque history. Keep the published mean beside this pixel's sum.
        uint first = sdfGlassWindowWord(base, 4u, pixel);
        uint second = sdfGlassWindowWord(base, 5u, pixel);
        if (count + 1u == sdfResolvePeriod()) {
            uint2 mean = puckPackHalf4(clamp(sum / sdfHistoryWeightCap(), -65504.0, 65504.0));
            glassWindowRW[first] = mean.x;
            glassWindowRW[second] = mean.y;
            return puckUnpackHalf4(mean);
        }
        return puckUnpackHalf4(uint2(glassWindowRW[first], glassWindowRW[second]));
    }

    uint bit = (1u << phase);
    uint stored = (fresh ? 0u : glassWindowRW[maskAt]);
    uint packed = puckPackSharedExponent(max(resolved.rgb, 0.0));
    uint colorAt = sdfGlassWindowWord(base, phase, pixel);
    uint alphaAt = sdfGlassWindowWord(base, (SdfGlassWindowAlphaWord + (phase >> 1u)), pixel);
    uint shift = ((phase & 1u) * 16u);
    uint alphas = glassWindowRW[alphaAt];
    uint alpha = (f32tof16(resolved.a) & 0xFFFFu);

    // As the opaque window does: under draws that moved, a phase that changed past the light bound (in its alpha or
    // the light of its color) restarts the window from this frame's sample (sdfResolveTemporal).
    if ((passGroup.temporalMoved != 0u) && ((stored & bit) != 0u)) {
        float storedAlpha = f16tof32((alphas >> shift) & 0xFFFFu);
        float light = sdfToYCoCg(puckUnpackSharedExponent(packed)).x;
        float storedLight = sdfToYCoCg(puckUnpackSharedExponent(glassWindowRW[colorAt])).x;

        if (sdfResolveCoverageChanged(resolved.a, storedAlpha) ||
            sdfResolveLightChanged(light, storedLight)) {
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

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint lane : SV_GroupIndex) {
    uint2 extent = passGroup.extent;
    uint2 render = passGroup.imageExtent;
    float2 jitter = passGroup.jitter;
    // Whether the view runs the temporal fragment, whose history color is the picture the composite reads, and whether
    // this frame resolves over it: a debug view that does not preserve the scene shows the spatial path alone. These
    // dispatch-wide choices combine with and() and or(), never && or ||, which branch on scalars: with that branch ahead
    // of the tile fill, NVIDIA's Turing compiler miscompiles the fill (docs/upstream/nvidia-turing-resolve-fill.md).
    bool keeps = (passGroup.temporal != 0u);
    bool temporal = and(keeps, sdfDebugPreservesScene(passGroup.debugMode));
    bool glassOutput = (passGroup.resolveGlassOutput != 0u);
    // The group's glass window slot, claimed while any of its pixels' footprints shows glass; the choice to look is the
    // dispatch's, so every lane reaches each barrier.
    bool glassWindowed = and(temporal, glassOutput);
    bool glassOverlay = glassOutput;
    uint glassTiles = sdfGlassWindowTiles(extent);
    uint glassBase = 0u;
    bool glassFresh = true;
    bool glassFootprint = false;
    bool glassNear = false;

    // The barrier publishes the cleared words before any wave folds into them: the fill folds its tile's content ahead of
    // its own barrier, and a wave's clear would otherwise erase another's fold. No dispatch-wide flag guards a clear
    // (docs/upstream/nvidia-turing-resolve-fill.md).
    if (lane == 0u) {
        sdfResolveHaloContent = 0u;
        sdfResolveOutputRejected = 0u;
        sdfGlassWindowWanted = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    // Every pixel but an exact copy of its own sample reads its footprint's samples from the group's tile; the choice is
    // the dispatch's, so the whole group reaches the tile's barrier. Only a view without the temporal fragment
    // (sdfResolveSpatial's glass taps) and one with a glass output read the tile's glass words, and only a temporal view
    // whose surface pass surveyed its tiles this frame reads the survey.
    if (or(temporal, any(render != extent))) {
        sdfResolveTileFill((groupId.xy * 8u), lane, extent, render, jitter, temporal, or(!keeps, glassOutput), glassWindowed,
            and(temporal, sdfViewsRateSurveys(sdfViewMode(worldView()))));
    }
    if (glassWindowed) {
        if (all(id.xy < extent)) {
            float2 position = sdfResolvePosition(id.xy, extent, render);

            glassFootprint = sdfResolveGlassFootprint((position - jitter), render);
            glassNear = (glassFootprint || sdfResolveGlassNear(position));
            if (glassNear) {
                InterlockedOr(sdfGlassWindowWanted, 1u);
            }
        }
        GroupMemoryBarrierWithGroupSync();
        // Lane 0 claims for the group, and a group near no glass claims nothing; no barrier waits on a branch over the
        // group's memory.
        if (lane == 0u) {
            bool fresh = true;
            sdfGlassWindowHeld = ((sdfGlassWindowWanted != 0u)
                ? sdfGlassWindowClaim(sdfOutputTileIndex(groupId.xy, extent), glassTiles, passGroup.historyFrames, fresh)
                : 0u);
            sdfGlassWindowFresh = (fresh ? 1u : 0u);
        }
        GroupMemoryBarrierWithGroupSync();
        glassBase = ((sdfGlassWindowHeld != 0u) ? sdfGlassWindowSlotBase(glassTiles, (sdfGlassWindowHeld - 1u)) : 0u);
        glassFresh = (sdfGlassWindowFresh != 0u);
        glassOverlay = (sdfGlassWindowWanted != 0u);
    }
    // Every input tap was proved empty through the whole halo, including the core's receiver and reactivity. This
    // permits the tap shortcut alone. Reprojection, history windows and trails still run for an empty current halo.
    bool skyHalo = and(and(temporal, !glassOverlay), ((sdfResolveHaloContent & SdfResolveHaloNonEmpty) == 0u));
    bool inside = all(id.xy < extent);
    uint rejected = 0u;
    // Whether the pixel is carried, and whether it stands under an unshaded sample with no history to show, for the
    // `rate-carried` row.
    uint carried = 0u;
    uint missed = 0u;
    uint historyRow = 0u;
    uint saturated = 0u;
    if (inside) {
        // The spatial path at this frame's sample grid: the sample of render pixel i lies at i + 0.5 + jitter.
        bool unjittered = (!temporal || all(jitter == 0.0));
        float2 position = sdfResolvePosition(id.xy, extent, render);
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
        history.stationary = false;
        history.coherent = false;
        history.reusable = false;
        history.trail = false;
        history.settle = SdfHistoryGathering;
        history.detail = 0u;
        history.carried = false;
        history.missed = false;
        history.surfaceT = 0.0;
        if (temporal) {
            history = sdfResolveTemporal(id, extent, render, jitter, airDirection, skyHalo);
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
        // A carried pixel's samples hold an earlier frame's air, so its transport is the word of one sample at its
        // surface's distance, which the composite turns into this frame's air for the coverage the pixel shows.
        if (history.carried) {
            copied = true;
            copyWord = sdfTransportSampleWord(history.surfaceT);
        }
        carried = (history.carried ? 1u : 0u);
        missed = (history.missed ? 1u : 0u);

        bool shows = all(isfinite(resolved));
        uint pixelIndex = ((id.y * extent.x) + id.x);
        if (keeps) {
            // This colour and its receiver always come from the same opaque image, for both reprojection and SSR.
            bool reusable = (temporal && history.reusable && shows);

            historyColorRW[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : float4(0.0, 0.0, 0.0, 0.0));
            if (temporal) {
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryIdentityWord, extent)] = history.identity;
                historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryPhasesWord, extent)] = (reusable ? history.phases : 0u);
            }
            // The receiver word follows the picture (below).
            history.reusable = reusable;
        }
        if (glassOverlay) {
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
                uint phase = (passGroup.historyFrames % sdfResolvePeriod());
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
        if (!keeps || glassOverlay) {
            output[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : 0.0);
        }

        // The transport follows the colour shown, from the same current footprint when it contains glass.
        transportRW[pixelIndex] = (copied ? copyWord : (shows ? sdfPackTransport(resolved.a * air) : uint2(0u, 0u)));
        if (and(keeps, temporal)) {
            // A group near glass marks every pixel of it: the glass shade reads the lit image about each glass pixel, so
            // the samples there are shaded on every frame (SdfViewsRateGlass). A pixel whose picture did not show, or
            // whose history may not be read, is gathering whatever it found.
            uint settle = (glassOverlay ? SdfHistoryGlass
                : (((history.settle == SdfHistorySettled) && !history.reusable) ? SdfHistoryGathering : history.settle));

            historySurfaceRW[sdfHistoryWord(pixelIndex, SdfHistoryReceiverWord, extent)] = sdfHistoryPackReceiver(history.distance,
                (history.reusable ? history.total : 0.0), history.generation, settle, (history.reusable && history.trail), history.detail);

            // Count the actual accumulated weight, independent of the settle mark. A moving receiver can
            // be fully weighted even when a neighbourhood clip keeps it from licensing a held tile.
            if (history.reusable && !history.trail && history.reactive == 0.0 && !history.missed && !history.carried) {
                historyRow = history.stationary ? 6u : 5u;
                saturated = (history.stationary ? history.complete :
                    history.total >= sdfHistoryWeightCap() * (1.0 - 0.5 / float(SdfHistoryWeightMask))) ? 1u : 0u;
            }
        }
        bool opaque = (shows && (resolved.a >= 1.0));
        bool pureSky = (skyHalo && shows && all(resolved == 0.0));
        bool stationary = (opaque && !glassOverlay && history.stationary && history.coherent && history.reusable);

        rejected = ((opaque ? 0u : SdfOutputOpaque) | (pureSky ? 0u : SdfOutputPureSky) | (stationary ? 0u : SdfOutputStationary));
        sdfWorkTexels = 1u;
    }
    PUCK_WAVE_FOLD_OR(sdfResolveOutputRejected, rejected, inside);
    GroupMemoryBarrierWithGroupSync();
    if (lane == 0u) {
        uint flags = (~sdfResolveOutputRejected & (SdfOutputOpaque | SdfOutputPureSky | SdfOutputStationary));

        // A glass footprint writes the overlay even when its window pool refuses a slot. On every other tile the
        // freshly written flag withdraws the overlay, independently of its storage's old bytes or its history epoch.
        resolvedTilesRW[sdfOutputTileIndex(groupId.xy, extent)] = (flags | (glassOverlay ? SdfOutputGlass : 0u));
        if (glassOverlay) {
            puckCountDetail(0u, 1u, 0u, 0u, 0u, 0u);
        }
        uint detail = (((flags & SdfOutputPureSky) != 0u) ? 1u : (((flags & SdfOutputStationary) != 0u) ? 2u : 3u));
        puckCountDetail(detail, 1u, 0u, 0u, 0u, 0u);
    }
    // The pixels carried as steps and those with no history to carry as texels (SdfResolveRecorder's `rate-carried`).
    if (WaveActiveAnyTrue((carried | missed) != 0u)) {
        puckCountDetail(4u, carried, missed, 0u, 0u, 0u);
    }
    if (historyRow != 0u) {
        puckCountDetail(historyRow, saturated, 1u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
