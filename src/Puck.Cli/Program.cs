using Puck.Cli;
using Puck.Confinement;

// The native launcher delegates misses here. The NuGet tool can also bootstrap a checkout directly.
// Published applications, direct builds and children in the store execute without redispatch.
if (((args is ["--resolve-cli", ..]) || File.Exists(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "DotnetToolSettings.xml"))) &&
    (Puck.SourceTreeStamp.CheckoutAbove(start: Environment.CurrentDirectory) is { } checkout)) {
    try {
        if (args is ["--resolve-cli", ..]) { args = args[1..]; }
        using var build = await CliResolver.ResolveAsync(checkout: checkout);
        return (await Puck.Abstractions.ChildProcess.RunAsync(fileName: "dotnet", arguments: [build.Path, .. args], capture: false)).ExitCode;
    } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or InvalidDataException) {
        Console.Error.WriteLine(value: $"puck: {error.Message}");
        return 2;
    }
}
using var pin = CliResolver.PinRunningBuild();
CliRevision.ResolvedKey = pin?.Key;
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
