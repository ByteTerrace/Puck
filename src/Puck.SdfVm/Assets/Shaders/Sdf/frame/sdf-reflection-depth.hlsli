// The reflection pass's depth pyramid (SdfWorldPackage.ReflectionDepth), which the pyramid pass writes from the mesh
// target in a fragment that reflects (passes/sdf-mesh-pyramid.comp.hlsl) and the reflection pass marches its mirror rays
// through (passes/sdf-world-views-reflections.comp.hlsl): levels one to SDF_REFLECTION_DEPTH_LEVELS of the render extent,
// each texel of level k standing for its 2^k block of render pixels. A texel holds the nearest covered surface of its
// block as the inverse of its forward depth (asfloat), the largest over the block, and zero where no mesh covers any of
// its pixels; inverse depth is linear along a ray's projection, and a ray whose inverse depth stays above a texel's
// across the texel passes in front of every surface the block shows. Levels lie one after another from level one, each
// row-major over its extent, the view's extent halved per level and rounded up. KEEP IN SYNC with
// SdfWorldPackage.ReflectionDepthWordsBelow, by which the recorder clears the levels the pyramid pass gathers with atomics.
//
// Every texel also holds the plane its block's covered pixels lie on, if they lie on one: the plane's inverse forward depth
// at the texel's centre and its change per render pixel along x and y (SdfReflectPlane), since a plane's inverse depth is
// affine in screen position. A ray's inverse depth and its screen position are both linear in the share of its segment,
// so its gap to a plane is too, and a ray in front of a texel's plane where it enters the texel and where it leaves passes
// in front of the whole block: a march skips a floor or a wall it runs along, which the nearest depth alone, a floor's near
// edge, never lets it pass. After every level's depth come the planes of the levels above the group's, which the pyramid
// pass gathers with atomics into the range the recorder clears (SdfWorldPackage.ReflectionDepthGathered),
// SDF_REFLECTION_GATHERED_PLANE_WORDS a texel: a word of the children seen (bit 0 one with covered pixels on no one plane,
// bit 1 one on a plane), then the ordered keys of the greatest centre and slopes of its planar children taken about the
// texel's centre, then the complements of the least ones' (sdfReflectOrderedKey). The planes of levels one to the group's
// level follow, SDF_REFLECTION_PLANE_WORDS a texel, written whole: zero at the centre where the block holds no one plane.
#ifndef FRAME_SDF_REFLECTION_DEPTH_HLSLI
#define FRAME_SDF_REFLECTION_DEPTH_HLSLI
#include "../field/sdf-component.hlsli"
#include "sdf-mesh-pyramid.hlsli"
#include "sdf-glass-bounds.hlsli"

#if SDF_REFLECTION_DEPTH_LEVELS > 8
#error A march reads a level's base from two four-lane vectors (sdfReflectDepthBases).
#endif
#if SDF_REFLECTION_DEPTH_GROUP_LEVEL != 4
#error A group of the pyramid pass, 8x8 texels of level one, reduces to one texel of level four.
#endif

// The level a group of the pyramid pass reduces in its own memory; the pass gathers the levels above it from the groups'
// texels with atomics.
static const uint SdfReflectDepthGroupLevel = SDF_REFLECTION_DEPTH_GROUP_LEVEL;

// The texels of one level, whose extent is the view's halved per level and rounded up, as the occlusion's pyramid's
// levels are (sdfMeshPyramidExtent).
uint sdfReflectDepthTexels(uint2 dims, uint level) {
    uint2 extent = sdfMeshPyramidExtent(dims, level);

    return (extent.x * extent.y);
}
// The words of the levels below `level`, from level one: the first word of `level`.
uint sdfReflectDepthBase(uint2 dims, uint level) {
    uint base = 0u;

    [loop]
    for (uint below = 1u; (below < level); below++) {
        base += sdfReflectDepthTexels(dims, below);
    }
    return base;
}
#if (SDF_REFLECTION_PLANE_WORDS != 3) || (SDF_REFLECTION_GATHERED_PLANE_WORDS != 7)
#error A texel's plane is its centre's inverse depth and its two slopes (SdfReflectPlane); a gathered one their ranges and a word of the children seen.
#endif

