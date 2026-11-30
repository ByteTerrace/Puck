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
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.FiniteConstraintsInfeasible,
                    reason: "solveFinite found no satisfying assignment", moved: out moved, refusal: out refusal);
            case FiniteConstraintResult.WorkLimit:
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.FiniteConstraintsUnknown,
                    reason: "solveFinite exhausted its budget without a verdict", moved: out moved, refusal: out refusal);
            case FiniteConstraintResult.Solved:
                break;
        }

        if (!solve.Plan.Satisfies(restrictions: restrictions, assignment: assignment)) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "solveFinite assignment failed verification", refusal: out refusal);
        }

        var count = 0L;
        var exact = false;
        if (solve.Count >= 0) {
            exact = solve.Plan.Count(restrictions: restrictions, workLimit: solve.CountBudget, workUsed: out _, count: out count)
                != FiniteConstraintResult.WorkLimit;
        }

        using var publish = new SolverPublication(in context, solve.Slot);
        for (var i = 0; i < assignment.Length; i++) {
            if (!publish.TryCell(row: solve.Outputs[i], wanted: assignment[i], refusal: out refusal)) { return false; }
        }
        return publish.TryOptionalCell(row: solve.Refusal, wanted: SolverAnswered, refusal: out refusal) &&
            publish.TryOptionalCell(row: solve.Count, wanted: count, refusal: out refusal) &&
            publish.TryOptionalCell(row: solve.CountExact, wanted: exact ? 1L : 0L, refusal: out refusal) &&
            publish.Commit(moved: out moved, refusal: out refusal);
    }
}
