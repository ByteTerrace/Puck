using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static ArenaTransform.SolveAssignment ResolveAssignment(RuleCompileContext context, StateTransform.SolveFinite solve,
        AssignmentModel assignment, List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        int Slot(StateChannelRef? reference, CellKind kind, bool write) {
            var (ordinal, row) = ResolveConstraintSlot(context, reference, kind, "assignment", ruleName);
            if (write && (writes.Contains(ordinal) || reads.Contains(ordinal))) {
                throw Invalid(detail: $"assignment repeats or aliases output '{row.Name}'");
            }
            (write ? writes : reads).Add(ordinal);
            return ordinal;
        }

        if (solve.Relations is not { Count: 0 }) {
            throw Invalid(detail: "assignment uses weighted matching; a relation between two selected targets is not an assignment constraint");
        }
        if (solve.Variables is not { Count: > 0 and <= 16 } || assignment.Costs is not { } costs ||
            costs.Count != solve.Variables.Count || costs[0] is not { Count: > 0 and <= 64 } first ||
            solve.Variables.Count > first.Count || solve.Budget is < 1 or > 200_000 ||
            (assignment.CheckOnly && (assignment.Checkpoint is not null || assignment.Work is not null))) {
            throw Invalid(detail: "assignment needs 1–16 sources, up to 64 targets, one cost per source/target, and a budget of 1–200000; checkOnly has no outputs");
        }

        var input = Slot(assignment.OpenTargets, CellKind.Int, write: false);
        var sources = new int[solve.Variables.Count];
        var domains = new ulong[sources.Length];
        var matrix = new int[sources.Length, first.Count];
        var seen = new HashSet<int>();
        for (var i = 0; i < sources.Length; i++) {
            if (solve.Variables[i] is not { Domain: not 0, From: null } source || costs[i] is not { } row || row.Count != first.Count) {
                throw Invalid(detail: $"assignment source {i} needs a fixed nonempty domain and a complete cost vector; use openTargets for live withdrawals");
            }
            var bits = unchecked((ulong)source.Domain);
            if (BitOperations.Log2(bits) >= row.Count) {
                throw Invalid(detail: $"assignment source {i} names a target outside its cost vector");
            }
            var dest = Slot(source.Into, CellKind.Int, write: !assignment.CheckOnly);
            if (!seen.Add(dest) || dest == input) {
                throw Invalid(detail: $"assignment source {i} aliases another slot");
            }
            var (low, high) = context.FindRowAt(rowOrdinal: dest)!.AdmittedRange(symbols: null);
            if (!assignment.CheckOnly && (BitOperations.TrailingZeroCount(bits) < low || BitOperations.Log2(bits) > high)) {
                throw Invalid(detail: $"assignment source {i}'s domain exceeds its output slot");
            }
            sources[i] = dest;
            domains[i] = bits;
            for (var target = 0; target < row.Count; target++) { matrix[i, target] = row[target]; }
        }

        var checkpoint = assignment.Checkpoint is null ? -1 : Slot(assignment.Checkpoint, CellKind.Text, write: true);
        if (checkpoint >= 0) {
            if (!context.AdmitsSolverCheckpoint(assignment.Checkpoint!.Spelling)) {
                throw Invalid(detail: "assignment checkpoint must use an explicit ruleOwned text slot");
            }
            reads.Add(checkpoint);
        }
        var work = assignment.Work is null ? -1 : Slot(assignment.Work, CellKind.Int, write: true);
        if (work >= 0) {
            var (low, high) = context.FindRowAt(rowOrdinal: work)!.AdmittedRange(symbols: null);
            if (low > 0 || high < solve.Budget) { throw Invalid(detail: "assignment work slot must admit 0 through the budget"); }
        }
        return new ArenaTransform.SolveAssignment(new WeightedAssignment(matrix, domains), input, checkpoint, work,
            sources, InternKey(context: context, name: StateRow.SlotKey.Value), solve.Budget, assignment.CheckOnly);
    }

    private static RuleWork AssignmentWork(RuleCompileContext context, ArenaTransform.SolveAssignment solve) {
        if (solve.CheckOnly) { return RuleWork.Known(units: 64L + (12L * solve.Sources.Count)); }
        // Heap operations are logarithmic in a frontier bounded by the fixed candidate graph.
        var work = RuleWork.Known(units: 12_288L + (24L * solve.Budget));
        foreach (var row in solve.Sources) { work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row); }
        return work;
    }
}
