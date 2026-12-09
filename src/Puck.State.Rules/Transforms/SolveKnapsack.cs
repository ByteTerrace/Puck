namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    private static bool TrySolveKnapsack(in ArenaTransformContext context, ArenaTransform.SolveKnapsack solve,
        out bool moved, out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;

        if (!arena.TryReadLiveNumber(rowOrdinal: solve.Capacity, key: solve.Slot, time: context.Time, value: out var capacity) ||
            (capacity is < 0 or > ChoiceKnapsack.MaxCapacity)) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "knapsack capacity must be 0–1024", refusal: out refusal);
        }
        Span<int> items = stackalloc int[solve.Groups.Count];

        if (solve.CheckOnly) {
            for (var i = 0; (i < items.Length); i++) {
                if (!arena.TryReadLiveNumber(rowOrdinal: solve.Groups[i], key: solve.Slot, time: context.Time, value: out var item) ||
                    (item is < 0 or > 63)) {
                    return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                        reason: "knapsack choice is illegal", moved: out moved, refusal: out refusal);
                }
                items[i] = ((int)item);
            }
            if (!solve.Model.Satisfies(capacity: ((int)capacity), items: items)) {
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                    reason: "knapsack choice is illegal", moved: out moved, refusal: out refusal);
            }
            if (solve.Refusal < 0) { return Applied(refusal: out refusal); }
            using var check = new Publication(in context, solve.Slot);

            return (check.TryOptionalCell(row: solve.Refusal, wanted: SolverAnswered, refusal: out refusal) &&
                check.Commit(moved: out moved, refusal: out refusal));
        }
        var limit = ((int)capacity);

        if (solve.Model.SolveWork(capacity: limit) > solve.Budget) {
            return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteUnknown,
                reason: "knapsack budget exhausted", moved: out moved, refusal: out refusal);
        }
        var variant = 0L;

        if ((solve.Variant >= 0) && !arena.TryReadLiveNumber(rowOrdinal: solve.Variant, key: solve.Slot, time: context.Time, value: out variant)) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "knapsack variant is absent", refusal: out refusal);
        }
        using var table = arena.Scratch.Rent<long>(length: solve.Model.TableLength(capacity: limit));

        switch (solve.Model.Solve(limit, items, solve.Budget, variant, table.Span, out var ties)) {
            case FiniteConstraintResult.WorkLimit:
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteUnknown,
                    reason: "knapsack budget exhausted", moved: out moved, refusal: out refusal);
            case FiniteConstraintResult.Unsatisfiable:
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                    reason: "no legal knapsack choice", moved: out moved, refusal: out refusal);
        }
        if (!solve.Model.Satisfies(capacity: limit, items: items)) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "knapsack proposal failed verification", refusal: out refusal);
        }

        using var publish = new Publication(in context, solve.Slot);

        for (var i = 0; (i < items.Length); i++) {
            if (!publish.TryCell(row: solve.Groups[i], wanted: items[i], refusal: out refusal)) { return false; }
        }
        return (publish.TryOptionalCell(row: solve.Optimum, wanted: solve.Model.ValueOf(items: items), refusal: out refusal) &&
            publish.TryOptionalCell(row: solve.Ties, wanted: ties, refusal: out refusal) &&
            publish.TryOptionalCell(row: solve.Refusal, wanted: SolverAnswered, refusal: out refusal) &&
            publish.Commit(moved: out moved, refusal: out refusal));
    }
}
