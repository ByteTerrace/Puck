#include "../isa/sdf-probe-relight.interface.hlsli"
#include "../isa/sdf-render.hlsli"
// KEEP IN SYNC with sdf-probe-relight's partial layout (SdfMeshProbeRelight.PartialWords) and SdfMeshIrradiance.Relight.
// One group a batch origin: sums the probe's relight slices in slice order into its lighting output (six RGB radiance,
// six local, the visibility bits, six RGB sky light, then the radiance and sky-light corrections) and packs its
// publication record. An origin the relight did not list (an invalid probe) is left unwritten, as the host reads none of
// its words.
[numthreads(SDF_PROBE_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint count, stride;
    sdfProbeOrigins.GetDimensions(count, stride);
    uint probe = group.x;
    if (probe >= count) { return; }
    uint input = probe * SDF_PROBE_RELIGHT_INPUT_WORDS;
    uint flags = sdfProbeInput[input];
    if ((flags & 1u) == 0) { return; }
    bool reuse = (flags & 2u) != 0;
    bool traced = (flags & 4u) != 0;
    bool clearCorrection = traced || ((flags & SDF_PROBE_RELIGHT_CLEAR_CORRECTION_FLAG) != 0u);
    uint cache = sdfProbeInput[input + 3] * SDF_PROBE_CACHE_WORDS + SDF_PROBE_CACHE_RESULT_WORD;
    bool device = (flags & 8u) != 0;
    uint before = device ? cache : input + SDF_PROBE_RELIGHT_PREVIOUS_WORD;
    uint blend = (flags >> SDF_PROBE_RELIGHT_HISTORY_SHIFT) & SDF_PROBE_RELIGHT_HISTORY_MASK;
    uint output = probe * SDF_PROBE_RELIGHT_RESULT_WORDS;
    uint partials = count * SDF_PROBE_RELIGHT_RESULT_WORDS + 1 + probe * SDF_PROBE_RELIGHT_SLICES * SDF_PROBE_RELIGHT_PARTIAL_WORDS;
    if (lane < 6) {
        float3 varying = 0, local = 0, sky = 0, correction = 0, skyCorrection = 0;
        for (uint slice = 0; slice < SDF_PROBE_RELIGHT_SLICES; slice++) {
            uint at = partials + slice * SDF_PROBE_RELIGHT_PARTIAL_WORDS + 3 * lane;
            varying += asfloat(uint3(sdfProbeHitsRW[at], sdfProbeHitsRW[at + 1], sdfProbeHitsRW[at + 2]));
            local += asfloat(uint3(sdfProbeHitsRW[at + 18], sdfProbeHitsRW[at + 19], sdfProbeHitsRW[at + 20]));
            uint open = at + SDF_PROBE_RELIGHT_PARTIAL_SKY_WORD;
            sky += asfloat(uint3(sdfProbeHitsRW[open], sdfProbeHitsRW[open + 1], sdfProbeHitsRW[open + 2]));
            uint fix = at + SDF_PROBE_RELIGHT_PARTIAL_CORRECTION_WORD;
            correction += asfloat(uint3(sdfProbeHitsRW[fix], sdfProbeHitsRW[fix + 1], sdfProbeHitsRW[fix + 2]));
            skyCorrection += asfloat(uint3(sdfProbeHitsRW[fix + 18], sdfProbeHitsRW[fix + 19], sdfProbeHitsRW[fix + 20]));
        }
        float total = sdfProbeLighting[9 + lane / 4][lane % 4];
        float3 keptLocal, keptCorrection, keptSkyCorrection;
        [unroll] for (uint c = 0; c < 3; c++) {
            uint word = before + 3 * lane + c;
            keptLocal[c] = asfloat(device ? sdfProbeCache[word + 18] : sdfProbeInput[word + 18]);
            keptCorrection[c] = asfloat(device ? sdfProbeCache[word + SDF_PROBE_RELIGHT_CORRECTION_WORD] : sdfProbeInput[word + SDF_PROBE_RELIGHT_CORRECTION_WORD]);
            keptSkyCorrection[c] = asfloat(device ? sdfProbeCache[word + SDF_PROBE_RELIGHT_CORRECTION_WORD + 18] : sdfProbeInput[word + SDF_PROBE_RELIGHT_CORRECTION_WORD + 18]);
        }
        local = reuse ? keptLocal : local / total;
        varying = varying / total + local;
        sky /= total;
        // The quarter's estimate of the correction (its jittered light less its centre light, over its share of the
        // quadrature) adds one SDF_PROBE_RELIGHT_HISTORY_LIMIT-th of itself to the correction the probe holds, which a full
        // history first gives up one such share of, so the cubes carry the samples summed over the limit
        // (SdfMeshProbeRelight.BlendOf, KeptShareOf and SampleShareOf); a clear starts it from none. A blend of zero holds
        // the correction and drew no quarter. KEEP IN SYNC with SdfMeshIrradiance.Correct.
        float keep = blend > SDF_PROBE_RELIGHT_HISTORY_LIMIT ? 1.0 - 1.0 / float(SDF_PROBE_RELIGHT_HISTORY_LIMIT) : 1.0;
        float scale = blend == 0 ? 0 : SDF_PROBE_RELIGHT_RADIANCE_QUARTERS / (float(SDF_PROBE_RELIGHT_HISTORY_LIMIT) * total);
        correction = (clearCorrection ? 0 : keptCorrection * keep) + correction * scale;
        skyCorrection = (clearCorrection ? 0 : keptSkyCorrection * keep) + skyCorrection * scale;
        [unroll] for (uint c = 0; c < 3; c++) {
            sdfProbeHitsRW[output + 3 * lane + c] = asuint(max(varying[c] + correction[c], 0));
            sdfProbeHitsRW[output + 18 + 3 * lane + c] = asuint(local[c]);
            sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_SKY_OUTPUT_WORD + 3 * lane + c] = asuint(max(sky[c] + skyCorrection[c], 0));
            sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_CORRECTION_WORD + 3 * lane + c] = asuint(correction[c]);
            sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_CORRECTION_WORD + 18 + 3 * lane + c] = asuint(skyCorrection[c]);
        }
    }
    uint record = output + SDF_PROBE_RELIGHT_OUTPUT_WORDS;
    // The traced-light list stays in the output alone: the commit scatters it into the table's list plane, and the mask
    // kernel keys it to the level's light table (sdfProbeLightsKey, sdf-probe-lights.hlsli).
    for (uint w = lane; w < SDF_MESH_IRRADIANCE_LIGHT_WORDS; w += SDF_PROBE_GROUP_SIZE) {
        uint packed = 0u;
        for (uint slice = 0; slice < SDF_PROBE_RELIGHT_SLICES; slice++) {
            packed |= sdfProbeHitsRW[partials + slice * SDF_PROBE_RELIGHT_PARTIAL_WORDS + 36 + w];
        }
        uint keptVisibility = device ? sdfProbeCache[cache + 36 + w] : sdfProbeInput[input + SDF_PROBE_RELIGHT_PREVIOUS_WORD + 36 + w];
        uint visible = (packed != 0u) ? packed : (reuse ? keptVisibility : 0u);
        sdfProbeHitsRW[output + 36 + w] = visible;
    }
    // Each kept light's run (SdfMeshProbeRelight.KeptWord) gathers its slices' words, slice `s` holding texels `32s` on,
    // then the direction it was traced along where the run is whole: a casting directional the rows hold, under direct
    // light.
    for (uint k = lane; k < SDF_PROBE_RELIGHT_KEPT_LIGHTS * SDF_PROBE_RELIGHT_KEPT_RUN_WORDS; k += SDF_PROBE_GROUP_SIZE) {
        uint run = k / SDF_PROBE_RELIGHT_KEPT_RUN_WORDS;
        uint word = k % SDF_PROBE_RELIGHT_KEPT_RUN_WORDS;
        uint value = 0u;
        if (word < SDF_PROBE_RELIGHT_KEPT_HIT_WORDS) {
            value = sdfProbeHitsRW[partials + word * SDF_PROBE_RELIGHT_PARTIAL_WORDS + SDF_PROBE_RELIGHT_PARTIAL_KEPT_WORD + run];
        } else if ((sdfProbeLighting[1].x != 0) && (run < (uint)sdfProbeLighting[0].y)) {
            uint row = SDF_PROBE_RELIGHT_HEADER_ROWS + (uint)sdfProbeLighting[0].x * SDF_PROBE_RELIGHT_MATERIAL_ROWS + run * SDF_PROBE_RELIGHT_LIGHT_ROWS;
            float4 direction = sdfProbeLighting[row];
            uint axis = word - SDF_PROBE_RELIGHT_KEPT_HIT_WORDS;
            value = (sdfProbeLighting[row + 3].z != 0) ? asuint(axis == 0 ? direction.x : (axis == 1 ? direction.y : direction.z)) : 0u;
        }
        sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_KEPT_WORD + k] = value;
    }
    DeviceMemoryBarrierWithGroupSync();
    if (lane < 9) {
        sdfProbeHitsRW[record + SDF_MESH_IRRADIANCE_RADIANCE_WORD + lane] = f32tof16(asfloat(sdfProbeHitsRW[output + 2 * lane])) |
            (f32tof16(asfloat(sdfProbeHitsRW[output + 2 * lane + 1])) << 16);
        uint open = output + SDF_PROBE_RELIGHT_SKY_OUTPUT_WORD + 2 * lane;
        sdfProbeHitsRW[record + SDF_MESH_IRRADIANCE_SKY_LIGHT_WORD + lane] = f32tof16(asfloat(sdfProbeHitsRW[open])) |
            (f32tof16(asfloat(sdfProbeHitsRW[open + 1])) << 16);
    }
    DeviceMemoryBarrierWithGroupSync();
    if (lane == 0) {
        sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_KEPT_REVISION_WORD] = sdfProbeInput[input + SDF_PROBE_REVISION_INPUT_WORD];
        sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_KEPT_TRAVERSAL_WORD] = sdfProbeHitsRW[partials + SDF_PROBE_RELIGHT_PARTIAL_TRAVERSAL_WORD];
        // Convergence reads the cubes without their corrections, the light the fixed rays answer, so a correction's
        // sampling never holds the bounce iteration open nor its blend closes it early. A young history is the host's
        // background fill (SdfMeshIrradiance.Young), never a reason to keep the iteration going.
        bool moved = traced;
        if (!moved) {
            for (uint axis = 0; axis < 18; axis++) {
                uint skyWord = SDF_PROBE_RELIGHT_SKY_OUTPUT_WORD + axis;
                uint fix = SDF_PROBE_RELIGHT_CORRECTION_WORD + axis;
                float now = asfloat(sdfProbeHitsRW[output + axis]) - asfloat(sdfProbeHitsRW[output + fix]);
                float before = asfloat(sdfProbeCache[cache + axis]) - asfloat(sdfProbeCache[cache + fix]);
                float skyNow = asfloat(sdfProbeHitsRW[output + skyWord]) - asfloat(sdfProbeHitsRW[output + fix + 18]);
                float skyBefore = asfloat(sdfProbeCache[cache + skyWord]) - asfloat(sdfProbeCache[cache + fix + 18]);
                moved = moved || abs(now - before) > SDF_PROBE_CONVERGED_SHARE * max(abs(now), abs(before)) + SDF_PROBE_CONVERGED_FLOOR ||
                    abs(skyNow - skyBefore) > SDF_PROBE_CONVERGED_SHARE * max(abs(skyNow), abs(skyBefore)) + SDF_PROBE_CONVERGED_FLOOR;
            }
        }
        sdfProbeHitsRW[output + SDF_PROBE_RELIGHT_MOVED_WORD] = moved ? 1u : 0u;
    }
}
