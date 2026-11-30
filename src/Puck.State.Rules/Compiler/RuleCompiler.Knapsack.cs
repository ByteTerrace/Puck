using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static ArenaTransform.SolveKnapsack ResolveKnapsack(RuleCompileContext context, StateTransform.SolveFinite solve,
        KnapsackModel model, List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        (int Ordinal, StateRowDeclaration Row) Slot(StateChannelRef reference) =>
            ResolveConstraintSlot(context, reference, CellKind.Int, "knapsack", ruleName);
        if (solve.Relations is not { Count: 0 }) {
            throw Invalid(detail: "knapsack uses capacity dynamic programming and does not permit coupled item choices");
        }
        if (solve.Variables is not { Count: > 0 and <= 16 } || model.Weights is null || model.Values is null ||
            model.Weights.Count != solve.Variables.Count || model.Values.Count != solve.Variables.Count ||
            solve.Budget is < 1 or > 200_000) {
            throw Invalid(detail: "knapsack requires 1–16 item groups, aligned weights and values, and a budget of 1–200000");
        }
        var (capacity, _) = Slot(model.Capacity);
        reads.Add(capacity);
        var variant = -1;
        if (model.Variant is not null) {
            variant = Slot(model.Variant).Ordinal;
            if (reads.Contains(variant) || model.CheckOnly) {
                throw Invalid(detail: "a knapsack variant is its own slot and picks among a solve's optimal choices, which a checkOnly does not make");
            }
            reads.Add(variant);
        }
        var count = solve.Variables.Count;
        var groups = new int[count];
        var domains = new ulong[count];
        var weights = new int[count][];
        var values = new int[count][];
        for (var i = 0; i < count; i++) {
            if (solve.Variables[i] is not { Domain: not 0, From: null } variable ||
                model.Weights[i] is not { Count: > 0 and <= 64 } weight ||
                model.Values[i] is not { } value || value.Count != weight.Count ||
                weight.Any(item => item is < 0 or > ChoiceKnapsack.MaxCapacity)) {
                throw Invalid(detail: "each knapsack group needs fixed eligibility, aligned values and weights (0–1024)");
            }
            var (group, row) = Slot(variable.Into);
            var domain = unchecked((ulong)variable.Domain);
            var highBit = BitOperations.Log2(domain);
            var (low, high) = row.AdmittedRange(symbols: null);
            if (highBit >= weight.Count || reads.Contains(group) || writes.Contains(group) ||
                (!model.CheckOnly && (BitOperations.TrailingZeroCount(domain) < low || highBit > high))) {
                throw Invalid(detail: "knapsack group aliases a slot or admits an out-of-range item");
            }
            (model.CheckOnly ? reads : writes).Add(group);
            groups[i] = group;
            domains[i] = domain;
            weights[i] = weight.ToArray();
            values[i] = value.ToArray();
        }
        // The least and greatest total value any choice of one eligible item a group can reach.
        long least = 0, greatest = 0;
        for (var i = 0; i < count; i++) {
            long low = long.MaxValue, high = long.MinValue;
            for (var candidates = domains[i]; candidates != 0; candidates &= candidates - 1) {
                var item = values[i][BitOperations.TrailingZeroCount(candidates)];
                low = Math.Min(low, item);
                high = Math.Max(high, item);
            }
            least += low;
            greatest += high;
        }
        var optimum = ResolveSolverOutput(context, model.Optimum, "knapsack", "optimum", least, greatest, reads, writes, ruleName);
        var ties = ResolveSolverOutput(context, model.Ties, "knapsack", "ties", 1, long.MaxValue, reads, writes, ruleName);
        if (model.CheckOnly && (optimum >= 0 || ties >= 0)) {
            throw Invalid(detail: "knapsack checkOnly records only a refusal; it solves nothing, so it has no optimum or tie count to report");
        }
        var refusal = ResolveSolverRefusal(context, solve, "knapsack", reads, writes, ruleName);
        return new ArenaTransform.SolveKnapsack(new ChoiceKnapsack(weights, values, domains), capacity,
            groups, InternKey(context: context, name: StateRow.SlotKey.Value), solve.Budget, model.CheckOnly, optimum, refusal, ties, variant);
    }

    private static RuleWork KnapsackWork(RuleCompileContext context, ArenaTransform.SolveKnapsack solve) {
        if (solve.CheckOnly) { return RuleWork.Known(units: 64L + (16L * solve.Groups.Count)) + SolverExtraWrites(context: context, solve.Refusal); }
        var work = RuleWork.Known(units: 2048L + (16L * solve.Budget));
        foreach (var row in solve.Groups) { work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row); }
        return work + SolverExtraWrites(context: context, solve.Optimum, solve.Ties, solve.Refusal);
    }
}
