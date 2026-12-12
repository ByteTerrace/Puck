// The one decision of which tiles of a temporal view shade this frame (SdfViewsRate). The surface pass surveys each 8x8
// tile as it writes the visibility records: which inputs of its pixels' shading changed since their history was written
// (frame/sdf-view-tiles.hlsli names them). The bins pass holds a tile whose survey and those about it name no cause
// (sdfViewsRateSurveyOf), except on the tile's turn (sdfViewsRateTurn). A held tile is in no bin, so neither the filter
// nor views visits it, and the resolve shows its pixels' stored windows (sdf-resolve.comp.hlsl); on its turn it shades
// whole through the same bins and kernels as any tile, so what its windows gather is what shading every frame gathers.
// Every surveyed tile counts in one row of the bins pass's details (sdfViewsRateHolds).
#ifndef PASSES_SDF_VIEWS_RATE_HLSLI
#define PASSES_SDF_VIEWS_RATE_HLSLI
#include "sdf-views-filter.hlsli"
#include "sdf-probe-reuse.hlsli"
#include "../frame/sdf-history-surface.hlsli"
#include "../frame/sdf-reprojection.hlsli"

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

// The survey of each tile the surface pass's group holds: its first pixel's material (SdfViewsRateNoMaterial where that
// pixel misses), and the survey word, which the first pixel starts and every lane of the tile adds its bits to.
#define SDF_VIEWS_RATE_GROUP_TILES ((SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE) * (SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE))
groupshared uint sdfViewsRateAnchorMaterial[SDF_VIEWS_RATE_GROUP_TILES];
groupshared uint sdfViewsRateSurveyWord[SDF_VIEWS_RATE_GROUP_TILES];
static const uint SdfViewsRateNoMaterial = 0xFFFFFFFFu;
// The surface pass's detail row (SdfWorldPassRecorder.SurfaceDetails, `rate-survey`): the tiles surveyed as steps, the
// pixels that read the history as texels, and the two ways a settled pixel counts as SdfViewsRateNew, in the row's
// evaluations and hashes: its receiver did not stand, and its receiver's generation is not its draw's.
static const uint SdfSurfaceRateDetail = 0u;
// A lane's own marks for that row, above the survey word's bits, which sdfViewsRateSurveyEnd counts and clears.
static const uint SdfViewsRateUnstood = (1u << 16u);
static const uint SdfViewsRateRetagged = (1u << 17u);
static const uint SdfViewsRateWordBits = (SdfViewsRateUnstood - 1u);

// The tile of the surface pass's group that the lane at `local` lies in, and whether the lane is that tile's first pixel.
uint sdfViewsRateGroupTile(uint2 local) {
    uint2 tileLocal = (local / SDF_VISIBILITY_GROUP_EDGE);

    return ((tileLocal.y * (SDF_SURFACE_TILE_EDGE / SDF_VISIBILITY_GROUP_EDGE)) + tileLocal.x);
}
bool sdfViewsRateGroupAnchor(uint2 local) {
    return all((local % SDF_VISIBILITY_GROUP_EDGE) == 0u);
}

