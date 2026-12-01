#ifndef SDF_PROBE_RADIANCE_RAYS_HLSLI
#define SDF_PROBE_RADIANCE_RAYS_HLSLI
#include "../field/sdf-octahedral.hlsli"
#include "Shared/low-discrepancy.hlsli"
// The jittered radiance rays a relight draws for its probe's radiance correction (SdfMeshProbeRelight.CorrectionWord):
// one quarter of the hit texels, the parity class of the octahedral grid the draw's low bits name, so each quarter spans
// the whole sphere and every texel draws once in SdfMeshProbeRelight.RadianceQuarters relights. KEEP IN SYNC with
// SdfMeshProbeDepth's InQuarter, QuarterTexel and RadianceDirection.

// Whether a relight's draw samples `texel`.
bool sdfProbeInQuarter(uint texel, uint draw) {
    uint quarter = draw % SDF_PROBE_RELIGHT_RADIANCE_QUARTERS;
    uint x = texel % SDF_MESH_IRRADIANCE_DEPTH_SIZE;
    uint y = texel / SDF_MESH_IRRADIANCE_DEPTH_SIZE;
    return ((x & 1u) | ((y & 1u) << 1)) == quarter;
}
// The `index`-th texel a relight's draw samples, below SDF_PROBE_HIT_COUNT / SDF_PROBE_RELIGHT_RADIANCE_QUARTERS.
uint sdfProbeQuarterTexel(uint index, uint draw) {
    uint cells = SDF_MESH_IRRADIANCE_DEPTH_SIZE / 2;
    uint quarter = draw % SDF_PROBE_RELIGHT_RADIANCE_QUARTERS;
    return ((2 * (index % cells)) + (quarter & 1u)) + (SDF_MESH_IRRADIANCE_DEPTH_SIZE * ((2 * (index / cells)) + (quarter >> 1)));
}
// A texel's jittered radiance ray for a relight's draw: the octahedral point the R2 point of the texel's own sample count
// (the draw over the quarters), offset per texel by SDF_PROBE_RELIGHT_RADIANCE_STRIDE from index 1, places inside the
// texel's cell, so each texel's successive rays cover its cell evenly without sharing a correlated offset across texels.
float3 sdfProbeRadianceDirection(uint texel, uint draw) {
    uint index = (draw / SDF_PROBE_RELIGHT_RADIANCE_QUARTERS) + 1u + (texel * SDF_PROBE_RELIGHT_RADIANCE_STRIDE);
    float2 jitter = float2(float(index * PuckR2AlphaX), float(index * PuckR2AlphaY)) * (1.0 / 4294967296.0);
    float2 cell = float2(float(texel % SDF_MESH_IRRADIANCE_DEPTH_SIZE), float(texel / SDF_MESH_IRRADIANCE_DEPTH_SIZE));

    return sdfOctDecode((((cell + jitter) * 2.0) / float(SDF_MESH_IRRADIANCE_DEPTH_SIZE)) - 1.0);
}
#endif
