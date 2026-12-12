namespace Puck.Abstractions.Gpu;

/// <summary>
/// The submissions one device's queue defers while a batch is open (<see cref="IGpuQueueSubmitter.BeginBatch"/>), handed
/// to the queue together, in their order. The last fenced submission of a hand-over owns its fence: the backend arms it
/// once the entries reach the queue, and every other fenced submission's fence in that hand-over answers from it
/// (<see cref="GpuBatchedSubmissionFence"/>). Both backends' batches are this one class; a backend supplies only how its
/// deferred entries reach the queue and arm the owner.
/// <para>The invariant every backend keeps: anything put on the device's queue follows every submission made before
/// it. A backend enforces it at one door, the read of its native queue (Direct3D 12's
/// <c>DirectXDeviceContext.CommandQueueHandle</c>, Vulkan's <c>VulkanLogicalDevice.GraphicsQueue</c>), which calls
/// <see cref="Split"/>; a wait on a deferred fence splits too. Splitting keeps the batch open, so later submissions are
/// still deferred; only <see cref="Flush"/> closes it.</para>
/// <para>What a fence proves follows from it: a fence answers from a signal queued after its own entries, so once it
/// reads signaled its submission and every submission made before it have completed. It proves nothing about a
/// submission made after it, even one deferred in the same batch. A fenced submission whose category answers from a
/// signal of its own (<see cref="GpuQueueWork.OwnsSignal"/>: a background job's, an upload's) is answered from its own
/// hand-over's signal, never from a later frame's work: work of another category, deferred behind one, first hands the
/// batch to the queue (<see cref="GpuSubmissionBatch{TEntry}.Admit"/>).</para>
/// <para>Every hand-off counts in <see cref="GpuQueueWork"/>: its execute under the cause the split names and the
/// category of the code that split it, and each list under the category it was deferred with. The backend counts the
/// owner's signal at its native call.</para>
/// Single-threaded, like every pump-thread GPU object.
/// </summary>
public abstract class GpuSubmissionBatch {
    private protected GpuSubmissionBatch() { }

    /// <summary>Gets whether a batch is open: a submission made now is deferred.</summary>
    public bool IsOpen => Volatile.Read(ref m_thread) != 0;
    private int m_thread;
    internal bool HandingOver { get; private protected set; }

    // Workers may record in parallel with the hand-off. A queue read on one of those workers must
    // never take the pump's entries, change their order or submit the same fence a second time.
    private protected void RequireSubmitter() {
        var thread = Volatile.Read(ref m_thread);
        if (thread != 0 && thread != Environment.CurrentManagedThreadId) {
            throw new InvalidOperationException($"Only thread {thread} may submit the open GPU batch. Thread {Environment.CurrentManagedThreadId} tried to change it.");
        }
    }

    /// <summary>Checks the thread before a backend changes this batch or the waits carried by its next submission.</summary>
    /// <exception cref="InvalidOperationException">Another thread owns the batch or a hand-off is in progress.</exception>
    public void RequireWritable() {
        RequireSubmitter();
        if (HandingOver) { throw new InvalidOperationException($"Thread {m_thread} is already submitting this GPU batch."); }
    }

    /// <summary>Opens the batch; opening an open batch keeps it open.</summary>
    public void Begin() {
        _ = Interlocked.CompareExchange(ref m_thread, Environment.CurrentManagedThreadId, 0);
        RequireWritable();
    }
    /// <summary>Hands the deferred submissions to the queue and closes the batch.</summary>
    public void Flush() {
        RequireWritable();
        try { Split(cause: GpuQueueCause.BatchEnd); }
        finally { Volatile.Write(ref m_thread, 0); }
    }
    /// <summary>Hands the deferred submissions to the queue and keeps the batch open: whatever reaches the queue next
    /// follows every submission made before it. Issues prepared mappings even when no commands are pending.</summary>
    /// <param name="cause">The reason the deferred work reaches the queue now, which the hand-off's execute counts
    /// under.</param>
    public abstract void Split(GpuQueueCause cause);
}

