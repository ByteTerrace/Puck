namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // One fixed row's numeric cell, under a literal key or the rule binding's own key.
    internal readonly record struct BoundRead(int RowOrdinal, BoundKey Binding, CellKey Key, CellKind Kind);
    internal readonly record struct ReadOccurrence(StateCellOperand Operand, bool Repeats);

    internal sealed record PlacedSlot(BoundRead Read, StateCellOperand Source, bool Repeats) {
        internal string SlotName { get; } = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"${StateRowShape.ReservedNamePrefix}placed{Read.RowOrdinal}:{Read.Binding}:{Read.Key.Ordinal}:{Read.Kind}");
    }

    internal sealed record RulePlacement(IReadOnlySet<string> InPlace, List<CellAccess> Footprint, PlacedSlot[] Slots, int PinnedLocals) {
        internal Dictionary<BoundRead, PlacedSlot> ByRead { get; } = Slots.ToDictionary(slot => slot.Read);
    }

    private static CompiledRule CompilePlaced(Rule rule, RuleCompileContext context, RuleExtension? extension, bool requireEffects) {
        RulePlacement? layout = null;
        var pinned = 0;
        var written = CompileOnce(context, rule, requireEffects, placement: null, extension,
            declare: extension is null ? null : compiled => pinned = Declare(extension, compiled, context),
            finish: compiled => {
            var footprint = Footprint(compiled, context);

            if (footprint is null || (context.ReadOccurrences.Count == 0 && compiled.Locals is not { Length: > 0 })) {
                return;
            }

            var inPlace = new HashSet<string>(StringComparer.Ordinal);
            var locals = compiled.Locals ?? [];
            for (var ordinal = pinned; ordinal < locals.Length; ordinal++) {
                var local = locals[ordinal];
                if (context.SlotReads.Contains(ordinal)) { continue; }

                switch (local.Expression.Tokens) {
                    case [{ Operation: ExpressionOp.Operand, Operand: LocalOperand target }] when target.ValueKind == local.Kind:
                        inPlace.Add(local.Name);
                        break;
                    case [{ Operation: ExpressionOp.Operand, Operand: StateCellOperand read }]
                        when read.ValueKind == local.Kind && TryBound(context, read, footprint, out _):
                        inPlace.Add(local.Name);
                        break;
                }
            }

            if (inPlace.Count == 0 && !context.ReadOccurrences.Values.Any(occurrence =>
                TryBound(context, occurrence.Operand, footprint, out _) && occurrence.Operand.Cost(context).Units > LocalOperand.LoadUnits)) {
                return;
            }

            layout = new RulePlacement(inPlace, footprint, [], pinned);
        });

        if (layout is null) { return written; }

        PlacedSlot[] priced = [];
        var best = CompileOnce(context, rule, requireEffects, layout, extension, finish: _ => {
            priced = [.. context.ReadOccurrences
                .Where(entry => entry.Value.Operand.Cost(context).Units > LocalOperand.LoadUnits)
                .OrderBy(entry => entry.Key.RowOrdinal).ThenBy(entry => entry.Key.Binding)
                .ThenBy(entry => entry.Key.Key.Ordinal).ThenBy(entry => entry.Key.Kind)
                .Select(entry => new PlacedSlot(entry.Key, entry.Value.Operand, entry.Value.Repeats))];
        });
        if (priced.Length == 0) { return best; }

        var price = best.CostBreakdown(context);
        var bindings = RuleWorkBudget.ForEachCount(best, context);
        var members = best.ForEachFamily?.Count ?? 1;
        for (var start = 0; start < priced.Length;) {
            var end = start + 1;
            if (priced[start].Repeats) {
                while (end < priced.Length && priced[end].Repeats) { end++; }
            }
            TrySlots(priced.AsSpan(start, end - start));
            start = end;
        }

        return best;

        void TrySlots(ReadOnlySpan<PlacedSlot> slots) {
            if (slots.IsEmpty) { return; }
            var current = layout!;
            var trial = new RulePlacement(current.InPlace, current.Footprint, [.. current.Slots, .. slots], current.PinnedLocals);
            var compiled = CompileOnce(context, rule, requireEffects, trial, extension);
            var cost = compiled.CostBreakdown(context);
            var ordinal = trial.PinnedLocals + trial.Slots.Length - 1;

            // When the gate already needs the cell, a load in the check can pay for itself by saving a
            // firing read. A slot needed only by a firing must still earn its place without growing the check.
            if (KeepsClosedSweepPrice(compiled, cost) &&
                (Cheaper(cost, price) || (slots.Length == 1 && !compiled.IsDeferred(ordinal) && cost.Total.IsKnown && price.Total.IsKnown &&
                cost.Check.IsKnown && price.Check.IsKnown && cost.Total.Units < price.Total.Units))) {
                layout = trial;
                best = compiled;
                price = cost;
                if (slots.Length > 1) { PruneSlots(); }
                return;
            }

            // Large unrolled folds can share many inputs across programs. Price the whole span
            // once, and split a losing trial in canonical order to find which reads earn a slot.
            if (slots.Length > 1) {
                var half = slots.Length / 2;
                TrySlots(slots[..half]);
                TrySlots(slots[half..]);
            }
        }

        void PruneSlots() {
            // A profitable group can conceal an expensive member. Revisit earlier members after each removal.
            for (var index = 0; index < layout!.Slots.Length;) {
                var current = layout;
                var trial = new RulePlacement(current.InPlace, current.Footprint,
                    [.. current.Slots.AsSpan(0, index), .. current.Slots.AsSpan(index + 1)], current.PinnedLocals);
                var compiled = CompileOnce(context, rule, requireEffects, trial, extension);
                var cost = compiled.CostBreakdown(context);
                if (KeepsClosedSweepPrice(compiled, cost) &&
                    (Cheaper(cost, price) || (cost.Check.IsKnown && cost.Total.IsKnown && cost.Check == price.Check && cost.Total == price.Total))) {
                    layout = trial;
                    best = compiled;
                    price = cost;
                    index = 0;
                } else {
                    index++;
                }
            }
        }

        bool KeepsClosedSweepPrice(CompiledRule trial, RuleCost cost) {
            if (bindings <= members || RuleSweepGuard.ForRule(best) is not { } guard) { return true; }
            var baseline = ClosedSweep(price, guard);
            var candidate = ClosedSweep(cost, RuleSweepGuard.ForRule(trial));
            return candidate.IsKnown && baseline.IsKnown && candidate.Units <= baseline.Units;
        }
        RuleWork ClosedSweep(RuleCost cost, CompiledGate? guard) {
            if (guard is null) { return cost.Check * bindings; }

            // Each run of keys takes a first ordinary check and, if it has a second key, one guard check.
            // Subsequent keys only pay for the visit. Fresh, unscheduled runs can skip those visits too.
            return ((cost.Check * members) + (RuleWorkBudget.GateCost(guard, context) * Math.Min(members, bindings - members))) + (bindings - members);
        }
    }

    private static bool Cheaper(RuleCost candidate, RuleCost than) =>
        candidate.Check.IsKnown && candidate.Total.IsKnown && than.Check.IsKnown && than.Total.IsKnown &&
        candidate.Check.Units <= than.Check.Units && candidate.Total.Units <= than.Total.Units &&
        (candidate.Check.Units < than.Check.Units || candidate.Total.Units < than.Total.Units);

    // Called only after the consumer has assigned the read's absence policy. Lexical reads reach this
    // door through their actual initializer and consumer, with each binding's provenance still intact.
    private static IRuleOperand PlaceRead(IRuleOperand operand, RuleCompileContext context) {
        if (operand is not StateCellOperand { UnheldAbsent: false } read) { return operand; }
        var placement = context.Placement;
        if (placement is null or { Slots.Length: 0 }) {
            if (!context.SkipReadDiscovery && TryBound(context, read, placement?.Footprint ?? [], out var candidate)) {
                var repeated = context.FoldMember is not null || context.ReadOccurrences.ContainsKey(candidate);
                context.ReadOccurrences[candidate] = new ReadOccurrence(read, repeated);
            }
        } else if (TryBound(context, read, placement.Footprint, out var bound) &&
            placement.ByRead.TryGetValue(bound, out var slot) && context.LocalOrdinals.TryGetValue(slot.SlotName, out var ordinal)) {
            context.LocalReads?.Add(ordinal);
            return new LocalOperand(ordinal, slot.SlotName, read.ValueKind, context.RuleLocals![ordinal]);
        }
        return operand;
    }

    private static bool TryBound(RuleCompileContext context, StateCellOperand read, List<CellAccess> footprint, out BoundRead bound) {
        bound = default;
        if ((read.RowFrom is not null) || read.UnheldAbsent || (read.ValueKind is not (CellKind.Int or CellKind.Fixed)) ||
            (read.KeyFrom is not (null or { IsEach: true } or { IsMember: true })) ||
            (((uint)read.RowOrdinal) >= ((uint)context.Catalog.Count)) ||
            context.Catalog.Descriptors[read.RowOrdinal] is not { HostOwned: false, Lane: StateLane.Document }) {
            return false;
        }

        var cell = new CellAccess(read.RowOrdinal, read.Key, Reach: read.KeyFrom?.KeyReach ?? CellReach.Key);
        if (footprint.Exists(write => write.Overlaps(cell))) {
            return false;
        }

        bound = new BoundRead(Binding: (read.KeyFrom?.Binding ?? BoundKey.None), Key: read.Key, Kind: read.ValueKind, RowOrdinal: read.RowOrdinal);
        return true;
    }
    // Every cell a firing of the rule can write, the extension's declared effects included, with every row the arena
    // recomputes from a written one; null when an effect restores state no write set names.
    private static List<CellAccess>? Footprint(CompiledRule rule, RuleCompileContext context) {
        if (RuleEffects.ContainsRewind(effects: rule.EffectArms())) {
            return null;
        }

        var writes = new List<CellAccess>();

        CollectExtensionWrites(rule.EffectArms(), context.Catalog, writes);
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
    }

    private static int Declare(RuleExtension extension, CompiledRule written, RuleCompileContext context) {
        var reads = new HashSet<int>();
        context.LocalReads = reads;
        context.SkipReadDiscovery = true;
        try {
            extension.Declare(written, context);
        } finally {
            context.SkipReadDiscovery = false;
            context.LocalReads = null;
        }
        return reads.Count == 0 ? 0 : reads.Max() + 1;
    }

    private static CompiledRule Extend(RuleExtension extension, CompiledRule placed, RuleExtensionNeeds needs, RuleCompileContext context) {
        var extended = extension.Extend(placed, context, needs);
        if (!(placed.Locals ?? []).SequenceEqual(extended.Locals ?? [])) {
            throw new InvalidOperationException($"Rule '{placed.Name}': its extension changed the local layout.");
        }

        var effects = extended.EffectArms().ToArray();
        var ordinary = new HashSet<IRuleEffect>(placed.Effects, ReferenceEqualityComparer.Instance);
        var additional = effects.Where(effect => !ordinary.Remove(effect));
        if (!effects.Take(extended.Effects.Length).SequenceEqual(extended.Effects, ReferenceEqualityComparer.Instance) ||
            !additional.SequenceEqual(needs.Effects, ReferenceEqualityComparer.Instance)) {
            throw new InvalidOperationException($"Rule '{placed.Name}': its extension returned different effect arms than it declared.");
        }

        if (context.Placement is { } placement) {
            if (RuleEffects.ContainsRewind(needs.Effects)) {
                throw new InvalidOperationException($"Rule '{placed.Name}': its extension introduced a restore after placement.");
            }
            var writes = new List<CellAccess>();
            CollectExtensionWrites(needs.Effects, context.Catalog, writes);
            foreach (var write in writes) {
                if (!placement.Footprint.Exists(declared => declared.RowOrdinal == write.RowOrdinal &&
                    (!declared.Key.IsValid || (declared.Key == write.Key && declared.Reach == write.Reach)))) {
                    throw new InvalidOperationException($"Rule '{placed.Name}': its extension writes row {write.RowOrdinal} outside its declared reach.");
                }
            }
        }
        return extended;
    }

    // A lexical wrapper can disappear where its consumer takes a value. Its initializer's
    // numeric conversion still runs at the read, even when the underlying cell earns a slot.
    private static bool PlaceLexicalRead(CompiledExpressionToken token, bool answered, RuleException? refusal,
        RuleCompileContext context, out CompiledExpressionToken replacement, out CompiledExpressionToken? conversion) {
        replacement = default;
        conversion = null;
        if (refusal is not null) { return false; }

        var input = token;
        var consumesAbsence = false;
        while (input.Call is { } scope && (input.Operation is ExpressionOp.Let or ExpressionOp.LetRead ||
            scope is CompiledLet { Parameters.Length: 0 })) {
            var body = scope.Body.Tokens;
            consumesAbsence |= scope is CompiledLet { ConsumesAbsence: true };
            if (body is [var read]) {
                input = read;
            } else if (body is [var convertedRead, { Operation: ExpressionOp.ToFixed } promote] && conversion is null) {
                input = convertedRead;
                conversion = promote;
            } else {
                return false;
            }
        }

        if (input.Operand is LocalOperand) {
            replacement = input;
            return true;
        }
        if (!answered && !consumesAbsence && token.Operation is ExpressionOp.Let or ExpressionOp.LetRead && input.Operand is StateCellOperand cell) {
            var value = cell.AnsweringAbsence(false);
            if (TryBound(context, value, [], out _)) {
                replacement = input with { Operand = value };
                return true;
            }
        }
        return false;
    }

    private static CompiledRuleLocal CompileSlot(PlacedSlot slot, RuleCompileContext context) {
        var kind = slot.Read.Kind;
        var expression = context.Programs.Intern([new CompiledExpressionToken(
            Operation: ExpressionOp.Operand, Operand: slot.Source, CarrierKind: kind)], kind, kind);

        return new CompiledRuleLocal(CarrierKind: kind, Expression: expression, Kind: kind, Name: slot.SlotName);
    }
}
