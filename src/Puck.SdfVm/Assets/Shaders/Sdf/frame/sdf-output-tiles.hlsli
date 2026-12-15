// The output grid is shared by the surface survey, resolve, its glass overlay and composition.
#ifndef FRAME_SDF_OUTPUT_TILES_HLSLI
#define FRAME_SDF_OUTPUT_TILES_HLSLI

static const uint SdfOutputTileEdge = 8u;
static const uint SdfOutputGlass = 1u;
static const uint SdfOutputOpaque = 2u;
static const uint SdfOutputPureSky = 4u;
static const uint SdfOutputStationary = 8u;
static const uint SdfOutputDeferred = 16u;

uint2 sdfOutputTileGrid(uint2 extent) {
    return ((extent + (SdfOutputTileEdge - 1u)) / SdfOutputTileEdge);
}
uint sdfOutputTileIndex(uint2 tile, uint2 extent) {
    return ((tile.y * sdfOutputTileGrid(extent).x) + tile.x);
}

// Each render pixel reads one output history mark per frame. At reduced resolution the
// centre alone always skips the same marks (seven of sixteen at 75%). For a stationary
// view, divide each axis into enough parts that adjacent samples project at most one
// output pixel apart. Visiting the Cartesian product reaches every mark, including at
// the rim of a tile. A moving view keeps its centre until it reprojects its world point.
uint2 sdfOutputSurveyPixel(uint2 pixel, uint2 render, uint2 extent, uint frame, bool stands) {
    float2 offset = 0.5;

    [branch] if (stands && any(extent > render)) {
        uint2 parts = (extent + render - 1u) / render;
        uint2 turn = uint2(frame, frame / parts.x) % parts;

        offset = (float2(turn) + 0.5) / float2(parts);
    }
    return min(uint2(((float2(pixel) + offset) * float2(extent)) / float2(render)), extent - 1u);
}
#endif
