using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.State.Rules;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Constant folding has one home, the rule compiler: a constant expression lowers to the same compiled rule
/// whether a <c>.puck</c> source or a JSON document spells it, and costs what the literal of its value costs. The
/// transpiler substitutes a value only where no destination's kind could read it otherwise
/// (RuleCompiler.TryFoldContextFree), and
/// CompiledValueSource.FromExpression turns a program that folded to one constant, or that is one plain read, into
/// that literal or that read.</summary>
public class ConstantFoldLawTests {
    private const string State = """
        schema: "puck.world.definition.v1"
        documentId: "fold"

        let limit = 5
        let even = 6

        state {
          world {
            slot count = 0
            slot level = 0
            slot speed = 0.0
          }
        }

        """;

    private static (WorldDefinition Definition, JsonObject Json) Compile(string rules, string state = State) {
        var source = (state + rules);
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source);

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: compiled.Diagnostics.FormatReport(sourceText: source));

        return (Read(json: compiled.Json!), compiled.Json!);
    }
    private static WorldDefinition Read(JsonObject json) => JsonSerializer.Deserialize<WorldDefinition>(
        json: json.ToJsonString(),
        options: WorldJsonContext.Default.Options
    )!;
    // The same document with its first rule's first effect, or its gate, replaced by a JSON spelling.
    private static WorldDefinition Respell(JsonObject json, JsonObject? effect = null, JsonObject? gate = null) {
        var copy = json.DeepClone().AsObject();
        var rule = copy["rules"]![0]!.AsObject();

        if (effect is not null) { rule["effects"]![0] = effect; }
        if (gate is not null) { rule["gate"] = gate; }
        return Read(json: copy);
    }
    // A document's postfix program for an infix expression.
    private static JsonObject Program(string text) {
        Assert.True(condition: ExpressionSpelling.TryParse(error: out var error, program: out var program, text: text), userMessage: error);

        return ExpressionProgramJsonConverter.ToNode(program: program);
    }
    private static JsonObject CompareState(int value) => new() { ["$type"] = "compareState", ["state"] = "level", ["comparison"] = "Less", ["value"] = value };
    private static JsonObject SetState(string row, string expression) => new() {
        ["$type"] = "setState",
        ["state"] = row,
        ["expression"] = Program(text: expression),
    };
    private static (CompiledRule Rule, RuleCompileContext Context) Lower(WorldDefinition definition, int index = 0) {
        var context = WorldFactsCompiler.Context(definition: definition);

        return (RuleCompiler.Compile(context: context, rule: definition.Rules![index]), context);
    }
    private static CompiledValueSource Source(CompiledRule rule) => ((IValueSourcedEffect)rule.Effects[0]).Source;

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1024)]
    public void LongListFoldsReadFixedCellsOnceInOrder(int count) {
        var (definition, _) = Compile(rules: $$"""
            rule fold {
              local low = minimum(indices, i => foldCells[i])
              local high = maximum(indices, i => foldCells[i])
              local total = sum(indices, i => foldCells[i])
              local positive = count(indices, i => foldCells[i] > 0)
              speed = total
            }
            """, state: State + $$"""
            let indices = range(0, {{count}})
            state {
              world {
                table foldCells capacity({{count}}) = map(indices, i => (i % 7 - 3) * 0.25)
              }
            }
            """);
        var (rule, context) = Lower(definition);
        var host = new ArenaEffectHost(new StateArena(context.Catalog, definition.StateRaw, ArenaTime.Origin));
        var result = new RuleEvaluator(host).EvaluateBindings(rule);
        Assert.Equal(BindingsResult.Bound, result);
        var reference = Enumerable.Range(0, count).Select(static i => (i % 7 - 3) * 16384L).ToArray();

        Assert.Equal(new[] { reference.Min(), reference.Max(), reference.Sum(), reference.LongCount(static raw => raw > 0) }, host.Locals.ToArray());
        Assert.Equal(new long[] { 2L * count - 1, 2L * count - 1, 2L * count - 1, 4L * count - 1 },
            rule.Locals!.Select(static local => RuleWorkBudget.Steps(local.Expression.Tokens)));
    }

    [Fact]
    public void ALongFixedSumStillFaultsOnTheFirstOverflowingPrefix() {
        var (definition, _) = Compile(rules: """
            rule fold {
              local total = sum(range(0, 257), i => foldCells[i])
              speed = total
            }
            """, state: State + """
            state {
              world {
                table foldCells capacity(257) = map(range(0, 257), i => i == 0 ? 140737488355327.5 : i == 1 ? 1.0 : i == 2 ? -1.0 : 0.0)
              }
            }
            """);
        var (rule, context) = Lower(definition);
        var host = new ArenaEffectHost(new StateArena(context.Catalog, definition.StateRaw, ArenaTime.Origin));

        var result = new RuleEvaluator(host).EvaluateBindings(rule);
        Assert.Equal(BindingsResult.Faulted, result);
    }

    [InlineData("apply(x => x + 2, level)", "level + 2")]
    [InlineData("apply(increment, level)", "level + 1")]
    [InlineData("apply(shiftBy(count), level)", "level + count")]
    [InlineData("apply(abs, level)", "abs(level)")]
    [InlineData("apply(f: x => x + 2, x: level)", "level + 2")]
    [InlineData("applyPair((x, y) => x + y, level, count)", "level + count")]
    [InlineData("sum([-2, 3], abs) + level", "sum([-2, 3], item => abs(item)) + level")]
    [InlineData("invokeAt(level, 1)", "level + 7")]
    [Theory]
    public void RuleOperandsInlinePassedFunctions(string call, string expanded) {
        const string Functions = """
            function apply(f, x) = f(x)
            function applyPair(f, x, y) = f(x, y)
            function increment(x) = x + 1
            function shiftBy(amount) = x => x + amount
            let width = 7
            function addWidth(x) = x + width
            function invokeAt(x, width) = addWidth(x)

            """;

        var (_, expected) = Compile(rules: $"rule fold {{ speed = {expanded} }}", state: (State + Functions));
        var (_, actual) = Compile(rules: $"rule fold {{ speed = {call} }}", state: (State + Functions));

        Assert.True(condition: JsonNode.DeepEquals(node1: expected, node2: actual));
    }
    [Fact]
    public void CollectionCallbacksReadBuiltinNames() {
        var result = WorldSources.LowerClean(body: "_value: map([-2, 3], abs)");

        Assert.Equal("[2,3]", result["_value"]!.ToJsonString());
    }

    private static void AssertSame(WorldDefinition left, WorldDefinition right) {
        var (a, aContext) = Lower(definition: left);
        var (b, bContext) = Lower(definition: right);

        Assert.Equal(expected: a.CostBreakdown(context: aContext), actual: b.CostBreakdown(context: bContext));
        Assert.Equal(expected: a.Effects.Length, actual: b.Effects.Length);
        Assert.Equal(expected: Source(rule: a).IsLiteral, actual: Source(rule: b).IsLiteral);
        Assert.Equal(expected: Source(rule: a).RawValue, actual: Source(rule: b).RawValue);
        Assert.Equal(expected: a.Gate.Length, actual: b.Gate.Length);
        for (var index = 0; (index < a.Gate.Length); index++) {
            Assert.Equal(expected: a.Gate[index].Comparison, actual: b.Gate[index].Comparison);
            Assert.Equal(expected: a.Gate[index].LeftSource.IsOperand, actual: b.Gate[index].LeftSource.IsOperand);
            Assert.Equal(expected: a.Gate[index].RightSource.IsLiteral, actual: b.Gate[index].RightSource.IsLiteral);
            Assert.Equal(expected: a.Gate[index].RightSource.RawValue, actual: b.Gate[index].RightSource.RawValue);
        }
    }

    [Theory]
    [InlineData("count = toInt(0.5 + 0.5)", "toInt(0.5 + 0.5)", 1L)]
    [InlineData("count = toInt(2.5 * 2)", "toInt(2.5 * 2)", 5L)]
    // An Int quotient truncates; a Fixed one keeps its fraction.
    [InlineData("count = limit / 2", "5 / 2", 2L)]
    [InlineData("speed = limit / 2", "5 / 2", ((5L << 16) / 2L))]
    [InlineData("count = limit * 2 - 1", "5 * 2 - 1", 9L)]
    public void APuckAndAJsonSpellingOfOneConstantLowerToOneLiteral(string effect, string expression, long raw) {
        var (definition, json) = Compile(rules: $$"""
            rule fold {
              {{effect}}
            }
            """);
        var row = effect.Split(separator: ' ')[0];
        var respelled = Respell(effect: SetState(expression: expression, row: row), json: json);

        AssertSame(left: definition, right: respelled);
        Assert.True(condition: Source(rule: Lower(definition: definition).Rule).IsLiteral);
        Assert.Equal(expected: raw, actual: Source(rule: Lower(definition: definition).Rule).RawValue);
    }
    [Fact]
    public void AConstantSpellingCostsWhatItsLiteralCosts() {
        var (expression, _) = Compile(rules: """
            rule fold {
              count = limit * 2 - 1
            }
            """);
        var (literal, _) = Compile(rules: """
            rule fold {
              count = 9
            }
            """);

        AssertSame(left: expression, right: literal);
    }
    // A gate's constant side is a literal and a lone read is that read, so compareValue(level, 6 / 2) compiles and
    // prices as compareState(level, 3), and so does the folded source spelling.
    [Fact]
    public void AConstantComparandGatesLikeItsLiteral() {
        var (folded, json) = Compile(rules: """
            rule fold {
              when level < even / 2
              count += 1
            }
            """);
        var value = Respell(gate: new JsonObject { ["$type"] = "compareValue", ["comparison"] = "Less", ["left"] = Program(text: "level"), ["right"] = Program(text: "6 / 2") }, json: json);
        var state = Respell(gate: CompareState(value: 3), json: json);

        AssertSame(left: folded, right: value);
        AssertSame(left: state, right: value);
        Assert.True(condition: Lower(definition: value).Rule.Gate[0].LeftSource.IsOperand);
        Assert.True(condition: Lower(definition: value).Rule.Gate[0].RightSource.IsLiteral);
    }
    // An Int quotient a kind decides stays for the rule compiler, which still folds it at the comparison's kind.
    [Fact]
    public void AComparandAKindDecidesFoldsInTheRuleCompiler() {
        var (folded, json) = Compile(rules: """
            rule fold {
              when level < limit / 2
              count += 1
            }
            """);
        var state = Respell(gate: CompareState(value: 2), json: json);

        Assert.Equal(expected: "compareValue", actual: json["rules"]![0]!["gate"]!["$type"]!.GetValue<string>());
        AssertSame(left: folded, right: state);
    }
    // Expressions are eager, so a refusal in a choice's unselected arm is kept wherever the choice is spelled.
    [Fact]
    public void ARefusalInAnUnselectedArmIsKept() {
        var (definition, json) = Compile(rules: """
            rule fold {
              count = (1 == 1) ? 3 : (1 / 0)
            }
            """);
        var respelled = Respell(effect: SetState(expression: "(1 == 1) ? 3 : (1 / 0)", row: "count"), json: json);

        AssertSame(left: definition, right: respelled);
        Assert.True(condition: Source(rule: Lower(definition: definition).Rule).IsExpression);
    }
    // Written in place or read through a let, an expression has one value: the let carries its expression, and the
    // place it lands in gives it a kind, so both spellings fold through the rule compiler's one arithmetic. A row of
    // each kind is written both ways, and both agree on the value, on a fault, and on a refusal. A let whose real
    // arithmetic has no value (a zero divisor, a whole product beyond 64 bits) faults in the rule as the expression
    // written there does, and is refused only where something reads it as a real number.
    [Theory]
    [InlineData("1 / 0")]
    [InlineData("9223372036854775807 * 2")]
    [InlineData("(1 == 1) ? 3 : (1 / 0)")]
    [InlineData("7 / 2")]
    [InlineData("-7 / 2")]
    [InlineData("7 / -2")]
    [InlineData("-7 % 2")]
    [InlineData("7 % -2")]
    [InlineData("-7.5 % 2")]
    [InlineData("(7 / 2) * 2")]
    [InlineData("1 / 3 * 3")]
    [InlineData("7 / 2 > 3")]
    [InlineData("-(7 / 2)")]
    [InlineData("abs(-7 / 2)")]
    [InlineData("limit / 2 + even / 4")]
    [InlineData("140737488355327 + 1")]
    [InlineData("4611686018427387904 + 4611686018427387903")]
    [InlineData("-9223372036854775807 - 1")]
    [InlineData("0.5 * 4")]
    public void ALetAndTheExpressionWrittenInPlaceHaveOneValue(string expression) {
        foreach (var (row, kind) in ((string, CellKind)[])[("count", CellKind.Int), ("speed", CellKind.Fixed)]) {
            var inPlace = TryCompile(kind: kind, rules: $"rule fold {{\n  {row} = {expression}\n}}\n", state: State);
            var throughLet = TryCompile(kind: kind, rules: $"rule fold {{\n  {row} = folded\n}}\n", state: State + $"let folded = {expression}\n");
            var throughLets = TryCompile(kind: kind, rules: $"rule fold {{\n  {row} = twice\n}}\n", state: State + $"let folded = {expression}\nlet twice = folded\n");

            Assert.Equal(expected: inPlace, actual: throughLet);
            Assert.Equal(expected: inPlace, actual: throughLets);
        }
    }
    [Theory]
    [InlineData("count", CellKind.Int, 3L)]
    [InlineData("speed", CellKind.Fixed, (7L << 16) / 2L)]
    public void ALetQuotientTakesTheKindOfTheCellItLandsIn(string row, CellKind kind, long raw) {
        Assert.Equal(expected: (Refused: false, Value: (long?)raw), actual: TryCompile(kind: kind, rules: $"rule fold {{\n  {row} = half\n}}\n", state: State + "let half = 7 / 2\n"));
    }
    // A cell's initial value is a place of the cell's kind too, so a let quotient reads there as a rule writing the cell
    // reads it.
    [Theory]
    [InlineData("Int", "3")]
    [InlineData("Fixed", "3.5")]
    public void ALetQuotientInitializesACellInTheCellsKind(string kind, string value) {
        var direct = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: $$"""
            schema: "puck.world.definition.v1"
            documentId: "fold"

            let half = 7 / 2

            state {
              world {
                slot held: {{kind}} = half
                slot inPlace: {{kind}} = 7 / 2
              }
            }
            """);

        Assert.False(condition: direct.Diagnostics.HasErrors, userMessage: direct.Diagnostics.FormatReport(sourceText: ""));
        var rows = direct.Json!["state"]!["world"]!.AsArray();
        string Value(string name) => rows.Single(predicate: row => (row!["name"]!.GetValue<string>() == name))!["value"]!.ToJsonString().Trim('"');

        Assert.Equal(expected: value, actual: Value(name: "held"));
        Assert.Equal(expected: value, actual: Value(name: "inPlace"));
    }
    // A row that writes no kind infers one from its value, and holds the value it inferred from: a whole value infers
    // Int only where Int arithmetic gives it, so arithmetic an Int place reads otherwise infers Fixed. Written through
    // a let, the row is the same.
    [Theory]
    [InlineData("floor(-7 / 2)", "Fixed", "-4")]
    [InlineData("-7 / 2 * 2", "Fixed", "-7")]
    [InlineData("0.5 * 4", "Fixed", "2")]
    [InlineData("7 / 2 > 3", "Fixed", "1")]
    [InlineData("6 / 2", "Int", "3")]
    [InlineData("140737488355327 + 1", "Int", "140737488355328")]
    public void AnInferredKindHoldsTheValueItWasInferredFrom(string expression, string kind, string value) {
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: $$"""
            schema: "puck.world.definition.v1"
            documentId: "fold"

            let folded = {{expression}}

            state {
              world {
                slot inPlace = {{expression}}
                slot throughLet = folded
              }
            }
            """);

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: compiled.Diagnostics.FormatReport(sourceText: ""));
        foreach (var row in compiled.Json!["state"]!["world"]!.AsArray()) {
            Assert.Equal(expected: kind, actual: row!["kind"]!.GetValue<string>());
            Assert.Equal(expected: value, actual: row["value"]!.ToJsonString().Trim('"'));
        }
    }
    // A let with no real value is no error until something reads it, and a place of a kind reads it in that kind, as
    // it reads the expression written there.
    [Fact]
    public void ALetWithNoRealValueIsRefusedWhereItIsRead() {
        // The lines the errors stand on; the body is line 9.
        static int[] Errors(string body) => [.. WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: $$"""
            schema: "puck.world.definition.v1"
            documentId: "fold"

            let bad = 1 / 0
            let twice = bad * 2

            state {
              world {
                {{body}}
              }
            }
            """).Diagnostics.Where(predicate: static diagnostic => (diagnostic.Severity == Puck.Transpiler.Diagnostics.DiagnosticSeverity.Error)).Select(selector: static error => error.Span.Line)];

        Assert.Empty(collection: Errors(body: "slot count = 0"));
        Assert.Equal(expected: [9], actual: Errors(body: "table t capacity(twice) = [1]"));
        Assert.Equal(expected: [9], actual: Errors(body: "slot n: Int = twice"));
    }
    // What a document compiles to where a rule writes `expression`: refused, a fault (null), or the raw value.
    private static (bool Refused, long? Value) TryCompile(string rules, string state, CellKind kind) {
        var source = (state + rules);
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source);

        if (compiled.Diagnostics.HasErrors) { return (true, null); }
        var definition = Read(json: compiled.Json!);
        CompiledRule rule;
        try {
            rule = Lower(definition: definition).Rule;
        } catch (RuleException) {
            return (true, null);
        }
        var written = Source(rule: rule);

        return (false, (written.IsLiteral ? written.RawValue
            : (RuleExpressions.EvaluateDetached(kind: kind, program: written.Expression!, reader: null).TryFinite(raw: out var raw) ? raw : null)));
    }
    [Fact]
    public void AConstantLocalReadsAsItsLiteral() {
        var (definition, _) = Compile(rules: """
            rule fold {
              local k = limit * 2
              count = k + 1
            }
            """);
        var source = Source(rule: Lower(definition: definition).Rule);

        Assert.True(condition: source.IsLiteral);
        Assert.Equal(expected: 11L, actual: source.RawValue);
    }
    [Fact]
    public void AnIfConstantsDecideIsTheBranchItChooses() {
        var (_, json) = Compile(rules: """
            rule fold {
              when limit > 3
              if limit > 3 {
                count = 1
              } else {
                level = 1
              }
            }
            """);
        var rule = json["rules"]![0]!.AsObject();

        Assert.False(condition: rule.ContainsKey(propertyName: "gate"));
        Assert.Equal(expected: "setState", actual: rule["effects"]![0]!["$type"]!.GetValue<string>());
        Assert.Equal(expected: "count", actual: rule["effects"]![0]!["state"]!.GetValue<string>());
        Assert.Single(collection: rule["effects"]!.AsArray());
    }
    // A family a template declares registers as the same lines written in place do, whether the template is called
    // among the document's statements or inside a state section.
    [InlineData("""
        template seats(n) {
          state {
            world {
              slot score[n] = 0
            }
          }
        }

        seats(3)
        """)]
    [InlineData("""
        template seats(n) {
          slot score[n] = 0
        }

        state {
          world {
            seats(3)
          }
        }
        """)]
    [Theory]
    public void AFamilyATemplateDeclaresIsRegistered(string declaration) {
        var (_, json) = Compile(rules: """

            rule fold {
              score[2] += 1
            }
            """, state: $$"""
            schema: "puck.world.definition.v1"
            documentId: "fold"

            {{declaration}}
            """);

        Assert.Contains(collection: json["state"]!["families"]!.AsArray(), filter: static family => (family!["name"]!.GetValue<string>() == "score"));
        Assert.NotEqual(expected: "score", actual: json["rules"]![0]!["effects"]![0]!["state"]!.GetValue<string>());
    }
}
