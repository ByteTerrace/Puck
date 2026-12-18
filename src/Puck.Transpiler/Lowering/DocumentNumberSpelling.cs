using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Maths;
using Puck.State;

namespace Puck.Transpiler.Lowering;

/// <summary>Exact arithmetic and the one spelling of a lowered number; reading and comparing a number is
/// <see cref="Puck.Assets.Documents.DocumentNumbers"/>.</summary>
public static class DocumentNumberSpelling {
    /// <summary>Computes an arithmetic operation on two exact numbers when a decimal holds the
    /// result exactly.</summary>
    /// <param name="operation">One of <see cref="ExpressionOp.Add"/>, <see cref="ExpressionOp.Subtract"/>,
    /// <see cref="ExpressionOp.Multiply"/>, <see cref="ExpressionOp.Divide"/> and <see cref="ExpressionOp.Remainder"/>.</param>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="result">The result.</param>
    /// <returns><see langword="false"/> when the result overflows a decimal or a decimal would round it: a product
    /// too small for its scale, and a quotient with no finite decimal (<c>1 / 3</c>) or more significant digits than
    /// a decimal carries. Decimal arithmetic rounds without saying so, and a rounded result is not an exact one. A
    /// zero divisor has no quotient and returns <see langword="false"/> too.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="operation"/> is not a sum, a difference, a
    /// product, quotient or remainder.</exception>
    public static bool TryExactArithmetic(ExpressionOp operation, decimal left, decimal right, out decimal result) {
        if ((operation is ExpressionOp.Divide or ExpressionOp.Remainder) && (right == 0m)) {
            result = 0m;

            return false;
        }

        // At the operands' greater scale, the remainder's coefficient fits: its magnitude is bounded by both
        // operands, including the one already stored at that scale.
        if (operation == ExpressionOp.Remainder) {
            result = (left % right);
            return true;
        }

        try {
            result = (operation switch {
                ExpressionOp.Add => (left + right),
                ExpressionOp.Subtract => (left - right),
                ExpressionOp.Multiply => (left * right),
                ExpressionOp.Divide => (left / right),
                _ => throw new ArgumentOutOfRangeException(
                    actualValue: operation,
                    message: "Expected an arithmetic operator.",
                    paramName: nameof(operation)
                ),
            });
        } catch (OverflowException) {
            result = 0m;

            return false;
        }

        var first = Rational.FromDecimal(value: left);
        var second = Rational.FromDecimal(value: right);
        var expected = (operation switch {
            ExpressionOp.Add => (first + second),
            ExpressionOp.Subtract => (first - second),
            ExpressionOp.Multiply => (first * second),
            _ => (first / second),
        });

        return (Rational.FromDecimal(value: result) == expected);
    }
    /// <summary>Returns the value an exact number evaluates to: an integer when it is one a signed 64-bit value holds,
    /// and otherwise the decimal with no trailing zeros, so one value has one spelling.</summary>
    /// <param name="number">The number.</param>
    /// <returns>The value.</returns>
    public static DocumentPrimitive ExactNode(decimal number) {
        if (
            (number >= long.MinValue) &&
            (number <= long.MaxValue) &&
            (decimal.Truncate(d: number) == number)
        ) {
            return DocumentPrimitive.Create(value: ((long)number));
        }

        // Dividing by one written to the full scale drops the trailing zeros and keeps the value.
        return DocumentPrimitive.Create(value: (number / 1.0000000000000000000000000000m));
    }
    /// <summary>Returns the node a lowered number is written as, so one value has one spelling in a document however
    /// it was reached. A computed double writes its shortest round-trip digits, as a literal of those digits does,
    /// except at the small and large magnitudes where it would take an exponent; there it is written as the decimal
    /// those digits spell (<c>1 / 3 / 100000</c> writes a plain decimal, as a literal of its digits does).</summary>
    /// <param name="node">The lowered node: a written document's, or an evaluated scalar's
    /// (<see cref="DocumentPrimitive.Json"/>), which it reads and never changes.</param>
    /// <returns>A number node holding the same digits without an exponent, or <paramref name="node"/> itself when it
    /// holds no computed double or already writes without an exponent.</returns>
    /// <remarks>Only the written spelling changes; the value read back from it is the same double. A value parsed from
    /// JSON is authored data and keeps its text.</remarks>
    public static JsonNode? Canonical(JsonNode? node) {
        if ((node is not JsonValue value) || value.TryGetValue<System.Text.Json.JsonElement>(value: out _) ||
            !value.TryGetValue<double>(value: out var real) || !double.IsFinite(d: real)) {
            return node;
        }
        var shortest = real.ToString(
            format: "R",
            provider: CultureInfo.InvariantCulture
        );

        var exponentAt = shortest.IndexOf(value: 'E');

        if (exponentAt < 0) {
            return node;
        }
        if (DecimalValues.TryParseEvery(number: out var spelled, text: shortest)) {
            return JsonValue.Create(value: spelled);
        }

        var negative = (shortest[0] == '-');
        var mantissa = shortest[(negative ? 1 : 0)..exponentAt];
        var point = mantissa.IndexOf(value: '.');
        var digits = mantissa.Replace(comparisonType: StringComparison.Ordinal, newValue: "", oldValue: ".");
        var position = (((point < 0) ? mantissa.Length : point) + int.Parse(s: shortest.AsSpan(start: (exponentAt + 1)), provider: CultureInfo.InvariantCulture));
        var plain = ((position <= 0)
            ? (("0." + new string(c: '0', count: -position)) + digits)
            : ((position >= digits.Length) ? digits.PadRight(paddingChar: '0', totalWidth: position) : digits.Insert(startIndex: position, value: ".")));

        return JsonNode.Parse(json: (negative ? ("-" + plain) : plain));
    }
}
