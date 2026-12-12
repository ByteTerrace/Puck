#ifndef SDF_MESH_PREVIOUS_POSE_HLSLI
#define SDF_MESH_PREVIOUS_POSE_HLSLI
#include "sdf-mesh.hlsli"

float3 sdfMeshPreviousPoseRow(uint word) {
    return asfloat(uint3(sdfPreviousMeshTransforms[word], sdfPreviousMeshTransforms[(word + 1u)], sdfPreviousMeshTransforms[(word + 2u)]));
}

// The preceding consumed frame's pose. The compact table holds just the pose words. A draw riding its slot takes
// that slot's previous row through the same pose overlay as the current draw.
SdfMeshPose sdfMeshPreviousPoseOf(uint record) {
    uint word = ((record / SDF_MESH_DRAW_WORDS) * SDF_MESH_POSE_WORDS);
    int slot = asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD));
    if (slot != SDF_TRANSFORM_SLOT_NONE) {
        uint shown = sdfViewPoseSlot((uint)slot);
        return sdfMeshPoseOfRow(sdfPreviousDynamicTransforms[3u * shown], sdfPreviousDynamicTransforms[3u * shown + 1u],
            asfloat(sdfPreviousMeshTransforms[word + SDF_MESH_SCALE_WORD]));
    }
    return sdfMeshPoseOfRows(sdfMeshPreviousPoseRow(word), sdfMeshPreviousPoseRow(word + 3u), sdfMeshPreviousPoseRow(word + 6u), sdfMeshPreviousPoseRow(word + 9u));
}

#endif
