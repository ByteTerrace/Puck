using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// Collects one render node's GPU work per submission and per pass, and publishes a submission's counts only once
/// the GPU is known to have finished it. The node wraps its neutral GPU services with <see cref="GpuWorkCounting"/>
/// over this ledger, so every counted call lands here; the node itself only says which pass it is in. The kinds a
/// pass's kernels count on the GPU (<see cref="GpuWork.KernelKinds"/>) join a submission's pass rows when it completes,
/// read from the readback slot the node named for it (<see cref="ReadOnCompletion"/>).
/// <para>
/// The ledger holds one record per frame in flight plus one, all allocated up front. A record opens at the first
/// counted call or pass change after the previous submission and seals when the wrapped queue submitter submits,
/// which gives it the next submission identity: one for the first, increasing by one per submission, never reused.
/// A sealed record is published when its fence is waited or <see cref="Poll"/> finds the fence signaled, but only if
/// it is newer than the submission already published; completing a submission also retires every older one, because
/// one queue runs submissions in order. When every record is still pending, opening a record reuses the oldest
/// pending one, whose counts are dropped and never published.
/// </para>
/// <para>
/// Each record keeps the pass labels and revision it was recorded under, so a submission still in flight across a
/// <see cref="Configure"/> publishes under its own labels. <see cref="Configure"/> and <see cref="Invalidate"/>
/// withdraw the published sample: nothing is available again until a newer submission completes.
/// <see cref="Invalidate"/> also drops every record not yet published, so only a submission sealed after it can be
/// published next.
/// </para>
/// <para>
/// Every member except <see cref="TryReadCompleted"/>, <see cref="TryRead"/>, <see cref="EnterLane"/> and
/// <see cref="LeaveLane"/> runs on the node's recording thread. Counted calls may also come from the threads that emit
/// the node's passes side by side (<see cref="EnterLane"/>), and from a build thread creating pipelines, so every count
/// is added interlocked and a record opens under a lock; a count made on a thread inside a lane goes to that lane's
/// pass, and any other to the pass the recording thread entered. <see cref="TryReadCompleted"/> and
/// <see cref="TryRead"/> may run on any thread: the published sample is double-buffered with a version, and a read that overlaps
/// a publication retries. Counting, sealing, completing, and reading allocate nothing once the records and samples
/// have grown to the configured pass count.
/// </para>
/// </summary>
public sealed partial class GpuWorkLedger : IGpuWorkSource, IWorkCounterSource {
    private const int Columns = GpuWork.SubmissionColumnCount;

    private readonly WorkCount[] m_lifetime = new WorkCount[GpuWork.LifetimeKindCount];

    private readonly Record[] m_records;

    private readonly GpuWorkSample[] m_snapshots = [new(), new()];
    private readonly Lock m_openGate = new();
    private int m_currentPass = -1;
    // The ledger and pass the calling thread's emission lane counts into (EnterLane), or null outside a lane.
    [ThreadStatic] private static GpuWorkLedger? LaneLedger;
    [ThreadStatic] private static int LanePass;
    private WorkClass[] m_classes = [];
    private string[] m_labels = [];
    private GpuWorkDetail[] m_details = [];

    private long m_lastSealed;
    private Record? m_open;
    private long m_published;
    private long m_revision;
    private long m_version;

    /// <summary>Initializes a new instance of the <see cref="GpuWorkLedger"/> class.</summary>
    /// <param name="name">The ledger's <see cref="IWorkCounterSource.Name"/>, naming the kind of node that owns it
    /// (<c>gpu.sdf-engine</c>, <c>gpu.overlay</c>).</param>
    /// <param name="framesInFlight">The number of submissions the node keeps in flight at once; the ledger allocates
    /// one record more than this.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not of the form <see cref="WorkKind.IsName"/> accepts.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesInFlight"/> is less than one.</exception>
    public GpuWorkLedger(string name, int framesInFlight) {
        _ = WorkKind.RequireSourceName(
            name: name,
            paramName: nameof(name)
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: framesInFlight
        );

        Name = name;

        m_records = new Record[(framesInFlight + 1)];

        for (var index = 0; (index < m_records.Length); index++) {
            m_records[index] = new Record();
        }
    }

