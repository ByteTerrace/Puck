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
// A pixel's words, SDF_GLASS_SUM_WORDS of them: the 64-bit clipped thickness (0 to 1), the RGB optical depth as
// three 64-bit sums (2 to 7), the layer list (SdfGlassLayerWord, two words an entry, low word first), the signed
// material key, the nearest back face, the winding, then the front words (SdfGlassFrontWord): the ray distance of the
// nearest visible front face and its shading and geometric normals, packed as the visibility records pack theirs.
// The raster writes every word before the front words; the glass tiles pass resolves the front words once a pixel
// (sdfGlassResolveFront, frame/sdf-glass-front.hlsli) after the raster and before any glass pass reads them, so the
// probe lookup, the reflections and the shading read the front rather than resolving it again.
//
// The sums are a pool of slots, one a tile of the render grid the frame's glass covers (SdfWorldPackage.GlassSumsWritten),
// sized by the host for the tiles the view's glass draws can cover (SdfGlassPool). The buffer holds every slot's
// SDF_GLASS_SLOT_HEADER_WORDS-word header first, densely (sdfGlassOwnerWord: its owner word, the tile that holds it plus
// one or zero while free, then a spare word), so a claim's walk reads neighbouring owners from one cache line; then each
// slot's run of its tile's pixels' sums (sdfGlassSumWord). The headers end on a 64-bit word and a run is even, so every
// pixel's layer list lies on 64-bit words. The raster claims a tile's slot as it first writes in the tile
// (sdfGlassClaimSlot) and the tile's slot word names it (frame/sdf-glass-tiles.hlsli), so the clear zeroes the owner and
// the run of each tile the last frame listed.
//
// The claim is a wait-free insertion into an open-addressed table: a tile starts at the slot its hash names and walks
// forward, taking the first free slot by a compare-exchange of its owner word from zero, or stopping at the slot it
// already owns. A slot is never freed during a frame, so every claimant of one tile stops at the same slot whichever
// order they arrive in, no claimant waits on another (a lost exchange names the winner, and the loser either shares the
// slot or walks on), and no slot is spent but by the tile that owns it. The walk is bounded (SdfGlassClaimProbes): below
// every tile the host grows the pool before the tiles its glass can cover pass half of it (SdfGlassPool), and a linear
// walk of a table at most half full runs about the natural log of its slots over 0.19 at the longest (some sixty slots in
// the largest pool), so the bound refuses a tile only while the frame's glass has outgrown the pool; a tile the walk
// refuses takes the refused slot word, so every later claimant of it stops at once; the glass tiles
// pass counts it (tiles-unslotted), and it shows no glass this frame. A pool of every tile the grid holds needs no walk:
// a tile's slot is its own number.
#ifndef FRAME_SDF_GLASS_HLSLI
#define FRAME_SDF_GLASS_HLSLI
#include "sdf-optical-depth.hlsli"
#include "sdf-glass-tiles.hlsli"

// The glass sums through the binding a kernel holds them by: the raster's and the glass tiles' upkeep's writable ones,
// the read one in every other.
#if defined(SDF_GLASS_ACCUMULATES)
#define SDF_GLASS_SUMS_READ sdfGlassSumsRW
#elif defined(SDF_GLASS_SUMS_UPKEEP)
#define SDF_GLASS_SUMS_READ sdfGlassSumsUpkeepRW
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

