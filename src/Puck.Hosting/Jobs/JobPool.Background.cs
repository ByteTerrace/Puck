using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Hosting.Jobs;

public sealed partial class JobPool {
    private static readonly WaitReason SettleWait = new("jobs", "background units to end");
    // How many jobs one look for a class's next unit asks the byte account to admit before it gives the worker back to
    // the foreground: each refusal defers a job, which holds its place.
    private const int AdmissionLooks = 4;

    // The background scheduler's state: the owners by class, the channels, the jobs submitted and not settled, the jobs
    // in owners' queues (deferred ones included), the owners whose deferred job holds its place, and whether the pool
    // is settling. Every job's place moves under it; a unit runs outside it.
    private readonly Lock m_gate = new();
    private readonly List<JobOwner>[] m_owners;
    private readonly List<JobChannel> m_channels = [];
    // Set while no job is unsettled and no settlement's handoff is still being made (m_delivering): what a settlement
    // waits for, so the host's teardown never starts beside a worker still publishing a result or releasing its memory.
    // Never disposed: a slim event the door waits on holds no handle, and a step posted after the pool's disposal still
    // settles through it.
    private readonly ManualResetEventSlim m_quiet = new(initialState: true, spinCount: 0);
    // Every submission's sequence, across every pool: a run-after edge names its successor's submission by it
    // (SettleLocked), so a job submitted again, even to another pool, is never mistaken for the submission an old
    // edge was made to.
    private static long Submissions;
    private int m_unsettled;
    // The settled jobs whose handoffs (Deliveries) are still being made outside the gate.
    private int m_delivering;
    private int m_queued;
    private int m_deferredOwners;
    private int m_roomPoller;
    private bool m_settling;
    // The owners one-off work shares, one per background class (SharedOwner), made with the pool.
    private readonly JobOwner[] m_shared;
    // Each class's clock, in its virtual time (JobShare): the account of the competitor a worker took last, which only
    // rises. A competitor whose work comes back stands at it, ahead of every competitor that ran meanwhile.
    private readonly long[] m_clocks = new long[ClassCount];
    // The account each set of peers shares on this pool: peers hold no pool's state, so one serves every pool.
    private readonly Dictionary<JobPeers, JobShare> m_peerShares = new(comparer: ReferenceEqualityComparer.Instance);
    // Under the gate, a take's scratch: the peers whose order named a first among their next jobs (TakeLocked).
    private readonly HashSet<JobPeers> m_ledPeers = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Gets the owner the pool's one-off work of a background class shares, in submission order and at
    /// <see cref="JobUrgency.Awaited"/>: work no subsystem ranks against its own and some consumer waits for (a build, a
    /// compile, a disposal sweep, a preview, a navigation bake), which
    /// <see cref="Run{T}(JobClass, Func{CancellationToken, T}, CancellationToken)"/> and <see cref="IBackgroundJobs.Submit"/>
    /// submit under. The pool keeps it for its life; never dispose it.</summary>
    /// <param name="jobClass">The class: <see cref="JobClass.Bake"/> or <see cref="JobClass.Lighting"/>.</param>
    /// <returns>The shared owner of the class.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class.</exception>
    public JobOwner SharedOwner(JobClass jobClass) {
        if (!jobClass.IsBackground()) {
            throw new ArgumentOutOfRangeException(actualValue: jobClass, message: "A shared owner's class is a background class.", paramName: nameof(jobClass));
        }
        return m_shared[((int)jobClass - FirstBackground)];
    }
    /// <summary>Runs one-off work as a job whose outcome is a task (<see cref="TaskJob{T}"/>), under the class's shared
    /// owner (<see cref="SharedOwner"/>).</summary>
    /// <typeparam name="T">The work's result.</typeparam>
    /// <param name="jobClass">The class it runs at: <see cref="JobClass.Bake"/> or <see cref="JobClass.Lighting"/>.</param>
    /// <param name="work">The work, given the token.</param>
    /// <param name="cancellationToken">Cancels the job before any thread starts it, and is handed to the work.</param>
    /// <returns>The submitted job, whose <see cref="TaskJob{T}.Outcome"/> completes with the work.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class.</exception>
    public TaskJob<T> Run<T>(JobClass jobClass, Func<CancellationToken, T> work, CancellationToken cancellationToken = default) {
        var job = new TaskJob<T>(cancellationToken: cancellationToken, work: work);

        Submit(channel: null, job: job, owner: SharedOwner(jobClass: jobClass));
        return job;
    }
    /// <summary>Runs one-off asynchronous work as a job whose outcome is a task (<see cref="TaskJob{T}"/>): the unit runs
    /// the work's synchronous start, and the task completes as the work's own task does.</summary>
    /// <typeparam name="T">The work's result.</typeparam>
    /// <param name="jobClass">The class its start runs at: <see cref="JobClass.Bake"/> or <see cref="JobClass.Lighting"/>.</param>
    /// <param name="work">The work, given the token.</param>
    /// <param name="cancellationToken">Cancels the job before any thread starts it, and is handed to the work.</param>
    /// <returns>The submitted job, whose <see cref="TaskJob{T}.Outcome"/> completes with the work's task.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class.</exception>
    public TaskJob<T> Run<T>(JobClass jobClass, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) {
        var job = new TaskJob<T>(cancellationToken: cancellationToken, work: work);

        Submit(channel: null, job: job, owner: SharedOwner(jobClass: jobClass));
        return job;
    }
    /// <summary>Runs work as one unit of the class's shared owner once a task has completed, however it completed: the
    /// step that follows what asynchronous work waited for (a canceled build's discard once the build returns), run on
    /// the pool rather than where the task completed (<see cref="JobSteps"/>). A step the pool cancels before it runs
    /// (its settlement) runs on the settling thread, so the work always runs once.</summary>
    /// <param name="task">The task the work follows.</param>
    /// <param name="jobClass">The class it runs at: <see cref="JobClass.Bake"/> or <see cref="JobClass.Lighting"/>.</param>
    /// <param name="work">The work.</param>
    /// <returns>A task that completes once the work has run, faulted with what it threw.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="task"/> or <paramref name="work"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class.</exception>
    public Task RunAfter(Task task, JobClass jobClass, Action work) {
        ArgumentNullException.ThrowIfNull(argument: task);
        ArgumentNullException.ThrowIfNull(argument: work);
        _ = SharedOwner(jobClass: jobClass);

        var step = new StepJob(completion: new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously), jobClass: jobClass, pool: this, step: work);

