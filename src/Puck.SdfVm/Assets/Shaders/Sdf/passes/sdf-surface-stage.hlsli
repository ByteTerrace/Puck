// The surface pass's stage (SDF_SURFACE_PASS), which reads no field. Each 16x16 workgroup builds every pixel's whole
// visibility record (frame/sdf-visibility.hlsli) from the rasterized mesh target, evaluates screen-space ambient occlusion
// and cascaded shadow blocker searches on a shared reduced-rate cell grid (`passGroup.surfaceQuality`) with tangent-plane
// bilateral upsampling, skips non-penumbra tiles, narrows optical extinction reads to glass shadow blocks, and evaluates
// penumbra percentage-closer filtering with single-instruction 2x2 GatherRed quads, reconstructed by the cubic B-spline over
// 4x4 texels where the penumbra is narrower than the map resolves (sdfMeshShadowSplineTap). Once the records are stored,
// a view that decides its shading rate surveys each 8x8 tile the group holds (sdf-views-rate.hlsli).
#ifndef PASSES_SDF_SURFACE_STAGE_HLSLI
#define PASSES_SDF_SURFACE_STAGE_HLSLI
#ifdef SDF_SURFACE_PASS
#include "sdf-views-rate.hlsli"
#include "../frame/sdf-mesh-pyramid.hlsli"
#include "../frame/sdf-optical-depth.hlsli"
#include "../frame/sdf-shadow-optical.hlsli"
#include "../frame/sdf-shadow-blocks.hlsli"
#include "../frame/sdf-shadow-cascade.hlsli"
#include "Shared/low-discrepancy.hlsli"
#include "Shared/reconstruction.hlsli"

static const float SdfMeshAoBias = 0.1;
static const float SdfMeshAoLift = 2.0;
static const float SdfMeshAoMaxPixels = 128.0;
static const uint SdfMeshAoPyramidShift = 2u;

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

// Maximum reduced-rate cells per 16x16 tile (`aoRate` or `shadowSearchRate` >= 2 -> at most 8x8 = 64 cells).
static const uint SdfSurfaceMaxCells = ((SDF_SURFACE_TILE_EDGE / 2u) * (SDF_SURFACE_TILE_EDGE / 2u));

