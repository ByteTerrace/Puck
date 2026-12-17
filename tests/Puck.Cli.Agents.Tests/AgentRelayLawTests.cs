using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>The relay uses real Git history, prompts and run records. Only finding a CLI and starting a
/// supervisor are stand-ins. The law decides when each turn ends and what it says.</summary>
public sealed class AgentRelayLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void End(AgentRunStore store, string id, string stream = "first") => StandInLauncher.End(store: store, id: id, stream: stream);
    private static JsonObject Status(AgentAnswer answer) => StandInLauncher.Status(answer: answer);

    [Fact]
    public async Task A_relay_waits_for_the_turn_and_fires_once_with_the_finished_work() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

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
        Assert.Null(await runs.FireRelayAsync(id: "one", cancellationToken: Token));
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
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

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

    [Theory]
    [InlineData("first", "converged", true)]
    [InlineData("failed", "failed", false)]
    public async Task A_plan_relays_each_leg_only_while_the_leg_before_it_made_a_commit(string stream, string held, bool converged) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Make waits scriptable."), cancellationToken: Token));
        var asked = Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Note: "Keep stdout one JSON object.", TimeoutMinutes: 9, Extra: ["--flag"], Then: [new AgentLegSpec(Cli: "agy", Model: "m", Effort: "e"), new AgentLegSpec(Cli: "claude")]), cancellationToken: Token));
        var next = asked["relay"]!["next"]!;

        Assert.Equal(["agy:m:e", "claude"], next["then"]!.AsArray().Select(leg => leg!.GetValue<string>()));
        Assert.False(next["onlyIfChanged"]!.GetValue<bool>());
        checkout.Write(name: "file", text: "progress on stderr");
        checkout.Commit(message: "print wait progress on stderr");
        End(store: store, id: "one");
        var second = Status((await runs.FireRelayAsync(id: "one", cancellationToken: Token))!);

        Assert.Equal("two-agy", second["relay"]!["next"]!["id"]!.GetValue<string>());
        var planned = store.Relay(id: "two")!;

        Assert.Equal(("agy", "m", "e", "two-agy", true), (planned.Cli, planned.Model, planned.Effort, planned.Next, planned.WhenChanged));
        Assert.Equal([new AgentLegSpec(Cli: "claude")], planned.Then);
        Assert.Empty(planned.Extra);
        var baton = File.ReadAllText(path: store.PromptOf(id: "two", turn: 1));

        Assert.Contains("as run two.", baton);
        Assert.Contains(AgentCli.Codex.BatonHint!, baton);
        Assert.Contains("Keep stdout one JSON object.", baton);
        checkout.Write(name: "file", text: "parsed by json readers");
        checkout.Commit(message: "keep stdout one status object");
        End(store: store, id: "two");
        Status((await runs.FireRelayAsync(id: "two", cancellationToken: Token))!);
        var third = store.Run(id: "two-agy")!;

        Assert.Equal(("agy", "m", "e"), (third.Cli, third.Model, third.Effort));
        Assert.Empty(third.Extra);
        Assert.Equal(9, store.Turn(id: "two-agy", turn: 1)!.TimeoutMinutes);
        baton = File.ReadAllText(path: store.PromptOf(id: "two-agy", turn: 1));
        Assert.Contains("You are leg 3 of a relay, as run two-agy.", baton);
        Assert.Contains(AgentCli.Antigravity.BatonHint!, baton);
        Assert.Contains("Keep stdout one JSON object.", baton);
        Assert.Contains("keep stdout one status object", baton);
        Assert.Equal("two-agy-claude", store.Relay(id: "two-agy")!.Next);
        End(store: store, id: "two-agy", stream: stream);
        Assert.Null(await runs.FireRelayAsync(id: "two-agy", cancellationToken: Token));
        Assert.Null(store.Run(id: "two-agy-claude"));
        Assert.Equal(held, store.RelayHold(id: "two-agy")?.Reason);
        var status = (await runs.StatusAsync(id: "one", cancellationToken: Token))!;
        var relay = status["relay"]!;

        Assert.Equal(["one", "two", "two-agy"], relay["legs"]!.AsArray().Select(leg => leg!["id"]!.GetValue<string>()));
        Assert.Null(relay["next"]);
        Assert.Equal(held, relay["held"]!.GetValue<string>());
        Assert.Equal(converged, relay["converged"]!.GetValue<bool>());
        Assert.Null(await runs.FireRelayAsync(id: "two-agy", cancellationToken: Token));
    }

    [Fact]
    public async Task A_queued_relay_holds_a_failed_leg_even_after_it_committed() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover status."), cancellationToken: Token));
        Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        checkout.Write(name: "file", text: "partial");
        checkout.Commit(message: "partial change");
        End(store: store, id: "one", stream: "failed");
        Assert.Null(await runs.FireRelayAsync(id: "one", cancellationToken: Token));
        Assert.Null(store.Run(id: "two"));
        Assert.Equal("failed", store.RelayHold(id: "one")?.Reason);
    }

    [Fact]
    public async Task A_later_commit_in_the_worktree_cannot_restart_a_plan_or_undo_convergence() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");

        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover status."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Then: [new AgentLegSpec(Cli: "agy")]), cancellationToken: Token));
        File.WriteAllText(path: store.EventsOf(id: "two", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(store.TryWriteEnd(id: "two", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null, EndCommit: baseline)));
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "unrelated work");

        Assert.Null(await runs.FireRelayAsync(id: "two", cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "one", cancellationToken: Token))!["relay"]!;

        Assert.Null(store.Run(id: "two-agy"));
        Assert.Equal(0, relay["legs"]![1]!["commits"]!.GetValue<int>());
        Assert.Equal("converged", relay["held"]!.GetValue<string>());
        Assert.True(relay["converged"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_plan_without_a_commit_count_neither_fires_nor_claims_convergence() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: scratch.Worktree, Prompt: "Work outside Git."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Then: [new AgentLegSpec(Cli: "agy")]), cancellationToken: Token));
        End(store: store, id: "two");
        Assert.Null(await runs.FireRelayAsync(id: "two", cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "one", cancellationToken: Token))!["relay"]!;

        Assert.Null(store.Run(id: "two-agy"));
        Assert.Null(relay["legs"]![1]!["commits"]);
        Assert.Null(relay["next"]);
        Assert.Equal("unknown-commits", relay["held"]!.GetValue<string>());
        Assert.False(relay["converged"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_long_chain_keeps_its_first_goal_and_honors_the_callers_leg_bound() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        for (var number = 1; number <= 65; number++) {
            var id = $"leg-{number}";

            Assert.True(store.TryCreate(run: scratch.Run(id: id) with { RelayOf = ((number == 1) ? null : $"leg-{number - 1}") }));
            File.WriteAllText(path: store.PromptOf(id: id, turn: 1), contents: ((number == 1) ? "The original goal." : "A later baton."));
            End(store: store, id: id);
            if (number < 65) {
                Assert.True(store.TryWriteRelay(id: id, relay: new AgentRelayRecord(Next: $"leg-{number + 1}", Cli: "claude", Model: null, Effort: null, Note: null, TimeoutMinutes: null, Extra: [], RequestedUtc: DateTimeOffset.UtcNow)));
            }
        }
        Status(await runs.RelayAsync(id: "leg-65", request: new AgentRelayRequest(Cli: "codex", Id: "leg-66"), cancellationToken: Token));
        var baton = File.ReadAllText(path: store.PromptOf(id: "leg-66", turn: 1));

        Assert.Contains("You are leg 66", baton);
        Assert.Contains("The original goal.", baton);
        End(store: store, id: "leg-66");
        Status(await runs.RelayAsync(id: "leg-66", request: new AgentRelayRequest(Cli: "agy", Id: "leg-67", Cycle: true, MaxLegs: 66), cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "leg-1", cancellationToken: Token))!["relay"]!;

        Assert.Equal(66, relay["legs"]!.AsArray().Count);
        Assert.Equal("max-legs", relay["held"]!.GetValue<string>());
        Assert.Null(store.Run(id: "leg-67"));
    }

    [Fact]
    public async Task A_cycle_needs_a_bound_and_holds_at_its_most_legs() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover every verb."), cancellationToken: Token));
        End(store: store, id: "one");
        var unbounded = await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Cycle: true), cancellationToken: Token);

        Assert.Contains("--max-legs", unbounded.Refusal);
        Assert.Null(store.Relay(id: "one"));
        Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Cycle: true, MaxLegs: 3), cancellationToken: Token));
        Assert.NotNull(store.Turn(id: "two", turn: 1));
        Assert.Equal(("codex", "two-codex", true, true), (store.Relay(id: "two")!.Cli, store.Relay(id: "two")!.Next, store.Relay(id: "two")!.Cycle, store.Relay(id: "two")!.WhenChanged));
        checkout.Write(name: "file", text: "status covered");
        checkout.Commit(message: "cover status");
        End(store: store, id: "two");
        Status((await runs.FireRelayAsync(id: "two", cancellationToken: Token))!);
        checkout.Write(name: "file", text: "wait covered");
        checkout.Commit(message: "cover wait");
        End(store: store, id: "two-codex");
        Assert.Null(await runs.FireRelayAsync(id: "two-codex", cancellationToken: Token));
        Assert.Null(store.Run(id: "two-codex-codex"));
        var relay = (await runs.StatusAsync(id: "two-codex", cancellationToken: Token))!["relay"]!;

        Assert.Equal(3, relay["legs"]!.AsArray().Count);
        Assert.Equal("max-legs", relay["held"]!.GetValue<string>());
        Assert.False(relay["converged"]!.GetValue<bool>());
        Assert.Contains("ended: max-legs", AgentRuns.Describe(status: (await runs.StatusAsync(id: "two-codex", cancellationToken: Token))!));
    }

    [Theory]
    [InlineData("codex", "codex", null, null)]
    [InlineData("openai-codex:gpt", "codex", "gpt", null)]
    [InlineData("agy::high", "agy", null, "high")]
    [InlineData("claude:opus:max", "claude", "opus", "max")]
    public void A_plan_leg_reads_and_writes_as_cli_model_effort(string text, string cli, string? model, string? effort) {
        var leg = Assert.IsType<AgentLegSpec>(AgentLegSpec.Parse(text: text));

        Assert.Equal(new AgentLegSpec(Cli: cli, Model: model, Effort: effort), leg);
        Assert.Equal(leg, AgentLegSpec.Parse(text: leg.ToString()));
        Assert.Null(AgentLegSpec.Parse(text: "nope:model"));
    }
}
