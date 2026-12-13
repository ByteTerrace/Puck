using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>What one unit of a <see cref="BackgroundJob"/> answers.</summary>
public enum JobStep {
    /// <summary>The job has more work: it is queued again at its rank and resumes in a later unit, on whichever worker
    /// takes it.</summary>
    Continue,
    /// <summary>The job has finished: it settles as completed and its result goes to its channel.</summary>
    Done,
}

/// <summary>Where a <see cref="BackgroundJob"/> stands in its pool.</summary>
public enum JobStatus {
    /// <summary>Never submitted.</summary>
    Idle,
    /// <summary>Submitted and waiting for its run-after predecessors to settle; no queue holds it.</summary>
    Waiting,
    /// <summary>Runnable, in its owner's queue, a job whose admission was deferred included.</summary>
    Queued,
    /// <summary>A worker runs one of its units, or admits it before its first.</summary>
    Running,
    /// <summary>Settled: its last unit answered <see cref="JobStep.Done"/>.</summary>
    Completed,
    /// <summary>Settled: a unit threw; the exception travels with the job through its channel.</summary>
    Faulted,
    /// <summary>Settled: cancelled before it finished; the job went to its channel's discard action.</summary>
    Cancelled,
}

/// <summary>
/// The storage a background job admits from the process's byte account before its first unit runs: its workspace and its
/// result storage, as one simultaneous peak reserved through a <see cref="MemoryAccount.Owner"/>
/// (<see cref="MemoryAccount.Owner.TryReserve"/>). The pool asks for it when the job is next to run; a refusal defers the
/// job, which holds its place in its owner's queue (no later job of the owner is admitted before it), and the job is asked
/// for again once the account's room moves (<see cref="MemoryAccount.RoomEpoch"/>) or once nothing else of its owner holds
/// an admission, when it is admitted whatever the room says, so an owner's work always settles.
/// </summary>
public readonly record struct JobAdmission {
    /// <summary>Initializes a new instance of the <see cref="JobAdmission"/> struct.</summary>
    /// <param name="memory">The account owner the job's storage is charged to; one per job that runs at a time.</param>
    /// <param name="peak">The most bytes the job's workspace and result hold at once.</param>
    /// <exception cref="ArgumentNullException"><paramref name="memory"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> is negative.</exception>
    public JobAdmission(MemoryAccount.Owner memory, long peak) {
        ArgumentNullException.ThrowIfNull(argument: memory);
        ArgumentOutOfRangeException.ThrowIfNegative(value: peak);

        Memory = memory;
        Peak = peak;
    }

    /// <summary>Gets the account owner the job's storage is charged to, or <see langword="null"/> for a job that admits
    /// nothing.</summary>
    public MemoryAccount.Owner? Memory { get; }
    /// <summary>Gets the most bytes the job's workspace and result hold at once.</summary>
    public long Peak { get; }
    /// <summary>Gets whether the reservation stays with <see cref="Memory"/> once the job settles: a slot the owner's
    /// later jobs resize, which the owner releases itself. By default the pool releases the promise as the job settles,
    /// and what the job's result still holds stays charged to <see cref="Memory"/>.</summary>
    public bool KeepsReservation { get; init; }
}

