// Indirect fallback final-frame composite (SdfKernel.CompositeFinal): runs only on 8x8 tiles deferred by
// sdf-composite-surface.comp.hlsl (bounded-volume intersections with bit 31 set, or uncovered tiles holding stars,
// panels, infinity views, textured discs, or unsummarized sky edges).
#define SDF_COMPOSITE_LEAN
#define SDF_COMPOSITE_SKY_INDIRECT
#define SDF_COMPOSITE_WITH_VOLUMES
#include "sdf-composite.comp.hlsl"
