using Puck.Testing;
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

    private static AgentStatsRun Row(AgentStatsReport report, string id) => report.Runs.Single(predicate: row => (row.Id == id));
    private static AgentStatsGroup Group(AgentStatsReport report, string cli) => report.Groups.Single(predicate: group => (group.Cli.Name == cli));

    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [Theory]
    public async Task Imported_history_neither_credits_the_leg_nor_fires_the_plan(bool fastForward, bool edits) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        checkout.Git("switch", "-c", "shared");
        checkout.Write(name: "import", text: "one\ntwo\n");
        checkout.Commit(message: "another relay");
        checkout.Write(name: "other", text: "three\n");
        checkout.Commit(message: "another model");
        checkout.Git("switch", "main");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        StandInLauncher.End(store: store, id: "one");
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Then: [new AgentLegSpec(Cli: AgentCli.Claude)]), cancellationToken: Token));
        if (edits) {
            checkout.Write(name: "file", text: "mine");
            checkout.Commit(message: "before");
        }
        checkout.Git("-c", "user.name=law", "-c", "user.email=law@example.invalid", "merge", (fastForward ? "--ff-only" : "--no-ff"), "--no-edit", "shared");
        if (edits) {
            checkout.Write(name: "more", text: "mine");
            checkout.Commit(message: "after");
        }
        var head = checkout.Git("rev-parse", "HEAD").Trim();

        StandInLauncher.End(store: store, id: "two", endCommit: head);
        var next = await runs.SettleAsync(id: "two", cancellationToken: Token);
        var status = await runs.StatusAsync(id: "two", cancellationToken: Token);
        var row = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "two");

        Assert.NotNull(@object: next);
        Assert.Null(@object: status!.Relay!.Held);
        Assert.Equal(expected: (edits ? ["before", "after"] : Array.Empty<string>()), actual: status.Commits!.Select(selector: commit => commit.Subject));
        Assert.Equal(expected: (edits ? (2, 3) : (0, 0)), actual: (row.Commits, row.LinesChanged));
        Assert.False(condition: row.Converged);
    }
    [Fact]
    public async Task A_lost_turn_counts_only_until_its_last_beat_and_does_not_overlap_later_work() {
        using var scratch = new ScratchStore();
        var start = DateTimeOffset.UnixEpoch;
        var clock = new VirtualClock(start: start.AddDays(days: 1));
        var runs = new AgentRuns(clock: clock, store: scratch.Store);

        scratch.Claim(at: start, id: "lost", turn: 1);
        scratch.Beat(at: start.AddMinutes(minutes: 10), id: "lost", turn: 1);
        scratch.Claim(at: start.AddHours(hours: 1), id: "later", turn: 1);
        scratch.End(at: start.AddHours(hours: 2), id: "later", reason: AgentEndReason.Stopped, turn: 1);

        foreach (var days in new[] { 1, 30 }) {
            clock.Advance(by: TimeSpan.FromDays(days: days));
            var report = await runs.StatsAsync(cancellationToken: Token);
            var lost = Row(id: "lost", report: report);

            Assert.Equal(expected: AgentRunState.Lost, actual: lost.State);
            Assert.Equal(expected: 10, actual: lost.Minutes);
            Assert.Equal(expected: "later", actual: lost.FollowedBy?.Id);
            Assert.Equal(expected: 0, actual: Assert.Single(collection: report.Groups).SharedWorktreeRuns);
        }
    }
    [Fact]
    public async Task Overlaps_follow_the_longest_active_run_and_successors_follow_end_order() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        foreach (var (id, start, end) in new[] { ("outer", 0, 10), ("a", 1, 2), ("b", 3, 4), ("c", 4, 5), ("next", 10, 12) }) {
            scratch.Claim(at: DateTimeOffset.UnixEpoch.AddMinutes(minutes: start), id: id, turn: 1);
            scratch.End(at: DateTimeOffset.UnixEpoch.AddMinutes(minutes: end), id: id, reason: AgentEndReason.Stopped, turn: 1);
        }
        var report = await runs.StatsAsync(cancellationToken: Token);

        Assert.Equal(expected: ["next", "b", "c", "next", null], actual: report.Runs.Select(selector: static row => row.FollowedBy?.Id));
        Assert.Equal(expected: [true, true, true, true, false], actual: report.Runs.Select(selector: static row => row.SharedWorktree));
    }
    // A resumed session's recorded streams, a third turn stopped without usage. Claude Code's per-turn reports add class by
    // class; Codex's and Antigravity's session totals replace the turn before's, so adding them would count the first turn
    // twice. Codex's input_tokens holds its cached reads, which fresh input leaves out; Antigravity's leaves them out
    // already and it reports no cache writes. The recorded Codex stream has zero reasoning tokens, so give it a nonzero
    // count, which output_tokens already includes. A status reports what stats does.
    [Theory]
    [InlineData("claude", (6L + 2), (16297L + 114), (89919L + 35741), (486L + 29))]
    [InlineData("agy", 24760L, null, 58230L, 647L)]
    [InlineData("codex", (89393L - 84395), 0L, 84395L, 360L)]
    public async Task Stats_report_each_token_class_apart_across_a_resumed_session(string cli, long? fresh, long? writes, long? reads, long? output) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);
        var expected = new AgentTokens(CacheReads: reads, CacheWrites: writes, FreshInput: fresh, Output: output);

        scratch.Claim(cli: cli, id: "lane", turn: 1);
        StandInLauncher.End(id: "lane", store: scratch.Store);
        scratch.Claim(id: "lane", turn: 2);
        var resumed = AgentStreams.Lines(cli: cli, name: "resumed");

        if (cli == "codex") {
            resumed[^1] = """{"type":"turn.completed","usage":{"input_tokens":89393,"cached_input_tokens":84395,"cache_write_input_tokens":0,"output_tokens":360,"reasoning_output_tokens":80}}""";
        }
        scratch.Events(id: "lane", lines: resumed, turn: 2);
        scratch.End(id: "lane", reason: AgentEndReason.Exited, turn: 2);
        scratch.Claim(id: "lane", turn: 3);
        scratch.End(id: "lane", reason: AgentEndReason.Stopped, turn: 3);

        var report = await runs.StatsAsync(cancellationToken: Token);
        var group = Assert.Single(collection: report.Groups);

        Assert.Equal(expected: expected, actual: Assert.Single(collection: report.Runs).Tokens);
        Assert.Equal(expected: (expected, 0), actual: (group.Tokens, group.UnreportedUsageRuns));
        Assert.Equal(expected: expected, actual: (await runs.StatusAsync(cancellationToken: Token, id: "lane"))?.Tokens);
        Assert.Equal(expected: expected, actual: Assert.Single(collection: runs.List(cancellationToken: Token, running: false)).Tokens);
    }
    // One end-of-turn report each. The Claude Code and Antigravity reports are recorded runs' (first-guess-codex-claude,
    // agents-docs), where cache reads outgrow fresh input many times over. Codex's are SYNTHETIC: no recorded report has
    // written to the cache, an older Codex reports no write member, and a count that is missing or counts more cache than
    // input leaves fresh input unknown rather than guessed.
    [Theory]
    [InlineData("claude", """{"type":"result","subtype":"success","is_error":false,"result":"done","usage":{"input_tokens":202,"cache_creation_input_tokens":252699,"cache_read_input_tokens":17728368,"output_tokens":76142,"output_tokens_details":{"thinking_tokens":34638}}}""", 202L, 252699L, 17728368L, 76142L)]
    [InlineData("agy", """{"event":"result","result":{"status":"SUCCESS","response":"done","usage":{"input_tokens":435168,"output_tokens":49665,"thinking_tokens":22899,"cache_read_tokens":6278528,"total_tokens":484833}}}""", 435168L, null, 6278528L, 49665L)]
    [InlineData("codex", """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":600,"cache_write_input_tokens":100,"output_tokens":50,"reasoning_output_tokens":10}}""", null, 100L, 600L, 50L)]
    [InlineData("codex", """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":600,"output_tokens":50,"reasoning_output_tokens":10}}""", 400L, null, 600L, 50L)]
    [InlineData("codex", """{"type":"turn.completed","usage":{"input_tokens":null,"cached_input_tokens":600,"cache_write_input_tokens":0,"output_tokens":42}}""", null, 0L, 600L, 42L)]
    [InlineData("codex", """{"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":20,"cache_write_input_tokens":0,"output_tokens":42}}""", null, 0L, 20L, 42L)]
    public async Task A_usage_report_reads_into_its_classes_and_leaves_what_it_does_not_report_unknown(string cli, string line, long? fresh, long? writes, long? reads, long? output) {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        scratch.Claim(cli: cli, id: "one", turn: 1);
        scratch.Events(id: "one", lines: [line], turn: 1);
        scratch.End(id: "one", reason: AgentEndReason.Exited, turn: 1);
        var row = Assert.Single(collection: (await runs.StatsAsync(cancellationToken: Token)).Runs);

        Assert.Equal(expected: new AgentTokens(CacheReads: reads, CacheWrites: writes, FreshInput: fresh, Output: output), actual: row.Tokens);
    }
    // A group's class sums the runs that report it and is unknown only when none does; a run that reported no usage at all
    // (stopped before its end-of-turn event) adds to no sum, and the group counts it apart, so a sum is never read as
    // covering every run.
    [Fact]
    public async Task A_group_sums_each_class_its_runs_report_and_counts_those_that_reported_none() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(clock: TimeProvider.System, store: scratch.Store);

        foreach (var (cli, id, stream) in new[] { ("claude", "first", "first"), ("claude", "resumed", "resumed"), ("agy", "agy-first", "first"), ("agy", "agy-resumed", "resumed") }) {
            scratch.Claim(cli: cli, id: id, turn: 1);
            scratch.Events(cli: cli, id: id, stream: stream, turn: 1);
            scratch.End(id: id, reason: AgentEndReason.Exited, turn: 1);
        }
        scratch.Claim(id: "silent", turn: 1);
        scratch.Events(id: "silent", lines: AgentStreams.Lines(cli: "claude", name: "first")[..^1], turn: 1);
        scratch.End(id: "silent", reason: AgentEndReason.Stopped, turn: 1);
        var report = await runs.StatsAsync(cancellationToken: Token);
        var claude = Group(cli: "claude", report: report);
        var agy = Group(cli: "agy", report: report);

        Assert.Equal(expected: default(AgentTokens), actual: Row(id: "silent", report: report).Tokens);
        Assert.Equal(expected: (new AgentTokens(CacheReads: (89919 + 35741), CacheWrites: (16297 + 114), FreshInput: (6 + 2), Output: (486 + 29)), 1), actual: (claude.Tokens, claude.UnreportedUsageRuns));
        Assert.Equal(expected: (new AgentTokens(CacheReads: (46234 + 58230), CacheWrites: null, FreshInput: (22443 + 24760), Output: (487 + 647)), 0), actual: (agy.Tokens, agy.UnreportedUsageRuns));
        var text = $"{AgentText.Describe(stats: report.Summary())}\n{AgentText.Describe(stats: report.Page())}";

        Assert.Contains(actualString: text, expectedSubstring: "8 fresh in / 16411 cache writes / 125660 cache reads / 515 out tokens (1 reported no usage), ");
        Assert.Contains(actualString: text, expectedSubstring: "47203 fresh in / ? cache writes / 104464 cache reads / 1134 out tokens, ");
        Assert.Contains(actualString: text, expectedSubstring: "  no token usage reported");
        Assert.Contains(actualString: text, expectedSubstring: "  6 fresh in / 16297 cache writes / 89919 cache reads / 486 out tokens");
    }
    [Fact]
    public async Task The_first_report_after_worktree_removal_counts_the_recorded_range_in_the_shared_repository() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");
        var worktree = checkout.AddWorktree(detached: true, name: "leg", revision: baseline);
        var store = Assert.IsType<AgentRunStore>(@object: AgentRunStore.Of(checkout: worktree));
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(
            Cli: "codex", Id: "leg", Prompt: "Fix it.", Worktree: worktree
        )));
        File.WriteAllText(path: Path.Combine(path1: worktree, path2: "file"), contents: "fixed\ncovered\n");
        checkout.Git("-C", worktree, "-c", "user.name=law", "-c", "user.email=law@example.invalid", "-c", "commit.gpgsign=false", "commit", "-am", "fix it");
        var end = checkout.Git("-C", worktree, "rev-parse", "HEAD").Trim();

        StandInLauncher.End(endCommit: end, id: "leg", store: store);
        checkout.Git("worktree", "remove", worktree);
        Assert.Null(@object: store.Change(id: "leg"));
        Assert.Equal(expected: baseline, actual: checkout.Git("rev-parse", "HEAD").Trim());

        var report = await runs.StatsAsync(cancellationToken: Token);
        var row = Assert.Single(collection: report.Runs);
        var group = Assert.Single(collection: report.Groups);

        Assert.Equal(expected: (1, 3), actual: (row.Commits, row.LinesChanged));
        Assert.Equal(expected: (1, 3), actual: (group.Commits, group.LinesChanged));
        Assert.Equal(expected: new AgentChangeRecord(Commits: 1, From: baseline, Lines: 3, To: end), actual: store.Change(id: "leg"));

        // A continuation in the missing directory would mask the last recorded end with a new turn
        // whose HEAD can never be read.
        var refused = await runs.SendAsync(cancellationToken: Token, id: "leg", prompt: "Continue.");

        Assert.Contains(expectedSubstring: "does not exist", actualString: refused.Refusal);
        Assert.Equal(expected: 1, actual: store.LastTurn(id: "leg"));
        Assert.Equal(expected: row, actual: Assert.Single(collection: (await runs.StatsAsync(cancellationToken: Token)).Runs));
    }
    [Fact]
    public async Task Stats_count_each_run_under_its_model_and_effort_with_what_it_and_its_successor_changed() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Model: "opus", Effort: "high", Worktree: checkout.Root, Prompt: "Parse empty input."), cancellationToken: Token));
        checkout.Write(name: "file", text: "parsed");
        checkout.Commit(message: "parse empty input");
        StandInLauncher.End(store: store, id: "one");
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        // A run started in the same worktree while two works cannot be told apart from it in git.
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "side", Worktree: checkout.Root, Prompt: "Look around."), cancellationToken: Token));
        StandInLauncher.End(store: store, id: "two");
        var report = await runs.StatsAsync(cancellationToken: Token);
        var one = Row(id: "one", report: report);
        var two = Row(id: "two", report: report);
        var side = Row(id: "side", report: report);

        Assert.Equal(expected: store.Root, actual: report.Store);
        Assert.Equal(expected: ("claude-haiku-5-5", "opus", "high"), actual: (one.Model, one.ModelAsked, one.Effort));
        Assert.Equal(expected: ("default", "default"), actual: (two.Model, two.Effort));
        Assert.Equal(expected: (1, 2), actual: (one.Commits, one.LinesChanged));
        Assert.Equal(expected: 486, actual: one.Tokens.Output);
        Assert.Equal(expected: 329, actual: two.Tokens.Output);
        Assert.Equal(expected: ("two", AgentCli.Codex, 0), actual: (one.FollowedBy?.Id, one.FollowedBy?.Cli, one.FollowedBy?.Commits));
        Assert.False(condition: one.Converged);
        Assert.False(condition: two.Converged);
        Assert.Equal(expected: "one", actual: two.RelayOf);
        Assert.Equal(expected: (false, true, true), actual: (one.SharedWorktree, two.SharedWorktree, side.SharedWorktree));
        Assert.Equal(expected: AgentRunState.Running, actual: side.State);
        Assert.Equal(expected: ["agy", "claude", "codex"], actual: report.Groups.Select(selector: group => group.Cli.Name));
        var claude = Group(cli: "claude", report: report);
        var codex = Group(cli: "codex", report: report);

        Assert.Equal(expected: (1, 1, 2, 1, 0), actual: (claude.Runs, claude.Commits, claude.LinesChanged, claude.FollowedRuns, claude.LinesChangedAfter));
        Assert.Equal(expected: 1, actual: claude.States[AgentRunState.Succeeded]);
        Assert.Equal(expected: (1, 1, 0), actual: (codex.Runs, codex.SharedWorktreeRuns, codex.ConvergedLegs));
        Assert.Contains(expectedSubstring: "\"succeeded\": 1", actualString: AgentJson.Write(stats: report.Summary()));
        var text = $"{AgentText.Describe(stats: report.Summary())}\n{AgentText.Describe(stats: report.Page())}";

        Assert.Contains(actualString: text, expectedSubstring: "claude claude-haiku-5-5 effort high: 1 runs (1 succeeded)");
        Assert.Contains(actualString: text, expectedSubstring: "(not counting 1 that shared a worktree)");
        Assert.Contains(actualString: text, expectedSubstring: "then two (codex): 0 commits 0 lines");
    }
    [Fact]
    public async Task A_run_counts_what_it_changed_up_to_the_commit_its_last_turn_ended_on() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "codex", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        checkout.Write(name: "file", text: "fixed");
        var ended = checkout.Commit(message: "fix it");

        File.WriteAllText(path: store.EventsOf(id: "one", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(condition: store.TryWriteEnd(id: "one", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: AgentEndReason.Exited, ExitCode: 0, Detail: null, EndCommit: ended)));
        // Committed by hand after the run ended: not the run's.
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "by hand");
        var one = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "one");

        Assert.Equal(expected: (1, 2), actual: (one.Commits, one.LinesChanged));
        Assert.Null(@object: one.FollowedBy);
    }
    [InlineData(null)]
    [InlineData("one")]
    [InlineData("two")]
    [Theory]
    public async Task FollowedBy_reports_the_successors_changes_but_totals_exclude_either_run_sharing_the_worktree(string? shared) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        async Task ShareWorktreeAsync() {
            StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "side", Worktree: checkout.Root, Prompt: "Look around."), cancellationToken: Token));
            StandInLauncher.End(store: store, id: "side");
        }

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        if (shared == "one") { await ShareWorktreeAsync(); }
        checkout.Write(name: "file", text: "fixed");
        var firstEnd = checkout.Commit(message: "fix it");

        File.WriteAllText(path: store.EventsOf(id: "one", turn: 1), contents: AgentStreams.Text(cli: "claude", name: "first"));
        Assert.True(condition: store.TryWriteEnd(id: "one", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: AgentEndReason.Exited, ExitCode: 0, Detail: null, EndCommit: firstEnd)));
        StandInLauncher.Status(answer: await runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two"), cancellationToken: Token));
        if (shared == "two") { await ShareWorktreeAsync(); }
        checkout.Write(name: "file", text: "refined");
        var secondEnd = checkout.Commit(message: "refine it");

        File.WriteAllText(path: store.EventsOf(id: "two", turn: 1), contents: AgentStreams.Text(cli: "codex", name: "first"));
        Assert.True(condition: store.TryWriteEnd(id: "two", turn: 1, end: new AgentEndRecord(EndedUtc: DateTimeOffset.UtcNow, Reason: AgentEndReason.Exited, ExitCode: 0, Detail: null, EndCommit: secondEnd)));
        // Committed by hand after the successor ended: neither run's.
        checkout.Write(name: "other", text: "later");
        checkout.Commit(message: "by hand");
        var report = await runs.StatsAsync(cancellationToken: Token);
        var one = Row(id: "one", report: report);
        var two = Row(id: "two", report: report);
        var claude = Group(cli: "claude", report: report);

        Assert.Equal(expected: (1, 2), actual: (two.Commits, two.LinesChanged));
        Assert.Equal(expected: ("two", 1, 2), actual: (one.FollowedBy?.Id, one.FollowedBy?.Commits, one.FollowedBy?.LinesChanged));
        Assert.Equal(expected: 1, actual: claude.FollowedRuns);
        Assert.Equal(expected: ((shared is null) ? 2 : 0), actual: claude.LinesChangedAfter);
    }
    [Fact]
    public async Task The_group_median_interpolates_the_two_middle_durations() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System);

        foreach (var minutes in new[] { 9, 1, 5, 2 }) {
            var id = $"r-{minutes}";
            var start = DateTimeOffset.UnixEpoch.AddHours(hours: minutes);

            scratch.Claim(at: start, id: id, supervisor: (1, 1), turn: 1);
            scratch.End(at: start.AddMinutes(minutes: minutes), id: id, reason: AgentEndReason.Stopped, turn: 1);
        }
        var group = Group(report: await runs.StatsAsync(cancellationToken: Token), cli: "claude");

        Assert.Equal(expected: 3.5, actual: group.MedianMinutes);
    }
    // A turn's changes are facts of the turn: whoever records its end (its supervisor, then settling the run; or stop) keeps
    // them while the repository still answers, so a report made once no Git can answer for the worktree, its branch or its
    // commits still counts them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_turns_end_keeps_what_the_run_changed_so_losing_its_repository_loses_nothing(bool stopped) {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));
        var git = Path.Combine(path1: checkout.Root, path2: ".git");

        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");

        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "codex", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        checkout.Write(name: "file", text: "fixed\ncovered\n");
        var end = checkout.Commit(message: "fix it");

        if (stopped) {
            StandInLauncher.Status(answer: await runs.StopAsync(id: "one", cancellationToken: Token));
        } else {
            StandInLauncher.End(endCommit: end, id: "one", store: store);
            Assert.Null(@object: await runs.SettleAsync(id: "one", cancellationToken: Token));
        }
        Directory.Move(destDirName: $"{git}-gone", sourceDirName: git);
        try {
            var row = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "one");

            Assert.Equal(expected: new AgentChangeRecord(Commits: 1, From: baseline, Lines: 3, To: end), actual: store.Change(id: "one"));
            Assert.Equal(expected: (1, 3), actual: (row.Commits, row.LinesChanged));
        } finally {
            Directory.Move(destDirName: git, sourceDirName: $"{git}-gone");
        }
    }
    // A range between two commits never changes, so a run's figures for it are computed once and kept: Git asked again
    // could not answer (its repository gone), and the ended run still reports what it changed.
    [Fact]
    public async Task An_ended_runs_change_is_counted_once_and_kept() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "codex", Id: "one", Worktree: checkout.Root, Prompt: "Fix it."), cancellationToken: Token));
        checkout.Write(name: "file", text: "fixed");
        StandInLauncher.End(endCommit: checkout.Commit(message: "fix it"), id: "one", store: store);
        var first = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "one");

        Assert.Equal(expected: (1, 2), actual: (first.Commits, first.LinesChanged));
        Directory.Move(destDirName: Path.Combine(path1: checkout.Root, path2: ".git-gone"), sourceDirName: Path.Combine(path1: checkout.Root, path2: ".git"));
        try {
            var again = Row(report: await runs.StatsAsync(cancellationToken: Token), id: "one");

            Assert.Equal(expected: (1, 2), actual: (again.Commits, again.LinesChanged));
        } finally {
            Directory.Move(destDirName: Path.Combine(path1: checkout.Root, path2: ".git"), sourceDirName: Path.Combine(path1: checkout.Root, path2: ".git-gone"));
        }
    }
}
