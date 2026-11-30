using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static (int Ordinal, StateRowDeclaration Row) ResolveConstraintSlot(RuleCompileContext context,
        StateChannelRef? reference, CellKind kind, string model, string ruleName) {
        if (reference?.Name is not { } name || context.FindRow(name: name) is not {
            IsSlot: true, HostOwned: false, IsDraw: false, Enum: null,
            Advance: null, Dynamics: null, Cycle: null, ValuesFrom: null
        } row || row.Kind != kind) {
            throw new RuleException(detail: $"{model} requires an ordinary {kind} slot, not '{reference?.Spelling}'",
                refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        }
        return (ResolveRowOrdinal(context, name), row);
    }
    // An optional integer slot a solve writes beside its answer (the work count, the optimum, the verdict): -1 when the
    // solve names none. It is an ordinary slot no other part of the solve names, and it admits the whole closed range
    // [low, high] the solver can store, so a slot policy never clamps a verified value.
    private static int ResolveSolverOutput(RuleCompileContext context, StateChannelRef? reference, string model, string role,
        long low, long high, List<int> reads, List<int> writes, string ruleName) {
        if (reference is null) { return -1; }
        var (ordinal, row) = ResolveConstraintSlot(context, reference, CellKind.Int, model, ruleName);
        if (writes.Contains(ordinal) || reads.Contains(ordinal)) {
            throw new RuleException(detail: $"{model} repeats or aliases its {role} slot '{row.Name}'",
                refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        }
        var (admittedLow, admittedHigh) = row.AdmittedRange(symbols: null);
        if (admittedLow > low || admittedHigh < high) {
            throw new RuleException(detail: $"{model} {role} slot '{row.Name}' must admit {low} through {high}",
                refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        }
        writes.Add(ordinal);
        return ordinal;
    }
    // The least and greatest total of choosing one eligible entry per row: the closed range any legal answer's total lies in.
    private static (long Least, long Greatest) EligibleTotals(ReadOnlySpan<ulong> domains, Func<int, int, long> entry) {
        long least = 0, greatest = 0;
        for (var row = 0; row < domains.Length; row++) {
            long low = long.MaxValue, high = long.MinValue;
            for (var candidates = domains[row]; candidates != 0; candidates &= candidates - 1) {
                var value = entry(row, BitOperations.TrailingZeroCount(candidates));
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }
            least += low;
            greatest += high;
        }
        return (least, greatest);
    }
    // The verdict slot's values: answered, infeasible, unknown (ArenaTransforms.SolverAnswered, SolverInfeasible, SolverUnknown).
    private static int ResolveSolverRefusal(RuleCompileContext context, StateTransform.SolveFinite solve, string model,
        List<int> reads, List<int> writes, string ruleName) =>
        ResolveSolverOutput(context, solve.Refusal, model, "refusal", ArenaTransforms.SolverAnswered, ArenaTransforms.SolverUnknown, reads, writes, ruleName);

    private static ArenaTransform.SolveFinite ResolveFiniteSolve(RuleCompileContext context, StateTransform.SolveFinite solve,
        List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);

        if (solve.Variables is not { Count: > 0 and <= FiniteConstraintPlan.MaxVariables } ||
            solve.Relations is not { Count: <= FiniteConstraintPlan.MaxRelations } || solve.Budget is < 1 or > 4096) {
            throw Invalid(detail: "solveFinite requires 1–64 variables, at most 256 relations, and a budget of 1–4096");
        }

        var inputs = new int[solve.Variables.Count];
        var outputs = new int[inputs.Length];
        var domains = new ulong[inputs.Length];

        for (var i = 0; i < inputs.Length; i++) {
            var variable = solve.Variables[i];
            if (variable is null || variable.Domain == 0 ||
                variable.Into?.Name is not { } name || context.FindRow(name: name) is not {
                    IsSlot: true, Kind: CellKind.Int, IsDraw: false, HostOwned: false, Enum: null,
                    Advance: null, Dynamics: null, Cycle: null, ValuesFrom: null
                } target) {
                throw Invalid(detail: $"solveFinite variable {i} requires a nonempty domain and an ordinary integer destination slot");
            }

            var output = ResolveRowOrdinal(context: context, name: name);
            if (writes.Contains(output)) {
                throw Invalid(detail: $"solveFinite repeats destination '{name}'");
            }

            var domain = unchecked((ulong)variable.Domain);
            var (low, high) = target.AdmittedRange(symbols: null);
            if (BitOperations.TrailingZeroCount(value: domain) < low || BitOperations.Log2(value: domain) > high) {
                throw Invalid(detail: $"solveFinite domain for '{name}' exceeds the destination's range");
            }

            domains[i] = domain;
            outputs[i] = output;
            writes.Add(output);
            inputs[i] = -1;
            if (variable.From is not null) {
                if (variable.From.Name is not { } source || context.FindRow(name: source) is not { IsSlot: true, Kind: CellKind.Int }) {
                    throw Invalid(detail: $"solveFinite live mask for '{name}' requires an integer input slot");
                }

                inputs[i] = ResolveRowOrdinal(context: context, name: source);
                reads.Add(inputs[i]);
            }
        }

        if (reads.Any(writes.Contains)) {
            throw Invalid(detail: "solveFinite cannot also write one of its live mask inputs");
        }

        var refusal = ResolveSolverRefusal(context, solve, "solveFinite", reads, writes, ruleName);
        var relations = new FiniteConstraintRelation[solve.Relations.Count];
        for (var i = 0; i < relations.Length; i++) {
            var relation = solve.Relations[i];
            if (relation?.Allowed is not { Count: <= 64 } || (uint)relation.Left >= (uint)inputs.Length ||
                (uint)relation.Right >= (uint)inputs.Length || relation.Left == relation.Right) {
                throw Invalid(detail: $"solveFinite relation {i} requires two distinct variable indices and at most 64 support masks");
            }

            var masks = new ulong[relation.Allowed.Count];
            for (var k = 0; k < masks.Length; k++) {
                masks[k] = unchecked((ulong)relation.Allowed[k]);
            }

            relations[i] = new FiniteConstraintRelation(Left: relation.Left, Right: relation.Right, Allowed: masks);
        }

        int count = -1, countExact = -1, countBudget = 0;
        if (solve.Count is { } counting) {
            if (counting.Budget is < 1 or > 200_000) {
                throw Invalid(detail: "a solveFinite count needs its own budget of 1–200000");
            }
            countBudget = counting.Budget;
            // Each answer counted costs at least one work unit, so the budget bounds the count.
            count = ResolveSolverOutput(context, counting.Into, "solveFinite", "count", 0, countBudget, reads, writes, ruleName);
            countExact = ResolveSolverOutput(context, counting.Exact, "solveFinite", "count exactness", 0, 1, reads, writes, ruleName);
        }

        return new ArenaTransform.SolveFinite(Plan: new FiniteConstraintPlan(domains: domains, relations: relations),
            Inputs: inputs, Outputs: outputs, Slot: InternKey(context: context, name: StateRow.SlotKey.Value), Budget: solve.Budget,
            Refusal: refusal, Count: count, CountBudget: countBudget, CountExact: countExact);
    }

    private static RuleWork FiniteSolveWork(RuleCompileContext context, ArenaTransform.SolveFinite solve) {
        // A work unit includes either one search-node copy/scan or one support-mask scan and its queue updates.
        var units = (long)(solve.Budget + solve.CountBudget) * solve.Plan.WorkUnitCost;
        var fixedWork = (solve.Count >= 0 ? 2L : 1L) * solve.Plan.FixedWork;
        return RuleWork.Known(units: TransformWork.SolverOperations(operations: fixedWork + units)) +
            SolverWrites(context: context, solve.Outputs, solve.Refusal, solve.Count, solve.CountExact) + (solve.Inputs.Count * TransformWork.Door);
    }
    // The live writes of a solve's answer slots and of the optional slots it names beside them, each read back once; a
    // slot it does not name is -1 and costs nothing.
    private static RuleWork SolverWrites(RuleCompileContext context, IReadOnlyList<int> answers, params ReadOnlySpan<int> extras) {
        var work = RuleWork.Known(units: 0L);
        foreach (var row in answers) { work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row); }
        foreach (var row in extras) {
            if (row >= 0) { work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row); }
        }
        return work;
    }
}
