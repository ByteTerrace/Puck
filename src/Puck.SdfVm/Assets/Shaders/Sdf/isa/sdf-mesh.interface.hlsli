// Generated from shader interface 'sdf-mesh' (sha256/c9a43cc6798962dfc17e12bb58da188b7f9dd10175e2706b2ca43118dbd4254a). Regenerate it from the interface; never edit it.
#ifndef PUCK_SHADER_INTERFACE_SDF_MESH
#define PUCK_SHADER_INTERFACE_SDF_MESH

// The Pass group: descriptor set 3, register space 3.
struct SdfMeshPass {
    [[vk::offset(0)]] uint2 extent;
    [[vk::offset(8)]] float airLight;
    [[vk::offset(12)]] uint _pad12;
    [[vk::offset(16)]] float3 ambientObscurance;
    [[vk::offset(28)]] float aspectRatio;
    [[vk::offset(32)]] float curvatureCavity;
    [[vk::offset(36)]] float curvatureInk;
    [[vk::offset(40)]] uint _pad40;
    [[vk::offset(44)]] uint _pad44;
    [[vk::offset(48)]] float3 curvatureInkColor;
    [[vk::offset(60)]] float curvatureInkHigh;
    [[vk::offset(64)]] float curvatureInkLow;
    [[vk::offset(68)]] float curvatureRim;
    [[vk::offset(72)]] uint debugMode;
    [[vk::offset(76)]] uint _pad76;
    [[vk::offset(80)]] float4 debugOptions;
    [[vk::offset(96)]] uint disableAmbientOcclusion;
    [[vk::offset(100)]] uint disableSoftShadows;
    [[vk::offset(104)]] float2 displayPixels;
    [[vk::offset(112)]] float exposeShare;
    [[vk::offset(116)]] float exposure;
    [[vk::offset(120)]] float farDistance;
    [[vk::offset(124)]] uint _pad124;
    [[vk::offset(128)]] float4 fieldPlane;
    [[vk::offset(144)]] float4 fieldScope;
    [[vk::offset(160)]] float4 fieldStyle;
    [[vk::offset(176)]] float flowClock;
    [[vk::offset(180)]] uint frameLightCount;
    [[vk::offset(184)]] float2 frustumOffset;
    [[vk::offset(192)]] uint geometryOnly;
    [[vk::offset(196)]] uint gridFlags;
    [[vk::offset(200)]] float gridLineWidth;
    [[vk::offset(204)]] uint _pad204;
    [[vk::offset(208)]] float4 gridObjectFrame;
    [[vk::offset(224)]] float3 gridObjectOrigin;
    [[vk::offset(236)]] float gridObjectPatchRadius;
    [[vk::offset(240)]] float3 gridObjectPitch;
    [[vk::offset(252)]] float gridPlaneY;
    [[vk::offset(256)]] float4 gridWorldFrame;
    [[vk::offset(272)]] float3 gridWorldOrigin;
    [[vk::offset(284)]] uint _pad284;
    [[vk::offset(288)]] float3 gridWorldPitch;
    [[vk::offset(300)]] uint historyFrames;
    [[vk::offset(304)]] float2 historyTrail;
    [[vk::offset(312)]] uint2 imageExtent;
    [[vk::offset(320)]] float4 indirectApply;
    [[vk::offset(336)]] float indirectContact;
    [[vk::offset(340)]] uint _pad340;
    [[vk::offset(344)]] uint _pad344;
    [[vk::offset(348)]] uint _pad348;
    [[vk::offset(352)]] float4 indirectSourceGains;
    [[vk::offset(368)]] uint indirectSources;
    [[vk::offset(372)]] uint inkEdges;
    [[vk::offset(376)]] float2 jitter;
    [[vk::offset(384)]] uint lightCount;
    [[vk::offset(388)]] float lightScale;
    [[vk::offset(392)]] float localAdaptation;
    [[vk::offset(396)]] float localAdaptationRange;
    [[vk::offset(400)]] float localReflectance;
    [[vk::offset(404)]] uint meshDraws;
    [[vk::offset(408)]] uint2 meshIrradianceGeometry;
    [[vk::offset(416)]] int4 meshIrradianceLevels[3];
    [[vk::offset(464)]] float4 meshIrradianceSpacings[3];
    [[vk::offset(512)]] float4 meshShadowCascades[16];
    [[vk::offset(768)]] uint meshShadowCount;
    [[vk::offset(772)]] uint _pad772;
    [[vk::offset(776)]] uint _pad776;
    [[vk::offset(780)]] uint _pad780;
    [[vk::offset(784)]] float4 meshShadowParameters;
    [[vk::offset(800)]] uint4 meshShadowRoles;
    [[vk::offset(816)]] float4 meshShadowSlopes;
    [[vk::offset(832)]] uint4 meshShadowTexels;
    [[vk::offset(848)]] float4 meterLight[6];
    [[vk::offset(944)]] float meterLuminance;
    [[vk::offset(948)]] float nearDistance;
    [[vk::offset(952)]] uint occluderCount;
    [[vk::offset(956)]] uint _pad956;
    [[vk::offset(960)]] uint4 occluderMask;
    [[vk::offset(976)]] uint4 poseOverlay;
    [[vk::offset(992)]] float4 previousFlowLanes;
    [[vk::offset(1008)]] float4 previousView[6];
    [[vk::offset(1104)]] uint reflectionSteps;
    [[vk::offset(1108)]] uint screenCount;
    [[vk::offset(1112)]] float screenFidelity;
    [[vk::offset(1116)]] uint screenReflections;
    [[vk::offset(1120)]] float4 screenStandby;
    [[vk::offset(1136)]] float4 screenWindows[128];
    [[vk::offset(3184)]] uint4 shadeBinWidths;
    [[vk::offset(3200)]] uint4 shadeDefault;
    [[vk::offset(3216)]] float4 shadeDemand;
    [[vk::offset(3232)]] uint4 shadeIdentity[1];
    [[vk::offset(3248)]] uint shadePrograms;
    [[vk::offset(3252)]] uint shadeView;
    [[vk::offset(3256)]] uint shadowFadeCount;
    [[vk::offset(3260)]] uint _pad3260;
    [[vk::offset(3264)]] int4 shadowRoles;
    [[vk::offset(3280)]] uint shadowSlotCount;
    [[vk::offset(3284)]] uint _pad3284;
    [[vk::offset(3288)]] uint _pad3288;
    [[vk::offset(3292)]] uint _pad3292;
    [[vk::offset(3296)]] int4 shadowSlots;
    [[vk::offset(3312)]] float skyPeakLuminance;
    [[vk::offset(3316)]] uint _pad3316;
    [[vk::offset(3320)]] uint _pad3320;
    [[vk::offset(3324)]] uint _pad3324;
    [[vk::offset(3328)]] float3 stampFade;
    [[vk::offset(3340)]] float styleMode;
    [[vk::offset(3344)]] uint4 surfaceQuality;
    [[vk::offset(3360)]] float tanHalfFieldOfView;
    [[vk::offset(3364)]] uint temporal;
    [[vk::offset(3368)]] uint temporalMoved;
    [[vk::offset(3372)]] uint _pad3372;
    [[vk::offset(3376)]] float4 thinViewer;
    [[vk::offset(3392)]] uint viewBase;
    [[vk::offset(3396)]] uint _pad3396;
    [[vk::offset(3400)]] uint _pad3400;
    [[vk::offset(3404)]] uint _pad3404;
    [[vk::offset(3408)]] float4 viewClip;
    [[vk::offset(3424)]] float3 viewForward;
    [[vk::offset(3436)]] uint _pad3436;
    [[vk::offset(3440)]] float3 viewPosition;
    [[vk::offset(3452)]] uint _pad3452;
    [[vk::offset(3456)]] float3 viewRight;
    [[vk::offset(3468)]] uint _pad3468;
    [[vk::offset(3472)]] float3 viewUp;
    [[vk::offset(3484)]] uint viewportCount;
    [[vk::offset(3488)]] uint4 viewsRate;
    [[vk::offset(3504)]] uint workCounterRow;
    [[vk::offset(3508)]] uint workCounterRowDetail;
    [[vk::offset(3512)]] uint _pad3512;
    [[vk::offset(3516)]] uint _pad3516;
    [[vk::offset(3520)]] float4 worldLanes;
};
[[vk::binding(0, 3)]] ConstantBuffer<SdfMeshPass> passGroup : register(b0, space3);
[[vk::binding(1, 3)]] StructuredBuffer<uint> sdfMeshRegion : register(t1, space3);
[[vk::binding(2, 3)]] StructuredBuffer<float4> sdfDynamicTransforms : register(t2, space3);
[[vk::binding(3, 3)]] StructuredBuffer<uint> sdfFrameSampled : register(t3, space3);
[[vk::binding(4, 3)]] RWStructuredBuffer<uint> workCounters : register(u4, space3);
[[vk::binding(5, 3)]] StructuredBuffer<uint> sdfVisibilityRecords : register(t5, space3);
[[vk::binding(6, 3)]] RWStructuredBuffer<uint> sdfGlassSumsRW : register(u6, space3);
[[vk::binding(7, 3)]] RWStructuredBuffer<uint64_t> sdfGlassLayersRW : register(u7, space3);
[[vk::binding(8, 3)]] RWStructuredBuffer<uint> sdfGlassTilesRW : register(u8, space3);
[[vk::binding(9, 3)]] Texture2D<float4> meshVisibility : register(t9, space3);
[[vk::binding(10, 3)]] StructuredBuffer<uint4> sdfMeshOcclusionCandidates : register(t10, space3);
[[vk::binding(11, 3)]] RWStructuredBuffer<uint4> sdfMeshOcclusionVisibleRW : register(u11, space3);
[[vk::binding(12, 3)]] RWStructuredBuffer<uint> sdfMeshOcclusionDrawsRW : register(u12, space3);
[[vk::binding(13, 3)]] RWStructuredBuffer<uint> sdfMeshOcclusionCountsRW : register(u13, space3);
[[vk::binding(14, 3)]] RWStructuredBuffer<uint> sdfMeshOcclusionDepthRW : register(u14, space3);
[[vk::binding(15, 3)]] StructuredBuffer<uint> sdfMeshIndirectCommands : register(t15, space3);
[[vk::binding(16, 3)]] StructuredBuffer<uint4> sdfWords : register(t16, space3);
[[vk::binding(17, 3)]] StructuredBuffer<uint> sdfMeshDraws : register(t17, space3);
[[vk::binding(18, 3)]] StructuredBuffer<uint> sdfMeshPoseTable : register(t18, space3);
[[vk::binding(19, 3)]] StructuredBuffer<uint2> sdfMeshPosed : register(t19, space3);
[[vk::binding(20, 3)]] RWStructuredBuffer<uint2> sdfMeshPosedRW : register(u20, space3);

