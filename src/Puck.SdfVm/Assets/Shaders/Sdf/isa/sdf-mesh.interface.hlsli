// Generated from shader interface 'sdf-mesh' (sha256/44ba3e9247abbc74b3b95e28fd0a9d4420f85a604860030707ddef69fa20f25c). Regenerate it from the interface; never edit it.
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
    [[vk::offset(100)]] uint disableScreenLights;
    [[vk::offset(104)]] uint disableSoftShadows;
    [[vk::offset(108)]] uint _pad108;
    [[vk::offset(112)]] float2 displayPixels;
    [[vk::offset(120)]] float exposeShare;
    [[vk::offset(124)]] float exposure;
    [[vk::offset(128)]] float farDistance;
    [[vk::offset(132)]] uint _pad132;
    [[vk::offset(136)]] uint _pad136;
    [[vk::offset(140)]] uint _pad140;
    [[vk::offset(144)]] float4 fieldPlane;
    [[vk::offset(160)]] float4 fieldScope;
    [[vk::offset(176)]] float4 fieldStyle;
    [[vk::offset(192)]] float flowClock;
    [[vk::offset(196)]] uint frameLightCount;
    [[vk::offset(200)]] float2 frustumOffset;
    [[vk::offset(208)]] uint geometryOnly;
    [[vk::offset(212)]] uint gridFlags;
    [[vk::offset(216)]] float gridLineWidth;
    [[vk::offset(220)]] uint _pad220;
    [[vk::offset(224)]] float4 gridObjectFrame;
    [[vk::offset(240)]] float3 gridObjectOrigin;
    [[vk::offset(252)]] float gridObjectPatchRadius;
    [[vk::offset(256)]] float3 gridObjectPitch;
    [[vk::offset(268)]] float gridPlaneY;
    [[vk::offset(272)]] float4 gridWorldFrame;
    [[vk::offset(288)]] float3 gridWorldOrigin;
    [[vk::offset(300)]] uint _pad300;
    [[vk::offset(304)]] float3 gridWorldPitch;
    [[vk::offset(316)]] uint historyFrames;
    [[vk::offset(320)]] float2 historyTrail;
    [[vk::offset(328)]] uint2 imageExtent;
    [[vk::offset(336)]] float4 indirectApply;
    [[vk::offset(352)]] float indirectContact;
    [[vk::offset(356)]] uint _pad356;
    [[vk::offset(360)]] uint _pad360;
    [[vk::offset(364)]] uint _pad364;
    [[vk::offset(368)]] float4 indirectSourceGains;
    [[vk::offset(384)]] uint indirectSources;
    [[vk::offset(388)]] uint inkEdges;
    [[vk::offset(392)]] float2 jitter;
    [[vk::offset(400)]] uint lightCount;
    [[vk::offset(404)]] float lightScale;
    [[vk::offset(408)]] float localAdaptation;
    [[vk::offset(412)]] uint meshDraws;
    [[vk::offset(416)]] uint2 meshIrradianceGeometry;
    [[vk::offset(424)]] uint _pad424;
    [[vk::offset(428)]] uint _pad428;
    [[vk::offset(432)]] int4 meshIrradianceLevels[3];
    [[vk::offset(480)]] float4 meshIrradianceSpacings[3];
    [[vk::offset(528)]] float4 meshShadowCascades[16];
    [[vk::offset(784)]] uint meshShadowCount;
    [[vk::offset(788)]] uint _pad788;
    [[vk::offset(792)]] uint _pad792;
    [[vk::offset(796)]] uint _pad796;
    [[vk::offset(800)]] float4 meshShadowParameters;
    [[vk::offset(816)]] uint4 meshShadowRoles;
    [[vk::offset(832)]] float4 meshShadowSlopes;
    [[vk::offset(848)]] uint4 meshShadowTexels;
    [[vk::offset(864)]] float4 meterLight[6];
    [[vk::offset(960)]] float meterLuminance;
    [[vk::offset(964)]] float nearDistance;
    [[vk::offset(968)]] uint occluderCount;
    [[vk::offset(972)]] uint _pad972;
    [[vk::offset(976)]] uint4 occluderMask;
    [[vk::offset(992)]] uint4 poseOverlay;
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
    [[vk::offset(3340)]] uint _pad3340;
    [[vk::offset(3344)]] uint4 surfaceQuality;
    [[vk::offset(3360)]] float tanHalfFieldOfView;
    [[vk::offset(3364)]] uint temporal;
    [[vk::offset(3368)]] uint temporalMoved;
    [[vk::offset(3372)]] float toonMode;
    [[vk::offset(3376)]] uint viewBase;
    [[vk::offset(3380)]] uint _pad3380;
    [[vk::offset(3384)]] uint _pad3384;
    [[vk::offset(3388)]] uint _pad3388;
    [[vk::offset(3392)]] float4 viewClip;
    [[vk::offset(3408)]] float3 viewForward;
    [[vk::offset(3420)]] uint _pad3420;
    [[vk::offset(3424)]] float3 viewPosition;
    [[vk::offset(3436)]] uint _pad3436;
    [[vk::offset(3440)]] float3 viewRight;
    [[vk::offset(3452)]] uint _pad3452;
    [[vk::offset(3456)]] float3 viewUp;
    [[vk::offset(3468)]] uint viewportCount;
    [[vk::offset(3472)]] uint4 viewsRate;
    [[vk::offset(3488)]] uint workCounterRow;
    [[vk::offset(3492)]] uint workCounterRowDetail;
    [[vk::offset(3496)]] uint _pad3496;
    [[vk::offset(3500)]] uint _pad3500;
    [[vk::offset(3504)]] float4 worldLanes;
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
// rather than once a lane.
void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
    if (passGroup.workCounterRowDetail == 0u) {
        return;
    }
    [loop] for (;;) {
        if (WaveReadLaneFirst(detail) == detail) {
            uint waveSteps = WaveActiveSum(steps);
            uint waveTexels = WaveActiveSum(texels);
            uint waveEvaluations = WaveActiveSum(evaluations);
            uint waveHashes = WaveActiveSum(hashes);
            uint waveLoads = WaveActiveSum(loads);

            if (WaveIsFirstLane()) {
                uint row = ((passGroup.workCounterRowDetail + detail) * PuckWorkRowWords);
                puckAddWork((row + PuckWorkStepsWord), waveSteps);
                puckAddWork((row + PuckWorkTexelsWord), waveTexels);
                puckAddWork((row + PuckWorkSkyWord), waveEvaluations);
                puckAddWork((row + PuckWorkSkyHashesWord), waveHashes);
                puckAddWork((row + PuckWorkSkyTextureLoadsWord), waveLoads);
            }
            break;
        }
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
