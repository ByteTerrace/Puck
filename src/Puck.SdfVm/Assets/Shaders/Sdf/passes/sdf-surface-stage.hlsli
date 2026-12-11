// The surface pass's stage (SDF_SURFACE_PASS), which reads no field. Each 16x16 workgroup builds every pixel's visibility
// record (frame/sdf-visibility.hlsli) from the rasterized mesh target and stores all of it but its lighting at once, then
// answers each hit's ambient occlusion and shadow roles as jobs and stores them.
//
// Each kind of answer (the occlusion, each shadow role) elects one representative pixel a cell of its rate
// (`passGroup.surfaceQuality`) among the pixels it serves (sdfSurfaceElect); a representative takes a job, and so does a
// pixel no representative of the cells it blends lies on its surface. The jobs are compacted onto the group's lanes kind
// by kind, each kind starting on a wave of its own, so a wave runs one kind's code and no lane runs a job no pixel asked
// for; every pixel then blends its cells' answers by a tangent-plane bilateral weight (sdfSurfaceBlendOf), or takes its own
// job's. A shadow job selects its cascade, classifies its receiver against the shadow block bounds (lit and umbra end
// there), searches the blockers for the contact-hardening penumbra and filters it, each tap a single-instruction 2x2
// GatherRed quad and the taps gathered four at a time, reconstructed by the cubic B-spline over 4x4 texels where the
// penumbra is narrower than the map resolves (sdfMeshShadowSplineTap). Once the records are stored, a view that decides
// its shading rate surveys each 8x8 tile the group holds (sdf-views-rate.hlsli).
#ifndef PASSES_SDF_SURFACE_STAGE_HLSLI
#define PASSES_SDF_SURFACE_STAGE_HLSLI
#ifdef SDF_SURFACE_PASS
#include "sdf-views-rate.hlsli"
#include "../field/sdf-octahedral.hlsli"
#include "../frame/sdf-mesh-pyramid.hlsli"
#include "../frame/sdf-optical-depth.hlsli"
#include "../frame/sdf-shadow-optical.hlsli"
#include "../frame/sdf-shadow-blocks.hlsli"
#include "../frame/sdf-shadow-cascade.hlsli"
#include "Shared/low-discrepancy.hlsli"
#include "Shared/reconstruction.hlsli"

#define SDF_SURFACE_EXPERIMENT 0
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

// The taps a search, a filter or an occlusion issues before it reads any of them, so a lane waits on memory once for
// each four.
static const uint SdfSurfaceTapBatch = 4u;

static const uint SdfSurfaceLanes = (SDF_SURFACE_TILE_EDGE * SDF_SURFACE_TILE_EDGE);
// The kinds of answer a pixel takes: the occlusion (kind 0), then shadow role r (kind 1 + r). A pixel's flag bit `kind`
// says the kind serves it: it hits, for the occlusion; it queries the role, for a role.
static const uint SdfSurfaceKinds = (1u + SDF_SHADOW_ROLES);
static const uint SdfSurfaceKindAmbient = 0u;
// The surface pass's job rows (SdfWorldPassRecorder.SurfaceDetails), after the rate survey's (SdfSurfaceRateDetail).
static const uint SdfSurfaceAmbientDetail = 1u;
static const uint SdfSurfaceShadowDetail = 2u;

#if (SDF_SHADOW_ROLES != 2) || (SDF_SURFACE_TILE_EDGE != 16)
#error A 16x16 group's pixels carry, queue and answer the occlusion and two shadow roles.
#endif

// What a lane keeps of its hit for the jobs in one word of group memory: its geometric face normal as two 14-bit signed
// octahedral coordinates, and above them its flags (SdfSurfaceKinds). A miss keeps no flags and no normal.
static const float SdfSurfaceCarryScale = 8191.0;
static const uint SdfSurfaceCarryFlagsShift = 28u;
uint sdfSurfaceCarryPack(float3 face, uint flags) {
    int2 q = (int2)round(clamp(sdfOctEncode(face), -1.0, 1.0) * SdfSurfaceCarryScale);

    return ((((uint)q.x & 0x3FFFu) | (((uint)q.y & 0x3FFFu) << 14u)) | (flags << SdfSurfaceCarryFlagsShift));
}
float3 sdfSurfaceCarriedFace(uint carry) {
    int2 q = int2((((int)(carry << 18u)) >> 18), (((int)(carry << 4u)) >> 18));

    return sdfOctDecode(float2(q) / SdfSurfaceCarryScale);
}
uint sdfSurfaceCarriedFlags(uint carry) {
    return ((carry >> SdfSurfaceCarryFlagsShift) & ((1u << SdfSurfaceKinds) - 1u));
}
// A lane's shading normal in one word of group memory, ten signed bits a component: the blends' matches and the
// occlusion's elevation read it within a part in five hundred, without an octahedral decode.
uint sdfSurfaceNormalPack(float3 normal) {
    uint3 q = (uint3)((int3)round(clamp(normal, -1.0, 1.0) * 511.0) + 512);

    return ((q.x | (q.y << 10u)) | (q.z << 20u));
}
float3 sdfSurfaceNormalOf(uint word) {
    return ((float3(((uint3(word, word, word) >> uint3(0u, 10u, 20u)) & 0x3FFu)) - 512.0) * (1.0 / 511.0));
}

// The first light entry of shadow role `role`, SDF_MESH_SHADOW_ENTRIES where the frame holds none. It reads only the pass
// block, so it is uniform across the dispatch.
uint sdfMeshShadowRoleEntry(uint role) {
    uint first = SDF_MESH_SHADOW_ENTRIES;

    [unroll]
    for (uint entry = 0u; (entry < SDF_MESH_SHADOW_ENTRIES); entry++) {
        if (and(and((first == SDF_MESH_SHADOW_ENTRIES), (entry < passGroup.meshShadowCount)), (puckComponent(passGroup.meshShadowRoles, entry) == role))) {
            first = entry;
        }
    }
    return first;
}
// Whether the frame answers occlusion, and shadows. Both read only the pass block, so they are uniform across a dispatch.
bool sdfSurfaceAmbientOn() {
    return !worldAoDisabled();
}
bool sdfSurfaceShadowsOn() {
    return and(!worldSoftShadowsDisabled(), (passGroup.meshShadowCount > 0u));
}

// The cells of a tile at a rate of 2 or 4 (at most 8x8). At a rate of 1 every pixel is its own cell's representative.
static const uint SdfSurfaceMaxCells = ((SDF_SURFACE_TILE_EDGE / 2u) * (SDF_SURFACE_TILE_EDGE / 2u));
static const uint SdfSurfaceLaneMask = 0xFFu;
// The least match (sdfSurfaceMatchWeight, in 255ths) a pixel's own cell's representative must give it for the pixel to
// blend its cells' answers rather than take a job of its own. The occlusion takes any match; a shadow takes only a close
// one, so a pixel on another surface than its cell's never takes the cell's shadow.
static const uint SdfSurfaceAmbientMatchFloor = 1u;
// Where a pixel's word of the jobs it takes keeps those it takes alone.
static const uint SdfSurfaceTakenAlone = 4u;
static const uint SdfSurfaceShadowMatchFloor = 51u;

// Each lane's pixel as the elections, the jobs and the blends read it: its depth along its unnormalized camera ray
// (sdfSurfaceRayAt), so its point is the eye plus the ray times it; its shading normal (sdfSurfaceNormalPack); and its
// face normal and flags (sdfSurfaceCarryPack). A miss holds zeros.
groupshared float sdfSurfaceDepths[SdfSurfaceLanes];
groupshared uint sdfSurfaceNormals[SdfSurfaceLanes];
groupshared uint sdfSurfaceCarries[SdfSurfaceLanes];
// Each kind's representative lane of each cell at a rate of 2 or 4, a byte each, kind after kind: a cell the kind serves
// no pixel of names its first pixel, which the kind does not serve (sdfSurfaceServes).
groupshared uint sdfSurfaceRepresentatives[(SdfSurfaceKinds * SdfSurfaceMaxCells) / 4u];
// Each kind's jobs, the lane of each a byte, SdfSurfaceLanes bytes a kind, and their counts.
groupshared uint sdfSurfaceJobs[(SdfSurfaceKinds * SdfSurfaceLanes) / 4u];
groupshared uint sdfSurfaceJobCounts[SdfSurfaceKinds];
// Each job's answers at its pixel's lane, three words a lane (sdfSurfaceAnswerAmbient and those after it), which the jobs
// of the kinds join by bitwise or.
groupshared uint sdfSurfaceAnswers[3u * SdfSurfaceLanes];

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

