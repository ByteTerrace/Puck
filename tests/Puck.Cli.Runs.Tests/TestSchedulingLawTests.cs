using Puck.Cli.Test;
using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>Covers how <c>puck test</c>'s one scheduler starts and unwinds the World work of every kind of proof: the
/// World processes and GPU slots it holds at once never exceed the run's capacity, exclusive work runs alone, and work of
/// one phase never overlaps an earlier phase's. Every blocking piece here waits on the run's own cancellation token rather
/// than on time, so each unwinding law is ordered by signals alone.</summary>
public sealed class TestSchedulingLawTests {
    private static TestWork Leg(Action run, int processes = 1, bool gpu = false, bool exclusive = false, int index = 0, int phase = 0) => new() {
        Exclusive = exclusive,
        Gpu = gpu,
        Name = index.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
        Phase = phase,
        Processes = processes,
        Run = run,
    };
    private static TestWork Leg(int index, int processes = 1, bool gpu = false, bool exclusive = false, int phase = 0) => Leg(
        exclusive: exclusive,
        gpu: gpu,
        index: index,
        phase: phase,
        processes: processes,
        run: static () => { }
    );

    [Fact]
    public void ALegThatThrowsCancelsTheRunningLegsAndRethrowsOnlyOnceTheyHaveEnded() {
        using var cancellation = new CancellationTokenSource();
        using var running = new ManualResetEventSlim();
        var waiterSawCancellation = false;
        var waiterEnded = false;
        var laterStarted = false;
        var completed = 0;
        var work = new[] {
            Leg(run: () => {
                running.Set();
                cancellation.Token.WaitHandle.WaitOne();
                Thread.Sleep(millisecondsTimeout: 150);
                waiterSawCancellation = cancellation.IsCancellationRequested;
                waiterEnded = true;

                throw new OperationCanceledException(token: cancellation.Token);
            }),
            Leg(run: () => {
                running.Wait();

                throw new InvalidOperationException(message: "leg failed");
            }),
            Leg(run: () => {
                laterStarted = true;
            }),
        };

        var thrown = Assert.Throws<InvalidOperationException>(testCode: () => TestScheduler.Run(
            cancellation: cancellation,
            completed: (_, _) => completed++,
            capacity: new TestCapacity(GpuLegs: 1, Processes: 2),
            work: work
        ));

        Assert.Equal(
            expected: "leg failed",
            actual: thrown.Message
        );
        Assert.True(condition: waiterSawCancellation);
        Assert.True(condition: waiterEnded);
        Assert.False(condition: laterStarted);
        Assert.Equal(
            actual: completed,
            expected: 0
        );
    }
    [Fact]
    public void ACancelledRunStartsNothingFurtherAndReportsNothingAfterTheCancellation() {
        using var cancellation = new CancellationTokenSource();
        using var running = new ManualResetEventSlim();
        var laterStarted = false;
        var completed = 0;
        var work = new[] {
            Leg(run: () => {
                running.Set();
                cancellation.Token.WaitHandle.WaitOne();

                throw new OperationCanceledException(token: cancellation.Token);
            }),
            Leg(run: () => {
                running.Wait();
                cancellation.Cancel();
            }),
            Leg(run: () => {
                laterStarted = true;
            }),
        };

        TestScheduler.Run(
            cancellation: cancellation,
            completed: (_, _) => completed++,
            capacity: new TestCapacity(GpuLegs: 1, Processes: 2),
            work: work
        );

        Assert.False(condition: laterStarted);
        Assert.Equal(
            actual: completed,
            expected: 0
        );
    }
    [Fact]
    public void ACompletedCallbackThatThrowsStillWaitsForTheRunningLegs() {
        using var cancellation = new CancellationTokenSource();
        using var firstDone = new ManualResetEventSlim();
        var waiterEnded = false;
        var work = new[] {
            Leg(run: () => {
                firstDone.Wait();
                cancellation.Token.WaitHandle.WaitOne();
                Thread.Sleep(millisecondsTimeout: 150);
                waiterEnded = true;

                throw new OperationCanceledException(token: cancellation.Token);
            }),
            Leg(run: () => {
                firstDone.Set();
            }),
        };

        var thrown = Assert.Throws<InvalidOperationException>(testCode: () => TestScheduler.Run(
            cancellation: cancellation,
            completed: (_, _) => throw new InvalidOperationException(message: "report failed"),
            capacity: new TestCapacity(GpuLegs: 1, Processes: 2),
            work: work
        ));

        Assert.Equal(expected: "report failed", actual: thrown.Message);
        Assert.True(condition: waiterEnded);
    }
    // Drives the slots over a mixed selection, ending the oldest running leg each step, and holds every state they pass
    // through to the capacity. The selection is wide enough that a scheduler which ran legs one at a time, or ignored
    // either bound, is caught: the run must reach both bounds and never pass either.
    [Fact]
    public void TheSlotsFillBothBoundsAndNeverPassEither() {
        var capacity = new TestCapacity(GpuLegs: 2, Processes: 6);
        var slots = new TestSlots(capacity: capacity);
        var waiting = TestScheduler.StartOrder(work: [.. Enumerable.Range(count: 24, start: 0).Select(selector: static index => Leg(
            gpu: ((index % 3) != 0),
            index: index,
            processes: (((index % 5) == 4) ? 2 : 1)
        ))]);
        var running = new Queue<TestWork>();

        var (peakProcesses, peakGpu, started) = (0, 0, 0);

        while ((waiting.Count > 0) || (running.Count > 0)) {
            while (slots.Next(waiting: waiting) is var next and >= 0) {
                slots.Take(item: waiting[next]);
                running.Enqueue(item: waiting[next]);
                waiting.RemoveAt(index: next);
                started++;

                Assert.InRange(actual: slots.Processes, high: capacity.Processes, low: 1);
                Assert.InRange(actual: slots.Gpu, high: capacity.GpuLegs, low: 0);
                peakProcesses = Math.Max(val1: peakProcesses, val2: slots.Processes);
                peakGpu = Math.Max(val1: peakGpu, val2: slots.Gpu);
            }

            // Something always runs while legs wait, so the run can never stall.
            Assert.NotEmpty(collection: running);
            slots.Release(item: running.Dequeue());
        }

        Assert.Equal(actual: started, expected: 24);
        Assert.Equal(expected: (capacity.Processes, capacity.GpuLegs), actual: (peakProcesses, peakGpu));
        Assert.Equal(expected: (0, 0, 0), actual: (slots.Running, slots.Processes, slots.Gpu));
    }
    [Fact]
    public void AnExclusiveLegStartsOnlyOnceNothingRunsAndNothingStartsBesideIt() {
        var slots = new TestSlots(capacity: new TestCapacity(GpuLegs: 4, Processes: 16));
        var headless = Leg(index: 0);
        var exclusive = Leg(exclusive: true, index: 1);
        var behind = Leg(index: 2);

        slots.Take(item: headless);

        // A running leg holds the exclusive one back, and so everything waiting behind it.
        Assert.Equal(expected: -1, actual: slots.Next(waiting: [exclusive, behind]));

        slots.Release(item: headless);

        Assert.Equal(expected: 0, actual: slots.Next(waiting: [exclusive, behind]));

        slots.Take(item: exclusive);

        Assert.True(condition: slots.ExclusiveRunning);
        Assert.Equal(expected: -1, actual: slots.Next(waiting: [behind]));
        Assert.Equal(expected: -1, actual: slots.Next(waiting: [Leg(gpu: true, index: 3)]));

        slots.Release(item: exclusive);

        Assert.Equal(expected: 0, actual: slots.Next(waiting: [behind]));
    }
    [Fact]
    public void ExclusiveLegsAreOfferedFirstAndTheRestKeepTheirOrder() {
        var order = TestScheduler.StartOrder(work: [
            Leg(index: 0),
            Leg(exclusive: true, index: 1),
            Leg(gpu: true, index: 2),
            Leg(exclusive: true, index: 3),
        ]);

        Assert.Equal(expected: ["1", "3", "0", "2"], actual: order.Select(selector: static item => item.Name));
    }
    // A leg wider than the machine still runs, alone, rather than waiting forever for slots that cannot exist.
    [Fact]
    public void ALegWiderThanTheCapacityRunsAloneInsteadOfNever() {
        var slots = new TestSlots(capacity: new TestCapacity(GpuLegs: 1, Processes: 2));
        var mesh = Leg(index: 0, processes: 5);

        Assert.Equal(expected: 0, actual: slots.Next(waiting: [mesh]));

        slots.Take(item: mesh);

        Assert.Equal(expected: 2, actual: slots.Processes);
        Assert.Equal(expected: -1, actual: slots.Next(waiting: [Leg(index: 1)]));
    }
    // The real runner over real threads: GPU legs overlap up to the bound and never past it.
    [Fact]
    public void TheRunnerKeepsAtMostTheGpuBoundOfLegsOnTheGpuAtOnce() {
        using var cancellation = new CancellationTokenSource();
        using var cohorts = new SchedulingCohorts(bound: 3, cohorts: 3);
        var work = Enumerable.Range(count: 9, start: 0).Select(selector: index => Leg(
            gpu: true,
            index: index,
            run: cohorts.Run
        )).ToArray();
        var ended = 0;

        TestScheduler.Run(
            cancellation: cancellation,
            completed: (_, elapsed) => {
                cohorts.Completed();
                ended++;
            },
            capacity: new TestCapacity(GpuLegs: 3, Processes: 16),
            work: work,
            started: _ => cohorts.Started()
        );

        Assert.Equal(actual: ended, expected: 9);
        Assert.Equal(actual: cohorts.Peak, expected: 3);
        Assert.Equal(actual: cohorts.AdmissionPeak, expected: 3);
    }
    // Each --workers count is a phase: no work of a later phase starts while an earlier phase's work runs or waits,
    // so a count's wall time is its own; work of one phase still fills the capacity beside its own phase.
    [Fact]
    public void NoWorkStartsWhileAnEarlierPhaseRunsOrWaits() {
        var slots = new TestSlots(capacity: new TestCapacity(GpuLegs: 4, Processes: 4));
        var first = Leg(index: 0, phase: 0);
        var beside = Leg(index: 1, phase: 0);
        var later = Leg(index: 2, phase: 1);
        var order = TestScheduler.StartOrder(work: [later, first, beside]);

        Assert.Equal(expected: ["0", "1", "2"], actual: order.Select(selector: static item => item.Name));
        slots.Take(item: first);
        // The phase's own work starts beside it; the later phase waits, though the capacity has room.
        Assert.Equal(expected: 0, actual: slots.Next(waiting: [beside, later]));
        Assert.Equal(expected: -1, actual: slots.Next(waiting: [later]));
        slots.Release(item: first);
        Assert.Equal(expected: 0, actual: slots.Next(waiting: [later]));
    }
}
