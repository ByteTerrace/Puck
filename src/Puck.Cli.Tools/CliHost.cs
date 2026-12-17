using Puck.Confinement;

namespace Puck.Cli;

/// <summary>Both entry points pin their exact publication. Only explicit launcher requests follow a checkout.</summary>
public static class CliHost {
    public static async Task<int> RunAsync(string[] args, Func<string[], Task<int>> invoke) {
        using var pin = CliResolver.PinRunningBuild(isHelper: out var isHelper);

        CliRevision.ResolvedKey = pin?.Key;
        if ((pin is not null) && !isHelper) {
            CliRevision.LeaseSpeaker = new CliLeaseSpeaker(
                Directory: Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory),
                Entry: Path.GetFileName(path: pin.Path),
                LauncherProtocol: CliSources.Protocol,
                ResolverCapability: CliSources.ResolverCapability);
        }
        if (!InstallRegistration.TryRegisterProcess(refusal: out var refusal)) {
            Console.Error.WriteLine(value: refusal);
            return CliExit.Refused;
        }

        if ((args is ["--resolve-cli", ..] or ["--populate-cli", "tools" or "engine"]) &&
            (SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory) is { } checkout)) {
            var populate = (args[0] == "--populate-cli");

            return await ResolveAsync(args: args[1..], checkout: checkout, engine: populate && (args[1] == "engine"), populate: populate);
        }
        return await invoke(arg: args);
    }

    public static async Task<int> ResolveAsync(string[] args, string checkout, bool engine, bool populate = false) {
        try {
            if (CliBootstrap.SchemaRequested(args: args)) {
                return await CliBootstrap.RunAsync(args: args, checkout: checkout);
            }
            BuildArtifact build;
            using var cancel = new CancellationTokenSource();
            ConsoleCancelEventHandler handler = (_, signal) => {
                signal.Cancel = true;
                cancel.Cancel();
            };

            CliSources? sources = null;

            Console.CancelKeyPress += handler;
            try {
                sources = await CliSources.ReadAsync(checkout: checkout, cancellationToken: cancel.Token, engine: engine);
                if (populate) {
                    using var published = await CliResolver.ResolveAsync(sources: sources, cancellationToken: cancel.Token);

                    return CliExit.Success;
                }
                // A lease wrapping a build should queue only once.
                var lease = (args is ["lease", ..]);
                var current = lease ? sources.Store.OpenPublished(artifactName: sources.Artifact, key: sources.Key) : null;
                var last = (lease && (current is null)) ? sources.OpenLastBuild() : null;

                if (last is not null) {
                    Console.Error.WriteLine(value: $"puck: lease runs this worktree's last CLI build ({last.Key}) without building the changes since.");
                    build = last;
                } else {
                    build = current ?? await CliResolver.ResolveAsync(sources: sources, cancellationToken: cancel.Token);
                    sources.RememberBuild(key: build.Key);
                }
            } catch (CliLockedRestoreException) when (CliBootstrap.LocksRequested(args: args)) {
                Console.Error.WriteLine(value: "puck: NU1004 prevented a locked CLI build. Running the requested restore with the launcher's build helper.");
                return await CliBootstrap.RunAsync(args: args, checkout: checkout);
            } catch (CliBuildFailedException error) when (!populate && (error.Key is not null) && (sources?.OpenLastBuild() is { } previous)) {
                // Sources mid-edit must not take puck away (lease, search, the build that shows the errors): the MCP front
                // keeps serving its worker the same way.
                Console.Error.WriteLine(value: error.Recorded ? $"puck: {checkout} does not build its CLI: {error.FirstError}" : $"puck: {error.Message}");
                Console.Error.WriteLine(value: $"puck: running this worktree's last CLI build ({previous.Key}), which lacks the changes since. Fix the build to run current code.");
                build = previous;
            } finally {
                Console.CancelKeyPress -= handler;
            }

            using (build) {
                Console.CancelKeyPress += static (_, signal) => signal.Cancel = true;
                return (await Puck.Abstractions.ChildProcess.RunAsync(fileName: "dotnet", arguments: [build.Path, .. args], capture: false)).ExitCode;
            }
        } catch (OperationCanceledException) {
            return CliExit.Cancelled;
        } catch (LeaseProtocolException error) {
            Console.Error.WriteLine(value: CliResolver.HelperRefusal(error: error));
            return 2;
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or InvalidDataException) {
            Console.Error.WriteLine(value: $"puck: {error.Message}");
            return 2;
        }
    }
}
