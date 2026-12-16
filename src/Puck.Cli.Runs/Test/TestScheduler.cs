using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Puck.Cli.Test;

/// <summary>One piece of World work a <c>puck test</c> run starts: a worker process booting a batch of test worlds, the
/// worker booting a disclosure fixture's variants, or one leg of a canary proof.</summary>
public sealed class TestWork {
    /// <summary>Gets what the work is, as its progress line names it.</summary>
    public required string Name { get; init; }
    /// <summary>Gets the World processes the work runs at once; it holds that many of the run's <c>--jobs</c>.</summary>
    public int Processes { get; init; } = 1;
    /// <summary>Gets a value indicating whether the work holds one of the run's <c>--gpu-jobs</c> slots: it boots a
    /// windowed World or declares that it needs the GPU.</summary>
    public bool Gpu { get; init; }
    /// <summary>Gets a value indicating whether the work runs alone on the machine, nothing else beside it.</summary>
    public bool Exclusive { get; init; }
    /// <summary>Gets the work's phase: work starts only once every piece of an earlier phase has ended, so the work of one
    /// <c>--workers</c> count never overlaps the next count's.</summary>
    public int Phase { get; init; }
    /// <summary>Gets the work itself, run on its own thread; it stores its own outcome.</summary>
    public required Action Run { get; init; }
}
/// <summary>The most a run holds at once.</summary>
/// <param name="Processes">The World processes running at once, across every piece of work (<c>--jobs</c>).</param>
/// <param name="GpuLegs">The pieces of work holding the GPU at once (<c>--gpu-jobs</c>).</param>
public readonly record struct TestCapacity(int Processes, int GpuLegs);
/// <summary>What the work running at once holds against a run's <see cref="TestCapacity"/>, and which waiting work may
/// start next. Work holds its World processes, clamped to the capacity so work wider than the machine still runs (alone),
/// and one GPU slot when it uses the GPU. Exclusive work starts only once nothing runs, and while it runs nothing else
/// starts; no work starts while work of an earlier phase runs or waits. Every rule the scheduler starts work by is here,
/// so the laws hold the rules without starting a process.</summary>
public sealed class TestSlots(TestCapacity capacity) {
    private readonly int m_gpuCapacity = Math.Max(val1: 1, val2: capacity.GpuLegs);
    private readonly int m_processCapacity = Math.Max(val1: 1, val2: capacity.Processes);
    private readonly Dictionary<int, int> m_phases = [];

    private bool m_exclusive;

    /// <summary>Gets the GPU slots the running work holds.</summary>
    public int Gpu { get; private set; }
    /// <summary>Gets a value indicating whether exclusive work is running.</summary>
    public bool ExclusiveRunning => m_exclusive;
    /// <summary>Gets the World processes the running work holds.</summary>
    public int Processes { get; private set; }
    /// <summary>Gets the pieces of work running.</summary>
    public int Running { get; private set; }

    private int ProcessesOf(TestWork item) => Math.Clamp(max: m_processCapacity, min: 1, value: item.Processes);

    /// <summary>Returns the index of the first piece of <paramref name="waiting"/> that may start now, or -1. Work is
    /// considered in order and the first that fits starts, so work that does not fit yet never holds back smaller work
    /// behind it; exclusive work does, since every slot it needs is one running work must first give back.</summary>
    /// <param name="waiting">The work not yet started, in <see cref="TestScheduler.StartOrder"/>.</param>
    /// <returns>The index, or -1 when no waiting work may start.</returns>
    public int Next(IReadOnlyList<TestWork> waiting) {
        if (m_exclusive || (waiting.Count == 0)) {
            return -1;
        }

        var phase = waiting.Min(selector: static item => item.Phase);

        if (m_phases.Count > 0) {
            phase = Math.Min(val1: phase, val2: m_phases.Keys.Min());
        }

        for (var index = 0; (index < waiting.Count); index++) {
            var item = waiting[index];

            if (item.Phase > phase) {
                continue;
            }
            if (item.Exclusive) {
                return ((Running == 0) ? index : -1);
            }
            if (((Processes + ProcessesOf(item: item)) <= m_processCapacity) && (!item.Gpu || (Gpu < m_gpuCapacity))) {
                return index;
            }
        }

        return -1;
    }
    /// <summary>Records that <paramref name="item"/> started.</summary>
    /// <param name="item">The work <see cref="Next"/> chose.</param>
    public void Take(TestWork item) {
        Running++;
        Processes += ProcessesOf(item: item);
        Gpu += (item.Gpu ? 1 : 0);
        m_exclusive |= item.Exclusive;
        m_phases[item.Phase] = (m_phases.GetValueOrDefault(key: item.Phase) + 1);
    }
    /// <summary>Records that <paramref name="item"/> ended.</summary>
    /// <param name="item">Work <see cref="Take"/> recorded.</param>
    public void Release(TestWork item) {
        Running--;
        Processes -= ProcessesOf(item: item);
        Gpu -= (item.Gpu ? 1 : 0);
        if (item.Exclusive) {
            m_exclusive = false;
        }
        if (--m_phases[item.Phase] == 0) {
            _ = m_phases.Remove(key: item.Phase);
        }
    }
}
/// <summary>The one scheduler every World process a <c>puck test</c> run starts goes through.</summary>
public static class TestScheduler {
    /// <summary>The World processes a run holds at once unless <c>--jobs</c> says otherwise: at most two, since a test
    /// worker boots its worlds unpaced and each holds a whole World's memory.</summary>
    public static int DefaultJobs => Math.Clamp(max: 2, min: 1, value: (Environment.ProcessorCount / 2));

