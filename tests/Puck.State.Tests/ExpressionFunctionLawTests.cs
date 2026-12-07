using Xunit;
using Puck.Maths;

namespace Puck.State.Tests;

/// <summary>The exotic function families an expression can spell — signed pairs, Morton codes, Hilbert
/// distances, hex indices, layer sequences, and the square root and trigonometry — are exactly the Maths operations
/// they name: every inverse round-trips, every algebraic shortcut agrees with the long way, and a domain fault fails
/// the expression instead of wrapping.</summary>
public sealed class ExpressionFunctionLawTests {
    private sealed class StubReader : IStateReader {
        public StateArena Arena { get; } = new(
            catalog: StateCatalog.Compile(section: null),
            options: null,
            section: null,
            time: ArenaTime.Origin
        );
        public CellKey BoundEachKey { get; set; }
        public CellKey BoundMemberKey { get; set; }
        public CellKey BoundPreviousKey { get; set; }
        public CellKey BoundTokenKey { get; set; }
        public ulong EngineTick => 0UL;
        public Span<long> PatternWord => [];
        public ulong Tick => 0UL;

        public int BoundIndex(BoundKey key) => -1;
    }

    // A compile context is one compile's scope (its program graph interns without locks), and other classes evaluate
    // through EvalPublic while this one runs, so each test thread compiles in a context of its own.
    private static readonly ThreadLocal<Rules.RuleCompileContext> Contexts = new(valueFactory: static () => new(
        section: null,
        catalog: StateCatalog.Compile(section: null),
        tables: null,
        patterns: null,
        generators: null,
        simulationRateHz: 240,
        vocabulary: Rules.RuleVocabulary.Core
    ));
    private static Rules.RuleCompileContext Context => Contexts.Value!;

    internal static long EvalPublic(string text) => Eval(text: text);
    internal static bool TryEvalPublic(string text) => TryEval(
        text: text,
        value: out _
    );

