using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;

namespace Puck.Shaders;

// Retiring what an install or a selection replaces, without draining the device and without waiting for submissions a
// paused node never makes. The replaced objects have two kinds of reader.
//
// The node's own submissions read all of them, and those reads end with the node's latest submission. One queue runs
// submissions in order, so the replaced objects retire once that submission has completed: at once when it already has,
// which is always true of a paused node whose last frame finished, so replacements made while paused never pile up.
//
// A downstream consumer reads a published surface or named buffer: the latest frame, or, one frame late, the one before
// it. Each owned allocation behind those publications is taken out of the replaced objects and held, alone, while it
// is still one of them. A newer publication displaces it; it then retires once the node's second submission after that has
// completed, because every reader that could still sample it submitted its work before then. A graph runtime can instead
// supply the actual final submission after every reader of a displaced borrowed buffer, so a standing producer needs no
// further work to release its old package owner.
public sealed partial class ShaderPipelineRenderNode {
    // How many of the node's own submissions after an output stops being published precede the one whose completion
    // retires it. A host replacing a whole node retires it by the same count of its successor's submissions.
    internal const long RetirementLag = 2;

    private readonly List<HeldResource> m_held = [];
    private readonly GpuRetirementQueue<RetiredGraph> m_retired = new();
    // Publications have a lifetime beyond the producer's own submissions. They enter the submission queue only
    // after transfer or the reader lag; an actual consumer completion can instead finish them directly.
    private readonly List<RetiredGraph> m_retiredPublications = [];
    private ulong m_retiredBytes;
    private long m_completedSubmissions;
    private Action<RetiredGraph>? m_completeRetirement;

    private IGpuSubmissionFence? m_lastSubmissionFence;
    private Surface m_previousSurface;
    // The fence of the node's first submission since its device objects were last released, until that submission is
    // seen completed. A slot's fence is re-armed only after the node waits on it, so a wait on this fence also completes
    // the first submission.
    private IGpuSubmissionFence? m_firstSubmission;
    private bool m_completedSubmission;

    /// <summary>Gets whether a submission the node made since its device objects were last released has completed on
    /// the GPU: its fence has signaled or the node has waited on it. A node that has submitted nothing, or whose first
    /// submission is still in flight, reads <see langword="false"/>, as does one whose device was lost before the
    /// submission was seen completed.</summary>
    public bool HasCompletedSubmission {
        get {
            if (
                !m_completedSubmission &&
                (m_firstSubmission is { } first)
            ) {
                try {
                    // An abandoned first submission is settled by Signaled, which clears the watch it was.
                    if (Signaled(fence: first) && ReferenceEquals(objA: m_firstSubmission, objB: first)) {
                        NoteWaited(fence: first);
                    }
                } catch (DeviceLostException) {
                    // The frame path meets the loss and releases the node; nothing it submitted counts as completed.
                }
            }

            return m_completedSubmission;
        }
    }
    /// <summary>Gets the bytes of every GPU resource the node owns: the installed graph with its preview, replaced
    /// objects waiting for the GPU to finish with them, published images and buffers held from a replaced graph, finite read-epoch
    /// copies, and the staging
    /// buffer the capture readback holds once a capture has been served, plus package readback buffers and the timestamp
    /// pools' query results.</summary>
    public ulong OwnedBytes {
        get {
            var bytes = checked((((AllocationBytes + m_readbackBytes) + TimingQueryBytes) + PackageReadbackBytes(passes: m_passes)));

            bytes = checked(bytes + m_retiredBytes);
            foreach (var retired in m_retiredPublications) {
                bytes = checked(bytes + retired.Bytes);
            }
            foreach (var held in m_held) {
                bytes = checked((bytes + held.Bytes));
            }

            return bytes;
        }
    }

