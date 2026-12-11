// The reflection pass's tracing kernel (SdfKernel.ViewsReflections), its second dispatch, once the prefilter has written
// the reflection colour (passes/sdf-views-reflections-stage.hlsli): one invocation a cell of passGroup.screenReflections
// render pixels a side, in 8x8 groups. Each cell traces one mirror ray this frame, from its representative pixel
// (sdfViewsReflectionPhase), which turns through the cell's pixels frame by frame. A glossy representative's mirror ray,
// about its record's normal, is the shared screen-space ray (frame/sdf-reflection-march.hlsli, sdfReflectAlong), which
// the glass shading pass also traces from a pane. The answering kernel answers each pixel from the records it writes.
#include "sdf-views-reflections-stage.hlsli"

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
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint viewIndex = worldViewOf(id.z);
    uint cellEdge = max(passGroup.screenReflections, 1u);
    uint2 dims = passGroup.imageExtent;

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }
    // Every lane reaches the group's count below; only a lane over a cell of a listed tile traces. Every cell of a tile
    // the extent cuts short traces its representative clamped into the extent, as the answering kernel weighs it
    // (sdfViewsReflectionWeigh); the tile survey wrote every cell of an unlisted tile.
    uint tile = sdfShadeTileOf(id.xy * cellEdge);

    if (all(id.xy < sdfViewsReflectionCells(cellEdge)) && (sdfReflectionTilesRW[sdfReflectTileWord(viewIndex, tile)] != 0u)) {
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
