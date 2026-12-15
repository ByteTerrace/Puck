// The ray query and software variants share placement and depth classification.
// Each group answers one probe. Origins precede their placement parameters.
#define SDF_PROBE_PLACEMENT
#define SDF_PROBE_RESULT_STRIDE (SDF_PROBE_HIT_WORDS + 3u * SDF_PROBE_HIT_COUNT / 2u + 4u)
#include "../shade/sdf-probe-trace.hlsli"
#include "../shade/sdf-probe-nearest.hlsli"

groupshared uint2 sdfPlacementHits[SDF_PROBE_HIT_COUNT];
groupshared uint sdfPlacementCurvature[SDF_PROBE_HIT_COUNT];
groupshared uint sdfPlacementClear;

float3 sdfPlacementNormal(uint word) {
    return sdfOctDecode(float2((int)(word << 8) >> 24, (int)word >> 24) / SDF_MESH_IRRADIANCE_DEPTH_NORMAL_SCALE);
}

// SdfMeshProbeDepth.Surfaces. Use the stored half-distance for curvature and the
// full hit distance for the test just behind a possible sheet.
uint sdfPlacementDepth(uint texel, float3 origin, float reach, bool sheets, uint lane, out uint bits) {
    uint2 hit = sdfPlacementHits[texel];
    float distance = abs(asfloat(hit.x));
    bits = 0x7e00u;
    if (!(distance <= reach)) { return f32tof16(-reach); }
    uint packed = f32tof16(distance);
    float3 normal = sdfPlacementNormal(hit.y);
    float3 direction = sdfProbeDirections[texel].xyz;
    float3 p = direction * f16tof32(packed);
    float variance = 0, covariance = 0;
    const int side = SDF_MESH_IRRADIANCE_DEPTH_SIZE;
    int2 location = int2(texel % side, texel / side);
    [unroll] for (int dy = -1; dy <= 1; dy++) {
        [unroll] for (int dx = -1; dx <= 1; dx++) {
            int2 source = sdfOctBorderSource(location + int2(dx, dy), side);
            uint other = source.x + side * source.y;
            uint2 sampleHit = sdfPlacementHits[other];
            float t = abs(asfloat(sampleHit.x));
            if (other == texel || !(t <= reach)) { continue; }
            float3 n = sdfPlacementNormal(sampleHit.y);
            float3 delta = sdfProbeDirections[other].xyz * f16tof32(f32tof16(t)) - p;
            if (dot(normal, n) <= 0 || abs(dot(normal + n, delta)) > SDF_MESH_IRRADIANCE_DEPTH_SURFACE_JOIN_GAP) { continue; }
            variance += dot(delta, delta);
            covariance += dot(delta, n - normal);
        }
    }
    if (variance > 1e-8) { bits = f32tof16(covariance / variance) & ~1u; }
    if (sheets) {
        float depth = 0.5 * SDF_MESH_IRRADIANCE_DEPTH_SHEET_THICKNESS;
        float3 unused;
        if (sdfProbeNearest(origin + direction * distance - normal * depth, 0.9 * depth, lane, true, unused)) { bits |= 1u; }
    }
    return (hit.y & 0xffff0000u) | packed;
}

[numthreads(SDF_PROBE_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint records, stride, identities;
    sdfProbeOrigins.GetDimensions(records, stride);
    // A diagnostic visibility batch has one direction per origin. The fourth
    // component selects an ordinary shadow ray (-1) or a ray toward a light (-2).
    if (sdfProbeOrigins[records / 2].w < 0) {
        uint index = group.x * SDF_PROBE_GROUP_SIZE + lane;
        if (index < records / 2) {
            float4 from = sdfProbeOrigins[index];
            float4 ray = sdfProbeOrigins[index + records / 2];
            sdfProbeHitsRW[index] = sdfProbeOccluded(from.xyz, ray.xyz, from.w, lane, ray.w < -1) ? 0u : 1u;
        }
        return;
    }
    sdfProbeIdentitiesRW.GetDimensions(identities, stride);
    uint probe = group.x;
    uint base = probe * SDF_PROBE_RESULT_STRIDE;
    float4 origin = sdfProbeOrigins[probe];
    float4 placement = sdfProbeOrigins[records / 2 + probe];
    for (uint texel = lane; texel < SDF_PROBE_HIT_COUNT; texel += SDF_PROBE_GROUP_SIZE) {
        uint2 identity;
        uint2 hit = sdfProbeHit(origin.xyz, sdfProbeDirections[texel].xyz, origin.w, lane, identity);
        sdfPlacementHits[texel] = hit;
        sdfProbeHitsRW[base + 2 * texel] = hit.x;
        sdfProbeHitsRW[base + 2 * texel + 1] = hit.y;
        uint index = probe * SDF_PROBE_HIT_COUNT + texel;
        if (index < identities) { sdfProbeIdentitiesRW[index] = identity; }
    }
    GroupMemoryBarrierWithGroupSync();
    if (lane == 0) {
        float nearest = asfloat(0x7f800000u);
        uint back = 0;
        [loop] for (uint i = 0; i < SDF_PROBE_HIT_COUNT; i++) {
            float hit = asfloat(sdfPlacementHits[i].x);
            back += hit < 0 ? 1u : 0u;
            nearest = min(nearest, abs(hit));
        }
        bool clear = back <= SDF_MESH_IRRADIANCE_INSIDE_SHARE * SDF_PROBE_HIT_COUNT && nearest >= SDF_MESH_IRRADIANCE_CLEARANCE;
        sdfPlacementClear = clear ? 1u : 0u;
        float3 offset = 0;
        bool found = false;
        if (!clear && placement.z > 0) { found = sdfProbeNearest(origin.xyz, placement.z, lane, false, offset); }
        uint push = base + SDF_PROBE_RESULT_STRIDE - 4;
        sdfProbeHitsRW[push] = asuint(offset.x);
        sdfProbeHitsRW[push + 1] = asuint(offset.y);
        sdfProbeHitsRW[push + 2] = asuint(offset.z);
        sdfProbeHitsRW[push + 3] = found ? 1u : 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    uint depth = base + SDF_PROBE_HIT_WORDS;
    for (uint texel = lane; texel < SDF_PROBE_HIT_COUNT; texel += SDF_PROBE_GROUP_SIZE) {
        uint bits = 0, word = 0;
        if (sdfPlacementClear != 0) { word = sdfPlacementDepth(texel, origin.xyz, placement.x, placement.y != 0, lane, bits); }
        sdfPlacementCurvature[texel] = bits;
        sdfProbeHitsRW[depth + texel] = word;
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint pair = lane; pair < SDF_PROBE_HIT_COUNT / 2; pair += SDF_PROBE_GROUP_SIZE) {
        sdfProbeHitsRW[depth + SDF_PROBE_HIT_COUNT + pair] = sdfPlacementCurvature[2 * pair] | (sdfPlacementCurvature[2 * pair + 1] << 16);
    }
}