static const uint SdfGlassLayerWord = 8u;
static const uint SdfGlassMaterialWord = (SdfGlassLayerWord + (2u * SDF_GLASS_LAYERS));
static const uint SdfGlassNearestBackWord = (SdfGlassMaterialWord + 1u);
static const uint SdfGlassWindingWord = (SdfGlassNearestBackWord + 1u);
// The front words: the front face's ray distance (SdfGlassFrontNone where the pixel shows none), its shading normal and
// its geometric normal facing the eye.
static const uint SdfGlassFrontWord = (SdfGlassWindingWord + 1u);
static const uint SdfGlassFrontNormalWord = (SdfGlassFrontWord + 1u);
static const uint SdfGlassFrontFaceWord = (SdfGlassFrontNormalWord + 1u);
// The front distance word of a pixel with no front face: a NaN no resolved distance takes.
static const uint SdfGlassFrontNone = 0xFFFFFFFFu;
// A layer key's fields, from the low bit: the triangle (20 bits), the draw (22 bits) and the distance's code (22 bits).
// A face of a draw at index SdfGlassLayerDrawLimit or past it, or of a triangle at SdfGlassLayerTriangleLimit or past it
// within its mesh, absorbs through the sums but takes no entry, so it is shaded by no interface: a residency's first
// four million draws and a mesh's first million triangles take entries (SdfMeshRegion.MaxDraws and SdfMesh.MaxTriangles
// run to 2^24).
static const uint SdfGlassLayerTriangleBits = 20u;
static const uint SdfGlassLayerDrawBits = 22u;
static const uint SdfGlassLayerDrawLimit = ((1u << SdfGlassLayerDrawBits) - 1u);
static const uint SdfGlassLayerTriangleLimit = (1u << SdfGlassLayerTriangleBits);
// The distance code: log2 of the ray distance over [2^-10, 2^16) metres in 2^22 steps, so a code orders faces about four
// millionths of their distance apart (0.04 mm at 10 m, 0.4 mm at 100 m), and ties go to the lower draw and triangle; the
// shading pass places each face at its exact plane (frame/sdf-glass-front.hlsli). The draw and triangle fill more than
// the low word and leave the code wholly in the high one, which the decoders below read it from.
static const float SdfGlassLayerCodeLow = -10.0;
static const float SdfGlassLayerCodeOctaves = 26.0;
static const float SdfGlassLayerCodeSteps = 4194303.0;

#if (SDF_GLASS_SLOT_WORDS != (SDF_GLASS_SLOT_HEADER_WORDS + (SDF_GLASS_TILE_PIXELS * SDF_GLASS_SUM_WORDS))) || ((SDF_GLASS_SLOT_WORDS % 2) != 0) || ((SDF_GLASS_SLOT_HEADER_WORDS % 2) != 0)
#error A glass slot is its owner and spare words, then a tile's pixels' sums, every pixel's on 64-bit words.
#endif
#if (SDF_GLASS_SUM_WORDS != (14 + (2 * SDF_GLASS_LAYERS)))
#error A pixel's sums are the eight words of 64-bit sums, the layer list, three words of keys and three front words.
#endif
// The longest walk a claim takes before it refuses its tile: some twice the longest run of a half-full pool of every tile
// a 4K grid holds, sixteen cache lines of owner words.
static const uint SdfGlassClaimProbes = 128u;

