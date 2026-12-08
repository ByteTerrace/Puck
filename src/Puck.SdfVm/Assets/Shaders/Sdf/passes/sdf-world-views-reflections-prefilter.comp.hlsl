// Screen-space reflection step 0: history colour mip prefilter (32x32 output block per 8x8 group).
// Compiled separately from trace and reconstruct so each stage keeps minimal registers and shared memory.
#define SDF_REFLECT_STEP 0
#include "sdf-world-views-reflections.comp.hlsl"
