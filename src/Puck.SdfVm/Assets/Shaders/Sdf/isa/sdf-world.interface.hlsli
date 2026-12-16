// Generated from shader interface 'sdf-world' (sha256/5c37ad9cdb98efe4ec54f39631a799288110a3ae1023fdafb15795517b7f4cb2). Regenerate it from the interface; never edit it.
#ifndef PUCK_SHADER_INTERFACE_SDF_WORLD
#define PUCK_SHADER_INTERFACE_SDF_WORLD

struct SdfLight {
    [[vk::offset(0)]] float3 Direction;
    [[vk::offset(12)]] float Weight;
    [[vk::offset(16)]] float3 Color;
    [[vk::offset(28)]] uint Kind;
    [[vk::offset(32)]] float Param;
    [[vk::offset(36)]] uint Shadows;
    [[vk::offset(40)]] int DynamicSlot;
    [[vk::offset(44)]] float Bounce;
    [[vk::offset(48)]] float3 SpotAxis;
    [[vk::offset(60)]] float SpotOffset;
};

struct SdfSkyBlock {
    [[vk::offset(0)]] uint AirFlags;
    [[vk::offset(4)]] uint LayerCount;
    [[vk::offset(8)]] float Ambient;
    [[vk::offset(12)]] uint Quality;
    [[vk::offset(16)]] float3 FrameRight;
    [[vk::offset(28)]] uint BaseRun;
    [[vk::offset(32)]] float3 FrameUp;
    [[vk::offset(44)]] uint UpperRuns;
    [[vk::offset(48)]] float3 FrameForward;
    [[vk::offset(60)]] float Reflection;
    [[vk::offset(64)]] uint AirLightCount;
    [[vk::offset(68)]] float FogExtinction;
    [[vk::offset(72)]] float FogBase;
    [[vk::offset(76)]] float FogFalloff;
    [[vk::offset(80)]] float3 FogColor;
    [[vk::offset(92)]] float MediumExtinction;
    [[vk::offset(96)]] float3 MediumColor;
    [[vk::offset(108)]] float MediumSurface;
    [[vk::offset(112)]] float HazeExtinction;
    [[vk::offset(116)]] float HazeBase;
    [[vk::offset(120)]] float HazeFalloff;
    [[vk::offset(124)]] float HazeAnisotropy;
    [[vk::offset(128)]] float3 AirLight0Direction;
    [[vk::offset(140)]] float FogAnisotropy;
    [[vk::offset(144)]] float3 AirLight0Radiance;
    [[vk::offset(156)]] uint _pad156;
    [[vk::offset(160)]] float3 AirLight1Direction;
    [[vk::offset(172)]] uint _pad172;
    [[vk::offset(176)]] float3 AirLight1Radiance;
    [[vk::offset(188)]] uint _pad188;
    [[vk::offset(192)]] float3 AirLight2Direction;
    [[vk::offset(204)]] uint _pad204;
    [[vk::offset(208)]] float3 AirLight2Radiance;
    [[vk::offset(220)]] uint _pad220;
    [[vk::offset(224)]] float3 AirLight3Direction;
    [[vk::offset(236)]] uint _pad236;
    [[vk::offset(240)]] float3 AirLight3Radiance;
    [[vk::offset(252)]] uint _pad252;
};

struct SdfSkyLayer {
    [[vk::offset(0)]] uint Kind;
    [[vk::offset(4)]] uint Blend;
    [[vk::offset(8)]] uint Detail;
    [[vk::offset(12)]] uint Visibility;
    [[vk::offset(16)]] float Opacity;
    [[vk::offset(20)]] uint Mask;
    [[vk::offset(24)]] float MaskSoftness;
    [[vk::offset(28)]] float Phase;
    [[vk::offset(32)]] float4 MaskBand;
    [[vk::offset(48)]] float4 Rotation;
    [[vk::offset(64)]] float4 P0;
    [[vk::offset(80)]] float4 P1;
    [[vk::offset(96)]] float4 P2;
    [[vk::offset(112)]] float4 P3;
    [[vk::offset(128)]] float4 P4;
    [[vk::offset(144)]] float4 P5;
    [[vk::offset(160)]] float4 P6;
    [[vk::offset(176)]] float4 P7;
};