groupshared uint sdfSurfaceCellPick[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellPixel[SdfSurfaceMaxCells];
groupshared float sdfSurfaceCellT[SdfSurfaceMaxCells];
groupshared float3 sdfSurfaceCellPoint[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellNormal[SdfSurfaceMaxCells];
groupshared float3 sdfSurfaceCellFace[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellNeeded[SdfSurfaceMaxCells];
groupshared float sdfSurfaceCellValue[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceQueue[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceCellRoleMeta[SdfSurfaceMaxCells];
groupshared float sdfSurfaceCellRoleMax[SdfSurfaceMaxCells];
groupshared uint sdfSurfaceOptical[SDF_MESH_SHADOW_ENTRIES];
groupshared uint sdfSurfaceQueueCount;
groupshared uint sdfSurfaceFilterFlag;
groupshared uint sdfSurfaceTileHasHit;

static const float SdfMeshShadowEdgeOnSlope = 4.8989794856;
static const float SdfMeshShadowClearedCap = ((SdfMeshShadowSlopeBias + SdfMeshShadowEdgeOnSlope) * (SdfMeshShadowMaxTexels + 1.5));

float sdfMeshShadowCleared(float clearance, float lateral) {
    return min((clearance * lateral), SdfMeshShadowClearedCap);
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

float sdfMeshAmbient(ViewportData view, uint2 pixel, float3 surfacePoint, float3 normal, float t, float pixelFootprint, uint sampleCount, uint pyramidLevels) {
    float3 rayDir = normalize(surfacePoint - view.position.xyz);
    float forward = (t * dot(rayDir, view.forward.xyz));
    float footprint = (pixelFootprint * forward);
    float3 profile = passGroup.ambientObscurance;
    float worldReach = ((profile.z > 0.0) ? min(profile.x, (profile.z * t)) : profile.x);
    float pixels = min((worldReach / max(footprint, 1.0e-6)), SdfMeshAoMaxPixels);

    if (pixels < 1.0) {
        return 1.0;
    }

    float radius = (pixels * footprint);
    float inverseRadius2 = (1.0 / (radius * radius));
    float2 pattern = sdfMeshPattern(pixel);
    float rotation = (pattern.x * 6.2831853);
    uint2 extent = worldViewDims(view);
    float2 dims = float2(extent);
    float2 invDims = (1.0 / dims);
    float tanHalfFov = view.right.w;
    float aspect = view.up.w;
    float3 baseDir = ((view.forward.xyz + (((-aspect * tanHalfFov) + view.lens.y) * view.right.xyz)) + ((tanHalfFov + view.lens.z) * view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invDims.x) * view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invDims.y) * view.up.xyz);
    float occlusion = 0.0;
    float sRot, cRot;
    sincos(rotation, sRot, cRot);
    float2 rotDir = float2(cRot, sRot);
    // cos/sin(PuckGoldenAngle) for incremental 2D rotation without per-tap transcendentals.
    float cg = cos(PuckGoldenAngle);
    float sg = sin(PuckGoldenAngle);
    float invSamples = (1.0 / float(sampleCount));

    [loop]
    for (uint index = 0u; (index < sampleCount); index++) {
        float reach = (((float(index) + pattern.y) * invSamples) * pixels);
        float2 tap = floor((float2(pixel) + 0.5) + (rotDir * reach));
        rotDir = float2(((rotDir.x * cg) - (rotDir.y * sg)), ((rotDir.x * sg) + (rotDir.y * cg)));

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

        float2 sampleCoord = (source + 0.5);
        float3 tapDir = normalize((baseDir + (sampleCoord.x * stepX)) + (sampleCoord.y * stepY));
        float3 offset = ((view.position.xyz + (tapDir * tapT)) - surfacePoint);
        float distance2 = dot(offset, offset);

        if (distance2 > 0.0) {
            float elevation = ((dot(offset, normal) - (SdfMeshAoLift * footprint)) * rsqrt(distance2));

            occlusion += (saturate(1.0 - (distance2 * inverseRadius2)) * saturate((elevation - SdfMeshAoBias) / (1.0 - SdfMeshAoBias)));
        }
    }

    return exp(-((profile.y * occlusion) / float(sampleCount)));
}

// Gathers the 2x2 reversed-Z depth quad at integer base texel `base` in one instruction: w=(0,0), z=(1,0), x=(0,1), y=(1,1).
float4 sdfMeshShadowGather4(uint cascade, float2 base, float invSide, bool exit) {
    float2 uv = sdfMeshShadowGatherCoordinate(base, invSide);

    if (cascade == 0u) { return (exit ? meshShadowNearExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowNear.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    if (cascade == 1u) { return (exit ? meshShadowFarExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowFar.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    if (cascade == 2u) { return (exit ? meshShadowSecondExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowSecond.GatherRed(samplers[SDF_FILTER_NEAREST], uv)); }
    return (exit ? meshShadowDistantExit.GatherRed(samplers[SDF_FILTER_NEAREST], uv) : meshShadowDistant.GatherRed(samplers[SDF_FILTER_NEAREST], uv));
}
// The 2x2 texels a bilinear read at `centre` (sdfMeshShadowQuadAbout's coordinates) blends, gathered at once, with their
// bilinear shares (frame/sdf-shadow-cascade.hlsli). The filter, the blocker search and the receiver's own layer
// each sum their own per-corner term over it.
SdfShadowBilinearQuad sdfMeshShadowBilinearQuad(uint cascade, float2 centre, float invSide, bool exit) {
    SdfShadowBilinearQuad quad = sdfMeshShadowQuadAbout(centre);

    quad.raw = sdfMeshShadowGather4(cascade, quad.base, invSide, exit);
    return quad;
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
    uint entry = sdfMeshShadowOpticalWord(cascade, sdfShadowOpticalEntryWord(word));

    if (entry == 0u) {
        return false;
    }

    float3 depths = sdfShadowOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, word)).xxx;

    if (optical == SdfShadowOpticalColor) {
        uint color = sdfShadowOpticalColorWord(side, cell);

        depths.y = sdfShadowOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, color));
        depths.z = sdfShadowOpticalDepthOf(sdfMeshShadowOpticalWord(cascade, color + 1u));
    }
    depths = max(depths, 0.0);
    if (!any(depths > 0.0)) {
        return false;
    }

    glassCaster = (c.near + asfloat(~entry));
    glassOcclusion = (1.0 - exp(-depths));
    return true;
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
    bool uniformBlock = (WaveActiveAllEqual(cascade) && WaveActiveAllEqual(first));

    if (!uniformBlock || WaveIsFirstLane()) {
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
    }
    if (uniformBlock) {
        plane = uint3(WaveReadLaneFirst(plane.x), WaveReadLaneFirst(plane.y), WaveReadLaneFirst(plane.z));
        rest = uint3(WaveReadLaneFirst(rest.x), WaveReadLaneFirst(rest.y), WaveReadLaneFirst(rest.z));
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
// block's apron holds no glass extinction, and outputs `maxFilterTexels` so reduced-rate penumbra upsampling never widens
// past the block's proven umbra reach.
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

struct SdfShadowSelection {
    SdfMeshCascade c;
    uint cascade;
    uint side;
    float texelWorld;
    float facing;
    bool exit;
    float2 plane;
    float depth;
};

void sdfMeshShadowBuildReceiverFromSelection(SdfShadowSelection sel, uint optical, float3 face, out SdfShadowReceiver r) {
    float4 parameters = passGroup.meshShadowParameters;
    float edgeOn = ((sel.facing > 0.0) ? max(sel.facing, SdfMeshShadowEdgeOnFacing) : min(sel.facing, -SdfMeshShadowEdgeOnFacing));
    float3 lightNormal = float3(dot(face, sel.c.right), dot(face, sel.c.up), edgeOn);

    r.c = sel.c;
    r.cascade = sel.cascade;
    r.side = sel.side;
    r.optical = optical;
    r.exit = sel.exit;
    r.texel = sdfMeshCascadeTexel(sel.plane, float(sel.side));
    r.receiver = (sel.depth - parameters.x);
    r.gradient = (float2((-lightNormal.x * sel.c.aspect), lightNormal.y) * (sel.texelWorld / lightNormal.z));
    r.texelWorld = sel.texelWorld;
    r.slope = puckComponent(passGroup.meshShadowSlopes, sel.cascade);
    r.cone = (1.0 / max(r.slope, 1.0e-4));
    r.clearance = (SdfMeshShadowSlopeBias + (length(float2((lightNormal.x * sel.c.aspect), lightNormal.y))
        * max(((1.0 / max(abs(sel.facing), 1.0e-3)) - (1.0 / abs(edgeOn))), 0.0)));
}

void sdfMeshShadowBuildReceiverCore(uint cascade, uint optical, float3 surfacePoint, float3 face, out SdfShadowReceiver r) {
    float4 parameters = passGroup.meshShadowParameters;
    uint side = puckComponent(passGroup.meshShadowTexels, cascade);
    SdfShadowSelection sel;
    sel.c = sdfMeshCascadeAt(cascade);
    sel.cascade = cascade;
    sel.side = side;
    sel.texelWorld = ((2.0 * sel.c.halfHeight) / float(side));
    sel.facing = dot(face, sel.c.forward);
    sel.exit = (sel.facing > 0.0);
    float3 biased = (surfacePoint + ((sel.exit ? -sel.c.forward : face) * (parameters.y * sel.texelWorld)));

    sdfMeshCascadeProject(sel.c, biased, sel.plane, sel.depth);
    sdfMeshShadowBuildReceiverFromSelection(sel, optical, face, r);
}

float sdfMeshShadowMeasureOwn(SdfShadowReceiver r) {
    // The plane and the clearance stand for the receiver's own surface about it as the light sees it, so they hold only
    // while the light sees that surface there.
    SdfShadowBilinearQuad ownQuad = sdfMeshShadowBilinearQuad(r.cascade, (r.texel - 0.5), (1.0 / float(r.side)), r.exit);
    float invAllowance = (1.0 / ((SdfMeshShadowSlopeBias * SdfMeshShadowNearTexels) * r.texelWorld));
    float own = 0.0;

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float2 next = sdfMeshShadowCornerOffset(corner);
        float lead = ((r.receiver + dot(r.gradient, (((ownQuad.base + next) + 0.5) - r.texel))) - sdfMeshShadowCaster(r.c, sdfMeshShadowQuadDepth(ownQuad.raw, corner)));

        own += (ownQuad.weights[corner] * saturate(2.0 - (lead * invAllowance)));
    }
    return own;
}

void sdfMeshShadowBuildReceiver(uint cascade, float3 surfacePoint, float3 face, out SdfShadowReceiver r, out float ownOut) {
    sdfMeshShadowBuildReceiverCore(cascade, sdfSurfaceOptical[cascade], surfacePoint, face, r);
    float own = sdfMeshShadowMeasureOwn(r);
    ownOut = own;
    r.gradient *= own;
    r.clearance *= own;
}

// Block-first receiver build and classification: resolves provably lit and provably umbra blocks for all own in [0, 1]
// before fetching the receiver's own-layer GatherRed quad, reading the block header at most once.
uint sdfMeshShadowClassifyReceiver(SdfShadowSelection sel, float3 face, float contactTexels, out SdfShadowReceiver r, out float ownOut, out float maxFilterTexels) {
    uint cascade = sel.cascade;
    sdfMeshShadowBuildReceiverFromSelection(sel, sdfSurfaceOptical[cascade], face, r);
    ownOut = 1.0;
    maxFilterTexels = SdfMeshShadowMaxTexels;
#if defined(SDF_SURFACE_OMIT_SHADOW_CLASSES)
    float own = sdfMeshShadowMeasureOwn(r);
    ownOut = own;
    r.gradient *= own;
    r.clearance *= own;
    return SdfShadowClassFilter;
#else
    float reach = float(SDF_SHADOW_BLOCK_APRON);

    if (any(r.texel < reach) || any(r.texel > (float(r.side) - reach))) {
        float own = sdfMeshShadowMeasureOwn(r);
        ownOut = own;
        r.gradient *= own;
        r.clearance *= own;
        return SdfShadowClassFilter;
    }

    uint2 at = (uint2(r.texel) / SDF_SHADOW_BLOCK_EDGE);
    SdfShadowBlock block = sdfMeshShadowBlock(cascade, sdfShadowBlockWord(r.side, at, r.exit));

    if ((block.flags & SdfShadowBlockReduced) == 0u) {
        float own = sdfMeshShadowMeasureOwn(r);
        ownOut = own;
        r.gradient *= own;
        r.clearance *= own;
        return SdfShadowClassFilter;
    }
    if ((block.flags & SdfShadowBlockGlass) == 0u) {
        r.optical = SdfShadowOpticalNone;
    }

    float span = (r.c.far - r.c.near);
    float2 offset = (r.texel - ((float2(at) + 0.5) * float(SDF_SHADOW_BLOCK_EDGE)));
    float stand = ((r.c.far - ((block.plane.x + dot(block.plane.yz, offset)) * span)) - r.receiver);
    float2 planeSlope = (-span * block.plane.yz);
    float epsilon = ((1.0e-5 * span) + (1.0e-3 * r.texelWorld));
    float minWidest = max(contactTexels, 1.0);
    float soft = (SdfMeshShadowSoftTexels * r.texelWorld);
    float maxLeaning = (max(abs(planeSlope.x), abs(planeSlope.x - r.gradient.x)) + max(abs(planeSlope.y), abs(planeSlope.y - r.gradient.y)));
    float farthestMax = ((((SdfMeshShadowMaxTexels + 0.5) * maxLeaning) - stand) + (span * block.high));

    if ((farthestMax <= -epsilon) && (r.optical == SdfShadowOpticalNone)) {
        return SdfShadowClassLit;
    }

    float widestMax = clamp(((farthestMax * r.slope) / r.texelWorld), minWidest, SdfMeshShadowMaxTexels);
    float halfMax = (widestMax + 1.0);
    float latMax = (widestMax + 1.4143);
    float blockPlaneSlope = (abs(planeSlope.x) + abs(planeSlope.y));
    float blockingMin = ((((span * block.low) - stand) - (halfMax * maxLeaning)) - (r.texelWorld * sdfMeshShadowCleared(r.clearance, latMax)));
    float inConeMin = ((((span * block.low) - stand) - (halfMax * blockPlaneSlope))
        - ((r.texelWorld * r.cone) * max((latMax - SdfMeshShadowNearTexels), 0.0)));

    if ((blockingMin >= (soft + epsilon)) && (inConeMin >= (soft + epsilon))) {
        maxFilterTexels = widestMax;
        return SdfShadowClassUmbra;
    }

    float own = sdfMeshShadowMeasureOwn(r);
    ownOut = own;
    r.gradient *= own;
    r.clearance *= own;

    float2 lean = (planeSlope - r.gradient);
    float leaning = (abs(lean.x) + abs(lean.y));
    float farthest = ((((SdfMeshShadowMaxTexels + 0.5) * leaning) - stand) + (span * block.high));

    if (farthest <= -epsilon) {
        return ((r.optical != SdfShadowOpticalNone) ? SdfShadowClassFilter : SdfShadowClassLit);
    }

    float widest = clamp(((farthest * r.slope) / r.texelWorld), minWidest, SdfMeshShadowMaxTexels);
    maxFilterTexels = widest;
    float halfSide = (widest + 1.0);
    float lateral = (widest + 1.4143);
    float blocking = ((((span * block.low) - stand) - (halfSide * leaning)) - (r.texelWorld * sdfMeshShadowCleared(r.clearance, lateral)));
    float inCone = ((((span * block.low) - stand) - (halfSide * blockPlaneSlope))
        - ((r.texelWorld * r.cone) * max((lateral - SdfMeshShadowNearTexels), 0.0)));

    return (((blocking >= (soft + epsilon)) && (inCone >= (soft + epsilon))) ? SdfShadowClassUmbra : SdfShadowClassFilter);
#endif
}

bool sdfMeshShadowSelectCascade(float3 surfacePoint, float3 face, uint role, out SdfShadowSelection selection, out float coverage) {
    float4 parameters = passGroup.meshShadowParameters;
    bool answered = false;
    uint count = min(passGroup.meshShadowCount, SDF_MESH_SHADOW_ENTRIES);

    selection = (SdfShadowSelection)0;
    selection.cascade = SDF_MESH_SHADOW_ENTRIES;
    coverage = 0.0;

    [loop]
    for (uint cascade = 0u; (cascade < count); cascade++) {
        if (puckComponent(passGroup.meshShadowRoles, cascade) != role) {
            continue;
        }
        uint side = puckComponent(passGroup.meshShadowTexels, cascade);
        float texels = float(side);
        SdfMeshCascade c = sdfMeshCascadeAt(cascade);
        float facing = dot(face, c.forward);
        bool exit = (facing > 0.0);
        float texelWorld = ((2.0 * c.halfHeight) / texels);
        float3 biased = (surfacePoint + ((exit ? -c.forward : face) * (parameters.y * texelWorld)));
        float2 plane;
        float depth;

        sdfMeshCascadeProject(c, biased, plane, depth);
        if (any(abs(plane) > 0.97) || (depth <= c.near) || (depth >= c.far)) {
            continue;
        }

        coverage = max(coverage, saturate(((0.97 - max(abs(plane.x), abs(plane.y))) * (0.5 * texels)) / SdfMeshShadowBandTexels));
        if (!answered) {
            answered = true;
            selection.c = c;
            selection.cascade = cascade;
            selection.side = side;
            selection.texelWorld = texelWorld;
            selection.facing = facing;
            selection.exit = exit;
            selection.plane = plane;
            selection.depth = depth;
        }
        if (coverage >= 1.0) {
            break;
        }
    }

    return answered;
}


// The glass a filter tap reads over its texels: whether glass extinction stands over the tap's centre texel, the
// nearest glass caster there and the extinction it casts. A tap reads it once at its centre rather than at each texel.
struct SdfShadowGlass {
    bool held;
    float caster;
    float3 occlusion;
};
SdfShadowGlass sdfMeshShadowGlassAt(SdfShadowReceiver r, int2 texel) {
    SdfShadowGlass glass;

    glass.held = false;
    glass.caster = r.c.far;
    glass.occlusion = float3(0.0, 0.0, 0.0);
    if (r.optical != SdfShadowOpticalNone) {
        glass.held = sdfMeshShadowSampleOptical(r.optical, r.cascade, r.c, r.side, texel, glass.caster, glass.occlusion);
    }
    return glass;
}
// Adds one shadow texel's test to a filter's sums, weighed by `share`: the texel at index `at`, whose reversed-Z depth
// is `depth`, against the receiver's plane carried to the texel (its gradient), blocked over a ramp of `soft` metres past
// the caster, and where no opaque caster blocks it, by the glass over the tap (`glass`).
void sdfMeshShadowTexelTerm(SdfShadowReceiver r, float2 at, float depth, float share, float soft, SdfShadowGlass glass, inout float3 lit, inout float3 known) {
    float caster = sdfMeshShadowCaster(r.c, depth);
    float2 delta = ((at + 0.5) - r.texel);
    float lateral = length(delta);
    float cleared = (r.texelWorld * sdfMeshShadowCleared(r.clearance, lateral));
    float coneDrop = (r.texelWorld * max(((lateral - SdfMeshShadowNearTexels) * r.cone), 0.0));
    float gapX = (((r.receiver + dot(r.gradient, delta)) - cleared) - caster);
    float gapY = ((r.receiver - coneDrop) - caster);
    float3 occlusion = float3(1.0, 1.0, 1.0);

    if (glass.held && (gapX <= 0.0)) {
        gapX = (((r.receiver + dot(r.gradient, delta)) - cleared) - glass.caster);
        gapY = ((r.receiver - coneDrop) - glass.caster);
        occlusion = glass.occlusion;
    }

    float3 blocked = (saturate(gapX / soft) * occlusion);
    float3 open = (1.0 - blocked);

    lit += (share * open);
    known += (share * (open + (blocked * saturate(gapY / soft))));
}
// The weight a blocker outside the light's cone over the receiver takes in the penumbra estimate against one inside it:
// the penumbra is the in-cone blockers' wherever any stand, so a sunlit spot under a slab keeps the slab's, and the
// others' only where none do.
static const float SdfMeshShadowOutOfCone = 0.0625;

// One blocker-search tap: the 2x2 texels about `texel + offset` gathered at once, each a blocker where its caster stands in
// front of the receiver's plane carried to it, weighed by its bilinear share, so a tap's blockers come and go continuously
// as the receiver moves rather than a texel at a time, its glass read once at its centre. Adds each blocker's weight (its
// share, times SdfMeshShadowOutOfCone outside the light's cone over the receiver) to `blockers.x` and that weight over its
// gap to `blockers.y`.
void sdfMeshShadowSearchTap(SdfShadowReceiver r, float invSide, float2 offset, inout float2 blockers) {
    SdfShadowBilinearQuad quad = sdfMeshShadowBilinearQuad(r.cascade, ((r.texel + offset) - 0.5), invSide, r.exit);
    SdfShadowGlass glass = sdfMeshShadowGlassAt(r, int2(floor(r.texel + offset)));

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float caster = sdfMeshShadowCaster(r.c, sdfMeshShadowQuadDepth(quad.raw, corner));
        float2 delta = (((quad.base + sdfMeshShadowCornerOffset(corner)) + 0.5) - r.texel);
        float plane = (r.receiver + dot(r.gradient, delta));
        float coned = (r.receiver - (r.texelWorld * max(((length(delta) - SdfMeshShadowNearTexels) * r.cone), 0.0)));

        if (glass.held && ((plane - caster) <= 0.0)) {
            caster = glass.caster;
        }

        float gap = (plane - caster);

        if (gap > 0.0) {
            float weight = (quad.weights[corner] * (((coned - caster) > 0.0) ? 1.0 : SdfMeshShadowOutOfCone));

            blockers += float2(weight, (weight / max(gap, 1.0e-5)));
        }
    }
}
// The contact-hardening blocker search over a disc of SdfMeshShadowMaxTexels texels, its taps on the rotated spiral of
// the 4x4 pattern synced with `views-filter` (sdfMeshPattern): the world-space penumbra radius, in metres, the light's
// slope times the blockers' harmonic mean gap (sdfMeshShadowSearchTap's weights), or 0.0 where no blocker stands in front
// of the receiver. The harmonic mean leans toward the nearest blockers, as contact hardening asks, and moves continuously
// as a tap's blockers come and go, where the nearest single texel jumps from texel to texel and draws the lattice into
// a wide penumbra's edge.
float sdfMeshShadowSearchPenumbraWorld(uint2 patternPixel, SdfShadowReceiver r, uint searchTaps) {
    float2 pattern = sdfMeshPattern(patternPixel);
    float rotation = (pattern.x * 6.2831853);
    float invSide = (1.0 / float(r.side));
    float2 blockers = float2(0.0, 0.0);

    float sRot, cRot;
    sincos(rotation, sRot, cRot);
    float2 rotDir = float2(cRot, sRot);
    float cg = cos(PuckGoldenAngle);
    float sg = sin(PuckGoldenAngle);
    float invSearch = (1.0 / float(searchTaps));

    [loop]
    for (uint tap = 0u; (tap < searchTaps); tap++) {
        float radius = sqrt((float(tap) + pattern.y) * invSearch);

        sdfMeshShadowSearchTap(r, invSide, (rotDir * (radius * SdfMeshShadowMaxTexels)), blockers);
        rotDir = float2(((rotDir.x * cg) - (rotDir.y * sg)), ((rotDir.x * sg) + (rotDir.y * cg)));
    }

    return ((blockers.x > 0.0) ? max(((blockers.x / blockers.y) * r.slope), 1.0e-5) : 0.0);
}

// One bilinearly weighted 2x2 PCF tap fetched with a single GatherRed instruction, its glass read once at its centre.
void sdfMeshShadowFilterTap(SdfShadowReceiver r, float invSide, float2 offset, float soft, inout float3 lit, inout float3 known) {
    SdfShadowBilinearQuad quad = sdfMeshShadowBilinearQuad(r.cascade, ((r.texel + offset) - 0.5), invSide, r.exit);
    SdfShadowGlass glass = sdfMeshShadowGlassAt(r, int2(floor(r.texel + offset)));

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        sdfMeshShadowTexelTerm(r, (quad.base + sdfMeshShadowCornerOffset(corner)), sdfMeshShadowQuadDepth(quad.raw, corner), quad.weights[corner], soft, glass, lit, known);
    }
}
// The texel-limited filter: the receiver's own position reconstructed over the 4x4 texels about it by the cubic B-spline
// (puckCubicBSplineWeights), four gathers, its glass read once at its texel. A filter of a texel or less, of the bilinear
// taps' binary tests, draws the texel lattice along every edge as a staircase: a shadow map resolves an edge no finer than
// its texel, and the spline's read of it is smooth across texels at about the width of one, where a sharper penumbra
// than the map holds is the texel's edge.
void sdfMeshShadowSplineTap(SdfShadowReceiver r, float invSide, float soft, inout float3 lit, inout float3 known) {
    float2 centre = (r.texel - 0.5);
    float2 corner = floor(centre);
    float4 wx = puckCubicBSplineWeights(centre.x - corner.x);
    float4 wy = puckCubicBSplineWeights(centre.y - corner.y);
    SdfShadowGlass glass = sdfMeshShadowGlassAt(r, int2(floor(r.texel)));

    [loop]
    for (uint quad = 0u; (quad < 4u); quad++) {
        uint2 first = uint2((2u * (quad & 1u)), (2u * (quad >> 1u)));
        float2 base = ((corner - 1.0) + float2(first));
        float4 raw = sdfMeshShadowGather4(r.cascade, base, invSide, r.exit);

        [unroll]
        for (uint texel = 0u; (texel < 4u); texel++) {
            uint2 at = (first + uint2((texel & 1u), (texel >> 1u)));

            sdfMeshShadowTexelTerm(r, (base + sdfMeshShadowCornerOffset(texel)),sdfMeshShadowQuadDepth(raw, texel), (wx[at.x] * wy[at.y]), soft, glass, lit, known);
        }
    }
}

// The visibility of a role's filtered tests, `lit` over `known` (sdfMeshShadowTexelTerm), the most of any channel, and the
// colour it transmits.
float sdfMeshShadowFiltered(float3 lit, float3 known, out float3 transmitted) {
    float3 channels = float3(
        ((known.x > 0.0) ? (lit.x / known.x) : 1.0),
        ((known.y > 0.0) ? (lit.y / known.y) : 1.0),
        ((known.z > 0.0) ? (lit.z / known.z) : 1.0)
    );
    float visibility = max(channels.x, max(channels.y, channels.z));

    transmitted = ((visibility > 0.0) ? saturate(channels / visibility) : float3(1.0, 1.0, 1.0));
    return visibility;
}

// Scalar opaque texel test (r.optical == SdfShadowOpticalNone): avoids 3-channel glass accumulators and divisions.
void sdfMeshShadowTexelTermOpaque(SdfShadowReceiver r, float2 delta, float depth, float share, float invSoft, float clearWorld, float clearCapWorld, float coneWorld, inout float lit, inout float known) {
    float caster = sdfMeshShadowCaster(r.c, depth);
    float lateral = length(delta);
    float cleared = min((clearWorld * lateral), clearCapWorld);
    float coneDrop = (coneWorld * max((lateral - SdfMeshShadowNearTexels), 0.0));
    float gapX = (((r.receiver + dot(r.gradient, delta)) - cleared) - caster);
    float blocked = saturate(gapX * invSoft);
    float open = (1.0 - blocked);

    lit += (share * open);
    known += (share * (open + (blocked * saturate(((r.receiver - coneDrop) - caster) * invSoft))));
}

void sdfMeshShadowFilterTapOpaque(SdfShadowReceiver r, float invSide, float2 offset, float soft, float invSoft, float clearWorld, float clearCapWorld, float coneWorld, inout float lit, inout float known) {
    SdfShadowBilinearQuad quad = sdfMeshShadowBilinearQuad(r.cascade, ((r.texel + offset) - 0.5), invSide, r.exit);
    float2 d0 = ((quad.base + 0.5) - r.texel);
    float plane0 = (r.receiver + dot(r.gradient, d0));
    float maxRaw = max(max(quad.raw.x, quad.raw.y), max(quad.raw.z, quad.raw.w));
    float maxPlane = (plane0 + max(r.gradient.x, 0.0) + max(r.gradient.y, 0.0));

    // Reversed-Z: maxRaw yields the nearest caster depth in the 2x2 quad; if still behind the receiver plane, all four are open.
    if (sdfMeshShadowCaster(r.c, maxRaw) >= maxPlane) {
        lit += 1.0;
        known += 1.0;
        return;
    }
    float minRaw = min(min(quad.raw.x, quad.raw.y), min(quad.raw.z, quad.raw.w));
    if (minRaw > 0.0) {
        float minPlane = (plane0 + min(r.gradient.x, 0.0) + min(r.gradient.y, 0.0));
        float maxLat = length(max(abs(d0), abs(d0 + 1.0)));
        float maxCleared = min((clearWorld * maxLat), clearCapWorld);
        float maxConeDrop = (coneWorld * max((maxLat - SdfMeshShadowNearTexels), 0.0));
        if (sdfMeshShadowCaster(r.c, minRaw) <= (min((minPlane - maxCleared), (r.receiver - maxConeDrop)) - soft)) {
            known += 1.0;
            return;
        }
    }
    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        sdfMeshShadowTexelTermOpaque(r, (d0 + sdfMeshShadowCornerOffset(corner)), sdfMeshShadowQuadDepth(quad.raw, corner), quad.weights[corner], invSoft, clearWorld, clearCapWorld, coneWorld, lit, known);
    }
}

void sdfMeshShadowSplineTapOpaque(SdfShadowReceiver r, float invSide, float soft, float invSoft, float clearWorld, float clearCapWorld, float coneWorld, out float lit, out float known) {
    float2 centre = (r.texel - 0.5);
    float2 corner = floor(centre);
    float2 base0 = (corner - 1.0);
    float4 raw0 = sdfMeshShadowGather4(r.cascade, base0, invSide, r.exit);
    float4 raw1 = sdfMeshShadowGather4(r.cascade, (base0 + float2(2.0, 0.0)), invSide, r.exit);
    float4 raw2 = sdfMeshShadowGather4(r.cascade, (base0 + float2(0.0, 2.0)), invSide, r.exit);
    float4 raw3 = sdfMeshShadowGather4(r.cascade, (base0 + float2(2.0, 2.0)), invSide, r.exit);
    float4 maxPair = max(max(raw0, raw1), max(raw2, raw3));
    float maxRaw = max(max(maxPair.x, maxPair.y), max(maxPair.z, maxPair.w));
    float2 dOrigin = ((base0 + 0.5) - r.texel);
    float plane0 = (r.receiver + dot(r.gradient, dOrigin));
    float maxPlane = (plane0 + (3.0 * (max(r.gradient.x, 0.0) + max(r.gradient.y, 0.0))));

    if (sdfMeshShadowCaster(r.c, maxRaw) >= maxPlane) {
        lit = 1.0;
        known = 1.0;
        return;
    }
    float4 minPair = min(min(raw0, raw1), min(raw2, raw3));
    float minRaw = min(min(minPair.x, minPair.y), min(minPair.z, minPair.w));
    if (minRaw > 0.0) {
        float minPlane = (plane0 + (3.0 * (min(r.gradient.x, 0.0) + min(r.gradient.y, 0.0))));
        float maxLat = length(max(abs(dOrigin), abs(dOrigin + 3.0)));
        float maxCleared = min((clearWorld * maxLat), clearCapWorld);
        float maxConeDrop = (coneWorld * max((maxLat - SdfMeshShadowNearTexels), 0.0));
        if (sdfMeshShadowCaster(r.c, minRaw) <= (min((minPlane - maxCleared), (r.receiver - maxConeDrop)) - soft)) {
            lit = 0.0;
            known = 1.0;
            return;
        }
    }

    float4 wx = puckCubicBSplineWeights(centre.x - corner.x);
    float4 wy = puckCubicBSplineWeights(centre.y - corner.y);
    lit = 0.0;
    known = 0.0;

    [loop]
    for (uint q = 0u; (q < 4u); q++) {
        uint2 first = uint2((2u * (q & 1u)), (2u * (q >> 1u)));
        float2 qDelta = (dOrigin + float2(first));
        float4 raw = ((q == 0u) ? raw0 : ((q == 1u) ? raw1 : ((q == 2u) ? raw2 : raw3)));

        [unroll]
        for (uint texel = 0u; (texel < 4u); texel++) {
            uint2 step = uint2((texel & 1u), (texel >> 1u));
            uint2 at = (first + step);

            sdfMeshShadowTexelTermOpaque(r, (qDelta + float2(step)), sdfMeshShadowQuadDepth(raw, texel), (wx[at.x] * wy[at.y]), invSoft, clearWorld, clearCapWorld, coneWorld, lit, known);
        }
    }
}

// A role's visibility through a filter of `filterTexels` texels' radius: the texel-limited spline (sdfMeshShadowSplineTap)
// at a texel or less, the rotated spiral of bilinear taps from two texels, and between the two each weighed by its share,
// so a penumbra estimate that crosses a texel's width widens the filter continuously.
float sdfMeshShadowFilter(uint2 pixel, SdfShadowReceiver r, float filterTexels, float contactTexels, uint maxFilterTaps, out float3 transmitted) {
    float invSide = (1.0 / float(r.side));
    float soft = (SdfMeshShadowSoftTexels * r.texelWorld);
    float spline = saturate(2.0 - filterTexels);

    [branch] if (r.optical == SdfShadowOpticalNone) {
        float invSoft = (1.0 / soft);
        float clearWorld = (r.texelWorld * r.clearance);
        float clearCapWorld = (r.texelWorld * SdfMeshShadowClearedCap);
        float coneWorld = (r.texelWorld * r.cone);
        float lit = 0.0;
        float known = 0.0;

        if (spline > 0.0) {
            float splineLit;
            float splineKnown;

            sdfMeshShadowSplineTapOpaque(r, invSide, soft, invSoft, clearWorld, clearCapWorld, coneWorld, splineLit, splineKnown);
            lit += (spline * splineLit);
            known += (spline * splineKnown);
        }
        if (spline < 1.0) {
            float2 pattern = sdfMeshPattern(pixel);
            float rotation = (pattern.x * 6.2831853);
            uint minTaps = min(4u, maxFilterTaps);
            float tapShare = saturate((filterTexels - contactTexels) / max(((SdfMeshShadowMaxTexels * 0.65) - contactTexels), 0.25));
            uint taps = clamp(uint(round(lerp(float(minTaps), float(maxFilterTaps), tapShare))), minTaps, maxFilterTaps);
            float spiralLit = 0.0;
            float spiralKnown = 0.0;
            float sRot, cRot;
            sincos(rotation, sRot, cRot);
            float2 rotDir = float2(cRot, sRot);
            float cg = cos(PuckGoldenAngle);
            float sg = sin(PuckGoldenAngle);
            float invTaps = (1.0 / float(taps));

            [loop]
            for (uint tap = 0u; (tap < taps); tap++) {
                float radius = sqrt((float(tap) + pattern.y) * invTaps);

                sdfMeshShadowFilterTapOpaque(r, invSide, (rotDir * (radius * filterTexels)), soft, invSoft, clearWorld, clearCapWorld, coneWorld, spiralLit, spiralKnown);
                rotDir = float2(((rotDir.x * cg) - (rotDir.y * sg)), ((rotDir.x * sg) + (rotDir.y * cg)));
            }
            float w = ((1.0 - spline) * invTaps);
            lit += (w * spiralLit);
            known += (w * spiralKnown);
        }
        transmitted = float3(1.0, 1.0, 1.0);
        return ((known > 0.0) ? (lit / known) : 1.0);
    }

    float3 lit = float3(0.0, 0.0, 0.0);
    float3 known = float3(0.0, 0.0, 0.0);

    if (spline > 0.0) {
        float3 splineLit = float3(0.0, 0.0, 0.0);
        float3 splineKnown = float3(0.0, 0.0, 0.0);

        sdfMeshShadowSplineTap(r, invSide, soft, splineLit, splineKnown);
        lit += (spline * splineLit);
        known += (spline * splineKnown);
    }
    if (spline < 1.0) {
        float2 pattern = sdfMeshPattern(pixel);
        float rotation = (pattern.x * 6.2831853);
        uint minTaps = min(4u, maxFilterTaps);
        float tapShare = saturate((filterTexels - contactTexels) / max(((SdfMeshShadowMaxTexels * 0.65) - contactTexels), 0.25));
        uint taps = clamp(uint(round(lerp(float(minTaps), float(maxFilterTaps), tapShare))), minTaps, maxFilterTaps);
        float3 spiralLit = float3(0.0, 0.0, 0.0);
        float3 spiralKnown = float3(0.0, 0.0, 0.0);

        float sRot, cRot;
        sincos(rotation, sRot, cRot);
        float2 rotDir = float2(cRot, sRot);
        float cg = cos(PuckGoldenAngle);
        float sg = sin(PuckGoldenAngle);
        float invTaps = (1.0 / float(taps));

        [loop]
        for (uint tap = 0u; (tap < taps); tap++) {
            float radius = sqrt((float(tap) + pattern.y) * invTaps);

            sdfMeshShadowFilterTap(r, invSide, (rotDir * (radius * filterTexels)), soft, spiralLit, spiralKnown);
            rotDir = float2(((rotDir.x * cg) - (rotDir.y * sg)), ((rotDir.x * sg) + (rotDir.y * cg)));
        }
        lit += (((1.0 - spline) / float(taps)) * spiralLit);
        known += (((1.0 - spline) / float(taps)) * spiralKnown);
    }
    return sdfMeshShadowFiltered(lit, known, transmitted);
}

// Elects one hit representative per `rate x rate` cell directly from the 256 active threads (rotating subpixel preference
// with `historyFrames` in temporal views) and writes its exact world position, shading normal and geometric face normal
// into shared memory without extra triangle decodes or ray unprojections.
void sdfSurfaceBuildCells(uint2 pixel, uint2 local, uint lane, uint rate, bool hit, float hitT, float3 surfacePoint, uint packedNormal, float3 face) {
    uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);
    uint cellCount = (cellsAcross * cellsAcross);

    if (lane < cellCount) {
        sdfSurfaceCellPick[lane] = 0xFFFFFFFFu;
        sdfSurfaceCellPixel[lane] = 0xFFFFFFFFu;
        sdfSurfaceCellNeeded[lane] = 0u;
        sdfSurfaceCellValue[lane] = -1.0;
    }
    if (lane == 0u) {
        sdfSurfaceQueueCount = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    uint cell = 0u;
    if (hit) {
        uint2 cellCoord = (local / rate);
        uint subpixels = (rate * rate);
        uint turn = ((passGroup.temporal != 0u) ? (passGroup.historyFrames & (subpixels - 1u)) : 0u);
        uint subIndex = (((local.y % rate) * rate) + (local.x % rate));
        uint rank = (((subIndex + subpixels) - turn) & (subpixels - 1u));

        cell = ((cellCoord.y * cellsAcross) + cellCoord.x);
        InterlockedMin(sdfSurfaceCellPick[cell], ((rank << 8u) | lane));
    }
    GroupMemoryBarrierWithGroupSync();

    if (hit && ((sdfSurfaceCellPick[cell] & 0xFFu) == lane)) {
        sdfSurfaceCellPixel[cell] = (pixel.x | (pixel.y << 16u));
        sdfSurfaceCellT[cell] = hitT;
        sdfSurfaceCellPoint[cell] = surfacePoint;
        sdfSurfaceCellNormal[cell] = packedNormal;
        sdfSurfaceCellFace[cell] = face;
    }
    GroupMemoryBarrierWithGroupSync();
}

// The 2x2 cells of a tile's `rate x rate` grid a pixel at `local` within its tile blends, and its bilinear fractions
// between them: the grid's coordinate of a cell's centre is the cell's index, so a pixel's coordinate is clamped into the
// tile's cells, never past the last cell's centre to the one before it. The base cell stops one short of the last, so the
// four cells lie inside the tile; a pixel past the last centre (the tile's last half cell) takes that cell whole through
// its fraction of one, as the first half cell takes the first. Every reduced-rate read of the surface pass's cells goes
// through here: the occlusion's blend, and the shadow search's marking and its blend.
void sdfSurfaceCellFootprint(uint2 local, uint rate, out uint2 baseCell, out float2 frac) {
    uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);
    float2 grid = clamp((((float2(local) + 0.5) / float(rate)) - 0.5), 0.0, float(cellsAcross - 1u));

    baseCell = min(uint2(floor(grid)), uint2((cellsAcross - 2u), (cellsAcross - 2u)));
    frac = saturate(grid - float2(baseCell));
}

float sdfSurfaceCellCompatibility(uint cell, float3 surfacePoint, float3 normal, float invPlaneScale) {
    if (sdfSurfaceCellPixel[cell] == 0xFFFFFFFFu) {
        return 0.0;
    }

    float3 repNormal = sdfVisibilityUnpackNormal(sdfSurfaceCellNormal[cell]);
    float normalMatch = saturate((dot(repNormal, normal) - 0.5) * 2.0);
    float planeGap = (abs(dot((sdfSurfaceCellPoint[cell] - surfacePoint), normal)) * invPlaneScale);
    float planeMatch = saturate(1.0 - (2.0 * (planeGap * planeGap)));

    return ((planeMatch * planeMatch) * (normalMatch * normalMatch));
}

void sdfSurfaceTileStage(uint2 pixel, uint2 local, uint lane, uint viewIndex) {
    ViewportData view = worldView();
    uint2 extent = worldViewDims(view);
    bool active = all(pixel < extent);
    float farDistance = worldFarDistance(view);
    float pixelFootprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));

    SdfMeshSample meshHit = (SdfMeshSample)0;
    SdfMeshHit resolved = (SdfMeshHit)0;
    bool hit = false;

    if (active) {
        meshHit = sdfMeshSampleAt(pixel);
        hit = (meshHit.covered && (meshHit.t < farDistance));
        if (hit) {
            hit = sdfMeshResolveHit(meshHit.draw, meshHit.triangleIndex, resolved);
        }
    }

    SdfVisibilityRecordValue value;
    value.visibility.t = (hit ? meshHit.t : farDistance);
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
    value.barycentric = float4(0.0, 0.0, 0.0, 0.0);

    float3 surfacePoint = float3(0.0, 0.0, 0.0);
    float3 face = float3(0.0, 0.0, 0.0);
    uint packedNormal = SDF_VISIBILITY_ZERO_NORMAL;

    if (hit) {
        float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
        surfacePoint = (view.position.xyz + (rayDirection * meshHit.t));
        float3 normal = sdfMeshSurfaceNormal(resolved, surfacePoint, rayDirection, face, value.curvature, value.frameSlot, value.barycentric);
        uint flags = sdfMeshRecordWord(resolved.record + SDF_MESH_FLAGS_WORD);

        value.objectKey = sdfMeshRecordWord(resolved.record + SDF_MESH_EDGE_KEY_WORD);
        value.cut = (((flags & SDF_MESH_CLIP_FLAG) != 0u) && (sdfMeshClipDistance(resolved.record, surfacePoint) < ((3.0 * pixelFootprint) * meshHit.t)));
        value.normal = normal;
        packedNormal = sdfVisibilityPackNormal(normal);
    }

    // The rate survey starts here, so its reads overlap the phases below; their barriers publish its anchors (`fenced`).
    bool rateDecides = sdfViewsRateDecides(sdfViewMode(view));
    bool rateCameraStill = ((passGroup.previousView[0].w != 0.0)
        && all(passGroup.previousView[0].xyz == view.position.xyz)
        && all(passGroup.previousView[1].xyz == view.right.xyz)
        && all(passGroup.previousView[2].xyz == view.up.xyz)
        && all(passGroup.previousView[3].xyz == view.forward.xyz));
    uint2 rateKeys = uint2(value.visibility.identity, (asuint(value.visibility.material) & SdfVisibilityMaterialMask));
    bool rateSmooth = sdfViewsRateSurveyBegin(rateDecides, rateCameraStill, local, active, hit, rateKeys, surfacePoint, value.normal, resolved);
    if (lane == 0u) {
        sdfSurfaceTileHasHit = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    if (WaveActiveAnyTrue(hit) && WaveIsFirstLane()) {
        sdfSurfaceTileHasHit = 1u;
    }
    GroupMemoryBarrierWithGroupSync();
    bool tileHasHit = (sdfSurfaceTileHasHit != 0u);
    bool fenced = true;

    uint aoRate = max((passGroup.surfaceQuality.x & 0xFFu), 1u);
    uint aoSamples = max((passGroup.surfaceQuality.x >> 8u), 2u);
    uint shadowSearchRate = max((passGroup.surfaceQuality.y & 0xFFu), 1u);
    uint shadowSearchTaps = max((passGroup.surfaceQuality.y >> 8u), 4u);
    uint shadowFilterTaps = max((passGroup.surfaceQuality.z & 0xFFu), 4u);
    float shadowContactTexels = max(asfloat(passGroup.surfaceQuality.w), 0.25);
    uint builtCellRate = 0u;

    // Phase 2: Screen-space ambient occlusion (reduced-rate compacted evaluation + fast tangent-plane bilateral upsample).
    if (and(tileHasHit, !worldAoDisabled())) {
        uint pyramidWords;
        uint pyramidStride;

        sdfMeshPyramid.GetDimensions(pyramidWords, pyramidStride);
        uint pyramidLevels = sdfMeshPyramidLevelsWithin(extent, pyramidWords);

        if (aoRate == 1u) {
            if (hit) {
                value.ambient = sdfMeshAmbient(view, pixel, surfacePoint, value.normal, meshHit.t, pixelFootprint, aoSamples, pyramidLevels);
            }
        } else {
            uint cellsAcross = (SDF_SURFACE_TILE_EDGE / aoRate);
            uint cellCount = (cellsAcross * cellsAcross);

            sdfSurfaceBuildCells(pixel, local, lane, aoRate, hit, meshHit.t, surfacePoint, packedNormal, face);
            builtCellRate = aoRate;
            fenced = true;
            {
                bool enqueueAo = ((lane < cellCount) && (sdfSurfaceCellPixel[lane] != 0xFFFFFFFFu));
                uint waveCount = WaveActiveCountBits(enqueueAo);
                uint waveBase = 0u;
                if ((waveCount > 0u) && WaveIsFirstLane()) {
                    InterlockedAdd(sdfSurfaceQueueCount, waveCount, waveBase);
                }
                waveBase = WaveReadLaneFirst(waveBase);
                if (enqueueAo) {
                    sdfSurfaceQueue[waveBase + WavePrefixCountBits(enqueueAo)] = lane;
                }
            }
            GroupMemoryBarrierWithGroupSync();

            uint aoCount = sdfSurfaceQueueCount;

            if (lane < aoCount) {
                uint cell = sdfSurfaceQueue[lane];
                uint packedRep = sdfSurfaceCellPixel[cell];
                uint2 repPixel = uint2((packedRep & 0xFFFFu), (packedRep >> 16u));
                float repT = sdfSurfaceCellT[cell];
                float3 repPoint = sdfSurfaceCellPoint[cell];
                float3 repNormal = sdfVisibilityUnpackNormal(sdfSurfaceCellNormal[cell]);

                sdfSurfaceCellValue[cell] = sdfMeshAmbient(view, repPixel, repPoint, repNormal, repT, pixelFootprint, aoSamples, pyramidLevels);
            }
            GroupMemoryBarrierWithGroupSync();

            if (hit) {
                uint2 baseCell;
                float2 frac;

                sdfSurfaceCellFootprint(local, aoRate, baseCell, frac);
                float invPlaneScale = (1.0 / max((((2.0 * pixelFootprint) * meshHit.t) * float(aoRate)), 1.0e-4));
                float aoSum = 0.0;
                float weightSum = 0.0;

                [unroll]
                for (uint corner = 0u; (corner < 4u); corner++) {
                    uint2 next = uint2((corner & 1u), (corner >> 1u));
                    uint cell = (((baseCell.y + next.y) * cellsAcross) + (baseCell.x + next.x));
                    float2 bilinear = lerp((1.0 - frac), frac, float2(next));
                    float w = ((bilinear.x * bilinear.y) * sdfSurfaceCellCompatibility(cell, surfacePoint, value.normal, invPlaneScale));

                    aoSum += (w * sdfSurfaceCellValue[cell]);
                    weightSum += w;
                }

                value.ambient = ((weightSum > 1.0e-4)
                    ? (aoSum / weightSum)
                    : sdfMeshAmbient(view, pixel, surfacePoint, value.normal, meshHit.t, pixelFootprint, max((aoSamples >> 1u), 2u), pyramidLevels));
            }
        }
    }

    // Phase 3: Cascaded soft shadows (low-VGPR per-pixel block classification, tile-wide skip, reduced-rate blocker search,
    // and direct GatherRed penumbra PCF).
    if (and(tileHasHit, and(!worldSoftShadowsDisabled(), (passGroup.meshShadowCount > 0u)))) {
        float demand = (hit ? sdfMaterialShadowDemand(value.visibility.material) : 1.0);

        if (hit) {
            value.shadows = float4(-1.0, -1.0, -1.0, -1.0);
        }

        if (and((shadowSearchRate > 1u), (builtCellRate != shadowSearchRate))) {
            GroupMemoryBarrierWithGroupSync();
            sdfSurfaceBuildCells(pixel, local, lane, shadowSearchRate, hit, meshHit.t, surfacePoint, packedNormal, face);
            builtCellRate = shadowSearchRate;
        }

        uint shadowCellsAcross = ((shadowSearchRate > 1u) ? (SDF_SURFACE_TILE_EDGE / shadowSearchRate) : 0u);
        uint shadowCellCount = (shadowCellsAcross * shadowCellsAcross);
        if (lane < 3u) {
            uint optSide = puckComponent(passGroup.meshShadowTexels, lane);
            uint optWords = 0u;
            uint optStride;
            if (lane == 0u) { meshShadowNearOptical.GetDimensions(optWords, optStride); }
            else if (lane == 1u) { meshShadowFarOptical.GetDimensions(optWords, optStride); }
            else { meshShadowSecondOptical.GetDimensions(optWords, optStride); }
            sdfSurfaceOptical[lane] = ((optWords < sdfShadowOpticalBitmap(optSide)) ? SdfShadowOpticalNone
                : (sdfShadowOpticalHoldsColor(optWords, optSide) ? SdfShadowOpticalColor : SdfShadowOpticalGrey));
        } else if (lane == 3u) {
            sdfSurfaceOptical[3] = SdfShadowOpticalNone;
        }
        uint myShadowCell = ((shadowSearchRate > 1u) ? (((local.y / shadowSearchRate) * shadowCellsAcross) + (local.x / shadowSearchRate)) : 0u);
        bool isShadowCellRep = ((shadowSearchRate > 1u) && hit && ((sdfSurfaceCellPick[myShadowCell] & 0xFFu) == lane));

        [loop]
        for (uint role = 0u; (role < SDF_SHADOW_ROLES); role++) {
            uint first = SDF_MESH_SHADOW_ENTRIES;

            [unroll]
            for (uint entry = 0u; (entry < SDF_MESH_SHADOW_ENTRIES); entry++) {
                if (and(and((first == SDF_MESH_SHADOW_ENTRIES), (entry < passGroup.meshShadowCount)), (puckComponent(passGroup.meshShadowRoles, entry) == role))) {
                    first = entry;
                }
            }
            if (first >= SDF_MESH_SHADOW_ENTRIES) {
                continue;
            }

            // A group spans several waves, and another wave may still read the cell values, the queue or the flag (the
            // occlusion's blend above, a preceding role's penumbra) when this one resets them: without this barrier a
            // pixel's penumbra read a reset cell at random and its shadow flipped between frames on unchanged inputs.
            GroupMemoryBarrierWithGroupSync();
            fenced = true;
            if (lane == 0u) {
                sdfSurfaceFilterFlag = 0u;
                sdfSurfaceQueueCount = 0u;
            }
            if (lane < shadowCellCount) {
                sdfSurfaceCellNeeded[lane] = 0u;
                sdfSurfaceCellValue[lane] = -1.0;
                sdfSurfaceCellRoleMeta[lane] = 0xFFFFFFFEu;
            }
            GroupMemoryBarrierWithGroupSync();

            bool queriesRole = (hit && ((demand <= -1.0) || (dot(value.normal, -sdfMeshCascadeAt(first).forward) > demand)));
            float roleVisibility = 1.0;
            float roleCoverage = 0.0;
            float3 roleTint = float3(1.0, 1.0, 1.0);
            uint cascadeMeta = 0xFFu;
            float maxFilterTexels = SdfMeshShadowMaxTexels;
            bool needsFilter = false;
            uint repMeta = 0xFFFFFFFFu;

            if (queriesRole) {
                SdfShadowSelection chosen;

                if (sdfMeshShadowSelectCascade(surfacePoint, face, role, chosen, roleCoverage)) {
                    SdfShadowReceiver r;
                    float own;
                    uint shadowClass = sdfMeshShadowClassifyReceiver(chosen, face, shadowContactTexels, r, own, maxFilterTexels);

                    cascadeMeta = (r.cascade | (r.optical << 4u) | ((uint)round(saturate(own) * 4095.0) << 8u));
                    repMeta = (cascadeMeta | (shadowClass << 20u));
                    if (shadowClass == SdfShadowClassLit) {
                        roleVisibility = 1.0;
                    } else if (shadowClass == SdfShadowClassUmbra) {
                        roleVisibility = 0.0;
                    } else {
                        needsFilter = true;
                        if (shadowSearchRate > 1u) {
                            uint2 baseCell;
                            float2 frac;

                            sdfSurfaceCellFootprint(local, shadowSearchRate, baseCell, frac);
                            uint row0 = (baseCell.y * shadowCellsAcross);
                            uint row1 = ((baseCell.y + 1u) * shadowCellsAcross);
                            sdfSurfaceCellNeeded[row0 + baseCell.x] = 1u;
                            sdfSurfaceCellNeeded[row0 + (baseCell.x + 1u)] = 1u;
                            sdfSurfaceCellNeeded[row1 + baseCell.x] = 1u;
                            sdfSurfaceCellNeeded[row1 + (baseCell.x + 1u)] = 1u;
                        }
                    }
                }
                if (isShadowCellRep) {
                    sdfSurfaceCellRoleMeta[myShadowCell] = repMeta;
                    sdfSurfaceCellRoleMax[myShadowCell] = maxFilterTexels;
                }
            }
            if (WaveActiveAnyTrue(needsFilter) && WaveIsFirstLane()) {
                sdfSurfaceFilterFlag = 1u;
            }
            GroupMemoryBarrierWithGroupSync();

            if (sdfSurfaceFilterFlag != 0u) {
                if (shadowSearchRate > 1u) {
                    {
                        bool enqueueSearch = ((lane < shadowCellCount) && (sdfSurfaceCellNeeded[lane] != 0u) && (sdfSurfaceCellPixel[lane] != 0xFFFFFFFFu));
                        uint waveCount = WaveActiveCountBits(enqueueSearch);
                        uint waveBase = 0u;
                        if ((waveCount > 0u) && WaveIsFirstLane()) {
                            InterlockedAdd(sdfSurfaceQueueCount, waveCount, waveBase);
                        }
                        waveBase = WaveReadLaneFirst(waveBase);
                        if (enqueueSearch) {
                            sdfSurfaceQueue[waveBase + WavePrefixCountBits(enqueueSearch)] = lane;
                        }
                    }
                    GroupMemoryBarrierWithGroupSync();

                    uint searchCount = sdfSurfaceQueueCount;

                    if (lane < searchCount) {
                        uint cell = sdfSurfaceQueue[lane];
                        uint packedRep = sdfSurfaceCellPixel[cell];
                        uint2 repPixel = uint2((packedRep & 0xFFFFu), (packedRep >> 16u));
                        float3 repPoint = sdfSurfaceCellPoint[cell];
                        float3 repFace = sdfSurfaceCellFace[cell];
                        uint cachedMeta = sdfSurfaceCellRoleMeta[cell];
                        float penumbraWorld = -1.0;

                        if (cachedMeta < 0xFFFFFFFEu) {
                            uint cellClass = ((cachedMeta >> 20u) & 3u);
                            uint cellCascade = (cachedMeta & 0xFu);

                            if (cellClass == SdfShadowClassLit) {
                                penumbraWorld = 0.0;
                            } else if (cellClass == SdfShadowClassUmbra) {
                                SdfMeshCascade umbraCascade = sdfMeshCascadeAt(cellCascade);
                                float umbraTexelWorld = ((2.0 * umbraCascade.halfHeight) / float(puckComponent(passGroup.meshShadowTexels, cellCascade)));

                                penumbraWorld = (sdfSurfaceCellRoleMax[cell] * umbraTexelWorld);
                            } else {
                                SdfShadowReceiver repReceiver;
                                float repOwn = (float((cachedMeta >> 8u) & 0xFFFu) * (1.0 / 4095.0));

                                sdfMeshShadowBuildReceiverCore(cellCascade, ((cachedMeta >> 4u) & 0xFu), repPoint, repFace, repReceiver);
                                repReceiver.gradient *= repOwn;
                                repReceiver.clearance *= repOwn;
                                penumbraWorld = sdfMeshShadowSearchPenumbraWorld(repPixel, repReceiver, shadowSearchTaps);
                            }
                        } else if (cachedMeta == 0xFFFFFFFEu) {
                            SdfShadowSelection repChosen;
                            float repCoverage;

                            if (sdfMeshShadowSelectCascade(repPoint, repFace, role, repChosen, repCoverage)) {
                                SdfShadowReceiver repReceiver;
                                float cellMaxTexels;
                                float repOwn;
                                uint cellClass = sdfMeshShadowClassifyReceiver(repChosen, repFace, shadowContactTexels, repReceiver, repOwn, cellMaxTexels);

                                if (cellClass == SdfShadowClassLit) {
                                    penumbraWorld = 0.0;
                                } else if (cellClass == SdfShadowClassUmbra) {
                                    penumbraWorld = (cellMaxTexels * repReceiver.texelWorld);
                                } else {
                                    penumbraWorld = sdfMeshShadowSearchPenumbraWorld(repPixel, repReceiver, shadowSearchTaps);
                                }
                            }
                        }
                        sdfSurfaceCellValue[cell] = penumbraWorld;
                    }
                    GroupMemoryBarrierWithGroupSync();
                }

                if (needsFilter) {
                    SdfShadowReceiver receiver;
                    float cachedOwn = (float((cascadeMeta >> 8u) & 0xFFFu) * (1.0 / 4095.0));

                    sdfMeshShadowBuildReceiverCore((cascadeMeta & 0xFu), ((cascadeMeta >> 4u) & 0xFu), surfacePoint, face, receiver);
                    receiver.gradient *= cachedOwn;
                    receiver.clearance *= cachedOwn;

                    float filterTexels = -1.0;

                    if (shadowSearchRate > 1u) {
                        uint2 baseCell;
                        float2 frac;

                        sdfSurfaceCellFootprint(local, shadowSearchRate, baseCell, frac);
                        float invPlaneScale = (1.0 / max((((2.0 * pixelFootprint) * meshHit.t) * float(shadowSearchRate)), 1.0e-4));
                        float penumbraSum = 0.0;
                        float blockerWeightSum = 0.0;
                        float validWeightSum = 0.0;

                        [unroll]
                        for (uint corner = 0u; (corner < 4u); corner++) {
                            uint2 next = uint2((corner & 1u), (corner >> 1u));
                            uint cell = (((baseCell.y + next.y) * shadowCellsAcross) + (baseCell.x + next.x));
                            float cellPenumbraWorld = sdfSurfaceCellValue[cell];

                            if (cellPenumbraWorld >= 0.0) {
                                float2 bilinear = lerp((1.0 - frac), frac, float2(next));
                                float w = ((bilinear.x * bilinear.y) * sdfSurfaceCellCompatibility(cell, surfacePoint, value.normal, invPlaneScale));

                                validWeightSum += w;
                                if (cellPenumbraWorld > 0.0) {
                                    penumbraSum += (w * cellPenumbraWorld);
                                    blockerWeightSum += w;
                                }
                            }
                        }

                        // Where no cell's search met a blocker, the smallest filter decides. A sparse search proves no
                        // edge absent, so a receiver it passed over within the smallest filter's reach of an edge reads
                        // that edge as the filter does; a lit answer from a narrower test would cut the filter's ramp
                        // off on the texel lattice, a staircase along every sharp edge.
                        if (blockerWeightSum > 1.0e-4) {
                            filterTexels = clamp(((penumbraSum / blockerWeightSum) / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                        } else if (validWeightSum > 0.2) {
                            filterTexels = shadowContactTexels;
                        } else {
                            float fallbackWorld = sdfMeshShadowSearchPenumbraWorld(pixel, receiver, max((shadowSearchTaps >> 1u), 4u));

                            filterTexels = clamp((fallbackWorld / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                        }
                    } else {
                        float worldWidth = sdfMeshShadowSearchPenumbraWorld(pixel, receiver, shadowSearchTaps);

                        filterTexels = clamp((worldWidth / receiver.texelWorld), shadowContactTexels, maxFilterTexels);
                    }

                    if (filterTexels > 0.0) {
                        roleVisibility = sdfMeshShadowFilter(pixel, receiver, filterTexels, shadowContactTexels, shadowFilterTaps, roleTint);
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

    if (active) {
        sdfStoreVisibilityRecord(worldVisibilityRecord(pixel, viewIndex), value);
    }
    sdfViewsRateSurveyEnd(rateDecides, fenced, pixel, local, viewIndex, active, hit, rateKeys, surfacePoint, value.normal, rateSmooth,
        view.position.xyz, pixelFootprint);
}

#endif
#endif
