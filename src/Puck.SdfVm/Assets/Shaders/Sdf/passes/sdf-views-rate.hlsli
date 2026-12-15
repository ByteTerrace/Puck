// The one decision of which tiles of a temporal view hold this frame (SdfViewsRate), made by the surface pass's survey.
// As the pass writes the visibility records it surveys each 8x8 tile: which inputs of its pixels' shading changed since
// their history was written (frame/sdf-view-tiles.hlsli names them), and whether the tile is licensed, which the halves
// the preceding frame's survey left about it say. A tile that is licensed, names no cause and is not on its turn holds
// (sdfViewsRateHolds): its pixels take no occlusion or shadow job in the surface pass, but for the margin a tile beside
// it reads; the reflection pass leaves it out; it is in no bin, so neither the filter nor views visits it; and the
// resolve shows its pixels' history (sdf-resolve.comp.hlsl). On its turn it shades whole through the same bins and
// kernels as any tile. Under a view that moved a pixel's history is the one its point reprojects to, and it may stand
// only within the view's authored bounds. Every tile of a view that decides counts in one row of the bins pass's
// details (sdfViewsRateRow).
#ifndef PASSES_SDF_VIEWS_RATE_HLSLI
#define PASSES_SDF_VIEWS_RATE_HLSLI
#include "sdf-views-filter.hlsli"
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-output-tiles.hlsli"
#include "../frame/sdf-reprojection.hlsli"
#include "Shared/wave-fold.hlsli"

// Whether the view stands where the preceding frame rendered it: its camera's rows are that frame's, the jitter aside. It
// reads the pass block alone, so it is uniform across a dispatch.
bool sdfViewsRateViewStands() {
    float4 rows[6];

    sdfCurrentViewRows(rows);
    return and(and(and(all(rows[0].xyz == passGroup.previousView[0].xyz), all(rows[1] == passGroup.previousView[1])),
            and(all(rows[2] == passGroup.previousView[2]), all(rows[3].xyz == passGroup.previousView[3].xyz))),
        and(all(rows[4].xy == passGroup.previousView[4].xy), all(rows[5].xyz == passGroup.previousView[5].xyz)));
}

#if defined(SDF_SURFACE_PASS)
// The inputs a program may read (SdfShadeReads) that moved since the preceding frame, of those the pass block carries
// both values of: the clock and each of the world's lanes. A program's other reads (a contact, a footprint, an instance
// slot, a paint's coverage) reach a held tile as any change of its light does, on its turn. The host carries the
// preceding values only in a frame with a mesh bend (SdfWorldPasses.TemporalOf) and zero otherwise, so without one the
// clock always counts as moved, and a lane does wherever it is not zero. It reads the pass block alone, so it is uniform
// across a dispatch.
uint sdfViewsRateMovedReads() {
    uint4 lanes = uint4(asuint(passGroup.previousFlowLanes) != asuint(passGroup.worldLanes));

    return (((asuint(passGroup.previousView[3].w) != asuint(passGroup.flowClock)) ? SDF_SHADE_READS_CLOCK : 0u)
        | (SDF_SHADE_READS_WORLD0 * (((lanes.x | (lanes.y << 1u)) | (lanes.z << 2u)) | (lanes.w << 3u))));
}

