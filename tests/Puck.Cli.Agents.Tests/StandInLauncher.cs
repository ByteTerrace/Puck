using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>Stands in for finding a CLI and starting its supervisor: every CLI is installed, and a launch records a
/// supervisor and a fresh beat, so the turn reads running until <see cref="End"/> ends it with one of the recorded
/// streams.</summary>
internal sealed class StandInLauncher(AgentRunStore store, TimeProvider? clock = null) : IAgentLauncher {
    public bool Installed(AgentCli cli) => true;
    public Task LaunchAsync(AgentRunRecord run, int turn) {
        Assert.True(condition: store.TryOwnLaunch(id: run.Id, turn: turn, supervisor: true));
        store.WriteSummary(id: run.Id, summary: new AgentTurnSummary(BeatUtc: (clock ?? TimeProvider.System).GetUtcNow(), LastEventUtc: null, Reading: AgentTurnReading.Empty, Through: 0), turn: turn);
        Assert.True(condition: store.TryWriteSupervisor(id: run.Id, supervisor: new AgentSupervisorRecord(Build: "stand-in", Detached: true, ProcessId: int.MaxValue, StartTicks: 0), turn: turn));
        return Task.CompletedTask;
    }
    /// <summary>Ends a run's latest turn as its supervisor would: the CLI's recorded stream, then an exit.</summary>
    public static void End(AgentRunStore store, string id, string stream = "first", string? endCommit = null, TimeProvider? clock = null, bool converged = false) {
        var turn = store.LastTurn(id: id);

        File.WriteAllText(path: store.EventsOf(id: id, turn: turn), contents: AgentStreams.Text(cli: store.Run(id: id)!.Cli.Name, name: stream));
        Assert.True(condition: store.TryWriteEnd(id: id, turn: turn, end: new AgentEndRecord(Converged: converged, EndedUtc: (clock ?? TimeProvider.System).GetUtcNow(), Reason: AgentEndReason.Exited, ExitCode: 0, Detail: null, EndCommit: endCommit)));
    }
    /// <summary>The status an answer holds, which must not be a refusal.</summary>
    public static AgentStatus Status(AgentAnswer answer) {
        if (answer.Refused) { Assert.Fail(message: $"refused: {answer.Refusal}"); }
        return answer.Status;
    }
}