    private bool IsPublished(nint imageHandle) =>
        (
            (imageHandle != 0) &&
            (
                (imageHandle == m_lastSurface.ImageHandle) ||
                (imageHandle == m_previousSurface.ImageHandle) ||
                IsNamedImagePublished(imageHandle: imageHandle)
            )
        );
    private bool IsNamedImagePublished(nint imageHandle) {
        foreach (var output in m_publishedBuffers) { if (output.OwnedImageHandle == imageHandle) { return true; } }
        foreach (var output in m_previousBuffers) { if (output.OwnedImageHandle == imageHandle) { return true; } }
        return false;
    }
    // The bytes the replaced objects still own once any held image has been taken out of them, counted from the objects
    // themselves: the same kinds ShaderPipelineRenderNode.Budget.cs counts from the plan.
    private static ulong LiveBytes(RuntimePass[] passes, RuntimeResource[] resources, PreviewPass? preview) {
        var bytes = checked(((preview?.LiveBytes() ?? 0UL) + PackageReadbackBytes(passes: passes)));

        foreach (var pass in passes) {
            if (pass?.GeometryBuffer is { } geometry) {
                bytes = checked((bytes + geometry.SizeBytes));
            }
            if (pass?.KernelCounters is { } counters) {
                bytes = checked((bytes + counters.TotalBytes));
            }
            foreach (var region in ((ReadOnlySpan<GpuRegion?>)[pass?.PassRegion, pass?.FrameRegion])) {
                if (region is not null) {
                    bytes = checked((bytes + (((ulong)region.ByteCount) * ((ulong)region.SlotCount))));
                }
            }
            foreach (var row in (pass?.RowRegions ?? [])) { AddOwned(row.Region); }
            foreach (var region in (pass?.Regions ?? [])) { AddOwned(region); }
        }

        void AddOwned(GpuRegion? region) {
            if (region is null) { return; }
            var owned = region.OwnedBytes;

            bytes = checked(((bytes + owned.DeviceLocal) + owned.HostVisible));
        }

        foreach (var resource in resources) {
            if (resource is null) {
                continue;
            }

            if ((resource.Spec.Kind != ShaderPipelineResourceKind.Buffer) && (resource.Images is { } images)) {
                foreach (var image in images) {
                    if (image is not null) {
                        bytes = checked((bytes + ImageBytes(
                            format: resource.Spec.Format,
                            height: image.Height,
                            width: image.Width
                        )));
                    }
                }
            }
            if (!resource.Borrowed && (resource.Buffers is { } buffers)) {
                foreach (var buffer in buffers) {
                    if (buffer is not null) {
                        bytes = checked((bytes + buffer.SizeBytes));
                    }
                }
            }
            if (resource.Export is { } export) {
                bytes = checked((bytes + ImageBytes(
                    format: resource.Spec.Format,
                    height: export.Height,
                    width: export.Width
                )));
            }
        }

        return bytes;
    }
    // Takes the image behind a published surface out of replaced objects, when one of them owns it, and holds it.
    private void Hold(nint imageHandle, RuntimeResource[] resources, PreviewPass? preview) {
        if (imageHandle == 0) {
            return;
        }

        foreach (var held in m_held) {
            if ((held.Kind != ShaderPipelineResourceKind.Buffer) && (held.Handle == imageHandle)) {
                return;
            }
        }

        foreach (var resource in resources) {
            if (resource is null) {
                continue;
            }

            if (resource.Images is { } images) {
                for (var slot = 0; (slot < images.Length); slot++) {
                    if ((images[slot] is { } image) && (image.ImageHandle == imageHandle)) {
                        images[slot] = null!;
                        m_held.Add(item: new HeldResource(
                            Bytes: ImageBytes(
                                format: resource.Spec.Format,
                                height: image.Height,
                                width: image.Width
                            ),
                            Handle: imageHandle,
                            Resource: image
                        ));

                        return;
                    }
                }
            }
        }

        if (preview?.TakeTarget(imageHandle: imageHandle) is { } previewTarget) {
            m_held.Add(item: new HeldResource(
                Bytes: ((((ulong)previewTarget.Width) * previewTarget.Height) * 4UL),
                Handle: imageHandle,
                Resource: previewTarget
            ));
        }
    }
    private bool IsPublishedBuffer(nint handle) {
        foreach (var output in m_publishedBuffers) {
            if (output.Buffer?.BufferHandle == handle) { return true; }
        }
        foreach (var output in m_previousBuffers) {
            if (output.Buffer?.BufferHandle == handle) { return true; }
        }
        return false;
    }
    private IGpuBuffer[] PublishedBorrowedBuffersOf(RuntimeResource[] resources) {
        var published = new List<IGpuBuffer>();

        foreach (var resource in resources) {
            if (resource is not { Borrowed: true, Buffers: { } buffers }) { continue; }
            foreach (var buffer in buffers) {
                if ((buffer is not null) && IsPublishedBuffer(handle: buffer.BufferHandle) &&
                    !published.Contains(buffer, ReferenceEqualityComparer.Instance)) { published.Add(item: buffer); }
            }
        }
        return [.. published];
    }
    // A matching external handle conveys no ownership. Only an installed package-borrowed allocation has a
    // recorder/build that retains this exact buffer's owner under the BorrowedBuffer contract.
    private bool InstalledRetainsBorrowedBuffer(IGpuBuffer buffer) {
        foreach (var resource in m_resources) {
            if (resource is not { Borrowed: true, Buffers: { } buffers }) { continue; }
            foreach (var installed in buffers) {
                if (ReferenceEquals(objA: installed, objB: buffer)) { return true; }
            }
        }
        return false;
    }
    // Detaches an owned published ring slot once, even when several output names share the same allocation.
    // Borrowed buffers remain the package owner's responsibility and never enter node-owned held bytes.
    private void HoldBuffers(RuntimeResource[] resources) {
        foreach (var resource in resources) {
            if ((resource is null) || resource.Borrowed || (resource.Buffers is not { } buffers)) { continue; }
            for (var slot = 0; (slot < buffers.Length); slot++) {
                if ((buffers[slot] is not { } buffer) || !IsPublishedBuffer(handle: buffer.BufferHandle)) { continue; }
                var handle = buffer.BufferHandle;
                var heldAlready = false;

                foreach (var held in m_held) {
                    if ((held.Kind == ShaderPipelineResourceKind.Buffer) && (held.Handle == handle)) { heldAlready = true; break; }
                }
                buffers[slot] = null!;
                if (!heldAlready) {
                    m_held.Add(item: new HeldResource(Handle: handle, Resource: buffer, Bytes: buffer.SizeBytes,
                        Kind: ShaderPipelineResourceKind.Buffer));
                }
            }
        }
    }
    // Holds a published image another instance owns (a package that drew nothing stands for it) under a lease of the
    // node's own while it is the image the node publishes: however the owner
    // retires, a capture the node serves from it without rendering reads a live image.
    private void HoldPublication(in Surface surface) {
        if (
            (m_publishedBinding is null) ||
            (m_images is null) ||
            (surface.ImageHandle == 0)
        ) {
            return;
        }

        foreach (var held in m_held) {
            if ((held.Kind != ShaderPipelineResourceKind.Buffer) && (held.Handle == surface.ImageHandle)) {
                return;
            }
        }

        if (m_images.TryLease(
            imageHandle: surface.ImageHandle,
            lease: out var lease
        )) {
            m_held.Add(item: new HeldResource(
                Bytes: 0UL,
                Handle: surface.ImageHandle,
                Resource: null,
                Lease: lease
            ));
        }
    }
    // Makes a surface the published one. Image and buffer publications advance together for rendered frames; an owned
    // allocation outside both completed publications retires once every reader could have submitted.
    private void Publish(Surface surface) {
        if (surface.ImageHandle != m_lastSurface.ImageHandle) {
            m_previousSurface = m_lastSurface;
        }

        m_lastSurface = surface;
        // A render publishes, and a reset owes its own initialization frame, so neither is still missing a lost image.
        m_publicationLost = false;
        HoldPublication(surface: in surface);

        for (var index = (m_held.Count - 1); (index >= 0); index--) {
            var held = m_held[index];

            // Readers resolve another instance's image to its owner and lease it there, so the node holds that image only
            // while it is the one the node publishes now, which a capture it serves without rendering reads.
            if ((held.Leased
                ? (held.Handle == m_lastSurface.ImageHandle)
                : ((held.Kind == ShaderPipelineResourceKind.Buffer)
                    ? IsPublishedBuffer(handle: held.Handle) : IsPublished(imageHandle: held.Handle)))) {
                continue;
            }

            m_held.RemoveAt(index: index);

            if (held.Lease is { } lease) {
                // Every submission that reads this image holds its own lease, including this node's. Dropping the
                // publication needs no future submission, which a paused node may never make.
                lease.Retire();

                continue;
            }

            m_retiredPublications.Add(item: new RetiredGraph(
                afterSubmission: (m_submissions + RetirementLag),
                bytes: held.Bytes,
                allocation: held.Resource,
                passes: [],
                preview: null,
                resources: []
            ));
        }
        foreach (var retired in m_retiredPublications) { retired.ReleasePublication(node: this); }
    }
    // Retires objects an install or a selection replaced: published images and owned buffer slots are held, and the
    // rest is disposed once the node's latest submission has completed, which may already be true.
    private void Retire(RuntimePass[] passes, RuntimeResource[] resources, PreviewPass? preview) {
        if (
            (passes.Length == 0) &&
            (resources.Length == 0) &&
            (preview is null)
        ) {
            return;
        }

        // Transfer ownership without querying the device: install callers may already have replaced their fields.
        // The frame boundary polls fences through RetireCompleted after every object has an owning field or queue.
        // Releasing retirements already proved complete below performs no GPU query.
        Hold(
            imageHandle: m_lastSurface.ImageHandle,
            preview: preview,
            resources: resources
        );
        Hold(
            imageHandle: m_previousSurface.ImageHandle,
            preview: preview,
            resources: resources
        );

        foreach (var output in m_publishedBuffers) { Hold(imageHandle: output.OwnedImageHandle, preview: preview, resources: resources); }
        foreach (var output in m_previousBuffers) { Hold(imageHandle: output.OwnedImageHandle, preview: preview, resources: resources); }
        HoldBuffers(resources: resources);
        // A borrowed allocation stays owned by its package. Keep the old recorder/build that retains that owner
        // while a published frame still names it without an installed retaining owner. Actual displacement then
        // retires through the same reader lag as detached owned slots.
        var publishedBorrowedBuffers = PublishedBorrowedBuffersOf(resources: resources);
        var holdsBorrowedPublication = publishedBorrowedBuffers.Any(predicate: buffer => !InstalledRetainsBorrowedBuffer(buffer: buffer));
        var retired = new RetiredGraph(
            afterSubmission: m_submissions,
            bytes: LiveBytes(
                passes: passes,
                preview: preview,
                resources: resources
            ),
            allocation: null,
            passes: passes,
            preview: preview,
            resources: resources,
            publishedBorrowedBuffers: (holdsBorrowedPublication ? publishedBorrowedBuffers : [])
        );

        if (holdsBorrowedPublication) {
            m_retiredPublications.Add(item: retired);
        } else {
            QueueRetirement(retired);
        }
        foreach (var held in m_retiredPublications) { held.ReleasePublication(node: this); }
        ReleaseCompletedRetirements();
    }

