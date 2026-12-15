// What the mesh pass's vertex stage (passes/sdf-mesh.vert.hlsl) hands the mesh and glass fragment stages: the clip
// position, the clip plane's distance, the world position the fragment measures its ray parameter and forward depth to,
// the first triangle of the draw's level of detail, from which a fragment names the triangle it covers
// (sdfMeshRasterTriangle), and the draw. The includer's interface declares the pushed index, sdfMeshRegion and the work
// counters (isa/sdf-mesh.interface.hlsli), and includes frame/sdf-mesh.hlsli first.
//
// Every raster draw is indexed (SdfMeshOcclusion.RecordDraws): its indices are its level's in the mesh region, read
// from the draw's first index with no vertex offset, so a vertex stage's vertex id is the vertex the mesh's index names
// (sdfMeshWorldVertexOf) and a vertex shared by several triangles runs once where the hardware reuses it. A vertex
// belongs to no one triangle, so the triangle a fragment covers is its primitive id within the draw counted from the
// level's first triangle, which the vertex stage hands on flat.
#ifndef SDF_MESH_RASTER_HLSLI
#define SDF_MESH_RASTER_HLSLI

struct MeshRasterVertex {
    float4 position : SV_Position;
    float clip : SV_ClipDistance0;
    float3 world : WORLD;
    // First triangle, or the accumulation mode for a view's glass, whose first triangle is always zero.
    nointerpolation uint levelTriangle : MESHLEVELTRIANGLE;
    nointerpolation uint draw : MESHDRAW;
};

// GpuDrawIndirectCommand.Words: the words of one counted indirect draw's record, the identity first.
static const uint SdfMeshRasterCommandWords = 6u;

// The fixed case is common to main, glass and shadow rasterization. Its matrix rows
// are already in the record, so a vertex needs no pose table, bend, carry or clip reads.
float3 sdfMeshRasterPosition(uint record, uint vertex, out float clip) {
    [branch]
    if ((sdfMeshRecordWord(record + SDF_MESH_SELECTION_FLAGS_WORD) & SDF_MESH_AFFINE_ONLY_FLAG) != 0u) {
        float3 p = sdfMeshVertexPosition(sdfMeshVertexSection(record), vertex);
        float3x3 basis = float3x3(sdfMeshPoseRow(record), sdfMeshPoseRow(record + 3u), sdfMeshPoseRow(record + 6u));

        clip = 0.0;
        return mul(p, basis) + sdfMeshPoseRow(record + 9u);
    }
    float3 world = sdfMeshWorldPositionOf(record, vertex);

    clip = sdfMeshClipDistance(record, world);
    return world;
}

// The identity a vertex draws: the draw, with its level of detail from bit SDF_MESH_LEVEL_SHIFT up. Direct3D 12
// ExecuteIndirect pushes the command's identity word. Vulkan pushes a word base and reads the same word through DrawIndex,
// including the fixed multi-draw and single-slot fallbacks when native counting is unavailable. An instanced command's word
// names where its instances' identities stand (SdfMeshInstancedFlag), which the instance reads its own from.
uint sdfMeshRasterIdentity(uint drawId, uint instance) {
#ifdef __spirv__
    uint identity = sdfMeshIndirectCommands[pushedIndex.index + SdfMeshRasterCommandWords * drawId];
#else
    uint identity = pushedIndex.index;
#endif
    return (((identity & SdfMeshInstancedFlag) != 0u) ? sdfMeshIndirectCommands[(identity & ~SdfMeshInstancedFlag) + instance] : identity);
}
// The draw an identity names.
uint sdfMeshRasterDraw(uint identity) {
    return (identity & SdfMeshDrawMask);
}
// The first triangle of the level of detail an identity draws, among its mesh's levelled triangles.
uint sdfMeshRasterLevelTriangle(uint record, uint identity) {
    return (sdfMeshLevelIndex(record, (identity >> SDF_MESH_LEVEL_SHIFT)) / 3u);
}
// The triangle a fragment of a raster draw covers, among its mesh's levelled triangles: its primitive id within the draw
// past the level's first.
uint sdfMeshRasterTriangle(MeshRasterVertex input, uint primitive) {
    return (input.levelTriangle + primitive);
}

// A vertex stage's draw inputs, and its identity read from them (sdfMeshRasterIdentity).
#ifdef __spirv__
#define SDF_MESH_DRAW_INPUT , [[vk::builtin("DrawIndex")]] uint drawId : DRAWID, uint instance : SV_InstanceID
#define SDF_MESH_DRAW_IDENTITY() sdfMeshRasterIdentity(drawId, instance)
#else
#define SDF_MESH_DRAW_INPUT , uint instance : SV_InstanceID
#define SDF_MESH_DRAW_IDENTITY() sdfMeshRasterIdentity(0u, instance)
#endif

#endif