struct SdfShadowHandoff {
    [[vk::offset(0)]] int Outgoing;
    [[vk::offset(4)]] int Incoming;
    [[vk::offset(8)]] int Slot;
    [[vk::offset(12)]] float Weight;
};

struct SdfOccluder {
    [[vk::offset(0)]] float3 Center;
    [[vk::offset(12)]] float Strength;
    [[vk::offset(16)]] float3 AxisX;
    [[vk::offset(28)]] uint Shape;
    [[vk::offset(32)]] float3 AxisY;
    [[vk::offset(44)]] float Radius;
    [[vk::offset(48)]] float3 AxisZ;
    [[vk::offset(60)]] float Reach;
    [[vk::offset(64)]] float Shadow;
    [[vk::offset(68)]] float Softness;
    [[vk::offset(72)]] int OwnSlot;
    [[vk::offset(76)]] uint OwnSlots;
};

// The Frame group: descriptor set 0, register space 0.
struct SdfWorldFrame {
    [[vk::offset(0)]] float2 pointer;
    [[vk::offset(8)]] uint2 tick;
    [[vk::offset(16)]] float time;
    [[vk::offset(20)]] float timeDelta;
    [[vk::offset(24)]] uint frame;
    [[vk::offset(28)]] uint tickRate;
    [[vk::offset(32)]] uint pointerDown;
};
[[vk::binding(0, 0)]] ConstantBuffer<SdfWorldFrame> frameGroup : register(b0, space0);

