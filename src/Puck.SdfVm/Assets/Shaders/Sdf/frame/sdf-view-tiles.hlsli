// A temporal view's 8x8 render tiles and the one survey of them (SdfWorldPackage.WithRate): the grid the shade bins sort
// tiles over, and the word a tile the surface pass writes into the rate tiles as it writes the tile's records
// (sdfViewsRateTiles, passes/sdf-views-rate.hlsli), which later passes of the frame read rather than surveying the
// records again. The bins pass decides the rate and carries the survey into the bin word. The resolve takes the motion of its
// samples from it (passes/sdf-resolve.comp.hlsl).
//
// A survey word's bits:
// - SdfViewsRateSurface: every pixel of the tile hits and shows its anchor's (its first pixel's) identity and material,
//   faces within the probe lookup's tolerance of the anchor's normal and lies on its tangent plane within a pixel
//   footprint;
// - SdfViewsRateStill: besides, the anchor's draw has not moved, its material is no screen and carries no narrow
//   specular lobe, and every pixel reprojects onto a receiver the preceding resolve marked smooth along both axes;
// - SdfViewsRateUnmoved: the anchor hit a draw that has not moved since the preceding frame (sdfMeshDrawUnmoved). With
//   SdfViewsRateSurface it says every pixel of the tile shows that one unmoved draw, so a sample there stands where it
//   stood; without it, it says nothing.
// A word is written only on a frame whose view decides (sdfViewsRateDecides), and a reader reads it only on such a frame:
// the condition reads the pass block alone, which every pass of one view's frame writes from the one frame writer and
// the one temporal history (SdfWorldPasses.TemporalOf), so the writer and its readers agree on it.
#ifndef FRAME_SDF_VIEW_TILES_HLSLI
#define FRAME_SDF_VIEW_TILES_HLSLI
#include "sdf-debug-modes.hlsli"

static const uint SdfViewsRateSurface = 1u;
static const uint SdfViewsRateStill = 2u;
static const uint SdfViewsRateUnmoved = 4u;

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

// Whether the view surveys its tiles this frame: a temporal view whose quality asks for a coarser rate
// (viewsRate.x, SdfViewsRate.MaxRate) and whose fragment binds the rate tiles (viewsRate.zw, the output extent, zero
// where the fragment binds none), with a preceding render to read and no debug view. It reads only the pass block and
// the view's mode, so it is uniform across a dispatch, and every pass of the view's frame agrees on it.
bool sdfViewsRateDecides(int viewMode) {
    return and(and(and((passGroup.viewsRate.x == 2u), all(passGroup.viewsRate.zw != 0u)),
            and((passGroup.temporal != 0u), (passGroup.historyFrames != 0u))),
        and(and((passGroup.previousView[0].w != 0.0), (passGroup.debugMode == 0u)), worldFinalShadingMode(viewMode)));
}

uint sdfShadeViewWords() {
    return (SDF_SHADE_TILE_HEADER_WORDS + ((((SDF_SHADE_TILE_PLANES + SDF_SHADE_TILE_CLUSTER_WORDS) + SDF_SHADE_TILE_SHARE_WORDS) + SDF_SHADE_OWNER_ENTRIES) * sdfShadeTileCount()));
}
uint sdfShadeBinsBase(uint viewIndex) {
    return (viewIndex * sdfShadeViewWords());
}
// The word holding a tile's bin, which the classifier writes and the scatter reads.
uint sdfShadeTileBinWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + sdfShadeTileCount()) + tile);
}
bool sdfViewsReuseHistory() { return and(passGroup.viewsRate.x == 2u, passGroup.viewsRate.y != 0u); }

// The pixel a quarter bin's group shades for 2x2 cell `cell` (in row order, four a row) of the tile whose first pixel is
// `tileOrigin`: the jitter's phase rotates it through the cell. The filter, views and resolve all name it here.
uint2 sdfShadeQuarterSample(uint2 tileOrigin, uint cell) {
    // Step back one offset per period. Every offset meets every jitter phase over four periods.
    // At a boundary one offset repeats, so the longest interval is five renders.
    uint frame = passGroup.historyFrames;
    uint phase = (frame - (sdfViewsReuseHistory() ? frame / SDF_TEMPORAL_PERIOD : 0u)) % 4u;

    return ((tileOrigin + (2u * uint2((cell % 4u), (cell / 4u)))) + uint2((phase % 2u), (phase / 2u)));
}
// The bin occupies the low two bits, then three survey bits, the four-bit verdict and the edge demand.
// The classifier is the only writer. The scatter, filter and resolve all read this same decision.
uint sdfShadeTileDecision(uint bin, uint survey, uint verdict, uint edges) {
    return bin | (((survey & 7u) | (verdict << 3u) | (edges << 7u)) * SDF_SHADE_BINS);
}
uint sdfShadeTileBin(uint decision) { return decision % SDF_SHADE_BINS; }
uint sdfShadeTileSurvey(uint decision) { return (decision / SDF_SHADE_BINS) & 7u; }
uint sdfShadeTileVerdict(uint decision) { return ((decision / SDF_SHADE_BINS) >> 3u) & 15u; }
bool sdfShadeTileSearches(uint decision) { return ((decision / SDF_SHADE_BINS) & 128u) != 0u; }

// The word of a tile's survey in the rate tiles: one word a tile of the render extent, in the row order the shade bins
// count tiles in (sdfShadeTileOf), a view after another.
uint sdfViewsRateTileWord(uint viewIndex, uint tile) {
    return ((viewIndex * sdfShadeTileCount()) + tile);
}

#endif
