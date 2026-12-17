namespace Puck.Cli.Agents;

/// <summary>What <see cref="AgentRuns.Prune"/> removed.</summary>
/// <param name="Store">The run store.</param>
/// <param name="DryRun">Whether nothing was removed: <paramref name="Removed"/> names what would have been.</param>
/// <param name="Removed">The runs removed, oldest first.</param>
/// <param name="Running">The runs whose latest turn is running, which are kept with every leg of their relay.</param>
/// <param name="Failed">Why the store was busy or individual runs could not be removed.</param>
public sealed record AgentPruneReport(string Store, bool DryRun, IReadOnlyList<string> Removed, IReadOnlyList<string> Running, IReadOnlyList<string> Failed);

/// <summary>Removes complete chains of old runs under the store's exclusive hold. A dry run is a read-only snapshot.</summary>
internal sealed class AgentPruning(AgentRunStore store, AgentTurns turns) {
    public AgentPruneReport Prune(TimeSpan age, bool dryRun, CancellationToken cancellationToken) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: age, other: TimeSpan.Zero);
        if (!Directory.Exists(path: store.Root)) { return new AgentPruneReport(Store: store.Root, DryRun: dryRun, Removed: [], Running: [], Failed: []); }
        using var hold = (dryRun ? null : store.TryBeginPrune());

        if (!dryRun && (hold is null)) {
            return new AgentPruneReport(Store: store.Root, DryRun: false, Removed: [], Running: [],
                Failed: ["The run store is busy. Retry when the current operation finishes."]);
        }
        var now = turns.Clock.GetUtcNow();
        var runs = store.Runs();
        List<string> running = [];
        var removed = new HashSet<string>(comparer: StringComparer.Ordinal);
        List<string> failed = [];
        var eligible = new HashSet<string>(comparer: StringComparer.Ordinal);

        // Neither eligibility nor age depends on the contents of a turn's event stream.
        foreach (var run in runs) {
            cancellationToken.ThrowIfCancellationRequested();
            var turn = store.LastTurn(id: run.Id);
            var launch = ((turn > 0) ? store.Turn(id: run.Id, turn: turn) : null);
            var end = ((turn > 0) ? store.End(id: run.Id, turn: turn) : null);
            var summary = ((turn > 0) ? store.Summary(id: run.Id, turn: turn) : null);

            // Stop can publish the end before the process has released the log. Keep that chain too.
            var busy = end switch {
                null => turns.IsLive(number: turn, run: run),
                { Reason: AgentEndReason.Stopped } => turns.HasWriter(id: run.Id, number: turn),
                _ => store.HasSupervisorWriter(id: run.Id, turn: turn),
            };
            if (busy) {
                running.Add(item: run.Id);
                continue;
            }
            var ended = (end?.EndedUtc
                ?? ((turn > 0) ? store.BeatUtc(id: run.Id, launch: launch, summary: summary, turn: turn) : null)
                ?? launch?.CreatedUtc
                ?? run.CreatedUtc);

            if ((now - ended) >= age) { eligible.Add(item: run.Id); }
        }
        foreach (var chain in Chains(runs: runs)) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!chain.All(predicate: run => eligible.Contains(item: run.Id))) { continue; }
            // Remove successors first. A failure leaves their predecessors and original goal available.
            foreach (var run in chain.Reverse()) {
                try {
                    if (!dryRun) { store.Remove(id: run.Id); }
                    removed.Add(item: run.Id);
                } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                    failed.Add(item: $"{run.Id}: {exception.Message}");
                    break;
                }
            }
        }

        return new AgentPruneReport(
            DryRun: dryRun,
            Failed: failed,
            Removed: [.. runs.Select(selector: static run => run.Id).Where(predicate: removed.Contains)],
            Running: running,
            Store: store.Root
        );
    }

    // The store's runs grouped by relay: each run with every run it took the work over from or handed it to.
    private static IEnumerable<IReadOnlyList<AgentRunRecord>> Chains(IReadOnlyList<AgentRunRecord> runs) {
        var byId = runs.ToDictionary(comparer: StringComparer.Ordinal, keySelector: static run => run.Id);
        var roots = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        string Root(string id) {
            var root = id;

            while (roots.TryGetValue(key: root, value: out var parent) && (parent != root)) { root = parent; }
            return (roots[id] = root);
        }
        foreach (var run in runs) {
            roots.TryAdd(key: run.Id, value: run.Id);
            if ((run.RelayOf is { } previous) && byId.ContainsKey(key: previous)) {
                roots.TryAdd(key: previous, value: previous);
                roots[Root(id: run.Id)] = Root(id: previous);
            }
        }
        return runs.GroupBy(keySelector: run => Root(id: run.Id), comparer: StringComparer.Ordinal).Select(selector: static chain => (IReadOnlyList<AgentRunRecord>)[.. chain]);
    }
}
