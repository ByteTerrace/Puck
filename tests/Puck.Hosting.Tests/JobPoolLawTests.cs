using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Testing;

namespace Puck.Hosting.Tests;

/// <summary>
/// Laws for <see cref="JobPool"/>: a fork runs every partition and rethrows the lowest-numbered failure whatever the
/// worker count and whichever path it takes, a fork nested inside another keeps its own failure, the
/// wake signals idle workers hold never exceed the worker count however many forks have run, and two classes' forks run
/// across the workers side by side.
/// </summary>
public sealed class JobPoolLawTests {
    // Three partitions with their own output cells; the partitions in `failing` throw after writing nothing.
    private sealed class Cells(params int[] failing) : IJobPartitions {
        public readonly int[] Written = new int[3];

        public void Run(int partition) {
            if (failing.Contains(value: partition)) {
                throw new InvalidOperationException(message: $"partition {partition}");
            }
            Written[partition] = (partition + 1);
        }
    }
    private sealed class Partitions(Action<int> run) : IJobPartitions {
        public void Run(int partition) => run(obj: partition);
    }

    [Fact]
    public void SlicedJoinRetainsItsPartitionsUntilTheWorkerCompletes() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        var owner = Environment.CurrentManagedThreadId;
        var runs = new int[2];
        var partitions = new Partitions(run: partition => {
            Interlocked.Increment(location: ref runs[partition]);
            if (Environment.CurrentManagedThreadId == owner) {
                Assert.True(condition: workerEntered.Wait(timeout: TimeSpan.FromSeconds(seconds: 10)));
            } else {
                workerEntered.Set();
                Assert.True(condition: releaseWorker.Wait(timeout: TimeSpan.FromSeconds(seconds: 10)));
            }
        });
        var fork = default(JobPool.ForkOperation);

