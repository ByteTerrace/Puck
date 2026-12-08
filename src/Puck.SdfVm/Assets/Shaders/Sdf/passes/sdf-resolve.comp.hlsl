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

    return ((((passGroup.historyFrames + group.x) + (3u * group.y)) % SDF_TEMPORAL_PERIOD) == 0u);
}
// How far, as a share of its scaled inverse distance, a phase's nearest surface may lie from the window's air and still be
// the surface the air is of: a still surface's nearest tap moves with the jitter by a pixel's footprint, which at a
// grazing angle changes its distance by a percent or so, while the two sides of a depth edge lie far further apart.
static const float SdfResolveAirSurface = 0.02;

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
static const int SdfResolveTileEdge = 12;
static const uint SdfResolveTileSamples = (uint)(SdfResolveTileEdge * SdfResolveTileEdge);
groupshared uint2 sdfResolveTileColor[SdfResolveTileSamples];
// A slot plus one for a sample with glass image data, with the high bit set for a shaded interface or medium.
static const uint SdfResolveGlassCovered = 0x80000000u;
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
groupshared uint sdfResolveTileGlass[SdfResolveTileSamples];
#endif
groupshared float4 sdfResolveTilePlane[SdfResolveTileSamples];
// A sample's identity, zero with no surface, and its ray distance's bits.
groupshared uint2 sdfResolveTileSurface[SdfResolveTileSamples];
groupshared float sdfResolveTileReactive[SdfResolveTileSamples];
static int2 sdfResolveTileOrigin = int2(0, 0);
static int2 sdfResolveTileSize = int2(SdfResolveTileEdge, SdfResolveTileEdge);
// The survey words (frame/sdf-view-tiles.hlsli) of the 3x3 render tiles from sdfResolveSurveyOrigin, which hold every
// sample of a tile at most SdfResolveTileEdge a side; zero for a tile past the grid, and every word zero on a frame whose
// view does not survey.
groupshared uint sdfResolveTileSurvey[9];
static uint2 sdfResolveSurveyOrigin = uint2(0u, 0u);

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
    float top = (float(dims) - 1.0);
    float low = (center - SdfResolveTileSlack);
    float high = (centerLast + SdfResolveTileSlack);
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
}

#if defined(SDF_RESOLVE_OPAQUE_ONLY) || defined(SDF_RESOLVE_GLASS_ONLY)
// Uniform group check: true iff any render tile intersecting this 8x8 output tile's temporal + glass-near footprint
// has its shown bit set in sdfGlassTiles. Both ResolveOpaque and ResolveGlass evaluate this exact helper so their
// outputs partition the screen cleanly without barriers or double writes.
bool sdfResolveGroupHasGlass(uint2 first, uint2 extent, uint2 render, float2 jitter) {
    uint words;
    uint stride;

    sdfGlassTiles.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tileCount = sdfGlassTileCount(render);

    if ((capacity < tileCount) || (sdfGlassTiles[SdfGlassTilesListedWord] == 0u)) {
        return false;
    }

    float2 scale = (float2(render) / float2(extent));
    float2 low = (((float2(first) + 0.5) * scale) - 0.5);
    float2 center = ((float2(first) + 0.5) * scale);
    float2 centerLast = ((float2(first + 7u) + 0.5) * scale);
    int reach = ((passGroup.viewsRate.x > 1u) ? 2 : 1);
    int2 x = sdfResolveTileBounds(center.x, centerLast.x, jitter.x, reach, true, true, render.x);
    int2 y = sdfResolveTileBounds(center.y, centerLast.y, jitter.y, reach, true, true, render.y);
    int2 fixedOrigin = (int2(floor(low)) - 2);
    int2 lo = int2((((x.y - x.x) < SdfResolveTileEdge) ? x.x : fixedOrigin.x), (((y.y - y.x) < SdfResolveTileEdge) ? y.x : fixedOrigin.y));
    int2 hi = int2((((x.y - x.x) < SdfResolveTileEdge) ? x.y : ((fixedOrigin.x + SdfResolveTileEdge) - 1)),
        (((y.y - y.x) < SdfResolveTileEdge) ? y.y : ((fixedOrigin.y + SdfResolveTileEdge) - 1)));
    uint2 tMin = (sdfResolveClamp(lo, render) / SDF_GLASS_TILE_EDGE);
    uint2 tMax = (sdfResolveClamp(hi, render) / SDF_GLASS_TILE_EDGE);
    uint across = sdfGlassTilesAcross(render);

    [loop] for (uint ty = tMin.y; (ty <= tMax.y); ty++) {
        [loop] for (uint tx = tMin.x; (tx <= tMax.x); tx++) {
            uint tile = ((ty * across) + tx);

            if (((sdfGlassTiles[sdfGlassTileShownWord(capacity, tile)] >> (tile & 31u)) & 1u) != 0u) {
                return true;
            }
        }
    }
    return false;
}
#endif

