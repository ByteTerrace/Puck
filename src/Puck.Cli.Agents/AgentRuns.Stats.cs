using System.Globalization;
using System.Text.Json.Nodes;

using Puck.Maths;

namespace Puck.Cli.Agents;

public sealed partial class AgentRuns {
    /// <summary>
    /// Reports what the store's runs did, so a choice of CLI, model and effort can rest on this repository's own history:
    /// for each run, what it was asked to run on (or that it ran on the CLI's default, and the model its stream reported),
    /// how it ended, how long it took, the tokens it used, the commits and lines it changed, and how much the run that next
    /// took over its worktree changed after it (a relay's next leg, or any later run there); and the same summed by CLI,
    /// model and effort. It reports and recommends nothing, and it reads no quota.
    /// </summary>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The report: <c>runs</c>, one entry per run, and <c>groups</c>, one per CLI, model and effort.</returns>
    public async Task<JsonObject> StatsAsync(CancellationToken cancellationToken = default) {
        var records = store.Ids().Select(selector: id => store.Run(id: id)).OfType<AgentRunRecord>().ToList();
        var rows = new List<JsonObject>();
        var ownById = new Dictionary<string, (int Commits, int Lines)?>(comparer: StringComparer.Ordinal);
        var shared = new HashSet<string>(comparer: StringComparer.Ordinal);
        var followUps = new List<(JsonObject Row, AgentRunRecord After)>();

        foreach (var run in records) {
            cancellationToken.ThrowIfCancellationRequested();
            if (AgentCli.Named(name: run.Cli) is not { } cli) { continue; }
            var turns = store.LastTurn(id: run.Id);
            var readings = Enumerable.Range(start: 1, count: turns).Select(selector: turn => Reading(cli: cli, id: run.Id, turn: turn)).ToList();
            var (state, _) = State(id: run.Id, turn: turns);
            var minutes = 0.0;

            for (var turn = 1; turn <= turns; turn++) {
                if (store.Turn(id: run.Id, turn: turn) is not { } launch) { continue; }
                var ended = (store.End(id: run.Id, turn: turn)?.EndedUtc ?? clock.GetUtcNow());

                minutes += Math.Max(val1: 0, val2: (ended - launch.CreatedUtc).TotalMinutes);
            }
            var (input, output) = Tokens(cli: cli, readings: readings);
            var observed = readings.Select(selector: static reading => reading.Model).LastOrDefault(predicate: static model => (model is not null));
            // The run that next took this worktree over: the first one there that started after this one's last turn ended.
            var endedAt = ((turns > 0) ? store.End(id: run.Id, turn: turns)?.EndedUtc : null);
            var after = ((endedAt is { } end) ? records.Where(predicate: other => (other.Id != run.Id) && string.Equals(a: other.Worktree, b: run.Worktree, comparisonType: StringComparison.OrdinalIgnoreCase) && (other.CreatedUtc >= end)).MinBy(keySelector: static other => other.CreatedUtc) : null);
            var own = await ChangeAsync(cancellationToken: cancellationToken, from: run.BaseCommit, to: (EndCommit(id: run.Id, turns: turns) ?? after?.BaseCommit ?? "HEAD"), worktree: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);
            // A run that shared its worktree with another at the same time cannot be told apart from it in git.
            var overlapped = records.Any(predicate: other => (other.Id != run.Id) && string.Equals(a: other.Worktree, b: run.Worktree, comparisonType: StringComparison.OrdinalIgnoreCase) && Overlap(first: Span(run: run), second: Span(run: other)));
            var row = new JsonObject {
                ["id"] = run.Id,
                ["cli"] = run.Cli,
                ["model"] = (observed ?? run.Model ?? "default"),
                ["modelAsked"] = run.Model,
                ["effort"] = (run.Effort ?? "default"),
                ["relayOf"] = run.RelayOf,
                ["state"] = state,
                ["turns"] = turns,
                ["minutes"] = minutes,
                ["inputTokens"] = input,
                ["outputTokens"] = output,
                ["commits"] = own?.Commits,
                ["linesChanged"] = own?.Lines,
                ["converged"] = ((run.RelayOf is not null) && (state == "succeeded") && (own?.Commits == 0)),
                ["sharedWorktree"] = overlapped,
                ["createdUtc"] = run.CreatedUtc,
            };

            ownById[run.Id] = own;
            if (overlapped) { shared.Add(item: run.Id); }
            if (after is not null) { followUps.Add(item: (row, after)); }
            rows.Add(item: row);
        }
        foreach (var (row, after) in followUps) {
            var next = ownById.GetValueOrDefault(key: after.Id);

            row["followedBy"] = new JsonObject { ["id"] = after.Id, ["cli"] = after.Cli, ["commits"] = next?.Commits, ["linesChanged"] = next?.Lines };
        }
        var groups = new JsonArray();

        foreach (var group in rows.GroupBy(keySelector: static row => (Cli: row["cli"]!.GetValue<string>(), Model: row["model"]!.GetValue<string>(), Effort: row["effort"]!.GetValue<string>())).OrderBy(keySelector: static group => group.Key.Cli, comparer: StringComparer.Ordinal).ThenBy(keySelector: static group => group.Key.Model, comparer: StringComparer.Ordinal)) {
            var minutes = group.Select(selector: static row => row["minutes"]!.GetValue<double>()).Order().ToArray();
            var states = new JsonObject();

            foreach (var byState in group.GroupBy(keySelector: static row => row["state"]!.GetValue<string>()).OrderBy(keySelector: static byState => byState.Key, comparer: StringComparer.Ordinal)) { states[byState.Key] = byState.Count(); }
            var followed = group.Where(predicate: static row => (row["followedBy"] is JsonObject)).ToList();
            var alone = group.Where(predicate: static row => (row["sharedWorktree"]?.GetValue<bool>() is not true)).ToList();
            // Keep every successor on the individual rows, but only attribute changes across an unshared pair.
            var successors = alone.Select(selector: static row => row["followedBy"]).OfType<JsonObject>()
                .Where(predicate: next => !shared.Contains(item: next["id"]!.GetValue<string>()));

            groups.Add(item: new JsonObject {
                ["cli"] = group.Key.Cli,
                ["model"] = group.Key.Model,
                ["effort"] = group.Key.Effort,
                ["runs"] = group.Count(),
                ["states"] = states,
                ["medianMinutes"] = Math.Round(digits: 1, value: OrderStatistics.Quantile(ascending: minutes, fraction: 0.5)),
                ["inputTokens"] = group.Sum(selector: static row => row["inputTokens"]!.GetValue<long>()),
                ["outputTokens"] = group.Sum(selector: static row => row["outputTokens"]!.GetValue<long>()),
                ["commits"] = alone.Sum(selector: static row => (row["commits"]?.GetValue<int>() ?? 0)),
                ["linesChanged"] = alone.Sum(selector: static row => (row["linesChanged"]?.GetValue<int>() ?? 0)),
                ["sharedWorktreeRuns"] = (group.Count() - alone.Count),
                ["followedRuns"] = followed.Count,
                ["linesChangedAfter"] = successors.Sum(selector: static next => (next["linesChanged"]?.GetValue<int>() ?? 0)),
                ["convergedLegs"] = group.Count(predicate: static row => (row["converged"]?.GetValue<bool>() is true)),
            });
        }
        foreach (var row in rows) { row["minutes"] = Math.Round(digits: 1, value: row["minutes"]!.GetValue<double>()); }
        return new JsonObject { ["store"] = store.Root, ["runs"] = new JsonArray([.. rows]), ["groups"] = groups };
    }

