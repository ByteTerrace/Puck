using System.Text.Json.Serialization;

using Puck.Abstractions;
using Puck.Maths;

namespace Puck.Cli.Agents;

/// <summary>What the store's runs did: one entry per run, and the same summed by CLI, model and effort.</summary>
/// <param name="Store">The run store.</param>
/// <param name="Runs">Each run, oldest first.</param>
/// <param name="Groups">The runs summed by CLI, model and effort.</param>
public sealed record AgentStatsReport(string Store, IReadOnlyList<AgentStatsRun> Runs, IReadOnlyList<AgentStatsGroup> Groups) {
    /// <summary>How many runs one <see cref="Page"/> holds.</summary>
    public const int PageRuns = 10;

    /// <summary>What a caller is answered with: the groups.</summary>
    /// <returns>The answer.</returns>
    public AgentStatsAnswer Summary() => new(Groups: Groups, Store: PuckPaths.Slashed(path: Store));
    /// <summary>What a caller that asks for the runs is answered with: one page of them, newest first.</summary>
    /// <param name="before">A run id: the page holds the runs older than it; <see langword="null"/> for the newest.</param>
    /// <returns>The answer.</returns>
    public AgentStatsAnswer Page(string? before = null) {
        var page = AgentPage<AgentStatsRun>.Of(all: Runs, before: before, count: PageRuns, id: static run => run.Id);

        return new AgentStatsAnswer(Before: page.Before, Older: page.Older, Runs: page.Items, Store: PuckPaths.Slashed(path: Store));
    }
}
/// <summary>What <c>stats</c> answers: the groups, or one page of the runs they sum.</summary>
/// <param name="Store">The run store, with forward slashes.</param>
/// <param name="Groups">The runs summed by CLI, model and effort.</param>
/// <param name="Runs">A page of runs, newest first.</param>
/// <param name="Older">How many runs are older than the page.</param>
/// <param name="Before">The run id to ask for the page before with, when there are older runs.</param>
public sealed record AgentStatsAnswer(
    string Store,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentStatsGroup>? Groups = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentStatsRun>? Runs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Older = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Before = null
);
/// <summary>What one run did.</summary>
/// <param name="Id">The run.</param>
/// <param name="Cli">Its CLI.</param>
/// <param name="Model">The model its stream reported running, else the one it asked for, else <c>default</c>.</param>
/// <param name="ModelAsked">The model it asked for, or <see langword="null"/> for the CLI's default.</param>
/// <param name="Effort">The effort it asked for, or <c>default</c>.</param>
/// <param name="RelayOf">The run it took the work over from.</param>
/// <param name="State">Its latest turn's state.</param>
/// <param name="Turns">How many turns it launched.</param>
/// <param name="Minutes">Its turns' time, from launch to end, to now while running or to the last heartbeat if lost.</param>
/// <param name="Tokens">Its tokens by class, by its CLI's own count: a class its CLI's stream does not report is null, and so
/// is every class of a run that reported no usage.</param>
/// <param name="Commits">The commits it made, or <see langword="null"/> when Git cannot say.</param>
/// <param name="LinesChanged">The lines those commits changed, or <see langword="null"/> when Git cannot say.</param>
/// <param name="Converged">Whether it is a relay leg that explicitly converged with current evidence.</param>
/// <param name="SharedWorktree">Whether another run worked in its worktree at the same time, so Git cannot tell their
/// changes apart.</param>
/// <param name="CreatedUtc">When it started.</param>
/// <param name="FollowedBy">The run that next took its worktree over, and what that run changed.</param>
public sealed record AgentStatsRun(string Id, AgentCli Cli, string Model, string? ModelAsked, string Effort, string? RelayOf, AgentRunState State, int Turns, double Minutes,
    AgentTokens Tokens, int? Commits, int? LinesChanged, bool Converged, bool SharedWorktree, DateTimeOffset CreatedUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentFollower? FollowedBy = null);
/// <summary>The run that next took a run's worktree over.</summary>
/// <param name="Id">That run.</param>
/// <param name="Cli">Its CLI.</param>
/// <param name="Commits">The commits it made.</param>
/// <param name="LinesChanged">The lines they changed.</param>
public sealed record AgentFollower(string Id, AgentCli Cli, int? Commits, int? LinesChanged);
/// <summary>The runs of one CLI, model and effort, summed.</summary>
/// <param name="Cli">The CLI.</param>
/// <param name="Model">The model, as each run counts under it.</param>
/// <param name="Effort">The effort.</param>
/// <param name="Runs">How many runs.</param>
/// <param name="States">How many ended in each state.</param>
/// <param name="MedianMinutes">Their median time, the two middle ones averaged for an even count.</param>
/// <param name="Tokens">Their tokens by class: each class sums the runs that report it, and is null only when none does.</param>
/// <param name="UnreportedUsageRuns">How many reported no usage, so add nothing to <paramref name="Tokens"/>.</param>
/// <param name="Commits">The commits of those that worked alone in their worktree.</param>
/// <param name="LinesChanged">The lines those commits changed.</param>
/// <param name="SharedWorktreeRuns">How many shared their worktree at once and are left out of the change totals.</param>
/// <param name="FollowedRuns">How many another run took over after.</param>
/// <param name="LinesChangedAfter">The lines those successors changed, where neither run shared its worktree.</param>
/// <param name="ConvergedLegs">How many were relay legs that explicitly converged with current evidence.</param>
public sealed record AgentStatsGroup(AgentCli Cli, string Model, string Effort, int Runs, IReadOnlyDictionary<AgentRunState, int> States, double MedianMinutes,
    AgentTokens Tokens, int UnreportedUsageRuns, int Commits, int LinesChanged, int SharedWorktreeRuns, int FollowedRuns, int LinesChangedAfter, int ConvergedLegs);

