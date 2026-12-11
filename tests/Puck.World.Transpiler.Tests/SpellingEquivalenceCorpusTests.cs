using Xunit;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.SignedDistance;
using Puck.State.Rules;
using Puck.World.Authoring;
using Puck.World.Transpiler.Decompiler;

namespace Puck.World.Transpiler.Tests;

/// <summary>The spelling-equivalence corpus: the owner's ruling that ergonomic is optimal, held as data. Each pair under
/// <c>SpellingEquivalence/&lt;pair&gt;/</c> is two spellings that mean the same thing (<c>a.puck</c> names the claim
/// in its first line), and the pair holds when both compile to the identical canonical document and the identical
/// generated test worlds, so every identity and every price derived from the document is identical too. A pair that
/// fails is a compiler defect: fixed, or listed in <see cref="Open"/> against its entry in the open items.</summary>
public class SpellingEquivalenceCorpusTests {
    // A pair the compiler does not yet hold, with the open item that owns it (docs/plans/open-items.md).
    private static readonly Dictionary<string, string> Open = new(comparer: StringComparer.Ordinal);

    private static string CorpusDirectory() {
        var directory = AppContext.BaseDirectory;

        while (!Directory.Exists(path: Path.Combine(path1: directory, path2: "tests", path3: "Puck.World.Transpiler.Tests", path4: "SpellingEquivalence"))) {
            directory = (Path.GetDirectoryName(path: directory) ?? throw new DirectoryNotFoundException(message: "SpellingEquivalence corpus not found above the test assembly."));
        }

        return Path.Combine(path1: directory, path2: "tests", path3: "Puck.World.Transpiler.Tests", path4: "SpellingEquivalence");
    }
    private static (string Document, string[] Tests) Compile(string path) {
        var compilation = WorldCompileSession.Shared.CompileFile(cancellationToken: TestContext.Current.CancellationToken, path: path);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport());

        // A generated test world is named for the source's file stem, which is the one thing the two spellings'
        // files must not share.
        var stem = $"{Path.GetFileNameWithoutExtension(path: path)}~";

