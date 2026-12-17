using System.Text.Json.Nodes;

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

    // A run of one turn that ended (exited) with the given event lines and standard error.
    private static void Ended(ScratchStore scratch, string id, string cli, string[] events, string stderr = "", int exitCode = 1, string reason = "exited") {
        var store = scratch.Store;

        Assert.True(condition: store.TryCreate(run: scratch.Run(cli: cli, id: id)));
        File.WriteAllText(path: store.PromptOf(id: id, turn: 1), contents: "the goal");
        Assert.True(condition: store.TryWriteTurn(id: id, turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Detached: true, Session: null, SupervisorId: 1, SupervisorStartTicks: 1, TimeoutMinutes: null, Turn: 1)));
        File.WriteAllText(path: store.EventsOf(id: id, turn: 1), contents: (string.Join(separator: '\n', values: events) + "\n"));
        File.WriteAllText(path: store.ErrorsOf(id: id, turn: 1), contents: stderr);
        Assert.True(condition: store.TryWriteEnd(end: new AgentEndRecord(Detail: null, EndedUtc: DateTimeOffset.UtcNow, ExitCode: exitCode, Reason: reason), id: id, turn: 1));
    }
    private static async Task<string?> StateAsync(AgentRuns runs, string id) => (await runs.StatusAsync(cancellationToken: Token, id: id))?["state"]?.GetValue<string>();
    private static void Relay(AgentRunStore store, string id, string cli, bool whenChanged = true) =>
        Assert.True(condition: store.TryWriteRelay(id: id, relay: new AgentRelayRecord(Cli: cli, Effort: null, Extra: [], Model: null, Next: $"{id}-{cli}", Note: null, RequestedUtc: DateTimeOffset.UtcNow, TimeoutMinutes: null, WhenChanged: whenChanged)));

    public static TheoryData<string, string[], string> Refusals => new() {
        { "claude", ["{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"api_error_status\":429,\"result\":\"API Error: 429 too many requests\",\"session_id\":\"s\"}"], "" },
        { "claude", ["{\"type\":\"rate_limit_event\",\"rate_limit_info\":{\"status\":\"rejected\",\"rateLimitType\":\"five_hour\"}}", "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"Claude AI usage limit reached\",\"session_id\":\"s\"}"], "" },
        { "codex", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}", "{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit. Try again later.\"}}"], "" },
        { "agy", ["{\"event\":\"result\",\"result\":{\"conversation_id\":\"c\",\"status\":\"ERROR\",\"error\":\"RESOURCE_EXHAUSTED: third-party quota reached\"}}"], "" },
        // Nothing in the stream, the refusal only on standard error.
        { "codex", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}"], "Error: stream error: Selected model is at capacity. Please try a different model." },
    };

    [Theory]
    [MemberData(memberName: nameof(Refusals))]
    public async Task A_turn_the_provider_refused_for_its_account_is_exhausted(string cli, string[] events, string stderr) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Ended(cli: cli, events: events, id: "lane", scratch: scratch, stderr: stderr);
        var status = await runs.StatusAsync(cancellationToken: Token, id: "lane");

        Assert.Equal(expected: "exhausted", actual: status?["state"]?.GetValue<string>());
        Assert.StartsWith(actualString: status?["error"]?.GetValue<string>(), expectedStartString: "the provider refused the turn for its account: ", comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public async Task What_an_agent_says_about_rate_limits_is_no_refusal() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        // A turn that succeeded, its agent having written about a rate limiter.
        Ended(cli: "claude", events: ["{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"Added a rate limit and a quota check to the API client.\",\"session_id\":\"s\"}"], exitCode: 0, id: "said", scratch: scratch);
        // A turn that failed for a reason of its own.
        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"the build failed: CS0246\"}}"], id: "broke", scratch: scratch);
        Assert.Equal(expected: "succeeded", actual: await StateAsync(runs: runs, id: "said"));
        Assert.Equal(expected: "failed", actual: await StateAsync(runs: runs, id: "broke"));
    }

    [Theory]
    [InlineData("context limit exceeded")]
    [InlineData("retry limit reached")]
    [InlineData("disk quota exceeded")]
    public async Task A_local_limit_is_a_failure_and_cannot_start_the_next_CLI(string error) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: [], id: "leg", scratch: scratch, stderr: error);
        Relay(cli: "claude", id: "leg", store: scratch.Store);
        Assert.Null(await runs.FireRelayAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal("failed", scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Null(scratch.Store.Run(id: "leg-claude"));
    }

    public static TheoryData<string, string, string[], string, string> Holds => new() {
        // The recorded generation failure exhausted retries, not the account. A quota failover would lose this distinction.
        { "agy", "codex", AgentStreams.Lines(cli: "agy", name: "retries"), "exited", "failed" },
        // A leg that failed, whatever it committed, holds its plan as failed: it is never a convergence.
        { "claude", "codex", ["{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"result\":\"tool error\",\"session_id\":\"s\"}"], "exited", "failed" },
        { "codex", "claude", ["{\"type\":\"thread.started\",\"thread_id\":\"t\"}"], "timed-out", "timed-out" },
        // An exhausted leg whose next leg runs on the same CLI holds: the account that ran out is the one it would use.
        { "codex", "codex", ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit.\"}}"], "exited", "exhausted" },
    };

    [Theory]
    [MemberData(memberName: nameof(Holds))]
    public async Task A_relay_fired_as_its_turn_ends_holds_unless_the_leg_succeeded(string cli, string next, string[] events, string reason, string held) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        Ended(cli: cli, events: events, id: "leg", reason: reason, scratch: scratch);
        Relay(cli: next, id: "leg", store: scratch.Store);
        Assert.Null(@object: await runs.FireRelayAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal(expected: held, actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Null(@object: scratch.Store.Run(id: $"leg-{next}"));
        var relay = (await runs.StatusAsync(cancellationToken: Token, id: "leg"))?["relay"] as JsonObject;

        Assert.Equal(expected: held, actual: relay?["held"]?.GetValue<string>());
        Assert.False(condition: relay?["converged"]?.GetValue<bool>());
    }
    [Fact]
    public async Task An_exhausted_leg_hands_its_work_to_another_CLI() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"Rate limit reached for gpt-6.3-astra.\"}}"], id: "leg", scratch: scratch);
        Relay(cli: "claude", id: "leg", store: scratch.Store);
        var next = StandInLauncher.Status((await runs.FireRelayAsync(cancellationToken: Token, id: "leg"))!);

        Assert.Null(@object: scratch.Store.RelayHold(id: "leg"));
        Assert.Equal("leg-claude", next["id"]!.GetValue<string>());
        Assert.Equal("leg", next["relayOf"]!.GetValue<string>());
        Assert.Contains("The previous leg did not finish", File.ReadAllText(path: scratch.Store.PromptOf(id: "leg-claude", turn: 1)));
    }
    [Fact]
    public async Task A_held_relay_can_be_asked_again_and_then_fires_whatever_the_leg_ended() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store, launcher: new StandInLauncher(store: scratch.Store));

        Ended(cli: "codex", events: ["{\"type\":\"turn.failed\",\"error\":{\"message\":\"You've hit your usage limit.\"}}"], id: "leg", scratch: scratch);
        Relay(cli: "codex", id: "leg", store: scratch.Store);
        Assert.Null(@object: await runs.FireRelayAsync(cancellationToken: Token, id: "leg"));
        Assert.Equal(expected: "exhausted", actual: scratch.Store.RelayHold(id: "leg")?.Reason);
        var invalid = await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Cycle: true));

        Assert.Contains("--max-legs", invalid.Refusal);
        Assert.Equal("exhausted", scratch.Store.RelayHold(id: "leg")?.Reason);
        Assert.Equal("leg-codex", scratch.Store.Relay(id: "leg")?.Next);
        // The owner switched accounts and asks again: the old relay is kept aside, the new one is tried at once.
        var status = StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Note: "Continue.")));

        Assert.True(condition: File.Exists(path: scratch.Store.FileOf(id: "leg", name: "relay.1.json")));
        Assert.True(condition: File.Exists(path: scratch.Store.FileOf(id: "leg", name: "relay.1.held.json")));
        Assert.Null(@object: scratch.Store.RelayHold(id: "leg"));
        Assert.Equal("exhausted", status["state"]!.GetValue<string>());
        Assert.Equal("leg-codex", status["relay"]!["legs"]![1]!["id"]!.GetValue<string>());
        Assert.NotNull(scratch.Store.Turn(id: "leg-codex", turn: 1));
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

        StandInLauncher.Status(await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "leg", Prompt: "the goal", Worktree: scratch.Worktree)));
        StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Then: [new AgentLegSpec(Cli: "agy")])));
        // The caller judged a long quiet a stuck agent and stopped it.
        var stopped = StandInLauncher.Status(await runs.StopAsync(id: "leg"));
        var relay = stopped["relay"]!;

        Assert.Equal("stopped", stopped["state"]!.GetValue<string>());
        Assert.Equal("stopped", store.RelayHold(id: "leg")?.Reason);
        Assert.Null(relay["next"]);
        Assert.Equal("stopped", relay["held"]!.GetValue<string>());
        Assert.False(relay["converged"]!.GetValue<bool>());
        Assert.Null(store.Run(id: "leg-codex"));
        var source = StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "agy", Note: "The last leg stalled in the build.")));

        Assert.Equal("leg-agy", source["relay"]!["legs"]![1]!["id"]!.GetValue<string>());
        Assert.Equal("leg", store.Run(id: "leg-agy")?.RelayOf);
        Assert.Contains("The last leg stalled in the build.", File.ReadAllText(path: store.PromptOf(id: "leg-agy", turn: 1)));
        Assert.Equal("stopped", ArchivedHold(store: store, id: "leg"));
    }
    [Fact]
    public async Task A_lost_leg_holds_its_queued_relay_when_asked_again() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));

        // The machine restarted mid-turn: a launch record, no supervisor alive, no heartbeat and no end.
        Assert.True(store.TryCreate(run: scratch.Run(id: "leg")));
        File.WriteAllText(path: store.PromptOf(id: "leg", turn: 1), contents: "the goal");
        Assert.True(store.TryWriteTurn(id: "leg", turn: new AgentTurnRecord(CreatedUtc: DateTimeOffset.UtcNow, Detached: true, Session: null, SupervisorId: int.MaxValue, SupervisorStartTicks: 1, TimeoutMinutes: null, Turn: 1)));
        Relay(cli: "codex", id: "leg", store: store);
        Assert.Equal("lost", await StateAsync(runs: runs, id: "leg"));
        StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "agy")));

        Assert.Equal("lost", ArchivedHold(store: store, id: "leg"));
        Assert.NotNull(store.Turn(id: "leg-agy", turn: 1));
        Assert.Null(store.Run(id: "leg-codex"));
    }
    [Fact]
    public async Task A_next_leg_refused_before_it_starts_holds_the_relay_as_not_started() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));
        var gone = Path.Combine(path1: scratch.Worktree, path2: "removed");

        // The worktree the next leg would work in was removed after the leg ended.
        Assert.True(store.TryCreate(run: scratch.Run(id: "moved") with { Worktree = gone }));
        File.WriteAllText(path: store.PromptOf(id: "moved", turn: 1), contents: "the goal");
        StandInLauncher.End(store: store, id: "moved");
        var refused = await runs.RelayAsync(cancellationToken: Token, id: "moved", request: new AgentRelayRequest(Cli: "codex"));

        Assert.Contains("does not exist", refused.Refusal);
        Assert.Equal("not-started", store.RelayHold(id: "moved")?.Reason);
        Directory.CreateDirectory(path: gone);
        StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "moved", request: new AgentRelayRequest(Cli: "codex")));
        Assert.Equal("moved", store.Run(id: "moved-codex")?.RelayOf);
    }
    [Fact]
    public async Task A_next_leg_whose_supervisor_never_started_holds_its_own_plan_as_failed() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new StandInLauncher(store: store));
        var failing = new AgentRuns(clock: TimeProvider.System, store: store, launcher: new FailingLauncher());

        StandInLauncher.Status(await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "leg", Prompt: "the goal", Worktree: scratch.Worktree)));
        StandInLauncher.End(store: store, id: "leg");
        var source = StandInLauncher.Status(await failing.RelayAsync(cancellationToken: Token, id: "leg", request: new AgentRelayRequest(Cli: "codex", Then: [new AgentLegSpec(Cli: "agy")])));
        var relay = source["relay"]!;

        Assert.Equal("failed", relay["legs"]![1]!["state"]!.GetValue<string>());
        Assert.Equal("failed", relay["held"]!.GetValue<string>());
        Assert.Null(relay["next"]);
        // Another CLI can take the work over from the leg that never ran.
        StandInLauncher.Status(await runs.RelayAsync(cancellationToken: Token, id: "leg-codex", request: new AgentRelayRequest(Cli: "agy")));
        Assert.NotNull(store.Turn(id: "leg-codex-agy", turn: 1));
    }

    private sealed class FailingLauncher : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public Task LaunchAsync(AgentRunRecord run, int turn, string? session, int? timeoutMinutes) => throw new IOException(message: "no supervisor for this law");
    }
    // The reason of the first hold a replacement request archived.
    private static string? ArchivedHold(AgentRunStore store, string id) => JsonNode.Parse(json: File.ReadAllText(path: store.FileOf(id: id, name: "relay.1.held.json")))?["reason"]?.GetValue<string>();
}
