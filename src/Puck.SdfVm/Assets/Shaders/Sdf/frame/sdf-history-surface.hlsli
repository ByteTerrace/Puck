#ifndef FRAME_SDF_HISTORY_SURFACE_HLSLI
#define FRAME_SDF_HISTORY_SURFACE_HLSLI
#include "../isa/sdf-render.hlsli"

// The history surface (SdfWorldPackage.HistorySurface): SDF_HISTORY_SURFACE_WORDS words an output pixel, in planes, so a
// wave's lanes read or write one word of adjacent pixels in one coalesced transaction. This file is the one place its
// layout is spelled; every reader and writer goes through the functions below.
// - Word 0 (SdfHistoryIdentityWord): the receiver's visibility identity, zero for none.
// - Word 1 (SdfHistoryReceiverWord): the receiver's tangent-plane distance along the output ray, as a half float less its
//   sign and lowest bit (a relative 2^-9, far inside SdfHistoryDepthTolerance), in bits 0 to 13; the gathered weight in
//   sixty-thirds of SDF_HISTORY_WEIGHT_CAP in bits 14 to 19; the generation tag of the draw word 0 names in bits 20 to 29
//   (0 for none, else the draw's generation % 1023 + 1); and two smooth-direction bits in 30 and 31 (x then y).
// - Word 2 (SdfHistoryPhasesWord): the stationary window's phases, a nibble a jitter phase from the low bit: zero where
//   the window holds no sample of the phase, else one plus the phase's coverage in SDF_HISTORY_COVERAGE_STEPS steps, so a
//   zeroed surface holds an empty window.
static const uint SdfHistoryIdentityWord = 0u;
static const uint SdfHistoryReceiverWord = 1u;
static const uint SdfHistoryPhasesWord = 2u;
static const uint SdfHistoryWeightShift = 14u;
static const uint SdfHistoryWeightMask = 0x3Fu;
static const uint SdfHistoryGenShift = 20u;
static const uint SdfHistoryGenMask = 0x3FFu;
static const uint SdfHistoryRateShift = 30u;

// The address of history surface word `word` of output pixel `pixel` (its row-major index) in an output of `extent`: the
// one place the surface's planar layout is spelled.
uint sdfHistoryWord(uint pixel, uint word, uint2 extent) {
    return ((word * (extent.x * extent.y)) + pixel);
}

// The receiver word's fields.
float sdfHistoryDistanceOf(uint receiver) {
    return f16tof32((receiver & 0x3FFFu) << 1u);
}
float sdfHistoryWeightOf(uint receiver) {
    return (float((receiver >> SdfHistoryWeightShift) & SdfHistoryWeightMask) * (SDF_HISTORY_WEIGHT_CAP / float(SdfHistoryWeightMask)));
}
uint sdfHistoryGenerationOf(uint receiver) {
    return ((receiver >> SdfHistoryGenShift) & SdfHistoryGenMask);
}
uint sdfHistoryRateOf(uint receiver) {
    return (receiver >> SdfHistoryRateShift);
}
// The receiver word of a receiver at `distance` along the output ray with `weight` gathered (held to
// SDF_HISTORY_WEIGHT_CAP), the generation tag of its draw and its smooth-direction bits.
uint sdfHistoryPackReceiver(float distance, float weight, uint generation, uint rate) {
    uint held = ((f32tof16(clamp(distance, 0.0, 65504.0)) & 0x7FFFu) >> 1u);
    uint weighed = (uint)round(saturate(weight / SDF_HISTORY_WEIGHT_CAP) * float(SdfHistoryWeightMask));

    return (held | (weighed << SdfHistoryWeightShift) | ((generation & SdfHistoryGenMask) << SdfHistoryGenShift) | ((rate & 3u) << SdfHistoryRateShift));
}

// The phases word's nibble for jitter phase `phase`: zero for no sample, else one plus its coverage code.
uint sdfHistoryPhaseCode(uint phases, uint phase) {
    return ((phases >> (4u * phase)) & 0xFu);
}
// The coverage a present phase's nibble holds.
float sdfHistoryPhaseCoverage(uint code) {
    return (float(code - 1u) / float(SDF_HISTORY_COVERAGE_STEPS));
}
// The nibble of a present phase of coverage `coverage`, rounded to the nearest step, so full and no coverage are exact.
uint sdfHistoryCoverageCode(float coverage) {
    return ((uint)round(saturate(coverage) * float(SDF_HISTORY_COVERAGE_STEPS)) + 1u);
}

#endif