/// <summary>
/// The context of one unit of a <see cref="BackgroundJob"/>: when the unit started against the pool's bound
/// (<see cref="JobPool.UnitBound"/>), whether the job has been cancelled, and the fork its nested parallel work opens,
/// which runs at the job's own class.
/// </summary>
public readonly ref struct JobUnit {
    private readonly JobPool m_pool;

    internal JobUnit(JobPool pool, BackgroundJob job, long started) {
        m_pool = pool;
        Job = job;
        Started = started;
    }

    /// <summary>Gets the job the unit belongs to.</summary>
    public BackgroundJob Job { get; }
    /// <summary>Gets the class the job runs at, its owner's.</summary>
    public JobClass Class => Job.Owner!.Class;
    /// <summary>Gets when the unit started, as a <see cref="Stopwatch"/> timestamp.</summary>
    public long Started { get; }
    /// <summary>Gets whether the unit has held its worker for <see cref="JobPool.UnitBound"/> or more: a job working
    /// through a list returns <see cref="JobStep.Continue"/> at the first item boundary past it.</summary>
    public bool Spent => ((Stopwatch.GetTimestamp() - Started) >= JobPool.UnitBoundTicks);
    /// <summary>Gets the unit's bound as a budget code below the host reads (<see cref="IResumableWork"/>): spent once
    /// <see cref="Spent"/> is.</summary>
    public WorkBudget Budget => WorkBudget.After(started: Started, ticks: JobPool.UnitBoundTicks);
    /// <summary>Gets whether the job has been cancelled: a unit that sees it may return at once, and the job then settles
    /// as cancelled whatever the unit answers.</summary>
    public bool CancellationRequested => Job.CancellationRequested;

    /// <summary>Runs nested parallel work as a fork at the job's class (<see cref="JobPool.Fork(JobClass, int, IJobPartitions)"/>):
    /// this worker takes partitions itself and runs any untaken <see cref="JobClass.Frame"/> or
    /// <see cref="JobClass.Tick"/> partition between them, other workers help within the background cap, and the call
    /// returns once every partition has run, rethrowing the lowest-numbered failure. Each partition is a unit: keep it
    /// within <see cref="JobPool.UnitBound"/>.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public void Fork(int partitions, IJobPartitions body) => m_pool.Fork(body: body, jobClass: Class, partitions: partitions);
}

/// <summary>
/// A background job: a sequence of resumable units, each bounded in work (<see cref="JobPool.UnitBound"/>), run by the
/// pool's workers at its owner's class (<see cref="JobClass.Bake"/> or <see cref="JobClass.Lighting"/>) and rank. A unit
/// does about one bound of work and returns: <see cref="JobStep.Continue"/> queues the job again at its rank, and
/// <see cref="JobStep.Done"/> settles it. A worker looks for higher-class work between units, so a frame or tick fork waits
/// at most one unit for any worker. The job keeps its own progress in its fields between units; consecutive units may run
/// on different workers, never two at once.
/// <para>A job is submitted under an owner (<see cref="JobPool.Submit{TJob}"/>), which ranks it, with its channel, its
/// run-after predecessors and its admission. Once it settles it goes to the channel (completed or faulted) or to the
/// channel's discard action (cancelled), and may be submitted again once its consumer has taken it.</para>
/// </summary>
public abstract class BackgroundJob {
    // Pool-owned state, read and written under the pool's scheduler gate unless noted.
    internal JobPool? Pool;
    internal JobOwner? OwnedBy;
    internal JobChannel? Channel;
    internal JobAdmission Admission;
    internal bool Admitted;
    internal long Sequence;
    internal JobHeap? Heap;
    internal int HeapIndex = -1;
    internal int PendingPredecessors;
    // The jobs that run after this one, each with the submission it was made for: a successor submitted again since is
    // no longer this one's.
    internal List<(BackgroundJob Job, long Sequence)>? Successors;
    // Whether a channel holds the job until its consumer takes it (or the channel discards it); written by the channel.
    internal volatile bool InChannel;
    // Whether a unit of this submission has run: a job that has not waits while its channel is full (JobChannel.Full).
    // Written by the worker that runs its first unit, before the gate requeues it.
    internal bool Ran;
    private volatile int m_status;
    private int m_cancel;
    private ExceptionDispatchInfo? m_fault;

    /// <summary>Initializes a new instance of the <see cref="BackgroundJob"/> class.</summary>
    protected BackgroundJob() { }

