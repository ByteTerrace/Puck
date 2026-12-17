using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>Stands in for finding a CLI and starting its supervisor: every CLI is installed, and a launch records its turn
/// and a fresh heartbeat, so the turn reads running until <see cref="End"/> ends it with one of the recorded streams.</summary>
internal sealed class StandInLauncher(AgentRunStore store) : IAgentLauncher {
    public bool Installed(AgentCli cli) => true;
    public Task LaunchAsync(AgentRunRecord run, int turn, string? session, int? timeoutMinutes) {
        Assert.True(store.TryWriteTurn(id: run.Id, turn: new AgentTurnRecord(Turn: turn, CreatedUtc: DateTimeOffset.UtcNow,
            Session: session, TimeoutMinutes: timeoutMinutes, SupervisorId: int.MaxValue, SupervisorStartTicks: 0, Detached: true)));
        store.Beat(id: run.Id, turn: turn, at: DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    /// <summary>Ends a run's latest turn as its supervisor would: the CLI's recorded stream, then an exit.</summary>
    public static void End(AgentRunStore store, string id, string stream = "first") {
        var turn = store.LastTurn(id: id);

        File.WriteAllText(path: store.EventsOf(id: id, turn: turn), contents: AgentStreams.Text(cli: store.Run(id: id)!.Cli, name: stream));
        Assert.True(store.TryWriteEnd(id: id, turn: turn, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null)));
    }
    /// <summary>The status an answer holds, which must not be a refusal.</summary>
    public static JsonObject Status(AgentAnswer answer) {
        Assert.Null(answer.Refusal);
        return Assert.IsType<JsonObject>(answer.Status);
    }
}
