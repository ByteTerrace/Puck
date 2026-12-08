// Temporal resolve restricted to output tiles whose render footprint touches a shown glass tile (disjoint from
// sdf-resolve-opaque.comp.hlsl).
#define SDF_RESOLVE_GLASS_ONLY
#include "sdf-resolve.comp.hlsl"