/// <summary>
/// Reports what the store's runs did, so a choice of CLI, model and effort can rest on this repository's own history: for
/// each run, what it ran on, how it ended, how long it took, the tokens it used, the commits and lines it changed, and what
/// the run that next took its worktree over changed after it; and the same summed by CLI, model and effort. It recommends
/// nothing and reads no quota. Each run's changes come from <see cref="AgentChanges"/>, which computes a range between two
/// commits once.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="turns">The turns' states.</param>
/// <param name="changes">What each run's commits changed.</param>
internal sealed class AgentStatistics(AgentRunStore store, AgentTurns turns, AgentChanges changes) {
    private const string Unnamed = "default";

    /// <summary>Reads every run of the store into a report.</summary>
    public async Task<AgentStatsReport> ReportAsync(CancellationToken cancellationToken) {
        var now = turns.Clock.GetUtcNow();
        List<Facts> facts = [];

        foreach (var run in store.Runs()) {
            cancellationToken.ThrowIfCancellationRequested();
            facts.Add(item: Read(now: now, run: run));
        }
        // A run's successor and whether it shared its worktree are both judged among the runs of its own worktree.
        var after = new Dictionary<string, Facts>(comparer: StringComparer.Ordinal);
        var shared = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var worktree in facts.GroupBy(comparer: PuckPaths.Comparer, keySelector: static fact => Path.TrimEndingDirectorySeparator(path: fact.Run.Worktree))) {
            Relate(after: after, shared: shared, worktree: worktree);
        }
        var change = new Dictionary<string, AgentChangeRecord?>(comparer: StringComparer.Ordinal);

        foreach (var fact in facts) {
            cancellationToken.ThrowIfCancellationRequested();
            var until = (fact.EndCommit ?? (after.GetValueOrDefault(key: fact.Run.Id)?.Run.BaseCommit ?? "HEAD"));

            change[fact.Run.Id] = await changes.OfAsync(cancellationToken: cancellationToken, run: fact.Run, until: until).ConfigureAwait(continueOnCapturedContext: false);
        }
        var rows = facts.Select(selector: fact => Row(after: after.GetValueOrDefault(key: fact.Run.Id), change: change, fact: fact, shared: shared.Contains(item: fact.Run.Id))).ToList();
        var groups = rows
            .GroupBy(keySelector: static row => (row.Cli, row.Model, row.Effort))
            .OrderBy(keySelector: static group => group.Key.Cli.Name, comparer: StringComparer.Ordinal)
            .ThenBy(keySelector: static group => group.Key.Model, comparer: StringComparer.Ordinal)
            .ThenBy(keySelector: static group => group.Key.Effort, comparer: StringComparer.Ordinal)
            .Select(selector: group => Sum(group: [.. group], shared: shared))
            .ToList();

