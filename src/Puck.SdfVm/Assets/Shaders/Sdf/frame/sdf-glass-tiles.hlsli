// The glass tiles (SdfWorldPackage.GlassTiles): the 8 by 8 tiles of the render grid the glass raster wrote sums in this
// frame, the slot of the glass pool each holds, and the ones of them that show glass. The buffer's words:
// - [0, SDF_GLASS_TILE_HEADER_WORDS): the header, word 0 the tiles listed and word 1 the blocks listed;
// - then `capacity` words for the marked mask, one bit a tile the raster wrote sums in, from the low bit of the first
//   word (the first ceil(capacity / 32) words hold it);
// - then `capacity` words for the shown mask, laid out alike: the listed tiles the shading pass found glass in;
// - then `capacity` words for the tile list, each marked tile once, in increasing tile order (the glass tiles pass
//   compacts the marked mask, passes/sdf-glass-tiles.comp.hlsl), so the shading pass's groups walk the screen in
//   raster order and the groups running together share what neighbouring pixels read;
// - then `capacity` words for each tile's slot word: zero for a tile no slot holds, SdfGlassSlotRefused for one whose
//   claim the pool refused this frame, else its slot in the glass pool plus one, which the raster writes as it claims
//   the slot (frame/sdf-glass.hlsli, sdfGlassClaimTile);
// - then `capacity` words for each tile's previous slot word: the slot word the clear found for the tile as it cleared
//   the frame before's listed tiles, which names the tile's run in the history the glass probe lookup reads. A tile the
//   frame before did not list keeps an older frame's word, which the history's entries answer as any stale entry is
//   answered (passes/sdf-probe-history.hlsli);
// - then `capacity` words for the block mask, a bit a block of SDF_GLASS_BLOCK_TILES by SDF_GLASS_BLOCK_TILES tiles (a
//   group of the glass probe lookup) holding a tile the raster claimed a slot for, numbered row-major over the grid's
//   blocks (sdfGlassBlockOf), a block's number never past its first tile's;
// - then `capacity` words for the block list, each marked block once, in increasing order.
// `capacity` comes from the bound buffer's length (sdfGlassTileCapacity, the twin of SdfWorldPackage.GlassTileCapacity),
// so the layout is the allocation's whatever extent records into it, a list a frame left reads the same next frame, and
// the tables' dummy, which a reader binds in a frame whose glass passes did not run, holds no tile.
// A tile is numbered row-major over the render grid's tiles at the recording's extent (sdfGlassTileOf). The glass pool
// (the sums, the glass image and the probe lookup's records and history) holds a slot for each tile the frame's glass
// covers, at the slot the tile's slot word names, so a tile's run in each is contiguous.
// Invariants the passes keep, each at one door:
// - every slot word outside the listed tiles is zero, and every sums word of a slot no listed tile holds is zero (the
//   clear zeroes the listed tiles' slots and slot words before the raster; the raster marks a tile before it claims a
//   slot for it, sdfGlassClaimTile; the tiles pass lists every marked tile, and only the raster and the clear write the
//   marked mask and the slot words);
// - after the shading pass, a tile is shown only if it holds a slot whose glass image and sky filter hold every pixel of
//   it (the shading pass sets or clears the shown bit of every listed tile by its own group's answer and writes both for
//   every pixel of a tile it shows, passes/sdf-glass-stage.hlsli, and the clear leaves no tile shown), so a reader that
//   finds a tile shown reads the glass image there and the lit image views wrote everywhere else (sdfGlassTileShownSlot).
#ifndef FRAME_SDF_GLASS_TILES_HLSLI
#define FRAME_SDF_GLASS_TILES_HLSLI
#include "../isa/sdf-render.hlsli"
#include "Shared/half-code.hlsli"
#include "sdf-glass-bounds.hlsli"
#include "sdf-glass-sky-filter.hlsli"

