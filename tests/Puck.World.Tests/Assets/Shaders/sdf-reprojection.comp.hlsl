// Runs the production reprojection against explicit visibility records, mesh matrices and camera rows: the surface pass's
// motion for a record's hit (sdfMeshTriangleMotion), from the still bits the upload's kernel would write for the draws
// (sdfMeshStillBitsOf), then the preceding view's projection of the point it moves the hit to (sdfReprojectPoint).
[[vk::binding(0, 3)]] StructuredBuffer<uint> sdfMeshRegion : register(t0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<float4> sdfDynamicTransforms : register(t1, space3);
[[vk::binding(2, 3)]] StructuredBuffer<uint> sdfPreviousMeshTransforms : register(t2, space3);
[[vk::binding(3, 3)]] StructuredBuffer<uint> sdfVisibilityRecords : register(t3, space3);
[[vk::binding(4, 3)]] StructuredBuffer<float4> motionCases : register(t4, space3);
[[vk::binding(5, 3)]] [[vk::image_format("rgba32f")]] RWTexture2D<float4> motionResults : register(u5, space3);
[[vk::binding(6, 3)]] StructuredBuffer<float4> sdfPreviousDynamicTransforms : register(t6, space3);
[[vk::binding(7, 3)]] StructuredBuffer<uint> sdfFrameSampled : register(t7, space3);
// The draw records sit in the region buffer at the words the cases name; binding 8 is that buffer again.
[[vk::binding(8, 3)]] StructuredBuffer<uint> sdfMeshDraws : register(t8, space3);
// The mesh module's own tables (MeshModuleStandIns): every case's draw is rigid and unbent, so each pose word is
// SDF_MESH_UNPOSED, and the posed vertices and the program words (one zero word each) are read by no draw.
[[vk::binding(9, 3)]] StructuredBuffer<uint> sdfMeshPoseTable : register(t9, space3);
[[vk::binding(10, 3)]] StructuredBuffer<uint2> sdfMeshPosed : register(t10, space3);
[[vk::binding(11, 3)]] StructuredBuffer<uint4> sdfWords : register(t11, space3);
// The look entries the records name (SdfMeshRegion.WriteEntries): draw i's own at entry i.
[[vk::binding(12, 3)]] StructuredBuffer<uint> sdfMeshEntries : register(t12, space3);
// The mesh hit door's bound admits every case's draw and the look-entry bound every case's entry, a rejection counts
// nowhere, the zeroed pose overlay (a zero slot count) leaves every slot reading its own row, and the zero flow clock and
// lanes are read by no draw. CSMain zeroes it first: a static without an initializer is undefined in SPIR-V.
struct MotionPass {
    float4 previousView[6];
    uint meshDraws;
    uint meshEntries;
    uint temporal;
    uint4 poseOverlay;
    float flowClock;
    float4 previousFlowLanes;
    float4 worldLanes;
    float4 thinViewer;
    uint2 drawThinningFrame;
};
static MotionPass passGroup;
// No surface recording published thinning comparisons for these cases: the one-word stand-in holds no draw's word, so
// a thinned draw's size is compared from the case's own viewers (sdfMeshThinSizeChanged).
#define SDF_DRAW_THINNING_BUFFER sdfFrameSampled
// The still words of the four draws, one word: CSMain fills it as the still kernel would.
static uint sdfMeshDrawStill[1];
void puckCountRejectedHit() {
}
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-reprojection.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-reflection-answer.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-view-turn.hlsli"
#include "../../../../src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-mesh-still.hlsli"

[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    passGroup = (MotionPass)0;
    uint first = (7u * id.x);
    float4 samplePoint = motionCases[first];
    if (samplePoint.w == 2.0) {
        uint period = (uint)samplePoint.x;
        uint visited = 0u;
        uint mismatch = 0u;
        if (sdfReflectObserved(0xFFFF0000u) || !sdfReflectObserved(1u) || !sdfReflectObserved(0x100u)) { ++mismatch; }
        [loop] for (uint frame = 0u; frame < period; ++frame) {
            uint2 offset = sdfReflectCellOffset(frame, period, 2u);
            visited |= (1u << (offset.x + 2u * offset.y));
            if (any(offset != sdfReflectCellOffset(frame + period, period, 2u)) ||
                any(sdfReflectCellOffset(frame, period, 1u) != 0u)) { ++mismatch; }
        }
        // All four corners of all four block classes must have every neighbour
        // present together for each jitter phase within four cycles.
        [loop] for (uint phase = 0u; phase < period; ++phase) {
            [loop] for (uint corner = 0u; corner < 16u; ++corner) {
                uint2 tile = 16u + 8u * uint2(corner & 1u, (corner >> 1u) & 1u)
                    + 7u * uint2((corner >> 2u) & 1u, corner >> 3u);
                bool covered = false;
                [loop] for (uint cycle = 0u; cycle < 4u; ++cycle) {
                    bool full = true;
                    [unroll] for (uint tap = 0u; tap < 9u; ++tap) {
                        uint2 at = tile - 1u + uint2(tap % 3u, tap / 3u);
                        full = full && sdfViewsSampleTurn(at, cycle * period + phase, period);
                    }
                    covered = covered || full;
                }
                if (!covered) { ++mismatch; }
            }
        }
        motionResults[uint2(id.x, 0u)] = float4(float(visited), float(mismatch), 0.0, 1.0);
        return;
    }
    if (samplePoint.w != 0.0) {
        float3 normal = float3(0.0, 1.0, 0.0);
        float3 receiver = float3(sqrt(1.0 - (samplePoint.z * samplePoint.z)), samplePoint.z, 0.0);
        float3 a = float3(sqrt(1.0 - (samplePoint.y * samplePoint.y)), samplePoint.y, 0.0);
        float3 b = float3(sqrt(1.0 - (4.0 * samplePoint.y * samplePoint.y)), (2.0 * samplePoint.y), 0.0);

        motionResults[uint2(id.x, 0u)] = float4(
            sdfHistoryReceiverDistance(samplePoint.x, a, normal, receiver, 8192.0),
            sdfHistoryReceiverDistance((0.5 * samplePoint.x), b, normal, receiver, 8192.0),
            sdfHistoryReceiverDistance(samplePoint.x, a, normal, float3(1.0, 0.0, 0.0), 8192.0), 1.0);
        return;
    }
    passGroup.meshDraws = 0xFFFFFFFFu;
    passGroup.meshEntries = 0xFFFFFFFFu;
    for (uint row = 0u; row < 6u; row++) {
        passGroup.previousView[row] = motionCases[first + 1u + row];
    }
    sdfMeshDrawStill[0] = 0u;
    [unroll] for (uint draw = 0u; (draw < 4u); draw++) {
        sdfMeshDrawStill[0] |= (sdfMeshStillBitsOf(sdfMeshRecord(draw)) << (draw * SDF_MESH_STILL_BITS));
    }

    uint record = (SdfVisibilityWords * id.x);
    SdfVisibility visibility = sdfLoadVisibility(record);
    SdfMeshHit hit;
    float2 pixel = float2(0.0, 0.0);
    float t = 0.0;
    bool valid = false;

    if (sdfVisibilityHit(visibility) &&
        sdfMeshResolveHit(sdfVisibilitySource(visibility.identity), sdfVisibilityRecords[record + SdfVisibilityTriangleWord], hit)) {
        uint first = (3u * hit.triangleIndex);
        float3 a, b, c, na, nb, nc;
        float3 weights;
        float3 motion;

        sdfMeshWorldTriangle(hit.record, first, a, b, c, na, nb, nc);
        bool weighted = sdfMeshBarycentric(a, b, c, samplePoint.xyz, weights);

        if (sdfMeshTriangleMotion(hit.record, first, a, b, c, float4(weights, (weighted ? 1.0 : 0.0)), motion)) {
            valid = sdfReprojectPoint((samplePoint.xyz + motion), pixel, t);
        }
    }
    motionResults[uint2(id.x, 0u)] = float4(pixel, t, (valid ? 1.0 : 0.0));
}