// Starts the survey of the 8x8 tiles of the surface pass's group, as soon as a lane's record has its identity and
// material, ahead of the group's first barrier, so its memory waits overlap the occlusion and shadow work. A tile's first
// pixel writes its material and starts the tile's word. Every lane returns the bits its own pixel adds to the word,
// for sdfViewsRateSurveyEnd, with SdfViewsRateSurveyed where it read the history:
// - its draw moved (SdfViewsRateMoved);
// - under a view that stands, its material's program reads an input that moved (SdfViewsRateTimed, sdfViewsRateMovedReads);
// - under a view that stands, the settle mark the preceding resolve left at the output pixel the sample falls in says
//   the window there is not whole (SdfViewsRateGathering, SdfViewsRateChanging, SdfViewsRateGlass), or the receiver
//   that window was kept for is no longer the draw standing there at the look it was stored with (SdfViewsRateNew). The
//   sample's own identity need not be the stored one: the jitter puts either side of a still edge under a pixel, and a
//   draw that arrives counts as moved in its first frame.
// A view that moved reads no history: its tiles all carry SdfViewsRateView. `decides` (sdfViewsRateDecides) is uniform
// across the dispatch, and the function holds no barrier.
uint sdfViewsRateSurveyBegin(bool decides, uint2 pixel, uint2 local, bool active, bool hit, uint identity, uint material, SdfMeshHit resolved) {
    if (!decides || !active) {
        return 0u;
    }

    bool stands = sdfViewsRateViewStands();

    if (sdfViewsRateGroupAnchor(local)) {
        uint tile = sdfViewsRateGroupTile(local);

        sdfViewsRateAnchorMaterial[tile] = (hit ? material : SdfViewsRateNoMaterial);
        sdfViewsRateSurveyWord[tile] = (SdfViewsRateSurveyed | (stands ? 0u : SdfViewsRateView));
    }

    bool moved = (hit && !sdfMeshDrawUnmoved(resolved.record));
    uint bits = (moved ? SdfViewsRateMoved : 0u);

    if (!stands) {
        return bits;
    }

    uint movedReads = sdfViewsRateMovedReads();

    [branch] if (movedReads != 0u) {
        bits |= ((hit && ((sdfMaterialShadeReads((int)material) & movedReads) != 0u)) ? SdfViewsRateTimed : 0u);
    }

    // Under a view that stands a sample falls where it fell, so its history is the output pixel its own center lies in.
    uint2 extent = passGroup.viewsRate.zw;
    uint2 at = min(uint2(((float2(pixel) + 0.5) * float2(extent)) / float2(passGroup.imageExtent)), (extent - 1u));
    uint place = ((at.y * extent.x) + at.x);
    uint receiver = historySurface[sdfHistoryWord(place, SdfHistoryReceiverWord, extent)];
    uint settle = sdfHistorySettleOf(receiver);

    if (settle != SdfHistorySettled) {
        return ((bits | SdfViewsRateSurveyed) | ((settle == SdfHistoryChanging) ? SdfViewsRateChanging
            : ((settle == SdfHistoryGlass) ? SdfViewsRateGlass : SdfViewsRateGathering)));
    }

    uint shown = historySurface[sdfHistoryWord(place, SdfHistoryIdentityWord, extent)];
    bool stood = ((shown == identity) ? !moved : sdfHistoryReceiverStill(shown));
    bool tagged = (sdfHistoryGenerationOf(receiver) == sdfHistoryIdentityGeneration(shown));

    return (((bits | SdfViewsRateSurveyed) | ((stood && tagged) ? 0u : SdfViewsRateNew))
        | ((stood ? 0u : SdfViewsRateUnstood) | (tagged ? 0u : SdfViewsRateRetagged)));
}

// Ends the survey and writes each tile's word into the rate tiles: every lane adds the bits sdfViewsRateSurveyBegin gave
// it (`bits`), and SdfViewsRateMixed where its pixel shows another material than the tile's first. Every lane of the
// group calls it after its record is stored, with whether a barrier of the group has run since the survey began
// (`fenced`, the occlusion's or the shadows'), which publishes the first pixels' words; it holds the group's barriers, so
// it returns at once for a view that does not decide, which is uniform across the dispatch.
void sdfViewsRateSurveyEnd(bool decides, bool fenced, uint2 pixel, uint2 local, uint viewIndex, bool active, bool hit, uint material, uint bits) {
    if (!decides) {
        return;
    }
    if (!fenced) {
        GroupMemoryBarrierWithGroupSync();
    }

    uint tile = sdfViewsRateGroupTile(local);
    bool anchor = (active && sdfViewsRateGroupAnchor(local));
    uint read = (bits & SdfViewsRateSurveyed);
    uint unstood = (((bits & SdfViewsRateUnstood) != 0u) ? 1u : 0u);
    uint retagged = (((bits & SdfViewsRateRetagged) != 0u) ? 1u : 0u);

    bits &= SdfViewsRateWordBits;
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

    if (anchor) {
        sdfViewsRateTilesRW[sdfViewsRateTileWord(viewIndex, sdfShadeTileOf(pixel))] = sdfViewsRateSurveyWord[tile];
    }

    uint surveyed = (anchor ? 1u : 0u);

    if (WaveActiveAnyTrue((surveyed | read) != 0u)) {
        puckCountDetail(SdfSurfaceRateDetail, surveyed, read, unstood, retagged, 0u);
    }
}
#endif

