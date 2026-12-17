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
    // Keep the caller's build. The supervisor takes its own read lease before the launcher exits.
    private static (string Executable, string[] Arguments) Self(string[] arguments) {
        var host = Environment.ProcessPath;
        var dotnet = ((host is not null) && Path.GetFileNameWithoutExtension(path: host).Equals(value: "dotnet", comparisonType: StringComparison.OrdinalIgnoreCase)) ? host : ChildProcess.FindExecutable(name: "dotnet");

        return (dotnet, [CliPaths.Tool, .. arguments]);
    }
}
