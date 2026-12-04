// The views pass's shading rate, which a binned view's filter pass decides for each 8x8 tile in the tile's own group
// (sdf-world-views-filter.comp.hlsl) and carries to views as the tile's bin (sdf-views-filter.hlsli): a tile that
// qualifies goes to a quarter bin, whose groups shade one sample a 2x2 cell, four tiles a group (sdf-pixel-entry.hlsli).
// Every lane tests its own pixel and a share of the ring of pixels about the tile, in parallel, so the decision costs the
// filter's group a few loads a lane rather than a serial walk of the tile.
//
// A tile qualifies when the image there holds still: every pixel of the tile and of the ring one pixel about it shows the
// anchor's (the tile's first pixel's) identity and material, faces within the probe lookup's tolerance of the anchor's
// normal and lies on its tangent plane within a pixel footprint; the anchor's draw has not moved, its material is no screen
// and carries no narrow specular lobe that could glint as the camera turns; in a view that searches edges no pixel of the
// tile has an edge within the search's reach, since a line drawn from one varies across the tile; and every pixel of the
// tile reprojects into the preceding resolve's output onto the receiver it showed there, which marked its footprint
// smooth along both axes (the resolve's rate bits, sdf-resolve.comp.hlsl). A tile on the extent's border, and every tile
// once a temporal period (staggered across the image), shades at full rate, so new detail can enter a smooth history.
#ifndef PASSES_SDF_VIEWS_RATE_HLSLI
#define PASSES_SDF_VIEWS_RATE_HLSLI
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-reprojection.hlsli"

// Whether the tile still qualifies: one until a lane's pixel or ring entry rules it out. The tile's first lane sets it
// before the group's first barrier and reads it after the last.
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

// Whether `pixel` shows one surface with the anchor: its identity and material, a normal within the probe lookup's
// facing tolerance and a point on the anchor's tangent plane within its footprint. Returns its pixel and surface sample
// for the caller's reprojection.
bool sdfViewsRateSameSurface(ViewportData view, uint viewIndex, uint2 pixel, SdfVisibility anchor, float3 anchorNormal, float3 anchorTravel,
    out SdfPixel p, out float3 rayTravel) {
    uint record = worldVisibilityRecord(pixel, viewIndex);
    SdfVisibility visibility = sdfLoadVisibility(record);

    p = sdfPixelAt(view, pixel, viewIndex);
    rayTravel = float3(0.0, 0.0, 0.0);
    if ((visibility.identity != anchor.identity) || (visibility.material != anchor.material)) {
        return false;
    }

    SdfSurfaceSample s = sdfLoadSurfaceSample(record);

    rayTravel = (p.rayDirection * s.t);
    return ((dot(s.normal, anchorNormal) >= SdfViewsProbeFacing) && (abs(dot((rayTravel - anchorTravel), anchorNormal)) <= (p.pixelFootprint * s.t)));
}

