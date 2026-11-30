// What a screen-space mirror ray answers (frame/sdf-reflection-march.hlsli), as the pass that traces it hands it to the
// pass that shades with it: the views' reflection records (passes/sdf-views-reflections.hlsli) and the glass reflections
// (passes/sdf-glass-reflections.comp.hlsl) both carry it in two words:
// x: the colour the ray reached, red and green as halves.
// y: its blue as a half in the low bits; above it, as UNORM8, the share of the reflection the colour answers, then the
//    share the open sky answers. Shares summing to zero leave the irradiance volume's reflection whole.
#ifndef FRAME_SDF_REFLECTION_ANSWER_HLSLI
#define FRAME_SDF_REFLECTION_ANSWER_HLSLI

// The colour a ray reached, at the light scale its tracer read it at, and the shares of the reflection that colour (`hit`)
// and the open sky (`open`) answer.
struct SdfReflectAnswer {
    float3 color;
    float hit;
    float open;
};

SdfReflectAnswer sdfReflectAnswer(float3 color, float hit, float open) {
    SdfReflectAnswer answer;

    answer.color = color;
    answer.hit = hit;
    answer.open = open;
    return answer;
}
uint2 sdfReflectAnswerPack(SdfReflectAnswer answer) {
    uint2 shares = (uint2)round(saturate(float2(answer.hit, answer.open)) * 255.0);

    return uint2((f32tof16(answer.color.r) | (f32tof16(answer.color.g) << 16u)), (f32tof16(answer.color.b) | (shares.x << 16u) | (shares.y << 24u)));
}
// The first of a render pixel's two words in a buffer of one answer a pixel, row-major over `extent`.
uint sdfReflectAnswerWord(uint2 pixel, uint2 extent) {
    return (2u * ((pixel.y * extent.x) + pixel.x));
}
SdfReflectAnswer sdfReflectAnswerUnpack(uint2 words) {
    return sdfReflectAnswer(float3(f16tof32(words.x), f16tof32(words.x >> 16u), f16tof32(words.y)),
        (float((words.y >> 16u) & 0xFFu) / 255.0), (float(words.y >> 24u) / 255.0));
}

#endif
