using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>CONTRACT UNDER TEST: a decimal-valued field never takes its value from a cast of a double. A literal of
/// at most fifteen significant digits answers with its authored text, exactly; a literal of sixteen or more is a
/// double's round-trip spelling and is the double it spells, as is a computed double, which a decimal field reads at
/// its fifteen significant digits, so the binary tail of a value such as 0.12 never reaches a document. Each is a
/// fixed function of its operand, which a cast is not across runtimes. An authored decimal stays exact through the
/// lowering for as long as the arithmetic applied to it is closed over finite decimals: a sign, a sum, a difference,
/// a product, and a unit whose scale is a power of ten. The pasted digits of a double and the expression they came
/// from are one value.</summary>
public sealed class DecimalValuesLawTests {
    private static LiteralExpressionNode Literal(object value, string? text) => new(
        Column: 1,
        Length: (text?.Length ?? 1),
        Line: 1,
        Offset: 0,
        RawText: text,
        Unit: null,
        Value: value
    );

    [InlineData(0.12, "0.12")]
    [InlineData(0.05, "0.05")]
    [InlineData((0.1 + 0.2), "0.3")]
    [InlineData((1.1 * 1.1), "1.21")]
    [InlineData(1e-7, "0.0000001")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(0d, "0")]
    [Theory]
    public void AComputedDoubleAnswersWithItsFifteenSignificantDigits(double value, string expected) => Assert.Equal(
        actual: DecimalValues.FromDouble(value: value),
        expected: decimal.Parse(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            s: expected
        )
    );
    [InlineData("0.12")]
    [InlineData("0.123456789012345")]
    [InlineData("1234567.89012345")]
    [InlineData("1.5e3")]
    [InlineData("1.50000000000000000000")]
    [InlineData("-0.000000000000000001")]
    [Theory]
    public void ALiteralOfFifteenSignificantDigitsOrFewerAnswersWithItsAuthoredTextExactly(string text) => Assert.Equal(
        actual: DecimalValues.FromLiteral(literal: Literal(
            text: text,
            value: double.Parse(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                s: text
            )
        )),
        expected: decimal.Parse(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            s: text,
            style: System.Globalization.NumberStyles.Float
        )
    );

    // Fifteen digits is the most every decimal round-trips through a double with; sixteen is where a double's own
    // spelling begins, and the literal is the double.
    [InlineData("0.2617993877991494")]
    [InlineData("0.017453292519943295")]
    [InlineData("0.1234567890123456")]
    [InlineData("0.1234567890123456789012345")]
    [InlineData("12345678901234.56")]
    [Theory]
    public void ALiteralOfSixteenSignificantDigitsOrMoreIsTheDoubleItSpells(string text) {
        var real = double.Parse(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            s: text
        );
        var literal = Literal(
            text: text,
            value: real
        );

        Assert.False(condition: DecimalValues.TryAuthored(
            authored: out _,
            literal: literal
        ));
        Assert.Equal(
            actual: DecimalValues.FromLiteral(literal: literal),
            expected: DecimalValues.FromDouble(value: real)
        );
    }

    // Each origin component is lowered through the general expression path, the one every field's value takes.
    // A reserved root key is data no model member types, so it shows the lowering's own numbers; a member the model
    // reads as a float holds the float's spelling instead (WorldDocumentRowDefaults.CanonicalFloat).
    private static string[] LoweredOrigin(string x, string y, string z) {
        var origin = Assert.IsType<JsonArray>(@object: WorldSources.LowerSourceClean(source: $$"""
            schema: "puck.world.definition.v1"
            let long = 0.123456789012345
            _origin [{{x}}, {{y}}, {{z}}]
            """)["_origin"]);

        return [.. origin.Select(selector: static component => component!.ToJsonString())];
    }

    // Three authored components of one origin and the canonical JSON each lowers to.
    private static readonly Dictionary<string, (string X, string Y, string Z, string[] Expected)> Origins = new(comparer: StringComparer.Ordinal) {
        ["an authored decimal keeps every digit through the lowering"] = (
            X: "0.123456789012345",
            Y: "-long",
            Z: "long",
            Expected: ["0.123456789012345", "-0.123456789012345", "0.123456789012345"]
        ),
        ["exact arithmetic over authored decimals stays exact"] = (
            X: "0.1 + 0.2",
            Y: "long - 0.023456789012345",
            Z: "1.1 * 1.1",
            Expected: ["0.3", "0.1", "1.21"]
        ),
        ["one value has one spelling"] = (
            X: "1.50",
            Y: "2.0",
            Z: "1.5e3",
            Expected: ["1.5", "2", "1500"]
        ),
        // The digits of a double and the expression the double came from are one value, so each folds the same.
        ["the pasted digits of a double and the quotient they came from are one value"] = (
            X: "0.2617993877991494",
            Y: "3.141592653589793 / 12",
            Z: "(0.3333333333333333 == 1 / 3) + (0.2617993877991494 * 1.5 == (3.141592653589793 / 12) * 1.5)",
            Expected: ["0.2617993877991494", "0.2617993877991494", "2"]
        ),
        // Written without an exponent, as every computed double is (DocumentNumberSpelling.Canonical).
        ["a magnitude a decimal cannot hold stays the double it was"] = (
            X: "1e-40",
            Y: "1e40",
            Z: "0.5",
            Expected: [$"0.{new string(c: '0', count: 39)}1", $"1{new string(c: '0', count: 40)}", "0.5"]
        ),
        // A comparison is worth 1 or 0, and it is decided on the exact values, so it agrees with the exact
        // arithmetic beside it: a difference the subtraction keeps is a difference the comparison sees.
        ["a comparison is decided on the exact values"] = (
            X: "1.00000000000001 > 1",
            Y: "(1.00000000000001 - 1) > 0",
            Z: "0.1 + 0.2 == 0.3",
            Expected: ["1", "1", "1"]
        ),
    };

