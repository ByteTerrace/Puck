using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Maths;

namespace Puck.Hosting.Jobs;

/// <summary>
/// The engine's one scheduler for CPU work: worker threads sized from the machine, the fork that runs a set of fixed
/// partitions across them, and the background jobs that run beside the frame one bounded unit at a time. A forking thread
/// takes partitions itself, beside every worker, until none is left, then waits for the partitions other threads still
/// hold. Partition indices come from one counter per fork, so which thread runs a partition varies and which elements a
/// partition holds does not.
/// </summary>
/// <remarks>The pool holds <see cref="JobWorkers.Count"/> less one threads, and at least one, in <see cref="WorkerClass"/>;
/// a forking thread is the remaining one, and a serial pool's one thread runs background work alone. Idle workers block on
/// an operating-system semaphore and a forking thread on its fork's event, so nothing spins. Work is taken in strict class
/// order (<see cref="JobClass"/>): a worker takes its next partition or unit from the highest class with work left. Each
/// class holds up to <see cref="ForksPerClass"/> forks across the workers at once, so the frame thread's fork and a tick
/// thread's fork run side by side, and so does a fork opened inside another's partition (a parallel wave's tick forking its
/// population): within a class a worker takes from the fork opened last, which is the deepest a running partition waits
/// on. A fork whose class has every slot in flight, a fork of one partition its caller drains, and every fork of a serial
/// pool run on the calling thread in partition order; a fork of one partition its caller opens and goes on from
/// (<see cref="Open"/>) is an offload a worker runs while the caller does other work, and a later join or poll takes it.
/// Every fork, wherever it runs, runs every partition and then rethrows the lowest-numbered failing partition's
/// exception, so what a fork completes never depends on the worker count or on which path it took.
/// <para>A fork's owner waits only once every partition of its fork is taken, so every partition it waits for is
/// running on some thread, and every partition not yet taken belongs to a fork whose owner is still taking them: a
/// nested fork can never leave the pool waiting with work no thread will take. A fork opened inside background work runs
/// at that work's class, and one a foreground partition opens at a background class runs at the partition's class, so
/// nested work inherits its parent's class and the frame never waits on background work.</para>
/// <para>Background work (<see cref="JobClass.Bake"/>, <see cref="JobClass.Lighting"/>) is jobs (<see cref="BackgroundJob"/>)
/// queued under owners (<see cref="CreateOwner(string, JobClass, JobUrgency, IComparer{BackgroundJob}?)"/>), each sharing
/// its class by its urgency (<see cref="JobUrgency"/>), with run-after edges, admissions from the byte account and result
/// channels (<see cref="Submit{TJob}"/>), and the frame loop caps how many workers it takes while the frame thread works
/// (<see cref="BeginFrameWork"/>). At shutdown the host settles it (<see cref="Settle()"/>) before it disposes what the
/// jobs' results reach.</para></remarks>
public sealed partial class JobPool : IDisposable, IForkPool, IBackgroundJobs {
    /// <summary>The dependency of a pending fork.</summary>
    public static readonly WaitReason JoinWait = new(Subsystem: "jobs", WaitsFor: "fork partitions");

    private static readonly WaitReason IdleWait = new(Subsystem: "jobs", WaitsFor: "ready partitions");
    private static readonly WaitReason StopWait = new(Subsystem: "jobs", WaitsFor: "a worker to end");
    private static readonly WaitReason WakeWait = new(Subsystem: "jobs", WaitsFor: "a wake to signal");
    private static readonly int ClassCount = Enum.GetValues<JobClass>().Length;

    // The rank of the first background class: ranks below it are the foreground's.
    private const int FirstBackground = ((int)JobClass.Bake);

    /// <summary>The scheduling class of the pool's workers (<see cref="HostThreadClass.Forked"/>): ahead of the
    /// threads that run outside the pool (decodes, loads), so a partition the frame or a tick forks and then joins is never
    /// queued behind that work on a loaded machine, and behind the frame thread. A worker with no work waits on the pool's
    /// semaphore, so the class takes no time from other programs while the pool is idle. Background jobs run on the same
    /// workers; what keeps them from the frame is the class order, the bounded unit and the cap, not the thread's
    /// priority.</summary>
    public const HostThreadClass WorkerClass = HostThreadClass.Forked;
    /// <summary>How many forks of one class may run across the workers at once: one per thread that can be forking at
    /// a time, with room for a fork nested in a partition of another. A fork past it runs inline.</summary>
    public const int ForksPerClass = 32;

    // The open fork: the high 32 bits its generation, the low 32 bits the next unclaimed partition. Closed while a
    // fork is being set up, so a worker that read an earlier generation can never claim a partition of the next.
    private const uint Closed = uint.MaxValue;

    private readonly Thread[] m_threads;
    // Per worker, the class and partition it is running, each one more than its value, packed (PackedIntPair); zero
    // while it runs none.
    private readonly long[] m_workerHeld;
    private readonly Semaphore m_wake = new(initialCount: 0, maximumCount: int.MaxValue);
    // Per class, indexed by the class's value, which is also its rank (a lower value is taken first): the fork slots,
    // each made by the first fork that holds it, and the mask of the slots a fork holds. A fork takes the lowest free
    // slot, so a fork nested in another's partition holds a higher bit, and a worker scans the bits from the highest.
    private readonly ForkSlot?[][] m_slots;
    private readonly int[] m_held;

