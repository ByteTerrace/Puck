using Puck.Cli;
using Puck.Confinement;

// A published build pins itself first, so a helper building a miss names itself in the lease root's protocol record
// when it lives in a checkout store (never when it is a launcher's installed helper).
using var pin = CliResolver.PinRunningBuild(isHelper: out var isHelper);
CliRevision.ResolvedKey = pin?.Key;
CliRevision.LeaseSpeaker = ((pin is not null) && !isHelper)
    ? new CliLeaseSpeaker(Directory: Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory), LauncherProtocol: CliSources.Protocol)
    : null;
// Only the native PATH launcher delegates misses here. A package verification must execute the
// installed candidate, even when it runs inside a checkout containing different sources.
if ((args is ["--resolve-cli", ..]) && (Puck.SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory) is { } checkout)) {
    try {
        args = args[1..];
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
            sources = await CliSources.ReadAsync(checkout: checkout, cancellationToken: cancel.Token);
            // `puck lease` wraps the builds that make the edits current. Building the CLI first would queue every
            // edit's build for the lease twice, so a miss runs the worktree's last build.
            var lease = (args is ["lease", ..]);
            var current = lease ? sources.Store.OpenPublished(artifactName: CliSources.Entry, key: sources.Key) : null;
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
        } catch (CliBuildFailedException error) when ((error.Key is not null) && (sources?.OpenLastBuild() is { } previous)) {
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
// An installed CLI registers as a holder of its version before it loads anything else, so pruning never removes it.
if (!InstallRegistration.TryRegisterProcess(refusal: out var refusal)) {
    Console.Error.WriteLine(value: refusal);
    return 2;
}
// Before any verb owns storage: reading the platform's allocator installs mimalloc for the process, as a World does, so an
// offline bake's freed workspace goes back to the machine through the memory account's returns (MemoryAccount
// .ReturnThreadMemory) rather than staying in the system heap's per-thread arenas, which the account cannot reach.
_ = Puck.Memory.Allocator.Current;
WorldsRoot.Start();
return await PuckRootCommand.InvokeAsync(args: args);
