namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    private static bool TrySolveKnapsack(in ArenaTransformContext context, ArenaTransform.SolveKnapsack solve,
        out bool moved, out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.Capacity, key: solve.Slot, time: context.Time, value: out var capacity) ||
            capacity is < 0 or > ChoiceKnapsack.MaxCapacity) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "knapsack capacity must be 0–1024", refusal: out refusal);
        }
        Span<int> items = stackalloc int[solve.Groups.Count];
        if (solve.CheckOnly) {
            for (var i = 0; i < items.Length; i++) {
                if (!arena.TryReadLiveNumber(rowOrdinal: solve.Groups[i], key: solve.Slot, time: context.Time, value: out var item) ||
                    item is < 0 or > 63) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "knapsack choice is illegal", refusal: out refusal);
                }
                items[i] = (int)item;
            }
            return solve.Model.Satisfies(items, (int)capacity)
                ? Applied(refusal: out refusal)
                : Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "knapsack choice is illegal", refusal: out refusal);
        }
        var limit = (int)capacity;
        if (solve.Model.FillWork(limit) > solve.Budget) {
            return Refuse(code: TransformRefusal.FiniteConstraintsUnknown, reason: "knapsack budget exhausted before filling the table", refusal: out refusal);
        }
        using var table = arena.Scratch.Rent<long>(length: solve.Model.TableLength(limit));
        switch (solve.Model.Solve(limit, items, solve.Budget, table.Span)) {
            case FiniteConstraintResult.WorkLimit:
                return Refuse(code: TransformRefusal.FiniteConstraintsUnknown, reason: "knapsack budget exhausted", refusal: out refusal);
            case FiniteConstraintResult.Unsatisfiable:
                return Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "no legal knapsack choice", refusal: out refusal);
        }
        if (!solve.Model.Satisfies(items, limit)) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "knapsack proposal failed verification", refusal: out refusal);
        }

        var mark = arena.BeginScope();
        var commit = false;
        var changed = false;
        try {
            for (var i = 0; i < items.Length; i++) {
                if (!TryPublishSolverCell(in context, solve.Groups[i], solve.Slot, items[i], out var written, out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }
                changed |= written;
            }
            commit = true;
            moved = changed;
            return Applied(refusal: out refusal);
        } finally {
            if (commit) { arena.Commit(mark: mark); } else { arena.Rewind(mark: mark); }
        }
    }
}
