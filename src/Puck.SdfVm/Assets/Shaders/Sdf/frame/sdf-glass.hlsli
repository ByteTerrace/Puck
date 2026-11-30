// The glass raster accumulates clipped ray intervals in integer words, in one of two forms (sdfGlassAccumulate):
// - From the near plane, for a closed draw a ray may start inside (its box reaches the near plane, or it has none): a back
//   face adds and a front face subtracts the interval from the near plane to the face or opaque hit, whichever comes
//   first. Winding and material keys use every forward face, so a solid still contributes when opaque geometry hides its
//   exit, and a ray that starts inside it knows so.
// - From the opaque hit, for a draw no ray starts inside (its box lies wholly beyond the near plane) and for a draw cut by
//   a portal plane, which can lack either endpoint: a visible front face adds and a visible back face subtracts the
//   interval from the face to the opaque hit, and a face behind the opaque hit writes nothing. For a closed draw no ray
//   starts in this is the same sum as the first form's, since its faces' near-plane terms cancel along every ray, and its
//   winding and material terms, which sum to zero, are left out; so glass hidden behind opaque geometry costs no write and
//   marks no tile.
// The same difference applies to the RGB optical depth, weighted by the material's absorption.
// Every visible front face also enters the pixel's layer list: SDF_GLASS_LAYERS 64-bit entries, each a face's key
// (its distance's code above its draw and triangle) stored inverted, so the cleared zero is empty and a 64-bit atomic
// maximum keeps the nearest. A face takes the first entry it beats and carries the entry it displaced on to the next, so
// the list ends holding the nearest SDF_GLASS_LAYERS faces in distance order whatever order they rasterized in. The
// compute pass shades those layers as interfaces of their own and the medium at the start of the ray; every face,
// listed or not, absorbs through the sums.
//
// A pixel's words, SDF_GLASS_SUM_WORDS of them: the clipped thickness (0), the winding (1), the RGB optical depth as
// three 64-bit sums (2 to 7), the layer list (SdfGlassLayerWord, two words an entry, low word first), the signed
// material key (SdfGlassMaterialWord) and the nearest back face (SdfGlassNearestBackWord).
//
// The sums are a pool of slots, one a tile of the render grid the frame's glass covers (SdfWorldPackage.GlassSumsWritten),
// sized by the host for the tiles the view's glass draws can cover (SdfGlassPool). A slot is SDF_GLASS_SLOT_WORDS words:
// its owner word (the tile that holds it, plus one; zero while free), a spare word that keeps the pixels' layer lists on
// 64-bit words, then the tile's pixels' sums (sdfGlassSumWord). The raster claims a tile's slot as it first writes in the
// tile (sdfGlassClaimSlot) and the tile's slot word names it (frame/sdf-glass-tiles.hlsli), so the clear zeroes the slots
// of the tiles the last frame listed as whole runs.
//
// The claim is a wait-free insertion into an open-addressed table: a tile starts at the slot its hash names and walks
// forward, taking the first free slot by a compare-exchange of its owner word from zero, or stopping at the slot it
// already owns. A slot is never freed during a frame, so every claimant of one tile stops at the same slot whichever
// order they arrive in, no claimant waits on another (a lost exchange names the winner, and the loser either shares the
// slot or walks on), and no slot is spent but by the tile that owns it. A pool of at least as many slots as the tiles
// the frame's glass writes in therefore never refuses a claim; the host holds that bound (SdfGlassPool), and a refused
// claim leaves its tile unslotted, which the glass tiles pass counts (tiles-unslotted).
#ifndef FRAME_SDF_GLASS_HLSLI
#define FRAME_SDF_GLASS_HLSLI
#include "sdf-optical-depth.hlsli"
#include "sdf-glass-tiles.hlsli"

#if defined(SDF_GLASS_ACCUMULATES)
#define SDF_GLASS_SUMS_READ sdfGlassSumsRW
#else
#define SDF_GLASS_SUMS_READ sdfGlassSums
#endif
// The glass tiles through the binding a kernel holds them by: written by the raster, the tiles' upkeep and the shading
// pass, read by every other.
#if defined(SDF_GLASS_ACCUMULATES) || defined(SDF_GLASS_TILES_WRITTEN)
#define SDF_GLASS_TILES_READ sdfGlassTilesRW
#else
#define SDF_GLASS_TILES_READ sdfGlassTiles
#endif

