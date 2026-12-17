using Puck.Testing;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentRuns.Prune"/> removes every record of the runs whose latest turn ended at
/// least the caller's age ago, judged on the runs' clock; never removes a running run; removes a relay's legs together or
/// not at all; and with a dry run removes nothing and names what it would remove.</summary>
public sealed class AgentPruneLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    private static void Ended(ScratchStore scratch, string id, DateTimeOffset at, string? relayOf = null) {
        Assert.True(condition: scratch.Store.TryCreate(run: (scratch.Run(created: at, id: id) with { RelayOf = relayOf })));
        scratch.Claim(at: at, id: id, supervisor: (int.MaxValue, 0), turn: 1);
        scratch.End(at: at, exitCode: 0, id: id, reason: AgentEndReason.Exited, turn: 1);
    }
}
