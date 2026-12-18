using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Parsing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Checks the source-level module expander: typed parameters, recursive use, namespaces, and refusals.</summary>
public sealed class ModuleExpansionTests {
    [Fact]
    public void AliasedUsesCopyRowsAndRewriteTheirNames() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module counter(value: Angle) {
              state { world { slot score = value } }
              export read score
            }

            use counter as left(value: 1)
            use counter as right(value: 2)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["left$score", "right$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
    }
    [Fact]
    public void ModuleArgumentsRequireTheirDeclaredExportsAndNestedUsesPrefixRecursively() {
        var good = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module counter() {
              state { world { slot score = 0 } }
              export read score
            }
            module wrapper(part: Module exporting score) {
              use part as child()
              export child.score
            }
            use wrapper as box(part: counter)
            """);

        Assert.False(condition: good.Diagnostics.HasErrors, userMessage: good.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: good.RequireJson()["state"])["world"]);

        Assert.Equal("box$child$score", Assert.Single(collection: rows)!["name"]!.ToString());

        var bad = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module hidden() { state { world { slot secret = 0 } } }
            module wrapper(part: Module exporting score) { use part() }
            use wrapper(part: hidden)
            """);
        var error = Assert.Single(collection: bad.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Contains("exporting score", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, error.Span.Line);
    }
    [Fact]
    public void RequiredExportContractsFollowThreeLevelReExportsAndRefuseCycles() {
        var accepted = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module leaf() {
              state { world { slot score = 0 } }
              export read score
            }
            module middle(part: Module exporting score) {
              use part as child()
              export child.score
            }
            module outer(part: Module exporting score) {
              use middle as nested(part: part)
              export nested.child.score
            }
            module consumer(part: Module exporting score) { state { world { slot accepted = 1 } } }
            use consumer(part: outer)
            """);

        Assert.False(condition: accepted.Diagnostics.HasErrors, userMessage: accepted.Diagnostics.FormatReport(""));

        var cyclic = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module first() {
              use second as child()
              export child.score
            }
            module second() {
              use first as child()
              export child.score
            }
            module consumer(part: Module exporting score) { state { world { slot accepted = 1 } } }
            use consumer(part: first)
            """);
        var error = Assert.Single(collection: cyclic.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal(PuckDiagnosticCodes.EvaluationLimit, error.Code);
    }
    [Fact]
    public void AnExportNamingNothingTheModuleDeclaresIsRefusedAtTheExportLine() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module leaf() {
              state { world { slot score = 0 } }
              export read score
            }
            module middle() {
              use leaf as child()
              export child.score
            }
            module outer() {
              use middle as nested()
              export nested.score
            }
            use outer()
            """);
        var error = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal(PuckDiagnosticCodes.InvalidValue, error.Code);
        Assert.Contains("nested$score", error.Message, StringComparison.Ordinal);
        Assert.Equal(11, error.Span.Line);
    }
    [Fact]
    public void DeepAcyclicReExportContractsRespectTheExpansionDepthLimit() {
        var source = new System.Text.StringBuilder(value: "module m0() { state { world { slot score = 0 } } export read score }\n");
        var path = "score";

        // Each level re-exports the row through every alias it nests under (`child.child.score` at the second),
        // the name its instance declares it by.
        for (var index = 1; (index <= 70); index++) {
            path = $"child.{path}";
            source.Append(value: "module m").Append(value: index).Append(value: "() {\n  use m").Append(value: (index - 1)).Append(value: " as child()\n  export ").Append(value: path).Append(value: "\n}\n");
        }
        source.Append(value: "module consumer(part: Module exporting score) { state { world { slot accepted = 1 } } }\nuse consumer(part: m70)");

        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source.ToString());

        Assert.Contains(collection: compilation.Diagnostics, filter: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit));
    }
    [Fact]
    public void DuplicateAliasesAndRecursiveExpansionAreRefusedAtTheUse() {
        var duplicate = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module counter() { state { world { slot score = 0 } } }
            use counter as same()
            use counter as same()
            """);

        Assert.Contains(collection: duplicate.Diagnostics, filter: static diagnostic => diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "alias 'same'"));

        var recursive = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module forever() { use forever() }
            use forever()
            """);

        Assert.Contains(collection: recursive.Diagnostics, filter: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit));
    }
    [Fact]
    public void FormattingPreservesModuleUseTypesAndReExports() {
        const string Source = "module wrapper(part: Module exporting score) { export part.score }\nuse wrapper as one(part: counter)";
        var document = PuckParser.ParseDocument(Source);
        var formatted = PuckPrinter.Print(document: document);
        var reparsed = PuckParser.ParseDocument(formatted);

        Assert.Contains(actualString: formatted, comparisonType: StringComparison.Ordinal, expectedSubstring: "module wrapper(part: Module exporting score)");
        Assert.Contains(actualString: formatted, comparisonType: StringComparison.Ordinal, expectedSubstring: "export part.score");
        Assert.Contains(actualString: formatted, comparisonType: StringComparison.Ordinal, expectedSubstring: "use wrapper as one(part: counter)");
        Assert.Equal(formatted, PuckPrinter.Print(document: reparsed));
    }
    [InlineData("Point", "[1, nope, 3]")]
    [InlineData("Asset", "42")]
    [InlineData("Row", "missing")]
    [InlineData("Pool", "missing")]
    [InlineData("Gate", "1")]
    [Theory]
    public void TypedParametersRejectValuesOutsideTheirDeclaredKind(string kind, string argument) {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: $$"""
            module typed(value: {{kind}}) { state { world { slot score = 0 } } }
            use typed(value: {{argument}})
            """);

        var error = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Contains($"{kind}. Pass", error.Message, StringComparison.Ordinal);
        Assert.Equal(2, error.Span.Line);
    }
    [Fact]
    public void OneImportedFileCanBeInstantiatedThroughTwoAliases() {
        using var directory = new TemporaryDirectory(prefix: "puck-modules-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "counter.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "module counter() { state { world { slot score = 0 } } export read score }", path: modulePath);
        File.WriteAllText(contents: """
            import "counter" as first
            import "counter" as second
            use first.counter as left()
            use second.counter as right()
            """, path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        Assert.Null(@object: compilation.RequireJson()["imports"]);
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["left$score", "right$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
    }
    [Fact]
    public void AnImportOfASourceThatEmitsADocumentComposesItAndKeepsItsDeclarationsItsOwn() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-document-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "library.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "state { world { slot composed = 9 } }\nmodule wanted() { state { world { slot deliberate = 3 } } }", path: modulePath);
        File.WriteAllText(contents: "import \"library\"", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        Assert.Equal("library", Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: compilation.RequireJson()["imports"])))["document"]!.ToString());

        File.WriteAllText(contents: "import \"library\"\nuse wanted()", path: rootPath);

        var refused = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: refused.Diagnostics, filter: static diagnostic => diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'wanted'"));
    }
    // An enum is a declaration a library hands over beside its templates: through a library that imports it and under an
    // alias, the root names its members in its own rows' defaults and carries it once in state.enums.
    [Fact]
    public void ALibrarysEnumsReachItsImportersThroughOtherLibrariesAndAliases() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-enum-");

        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "enum Piece {\n    None\n    Pawn\n    Queen\n}", path: Path.Combine(path1: directory.RootPath, path2: "vocabulary.puck"));
        File.WriteAllText(contents: "import \"vocabulary\"\ntemplate rulesState() {\n    slot promoted: Piece = Piece.Pawn\n}", path: Path.Combine(path1: directory.RootPath, path2: "rules.puck"));
        File.WriteAllText(contents: """
            schema: "puck.world.definition.v1"

            import "rules" as chess
            state {
                world {
                    chess.rulesState()
                    slot wanted: Piece = Queen
                }
            }
            """, path: rootPath);

        var vocabulary = WorldCompileSession.Shared.CompileFile(Path.Combine(path1: directory.RootPath, path2: "vocabulary.puck"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: vocabulary.EmitsDocument);

        var composed = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: composed.Diagnostics.HasErrors, userMessage: composed.Diagnostics.FormatReport(""));
        var state = Assert.IsType<JsonObject>(@object: composed.RequireJson()["state"]);
        var piece = Assert.Single(collection: Assert.IsType<JsonArray>(@object: state["enums"]));

        Assert.Equal("Piece", piece!["name"]!.ToString());
        var rows = Assert.IsType<JsonArray>(@object: state["world"]).ToDictionary(keySelector: static row => row!["name"]!.ToString(), elementSelector: static row => row!);

        Assert.Equal(1L, rows["promoted"]["value"]!.GetValue<long>());
        Assert.Equal(2L, rows["wanted"]["value"]!.GetValue<long>());
    }
    [Fact]
    public void ASourceOfImportsAloneIsAFragmentAndALibraryWithDeclarationsImportingADocumentIsStillRefused() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-fragment-");

        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "state { world { slot composed = 9 } }", path: Path.Combine(path1: directory.RootPath, path2: "document.puck"));
        File.WriteAllText(contents: "let supplied = 2", path: Path.Combine(path1: directory.RootPath, path2: "constants.puck"));
        File.WriteAllText(contents: "import \"document\"\nimport \"constants\"", path: Path.Combine(path1: directory.RootPath, path2: "fragment.puck"));
        File.WriteAllText(contents: "import \"document\"\nlet unused = 1", path: Path.Combine(path1: directory.RootPath, path2: "library.puck"));
        File.WriteAllText(contents: "import \"fragment\"", path: rootPath);

        var fragment = WorldCompileSession.Shared.CompileFile(Path.Combine(path1: directory.RootPath, path2: "fragment.puck"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: fragment.Diagnostics.HasErrors, userMessage: fragment.Diagnostics.FormatReport(""));
        Assert.True(condition: fragment.EmitsDocument);

        var composed = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: composed.Diagnostics.HasErrors, userMessage: composed.Diagnostics.FormatReport(""));
        Assert.Equal("fragment", Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: composed.RequireJson()["imports"])))["document"]!.ToString());

        File.WriteAllText(contents: "import \"library\"", path: rootPath);

        var refused = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: refused.Diagnostics, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportGraph) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "imports the document 'document'")));
    }
    [Fact]
    public void AFileSpelledImportIsRefusedByNameAndALibraryImportingADocumentIsRefused() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-spelling-");

        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "state { world { slot composed = 9 } }", path: Path.Combine(path1: directory.RootPath, path2: "document.puck"));
        File.WriteAllText(contents: "import \"document\"\nlet unused = 1", path: Path.Combine(path1: directory.RootPath, path2: "library.puck"));
        File.WriteAllText(contents: "import \"document.puck\"\nlet unused = 1", path: Path.Combine(path1: directory.RootPath, path2: "spelled.puck"));
        File.WriteAllText(contents: "import \"document.world.json\"", path: rootPath);

        var spelled = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: spelled.Diagnostics, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportNamesFile) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "use 'import \"document\"'")));

        File.WriteAllText(contents: "import \"library\"", path: rootPath);

        var nested = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: nested.Diagnostics, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportGraph) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "imports the document 'document'")));

        // A source that does not parse cleanly says neither library nor document, so its importer is refused.
        File.WriteAllText(contents: "import \"spelled\"", path: rootPath);

        var unparsed = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: unparsed.Diagnostics, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportTargetMissing) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "does not parse")));

        // With no vocabulary every name is a library file: the parser refuses the spelling inside one as its parse
        // failure, and the walk refuses a name no file carries.
        var bag = new DiagnosticBag();

        Assert.False(condition: Puck.Transpiler.Modules.ModuleResolver.ValidateImportGraph(
            cancellationToken: TestContext.Current.CancellationToken,
            diagnostics: bag,
            rootDoc: PuckParser.ParseDocument(source: "import \"spelled\"\nimport \"absent\""),
            rootPath: rootPath,
            sources: new Puck.Transpiler.Modules.PuckSourceTable()
        ));
        Assert.Contains(collection: bag, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportGraph) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'import \"document.puck\"' spells a file")));
        Assert.Contains(collection: bag, filter: static diagnostic => ((diagnostic.Code == PuckDiagnosticCodes.ImportTargetMissing) && diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'absent'")));
    }
    [Fact]
    public void TwoOuterAliasesRetainNestedModuleAndConstantClosures() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-closures-");

        File.WriteAllText(Path.Combine(path1: directory.RootPath, path2: "leaf.puck"), "let initial = 7\nmodule counter() { state { world { slot score = initial } } }");
        File.WriteAllText(Path.Combine(path1: directory.RootPath, path2: "wrapper.puck"), "import \"leaf\" as dep\nmodule wrapper() { use dep.counter as child() }");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "import \"wrapper\" as first\nimport \"wrapper\" as second\nuse first.wrapper as left()\nuse second.wrapper as right()", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["left$child$score", "right$child$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
        Assert.All(rows, static row => Assert.Equal("7", row!["value"]!.ToString()));
    }
    [Fact]
    public void ARefusalInsideAnImportedModuleNamesItsDefiningSource() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-diagnostic-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "broken.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "module broken() { missingTemplate() }", path: modulePath);
        File.WriteAllText(contents: "import \"broken\"\nuse broken()", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);
        var error = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal(modulePath, error.SourcePath);
        Assert.Contains(modulePath, error.Format(filePath: rootPath), StringComparison.Ordinal);
    }
    [Fact]
    public void CompilePrintCompilePreservesExpandedDocument() {
        const string Source = """
            module counter(value: Angle) {
              state { world { slot score = value } }
              export read score
            }
            use counter as left(value: 3)
            """;
        var first = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: Source);
        var printed = PuckPrinter.Print(document: PuckParser.ParseDocument(Source));
        var second = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: printed);

        Assert.False(condition: first.Diagnostics.HasErrors, userMessage: first.Diagnostics.FormatReport(""));
        Assert.False(condition: second.Diagnostics.HasErrors, userMessage: second.Diagnostics.FormatReport(""));
        Assert.True(condition: JsonNode.DeepEquals(node1: first.RequireJson(), node2: second.RequireJson()));
    }
    [Fact]
    public void EachExpandedInstanceKeepsTheDefiningRowSpan() {
        var sourceMap = new SourceMap();
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, sourceMap: sourceMap, source: """
            module first() {
              state { world { slot one = 1 } }
            }
            module second() {
              state { world { slot two = 2 } }
            }
            use first as a()
            use second as b()
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        Assert.True(condition: sourceMap.TryGetSpan(jsonPointer: "/state/world/0", span: out var first));
        Assert.True(condition: sourceMap.TryGetSpan(jsonPointer: "/state/world/1", span: out var second));
        Assert.Equal(2, first.Line);
        Assert.Equal(5, second.Line);
    }
    [Fact]
    public void ImportedRowsAndRulesKeepDefinitionPathAndExpansionInstance() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-origins-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "counter.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: """
            module counter() {
              state { world { slot score = false } }
              rule tick {
                when score == false
                score = true
              }
            }
            """, path: modulePath);
        File.WriteAllText(contents: "import \"counter\"\nuse counter as first()\nuse counter as second()", path: rootPath);
        var sourceMap = new SourceMap();

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, sourceMap: sourceMap, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        Assert.True(condition: sourceMap.TryGetOrigin(jsonPointer: "/state/world/0", origin: out var firstRow));
        Assert.True(condition: sourceMap.TryGetOrigin(jsonPointer: "/rules/0", origin: out var firstRule));
        Assert.True(condition: sourceMap.TryGetOrigin(jsonPointer: "/state/world/1", origin: out var secondRow));
        Assert.True(condition: sourceMap.TryGetOrigin(jsonPointer: "/rules/1", origin: out var secondRule));
        Assert.All(new[] { firstRow, firstRule, secondRow, secondRule }, origin => Assert.Equal(modulePath, origin.SourcePath));
        Assert.Equal("first", firstRow.ModuleInstancePath);
        Assert.Equal("first", firstRule.ModuleInstancePath);
        Assert.Equal("second", secondRow.ModuleInstancePath);
        Assert.Equal("second", secondRule.ModuleInstancePath);
    }
    [Fact]
    public void GateParameterCanDriveAnAuthoredRuleFromAHostRow() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            state { world { slot enabled = true } }
            module guarded(condition: Gate) {
              state { world { slot fired = false } }
              rule fire {
                when condition == true
                fired = true
              }
            }
            use guarded as switch(condition: enabled)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rule = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: compilation.RequireJson()["rules"])));

        Assert.Contains("enabled", rule["gate"]!.ToJsonString(), StringComparison.Ordinal);
        _ = WorldCostAnalysis.Generate(compilation: compilation);
    }
    [Fact]
    public void ExternalRowArgumentIsNotCapturedByAnEqualModuleLocalName() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            state { world { slot score = true } }
            module copy(source: Gate) {
              state { world { slot score = false } }
              rule observe {
                when source == true
                score = true
              }
            }
            use copy as one(source: score)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["score", "one$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
        var rule = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: compilation.RequireJson()["rules"])));

        Assert.Contains("score", rule["gate"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("one$score", rule["gate"]!.ToJsonString(), StringComparison.Ordinal);
    }
    [Fact]
    public void TypedDefaultsResolveEarlierBoundParameters() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module pair(a: Angle, b: Angle = a) { state { world { slot score = b } } }
            use pair(a: 3)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var row = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"])));

        Assert.Equal(3L, row["value"]!.GetValue<long>());
    }
    [Fact]
    public void RowsInsideUnusedModulesDoNotSatisfyTypedArguments() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module unused() { state { world { slot hidden = true } } }
            module consumer(value: Gate) { state { world { slot result = value } } }
            use consumer(value: hidden)
            """);

        var error = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Contains("Gate. Pass", error.Message, StringComparison.Ordinal);
    }
    [Fact]
    public void APreviousModuleInstancesEmittedGateSatisfiesTheNextTypedUse() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            module source() { state { world { slot enabled = true } } }
            module consumer(condition: Gate) {
              state { world { slot fired = false } }
              rule fire {
                when condition == true
                fired = true
              }
            }
            use source as first()
            use consumer as second(condition: first.enabled)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rule = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: compilation.RequireJson()["rules"])));

        Assert.Contains("first$enabled", rule["gate"]!.ToJsonString(), StringComparison.Ordinal);
    }
    [Fact]
    public void TypedReferenceDefaultsPreserveTheEarlierExternalBinding() {
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: """
            state { world { slot enabled = true } }
            module consumer(a: Gate, b: Gate = a) {
              state { world { slot fired = false } }
              rule observe {
                when b == true
                fired = true
              }
            }
            use consumer as copy(a: enabled)
            """);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rule = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: compilation.RequireJson()["rules"])));

        Assert.Contains("enabled", rule["gate"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("__puck_arg_", rule.ToJsonString(), StringComparison.Ordinal);
        _ = WorldCostAnalysis.Generate(compilation: compilation);
    }
    [Fact]
    public void ImportedHelperTemplatesKeepTheirAliasAndLexicalConstant() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-helpers-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "counter.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "let initial = 5\ntemplate rows() { state { world { slot score = initial } } }\nmodule counter() { rows() }", path: modulePath);
        File.WriteAllText(contents: "import \"counter\" as first\nimport \"counter\" as second\nuse first.counter as left()\nuse second.counter as right()", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["left$score", "right$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
        Assert.All(rows, static row => Assert.Equal(5L, row!["value"]!.GetValue<long>()));
    }
    [Fact]
    public void DuplicateImportedDeclarationsProduceDiagnosticsInsteadOfResolverExceptions() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-duplicates-");

        var modulePath = Path.Combine(path1: directory.RootPath, path2: "library.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "let value = 1\nlet value = 2\nmodule sample() { state { world { slot score = value } } }", path: modulePath);
        File.WriteAllText(contents: "import \"library\" as library", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(path: rootPath, cancellationToken: TestContext.Current.CancellationToken);

        var error = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Contains("The constant 'library.value' is declared twice", error.Message, StringComparison.Ordinal);
    }
    [Fact]
    public void DeepImportGraphsRespectTheExpansionDepthLimit() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-depth-");

        const int LastIndex = 65;

        for (var index = 0; (index <= LastIndex); index++) {
            var source = ((index == LastIndex)
                ? "module leaf() { state { world { slot score = 0 } } }"
                : $"import \"level-{(index + 1)}\"\nlet unused{index} = 0");

            File.WriteAllText(path: Path.Combine(path1: directory.RootPath, path2: $"level-{index}.puck"), contents: source);
        }

        var compilation = WorldCompileSession.Shared.CompileFile(
            path: Path.Combine(path1: directory.RootPath, path2: "level-0.puck"),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Contains(collection: compilation.Diagnostics, filter: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit));
    }
    [Fact]
    public void ImportGraphAtTheExpansionDepthLimitIsAccepted() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-depth-edge-");

        const int LastIndex = 63;

        for (var index = 0; (index <= LastIndex); index++) {
            var source = ((index == LastIndex)
                ? "module leaf() {}"
                : $"import \"level-{(index + 1)}\"\nlet unused{index} = 0");

            File.WriteAllText(path: Path.Combine(path1: directory.RootPath, path2: $"level-{index}.puck"), contents: source);
        }

        var compilation = WorldCompileSession.Shared.CompileFile(
            path: Path.Combine(path1: directory.RootPath, path2: "level-0.puck"),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
    }
    [Fact]
    public void AliasedImportDagIsRefusedBeforeExponentialExpansion() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-work-");

        const int LastIndex = 22;

        File.WriteAllText(
            path: Path.Combine(path1: directory.RootPath, path2: $"level-{LastIndex}.puck"),
            contents: ""
        );
        for (var index = (LastIndex - 1); (index >= 0); index--) {
            File.WriteAllText(
                path: Path.Combine(path1: directory.RootPath, path2: $"level-{index}.puck"),
                contents: $"import \"level-{(index + 1)}\" as left\nimport \"level-{(index + 1)}\" as right\nlet unused{index} = 0"
            );
        }

        var compilation = WorldCompileSession.Shared.CompileFile(
            path: Path.Combine(path1: directory.RootPath, path2: "level-0.puck"),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Contains(collection: compilation.Diagnostics, filter: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit));
    }
    // The import walk measures an aliased DAG's loads against the work the compile has left and stops once they pass
    // it: each level imports the next under two aliases, so the loads double with every level (2^22 routes here), and a
    // measure that walked every route before comparing its charge with the budget allocated gigabytes for a refusal
    // decided a few hundred thousand loads in. The walk runs on the calling thread, so its allocation is that thread's.
    [Fact]
    public void AnAliasedImportDagIsRefusedWithinTheWorkTheBudgetLeaves() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-ceiling-");

        const int LastIndex = 22;

        File.WriteAllText(path: Path.Combine(path1: directory.RootPath, path2: $"level-{LastIndex}.puck"), contents: "");
        for (var index = (LastIndex - 1); (index >= 0); index--) {
            File.WriteAllText(
                path: Path.Combine(path1: directory.RootPath, path2: $"level-{index}.puck"),
                contents: $"import \"level-{(index + 1)}\" as left\nimport \"level-{(index + 1)}\" as right\nlet unused{index} = 0"
            );
        }

        var rootPath = Path.Combine(path1: directory.RootPath, path2: "level-0.puck");
        var root = PuckParser.ParseDocument(source: File.ReadAllText(path: rootPath));
        var diagnostics = new DiagnosticBag();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var imported = Puck.Transpiler.Modules.ModuleResolver.ImportModules(
            budget: new Puck.Transpiler.Lowering.DocumentEvaluationBudget(),
            diagnostics: diagnostics,
            parsed: out _,
            rootDoc: root,
            rootPath: rootPath,
            sources: new Puck.Transpiler.Modules.PuckSourceTable()
        );
        var allocated = (GC.GetAllocatedBytesForCurrentThread() - before);

        Assert.Null(@object: imported);
        Assert.Contains(collection: diagnostics, filter: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.EvaluationLimit));
        // About 200 MiB measured on Linux x64; walking every route allocated about 13.5 GiB.
        Assert.True(condition: (allocated < (1L << 30)), userMessage: $"allocated {(allocated >> 20)} MiB");
    }
    [Fact]
    public void ImportedParameterDefaultsAndLoopBindersShadowGlobalConstants() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-shadow-");

        var libraryPath = Path.Combine(path1: directory.RootPath, path2: "library.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: """
            let value = 9
            module sample(value: Angle, copy: Angle = value) {
              for value in [copy] { state { world { slot score = value } } }
            }
            """, path: libraryPath);
        File.WriteAllText(contents: "import \"library\" as library\nuse library.sample(value: 3)", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(path: rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var row = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"])));

        Assert.Equal(3L, row["value"]!.GetValue<long>());
    }
    [Fact]
    public void ImportAliasesRemainCaseSensitive() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-import-case-");

        var libraryPath = Path.Combine(path1: directory.RootPath, path2: "library.puck");
        var rootPath = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: "module sample() { state { world { slot score = 0 } } }", path: libraryPath);
        File.WriteAllText(contents: "import \"library\" as a\nimport \"library\" as A\nuse a.sample as lower()\nuse A.sample as upper()", path: rootPath);

        var compilation = WorldCompileSession.Shared.CompileFile(path: rootPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        var rows = Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: compilation.RequireJson()["state"])["world"]);

        Assert.Equal(["lower$score", "upper$score"], rows.Select(selector: static row => row!["name"]!.ToString()));
    }
    [Fact]
    public void SelectiveLibraryImportsAndExplicitExportsHideInternalHelpersAndLowerEquivalently() {
        using var directory = new TemporaryDirectory(prefix: "puck-module-exports-");

        File.WriteAllText(
            path: Path.Combine(path1: directory.RootPath, path2: "kit.puck"),
            contents: """
                let helper = 10
                function publicSum(x) = (x + helper)
                let unusedExtra = 99
                export publicSum
                """
        );
        var fullRoot = Path.Combine(path1: directory.RootPath, path2: "full.puck");
        var selectiveRoot = Path.Combine(path1: directory.RootPath, path2: "selective.puck");

        // Both importers may declare their own `helper` because kit's `helper` is private.
        File.WriteAllText(
            contents: """
                schema: "puck.world.definition.v1"
                documentId: "pair"
                import "kit"
                let helper = 5
                state {
                  world {
                    slot total = publicSum(helper)
                  }
                }
                """,
            path: fullRoot
        );
        File.WriteAllText(
            contents: """
                schema: "puck.world.definition.v1"
                documentId: "pair"
                import "kit" { publicSum }
                let helper = 5
                state {
                  world {
                    slot total = publicSum(helper)
                  }
                }
                """,
            path: selectiveRoot
        );

        var fullComp = WorldCompileSession.Shared.CompileFile(path: fullRoot, cancellationToken: TestContext.Current.CancellationToken);
        var selectiveComp = WorldCompileSession.Shared.CompileFile(path: selectiveRoot, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: fullComp.Diagnostics.HasErrors, userMessage: fullComp.Diagnostics.FormatReport(filePath: fullRoot));
        Assert.False(condition: selectiveComp.Diagnostics.HasErrors, userMessage: selectiveComp.Diagnostics.FormatReport(filePath: selectiveRoot));
        Assert.Equal(expected: fullComp.RequireJson().ToJsonString(), actual: selectiveComp.RequireJson().ToJsonString());

        var row = Assert.IsType<JsonObject>(@object: Assert.Single(collection: Assert.IsType<JsonArray>(@object: Assert.IsType<JsonObject>(@object: selectiveComp.RequireJson()["state"])["world"])));

        Assert.Equal(expected: 15L, actual: row["value"]!.GetValue<long>());

        // Requesting a private name refuses with PUCK016 naming the export fix; a typo suggests the nearest export.
        var privateRoot = Path.Combine(path1: directory.RootPath, path2: "private.puck");

        File.WriteAllText(
            contents: """
                schema: "puck.world.definition.v1"
                import "kit" { helper, publicSm }
                """,
            path: privateRoot
        );
        var privateComp = WorldCompileSession.Shared.CompileFile(path: privateRoot, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: privateComp.Diagnostics, filter: static d => ((d.Code == PuckDiagnosticCodes.ImportTargetMissing) && d.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'helper' is private")));
        Assert.Contains(collection: privateComp.Diagnostics, filter: static d => ((d.Code == PuckDiagnosticCodes.ImportTargetMissing) && d.Message.Contains(comparisonType: StringComparison.Ordinal, value: "Did you mean 'publicSum'?")));

        // Exporting an undeclared name in a library refuses with PUCK017.
        File.WriteAllText(
            path: Path.Combine(path1: directory.RootPath, path2: "bad-export.puck"),
            contents: """
                let realName = 1
                export realNme
                """
        );
        var badExportRoot = Path.Combine(path1: directory.RootPath, path2: "bad-export-root.puck");

        File.WriteAllText(contents: "import \"bad-export\"\n", path: badExportRoot);
        var badExportComp = WorldCompileSession.Shared.CompileFile(path: badExportRoot, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(collection: badExportComp.Diagnostics, filter: static d => ((d.Code == PuckDiagnosticCodes.ImportGraph) && d.Message.Contains(comparisonType: StringComparison.Ordinal, value: "Did you mean 'realName'?")));

        // Formatting round-trips selective imports and library exports.
        const string SelectiveSource = "import \"kit\" { publicSum } as k\nexport publicSum\n";
        var formatted = PuckFormat.Format(source: SelectiveSource);

        Assert.Equal(actual: formatted, expected: SelectiveSource);
        Assert.Equal(expected: formatted, actual: PuckFormat.Format(source: formatted));
    }
}
