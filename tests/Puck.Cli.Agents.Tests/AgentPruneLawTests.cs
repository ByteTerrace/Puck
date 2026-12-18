using Puck.Abstractions;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRuns.Prune"/> removes every record of the runs whose latest turn ended at
/// least the caller's age ago, judged on the runs' clock; never removes a running run; removes a relay's legs together or
/// not at all; and with a dry run removes nothing and names what it would remove.</summary>
public sealed class AgentPruneLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void A_supervisor_hidden_from_the_reader_keeps_its_chain_while_it_writes_the_log() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows enforces file sharing for writers."); return; }
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, store: store);

        Ended(at: DateTimeOffset.UnixEpoch, id: "goal", scratch: scratch);
        Assert.True(condition: store.TryCreate(run: scratch.Run(created: DateTimeOffset.UnixEpoch, id: "lane") with { RelayOf = "goal" }));
        scratch.Claim(at: DateTimeOffset.UnixEpoch, id: "lane", supervisor: (int.MaxValue, 0), turn: 1);
        var path = store.SupervisorLogOf(id: "lane", turn: 1);

        using (var log = new StreamWriter(append: true, path: path)) {
            var report = runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false);

            Assert.Empty(collection: report.Removed);
            Assert.Equal(["lane"], report.Running);
            Assert.Equal("lane", Assert.Single(collection: runs.List(cancellationToken: Token, running: true)).Id);
            scratch.End(id: "lane", reason: AgentEndReason.Stopped, turn: 1);
            Assert.Empty(collection: runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false).Removed);
        }
        using var reading = File.OpenRead(path: path);
        var dry = runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: true);

        Assert.Equal(["goal", "lane"], dry.Removed);
        Assert.Empty(collection: dry.Running);
    }
    [Fact]
    public async Task Send_waits_for_pruning_and_cannot_recreate_a_removed_run() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        scratch.Claim(id: "lane", turn: 1);
        StandInLauncher.End(id: "lane", store: store);
        Task<AgentAnswer> send;

        using (var pruning = FileLock.TryAcquire(path: Path.Combine(path1: store.Root, path2: ".prune.lock"))) {
            Assert.NotNull(@object: pruning);
            send = runs.SendAsync(cancellationToken: Token, id: "lane", prompt: "Continue.");
            Assert.False(condition: send.IsCompleted);
            Directory.Move(sourceDirName: store.RunDirectory(id: "lane"), destDirName: Path.Combine(path1: scratch.Worktree, path2: "removed"));
        }
        var result = await send.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 10), cancellationToken: Token);

        Assert.Equal(AgentRefusals.NoRun(id: "lane"), result.Refusal);
        Assert.False(condition: Directory.Exists(path: store.RunDirectory(id: "lane")));
    }
    [Fact]
    public async Task A_launch_excludes_deletion_until_the_turn_is_visible() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new PruningLauncher(store: store), store: store);

        Ended(at: DateTimeOffset.UnixEpoch, id: "old", scratch: scratch);

        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(
            Cli: "codex", Id: "launching", Prompt: "Work.", Worktree: scratch.Worktree
        )));
        var report = runs.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false);

        Assert.Equal(["old"], report.Removed);
        Assert.Equal(["launching"], report.Running);
    }

    private sealed class PruningLauncher(AgentRunStore store) : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public Task LaunchAsync(AgentRunRecord run, int turn) {
            var other = new AgentRuns(clock: TimeProvider.System, store: store);
            var report = other.Prune(age: TimeSpan.Zero, cancellationToken: Token, dryRun: false);

            Assert.Empty(collection: report.Removed);
            Assert.Contains("busy", Assert.Single(collection: report.Failed));
            Assert.NotNull(@object: store.Run(id: "old"));
            return new StandInLauncher(store: store).LaunchAsync(run: run, turn: turn);
        }
    }

    [Fact]
    public void Prune_removes_the_runs_that_ended_long_enough_ago_and_keeps_the_rest() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);
        var start = clock.GetUtcNow();

        Ended(at: start, id: "old", scratch: scratch);
        // A lost run's age counts from its latest turn's launch.
        scratch.Claim(at: start, id: "lost", supervisor: (int.MaxValue, 0), turn: 1);
        clock.Advance(by: TimeSpan.FromDays(days: 5));
        Ended(at: clock.GetUtcNow(), id: "recent", scratch: scratch);
        // A turn that started long ago and runs still is never removed.
        scratch.Claim(at: start, cli: "codex", id: "running", turn: 1);
        scratch.Beat(at: clock.GetUtcNow(), id: "running", turn: 1);
        clock.Advance(by: TimeSpan.FromDays(days: 2));
        scratch.Beat(at: clock.GetUtcNow(), id: "running", turn: 1);
        var dry = runs.Prune(age: TimeSpan.FromDays(days: 7), cancellationToken: Token, dryRun: true);

        Assert.Equal(expected: ["lost", "old"], actual: dry.Removed);
        Assert.Equal(expected: ["running"], actual: dry.Running);
        Assert.Equal(expected: 4, actual: scratch.Store.Runs().Count);
        var pruned = runs.Prune(age: TimeSpan.FromDays(days: 7), cancellationToken: Token, dryRun: false);

        Assert.Equal(expected: ["lost", "old"], actual: pruned.Removed);
        Assert.Empty(collection: pruned.Failed);
        Assert.Equal(expected: ["recent", "running"], actual: scratch.Store.Runs().Select(selector: static run => run.Id).Order(comparer: StringComparer.Ordinal));
        Assert.False(condition: Directory.Exists(path: scratch.Store.RunDirectory(id: "old")));
        Assert.Contains(expectedSubstring: "removed 2 runs", actualString: AgentText.Describe(report: pruned), comparisonType: StringComparison.Ordinal);
    }
    // A relay's goal lives in its first leg: removing some legs of a chain would leave later legs with no goal to hand on.
    [Fact]
    public void A_relay_is_removed_whole_or_kept_whole() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);
        var start = clock.GetUtcNow();

        Ended(at: start, id: "a1", scratch: scratch);
        Ended(at: start, id: "a2", relayOf: "a1", scratch: scratch);
        Ended(at: start, id: "b1", scratch: scratch);
        clock.Advance(by: TimeSpan.FromDays(days: 10));
        // The second leg of b ended just now: b is kept whole.
        Ended(at: clock.GetUtcNow(), id: "b2", relayOf: "b1", scratch: scratch);
        var pruned = runs.Prune(age: TimeSpan.FromDays(days: 7), cancellationToken: Token, dryRun: false);

        Assert.Equal(expected: ["a1", "a2"], actual: pruned.Removed);
        Assert.Equal(expected: ["b1", "b2"], actual: scratch.Store.Runs().Select(selector: static run => run.Id));
    }
    [Fact]
    public void A_lost_run_ages_from_its_last_heartbeat_before_its_launch() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock(start: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(clock: clock, store: scratch.Store);
        var start = clock.GetUtcNow();

        scratch.Claim(at: start, id: "lost-with-beat", supervisor: (int.MaxValue, 0), turn: 1);
        clock.Advance(by: TimeSpan.FromDays(days: 6));
        scratch.Beat(at: clock.GetUtcNow(), id: "lost-with-beat", turn: 1);
        clock.Advance(by: TimeSpan.FromDays(days: 2));
        // Launched 8 days ago, but its last heartbeat was 2 days ago: kept at --days 7.
        var kept = runs.Prune(age: TimeSpan.FromDays(days: 7), cancellationToken: Token, dryRun: false);

        Assert.Empty(collection: kept.Removed);
        Assert.Empty(collection: kept.Running);
        clock.Advance(by: TimeSpan.FromDays(days: 5));
        var pruned = runs.Prune(age: TimeSpan.FromDays(days: 7), cancellationToken: Token, dryRun: false);

        Assert.Equal(expected: ["lost-with-beat"], actual: pruned.Removed);
    }

    private static void Ended(ScratchStore scratch, string id, DateTimeOffset at, string? relayOf = null) {
        Assert.True(condition: scratch.Store.TryCreate(run: (scratch.Run(created: at, id: id) with { RelayOf = relayOf })));
        scratch.Claim(at: at, id: id, supervisor: (int.MaxValue, 0), turn: 1);
        scratch.End(at: at, exitCode: 0, id: id, reason: AgentEndReason.Exited, turn: 1);
    }
}
