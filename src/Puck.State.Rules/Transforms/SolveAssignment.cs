using System.Numerics;

namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    private static bool TrySolveAssignment(in ArenaTransformContext context, ArenaTransform.SolveAssignment solve,
        out bool moved, out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;
        var time = context.Time;
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTargets, key: solve.Slot, time: time, value: out var input)) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "assignment target mask is absent", refusal: out refusal);
        }
        var targets = unchecked((ulong)input);
        if (solve.CheckOnly) {
            Span<int> manual = stackalloc int[solve.Sources.Count];
            for (var i = 0; i < manual.Length; i++) {
                if (!arena.TryReadLiveNumber(rowOrdinal: solve.Sources[i], key: solve.Slot, time: time, value: out var value) ||
                    value is < 0 or > 63) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "assignment is illegal", refusal: out refusal);
                }
                manual[i] = (int)value;
            }
            return solve.Model.Satisfies(manual, targets)
                ? Applied(refusal: out refusal)
                : Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "assignment is illegal", refusal: out refusal);
        }

        targets = solve.Model.NormalizeTargets(targets);
        var saved = (solve.Checkpoint >= 0 && arena.TryRead(rowOrdinal: solve.Checkpoint, key: solve.Slot, value: out var valueAtCheckpoint) &&
            valueAtCheckpoint.Kind == CellKind.Text) ? valueAtCheckpoint.AsText : "";
        var previous = saved.Length == 0 ? null : solve.Model.Decode(saved);
        WeightedAssignment.Work work = default;
        WeightedAssignment.Solution? result;
        if (previous?.Available == targets) {
            result = previous;
        } else if (previous is { } prior && (targets & ~prior.Available) == 0 && BitOperations.IsPow2(prior.Available & ~targets)) {
            result = solve.Model.Withdraw(prior, BitOperations.TrailingZeroCount(prior.Available & ~targets), out work, solve.Budget);
        } else {
            result = solve.Model.Solve(targets, out work, solve.Budget);
        }

        if (result is null) {
            return work.Exhausted
                ? Refuse(code: TransformRefusal.FiniteConstraintsUnknown, reason: "assignment work budget exhausted", refusal: out refusal)
                : Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "no legal assignment", refusal: out refusal);
        }
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTargets, key: solve.Slot, time: time, value: out var current) ||
            current != input || (!ReferenceEquals(result, previous) && !solve.Model.Verify(result, targets))) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "assignment proposal is stale or not certified", refusal: out refusal);
        }

        var mark = arena.BeginScope();
        var commit = false;
        var changed = false;
        try {
            for (var source = 0; source < solve.Sources.Count; source++) {
                if (!TryPublishSolverCell(in context, solve.Sources[source], solve.Slot, result.Targets[source], out var written, out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }
                changed |= written;
            }
            if (solve.WorkRow >= 0) {
                if (!TryPublishSolverCell(in context, solve.WorkRow, solve.Slot, work.Total, out var written, out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }
                changed |= written;
            }
            if (solve.Checkpoint >= 0 && !ReferenceEquals(result, previous)) {
                if (!arena.TryWriteText(rowOrdinal: solve.Checkpoint, key: solve.Slot, text: solve.Model.Encode(result), reason: out var checkpointReason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: checkpointReason, refusal: out refusal);
                }
                changed = true;
            }
            commit = true;
            moved = changed;
            return Applied(refusal: out refusal);
        } finally {
            if (commit) { arena.Commit(mark: mark); } else { arena.Rewind(mark: mark); }
        }

    }
}
