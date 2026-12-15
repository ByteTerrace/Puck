namespace Puck.SdfVm;

internal sealed partial class SdfMeshProbeGpuWork {
    // The scene words this client's queries read lie in the probe scenes its tables' mesh region holds for every
    // residency attached to it (SdfMeshProbeScenes): the upload under way, the export published there, whose root word
    // base each traced dispatch pushes, and the store, taken at the first upload.
    private SdfMeshProbeScenes.Upload? m_sceneUpload;
    internal bool UploadingScene => Volatile.Read(ref m_sceneUpload) is { Rooted: false, Withdrawn: false };
    private SdfMeshIrradianceScene.GpuExport? m_sceneExport;
    private SdfMeshProbeScenes? m_sceneStore;
    private long m_sceneUploads;
    private long m_sceneWrittenBytes;
    private long m_sceneLastBytes;

    // No job of this client carries scene words: the residencies' uploads do (SdfMeshProbeScenes.RecordOwed).
    public int UploadBytes(object job) => 0;

    // Begins the upload of a scene. Only with no query in flight, and none is taken while it runs, so no query reads a
    // root word base other than the published one. Under the gate.
    private void BeginSceneUpload(SdfMeshIrradianceScene scene, IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> placements, long version) {
        if ((m_sceneStore ??= m_tables.ProbeScenes) is not { } store) { return; }
        m_sceneUpload = store.Begin(claimant: this, jobs: m_volume.UploadJobs(), placementVersion: version, placements: placements, rooted: m_tables.GpuWork.Wake, scene: scene);
        (m_uploadProgress, m_uploadProgressAt) = (store.Progress, m_volume.Time.GetTimestamp());
    }
    // The store's progress (SdfMeshProbeScenes.Progress) as the upload under way last saw it move, and when.
    private long m_uploadProgress;
    private long m_uploadProgressAt;
    // Whether the latest upload was withdrawn for making no progress (UploadStalled), which the take reports and answers
    // by cancelling its head; and how many were.
    private bool m_uploadStalled;
    private long m_uploadStalls;
    /// <summary>Gets whether the scene upload under way is still being cut on the host with nothing yet to carry, so
    /// the queries behind it wait on host work rather than on the device or a residency's upload. A moment's state that
    /// takes no lock, since the volume reads it under its own gate. Safe to read from any thread.</summary>
    internal bool CutsScene => (Volatile.Read(location: ref m_sceneUpload) is { Rooted: false, Withdrawn: false, Cutting: true });
    // Serves the upload under way: publishes it once its root words have landed, the one door a scene is published
    // through, or withdraws one the volume no longer keeps or that made no progress for AdmissionWait (UploadStalled).
    // True while it is still under way, when no query is taken. Under the gate.
    private bool ServeSceneUpload() {
        if (m_sceneUpload is not { } upload) { return false; }
        if (upload.Work.IsFaulted && !upload.Withdrawn) {
            m_sceneStore!.Withdraw(upload, m_sceneExport);
            upload.Retire();
            m_sceneUpload = null;
            upload.Work.GetAwaiter().GetResult();
        }
        if (!upload.Withdrawn && !upload.Cancelled && m_volume.KeepsGpuScene(upload.Scene) && !UploadStalled()) {
            if (!upload.Rooted) { return true; }
            // No query is in flight (a scene upload begins only then, and none is taken while it runs), so the prefix
            // the store frees as it publishes is read by nothing.
            m_sceneStore!.Publish(upload: upload, previous: m_sceneExport);
            m_sceneExport = upload.Export;
            m_scene?.Dispose();
            m_scene = upload.Scene.Acquire();
            m_scenePlacements = upload.Placements;
            m_placementVersion = upload.PlacementVersion;
            m_sceneUploads++;
            m_sceneLastBytes = upload.Bytes;
            m_sceneWrittenBytes += upload.Bytes;
            upload.Retire();
            m_sceneUpload = null;
            return false;
        }
        // Stop producing now; the store frees the withdrawn prefix and keeps the completed geometry for the next scene, so
        // roster churn cannot restart it forever. No frame thread joins the worker: it is disposed once it has stopped.
        m_sceneStore!.Withdraw(upload: upload);
        if (!upload.Work.IsCompleted) { return true; }
        upload.Retire();
        m_sceneUpload = null;
        return false;
    }
    // Whether the upload under way has waited AdmissionWait with the store making no progress (no chunk recorded, no
    // upload's slot completed), the end stop of a scene upload: an upload behind others' chunks still sees the store move,
    // so only one no residency's upload carries or completes is stopped. It is withdrawn like a scene the volume no longer
    // keeps, keeping the geometry it wrote, and the take cancels its head (m_uploadStalled), so the coordinator and the
    // camera sample waiting behind it are released and the next head begins the upload again. Under the gate.
    private bool UploadStalled() {
        if (m_sceneUpload is not { Rooted: false } upload || (m_sceneStore is not { } store)) { return false; }

        var progress = store.Progress;

        // A worker still cutting with nothing handed over is progress the store cannot see yet: the end stop is for
        // chunks no residency's upload carries, never for an upload whose own host work runs.
        if ((progress != m_uploadProgress) || upload.Cutting) {
            (m_uploadProgress, m_uploadProgressAt) = (progress, m_volume.Time.GetTimestamp());
            return false;
        }
        if (m_volume.Time.GetElapsedTime(startingTimestamp: m_uploadProgressAt) < AdmissionWait) { return false; }
        m_uploadStalled = true;
        m_uploadStalls++;
        return true;
    }
    // Lets go of the store's words once the client's submissions have completed (Dispose).
    private void ReleaseScene() {
        if (m_sceneUpload is { } upload) {
            m_sceneStore?.Withdraw(upload: upload);
            upload.Dispose();
            m_sceneUpload = null;
        }
        m_sceneStore?.Release(claimant: this, published: m_sceneExport);
        m_sceneExport = null;
    }
}
