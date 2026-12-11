using System.Text.Json;
using Puck.Maths;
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

        return (arena.TryRead(key: cell, rowOrdinal: handle.Ordinal, value: out var value) ? value.Raw : 0L);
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
    private static IRuleOperand Operand(CompiledRule rule) {
        var source = ((IValueSourcedEffect)rule.Effects[0]).Source;
        return source.Operand ?? source.Expression!.Tokens[^1].Operand!;
    }

    private const string Header = """
        schema: "puck.world.definition.v1"
        documentId: "locals"

        """;

    [Theory]
    [InlineData("ring", "symmetry(ring, nodes.a)")]
    [InlineData("reflect", "symmetry(reflect, cell, mirrors.m, nodes)[\"a\"]")]
    [InlineData("orthogonal", "symmetry(orthogonal, cell, mirrors.m, nodes)[\"a\"]")]
    [InlineData("innerProduct", "symmetry(innerProduct, cell, mirrors.m, nodes)[\"a\"]")]
    public void ASymmetryReadKeepsItsKeyedCellAddresses(string function, string expression) {
        var (arena, _) = Fire(Header + $$"""
            state { world {
              table nodes { a = 5 }
              table mirrors { m = 2 }
              slot result = 99
            } }
            rule r { result = {{expression}} }
            """);

        var expected = function switch {
            "ring" => SymmetryLattice.Ring(5),
            "reflect" => SymmetryLattice.Reflect(mirror: 2, node: 5),
            "orthogonal" => SymmetryLattice.AreOrthogonal(5, 2) ? 1 : 0,
            _ => SymmetryLattice.InnerProduct(5, 2),
        };
        Assert.Equal((long)expected, Read(arena, "result"));
    }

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

    private sealed class LocalReadingExtension : RuleExtension {
        private int m_ordinal;

        public override void Declare(CompiledRule asWritten, RuleCompileContext context) {
            m_ordinal = ReadSlot(asWritten, context).Ordinal;
        }
        public override CompiledRule Extend(CompiledRule placed, RuleCompileContext context, RuleExtensionNeeds needs) {
            var read = ReadSlot(placed, context);
            var write = (WriteEffect)placed.Effects[0];
            var retained = CompiledProgram.Create([new CompiledExpressionToken(ExpressionOp.Operand,
                Operand: new LocalOperand(m_ordinal, read.Name, read.ValueKind, read.Source))]);
            var copy = new WriteEffect(write.RowOrdinal, write.Key, write.KeyFrom, StateWriteKind.Set,
                CompiledValueSource.FromExpression(retained, CellKind.Int), null, "extension copy");
            needs.AddEffects([copy]);

            return placed with { Effects = [copy] };
        }

        private static LocalOperand ReadSlot(CompiledRule rule, RuleCompileContext context) =>
            Assert.IsType<LocalOperand>(RuleCompiler.CompileExpression(ExpressionProgram.Parse("$local:kept"),
                CellKind.Int, rule.Name, "extension", context).Tokens[0].Operand);
    }

    [Fact]
    public void AnExtensionReadsTheOrdinalItSawWhenDeclaring() {
        var definition = Compile(source: Header + """
            state { world { slot src = 2
              slot input = 7
              slot result = 0 } }
            rule "r" {
              local first = src
              local kept = input + 1
              local later = src
              result = first + kept + later
            }
            """);
        var context = WorldFactsCompiler.Context(definition: definition);
        var extension = new LocalReadingExtension();
        // The base rule supplies a destination in the extension's footprint and fills both locals.
        var compiled = RuleCompiler.Compile(context: context, extension: extension, rule: definition.Rules![0]);
        var arena = WorldSlotLanes.Seeded(definition);

        _ = new RuleEvaluator(new ArenaEffectHost(arena)).Evaluate([compiled], new RuleLatch(), 1);
        Assert.Equal(2, compiled.Locals!.Length);
        Assert.Equal(8L, Read(arena, "result"));
    }

    // A zone selection resolves before the gate, so its index's program and the member pick are priced with the check
    // whether or not a local holds the index.
    [Theory]
    [InlineData("local index = selector\n  local saved = $zones[index + 0][\"a\"]\n  result = saved")]
    [InlineData("result = $zones[selector + 0][\"a\"]")]
    [InlineData("result = let index = selector in $zones[index + 0][\"a\"] + index")]
    [InlineData("result = let index = selector in count($zones[index + 0]) + index")]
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

        Assert.True(condition: (selection >= 1L));
        Assert.Equal(expected: (1L + RuleWorkBudget.GateCost(context: context, tokens: rule.Gate).Units + locals + selection), actual: rule.CostBreakdown(context: context).Check.Units);
        var arena = WorldSlotLanes.Seeded(definition);
        _ = new RuleEvaluator(new ArenaEffectHost(arena)).Evaluate(rules, new RuleLatch(), 1);
        Assert.Equal(1L, Read(arena, "result"));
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

    [Fact]
    public void APlacedSiblingPreservesTheOtherLetsUnheldCell() {
        var (arena, _) = Fire(Header + """
            state { world {
              table driver { a = 1 }
              table src { b = 7 }
              table items capacity(8) { i = 1 }
              slot first = 0
              slot answer = 0
            } }
            rule r {
              forEach: driver
              first = let saved = src[$each] in sum(items, item => saved * item)
              answer = let saved = src[$each] in (saved ?? 99) + saved
            }
            """);
        Assert.Equal(0L, Read(arena, "first"));
        Assert.Equal(99L, Read(arena, "answer"));
    }

    private sealed class PrependEffect(IRuleEffect effect, bool declared) : RuleExtension {
        public override CompiledRule Extend(CompiledRule placed, RuleCompileContext context, RuleExtensionNeeds needs) {
            if (declared) { needs.AddEffects([effect]); }
            return placed with { Effects = [effect, .. placed.Effects] };
        }
    }

    [Fact]
    public void AnExtensionMintCanEvictAnotherCellInTheSameRow() {
        var definition = Compile(Header + """
            state { world {
              table cells capacity(1) evicts { a = 7 }
              slot result = 0
            } }
            rule r {
              local saved = cells.a
              result = saved
            }
            """);
        var context = WorldFactsCompiler.Context(definition);
        Assert.True(context.Catalog.TryResolve(StateLane.Document, "cells", out var cells));
        var mint = new WriteEffect(cells.Ordinal, context.Catalog.Keys.Intern(CellName.Parse("b")), null,
            StateWriteKind.Set, CompiledValueSource.Constant(9), null, "extension mint");
        var compiled = RuleCompiler.Compile(definition.Rules![0], context, new PrependEffect(mint, declared: true));
        var arena = WorldSlotLanes.Seeded(definition);
        _ = new RuleEvaluator(new ArenaEffectHost(arena)).Evaluate([compiled], new RuleLatch(), 1);

        Assert.Equal(0L, Read(arena, "cells", "a"));
        Assert.Equal(9L, Read(arena, "cells", "b"));
        Assert.Equal(7L, Read(arena, "result"));
    }

    [Fact]
    public void AnUndeclaredRestoreCannotEnterTheFiring() {
        var definition = Compile(Header + """
            state { world { slot result = 7 } }
            rule r { result = 9 }
            """);
        var arena = WorldSlotLanes.Seeded(definition);
        var evaluator = new RuleEvaluator(new ArenaEffectHost(arena));
        var context = WorldFactsCompiler.Context(definition);

        var error = Assert.Throws<InvalidOperationException>(() => {
            var compiled = RuleCompiler.Compile(definition.Rules![0], context,
                new PrependEffect(new RewindGroupEffect("turn"), declared: false));
            _ = evaluator.Evaluate([compiled], new RuleLatch(), 1);
        });
        Assert.Contains("returned different effect arms than it declared", error.Message, StringComparison.Ordinal);
        Assert.Equal(7L, Read(arena, "result"));
    }

    private const string FoldState = Header + """
        state { world {
          table driver capacity(1) { "0" = 1 }
          table src { "0" = 7 }
          table items capacity(8) { i = 1 }
          slot answer = 0
          slot tail = 0
        } }

        """;

    private static string FoldRule(string body) => FoldState + $$"""
        rule r {
          forEach: driver
          {{body}}
        }
        rule next { tail = 1 }
        """;

    [Theory]
    [InlineData("local saved = src[$each]\n answer = sum(items, item => saved * item)")]
    [InlineData("answer = let saved = src[$each] in sum(items, item => saved * item)")]
    [InlineData("answer = sum(items, item => src[$each] * item)")]
    public void TheSameFoldChargesTheSameAllowance(string body) {
        var reference = Compile(FoldRule("local saved = src[$each]\n answer = sum(items, item => saved * item)"));
        var referenceContext = WorldFactsCompiler.Context(reference);
        var (referenceRules, _) = WorldFactsCompiler.CompileDocument(reference, referenceContext);
        var allowance = referenceRules[0].Cost(referenceContext).Units;
        var (answer, tail) = Tick(FoldRule(body), allowance);

        Assert.Equal(7L, answer);
        Assert.Equal(1L, tail);
        Assert.Equal((7L, 0L), Tick(FoldRule(body), allowance - 1));
    }

    [Fact]
    public void ElidingASingleReadLocalKeepsTheAllowanceBoundary() {
        const string Source = Header + """
            state { world { slot src = 2
              slot answer = 0
              slot tail = 0 } }
            rule first {
              local saved = src
              answer = saved
            }
            rule second { tail = 1 }
            """;
        Assert.Equal((2L, 1L), Tick(Source, RuleWorkBudget.DoorUnits + 2));
        Assert.Equal((2L, 0L), Tick(Source, RuleWorkBudget.DoorUnits + 1));
    }

    private static (long Answer, long Tail) Tick(string source, long allowance) {
        var definition = Compile(source);
        var context = WorldFactsCompiler.Context(definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition, context);
        var arena = WorldSlotLanes.Seeded(definition);
        var evaluator = new RuleEvaluator(new ArenaEffectHost(arena)) {
            Allowance = new RuleTickAllowance(allowance, rules.ToDictionary(rule => rule, rule => rule.Cost(context).Units), 1),
        };
        _ = evaluator.Evaluate(rules, new RuleLatch(), 1);
        return (Read(arena, "answer"), Read(arena, "tail"));
    }

    [Theory]
    [InlineData("saved", 7L)]
    [InlineData("saved + saved", 14L)]
    public void ASharedGateReadCanPayForItsHeldSlot(string expression, long answer) {
        var definition = Compile(FoldState + $$"""
            rule r {
              forEach: driver
              local saved = src[$each]
              when saved > 0
              answer = {{expression}}
            }
            """);
        var context = WorldFactsCompiler.Context(definition);
        var (compiled, _) = WorldFactsCompiler.CompileDocument(definition, context);
        var arena = WorldSlotLanes.Seeded(definition);
        _ = new RuleEvaluator(new ArenaEffectHost(arena)).Evaluate(compiled, new RuleLatch(), 1);

        Assert.Single(compiled[0].Locals!);
        Assert.Equal(answer, Read(arena, "answer"));
    }

    [Theory]
    [InlineData("local saved = src[$each]\n  answer = sum(items, item => saved * item)")]
    [InlineData("answer = let saved = src[$each] in sum(items, item => saved * item)")]
    [InlineData("answer = sum(items, item => src[$each] * item)")]
    public void ADecisionPricesTheCheckBeforeGivingAFiringReadASlot(string body) {
        string Document(string instructions) => FoldState + $$"""
            rule r {
              forEach: driver
              {{instructions}}
              decision {
                periodSeconds: 1s
                option "first" { score: 1
                  tail = 1 }
                option "second" { score: 1
                  tail = 2 }
              }
            }
            """;
        var source = Document(body);
        CompileAlike(Document("answer = sum(items, item => src[$each] * item)"), source);
        var definition = Compile(source);
        var context = WorldFactsCompiler.Context(definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition, context);
        var rule = Assert.IsType<CompiledWorldFactsRule>(rules[0]);
        var arena = WorldSlotLanes.Seeded(definition);
        var host = new ArenaEffectHost(arena) { BoundEachKey = arena.Keys.Intern(CellName.Parse("0")) };
        var evaluator = new RuleEvaluator(host);
        Assert.Equal(BindingsResult.Bound, evaluator.EvaluateBindings(rule, deferred: false));
        Assert.Equal(Verdict.Open, evaluator.Decide(rule.Gate, rule.Name));
        var choice = rule.Decision!.Options.First(option => evaluator.Decide(option.Gate, rule.Name) == Verdict.Open);
        Assert.Equal(BindingsResult.Bound, evaluator.EvaluateBindings(rule, deferred: true));
        _ = evaluator.FireEffects(rule.Effects, rule.Name, host.Tick, 1, out _, continuation: new Choose(choice.Effects));

        Assert.Equal(9L, rule.CostBreakdown(context).Check.Units);
        Assert.Equal(7L, Read(arena, "answer"));
        Assert.Equal(1L, Read(arena, "tail"));
    }

    [Theory]
    [InlineData("local saved = src[$each]", "saved", "sum(items, item => saved * item)")]
    [InlineData("", "let saved = src[$each] in saved", "let saved = src[$each] in sum(items, item => saved * item)")]
    [InlineData("", "src[$each]", "sum(items, item => src[$each] * item)")]
    public void DecisionGatesAndScoresShareTheBindingTheyPrice(string local, string gate, string score) {
        string Document(string declaration, string condition, string points) => FoldState + $$"""
            rule r {
              forEach: driver
              {{declaration}}
              decision {
                periodSeconds: 1s
                option "well" {
                  when ({{condition}}) > 0
                  score: {{points}}
                  answer = 1
                }
                option "fallback" { score: 6
                  answer = 2 }
              }
            }
            """;
        var source = Document(local, gate, score);
        CompileAlike(Document("", "src[$each]", "sum(items, item => src[$each] * item)"), source);
        var definition = Compile(source);
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition);
        var rule = Assert.IsType<CompiledWorldFactsRule>(rules[0]);
        var arena = WorldSlotLanes.Seeded(definition);
        var host = new ArenaEffectHost(arena) { BoundEachKey = arena.Keys.Intern(CellName.Parse("0")) };
        var evaluator = new RuleEvaluator(host);
        Assert.Equal(BindingsResult.Bound, evaluator.EvaluateBindings(rule, deferred: false));
        var decision = rule.Decision!;
        var option = decision.Options.Where(option => evaluator.Decide(option.Gate, rule.Name) == Verdict.Open)
            .MaxBy(option => {
                var frame = new EvaluationFrame(host);
                var score = RuleExpressions.Evaluate(ref frame, option.Score, decision.ScoreKind);
                Assert.True(score.TryFinite(out var raw));
                return raw;
            });
        Assert.Equal(BindingsResult.Bound, evaluator.EvaluateBindings(rule, deferred: true));
        _ = evaluator.FireEffects(option!.Effects, rule.Name, host.Tick, 1, out _);
        Assert.Equal(1L, Read(arena, "answer"));
    }

    [Theory]
    [InlineData("local saved = a[$each]\n  answer = sum(items, item => saved * item)")]
    [InlineData("answer = let saved = a[$each] in sum(items, item => saved * item)")]
    [InlineData("answer = sum(items, item => a[$each] * item)")]
    public void AWinningFoldSlotCannotCarryALosingBranchSlot(string fold) {
        string Document(string body) => Header + $$"""
            state { world {
              table a { near = 7 }
              table b { k = 3 }
              table driver capacity(1) { near = 0 }
              table items capacity(8) { first = 1, second = 2 }
              slot flag = 1
              slot answer = 0
              slot x = 0
              slot y = 0
            } }
            rule r {
              forEach: driver
              {{body}}
              if flag > 0 { x = b.k } else { y = b.k }
            }
            """;
        var source = Document(fold);
        CompileAlike(Document("answer = sum(items, item => a[$each] * item)"), source);
        var (arena, rules) = Fire(source);
        Assert.Single(rules[0].Locals!);
        Assert.Equal(21L, Read(arena, "answer"));
        Assert.Equal(3L, Read(arena, "x"));
        Assert.Equal(0L, Read(arena, "y"));
    }

    [Theory]
    [InlineData("local saved = src.a", "saved", "saved * 0.5 + (other.missing ?? 3)")]
    [InlineData("", "(let saved = src.a in saved)", "let saved = src.a in saved * 0.5 + (other.missing ?? 3)")]
    [InlineData("", "src.a", "src.a * 0.5 + (other.missing ?? 3)")]
    public void AbsenceOnAnotherReadDoesNotKeepALexicalSlot(string local, string read, string fixedExpression) {
        string Document(string declaration, string operand, string arithmetic) => Header + $$"""
            state { world {
              table src { a = 8 }
              table other { present = 2 }
              slot plain = 0
              slot answer: Fixed = 0.0
            } }
            rule r {
              {{declaration}}
              plain = {{operand}} + (other.missing ?? 3)
              answer = {{arithmetic}}
            }
            """;
        var source = Document(local, read, fixedExpression);
        CompileAlike(Document("", "src.a", "src.a * 0.5 + (other.missing ?? 3)"), source);
        var (arena, _) = Fire(source);
        Assert.Equal(11L, Read(arena, "plain"));
        Assert.Equal(FixedQ4816.FromInteger(7).Value, Read(arena, "answer"));
    }

    [Theory]
    [InlineData("local index = sel.k", "count($zones[index]) + count($zones[index])")]
    [InlineData("", "let index = sel.k in count($zones[index]) + count($zones[index])")]
    [InlineData("", "count($zones[let index = sel.k in index]) + count($zones[let index = sel.k in index])")]
    [InlineData("", "count($zones[sel.k]) + count($zones[sel.k])")]
    public void ZoneIndexSpellingsSelectTheSameRowAndShareItsCheck(string local, string expression) {
        const string Direct = "count($zones[sel.k]) + count($zones[sel.k])";
        string Document(string declaration, string result) => Header + $$"""
            state { world {
              table cards { a = 1, b = 1 }
              pile low of cards capacity(2) { a }
              pile high of cards capacity(2) { a b }
              table sel { k = 1 }
              slot answer = 0
            } }
            rule r {
              zones [low high]
              {{declaration}}
              answer = {{result}}
            }
            """;
        var source = Document(local, expression);
        CompileAlike(Document("", Direct), source);
        var (arena, rules) = Fire(source);
        Assert.Equal(4L, Read(arena, "answer"));
        Assert.Single(rules[0].Zones!.References);
    }

    private sealed class Choose(IRuleEffect[] effects) : IFiringContinuation {
        public IRuleEffect[] Next(in EffectFiring firing, ReadOnlySpan<IRuleEffect> queued) => effects;
        public void End() { }
    }

    [Fact]
    public void APlannedReadPlansItsMissAndAnswersItAfterEviction() {
        var (arena, rules) = Fire(Header + """
            state { world {
              table src capacity(1) evicts { a = 7 }
              slot result = 30
            } }
            rule evict { src.b = 9 }
            rule read { result = src.a }
            """);
        var read = Assert.IsType<StateCellOperand>(Operand(rules[1]));
        Assert.Equal(0, read.AddressLookups);
        Assert.Equal(0L, Read(arena, "result"));
    }

    [Fact]
    public void TheComparatorTellsEvaluatedZoneEndpointsApart() {
        const string Source = Header + """
            state { world {
              table cards { a = 7, b = 11 }
              pile pocket of cards capacity(2) { a b }
              slot result = 0
            } }
            """;
        var (first, firstRules) = Fire(Source + "\nrule r { result = cards[zone(pocket, first)] }");
        var (last, lastRules) = Fire(Source + "\nrule r { result = cards[zone(pocket, last)] }");

        Assert.Equal(7L, Read(first, "result"));
        Assert.Equal(11L, Read(last, "result"));
        Assert.NotEqual(CompiledRuleText.Of(firstRules[0]), CompiledRuleText.Of(lastRules[0]));
    }

    [Fact]
    public void APairReadPricesBothResolutionsOfEachBoundBody() {
        var definition = Compile(Header + """
            state { world {
              table driver { "0" = 1 }
              table pairs { "0_0" = 7 }
              slot result = 0
            } }
            rule r {
              forEach: driver
              result = pairs[$pair:each:each]
            }
            """);
        var context = WorldFactsCompiler.Context(definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition, context);
        var arena = WorldSlotLanes.Seeded(definition);
        var host = new PairReader(arena);
        _ = new RuleEvaluator(host).Evaluate(rules, new RuleLatch(), 1);

        var operand = Assert.IsType<StateCellOperand>(Operand(rules[0]));
        var pair = Assert.IsType<WorldPairKeyFact>(operand.KeyFrom!.Value.Custom);
        Assert.Equal(7L, Read(arena, "result"));
        Assert.Equal(4, host.BodyLookups);
        Assert.Equal(host.BodyLookups + 1L, pair.ResolveCost(context, AddressUse.Key).Units);
    }

    private sealed class PairReader(StateArena arena) : ArenaEffectHost(arena), IWorldFacts {
        public int BodyLookups { get; private set; }

        public int ResolveBody(in CompiledBodyRef bodyRef) {
            Assert.Equal(CompiledBodyRefKind.Binding, bodyRef.Kind);
            Assert.Equal(BoundKey.Each, (BoundKey)bodyRef.Index);
            BodyLookups++;
            return Arena.Keys.TryCandidateIndex(BoundEachKey, out var index) ? index : -1;
        }

        public CellKey PairKey(PairKeyFact key) {
            var a = ResolveBody(key.BodyA);
            var b = ResolveBody(key.BodyB);
            return Arena.Keys.TryResolve(CellName.Parse($"{a}_{b}"), out var pair) ? pair : default;
        }

        public Fact Read(WorldInputOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyFiringOperand operand) => throw new NotSupportedException();
        public Fact Read(PopulationOperand operand) => throw new NotSupportedException();
        public Fact Read(PhysicsQuiescentOperand operand) => throw new NotSupportedException();
        public Fact Read(ClockOperand operand) => throw new NotSupportedException();
        public Fact Read(RegionOccupancyOperand operand) => throw new NotSupportedException();
        public Fact Read(PlacementInfluenceOperand operand) => throw new NotSupportedException();
        public Fact Read(MachineMemoryOperand operand) => throw new NotSupportedException();
        public Fact Read(AimOperand operand) => throw new NotSupportedException();
        public Resolved<string> ReadName(AimNameOperand operand) => throw new NotSupportedException();
        public Fact Read(PrincipalOperand operand) => throw new NotSupportedException();
        public Resolved<string> ReadName(PrincipalOperand operand) => throw new NotSupportedException();
        public Fact Read(ArgBodyOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyDistanceOperand operand) => throw new NotSupportedException();
        public Fact Read(LineOfSightOperand operand) => throw new NotSupportedException();
        public Fact Read(ParkedOperand operand) => throw new NotSupportedException();
        public Fact Read(UprightOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyFactOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyPositionOperand operand) => throw new NotSupportedException();
        public Fact Read(StrikeOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyKinematicsOperand operand) => throw new NotSupportedException();
        public Fact Read(IdentityRecordOperand operand) => throw new NotSupportedException();
        public Fact Read(GroupMemberOperand operand) => throw new NotSupportedException();
        public Fact Read(NetOperand operand) => throw new NotSupportedException();
        public Fact Read(EngagedOperand operand) => throw new NotSupportedException();
        public Fact Read(BodyStateOperand operand) => throw new NotSupportedException();
        public Fact Read(LinkStalenessOperand operand) => throw new NotSupportedException();
        public Fact Read(ChannelOperand operand) => throw new NotSupportedException();
        public Fact Read(PointerOperand operand) => throw new NotSupportedException();
        public Fact Read(ContactOperand operand) => throw new NotSupportedException();
        public Fact Read(NearestOperand operand) => throw new NotSupportedException();
        public Fact Read(NavigationOperand operand) => throw new NotSupportedException();
        public Fact Read(ProducerOperand operand) => throw new NotSupportedException();
        public Fact Read(CarryOperand operand) => throw new NotSupportedException();
        public Fact Read(BoardCellOfOperand operand) => throw new NotSupportedException();
        public Fact Read(BoardSeatOperand operand) => throw new NotSupportedException();
        public bool TryReadHostOwnedCell(int rowOrdinal, int cell, out long value) => throw new NotSupportedException();
        public bool TryReadHostOwnedSlot(int rowOrdinal, out CellValue value) => throw new NotSupportedException();
    }
}
