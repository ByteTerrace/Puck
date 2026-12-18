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
    internal string Compose(AgentRunRecord run, string? message) {
        var guidance = Path.Combine(path1: run.Worktree, path2: ".agents/working-terms.md");
        var text = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(value: message)) { text.AppendLine(value: message.Trim()).AppendLine(); }
        text.AppendLine(value: $"## Goal for run {run.Id}").AppendLine(value: Goal);
        if (!string.IsNullOrWhiteSpace(value: Constraints)) { text.AppendLine(value: "## Current constraints").AppendLine(value: Constraints); }
        text.AppendLine(value: "## Your environment").AppendLine(value: run.Cli.BatonHint);
        if (File.Exists(path: guidance)) { text.AppendLine(value: File.ReadAllText(path: guidance)); }
        text.AppendLine(value: "## Hand-off");
        text.AppendLine(value: $"Report these obligation ids: {string.Join(separator: ", ", values: Obligations)}.");
        text.AppendLine(value: "Begin the hand-off with one plain line per id. Use PUCK <id> passed <full HEAD hash> <evidence> or PUCK <id> failed|blocked|unverified <why>.");
        text.AppendLine(value: "Name demonstrated defects and fixing commits. Close with outstanding work, unverified claims and up to three tooling surprises.");
        text.AppendLine(value: "If the work meets the goal and all obligations pass, put PUCK converged on its own line. The lead decides acceptance.");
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