// The slots a glass sums buffer of `words` words holds.
uint sdfGlassSlotCapacity(uint words) {
    return (words / SDF_GLASS_SLOT_WORDS);
}
// The slots the sums a kernel reads hold.
uint sdfGlassSlots() {
    uint words;
    uint stride;

    SDF_GLASS_SUMS_READ.GetDimensions(words, stride);
    return sdfGlassSlotCapacity(words);
}
// The owner word of a slot, in the dense run of headers.
uint sdfGlassOwnerWord(uint slot) {
    return (slot * SDF_GLASS_SLOT_HEADER_WORDS);
}
// The first sums word of the pixel at `place` of the tile `slot` holds, in a pool of `slots` slots.
uint sdfGlassSumWord(uint slots, uint slot, uint place) {
    return (((slots * SDF_GLASS_SLOT_HEADER_WORDS) + (slot * (SDF_GLASS_SLOT_WORDS - SDF_GLASS_SLOT_HEADER_WORDS))) + (SDF_GLASS_SUM_WORDS * place));
}
// The slot of the tile holding a render pixel, from its slot word; false for a pixel of a tile no slot holds, which holds
// no glass this frame.
bool sdfGlassPixelSlot(uint2 pixel, uint2 extent, out uint slot) {
    uint words;
    uint stride;

    SDF_GLASS_TILES_READ.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTileOf(pixel, extent);

    slot = 0u;
    return ((tile < capacity) && sdfGlassSlotOf(SDF_CHECKED(SDF_GLASS_TILES_READ, sdfGlassTileSlotWord(capacity, tile), SdfGlassSiteTileSlot), slot));
}
// The first sums word of a render pixel (sdfGlassPixelSlot); false for a pixel of a tile no slot holds.
bool sdfGlassPixelWord(uint2 pixel, uint2 extent, out uint word) {
    uint slot;
    bool held = sdfGlassPixelSlot(pixel, extent, slot);

    word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));
    return held;
}
// The clipped intervals' signed sum at the optical-depth distance precision, bounded to the segment being shaded.
float sdfGlassThicknessAt(uint word, float front, float opaque) {
    uint low = SDF_CHECKED(SDF_GLASS_SUMS_READ, word, SdfGlassSiteSumsThickness);
    uint high = SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + 1u), SdfGlassSiteSumsThickness);
    int64_t steps = int64_t((uint64_t(high) << 32u) | uint64_t(low));

    return clamp(float(steps) / SDF_GLASS_DEPTH_DISTANCE_SCALE, 0.0, max(opaque - front, 0.0));
}
// One 64-bit optical depth sum, its low word at `word` and its high word after it, in optical depth.
float sdfGlassDepthOf(uint word) {
    return sdfOpticalDepthOf(SDF_CHECKED(SDF_GLASS_SUMS_READ, word, SdfGlassSiteSumsDepth), SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + 1u), SdfGlassSiteSumsDepth));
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
    uint low = SDF_CHECKED(SDF_GLASS_SUMS_READ, at, SdfGlassSiteSumsLayer);
    uint high = SDF_CHECKED(SDF_GLASS_SUMS_READ, (at + 1u), SdfGlassSiteSumsLayer);
    uint keyLow = ~low;
    uint keyHigh = ~high;

    triangleIndex = (keyLow & (SdfGlassLayerTriangleLimit - 1u));
    draw = ((keyLow >> SdfGlassLayerTriangleBits) | ((keyHigh & ((1u << (SdfGlassLayerDrawBits - (32u - SdfGlassLayerTriangleBits))) - 1u)) << (32u - SdfGlassLayerTriangleBits)));

    return ((low | high) != 0u);
}
// The ray distance a held layer list entry's face was entered at, decoded from its key's distance code: the raster's
// distance to within three ten-thousandths of itself.
float sdfGlassLayerDistanceAt(uint word, uint entry) {
    uint code = ((~SDF_CHECKED(SDF_GLASS_SUMS_READ, ((word + SdfGlassLayerWord + (2u * entry)) + 1u), SdfGlassSiteSumsLayerDistance)) >> (SdfGlassLayerDrawBits + SdfGlassLayerTriangleBits - 32u));

    return exp2(((float(code) / SdfGlassLayerCodeSteps) * SdfGlassLayerCodeOctaves) + SdfGlassLayerCodeLow);
}
// The ray distance of the nearest glass back face before the opaque hit, or -1 where none lies there.
float sdfGlassNearestBackAt(uint word) {
    uint key = SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassNearestBackWord), SdfGlassSiteSumsBack);

    return ((key == 0u) ? -1.0 : asfloat(~key));
}

