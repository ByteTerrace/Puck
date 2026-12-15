using System.Diagnostics;
using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;
using Puck.Maths;

namespace Puck.SdfVm;

// The trace coordinator: the volume's one run of probe work at a time, the budgeted background run (Work stages) or a
// lighting-converged frame's drain (Drain stages), as an explicit resumable state machine. Every local the run keeps
// between two points of its work is a field here, and every point where it used to block on the device (a selection's,
// a placement trace's or a relight's answer, a publish step's run) or on the caches' upkeep is a stage it parks at: it
// begins the call, records the stage, and returns, holding no thread, until the answer wakes it.
//
// Who runs it (m_traceHolder): a pool worker as a Lighting job of the volume's owner (TraceJob, ranked in the volume's
// order), one bounded unit at a time (JobPool.UnitBound), forking its parallel parts at Lighting; or a lighting-converged
// frame on its own thread, at Frame, which takes the run over where no worker holds it (TryTakeTrace) and drives it up to
// its convergence's deadline and its pump allowance (DriveTrace) rather than waiting on it. One thread runs it at a time:
// the holder moves only by CompareExchange, a job that finds the run held by another runs nothing, and a parked run is
// resumed by exactly one side, the answer's wake (WakeTrace) or a frame's takeover.
//
// Invariant: the run makes the same calls, in the same order, and reads the same answers whoever runs it and wherever it
// parks. Each stage is the code the blocking worker ran between two of its waits, with its locals in fields, and a wait
// that resumes reads the window of the probe service from the part it stopped at (SdfMeshProbeGpuWork.TryFinish), so for
// a given input and order of device answers the volume lands the same light.
public sealed partial class SdfMeshIrradiance {
    // The run's holders other than a queued job (m_traceHolder).
    private static readonly object TraceRunning = new();
    private static readonly object TraceDriven = new();
    private static readonly object TraceParked = new();
    private static readonly object TraceInterrupted = new();
    // A wake can precede settlement of the very job that parked. The wake publishes
    // TraceReady and the side to see both it and the available job submits the next unit.
    private static readonly object TraceReady = new();
    private TraceJob? m_traceSpare;
    // A pool unit's bound in Stopwatch ticks.
    private static readonly long UnitTicks = (long)(JobPool.UnitBound.TotalSeconds * Stopwatch.Frequency);
    // The probes a fork of a batch's relights (Process) or of a placement's CPU traces runs between two looks at the
    // unit's bound: the probes are independent, so how they are cut changes nothing they make.
    private const int ProcessRun = 512;
    private const int PlaceRun = 32;

    // Who holds the run: null while none stands; the TraceJob queued to run its next unit; TraceInterrupted after the
    // pool cancelled it; TraceRunning while a pool worker runs a unit; TraceDriven while a thread runs it
    // inline (a lighting-converged frame's, a disposal's); TraceParked while it waits for m_traceAwaited;
    // TraceReady until its job can be queued. Only CompareExchange moves it out of a waiting state or a job,
    // and only the holding thread moves it out of TraceRunning or
    // TraceDriven, under the gate where it ends the run (EndTrace), so a staging that reads it under the gate reads whether
    // a run stands.
    private object? m_traceHolder;
    // What a parked run waits for, and whether that is a device answer (not the caches' upkeep). The run's to write.
    private Task? m_traceAwaited;
    private bool m_traceOnDevice;
    // Set as the volume is disposed: the run lets go of what it holds at its next look, without waiting (AbandonTrace).
    private volatile bool m_traceCancelled;
    // The pool and owner a run's units are submitted under, fixed as it starts (StartTrace); the fault the last run ended
    // with, which the next staging contains (ContainFault); and the completion a disposal waits on, made only when one asks
    // while a run stands. Under the gate, but for the pool and owner, which a waker reads once the holder publishes them.
    private JobPool? m_tracePool;
    private JobOwner? m_traceOwner;
    private Exception? m_traceFault;
    private TaskCompletionSource? m_traceGone;

    // Where the run stands, and the failure its unwind carries. The run's alone.
    private TraceStage m_traceStage;
    private Exception? m_traceError;
    private UnwindStage m_unwindStage;
    // The snapshot the run works under, holding a claim on its scene (TakeSnapshot) until it is let go (ReleaseTraceSnapshot).
    private Snapshot m_traceSnapshot;
    private bool m_traceHasSnapshot;
    // Whether the run is inside a listing's or a pass's batches, which owe FinishAhead before it leaves them; whether it
    // lands its waiting batches because a scene waits to install (LandForInstall); and the upkeep a drain that stopped for
    // room waits out (AwaitRoom).
    private bool m_finishOwed;
    private bool m_landingForInstall;
    private Task? m_roomWait;
    // The background run's batch in progress: whether it traces, its size and where it starts, when it began, and whether
    // the run leaves once its batches have landed (WorkFinish).
    private bool m_workTrace;
    private int m_workTake;
    private long m_workBegan;
    private bool m_workLeave;
    // The drain's pass, whether it fills histories and how many fill passes it took, whether its last pass left a history
    // young, the batch it is at, and whether it stopped for a change of what it drew from.
    private int m_drainSweep;
    private bool m_drainFilling;
    private int m_drainFillPasses;
    private bool m_drainYoung;
    private int m_drainAt;
    private bool m_drainStopped;

    // Where the run stands.
    private enum TraceStage {
        // The background run: its loop's head, its listing, the hold after it, its list's next batch, the batch, the
        // cursors after it, and the landing of the listing's batches as it leaves the list.
        WorkBegin,
        WorkListing,
        WorkListed,
        WorkNext,
        WorkBatched,
        WorkFinish,
        // A drain: its snapshot and listing, its room, a pass's head, its next batch, the cursor after it, the landing of
        // the pass's batches, the pass's end, the drain's record, and the wait for the caches' upkeep after a refusal.
        DrainBegin,
        DrainListing,
        DrainListed,
        DrainPass,
        DrainNext,
        DrainBatched,
        DrainFinish,
        DrainPassEnd,
        DrainFinal,
        AwaitRoom,
        // Either run's batch in progress (BatchStage), and the failure path.
        Batch,
        Unwind,
    }
    // Where a failing run's unwind stands: the batch in progress, the batches waiting on the device, the publish steps.
    private enum UnwindStage { Batch, Ahead, Publishing }
    // What a stretch of the run answers its driver.
    private enum TraceStep {
        // The run has ended.
        Ended,
        // The run waits for m_traceAwaited.
        Parked,
        // The slice is spent (or the run's job, or the run, was cancelled): the run goes on from where it stands.
        Spent,
    }