// The World group: descriptor set 1, register space 1.
[[vk::binding(0, 1)]] StructuredBuffer<uint4> sdfWords : register(t0, space1);
[[vk::binding(1, 1)]] StructuredBuffer<float4> sdfDynamicTransforms : register(t1, space1);
[[vk::binding(2, 1)]] StructuredBuffer<uint> sdfSampledValues : register(t2, space1);
[[vk::binding(3, 1)]] StructuredBuffer<float4> sdfMeshBakePoints : register(t3, space1);
[[vk::binding(4, 1)]] Texture2D<float4> sdfGlyphAtlas : register(t4, space1);
[[vk::binding(5, 1)]] SamplerState samplers[2] : register(s5, space1);
[[vk::binding(7, 1)]] StructuredBuffer<float4> sdfPreviousDynamicTransforms : register(t7, space1);
[[vk::binding(8, 1)]] StructuredBuffer<uint> sdfPreviousMeshTransforms : register(t8, space1);
[[vk::binding(9, 1)]] StructuredBuffer<float4> screenSurfaces : register(t9, space1);
[[vk::binding(10, 1)]] StructuredBuffer<float4> screenMappings : register(t10, space1);
[[vk::binding(11, 1)]] StructuredBuffer<float4> sdfScreenLights : register(t11, space1);
[[vk::binding(12, 1)]] StructuredBuffer<uint4> sdfDecalCells : register(t12, space1);
[[vk::binding(13, 1)]] StructuredBuffer<float4> sdfVolumes : register(t13, space1);
[[vk::binding(14, 1)]] StructuredBuffer<uint> sdfMeshRegion : register(t14, space1);
[[vk::binding(15, 1)]] StructuredBuffer<uint> sdfMeshIrradiance : register(t15, space1);
[[vk::binding(16, 1)]] StructuredBuffer<uint> sdfFrameSampled : register(t16, space1);
[[vk::binding(17, 1)]] StructuredBuffer<uint> sdfMeshDraws : register(t17, space1);
[[vk::binding(18, 1)]] StructuredBuffer<uint> sdfMeshIrradianceLights : register(t18, space1);
[[vk::binding(19, 1)]] StructuredBuffer<SdfLight> sdfLightsLayout27ca437eafcfb2ef7e652cdc81f326face73209e6adffa61f04dffc997d7c8c5 : register(t19, space1);
#define sdfLights sdfLightsLayout27ca437eafcfb2ef7e652cdc81f326face73209e6adffa61f04dffc997d7c8c5
[[vk::binding(20, 1)]] StructuredBuffer<SdfSkyBlock> sdfSkyLayoutfdef00bee49d9d72862c99f6620825913262775e3be134143ddefc291414f0b1 : register(t20, space1);
#define sdfSky sdfSkyLayoutfdef00bee49d9d72862c99f6620825913262775e3be134143ddefc291414f0b1
[[vk::binding(21, 1)]] StructuredBuffer<SdfSkyLayer> sdfSkyLayersLayoutb8b05e94adeef57d901b9217964b288f590ab8e7f74318d31922800728b169a8 : register(t21, space1);
#define sdfSkyLayers sdfSkyLayersLayoutb8b05e94adeef57d901b9217964b288f590ab8e7f74318d31922800728b169a8
[[vk::binding(22, 1)]] StructuredBuffer<float4> sdfSkyCoefficients : register(t22, space1);
[[vk::binding(23, 1)]] StructuredBuffer<SdfShadowHandoff> sdfShadowHandoffsLayout981efb60b212c94dac2862f0fb486ea3aaed2504fac947a2a5d6ffc91403e13e : register(t23, space1);
#define sdfShadowHandoffs sdfShadowHandoffsLayout981efb60b212c94dac2862f0fb486ea3aaed2504fac947a2a5d6ffc91403e13e
[[vk::binding(24, 1)]] StructuredBuffer<uint2> sdfSkyEnvironment : register(t24, space1);
[[vk::binding(25, 1)]] StructuredBuffer<float4> sdfFieldEntries : register(t25, space1);
[[vk::binding(26, 1)]] StructuredBuffer<SdfOccluder> sdfOccludersLayout1ee5b9129421340ef17acf996aed0e8e75902434e1e044ca975870520f7526fb : register(t26, space1);
#define sdfOccluders sdfOccludersLayout1ee5b9129421340ef17acf996aed0e8e75902434e1e044ca975870520f7526fb
[[vk::binding(27, 1)]] StructuredBuffer<uint> sdfLightGrid : register(t27, space1);
[[vk::binding(28, 1)]] StructuredBuffer<uint> sdfMeshPoseTable : register(t28, space1);
[[vk::binding(29, 1)]] StructuredBuffer<uint2> sdfMeshPosed : register(t29, space1);
[[vk::binding(30, 1)]] StructuredBuffer<uint> sdfMeshDrawStill : register(t30, space1);
[[vk::binding(31, 1)]] StructuredBuffer<uint> sdfMeshEntries : register(t31, space1);

