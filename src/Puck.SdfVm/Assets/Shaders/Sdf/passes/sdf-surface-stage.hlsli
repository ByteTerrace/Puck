// The surface pass's shared-tile stage (SDF_SURFACE_PASS), which reads no field. Across a 16x16 workgroup it decodes each
// pixel's rasterized mesh hit once, evaluates reduced-rate ambient occlusion and motion-stable shadow penumbra widths over
// compacted cell queues with tangent-plane bilateral upsampling, skips non-penumbra tiles whole, and compacts penumbra
// percentage-closer filtering onto contiguous warps using hardware GatherRed quads before storing every pixel's visibility
// record (frame/sdf-visibility.hlsli).
#ifndef PASSES_SDF_SURFACE_STAGE_HLSLI
#define PASSES_SDF_SURFACE_STAGE_HLSLI
#ifdef SDF_SURFACE_PASS
#include "../field/sdf-hash.hlsli"
#include "../frame/sdf-mesh-pyramid.hlsli"
#include "../frame/sdf-optical-depth.hlsli"
#include "../frame/sdf-shadow-optical.hlsli"
#include "../frame/sdf-shadow-blocks.hlsli"
#include "Shared/low-discrepancy.hlsli"

static const uint SdfSurfaceTilePixels = (SDF_SURFACE_TILE_EDGE * SDF_SURFACE_TILE_EDGE);
// At half rate (2x2) a 16x16 tile plus its one-cell border spans (8 + 2)^2 = 100 cells; quarter rate spans (4 + 2)^2 = 36.
static const uint SdfSurfaceMaxCells = (((SDF_SURFACE_TILE_EDGE / 2u) + 2u) * ((SDF_SURFACE_TILE_EDGE / 2u) + 2u));

static const float SdfMeshAoBias = 0.1;
static const float SdfMeshAoLift = 2.0;
static const float SdfMeshAoMaxPixels = 128.0;
static const uint SdfMeshAoPyramidShift = 3u;

static const float SdfMeshShadowMaxTexels = SDF_MESH_SHADOW_FILTER_TEXELS;
static const float SdfMeshShadowBandTexels = SdfMeshShadowMaxTexels;
static const float SdfMeshShadowSlopeBias = 2.5;
static const float SdfMeshShadowNearTexels = 1.5;
static const float SdfMeshShadowSoftTexels = 1.0;
static const float SdfMeshShadowEdgeOnFacing = 0.2;

static const uint SdfShadowOpticalNone = 0u;
static const uint SdfShadowOpticalGrey = 1u;
static const uint SdfShadowOpticalColor = 2u;

static const uint SdfShadowClassFilter = 0u;
static const uint SdfShadowClassLit = 1u;
static const uint SdfShadowClassUmbra = 2u;

groupshared float sdfSurfaceTileT[SdfSurfaceTilePixels];
groupshared uint sdfSurfaceTileNormal[SdfSurfaceTilePixels];
groupshared uint sdfSurfaceTileFace[SdfSurfaceTilePixels];

