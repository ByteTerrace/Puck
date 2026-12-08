// The deterministic hashes' noise: value, lattice and cellular noise.
#ifndef FIELD_SDF_NOISE_HLSLI
#define FIELD_SDF_NOISE_HLSLI
#include "../isa/sdf-isa.hlsli"
#include "sdf-hash.hlsli"
// 3D value noise on the integer lattice (KEEP IN SYNC with Puck.SignedDistance.SdfOp.NoiseDisplace and
// SdfProgram.NoiseDisplaceLipschitz): one integer-only sdfPcg3d per corner keyed on the two's-complement lattice cell
// xored with the seed streams (bit-identical across both DXC targets), quintic-smoothed trilinear blend (float
// mul/add, +-1 LSB), output in [-1, 1]. The quintic slope bound ((15/8) on the corner span of 2, axes combined
// Euclidean) is what the host bakes into the step clamp.
// A cell mask of all ones is the unbounded lattice and leaves every hashed bit as it is; one less than a power of two
// wraps the lattice to that period.
precise float sdfNoiseCorner3(int3 cell, uint3 seed, uint cellMask) {
    return ((float)sdfPcg3d((asuint(cell) & cellMask) ^ seed).x * SDF_INV_2POW32);
}
precise float sdfNoiseCorner3(int3 cell, uint3 seed) {
    return sdfNoiseCorner3(cell, seed, 0xFFFFFFFFu);
}
precise float sdfValueNoise3Cells(float3 q, uint3 seed, uint cellMask) {
    float3 cellFloor = floor(q);
    int3 cell = int3(cellFloor);
    float3 f = (q - cellFloor);
    float3 u = (((f * f) * f) * ((f * ((f * 6.0) - 15.0)) + 10.0));
    float c000 = sdfNoiseCorner3(cell, seed, cellMask);
    float c100 = sdfNoiseCorner3((cell + int3(1, 0, 0)), seed, cellMask);
    float c010 = sdfNoiseCorner3((cell + int3(0, 1, 0)), seed, cellMask);
    float c110 = sdfNoiseCorner3((cell + int3(1, 1, 0)), seed, cellMask);
    float c001 = sdfNoiseCorner3((cell + int3(0, 0, 1)), seed, cellMask);
    float c101 = sdfNoiseCorner3((cell + int3(1, 0, 1)), seed, cellMask);
    float c011 = sdfNoiseCorner3((cell + int3(0, 1, 1)), seed, cellMask);
    float c111 = sdfNoiseCorner3((cell + int3(1, 1, 1)), seed, cellMask);
    float x00 = lerp(c000, c100, u.x);
    float x10 = lerp(c010, c110, u.x);
    float x01 = lerp(c001, c101, u.x);
    float x11 = lerp(c011, c111, u.x);
    float y0 = lerp(x00, x10, u.y);
    float y1 = lerp(x01, x11, u.y);
    return ((lerp(y0, y1, u.z) * 2.0) - 1.0);
}
precise float sdfValueNoise3(float3 q, uint3 seed) {
    return sdfValueNoise3Cells(q, seed, 0xFFFFFFFFu);
}
// The octave sum of a relief (the fixed-point reader's is Pcg3dLatticeNoise.Fbm3): each octave reads the lattice at
// the next seed, its point scaled by the lacunarity and its amplitude by the gain. The builder bounds the octave count.
precise float sdfFbm3(float3 q, uint seed, uint octaves, float gain, float lacunarity) {
    float amplitude = 1.0;
    float sum = 0.0;
    for (uint octave = 0u; octave < SDF_MAX_NOISE_OCTAVES; octave++) {
        if (octave >= octaves) { break; }
        uint octaveSeed = (seed + octave);
        sum += (amplitude * sdfValueNoise3(q, uint3(octaveSeed, (octaveSeed * SDF_HASH_STREAM_A), (octaveSeed * SDF_HASH_STREAM_B))));
        q *= lacunarity;
        amplitude *= gain;
    }
    return sum;
}
// A seeded 3D value-noise sample over the same deterministic lattice (sdfValueNoise3), folding one uint seed into
// its three hash streams so two consumers sharing a lattice (a material's wear, a volume's advection) read different
// noise fields.
uint3 sdfLatticeSeeds(uint seed) {
    return uint3(seed, (seed ^ SDF_NOISE_SEED_STREAM_Y), (seed ^ SDF_NOISE_SEED_STREAM_Z));
}
precise float sdfLatticeNoise3(float3 q, uint seed) {
    return sdfValueNoise3(q, sdfLatticeSeeds(seed));
}
// The same lattice wrapped to SDF_NOISE_PERIOD_CELLS on every axis (a power of two): the noise a time-advected field
// reads, whose host-baked offset is reduced by that period (SdfVolume.NoisePeriodCells), so the field joins without a
// seam wherever the offset wraps.
precise float sdfPeriodicNoise3(float3 q, uint seed) {
    return sdfValueNoise3Cells(q, sdfLatticeSeeds(seed), (SDF_NOISE_PERIOD_CELLS - 1u));
}
// The two-dimensional periodic lattice the sky's cloud kind reads: one sdfPcg3d per corner, the seed in its third
// stream, quintic-smoothed bilinear blend, output in [0, 1].
precise float sdfPeriodicNoise2(float2 p, uint seed) {
    float2 cellFloor = floor(p);
    uint2 cell = (asuint(int2(cellFloor)) & (SDF_NOISE_PERIOD_CELLS - 1u));
    uint2 next = ((cell + 1u) & (SDF_NOISE_PERIOD_CELLS - 1u));
    float2 f = (p - cellFloor);
    float2 u = ((f * f * f) * ((f * ((f * 6.0) - 15.0)) + 10.0));
    float a = ((float)sdfPcg3d(uint3(cell.x, cell.y, seed)).x * SDF_INV_2POW32);
    float b = ((float)sdfPcg3d(uint3(next.x, cell.y, seed)).x * SDF_INV_2POW32);
    float c = ((float)sdfPcg3d(uint3(cell.x, next.y, seed)).x * SDF_INV_2POW32);
    float d = ((float)sdfPcg3d(uint3(next.x, next.y, seed)).x * SDF_INV_2POW32);

    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}
