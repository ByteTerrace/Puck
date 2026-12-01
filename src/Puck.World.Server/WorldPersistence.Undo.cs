namespace Puck.World.Server;

public sealed partial class WorldPersistence {
    // A checkpoint's undo payload is untrusted state. Validate it against a separately constructed arena before
    // adopting any document, clock, or ledger on the live host.
    private StateArena PrepareCheckpointArena(WorldServerCheckpoint server, WorldRuleCompilation compilation) {
        var definition = compilation.Definition;

        var time = new ArenaTime(Tick: server.LastCompletedTick, EngineTick: server.LastCompletedEngineTicks,
            TicksPerSecond: definition.SimulationRateHz, Dynamics: definition.Dynamics);

        var candidate = WorldStateReader.Restore(definition: definition, snapshot: server.Arena, time: in time);

        candidate.ConfigureUndo(plans: compilation.Groups.Where(predicate: group => (group.Undo is not null)).Select(selector: group => group.Undo!).ToArray());
        if (!candidate.TryRestoreKeys(names: server.Arena.Keys, reason: out var reason) ||
            !candidate.ValidateUndoSnapshot((server.Undo ?? new ArenaUndoSnapshot(Groups: [])), out reason)) {
            throw new InvalidOperationException(message: $"the checkpoint's retained turns do not validate: {reason}");
        }
        if (candidate.Keys.Count != server.Arena.Keys.Length) {
            throw new InvalidOperationException(message: "the checkpoint's key ledger omits an authored key");
        }
        foreach (var group in (server.Undo?.Groups ?? [])) {
            var progress = server.RuleGroups.FirstOrDefault(predicate: item => (item.Group == group.Name));

            if ((group.Pending is not null) != progress.Running) {
                throw new InvalidOperationException(message: $"the checkpoint's pending undo turn '{group.Name}' disagrees with its rule-group progress");
            }
        }
        return candidate;
    }
}
