// The frame's ground window (SdfGroundLattice), read from the frame's sampled table (SdfFrameSampled's ground layout):
// the height of the highest surface over every column of a rectangle of world columns, a row at a time from the north,
// west first. A column no surface stands in holds SDF_GROUND_NONE, which is below every surface, and a point outside
// the window reads the same, so a frame that carries no window finds nothing over any point.
// Requires sdfFrameSampled from the including interface.
#ifndef SDF_GROUND_LATTICE_HLSLI
#define SDF_GROUND_LATTICE_HLSLI
#include "../isa/sdf-render.hlsli"

// A ground window's frame: the word its heights start at (zero for no window), its west and north edges, its column
// edge, its columns east and south, and the height of its highest surface.
struct SdfGroundWindow {
    uint heights;
    float2 origin;
    float cell;
    uint2 size;
    float highest;
};

// The frame's ground window, with `heights` zero when the frame carries none.
SdfGroundWindow sdfGroundWindowLoad() {
    SdfGroundWindow window;
    uint words;
    uint stride;

    window.heights = 0u;
    window.origin = float2(0.0, 0.0);
    window.cell = 1.0;
    window.size = uint2(0u, 0u);
    window.highest = SDF_GROUND_NONE;
    sdfFrameSampled.GetDimensions(words, stride);
    if (words < SDF_FRAME_SAMPLED_TABLE_HEADER_WORDS) { return window; }

    uint base = sdfFrameSampled[SDF_FRAME_SAMPLED_GROUND_BASE_WORD];

    if ((base == 0u) || (base > words) || ((words - base) < SDF_GROUND_HEADER_WORDS)) { return window; }

    uint2 size = uint2(sdfFrameSampled[base + SDF_GROUND_COLUMNS_WORD], sdfFrameSampled[base + SDF_GROUND_ROWS_WORD]);
    float cell = asfloat(sdfFrameSampled[base + SDF_GROUND_CELL_WORD]);

    if (!(cell > 0.0) || (size.x == 0u) || (size.y == 0u) || (((words - base) - SDF_GROUND_HEADER_WORDS) / size.x) < size.y) { return window; }
    window.heights = (base + SDF_GROUND_HEADER_WORDS);
    window.origin = float2(asfloat(sdfFrameSampled[base + SDF_GROUND_MIN_X_WORD]), asfloat(sdfFrameSampled[base + SDF_GROUND_MIN_Z_WORD]));
    window.cell = cell;
    window.size = size;
    window.highest = asfloat(sdfFrameSampled[base + SDF_GROUND_HIGHEST_WORD]);
    return window;
}
// The height of the highest surface over the column at world (x, z): SDF_GROUND_NONE outside the window or where no
// surface stands.
float sdfGroundHeight(SdfGroundWindow window, float2 at) {
    float2 column = floor((at - window.origin) / window.cell);

    if ((window.heights == 0u) || any(column < 0.0) || any(column >= float2(window.size))) { return SDF_GROUND_NONE; }
    return asfloat(sdfFrameSampled[window.heights + ((uint(column.y) * window.size.x) + uint(column.x))]);
}
// How far the highest surface over a surface point stands above it, in metres: zero where nothing stands over the
// point, which is how the top of that surface itself reads.
// - The four columns about the point are blended, each by how far its surface stands above the point (never below
//   zero), so the answer rises across one column at the edge of a cover.
// - The point is read a column out along its normal's horizontal part, so an upright face reads the open air it faces
//   rather than its own wall's top, and reads covered only under an overhang wider than a column and a half.
// A column with no surface, or outside the window, stands over nothing.
float sdfGroundOverhead(SdfGroundWindow window, float3 position, float3 normal) {
    if (window.heights == 0u) { return 0.0; }

    float2 at = ((((position.xz + (normal.xz * window.cell)) - window.origin) / window.cell) - 0.5);
    float2 corner = floor(at);
    float2 share = (at - corner);
    float2 centre = (window.origin + ((corner + 0.5) * window.cell));
    float c00 = max((sdfGroundHeight(window, centre) - position.y), 0.0);
    float c10 = max((sdfGroundHeight(window, (centre + float2(window.cell, 0.0))) - position.y), 0.0);
    float c01 = max((sdfGroundHeight(window, (centre + float2(0.0, window.cell))) - position.y), 0.0);
    float c11 = max((sdfGroundHeight(window, (centre + float2(window.cell, window.cell))) - position.y), 0.0);

    return lerp(lerp(c00, c10, share.x), lerp(c01, c11, share.x), share.y);
}
#endif
