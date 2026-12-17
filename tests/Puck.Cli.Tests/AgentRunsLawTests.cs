using Puck.Cli.Agents;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class AgentRunsLawTests {
    [Fact]
    public async Task AReservedNameHasNoVisibleTurnAndAnUnknownCliCannotBeWaitedOnOrStopped() {
        using var directory = new TemporaryDirectory();
        var store = new AgentRunStore(root: directory.RootPath);
        var runs = new AgentRuns(store: store, clock: TimeProvider.System);
        var token = TestContext.Current.CancellationToken;
        var record = new AgentRunRecord(Id: "reserved", Cli: "claude", Worktree: directory.RootPath, Model: null, Effort: null,
            Extra: [], BaseCommit: null, CreatedUtc: DateTimeOffset.UnixEpoch, Machine: "host");

        Assert.True(store.TryCreate(run: record));
        Assert.True(store.TryCreate(run: record with { Id = "other", Cli = "unknown" }));
        Assert.True(store.TryWriteTurn(id: "other", turn: new AgentTurnRecord(Turn: 1, CreatedUtc: DateTimeOffset.UnixEpoch,
            Session: null, TimeoutMinutes: null, SupervisorId: 1, SupervisorStartTicks: 0, Detached: true)));
        Assert.Empty(await runs.ListAsync(running: false, cancellationToken: token));
        foreach (var id in new[] { "reserved", "other" }) {
            Assert.NotNull((await runs.WaitAsync(id: id, timeout: TimeSpan.Zero, cancellationToken: token)).Refusal);
            Assert.NotNull((await runs.StopAsync(id: id)).Refusal);
        }
        // A failed launch has an end record alone. It remains visible as failed, never as a lost turn zero.
        Assert.True(store.TryWriteEnd(id: record.Id, turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UnixEpoch,
            ExitCode: null, Reason: "not-started", Detail: "launch refused")));
        var brief = Assert.Single(await runs.ListAsync(running: false, cancellationToken: token));

        Assert.Equal("failed", brief["state"]!.GetValue<string>());
        Assert.Equal("launch refused", brief["error"]!.GetValue<string>());
        Assert.Equal(1, brief["turn"]!.GetValue<int>());
        Assert.False(brief.ContainsKey("files"));
    }
}