    /// <summary>Gets whether the node holds anything of a graph: an installed or building graph's objects, its frame slots'
    /// command buffers and fences, a preview, a readback or objects waiting to retire. A node that has never been demanded,
    /// or whose graph <see cref="ReleaseUnnamed"/> released, holds none.</summary>
    internal bool HoldsGraphObjects {
        get {
            foreach (var slot in m_slots) {
                if (
                    (slot.Fence is not null) ||
                    (slot.Commands is not null)
                ) {
                    return true;
                }
            }

            return (
                m_build.IsPending ||
                (m_preview is not null) ||
                (m_readback is not null) ||
                (m_encoder is not null) ||
                (m_passes.Length != 0) ||
                (m_resources.Length != 0) ||
                (m_retired.Count != 0) ||
                (m_retiredPublications.Count != 0) ||
                (m_held.Count != 0)
            );
        }
    }

    /// <summary>Releases the graph of a node nothing names any more: its targets, history, buffers, descriptor sets, frame
    /// slots, preview and readback, and any build in flight. The host calls it only once the device has finished every
    /// submission that may read them, the node's own and its consumers'. The node keeps its installed pipeline, the regions
    /// and bindings its host gave it, and its region-copy pipeline, and rebuilds at the extent it is demanded at the next
    /// time it renders, with fresh history, as after a device loss. A capture armed on it is left armed.</summary>
    internal void ReleaseUnnamed() {
        CancelBuilds();
        ReleaseGraph();
    }

