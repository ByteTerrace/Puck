using Puck.Maths;
using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: the <c>odds</c>, <c>bagOdds</c>, and <c>fingerprint</c> rule channels plus the pure
/// <c>fingerprintAdd</c>/<c>fingerprintRemove</c>/<c>fingerprintUnion</c> expression functions evaluate exact
/// <see cref="GeneratingFunction"/> and <see cref="MultisetFingerprint"/> answers through the rule compiler and
/// evaluator.</summary>
public sealed class ChanceExpressionLawTests {
    private static readonly GeneratorRow D6 = new(
        Name: TransformFixture.Name(value: "d6"),
        Generator: new StateGenerator(
            Source: GeneratorSource.UniformRange,
            RangeMin: 1L,
            RangeMax: 6L
        )
    );
    private static readonly GeneratorRow Deck = new(
        Name: TransformFixture.Name(value: "deck"),
        Generator: new StateGenerator(
            Source: GeneratorSource.WeightedNumeric,
            Mode: GeneratorMode.WithoutReplacement,
            Weighted: [
                new GeneratorWeightedNumeric(Value: 1L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 2L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 3L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 4L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 5L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 6L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 7L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 8L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 9L, Weight: 1UL, Multiplicity: 4),
                new GeneratorWeightedNumeric(Value: 10L, Weight: 1UL, Multiplicity: 16),
            ]
        )
    );

    private static (RuleCompileContext Context, IStateReader Host) BuildFixture() {
        var section = new StateSection(
            Rows: [
                new StateRow(
                    Name: TransformFixture.Name(value: "target"),
                    Kind: CellKind.Int,
                    Cells: [TransformFixture.Cell(key: "v", value: 14L)]
                ),
                new StateRow(
                    Name: TransformFixture.Name(value: "bagA"),
                    Kind: CellKind.Int,
                    Capacity: 8,
                    Cells: [
                        TransformFixture.Cell(key: "c1", value: 1L),
                        TransformFixture.Cell(key: "c2", value: 3L),
                        TransformFixture.Cell(key: "c3", value: 5L),
                        TransformFixture.Cell(key: "c4", value: 10L),
                    ]
                ),
                new StateRow(
                    Name: TransformFixture.Name(value: "bagB"),
                    Kind: CellKind.Int,
                    Capacity: 8,
                    Cells: [
                        TransformFixture.Cell(key: "k1", value: 10L),
                        TransformFixture.Cell(key: "k2", value: 1L),
                        TransformFixture.Cell(key: "k3", value: 5L),
                        TransformFixture.Cell(key: "k4", value: 3L),
                    ]
                ),
                new StateRow(
                    Name: TransformFixture.Name(value: "bagLeft"),
                    Kind: CellKind.Int,
                    Capacity: 4,
                    Cells: [
                        TransformFixture.Cell(key: "a", value: 1L),
                        TransformFixture.Cell(key: "b", value: 3L),
                    ]
                ),
                new StateRow(
                    Name: TransformFixture.Name(value: "bagRight"),
                    Kind: CellKind.Int,
                    Capacity: 4,
                    Cells: [
                        TransformFixture.Cell(key: "c", value: 5L),
                        TransformFixture.Cell(key: "d", value: 10L),
                    ]
                ),
            ]
        );
        var catalog = StateCatalog.Compile(section: section);
        var context = new RuleCompileContext(
            catalog: catalog,
            generators: [D6, Deck],
            patterns: null,
            section: section,
            simulationRateHz: 240,
            tables: null,
            vocabulary: RuleVocabulary.Core
        );
        var host = TransformFixture.Host(context: context, section: section);

        return (context, host);
    }
    private static long Evaluate(RuleCompileContext context, IStateReader host, string infix, CellKind kind) {
        Assert.True(
            condition: ExpressionSpelling.TryParse(error: out var error, program: out var program, text: infix),
            userMessage: $"parse failed for '{infix}': {error}"
        );

        var compiled = RuleCompiler.CompileExpression(
            context: context,
            expression: program,
            kind: kind,
            ruleName: "test",
            verb: "eval"
        );
        var outcome = RuleExpressions.EvaluateDetached(
            kind: kind,
            program: ((CompiledProgram)compiled),
            reader: host
        );

        Assert.True(condition: outcome.TryFinite(out var value), userMessage: $"expression '{infix}' did not evaluate finite: {outcome}");

        return value;
    }

