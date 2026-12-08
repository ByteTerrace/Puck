// Lean binned plain views kernel for final-mode frames whose unshaded opaque materials carry no paints or layers.
// Omits debug views, authored shade interpreter/stamp, SDF paints/glyph atlas, and inset/weathering/flow layers.
#define SDF_VIEWS_BINNED
#define SDF_VIEWS_PROBES_SLOTS_ONLY
#define SDF_SHADE_EMPTY
#define SDF_SHADE_FINAL_ONLY
#define SDF_SHADE_OMIT_PAINTS
#define SDF_VIEWS_OMIT_MATERIALS
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-stage.hlsli"
#include "sdf-pixel-entry.hlsli"