        try {
            Assert.Equal(expected: WaitOutcome.DeadlinePassed, actual: pool.Fork(body: partitions, deadline: default, fork: ref fork, jobClass: JobClass.Tick, partitions: 2));
            Assert.Equal(expected: WaitOutcome.DeadlinePassed, actual: pool.Fork(body: partitions, deadline: default, fork: ref fork, jobClass: JobClass.Tick, partitions: 2));
            Assert.Equal(actualArray: runs, expectedSpan: [1, 1]);
            Assert.Matches(expectedRegexPattern: "^[01]$", actualString: pool.DescribeHeldPartitions(jobClass: JobClass.Tick));
        } finally {
            releaseWorker.Set();
        }
        Assert.Equal(expected: WaitOutcome.Completed, actual: pool.Fork(jobClass: JobClass.Tick, partitions: 2, body: partitions, fork: ref fork, deadline: WaitDeadline.In(budget: TimeSpan.FromSeconds(seconds: 10))));
        Assert.Equal(actualArray: runs, expectedSpan: [1, 1]);
    }
    [InlineData(1)]
    [InlineData(3)]
    [Theory]
    public void AFailingPartitionStopsNoOtherAtAnyWorkerCount(int threads) {
        using var pool = new JobPool(workers: new JobWorkers(requested: threads));
        var cells = new Cells(failing: 0);

        var thrown = Assert.Throws<InvalidOperationException>(testCode: () => pool.Fork(body: cells, jobClass: JobClass.Tick, partitions: 3));

        Assert.Equal(actual: thrown.Message, expected: "partition 0");
        Assert.Equal(actual: cells.Written, expected: [0, 2, 3]);
    }
    [InlineData(1)]
    [InlineData(3)]
    [Theory]
    public void TheLowestFailingPartitionIsRethrownAtAnyWorkerCount(int threads) {
        using var pool = new JobPool(workers: new JobWorkers(requested: threads));

        for (var round = 0; (round < 200); round++) {
            var cells = new Cells(failing: [2, 0]);
            var thrown = Assert.Throws<InvalidOperationException>(testCode: () => pool.Fork(body: cells, jobClass: JobClass.Tick, partitions: 3));

            Assert.Equal(actual: thrown.Message, expected: "partition 0");
            Assert.Equal(actual: cells.Written, expected: [0, 2, 0]);
        }
    }
    [Fact]
    public void ANestedForkKeepsItsOwnFailure() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 3));
        var nestedRan = new int[2];
        Exception? nested = null;
        var outer = new Partitions(run: partition => {
            switch (partition) {
                case 0:
                    throw new InvalidOperationException(message: "outer 0");
                case 1:
                    // A fork nested in a partition runs across the workers, keeping its own failure apart from the outer fork's.
                    nested = Record.Exception(testCode: () => pool.Fork(jobClass: JobClass.Tick, partitions: 2, body: new Partitions(run: inner => {
                        nestedRan[inner] = 1;
                        if (inner == 1) {
                            throw new InvalidOperationException(message: "nested 1");
                        }
                    })));
                    break;
            }
        });

        var thrown = Assert.Throws<InvalidOperationException>(testCode: () => pool.Fork(body: outer, jobClass: JobClass.Tick, partitions: 3));

        Assert.Equal(actual: thrown.Message, expected: "outer 0");
        Assert.Equal(actual: nested?.Message, expected: "nested 1");
        Assert.Equal(actual: nestedRan, expected: [1, 1]);
    }
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [Theory]
    public void AnOpenedForkRunsEveryPartitionOnceAndItsJoinRethrowsTheLowestFailure(int threads) {
        using var pool = new JobPool(workers: new JobWorkers(requested: threads));

        for (var round = 0; (round < 100); round++) {
            var runs = new int[6];
            var body = new Partitions(run: partition => {
                Interlocked.Increment(location: ref runs[partition]);
                if (partition is 4 or 2) {
                    throw new InvalidOperationException(message: $"partition {partition}");
                }
            });
            var fork = default(JobPool.ForkOperation);
            Exception? thrown = null;

            // A serial pool runs the fork as it opens; otherwise the join takes whatever the workers have not.
            try {
                pool.Open(body: body, fork: ref fork, jobClass: JobClass.Frame, partitions: 6);
                pool.Join(fork: ref fork, deadline: WaitDeadline.In(budget: TimeSpan.FromSeconds(seconds: 10)));
            } catch (InvalidOperationException error) {
                thrown = error;
            }

            Assert.Equal(actual: thrown?.Message, expected: "partition 2");
            Assert.Equal(actual: runs, expected: [1, 1, 1, 1, 1, 1]);
            Assert.Equal(actual: pool.Join(deadline: default, fork: ref fork), expected: WaitOutcome.Completed);
        }
    }
    [Fact]
    public void AForkNestedInAPartitionRunsAcrossTheWorkers() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 4));

        for (var round = 0; (round < 50); round++) {
            using var firstEntered = new ManualResetEventSlim();
            using var secondEntered = new ManualResetEventSlim();
            // Each nested partition waits for the other to start, so the nested fork completes only if two threads run it
            // at once while the outer fork holds its class.
            var nested = new Partitions(run: partition => {
                ((partition == 0) ? firstEntered : secondEntered).Set();
                Assert.True(condition: ((partition == 0) ? secondEntered : firstEntered).Wait(timeout: TimeSpan.FromSeconds(seconds: 10)), userMessage: "the nested fork never had two threads at once");
            });
            var outer = new Partitions(run: partition => {
                if (partition == 1) {
                    pool.Fork(body: nested, jobClass: JobClass.Tick, partitions: 2);
                }
            });

            pool.Fork(body: outer, jobClass: JobClass.Tick, partitions: 2);
        }
    }
    [Fact]
    public void AFrameForkRunsAcrossTheWorkersWhileATickForkIsInFlight() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 3));
        using var tickHeld = new ManualResetEventSlim();
        using var releaseTick = new ManualResetEventSlim();
        using var firstEntered = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        var owner = Environment.CurrentManagedThreadId;
        var workerTicks = 0;
        // Only the first worker to take a tick partition is held, so the tick fork keeps exactly one of the two workers
        // however its partitions fall: an owner slow to take its own leaves both to the workers, which a wake still
        // pending from an earlier fork can have woken together.
        var tick = new Partitions(run: _ => {
            if ((Environment.CurrentManagedThreadId != owner) && (Interlocked.Increment(location: ref workerTicks) == 1)) {
                tickHeld.Set();
                Assert.True(condition: releaseTick.Wait(timeout: TimeSpan.FromSeconds(seconds: 10)));
            }
        });
        // Each frame partition waits for the other to start, so the fork completes only if two threads run it at once.
        var frame = new Partitions(run: partition => {
            ((partition == 0) ? firstEntered : secondEntered).Set();
            Assert.True(condition: ((partition == 0) ? secondEntered : firstEntered).Wait(timeout: TimeSpan.FromSeconds(seconds: 10)));
        });
        var fork = default(JobPool.ForkOperation);

        try {
            while (pool.Fork(body: tick, deadline: default, fork: ref fork, jobClass: JobClass.Tick, partitions: 2) == WaitOutcome.Completed) { }
            Assert.True(condition: tickHeld.Wait(timeout: TimeSpan.FromSeconds(seconds: 10), cancellationToken: TestContext.Current.CancellationToken));
            pool.Fork(body: frame, jobClass: JobClass.Frame, partitions: 2);
        } finally {
            releaseTick.Set();
        }
        Assert.Equal(expected: WaitOutcome.Completed, actual: pool.Fork(jobClass: JobClass.Tick, partitions: 2, body: tick, fork: ref fork, deadline: WaitDeadline.In(budget: TimeSpan.FromSeconds(seconds: 10))));
    }
    [InlineData(JobClass.Frame)]
    [InlineData(JobClass.Tick)]
    [Theory]
    public void TwoForksStartedTogetherFromTwoThreadsBothGetWorkers(JobClass needy) {
        // Four workers. The holding fork keeps one worker until the needy fork completes, and the needy fork completes
        // only once four threads run its partitions at once, so it needs the other three workers woken whatever the
        // holding fork's wake left pending. Both classes take each role, since a worker takes the higher class first. No
        // engine partition waits on another fork; this one does only to hold a worker.
        using var pool = new JobPool(workers: new JobWorkers(requested: 5));
        var holding = ((needy == JobClass.Frame) ? JobClass.Tick : JobClass.Frame);

        for (var round = 0; (round < 50); round++) {
            using var needyDone = new ManualResetEventSlim();
            using var allEntered = new ManualResetEventSlim();
            using var start = new Barrier(participantCount: 2);
            var entered = 0;
            Exception? holdingFailure = null;
            var holdingOwner = -1;
            var holdingWorkers = 0;
            // Only the first worker to take a holding partition is held, so the holding fork keeps exactly one worker
            // however its partitions fall between its owner and the workers.
            var held = new Partitions(run: _ => {
                if ((Environment.CurrentManagedThreadId != Volatile.Read(location: ref holdingOwner)) && (Interlocked.Increment(location: ref holdingWorkers) == 1)) {
                    Assert.True(condition: needyDone.Wait(timeout: TimeSpan.FromSeconds(seconds: 10)));
                }
            });
            var gathered = new Partitions(run: _ => {
                if (Interlocked.Increment(location: ref entered) == 4) {
                    allEntered.Set();
                }
                Assert.True(condition: allEntered.Wait(timeout: TimeSpan.FromSeconds(seconds: 5)), userMessage: "the needy fork never had four threads at once");
            });
            var holdingThread = new Thread(start: () => holdingFailure = Record.Exception(testCode: () => {
                Volatile.Write(location: ref holdingOwner, value: Environment.CurrentManagedThreadId);
                start.SignalAndWait(cancellationToken: TestContext.Current.CancellationToken);
                pool.Fork(body: held, jobClass: holding, partitions: 2);
            }));

            holdingThread.Start();
            try {
                start.SignalAndWait(cancellationToken: TestContext.Current.CancellationToken);
                pool.Fork(body: gathered, jobClass: needy, partitions: 4);
            } finally {
                needyDone.Set();
                holdingThread.Join();
            }
            Assert.Null(@object: holdingFailure);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Wake")]
    private static extern void Wake(JobPool pool, int wanted);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_idleWorkers")]
    private static extern ref int IdleWorkers(JobPool pool);

    // A wake can arrive after the pool is disposed: a fork or a submission that passed its own disposal check, or a
    // channel's reader making room. It signals nothing, and the disposal's own release of the waiting workers counts as
    // their wakes, so no idle worker reads as owed one it never had. The first suite of memory-causes' merge stopped on
    // a wake that released the disposed semaphore.
    [Fact]
    public void AWakeAfterTheDisposalSignalsNothing() {
        var pool = new JobPool(workers: new JobWorkers(requested: 3));

        // Both workers wait idle, so the disposal's release is what wakes them.
        TestLiveness.Until(reason: static () => "the workers never went idle", step: () => (Volatile.Read(location: ref IdleWorkers(pool: pool)) == pool.WorkerThreads));
        Thread.Sleep(millisecondsTimeout: 50);
        pool.Dispose();
        Assert.InRange(actual: pool.PendingWakes, high: pool.WorkerThreads, low: 0);
        Assert.Null(@object: Record.Exception(testCode: () => Wake(pool: pool, wanted: 1)));
    }
    [Fact]
    public void PendingWakesNeverExceedTheWorkerCount() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 3));
        var body = new Partitions(run: static _ => { });

        for (var fork = 0; (fork < 20_000); fork++) {
            pool.Fork(body: body, jobClass: JobClass.Tick, partitions: 2);
            Assert.InRange(actual: pool.PendingWakes, high: 2, low: 0);
        }
    }

    // A resumable job whose every unit runs its whole bound, until it has run its units or is cancelled.
    private sealed class Spinning(int units) : BackgroundJob {
        private int m_units;

        public int Units => Volatile.Read(location: ref m_units);

        protected override JobStep RunUnit(JobUnit unit) {
            while (!unit.Spent) { Thread.SpinWait(iterations: 64); }
            return (((Interlocked.Increment(location: ref m_units) >= units) || CancellationRequested) ? JobStep.Done : JobStep.Continue);
        }
    }
    // A one-unit job that notes how many units the spinning job had run when it ran.
    private sealed class Probe(Spinning spinning) : BackgroundJob {
        public int RanAt { get; private set; } = -1;

        protected override JobStep RunUnit(JobUnit unit) {
            RanAt = spinning.Units;
            return JobStep.Done;
        }
    }
    // A one-unit job that counts the units its kind has run.
    private sealed class Counted(StrongBox<int> runs) : BackgroundJob {
        protected override JobStep RunUnit(JobUnit unit) {
            _ = Interlocked.Increment(location: ref runs.Value);
            return JobStep.Done;
        }
    }

    // A channel no one reads holds its capacity and the results of the jobs that were running as it filled, never every
    // result submitted to it: the pool starts none of its jobs that have not run while it is full. Each read that makes
    // room lets one more start, so reading drains every job.
    [Fact]
    public void AFullChannelNoOneReadsStartsNoMoreOfItsJobs() {
        const int Jobs = 10;
        const int Workers = 2;
        using var pool = new JobPool(workers: new JobWorkers(requested: Workers));
        using var channel = pool.CreateChannel<Counted>(capacity: 1, discard: static _ => { }, name: "law");
        var owner = pool.SharedOwner(jobClass: JobClass.Bake);
        var runs = new StrongBox<int>();

        for (var index = 0; (index < Jobs); index++) {
            pool.Submit(channel: channel, job: new Counted(runs: runs), owner: owner);
        }
        // Quiet: every job that ran has published (one in the channel, the rest parked), and none runs.
        TestLiveness.Until(step: () => {
            var reading = pool.ReadScheduler();
            var ran = Volatile.Read(location: ref runs.Value);

            return ((reading.BackgroundRunning == 0) && ((reading.Queued + ran) == Jobs) && (channel.Parked == (ran - 1)));
        }, reason: () => $"ran {Volatile.Read(location: ref runs.Value)}, parked {channel.Parked}, {pool.ReadScheduler().Queued} queued");
        Assert.InRange(actual: Volatile.Read(location: ref runs.Value), high: (1 + Workers), low: 1);

        var read = 0;

        TestLiveness.Until(step: () => {
            while (channel.TryRead(result: out _)) { read++; }
            return (read == Jobs);
        }, reason: () => $"read {read} of {Jobs}, ran {Volatile.Read(location: ref runs.Value)}, parked {channel.Parked}");
    }

    // A one-unit job whose settlement hook holds until the law releases it, as a result's publication can be slow.
    private sealed class SlowHandoff(ManualResetEventSlim entered, ManualResetEventSlim released) : BackgroundJob {
        protected override JobStep RunUnit(JobUnit unit) => JobStep.Done;
        protected override void OnSettled() {
            entered.Set();
            _ = released.Wait(timeout: TestLiveness.Bound);
        }
    }

    // A settlement is the host's word that nothing a job hands over is still in motion: it waits out the handoff a worker
    // makes outside the pool's gate (the settlement hook, the channel's publication, the memory's release), not only the
    // count of unsettled jobs, which falls before the handoff begins.
    [Fact]
    public void ASettlementWaitsOutTheHandoffOfTheLastJobToSettle() {
        using var entered = new ManualResetEventSlim(initialState: false);
        using var released = new ManualResetEventSlim(initialState: false);
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        var owner = pool.SharedOwner(jobClass: JobClass.Bake);

        try {
            pool.Submit(job: new SlowHandoff(entered: entered, released: released), owner: owner, channel: null);
            Assert.True(condition: entered.Wait(timeout: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken), userMessage: "No worker settled the job.");
            Assert.False(condition: pool.Settle(deadline: WaitDeadline.In(budget: TimeSpan.FromMilliseconds(value: 50))), userMessage: "The settlement returned while the job's handoff was still being made.");
        } finally {
            released.Set();
        }
        Assert.True(condition: pool.Settle(deadline: WaitDeadline.In(budget: TestLiveness.Bound)), userMessage: "The settlement did not end once the handoff had.");
    }
    // An await's continuation that comes after the pool has gone runs as the step's settlement on the thread that
    // completes the awaited task, so the work awaiting it finishes, cancelled or not, rather than failing on the pool's
    // disposed state and never finishing.
    [Fact]
    public async Task AnAwaitThatResumesAfterThePoolIsDisposedStillFinishes() {
        var awaited = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        TaskJob<int> job;

        using (var pool = new JobPool(workers: new JobWorkers(requested: 2))) {
            job = pool.Run(cancellationToken: TestContext.Current.CancellationToken, jobClass: JobClass.Bake, work: async _ => {
                await awaited.Task.OnJobs();
                return 7;
            });
            TestLiveness.Until(step: () => job.IsSettled, reason: () => $"the job's synchronous start stands {job.Status}");
        }
        awaited.SetResult();

        var finished = await Task.WhenAny(task1: job.Outcome, task2: Task.Delay(delay: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(expected: job.Outcome, actual: finished);
        Assert.True(condition: job.Outcome.IsCompleted);
    }
    // Peers whose order names no first among their next jobs (each says it runs before the other, as an order reading
    // moving state can for a moment) still run while another owner of the class keeps offering work: the group competes
    // without its order, rather than wait for the class to run dry.
    [Fact]
    public void PeersWhoseOrderNamesNoFirstStillRunBesideAnotherOwner() {
        const int Units = 400;
        using var pool = new JobPool(workers: new JobWorkers(requested: 1));
        var peers = new JobPeers(name: "inconsistent", order: Comparer<BackgroundJob>.Create(comparison: static (_, _) => -1), urgency: JobUrgency.Awaited);
        using var first = pool.CreateOwner(jobClass: JobClass.Bake, name: "first", peers: peers);
        using var second = pool.CreateOwner(jobClass: JobClass.Bake, name: "second", peers: peers);
        using var backlog = pool.CreateOwner(name: "backlog", jobClass: JobClass.Bake, urgency: JobUrgency.Backlog);
        var spinning = new Spinning(units: Units);

        pool.Submit(job: spinning, owner: backlog, channel: null);
        TestLiveness.Until(step: () => (spinning.Units >= 2), reason: () => $"the backlog job ran {spinning.Units} unit(s)");

        var submittedAt = spinning.Units;
        var left = new Probe(spinning: spinning);
        var right = new Probe(spinning: spinning);

        pool.Submit(job: left, owner: first, channel: null);
        pool.Submit(job: right, owner: second, channel: null);
        TestLiveness.Until(step: () => (left.IsSettled && right.IsSettled), reason: () => $"the peers stand {left.Status} and {right.Status} after {spinning.Units} backlog unit(s)");
        spinning.Cancel();
        Assert.InRange(actual: (Math.Max(val1: left.RanAt, val2: right.RanAt) - submittedAt), high: JobPool.ShareLeadUnits, low: 0);
    }
    // A token cancelled before the job reached its pool fires the job's registration when there is no pool to cancel it
    // through: the thread that takes the work refuses it, and the outcome answers cancelled.
    [Fact]
    public void WorkWhoseTokenWasCancelledBeforeItsSubmissionNeverRuns() {
        using var cancelled = new CancellationTokenSource();
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        var ran = 0;

        cancelled.Cancel();

        var job = pool.Run(cancellationToken: cancelled.Token, jobClass: JobClass.Bake, work: _ => Interlocked.Increment(location: ref ran));

        TestLiveness.Until(step: () => job.Outcome.IsCompleted, reason: () => $"the job stands {job.Status}");
        Assert.True(condition: job.Outcome.IsCanceled, userMessage: $"The outcome is {job.Outcome.Status}.");
        Assert.Equal(expected: 0, actual: Volatile.Read(location: ref ran));
    }
    // One worker, so one unit runs at a time. A backlog owner's job that keeps continuing must leave an awaited owner's
    // job submitted behind it a turn within the share's lead (JobPool.ShareLeadUnits), not hold the class until its last
    // unit: the shares stand on that lead, and one read as zero let the continuing job win every turn.
    [Fact]
    public void AnAwaitedJobRunsWithinTheShareLeadOfABacklogJobThatKeepsContinuing() {
        const int Units = 400;
        using var pool = new JobPool(workers: new JobWorkers(requested: 1));
        using var backlog = pool.CreateOwner(name: "backlog", jobClass: JobClass.Bake, urgency: JobUrgency.Backlog);
        using var awaited = pool.CreateOwner(name: "awaited", jobClass: JobClass.Bake, urgency: JobUrgency.Awaited);
        var spinning = new Spinning(units: Units);

        pool.Submit(job: spinning, owner: backlog, channel: null);
        TestLiveness.Until(step: () => (spinning.Units >= 2), reason: () => $"the backlog job ran {spinning.Units} unit(s)");

        var submittedAt = spinning.Units;
        var probe = new Probe(spinning: spinning);

        pool.Submit(job: probe, owner: awaited, channel: null);
        TestLiveness.Until(step: () => probe.IsSettled, reason: () => $"the awaited job stands {probe.Status} after {spinning.Units} backlog unit(s)");
        spinning.Cancel();
        Assert.InRange(actual: (probe.RanAt - submittedAt), high: JobPool.ShareLeadUnits, low: 0);
    }
}
