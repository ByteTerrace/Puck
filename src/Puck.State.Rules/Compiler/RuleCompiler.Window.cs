namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static (WindowReadField Field, CellKind ValueKind) ResolveWindowField(
        StateDomain.Window window,
        StateRowDeclaration row,
        StateChannelRef? cell,
        string? key,
        string ruleName,
        in OperandSite site
    ) {
        if ((cell is not null) && IsDynamicKeySpelling(reference: cell)) {
            throw new RuleException(
                detail: $"'{site.Verb}' {site.KeyFieldLabel} '{cell}' on window '{row.Name.Value}' addresses a dynamic key — a window's fields are static names ('.count', '.value', '.sum', '.min', '.max', '.mean')",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }
        if (!StateWindow.TryResolveField(
            field: out var field,
            key: key,
            reason: out var reason,
            rowKind: row.Kind,
            valueKind: out var valueKind,
            window: window
        )) {
            throw new RuleException(
                detail: $"'{site.Verb}' on window '{row.Name.Value}': {reason}",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        return (field, valueKind);
    }
    private static bool IsDynamicKeySpelling(StateChannelRef reference) =>
        reference.Spelling.StartsWith(comparisonType: StringComparison.Ordinal, value: StateRow.ReservedNamePrefix);

    // A window takes push via pushState and reset via `row = 0`; direct cell writes are refused by name.
    private static IRuleEffect ResolveWindowWrite(
        StateChannelRef rowName,
        StateDomain.Window window,
        LiveRow? liveRow,
        StateChannelRef? key,
        StateWriteKind write,
        decimal? value,
        StateChannelRef? fromState,
        string? text,
        ExpressionProgram? expression,
        string? vector,
        decimal? valueSeconds,
        string ruleName,
        RuleCompileContext context,
        string verb
    ) {
        RuleException Refuse(string detail) => new(detail: detail, refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);

        if ((text is not null) || (vector is not null) || (valueSeconds is not null)) {
            throw Refuse(detail: $"'{verb}' writes window '{rowName}' with a text, vector or duration source — push numeric values with 'push {rowName} = value' or empty it with '{rowName} = 0'");
        }

        var rowOrdinal = ((liveRow is { } selection) ? FirstCandidate(row: selection) : ResolveRowOrdinal(context: context, name: rowName.Spelling));

        if (liveRow is { } members) {
            RequireOneWindowShape(context: context, live: members, ruleName: ruleName, verb: verb, window: window);
        }
        if ((write == StateWriteKind.Set) && (key is null) && (value == 0m) && (expression is null) && (fromState is null)) {
            return new WindowResetEffect(describe: $"{verb} {rowName} = 0 (empties the window)", rowFrom: liveRow, rowOrdinal: rowOrdinal);
        }

        throw Refuse(detail: $"'{verb}' writes window '{rowName}' directly — push values with 'push {rowName} = value' and empty it with '{rowName} = 0'");
    }
    private static IRuleEffect ResolveWindowPush(
        ActionEffect.PushState push,
        StateRowDeclaration row,
        StateDomain.Window window,
        LiveRow? liveRow,
        string ruleName,
        RuleCompileContext context
    ) {
        var rowOrdinal = ((liveRow is { } selection) ? FirstCandidate(row: selection) : ResolveRowOrdinal(context: context, name: push.State.Spelling));

        if (liveRow is { } members) {
            RequireOneWindowShape(context: context, live: members, ruleName: ruleName, verb: "pushState", window: window);
        }

        var source = ResolveNumericSource(
            context: context,
            expression: push.Expression,
            fromKey: push.FromKey,
            fromState: push.FromState,
            rowKind: row.Kind,
            ruleName: ruleName,
            value: push.Value,
            verb: "pushState",
            allowed: "numeric 'value', 'expression' or 'fromState'"
        );

        return new WindowPushEffect(
            describe: $"pushState {push.State}",
            rowFrom: liveRow,
            rowKind: row.Kind,
            rowOrdinal: rowOrdinal,
            source: source,
            window: window
        );
    }
    private static CompiledValueSource ResolveNumericSource(
        decimal? value,
        ExpressionProgram? expression,
        StateChannelRef? fromState,
        StateChannelRef? fromKey,
        CellKind rowKind,
        string ruleName,
        RuleCompileContext context,
        string verb,
        string allowed
    ) {
        if (
            ((((value is not null) ? 1 : 0) + ((expression is not null) ? 1 : 0)) + ((fromState is not null) ? 1 : 0)) != 1 ||
            ((fromKey is not null) && (fromState is null))
        ) {
            throw new RuleException(
                detail: $"'{verb}' must name exactly one {allowed}",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }
        if (value is { } literal) {
            return CompiledValueSource.Constant(rawValue: LiteralToRaw(kind: rowKind, literal: literal, ruleName: ruleName, verb: verb));
        }
        if (expression is not null) {
            return CompiledValueSource.FromExpression(
                expression: CompileExpression(context: context, expression: expression, kind: rowKind, ruleName: ruleName, verb: verb),
                kind: rowKind
            );
        }

        var operand = ResolveOperand(
            cell: fromKey,
            context: context,
            operand: fromState!,
            site: new OperandSite(AllowText: false, FieldLabel: "fromState", KeyFieldLabel: "fromKey", RuleName: ruleName, Verb: verb)
        );

        return ConvertOperand(operand.Operand, rowKind, ruleName, verb, context);
    }
    private static void RequireOneWindowShape(LiveRow live, StateDomain.Window window, string ruleName, string verb, RuleCompileContext context) {
        var rows = new List<CellAccess>();

        live.CollectRows(into: rows, isSet: false);
        foreach (var row in rows) {
            if (
                (context.FindRowAt(rowOrdinal: row.RowOrdinal)?.EffectiveDomain is not StateDomain.Window member) ||
                (member != window)
            ) {
                throw new RuleException(
                    detail: $"'{verb}' selects '{live.Spelling}' live, whose members do not all share one window shape",
                    refusal: RuleRefusal.EffectKindInadmissible,
                    ruleName: ruleName
                );
            }
        }
    }
}