    /// <summary>Gets where the job stands. Safe to read from any thread; a reading is a moment's.</summary>
    public JobStatus Status => (JobStatus)m_status;
    /// <summary>Gets the owner the job was last submitted under, or <see langword="null"/> before its first
    /// submission.</summary>
    public JobOwner? Owner => Volatile.Read(location: ref OwnedBy);
    /// <summary>Gets whether the job has been cancelled (<see cref="Cancel"/>, its owner's
    /// <see cref="JobOwner.CancelAll"/>, or the pool's settlement).</summary>
    public bool CancellationRequested => (Volatile.Read(location: ref m_cancel) != 0);
    /// <summary>Gets the exception a unit threw, once the job has faulted; <see langword="null"/> otherwise.</summary>
    public ExceptionDispatchInfo? Fault => Volatile.Read(location: ref m_fault);
    /// <summary>Gets whether the job has settled: completed, faulted or cancelled.</summary>
    public bool IsSettled => (Status >= JobStatus.Completed);

    /// <summary>Cancels the job. One still waiting or queued settles at once as cancelled and goes to its channel's
    /// discard action; one whose unit is running settles so once the unit returns; one already settled is left as it is.
    /// Its run-after successors run when it settles, as after any settlement.</summary>
    public void Cancel() => Volatile.Read(location: ref Pool)?.Cancel(job: this);

    /// <summary>Runs one unit of the job on a pool worker: about <see cref="JobPool.UnitBound"/> of work, then a return.
    /// It must not wait on another job, a frame, or a lock a frame holds: a dependency is a run-after edge, and I/O
    /// completes outside the pool and submits the job that consumes it.</summary>
    /// <param name="unit">The unit's context.</param>
    /// <returns><see cref="JobStep.Continue"/> while work remains; <see cref="JobStep.Done"/> once the job has
    /// finished.</returns>
    /// <remarks>An exception it throws faults the job, which delivers the exception through its channel.</remarks>
    protected internal abstract JobStep RunUnit(JobUnit unit);
    /// <summary>Tells the job it has settled (<see cref="Status"/>: completed, faulted or cancelled), once, on the thread
    /// that settled it, outside the pool's scheduler gate, after its admission is released and before its channel takes
    /// it. A job whose handoff is its own rather than a channel's (a task its consumer awaits, a sweep its owner waits
    /// on) completes it here, and a cancelled one no unit finished releases or finishes what it holds. It must not throw
    /// or wait; it may submit work, this job included once it has no channel.</summary>
    protected internal virtual void OnSettled() { }
    /// <summary>Tells a job a worker holds that it has been cancelled (<see cref="Cancel"/>, its owner's
    /// <see cref="JobOwner.CancelAll"/>, or the pool's settlement at shutdown), once, on the thread that cancelled it,
    /// outside the pool's scheduler gate. A unit that reads <see cref="JobUnit.CancellationRequested"/> between bounded
    /// steps needs nothing here; a unit that runs one call it cannot split (a compiler's tool run) stops the call here,
    /// so the unit returns rather than hold its worker, and the settlement waiting for it, to the call's end. It must not
    /// throw or wait. It is told after the gate is left, so the cancelled submission may have settled by then: a job that
    /// overrides it is submitted once (every override is), or tolerates being told during a later submission.</summary>
    protected internal virtual void OnCancelRequested() { }

    // Under the gate, or before the job is published.
    internal JobStatus StatusLocked {
        get => (JobStatus)m_status;
        set => m_status = (int)value;
    }
    internal void Reset(JobPool pool, JobOwner owner, JobChannel? channel, JobAdmission admission, long sequence) {
        Pool = pool;
        Volatile.Write(location: ref OwnedBy, value: owner);
        Channel = channel;
        Admission = admission;
        Admitted = false;
        Ran = false;
        Sequence = sequence;
        Heap = null;
        HeapIndex = -1;
        PendingPredecessors = 0;
        Successors?.Clear();
        Volatile.Write(location: ref m_cancel, value: 0);
        Volatile.Write(location: ref m_fault, value: null);
    }
    internal bool RequestCancel() => (Interlocked.Exchange(location1: ref m_cancel, value: 1) == 0);
    internal void SetFault(ExceptionDispatchInfo? fault) => Volatile.Write(location: ref m_fault, value: fault);
}
