// The views pass's shading rate, which a binned view's filter pass decides for each 8x8 tile in the tile's own group
// (sdf-world-views-filter.comp.hlsl) and carries to views as the tile's bin (sdf-views-filter.hlsli): a tile that
// qualifies goes to a quarter bin, whose groups shade one sample a 2x2 cell, four tiles a group (sdf-pixel-entry.hlsli).
// The decision reads the filter's window, which holds the tile and the ring one pixel about it in group memory
// (sdfViewsFilterLoad), so every lane tests its own pixel and a share of the ring there in parallel, and only the
// anchor's draw and the lane's own reprojection are read from memory.
//
// A tile qualifies when the image there holds still: every pixel of the tile and of the ring one pixel about it shows the
// anchor's (the tile's first pixel's) identity and material, faces within the probe lookup's tolerance of the anchor's
// normal and lies on its tangent plane within a pixel footprint; the anchor's draw has not moved, its material is no screen
// and carries no narrow specular lobe that could glint as the camera turns; in a view that searches edges no pixel of the
// tile has an edge within the search's reach, since a line drawn from one varies across the tile; and every pixel of the
// tile reprojects into the preceding resolve's output onto the receiver it showed there, which marked its footprint
// smooth along both axes (the resolve's rate bits, sdf-resolve.comp.hlsl). A tile on the extent's border, and every tile
// once a temporal period (staggered across the image), shades at full rate, so new detail can enter a smooth history. A
// tile of a view that does not decide this frame qualifies nothing.
#ifndef PASSES_SDF_VIEWS_RATE_HLSLI
#define PASSES_SDF_VIEWS_RATE_HLSLI
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-reprojection.hlsli"

// Whether the tile still qualifies. The tile's first lane writes the anchor's verdict before the group's first barrier
// (sdfViewsRateOpen); a lane's pixel or ring entry that rules the tile out clears it after the window's barrier
// (sdfViewsRateNarrow), and the first lane reads it after the barrier that frees the window.
groupshared uint sdfViewsRateQualifies;

// Whether the view decides its tiles' rate this frame: a temporal view whose quality asks for a coarser rate
// (viewsRate.x, SdfViewsRate.MaxRate) and whose filter pass reads the preceding resolve's history surface (viewsRate.zw,
// its extent, zero where the fragment binds none), with a preceding render to read and no debug view or editor grid.
// It reads only the pass block and the view's mode, so it is uniform across the dispatch.
bool sdfViewsRateDecides(int viewMode) {
    return ((passGroup.viewsRate.x == 2u) && all(passGroup.viewsRate.zw != 0u) && (passGroup.temporal != 0u)
        && (passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0) && (passGroup.debugMode == 0u)
        && (passGroup.gridFlags == 0u) && worldFinalShadingMode(viewMode));
}

// Whether the tile of `own` decides its rate this frame: the view decides, the tile and its ring lie inside the extent,
// and this is not the tile's turn at full rate. It reads only the pass block and the tile's position, so it is uniform
// across the group, and a tile that does not decide loads nothing for the decision.
bool sdfViewsRateOpens(SdfPixel own) {
    if (!sdfViewsRateDecides(own.viewMode)) {
        return false;
    }

    uint2 dims = worldViewDims(own.view);
    uint2 tile = (own.pixel & ~(SDF_VISIBILITY_GROUP_EDGE - 1u));
    uint2 index = (tile / SDF_VISIBILITY_GROUP_EDGE);

    return (all(tile >= 1u) && all((tile + (SDF_VISIBILITY_GROUP_EDGE + 1u)) <= dims)
        && ((((passGroup.historyFrames + index.x) + (3u * index.y)) % SDF_TEMPORAL_PERIOD) != 0u));
}

// The anchor's verdict: the tile's first lane, whose pixel the anchor is, tests that it is a hit of no screen material
// whose draw has not moved and whose material carries no narrow lobe, and writes the tile's qualification. Every lane
// calls it before the group's first barrier, which publishes the verdict, so a tile the anchor rules out costs the other
// lanes nothing more. Returns, for the first lane, whether the anchor held the tile open.
bool sdfViewsRateOpen(SdfPixel own, bool opens) {
    if (any((own.pixel % SDF_VISIBILITY_GROUP_EDGE) != 0u)) {
        return false;
    }

    bool qualifies = opens;

    if (qualifies) {
        uint record = worldVisibilityRecord(own.pixel, own.viewIndex);
        SdfVisibility anchor = sdfLoadVisibility(record);
        SdfMeshHit mesh;

        qualifies = (sdfVisibilityHit(anchor) && (anchor.material < SDF_SCREEN_MATERIAL)
            && sdfMeshResolveHit(sdfVisibilitySource(anchor.identity), sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord], mesh)
            && sdfMeshDrawUnmoved(mesh.record));
        if (qualifies) {
            SdfMaterialData material = sdfMaterialLoad(anchor.material);

            qualifies = !((material.roughness < 0.2) && ((material.specular > 0.0) || (material.metal > 0.0) || (material.coat > 0.0)));
        }
    }
    sdfViewsRateQualifies = (qualifies ? 1u : 0u);
    return qualifies;
}

