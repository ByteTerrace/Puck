using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The bake's work on the engine's job pool (Jobs): its group stages, its lattices' answers and its readbacks are
    // background jobs (BakeJob) of one owner at JobClass.Bake, ranked live by JobOrder; its floor judgements are jobs of
    // an owner of their own, one after another (JudgeFloors); and every job of the bake settles into one channel, which
    // the frame drains where it prepares (DrainJobs), and whose discard action hands a job that never ran to its end its
    // cleanup (BakeJob.Discard). The owners and the channel are made at first use by whichever thread submits first and
    // published by one interlocked exchange (OpenOnce), and the bake's retirement closes them (CloseJobs), after which a
    // job is discarded rather than submitted; no lock, so a worker submitting a stage takes none the frame holds.
    private JobOwner? m_jobOwner;
    private JobOwner? m_judgeOwner;
    private JobChannel<BakeJob>? m_jobResults;
    private int m_jobsClosed;
    // The thread that drains the channel, its one reader (JobChannel.TryRead), fixed by the first frame that prepares the
    // bake; zero before. A frame another thread prepares leaves what the channel holds to the next one this thread does.
    private int m_drainThread;

    // The settled jobs the channel holds before a job settling behind them parks with it, holding no worker: a frame's
    // worth of a cold bake's stages and answers, which the next prepared frame takes.
    private const int JobResultCapacity = 256;

    // The stages queued and not yet started, every bake's in the process (SdfMeshBakeBacklog reads them as the pool's
    // backlog), and the group stages submitted and not yet ended, run or dropped (ProducersRested).
    private static int QueuedStageCount;
    private static int LiveStageCount;

    // The pool the bake runs on: the library's, which the host composed, or the process's offline pool.
    private JobPool Jobs => (Library.Jobs ?? SdfMeshJobs.Offline);
    // Whether no stage of any bake is queued, running or carried to a later unit (ProducersRested).
    private static bool StagesIdle => (Volatile.Read(location: ref LiveStageCount) == 0);

    // Whether the pool's stages, those queued and those of groups admitted and still on their way (awaiting), fill the
    // rounds of the workers an admission's lead is priced at (SdfMeshBakeBacklog): a group admitted beyond that would only
    // hold its lattice in the queue. Counts only, so the answer is the same on a fast frame or a slow one.
    private bool Backlogged(int queued, int awaiting) => SdfMeshBakeBacklog.Holds(stages: (queued + awaiting), workers: Jobs.WorkerThreads);
    // The pool's queued stages, every residency's.
    private static int QueuedStages() => Volatile.Read(location: ref QueuedStageCount);
    // Takes the group's job count before handing off an ordinary stage.
    private bool ScheduleStage(Group group, Action work, int size = 0, Action? release = null) {
        if (!group.QueueWork()) {
            release?.Invoke();
            return false;
        }
        group.EndAwaiting();
        EnqueueStage(group: group, urgent: false, work: work, size: size, release: release);
        return true;
    }
    // Queues a group's stage as a job of the bake's owner (SubmitJob): urgent work (an answer, a bound, a load of samples,
    // a refinement once its reservation is admitted) ahead of every ordinary stage, in the order it came, and an ordinary
    // stage by its group's rank (JobOrder). The bake owns fault handling and refuses retired stages even if the pool ran
    // them; urgent work runs to release the samples or reservation it owns, and work the pool discards unrun (the bake
    // retired, the host settling the pool) releases them through `dropped`. A stage may carry the rest of its work to a
    // later unit from a resume point (Resume), which runs whatever becomes of its group once the stage has started. The
    // caller has already taken the group's job count, which the stage gives back when it ends, run or dropped.
    private void EnqueueStage(Group group, Action work, bool urgent, int size = 0, Action? release = null, Action? dropped = null, JobAdmission admission = default, SdfMeshBakeReport.StageClock? clock = null) {
        var started = false;

        // Starts the stage: gives back the room a parked copy reserved, and answers whether its work runs, as urgent work
        // does even for a retired group.
        bool Start() {
            started = true;
            if (!urgent) {
                // Work still queued behind this start means every worker is busy: the tail the done line reports starts
                // after the last such start.
                if (Interlocked.Decrement(location: ref QueuedStageCount) > 0) { SdfMeshBakeReport.PoolSaturated(); }
            }

            var held = release;

            release = null;
            held?.Invoke();
            return (urgent || !group.Retired);
        }
        // Runs one step of the stage, its first or one a resume point carried; true once the stage has ended.
        bool Run(Action step) {
            var ended = true;

            try {
                if (started || Start()) {
                    step();
                    ended = !StageJob.Resumed;
                }
            } catch (Exception exception) {
                try {
                    Fail(exception: exception, group: group);
                } catch (Exception failure) {
                    // The stage ends whatever its failure's report meets: the job never faults past its own cleanup.
                    SdfMeshBakeReport.WorkFailed(exception: failure);
                }
            } finally {
                if (ended) {
                    group.EndWork();
                    _ = Interlocked.Decrement(location: ref LiveStageCount);
                }
                // What the stage freed sits in this thread's heap until the thread returns it: a saturated pool never goes
                // idle, so each unit gives its freed pages back as it ends (at most every ThreadReturnInterval).
                HostAccount.ReturnThreadMemory();
                if (ended) { Offer(); }
            }
            return ended;
        }
        // Ends a stage the pool discards before it ran to its end, releasing what it holds: before it started, the room a
        // parked copy reserved and what its urgent work owns (`dropped`), which a started stage's own work let go of.
        void Drop() {
            var held = release;

            release = null;
            try {
                if (!started) {
                    if (!urgent) { _ = Interlocked.Decrement(location: ref QueuedStageCount); }
                    held?.Invoke();
                    dropped?.Invoke();
                }
            } finally {
                group.EndWork();
                _ = Interlocked.Decrement(location: ref LiveStageCount);
            }
        }

        _ = Interlocked.Increment(location: ref LiveStageCount);
        if (!urgent) { _ = Interlocked.Increment(location: ref QueuedStageCount); }
        var stage = new StageJob(bake: this, clock: clock, drop: Drop, group: group, run: Run, size: size, urgent: urgent, work: work);
        // The pool's last-job rule can run a job above its budget. An interactive
        // bake can yield a tier instead, so it owns admission through that decision.
        if (admission.Memory is { } memory) {
            // A rung refused before reserves the peak it was refused from its first stage on (ClaimFloorOf).
            var peak = Math.Max(val1: admission.Peak, val2: ClaimFloorOf(group: group));

            if (LandsAhead && HostAccount.BoundsAuthoring) {
                if (!TryReserveWork(group: group, peak: peak)) {
                    ParkStage(group: group, peak: peak, stage: stage);
                    return;
                }
                admission = default;
            } else {
                admission = new JobAdmission(memory: memory, peak: peak) { KeepsReservation = admission.KeepsReservation };
            }
        }
        SubmitJob(admission: admission, job: stage);
    }
    // A resume point of a stage: runs `next` now, or, when the stage's unit has held its worker for the pool's bound
    // (JobPool.UnitBound) or its job has been cancelled, in a later unit of the same job, queued again at its group's
    // rank, so a frame's or a tick's fork waits for this worker at most until here and a cancelled stage's unit returns
    // here, for the pool to settle it and discard the rest. Called only where the rest of the stage is `next` alone: what
    // its callers do after it (an answer's account of its own time) neither reads nor writes what `next` does. `dropped`
    // releases what `next` holds should the pool discard the job before it runs.
    private static void Resume(Action next, Action? dropped = null) {
        if (!StageJob.Defer(dropped: dropped, next: next)) { next(); }
    }
    // Runs resumable work (IResumableWork: a contour's extraction, a merge, a level's collapse, a decode, a lattice's
    // surface rows) from a stage, as far as the stage's unit's bound allows (StageJob.Budget), and its rest from a resume
    // point in later units of the same job, each queued again at its group's rank; then `then`, in the unit that finished
    // it. The work's own resume points are where a frame's or a tick's fork waits for this worker at most. A stage whose
    // job has been cancelled runs none of the work: its rest is carried, which the pool discards as it settles the job
    // (`dropped`), so a settlement waits for a cancelled stage at most until its unit's next such call or its bound.
    // Called only where the rest of the stage is the work and `then` alone, as at Resume. `dropped` releases what the
    // work holds should the pool discard the job before it ends. A thread that runs no stage runs the work to its end at
    // once.
    private static void Advance(IResumableWork work, Action then, Action? dropped = null) {
        var current = ((work is Refusable refusable) ? refusable.Work : work);

        StageJob.Advancing(work: current);
        if (StageJob.Cancelled || !work.Advance(budget: StageJob.Budget)) {
            if (!StageJob.Cancelled && ((current switch {
                SdfContourExtraction extraction => extraction.Geometry?.Pending,
                SdfLatticeSteps listing => listing.Geometry?.Pending,
                _ => null,
            }) is { } packet)) {
                StageJob.WaitForGeometry(park: (bake, group, clock) => bake.ParkGeometry(group: group, packet: packet,
                    next: () => Advance(dropped: dropped, then: then, work: work), dropped: dropped, clock: clock));
                return;
            }
            if ((work is SdfMeshLibrary.Load { Contended: true } load) &&
                StageJob.WaitForRead(load: load, next: () => Advance(dropped: dropped, then: then, work: work), dropped: dropped)) { return; }
            if (StageJob.Carry(dropped: dropped, next: () => Advance(dropped: dropped, then: then, work: work))) { return; }
            while (!work.Advance(budget: WorkBudget.Unbounded)) { }
        }
        StageJob.Continuing(then: then);
        Resume(dropped: dropped, next: then);
    }

    // Resumable work whose argument and operation exceptions are the bake's refusals (a contour or a material cut the
    // shape refuses), as the one-shot call's catch took them: the work ends at one, keeping its message, which the stage
    // reports; any other exception fails the stage.
    private sealed class Refusable(IResumableWork work) : IResumableWork {
        // Why the work was refused, or null.
        public string? Refusal { get; private set; }
        // The work it runs, which an over-bound unit is named by.
        public IResumableWork Work => work;

        public bool Advance(WorkBudget budget) {
            try {
                return work.Advance(budget: budget);
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                Refusal = exception.Message;
                return true;
            }
        }
    }

    /// <summary>Submits one of the bake's jobs to its owner on the pool: an answer's readback
    /// (<see cref="SdfMeshBakeGpuWork"/>) or a group's stage. A bake retired, or a pool disposed, discards it instead
    /// (<see cref="BakeJob.Discard"/>), as the pool's settlement does a job submitted while it settles.</summary>
    /// <param name="job">The job.</param>
    internal void SubmitJob(BakeJob job) => SubmitJob(admission: default, job: job);

    private void SubmitJob(BakeJob job, JobAdmission admission, bool judge = false, BakeJob? after = null) {
        if (!TryOpenJobs(judge: judge, owner: out var owner, pool: out var pool, results: out var results)) {
            job.Discard();
            return;
        }
        try {
            if ((after is not null) && (after.Status != JobStatus.Idle)) {
                pool.Submit(admission: admission, after: [after], channel: results, job: job, owner: owner);
            } else {
                pool.Submit(admission: admission, channel: results, job: job, owner: owner);
            }
        } catch (ObjectDisposedException) {
            // The bake retired between the open and the submission.
            job.Discard();
        }
    }
    // The pool, the owner a job is submitted under and the bake's channel, made at first use; false once the bake has
    // retired or the pool is disposed.
    private bool TryOpenJobs(bool judge, out JobPool pool, out JobOwner owner, out JobChannel<BakeJob> results) {
        pool = Jobs;
        owner = null!;
        results = null!;
        if (Volatile.Read(location: ref m_jobsClosed) != 0) { return false; }
        try {
            var opening = pool;

            if (!OpenOnce(made: out results, slot: ref m_jobResults, make: () => opening.CreateChannel<BakeJob>(capacity: JobResultCapacity, discard: static job => job.Discard(), name: ("mesh bake: " + Residency)))) { return false; }
            return (judge
                ? OpenOnce(made: out owner, slot: ref m_judgeOwner, make: () => opening.CreateOwner(jobClass: JobClass.Bake, name: ("mesh floor judge: " + Residency), urgency: JobUrgency.Backlog))
                : OpenOnce(made: out owner, slot: ref m_jobOwner, make: () => opening.CreateOwner(comparer: JobOrder.Instance, jobClass: JobClass.Bake, name: ("mesh bake: " + Residency), peers: BakePeers)));
        } catch (ObjectDisposedException) {
            _ = Interlocked.Exchange(location1: ref m_jobsClosed, value: 1);
            return false;
        }
    }
    // The owner or channel a slot holds, made by the first thread that finds it empty and published by one interlocked
    // exchange (a thread that loses the race lets its own go); false once the bake's jobs are closed, which a thread that
    // published after CloseJobs emptied the slots finds as it looks again, taking back and letting go of what it made.
    private bool OpenOnce<T>(ref T? slot, Func<T> make, out T made) where T : class, IDisposable {
        made = null!;
        if (Volatile.Read(location: ref slot) is not { } held) {
            var fresh = make();

            held = (Interlocked.CompareExchange(comparand: null, location1: ref slot, value: fresh) ?? fresh);
            if (!ReferenceEquals(objA: held, objB: fresh)) { fresh.Dispose(); }
        }
        if (Volatile.Read(location: ref m_jobsClosed) != 0) {
            if (ReferenceEquals(objA: Interlocked.CompareExchange(comparand: held, location1: ref slot, value: null), objB: held)) { held.Dispose(); }
            return false;
        }
        made = held;
        return true;
    }
    // Closes the bake's jobs as it retires: each owner cancels every job not yet run to its end (the pool discards each
    // with its cleanup, BakeJob.Discard; one whose unit runs ends with that unit) and refuses new ones, and the channel
    // lets go of what it holds. On the retiring thread, outside the gate.
    private void CloseJobs() {
        _ = Interlocked.Exchange(location1: ref m_jobsClosed, value: 1);
        DropGeometry();
        Interlocked.Exchange(location1: ref m_jobOwner, value: null)?.Dispose();
        Interlocked.Exchange(location1: ref m_judgeOwner, value: null)?.Dispose();
        Interlocked.Exchange(location1: ref m_jobResults, value: null)?.Dispose();
    }
    // Reorders the bake's queued stages by their groups' ranks once a measure has moved them (Prioritize).
    private void RerankJobs() => Volatile.Read(location: ref m_jobOwner)?.Rerank();
    // Takes what the bake's jobs settled into its channel since the frame before, at the frame's preparation: a floor
    // judgement that refused its floor declines it as the frames see it (TraceVerdict.Declined), and a job whose unit
    // threw is reported and its cleanup run (BakeJob.Discard; nothing for a job that ran to its end). Answers whether a
    // verdict changed the display or trace choice for a floor. Under the gate, on the frame's thread.
    private bool DrainJobs() {
        if (Volatile.Read(location: ref m_jobResults) is not { } results) { return false; }

        var thread = Environment.CurrentManagedThreadId;

        if ((m_drainThread != 0) && (m_drainThread != thread)) { return false; }
        m_drainThread = thread;

        var changed = false;

        while (results.TryRead(result: out var result)) {
            if (result.Fault is { } fault) {
                SdfMeshBakeReport.WorkFailed(exception: fault.SourceException);
            } else if ((result.Job is FloorJudgement { Verdict: var verdict }) && (verdict.State is TraceVerdict.Admitted or TraceVerdict.Refused)) {
                verdict.Declined = (verdict.State == TraceVerdict.Refused);
                if (verdict.TraceOnly) {
                    verdict.Accepted = !verdict.Declined;
                    m_floorRevision++;
                } else if (verdict.Covers) {
                    verdict.Drawable = true;
                } else {
                    // The comparison product is already drawn. It becomes the
                    // coarsest permitted draw until the shape changes.
                    verdict.DisplayLimit = verdict.FinerTier;
                    Interlocked.Increment(location: ref m_promotedFloors);
                }
                changed = true;
            }
            result.Job.Discard();
        }
        return changed;
    }
    // Describes the bake's jobs on the pool for its work line (DescribeWork): the stages queued every bake's, this bake's
    // jobs unsettled, the units they ran and those past the pool's bound with the longest, and the pool's background work.
    private string DescribeJobs() {
        var owner = Volatile.Read(location: ref m_jobOwner);
        var reading = Jobs.ReadScheduler();

        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"pool=[queued:{QueuedStages()},unsettled:{(owner?.Unsettled ?? 0)},units:{(owner?.Units ?? 0L)},over-bound:{(owner?.UnitsOverBound ?? 0L)},longest:{(owner?.LongestUnit ?? TimeSpan.Zero).TotalMilliseconds:0.0}ms,background:{reading.BackgroundRunning}/{reading.Workers}]");
    }

    /// <summary>
    /// One job of a bake on the engine's job pool (<see cref="SdfMeshPathBake"/>): a readback, an answer, a stage or a floor
    /// judgement, run one bounded unit at a time at <see cref="JobClass.Bake"/>. Every job settles into its bake's channel,
    /// which the frame drains where it prepares; a job the pool discards before it ran to its end (the bake retired, the
    /// host settling the pool, a unit that threw) releases what it holds once (<see cref="Discard"/>), on the thread that
    /// settles or reads it, never beside its own unit. It only schedules: the work it runs is its bake's callbacks.
    /// </summary>
    [CodeIdentityBoundary]
    internal abstract class BakeJob : BackgroundJob {
        // Whether the job ran to its end or was discarded: the one claim of its cleanup.
        private int m_ended;

        // The clock its units' stages read their spans on (SdfMeshBakeReport.StageClock), so a stage a resume point carries
        // across units, and so across workers, is accounted as its units' own work.
        private protected readonly SdfMeshBakeReport.StageClock m_clock;

        // The geometry service can answer immediately. Expose its packet only once this unit has
        // stopped writing the clock its continuation inherits, so the GPU wait charges no CPU time.
        private protected Action? AfterClock;

        private protected BakeJob(Kind kind, SdfMeshBakeReport.StageClock? clock = null) =>
            (JobKind, m_clock) = (kind, (clock ?? new()));

        /// <summary>The kinds of the bake's jobs, in the order its owner runs them (<see cref="JobOrder"/>).</summary>
        internal enum Kind : byte {
            /// <summary>A completed batch's readback, which frees a GPU slot as it runs.</summary>
            Readback,
            /// <summary>An answer, or other urgent work a group in flight waits on.</summary>
            Answer,
            /// <summary>A group's stage, by its group's rank.</summary>
            Stage,
            /// <summary>A floor judgement, under its own owner.</summary>
            Judge,
        }

        /// <summary>Gets the job's kind.</summary>
        internal Kind JobKind { get; }
        /// <summary>Gets the rank of the group a stage serves (<see cref="RankOf"/>), read live; zero for other kinds.</summary>
        internal virtual bool Minimum => false;
        internal virtual float Rank => 0f;
        /// <summary>Gets the rank on the display of the group a stage serves (<see cref="DisplayRankOf"/>), read live; zero
        /// for other kinds.</summary>
        internal virtual float DisplayRank => 0f;
        /// <summary>Gets a stage's size among stages of equal rank (a mesh piece's triangles); zero for other kinds.</summary>
        internal virtual int Size => 0;

        /// <inheritdoc/>
        protected sealed override JobStep RunUnit(JobUnit unit) {
            var step = JobStep.Done;
            var outer = m_clock.Begin();

            try {
                step = Run(unit: unit);
                if (step == JobStep.Done) { Volatile.Write(location: ref m_ended, value: 1); }
            } finally {
                m_clock.End(outer: outer);
                var after = AfterClock;

                AfterClock = null;
                after?.Invoke();
                BakeProgress.Advance();
            }
            return step;
        }
        /// <summary>Runs one unit of the job.</summary>
        /// <param name="unit">The unit's context.</param>
        /// <returns><see cref="JobStep.Done"/> once the job has ended and released what it holds.</returns>
        protected abstract JobStep Run(JobUnit unit);
        /// <summary>Releases what a job discarded before its end holds.</summary>
        protected abstract void Drop();

        /// <summary>Ends a job that will not run to its end: releases what it holds, once; nothing for a job that ran to its
        /// end.</summary>
        internal void Discard() {
            if (Interlocked.Exchange(location1: ref m_ended, value: 1) != 0) { return; }
            try {
                Drop();
            } catch (Exception exception) {
                SdfMeshBakeReport.WorkFailed(exception: exception);
            }
        }
    }

    // One group stage or answer on the pool (EnqueueStage): its first step and, from a resume point (Resume), each later
    // step a unit of its own, run through its bake's callback; and the bake's release should the pool discard it.
    [CodeIdentityBoundary]
    private sealed class StageJob : BakeJob {
        // The stage the calling worker runs, which a resume point carries the rest of its work in.
        [ThreadStatic] private static StageJob? Running;

        // A unit's length past which the pool counts it over its bound (JobPool.UnitBound and its grace).
        private static readonly long StageTicks = ((long)((System.Diagnostics.Stopwatch.Frequency * (JobPool.UnitBoundMilliseconds - JobPool.UnitGraceMilliseconds)) / 1000.0));
        private static readonly long OverBoundTicks = ((long)((System.Diagnostics.Stopwatch.Frequency * (JobPool.UnitBoundMilliseconds + JobPool.UnitGraceMilliseconds)) / 1000.0));

        // A step's name, the method that does its work (a closure's names its enclosing method), held once a method.
        private static string StepName(Action step) =>
            StepNames.GetValue(key: step.Method, derive: static method => $"{(method.DeclaringType?.DeclaringType?.Name ?? method.DeclaringType?.Name)}.{method.Name}");

        private static readonly CodeDerivedTable<System.Reflection.MethodInfo, string> StepNames = new();

        // A unit runs as segments: its step, then each resumable work it advances (Advance) and the continuation that runs
        // once one ends. The running segment, its start and its work; and the longest segment the unit has closed, which an
        // over-bound unit is counted under, a work's with the phase of its longest stretch where it names its phases.
        [ThreadStatic] private static string? SegmentName;
        [ThreadStatic] private static long SegmentStart;
        [ThreadStatic] private static IResumableWork? SegmentWork;
        [ThreadStatic] private static string? LongestSegment;
        [ThreadStatic] private static long LongestSegmentTicks;

        // Begins the unit's first segment, its step.
        private static void BeginSegments(Action step, long started) {
            (SegmentName, SegmentStart, SegmentWork) = (StepName(step: step), started, null);
            (LongestSegment, LongestSegmentTicks) = (null, -1L);
        }
        // Closes the running segment at `now` and begins the next.
        private static void NextSegment(string name, IResumableWork? work) {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();

            CloseSegment(now: now);
            (SegmentName, SegmentStart, SegmentWork) = (name, now, work);
        }
        private static void CloseSegment(long now) {
            if ((SegmentName is not { } name) || ((now - SegmentStart) <= LongestSegmentTicks)) { return; }
            LongestSegmentTicks = (now - SegmentStart);
            LongestSegment = ((SegmentWork is IResumableWorkPhases { LongestPhase: { } phase }) ? $"{name}/{phase}" : name);
        }

        // Notes the resumable work the calling worker's stage advances, by its type.
        public static void Advancing(IResumableWork work) {
            if (Running is null) { return; }
            NextSegment(name: WorkNames.GetValue(key: work.GetType(), derive: static type => ((type.DeclaringType is { } outer) ? $"{outer.Name}.{type.Name}" : type.Name)), work: work);
        }
        // Notes the continuation that runs once a resumable work has ended.
        public static void Continuing(Action then) {
            if (Running is null) { return; }
            NextSegment(name: StepName(step: then), work: null);
        }

        // The name an over-bound unit is counted under: its longest segment.
        private static string OverBoundName() {
            CloseSegment(now: System.Diagnostics.Stopwatch.GetTimestamp());
            return (LongestSegment ?? "unnamed");
        }

        private static readonly CodeDerivedTable<Type, string> WorkNames = new();

        private readonly SdfMeshPathBake m_bake;
        private readonly Group m_group;
        private readonly int m_size;
        private readonly Func<Action, bool> m_run;
        private readonly Action m_drop;

        // The step the next unit runs and what it holds; the step a resume point of the running unit carried, and what
        // that holds; and the running unit's bound.
        private Action? m_step;
        private Action? m_stepDropped;
        private Action? m_resumed;
        private Action? m_resumedDropped;
        private WorkBudget m_budget;

        public StageJob(SdfMeshPathBake bake, Group group, bool urgent, int size, Action work, Func<Action, bool> run, Action drop, SdfMeshBakeReport.StageClock? clock) : base(kind: (urgent ? BakeJob.Kind.Answer : BakeJob.Kind.Stage), clock: clock) {
            m_bake = bake;
            m_group = group;
            m_size = size;
            m_run = run;
            m_drop = drop;
            m_step = work;
        }

        internal override bool Minimum => ((m_group.InView || m_group.ProductMinimum) && NeedsCoverage(group: m_group));
        internal override float Rank => RankOf(group: m_group);
        internal override float DisplayRank => DisplayRankOf(group: m_group, weight: m_bake.Weight);
        internal override int Size => m_size;

        // Whether a resume point of the stage the calling worker runs carried the rest of its work to a later unit.
        public static bool Resumed => (Running?.m_resumed is not null);
        // The bound of the unit the calling worker runs for its stage, which resumable work it calls reads
        // (IResumableWork); unbounded on a thread that runs no stage, where such work runs to its end.
        public static WorkBudget Budget => ((Running is { } stage) ? stage.m_budget : WorkBudget.Unbounded);
        // Whether the stage the calling worker runs has been cancelled: its rest is carried rather than run, and the pool
        // discards it as it settles the job (Advance, Defer).
        public static bool Cancelled => (Running?.CancellationRequested ?? false);

        // Carries `next` to a later unit of the stage the calling worker runs, once that unit has held its worker for the
        // pool's bound or its job has been cancelled; false, carrying nothing, when the unit has time left or the calling
        // thread runs no stage.
        public static bool Defer(Action next, Action? dropped) => ((Running is { } stage) && (stage.m_budget.Spent || stage.CancellationRequested) && Carry(dropped: dropped, next: next));
        // Carry the group's lifetime and accounting across a geometry dispatch.
        public static void WaitForGeometry(Action<SdfMeshPathBake, Group, SdfMeshBakeReport.StageClock> park) {
            var stage = (Running ?? throw new InvalidOperationException(message: "A geometry dispatch requires a running bake stage."));

            stage.m_group.HoldWork();
            stage.AfterClock = () => park(stage.m_bake, stage.m_group, stage.m_clock);
        }
        // A contended load gives its slot back. The current reader owns
        // exactly one wake-up for it, registered under the turn lock.
        public static bool WaitForRead(SdfMeshLibrary.Load load, Action next, Action? dropped) {
            if ((Running is not { } stage) || !stage.m_group.QueueWork()) { return false; }
            if (load.Park(available: () => stage.m_bake.EnqueueStage(stage.m_group, next, urgent: true, dropped: dropped))) { return true; }
            stage.m_group.EndWork();
            return false;
        }
        // Carry the remaining resumable work to a later unit of this stage.
        public static bool Carry(Action next, Action? dropped) {
            if ((Running is not { } stage) || (stage.m_resumed is not null)) { return false; }
            stage.m_resumed = next;
            stage.m_resumedDropped = dropped;
            return true;
        }

        protected override JobStep Run(JobUnit unit) {
            var step = m_step!;
            var outer = Running;
            bool ended;

            m_step = null;
            m_stepDropped = null;
            // A budget is checked after a stride. Leave the cost of the final stride and the handback inside the
            // pool's bound. The pool still accounts for the complete unit, including the continuation and cleanup.
            m_budget = WorkBudget.After(started: unit.Started, ticks: StageTicks);
            Running = this;
            BeginSegments(started: unit.Started, step: step);
            try {
                ended = m_run(arg: step);
            } finally {
                Running = outer;
                // A unit past the bound and its grace is counted under its longest segment (the bake report's
                // over-bound-steps), so the work that holds a worker too long is named.
                var ticks = (System.Diagnostics.Stopwatch.GetTimestamp() - unit.Started);

                if (ticks > OverBoundTicks) { m_bake.m_accounts.UnitOverBound(step: OverBoundName(), ticks: ticks); }
                (SegmentName, SegmentWork, LongestSegment) = (null, null, null);
            }

            var (resumed, resumedDropped) = (m_resumed, m_resumedDropped);

            (m_resumed, m_resumedDropped) = (null, null);
            if (!ended && (resumed is not null)) {
                (m_step, m_stepDropped) = (resumed, resumedDropped);
                return JobStep.Continue;
            }
            // A step that threw after its resume point carried the rest gives back what that rest held.
            resumedDropped?.Invoke();
            return JobStep.Done;
        }
        protected override void Drop() {
            var dropped = m_stepDropped;

            (m_step, m_stepDropped) = (null, null);
            try {
                dropped?.Invoke();
            } finally {
                m_drop();
            }
        }
    }
    // The order the bake's owner runs its jobs in, read live under the pool's gate: readbacks first (each frees a GPU
    // slot), then answers and the other urgent work, in the order they came, then the stages by their group's rank
    // (RankOf: in view first, then by priority) and, among equal ranks, the largest first (a mesh piece's triangles,
    // LandPieces); ties go by submission. A group's rank is read as the frame's measure last left it, and a measure that
    // moves the ranks reorders the queue (RerankJobs). Cheap, and throws nothing.
    [CodeIdentityBoundary]
    private sealed class JobOrder : IComparer<BackgroundJob> {
        public static JobOrder Instance { get; } = new();

        public int Compare(BackgroundJob? x, BackgroundJob? y) {
            if ((x is not BakeJob left) || (y is not BakeJob right)) { return 0; }

            var kind = ((int)left.JobKind).CompareTo(value: ((int)right.JobKind));

            if ((kind != 0) || (left.JobKind != BakeJob.Kind.Stage)) { return kind; }
            var minimum = right.Minimum.CompareTo(value: left.Minimum);

            if (minimum != 0) { return minimum; }

            var rank = right.Rank.CompareTo(value: left.Rank);

            return ((rank != 0) ? rank : right.Size.CompareTo(value: left.Size));
        }
    }

    // Every bake's owner in the process ranks its next job against the others' (JobPeers), so the residencies' bakes are
    // one queue to the player: a residency's owner orders its own jobs (JobOrder), and the pool takes, of the bakes' next
    // jobs, the first by the order the player sees them in (DisplayOrder). The peers hold no pool's state, so one serves
    // every pool a bake runs on. A cold bake's stages are the class's backlog (JobUrgency.Backlog): the work a visible
    // frame waits on (a composition's build, the query field, a region's packs, a restore, a pipeline build) runs ahead
    // of them in its share, never behind their queue.
    private static readonly JobPeers BakePeers = new(name: "mesh bakes", order: DisplayOrder.Instance, urgency: JobUrgency.Backlog);

    // A stage's rank on the display (DisplayOrder): a group in view in a residency the display shows (its weight past
    // SdfGpuWorkBudget.LeastWeight, which a residency no view shows is held at) ahead of every other, each side by its
    // priority times its residency's weight, the pixels a metre of it covers on the display rather than in its own views.
    // A residency shown whole (weight one) ranks its groups as RankOf does.
    private static float DisplayRankOf(Group group, double weight) {
        var priority = (group.Priority * ((float)weight));

        return ((group.InView && (weight > SdfGpuWorkBudget.LeastWeight)) ? priority : (-1f / (1f + priority)));
    }

    // The order the bakes' next jobs run in against one another's, read live under the pool's gate: readbacks first, then
    // answers and the other urgent work, both in the order they came (the GPU's budget already weighed the residencies'
    // takes by their weights), then the stages by their rank on the display (DisplayRankOf) and, among equal ranks, the
    // largest first; ties go by submission. So the first visible group of any residency bakes before the groups no view
    // shows. Cheap, and throws nothing.
    [CodeIdentityBoundary]
    private sealed class DisplayOrder : IComparer<BackgroundJob> {
        public static DisplayOrder Instance { get; } = new();

        public int Compare(BackgroundJob? x, BackgroundJob? y) {
            if ((x is not BakeJob left) || (y is not BakeJob right)) { return 0; }

            var kind = ((int)left.JobKind).CompareTo(value: ((int)right.JobKind));

            if ((kind != 0) || (left.JobKind != BakeJob.Kind.Stage)) { return kind; }
            var minimum = right.Minimum.CompareTo(value: left.Minimum);

            if (minimum != 0) { return minimum; }

            var rank = right.DisplayRank.CompareTo(value: left.DisplayRank);

            return ((rank != 0) ? rank : right.Size.CompareTo(value: left.Size));
        }
    }
    // A count that advances each time a pool worker finishes a unit of any bake's job, and its waiters (Progress,
    // WaitForProgress): an offline caller's wait for the work its next take depends on. A System.Threading.Lock has no
    // Monitor.Wait, so the count has its own monitor.
    [CodeIdentityBoundary]
    private static class BakeProgress {
        private static readonly object Gate = new();

        private static long Count;

        public static long Read() {
            lock (Gate) { return Count; }
        }
        public static void Advance() {
            lock (Gate) {
                Count++;
                Monitor.PulseAll(obj: Gate);
            }
        }
        // A slice deadline through the door: the caller reads the count again and waits again.
        public static bool WaitSince(long since, TimeSpan timeout) {
            lock (Gate) {
                if (Count != since) { return true; }

                return ((Puck.Abstractions.Waiting.HostWaits.OnCondition(deadline: Puck.Abstractions.Waiting.WaitDeadline.In(budget: timeout), monitor: Gate, reason: in ProgressReason) == Puck.Abstractions.Waiting.WaitOutcome.Completed) && (Count != since));
            }
        }

        private static readonly Puck.Abstractions.Waiting.WaitReason ProgressReason = new(Subsystem: "sdf", WaitsFor: "a pool worker to finish a unit of a bake's job");
    }
}