// Narrows the tile's qualification by this lane's pixel and its share of the tile's ring. Every lane of the filter's
// group calls it once, after the filter's phases and before the group barrier that precedes the tile's light lists,
// which orders every lane's narrowing before the tile's first lane reads sdfViewsRateQualifies. `edges` is the pixel's
// edge word where the view searches edges (sdfViewsSearchEdges), SdfViewsEdgesNone otherwise.
void sdfViewsRateNarrow(SdfPixel own, bool decides, uint edges) {
    if (!decides) {
        return;
    }

    ViewportData view = own.view;
    uint viewIndex = own.viewIndex;
    uint2 dims = worldViewDims(view);
    uint2 tile = (own.pixel & ~(SDF_VISIBILITY_GROUP_EDGE - 1u));
    uint2 index = (tile / SDF_VISIBILITY_GROUP_EDGE);
    // A tile with its ring past the extent, and the tile's turn at full rate, never qualify: every lane rules the same.
    if (any(tile < 1u) || any((tile + (SDF_VISIBILITY_GROUP_EDGE + 1u)) > dims)
        || ((((passGroup.historyFrames + index.x) + (3u * index.y)) % SDF_TEMPORAL_PERIOD) == 0u)) {
        if (all(own.pixel == tile)) {
            sdfViewsRateQualifies = 0u;
        }
        return;
    }

    uint first = worldVisibilityRecord(tile, viewIndex);
    SdfVisibility anchor = sdfLoadVisibility(first);
    bool qualifies = (sdfVisibilityHit(anchor) && (anchor.material < SDF_SCREEN_MATERIAL));

    // The anchor's draw and material, read by the anchor's own lane alone.
    if (qualifies && all(own.pixel == tile)) {
        SdfMeshHit mesh;

        qualifies = (sdfMeshResolveHit(sdfVisibilitySource(anchor.identity), sdfVisibilityRecordBuffer[first + SdfVisibilityTriangleWord], mesh)
            && sdfMeshDrawUnmoved(mesh.record));
        if (qualifies) {
            SdfMaterialData material = sdfMaterialLoad(anchor.material);

            qualifies = !((material.roughness < 0.2) && ((material.specular > 0.0) || (material.metal > 0.0) || (material.coat > 0.0)));
        }
    }
    // A line drawn from an edge within the search's reach varies across the tile: each distance field of the word must
    // read far (sdfViewsEdgesPack).
    qualifies = (qualifies && ((edges & 0xFFFFFu) == 0xFFFFFu));

    float3 anchorNormal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[first + SdfVisibilityNormalWord]);
    float3 anchorTravel = (sdfPixelAt(view, tile, viewIndex).rayDirection * anchor.t);
    SdfPixel p;
    float3 rayTravel;

    // The lane's own pixel: one surface with the anchor, and onto the receiver the preceding resolve showed, which marked
    // its footprint smooth along both axes.
    if (qualifies) {
        qualifies = sdfViewsRateSameSurface(view, viewIndex, own.pixel, anchor, anchorNormal, anchorTravel, p, rayTravel);
    }
    if (qualifies) {
        uint2 extent = passGroup.viewsRate.zw;
        float3 relative = ((p.rayOrigin + rayTravel) - passGroup.previousView[0].xyz);
        float2 previous;

        qualifies = sdfProjectView(passGroup.previousView, relative, previous);
        if (qualifies) {
            float2 outputPixel = (previous * (float2(extent) / passGroup.previousView[4].xy));

            qualifies = (all(outputPixel >= 0.0) && all(outputPixel < float2(extent)));
            if (qualifies) {
                uint at = ((uint(outputPixel.y) * extent.x) + uint(outputPixel.x));
                uint receiver = historySurface[sdfHistoryWord(at, SdfHistoryReceiverWord, extent)];

                qualifies = ((sdfHistoryRateOf(receiver) == 3u) && sdfHistoryReceiverMatches(anchor.identity,
                    historySurface[sdfHistoryWord(at, SdfHistoryIdentityWord, extent)], length(relative), sdfHistoryDistanceOf(receiver)));
            }
        }
    }

    // The lane's share of the ring one pixel about the tile, a square of (edge + 2) squared entries less the tile's own.
    const uint ringEdge = (SDF_VISIBILITY_GROUP_EDGE + 2u);
    uint lane = (((own.pixel.y % SDF_VISIBILITY_GROUP_EDGE) * SDF_VISIBILITY_GROUP_EDGE) + (own.pixel.x % SDF_VISIBILITY_GROUP_EDGE));

    [loop] for (uint entry = lane; (qualifies && (entry < (ringEdge * ringEdge))); entry += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        uint2 at = uint2((entry % ringEdge), (entry / ringEdge));

        if (all(at >= 1u) && all(at <= SDF_VISIBILITY_GROUP_EDGE)) {
            continue;
        }
        qualifies = sdfViewsRateSameSurface(view, viewIndex, ((tile + at) - 1u), anchor, anchorNormal, anchorTravel, p, rayTravel);
    }
    if (!qualifies) {
        sdfViewsRateQualifies = 0u;
    }
}
#endif
