using System.Globalization;

using Puck.Testing;
using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: what <c>puck_agents</c> and <c>puck_agent_stats</c> answer by default does not grow with
/// the store. Every run ever made stays reachable, a page at a time, and none of them is sent unasked.</summary>
/// <remarks>
/// A default answer reaches an agent twice, as structured content and as its text mirror, whose quotes are escaped, so a
/// reply is about two and a quarter times its JSON. <see cref="OverviewCharacters"/> is the runs alone at their widest: four
/// running runs and a page of eight ended ones, each with the longest id, worktree, step and error a brief carries, about
/// 400 characters a run. <see cref="GroupsCharacters"/> is twelve groups (three CLIs, two models, two efforts) at about
/// 420 characters; groups grow with the kinds of run, not their number.
/// </remarks>
public sealed class AgentReplyBudgetLawTests {
    private const int GroupsCharacters = 6_000;
    private const int OverviewCharacters = 5_500;
    private const int PageCharacters = 5_500;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A store of ended runs and four running ones, every message, step and id long.
    private static AgentRuns Fill(ScratchStore scratch, int ended) {
        var clock = new VirtualClock(start: new DateTimeOffset(day: 1, hour: 0, minute: 0, month: 12, offset: TimeSpan.Zero, second: 0, year: 2026));
        var said = new string(c: 'm', count: 6_000);

        for (var index = 0; (index < (ended + 4)); index++) {
            var id = string.Create(provider: CultureInfo.InvariantCulture, handler: $"run-{index:D4}-{new string(c: 'n', count: 40)}");
            var cli = ((string[])["claude", "codex", "agy"]);
            var at = clock.GetUtcNow();

            Assert.True(condition: scratch.Store.TryCreate(run: scratch.Run(cli: cli[(index % 3)], created: at, id: id) with { Effort = (((index % 2) == 0) ? "high" : "medium"), Model = $"model-{((index / 6) % 2)}" }));
            scratch.Claim(at: at, id: id, turn: 1);
            scratch.Beat(at: at, id: id, reading: (AgentTurnReading.Empty with { Activity = new string(c: 's', count: 900), Message = said }), turn: 1);
            if (index < ended) { scratch.End(at: at.AddMinutes(minutes: 1), detail: new string(c: 'e', count: 900), id: id, reason: AgentEndReason.TimedOut, turn: 1); }
            clock.Advance(by: ((index < ended) ? TimeSpan.FromMinutes(value: 2) : TimeSpan.Zero));
        }
        return new AgentRuns(clock: clock, store: scratch.Store);
    }

    [Fact]
    public async Task Default_answers_stay_small_whatever_the_store_holds() {
        using var few = new ScratchStore();
        using var many = new ScratchStore();
        var small = Fill(ended: 24, scratch: few);
        var large = Fill(ended: 240, scratch: many);
        var overview = large.Overview(cancellationToken: Token);
        var stats = await large.StatsAsync(cancellationToken: Token);

        Assert.Equal((4, AgentRuns.RecentRuns, (240 - AgentRuns.RecentRuns)), (overview.Running!.Count, overview.Recent.Count, overview.Older));
        Assert.InRange(actual: AgentJson.Element(report: new AgentProbeReport(Runs: overview)).GetRawText().Length, high: OverviewCharacters, low: 1);
        Assert.InRange(actual: AgentJson.Element(stats: stats.Summary()).GetRawText().Length, high: GroupsCharacters, low: 1);
        Assert.InRange(actual: AgentJson.Element(stats: stats.Page()).GetRawText().Length, high: PageCharacters, low: 1);
        // Ten times the runs add only wider counts.
        Assert.InRange(
            actual: (AgentJson.Element(report: new AgentProbeReport(Runs: overview)).GetRawText().Length - AgentJson.Element(report: new AgentProbeReport(Runs: small.Overview(cancellationToken: Token))).GetRawText().Length),
            high: 20, low: -20
        );
        Assert.InRange(
            actual: (AgentJson.Element(stats: stats.Summary()).GetRawText().Length - AgentJson.Element(stats: (await small.StatsAsync(cancellationToken: Token)).Summary()).GetRawText().Length),
            high: 200, low: -200
        );
    }
    // Law: the pages, followed by the id each names, hold every run once, newest first, even while new runs start.
    [Fact]
    public async Task Pages_followed_by_the_id_each_names_hold_every_run_once() {
        using var scratch = new ScratchStore();
        var runs = Fill(ended: 45, scratch: scratch);
        var all = scratch.Store.Runs().Select(selector: static run => run.Id).ToArray();
        List<string> listed = [];
        string? before = null;

        do {
            var page = runs.Overview(before: before, cancellationToken: Token);

            if (before is null) {
                Assert.Equal(all[45..], page.Running!.Select(selector: static run => run.Id));
            } else {
                var report = new AgentProbeReport(Runs: page);

                Assert.False(condition: AgentJson.Element(report: report).GetProperty(propertyName: "runs").TryGetProperty(propertyName: "running", value: out _));
                Assert.DoesNotContain("running", AgentText.Describe(report: report));
            }
            listed.AddRange(collection: page.Recent.Select(selector: static run => run.Id));
            Assert.Equal((45 - listed.Count), page.Older);
            Assert.Equal((page.Older > 0), (page.Before is not null));
            before = page.Before;
            if (listed.Count == AgentRuns.RecentRuns) { scratch.Claim(id: "started-meanwhile", turn: 1); }
        } while (before is not null);
        Assert.Equal(all[..45].Reverse(), listed);

        var stats = await runs.StatsAsync(cancellationToken: Token);
        List<string> counted = [];

        do {
            var page = stats.Page(before: before);

            Assert.Null(@object: page.Groups);
            Assert.InRange(actual: page.Runs!.Count, high: AgentStatsReport.PageRuns, low: 1);
            counted.AddRange(collection: page.Runs.Select(selector: static run => run.Id));
            before = page.Before;
        } while (before is not null);
        Assert.Equal(stats.Runs.Select(selector: static run => run.Id).Reverse(), counted);
        Assert.Null(@object: stats.Summary().Runs);
    }
}