    /// <summary>Gets whether a sealed submission waits on a fence that <see cref="Poll"/> would complete it by once the
    /// fence signals.</summary>
    public bool HasPending {
        get {
            foreach (var record in m_records) {
                if ((record.State == RecordState.Sealed) && (record.Fence is { } fence) && (fence.ArmedSubmission == record.Submission)) {
                    return true;
                }
            }

            return false;
        }
    }
    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public ReadOnlySpan<WorkKind> WorkKinds =>
        GpuWork.LifetimeKinds;

    /// <summary>Sets the passes and revision the next recorded work is counted under, and withdraws the published
    /// sample. Work already counted outside every pass since the last submission is kept and moves to the new
    /// passes.</summary>
    /// <param name="revision">The node's number for this pass configuration, reported with every sample recorded under it.</param>
    /// <param name="passLabels">The pass labels, in pass order; copied.</param>
    /// <param name="passClasses">What two runs of each pass may be held to agree on, in pass order and copied, or empty
    /// when every pass is <see cref="WorkClass.Deterministic"/>. A pass whose work follows the device (the SDF engine's
    /// region copies, which follow its residency policy) is <see cref="WorkClass.PerBackendDeterministic"/>: its counts
    /// read that class whatever their kinds declare.</param>
    /// <exception cref="ArgumentException">An element of <paramref name="passLabels"/> is <see langword="null"/>, or
    /// <paramref name="passClasses"/> is neither empty nor as long as <paramref name="passLabels"/>, or holds a class other
    /// than <see cref="WorkClass.Deterministic"/> or <see cref="WorkClass.PerBackendDeterministic"/>.</exception>
    /// <exception cref="InvalidOperationException">The work being recorded has already entered, skipped, or retained a pass.</exception>
    public void Configure(long revision, ReadOnlySpan<string> passLabels, ReadOnlySpan<WorkClass> passClasses = default) {
        if (
            !passClasses.IsEmpty &&
            (passClasses.Length != passLabels.Length)
        ) {
            throw new ArgumentException(
                message: $"{passClasses.Length} pass classes were given for {passLabels.Length} passes.",
                paramName: nameof(passClasses)
            );
        }

        foreach (var passClass in passClasses) {
            if (passClass is not (WorkClass.Deterministic or WorkClass.PerBackendDeterministic)) {
                throw new ArgumentException(
                    message: $"A pass is deterministic or per-backend-deterministic, not {passClass}.",
                    paramName: nameof(passClasses)
                );
            }
        }

        foreach (var label in passLabels) {
            if (label is null) {
                throw new ArgumentException(
                    message: "A pass label is null.",
                    paramName: nameof(passLabels)
                );
            }
        }

        if (m_open is { HasPassActivity: true }) {
            throw new InvalidOperationException(message: "The passes cannot change while the work being recorded has entered, skipped, or retained a pass.");
        }

        m_labels = passLabels.ToArray();
        m_details = [];
        m_classes = (passClasses.IsEmpty
            ? new WorkClass[passLabels.Length]
            : passClasses.ToArray()
        );
        m_revision = revision;
        m_open?.Rebind(
            classes: m_classes,
            labels: m_labels,
            revision: m_revision
        );
        Withdraw();
    }
    /// <summary>Drops the work counted since the last submission sealed, keeping the published sample and every sealed
    /// submission: setup a node does between submissions, such as installing or rebuilding its graph, belongs to no
    /// submission, whether it succeeded, failed partway, or ran after a device loss.</summary>
    /// <exception cref="InvalidOperationException">A pass is running.</exception>
    public void Discard() {
        if (m_currentPass >= 0) {
            throw new InvalidOperationException(message: $"Pass {m_currentPass} is still running; leave it before discarding the work being recorded.");
        }

        DiscardTransfers(record: m_open);
        m_open?.Free();
        m_open = null;
    }
    /// <summary>Marks a pass as running; the work counted until <see cref="LeavePass"/> is that pass's.</summary>
    /// <param name="pass">The zero-based pass index in the configured labels.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pass"/> is not a configured pass.</exception>
    /// <exception cref="InvalidOperationException">A pass is already running, or this submission already skipped or retained <paramref name="pass"/>.</exception>
    public void EnterPass(int pass) {
        var record = OpenRecord();

        ValidatePass(
            pass: pass,
            record: record
        );

        if (m_currentPass >= 0) {
            throw new InvalidOperationException(message: $"Pass {m_currentPass} is still running; leave it before entering pass {pass}.");
        }

        if (record.States[pass] is GpuPassState.Skipped or GpuPassState.Standing) {
            throw new InvalidOperationException(message: $"Pass {pass} was {record.States[pass]} in this submission.");
        }

        record.States[pass] = GpuPassState.Executed;
        record.HasPassActivity = true;
        m_currentPass = pass;
    }
    /// <summary>Withdraws the published sample and drops every submission not yet published, for a reset, a resize,
    /// or a release of the node's GPU resources. The next sample is a submission sealed after this call.</summary>
    public void Invalidate() {
        DiscardTransfers(record: m_open);
        foreach (var record in m_records) {
            record.Free();
        }

        m_currentPass = -1;
        m_open = null;
        Withdraw();
    }
    /// <summary>Counts what the calling thread records next under a pass the recording thread already entered in the work
    /// being recorded, while other threads emit other passes of the same submission side by side: a count made on this
    /// thread goes to <paramref name="pass"/> until <see cref="LeaveLane"/>, whatever pass the recording thread is in. The
    /// recording thread opens the record and enters and leaves each pass before any lane emits it, so a lane changes no
    /// state but its own thread's.</summary>
    /// <param name="pass">The zero-based pass index in the configured labels, which this submission executed.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pass"/> is not a configured pass.</exception>
    /// <exception cref="InvalidOperationException">The calling thread is already in a lane, no record is open, or the open
    /// record did not execute <paramref name="pass"/>.</exception>
    public void EnterLane(int pass) {
        if (LaneLedger is not null) {
            throw new InvalidOperationException(message: $"The thread is already in pass {LanePass}'s lane; leave it before entering pass {pass}'s.");
        }

        var record = (Volatile.Read(location: ref m_open) ?? throw new InvalidOperationException(message: "No submission is being recorded."));

        ValidatePass(pass: pass, record: record);
        if (record.States[pass] != GpuPassState.Executed) {
            throw new InvalidOperationException(message: $"Pass {pass} is emitted in a lane but the submission did not execute it.");
        }
        LanePass = pass;
        LaneLedger = this;
    }
    /// <summary>Ends the calling thread's lane (<see cref="EnterLane"/>); its counts go to the recording thread's pass
    /// again.</summary>
    public void LeaveLane() => LaneLedger = null;
    /// <summary>Ends the running pass; the work counted next is outside every pass until another pass is entered.</summary>
    /// <exception cref="InvalidOperationException">No pass is running.</exception>
    public void LeavePass() {
        if (m_currentPass < 0) {
            throw new InvalidOperationException(message: "No pass is running.");
        }

        m_currentPass = -1;
    }
    /// <summary>Publishes the newest pending submission whose fence has signaled, without waiting. A node calls it
    /// once per produced frame, paused or not.</summary>
    public void Poll() {
        while (true) {
            Record? next = null;

            foreach (var record in m_records) {
                if ((record.State == RecordState.Sealed) && (record.Fence is { } fence) &&
                    (fence.ArmedSubmission == record.Submission) && ReadsSignaled(fence: fence) &&
                    ((next is null) || (record.Submission < next.Submission))) { next = record; }
            }
            if (next is null) { return; }
            // Physical records wrap independently of submission order. Read every ready earlier slot before a
            // newer completion retires it, as Complete does for an explicitly waited later submission.
            Complete(submission: next.Submission);
        }
    }
    /// <summary>Names where the work being recorded leaves the counts its kernels write on the GPU: once the submission
    /// completes, and before it is published, <paramref name="readback"/> adds what <paramref name="slot"/> holds to its
    /// pass rows. The last call before the submission seals wins; a submission never named reads none.</summary>
    /// <param name="readback">The counter buffers the submission's passes count into.</param>
    /// <param name="slot">The readback slot the submission copies its counts into, which it must not share with another
    /// submission in flight.</param>
    /// <exception cref="ArgumentNullException"><paramref name="readback"/> is <see langword="null"/>.</exception>
    public void ReadOnCompletion(IGpuWorkReadback readback, int slot) {
        ArgumentNullException.ThrowIfNull(readback);

        var record = OpenRecord();

        record.Readback = readback;
        record.ReadbackSlot = slot;
    }
    /// <summary>Records whether the open submission's passes counted their own kernel work into their rows. A submission
    /// reads as counted unless this says otherwise, so a source with nothing to gate never calls it; the sample then
    /// carries <see cref="GpuWorkSample.KernelCountsIncluded"/> as given.</summary>
    /// <param name="counted"><see langword="false"/> when the passes' counting was switched off for the submission, so
    /// the pass rows' kernel counts read zero.</param>
    public void MarkKernelCounts(bool counted) {
        OpenRecord().KernelCounts = counted;
    }
    /// <summary>Marks a pass as not run in the work being recorded, so its sample reads skipped rather than zero.</summary>
    /// <param name="pass">The zero-based pass index in the configured labels.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pass"/> is not a configured pass.</exception>
    /// <exception cref="InvalidOperationException">This submission already executed <paramref name="pass"/>.</exception>
    public void SkipPass(int pass) => OmitPass(pass: pass, state: GpuPassState.Skipped);
    /// <summary>Marks a pass as retaining its earlier output without recording work in this submission.</summary>
    /// <param name="pass">The zero-based pass index in the configured labels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The pass is not a configured pass.</exception>
    /// <exception cref="InvalidOperationException">This submission already executed the pass.</exception>
    public void StandPass(int pass) => OmitPass(pass: pass, state: GpuPassState.Standing);