    [Fact]
    public void OddsChannelAnswersExactDiceAndDeckDistributions() {
        var (context, host) = BuildFixture();

        Assert.Equal(expected: 216L, actual: Evaluate(context: context, host: host, infix: "odds(total, d6, 3)", kind: CellKind.Int));
        Assert.Equal(expected: 27L, actual: Evaluate(context: context, host: host, infix: "odds(count, d6, 3, 10)", kind: CellKind.Int));
        Assert.Equal(expected: 20L, actual: Evaluate(context: context, host: host, infix: "odds(atLeast, d6, 3, target[v] + 1)", kind: CellKind.Int));
        Assert.Equal(expected: 10L, actual: Evaluate(context: context, host: host, infix: "odds(atMost, d6, 3, 5)", kind: CellKind.Int));
        Assert.Equal(expected: 10L, actual: Evaluate(context: context, host: host, infix: "odds(expectedInt, d6, 3)", kind: CellKind.Int));
        Assert.Equal(expected: ((21L * FixedQ4816.One.Value) / 2L), actual: Evaluate(context: context, host: host, infix: "odds(expected, d6, 3)", kind: CellKind.Fixed));
        Assert.Equal(expected: (FixedQ4816.One.Value / 8L), actual: Evaluate(context: context, host: host, infix: "odds(prob, d6, 3, 10)", kind: CellKind.Fixed));

        // 52-card deck without replacement: 2-card hands
        Assert.Equal(expected: 1326L, actual: Evaluate(context: context, host: host, infix: "odds(total, deck, 2)", kind: CellKind.Int));
        Assert.Equal(expected: 120L, actual: Evaluate(context: context, host: host, infix: "odds(count, deck, 2, 20)", kind: CellKind.Int));
        Assert.Equal(expected: 128L, actual: Evaluate(context: context, host: host, infix: "odds(count, deck, 2, 11)", kind: CellKind.Int));
    }

    [Fact]
    public void BagOddsChannelTracksLiveRowElements() {
        var (context, host) = BuildFixture();

        // bagA = {1, 3, 5, 10}, draw 2 -> 6 pairs: 4, 6, 11, 8, 13, 15
        Assert.Equal(expected: 6L, actual: Evaluate(context: context, host: host, infix: "bagOdds(total, bagA, 2)", kind: CellKind.Int));
        Assert.Equal(expected: 3L, actual: Evaluate(context: context, host: host, infix: "bagOdds(atLeast, bagA, 2, 11)", kind: CellKind.Int));
        Assert.Equal(expected: (FixedQ4816.One.Value / 2L), actual: Evaluate(context: context, host: host, infix: "bagOdds(probAtLeast, bagA, 2, 11)", kind: CellKind.Fixed));
    }

    [Fact]
    public void FingerprintChannelAndPureFunctionsAgreeAcrossOrderAndUnion() {
        var (context, host) = BuildFixture();

        var fpA = Evaluate(context: context, host: host, infix: "fingerprint(bagA, 42)", kind: CellKind.Int);
        var fpB = Evaluate(context: context, host: host, infix: "fingerprint(bagB, 42)", kind: CellKind.Int);
        var fpUnion = Evaluate(context: context, host: host, infix: "fingerprintUnion(fingerprint(bagLeft, 42), fingerprint(bagRight, 42))", kind: CellKind.Int);
        var fpIncremental = Evaluate(
            context: context,
            host: host,
            infix: "fingerprintRemove(fingerprintAdd(fingerprintAdd(fingerprintAdd(fingerprintAdd(fingerprintAdd(1, 10, 42), 99, 42), 1, 42), 5, 42), 3, 42), 99, 42)",
            kind: CellKind.Int
        );

        Assert.Equal(expected: fpA, actual: fpB);
        Assert.Equal(expected: fpA, actual: fpUnion);
        Assert.Equal(expected: fpA, actual: fpIncremental);
    }
}