    /// <summary>Gets how many submissions the node has made.</summary>
    internal long SubmissionCount => m_submissions;
    /// <summary>Gets the fence of the node's latest submission, or <see langword="null"/> when it has made none since its
    /// device objects were last released.</summary>
    internal IGpuSubmissionFence? LatestSubmission => m_lastSubmissionFence;

    /// <summary>Releases a node its host has replaced, without draining the device. The host calls it only once a
    /// submission ordered after every reader of the node's objects has completed: on the one queue, that is the
    /// successor's <see cref="RetirementLag"/>th submission after the replacement, the same rule the node applies to an
    /// image it stops publishing.</summary>
    internal void DisposeRetired() {
        if (m_disposed) {
            return;
        }
        m_disposed = true;
        m_capture.Refuse(error: new ObjectDisposedException(objectName: nameof(ShaderPipelineRenderNode)));
        Release(wait: false);
    }

    // Every queue key is the latest submitted count at insertion, so keys are monotone even when a publication
    // waits longer than a graph retired after it. The slot proof is the only completion source for this queue.
    private void QueueRetirement(RetiredGraph retired) {
        m_retired.Retire(after: checked((ulong)m_submissions), item: retired);
        m_retiredBytes = checked(m_retiredBytes + retired.Bytes);
    }
    private void CompleteRetirement(RetiredGraph retired) {
        m_retiredBytes -= retired.Bytes;
        retired.Dispose(completed: true, node: this);
    }
    // Poll slots, never retired objects' copies of reusable fences. WaitSlot proves completion before reuse and
    // settles abandonment before advancing the count; a lost device throws without advancing it.
    private void RetireCompleted() {
        for (var slot = 0; slot < m_slots.Length; slot++) {
            if ((m_slots[slot] is { Fence: { } fence } frame) && frame.Submission > m_completedSubmissions &&
                Signaled(fence) && frame.Submission > m_completedSubmissions) {
                WaitSlot(slot);
            }
        }
        ReleaseCompletedRetirements();
    }
    private void ReleaseCompletedRetirements() {
        var before = m_retired.Count + m_retiredPublications.Count;
        for (var index = m_retiredPublications.Count - 1; index >= 0; index--) {
            var retired = m_retiredPublications[index];
            retired.ReleasePublication(node: this);
            if (retired.ReadersCompleted) {
                retired.Dispose(completed: true, node: this);
            } else if (retired.ReadyForSubmission(node: this)) {
                QueueRetirement(retired);
            } else {
                continue;
            }
            m_retiredPublications.RemoveAt(index);
        }
        m_retired.Release(completed: checked((ulong)m_completedSubmissions), release: m_completeRetirement ??= CompleteRetirement);
        if (before != m_retired.Count + m_retiredPublications.Count) { SettleReservation(); }
    }

