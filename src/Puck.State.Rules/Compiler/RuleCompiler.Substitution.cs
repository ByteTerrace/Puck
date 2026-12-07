namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A local the rule may write in place, and whether its read is a planned slot read, which in place never costs
    // more than the local's own slot read at any use, however often the use runs.
    private readonly record struct Candidate(string Name, bool Planned);

    // The locals a compiled rule may write in place: a local is taken once, before the gate or when the firing opens,
    // and every read of it answers that value, so its read written where the local is read answers the same only when
    //  - its program is one read of a fixed row's cell, by a literal key or the binding's own $each or $member key,
    //    whose kind is the local's: such a read is never absent and never faults, so it cannot stop the rule
    //    differently where it is read (a live row's member, a computed key, a pointer and a zone selection can);
    //  - the row is the document's, which only the rule's effects write within a firing, and no effect of the rule, in
    //    any arm (a transaction's onFailure, a branch, a sweep's other bindings), writes that cell or a row the arena
    //    recomputes it from (StateCatalog.DerivedRows, StateCatalog.NestedClocks): no write lands between the setup
    //    and any read, whatever order they run in; an effect that restores state wholesale keeps every local;
    //  - every reference reads its value: a key binding reads its slot, and what a document project compiles beside
    //    the rule (a decision) reads it on its own schedule.
    // The judge reads only the compiled rule, after composition (an inherited gate is part of the rule) and after
    // every authored local compiled, so a malformed local refuses before anything is chosen. Null for none.
    private static Candidate[]? SubstitutableLocals(CompiledRule rule, RuleCompileContext context, IReadOnlySet<int> keeps) {
        if (rule.Locals is not { Length: > 0 } locals) {
            return null;
        }

        List<CellAccess>? writes = null;
        List<Candidate>? found = null;
        var reads = new List<CellAccess>();

        for (var ordinal = 0; (ordinal < locals.Length); ordinal++) {
            var local = locals[ordinal];

            if (keeps.Contains(item: ordinal) || context.SlotReads.Contains(item: ordinal) ||
                (local.Expression.Tokens is not [{ Operation: ExpressionOp.Operand, Operand: StateCellOperand read }]) ||
                !AnswersAlike(context: context, local: local, read: read)) {
                continue;
            }
            if ((writes ??= Footprint(context: context, rule: rule)) is not { } written) {
                return null;
            }

            reads.Clear();
            read.CollectReads(into: reads);
            if (reads.Exists(match: access => written.Exists(match: write => write.Overlaps(other: access)))) {
                continue;
            }
            (found ??= []).Add(item: new Candidate(Name: local.Name, Planned: (read.AddressLookups == 0)));
        }

        return found?.ToArray();
    }
    // Whether a read answers the same value, absence and fault wherever it runs within one firing: a fixed document
    // row's cell under a literal key or the binding's own key, read as zero when the row does not hold it, in the
    // local's kind.
    private static bool AnswersAlike(RuleCompileContext context, CompiledRuleLocal local, StateCellOperand read) =>
        (read.RowFrom is null) && (read.KeyFrom is null or { IsEach: true } or { IsMember: true }) && !read.UnheldAbsent &&
        (read.ValueKind == local.Kind) && (((uint)read.RowOrdinal) < ((uint)context.Catalog.Count)) &&
        !context.Catalog.Descriptors[read.RowOrdinal].HostOwned;
    // Every cell a firing of the rule can write, with every row the arena recomputes from a written one; null when an
    // effect restores state no write set names.
    private static List<CellAccess>? Footprint(CompiledRule rule, RuleCompileContext context) {
        if (Restores(effects: rule.Effects)) {
            return null;
        }

        var writes = new List<CellAccess>();

        rule.CollectWrites(into: writes);
        for (var index = 0; (index < writes.Count); index++) {
            var row = writes[index].RowOrdinal;

            foreach (var derived in context.Catalog.DerivedRows(rowOrdinal: row)) {
                Reach(row: derived);
            }
            foreach (var nested in context.Catalog.NestedClocks(rowOrdinal: row)) {
                Reach(row: nested);
            }
        }

        return writes;

        void Reach(int row) {
            if (!writes.Exists(match: write => ((write.RowOrdinal == row) && !write.Key.IsValid))) {
                writes.Add(item: new CellAccess(Key: default, RowOrdinal: row, IsSet: true));
            }
        }

        static bool Restores(IRuleEffect[] effects) {
            foreach (var effect in effects) {
                if (effect is RewindGroupEffect) {
                    return true;
                }
                foreach (var arm in effect.Arms) {
                    if (Restores(effects: arm)) {
                        return true;
                    }
                }
            }

            return false;
        }
    }
    // Chooses what the rule compiles to by price (CompiledRule.CostBreakdown, which runs each fold's body once per cell
    // the row can hold and reuses a repeated keyed read): every candidate written in place, else only those whose read
    // is a planned slot read, else every local kept. A choice is taken when it costs no more before the gate and no
    // more in all, so work only ever moves from the check, which every evaluation runs, to the firing; a tie writes in
    // place, as a `let` over the same read is.
    private static CompiledRule Substitute(Candidate[] candidates, RuleCompileContext context, CompiledRule kept, Func<IReadOnlySet<string>, CompiledRule> compile) {
        var price = kept.CostBreakdown(context: context);
        var all = new HashSet<string>(collection: candidates.Select(selector: static candidate => candidate.Name), comparer: StringComparer.Ordinal);

        if (Cheaper(compiled: compile(arg: all), out var chosen)) {
            return chosen;
        }

        var planned = new HashSet<string>(collection: candidates.Where(predicate: static candidate => candidate.Planned).Select(selector: static candidate => candidate.Name), comparer: StringComparer.Ordinal);

        return (((planned.Count > 0) && (planned.Count < all.Count) && Cheaper(compiled: compile(arg: planned), out chosen))
            ? chosen
            : kept);

        bool Cheaper(CompiledRule compiled, out CompiledRule result) {
            var candidate = compiled.CostBreakdown(context: context);

            result = compiled;

            return candidate.Check.IsKnown && candidate.Total.IsKnown && price.Check.IsKnown && price.Total.IsKnown &&
                (candidate.Check.Units <= price.Check.Units) && (candidate.Total.Units <= price.Total.Units);
        }
    }
}
