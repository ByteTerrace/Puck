// The pose kernel: every posed draw's vertices (a skin's or a displacement's, SdfMeshPosed) under the frame's transforms,
// through one pose set's overlay, into the posed vertices every reader of a vertex fetches (sdfMeshWorldVertexOf), so no
// raster stage or shaded pixel skins or displaces a vertex itself. The residency's upload dispatches it once a pose set,
// ahead of its shadows and of every view that binds its ring slot (SdfWorldTables' posed vertices).
//
// The pushed index holds the staged draws below SDF_MESH_LEVEL_SHIFT, the pose table's word of the job count, and the
// set above it. One group a job, rows of SDF_MESH_SELECTION_GROUPS_PER_ROW groups, one invocation a vertex of the job.
// The set's row, after the jobs, holds its overlay and its first vertex, which every slot this invocation reads goes
// through (SDF_POSE_OVERLAY) in place of a pass block's.
static uint4 sdfPoseSet;
#define SDF_POSE_OVERLAY sdfPoseSet
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-mesh.hlsli"

[numthreads(SDF_MESH_POSE_GROUP_SIZE, 1, 1)]
void CSMain(uint lane : SV_GroupIndex, uint3 group : SV_GroupID) {
    uint jobs = (pushedIndex.index & SdfMeshDrawMask);
    uint count = sdfMeshPoseTable[jobs];
    uint index = (group.x + (group.y * SDF_MESH_SELECTION_GROUPS_PER_ROW));

    if (index >= count) { return; }

    uint job = ((jobs + 1u) + (index * SDF_MESH_POSE_JOB_WORDS));

    if (lane >= sdfMeshPoseTable[job + 2u]) { return; }

    uint set = (((jobs + 1u) + (count * SDF_MESH_POSE_JOB_WORDS)) + (4u * (pushedIndex.index >> SDF_MESH_LEVEL_SHIFT)));

    sdfPoseSet = uint4(sdfMeshPoseTable[set], sdfMeshPoseTable[set + 1u], sdfMeshPoseTable[set + 2u], sdfMeshPoseTable[set + 3u]);

    float3 position, normal;
    sdfMeshDeformedVertexOf(sdfMeshRecord(sdfMeshPoseTable[job]), (sdfMeshPoseTable[job + 1u] + lane), position, normal);

    uint element = (3u * ((sdfPoseSet.w + sdfMeshPoseTable[job + 3u]) + lane));

    sdfMeshPosedRW[element] = asuint(position.xy);
    sdfMeshPosedRW[element + 1u] = uint2(asuint(position.z), asuint(normal.x));
    sdfMeshPosedRW[element + 2u] = asuint(normal.yz);
}
