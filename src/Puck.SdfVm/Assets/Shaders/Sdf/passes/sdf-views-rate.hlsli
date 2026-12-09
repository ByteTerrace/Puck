// The views pass's shading rate for each 8x8 tile of a binned view, decided before the views filter's phases run: a tile
// that qualifies goes to a quarter bin, whose groups shade one sample a 2x2 cell, four tiles a group
// (sdf-pixel-entry.hlsli), and its filter group searches no edges and filters only those samples
// (sdf-world-views-filter.comp.hlsl).
//
// The decision has two halves. The surface pass, whose 16x16 group holds four whole tiles as it writes their records,
// surveys each tile (sdfViewsRateSurveyBegin, sdfViewsRateSurveyEnd) and writes one word a tile into the rate tiles
// (sdfViewsRateTiles, whose bits frame/sdf-view-tiles.hlsli defines): whether every pixel of the tile shows one surface
// (SdfViewsRateSurface); whether, besides, the tile holds still (SdfViewsRateStill), its anchor's material carrying no
// narrow specular lobe that could glint as the camera turns and every pixel reprojecting into the preceding resolve's
// output onto the receiver it showed there, which marked its footprint smooth along both axes (the resolve's rate bits,
// sdf-resolve.comp.hlsl); and whether the anchor's draw has not moved (SdfViewsRateUnmoved), which the resolve reads
// in place of each sample's draw. The filter's first lane then reads the tile's survey and its eight neighbours' with their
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

// The least cosine between two neighbouring tiles' anchor normals: with each pixel within SdfViewsProbeFacing (11.5
// degrees) of its own anchor, two neighbouring pixels of the block turn less than the 30 degrees that seed a crease
// (SdfViewsEdgeCreaseCosine).
static const float SdfViewsRateAnchorFacing = 0.990;

