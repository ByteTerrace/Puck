using System.Text;
using System.Text.Json;
using Puck.Cli.Affected;
using Puck.Cli.Format;
using Puck.Cli.Host;
using Puck.Cli.Locks;

namespace Puck.Cli.Gate;

/// <summary>What a gate run qualifies: the branch it lands on, the merge base the change is read against, the changed
/// paths, and what <c>puck affected</c> chooses for them.</summary>
public sealed record GateChange(string Target, string MergeBase, IReadOnlyList<string> Changed, AffectedPlan Affected);
/// <summary>Runs the gate's steps. <see cref="ProcessGateRunner"/> is the real one; the laws over <see cref="GateRun"/>
/// substitute their own, so no law builds the solution or touches a GPU.</summary>
public interface IGateRunner {
    GateStepResult Dotnet(string repositoryRoot, IReadOnlyList<string> arguments);
    /// <summary>Runs one verb of the running CLI against the checkout; <paramref name="progress"/>, when given, sees each
    /// line the verb writes as it writes it, so a long step can report while it runs.</summary>
    GateStepResult Puck(string repositoryRoot, IReadOnlyList<string> arguments, Action<string>? progress = null);
    /// <summary>Waits for host capacity before a step; a step that opens a device also waits
    /// while the GPU is full beside another working device holder, and a heavy suite also waits for CPU headroom while another process's heavy hold runs.</summary>
    bool WaitForCapacity(string repositoryRoot, string step, bool device, bool heavySuite);
}
/// <summary>Executes the batch plan serially, recording each step.</summary>
public static class GateRun {
    private const int FailureTail = 15;
    private const string Verb = "gate";

    private static void Log(StreamWriter log, string step, GateStepResult result) {
        log.WriteLine(value: $"===== {step} (exit {result.ExitCode})");
        log.WriteLine(value: result.Output.TrimEnd());
        log.WriteLine();
        log.Flush();
    }

