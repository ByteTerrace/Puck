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

        Console.CancelKeyPress += handler;
        try {
            build = await CliResolver.ResolveAsync(checkout: checkout, cancellationToken: cancel.Token);
        } catch (CliLockedRestoreException) when (CliBootstrap.LocksRequested(args: args)) {
            Console.Error.WriteLine(value: "puck: NU1004 prevented a locked CLI build. Running the requested restore with the launcher's build helper.");
            return await CliBootstrap.RunAsync(args: args, checkout: checkout);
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
