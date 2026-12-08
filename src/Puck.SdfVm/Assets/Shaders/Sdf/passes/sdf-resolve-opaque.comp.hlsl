// Temporal resolve for output tiles whose render footprint holds no shown glass tile (disjoint from
// sdf-resolve-glass.comp.hlsl). Omits the glass window, glass tile-fill words, second spatial reconstruction, and
// per-phase stationary window traffic (unclipped stationary EMA preserves sub-pixel detail at lower DRAM bandwidth).
#define SDF_RESOLVE_OPAQUE_ONLY
#define SDF_RESOLVE_NO_WINDOW
#include "sdf-resolve.comp.hlsl"