    public static TheoryData<string> OriginNames() => new(values: Origins.Keys);
    [MemberData(nameof(OriginNames))]
    [Theory]
    public void AnAuthoredOriginLowersToItsCanonicalSpelling(string name) {
        var (x, y, z, expected) = Origins[name];

        Assert.Equal(
            actual: $"{name}: {string.Join(separator: ", ", values: LoweredOrigin(x: x, y: y, z: z))}",
            expected: $"{name}: {string.Join(separator: ", ", values: expected)}"
        );
    }
    [Fact]
    public void NumbersThatCompareEqualHashEqualHoweverEachIsHeld() {
        JsonNode?[] halves = [
            JsonValue.Create(value: 0.5),
            JsonValue.Create(value: 0.5m),
            JsonValue.Create(value: 0.50m),
        ];
        JsonNode?[] twos = [
            JsonValue.Create(value: 2L),
            JsonValue.Create(value: 2.0),
            JsonValue.Create(value: 2.0m),
            JsonValue.Create(value: 2),
        ];

        foreach (var group in new[] { halves, twos }) {
            foreach (var left in group) {
                foreach (var right in group) {
                    Assert.True(condition: DocumentValueEqualityComparer.Instance.Equals(
                        x: left,
                        y: right
                    ));
                    Assert.Equal(
                        actual: DocumentValueEqualityComparer.Instance.GetHashCode(obj: right),
                        expected: DocumentValueEqualityComparer.Instance.GetHashCode(obj: left)
                    );
                }
            }
        }

        // A tenth is not a binary fraction, so the double nearest it is a different number from the decimal.
        Assert.False(condition: DocumentValueEqualityComparer.Instance.Equals(
            x: JsonValue.Create(value: 0.1),
            y: JsonValue.Create(value: 0.1m)
        ));
    }
    // Decimal arithmetic rounds without saying so. A result a decimal would round keeps the magnitude the double
    // arithmetic gives it, in a product and in a unit conversion alike.
    [Fact]
    public void AResultADecimalWouldRoundIsComputedInDouble() {
        Assert.False(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: 1e-28m,
            operation: ExpressionOp.Multiply,
            result: out _,
            right: 0.1m
        ));
        Assert.False(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: decimal.MaxValue,
            operation: ExpressionOp.Add,
            result: out _,
            right: 0.5m
        ));
        Assert.True(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: 0.1m,
            operation: ExpressionOp.Add,
            result: out var sum,
            right: 0.2m
        ));
        Assert.Equal(
            actual: sum,
            expected: 0.3m
        );
        // A quotient stays decimal only when its exact value is a finite decimal a decimal holds every digit of.
        Assert.True(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: 1m,
            operation: ExpressionOp.Divide,
            result: out var quotient,
            right: 65536m
        ));
        Assert.Equal(
            actual: quotient,
            expected: 0.0000152587890625m
        );
        Assert.False(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: 1m,
            operation: ExpressionOp.Divide,
            result: out _,
            right: 3m
        ));
        Assert.False(condition: DocumentNumberSpelling.TryExactArithmetic(
            left: 1m,
            operation: ExpressionOp.Divide,
            result: out _,
            right: 0m
        ));
        Assert.Equal(
            actual: LoweredOrigin(
                x: "0.0000000000000000000000000001 * 0.1",
                y: "0.5 * 0.5",
                z: "0"
            ),
            expected: [
                DocumentNumberSpelling.Canonical(node: JsonValue.Create(value: (1e-28 * 0.1)))!.ToJsonString(),
                "0.25",
                "0",
            ]
        );
        Assert.False(condition: Puck.Transpiler.Units.UnitConversion.TryConvertExact(
            converted: out _,
            dimension: Puck.Transpiler.Units.UnitDimension.Seconds,
            unit: "ms",
            value: 1e-28m
        ));
        Assert.True(condition: Puck.Transpiler.Units.UnitConversion.TryConvertExact(
            converted: out var seconds,
            dimension: Puck.Transpiler.Units.UnitDimension.Seconds,
            unit: "ms",
            value: 250m
        ));
        Assert.Equal(
            actual: seconds,
            expected: 0.25m
        );
    }
    [InlineData("min", "20", "1200")]
    [InlineData("h", "5.5", "19800")]
    [InlineData("h", "24", "86400")]
    [Theory]
    public void MinutesAndHoursConvertToSecondsExactly(string unit, string authored, string expected) {
        Assert.True(condition: Puck.Transpiler.Units.UnitConversion.TryConvertExact(
            converted: out var seconds,
            dimension: Puck.Transpiler.Units.UnitDimension.Seconds,
            unit: unit,
            value: decimal.Parse(s: authored, provider: System.Globalization.CultureInfo.InvariantCulture)
        ));
        Assert.Equal(
            actual: seconds,
            expected: decimal.Parse(s: expected, provider: System.Globalization.CultureInfo.InvariantCulture)
        );
        // Red leg: an hour is no length, so a metres field refuses it.
        Assert.False(condition: Puck.Transpiler.Units.UnitConversion.TryConvertExact(
            converted: out _,
            dimension: Puck.Transpiler.Units.UnitDimension.Meters,
            unit: unit,
            value: 1m
        ));
    }
    [Fact]
    public void AnIntegerLiteralAnswersWithItsValue() => Assert.Equal(
        actual: DecimalValues.FromLiteral(literal: Literal(
            text: null,
            value: 42L
        )),
        expected: 42m
    );
}
