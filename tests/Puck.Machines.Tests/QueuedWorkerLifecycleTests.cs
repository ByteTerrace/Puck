using Puck.Abstractions.Machines;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Machines.Tests;

/// <summary>Exercises the one queued-worker lifecycle through both of its hosts — the single-machine
/// <see cref="QueuedMachineWorker"/> and the N-member <see cref="LinkedMachineGroup"/> — under a concurrent producer,
/// so the stop ordering (close, wake every backpressured producer, append an ordered marker, join) and the fault
/// propagation are proven on the shape each host actually runs, not on the primitive alone.</summary>
public sealed class QueuedWorkerLifecycleTests {
    private const int DrainCount = 64;
    private const int PendingWindow = 4;
    private const int SegmentCount = 512;

    [Fact]
    public void AFullQueueAndAnOrderedDrainResumeWithoutReacceptingTheSegment() {
        using var release = new ManualResetEventSlim();
        using var worker = new QueuedMachineWorker(width: 1, height: 1, maximumPendingSteps: 1, workerName: "sliced-machine-test");
        var core = new CountingCore { FirstStepRelease = release };
        worker.Load(core: core);
        var generation = 0UL;
        try {
            Assert.Equal(QueuedMachineSubmission.PendingDrain, worker.StepSegment(1, default, true, ref generation, default));
            var issued = generation;
            Assert.NotEqual(0UL, issued);
            Assert.Equal(QueuedMachineSubmission.PendingDrain, worker.StepSegment(1, default, true, ref generation, default));
            Assert.Equal(issued, generation);
            var next = 0UL;
            Assert.Equal(QueuedMachineSubmission.PendingCapacity, worker.StepSegment(1, default, false, ref next, default));
            Assert.Equal(0UL, next);
            Assert.Equal(1L, worker.PendingSteps);
            Assert.Equal(0L, worker.CompletedSteps);
        } finally {
            release.Set();
        }
        Assert.Equal(QueuedMachineSubmission.Accepted, worker.StepSegment(1, default, true, ref generation, WaitDeadline.In(TimeSpan.FromSeconds(10))));
        Assert.Equal(0UL, generation);
        Assert.Equal(1L, worker.CompletedSteps);
        Assert.Equal(0L, worker.PendingSteps);
        Assert.Equal(1L, core.RunCycleCalls);

        void Drain() {
            if (!worker.Step(1, default)) { throw new InvalidOperationException("The warmed step was rejected."); }
        }
        Drain();
        Assert.Equal(0L, AllocationWindow.Least(Drain));
    }

    [Fact]
    public void GroupFaultReleasesTheDrainAndReportsTheFault() {
        var firstCore = new CountingCore();
        var secondCore = new CountingCore();

        using var firstHost = new TestHost(core: firstCore);
        using var secondHost = new TestHost(core: secondCore);
        using var link = new LinkedMachineGroup(
            createCore: lent => new CountingGroupCore(lent: lent) { ThrowOnRunCycles = true },
            machines: [firstHost, secondHost],
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-link-fault-test",
            workers: [firstHost.Worker, secondHost.Worker]
        );

        var fault = Assert.Throws<InvalidOperationException>(testCode: () => link.Step(
            deltaTicks: 1UL,
            inputs: [default, default]
        ));

        Assert.Contains(
            actualString: fault.Message,
            expectedSubstring: "link thread faulted"
        );
        Assert.NotNull(@object: link.QueueFault);
        Assert.Equal(
            actual: link.Submit(
                deltaTicks: 1UL,
                inputs: [default, default]
            ),
            expected: QueuedMachineSubmission.Rejected
        );
    }
    [Fact]
    public async Task GroupStopCompletesEverySegmentAcceptedWhileAProducerIsSubmitting() {
        var firstCore = new CountingCore();
        var secondCore = new CountingCore();

        using var firstHost = new TestHost(core: firstCore);
        using var secondHost = new TestHost(core: secondCore);

        var link = new LinkedMachineGroup(
            createCore: lent => new CountingGroupCore(lent: lent),
            machines: [firstHost, secondHost],
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-link-load-test",
            workers: [firstHost.Worker, secondHost.Worker]
        );
        var accepted = 0L;
        var producer = RunOnItsOwnThread(body: () => {
            for (var index = 0; (index < SegmentCount); ++index) {
                if (link.Submit(
                    deltaTicks: 1UL,
                    inputs: [default, default]
                ) != QueuedMachineSubmission.Rejected) {
                    _ = Interlocked.Increment(location: ref accepted);
                }
            }
        });

        // The link is live for this whole loop, so every synchronous step is accepted and drained rather than refused.
        for (var index = 0; (index < DrainCount); ++index) {
            link.Step(
                deltaTicks: 1UL,
                inputs: [default, default]
            );
            _ = Interlocked.Increment(location: ref accepted);
        }

        // A lost wake would leave the producer waiting for pending-window capacity forever.
        await producer.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);