/// <summary>A <see cref="GpuSubmissionBatch"/> whose deferred work is a list of backend entries.</summary>
/// <typeparam name="TEntry">What one deferred submission adds: a command-list token, or a whole submit info.</typeparam>
public abstract class GpuSubmissionBatch<TEntry> : GpuSubmissionBatch {
    // The bind goes after every earlier reader and before admission of the first submission that could
    // use the new pages. A producer racing admission cannot have published a lease used by that submission.
    /// <summary>Gets this device generation's prepared mappings, if supported.</summary>
    protected virtual GpuBufferMappings? Mappings => null;
    private readonly List<TEntry> m_entries = [];
    private readonly List<GpuQueueCategory> m_owners = [];
    private readonly List<GpuBatchedSubmissionFence> m_fences = [];
    // The background jobs' fences deferred since the last hand-over, and how many of them have since had work that does
    // not answer from its own signal deferred behind them. Admit hands the batch over before such work, so the second
    // stays zero unless a derived batch defers past Admit; Split counts both (GpuQueueWork.Jobs).
    private int m_jobs;
    private int m_lateJobs;
    // Whether a fenced submission that answers from its own signal (GpuQueueWork.OwnsSignal) is deferred with no work of
    // another category behind it; the next such work hands the batch over first.
    private bool m_signalOwed;

    /// <summary>Claims the fence before any queue access, including an immediate submit or empty checkpoint.
    /// Readies the batch to defer a submission made now under the calling thread's
    /// <see cref="GpuQueueWork.Current"/> category. A submission whose category does not answer from its own signal
    /// (<see cref="GpuQueueWork.OwnsSignal"/>), made while a fenced submission whose category does is deferred, first
    /// hands the deferred work to the queue (<see cref="GpuQueueCause.OwnSignal"/>), so that fence answers from the
    /// hand-over's signal rather than from the work deferred after it. <see cref="TryDefer"/> calls it; a derived batch
    /// that copies a submission into its own lists calls it before copying, since the hand-over it may make submits and
    /// clears those lists. A hand-over that fails rethrows its failure and leaves <paramref name="fence"/> abandoned
    /// (<see cref="GpuBatchedSubmissionFence.MarkAbandoned"/>), since nothing of its submission reached the queue.</summary>
    /// <param name="empty">Whether the submission carries no commands.</param>
    /// <param name="fence">The fence the submission arms, or <see langword="null"/>; it must have no submission
    /// outstanding.</param>
    /// <returns><see langword="true"/> when the batch is open and the submission is to be deferred; otherwise the caller
    /// submits it now.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="fence"/> has a submission outstanding.</exception>
    protected bool Admit(GpuBatchedSubmissionFence? fence, bool empty) {
        RequireWritable();
        fence?.BeginSubmission();
        try {
            if (Mappings is { Pending: true }) { Split(GpuQueueCause.QueueDoor); }
            if (!IsOpen) { return false; }
            if (empty) {
                if (fence is not null) { Split(cause: GpuQueueCause.EmptyFence); }
                return false;
            }
            if (m_signalOwed && !GpuQueueWork.OwnsSignal(category: GpuQueueWork.Current)) {
                Split(cause: GpuQueueCause.OwnSignal);
            }
        } catch {
            Refuse(fence: fence);
            throw;
        }

        return true;
    }
    /// <summary>Abandons the fence of a submission <see cref="Admit"/> took that a derived batch then failed to defer (its
    /// own lists could not take the submission), so the fence reports that nothing of it reached the queue rather than
    /// reading complete.</summary>
    /// <param name="fence">The fence claimed by admission, or <see langword="null"/>.</param>
    protected static void Refuse(GpuBatchedSubmissionFence? fence) => fence?.MarkAbandoned();
    /// <summary>Defers a submission when the batch is open and the submission is not empty, its lists counted under the
    /// calling thread's <see cref="GpuQueueWork.Current"/> category, after any hand-over <see cref="Admit"/> makes.
    /// Even an immediate submission leaves its fence pending until the backend arms or abandons it.</summary>
    /// <param name="entries">The submission's entries.</param>
    /// <param name="lists">The number of command lists the entries carry.</param>
    /// <param name="fence">The fence it arms, or <see langword="null"/>; it must have no submission outstanding.</param>
    /// <returns><see langword="true"/> when the submission was deferred; otherwise the caller submits it now.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="fence"/> has a submission outstanding.</exception>
    public bool TryDefer(ReadOnlySpan<TEntry> entries, int lists, GpuBatchedSubmissionFence? fence) {
        if (!Admit(fence: fence, empty: entries.IsEmpty)) { return false; }
        DeferAdmitted(entries, lists, fence);
        return true;
    }

