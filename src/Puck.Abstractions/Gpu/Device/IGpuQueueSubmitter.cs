namespace Puck.Abstractions.Gpu;

/// <summary>
/// Submits recorded command buffers to the device's single graphics/compute queue — the one queue each backend's
/// device context exposes (the Vulkan logical device's graphics queue; the Direct3D 12 context's direct command
/// queue) — so every submission against a device context is serialized on the same queue. The submitter keeps a list of
/// external waits (<see cref="AddExternalWait"/>) that its next submission carries and then clears.
/// <para>A batch (<see cref="BeginBatch"/>, <see cref="FlushBatch"/>) defers the submissions made inside it and hands
/// them to the queue together, in their order, with their waits: a frame's render-graph nodes reach the queue in one
/// call rather than one each. Both backends defer through <see cref="GpuSubmissionBatch{TEntry}"/>. Anything that must
/// see the deferred work first splits the batch, handing that work to the queue and keeping the batch open: waiting on a
/// fence a deferred submission arms, <see cref="SubmitAndWait"/>, the device context's wait for idle, and every other
/// operation on the device's queue. Every fence a hand-over's submissions arm signals once that hand-over retires, so a
/// fence proves its own submission and every earlier one, never a later one; a background job's or an upload's fenced
/// submission deferred ahead of a frame's work takes a hand-over of its own (<see cref="GpuQueueWork.OwnsSignal"/>). An external wait may split the batch before the waiting submission.</para>
/// </summary>
public interface IGpuQueueSubmitter {
    /// <summary>Gets the device generation's single completion timeline, shared by every residency and wrapper.
    /// Its checkpoints flush this queue's deferred batch; reading completion never submits or waits.</summary>
    GpuQueueTimeline Timeline { get; }
    /// <summary>Adds a wait to the list the next submission carries: that submission, and on Direct3D 12 everything
    /// after it on the queue, starts only once the shared fence reaches the value. A consumer adds the wait for the value
    /// a producer's write signals when it acquires the image, before it records the submission that samples it, so the
    /// order is kept on the GPU and nothing blocks. A submission with no command buffers keeps the list for the next one.
    /// A wait whose fence has already reached its value (<see cref="GpuExternalWait.IsReached"/>) is dropped: the write
    /// it orders after has completed. Called on the thread that submits.</summary>
    /// <param name="wait">The fence, created on or imported into this device, and the value to wait for.</param>
    /// <exception cref="ArgumentException">The wait's value is zero, or its fence belongs to another backend.</exception>
    void AddExternalWait(GpuExternalWait wait);
    /// <summary>Submits one or more command buffers to the graphics queue and returns without waiting; the work
    /// completes asynchronously.</summary>
    /// <param name="commandBufferHandles">The command buffer handles to submit.</param>
    void Submit(ReadOnlySpan<nint> commandBufferHandles);
    /// <summary>Submits one or more command buffers to the graphics queue WITHOUT waiting, arming
    /// <paramref name="fence"/> to signal when this submission retires — the frame-ring submit. The fence must not
    /// have another submission outstanding (call <see cref="IGpuSubmissionFence.Wait"/> first).</summary>
    /// <param name="commandBufferHandles">The command buffer handles to submit.</param>
    /// <param name="fence">The submission fence to arm (created by <see cref="CreateSubmissionFence"/> on the same device).</param>
    void Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence);
    /// <summary>Submits one or more command buffers and blocks until the submitted work has drained (Vulkan waits for
    /// the queue to go idle; Direct3D 12 waits for the whole device). An empty span still drains all earlier work,
    /// including deferred submissions, and keeps external waits for the next nonempty submission.</summary>
    /// <param name="commandBufferHandles">The command buffer handles to submit.</param>
    void SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles);
    /// <summary>Opens a batch: the submissions made until <see cref="FlushBatch"/> are deferred and reach the queue
    /// together. Only the thread opening the batch can submit, split or close it. Opening it again on
    /// that thread keeps it open.</summary>
    void BeginBatch();
    /// <summary>Hands the batch's deferred submissions to the queue, in their order, and closes it; a closed batch with
    /// nothing deferred does nothing.</summary>
    void FlushBatch();
    /// <summary>Creates a reusable submission fence on the bound device, for the fenced
    /// <see cref="Submit(ReadOnlySpan{nint}, IGpuSubmissionFence)"/> overload.</summary>
    /// <param name="name">The owner and slot to identify in a failed submission or stalled wait.</param>
    /// <returns>The created fence. Waiting before any fenced submit is a no-op.</returns>
    IGpuSubmissionFence CreateSubmissionFence(GpuObjectName name = default);
}