    /// <summary>Describes a stats report for a reader: one line per CLI, model and effort; with <paramref name="runs"/>, one
    /// per run after them.</summary>
    /// <param name="report">The report.</param>
    /// <param name="runs">Whether to list each run too.</param>
    /// <returns>The text.</returns>
    public static string DescribeStats(JsonObject report, bool runs) {
        var text = new System.Text.StringBuilder();

        foreach (var group in (report["groups"] as JsonArray) ?? []) {
            if (text.Length > 0) { text.Append(value: '\n'); }
            text.Append(value: $"{group?["cli"]} {group?["model"]} effort {group?["effort"]}: {group?["runs"]} runs ({string.Join(separator: ", ", values: ((group?["states"] as JsonObject) ?? []).Select(selector: static state => $"{state.Value} {state.Key}"))})");
            text.Append(value: $", median {group?["medianMinutes"]} min, {group?["inputTokens"]} in / {group?["outputTokens"]} out tokens, {group?["commits"]} commits, {group?["linesChanged"]} lines");
            if (group?["sharedWorktreeRuns"]?.GetValue<int>() is > 0 and var shared) { text.Append(value: $" (not counting {shared} that shared a worktree)"); }
            text.Append(value: $"; {group?["followedRuns"]} taken over after, who changed {group?["linesChangedAfter"]} lines; {group?["convergedLegs"]} converged legs");
        }
        if (runs) {
            foreach (var row in (report["runs"] as JsonArray) ?? []) {
                text.Append(value: '\n').Append(value: $"  {row?["id"]}  {row?["cli"]} {row?["model"]} {row?["effort"]}  {row?["state"]}  {row?["minutes"]} min  {row?["commits"]?.ToString() ?? "?"} commits {row?["linesChanged"]?.ToString() ?? "?"} lines");
                if (row?["followedBy"] is JsonObject next) { text.Append(value: $"  then {next["id"]} ({next["cli"]}): {next["commits"]?.ToString() ?? "?"} commits {next["linesChanged"]?.ToString() ?? "?"} lines"); }
                if (row?["converged"]?.GetValue<bool>() is true) { text.Append(value: "  converged"); }
                if (row?["sharedWorktree"]?.GetValue<bool>() is true) { text.Append(value: "  (shared its worktree: changes not its own alone)"); }
            }
        }
        return text.ToString();
    }

