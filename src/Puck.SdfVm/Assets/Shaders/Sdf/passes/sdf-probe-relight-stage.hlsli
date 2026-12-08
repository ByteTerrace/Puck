// The sdf-probe-relight kernel after its interface: its software build (sdf-probe-relight.comp.hlsl) and its ray-query build
// (sdf-probe-relight-rays.comp.hlsl), which defines SDF_PROBE_RAY_QUERY, include this one body.
#define SDF_PROBE_RESULT_STRIDE SDF_PROBE_RELIGHT_RESULT_WORDS
#include "../shade/sdf-probe-lighting.hlsli"

// The sums a slice writes: about each of the six axes, its varying, local, sky, correction and sky-correction light, one
// a summing lane (probeSum).
#define SDF_PROBE_RELIGHT_SUMS 30u
// Each lane's one shaded ray (ProbeRay), as probeStore leaves it for the summing lanes: its direction and quadrature
// weight, its light where it hit and its sky where it missed, its main and correction shares, and the light the emitting
// patches it took send about each axis.
groupshared float4 probeRays[SDF_PROBE_GROUP_SIZE];
groupshared float3 probeHitVarying[SDF_PROBE_GROUP_SIZE];
groupshared float3 probeHitLocal[SDF_PROBE_GROUP_SIZE];
groupshared float3 probeMissSky[SDF_PROBE_GROUP_SIZE];
groupshared float2 probeShares[SDF_PROBE_GROUP_SIZE];
groupshared float3 probeEmitted[6 * SDF_PROBE_GROUP_SIZE];
groupshared uint probeLights[SDF_MESH_IRRADIANCE_LIGHT_WORDS];
// The slice's word of each kept light's visibility (SdfMeshProbeRelight.KeptWord): bit `lane` for the texel the lane shades.
groupshared uint probeKept[SDF_PROBE_RELIGHT_KEPT_LIGHTS];
#ifdef SDF_PROBE_RAY_QUERY
static const uint ProbeTraversal = 2u;
#else
static const uint ProbeTraversal = 1u;
#endif
// The one ray a lane shades and what it adds to its slice's sums: its varying and local light when it hit, its sky when
// it missed, each about the six axes at the ray's quadrature weight, `main` times into the plain sums and `correction`
// times into the correction sums (zero for none, -1 for a centre texel of the quarter, 1 for a quarter's jittered ray).
// A lane shades one ray, so its share of every sum is this one ray's: it stores the ray once (probeStore) rather than
// adding it into a sum of its own for each axis, and one lane a sum adds the stored rays up (probeSum).
struct ProbeRay {
    float4 ray;
    bool hit;
    float3 varying;
    float3 local;
    float3 sky;
    float main;
    float correction;
};
// Stores the lane's ray (`shaded`) and the light its emitting patches send about each axis (`emitted`) for probeSum,
// which reads them after the group's barrier.
void probeStore(uint lane, ProbeRay shaded, float3 emitted[6]) {
    probeRays[lane] = shaded.ray;
    probeHitVarying[lane] = (shaded.hit ? shaded.varying : 0);
    probeHitLocal[lane] = (shaded.hit ? shaded.local : 0);
    probeMissSky[lane] = (shaded.hit ? 0 : shaded.sky);
    probeShares[lane] = float2(shaded.main, shaded.correction);
    [unroll] for (uint axis = 0; axis < 6; axis++) { probeEmitted[(axis * SDF_PROBE_GROUP_SIZE) + lane] = emitted[axis]; }
}
// Returns one of the slice's sums, `sum` (below SDF_PROBE_RELIGHT_SUMS): about axis sum / 5, the stored rays' varying,
// local, sky, correction or sky-correction light by sum % 5, each ray at its quadrature weight about the axis.
float3 probeSum(uint sum) {
    uint axis = sum / 5u;
    uint kind = sum % 5u;
    float side = (((axis & 1u) == 0u) ? 1.0 : -1.0);
    float3 total = 0;

    for (uint lane = 0; lane < SDF_PROBE_GROUP_SIZE; lane++) {
        float4 ray = probeRays[lane];
        float2 shares = probeShares[lane];
        float weight = (ray.w * max(0, ray[axis / 2u] * side));
        float3 light = ((kind == 1u) ? probeHitLocal[lane] : (((kind == 2u) || (kind == 4u)) ? probeMissSky[lane] : probeHitVarying[lane]));

        total += (light * (weight * ((kind < 3u) ? shares.x : shares.y)));
        if (kind == 1u) { total += probeEmitted[(axis * SDF_PROBE_GROUP_SIZE) + lane]; }
    }
    return total;
}
// KEEP IN SYNC with SdfMeshIrradiance.Shade and Relight. CPU is the diagnostic/reference path.
// One group is one slice of one listed probe's SDF_PROBE_HIT_COUNT + SDF_PROBE_HIT_COUNT / SDF_PROBE_RELIGHT_RADIANCE_QUARTERS
// lanes, and every SDF_PROBE_RELIGHT_SLICES-th group of its light visibility rays. A lane below the hit count shades its
// texel's cached hit along the texel's centre (a hit shaded, a miss the sky's radiance about its texel); a lane past it
// traces and shades one jittered radiance ray of the draw's quarter (sdf-probe-radiance-rays), and the quarter's texels
// subtract their centre's light, so the correction sums hold the quarter's jittered light less its centre light. A hit
// lane reads a kept light's visibility from the cache rather than tracing its shadow ray, the answer the CPU reference
// traces, since the kept run was traced from the same hit along the same direction. The slice writes its partial sums
// behind the batch's results and fault word; sdf-probe-combine sums a probe's slices into its output and record.
[numthreads(SDF_PROBE_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint slice = group.x % SDF_PROBE_RELIGHT_SLICES;
    uint probe = sdfProbeWork[3 + group.x / SDF_PROBE_RELIGHT_SLICES];
    uint input = probe * SDF_PROBE_RELIGHT_INPUT_WORDS;
    uint hits = sdfProbeInput[input + 3] * SDF_PROBE_CACHE_WORDS + 2;
    uint flags = sdfProbeInput[input];
    uint draw = flags >> SDF_PROBE_RELIGHT_DRAW_SHIFT;
    // A relight whose blend is zero holds its correction: it draws no quarter (SdfMeshProbeRelight.BlendOf).
    bool sampled = ((flags >> SDF_PROBE_RELIGHT_HISTORY_SHIFT) & SDF_PROBE_RELIGHT_HISTORY_MASK) != 0;
    bool valid = (flags & 1u) != 0;
    bool reuse = (flags & 2u) != 0;
    float3 origin = sdfProbeOrigins[probe].xyz;
    float4 counts = sdfProbeLighting[0];
    uint lightBase = SDF_PROBE_RELIGHT_HEADER_ROWS + (uint)counts.x * SDF_PROBE_RELIGHT_MATERIAL_ROWS;
    uint lightCount = (uint)(counts.y + counts.z);
    sdfProbeLightingSetup();
    ProbeRay shaded;
    float3 emitted[6];

    shaded.ray = 0;
    shaded.hit = false;
    shaded.varying = 0;
    shaded.local = 0;
    shaded.sky = 0;
    shaded.main = 0;
    shaded.correction = 0;
    [unroll] for (uint clear = 0; clear < 6; clear++) { emitted[clear] = 0; }
    for (uint w = lane; w < SDF_MESH_IRRADIANCE_LIGHT_WORDS; w += SDF_PROBE_GROUP_SIZE) {
        probeLights[w] = 0u;
    }
    if (lane < SDF_PROBE_RELIGHT_KEPT_LIGHTS) { probeKept[lane] = 0u; }
    GroupMemoryBarrierWithGroupSync();
    // Reuse requires the same cache result the host checked, the same traversal and the exact direction. A newly
    // traced slot can still contain its previous owner's lighting result, so a trace keeps nothing.
    uint cached = sdfProbeInput[input + 3] * SDF_PROBE_CACHE_WORDS + SDF_PROBE_CACHE_RESULT_WORD;
    uint keptRuns = cached + SDF_PROBE_RELIGHT_KEPT_WORD;
    uint kept = 0u;
    if (valid && ((flags & 12u) == 8u) &&
        sdfProbeCache[cached + SDF_PROBE_RELIGHT_KEPT_REVISION_WORD] == sdfProbeInput[input + SDF_PROBE_PRIOR_REVISION_WORD] &&
        sdfProbeCache[cached + SDF_PROBE_RELIGHT_KEPT_TRAVERSAL_WORD] == ProbeTraversal) {
        uint hosted = sdfProbeInput[input + SDF_PROBE_RELIGHT_KEPT_INPUT_WORD];
        [unroll] for (uint run = 0; run < SDF_PROBE_RELIGHT_KEPT_LIGHTS; run++) {
            if ((((hosted >> run) & 1u) == 0u) || (run >= (uint)counts.y)) { continue; }
            uint at = keptRuns + run * SDF_PROBE_RELIGHT_KEPT_RUN_WORDS + SDF_PROBE_RELIGHT_KEPT_HIT_WORDS;
            uint3 traced = uint3(sdfProbeCache[at], sdfProbeCache[at + 1], sdfProbeCache[at + 2]);
            if (all(traced == asuint(sdfProbeLighting[lightBase + run * SDF_PROBE_RELIGHT_LIGHT_ROWS].xyz))) { kept |= (1u << run); }
        }
    }
    uint place = slice * SDF_PROBE_GROUP_SIZE + lane;
    if (valid && place < SDF_PROBE_HIT_COUNT) {
        uint texel = place;
        float distance = asfloat(sdfProbeCache[hits + 2 * texel]);
        float4 ray = sdfProbeDirections[texel];
        bool hit = isfinite(distance) && distance >= 0;
        if (hit || distance > 0) {
            float3 varying = 0, local = 0;
            if (hit) {
                uint packed = sdfProbeCache[hits + 1 + 2 * texel];
                float3 normal = sdfOctDecode(float2((int)(packed << 8) >> 24, (int)packed >> 24) / SDF_MESH_IRRADIANCE_DEPTH_NORMAL_SCALE);
                float3 unanswered;
                uint keptLit = 0u;
                [unroll] for (uint run = 0; run < SDF_PROBE_RELIGHT_KEPT_LIGHTS; run++) {
                    if (((kept >> run) & 1u) != 0u) { keptLit |= ((sdfProbeCache[keptRuns + run * SDF_PROBE_RELIGHT_KEPT_RUN_WORDS + slice] >> lane) & 1u) << run; }
                }
                uint lit;
                varying = sdfProbeShade(origin + ray.xyz * distance, normal, packed & 65535u, reuse, lane, kept, keptLit, lit, local, unanswered);
                [unroll] for (uint met = 0; met < SDF_PROBE_RELIGHT_KEPT_LIGHTS; met++) {
                    if (((lit >> met) & 1u) != 0u) { InterlockedOr(probeKept[met], 1u << lane); }
                }
            }
            shaded.ray = ray;
            shaded.hit = hit;
            shaded.varying = varying;
            shaded.local = local;
            shaded.sky = sdfProbeLighting[SDF_PROBE_RELIGHT_SKY_ROW + texel].xyz;
            shaded.main = 1;
            shaded.correction = ((sampled && sdfProbeInQuarter(texel, draw)) ? -1 : 0);
        }
    } else if (valid && sampled && place < SDF_PROBE_HIT_COUNT + SDF_PROBE_HIT_COUNT / SDF_PROBE_RELIGHT_RADIANCE_QUARTERS) {
        uint texel = sdfProbeQuarterTexel(place - SDF_PROBE_HIT_COUNT, draw);
        float4 ray = float4(sdfProbeRadianceDirection(texel, draw), sdfProbeDirections[texel].w);
        uint2 identity;
        uint2 drawn = sdfProbeHit(origin, ray.xyz, sdfProbeOrigins[probe].w, lane, identity);
        float distance = asfloat(drawn.x);
        bool hit = isfinite(distance) && distance >= 0;
        if (hit || distance > 0) {
            float3 varying = 0, local, unanswered;
            if (hit) {
                uint packed = drawn.y;
                float3 normal = sdfOctDecode(float2((int)(packed << 8) >> 24, (int)packed >> 24) / SDF_MESH_IRRADIANCE_DEPTH_NORMAL_SCALE);
                uint lit;
                varying = sdfProbeShade(origin + ray.xyz * distance, normal, packed & 65535u, true, lane, 0u, 0u, lit, local, unanswered);
            }
            shaded.ray = ray;
            shaded.hit = hit;
            shaded.varying = varying;
            shaded.sky = sdfProbeLighting[SDF_PROBE_RELIGHT_SKY_ROW + texel].xyz;
            shaded.correction = 1;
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
        float3 sent[6];
        [unroll] for (uint clear = 0; clear < 6; clear++) { sent[clear] = 0; }
        sdfProbeEmitters(origin, slice * SDF_PROBE_GROUP_SIZE + lane, SDF_PROBE_RELIGHT_SLICES * SDF_PROBE_GROUP_SIZE, lane, sent);
        [unroll] for (uint axis = 0; axis < 6; axis++) {
            emitted[axis] = sent[axis] * sdfProbeLighting[9 + axis / 4][axis % 4];
        }
    }
    probeStore(lane, shaded, emitted);
    GroupMemoryBarrierWithGroupSync();
    uint count, stride;
    sdfProbeOrigins.GetDimensions(count, stride);
    uint partial = count * SDF_PROBE_RELIGHT_RESULT_WORDS + 1 + (probe * SDF_PROBE_RELIGHT_SLICES + slice) * SDF_PROBE_RELIGHT_PARTIAL_WORDS;
    // Lane axis * 5 + kind sums one kind of light about one axis and writes it where the partial layout keeps that kind.
    for (uint sum = lane; sum < SDF_PROBE_RELIGHT_SUMS; sum += SDF_PROBE_GROUP_SIZE) {
        float3 total = probeSum(sum);
        uint axis = sum / 5u;
        uint kind = sum % 5u;
        uint word = ((kind == 0u) ? 0u : ((kind == 1u) ? 18u : ((kind == 2u) ? SDF_PROBE_RELIGHT_PARTIAL_SKY_WORD : ((kind == 3u) ? SDF_PROBE_RELIGHT_PARTIAL_CORRECTION_WORD : (SDF_PROBE_RELIGHT_PARTIAL_CORRECTION_WORD + 18u)))));

        [unroll] for (uint c = 0; c < 3; c++) { sdfProbeHitsRW[partial + word + 3 * axis + c] = asuint(total[c]); }
    }
    for (uint v = lane; v < SDF_MESH_IRRADIANCE_LIGHT_WORDS; v += SDF_PROBE_GROUP_SIZE) {
        sdfProbeHitsRW[partial + 36 + v] = probeLights[v];
    }
    if (lane < SDF_PROBE_RELIGHT_KEPT_LIGHTS) { sdfProbeHitsRW[partial + SDF_PROBE_RELIGHT_PARTIAL_KEPT_WORD + lane] = probeKept[lane]; }
    if (lane == 0 && slice == 0) { sdfProbeHitsRW[partial + SDF_PROBE_RELIGHT_PARTIAL_TRAVERSAL_WORD] = ProbeTraversal; }
}