// The first word of a gathered level's planes, from one past the group's level to one past the last level.
uint sdfReflectGatheredPlaneBase(uint2 dims, uint level) {
    uint depths = sdfReflectDepthBase(dims, (SDF_REFLECTION_DEPTH_LEVELS + 1u));

    return (depths + (SDF_REFLECTION_GATHERED_PLANE_WORDS * (sdfReflectDepthBase(dims, level) - sdfReflectDepthBase(dims, (SDF_REFLECTION_DEPTH_GROUP_LEVEL + 1u)))));
}
// The first word of a whole level's planes, from level one to one past the group's level.
uint sdfReflectPlaneBase(uint2 dims, uint level) {
    return (sdfReflectGatheredPlaneBase(dims, (SDF_REFLECTION_DEPTH_LEVELS + 1u)) + (SDF_REFLECTION_PLANE_WORDS * sdfReflectDepthBase(dims, level)));
}
// Whether a buffer of `words` words holds every level and its planes: the pyramid pass of a fragment that does not reflect
// binds a dummy, and writes no level.
bool sdfReflectDepthHeld(uint2 dims, uint words) {
    return (sdfReflectPlaneBase(dims, (SDF_REFLECTION_DEPTH_GROUP_LEVEL + 1u)) <= words);
}
// The index of a level's texel in its level, row-major.
uint sdfReflectTexelIndex(uint2 dims, uint level, uint2 texel) {
    return ((texel.y * sdfMeshPyramidExtent(dims, level).x) + texel.x);
}

// A texel's plane: the inverse forward depth at the texel's centre and its change per render pixel along x and y. A
// centre of zero holds no plane.
struct SdfReflectPlane {
    float centre;
    float2 slope;
};
// How far a block's pixels may lie off the plane taken for it, as a share of the plane's inverse depth: the mesh target's
// depth carries float rounding, which a plane's fit must not refuse, while a march takes no plane whose error passes it.
static const float SdfReflectPlaneTolerance = 2.0e-4;