// A fractal sum of the two-dimensional periodic lattice (sdfPeriodicNoise2): `octaves` octaves of lacunarity 2 and gain
// one half, each on its own seed, normalized to [0, 1] by the amplitudes' sum. The whole-number lacunarity keeps every
// octave periodic in the base lattice's period, so a host-reduced offset never shows a seam. Each octave hashes its
// four corners, which the caller counts.
precise float sdfPeriodicFbm2(float2 p, uint seed, uint octaves) {
    float value = 0.0;
    float amplitude = 0.5;
    float total = 0.0;

    [loop]
    for (uint octave = 0u; octave < SDF_MAX_NOISE_OCTAVES; octave++) {
        if (octave >= octaves) { break; }
        value += (amplitude * sdfPeriodicNoise2(p, (seed + octave)));
        total += amplitude;
        p = ((p * 2.0) + 17.0);
        amplitude *= 0.5;
    }

    return (value / max(total, 1.0e-6));
}
// The three-dimensional twin: `octaves` octaves of the periodic 3D lattice (sdfPeriodicNoise3, in [-1, 1]) remapped to
// [0, 1], lacunarity 2 and a gain the caller names. Each octave hashes its eight corners, which the caller counts.
precise float sdfPeriodicFbm3(float3 q, uint seed, uint octaves, float gain) {
    float value = 0.0;
    float amplitude = 0.5;
    float total = 0.0;

    [loop]
    for (uint octave = 0u; octave < SDF_MAX_NOISE_OCTAVES; octave++) {
        if (octave >= octaves) { break; }
        value += (amplitude * ((0.5 * sdfPeriodicNoise3(q, (seed + octave))) + 0.5));
        total += amplitude;
        q = ((q * 2.0) + 17.0);
        amplitude *= gain;
    }

    return (value / max(total, 1.0e-6));
}
// The nearest two features of the exact 27-cell Worley lattice: their squared distances and offsets, the nearest
// feature's cell hash and its cell's offset from q's. The one search behind the field's cellular relief
// (sdfCellDistanceGrad) and the shade program's `cells` (sdfShadeCells) and `cellBorder` (sdfShadeCellBorder, through
// sdfCellBorderFrom).
// KEEP IN SYNC with SdfFieldEvaluator.Cells.cs: PCG streams, top 16 bits, and z/y/x visit order.
void sdfCellNearest(float3 q, uint seed, float randomness, out float first, out float second, out float3 firstDelta, out float3 secondDelta, out uint firstHash, out int3 firstCell) {
    float3 cellFloor = floor(q);
    int3 cell = int3(cellFloor);
    float3 f = q - cellFloor;
    first = 1.0e20; second = 1.0e20;
    firstDelta = 0.0; secondDelta = 0.0;
    firstHash = 0u;
    firstCell = int3(0, 0, 0);
    // One loop over the cells in z/y/x order, x fastest: a shader JIT's work grows with loop nesting
    // (docs/upstream/warp-jit-quadratic.md).
    [loop] for (uint visit = 0u; visit < 27u; visit++) {
        int3 offset = (int3(int(visit % 3u), int((visit / 3u) % 3u), int(visit / 9u)) - 1);
        uint3 hash = sdfPcg3d(asuint(cell + offset) ^ uint3(seed, seed ^ SDF_NOISE_SEED_STREAM_Y, seed ^ SDF_NOISE_SEED_STREAM_Z));
        float3 feature = 0.5 + randomness * (float3(hash >> 16u) * (1.0 / 65536.0) - 0.5);
        float3 delta = f - (float3(offset) + feature);
        float squared = dot(delta, delta);
        if (squared < first) {
            second = first; secondDelta = firstDelta;
            first = squared; firstDelta = delta; firstHash = hash.x; firstCell = offset;
        } else if (squared < second) {
            second = squared; secondDelta = delta;
        }
    }
}
// The distance from q to the nearest feature's cell border, and its gradient (Quilez's two-pass Voronoi border distance,
// in 3D): the least distance to the bisector plane between that feature and another, (|δk|² − |δ1|²)/(2|δk − δ1|) along
// δk − δ1, over the 5x5x5 cells about the nearest feature's cell. first is the nearest feature's squared distance and
// firstDelta its offset, as sdfCellNearest gives them. A cell whose feature box lies at least |δ1| + 2·border from q is
// skipped: none of its features can bring a nearer plane, whose distance is at least (|δk| − |δ1|)/2. Exact up to
// SdfCellDisplacement.MaxBorderRandomness; at a randomness of one (the shade program's cells, whose nearest feature the
// 27 cells can already miss) a feature past the 125 cells can rarely bound the cell nearer.
// KEEP IN SYNC with SdfFieldEvaluator.Cells.cs (CellBorder): the 5x5x5 cells in z/y/x order and the cell skip.
precise float sdfCellBorderFrom(float3 q, uint seed, float randomness, float first, float3 firstDelta, int3 firstCell, out float3 gradient) {
    float3 cellFloor = floor(q);
    int3 cell = int3(cellFloor);
    float3 f = q - cellFloor;
    float nearest = sqrt(first);
    float spread = 0.5 * abs(randomness);
    float border = 1.0e20;
    gradient = 0.0;
    // One loop over the cells in z/y/x order, x fastest, as sdfCellNearest's.
    [loop] for (uint visit = 0u; visit < 125u; visit++) {
        int3 offset = firstCell + (int3(int(visit % 5u), int((visit / 5u) % 5u), int(visit / 25u)) - 2);
        // The nearest feature's own cell, which bounds nothing, is known by its cell. A zero separation from its
        // recomputed offset cannot name it: sdfCellNearest is not precise, a compiler may round its feature differently
        // from this loop's, and a feature a rounding apart from itself bounds the cell at an arbitrary plane.
        if (all(offset == firstCell)) { continue; }
        float3 reach = max(abs(f - (float3(offset) + 0.5)) - spread, 0.0);
        if (((length(reach) - nearest) * 0.5) >= border) { continue; }
        uint3 hash = sdfPcg3d(asuint(cell + offset) ^ uint3(seed, seed ^ SDF_NOISE_SEED_STREAM_Y, seed ^ SDF_NOISE_SEED_STREAM_Z));
        float3 feature = 0.5 + randomness * (float3(hash >> 16u) * (1.0 / 65536.0) - 0.5);
        float3 delta = f - (float3(offset) + feature);
        float3 apart = delta - firstDelta;
        float separation = dot(apart, apart);
        float inverse = rsqrt(separation);
        float distance = 0.5 * (dot(delta, delta) - first) * inverse;
        if (distance < border) { border = distance; gradient = apart * inverse; }
    }
    return border;
}
// The cellular field within SdfCellDisplacement's mode-specific randomness bounds: the exact 27-cell Worley lattice, and
// for the border distance the 125 cells about the nearest feature's.
precise float sdfCellDistanceGrad(float3 q, uint seed, uint mode, float randomness, out float3 gradient) {
    float first, second;
    float3 firstDelta, secondDelta;
    uint firstHash;
    int3 firstCell;
    sdfCellNearest(q, seed, randomness, first, second, firstDelta, secondDelta, firstHash, firstCell);
    if (mode == SDF_CELL_MODE_BORDER) { return sdfCellBorderFrom(q, seed, randomness, first, firstDelta, firstCell, gradient); }
    first = sqrt(first); second = sqrt(second);
    gradient = first > 1.0e-12 ? firstDelta / first : 0.0;
    if (mode == SDF_CELL_MODE_F1) return first;
    gradient = (second > 1.0e-12 ? secondDelta / second : 0.0) - gradient;
    return second - first;
}
// One point's nearest-feature search at a randomness of one, which every shade cell op reads: `cells`, `cellsGradient`,
// `cellBorder` and `cellBorderGradient` of one point and seed share one search (SdfShadeHlsl's cell searches), so a
// program reading a pattern's value, gradient and id pays for the 27 cells once.
struct SdfCellSearch {
    float first;
    float second;
    float3 firstDelta;
    float3 secondDelta;
    uint firstHash;
    int3 firstCell;
};
SdfCellSearch sdfShadeCellSearch(float3 q, uint seed) {
    SdfCellSearch search;
    sdfCellNearest(q, seed, 1.0, search.first, search.second, search.firstDelta, search.secondDelta, search.firstHash, search.firstCell);
    return search;
}
// A shade program's `cells(point, seed)`: the cellular pattern at `point` (one cell per unit) as [F1, F2 - F1, id],
// where F1 is the distance to the nearest feature, F2 - F1 falls to 0 on the borders between cells, and id is the
// nearest cell's hash in [0, 1), the same for every point of that cell.
precise float3 sdfShadeCellsOf(SdfCellSearch search) {
    float first = sqrt(search.first);
    float second = sqrt(search.second);
    return float3(first, second - first, float(search.firstHash >> 8u) * (1.0 / 16777216.0));
}
// A shade program's `cellsGradient`, which the gradient of a height reading `cells` writes: channel 0 is
// [F1, its gradient], channel 1 [F2 - F1, its gradient], as sdfCellDistanceGrad derives them from the search.
precise float4 sdfShadeCellsGradientOf(SdfCellSearch search, uint channel) {
    float first = sqrt(search.first);
    float3 gradient = first > 1.0e-12 ? search.firstDelta / first : 0.0;
    if (channel == 0u) { return float4(first, gradient); }
    float second = sqrt(search.second);
    gradient = (second > 1.0e-12 ? search.secondDelta / second : 0.0) - gradient;
    return float4(second - first, gradient);
}
// A shade program's `cellBorderGradient`, which the gradient of a height reading `cellBorder` writes: [the distance from
// `point` to the border of its cell, its gradient], over the cells about the search's nearest feature.
precise float4 sdfShadeCellBorderGradientOf(float3 q, uint seed, SdfCellSearch search) {
    float3 gradient;
    float value = sdfCellBorderFrom(q, seed, 1.0, search.first, search.firstDelta, search.firstCell, gradient);
    return float4(value, gradient);
}
// A shade program's `cellBorder(point, seed)`: over the same cells as `cells`, the distance from `point` to the border of
// its cell, which unlike F2 - F1 is a true distance, so a band of it is one width along every border.
precise float sdfShadeCellBorderOf(float3 q, uint seed, SdfCellSearch search) {
    return sdfShadeCellBorderGradientOf(q, seed, search).x;
}
// The cell ops of one point alone, each with a search of its own: the interpreter's, which evaluates one op at a time.
float3 sdfShadeCells(float3 q, uint seed) { return sdfShadeCellsOf(sdfShadeCellSearch(q, seed)); }
float sdfShadeCellBorder(float3 q, uint seed) { return sdfShadeCellBorderOf(q, seed, sdfShadeCellSearch(q, seed)); }
float4 sdfShadeCellsGradient(float3 q, uint seed, uint channel) { return sdfShadeCellsGradientOf(sdfShadeCellSearch(q, seed), channel); }
float4 sdfShadeCellBorderGradient(float3 q, uint seed) { return sdfShadeCellBorderGradientOf(q, seed, sdfShadeCellSearch(q, seed)); }
// The cellular field alone, for a reader that takes no gradient (the fixed-point reader's is SdfFieldEvaluator.SampleCells).
precise float sdfCellDistance(float3 q, uint seed, uint mode, float randomness) {
    float3 gradient;
    return sdfCellDistanceGrad(q, seed, mode, randomness, gradient);
}
// === 3D primitives ===================================================================================================
// Exact signed-distance fields unless a comment says otherwise. Derived per-shape constants (a reciprocal, a sqrt, a
// normalization) are HOST-BAKED into the spare Data0/Data1 lanes by SdfProgramBuilder: shapes evaluate millions of
// times per frame while programs build once, and a shared multiply keeps both DXC targets on the identical operation
// (a varying-numerator divide contracted differently is a cross-backend fuzz-signature risk).

