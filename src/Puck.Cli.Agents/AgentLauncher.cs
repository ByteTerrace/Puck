using Puck.Abstractions;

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
/// leaving the supervisor in no caller's tree. Each process pins the same published CLI build before its parent releases it.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="clock">The clock bounding the hand-off to the detached supervisor.</param>
internal sealed class AgentLauncher(AgentRunStore store, TimeProvider clock) : IAgentLauncher {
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
        var launch = await ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, .. AgentSupervisor.Arguments(id: run.Id, store: store, turn: turn), "--launch"],
            // A launcher ended mid-launch would leave a supervisor it never recorded: the launch is not the caller's to cancel.
            cancellationToken: CancellationToken.None,
            fileName: dotnet,
            input: string.Empty,
            workingDirectory: run.Worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (store.Supervisor(id: run.Id, turn: turn) is not { } supervisor) {
            throw new IOException(message: $"the launcher exited {launch.ExitCode} without recording the supervisor: {launch.Stderr.Trim()}");
        }

        // A PID only proves the process was created. Its first action after pinning the build is opening
        // this turn's log. Keep our pin through that gap, even when the caller is itself a retiring worker.
        var log = store.SupervisorLogOf(id: run.Id, turn: turn);
        var start = clock.GetTimestamp();

        while (!File.Exists(path: log)) {
            if (!AgentProcesses.IsAlive(processId: supervisor.ProcessId, startTicks: supervisor.StartTicks) ||
                (clock.GetElapsedTime(startingTimestamp: start) >= AgentRuns.LaunchGrace)) {
                if (File.Exists(path: log) || (store.End(id: run.Id, turn: turn) is not null)) { return; }
                throw new IOException(message: $"supervisor {supervisor.ProcessId} did not open {log}.");
            }
            await Task.Delay(delay: TimeSpan.FromMilliseconds(milliseconds: 25), timeProvider: clock, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
        }
    }
}
