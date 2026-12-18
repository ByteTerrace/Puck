using System.Text;
using System.Text.Json;
using Puck.Confinement;

namespace Puck.Cli.Agents;

/// <summary>The objective and current constraints are shared by a chain. Guidance comes from the checkout at delivery.</summary>
internal sealed record AgentMission(string Goal, IReadOnlyList<string> Obligations, string? Constraints = null) {
    private const string FileName = "mission.json";

    internal static AgentMission Read(AgentRunStore store, AgentRunRecord run) {
        var root = AgentRelays.Legs(run: run, store: store)[0];
        var path = store.FileOf(id: root.Id, name: FileName);

        if (File.Exists(path: path)) {
            return (JsonSerializer.Deserialize(utf8Json: AtomicFile.ReadAllBytes(path: path), jsonTypeInfo: AgentStoreContext.Default.AgentMission)
                ?? throw new InvalidDataException(message: $"Invalid mission at {path}"));
        }
        var prompt = store.PromptOf(id: root.Id, turn: 1);

        return new AgentMission(Goal: (File.Exists(path: prompt) ? File.ReadAllText(path: prompt) : "(no goal recorded)"), Constraints: null, Obligations: ["goal"]);
    }
    internal void Save(AgentRunStore store, AgentRunRecord run) {
        var root = AgentRelays.Legs(run: run, store: store)[0];
        using var pending = AtomicFile.StageAllBytes(path: store.FileOf(id: root.Id, name: FileName), bytes: JsonSerializer.SerializeToUtf8Bytes(value: this, jsonTypeInfo: AgentStoreContext.Default.AgentMission));

        pending.Commit();
    }
    /// <summary>The input for a turn or a live message: the message, then each part of the mission the session has not
    /// received. A new session (<paramref name="seen"/> null) receives every part; a continued one only what changed
    /// since, so a correction or a check's feedback is not followed by the whole goal again.</summary>
    internal string Compose(AgentRunRecord run, string? message, string? seen) {
        var guidance = Path.Combine(path1: run.Worktree, path2: ".agents/working-terms.md");
        var text = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(value: message)) { text.Append(value: message.Trim()).Append(value: "\n\n"); }
        foreach (var part in ((ReadOnlySpan<string?>)[
            $"## Goal for run {run.Id}\n{Goal.Trim()}\n",
            (string.IsNullOrWhiteSpace(value: Constraints) ? null : $"## Current constraints\n{Constraints.Trim()}\n"),
            $"## Your environment\n{run.Cli.BatonHint}\n{(File.Exists(path: guidance) ? File.ReadAllText(path: guidance).Trim() : string.Empty)}\n",
            $"""
            ## Hand-off
            Report these obligation ids: {string.Join(separator: ", ", values: Obligations)}.
            Begin the hand-off with one plain line per id. Use PUCK <id> passed <full HEAD hash> <evidence> or PUCK <id> failed|blocked|unverified <why>.
            Name demonstrated defects and fixing commits. Close with outstanding work, unverified claims and up to three tooling surprises.
            If the work meets the goal and all obligations pass, put PUCK converged on its own line. The lead decides acceptance.

            """,
        ])) {
            if ((part is not null) && !(seen?.Contains(comparisonType: StringComparison.Ordinal, value: part) ?? false)) { text.Append(value: part); }
        }
        return text.ToString();
    }
    /// <summary>What the session of a run has received through a turn: each started turn's input and each live message
    /// its CLI accepted.</summary>
    internal static string Seen(AgentRunStore store, string id, int through) {
        var text = new StringBuilder();

        for (var turn = 1; (turn <= through); turn++) {
            if (store.End(id: id, turn: turn) is { Reason: AgentEndReason.NotStarted }) { continue; }
            if (File.Exists(path: store.PromptOf(id: id, turn: turn))) { text.Append(value: File.ReadAllText(path: store.PromptOf(id: id, turn: turn))); }
            foreach (var sent in new AgentMail(id: id, store: store, turn: turn).Sent()) { text.Append(value: sent); }
        }
        return text.ToString();
    }
    internal AgentEvidence[] Ledger(AgentTurnReading reading, string? revision, bool clean) {
        var lines = (reading.Message ?? string.Empty).Split(options: StringSplitOptions.TrimEntries, separator: '\n');

        return [.. Obligations.Select(selector: Report)];

        AgentEvidence Report(string id) {
            var rows = lines.Where(predicate: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: $"PUCK {id} ")).ToArray();

            if (rows.Length != 1) { return new AgentEvidence(Id: id, State: "unverified", Detail: "missing or duplicate evidence"); }
            var parts = rows[0].Split(count: 5, options: StringSplitOptions.RemoveEmptyEntries, separator: ' ');

            if ((parts.Length >= 4) && (parts[2] is "failed" or "blocked" or "unverified")) {
                return new AgentEvidence(Id: id, State: parts[2], Detail: string.Join(separator: " ", value: parts[3..]));
            }
            if ((parts.Length == 5) && (parts[2] == "passed") && (parts[3] == revision) && clean && !string.IsNullOrWhiteSpace(value: parts[4])) {
                return new AgentEvidence(Id: id, State: "passed", Revision: revision, Detail: parts[4]);
            }
            return new AgentEvidence(Id: id, State: "unverified", Detail: "dirty tree, stale or incomplete evidence");
        }
    }
    internal bool Converged(AgentTurnReading reading, string? revision, bool clean) =>
        (reading.Succeeded && clean && (revision is not null) &&
        (reading.Message ?? string.Empty).Split(options: StringSplitOptions.TrimEntries, separator: '\n').Contains(value: "PUCK converged", comparer: StringComparer.Ordinal) &&
        Ledger(clean: clean, reading: reading, revision: revision).All(predicate: static row => (row.State == "passed")));
}

public sealed record AgentEvidence(string Id, string State, string Detail, string? Revision = null);
