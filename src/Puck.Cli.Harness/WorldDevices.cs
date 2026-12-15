namespace Puck.Cli;

/// <summary>
/// Reads what a running World's command line says about its devices, for the host's view of the processes already
/// running. A World this CLI starts passes <c>--devices none</c> unless the owner asked to play in it
/// (<see cref="WorldLaunchRequest.CommandLine"/>), so a press on the owner's pad never moves a test run.
/// </summary>
public static class WorldDevices {
    /// <summary>Whether a World started with these arguments opens a GPU device: it does unless it boots headless
    /// (<c>--headless</c> alone or followed by a value other than <c>false</c>) or is a test worker
    /// (<see cref="Puck.World.WorldTestWorker.IsWorkerFlag"/>), which boots every scenario headless.</summary>
    /// <param name="arguments">The World's command-line arguments.</param>
    /// <param name="start">The index of the first argument to read.</param>
    /// <returns><see langword="true"/> when the World opens a device.</returns>
    public static bool OpensDevice(IReadOnlyList<string> arguments, int start = 0) {
        var opens = true;
        var decided = false;

        for (var index = start; (index < arguments.Count); index++) {
            if (Puck.World.WorldTestWorker.IsWorkerFlag(argument: arguments[index])) { return false; }
            if (!decided && string.Equals(a: arguments[index], b: "--headless", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                decided = true;
                opens = (((index + 1) < arguments.Count) && string.Equals(a: arguments[index + 1], b: "false", comparisonType: StringComparison.OrdinalIgnoreCase));
            }
        }

        return opens;
    }
    /// <summary>What a World started with these arguments is, for the host's tracking of it: a test worker
    /// (<see cref="Puck.World.WorldTestWorker.IsWorkerFlag"/>) is a <see cref="HostStartKind.ReproduceReplica"/>, any other World that opens a device
    /// (<see cref="OpensDevice"/>) a <see cref="HostStartKind.WindowedWorld"/>, and the rest a
    /// <see cref="HostStartKind.HeadlessWorld"/>.</summary>
    /// <param name="arguments">The World's command-line arguments.</param>
    /// <param name="start">The index of the first argument to read.</param>
    /// <returns>The World's kind.</returns>
    public static HostStartKind StartKind(IReadOnlyList<string> arguments, int start = 0) {
        for (var index = start; (index < arguments.Count); index++) {
            if (Puck.World.WorldTestWorker.IsWorkerFlag(argument: arguments[index])) { return HostStartKind.ReproduceReplica; }
        }

        return (OpensDevice(arguments: arguments, start: start) ? HostStartKind.WindowedWorld : HostStartKind.HeadlessWorld);
    }
    /// <summary>Resolves the directory of the baked-mesh store a World booted with <c>--cache-dir</c> reads and fills.</summary>
    /// <param name="cacheRoot">The <c>--cache-dir</c> value, or <see langword="null"/> for the per-user store.</param>
    /// <returns>The writable store and optional player package directories.</returns>
    public static (string Writable, string? Package) MeshStore(string? cacheRoot) =>
        Puck.Launcher.Release.PlayerBuildLayout.MeshDirectories(cacheRoot, Puck.Abstractions.PuckUserDirectory.Resolve(name: "meshes"));
}
