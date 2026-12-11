// The publication of a decided candidate (sdf-sky-environment-reduce.hlsli): sdfSkyEnvironment is bound to the candidate
// map, sdfSkyEnvironmentRW to the map the views read and sdfSkyCoefficientsRW to their coefficients
// (SdfSkyEnvironmentRecorder), so one dispatch copies both planes and writes the coefficients, and the graph's barrier
// after it orders every reader behind the whole publication.
#define SDF_SKY_ENVIRONMENT_PUBLISH
#include "sdf-sky-environment-reduce.hlsli"
