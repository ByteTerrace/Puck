using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>The machine operations a run needs to start a turn.</summary>
public interface IAgentLauncher {
    bool Installed(AgentCli cli);
    Task LaunchAsync(AgentRunRecord run, int turn, string? session, int? timeoutMinutes);
}

internal sealed class AgentLauncher(AgentRunStore store) : IAgentLauncher {
    public bool Installed(AgentCli cli) {
        try { ChildProcess.FindExecutable(name: cli.Name); return true; } catch (FileNotFoundException) { return false; }
    }
    public async Task LaunchAsync(AgentRunRecord run, int turn, string? session, int? timeoutMinutes) {
        // A worker can be forcibly retired with Kill(entireProcessTree: true). Breaking away from a job
        // does not sever that parent chain. Wait for a short-lived launcher to start and record the
        // supervisor, then exit, so the supervisor is no longer in the worker's tree when we answer.
        var (executable, arguments) = Self(arguments: AgentSupervisor.Arguments(store: store, id: run.Id, turn: turn, session: session, timeoutMinutes: timeoutMinutes));
        var launch = await ChildProcess.RunAsync(arguments: [.. arguments, "--launch"], fileName: executable, input: string.Empty,
            workingDirectory: run.Worktree, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

        if (store.Turn(id: run.Id, turn: turn) is null) { throw new IOException(message: $"launcher exited {launch.ExitCode} without recording the turn: {launch.Stderr.Trim()}"); }
    }
    // This CLI, invoked again with other arguments from its private copy in the store (SupervisorCopy), under the dotnet
    // host that runs this process or the one on PATH.
    private (string Executable, string[] Arguments) Self(string[] arguments) {
        var host = Environment.ProcessPath;
        var dotnet = ((host is not null) && Path.GetFileNameWithoutExtension(path: host).Equals(value: "dotnet", comparisonType: StringComparison.OrdinalIgnoreCase)) ? host : ChildProcess.FindExecutable(name: "dotnet");

        return (dotnet, [Path.Combine(path1: SupervisorCopy(), path2: CliPaths.ToolAssembly), .. arguments]);
    }
    // A supervisor lives as long as its turn, hours at times, and holds every assembly it runs from: run from a build
    // output it would stop the next build replacing them, and run from the installed global tool it would stop the next
    // reinstall. So it runs from a private copy of this CLI in the store, made once for each build of it (named by its
    // entry assembly's size and time) and published whole by a rename, so a half copy is never run.
    private string SupervisorCopy() {
        var source = AppContext.BaseDirectory;
        var entry = new FileInfo(fileName: Path.Combine(path1: source, path2: CliPaths.ToolAssembly));
        var name = $"{entry.LastWriteTimeUtc.Ticks:x}-{entry.Length:x}";
        var copies = Path.Combine(path1: store.Root, path2: ".cli");
        var copy = Path.Combine(path1: copies, path2: name);

        if (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) { return copy; }
        Prune(copies: copies, keep: copy);
        // One adapter process can start several runs concurrently, including its first two on this build.
        var staging = Path.Combine(path1: copies, path2: $".{name}.{Guid.NewGuid():N}");

        CliFiles.CopyDirectory(destination: staging, intoEmpty: true, source: source);
        try {
            Directory.Move(destDirName: copy, sourceDirName: staging);
        } catch (IOException) when (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) {
            // Another launch published the same build first.
            Puck.Confinement.ConfinedDirectory.RemoveTree(path: staging);
        }
        return copy;
    }
    // Removes copies of older builds made more than CopyRetention ago: a supervisor still running from one may load an
    // assembly from it at any time, so a copy is kept while any turn could still be running from it.
    private static void Prune(string copies, string keep) {
        if (!Directory.Exists(path: copies)) { return; }
        foreach (var directory in new DirectoryInfo(path: copies).EnumerateDirectories()) {
            if (string.Equals(a: directory.FullName, b: Path.GetFullPath(path: keep), comparisonType: StringComparison.OrdinalIgnoreCase) || ((DateTime.UtcNow - directory.CreationTimeUtc) < CopyRetention)) { continue; }
            try { Puck.Confinement.ConfinedDirectory.RemoveTree(path: directory.FullName); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
    private static readonly TimeSpan CopyRetention = TimeSpan.FromDays(days: 3);
}
