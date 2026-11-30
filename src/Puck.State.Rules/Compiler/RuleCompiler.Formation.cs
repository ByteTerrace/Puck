using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static ArenaTransform.SolveFormation ResolveFormation(RuleCompileContext context, StateTransform.SolveFinite solve,
        FormationModel formation, List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        int Slot(StateChannelRef? reference, CellKind kind, bool write) {
            if (reference?.Name is not { } name || context.FindRow(name: name) is not {
                IsSlot: true, IsDraw: false, HostOwned: false, Enum: null, Advance: null, Dynamics: null, Cycle: null, ValuesFrom: null
            } row || row.Kind != kind) {
                throw Invalid(detail: $"formation requires an ordinary {kind} slot, not '{reference?.Spelling}'");
            }
            var ordinal = ResolveRowOrdinal(context: context, name: name);
            if (write && (writes.Contains(ordinal) || (reads.Contains(ordinal)))) {
                throw Invalid(detail: $"formation repeats or aliases output '{name}'");
            }
            (write ? writes : reads).Add(ordinal);
            return ordinal;
        }

        if (solve.Relations is not { Count: 0 }) {
            throw Invalid(detail: "formation uses weighted matching; a relation between two selected tiles is not an assignment constraint");
        }
        if (solve.Variables is not { Count: > 0 and <= 16 } || formation.Costs is not { } costs ||
            costs.Count != solve.Variables.Count || costs[0] is not { Count: > 0 and <= 64 } first ||
            solve.Variables.Count > first.Count || solve.Budget is < 1 or > 200_000 ||
            (formation.CheckOnly && (formation.Checkpoint is not null || formation.Work is not null))) {
            throw Invalid(detail: "formation needs 1–16 units, up to 64 tiles, one cost per unit/tile, and a budget of 1–200000; checkOnly has no outputs");
        }

        var input = Slot(formation.OpenTiles, CellKind.Int, write: false);
        var units = new int[solve.Variables.Count];
        var domains = new ulong[units.Length];
        var matrix = new int[units.Length, first.Count];
        var seen = new HashSet<int>();
        for (var i = 0; i < units.Length; i++) {
            if (solve.Variables[i] is not { Domain: not 0, From: null } unit || costs[i] is not { } row || row.Count != first.Count) {
                throw Invalid(detail: $"formation unit {i} needs a fixed nonempty domain and a complete cost vector; use openTiles for live withdrawals");
            }
            var bits = unchecked((ulong)unit.Domain);
            if (BitOperations.Log2(bits) >= row.Count) {
                throw Invalid(detail: $"formation unit {i} names a tile outside its cost vector");
            }
            var dest = Slot(unit.Into, CellKind.Int, write: !formation.CheckOnly);
            if (!seen.Add(dest) || dest == input) {
                throw Invalid(detail: $"formation unit {i} aliases another slot");
            }
            var (low, high) = context.FindRowAt(rowOrdinal: dest)!.AdmittedRange(symbols: null);
            if (!formation.CheckOnly && (BitOperations.TrailingZeroCount(bits) < low || BitOperations.Log2(bits) > high)) {
                throw Invalid(detail: $"formation unit {i}'s domain exceeds its output slot");
            }
            units[i] = dest;
            domains[i] = bits;
            for (var tile = 0; tile < row.Count; tile++) { matrix[i, tile] = row[tile]; }
        }

        var checkpoint = formation.Checkpoint is null ? -1 : Slot(formation.Checkpoint, CellKind.Text, write: true);
        if (checkpoint >= 0) { reads.Add(checkpoint); }
        var work = formation.Work is null ? -1 : Slot(formation.Work, CellKind.Int, write: true);
        if (work >= 0) {
            var (low, high) = context.FindRowAt(rowOrdinal: work)!.AdmittedRange(symbols: null);
            if (low > 0 || high < solve.Budget) { throw Invalid(detail: "formation work slot must admit 0 through the budget"); }
        }
        return new ArenaTransform.SolveFormation(new FormationAssignment(matrix, domains), input, checkpoint, work,
            units, InternKey(context: context, name: StateRow.SlotKey.Value), solve.Budget, formation.CheckOnly);
    }

    private static RuleWork FormationWork(RuleCompileContext context, ArenaTransform.SolveFormation solve) {
        if (solve.CheckOnly) { return RuleWork.Known(units: 64L + (12L * solve.Units.Count)); }
        // Heap operations are logarithmic in a frontier bounded by the fixed candidate graph.
        var work = RuleWork.Known(units: 12_288L + (24L * solve.Budget));
        foreach (var row in solve.Units) { work += 2L * TransformWork.LiveWrite(context: context, rowOrdinal: row); }
        return work;
    }
}
