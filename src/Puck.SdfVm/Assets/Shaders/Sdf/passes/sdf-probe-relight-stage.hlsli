// The sdf-probe-relight kernel after its interface: its software build (sdf-probe-relight.comp.hlsl) and its ray-query build
// (sdf-probe-relight-rays.comp.hlsl), which defines SDF_PROBE_RAY_QUERY, include this one body.
#define SDF_PROBE_RESULT_STRIDE SDF_PROBE_RELIGHT_RESULT_WORDS
#include "../shade/sdf-probe-lighting.hlsli"

groupshared float3 probeVarying[6 * SDF_PROBE_GROUP_SIZE];
groupshared float3 probeLocal[6 * SDF_PROBE_GROUP_SIZE];
groupshared float3 probeSky[6 * SDF_PROBE_GROUP_SIZE];
groupshared uint probeLights[SDF_MESH_IRRADIANCE_LIGHT_WORDS];
// KEEP IN SYNC with SdfMeshIrradiance.Shade and Relight. CPU is the diagnostic/reference path.
// One group is one slice of one listed probe: its SDF_PROBE_GROUP_SIZE hit texels, one a lane (a hit shaded, a miss the
// sky's radiance about its ray), and every
// SDF_PROBE_RELIGHT_SLICES-th group of its light visibility rays. The slice writes its partial sums behind the batch's
// results and fault word; sdf-probe-combine sums a probe's slices into its output and record.
[numthreads(SDF_PROBE_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint slice = group.x % SDF_PROBE_RELIGHT_SLICES;
    uint probe = sdfProbeWork[3 + group.x / SDF_PROBE_RELIGHT_SLICES];
    uint input = probe * SDF_PROBE_RELIGHT_INPUT_WORDS;
    uint flags = sdfProbeInput[input];
    bool valid = (flags & 1u) != 0;
    bool reuse = (flags & 2u) != 0;
    float3 origin = sdfProbeOrigins[probe].xyz;
    float4 counts = sdfProbeLighting[0];
    uint lightBase = SDF_PROBE_RELIGHT_HEADER_ROWS + (uint)counts.x * SDF_PROBE_RELIGHT_MATERIAL_ROWS;
    uint lightCount = (uint)(counts.y + counts.z);
    sdfProbeLightingSetup();
    [unroll] for (uint axis = 0; axis < 6; axis++) {
        probeVarying[axis * SDF_PROBE_GROUP_SIZE + lane] = 0;
        probeLocal[axis * SDF_PROBE_GROUP_SIZE + lane] = 0;
        probeSky[axis * SDF_PROBE_GROUP_SIZE + lane] = 0;
    }
    for (uint w = lane; w < SDF_MESH_IRRADIANCE_LIGHT_WORDS; w += SDF_PROBE_GROUP_SIZE) {
        probeLights[w] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    uint texel = slice * SDF_PROBE_GROUP_SIZE + lane;
    // The texel's radiance ray for this relight's draw (SdfMeshProbeRelight.HistoryLimit), traced afresh; the cached hit
    // along the texel's centre stays the depth texel and is never shaded.
    float4 ray = float4(0, 0, 0, 0);
    uint2 drawn = uint2(0, 0);
    if (valid && texel < SDF_PROBE_HIT_COUNT) {
        ray = float4(sdfProbeRadianceDirection(texel, flags >> SDF_PROBE_RELIGHT_DRAW_SHIFT), sdfProbeDirections[texel].w);
        uint2 identity;
        drawn = sdfProbeHit(origin, ray.xyz, sdfProbeOrigins[probe].w, lane, identity);
    }
    float distance = (valid && texel < SDF_PROBE_HIT_COUNT) ? asfloat(drawn.x) : -1;
    if (isfinite(distance) && distance >= 0) {
        uint packed = drawn.y;
        float3 normal = sdfOctDecode(float2((int)(packed << 8) >> 24, (int)packed >> 24) / SDF_MESH_IRRADIANCE_DEPTH_NORMAL_SCALE);
        float3 local, unanswered;
        float3 varying = sdfProbeShade(origin + ray.xyz * distance, normal, packed & 65535u, reuse, lane, local, unanswered);
        [unroll] for (uint axis = 0; axis < 6; axis++) {
            float cosine = max(0, ray[axis / 2] * ((axis & 1) == 0 ? 1 : -1));
            probeVarying[axis * SDF_PROBE_GROUP_SIZE + lane] = varying * (ray.w * cosine);
            probeLocal[axis * SDF_PROBE_GROUP_SIZE + lane] = local * (ray.w * cosine);
        }
    } else if (valid && texel < SDF_PROBE_HIT_COUNT && distance > 0) {
        // A miss carries the sky's radiance about its texel.
        float3 sky = sdfProbeLighting[SDF_PROBE_RELIGHT_SKY_ROW + texel].xyz;
        [unroll] for (uint axis = 0; axis < 6; axis++) {
            float cosine = max(0, ray[axis / 2] * ((axis & 1) == 0 ? 1 : -1));
            probeSky[axis * SDF_PROBE_GROUP_SIZE + lane] = sky * (ray.w * cosine);
        }
    }
    for (uint slot = (slice + (lane * SDF_PROBE_RELIGHT_SLICES)); (valid && (slot < SDF_MESH_IRRADIANCE_LIGHT_WORDS)); slot += (SDF_PROBE_RELIGHT_SLICES * SDF_PROBE_GROUP_SIZE)) {
        uint ordinalPlusOne = sdfProbeInput[(input + SDF_PROBE_SELECTED_LIGHTS_WORD) + slot];
        if ((ordinalPlusOne == 0u) || ((ordinalPlusOne - 1u) >= lightCount)) { continue; }
        uint row = (lightBase + ((ordinalPlusOne - 1u) * SDF_PROBE_RELIGHT_LIGHT_ROWS));
        float4 position = sdfProbeLighting[row];
        float4 mode = sdfProbeLighting[row + 3];
        uint index = (uint)mode.y;
        bool visible = true;
        float3 direction = position.xyz;
        float reach = counts.w;
        if (mode.w != 0) {
            float3 toward = position.xyz - origin;
            float length = sqrt(dot(toward, toward));
            direction = toward / max(length, 0.0001);
            reach = length - SDF_MESH_IRRADIANCE_LIGHT_BIAS;
        }
        if (mode.z != 0 && reach > 0) { visible = probeClear(origin, direction, reach, lane, mode.w != 0); }
        probeLights[slot] = (((index + 1u) & SDF_MESH_IRRADIANCE_LIGHT_ID_MASK) | (visible ? SDF_MESH_IRRADIANCE_LIGHT_VISIBLE : 0u));
    }
    // The emitting patches, a share of them a lane as the lights are shared, into the lane's local sums at the weight the
    // combine divides by (the axis totals), so the combined local cube holds what they send the centre.
    if (valid && !reuse) {
        float3 emitted[6];
        [unroll] for (uint clear = 0; clear < 6; clear++) { emitted[clear] = 0; }
        sdfProbeEmitters(origin, slice * SDF_PROBE_GROUP_SIZE + lane, SDF_PROBE_RELIGHT_SLICES * SDF_PROBE_GROUP_SIZE, lane, emitted);
        [unroll] for (uint axis = 0; axis < 6; axis++) {
            probeLocal[axis * SDF_PROBE_GROUP_SIZE + lane] += emitted[axis] * sdfProbeLighting[9 + axis / 4][axis % 4];
        }
    }
    GroupMemoryBarrierWithGroupSync();
    uint count, stride;
    sdfProbeOrigins.GetDimensions(count, stride);
    uint partial = count * SDF_PROBE_RELIGHT_RESULT_WORDS + 1 + (probe * SDF_PROBE_RELIGHT_SLICES + slice) * SDF_PROBE_RELIGHT_PARTIAL_WORDS;
    if (lane < 6) {
        float3 varying = 0, local = 0, sky = 0;
        for (uint i = 0; i < SDF_PROBE_GROUP_SIZE; i++) {
            varying += probeVarying[lane * SDF_PROBE_GROUP_SIZE + i];
            local += probeLocal[lane * SDF_PROBE_GROUP_SIZE + i];
            sky += probeSky[lane * SDF_PROBE_GROUP_SIZE + i];
        }
        [unroll] for (uint c = 0; c < 3; c++) {
            sdfProbeHitsRW[partial + 3 * lane + c] = asuint(varying[c]);
            sdfProbeHitsRW[partial + 18 + 3 * lane + c] = asuint(local[c]);
            sdfProbeHitsRW[partial + SDF_PROBE_RELIGHT_PARTIAL_SKY_WORD + 3 * lane + c] = asuint(sky[c]);
        }
    }
    for (uint v = lane; v < SDF_MESH_IRRADIANCE_LIGHT_WORDS; v += SDF_PROBE_GROUP_SIZE) {
        sdfProbeHitsRW[partial + 36 + v] = probeLights[v];
    }
}
