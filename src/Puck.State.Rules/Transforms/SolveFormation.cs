using System.Numerics;

namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    private static bool TrySolveFormation(in ArenaTransformContext context, ArenaTransform.SolveFormation solve,
        out bool moved, out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;
        var time = context.Time;
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTiles, key: solve.Slot, time: time, value: out var input)) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "formation tile mask is absent", refusal: out refusal);
        }
        var tiles = unchecked((ulong)input);
        if (solve.CheckOnly) {
            Span<int> manual = stackalloc int[solve.Units.Count];
            for (var i = 0; i < manual.Length; i++) {
                if (!arena.TryReadLiveNumber(rowOrdinal: solve.Units[i], key: solve.Slot, time: time, value: out var value) ||
                    value is < 0 or > 63) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "formation placement is illegal", refusal: out refusal);
                }
                manual[i] = (int)value;
            }
            return solve.Model.Satisfies(manual, tiles)
                ? Applied(refusal: out refusal)
                : Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "formation placement is illegal", refusal: out refusal);
        }

        tiles = solve.Model.NormalizeTiles(tiles);
        var saved = (solve.Checkpoint >= 0 && arena.TryRead(rowOrdinal: solve.Checkpoint, key: solve.Slot, value: out var valueAtCheckpoint) &&
            valueAtCheckpoint.Kind == CellKind.Text) ? valueAtCheckpoint.AsText : "";
        var previous = saved.Length == 0 ? null : solve.Model.Decode(saved);
        FormationAssignment.Work work = default;
        FormationAssignment.Solution? result;
        if (previous?.Available == tiles) {
            result = previous;
        } else if (previous is { } prior && (tiles & ~prior.Available) == 0 && BitOperations.IsPow2(prior.Available & ~tiles)) {
            result = solve.Model.Withdraw(prior, BitOperations.TrailingZeroCount(prior.Available & ~tiles), out work, solve.Budget);
        } else {
            result = solve.Model.Solve(tiles, out work, solve.Budget);
        }

        if (result is null) {
            return work.Exhausted
                ? Refuse(code: TransformRefusal.FiniteConstraintsUnknown, reason: "formation work budget exhausted", refusal: out refusal)
                : Refuse(code: TransformRefusal.FiniteConstraintsInfeasible, reason: "no legal formation", refusal: out refusal);
        }
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTiles, key: solve.Slot, time: time, value: out var current) ||
            current != input || (!ReferenceEquals(result, previous) && !solve.Model.Verify(result, tiles))) {
            return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: "formation proposal is stale or not certified", refusal: out refusal);
        }

        var mark = arena.BeginScope();
        var commit = false;
        var changed = false;
        try {
            for (var unit = 0; unit < solve.Units.Count; unit++) {
                if (!WriteNumber(solve.Units[unit], result.Tiles[unit], out var reason)) {
                    return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: reason, refusal: out refusal);
                }
            }
            if (solve.WorkRow >= 0 && !WriteNumber(solve.WorkRow, work.Total, out var workReason)) {
                return Refuse(code: TransformRefusal.FiniteConstraintsState, reason: workReason, refusal: out refusal);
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

        bool WriteNumber(int row, long wanted, out string reason) {
            if (arena.TryReadLiveNumber(rowOrdinal: row, key: solve.Slot, time: time, value: out var before) && before == wanted) {
                reason = "";
                return true;
            }
            if (!arena.TryWriteLive(rowOrdinal: row, key: solve.Slot, operand: wanted, write: StateWriteKind.Set, time: time, reason: out reason)) {
                return false;
            }
            if (!arena.TryReadLiveNumber(rowOrdinal: row, key: solve.Slot, time: time, value: out var after) || after != wanted) {
                reason = "formation destination did not retain its value";
                return false;
            }
            changed = true;
            return true;
        }
    }
}
