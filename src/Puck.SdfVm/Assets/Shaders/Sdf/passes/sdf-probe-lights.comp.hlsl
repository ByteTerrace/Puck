#include "../isa/sdf-probe-relight.interface.hlsli"
#include "../isa/sdf-render.hlsli"
// Converts the irradiance volume's published traced-light lists into its occluded-light masks (SdfMeshProbeLightMasks):
// a thread a slot, reading the slot's list from the device table's list plane (SdfMeshIrradianceProbe.ListPlaneWord) and
// writing bit r of the slot's mask where the list holds its level's table light r traced and occluded. The pushed index
// picks the slots, every slot the masks key (zero) or each committed destination (bit 0), and the masks written, those
// being keyed (zero) or the ones the World sets still bind while a grown buffer replaces them (bit 1), each keyed by its
// own header and reverse maps. sdfProbeDestinations holds the volume's slot count, then the destinations.
// KEEP IN SYNC with SdfMeshProbeGpuWork.RecordLights and the readers in shade/sdf-mesh-light-masks.hlsli.
static const uint SdfProbeLightsGroupSize = 64u;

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

[numthreads(SdfProbeLightsGroupSize, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    bool listed = ((pushedIndex.index & 1u) != 0u);
    bool trailing = ((pushedIndex.index & 2u) != 0u);
    uint count;
    uint stride;

    sdfProbeDestinations.GetDimensions(count, stride);

    uint volumeSlots = sdfProbeDestinations[0];
    uint slot = id.x;

    if (listed) {
        if ((id.x + 1u) >= count) {
            return;
        }
        int destination = asint(sdfProbeDestinations[id.x + 1u]);

        if (destination < 0) {
            return;
        }
        slot = (uint)destination;
    }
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
