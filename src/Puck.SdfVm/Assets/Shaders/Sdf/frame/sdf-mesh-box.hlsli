// A draw's world box, derived from its record and the look entry it names: the one reader of the box for the selection
// kernel (frame/sdf-mesh-selection.hlsli) and the glass raster (passes/sdf-mesh-glass.frag.hlsl), the GPU twin of
// SdfMeshRegion.ReadBox.
#ifndef FRAME_SDF_MESH_BOX_HLSLI
#define FRAME_SDF_MESH_BOX_HLSLI

// A draw's selection flags (SdfMeshRecord.SelectionFlagsWord): unboxed, glass, winding, dynamic, slot box, no shadow,
// preview, skin bound and the audience.
uint sdfSelectionFlags(uint record) {
    return sdfMeshRecordWord(record + SDF_MESH_SELECTION_FLAGS_WORD);
}
// Three of a record's words as a float3, from `word`.
float3 sdfSelectionVector(uint record, uint word) {
    return asfloat(uint3(sdfMeshRecordWord(record + word), sdfMeshRecordWord(record + word + 1u), sdfMeshRecordWord(record + word + 2u)));
}
// Three of a record's look entry's words as a float3, from `word`.
float3 sdfSelectionLookVector(uint record, uint word) {
    return asfloat(uint3(sdfMeshLookWord(record, word), sdfMeshLookWord(record, word + 1u), sdfMeshLookWord(record, word + 2u)));
}
// The most a pose's basis rows and a carry's scale lengthen an object-space distance: the square root of the
// Gershgorin bound on the largest eigenvalue of the rows' Gram matrix, times the carry's scale, as SdfMeshBox.StretchOf
// bounds it on the host. A mesh's error in object units is at most this many world units.
float sdfSelectionStretch(float3x3 basis, float carryScale) {
    float xy = abs(dot(basis[0], basis[1]));
    float xz = abs(dot(basis[0], basis[2]));
    float yz = abs(dot(basis[1], basis[2]));
    float largest = max((dot(basis[0], basis[0]) + xy) + xz, max((dot(basis[1], basis[1]) + xy) + yz, (dot(basis[2], basis[2]) + xz) + yz));
    return sqrt(largest) * abs(carryScale);
}
// A draw's world box and stretch, given its selection flags: a skinned draw's placed bound as its record holds it
// (SDF_MESH_SKIN_BOUND_FLAG), and any other's look entry's object box grown by its record's deformation (the uniform
// growth, then the joined box, then the bend's distance along X and Z: SdfMeshBox.ObjectBox) and placed through the pose
// and carry its vertices go through (sdfMeshPoseOf, sdfMeshCarryPoint), so the box is the parallelepiped the same linear
// map makes of the mesh's bounds and holds every vertex the map places, up to the rounding of the same operations, which
// every cull's margin covers. Meaningful only for a draw that draws (sdfMeshShows) and is not unboxed.
void sdfSelectionBox(uint record, uint flags, out float3 center, out float3 x, out float3 y, out float3 z, out float stretch) {
    if ((flags & SDF_MESH_SKIN_BOUND_FLAG) != 0u) {
        center = sdfSelectionVector(record, SDF_MESH_BOUND_WORD);
        x = sdfSelectionVector(record, SDF_MESH_BOUND_WORD + 3u);
        y = sdfSelectionVector(record, SDF_MESH_BOUND_WORD + 6u);
        z = sdfSelectionVector(record, SDF_MESH_BOUND_WORD + 9u);
        stretch = asfloat(sdfMeshRecordWord(record + SDF_MESH_BOUND_WORD + 12u));
        return;
    }
    float grow = asfloat(sdfMeshRecordWord(record + SDF_MESH_GROW_WORD));
    float bend = asfloat(sdfMeshRecordWord(record + SDF_MESH_BEND_WORD + 2u));
    float3 low = min(sdfSelectionLookVector(record, SDF_MESH_ENTRY_LOW_WORD) - grow, sdfSelectionVector(record, SDF_MESH_JOIN_LOW_WORD));
    float3 high = max(sdfSelectionLookVector(record, SDF_MESH_ENTRY_HIGH_WORD) + grow, sdfSelectionVector(record, SDF_MESH_JOIN_HIGH_WORD));
    float3 middle = (low + high) * 0.5;
    float3 extent = ((high - low) * 0.5) + float3(bend, 0.0, bend);
    SdfMeshPose pose = sdfMeshPoseOf(record);
    float carryScale = asfloat(sdfMeshRecordWord(record + SDF_MESH_CARRY_SCALE_WORD));
    center = sdfMeshCarryPoint(record, mul(middle, pose.basis) + pose.origin);
    x = sdfMeshCarryDirection(record, extent.x * pose.basis[0]) * carryScale;
    y = sdfMeshCarryDirection(record, extent.y * pose.basis[1]) * carryScale;
    z = sdfMeshCarryDirection(record, extent.z * pose.basis[2]) * carryScale;
    stretch = sdfSelectionStretch(pose.basis, carryScale);
}
// The reach of a box of half axes (x, y, z) along `axis`, a unit vector: its half extent along it.
float sdfSelectionRadius(float3 axis, float3 x, float3 y, float3 z) {
    return (abs(dot(axis, x)) + abs(dot(axis, y))) + abs(dot(axis, z));
}
#endif