    // Wake signals released to the semaphore that no worker has taken yet, and the workers counted idle: a worker
    // counts itself idle before its last look for work and stops counting once it wakes. A wake signals at most the idle
    // workers no pending signal already serves, so the pending signals never exceed the worker count.
    private int m_pendingWakes;
    private int m_idleWorkers;
    // The workers running a foreground partition (the foreground's width, which the cap leaves them), and the workers
    // holding a background permit (a job's unit or a background fork's partition).
    private int m_foregroundRunning;
    private int m_backgroundRunning;
    private volatile bool m_stopping;
    private int m_disposed;
    // The wakes between their decision to signal and their signal (Wake), which the disposal waits out before it
    // disposes the semaphore they signal.
    private int m_waking;

    /// <summary>Initializes a new instance of the <see cref="JobPool"/> class with one thread less than the host's
    /// worker count, a forking thread being the last, and at least one, for background work.</summary>
    /// <param name="workers">The host's worker-count setting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="workers"/> is <see langword="null"/>.</exception>
    public JobPool(JobWorkers workers) {
        ArgumentNullException.ThrowIfNull(argument: workers);

        Workers = workers;
        m_slots = new ForkSlot?[ClassCount][];
        m_held = new int[ClassCount];
        m_owners = new List<JobOwner>[ClassCount];
        for (var index = 0; (index < m_slots.Length); index++) {
            m_slots[index] = new ForkSlot?[ForksPerClass];
            m_owners[index] = [];
        }
        m_shared = [
            CreateOwner(jobClass: JobClass.Bake, name: "shared bake", urgency: JobUrgency.Awaited),
            CreateOwner(jobClass: JobClass.Lighting, name: "shared lighting", urgency: JobUrgency.Awaited),
        ];
        m_threads = new Thread[Math.Max(val1: 1, val2: (workers.Count - 1))];
        m_workerHeld = new long[m_threads.Length];
        m_records[0].Cap = m_threads.Length;
        m_records[1].Cap = m_threads.Length;
        m_frameCap = m_threads.Length;
        for (var index = 0; (index < m_threads.Length); index++) {
            var workerIndex = index;

            m_threads[index] = HostThreads.Start(start: () => Work(workerIndex: workerIndex), name: $"Puck job worker {index}", threadClass: WorkerClass);
        }
    }