groupshared uint sdfSurfaceCellPixel[SdfSurfaceMaxCells];
groupshared float sdfSurfaceCellT[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellNormal[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellFace[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellNeeded[SdfSurfaceMaxCells];
groupshared float sdfSurfaceCellValue[SdfSurfaceMaxCells];

groupshared uint sdfSurfaceQueueCount;
groupshared uint sdfSurfaceFilterFlag;
groupshared uint sdfSurfaceQueue[SdfSurfaceTilePixels];
groupshared uint sdfSurfacePcfMeta[SdfSurfaceTilePixels];
groupshared float sdfSurfacePcfRadius[SdfSurfaceTilePixels];
groupshared float sdfSurfaceRoleVisibility[SdfSurfaceTilePixels];
groupshared uint sdfSurfaceRoleTint[SdfSurfaceTilePixels];

float sdfMeshShadowCleared(float clearance, float lateral) {
    float edgeOnSlope = (sqrt(1.0 - (SdfMeshShadowEdgeOnFacing * SdfMeshShadowEdgeOnFacing)) / SdfMeshShadowEdgeOnFacing);

    return min((clearance * lateral), ((SdfMeshShadowSlopeBias + edgeOnSlope) * (SdfMeshShadowMaxTexels + 1.5)));
}

// 4x4 ordered-dither + 8-frame temporal rotation synced with sdfViewsFilter (sdf-views-filter.hlsli).
float2 sdfMeshPattern(uint2 pixel) {
    uint x = (pixel.x & 3u);
    uint y = (pixel.y & 3u);
    uint a = (x ^ y);
    uint step = (passGroup.historyFrames & 7u);
    uint cell = ((((((a & 1u) << 3u) | ((y & 1u) << 2u)) | ((a & 2u) | ((y & 2u) >> 1u))) + (2u * step)) & 15u);

    return float2(
        ((float(cell) + (float(step) / 8.0)) / 16.0),
        ((float(((cell * 5u) + 3u) & 15u) + (float((step * 5u) & 7u) / 8.0)) / 16.0)
    );
}

// Light-space cascade-anchored pattern for blocker search so estimated penumbra width stays locked to world shadow texels
// instead of swimming as camera motion sweeps screen-space dither cells across silhouette edges.
float2 sdfMeshShadowSearchPattern(float2 texel, uint cascade) {
    uint3 seed = sdfPcg3d(uint3((uint2(max(texel, 0.0)) >> 1u), cascade));

    return (float2(float(seed.x & 0xFFFFu), float(seed.y & 0xFFFFu)) * (1.0 / 65536.0));
}

float sdfMeshAmbient(SdfPixel p, float3 surfacePoint, float3 normal, float t, uint sampleCount, uint pyramidLevels) {
    float forward = (t * dot(p.rayDirection, p.view.forward.xyz));
    float footprint = (p.pixelFootprint * forward);
    float3 profile = passGroup.ambientObscurance;
    float worldReach = ((profile.z > 0.0) ? min(profile.x, (profile.z * t)) : profile.x);
    float pixels = min((worldReach / max(footprint, 1.0e-6)), SdfMeshAoMaxPixels);

    if (pixels < 1.0) {
        return 1.0;
    }

    float radius = (pixels * footprint);
    float inverseRadius2 = (1.0 / (radius * radius));
    float2 pattern = sdfMeshPattern(p.pixel);
    float rotation = (pattern.x * 6.2831853);
    uint2 extent = worldViewDims(p.view);
    float2 dims = float2(extent);
    float occlusion = 0.0;

    [loop]
    for (uint index = 0u; (index < sampleCount); index++) {
        float angle = ((float(index) * PuckGoldenAngle) + rotation);
        float reach = (((float(index) + pattern.y) / float(sampleCount)) * pixels);
        float2 tap = floor((float2(p.pixel) + 0.5) + (float2(cos(angle), sin(angle)) * reach));

        if (any(tap < 0.0) || any(tap >= dims)) {
            continue;
        }

        uint level = min(uint(max((int(firstbithigh(uint(reach))) - int(SdfMeshAoPyramidShift)), 0)), pyramidLevels);
        float2 source = tap;
        float tapT = 0.0;

        if (level == 0u) {
            float4 texel = meshVisibility.Load(int3(int2(tap), 0));

            tapT = ((texel.y >= 1.0) ? texel.x : 0.0);
        } else {
            uint word = sdfMeshPyramidWord(extent, level, (uint2(tap) >> level));
            uint at = sdfMeshPyramid[word + 1u];

            tapT = asfloat(sdfMeshPyramid[word]);
            source = float2(float(at & 0xFFFFu), float(at >> 16u));
        }

        if (tapT <= 0.0) {
            continue;
        }

        float3 offset = ((p.rayOrigin + (cameraRayDirection(p.view, ((source + 0.5) / dims)) * tapT)) - surfacePoint);
        float distance2 = dot(offset, offset);

        if (distance2 > 0.0) {
            float elevation = ((dot(offset, normal) - (SdfMeshAoLift * footprint)) * rsqrt(distance2));

            occlusion += (saturate(1.0 - (distance2 * inverseRadius2)) * saturate((elevation - SdfMeshAoBias) / (1.0 - SdfMeshAoBias)));
        }
    }

    return exp(-((profile.y * occlusion) / float(sampleCount)));
}

struct SdfMeshCascade {
    float3 position;
    float halfHeight;
    float3 right;
    float aspect;
    float3 up;
    float near;
    float3 forward;
    float far;
};

SdfMeshCascade sdfMeshCascadeAt(uint cascade) {
    uint row = (cascade * 4u);
    float4 r0 = passGroup.meshShadowCascades[row];
    float4 r1 = passGroup.meshShadowCascades[row + 1u];
    float4 r2 = passGroup.meshShadowCascades[row + 2u];
    float4 r3 = passGroup.meshShadowCascades[row + 3u];
    SdfMeshCascade c;

    c.position = r0.xyz; c.halfHeight = r0.w;
    c.right = r1.xyz; c.aspect = r1.w;
    c.up = r2.xyz; c.near = r2.w;
    c.forward = r3.xyz; c.far = r3.w;
    return c;
}

float sdfMeshShadowDepth(uint cascade, SdfMeshCascade c, int2 texel, bool exit) {
    int last = (int(sdfComponent(passGroup.meshShadowTexels, cascade)) - 1);
    int3 at = int3(clamp(texel, int2(0, 0), int2(last, last)), 0);
    float depth;

    if (cascade == 0u) { depth = (exit ? meshShadowNearExit.Load(at).x : meshShadowNear.Load(at).x); }
    else if (cascade == 1u) { depth = (exit ? meshShadowFarExit.Load(at).x : meshShadowFar.Load(at).x); }
    else if (cascade == 2u) { depth = (exit ? meshShadowSecondExit.Load(at).x : meshShadowSecond.Load(at).x); }
    else { depth = (exit ? meshShadowDistantExit.Load(at).x : meshShadowDistant.Load(at).x); }
    return (c.far - (depth * (c.far - c.near)));
}

// Gathers the 2x2 reversed-Z depth quad at integer base texel `base` in one instruction: w=(0,0), z=(1,0), x=(0,1), y=(1,1).
float4 sdfMeshShadowGather4(uint cascade, float2 base, float invSide, bool exit) {
    float2 uv = ((base + 1.0) * invSide);

    if (cascade == 0u) { return (exit ? meshShadowNearExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowNear.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    if (cascade == 1u) { return (exit ? meshShadowFarExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowFar.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    if (cascade == 2u) { return (exit ? meshShadowSecondExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowSecond.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    return (exit ? meshShadowDistantExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowDistant.GatherRed(samplers[SDF_FILTER_NEAREST], uv));
}

uint sdfMeshShadowOpticalWord(uint cascade, uint word) {
    return ((cascade == 0u) ? meshShadowNearOptical[word] : ((cascade == 1u) ? meshShadowFarOptical[word] : meshShadowSecondOptical[word]));
}

bool sdfMeshShadowSampleOptical(uint optical, uint cascade, SdfMeshCascade c, uint side, int2 texel, out float glassCaster, out float3 glassOcclusion) {
    glassCaster = c.far;
    glassOcclusion = float3(0.0, 0.0, 0.0);
    if (optical == SdfShadowOpticalNone) {
        return false;
    }

    int last = (int(side) - 1);
    uint2 cell = uint2(clamp(texel, int2(0, 0), int2(last, last)));
    uint word = sdfShadowOpticalWord(side, cell);
    uint entry = sdfMeshShadowOpticalWord(cascade, word + 2u);

    if (entry == 0u) {
        return false;
    }

    float3 depths = sdfOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, word), sdfMeshShadowOpticalWord(cascade, word + 1u)).xxx;

    if (optical == SdfShadowOpticalColor) {
        uint color = sdfShadowOpticalColorWord(side, cell);

        depths.y = sdfOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, color), sdfMeshShadowOpticalWord(cascade, color + 1u));
        depths.z = sdfOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, color + 2u), sdfMeshShadowOpticalWord(cascade, color + 3u));
    }
    depths = max(depths, 0.0);
    if (!any(depths > 0.0)) {
        return false;
    }

    glassCaster = (c.near + asfloat(~entry));
    glassOcclusion = (1.0 - exp(-depths));
    return true;
}

float2 sdfMeshShadowSearchGap(uint optical, uint cascade, SdfMeshCascade c, uint side, float2 texel, float2 offset, float receiver, float2 gradient, float texelWorld, float cone, bool exit) {
    float2 at = floor(texel + offset);
    float2 delta = ((at + 0.5) - texel);
    float lateral = length(delta);
    float caster = sdfMeshShadowDepth(cascade, c, int2(at), exit);
    float2 gap = float2(
        ((receiver + dot(gradient, delta)) - caster),
        ((receiver - (texelWorld * max(((lateral - SdfMeshShadowNearTexels) * cone), 0.0))) - caster)
    );

    if ((optical != SdfShadowOpticalNone) && (gap.x <= 0.0)) {
        float glassCaster;
        float3 glassOcclusion;

        if (sdfMeshShadowSampleOptical(optical, cascade, c, side, int2(at), glassCaster, glassOcclusion)) {
            gap = float2(
                ((receiver + dot(gradient, delta)) - glassCaster),
                ((receiver - (texelWorld * max(((lateral - SdfMeshShadowNearTexels) * cone), 0.0))) - glassCaster)
            );
        }
    }

    return gap;
}

struct SdfShadowBlock {
    float3 plane;
    float low;
    float high;
    uint flags;
};

#define SDF_SHADOW_BLOCK_LOAD(bounds) \
    bounds.GetDimensions(words, stride); \
    if ((first + SDF_SHADOW_BLOCK_LAYER_WORDS) <= words) { \
        plane = uint3(bounds[first], bounds[first + 1u], bounds[first + 2u]); \
        rest = uint3(bounds[first + SdfShadowBlockLowWord], bounds[first + SdfShadowBlockHighWord], bounds[first + SdfShadowBlockFlagsWord]); \
    }
SdfShadowBlock sdfMeshShadowBlock(uint cascade, uint first) {
    uint3 plane = uint3(0u, 0u, 0u);
    uint3 rest = uint3(0u, 0u, 0u);
    uint words = 0u;
    uint stride;

    if (cascade == 0u) {
        SDF_SHADOW_BLOCK_LOAD(meshShadowNearBlocks)
    } else if (cascade == 1u) {
        SDF_SHADOW_BLOCK_LOAD(meshShadowFarBlocks)
    } else if (cascade == 2u) {
        SDF_SHADOW_BLOCK_LOAD(meshShadowSecondBlocks)
    } else {
        SDF_SHADOW_BLOCK_LOAD(meshShadowDistantBlocks)
    }

    SdfShadowBlock block;

    block.plane = asfloat(plane);
    block.low = asfloat(rest.x);
    block.high = asfloat(rest.y);
    block.flags = rest.z;
    return block;
}
#undef SDF_SHADOW_BLOCK_LOAD

// Classifies a receiver against its shadow block's plane bounds, narrows `optical` to SdfShadowOpticalNone whenever the
// block's apron holds no glass extinction (avoiding global optical-buffer loads outside glass shadow blocks), and outputs
// `maxFilterTexels` so reduced-rate penumbra upsampling never widens past the block's proven umbra reach.
uint sdfMeshShadowClass(uint cascade, SdfMeshCascade c, uint side, float2 texel, float receiver, float2 gradient, float texelWorld, float slope, float cone, float clearance, bool exit, float contactTexels, inout uint optical, out float maxFilterTexels) {
    maxFilterTexels = SdfMeshShadowMaxTexels;
#if defined(SDF_SURFACE_OMIT_SHADOW_CLASSES)
    return SdfShadowClassFilter;
#else
    float reach = float(SDF_SHADOW_BLOCK_APRON);

    if (any(texel < reach) || any(texel > (float(side) - reach))) {
        return SdfShadowClassFilter;
    }

    uint2 at = (uint2(texel) / SDF_SHADOW_BLOCK_EDGE);
    SdfShadowBlock block = sdfMeshShadowBlock(cascade, sdfShadowBlockWord(side, at, exit));

    if ((block.flags & SdfShadowBlockReduced) == 0u) {
        return SdfShadowClassFilter;
    }

    if ((block.flags & SdfShadowBlockGlass) == 0u) {
        optical = SdfShadowOpticalNone;
    }

    float span = (c.far - c.near);
    float2 offset = (texel - ((float2(at) + 0.5) * float(SDF_SHADOW_BLOCK_EDGE)));
    float stand = ((c.far - ((block.plane.x + dot(block.plane.yz, offset)) * span)) - receiver);
    float2 lean = ((-span * block.plane.yz) - gradient);
    float leaning = (abs(lean.x) + abs(lean.y));
    float epsilon = ((1.0e-5 * span) + (1.0e-3 * texelWorld));
    float farthest = ((((SdfMeshShadowMaxTexels + 0.5) * leaning) - stand) + (span * block.high));

    if (farthest <= -epsilon) {
        return ((optical != SdfShadowOpticalNone) ? SdfShadowClassFilter : SdfShadowClassLit);
    }

    float widest = clamp(((farthest * slope) / texelWorld), max(contactTexels, 1.0), SdfMeshShadowMaxTexels);
    maxFilterTexels = widest;
    float halfSide = (widest + 1.0);
    float lateral = (widest + 1.4143);
    float soft = (SdfMeshShadowSoftTexels * texelWorld);
    float blocking = ((((span * block.low) - stand) - (halfSide * leaning)) - (texelWorld * sdfMeshShadowCleared(clearance, lateral)));
    float inCone = ((((span * block.low) - stand) - ((halfSide * span) * (abs(block.plane.y) + abs(block.plane.z))))
        - ((texelWorld * cone) * max((lateral - SdfMeshShadowNearTexels), 0.0)));

    return (((blocking >= (soft + epsilon)) && (inCone >= (soft + epsilon))) ? SdfShadowClassUmbra : SdfShadowClassFilter);
#endif
}

struct SdfShadowReceiver {
    SdfMeshCascade c;
    uint cascade;
    uint side;
    uint optical;
    bool exit;
    float2 texel;
    float receiver;
    float2 gradient;
    float texelWorld;
    float slope;
    float cone;
    float clearance;
};

void sdfMeshShadowBuildReceiver(uint cascade, float3 surfacePoint, float3 face, out SdfShadowReceiver r) {
    float4 parameters = passGroup.meshShadowParameters;
    uint side = sdfComponent(passGroup.meshShadowTexels, cascade);
    float texels = float(side);
    SdfMeshCascade c = sdfMeshCascadeAt(cascade);
    float facing = dot(face, c.forward);
    bool exit = (facing > 0.0);
    float texelWorld = ((2.0 * c.halfHeight) / texels);
    float3 biased = (surfacePoint + ((exit ? -c.forward : face) * (parameters.y * texelWorld)));
    float3 relative = (biased - c.position);
    float2 plane = float2((dot(relative, c.right) / (c.aspect * c.halfHeight)), (dot(relative, c.up) / c.halfHeight));
    float depth = dot(relative, c.forward);

    uint opticalWords = 0u, opticalStride;
    if (cascade == 0u) { meshShadowNearOptical.GetDimensions(opticalWords, opticalStride); }
    else if (cascade == 1u) { meshShadowFarOptical.GetDimensions(opticalWords, opticalStride); }
    else if (cascade == 2u) { meshShadowSecondOptical.GetDimensions(opticalWords, opticalStride); }
    bool opticalPresent = (opticalWords >= sdfShadowOpticalBitmap(side));
    uint optical = (!opticalPresent ? SdfShadowOpticalNone
        : (sdfShadowOpticalHoldsColor(opticalWords, side) ? SdfShadowOpticalColor : SdfShadowOpticalGrey));

    float edgeOn = ((facing > 0.0) ? max(facing, SdfMeshShadowEdgeOnFacing) : min(facing, -SdfMeshShadowEdgeOnFacing));
    float3 lightNormal = float3(dot(face, c.right), dot(face, c.up), edgeOn);

    r.c = c;
    r.cascade = cascade;
    r.side = side;
    r.optical = optical;
    r.exit = exit;
    r.texel = (float2(((plane.x * 0.5) + 0.5), (0.5 - (plane.y * 0.5))) * texels);
    r.receiver = (depth - parameters.x);
    r.gradient = (float2((-lightNormal.x * c.aspect), lightNormal.y) * (texelWorld / lightNormal.z));
    r.texelWorld = texelWorld;
    r.slope = sdfComponent(passGroup.meshShadowSlopes, cascade);
    r.cone = (1.0 / max(r.slope, 1.0e-4));
    r.clearance = (SdfMeshShadowSlopeBias + (length(float2((lightNormal.x * c.aspect), lightNormal.y))
        * max(((1.0 / max(abs(facing), 1.0e-3)) - (1.0 / abs(edgeOn))), 0.0)));
}

bool sdfMeshShadowSelectCascade(float3 surfacePoint, float3 face, uint role, out uint answeringCascade, out float coverage) {
    float4 parameters = passGroup.meshShadowParameters;
    bool answered = false;

    answeringCascade = SDF_MESH_SHADOW_ENTRIES;
    coverage = 0.0;

    [loop]
    for (uint cascade = 0u; (cascade < min(passGroup.meshShadowCount, SDF_MESH_SHADOW_ENTRIES)); cascade++) {
        if (sdfComponent(passGroup.meshShadowRoles, cascade) != role) {
            continue;
        }
        uint side = sdfComponent(passGroup.meshShadowTexels, cascade);
        float texels = float(side);
        SdfMeshCascade c = sdfMeshCascadeAt(cascade);
        bool exit = (dot(face, c.forward) > 0.0);
        float texelWorld = ((2.0 * c.halfHeight) / texels);
        float3 biased = (surfacePoint + ((exit ? -c.forward : face) * (parameters.y * texelWorld)));
        float3 relative = (biased - c.position);
        float2 plane = float2((dot(relative, c.right) / (c.aspect * c.halfHeight)), (dot(relative, c.up) / c.halfHeight));
        float depth = dot(relative, c.forward);

        if (any(abs(plane) > 0.97) || (depth <= c.near) || (depth >= c.far)) {
            continue;
        }

        coverage = max(coverage, saturate(((0.97 - max(abs(plane.x), abs(plane.y))) * (0.5 * texels)) / SdfMeshShadowBandTexels));
        if (!answered) {
            answered = true;
            answeringCascade = cascade;
        }
    }

    return answered;
}

// Inverse-square contact-hardening blocker search anchored in cascade texel space. Returns world-space penumbra radius
// (metres), or -1 when no blocker stands in front of the receiver.
float sdfMeshShadowSearchPenumbraWorld(SdfShadowReceiver r, uint searchTaps) {
    float2 pattern = sdfMeshShadowSearchPattern(r.texel, r.cascade);
    float rotation = (pattern.x * 6.2831853);
    float coneWeighted = 0.0;
    float coneWeightSum = 0.0;
    float allWeighted = 0.0;
    float allWeightSum = 0.0;

    [loop]
    for (uint tap = 0u; (tap < searchTaps); tap++) {
        float radius = sqrt((float(tap) + pattern.y) / float(searchTaps));
        float angle = ((float(tap) * PuckGoldenAngle) + rotation);
        float2 gap = sdfMeshShadowSearchGap(r.optical, r.cascade, r.c, r.side, r.texel, (float2(cos(angle), sin(angle)) * (radius * SdfMeshShadowMaxTexels)), r.receiver, r.gradient, r.texelWorld, r.cone, r.exit);

        if (gap.x > 0.0) {
            float inv = (1.0 / (gap.x + r.texelWorld));
            float weight = (inv * inv);

            allWeighted += (weight * gap.x);
            allWeightSum += weight;
            if (gap.y > 0.0) {
                coneWeighted += (weight * gap.x);
                coneWeightSum += weight;
            }
        }
    }

    if (allWeightSum <= 0.0) {
        return -1.0;
    }

    float sizing = ((coneWeightSum > 0.0) ? (coneWeighted / coneWeightSum) : (allWeighted / allWeightSum));

    return (sizing * r.slope);
}

// Single center 2x2 GatherRed check for Filter pixels whose surrounding reduced-rate cells found no blocker: confirms
// fully sunlit receivers in one gather while still catching sub-pixel contact casters narrower than the cell spacing.
bool sdfMeshShadowCenterBlocker(SdfShadowReceiver r, out float maxGap) {
    float2 centre = (r.texel - 0.5);
    float2 base = floor(centre);
    float invSide = (1.0 / float(r.side));
    float4 raw = sdfMeshShadowGather4(r.cascade, base, invSide, r.exit);
    float span = (r.c.far - r.c.near);

    maxGap = 0.0;
    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float depth = ((corner == 0u) ? raw.w : ((corner == 1u) ? raw.z : ((corner == 2u) ? raw.x : raw.y)));
        float caster = (r.c.far - (depth * span));
        float2 next = float2(float(corner & 1u), float(corner >> 1u));
        float2 delta = (((base + next) + 0.5) - r.texel);
        float lateral = length(delta);
        float gapX = (((r.receiver + dot(r.gradient, delta)) - (r.texelWorld * sdfMeshShadowCleared(r.clearance, lateral))) - caster);

        maxGap = max(maxGap, gapX);
    }

    if ((r.optical != SdfShadowOpticalNone) && (maxGap <= 0.0)) {
        float glassCaster;
        float3 glassOcclusion;

        if (sdfMeshShadowSampleOptical(r.optical, r.cascade, r.c, r.side, int2(floor(r.texel)), glassCaster, glassOcclusion)) {
            maxGap = max(maxGap, (r.receiver - glassCaster));
        }
    }

    return (maxGap > 0.0);
}

// One bilinearly weighted 2x2 PCF tap fetched with a single GatherRed instruction; when coloured/grey glass extinction is
// active in the block, optical depth is read once at the tap center rather than four times at its corners.
void sdfMeshShadowFilterTap(SdfShadowReceiver r, float invSide, float2 offset, float soft, inout float3 lit, inout float3 known) {
    float2 centre = ((r.texel + offset) - 0.5);
    float2 base = floor(centre);
    float2 fraction = (centre - base);
    float4 raw = sdfMeshShadowGather4(r.cascade, base, invSide, r.exit);
    float span = (r.c.far - r.c.near);

    bool hasGlass = false;
    float glassCaster = r.c.far;
    float3 glassOcclusion = float3(0.0, 0.0, 0.0);

    if (r.optical != SdfShadowOpticalNone) {
        hasGlass = sdfMeshShadowSampleOptical(r.optical, r.cascade, r.c, r.side, int2(floor(r.texel + offset)), glassCaster, glassOcclusion);
    }

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float depth = ((corner == 0u) ? raw.w : ((corner == 1u) ? raw.z : ((corner == 2u) ? raw.x : raw.y)));
        float caster = (r.c.far - (depth * span));
        float2 next = float2(float(corner & 1u), float(corner >> 1u));
        float2 shares = lerp((1.0 - fraction), fraction, next);
        float share = (shares.x * shares.y);
        float2 delta = (((base + next) + 0.5) - r.texel);
        float lateral = length(delta);
        float cleared = (r.texelWorld * sdfMeshShadowCleared(r.clearance, lateral));
        float coneDrop = (r.texelWorld * max(((lateral - SdfMeshShadowNearTexels) * r.cone), 0.0));
        float gapX = (((r.receiver + dot(r.gradient, delta)) - cleared) - caster);
        float gapY = ((r.receiver - coneDrop) - caster);
        float3 occlusion = float3(1.0, 1.0, 1.0);

        if (hasGlass && (gapX <= 0.0)) {
            gapX = (((r.receiver + dot(r.gradient, delta)) - cleared) - glassCaster);
            gapY = ((r.receiver - coneDrop) - glassCaster);
            occlusion = glassOcclusion;
        }

        float3 blocked = (saturate(gapX / soft) * occlusion);
        float3 open = (1.0 - blocked);

        lit += (share * open);
        known += (share * (open + (blocked * saturate(gapY / soft))));
    }
}

float sdfMeshShadowFilter(uint2 pixel, SdfShadowReceiver r, float filterTexels, float contactTexels, uint maxFilterTaps, out float3 transmitted) {
    float2 pattern = sdfMeshPattern(pixel);
    float rotation = (pattern.x * 6.2831853);
    float invSide = (1.0 / float(r.side));
    float soft = (SdfMeshShadowSoftTexels * r.texelWorld);
    uint minTaps = min(4u, maxFilterTaps);
    float tapShare = saturate((filterTexels - contactTexels) / max(((SdfMeshShadowMaxTexels * 0.5) - contactTexels), 0.25));
    uint taps = clamp(uint(round(lerp(float(minTaps), float(maxFilterTaps), sqrt(tapShare)))), minTaps, maxFilterTaps);
    float3 lit = float3(0.0, 0.0, 0.0);
    float3 known = float3(0.0, 0.0, 0.0);

    [loop]
    for (uint tap = 0u; (tap < taps); tap++) {
        float radius = sqrt((float(tap) + pattern.y) / float(taps));
        float angle = ((float(tap) * PuckGoldenAngle) + rotation);

        sdfMeshShadowFilterTap(r, invSide, (float2(cos(angle), sin(angle)) * (radius * filterTexels)), soft, lit, known);
    }

    float3 channels = float3(
        ((known.x > 0.0) ? (lit.x / known.x) : 1.0),
        ((known.y > 0.0) ? (lit.y / known.y) : 1.0),
        ((known.z > 0.0) ? (lit.z / known.z) : 1.0)
    );
    float visibility = max(channels.x, max(channels.y, channels.z));

    transmitted = ((visibility > 0.0) ? saturate(channels / visibility) : float3(1.0, 1.0, 1.0));
    return visibility;
}

// Populates the shared cell grid (interior cells from tile shared memory, the 1-cell border ring from meshVisibility) for
// reduced-rate AO or shadow penumbra search. Must be called uniformly by all 256 lanes.
void sdfSurfaceBuildCells(ViewportData view, uint2 groupOrigin, uint2 extent, float farDistance, uint viewIndex, uint rate, uint lane) {
    uint cellsAcross = ((SDF_SURFACE_TILE_EDGE / rate) + 2u);
    uint cellCount = (cellsAcross * cellsAcross);

    if (lane < cellCount) {
        uint cx = (lane % cellsAcross);
        uint cy = (lane / cellsAcross);
        int2 cellBase = (int2(groupOrigin) + (int2((int(cx) - 1), (int(cy) - 1)) * int(rate)));
        uint subpixels = (rate * rate);
        uint turn = ((passGroup.temporal != 0u) ? (passGroup.historyFrames & (subpixels - 1u)) : 0u);
        bool interior = ((cx >= 1u) && ((cx + 1u) < cellsAcross) && (cy >= 1u) && ((cy + 1u) < cellsAcross));

        uint chosenPixel = 0xFFFFFFFFu;
        float chosenT = 0.0;
        uint chosenNormal = SDF_VISIBILITY_ZERO_NORMAL;
        uint chosenFace = SDF_VISIBILITY_ZERO_NORMAL;

        if (interior) {
            uint2 tileBase = (uint2((cx - 1u), (cy - 1u)) * rate);

            [loop]
            for (uint step = 0u; (step < subpixels); step++) {
                uint idx = ((turn + step) & (subpixels - 1u));
                uint2 sub = (tileBase + uint2((idx % rate), (idx / rate)));
                uint tileSlot = ((sub.y * SDF_SURFACE_TILE_EDGE) + sub.x);
                float candT = sdfSurfaceTileT[tileSlot];

                if (candT > 0.0) {
                    uint2 px = (groupOrigin + sub);

                    chosenPixel = (px.x | (px.y << 16u));
                    chosenT = candT;
                    chosenNormal = sdfSurfaceTileNormal[tileSlot];
                    chosenFace = sdfSurfaceTileFace[tileSlot];
                    break;
                }
            }
        } else {
            int2 cand = clamp((cellBase + int2(int(turn % rate), int(turn / rate))), int2(0, 0), (int2(extent) - 1));
            uint2 px = uint2(cand);

            if (all(px < extent)) {
                SdfMeshSample sample = sdfMeshSampleAt(px);
                SdfMeshHit resolved = (SdfMeshHit)0;

                if (sample.covered && (sample.t < farDistance) && sdfMeshResolveHit(sample.draw, sample.triangleIndex, resolved)) {
                    SdfPixel bp = sdfPixelAt(view, px, viewIndex);
                    float3 bpPoint = sdfPixelSurfacePoint(bp, sample.t);
                    float3 bpFace;
                    float bpCurvature = 0.0;
                    int bpSlot = sdfMeshHitFrameSlot(resolved);
                    float3 bpNormal = sdfMeshSurfaceNormal(resolved, bpPoint, bp.rayDirection, bpFace, bpCurvature, bpSlot);

                    chosenPixel = (px.x | (px.y << 16u));
                    chosenT = sample.t;
                    chosenNormal = sdfVisibilityPackNormal(bpNormal);
                    chosenFace = sdfVisibilityPackNormal(bpFace);
                }
            }
        }

        sdfSurfaceCellPixel[lane] = chosenPixel;
        sdfSurfaceCellT[lane] = chosenT;
        sdfSurfaceCellNormal[lane] = chosenNormal;
        sdfSurfaceCellFace[lane] = chosenFace;
        sdfSurfaceCellNeeded[lane] = 0u;
        sdfSurfaceCellValue[lane] = -1.0;
    }
}

float sdfSurfaceCellCompatibility(ViewportData view, uint cell, float3 surfacePoint, float3 normal, float planeScale) {
    uint packedPixel = sdfSurfaceCellPixel[cell];

    if (packedPixel == 0xFFFFFFFFu) {
        return 0.0;
    }

    uint2 repPixel = uint2((packedPixel & 0xFFFFu), (packedPixel >> 16u));
    float repT = sdfSurfaceCellT[cell];
    float3 repNormal = sdfVisibilityUnpackNormal(sdfSurfaceCellNormal[cell]);
    float2 dims = float2(worldViewDims(view));
    float3 repPoint = (view.position.xyz + (cameraRayDirection(view, ((float2(repPixel) + 0.5) / dims)) * repT));
    float planeGap = (abs(dot((repPoint - surfacePoint), normal)) / planeScale);
    float normalMatch = saturate((dot(repNormal, normal) - 0.5) / 0.5);

    return (exp2(-4.0 * (planeGap * planeGap)) * (normalMatch * normalMatch));
}

void sdfSurfaceTileStage(uint2 pixel, uint2 local, uint lane, uint viewIndex) {
    ViewportData view = worldView();
    uint2 extent = worldViewDims(view);
    uint2 groupOrigin = (pixel - local);
    SdfPixel p = sdfPixelAt(view, pixel, viewIndex);

    SdfMeshSample meshHit = (SdfMeshSample)0;
    SdfMeshHit resolved = (SdfMeshHit)0;
    bool hit = false;

    if (p.active) {
        meshHit = sdfMeshSampleAt(p.pixel);
        hit = (meshHit.covered && (meshHit.t < p.farDistance));
        if (hit) {
            hit = sdfMeshResolveHit(meshHit.draw, meshHit.triangleIndex, resolved);
        }
    }

    SdfVisibilityRecordValue value;
    value.visibility.t = (hit ? meshHit.t : p.farDistance);
    value.visibility.identity = (hit ? sdfVisibilityIdentity(SDF_VISIBILITY_KIND_MESH, meshHit.draw) : 0u);
    value.visibility.material = (hit ? sdfMeshMaterial(resolved) : 0);
    value.triangleIndex = (hit ? meshHit.triangleIndex : 0u);
    value.frameSlot = (hit ? sdfMeshHitFrameSlot(resolved) : SDF_TRANSFORM_SLOT_NONE);
    value.objectKey = 0u;
    value.cut = false;
    value.normal = float3(0.0, 0.0, 0.0);
    value.curvature = 0.0;
    value.ambient = 1.0;
    value.shadows = float4(1.0, 1.0, 1.0, 1.0);
    value.shadowTint = float3(1.0, 1.0, 1.0);

    float3 surfacePoint = float3(0.0, 0.0, 0.0);
    float3 face = float3(0.0, 0.0, 0.0);
    uint packedNormal = SDF_VISIBILITY_ZERO_NORMAL;
    uint packedFace = SDF_VISIBILITY_ZERO_NORMAL;

    if (hit) {
        surfacePoint = sdfPixelSurfacePoint(p, meshHit.t);
        float3 rawFace;
        float3 normal = sdfMeshSurfaceNormal(resolved, surfacePoint, p.rayDirection, rawFace, value.curvature, value.frameSlot);
        uint flags = sdfMeshRecordWord(resolved.record + SDF_MESH_FLAGS_WORD);

        value.objectKey = (flags >> SDF_MESH_OBJECT_KEY_SHIFT);
        value.cut = (((flags & SDF_MESH_CLIP_FLAG) != 0u) && (sdfMeshClipDistance(resolved.record, surfacePoint) < ((3.0 * p.pixelFootprint) * meshHit.t)));
        value.normal = normal;
        packedNormal = sdfVisibilityPackNormal(normal);
        packedFace = sdfVisibilityPackNormal(rawFace);
        face = sdfVisibilityUnpackNormal(packedFace);
    }

    sdfSurfaceTileT[lane] = (hit ? meshHit.t : 0.0);
    sdfSurfaceTileNormal[lane] = packedNormal;
    sdfSurfaceTileFace[lane] = packedFace;
    if (lane == 0u) {
        sdfSurfaceQueueCount = 0u;
        sdfSurfaceFilterFlag = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    uint aoRate = max((passGroup.surfaceQuality.x & 0xFFu), 1u);
    uint aoSamples = max((passGroup.surfaceQuality.x >> 8u), 2u);
    uint shadowSearchRate = max((passGroup.surfaceQuality.y & 0xFFu), 1u);
    uint shadowSearchTaps = max((passGroup.surfaceQuality.y >> 8u), 4u);
    uint shadowFilterTaps = max((passGroup.surfaceQuality.z & 0xFFu), 4u);
    float shadowContactTexels = max(asfloat(passGroup.surfaceQuality.w), 0.1);
    uint builtCellRate = 0u;

    // Phase 2: Screen-space ambient occlusion (reduced-rate compacted evaluation + tangent-plane bilateral upsample).
    if (!worldAoDisabled()) {
        uint pyramidWords;
        uint pyramidStride;

        sdfMeshPyramid.GetDimensions(pyramidWords, pyramidStride);
        uint pyramidLevels = sdfMeshPyramidLevelsWithin(extent, pyramidWords);

        if (aoRate == 1u) {
            if (hit) {
                value.ambient = sdfMeshAmbient(p, surfacePoint, value.normal, meshHit.t, aoSamples, pyramidLevels);
            }
        } else {
            uint cellsAcross = ((SDF_SURFACE_TILE_EDGE / aoRate) + 2u);
            uint cellCount = (cellsAcross * cellsAcross);

            sdfSurfaceBuildCells(view, groupOrigin, extent, p.farDistance, viewIndex, aoRate, lane);
            builtCellRate = aoRate;
            if ((lane < cellCount) && (sdfSurfaceCellPixel[lane] != 0xFFFFFFFFu)) {
                uint slot;

                InterlockedAdd(sdfSurfaceQueueCount, 1u, slot);
                sdfSurfaceQueue[slot] = lane;
            }
            GroupMemoryBarrierWithGroupSync();

            uint aoCount = sdfSurfaceQueueCount;

            if (lane < aoCount) {
                uint cell = sdfSurfaceQueue[lane];
                uint packedRep = sdfSurfaceCellPixel[cell];
                uint2 repPixel = uint2((packedRep & 0xFFFFu), (packedRep >> 16u));
                float repT = sdfSurfaceCellT[cell];
                float3 repNormal = sdfVisibilityUnpackNormal(sdfSurfaceCellNormal[cell]);
                SdfPixel rep = sdfPixelAt(view, repPixel, viewIndex);
                float3 repPoint = sdfPixelSurfacePoint(rep, repT);

                sdfSurfaceCellValue[cell] = sdfMeshAmbient(rep, repPoint, repNormal, repT, aoSamples, pyramidLevels);
            }
            GroupMemoryBarrierWithGroupSync();

            if (hit) {
                float2 grid = (((float2(local) + 0.5) / float(aoRate)) + 0.5);
                uint2 baseCell = min(uint2(floor(grid)), uint2((cellsAcross - 2u), (cellsAcross - 2u)));
                float2 frac = saturate(grid - float2(baseCell));
                float planeScale = max(((2.0 * p.pixelFootprint) * meshHit.t) * float(aoRate), 1.0e-4);
                float aoSum = 0.0;
                float weightSum = 0.0;

                [unroll]
                for (uint corner = 0u; (corner < 4u); corner++) {
                    uint2 next = uint2((corner & 1u), (corner >> 1u));
                    uint cell = (((baseCell.y + next.y) * cellsAcross) + (baseCell.x + next.x));
                    float2 bilinear = lerp((1.0 - frac), frac, float2(next));
                    float w = ((bilinear.x * bilinear.y) * sdfSurfaceCellCompatibility(view, cell, surfacePoint, value.normal, planeScale));

                    aoSum += (w * sdfSurfaceCellValue[cell]);
                    weightSum += w;
                }

                value.ambient = ((weightSum > 1.0e-4)
                    ? (aoSum / weightSum)
                    : sdfMeshAmbient(p, surfacePoint, value.normal, meshHit.t, max((aoSamples >> 1u), 2u), pyramidLevels));
            }
        }
    }

    // Phase 3: Cascaded soft shadows (per-pixel block classifier, tile-wide Lit/Umbra skip, reduced-rate motion-stable
    // penumbra search, and compacted GatherRed penumbra PCF).
    if (!worldSoftShadowsDisabled() && (passGroup.meshShadowCount > 0u)) {
        float demand = (hit ? sdfMaterialShadowDemand(value.visibility.material) : 1.0);

        if (hit) {
            value.shadows = float4(-1.0, -1.0, -1.0, -1.0);
        }

        if ((shadowSearchRate > 1u) && (builtCellRate != shadowSearchRate)) {
            GroupMemoryBarrierWithGroupSync();
            sdfSurfaceBuildCells(view, groupOrigin, extent, p.farDistance, viewIndex, shadowSearchRate, lane);
            builtCellRate = shadowSearchRate;
            GroupMemoryBarrierWithGroupSync();
        }

        uint shadowCellsAcross = ((shadowSearchRate > 1u) ? ((SDF_SURFACE_TILE_EDGE / shadowSearchRate) + 2u) : 0u);
        uint shadowCellCount = (shadowCellsAcross * shadowCellsAcross);

        [loop]
        for (uint role = 0u; (role < SDF_SHADOW_ROLES); role++) {
            uint first = SDF_MESH_SHADOW_ENTRIES;

            [unroll]
            for (uint entry = 0u; (entry < SDF_MESH_SHADOW_ENTRIES); entry++) {
                if ((first == SDF_MESH_SHADOW_ENTRIES) && (entry < passGroup.meshShadowCount) && (sdfComponent(passGroup.meshShadowRoles, entry) == role)) {
                    first = entry;
                }
            }
            if (first >= SDF_MESH_SHADOW_ENTRIES) {
                continue;
            }

            if (lane == 0u) {
                sdfSurfaceFilterFlag = 0u;
                sdfSurfaceQueueCount = 0u;
            }
            if (lane < shadowCellCount) {
                sdfSurfaceCellNeeded[lane] = 0u;
                sdfSurfaceCellValue[lane] = -1.0;
            }
            GroupMemoryBarrierWithGroupSync();

            bool queriesRole = (hit && ((demand <= -1.0) || (dot(value.normal, -sdfMeshCascadeAt(first).forward) > demand)));
            float roleVisibility = 1.0;
            float roleCoverage = 0.0;
            float3 roleTint = float3(1.0, 1.0, 1.0);
            bool needsFilter = false;
            float maxFilterTexels = SdfMeshShadowMaxTexels;
            SdfShadowReceiver receiver = (SdfShadowReceiver)0;

            if (queriesRole && sdfMeshShadowSelectCascade(surfacePoint, face, role, receiver.cascade, roleCoverage)) {
                sdfMeshShadowBuildReceiver(receiver.cascade, surfacePoint, face, receiver);
                uint shadowClass = sdfMeshShadowClass(receiver.cascade, receiver.c, receiver.side, receiver.texel, receiver.receiver, receiver.gradient, receiver.texelWorld, receiver.slope, receiver.cone, receiver.clearance, receiver.exit, shadowContactTexels, receiver.optical, maxFilterTexels);

                if (shadowClass == SdfShadowClassLit) {
                    roleVisibility = 1.0;
                } else if (shadowClass == SdfShadowClassUmbra) {
                    roleVisibility = 0.0;
                } else {
                    needsFilter = true;
                    InterlockedOr(sdfSurfaceFilterFlag, 1u);
                    if (shadowSearchRate > 1u) {
                        float2 grid = (((float2(local) + 0.5) / float(shadowSearchRate)) + 0.5);
                        uint2 baseCell = min(uint2(floor(grid)), uint2((shadowCellsAcross - 2u), (shadowCellsAcross - 2u)));

                        InterlockedOr(sdfSurfaceCellNeeded[(baseCell.y * shadowCellsAcross) + baseCell.x], 1u);
                        InterlockedOr(sdfSurfaceCellNeeded[(baseCell.y * shadowCellsAcross) + (baseCell.x + 1u)], 1u);
                        InterlockedOr(sdfSurfaceCellNeeded[((baseCell.y + 1u) * shadowCellsAcross) + baseCell.x], 1u);
                        InterlockedOr(sdfSurfaceCellNeeded[((baseCell.y + 1u) * shadowCellsAcross) + (baseCell.x + 1u)], 1u);
                    }
                }
            }
            GroupMemoryBarrierWithGroupSync();

            if (sdfSurfaceFilterFlag != 0u) {
                float filterTexels = -1.0;

                if (shadowSearchRate > 1u) {
                    if ((lane < shadowCellCount) && (sdfSurfaceCellNeeded[lane] != 0u) && (sdfSurfaceCellPixel[lane] != 0xFFFFFFFFu)) {
                        uint slot;

                        InterlockedAdd(sdfSurfaceQueueCount, 1u, slot);
                        sdfSurfaceQueue[slot] = lane;
                    }
                    GroupMemoryBarrierWithGroupSync();

                    uint searchCount = sdfSurfaceQueueCount;

                    if (lane < searchCount) {
                        uint cell = sdfSurfaceQueue[lane];
                        uint packedRep = sdfSurfaceCellPixel[cell];
                        uint2 repPixel = uint2((packedRep & 0xFFFFu), (packedRep >> 16u));
                        float repT = sdfSurfaceCellT[cell];
                        float3 repFace = sdfVisibilityUnpackNormal(sdfSurfaceCellFace[cell]);
                        SdfPixel rep = sdfPixelAt(view, repPixel, viewIndex);
                        float3 repPoint = sdfPixelSurfacePoint(rep, repT);
                        uint repCascade;
                        float repCoverage;
                        float penumbraWorld = -1.0;

                        if (sdfMeshShadowSelectCascade(repPoint, repFace, role, repCascade, repCoverage)) {
                            SdfShadowReceiver repReceiver;
                            float ignoredMax;

                            sdfMeshShadowBuildReceiver(repCascade, repPoint, repFace, repReceiver);
                            uint ignoredClass = sdfMeshShadowClass(repReceiver.cascade, repReceiver.c, repReceiver.side, repReceiver.texel, repReceiver.receiver, repReceiver.gradient, repReceiver.texelWorld, repReceiver.slope, repReceiver.cone, repReceiver.clearance, repReceiver.exit, shadowContactTexels, repReceiver.optical, ignoredMax);

                            if (ignoredClass == SdfShadowClassUmbra) {
                                penumbraWorld = (ignoredMax * repReceiver.texelWorld);
                            } else if (ignoredClass == SdfShadowClassFilter) {
                                penumbraWorld = sdfMeshShadowSearchPenumbraWorld(repReceiver, shadowSearchTaps);
                            }
                        }
                        sdfSurfaceCellValue[cell] = penumbraWorld;
                    }
                    if (lane == 0u) {
                        sdfSurfaceQueueCount = 0u;
                    }
                    GroupMemoryBarrierWithGroupSync();

                    if (needsFilter) {
                        float2 grid = (((float2(local) + 0.5) / float(shadowSearchRate)) + 0.5);
                        uint2 baseCell = min(uint2(floor(grid)), uint2((shadowCellsAcross - 2u), (shadowCellsAcross - 2u)));
                        float2 frac = saturate(grid - float2(baseCell));
                        float planeScale = max(((2.0 * p.pixelFootprint) * meshHit.t) * float(shadowSearchRate), 1.0e-4);
                        float penumbraSum = 0.0;
                        float blockerWeightSum = 0.0;

                        [unroll]
                        for (uint corner = 0u; (corner < 4u); corner++) {
                            uint2 next = uint2((corner & 1u), (corner >> 1u));
                            uint cell = (((baseCell.y + next.y) * shadowCellsAcross) + (baseCell.x + next.x));
                            float cellPenumbraWorld = sdfSurfaceCellValue[cell];

                            if (cellPenumbraWorld > 0.0) {
                                float2 bilinear = lerp((1.0 - frac), frac, float2(next));
                                float w = ((bilinear.x * bilinear.y) * sdfSurfaceCellCompatibility(view, cell, surfacePoint, value.normal, planeScale));

                                penumbraSum += (w * cellPenumbraWorld);
                                blockerWeightSum += w;
                            }
                        }

                        if (blockerWeightSum > 1.0e-4) {
                            float worldWidth = (penumbraSum / blockerWeightSum);

                            filterTexels = clamp((worldWidth / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                        } else {
                            float centerGap;

                            if (sdfMeshShadowCenterBlocker(receiver, centerGap)) {
                                filterTexels = clamp(((centerGap * receiver.slope) / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                            } else {
                                roleVisibility = 1.0;
                            }
                        }
                    }
                } else if (needsFilter) {
                    float worldWidth = sdfMeshShadowSearchPenumbraWorld(receiver, shadowSearchTaps);

                    if (worldWidth > 0.0) {
                        filterTexels = clamp((worldWidth / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                    } else {
                        roleVisibility = 1.0;
                    }
                }

                if (needsFilter && (filterTexels > 0.0)) {
                    uint slot;

                    sdfSurfacePcfMeta[lane] = (receiver.cascade | (receiver.optical << 4u));
                    sdfSurfacePcfRadius[lane] = filterTexels;
                    InterlockedAdd(sdfSurfaceQueueCount, 1u, slot);
                    sdfSurfaceQueue[slot] = lane;
                }
                GroupMemoryBarrierWithGroupSync();

                uint pcfCount = sdfSurfaceQueueCount;

                if (lane < pcfCount) {
                    uint targetLane = sdfSurfaceQueue[lane];
                    uint2 targetLocal = uint2((targetLane % SDF_SURFACE_TILE_EDGE), (targetLane / SDF_SURFACE_TILE_EDGE));
                    uint2 targetPixel = (groupOrigin + targetLocal);
                    float targetT = sdfSurfaceTileT[targetLane];
                    float3 targetFace = sdfVisibilityUnpackNormal(sdfSurfaceTileFace[targetLane]);
                    SdfPixel tp = sdfPixelAt(view, targetPixel, viewIndex);
                    float3 targetPoint = sdfPixelSurfacePoint(tp, targetT);
                    uint meta = sdfSurfacePcfMeta[targetLane];
                    SdfShadowReceiver targetReceiver;

                    sdfMeshShadowBuildReceiver((meta & 0xFu), targetPoint, targetFace, targetReceiver);
                    targetReceiver.optical = ((meta >> 4u) & 0xFu);

                    float3 targetTint;
                    float targetVisibility = sdfMeshShadowFilter(targetPixel, targetReceiver, sdfSurfacePcfRadius[targetLane], shadowContactTexels, shadowFilterTaps, targetTint);

                    sdfSurfaceRoleVisibility[targetLane] = targetVisibility;
                    if (role == 0u) {
                        sdfSurfaceRoleTint[targetLane] = sdfPackShadowTint(targetTint);
                    }
                }
                GroupMemoryBarrierWithGroupSync();

                if (needsFilter && (filterTexels > 0.0)) {
                    roleVisibility = sdfSurfaceRoleVisibility[lane];
                    if (role == 0u) {
                        roleTint = sdfUnpackShadowTint(sdfSurfaceRoleTint[lane]);
                    }
                }
            }

            if (queriesRole) {
                if (role == 0u) {
                    value.shadows.x = roleVisibility;
                    value.shadows.z = roleCoverage;
                    value.shadowTint = roleTint;
                } else {
                    value.shadows.y = roleVisibility;
                    value.shadows.w = roleCoverage;
                }
            }
        }
    }

    if (p.active) {
        sdfStoreVisibilityRecord(worldVisibilityRecord(p.pixel, p.viewIndex), value);
    }
}

#endif
#endif
