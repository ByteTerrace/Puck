// The reflection pass's prefilter (SdfKernel.ViewsReflectionsPrefilter), its first dispatch
// (passes/sdf-views-reflections-stage.hlsli): the preceding frame's history colour into every level of the reflection
// colour (frame/sdf-reflection-color.hlsli), a group a 32 by 32 block of it, which the tracing and answering kernels read
// a mirror ray's hit from.
#define SDF_VIEWS_REFLECTIONS_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-reflections.hlsli"
#include "../frame/sdf-reflection-color.hlsli"

// The sums of the level-two texels the group's lanes hold and the history pixels each sum counts.
groupshared float4 sdfReflectColorSums[64];
groupshared float sdfReflectColorCounts[64];

// Each lane takes one texel of level two of the reflection colour, the 4 by 4 history pixels under it, writes its four
// texels of level one and its own, and the group reduces its 8 by 8 texels of level two to the levels above in its own
// memory, each texel the mean of the history pixels inside the extent under it.
void sdfReflectPrefilter(uint2 group, uint2 lane) {
    uint2 dims = passGroup.viewsRate.zw;
    SdfReflectDepthBases bases = sdfReflectDepthBases(dims);
    uint2 texel = ((group * 8u) + lane);
    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    float count = 0.0;

    [unroll]
    for (uint child = 0u; (child < 4u); child++) {
        uint2 fine = ((texel * 2u) + uint2((child & 1u), (child >> 1u)));
        float4 fineSum = float4(0.0, 0.0, 0.0, 0.0);
        float fineCount = 0.0;

        [unroll]
        for (uint corner = 0u; (corner < 4u); corner++) {
            uint2 pixel = ((fine * 2u) + uint2((corner & 1u), (corner >> 1u)));

            if (all(pixel < dims)) {
                fineSum += sdfReflectionHistory.Load(int3(int2(pixel), 0));
                fineCount += 1.0;
            }
        }
        if (fineCount > 0.0) {
            uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, 1u), dims, 1u, fine);
            uint2 packed = puckPackHalf4(fineSum / fineCount);

            sdfReflectionColorRW[word] = packed.x;
            sdfReflectionColorRW[word + 1u] = packed.y;
        }
        sum += fineSum;
        count += fineCount;
    }
    if (count > 0.0) {
        uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, 2u), dims, 2u, texel);
        uint2 packed = puckPackHalf4(sum / count);

        sdfReflectionColorRW[word] = packed.x;
        sdfReflectionColorRW[word + 1u] = packed.y;
    }
    sdfReflectColorSums[(lane.y * 8u) + lane.x] = sum;
    sdfReflectColorCounts[(lane.y * 8u) + lane.x] = count;

    // Levels three and up: at each, the lanes on the level's grid take the sums of their block's four texels of the level
    // below, which the lanes beside them hold.
    [unroll]
    for (uint level = 3u; (level <= SDF_REFLECTION_COLOR_LEVELS); level++) {
        uint span = (1u << (level - 3u));
        bool leads = all((lane & ((span << 1u) - 1u)) == 0u);
        uint at = ((lane.y * 8u) + lane.x);

        GroupMemoryBarrierWithGroupSync();
        if (leads) {
            sum = (((sum + sdfReflectColorSums[at + span]) + sdfReflectColorSums[at + (span * 8u)]) + sdfReflectColorSums[at + (span * 9u)]);
            count = (((count + sdfReflectColorCounts[at + span]) + sdfReflectColorCounts[at + (span * 8u)]) + sdfReflectColorCounts[at + (span * 9u)]);
        }
        GroupMemoryBarrierWithGroupSync();
        if (leads) {
            sdfReflectColorSums[at] = sum;
            sdfReflectColorCounts[at] = count;
            if (count > 0.0) {
                uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, level), dims, level, (texel >> (level - 2u)));
                uint2 packed = puckPackHalf4(sum / count);

                sdfReflectionColorRW[word] = packed.x;
                sdfReflectionColorRW[word + 1u] = packed.y;
            }
        }
    }
}

#if SDF_VISIBILITY_GROUP_EDGE != 8
#error The prefilter's group is 8 by 8 texels of level two.
#endif

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
    // A history of another epoch holds light at another scale, which the tracing step reads nothing of (sdfReflectAlong),
    // and a view whose tile survey listed no tile reads none, unless its glass panes trace mirror rays through the levels
    // (a nonzero pushed index, SdfWorldPassRecorder.RecordCompute). The condition reads the pass block, the pushed index and
    // one word every lane reads alike, so every lane of a group reaches the barriers or none does.
    bool read = or((pushedIndex.index != 0u), (sdfReflectionTilesRW[sdfReflectTilesHeaderWord(worldViewOf(0u))] != 0u));

    if (and(and((passGroup.historyFrames != 0u), all(passGroup.viewsRate.zw != 0u)), read)) {
        sdfReflectPrefilter(group.xy, lane.xy);
    }
}
