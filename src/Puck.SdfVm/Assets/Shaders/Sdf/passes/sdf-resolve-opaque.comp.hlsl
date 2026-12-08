// Temporal resolve for output tiles whose render footprint holds no shown glass tile (disjoint from
// sdf-resolve-glass.comp.hlsl). Omits the glass window, glass tile-fill words and second spatial reconstruction.
#define SDF_RESOLVE_OPAQUE_ONLY
#include "sdf-resolve.comp.hlsl"
