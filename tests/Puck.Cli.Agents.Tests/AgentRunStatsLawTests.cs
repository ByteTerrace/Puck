using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRuns.StatsAsync"/> counts each run under the model its CLI's stream
/// reported (else the one asked for, else default) and the effort asked for (else default); reads its commits and lines
/// from its start to the commit its last turn ended on, or to the next run's start in its worktree; names the run that
/// took the worktree over after it and what that run changed; marks a relay leg that succeeded without a commit
/// converged; and flags runs that shared a worktree at once, leaving them out of their group's change totals. Real Git
/// history, prompts and records; only the launcher stands in.</summary>
public sealed class AgentRunStatsLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static JsonObject Row(JsonObject report, string id) => report["runs"]!.AsArray().Select(row => row!.AsObject()).Single(row => (row["id"]!.GetValue<string>() == id));
    private static JsonObject Group(JsonObject report, string cli) => report["groups"]!.AsArray().Select(group => group!.AsObject()).Single(group => (group["cli"]!.GetValue<string>() == cli));

    [Fact]
    public async Task Stats_count_each_run_under_its_model_and_effort_with_what_it_and_its_successor_changed() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Model: "opus", Effort: "high", Worktree: checkout.Root, Prompt: "Parse empty input."), cancellationToken: Token));
        checkout.Write(name: "file", text: "parsed");
        checkout.Commit(message: "parse empty input");
        StandInLauncher.End(store: store, id: "one");
        StandInLauncher.Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        // A run started in the same worktree while two works cannot be told apart from it in git.
        StandInLauncher.Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "side", Worktree: checkout.Root, Prompt: "Look around."), cancellationToken: Token));
        StandInLauncher.End(store: store, id: "two");
        var report = await runs.StatsAsync(cancellationToken: Token);
        var one = Row(report: report, id: "one");
        var two = Row(report: report, id: "two");
        var side = Row(report: report, id: "side");

        Assert.Equal(store.Root, report["store"]!.GetValue<string>());
        Assert.Equal(("claude-haiku-5-5", "opus", "high"), (one["model"]!.GetValue<string>(), one["modelAsked"]!.GetValue<string>(), one["effort"]!.GetValue<string>()));
        Assert.Equal(("default", "default"), (two["model"]!.GetValue<string>(), two["effort"]!.GetValue<string>()));
        Assert.Equal((1, 2), (one["commits"]!.GetValue<int>(), one["linesChanged"]!.GetValue<int>()));
        Assert.Equal(486, one["outputTokens"]!.GetValue<long>());
        Assert.Equal(329, two["outputTokens"]!.GetValue<long>());
        Assert.Equal(("two", "codex", 0), (one["followedBy"]!["id"]!.GetValue<string>(), one["followedBy"]!["cli"]!.GetValue<string>(), one["followedBy"]!["commits"]!.GetValue<int>()));
        Assert.False(one["converged"]!.GetValue<bool>());
        Assert.True(two["converged"]!.GetValue<bool>());
        Assert.Equal("one", two["relayOf"]!.GetValue<string>());
        Assert.Equal((false, true, true), (one["sharedWorktree"]!.GetValue<bool>(), two["sharedWorktree"]!.GetValue<bool>(), side["sharedWorktree"]!.GetValue<bool>()));
        Assert.Equal("running", side["state"]!.GetValue<string>());
        Assert.Equal(["agy", "claude", "codex"], report["groups"]!.AsArray().Select(group => group!["cli"]!.GetValue<string>()));
        var claude = Group(report: report, cli: "claude");
        var codex = Group(report: report, cli: "codex");

        Assert.Equal((1, 1, 2, 1, 0), (claude["runs"]!.GetValue<int>(), claude["commits"]!.GetValue<int>(), claude["linesChanged"]!.GetValue<int>(), claude["followedRuns"]!.GetValue<int>(), claude["linesChangedAfter"]!.GetValue<int>()));
        Assert.Equal(1, claude["states"]!["succeeded"]!.GetValue<int>());
        Assert.Equal((1, 1, 1), (codex["runs"]!.GetValue<int>(), codex["sharedWorktreeRuns"]!.GetValue<int>(), codex["convergedLegs"]!.GetValue<int>()));
        var text = AgentRuns.DescribeStats(report: report, runs: true);

        Assert.Contains("claude claude-haiku-5-5 effort high: 1 runs (1 succeeded)", text);
        Assert.Contains("(not counting 1 that shared a worktree)", text);
        Assert.Contains("then two (codex): 0 commits 0 lines", text);
    }

    [Fact]
    public async Task A_run_counts_what_it_changed_up_to_the_commit_its_last_turn_ended_on() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "codex", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        checkout.Write(name: "file", text: "fixed");
        var ended = checkout.Commit(message: "fix it");

        File.WriteAllText(path: store.EventsOf(id: "one", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(store.TryWriteEnd(id: "one", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null, EndCommit: ended)));
        // Committed by hand after the run ended: not the run's.
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "by hand");
        var one = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "one");

        Assert.Equal((1, 2), (one["commits"]!.GetValue<int>(), one["linesChanged"]!.GetValue<int>()));
        Assert.Null(one["followedBy"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("one")]
    [InlineData("two")]
    public async Task FollowedBy_reports_the_successors_changes_but_totals_exclude_either_run_sharing_the_worktree(string? shared) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        async Task ShareWorktreeAsync() {
            StandInLauncher.Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "side", Worktree: checkout.Root, Prompt: "Look around."), cancellationToken: Token));
            StandInLauncher.End(store: store, id: "side");
        }

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        if (shared == "one") { await ShareWorktreeAsync(); }
        checkout.Write(name: "file", text: "fixed");
        var firstEnd = checkout.Commit(message: "fix it");

        File.WriteAllText(path: store.EventsOf(id: "one", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        Assert.True(store.TryWriteEnd(id: "one", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null, EndCommit: firstEnd)));
        StandInLauncher.Status(await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        if (shared == "two") { await ShareWorktreeAsync(); }
        checkout.Write(name: "file", text: "refined");
        var secondEnd = checkout.Commit(message: "refine it");

        File.WriteAllText(path: store.EventsOf(id: "two", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(store.TryWriteEnd(id: "two", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: "exited", ExitCode: 0, Detail: null, EndCommit: secondEnd)));
        // Committed by hand after the successor ended: neither run's.
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "by hand");
        var report = await runs.StatsAsync(cancellationToken: Token);
        var one = Row(report: report, id: "one");
        var two = Row(report: report, id: "two");
        var claude = Group(report: report, cli: "claude");

        Assert.Equal((1, 2), (two["commits"]!.GetValue<int>(), two["linesChanged"]!.GetValue<int>()));
        Assert.Equal(("two", 1, 2), (one["followedBy"]!["id"]!.GetValue<string>(), one["followedBy"]!["commits"]!.GetValue<int>(), one["followedBy"]!["linesChanged"]!.GetValue<int>()));
        Assert.Equal(1, claude["followedRuns"]!.GetValue<int>());
        Assert.Equal((shared is null) ? 2 : 0, claude["linesChangedAfter"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_group_median_interpolates_the_two_middle_durations() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System);

        foreach (var minutes in new[] { 9, 1, 5, 2 }) {
            var id = $"r-{minutes}";
            var start = DateTimeOffset.UnixEpoch.AddHours(hours: minutes);

            Assert.True(store.TryCreate(run: scratch.Run(id: id) with { CreatedUtc = start }));
            File.WriteAllText(path: store.PromptOf(id: id, turn: 1), contents: "Work.");
            Assert.True(store.TryWriteTurn(id: id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: start, Session: null, TimeoutMinutes: null, SupervisorId: 1, SupervisorStartTicks: 1, Detached: true)));
            Assert.True(store.TryWriteEnd(id: id, turn: 1, end: new AgentEndRecord(EndedUtc: start.AddMinutes(minutes: minutes), Reason: "stopped", ExitCode: null, Detail: null)));
        }
        var group = Group(report: await runs.StatsAsync(cancellationToken: Token), cli: "claude");

        Assert.Equal(3.5, group["medianMinutes"]!.GetValue<double>());
    }
}