        return (
            Composed(document: compilation.Json!, path: path),
            [.. compilation.TestWorlds.Select(selector: world => $"{world.Name}\n{world.Json.ToJsonString()}".Replace(comparisonType: StringComparison.Ordinal, newValue: "~", oldValue: stem))]
        );
    }
    // A document that imports documents is a delta over them, so two spellings that split the same world into different
    // fragments mean the same thing when the documents they compose to are one: such a pair is compared composed.
    private static string Composed(JsonObject document, string path) {
        var json = document.ToJsonString();

        if (document["imports"] is null) {
            return json;
        }
        Assert.True(
            condition: WorldDefinitionFileSource.TryComposeChainBytes(
                composedJson: out var composed,
                reason: out var reason,
                rootBytes: System.Text.Encoding.UTF8.GetBytes(s: json),
                rootResolvedName: Path.GetFullPath(path: path),
                source: WorldCompileSession.Shared
            ),
            userMessage: reason
        );

        return System.Text.Encoding.UTF8.GetString(bytes: composed!);
    }

    /// <summary>Gets every pair in the corpus.</summary>
    public static TheoryData<string> Pairs => [.. Directory.GetDirectories(path: CorpusDirectory()).Select(selector: static directory => Path.GetFileName(path: directory)).Order(comparer: StringComparer.Ordinal)];

    // A pair named `rule-…` holds where its cost is decided: the rule compiler. A `local` and a `let` stay in the
    // document as the author wrote them, and the compiler places each bound read, in place or in a slot
    // (RuleCompiler.CompilePlaced), so the two documents differ while every rule compiles to one program at one price.
    private static (string[] Rules, RuleCost[] Prices) CompileRules(string path) {
        var compilation = WorldCompileSession.Shared.CompileFile(cancellationToken: TestContext.Current.CancellationToken, path: path);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport());

        var definition = JsonSerializer.Deserialize<WorldDefinition>(json: compilation.Json!.ToJsonString(), options: WorldJsonContext.Default.Options)!;
        var context = WorldFactsCompiler.Context(definition: definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(context: context, definition: definition);

        return ([.. rules.Select(selector: CompiledRuleText.Of)], [.. rules.Select(selector: rule => rule.CostBreakdown(context: context))]);
    }

    private static (ulong State, BindingsResult[] Bindings, RuleOutcome[] Outcomes, RuleCost[] Prices) EvaluateRules(string path, bool shared) {
        var compilation = WorldCompileSession.Shared.CompileFile(cancellationToken: TestContext.Current.CancellationToken, path: path);
        Assert.False(compilation.Diagnostics.HasErrors, compilation.Diagnostics.FormatReport());
        var json = compilation.Json!;
        var definition = JsonSerializer.Deserialize<WorldDefinition>(json.ToJsonString(), WorldJsonContext.Default.Options)!;
        if (shared) {
            Assert.Contains("\"op\":\"Call\"", json.ToJsonString());
            var source = WorldDecompiler.Decompile(json);
            Assert.Contains("evaluate(", source);
            var projected = WorldCompileSession.Shared.Compile(PuckFormat.Format(source), cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(projected.Diagnostics.HasErrors, projected.Diagnostics.FormatReport());
            Assert.Equal(json.ToJsonString(), projected.Json!.ToJsonString());
        }
        var context = WorldFactsCompiler.Context(definition);
        var (rules, _) = WorldFactsCompiler.CompileDocument(context: context, definition: definition);
        var arena = new StateArena(context.Catalog, definition.StateRaw, ArenaTime.Origin);
        var evaluator = new RuleEvaluator(new ArenaEffectHost(arena));
        var latch = new RuleLatch();
        var bindings = new List<BindingsResult>();
        var outcomes = new List<RuleOutcome>();
        foreach (var rule in rules) {
            bindings.Add(evaluator.EvaluateBindings(rule));
            outcomes.Add(evaluator.EvaluateRule(rule, latch, 1, out _));
        }
        return (arena.ComputeHash(), [.. bindings], [.. outcomes], [.. rules.Select(rule => rule.CostBreakdown(context))]);
    }

    [MemberData(memberName: nameof(Pairs))]
    [Theory]
    public void BothSpellingsCompileToOneDocument(string pair) {
        var directory = Path.Combine(path1: CorpusDirectory(), path2: pair);

        if (pair.StartsWith("runtime-function-", StringComparison.Ordinal)) {
            var call = EvaluateRules(Path.Combine(directory, "a.puck"), shared: true);
            var inline = EvaluateRules(Path.Combine(directory, "b.puck"), shared: false);
            Assert.Equal(inline.State, call.State);
            Assert.Equal(inline.Bindings, call.Bindings);
            Assert.Equal(inline.Outcomes, call.Outcomes);
            Assert.Equal(inline.Prices, call.Prices);
            Assert.Equal([BindingsResult.Bound, BindingsResult.Bound, BindingsResult.Absent, BindingsResult.Faulted], call.Bindings);
            return;
        }
        if (pair.StartsWith(comparisonType: StringComparison.Ordinal, value: "rule-")) {
            var left = CompileRules(path: Path.Combine(path1: directory, path2: "a.puck"));
            var right = CompileRules(path: Path.Combine(path1: directory, path2: "b.puck"));

            Assert.Equal(expected: left.Rules, actual: right.Rules);
            Assert.Equal(expected: left.Prices, actual: right.Prices);

            return;
        }

        var a = Compile(path: Path.Combine(path1: directory, path2: "a.puck"));
        var b = Compile(path: Path.Combine(path1: directory, path2: "b.puck"));
        var holds = (string.Equals(a: a.Document, b: b.Document, comparisonType: StringComparison.Ordinal) && a.Tests.SequenceEqual(second: b.Tests, comparer: StringComparer.Ordinal));

        if (Open.TryGetValue(key: pair, value: out var owner)) {
            Assert.False(condition: holds, userMessage: $"'{pair}' now holds: delete it from Open and its entry from the open items ({owner}).");

            return;
        }

        Assert.Equal(actual: b.Document, expected: a.Document);
        Assert.Equal(actual: b.Tests, expected: a.Tests);
        if (pair.StartsWith(comparisonType: StringComparison.Ordinal, value: "shade-")) {
            static SdfShadeProgram Program(string document) {
                var json = JsonNode.Parse(document)!;
                var key = json["prototypes"]![0]!["document"]!["palette"]![0]!["shade"]!.GetValue<string>();

                return SdfShadeProgram.Compile(definition: json["shades"]![key]!.Deserialize(jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)!);
            }
            var left = Program(document: a.Document);
            var right = Program(document: b.Document);

            Assert.Equal(left.Identity, right.Identity);
            Assert.Equal(left.Words.ToArray(), right.Words.ToArray());
            Assert.Equal(left.Costs, right.Costs);
            Assert.Equal(left.PixelWork(lights: SdfShadeProgram.MaxLightWalk), right.PixelWork(lights: SdfShadeProgram.MaxLightWalk));
        }
    }
}
