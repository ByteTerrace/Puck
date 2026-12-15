using System.Numerics;
using Puck.Abstractions.Presentation;

namespace Puck.SdfVm;

// The volume's light is made of what it was relit under, and an opening (SdfWorldTables.OpeningLights) lights it with the
// picture of a screen that a viewer may lose the right to see, as a lit panorama layer does through the sky's map
// (SdfWorldTables.SkyReading). The bounce carries that light from the probes in the source's reach to every probe about
// their hits, relight after relight, so it is no one probe's: the volume carries the union of the labels of every opening
// and sky reading any capture since its last withdrawal held (m_lightLabel), and a frame whose latch refuses that label
// withdraws the volume's light before anything of the frame reads it.
//
// Invariant: no view, glass pass, camera sample or relight bounce reads light a probe blended under a capture made before
// a withdrawal. Enforced by the lighting epoch the probe's key word carries (SdfMeshIrradianceProbe.EpochMask): the
// withdrawal starts an epoch, which every relight's bounce already reads alone (sdfMeshIrradianceHolds under
// SDF_MESH_IRRADIANCE_EPOCH), and takes it as the volume's floor (SdfMeshIrradianceParameters.Floor), below which the one
// read of a written probe every reader passes refuses it (sdfMeshIrradianceWritten, Current on the CPU). The geometry
// serial steps with it, so no gather a view kept from before stands; the camera samples taken before it are dropped, with
// every value a reader holds from them (CameraSampleReach, read only through SdfCameraSampleHold), and one in flight is
// discarded as it lands (m_withdrawals). The probes keep their hits: the withdrawal costs a relight of
// what the views read, owed first where they read it (OwedAfterJump), and no trace.
//
// Invariant: the key word's wrapped epoch never aliases. Every probe a reader can reach was relit within the current epoch
// era (2^EraBits lighting jumps, a quarter of the wrapped range), and the floor never stands before the era's first
// epoch, so each comparison of a probe's epoch, with the floor (AtOrPastFloor, sdfMeshIrradianceShown) or with the
// current epoch (the bounce's fence), spans less than half the range and reads as the unwrapped one would. Enforced by
// making the era part of each store's identity, so no store outlives its era and nothing has to be cleared in place:
// - the volume's words are made for one era (VolumeWords.Era), and the windows stand only over words of the current one
//   (WindowsStand), so the staging after StartEra lays the volume out afresh, with empty caches, whatever its windows did;
// - the device's feedback table is made for one era too: a relight of another era retires it through the tables'
//   retirement, after the views and jobs that read it, and makes a new one (SdfMeshProbeGpuWork.TryTake);
// - every job that reads or writes the publication is admitted only while the publication it was asked under stands,
//   which StartEra moves (KeepsGpuCommit), and dropped on landing unless it still stands: a relight batch (Accept), a
//   camera sample (ReadCameraSample), and a record reading by its geometry, which StartEra advances (ReadCpuQuery);
//   and StartEra drops the camera samples the volume holds and every reader holds (CameraSampleReach).
public sealed partial class SdfMeshIrradiance {
    // The union of the labels of the openings and sky readings the captures since the latest withdrawal lit from; public
    // while none did.
    private readonly DeliveryLabelUnion m_lightLabel = new();
    // The label of the openings the latest refresh keyed (OpeningEmitters), which a capture holding them adds to
    // m_lightLabel.
    private DeliveryLabel m_openingLabel = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
    // The views' floor: zero for none, else one past the lighting epoch the latest withdrawal started, or past the first
    // epoch of an era started since (StartEra) (SdfMeshIrradianceParameters.Floor). Read by the CPU readers of the views'
    // light (Current).
    private uint m_floor;
    // Whether a withdrawal still owes the capture that starts its epoch, which RefreshLighting takes at once whatever its
    // interval or keys say. Until it lands no camera sample is answered from the capture the withdrawal refused.
    private bool m_withdrawOwed;
    // How many withdrawals the volume has made: a camera sample scheduled under an earlier count is discarded as it lands.
    private int m_withdrawals;
    // A reader may follow a different producer while keeping its cache. Allocate reaches across all volumes so the
    // new producer cannot validate a sample read from the old one, even when both are still in their first era.
    private static long CameraSampleReaches;
    private long m_cameraSampleReach = NextCameraSampleReach();

    /// <summary>Gets a nonzero stamp unique to this volume and its current camera samples. An epoch era's start and a
    /// withdrawal of light each replace it. <see cref="SdfCameraSampleHold{T}"/> refuses values from another producer
    /// or from samples this volume has dropped.</summary>
    public long CameraSampleReach => Volatile.Read(location: ref m_cameraSampleReach);