// Whether a hit of `keys` (identity, material) shows one surface with an anchor: the anchor's keys, a normal within
// the probe lookup's facing tolerance and a point on the anchor's tangent plane within `planeFactor` pixel footprints
// (`footprint`, the view's footprint a unit of distance, times its distance from the eye at `origin`).
bool sdfViewsRateSameSurface(uint2 keys, float3 surfacePoint, float3 normal, uint2 anchorKeys, float3 anchorPoint, float3 anchorNormal,
    float3 origin, float footprint, float planeFactor = 2.0) {
    return (all(keys == anchorKeys) && (dot(normal, anchorNormal) >= SdfViewsProbeFacing)
        && (abs(dot((surfacePoint - anchorPoint), anchorNormal)) <= ((planeFactor * footprint) * length(surfacePoint - origin))));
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
// it hits, unmoved where, besides, its resolved draw has not moved, and still where the unmoved draw's material is no
// screen and carries no narrow specular lobe. Every lane returns whether its hit reprojects smooth (sdfViewsRateReprojectsSmooth), for
// sdfViewsRateSurveyEnd. It holds no barrier; `decides` (sdfViewsRateDecides) is uniform across the dispatch.
bool sdfViewsRateSurveyBegin(bool decides, bool cameraStill, uint2 local, bool active, bool hit, uint2 keys, float3 surfacePoint, float3 normal,
    SdfMeshHit resolved) {
    if (!decides || !active) {
        return false;
    }
    if (sdfViewsRateGroupAnchor(local)) {
        uint tile = sdfViewsRateGroupTile(local);
        uint word = 0u;

        if (hit) {
            word = SdfViewsRateSurface;
            if (sdfMeshDrawUnmoved(resolved.record)) {
                word |= SdfViewsRateUnmoved;
                if (keys.y < SDF_SCREEN_MATERIAL) {
                    if (cameraStill) {
                        // With a stationary camera, narrow specular lobes cannot glint from turning; resolve's own
                        // smoothness bits (historyRate == 3) still keep sharp reflections and highlights at full rate.
                        word |= (SdfViewsRateStill | SdfViewsRateNoGlint);
                    } else {
                        SdfMaterialData material = sdfMaterialLoad((int)keys.y);

                        // The lobe the material's program can narrow to, which views writes after this survey.
                        sdfMaterialEnvelope((int)keys.y, material);
                        word |= (((material.roughness < 0.2) && ((material.specular > 0.0) || (material.metal > 0.0) || (material.coat > 0.0)))
                            ? 0u : (SdfViewsRateStill | SdfViewsRateNoGlint));
                    }
                }
            }
        }
        sdfViewsRateAnchorKeys[tile] = keys;
        sdfViewsRateAnchorPoint[tile] = surfacePoint;
        sdfViewsRateAnchorNormal[tile] = normal;
        sdfViewsRateAnchorWord[tile] = word;
        sdfViewsRateSurveyWord[tile] = word;
    }
    return false;
}

// Ends the survey and writes each tile's word into the rate tiles: every lane of the tile whose anchor surveyed a surface
// clears every bit where its pixel misses or shows another surface (sdfViewsRateSameSurface) and the still bit where it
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
    uint surfaceCleared = 0u;
    uint read = 0u;

    // Phase 1: check tile-wide surface continuity first so any tile with a silhouette, crease, or material edge clears
    // its survey word before reading full-resolution planar historySurface buffers.
    if (active) {
        uint survey = sdfViewsRateAnchorWord[tile];

        if ((survey != 0u) && (!hit || !sdfViewsRateSameSurface(keys, surfacePoint, normal, sdfViewsRateAnchorKeys[tile], sdfViewsRateAnchorPoint[tile],
                sdfViewsRateAnchorNormal[tile], origin, footprint))) {
            surfaceCleared = (SdfViewsRateSurface | SdfViewsRateStill | SdfViewsRateUnmoved | SdfViewsRateNoGlint);
        }
    }
    [unroll]
    for (uint each = 0u; (each < SDF_VIEWS_RATE_GROUP_TILES); each++) {
        if (tile == each) {
            uint waveCleared = WaveActiveBitOr(surfaceCleared);

            if ((waveCleared != 0u) && WaveIsFirstLane()) {
                InterlockedAnd(sdfViewsRateSurveyWord[each], ~waveCleared);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // Phase 2: only whole single-surface unmoved non-glossy tiles query historySurface smoothness.
    uint stillCleared = 0u;
    if (active && ((sdfViewsRateSurveyWord[tile] & SdfViewsRateStill) != 0u)) {
        read = 1u;
        if (!sdfViewsRateReprojectsSmooth(surfacePoint, keys.x)) {
            stillCleared = SdfViewsRateStill;
        }
    }
    [unroll]
    for (uint each2 = 0u; (each2 < SDF_VIEWS_RATE_GROUP_TILES); each2++) {
        if (tile == each2) {
            uint waveCleared = WaveActiveBitOr(stillCleared);

            if ((waveCleared != 0u) && WaveIsFirstLane()) {
                InterlockedAnd(sdfViewsRateSurveyWord[each2], ~waveCleared);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    if (anchor) {
        sdfViewsRateTilesRW[sdfViewsRateTileWord(viewIndex, sdfShadeTileOf(pixel))] = sdfViewsRateSurveyWord[tile];
    }

    uint surveyed = (anchor ? 1u : 0u);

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

// The tile's decision, loading the centre tile and its eight neighbours in parallel across lanes 0..8 of wave 0
// when subgroup width holds all nine, avoiding nine serialized global-memory rounds on lane 0.
void sdfViewsRateDecide(SdfPixel own, bool opens) {
    uint2 lane = (own.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint localIdx = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);

    if (!opens) {
        if (localIdx == 0u) { sdfViewsRateVerdict = 0u; }
        return;
    }

    uint2 tileOrigin = (own.pixel - lane);
    if (WaveGetLaneCount() >= 9u) {
        if (localIdx < 9u) {
            // Map lane 0 to the centre tile (grid index 4) so WaveReadLaneFirst broadcasts it via
            // GroupNonUniformBallot instead of GroupNonUniformShuffle (SPIR-V capability 65).
            uint gridIdx = ((localIdx == 0u) ? 4u : ((localIdx <= 4u) ? (localIdx - 1u) : localIdx));
            uint2 pixel = ((tileOrigin + (uint2((gridIdx % 3u), (gridIdx / 3u)) * SDF_VISIBILITY_GROUP_EDGE)) - SDF_VISIBILITY_GROUP_EDGE);
            uint survey = sdfViewsRateTiles[sdfViewsRateTileWord(own.viewIndex, sdfShadeTileOf(pixel))];
            bool ownOk = ((WaveReadLaneFirst(survey) & (SdfViewsRateSurface | SdfViewsRateStill)) == (SdfViewsRateSurface | SdfViewsRateStill));
            bool ok = ownOk && ((survey & SdfViewsRateSurface) != 0u);

            if (WaveActiveAllTrue(ok)) {
                uint at = worldVisibilityRecord(pixel, own.viewIndex);
                uint2 keys = uint2(sdfVisibilityRecordBuffer[at + SdfVisibilityIdentityWord],
                    (sdfVisibilityRecordBuffer[at + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask));
                float3 direction = cameraRayDirection(own.view, ((float2(pixel) + 0.5) / float2(worldViewDims(own.view))));
                float3 surfacePoint = (own.rayOrigin + (direction * asfloat(sdfVisibilityRecordBuffer[at + SdfVisibilityTWord])));
                float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[at + SdfVisibilityNormalWord]);
                uint2 anchorKeys = uint2(WaveReadLaneFirst(keys.x), WaveReadLaneFirst(keys.y));
                float3 anchorPoint = float3(WaveReadLaneFirst(surfacePoint.x), WaveReadLaneFirst(surfacePoint.y), WaveReadLaneFirst(surfacePoint.z));
                float3 anchorNormal = float3(WaveReadLaneFirst(normal.x), WaveReadLaneFirst(normal.y), WaveReadLaneFirst(normal.z));

                ok = ((localIdx == 0u)
                    || ((dot(normal, anchorNormal) >= SdfViewsRateAnchorFacing)
                        && sdfViewsRateSameSurface(keys, surfacePoint, normal, anchorKeys, anchorPoint, anchorNormal, own.rayOrigin, own.pixelFootprint, 4.0)));
            }
            bool allOk = WaveActiveAllTrue(ok);
            if (localIdx == 0u) {
                sdfViewsRateVerdict = ((ownOk ? SdfViewsRateOwn : 0u) | (allOk ? SdfViewsRateQuarter : 0u));
            }
        }
        return;
    }

    if (localIdx != 0u) {
        return;
    }
    uint centre = sdfShadeTileOf(tileOrigin);
    bool qualifies = ((sdfViewsRateTiles[sdfViewsRateTileWord(own.viewIndex, centre)] & (SdfViewsRateSurface | SdfViewsRateStill))
        == (SdfViewsRateSurface | SdfViewsRateStill));
    uint verdict = (qualifies ? SdfViewsRateOwn : 0u);

    if (qualifies) {
        uint record = worldVisibilityRecord(tileOrigin, own.viewIndex);
        uint2 anchorKeys = uint2(sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord],
            (sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask));
        float3 anchorPoint = (own.rayOrigin + (own.rayDirection * asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord])));
        float3 anchorNormal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);

        [loop] for (uint neighbour = 0u; (qualifies && (neighbour < 9u)); neighbour++) {
            if (neighbour == 4u) { continue; }
            uint2 pixel = ((tileOrigin + (uint2((neighbour % 3u), (neighbour / 3u)) * SDF_VISIBILITY_GROUP_EDGE)) - SDF_VISIBILITY_GROUP_EDGE);
            uint at = worldVisibilityRecord(pixel, own.viewIndex);
            uint2 keys = uint2(sdfVisibilityRecordBuffer[at + SdfVisibilityIdentityWord],
                (sdfVisibilityRecordBuffer[at + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask));
            float3 direction = cameraRayDirection(own.view, ((float2(pixel) + 0.5) / float2(worldViewDims(own.view))));
            float3 surfacePoint = (own.rayOrigin + (direction * asfloat(sdfVisibilityRecordBuffer[at + SdfVisibilityTWord])));
            float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[at + SdfVisibilityNormalWord]);

            qualifies = (((sdfViewsRateTiles[sdfViewsRateTileWord(own.viewIndex, sdfShadeTileOf(pixel))] & SdfViewsRateSurface) != 0u)
                && (dot(normal, anchorNormal) >= SdfViewsRateAnchorFacing)
                && sdfViewsRateSameSurface(keys, surfacePoint, normal, anchorKeys, anchorPoint, anchorNormal, own.rayOrigin, own.pixelFootprint, 4.0));
        }
        verdict |= (qualifies ? SdfViewsRateQuarter : 0u);
    }
    sdfViewsRateVerdict = verdict;
}
#endif
#endif
