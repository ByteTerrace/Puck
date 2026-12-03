// Converts one slot of the irradiance volume's published traced-light lists into its occluded-light mask
// (SdfMeshProbeLightMasks): it reads the slot's list from the device table's list plane
// (SdfMeshIrradianceProbe.ListPlaneWord) and writes bit r of the slot's mask where the list holds its level's table light r
// traced and occluded. The masks written are those being keyed (sdfProbeLightsRW) or, for `trailing`, the ones the World
// sets still bind while a grown buffer replaces them (sdfProbeTrailingLightsRW), each keyed by its own header and reverse
// maps. A kernel that includes this declares sdfMeshIrradiance, sdfProbeLightsRW and sdfProbeTrailingLightsRW; the probe
// kernel's come from its interface (passes/sdf-probe-lights.comp.hlsl), SdfMeshIrradianceGatherDeviceLawTests' from its own.
// KEEP IN SYNC with SdfMeshProbeGpuWork.RecordLights and the readers in shade/sdf-mesh-light-masks.hlsli.
#ifndef PASSES_SDF_PROBE_LIGHTS_HLSLI
#define PASSES_SDF_PROBE_LIGHTS_HLSLI

uint sdfProbeLightsRead(bool trailing, uint word) {
    return (trailing ? sdfProbeTrailingLightsRW[word] : sdfProbeLightsRW[word]);
}
void sdfProbeLightsWrite(bool trailing, uint word, uint value) {
    if (trailing) {
        sdfProbeTrailingLightsRW[word] = value;
    } else {
        sdfProbeLightsRW[word] = value;
    }
}
// Keys the mask of `slot`, one of the volume's `volumeSlots`; a slot past the masks' header, or in a level that keys no
// light, is left alone.
void sdfProbeLightsKey(uint slot, uint volumeSlots, bool trailing) {
    if ((slot >= volumeSlots) || (slot >= sdfProbeLightsRead(trailing, SDF_MESH_LIGHT_MASKS_SLOTS_WORD))) {
        return;
    }

    // The slot's level: the one whose slots hold it under these masks' header, which a trailing buffer keyed for an older
    // layout may not hold at all.
    uint fields = 0u;
    bool found = false;

    [unroll] for (uint level = 0u; (level < SDF_MESH_IRRADIANCE_LEVELS); level++) {
        uint at = (SDF_MESH_LIGHT_MASKS_LEVEL_WORD + (level * SDF_MESH_LIGHT_MASKS_LEVEL_WORDS));
        uint local = (slot - sdfProbeLightsRead(trailing, at + SDF_MESH_LIGHT_MASKS_SLOT_BASE));

        if (!found && (local < sdfProbeLightsRead(trailing, at + SDF_MESH_LIGHT_MASKS_SLOT_COUNT))) {
            fields = at;
            found = true;
        }
    }
    if (!found) {
        return;
    }

    uint words = sdfProbeLightsRead(trailing, fields + SDF_MESH_LIGHT_MASKS_MASK_WORDS);

    if (words == 0u) {
        return;
    }

    uint mask = (sdfProbeLightsRead(trailing, fields + SDF_MESH_LIGHT_MASKS_MASK_BASE)
        + ((slot - sdfProbeLightsRead(trailing, fields + SDF_MESH_LIGHT_MASKS_SLOT_BASE)) * words));
    uint mapBase = sdfProbeLightsRead(trailing, fields + SDF_MESH_LIGHT_MASKS_MAP_BASE);
    uint mapCount = sdfProbeLightsRead(trailing, fields + SDF_MESH_LIGHT_MASKS_MAP_COUNT);

    [loop] for (uint cleared = 0u; (cleared < words); cleared++) {
        sdfProbeLightsWrite(trailing, (mask + cleared), 0u);
    }

    uint list = ((volumeSlots * SDF_MESH_IRRADIANCE_PROBE_WORDS) + (slot * SDF_MESH_IRRADIANCE_LIGHT_WORDS));

    [loop] for (uint entry = 0u; (entry < SDF_MESH_IRRADIANCE_LIGHT_WORDS); entry++) {
        uint packed = sdfMeshIrradiance[list + entry];
        uint light = (packed & SDF_MESH_IRRADIANCE_LIGHT_ID_MASK);

        if (light == 0u) {
            break;
        }
        if (((packed & SDF_MESH_IRRADIANCE_LIGHT_VISIBLE) != 0u) || (light > mapCount)) {
            continue;
        }

        uint rank = sdfProbeLightsRead(trailing, (mapBase + (light - 1u)));

        if (rank == 0u) {
            continue;
        }

        uint word = (mask + ((rank - 1u) >> 5u));

        sdfProbeLightsWrite(trailing, word, (sdfProbeLightsRead(trailing, word) | (1u << ((rank - 1u) & 31u))));
    }
}
#endif
