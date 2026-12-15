// A temporal view's 8x8 render tiles and the one survey of them (SdfWorldPackage.WithRate): the grid the shade bins sort
// tiles over, and the word a tile the surface pass writes into the rate tiles as it writes the tile's records
// (sdfViewsRateTiles, passes/sdf-views-rate.hlsli). The survey is the one decision of which tiles hold this frame
// (sdfViewsRateHolds): the surface pass makes it before its own lighting jobs, and every later pass of the frame reads
// it from the tile's word, or from the decision word the bins pass copies it into (sdfShadeTileDecision).
//
// A tile's word holds two halves, one a frame by the parity of the view's frame count, so the half the preceding frame
// wrote stands while this frame writes the other, and a pass may read any tile's preceding half while the surface pass
// runs. A half's bits:
// - SdfViewsRateMixed: some pixel shows another material than the tile's first pixel, or one of the two misses. Without
//   it the first pixel's shading program is the tile's (the bins pass's owner mask);
// - SdfViewsRateLicensed: in the preceding frame neither the tile nor a tile beside it named a cause, and no tile within
//   SdfViewsRateReach showed glass, so the tile may hold this frame;
// - the causes, each an input of some pixel's shading that changed since its history was written. A tile counts in the
//   row of the highest it carries (sdfViewsRateCause):
//   - SdfViewsRateGathering: the pixel's history is still gathering, as it is for a period after its light changed past
//     SdfViewsRate.LightChange or its surface arrived;
//   - SdfViewsRateNew: the pixel has no history of what it shows now: its history shows a draw that has since moved,
//     left or changed its look, or, under a view that moved, another receiver or none;
//   - SdfViewsRateGlass: the pixel lies under or beside glass, whose shading reads the lit image about it;
//   - SdfViewsRateChanging: the pixel shows a picture that changes by itself, a screen's or a rippling opening's;
//   - SdfViewsRateTimed: the pixel's shading program reads the clock or a world lane, and that input moved since the
//     preceding frame;
//   - SdfViewsRateMoved: the pixel's draw moved since the preceding frame (sdfMeshDrawUnmoved);
//   - SdfViewsRateView: the view moved since the preceding frame, and the pixel's history may not stand for its shading
//     within the view's bounds (SdfViewsRate.Detail, SdfViewsRate.Lobe);
// - the tag of the frame that decided it (sdfViewsRateTag), zero for a half a frame wrote without deciding, which names
//   SdfViewsRateMixed and SdfViewsRateMoved alone.
// A half is written only on a frame whose view surveys (sdfViewsRateSurveys), and a reader reads it only on such a frame:
// the condition reads the pass block alone, which every pass of one view's frame that binds the rate tiles writes from the
// one frame writer and the one temporal history (SdfWorldPasses.TemporalOf), so the writer and its readers agree on it.
#ifndef FRAME_SDF_VIEW_TILES_HLSLI
#define FRAME_SDF_VIEW_TILES_HLSLI
#include "sdf-debug-modes.hlsli"

static const uint SdfViewsRateMixed = 1u;
static const uint SdfViewsRateLicensed = 2u;
static const uint SdfViewsRateGathering = 4u;
static const uint SdfViewsRateNew = 8u;
static const uint SdfViewsRateGlass = 16u;
static const uint SdfViewsRateChanging = 32u;
static const uint SdfViewsRateTimed = 64u;
static const uint SdfViewsRateMoved = 128u;
static const uint SdfViewsRateView = 256u;
static const uint SdfViewsRateCauses = 7u;
static const uint SdfViewsRateCauseBits = (((1u << SdfViewsRateCauses) - 1u) << 2u);
static const uint SdfViewsRateTagShift = 10u;
static const uint SdfViewsRateTagBits = (0x3Fu << SdfViewsRateTagShift);
static const uint SdfViewsRateHalfBits = 16u;
static const uint SdfViewsRateHalfMask = ((1u << SdfViewsRateHalfBits) - 1u);

