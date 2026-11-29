namespace Puck.State.Rules;

public static partial class ArenaTransforms {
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
                var row = solve.Outputs[i];
                var value = assignment[i];
                if (arena.TryReadLiveNumber(rowOrdinal: row, key: solve.Slot, time: context.Time, value: out var before) && before == value) {
                    continue;
                }

                if (!arena.TryWriteLive(rowOrdinal: row, key: solve.Slot, operand: value, write: StateWriteKind.Set,
                    time: context.Time, reason: out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }

                if (!arena.TryReadLiveNumber(rowOrdinal: row, key: solve.Slot, time: context.Time, value: out var after) || after != value) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "solveFinite output did not retain the verified value",
                        refusal: out refusal);
                }

                changed = true;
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