    /// <summary>Completes displaced borrowed publications against the runtime frame's final submission, ordered
    /// after every reader. Called even when this producer stands. The submitter's slot owns the completion callback
    /// until its fence has finished, so resetting or disposing that fence cannot erase the completion.</summary>
    /// <param name="submitter">The last node that actually submitted this frame, or null when none did.</param>
    internal void RetireAfterConsumers(ShaderPipelineRenderNode? submitter) {
        foreach (var retired in m_retiredPublications) {
            if (retired.AwaitingConsumers && submitter is not null) {
                retired.ArmAfterConsumers(submitter);
            }
        }
        RetireCompleted();
    }
    // Releases everything queued or held without claiming completion: the caller drained or lost the device.
    private void ReleaseRetired() {
        m_retired.Release(ulong.MaxValue, retired => retired.Dispose(completed: false, node: this));
        foreach (var retired in m_retiredPublications) { retired.Dispose(completed: false, node: this); }
        foreach (var held in m_held) {
            if (held.Lease is { } lease) { lease.Retire(); }
            else { held.Resource!.Dispose(); }
        }
        m_retiredPublications.Clear();
        m_retiredBytes = 0;
        m_completedSubmissions = m_submissions;
        m_held.Clear();
        ReleaseReservation();
        m_lastSubmissionFence = null;
        m_firstSubmission = null;
        m_completedSubmission = false;
    }
    // Arms the first-submission watch with the fence of a submission just made, when none is armed and none completed.
    private void NoteSubmitted(IGpuSubmissionFence fence) {
        if (
            !m_completedSubmission &&
            (m_firstSubmission is null)
        ) {
            m_firstSubmission = fence;
        }
    }
    // Records that the node waited on, or found signaled, a slot's fence: when it is the first submission's, that
    // submission has completed.
    private void NoteWaited(IGpuSubmissionFence fence) {
        CompleteRenderFence(fence: fence);

        if (ReferenceEquals(
            objA: fence,
            objB: m_firstSubmission
        )) {
            m_firstSubmission = null;
            m_completedSubmission = true;
        }
    }