// The cause a half counts under: zero for none, else one for SdfViewsRateGathering up to SdfViewsRateCauses for
// SdfViewsRateView, the highest the half carries.
uint sdfViewsRateCause(uint half) {
    uint causes = ((half & SdfViewsRateCauseBits) >> 2u);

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
// (sdfViewsRateTurn), since the blocks have four classes.
static const uint SdfViewsRateInterval = 4u;
// The tiles about a tile whose preceding halves its licence reads, to each side. The reach is the glass shade's: it
// reads the lit image within SdfGlassFrostMaxPixels render pixels of where a glass pixel looks
// (frame/sdf-glass-tiles.hlsli), which this many tiles cover from any pixel of a tile.
static const uint SdfViewsRateReach = 3u;
// The render pixels before and after a shaded pixel whose occlusion and shadows its shading reads: the views filter
// averages them over the window from two before a pixel to one past it (sdfViewsFilterTaps). A held tile's pixels
// within that of a tile its neighbours know will shade take their lighting jobs for it (sdfViewsRateSurvey).
static const uint SdfViewsRateFilterBefore = 2u;
static const uint SdfViewsRateFilterAfter = 1u;

// Whether the surface pass surveys the view's tiles this frame: a temporal view whose pass binds the rate tiles
// (viewsRate.y, which the recorder sets for a pass that does), showing no debug view. It reads only the pass block and
// the view's mode, so it is uniform across a dispatch, and every pass of the view's frame that binds the tiles agrees.
bool sdfViewsRateSurveys(int viewMode) {
    return and(and((passGroup.viewsRate.y != 0u), (passGroup.temporal != 0u)),
        and((passGroup.debugMode == 0u), worldFinalShadingMode(viewMode)));
}
// Whether the survey decides which tiles hold this frame: a view that surveys whose quality lets a tile hold
// (viewsRate.x, SdfViewsRate.Interval), with a preceding render to read (viewsRate.zw, the output extent its history
// follows). Uniform across a dispatch, as sdfViewsRateSurveys is.
bool sdfViewsRateDecides(int viewMode) {
    return and(and(sdfViewsRateSurveys(viewMode), (passGroup.viewsRate.x == SdfViewsRateInterval)),
        and(and(all(passGroup.viewsRate.zw != 0u), (passGroup.historyFrames != 0u)), (passGroup.previousView[0].w != 0.0)));
}

// The tag a half carries when frame `frames` of the view decided it, never zero. A reader that finds another tag in the
// half of the preceding frame's parity knows that frame did not decide it.
uint sdfViewsRateTag(uint frames) {
    return ((((frames >> 1u) & 31u) + 1u) << SdfViewsRateTagShift);
}
uint sdfViewsRateHalfShift(uint frames) {
    return ((frames & 1u) * SdfViewsRateHalfBits);
}
// This frame's half of a tile's word.
uint sdfViewsRateHalfOf(uint word) {
    return ((word >> sdfViewsRateHalfShift(passGroup.historyFrames)) & SdfViewsRateHalfMask);
}
// The half of a tile's word the preceding frame decided, or every cause where that frame decided none: a tile nothing is
// known of licenses no tile. Only a frame that decides reads it, so the view has a preceding frame.
uint sdfViewsRatePrecedingOf(uint word) {
    uint frames = (passGroup.historyFrames - 1u);
    uint half = ((word >> sdfViewsRateHalfShift(frames)) & SdfViewsRateHalfMask);

    return (((half & SdfViewsRateTagBits) == sdfViewsRateTag(frames)) ? half : SdfViewsRateCauseBits);
}

// The tiles a side of a block of the turns, and how far the blocks shift.
static const uint SdfViewsRateBlock = 8u;
static const uint SdfViewsRateShift = (SdfViewsRateBlock / 2u);

// Whether a tile that may hold shades this frame, its turn. The tiles lie in blocks of SdfViewsRateBlock a side, a
// block's class is the parity of its place along each axis, and a frame shades one class, so a tile shades one frame in
// four. The class steps back one a jitter period, so over four periods every class meets every jitter phase once. A
// pixel on a block's rim, whose resolve reads a sample of a held tile, gathers nothing on its turn, so the blocks
// shift half a block every four periods, along one axis, the other and then both, and over sixteen periods every pixel
// has stood inside a block through every phase. At a period's end one class takes two frames running, so a tile's
// turns are five frames apart at the most while the blocks stand, and nine across a shift. A block and its shift are
// whole groups of every pass that reads the decision by tile (the surface pass's two tiles a side, the probe lookup's
// four), and a larger block has less rim to its area: the rim's pixels wait for a shift, and the held tiles about a
// block light a margin for it (sdfViewsRateSurvey).
bool sdfViewsRateTurn(uint2 tile) {
    uint period = (passGroup.historyFrames / max(passGroup.temporal, SDF_TEMPORAL_PERIOD));
    uint turn = ((passGroup.historyFrames - period) % SdfViewsRateInterval);
    uint shift = ((period / SdfViewsRateInterval) % 4u);
    uint2 block = (((tile + (uint2((shift % 2u), (shift / 2u)) * SdfViewsRateShift)) / SdfViewsRateBlock) % 2u);

    return all(block == uint2((turn % 2u), (turn / 2u)));
}

// The one decision: whether the tile at `tile` whose half this frame is `half` holds, so no pass shades its pixels this
// frame and the resolve shows their history. It holds while it is licensed, names no cause of its own this frame, and
// it is not its turn. A half no frame decided carries no licence.
bool sdfViewsRateHolds(uint half, uint2 tile) {
    return and(((half & (SdfViewsRateLicensed | SdfViewsRateCauseBits)) == SdfViewsRateLicensed), !sdfViewsRateTurn(tile));
}
// Whether the tiles about the tile at `tile` know from the preceding frame that it shades this frame: it is its turn, or
// it has no licence. The held tiles beside such a tile light the margin its filter reads (SdfViewsRateFilterBefore).
bool sdfViewsRateExpected(uint half, uint2 tile) {
    return or(((half & SdfViewsRateLicensed) == 0u), sdfViewsRateTurn(tile));
}
// Whether the tile shades this frame for a cause none of the tiles about it knew of: licensed, off its turn, and
// naming a cause of its own. The held tiles beside it lit no margin for it, so for this one frame its filter takes
// their pixels as missing and its pixels keep no phase of their windows (SdfShadeTileStarved).
bool sdfViewsRateStarved(uint half, uint2 tile) {
    return and(and(((half & SdfViewsRateLicensed) != 0u), ((half & SdfViewsRateCauseBits) != 0u)), !sdfViewsRateTurn(tile));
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

// A tile's decision: its bin in the low bits, then whether it holds this frame (SdfShadeTileHeld, the survey's decision,
// sdfViewsRateHolds: it is in no bin, so neither the filter nor views visits it, and the resolve shows its pixels'
// history), whether every pixel of it that hits shows a draw that has not moved since the preceding frame
// (SdfShadeTileUnmoved, which spares the resolve reading the draws), whether a program of it reads its pixels' edges
// (SdfShadeTileSearches), and whether it shades this frame without its held neighbours' margins (SdfShadeTileStarved,
// sdfViewsRateStarved). The classifier is its only writer.
static const uint SdfShadeTileHeld = 1u;
static const uint SdfShadeTileUnmoved = 2u;
static const uint SdfShadeTileSearches = 4u;
static const uint SdfShadeTileStarved = 8u;

uint sdfShadeTileDecision(uint bin, uint flags) {
    return (bin | (flags * SDF_SHADE_BINS));
}
uint sdfShadeTileBin(uint decision) { return (decision % SDF_SHADE_BINS); }
bool sdfShadeTileHeld(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileHeld) != 0u); }
bool sdfShadeTileUnmoved(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileUnmoved) != 0u); }
bool sdfShadeTileSearches(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileSearches) != 0u); }
bool sdfShadeTileStarved(uint decision) { return (((decision / SDF_SHADE_BINS) & SdfShadeTileStarved) != 0u); }