    private static readonly Lazy<JobPool> OfflinePool = new(valueFactory: static () => new JobPool(workers: new JobWorkers(requested: 0)), mode: LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets the pool of work whose host composed none: a tool's, a law's, a harness's. It is the engine's own
    /// pool, sized from the machine (<see cref="JobWorkers.MachineWorkers"/>), made the first time it is asked for and kept
    /// for the process's life; its workers are background threads that wait on the pool's semaphore while it is idle, so
    /// the process ends whatever they hold. A host that composes a pool hands it to what it runs, and a process that
    /// composes one never makes this one.</summary>
    public static JobPool Offline => OfflinePool.Value;
    /// <summary>Gets the worker-count setting the pool was sized from.</summary>
    public JobWorkers Workers { get; }
    /// <summary>Gets the worker threads: the most workers background work can hold at once.</summary>
    public int WorkerThreads => m_threads.Length;
    /// <summary>Gets whether every fork runs inline on the calling thread.</summary>
    public bool Serial => Workers.Serial;
    /// <summary>Gets whether the calling thread is running a partition of a fork, of any pool: a worker's, or the
    /// forking thread's own share. State a fork's partitions read without a lock is written only where this is
    /// <see langword="false"/>, on the thread that forks, so nothing writes it while a fork runs.</summary>
    public static bool InPartition => (PartitionDepth != 0);

    // How many partition bodies the calling thread is inside: a partition may fork again, inline.
    [ThreadStatic] private static int PartitionDepth;
    // The class the calling thread's partition or background unit runs at, one more than its rank; zero outside any.
    [ThreadStatic] private static int RunningRank;
    // The pool whose worker the calling thread is, and its index there.
    [ThreadStatic] private static JobPool? WorkerOf;
    [ThreadStatic] private static int WorkerIndex;
    // Whether the calling worker's running work holds one of the background permits (TryRunBackground), which a worker
    // waiting on that work's behalf gives up while it waits (HelpUntil).
    [ThreadStatic] private static bool HoldsPermit;

    /// <summary>Gets the wake signals issued to idle workers that no worker has taken yet: at most the pool's worker
    /// thread count however many forks have run, so an idle worker never wakes for a fork that has finished more
    /// than that many times.</summary>
    public int PendingWakes => Volatile.Read(location: ref m_pendingWakes);

    /// <summary>Runs every partition of <paramref name="body"/> and returns once all have finished. The calling
    /// thread runs partitions too.</summary>
    /// <param name="jobClass">The class the fork runs at.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <remarks>A partition that throws does not stop the others: every partition runs, and then the exception of the
    /// lowest-numbered partition that threw is rethrown here, on the calling thread.
    /// <para>It never returns while a partition runs, however long that takes: a partition works on its caller's state
    /// (a command list a render records, a buffer a tick fills), and a partition cannot be stopped, so a caller that went
    /// on would clean up or reuse that state under it. A join that outlasts <see cref="WaitDeadline.SynchronousBudget"/>
    /// names the partitions still held and waits again (a GPU-validated device records that slowly).</para></remarks>
    public void Fork(JobClass jobClass, int partitions, IJobPartitions body) {
        var fork = default(ForkOperation);

        if (Fork(jobClass: jobClass, partitions: partitions, body: body, fork: ref fork, deadline: WaitDeadline.Synchronous()) == WaitOutcome.DeadlinePassed) {
            JoinReporting(fork: ref fork);
        }
    }

    /// <summary>Runs a fork for code below the host (<see cref="PoolFork"/>), as
    /// <see cref="Fork(JobClass, int, IJobPartitions)"/> does at the class of the partition or background unit the calling
    /// thread runs, and at <see cref="JobClass.Bake"/> on a thread that runs neither.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    void IForkPool.Fork(int partitions, IJobPartitions body) => Fork(body: body, jobClass: JobClass.Bake, partitions: partitions);

    /// <summary>Gets whether a worker waits for work with no wake on its way, so a fork the calling thread opened now
    /// would have a helper: for a caller in a background unit or on no pool's work, only while the background cap leaves
    /// a permit, which its partitions take.</summary>
    public bool HelpersIdle {
        get {
            if ((Volatile.Read(location: ref m_idleWorkers) - Volatile.Read(location: ref m_pendingWakes)) <= 0) {
                return false;
            }

            var running = (RunningRank - 1);

            return (((running >= 0) && !((JobClass)running).IsBackground()) || (BackgroundRoom() > 0));
        }
    }

    /// <summary>Joins a fork <see cref="Open"/> or a sliced <see cref="Fork(JobClass, int, IJobPartitions, ref ForkOperation, WaitDeadline)"/>
    /// started, and returns only once every partition has run, however long that takes: the synchronous door of a caller
    /// whose partitions work on its own state. A join that outlasts <see cref="WaitDeadline.SynchronousBudget"/> names the
    /// partitions still held and waits again, as <see cref="Fork(JobClass, int, IJobPartitions)"/> does.</summary>
    /// <param name="fork">The operation; default answers at once.</param>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> no longer owns its partitions.</exception>
    /// <remarks>Rethrows the lowest-numbered failing partition's exception once all have run.</remarks>
    public void Join(ref ForkOperation fork) {
        if (Join(fork: ref fork, deadline: WaitDeadline.Synchronous()) == WaitOutcome.DeadlinePassed) {
            JoinReporting(fork: ref fork);
        }
    }

    // Reports each synchronous budget a join has waited past and waits again, until every partition has run.
    private void JoinReporting(ref ForkOperation fork) {
        do {
            EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: a {fork.Class} fork has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more for partitions {DescribeHeldPartitions(jobClass: fork.Class)}; waiting on]");
        } while (Join(fork: ref fork, deadline: WaitDeadline.Synchronous()) == WaitOutcome.DeadlinePassed);
    }