    private void OmitPass(int pass, GpuPassState state) {
        var record = OpenRecord();

        ValidatePass(
            pass: pass,
            record: record
        );

        if (record.States[pass] == GpuPassState.Executed) {
            throw new InvalidOperationException(message: $"Pass {pass} already executed in this submission.");
        }

        record.States[pass] = state;
        record.HasPassActivity = true;
    }

    /// <inheritdoc/>
    public bool TryRead(WorkKind kind, out long value) {
        var kinds = GpuWork.LifetimeKinds;

        for (var index = 0; (index < kinds.Length); index++) {
            if (ReferenceEquals(
                objA: kinds[index],
                objB: kind
            )) {
                value = m_lifetime[index].Value;

                return true;
            }
        }

        value = 0L;

        return false;
    }
    /// <inheritdoc/>
    public bool TryReadCompleted(GpuWorkSample sample) {
        ArgumentNullException.ThrowIfNull(sample);

        while (true) {
            var version = Volatile.Read(location: ref m_version);

            // A sample that already holds this version's snapshot, copied whole, holds what a copy would write.
            if (!sample.Holds(ledger: this, version: version)) {
                sample.CopyFrom(source: m_snapshots[((int)(version & 1L))]);
            }
            Interlocked.MemoryBarrier();

            if (Volatile.Read(location: ref m_version) == version) {
                sample.Copied(ledger: this, version: version);

                return (sample.Submission != 0L);
            }
        }
    }

