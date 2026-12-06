#include "../isa/sdf-probe-relight.interface.hlsli"
#include "../isa/sdf-render.hlsli"
// KEEP IN SYNC with SdfMeshIrradiance.Affected, the CPU reference List and the rows SdfMeshIrradiance.SelectionRows
// packs. The host sends the cells owing work. This kernel decides which need fresh geometry.
bool probeMeets(float3 origin, float3 direction, float3 low, float3 high, float reach) {
    float3 inverse = 1 / direction;
    float3 a = (low - origin) * inverse, b = (high - origin) * inverse;
    float3 near = min(a, b), far = max(a, b);
    return max(max(near.x, near.y), max(near.z, 0)) <= min(min(far.x, far.y), min(far.z, reach));
}
// A recorded hit's reach with the margins a box test grants it.
float probeExtended(float reach) {
    return reach + max(SDF_MESH_IRRADIANCE_BOX_MARGIN, reach * SDF_MESH_IRRADIANCE_BOX_MARGIN_SHARE) + SDF_MESH_IRRADIANCE_DEPTH_SHEET_THICKNESS;
}
// The coordinator already proved the placement clear of every changed box, and sends only a probe whose geometry the
// remembered changes cover, none of which reaches every probe (SdfMeshIrradiance.ClassifyHits through MeetsChange): such
// a probe is a trace before it is listed. One group now checks its recorded rays. Each lane skips complete subtrees that
// its bounded ray cannot touch.
bool rayChanged(uint geometry, float3 origin, uint ray, uint hits) {
    float4 limits = sdfProbeLighting[1];
    float3 direction = sdfProbeDirections[ray].xyz;
    float reach = probeExtended(min(abs(asfloat(sdfProbeCache[hits + 2 * ray])), limits.w));
    for (uint change = 0; change < (uint)limits.x; change++) {
        float4 head = sdfProbeLighting[SDF_PROBE_SELECT_HEADER_ROWS + change];
        if (asuint(head.x) <= geometry) { continue; }
        uint first = asuint(head.y);
        uint nodes = asuint(head.z);
        for (uint node = 0; node < nodes;) {
            float4 low = sdfProbeLighting[first + 2 * node];
            float4 high = sdfProbeLighting[first + 2 * node + 1];
            if (!probeMeets(origin, direction, low.xyz, high.xyz, reach)) { node = asuint(low.w); continue; }
            if (high.w != 0) { return true; }
            node++;
        }
    }
    return false;
}
groupshared uint needsTrace;
[numthreads(SDF_PROBE_SELECT_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint at = group.x * SDF_PROBE_SELECT_INPUT_WORDS;
    uint cache = sdfProbeInput[at + 5] * SDF_PROBE_CACHE_WORDS;
    uint2 token = uint2(sdfProbeInput[at + 6], sdfProbeInput[at + 7]);
    uint geometry = sdfProbeInput[at];
    if (lane == 0) {
        // The slot's stamped token still names the probe's hits: another trace may have taken the slot since.
        bool present = all(token == uint2(sdfProbeCache[cache], sdfProbeCache[cache + 1]));
        needsTrace = present ? 0u : 1u;
    }
    GroupMemoryBarrierWithGroupSync();
    float3 origin = sdfProbeOrigins[group.x].xyz + asfloat(uint3(sdfProbeInput[at + 2], sdfProbeInput[at + 3], sdfProbeInput[at + 4]));
    for (uint ray = lane; ray < SDF_PROBE_HIT_COUNT; ray += SDF_PROBE_SELECT_GROUP_SIZE) {
        if (rayChanged(geometry, origin, ray, cache + 2)) { InterlockedOr(needsTrace, 1u); break; }
    }
    GroupMemoryBarrierWithGroupSync();
    if (lane == 0) { sdfProbeHitsRW[group.x] = needsTrace; }
}