// The survey of the tiles the surface pass's group holds: each one's first pixel's material (SdfViewsRateNoMaterial
// where that pixel misses) and its half, which every lane of the tile adds its bits to. The group decides over the
// square of its own tiles and the one tile about them, whose shading its tiles' margins are lit for, and
// sdfViewsRateDenied holds a bit a tile of that square, in row order, whose licence the preceding frame's halves about
// it refuse.
#define SDF_VIEWS_RATE_GROUP_EDGE (SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE)
#define SDF_VIEWS_RATE_GROUP_TILES (SDF_VIEWS_RATE_GROUP_EDGE * SDF_VIEWS_RATE_GROUP_EDGE)
#if SDF_VIEWS_RATE_GROUP_EDGE != 2
#error The survey's square is four tiles a side, a bit a tile of one word, and a lane reads one preceding half.
#endif
groupshared uint sdfViewsRateAnchorMaterial[SDF_VIEWS_RATE_GROUP_TILES];
groupshared uint sdfViewsRateSurveyWord[SDF_VIEWS_RATE_GROUP_TILES];
groupshared uint sdfViewsRateDenied;
static const uint SdfViewsRateNoMaterial = 0xFFFFFFFFu;
static const uint SdfViewsRateSquareEdge = (SDF_VIEWS_RATE_GROUP_EDGE + 2u);
static const uint SdfViewsRateSquareTiles = (SdfViewsRateSquareEdge * SdfViewsRateSquareEdge);
// The tiles a side of the square whose preceding halves the licences of the survey's square read, a lane a tile.
static const uint SdfViewsRateLicenceEdge = (SdfViewsRateSquareEdge + (2u * SdfViewsRateReach));
// What the survey returns a lane: whether the lane takes no lighting job this frame, and whether no lane of its group
// takes one, which is the same for every lane of the group.
static const uint SdfViewsRateLaneHolds = 1u;
static const uint SdfViewsRateGroupHolds = 2u;
// The surface pass's detail row (SdfWorldPassRecorder.SurfaceDetails, `rate-survey`): the tiles surveyed as steps, the
// pixels that read the history as texels, and the two ways a settled pixel counts as SdfViewsRateNew, in the row's
// evaluations and hashes: its receiver did not stand, and its receiver's generation is not its draw's.
static const uint SdfSurfaceRateDetail = 0u;
// A lane's own marks for that row, above the half's bits.
static const uint SdfViewsRateRead = (1u << 16u);
static const uint SdfViewsRateUnstood = (1u << 17u);
static const uint SdfViewsRateRetagged = (1u << 18u);

// The tile of the surface pass's group that the lane at `local` lies in, and whether the lane is that tile's first pixel.
uint sdfViewsRateGroupTile(uint2 local) {
    uint2 tileLocal = (local / SDF_VISIBILITY_GROUP_EDGE);

    return ((tileLocal.y * SDF_VIEWS_RATE_GROUP_EDGE) + tileLocal.x);
}
bool sdfViewsRateGroupAnchor(uint2 local) {
    return all((local % SDF_VISIBILITY_GROUP_EDGE) == 0u);
}
// The bit of the survey's square for the tile at `at` in it.
uint sdfViewsRateSquareBit(int2 at) {
    return (1u << (uint)((at.y * (int)SdfViewsRateSquareEdge) + at.x));
}
// The tiles of the survey's square within `reach` tiles of the tile at `offset` from the square's first, along both axes.
uint sdfViewsRateSquareWithin(int2 offset, int reach) {
    uint columns = 0u;
    uint rows = 0u;

    [unroll]
    for (int each = 0; (each < (int)SdfViewsRateSquareEdge); each++) {
        columns |= ((abs(offset.x - each) <= reach) ? (1u << (uint)each) : 0u);
        rows |= ((abs(offset.y - each) <= reach) ? (1u << (uint)(each * (int)SdfViewsRateSquareEdge)) : 0u);
    }
    // Each row's bit places the columns in its row, and no sum carries.
    return (columns * rows);
}

// The narrowest lobe a material's shading follows the eye by, as a roughness: its specular lobe's at its glossiest
// (sdfMaterialGloss, the envelope of the program it wears), its coat's where it has one, and one for a material with
// neither, whose other terms that follow the eye (a sheen, a program's rim) are no narrower than the hemisphere.
float sdfViewsRateLobe(int material) {
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) {
        return 1.0;
    }

    float4 row = asfloat(sdfWords[materialBase + 1u]);
    float4 gloss = sdfMaterialGloss(material, float4(row.y, row.x, row.w, asfloat(sdfWords[materialBase + 2u]).x));
    float lobe = (((gloss.y > 0.0) || (gloss.z > 0.0)) ? gloss.x : 1.0);

    return ((gloss.w > 0.0) ? min(lobe, SdfCoatRoughness) : lobe);
}