// Reads one render sample from its own resources. Only a temporal dispatch reads a sample's reactivity and tangent
// plane (sdfResolveTemporal), and only it binds a reactivity buffer: a spatial view's binding is the tables' small
// filler, which a read at the render extent would run past, so a spatial load leaves both zero.
SdfResolveSample sdfResolveSampleLoad(int2 position, uint2 render, float2 invRender, ViewportData view, bool temporal, bool loadSurface) {
    uint2 pixel = sdfResolveClamp(position, render);
    SdfResolveSample sample;

    sample.color = currentColor.Load(int3(pixel, 0));
    sample.reactive = 0.0;
    sample.hit = false;
    sample.identity = 0u;
    sample.t = 0.0;
    sample.plane = float4(0.0, 0.0, 0.0, 0.0);
    if (loadSurface) {
        uint record = sdfVisibilityRecord(pixel, 0u, render);
        SdfVisibility visibility = sdfLoadVisibility(record);

        sample.reactive = (temporal ? reactivity[sdfReactivityIndex(pixel, 0u, render)] : 0.0);
        sample.hit = sdfVisibilityHit(visibility);
        sample.identity = (sample.hit ? visibility.identity : 0u);
        sample.t = visibility.t;
        if (and(temporal, sample.hit)) {
            float3 direction = cameraRayDirection(view, ((float2(pixel) + 0.5) * invRender));
            float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);

            sample.plane = float4(normal, (sample.t * dot(normal, direction)));
        }
    }
    return sample;
}
// Loads the group's tile. Every lane of the group calls it before any lane reads the tile, and it ends with the group
// barrier that publishes it. `first` is the group's first output pixel. `temporal` says the dispatch runs the temporal
// path, which alone reads the entries' reactivity and tangent planes (sdfResolveSampleLoad). `glassRead` says whether
// any path of the dispatch reads the tile's glass words (sdfResolveSpatial's glass taps, sdfResolveGlassFootprint,
// sdfResolveGlassNear): without it every entry's glass word is zero and its glass tiles go unread; `glassNear` whether
// sdfResolveGlassNear reads them; `surveys` whether the view surveyed its render tiles this frame (sdfViewsRateDecides).
// Every flag is the dispatch's, combined with and() and or() by the caller (docs/upstream/nvidia-turing-resolve-fill.md).
void sdfResolveTileFill(uint2 first, uint lane, uint2 extent, uint2 render, float2 jitter, bool temporal, bool glassRead,
    bool glassNear, bool surveys) {
    float2 scale = (float2(render) / float2(extent));
    float2 low = (((float2(first) + 0.5) * scale) - 0.5);
    float2 center = ((float2(first) + 0.5) * scale);
    float2 centerLast = ((float2(first + 7u) + 0.5) * scale);
    int reach = ((passGroup.viewsRate.x > 1u) ? 2 : 1);
    int2 x = sdfResolveTileBounds(center.x, centerLast.x, jitter.x, reach, temporal, glassNear, render.x);
    int2 y = sdfResolveTileBounds(center.y, centerLast.y, jitter.y, reach, temporal, glassNear, render.y);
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
            survey = sdfViewsRateTiles[sdfViewsRateTileWord(0u, ((tile.y * tiles.x) + tile.x))];
        }
        sdfResolveTileSurvey[lane] = survey;
    }

    // Every entry of the tile is written on every pass of a fixed-count loop, the rectangle's from its samples and the rest
    // as zero, which no read reaches (sdfResolveTileEntry): the rectangle saves the loads, not the stores. A loop whose
    // count was the rectangle's area, indexed by a division by its width, crawled on NVIDIA's Turing at -O3
    // (docs/upstream/nvidia-turing-resolve-fill.md).
    // The outer reach-2 ring is read only for luma contrast (sdfResolveSmoothRate), never for visibility, normal, or reactivity.
    int2 innerX = ((reach > 1) ? sdfResolveTileBounds(center.x, centerLast.x, jitter.x, 1, temporal, glassNear, render.x) : x);
    int2 innerY = ((reach > 1) ? sdfResolveTileBounds(center.y, centerLast.y, jitter.y, 1, temporal, glassNear, render.y) : y);
    ViewportData fillView = worldView();
    float2 invRender = (1.0 / float2(render));
    [loop] for (uint entry = lane; entry < SdfResolveTileSamples; entry += 64u) {
        int2 local = int2((int)(entry % (uint)SdfResolveTileEdge), (int)(entry / (uint)SdfResolveTileEdge));
        uint2 color = uint2(0u, 0u);
        uint2 surface = uint2(0u, 0u);
        float4 plane = float4(0.0, 0.0, 0.0, 0.0);
        float reactive = 0.0;
        uint glass = 0u;

        if (all(local < sdfResolveTileSize)) {
            int2 at = (sdfResolveTileOrigin + local);
            bool loadSurface = ((at.x >= innerX.x) && (at.x <= innerX.y) && (at.y >= innerY.x) && (at.y <= innerY.y));
            SdfResolveSample sample = sdfResolveSampleLoad(at, render, invRender, fillView, temporal, loadSurface);
            uint2 pixel = sdfResolveClamp(at, render);
            uint slot;

            color = puckPackHalf4(sample.color);
            surface = uint2(sample.identity, asuint(sample.t));
            plane = sample.plane;
            reactive = sample.reactive;
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
            if (glassRead && sdfGlassTileShownSlot(sdfGlassTiles, pixel, render, slot)) {
                uint filter = sdfGlassImage[sdfGlassImageFilterWord(slot, sdfGlassTilePlace(pixel))];

                glass = ((slot + 1u) | (((filter & SdfGlassSkyFilterWritten) != 0u) ? SdfResolveGlassCovered : 0u));
            }
#endif
        }
        sdfResolveTileColor[entry] = color;
        sdfResolveTileSurface[entry] = surface;
        sdfResolveTilePlane[entry] = plane;
        sdfResolveTileReactive[entry] = reactive;
#if !defined(SDF_RESOLVE_OPAQUE_ONLY)
        sdfResolveTileGlass[entry] = glass;
#endif
    }
    GroupMemoryBarrierWithGroupSync();
}
// The tile entry of a render-grid position. The tile holds every position the group reads; the clamp keeps an index in
// the tile whatever a caller passes.
uint sdfResolveTileEntry(int2 position) {
    int2 local = clamp((position - sdfResolveTileOrigin), int2(0, 0), (sdfResolveTileSize - 1));

    return (uint)((local.y * SdfResolveTileEdge) + local.x);
}
// Whether the render sample at `position` stands where it stood: its tile's survey says every pixel of the tile shows one
// draw and that draw has not moved since the preceding frame, which is what sdfPreviousPoint would find there by reading
// the sample's draw (frame/sdf-view-tiles.hlsli). False wherever the survey says nothing. A survey a standing surface pass
// left from an earlier frame answers alike: the pass stands only while its scope's poses are those its render read
// (SdfWorldPasses' cadence bumps the sample revision otherwise), so then no draw has moved and sdfPreviousPoint finds
// every hit unmoved.
bool sdfResolveSampleUnmoved(int2 position, uint2 render) {
    int2 tile = clamp((int2(sdfResolveClamp(position, render) / SDF_VISIBILITY_GROUP_EDGE) - int2(sdfResolveSurveyOrigin)), int2(0, 0), int2(2, 2));
    uint survey = sdfResolveTileSurvey[(tile.y * 3) + tile.x];

    return ((survey & (SdfViewsRateSurface | SdfViewsRateUnmoved)) == (SdfViewsRateSurface | SdfViewsRateUnmoved));
}
// Whether the sample's render tile can qualify for quarter-rate shading, from its surface-pass survey: skips glossy
// single-surface tiles unconditionally, and mixed/moved tiles while the camera stands still.
bool sdfResolveTileMayRate(int2 position, uint2 render, bool surveys, bool cameraStill) {
    if (!surveys) {
        return true;
    }
    int2 tile = clamp((int2(sdfResolveClamp(position, render) / SDF_VISIBILITY_GROUP_EDGE) - int2(sdfResolveSurveyOrigin)), int2(0, 0), int2(2, 2));
    uint survey = sdfResolveTileSurvey[(tile.y * 3) + tile.x];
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
// The share of a smooth mark's tolerance a pixel the history marked smooth may pass and stay marked: a band between
// marking and clearing, so a contrast that hovers at the tolerance as the light settles or the jitter turns does not
// switch the tile's rate frame by frame.
static const float SdfResolveSmoothHold = 1.5;
// The smooth-direction bits (sdfHistoryPackReceiver's rate, x then y) of a pixel whose 3x3 about render sample `nearest`
// shows one receiver, from its YCoCg box and the axis contrast about it: a direction is smooth when the box's every
// component spans at most the tolerance and the luma changes by at most half of it a pixel along the direction. The
// change is half the central difference over the 3x3, the change between samples two pixels apart, which a quarter-rated
// tile (one sample a 2x2 cell, sdf-pixel-entry.hlsli) reads as its full-rate shading does, so the marks the views filter
// decides by (sdf-views-rate.hlsli) do not move when the rate they decide does; a forward difference would read the cell's
// zero inside it and two pixels' change across it. A pixel whose history carried both bits (`historyRate`) keeps them
// within SdfResolveSmoothHold of the tolerance. The contrast's taps are read only for a pixel whose box passes.
uint sdfResolveSmoothRate(int2 nearest, float3 boxMin, float3 boxMax, uint historyRate) {
    float tolerance = (max(0.001, (0.06 * boxMax.x)) * ((historyRate == 3u) ? SdfResolveSmoothHold : 1.0));

    if (!all((boxMax - boxMin) <= tolerance)) {
        return 0u;
    }

    // Row-by-row and column-by-column central differences over the 5x5 tile entries keep only 5 lumas live at once
    // instead of a 25-float array.
    float2 contrast = float2(0.0, 0.0);

    [unroll] for (int a = -1; a <= 1; a++) {
        float rx0 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(-2, a)).rgb).x;
        float rx1 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(-1, a)).rgb).x;
        float rx2 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(0, a)).rgb).x;
        float rx3 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(1, a)).rgb).x;
        float rx4 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(2, a)).rgb).x;

        contrast.x = max(contrast.x, max(abs(rx2 - rx0), max(abs(rx3 - rx1), abs(rx4 - rx2))));
    }
    [unroll] for (int c = -1; c <= 1; c++) {
        float cy0 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(c, -2)).rgb).x;
        float cy1 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(c, -1)).rgb).x;
        float cy2 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(c, 0)).rgb).x;
        float cy3 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(c, 1)).rgb).x;
        float cy4 = sdfToYCoCg(sdfResolveTileColorAt(nearest + int2(c, 2)).rgb).x;

        contrast.y = max(contrast.y, max(abs(cy2 - cy0), max(abs(cy3 - cy1), abs(cy4 - cy2))));
    }
    // Half the central difference within half the tolerance.
    return (((contrast.x <= tolerance) ? 1u : 0u) | ((contrast.y <= tolerance) ? 2u : 0u));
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
// exact single texel load when aligned, and 5-tap bilinear Catmull-Rom when sub-pixel shifted.
float4 sdfHistoryAt(float2 position, uint2 dims) {
    float2 origin = floor(position);
    float2 f = (position - origin);

    if (all(abs(f) < 1.0e-4)) {
        return historyColor.Load(int3(sdfResolveClamp(int2(origin), dims), 0));
    }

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
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
            tapColor = puckUnpackHalf4(sdfResolveTileColor[entry]);
#else
            uint slot = (glass ? (sdfResolveTileGlass[entry] & ~SdfResolveGlassCovered) : 0u);

            // The whole grid is current, so the tap's color is its clamped sample's (puckReconstructionTapWithin).
            tapColor = ((slot > 0u) ? sdfGlassImageColor(sdfGlassImage, (slot - 1u), sdfResolveClamp(at, render)) : puckUnpackHalf4(sdfResolveTileColor[entry]));
#endif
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
SdfResolveTemporalResult sdfResolveTemporal(uint3 id, uint2 extent, uint2 render, float2 jitter, float3 airDirection) {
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
    uint hitRecord = 0u;
    int2 hitAt = int2(0, 0);
    uint2 hitPixel = uint2(0u, 0u);
    // Uniform constant-buffer equality against sdfCurrentViewRows without materializing float4[6] in registers or local memory.
    bool cameraStill = ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0) &&
        all(passGroup.viewPosition == passGroup.previousView[0].xyz) &&
        all(float4(passGroup.viewRight, passGroup.tanHalfFieldOfView) == passGroup.previousView[1]) &&
        all(float4(passGroup.viewUp, passGroup.aspectRatio) == passGroup.previousView[2]) &&
        all(passGroup.viewForward == passGroup.previousView[3].xyz) &&
        all(float2(passGroup.imageExtent) == passGroup.previousView[4].xy) &&
        all(float3(passGroup.nearDistance, passGroup.frustumOffset) == passGroup.previousView[5].xyz));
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
        exp(-SdfResolveFilterFalloff * ((baseOffset.x - scale.x) * (baseOffset.x - scale.x))),
        exp(-SdfResolveFilterFalloff * (baseOffset.x * baseOffset.x)),
        exp(-SdfResolveFilterFalloff * ((baseOffset.x + scale.x) * (baseOffset.x + scale.x))));
    float3 gaussY = float3(
        exp(-SdfResolveFilterFalloff * ((baseOffset.y - scale.y) * (baseOffset.y - scale.y))),
        exp(-SdfResolveFilterFalloff * (baseOffset.y * baseOffset.y)),
        exp(-SdfResolveFilterFalloff * ((baseOffset.y + scale.y) * (baseOffset.y + scale.y))));

    result.reactive = 0.0;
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
            float tapReactive = sdfResolveTileReactive[entry];
            float weight;
            if (interior) {
                weight = (gaussX[dx + 1] * gaussY[dy + 1]);
            } else {
                float2 offset = (((float2(pixel) + 0.5 + jitter) - center) * scale);
                weight = exp(-SdfResolveFilterFalloff * dot(offset, offset));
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
                hitRecord = sdfVisibilityRecord(pixel, 0u, render);
                hitAt = position;
                hitPixel = pixel;
            }
            sum += (weight * color);
            weightSum += weight;
            coverageMin = min(coverageMin, color.a);
            coverageMax = max(coverageMax, color.a);
        }
    }
    if (centerIdentity != 0u) {
        SdfResolveSample centerSample = (SdfResolveSample)0;
        centerSample.t = centerT;
        centerSample.plane = sdfResolveTilePlane[centerEntry];
        centerT = sdfResolveReceiverDistance(centerSample, airDirection);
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
    // How far, in output pixels, the history moved to reach the pixel.
    float travel = 1.0e9;

    if ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0)) {
        bool moved = false;
        float2 previousPixel = float2(0.0, 0.0);
        float2 currentPixel = float2(0.0, 0.0);
        float previousT = hitT;
        bool zeroMotion = (cameraStill && (!hit || sdfResolveSampleUnmoved(hitAt, render)));

        if (zeroMotion) {
            moved = true;
            historyPosition = float2(id.xy);
            travel = 0.0;
        } else {
            if (hit) {
                // The point the nearest-depth sample's own jittered ray reached, carried by its shape or triangle.
                float3 direction = cameraRayDirection(view, ((float2(hitPixel) + 0.5) / float2(render)));
                float3 surfacePoint = (view.position.xyz + (direction * hitT));
                float3 previousPoint = surfacePoint;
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
        if (moved) {
            if (all(historyPosition >= -0.5) && all(historyPosition <= (float2(extent) - 0.5))) {
                uint2 texel = (zeroMotion ? id.xy : sdfResolveClamp(int2(floor(historyPosition + 0.5)), extent));

                historyPixel = ((texel.y * extent.x) + texel.x);

                uint historyIdentity = historySurface[sdfHistoryWord(historyPixel, SdfHistoryIdentityWord, extent)];
                uint historyReceiver = historySurface[sdfHistoryWord(historyPixel, SdfHistoryReceiverWord, extent)];
                float historyT = sdfHistoryDistanceOf(historyReceiver);
                // A receiver-plane distance in the preceding view, shifted by the camera's move along the nearest hit.
                float shift = ((hit && !zeroMotion) ? (previousT - hitT) : 0.0);
                // History written for a draw that has since vanished or whose slot a new draw took is never accepted.
                uint historyGeneration = sdfHistoryGenerationOf(historyReceiver);
                bool historyAlive = ((historyIdentity == 0u) ||
                    ((historyGeneration != 0u) && (sdfHistoryIdentityGeneration(historyIdentity) == historyGeneration)));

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
                    } else if (!allSameIdentity || (centerIdentity == historyIdentity)) {
                        [loop] for (uint tap = 0u; tap < 9u; tap++) {
                            int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
                            uint entry = sdfResolveTileEntry(position);
                            uint2 surface = sdfResolveTileSurface[entry];
                            uint tapIdentity = surface.x;
                            if (tapIdentity != historyIdentity) { continue; }
                            float tapDist = 0.0;
                            if (tapIdentity != 0u) {
                                SdfResolveSample tmp = (SdfResolveSample)0;
                                tmp.t = asfloat(surface.y);
                                tmp.plane = sdfResolveTilePlane[entry];
                                tapDist = sdfResolveReceiverDistance(tmp, airDirection);
                            }
                            bool matches = ((tapIdentity == 0u)
                                || sdfHistoryReceiverMatches(tapIdentity, historyIdentity, (tapDist + shift), historyT));

                            if (matches && (!result.accepted || (abs((tapDist + shift) - historyT) < abs((receiverT + shift) - historyT)))) {
                                receiverIdentity = tapIdentity;
                                receiverT = tapDist;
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
        [loop] for (uint tap = 0u; tap < 9u; tap++) {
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
    }

    result.gathered = ((weightSum > 1.0e-6) && isfinite(weightSum) && all(isfinite(sum)));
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
    bool hasBox = false;
    float3 boxMin = float3(3.402823e+38, 3.402823e+38, 3.402823e+38);
    float3 boxMax = -boxMin;
    [branch] if (!result.complete) {
        // Defer YCoCg variance box, moments, and brightness-weighted blend sums out of the primary 3x3 gather loop so
        // settled stationary windows skip them entirely and 17 VGPRs do not stay live across motion reprojection.
        float historyWeight = 0.0;
        float4 history = float4(0.0, 0.0, 0.0, 0.0);
        float4 previous = float4(0.0, 0.0, 0.0, 0.0);

        if (result.accepted || result.trail) {
            previous = sdfHistoryAt(historyPosition, extent);

            // Clipping infinity can produce NaN, and even zero history weight cannot remove it (NaN * 0 is NaN).
            bool finite = all(isfinite(previous));

            result.accepted = (result.accepted && finite);
            result.trail = (result.trail && finite);
        }
        if (result.trail) {
            // The trail's colour, its share of what the history carried laid over this frame's samples; its total is the
            // share left, which the receiver word holds under the trail mark.
            result.accumulated = lerp(result.current, previous, trailShare);
            result.total = (trailLeft * SDF_HISTORY_WEIGHT_CAP);
        } else {
            float4 tonedSum = float4(0.0, 0.0, 0.0, 0.0);
            float tonedWeightSum = 0.0;
            float3 momentOne = float3(0.0, 0.0, 0.0);
            float3 momentTwo = float3(0.0, 0.0, 0.0);
            float2 bOff = (((float2(nearest) + 0.5 + jitter) - center) * scale);
            float3 gx = float3(
                exp(-SdfResolveFilterFalloff * ((bOff.x - scale.x) * (bOff.x - scale.x))),
                exp(-SdfResolveFilterFalloff * (bOff.x * bOff.x)),
                exp(-SdfResolveFilterFalloff * ((bOff.x + scale.x) * (bOff.x + scale.x))));
            float3 gy = float3(
                exp(-SdfResolveFilterFalloff * ((bOff.y - scale.y) * (bOff.y - scale.y))),
                exp(-SdfResolveFilterFalloff * (bOff.y * bOff.y)),
                exp(-SdfResolveFilterFalloff * ((bOff.y + scale.y) * (bOff.y + scale.y))));

            [loop] for (uint tap = 0u; tap < 9u; tap++) {
                int dx = ((int)(tap % 3u) - 1);
                int dy = ((int)(tap / 3u) - 1);
                int2 position = (nearest + int2(dx, dy));
                float4 color = sdfResolveTileColorAt(position);
                float weight;
                if (interior) {
                    float wx = ((dx < 0) ? gx.x : ((dx == 0) ? gx.y : gx.z));
                    float wy = ((dy < 0) ? gy.x : ((dy == 0) ? gy.y : gy.z));
                    weight = (wx * wy);
                } else {
                    uint2 pixel = sdfResolveClamp(position, render);
                    float2 offset = (((float2(pixel) + 0.5 + jitter) - center) * scale);
                    weight = exp(-SdfResolveFilterFalloff * dot(offset, offset));
                }
                float3 ycocg = sdfToYCoCg(color.rgb);
                float toned = (weight * sdfResolveBrightnessWeight(ycocg.x));

                tonedSum += (toned * color);
                tonedWeightSum += toned;
                boxMin = min(boxMin, ycocg);
                boxMax = max(boxMax, ycocg);
                momentOne += ycocg;
                momentTwo += (ycocg * ycocg);
            }
            hasBox = true;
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
            // The gathered weight counts the samples whole; the blend weighs each, the history among them, by its
            // brightness on the display, so a bright sample the jitter moves across an edge does not carry the mean.
            float historyToned = (historyWeight * sdfResolveBrightnessWeight(sdfToYCoCg(history.rgb).x));

            result.total = (historyWeight + weightSum);
            result.accumulated = (((history * historyToned) + tonedSum) / max((historyToned + tonedWeightSum), 1.0e-6));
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
    bool surveys = sdfViewsRateDecides(sdfViewMode(view));
    result.rate = 0u;
    [branch] if ((passGroup.viewsRate.x > 1u) && !result.trail && result.reusable && result.accepted && sampleValid && (coverageMin == 1.0) &&
        allSameIdentity && (result.complete || ((travel > SdfResolveStillTravel) && (historyWeightGathered >= 1.0))) &&
        sdfResolveTileMayRate(nearest, render, surveys, cameraStill)) {
        if (!hasBox) {
            [loop] for (uint tap = 0u; tap < 9u; tap++) {
                int2 position = (nearest + int2(((int)(tap % 3u) - 1), ((int)(tap / 3u) - 1)));
                float3 ycocg = sdfToYCoCg(sdfResolveTileColorAt(position).rgb);

                boxMin = min(boxMin, ycocg);
                boxMax = max(boxMax, ycocg);
            }
        }
        result.rate = sdfResolveSmoothRate(nearest, boxMin, boxMax, historyRate);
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

void sdfResolveTileRun(uint3 id, uint3 groupId, uint lane) {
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
#if defined(SDF_RESOLVE_OPAQUE_ONLY)
    if (glassOutput) {
        bool hasGlass = false;

        if (WaveIsFirstLane()) {
            hasGlass = sdfResolveGroupHasGlass((groupId.xy * 8u), extent, render, jitter);
        }
        if (WaveReadLaneFirst(hasGlass)) {
            return;
        }
    }
    keeps = true;
    temporal = true;
    sdfResolveTileFill((groupId.xy * 8u), lane, extent, render, jitter, true, false, false,
        sdfViewsRateDecides(sdfViewMode(worldView())));
#else
    // The group's glass window slot, claimed while any of its pixels' footprints shows glass; the choice to look is the
    // dispatch's, so every lane reaches each barrier.
    bool glassWindowed = and(temporal, glassOutput);
    uint glassTiles = sdfGlassWindowTiles(extent);
    uint glassBase = 0u;
    bool glassFresh = true;
    bool glassFootprint = false;
    bool glassNear = false;

    // The tile's barrier publishes this before any lane marks it: a glass-windowed view is temporal, so it fills the tile.
    if (and(glassWindowed, (lane == 0u))) {
        sdfGlassWindowWanted = 0u;
    }
    // Every pixel but an exact copy of its own sample reads its footprint's samples from the group's tile; the choice is
    // the dispatch's, so the whole group reaches the tile's barrier. Only a view without the temporal fragment
    // (sdfResolveSpatial's glass taps) and one with a glass output read the tile's glass words, and only a temporal view
    // whose surface pass surveyed its tiles this frame reads the survey.
    if (or(temporal, any(render != extent))) {
        sdfResolveTileFill((groupId.xy * 8u), lane, extent, render, jitter, temporal, or(!keeps, glassOutput), glassWindowed,
            and(temporal, sdfViewsRateDecides(sdfViewMode(worldView()))));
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
    if (all(id.xy < extent)) {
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
        if (!keeps || glassOutput) {
            output[id.xy] = (shows ? clamp(resolved, -65504.0, 65504.0) : 0.0);
        }

        // The transport follows the colour shown, from the same current footprint when it contains glass.
        transportRW[pixelIndex] = (copied ? copyWord : (shows ? sdfPackTransport(resolved.a * air) : uint2(0u, 0u)));
        sdfWorkTexels += 1u;
    }
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID, uint lane : SV_GroupIndex) {
#if defined(SDF_RESOLVE_GLASS_ONLY)
    // One CTA covers a 4x4 block of 8x8 output tiles (16x fewer empty glass CTAs across opaque regions).
    uint2 extent = passGroup.extent;
    uint2 render = passGroup.imageExtent;
    float2 jitter = passGroup.jitter;

    if (lane == 0u) {
        sdfGlassSuperMask = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    if (lane < 16u) {
        uint2 subTile = ((groupId.xy * 4u) + uint2((lane & 3u), (lane >> 2u)));

        if (all((subTile * 8u) < extent) && sdfResolveGroupHasGlass((subTile * 8u), extent, render, jitter)) {
            InterlockedOr(sdfGlassSuperMask, (1u << lane));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    uint superMask = sdfGlassSuperMask;

    if (superMask == 0u) {
        return;
    }
    [loop] for (uint iter = 0u; ((iter < 16u) && (superMask != 0u)); iter++) {
        uint bit = firstbitlow(superMask);

        superMask &= (superMask - 1u);

        uint2 tileGroup = ((groupId.xy * 4u) + uint2((bit & 3u), (bit >> 2u)));
        uint3 tileId = uint3(((tileGroup * 8u) + localId.xy), id.z);

        sdfResolveTileRun(tileId, uint3(tileGroup, groupId.z), lane);
        GroupMemoryBarrierWithGroupSync();
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
#else
    sdfResolveTileRun(id, groupId, lane);
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
#endif
}