    // A submission whose fence reports it abandoned is not ready: its node's wait drops its record (Abandon).
    private static bool ReadsSignaled(GpuWorkCountingFence fence) {
        try {
            return fence.IsSignaled;
        } catch (GpuSubmissionAbandonedException) {
            return false;
        }
    }
    // Drops a sealed submission that never reached the queue: its counts were never written and are never published.
    internal void Abandon(long submission) {
        if (submission == 0L) { return; }

        foreach (var record in m_records) {
            if ((record.State == RecordState.Sealed) && (record.Submission == submission)) {
                record.Free();
            }
        }
    }
    internal void Complete(long submission, GpuTransferCounts? transferPrefix = null) {
        Record? completed = null;

        foreach (var record in m_records) {
            if ((record.State == RecordState.Sealed) && (record.Submission == submission)) {
                completed = record;
            }
        }

        // A fence owns its exact prefix even when the bounded sample record has wrapped or was invalidated.
        if (transferPrefix is { } prefix) { CompleteTransfers(submission, prefix); }
        else if (completed is not null) { CompleteTransfers(submission, completed.TransferPrefix); }
        if (completed is null) { return; }

        if (submission > m_published) {
            completed.Readback?.AddTo(
                counts: completed.Counts.AsSpan(
                    length: (((completed.Labels.Length + completed.Details.Length) + 1) * Columns),
                    start: 0
                ),
                rowCount: (completed.Labels.Length + completed.Details.Length),
                slot: completed.ReadbackSlot
            );
            ReconcileDetails(record: completed);
            Publish(record: completed);
            m_published = submission;
        }

        foreach (var record in m_records) {
            if ((record.State == RecordState.Sealed) && (record.Submission <= submission)) {
                record.Free();
            }
        }
    }

