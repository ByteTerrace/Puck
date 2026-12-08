// Screen-space reflection step 1: per-cell mirror ray march through the depth pyramid.
// Compiled separately from prefilter and reconstruct so each stage runs without uber-kernel register pressure or LDS.
#define SDF_REFLECT_STEP 1
#include "sdf-world-views-reflections.comp.hlsl"
