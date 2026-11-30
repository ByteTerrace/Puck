// A non-negative value held in a field narrower than a half float: the top `bits` of the half's fifteen magnitude bits
// (its five exponent bits and the mantissa's highest), so its relative precision is 2^-(bits - 5) over the half's whole
// range, zero stays zero, and the code's unsigned order is the value's. A value below zero or not a number codes as zero,
// and one past the half's largest finite value as that value. `bits` runs from 6 to 15.
#ifndef PUCK_SHARED_HALF_CODE_HLSLI
#define PUCK_SHARED_HALF_CODE_HLSLI

uint puckHalfCode(float value, uint bits) {
    // max(x, 0) answers zero for a NaN operand, and the min holds an infinity.
    return ((f32tof16(min(max(value, 0.0), 65504.0)) & 0x7FFFu) >> (15u - bits));
}
float puckHalfDecode(uint code, uint bits) {
    return f16tof32(code << (15u - bits));
}
// Four values as halves in two words, as a half-float image texel holds them (RenderGraphPackageCatalog.WorkingFormat):
// the first and second components in the first word, the third and fourth in the second, each low half first.
uint2 puckPackHalf4(float4 value) {
    return uint2((f32tof16(value.x) | (f32tof16(value.y) << 16u)), (f32tof16(value.z) | (f32tof16(value.w) << 16u)));
}
float4 puckUnpackHalf4(uint2 words) {
    return float4(f16tof32(words.x & 0xFFFFu), f16tof32(words.x >> 16u), f16tof32(words.y & 0xFFFFu), f16tof32(words.y >> 16u));
}

#endif
