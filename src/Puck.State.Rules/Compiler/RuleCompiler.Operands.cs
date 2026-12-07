using System.Globalization;
using Puck.Maths;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    /// <summary>Resolves a qualified pool field (<c>binding.field</c>) in the active lexical instance scope.</summary>
    public static bool TryResolveInstanceField(StateChannelRef reference, RuleCompileContext context, out RuleInstanceBinding binding, out StatePoolFieldDescriptor field) {
        ArgumentNullException.ThrowIfNull(argument: context);
        if (reference.PoolField is not { Binding: { } bindingName, Pool: null, Slot: null } typed) {
            binding = default;
            field = default;
            return false;
        }
        if (!context.TryInstanceBinding(binding: out binding, name: bindingName)) {
            field = default;
            return false;
        }

        foreach (var candidate in binding.Pool.Fields) {
            if (string.Equals(a: candidate.Name.Value, b: typed.Field, comparisonType: StringComparison.Ordinal)) {
                field = candidate;
                return true;
            }
        }
        field = default;
        return false;
    }
    /// <summary>Determines whether a row declares the cell a literal key names: an authored cell, on a board
    /// row any cell of its topology, or on a row keyed over another row's keys any key that row declares; each is
    /// declared whether or not it holds a value.</summary>
    /// <param name="row">The row read.</param>
    /// <param name="key">The literal cell key.</param>
    /// <param name="context">The compile context the board's topology resolves in.</param>
    /// <returns><see langword="true"/> when a read of the cell can see a value.</returns>
    public static bool DeclaresCell(StateRowDeclaration row, string key, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: context);

        return context.DeclaresCell(key: key, row: row);
    }

    // A channel argument spelled `<family>[$member]` inside a sweep over a row family names the binding's own member
    // of that family: the channel compiles once per member with the member's row in the argument (MemberOperand). The
    // channels that select a live row themselves (a pattern, a reduction, a zone) keep their own selection.
    private static bool TryResolveMemberOperand(ChannelCall? call, StateChannelRef? cell, in OperandSite site, RuleCompileContext context, out ResolvedOperand resolved) {
        resolved = default;

        if ((call is null) || (call.Channel is "match" or "reduce" or "zones")) {
            return false;
        }

        var position = -1;
        var family = default(RowFamily);

        for (var index = 0; (index < call.Count); index++) {
            if (TryMemberSelection(context: context, family: out family, text: call.Text(index: index))) {
                position = index;
                break;
            }
        }
        if (position < 0) {
            return false;
        }

        var members = new IRuleOperand?[(FamilySpan(family: family) + 1)];
        var kind = (CellKind?)null;
        var addresses = -1;
        string? describe = null;

        for (var member = 0; (member < members.Length); member++) {
            if (!family.TryGetOrdinal(index: member, ordinal: out var ordinal)) {
                continue;
            }

            var arguments = call.Arguments.ToArray();
            var selection = call.Text(index: position);

            // Every argument spelling the same selection names the same member (a board row and the chair a body
            // reference names on it, `board(pointer, cells[$member], chair, cells[$member], 0)`).
            for (var at = position; (at < arguments.Length); at++) {
                if (string.Equals(a: call.Text(index: at), b: selection, comparisonType: StringComparison.Ordinal)) {
                    arguments[at] = new ChannelArgument.Word(Text: context.Catalog.Descriptors[ordinal].Name);
                }
            }

            var compiled = ResolveRead(cell: cell, context: context, operand: StateChannelRef.OfCall(call: call with { Arguments = arguments }), site: in site);

            if (((kind is { } agreed) && (agreed != compiled.Operand.ValueKind)) || ((addresses >= 0) && (addresses != compiled.Operand.Addresses.Length))) {
                throw new RuleException(
                    detail: $"'{ChannelSpelling.Print(call: call)}' reads its family's members in different shapes, so one binding's member cannot stand for another's",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: site.RuleName
                );
            }

            kind = compiled.Operand.ValueKind;
            addresses = compiled.Operand.Addresses.Length;
            describe ??= compiled.Describe;
            members[member] = compiled.Operand;
        }
        if (kind is not { } valueKind) {
            return false;
        }

        resolved = new ResolvedOperand(describe: Describe(key: cell?.Spelling, name: ChannelSpelling.Print(call: call)), operand: new MemberOperand(members: members, valueKind: valueKind));

        return true;
    }
    // The one reading of a dot in a reference, which every read, write and schedule takes before it resolves its row.
    // No row or cell name holds a dot (CellName), so a dot always joins two parts:
    // - `move[$member].from`, a family member chosen live and then its literal cell, is the member and the key;
    // - `a.b`, however it was spelled (the expression grammar's typed field, a JSON state reference, a channel's cell
    //   argument), is the field `b` of a pool binding `a` live in this scope, and otherwise the cell `b` of the declared
    //   state row `a`. No binding takes a row's name (RuleCompileContext.PushInstanceBinding), so the two never compete.
    // A dotted name that is neither stays a binding's field, which the resolver refuses by naming both readings.
    private static void ResolveDot(ref StateChannelRef name, ref StateChannelRef? key, RuleCompileContext context) {
        if ((key is not null) || (name.Call is not null)) {
            return;
        }
        if ((name.PoolField is null) && (name.Spelling.LastIndexOf(value: "].", comparisonType: StringComparison.Ordinal) is var member and > 0) &&
            CellName.TryParse(candidate: name.Spelling[(member + 2)..], name: out _, reason: out _)) {
            key = StateChannelRef.OfName(name: name.Spelling[(member + 2)..]);
            name = StateChannelRef.OfName(name: name.Spelling[..(member + 1)]);

            return;
        }

        string binding;
        string field;

        if (name.PoolField is { Binding: { } typedBinding, Pool: null, Slot: null } typed) {
            binding = typedBinding;
            field = typed.Field;
        } else if ((name.PoolField is null) && (name.Spelling.IndexOf(value: '.') is var dot and > 0) &&
            CellName.TryParse(candidate: name.Spelling[..dot], name: out _, reason: out _) &&
            CellName.TryParse(candidate: name.Spelling[(dot + 1)..], name: out _, reason: out _)) {
            binding = name.Spelling[..dot];
            field = name.Spelling[(dot + 1)..];
        } else {
            return;
        }
        if (context.TryInstanceBinding(binding: out _, name: binding) || (context.FindRow(name: binding) is null)) {
            name = StateChannelRef.OfBindingField(binding: binding, field: field);

            return;
        }

        key = StateChannelRef.OfName(name: field);
        name = StateChannelRef.OfName(name: binding);
    }
    // A family of slots read or written by its member index (`turn[$member]` over `slot turn[n]`): the member the index
    // selects live, at its one cell. With `whole`, a family of tallies too, whose member a key-less write empties
    // (`counts[$member] = 0`). A name that is a row, or a family of keyed rows, is not one.
    private static bool TrySlotMember(string name, StateChannelRef? cell, string ruleName, string where, RuleCompileContext context, out LiveRow? live, bool whole = false) {
        live = null;

        if (!((cell is not null) &&
            (context.FindRow(name: name) is null) &&
            CellName.TryParse(candidate: name, name: out var familyName, reason: out _) &&
            context.Catalog.TryGetFamily(family: out var family, name: familyName) &&
            family.TryFirstOrdinal(ordinal: out var first) &&
            (context.FindRowAt(rowOrdinal: first) is { } member) &&
            (member.IsSlot || (whole && (member.EffectiveDomain is StateDomain.Tally or StateDomain.Window))))) {
            return false;
        }
        var spelling = $"{name}[{cell.Spelling}]";
        if (cell.Call is { Channel: "expr", Arguments: [ChannelArgument.Expression expression] }) {
            live = LiveRow.OverFamily(family, CompileKeyExpression(expression.Program, ruleName, context, where),
                spelling, sweepsFamily: context.ForEachFamily is not null);
            return true;
        }
        return TryResolveLiveRow(context: context, name: spelling, row: out live, ruleName: ruleName, where: where);
    }
    /// <summary>Returns whether a name argument spells the binding's own member of a declared row family,
    /// <c>&lt;family&gt;[$member]</c>, inside a rule that sweeps a row family, so a channel or effect naming it is compiled
    /// once per member of that family.</summary>
    /// <param name="text">The argument's spelling.</param>
    /// <param name="context">The compile context, whose rule's sweep and catalog decide.</param>
    /// <param name="family">The family the argument names, on success.</param>
    /// <returns><see langword="true"/> when the argument names the binding's own member.</returns>
    public static bool TryMemberSelection(string text, RuleCompileContext context, out RowFamily family) {
        ArgumentNullException.ThrowIfNull(argument: text);
        ArgumentNullException.ThrowIfNull(argument: context);

        family = default;

        const string Suffix = "[$member]";

        return ((context.ForEachFamily is not null) &&
            text.EndsWith(value: Suffix, comparisonType: StringComparison.Ordinal) &&
            CellName.TryParse(candidate: text[..^Suffix.Length], name: out var name, reason: out _) &&
            context.Catalog.TryGetFamily(family: out family, name: name));
    }
    private static IRuleOperand CreateCellRead(RuleCompileContext context, StateRowDeclaration row, int rowOrdinal, CellKey key, CompiledCellRef? keyFrom) {
        var operand = context.CreateCellRead(key: key, keyFrom: keyFrom, row: row, rowOrdinal: rowOrdinal);

        context.Needs.AddFact(fact: operand);
        return operand;
    }
    private static bool TryResolveStaticInstanceField(StateChannelRef reference, StateChannelRef? cell, RuleCompileContext context, out StatePoolDescriptor? pool, out StatePoolFieldDescriptor field, out StateInstanceHandle handle) {
        pool = null;
        field = default;
        handle = default;
        if ((reference.PoolField is not { Pool: { } poolName, Slot: { } slot, Binding: null } typed) || (cell is not null) || !context.TryStaticPoolHandle(handle: out handle, pool: out pool, poolName: poolName, slot: slot) || (pool is null)) {
            return false;
        }
        foreach (var candidate in pool.Fields) {
            if (string.Equals(a: candidate.Name.Value, b: typed.Field, comparisonType: StringComparison.Ordinal)) {
                field = candidate;
                return true;
            }
        }
        pool = null;
        handle = default;
        return false;
    }

    /// <summary>Resolves any read operand — a compareState's primary (state, key) pair, its comparand, a
    /// setState/addState's live copy source, an expression's state token — through the same reserved-channel/state-row
    /// walk, so no two of them can drift into different readings of the same name. The registered families are
    /// consulted first, then the library's own channels, then the declared rows.</summary>
    /// <param name="operand">The authored operand: a row name, or a reserved channel as a call.</param>
    /// <param name="cell">The authored cell key, or <see langword="null"/>.</param>
    /// <param name="site">Where the operand is spelled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The resolved operand.</returns>
    public static ResolvedOperand ResolveOperand(StateChannelRef operand, StateChannelRef? cell, in OperandSite site, RuleCompileContext context) {
        var resolved = ResolveRead(operand, cell, in site, context);
        return resolved with { Operand = PlaceRead(resolved.Operand, context) };
    }

    private static ResolvedOperand ResolveRead(StateChannelRef operand, StateChannelRef? cell, in OperandSite site, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: operand);

        ResolveDot(context: context, key: ref cell, name: ref operand);

        // The spellings are what a refusal and a read-back quote; the call is what the walk dispatches on.
        var call = operand.Call;
        var key = cell?.Spelling;
        var name = operand.Spelling;

        if (TryResolveMemberOperand(call: call, cell: cell, context: context, resolved: out var perMember, site: in site)) {
            return perMember;
        }

        foreach (var family in context.Vocabulary.Operands) {
            if (family.TryCompile(
                cell: cell,
                context: context,
                fact: out var fact,
                reference: operand,
                site: in site
            )) {
                context.Needs.AddFact(fact: fact);

                return new ResolvedOperand(
                    describe: Describe(
                        key: key,
                        name: name
                    ),
                    operand: fact!
                );
            }
        }

        if (TryResolveInstanceField(binding: out var instance, context: context, field: out var field, reference: operand)) {
            if (cell is not null) {
                throw new RuleException(
                    detail: $"'{site.Verb}' addresses pool field '{name}' with a cell key — a qualified field already selects one instance cell",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: site.RuleName
                );
            }
            if ((field.Kind == CellKind.Text) && !site.AllowText) {
                throw new RuleException(
                    detail: $"pool field '{name}' is kind=Text — a numeric expression cannot read text; use a Text equality gate",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: site.RuleName
                );
            }
            if (field.Kind == CellKind.Vector) {
                throw new RuleException(
                    detail: $"pool field '{name}' is kind=Vector — a scalar operand site cannot read it",
                    refusal: RuleRefusal.VectorEffectNotAdmitted,
                    ruleName: site.RuleName
                );
            }
            return new ResolvedOperand(
                describe: name,
                operand: new InstanceFieldOperand(pool: instance.Pool, field: field, bindingSlot: instance.Slot)
            );
        }
        if (TryResolveStaticInstanceField(cell: cell, context: context, field: out var staticField, handle: out var staticHandle, pool: out var staticPool, reference: operand)) {
            if ((staticField.Kind == CellKind.Text) && !site.AllowText) {
                throw new RuleException(
                    detail: $"pool field '{name}' is kind=Text — a numeric expression cannot read text; use a Text equality gate",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: site.RuleName
                );
            }
            if (staticField.Kind == CellKind.Vector) {
                throw new RuleException(
                    detail: $"pool field '{name}' is kind=Vector — a scalar operand site cannot read it",
                    refusal: RuleRefusal.VectorEffectNotAdmitted,
                    ruleName: site.RuleName
                );
            }
            return new ResolvedOperand(
                describe: name,
                operand: new StaticInstanceFieldOperand(field: staticField, handle: staticHandle, pool: staticPool!)
            );
        }
        // A dotted name ResolveDot left a binding's field: either a live binding without that field, or a name that is
        // neither a live binding nor a declared row.
        if (operand.PoolField is { Binding: { } bindingName } bindingField) {
            throw new RuleException(
                detail: (context.TryInstanceBinding(binding: out _, name: bindingName)
                    ? $"pool binding '{bindingName}' has no field '{bindingField.Field}'"
                    : $"'{name}' reads neither a pool binding's field nor a row's cell: pool binding '{bindingName}' is not live at this use, and no state row is declared '{bindingName}'{RowSuggestion(context: context, name: bindingName)}"),
                refusal: RuleRefusal.StateRowUnknown,
                ruleName: site.RuleName
            );
        }
        if (operand.PoolField is { Pool: { } poolName, Slot: { } slot } poolField) {
            if (!context.Catalog.TryGetPool(name: CellName.Parse(candidate: poolName), pool: out var declaredPool) || (declaredPool is null)) {
                throw new RuleException(detail: $"'{poolName}' names no declared pool{PoolSuggestion(context: context, name: poolName)}", refusal: RuleRefusal.StateRowUnknown, ruleName: site.RuleName);
            }
            throw new RuleException(
                detail: ((((uint)slot) >= ((uint)declaredPool.Capacity))
                    ? $"pool '{poolName}' slot {slot} lies outside capacity {declaredPool.Capacity}"
                    : $"pool '{poolName}' has no field '{poolField.Field}'"),
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: site.RuleName
            );
        }

        var ruleName = site.RuleName;

        // A reserved channel is dispatched on its name; what each argument means is the channel's own compiler's
        // business.
        switch (call?.Channel) {
            case "phase":
                return ResolvePhaseOperand(
                    call: call,
                    context: context,
                    key: cell,
                    name: name,
                    ruleName: ruleName
                );
            case "board":
                return ResolveBoardOperand(
                    call: call,
                    context: context,
                    key: cell,
                    name: name,
                    ruleName: ruleName
                );
            case "match":
                return ResolvePatternOperand(
                    call: call,
                    context: context,
                    key: cell,
                    name: name,
                    ruleName: ruleName
                );
            case "history":
                return ResolveHistoryOperand(
                    call: call,
                    context: context,
                    key: cell,
                    name: name,
                    ruleName: ruleName
                );
            case "odds":
                return ResolveOddsOperand(
                    call: call,
                    context: context,
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
            case "bagOdds":
                return ResolveBagOddsOperand(
                    call: call,
                    context: context,
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
            case "fingerprint":
                return ResolveFingerprintOperand(
                    call: call,
                    context: context,
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
            case "local":
                return ResolveLocalOperand(
                    context: context,
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
            case "table":
                return ResolveTableOperand(
                    context: context,
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
            case "search" when (name == RuleFacts.SearchPly):
                RefuseKeyOnReservedChannel(key: cell, keyFieldLabel: site.KeyFieldLabel, name: name, ruleName: ruleName);
                context.Needs.MarkReadsSearchPly();

                return new ResolvedOperand(describe: name, operand: SearchPlyOperand.Instance);
        }

        var describe = Describe(
            key: key,
            name: name
        );

        if (string.Equals(
            a: name,
            b: RuleFacts.Tick,
            comparisonType: StringComparison.Ordinal
        )) {
            RefuseKeyOnReservedChannel(
                key: cell,
                keyFieldLabel: site.KeyFieldLabel,
                name: name,
                ruleName: ruleName
            );
            context.Needs.CountTickRead();

            return new ResolvedOperand(
                describe: describe,
                operand: TickOperand.Instance
            );
        }
        if (call?.Channel == "reduce") {
            return ResolveReduceOperand(
                call: call,
                context: context,
                describe: describe,
                key: cell,
                keyFieldLabel: site.KeyFieldLabel,
                name: name,
                ruleName: ruleName
            );
        }
        if (call?.Channel == "symmetry") {
            return ResolveSymmetryOperand(
                call: call,
                context: context,
                describe: describe,
                key: cell,
                name: name,
                site: in site
            );
        }
        if (call is { Channel: "family", Arguments: [ChannelArgument.Word familyName, ChannelArgument.Expression selector] } &&
            CellName.TryParse(familyName.Text, out var familyCellName, out _) &&
            context.Catalog.TryGetFamily(familyCellName, out var selectedFamily)) {
            var index = CompileKeyExpression(selector.Program, ruleName, context, $"'{site.Verb}' {site.FieldLabel}");
            return ResolveLiveRowCell(LiveRow.OverFamily(selectedFamily, index, name, context.ForEachFamily is not null),
                cell, in site, context, describe);
        }
        if (TryResolveLiveRow(
            context: context,
            reference: operand,
            row: out var live,
            ruleName: ruleName,
            where: $"'{site.Verb}' {site.FieldLabel}"
        )) {
            return ResolveLiveRowCell(
                context: context,
                describe: describe,
                key: cell,
                live: live!,
                site: in site
            );
        }
        if (name.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: StateRow.ReservedNamePrefix
        )) {
            throw new RuleException(
                detail: $"'{name}' carries the reserved '{StateRow.ReservedNamePrefix}' prefix but names no known reserved channel",
                refusal: RuleRefusal.StateRowUnknown,
                ruleName: ruleName
            );
        }
        // A declared row name is dot-free by construction — this only ever fires for an author reaching for a
        // "row.key" spelling in one string.
        if (name.Contains(value: '.')) {
            throw new RuleException(
                detail: $"'{site.FieldLabel}' value '{name}' carries a '.' — a state row name is never dotted; address the cell with '{site.KeyFieldLabel}' instead of dotting it into '{site.FieldLabel}'",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        if ((call is null) && TrySlotMember(cell: cell, context: context, live: out var slotMember, name: name, ruleName: ruleName, where: $"'{site.Verb}' {site.FieldLabel}")) {
            var slotKind = (context.FindRowAt(rowOrdinal: FirstCandidate(row: slotMember!))?.Kind ?? CellKind.Int);

            if ((slotKind == CellKind.Text) && !site.AllowText) {
                throw new RuleException(
                    detail: $"state row '{name}' is kind=Text — a numeric expression cannot read text; use a Text equality gate",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            return ResolveLiveRowCell(context: context, describe: describe, key: null, live: slotMember!, site: in site);
        }

        var row = (context.FindRow(name: name)
            ?? throw new RuleException(
            detail: $"'{name}' names no declared state row{RowSuggestion(context: context, name: name)}",
            refusal: RuleRefusal.StateRowUnknown,
            ruleName: ruleName
        ));

        if (
            (row.Kind == CellKind.Text) &&
            !site.AllowText
        ) {
            throw new RuleException(
                detail: $"state row '{name}' is kind=Text — a numeric expression cannot read text; use a Text equality gate",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        var rowOrdinal = ResolveRowOrdinal(
            context: context,
            name: name
        );

        if (row.EffectiveDomain is StateDomain.Tally tally) {
            var (tallyKey, tallyKeyFrom) = ResolveTallyKey(cell: cell, context: context, key: key, row: row, ruleName: ruleName, site: in site);

            return new ResolvedOperand(
                describe: describe,
                operand: new TallyOperand(capacity: tally.Capacity, key: tallyKey, keyFrom: tallyKeyFrom, rowOrdinal: rowOrdinal)
            );
        }
        if (row.EffectiveDomain is StateDomain.Window window) {
            var (windowField, valueKind) = ResolveWindowField(cell: cell, key: key, row: row, ruleName: ruleName, site: in site, window: window);

            return new ResolvedOperand(
                describe: describe,
                operand: new WindowOperand(field: windowField, rowKind: row.Kind, rowOrdinal: rowOrdinal, valueKind: valueKind, window: window)
            );
        }
        if (TryResolveDynamicKey(
            cell: out var dynamicKey,
            context: context,
            reference: cell,
            keyFieldLabel: site.KeyFieldLabel,
            ruleName: ruleName,
            verb: site.Verb
        )) {
            if (!row.IsKeyed) {
                throw new RuleException(
                    detail: $"'{site.Verb}' {site.KeyFieldLabel} '{key}' addresses a cell by indirection, but row '{name}' is not keyed",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            return new ResolvedOperand(
                describe: describe,
                operand: CreateCellRead(context: context, key: default, keyFrom: dynamicKey, row: row, rowOrdinal: rowOrdinal)
            );
        }

        var resolvedKey = ResolveKey(
            key: key,
            keyFieldLabel: site.KeyFieldLabel,
            row: row,
            ruleName: ruleName,
            verb: site.Verb
        );

        // A read operand must address a cell the row declares today: an undeclared cell reads 0 until a write mints it,
        // and 0 forever under a misspelled key, so it refuses at compile instead, unless the read states what an unheld
        // cell means (`??`, `isAbsent`). A draw site's slot cell is declared by its facet.
        if (
            !site.AbsenceAnswered &&
            !DeclaresCell(context: context, key: resolvedKey, row: row) &&
            !(row.IsDraw && (resolvedKey == StateRow.SlotKey.Value))
        ) {
            throw new RuleException(
                detail: $"'{site.Verb}' {site.FieldLabel} '{name}' reads cell '{resolvedKey}', which the row does not declare — an undeclared cell reads 0 until a write mints it; declare the cell (an authored 0 is fine), or read it with `?? <resting value>`",
                refusal: RuleRefusal.StateCellUndeclared,
                ruleName: ruleName
            );
        }

        return new ResolvedOperand(
            describe: describe,
            operand: CreateCellRead(context: context, row: row, rowOrdinal: rowOrdinal, key: InternKey(context: context, name: resolvedKey), keyFrom: null)
        );
    }
    /// <summary>Parses a <c>$reduce:</c> op token.</summary>
    /// <param name="text">The token.</param>
    /// <param name="op">The op, on success.</param>
    /// <returns><see langword="true"/> when the token names an aggregate.</returns>
    public static bool TryParseReduceOp(string text, out StateReduceOp op) {
        op = (text switch {
            "max" => StateReduceOp.Max,
            "min" => StateReduceOp.Min,
            "sum" => StateReduceOp.Sum,
            "count" => StateReduceOp.Count,
            "arrangementRank" => StateReduceOp.ArrangementRank,
            "position" => StateReduceOp.Position,
            _ => StateReduceOp.None,
        });

        return (op != StateReduceOp.None);
    }

    private static string Describe(string name, string? key) => $"{name}{((key is { } spelled)
        ? $".{spelled}"
        : string.Empty)}";
    // The one door every `$local:` spelling resolves through. A value read of a local the compile writes in place is
    // that local's own compiled read, or the slot it shares (RuleCompiler.Placement.cs); a read through the slot (a key
    // binding, throughSlot) marks the local as one that keeps it.
    private static ResolvedOperand ResolveLocalOperand(string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context, bool throughSlot = false) {
        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        if (name.Length <= RuleFacts.LocalPrefix.Length) {
            throw new RuleException(
                detail: $"'{name}' does not spell '{RuleFacts.LocalPrefix}<name>'",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        var bound = name[RuleFacts.LocalPrefix.Length..];
        if (context.LocalOrdinals.TryGetValue(bound, out var ordinal)) {
            _ = context.LocalReads?.Add(item: ordinal);
            if (throughSlot) {
                _ = context.SlotReads.Add(item: ordinal);
            }
            var local = context.RuleLocals![ordinal];

            return new ResolvedOperand(
                describe: name,
                operand: new LocalOperand(name: bound, ordinal: ordinal, source: local, valueKind: local.Kind)
            );
        }
        if (context.Substituted.TryGetValue(bound, out var substituted)) {
            if (throughSlot) {
                throw new InvalidOperationException(message: $"Local '{bound}' is written in place, but a reference reads it through its slot.");
            }
            var operand = substituted.Expression.Tokens[0].Operand!;

            // A local written in place over another local, or over a read that shares a slot, reads that slot.
            if (operand is LocalOperand slot) {
                _ = context.LocalReads?.Add(item: slot.Ordinal);
            }

            return new ResolvedOperand(
                Describe: name,
                Operand: operand,
                ValueKind: substituted.Kind
            );
        }

        throw new RuleException(
            detail: $"local '{bound}' is read before it is declared: a rule's locals are evaluated in declared order, and each is read by the locals after it, the gate and the effects; declare '{bound}' before the first local that reads it",
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );
    }
    // $history:<row>:<age> — the value pushed age pushes ago. A whole-number age is bounded by the ring here; any
    // other spelling is an int expression evaluated per read, whose result outside 0..capacity-1 reads the ring's
    // empty value exactly as an out-of-range constant would. The age is everything after the second colon, so a
    // ternary's own colon stays inside it.
    private static ResolvedOperand ResolveHistoryOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, RuleCompileContext context) {
        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );
        var tokens = call.Tokens();

        if (
            (tokens.Length != 3) ||
            (key is not null)
        ) {
            throw Invalid(detail: "history read requires $history:<row>:<age> and no key");
        }

        var row = (context.FindRow(name: tokens[1]) ?? throw Invalid(detail: $"'{tokens[1]}' names no state row"));

        if (row.EffectiveDomain is not StateDomain.Ring history) {
            throw Invalid(detail: $"'{tokens[1]}' is not a history row");
        }

        var literal = int.TryParse(
            tokens[2],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var age
        );

        if (
            literal &&
            (age >= history.Capacity)
        ) {
            throw Invalid(detail: $"age must be 0..{(history.Capacity - 1)} on '{tokens[1]}'");
        }

        CompiledProgram? ageProgram = null;

        if (!literal) {
            if (!ExpressionSpelling.TryParse(
                error: out var error,
                program: out var parsed,
                text: tokens[2]
            )) {
                throw Invalid(detail: $"age '{tokens[2]}' on '{tokens[1]}' is neither 0..{(history.Capacity - 1)} nor an expression: {error}");
            }

            ageProgram = CompileExpression(
                context: context,
                expression: parsed,
                kind: CellKind.Int,
                ruleName: ruleName,
                verb: $"'{name}' age"
            );
            RuleDataflow.CollectExpressionFacts(
                into: context.Needs,
                tokens: ageProgram
            );
        }

        return new ResolvedOperand(
            describe: name,
            operand: new HistoryOperand(
                age: age,
                ageProgram: ageProgram,
                ring: history,
                rowOrdinal: ResolveRowOrdinal(
                    context: context,
                    name: tokens[1]
                ),
                valueKind: row.Kind
            )
        );
    }
    private static void ParseOddsTarget(ChannelCall call, OddsQuery query, string name, string ruleName, RuleCompileContext context, out long target, out CompiledProgram? targetProgram) {
        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );

        target = 0L;
        targetProgram = null;

        var needsTarget = OddsQueryHelper.RequiresTarget(query: query);

        if (!needsTarget) {
            if (call.Count != 3) {
                throw Invalid(detail: $"'{name}' takes no target argument for query '{call.Text(index: 0)}'");
            }

            return;
        }
        if (call.Count != 4) {
            throw Invalid(detail: $"'{name}' requires a target expression for query '{call.Text(index: 0)}'");
        }

        var tail = call.Text(index: 3);

        if (long.TryParse(
            s: tail,
            style: NumberStyles.AllowLeadingSign,
            provider: CultureInfo.InvariantCulture,
            result: out target
        )) {
            return;
        }
        if (!ExpressionSpelling.TryParse(
            error: out var error,
            program: out var parsed,
            text: tail
        )) {
            throw Invalid(detail: $"'{name}' target '{tail}' is neither an integer nor an expression: {error}");
        }

        var compiled = CompileExpression(
            context: context,
            expression: parsed,
            kind: CellKind.Int,
            ruleName: ruleName,
            verb: $"'{name}' target"
        );

        RuleDataflow.CollectExpressionFacts(
            into: context.Needs,
            tokens: compiled
        );
        targetProgram = compiled;
    }
    private static ResolvedOperand ResolveOddsOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context) {
        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );

        if (call.Count is not (3 or 4)) {
            throw Invalid(detail: $"'{name}' must spell '{RuleFacts.OddsPrefix}<query>:<generator>:<draws>[:<target>]'");
        }
        if (!OddsQueryHelper.TryParse(text: call.Text(index: 0), query: out var query)) {
            throw Invalid(detail: $"'{name}' names unknown odds query '{call.Text(index: 0)}' (expected count, atLeast, atMost, total, prob, probAtLeast, probAtMost, expected, or expectedInt)");
        }

        var generatorName = call.Text(index: 1);
        GeneratorRow? found = null;

        if (context.Generators is { } generators) {
            for (var i = 0; (i < generators.Count); ++i) {
                if (string.Equals(a: generators[i].Name.Value, b: generatorName, comparisonType: StringComparison.Ordinal)) {
                    found = generators[i];
                    break;
                }
            }
        }
        if (found is null) {
            throw Invalid(detail: $"'{name}' names undeclared generator '{generatorName}'");
        }
        if (!int.TryParse(s: call.Text(index: 2), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var draws)) {
            throw Invalid(detail: $"'{name}' draw count '{call.Text(index: 2)}' must be a non-negative integer");
        }
        if (!StateGeneratorDistribution.TryBuild(generator: found.Generator, drawCount: draws, distribution: out var distribution, error: out var buildError)) {
            throw Invalid(detail: $"'{name}' cannot build generating function for '{generatorName}' ({draws} draws): {buildError}");
        }

        ParseOddsTarget(
            call: call,
            context: context,
            name: name,
            query: query,
            ruleName: ruleName,
            target: out var target,
            targetProgram: out var targetProgram
        );

        return new ResolvedOperand(
            describe: name,
            operand: new OddsOperand(
                distribution: distribution,
                query: query,
                target: target,
                targetProgram: targetProgram
            )
        );
    }
    private static ResolvedOperand ResolveBagOddsOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context) {
        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );

        if (call.Count is not (3 or 4)) {
            throw Invalid(detail: $"'{name}' must spell '{RuleFacts.BagOddsPrefix}<query>:<row>:<draws>[:<target>]'");
        }
        if (!OddsQueryHelper.TryParse(text: call.Text(index: 0), query: out var query)) {
            throw Invalid(detail: $"'{name}' names unknown odds query '{call.Text(index: 0)}' (expected count, atLeast, atMost, total, prob, probAtLeast, probAtMost, expected, or expectedInt)");
        }

        var rowName = call.Text(index: 1);
        var row = (context.FindRow(name: rowName) ?? throw Invalid(detail: $"'{name}' names undeclared state row '{rowName}'"));

        if (row.Kind != CellKind.Int) {
            throw Invalid(detail: $"'{name}' requires an Int state row ('{rowName}' has kind {row.Kind})");
        }
        if (!int.TryParse(s: call.Text(index: 2), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var draws)) {
            throw Invalid(detail: $"'{name}' draw count '{call.Text(index: 2)}' must be a non-negative integer");
        }

        ParseOddsTarget(
            call: call,
            context: context,
            name: name,
            query: query,
            ruleName: ruleName,
            target: out var target,
            targetProgram: out var targetProgram
        );

        return new ResolvedOperand(
            describe: name,
            operand: new BagOddsOperand(
                distribution: context.BagDraw(drawCount: draws, rowOrdinal: ResolveRowOrdinal(context: context, name: rowName)),
                query: query,
                target: target,
                targetProgram: targetProgram,
                valueSpan: (((row.Min is { } least) && (row.Max is { } greatest) && (unchecked(greatest - least) >= 0L)) ? (greatest - least) : null)
            )
        );
    }
    private static ResolvedOperand ResolveFingerprintOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context) {
        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );

        if (call.Count is not (1 or 2)) {
            throw Invalid(detail: $"'{name}' must spell '{RuleFacts.FingerprintPrefix}<row>[:<seed>]'");
        }

        var rowName = call.Text(index: 0);
        var row = (context.FindRow(name: rowName) ?? throw Invalid(detail: $"'{name}' names undeclared state row '{rowName}'"));

        if (row.Kind != CellKind.Int) {
            throw Invalid(detail: $"'{name}' requires an Int state row ('{rowName}' has kind {row.Kind})");
        }

        var seed = 1UL;

        if (call.Count == 2) {
            if (!long.TryParse(s: call.Text(index: 1), style: NumberStyles.AllowLeadingSign, provider: CultureInfo.InvariantCulture, result: out var parsedSeed)) {
                throw Invalid(detail: $"'{name}' seed '{call.Text(index: 1)}' must be an integer literal");
            }

            seed = unchecked((ulong)parsedSeed);
        }

        return new ResolvedOperand(
            describe: name,
            operand: new FingerprintOperand(
                rowOrdinal: ResolveRowOrdinal(context: context, name: rowName),
                seed: seed
            )
        );
    }
    // A live row's cell: the key resolves exactly as a fixed row's would, but no cell can be proven declared at
    // compile — a zone's members come and go — so a literal key is only proven well-formed.
    private static ResolvedOperand ResolveLiveRowCell(LiveRow live, StateChannelRef? key, in OperandSite site, RuleCompileContext context, string describe) {
        var ruleName = site.RuleName;
        var kind = ((live.Table is { } table)
            ? table.Kind
            : (context.FindRowAt(rowOrdinal: live.Family!.Value.FirstOrdinal)?.Kind ?? CellKind.Int)
        );

        live.CollectFacts(into: context.Needs);
        if ((live.Family is not null) && (context.FindRowAt(rowOrdinal: FirstCandidate(row: live)) is { EffectiveDomain: StateDomain.Tally tally } tallyRow)) {
            RequireOneTallyShape(context: context, live: live, ruleName: ruleName, tally: tally, verb: site.Verb);

            var (tallyKey, tallyKeyFrom) = ResolveTallyKey(cell: key, context: context, key: key?.Spelling, row: tallyRow, ruleName: ruleName, site: in site);

            return new ResolvedOperand(
                describe: describe,
                operand: new TallyOperand(capacity: tally.Capacity, key: tallyKey, keyFrom: tallyKeyFrom, rowFrom: live, rowOrdinal: FirstCandidate(row: live))
            );
        }
        if ((live.Family is not null) && (context.FindRowAt(rowOrdinal: FirstCandidate(row: live)) is { EffectiveDomain: StateDomain.Window window } windowRow)) {
            RequireOneWindowShape(context: context, live: live, ruleName: ruleName, verb: site.Verb, window: window);

            var (field, valueKind) = ResolveWindowField(cell: key, key: key?.Spelling, row: windowRow, ruleName: ruleName, site: in site, window: window);

            return new ResolvedOperand(
                describe: describe,
                operand: new WindowOperand(field: field, rowFrom: live, rowKind: windowRow.Kind, rowOrdinal: FirstCandidate(row: live), valueKind: valueKind, window: window)
            );
        }
        if (TryResolveDynamicKey(
            cell: out var dynamicKey,
            context: context,
            reference: key,
            keyFieldLabel: site.KeyFieldLabel,
            ruleName: ruleName,
            verb: site.Verb
        )) {
            return new ResolvedOperand(
                describe: describe,
                operand: new StateCellOperand(
                    key: default,
                    keyFrom: dynamicKey,
                    positional: EverySelectionPositional(context: context, live: live),
                    rowFrom: live,
                    rowOrdinal: -1,
                    valueKind: kind
                )
            );
        }
        // A family of slots' member is read at its one cell, as a slot is.
        if ((key is null) && (live.Family is not null) && (context.FindRowAt(rowOrdinal: FirstCandidate(row: live)) is { IsSlot: true })) {
            return new ResolvedOperand(
                describe: describe,
                operand: new StateCellOperand(
                    key: InternKey(context: context, name: StateRow.SlotKey.Value),
                    keyFrom: null,
                    rowFrom: live,
                    rowOrdinal: -1,
                    valueKind: kind
                )
            );
        }
        if (key is null) {
            throw new RuleException(
                detail: $"'{site.Verb}' names live row '{live.Spelling}' without a '{site.KeyFieldLabel}' — a live row is keyed by its cells, so name the one you mean",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }
        if (!CellName.TryParse(
            candidate: key?.Spelling,
            name: out var parsed,
            reason: out var reason
        )) {
            throw new RuleException(
                detail: $"'{site.Verb}' {site.KeyFieldLabel} '{key}' {reason}",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        return new ResolvedOperand(
            describe: describe,
            operand: new StateCellOperand(
                key: context.Catalog.Keys.Intern(name: parsed),
                keyFrom: null,
                rowFrom: live,
                rowOrdinal: -1,
                valueKind: kind
            )
        );
    }
    // Whether every row a live row can select stores its cells by position (RuleCompileContext.CreateCellRead's
    // test), so an integer key reads the cell at that position in whichever row the index selects.
    private static bool EverySelectionPositional(RuleCompileContext context, LiveRow live) {
        var candidates = new List<CellAccess>();

        live.CollectRows(into: candidates, isSet: false);

        return ((candidates.Count > 0) && candidates.TrueForAll(match: candidate => (context.FindRowAt(rowOrdinal: candidate.RowOrdinal) is { } row) &&
            !row.HostOwned && (row.EffectiveDomain is StateDomain.CellsOf or StateDomain.Ring)));
    }
    // $phase:<row> — the row's own generation, the same value a PhaseGuard checks against it.
    private static ResolvedOperand ResolvePhaseOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, RuleCompileContext context) {
        var tokens = call.Tokens();

        if (
            (key is not null) ||
            (tokens.Length != 2) ||
            (context.FindRow(name: tokens[1])?.HasPhase != true)
        ) {
            throw new RuleException(
                detail: "phase query requires $phase:<row>, without key",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        return new ResolvedOperand(
            describe: name,
            operand: new PhaseOperand(rowOrdinal: ResolveRowOrdinal(
                context: context,
                name: tokens[1]
            ))
        );
    }
    // $reduce:position:<row>[key] — the key's zero-based position among the row's cells in their order: the one
    // reduction that reads a key, so it is the one that takes one. A key the row does not hold reads -1.
    private static ResolvedOperand ResolvePositionOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context, string describe) {
        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.ReduceChannelMalformed,
            ruleName: ruleName
        );

        if ((call.Count != 2) || string.IsNullOrEmpty(value: call.Text(index: 1))) {
            throw Invalid(detail: $"'{name}' does not spell '{RuleFacts.ReducePrefix}position:<row>' with the key whose position it reads");
        }
        if (key is null) {
            throw Invalid(detail: $"'{name}' reads the position of a key — name it with '{keyFieldLabel}'");
        }

        var rowName = call.Text(index: 1);
        var rowOrdinal = -1;

        if (TryResolveLiveRow(
            argument: call.Arguments[1],
            context: context,
            name: rowName,
            row: out var live,
            ruleName: ruleName,
            where: $"'{name}' row"
        )) {
            live!.CollectFacts(into: context.Needs);
        } else {
            _ = ResolveRequiredRow(
                channel: name,
                context: context,
                malformed: RuleRefusal.ReduceChannelMalformed,
                name: rowName,
                requireKeyed: true,
                ruleName: ruleName
            );
            rowOrdinal = ResolveRowOrdinal(
                context: context,
                name: rowName
            );
        }

        CompiledCellRef? keyFrom = null;
        var literal = default(CellKey);

        if (TryResolveDynamicKey(
            cell: out var dynamicKey,
            context: context,
            keyFieldLabel: keyFieldLabel,
            reference: key,
            ruleName: ruleName,
            verb: "reduce"
        )) {
            keyFrom = dynamicKey;
        } else {
            if (!CellName.TryParse(
                candidate: key.Spelling,
                name: out _,
                reason: out var reason
            )) {
                throw Invalid(detail: $"'{name}' {keyFieldLabel} '{key}' {reason}");
            }

            literal = InternKey(
                context: context,
                name: key.Spelling
            );
        }

        return new ResolvedOperand(
            describe: describe,
            operand: new PositionOperand(
                key: literal,
                keyFrom: keyFrom,
                rowFrom: live,
                rowOrdinal: rowOrdinal
            )
        );
    }
    private static ResolvedOperand ResolveReduceOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, string keyFieldLabel, RuleCompileContext context, string describe) {
        if (
            (call.Count >= 1) &&
            TryParseReduceOp(op: out var first, text: call.Text(index: 0)) &&
            (first == StateReduceOp.Position)
        ) {
            return ResolvePositionOperand(
                call: call,
                context: context,
                describe: describe,
                key: key,
                keyFieldLabel: keyFieldLabel,
                name: name,
                ruleName: ruleName
            );
        }

        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        var op = StateReduceOp.None;

        if (
            (call.Count < 2) ||
            !TryParseReduceOp(
            op: out op,
            text: call.Text(index: 0)
        ) ||
            string.IsNullOrEmpty(value: call.Text(index: 1))
        ) {
            throw new RuleException(
                detail: $"'{name}' does not spell '{RuleFacts.ReducePrefix}<max|min|sum|count|arrangementRank|position>:<row>'",
                refusal: RuleRefusal.ReduceChannelMalformed,
                ruleName: ruleName
            );
        }

        var parts = call.Texts(start: 1);
        var rowName = parts[0];
        string? filterRowName = null;
        (decimal Lower, decimal Upper)? bounds = null;

        for (var index = 1; (index < parts.Length);) {
            if (
                (parts[index] == "where") &&
                (filterRowName is null) &&
                ((index + 1) < parts.Length) &&
                (parts[(index + 1)].Length > 0)
            ) {
                filterRowName = parts[(index + 1)];
                index += 2;
            } else if (
                (parts[index] == "between") &&
                (bounds is null) &&
                ((index + 2) < parts.Length) &&
                decimal.TryParse(
                parts[(index + 1)],
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var lower
            ) &&
                decimal.TryParse(
                parts[(index + 2)],
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var upper
            ) &&
                (lower <= upper)
            ) {
                bounds = (lower, upper);
                index += 3;
            } else {
                throw new RuleException(
                    detail: $"'{name}' takes optional ':where:<filterRow>' and ':between:<lower>:<upper>' filters once each, with lower <= upper",
                    refusal: RuleRefusal.ReduceChannelMalformed,
                    ruleName: ruleName
                );
            }
        }

        // A live row selected out of a zone table is an ordered keyed zone by construction, in the table's one kind.
        var domainOrdinal = -1;
        var keyed = true;
        var ordered = true;
        var rowKind = CellKind.Int;
        var rowOrdinal = -1;
        LiveRow? live = null;

        if (
            (op == StateReduceOp.Count) &&
            (filterRowName is null) &&
            (bounds is null) &&
            CellName.TryParse(candidate: rowName, name: out var poolName, reason: out _) &&
            context.Catalog.TryGetPool(name: poolName, pool: out var pool) &&
            (pool is not null)
        ) {
            rowOrdinal = pool.DomainRowOrdinal;
        } else if (!TryResolveLiveRow(
            argument: call.Arguments[1],
            context: context,
            name: rowName,
            row: out live,
            ruleName: ruleName,
            where: $"'{name}' row"
        )) {
            var reduceRow = ResolveNumericRow(
                channel: name,
                context: context,
                malformed: RuleRefusal.ReduceChannelMalformed,
                name: rowName,
                requireKeyed: false,
                ruleName: ruleName
            );

            keyed = reduceRow.IsKeyed;
            ordered = (reduceRow.EffectiveDomain is StateDomain.KeysOf { Ordered: true });
            rowKind = reduceRow.Kind;
            rowOrdinal = ResolveRowOrdinal(
                context: context,
                name: rowName
            );
            if (reduceRow.EffectiveDomain is StateDomain.KeysOf domain) {
                domainOrdinal = ResolveRowOrdinal(
                    context: context,
                    name: domain.Row.Value
                );
            }
        } else {
            live!.CollectFacts(into: context.Needs);
            if (live.Table is { } table) {
                domainOrdinal = ResolveRowOrdinal(
                    context: context,
                    name: table.TokenDomain
                );
                rowKind = table.Kind;
            } else {
                rowKind = (context.FindRowAt(rowOrdinal: live.Family!.Value.FirstOrdinal)?.Kind ?? CellKind.Int);
            }
        }

        if (
            (op == StateReduceOp.ArrangementRank) &&
            (!ordered || (filterRowName is not null) || (bounds is not null))
        ) {
            throw new RuleException(
                detail: $"'{name}' ranks an ordered zone's arrangement and takes no filters",
                refusal: RuleRefusal.ReduceChannelMalformed,
                ruleName: ruleName
            );
        }

        var filterOrdinal = -1;

        if (filterRowName is not null) {
            _ = ResolveNumericRow(
                channel: name,
                context: context,
                malformed: RuleRefusal.ReduceChannelMalformed,
                name: filterRowName,
                requireKeyed: true,
                ruleName: ruleName
            );
            if (!keyed) {
                throw new RuleException(
                    detail: $"'{name}' applies a keyed filter to non-keyed row '{rowName}'",
                    refusal: RuleRefusal.ReduceChannelMalformed,
                    ruleName: ruleName
                );
            }

            filterOrdinal = ResolveRowOrdinal(
                context: context,
                name: filterRowName
            );
        }

        return new ResolvedOperand(
            describe: describe,
            operand: new ReductionOperand(
                domainOrdinal: domainOrdinal,
                filterOrdinal: filterOrdinal,
                range: ((bounds is { } range)
                ? (LiteralToRaw(
                        kind: rowKind,
                        literal: range.Lower,
                        ruleName: ruleName,
                        verb: "reduce"
                    ), LiteralToRaw(
                        kind: rowKind,
                        literal: range.Upper,
                        ruleName: ruleName,
                        verb: "reduce"
                    ))
                : null),
                reduce: op,
                rowFrom: live,
                rowOrdinal: rowOrdinal,
                valueKind: ((op is StateReduceOp.Count or StateReduceOp.ArrangementRank)
                ? CellKind.Int
                : rowKind)
            )
        );
    }
    // $symmetry:<function>[:<argument>]:<row> — the row is the last token, the function the first, and whatever
    // sits between is the argument the function takes.
    private static ResolvedOperand ResolveSymmetryOperand(ChannelCall call, string name, StateChannelRef? key, in OperandSite site, RuleCompileContext context, string describe) {
        static RuleException Malformed(string ruleName, string name, string detail) => new(
            detail: $"'{name}' {detail} — a symmetry channel spells '{RuleFacts.SymmetryPrefix}<ring|antipode|canonicalRay|cycle:<steps>|reflect:<node|cell:<row>[.<key>]>|orthogonal:<node|cell:<row>[.<key>]>|innerProduct:<node|cell:<row>[.<key>]>|projectionX|projectionY>:<row>'",
            refusal: RuleRefusal.SymmetryChannelMalformed,
            ruleName: ruleName
        );

        var ruleName = site.RuleName;
        var tokens = call.Texts();

        if (tokens.Length < 2) {
            throw Malformed(
                detail: "names no source row",
                name: name,
                ruleName: ruleName
            );
        }

        var rowName = tokens[^1];
        var function = (tokens[0] switch {
            "ring" => SymmetryFunction.Ring,
            "antipode" => SymmetryFunction.Antipode,
            "canonicalRay" => SymmetryFunction.CanonicalRay,
            "cycle" => SymmetryFunction.Cycle,
            "reflect" => SymmetryFunction.Reflect,
            "orthogonal" => SymmetryFunction.Orthogonal,
            "innerProduct" => SymmetryFunction.InnerProduct,
            "projectionX" => SymmetryFunction.ProjectionX,
            "projectionY" => SymmetryFunction.ProjectionY,
            _ => throw Malformed(
            detail: $"names no symmetry function '{tokens[0]}'",
            name: name,
            ruleName: ruleName
        ),
        });
        var argument = string.Join(
            separator: ':',
            values: tokens[1..^1]
        );
        var takesArgument = (function is SymmetryFunction.Cycle or SymmetryFunction.Reflect or SymmetryFunction.Orthogonal or SymmetryFunction.InnerProduct);

        if (takesArgument == (argument.Length == 0)) {
            throw Malformed(
                detail: (takesArgument
                ? $"'{tokens[0]}' needs an argument"
                : $"'{tokens[0]}' takes no argument"),
                name: name,
                ruleName: ruleName
            );
        }

        var cellSite = site with { AllowText = false };
        var source = ResolveCell(rowName, key, in cellSite);

        if (source.Operand is not StateCellOperand { RowFrom: null } sourceCell) {
            throw Malformed(
                detail: $"names '{rowName}', which is not a fixed state row — the source of a symmetry read is a declared row's cell",
                name: name,
                ruleName: ruleName
            );
        }

        var literal = 0L;
        CompiledCellRef? other = null;

        if (takesArgument) {
            if (function == SymmetryFunction.Cycle) {
                if (!long.TryParse(
                    s: argument,
                    style: NumberStyles.AllowLeadingSign,
                    provider: CultureInfo.InvariantCulture,
                    result: out literal
                )) {
                    throw Malformed(
                        detail: $"'cycle' needs a whole number of ring steps, not '{argument}'",
                        name: name,
                        ruleName: ruleName
                    );
                }
            } else if (argument.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "cell:"
            )) {
                var reference = argument["cell:".Length..];
                var resolved = ResolveCell(reference, null, in cellSite);

                if (resolved.Operand is not StateCellOperand { KeyFrom: null } otherCell) {
                    throw Malformed(
                        detail: $"argument '{argument}' does not name a declared row's cell by a literal key",
                        name: name,
                        ruleName: ruleName
                    );
                }

                other = new CompiledCellRef(
                    Key: otherCell.Key,
                    RowOrdinal: otherCell.RowOrdinal
                );
            } else if (
                !long.TryParse(
                s: argument,
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out literal
            ) ||
                (literal >= SymmetryLattice.NodeCount)
            ) {
                throw Malformed(
                    detail: $"argument '{argument}' is neither a node 0..{(SymmetryLattice.NodeCount - 1)} nor 'cell:<row>[.<key>]'",
                    name: name,
                    ruleName: ruleName
                );
            }
        }

        return new ResolvedOperand(
            describe: describe,
            operand: new SymmetryOperand(
                key: sourceCell.Key,
                keyFrom: sourceCell.KeyFrom,
                rowOrdinal: sourceCell.RowOrdinal,
                symmetry: function,
                symmetryArgument: literal,
                symmetryOtherCell: other,
                valueKind: ((function is SymmetryFunction.ProjectionX or SymmetryFunction.ProjectionY)
                ? CellKind.Fixed
                : CellKind.Int)
            )
        );

        ResolvedOperand ResolveCell(string reference, StateChannelRef? explicitKey, in OperandSite cellSite) {
            if (explicitKey is null && context.FindRow(reference) is null &&
                ExpressionSpelling.TryParse(reference, out var parsed, out _) &&
                parsed.Instructions is [{ Payload: InstructionPayload.State address }]) {
                return ResolveRead(address.Name, address.Key, in cellSite, context);
            }
            return ResolveRead(StateChannelRef.Parse(reference), explicitKey, in cellSite, context);
        }
    }
    // $table:<name>:<key> for a single-value table, $table:<name>:<column>:<key> for a column table.
    private static ResolvedOperand ResolveTableOperand(string name, StateChannelRef? key, string ruleName, RuleCompileContext context, string keyFieldLabel) {
        RefuseKeyOnReservedChannel(
            key: key,
            keyFieldLabel: keyFieldLabel,
            name: name,
            ruleName: ruleName
        );

        if (name.Length <= RuleFacts.TablePrefix.Length) {
            throw new RuleException(
                detail: $"'{name}' does not spell '{RuleFacts.TablePrefix}<table>:<key>' or '{RuleFacts.TablePrefix}<table>:<column>:<key>'",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        var rest = name[RuleFacts.TablePrefix.Length..];
        var firstColon = rest.IndexOf(value: ':');

        if (
            (firstColon <= 0) ||
            (firstColon == (rest.Length - 1))
        ) {
            throw new RuleException(
                detail: $"'{name}' does not spell '{RuleFacts.TablePrefix}<table>:<key>' or '{RuleFacts.TablePrefix}<table>:<column>:<key>'",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        string[] tokens = [rest[..firstColon], rest[(firstColon + 1)..]];

        if (!context.TryTable(
            error: out var error,
            name: tokens[0],
            ordinal: out var ordinal,
            table: out var table
        )) {
            throw new RuleException(
                detail: ((ordinal < 0)
                ? $"'{name}' names table '{tokens[0]}', which the document's tables do not declare{TableSuggestion(context: context, name: tokens[0])}"
                : $"'{name}': table '{tokens[0]}' cannot load — {error}"),
                refusal: RuleRefusal.StateRowUnknown,
                ruleName: ruleName
            );
        }

        var column = 0;
        var spelledKey = tokens[1];

        if (table!.ColumnNames.Count > 0) {
            var columnColon = spelledKey.IndexOf(value: ':');
            var columnName = ((columnColon < 0)
                ? spelledKey
                : spelledKey[..columnColon]
            );

            column = table.Column(name: columnName);
            if (
                (column < 0) ||
                (columnColon < 0) ||
                (columnColon == (spelledKey.Length - 1))
            ) {
                throw new RuleException(
                    detail: $"'{name}': table '{tokens[0]}' has columns [{string.Join(
                        separator: ", ",
                        values: table.ColumnNames
                    )}] and is read as '{RuleFacts.TablePrefix}{tokens[0]}:<column>:<key>'",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            spelledKey = spelledKey[(columnColon + 1)..];
        }

        CompiledCellRef? keyFrom = null;
        var literal = 0L;

        if (TryResolveDynamicKey(
            cell: out var dynamicKey,
            context: context,
            reference: StateChannelRef.Parse(spelling: spelledKey),
            keyFieldLabel: "key",
            ruleName: ruleName,
            verb: name
        )) {
            keyFrom = dynamicKey;
        } else if (!long.TryParse(
            s: spelledKey,
            style: NumberStyles.AllowLeadingSign,
            provider: CultureInfo.InvariantCulture,
            result: out literal
        )) {
            throw new RuleException(
                detail: $"'{name}' key '{spelledKey}' is not an integer, a '{RuleFacts.CellKeyPrefix}<row>:<key>' indirection, a '{RuleFacts.LocalPrefix}<name>' binding, an '{RuleFacts.ExpressionKeyPrefix}' expression, or a bound key token",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        } else if (!table.TryLookup(
            column: column,
            key: literal,
            raw: out _
        )) {
            throw new RuleException(
                detail: $"'{name}' names key {literal}, which table '{tokens[0]}' does not carry",
                refusal: RuleRefusal.StateCellUndeclared,
                ruleName: ruleName
            );
        }

        return new ResolvedOperand(
            describe: name,
            operand: new TableOperand(
                column: column,
                key: literal,
                keyFrom: keyFrom,
                name: tokens[0],
                table: table,
                valueKind: table.Kind
            )
        );
    }
}
