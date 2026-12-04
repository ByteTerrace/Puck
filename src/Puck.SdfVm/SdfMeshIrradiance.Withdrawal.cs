using Puck.Abstractions.Presentation;

namespace Puck.SdfVm;

// The volume's light is made of what it was relit under, and an opening (SdfWorldTables.OpeningLights) lights it with the
// picture of a screen that a viewer may lose the right to see. The bounce carries that light from the probes in the
// opening's range to every probe about their hits, relight after relight, so it is no one probe's: the volume carries the
// union of the labels of every opening any capture since its last withdrawal held (m_lightLabel), and a frame whose latch
// refuses that label withdraws the volume's light before anything of the frame reads it.
//
// Invariant: no view, glass pass, camera sample or relight bounce reads light a probe blended under a capture made before
// a withdrawal. Enforced by the lighting epoch the probe's key word carries (SdfMeshIrradianceProbe.EpochMask): the
// withdrawal starts an epoch, which every relight's bounce already reads alone (sdfMeshIrradianceHolds under
// SDF_MESH_IRRADIANCE_EPOCH), and takes it as the volume's floor (SdfMeshIrradianceParameters.Floor), below which the one
// read of a written probe every reader passes refuses it (sdfMeshIrradianceWritten, Current on the CPU). The geometry
// serial steps with it, so no gather a view kept from before stands; the camera samples taken before it are dropped, and
// one in flight is discarded as it lands (m_withdrawals). The probes keep their hits: the withdrawal costs a relight of
// what the views read, owed first where they read it (OwedAfterJump), and no trace.
public sealed partial class SdfMeshIrradiance {
    // The union of the labels of the openings the captures since the latest withdrawal lit from; public while none did.
    private readonly DeliveryLabelUnion m_lightLabel = new();
    // The label of the openings the latest refresh keyed (OpeningEmitters), which a capture holding them adds to
    // m_lightLabel.
    private DeliveryLabel m_openingLabel = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
    // The views' floor: zero for none, else one past the lighting epoch the latest withdrawal started
    // (SdfMeshIrradianceParameters.Floor). Read by the CPU readers of the views' light (Current).
    private uint m_floor;
    // Whether a withdrawal still owes the capture that starts its epoch, which RefreshLighting takes at once whatever its
    // interval or keys say. Until it lands no camera sample is answered from the capture the withdrawal refused.
    private bool m_withdrawOwed;
    // How many withdrawals the volume has made: a camera sample scheduled under an earlier count is discarded as it lands.
    private int m_withdrawals;
    // The epochs past the floor at which it moves up after the current epoch, so the half-range comparison never hides a
    // probe relit after it (sdfMeshIrradianceWritten): a probe left unrelit that long past a withdrawal is the one the
    // wrapped epoch cannot tell, as the relight's own epoch fence cannot.
    private const uint FloorReach = ((SdfMeshIrradianceProbe.EpochMask + 1u) >> 2);

    // Settles the volume's light against the frame's latch, under the gate, before the frame stages: a light made from an
    // opening whose span has ended is withdrawn. An unlatched latch (no settle has run) refuses nothing here.
    private void SettleLight(in DeliveryLatch latch) {
        if (!latch.IsLatched || m_lightLabel.Build().Allows(latch: in latch)) { return; }
        Withdraw();
    }
    // Withdraws the volume's light, under the gate: owes a capture that starts a lighting epoch and replaces the local
    // part of every probe (the lights' and the local versions move), takes that epoch as the views' floor, steps the
    // geometry serial and drops the camera samples.
    private void Withdraw() {
        m_lightLabel.Clear();
        m_withdrawals++;
        m_withdrawOwed = true;
        m_lightsVersion++;
        m_localVersion++;
        m_floor = ((((uint)((m_lighting?.Epoch ?? 0) + 1)) & SdfMeshIrradianceProbe.EpochMask) + 1u);
        m_geometrySerial = NextGeometrySerial();
        m_published = (m_published with { Geometry = m_geometrySerial, Floor = m_floor });
        m_gpuCameraSample = null;
        m_gpuCameraSampleAskedOf = null;
        Array.Clear(array: m_cameraSamples);
        Owe();
    }
    // Records that a capture landed, under the gate: the openings it lit from join the volume's label, and a withdrawal's
    // capture is no longer owed. Once the current epoch runs FloorReach past the floor, the floor follows it.
    private void NoteCapture(Lighting captured) {
        if (captured.Emitters.Length > captured.MaterialEmitters.Length) { m_lightLabel.Add(label: in m_openingLabel); }
        m_withdrawOwed = false;
        if (m_floor == 0u) { return; }

        var epoch = ((uint)captured.Epoch & SdfMeshIrradianceProbe.EpochMask);

        if (((epoch - (m_floor - 1u)) & SdfMeshIrradianceProbe.EpochMask) >= FloorReach) {
            m_floor = (((epoch - FloorReach) & SdfMeshIrradianceProbe.EpochMask) + 1u);
        }
    }
    // Whether a probe relit under `epoch` stands at or past the views' floor. KEEP IN SYNC with sdfMeshIrradianceShown
    // (shade/sdf-mesh-irradiance.hlsli).
    private static bool AtOrPastFloor(int epoch, uint floor) =>
        ((floor == 0u) || (((((uint)epoch) - (floor - 1u)) & SdfMeshIrradianceProbe.EpochMask) < ((SdfMeshIrradianceProbe.EpochMask + 1u) >> 1)));
}
