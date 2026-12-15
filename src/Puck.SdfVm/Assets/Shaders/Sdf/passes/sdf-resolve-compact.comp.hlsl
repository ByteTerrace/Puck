// Same pass layout and jitter cadence as the full resolve. The graph binds the smaller stationary windows.
#include "../isa/sdf-render.hlsli"
#undef SDF_TEMPORAL_PERIOD
#undef SDF_HISTORY_WINDOW_WORDS
#undef SDF_GLASS_WINDOW_SLOT_WORDS
#define SDF_TEMPORAL_PERIOD 4u
#define SDF_HISTORY_WINDOW_WORDS (SDF_TEMPORAL_PERIOD + 2u)
#define SDF_GLASS_WINDOW_SLOT_WORDS (1u + ((SDF_TEMPORAL_PERIOD + (SDF_TEMPORAL_PERIOD / 2u) + 1u) * 64u))
#include "sdf-resolve.comp.hlsl"
