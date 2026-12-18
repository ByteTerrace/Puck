using System.Text.Json.Nodes;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Parsing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class ProductionLoweringTests {
    private static JsonObject Lower(string source) => WorldCompileSession.Shared.Compile(source: source).RequireJson();

    [Fact]
    public void CancellationStopsLoweringBeforeExpansion() {
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(testCode: () => WorldCompileSession.Shared.Compile(
            cancellationToken: cancellation.Token,
            source: "_value: range(0, 1000)"
        ));
    }
    [InlineData("placements { placement \"p\" { prototype: x position [d, 0, 0] } }\nrule \"r\" { scheduleState(state: x, expression: 1, delaySeconds: d) }")]
    [InlineData("rule \"r\" { scheduleState(state: x, expression: 1, delaySeconds: d) }\nplacements { placement \"p\" { prototype: x position [d, 0, 0] } }")]
    [Theory]
    public void ConstantUnitsAreCheckedAtEveryDestination(string body) {
        var result = WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: ("let d = 1m\n" + body)
        );

        Assert.Single(
            collection: result.Diagnostics,
            predicate: d => (d.Code == PuckDiagnosticCodes.UnitNotAdmitted)
        );
    }
    [InlineData("floorModulo(9007199254740993, 2)", "1")]
    [InlineData("floorDivide(-9007199254740993, 2)", "-4503599627370497")]
    [InlineData("power(2, 62)", "4611686018427387904")]
    [InlineData("power(2, -1)", "0.5")]
    [InlineData("logarithm(8, 2)", "3")]
    [InlineData("modularPower(2, 10, 1000)", "24")]
    [InlineData("modularInverse(3, 7)", "5")]
    [InlineData("pairX(extendedGreatestCommonDivisor(240, 46))", "-9")]
    [InlineData("pairY(extendedGreatestCommonDivisor(240, 46))", "47")]
    [InlineData("9007199254740993 % 2", "1")]
    [InlineData("9007199254740993 + 2", "9007199254740995")]
    [InlineData("9007199254740993 > 9007199254740992", "1")]
    [InlineData("minimum(9007199254740993, 9007199254740995)", "9007199254740993")]
    [InlineData("round(9007199254740993)", "9007199254740993")]
    [InlineData("sort([9007199254740993, 9007199254740992])", "[9007199254740992,9007199254740993]")]
    [InlineData("distinct([9007199254740993, 9007199254740992, 9007199254740993])", "[9007199254740993,9007199254740992]")]
    [InlineData("distinct([{a:1,b:2}, {b:2,a:1}, {a:2,b:1}])", "[{\"a\":1,\"b\":2},{\"a\":2,\"b\":1}]")]
    [Theory]
    public void ExactNumbersAndStructuralCollections(string expression, string expected) {
        Assert.True(condition: JsonNode.DeepEquals(
            node1: JsonNode.Parse(expected),
            node2: Lower(source: $"_value: {expression}")["_value"]
        ));
    }
    [Fact]
    public void ExcessiveNestingIsRefusedBeforeRecursiveParsing() {
        var result = PuckParser.ParseDocumentWithDiagnostics(((("_value: " + new string(
            c: '[',
            count: 10000
        )) + "0") + new string(
            c: ']',
            count: 10000
        )));

        Assert.Contains(
            collection: result.Diagnostics,
            filter: d => (d.Code == PuckDiagnosticCodes.EvaluationLimit)
        );
    }
    [Fact]
    public void FailedConvenienceCompilationCannotEmitPartialData() {
        Assert.Throws<InvalidOperationException>(testCode: () => WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: "missing()"
        ).RequireJson());
    }
    [Fact]
    public void FormatterPreservesRawAndInterpolatedLiteralValues() {
        const string Source = "_value: \"\"\"a:     b\n  indent\n\n{}[]\"\"\"\n_other: $\"\"\"a  {1+2}\n   b\"\"\"";
        var formatted = PuckFormat.Format(source: Source);

        Assert.Equal(
            expected: formatted,
            actual: PuckFormat.Format(source: formatted)
        );
        Assert.True(condition: JsonNode.DeepEquals(
            node1: Lower(source: Source),
            node2: Lower(source: formatted)
        ));
    }
    [InlineData("_value: clamp(1, 5, 2)")]
    [InlineData("_value: squareRoot(-1)")]
    [InlineData("_value: power(0, -1)")]
    [InlineData("_value: power(2, 63)")]
    [InlineData("_value: logarithm(8, 1)")]
    [InlineData("_value: modularPower(2, 3, 0)")]
    [InlineData("_value: modularInverse(4, 8)")]
    [InlineData("_value: floorDivide(1, 0)")]
    [InlineData("_value: 1e999")]
    [InlineData("let a = b\nlet b = a\n_value: a")]
    [InlineData("let a = 1\nlet a = 2\n_value: a")]
    [InlineData("missing()")]
    [InlineData("template make(v) { _value: v }\nmake()")]
    [InlineData("template make(v) { _value: v }\nmake(1, 2)")]
    [InlineData("template make() { make() }\nmake()")]
    [InlineData("_value: range(0, 1000001)")]
    [InlineData("_value: range(-9223372036854775808, 9223372036854775807)")]
    [Theory]
    public void InvalidOrUnboundedInputHasLocatedDiagnostic(string source) {
        var parsed = WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: source
        );

        Assert.True(condition: parsed.Diagnostics.HasErrors);
        Assert.All(
            collection: parsed.Diagnostics.Where(predicate: d => (d.Severity == DiagnosticSeverity.Error)),
            action: d => Assert.True(condition: (d.Span.Line > 0))
        );
    }
    // A copy of a bound value charges every node it copies, so a short source that copies one value many times spends the
    // work its output costs, and a copy past what the budget has left is refused. Proved in two halves of a few thousand
    // nodes: the compile charges each copy its size, and the budget refuses a copy it has no room for. A document copied
    // past WorkLimit itself builds every copy the budget admits before the refusal, 64 million nodes and about 4.5 GB,
    // since an owned copy is a JSON node of its own (the shared, immutable values that would avoid it are the compiler's
    // to adopt, not this law's).
    [Fact]
    public void RepeatedCopiesCannotBypassTheWorkBudget() {
        const int Length = 1000;
        const int Copies = 200;
        var cancellation = TestContext.Current.CancellationToken;
        var once = new WorldCompileSession().Compile(cancellationToken: cancellation, source: $"let a = range(0, {Length})\n_value: map(range(0, 1), i => a)");
        var repeated = new WorldCompileSession().Compile(cancellationToken: cancellation, source: $"let a = range(0, {Length})\n_value: map(range(0, {Copies}), i => a)");

        Assert.True(condition: repeated.Success, userMessage: repeated.Diagnostics.FormatReport(filePath: "copies.puck"));
        // Each further copy charges its array and every element in it.
        Assert.True(
            condition: ((repeated.EvaluationWork - once.EvaluationWork) >= ((Copies - 1) * (Length + 1L))),
            userMessage: $"{Copies} copies charged {repeated.EvaluationWork} work; one charged {once.EvaluationWork}"
        );

        var budget = new Puck.Transpiler.Lowering.DocumentEvaluationBudget();
        var value = repeated.RequireJson()["_value"]![0]!;

        budget.Spend(count: (Puck.Transpiler.Lowering.DocumentEvaluationBudget.WorkLimit - Length), span: default);

        var refusal = Assert.Throws<Puck.Transpiler.Lowering.DocumentEvaluationException>(testCode: () => budget.Copy(span: default, value: value));

        Assert.Equal(expected: PuckDiagnosticCodes.EvaluationLimit, actual: refusal.Code);
    }
    [Fact]
    public void TemplateArgumentsCaptureEachCallerIteration() {
        var json = Lower(source: "template make(v) { _rows [v + 1] }\nfor i in [4,9] { make(i) }");

        Assert.True(condition: JsonNode.DeepEquals(
            node1: JsonNode.Parse("[5,10]"),
            node2: json["_rows"]
        ));
    }
    [Fact]
    public void TemplateParametersCannotRebindDocumentConstants() {
        var json = Lower(source: "let seed = 3\nlet copy = seed\ntemplate make(seed, next = seed + 1) { _first: copy\n_second: next }\nmake(7)");

        Assert.Equal(
            expected: 3L,
            actual: json["_first"]!.GetValue<long>()
        );
        Assert.Equal(
            expected: 8L,
            actual: json["_second"]!.GetValue<long>()
        );
    }
}