#if defined(SDF_VIEWS_FILTER_PASS)
// The rows of the bins pass's details a surveyed tile counts in, one each, after the bins' own
// (SdfWorldPassRecorder.BinDetails): held this frame; shaded on its turn; shaded for a neighbour's cause; and shaded for
// its own cause, a row a cause in the order of sdfViewsRateCause.
static const uint SdfViewsRateHeldRow = 2u;
static const uint SdfViewsRateTurnRow = 3u;
static const uint SdfViewsRateNeighbourRow = 4u;

// The tiles about a tile whose survey its decision reads, to each side, and the lane that reads the tile's own. The
// reach is the glass shade's: it reads the lit image within SdfGlassFrostMaxPixels render pixels of where a glass pixel
// looks (frame/sdf-glass-tiles.hlsli), which this many tiles cover from any pixel of a tile.
static const uint SdfViewsRateReach = 3u;
static const uint SdfViewsRateSpan = ((2u * SdfViewsRateReach) + 1u);
static const uint SdfViewsRateOwnLane = ((SdfViewsRateReach * SdfViewsRateSpan) + SdfViewsRateReach);

// The survey word lane `lane` of a tile's group reads for the tile's decision, a tile of the span a lane: its own from
// SdfViewsRateOwnLane, the eight beside it whole, and of those farther only SdfViewsRateGlass. Zero, which names no
// cause, from the lanes past the span, for a tile outside the view and in a view that does not decide (`decides`,
// sdfViewsRateDecides), which binds the tables' dummy at the rate tiles. Under a view that moved a tile's own word
// carries SdfViewsRateView, which outranks every cause about it, so only the own lane reads.
uint sdfViewsRateSurveyOf(bool decides, uint2 tile, uint lane, uint viewIndex) {
    uint2 tiles = uint2(sdfShadeTilesAcross(), (sdfShadeTileCount() / sdfShadeTilesAcross()));
    int2 offset = (int2((int)(lane % SdfViewsRateSpan), (int)(lane / SdfViewsRateSpan)) - (int)SdfViewsRateReach);
    int2 at = (int2(tile) + offset);
    bool reads = and(decides, or((lane == SdfViewsRateOwnLane), sdfViewsRateViewStands()));
    uint survey = 0u;

    [branch] if (and(reads, ((lane < (SdfViewsRateSpan * SdfViewsRateSpan)) && all(at >= 0) && all(uint2(at) < tiles)))) {
        survey = sdfViewsRateTiles[sdfViewsRateTileWord(viewIndex, ((uint(at.y) * tiles.x) + uint(at.x)))];
    }
    return (all(abs(offset) <= 1) ? survey : (survey & SdfViewsRateGlass));
}
// Whether a tile holds this frame, from its own survey word and those about it joined (`around`), and the row it counts
// in (`row`). A neighbour's cause shades the tile too: a change that crosses into it is then shaded the frame it
// arrives, and every pixel of a tile with a cause has its whole 3x3 of samples shaded. So does glass within the reach,
// whose shade reads this tile's lit samples.
bool sdfViewsRateHolds(uint2 tile, uint own, uint around, out uint row) {
    uint cause = sdfViewsRateCause(own);
    bool turn = sdfViewsRateTurn(tile);

    row = ((cause != 0u) ? (SdfViewsRateNeighbourRow + cause)
        : ((sdfViewsRateCause(around) != 0u) ? SdfViewsRateNeighbourRow : (turn ? SdfViewsRateTurnRow : SdfViewsRateHeldRow)));
    return (row == SdfViewsRateHeldRow);
}
#endif
#endif