// A texel's centre in render pixels, on the grid of the pixels' centres, where the march's positions lie.
float2 sdfReflectTexelCentre(uint level, uint2 texel) {
    return float2(texel << level) + (0.5 * float(1u << level));
}
// The plane's inverse depth at a render position.
float sdfReflectPlaneAt(SdfReflectPlane plane, float2 centre, float2 position) {
    return (plane.centre + dot(plane.slope, (position - centre)));
}
// A float's key whose unsigned order is the float's order, so an atomic maximum of keys is the maximum of the values.
uint sdfReflectOrderedKey(float value) {
    uint bits = asuint(value);

    return (((bits & 0x80000000u) != 0u) ? ~bits : (bits | 0x80000000u));
}
float sdfReflectOrderedValue(uint key) {
    return asfloat(((key & 0x80000000u) != 0u) ? (key & 0x7FFFFFFFu) : ~key);
}
// A gathered texel's plane from its words: the middle of its planar children's ranges, where every child it holds with
// covered pixels lies on a plane and the ranges keep each point of the block within the tolerance of that middle; none
// otherwise.
SdfReflectPlane sdfReflectGatheredPlane(uint seen, uint3 greatest, uint3 least, uint level) {
    float3 high = float3(sdfReflectOrderedValue(greatest.x), sdfReflectOrderedValue(greatest.y), sdfReflectOrderedValue(greatest.z));
    float3 low = float3(sdfReflectOrderedValue(~least.x), sdfReflectOrderedValue(~least.y), sdfReflectOrderedValue(~least.z));
    SdfReflectPlane plane;

    plane.centre = (0.5 * (high.x + low.x));
    plane.slope = (0.5 * (high.yz + low.yz));

    float spread = (0.5 * ((high.x - low.x) + (((high.y - low.y) + (high.z - low.z)) * (0.5 * float(1u << level)))));

    plane.centre = (((seen == 2u) && (plane.centre > 0.0) && (spread <= (SdfReflectPlaneTolerance * plane.centre))) ? plane.centre : 0.0);
    return plane;
}
// A texel's plane as the march reads it, whole or gathered by its level.
SdfReflectPlane sdfReflectPlaneOf(uint2 dims, uint level, uint2 texel) {
    uint index = sdfReflectTexelIndex(dims, level, texel);

    if (level > SDF_REFLECTION_DEPTH_GROUP_LEVEL) {
        uint word = (sdfReflectGatheredPlaneBase(dims, level) + (SDF_REFLECTION_GATHERED_PLANE_WORDS * index));

        return sdfReflectGatheredPlane(SDF_CHECKED(sdfReflectionDepth, word, SdfGlassSiteReflectionDepth),
            uint3(SDF_CHECKED(sdfReflectionDepth, (word + 1u), SdfGlassSiteReflectionDepth), SDF_CHECKED(sdfReflectionDepth, (word + 2u), SdfGlassSiteReflectionDepth),
                SDF_CHECKED(sdfReflectionDepth, (word + 3u), SdfGlassSiteReflectionDepth)),
            uint3(SDF_CHECKED(sdfReflectionDepth, (word + 4u), SdfGlassSiteReflectionDepth), SDF_CHECKED(sdfReflectionDepth, (word + 5u), SdfGlassSiteReflectionDepth),
                SDF_CHECKED(sdfReflectionDepth, (word + 6u), SdfGlassSiteReflectionDepth)), level);
    }

    uint word = (sdfReflectPlaneBase(dims, level) + (SDF_REFLECTION_PLANE_WORDS * index));
    SdfReflectPlane plane;

    plane.centre = asfloat(SDF_CHECKED(sdfReflectionDepth, word, SdfGlassSiteReflectionDepth));
    plane.slope = float2(asfloat(SDF_CHECKED(sdfReflectionDepth, (word + 1u), SdfGlassSiteReflectionDepth)), asfloat(SDF_CHECKED(sdfReflectionDepth, (word + 2u), SdfGlassSiteReflectionDepth)));
    return plane;
}
// The bases of levels one to eight, in two vectors, from which a march reads a level's base at each step
// (sdfReflectDepthBaseOf) rather than summing the levels below it.
struct SdfReflectDepthBases {
    uint4 low;
    uint4 high;
};
SdfReflectDepthBases sdfReflectDepthBases(uint2 dims) {
    SdfReflectDepthBases bases;

    bases.low.x = 0u;
    bases.low.y = (bases.low.x + sdfReflectDepthTexels(dims, 1u));
    bases.low.z = (bases.low.y + sdfReflectDepthTexels(dims, 2u));
    bases.low.w = (bases.low.z + sdfReflectDepthTexels(dims, 3u));
    bases.high.x = (bases.low.w + sdfReflectDepthTexels(dims, 4u));
    bases.high.y = (bases.high.x + sdfReflectDepthTexels(dims, 5u));
    bases.high.z = (bases.high.y + sdfReflectDepthTexels(dims, 6u));
    bases.high.w = (bases.high.z + sdfReflectDepthTexels(dims, 7u));
    return bases;
}
uint sdfReflectDepthBaseOf(SdfReflectDepthBases bases, uint level) {
    return sdfComponent(((level <= 4u) ? bases.low : bases.high), ((level - 1u) & 3u));
}
// The word of a level's texel, from the level's base.
uint sdfReflectDepthWord(uint base, uint2 dims, uint level, uint2 texel) {
    return (base + ((texel.y * sdfMeshPyramidExtent(dims, level).x) + texel.x));
}
// Level zero, which no buffer holds: a render pixel's own surface as the mesh target holds it, its inverse forward depth,
// or zero where no mesh covers it. The includer reads the world interface's mesh target.
float sdfReflectDepthPixel(uint2 pixel) {
    float4 texel = meshVisibility.Load(int3(int2(pixel), 0));

    return (((passGroup.meshDraws != 0u) && (texel.y >= 1.0) && (texel.w > 0.0)) ? (1.0 / texel.w) : 0.0);
}

#endif
