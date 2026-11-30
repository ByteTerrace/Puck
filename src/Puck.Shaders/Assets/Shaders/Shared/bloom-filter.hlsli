// Conservative bloom resampling. Reflection is about pixel-cell edges, not their centres. A symmetric
// convolution on that extension preserves both a constant and the sum of the finite image. Resampling
// integrates each destination cell, rather than point-sampling an odd-sized grid, preserving the mean too.
#ifndef PUCK_BLOOM_FILTER_HLSLI
#define PUCK_BLOOM_FILTER_HLSLI

#include "component.hlsli"
#include "luma.hlsli"

struct BloomAxis {
    // Cache the common enlargement/downfilter pairs. Placement may reduce an arbitrarily larger
    // source envelope, so count is not bounded by this cache; later pairs use the complete interval.
    float3 position;
    float3 weight;
    uint count;
    int first;
    float left;
    float length;
    uint source;
};

float2 bloomReflect(float2 uv) {
    return 1.0 - abs(1.0 - 2.0 * frac(uv * 0.5));
}

// Pair adjacent cell contributions into one hardware-linear sample. Integer-offset convolutions commute
// with these pairs, including reflected pairs at a boundary. Zero pairs are never sampled.
BloomAxis bloomBoxAxis(uint pixel, uint source, uint destination) {
    BloomAxis axis = (BloomAxis)0;
    uint numerator = pixel * source;
    int first = int(numerator / destination);
    float left = float(numerator % destination) / float(destination);
    float length = float(source) / float(destination);
    float right = left + length;
    [unroll] for (uint pair = 0; pair < 3u; pair++) {
        float cell = float(pair * 2u);
        float a = max(0.0, min(right, cell + 1.0) - max(left, cell));
        float b = max(0.0, min(right, cell + 2.0) - max(left, cell + 1.0));
        float weight = a + b;
        if (weight > 0.0) {
            axis.position[pair] = (float(first) + cell + 0.5 + b / weight) / float(source);
            axis.weight[pair] = weight / length;
            axis.count = pair + 1u;
        }
    }
    return axis;
}

// Integral of the unit triangular reconstruction basis, in local coordinates to avoid cancellation on
// large images. Its reflected finite-domain integral is exactly one source cell per source value.
float bloomHatIntegral(float x) {
    float a = saturate(x + 1.0);
    float b = saturate(1.0 - x);
    return x < 0.0 ? 0.5 * a * a : 1.0 - 0.5 * b * b;
}

float2 bloomLinearPair(int first, float left, float length, uint source, uint pair) {
    float right = left + length;
    float cell = float(pair * 2u);
    float a = max(0.0, bloomHatIntegral(right - cell) - bloomHatIntegral(left - cell));
    float b = max(0.0, bloomHatIntegral(right - cell - 1.0) - bloomHatIntegral(left - cell - 1.0));
    float weight = a + b;
    return weight > 0.0 ? float2((float(first) + cell + 0.5 + b / weight) / float(source), weight / length) : 0.0;
}

BloomAxis bloomLinearAxisLocal(int first, float left, float length, uint source) {
    BloomAxis axis = (BloomAxis)0;
    axis.first = first;
    axis.left = left;
    axis.length = length;
    axis.source = source;
    // The last overlapping hat has its centre strictly before right + 1. Include every such basis,
    // including the half-cell edge support, rather than renormalizing an incomplete footprint.
    axis.count = uint(ceil((left + length + 1.0) * 0.5));
    [unroll] for (uint pair = 0; pair < 3u; pair++) {
        if (pair < axis.count) {
            float2 tap = bloomLinearPair(first, left, length, source, pair);
            axis.position[pair] = tap.x;
            axis.weight[pair] = tap.y;
        }
    }
    return axis;
}

float2 bloomAxisPair(BloomAxis axis, uint pair) {
    if (pair < 3u) { return float2(puckComponent(axis.position, pair), puckComponent(axis.weight, pair)); }
    return bloomLinearPair(axis.first, axis.left, axis.length, axis.source, pair);
}

BloomAxis bloomLinearAxis(uint pixel, uint source, uint destination) {
    uint numerator = pixel * source;
    int first = int(numerator / destination);
    float fraction = float(numerator % destination) / float(destination);
    if (fraction < 0.5) { first--; fraction += 1.0; }
    return bloomLinearAxisLocal(first, fraction - 0.5, float(source) / float(destination), source);
}

BloomAxis bloomLinearAxisRange(float left, float length, uint source) {
    int first = int(floor(left - 0.5));
    return bloomLinearAxisLocal(first, left - 0.5 - float(first), length, source);
}

float3 bloomAreaSample(Texture2D<float4> image, SamplerState filter, BloomAxis x, BloomAxis y, float2 offset) {
    float3 color = 0.0;
    // Keep the common pyramid/enlargement loop free of general-footprint evaluation per sample. The taps are chosen by
    // component (Shared/component.hlsli): these loops stay rolled, so an index would put the axes in function memory.
    if (x.count <= 3u && y.count <= 3u) {
        [loop] for (uint j = 0u; j < y.count; j++) {
            [loop] for (uint i = 0u; i < x.count; i++) {
                color += puckComponent(x.weight, i) * puckComponent(y.weight, j) * image.SampleLevel(filter,
                    bloomReflect(float2(puckComponent(x.position, i), puckComponent(y.position, j)) + offset), 0).rgb;
            }
        }
        return color;
    }
    [loop] for (uint j = 0u; j < y.count; j++) {
        float2 ty = bloomAxisPair(y, j);
        [loop] for (uint i = 0u; i < x.count; i++) {
            float2 tx = bloomAxisPair(x, i);
            color += tx.y * ty.y * image.SampleLevel(filter,
                bloomReflect(float2(tx.x, ty.x) + offset), 0).rgb;
        }
    }
    return color;
}

float3 bloomIntegerTent(Texture2D<float4> image, SamplerState filter, BloomAxis x, BloomAxis y, float2 texel, float spacing) {
    float3 color = 0.0;
    [unroll] for (int j = -1; j <= 1; j++) {
        [unroll] for (int i = -1; i <= 1; i++) {
            color += float((2 - abs(i)) * (2 - abs(j))) / 16.0 *
                bloomAreaSample(image, filter, x, y, float2(i, j) * texel * spacing);
        }
    }
    return color;
}

float3 bloomTent(Texture2D<float4> image, SamplerState filter, BloomAxis x, BloomAxis y, uint2 source, float spacing) {
    float lower = floor(spacing);
    float fraction = spacing - lower;
    float2 texel = 1.0 / float2(source);
    float3 color = bloomIntegerTent(image, filter, x, y, texel, lower);
    // Interpolate whole symmetric kernels. A fractional shift of one already-resampled point would
    // combine the two interpolations, breaking the conservative resampling at odd grid boundaries.
    if (fraction > 0.0) {
        color = lerp(color, bloomIntegerTent(image, filter, x, y, texel, lower + 1.0), fraction);
    }
    return color;
}

// The part of a colour a bloom cutoff selects to scatter: a smooth ramp by Rec. 709 luminance from none at half the
// cutoff to all of it at one and a half, and the whole colour when no cutoff is set. The down pass selects with it and
// the composites that take the selected light away again (sdf-bloom-apply, place) read the same ramp, so what one
// scatters is what the other removes.
float3 bloomSelected(float3 color, float cutoff) {
    float3 selected = color;
    if (cutoff > 0.0) {
        selected *= smoothstep(cutoff * 0.5, cutoff * 1.5, dot(color, PuckRec709Luminance));
    }
    return selected;
}
#endif
