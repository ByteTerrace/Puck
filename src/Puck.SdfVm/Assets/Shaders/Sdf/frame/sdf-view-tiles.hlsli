// A temporal view's 8x8 render tiles and the one survey of them (SdfWorldPackage.WithRate): the grid the shade bins sort
// tiles over, and the word a tile the surface pass writes into the rate tiles as it writes the tile's records
// (sdfViewsRateTiles, passes/sdf-views-rate.hlsli), which later passes of the frame read rather than surveying the
// records again. The bins pass decides from it which tiles hold this frame and writes each tile's decision word
// (sdfShadeTileDecision), which the scatter, the filter and the resolve read.
//
// A survey word's bits. A tile may hold only while its own word and those about it carry no cause (sdfViewsRateHolds):
// - SdfViewsRateSurveyed: the surface pass surveyed the tile this frame;
// - SdfViewsRateMixed: some pixel shows another material than the tile's first pixel, or one of the two misses. Without
//   it the first pixel's shading program is the tile's (the bins pass's owner mask);
// - the causes, each an input of some pixel's shading that changed since its history was written. A tile counts in the
//   row of the highest it carries (sdfViewsRateCause):
//   - SdfViewsRateGathering: the pixel's history is still gathering its jitter window, as it is for a period after its
//     light changed past SdfViewsRate.LightChange or its surface arrived;
//   - SdfViewsRateNew: the pixel's history shows a draw that has since moved, left or changed its look, so the pixel has
//     no history of what it shows now;
//   - SdfViewsRateGlass: the pixel lies under or beside glass, whose shading reads the lit image about it;
//   - SdfViewsRateChanging: the pixel shows a picture that changes by itself, a screen's or a rippling opening's;
//   - SdfViewsRateTimed: the pixel's shading program reads the clock or a world lane, and that input moved since the
//     preceding frame;
//   - SdfViewsRateMoved: the pixel's draw moved since the preceding frame (sdfMeshDrawUnmoved);
//   - SdfViewsRateView: the view moved since the preceding frame.
// A word is written only on a frame whose view decides (sdfViewsRateDecides), and a reader reads it only on such a frame:
// the condition reads the pass block alone, which every pass of one view's frame writes from the one frame writer and
// the one temporal history (SdfWorldPasses.TemporalOf), so the writer and its readers agree on it.
#ifndef FRAME_SDF_VIEW_TILES_HLSLI
#define FRAME_SDF_VIEW_TILES_HLSLI
#include "sdf-debug-modes.hlsli"

static const uint SdfViewsRateSurveyed = 1u;
static const uint SdfViewsRateMixed = 2u;
static const uint SdfViewsRateGathering = 4u;
static const uint SdfViewsRateNew = 8u;
static const uint SdfViewsRateGlass = 16u;
static const uint SdfViewsRateChanging = 32u;
static const uint SdfViewsRateTimed = 64u;
static const uint SdfViewsRateMoved = 128u;
static const uint SdfViewsRateView = 256u;
static const uint SdfViewsRateCauses = 7u;

// The cause a survey word counts under: zero for none, else one for SdfViewsRateGathering up to SdfViewsRateCauses for
// SdfViewsRateView, the highest the word carries.
uint sdfViewsRateCause(uint survey) {
    uint causes = (survey >> 2u);

    return ((causes == 0u) ? 0u : (firstbithigh(causes) + 1u));
}