    /// <summary>Stores a submission that passed <see cref="Admit"/>. If reserving space fails, its fence is
    /// abandoned and earlier submissions keep their order.</summary>
    /// <param name="entries">The backend entries, in queue order.</param>
    /// <param name="lists">The number of command lists they carry.</param>
    /// <param name="fence">The fence claimed by admission, or <see langword="null"/>.</param>
    protected void DeferAdmitted(ReadOnlySpan<TEntry> entries, int lists, GpuBatchedSubmissionFence? fence) {
        var category = GpuQueueWork.Current;
        var background = GpuQueueWork.IsBackground(category: category);
        var ownsSignal = GpuQueueWork.OwnsSignal(category: category);

        try {
            _ = m_entries.EnsureCapacity(capacity: (m_entries.Count + entries.Length));
            _ = m_owners.EnsureCapacity(capacity: (m_owners.Count + lists));
            if (fence is not null) { _ = m_fences.EnsureCapacity(capacity: (m_fences.Count + 1)); }
        } catch {
            Refuse(fence: fence);

            throw;
        }
        // Nothing below allocates or throws: the lists hold room for the submission.
        fence?.Defer(batch: this);
        foreach (var entry in entries) { m_entries.Add(item: entry); }
        for (var list = 0; (list < lists); list++) { m_owners.Add(item: category); }
        if (fence is not null) {
            m_fences.Add(item: fence);
            if (background) { m_jobs++; }
            if (ownsSignal) { m_signalOwed = true; }
        }
        if (!ownsSignal) {
            m_lateJobs = m_jobs;
            m_signalOwed = false;
        }
    }
    /// <inheritdoc/>
    public sealed override void Split(GpuQueueCause cause) {
        RequireSubmitter();
        // The backend itself can read the queue to issue sparse operations or drain behind a refused
        // signal. That read is part of this hand-off. It cannot submit these entries again.
        if (HandingOver && cause == GpuQueueCause.QueueDoor) { return; }
        if (HandingOver) { throw new InvalidOperationException($"Thread {Environment.CurrentManagedThreadId} cannot split its GPU batch during submission ({cause})."); }
        if (m_entries.Count != 0) { SubmitPending(cause); }
        Mappings?.Issue();
    }

    private void SubmitPending(GpuQueueCause cause) {
        var owner = ((m_fences.Count == 0) ? null : m_fences[^1]);
        // Taken before the hand-over, which moves it when it drains the queue behind a refused signal.
        var ownerGeneration = (owner?.Generation ?? 0L);
        var jobs = m_jobs;
        var lateJobs = m_lateJobs;

        HandingOver = true;
        m_jobs = 0;
        m_lateJobs = 0;
        m_signalOwed = false;
        try {
            GpuQueueWork.Process.Execute(cause: cause, owners: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_owners));
            GpuQueueWork.Process.Jobs(handed: jobs, late: lateJobs);
            if (cause == GpuQueueCause.BatchEnd) { GpuQueueWork.Process.Batch(); }
            Submit(entries: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_entries), owner: owner);
        } finally {
            // An owner the backend left deferred never reached the queue: the backend arms it (or marks it run, or
            // faulted) once its entries are on the queue. Its submissions then ran nowhere, so every fence of the batch
            // is abandoned, a state each reports rather than reading complete. Otherwise every fence answers from the
            // owner, which reports its device's loss or its fault itself.
            try {
                var abandoned = owner is { ReachedQueue: false };
                foreach (var fence in m_fences) {
                    if (!fence.IsPending) { continue; }
                    if (abandoned) { fence.MarkAbandoned(); }
                    else { fence.Alias(generation: ownerGeneration, owner: owner!); }
                }
            } finally {
                m_entries.Clear();
                m_owners.Clear();
                m_fences.Clear();
                HandingOver = false;
            }
        }
    }
    /// <summary>Puts the deferred entries on the queue in their order and arms <paramref name="owner"/>
    /// (<see cref="GpuBatchedSubmissionFence.MarkArmed"/>) once its signal is on the queue behind them. Reads the
    /// backend's native queue without passing its door, since these entries are what the door hands over. The base class
    /// has already counted the execute; the backend counts the owner's signal.</summary>
    /// <param name="entries">The deferred entries, in their order; never empty.</param>
    /// <param name="owner">The last fenced submission's fence, or <see langword="null"/>.</param>
    protected abstract void Submit(ReadOnlySpan<TEntry> entries, GpuBatchedSubmissionFence? owner);
}
