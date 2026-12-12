// Generated from shader interface 'sdf-probe-relight-rays' (sha256/8389174700a3a56cb02c954d1a3e20ae4cfb44ff9da3bbfe9cea61775b5056ae). Regenerate it from the interface; never edit it.
#ifndef PUCK_SHADER_INTERFACE_SDF_PROBE_RELIGHT_RAYS
#define PUCK_SHADER_INTERFACE_SDF_PROBE_RELIGHT_RAYS

// The Pass group: descriptor set 3, register space 3.
[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfProbeScene : register(t0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<uint> sdfMeshRegion : register(t1, space3);
[[vk::binding(2, 3)]] StructuredBuffer<float4> sdfProbeOrigins : register(t2, space3);
[[vk::binding(3, 3)]] StructuredBuffer<float4> sdfProbeDirections : register(t3, space3);
[[vk::binding(4, 3)]] StructuredBuffer<float4> sdfProbeLighting : register(t4, space3);
[[vk::binding(5, 3)]] StructuredBuffer<uint> sdfProbeInput : register(t5, space3);
[[vk::binding(6, 3)]] StructuredBuffer<uint> sdfMeshIrradiance : register(t6, space3);
[[vk::binding(7, 3)]] RWStructuredBuffer<uint> sdfProbeHitsRW : register(u7, space3);
[[vk::binding(8, 3)]] RWStructuredBuffer<uint> sdfProbeWorkRW : register(u8, space3);
[[vk::binding(9, 3)]] StructuredBuffer<uint> sdfProbeWork : register(t9, space3);
[[vk::binding(10, 3)]] RWStructuredBuffer<uint> sdfProbeCacheRW : register(u10, space3);
[[vk::binding(11, 3)]] StructuredBuffer<uint> sdfProbeCache : register(t11, space3);
[[vk::binding(12, 3)]] RWStructuredBuffer<uint> sdfProbeLightsRW : register(u12, space3);
[[vk::binding(13, 3)]] RWStructuredBuffer<uint> sdfProbeTrailingLightsRW : register(u13, space3);
[[vk::binding(14, 3)]] StructuredBuffer<uint> sdfProbeDestinations : register(t14, space3);
[[vk::binding(15, 3)]] RaytracingAccelerationStructure sdfProbeStructure : register(t15, space3);

// The pushed index: Vulkan push constants at offset 0, Direct3D 12 root constants at register b0, space 4.
struct SdfProbeRelightRaysPushedIndex {
    [[vk::offset(0)]] uint index;
};
[[vk::push_constant]] ConstantBuffer<SdfProbeRelightRaysPushedIndex> pushedIndex : register(b0, space4);

// This interface declares no work counters, so its passes count nothing: the counting functions a kernel calls
// are declared empty, and a kernel written for a counting package compiles here unchanged.
void puckCountWork(uint steps, uint texels) {
}
void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
}
void puckCountDependencyDetail(uint detail, uint evaluations, uint loads) {
}
void puckCountShapes(uint shapes, uint gradients) {
}
void puckCountFragmentWork(uint steps, uint texels) {
}
void puckCountRejectedHit() {
}
void puckCountLights(uint visits, uint faces, uint withoutResponse) {
}
void puckCountShading(uint operations, uint lookups) {
}

#endif // PUCK_SHADER_INTERFACE_SDF_PROBE_RELIGHT_RAYS