// The word of a tile in the rate tiles: one word a tile of the render extent, in the row order the shade bins count
// tiles in (sdfShadeTileOf), a view after another.
uint sdfViewsRateTileWord(uint viewIndex, uint tile) {
    return ((viewIndex * sdfShadeTileCount()) + tile);
}

#if defined(PUCK_SHADER_INTERFACE_SDF_WORLD)
// Whether any pass shades the tile at `tile` this frame, as a pass of the world's that follows the surface pass reads
// it from the rate tiles: a tile of the grid that does not hold. `surveys` and `decides` are sdfViewsRateSurveys and
// sdfViewsRateDecides: a view that decides nothing shades every tile of its grid, and one that does not survey binds
// no tiles to read.
bool sdfViewsRateTileShades(bool surveys, bool decides, uint viewIndex, int2 tile) {
    uint2 tiles = uint2(sdfShadeTilesAcross(), (sdfShadeTileCount() / sdfShadeTilesAcross()));
    bool inside = and(all(tile >= 0), all(uint2(tile) < tiles));
    bool holds = false;

    [branch] if (and(and(surveys, decides), inside)) {
        holds = sdfViewsRateHolds(sdfViewsRateHalfOf(sdfViewsRateTiles[sdfViewsRateTileWord(viewIndex, ((uint(tile.y) * tiles.x) + uint(tile.x)))]),
            uint2(tile));
    }
    return and(inside, !holds);
}
#endif

#endif