    // An owned published allocation or image copy, detached from replaced objects. Leased marks an image another
    // instance owns, held under the node's existing image lease. Buffers never take such a lease.
    private readonly record struct HeldResource(nint Handle, IDisposable? Resource, ulong Bytes, GpuImageLease? Lease = null,
        ShaderPipelineResourceKind Kind = ShaderPipelineResourceKind.Image) {
        public bool Leased => Lease.HasValue;
    }
    // Objects replaced by an install or a selection, or a held allocation no longer published, waiting for the submission
    // that retires them. Publications wait for transfer, a reader-lag submission, or a notification held by the
    // runtime frame's actual last reader. No retired object retains a reusable fence.
    private sealed class RetiredGraph(RuntimePass[] passes, RuntimeResource[] resources, PreviewPass? preview, IDisposable? allocation, ulong bytes, long afterSubmission, IGpuBuffer[]? publishedBorrowedBuffers = null) {
        private readonly IGpuBuffer[] m_publishedBorrowedBuffers = (publishedBorrowedBuffers ?? []);

        public long AfterSubmission { get; private set; } = afterSubmission;
        public ulong Bytes { get; } = bytes;
        public bool HoldsBorrowedPublication { get; private set; } = (publishedBorrowedBuffers is { Length: > 0 });

        public bool AwaitingConsumers { get; private set; }
        public bool ReadersCompleted { get; private set; }
        private bool m_consumerCompletion;

        public bool ReadyForSubmission(ShaderPipelineRenderNode node) =>
            !HoldsBorrowedPublication && !m_consumerCompletion && node.m_submissions >= AfterSubmission;

        public void ArmAfterConsumers(ShaderPipelineRenderNode submitter) {
            AwaitingConsumers = false;
            m_consumerCompletion = true;
            submitter.HoldUntilLatestSubmission(lease: new GpuImageLease(ImageViewHandle: 0, Release: CompleteReaders));
        }

        private void CompleteReaders(int _) {
            ReadersCompleted = true;
        }

        public void ReleasePublication(ShaderPipelineRenderNode node) {
            if (!HoldsBorrowedPublication) { return; }
            var allTransferred = true;

            foreach (var buffer in m_publishedBorrowedBuffers) {
                if (node.InstalledRetainsBorrowedBuffer(buffer: buffer)) { continue; }
                allTransferred = false;
                if (node.IsPublishedBuffer(handle: buffer.BufferHandle)) { return; }
            }
            HoldsBorrowedPublication = false;
            AwaitingConsumers = !allTransferred;
            AfterSubmission = (node.m_submissions + (allTransferred ? 0 : RetirementLag));
        }
        // A retirement the node proved complete tells the graph's readback passes every slot completed before they are
        // released; a drained or lost release proves nothing to them.
        public void Dispose(ShaderPipelineRenderNode node, bool completed) {
            if (completed) {
                for (var slot = 0; (slot < node.m_inFlight); slot++) { CompleteReadbacks(passes: passes, slot: slot); }
            }
            node.DisposeGraph(
                passes: passes,
                resources: resources
            );
            preview?.Dispose();
            allocation?.Dispose();
        }
    }
}