        var completed = link.CompletedSteps;

        link.Dispose();

        Assert.Null(@object: link.QueueFault);
        Assert.Equal(
            expected: Interlocked.Read(location: ref accepted),
            actual: completed
        );
        // Every member publishes once per group segment through its own worker, so the members' completed counts track
        // the group's rather than restarting when the cable goes in.
        Assert.Equal(
            expected: completed,
            actual: firstHost.Worker.CompletedSteps
        );
        Assert.Equal(
            expected: completed,
            actual: secondHost.Worker.CompletedSteps
        );
    }
    [Fact]
    public void WorkerFaultReleasesTheDrainAndReportsTheFault() {
        using var core = new CountingCore { ThrowOnRunCycles = true };
        using var worker = new QueuedMachineWorker(
            width: 1,
            height: 1,
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-worker-fault-test"
        );

        worker.Load(core: core);

        var fault = Assert.Throws<InvalidOperationException>(testCode: () => worker.Step(
            deltaTicks: 1UL,
            input: default
        ));

        Assert.Contains(
            actualString: fault.Message,
            expectedSubstring: "lifecycle-worker-fault-test worker faulted"
        );
        Assert.NotNull(@object: worker.QueueFault);
        // A faulted queue accepts nothing further and never blocks a later producer on work that cannot run.
        Assert.Equal(
            actual: worker.Submit(
                deltaTicks: 1UL,
                input: default
            ),
            expected: QueuedMachineSubmission.Rejected
        );
    }
    [Fact]
    public async Task WorkerStopCompletesEverySegmentAcceptedWhileAProducerIsSubmitting() {
        using var core = new CountingCore();
        var worker = new QueuedMachineWorker(
            width: 1,
            height: 1,
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-worker-load-test"
        );

        worker.Load(core: core);

        var accepted = 0L;
        var producer = RunOnItsOwnThread(body: () => {
            for (var index = 0; (index < SegmentCount); ++index) {
                if (worker.Submit(
                    deltaTicks: 1UL,
                    input: default
                ) != QueuedMachineSubmission.Rejected) {
                    _ = Interlocked.Increment(location: ref accepted);
                }
            }
        });

        // Synchronous drains race the queued producer: each one appends a barrier behind whatever the producer has
        // already accepted and blocks until the worker has run all of it.
        for (var index = 0; (index < DrainCount); ++index) {
            if (worker.Step(
                deltaTicks: 1UL,
                input: default
            )) {
                _ = Interlocked.Increment(location: ref accepted);
            }
        }

        // A lost wake would leave the producer waiting for pending-window capacity forever.
        await producer.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
        worker.Dispose();

        var submitted = Interlocked.Read(location: ref accepted);

        Assert.Null(@object: worker.QueueFault);
        Assert.Equal(
            expected: submitted,
            actual: worker.CompletedSteps
        );
        Assert.Equal(
            expected: 0L,
            actual: worker.PendingSteps
        );
        // The stop drains rather than discards: every accepted segment reached the core before the join returned.
        Assert.Equal(
            expected: submitted,
            actual: core.RunCycleCalls
        );
        Assert.Equal(
            expected: 1,
            actual: core.DisposeCount
        );
    }
    // The first segment holds the worker mid-step, so nothing the producer submits can complete, and the pending
    // window holds the producer to a handful of acceptances, until the stop has closed the queue. The first
    // rejection proves the close happened while the producer was still submitting; only then is the step released.
    [Fact]
    public async Task WorkerStopUnderLoadRejectsEverySubmissionAfterTheCloseAndCompletesEveryOneBefore() {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim(initialState: false);
        using var core = new CountingCore { FirstStepRelease = release };
        var worker = new QueuedMachineWorker(
            width: 1,
            height: 1,
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-worker-stop-test"
        );

        worker.Load(core: core);

        var accepted = 0L;
        var acceptedAfterRejection = 0L;
        var firstRejection = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var rejected = 0L;
        var producer = RunOnItsOwnThread(body: () => {
            for (var index = 0; (index < SegmentCount); ++index) {
                if (worker.Submit(
                    deltaTicks: 1UL,
                    input: default
                ) == QueuedMachineSubmission.Rejected) {
                    ++rejected;
                    _ = firstRejection.TrySetResult();
                } else {
                    ++accepted;

                    if (rejected != 0L) {
                        ++acceptedAfterRejection;
                    }
                }
            }
        });
        Task stop;

        try {
            await core.FirstStepEntered.Task.WaitAsync(cancellationToken: cancellationToken);
            stop = RunOnItsOwnThread(body: worker.Dispose);
            // A producer that finishes without a rejection has been accepted past the close; the assertions say so.
            _ = await Task.WhenAny(
                task1: firstRejection.Task,
                task2: producer
            ).WaitAsync(cancellationToken: cancellationToken);
        } finally {
            release.Set();
        }

        await Task.WhenAll(tasks: [producer, stop]).WaitAsync(cancellationToken: cancellationToken);

        Assert.Null(@object: worker.QueueFault);
        Assert.Equal(
            actual: acceptedAfterRejection,
            expected: 0L
        );
        Assert.InRange(
            actual: accepted,
            high: PendingWindow,
            low: 1L
        );
        Assert.Equal(
            actual: (accepted + rejected),
            expected: ((long)SegmentCount)
        );
        // The stop drained what it inherited: every accepted segment ran, and the core was disposed once.
        Assert.Equal(
            expected: accepted,
            actual: worker.CompletedSteps
        );
        Assert.Equal(
            expected: accepted,
            actual: core.RunCycleCalls
        );
        Assert.Equal(
            expected: 1,
            actual: core.DisposeCount
        );
    }

    // The worker runs in the machine class, below its waiters. A waiter lends it its own priority for the wait, so where
    // the processors are busy the work the waiter holds still for is not starved, and takes the loan back after: a waiter
    // at the class lends nothing, so the worker runs it at the class again. Linux carries the class in a nice value no
    // loan raises, so the law reads the loan where the priority carries the class.
    [Fact]
    public async Task AWaiterLendsTheWorkerItsPriorityForTheWaitAndTakesItBack() {
        Assert.SkipWhen(condition: OperatingSystem.IsLinux(), reason: "Linux carries a thread's class in its nice value, which a loan leaves as it is.");

        var cancellationToken = TestContext.Current.CancellationToken;
        var machine = HostThreads.PriorityOf(threadClass: HostThreadClass.Machine);
        using var core = new CountingCore();
        using var worker = new QueuedMachineWorker(
            width: 1,
            height: 1,
            maximumPendingSteps: PendingWindow,
            workerName: "lifecycle-priority-loan-test"
        );

        worker.Load(core: core);

        // Each waiter's segment runs at the waiter's priority; a waiter at the class after a higher one finds the loan
        // taken back.
        foreach (var waiter in ((ThreadPriority[])[ThreadPriority.AboveNormal, machine, ThreadPriority.Highest, machine])) {
            await RunOnItsOwnThread(body: () => {
                Thread.CurrentThread.Priority = waiter;

                Assert.True(condition: worker.Step(
                    deltaTicks: 1UL,
                    input: default
                ));
            }).WaitAsync(cancellationToken: cancellationToken);

            Assert.Equal(
                actual: core.RunPriority,
                expected: waiter
            );
        }
    }

    private static Task RunOnItsOwnThread(Action body) =>
        Task.Factory.StartNew(
            action: body,
            cancellationToken: CancellationToken.None,
            creationOptions: TaskCreationOptions.LongRunning,
            scheduler: TaskScheduler.Default
        );

    private sealed class CountingCore : IQueuedMachineCore {
        public string CheckpointIdentity => "test/counting-core";
        public long CycleCount => 0L;
        public MachineCycleRate CycleRate => new(cycles: 1UL);
        public bool CarriesBudgetOvershoot => true;
        public long CyclesPerFrame => 1L;
        public long CyclesToFrameEnd => long.MaxValue;
        public int DisposeCount { get; private set; }

        /// <summary>Gets a signal set once the first segment is running and, when <see cref="FirstStepRelease"/> is
        /// set, holding the worker until it is released.</summary>
        public TaskCompletionSource FirstStepEntered { get; } = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim? FirstStepRelease { get; init; }
        public ReadOnlySpan<uint> Framebuffer => m_framebuffer;
        public long NativeFrameIndex => 0L;
        public long RunCycleCalls => Interlocked.Read(location: ref m_runCycleCalls);
        /// <summary>Gets the priority the latest segment ran at.</summary>
        public ThreadPriority RunPriority => ((ThreadPriority)Volatile.Read(location: ref m_runPriority));
        public bool ThrowOnRunCycles { get; init; }

        private readonly uint[] m_framebuffer = [0U];

        private long m_runCycleCalls;
        private int m_runPriority;

        public void ApplyInput(in MachinePads input) { }
        public int CaptureState(ref byte[] buffer) => 0;
        public void ConfigureAudio(int sampleRate) { }
        public ITimeTravelLookahead<MachinePads> CreateLookahead() => throw new NotSupportedException();
        public void Dispose() => ++DisposeCount;
        public int DrainAudioSamples(Span<short> destination) => 0;
        public void FlushSave(bool force) { }
        public void RestoreState(byte[] buffer, int length) { }
        public void RunCycles(long cycles) {
            if (ThrowOnRunCycles) {
                throw new InvalidOperationException(message: "the core refuses to run");
            }

            Volatile.Write(location: ref m_runPriority, value: ((int)Thread.CurrentThread.Priority));

            if (
                (Interlocked.Increment(location: ref m_runCycleCalls) == 1L) &&
                FirstStepEntered.TrySetResult()
            ) {
                FirstStepRelease?.Wait();
            }
        }
    }
    private sealed class CountingGroupCore : IMachineGroupCore {
        private readonly CountingCore m_first;

        public CountingGroupCore(IReadOnlyList<IQueuedMachineCore> lent) =>
            m_first = ((CountingCore)lent[0]);

        public long CompletedTransfers => 0L;
        public long CycleCount => 0L;
        public MachineCycleRate CycleRate => new(cycles: 1UL);
        public bool CarriesBudgetOvershoot => true;
        public long CyclesPerFrame => 1L;
        public long CyclesToFrameEnd => long.MaxValue;
        public ReadOnlySpan<uint> Framebuffer => m_first.Framebuffer;
        public int MemberCount => 2;
        public long NativeFrameIndex => 0L;
        public bool ThrowOnRunCycles { get; init; }
        public ulong TrafficFingerprint => 0UL;

        public void ApplyInput(in MachinePads input) { }
        public int CaptureState(ref byte[] buffer) => 0;
        public void Dispose() { }
        public void RestoreState(byte[] buffer, int length) { }
        public void RunCycles(long cycles) {
            if (ThrowOnRunCycles) {
                throw new InvalidOperationException(message: "the medium refuses to run");
            }
        }
    }
    // A minimal host so a member is torn down through the same QueuedMachineWorker paths a real host uses; the
    // injected core is fixed at construction and ignores the loaded content bytes.
    private sealed class TestHost : QueuedMachineHost {
        private readonly IQueuedMachineCore m_core;

        public TestHost(IQueuedMachineCore core) : base(
            audioSampleRate: 0,
            height: 1,
            maximumPendingSteps: PendingWindow,
            savePath: null,
            width: 1,
            workerName: "lifecycle-test-host"
        ) {
            m_core = core;

            LoadContent(
                data: [],
                savePath: null
            );
        }

        protected override IQueuedMachineCore CreateCore(byte[] data, string? savePath) => m_core;
    }
}
