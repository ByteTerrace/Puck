using Puck.Abstractions;
using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// The upload: one fenced submission a frame, recorded by the residency's staging before any pass records, ahead of every
// view's submission. It takes the next ring slot, waits the previous upload's fence, which signals once that upload and
// every submission queued before it have finished, the views that read this slot two uploads earlier among them, but not
// the views deferred after it (its fence answers from a signal of its own), flushes the slot's share of every
// region, and records the fillers' first transitions, the regions' copies, the posed vertices and the world's shadow
// layers (SdfWorldShadows), between timestamps that time each part (SdfWorldTables.UploadTiming.cs),
// each handing what it wrote to every shader stage that reads it in a later submission. The graph's
// environment producer runs afterward, once its panorama images have been acquired.
public sealed partial class SdfWorldTables {
    // Device objects retained through pending carries and then the device queue's completed prefix.
    private readonly GpuRetirementQueue<IDisposable> m_retired = new();

    // One-based submitted uploads known complete through the existing previous-upload wait. A required geometry
    // upload older than this prefix never consults a fence whose ring slot may since have been reused for poses/GI.
    private ulong m_completedUploads;

    /// <summary>Gets the ring slot the latest upload wrote, whose region buffers the frame's passes bind, or -1 before the
    /// first upload.</summary>
    public int CurrentSlot => m_currentSlot;

    internal IGpuQueueSubmitter BackgroundQueue => m_deviceContext.Services.QueueSubmitter;

    /// <summary>Submits the frame's upload: waits the previous upload, flushes and copies what every region owes into
    /// the next ring slot, then submits it fenced. Nothing
    /// here waits for the upload itself: the views' submissions that follow it on the queue read what it wrote.</summary>
    /// <exception cref="ObjectDisposedException">The tables are disposed.</exception>
    public void SubmitUpload() {
        OpenUpload();
        RecordUpload();
        CloseUpload();
    }

    // The ring slot the upload before the open one wrote, which the open upload's recording copies the previous tables
    // from (OpenUpload, RecordUpload).
    private int m_uploadPreviousSlot = -1;

    // Whether the open upload's recording carries copies the mesh region owed (SdfMeshRegionStore.RecordOwed), which
    // its submission reports to the store.
    private bool m_meshStoreCopies;

    // The parts of opening an upload its diagnostic line names: publishing finished uploads, waiting for the upload two
    // frames back, completing its shadow readbacks, ending the background leases on the ring slot, and recording the
    // mesh region's and the probe scenes' owed copies.
    private static readonly string[] OpenUploadSteps = ["poll", "fence", "shadows", "leases", "owed"];

