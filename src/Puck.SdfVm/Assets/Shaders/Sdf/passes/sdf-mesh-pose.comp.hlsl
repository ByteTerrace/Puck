// The pose kernel: the posed vertices of the posed draws whose inputs moved since the bound buffer last held them (a
// skin's or a displacement's, SdfMeshPosed), under the frame's transforms, through one pose set's overlay, into the posed
// vertices every reader of a vertex fetches (sdfMeshWorldVertexOf), so no raster stage or shaded pixel skins or displaces
// a vertex itself. The residency's upload dispatches it once a pose set, ahead of its shadows and of every view that binds
// its ring slot, for the jobs it wrote (SdfWorldTables' posed vertices, SdfMeshPosedRows).
//
// The pushed index holds the pose table's header word below SDF_MESH_LEVEL_SHIFT and the set above it. The header holds
// the job count and the word the jobs start at; the flow follows it, then the sets' rows. One group a job, rows of
// SDF_MESH_SELECTION_GROUPS_PER_ROW groups, one invocation a vertex of the job, or a bent draw of a job of bent draws
// (SDF_MESH_POSE_BEND_JOB), whose lean it samples once at the draw's root under the flow. The set's row holds its overlay
// and its first place, which every slot this invocation reads goes through (SDF_POSE_OVERLAY) in place of a pass block's.
static uint4 sdfPoseSet;
// The flow's padding words the pose audit uses: the stamps' first pair in the posed vertices (zero while disarmed), then
// the upload that stamps (SdfMeshPosed.StampBaseWord).
#define SDF_MESH_POSE_STAMP_BASE_WORD 10u
#define SDF_POSE_OVERLAY sdfPoseSet
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-mesh-previous-pose.hlsli"

SdfMeshBendPose sdfPosedLean(uint record, SdfMeshPose pose, uint flow) {
    float4 lanes = asfloat(uint4(sdfMeshPoseTable[flow + 1u], sdfMeshPoseTable[flow + 2u], sdfMeshPoseTable[flow + 3u], sdfMeshPoseTable[flow + 4u]));

    return sdfMeshBendOf(record, pose, asfloat(sdfMeshPoseTable[flow]), lanes);
}

[numthreads(SDF_MESH_POSE_GROUP_SIZE, 1, 1)]
void CSMain(uint lane : SV_GroupIndex, uint3 group : SV_GroupID) {
    uint header = (pushedIndex.index & SdfMeshDrawMask);
    uint count = sdfMeshPoseTable[header];
    uint index = (group.x + (group.y * SDF_MESH_SELECTION_GROUPS_PER_ROW));

    if (index >= count) { return; }

    uint flow = (header + SDF_MESH_POSE_HEADER_WORDS);
    uint priorFlow = (flow + SDF_MESH_POSE_FLOW_INPUT_WORDS);
    uint poseSet = (pushedIndex.index >> SDF_MESH_LEVEL_SHIFT);
    // The pose audit's check (world.mesh.posed): a stamp word with its top bit set names a check of the places the jobs
    // name, which recomputes each vertex and stamps how far the stored one lies from it, writing no vertex.
    bool checking = ((sdfMeshPoseTable[flow + SDF_MESH_POSE_STAMP_BASE_WORD + 1u] & 0x80000000u) != 0u);
    if (and(and(and((index == 0u), (lane == 0u)), (poseSet == 0u)), !checking)) {
        // Every bent row takes a new revision when this flow changes. The upload's read barrier orders the header
        // and every updated row together, including when the standing ring writes its old buffer in place.
        sdfMeshPosedRW[0u] = uint2(sdfMeshPoseTable[priorFlow], sdfMeshPoseTable[priorFlow + 1u]);
        sdfMeshPosedRW[1u] = uint2(sdfMeshPoseTable[priorFlow + 2u], sdfMeshPoseTable[priorFlow + 3u]);
        sdfMeshPosedRW[2u] = uint2(sdfMeshPoseTable[priorFlow + 4u], 0u);
    }
    uint job = (sdfMeshPoseTable[header + 1u] + (index * SDF_MESH_POSE_JOB_WORDS));

    if (lane >= sdfMeshPoseTable[job + 2u]) { return; }

    uint set = ((flow + SDF_MESH_POSE_FLOW_WORDS) + (4u * poseSet));

    sdfPoseSet = uint4(sdfMeshPoseTable[set], sdfMeshPoseTable[set + 1u], sdfMeshPoseTable[set + 2u], sdfMeshPoseTable[set + 3u]);

    if (and(checking, (sdfMeshPoseTable[job + 1u] == SDF_MESH_POSE_BEND_JOB))) { return; }
    if (sdfMeshPoseTable[job + 1u] == SDF_MESH_POSE_BEND_JOB) {
        uint record = sdfMeshRecord(sdfMeshPoseTable[job] + lane);
        uint place = sdfMeshPosedElement((sdfPoseSet.w + sdfMeshPoseTable[job + 3u]) + lane);
        SdfMeshBendPose bend = sdfPosedLean(record, sdfMeshPoseOf(record), flow);
        SdfMeshBendPose prior = sdfPosedLean(record, sdfMeshPreviousPoseOf(record), priorFlow);

        sdfMeshPosedRW[place] = asuint(bend.reach);
        sdfMeshPosedRW[place + 1u] = asuint(prior.reach);
        return;
    }

    float3 position, normal;
    sdfMeshDeformedVertexOf(sdfMeshRecord(sdfMeshPoseTable[job]), (sdfMeshPoseTable[job + 1u] + lane), position, normal);

    uint element = sdfMeshPosedElement((sdfPoseSet.w + sdfMeshPoseTable[job + 3u]) + lane);
    uint stampBase = sdfMeshPoseTable[flow + SDF_MESH_POSE_STAMP_BASE_WORD];

    if (checking) {
        if (and((stampBase != 0u), (poseSet == 0u))) {
            uint2 low = sdfMeshPosedRW[element];
            float3 stored = asfloat(uint3(low, sdfMeshPosedRW[element + 1u].x));

            sdfMeshPosedRW[(stampBase + sdfMeshPoseTable[job + 3u]) + lane] = uint2(sdfMeshPoseTable[job], asuint(length(stored - position)));
        }
        return;
    }
    sdfMeshPosedRW[element] = asuint(position.xy);
    sdfMeshPosedRW[element + 1u] = uint2(asuint(position.z), sdfOctPackSigned16(normal, SDF_MESH_VERTEX_NORMAL_SCALE));
    // The pose audit's stamps (world.mesh.posed): while the flow's stamp base is set, each place of the first set records
    // the row that posed it and the upload, past every set's vertices, so a readback can name who wrote a fetched place.
    if ((stampBase != 0u) && (poseSet == 0u)) {
        sdfMeshPosedRW[(stampBase + sdfMeshPoseTable[job + 3u]) + lane] = uint2(sdfMeshPoseTable[job], sdfMeshPoseTable[flow + SDF_MESH_POSE_STAMP_BASE_WORD + 1u]);
    }
}
