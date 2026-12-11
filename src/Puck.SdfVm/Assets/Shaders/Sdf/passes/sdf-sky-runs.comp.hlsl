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

// The render pixels a texel reads the coverage of: its complete lit footprint and its one-pixel border, both ends
// included. A reduced field texel cannot hide an uncovered lit sample at an edge, including an odd-sized final footprint.
int2 sdfSkyRunsFirst(uint2 texel) {
    return (int2((texel * passGroup.imageExtent) / passGroup.skyFieldExtent) - 1);
}
int2 sdfSkyRunsLast(uint2 texel) {
    return int2((((texel + 1u) * passGroup.imageExtent) + passGroup.skyFieldExtent - 1u) / passGroup.skyFieldExtent);
}
// Whether the render pixel at a position, clamped to the grid, is not wholly covered by the color views wrote.
bool sdfSkyRunsOpen(int2 position) {
    return (sdfSkyPassRenderLit(uint2(clamp(position, int2(0, 0), (int2(passGroup.imageExtent) - 1)))).a < 1.0);
}

// The group's texels read overlapping footprints, so the group reads each render pixel of their union once: a row of
// bits a row of the union, a bit set where the pixel is open (sdfSkyRunsOpen), at most SdfSkyRunsRows rows of 32 pixels,
// which the full and the ceil-half field grids' groups need at most 11 and 19 of. A group whose union is larger reads
// each texel's footprint itself.
static const uint SdfSkyRunsRows = 32u;
groupshared uint sdfSkyRunsOpenRows[SdfSkyRunsRows];

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint lane : SV_GroupIndex) {
    int2 unionFirst = sdfSkyRunsFirst(groupId.xy * 8u);
    int2 unionSize = ((sdfSkyRunsLast((groupId.xy * 8u) + 7u) - unionFirst) + 1);
    bool pooled = all(unionSize <= int2(32, (int)SdfSkyRunsRows));

    if (pooled) {
        if (lane < SdfSkyRunsRows) {
            sdfSkyRunsOpenRows[lane] = 0u;
        }
        GroupMemoryBarrierWithGroupSync();
        [loop] for (uint pixel = lane; pixel < (32u * (uint)unionSize.y); pixel += 64u) {
            int2 local = int2((int)(pixel % 32u), (int)(pixel / 32u));

            if (all(local < unionSize) && sdfSkyRunsOpen(unionFirst + local)) {
                InterlockedOr(sdfSkyRunsOpenRows[local.y], (1u << (uint)local.x));
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (all(id.xy < passGroup.skyFieldExtent)) {
        bool seen = false;
        int2 first = sdfSkyRunsFirst(id.xy);
        int2 last = sdfSkyRunsLast(id.xy);

        if (pooled) {
            uint2 from = (uint2)(first - unionFirst);
            uint width = (uint)((last.x - first.x) + 1);
            uint columns = (((width >= 32u) ? 0xFFFFFFFFu : ((1u << width) - 1u)) << from.x);

            [loop] for (uint row = from.y; row <= (uint)(last.y - unionFirst.y); row++) {
                seen = (seen || ((sdfSkyRunsOpenRows[row] & columns) != 0u));
            }
        } else {
            [loop] for (int y = first.y; y <= last.y; y++) {
                [loop] for (int x = first.x; x <= last.x; x++) {
                    seen = (seen || sdfSkyRunsOpen(int2(x, y)));
                }
            }
        }

        if (seen && (sdfDebugComposesFinal(passGroup.debugMode) || (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST))) {
            float3 direction = cameraRayDirection(sdfSkyPassView(), (float2(id.xy) + 0.5) / float2(passGroup.skyFieldExtent));
            uint upper = min(sdfSky[0].UpperRuns, SDF_SKY_MAX_UPPER_FIELD_RUNS);
            float3 base;
            float3 scales[SDF_SKY_MAX_UPPER_FIELD_RUNS];
            float3 offsets[SDF_SKY_MAX_UPPER_FIELD_RUNS];

            sdfSkyFieldRuns(direction, base, scales, offsets);
            skyBaseRW[id.xy] = float4(((passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST) ? sdfSkyCost : base), 1.0);
            puckCountDetail(0u, 0u, 1u, 0u, 0u, 0u);
            if (upper > 0u) {
                skyUpper0RW[id.xy] = float4(scales[0], offsets[0].x);
                skyUpper1RW[id.xy] = float4(offsets[0].yz, scales[1].xy);
                puckCountDetail(1u, 0u, 2u, 0u, 0u, 0u);
                if (upper > 1u) {
                    skyUpper2RW[id.xy] = float4(scales[1].z, offsets[1]);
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
