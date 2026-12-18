using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>The relay uses real Git history, prompts and run records. Only finding a CLI and starting a
/// supervisor are stand-ins. The law decides when each turn ends and what it says.</summary>
public sealed class AgentRelayLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void End(AgentRunStore store, string id, string stream = "first") => StandInLauncher.End(store: store, id: id, stream: stream);
    private static AgentStatus Status(AgentAnswer answer) => StandInLauncher.Status(answer: answer);
    // A relay's status by value: every leg with its CLI, state and commits, the pending leg, the hold and convergence.
    private static (string Legs, string? Next, AgentHoldReason? Held, bool Converged) Shape(AgentRelayStatus relay) =>
        (string.Join(separator: ", ", values: relay.Legs.Select(selector: static leg => $"{leg.Id}/{leg.Cli.Name}/{leg.State}/{leg.Commits}")), relay.Next?.Id, relay.Held, relay.Converged);

    [Fact]
    public async Task A_relay_waits_for_the_turn_and_fires_once_with_the_finished_work() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "before the goal");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Complete the parser."), cancellationToken: Token));
        var request = new AgentRelayRequest(Cli: "codex", Model: "model", Effort: "high", Id: "two", Note: "Try empty input.", TimeoutMinutes: 17, Extra: ["--flag", "two words"]);
        var asked = Status(answer: await runs.RelayAsync(id: "one", request: request, cancellationToken: Token));

        Assert.Equal(expected: "one", actual: asked.Id);
        Assert.Equal(expected: "two", actual: store.Relay(id: "one")?.Next);
        Assert.Equal(expected: "two", actual: asked.Relay?.Next?.Id);
        Assert.True(condition: asked.Relay?.Next?.Waiting);
        Assert.False(condition: asked.Relay?.Converged);
        Assert.Null(@object: await runs.SettleAsync(id: "one", cancellationToken: Token));
        Assert.Null(@object: store.Run(id: "two"));
        var duplicate = await runs.RelayAsync(id: "one", request: request with { Id = "other" }, cancellationToken: Token);

        Assert.Contains(expectedSubstring: "already relayed to two", actualString: duplicate.Refusal);
        checkout.Write(name: "file", text: "parsed");
        var head = checkout.Commit(message: "parse a token");

        End(store: store, id: "one");
        var next = Status(answer: (await runs.SettleAsync(id: "one", cancellationToken: Token))!);

        Assert.Null(@object: await runs.SettleAsync(id: "one", cancellationToken: Token));
        Assert.Equal(expected: "two", actual: next.Id);
        Assert.Equal(expected: "one", actual: next.RelayOf);
        var run = store.Run(id: "two")!;

        Assert.Equal(expected: checkout.Root, actual: run.Worktree);
        Assert.Equal(expected: head, actual: run.BaseCommit);
        Assert.Equal(expected: AgentCli.Codex, actual: run.Cli);
        Assert.Equal(expected: request.Model, actual: run.Model);
        Assert.Equal(expected: request.Effort, actual: run.Effort);
        Assert.Equal(expected: request.Extra, actual: run.Extra);
        Assert.Equal(expected: 17, actual: store.Turn(id: "two", turn: 1)!.TimeoutMinutes);
        var baton = File.ReadAllText(path: store.PromptOf(id: "two", turn: 1));

        Assert.Contains(actualString: baton, expectedSubstring: "Complete the parser.");
        Assert.Contains(expectedSubstring: AgentCli.Claude.Read(lines: AgentStreams.Lines(cli: "claude", name: "first")).Message!, actualString: baton);
        Assert.Contains(actualString: baton, expectedSubstring: "parse a token");
        Assert.DoesNotContain(actualString: baton, expectedSubstring: "before the goal");
        Assert.Contains(actualString: baton, expectedSubstring: "Try empty input.");
    }
    // relay --wait follows the work to the next leg: its status once its first turn is claimed; nothing, at once, for a run
    // that asked no relay or whose relay held.
    [Fact]
    public async Task The_next_leg_is_found_once_it_started_and_a_held_relay_has_none() {
        using var scratch = new ScratchStore();
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        // Far less than the next leg's launch allowance: a wait that finds nothing to wait for returns at once.
        bound.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 20));
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: scratch.Worktree, Prompt: "the goal"), cancellationToken: Token));
        Assert.Null(@object: await runs.NextLegAsync(id: "one", cancellationToken: bound.Token));
        End(store: store, id: "one");
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        // The store accepts a different case on Windows. The backlink always uses the recorded spelling.
        var next = await runs.NextLegAsync(id: (OperatingSystem.IsWindows() ? "ONE" : "one"), cancellationToken: bound.Token);

        Assert.Equal(expected: ("two", "one", AgentRunState.Running), actual: (next?.Id, next?.RelayOf, next?.State));
        Status(answer: await runs.RelayAsync(id: "two", request: new AgentRelayRequest(Cli: "agy", Id: "three"), cancellationToken: Token));
        End(id: "two", store: store, stream: "failed");
        Assert.Null(@object: await runs.SettleAsync(id: "two", cancellationToken: Token));
        Assert.Equal(expected: AgentHoldReason.Failed, actual: store.RelayHold(id: "two")?.Reason);
        Assert.Null(@object: await runs.NextLegAsync(id: "two", cancellationToken: bound.Token));
    }
    [InlineData("first", false, false)]
    [InlineData("first", true, false)]
    [InlineData("failed", false, false)]
    [Theory]
    public async Task Relaying_an_ended_turn_starts_at_once_and_commit_counts_alone_never_establish_convergence(string stream, bool commit, bool converged) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Handle empty input."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Note: "Only for leg two."), cancellationToken: Token));
        Assert.NotNull(@object: store.Turn(id: "two", turn: 1));
        checkout.Write(name: "file", text: "fixed");
        checkout.Commit(message: "handle empty input");
        End(store: store, id: "two");
        var source = Status(answer: await runs.RelayAsync(id: "two", request: new AgentRelayRequest(Cli: "agy"), cancellationToken: Token));

        Assert.Equal(expected: "two", actual: source.Id);
        Assert.Null(@object: source.Relay?.Next);
        Assert.False(condition: source.Relay?.Converged);
        var baton = File.ReadAllText(path: store.PromptOf(id: "two-agy", turn: 1));

        Assert.Contains(actualString: baton, expectedSubstring: "Handle empty input.");
        Assert.DoesNotContain(actualString: baton, expectedSubstring: "Only for leg two.");
        Assert.Contains(expectedSubstring: AgentCli.Codex.Read(lines: AgentStreams.Lines(cli: "codex", name: "first")).Message!, actualString: baton);
        if (commit) {
            checkout.Write(name: "test", text: "covered");
            checkout.Commit(message: "cover empty input");
        }
        End(id: "two-agy", store: store, stream: stream);
        var last = (await runs.StatusAsync(id: "two-agy", cancellationToken: Token))!;
        var first = (await runs.StatusAsync(id: "one", cancellationToken: Token))!;
        var relay = last.Relay!;

        Assert.Equal(expected: "two", actual: last.RelayOf);
        Assert.Equal(expected: Shape(relay: first.Relay!), actual: Shape(relay: relay));
        Assert.Equal(expected: ["one", "two", "two-agy"], actual: relay.Legs.Select(selector: leg => leg.Id));
        Assert.Equal(expected: [0, 1, (commit ? 1 : 0)], actual: relay.Legs.Select(selector: leg => leg.Commits));
        Assert.Equal(expected: converged, actual: relay.Converged);
    }
    [InlineData("first", AgentHoldReason.Converged, true)]
    [InlineData("failed", AgentHoldReason.Failed, false)]
    [Theory]
    public async Task An_explicit_convergence_or_a_failure_holds_the_plan(string stream, AgentHoldReason held, bool converged) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Make waits scriptable."), cancellationToken: Token));
        var asked = Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Note: "Keep stdout one JSON object.", TimeoutMinutes: 9, Extra: ["--flag"], Then: [new AgentLegSpec(Cli: AgentCli.Antigravity, Effort: "e", Model: "m"), new AgentLegSpec(Cli: AgentCli.Claude)]), cancellationToken: Token));
        var next = asked.Relay!.Next!;

        Assert.Equal(expected: ["agy:m:e", "claude"], actual: next.Then);
        checkout.Write(name: "file", text: "progress on stderr");
        checkout.Commit(message: "print wait progress on stderr");
        End(store: store, id: "one");
        var second = Status(answer: (await runs.SettleAsync(id: "one", cancellationToken: Token))!);

        Assert.Equal(expected: "two-agy", actual: second.Relay?.Next?.Id);
        var planned = store.Relay(id: "two")!;

        Assert.Equal(expected: (AgentCli.Antigravity, "m", "e", "two-agy"), actual: (planned.Cli, planned.Model, planned.Effort, planned.Next));
        Assert.Equal(expected: [new AgentLegSpec(Cli: AgentCli.Claude)], actual: planned.Then);
        Assert.Empty(collection: planned.Extra);
        var baton = File.ReadAllText(path: store.PromptOf(id: "two", turn: 1));

        Assert.Contains(actualString: baton, expectedSubstring: "as run two.");
        Assert.Contains(expectedSubstring: AgentCli.Codex.BatonHint!, actualString: baton);
        Assert.Contains(actualString: baton, expectedSubstring: "Keep stdout one JSON object.");
        checkout.Write(name: "file", text: "parsed by json readers");
        checkout.Commit(message: "keep stdout one status object");
        End(store: store, id: "two");
        Status(answer: (await runs.SettleAsync(id: "two", cancellationToken: Token))!);
        var third = store.Run(id: "two-agy")!;

        Assert.Equal(expected: (AgentCli.Antigravity, "m", "e"), actual: (third.Cli, third.Model, third.Effort));
        Assert.Empty(collection: third.Extra);
        Assert.Equal(expected: 9, actual: store.Turn(id: "two-agy", turn: 1)!.TimeoutMinutes);
        baton = File.ReadAllText(path: store.PromptOf(id: "two-agy", turn: 1));
        Assert.Contains(actualString: baton, expectedSubstring: "You are leg 3 of a relay, as run two-agy.");
        Assert.Contains(expectedSubstring: AgentCli.Antigravity.BatonHint!, actualString: baton);
        Assert.Contains(actualString: baton, expectedSubstring: "Keep stdout one JSON object.");
        Assert.Contains(actualString: baton, expectedSubstring: "keep stdout one status object");
        Assert.Equal(expected: "two-agy-claude", actual: store.Relay(id: "two-agy")!.Next);
        StandInLauncher.End(id: "two-agy", store: store, stream: stream, converged: converged);
        Assert.Null(@object: await runs.SettleAsync(id: "two-agy", cancellationToken: Token));
        Assert.Null(@object: store.Run(id: "two-agy-claude"));
        Assert.Equal(expected: held, actual: store.RelayHold(id: "two-agy")?.Reason);
        var status = (await runs.StatusAsync(id: "one", cancellationToken: Token))!;
        var relay = status.Relay!;

        Assert.Equal(expected: ["one", "two", "two-agy"], actual: relay.Legs.Select(selector: leg => leg.Id));
        Assert.Null(@object: relay.Next);
        Assert.Equal(expected: held, actual: relay.Held);
        Assert.Equal(expected: converged, actual: relay.Converged);
        Assert.Null(@object: await runs.SettleAsync(id: "two-agy", cancellationToken: Token));
    }
    // What an agent reads of a run before it takes over: every commit the run made, its subject whole, and how many files
    // it left uncommitted, untracked ones included.
    [Fact]
    public async Task A_full_status_names_the_runs_commits_and_counts_the_files_it_left_uncommitted() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Count."), cancellationToken: Token));
        checkout.Write(name: "file", text: "changed");
        checkout.Commit(message: "first\twith a tab");
        checkout.Write(name: "other", text: "x");
        checkout.Commit(message: "second");
        checkout.Write(name: "file", text: "left modified");
        checkout.Write(name: "untracked", text: "y");
        End(store: store, id: "one");
        var status = (await runs.StatusAsync(id: "one", cancellationToken: Token))!;

        Assert.Equal(expected: ["first\twith a tab", "second"], actual: status.Commits?.Select(selector: static commit => commit.Subject));
        Assert.Equal(expected: 2, actual: status.UncommittedFiles);
    }
    [Fact]
    public async Task A_queued_relay_holds_a_failed_leg_even_after_it_committed() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover status."), cancellationToken: Token));
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        checkout.Write(name: "file", text: "partial");
        checkout.Commit(message: "partial change");
        End(id: "one", store: store, stream: "failed");
        Assert.Null(@object: await runs.SettleAsync(id: "one", cancellationToken: Token));
        Assert.Null(@object: store.Run(id: "two"));
        Assert.Equal(expected: AgentHoldReason.Failed, actual: store.RelayHold(id: "one")?.Reason);
    }
    [Fact]
    public async Task A_later_commit_in_the_worktree_cannot_restart_a_plan_or_undo_convergence() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");

        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover status."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Then: [new AgentLegSpec(Cli: AgentCli.Antigravity)]), cancellationToken: Token));
        File.WriteAllText(path: store.EventsOf(id: "two", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(condition: store.TryWriteEnd(id: "two", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: AgentEndReason.Exited, ExitCode: 0, Detail: null, EndCommit: baseline, Converged: true)));
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "unrelated work");

        Assert.Null(@object: await runs.SettleAsync(id: "two", cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "one", cancellationToken: Token))!.Relay!;

        Assert.Null(@object: store.Run(id: "two-agy"));
        Assert.Equal(expected: 0, actual: relay.Legs[1].Commits);
        Assert.Equal(expected: AgentHoldReason.Converged, actual: relay.Held);
        Assert.True(condition: relay.Converged);
    }
    [Fact]
    public async Task A_plan_without_a_commit_count_still_advances() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: scratch.Worktree, Prompt: "Work outside Git."), cancellationToken: Token));
        End(store: store, id: "one");
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Then: [new AgentLegSpec(Cli: AgentCli.Antigravity)]), cancellationToken: Token));
        End(store: store, id: "two");
        Assert.NotNull(@object: await runs.SettleAsync(id: "two", cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "one", cancellationToken: Token))!.Relay!;

        Assert.NotNull(@object: store.Run(id: "two-agy"));
        Assert.Null(value: relay.Legs[1].Commits);
        Assert.Null(@object: relay.Next);
        Assert.Null(@object: relay.Held);
        Assert.False(condition: relay.Converged);
    }
    [Fact]
    public async Task A_long_chain_keeps_its_first_goal_and_honors_the_callers_leg_bound() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        for (var number = 1; (number <= 65); number++) {
            var id = $"leg-{number}";

            Assert.True(condition: store.TryCreate(run: scratch.Run(id: id) with { RelayOf = ((number == 1) ? null : $"leg-{(number - 1)}") }));
            Assert.True(condition: store.TryClaimTurn(id: id, turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Session: null, TimeoutMinutes: null, Turn: 1)));
            Assert.True(condition: store.TryWritePrompt(id: id, prompt: ((number == 1) ? "The original goal." : "A later baton."), turn: 1));
            End(store: store, id: id);
            if (number < 65) {
                Assert.True(condition: store.TryWriteRelay(id: id, relay: new AgentRelayRecord(Next: $"leg-{(number + 1)}", Cli: AgentCli.Claude, Model: null, Effort: null, Note: null, TimeoutMinutes: null, Extra: [], RequestedUtc: DateTimeOffset.UtcNow)));
            }
        }
        Status(answer: await runs.RelayAsync(id: "leg-65", request: new AgentRelayRequest(Cli: "codex", Id: "leg-66"), cancellationToken: Token));
        var baton = File.ReadAllText(path: store.PromptOf(id: "leg-66", turn: 1));

        Assert.Contains(actualString: baton, expectedSubstring: "You are leg 66");
        Assert.Contains(actualString: baton, expectedSubstring: "The original goal.");
        End(store: store, id: "leg-66");
        Status(answer: await runs.RelayAsync(id: "leg-66", request: new AgentRelayRequest(Cli: "agy", Id: "leg-67", Cycle: true, MaxLegs: 66), cancellationToken: Token));
        var relay = (await runs.StatusAsync(id: "leg-1", cancellationToken: Token))!.Relay!;

        Assert.Equal(expected: 66, actual: relay.Legs.Count);
        Assert.Equal(expected: AgentHoldReason.MaxLegs, actual: relay.Held);
        Assert.Null(@object: store.Run(id: "leg-67"));
    }
    [Fact]
    public async Task A_cycle_needs_a_bound_and_holds_at_its_most_legs() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Cover every verb."), cancellationToken: Token));
        End(store: store, id: "one");
        var unbounded = await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Cycle: true), cancellationToken: Token);

        Assert.Contains(expectedSubstring: "--max-legs", actualString: unbounded.Refusal);
        Assert.Null(@object: store.Relay(id: "one"));
        Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Cycle: true, MaxLegs: 3), cancellationToken: Token));
        Assert.NotNull(@object: store.Turn(id: "two", turn: 1));
        Assert.Equal(expected: (AgentCli.Codex, "two-codex", true), actual: (store.Relay(id: "two")!.Cli, store.Relay(id: "two")!.Next, store.Relay(id: "two")!.Cycle));
        checkout.Write(name: "file", text: "status covered");
        checkout.Commit(message: "cover status");
        End(store: store, id: "two");
        Status(answer: (await runs.SettleAsync(id: "two", cancellationToken: Token))!);
        checkout.Write(name: "file", text: "wait covered");
        checkout.Commit(message: "cover wait");
        End(store: store, id: "two-codex");
        Assert.Null(@object: await runs.SettleAsync(id: "two-codex", cancellationToken: Token));
        Assert.Null(@object: store.Run(id: "two-codex-codex"));
        var relay = (await runs.StatusAsync(id: "two-codex", cancellationToken: Token))!.Relay!;

        Assert.Equal(expected: 3, actual: relay.Legs.Count);
        Assert.Equal(expected: AgentHoldReason.MaxLegs, actual: relay.Held);
        Assert.False(condition: relay.Converged);
        Assert.Contains(expectedSubstring: "ended: max-legs", actualString: AgentText.Describe(status: (await runs.StatusAsync(id: "two-codex", cancellationToken: Token))!));
    }
    [InlineData("codex", "codex", null, null)]
    [InlineData("openai-codex:gpt", "codex", "gpt", null)]
    [InlineData("agy::high", "agy", null, "high")]
    [InlineData("claude:opus:max", "claude", "opus", "max")]
    [Theory]
    public void A_plan_leg_reads_and_writes_as_cli_model_effort(string text, string cli, string? model, string? effort) {
        var leg = Assert.IsType<AgentLegSpec>(@object: AgentLegSpec.Parse(text: text));

        Assert.Equal(expected: new AgentLegSpec(Cli: AgentStreams.Cli(cli: cli), Model: model, Effort: effort), actual: leg);
        Assert.Equal(expected: leg, actual: AgentLegSpec.Parse(text: leg.ToString()));
        Assert.Null(@object: AgentLegSpec.Parse(text: "nope:model"));
    }
}
