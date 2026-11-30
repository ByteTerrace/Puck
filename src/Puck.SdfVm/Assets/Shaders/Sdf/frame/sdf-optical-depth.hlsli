// Shared signed optical-depth integration for camera and cascade rays. Quantize the two endpoints separately so
// paired faces cancel their distance to the receiver exactly, independently of raster order. The camera's sums are 64
// bits a channel (sdfOpticalDepthAccumulate); a cascade's are one wrapping 32-bit word a channel at scales of their own
// (sdfShadowOpticalAccumulate), exact whenever a texel's true optical depth fits a signed word at those scales
// (SdfWorldPackage.ShadowOpticalDistanceScale).
#ifndef SDF_OPTICAL_DEPTH_HLSLI
#define SDF_OPTICAL_DEPTH_HLSLI
#include "../isa/sdf-render.hlsli"
static const float SdfGlassDepthDistanceLimit = 65535.0;
static const float SdfGlassAbsorptionLimit = 32767.0;

float sdfOpticalDepthOf(uint low, uint high) {
    float steps = float(asint(high)) * 4294967296.0 + float(low);
    return steps / (SDF_GLASS_ABSORPTION_SCALE * SDF_GLASS_DEPTH_DISTANCE_SCALE);
}

uint2 sdfGlassProduct(uint left, uint right) {
    uint low = (left & 0xFFFFu) * (right & 0xFFFFu);
    uint lowHigh = (left & 0xFFFFu) * (right >> 16u);
    uint highLow = (left >> 16u) * (right & 0xFFFFu);
    uint middle = (low >> 16u) + (lowHigh & 0xFFFFu) + (highLow & 0xFFFFu);
    return uint2((low & 0xFFFFu) | (middle << 16u), (left >> 16u) * (right >> 16u) + (lowHigh >> 16u) + (highLow >> 16u) + (middle >> 16u));
}

// Round endpoints separately so a closed segment cancels its common receiver exactly.
uint sdfOpticalDepthSpan(float t, float receiver, float distanceScale) {
    uint end = (uint)round(clamp(receiver, 0.0, SdfGlassDepthDistanceLimit) * distanceScale);
    uint start = (uint)round(clamp(t, 0.0, SdfGlassDepthDistanceLimit) * distanceScale);

    return (end > start ? end - start : 0u);
}

uint2 sdfOpticalDepthTerm(float t, float receiver, float density, float distanceScale, float absorptionScale) {
    uint coefficient = (uint)round(clamp(density, 0.0, SdfGlassAbsorptionLimit) * absorptionScale);
    return uint2(coefficient, sdfOpticalDepthSpan(t, receiver, distanceScale));
}

void sdfOpticalDepthAccumulate(RWStructuredBuffer<uint> sums, uint word, float t, float receiver, bool front, float density) {
    uint2 term = sdfOpticalDepthTerm(t, receiver, density, SDF_GLASS_DEPTH_DISTANCE_SCALE, SDF_GLASS_ABSORPTION_SCALE);
    uint2 value = sdfGlassProduct(term.x, term.y);
    if (!front) { value = uint2(0u - value.x, ~value.y + (value.x == 0u ? 1u : 0u)); }
    uint before;
    uint ignored;
    InterlockedAdd(sums[word], value.x, before);
    InterlockedAdd(sums[word + 1u], value.y + (before > 0xFFFFFFFFu - value.x ? 1u : 0u), ignored);
}

// A cascade texel's optical depth from its one-word sum, read signed: a texel whose light starts inside glass sums
// below zero.
float sdfShadowOpticalDepthOf(uint sum) {
    return float(asint(sum)) / (SDF_SHADOW_OPTICAL_ABSORPTION_SCALE * SDF_SHADOW_OPTICAL_DISTANCE_SCALE);
}
// Adds one cascade face's term to a one-word sum. The product and the sum wrap modulo 2^32, which leaves the sum of
// every term exact modulo 2^32, so the faces' cancellation holds whatever their spans and order.
void sdfShadowOpticalAccumulate(RWStructuredBuffer<uint> sums, uint word, float t, float receiver, bool front, float density) {
    uint2 term = sdfOpticalDepthTerm(t, receiver, density, SDF_SHADOW_OPTICAL_DISTANCE_SCALE, SDF_SHADOW_OPTICAL_ABSORPTION_SCALE);
    uint value = (term.x * term.y);
    uint ignored;
    InterlockedAdd(sums[word], (front ? value : (0u - value)), ignored);
}
#endif
