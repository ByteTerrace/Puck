using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    // The literal a state value spells.
    private static ExpressionNode ResolveStateLiteral(ExpressionNode expr, DocumentScope scope) =>
        ((expr is LiteralExpressionNode) ? expr : ResolvedStateLiteral(expr: expr, value: DocumentLowering.LowerValue(expr: expr, scope: scope)));
    private static ExpressionNode ResolvedStateLiteral(ExpressionNode expr, JsonNode? value) {
        object? resolved = ((value is not JsonValue scalar) ? null
            : (scalar.TryGetValue<bool>(value: out var flag) ? flag
            : (scalar.TryGetValue<string>(value: out var text) ? text
            : (DocumentNumbers.TryInteger(node: value, number: out var integer) ? integer
            : (DocumentNumbers.TryExact(node: value, number: out var exact) ? exact
            : (scalar.TryGetValue<double>(value: out var real) ? real : null))))));

        return ((resolved is null)
            ? expr
            : new LiteralExpressionNode(
                Column: expr.Column,
                Length: expr.Length,
                Line: expr.Line,
                Offset: expr.Offset,
                Value: resolved
            )
        );
    }
    private static JsonNode LowerStateScalarValue(ExpressionNode expr, string kind, string context, DocumentScope scope) {
        if (expr is LiteralExpressionNode { Unit: null } literal) {
            return LowerStateScalarLiteral(context: context, expr: literal, kind: kind, scope: scope);
        }

        return LowerResolvedStateScalar(
            context: context,
            expr: expr,
            kind: kind,
            scope: scope,
            value: KindedValue(expr: expr, kind: kind, scope: scope)
        );
    }
    // A cell of a numeric kind is a place of that kind: `slot n: Int = 7 / 2` holds 3, as a rule writing it would.
    // `lowered` is the value the expression already lowered to, when the caller holds it (DocumentLowering.LowerInKind).
    private static JsonNode? KindedValue(ExpressionNode expr, string kind, DocumentScope scope, JsonNode? lowered = null) => kind switch {
        "Int" => DocumentLowering.LowerNodeInKind(expr: expr, kind: Puck.State.CellKind.Int, lowered: lowered, scope: scope),
        "Fixed" => DocumentLowering.LowerNodeInKind(expr: expr, kind: Puck.State.CellKind.Fixed, lowered: lowered, scope: scope),
        _ => (lowered ?? DocumentLowering.LowerValue(expr: expr, scope: scope)),
    };
    private static JsonNode LowerResolvedStateScalar(ExpressionNode expr, string kind, string context, DocumentScope scope, JsonNode? value) {
        if ((kind == "Int") && (ResolvedValueKind(expr: expr, value: value) == "Fixed")) {
            return LowerStateIntValue(context: context, expr: expr, scope: scope);
        }

        return LowerStateScalarLiteral(expr: ResolvedStateLiteral(expr: expr, value: value), kind: kind, context: context, scope: scope);
    }
    private static JsonNode LowerStateScalarLiteral(ExpressionNode expr, string kind, string context, DocumentScope scope) =>
        kind switch {
            "Bool" => LowerStateBoolValue(context: context, expr: expr, scope: scope),
            "Text" => LowerStateTextValue(context: context, expr: expr, scope: scope),
            "Fixed" => LowerStateFixedValue(context: context, expr: expr, scope: scope),
            _ => LowerStateIntValue(context: context, expr: expr, scope: scope),
        };
    private static JsonNode LowerStateIntValue(ExpressionNode expr, string context, DocumentScope scope) {
        if ((expr is LiteralExpressionNode { Unit: null, RawText: null, Value: decimal exact }) &&
            (exact == decimal.Truncate(d: exact)) && (exact >= long.MinValue) && (exact <= long.MaxValue)) {
            return JsonValue.Create(((long)exact))!;
        }
        if (expr is LiteralExpressionNode { Unit: null, Value: long l }) {
            return JsonValue.Create(value: l)!;
        }
        if (
            (expr is LiteralExpressionNode { Unit: null, Value: ulong ul }) &&
            (ul <= long.MaxValue)
        ) {
            return JsonValue.Create(value: ((long)ul))!;
        }

        return RefuseStateDefault(
            context: $"{context} of an Int row",
            example: "'initial: 3'",
            expr: expr,
            fallback: JsonValue.Create(value: 0L)!,
            fix: "Write a whole number, or use toInt(value) to convert a Fixed value explicitly",
            scope: scope,
            takes: DocumentValueKind.WholeNumber.Words()
        );
    }
    // Refuses a default its row's kind cannot hold, and returns the value the document carries in its place.
    private static JsonNode RefuseStateDefault(ExpressionNode expr, string context, string takes, string example, string fix, JsonNode fallback, DocumentScope scope) {
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.StateDeclarationInvalidDefault,
            message: DiagnosticText.Compose(
                example: example,
                fix: fix,
                problem: $"{context} takes {takes}, and {ExpressionDescription.Of(expression: expr)} is written"
            ),
            span: expr.Span
        );

        return fallback;
    }
    private static JsonNode LowerStateBoolValue(ExpressionNode expr, string context, DocumentScope scope) {
        if (expr is LiteralExpressionNode { Unit: null, Value: bool b }) {
            return JsonValue.Create(value: b)!;
        }

        return RefuseStateDefault(
            context: $"{context} of a Bool row",
            example: "'initial: false'",
            expr: expr,
            fallback: JsonValue.Create(value: false)!,
            fix: "Write true or false, or a 'let' constant that holds one. A default is read when the document compiles, so it cannot depend on state that exists only at run time",
            scope: scope,
            takes: DocumentValueKind.Boolean.Words()
        );
    }
    private static JsonNode LowerStateTextValue(ExpressionNode expr, string context, DocumentScope scope) {
        if (expr is LiteralExpressionNode { Unit: null, Value: string s }) {
            return JsonValue.Create(value: s)!;
        }

        return RefuseStateDefault(
            context: $"{context} of a Text row",
            example: "'initial: \"ready\"'",
            expr: expr,
            fallback: JsonValue.Create(value: "")!,
            fix: "Write a quoted string, or a 'let' constant that holds one",
            scope: scope,
            takes: DocumentValueKind.Text.Words()
        );
    }
    private static JsonNode LowerStateFixedValue(ExpressionNode expr, string context, DocumentScope scope) {
        if (TryFormatFixedLiteral(
            expr: expr,
            text: out var text
        )) {
            return JsonValue.Create(value: text)!;
        }

        return RefuseStateDefault(
            context: $"{context} of a Fixed row",
            example: "'initial: 0.5'",
            expr: expr,
            fallback: JsonValue.Create(value: "0")!,
            fix: "Write a decimal literal, or a 'let' constant that holds one",
            scope: scope,
            takes: "a decimal number"
        );
    }
    private static bool TryFormatFixedLiteral(ExpressionNode expr, out string text) {
        text = "";

        if (expr is not LiteralExpressionNode { Unit: null, Value: var raw } literal) {
            return false;
        }

        var decimalText = (raw switch {
            long l => l.ToString(provider: CultureInfo.InvariantCulture),
            ulong ul => ul.ToString(provider: CultureInfo.InvariantCulture),
            decimal exact => exact.ToString(provider: CultureInfo.InvariantCulture),
            double d => (literal.RawText ?? d.ToString(format: "R", provider: CultureInfo.InvariantCulture)),
            _ => null,
        });

        if (
            (decimalText is null) ||
            !FixedQ4816.TryParse(
            provider: CultureInfo.InvariantCulture,
            result: out var parsed,
            s: decimalText
        )
        ) {
            return false;
        }

        text = parsed.ToString();

        return true;
    }
    // A decimal `perSecond` rate reduces to an exact fraction from the author's own digits, never from a double's
    // raw bits: a directly authored literal carries its exact source text on RawText (set by the lexer before it
    // ever rounds that text into a double). Only a value with none — an identifier or expression the lowering
    // pipeline already folded through `double` arithmetic before this reduction ever sees it — falls back to that
    // double's own shortest round-trip text, since no more precise source exists once the value has actually been
    // computed in `double`.
    private static bool TryReduceRate(ExpressionNode expr, out long numerator, out long denominator) {
        numerator = 0L;
        denominator = 1L;

        if (expr is not LiteralExpressionNode { Unit: null, Value: var raw } literal) {
            return false;
        }

        switch (raw) {
            case long l:
                numerator = l;
                denominator = 1L;

                return true;
            case ulong ul when (ul <= long.MaxValue):
                numerator = ((long)ul);
                denominator = 1L;

                return true;
            case double d:
                return TryReduceDecimalRate(
                    denominator: out denominator,
                    numerator: out numerator,
                    text: (literal.RawText ?? d.ToString(format: "R", provider: CultureInfo.InvariantCulture))
                );
            case decimal exact:
                return TryReduceDecimalRate(
                    denominator: out denominator,
                    numerator: out numerator,
                    text: (literal.RawText ?? exact.ToString(provider: CultureInfo.InvariantCulture))
                );
            default:
                return false;
        }
    }
    // Parses `text` (a sign, digits, an optional '.', and an optional exponent — exactly what the lexer or
    // decimal.ToString can produce) into an exact unscaled BigInteger and a base-10 scale with no intermediate
    // double or decimal, so a rate with more significant digits than either type holds still reduces from the
    // author's own digits instead of silently rounding.
    private static bool TryParseExactDecimalText(string text, out BigInteger unscaled, out int scale) {
        unscaled = BigInteger.Zero;
        scale = 0;

        var mantissa = text;
        var negative = false;

        if ((mantissa.Length > 0) && (mantissa[0] is '+' or '-')) {
            negative = (mantissa[0] == '-');
            mantissa = mantissa[1..];
        }

        var exponent = 0;
        var exponentIndex = mantissa.IndexOfAny(anyOf: ['e', 'E']);

        if (exponentIndex >= 0) {
            if (!int.TryParse(
                provider: CultureInfo.InvariantCulture,
                result: out exponent,
                s: mantissa[(exponentIndex + 1)..],
                style: NumberStyles.AllowLeadingSign
            )) {
                return false;
            }

            mantissa = mantissa[..exponentIndex];
        }

        var pointIndex = mantissa.IndexOf(value: '.');
        var digits = ((pointIndex < 0) ? mantissa : (mantissa[..pointIndex] + mantissa[(pointIndex + 1)..]));
        var fractionLength = ((pointIndex < 0) ? 0 : ((mantissa.Length - pointIndex) - 1));

        if (digits.Length == 0) {
            return false;
        }
        foreach (var c in digits) {
            if (!char.IsAsciiDigit(c: c)) {
                return false;
            }
        }

        unscaled = BigInteger.Parse(
            provider: CultureInfo.InvariantCulture,
            value: digits
        );
        scale = (fractionLength - exponent);

        if (scale < 0) {
            unscaled *= BigInteger.Pow(
                exponent: -scale,
                value: 10
            );
            scale = 0;
        }
        if (negative) {
            unscaled = -unscaled;
        }

        return true;
    }
    private static bool TryReduceDecimalRate(string text, out long numerator, out long denominator) {
        numerator = 0L;
        denominator = 1L;

        if (!TryParseExactDecimalText(
            scale: out var scale,
            text: text,
            unscaled: out var unscaled
        )) {
            return false;
        }

        var reduced = new Rational(Numerator: unscaled, Denominator: BigInteger.Pow(exponent: scale, value: 10));

        if (
            (reduced.Numerator < long.MinValue) ||
            (reduced.Numerator > long.MaxValue) ||
            (reduced.Denominator > long.MaxValue)
        ) {
            return false;
        }

        numerator = ((long)reduced.Numerator);
        denominator = ((long)reduced.Denominator);

        return true;
    }
}
