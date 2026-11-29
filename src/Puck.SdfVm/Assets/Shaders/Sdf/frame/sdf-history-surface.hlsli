#ifndef FRAME_SDF_HISTORY_SURFACE_HLSLI
#define FRAME_SDF_HISTORY_SURFACE_HLSLI

// The address of history surface word `word` of output pixel `pixel` (its row-major index) in an output of `extent`: the
// one place the surface's planar layout is spelled.
uint sdfHistoryWord(uint pixel, uint word, uint2 extent) {
    return ((word * (extent.x * extent.y)) + pixel);
}

// Word five holds feature.z (f16, bits 0..15), the feature lifetime (bits 16..19, at most SDF_TEMPORAL_PERIOD), the
// generation tag of the draw word zero names (bits 20..29: 0 for none, else the draw's generation % 1023 + 1), and two
// smooth-direction bits in 30..31 (x then y).
static const uint SdfHistoryLifeShift = 16u;
static const uint SdfHistoryLifeMask = 0xFu;
static const uint SdfHistoryGenShift = 20u;
static const uint SdfHistoryGenMask = 0x3FFu;
static const uint SdfHistoryRateShift = 30u;

#endif
