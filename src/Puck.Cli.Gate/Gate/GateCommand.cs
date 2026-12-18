using System.CommandLine;
using Puck.Cli.Affected;
using Puck.Cli.Host;

namespace Puck.Cli.Gate;

/// <summary><c>puck gate</c> — the batch qualification for a branch; <see cref="GatePlan"/> holds its steps.</summary>
public static class GateCommand {
    private const string Verb = "gate";

    private static int Run(string target, bool fast, bool gpu, int suiteJobs, int gpuJobs, TimeProvider clock, CancellationToken cancellationToken) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refused;
        }

        // The build rewrites every project's output, and a CLI running from one holds its assemblies open.
        var running = Path.GetDirectoryName(path: typeof(GateCommand).Assembly.Location)!;
        var relative = Path.GetRelativePath(path: running, relativeTo: repositoryRoot);

        if (Puck.Abstractions.PuckPaths.Slashed(path: relative).StartsWith(value: "src/", comparisonType: Puck.Abstractions.PuckPaths.Comparison)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: running), why: "the gate rebuilds the checkout this CLI runs from. Run puck gate on PATH.");
        }

        var directory = RunDirectory.CreatePath(prefix: "puck-gate-");

        return GateRun.Run(
            fast: fast,
            directory: directory,
            gpu: gpu,
            gpuJobs: gpuJobs,
            repositoryRoot: repositoryRoot,
            suiteJobs: suiteJobs,
            clock: clock,
            runner: new ProcessGateRunner(cancellationToken: cancellationToken, clock: clock),
            target: target
        );
    }

    /// <summary>Creates <c>puck gate</c>.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) {
        var mergeBaseOption = AffectedCommand.MergeBase(description: "Required. The branch the change lands on, such as origin/main or the integration branch your brief names; the change is read against its merge base with HEAD.");
        var fastOption = new Option<bool>(name: "--fast") { Description = "Build and run affected light CPU suites and vNext, plus changed-source format and docs checks. Report and skip slow vNext laws. Defer heavy suites and full qualification." };
        var gpuOption = new Option<bool>(name: "--gpu") { Description = "Require gpu/ laws when vNext changes. Add the canaries the change reaches (puck test, up to --gpu-jobs legs on the GPU), then the device suites, docs citations and the windowed verbs check. Run on a machine with no competing build or GPU load." };
        var gpuJobsOption = Canary.CanaryGpuJobs.Create();
        var suiteJobsOption = GateSuites.Jobs();
        var command = new Command(
            description: "Build the solution and run the checks a branch's change needs, against its merge base.",
            name: Verb
        ) { fastOption, mergeBaseOption, gpuOption, gpuJobsOption, suiteJobsOption };

        CliOptions.Exclusive(command, fastOption, gpuOption);
        mergeBaseOption.Required = true;
        command.Detail(detail: (GatePlan.Detail() + $"""

            The change is read and planned once, as puck affected plans it, before the first step; every
            plan-driven step (vNext, suites, tests, canary manifests, docs check, baselines, canaries) takes the
            plan's own items and is skipped when the plan chose none. The suites step runs the chosen
            suites' CPU tests side by side, up to --suite-jobs, on the solution build. The format step checks
            the changed sources pull-request format would format. Checks write nothing.
            Before each heavy step, admission waits for disk headroom by admission's default thresholds.
            CPU load is advisory: a step runs whatever the CPU, and the gate prints a load over the threshold.
            A step that opens a device (vNext laws or a --gpu step) also waits while the GPU's video memory is full beside another working device holder, and a heavy suite
            ({string.Join(separator: ", ", values: HostProcesses.HeavyTestAssemblies)}, in the suites step too) holds the shared
            heavy lease through admission and execution. Nested runs use serialized child leases after
            validating the ancestor holder, so they never wait on their own enclosing lease.
            A step waits at most {HostAdmission.Timeout.TotalMinutes:0} minutes and a heavy suite {CliLease.DefaultWait.TotalHours:0} hours, reporting when waiting
            starts, each new holder, a still-waiting line every {HostAdmission.Heartbeat.TotalMinutes:0} minutes, and when capacity returns.
            The locks check runs first, from the same CLI as all subsequent verbs, and the solution build restores nothing.
            A failed locked restore or build stops the run. Other failures allow later checks.
            gate.log holds full output; gate.steps records each start and exit with UTC time and whole seconds.
            Both files are kept and named in the summary. Run puck gate on PATH.

            Exit codes: 0 every step passed; 1 a step failed; 2 refused (no merge base,
            admission timeout, or a CLI running from the checkout it would rebuild).
            """));
        command.SetAction(action: (parseResult, cancellationToken) => Task.FromResult(result: Run(
            fast: parseResult.GetValue(option: fastOption),
            gpu: parseResult.GetValue(option: gpuOption),
            gpuJobs: parseResult.GetValue(option: gpuJobsOption),
            suiteJobs: parseResult.GetValue(option: suiteJobsOption),
            clock: clock,
            cancellationToken: cancellationToken,
            target: parseResult.GetRequiredValue(option: mergeBaseOption)
        )));
        return command;
    }
}