    // One stretch of the run: the fork its parallel parts take and when it ends. A pool unit's ends at the unit's bound or
    // its job's cancellation; a frame's at its convergence's deadline or its pump allowance.
    private readonly struct TraceSlice(ForkTarget fork, long until, BackgroundJob? job) {
        public ForkTarget Fork { get; } = fork;
        public bool Spent => ((Stopwatch.GetTimestamp() >= until) || (job?.CancellationRequested ?? false));
    }
    // A unit of the run on a pool worker, in the volume's order at the trace's rank.
    private sealed class TraceJob(SdfMeshIrradiance volume) : BackgroundJob, ISdfRankedJob {
        public int Rank => TraceRank;

        protected override JobStep RunUnit(JobUnit unit) => volume.RunTraceUnit(job: this, unit: unit);
        protected override void OnSettled() => volume.SettleTraceJob(job: this);
    }

    // The job has no result channel. Its settlement hook may submit it again. A frame
    // can still take over while that hook is outstanding, even after a wake.
    private void QueueReadyTrace() {
        while (ReferenceEquals(Volatile.Read(ref m_traceHolder), TraceReady)) {
            var job = Interlocked.Exchange(ref m_traceSpare, null);
            if (job is null) { return; }
            if (ReferenceEquals(Interlocked.CompareExchange(ref m_traceHolder, job, TraceReady), TraceReady)) {
                SubmitTrace(job);
                return;
            }
            // The frame took over. It may already have handed the run back and found
            // the job missing, so publish the job before checking for work again.
            _ = Interlocked.Exchange(ref m_traceSpare, job);
        }
    }
    private void SettleTraceJob(TraceJob job) {
        // A cancelled submission can still be the holder. Detach it before reuse so a late kick can never
        // mistake a borrowed job's previous settled status for the status of the submission about to start.
        _ = Interlocked.CompareExchange(location1: ref m_traceHolder, value: TraceInterrupted, comparand: job);
        _ = Interlocked.Exchange(ref m_traceSpare, job);
        QueueReadyTrace();
    }

