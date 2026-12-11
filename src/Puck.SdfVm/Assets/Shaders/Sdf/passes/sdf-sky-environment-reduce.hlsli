// A map's coefficients, one group of one invocation a map row: the nine real spherical harmonics of the map bound as
// sdfSkyEnvironment per colour channel (SdfSkyEnvironment.Project), each texel weighted by its solid angle and the sums
// scaled by 4π over the weights' total, written to sdfSkyCoefficientsRW. Each invocation sums its row in column order;
// then each of the first SDF_SKY_REDUCE_SUMS invocations adds one sum over the rows in row order, so the coefficients
// are the same on every run of one device, and every groupshared element is written once and read only behind the
// barrier after its write. The first nine invocations each write one coefficient, its three channels and a zero, and
// count one texel written; the reduction evaluates no sky.
//
// With SDF_SKY_ENVIRONMENT_PUBLISH defined (sdf-sky-environment-publish.comp.hlsl), each invocation also copies its row
// of both map planes into sdfSkyEnvironmentRW as it reads them, so one dispatch publishes a candidate map and its
// coefficients together, and the coefficients it writes are the ones the candidate's own reduction read back
// (sdf-sky-environment-reduce.comp.hlsl): one kernel body over one map on one device.
#include "../isa/sdf-sky-environment.interface.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../shade/sdf-sky-environment.hlsli"

// Each row's sums: the nine coefficients' three channels, then the weights. The inner dimension is one wider than the
// map's rows, so the second stage's invocations, each reading its own sum down every row, land in distinct banks.
#define SDF_SKY_REDUCE_SUMS 28
groupshared float sdfSkyReduce[SDF_SKY_REDUCE_SUMS][SDF_SKY_ENVIRONMENT_SIZE + 1];
// Each sum's total over the rows.
groupshared float sdfSkyReduced[SDF_SKY_REDUCE_SUMS];

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_GroupThreadID) {
    uint row = id.x;
    float sums[SDF_SKY_REDUCE_SUMS];

    [unroll] for (uint sum = 0u; sum < (uint)SDF_SKY_REDUCE_SUMS; sum++) {
        sums[sum] = 0.0;
    }
    [loop] for (uint column = 0u; column < (uint)SDF_SKY_ENVIRONMENT_SIZE; column++) {
        uint texel = ((row * (uint)SDF_SKY_ENVIRONMENT_SIZE) + column);
        float3 direction = sdfSkyEnvironmentDirection(uint2(column, row));
        float weight = sdfSkyEnvironmentSolidAngle(direction);
        float3 color = sdfSkyEnvironmentUnpack(sdfSkyEnvironment[texel]) - sdfSkyEnvironmentUnpack(sdfSkyEnvironment[0]);
        float basis[9];

#if defined(SDF_SKY_ENVIRONMENT_PUBLISH)
        sdfSkyEnvironmentRW[texel] = sdfSkyEnvironment[texel];
        sdfSkyEnvironmentRW[texel + (uint)(SDF_SKY_ENVIRONMENT_SIZE * SDF_SKY_ENVIRONMENT_SIZE)] = sdfSkyEnvironment[texel + (uint)(SDF_SKY_ENVIRONMENT_SIZE * SDF_SKY_ENVIRONMENT_SIZE)];
#endif
        sdfSkyEnvironmentBasis(direction, basis);
        [unroll] for (uint k = 0u; k < SDF_SKY_ENVIRONMENT_COEFFICIENTS; k++) {
            float3 term = ((weight * basis[k]) * color);

            sums[(k * 3u)] += term.r;
            sums[((k * 3u) + 1u)] += term.g;
            sums[((k * 3u) + 2u)] += term.b;
        }
        sums[(SDF_SKY_REDUCE_SUMS - 1)] += weight;
    }
#if defined(SDF_SKY_ENVIRONMENT_PUBLISH)
    sdfWorkTexels = (2u * (uint)SDF_SKY_ENVIRONMENT_SIZE);
#endif
    [unroll] for (uint stored = 0u; stored < (uint)SDF_SKY_REDUCE_SUMS; stored++) {
        sdfSkyReduce[stored][row] = sums[stored];
    }
    GroupMemoryBarrierWithGroupSync();
    if (row < (uint)SDF_SKY_REDUCE_SUMS) {
        float total = 0.0;

        [loop] for (uint added = 0u; added < (uint)SDF_SKY_ENVIRONMENT_SIZE; added++) {
            total += sdfSkyReduce[row][added];
        }
        sdfSkyReduced[row] = total;
    }
    GroupMemoryBarrierWithGroupSync();
    if (row < SDF_SKY_ENVIRONMENT_COEFFICIENTS) {
        float normalization = (12.566370614359172 / sdfSkyReduced[(SDF_SKY_REDUCE_SUMS - 1)]);

        sdfSkyCoefficientsRW[row] = float4((sdfSkyReduced[(row * 3u)] * normalization), (sdfSkyReduced[((row * 3u) + 1u)] * normalization), (sdfSkyReduced[((row * 3u) + 2u)] * normalization), 0.0);
        if (row == 0u) {
            sdfSkyCoefficientsRW[0] += float4(sdfSkyEnvironmentUnpack(sdfSkyEnvironment[0]) * 3.544907701811032, 0.0);
        }
        sdfWorkTexels += 1u;
    }

    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