    /// <summary>Opens the frame's upload on the frame thread: waits the previous upload and takes the next ring slot.
    /// <see cref="RecordUpload"/> then records it and <see cref="CloseUpload"/> submits it (or <see cref="QueueUpload"/>,
    /// <see cref="HandOffUpload"/> and <see cref="PublishUpload"/> do, for uploads handed over together), in that order,
    /// once each.</summary>
    /// <exception cref="ObjectDisposedException">The tables are disposed.</exception>
    internal void OpenUpload() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Upload);

        BindMeshIrradianceLights();
        Span<long> marks = stackalloc long[(OpenUploadSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        // Publishes the newest upload whose fence has already signaled.
        m_work.Poll();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();

        var slot = ((int)(m_uploads % FrameRingSize));

        // The previous upload's fence follows, on the queue, the views that read this slot an upload earlier. A batch
        // answers an upload's fence from its own hand-over's signal (GpuQueueWork.OwnsSignal), never from the views
        // deferred behind it, so this waits for the frame before the previous one and not for the frame just handed to
        // the GPU. Waiting completes it in the ledger before another upload reuses its ring slot.
        if (m_uploads > 0UL) {
            m_frameFences[((int)((m_uploads - 1UL) % FrameRingSize))].Wait();
            m_completedUploads = m_uploads;
        }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        // Every earlier upload is complete, the slot's last among them: what its shadow selections read back is ready, and
        // so are its timestamps.
        m_shadows?.Completed(slot: slot);
        ReadUploadTiming(slot: slot);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        // The flush below rewrites the slot's buffers, which a background job that leased the slot may still read.
        m_gpuWork.EndLeases(ringSlot: slot);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_uploadPreviousSlot = m_currentSlot;
        m_currentSlot = slot;

        var recorder = m_gpu.Recorder;
        var commandBuffer = m_commandPools[slot].CommandBufferHandle;

        recorder.BeginCommandBuffer(commandBufferHandle: commandBuffer);
        // The outer debug-marker group scoping this residency's upload (see DebugLabel); pixel-neutral.
        recorder.BeginDebugGroup(
            commandBufferHandle: commandBuffer,
            label: DebugLabel
        );
        StampUploadStart(commandBuffer: commandBuffer, slot: slot);
        // The pose audit's check of the previous slot after its frame's views, before this upload writes anything.
        RecordPoseCheckAfterViews(commandBuffer: commandBuffer, previousSlot: m_uploadPreviousSlot);
        m_bufferUploadBytes[slot] = 0;
        // The presentation's mesh region records what it owes that no landing job carries (a compaction's moves, a
        // grown region's carry) ahead of this residency's passes, whichever residency's plan owed it. Invariant: the
        // upload that carries the copies reaches the queue before every pass that reads the moved words, this residency's
        // shadows and every view of the frame included. It is enforced here: uploads open on the frame thread in the
        // order they are submitted (SdfWorldPasses.RendersScheduled opens and closes its fork in one order, and a
        // residency staged alone opens, records and submits in turn), and the store's gate hands the copies to the first
        // upload that opens after they were owed, so no upload submitted earlier draws a mesh at words a later one fills.
        // Never record them in RecordUpload, which runs side by side with other residencies' recordings in no order.
        m_meshStoreCopies = m_meshStore.RecordOwed(client: this, commandBuffer: commandBuffer, readers: SdfMeshRegionStore.Readers, recorder: recorder);
        // The probe scenes' words ride the same door, under the same invariant: a probe job of any residency recorded
        // after this upload opens reads a region whose words and growth this upload carries, and no client publishes
        // a root until the upload that carried it has completed (SdfMeshProbeScenes.Upload.Rooted). They take the
        // presentation's upload allowance, as background payload does, so a scene change lands at that rate.
        if (m_meshStore.ProbeScenesIfCreated is { } scenes) {
            var most = m_gpuWork.Budget.BufferUploads.UnitsWithin(m_gpuWork.FrameAllowanceSeconds, m_gpuWork.UploadAllowance);

            m_probeSceneCopies = scenes.RecordOwed(commandBuffer: commandBuffer, mostBytes: most, readers: GpuStage.ComputeShader, recorder: recorder, takenBytes: out var taken);
            m_bufferUploadBytes[slot] = taken;
            m_gpuWork.ChargeUpload(bytes: taken);
        } else {
            m_probeSceneCopies = false;
        }
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: OpenUploadSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long open");
    }

    // Whether the open upload's recording carries the probe scenes' owed copies (SdfMeshProbeScenes.RecordOwed).
    private bool m_probeSceneCopies;

    /// <summary>Gets the probe trace's scene words this residency's lighting shares with every residency attached to its
    /// mesh region, or <see langword="null"/> once that region is gone.</summary>
    internal SdfMeshProbeScenes? ProbeScenes => m_meshStore.ProbeScenes;
    /// <summary>Gets whether the mesh region this residency attaches to owes copies that only an upload's opening records
    /// (<see cref="SdfMeshRegionStore.OwesUploadCopies"/>): any residency's upload carries them.</summary>
    internal bool OwesUploadCopies => m_meshStore.OwesUploadCopies;

    /// <summary>Records the open upload into its ring slot's command list: the fillers' first transitions, the regions'
    /// copies, the lighting's and the world's shadow layers. It touches only these tables and the device's recorder, so
    /// it runs on whichever thread holds the tables between <see cref="OpenUpload"/> and <see cref="CloseUpload"/>.</summary>
    internal void RecordUpload() {
        var slot = m_currentSlot;
        var previousSlot = m_uploadPreviousSlot;
        var recorder = m_gpu.Recorder;
        var commandBuffer = m_commandPools[slot].CommandBufferHandle;
        Span<long> marks = stackalloc long[(RecordUploadSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        // OpenUpload began the command list and recorded the mesh region's owed copies into it.
        if (m_fillersInitialized) {
            m_work.SkipPass(pass: FillersPass);
        } else {
            m_work.EnterPass(pass: FillersPass);
            InitializeFillers(commandBuffer: commandBuffer);
            m_work.LeavePass();
        }
        m_work.EnterPass(pass: UploadPass);
        var keepsMotion = KeepsMotion;
        var stillOwed = StillOwed(keepsMotion: keepsMotion);

        if (!keepsMotion) {
            RecordPreviousTables(commandBuffer: commandBuffer, previousSlot: previousSlot);
        }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        // Writes the posing's jobs into the pose table, which the copies below carry to the kernel (RecordPosing).
        PlanPreviousLeans(keepsMotion: keepsMotion, stillOwed: stillOwed);
        // The slot's previous upload has completed (its fence was waited before this one opened): its audit copy reads now.
        CompletePoseAudit(slot: slot);
        PlanPosing(slot: slot);
        PlanPoseCheck(slot: slot);
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        RecordRegionCopies();
        // Device-local mesh moves are unrelated to the host payload and share this timestamp.
        // Exclude the entire mixed interval instead of charging the move to a small table.
        if (m_meshStoreCopies) { m_bufferUploadBytes[slot] = 0; }
        m_bufferUploadPrices[slot] = m_gpuWork.Budget.BufferUploads.SecondsOf(units: m_bufferUploadBytes[slot]);
        if (!keepsMotion) {
            CompletePreviousTables(commandBuffer: commandBuffer);
        }
        m_work.LeavePass();
        StampUpload(commandBuffer: commandBuffer, mark: CopiesMark, slot: slot);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        // After the region copies and the previous tables' copies and seeds, which the still words compare.
        // The still and pose kernels bound their reads by the slot's table pass block's counts.
        WriteTablePassBlock(slot: slot);
        RecordStill(commandBuffer: commandBuffer, owed: stillOwed, slot: slot);
        StampUpload(commandBuffer: commandBuffer, mark: StillMark, slot: slot);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        // After the region copies, which hand the pose table, the mesh region and the transforms to the pose kernel and the
        // vertex stage the shadows draw with; the shadows read what the kernel posed.
        RecordPosing(commandBuffer: commandBuffer, slot: slot);
        RecordPoseAudit(commandBuffer: commandBuffer, slot: slot);
        StampUpload(commandBuffer: commandBuffer, mark: PoseMark, slot: slot);
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        RecordShadows(commandBuffer: commandBuffer, slot: slot);
        StampUpload(commandBuffer: commandBuffer, mark: ShadowsMark, slot: slot);
        recorder.EndDebugGroup(commandBufferHandle: commandBuffer);
        recorder.EndCommandBuffer(commandBufferHandle: commandBuffer);
        marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: RecordUploadSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long record");
    }

    // The parts of recording an upload its diagnostic line names: the fillers and the previous tables, planning the
    // posing, the regions' copies, the still words, the posing and the shadow layers.
    private static readonly string[] RecordUploadSteps = ["previous", "plan", "copies", "still", "posing", "shadows"];

    /// <summary>Submits the recorded upload fenced, hands it to the queue and publishes it to the tables' readers, on the
    /// frame thread: <see cref="QueueUpload"/>, the hand-off, then <see cref="PublishUpload"/>.</summary>
    internal void CloseUpload() {
        QueueUpload();
        HandOffUpload();
        PublishUpload();
    }
    /// <summary>Submits the recorded upload fenced, on the frame thread. In an open batch the submission is deferred, and
    /// its fence reads as unsignaled until the batch hands it to the queue, so a caller that queues several residencies'
    /// uploads hands them over together, by one split, before it publishes any (<see cref="PublishUpload"/>).</summary>
    internal void QueueUpload() {
        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Upload);
        var slot = m_currentSlot;

        m_gpu.QueueSubmitter.Submit(
            commandBufferHandles: [m_commandPools[slot].CommandBufferHandle],
            fence: m_frameFences[slot]
        );
    }
    /// <summary>Hands the queued upload to the queue if its batch has not yet (<see cref="IGpuSubmissionFence.HandOff"/>),
    /// with every submission deferred before it: the first of a frame's uploads to hand off carries the others queued
    /// ahead of the frame's views in one execute.</summary>
    internal void HandOffUpload() {
        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Upload);

        m_frameFences[m_currentSlot].HandOff();
    }
    /// <summary>Publishes the queued upload to the tables' readers once it has reached the queue.</summary>
    /// <exception cref="InvalidOperationException">The upload is still deferred in an open batch.</exception>
    internal void PublishUpload() {
        var slot = m_currentSlot;

        // Invariant: nothing the upload writes is published (the shared mesh store's compaction, which another residency's
        // views read, the shadows' slot, the upload count the background work binds against) before the upload reached
        // the queue. Enforced here, the one door to publication: a deferred upload is refused. The fence stays armed for
        // retirement; reaching the queue waits for no GPU completion.
        if (!m_frameFences[slot].ReachedQueue) {
            throw new InvalidOperationException(message: "An upload is published only once it has reached the queue; hand it off first.");
        }
        m_shadows?.Submitted(slot: slot);
        // The buffer this upload posed now holds the vertices of what its posing read.
        m_posedRing.Commit(slot: slot);
        PublishPoseAudit(slot: slot);
        m_poseFlowWords.AsSpan(length: SdfMeshPosed.FlowInputWords, start: 0).CopyTo(destination: m_consumedPoseFlow);
        m_uploads = checked((m_uploads + 1UL));
        if (m_meshPublicationOwed) {
            m_meshPublicationUpload = m_uploads;
            m_meshPublicationOwed = false;
        }
        if (m_meshStoreCopies) { m_meshStoreCopies = false; m_meshStore.SubmittedOwed(); }
        if (m_probeSceneCopies) { m_probeSceneCopies = false; m_meshStore.ProbeScenesIfCreated?.SubmittedOwed(); }
        m_uploadedBindingRevision = m_bindingRevision;
        Puck.SignedDistance.SdfProgram.Exchange(held: ref m_backgroundProgram, next: m_liveProgram);
        ServiceRetirements();
    }

    // Poll only at submission boundaries: all recorded uses have been submitted, except an explicitly retained carry.
    private void Retire(IDisposable replaced, GpuRegion? carryingRegion = null) =>
        m_retired.Hold(item: replaced, pendingUse: carryingRegion?.PendingCarry);
    private void ServiceRetirements() {
        if (m_retired.Count > 0) {
            m_retired.Poll(timeline: m_gpu.QueueSubmitter.Timeline, release: static replaced => replaced.Dispose());
        }
    }

    /// <summary>Retains a replaced background resource through the device timeline: behind the background jobs submitted
    /// before it, and, for the irradiance table the World sets bind (<see cref="PublishMeshIrradiance"/>), until the next
    /// preparation stops binding it and the upload carrying that has reached the queue, so no view still reads it.</summary>
    /// <param name="replaced">The object to dispose after its last submitted use. Its owner records no use of it
    /// after this call.</param>
    /// <param name="released">The callback run once the object is disposed, or <see langword="null"/> for none.</param>
    public void RetireBackgroundResource(GpuRegion replaced, Action? released = null) {
        var item = new ReleasedRegion(Region: replaced, Released: released, Work: m_gpuWork);
        var buffer = replaced.Buffer(slot: 0);

        if (!ReferenceEquals(objA: m_meshIrradiance, objB: buffer)) {
            m_retired.Hold(item: item);
            return;
        }
        // The World sets name it until a preparation unbinds it (SettleMeshIrradiance); the upload that follows carries
        // the unbinding, and the checkpoint Poll takes once it has reached the queue follows every view that bound it.
        var unbinding = new UnboundTable(buffer: buffer);

        m_meshIrradianceUnbinding = unbinding;
        m_retired.Hold(item: item, pendingUse: () => ((m_uploadedBindingRevision < unbinding.Revision) || Grant.Selector.KeepsLight(buffer: buffer)));
    }

    // A retired background region. Its release is a cause that can give the quiescent background work something to take
    // (a client that waited for the room or the retirement, as the probe service's relayout does), so it wakes the work
    // after its owner hears: the one door every background retirement passes, so none releases without the wake
    // (SdfGpuWork's quiescence invariant).
    private sealed record ReleasedRegion(GpuRegion Region, Action? Released, SdfGpuWork Work) : IDisposable {
        public void Dispose() {
            Region.Dispose();
            Released?.Invoke();
            Work.Wake();
        }
    }

    // The highest binding revision a retirement waits for an upload to carry (OweUploadThrough): the unbinding of a
    // retired irradiance table (SettleMeshIrradiance) or of replaced light masks (BindMeshIrradianceLights).
    private long m_retiredThroughRevision = -1;

    private void OweUploadThrough(long revision) => m_retiredThroughRevision = Math.Max(val1: m_retiredThroughRevision, val2: revision);

    /// <summary>Gets whether a retirement waits for an upload of these tables that has not been submitted: a retired
    /// irradiance table no preparation has unbound yet, or a binding a retirement waits on that no upload has carried.
    /// Until one does, the retired buffer stays held and the background work stays unbound, so a frame stages such
    /// tables whether or not a view renders them (<see cref="SdfWorldPasses.ReadsPrepared"/>).</summary>
    internal bool RetirementOwesUpload => ((m_meshIrradianceUnbinding is not null) || (m_uploadedBindingRevision < m_retiredThroughRevision));

    // Device teardown after drain/loss releases even unsubmitted carries.
    private void DisposeRetired(ulong completed) => m_retired.Release(completed: completed, release: static replaced => replaced.Dispose());
    // Moves the fillers from their first, undefined layout to the ones a pass binds them in, once, before any pass can
    // bind them: the sampled filler shader-readable and the storage filler General, both cleared, so a screen whose source
    // is missing from a frame samples black.
    private void InitializeFillers(nint commandBuffer) {
        var recorder = m_gpu.Recorder;

        foreach (var filler in ((ReadOnlySpan<IGpuImage>)[m_sampledFiller, m_storageFiller])) {
            recorder.TransitionImageLayout(
                commandBufferHandle: commandBuffer,
                destinationAccessMask: GpuAccess.TransferWrite,
                destinationStageMask: GpuStage.Transfer,
                imageHandle: filler.ImageHandle,
                newLayout: GpuImageLayout.General,
                oldLayout: GpuImageLayout.Undefined,
                sourceAccessMask: GpuAccess.None,
                sourceStageMask: GpuStage.TopOfPipe
            );
            recorder.ClearStorageImage(
                commandBufferHandle: commandBuffer,
                format: Format,
                imageHandle: filler.ImageHandle
            );
        }

        recorder.TransitionImageLayout(
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead,
            destinationStageMask: GpuStage.ComputeShader,
            imageHandle: m_sampledFiller.ImageHandle,
            newLayout: GpuImageLayout.ShaderReadOnly,
            oldLayout: GpuImageLayout.General,
            sourceAccessMask: GpuAccess.TransferWrite,
            sourceStageMask: GpuStage.Transfer
        );
        recorder.TransitionImageLayout(
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite,
            destinationStageMask: GpuStage.ComputeShader,
            imageHandle: m_storageFiller.ImageHandle,
            newLayout: GpuImageLayout.General,
            oldLayout: GpuImageLayout.General,
            sourceAccessMask: GpuAccess.TransferWrite,
            sourceStageMask: GpuStage.Transfer
        );
        m_fillersInitialized = true;
    }
}
