using System.Text.Json;
using Puck.State.Rules;
using Puck.World.Transpiler.Decompiler;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>The rule compiler places a rule's bound reads (RuleCompiler.Placement.cs): a <c>local</c> or a <c>let</c>
/// over one read that answers the same wherever it is read is written in place, or read from one slot where that costs
/// less, by one price, so the two spellings compile to one program. Each law compiles a <c>.puck</c> source and fires
/// its rules once against the document's seeded arena, so it judges evaluated state: a local's value is the one taken
/// at its setup, through every arm an effect writes, and a local that cannot be read stops the rule before any
/// effect.</summary>
public class RulePlacementLawTests {
    private static WorldDefinition Compile(string source) {
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source);

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: compiled.Diagnostics.FormatReport(sourceText: source));

        return JsonSerializer.Deserialize<WorldDefinition>(json: compiled.Json!.ToJsonString(), options: WorldJsonContext.Default.Options)!;
    }
    // The document's rules compiled as a running World compiles them, fired once over its seeded arena.
    private static (StateArena Arena, CompiledRule[] Rules) Fire(string source) {
        var definition = Compile(source: source);

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: definition, reason: out var reason), userMessage: reason);

        var (rules, _) = WorldFactsCompiler.CompileDocument(definition: definition);
        var arena = WorldSlotLanes.Seeded(definition: definition);

        _ = new RuleEvaluator(host: new ArenaEffectHost(arena: arena)).Evaluate(latch: new RuleLatch(), rules: rules, stepTicks: 1UL);

        return (arena, rules);
    }
    private static long Read(StateArena arena, string row, string? key = null) {
        Assert.True(condition: arena.Catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: row), userMessage: row);
        Assert.True(condition: arena.Catalog.Keys.TryResolve(key: out var cell, name: CellName.Parse(candidate: (key ?? StateRow.SlotKey.Value))), userMessage: key);

        return (arena.TryRead(key: cell, rowOrdinal: handle.Ordinal, value: out var value) ? value.AsInt : 0L);
    }
    // Why the document is refused, by the language or by the rule compiler the validator runs.
    private static string Refusal(string source) {
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source);

        if (compiled.Diagnostics.HasErrors) {
            return compiled.Diagnostics.FormatReport(sourceText: source);
        }

        var definition = JsonSerializer.Deserialize<WorldDefinition>(json: compiled.Json!.ToJsonString(), options: WorldJsonContext.Default.Options)!;

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: definition, reason: out var reason));

        return reason;
    }
    private static IEnumerable<CompiledExpressionToken> Tokens(CompiledProgram program) {
        foreach (var token in program.Tokens) {
            yield return token;
            if (token.Fold is { } fold) {
                foreach (var inner in Tokens(program: fold.Body)) { yield return inner; }
            }
        }
    }
    private static CompiledProgram Program(CompiledRule rule, int effect = 0) => ((IValueSourcedEffect)rule.Effects[effect]).Source.Expression!;

    private const string Header = """
        schema: "puck.world.definition.v1"
        documentId: "locals"

        """;

    [Fact]
    public void ATransactionFailureArmWritingTheCellKeepsTheLocal() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                slot src = 2
                slot zero = 0
                slot attempt = 0
                slot result = 0
              }
            }
            rule "r" {
              local before = src
              transaction {
                attempt = 1 / zero
              } onFailure {
                src = 9
              }
              result = before
            }
            """);

        Assert.Single(collection: rules[0].Locals!);
        Assert.Equal(expected: 9L, actual: Read(arena: arena, row: "src"));
        Assert.Equal(expected: 2L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void AFamilySelectorAnEffectWritesKeepsTheLocal() {
        var (arena, _) = Fire(source: Header + """
            state {
              world {
                slot selector = 0
                table src[2] as i { cell = i + 7 }
                slot result = 0
              }
            }
            rule "r" {
              local saved = src[selector]["cell"]
              selector = 1
              result = saved
            }
            """);

        Assert.Equal(expected: 7L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void ABoardDerivedFromAWrittenRowKeepsTheLocal() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                table tokens { piece = 0 }
                table codes { piece = 7 }
                grid board dimensions(width: 2, depth: 1) inverse(tokens: tokens, codes: codes)
                slot result = 0
              }
            }
            rule "r" {
              local saved = board["0"]
              codes.piece = 9
              result = saved
            }
            """);

        Assert.Single(collection: rules[0].Locals!);
        Assert.Equal(expected: 9L, actual: Read(arena: arena, row: "board", key: "0"));
        Assert.Equal(expected: 7L, actual: Read(arena: arena, row: "result"));
    }

    [Theory]
    [InlineData("result = saved ?? 99")]
    [InlineData("when (saved ?? 99) == 99")]
    [InlineData("result = 99\n  when isAbsent(saved)")]
    public void AnAbsentFamilyMemberStopsTheRuleBeforeItsEffects(string use) {
        var (arena, _) = Fire(source: Header + $$"""
            state {
              world {
                slot selector = 2
                table src[1] { cell = 7 }
                slot before = 0
                slot result = 0
              }
            }
            rule "r" {
              local saved = src[selector]["cell"]
              before = 1
              {{use}}
            }
            """);

        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "before"));
        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void AnAbsentLocalNeverRedirectsADestinationKey() {
        var (arena, _) = Fire(source: Header + """
            state {
              world {
                slot selector = 2
                table src[1] { cell = 7 }
                slot before = 0
                table result { "1" = 0 }
              }
            }
            rule "r" {
              local saved = src[selector].cell
              before = 1
              result[saved ?? 1] = 99
            }
            """);

        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "before"));
        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "result", key: "1"));
    }

    [Fact]
    public void AFaultingKeyStopsTheRuleWhereverTheLocalIsRead() {
        var (arena, _) = Fire(source: Header + """
            state {
              world {
                slot numerator = 1
                slot divisor = 0
                table src[1] { cell = 7 }
                slot before = 0
                slot result = 0
              }
            }
            rule "r" {
              local saved = src[numerator / divisor]["cell"]
              before = 1
              if divisor != 0 {
                result = saved
              }
            }
            """);

        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "before"));
    }

    [Fact]
    public void AnUnheldCellReadThroughALocalAnswersZeroUnderAFallback() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                table stations { near = 0, far = 0 }
                table box capacity(2) { near = 3 }
              }
            }
            rule "r" {
              forEach: stations
              local saved = box[$each]
              stations[$each] = (saved ?? 99) + 1
            }
            """);

        Assert.Empty(collection: (rules[0].Locals ?? []));
        Assert.Equal(expected: 4L, actual: Read(arena: arena, row: "stations", key: "near"));
        Assert.Equal(expected: 1L, actual: Read(arena: arena, row: "stations", key: "far"));
    }

    [Fact]
    public void AFoldBinderNamedLikeTheLocalsRowIsNotCaptured() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                slot src = 2
                table items { item = 5 }
                slot result = 0
              }
            }
            rule "r" {
              local saved = src
              result = sum(items, src => saved + src)
            }
            """);

        Assert.Empty(collection: (rules[0].Locals ?? []));
        Assert.Equal(expected: 7L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void ACompileTimeLoopNamedLikeTheLocalsRowIsNotCaptured() {
        var (arena, _) = Fire(source: Header + """
            state {
              world {
                slot src = 2
                slot result = 0
              }
            }
            rule "r" {
              local saved = src
              for src in [5] {
                result = saved + src
              }
            }
            """);

        Assert.Equal(expected: 7L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void AnInheritedGateReadsTheLocalItsBlockDeclares() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                slot src = 2
                slot result = 0
              }
            }
            rules outer {
              local saved = src
              when saved == 2
              rule "inner" {
                result = 1
              }
            }
            """);

        Assert.Empty(collection: (rules[0].Locals ?? []));
        Assert.Equal(expected: 1L, actual: Read(arena: arena, row: "result"));
    }

    [Theory]
    [InlineData("local a = b\n  local b = src\n  result = a", "PUCK146")]
    [InlineData("local missing = unknownRow\n  result = 1", "unknownRow")]
    [InlineData("locals [\n    {\n      name: \"saved\"\n      kind: Bool\n      expression: src\n    }\n  ]\n  result = saved", "a local value is int or fixed")]
    public void EveryAuthoredLocalIsCheckedBeforeAnyIsWrittenInPlace(string body, string reason) {
        var refusal = Refusal(source: Header + $$"""
            state {
              world {
                slot src = 1
                slot result = 0
              }
            }
            rule "r" {
              {{body}}
            }
            """);

        Assert.Contains(expectedSubstring: reason, actualString: refusal);
    }

    [Fact]
    public void AKeyedLocalReadInEveryFoldMemberKeepsItsSlot() {
        var (_, rules) = Fire(source: Header + """
            state {
              world {
                table stations { near = 0, far = 0 }
                table box { near = 3, far = 5 }
                table items { a = 1, b = 2, c = 3 }
              }
            }
            rule "r" {
              forEach: stations
              local saved = box[$each]
              stations[$each] = sum(items, item => saved * item)
            }
            """);

        Assert.Single(collection: rules[0].Locals!);
    }

    [Fact]
    public void AKeyedLocalReadOnceIsWrittenInPlace() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                table stations { near = 0, far = 0 }
                table box { near = 3, far = 5 }
              }
            }
            rule "r" {
              forEach: stations
              local saved = box[$each]
              stations[$each] = saved + 1
            }
            """);

        Assert.Empty(collection: (rules[0].Locals ?? []));
        Assert.Equal(expected: 4L, actual: Read(arena: arena, row: "stations", key: "near"));
        Assert.Equal(expected: 6L, actual: Read(arena: arena, row: "stations", key: "far"));
    }

    // A read of a family member by a key it computes selects the member, resolves the integer the key computes to its
    // interned key, and finds that key through the key table and the row's slot map.
    [Fact]
    public void AComputedKeyOfAFamilyMemberCountsEveryLookupOnItsPath() {
        var (_, rules) = Fire(source: Header + """
            state {
              world {
                slot selector = 0
                table cells[1] { "0" = 7 }
                slot key = 0
                slot result = 0
              }
            }
            rule "r" {
              result = cells[selector][key] + 1
            }
            """);
        var read = Tokens(program: Program(rule: rules[0])).Select(selector: static token => token.Operand).OfType<StateCellOperand>().Single(predicate: static cell => cell.RowFrom is not null);

        Assert.Equal(expected: 4, actual: read.AddressLookups);
    }

    // The document's rules as a running World compiles them, printed by structure (CompiledRuleText) and priced.
    private static (string[] Rules, RuleCost[] Prices) Compiled(string source) {
        var definition = Compile(source: source);
        var context = WorldFactsCompiler.Context(definition: definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(context: context, definition: definition);

        return ([.. rules.Select(selector: CompiledRuleText.Of)], [.. rules.Select(selector: rule => rule.CostBreakdown(context: context))]);
    }
    // Two spellings of one meaning compile to one program at one price.
    private static void CompileAlike(string left, string right) {
        var a = Compiled(source: left);
        var b = Compiled(source: right);

        Assert.Equal(expected: a.Rules, actual: b.Rules);
        Assert.Equal(expected: a.Prices, actual: b.Prices);
    }

    [Theory]
    [InlineData("cells.b = 9")]
    [InlineData("scheduleState(state: cells, key: b, delaySeconds: 1)")]
    public void AWriteThatCanEvictTheSavedCellKeepsTheLocal(string write) {
        var (arena, rules) = Fire(source: Header + $$"""
            state {
              world {
                table cells capacity(1) evicts { a = 7 }
                slot result = 0
              }
            }
            rule "r" {
              local saved = cells.a
              {{write}}
              result = saved
            }
            """);

        Assert.Single(collection: rules[0].Locals!);
        Assert.Equal(expected: 7L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void AnExplicitLocalKindSurvivesProjectionSoAFaultStaysAFault() {
        const string Source = Header + """
            state {
              world {
                slot src = 140737488355328
                slot result = 0
              }
            }
            rule "r" {
              locals [
                { name: "saved", kind: Fixed, expression: src }
              ]
              result = 1
            }
            """;
        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: Source);

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: compiled.Diagnostics.FormatReport(sourceText: Source));

        var printed = WorldDecompiler.Decompile(root: compiled.Json!);
        var (arena, rules) = Fire(source: printed);

        Assert.Equal(expected: CellKind.Fixed, actual: rules[0].Locals!.Single().Kind);
        Assert.Equal(expected: 0L, actual: Read(arena: arena, row: "result"));
    }

    [Fact]
    public void AnAliasChainCompilesAsTheNestedLet() => CompileAlike(
        left: Header + """
            state { world { slot src = 2
              slot result = 0 } }
            rule "r" {
              local first = src
              local second = first
              result = second
            }
            """,
        right: Header + """
            state { world { slot src = 2
              slot result = 0 } }
            rule "r" {
              result = let first = src in let second = first in second
            }
            """);

    [Fact]
    public void EachBoundReadIsPlacedByItsOwnPrice() {
        const string State = """
            state {
              world {
                table driver { a = 1 }
                table cheap { a = 2 }
                table expensive { a = 3 }
                table items capacity(32) { i = 5 }
                table outputA { a = 0 }
                table outputB { a = 0 }
              }
            }
            """;

        CompileAlike(
            left: Header + State + """
                rule "r" {
                  forEach: driver
                  local a = cheap[$each]
                  local b = expensive[$each]
                  outputA[$each] = a
                  outputB[$each] = sum(items, item => b * item)
                }
                """,
            right: Header + State + """
                rule "r" {
                  forEach: driver
                  local b = expensive[$each]
                  outputA[$each] = cheap[$each]
                  outputB[$each] = sum(items, item => b * item)
                }
                """);
    }

    [Theory]
    [InlineData("local m = box[$each]\n  stations[$each] = sum(items, item => m * item)", "stations[$each] = let m = box[$each] in sum(items, item => m * item)")]
    [InlineData("local m = box[$each]\n  stations[$each] = m > 3 ? m : 1", "stations[$each] = let m = box[$each] in (m > 3 ? m : 1)")]
    [InlineData("local m = box.near\n  stations[$each] = m * m + m", "stations[$each] = let m = box.near in m * m + m")]
    public void ALocalAndALetOverOneReadCompileAlike(string local, string let) {
        const string State = """
            state {
              world {
                table stations { near = 0, far = 0 }
                table box { near = 3, far = 5 }
                table items { a = 1, b = 2, c = 3 }
              }
            }
            """;

        CompileAlike(
            left: Header + State + $$"""
                rule "r" {
                  forEach: stations
                  {{local}}
                }
                """,
            right: Header + State + $$"""
                rule "r" {
                  forEach: stations
                  {{let}}
                }
                """);
    }

    [Fact]
    public void ALetReadInEveryFoldMemberIsReadOnceAndAnswersItsCell() {
        var (arena, rules) = Fire(source: Header + """
            state {
              world {
                table stations { near = 0, far = 0 }
                table box { near = 3, far = 5 }
                table items { a = 1, b = 2, c = 3 }
              }
            }
            rule "r" {
              forEach: stations
              stations[$each] = let m = box[$each] in sum(items, item => m * item)
            }
            """);

        Assert.Single(collection: rules[0].Locals!);
        Assert.Equal(expected: 18L, actual: Read(arena: arena, row: "stations", key: "near"));
        Assert.Equal(expected: 30L, actual: Read(arena: arena, row: "stations", key: "far"));
    }

    // A key's own program resolves a let through its lexical scope, so a let read there keeps its binding and still
    // answers its read.
    [Fact]
    public void ALetReadInsideAComputedKeyKeepsItsBinding() {
        var (arena, _) = Fire(source: Header + """
            state {
              world {
                slot selector = 1
                table cells { "0" = 7, "1" = 8 }
                slot result = 0
              }
            }
            rule "r" {
              result = let k = selector in cells[k] + k
            }
            """);

        Assert.Equal(expected: 9L, actual: Read(arena: arena, row: "result"));
    }

    [Theory]
    [InlineData("result = src > 0 ? 1 : 2", "result = src > 1 ? 1 : 2")]
    [InlineData("if src > 0 {\n    result = 1\n  }", "if src > 1 {\n    result = 1\n  }")]
    public void TheComparatorTellsConditionsApart(string left, string right) {
        const string State = """
            state {
              world {
                slot src = 1
                slot result = 0
              }
            }
            """;
        var a = Compiled(source: Header + State + $$"""
            rule "r" {
              {{left}}
            }
            """);
        var b = Compiled(source: Header + State + $$"""
            rule "r" {
              {{right}}
            }
            """);

        Assert.NotEqual(expected: a.Rules, actual: b.Rules);
    }

    // An extension that declares the local it reads sees it in its one call; one that reads a local it did not declare
    // is refused rather than handed a layout its declaration never saw.
    private sealed class LocalReadingExtension(bool declares) : RuleExtension {
        public int Calls { get; private set; }

        public override void Declare(CompiledRule asWritten, RuleCompileContext context, RuleExtensionNeeds needs) {
            if (declares) {
                needs.AddLocal(name: asWritten.Locals!.Single().Name);
            }
        }
        public override CompiledRule Extend(CompiledRule placed, RuleCompileContext context) {
            Calls++;
            Assert.Equal(expected: (declares ? 1 : 0), actual: (placed.Locals ?? []).Length);

            return placed;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnExtensionIsCompiledOnceOverTheLayoutItDeclared(bool declares) {
        var definition = Compile(source: Header + """
            state {
              world {
                slot src = 2
                slot result = 0
              }
            }
            rule "r" {
              local saved = src
              result = saved
            }
            """);
        var context = WorldFactsCompiler.Context(definition: definition);
        var extension = new LocalReadingExtension(declares: declares);

        _ = RuleCompiler.Compile(context: context, extension: extension, rule: definition.Rules![0]);

        Assert.Equal(expected: 1, actual: extension.Calls);
    }

    // A zone selection resolves before the gate, so its index's program and the member pick are priced with the check
    // whether or not a local holds the index.
    [Theory]
    [InlineData("local index = selector\n  local saved = $zones[index + 0][\"a\"]\n  result = saved")]
    [InlineData("result = $zones[selector + 0][\"a\"]")]
    public void ALiveRowIsPricedWhereItIsSelectedBeforeTheGate(string body) {
        var definition = Compile(source: Header + $$"""
            state {
              world {
                table cards { a = 1 }
                pile pocket of cards capacity(1) { a }
                slot selector = 0
                slot result = 0
              }
            }
            rule "r" {
              zones [pocket]
              {{body}}
            }
            """);
        var context = WorldFactsCompiler.Context(definition: definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(context: context, definition: definition);
        var rule = rules[0];
        var selection = rule.Zones!.References.Single().ResolveCost(context: context).Units;
        var locals = (rule.Locals ?? []).Where(predicate: (_, ordinal) => !rule.IsDeferred(ordinal: ordinal)).Sum(selector: local => RuleWorkBudget.ExpressionCost(context: context, kind: local.Kind, tokens: local.Expression).Units);

        Assert.True(condition: (selection > 1L));
        Assert.Equal(expected: (1L + RuleWorkBudget.GateCost(context: context, tokens: rule.Gate).Units + locals + selection), actual: rule.CostBreakdown(context: context).Check.Units);
    }

    // A clock row's cells are read through their traits, never a planned slot, and a lattice's cells by position, which
    // the key-to-slot map does not hold; only a plain row's literal read is planned.
    [Fact]
    public void ALiteralReadIsPricedByThePathTheArenaTakes() {
        var (_, clocked) = Fire(source: Header + """
            state { world [
              { name: "timer", kind: "Int", value: 2, advance { perSecondNumerator: 1, perSecondDenominator: 1 } }
              { name: "plain", kind: "Int", value: 3 }
              { name: "result", kind: "Int", value: 0 }
            ] }
            rule "r" {
              result = timer + plain
            }
            """);
        var (_, gridded) = Fire(source: Header + """
            state { world {
              grid board dimensions(width: 2, depth: 1) { "0" = 7 }
              slot result = 0
            } }
            rule "r" {
              result = board["0"] + 1
            }
            """);

        Assert.Equal(expected: [2, 0], actual: Tokens(program: Program(rule: clocked[0])).Select(selector: static token => token.Operand).OfType<StateCellOperand>().Select(selector: static read => read.AddressLookups));
        Assert.Equal(expected: [3], actual: Tokens(program: Program(rule: gridded[0])).Select(selector: static token => token.Operand).OfType<StateCellOperand>().Select(selector: static read => read.AddressLookups));
    }
}
