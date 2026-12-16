
using Puck.Cli.Host;

namespace Puck.Cli.Gate;

/// <summary>Runs the gate's steps as child processes: <c>dotnet build</c> over the solution, and each verb as
/// <c>dotnet &lt;copy&gt;/Puck.Cli.dll</c> in the checkout.</summary>
internal sealed class ProcessGateRunner(TimeProvider clock, CancellationToken cancellationToken) : IGateRunner {
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(minutes: 60);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromHours(hours: 3);

    /// <inheritdoc/>
    public GateStepResult Dotnet(string repositoryRoot, IReadOnlyList<string> arguments) {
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

    // The build step's CLI output: the target-framework directory under bin/<configuration> holding the newest CLI
    // assembly, the one that build just wrote, whatever framework the project targets.
    private static string CliOutput(string repositoryRoot) {
        var configuration = Path.Combine(path1: repositoryRoot, path2: "src/Puck.Cli/bin", path3: CliOptions.DefaultConfiguration);

        return ((Directory.Exists(path: configuration)
            ? Directory.EnumerateDirectories(path: configuration)
                .Where(predicate: static framework => File.Exists(path: Path.Combine(path1: framework, path2: CliPaths.ToolAssembly)))
                .OrderByDescending(keySelector: static framework => File.GetLastWriteTimeUtc(path: Path.Combine(path1: framework, path2: CliPaths.ToolAssembly)))
                .FirstOrDefault()
            : null) ?? throw new IOException(message: $"the build wrote no {CliPaths.ToolAssembly} under {configuration}."));
    }

    public string CopyCli(string repositoryRoot, string directory) {
        var output = CliOutput(repositoryRoot: repositoryRoot);

        foreach (var file in Directory.EnumerateFiles(path: output, searchOption: SearchOption.AllDirectories, searchPattern: "*")) {
            var destination = Path.Combine(
                path1: directory,
                path2: Path.GetRelativePath(path: file, relativeTo: output)
            );

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: destination)!);
            File.Copy(
                destFileName: destination,
                sourceFileName: file
            );
        }

        return Path.Combine(
            path1: directory,
            path2: CliPaths.ToolAssembly
        );
    }
    /// <inheritdoc/>
    public GateStepResult Puck(string cli, string repositoryRoot, IReadOnlyList<string> arguments, Action<string>? progress = null) => GateStepResult.Captured(
        run: CliProcess.RunCaptured(
            arguments: [cli, .. arguments],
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
