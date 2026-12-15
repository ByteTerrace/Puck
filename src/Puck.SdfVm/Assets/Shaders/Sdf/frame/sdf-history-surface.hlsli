#ifndef FRAME_SDF_HISTORY_SURFACE_HLSLI
#define FRAME_SDF_HISTORY_SURFACE_HLSLI
#include "../isa/sdf-render.hlsli"
#include "Shared/half-code.hlsli"

// The history surface (SdfWorldPackage.HistorySurface): SDF_HISTORY_SURFACE_WORDS words an output pixel, in planes, so a
// wave's lanes read or write one word of adjacent pixels in one coalesced transaction. This file is the one place its
// layout is spelled; every reader and writer goes through the functions below.
// - Word 0 (SdfHistoryIdentityWord): the receiver's visibility identity, zero for none.
// - Word 1 (SdfHistoryReceiverWord): the receiver's tangent-plane distance along the output ray in fourteen bits
//   (Shared/half-code.hlsli, a relative 2^-9, far inside SdfHistoryDepthTolerance), in bits 0 to 13; the gathered weight in
//   sixty-thirds of the live period in bits 14 to 19; the generation tag of the draw word 0 names in bits 20 to 28
//   (0 for none, else the draw's generation % 511 + 1); the trail mark in bit 29, set while the pixel's colour still
//   carries a surface that stood there before (sdf-resolve.comp.hlsl's trail), whose weight bits then hold the share of
//   that surface left rather than a gathered weight; and the settle mark in bits 30 and 31, what the pixel's history
//   says of standing for its shading (passes/sdf-views-rate.hlsli reads it the frame after): SdfHistorySettled once the
//   history is whole, which is a stationary window holding every phase unchanged or, for a pixel that keeps no window,
//   an accepted history gathered to SDF_HISTORY_WEIGHT_CAP that this frame's samples agree with; SdfHistoryChanging
//   where the pixel shows a picture that changes by itself; SdfHistoryGlass where it lies under or beside glass; and
//   SdfHistoryGathering otherwise. A settled pixel's weight is the cap, so its weight bits hold its detail instead
//   (sdfHistoryDetailCode): the contrast of the samples about it, which bounds what the pixel loses when it shows its
//   history without a sample of its own.
// - Word 2 (SdfHistoryPhasesWord): in a native phase window, a nibble a phase from the low bit, zero where
//   the window holds no sample, else one plus the phase's coverage in SDF_HISTORY_COVERAGE_STEPS steps.
//   A cycle longer than the window holds a running sum instead. Bit 31 marks a completed mean.
//   The lower bits track distinct phases for periods through 31, or a count and next phase for longer periods.
//   Both layouts start empty on a zeroed surface or a change of sample grid.
static const uint SdfHistoryIdentityWord = 0u;
static const uint SdfHistoryReceiverWord = 1u;
static const uint SdfHistoryPhasesWord = 2u;
static const uint SdfHistoryWeightShift = 14u;
static const uint SdfHistoryWeightMask = 0x3Fu;
static const uint SdfHistoryGenShift = 20u;
// Holds a draw's reprojection tag, 1..SDF_MESH_SURFACE_TAG_PERIOD (sdfHistoryIdentityGeneration), so it is at least that.
static const uint SdfHistoryGenMask = 0x1FFu;
static const uint SdfHistoryTrailBit = (1u << 29u);
static const uint SdfHistorySettleShift = 30u;
static const uint SdfHistoryGathering = 0u;
static const uint SdfHistoryChanging = 1u;
static const uint SdfHistoryGlass = 2u;
static const uint SdfHistorySettled = 3u;
static const uint SdfHistoryDistanceBits = 14u;

// The address of history surface word `word` of output pixel `pixel` (its row-major index) in an output of `extent`: the
// one place the surface's planar layout is spelled.
uint sdfHistoryWord(uint pixel, uint word, uint2 extent) {
    return ((word * (extent.x * extent.y)) + pixel);
}