// Whether window entry `entry` shows one surface with the anchor: its identity and material, a normal within the probe
// lookup's facing tolerance and a point on the anchor's tangent plane within its own pixel footprint (`footprint`, the
// view's footprint a unit of distance, times its distance from the eye at `origin`).
bool sdfViewsRateSameSurface(uint entry, uint2 anchorKeys, float3 anchorPoint, float3 anchorNormal, float3 origin, float footprint) {
    if (any(sdfViewsFilterKeys(entry) != anchorKeys)) {
        return false;
    }

    float3 surfacePoint = sdfViewsFilterPoint(entry);

    return ((dot(sdfViewsFilterFace(entry), anchorNormal) >= SdfViewsProbeFacing)
        && (abs(dot((surfacePoint - anchorPoint), anchorNormal)) <= (footprint * length(surfacePoint - origin))));
}

// Narrows the tile's qualification by this lane's pixel and its share of the tile's ring, from the filter's window. Every
// lane of the filter's group calls it after the window's barrier (sdfViewsFilterLoad) and before the barrier that frees
// the window, which orders every lane's narrowing before the tile's first lane reads sdfViewsRateQualifies. `edges` is
// the pixel's edge word where the view searches edges (sdfViewsSearchEdges), SdfViewsEdgesNone otherwise, and
// `surfacePoint` the point its own ray reached.
void sdfViewsRateNarrow(SdfPixel own, bool opens, uint edges, float3 surfacePoint) {
    // The anchor's verdict, which the window's barrier published: a tile it ruled out reads nothing more.
    if (!opens || (sdfViewsRateQualifies == 0u)) {
        return;
    }

    // The window starts two pixels before the tile, so the tile's first pixel is entry (2, 2) and the ring is the square
    // from (1, 1) to (edge + 2, edge + 2) less the tile.
    uint2 lane = (own.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint anchorEntry = sdfViewsFilterEntry(uint2(2u, 2u));
    uint2 anchorKeys = sdfViewsFilterKeys(anchorEntry);
    float3 anchorPoint = sdfViewsFilterPoint(anchorEntry);
    float3 anchorNormal = sdfViewsFilterFace(anchorEntry);
    // A line drawn from an edge within the search's reach varies across the tile: each distance field of the word must
    // read far (sdfViewsEdgesPack).
    bool qualifies = (((edges & 0xFFFFFu) == 0xFFFFFu)
        && sdfViewsRateSameSurface(sdfViewsFilterEntry(lane + 2u), anchorKeys, anchorPoint, anchorNormal, own.rayOrigin, own.pixelFootprint));

    // The lane's own pixel reprojects onto the receiver the preceding resolve showed, which marked its footprint smooth
    // along both axes.
    if (qualifies) {
        uint2 extent = passGroup.viewsRate.zw;
        float3 relative = (surfacePoint - passGroup.previousView[0].xyz);
        float2 previous;

        qualifies = sdfProjectView(passGroup.previousView, relative, previous);
        if (qualifies) {
            float2 outputPixel = (previous * (float2(extent) / passGroup.previousView[4].xy));

            qualifies = (all(outputPixel >= 0.0) && all(outputPixel < float2(extent)));
            if (qualifies) {
                uint at = ((uint(outputPixel.y) * extent.x) + uint(outputPixel.x));
                uint receiver = historySurface[sdfHistoryWord(at, SdfHistoryReceiverWord, extent)];

                qualifies = ((sdfHistoryRateOf(receiver) == 3u) && sdfHistoryReceiverMatches(anchorKeys.x,
                    historySurface[sdfHistoryWord(at, SdfHistoryIdentityWord, extent)], length(relative), sdfHistoryDistanceOf(receiver)));
            }
        }
    }

    // The lane's share of the ring, a square of (edge + 2) squared entries less the tile's own.
    const uint ringEdge = (SDF_VISIBILITY_GROUP_EDGE + 2u);
    uint first = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);

    [loop] for (uint entry = first; (qualifies && (entry < (ringEdge * ringEdge))); entry += SDF_VIEWS_TILE_LANES) {
        uint2 at = uint2((entry % ringEdge), (entry / ringEdge));

        if (all(at >= 1u) && all(at <= SDF_VISIBILITY_GROUP_EDGE)) {
            continue;
        }
        qualifies = sdfViewsRateSameSurface(sdfViewsFilterEntry(at + 1u), anchorKeys, anchorPoint, anchorNormal, own.rayOrigin, own.pixelFootprint);
    }
    if (!qualifies) {
        sdfViewsRateQualifies = 0u;
    }
}
#endif
