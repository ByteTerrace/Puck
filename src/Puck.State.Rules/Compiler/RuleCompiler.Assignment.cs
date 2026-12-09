using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static ArenaTransform.SolveAssignment ResolveAssignment(RuleCompileContext context, StateTransform.SolveFinite solve,
        AssignmentModel assignment, List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        int Slot(StateChannelRef? reference, CellKind kind, bool write) {
            var (ordinal, row) = ResolveConstraintSlot(context: context, kind: kind, model: "assignment", reference: reference, ruleName: ruleName);
            if (write && (writes.Contains(item: ordinal) || reads.Contains(item: ordinal))) {
                throw Invalid(detail: $"assignment repeats or aliases output '{row.Name}'");
            }
            (write ? writes : reads).Add(item: ordinal);
            return ordinal;
        }

        if (solve.Relations is not { Count: 0 }) {
            throw Invalid(detail: "assignment uses weighted matching; a relation between two selected targets is not an assignment constraint");
        }
        if ((solve.Variables is not { Count: > 0 and <= 16 }) || (assignment.Costs is not { } costs) ||
            (costs.Count != solve.Variables.Count) || (costs[0] is not { Count: > 0 and <= 64 } first) ||
            (solve.Variables.Count > first.Count) || (solve.Budget is < 1 or > 200_000) ||
            (assignment.CheckOnly && ((assignment.Checkpoint is not null) || (assignment.Work is not null)))) {
            throw Invalid(detail: "assignment needs 1–16 sources, up to 64 targets, one cost per source/target, and a budget of 1–200000; checkOnly has no outputs");
        }

        var input = Slot(assignment.OpenTargets, CellKind.Int, write: false);
        var sources = new int[solve.Variables.Count];
        var domains = new ulong[sources.Length];
        var matrix = new int[sources.Length, first.Count];
        var seen = new HashSet<int>();

        for (var i = 0; (i < sources.Length); i++) {
            if ((solve.Variables[i] is not { Domain: not 0, From: null } source) || (costs[i] is not { } row) || (row.Count != first.Count)) {
                throw Invalid(detail: $"assignment source {i} needs a fixed nonempty domain and a complete cost vector; use openTargets for live withdrawals");
            }
            var bits = unchecked((ulong)source.Domain);

            if (BitOperations.Log2(value: bits) >= row.Count) {
                throw Invalid(detail: $"assignment source {i} names a target outside its cost vector");
            }
            var dest = Slot(source.Into, CellKind.Int, write: !assignment.CheckOnly);

            if (!seen.Add(item: dest) || (dest == input)) {
                throw Invalid(detail: $"assignment source {i} aliases another slot");
            }
            var (low, high) = context.FindRowAt(rowOrdinal: dest)!.AdmittedRange(symbols: null);
            if (!assignment.CheckOnly && ((BitOperations.TrailingZeroCount(value: bits) < low) || (BitOperations.Log2(value: bits) > high))) {
                throw Invalid(detail: $"assignment source {i}'s domain exceeds its output slot");
            }
            sources[i] = dest;
            domains[i] = bits;
            for (var target = 0; (target < row.Count); target++) { matrix[i, target] = row[target]; }
        }

        var checkpoint = ((assignment.Checkpoint is null) ? -1 : Slot(assignment.Checkpoint, CellKind.Text, write: true));

        if (checkpoint >= 0) {
            if (!context.AdmitsPublication(name: assignment.Checkpoint!.Spelling)) {
                throw Invalid(detail: "assignment checkpoint must use an explicit ruleOwned text slot");
            }
            reads.Add(item: checkpoint);
        }
        var work = ResolveSolverOutput(context, assignment.Work, "assignment", "work", 0, solve.Budget, reads, writes, ruleName);

        var (cheapest, dearest) = EligibleTotals(domains: domains, entry: (source, target) => matrix[source, target]);
        var optimum = ResolveSolverOutput(context, assignment.Optimum, "assignment", "optimum", cheapest, dearest, reads, writes, ruleName);
        var refusal = ResolveSolverRefusal(context: context, model: "assignment", reads: reads, ruleName: ruleName, solve: solve, writes: writes);
        var alternatives = ResolveSolverOutput(context, assignment.Alternatives, "assignment", "alternatives", 0, 1, reads, writes, ruleName);
        var variant = -1;

        if (assignment.Variant is not null) {
            variant = Slot(assignment.Variant, CellKind.Int, write: false);
            if (writes.Contains(item: variant)) {
                throw Invalid(detail: "an assignment variant is its own slot, read and never written by the solve");
            }
        }
        if (assignment.CheckOnly && ((optimum >= 0) || (alternatives >= 0) || (variant >= 0))) {
            throw Invalid(detail: "assignment checkOnly records only a refusal; it solves nothing, so it has no optimum, variant or alternatives");
        }
        return new ArenaTransform.SolveAssignment(new WeightedAssignment(allowed: domains, costs: matrix), input, checkpoint, work,
            sources, InternKey(context: context, name: StateRow.SlotKey.Value), solve.Budget, assignment.CheckOnly, optimum, refusal,
            variant, alternatives);
    }
    // The solve, its repair and any turns share one budget of counted operations, each a few register operations.
    private static RuleWork AssignmentWork(RuleCompileContext context, ArenaTransform.SolveAssignment solve) => (solve.CheckOnly
        ? (RuleWork.Known(units: (64L + (12L * solve.Sources.Count))) + SolverWrites(context: context, [], solve.Refusal))
        : (RuleWork.Known(units: TransformWork.SolverOperations(operations: (12_288L + (24L * solve.Budget)))) + SolverWrites(context: context, solve.Sources, solve.WorkRow, solve.Optimum, solve.Refusal, solve.Alternatives)));
}