    private static Rules.CompiledExpressionToken[] Compile(string text, CellKind kind) {
        Assert.True(
            condition: ExpressionSpelling.TryParse(
                error: out var error,
                program: out var parsed,
                text: text
            ),
            userMessage: error
        );
        return Rules.RuleCompiler.CompileExpression(
            context: Context,
            expression: parsed,
            kind: kind,
            ruleName: "law",
            verb: "law"
        );
    }
    private static long Eval(string text, CellKind kind = CellKind.Int) {
        Assert.True(
            condition: TryEval(
                kind: kind,
                text: text,
                value: out var value
            ),
            userMessage: text
        );
        return value;
    }
    private static string Fixed(double value) => FixedQ4816.FromDouble(value: value).Value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture);
    private static bool TryEval(string text, out long value, CellKind kind = CellKind.Int) =>
        Rules.RuleExpressions.EvaluateDetached(
            kind: kind,
            program: Compile(
                kind: kind,
                text: text
            ),
            reader: new StubReader()
        ).TryFinite(raw: out value);

    [Fact]
    public void CenteredHexagonalLayersAreHexRings() {
        for (var index = 0L; (index < 400L); index++) {
            var radius = Eval($"hexRadius({index})");

            Assert.Equal(
                radius,
                Eval($"layer({index}, 6, 6, 1)")
            );
            Assert.Equal(
                ((radius == 0L)
                ? 0L
                : (1L + ((3L * radius) * (radius - 1L)))),
                Eval($"layerStart({radius}, 6, 6, 1)")
            );
            Assert.Equal(
                ((radius == 0L)
                ? 1L
                : (6L * radius)),
                Eval($"layerSize({radius}, 6, 6, 1)")
            );
            Assert.Equal(
                (index - Eval($"layerStart({radius}, 6, 6, 1)")),
                Eval($"layerOffset({index}, 6, 6, 1)")
            );
        }
        Assert.False(condition: TryEval(
            "layer(0, -1, 0, 0)",
            out _
        ));
        Assert.False(condition: TryEval(
            "layer(-1, 6, 6, 1)",
            out _
        ));
    }
    [InlineData("pair(a, b)")]
    [InlineData("replicationMask(width)")]
    [InlineData("repeatBits(pattern, width)")]
    [InlineData("hexNeighbor(hexIndex(q, r), 3)")]
    [InlineData("layerOffset(i, 6, 6, 1)")]
    [InlineData("hilbertIndex(3, x, y) + mortonX(m)")]
    [InlineData("squareRoot(a * a + b * b)")]
    [Theory]
    public void FunctionSpellingsPrintBackToThemselves(string text) {
        Assert.True(
            condition: ExpressionSpelling.TryParse(
                error: out var error,
                program: out var parsed,
                text: text
            ),
            userMessage: error
        );
        Assert.Equal(
            text,
            ExpressionSpelling.Print(instructions: parsed.Instructions)
        );
    }
    [InlineData("hexNeighbor", ExpressionOp.HexNeighbor)]
    [InlineData("replicationMask", ExpressionOp.ReplicationMask)]
    [InlineData("repeatBits", ExpressionOp.RepeatBits)]
    [InlineData("pairSwap", ExpressionOp.PairSwap)]
    [InlineData("layerStart", ExpressionOp.LayerStart)]
    [InlineData("squareRoot", ExpressionOp.SquareRoot)]
    [Theory]
    public void AFunctionSpellingNamesItsOperation(string spelling, ExpressionOp expected) {
        Assert.True(condition: ExpressionVocabulary.TryFind(
            function: out var function,
            name: spelling
        ));
        Assert.Equal(
            actual: function!.Operation,
            expected: expected
        );
    }
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(-2, 3)]
    [InlineData(4, 4)]
    [InlineData(-5, -1)]
    [Theory]
    public void HexIndicesRoundTripThroughTheEisensteinBasis(int q, int r) {
        var index = Eval($"hexIndex({q}, {r})");
        var expected = HexagonalIndex.FromCoordinate(coordinate: new HexagonalCoordinate(
            Q: q,
            R: r
        ));

        Assert.Equal(
            expected.Value,
            index
        );
        Assert.Equal(
            q,
            Eval($"hexQ({index})")
        );
        Assert.Equal(
            r,
            Eval($"hexR({index})")
        );
        Assert.Equal(
            expected.Radius,
            Eval($"hexRadius({index})")
        );
        Assert.Equal(
            expected.Norm,
            Eval($"hexEuclideanSquared({index})")
        );
        Assert.Equal(
            expected.Radius,
            Eval($"hexDistance({index}, 0)")
        );
        Assert.Equal(
            index,
            Eval($"hexRotate({index}, 6)")
        );
        Assert.Equal(
            index,
            Eval($"hexMirror(hexMirror({index}))")
        );
        Assert.Equal(
            index,
            Eval($"hexSwap(hexSwap({index}))")
        );
        Assert.Equal(
            Eval($"hexAdd({index}, hexIndex(2, -1))"),
            Eval($"hexTranslate({index}, 2, -1)")
        );
        Assert.Equal(
            index,
            Eval($"hexAdd(hexIndex(2, -1), hexSubtract({index}, hexIndex(2, -1)))")
        );
        Assert.Equal(
            index,
            Eval($"hexMultiply({index}, 1)")
        );
        Assert.Equal(
            Eval($"hexIndex({(q * 3)}, {(r * 3)})"),
            Eval($"hexScale({index}, 3)")
        );
    }
    [Fact]
    public void HexNeighborsCountTheSixDirectionsFromTheOrigin() {
        for (var direction = 0; (direction < 6); direction++) {
            Assert.Equal(
                (direction + 1),
                Eval($"hexNeighbor(0, {direction})")
            );
            Assert.Equal(
                (direction + 1),
                Eval($"hexNeighbor(0, {(direction + 6)})")
            );
            Assert.Equal(
                (direction + 1),
                Eval($"hexRotate(1, {direction})")
            );
        }
        Assert.Equal(
            0L,
            Eval("hexNeighbor(hexNeighbor(0, 2), 5)")
        );
        Assert.False(condition: TryEval(
            "hexNeighbor(-1, 0)",
            out _
        ));
        Assert.False(condition: TryEval(
            "hexQ(9223372036854775807)",
            out _
        ));
    }
    [InlineData(1, 0, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(3, 5, 2)]
    [InlineData(8, 200, 17)]
    [InlineData(31, 2_147_483_647L, 0L)]
    [Theory]
    public void HilbertDistancesRoundTrip(int order, long x, long y) {
        var distance = Eval($"hilbertIndex({order}, {x}, {y})");

        Assert.Equal(
            ((long)HilbertCurve.Encode(
                order: order,
                x: ((uint)x),
                y: ((uint)y)
            )),
            distance
        );
        Assert.Equal(
            x,
            Eval($"hilbertX({order}, {distance})")
        );
        Assert.Equal(
            y,
            Eval($"hilbertY({order}, {distance})")
        );
    }
    [Fact]
    public void HilbertIsABijectionOnItsSquareAndRefusesOutsideIt() {
        var seen = new HashSet<long>();

        for (var x = 0; (x < 8); x++) {
            for (var y = 0; (y < 8); y++) {
                Assert.True(condition: seen.Add(item: Eval($"hilbertIndex(3, {x}, {y})")));
            }
        }
        Assert.Equal(
            64,
            seen.Count
        );
        Assert.False(condition: TryEval(
            "hilbertIndex(0, 0, 0)",
            out _
        ));
        Assert.False(condition: TryEval(
            "hilbertIndex(3, 8, 0)",
            out _
        ));
        Assert.False(condition: TryEval(
            "hilbertX(3, 64)",
            out _
        ));
    }
    [InlineData("pairX", "")]
    [InlineData("pairY", "")]
    [InlineData("pairSwap", "")]
    [InlineData("pairMaximum", "")]
    [InlineData("pairMinimum", "")]
    [InlineData("pairSum", "")]
    [InlineData("pairDifference", "")]
    [InlineData("pairTranslate", ", 0")]
    [InlineData("pairScale", ", 0")]
    [Theory]
    public void PairConsumersRefuseCodesOutsideTheDeclaredRange(string function, string tail) {
        // (2·1,518,500,249 + 1)² is the first code in the next shell. Its folded maximum is 3,037,000,499,
        // which unfolds to −1,518,500,250, outside the declared signed component range.
        foreach (var code in new[] { -1L, 9_223_372_030_926_249_001L, long.MaxValue }) {
            Assert.False(condition: TryEval($"{function}({code}{tail})", out _));
            // The live tick (zero in this reader) prevents folding the call, exercising the same refusal at runtime.
            Assert.False(condition: TryEval($"{function}({code} + $tick{tail})", out _));
        }
    }
    [Fact]
    public void LastPairShellRemainsRepresentable() {
        const long LastCode = 9_223_372_030_926_249_000L;

        Assert.Equal(LastCode, Eval("pair(0, 1518500249)"));
        Assert.Equal(0L, Eval($"pairX({LastCode})"));
        Assert.Equal(1_518_500_249L, Eval($"pairY({LastCode})"));
        Assert.Equal(LastCode, Eval($"pairSwap(pairSwap({LastCode} + $tick))"));
    }
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(255L)]
    [InlineData(65_536L)]
    [InlineData(3_037_000_497L)]
    [InlineData(3_037_000_498L)]
    [Theory]
    public void PairCodesRoundTripAcrossShellBoundaries(long shell) {
        foreach (var offset in new[] { 0L, shell, (2L * shell) }) {
            var code = ((shell * shell) + offset);
            var x = Eval($"pairX({code} + $tick)");
            var y = Eval($"pairY({code} + $tick)");

            Assert.Equal(code, Eval($"pair({x}, {y})"));
            Assert.Equal(x, Eval($"pairX({code})"));
            Assert.Equal(y, Eval($"pairY({code})"));
        }
    }
    [InlineData(0L, 0L)]
    [InlineData(1L, 0L)]
    [InlineData(0L, 1L)]
    [InlineData(1234L, 4321L)]
    [InlineData(2_147_483_647L, 2_147_483_647L)]
    [Theory]
    public void MortonCodesRoundTrip(long x, long y) {
        var code = Eval($"mortonIndex({x}, {y})");

        Assert.Equal(
            ((long)((uint)x).BitwisePair<uint, ulong>(other: ((uint)y))),
            code
        );
        Assert.Equal(
            x,
            Eval($"mortonX({code})")
        );
        Assert.Equal(
            y,
            Eval($"mortonY({code})")
        );
        Assert.False(condition: TryEval(
            "mortonIndex(2147483648, 0)",
            out _
        ));
    }
    [Fact]
    public void PairsRefuseOutsideTheSignedCell() {
        Assert.False(condition: TryEval(
            "pair(1518500250, 0)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pair(0, -1518500250)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairX(-1)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairTranslate(pair(1518500249, 0), 1)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairTranslate(pair(0, -1518500249), -1)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairScale(pair(1000000000, 0), 2)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairScale(pair(1000000000, 0), -2)",
            out _
        ));
        Assert.False(condition: TryEval(
            "pairTranslate(pair(0, 0), 9223372036854775807)",
            out _
        ));
    }
    [InlineData(0L, 0L)]
    [InlineData(3L, 7L)]
    [InlineData(7L, 3L)]
    [InlineData(1L, 1L)]
    [InlineData(-1L, 0L)]
    [InlineData(-3L, 7L)]
    [InlineData(7L, -3L)]
    [InlineData(-4L, -9L)]
    [InlineData(1_518_500_249L, 5L)]
    [InlineData(5L, -1_518_500_249L)]
    [InlineData(-1_518_500_249L, 1_518_500_249L)]
    [Theory]
    public void PairsRoundTripAndAgreeWithTheAlgebra(long x, long y) {
        var pair = Eval($"pair({x}, {y})");
        // Each component folds onto the naturals by 0, -1, 1, -2, 2, ... -> 0, 1, 2, 3, 4, ..., written out here as
        // the two arms of the definition rather than the kernel's shift-and-xor.
        static ulong Folded(long component) => ((component >= 0L)
            ? (2UL * ((ulong)component))
            : ((2UL * ((ulong)(-component))) - 1UL)
        );

        Assert.Equal(
            ((long)Folded(component: x).ElegantPair<ulong, ulong>(other: Folded(component: y))),
            pair
        );
        Assert.Equal(
            x,
            Eval($"pairX({pair})")
        );
        Assert.Equal(
            y,
            Eval($"pairY({pair})")
        );
        Assert.Equal(
            Eval($"pair({y}, {x})"),
            Eval($"pairSwap({pair})")
        );
        Assert.Equal(
            Math.Max(
                val1: x,
                val2: y
            ),
            Eval($"pairMaximum({pair})")
        );
        Assert.Equal(
            Math.Min(
                val1: x,
                val2: y
            ),
            Eval($"pairMinimum({pair})")
        );
        Assert.Equal(
            (x + y),
            Eval($"pairSum({pair})")
        );
        Assert.Equal(
            Math.Abs(value: (x - y)),
            Eval($"pairDifference({pair})")
        );
        if (Math.Max(
            val1: Math.Abs(value: x),
            val2: Math.Abs(value: y)
        ) < 1_000_000L) {
            Assert.Equal(
                Eval($"pair({(x + 11)}, {(y + 11)})"),
                Eval($"pairTranslate({pair}, 11)")
            );
            Assert.Equal(
                Eval($"pair({(x * 3)}, {(y * 3)})"),
                Eval($"pairScale({pair}, 3)")
            );
            Assert.Equal(
                Eval($"pair({(x - 11)}, {(y - 11)})"),
                Eval($"pairTranslate({pair}, -11)")
            );
            Assert.Equal(
                Eval($"pair({(x * -3)}, {(y * -3)})"),
                Eval($"pairScale({pair}, -3)")
            );
        }
    }
    [Fact]
    public void RootsAndTrigonometryFollowTheirKinds() {
        Assert.Equal(
            4L,
            Eval("squareRoot(17)")
        );
        Assert.Equal(
            0L,
            Eval("squareRoot(0)")
        );
        Assert.False(condition: TryEval(
            "squareRoot(0 - 1)",
            out _
        ));
        Assert.Equal(
            FixedQ4816.FromInteger(value: 2L).Value,
            Eval(
                "squareRoot(4)",
                kind: CellKind.Fixed
            )
        );
        Assert.Equal(
            0L,
            Eval(
                "sine(0)",
                kind: CellKind.Fixed
            )
        );
        Assert.Equal(
            FixedQ4816.One.Value,
            Eval(
                "cosine(0)",
                kind: CellKind.Fixed
            )
        );
        Assert.Equal(
            FixedQ4816.Sin(angle: FixedQ4816.FromDouble(value: 1.5)).Value,
            Eval(
                "sine(1.5)",
                kind: CellKind.Fixed
            )
        );
        Assert.Throws<RuleException>(testCode: () => Compile(
            kind: CellKind.Int,
            text: "sine(1)"
        ));
        // The inverse functions answer the angle FixedQ4816.Atan2 gives the matching point, so they agree with it exactly.
        Assert.Equal(
            FixedQ4816.Atan2(y: FixedQ4816.One, x: FixedQ4816.FromInteger(value: 2L)).Value,
            Eval("arcTangent2(1, 2)", kind: CellKind.Fixed)
        );
        Assert.Equal(
            Eval("arcTangent2(0.5, 1)", kind: CellKind.Fixed),
            Eval("arcTangent(0.5)", kind: CellKind.Fixed)
        );
        Assert.Equal(
            FixedQ4816.Atan2(y: FixedQ4816.One, x: FixedQ4816.Zero).Value,
            Eval("arcSine(1)", kind: CellKind.Fixed)
        );
        Assert.Equal(
            0L,
            Eval("arcCosine(1)", kind: CellKind.Fixed)
        );
        Assert.Equal(
            (double)Eval("arcSine(1)", kind: CellKind.Fixed),
            (double)Eval("arcSine(0.5) + arcCosine(0.5)", kind: CellKind.Fixed),
            tolerance: 2
        );
        Assert.False(condition: TryEval("arcSine(1.5)", out _, kind: CellKind.Fixed));
        Assert.Equal(
            FixedQ4816.FromInteger(value: 5L).Value,
            Eval("hypotenuse(3, 4)", kind: CellKind.Fixed)
        );
        Assert.Equal(
            Eval("atan2(1, 2)", kind: CellKind.Fixed),
            Eval("arcTangent2(1, 2)", kind: CellKind.Fixed)
        );
        Assert.Throws<RuleException>(testCode: () => Compile(
            kind: CellKind.Int,
            text: "arcTangent2(1, 2)"
        ));
        // An Int-only function computes in Int whatever its destination: a Fixed destination widens its answer
        // exactly, an answer past Q48.16's range faults instead of wrapping, and a fractional operand needs an
        // explicit toInt rather than a silent truncation.
        Assert.Equal(
            FixedQ4816.FromInteger(value: Eval("pair(1, 2)")).Value,
            Eval("pair(1, 2)", kind: CellKind.Fixed)
        );
        foreach (var text in (string[])["replicationMask(8)", "repeatBits(1, 8)"]) {
            Assert.True(condition: Eval(text) > (FixedQ4816.MaxValue.Value >> 16));
            Assert.False(condition: TryEval(text, out _, kind: CellKind.Fixed));
        }
        Assert.Throws<RuleException>(testCode: () => Compile(
            kind: CellKind.Fixed,
            text: "pair(1.5, 2)"
        ));
        Assert.Throws<RuleException>(testCode: () => Compile(
            kind: CellKind.Fixed,
            text: "repeatBits(1, 8.5)"
        ));
        Assert.False(condition: ExpressionSpelling.TryParse(
            error: out _,
            program: out _,
            text: "replicationMask(8, 8)"
        ));
        Assert.False(condition: ExpressionSpelling.TryParse(
            error: out _,
            program: out _,
            text: "repeatBits(1)"
        ));
        Assert.False(condition: ExpressionSpelling.TryParse(
            error: out _,
            program: out _,
            text: "hilbertIndex(1, 2)"
        ));
    }
}
