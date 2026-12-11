// The mesh surface probe: resolves one case's mesh surface through the shipped mesh module (frame/sdf-mesh.hlsli), the
// normal the surface pass writes (sdfMeshSurfaceNormal) and the material primary records (sdfMeshMaterial), and writes
// both into one texel of the output row. MeshSurfaceDeviceLawTests packs its draws into the region with
// SdfMeshRegion.Write and dispatches the probe once per case, pushing the case's index. It binds one group, set 3: each
// register number equals its binding in space 3, and the pushed index is Direct3D 12's root constant at b0, space 4.

[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfMeshRegion : register(t0, space3);
// Each case: (the hit point, the draw) and (the ray direction, the triangle).
[[vk::binding(1, 3)]] StructuredBuffer<float4> meshCases : register(t1, space3);
[[vk::binding(2, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> meshResults : register(u2, space3);
// The frame's dynamic transforms a mesh with members reads; no case's mesh has members, so one zero row stands in.
[[vk::binding(3, 3)]] StructuredBuffer<float4> sdfDynamicTransforms : register(t3, space3);
// The frame's sampled table a displaced draw reads; no case's draw is displaced, so one empty word stands in.
[[vk::binding(4, 3)]] StructuredBuffer<uint> sdfFrameSampled : register(t4, space3);
// The draw records sit in the region buffer at the words the cases name; binding 5 is that buffer again.
[[vk::binding(5, 3)]] StructuredBuffer<uint> sdfMeshDraws : register(t5, space3);
// The mesh module's own tables (MeshModuleStandIns): every case's draw is rigid and unbent, so each pose word is
// SDF_MESH_UNPOSED, and the posed vertices and the program words (one zero word each) are read by no draw.
[[vk::binding(6, 3)]] StructuredBuffer<uint> sdfMeshPoseTable : register(t6, space3);
[[vk::binding(7, 3)]] StructuredBuffer<uint2> sdfMeshPosed : register(t7, space3);
[[vk::binding(8, 3)]] StructuredBuffer<uint4> sdfWords : register(t8, space3);
// The look entries the records name (SdfMeshRegion.WriteEntries): draw i's own at entry i.
[[vk::binding(9, 3)]] StructuredBuffer<uint> sdfMeshEntries : register(t9, space3);
// The pass values the mesh module reads: every case's draw lies below the hit door's bound and its look entry below the
// staged entries' bound, a rejection counts nowhere, the view has no pose overlay (a zero slot count), so every slot reads
// its own row, no draw reads the world lanes, and the zero thinning viewer thins nothing.
struct MeshProbePass {
    uint meshDraws;
    uint meshEntries;
    uint4 poseOverlay;
    float4 worldLanes;
    float4 thinViewer;
};
static const MeshProbePass passGroup = { 0xFFFFFFFFu, 0xFFFFFFFFu, uint4(0u, 0u, 0u, 0u), float4(0.0, 0.0, 0.0, 0.0), float4(0.0, 0.0, 0.0, 0.0) };
void puckCountRejectedHit() {
}

#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-mesh.hlsli"

struct CaseIndex {
    [[vk::offset(0)]] uint index;
};
[[vk::push_constant]] ConstantBuffer<CaseIndex> caseIndex : register(b0, space4);

[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint slot = caseIndex.index;
    float4 hit = meshCases[(2u * slot)];
    float4 ray = meshCases[((2u * slot) + 1u)];
    uint draw = (uint)hit.w;
    uint triangleIndex = (uint)ray.w;

    float3 faceNormal;
    float curvature;
    int frameSlot;

    SdfMeshHit resolved;

    // A case the door rejects writes NaN, which no expected normal equals.
    meshResults[uint2(slot, 0u)] = (sdfMeshResolveHit(draw, triangleIndex, resolved)
        ? float4(sdfMeshSurfaceNormal(resolved, hit.xyz, ray.xyz, faceNormal, curvature, frameSlot), (float)sdfMeshMaterial(resolved))
        : asfloat(0x7FC00000u).xxxx);
}
