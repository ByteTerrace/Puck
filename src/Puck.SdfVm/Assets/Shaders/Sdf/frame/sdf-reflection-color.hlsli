// The reflection pass's prefiltered history colour (SdfWorldPackage.ReflectionColorWritten), which the pass's first
// dispatch writes from the preceding frame's history colour and its second reads a mirror ray's hit from
// (passes/sdf-world-views-reflections.comp.hlsl): levels one to SDF_REFLECTION_COLOR_LEVELS of the history's extent (the
// output extent, passGroup.viewsRate.zw), each texel of level k the mean of the history pixels of its 2^k block that lie
// inside the extent, premultiplied by coverage as the history is. A texel is two words, its red and green as halves,
// then its blue and coverage. Levels lie one after another from level one, each row-major over its extent, the extent
// halved per level and rounded up, as the reflection pyramid's are (sdfReflectDepthBases). KEEP IN SYNC with
// SdfWorldPackage.ReflectionColorWordsPerTile, which sizes the buffer per tile of the output extent.
#ifndef FRAME_SDF_REFLECTION_COLOR_HLSLI
#define FRAME_SDF_REFLECTION_COLOR_HLSLI
#include "sdf-reflection-depth.hlsli"

#if SDF_REFLECTION_COLOR_LEVELS > 5
#error One group of the prefilter, 8x8 invocations of level two, reduces a 32 by 32 block to every level.
#endif

// The reflection pass writes the levels and reads them in one pass; a pass after it reads them only.
#if defined(SDF_VIEWS_REFLECTIONS_PASS)
#define sdfReflectionColorBuffer sdfReflectionColorRW
#else
#define sdfReflectionColorBuffer sdfReflectionColor
#endif

uint2 sdfReflectColorPack(float4 color) {
    return uint2((f32tof16(color.r) | (f32tof16(color.g) << 16u)), (f32tof16(color.b) | (f32tof16(color.a) << 16u)));
}
float4 sdfReflectColorUnpack(uint2 words) {
    return float4(f16tof32(words.x), f16tof32(words.x >> 16u), f16tof32(words.y), f16tof32(words.y >> 16u));
}
// The first word of a level's texel, from the level's base texel (sdfReflectDepthBaseOf over the history's extent).
uint sdfReflectColorWord(uint base, uint2 dims, uint level, uint2 texel) {
    return (2u * sdfReflectDepthWord(base, dims, level, texel));
}
float4 sdfReflectColorTexel(uint base, uint2 dims, uint level, uint2 texel) {
    uint word = sdfReflectColorWord(base, dims, level, texel);

    return sdfReflectColorUnpack(uint2(sdfReflectionColorBuffer[word], sdfReflectionColorBuffer[word + 1u]));
}
// The uniform cubic B-spline's four weights at a fraction `f` past the second of four texels, which sum to one.
float4 sdfReflectSplineWeights(float f) {
    float f2 = (f * f);
    float f3 = (f2 * f);
    float g = (1.0 - f);

    return (float4((g * g * g), (((3.0 * f3) - (6.0 * f2)) + 4.0), ((((-3.0 * f3) + (3.0 * f2)) + (3.0 * f)) + 1.0), f3) / 6.0);
}
// One level's sample at `uv` over the history's extent `dims`: level zero is the history itself, filtered by the
// sampler; a level above it is reconstructed by the cubic B-spline over its 4 by 4 texels about the position, each
// clamped into the level's extent. A level's texel is a box mean of many history pixels, and a bilinear read of box means
// shows their lattice wherever what they hold changes (a reflected window's edge as a grid of soft rectangles); the
// spline's read is smooth across texels, so a rough surface's blur has no lattice whatever the level.
float4 sdfReflectColorLevel(SdfReflectDepthBases bases, float2 uv, uint2 dims, uint level) {
    if (level == 0u) {
        return sdfReflectionHistory.SampleLevel(samplers[SDF_FILTER_LINEAR], uv, 0.0);
    }

    uint base = sdfReflectDepthBaseOf(bases, level);
    int2 last = (int2(sdfMeshPyramidExtent(dims, level)) - 1);
    float2 position = (((uv * float2(dims)) / float(1u << level)) - 0.5);
    float2 corner = floor(position);
    float4 wx = sdfReflectSplineWeights(position.x - corner.x);
    float4 wy = sdfReflectSplineWeights(position.y - corner.y);
    float4 color = float4(0.0, 0.0, 0.0, 0.0);

    [unroll]
    for (uint row = 0u; (row < 4u); row++) {
        float4 rowSum = float4(0.0, 0.0, 0.0, 0.0);
        int y = clamp(((int)corner.y + ((int)row - 1)), 0, last.y);

        [unroll]
        for (uint column = 0u; (column < 4u); column++) {
            int x = clamp(((int)corner.x + ((int)column - 1)), 0, last.x);

            rowSum += (sdfComponent(wx, column) * sdfReflectColorTexel(base, dims, level, uint2(int2(x, y))));
        }
        color += (sdfComponent(wy, row) * rowSum);
    }
    return color;
}
// The history colour about `uv` averaged over a footprint of `radius` history pixels: the levels whose texels span the
// radius, blended between the two either side of it, so the read widens smoothly as the footprint grows and a footprint
// under a pixel reads the history itself.
float4 sdfReflectColorFootprint(float2 uv, uint2 dims, float radius) {
    SdfReflectDepthBases bases = sdfReflectDepthBases(dims);
    float lod = clamp(log2(max(radius, 1.0)), 0.0, float(SDF_REFLECTION_COLOR_LEVELS));
    uint fine = min((uint)lod, (SDF_REFLECTION_COLOR_LEVELS - 1u));
    float blend = saturate(lod - float(fine));
    float4 color = sdfReflectColorLevel(bases, uv, dims, fine);

    if (blend > 0.0) {
        color = lerp(color, sdfReflectColorLevel(bases, uv, dims, (fine + 1u)), blend);
    }
    return color;
}

#endif