// The pushed index: Vulkan push constants at offset 0, Direct3D 12 root constants at register b0, space 4.
struct SdfMeshPushedIndex {
    [[vk::offset(0)]] uint index;
};
[[vk::push_constant]] ConstantBuffer<SdfMeshPushedIndex> pushedIndex : register(b0, space4);

// The pass's own work, added to its row of the node's kernel counters (GpuKernelCounters, which reads the rows
// back): each counted kind in GpuWork.KernelKinds order, march steps, texels written, sky evaluations, sky hashes,
// sky texture loads, shape evaluations, shape gradients, rejected mesh hits, light visits, face light visits, shade
// program operations and environment lookups, as a 64-bit count in two words, low word first. An interface
// declaring no work counters declares the same functions empty.
static const uint PuckWorkRowWords = 26u;
static const uint PuckWorkDisabledRow = 0xFFFFFFFFu;
static const uint PuckWorkStepsWord = 0u;
static const uint PuckWorkTexelsWord = 2u;
static const uint PuckWorkSkyWord = 4u;
static const uint PuckWorkSkyHashesWord = 6u;
static const uint PuckWorkSkyTextureLoadsWord = 8u;
static const uint PuckWorkShapesWord = 10u;
static const uint PuckWorkGradientsWord = 12u;
static const uint PuckWorkRejectedHitsWord = 14u;
static const uint PuckWorkLightsWord = 16u;
static const uint PuckWorkFaceLightsWord = 18u;
static const uint PuckWorkLightsWithoutResponseWord = 24u;
static const uint PuckWorkShadeOperationsWord = 20u;
static const uint PuckWorkEnvironmentLookupsWord = 22u;
// Adds to one count: the low word atomically, then the high word by one when that addition carries.
void puckAddWork(uint word, uint amount) {
    if (amount == 0u) {
        return;
    }

    uint before;

    InterlockedAdd(workCounters[word], amount, before);

    if (before > (0xFFFFFFFFu - amount)) {
        InterlockedAdd(workCounters[word + 1u], 1u);
    }
}
// Adds to one count of the pass's own row, or nothing while the pass counts nothing. The disabled row's scaled
// words wrap to indices just below the buffer, an out-of-bounds write a Vulkan device without robust buffer
// access faults on, so every lane's add to the pass row passes this door, which tests the row before scaling.
void puckAddRowWork(uint word, uint amount) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
    puckAddWork(((passGroup.workCounterRow * PuckWorkRowWords) + word), amount);
}
#if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
groupshared uint puckWorkGroupALo;
groupshared uint puckWorkGroupAHi;
groupshared uint puckWorkGroupBLo;
groupshared uint puckWorkGroupBHi;
groupshared uint puckWorkGroupLeader;
// Reduces two counters across a compute thread group in groupshared memory so each group issues at most one
// global atomic per non-zero counter word instead of one per wave. Every thread in the group must reach the call.
void puckAddGroupWork(uint wordA, uint a, uint wordB, uint b) {
    uint waveA = WaveActiveSum(a);
    uint waveB = WaveActiveSum(b);

    if (WaveIsFirstLane()) {
        uint ignored;

        InterlockedExchange(puckWorkGroupALo, 0u, ignored);
        InterlockedExchange(puckWorkGroupAHi, 0u, ignored);
        InterlockedExchange(puckWorkGroupBLo, 0u, ignored);
        InterlockedExchange(puckWorkGroupBHi, 0u, ignored);
        InterlockedExchange(puckWorkGroupLeader, 0u, ignored);
    }
    GroupMemoryBarrierWithGroupSync();

    bool leader = false;

    if (WaveIsFirstLane()) {
        uint prev;

        InterlockedAdd(puckWorkGroupLeader, 1u, prev);
        leader = (prev == 0u);
        if (waveA != 0u) {
            InterlockedAdd(puckWorkGroupALo, waveA, prev);
            if (prev > (0xFFFFFFFFu - waveA)) {
                InterlockedAdd(puckWorkGroupAHi, 1u);
            }
        }
        if (waveB != 0u) {
            InterlockedAdd(puckWorkGroupBLo, waveB, prev);
            if (prev > (0xFFFFFFFFu - waveB)) {
                InterlockedAdd(puckWorkGroupBHi, 1u);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    uint groupALo = 0u;
    uint groupAHi = 0u;
    uint groupBLo = 0u;
    uint groupBHi = 0u;

    if (leader) {
        groupALo = puckWorkGroupALo;
        groupAHi = puckWorkGroupAHi;
        groupBLo = puckWorkGroupBLo;
        groupBHi = puckWorkGroupBHi;
    }
    GroupMemoryBarrierWithGroupSync();

    if (leader) {
        puckAddWork(wordA, groupALo);
        if (groupAHi != 0u) {
            InterlockedAdd(workCounters[wordA + 1u], groupAHi);
        }
        puckAddWork(wordB, groupBLo);
        if (groupBHi != 0u) {
            InterlockedAdd(workCounters[wordB + 1u], groupBHi);
        }
    }
}
#endif
// Adds an invocation's march steps and texels written to its pass's row: skips uniformly when counting is
// disabled, otherwise reduces across the compute thread group in groupshared memory and adds once per group.
void puckCountWork(uint steps, uint texels) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
#if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
    uint row = (passGroup.workCounterRow * PuckWorkRowWords);

    puckAddGroupWork((row + PuckWorkStepsWord), steps, (row + PuckWorkTexelsWord), texels);
#endif
}
// Named rows are disjoint from the plain pass row; the ledger sums both once the submission completes.
// The active lanes may name different rows (divergent layer evaluation): each distinct row among them in turn
// sums its lanes' counts across the wave, and that row's first lane adds each sum, so a wave adds once a row
// rather than once a lane. Every active lane stays in the loop, whose exit is a wave-uniform value: the waterfall
// form (loop until WaveReadLaneFirst(detail) == detail, then break) leaves the other lanes in a loop with no side
// effect, which DXC's -O3 assumes terminates, so it deletes the test and every lane adds into the first lane's row.
// Each visit retires at least the lane holding the least pending row, so a wave's lanes are all retired within
// WaveGetLaneCount() visits however the device groups them; the count bounds the loop on that alone, so it ends on
// any device, whatever its wave width and whether or not its wave operations meet the lanes the code expects.
void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
    if (passGroup.workCounterRowDetail == 0u) {
        return;
    }
    bool pending = true;
    uint visits = WaveGetLaneCount();

    [loop] for (uint visit = 0u; (visit < visits); visit++) {
        uint next = WaveActiveMin(pending ? detail : 0xFFFFFFFFu);

        if (next == 0xFFFFFFFFu) {
            break;
        }

        bool mine = (pending && (detail == next));
        uint waveSteps = WaveActiveSum(mine ? steps : 0u);
        uint waveTexels = WaveActiveSum(mine ? texels : 0u);
        uint waveEvaluations = WaveActiveSum(mine ? evaluations : 0u);
        uint waveHashes = WaveActiveSum(mine ? hashes : 0u);
        uint waveLoads = WaveActiveSum(mine ? loads : 0u);

        if (WaveIsFirstLane()) {
            uint row = ((passGroup.workCounterRowDetail + next) * PuckWorkRowWords);
            puckAddWork((row + PuckWorkStepsWord), waveSteps);
            puckAddWork((row + PuckWorkTexelsWord), waveTexels);
            puckAddWork((row + PuckWorkSkyWord), waveEvaluations);
            puckAddWork((row + PuckWorkSkyHashesWord), waveHashes);
            puckAddWork((row + PuckWorkSkyTextureLoadsWord), waveLoads);
        }
        pending = (pending && !mine);
    }
}
void puckCountShapes(uint shapes, uint gradients) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
#if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
    uint row = (passGroup.workCounterRow * PuckWorkRowWords);

    puckAddGroupWork((row + PuckWorkShapesWord), shapes, (row + PuckWorkGradientsWord), gradients);
#endif
}
// Adds a fragment's march steps and texels written to its pass's row: skips uniformly when counting is disabled,
// otherwise the wave sums its lanes that are not helper lanes, and the first of them adds each sum. A helper
// lane counts nothing and never adds, whether or not the backend lets it take part in wave operations, since its
// atomics have no effect.
void puckCountFragmentWork(uint steps, uint texels) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
    bool counting = !IsHelperLane();
    uint waveSteps = WaveActiveSum(counting ? steps : 0u);
    uint waveTexels = WaveActiveSum(counting ? texels : 0u);

    if (counting && (WavePrefixCountBits(counting) == 0u)) {
        puckAddRowWork(PuckWorkStepsWord, waveSteps);
        puckAddRowWork(PuckWorkTexelsWord, waveTexels);
    }
}
// Adds one hit the mesh hit door rejected to its pass's row, from the rejecting lane alone: a rejection is rare
// and may sit in divergent control flow, so it takes no wave operation.
void puckCountRejectedHit() {
    puckAddRowWork(PuckWorkRejectedHitsWord, 1u);
}
// Adds the shade program operations and cached environment lookups a lane's shading made to its pass's row: both
// sit in divergent shading, so the lane accumulates them and the wave sums them here, and the first lane adds the
// sums. Every lane of the wave must reach the call.
void puckCountShading(uint operations, uint lookups) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
    uint waveOperations = WaveActiveSum(operations);
    uint waveLookups = WaveActiveSum(lookups);

    if (WaveIsFirstLane()) {
        puckAddRowWork(PuckWorkShadeOperationsWord, waveOperations);
        puckAddRowWork(PuckWorkEnvironmentLookupsWord, waveLookups);
    }
}
// Adds the lights a lane's shading walks visited, and the face lights among them, to its pass's row: the wave
// sums its lanes and the first adds the sums. Every lane of the wave must reach the call.
void puckCountLights(uint visits, uint faces, uint withoutResponse) {
    if (passGroup.workCounterRow == PuckWorkDisabledRow) {
        return;
    }
    uint waveVisits = WaveActiveSum(visits);
    uint waveFaces = WaveActiveSum(faces);
    uint waveWithoutResponse = WaveActiveSum(withoutResponse);

    if (WaveIsFirstLane()) {
        puckAddRowWork(PuckWorkLightsWord, waveVisits);
        puckAddRowWork(PuckWorkFaceLightsWord, waveFaces);
        puckAddRowWork(PuckWorkLightsWithoutResponseWord, waveWithoutResponse);
    }
}

#endif // PUCK_SHADER_INTERFACE_SDF_MESH