#define SDF_GLASS_TILE_EDGE SDF_VISIBILITY_GROUP_EDGE
#define SDF_GLASS_TILE_PIXELS (SDF_GLASS_TILE_EDGE * SDF_GLASS_TILE_EDGE)
// The tiles a side of a block: the pixels a side of a glass probe lookup group (SDF_VISIBILITY_GROUP_EDGE cells of
// SDF_VIEWS_PROBE_RATE pixels), so a listed block is one group's cells.
#define SDF_GLASS_BLOCK_TILES ((SDF_VISIBILITY_GROUP_EDGE * SDF_VIEWS_PROBE_RATE) / SDF_GLASS_TILE_EDGE)
#if ((SDF_GLASS_BLOCK_TILES * SDF_GLASS_TILE_EDGE) != (SDF_VISIBILITY_GROUP_EDGE * SDF_VIEWS_PROBE_RATE)) || ((SDF_GLASS_TILE_EDGE % SDF_VIEWS_PROBE_RATE) != 0)
#error A glass probe lookup group covers whole tiles, and a tile whole cells.
#endif
// The glass image's words a pixel: two for its colour, one for its sky filter, then two for what its glass does to what
// lies behind it (sdfGlassThroughPack).
static const uint SdfGlassImagePixelWords = 5u;
#if SDF_GLASS_IMAGE_SLOT_WORDS != (5 * SDF_GLASS_TILE_PIXELS)
#error A glass image slot holds two colour words, a sky filter word and two through words a pixel.
#endif
// The widest the glass's frost blurs what lies behind it, in render pixels: the glass pass's blur and the through words
// both stop there.
static const float SdfGlassFrostMaxPixels = 24.0;
// The slot word of a tile whose claim the pool refused this frame: every later claimant of the tile stops at once, and
// every reader finds no slot (sdfGlassSlotOf). The clear zeroes it with the frame's other slot words.
static const uint SdfGlassSlotRefused = 0xFFFFFFFFu;