    // Whether a run stands: queued, running, driven or parked. Safe to read from any thread; under the gate it is exact.
    private bool TraceActive => (Volatile.Read(location: ref m_traceHolder) is not null);
    // Whether the run computes on the host: it stands and does not wait for a device answer.
    private bool TraceHostWorking => ((Volatile.Read(location: ref m_traceHolder) is { } holder) && !(ReferenceEquals(objA: holder, objB: TraceParked) && Volatile.Read(location: ref m_traceOnDevice)));
    // The completion of the run that stands, which ends with it (EndTrace), or null where none stands. Under the gate.
    private Task? TraceGoneLocked() => (TraceActive ? (m_traceGone ??= new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously)).Task : null);

    // Starts a run, under the gate: a drain, which the starting frame then drives (DriveTrace), or the background run,
    // queued as a job. The volume's pool and owner are the run's for its life.
    private void StartTrace(bool drain) {
        (m_tracePool, m_traceOwner) = OwnerLocked();
        m_traceStage = (drain ? TraceStage.DrainBegin : TraceStage.WorkBegin);
        m_traceError = null;
        m_finishOwed = false;
        m_landingForInstall = false;
        m_roomWait = null;
        if (drain) {
            Volatile.Write(location: ref m_traceHolder, value: TraceDriven);
            return;
        }

        ResumeOnPool();
    }
    // Submits the job that runs the run's next unit; the holder is that job. A pool that takes no job (it settles, or the
    // volume's owner retired with it) leaves the run interrupted for the next driver: a lighting-converged
    // frame's staging (KickTrace, TryTakeTrace) or the volume's disposal (CancelTrace). Never waits, and takes no lock but
    // the pool's, so any thread may call it.
    private void SubmitTrace(TraceJob job) {
        try {
            m_tracePool!.Submit(channel: null, job: job, owner: m_traceOwner!);
        } catch (ObjectDisposedException) {
            SettleTraceJob(job: job);
        }
    }
    // One unit of the run on a pool worker, at Lighting.
    private JobStep RunTraceUnit(TraceJob job, JobUnit unit) {
        // A job the run left behind (a frame took the run over, or a later job holds it) runs nothing.
        if (!ReferenceEquals(objA: Interlocked.CompareExchange(location1: ref m_traceHolder, value: TraceRunning, comparand: job), objB: job)) { return JobStep.Done; }

        var slice = new TraceSlice(fork: ForkAt(jobClass: JobClass.Lighting), job: job, until: unit.Started.AddSaturating(right: UnitTicks));

        while (true) {
            var step = Advance(slice: in slice);

            if (step == TraceStep.Ended) {
                EndTrace();
                return JobStep.Done;
            }
            if (m_traceCancelled) {
                AbandonTrace();
                EndTrace();
                return JobStep.Done;
            }
            if (step == TraceStep.Spent) {
                // Queued again at its rank; a job the pool cancelled leaves the run with it for the next driver.
                Volatile.Write(location: ref m_traceHolder, value: job);
                return JobStep.Continue;
            }
            if (!Park(holder: TraceRunning)) { return JobStep.Done; }
            if (slice.Spent) {
                Volatile.Write(location: ref m_traceHolder, value: job);
                return JobStep.Continue;
            }
        }
    }
    // Parks the run on m_traceAwaited: no one holds it until the awaited task's completion wakes it (WakeTrace), unless it
    // completed as the run parked, when the caller, which held the run as `holder`, keeps it and goes on (true). Exactly one
    // of the two sides resumes it.
    private bool Park(object holder) {
        _ = Interlocked.Exchange(location1: ref m_traceHolder, value: TraceParked);
        return ((Volatile.Read(location: ref m_traceAwaited) is { IsCompleted: true }) &&
            ReferenceEquals(objA: Interlocked.CompareExchange(location1: ref m_traceHolder, value: holder, comparand: TraceParked), objB: TraceParked));
    }
    /// <summary>Wakes the volume's trace run where it is parked on a task that has completed: a device answer of one of its
    /// calls, which the probe service's answer path reports (the frame thread's pump, a cancellation, the service's
    /// teardown), or the caches' upkeep's end. The run's next unit is submitted to the pool. Lock-free but for the pool's
    /// own gate, and never runs the run, so any thread, holding any lock, may call it.</summary>
    internal void WakeTrace() {
        if (!ReferenceEquals(objA: Volatile.Read(location: ref m_traceHolder), objB: TraceParked) || (Volatile.Read(location: ref m_traceAwaited) is not { IsCompleted: true })) { return; }

        TryResumeTrace(expected: TraceParked);
    }
    private void TryResumeTrace(object expected) {
        if (ReferenceEquals(Interlocked.CompareExchange(ref m_traceHolder, TraceReady, expected), expected)) {
            QueueReadyTrace();
        }
    }
    // Resumes a run nothing else will: one parked on a task that completed with no wake reaching it, or one left with a job
    // the pool cancelled (KickTrace's two cases). A staging's safety net, outside the gate.
    private void KickTrace() {
        var holder = Volatile.Read(location: ref m_traceHolder);

        if (ReferenceEquals(objA: holder, objB: TraceParked)) {
            WakeTrace();
            return;
        }
        if (ReferenceEquals(objA: holder, objB: TraceInterrupted) && !m_traceCancelled) { TryResumeTrace(expected: TraceInterrupted); }
    }
    // Takes the run over for the calling thread, which then drives it (DriveTrace): a parked run, or one whose job no worker
    // has taken, which is cancelled (a worker that takes it meanwhile finds the run held and runs nothing). False while a
    // worker runs one of its units or another thread drives it, and while no run stands.
    private bool TryTakeTrace() {
        while (true) {
            var holder = Volatile.Read(location: ref m_traceHolder);

            if ((holder is null) || ReferenceEquals(objA: holder, objB: TraceRunning) || ReferenceEquals(objA: holder, objB: TraceDriven)) { return false; }
            if (!ReferenceEquals(objA: Interlocked.CompareExchange(location1: ref m_traceHolder, value: TraceDriven, comparand: holder), objB: holder)) { continue; }
            (holder as TraceJob)?.Cancel();
            return true;
        }
    }
    // Drives the run the calling thread holds (TryTakeTrace, or a drain StartTrace began) at `jobClass` until it ends, parks
    // or `until` passes, at least one stage whatever is left. A run the time leaves runnable goes back to the pool, so it
    // goes on between frames until the next frame takes it over. Answers whether the run ended.
    private bool DriveTrace(JobClass jobClass, long until) {
        var slice = new TraceSlice(fork: ForkAt(jobClass: jobClass), job: null, until: until);

        while (true) {
            var step = Advance(slice: in slice);

            if (step == TraceStep.Ended) {
                EndTrace();
                return true;
            }
            if (m_traceCancelled) {
                AbandonTrace();
                EndTrace();
                return true;
            }
            if (step == TraceStep.Spent) {
                ResumeOnPool();
                return false;
            }
            if (!Park(holder: TraceDriven)) { return false; }
            if (slice.Spent) {
                ResumeOnPool();
                return false;
            }
        }
    }
    // Hands a run the calling thread drives to the pool, where it goes on as a Lighting job.
    private void ResumeOnPool() {
        _ = Interlocked.Exchange(ref m_traceHolder, TraceReady);
        QueueReadyTrace();
    }
    // How long a lighting-converged frame drives the run on its own thread: to its convergence's deadline and, on the host
    // loop's pump, no further than the iteration's allowance has left, so a frame whose work outlasts it answers waiting and
    // the run goes on on the pool until the next frame takes it over.
    private static long InlineUntil(WaitDeadline deadline) {
        var until = deadline.Timestamp;

        if (HostWaits.PumpAllowance is { } allowance) { until = Math.Min(val1: until, val2: Stopwatch.GetTimestamp().AddSaturating(right: WaitDeadline.TicksOf(budget: allowance))); }
        return until;
    }
    // Ends the run as its volume is disposed, mid-wait included: a run no worker holds is taken over and let go of here, at
    // once; one a worker runs lets go of itself as its unit returns, which the slice's look at the cancellation brings
    // about within one stage. Outside the gate.
    private void CancelTrace() {
        m_traceCancelled = true;
        if (!TryTakeTrace()) { return; }
        AbandonTrace();
        EndTrace();
    }
    // Ends the run on the thread that holds it: the failure it carries is the next staging's to contain, a disposal waiting
    // for it is released, and the next staging may start another.
    private void EndTrace() {
        TaskCompletionSource? gone;

        lock (m_gate) {
            if (m_traceError is { } error) { m_traceFault = error; }
            m_traceError = null;
            Volatile.Write(location: ref m_traceHolder, value: null);
            gone = m_traceGone;
            m_traceGone = null;
        }
        _ = gone?.TrySetResult();
    }
    // Marks the run as waiting for `task`.
    private void AwaitTrace(Task task, bool device) {
        Volatile.Write(location: ref m_traceOnDevice, value: device);
        Volatile.Write(location: ref m_traceAwaited, value: task);
    }
    // Whether a call of the probe service has finished (SdfMeshProbeGpuWork.TryFinish); while it has not, the run waits for
    // the part the service stopped at.
    private bool TryCall(SdfMeshProbeGpuWork service, SdfMeshProbeGpuWork.Call call) {
        if (service.TryFinish(call: call)) { return true; }
        AwaitTrace(device: true, task: service.Awaited!);
        return false;
    }

    // Runs the run from where it stands, a stage at a time, until it ends, parks or the slice is spent: always at least one
    // stage, so a driver with no time left still moves it. A stage that throws begins the unwind, the run's failure path,
    // which finishes what is in flight before the run ends with the failure; an unwind that throws lets go of the rest
    // without waiting.
    private TraceStep Advance(in TraceSlice slice) {
        while (true) {
            if (m_traceCancelled) { return TraceStep.Spent; }

            TraceStep? step;

            try {
                step = Step(slice: in slice);
            } catch (Exception exception) when (m_traceStage != TraceStage.Unwind) {
                BeginUnwind(error: exception);
                step = null;
            } catch (Exception exception) {
                m_traceError ??= exception;
                AbandonTrace();
                return TraceStep.Ended;
            }
            if (step is { } stop) { return stop; }
            if (slice.Spent) { return TraceStep.Spent; }
        }
    }
    // Runs the stage the run stands at: null where it moved on, else what its driver is answered.
    private TraceStep? Step(in TraceSlice slice) => m_traceStage switch {
        TraceStage.WorkBegin => WorkBegin(),
        TraceStage.WorkListing => Listing(next: TraceStage.WorkListed, slice: in slice),
        TraceStage.WorkListed => WorkListed(),
        TraceStage.WorkNext => WorkNext(),
        TraceStage.WorkBatched => WorkBatched(),
        TraceStage.WorkFinish => WorkFinish(),
        TraceStage.DrainBegin => DrainBegin(),
        TraceStage.DrainListing => Listing(next: TraceStage.DrainListed, slice: in slice),
        TraceStage.DrainListed => DrainListed(),
        TraceStage.DrainPass => DrainPass(),
        TraceStage.DrainNext => DrainNext(),
        TraceStage.DrainBatched => DrainBatched(),
        TraceStage.DrainFinish => DrainFinish(),
        TraceStage.DrainPassEnd => DrainPassEnd(),
        TraceStage.DrainFinal => DrainFinal(),
        TraceStage.AwaitRoom => AwaitRoom(),
        TraceStage.Batch => BatchStep(slice: in slice),
        _ => Unwind(),
    };

    // Takes the snapshot the run works under (TakeSnapshot); false where the volume has nothing to trace or its words do
    // not stand.
    private bool TakeTraceSnapshot() {
        if (TakeSnapshot() is not { } snapshot) { return false; }
        m_traceSnapshot = snapshot;
        m_traceHasSnapshot = true;
        return true;
    }
    // Lets go of the snapshot's claim on its scene.
    private void ReleaseTraceSnapshot() {
        if (!m_traceHasSnapshot) { return; }
        m_traceHasSnapshot = false;
        m_traceSnapshot.Scene.Dispose();
        m_traceSnapshot = default;
    }
    // Lists from where the listing stands (ListStep) and, once every cell is listed, ends it and goes on to `next`.
    private TraceStep? Listing(TraceStage next, in TraceSlice slice) {
        if (!ListStep(slice: in slice)) { return TraceStep.Spent; }
        m_listStale = ListEnd();
        m_traceStage = next;
        return null;
    }

    // The background run. Stable lighting takes whole-window bounce sweeps; changing lighting interleaves coarse phases,
    // with overdue probes forced. Its list holds trace demand, then the relights in order of overdue, lighting stale,
    // relative age, view/change weight and spatial bands, each probe reading the volume about its hits as it stands. The
    // run shares its time evenly between the traces and the relights that are overdue or lighting-stale (WorkNext), so a
    // lighting change is relit while a window's first fill still traces, and takes the other relights once the traces are
    // done; another sweep starts while any probe of it moved past the convergence bound or was relit under a lighting
    // since replaced, so a change anywhere in what a probe reads wakes it through the next sweep, and the iteration stops
    // only when a whole sweep under unchanged inputs moved nothing (or after MaxSweeps). The run works through its list a
    // batch at a time while the frames' budget grants it, taking the latest lighting for each batch, and lists again once
    // the lighting changes; it ends once the budget is spent (a probe whose trace the budget cannot fund waits for the next
    // grant), when a lighting-converged frame asks it to yield, or once nothing is left to do.
    private TraceStep? WorkBegin() {
        lock (m_gate) {
            if (m_yield) { return TraceStep.Ended; }
            m_drainFill = false;
        }
        if (!TakeTraceSnapshot()) { return TraceStep.Ended; }

        ref readonly var snapshot = ref m_traceSnapshot;

        // A list the budget interrupted resumes where it stopped while its geometry, windows, sweep and lighting
        // stand: listing and ordering a window's probes is itself work a frame's grant should not repeat, but a list
        // made under replaced lighting holds none of the probes it left stale.
        if (!m_listed || m_listReaders != snapshot.Readers || (m_listGeometry != snapshot.Geometry) || (m_listWindow != snapshot.WindowVersion) || (m_listLayout != snapshot.Layout) ||
            (m_listSweep != snapshot.Sweep) || (m_listLighting != snapshot.Lighting.Version) || (m_listPublication != snapshot.Publication) ||
            m_listAgeTarget != snapshot.AgeTarget) {
            ListBegin(all: false);
            m_traceStage = TraceStage.WorkListing;
            return null;
        }
        // The list's relights go to the device several batches ahead of their landing (Batch), and every one waiting
        // lands before the run lists again or leaves (WorkFinish).
        m_finishOwed = true;
        m_traceStage = TraceStage.WorkNext;
        return null;
    }
    // The hold after a background listing: a listing no longer standing lists again; an empty one ends a sweep, or the
    // run; any other is taken as the run's list.
    private TraceStep? WorkListed() {
        ref readonly var snapshot = ref m_traceSnapshot;
        var candidates = m_candidates;
        var stale = m_listStale;
        TraceStep? ends = null;
        var again = false;

        lock (m_gate) {
            if (!Stands(snapshot: in snapshot) || snapshot.Readers != m_readerDemand || snapshot.AgeTarget != m_budget.Age ||
                snapshot.Sweep != m_sweep || snapshot.Publication != m_publication) {
                again = true;
            } else {
                m_nextLightCheck = m_listingLightCheck;
                if (candidates.Count == 0) {
                    m_readersFilled = true;
                    m_listed = false;
                    NoteSeenRelights(cursor: 0, end: 0);
                    // A fill's relights refine corrections the bounce already converged under; they never start a sweep,
                    // which would owe every probe a relight.
                    if (m_fillList) { m_sweepMoved = false; }
                    if (!m_fillList && (stale || m_sweepMoved || (snapshot.Lighting.Version != m_lightingVersion))) {
                        // A partial interleaved sweep cannot certify bounce convergence or spend a full-sweep limit.
                        if (m_interleaving || (m_sweepsSince < MaxSweeps)) {
                            m_sweep++;
                            if (!m_interleaving) { m_sweepsSince++; }
                            m_sweepMoved = false;
                            again = true;
                        } else if (!m_unconvergedReported) {
                            m_unconvergedReported = true;
                            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] unconverged sweeps={m_sweepsSince}: the bounce still moved past its bound; the volume stops until its inputs change"));
                        }
                    }
                    if (!again) {
                        m_owed = false;
                        m_traceOwed = false;
                        if (m_fillList) { m_historyOwed = false; }
                        ClearDebt(in snapshot);
                        PayGeometry(serial: snapshot.GeometryEvent);
                        Report(snapshot: in snapshot);
                        ends = TraceStep.Ended;
                    }
                } else {
                    // A check (ClassifyHits) may still turn into a trace (BeginSelectBatch): a listing that holds one pays its
                    // geometry only once a later listing finds nothing owed.
                    m_listChecks = candidates.Exists(match: static candidate => candidate.ValidateHits);
                    if (!candidates[0].Trace && !m_listChecks) {
                        m_traceOwed = false;
                        // Every cell a reader can read holds a probe traced against this geometry (a listing puts traces
                        // first), so what stays unwritten no reader reads. A lighting that moves never lets a listing come
                        // up empty, so this, not the empty listing alone, is what clears the unwritten term under motion.
                        m_readersFilled = true;
                        PayGeometry(serial: snapshot.GeometryEvent);
                    }
                }
            }
        }
        if (again || (ends is not null)) {
            ReleaseTraceSnapshot();
            m_traceStage = TraceStage.WorkBegin;
            return ends;
        }
        m_refusedRows = 0L;
        m_listed = true;
        m_listPublication = snapshot.Publication;
        m_listReaders = snapshot.Readers;
        m_listGeometry = snapshot.Geometry;
        m_listWindow = snapshot.WindowVersion;
        m_listLayout = snapshot.Layout;
        m_listSweep = snapshot.Sweep;
        m_listLighting = snapshot.Lighting.Version;
        m_listAgeTarget = snapshot.AgeTarget;
        m_listTraces = 0;
        while ((m_listTraces < candidates.Count) && candidates[m_listTraces].Trace) { m_listTraces++; }
        m_listUrgent = m_listTraces;
        while ((m_listUrgent < candidates.Count) && (candidates[m_listUrgent].Seen || candidates[m_listUrgent].ValidateHits || candidates[m_listUrgent].Overdue || candidates[m_listUrgent].Stale)) { m_listUrgent++; }

        var seen = m_listTraces;

        while ((seen < candidates.Count) && candidates[seen].Seen) { seen++; }
        m_listTraceCursor = 0;
        m_listRelightCursor = m_listTraces;
        NoteSeenRelights(cursor: m_listRelightCursor, end: seen);
        m_listTraceTicks = 0L;
        m_listRelightTicks = 0L;
        ListDebt(candidates: candidates, traces: m_listTraces, snapshot: in snapshot);
        m_finishOwed = true;
        m_traceStage = TraceStage.WorkNext;
        return null;
    }
    // The head of the background run's list: the next batch while the frames' budget grants it, or the run leaves the
    // list, to list again (false) or to end (true): it yields, or what is left waits for the next grant.
    private TraceStep? WorkNext() {
        if (!LandForInstall()) { return TraceStep.Parked; }

        ref readonly var snapshot = ref m_traceSnapshot;
        var candidates = m_candidates;
        Lighting lighting;
        int index;
        int take;
        bool trace;

        lock (m_gate) {
            if (m_disposed || snapshot.Readers != m_readerDemand || snapshot.AgeTarget != m_budget.Age ||
                !Stands(snapshot: in snapshot) || snapshot.Publication != m_publication) { return WorkLeaves(leave: false); }
            if (m_yield) {
                m_listed = false;
                NoteSeenRelights(cursor: 0, end: 0);
                return WorkLeaves(leave: true);
            }
            lighting = m_lighting!;

            // A part's whole probes of credit; a part probe waits for the next grant. An arriving volume spends no
            // credit: the per-frame counts bound what a settled volume's upkeep takes from frames, and an arrival's
            // work is metered by the GPU time the frame leaves idle instead (OwesFirstLightOf), as a drain's is by
            // its frame's allowance.
            var traceCredits = (((m_budget.TracePerFrame > 0) && !m_arriving) ? ((long)m_traceCredits) : long.MaxValue);
            var relightCredits = (((m_budget.RelightPerFrame > 0) && !m_arriving) ? ((long)m_relightCredits) : long.MaxValue);
            var traces = ((m_listTraceCursor < m_listTraces) && (traceCredits > 0));
            var relights = ((m_listRelightCursor < candidates.Count) && (relightCredits > 0));

            if (!traces && !relights) {
                // Both parts are done, or what is left waits for the next grant, where the list resumes.
                return WorkLeaves(leave: !((m_listTraceCursor >= m_listTraces) && (m_listRelightCursor >= candidates.Count)));
            }
            // A relight the share does not take yet waits behind the traces: one overdue or lighting-stale takes
            // half the run's time while traces are owed, and any other follows them.
            trace = traces && (!relights || ((m_listRelightCursor >= m_listUrgent) ? true : (m_listTraceTicks <= m_listRelightTicks)));
            if (!trace && (m_listRelightCursor >= m_listUrgent) && (m_listTraceCursor < m_listTraces)) { return WorkLeaves(leave: true); }
            index = (trace ? m_listTraceCursor : m_listRelightCursor);

            var end = (trace ? m_listTraces : candidates.Count);
            var credits = (trace ? traceCredits : relightCredits);

            take = 0;

            var most = ((trace && !m_bakeSettled) ? BatchProbes : DrainBatchProbes);

            while (((index + take) < end) && (take < most) && (take < credits)) { take++; }
            // A trace adds its cell to its level's cache: the batch is begun only once each level has room for the
            // cells it would add, so no trace is spent on a row the cache then refuses. A level without it leaves its
            // demand with the upkeep, and the list resumes here at the next grant.
            if (trace && !RoomFor(candidates: candidates, count: take, first: index)) { return WorkLeaves(leave: true); }
            if (!m_arriving && trace && (m_budget.TracePerFrame > 0)) {
                m_traceCredits -= take;
            } else if (!m_arriving && !trace && (m_budget.RelightPerFrame > 0)) {
                m_relightCredits -= take;
            }
        }
        (m_workTrace, m_workTake, m_workBegan) = (trace, take, Stopwatch.GetTimestamp());
        // A relight batch publishes the relight cursor as it lands (EndBatch), so the views stay owed what has not.
        BeginBatch(after: TraceStage.WorkBatched, ahead: !trace, count: take, first: index, lighting: lighting, pass: -1, seen: !trace);
        return null;
    }
    // Leaves the background run's list: its batches land first (WorkFinish), then it lists again or ends.
    private TraceStep? WorkLeaves(bool leave) {
        m_workLeave = leave;
        m_traceStage = TraceStage.WorkFinish;
        return null;
    }
    // Moves the background run's cursors past the batch that ended.
    private TraceStep? WorkBatched() {
        ref readonly var snapshot = ref m_traceSnapshot;

        if (m_workTrace) {
            m_listTraceCursor += m_workTake;
            m_listTraceTicks += (Stopwatch.GetTimestamp() - m_workBegan);
            // The list's traces have all landed, each accepted (no row of the listing refused), and no check can still
            // become a trace: every geometry event it was listed under is paid, unless a refill is owed (PayGeometry).
            if (m_listTraceCursor >= m_listTraces) {
                lock (m_gate) {
                    if (Stands(snapshot: in snapshot) && snapshot.Readers == m_readerDemand && snapshot.Publication == m_publication &&
                        !m_listChecks && m_refusedRows == 0L) { PayGeometry(serial: snapshot.GeometryEvent); }
                }
            }
        } else {
            m_listRelightCursor += m_workTake;
            m_listRelightTicks += (Stopwatch.GetTimestamp() - m_workBegan);
        }
        PublishDebt();
        m_traceStage = TraceStage.WorkNext;
        return null;
    }
    // Lands every batch the list left waiting and waits out its publish steps (TryFinishAhead), then ends the run or lists
    // again.
    private TraceStep? WorkFinish() {
        if (!TryFinishAhead()) { return TraceStep.Parked; }
        m_finishOwed = false;
        ReleaseTraceSnapshot();
        if (m_workLeave) { return TraceStep.Ended; }
        m_listed = false;
        NoteSeenRelights(cursor: 0, end: 0);
        m_traceStage = TraceStage.WorkBegin;
        return null;
    }

    // A lighting-converged frame's drain: every probe of the windows traced against the current geometry where it is not
    // already, then the whole window relit from no bounce, each later pass relighting every probe from the bounce the one
    // before left, until a whole pass moves no probe past the convergence bound (or MaxSweeps passes), so the light it
    // renders is a function of its scene, lighting and windows alone and never of the bounce earlier frames left in the
    // cache, nor of which thread ran which of its stages. The drain keeps the geometry, lighting, windows, layout and
    // publication it snapshot as it started. When any of them changes it stops at its next batch and records nothing
    // drained, so the next converging frame drains again from the new ones; that drain's first pass relights from no
    // bounce, so nothing this one landed reaches its light.
    //
    // Invariant: a drain certifies its key only once every row every pass listed was accepted and the device shows every
    // generation it accepted. Enforced by counting, not by naming the ways a row can go missing: Accept is the one door a
    // row is accepted through, and every row a batch held that did not pass it is counted (m_refusedRows, NoteRefused),
    // whatever refused it; a pass with one counted stops before it prunes or keys anything. Each pass ends only after
    // its publish steps completed (DrainFinish), and fails where one was lost.
    // A drain that stops for room does not spin: it stops before it relights anything where a level's cache lacks room
    // for the cells the listing adds (RoomFor), the demand it leaves stands until the upkeep has published a table that
    // holds it (ProbeCache), and the drain waits for that upkeep before it ends (AwaitRoom).
    private TraceStep? DrainBegin() {
        if (!TakeTraceSnapshot()) { return TraceStep.Ended; }
        m_listed = false;
        NoteSeenRelights(cursor: 0, end: 0);
        ListBegin(all: true);
        m_traceStage = TraceStage.DrainListing;
        return null;
    }
    // The room the drain's listing needs, then its first pass.
    private TraceStep? DrainListed() {
        bool room;

        lock (m_gate) { room = RoomFor(candidates: m_candidates, count: m_candidates.Count, first: 0); }
        if (!room) {
            m_traceStage = TraceStage.AwaitRoom;
            return null;
        }
        // The probes with no front hit, set aside after the first pass for the fill passes (m_restingCandidates), and
        // whether the last pass left a correction history young.
        m_restingCandidates.Clear();
        (m_drainSweep, m_drainFilling, m_drainFillPasses, m_drainYoung) = (0, false, 0, true);
        m_traceStage = TraceStage.DrainPass;
        return null;
    }
    // The head of a drain's pass: a pass's batches go to the device ahead of their landing (Batch), and every one lands
    // before the pass ends.
    private TraceStep? DrainPass() {
        if (!(m_drainFilling ? (m_drainFillPasses < SdfMeshProbeRelight.HistoryLimit) : (m_drainSweep < MaxSweeps))) {
            m_traceStage = TraceStage.DrainFinal;
            return null;
        }
        m_refusedRows = 0L;
        lock (m_gate) {
            m_sweepMoved = false;
            m_sweepYoung = false;
            m_drainFill = m_drainFilling;
            (m_drainPass, m_drainDone, m_drainTotal) = (m_drainSweep, 0, m_candidates.Count);
        }
        m_drainAt = 0;
        m_finishOwed = true;
        m_traceStage = TraceStage.DrainNext;
        return null;
    }
    // A drain pass's next batch, or its end; a drain whose key no longer stands stops at it.
    private TraceStep? DrainNext() {
        var candidates = m_candidates;

        if (m_drainAt >= candidates.Count) {
            m_drainStopped = false;
            m_traceStage = TraceStage.DrainFinish;
            return null;
        }
        if (!LandForInstall()) { return TraceStep.Parked; }
        lock (m_gate) {
            if (!DrainStands(snapshot: in m_traceSnapshot)) {
                m_drainStopped = true;
                m_traceStage = TraceStage.DrainFinish;
                return null;
            }
            m_drainDone = m_drainAt;
        }
        BeginBatch(after: TraceStage.DrainBatched, ahead: true, count: Math.Min(val1: DrainBatchProbes, val2: (candidates.Count - m_drainAt)), first: m_drainAt, lighting: m_traceSnapshot.Lighting, pass: m_drainSweep, seen: false);
        return null;
    }
    private TraceStep? DrainBatched() {
        m_drainAt += DrainBatchProbes;
        m_traceStage = TraceStage.DrainNext;
        return null;
    }
    // Lands the pass's batches and waits out its publish steps (TryFinishAhead); a drain that stopped then ends.
    private TraceStep? DrainFinish() {
        if (!TryFinishAhead()) { return TraceStep.Parked; }
        m_finishOwed = false;
        if (m_drainStopped) {
            ReleaseTraceSnapshot();
            return TraceStep.Ended;
        }
        m_traceStage = TraceStage.DrainPassEnd;
        return null;
    }
    // A drain pass's end: what it certifies, and whether another pass follows.
    private TraceStep? DrainPassEnd() {
        ref readonly var snapshot = ref m_traceSnapshot;
        var candidates = m_candidates;
        var resting = m_restingCandidates;

        // A pass that accepted fewer rows than it listed certifies nothing: the drain stops before it prunes or keys
        // anything, waits for the upkeep where a cache refused a row for room, and the volume stays owed, so the next
        // drain lists every cell again and a cold drain lights what a warm one would.
        if (m_refusedRows != 0L) {
            m_traceStage = TraceStage.AwaitRoom;
            return null;
        }
        // A probe with no front hit reads no neighbour, so its first pass already computed its bounce: the bounce passes
        // skip it, and the fill passes take it with the rest (resting) where its history is young. An invalid probe
        // takes no relight.
        if (m_drainSweep == 0) {
            var hold = m_blocks.Enter();

            try {
                var kept = 0;

                for (var index = 0; (index < candidates.Count); index++) {
                    var candidate = (candidates[index] with { Trace = false });

                    if (!m_levels[candidate.Level].Cache.TryGetValue(candidate.Cell, out var probe, hold: in hold)) { continue; }
                    if (probe.ReceivesSurface) {
                        candidates[kept++] = candidate;
                    } else if (Young(probe: in probe)) {
                        resting.Add(item: candidate);
                    }
                }
                candidates.RemoveRange(index: kept, count: (candidates.Count - kept));
            } finally {
                hold.Dispose();
            }
        }

        bool moved;

        lock (m_gate) { (moved, m_drainYoung) = (m_sweepMoved, m_sweepYoung); }
        if (m_drainFilling) { m_drainFillPasses++; }
        // A drained frame's light carries full correction histories: once the bounce has converged without sampling
        // (or reached MaxSweeps, or holds no probe to move), the drain's further passes fill them, the resting probes'
        // included, and a fill pass's corrections never restart the bounce.
        if (m_drainFilling || (candidates.Count == 0) || !(snapshot.Lighting.Feedback && snapshot.Layout.Bounce) || ((m_drainSweep > 0) && !moved) || (m_drainSweep == (MaxSweeps - 1))) {
            if (!m_drainFilling) {
                m_drainYoung |= (resting.Count > 0);
                candidates.AddRange(collection: resting);
                resting.Clear();
                // Back in the drain's one order, which the fill passes' batches read each other by.
                candidates.Sort(comparison: CompareDrainOrder);
            }
            if (!m_drainYoung || (candidates.Count == 0)) {
                m_traceStage = TraceStage.DrainFinal;
                return null;
            }
            m_drainFilling = true;
        }
        m_drainSweep++;
        m_traceStage = TraceStage.DrainPass;
        return null;
    }
    // A drain's record of what it drained, where its key still stands, and its end.
    private TraceStep? DrainFinal() {
        ref readonly var snapshot = ref m_traceSnapshot;

        lock (m_gate) {
            m_sweepMoved = false;
            if (DrainStands(snapshot: in snapshot)) {
                m_drained = DrainKey();
                // The drain lit every probe of the windows and filled every history its passes could: what the last pass
                // left young is all the fill owes, and every cell a reader can read is written.
                m_historyOwed = m_drainYoung;
                m_readersFilled = true;
                m_nextLightCheck = 0;
                m_owed = false;
                m_traceOwed = false;
                BeginDebt();
                ClearDebt(in snapshot);
                PayGeometry(serial: snapshot.GeometryEvent);
                Report(snapshot: in snapshot);
            }
        }
        ReleaseTraceSnapshot();
        return TraceStep.Ended;
    }
    // Starts the caches' upkeep where one owes work and waits it out: a drain that stopped for room ends only once the
    // upkeep has answered the demand it left, so the drain that follows finds the room or a new demand, never the same
    // refusal. The upkeep waits on no run and no device; the drain parks on its end, which wakes it (UpkeepJob), and a fault
    // of it is the upkeep's to report.
    private TraceStep? AwaitRoom() {
        if (m_roomWait is null) {
            Task? upkeep;

            lock (m_gate) {
                OweUpkeep();
                upkeep = (m_upkeepRunning ? m_cacheUpkeep : null);
            }
            m_roomWait = (upkeep ?? Task.CompletedTask);
        }
        if (!m_roomWait.IsCompleted) {
            AwaitTrace(device: false, task: m_roomWait);
            return TraceStep.Parked;
        }
        m_roomWait = null;
        ReleaseTraceSnapshot();
        return TraceStep.Ended;
    }

    // Lands every batch that waits on the device while a scene waits for the run's units to end (m_pendingInstall,
    // EndUnit): the batches waiting hold their units until they land, so without this the scene would wait the whole
    // listing out rather than installing between two batches, where the run's next look finds its list no longer
    // standing and lists again under the new geometry. Whether to land is decided once, as the landing begins, and it
    // goes on to the last batch however it parks. False while it waits on the device.
    private bool LandForInstall() {
        if (!m_landingForInstall) {
            if (m_ahead.Count == 0) { return true; }
            lock (m_gate) { m_landingForInstall = (m_pendingInstall is not null); }
            if (!m_landingForInstall) { return true; }
        }
        if (!TryLandAhead(keep: 0)) { return false; }
        m_landingForInstall = false;
        return true;
    }
    // Lands the oldest batches whose relight is on the device until at most `keep` wait: each, once its relight has
    // answered, lands as a batch that did not wait does. Every batch taken off the queue ends (EndBatch), whatever its
    // landing throws. False while the oldest waits on the device.
    private bool TryLandAhead(int keep) {
        while (m_ahead.Count > keep) {
            var batch = m_ahead.Peek();

            if (!TryCall(call: batch.Call!, service: batch.Service!)) { return false; }
            _ = m_ahead.Dequeue();
            try { LandRelit(batch: batch); } finally {
                EndBatch(batch: batch);
                PublishDebt();
            }
        }
        return true;
    }
    // Lands every batch still waiting as the run leaves a listing or a pass, waits out the publish steps it began, and gives
    // back the GPU answers' arrays its batches' selections, traces, relights and steps reused, so a volume whose lighting
    // has settled holds none. So the run leaves a listing only once the device shows everything it accepted, or the
    // publication that held it has ended. False while it waits on the device; a failure goes to the unwind, which lands
    // and waits out the rest.
    private bool TryFinishAhead() {
        if (!TryLandAhead(keep: 0) || !TryFinishPublishing(faulted: false)) { return false; }
        PublishDebt();
        FreeBatchStorage();
        return true;
    }
    private void FreeBatchStorage() {
        foreach (var batch in m_freeBatches) { batch.Results.Free(); }
        m_gpuAnswer?.Free();
    }
    // Waits out every publish step the run began, oldest first: each ran on the device, or was cancelled with its
    // publication, which throws here unless the run is unwinding from a failure. False while the oldest waits on the
    // device.
    // Invariant: the run leaves a listing with the device showing every generation the volume accepted, or with the
    // publication ended. Once no step is left to wait for, a generation accepted and not shown is one whose step never
    // ran, however that came about, and the publication ends here (EndPublication); only this run accepts, so nothing is
    // in flight to explain the difference.
    private bool TryFinishPublishing(bool faulted) {
        while (m_publishing.TryPeek(out var step)) {
            if (!TryCall(call: step.Call, service: step.Service)) { return false; }
            _ = m_publishing.Dequeue();
            try {
                _ = step.Service.Answered(call: step.Call);
            } catch (Exception) when (faulted) {
            }
        }
        lock (m_gate) {
            if (m_shown != m_generation) {
                Counters.Count(kind: PublicationsLost);
                EndPublication();
            }
        }
        return true;
    }

    // Begins the run's failure path at the stage that threw.
    private void BeginUnwind(Exception error) {
        m_traceError = error;
        m_unwindStage = ((m_batchStage != BatchStage.None) ? UnwindStage.Batch : UnwindStage.Ahead);
        m_traceStage = TraceStage.Unwind;
    }
    // The run's failure path, as the blocking worker's finally blocks ran it: the batch the failure stopped ends once what it
    // began has answered; inside a listing's or a pass's batches, each batch still waiting lands if it can and ends, and
    // each publish step is waited out; the listing's unit and the snapshot go. A cancellation the probe service answered
    // (a part asked under a publication since ended, a client stopped) ends the run with its list to make again, on the
    // device; any other failure ends it faulted, for the next staging to contain.
    private TraceStep? Unwind() {
        switch (m_unwindStage) {
            case UnwindStage.Batch:
                if (!TryEndFailedBatch()) { return TraceStep.Parked; }
                m_unwindStage = UnwindStage.Ahead;
                return null;
            case UnwindStage.Ahead:
                if (m_finishOwed) {
                    while (m_ahead.TryPeek(out var batch)) {
                        if (!TryCall(call: batch.Call!, service: batch.Service!)) { return TraceStep.Parked; }
                        _ = m_ahead.Dequeue();
                        try { LandRelit(batch: batch); } catch (Exception) { } finally { EndBatch(batch: batch); }
                    }
                }
                m_unwindStage = UnwindStage.Publishing;
                return null;
            default:
                if (m_finishOwed) {
                    if (!TryFinishPublishing(faulted: true)) { return TraceStep.Parked; }
                    PublishDebt();
                    FreeBatchStorage();
                    m_finishOwed = false;
                }
                EndListing();
                ReleaseTraceSnapshot();
                m_landingForInstall = false;
                m_roomWait = null;
                if ((m_traceError is OperationCanceledException) && (GpuTrace is not null)) {
                    m_listed = false;
                    m_traceError = null;
                }
                return TraceStep.Ended;
        }
    }
    // Lets go of everything the run holds without waiting for the device, as its volume is disposed (CancelTrace) or as its
    // unwind failed: the batch in progress and those waiting on the device end, the publish steps are forgotten (their
    // publication goes with the volume), the listing's unit and hold and the snapshot's scene go, and the answers the parts
    // still in flight write into pass to the probe service, which releases them once none is in flight
    // (SdfMeshProbeGpuWork.Orphan). On the thread that holds the run.
    private void AbandonTrace() {
        if (m_batch is { } current) {
            if (m_batchStage == BatchStage.Place) { PlaceFailed(count: current.Count); }
            if (m_batchRented is { } rented) {
                current.Hits?.ReleaseHits();
                rented.Dispose();
            }
            if (!m_batchQueued) { EndBatch(batch: current); }
        }
        ResetBatch();
        while (m_ahead.TryDequeue(out var waiting)) { EndBatch(batch: waiting); }
        m_publishing.Clear();
        EndListing();
        ReleaseTraceSnapshot();
        (m_finishOwed, m_landingForInstall, m_roomWait) = (false, false, null);
        if ((m_gpuAnswer is { } answers) && (GpuTrace is { } service)) {
            m_gpuAnswer = null;
            service.Orphan(answers: answers);
        }
        PublishDebt();
    }
}
