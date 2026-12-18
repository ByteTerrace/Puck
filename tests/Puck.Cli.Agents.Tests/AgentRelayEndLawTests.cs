using System.Text.Json;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: a turn the provider refused for its account (a usage, rate or quota limit, or no capacity)
/// reads <c>exhausted</c>, from the CLI's own failure events or its standard error and never from what the agent says; a
/// relay fired as its turn ends goes on only from a leg that succeeded, an exhausted leg failing over to another CLI and
/// holding for its own, any other end holding the relay with that end as its reason (so a failed leg is never taken for a
/// converged one), a stopped, lost or never-started leg and a next leg refused before it starts included, so every request
/// ends fired or held; and a held relay can be asked again, which fires whatever the leg's end. The exhaustion streams here
/// are SYNTHETIC, written in each CLI's failure shape: no real refusal has been recorded. These laws start no CLI.</summary>
public sealed class AgentRelayEndLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The supervisor wrote the end but has yet to settle the queued request. A continuation must never
    // supply the outcome for a request made on the preceding turn.
    [Fact]
    public async Task Send_settles_a_failed_turn_before_continuing_its_session() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        scratch.Claim(id: "source", turn: 1);
        Relay(cli: "codex", id: "source", store: store);
        StandInLauncher.End(id: "source", store: store, stream: "failed");

        var resumed = StandInLauncher.Status(answer: await runs.SendAsync(cancellationToken: Token, id: "source", prompt: "Retry."));

        Assert.Equal(expected: 2, actual: resumed.Turn);
        Assert.Equal(expected: AgentHoldReason.Failed, actual: resumed.Relay?.Held);
        StandInLauncher.End(id: "source", store: store);
        Assert.Null(@object: await runs.SettleAsync(cancellationToken: Token, id: "source"));
        Assert.Null(@object: store.Run(id: "source-codex"));
    }
    [Fact]
    public async Task Send_cannot_overtake_a_hand_off_or_share_the_chain_with_another_writer() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        scratch.Claim(id: "source", turn: 1);
        Relay(cli: "codex", id: "source", store: store);
        StandInLauncher.End(id: "source", store: store);

        var refused = await runs.SendAsync(cancellationToken: Token, id: "source", prompt: "Continue.");

        Assert.Contains(expectedSubstring: "source-codex", actualString: refused.Refusal);
        Assert.Null(@object: store.Turn(id: "source", turn: 2));
        Assert.Equal(expected: "source-codex", actual: Assert.Single(collection: runs.List(running: true, cancellationToken: Token)).Id);
        StandInLauncher.End(id: "source-codex", store: store);

        // Once the chain is idle either session can resume, but the other must wait. Even a new relay
        // from its tail cannot launch while an earlier leg is working again.
        var resumed = StandInLauncher.Status(answer: await runs.SendAsync(cancellationToken: Token, id: "source", prompt: "Continue."));

        Assert.Equal(expected: 2, actual: resumed.Turn);
        Assert.Contains(expectedSubstring: "source", actualString: (await runs.SendAsync(cancellationToken: Token, id: "source-codex", prompt: "Wait.")).Refusal);
        var another = await runs.RelayAsync(cancellationToken: Token, id: "source-codex", request: new AgentRelayRequest(Cli: "agy"));

        Assert.Contains(expectedSubstring: "source", actualString: another.Refusal);
        Assert.Null(@object: store.Relay(id: "source-codex"));
        Assert.Equal(expected: "source", actual: Assert.Single(collection: runs.List(running: true, cancellationToken: Token)).Id);
    }
    [Fact]
    public async Task Two_callers_continuing_different_legs_compete_for_one_chain() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;

        AgentRuns Caller() => new(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);
        scratch.Claim(id: "first", turn: 1);
        StandInLauncher.End(id: "first", store: store);
        StandInLauncher.Status(answer: await Caller().RelayAsync(cancellationToken: Token, id: "first", request: new AgentRelayRequest(Cli: "codex", Id: "last")));
        StandInLauncher.End(id: "last", store: store);

        Task<AgentAnswer> first;
        Task<AgentAnswer> last;

        using (var gate = Puck.Abstractions.FileLock.TryAcquire(path: store.FileOf(id: "first", name: "relay.lock"))) {
            Assert.NotNull(@object: gate);
            first = Caller().SendAsync(cancellationToken: Token, id: "first", prompt: "Go.");
            last = Caller().SendAsync(cancellationToken: Token, id: "last", prompt: "Go.");
            Assert.False(condition: first.IsCompleted);
            Assert.False(condition: last.IsCompleted);
            Assert.Empty(collection: Caller().List(cancellationToken: Token, running: true));
        }
        var answers = await Task.WhenAll(first, last).WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 10), cancellationToken: Token);
        var winner = Assert.Single(collection: Caller().List(cancellationToken: Token, running: true));

        Assert.Equal(expected: 2, actual: winner.Turn);
        Assert.Equal(expected: winner.Id, actual: Assert.Single(collection: answers, predicate: static answer => !answer.Refused).Status?.Id);
        Assert.Contains(expectedSubstring: winner.Id, actualString: Assert.Single(collection: answers, predicate: static answer => answer.Refused).Refusal);
    }
    [Fact]
    public async Task A_name_taken_while_a_relay_waits_is_not_a_successor_and_the_owner_can_retry() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        scratch.Claim(id: "source", turn: 1);
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "source", request: new AgentRelayRequest(Cli: "codex", Id: "taken")));

        scratch.Claim(id: "taken", turn: 1);
        var waiting = await runs.StatusAsync(cancellationToken: Token, id: "source");

        Assert.Equal(expected: "taken", actual: waiting?.Relay?.Next?.Id);
        StandInLauncher.End(id: "source", store: store);
        var refused = await runs.SettleAsync(cancellationToken: Token, id: "source");

        Assert.Contains(expectedSubstring: "already exists", actualString: refused?.Refusal);
        Assert.Equal(expected: AgentHoldReason.NotStarted, actual: store.RelayHold(id: "source")?.Reason);
        Assert.Null(@object: store.Run(id: "taken")?.RelayOf);
        var retried = StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "source", request: new AgentRelayRequest(Cli: "codex", Id: "next")));

        Assert.Equal(expected: ["source", "next"], actual: Assert.IsType<AgentRelayStatus>(@object: retried.Relay).Legs.Select(selector: static leg => leg.Id));
    }

    // A run of one turn that ended (exited) with the given event lines and standard error.
    private static void Ended(ScratchStore scratch, string id, string cli, string[] events, string stderr = "", int exitCode = 1, AgentEndReason reason = AgentEndReason.Exited) {
        scratch.Claim(cli: cli, id: id, supervisor: (1, 1), turn: 1);
        scratch.Events(id: id, lines: events, turn: 1);
        File.WriteAllText(path: scratch.Store.ErrorsOf(id: id, turn: 1), contents: stderr);
        scratch.End(exitCode: exitCode, id: id, reason: reason, turn: 1);
    }
    private static async Task<AgentRunState?> StateAsync(AgentRuns runs, string id) => (await runs.StatusAsync(cancellationToken: Token, id: id))?.State;
    private static void Relay(AgentRunStore store, string id, string cli) =>
        Assert.True(condition: store.TryWriteRelay(id: id, relay: new AgentRelayRecord(Cli: AgentStreams.Cli(cli: cli), Effort: null, Extra: [], Model: null, Next: $"{id}-{cli}", Note: null, RequestedUtc: DateTimeOffset.UtcNow, TimeoutMinutes: null)));

    public static TheoryData<string, string[], string> Refusals => new() {
        { "claude", ["{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"api_error_status\":429,\"result\":\"API Error: 429 too many requests\",\"session_id\":\"s\"}"], "" },
        { "claude", ["{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"rejected\",\"rateLimitType\":\"five_hour\"}}", "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"Claude AI usage limit reached\",\"session_id\":\"s\"}"], "" },
        { "codex", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}", "{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit. Try again later.\"}}"], "" },
        { "agy", ["{\"event\":\"result\",\"result\":{\"conversation_id\":\"c\",\"status\":\"ERROR\",\"error\":\"RESOURCE_EXHAUSTED: third-party quota reached\"}}"], "" },
        // Nothing in the stream, the refusal only on standard error.
        { "codex", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}"], "Error: stream error: Selected model is at capacity. Please try a different model." },
    };

    [MemberData(memberName: nameof(Refusals))]
    [Theory]
    public async Task A_turn_the_provider_refused_for_its_account_is_exhausted(string cli, string[] events, string stderr) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Ended(cli: cli, events: events, id: "lane", scratch: scratch, stderr: stderr);
        var status = await runs.StatusAsync(cancellationToken: Token, id: "lane");

        Assert.Equal(expected: AgentRunState.Exhausted, actual: status?.State);
        Assert.StartsWith(actualString: status?.Error, expectedStartString: "the provider refused the turn for its account: ", comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public async Task What_an_agent_says_about_rate_limits_is_no_refusal() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        // A turn that succeeded, its agent having written about a rate limiter.
        Ended(cli: "claude", events: ["{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"Added a rate limit and a quota check to the API client.\",\"session_id\":\"s\"}"], exitCode: 0, id: "said", scratch: scratch);
        // A turn that failed for a reason of its own.
        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"the build failed: CS0246\"}}"], id: "broke", scratch: scratch);
        Assert.Equal(expected: AgentRunState.Succeeded, actual: await StateAsync(id: "said", runs: runs));
        Assert.Equal(expected: AgentRunState.Failed, actual: await StateAsync(id: "broke", runs: runs));
    }
    [InlineData("context limit exceeded")]
    [InlineData("retry limit reached")]
    [InlineData("disk quota exceeded")]
    [Theory]
    public async Task A_local_limit_is_a_failure_and_cannot_start_the_next_CLI(string error) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: [], id: "leg", scratch: scratch, stderr: error);
        Relay(cli: "claude", id: "leg", store: scratch.Store);
        Assert.Null(@object: await runs.SettleAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal(expected: AgentHoldReason.Failed, actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Null(@object: scratch.Store.Run(id: "leg-claude"));
    }

    public static TheoryData<string, string, string[], AgentEndReason, AgentHoldReason> Holds => new() {
        // The recorded generation failure exhausted retries without exhausting the account.
        { "agy", "codex", AgentStreams.Lines(cli: "agy", name: "retries"), AgentEndReason.Exited, AgentHoldReason.Failed },
        // A leg that failed, whatever it committed, holds its plan as failed: it is never a convergence.
        { "claude", "codex", ["{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"result\":\"tool error\",\"session_id\":\"s\"}"], AgentEndReason.Exited, AgentHoldReason.Failed },
        { "codex", "claude", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}"], AgentEndReason.TimedOut, AgentHoldReason.TimedOut },
        // An exhausted leg whose next leg runs on the same CLI holds: the account that ran out is the one it would use.
        { "codex", "codex", ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit.\"}}"], AgentEndReason.Exited, AgentHoldReason.Exhausted },
    };

    [MemberData(memberName: nameof(Holds))]
    [Theory]
    public async Task A_relay_fired_as_its_turn_ends_holds_unless_the_leg_succeeded(string cli, string next, string[] events, AgentEndReason reason, AgentHoldReason held) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Ended(cli: cli, events: events, id: "leg", reason: reason, scratch: scratch);
        Relay(cli: next, id: "leg", store: scratch.Store);
        Assert.Null(@object: await runs.SettleAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal(expected: held, actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Null(@object: scratch.Store.Run(id: $"leg-{next}"));
        var relay = (await runs.StatusAsync(cancellationToken: Token, id: "leg"))?.Relay;

        Assert.Equal(expected: held, actual: relay?.Held);
        Assert.False(condition: relay?.Converged);
    }
    [Fact]
    public async Task An_exhausted_leg_hands_its_work_to_another_CLI() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"Rate limit reached for gpt-6.3-astra.\"}}"], id: "leg", scratch: scratch);
        Relay(cli: "claude", id: "leg", store: scratch.Store);
        var next = StandInLauncher.Status(answer: (await runs.SettleAsync(cancellationToken: Token, id: "leg"))!);

        Assert.Null(@object: scratch.Store.RelayHold(id: "leg"));
        Assert.Equal(expected: "leg-claude", actual: next.Id);
        Assert.Equal(expected: "leg", actual: next.RelayOf);
        // The next agent reads why its predecessor stopped, and the relay is whole seen from its last leg too.
        Assert.Contains(expectedSubstring: "The previous leg did not finish: its provider refused it for its account (Rate limit reached for gpt-6.3-astra.).", actualString: File.ReadAllText(path: scratch.Store.PromptOf(id: "leg-claude", turn: 1)));
        Assert.Equal(expected: ["leg", "leg-claude"], actual: (await runs.StatusAsync(cancellationToken: Token, id: "leg-claude"))?.Relay?.Legs.Select(selector: static leg => leg.Id));
    }
    [Fact]
    public async Task A_held_relay_can_be_asked_again_and_then_fires_whatever_the_leg_ended() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit.\"}}"], id: "leg", scratch: scratch);
        Relay(cli: "codex", id: "leg", store: scratch.Store);
        Assert.Null(@object: await runs.SettleAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal(expected: AgentHoldReason.Exhausted, actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        var invalid = await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Cycle: true));

        Assert.Contains(expectedSubstring: "--max-legs", actualString: invalid.Refusal);
        Assert.Equal(expected: AgentHoldReason.Exhausted, actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Equal(expected: "leg-codex", actual: scratch.Store.Relay(id: "leg")?.Next);
        // The owner switched accounts and asks again: the old relay is kept aside, the new one is tried at once.
        var status = StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Note: "Continue.")));

        Assert.True(condition: File.Exists(path: scratch.Store.FileOf(id: "leg", name: "relay.1.json")));
        Assert.True(condition: File.Exists(path: scratch.Store.FileOf(id: "leg", name: "relay.1.held.json")));
        Assert.Null(@object: scratch.Store.RelayHold(id: "leg"));
        Assert.Equal(expected: AgentRunState.Exhausted, actual: status.State);
        Assert.Equal(expected: "leg-codex", actual: status.Relay?.Legs[1].Id);
        Assert.NotNull(@object: scratch.Store.Turn(id: "leg-codex", turn: 1));
        // A relay not held is still asked only once.
        var again = await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "agy"));

        Assert.Contains(expectedSubstring: "already relayed", actualString: again.Refusal);
    }
    // Every queued request ends fired or held: one that nothing would ever fire must be one a caller can ask again.
    [Fact]
    public async Task A_stopped_leg_holds_its_queued_relay_and_a_new_request_fires_at_once() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));

        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "leg", Prompt: "the goal", Worktree: scratch.Worktree)));
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Then: [new AgentLegSpec(Cli: AgentCli.Antigravity)])));
        // The caller judged a long quiet a stuck agent and stopped it.
        var stopped = StandInLauncher.Status(answer: await runs.StopAsync(cancellationToken: Token, id: "leg"));
        var relay = stopped.Relay!;

        Assert.Equal(expected: AgentRunState.Stopped, actual: stopped.State);
        Assert.Equal(expected: AgentHoldReason.Stopped, actual: store.RelayHold(id: "leg")?.Reason);
        Assert.Null(@object: relay.Next);
        Assert.Equal(expected: AgentHoldReason.Stopped, actual: relay.Held);
        Assert.False(condition: relay.Converged);
        Assert.Null(@object: store.Run(id: "leg-codex"));
        var source = StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "agy", Note: "The last leg stalled in the build.")));

        Assert.Equal(expected: "leg-agy", actual: source.Relay?.Legs[1].Id);
        Assert.Equal(expected: "leg", actual: store.Run(id: "leg-agy")?.RelayOf);
        Assert.Contains(expectedSubstring: "The last leg stalled in the build.", actualString: File.ReadAllText(path: store.PromptOf(id: "leg-agy", turn: 1)));
        Assert.Equal(expected: "stopped", actual: ArchivedHold(id: "leg", store: store));
    }
    [Fact]
    public async Task A_lost_leg_holds_its_queued_relay_when_asked_again() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));

        // The machine restarted mid-turn: a supervisor record, no supervisor alive, no beat and no end.
        scratch.Claim(id: "leg", supervisor: (int.MaxValue, 1), turn: 1);
        Relay(cli: "codex", id: "leg", store: store);
        Assert.Equal(expected: AgentRunState.Lost, actual: await StateAsync(id: "leg", runs: runs));
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "agy")));

        Assert.Equal(expected: "lost", actual: ArchivedHold(id: "leg", store: store));
        Assert.NotNull(@object: store.Turn(id: "leg-agy", turn: 1));
        Assert.Null(@object: store.Run(id: "leg-codex"));
    }
    [Fact]
    public async Task A_next_leg_refused_before_it_starts_holds_the_relay_as_not_started() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));
        var gone = Path.Combine(path1: scratch.Worktree, path2: "removed");

        // The worktree the next leg would work in was removed after the leg ended.
        Assert.True(condition: store.TryCreate(run: scratch.Run(id: "moved") with { Worktree = gone }));
        Assert.True(condition: store.TryClaimTurn(id: "moved", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Session: null, TimeoutMinutes: null, Turn: 1)));
        Assert.True(condition: store.TryWritePrompt(id: "moved", prompt: "the goal", turn: 1));
        StandInLauncher.End(store: store, id: "moved");
        var refused = await runs.RelayAsync(cancellationToken: Token, id: "moved", request: new AgentRelayRequest(Cli: "codex"));

        Assert.Contains(expectedSubstring: "does not exist", actualString: refused.Refusal);
        Assert.Equal(expected: AgentHoldReason.NotStarted, actual: store.RelayHold(id: "moved")?.Reason);
        Directory.CreateDirectory(path: gone);
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "moved", request: new AgentRelayRequest(Cli: "codex")));
        Assert.Equal(expected: "moved", actual: store.Run(id: "moved-codex")?.RelayOf);
    }
    [Fact]
    public async Task A_next_leg_whose_supervisor_never_started_holds_its_own_plan_as_failed() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));
        var failing = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new FailingLauncher());

        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "leg", Prompt: "the goal", Worktree: scratch.Worktree)));
        StandInLauncher.End(store: store, id: "leg");
        var source = StandInLauncher.Status(answer: await failing.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Then: [new AgentLegSpec(Cli: AgentCli.Antigravity)])));
        var relay = source.Relay!;

        Assert.Equal(expected: AgentRunState.Failed, actual: relay.Legs[1].State);
        Assert.Equal(expected: AgentHoldReason.Failed, actual: relay.Held);
        Assert.Null(@object: relay.Next);
        // Another CLI can take the work over from the leg that never ran.
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "leg-codex", request: new AgentRelayRequest(Cli: "agy")));
        Assert.NotNull(@object: store.Turn(id: "leg-codex-agy", turn: 1));
    }

    private sealed class FailingLauncher : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public Task LaunchAsync(AgentRunRecord run, int turn) => throw new IOException(message: "no supervisor for this law");
    }

    // The reason of the first hold a replacement request archived.
    private static string? ArchivedHold(AgentRunStore store, string id) {
        using var hold = JsonDocument.Parse(json: File.ReadAllText(path: store.FileOf(id: id, name: "relay.1.held.json")));

        return hold.RootElement.GetProperty(propertyName: "reason").GetString();
    }
}