        task.ConfigureAwait(continueOnCapturedContext: false).GetAwaiter().UnsafeOnCompleted(continuation: step.Post);
        return step.Completion!;
    }
    /// <summary>Submits resumable work from below the host (<see cref="IBackgroundJobs"/>) as a job of the class's shared
    /// owner.</summary>
    /// <param name="work">The work.</param>
    /// <param name="jobClass">The background class it runs at.</param>
    /// <returns>The work's ticket.</returns>
    IBackgroundTicket IBackgroundJobs.Submit(IBackgroundWork work, JobClass jobClass) {
        ArgumentNullException.ThrowIfNull(argument: work);

        var job = new WorkJob(work: work);

        Submit(channel: null, job: job, owner: SharedOwner(jobClass: jobClass));
        return job;
    }

    /// <summary>Creates the owner of one subsystem's background jobs: their class, how they share it, and the comparer that
    /// ranks them.</summary>
    /// <param name="name">The owner's name, for diagnostics.</param>
    /// <param name="jobClass">The class every job of the owner runs at: <see cref="JobClass.Bake"/> or
    /// <see cref="JobClass.Lighting"/>.</param>
    /// <param name="urgency">How the owner shares its class with the class's other owners (<see cref="JobUrgency"/>).</param>
    /// <param name="comparer">Ranks the owner's jobs, a negative answer running its first argument first; read live
    /// under the scheduler's gate (<see cref="JobOwner"/>). <see langword="null"/> runs them in submission order.</param>
    /// <returns>The owner, which the pool keeps until it is disposed and its last job has settled.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class: the frame and the
    /// tick fork and join, and queue nothing.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    public JobOwner CreateOwner(string name, JobClass jobClass, JobUrgency urgency, IComparer<BackgroundJob>? comparer = null) =>
        AddOwner(comparer: comparer, jobClass: jobClass, name: name, peers: null, urgency: urgency);
    /// <summary>Creates the owner of one subsystem's background jobs that ranks its next job against its peers' by their
    /// shared order (<see cref="JobPeers"/>), and shares its class with the class's other owners as one with them, at their
    /// urgency.</summary>
    /// <param name="name">The owner's name, for diagnostics.</param>
    /// <param name="jobClass">The class every job of the owner runs at: <see cref="JobClass.Bake"/> or
    /// <see cref="JobClass.Lighting"/>.</param>
    /// <param name="peers">The owners of the class the owner ranks its next job against.</param>
    /// <param name="comparer">Ranks the owner's jobs, a negative answer running its first argument first; read live
    /// under the scheduler's gate (<see cref="JobOwner"/>). <see langword="null"/> runs them in submission order.</param>
    /// <returns>The owner, which the pool keeps until it is disposed and its last job has settled.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="peers"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class: the frame and the
    /// tick fork and join, and queue nothing.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    public JobOwner CreateOwner(string name, JobClass jobClass, JobPeers peers, IComparer<BackgroundJob>? comparer = null) {
        ArgumentNullException.ThrowIfNull(argument: peers);
        return AddOwner(comparer: comparer, jobClass: jobClass, name: name, peers: peers, urgency: peers.Urgency);
    }
    private JobOwner AddOwner(string name, JobClass jobClass, JobUrgency urgency, IComparer<BackgroundJob>? comparer, JobPeers? peers) {
        ArgumentException.ThrowIfNullOrEmpty(argument: name);
        if (!jobClass.IsBackground()) {
            throw new ArgumentOutOfRangeException(actualValue: jobClass, message: "A job owner's class is a background class; the frame and the tick fork and join.", paramName: nameof(jobClass));
        }
        ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);

        lock (m_gate) {
            var share = ((peers is null) ? new JobShare(urgency: urgency) : PeerShareLocked(peers: peers));
            var owner = new JobOwner(comparer: comparer, jobClass: jobClass, name: name, peers: peers, pool: this, share: share);

            m_owners[(int)jobClass].Add(item: owner);
            return owner;
        }
    }
    // Under the gate: the account a set of peers shares on this pool, made with its first owner here.
    private JobShare PeerShareLocked(JobPeers peers) {
        if (!m_peerShares.TryGetValue(key: peers, value: out var share)) {
            share = new JobShare(urgency: peers.Urgency);
            m_peerShares.Add(key: peers, value: share);
        }
        return share;
    }
    /// <summary>Creates a result channel: the one handoff of one consumer's results of one kind into the frame thread
    /// (<see cref="JobChannel{TJob}"/>).</summary>
    /// <typeparam name="TJob">The job type the channel carries.</typeparam>
    /// <param name="name">The channel's name, for diagnostics.</param>
    /// <param name="capacity">The most results its producer can land in one frame; at least one.</param>
    /// <param name="discard">Takes a job whose result will never be read: a cancelled one, on the thread that settles it,
    /// and at settlement or disposal whatever the channel still holds, on the settling thread. It releases what the job
    /// holds and must not throw; it may read the job's <see cref="BackgroundJob.Status"/> to keep a completed result
    /// (a cache's write) rather than drop it.</param>
    /// <returns>The channel, registered with the pool until it is disposed.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is not positive.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="discard"/> is <see langword="null"/>.</exception>
    public JobChannel<TJob> CreateChannel<TJob>(string name, int capacity, Action<TJob> discard) where TJob : BackgroundJob {
        ArgumentException.ThrowIfNullOrEmpty(argument: name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: capacity);
        ArgumentNullException.ThrowIfNull(argument: discard);

        var channel = new JobChannel<TJob>(capacity: capacity, discard: discard, name: name, pool: this);

        lock (m_gate) {
            m_channels.Add(item: channel);
        }
        return channel;
    }
    /// <summary>Submits a background job: it runs at its owner's class and rank once every run-after predecessor has
    /// settled and its admission is granted, one bounded unit at a time, and settles into its channel.</summary>
    /// <typeparam name="TJob">The job type.</typeparam>
    /// <param name="job">The job; one never submitted, or one settled whose consumer has taken it.</param>
    /// <param name="owner">The owner that ranks it (<see cref="CreateOwner(string, JobClass, JobUrgency, IComparer{BackgroundJob}?)"/>).</param>
    /// <param name="channel">The channel its settlement goes to, or <see langword="null"/> for a job whose result is
    /// published elsewhere; a fault with no channel is written to the diagnostics.</param>
    /// <param name="after">The run-after predecessors: jobs submitted to this pool, of any owner, after every one of
    /// which this job becomes runnable. An edge orders work and carries nothing: a predecessor that faults or is cancelled
    /// releases its successors as one that completes does, and a successor that needs its predecessor's result reads its
    /// status. A predecessor already settled adds no edge.</param>
    /// <param name="admission">The storage it admits before its first unit (<see cref="JobAdmission"/>); default admits
    /// none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="job"/>, <paramref name="owner"/> or a predecessor is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="owner"/> or <paramref name="channel"/> belongs to another pool,
    /// or a predecessor was never submitted to this one.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="job"/> is in flight, or settled and not yet taken by its
    /// consumer.</exception>
    /// <exception cref="ObjectDisposedException">The owner or the channel has been disposed.</exception>
    /// <remarks>Safe from any thread, and never waits. A job submitted once the pool is settling (<see cref="Settle()"/>)
    /// is cancelled at once and goes to its channel's discard action.</remarks>
    public void Submit<TJob>(TJob job, JobOwner owner, JobChannel<TJob>? channel, ReadOnlySpan<BackgroundJob> after = default, JobAdmission admission = default) where TJob : BackgroundJob {
        ArgumentNullException.ThrowIfNull(argument: job);
        ArgumentNullException.ThrowIfNull(argument: owner);
        if (!ReferenceEquals(owner.Pool, this)) {
            throw new ArgumentException(message: "The owner belongs to another pool.", paramName: nameof(owner));
        }
        if (channel is not null) {
            if (!ReferenceEquals(channel.Pool, this)) {
                throw new ArgumentException(message: "The channel belongs to another pool.", paramName: nameof(channel));
            }
            ObjectDisposedException.ThrowIf(condition: channel.Disposed, instance: channel);
        }

        var deliveries = default(Deliveries);
        var runnable = false;

        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: owner.Closed, instance: owner);
            if ((job.StatusLocked is JobStatus.Waiting or JobStatus.Queued or JobStatus.Running) || job.InChannel) {
                throw new InvalidOperationException(message: "The job is in flight; submit it again once it has settled and its consumer has taken it.");
            }
            foreach (var predecessor in after) {
                ArgumentNullException.ThrowIfNull(argument: predecessor, paramName: nameof(after));
                if (!ReferenceEquals(predecessor.Pool, this) || (predecessor.StatusLocked == JobStatus.Idle)) {
                    throw new ArgumentException(message: "A run-after predecessor is a job submitted to this pool.", paramName: nameof(after));
                }
            }

            job.Reset(admission: admission, channel: channel, owner: owner, pool: this, sequence: Interlocked.Increment(location: ref Submissions));
            m_unsettled++;
            owner.UnsettledCount++;
            // A settling pool settles the job here and now, so the pool stays quiet: an await's step posted after the
            // pool settled (JobSteps) runs on the posting thread as its settlement, with nothing for a settlement to wait on.
            if (!m_settling) { m_quiet.Reset(); }
            if (m_settling) {
                _ = job.RequestCancel();
                SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
            } else {
                foreach (var predecessor in after) {
                    if (!ReferenceEquals(predecessor, job) && (predecessor.StatusLocked is JobStatus.Waiting or JobStatus.Queued or JobStatus.Running)) {
                        (predecessor.Successors ??= []).Add(item: (job, job.Sequence));
                        job.PendingPredecessors++;
                    }
                }
                if (job.PendingPredecessors > 0) {
                    job.StatusLocked = JobStatus.Waiting;
                    _ = owner.Waiting.Add(item: job);
                } else {
                    EnqueueLocked(job: job, owner: owner);
                    runnable = true;
                }
            }
        }
        deliveries.Deliver(pool: this);
        if (runnable) {
            WakeBackground(wanted: 1);
        }
    }
    /// <summary>Settles every background job and drains every channel: cancels every job, settles at once the ones no
    /// worker holds, waits for the units running to return (the pool's workers all open to them), and then hands what every
    /// channel holds to its discard action, on the calling thread. A host calls it on its frame thread at shutdown, after
    /// its frame loop and before it disposes the render root and the device, so nothing a job's result reaches is gone
    /// first. Afterwards a submitted job is cancelled at once; forks run as before.</summary>
    /// <param name="deadline">How long to wait for the units still running.</param>
    /// <returns><see langword="true"/> once every job has settled and every channel is drained;
    /// <see langword="false"/> while units still run, when the caller calls again.</returns>
    public bool Settle(WaitDeadline deadline) {
        var deliveries = default(Deliveries);

        lock (m_gate) {
            m_settling = true;
            foreach (var owners in m_owners) {
                // Backwards: an owner retired with its last job settled leaves the list.
                for (var index = (owners.Count - 1); (index >= 0); index--) {
                    CancelOwnerLocked(deliveries: ref deliveries, owner: owners[index]);
                }
            }
        }
        // Every worker opens to the units still running, and to their forks, so they return.
        _ = Interlocked.Exchange(location1: ref m_mode, value: (int)JobFramePhase.Open);
        WakeBackground(wanted: int.MaxValue);
        deliveries.Deliver(pool: this);
        if (HostWaits.Wait(deadline: deadline, reason: in SettleWait, signal: m_quiet) == WaitOutcome.DeadlinePassed) {
            return false;
        }

        JobChannel[] channels;

        lock (m_gate) {
            channels = [.. m_channels];
        }
        foreach (var channel in channels) {
            _ = channel.DiscardAll();
        }
        return true;
    }
    /// <summary>Settles every background job and drains every channel (<see cref="Settle(WaitDeadline)"/>), however long
    /// the units still running take: what a unit works on is its owner's, which the host disposes next. Each
    /// <see cref="WaitDeadline.SynchronousBudget"/> it outlasts names the owners whose units still run and waits
    /// again.</summary>
    public void Settle() {
        while (!Settle(deadline: WaitDeadline.Synchronous())) {
            EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: settling has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more for background units of {DescribeRunning()}; waiting on]");
        }
    }

    internal void Cancel(BackgroundJob job) {
        var deliveries = default(Deliveries);

        lock (m_gate) {
            if (!ReferenceEquals(job.Pool, this) || (job.StatusLocked is JobStatus.Idle or JobStatus.Completed or JobStatus.Faulted or JobStatus.Cancelled)) {
                return;
            }
            if (job.RequestCancel() && (job.StatusLocked == JobStatus.Running)) {
                deliveries.Stop(job: job);
            }
            CancelLocked(deliveries: ref deliveries, job: job, owner: job.OwnedBy!);
        }
        deliveries.Deliver(pool: this);
    }
    internal void CancelAll(JobOwner owner) {
        var deliveries = default(Deliveries);

        lock (m_gate) {
            CancelOwnerLocked(deliveries: ref deliveries, owner: owner);
        }
        deliveries.Deliver(pool: this);
    }
    internal void Retire(JobOwner owner) {
        var deliveries = default(Deliveries);

        lock (m_gate) {
            owner.Closed = true;
            CancelOwnerLocked(deliveries: ref deliveries, owner: owner);
            if (owner.UnsettledCount == 0) {
                _ = m_owners[(int)owner.Class].Remove(item: owner);
            }
        }
        deliveries.Deliver(pool: this);
    }
    internal void Rerank(JobOwner owner) {
        lock (m_gate) {
            owner.Ready.Rebuild();
            owner.Fresh.Rebuild();
        }
    }
    internal void Unregister(JobChannel channel) {
        lock (m_gate) {
            _ = m_channels.Remove(item: channel);
        }
    }

    // Takes the next job of a class and runs one unit of it, admitting it first when it must be; answers whether a unit
    // ran or a job settled. A job the byte account defers holds its place, and the worker looks again, a few times.
    private bool TryRunJob(int rank) {
        for (var look = 0; (look < AdmissionLooks); look++) {
            var deliveries = default(Deliveries);
            BackgroundJob? job;
            JobOwner? owner;
            var admit = false;
            var alone = false;
            var epoch = 0L;

            lock (m_gate) {
                if (!TakeLocked(rank: rank, job: out job, owner: out owner)) {
                    return false;
                }
                if (job.CancellationRequested) {
                    SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
                } else {
                    admit = ((job.Admission.Memory is not null) && !job.Admitted);
                    if (admit) {
                        // Nothing else of the owner holds an admission, and none can be granted while this one is asked
                        // for (Admitting), so the answer holds until it is in.
                        alone = (owner.AdmittedCount == 0);
                        owner.Admitting = true;
                        epoch = job.Admission.Memory!.Account.RoomEpoch;
                    }
                    job.StatusLocked = JobStatus.Running;
                    _ = owner.Running.Add(item: job);
                    TakeTurnLocked(owner: owner, rank: rank);
                }
            }
            if (deliveries.Count != 0) {
                deliveries.Deliver(pool: this);
                return true;
            }
            // The admission's own answer decides, never the job's status read after it: a job it settled can be
            // submitted again by its settlement hook and taken by another worker before this one looks.
            if (admit) {
                switch (Admit(alone: alone, epoch: epoch, job: job, owner: owner)) {
                    case Admission.Deferred:
                        continue;
                    case Admission.Settled:
                        return true;
                }
            }
            RunUnit(job: job, owner: owner, rank: rank);
            return true;
        }
        return false;
    }
    // What an admission decided for the job a worker holds.
    private enum Admission : byte {
        // Admitted: the worker runs its unit.
        Runs,
        // Refused for now: the job holds its place in its owner's queue, and the worker looks again.
        Deferred,
        // Settled on the way (cancelled, or the account threw): the job is no longer the worker's.
        Settled,
    }
    // Asks the byte account for a job's admission outside the gate: the job's peak where it fits, or whatever the room
    // says where nothing else of its owner holds one. A refusal defers the job, which holds its place in its owner's
    // queue.
    private Admission Admit(BackgroundJob job, JobOwner owner, bool alone, long epoch) {
        var memory = job.Admission.Memory!;
        var admitted = false;
        Exception? error = null;

        try {
            if (alone) {
                memory.ReserveForProgress(peak: job.Admission.Peak);
                admitted = true;
            } else {
                admitted = memory.TryReserve(peak: job.Admission.Peak);
            }
        } catch (Exception exception) {
            error = exception;
        }

        var deliveries = default(Deliveries);
        var decided = Admission.Runs;

        lock (m_gate) {
            owner.Admitting = false;
            if (admitted) {
                job.Admitted = true;
                owner.AdmittedCount++;
            }
            if ((error is not null) || job.CancellationRequested || !admitted) {
                // No unit runs: the turn taken for it is given back.
                ChargeLocked(owner: owner, ticks: -UnitBoundTicks);
            }
            if (error is not null) {
                _ = owner.Running.Remove(item: job);
                SettleLocked(deliveries: ref deliveries, fault: ExceptionDispatchInfo.Capture(source: error), job: job, owner: owner, status: JobStatus.Faulted);
                decided = Admission.Settled;
            } else if (job.CancellationRequested) {
                _ = owner.Running.Remove(item: job);
                SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
                decided = Admission.Settled;
            } else if (!admitted) {
                _ = owner.Running.Remove(item: job);
                job.StatusLocked = JobStatus.Queued;
                owner.Deferred = job;
                owner.DeferredEpoch = epoch;
                m_deferredOwners++;
                m_queued++;
                decided = Admission.Deferred;
            }
        }
        deliveries.Deliver(pool: this);
        return decided;
    }
    // Runs one unit of a job a worker holds, then queues it again at its rank or settles it.
    private void RunUnit(BackgroundJob job, JobOwner owner, int rank) {
        var started = Stopwatch.GetTimestamp();
        var running = RunningRank;
        var step = JobStep.Done;
        ExceptionDispatchInfo? fault = null;

        job.Ran = true;

        RunningRank = (rank + 1);
        try {
            step = job.RunUnit(unit: new JobUnit(job: job, pool: this, started: started));
        } catch (Exception exception) {
            fault = ExceptionDispatchInfo.Capture(source: exception);
        } finally {
            RunningRank = running;
        }
        var ticks = (Stopwatch.GetTimestamp() - started);

        owner.NoteUnit(ticks: ticks);

        var deliveries = default(Deliveries);

        lock (m_gate) {
            _ = owner.Running.Remove(item: job);
            // The turn was taken at one unit bound; the unit's own length settles it.
            ChargeLocked(owner: owner, ticks: (ticks - UnitBoundTicks));
            if (fault is not null) {
                SettleLocked(deliveries: ref deliveries, fault: fault, job: job, owner: owner, status: JobStatus.Faulted);
            } else if (job.CancellationRequested) {
                SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
            } else if (step == JobStep.Done) {
                SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Completed);
            } else {
                EnqueueLocked(job: job, owner: owner);
            }
        }
        deliveries.Deliver(pool: this);
    }

    // Under the gate: the job a worker runs next in a class, taken from its owner's queue: of every owner's next job, the
    // one whose competitor (the owner, or its peers as one) the class has given the least of its time, weighed by urgency
    // (JobShare), ties by submission; where owners share peers (JobPeers), only the first of their next jobs by the peers'
    // order. A competitor whose work comes back after none was runnable stands at the class's clock, so it is taken ahead
    // of every competitor that ran meanwhile, whatever their queues hold. A peers' order that reads moving state can read
    // inconsistently for a moment and name no first; the class then takes without it, so a runnable job is always taken.
    private bool TakeLocked(int rank, out BackgroundJob job, out JobOwner owner) {
        var owners = m_owners[rank];
        var clock = m_clocks[rank];
        BackgroundJob? best = null;
        JobOwner? bestOwner = null;
        var bestPass = 0L;
        var leaderless = false;
        var led = m_ledPeers;

        led.Clear();
        foreach (var candidateOwner in owners) {
            if (candidateOwner.CandidateLocked() is not { } candidate) { continue; }
            if (candidateOwner.Peers is { } peers) {
                if (!LeadsPeersLocked(candidate: candidate, owner: candidateOwner, owners: owners, peers: peers)) {
                    leaderless = true;
                    continue;
                }
                _ = led.Add(item: peers);
            }
            Consider(best: ref best, bestOwner: ref bestOwner, bestPass: ref bestPass, candidate: candidate, candidateOwner: candidateOwner, clock: clock);
        }
        // A peers' order that named no first among its group's next jobs (one reading moving state inconsistently for a
        // moment) leaves that group, and that group alone, to compete without it, whatever other owners offer.
        if (leaderless) {
            foreach (var candidateOwner in owners) {
                if ((candidateOwner.Peers is { } peers) && !led.Contains(item: peers) && (candidateOwner.CandidateLocked() is { } candidate)) {
                    Consider(best: ref best, bestOwner: ref bestOwner, bestPass: ref bestPass, candidate: candidate, candidateOwner: candidateOwner, clock: clock);
                }
            }
        }
        if ((best is null) || (bestOwner is null)) {
            job = null!;
            owner = null!;
            return false;
        }
        if (ReferenceEquals(best, bestOwner.Deferred)) {
            bestOwner.Deferred = null;
            m_deferredOwners--;
        } else {
            best.Heap!.Remove(job: best);
        }
        m_queued--;
        job = best;
        owner = bestOwner;
        return true;
    }
    // Keeps the better of the best candidate so far and another: the lesser account, each lifted to the class's clock,
    // ties by submission.
    private static void Consider(ref BackgroundJob? best, ref JobOwner? bestOwner, ref long bestPass, BackgroundJob candidate, JobOwner candidateOwner, long clock) {
        var pass = Math.Max(val1: candidateOwner.Share.Pass, val2: clock);

        if ((best is null) || (pass < bestPass) || ((pass == bestPass) && (candidate.Sequence < best.Sequence))) {
            best = candidate;
            bestOwner = candidateOwner;
            bestPass = pass;
        }
    }
    // Under the gate: a worker takes a unit of an owner's job. Its competitor's account rises to the class's clock where it
    // stood below it (its work came back after none was runnable), the clock rises to it, and the account advances by one
    // unit bound at its stride; the unit's own length corrects that as it returns (ChargeLocked).
    private void TakeTurnLocked(JobOwner owner, int rank) {
        var share = owner.Share;
        var clock = Math.Max(val1: m_clocks[rank], val2: share.Pass);

        m_clocks[rank] = clock;
        share.Pass = (clock + (share.Stride * UnitBoundTicks));
    }
    // Under the gate: charges an owner's competitor for ticks of its class's time at its stride (given back where
    // negative), its account standing never more than ShareLeadTicks ahead of the class's clock, so one long unit (a
    // compile, a driver's pipeline creation) puts the owner's next job behind a bounded run of others' units.
    private void ChargeLocked(JobOwner owner, long ticks) {
        var share = owner.Share;

        share.Pass = Math.Min(val1: (share.Pass + (share.Stride * ticks)), val2: (m_clocks[(int)owner.Class] + ShareLeadTicks));
    }
    // Under the gate: whether an owner's next job is the first of its peers' next jobs by their order (no peer of the class
    // offers one the order runs before it). A handful of owners share peers, so each look compares them pairwise.
    private static bool LeadsPeersLocked(List<JobOwner> owners, JobOwner owner, BackgroundJob candidate, JobPeers peers) {
        foreach (var other in owners) {
            if (ReferenceEquals(objA: other, objB: owner) || !ReferenceEquals(objA: other.Peers, objB: peers)) { continue; }
            if ((other.CandidateLocked() is { } rival) && (peers.Compare(left: rival, right: candidate) < 0)) { return false; }
        }
        return true;
    }
    // Under the gate: queues a runnable job at its rank, with the jobs that hold their admission or need none, or with
    // those still to admit.
    private void EnqueueLocked(BackgroundJob job, JobOwner owner) {
        job.StatusLocked = JobStatus.Queued;
        (((job.Admission.Memory is null) || job.Admitted) ? owner.Ready : owner.Fresh).Push(job: job);
        m_queued++;
    }
    // Under the gate: settles a cancelled job no worker holds; one a worker holds settles when its unit returns.
    private void CancelLocked(BackgroundJob job, JobOwner owner, ref Deliveries deliveries) {
        switch (job.StatusLocked) {
            case JobStatus.Waiting:
                _ = owner.Waiting.Remove(item: job);
                break;
            case JobStatus.Queued:
                if (ReferenceEquals(owner.Deferred, job)) {
                    owner.Deferred = null;
                    m_deferredOwners--;
                } else {
                    job.Heap!.Remove(job: job);
                }
                m_queued--;
                break;
            default:
                return;
        }
        SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
    }
    // Under the gate: cancels every job of an owner, settling at once every one no worker holds; one a worker holds is
    // told outside the gate (BackgroundJob.OnCancelRequested), so a unit running a call it cannot split stops the call.
    // Every job is marked before any settles, so a waiting job a settling one releases stays waiting for its own
    // settlement here.
    private void CancelOwnerLocked(JobOwner owner, ref Deliveries deliveries) {
        foreach (var running in owner.Running) {
            if (running.RequestCancel()) {
                deliveries.Stop(job: running);
            }
        }

        var settling = new List<BackgroundJob>(collection: owner.Waiting);
        var waiting = settling.Count;

        owner.Waiting.Clear();
        owner.Ready.DrainTo(into: settling);
        owner.Fresh.DrainTo(into: settling);
        if (owner.Deferred is { } deferred) {
            settling.Add(item: deferred);
            owner.Deferred = null;
            m_deferredOwners--;
        }
        m_queued -= (settling.Count - waiting);
        foreach (var job in settling) {
            _ = job.RequestCancel();
        }
        foreach (var job in settling) {
            SettleLocked(deliveries: ref deliveries, fault: null, job: job, owner: owner, status: JobStatus.Cancelled);
        }
    }
    // Under the gate: settles a job no queue and no worker holds any longer. Its admission's promise is released (outside
    // the gate) unless it keeps it, its channel holds it until its consumer takes it, and each run-after successor whose
    // last predecessor it was becomes runnable.
    private void SettleLocked(BackgroundJob job, JobOwner owner, JobStatus status, ExceptionDispatchInfo? fault, ref Deliveries deliveries) {
        var release = ((job.Admitted && !job.Admission.KeepsReservation) ? job.Admission.Memory : null);

        if (job.Admitted) {
            owner.AdmittedCount--;
        }
        job.SetFault(fault: fault);
        job.StatusLocked = status;
        job.InChannel = (job.Channel is not null);
        m_unsettled--;
        owner.UnsettledCount--;
        m_delivering++;
        deliveries.Add(delivery: new Delivery(Channel: job.Channel, Fault: fault, Job: job, Owner: owner, Release: release, Status: status));
        if (job.Successors is { Count: > 0 } successors) {
            foreach (var (successor, sequence) in successors) {
                // A successor settled (cancelled) and submitted again since the edge was made is no longer this one's.
                if ((successor.Sequence != sequence) || (successor.StatusLocked != JobStatus.Waiting) || (--successor.PendingPredecessors != 0)) {
                    continue;
                }
                // A successor marked cancelled is being settled by its owner's cancellation; a settling pool queues
                // nothing more.
                if (successor.CancellationRequested || m_settling) {
                    continue;
                }

                var successorOwner = successor.OwnedBy!;

                _ = successorOwner.Waiting.Remove(item: successor);
                EnqueueLocked(job: successor, owner: successorOwner);
                deliveries.Runnable++;
            }
            successors.Clear();
        }
        if (owner.Closed && (owner.UnsettledCount == 0)) {
            _ = m_owners[(int)owner.Class].Remove(item: owner);
        }
    }
    // Whether a worker may run background work now: the cap leaves it a permit, and a background fork has a partition
    // untaken or an owner has a job it may take.
    private bool HasBackgroundWork() {
        if (BackgroundRoom() <= 0) {
            return false;
        }
        if (HasUntaken(firstRank: FirstBackground, endRank: ClassCount)) {
            return true;
        }
        lock (m_gate) {
            for (var rank = FirstBackground; (rank < ClassCount); rank++) {
                foreach (var owner in m_owners[rank]) {
                    if (owner.CandidateLocked() is not null) {
                        return true;
                    }
                }
            }
        }
        return false;
    }
    // Counts a pass's handoffs made: the pool is quiet once no job is unsettled and none is still being handed off.
    private void Delivered(int count) {
        lock (m_gate) {
            m_delivering -= count;
            if ((m_unsettled == 0) && (m_delivering == 0)) {
                m_quiet.Set();
            }
        }
    }
    // Names the owners whose units still run, for a settlement's report.
    private string DescribeRunning() {
        var names = new List<string>();

        lock (m_gate) {
            foreach (var owners in m_owners) {
                foreach (var owner in owners) {
                    if (owner.Running.Count > 0) {
                        names.Add(item: $"{owner.Name} ({owner.Running.Count})");
                    }
                }
            }
        }
        return ((names.Count == 0) ? "none" : string.Join(separator: ", ", values: names));
    }

    // One settled job's handoff, made outside the gate: its admission's promise released, then the job to its channel
    // (completed or faulted) or to the channel's discard action (cancelled).
    private readonly record struct Delivery(BackgroundJob Job, JobOwner Owner, JobStatus Status, ExceptionDispatchInfo? Fault, JobChannel? Channel, MemoryAccount.Owner? Release);

    // The handoffs one pass under the gate made, delivered once it is left, the jobs a worker holds that it cancelled,
    // told then (BackgroundJob.OnCancelRequested), and the jobs it made runnable, whose workers are woken then. The first
    // handoff is held in place, so a unit's own settlement allocates nothing.
    private struct Deliveries {
        private Delivery m_first;
        private List<Delivery>? m_rest;
        private List<BackgroundJob>? m_stopped;

        public int Count { readonly get; private set; }
        public int Runnable;

        public void Add(in Delivery delivery) {
            if (Count == 0) {
                m_first = delivery;
            } else {
                (m_rest ??= []).Add(item: delivery);
            }
            Count++;
        }
        // Notes a job a worker holds that the pass cancelled.
        public void Stop(BackgroundJob job) => (m_stopped ??= []).Add(item: job);
        public readonly void Deliver(JobPool pool) {
            // The units running first: each stops its call as soon as it is told, beside the handoffs below.
            if (m_stopped is { } stopped) {
                foreach (var job in stopped) {
                    try {
                        job.OnCancelRequested();
                    } catch (Exception exception) {
                        EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: a job of '{job.Owner?.Name}' threw as it was told of its cancellation: {exception.GetType().Name}: {exception.Message}]");
                    }
                }
            }
            if (Count != 0) {
                try {
                    Hand(delivery: in m_first);
                    if (m_rest is { } rest) {
                        foreach (var delivery in rest) {
                            Hand(delivery: in delivery);
                        }
                    }
                } finally {
                    pool.Delivered(count: Count);
                }
            }
            if (Runnable > 0) {
                pool.WakeBackground(wanted: Runnable);
            }
        }

        private static void Hand(in Delivery delivery) {
            if (delivery.Release is { } memory) {
                try {
                    memory.ReleaseReservation();
                } catch (Exception exception) {
                    Report(owner: delivery.Owner, what: $"release of '{memory.Name}' threw", error: exception);
                }
            }
            try {
                delivery.Job.OnSettled();
            } catch (Exception exception) {
                Report(owner: delivery.Owner, what: "settlement hook threw", error: exception);
            }
            if (delivery.Channel is { } channel) {
                if (delivery.Status == JobStatus.Cancelled) {
                    channel.Discard(job: delivery.Job);
                } else {
                    channel.Publish(fault: delivery.Fault, job: delivery.Job);
                }
            } else if (delivery.Fault is { } fault) {
                Report(owner: delivery.Owner, what: "faulted with no channel to carry it", error: fault.SourceException);
            }
        }
        private static void Report(JobOwner owner, string what, Exception error) =>
            EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: a job of '{owner.Name}' {what}: {error.GetType().Name}: {error.Message}]");
    }
}