    // The commit a run's last turn ended on, where its supervisor recorded one.
    private string? EndCommit(string id, int turns) => ((turns > 0) ? store.End(id: id, turn: turns)?.EndCommit : null);
    // The time a run spent working: from its start to its last turn's end, or to now while it runs.
    private (DateTimeOffset Start, DateTimeOffset End) Span(AgentRunRecord run) {
        var turns = store.LastTurn(id: run.Id);

        return (run.CreatedUtc, (((turns > 0) ? store.End(id: run.Id, turn: turns)?.EndedUtc : null) ?? clock.GetUtcNow()));
    }
    private static bool Overlap((DateTimeOffset Start, DateTimeOffset End) first, (DateTimeOffset Start, DateTimeOffset End) second) => ((first.Start < second.End) && (second.Start < first.End));
    // The tokens a run used, in and out, from its turns' usage: Claude Code reports each turn's own, while Codex and
    // Antigravity report the session's running total, so the latest turn's is the run's.
    private static (long Input, long Output) Tokens(AgentCli cli, IReadOnlyList<AgentTurnReading> readings) {
        static long Read(JsonNode? usage, params string[] members) => members.Sum(selector: member => ((usage?[member] is JsonValue value) && value.TryGetValue(value: out long count)) ? count : 0);

        if (cli == AgentCli.Claude) {
            return (readings.Sum(selector: static reading => Read(reading.Usage, "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens")), readings.Sum(selector: static reading => Read(reading.Usage, "output_tokens")));
        }
        var last = readings.LastOrDefault(predicate: static reading => (reading.Usage is not null))?.Usage;

        return ((cli == AgentCli.Codex)
            ? (Read(last, "input_tokens"), Read(last, "output_tokens", "reasoning_output_tokens"))
            : (Read(last, "input_tokens", "cache_read_tokens"), Read(last, "output_tokens", "thinking_tokens")));
    }
    // The commits and changed lines between two commits of a worktree, or null when either is unknown or git cannot say.
    private static async Task<(int Commits, int Lines)?> ChangeAsync(string worktree, string? from, string? to, CancellationToken cancellationToken) {
        if ((from is null) || (to is null) || !Directory.Exists(path: worktree)) { return null; }
        var count = await CliGit.ReadOnlyAsync(arguments: ["rev-list", "--count", $"{from}..{to}"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);
        var stat = await CliGit.ReadOnlyAsync(arguments: ["diff", "--shortstat", from, to], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);

        if ((count.ExitCode != 0) || (stat.ExitCode != 0) || !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var commits, s: count.Stdout.Trim())) { return null; }
        var lines = 0;

        foreach (var part in stat.Stdout.Split(separator: ',', options: StringSplitOptions.TrimEntries)) {
            if ((part.Contains(value: "insertion", comparisonType: StringComparison.Ordinal) || part.Contains(value: "deletion", comparisonType: StringComparison.Ordinal)) && int.TryParse(provider: CultureInfo.InvariantCulture, result: out var changed, s: part.Split(separator: ' ')[0])) { lines += changed; }
        }
        return (commits, lines);
    }
}
