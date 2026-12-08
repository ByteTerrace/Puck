// Lean final-frame composite (SdfKernel.CompositeFinal): omits bounded-volume integration, editor grid, field view,
// geometry-only and debug sky-cost paths so normal frames run without volume-cull barriers or register spill.
#define SDF_COMPOSITE_LEAN
#include "sdf-composite.comp.hlsl"
