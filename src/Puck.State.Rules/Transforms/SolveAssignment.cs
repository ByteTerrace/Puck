using System.Numerics;

namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    private static bool TrySolveAssignment(in ArenaTransformContext context, ArenaTransform.SolveAssignment solve,
        out bool moved, out EffectRefusal refusal) {
        moved = false;
        var arena = context.Arena;
        var time = context.Time;

        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTargets, key: solve.Slot, time: time, value: out var input)) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "assignment target mask is absent", refusal: out refusal);
        }
        var targets = unchecked((ulong)input);

        if (solve.CheckOnly) {
            Span<int> manual = stackalloc int[solve.Sources.Count];

            for (var i = 0; (i < manual.Length); i++) {
                if (!arena.TryReadLiveNumber(rowOrdinal: solve.Sources[i], key: solve.Slot, time: time, value: out var value) ||
                    (value is < 0 or > 63)) {
                    return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                        reason: "assignment is illegal", moved: out moved, refusal: out refusal);
                }
                manual[i] = ((int)value);
            }
            if (!solve.Model.Satisfies(assignment: manual, available: targets)) {
                return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                    reason: "assignment is illegal", moved: out moved, refusal: out refusal);
            }
            if (solve.Refusal < 0) { return Applied(refusal: out refusal); }
            using var check = new Publication(in context, solve.Slot);

            return (check.TryCell(row: solve.Refusal, wanted: SolverAnswered, refusal: out refusal) &&
                check.Commit(moved: out moved, refusal: out refusal));
        }

        targets = solve.Model.NormalizeTargets(targets: targets);
        var saved = (((solve.Checkpoint >= 0) && arena.TryRead(rowOrdinal: solve.Checkpoint, key: solve.Slot, value: out var valueAtCheckpoint) &&
            (valueAtCheckpoint.Kind == CellKind.Text)) ? valueAtCheckpoint.AsText : "");
        var previous = ((saved.Length == 0) ? null : solve.Model.Decode(text: saved));
        WeightedAssignment.Work work = default;
        WeightedAssignment.Solution? result;

        if (previous?.Available == targets) {
            result = previous;
        } else if ((previous is { } prior) && ((targets & ~prior.Available) == 0) && BitOperations.IsPow2(value: prior.Available & ~targets)) {
            result = solve.Model.Withdraw(prior, BitOperations.TrailingZeroCount(value: prior.Available & ~targets), out work, solve.Budget);
        } else {
            result = solve.Model.Solve(targets, out work, solve.Budget);
        }

        if (result is null) {
            return (work.Exhausted
                ? SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteUnknown,
                    reason: "assignment work budget exhausted", moved: out moved, refusal: out refusal)
                : SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteInfeasible,
                    reason: "no legal assignment", moved: out moved, refusal: out refusal));
        }
        if (!arena.TryReadLiveNumber(rowOrdinal: solve.OpenTargets, key: solve.Slot, time: time, value: out var current) ||
            (current != input) || (!ReferenceEquals(objA: result, objB: previous) && !solve.Model.Verify(currentAvailable: targets, solution: result))) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "assignment proposal is stale or not certified", refusal: out refusal);
        }

        // The checkpoint keeps the solver's own answer; the turns a variant asks for are taken from it on every firing,
        // so a repair always starts from the same certificate and a changed variant needs no fresh solve.
        var turns = 0L;

        if ((solve.Variant >= 0) && !arena.TryReadLiveNumber(rowOrdinal: solve.Variant, key: solve.Slot, time: time, value: out turns)) {
            return Refuse(code: TransformRefusal.SolveFiniteState, reason: "assignment variant is absent", refusal: out refusal);
        }
        var published = solve.Model.Turn(result, turns, probe: (solve.Alternatives >= 0), out var turnWork, out var alternative,
            budget: (solve.Budget - work.Total));

        if (published is null) {
            return SolverVerdict(context: in context, refusalRow: solve.Refusal, slot: solve.Slot, code: TransformRefusal.SolveFiniteUnknown,
                reason: "assignment work budget exhausted", moved: out moved, refusal: out refusal);
        }

        using var publish = new Publication(in context, solve.Slot);

        for (var source = 0; (source < solve.Sources.Count); source++) {
            if (!publish.TryCell(row: solve.Sources[source], wanted: published.Targets[source], refusal: out refusal)) { return false; }
        }
        if (!publish.TryOptionalCell(row: solve.WorkRow, wanted: (work.Total + turnWork.Total), refusal: out refusal) ||
            !publish.TryOptionalCell(row: solve.Optimum, wanted: published.Cost, refusal: out refusal) ||
            !publish.TryOptionalCell(row: solve.Alternatives, wanted: (alternative ? 1L : 0L), refusal: out refusal) ||
            !publish.TryOptionalCell(row: solve.Refusal, wanted: SolverAnswered, refusal: out refusal)) {
            return false;
        }
        if ((solve.Checkpoint >= 0) && !ReferenceEquals(objA: result, objB: previous) &&
            !publish.TryText(row: solve.Checkpoint, text: solve.Model.Encode(solution: result), refusal: out refusal)) {
            return false;
        }
        return publish.Commit(moved: out moved, refusal: out refusal);
    }
}
