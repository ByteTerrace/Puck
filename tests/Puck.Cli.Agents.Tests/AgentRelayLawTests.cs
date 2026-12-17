using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>The relay uses real Git history, prompts and run records. Only finding a CLI and starting a
/// supervisor are stand-ins. The law decides when each turn ends and what it says.</summary>
public sealed class AgentRelayLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Launcher(AgentRunStore store) : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public Task LaunchAsync(AgentRunRecord run, int turn, string? session, int? timeoutMinutes) {
            Assert.True(store.TryWriteTurn(id: run.Id, turn: new AgentTurnRecord(Turn: turn, CreatedUtc: DateTimeOffset.UtcNow,
                Session: session, TimeoutMinutes: timeoutMinutes, SupervisorId: int.MaxValue, SupervisorStartTicks: 0, Detached: true)));
            store.Beat(id: run.Id, turn: turn, at: DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        }
    }

    private static void End(AgentRunStore store, string id, string stream = "first") {
        var turn = store.LastTurn(id: id);

        File.WriteAllText(path: store.EventsOf(id: id, turn: turn), contents: AgentStreams.Text(cli: store.Run(id: id)!.Cli, name: stream));
        Assert.True(store.TryWriteEnd(id: id, turn: turn, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null)));
    }
    private static JsonObject Status(AgentAnswer answer) {
        Assert.Null(answer.Refusal);
        return Assert.IsType<JsonObject>(answer.Status);
    }

    [Fact]
    public async Task A_relay_waits_for_the_turn_and_fires_once_with_the_finished_work() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new Launcher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "before the goal");
        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Complete the parser."), cancellationToken: Token));
        var request = new AgentRelayRequest(Cli: "codex", Model: "model", Effort: "high", Id: "two", Note: "Try empty input.", TimeoutMinutes: 17, Extra: ["--flag", "two words"]);
        var asked = Status(await runs.RelayAsync(id: "one", request: request, cancellationToken: Token));

        Assert.Equal("one", asked["id"]!.GetValue<string>());
        Assert.Equal("two", store.Relay(id: "one")?.Next);
        Assert.Equal("two", asked["relay"]!["next"]!["id"]!.GetValue<string>());
        Assert.True(asked["relay"]!["next"]!["waiting"]!.GetValue<bool>());
        Assert.False(asked["relay"]!["converged"]!.GetValue<bool>());
        Assert.Null(store.Run(id: "two"));
        var duplicate = await runs.RelayAsync(id: "one", request: request with { Id = "other" }, cancellationToken: Token);

        Assert.Contains("already relayed to two", duplicate.Refusal);
        checkout.Write(name: "file", text: "parsed");
        var head = checkout.Commit(message: "parse a token");

        End(store: store, id: "one");
        var next = Status((await runs.FireRelayAsync(id: "one", cancellationToken: Token))!);

        Assert.Null(await runs.FireRelayAsync(id: "one", cancellationToken: Token));
        Assert.Equal("two", next["id"]!.GetValue<string>());
        Assert.Equal("one", next["relayOf"]!.GetValue<string>());
        var run = store.Run(id: "two")!;

        Assert.Equal(checkout.Root, run.Worktree);
        Assert.Equal(head, run.BaseCommit);
        Assert.Equal("codex", run.Cli);
        Assert.Equal(request.Model, run.Model);
        Assert.Equal(request.Effort, run.Effort);
        Assert.Equal(request.Extra, run.Extra);
        Assert.Equal(17, store.Turn(id: "two", turn: 1)!.TimeoutMinutes);
        var baton = File.ReadAllText(path: store.PromptOf(id: "two", turn: 1));

        Assert.Contains("Complete the parser.", baton);
        Assert.Contains(AgentCli.Claude.Read(lines: AgentStreams.Lines(cli: "claude", name: "first")).Message!, baton);
        Assert.Contains("parse a token", baton);
        Assert.DoesNotContain("before the goal", baton);
        Assert.Contains("Try empty input.", baton);
    }

    [Theory]
    [InlineData("first", false, true)]
    [InlineData("first", true, false)]
    [InlineData("failed", false, false)]
    public async Task Relaying_an_ended_turn_starts_at_once_and_only_a_successful_last_leg_with_zero_commits_converges(string stream, bool commit, bool converged) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new Launcher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Handle empty input."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Note: "Only for leg two."), cancellationToken: Token));
        Assert.NotNull(store.Turn(id: "two", turn: 1));
        checkout.Write(name: "file", text: "fixed");
        checkout.Commit(message: "handle empty input");
        End(store: store, id: "two");
        var source = Status(await runs.RelayAsync(id: "two", request: new AgentRelayRequest(Cli: "agy"), cancellationToken: Token));

        Assert.Equal("two", source["id"]!.GetValue<string>());
        Assert.Null(source["relay"]!["next"]);
        Assert.False(source["relay"]!["converged"]!.GetValue<bool>());
        var baton = File.ReadAllText(path: store.PromptOf(id: "two-agy", turn: 1));

        Assert.Contains("Handle empty input.", baton);
        Assert.DoesNotContain("Only for leg two.", baton);
        Assert.Contains(AgentCli.Codex.Read(lines: AgentStreams.Lines(cli: "codex", name: "first")).Message!, baton);
        if (commit) {
            checkout.Write(name: "test", text: "covered");
            checkout.Commit(message: "cover empty input");
        }
        End(store: store, id: "two-agy", stream: stream);
        var last = (await runs.StatusAsync(id: "two-agy", cancellationToken: Token))!;
        var first = (await runs.StatusAsync(id: "one", cancellationToken: Token))!;
        var relay = last["relay"]!;
        var legs = relay["legs"]!.AsArray();

        Assert.Equal("two", last["relayOf"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(first["relay"], relay));
        Assert.Equal(["one", "two", "two-agy"], legs.Select(leg => leg!["id"]!.GetValue<string>()));
        Assert.Equal([0, 1, commit ? 1 : 0], legs.Select(leg => leg!["commits"]!.GetValue<int>()));
        Assert.Equal(converged, relay["converged"]!.GetValue<bool>());
    }
}
