using Xunit;

namespace Puck.State.Tests;

/// <summary>Compile-time arithmetic preserves raw kinds, eager domain refusals, and authored validation.</summary>
public sealed class ConstantFoldingLawTests {
    private static readonly Rules.RuleCompileContext Context = new(
        null,
        StateCatalog.Compile(section: null),
        null,
        null,
        null,
        240,
        Rules.RuleVocabulary.Core
    );

    private static Rules.CompiledExpressionToken[] Compile(string text, CellKind kind = CellKind.Int) =>
        Rules.RuleCompiler.CompileExpression(
            ExpressionProgram.Parse(text: text),
            kind,
            "fold-law",
            "fold-law",
            Context
        );

    [InlineData("1 / 0")]
    [InlineData("0 * (1 / 0)")]
    [InlineData("1 ? 7 : 1 / 0")]
    [InlineData("0 ? repeatBits(256, 8) : 3")]
    [InlineData("9223372036854775807 + 1")]
    [InlineData("replicationMask(65)")]
    [InlineData("1 << 64")]
    [Theory]
    public void ConstantDomainFaultsStillRefuseAtRuntime(string text) {
        Assert.True(condition: (Compile(text).Length > 1));
        Assert.False(condition: ExpressionFunctionLawTests.TryEvalPublic(text: text));
    }
    [Fact]
    public void FixedResultsKeepRawScalingAndIntegerConditions() {
        Assert.Equal(
            229376L,
            Assert.Single(collection: Compile(
                kind: CellKind.Fixed,
                text: "1.5 * 2.25 + 0.125"
            )).Constant
        );
        Assert.Equal(
            98304L,
            Assert.Single(collection: Compile(
                kind: CellKind.Fixed,
                text: "1 < 2 ? 1.5 : 2.5"
            )).Constant
        );
    }
    [Fact]
    public void FoldingCannotHideInvalidNamesKindsOrOversizedAuthoredPrograms() {
        Assert.Throws<RuleException>(testCode: () => Compile("1 ? 7 : missing"));
        // An Int result widens into a Fixed destination (RuleCompiler.ImplicitConversion), so the invalid kind is a
        // Fixed result narrowed into an Int one, which only an explicit toInt converts. A widening that overflows is a
        // domain fault the folder leaves in the program.
        Assert.Throws<RuleException>(testCode: () => Compile(
            kind: CellKind.Int,
            text: "sine(0)"
        ));
        Assert.True(condition: (Compile(
            kind: CellKind.Fixed,
            text: "replicationMask(8)"
        ).Length > 1));
        var tokens = new List<Instruction> { Instruction.Constant(value: 0) };

        for (var i = 0; (i < RuleCapacity.MaxExpressionTokens); i++) { tokens.Add(item: Instruction.Of(operation: ExpressionOp.BitNot)); }
        Assert.Throws<RuleException>(testCode: () => Rules.RuleCompiler.CompileExpression(
            new ExpressionProgram(Instructions: tokens),
            CellKind.Int,
            "fold-law",
            "fold-law",
            Context
        ));
    }
    [Fact]
    public void IndependentConstantsFoldWithoutElidingAnApparentlyRedundantLiveRead() {
        var program = Compile("$tick * 0 + repeatBits(1, 8)");

        Assert.Equal(
            new[] { ExpressionOp.Operand, ExpressionOp.Constant, ExpressionOp.Multiply, ExpressionOp.Constant, ExpressionOp.Add },
            program.Select(selector: token => token.Operation)
        );
        Assert.IsType<Rules.TickOperand>(@object: program[0].Operand);
        Assert.Equal(
            0x0101010101010101L,
            program[3].Constant
        );
    }
    [InlineData("$tick << 0", CellKind.Int)]
    [InlineData("$tick >> 0", CellKind.Int)]
    [InlineData("$tick / 1", CellKind.Int)]
    [InlineData("$tick * 1", CellKind.Int)]
    [InlineData("1 * $tick", CellKind.Int)]
    [InlineData("$tick + 0", CellKind.Int)]
    [InlineData("0 + $tick", CellKind.Int)]
    [InlineData("$tick - 0", CellKind.Int)]
    [InlineData("0 | $tick", CellKind.Int)]
    [InlineData("$tick ^ 0", CellKind.Int)]
    [InlineData("($tick + 0) * (2 - 1)", CellKind.Int)]
    [InlineData("$tick / 1", CellKind.Fixed)]
    [InlineData("$tick * 1.0", CellKind.Fixed)]
    [Theory]
    public void AnOperationByItsIdentityIsItsLiveOperand(string text, CellKind kind) {
        var program = Compile(kind: kind, text: text);

        // A Fixed destination may widen the Int read after it; no constant and no operator by one remains.
        Assert.IsType<Rules.TickOperand>(@object: program[0].Operand);
        Assert.DoesNotContain(collection: program, filter: static token => ((token.Operation == ExpressionOp.Constant) || (Rules.RuleExpressions.Arity(token: in token) == 2)));
    }
    [InlineData("0 - $tick")]
    [InlineData("1 / $tick")]
    [InlineData("0 << $tick")]
    [InlineData("$tick * 0")]
    [Theory]
    public void AnOperationThatIsNotAnIdentityKeepsItsOperator(string text) {
        Assert.True(condition: (Compile(text).Length > 1));
    }
    [InlineData("replicationMask(8)", 0x0101010101010101L)]
    [InlineData("repeatBits(128, 8)", unchecked((long)0x8080808080808080UL))]
    [InlineData("byteSwap(0x5000)", 22517998136852480L)]
    [InlineData("(1 << 63) >>> 63", 1L)]
    [InlineData("bitInsert(0, 15, 4, 4)", 240L)]
    [InlineData("bitField(240, 4, 4)", 15L)]
    [InlineData("clamp(-5, 0, 10)", 0L)]
    [InlineData("1 ? 3 : 7", 3L)]
    [InlineData("pairX(pair(7, 3))", 7L)]
    [InlineData("pairY(floorDivideModulo(-7, 2))", 1L)]
    [InlineData("floorDivide(-7, 2)", -4L)]
    [InlineData("power(3, 4)", 81L)]
    [InlineData("modularPower(3, 200, 1000)", 1L)]
    [InlineData("modularInverse(3, 7)", 5L)]
    [Theory]
    public void SuccessfulSubtreesBecomeOneRawConstant(string text, long expected) {
        var token = Assert.Single(collection: Compile(text));

        Assert.Equal(
            ExpressionOp.Constant,
            token.Operation
        );
        Assert.Equal(
            expected,
            token.Constant
        );
    }
}
