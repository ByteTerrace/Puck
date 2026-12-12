// The group memory of a views tile: one array of words that a kernel deciding its 8x8 tile itself (the views filter pass,
// and an unsplit views kernel) lends to each of its phases in turn, so the group holds the largest phase's words rather
// than every phase's at once. Group memory is what bounds how many of these groups an SM keeps resident, and each phase
// is dead before the next begins:
//
// - the edge search (sdfViewsSearchEdges): the tile of the group's pixels with the search's reach of apron on every side,
//   four words an entry, then the line masks, a flag for any seed and one row result per interior column;
// - the filter (sdfViewsFilter): the window its 4x4 taps read, the group's pixels with two before and one after,
//   as positions with occlusion, normals, and K and tint words;
// - the light lists (sdfViewsTileLights): the near and far cluster lists, which an unsplit kernel's light walk reads to
//   the end.
//
// Every phase that writes the array ends at a group barrier after its last read, so the next phase may write at once;
// only those phases name the array.
#ifndef PASSES_SDF_VIEWS_TILE_HLSLI
#define PASSES_SDF_VIEWS_TILE_HLSLI

#ifdef SDF_VIEWS_QUARTER
#define SDF_LIGHT_TILES_PER_GROUP SDF_SHADE_QUARTER_TILES
#define SDF_LIGHT_TILE_LANES 16u
#else
#define SDF_LIGHT_TILES_PER_GROUP 1u
#define SDF_LIGHT_TILE_LANES 64u
#endif
static uint sdfViewsTileSlot = 0u;
static bool sdfViewsTileActive = true;
#define SDF_VIEWS_TILE_LANES (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)

// The edge search's tile and its seeds' masks: each line of the tile (a row, then a column) holds one mask a class of the
// pairs along it that jump, bit i for the pair of entries i and i + 1 (sdf-views-filter.hlsli).
#define SDF_VIEWS_EDGE_TILE_EDGE (SDF_VISIBILITY_GROUP_EDGE + (2u * SDF_EDGE_REACH))
#define SDF_VIEWS_EDGE_TILE_ENTRIES (SDF_VIEWS_EDGE_TILE_EDGE * SDF_VIEWS_EDGE_TILE_EDGE)
#define SDF_VIEWS_EDGE_ENTRY_WORDS 4u
#define SDF_VIEWS_EDGE_WORDS 6u
#define SDF_VIEWS_EDGE_MASKS ((2u * SDF_VIEWS_EDGE_TILE_EDGE) * SDF_VIEWS_EDGE_WORDS)
#define SDF_VIEWS_EDGE_MASK_BASE (SDF_VIEWS_EDGE_ENTRY_WORDS * SDF_VIEWS_EDGE_TILE_ENTRIES)
#define SDF_VIEWS_EDGE_SEEDED_WORD (SDF_VIEWS_EDGE_MASK_BASE + SDF_VIEWS_EDGE_MASKS)
#define SDF_VIEWS_EDGE_ROWS_BASE (SDF_VIEWS_EDGE_SEEDED_WORD + 1u)
#define SDF_VIEWS_EDGE_PHASE_WORDS (SDF_VIEWS_EDGE_ROWS_BASE + (SDF_VIEWS_EDGE_TILE_EDGE * SDF_VISIBILITY_GROUP_EDGE))
// The seeding gives each lane a run of one column's entries, the tile's columns across the group's lanes.
#define SDF_VIEWS_EDGE_SEED_ROWS (SDF_VIEWS_EDGE_TILE_ENTRIES / SDF_VIEWS_TILE_LANES)
#if ((SDF_VIEWS_TILE_LANES % SDF_VIEWS_EDGE_TILE_EDGE) != 0) || ((SDF_VIEWS_EDGE_TILE_ENTRIES % SDF_VIEWS_TILE_LANES) != 0)
#error The edge search's seeding gives each lane a whole run of one column's entries.
#endif

// The filter's window: a position and occlusion word (four words) an entry, then its decoded normal and shadows (five
// words) (sdfViewsFilterLoad).
// The compact tile's four centres span seven positions, so their taps cover ten.
#ifdef SDF_VIEWS_QUARTER
#define SDF_VIEWS_FILTER_WINDOW_EDGE (SDF_VISIBILITY_GROUP_EDGE + 2u)
#else
#define SDF_VIEWS_FILTER_WINDOW_EDGE (SDF_VISIBILITY_GROUP_EDGE + 3u)
#endif
#define SDF_VIEWS_FILTER_WINDOW_ENTRIES (SDF_VIEWS_FILTER_WINDOW_EDGE * SDF_VIEWS_FILTER_WINDOW_EDGE)
#define SDF_VIEWS_FILTER_REST_BASE (4u * SDF_VIEWS_FILTER_WINDOW_ENTRIES)
#define SDF_VIEWS_FILTER_REST_WORDS 5u
#define SDF_VIEWS_FILTER_PHASE_WORDS ((4u + SDF_VIEWS_FILTER_REST_WORDS) * SDF_VIEWS_FILTER_WINDOW_ENTRIES)

// The light lists: the near list, then the far list.
#define SDF_VIEWS_LIGHT_PHASE_WORDS (2u * SDF_MAX_CLUSTER_LIGHTS)

#define SDF_VIEWS_TILE_MAX(a, b) (((a) > (b)) ? (a) : (b))
#define SDF_VIEWS_TILE_WORDS SDF_VIEWS_TILE_MAX(SDF_VIEWS_EDGE_PHASE_WORDS, SDF_VIEWS_TILE_MAX(SDF_VIEWS_FILTER_PHASE_WORDS, SDF_VIEWS_LIGHT_PHASE_WORDS))

#if defined(SDF_VIEWS_PASS) && !defined(SDF_VIEWS_BINNED)
#ifdef SDF_VIEWS_QUARTER
// There is no edge search in this kernel. The lists reuse the windows after their last barrier.
groupshared uint sdfViewsWindows[SDF_LIGHT_TILES_PER_GROUP][SDF_VIEWS_FILTER_PHASE_WORDS];
#define sdfViewsTile sdfViewsWindows[sdfViewsTileSlot]
#else
groupshared uint sdfViewsTile[SDF_VIEWS_TILE_WORDS];
#endif
#endif

#endif
