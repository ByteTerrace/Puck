// The mesh depth pyramid the surface pass's occlusion reads (SdfWorldPackage.MeshPyramid), written by the pyramid pass
// (passes/sdf-mesh-pyramid.comp.hlsl): the first four reductions of the mesh visibility target. A texel of level
// k stands for its 2^k block by one actual pixel of it, its representative, whose ray parameter and coordinate it holds,
// so a tap that reads it rebuilds that pixel's surface point exactly, as a level-zero tap does. A block's representative
// is the representative of one of its children, chosen on a rotated grid (sdfMeshPyramidChild) so the chosen pixels do not
// line up across blocks, and turned each frame with the occlusion's pattern step, so the frames a view averages read
// every child of a block in turn as a level-zero tap would. Each level lies in 8x8 tiles, Morton ordered within a tile, so the taps a warp sends into a coarse
// level share cache sectors. A texel is two words: the ray parameter's bits, zero where no mesh covers the pixel, then the
// pixel's x and y as 16-bit halves. A level the buffer cannot hold whole is absent (sdfMeshPyramidLayout).
#ifndef FRAME_SDF_MESH_PYRAMID_HLSLI
#define FRAME_SDF_MESH_PYRAMID_HLSLI

// The child chosen here and the surface samples that consume it must recur at
// the same jitter, even when the period is not a multiple of the pattern length.
// A view with temporal reconstruction off stays at the first sample.
uint sdfMeshSamplePhase(uint historyFrames, uint period) {
    return historyFrames % max(period, 1u);
}
// A stride of five visits every lane once. It is one modulo four for a 2x2 cell,
// and covers all four rows even when a 4x4 cell gets only eight temporal phases.
uint sdfMeshCellTurn(uint historyFrames, uint period, uint subpixels) {
    return (sdfMeshSamplePhase(historyFrames, period) * 5u) & (subpixels - 1u);
}
#include "Shared/component.hlsli"

// A level's extent: the view's extent halved per level, rounded up.
uint2 sdfMeshPyramidExtent(uint2 dims, uint level) {
    return ((dims + ((1u << level) - 1u)) >> level);
}
// The capacity check already visits every level. Keep each level's first word
// and tile pitch so neither the writer nor an AO tap has to sum smaller levels.
struct SdfMeshPyramidLayout {
    uint levels;
    uint4 first;
    uint4 pitch;
};
SdfMeshPyramidLayout sdfMeshPyramidLayout(uint2 dims, uint words) {
    SdfMeshPyramidLayout layout = (SdfMeshPyramidLayout)0;
    uint used = 0u;

    [unroll]
    for (uint level = 1u; level <= 4u; level++) {
        uint2 tiles = (sdfMeshPyramidExtent(dims, level) + 7u) >> 3u;
        layout.first = uint4(layout.first.yzw, used);
        layout.pitch = uint4(layout.pitch.yzw, tiles.x);
        used += tiles.x * tiles.y * 128u;
        if (used <= words) { layout.levels = level; }
    }
    return layout;
}
// The child a block of `level` takes its representative from, inside the child level's extent, at a frame's pattern step.
uint2 sdfMeshPyramidChild(uint2 parent, uint2 childExtent, uint level, uint step) {
    uint turn = ((step + level) & 3u);

    return min(uint2(((parent.x << 1u) + (((parent.y & 1u) ^ 1u) ^ (turn & 1u))), ((parent.y << 1u) + (((parent.x & 1u) ^ 1u) ^ (turn >> 1u)))), (childExtent - 1u));
}
// The first word of a level's texel.
uint sdfMeshPyramidWord(SdfMeshPyramidLayout layout, uint level, uint2 texel) {
    uint base = puckComponent(layout.first, level - 1u);
    uint tilesX = puckComponent(layout.pitch, level - 1u);
    uint2 local = (texel & 7u);
    uint morton = (((local.x & 1u) | ((local.x & 2u) << 1u) | ((local.x & 4u) << 2u)) |
        (((local.y & 1u) << 1u) | ((local.y & 2u) << 2u) | ((local.y & 4u) << 3u)));

    return (base + (((((texel.y >> 3u) * tilesX) + (texel.x >> 3u)) * 64u) + morton) * 2u);
}

#endif