// The receiver word's fields.
float sdfHistoryDistanceOf(uint receiver) {
    return puckHalfDecode((receiver & ((1u << SdfHistoryDistanceBits) - 1u)), SdfHistoryDistanceBits);
}
uint sdfHistoryGenerationOf(uint receiver) {
    return ((receiver >> SdfHistoryGenShift) & SdfHistoryGenMask);
}
uint sdfHistorySettleOf(uint receiver) {
    return (receiver >> SdfHistorySettleShift);
}
// The live cycle comes from the pass block. Only the stationary storage depends on the compiled variant.
float sdfHistoryWeightCap() { return max(SDF_HISTORY_WEIGHT_CAP, float(passGroup.temporal)); }
// One shaded frame contributes one sample, independent of the spatial filter's tap weights.
// Quantize the cumulative fraction at phase boundaries, then take the difference. The increments
// sum to exactly 63 codes over any whole period, even when a single frame is less than one code.
// Rounding a fixed 1 / period on every write would leave a 128-phase history at zero forever.
float sdfHistorySampleWeight(uint phase) {
    uint period = (uint)sdfHistoryWeightCap();
    uint before = (phase * SdfHistoryWeightMask) / period;
    uint after = ((phase + 1u) * SdfHistoryWeightMask) / period;
    return float(after - before) * (sdfHistoryWeightCap() / float(SdfHistoryWeightMask));
}
// The gathered weight: the cap for a settled pixel, whose weight bits hold its detail.
float sdfHistoryWeightOf(uint receiver) {
    return ((sdfHistorySettleOf(receiver) == SdfHistorySettled) ? sdfHistoryWeightCap()
        : (float((receiver >> SdfHistoryWeightShift) & SdfHistoryWeightMask) * (sdfHistoryWeightCap() / float(SdfHistoryWeightMask))));
}
// A settled pixel's detail, as its code, and the code of a contrast: the range of the samples about the pixel over
// their sum, zero for none and one for a full step, rounded up so only no contrast at all codes as zero. A bound codes
// alike, so a pixel is within a bound while its code is no greater than the bound's.
uint sdfHistoryDetailOf(uint receiver) {
    return ((receiver >> SdfHistoryWeightShift) & SdfHistoryWeightMask);
}
uint sdfHistoryDetailCode(float contrast) {
    return (uint)ceil(saturate(contrast) * float(SdfHistoryWeightMask));
}
bool sdfHistoryTrailOf(uint receiver) {
    return ((receiver & SdfHistoryTrailBit) != 0u);
}
// The share of the earlier surface a trailing pixel still carries, in sixty-thirds, held in the weight bits.
float sdfHistoryTrailShareOf(uint receiver) {
    return (float((receiver >> SdfHistoryWeightShift) & SdfHistoryWeightMask) / float(SdfHistoryWeightMask));
}
// The receiver word of a receiver at `distance` along the output ray with `weight` gathered (held to
// SDF_HISTORY_WEIGHT_CAP), the generation tag of its draw and its settle mark; for a settled pixel, its detail's code
// (`detail`) in the weight's place; or, for a trailing pixel (`trail`), the trail mark with the share of the earlier
// surface left, `weight` over SDF_HISTORY_WEIGHT_CAP.
uint sdfHistoryPackReceiver(float distance, float weight, uint generation, uint settle, bool trail, uint detail) {
    uint held = puckHalfCode(distance, SdfHistoryDistanceBits);
    uint weighed = ((settle == SdfHistorySettled) ? min(detail, SdfHistoryWeightMask)
        : (uint)round(saturate(weight / sdfHistoryWeightCap()) * float(SdfHistoryWeightMask)));

    return (held | (weighed << SdfHistoryWeightShift) | ((generation & SdfHistoryGenMask) << SdfHistoryGenShift) |
        (trail ? SdfHistoryTrailBit : 0u) | ((settle & 3u) << SdfHistorySettleShift));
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
// Whether a phases word holds every phase: each nibble's bits folded onto its lowest, which every phase must hold.
bool sdfHistoryPhasesComplete(uint phases) {
    uint present = ((phases | (phases >> 1u)) | ((phases >> 2u) | (phases >> 3u)));

    uint mask = 0x11111111u >> (4u * (8u - SDF_TEMPORAL_PERIOD));
    return ((present & mask) == mask);
}
// The coverage codes of a phases word's present phases summed, in SDF_HISTORY_COVERAGE_STEPS steps a phase: its window's
// coverage over SDF_TEMPORAL_PERIOD such steps, exact.
uint sdfHistoryCoverageSteps(uint phases) {
    uint steps = 0u;

    [unroll] for (uint phase = 0u; phase < SDF_TEMPORAL_PERIOD; phase++) {
        uint code = sdfHistoryPhaseCode(phases, phase);

        steps += ((code != 0u) ? (code - 1u) : 0u);
    }
    return steps;
}
#if SDF_TEMPORAL_PERIOD != 8 && SDF_TEMPORAL_PERIOD != 4
#error The stationary window holds eight phases or a four-word cycle sum.
#endif

#endif
