// The output grid is shared by resolve, its glass overlay and composition.
#ifndef FRAME_SDF_OUTPUT_TILES_HLSLI
#define FRAME_SDF_OUTPUT_TILES_HLSLI

static const uint SdfOutputTileEdge = 8u;
static const uint SdfOutputGlass = 1u;

uint2 sdfOutputTileGrid(uint2 extent) {
    return ((extent + (SdfOutputTileEdge - 1u)) / SdfOutputTileEdge);
}
uint sdfOutputTileIndex(uint2 tile, uint2 extent) {
    return ((tile.y * sdfOutputTileGrid(extent).x) + tile.x);
}
#endif
