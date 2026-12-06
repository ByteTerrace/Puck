// The views pass's shading rate for each 8x8 tile of a binned view, decided before the views filter's phases run: a tile
// that qualifies goes to a quarter bin, whose groups shade one sample a 2x2 cell, four tiles a group
// (sdf-pixel-entry.hlsli), and its filter group searches no edges and filters only those samples
// (sdf-world-views-filter.comp.hlsl).
//
// The decision has two halves. The surface pass, whose 16x16 group holds four whole tiles as it writes their records,
// surveys each tile (sdfViewsRateSurveyBegin, sdfViewsRateSurveyEnd) and writes one word a tile into the rate tiles (sdfViewsRateTiles): whether
// every pixel of the tile shows its anchor's (its first pixel's) identity and material, faces within the probe lookup's
// tolerance of the anchor's normal and lies on its tangent plane within a pixel footprint (SdfViewsRateSurface); and
// whether, besides, the anchor's draw has not moved, its material is no screen and carries no narrow specular lobe that
// could glint as the camera turns, and every pixel reprojects into the preceding resolve's output onto the receiver it
// showed there, which marked its footprint smooth along both axes (SdfViewsRateStill; the resolve's rate bits,
// sdf-resolve.comp.hlsl). The filter's first lane then reads the tile's survey and its eight neighbours' with their
// anchors (sdfViewsRateDecide): a tile qualifies when its own survey holds both and every neighbour shows one surface
// with its identity and material, an anchor normal within SdfViewsRateAnchorFacing of its own and an anchor point on its
// tangent plane. The neighbours hold every pixel within the edge search's reach (SDF_EDGE_REACH), and over the block no
// pixel misses, no identity or material changes and no two neighbours turn as far as a crease, so no edge reaches the
// tile and a quarter tile's record holds no edge, as the search would have written. A tile on the tile grid's border,
// and every tile once a temporal period (staggered across the image), shades at full rate, so new detail can enter a
// smooth history. A view that does not decide this frame qualifies nothing and surveys nothing.
#ifndef PASSES_SDF_VIEWS_RATE_HLSLI
#define PASSES_SDF_VIEWS_RATE_HLSLI
#include "sdf-views-filter.hlsli"
#include "sdf-probe-reuse.hlsli"
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-reprojection.hlsli"

// A survey word's bits.
static const uint SdfViewsRateSurface = 1u;
static const uint SdfViewsRateStill = 2u;
// The least cosine between two neighbouring tiles' anchor normals: with each pixel within SdfViewsProbeFacing (11.5
// degrees) of its own anchor, two neighbouring pixels of the block turn less than the 30 degrees that seed a crease
// (SdfViewsEdgeCreaseCosine).
static const float SdfViewsRateAnchorFacing = 0.9925;

// Whether the view decides its tiles' rate this frame: a temporal view whose quality asks for a coarser rate
// (viewsRate.x, SdfViewsRate.MaxRate) and whose surface pass reads the preceding resolve's history surface (viewsRate.zw,
// its extent, zero where the fragment binds none), with a preceding render to read and no debug view or editor grid.
// It reads only the pass block and the view's mode, so it is uniform across a dispatch, and the surface pass that
// surveys and the filter pass that decides agree on it.
bool sdfViewsRateDecides(int viewMode) {
    return and(and(and((passGroup.viewsRate.x == 2u), all(passGroup.viewsRate.zw != 0u)),
            and((passGroup.temporal != 0u), (passGroup.historyFrames != 0u))),
        and(and((passGroup.previousView[0].w != 0.0), (passGroup.debugMode == 0u)),
            and((passGroup.gridFlags == 0u), worldFinalShadingMode(viewMode))));
}

// The word of a tile's survey in the rate tiles: one word a tile of the render extent, in the row order the shade bins
// count tiles in (sdfShadeTileOf), a view after another.
uint sdfViewsRateTileWord(uint viewIndex, uint tile) {
    return ((viewIndex * sdfShadeTileCount()) + tile);
}

