// The pyramid pass: the view's depth pyramids from the mesh visibility target, one invocation a texel of level one.
//
// The occlusion's pyramid (frame/sdf-mesh-pyramid.hlsli): each invocation takes its texel's representative pixel and
// writes it at level one and up through every level whose block takes its representative from the texel below, so one
// dispatch writes every level with no level reading another.
//
// The reflection pass's pyramid (frame/sdf-reflection-depth.hlsli), in a fragment that reflects: each invocation takes
// the nearest of its texel's four pixels and the plane they lie on, if one, the group reduces its texels' depths and planes
// to levels two to four in its own memory, and each
// group gathers its level-four texel into the levels above with atomics, over a range the recorder clears to zero
// before the dispatch (SdfWorldPackage.ReflectionDepthWordsBelow). A texel's value is a positive float or zero, whose
// bits order as the floats do, so an atomic maximum of the bits is the maximum of the values.
#define SDF_DYNAMIC_TRANSFORMS
#include "sdf-world.hlsli"
#include "../frame/sdf-mesh-pyramid.hlsli"
#include "../frame/sdf-reflection-depth.hlsli"

groupshared float sdfReflectDepthShared[64];
groupshared float3 sdfReflectPlaneShared[64];

// A level-one texel's plane from its four pixels' inverse depths (first row, then second): the bilinear fit's centre and
// slopes, a plane only where all four are covered and the fit's one degree of freedom past a plane, the diagonals'
// disagreement, stays within the tolerance. A texel the extent's edge cuts holds none.
SdfReflectPlane sdfReflectPixelPlane(float4 inverse, bool whole) {
    SdfReflectPlane plane;

    plane.centre = (0.25 * (((inverse.x + inverse.y) + inverse.z) + inverse.w));
    plane.slope = float2((0.5 * ((inverse.y - inverse.x) + (inverse.w - inverse.z))), (0.5 * ((inverse.z - inverse.x) + (inverse.w - inverse.y))));
    if (!whole || any(inverse <= 0.0) || (abs((inverse.x + inverse.w) - (inverse.y + inverse.z)) > (SdfReflectPlaneTolerance * plane.centre))) {
        plane.centre = 0.0;
    }
    return plane;
}
// A texel's plane from its four children's at the level below (x then y), each `half` render pixels from the texel's
// centre along each axis, and their nearest depths: the mean of the planes of the children with covered pixels, a plane
// only where each of those holds one lying on the mean within the tolerance across its own block. A child no mesh covers
// holds nothing a ray can meet, so it neither joins nor refuses the plane.
SdfReflectPlane sdfReflectMergePlanes(float3 children[4], float4 nearest, float half) {
    SdfReflectPlane plane;
    float count = 0.0;
    bool holds = true;

    plane.centre = 0.0;
    plane.slope = float2(0.0, 0.0);

    [unroll]
    for (uint child = 0u; (child < 4u); child++) {
        float2 offset = (float2((((child & 1u) != 0u) ? half : -half), (((child >> 1u) != 0u) ? half : -half)));

        if (nearest[child] > 0.0) {
            holds = (holds && (children[child].x > 0.0));
            plane.centre += (children[child].x - dot(children[child].yz, offset));
            plane.slope += children[child].yz;
            count += 1.0;
        }
    }
    if ((count <= 0.0) || !holds) {
        plane.centre = 0.0;
        return plane;
    }
    plane.centre /= count;
    plane.slope /= count;

    float limit = (SdfReflectPlaneTolerance * plane.centre);

    [unroll]
    for (uint child = 0u; (child < 4u); child++) {
        float2 offset = (float2((((child & 1u) != 0u) ? half : -half), (((child >> 1u) != 0u) ? half : -half)));

        holds = (holds && ((nearest[child] <= 0.0) ||
            ((abs(children[child].x - (plane.centre + dot(plane.slope, offset))) <= limit) &&
             all((abs(children[child].yz - plane.slope) * (2.0 * half)) <= limit))));
    }
    plane.centre = (holds ? plane.centre : 0.0);
    return plane;
}
void sdfReflectWritePlane(uint2 dims, uint level, uint2 texel, SdfReflectPlane plane) {
    uint word = (sdfReflectPlaneBase(dims, level) + (SDF_REFLECTION_PLANE_WORDS * sdfReflectTexelIndex(dims, level, texel)));

    sdfReflectionDepthRW[word] = asuint(plane.centre);
    sdfReflectionDepthRW[word + 1u] = asuint(plane.slope.x);
    sdfReflectionDepthRW[word + 2u] = asuint(plane.slope.y);
}
// Gathers a group's texel of the group's level into a texel of a level above it, whose centre lies `offset` render pixels
// from the group's: a child on no one plane marks it so, and a planar one joins its ranges, its plane taken about the
// texel's centre.
void sdfReflectGatherPlane(uint2 dims, uint level, uint2 texel, SdfReflectPlane plane, float2 offset) {
    uint word = (sdfReflectGatheredPlaneBase(dims, level) + (SDF_REFLECTION_GATHERED_PLANE_WORDS * sdfReflectTexelIndex(dims, level, texel)));
    uint previous;

    if (plane.centre <= 0.0) {
        InterlockedOr(sdfReflectionDepthRW[word], 1u, previous);
        return;
    }

    uint3 keys = uint3(puckOrderedFromFloat(plane.centre + dot(plane.slope, offset)), puckOrderedFromFloat(plane.slope.x), puckOrderedFromFloat(plane.slope.y));

    InterlockedOr(sdfReflectionDepthRW[word], 2u, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 1u], keys.x, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 2u], keys.y, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 3u], keys.z, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 4u], ~keys.x, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 5u], ~keys.y, previous);
    InterlockedMax(sdfReflectionDepthRW[word + 6u], ~keys.z, previous);
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
    uint2 dims = worldViewDims(worldView());
    uint words;
    uint stride;

    sdfMeshPyramidRW.GetDimensions(words, stride);

    SdfMeshPyramidLayout layout = sdfMeshPyramidLayout(dims, words);
    uint levels = layout.levels;
    // The occlusion's pattern step (sdfMeshPattern), which turns each level's choice of child.
    uint step = (sdfMeshSamplePhase(passGroup.historyFrames, passGroup.temporal) & 7u);
    bool inside = all(id.xy < sdfMeshPyramidExtent(dims, 1u));

    if ((levels > 0u) && inside) {
        uint2 pixel = sdfMeshPyramidChild(id.xy, dims, 1u, step);
        float4 texel = meshVisibility.Load(int3(int2(pixel), 0));
        bool covered = ((passGroup.meshDraws != 0u) && (texel.y >= 1.0));
        uint t = (covered ? asuint(texel.x) : 0u);
        uint at = (pixel.x | (pixel.y << 16u));
        uint2 block = id.xy;

        [loop]
        for (uint level = 1u; (level <= levels); level++) {
            uint word = sdfMeshPyramidWord(layout, level, block);

            sdfMeshPyramidRW[word] = t;
            sdfMeshPyramidRW[word + 1u] = at;
            sdfWorkTexels++;

            uint2 parent = (block >> 1u);

            if ((level == levels) || any(sdfMeshPyramidChild(parent, sdfMeshPyramidExtent(dims, level), (level + 1u), step) != block)) {
                break;
            }

            block = parent;
        }
    }

    // The reflection pyramid, held only by a fragment that reflects: a condition of the dispatch alone, so every lane of
    // a group reaches the barriers below.
    uint depthWords;

    sdfReflectionDepthRW.GetDimensions(depthWords, stride);
    if (sdfReflectDepthHeld(dims, depthWords)) {
        float nearest = 0.0;
        SdfReflectPlane plane;

        plane.centre = 0.0;
        plane.slope = float2(0.0, 0.0);
        if (inside) {
            uint2 first = (id.xy << 1u);
            uint2 last = min((first + 1u), (dims - 1u));
            float4 inverse = float4(sdfReflectDepthPixel(first), sdfReflectDepthPixel(uint2(last.x, first.y)),
                sdfReflectDepthPixel(uint2(first.x, last.y)), sdfReflectDepthPixel(last));

            nearest = max(max(inverse.x, inverse.y), max(inverse.z, inverse.w));
            plane = sdfReflectPixelPlane(inverse, all(last == (first + 1u)));
            sdfReflectionDepthRW[sdfReflectDepthWord(0u, dims, 1u, id.xy)] = asuint(nearest);
            sdfReflectWritePlane(dims, 1u, id.xy, plane);
            sdfWorkTexels++;
        }
        sdfReflectDepthShared[(lane.y * 8u) + lane.x] = nearest;
        sdfReflectPlaneShared[(lane.y * 8u) + lane.x] = float3(plane.centre, plane.slope);

        // Levels two to four: at each, the lanes on the level's grid take the nearest of their block's four texels of the
        // level below, which the lanes beside them hold, and the plane they share, if they share one.
        [unroll]
        for (uint level = 2u; (level <= SdfReflectDepthGroupLevel); level++) {
            uint span = (1u << (level - 2u));
            bool leads = all((lane.xy & ((span << 1u) - 1u)) == 0u);

            GroupMemoryBarrierWithGroupSync();
            if (leads) {
                uint at = ((lane.y * 8u) + lane.x);
                float3 children[4] = {
                    sdfReflectPlaneShared[at], sdfReflectPlaneShared[at + span],
                    sdfReflectPlaneShared[at + (span * 8u)], sdfReflectPlaneShared[at + (span * 9u)]
                };
                float4 nearests = float4(nearest, sdfReflectDepthShared[at + span], sdfReflectDepthShared[at + (span * 8u)], sdfReflectDepthShared[at + (span * 9u)]);

                nearest = max(max(nearests.x, nearests.y), max(nearests.z, nearests.w));
                plane = sdfReflectMergePlanes(children, nearests, float(1u << (level - 2u)));
            }
            GroupMemoryBarrierWithGroupSync();
            if (leads) {
                uint2 texel = (id.xy >> (level - 1u));

                sdfReflectDepthShared[(lane.y * 8u) + lane.x] = nearest;
                sdfReflectPlaneShared[(lane.y * 8u) + lane.x] = float3(plane.centre, plane.slope);
                if (all(texel < sdfMeshPyramidExtent(dims, level))) {
                    sdfReflectionDepthRW[sdfReflectDepthWord(sdfReflectDepthBase(dims, level), dims, level, texel)] = asuint(nearest);
                    sdfReflectWritePlane(dims, level, texel, plane);
                    sdfWorkTexels++;
                }
            }
        }

        // The levels above: the group's one texel of level four joins each texel it lies in, its depth and its plane.
        if (all(lane.xy == 0u) && (nearest > 0.0)) {
            float2 centre = sdfReflectTexelCentre(SdfReflectDepthGroupLevel, group.xy);

            [loop]
            for (uint level = (SdfReflectDepthGroupLevel + 1u); (level <= SDF_REFLECTION_DEPTH_LEVELS); level++) {
                uint2 texel = (group.xy >> (level - SdfReflectDepthGroupLevel));
                uint previous;

                InterlockedMax(sdfReflectionDepthRW[sdfReflectDepthWord(sdfReflectDepthBase(dims, level), dims, level, texel)], asuint(nearest), previous);
                sdfReflectGatherPlane(dims, level, texel, plane, (sdfReflectTexelCentre(level, texel) - centre));
            }
        }
    }

    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
