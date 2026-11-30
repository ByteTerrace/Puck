// The reflection pass (SdfWorldPackage.Parts.ViewsReflections), two dispatches the pushed index chooses between, run
// before views in a temporal view (SdfWorldPackage.WithReflections). Step zero prefilters the preceding frame's history
// colour into every level of the reflection colour (frame/sdf-reflection-color.hlsli), a group a 32 by 32 block of it.
// Step one runs one invocation a cell of passGroup.screenReflections render pixels a side, in 8x8 groups. Each cell
// traces one mirror ray this frame, from its representative pixel (sdfViewsReflectionPhase), which turns through the
// cell's pixels frame by frame; views blends each pixel's nearest cells whose representatives lie on its surface
// (sdfViewsScreenReflection). A glossy representative's mirror ray, about its record's normal, is the shared screen-space
// ray (frame/sdf-reflection-march.hlsli, sdfReflectAlong), which the glass shading pass also traces from a pane. Views
// blends the records over the irradiance volume's reflection, which still answers whatever leaves the screen, hides behind
// a nearer face, or belongs to a rough surface.
#define SDF_VIEWS_REFLECTIONS_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-reflections.hlsli"
#include "../frame/sdf-reflection-march.hlsli"

// Step zero's sums of the level-two texels the group's lanes hold and the history pixels each sum counts.
groupshared float4 sdfReflectColorSums[64];
groupshared float sdfReflectColorCounts[64];

// The reflection record of one cell, traced from its representative pixel (passes/sdf-views-reflections.hlsli), and what
// its ray answered (sdfReflectAlong); sdfWorkTexels says whether it traced one.
uint4 sdfReflectTrace(SdfPixel p, out uint outcome) {
    uint4 none = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);

    outcome = SDF_REFLECT_OUTCOME_UNMARCHED;
    if (!sdfDebugComposesFinal(passGroup.debugMode)) {
        return none;
    }

    uint record = worldVisibilityRecord(p.pixel, p.viewIndex);
    SdfVisibility visibility = sdfLoadVisibility(record);

    if (!sdfVisibilityHit(visibility) || (visibility.material >= SDF_SCREEN_MATERIAL)) {
        return none;
    }

    SdfMaterialData material = sdfMaterialLoad(visibility.material);

    if ((material.specular <= 0.0) && (material.metal <= 0.0)) {
        return none;
    }

    uint normalWord = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    float3 normal = sdfVisibilityUnpackNormal(normalWord);
    float3 direction = reflect(p.rayDirection, normal);
    float glossy = sdfReflectGlossy(material.roughness);
    float3 f0 = lerp(material.specular.xxx, material.albedo, material.metal);
    float returned = (glossy * dot(saturate(sdfMaterialEnvironmentBrdf(f0, material.roughness, saturate(dot(normal, -p.rayDirection)))), PuckRec709Luminance));

    if ((returned < SdfReflectLeast) || (dot(direction, normal) <= 0.0)) {
        return none;
    }
    sdfWorkTexels = 1u;

    float4 rows[6];

    sdfCurrentViewRows(rows);

    float3 surface = sdfPixelSurfacePoint(p, visibility.t);
    // The representative's tangent plane, relative to the eye, which a views pixel tests its own surface against. A
    // record whose ray answered nothing leaves the pixels on that surface the volume's reflection.
    float plane = dot((surface - rows[0].xyz), normal);
    SdfReflectAnswer answer = sdfReflectAlong(rows, p.view, p.viewIndex, surface, normal, direction, (p.pixelFootprint * visibility.t),
        material.roughness, glossy, p.farDistance, outcome);

    return sdfViewsReflectionPack(answer, normalWord, plane);
}

// Step zero: each lane takes one texel of level two of the reflection colour, the 4 by 4 history pixels under it, writes
// its four texels of level one and its own, and the group reduces its 8 by 8 texels of level two to the levels above in
// its own memory, each texel the mean of the history pixels inside the extent under it.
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
#error Step zero's group is 8 by 8 texels of level two.
#endif

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
    // The pushed index is uniform over the dispatch, so every lane of a group reaches step zero's barriers.
    if (pushedIndex.index == 0u) {
        // A history of another epoch holds light at another scale; step one reads nothing then (sdfReflectAlong).
        if ((passGroup.historyFrames != 0u) && all(passGroup.viewsRate.zw != 0u)) {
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
    // Every lane reaches the group's count below; only a lane over a cell of the extent traces.
    if (all((id.xy * cellEdge) < dims)) {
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