        return new AgentStatsReport(
            Groups: groups,
            Runs: [.. rows.Select(selector: static row => row with { Minutes = Math.Round(digits: 1, value: row.Minutes) })],
            Store: store.Root
        );
    }

    // The store supplies starts in order. Each ended run waits in end order until the first start at or after
    // its end. For overlap, only the furthest end so far matters. Any other run still active already overlaps it.
    private static void Relate(IEnumerable<Facts> worktree, Dictionary<string, Facts> after, HashSet<string> shared) {
        var waiting = new PriorityQueue<string, DateTimeOffset>();
        Facts? furthest = null;

        foreach (var fact in worktree) {
            var start = fact.Run.CreatedUtc;

            while (waiting.TryPeek(element: out var previous, priority: out var end) && (end <= start)) {
                after.Add(key: previous, value: fact);
                waiting.Dequeue();
            }
            if (fact.State != AgentRunState.Running) { waiting.Enqueue(element: fact.Run.Id, priority: fact.SpanEnd); }
            if ((furthest is not null) && (start < furthest.SpanEnd) && (furthest.Run.CreatedUtc < fact.SpanEnd)) {
                shared.Add(item: furthest.Run.Id);
                shared.Add(item: fact.Run.Id);
            }
            if ((furthest is null) || (fact.SpanEnd > furthest.SpanEnd)) { furthest = fact; }
        }
    }
    private static AgentStatsRun Row(Facts fact, Facts? after, IReadOnlyDictionary<string, AgentChangeRecord?> change, bool shared) {
        var own = change[fact.Run.Id];
        var theirs = ((after is null) ? null : change[after.Run.Id]);

        return new AgentStatsRun(
            Cli: fact.Run.Cli,
            Commits: own?.Commits,
            Converged: fact.Converged,
            CreatedUtc: fact.Run.CreatedUtc,
            Effort: (fact.Run.Effort ?? Unnamed),
            FollowedBy: ((after is null) ? null : new AgentFollower(Cli: after.Run.Cli, Commits: theirs?.Commits, Id: after.Run.Id, LinesChanged: theirs?.Lines)),
            Id: fact.Run.Id,
            LinesChanged: own?.Lines,
            Minutes: fact.Minutes,
            Model: (fact.Observed ?? (fact.Run.Model ?? Unnamed)),
            ModelAsked: fact.Run.Model,
            RelayOf: fact.Run.RelayOf,
            SharedWorktree: shared,
            State: fact.State,
            Tokens: fact.Tokens,
            Turns: fact.Turns
        );
    }
    // One run's own figures, from its records alone.
    private Facts Read(AgentRunRecord run, DateTimeOffset now) {
        var latest = turns.Latest(run: run);
        var tokens = new AgentTokens();
        string? observed = null;
        var minutes = 0.0;

        for (var turn = 1; (turn <= latest.Number); turn++) {
            var view = ((turn == latest.Number) ? latest : turns.View(number: turn, run: run));

            tokens = run.Cli.CountTokens(previous: tokens, usage: view.Reading.Usage);
            observed = (view.Reading.Model ?? observed);
            if (view.Launch is { } launch) {
                minutes += Math.Max(val1: 0, val2: (Through(view: view) - launch.CreatedUtc).TotalMinutes);
            }
        }

        return new Facts(
            Converged: ((run.RelayOf is not null) && (latest.State == AgentRunState.Succeeded) && (latest.End?.Converged == true)),
            EndCommit: latest.End?.EndCommit,
            Minutes: minutes,
            Observed: observed,
            Run: run,
            SpanEnd: Through(view: latest),
            State: latest.State,
            Tokens: tokens,
            Turns: latest.Number
        );

        // A lost supervisor cannot accrue time forever or make every future run in its directory look shared.
        DateTimeOffset Through(AgentTurnView view) => (view.End?.EndedUtc ??
            ((view.State == AgentRunState.Running) ? now : (view.BeatUtc ?? (view.Launch?.CreatedUtc ?? run.CreatedUtc))));
    }
    private static AgentStatsGroup Sum(IReadOnlyList<AgentStatsRun> group, IReadOnlySet<string> shared) {
        var alone = group.Where(predicate: static row => !row.SharedWorktree).ToList();
        var minutes = group.Select(selector: static row => row.Minutes).Order().ToArray();

        return new AgentStatsGroup(
            Cli: group[0].Cli,
            Commits: alone.Sum(selector: static row => (row.Commits ?? 0)),
            ConvergedLegs: group.Count(predicate: static row => row.Converged),
            Effort: group[0].Effort,
            FollowedRuns: group.Count(predicate: static row => (row.FollowedBy is not null)),
            LinesChanged: alone.Sum(selector: static row => (row.LinesChanged ?? 0)),
            // A successor's changes count only across a pair where neither run shared its worktree.
            LinesChangedAfter: alone
                .Select(selector: static row => row.FollowedBy)
                .OfType<AgentFollower>()
                .Where(predicate: next => !shared.Contains(item: next.Id))
                .Sum(selector: static next => (next.LinesChanged ?? 0)),
            MedianMinutes: Math.Round(digits: 1, value: OrderStatistics.Quantile(ascending: minutes, fraction: 0.5)),
            Model: group[0].Model,
            Runs: group.Count,
            SharedWorktreeRuns: (group.Count - alone.Count),
            States: Enum.GetValues<AgentRunState>()
                .Select(selector: state => (State: state, Count: group.Count(predicate: row => (row.State == state))))
                .Where(predicate: static entry => (entry.Count > 0))
                .ToDictionary(elementSelector: static entry => entry.Count, keySelector: static entry => entry.State),
            Tokens: group.Aggregate(func: static (sum, row) => (sum + row.Tokens), seed: default(AgentTokens)),
            UnreportedUsageRuns: group.Count(predicate: static row => (row.Tokens == default))
        );
    }

    // What a run's own records say of it. Its span runs from its start to its last turn's end, or to now while it runs.
    private sealed record Facts(AgentRunRecord Run, int Turns, AgentRunState State, double Minutes, AgentTokens Tokens, string? Observed, string? EndCommit, DateTimeOffset SpanEnd, bool Converged);
}