// The ambient occlusion at a surface point: `sampleCount` taps of the depth pyramid on the rotated golden spiral of the
// pattern (sdfMeshPattern), each the coarsest level its reach allows, their reads issued SdfSurfaceTapBatch at a time.
// The view's camera rays as an affine function of a pixel's coordinates, unnormalized: the ray through the centre of
// pixel (x, y) is base + (x + 0.5) stepX + (y + 0.5) stepY, cameraRayDirection's ray before it normalizes it.
struct SdfSurfaceRays {
    float3 base;
    float3 stepX;
    float3 stepY;
};
SdfSurfaceRays sdfSurfaceRaysOf(ViewportData view, uint2 extent) {
    float tanHalfFov = view.right.w;
    float aspect = view.up.w;
    float2 invDims = (1.0 / float2(extent));
    SdfSurfaceRays rays;

    rays.base = ((view.forward.xyz + (((-aspect * tanHalfFov) + view.lens.y) * view.right.xyz)) + ((tanHalfFov + view.lens.z) * view.up.xyz));
    rays.stepX = (((2.0 * aspect * tanHalfFov) * invDims.x) * view.right.xyz);
    rays.stepY = (((-2.0 * tanHalfFov) * invDims.y) * view.up.xyz);
    return rays;
}
float3 sdfSurfaceRayAt(SdfSurfaceRays rays, float2 coordinate) {
    return ((rays.base + ((coordinate.x + 0.5) * rays.stepX)) + ((coordinate.y + 0.5) * rays.stepY));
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
    SdfSurfaceRays rays = sdfSurfaceRaysOf(view, extent);
    float occlusion = 0.0;

    [loop]
    for (uint first = 0u; (first < sampleCount); first += SdfSurfaceTapBatch) {
        float4 tapT = float4(0.0, 0.0, 0.0, 0.0);
        float4 sourceX = float4(0.0, 0.0, 0.0, 0.0);
        float4 sourceY = float4(0.0, 0.0, 0.0, 0.0);

        [unroll]
        for (uint k = 0u; (k < SdfSurfaceTapBatch); k++) {
            uint index = (first + k);
            float angle = ((float(index) * PuckGoldenAngle) + rotation);
            float reach = (((float(index) + pattern.y) / float(sampleCount)) * pixels);
            float2 tap = floor((float2(pixel) + 0.5) + (float2(cos(angle), sin(angle)) * reach));
            float2 source = tap;
            float read = 0.0;

            if ((index < sampleCount) && all(tap >= 0.0) && all(tap < dims)) {
                uint level = min(uint(max((int(firstbithigh(uint(reach))) - int(SdfMeshAoPyramidShift)), 0)), pyramidLevels);

                if (level == 0u) {
                    float4 texel = meshVisibility.Load(int3(int2(tap), 0));

                    read = ((texel.y >= 1.0) ? texel.x : 0.0);
                } else {
                    uint word = sdfMeshPyramidWord(extent, level, (uint2(tap) >> level));
                    uint at = sdfMeshPyramid[word + 1u];

                    read = asfloat(sdfMeshPyramid[word]);
                    source = float2(float(at & 0xFFFFu), float(at >> 16u));
                }
            }
            tapT[k] = read;
            sourceX[k] = source.x;
            sourceY[k] = source.y;
        }

        [unroll]
        for (uint k = 0u; (k < SdfSurfaceTapBatch); k++) {
            if (tapT[k] > 0.0) {
                float3 tapDir = normalize(sdfSurfaceRayAt(rays, float2(sourceX[k], sourceY[k])));
                float3 offset = ((view.position.xyz + (tapDir * tapT[k])) - surfacePoint);
                float distance2 = dot(offset, offset);

                if (distance2 > 0.0) {
                    float elevation = ((dot(offset, normal) - (SdfMeshAoLift * footprint)) * rsqrt(distance2));

                    occlusion += (saturate(1.0 - (distance2 * inverseRadius2)) * saturate((elevation - SdfMeshAoBias) / (1.0 - SdfMeshAoBias)));
                }
            }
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
// Four quads of one layer (sdfMeshShadowGather4), the layer chosen once, so the four reads issue together and a lane waits
// on them once.
#define SDF_SHADOW_GATHER_QUADS(layer) \
    raw0 = layer.GatherRed(samplers[SDF_FILTER_NEAREST], sdfMeshShadowGatherCoordinate(base0, invSide)); \
    raw1 = layer.GatherRed(samplers[SDF_FILTER_NEAREST], sdfMeshShadowGatherCoordinate(base1, invSide)); \
    raw2 = layer.GatherRed(samplers[SDF_FILTER_NEAREST], sdfMeshShadowGatherCoordinate(base2, invSide)); \
    raw3 = layer.GatherRed(samplers[SDF_FILTER_NEAREST], sdfMeshShadowGatherCoordinate(base3, invSide));
void sdfMeshShadowGatherQuads(uint cascade, bool exit, float invSide, float2 base0, float2 base1, float2 base2, float2 base3,
    out float4 raw0, out float4 raw1, out float4 raw2, out float4 raw3) {
    if (cascade == 0u) {
        if (exit) { SDF_SHADOW_GATHER_QUADS(meshShadowNearExit) } else { SDF_SHADOW_GATHER_QUADS(meshShadowNear) }
    } else if (cascade == 1u) {
        if (exit) { SDF_SHADOW_GATHER_QUADS(meshShadowFarExit) } else { SDF_SHADOW_GATHER_QUADS(meshShadowFar) }
    } else if (cascade == 2u) {
        if (exit) { SDF_SHADOW_GATHER_QUADS(meshShadowSecondExit) } else { SDF_SHADOW_GATHER_QUADS(meshShadowSecond) }
    } else {
        if (exit) { SDF_SHADOW_GATHER_QUADS(meshShadowDistantExit) } else { SDF_SHADOW_GATHER_QUADS(meshShadowDistant) }
    }
}
#undef SDF_SHADOW_GATHER_QUADS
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

// Whether a receiver's texel lies far enough inside its layer for its block's record to bound every texel its taps read.
bool sdfMeshShadowBlockReaches(uint side, float2 texel) {
    float reach = float(SDF_SHADOW_BLOCK_APRON);

    return (all(texel >= reach) && all(texel <= (float(side) - reach)));
}
// The record of the block a receiver's texel lies in, or one that says nothing (no SdfShadowBlockReduced) where the texel
// lies too near the layer's edge (sdfMeshShadowBlockReaches).
SdfShadowBlock sdfMeshShadowBlockAt(uint cascade, uint side, float2 texel, bool exit) {
    SdfShadowBlock block = (SdfShadowBlock)0;

    if (sdfMeshShadowBlockReaches(side, texel)) {
        block = sdfMeshShadowBlock(cascade, sdfShadowBlockWord(side, (uint2(texel) / SDF_SHADOW_BLOCK_EDGE), exit));
    }
    return block;
}
// Classifies a receiver against its shadow block's plane bounds (`block`, sdfMeshShadowBlockAt), narrows `optical` to
// SdfShadowOpticalNone whenever the block's apron holds no glass extinction, and outputs `maxFilterTexels`, the widest
// penumbra the block's casters can cast over the receiver, which bounds its filter.
uint sdfMeshShadowClass(SdfShadowBlock block, SdfMeshCascade c, uint side, float2 texel, float receiver, float2 gradient, float texelWorld, float slope, float cone, float clearance, float contactTexels, inout uint optical, out float maxFilterTexels) {
    maxFilterTexels = SdfMeshShadowMaxTexels;
#if defined(SDF_SURFACE_OMIT_SHADOW_CLASSES)
    return SdfShadowClassFilter;
#else
    uint2 at = (uint2(texel) / SDF_SHADOW_BLOCK_EDGE);

    if (!sdfMeshShadowBlockReaches(side, texel) || ((block.flags & SdfShadowBlockReduced) == 0u)) {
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

void sdfMeshShadowBuildReceiver(uint cascade, float3 surfacePoint, float3 face, out SdfShadowReceiver r, out SdfShadowBlock block) {
    float4 parameters = passGroup.meshShadowParameters;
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
    r.texel = sdfMeshCascadeTexel(plane, texels);
    r.receiver = (depth - parameters.x);
    r.gradient = (float2((-lightNormal.x * c.aspect), lightNormal.y) * (texelWorld / lightNormal.z));
    r.texelWorld = texelWorld;
    r.slope = puckComponent(passGroup.meshShadowSlopes, cascade);
    r.cone = (1.0 / max(r.slope, 1.0e-4));
    r.clearance = (SdfMeshShadowSlopeBias + (length(float2((lightNormal.x * c.aspect), lightNormal.y))
        * max(((1.0 / max(abs(facing), 1.0e-3)) - (1.0 / abs(edgeOn))), 0.0)));

    // The plane and the clearance stand for the receiver's own surface about it as the light sees it, so they hold only
    // while the light sees that surface there. Where the layer at the receiver's own texels holds a caster in front of the
    // plane by more than the clearance grants at the near band, the receiver lies under a separate surface (a wall under
    // its ceiling): its plane carried to a tap runs up through that surface, and the clearance would excuse the surface as
    // the receiver's own, so the taps compare against the receiver's own depth instead. The share eases out over a second
    // allowance and is read bilinearly over the 2x2 texels about the receiver, each against the plane at its centre, so it
    // moves continuously with the receiver. The block class, the blocker search and the filter all take the receiver from
    // here, which keeps the class's bounds exact for the taps. The receiver's block record (`block`) is read beside the
    // gather, so the class waits on memory with it rather than after it.
    block = sdfMeshShadowBlockAt(cascade, side, r.texel, exit);

    SdfShadowBilinearQuad ownQuad = sdfMeshShadowBilinearQuad(cascade, (r.texel - 0.5), (1.0 / texels), exit);
    float allowance = ((SdfMeshShadowSlopeBias * SdfMeshShadowNearTexels) * texelWorld);
    float own = 0.0;

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float2 next = sdfMeshShadowCornerOffset(corner);
        float lead = ((r.receiver + dot(r.gradient, (((ownQuad.base + next) + 0.5) - r.texel))) - sdfMeshShadowCaster(c, sdfMeshShadowQuadDepth(ownQuad.raw, corner)));

        own += (ownQuad.weights[corner] * saturate(2.0 - (lead / allowance)));
    }
    r.gradient *= own;
    r.clearance *= own;
}

bool sdfMeshShadowSelectCascade(float3 surfacePoint, float3 face, uint role, out uint answeringCascade, out float coverage) {
    float4 parameters = passGroup.meshShadowParameters;
    bool answered = false;
    uint count = min(passGroup.meshShadowCount, SDF_MESH_SHADOW_ENTRIES);

    answeringCascade = SDF_MESH_SHADOW_ENTRIES;
    coverage = 0.0;

    [loop]
    for (uint cascade = 0u; (cascade < count); cascade++) {
        if (puckComponent(passGroup.meshShadowRoles, cascade) != role) {
            continue;
        }
        uint side = puckComponent(passGroup.meshShadowTexels, cascade);
        float texels = float(side);
        SdfMeshCascade c = sdfMeshCascadeAt(cascade);
        bool exit = (dot(face, c.forward) > 0.0);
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
            answeringCascade = cascade;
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

// A filter's sums over its texels (sdfMeshShadowTexelTerm): the shares it weighed, and what the blocked texels took from
// the lit share and from the known share, once for the opaque casters, alike in every channel, and once a channel for
// the glass. A filter's lit share in a channel is the shares less both losses (sdfMeshShadowSumsLit).
struct SdfShadowSums {
    float share;
    float litLoss;
    float knownLoss;
    float3 glassLitLoss;
    float3 glassKnownLoss;
};
SdfShadowSums sdfMeshShadowSumsNone() {
    SdfShadowSums sums;

    sums.share = 0.0;
    sums.litLoss = 0.0;
    sums.knownLoss = 0.0;
    sums.glassLitLoss = float3(0.0, 0.0, 0.0);
    sums.glassKnownLoss = float3(0.0, 0.0, 0.0);
    return sums;
}
float3 sdfMeshShadowSumsLit(SdfShadowSums sums) {
    return ((sums.share - sums.litLoss) - sums.glassLitLoss);
}
float3 sdfMeshShadowSumsKnown(SdfShadowSums sums) {
    return ((sums.share - sums.knownLoss) - sums.glassKnownLoss);
}
// Adds one shadow texel's test to a filter's sums, weighed by `share`: the texel at index `at`, whose reversed-Z depth
// is `depth`, against the receiver's plane carried to the texel (its gradient), blocked over a ramp of a soft distance
// (`invSoft` its reciprocal) past the caster, and where no opaque caster blocks it, by the glass over the tap (`glass`).
// A texel the light reaches is lit and known; a blocked one is neither, except where it stands within the light's cone
// over the receiver (the known share's ramp), so the filter's visibility, lit over known, leaves out what the receiver's
// own surface hides from it.
void sdfMeshShadowTexelTerm(SdfShadowReceiver r, float2 at, float depth, float share, float invSoft, SdfShadowGlass glass, inout SdfShadowSums sums) {
    float caster = sdfMeshShadowCaster(r.c, depth);
    float2 delta = ((at + 0.5) - r.texel);
    float lateral = length(delta);
    float plane = ((r.receiver + dot(r.gradient, delta)) - (r.texelWorld * sdfMeshShadowCleared(r.clearance, lateral)));
    float coned = (r.receiver - (r.texelWorld * max(((lateral - SdfMeshShadowNearTexels) * r.cone), 0.0)));

    sums.share += share;
    if (glass.held && (plane <= caster)) {
        float blocked = (share * saturate((plane - glass.caster) * invSoft));
        float kept = (blocked * (1.0 - saturate((coned - glass.caster) * invSoft)));

        sums.glassLitLoss += (blocked * glass.occlusion);
        sums.glassKnownLoss += (kept * glass.occlusion);
    } else {
        float blocked = (share * saturate((plane - caster) * invSoft));

        sums.litLoss += blocked;
        sums.knownLoss += (blocked * (1.0 - saturate((coned - caster) * invSoft)));
    }
}
// The weight a blocker outside the light's cone over the receiver takes in the penumbra estimate against one inside it:
// the penumbra is the in-cone blockers' wherever any stand, so a sunlit spot under a slab keeps the slab's, and the
// others' only where none do.
static const float SdfMeshShadowOutOfCone = 0.0625;

// The bilinear quad about `texel + offset` whose depths `raw` were gathered (sdfMeshShadowSpiralGather).
SdfShadowBilinearQuad sdfMeshShadowTapQuad(SdfShadowReceiver r, float2 offset, float4 raw) {
    SdfShadowBilinearQuad quad = sdfMeshShadowQuadAbout((r.texel + offset) - 0.5);

    quad.raw = raw;
    return quad;
}
// One blocker-search tap: the 2x2 texels about `texel + offset` (their gathered depths `raw`), each a blocker where its
// caster stands in front of the receiver's plane carried to it, weighed by its bilinear share, so a tap's blockers come
// and go continuously as the receiver moves rather than a texel at a time, its glass read once at its centre. Adds each
// blocker's weight (its share, times SdfMeshShadowOutOfCone outside the light's cone over the receiver) to `blockers.x`
// and that weight over its gap to `blockers.y`.
void sdfMeshShadowSearchTap(SdfShadowReceiver r, float2 offset, float4 raw, inout float2 blockers) {
    SdfShadowBilinearQuad quad = sdfMeshShadowTapQuad(r, offset, raw);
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
// One filter tap: the bilinearly weighted 2x2 texels about `texel + offset` (their gathered depths `raw`), weighed by
// `share`, the tap's part of the filter, its glass read once at its centre.
void sdfMeshShadowFilterTap(SdfShadowReceiver r, float2 offset, float4 raw, float share, float invSoft, inout SdfShadowSums sums) {
    SdfShadowBilinearQuad quad = sdfMeshShadowTapQuad(r, offset, raw);
    SdfShadowGlass glass = sdfMeshShadowGlassAt(r, int2(floor(r.texel + offset)));

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        sdfMeshShadowTexelTerm(r, (quad.base + sdfMeshShadowCornerOffset(corner)), sdfMeshShadowQuadDepth(quad.raw, corner), (share * quad.weights[corner]), invSoft, glass,
            sums);
    }
}
// Tap `tap` of `taps` on the rotated golden spiral of the 4x4 pattern synced with `views-filter` (sdfMeshPattern, its
// rotation in radians and its radial offset), over a disc of `reach` texels.
float2 sdfMeshShadowSpiralOffset(uint tap, uint taps, float rotation, float radial, float reach) {
    float radius = sqrt((float(tap) + radial) / float(taps));
    float angle = ((float(tap) * PuckGoldenAngle) + rotation);

    return (float2(cos(angle), sin(angle)) * (radius * reach));
}
// Four spiral taps (sdfMeshShadowSpiralOffset) from `first`, gathered together: their offsets, and the depths of the quads
// about them, which each tap rebuilds its quad around (sdfMeshShadowTapQuad), so a batch holds no more than these.
void sdfMeshShadowSpiralGather(SdfShadowReceiver r, float invSide, uint first, uint taps, float rotation, float radial, float reach,
    out float2 offset0, out float2 offset1, out float2 offset2, out float2 offset3, out float4 raw0, out float4 raw1, out float4 raw2, out float4 raw3) {
    offset0 = sdfMeshShadowSpiralOffset(first, taps, rotation, radial, reach);
    offset1 = sdfMeshShadowSpiralOffset((first + 1u), taps, rotation, radial, reach);
    offset2 = sdfMeshShadowSpiralOffset((first + 2u), taps, rotation, radial, reach);
    offset3 = sdfMeshShadowSpiralOffset((first + 3u), taps, rotation, radial, reach);
    sdfMeshShadowGatherQuads(r.cascade, r.exit, invSide, floor((r.texel + offset0) - 0.5), floor((r.texel + offset1) - 0.5),
        floor((r.texel + offset2) - 0.5), floor((r.texel + offset3) - 0.5), raw0, raw1, raw2, raw3);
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

    [loop]
    for (uint first = 0u; (first < searchTaps); first += SdfSurfaceTapBatch) {
        float2 offset0, offset1, offset2, offset3;
        float4 raw0, raw1, raw2, raw3;

        sdfMeshShadowSpiralGather(r, invSide, first, searchTaps, rotation, pattern.y, SdfMeshShadowMaxTexels,
            offset0, offset1, offset2, offset3, raw0, raw1, raw2, raw3);
        sdfMeshShadowSearchTap(r, offset0, raw0, blockers);
        if ((first + 1u) < searchTaps) { sdfMeshShadowSearchTap(r, offset1, raw1, blockers); }
        if ((first + 2u) < searchTaps) { sdfMeshShadowSearchTap(r, offset2, raw2, blockers); }
        if ((first + 3u) < searchTaps) { sdfMeshShadowSearchTap(r, offset3, raw3, blockers); }
    }

    return ((blockers.x > 0.0) ? max(((blockers.x / blockers.y) * r.slope), 1.0e-5) : 0.0);
}

// The texel-limited filter: the receiver's own position reconstructed over the 4x4 texels about it by the cubic B-spline
// (puckCubicBSplineWeights), four gathers, its glass read once at its texel. A filter of a texel or less, of the bilinear
// taps' binary tests, draws the texel lattice along every edge as a staircase: a shadow map resolves an edge no finer than
// its texel, and the spline's read of it is smooth across texels at about the width of one, where a sharper penumbra
// than the map holds is the texel's edge.
// Its texels' shares are weighed by `share`, the spline's part of the filter.
void sdfMeshShadowSplineTap(SdfShadowReceiver r, float invSide, float invSoft, float share, inout SdfShadowSums sums) {
    float2 centre = (r.texel - 0.5);
    float2 corner = floor(centre);
    float4 wx = (share * puckCubicBSplineWeights(centre.x - corner.x));
    float4 wy = puckCubicBSplineWeights(centre.y - corner.y);
    SdfShadowGlass glass = sdfMeshShadowGlassAt(r, int2(floor(r.texel)));
    float4 raw[4];

    sdfMeshShadowGatherQuads(r.cascade, r.exit, invSide, (corner - 1.0), (corner + float2(1.0, -1.0)), (corner + float2(-1.0, 1.0)), (corner + 1.0),
        raw[0], raw[1], raw[2], raw[3]);

    [unroll]
    for (uint quad = 0u; (quad < 4u); quad++) {
        uint2 first = uint2((2u * (quad & 1u)), (2u * (quad >> 1u)));
        float2 base = ((corner - 1.0) + float2(first));

        [unroll]
        for (uint texel = 0u; (texel < 4u); texel++) {
            uint2 at = (first + uint2((texel & 1u), (texel >> 1u)));

            sdfMeshShadowTexelTerm(r, (base + sdfMeshShadowCornerOffset(texel)), sdfMeshShadowQuadDepth(raw[quad], texel), (wx[at.x] * wy[at.y]), invSoft, glass, sums);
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

// A role's visibility through a filter of `filterTexels` texels' radius: the texel-limited spline (sdfMeshShadowSplineTap)
// at a texel or less, the rotated spiral of bilinear taps from two texels, and between the two each weighed by its share,
// so a penumbra estimate that crosses a texel's width widens the filter continuously.
float sdfMeshShadowFilter(uint2 pixel, SdfShadowReceiver r, float filterTexels, float contactTexels, uint maxFilterTaps, out float3 transmitted) {
    float invSide = (1.0 / float(r.side));
    float invSoft = (1.0 / (SdfMeshShadowSoftTexels * r.texelWorld));
    float spline = saturate(2.0 - filterTexels);
    SdfShadowSums sums = sdfMeshShadowSumsNone();

    if (spline > 0.0) {
        sdfMeshShadowSplineTap(r, invSide, invSoft, spline, sums);
    }
    if (spline < 1.0) {
        float2 pattern = sdfMeshPattern(pixel);
        float rotation = (pattern.x * 6.2831853);
        uint minTaps = min(4u, maxFilterTaps);
        float tapShare = saturate((filterTexels - contactTexels) / max(((SdfMeshShadowMaxTexels * 0.65) - contactTexels), 0.25));
        uint taps = clamp(uint(round(lerp(float(minTaps), float(maxFilterTaps), tapShare))), minTaps, maxFilterTaps);
        float share = ((1.0 - spline) / float(taps));

        [loop]
        for (uint first = 0u; (first < taps); first += SdfSurfaceTapBatch) {
            float2 offset0, offset1, offset2, offset3;
            float4 raw0, raw1, raw2, raw3;

            sdfMeshShadowSpiralGather(r, invSide, first, taps, rotation, pattern.y, filterTexels,
                offset0, offset1, offset2, offset3, raw0, raw1, raw2, raw3);
            sdfMeshShadowFilterTap(r, offset0, raw0, share, invSoft, sums);
            if ((first + 1u) < taps) { sdfMeshShadowFilterTap(r, offset1, raw1, share, invSoft, sums); }
            if ((first + 2u) < taps) { sdfMeshShadowFilterTap(r, offset2, raw2, share, invSoft, sums); }
            if ((first + 3u) < taps) { sdfMeshShadowFilterTap(r, offset3, raw3, share, invSoft, sums); }
        }
    }
    return sdfMeshShadowFiltered(sdfMeshShadowSumsLit(sums), sdfMeshShadowSumsKnown(sums), transmitted);
}

// One shadow role's answer at a surface point with geometric normal `face`, its pattern that of `pixel`: its visibility,
// with its cascade coverage and the colour it transmits. The first entry of the role that holds the point answers; the
// shadow block bounds settle a lit or an umbral receiver; any other searches its blockers for the penumbra's width and
// filters over it (`filtered`). A point no entry of the role holds is fully visible with no coverage.
float sdfSurfaceShadowAnswer(uint2 pixel, float3 surfacePoint, float3 face, uint role, uint searchTaps, uint filterTaps, float contactTexels,
    out float coverage, out float3 transmitted, out bool filtered) {
    uint cascade;

    transmitted = float3(1.0, 1.0, 1.0);
    filtered = false;
    if (!sdfMeshShadowSelectCascade(surfacePoint, face, role, cascade, coverage)) {
        return 1.0;
    }

    SdfShadowReceiver r;
    SdfShadowBlock block;
    float maxFilterTexels;

    sdfMeshShadowBuildReceiver(cascade, surfacePoint, face, r, block);

    uint shadowClass = sdfMeshShadowClass(block, r.c, r.side, r.texel, r.receiver, r.gradient, r.texelWorld, r.slope, r.cone, r.clearance,
        contactTexels, r.optical, maxFilterTexels);

    if (shadowClass == SdfShadowClassLit) {
        return 1.0;
    }
    if (shadowClass == SdfShadowClassUmbra) {
        return 0.0;
    }

    float filterTexels = clamp((sdfMeshShadowSearchPenumbraWorld(pixel, r, searchTaps) / r.texelWorld), contactTexels, maxFilterTexels);

    filtered = true;
    return sdfMeshShadowFilter(pixel, r, filterTexels, contactTexels, filterTaps, transmitted);
}
// A lane's three answer words: the occlusion as a half beside the first role's visibility as UNORM16; the second role's
// visibility as UNORM16 beside each role's coverage as UNORM8; the first role's transmitted colour (sdfPackShadowTint).
static const uint SdfSurfaceAnswerAmbient = 0u;
static const uint SdfSurfaceAnswerShadows = SdfSurfaceLanes;
static const uint SdfSurfaceAnswerTint = (2u * SdfSurfaceLanes);
// The tint word's two bits above the colour: whether each role's job searched and filtered, for the pass's detail rows.
static const uint SdfSurfaceAnswerFilteredShift = 30u;
static const uint SdfSurfaceAnswerFiltered = (1u << SdfSurfaceAnswerFilteredShift);
uint sdfSurfaceUnorm(float value, float scale) {
    return (uint)round(saturate(value) * scale);
}

// Whether `kind` serves the pixel of lane `at` (SdfSurfaceKinds).
bool sdfSurfaceServes(uint kind, uint at) {
    return (((sdfSurfaceCarriedFlags(sdfSurfaceCarries[at]) >> kind) & 1u) != 0u);
}
// The pixel of lane `at`, its tile's first pixel at `tileOrigin`.
uint2 sdfSurfacePixelOf(uint2 tileOrigin, uint at) {
    return (tileOrigin + uint2((at % SDF_SURFACE_TILE_EDGE), (at / SDF_SURFACE_TILE_EDGE)));
}
// A pixel's tangent plane as the matches read it: its normal, and the normal's components along the camera rays' terms
// (sdfSurfaceRays), so another lane's height over the plane is that lane's depth times its ray along the normal less the
// pixel's own (`own`): four operations a representative, with no ray built.
struct SdfSurfacePlane {
    float3 normal;
    float alongBase;
    float2 alongStep;
    float own;
};
float sdfSurfaceAlong(SdfSurfacePlane plane, uint2 pixel) {
    return ((plane.alongBase + ((float(pixel.x) + 0.5) * plane.alongStep.x)) + ((float(pixel.y) + 0.5) * plane.alongStep.y));
}
SdfSurfacePlane sdfSurfacePlaneOf(SdfSurfaceRays rays, uint2 pixel, float depth, float3 normal) {
    SdfSurfacePlane plane;

    plane.normal = normal;
    plane.alongBase = dot(rays.base, normal);
    plane.alongStep = float2(dot(rays.stepX, normal), dot(rays.stepY, normal));
    plane.own = (depth * sdfSurfaceAlong(plane, pixel));
    return plane;
}

// The 2x2 cells of a tile's `rate x rate` grid a pixel at `local` within its tile blends, and its bilinear fractions
// between them: the grid's coordinate of a cell's centre is the cell's index, so a pixel's coordinate is clamped into the
// tile's cells, never past the last cell's centre to the one before it. The base cell stops one short of the last, so the
// four cells lie inside the tile; a pixel past the last centre (the tile's last half cell) takes that cell whole through
// its fraction of one, as the first half cell takes the first. A pixel's own cell is always one of the four.
void sdfSurfaceCellFootprint(uint2 local, uint rate, out uint2 baseCell, out float2 frac) {
    uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);
    float2 grid = clamp((((float2(local) + 0.5) / float(rate)) - 0.5), 0.0, float(cellsAcross - 1u));

    baseCell = min(uint2(floor(grid)), uint2((cellsAcross - 2u), (cellsAcross - 2u)));
    frac = saturate(grid - float2(baseCell));
}

// The representative of `kind` of a cell at `rate`: the first pixel of the cell the kind serves in an order the frame turns
// through in temporal views (`historyFrames`), so the frames a view averages take each of the cell's pixels in turn, or
// the cell's first pixel where the kind serves none. A cell at a rate of 1 is its one pixel.
uint sdfSurfaceElect(uint kind, uint cell, uint rate) {
    uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);
    uint2 origin = (uint2((cell % cellsAcross), (cell / cellsAcross)) * rate);
    uint subpixels = (rate * rate);
    uint served = 0u;

    [unroll]
    for (uint row = 0u; (row < 4u); row++) {
        if (row < rate) {
            [unroll]
            for (uint column = 0u; (column < 4u); column++) {
                if (column < rate) {
                    uint at = (((origin.y + row) * SDF_SURFACE_TILE_EDGE) + (origin.x + column));

                    served |= ((sdfSurfaceServes(kind, at) ? 1u : 0u) << ((row * rate) + column));
                }
            }
        }
    }
    if (served == 0u) {
        return ((origin.y * SDF_SURFACE_TILE_EDGE) + origin.x);
    }

    uint turn = ((passGroup.temporal != 0u) ? (passGroup.historyFrames & (subpixels - 1u)) : 0u);
    uint cellMask = ((1u << subpixels) - 1u);
    uint turned = (((served >> turn) | (served << (subpixels - turn))) & cellMask);
    uint sub = ((firstbitlow(turned) + turn) & (subpixels - 1u));

    return (((origin.y + (sub / rate)) * SDF_SURFACE_TILE_EDGE) + (origin.x + (sub % rate)));
}
// A cell's representative of `kind`, which the kind serves only where the cell holds a pixel it serves.
uint sdfSurfaceRepresentative(uint kind, uint cell, uint rate) {
    if (rate == 1u) {
        return cell;
    }

    uint slot = ((kind * SdfSurfaceMaxCells) + cell);

    return ((sdfSurfaceRepresentatives[slot / 4u] >> (8u * (slot % 4u))) & SdfSurfaceLaneMask);
}

// How closely a representative's surface matches a pixel's: its point's height over the pixel's tangent plane (`gap`),
// and its normal's turn from the pixel's (`facing`, zero past 60 degrees, one within none).
struct SdfSurfaceMatch {
    float gap;
    float facing;
};
SdfSurfaceMatch sdfSurfaceMatchOf(SdfSurfacePlane plane, uint2 tileOrigin, uint at) {
    SdfSurfaceMatch match;

    match.gap = abs((sdfSurfaceDepths[at] * sdfSurfaceAlong(plane, sdfSurfacePixelOf(tileOrigin, at))) - plane.own);
    match.facing = saturate((dot(sdfSurfaceNormalOf(sdfSurfaceNormals[at]), plane.normal) - 0.5) * 2.0);
    return match;
}
// The match as a weight, zero to one: the point within a cell's footprint of the plane (`invPlaneScale` its reciprocal)
// and the normals near.
float sdfSurfaceMatchWeight(SdfSurfaceMatch match, float invPlaneScale) {
    float planeGap = (match.gap * invPlaneScale);
    float planeMatch = saturate(1.0 - (2.0 * (planeGap * planeGap)));

    return ((planeMatch * planeMatch) * (match.facing * match.facing));
}
// A pixel's blend of one kind: the lanes of the representatives of the four cells it blends (sdfSurfaceCellFootprint's
// order, a byte each) and how closely each matches it (sdfSurfaceMatchWeight, eight bits each, zero where a cell has
// none), so a lane keeps two words a kind through the jobs and the blend reads the weights its job decision read. The
// kinds of a pixel mostly elect the same representatives, so a pixel measures a representative once (`seen`, `seenMatch`)
// and every kind that elected it reads that.
struct SdfSurfaceBlend {
    uint representatives;
    uint matches;
};
SdfSurfaceBlend sdfSurfaceBlendOf(uint kind, uint2 local, uint2 tileOrigin, uint rate, SdfSurfacePlane plane, float invPlaneScale,
    inout uint4 seen, inout float4 seenGap, inout float4 seenFacing) {
    uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);
    uint2 baseCell;
    float2 frac;
    SdfSurfaceBlend blend;

    blend.representatives = 0u;
    blend.matches = 0u;
    sdfSurfaceCellFootprint(local, rate, baseCell, frac);

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        uint2 next = uint2((corner & 1u), (corner >> 1u));
        uint representative = sdfSurfaceRepresentative(kind, (((baseCell.y + next.y) * cellsAcross) + (baseCell.x + next.x)), rate);
        uint weight = 0u;

        if (sdfSurfaceServes(kind, representative)) {
            SdfSurfaceMatch match;

            if (seen[corner] == representative) {
                match.gap = seenGap[corner];
                match.facing = seenFacing[corner];
            } else {
                match = sdfSurfaceMatchOf(plane, tileOrigin, representative);
                seen[corner] = representative;
                seenGap[corner] = match.gap;
                seenFacing[corner] = match.facing;
            }
            weight = sdfSurfaceUnorm(sdfSurfaceMatchWeight(match, invPlaneScale), 255.0);
        }
        blend.representatives |= (representative << (8u * corner));
        blend.matches |= (weight << (8u * corner));
    }
    return blend;
}
// Each of a blend's four cells' weight: its bilinear share times its match.
float4 sdfSurfaceBlendWeights(SdfSurfaceBlend blend, uint2 local, uint rate) {
    uint2 baseCell;
    float2 frac;

    sdfSurfaceCellFootprint(local, rate, baseCell, frac);

    float4 bilinear = float4(((1.0 - frac.x) * (1.0 - frac.y)), (frac.x * (1.0 - frac.y)), ((1.0 - frac.x) * frac.y), (frac.x * frac.y));
    float4 match = (float4(((uint4(blend.matches, blend.matches, blend.matches, blend.matches) >> uint4(0u, 8u, 16u, 24u)) & 0xFFu)) / 255.0);

    return (bilinear * match);
}
uint sdfSurfaceBlendRepresentative(SdfSurfaceBlend blend, uint corner) {
    return ((blend.representatives >> (8u * corner)) & SdfSurfaceLaneMask);
}

// Appends the job of each lane of the wave that takes one (`takes`) to `kind`'s list, one group atomic a wave: every lane
// of the group calls it, in uniform control flow, so its wave operations see the whole wave.
void sdfSurfaceQueueJob(uint kind, bool takes, uint lane) {
    uint taken = WaveActiveCountBits(takes);

    if (taken != 0u) {
        uint base = 0u;

        if (WaveIsFirstLane()) {
            InterlockedAdd(sdfSurfaceJobCounts[kind], taken, base);
        }
        base = WaveReadLaneFirst(base);
        if (takes) {
            uint slot = ((kind * SdfSurfaceLanes) + (base + WavePrefixCountBits(takes)));

            InterlockedOr(sdfSurfaceJobs[slot / 4u], (lane << (8u * (slot % 4u))));
        }
    }
}
// The lane of `kind`'s `index`th job.
uint sdfSurfaceJobLane(uint kind, uint index) {
    uint slot = ((kind * SdfSurfaceLanes) + index);

    return ((sdfSurfaceJobs[slot / 4u] >> (8u * (slot % 4u))) & SdfSurfaceLaneMask);
}
// The first job slot a run of `jobs` jobs after slot `start` leaves free on a wave of its own.
uint sdfSurfaceWaveAligned(uint start, uint jobs, uint waveLanes) {
    return (start + ((((jobs + waveLanes) - 1u) / waveLanes) * waveLanes));
}
// A shadow role's answer at lane `at`: its visibility and its coverage (sdfSurfaceAnswers).
float2 sdfSurfaceShadowAnswerOf(uint role, uint at) {
    uint first = sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + at];
    uint second = sdfSurfaceAnswers[SdfSurfaceAnswerShadows + at];

    return ((role == 0u)
        ? float2((float(first >> 16u) / 65535.0), (float((second >> 16u) & 0xFFu) / 255.0))
        : float2((float(second & 0xFFFFu) / 65535.0), (float(second >> 24u) / 255.0)));
}

void sdfSurfaceTileStage(uint2 pixel, uint2 local, uint lane, uint viewIndex) {
    ViewportData view = worldView();
    uint2 extent = worldViewDims(view);
    bool active = all(pixel < extent);
    float farDistance = worldFarDistance(view);
    float pixelFootprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));
    uint record = worldVisibilityRecord(pixel, viewIndex);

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
    value.barycentric = float4(0.0, 0.0, 0.0, 0.0);
    value.motion = float3(0.0, 0.0, 0.0);
    value.carried = false;

    float curvature = 0.0;
    float3 surfacePoint = float3(0.0, 0.0, 0.0);
    float3 face = float3(0.0, 0.0, 0.0);

    if (hit) {
        float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
        surfacePoint = (view.position.xyz + (rayDirection * meshHit.t));
        uint first = (3u * resolved.triangleIndex);
        float3 a, b, c, na, nb, nc;

        sdfMeshWorldTriangle(resolved.record, first, a, b, c, na, nb, nc);

        float3 normal = sdfMeshSurfaceNormalOf(resolved, a, b, c, na, nb, nc, surfacePoint, rayDirection, face, curvature, value.frameSlot,
            value.barycentric);
        uint flags = sdfMeshRecordWord(resolved.record + SDF_MESH_FLAGS_WORD);

        value.carried = sdfMeshTriangleMotion(resolved.record, first, a, b, c, value.barycentric, value.motion);

        value.objectKey = sdfMeshRecordWord(resolved.record + SDF_MESH_EDGE_KEY_WORD);
        value.cut = (((flags & SDF_MESH_CLIP_FLAG) != 0u) && (sdfMeshClipDistance(resolved.record, surfacePoint) < ((3.0 * pixelFootprint) * meshHit.t)));
        value.normal = normal;
    }

    // The rate survey starts here, so its reads overlap the jobs; their barriers publish its anchors (`fenced`).
    bool rateDecides = sdfViewsRateDecides(sdfViewMode(view));
    uint2 rateKeys = uint2(value.visibility.identity, (asuint(value.visibility.material) & SdfVisibilityMaterialMask));
    bool rateSmooth = sdfViewsRateSurveyBegin(rateDecides, local, active, hit, rateKeys, surfacePoint, value.normal, resolved);
    bool fenced = false;
    bool ambientOn = sdfSurfaceAmbientOn();
    bool shadowsOn = sdfSurfaceShadowsOn();

    // The kinds of answer a hit takes: the occlusion, and each shadow role it queries, which is every role with an entry
    // where the hit's material demands no facing (a demand of -1 or less), else each it faces more than the demand.
    uint served = 0u;

    if (hit) {
        float demand = sdfMaterialShadowDemand(value.visibility.material);

        served = (ambientOn ? (1u << SdfSurfaceKindAmbient) : 0u);
        [unroll]
        for (uint role = 0u; (role < SDF_SHADOW_ROLES); role++) {
            uint entry = sdfMeshShadowRoleEntry(role);

            if (shadowsOn && (entry < SDF_MESH_SHADOW_ENTRIES) && ((demand <= -1.0) || (dot(value.normal, -sdfMeshCascadeAt(entry).forward) > demand))) {
                served |= (2u << role);
            }
        }
    }
    // All of the record but its lighting is final, so it is stored now and the jobs carry none of it.
    if (active) {
        sdfStoreVisibilityRecord(record, value);
    }

    uint2 tileOrigin = (pixel - local);
    SdfSurfaceRays rays = sdfSurfaceRaysOf(view, extent);
    float3 ray = sdfSurfaceRayAt(rays, float2(pixel));
    float depth = (hit ? (meshHit.t * rsqrt(dot(ray, ray))) : 0.0);
    uint packedNormal = (hit ? sdfSurfaceNormalPack(value.normal) : 0u);
    uint carry = (hit ? sdfSurfaceCarryPack(face, served) : 0u);
    uint aoRate = max((passGroup.surfaceQuality.x & 0xFFu), 1u);
    uint aoSamples = max((passGroup.surfaceQuality.x >> 8u), 2u);
    uint shadowRate = max((passGroup.surfaceQuality.y & 0xFFu), 1u);
    uint shadowSearchTaps = max((passGroup.surfaceQuality.y >> 8u), 4u);
    uint shadowFilterTaps = max((passGroup.surfaceQuality.z & 0xFFu), 4u);
    float shadowContactTexels = max(asfloat(passGroup.surfaceQuality.w), 0.25);
    float ambient = 1.0;
    float4 shadows = (and(shadowsOn, hit) ? float4(-1.0, -1.0, -1.0, -1.0) : float4(1.0, 1.0, 1.0, 1.0));
    float3 shadowTint = float3(1.0, 1.0, 1.0);

    // The occlusion and the shadows as jobs (the file's head). Both levers are uniform across the dispatch, so every lane
    // reaches every barrier below or none does.
    if (or(ambientOn, shadowsOn)) {
        fenced = true;
        sdfSurfaceDepths[lane] = depth;
        sdfSurfaceNormals[lane] = packedNormal;
        sdfSurfaceCarries[lane] = carry;
        sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + lane] = 0u;
        sdfSurfaceAnswers[SdfSurfaceAnswerShadows + lane] = 0u;
        sdfSurfaceAnswers[SdfSurfaceAnswerTint + lane] = 0u;
        if (lane < ((SdfSurfaceKinds * SdfSurfaceMaxCells) / 4u)) {
            sdfSurfaceRepresentatives[lane] = 0u;
        }
        if (lane < ((SdfSurfaceKinds * SdfSurfaceLanes) / 4u)) {
            sdfSurfaceJobs[lane] = 0u;
        }
        if (lane < SdfSurfaceKinds) {
            sdfSurfaceJobCounts[lane] = 0u;
        }
        GroupMemoryBarrierWithGroupSync();

        // Each kind's cells elect their representatives, a kind to each run of SdfSurfaceMaxCells lanes.
        uint electing = (lane / SdfSurfaceMaxCells);

        if (electing < SdfSurfaceKinds) {
            uint rate = ((electing == SdfSurfaceKindAmbient) ? aoRate : shadowRate);
            uint cell = (lane % SdfSurfaceMaxCells);
            uint cellsAcross = (SDF_SURFACE_TILE_EDGE / rate);

            if ((rate > 1u) && (cell < (cellsAcross * cellsAcross))) {
                InterlockedOr(sdfSurfaceRepresentatives[lane / 4u], (sdfSurfaceElect(electing, cell, rate) << (8u * (lane % 4u))));
            }
        }
        GroupMemoryBarrierWithGroupSync();

        // A pixel takes a kind's job where it represents its own cell, or where its own cell's representative does not
        // match it: one that does carries at least a quarter of the bilinear weight of the cells it blends, so its blend
        // holds a weight wherever it takes none. The blends are measured after the jobs, rather than held through them.
        float footprint = ((2.0 * pixelFootprint) * meshHit.t);
        SdfSurfacePlane plane = sdfSurfacePlaneOf(rays, pixel, depth, normalize(sdfSurfaceNormalOf(packedNormal)));
        uint seen = SdfSurfaceLanes;
        SdfSurfaceMatch seenMatch = (SdfSurfaceMatch)0;
        // The kinds whose jobs the pixel takes, and above them those it takes alone (SdfSurfaceTakenAlone).
        uint taken = 0u;

        [unroll]
        for (uint kind = 0u; (kind < SdfSurfaceKinds); kind++) {
            uint rate = ((kind == SdfSurfaceKindAmbient) ? aoRate : shadowRate);
            bool takes = false;

            if (((served >> kind) & 1u) != 0u) {
                uint2 own = (local / rate);
                uint representative = sdfSurfaceRepresentative(kind, ((own.y * (SDF_SURFACE_TILE_EDGE / rate)) + own.x), rate);

                takes = (representative == lane);
                if (!takes && ((SDF_SURFACE_EXPERIMENT & 4) == 0)) {
                    if (representative != seen) {
                        seen = representative;
                        seenMatch = sdfSurfaceMatchOf(plane, tileOrigin, representative);
                    }

                    uint weight = (sdfSurfaceServes(kind, representative)
                        ? sdfSurfaceUnorm(sdfSurfaceMatchWeight(seenMatch, (1.0 / max((footprint * float(rate)), 1.0e-4))), 255.0) : 0u);

                    if (weight < ((kind == SdfSurfaceKindAmbient) ? SdfSurfaceAmbientMatchFloor : SdfSurfaceShadowMatchFloor)) {
                        takes = true;
                        taken |= ((1u << kind) << SdfSurfaceTakenAlone);
                    }
                }
            }
            if (takes) {
                taken |= (1u << kind);
            }
            sdfSurfaceQueueJob(kind, takes, lane);
        }
        GroupMemoryBarrierWithGroupSync();

        // The jobs, each kind's from a whole wave on, so no wave runs two kinds' code.
        uint pyramidWords;
        uint pyramidStride;

        sdfMeshPyramid.GetDimensions(pyramidWords, pyramidStride);

        uint pyramidLevels = sdfMeshPyramidLevelsWithin(extent, pyramidWords);
        uint waveLanes = WaveGetLaneCount();
        uint ambientJobs = sdfSurfaceJobCounts[SdfSurfaceKindAmbient];
        uint firstRoleJobs = sdfSurfaceJobCounts[1u];
        uint secondRoleJobs = sdfSurfaceJobCounts[2u];
        uint firstRoleStart = sdfSurfaceWaveAligned(0u, ambientJobs, waveLanes);
        uint secondRoleStart = sdfSurfaceWaveAligned(firstRoleStart, firstRoleJobs, waveLanes);
        uint jobEnd = (secondRoleStart + secondRoleJobs);

        [loop]
        for (uint slot = lane; (slot < jobEnd); slot += SdfSurfaceLanes) {
            uint kind = ((slot >= secondRoleStart) ? 2u : ((slot >= firstRoleStart) ? 1u : SdfSurfaceKindAmbient));
            uint index = (slot - ((kind == 2u) ? secondRoleStart : ((kind == 1u) ? firstRoleStart : 0u)));
            uint jobs = ((kind == 2u) ? secondRoleJobs : ((kind == 1u) ? firstRoleJobs : ambientJobs));

            if (index < jobs) {
                uint at = sdfSurfaceJobLane(kind, index);
                uint2 atPixel = sdfSurfacePixelOf(tileOrigin, at);
                float3 atRay = sdfSurfaceRayAt(rays, float2(atPixel));
                float atDepth = sdfSurfaceDepths[at];
                float3 atPoint = (view.position.xyz + (atRay * atDepth));

                if (kind == SdfSurfaceKindAmbient) {
                    float answer = ((SDF_SURFACE_EXPERIMENT & 2) != 0) ? 1.0 : sdfMeshAmbient(view, atPixel, atPoint, normalize(sdfSurfaceNormalOf(sdfSurfaceNormals[at])), (atDepth * length(atRay)),
                        pixelFootprint, aoSamples, pyramidLevels);

                    InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + at], (f32tof16(answer) & 0xFFFFu));
                } else {
                    uint role = (kind - 1u);
                    float coverage;
                    float3 transmitted;
                    bool filtered;
                    coverage = 0.0; transmitted = 1.0; filtered = false;
                    float visibility = ((SDF_SURFACE_EXPERIMENT & 1) != 0) ? 1.0 : sdfSurfaceShadowAnswer(atPixel, atPoint, sdfSurfaceCarriedFace(sdfSurfaceCarries[at]), role,
                        shadowSearchTaps, shadowFilterTaps, shadowContactTexels, coverage, transmitted, filtered);

                    if (filtered) {
                        InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerTint + at], (SdfSurfaceAnswerFiltered << role));
                    }

                    if (role == 0u) {
                        InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + at], (sdfSurfaceUnorm(visibility, 65535.0) << 16u));
                        InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerShadows + at], (sdfSurfaceUnorm(coverage, 255.0) << 16u));
                        InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerTint + at], sdfPackShadowTint(transmitted));
                    } else {
                        InterlockedOr(sdfSurfaceAnswers[SdfSurfaceAnswerShadows + at], (sdfSurfaceUnorm(visibility, 65535.0) | (sdfSurfaceUnorm(coverage, 255.0) << 24u)));
                    }
                }
            }
        }
        GroupMemoryBarrierWithGroupSync();

        // The jobs this lane's pixel took, for the pass's detail rows.
        uint took = (taken & ((1u << SdfSurfaceKinds) - 1u));
        uint alone = (taken >> SdfSurfaceTakenAlone);
        uint filteredRoles = ((sdfSurfaceAnswers[SdfSurfaceAnswerTint + lane] >> SdfSurfaceAnswerFilteredShift) & (took >> 1u));
        uint2 ambientCounts = uint2((((took & ~alone) & 1u) != 0u) ? 1u : 0u, (((alone & 1u) != 0u) ? 1u : 0u));
        uint3 shadowCounts = uint3(countbits((took & ~alone) >> 1u), countbits(alone >> 1u), countbits(filteredRoles));

        if (WaveActiveAnyTrue((took != 0u))) {
            puckCountDetail(SdfSurfaceAmbientDetail, ambientCounts.x, ambientCounts.y, 0u, 0u, 0u);
            puckCountDetail(SdfSurfaceShadowDetail, shadowCounts.x, shadowCounts.y, shadowCounts.z, 0u, 0u);
        }

        // Each pixel takes its own job's answer, or blends its cells' representatives' by their weights.
        float blendFootprint = ((2.0 * pixelFootprint) * (depth * length(sdfSurfaceRayAt(rays, float2(pixel)))));
        uint blendServed = sdfSurfaceCarriedFlags(sdfSurfaceCarries[lane]);
        SdfSurfacePlane blendPlane = sdfSurfacePlaneOf(rays, pixel, depth, normalize(sdfSurfaceNormalOf(packedNormal)));
        uint4 blendSeen = uint4(SdfSurfaceLanes, SdfSurfaceLanes, SdfSurfaceLanes, SdfSurfaceLanes);
        float4 blendGap = float4(0.0, 0.0, 0.0, 0.0);
        float4 blendFacing = float4(0.0, 0.0, 0.0, 0.0);

        [unroll]
        for (uint kind = 0u; (kind < SdfSurfaceKinds); kind++) {
            if (((blendServed >> kind) & 1u) != 0u) {
                uint rate = ((kind == SdfSurfaceKindAmbient) ? aoRate : shadowRate);
                SdfSurfaceBlend blend = sdfSurfaceBlendOf(kind, local, tileOrigin, rate, blendPlane, (1.0 / max((blendFootprint * float(rate)), 1.0e-4)), blendSeen,
                    blendGap, blendFacing);
                bool own = (((alone >> kind) & 1u) != 0u);
                float4 weights = sdfSurfaceBlendWeights(blend, local, rate);
                float total = (own ? 1.0 : dot(weights, float4(1.0, 1.0, 1.0, 1.0)));

                if (kind == SdfSurfaceKindAmbient) {
                    float sum = 0.0;

                    if (own) {
                        sum = f16tof32(sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + lane] & 0xFFFFu);
                    } else {
                        [unroll]
                        for (uint corner = 0u; (corner < 4u); corner++) {
                            if (weights[corner] > 0.0) {
                                sum += (weights[corner] * f16tof32(sdfSurfaceAnswers[SdfSurfaceAnswerAmbient + sdfSurfaceBlendRepresentative(blend, corner)] & 0xFFFFu));
                            }
                        }
                    }
                    ambient = (sum / total);
                } else {
                    uint role = (kind - 1u);
                    float2 sum = float2(0.0, 0.0);
                    float3 tintSum = float3(0.0, 0.0, 0.0);

                    if (own) {
                        sum = sdfSurfaceShadowAnswerOf(role, lane);
                        if (role == 0u) {
                            tintSum = sdfUnpackShadowTint(sdfSurfaceAnswers[SdfSurfaceAnswerTint + lane]);
                        }
                    } else {
                        [unroll]
                        for (uint corner = 0u; (corner < 4u); corner++) {
                            if (weights[corner] > 0.0) {
                                uint at = sdfSurfaceBlendRepresentative(blend, corner);

                                sum += (weights[corner] * sdfSurfaceShadowAnswerOf(role, at));
                                if (role == 0u) {
                                    tintSum += (weights[corner] * sdfUnpackShadowTint(sdfSurfaceAnswers[SdfSurfaceAnswerTint + at]));
                                }
                            }
                        }
                    }
                    sum /= total;
                    if (role == 0u) {
                        shadows.x = sum.x;
                        shadows.z = sum.y;
                        shadowTint = saturate(tintSum / total);
                    } else {
                        shadows.y = sum.x;
                        shadows.w = sum.y;
                    }
                }
            }
        }
    }

    if (active) {
        sdfStoreVisibilityLighting(record, curvature, ambient, shadows, shadowTint);
    }
    // The survey's point and normal are taken again from what the jobs kept, so neither is held through them.
    sdfViewsRateSurveyEnd(rateDecides, fenced, pixel, local, viewIndex, active, hit, rateKeys,
        (view.position.xyz + (sdfSurfaceRayAt(rays, float2(pixel)) * depth)), normalize(sdfSurfaceNormalOf(packedNormal)), rateSmooth,
        view.position.xyz, pixelFootprint);
}

#endif
#endif