    internal void Count(int column, long amount) {
        var record = OpenRecord();
        var pass = (ReferenceEquals(objA: LaneLedger, objB: this) ? LanePass : m_currentPass);

        _ = Interlocked.Add(location1: ref record.Counts[(((pass + 1) * Columns) + column)], value: amount);
        CountTransfer(record, column, amount);
    }
    internal void CountCreated(int lifetimeIndex) =>
        m_lifetime[lifetimeIndex].IncrementShared();
    /// <summary>Counts one frame whose kernel counters could not grow to its passes' named detail rows
    /// (<see cref="GpuWork.WorkDetailsRefused"/>).</summary>
    public void CountDetailsRefused() =>
        m_lifetime[GpuWork.WorkDetailsRefusedIndex].IncrementShared();
    internal void Detach(GpuWorkCountingFence fence) {
        foreach (var record in m_records) {
            if (ReferenceEquals(
                objA: record.Fence,
                objB: fence
            )) {
                record.Fence = null;
            }
        }
    }
    /// <summary>Gets command counts on the submitting thread for the submission just sealed. Each indirect command
    /// counts once, regardless of the number of draws its arguments later generate.</summary>
    public (long Dispatches, long Draws) LastRecorded { get; private set; }

    internal long Seal(GpuWorkCountingFence? fence) {
        var record = OpenRecord();

        record.Fence = fence;
        record.State = RecordState.Sealed;
        record.Submission = ++m_lastSealed;
        // All emission lanes have joined. Count the outside row and the passes here, before a completion can add
        // generated work to the rows. Detail rows belong to kernel readback alone.
        long dispatches = 0, draws = 0;
        var counts = record.Counts;

        for (var offset = 0; (offset <= (record.Labels.Length * Columns)); offset += Columns) {
            dispatches += (counts[offset + GpuWork.DispatchesColumn] + counts[offset + GpuWork.IndirectDispatchesColumn]);
            draws += (counts[offset + GpuWork.DrawsColumn] + counts[offset + GpuWork.IndirectDrawsColumn]);
        }
        LastRecorded = (dispatches, draws);
        SealTransfers(record);
        m_currentPass = -1;
        m_open = null;

        return record.Submission;
    }