// Whether a hit of `keys` (identity, material) shows one surface with an anchor: the anchor's keys, a normal within
// the probe lookup's facing tolerance and a point on the anchor's tangent plane within its own pixel footprint
// (`footprint`, the view's footprint a unit of distance, times its distance from the eye at `origin`).
bool sdfViewsRateSameSurface(uint2 keys, float3 surfacePoint, float3 normal, uint2 anchorKeys, float3 anchorPoint, float3 anchorNormal,
    float3 origin, float footprint) {
    return (all(keys == anchorKeys) && (dot(normal, anchorNormal) >= SdfViewsProbeFacing)
        && (abs(dot((surfacePoint - anchorPoint), anchorNormal)) <= (footprint * length(surfacePoint - origin))));
}

#if defined(SDF_SURFACE_PASS)
// The survey of each tile the surface pass's group holds: its anchor's identity and material, point and normal, the word
// its anchor's own tests give, and the survey word, which starts as the anchor's and every lane of the tile narrows.
#define SDF_VIEWS_RATE_GROUP_TILES ((SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE) * (SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE))
groupshared uint2 sdfViewsRateAnchorKeys[SDF_VIEWS_RATE_GROUP_TILES];
groupshared float3 sdfViewsRateAnchorPoint[SDF_VIEWS_RATE_GROUP_TILES];
groupshared float3 sdfViewsRateAnchorNormal[SDF_VIEWS_RATE_GROUP_TILES];
groupshared uint sdfViewsRateAnchorWord[SDF_VIEWS_RATE_GROUP_TILES];
groupshared uint sdfViewsRateSurveyWord[SDF_VIEWS_RATE_GROUP_TILES];
// The surface pass's detail row (SdfWorldPassRecorder.SurfaceDetails, `rate-survey`): the tiles surveyed as steps and the
// hit pixels that read the history as texels.
static const uint SdfSurfaceRateDetail = 0u;

// The tile of the surface pass's group that the lane at `local` lies in, and whether the lane is that tile's anchor.
uint sdfViewsRateGroupTile(uint2 local) {
    uint2 tileLocal = (local / SDF_VISIBILITY_GROUP_EDGE);

    return ((tileLocal.y * (SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE)) + tileLocal.x);
}
bool sdfViewsRateGroupAnchor(uint2 local) {
    return all((local % SDF_VISIBILITY_GROUP_EDGE) == 0u);
}

// Whether a hit at `surfacePoint` reprojects into the preceding resolve's output onto the receiver it showed there, of
// identity `identity`, which the resolve marked smooth along both axes. Both history words are read before either is
// tested, so the lane waits on memory once.
bool sdfViewsRateReprojectsSmooth(float3 surfacePoint, uint identity) {
    uint2 extent = passGroup.viewsRate.zw;
    float3 relative = (surfacePoint - passGroup.previousView[0].xyz);
    float2 previous;

    if (!sdfProjectView(passGroup.previousView, relative, previous)) {
        return false;
    }

    float2 outputPixel = (previous * (float2(extent) / passGroup.previousView[4].xy));

    if (any(outputPixel < 0.0) || any(outputPixel >= float2(extent))) {
        return false;
    }

    uint at = ((uint(outputPixel.y) * extent.x) + uint(outputPixel.x));
    uint receiver = historySurface[sdfHistoryWord(at, SdfHistoryReceiverWord, extent)];
    uint shown = historySurface[sdfHistoryWord(at, SdfHistoryIdentityWord, extent)];

    return ((sdfHistoryRateOf(receiver) == 3u) && sdfHistoryReceiverMatches(identity, shown, length(relative), sdfHistoryDistanceOf(receiver)));
}

