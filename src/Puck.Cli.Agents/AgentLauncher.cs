using System.Globalization;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Agents;

/// <summary>The machine operations a run needs to start a turn.</summary>
public interface IAgentLauncher {
    /// <summary>Whether this machine has the CLI on its PATH.</summary>
    /// <param name="cli">The CLI.</param>
    /// <returns>Whether it is installed.</returns>
    bool Installed(AgentCli cli);
    /// <summary>Starts the supervisor of a claimed turn whose prompt is written, and returns once the supervisor is recorded.</summary>
    /// <param name="run">The run.</param>
    /// <param name="turn">The turn.</param>
    /// <returns>A task that completes once the supervisor is recorded.</returns>
    /// <exception cref="IOException">The supervisor did not start or was not recorded.</exception>
    Task LaunchAsync(AgentRunRecord run, int turn);
}

/// <summary>
/// Starts a turn's supervisor on this machine. A worker can be retired with its whole process tree, and breaking away from
/// a job does not sever that parent chain, so a short-lived launcher process starts and records the supervisor and exits,
/// leaving the supervisor in no caller's tree. The supervisor lives as long as its turn, hours at times, and holds every
/// assembly it runs from: run from a build output it would stop the next build replacing them, and run from the installed
/// tool it would stop the next reinstall. So it runs from a private copy of this CLI in the store, made once for each build
/// (named by its entry assembly's size and time) and published whole by a rename, so a half copy is never run. A copy is
/// removed only once no live turn runs from it.
/// </summary>
/// <param name="store">The run store, which holds the copies.</param>
/// <param name="turns">The turns' states, which say which copies are in use.</param>
internal sealed class AgentLauncher(AgentRunStore store, AgentTurns turns) : IAgentLauncher {
    public bool Installed(AgentCli cli) {
        try {
            ChildProcess.FindExecutable(name: cli.Name);
            return true;
        } catch (FileNotFoundException) {
            return false;
        }
    }
    public async Task LaunchAsync(AgentRunRecord run, int turn) {
        var host = Environment.ProcessPath;
        var dotnet = (((host is not null) && Path.GetFileNameWithoutExtension(path: host).Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: "dotnet"
        )) ? host : ChildProcess.FindExecutable(name: "dotnet"));
        var copy = SupervisorCopy(run: run, turn: turn);
        var launch = await ChildProcess.RunAsync(
            arguments: [Path.Combine(path1: copy, path2: CliPaths.ToolAssembly), .. AgentSupervisor.Arguments(id: run.Id, store: store, turn: turn), "--launch"],
            // A launcher ended mid-launch would leave a supervisor it never recorded: the launch is not the caller's to cancel.
            cancellationToken: CancellationToken.None,
            fileName: dotnet,
            input: string.Empty,
            workingDirectory: run.Worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (store.Supervisor(id: run.Id, turn: turn) is null) { throw new IOException(message: $"the launcher exited {launch.ExitCode} without recording the supervisor: {launch.Stderr.Trim()}"); }
    }

    // This build's private copy, made if it is missing. One process can start several runs at once, its first two on a new
    // build included, so each stages its own copy and the first rename publishes it.
    private string SupervisorCopy(AgentRunRecord run, int turn) {
        var source = AppContext.BaseDirectory;
        var entry = new FileInfo(fileName: Path.Combine(path1: source, path2: CliPaths.ToolAssembly));
        var build = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{entry.LastWriteTimeUtc.Ticks:x}-{entry.Length:x}");
        var copy = Path.Combine(path1: store.Builds, path2: build);

        if (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) { return copy; }
        Prune(keep: build, launching: (run.Id, turn));
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var staging = Path.Combine(
            path1: store.Builds,
            path2: string.Create(provider: CultureInfo.InvariantCulture, handler: $".{build}.{self.Id}-{AgentProcesses.StartTicksOf(process: self)}.{Guid.NewGuid():N}")
        );

        CliFiles.CopyDirectory(destination: staging, intoEmpty: true, source: source);
        try {
            Directory.Move(destDirName: copy, sourceDirName: staging);
        } catch (IOException) when (File.Exists(path: Path.Combine(path1: copy, path2: CliPaths.ToolAssembly))) {
            // Another launch published the same build first.
            ConfinedDirectory.RemoveTree(path: staging);
        }
        return copy;
    }
    // Removes the copies of other builds that no live turn runs from, and the staging copies whose writer is gone. A turn
    // still being launched names no copy yet, so while one other than this launch is, nothing is removed.
    private void Prune(string keep, (string Id, int Turn) launching) {
        if (!Directory.Exists(path: store.Builds)) { return; }
        HashSet<string> inUse = new(comparer: StringComparer.OrdinalIgnoreCase) { keep };

        foreach (var run in store.Runs()) {
            var turn = store.LastTurn(id: run.Id);

            if (((run.Id, turn) == launching) || !turns.IsRunning(run: run)) { continue; }
            if (store.Supervisor(id: run.Id, turn: turn)?.Build is not { } build) { return; }
            inUse.Add(item: build);
        }
        foreach (var directory in new DirectoryInfo(path: store.Builds).EnumerateDirectories()) {
            if (inUse.Contains(item: directory.Name) || IsStagedByLiveWriter(name: directory.Name)) { continue; }
            try {
                ConfinedDirectory.RemoveTree(path: directory.FullName);
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                // A copy some process still holds open stays for a later launch to remove.
            }
        }
    }
    // A staging copy is named .<build>.<process id>-<start ticks>.<guid> by the process copying it.
    private static bool IsStagedByLiveWriter(string name) {
        if (!name.StartsWith(value: '.')) { return false; }
        var parts = name.Split(separator: '.');

        return ((parts.Length == 4) && (parts[2].Split(separator: '-') is [var process, var ticks]) &&
            int.TryParse(provider: CultureInfo.InvariantCulture, result: out var processId, s: process) &&
            long.TryParse(provider: CultureInfo.InvariantCulture, result: out var startTicks, s: ticks) &&
            AgentProcesses.IsAlive(processId: processId, startTicks: startTicks));
    }
}
