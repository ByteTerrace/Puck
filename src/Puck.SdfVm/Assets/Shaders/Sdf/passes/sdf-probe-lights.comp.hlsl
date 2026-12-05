#include "../isa/sdf-probe-relight.interface.hlsli"
#include "../isa/sdf-render.hlsli"
#include "sdf-probe-lights.hlsli"
// Converts the irradiance volume's published traced-light lists into its occluded-light masks, a thread a slot
// (sdfProbeLightsKey). The pushed index picks the slots, those from the slot its bits from 2 up hold (bit 0 clear) or
// each committed destination (bit 0), and the masks written, those being keyed (zero) or the trailing ones (bit 1).
// sdfProbeDestinations holds the volume's slot count, then the destinations. KEEP IN SYNC with
// SdfMeshProbeGpuWork.RecordLights.
static const uint SdfProbeLightsGroupSize = 64u;

[numthreads(SdfProbeLightsGroupSize, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    bool listed = ((pushedIndex.index & 1u) != 0u);
    bool trailing = ((pushedIndex.index & 2u) != 0u);
    uint count;
    uint stride;

    sdfProbeDestinations.GetDimensions(count, stride);

    uint volumeSlots = sdfProbeDestinations[0];
    uint slot = (id.x + (pushedIndex.index >> 2u));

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
    sdfProbeLightsKey(slot, volumeSlots, trailing);
}
