// Temporal resolve restricted to output tiles whose render footprint touches a shown glass tile (disjoint from
// sdf-resolve-opaque.comp.hlsl). Keeps the pooled glass window while matching ResolveOpaque's window-free opaque history.
#define SDF_RESOLVE_GLASS_ONLY
#define SDF_RESOLVE_NO_WINDOW
#include "sdf-resolve.comp.hlsl"
