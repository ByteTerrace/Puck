// The sky's field runs, one invocation a field-grid texel: evaluated only where its complete lit footprint or its one-pixel
// border is not wholly covered by the color views wrote, the dilation that keeps every texel the composite reads beside
// an edge evaluated. The stack's lowest field run, when it opens with one, composes over nothing, so it writes its offset
// alone (skyBaseRW, black when the stack opens with a point layer); each upper field run writes its scale and offset as
// six half floats across the upper images (skyUpper0RW to skyUpper2RW), only as many as the stack has upper runs
// (sdfSky[0].UpperRuns). The base's alpha says whether the texel was evaluated: a pixel views covers, with all its
// neighbours, evaluates nothing and writes a zero base, and a debug view draws its own pixels, so its sky evaluates
// nothing. Each layer counts its own evaluations in its detail row, each run its texels written in its run's row, and
// an unevaluated pixel its zero base in the plain row.
#include "sdf-sky-pass.hlsli"

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (all(id.xy < passGroup.skyFieldExtent)) {
        bool seen = false;

        // Include the complete lit footprint and its one-pixel border. A reduced field texel cannot hide an
        // uncovered lit sample at an edge, including an odd-sized final footprint.
        int2 first = int2((id.xy * passGroup.imageExtent) / passGroup.skyFieldExtent) - 1;
        int2 last = int2(((id.xy + 1u) * passGroup.imageExtent + passGroup.skyFieldExtent - 1u) / passGroup.skyFieldExtent);
        [loop] for (int y = first.y; (y <= last.y) && !seen; y++) {
            [loop] for (int x = first.x; (x <= last.x) && !seen; x++) {
                uint2 pixel = uint2(clamp(int2(x, y), int2(0, 0), int2(passGroup.imageExtent) - 1));
                seen = (sdfSkyPassRenderLit(pixel).a < 1.0);
            }
        }

        if (seen && (sdfDebugComposesFinal(passGroup.debugMode) || (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST))) {
            float3 direction = cameraRayDirection(sdfSkyPassView(), (float2(id.xy) + 0.5) / float2(passGroup.skyFieldExtent));
            uint upper = min(sdfSky[0].UpperRuns, SDF_SKY_MAX_UPPER_FIELD_RUNS);
            float3 base;
            SdfSkyUpperRuns runs;

            sdfSkyFieldRuns(direction, base, runs);
            skyBaseRW[id.xy] = float4(((passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST) ? sdfSkyCost : base), 1.0);
            puckCountDetail(0u, 0u, 1u, 0u, 0u, 0u);
            if (upper > 0u) {
                skyUpper0RW[id.xy] = float4(runs.s0, runs.o0.x);
                skyUpper1RW[id.xy] = float4(runs.o0.yz, runs.s1.xy);
                puckCountDetail(1u, 0u, 2u, 0u, 0u, 0u);
                if (upper > 1u) {
                    skyUpper2RW[id.xy] = float4(runs.s1.z, runs.o1);
                    puckCountDetail(2u, 0u, 1u, 0u, 0u, 0u);
                }
            }
        } else {
            skyBaseRW[id.xy] = float4(0.0, 0.0, 0.0, 0.0);
            sdfWorkTexels = 1u;
        }
    }

    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
