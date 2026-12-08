// Sky-free lean final-frame composite (SdfKernel.CompositeSurface): omits procedural sky kind modules, bounded
// volumes, editor grid, field view and debug paths, evaluates summarized field runs, analytic discs and tile-corner
// bilinear atmosphere in 8x8 groups, and appends remaining sky tiles to the indirect list for sdf-composite-final.
#define SDF_COMPOSITE_LEAN
#define SDF_COMPOSITE_SURFACE_ONLY
#include "sdf-composite.comp.hlsl"
