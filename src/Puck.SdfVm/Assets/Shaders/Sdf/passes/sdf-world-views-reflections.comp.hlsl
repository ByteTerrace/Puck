// The reflection pass's tracing kernel (SdfKernel.ViewsReflections), two steps the pushed index chooses between
// (passes/sdf-views-reflections-stage.hlsli). The prefilter step, the pass's second dispatch, writes the preceding frame's
// history colour into every level of the reflection colour (frame/sdf-reflection-color.hlsli), a group a 32 by 32 block
// of it. The tracing step, its third, runs one invocation a cell of passGroup.screenReflections render pixels a side, in
// 8x8 groups. Each cell traces one mirror ray this frame, from its representative pixel (sdfViewsReflectionPhase), which
// turns through the cell's pixels frame by frame. A glossy representative's mirror ray, about its record's normal, is the
// shared screen-space ray (frame/sdf-reflection-march.hlsli, sdfReflectAlong), which the glass shading pass also traces
// from a pane. The answering kernel answers each pixel from the records it writes. The prefilter shares this pipeline
// rather than holding one of its own: run at its own register count its history loads read slower on RADV, not faster.
#include "sdf-views-reflections-stage.hlsli"

// The pushed index of each step, SdfWorldPassRecorder.RecordCompute's on the host: the tracing step, then the prefilter for
// a view whose tile survey must list a tile before anything reads the levels, then the prefilter for a view whose glass
// panes read them whatever the survey lists.
static const uint SdfReflectTraceStep = 0u;
static const uint SdfReflectPrefilterListedStep = 1u;
static const uint SdfReflectPrefilterAlwaysStep = 2u;

// The prefilter's sums of the level-two texels the group's lanes hold and the history pixels each sum counts.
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

// The reflection record of one cell, traced from its representative pixel (passes/sdf-views-reflections.hlsli), and what
// its ray answered (sdfReflectAlong); sdfWorkTexels says whether it traced one.
uint4 sdfReflectTrace(SdfPixel p, out uint outcome) {
    SdfReflectSurface surface;

    outcome = SDF_REFLECT_OUTCOME_UNMARCHED;
    if (!sdfReflectSurfaceAt(p, surface)) {
        return uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
    }
    sdfWorkTexels = 1u;

    float4 rows[6];

    sdfCurrentViewRows(rows);

    float3 surfacePoint = sdfPixelSurfacePoint(p, surface.visibility.t);
    // The representative's tangent plane, relative to the eye, which a pixel tests its own surface against. A record
    // whose ray answered nothing leaves the pixels on that surface the volume's reflection.
    float plane = dot((surfacePoint - rows[0].xyz), surface.normal);
    SdfReflectAnswer answer = sdfReflectAlong(rows, p.view, p.viewIndex, surfacePoint, surface.normal, surface.direction,
        (p.pixelFootprint * surface.visibility.t), surface.roughness, surface.glossy, p.farDistance, outcome);

    return sdfViewsReflectionPack(answer, surface.normalWord, plane);
}

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
    // The pushed index is uniform over the dispatch, so every lane of a group reaches the prefilter's barriers or none does.
    if (pushedIndex.index != SdfReflectTraceStep) {
        // A history of another epoch holds light at another scale, which the tracing step reads nothing of
        // (sdfReflectAlong), and a view whose tile survey listed no tile reads none unless its glass reads the levels. The
        // condition reads the pass block, the pushed index and one word every lane reads alike.
        bool read = or((pushedIndex.index == SdfReflectPrefilterAlwaysStep), (sdfReflectionTilesRW[sdfReflectTilesHeaderWord(worldViewOf(0u))] != 0u));

        if (and(and((passGroup.historyFrames != 0u), all(passGroup.viewsRate.zw != 0u)), read)) {
            sdfReflectPrefilter(group.xy, lane.xy);
        }
        return;
    }

    uint viewIndex = worldViewOf(id.z);
    uint cellEdge = max(passGroup.screenReflections, 1u);
    uint2 dims = passGroup.imageExtent;

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }
    // Every lane reaches the group's count below; only a lane over a cell of a tile listed for tracing traces. Every
    // cell of a tile the extent cuts short traces its representative clamped into the extent, as the answering kernel
    // weighs it (sdfViewsReflectionWeigh); the tile survey wrote every cell an answered pixel reads of any other tile.
    uint tile = sdfShadeTileOf(id.xy * cellEdge);

    if (all(id.xy < sdfViewsReflectionCells(cellEdge)) && ((sdfReflectionTilesRW[sdfReflectTileWord(viewIndex, tile)] & SdfReflectTileTraced) != 0u)) {
        // The cell's representative this frame, or its last pixel along an axis the extent cuts short.
        uint2 pixel = min(((id.xy * cellEdge) + sdfViewsReflectionPhase(passGroup.historyFrames, cellEdge)), (dims - 1u));
        uint outcome;

        sdfViewsReflectionsRW[sdfViewsReflectionCell(id.xy, viewIndex, cellEdge)] = sdfReflectTrace(sdfPixelAt(worldView(), pixel, viewIndex), outcome);
        // A cell whose mirror ray it marched counts as a texel, and each read of the pyramid as a step, in the detail row
        // of what the ray answered (SdfWorldPackage.ReflectionOutcomes), which the ledger sums into the pass's row.
        if (sdfWorkTexels != 0u) {
            puckCountDetail(outcome, sdfWorkSteps, sdfWorkTexels, 0u, 0u, 0u);
            sdfWorkSteps = 0u;
            sdfWorkTexels = 0u;
        }
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShading(0u, sdfWorkEnvironmentLookups);
}
