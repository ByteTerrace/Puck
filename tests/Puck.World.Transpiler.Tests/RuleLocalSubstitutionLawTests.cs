using System.Text.Json;
using Puck.State.Rules;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>A rule <c>local</c> keeps its slot unless the rule compiler proves its one cell read answers the same
/// wherever the local is read (RuleCompiler.SubstitutableLocals) and costs no more there. Each law compiles a
/// <c>.puck</c> source and fires its rules once against the document's seeded arena, so it judges evaluated state:
/// a local's value is the one taken at its setup, through every arm an effect writes, and a local that cannot be
/// read stops the rule before any effect.</summary>
public class RuleLocalSubstitutionLawTests {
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
}
