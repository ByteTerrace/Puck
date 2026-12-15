// What a screen-space mirror ray answers (frame/sdf-reflection-march.hlsli), as the pass that traces it hands it to the
// pass that reads it: the views' reflection records and the glass reflections (passes/sdf-views-reflections.hlsli) carry
// it in their first two words:
// x: the colour the ray reached, a shared-exponent word (Shared/shared-exponent.hlsli).
// y: as UNORM8, the share of the reflection the colour answers in bits 0 to 7, then the share the open sky answers in 8
//    to 15; the ray's travel to what it reached, in metres, as a fifteen-bit half code (Shared/half-code.hlsli, a relative
//    2^-10) in bits 16 to 30, all ones for a ray that reached the open sky and zero for one that answered nothing to
//    re-aim; and in bit 31
//    whether what it reached moved since the preceding frame. Shares summing to zero leave the irradiance volume's
//    reflection whole.
#ifndef FRAME_SDF_REFLECTION_ANSWER_HLSLI
#define FRAME_SDF_REFLECTION_ANSWER_HLSLI
#include "Shared/shared-exponent.hlsli"
#include "Shared/half-code.hlsli"

// Trace diagonals first in each 2x2 cell, in the same order on every jitter cycle.
// A 14-frame cycle advances a free-running four-way sequence by two representatives.
uint2 sdfReflectCellOffset(uint frames, uint period, uint cellEdge) {
    uint turn = ((frames % max(period, 4u)) & 3u);
    return ((cellEdge > 1u) ? uint2((turn & 1u), ((turn >> 1u) ^ (turn & 1u))) : uint2(0u, 0u));
}

// Only the two UNORM8 shares carry evidence. A travel code or motion flag alone
// cannot stand in for light when normalising compatible neighbours.
bool sdfReflectObserved(uint sharesAndTravel) {
    return (sharesAndTravel & 0xFFFFu) != 0u;
}

static const uint SdfReflectTravelBits = 15u;
static const uint SdfReflectTravelOpen = ((1u << SdfReflectTravelBits) - 1u);
static const uint SdfReflectMovedBit = (1u << 31u);
// The travel of a ray that reached the open sky.
static const float SdfReflectTravelSky = -1.0;
// The roughness up to which the screen answers a surface's whole reflection, and from which the volume answers it alone.
static const float SdfReflectSharp = 0.3;
static const float SdfReflectRough = 0.55;

// The share of a surface's reflection the screen may answer at a roughness: whole to SdfReflectSharp, none from
// SdfReflectRough. The tracer folds it into an answer's shares at the roughness it traced, and the reader takes the
// share its own roughness keeps (sdfViewsScreenAt).
float sdfReflectGlossy(float roughness) {
    return (1.0 - smoothstep(SdfReflectSharp, SdfReflectRough, roughness));
}

// The colour a ray reached, at the light scale its tracer read it at, and the shares of the reflection that colour (`hit`)
// and the open sky (`open`) answer. `travel` is how far the ray ran from its origin to the surface it reached, which a
// pixel beside the ray's own re-aims along its own mirror ray (passes/sdf-world-views-reflections.comp.hlsl): zero where
// the answer holds none to re-aim, SdfReflectTravelSky where it reached the open sky. `moved` says the surface it reached
// moved since the preceding frame, which a re-aimed read, placed where that surface stands now, would read from the
// wrong place.
struct SdfReflectAnswer {
    float3 color;
    float hit;
    float open;
    float travel;
    bool moved;
};

SdfReflectAnswer sdfReflectAnswer(float3 color, float hit, float open) {
    SdfReflectAnswer answer;

    answer.color = color;
    answer.hit = hit;
    answer.open = open;
    answer.travel = 0.0;
    answer.moved = false;
    return answer;
}
uint2 sdfReflectAnswerPack(SdfReflectAnswer answer) {
    uint2 shares = (uint2)round(saturate(float2(answer.hit, answer.open)) * 255.0);
    uint travel = ((answer.travel < 0.0) ? SdfReflectTravelOpen : min(puckHalfCode(answer.travel, SdfReflectTravelBits), (SdfReflectTravelOpen - 1u)));

    return uint2(puckPackSharedExponent(answer.color), (shares.x | (shares.y << 8u) | (travel << 16u) | (answer.moved ? SdfReflectMovedBit : 0u)));
}
SdfReflectAnswer sdfReflectAnswerUnpack(uint2 words) {
    SdfReflectAnswer answer = sdfReflectAnswer(puckUnpackSharedExponent(words.x), (float(words.y & 0xFFu) / 255.0), (float((words.y >> 8u) & 0xFFu) / 255.0));
    uint travel = ((words.y >> 16u) & SdfReflectTravelOpen);

    answer.travel = ((travel == SdfReflectTravelOpen) ? SdfReflectTravelSky : puckHalfDecode(travel, SdfReflectTravelBits));
    answer.moved = ((words.y & SdfReflectMovedBit) != 0u);
    return answer;
}

#endif