    /// <summary>Returns the changed sources <c>puck format --check</c> is limited to: the ones
    /// <see cref="FormatSources.SelectChanged"/> admits, as <c>pull-request format</c> selects them.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="changed">Every changed path.</param>
    /// <returns>The sources, repository-relative, in ordinal order.</returns>
    public static IReadOnlyList<string> FormatSourcesOf(string repositoryRoot, IReadOnlyList<string> changed) => FormatSources.SelectChanged(paths: changed, root: repositoryRoot);
    /// <summary>Runs the selected plan using the CLI host's clock and a substitutable process/admission boundary.</summary>
    /// <param name="repositoryRoot">The checkout the gate qualifies.</param>
    /// <param name="target">The branch the change lands on; the change is read against its merge base with HEAD.</param>
    /// <param name="gpu">Whether to run the GPU steps after the CPU qualification.</param>
    /// <param name="runner">The process and admission boundary every step runs through.</param>
    /// <param name="directory">The run directory that keeps <c>gate.log</c> and <c>gate.steps</c>.</param>
    /// <param name="clock">The CLI host's clock.</param>
    /// <param name="suiteJobs">The most suites run at once.</param>
    /// <param name="fast">Select the fast subset of the expanded plan.</param>
    /// <param name="gpuJobs">The most canary legs on the GPU at once.</param>
    /// <returns>The gate's exit code.</returns>
    public static int Run(string repositoryRoot, string target, bool gpu, IGateRunner runner, string directory, TimeProvider clock, int suiteJobs, int gpuJobs, bool fast = false) {
        if (!TryPlan(change: out var change, error: out var error, refused: out var refused, repositoryRoot: repositoryRoot, target: target)) {
            return CliExit.Refuse(verb: Verb, what: refused, why: error);
        }

        // Only the selected steps need to survive while the suites run.
        Puck.World.Transpiler.WorldCompileSession.FinishBatchCompilation();
        return Execute(change: change, clock: clock, directory: directory, fast: fast, gpu: gpu, gpuJobs: gpuJobs, repositoryRoot: repositoryRoot, runner: runner, suiteJobs: suiteJobs);
    }
    /// <summary>Reads what a run qualifies, once: the change against the merge base of HEAD and <paramref name="target"/>,
    /// and what <c>puck affected</c> chooses for it. Every step runs from this one plan.</summary>
    /// <param name="repositoryRoot">The checkout the gate qualifies.</param>
    /// <param name="target">The branch the change lands on.</param>
    /// <param name="change">The change, when read.</param>
    /// <param name="refused">What could not be read: the target, or the merge base.</param>
    /// <param name="error">Why, or empty.</param>
    /// <returns><see langword="true"/> when the change was read and planned.</returns>
    public static bool TryPlan(string repositoryRoot, string target, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out GateChange? change, out string refused, out string error) {
        change = null;
        refused = target;
        if (!AffectedCommand.TryResolveBase(error: out error, mergeBase: target, repositoryRoot: repositoryRoot, resolved: out var mergeBase, since: null)) {
            return false;
        }
        refused = mergeBase;
        if (!AffectedCommand.TryPlan(changed: out var changed, error: out error, plan: out var affected, repositoryRoot: repositoryRoot, since: mergeBase)) {
            return false;
        }
        change = new GateChange(Affected: affected!, Changed: changed, MergeBase: mergeBase, Target: target);
        return true;
    }
    /// <summary>Runs the steps a planned change needs, serially, recording each.</summary>
    /// <param name="change">The change <see cref="TryPlan"/> read.</param>
    /// <param name="repositoryRoot">The checkout the gate qualifies.</param>
    /// <param name="gpu">Whether to run the GPU steps after the CPU qualification.</param>
    /// <param name="runner">The process and admission boundary every step runs through.</param>
    /// <param name="directory">The run directory that keeps <c>gate.log</c> and <c>gate.steps</c>.</param>
    /// <param name="clock">The CLI host's clock.</param>
    /// <param name="suiteJobs">The most suites run at once.</param>
    /// <param name="fast">Select the fast subset of the expanded plan.</param>
    /// <param name="gpuJobs">The most canary legs on the GPU at once.</param>
    /// <returns>The gate's exit code.</returns>
    public static int Execute(GateChange change, string repositoryRoot, bool gpu, IGateRunner runner, string directory, TimeProvider clock, int suiteJobs, int gpuJobs, bool fast = false) {
        var (target, mergeBase, changed, affected) = (change.Target, change.MergeBase, change.Changed, change.Affected);
        var logPath = Path.Combine(path1: directory, path2: "gate.log");
        var stepsPath = Path.Combine(path1: directory, path2: "gate.steps");
        var shownLog = CliPaths.ToDisplay(fullPath: logPath);
        var shownSteps = CliPaths.ToDisplay(fullPath: stepsPath);
        using var log = new StreamWriter(path: logPath, append: false, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        using var summary = new StreamWriter(path: stepsPath, append: false, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        var fileList = Path.Combine(path1: directory, path2: "format-sources.json");
        var sources = FormatSourcesOf(changed: changed, repositoryRoot: repositoryRoot);

        using (var stream = File.Create(path: fileList)) {
            using var writer = new Utf8JsonWriter(stream);

            writer.WriteStartArray();
            foreach (var source in sources) { writer.WriteStringValue(value: source); }
            writer.WriteEndArray();
        }
        var failed = new List<string>();
        var refused = false;

        Console.Out.WriteLine(value: $"gate: {changed.Count} changed file(s) against {mergeBase[..12]}, the merge base of HEAD and {target}; full output in {shownLog}; steps in {shownSteps}.");
        try {
            var plan = GatePlan.Expand(affected: affected, fileList: fileList, gpu: gpu, gpuJobs: gpuJobs, sources: (sources.Count > 0));

            foreach (var step in (fast ? GatePlan.Fast(plan: plan) : plan)) {
                // The process runner acquires a heavy suite's lease before sampling its capacity.
                var leasedSuite = ((step.Kind == GateStepKind.DeviceSuite) && HostProcesses.IsHeavyTestAssembly(assembly: step.Name));

                // vNext attempts device laws even when a missing GPU is allowed.
                var device = (step.Gpu || (step.Kind == GateStepKind.VNextLaws));

                if (step.Heavy && !leasedSuite && !runner.WaitForCapacity(device: device, heavySuite: false, repositoryRoot: repositoryRoot, step: step.Name)) {
                    refused = true;
                    Console.Error.WriteLine(value: $"gate: {step.Name} refused; host capacity did not return.");
                    break;
                }
                Console.Error.WriteLine(value: $"gate: running {step.Name}.");
                var started = clock.GetTimestamp();

                summary.WriteLine(value: $"{clock.GetUtcNow():O} start {step.Name} exit=- elapsed=0s");
                GateStepResult result;
                IReadOnlyList<string>? report = null;

                try {
                    switch (step.Kind) {
                        case GateStepKind.Locks:
                            // The check reads the restore's errors; the summary shows its report, the log both.
                            var locks = LockFiles.Check(repositoryRoot: repositoryRoot, restore: arguments => runner.Dotnet(arguments: arguments, repositoryRoot: repositoryRoot));

                            report = locks.Report;
                            result = new GateStepResult(ExitCode: locks.ExitCode, Output: string.Join(separator: '\n', values: [.. locks.Report, string.Empty, locks.RestoreOutput]));
                            break;
                        case GateStepKind.Build:
                        case GateStepKind.VNextBuild:
                        case GateStepKind.Analysis:
                        case GateStepKind.FileApp:
                        case GateStepKind.DeviceSuite:
                            result = runner.Dotnet(repositoryRoot: repositoryRoot, arguments: step.Arguments);
                            break;
                        case GateStepKind.VNextLaws:
                            result = runner.Dotnet(repositoryRoot: repositoryRoot, arguments: step.Arguments);
                            // Keep individual passes in the log. Show every failure, skip and count, even
                            // when many passing laws separate a failure from the summary.
                            report = [.. CliText.Lines(text: result.Output).Where(predicate: static line => !line.StartsWith(comparisonType: StringComparison.Ordinal, value: "pass "))];
                            break;
                        case GateStepKind.Suites:
                            // The plan's suites run side by side on the build step's output, from this process.
                            result = GateSuites.Run(jobs: suiteJobs, repositoryRoot: repositoryRoot, runner: runner, suites: step.Arguments);
                            break;
                        case GateStepKind.Canaries:
                            // Each canary's verdict is echoed as it lands, so a long leg shows its progress.
                            result = runner.Puck(repositoryRoot, step.Arguments, progress: static line => {
                                if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "PASS: canary ") || line.StartsWith(comparisonType: StringComparison.Ordinal, value: "FAIL: canary ")) {
                                    Console.Out.WriteLine(value: $"gate:   {line}");
                                }
                            });
                            break;
                        default:
                            result = runner.Puck(repositoryRoot, step.Arguments);
                            break;
                    }
                } catch (Exception exception) {
                    result = new GateStepResult(ExitCode: CliExit.Refused, Output: exception.ToString());
                }
                var elapsed = ((long)clock.GetElapsedTime(startingTimestamp: started).TotalSeconds);

                summary.WriteLine(value: $"{clock.GetUtcNow():O} exit {step.Name} exit={result.ExitCode} elapsed={elapsed}s");
                Log(log: log, result: result, step: step.Name);
                if (result.ExitCode == 0) {
                    if ((step.Kind == GateStepKind.VNextLaws) && (report is not null)) {
                        foreach (var line in report) { Console.Out.WriteLine(value: $"gate:   {line}"); }
                    }
                    Console.Out.WriteLine(value: $"gate: {step.Name} passed ({elapsed}s)");
                    continue;
                }
                failed.Add(item: step.Name);
                // Neither solution may run stale binaries after a failed build.
                var prerequisite = (step.Kind is GateStepKind.Locks or GateStepKind.Build or GateStepKind.VNextBuild);

                Console.Out.WriteLine(value: $"gate: {step.Name} FAILED (exit {result.ExitCode}, {elapsed}s){(prerequisite ? "; nothing else ran." : string.Empty)}");
                var lines = CliText.Lines(text: result.Output);
                var errors = lines.Where(predicate: line => line.Contains(comparisonType: StringComparison.Ordinal, value: ": error ")).Distinct(comparer: StringComparer.Ordinal).ToArray();

                foreach (var line in (report ?? ((prerequisite && (errors.Length > 0)) ? errors : lines.TakeLast(count: FailureTail)))) {
                    Console.Out.WriteLine(value: $"  {line.Trim()}");
                }
                if (prerequisite) { break; }
            }
        } finally {
            File.Delete(path: fileList);
        }
        var verdict = (refused ? "refused" : ((failed.Count == 0) ? "passed" : $"FAILED: {string.Join(separator: ", ", values: failed)}"));

        Console.Out.WriteLine(value: $"gate: {verdict}; full output in {shownLog}; steps in {shownSteps}");
        return (refused ? CliExit.Refused : ((failed.Count == 0) ? CliExit.Success : CliExit.Failed));
    }
}
