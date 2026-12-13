// The integer cell keys the folds stride materials and hash by, and SDF_OP_CELL_JITTER's per-cell transform: the hashed
// offset and tumble its formula (Puck.SignedDistance's SdfFieldFormulas.CellJitterPoint) reads as primitives, and the
// hash its material variant reads. KEEP IN SYNC with SdfCellJitterMath, the fixed-point reader's statement of the same
// hashes. Every hash is integer-only (canonical PCG3D on the two's-complement cell index xored with the seed), so a
// cell's offset, turn and variant are chosen alike on both readers and both DXC targets; only the uint-to-float
// conversions and the tumble's trigonometry round. SDF_PI and SDF_TAU come from sdf-program.hlsli, which the
// interpreter declares first (sdf-vm.hlsli).
#ifndef FIELD_SDF_CELLS_HLSLI
#define FIELD_SDF_CELLS_HLSLI
#include "../isa/sdf-isa.hlsli"
#include "sdf-hash.hlsli"

uint3 sdfIntegerCellKey(float3 cell) {
    // The float's integer value reduced to the low 32 bits, even outside the signed int carrier's range.
    precise float3 magnitude = abs(cell);
    precise float3 low = magnitude - floor(magnitude * SDF_INV_2POW32) * 4294967296.0;
    uint3 bits = (uint3)low;
    return select(cell < 0.0, 0u - bits, bits);
}
// The three hash streams one seed lane keys a jittered cell's hashes with.
uint3 sdfCellJitterSeeds(uint seed) {
    return uint3(seed, (seed * SDF_HASH_STREAM_A), (seed * SDF_HASH_STREAM_B));
}
// A cell's position offset, (r0 - 0.5) * amount, with r0 shaped by the Blend lane's noise flavor (KEEP IN SYNC with
// Puck.SignedDistance.SdfNoiseFlavor). Every flavor stays in [0, 1] per axis, CLOSED at 1 because (float)0xFFFFFFFFu
// rounds up to 2^32, so the offset holds within +-amount/2 per axis (White's bound) and the AnalyzeLipschitz reach term
// holds for all three.
float3 sdfCellJitterOffset(float3 cell, uint seed, uint flavor, float amount) {
    uint3 cellKey = sdfIntegerCellKey(cell);
    uint3 seeds = sdfCellJitterSeeds(seed);
    uint3 key = (cellKey ^ seeds);
    float3 r0;
    if (flavor == SDF_NOISE_BLUE) {
        // The R3 low-discrepancy lattice: alpha_i = round(2^32 / phi3^i) for phi3 = 1.2207440846057596 (the real root of
        // x^4 = x + 1), as a fixed-point rank-1 lattice on the integer cell index. The uint mul-add wraps mod 2^32 = the
        // fractional part, so it is BIT-IDENTICAL across DXC's SPIR-V and DXIL (a float frac would diverge). The three
        // alphas are ROTATED across the axes so the offset components decorrelate. "Blue-ish" low-discrepancy
        // (de-clumped), NOT true isotropic blue noise. The seed folds in ADDITIVELY (a lattice translation preserves
        // low-discrepancy, unlike an xor), so the field varies with seed AND a non-zero seed breaks the circulant's
        // (1,1,1) main-diagonal degeneracy.
        uint3 uc = (cellKey + seeds);
        uint bx = ((uc.x * SDF_R3_ALPHA1) + (uc.y * SDF_R3_ALPHA2) + (uc.z * SDF_R3_ALPHA3));
        uint by = ((uc.x * SDF_R3_ALPHA2) + (uc.y * SDF_R3_ALPHA3) + (uc.z * SDF_R3_ALPHA1));
        uint bz = ((uc.x * SDF_R3_ALPHA3) + (uc.y * SDF_R3_ALPHA1) + (uc.z * SDF_R3_ALPHA2));
        r0 = (float3(bx, by, bz) * SDF_INV_2POW32);
    } else if (flavor == SDF_NOISE_GAUSSIAN) {
        // Central-limit: the mean of 3 decorrelated hashed uniforms per axis, a Bates(3) distribution: bell-SHAPED and
        // clustered toward the cell centre, not a true Gaussian (its compact support is what keeps the +-amount/2
        // bound). FLOAT-averaged, not uint-summed, to avoid 32-bit overflow.
        uint3 h0 = sdfPcg3d(key);
        uint3 g1 = sdfPcg3d(key ^ SDF_HASH_STREAM_A);
        uint3 g2 = sdfPcg3d(key ^ SDF_HASH_STREAM_B);
        r0 = (((float3)h0 + (float3)g1 + (float3)g2) * (SDF_INV_2POW32 / 3.0));
    } else {
        // SDF_NOISE_WHITE (0, the default): the plain independent PCG3D uniform.
        r0 = ((float3)sdfPcg3d(key) * SDF_INV_2POW32);
    }
    return ((r0 - 0.5) * amount);
}
// A cell's tumble (an isometry), which its formula applies only where the tumble is positive, so a zeroed op stays an
// exact identity: a turn by r1.z * tumble * pi about a hashed axis uniform on the sphere, as a quaternion in
// SDF_OP_ROTATE's (x, y, z, w) layout.
float4 sdfCellJitterTumble(float3 cell, uint seed, float tumble) {
    uint3 key = (sdfIntegerCellKey(cell) ^ sdfCellJitterSeeds(seed));
    uint3 h1 = sdfPcg3d(key ^ SDF_HASH_TUMBLE);
    float3 r1 = ((float3)h1 * SDF_INV_2POW32);
    float zz = ((2.0 * r1.x) - 1.0);
    float rr = sqrt(max(0.0, (1.0 - (zz * zz))));
    float phi = (SDF_TAU * r1.y);
    float3 axis = float3((rr * cos(phi)), (rr * sin(phi)), zz);
    float angle = ((r1.z * tumble) * SDF_PI);
    float ha = (0.5 * angle);
    float sa = sin(ha);
    return float4((axis * sa), cos(ha));
}
// The hash a cell's material variant is chosen by: the third lane of its first hash, which the variant count takes
// modulo.
uint sdfCellJitterVariant(float3 cell, uint seed) {
    return sdfPcg3d(sdfIntegerCellKey(cell) ^ sdfCellJitterSeeds(seed)).z;
}

#endif