    /// <summary>Starts a fork or resumes its join. Keep the operation and all partition inputs until it settles. A join
    /// may resume on another thread than the one that started the fork (a tick held across wait slices resumes where
    /// its host runs it), one thread at a time.</summary>
    /// <param name="jobClass">The class the fork runs at; a resumed join names the class it started with.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <param name="fork">The operation: default to start a fork, the value an earlier call left to resume its
    /// join.</param>
    /// <param name="deadline">How long the join may wait for partitions other threads hold.</param>
    /// <returns><see cref="WaitOutcome.Completed"/> once every partition has run, or
    /// <see cref="WaitOutcome.DeadlinePassed"/> while partitions are still running.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> no longer owns these partitions.</exception>
    public WaitOutcome Fork(JobClass jobClass, int partitions, IJobPartitions body, ref ForkOperation fork, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: body);
        ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);

        if (fork.Pool is not null) {
            var resumed = Owned(fork: in fork);

            if (((resumed.Class != jobClass) && (resumed.Class != Inherited(jobClass: jobClass))) || !ReferenceEquals(objA: body, objB: resumed.Slot.Body) || (partitions != resumed.Slot.Count)) {
                throw new InvalidOperationException(message: "The fork operation no longer owns these partitions.");
            }
            return JoinSlot(deadline: deadline, fork: ref fork, slot: resumed.Slot);
        }
        return ((Start(body: body, drains: true, fork: ref fork, jobClass: Inherited(jobClass: jobClass), partitions: partitions) is { } slot)
            ? JoinSlot(deadline: deadline, fork: ref fork, slot: slot)
            : WaitOutcome.Completed);
    }
    /// <summary>Opens a fork across the workers and returns at once, the calling thread running none of its partitions;
    /// <see cref="Join(ref ForkOperation)"/> settles it. A fork the workers cannot take (a serial pool, every slot of its
    /// class held) runs on the calling thread here, and its operation stays default, which a join answers at once. Keep
    /// the operation and all partition inputs until the join settles.</summary>
    /// <remarks>A fork of one partition is the frame's offload: work the frame thread opens at
    /// <see cref="JobClass.Frame"/> and joins later, a frame or more on (a bake's demand measure, a residency's pack beside
    /// the frame's other captures). A worker takes it as it takes any foreground partition, before every background unit;
    /// the opener goes on with work that touches nothing the partition does, asks <see cref="HasRun"/> or
    /// <see cref="TryJoinFinished"/> without waiting, and its join takes the partition itself when no worker has, so the
    /// frame never waits on a worker that has not started it. Its slot stays held until the join, one of its class's
    /// <see cref="ForksPerClass"/>.</remarks>
    /// <param name="jobClass">The class the fork runs at.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <param name="fork">The operation, default on entry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> holds a fork already.</exception>
    public void Open(JobClass jobClass, int partitions, IJobPartitions body, ref ForkOperation fork) {
        ArgumentNullException.ThrowIfNull(argument: body);
        ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);
        if (fork.Pool is not null) {
            throw new InvalidOperationException(message: "The fork operation holds a fork already.");
        }
        _ = Start(body: body, drains: false, fork: ref fork, jobClass: Inherited(jobClass: jobClass), partitions: partitions);
    }
    /// <summary>Joins a fork <see cref="Open"/> or a sliced <see cref="Fork(JobClass, int, IJobPartitions, ref ForkOperation, WaitDeadline)"/>
    /// started: the calling thread takes every partition of it no thread has taken, then waits for the rest, and
    /// rethrows the lowest-numbered failing partition's exception once all have run.</summary>
    /// <param name="fork">The operation; default answers at once.</param>
    /// <param name="deadline">How long the join may wait for partitions other threads hold.</param>
    /// <returns><see cref="WaitOutcome.Completed"/> once every partition has run, or
    /// <see cref="WaitOutcome.DeadlinePassed"/> while partitions are still running.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> no longer owns its partitions.</exception>
    public WaitOutcome Join(ref ForkOperation fork, WaitDeadline deadline) =>
        ((fork.Pool is null) ? WaitOutcome.Completed : JoinSlot(slot: Owned(fork: in fork).Slot, fork: ref fork, deadline: deadline));
    /// <summary>Joins a fork only when the workers have already run every partition of it, taking none on the calling
    /// thread and never waiting: the poll of a caller that goes on without the fork's results this time rather than
    /// work or wait for them, as a frame does. A fork it does not settle stays open for a later poll or join.</summary>
    /// <param name="fork">The operation; default answers at once.</param>
    /// <returns><see langword="true"/> when the fork has settled, rethrowing the lowest-numbered failing partition's
    /// exception; <see langword="false"/> while any partition is untaken or running.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> no longer owns its partitions.</exception>
    /// <remarks>Once the pool is disposed, whose workers have ended, the poll runs what is left of the fork itself.</remarks>
    public bool TryJoinFinished(ref ForkOperation fork) {
        if (fork.Pool is null) { return true; }
        var slot = Owned(fork: in fork).Slot;

        if (m_stopping) {
            return (JoinSlot(slot: slot, fork: ref fork, deadline: WaitDeadline.Synchronous()) == WaitOutcome.Completed);
        }
        // The worker that runs the last partition sets Done once; a caller that takes none never meets the joiner's
        // own last decrement, so Done is the whole answer.
        return (slot.Done.WaitOne(millisecondsTimeout: 0) && (SettleFork(fork: ref fork, slot: slot) == WaitOutcome.Completed));
    }
    /// <summary>Gets whether every partition of a fork has run, without joining it, taking a partition or waiting: a
    /// reading of a moment, after which a join returns at once.</summary>
    /// <param name="fork">The operation; default answers <see langword="true"/>.</param>
    /// <returns><see langword="true"/> once no partition of the fork is untaken or running.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="fork"/> no longer owns its partitions.</exception>
    public bool HasRun(in ForkOperation fork) => ((fork.Pool is null) || (Volatile.Read(location: ref Owned(fork: in fork).Slot.Remaining) == 0));

    // The class a fork opened on the calling thread runs at: inside work the pool runs, a partition or a unit, that work's
    // class whatever is named (IForkPool.Fork), so a frame partition's nested fork is frame work its join waits on; as
    // named on a thread running none.
    private static JobClass Inherited(JobClass jobClass) {
        var running = (RunningRank - 1);

        return ((running < 0) ? jobClass : (JobClass)running);
    }
    // The slot an operation holds, refused when the operation no longer owns it.
    private (ForkSlot Slot, JobClass Class) Owned(in ForkOperation fork) {
        var rank = ((int)fork.Class);

        if (!ReferenceEquals(objA: fork.Pool, objB: this) || ((Volatile.Read(location: ref m_held[rank]) & (1 << fork.Slot)) == 0) ||
            (m_slots[rank][fork.Slot] is not { } slot) || (fork.Generation != PackedIntPair.High(value: Volatile.Read(location: ref slot.State)))) {
            throw new InvalidOperationException(message: "The fork operation no longer owns these partitions.");
        }
        return (slot, fork.Class);
    }
    // Opens a fork in a slot of its class and answers the slot, or runs it inline and answers null. A fork whose owner
    // drains it at once wakes a worker fewer, the owner taking a partition itself, and one of one partition it would take
    // alone runs inline; an opened fork of one partition is an offload, which a worker takes.
    private ForkSlot? Start(JobClass jobClass, int partitions, IJobPartitions body, bool drains, ref ForkOperation fork) {
        if (partitions <= 0) {
            return null;
        }

        var rank = ((int)jobClass);
        var index = ((Serial || (drains && (partitions == 1))) ? -1 : TryHoldSlot(rank: rank));

        if (index < 0) {
            // The inline path's fault is local to this call, so a fork on a thread that found its class's slots all
            // held never touches a fork in flight.
            var fault = default(PartitionFault);
            var preempts = ((rank > 0) && ReferenceEquals(objA: WorkerOf, objB: this));

            for (var partition = 0; (partition < partitions); partition++) {
                fault.Run(body: body, partition: partition, rank: rank);
                // A worker running a fork inline still serves the classes above it between partitions, as a join does.
                if (preempts) {
                    while (RunAbove(rank: rank, workerIndex: WorkerIndex)) { }
                }
            }
            fault.Rethrow();
            return null;
        }

        // Only the fork holding the slot's bit writes the slot, so the first one to hold it makes it; a worker that
        // reads the slot before it is published skips it, and one that reads it before its state opens takes nothing.
        var slot = m_slots[rank][index];

        if (slot is null) {
            slot = new ForkSlot(index: index, rank: rank);
            Volatile.Write(location: ref m_slots[rank][index], value: slot);
        }

        var generation = unchecked((PackedIntPair.High(value: slot.State) + 1));

        _ = Interlocked.Exchange(location1: ref slot.State, value: PackedIntPair.Pack(high: generation, low: unchecked(((int)Closed))));
        slot.Body = body;
        slot.Count = partitions;
        slot.Fault = default;
        Volatile.Write(location: ref slot.Remaining, value: partitions);
        _ = Interlocked.Exchange(location1: ref slot.State, value: PackedIntPair.Pack(high: generation, low: 0));
        fork = new ForkOperation(generation: generation, jobClass: jobClass, pool: this, slot: index);
        // A background fork's partitions are taken only within the cap, so its wake is sized by the workers the cap
        // leaves it.
        var wanted = (drains ? (partitions - 1) : partitions);

        Wake(wanted: ((rank < FirstBackground) ? wanted : Math.Min(val1: wanted, val2: BackgroundRoom())));
        return slot;
    }
    // Holds the lowest free slot of a class and answers its index, or -1 when every slot is held.
    private int TryHoldSlot(int rank) {
        while (true) {
            var held = Volatile.Read(location: ref m_held[rank]);
            var free = ~held;

            if (free == 0) {
                return -1;
            }

            var index = System.Numerics.BitOperations.TrailingZeroCount(value: free);

            if (Interlocked.CompareExchange(location1: ref m_held[rank], value: held | (1 << index), comparand: held) == held) {
                return index;
            }
        }
    }
    // The owner takes every partition of its own fork no thread has taken before it waits, so every partition it waits
    // for is running; it drains only its own fork, so its join never waits behind another fork's partition. A worker
    // joining a fork runs the untaken partitions of every class above it between its own (a tick fork's join the frame's,
    // a lighting fork's the bake's and the foreground's), so a higher class's fork waits for that worker no longer than
    // one of its partitions.
    private WaitOutcome JoinSlot(ForkSlot slot, ref ForkOperation fork, WaitDeadline deadline) {
        var preempts = ((slot.Rank > 0) && ReferenceEquals(objA: WorkerOf, objB: this));

        while (slot.TryTake(body: out var taken, partition: out var partition)) {
            slot.Run(body: taken, partition: partition);
            if (Interlocked.Decrement(location: ref slot.Remaining) == 0) {
                return SettleFork(fork: ref fork, slot: slot);
            }
            if (preempts) {
                while (RunAbove(rank: slot.Rank, workerIndex: WorkerIndex)) { }
            }
        }

        var outcome = HostWaits.Wait(deadline: deadline, handle: slot.Done, reason: JoinWait);

        if (outcome == WaitOutcome.DeadlinePassed) {
            return outcome;
        }
        return SettleFork(fork: ref fork, slot: slot);
    }
    private static WaitOutcome SettleFork(ForkSlot slot, ref ForkOperation fork) {
        var pool = fork.Pool!;

        try {
            slot.Body = null;
            fork = default;
            slot.Fault.Rethrow();
        } finally {
            _ = Interlocked.And(location1: ref pool.m_held[slot.Rank], value: ~(1 << slot.Index));
        }
        return WaitOutcome.Completed;
    }

    /// <summary>Names the partition indices workers are executing for one class's fork at the time of the read.</summary>
    /// <param name="jobClass">The class whose partitions to name.</param>
    /// <returns>The held partition indices in ascending order, comma-separated; empty when no worker holds one.</returns>
    public string DescribeHeldPartitions(JobClass jobClass) {
        var held = new List<int>();

        for (var index = 0; (index < m_workerHeld.Length); index++) {
            var packed = Volatile.Read(location: ref m_workerHeld[index]);

            if ((packed != 0) && (PackedIntPair.High(value: packed) == (((int)jobClass) + 1))) { held.Add(item: (PackedIntPair.Low(value: packed) - 1)); }
        }
        held.Sort();
        return string.Join(separator: ", ", values: held);
    }

    /// <summary>The owning caller's handle for a fork whose partitions may still be running.</summary>
    public readonly struct ForkOperation {
        internal ForkOperation(JobPool pool, JobClass jobClass, int slot, int generation) {
            Pool = pool;
            Class = jobClass;
            Slot = slot;
            Generation = generation;
        }

        internal JobPool? Pool { get; }
        internal JobClass Class { get; }
        internal int Slot { get; }
        internal int Generation { get; }
    }

    /// <summary>Settles the pool and stops it: the background work still in it settles (<see cref="Settle()"/>, on the
    /// calling thread, which a host does on its frame thread before this), every fork partition not yet taken runs, and
    /// every worker thread ends and is joined. A fork whose owner has not yet joined it keeps its handle, which a join
    /// still settles.</summary>
    /// <remarks>Each <see cref="WaitDeadline.SynchronousBudget"/> a worker outlasts with a partition or a unit still
    /// running is written to the diagnostics, and the wait goes on: what a partition works on is its owner's, so the pool
    /// never leaves it running under a disposal.</remarks>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) {
            return;
        }

        Settle();
        m_stopping = true;
        // Stopping is seen by every wake that marks itself in flight after this (Wake), and every one marked before is
        // waited out below, so none signals the semaphore once it is disposed.
        Interlocked.MemoryBarrier();
        // The release wakes every waiting worker to stop, and counts as their wakes, which they take as they leave
        // their wait: the pending count never reads a wake owed that no signal stands for.
        _ = Interlocked.Add(location1: ref m_pendingWakes, value: m_threads.Length);
        _ = m_wake.Release(releaseCount: m_threads.Length);
        foreach (var thread in m_threads) {
            while (HostWaits.Join(deadline: WaitDeadline.Synchronous(), reason: in StopWait, thread: thread) == WaitOutcome.DeadlinePassed) {
                EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: '{thread.Name}' has run {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more past the pool's disposal; waiting on]");
            }
        }
        // A wake in flight is a few instructions from its decision to its signal.
        while (Volatile.Read(location: ref m_waking) != 0) {
            HostWaits.Backoff(deadline: WaitDeadline.Synchronous(budget: TimeSpan.FromMilliseconds(milliseconds: 1)), reason: in WakeWait);
        }
        m_wake.Dispose();
        for (var rank = 0; (rank < m_slots.Length); rank++) {
            var held = Volatile.Read(location: ref m_held[rank]);

            for (var index = 0; (index < ForksPerClass); index++) {
                // A slot whose fork has not been joined keeps its event for the join that settles it.
                if ((held & (1 << index)) == 0) {
                    m_slots[rank][index]?.Done.Dispose();
                }
            }
        }
    }

    // Signals as many idle workers as this fork can use beyond its own thread, counting only the idle workers no pending
    // signal already serves. Each fork adds its own wake on top of any other fork's, so a fork opened while another
    // class's wake is still pending wakes the workers it needs; and signals never exceed the idle workers, so they never
    // pile up behind forks that already finished.
    private void Wake(int wanted) {
        while (true) {
            var pending = Volatile.Read(location: ref m_pendingWakes);
            var add = Math.Min(val1: wanted, val2: (Volatile.Read(location: ref m_idleWorkers) - pending));

            if (add <= 0) {
                return;
            }
            if (Interlocked.CompareExchange(comparand: pending, location1: ref m_pendingWakes, value: (pending + add)) == pending) {
                // A wake can arrive after the disposal (a fork or a submission past its own check, a channel's reader
                // making room): a stopping pool's workers are all woken already (Dispose), so it signals nothing.
                _ = Interlocked.Increment(location: ref m_waking);
                try {
                    if (!m_stopping) { _ = m_wake.Release(releaseCount: add); }
                } finally {
                    _ = Interlocked.Decrement(location: ref m_waking);
                }
                return;
            }
        }
    }
    // Runs work until there is none this worker may take: after every partition and every unit it looks at the
    // foreground first, so the frame's and a tick's forks wait at most one unit for it.
    private void Drain(int workerIndex) {
        while (RunForeground(workerIndex: workerIndex) || TryRunBackground(workerIndex: workerIndex)) { }
    }
    // Runs one foreground partition, taken from the highest class that has one and within it from the fork that holds the
    // highest slot; answers whether one ran.
    private bool RunForeground(int workerIndex) {
        if (!TryTake(firstRank: 0, endRank: FirstBackground, slot: out var slot, body: out var body, partition: out var partition)) {
            return false;
        }
        _ = Interlocked.Increment(location: ref m_foregroundRunning);
        try {
            RunPartition(body: body, partition: partition, slot: slot, workerIndex: workerIndex);
        } finally {
            _ = Interlocked.Decrement(location: ref m_foregroundRunning);
        }
        return true;
    }

    private static readonly WaitReason HelpWait = new(Subsystem: "jobs", WaitsFor: "work a pool worker waits on, which the pool runs");

    /// <summary>Waits until <paramref name="task"/> completes or <paramref name="cancellationToken"/> is cancelled, on a
    /// pool worker by running the pool's work meanwhile: work the task waits on may need a worker (an asynchronous
    /// build's continuations, JobSteps), and a worker that blocked for it could hold the last one. Off a worker it waits
    /// nothing and answers <see langword="false"/>, so the caller waits as it would.</summary>
    /// <param name="task">The task.</param>
    /// <param name="cancellationToken">The token that ends the wait.</param>
    /// <returns><see langword="true"/> when the calling thread is a pool's worker, which ran work until the task completed
    /// or the token was cancelled.</returns>
    internal static bool HelpUntil(Task task, CancellationToken cancellationToken) {
        if (WorkerOf is not { } pool) { return false; }

        // A unit waiting holds a background permit it does not use, and with every permit so held the work it waits on
        // could never run: it gives the permit up while it waits, and takes it back after, past the cap for as long as
        // the work that took its place runs.
        var permit = HoldsPermit;

        if (permit) {
            HoldsPermit = false;
            _ = Interlocked.Decrement(location: ref pool.m_backgroundRunning);
            pool.WakeBackground(wanted: 1);
        }
        try {
            while (!task.IsCompleted && !cancellationToken.IsCancellationRequested) {
                // A partition or a unit of any class this worker may take, then the task again; with none, a slice of the
                // task's own wait, after which the work that has come since is looked at.
                if (!(pool.RunForeground(workerIndex: WorkerIndex) || pool.TryRunBackground(workerIndex: WorkerIndex))
                    && (HostWaits.Wait(deadline: WaitDeadline.In(budget: TimeSpan.FromMilliseconds(value: 1)), reason: in HelpWait, task: task) == WaitOutcome.Completed)) {
                    break;
                }
            }
        } finally {
            if (permit) {
                _ = Interlocked.Increment(location: ref pool.m_backgroundRunning);
                HoldsPermit = true;
            }
        }
        return true;
    }

    // Runs one partition of a class above `rank`, the highest first, and answers whether one ran: what a worker joining a
    // fork of its own, or running one inline, takes between its partitions. Never a background unit, which a join holding
    // its own unit's stack does not start.
    private bool RunAbove(int rank, int workerIndex) {
        if (!TryTake(firstRank: 0, endRank: rank, slot: out var slot, body: out var body, partition: out var partition)) {
            return false;
        }

        var foreground = (slot.Rank < FirstBackground);

        if (foreground) { _ = Interlocked.Increment(location: ref m_foregroundRunning); }
        try {
            RunPartition(body: body, partition: partition, slot: slot, workerIndex: workerIndex);
        } finally {
            if (foreground) { _ = Interlocked.Decrement(location: ref m_foregroundRunning); }
        }
        return true;
    }
    // Runs one background partition or one background unit within the cap (a permit), the classes in order and a running
    // job's fork partitions before another job's unit; answers whether either ran.
    private bool TryRunBackground(int workerIndex) {
        if (!TryAcquirePermit()) {
            return false;
        }

        var permit = HoldsPermit;

        HoldsPermit = true;
        try {
            for (var rank = FirstBackground; (rank < ClassCount); rank++) {
                if (TryTake(firstRank: rank, endRank: (rank + 1), slot: out var slot, body: out var body, partition: out var partition)) {
                    RunPartition(body: body, partition: partition, slot: slot, workerIndex: workerIndex);
                    return true;
                }
                if (TryRunJob(rank: rank)) {
                    return true;
                }
            }
            return false;
        } finally {
            HoldsPermit = permit;
            _ = Interlocked.Decrement(location: ref m_backgroundRunning);
        }
    }
    // A worker runs a partition it took; the one that completes a fork's last partition signals its owner. A worker that
    // joins a fork of its own between partitions keeps what it held named once the nested one ends.
    private void RunPartition(int workerIndex, ForkSlot slot, IJobPartitions body, int partition) {
        var held = Volatile.Read(location: ref m_workerHeld[workerIndex]);

        Volatile.Write(location: ref m_workerHeld[workerIndex], value: PackedIntPair.Pack(high: (slot.Rank + 1), low: (partition + 1)));
        slot.Run(body: body, partition: partition);
        Volatile.Write(location: ref m_workerHeld[workerIndex], value: held);
        if (Interlocked.Decrement(location: ref slot.Remaining) == 0) {
            _ = slot.Done.Set();
        }
    }
    private bool TryTake(int firstRank, int endRank, out ForkSlot slot, out IJobPartitions body, out int partition) {
        for (var rank = firstRank; (rank < endRank); rank++) {
            for (var held = Volatile.Read(location: ref m_held[rank]); (held != 0);) {
                var index = (31 - System.Numerics.BitOperations.LeadingZeroCount(value: ((uint)held)));

                held &= ~(1 << index);
                if ((Volatile.Read(location: ref m_slots[rank][index]) is { } candidate) && candidate.TryTake(body: out body, partition: out partition)) {
                    slot = candidate;
                    return true;
                }
            }
        }
        slot = null!;
        body = null!;
        partition = -1;
        return false;
    }
    // A worker counts itself idle and only then looks for work once more before it waits. A fork publishes its
    // partitions, a submission its job and the frame loop its cap, and only then reads the idle count (each through an
    // interlocked operation, which orders them), so either the publisher counts this worker and signals it or this look
    // finds the work: no wake is lost. A signal sent to a worker that found work anyway stays pending and wakes it, or
    // another idle worker, once more. A worker waits through the account (MemoryAccount.WaitIdle), which gives back the
    // free pages its own native heap holds, which no other thread's collection reaches: the work it ran freed its
    // workspace there. A worker never waits for the account's room (MemoryAccount.NeverWaitOnThisThread): a job's
    // storage is admitted before it runs (JobAdmission), and a unit waiting for room would hold a worker the work that
    // gives room back needs. A fork the work opens below the host runs on this pool (PoolFork.WorkFor).
    private void Work(int workerIndex) {
        WorkerOf = this;
        WorkerIndex = workerIndex;
        PoolFork.WorkFor(pool: this);
        MemoryAccount.NeverWaitOnThisThread();

        var consumer = HostWaits.ClaimConsumer(reason: IdleWait);

        while (true) {
            _ = Interlocked.Increment(location: ref m_idleWorkers);
            if (!m_stopping && !HasUntaken(endRank: FirstBackground, firstRank: 0) && !HasBackgroundWork() && Idle(consumer: consumer)) {
                _ = Interlocked.Decrement(location: ref m_pendingWakes);
            }
            _ = Interlocked.Decrement(location: ref m_idleWorkers);
            if (m_stopping && !HasUntaken(endRank: ClassCount, firstRank: 0)) {
                return;
            }
            Drain(workerIndex: workerIndex);
        }
    }
    // Waits idle for a wake; answers whether a wake ended it. While a job waits for the byte account's room, which wakes
    // no worker when it comes, one idle worker asks again every RoomSlice.
    private bool Idle(WaitConsumer consumer) {
        if ((Volatile.Read(location: ref m_deferredOwners) > 0) && (Interlocked.CompareExchange(comparand: 0, location1: ref m_roomPoller, value: 1) == 0)) {
            try {
                return HostWaits.Idle(consumer: consumer, handle: m_wake, timeout: MemoryAccount.RoomSlice);
            } finally {
                Volatile.Write(location: ref m_roomPoller, value: 0);
            }
        }
        return MemoryAccount.Shared.WaitIdle(state: (m_wake, consumer), wait: static (idle, timeout) => HostWaits.Idle(consumer: idle.consumer, handle: idle.m_wake, timeout: timeout));
    }
    private bool HasUntaken(int firstRank, int endRank) {
        for (var rank = firstRank; (rank < endRank); rank++) {
            for (var held = Volatile.Read(location: ref m_held[rank]); (held != 0); held &= (held - 1)) {
                var index = System.Numerics.BitOperations.TrailingZeroCount(value: held);

                if (Volatile.Read(location: ref m_slots[rank][index]) is { HasUntaken: true }) {
                    return true;
                }
            }
        }
        return false;
    }

    // One fork's slot: its class and index, its partitions' counter, the partitions still running, its owner's event
    // and its error.
    private sealed class ForkSlot(int rank, int index) {
        public readonly int Rank = rank;
        public readonly int Index = index;
        public long State = PackedIntPair.Pack(high: 0, low: unchecked((int)Closed));

        public IJobPartitions? Body;
        public int Count;
        public int Remaining;
        public PartitionFault Fault;

        public readonly AutoResetEvent Done = new(initialState: false);

        private readonly Lock m_faultGate = new();

        // Reads the state first: a fork writes its body and count before the exchange that opens its state, so an open
        // state read here sees them.
        public bool HasUntaken {
            get {
                var next = PackedIntPair.Low(value: ((ulong)Volatile.Read(location: ref State)));

                return ((Volatile.Read(location: ref Body) is not null) && (next < ((uint)Volatile.Read(location: ref Count))));
            }
        }

        public bool TryTake(out IJobPartitions body, out int partition) {
            while (true) {
                var state = Volatile.Read(location: ref State);
                var next = PackedIntPair.Low(value: ((ulong)state));
                var candidate = Volatile.Read(location: ref Body);
                var count = Volatile.Read(location: ref Count);

                if ((candidate is null) || (next >= ((uint)count))) {
                    body = null!;
                    partition = -1;
                    return false;
                }
                if (Interlocked.CompareExchange(comparand: state, location1: ref State, value: (state + 1L)) == state) {
                    body = candidate;
                    partition = ((int)next);
                    return true;
                }
            }
        }
        public void Run(IJobPartitions body, int partition) {
            if (!PartitionFault.TryRun(body: body, error: out var error, partition: partition, rank: Rank)) {
                lock (m_faultGate) {
                    Fault.Record(error: error!, partition: partition);
                }
            }
        }
    }
    // One fork's error policy, shared by the inline and the parallel path: run every partition, keep the exception of
    // the lowest-numbered one that threw, and rethrow it once all have run.
    private struct PartitionFault {
        private PartitionFailure m_failure;

        public static bool TryRun(IJobPartitions body, int partition, int rank, out Exception? error) {
            var running = RunningRank;

            PartitionDepth++;
            RunningRank = (rank + 1);
            try {
                body.Run(partition: partition);
                error = null;
                return true;
            } catch (Exception exception) {
                error = exception;
                return false;
            } finally {
                PartitionDepth--;
                RunningRank = running;
            }
        }
        public void Run(IJobPartitions body, int partition, int rank) {
            if (!TryRun(body: body, error: out var error, partition: partition, rank: rank)) {
                Record(error: error!, partition: partition);
            }
        }
        public void Record(Exception error, int partition) => m_failure.Record(error: error, partition: partition);
        public readonly void Rethrow() => m_failure.Rethrow();
    }
}