    // A count from an emission lane may be the first of a submission, beside another lane's, so the record opens under a
    // lock; once open, the reference is all a count reads.
    private Record OpenRecord() {
        if (Volatile.Read(location: ref m_open) is { } open) {
            return open;
        }
        lock (m_openGate) {
            return (m_open ?? OpenRecordLocked());
        }
    }
    private Record OpenRecordLocked() {
        Record? chosen = null;

        foreach (var record in m_records) {
            if (record.State == RecordState.Free) {
                chosen = record;

                break;
            }

            if ((chosen is null) || (record.Submission < chosen.Submission)) {
                chosen = record;
            }
        }

        chosen!.Open(
            classes: m_classes,
            labels: m_labels,
            revision: m_revision
        );
        chosen.BindDetails(details: m_details);
        m_open = chosen;

        return chosen;
    }
    private void Publish(Record record) {
        var passCount = record.Labels.Length;

        m_snapshots[((int)((m_version + 1L) & 1L))].Load(
            details: record.Details,
            classes: record.Classes,
            counts: record.Counts.AsSpan(
                length: (((passCount + record.Details.Length) + 1) * Columns),
                start: 0
            ),
            kernelCountsIncluded: record.KernelCounts,
            labels: record.Labels,
            revision: record.Revision,
            states: record.States.AsSpan(
                length: passCount,
                start: 0
            ),
            submission: record.Submission
        );
        _ = Interlocked.Increment(location: ref m_version);
    }
    private static void ValidatePass(int pass, Record record) =>
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            other: ((uint)record.Labels.Length),
            value: ((uint)pass),
            paramName: nameof(pass)
        );
    private void Withdraw() {
        m_snapshots[((int)((m_version + 1L) & 1L))].Clear();
        _ = Interlocked.Increment(location: ref m_version);
    }

    private enum RecordState : byte {
        Free = 0,
        Open = 1,
        Sealed = 2,
    }
    private sealed class Record {
        public WorkClass[] Classes = [];
        public long[] Counts = new long[Columns];

        public GpuWorkCountingFence? Fence;
        public bool HasPassActivity;
        public bool KernelCounts;

        public string[] Labels = [];
        public GpuWorkDetail[] Details = [];

        public IGpuWorkReadback? Readback;
        public int ReadbackSlot;
        public long Revision;
        public RecordState State;

        public GpuPassState[] States = [];

        public long Submission;
        public GpuTransferCounts Transfers;
        public GpuTransferCounts TransferPrefix;

        public void Free() {
            Fence = null;
            Readback = null;
            State = RecordState.Free;
        }
        public void Open(string[] labels, WorkClass[] classes, long revision) {
            Rebind(
                classes: classes,
                labels: labels,
                revision: revision
            );
            Counts.AsSpan(
                length: Columns,
                start: 0
            ).Clear();
            Fence = null;
            HasPassActivity = false;
            KernelCounts = true;
            Readback = null;
            State = RecordState.Open;
            Submission = 0L;
            Transfers = default;
            TransferPrefix = default;
        }
        // Keeps the outside row, which does not depend on the passes; clears every pass row and state.
        public void Rebind(string[] labels, WorkClass[] classes, long revision) {
            Details = [];
            Classes = classes;
            var countLength = ((labels.Length + 1) * Columns);

            if (Counts.Length < countLength) {
                var grown = new long[countLength];

                Counts.AsSpan(
                    length: Columns,
                    start: 0
                ).CopyTo(destination: grown);
                Counts = grown;
            }

            ArrayCapacity.EnsureScratch(ref States, labels.Length);

            Counts.AsSpan(
                length: (countLength - Columns),
                start: Columns
            ).Clear();
            States.AsSpan(
                length: labels.Length,
                start: 0
            ).Clear();
            Labels = labels;
            Revision = revision;
        }
        public void BindDetails(GpuWorkDetail[] details) {
            var length = checked((((Labels.Length + details.Length) + 1) * Columns));

            ArrayCapacity.EnsureLength(ref Counts, length);
            Counts.AsSpan(start: ((Labels.Length + 1) * Columns), length: (details.Length * Columns)).Clear();
            Details = details;
        }
    }
}
