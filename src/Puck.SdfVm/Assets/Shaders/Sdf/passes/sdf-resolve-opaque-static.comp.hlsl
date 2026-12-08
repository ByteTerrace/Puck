// Lean static-camera temporal resolve for unmoved, unreactive, glass-free 8x8 output tiles (SdfKernel.ResolveOpaqueStatic).
// Omits sdfPreviousPoint, skin/bend/displacement reprojection, bilinear history sampling, and 16-tap spatial
// reconstruction to cut register pressure and boost SM occupancy; appends glass tiles and moving/reactive opaque tiles
// into historyWindowRW for indirect dispatch of ResolveOpaque and ResolveGlass.
#define SDF_RESOLVE_OPAQUE_ONLY
#define SDF_RESOLVE_NO_WINDOW
#define SDF_RESOLVE_OPAQUE_STATIC
#include "sdf-resolve.comp.hlsl"