static const uint SdfGlassWindingWord = 1u;
static const uint SdfGlassLayerWord = 8u;
static const uint SdfGlassMaterialWord = (SdfGlassLayerWord + (2u * SDF_GLASS_LAYERS));
static const uint SdfGlassNearestBackWord = (SdfGlassMaterialWord + 1u);
// A layer key's fields, from the low bit: the triangle (24 bits), the draw (24 bits) and the distance's code (16 bits),
// so every draw the mesh region holds and every triangle a mesh holds (SdfMeshRegion.MaxDraws, SdfMesh.MaxTriangles)
// takes an entry, the list's first among them the near interface; only the last draw index, which would make a key of
// all ones and read as empty, absorbs and takes none.
static const uint SdfGlassLayerTriangleBits = 24u;
static const uint SdfGlassLayerDrawBits = 24u;
static const uint SdfGlassLayerDrawLimit = ((1u << SdfGlassLayerDrawBits) - 1u);
static const uint SdfGlassLayerTriangleLimit = (1u << SdfGlassLayerTriangleBits);
// The distance code: log2 of the ray distance over [2^-10, 2^16) metres in 2^16 steps, so a code orders faces about three
// ten-thousandths of their distance apart, and ties go to the lower draw and triangle; the shading pass places each face at
// its exact plane (frame/sdf-glass-front.hlsli).
static const float SdfGlassLayerCodeLow = -10.0;
static const float SdfGlassLayerCodeOctaves = 26.0;
static const float SdfGlassLayerCodeSteps = 65535.0;

#if (SDF_GLASS_SLOT_WORDS != (SDF_GLASS_SLOT_HEADER_WORDS + (SDF_GLASS_TILE_PIXELS * SDF_GLASS_SUM_WORDS))) || ((SDF_GLASS_SLOT_WORDS % 2) != 0) || ((SDF_GLASS_SLOT_HEADER_WORDS % 2) != 0)
#error A glass slot is its owner and spare words, then a tile's pixels' sums, every pixel's on 64-bit words.
#endif
// The slots a glass sums buffer of `words` words holds (SdfWorldPackage.GlassSlotCapacity).
uint sdfGlassSlotCapacity(uint words) {
    return (words / SDF_GLASS_SLOT_WORDS);
}
// The first sums word of the pixel at `place` of the tile `slot` holds.
uint sdfGlassSumWord(uint slot, uint place) {
    return (((slot * SDF_GLASS_SLOT_WORDS) + SDF_GLASS_SLOT_HEADER_WORDS) + (SDF_GLASS_SUM_WORDS * place));
}
// The first sums word of a render pixel, from its tile's slot word; false for a pixel of a tile no slot holds, which holds
// no glass this frame.
bool sdfGlassPixelWord(uint2 pixel, uint2 extent, out uint word) {
    uint words;
    uint stride;

    SDF_GLASS_TILES_READ.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTileOf(pixel, extent);
    uint slot = 0u;
    bool held = ((tile < capacity) && sdfGlassSlotOf(SDF_GLASS_TILES_READ[sdfGlassTileSlotWord(capacity, tile)], slot));

    word = sdfGlassSumWord(slot, sdfGlassTilePlace(pixel));
    return held;
}
// The clipped intervals' summed length, bounded to the segment being shaded.
float sdfGlassThickness(int sum, float front, float opaque) {
    return clamp((float(sum) / SDF_GLASS_SUM_SCALE), 0.0, max((opaque - front), 0.0));
}
// The thickness of the pixel whose sums start at `word`.
float sdfGlassThicknessAt(uint word, float front, float opaque) {
    return sdfGlassThickness(asint(SDF_GLASS_SUMS_READ[word]), front, opaque);
}
// One 64-bit optical depth sum, its low word at `word` and its high word after it, in optical depth.
float sdfGlassDepthOf(uint word) {
    return sdfOpticalDepthOf(SDF_GLASS_SUMS_READ[word], SDF_GLASS_SUMS_READ[word + 1u]);
}
// The RGB optical depth through every glass material before the opaque hit, of the pixel whose sums start at `word`.
// Each closed, homogeneous solid contributes its clipped intervals.
float3 sdfGlassOpticalDepthAt(uint word) {
    return float3(sdfGlassDepthOf(word + 2u), sdfGlassDepthOf(word + 4u), sdfGlassDepthOf(word + 6u));
}
// The draw and triangle of the layer list's `entry`th face, nearest first; false where the entry is empty, and so is
// every entry after it.
bool sdfGlassLayerAt(uint word, uint entry, out uint draw, out uint triangleIndex) {
    uint at = (word + SdfGlassLayerWord + (2u * entry));
    // The stored entry is the key inverted.
    uint low = SDF_GLASS_SUMS_READ[at];
    uint high = SDF_GLASS_SUMS_READ[(at + 1u)];
    uint keyLow = ~low;
    uint keyHigh = ~high;

    triangleIndex = (keyLow & (SdfGlassLayerTriangleLimit - 1u));
    draw = ((keyLow >> SdfGlassLayerTriangleBits) | ((keyHigh & ((1u << (SdfGlassLayerDrawBits - (32u - SdfGlassLayerTriangleBits))) - 1u)) << (32u - SdfGlassLayerTriangleBits)));

    return ((low | high) != 0u);
}
// The ray distance a held layer list entry's face was entered at, decoded from its key's distance code: the raster's
// distance to within three ten-thousandths of itself.
float sdfGlassLayerDistanceAt(uint word, uint entry) {
    uint code = ((~SDF_GLASS_SUMS_READ[((word + SdfGlassLayerWord + (2u * entry)) + 1u)]) >> (SdfGlassLayerDrawBits + SdfGlassLayerTriangleBits - 32u));

    return exp2(((float(code) / SdfGlassLayerCodeSteps) * SdfGlassLayerCodeOctaves) + SdfGlassLayerCodeLow);
}
// The ray distance of the nearest glass back face before the opaque hit, or -1 where none lies there.
float sdfGlassNearestBackAt(uint word) {
    uint key = SDF_GLASS_SUMS_READ[(word + SdfGlassNearestBackWord)];

    return ((key == 0u) ? -1.0 : asfloat(~key));
}

