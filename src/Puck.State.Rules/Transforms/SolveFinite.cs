namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // The surrounding journal scope owns rollback. Check the stored value
    // even after a successful write: a slot policy may clamp the operand.
    private static bool TryPublishSolverCell(in ArenaTransformContext context, int row, CellKey key, long wanted,
        out bool changed, out string reason) {
        changed = false;
        var arena = context.Arena;
        var time = context.Time;
        if (arena.TryReadLiveNumber(rowOrdinal: row, key: key, time: time, value: out var before) && before == wanted) {
            reason = "";
            return true;
        }
        if (!arena.TryWriteLive(rowOrdinal: row, key: key, operand: wanted, write: StateWriteKind.Set, time: time, reason: out reason)) {
            return false;
        }
        if (!arena.TryReadLiveNumber(rowOrdinal: row, key: key, time: time, value: out var after) || after != wanted) {
            reason = "solver destination did not retain the verified value";
            return false;
        }
        changed = true;
        return true;
    }
    private static bool TrySolveFinite(in ArenaTransformContext context, ArenaTransform.SolveFinite solve, out bool moved,
        out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;
        Span<ulong> restrictions = stackalloc ulong[solve.Outputs.Count];
        Span<int> assignment = stackalloc int[solve.Outputs.Count];

        for (var i = 0; i < restrictions.Length; i++) {
            var input = solve.Inputs[i];
            if (input < 0) {
                restrictions[i] = ulong.MaxValue;
            } else if (arena.TryReadLiveNumber(rowOrdinal: input, key: solve.Slot, time: context.Time, value: out var mask)) {
                restrictions[i] = unchecked((ulong)mask);
            } else {
                return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: $"solveFinite input {i} is absent", refusal: out refusal);
            }
        }

        switch (solve.Plan.Solve(restrictions: restrictions, assignment: assignment, workLimit: solve.Budget, workUsed: out _)) {
            case FiniteConstraintResult.Unsatisfiable:
                return Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "solveFinite found no satisfying assignment",
                    refusal: out refusal);
            case FiniteConstraintResult.WorkLimit:
                return Refuse(code: TransformRefusal.FiniteConstraintsUnknown, reason: "solveFinite exhausted its budget without a verdict",
                    refusal: out refusal);
            case FiniteConstraintResult.Solved:
                break;
        }

        if (!solve.Plan.Satisfies(restrictions: restrictions, assignment: assignment)) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "solveFinite assignment failed verification", refusal: out refusal);
        }

        var mark = arena.BeginScope();
        var commit = false;
        try {
            var changed = false;
            for (var i = 0; i < assignment.Length; i++) {
                if (!TryPublishSolverCell(in context, solve.Outputs[i], solve.Slot, assignment[i], out var written, out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }
                changed |= written;
            }

            commit = true;
            moved = changed;
            return Applied(refusal: out refusal);
        } finally {
            if (commit) {
                arena.Commit(mark: mark);
            } else {
                arena.Rewind(mark: mark);
            }
        }
    }
}