// Starts the survey of the 8x8 tiles of the surface pass's group, as soon as a lane's record has its identity and
// material (`keys`), point and shading normal, ahead of the group's first barrier, so its memory waits overlap the
// occlusion and shadow work. The anchor's lane writes its tile's anchor and the word its own tests give: one surface where
// it hits, and still where, besides, its resolved draw has not moved and its material is no screen and carries no narrow
// specular lobe. Every lane returns whether its hit reprojects smooth (sdfViewsRateReprojectsSmooth), for
// sdfViewsRateSurveyEnd. It holds no barrier; `decides` (sdfViewsRateDecides) is uniform across the dispatch.
bool sdfViewsRateSurveyBegin(bool decides, uint2 local, bool active, bool hit, uint2 keys, float3 surfacePoint, float3 normal,
    SdfMeshHit resolved) {
    if (!decides || !active) {
        return false;
    }
    if (sdfViewsRateGroupAnchor(local)) {
        uint tile = sdfViewsRateGroupTile(local);
        uint word = 0u;

        if (hit) {
            word = SdfViewsRateSurface;
            if ((keys.y < SDF_SCREEN_MATERIAL) && sdfMeshDrawUnmoved(resolved.record)) {
                SdfMaterialData material = sdfMaterialLoad((int)keys.y);

                word |= (((material.roughness < 0.2) && ((material.specular > 0.0) || (material.metal > 0.0) || (material.coat > 0.0)))
                    ? 0u : SdfViewsRateStill);
            }
        }
        sdfViewsRateAnchorKeys[tile] = keys;
        sdfViewsRateAnchorPoint[tile] = surfacePoint;
        sdfViewsRateAnchorNormal[tile] = normal;
        sdfViewsRateAnchorWord[tile] = word;
        sdfViewsRateSurveyWord[tile] = word;
    }
    return (hit && sdfViewsRateReprojectsSmooth(surfacePoint, keys.x));
}