// The bits one pixel adds to its tile's half, with SdfViewsRateRead where it read the history and the row's two marks.
// `resolved`, `t` and `surfacePoint` are the hit's draw, its ray distance and its point, and `direction` the pixel's ray.
// - Its draw moved (SdfViewsRateMoved), which a view that does not decide (`decides`) names too.
// - Its material's program reads an input that moved (SdfViewsRateTimed, sdfViewsRateMovedReads).
// - Under a view that stands (`stands`) the survey visits every output pixel in turn (sdfOutputSurveyPixel).
//   The preceding resolve's mark says the pixel may not stand for its shading (SdfViewsRateGathering,
//   SdfViewsRateChanging, SdfViewsRateGlass), or the receiver that history was kept for is no longer the draw standing
//   there at the look it was stored with (SdfViewsRateNew). The sample's own identity need not be the stored one: the
//   jitter puts either side of a still edge under a pixel, and a draw that arrives counts as moved in its first frame.
// - Under a view that moved its history is the output pixel its point lay in in the preceding view, or, for a pixel
//   that misses, the one its ray pointed at. The mark there says as much as at rest; a history that shows another
//   receiver, another distance (sdfHistoryReceiverMatches) or another look, or a point that lay outside that view,
//   counts SdfViewsRateNew; and a pixel counts SdfViewsRateView where its history shows more contrast than
//   SdfViewsRate.Detail lets a pixel carry (the detail the resolve stored in its mark), or where the eye crossed more of
//   its material's narrowest lobe (sdfViewsRateLobe) than SdfViewsRate.Lobe over the frames a tile holds: the eye's
//   travel across the pixel's ray, as an angle at the pixel's point, against the lobe's roughness. A pixel whose draw
//   moved has no place of its own there and reads the mark where it stands, for the glass and the pictures about it.
//   At a neutral detail (zero) every pixel counts SdfViewsRateView and reads nothing.
uint sdfViewsRateSurveyLane(bool decides, bool stands, uint2 pixel, bool hit, uint identity, uint material, SdfMeshHit resolved, float t,
    float3 surfacePoint, float3 direction) {
    bool moved = (hit && !sdfMeshDrawUnmoved(resolved.record));
    uint bits = (moved ? SdfViewsRateMoved : 0u);

    if (!decides) {
        return bits;
    }

    uint movedReads = sdfViewsRateMovedReads();

    [branch] if (movedReads != 0u) {
        bits |= ((hit && ((sdfMaterialShadeReads((int)material) & movedReads) != 0u)) ? SdfViewsRateTimed : 0u);
    }

    uint2 extent = passGroup.viewsRate.zw;
    uint2 at = sdfOutputSurveyPixel(pixel, passGroup.imageExtent, extent, passGroup.historyFrames, stands);
    // Whether `at` is where the sample's history lies, and the sample's distance from the preceding view's eye.
    bool placed = stands;
    float previousT = t;

    if (!stands) {
        float3 bounds = passGroup.viewsRateBounds.xyz;

        if (bounds.y <= 0.0) {
            return (bits | SdfViewsRateView);
        }
        if (!moved) {
            float3 relative = (hit ? (surfacePoint - passGroup.previousView[0].xyz) : (direction * passGroup.farDistance));
            float2 previousPixel;
            bool inside = sdfProjectView(passGroup.previousView, relative, previousPixel);
            float2 place = ((previousPixel / passGroup.previousView[4].xy) * float2(extent));

            if (inside && all(place >= 0.0) && all(place < float2(extent))) {
                float across = (length(cross((passGroup.viewPosition - passGroup.previousView[0].xyz), direction)) * float(SdfViewsRateInterval));

                placed = true;
                at = min(uint2(place), (extent - 1u));
                previousT = length(relative);
                [branch] if (hit && (across > 0.0)) {
                    bits |= ((across <= ((bounds.z * sdfViewsRateLobe((int)material)) * t)) ? 0u : SdfViewsRateView);
                }
            } else {
                bits |= SdfViewsRateNew;
            }
        }
    }

    uint place = ((at.y * extent.x) + at.x);
    uint receiver = historySurface[sdfHistoryWord(place, SdfHistoryReceiverWord, extent)];
    uint settle = sdfHistorySettleOf(receiver);

    bits |= SdfViewsRateRead;
    if (settle != SdfHistorySettled) {
        return (bits | ((settle == SdfHistoryChanging) ? SdfViewsRateChanging
            : ((settle == SdfHistoryGlass) ? SdfViewsRateGlass : SdfViewsRateGathering)));
    }
    if (!placed) {
        return bits;
    }

    uint shown = historySurface[sdfHistoryWord(place, SdfHistoryIdentityWord, extent)];
    bool tagged = (sdfHistoryGenerationOf(receiver) == sdfHistoryIdentityGeneration(shown));
    bool stood = (stands
        ? ((shown == identity) ? !moved : sdfHistoryReceiverStill(shown))
        : (hit ? sdfHistoryReceiverMatches(identity, shown, previousT, sdfHistoryDistanceOf(receiver)) : (shown == 0u)));

    if (!stands && (sdfHistoryDetailOf(receiver) > sdfHistoryDetailCode(passGroup.viewsRateBounds.y))) {
        bits |= SdfViewsRateView;
    }
    return ((bits | ((stood && tagged) ? 0u : SdfViewsRateNew))
        | ((stood ? 0u : SdfViewsRateUnstood) | (tagged ? 0u : SdfViewsRateRetagged)));
}

