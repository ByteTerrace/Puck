using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// The mesh path's irradiance table (SdfMeshIrradiance): SdfMeshIrradianceProbe.ProbeWords words a probe, the slots of the
// active tier's volume, read by the views pass through the World set (sdfMeshIrradiance). It is the probe service's
// feedback table itself (SdfMeshProbeGpuWork), which its relights read and its publish steps write, so the volume stands
// once on the device: a publication binds that table and moves the irradiance revision, and copies nothing. Until the
// volume first publishes into these tables the World set binds the dummy buffer and the volume's parameters are disabled
// (SdfMeshIrradiance.Stage).
//
// Invariant: a feedback table is disposed only once no submission that reads it can still run: the probe jobs that
// recorded against it and every view whose World set bound it. Enforced at the one door the probe service retires a
// table through (RetireBackgroundResource): a table no World set binds is held behind the jobs submitted before it; a
// bound one is held until the World sets stop naming it, which happens only at a preparation (SettleMeshIrradiance,
// since a set is rewritten only in a frame's pack or upload), and the upload carrying that unbinding has reached the
// queue, after which the retirement's checkpoint follows every view that bound it. That upload is owed whether or not a
// view renders the residency (RetirementOwesUpload, staged by SdfWorldPasses.StageOwedUploads), so a still view
// through a portal or a sky never holds the retired table, or the service waiting on it, without bound.
//
// A view reads the feedback as the device's latest publish step left it: a generation the volume had already accepted
// (SdfMeshIrradiance.Accept), never a relight's results before their acceptance, which lie in a stage no view binds. The
// table may run a step ahead of the published parameters (a step the device ran and the next staging has not yet
// published); every slot carries the cell it holds and the views reject a slot of another cell, and a still view stands
// until a publication moves the irradiance revision its signature folds, which follows the step on the device
// (SdfMeshIrradiance.NotePublished). The probe service hands the table to the views' stages (TableReaders) after every
// write it records.
public sealed partial class SdfWorldTables {
    // The feedback table the World sets bind, or null for the dummy buffer; and the bound table its probe service retired,
    // which the next preparation unbinds.
    private IGpuBuffer? m_meshIrradiance;
    private UnboundTable? m_meshIrradianceUnbinding;
    // Moves with every publication that moved a probe past the convergence bound, which changes what the passes that gather the volume read behind one binding: the
    // tables' signature and the lighting passes' signature fold it (UpdateTablesSignature).
    private long m_meshIrradianceRevision;

    /// <summary>Gets the irradiance revision a view's signature folds: it moves with a publication of the volume that a
    /// still view must render again to show, and stands through the publications of a history fill whose probes all stay
    /// within the convergence bound, until the fill ends.</summary>
    public long MeshIrradianceRevision => m_meshIrradianceRevision;
    /// <summary>Gets the device bytes of the irradiance table the views read: the probe service's feedback table, which
    /// the service's own bytes count (<see cref="SdfMeshProbeGpuWork.OwnedBytes"/>), so no total adds them again.</summary>
    public GpuMemoryBytes MeshIrradianceBufferBytes => new(DeviceLocal: m_meshIrradiance?.SizeBytes ?? 0, HostVisible: 0);
    /// <summary>Gets the irradiance table the World sets bind, the probe service's feedback table, or
    /// <see langword="null"/> while they bind the dummy buffer. A relayout for a new volume size or epoch era replaces it
    /// with another buffer, and the views bind none between the old one's unbinding and the new one's first
    /// publication.</summary>
    public IGpuBuffer? MeshIrradianceTable => m_followsLighting ? m_lightOverlay.Feedback : m_meshIrradiance;
    /// <summary>Gets whether the World sets bind an irradiance table: the views may read the volume.</summary>
    internal bool BindsMeshIrradiance => (m_meshIrradiance is not null);
    /// <summary>Gets the residency's reservation of the lighting's device storage.</summary>
    public SdfLightingHold Lighting => m_lighting;

    // Called at a publication, in the frame's pack: binds the feedback table the published slots lie in. A publication
    // whose probes all stayed within the convergence bound (moved false) leaves the revision, and so the views'
    // signature, as it was, unless it bound a table the views did not read before.
    internal void PublishMeshIrradiance(IGpuBuffer feedback, bool moved = true) {
        if (!ReferenceEquals(objA: m_meshIrradiance, objB: feedback)) {
            m_meshIrradiance = feedback;
            m_bindingRevision++;
            moved = true;
        }
        if (moved) { m_meshIrradianceRevision++; }
    }
    // Called at every preparation before the volume stages, in the frame's pack: stops binding a table its probe service
    // retired, so its retirement can follow the upload this preparation leads to.
    internal void SettleMeshIrradiance() {
        if (m_meshIrradianceUnbinding is not { } unbinding) { return; }
        m_meshIrradianceUnbinding = null;
        if (ReferenceEquals(objA: m_meshIrradiance, objB: unbinding.Buffer)) {
            m_meshIrradiance = null;
            m_bindingRevision++;
        }
        unbinding.Revision = m_bindingRevision;
        OweUploadThrough(revision: m_bindingRevision);
    }

    // The occluded-light masks the World sets bind (SdfMeshProbeLightMasks), or null for the dummy buffer: the probe
    // service's mask buffer, bound once a commit that keyed it completed.
    private IGpuBuffer? m_meshIrradianceLights;

    internal IGpuBuffer? BoundMeshIrradianceLights => m_meshIrradianceLights;
    private IGpuBuffer? m_keyedLights;

    // A completion can run in the middle of the service's refill. Keep the
    // current World set usable until the upload that actually replaces it.
    internal void PublishKeyedLights(IGpuBuffer lights) {
        if (!ReferenceEquals(lights, m_meshIrradianceLights)) { m_keyedLights = lights; }
    }

    private void BindMeshIrradianceLights() {
        if (m_keyedLights is not { } lights) { return; }
        m_keyedLights = null;
        var replaced = m_meshIrradianceLights;

        m_meshIrradianceLights = lights;
        m_bindingRevision++;
        if (replaced is null) { return; }

        RetireBoundLights(replaced, m_bindingRevision);
    }

    private void RetireBoundLights(IGpuBuffer replaced, long revision) {
        OweUploadThrough(revision: revision);
        m_retired.Hold(item: replaced, pendingUse: () => m_uploadedBindingRevision < revision || Grant.Selector.KeepsLight(replaced));
    }
    // Called on the recording thread by the probe service: retires a mask buffer no World set binds, behind the jobs
    // submitted before it.
    internal void RetireMeshIrradianceLights(IGpuBuffer replaced) {
        if (ReferenceEquals(m_keyedLights, replaced)) { m_keyedLights = null; }
        m_retired.Hold(item: replaced);
    }

    // A bound table its probe service retired: held until the upload that carries its unbinding (Revision, set by
    // SettleMeshIrradiance) has reached the queue.
    private sealed class UnboundTable(IGpuBuffer buffer) {
        public IGpuBuffer Buffer { get; } = buffer;
        public long Revision = long.MaxValue;
    }
}
