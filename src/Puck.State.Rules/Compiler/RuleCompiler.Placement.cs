namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A bound read: one read of a fixed document row's cell, under a literal key or the binding's own $each or $member
    // key, in its row's numeric kind, that no effect of the rule can move. Within one firing it answers one value,
    // never absent and never faulting, wherever it runs, so reading it again and reading it from a slot agree.
    internal readonly record struct BoundRead(int RowOrdinal, BoundKey Binding, CellKey Key, CellKind Kind);

    // A slot the placement gives one bound read, ahead of every authored local: the program it is filled by, the name
    // a trace shows (the first authored local holding the read, else the read's spelling), and the key `$local:`
    // reads it by, which no authored local can spell.
    internal sealed record PlacedSlot(BoundRead Read, string Key, string Name, ExpressionProgram Source);

    // Where one compile places a rule's bound reads. A local named in InPlace holds no slot of its own: a read of it is
    // its read written in place, or the slot its read shares (LocalSlots). A let met in Lets is written in place, or
    // read from the slot it names; any other let of one operand read is written in place unless a body it does not
    // own reads it (DefaultLetPlacement).
    internal sealed class RulePlacement {
        internal required IReadOnlySet<string> InPlace { get; init; }
        internal required PlacedSlot[] Slots { get; init; }
        internal required IReadOnlyDictionary<string, PlacedSlot> LocalSlots { get; init; }
        internal required IReadOnlyDictionary<Instruction, PlacedSlot?> Lets { get; init; }
    }

    // A bound read the rule spells, with the program a slot holding it is filled by, the name its slot shows, and what
    // one read of it costs.
    private sealed record BoundSource(BoundRead Read, ExpressionProgram Source, string Name, long Units);

    // What the rule, compiled as written, offers the placement: the locals that may be written in place (each bound
    // read, and each alias of another local), the lets whose read is a bound read or a local, and every bound read
    // either spells, in canonical order (row, binding, key, kind), so the order never depends on spelling.
    private sealed class Judgement(IReadOnlySet<string> inPlace, IReadOnlyDictionary<string, BoundRead> locals, IReadOnlyDictionary<Instruction, BoundRead?> lets, BoundSource[] reads, RuleExtensionNeeds needs) {
        internal RuleExtensionNeeds Needs { get; } = needs;
        internal BoundSource[] Reads { get; } = reads;

        // The placement that gives a slot to exactly the reads in `slotted` and writes every other bound read in place.
        internal RulePlacement Plan(IReadOnlySet<BoundRead> slotted) {
            var slots = new List<PlacedSlot>();
            var bySlot = new Dictionary<BoundRead, PlacedSlot>();

            foreach (var read in Reads) {
                if (slotted.Contains(item: read.Read)) {
                    var slot = new PlacedSlot(Key: $"{StateRowShape.ReservedNamePrefix}placed{slots.Count}", Name: read.Name, Read: read.Read, Source: read.Source);

                    slots.Add(item: slot);
                    bySlot.Add(key: read.Read, value: slot);
                }
            }

            var localSlots = new Dictionary<string, PlacedSlot>(comparer: StringComparer.Ordinal);

            foreach (var (name, read) in locals) {
                if (bySlot.TryGetValue(key: read, value: out var slot)) {
                    localSlots.Add(key: name, value: slot);
                }
            }

            var placedLets = new Dictionary<Instruction, PlacedSlot?>();

            foreach (var (value, read) in lets) {
                placedLets.Add(key: value, value: (((read is { } bound) && bySlot.TryGetValue(key: bound, value: out var slot)) ? slot : null));
            }

            return new RulePlacement {
                InPlace = inPlace,
                Lets = placedLets,
                LocalSlots = localSlots,
                Slots = [.. slots],
            };
        }
    }

    // Compiles a rule, placing its bound reads by price. The rule compiles as written first, which judges what may move
    // (Judge); a rule with nothing to place is that compile. Otherwise every bound read is written in place (the
    // canonical program, which a `local` and the `let` spelling it reach alike), and each bound read whose one read
    // costs more than a slot's load is then given a slot when that costs less (Cheaper), in canonical order. The
    // extension declares its dependencies once, against the rule as written, and runs once, over the rule as placed.
    private static CompiledRule CompilePlaced(Rule rule, RuleCompileContext context, RuleExtension? extension, bool requireEffects) {
        Judgement? judged = null;
        var written = CompileOnce(context: context, placement: null, requireEffects: requireEffects, rule: rule, finish: compiled => {
            var needs = Declare(context: context, extension: extension, written: compiled);

            judged = Judge(context: context, needs: needs, rule: rule, written: compiled);

            return ((judged is null) ? Extend(context: context, extension: extension, needs: needs, placed: compiled) : compiled);
        });

        if (judged is not { } judgement) {
            return written;
        }

        var slotted = new HashSet<BoundRead>();
        var plan = judgement.Plan(slotted: slotted);
        var best = CompileOnce(context: context, finish: null, placement: plan, requireEffects: requireEffects, rule: rule);
        var price = best.CostBreakdown(context: context);

        foreach (var read in judgement.Reads) {
            if (read.Units <= LocalOperand.LoadUnits) {
                continue;
            }

            var trial = judgement.Plan(slotted: new HashSet<BoundRead>(collection: slotted) { read.Read });
            var compiled = CompileOnce(context: context, finish: null, placement: trial, requireEffects: requireEffects, rule: rule);
            var cost = compiled.CostBreakdown(context: context);

            if (Cheaper(candidate: cost, than: price)) {
                _ = slotted.Add(item: read.Read);
                plan = trial;
                best = compiled;
                price = cost;
            }
        }

        return ((extension is null)
            ? best
            : CompileOnce(context: context, placement: plan, requireEffects: requireEffects, rule: rule, finish: compiled => Extend(context: context, extension: extension, needs: judgement.Needs, placed: compiled))
        );
    }
    // Whether a placement is taken over the one before it: it costs no more before the gate and no more in all, and less
    // in one of them, so work only moves from the check, which every evaluation runs, toward the firing, and a tie keeps
    // the read in place.
    private static bool Cheaper(RuleCost candidate, RuleCost than) =>
        candidate.Check.IsKnown && candidate.Total.IsKnown && than.Check.IsKnown && than.Total.IsKnown &&
        (candidate.Check.Units <= than.Check.Units) && (candidate.Total.Units <= than.Total.Units) &&
        ((candidate.Check.Units < than.Check.Units) || (candidate.Total.Units < than.Total.Units));

    // What the rule compiled as written offers the placement, or null when nothing may move. A local may be written in
    // place when its program is one bound read in the local's kind, or one read of another local in its kind (an alias),
    // and no key binding reads its slot (RuleCompileContext.SlotReads) and the extension does not depend on it. A let
    // may be when its initializer is one bound read or one local read (RuleCompileContext.BoundLets).
    private static Judgement? Judge(Rule rule, CompiledRule written, RuleCompileContext context, RuleExtensionNeeds needs) {
        var compiled = (written.Locals ?? []);
        var authored = (rule.Locals ?? []);

        if (((compiled.Length == 0) && (context.BoundLets.Count == 0)) || (Footprint(context: context, needs: needs, rule: written) is not { } footprint)) {
            return null;
        }

        var inPlace = new HashSet<string>(comparer: StringComparer.Ordinal);
        var locals = new Dictionary<string, BoundRead>(comparer: StringComparer.Ordinal);
        var reads = new Dictionary<BoundRead, BoundSource>();

        for (var ordinal = 0; ((ordinal < compiled.Length) && (ordinal < authored.Count)); ordinal++) {
            var local = compiled[ordinal];

            if (context.SlotReads.Contains(item: ordinal) || needs.Locals.Contains(item: local.Name) || (authored[ordinal] is not { } source) || (source.Name.Value != local.Name)) {
                continue;
            }
            switch (local.Expression.Tokens) {
                case [{ Operation: ExpressionOp.Operand, Operand: LocalOperand target }] when (target.ValueKind == local.Kind):
                    _ = inPlace.Add(item: local.Name);

                    break;
                case [{ Operation: ExpressionOp.Operand, Operand: StateCellOperand read }] when (read.ValueKind == local.Kind) && TryBound(context: context, footprint: footprint, read: read, bound: out var bound):
                    _ = inPlace.Add(item: local.Name);
                    locals.Add(key: local.Name, value: bound);
                    _ = reads.TryAdd(key: bound, value: new BoundSource(Name: local.Name, Read: bound, Source: source.Expression, Units: read.Cost(context: context).Units));

                    break;
            }
        }

        var lets = new Dictionary<Instruction, BoundRead?>();

        foreach (var value in context.BoundLets.ToArray()) {
            switch (CompileRead(context: context, ruleName: rule.Name.Value, value: value)) {
                case [{ Operation: ExpressionOp.Operand, Operand: LocalOperand }]:
                    lets.Add(key: value, value: null);

                    break;
                case [{ Operation: ExpressionOp.Operand, Operand: StateCellOperand read }] when TryBound(context: context, footprint: footprint, read: read, bound: out var bound):
                    lets.Add(key: value, value: bound);
                    _ = reads.TryAdd(key: bound, value: new BoundSource(Name: Spell(context: context, read: bound), Read: bound, Source: new ExpressionProgram(Instructions: [value]), Units: read.Cost(context: context).Units));

                    break;
            }
        }
        if ((inPlace.Count == 0) && (lets.Count == 0)) {
            return null;
        }

        var ordered = reads.Values.ToArray();

        Array.Sort(array: ordered, comparison: static (left, right) => {
            var order = left.Read.RowOrdinal.CompareTo(value: right.Read.RowOrdinal);

            order = ((order != 0) ? order : ((byte)left.Read.Binding).CompareTo(value: (byte)right.Read.Binding));
            order = ((order != 0) ? order : left.Read.Key.Ordinal.CompareTo(value: right.Read.Key.Ordinal));
            return ((order != 0) ? order : ((byte)left.Read.Kind).CompareTo(value: (byte)right.Read.Kind));
        });

        return new Judgement(inPlace: inPlace, lets: lets, locals: locals, needs: needs, reads: ordered);
    }
    // The tokens one let initializer's instruction compiles to on its own, or null when it does not compile alone.
    private static CompiledExpressionToken[]? CompileRead(RuleCompileContext context, string ruleName, Instruction value) {
        try {
            return CompileExpressionTokens(context: context, expression: new ExpressionProgram(Instructions: [value]), kind: CellKind.Int, result: out _, resultKind: null, ruleName: ruleName, verb: "let");
        } catch (RuleException) {
            return null;
        }
    }
    // Whether a read is a bound read: a fixed document row's cell (the rule's effects alone write it within a firing,
    // and the row is not one a host owns) under a literal key or the binding's own $each or $member key, read as zero
    // when the row does not hold it, in a numeric kind, that no write of the rule's footprint can move.
    private static bool TryBound(RuleCompileContext context, StateCellOperand read, List<CellAccess> footprint, out BoundRead bound) {
        bound = default;
        if ((read.RowFrom is not null) || read.UnheldAbsent || (read.ValueKind is not (CellKind.Int or CellKind.Fixed)) ||
            (read.KeyFrom is not (null or { IsEach: true } or { IsMember: true })) ||
            (((uint)read.RowOrdinal) >= ((uint)context.Catalog.Count)) || context.Catalog.Descriptors[read.RowOrdinal].HostOwned) {
            return false;
        }

        var cells = new List<CellAccess>();

        read.CollectReads(into: cells);
        if (cells.Exists(match: cell => footprint.Exists(match: write => write.Overlaps(other: cell)))) {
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
        if (needs.Restores || RestoresState(effects: rule.Effects)) {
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
    // Whether an effect, in any arm, restores state wholesale (a rewind), which no write set names.
    internal static bool RestoresState(IEnumerable<IRuleEffect> effects) {
        foreach (var effect in effects) {
            if (effect is RewindGroupEffect) {
                return true;
            }
            foreach (var arm in effect.Arms) {
                if (RestoresState(effects: arm)) {
                    return true;
                }
            }
        }

        return false;
    }

    // Runs the extension's declaration in the rule's scope, recording every local it reads as one it depends on.
    private static RuleExtensionNeeds Declare(RuleExtension? extension, CompiledRule written, RuleCompileContext context) {
        var needs = new RuleExtensionNeeds();

        if (extension is null) {
            return needs;
        }

        var reads = new HashSet<int>();

        context.LocalReads = reads;
        context.Extending = true;
        try {
            extension.Declare(asWritten: written, context: context, needs: needs);
        } finally {
            context.LocalReads = null;
            context.Extending = false;
        }
        foreach (var ordinal in reads) {
            needs.AddLocal(name: written.Locals![ordinal].Name);
        }

        return needs;
    }
    // Runs the extension once, over the rule as placed, and holds it to its declaration: every cell it writes is one the
    // rule or the declaration names.
    private static CompiledRule Extend(RuleExtension? extension, CompiledRule placed, RuleExtensionNeeds needs, RuleCompileContext context) {
        if (extension is null) {
            return placed;
        }

        CompiledRule extended;

        context.Extending = true;
        try {
            extended = extension.Extend(placed: placed, context: context);
        } finally {
            context.Extending = false;
        }

        var allowed = new List<CellAccess>();
        var writes = new List<CellAccess>();

        placed.CollectWrites(into: allowed);
        allowed.AddRange(collection: needs.Writes);
        extended.CollectWrites(into: writes);
        foreach (var write in writes) {
            if (!allowed.Exists(match: declared => ((declared.RowOrdinal == write.RowOrdinal) && (!declared.Key.IsValid || (declared.Key == write.Key))))) {
                throw new InvalidOperationException(message: $"Rule '{placed.Name}': its extension writes row {write.RowOrdinal}, which its declaration (RuleExtension.Declare) did not name.");
            }
        }

        return extended;
    }

    // Writes a program's lets of one operand read where their reads are, or reads them from a slot, as the compile's
    // placement says. In a compile with no placement, each such let is written in place unless a body it does not own
    // reads it (a fold's, a function's), and is recorded for the judge when the program answers no absence, since a
    // slot reads an unheld cell as zero where a read answering absence reads it absent.
    private static ExpressionProgram PlaceLets(ExpressionProgram expression, RuleCompileContext context) {
        if (!expression.HasLexicalInstructions()) {
            return expression;
        }

        var subprograms = expression.Subprograms;
        var answers = AnswersAbsence(expression: expression);
        Dictionary<int, Instruction>? replaced = null;

        foreach (var (let, value) in OneReadLets(expression: expression)) {
            Instruction? replacement;

            // A read inside an operand's own program (a computed key) resolves through the lexical scope, which no
            // rewrite of the instruction lists reaches, so such a let keeps its binding.
            if (ReadInsideOperand(expression: expression, index: let.Index)) {
                continue;
            }

            if (!context.Extending && (context.Placement is { } placement) && placement.Lets.TryGetValue(key: value, value: out var slot)) {
                replacement = ((slot is null) ? value : LocalRead(key: slot.Key));
            } else {
                if (!context.Extending && (context.Placement is null) && !answers) {
                    _ = context.BoundLets.Add(item: value);
                }
                replacement = (ReadOutsideOwnBodies(expression: expression, let: let) ? null : value);
            }
            if (replacement is not null) {
                (replaced ??= [])[let.Index] = replacement;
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
    // The instruction reading the placed slot `key` names.
    private static Instruction LocalRead(string key) => new(
        Operation: ExpressionOp.Operand,
        Payload: new InstructionPayload.State(Name: StateChannelRef.Parse(spelling: (RuleFacts.LocalPrefix + key)))
    );
    // Compiles a placed slot's program, in its read's own kind.
    private static CompiledRuleLocal CompileSlot(PlacedSlot slot, Rule rule, RuleCompileContext context) {
        var expression = CompileExpression(
            context: context,
            expression: slot.Source,
            kind: slot.Read.Kind,
            result: out var result,
            resultKind: slot.Read.Kind,
            ruleName: rule.Name.Value,
            verb: $"local '{slot.Name}'"
        );

        return new CompiledRuleLocal(CarrierKind: slot.Read.Kind, Expression: expression, Kind: result, Name: slot.Name);
    }
    // The program a local written in place compiles from: a read of the slot its read shares, or its own.
    private static RuleLocal? PlacedSource(RuleLocal? local, RuleCompileContext context) =>
        (((local is not null) && (context.Placement is { } placement) && placement.LocalSlots.TryGetValue(key: local.Name.Value, value: out var slot))
            ? (local with { Expression = new ExpressionProgram(Instructions: [LocalRead(key: slot.Key)]) })
            : local);
}
