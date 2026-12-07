namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // One fixed row's numeric cell, under a literal key or the rule binding's own key.
    internal readonly record struct BoundRead(int RowOrdinal, BoundKey Binding, CellKey Key, CellKind Kind);
    internal readonly record struct ReadOccurrence(StateCellOperand Operand, bool Repeats);

    internal sealed record PlacedSlot(BoundRead Read, string Name, StateCellOperand Source, bool Repeats = false) {
        internal string SlotName => $"${StateRowShape.ReservedNamePrefix}placed{Read.RowOrdinal}:{Read.Binding}:{Read.Key.Ordinal}:{Read.Kind}";
    }

    internal sealed record RulePlacement(IReadOnlySet<string> InPlace, List<CellAccess> Footprint, PlacedSlot[] Slots, int PinnedLocals) {
        internal Dictionary<BoundRead, PlacedSlot> ByRead { get; } = Slots.ToDictionary(slot => slot.Read);
    }

    private static CompiledRule CompilePlaced(Rule rule, RuleCompileContext context, RuleExtension? extension, bool requireEffects) {
        RuleExtensionNeeds? needs = null;
        RulePlacement? layout = null;
        var authoredNames = new Dictionary<BoundRead, string>();
        var written = CompileOnce(context, rule, requireEffects, placement: null, finish: compiled => {
            needs = Declare(extension, compiled, context);
            var footprint = Footprint(compiled, needs, context);

            if (footprint is null || (context.ReadOccurrences.Count == 0 && compiled.Locals is not { Length: > 0 })) {
                return Extend(extension, AssignCheckPhase(compiled, needs), needs, context);
            }

            var inPlace = new HashSet<string>(StringComparer.Ordinal);
            var locals = compiled.Locals ?? [];
            for (var ordinal = needs.PinnedLocals; ordinal < locals.Length; ordinal++) {
                var local = locals[ordinal];
                if (context.SlotReads.Contains(ordinal)) { continue; }

                switch (local.Expression.Tokens) {
                    case [{ Operation: ExpressionOp.Operand, Operand: LocalOperand target }] when target.ValueKind == local.Kind:
                        inPlace.Add(local.Name);
                        break;
                    case [{ Operation: ExpressionOp.Operand, Operand: StateCellOperand read }]
                        when read.ValueKind == local.Kind && TryBound(context, read, footprint, out var bound):
                        inPlace.Add(local.Name);
                        authoredNames.TryAdd(bound, local.Name);
                        break;
                }
            }

            if (inPlace.Count == 0 && !context.ReadOccurrences.Values.Any(occurrence =>
                TryBound(context, occurrence.Operand, footprint, out _) && occurrence.Operand.Cost(context).Units > LocalOperand.LoadUnits)) {
                return Extend(extension, AssignCheckPhase(compiled, needs), needs, context);
            }

            layout = new RulePlacement(inPlace, footprint, [], needs.PinnedLocals);
            return AssignCheckPhase(compiled, needs);
        });

        if (layout is null) { return written; }

        PlacedSlot[] priced = [];
        var best = CompileOnce(context, rule, requireEffects, layout, compiled => {
            priced = [.. context.ReadOccurrences
                .Where(entry => entry.Value.Operand.Cost(context).Units > LocalOperand.LoadUnits)
                .OrderBy(entry => entry.Key.RowOrdinal).ThenBy(entry => entry.Key.Binding)
                .ThenBy(entry => entry.Key.Key.Ordinal).ThenBy(entry => entry.Key.Kind)
                .Select(entry => new PlacedSlot(entry.Key, authoredNames.TryGetValue(entry.Key, out var name) ? name : Spell(context, entry.Key),
                    entry.Value.Operand, entry.Value.Repeats))];
            return AssignCheckPhase(compiled, needs!);
        });
        var price = best.CostBreakdown(context);
        for (var start = 0; start < priced.Length;) {
            var end = start + 1;
            if (priced[start].Repeats) {
                while (end < priced.Length && priced[end].Repeats) { end++; }
            }
            TrySlots(priced.AsSpan(start, end - start));
            start = end;
        }

        // Include the layout that holds authored slots. It can share a value the canonical trials cannot move,
        // for instance through a pre-gate address or a local that an extension can index.
        if (Cheaper(written.CostBreakdown(context), price)) {
            layout = null;
            best = written;
        }

        return extension is null ? best : CompileOnce(context, rule, requireEffects, layout,
            compiled => Extend(extension, AssignCheckPhase(compiled, needs!), needs!, context));

        void TrySlots(ReadOnlySpan<PlacedSlot> slots) {
            if (slots.IsEmpty) { return; }
            var current = layout!;
            var trial = new RulePlacement(current.InPlace, current.Footprint, [.. current.Slots, .. slots], current.PinnedLocals);
            var ordinary = CompileOnce(context, rule, requireEffects, trial, finish: null);
            var compiled = AssignCheckPhase(ordinary, needs!);
            var cost = compiled.CostBreakdown(context);
            var ordinal = trial.PinnedLocals + trial.Slots.Length - 1;

            // When the gate already needs the cell, a load in the check can pay for itself by saving a
            // firing read. A slot needed only by a firing must still earn its place without growing the check.
            if (Cheaper(cost, price) || (slots.Length == 1 && !ordinary.IsDeferred(ordinal) && cost.Total.IsKnown && price.Total.IsKnown &&
                cost.Check.IsKnown && price.Check.IsKnown && cost.Total.Units < price.Total.Units)) {
                layout = trial;
                best = compiled;
                price = cost;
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
    }

    private static CompiledRule AssignCheckPhase(CompiledRule rule, RuleExtensionNeeds needs) =>
        needs.CheckAllLocals && rule.Deferred is not null ? rule with { Deferred = null } : rule;

    private static bool Cheaper(RuleCost candidate, RuleCost than) =>
        candidate.Check.IsKnown && candidate.Total.IsKnown && than.Check.IsKnown && than.Total.IsKnown &&
        candidate.Check.Units <= than.Check.Units && candidate.Total.Units <= than.Total.Units &&
        (candidate.Check.Units < than.Check.Units || candidate.Total.Units < than.Total.Units);

    // Called only after the consumer has assigned the read's absence policy. Lexical reads reach this
    // door through their actual initializer and consumer, with each binding's provenance still intact.
    private static IRuleOperand PlaceRead(IRuleOperand operand, RuleCompileContext context) {
        if (context.Extending || operand is not StateCellOperand { UnheldAbsent: false } read) { return operand; }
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
    // A bound read's spelling, for the name its slot shows when no authored local holds it.
    private static string Spell(RuleCompileContext context, BoundRead read) {
        var row = context.Catalog.Descriptors[read.RowOrdinal].Name;

        return (read.Binding switch {
            BoundKey.Each => $"{row}[$each]",
            BoundKey.Member => $"{row}[$member]",
            _ => (read.Key.IsValid ? $"{row}.{context.Catalog.Keys[read.Key].Value}" : row),
        });
    }
    // Every cell a firing of the rule can write, the extension's declared effects included, with every row the arena
    // recomputes from a written one; null when an effect restores state no write set names.
    private static List<CellAccess>? Footprint(CompiledRule rule, RuleExtensionNeeds needs, RuleCompileContext context) {
        if (needs.Restores || RuleEffects.ContainsRewind(effects: rule.EffectArms())) {
            return null;
        }

        var writes = new List<CellAccess>();

        rule.CollectWrites(into: writes);
        writes.AddRange(collection: needs.Writes);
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

    private static RuleExtensionNeeds Declare(RuleExtension? extension, CompiledRule written, RuleCompileContext context) {
        var needs = new RuleExtensionNeeds(context.Catalog, extension is null ? 0 : written.Locals?.Length ?? 0);
        if (extension is null) { return needs; }

        context.Extending = true;
        try {
            extension.Declare(written, context, needs);
        } finally {
            context.Extending = false;
        }
        return needs;
    }

    private static CompiledRule Extend(RuleExtension? extension, CompiledRule placed, RuleExtensionNeeds needs, RuleCompileContext context) {
        if (extension is null) { return placed; }

        var allowed = new List<CellAccess>();
        placed.CollectWrites(allowed);
        allowed.AddRange(needs.Writes);
        var restores = RuleEffects.Rewinds(placed.EffectArms()).Select(rewind => rewind.Group).ToHashSet(StringComparer.Ordinal);
        restores.UnionWith(needs.RewindGroups);

        CompiledRule extended;
        context.Extending = true;
        try {
            extended = extension.Extend(placed, context);
        } finally {
            context.Extending = false;
        }

        if (!(placed.Locals ?? []).SequenceEqual(extended.Locals ?? []) ||
            !(placed.Deferred ?? []).SequenceEqual(extended.Deferred ?? [])) {
            throw new InvalidOperationException($"Rule '{placed.Name}': its extension changed the priced local layout or phase.");
        }

        var effects = extended.EffectArms().ToArray();
        foreach (var rewind in RuleEffects.Rewinds(effects)) {
            if (!restores.Contains(rewind.Group)) {
                throw new InvalidOperationException($"Rule '{placed.Name}': its extension restores state without declaring group '{rewind.Group}'.");
            }
        }

        var writes = new List<CellAccess>();
        CollectExtensionWrites(effects, context.Catalog, writes);
        foreach (var write in writes) {
            if (!allowed.Exists(declared => declared.RowOrdinal == write.RowOrdinal &&
                (!declared.Key.IsValid || (declared.Key == write.Key && declared.Reach == write.Reach)))) {
                throw new InvalidOperationException($"Rule '{placed.Name}': its extension writes row {write.RowOrdinal}, which its declaration did not cover.");
            }
        }
        return extended;
    }

    // A lexical initializer that stays in its evaluation region can be substituted before type checking
    // when no consumer asks for absence. Captures and absence-aware uses keep their compiled binding.
    private static ExpressionProgram PlaceLets(ExpressionProgram expression) {
        if (!expression.HasLexicalInstructions()) {
            return expression;
        }

        if (AnswersAbsence(expression: expression)) {
            return expression;
        }

        var subprograms = expression.Subprograms;
        Dictionary<int, Instruction>? replaced = null;

        foreach (var (let, value) in OneReadLets(expression: expression)) {
            if (!ReadInsideOperand(expression: expression, index: let.Index) && !ReadOutsideOwnBodies(expression: expression, let: let)) {
                (replaced ??= [])[let.Index] = value;
            }
        }
        if (replaced is null) {
            return expression;
        }

        return new ExpressionProgram(Instructions: Rewrite(instructions: expression.Instructions)) {
            Subprograms = [.. subprograms.Select(selector: subprogram => (subprogram with { Instructions = Rewrite(instructions: subprogram.Instructions) }))],
        };

        IReadOnlyList<Instruction> Rewrite(IReadOnlyList<Instruction> instructions) {
            List<Instruction>? output = null;

            for (var index = 0; (index < instructions.Count); index++) {
                var instruction = instructions[index];
                var written = (instruction.Payload switch {
                    InstructionPayload.Let let when replaced.ContainsKey(key: let.Index) => Rewrite(instructions: subprograms[let.Body].Instructions),
                    InstructionPayload.LetRead read when replaced.TryGetValue(key: read.Index, value: out var replacement) => [replacement],
                    _ => null,
                });

                if (written is null) {
                    output?.Add(item: instruction);
                    continue;
                }

                output ??= [.. instructions.Take(count: index)];
                output.AddRange(collection: written);
            }

            return (output ?? instructions);
        }
    }
    // Every let of a program whose initializer is one state or channel read, with that read's instruction.
    private static IEnumerable<(InstructionPayload.Let Let, Instruction Value)> OneReadLets(ExpressionProgram expression) {
        foreach (var instructions in expression.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: expression.Instructions)) {
            foreach (var instruction in instructions) {
                if ((instruction.Payload is InstructionPayload.Let let) && (((uint)let.Value) < ((uint)expression.Subprograms.Count)) &&
                    (expression.Subprograms[let.Value].Instructions is [{ Payload: InstructionPayload.State } value])) {
                    yield return (let, value);
                }
            }
        }
    }
    // Whether a let is read inside a program an operand carries (a key or a channel's expression argument), at any
    // depth.
    private static bool ReadInsideOperand(ExpressionProgram expression, int index) {
        foreach (var instructions in expression.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: expression.Instructions)) {
            foreach (var instruction in instructions) {
                if ((instruction.Payload is InstructionPayload.State state) && (Carries(reference: state.Name) || Carries(reference: state.Key))) {
                    return true;
                }
            }
        }

        return false;

        bool Carries(StateChannelRef? reference) => (reference?.Call?.Arguments ?? []).Any(predicate: argument => argument switch {
            ChannelArgument.Expression { Program: var program } => Reads(program: program),
            ChannelArgument.Zone { Program: var program } => Reads(program: program),
            _ => false,
        });
        bool Reads(ExpressionProgram program) => program.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: program.Instructions)
            .Any(predicate: instructions => instructions.Any(predicate: instruction => ((instruction.Payload is InstructionPayload.LetRead read) && (read.Index == index)) ||
                ((instruction.Payload is InstructionPayload.State state) && (Carries(reference: state.Name) || Carries(reference: state.Key)))));
    }
    // Whether anything in a program answers absence (isAbsent, the left of `??`).
    private static bool AnswersAbsence(ExpressionProgram expression) =>
        expression.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: expression.Instructions)
            .Any(predicate: static instructions => instructions.Any(predicate: static instruction => (instruction.Operation is ExpressionOp.IsAbsent or ExpressionOp.Coalesce)));
    // Whether a let is read outside the bodies it owns: its body and the lets' bodies and initializers inside it, which
    // run in its own evaluation region; a fold's or a function's body runs apart.
    private static bool ReadOutsideOwnBodies(ExpressionProgram expression, InstructionPayload.Let let) {
        var total = 0;

        foreach (var instructions in expression.Subprograms.Select(selector: static subprogram => subprogram.Instructions).Prepend(element: expression.Instructions)) {
            total += instructions.Count(predicate: instruction => (instruction.Payload is InstructionPayload.LetRead read) && (read.Index == let.Index));
        }

        var own = 0;
        var visited = new HashSet<int>();

        Count(body: let.Body);

        return (own < total);

        void Count(int body) {
            if ((((uint)body) >= ((uint)expression.Subprograms.Count)) || !visited.Add(item: body)) {
                return;
            }
            foreach (var instruction in expression.Subprograms[body].Instructions) {
                switch (instruction.Payload) {
                    case InstructionPayload.LetRead read when (read.Index == let.Index):
                        own++;

                        break;
                    case InstructionPayload.Let inner:
                        Count(body: inner.Value);
                        Count(body: inner.Body);

                        break;
                }
            }
        }
    }

    private static CompiledRuleLocal CompileSlot(PlacedSlot slot, RuleCompileContext context) {
        var kind = slot.Read.Kind;
        var expression = context.Programs.Intern([new CompiledExpressionToken(
            Operation: ExpressionOp.Operand, Operand: slot.Source, CarrierKind: kind)], kind, kind);

        return new CompiledRuleLocal(CarrierKind: kind, Expression: expression, Kind: kind, Name: slot.Name);
    }
}
