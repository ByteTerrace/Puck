// The candidate map's coefficients (sdf-sky-environment-reduce.hlsli), which the residency's environment producer copies
// back to the host for its decision: sdfSkyEnvironment is bound to the candidate map the candidate pass just wrote
// (sdf-sky-environment.comp.hlsl) and sdfSkyCoefficientsRW to the candidate's coefficients (SdfSkyEnvironmentRecorder).
#include "sdf-sky-environment-reduce.hlsli"