// Ends the survey and writes each tile's word into the rate tiles: every lane of the tile whose anchor surveyed a surface
// clears both bits where its pixel misses or shows another surface (sdfViewsRateSameSurface) and the still bit where it
// does not reproject smooth (`smooth`, sdfViewsRateSurveyBegin's answer). Every lane of the group calls it after its record
// is stored, with what it gave sdfViewsRateSurveyBegin and whether a barrier of the group has run since (`fenced`, the
// occlusion's or the shadows'), which publishes the anchors; it holds the group's barriers, so it returns at once for a view
// that does not decide, which is uniform across the dispatch.
void sdfViewsRateSurveyEnd(bool decides, bool fenced, uint2 pixel, uint2 local, uint viewIndex, bool active, bool hit, uint2 keys,
    float3 surfacePoint, float3 normal, bool smooth, float3 origin, float footprint) {
    if (!decides) {
        return;
    }
    if (!fenced) {
        GroupMemoryBarrierWithGroupSync();
    }

    uint tile = sdfViewsRateGroupTile(local);
    bool anchor = (active && sdfViewsRateGroupAnchor(local));
    uint cleared = 0u;

    // A lane past the extent shows nothing the filter reads, and its tile's anchor, past it too, wrote nothing.
    if (active) {
        uint survey = sdfViewsRateAnchorWord[tile];

        if (survey != 0u) {
            if (!hit || !sdfViewsRateSameSurface(keys, surfacePoint, normal, sdfViewsRateAnchorKeys[tile], sdfViewsRateAnchorPoint[tile],
                    sdfViewsRateAnchorNormal[tile], origin, footprint)) {
                cleared = (SdfViewsRateSurface | SdfViewsRateStill);
            } else if (((survey & SdfViewsRateStill) != 0u) && !smooth) {
                cleared = SdfViewsRateStill;
            }
        }
    }
    // One group atomic a tile a wave: a wave's lanes may hold any of the group's tiles, so each tile's lanes join their
    // cleared bits among themselves.
    [unroll]
    for (uint each = 0u; (each < SDF_VIEWS_RATE_GROUP_TILES); each++) {
        if (tile == each) {
            uint waveCleared = WaveActiveBitOr(cleared);

            if ((waveCleared != 0u) && WaveIsFirstLane()) {
                InterlockedAnd(sdfViewsRateSurveyWord[each], ~waveCleared);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    if (anchor) {
        sdfViewsRateTilesRW[sdfViewsRateTileWord(viewIndex, sdfShadeTileOf(pixel))] = sdfViewsRateSurveyWord[tile];
    }

    uint surveyed = (anchor ? 1u : 0u);
    uint read = ((active && hit) ? 1u : 0u);

    if (WaveActiveAnyTrue((surveyed | read) != 0u)) {
        puckCountDetail(SdfSurfaceRateDetail, surveyed, read, 0u, 0u, 0u);
    }
}
#endif

#if defined(SDF_VIEWS_FILTER_PASS)
// Whether the tile of `own` decides its rate this frame: the view decides, the frame's plan records the quarter bins
// that shade a rated tile (sdfShadeQuarterRecorded), the tile has a neighbour on every side inside the extent, and this
// is not the tile's turn at full rate. It reads only the pass block and the tile's position, so it is uniform across
// the group, and a tile that does not decide reads nothing for the decision.
bool sdfViewsRateOpens(SdfPixel own) {
    uint2 dims = worldViewDims(own.view);
    uint2 index = (own.pixel / SDF_VISIBILITY_GROUP_EDGE);

    return and(and(sdfViewsRateDecides(own.viewMode), sdfShadeQuarterRecorded()),
        and(and(all(index >= 1u), all(((index + 1u) * SDF_VISIBILITY_GROUP_EDGE) < dims)),
            ((((passGroup.historyFrames + index.x) + (3u * index.y)) % SDF_TEMPORAL_PERIOD) != 0u)));
}

// Whether the tile's own survey qualified it, and whether it qualifies with its neighbours'. The tile's first lane reads
// the nine surveys and the neighbours' anchors and writes both before the barrier that publishes them; every other lane
// reads them after it.
groupshared uint sdfViewsRateVerdict;
static const uint SdfViewsRateOwn = 1u;
static const uint SdfViewsRateQuarter = 2u;

// The tile's decision, which every lane calls with whether the tile opens (sdfViewsRateOpens) before the barrier that
// publishes sdfViewsRateVerdict.
void sdfViewsRateDecide(SdfPixel own, bool opens) {
    if (any((own.pixel % SDF_VISIBILITY_GROUP_EDGE) != 0u)) {
        return;
    }

    uint verdict = 0u;

    if (opens) {
        uint across = sdfShadeTilesAcross();
        uint centre = sdfShadeTileOf(own.pixel);
        uint record = worldVisibilityRecord(own.pixel, own.viewIndex);
        uint2 anchorKeys = uint2(sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord],
            (sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask));
        float3 anchorPoint = (own.rayOrigin + (own.rayDirection * asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord])));
        float3 anchorNormal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);
        bool qualifies = (sdfViewsRateTiles[sdfViewsRateTileWord(own.viewIndex, centre)] == (SdfViewsRateSurface | SdfViewsRateStill));

        verdict = (qualifies ? SdfViewsRateOwn : 0u);

        [loop] for (uint neighbour = 0u; (qualifies && (neighbour < 9u)); neighbour++) {
            if (neighbour == 4u) {
                continue;
            }

            uint2 pixel = ((own.pixel + (uint2((neighbour % 3u), (neighbour / 3u)) * SDF_VISIBILITY_GROUP_EDGE)) - SDF_VISIBILITY_GROUP_EDGE);
            uint at = worldVisibilityRecord(pixel, own.viewIndex);
            uint2 keys = uint2(sdfVisibilityRecordBuffer[at + SdfVisibilityIdentityWord],
                (sdfVisibilityRecordBuffer[at + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask));
            float3 direction = cameraRayDirection(own.view, ((float2(pixel) + 0.5) / float2(worldViewDims(own.view))));
            float3 surfacePoint = (own.rayOrigin + (direction * asfloat(sdfVisibilityRecordBuffer[at + SdfVisibilityTWord])));
            float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[at + SdfVisibilityNormalWord]);

            qualifies = (((sdfViewsRateTiles[sdfViewsRateTileWord(own.viewIndex, sdfShadeTileOf(pixel))] & SdfViewsRateSurface) != 0u)
                && (dot(normal, anchorNormal) >= SdfViewsRateAnchorFacing)
                && sdfViewsRateSameSurface(keys, surfacePoint, normal, anchorKeys, anchorPoint, anchorNormal, own.rayOrigin, own.pixelFootprint));
        }
        verdict |= (qualifies ? SdfViewsRateQuarter : 0u);
    }
    sdfViewsRateVerdict = verdict;
}
#endif
#endif