    /// <summary>Returns the order work is offered to the slots in: by phase, every exclusive piece of a phase first, each
    /// alone before the run widens, then the rest in authored order.</summary>
    /// <param name="work">The work, in authored order.</param>
    /// <returns>The start order.</returns>
    public static List<TestWork> StartOrder(IReadOnlyList<TestWork> work) => [.. work.OrderBy(keySelector: static item => item.Phase).ThenBy(keySelector: static item => !item.Exclusive)];
    /// <summary>Starts every piece of work the slots admit (<see cref="TestSlots"/>), each on its own thread, and hands
    /// every finished piece, with its wall time, to <paramref name="completed"/> on the calling thread. Once cancellation
    /// fires no further work starts, and no work that finishes afterwards is reported. Nothing leaves this method while
    /// work still runs: work that throws, or a callback that throws, cancels the rest, which kills their children, and
    /// the first failure is rethrown only after every piece has ended.</summary>
    /// <param name="work">The work, in authored order.</param>
    /// <param name="capacity">The most the run holds at once.</param>
    /// <param name="completed">Receives each finished piece and its wall time.</param>
    /// <param name="cancellation">Stops the run.</param>
    /// <param name="started">Observes each dispatch on the calling thread before its completion is reported; the work may
    /// already be running.</param>
    public static void Run(IReadOnlyList<TestWork> work, TestCapacity capacity, Action<TestWork, TimeSpan> completed, CancellationTokenSource cancellation, Action<TestWork>? started = null) {
        var slots = new TestSlots(capacity: capacity);
        var waiting = StartOrder(work: work);
        var running = new List<(Task<TimeSpan> Task, TestWork Item)>(capacity: work.Count);
        ExceptionDispatchInfo? failure = null;

        try {
            while (true) {
                while (!cancellation.IsCancellationRequested && (slots.Next(waiting: waiting) is var next and >= 0)) {
                    var item = waiting[next];

                    waiting.RemoveAt(index: next);
                    slots.Take(item: item);
                    running.Add(item: (Task.Factory.StartNew(
                        cancellationToken: CancellationToken.None,
                        creationOptions: TaskCreationOptions.LongRunning,
                        function: () => {
                            var clock = Stopwatch.StartNew();

                            item.Run();

                            return clock.Elapsed;
                        },
                        scheduler: TaskScheduler.Default
                    ), item));
                    started?.Invoke(obj: item);
                }

                if (running.Count == 0) {
                    break;
                }

                var finished = Task.WaitAny(tasks: [.. running.Select(selector: static entry => entry.Task)]);

                var (task, done) = running[finished];

                running.RemoveAt(index: finished);
                slots.Release(item: done);

                if (task.Exception?.InnerException is { } exception) {
                    // Work the cancellation stopped ends in OperationCanceledException; only another failure is one.
                    if (!((exception is OperationCanceledException) && cancellation.IsCancellationRequested)) {
                        failure ??= ExceptionDispatchInfo.Capture(source: exception);
                        cancellation.Cancel();
                    }

                    continue;
                }

                if (!cancellation.IsCancellationRequested) {
                    completed(arg1: done, arg2: task.Result);
                }
            }
        } catch (Exception exception) {
            failure ??= ExceptionDispatchInfo.Capture(source: exception);
            cancellation.Cancel();
        } finally {
            foreach (var (task, _) in running) {
                try {
                    task.Wait();
                } catch (AggregateException) {
                    // The run is already failing or cancelled; this work's own outcome adds nothing.
                }
            }
        }

        failure?.Throw();
    }
}