// The tiles a glass tiles buffer of `words` words lays out.
uint sdfGlassTileCapacity(uint words) {
    return ((words > SDF_GLASS_TILE_HEADER_WORDS) ? ((words - SDF_GLASS_TILE_HEADER_WORDS) / SDF_GLASS_TILE_WORDS) : 0u);
}
// The tiles across a render grid of `extent` pixels.
uint sdfGlassTilesAcross(uint2 extent) {
    return ((extent.x + (SDF_GLASS_TILE_EDGE - 1u)) / SDF_GLASS_TILE_EDGE);
}
// The tiles of a render grid of `extent` pixels.
uint sdfGlassTileCount(uint2 extent) {
    return (sdfGlassTilesAcross(extent) * ((extent.y + (SDF_GLASS_TILE_EDGE - 1u)) / SDF_GLASS_TILE_EDGE));
}
// The number of the tile holding a render pixel.
uint sdfGlassTileOf(uint2 pixel, uint2 extent) {
    return (((pixel.y / SDF_GLASS_TILE_EDGE) * sdfGlassTilesAcross(extent)) + (pixel.x / SDF_GLASS_TILE_EDGE));
}
// A pixel's place in its tile, row-major.
uint sdfGlassTilePlace(uint2 pixel) {
    return (((pixel.y % SDF_GLASS_TILE_EDGE) * SDF_GLASS_TILE_EDGE) + (pixel.x % SDF_GLASS_TILE_EDGE));
}
// The render pixel at a place of a tile.
uint2 sdfGlassTilePixel(uint tile, uint place, uint2 extent) {
    uint across = sdfGlassTilesAcross(extent);

    return ((uint2((tile % across), (tile / across)) * SDF_GLASS_TILE_EDGE) + uint2((place % SDF_GLASS_TILE_EDGE), (place / SDF_GLASS_TILE_EDGE)));
}
// The words each mask uses for a buffer of `capacity` tiles.
uint sdfGlassTileMaskWords(uint capacity) {
    return ((capacity + 31u) / 32u);
}
// The word of each region holding a tile's bit or entry, for a buffer of `capacity` tiles.
uint sdfGlassTileMarkedWord(uint tile) {
    return (SDF_GLASS_TILE_HEADER_WORDS + (tile >> 5u));
}
uint sdfGlassTileShownWord(uint capacity, uint tile) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + capacity) + (tile >> 5u));
}
uint sdfGlassTileListWord(uint capacity, uint entry) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + (2u * capacity)) + entry);
}
uint sdfGlassTileSlotWord(uint capacity, uint tile) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + (3u * capacity)) + tile);
}
uint sdfGlassTilePreviousWord(uint capacity, uint tile) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + (4u * capacity)) + tile);
}
uint sdfGlassBlockMarkedWord(uint capacity, uint block) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + (5u * capacity)) + (block >> 5u));
}
uint sdfGlassBlockListWord(uint capacity, uint entry) {
    return ((SDF_GLASS_TILE_HEADER_WORDS + (6u * capacity)) + entry);
}
// The header's counts: the tiles listed, and the blocks listed.
static const uint SdfGlassTilesListedWord = 0u;
static const uint SdfGlassBlocksListedWord = 1u;
// The slot a tile's slot word names, false for a tile no slot holds and for one whose claim the pool refused.
bool sdfGlassSlotOf(uint slotWord, out uint slot) {
    slot = (slotWord - 1u);
    SDF_GLASS_BOUNDS_SLOT(slot);
    return ((slotWord != 0u) && (slotWord != SdfGlassSlotRefused));
}
// The blocks across a render grid of `extent` pixels, and the block holding a tile, numbered row-major over the blocks.
uint sdfGlassBlocksAcross(uint2 extent) {
    return ((sdfGlassTilesAcross(extent) + (SDF_GLASS_BLOCK_TILES - 1u)) / SDF_GLASS_BLOCK_TILES);
}
uint sdfGlassBlockOf(uint tile, uint2 extent) {
    uint across = sdfGlassTilesAcross(extent);

    return ((((tile / across) / SDF_GLASS_BLOCK_TILES) * sdfGlassBlocksAcross(extent)) + ((tile % across) / SDF_GLASS_BLOCK_TILES));
}
// The first render pixel of a block.
uint2 sdfGlassBlockPixel(uint block, uint2 extent) {
    uint across = sdfGlassBlocksAcross(extent);

    return (uint2((block % across), (block / across)) * (SDF_GLASS_BLOCK_TILES * SDF_GLASS_TILE_EDGE));
}
// The words the clear zeroes, numbered from zero (SdfWorldPackage.GlassTileClearWords): the header, then the used words of
// the marked mask, those of the shown mask, then those of the block mask; the buffer's word for each.
uint sdfGlassTileClearWords(uint capacity) {
    return (SDF_GLASS_TILE_HEADER_WORDS + (3u * sdfGlassTileMaskWords(capacity)));
}
uint sdfGlassTileClearWord(uint capacity, uint index) {
    uint maskWords = sdfGlassTileMaskWords(capacity);
    uint marked = (SDF_GLASS_TILE_HEADER_WORDS + maskWords);

    if (index < marked) { return index; }
    if (index < (marked + maskWords)) { return ((SDF_GLASS_TILE_HEADER_WORDS + capacity) + (index - marked)); }
    return ((SDF_GLASS_TILE_HEADER_WORDS + (5u * capacity)) + (index - (marked + maskWords)));
}
// The first word of the pixel at `place` of a slot in a storage the glass pool holds `words` words a pixel of every slot
// in (SdfWorldPackage.PerGlassSlot): the one addressing every per-pixel storage of the pool shares, so a pixel's words of
// each lie in its tile's run.
uint sdfGlassSlotPixelWord(uint slot, uint place, uint words) {
    return (((slot * SDF_GLASS_TILE_PIXELS) + place) * words);
}
// A glass image pixel's words: its colour, two words of halves (puckPackHalf4, as the lit image's half-float texel), then
// its sky filter.
uint sdfGlassImageColorWord(uint slot, uint place) {
    return sdfGlassSlotPixelWord(slot, place, SdfGlassImagePixelWords);
}
uint sdfGlassImageFilterWord(uint slot, uint place) {
    return (sdfGlassSlotPixelWord(slot, place, SdfGlassImagePixelWords) + 2u);
}
uint sdfGlassImageThroughWord(uint slot, uint place) {
    return (sdfGlassSlotPixelWord(slot, place, SdfGlassImagePixelWords) + 3u);
}
// What the glass a render pixel shows does to what lies behind it, which the composite shows a particle behind that glass
// through: the ray distance the glass starts at, zero where the pixel shows none; the offset, in render pixels, from the
// pixel's centre to where its refraction sends the ray; the radius its frost blurs over, in render pixels; and the share
// of each channel it passes, the glass's sky filter at its full strength.
struct SdfGlassThrough {
    float front;
    float2 offset;
    float frost;
    float3 transmission;
};
// The through words: the offset as two halves, then the start distance as a half, the frost over SdfGlassFrostMaxPixels
// and the transmission's largest channel (which scales the sky filter's normalized channels back) eight bits each.
uint2 sdfGlassThroughPack(float front, float2 offset, float frost, float most) {
    uint frostSteps = uint(round(saturate(frost / SdfGlassFrostMaxPixels) * 255.0));
    uint mostSteps = uint(round(saturate(most) * 255.0));

    return uint2((f32tof16(offset.x) | (f32tof16(offset.y) << 16u)), (f32tof16(max(front, 0.0)) | (frostSteps << 16u) | (mostSteps << 24u)));
}
// Whether the glass tiles show the tile of a render pixel, and its slot in the glass pool where they do: the glass image
// and the sky filter hold that pixel. False for a pixel past the buffer's capacity, which the tables' dummy is for every
// pixel.
bool sdfGlassTileShownSlot(StructuredBuffer<uint> tiles, uint2 pixel, uint2 extent, out uint slot) {
    uint words;
    uint stride;

    tiles.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTileOf(pixel, extent);

    slot = 0u;
    return ((tile < capacity) && (((tiles[sdfGlassTileShownWord(capacity, tile)] >> (tile & 31u)) & 1u) != 0u) &&
        sdfGlassSlotOf(tiles[sdfGlassTileSlotWord(capacity, tile)], slot));
}
// The render grid's colour at a pixel the glass tiles show (sdfGlassTileShownSlot): the glass image's.
float4 sdfGlassImageColor(StructuredBuffer<uint> image, uint slot, uint2 pixel) {
    uint word = sdfGlassImageColorWord(slot, sdfGlassTilePlace(pixel));

    return puckUnpackHalf4(uint2(image[word], image[(word + 1u)]));
}
// The sky filter word of a render pixel whose tile the glass tiles show, or zero for any other.
uint sdfGlassTileFilter(StructuredBuffer<uint> tiles, StructuredBuffer<uint> image, uint2 pixel, uint2 extent) {
    uint slot;

    return (sdfGlassTileShownSlot(tiles, pixel, extent, slot) ? image[sdfGlassImageFilterWord(slot, sdfGlassTilePlace(pixel))] : 0u);
}
// The ray distance the glass of a render pixel starts at, zero where it shows none or the tiles do not show its tile.
float sdfGlassTileFront(StructuredBuffer<uint> tiles, StructuredBuffer<uint> image, uint2 pixel, uint2 extent) {
    uint slot;

    return (sdfGlassTileShownSlot(tiles, pixel, extent, slot) ? f16tof32(image[sdfGlassImageThroughWord(slot, sdfGlassTilePlace(pixel)) + 1u] & 0xFFFFu) : 0.0);
}
// What the glass of a render pixel whose tile the glass tiles show does to what lies behind it; false for a pixel that
// shows no glass, and for one of a tile the tiles do not show.
bool sdfGlassTileThrough(StructuredBuffer<uint> tiles, StructuredBuffer<uint> image, uint2 pixel, uint2 extent, out SdfGlassThrough through) {
    uint slot;

    through = (SdfGlassThrough)0;
    if (!sdfGlassTileShownSlot(tiles, pixel, extent, slot)) { return false; }

    uint place = sdfGlassTilePlace(pixel);
    uint word = sdfGlassImageThroughWord(slot, place);
    uint rest = image[word + 1u];

    through.front = f16tof32(rest & 0xFFFFu);
    if (!(through.front > 0.0)) { return false; }

    uint offset = image[word];

    through.offset = float2(f16tof32(offset & 0xFFFFu), f16tof32(offset >> 16u));
    through.frost = ((float((rest >> 16u) & 0xFFu) / 255.0) * SdfGlassFrostMaxPixels);
    through.transmission = (sdfGlassSkyFilterChannels(image[sdfGlassImageFilterWord(slot, place)]) * (float(rest >> 24u) / 255.0));
    return true;
}
// Whether the glass tiles list any tile this frame: false for the tables' dummy and for a frame whose glass covers
// nothing, which a reader checks once before it asks of any pixel.
bool sdfGlassTilesListAny(StructuredBuffer<uint> tiles) {
    uint words;
    uint stride;

    tiles.GetDimensions(words, stride);
    return ((sdfGlassTileCapacity(words) > 0u) && (tiles[SdfGlassTilesListedWord] != 0u));
}
// Whether an 8x8 output tile starting at `first` can touch any shown glass tile across any sub-pixel jitter in
// [-0.5, +0.5] and reach <= 2. Jitter- and rate-independent so ResolveOpaque, ResolveGlass and Composite share one
// exact partition without copying opaque pixels into the glass lit image.
bool sdfGlassOutputTileActive(StructuredBuffer<uint> tiles, uint2 first, uint2 extent, uint2 render) {
    uint words;
    uint stride;

    tiles.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tileCount = sdfGlassTileCount(render);

    if ((capacity < tileCount) || (tiles[SdfGlassTilesListedWord] == 0u)) {
        return false;
    }

    float2 scale = (float2(render) / float2(extent));
    float2 center = ((float2(first) + 0.5) * scale);
    float2 centerLast = ((float2(first + 7u) + 0.5) * scale);
    int2 lo = (int2(floor(center - (0.5 + (1.0 / 32.0)))) - 2);
    int2 hi = (int2(floor(centerLast + (0.5 + (1.0 / 32.0)))) + 2);
    int2 last = (int2(render) - 1);
    uint2 tMin = (uint2(clamp(lo, int2(0, 0), last)) / SDF_GLASS_TILE_EDGE);
    uint2 tMax = (uint2(clamp(hi, int2(0, 0), last)) / SDF_GLASS_TILE_EDGE);
    uint across = sdfGlassTilesAcross(render);

    [loop] for (uint ty = tMin.y; (ty <= tMax.y); ty++) {
        [loop] for (uint tx = tMin.x; (tx <= tMax.x); tx++) {
            uint tile = ((ty * across) + tx);

            if (((tiles[sdfGlassTileShownWord(capacity, tile)] >> (tile & 31u)) & 1u) != 0u) {
                return true;
            }
        }
    }
    return false;
}
#endif
