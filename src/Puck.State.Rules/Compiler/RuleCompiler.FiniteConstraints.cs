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

        return new ArenaTransform.SolveFinite(Plan: new FiniteConstraintPlan(domains: domains, relations: relations),
            Inputs: inputs, Outputs: outputs, Slot: InternKey(context: context, name: StateRow.SlotKey.Value), Budget: solve.Budget);
    }

    private static RuleWork FiniteSolveWork(RuleCompileContext context, ArenaTransform.SolveFinite solve) {
        // A work unit includes either one search-node copy/scan or one support-mask scan and its queue updates.
        var work = RuleWork.Known(units: solve.Plan.FixedWork + ((long)solve.Budget * solve.Plan.WorkUnitCost));
        foreach (var row in solve.Outputs) {
            work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row);
        }

        return work + (solve.Inputs.Count * TransformWork.Door);
    }
}