// Surveys the 8x8 tiles of the surface pass's group, writes each one's half into the rate tiles, and returns what the
// lane's lighting jobs read of the decision (SdfViewsRateLaneHolds, SdfViewsRateGroupHolds). Every lane of the group
// calls it once its record has its identity and material, a lane past the extent included (`active` false), since it
// holds two of the group's barriers; `surveys` and `decides` (sdfViewsRateSurveys, sdfViewsRateDecides) are uniform
// across the dispatch, and a view that does not survey returns at once with nothing held.
//
// A tile's first pixel writes its material and clears its half. Every lane then adds its own bits
// (sdfViewsRateSurveyLane) and SdfViewsRateMixed where its pixel shows another material than the tile's first. In a view
// that decides, a lane a tile of the square about the group reads that tile's preceding half
// (sdfViewsRatePrecedingOf) and refuses the licence of each tile of the survey's square it denies: a tile beside it, or
// the tile itself, where the half names any cause, and a tile within SdfViewsRateReach where it shows glass, whose
// shade reads that tile's lit samples. No tile is licensed across a change of the render extent, which renumbers the
// tiles.
//
// A cause that arrives beside a held tile so reaches it a frame later, when the tile shades. What a held tile knows of
// a tile beside it is whether that tile is expected to shade (sdfViewsRateExpected: its turn, or no licence), which any
// group works out alike; the held tile's pixels the expected tile's filter reads (SdfViewsRateFilterBefore,
// SdfViewsRateFilterAfter) take their lighting jobs for it, in whole cells of `cell` pixels a side, the coarsest the
// jobs elect a representative over (sdfSurfaceElect), so each cell elects as it does when every tile shades and the
// expected tile's filter reads what it reads then. A tile that shades unexpected (sdfViewsRateStarved) reads no margin
// for that one frame.
uint sdfViewsRateSurvey(bool surveys, bool decides, uint2 pixel, uint2 local, uint viewIndex, bool active, bool hit, uint identity, uint material,
    SdfMeshHit resolved, float t, float3 surfacePoint, float3 direction, uint cell) {
    if (!surveys) {
        return 0u;
    }

    bool stands = sdfViewsRateViewStands();
    uint tile = sdfViewsRateGroupTile(local);
    bool anchor = (active && sdfViewsRateGroupAnchor(local));
    uint lane = ((local.y * SDF_SURFACE_TILE_EDGE) + local.x);

    if (anchor) {
        sdfViewsRateAnchorMaterial[tile] = (hit ? material : SdfViewsRateNoMaterial);
        sdfViewsRateSurveyWord[tile] = 0u;
    }
    if (lane == 0u) {
        sdfViewsRateDenied = (and(decides, all(float2(passGroup.imageExtent) == passGroup.previousView[4].xy)) ? 0u : 0xFFFFFFFFu);
    }

    uint bits = 0u;

    if (active) {
        bits = sdfViewsRateSurveyLane(decides, stands, pixel, hit, identity, material, resolved, t, surfacePoint, direction);
    }
    GroupMemoryBarrierWithGroupSync();

    uint2 tiles = uint2(sdfShadeTilesAcross(), (sdfShadeTileCount() / sdfShadeTilesAcross()));
    // The survey's square starts one tile before the group's first.
    int2 corner = (int2((pixel - local) / SDF_VISIBILITY_GROUP_EDGE) - 1);
    uint denied = 0u;

    if (decides) {
        int2 offset = (int2((int)(lane % SdfViewsRateLicenceEdge), (int)(lane / SdfViewsRateLicenceEdge)) - (int)SdfViewsRateReach);
        int2 at = (corner + offset);

        [branch] if ((lane < (SdfViewsRateLicenceEdge * SdfViewsRateLicenceEdge)) && all(at >= 0) && all(uint2(at) < tiles)) {
            uint preceding = sdfViewsRatePrecedingOf(sdfViewsRateTilesRW[sdfViewsRateTileWord(viewIndex, ((uint(at.y) * tiles.x) + uint(at.x)))]);

            denied = ((((preceding & SdfViewsRateCauseBits) != 0u) ? sdfViewsRateSquareWithin(offset, 1) : 0u)
                | (((preceding & SdfViewsRateGlass) != 0u) ? sdfViewsRateSquareWithin(offset, (int)SdfViewsRateReach) : 0u));
        }
    }
    PUCK_WAVE_FOLD_OR(sdfViewsRateDenied, denied, true);

    uint read = (((bits & SdfViewsRateRead) != 0u) ? 1u : 0u);
    uint unstood = (((bits & SdfViewsRateUnstood) != 0u) ? 1u : 0u);
    uint retagged = (((bits & SdfViewsRateRetagged) != 0u) ? 1u : 0u);

    bits &= SdfViewsRateHalfMask;
    // A lane past the extent shows nothing the bins pass reads, and its tile's first pixel, past it too, wrote nothing.
    if (active && ((hit ? material : SdfViewsRateNoMaterial) != sdfViewsRateAnchorMaterial[tile])) {
        bits |= SdfViewsRateMixed;
    }
    // One group atomic a tile a wave: a wave's lanes may hold any of the group's tiles, so each tile's lanes join their
    // bits among themselves.
    [unroll]
    for (uint each = 0u; (each < SDF_VIEWS_RATE_GROUP_TILES); each++) {
        if (tile == each) {
            uint waveBits = WaveActiveBitOr(bits);

            if ((waveBits != 0u) && WaveIsFirstLane()) {
                InterlockedOr(sdfViewsRateSurveyWord[each], waveBits);
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    // The tiles of the square expected to shade this frame, a bit each as sdfViewsRateDenied holds them. A tile past the
    // grid shades nothing.
    uint refused = sdfViewsRateDenied;
    uint expected = 0u;

    [unroll]
    for (uint square = 0u; (square < SdfViewsRateSquareTiles); square++) {
        int2 at = (corner + int2((int)(square % SdfViewsRateSquareEdge), (int)(square / SdfViewsRateSquareEdge)));
        bool inside = (all(at >= 0) && all(uint2(at) < tiles));
        uint licence = ((((refused >> square) & 1u) == 0u) ? SdfViewsRateLicensed : 0u);

        expected |= (and(and(decides, inside), sdfViewsRateExpected(licence, uint2(at))) ? (1u << square) : 0u);
    }

    // Each of the group's tiles' half and whether it holds. A tile past the extent, which shows no pixel, counts as held.
    uint half = 0u;
    uint held = 0u;

    [unroll]
    for (uint own = 0u; (own < SDF_VIEWS_RATE_GROUP_TILES); own++) {
        int2 inSquare = (1 + int2((int)(own % SDF_VIEWS_RATE_GROUP_EDGE), (int)(own / SDF_VIEWS_RATE_GROUP_EDGE)));
        uint2 ownTile = uint2(corner + inSquare);
        uint ownHalf = sdfViewsRateSurveyWord[own];

        if (decides) {
            ownHalf |= (sdfViewsRateTag(passGroup.historyFrames) | (((refused & sdfViewsRateSquareBit(inSquare)) == 0u) ? SdfViewsRateLicensed : 0u));
        }
        held |= (or(any((ownTile * SDF_VISIBILITY_GROUP_EDGE) >= passGroup.imageExtent), and(decides, sdfViewsRateHolds(ownHalf, ownTile)))
            ? (1u << own) : 0u);
        half = ((tile == own) ? ownHalf : half);
    }
    // The other half is the preceding frame's, which the groups about this one are reading, so each half is replaced
    // by atomics that leave the other standing.
    if (anchor) {
        uint word = sdfViewsRateTileWord(viewIndex, sdfShadeTileOf(pixel));
        uint shift = sdfViewsRateHalfShift(passGroup.historyFrames);

        InterlockedAnd(sdfViewsRateTilesRW[word], ~(SdfViewsRateHalfMask << shift));
        InterlockedOr(sdfViewsRateTilesRW[word], (half << shift));
    }

    uint surveyed = (anchor ? 1u : 0u);

    if (WaveActiveAnyTrue((surveyed | read) != 0u)) {
        puckCountDetail(SdfSurfaceRateDetail, surveyed, read, unstood, retagged, 0u);
    }

    // The lane's margin: the tiles beside its own whose filter reads a pixel of its cell, along each axis the one before
    // for a cell within the window's reach after it and the one past for a cell within its reach before. A cell is at
    // most half a tile, so it lies on one side at the most.
    uint2 cellFirst = (((local % SDF_VISIBILITY_GROUP_EDGE) / cell) * cell);
    int2 side = (int2((cellFirst + cell) > (SDF_VISIBILITY_GROUP_EDGE - SdfViewsRateFilterBefore)) - int2(cellFirst < SdfViewsRateFilterAfter));
    int2 mine = (1 + int2(local / SDF_VISIBILITY_GROUP_EDGE));
    bool margin = ((((side.x != 0) && ((expected & sdfViewsRateSquareBit(mine + int2(side.x, 0))) != 0u))
        || ((side.y != 0) && ((expected & sdfViewsRateSquareBit(mine + int2(0, side.y))) != 0u)))
        || (all(side != 0) && ((expected & sdfViewsRateSquareBit(mine + side)) != 0u)));
    bool idle = and((held == ((1u << SDF_VIEWS_RATE_GROUP_TILES) - 1u)), (expected == 0u));

    return (((((held >> tile) & 1u) != 0u) && !margin) ? SdfViewsRateLaneHolds : 0u) | (idle ? SdfViewsRateGroupHolds : 0u);
}
#endif

#if defined(SDF_VIEWS_FILTER_PASS)
// The rows of the bins pass's details a tile of a view that decides counts in, one each, after the bins' own
// (SdfWorldPassRecorder.BinDetails): held this frame; shaded on its turn; shaded for want of a licence, which a cause
// of a tile near it in the preceding frame refused; and shaded for its own cause, a row a cause in the order of
// sdfViewsRateCause.
static const uint SdfViewsRateHeldRow = 2u;
static const uint SdfViewsRateTurnRow = 3u;
static const uint SdfViewsRateNeighbourRow = 4u;

// The row the tile at `tile` whose half this frame is `half` counts in.
uint sdfViewsRateRow(uint half, uint2 tile) {
    uint cause = sdfViewsRateCause(half);

    return ((cause != 0u) ? (SdfViewsRateNeighbourRow + cause)
        : (((half & SdfViewsRateLicensed) == 0u) ? SdfViewsRateNeighbourRow
            : (sdfViewsRateTurn(tile) ? SdfViewsRateTurnRow : SdfViewsRateHeldRow)));
}
#endif
#endif