// The Pass group: descriptor set 3, register space 3.
struct SdfWorldPass {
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
    [[vk::offset(96)]] uint4 directionalLightMask;
    [[vk::offset(112)]] uint disableAmbientOcclusion;
    [[vk::offset(116)]] uint disableSoftShadows;
    [[vk::offset(120)]] float2 displayPixels;
    [[vk::offset(128)]] uint2 drawThinningFrame;
    [[vk::offset(136)]] float exposeShare;
    [[vk::offset(140)]] float exposure;
    [[vk::offset(144)]] float farDistance;
    [[vk::offset(148)]] uint _pad148;
    [[vk::offset(152)]] uint _pad152;
    [[vk::offset(156)]] uint _pad156;
    [[vk::offset(160)]] float4 fieldPlane;
    [[vk::offset(176)]] float4 fieldScope;
    [[vk::offset(192)]] float4 fieldStyle;
    [[vk::offset(208)]] float flowClock;
    [[vk::offset(212)]] uint frameLightCount;
    [[vk::offset(216)]] float2 frustumOffset;
    [[vk::offset(224)]] uint geometryOnly;
    [[vk::offset(228)]] uint _pad228;
    [[vk::offset(232)]] uint _pad232;
    [[vk::offset(236)]] uint _pad236;
    [[vk::offset(240)]] float4 gridCursor;
    [[vk::offset(256)]] float4 gridCursorColor;
    [[vk::offset(272)]] uint gridFlags;
    [[vk::offset(276)]] float gridLineWidth;
    [[vk::offset(280)]] float gridMajorEvery;
    [[vk::offset(284)]] uint _pad284;
    [[vk::offset(288)]] float4 gridMark;
    [[vk::offset(304)]] float4 gridMarkColor;
    [[vk::offset(320)]] float4 gridObjectColor;
    [[vk::offset(336)]] float4 gridObjectFrame;
    [[vk::offset(352)]] float3 gridObjectOrigin;
    [[vk::offset(364)]] float gridObjectPatchRadius;
    [[vk::offset(368)]] float3 gridObjectPitch;
    [[vk::offset(380)]] float gridPlaneY;
    [[vk::offset(384)]] float gridReach;
    [[vk::offset(388)]] uint _pad388;
    [[vk::offset(392)]] uint _pad392;
    [[vk::offset(396)]] uint _pad396;
    [[vk::offset(400)]] float4 gridWorldColor;
    [[vk::offset(416)]] float4 gridWorldFrame;
    [[vk::offset(432)]] float3 gridWorldOrigin;
    [[vk::offset(444)]] uint _pad444;
    [[vk::offset(448)]] float3 gridWorldPitch;
    [[vk::offset(460)]] uint historyFrames;
    [[vk::offset(464)]] float2 historyTrail;
    [[vk::offset(472)]] uint2 imageExtent;
    [[vk::offset(480)]] float4 indirectApply;
    [[vk::offset(496)]] float indirectContact;
    [[vk::offset(500)]] uint _pad500;
    [[vk::offset(504)]] uint _pad504;
    [[vk::offset(508)]] uint _pad508;
    [[vk::offset(512)]] float4 indirectSourceGains;
    [[vk::offset(528)]] uint indirectSources;
    [[vk::offset(532)]] uint inkEdges;
    [[vk::offset(536)]] float2 jitter;
    [[vk::offset(544)]] uint lightCount;
    [[vk::offset(548)]] float lightScale;
    [[vk::offset(552)]] float localAdaptation;
    [[vk::offset(556)]] float localAdaptationRange;
    [[vk::offset(560)]] float localReflectance;
    [[vk::offset(564)]] uint meshDraws;
    [[vk::offset(568)]] uint meshEntries;
    [[vk::offset(572)]] uint _pad572;
    [[vk::offset(576)]] uint2 meshIrradianceGeometry;
    [[vk::offset(584)]] uint _pad584;
    [[vk::offset(588)]] uint _pad588;
    [[vk::offset(592)]] int4 meshIrradianceLevels[3];
    [[vk::offset(640)]] float4 meshIrradianceSpacings[3];
    [[vk::offset(688)]] float4 meshShadowCascades[16];
    [[vk::offset(944)]] uint meshShadowCount;
    [[vk::offset(948)]] uint _pad948;
    [[vk::offset(952)]] uint _pad952;
    [[vk::offset(956)]] uint _pad956;
    [[vk::offset(960)]] float4 meshShadowCoverCamera[4];
    [[vk::offset(1024)]] uint meshShadowCoverTexels;
    [[vk::offset(1028)]] uint _pad1028;
    [[vk::offset(1032)]] uint _pad1032;
    [[vk::offset(1036)]] uint _pad1036;
    [[vk::offset(1040)]] float4 meshShadowParameters;
    [[vk::offset(1056)]] uint4 meshShadowRoles;
    [[vk::offset(1072)]] float4 meshShadowSlopes;
    [[vk::offset(1088)]] uint4 meshShadowTexels;
    [[vk::offset(1104)]] float4 meterLight[6];
    [[vk::offset(1200)]] float meterLuminance;
    [[vk::offset(1204)]] float nearDistance;
    [[vk::offset(1208)]] uint occluderCount;
    [[vk::offset(1212)]] uint _pad1212;
    [[vk::offset(1216)]] uint4 occluderMask;
    [[vk::offset(1232)]] uint4 poseOverlay;
    [[vk::offset(1248)]] float4 preview;
    [[vk::offset(1264)]] float3 previewTint;
    [[vk::offset(1276)]] uint _pad1276;
    [[vk::offset(1280)]] float4 previousFlowLanes;
    [[vk::offset(1296)]] float4 previousView[6];
    [[vk::offset(1392)]] uint4 rangedLightMask;
    [[vk::offset(1408)]] float reflectionLeast;
    [[vk::offset(1412)]] uint screenCount;
    [[vk::offset(1416)]] float screenFidelity;
    [[vk::offset(1420)]] uint screenReflections;
    [[vk::offset(1424)]] float4 screenStandby;
    [[vk::offset(1440)]] float4 screenWindows[128];
    [[vk::offset(3488)]] uint4 shadeBinWidths;
    [[vk::offset(3504)]] uint4 shadeDefault;
    [[vk::offset(3520)]] float4 shadeDemand;
    [[vk::offset(3536)]] uint shadeGloss;
    [[vk::offset(3540)]] uint _pad3540;
    [[vk::offset(3544)]] uint _pad3544;
    [[vk::offset(3548)]] uint _pad3548;
    [[vk::offset(3552)]] uint4 shadeIdentity[1];
    [[vk::offset(3568)]] uint shadePrograms;
    [[vk::offset(3572)]] uint shadeView;
    [[vk::offset(3576)]] uint shadowFadeCount;
    [[vk::offset(3580)]] uint _pad3580;
    [[vk::offset(3584)]] int4 shadowRoles;
    [[vk::offset(3600)]] uint shadowSlotCount;
    [[vk::offset(3604)]] uint _pad3604;
    [[vk::offset(3608)]] uint _pad3608;
    [[vk::offset(3612)]] uint _pad3612;
    [[vk::offset(3616)]] int4 shadowSlots;
    [[vk::offset(3632)]] float skyPeakLuminance;
    [[vk::offset(3636)]] uint _pad3636;
    [[vk::offset(3640)]] uint _pad3640;
    [[vk::offset(3644)]] uint _pad3644;
    [[vk::offset(3648)]] float3 stampFade;
    [[vk::offset(3660)]] float styleMode;
    [[vk::offset(3664)]] uint4 surfaceQuality;
    [[vk::offset(3680)]] float tanHalfFieldOfView;
    [[vk::offset(3684)]] uint temporal;
    [[vk::offset(3688)]] uint temporalMoved;
    [[vk::offset(3692)]] uint _pad3692;
    [[vk::offset(3696)]] float4 thinViewer;
    [[vk::offset(3712)]] uint viewBase;
    [[vk::offset(3716)]] uint _pad3716;
    [[vk::offset(3720)]] uint2 viewBlendLights;
    [[vk::offset(3728)]] float4 viewClip;
    [[vk::offset(3744)]] float3 viewForward;
    [[vk::offset(3756)]] uint viewLightShares;
    [[vk::offset(3760)]] float3 viewPosition;
    [[vk::offset(3772)]] uint _pad3772;
    [[vk::offset(3776)]] float3 viewRight;
    [[vk::offset(3788)]] uint _pad3788;
    [[vk::offset(3792)]] float3 viewUp;
    [[vk::offset(3804)]] uint viewportCount;
    [[vk::offset(3808)]] uint4 viewsRate;
    [[vk::offset(3824)]] float4 viewsRateBounds;
    [[vk::offset(3840)]] float viewsRateToe;
    [[vk::offset(3844)]] uint _pad3844;
    [[vk::offset(3848)]] uint _pad3848;
    [[vk::offset(3852)]] uint _pad3852;
    [[vk::offset(3856)]] float4 viewsRateTone;
    [[vk::offset(3872)]] uint workCounterRow;
    [[vk::offset(3876)]] uint workCounterRowDetail;
    [[vk::offset(3880)]] uint _pad3880;
    [[vk::offset(3884)]] uint _pad3884;
    [[vk::offset(3888)]] float4 worldLanes;
};
[[vk::binding(0, 3)]] ConstantBuffer<SdfWorldPass> passGroupIsa8C0888CF : register(b0, space3);
#define passGroup passGroupIsa8C0888CF
[[vk::binding(1, 3)]] StructuredBuffer<uint> sdfVisibilityRecords : register(t1, space3);
[[vk::binding(2, 3)]] RWStructuredBuffer<uint> sdfVisibilityRecordsRW : register(u2, space3);
[[vk::binding(3, 3)]] RWStructuredBuffer<float> reactivityRW : register(u3, space3);
[[vk::binding(4, 3)]] RWStructuredBuffer<uint2> sampleAirRW : register(u4, space3);
[[vk::binding(5, 3)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output : register(u5, space3);
[[vk::binding(6, 3)]] Texture2D<float4> screenSources[128] : register(t6, space3);
[[vk::binding(134, 3)]] Texture2D<float4> meshVisibility : register(t134, space3);
[[vk::binding(135, 3)]] Texture2D<float4> meshShadowNear : register(t135, space3);
[[vk::binding(136, 3)]] Texture2D<float4> meshShadowFar : register(t136, space3);
[[vk::binding(137, 3)]] Texture2D<float4> meshShadowSecond : register(t137, space3);
[[vk::binding(138, 3)]] Texture2D<float4> meshShadowNearExit : register(t138, space3);
[[vk::binding(139, 3)]] Texture2D<float4> meshShadowFarExit : register(t139, space3);
[[vk::binding(140, 3)]] Texture2D<float4> meshShadowSecondExit : register(t140, space3);
[[vk::binding(141, 3)]] Texture2D<float4> meshShadowDistant : register(t141, space3);
[[vk::binding(142, 3)]] Texture2D<float4> meshShadowDistantExit : register(t142, space3);
[[vk::binding(143, 3)]] Texture2D<float4> meshShadowCover : register(t143, space3);
[[vk::binding(144, 3)]] RWStructuredBuffer<uint> workCounters : register(u144, space3);
[[vk::binding(145, 3)]] StructuredBuffer<uint> meshShadowNearOptical : register(t145, space3);
[[vk::binding(146, 3)]] StructuredBuffer<uint> meshShadowFarOptical : register(t146, space3);
[[vk::binding(147, 3)]] StructuredBuffer<uint> meshShadowSecondOptical : register(t147, space3);
[[vk::binding(148, 3)]] StructuredBuffer<uint> meshShadowNearBlocks : register(t148, space3);
[[vk::binding(149, 3)]] StructuredBuffer<uint> meshShadowFarBlocks : register(t149, space3);
[[vk::binding(150, 3)]] StructuredBuffer<uint> meshShadowSecondBlocks : register(t150, space3);
[[vk::binding(151, 3)]] StructuredBuffer<uint> meshShadowDistantBlocks : register(t151, space3);
[[vk::binding(152, 3)]] StructuredBuffer<uint> sdfMeshPyramid : register(t152, space3);
[[vk::binding(153, 3)]] RWStructuredBuffer<uint> sdfMeshPyramidRW : register(u153, space3);
[[vk::binding(154, 3)]] StructuredBuffer<uint> sdfViewsFilterRecords : register(t154, space3);
[[vk::binding(155, 3)]] RWStructuredBuffer<uint> sdfViewsFilterRecordsRW : register(u155, space3);
[[vk::binding(156, 3)]] StructuredBuffer<uint> sdfViewsProbeRecords : register(t156, space3);
[[vk::binding(157, 3)]] RWStructuredBuffer<uint> sdfViewsProbeRecordsRW : register(u157, space3);
[[vk::binding(158, 3)]] StructuredBuffer<uint> sdfShadeTiles : register(t158, space3);
[[vk::binding(159, 3)]] RWStructuredBuffer<uint> sdfShadeTilesRW : register(u159, space3);
[[vk::binding(160, 3)]] RWStructuredBuffer<uint> sdfShadeArgumentsRW : register(u160, space3);
[[vk::binding(161, 3)]] StructuredBuffer<uint> historySurface : register(t161, space3);
[[vk::binding(162, 3)]] StructuredBuffer<uint> sdfViewsRateTiles : register(t162, space3);
[[vk::binding(163, 3)]] RWStructuredBuffer<uint> sdfViewsRateTilesRW : register(u163, space3);
[[vk::binding(164, 3)]] StructuredBuffer<uint> sdfViewsProbeHistory : register(t164, space3);
[[vk::binding(165, 3)]] RWStructuredBuffer<uint> sdfViewsProbeHistoryRW : register(u165, space3);
[[vk::binding(166, 3)]] StructuredBuffer<uint4> sdfViewsReflections : register(t166, space3);
[[vk::binding(167, 3)]] RWStructuredBuffer<uint4> sdfViewsReflectionsRW : register(u167, space3);
[[vk::binding(168, 3)]] Texture2D<float4> sdfReflectionHistory : register(t168, space3);
[[vk::binding(169, 3)]] StructuredBuffer<uint> sdfReflectionDepth : register(t169, space3);
[[vk::binding(170, 3)]] RWStructuredBuffer<uint> sdfReflectionDepthRW : register(u170, space3);
[[vk::binding(171, 3)]] RWStructuredBuffer<uint> sdfReflectionColorRW : register(u171, space3);
[[vk::binding(172, 3)]] RWStructuredBuffer<uint> sdfFieldColorsRW : register(u172, space3);
[[vk::binding(173, 3)]] StructuredBuffer<uint> sdfGlassSums : register(t173, space3);
[[vk::binding(174, 3)]] StructuredBuffer<uint> sdfGlassTiles : register(t174, space3);
[[vk::binding(175, 3)]] StructuredBuffer<uint2> sdfReflectionPixels : register(t175, space3);
[[vk::binding(176, 3)]] RWStructuredBuffer<uint2> sdfReflectionPixelsRW : register(u176, space3);
[[vk::binding(177, 3)]] RWStructuredBuffer<uint> sdfReflectionTilesRW : register(u177, space3);
[[vk::binding(178, 3)]] StructuredBuffer<uint> sdfDrawThinning : register(t178, space3);
[[vk::binding(179, 3)]] RWStructuredBuffer<uint> sdfDrawThinningRW : register(u179, space3);

// The pushed index: Vulkan push constants at offset 0, Direct3D 12 root constants at register b0, space 4.
struct SdfWorldPushedIndex {
    [[vk::offset(0)]] uint index;
};
[[vk::push_constant]] ConstantBuffer<SdfWorldPushedIndex> pushedIndex : register(b0, space4);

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
void puckAddDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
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
void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
    if (passGroup.workCounterRow != PuckWorkDisabledRow) {
        puckAddDetail(detail, steps, texels, evaluations, hashes, loads);
    }
}
void puckCountDependencyDetail(uint detail, uint evaluations, uint loads) {
    // The consumer reads evaluations. Texture-load counts describe diagnostics only.
    puckAddDetail(detail, 0u, 0u, evaluations, 0u, ((passGroup.workCounterRow != PuckWorkDisabledRow) ? loads : 0u));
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

#endif // PUCK_SHADER_INTERFACE_SDF_WORLD