// A positive winding says the ray begins within a closed glass draw. For a single homogeneous medium
// the material indices on all fully traversed solids cancel, leaving the containing material.
int sdfGlassWindingAt(uint word) {
    return asint(SDF_GLASS_SUMS_READ[word + SdfGlassWindingWord]);
}
int sdfGlassInsideMaterialAt(uint word) {
    return asint(SDF_GLASS_SUMS_READ[word + SdfGlassMaterialWord]) - 1;
}

#if defined(SDF_GLASS_ACCUMULATES)
// Enters a visible front face at ray distance `t` into the layer list of the pixel whose sums start at `word`: the
// nearest SDF_GLASS_LAYERS faces stay, in distance order, whatever order the faces arrive in. A displaced entry moves
// on to the next; the last entry's loser leaves the list.
void sdfGlassEnterLayer(uint word, float t, uint draw, uint triangleIndex) {
    if ((draw >= SdfGlassLayerDrawLimit) || (triangleIndex >= SdfGlassLayerTriangleLimit)) return;

    uint code = (uint)(saturate(((log2(max(t, exp2(SdfGlassLayerCodeLow))) - SdfGlassLayerCodeLow) / SdfGlassLayerCodeOctaves)) * SdfGlassLayerCodeSteps);
    uint64_t key = ((((uint64_t)code) << (SdfGlassLayerDrawBits + SdfGlassLayerTriangleBits)) |
        (((uint64_t)draw) << SdfGlassLayerTriangleBits) | ((uint64_t)triangleIndex));
    uint64_t carried = ~key;
    uint first = ((word + SdfGlassLayerWord) / 2u);

    [unroll] for (uint entry = 0u; entry < SDF_GLASS_LAYERS; entry++) {
        uint64_t before;

        InterlockedMax(sdfGlassLayersRW[(first + entry)], carried, before);
        carried = min(carried, before);
        if (carried == 0u) break;
    }
}
// The slot a tile's claim starts its walk at: the tile's multiplicative hash scaled into the pool by the high word of
// their product, so the rows of tiles a view covers spread over the pool rather than crowding one run of it.
uint sdfGlassSlotStart(uint tile, uint slots) {
    return (uint)((((uint64_t)(tile * SDF_HASH_STREAM_A)) * ((uint64_t)slots)) >> 32u);
}
// Claims the slot of a tile the raster writes in (the head of this file names the walk): marks the tile in the marked
// mask, which the glass tiles pass compacts into the tile list, then takes the tile's slot, or the one a racing claimant
// took for it, and writes it into the tile's slot word. Every tile the raster writes a sums word in passes through here
// first, which keeps the words outside the listed tiles' slots zero (frame/sdf-glass-tiles.hlsli). False for a tile past
// the tiles' capacity or one the full pool has no slot for.
bool sdfGlassClaimTile(uint tile, out uint slot) {
    uint words;
    uint stride;
    uint sums;

    sdfGlassTilesRW.GetDimensions(words, stride);
    sdfGlassSumsRW.GetDimensions(sums, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint slots = sdfGlassSlotCapacity(sums);

    slot = 0u;
    if (tile >= capacity) {
        return false;
    }

    uint slotWord = sdfGlassTileSlotWord(capacity, tile);

    // A tile a claimant already holds needs neither a mark nor an atomic; the claimant marked it first.
    if (sdfGlassSlotOf(sdfGlassTilesRW[slotWord], slot)) {
        return true;
    }

    uint maskWord = sdfGlassTileMarkedWord(tile);
    uint bit = (1u << (tile & 31u));

    if ((sdfGlassTilesRW[maskWord] & bit) == 0u) {
        InterlockedOr(sdfGlassTilesRW[maskWord], bit);
    }

    uint owner = (tile + 1u);
    uint at = sdfGlassSlotStart(tile, slots);

    [loop] for (uint step = 0u; (step < slots); step++) {
        uint ownerWord = (at * SDF_GLASS_SLOT_WORDS);
        uint held = sdfGlassSumsRW[ownerWord];

        if (held == 0u) {
            InterlockedCompareExchange(sdfGlassSumsRW[ownerWord], 0u, owner, held);
        }
        if ((held == 0u) || (held == owner)) {
            slot = at;
            sdfGlassTilesRW[slotWord] = (at + 1u);
            return true;
        }
        at = (((at + 1u) == slots) ? 0u : (at + 1u));
    }
    return false;
}
// The slot of a render pixel's tile, claimed once a wave for each tile its lanes share (sdfGlassClaimTile), so a wave that
// spans several tiles claims each of them once. The caller excludes helper lanes.
bool sdfGlassClaimSlot(uint2 pixel, uint2 extent, out uint slot) {
    uint tile = sdfGlassTileOf(pixel, extent);
    bool held = false;

    slot = 0u;
    [loop] for (;;) {
        if (tile == WaveReadLaneFirst(tile)) {
            uint claimed = 0u;
            uint granted = 0u;

            if (WaveIsFirstLane()) {
                granted = (sdfGlassClaimTile(tile, claimed) ? 1u : 0u);
            }
            slot = WaveReadLaneFirst(claimed);
            held = (WaveReadLaneFirst(granted) != 0u);
            break;
        }
    }
    return held;
}
// Writes one crossing to a render pixel's sums, claiming its tile's slot first, in the form the head of this file names:
// from the opaque hit where `relative` (a draw no ray starts inside, or one a portal plane cuts), from the near plane
// otherwise. A pixel of a tile the pool holds no slot for writes nothing. The caller excludes helper lanes.
void sdfGlassAccumulate(uint2 pixel, uint2 extent, float t, float start, float opaque, bool front, float3 absorption, int material, uint draw, uint triangleIndex, bool relative) {
    bool visible = (t < opaque);
    if (relative && !visible) return;

    uint slot;

    if (!sdfGlassClaimSlot(pixel, extent, slot)) return;

    uint word = sdfGlassSumWord(slot, sdfGlassTilePlace(pixel));

    float from = (relative ? t : start);
    float to = (relative ? opaque : max(start, min(t, opaque)));
    bool positive = (relative ? front : !front);
    int distance = (int)round(to * SDF_GLASS_SUM_SCALE) - (int)round(from * SDF_GLASS_SUM_SCALE);
    uint before;

    InterlockedAdd(sdfGlassSumsRW[word], asuint(positive ? distance : -distance), before);
    if (!relative) {
        InterlockedAdd(sdfGlassSumsRW[word + SdfGlassWindingWord], asuint(front ? -1 : 1), before);
        InterlockedAdd(sdfGlassSumsRW[word + SdfGlassMaterialWord], asuint((front ? -1 : 1) * (material + 1)), before);
    }
    if (front && visible) {
        sdfGlassEnterLayer(word, max(t, 0.0), draw, triangleIndex);
    } else if (!front && (!relative || visible)) {
        InterlockedMax(sdfGlassSumsRW[(word + SdfGlassNearestBackWord)], ~asuint(max(t, 0.0)), before);
    }

    [unroll] for (uint channel = 0u; channel < 3u; channel++) {
        sdfOpticalDepthAccumulate(sdfGlassSumsRW, word + 2u + 2u * channel, from, to, positive, absorption[channel]);
    }
}
#endif
#endif
