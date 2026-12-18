using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Puck.Cli.Host;

namespace Puck.Cli.Gate;

/// <summary>One chosen suite as the gate schedules it.</summary>
/// <param name="Name">The suite's project name, which is also its directory under <c>tests/</c>.</param>
/// <param name="Heavy">Whether its full run is heavy (<see cref="HostProcesses.IsHeavyTestAssembly"/>), so it starts
/// first and is admitted machine-wide before it runs (<see cref="HeavyLease"/>).</param>
public sealed record GateSuite(string Name, bool Heavy);
/// <summary>
/// Runs the CPU tests of the suites the plan chose, side by side, at most <c>--suite-jobs</c> at once, each on the
/// solution build the gate's build step left (<c>dotnet test --project &lt;suite&gt; --no-build</c>, CPU tests only), each
/// through the gate's runner, which holds a heavy suite's shared lease through admission and execution
/// (<see cref="HeavyLease"/>, <see cref="HostAdmission"/>). Heavy suites start first.
/// </summary>
public static class GateSuites {
    /// <summary>Gets the suites run at once unless <c>--suite-jobs</c> says otherwise: a quarter of the logical
    /// processors, at least one, since every test host already runs its own tests in parallel across the
    /// machine.</summary>
    public static int DefaultJobs => Math.Max(val1: 1, val2: (Environment.ProcessorCount / 4));

    /// <summary>Creates <c>--suite-jobs</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<int> Jobs() => CliOptions.Count(
        defaultValue: DefaultJobs,
        description: "Maximum test suites to run at once. A heavy suite starts first and waits for host admission before it runs.",
        minimum: 1,
        name: "--suite-jobs"
    ).DescribedDefault(description: "a quarter of the logical processors, at least 1");
    /// <summary>The order suites start in: heavy suites first, since they run longest, then the rest in the plan's
    /// order.</summary>
    /// <param name="suites">The chosen suites, in the plan's order.</param>
    /// <returns>The start order.</returns>
    public static List<GateSuite> StartOrder(IReadOnlyList<GateSuite> suites) => [
        .. suites.Where(predicate: static suite => suite.Heavy),
        .. suites.Where(predicate: static suite => !suite.Heavy),
    ];
    /// <summary>Runs every suite through <paramref name="run"/>, at most <paramref name="jobs"/> at once, starting them in
    /// <see cref="StartOrder"/>, and hands each finished one, with its wall time, to <paramref name="completed"/> on the
    /// calling thread.</summary>
    /// <param name="suites">The suites, in the plan's order.</param>
    /// <param name="jobs">The most suites run at once; at least one runs.</param>
    /// <param name="run">Runs one suite on its own thread, its admission included.</param>
    /// <param name="completed">Receives each suite as it ends.</param>
    /// <param name="started">Receives each dispatched suite on the calling thread before its completion is reported.
    /// The worker may already be running; host admission happens inside <paramref name="run"/>.</param>
    public static void RunConcurrently(IReadOnlyList<GateSuite> suites, int jobs, Func<GateSuite, GateStepResult> run, Action<GateSuite, GateStepResult, TimeSpan> completed, Action<GateSuite>? started = null) {
        var waiting = new Queue<GateSuite>(collection: StartOrder(suites: suites));
        var running = new List<(Task<(GateStepResult Result, TimeSpan Elapsed)> Task, GateSuite Suite)>(capacity: suites.Count);
        var bound = Math.Max(val1: 1, val2: jobs);

        while ((waiting.Count > 0) || (running.Count > 0)) {
            while ((waiting.Count > 0) && (running.Count < bound)) {
                var suite = waiting.Dequeue();

                running.Add(item: (Task.Factory.StartNew(
                    cancellationToken: CancellationToken.None,
                    creationOptions: TaskCreationOptions.LongRunning,
                    function: () => {
                        var clock = Stopwatch.StartNew();
                        var result = run(arg: suite);

                        return (result, clock.Elapsed);
                    },
                    scheduler: TaskScheduler.Default
                ), suite));
                started?.Invoke(obj: suite);
            }

            var finished = Task.WaitAny(tasks: [.. running.Select(selector: static entry => entry.Task)]);

            var (task, done) = running[finished];

            running.RemoveAt(index: finished);

            var (outcome, elapsed) = task.GetAwaiter().GetResult();

            completed(arg1: done, arg2: outcome, arg3: elapsed);
        }
    }
    /// <summary>Runs the CPU tests of <paramref name="suites"/> through <paramref name="runner"/>, echoing each suite's
    /// verdict line, with its wall time, as it ends.</summary>
    /// <param name="runner">The gate's runner.</param>
    /// <param name="repositoryRoot">The checkout the build step built.</param>
    /// <param name="suites">The chosen suites, in the plan's order.</param>
    /// <param name="jobs">The most suites run at once.</param>
    /// <returns>The step's outcome: 0 when every suite passed, 1 otherwise; its output holds every verdict line and, after
    /// a failed suite's line, that suite's whole report.</returns>
    public static GateStepResult Run(IGateRunner runner, string repositoryRoot, IReadOnlyList<string> suites, int jobs) {
        var report = new StringBuilder();
        var exitCode = CliExit.Success;

        RunConcurrently(
            completed: (suite, result, elapsed) => {
                var line = $"{suite.Name} {((result.ExitCode == 0) ? "passed" : "FAILED")} — {CliTestRun.Summary(output: CliText.Lines(text: result.Output))} in {elapsed.TotalSeconds.ToString(format: "0", provider: CultureInfo.InvariantCulture)}s";

                Console.Out.WriteLine(value: $"gate:   {line}");
                _ = report.AppendLine(value: line);
                if (result.ExitCode != 0) {
                    // A failed suite's whole report follows its verdict line: every failure with its message and stack.
                    _ = report.AppendLine(value: result.Output);
                    exitCode = CliExit.Failed;
                }
            },
            jobs: jobs,
            run: suite => runner.Dotnet(arguments: [.. GatePlan.SuiteArguments(suite: suite.Name), .. CliTestRun.CpuSelection], repositoryRoot: repositoryRoot),
            suites: [.. suites.Select(selector: static suite => new GateSuite(Heavy: HostProcesses.IsHeavyTestAssembly(assembly: suite), Name: suite))]
        );

        return new GateStepResult(ExitCode: exitCode, Output: report.ToString());
    }
}
