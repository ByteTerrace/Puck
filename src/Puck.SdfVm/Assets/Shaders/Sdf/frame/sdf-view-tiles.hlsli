// A temporal view's 8x8 render tiles and the one survey of them (SdfWorldPackage.WithRate): the grid the shade bins sort
// tiles over, and the word a tile the surface pass writes into the rate tiles as it writes the tile's records
// (sdfViewsRateTiles, passes/sdf-views-rate.hlsli), which later passes of the frame read rather than surveying the
// records again. The views filter decides each tile's shading rate from it; the resolve takes the motion of a tile's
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
// Set alongside SdfViewsRateSurface | SdfViewsRateUnmoved when the anchor's material is not a screen and carries no
// narrow specular lobe; kept even when pixels fail smooth reprojection so resolve can skip contrast checks on glossy tiles.
static const uint SdfViewsRateNoGlint = 8u;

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

// The word of a tile's survey in the rate tiles: one word a tile of the render extent, in the row order the shade bins
// count tiles in (sdfShadeTileOf), a view after another.
uint sdfViewsRateTileWord(uint viewIndex, uint tile) {
    return ((viewIndex * sdfShadeTileCount()) + tile);
}

#endif