uint sdfShadeTilesAcross() {
    return ((passGroup.imageExtent.x + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE);
}
uint sdfShadeTileCount() {
    return (sdfShadeTilesAcross() * ((passGroup.imageExtent.y + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE));
}
// The tile a pixel lies in, in the row order the bins count tiles in.
uint sdfShadeTileOf(uint2 pixel) {
    return (((pixel.y / SDF_VISIBILITY_GROUP_EDGE) * sdfShadeTilesAcross()) + (pixel.x / SDF_VISIBILITY_GROUP_EDGE));
}

// The frames from one shading of a held tile to the next (SdfViewsRate.Interval): the one interval the turns give
// (sdfViewsRateTurn), since a block of two by two tiles has four classes.
static const uint SdfViewsRateInterval = 4u;

// Whether the view surveys its tiles this frame: a temporal view whose quality lets a tile hold (viewsRate.x,
// SdfViewsRate.Interval) and whose fragment binds the rate tiles (viewsRate.zw, the output extent, zero where the
// fragment binds none), with a preceding render to read and no debug view. It reads only the pass block and the view's
// mode, so it is uniform across a dispatch, and every pass of the view's frame agrees on it.
bool sdfViewsRateDecides(int viewMode) {
    return and(and(and((passGroup.viewsRate.x == SdfViewsRateInterval), all(passGroup.viewsRate.zw != 0u)),
            and((passGroup.temporal != 0u), (passGroup.historyFrames != 0u))),
        and(and((passGroup.previousView[0].w != 0.0), (passGroup.debugMode == 0u)), worldFinalShadingMode(viewMode)));
}

// Whether a tile that may hold shades this frame, its turn. The tiles lie in blocks of two by two, a block's class is
// the parity of its place along each axis, and a frame shades one class, so a tile shades one frame in four and a pixel
// inside its block's rim has its whole 3x3 of samples shaded together. The class steps back one a jitter period, so over
// four periods every class meets every jitter phase once, and the blocks shift a tile every four periods, along one axis,
// the other and then both, so over sixteen periods every pixel has stood inside a rim through every phase. At a period's
// end one class takes two frames running, so a tile's turns are five frames apart at the most while the blocks stand, and
// nine across a shift.
bool sdfViewsRateTurn(uint2 tile) {
    uint period = (passGroup.historyFrames / SDF_TEMPORAL_PERIOD);
    uint turn = ((passGroup.historyFrames - period) % SdfViewsRateInterval);
    uint shift = ((period / SdfViewsRateInterval) % 4u);
    uint2 block = (((tile + uint2((shift % 2u), (shift / 2u))) / 2u) % 2u);

    return all(block == uint2((turn % 2u), (turn / 2u)));
}

uint sdfShadeViewWords() {
    return (SDF_SHADE_TILE_HEADER_WORDS + ((((SDF_SHADE_TILE_PLANES + SDF_SHADE_TILE_CLUSTER_WORDS) + SDF_SHADE_TILE_SHARE_WORDS) + SDF_SHADE_OWNER_ENTRIES) * sdfShadeTileCount()));
}
uint sdfShadeBinsBase(uint viewIndex) {
    return (viewIndex * sdfShadeViewWords());
}
// The word holding a tile's decision, which the classifier writes and the scatter, the filter and the resolve read.
uint sdfShadeTileBinWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + sdfShadeTileCount()) + tile);
}

// A tile's decision: its bin in the low bits, then whether it holds this frame (SdfShadeTileHeld: it is in no bin, so
// neither the filter nor views visits it, and the resolve shows its pixels' stored windows), whether every pixel of it
// that hits shows a draw that has not moved since the preceding frame (SdfShadeTileUnmoved, which spares the resolve
// reading the draws), and whether a program of it reads its pixels' edges (SdfShadeTileSearches). The classifier is its
// only writer.
static const uint SdfShadeTileHeld = 1u;
static const uint SdfShadeTileUnmoved = 2u;
static const uint SdfShadeTileSearches = 4u;

uint sdfShadeTileDecision(uint bin, uint flags) {
    return (bin | (flags * SDF_SHADE_BINS));
}
uint sdfShadeTileBin(uint decision) { return (decision % SDF_SHADE_BINS); }
bool sdfShadeTileHeld(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileHeld) != 0u); }
bool sdfShadeTileUnmoved(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileUnmoved) != 0u); }
bool sdfShadeTileSearches(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileSearches) != 0u); }

// The word of a tile's survey in the rate tiles: one word a tile of the render extent, in the row order the shade bins
// count tiles in (sdfShadeTileOf), a view after another.
uint sdfViewsRateTileWord(uint viewIndex, uint tile) {
    return ((viewIndex * sdfShadeTileCount()) + tile);
}

#endif
