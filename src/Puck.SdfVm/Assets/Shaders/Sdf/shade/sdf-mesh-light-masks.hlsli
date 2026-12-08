// The irradiance volume's occluded-light masks as the World set's readers see them (SdfMeshProbeLightMasks,
// sdfMeshIrradianceLights): each level keys its probes' traced lights to a compact table, and a slot's mask has a bit
// set for each table light its probe traced and found occluded. A light the probe did not trace, or the table does not
// hold, reads visible, as an unlisted light always has. Only a kernel that binds sdfMeshIrradianceLights (the World group's
// tables, or SdfMeshIrradianceGatherDeviceLawTests' own) includes this; the probe kernels read lists, never masks. KEEP IN SYNC with passes/sdf-probe-lights.hlsli.
#ifndef SHADE_SDF_MESH_LIGHT_MASKS_HLSLI
#define SHADE_SDF_MESH_LIGHT_MASKS_HLSLI
#include "sdf-mesh-irradiance.hlsli"

// One level's keyed table, as SdfMeshProbeLightMasks lays its fields out; every field zero where nothing is keyed.
struct SdfMeshLightLevel {
    uint slotBase;
    uint slotCount;
    uint maskWords;
    uint maskBase;
    uint tableBase;
    uint mapBase;
    uint mapCount;
};
// The mask word a corner the walk does not read stands at.
static const uint SdfMeshLightNoMask = 0xFFFFFFFFu;

SdfMeshLightLevel sdfMeshLightLevelOf(uint level) {
    SdfMeshLightLevel keyed = (SdfMeshLightLevel)0;

    if (sdfMeshIrradianceLights[SDF_MESH_LIGHT_MASKS_SLOTS_WORD] != 0u) {
        uint at = (SDF_MESH_LIGHT_MASKS_LEVEL_WORD + (min(level, (SDF_MESH_IRRADIANCE_LEVELS - 1u)) * SDF_MESH_LIGHT_MASKS_LEVEL_WORDS));

        keyed.slotBase = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_SLOT_BASE];
        keyed.slotCount = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_SLOT_COUNT];
        keyed.maskWords = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_MASK_WORDS];
        keyed.maskBase = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_MASK_BASE];
        keyed.tableBase = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_TABLE_BASE];
        keyed.mapBase = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_MAP_BASE];
        keyed.mapCount = sdfMeshIrradianceLights[at + SDF_MESH_LIGHT_MASKS_MAP_COUNT];
    }
    return keyed;
}
// A light's rank in a level's table plus one, zero for a light the table does not hold.
uint sdfMeshLightRank(SdfMeshLightLevel keyed, uint lightIndex) {
    return ((lightIndex < keyed.mapCount) ? sdfMeshIrradianceLights[keyed.mapBase + lightIndex] : 0u);
}
// The first word of the mask of the probe whose record begins at `address`, SdfMeshLightNoMask for a slot the level's
// masks do not cover.
uint sdfMeshLightMaskOf(SdfMeshLightLevel keyed, uint address) {
    uint local = ((address / SDF_MESH_IRRADIANCE_PROBE_WORDS) - keyed.slotBase);

    return (((local < keyed.slotCount) && (keyed.maskWords != 0u)) ? (keyed.maskBase + (local * keyed.maskWords)) : SdfMeshLightNoMask);
}
// Whether a probe's mask (sdfMeshLightMaskOf) leaves the light of rank `rank` (plus one, sdfMeshLightRank) visible.
// KEEP IN SYNC with SdfMeshIrradianceProbe.SeesLight.
bool sdfMeshProbeSeesLight(uint mask, uint rank) {
    if ((rank == 0u) || (mask == SdfMeshLightNoMask)) {
        return true;
    }
    return ((sdfMeshIrradianceLights[mask + ((rank - 1u) >> 5u)] & (1u << ((rank - 1u) & 31u))) == 0u);
}
#if !defined(SDF_VIEWS_PROBES_SLOTS_ONLY)
// The visibility of a light of the lights table at the surface (a traced point or spot light, or a shadowing directional
// in a view with no cascade): the weight of the gathered probes read bounded by their measured reach whose centre sees
// it, so a fixture lights nothing through the wall or slab between them and its light scales with the measured share of
// the answer; zero where no measured probe takes part. Each stage's rank is looked up once, then each corner reads one
// mask word. KEEP IN SYNC with SdfMeshIrradiance.LightVisibility.
float sdfMeshLightVisibility(SdfMeshProbes probes, uint lightIndex) {
    float visible = 0.0;
    SdfMeshProbeStages stages = sdfMeshProbeStagesOf(probes);
    SdfMeshLightLevel chosen = sdfMeshLightLevelOf(probes.cage >> 30u);
    SdfMeshLightLevel remainder = sdfMeshLightLevelOf(probes.remainderCage >> 30u);
    uint chosenRank = sdfMeshLightRank(chosen, lightIndex);
    uint remainderRank = sdfMeshLightRank(remainder, lightIndex);

    [loop] for (uint corner = 0u; (corner < 16u); corner++) {
        uint address;
        bool first = (corner < 8u);

        if (!sdfMeshProbeAt(probes, stages, corner, address) || !(first ? probes.measured : probes.remainderMeasured)) {
            continue;
        }
        uint mask = (first ? sdfMeshLightMaskOf(chosen, address) : sdfMeshLightMaskOf(remainder, address));

        if (sdfMeshProbeSeesLight(mask, (first ? chosenRank : remainderRank))) {
            visible += sdfMeshProbeWeight(probes, corner);
        }
    }

    return visible;
}
#endif
#endif