// The value-noise lattice (sdfValueNoise3Cells' corners and quintic blend) with its analytic gradient: (value in
// [-1, 1], its derivative along each lattice axis).
float4 sdfValueNoise3Gradient(float3 q, uint3 seeds) {
    float3 cellFloor = floor(q);
    int3 cell = int3(cellFloor);
    float3 f = (q - cellFloor);
    float3 u = (((f * f) * f) * ((f * ((f * 6.0) - 15.0)) + 10.0));
    float3 du = (((30.0 * f) * f) * ((f * (f - 2.0)) + 1.0));
    float c000 = sdfNoiseCorner3(cell, seeds);
    float c100 = sdfNoiseCorner3((cell + int3(1, 0, 0)), seeds);
    float c010 = sdfNoiseCorner3((cell + int3(0, 1, 0)), seeds);
    float c110 = sdfNoiseCorner3((cell + int3(1, 1, 0)), seeds);
    float c001 = sdfNoiseCorner3((cell + int3(0, 0, 1)), seeds);
    float c101 = sdfNoiseCorner3((cell + int3(1, 0, 1)), seeds);
    float c011 = sdfNoiseCorner3((cell + int3(0, 1, 1)), seeds);
    float c111 = sdfNoiseCorner3((cell + int3(1, 1, 1)), seeds);
    float k1 = (c100 - c000);
    float k2 = (c010 - c000);
    float k3 = (c001 - c000);
    float k4 = (((c110 - c010) - c100) + c000);
    float k5 = (((c101 - c001) - c100) + c000);
    float k6 = (((c011 - c001) - c010) + c000);
    float k7 = (((((((c111 - c011) - c101) - c110) + c100) + c010) + c001) - c000);
    float value = (((c000 + (k1 * u.x)) + (k2 * u.y)) + (k3 * u.z)) + (((k4 * u.x) * u.y) + ((k5 * u.x) * u.z)) + (((k6 * u.y) * u.z) + (((k7 * u.x) * u.y) * u.z));
    float3 gradient = (du * float3(
        (((k1 + (k4 * u.y)) + (k5 * u.z)) + ((k7 * u.y) * u.z)),
        (((k2 + (k4 * u.x)) + (k6 * u.z)) + ((k7 * u.x) * u.z)),
        (((k3 + (k5 * u.x)) + (k6 * u.y)) + ((k7 * u.x) * u.y))));
    return (float4(value, gradient) * 2.0) - float4(1.0, 0.0, 0.0, 0.0);
}
// The value-noise lattice the weathering reads (sdfLatticeNoise3) with its analytic gradient.
precise float4 sdfLatticeNoiseGradient3(float3 q, uint seed) {
    return sdfValueNoise3Gradient(q, sdfLatticeSeeds(seed));
}
#endif