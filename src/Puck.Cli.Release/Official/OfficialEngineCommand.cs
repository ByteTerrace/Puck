using System.CommandLine;
using System.Globalization;

using Puck.Cli.Host;

namespace Puck.Cli.Official;

// The `puck official engine` verb: publishes the browser engine's AppBundle ahead of time, the one door by which a checkout
// produces the engine an official tree ships (`puck official build` without --engine and `puck azure build` without runtime
// artifacts both go through it). The publish is the machine's heaviest build: Mono's ahead-of-time compiler and Emscripten
// link every assembly into one module, and wasm-opt then holds that whole module at once. It is admitted under the heavy
// lease as an EnginePublish start, and its whole process tree runs in a job of its own, whose peak commit is recorded as
// the profile's observation when the hold ends, so the next publish on the machine is admitted at what this one reached.
// The two commands are CI's (browser.yml) with this tree's build switches, so a local payload and CI's come from one
// project definition. Exit 0 published, 1 the restore or publish failed, 2 refused (no headroom within --wait).
public static class OfficialEngineCommand {
    private const string Verb = "official engine";
    private const string ProjectRelativePath = "src/Puck.World.Browser";

    /// <summary>The AppBundle the publish writes, relative to the checkout's root: <c>main.mjs</c> and <c>_framework/</c>.</summary>
    public const string AppBundleRelativePath = "src/Puck.World.Browser/bin/Release/net11.0/publish/wwwroot";

    /// <summary>Publishes the browser engine's AppBundle from a checkout under the heavy lease.</summary>
    /// <param name="repositoryRoot">The checkout whose engine is published.</param>
    /// <param name="waitSeconds">The seconds to wait for the heavy lease and host headroom before refusing.</param>
    /// <param name="cancellationToken">Cancels the wait and ends the publish's process tree.</param>
    /// <returns>0 when published, 1 when the restore or publish failed, 2 when the machine had no room within the wait.</returns>
    public static int Publish(string repositoryRoot, int waitSeconds, CancellationToken cancellationToken = default) {
        using var job = ChildProcessJob.Measured();
        // The tree's peak, with this process's own beside it; unmeasured where the platform has no job, which records
        // nothing rather than teaching the window this process's own small figure.
        HostPeaks? Reached() {
            if (job?.PeakCommitGb is not { } tree) { return null; }

            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var own = HostProbe.PeaksOf(process: self);

            return new HostPeaks(PrivateGb: (tree + own.PrivateGb), ResidentGb: (tree + own.ResidentGb), WorkingSetGb: (tree + own.WorkingSetGb));
        }

        try {
            using (WorldAdmission.HoldHeavy(cancellationToken: cancellationToken, kind: HostStartKind.EnginePublish, reached: Reached, verb: Verb, waitSeconds: waitSeconds)) {
                string[][] steps = [
                    ["restore", CliOptions.NoNodeReuse, "--disable-build-servers", ProjectRelativePath, "--locked-mode"],
                    ["publish", CliOptions.NoNodeReuse, "--disable-build-servers", ProjectRelativePath, "-c", "Release", "--no-restore"],
                ];

                foreach (var arguments in steps) {
                    var run = CliProcess.RunCaptured(
                        arguments: arguments,
                        cancellationToken: cancellationToken,
                        fileName: "dotnet",
                        input: string.Empty,
                        onOutput: static line => ((line.Stream == CliProcessOutputStream.Stderr) ? Console.Error : Console.Out).WriteLine(value: line.Line),
                        retainOutput: false,
                        started: process => job?.Assign(process: process),
                        timeout: Timeout.InfiniteTimeSpan,
                        workingDirectory: repositoryRoot
                    );

                    if (run.ExitCode != 0) {
                        Console.Error.WriteLine(value: $"puck {Verb}: 'dotnet {string.Join(separator: ' ', value: arguments)}' exited {run.ExitCode}.");

                        return CliExit.Failed;
                    }
                }
            }
        } catch (Exception exception) when (exception is HostAdmissionRefusedException or TimeoutException) {
            return CliExit.Refuse(verb: Verb, what: "refused", why: exception.Message);
        }

        var peak = Reached();

        Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"official engine: published {CliPaths.ToDisplay(fullPath: Path.Combine(path1: repositoryRoot, path2: AppBundleRelativePath))}; {((peak is { } reached) ? $"its process tree peaked at {reached.PrivateGb:0.0} GB of commit, recorded for the next {nameof(HostStartKind.EnginePublish)} admission" : "its process tree's peak is not measured on this platform")}."));

        return CliExit.Success;
    }
    public static Command Create() {
        var waitOption = HeavyLease.WaitOption();
        var command = new Command(
            description: "Publish the browser engine's AppBundle ahead of time under the heavy lease, admitted at the publish's measured peak.",
            name: "engine"
        ) { waitOption };

        command.Detail(detail: $"""
            Runs `dotnet restore {ProjectRelativePath} --locked-mode` and `dotnet publish {ProjectRelativePath} -c Release
            --no-restore` (as CI's browser.yml does), writing the AppBundle `puck official build --engine` reads to
            {AppBundleRelativePath}.

            The publish is admitted under the heavy lease as an {nameof(HostStartKind.EnginePublish)} start: its expected peak
            is what this machine's last publishes reached (host-profiles/{nameof(HostStartKind.EnginePublish)} under the lease
            root), or before any, {HostLoadThresholds.EnginePublishPeakGb.ToString(provider: CultureInfo.InvariantCulture)} GB
            of commit held to the machine's size. Its whole process tree runs in a job of its own (Windows), whose peak commit
            is recorded as an observation when the publish ends, and printed.

            Exit codes: 0 published, 1 the restore or publish failed, 2 the machine had no room within --wait.
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Task.FromResult(result: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)
            ? Publish(cancellationToken: cancellationToken, repositoryRoot: repositoryRoot, waitSeconds: parseResult.GetValue(option: waitOption))
            : CliExit.Refused));

        return command;
    }
}
