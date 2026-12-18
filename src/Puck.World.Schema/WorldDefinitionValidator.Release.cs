namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // Only document-local checks. The host supplies the machine and vocabulary hooks, files, neighbours,
    // pricing and rule programs. New partitions get no permission to travel by default.
    private static bool Portable(WorldValidationPartition partition) => partition.Name is
        "prototypes" or "placements" or "curves" or "looks" or "looks.assignment" or
        "metadata" or "replays" or "highlights" or "storage" or "captures" or "schedule" or "views.nestingDepth";

    internal static string[] ProveSections(WorldDefinition drawn) {
        // A private stream is sampled by the installing authority. Its resolved bindings need not
        // resemble those of the preview. Do not even record the preview's verdict.
        if (drawn.AuthoredState.Any(static row => row.Draw?.PrivateStream == true)) { return []; }
        var definition = WorldStateSettlement.SettleBeforeAdmission(drawn);
        if (!TryValidatePoolExpansion(definition, out _)) { return []; }
        var passed = new List<string>();
        foreach (var partition in Partitions) {
            if (!Portable(partition)) { continue; }
            var run = new WorldValidationRun { Definition = definition, Deferred = new List<string>() };
            RunPartition(partition, run, null, partition.UnitsIn(definition));
            if (run.Errors.Count == 0 && run.Deferred.Count == 0 &&
                !run.Reads.Contains(WorldDocumentInput.DocumentDirectory)) {
                passed.Add(partition.Name);
            }
        }
        return [.. passed];
    }

    internal static IReadOnlyList<int>?[] PlanRelease(IReadOnlySet<string> passed, WorldDocumentInputs changes) {
        var plan = new IReadOnlyList<int>?[Partitions.Count];
        for (var i = 0; i < plan.Length; i++) {
            var partition = Partitions[i];
            if (!Portable(partition) || !passed.Contains(partition.Name) || changes.Overlaps(partition.Reads)) {
                plan[i] = WholePartition;
            }
        }
        return plan;
    }
}
