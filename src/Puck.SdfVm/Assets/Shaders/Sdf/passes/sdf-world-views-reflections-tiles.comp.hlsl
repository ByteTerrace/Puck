// The reflection pass's tile survey (SdfKernel.ViewsReflectionsTiles), its first dispatch, one group a render tile: it
// lists the tile for the tracing kernel, the answering kernel or neither (sdfReflectTileWord,
// passes/sdf-views-reflections.hlsli), and marks the view's header when it lists any.
// - A tile is answered when it shades this frame (sdfViewsRateTileShades) and any of its pixels may reflect the screen
//   (sdfReflectMayReflect, the first half of the one question the tracing and answering kernels ask a pixel,
//   sdfReflectSurfaceAt): views reads an answer only for a pixel it shades.
// - A tile is traced when any of its pixels may reflect and it or a tile beside it shades: a pixel is answered from the
//   cells about it, which reach into the tiles beside its own.
// - A tile that shades, or lies beside one that does, and is not traced holds no pixel either kernel would trace or
//   answer, so the survey writes what they would there: every cell's record traced nothing and, where the tile shades,
//   every pixel's answer is none.
// - A tile no pass shades in or beside is read by nothing this frame, so the survey asks its pixels nothing and writes
//   nothing but its word.
// The prefilter then runs only for a view with a listed tile or glass that reads its levels, and the tracing and
// answering kernels only over the tiles listed for them.
#include "sdf-views-reflections-stage.hlsli"

// SdfReflectTileNear where the group's tile or a tile beside it shades this frame, SdfReflectTileShades where the tile
// itself does, and SdfReflectTileAny where any of its pixels may reflect.
groupshared uint sdfReflectTileSurvey;
static const uint SdfReflectTileNear = 1u;
static const uint SdfReflectTileShades = 2u;
static const uint SdfReflectTileAny = 4u;

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint viewIndex = worldViewOf(id.z);
    uint2 dims = passGroup.imageExtent;
    bool inside = all(id.xy < dims);
    int viewMode = sdfViewMode(worldView());
    bool surveys = sdfViewsRateSurveys(viewMode);
    bool decides = sdfViewsRateDecides(viewMode);

    // The view and the extent are uniform over the group, so every lane reaches each barrier.
    if (lane == 0u) {
        sdfReflectTileSurvey = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    // A lane a tile of the three by three about the group's own asks whether it shades.
    if (lane < 9u) {
        int2 offset = (int2((int)(lane % 3u), (int)(lane / 3u)) - 1);

        if (sdfViewsRateTileShades(surveys, decides, viewIndex, (int2(group.xy) + offset))) {
            InterlockedOr(sdfReflectTileSurvey, (SdfReflectTileNear | (all(offset == 0) ? SdfReflectTileShades : 0u)));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // Every lane reads the neighbourhood's bits before any lane adds its own: a plain read and another lane's atomic on
    // one word with no barrier between them is a data race, whatever bits each touches.
    uint neighbourhood = sdfReflectTileSurvey;
    bool near = ((neighbourhood & SdfReflectTileNear) != 0u);
    bool shades = ((neighbourhood & SdfReflectTileShades) != 0u);

    GroupMemoryBarrierWithGroupSync();
    if (near && inside && sdfReflectMayReflect(worldVisibilityRecord(id.xy, viewIndex))) {
        InterlockedOr(sdfReflectTileSurvey, SdfReflectTileAny);
    }
    GroupMemoryBarrierWithGroupSync();

    bool traced = ((sdfReflectTileSurvey & SdfReflectTileAny) != 0u);
    bool answered = (traced && shades);
    uint tile = sdfShadeTileOf(group.xy * SDF_VISIBILITY_GROUP_EDGE);

    if (lane == 0u) {
        sdfReflectionTilesRW[sdfReflectTileWord(viewIndex, tile)] = ((traced ? SdfReflectTileTraced : 0u) | (answered ? SdfReflectTileAnswered : 0u));
        // A header another group has set already needs no atomic of this one, so most listed tiles skip it.
        if (traced && (sdfReflectionTilesRW[sdfReflectTilesHeaderWord(viewIndex)] == 0u)) {
            InterlockedOr(sdfReflectionTilesRW[sdfReflectTilesHeaderWord(viewIndex)], 1u);
        }
    }
    if (near && !traced) {
        uint cellEdge = max(passGroup.screenReflections, 1u);
        uint cellsAcross = (SDF_VISIBILITY_GROUP_EDGE / cellEdge);

        if (inside && shades) {
            sdfReflectionPixelsRW[sdfViewsReflectionCell(id.xy, viewIndex, 1u)] = uint2(0u, 0u);
        }
        if (lane < (cellsAcross * cellsAcross)) {
            uint2 cell = ((group.xy * cellsAcross) + uint2((lane % cellsAcross), (lane / cellsAcross)));

            sdfViewsReflectionsRW[sdfViewsReflectionCell(cell, viewIndex, cellEdge)] = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
        }
    }
}