// A positive winding says the ray begins within a closed glass draw. For a single homogeneous medium
// the material indices on all fully traversed solids cancel, leaving the containing material.
int sdfGlassWindingAt(uint word) {
    return asint(SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassWindingWord), SdfGlassSiteSumsWinding));
}
int sdfGlassInsideMaterialAt(uint word) {
    return asint(SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassMaterialWord), SdfGlassSiteSumsMaterial)) - 1;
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
// Sets a mask's bit with one atomic, skipped where the bit already reads set.
void sdfGlassMarkBit(uint word, uint bit) {
    if ((sdfGlassTilesRW[word] & bit) == 0u) {
        InterlockedOr(sdfGlassTilesRW[word], bit);
    }
}
// Claims the slot of a tile the raster writes in on a render grid of `extent` pixels (the head of this file names the
// walk): marks the tile in the marked mask, which the glass tiles pass compacts into the tile list, then takes the tile's
// slot, or the one a racing claimant took for it, writes it into the tile's slot word and marks the tile's block, which
// the probe lookup's groups walk. Every tile the raster writes a sums word in passes through here first, which keeps the
// words outside the listed tiles' slots zero (frame/sdf-glass-tiles.hlsli). False for a tile past the tiles' capacity
// and for one the pool refused, whose slot word then says so.
bool sdfGlassClaimTile(uint tile, uint2 extent, out uint slot) {
    uint words;
    uint stride;
    uint sums;

    sdfGlassTilesRW.GetDimensions(words, stride);
    sdfGlassSumsRW.GetDimensions(sums, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint slots = sdfGlassSlotCapacity(sums);

    slot = 0u;
    if ((tile >= capacity) || (slots == 0u)) {
        return false;
    }

    uint slotWord = sdfGlassTileSlotWord(capacity, tile);
    uint named = sdfGlassTilesRW[slotWord];

    // A tile a claimant already holds or was refused needs neither a mark nor an atomic; its claimant marked it first.
    if (named == SdfGlassSlotRefused) {
        return false;
    }
    if (sdfGlassSlotOf(named, slot)) {
        return true;
    }
    sdfGlassMarkBit(sdfGlassTileMarkedWord(tile), (1u << (tile & 31u)));

    uint owner = (tile + 1u);
    // A pool of every tile the grid holds gives each tile its own number, which no other tile claims.
    bool own = (slots >= sdfGlassTileCount(extent));
    uint at = (own ? tile : sdfGlassSlotStart(tile, slots));
    uint probes = (own ? 1u : min(slots, SdfGlassClaimProbes));

    [loop] for (uint step = 0u; (step < probes); step++) {
        uint ownerWord = sdfGlassOwnerWord(at);
        uint held = sdfGlassSumsRW[ownerWord];

        if (held == 0u) {
            InterlockedCompareExchange(sdfGlassSumsRW[ownerWord], 0u, owner, held);
        }
        if ((held == 0u) || (held == owner)) {
            uint block = sdfGlassBlockOf(tile, extent);

            slot = at;
            sdfGlassTilesRW[slotWord] = (at + 1u);
            sdfGlassMarkBit(sdfGlassBlockMarkedWord(capacity, block), (1u << (block & 31u)));
            return true;
        }
        at = (((at + 1u) == slots) ? 0u : (at + 1u));
    }
    sdfGlassTilesRW[slotWord] = SdfGlassSlotRefused;
    return false;
}
// The slot of a render pixel's tile, which the lane claims for itself (sdfGlassClaimTile): every claimant of one tile stops
// at the same slot whatever order the lanes and waves arrive in, and a lane whose tile a claimant already holds reads its
// slot word and takes no atomic. No lane takes its slot from another: a wave op that reads a value out of a branch only
// some lanes took sees it only once those lanes reconverge, which neither DXIL nor SPIR-V promises, so a broadcast slot
// could reach a lane as another's or as none. The caller excludes helper lanes.
bool sdfGlassClaimSlot(uint2 pixel, uint2 extent, out uint slot) {
    return sdfGlassClaimTile(sdfGlassTileOf(pixel, extent), extent, slot);
}
// Adds one crossing's term to a channel's 64-bit optical depth sum, whose low word is the even `word`, in one atomic on
// the sums' 64-bit view, as the thickness is added; a term of zero (a clear channel, or an empty span) adds nothing and
// takes no atomic. The term is the channel's quantized absorption times the quantized span (sdfOpticalDepthTerm), which
// a reader decodes from the two words (sdfOpticalDepthOf).
void sdfGlassOpticalDepthAdd(uint word, float from, float to, bool positive, float density) {
    uint2 term = sdfOpticalDepthTerm(from, to, density, SDF_GLASS_DEPTH_DISTANCE_SCALE, SDF_GLASS_ABSORPTION_SCALE);
    uint64_t value = (((uint64_t)term.x) * ((uint64_t)term.y));

    if (value != 0u) {
        InterlockedAdd(sdfGlassLayersRW[word / 2u], (positive ? value : (uint64_t(0) - value)));
    }
}
// Writes one crossing to a render pixel's sums, claiming its tile's slot first, in the form the head of this file names:
// from the opaque hit where `relative` (a draw no ray starts inside, or one a portal plane cuts), from the near plane
// otherwise. A pixel of a tile the pool holds no slot for writes nothing. The caller excludes helper lanes.
void sdfGlassAccumulate(uint2 pixel, uint2 extent, float t, float start, float opaque, bool front, float3 absorption, int material, uint draw, uint triangleIndex, bool relative) {
    bool visible = (t < opaque);
    if (relative && !visible) return;

    uint slot;

    if (!sdfGlassClaimSlot(pixel, extent, slot)) return;

    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));

    float from = (relative ? t : start);
    float to = (relative ? opaque : max(start, min(t, opaque)));
    bool positive = (relative ? front : !front);
    uint64_t distance = sdfOpticalDepthSpan(from, to, SDF_GLASS_DEPTH_DISTANCE_SCALE);
    uint before;

    if (distance != 0u) {
        InterlockedAdd(sdfGlassLayersRW[word / 2u], (positive ? distance : (uint64_t(0) - distance)));
    }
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
        sdfGlassOpticalDepthAdd(word + 2u + 2u * channel, from, to, positive, absorption[channel]);
    }
}
#endif
#endif
