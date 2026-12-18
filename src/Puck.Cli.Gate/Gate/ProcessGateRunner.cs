
using Puck.Cli.Host;

namespace Puck.Cli.Gate;

/// <summary>Runs the gate's steps as child processes: <c>dotnet build</c> over the solution, and each verb as
/// a child of the same pinned build in the checkout.</summary>
internal sealed class ProcessGateRunner(TimeProvider clock, CancellationToken cancellationToken) : IGateRunner {
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(minutes: 60);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromHours(hours: 3);

    /// <inheritdoc/>
    public GateStepResult Dotnet(string repositoryRoot, IReadOnlyList<string> arguments) {
        using var build = (arguments[0] == "build") ? CliLease.AcquireAsync(
            root: CliLease.RootAsync(checkout: repositoryRoot, cancellationToken: cancellationToken).GetAwaiter().GetResult(),
            name: "build", holder: (Environment.GetEnvironmentVariable(variable: "PUCK_AGENT_RUN") ?? "gate"),
            lane: CliLease.LaneOf(checkout: repositoryRoot), checkout: repositoryRoot, clock: clock, ancestor: Puck.Hosting.ProcessInspection.IsAncestor,
            wait: CliLease.DefaultWait, cancellationToken: cancellationToken).GetAwaiter().GetResult() : null;
        var heavy = ((arguments[0] == "test") ? arguments.FirstOrDefault(predicate: static argument => HostProcesses.IsHeavyTestAssembly(assembly: Path.GetFileNameWithoutExtension(path: argument))) : null);
        using var lease = ((heavy is null) ? null : HeavyLease.Acquire(cancellationToken: cancellationToken, clock: clock, holder: heavy, repositoryRoot: repositoryRoot, admit: HostAdmission.For(clock: clock), device: true));

        return GateStepResult.Captured(
            run: CliProcess.RunCaptured(
                arguments: arguments,
                fileName: "dotnet",
                input: string.Empty,
                clock: clock,
                cancellationToken: cancellationToken,
                timeout: ((arguments[0] == "build") ? BuildTimeout : StepTimeout),
                workingDirectory: repositoryRoot
            ),
            timeout: ((arguments[0] == "build") ? BuildTimeout : StepTimeout)
        );
    }
    /// <inheritdoc/>
    public bool WaitForCapacity(string repositoryRoot, string step, bool device, bool heavySuite) {
        return HostAdmission.Wait(step, device, heavySuite, new HostProbe(checkoutRoot: repositoryRoot), clock, Console.Error, cancellationToken);
    }

    /// <inheritdoc/>
    public GateStepResult Puck(string repositoryRoot, IReadOnlyList<string> arguments, Action<string>? progress = null) => GateStepResult.Captured(
        run: CliProcess.RunCaptured(
            arguments: [CliPaths.Tool, .. arguments],
            fileName: "dotnet",
            input: string.Empty,
            clock: clock,
            cancellationToken: cancellationToken,
            timeout: StepTimeout,
            workingDirectory: repositoryRoot,
            onOutput: ((progress is null) ? null : line => progress(obj: line.Line))
        ),
        timeout: StepTimeout
    );
}