    private static long NextCameraSampleReach() {
        long reach;

        do {
            reach = Interlocked.Increment(location: ref CameraSampleReaches);
        } while (reach == 0L);
        return reach;
    }
    // The bits of a lighting epoch below its era: an era is a quarter of the wrapped epoch's range, so two epochs of one
    // era, or an era's epoch and the floor, which never stands before its era, differ by less than half of it.
    /// <summary>The bits of a lighting epoch below its era in production: an era is a quarter of the wrapped epoch's range.</summary>
    public static readonly int DefaultEraBits = (BitOperations.PopCount(value: SdfMeshIrradianceProbe.EpochMask) - 2);
    private readonly int m_eraBits;
    // The era of the latest capture (EraOf). Under the gate.
    private int m_era;

    /// <summary>The epoch era of the latest capture the volume took.</summary>
    public int Era => Volatile.Read(location: ref m_era);

    // The epoch era a lighting epoch falls in, by floor division, so an epoch past int's range still steps it once an era;
    // a relight carries its lighting's to the device (SdfMeshProbeGpuWork.Relight).
    private int EraOf(int epoch) => (epoch >> m_eraBits);

    // Settles the volume's light against the frame's latch, under the gate, before the frame stages: a light made from an
    // opening whose span has ended is withdrawn. An unlatched latch (no settle has run) refuses nothing here.
    private void SettleLight(in DeliveryLatch latch) {
        if (!latch.IsLatched || m_lightLabel.Build().Allows(latch: in latch)) { return; }
        Withdraw();
    }
    // A completion can land between a route closing and the next frame's settle.
    // Check currency now, then use the withdrawal count to distinguish a later
    // public capture from work dispatched under the retired route. Under m_gate.
    private bool CanInstallLight(int withdrawals) {
        if (withdrawals != m_withdrawals) { return false; }
        var label = m_lightLabel.Build();
        return label.SpanCount == 0 ? label.IsClassified : label.Allows(DeliveryLatch.Capture());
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
        DropCameraSamples();
        Owe(cause: "withdrawal");
    }
    // Drops every camera sample the volume holds, and makes the one in flight ask again as it lands; under the gate. The
    // reach moves with it, so every value a reader derived from a dropped sample and holds is refused at its one read
    // (SdfCameraSampleHold.TryRead): the readers' caches (SdfViewExposures, SdfVolumeLight) are dropped with the
    // volume's own, without this naming them.
    private void DropCameraSamples() {
        Volatile.Write(location: ref m_cameraSampleReach, value: NextCameraSampleReach());
        m_gpuCameraSample = null;
        m_gpuCameraSampleAskedOf = null;
        Array.Clear(array: m_cameraSamples);
    }
    // Records that a capture landed, under the gate: the openings it lit from join the volume's label, and a withdrawal's
    // capture is no longer owed. A capture of a new epoch era starts it (StartEra).
    private void NoteCapture(Lighting captured) {
        if (captured.Emitters.Length > captured.MaterialEmitters.Length) { m_lightLabel.Add(label: in m_openingLabel); }
        m_lightLabel.Add(label: captured.SkyLabel);
        m_withdrawOwed = false;

        var era = EraOf(epoch: captured.Epoch);

        if (era != m_era) { StartEra(era: era); }
    }
    // Starts an epoch era, under the gate: no reader reaches a probe relit before it. The publication ends at once
    // (EndPublication), so the views read no level and no camera sample is asked until the next one has shown a relight
    // of the new era, and the samples held are dropped; the geometry steps, so no batch or reading begun before stands;
    // the volume's words stop standing (WindowsStand), so the next staging lays the volume out afresh in new words with
    // empty caches; and the first relight of the era replaces the device's table (SdfMeshProbeGpuWork.TryTake). A floor
    // moves up to the era's first epoch, below which nothing stands. The probes are traced and relit again, once an era.
    private void StartEra(int era) {
        m_era = era;
        EndPublication();
        AdvanceGeometry();
        DropCameraSamples();
        if (m_floor != 0u) { m_floor = ((((uint)(era << m_eraBits)) & SdfMeshIrradianceProbe.EpochMask) + 1u); }
        m_published = (m_published with { Floor = m_floor });
    }
    // Whether the windows stand over words of the current era and publication: laid out (m_windowValid) in words made for
    // both (VolumeWords.Era, VolumeWords.Publication). Every reader of the windows, and the staging's choice to lay them
    // out again (VolumeChangeOf), reads this, so a window move in the staging that started an era or ended a publication
    // cannot keep the old words, or the keys they hold.
    /// <summary>Gets whether the windows stand over words made for the current epoch era and publication; false from the
    /// capture that starts an era, or the end of a publication, until a staging lays the volume out afresh.</summary>
    public bool WindowsStand => (m_windowValid && (m_volume.Era == m_era) && (m_volume.Publication == m_publication));
    // Whether a probe relit under `epoch` stands at or past the views' floor. KEEP IN SYNC with sdfMeshIrradianceShown
    // (shade/sdf-mesh-irradiance.hlsli).
    private static bool AtOrPastFloor(int epoch, uint floor) =>
        ((floor == 0u) || (((((uint)epoch) - (floor - 1u)) & SdfMeshIrradianceProbe.EpochMask) < ((SdfMeshIrradianceProbe.EpochMask + 1u) >> 1)));
}
