using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Lowering;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class KeptExpansionLawTests {
    private const string DiskSource = """
        let appearance = "warm"
        template child(value) { description: $"{value}-{sum(range(0, 16))}" }
        template parent() { child(appearance) }
        template independent() { title: $"stable-{sum(range(0, 16))}" }
        template counters() { state { world { slot Counter[0..2] = 0 } } }
        counters()
        metadata { parent() independent() }
        """;

    [Fact]
    public async Task ANewProcessProvesKeptExpansionsAgainAfterAnEdit() {
        using var files = new TemporaryDirectory();
        var root = files.WriteText(name: "root.puck", text: DiskSource);
        var first = await CompileInChild(directory: files.RootPath);
        var warm = await CompileInChild(directory: files.RootPath);

        Assert.Equal(expected: first.Output, actual: warm.Output);
        Assert.True(condition: warm.Served > first.Served);
        Assert.True(condition: warm.Recorded < first.Recorded);

        var edited = DiskSource.Replace(oldValue: "\"warm\"", newValue: "\"cool\"", comparisonType: StringComparison.Ordinal);
        File.WriteAllText(path: root, contents: edited);
        var changed = await CompileInChild(directory: files.RootPath);
        var fresh = new WorldCompileSession().Compile(source: edited, sourcePath: root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: changed.Served > first.Served);
        Assert.True(condition: changed.Recorded > warm.Recorded);
        Assert.True(condition: changed.Missed > warm.Missed);
        Assert.NotEqual(expected: first.Output, actual: changed.Output);
        Assert.Equal(expected: Snapshot(compilation: fresh), actual: changed.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewProcessProvesExternalFactsAgain(bool changeAnnotation) {
        using var files = new TemporaryDirectory();
        var fact = (changeAnnotation ? "annotation" : "input");
        var guest = files.WriteText(name: "guest.wat", text: "(module)");
        var first = await CompileInChild(directory: files.RootPath, fact: fact);
        var pack = Assert.Single(collection: Directory.EnumerateFiles(path: files.RootPath, searchPattern: "*.kept", searchOption: SearchOption.AllDirectories));
        var old = DateTime.UnixEpoch.AddDays(value: 1);
        File.SetLastWriteTimeUtc(path: pack, lastWriteTimeUtc: old);
        var warm = await CompileInChild(directory: files.RootPath, fact: fact);

        Assert.Equal(expected: first.Output, actual: warm.Output);
        Assert.Equal(expected: 1, actual: warm.Served);
        Assert.Equal(expected: 0, actual: warm.Recorded);
        Assert.True(condition: (File.GetLastWriteTimeUtc(path: pack) > old));

        if (!changeAnnotation) { File.WriteAllText(path: guest, contents: "(module (func))"); }
        File.SetLastWriteTimeUtc(path: pack, lastWriteTimeUtc: old);
        var changed = await CompileInChild(directory: files.RootPath, fact: fact, annotation: "changed");

        Assert.Equal(expected: 0, actual: changed.Served);
        Assert.Equal(expected: 1, actual: changed.Missed);
        Assert.NotEqual(expected: first.Output, actual: changed.Output);
        Assert.Equal(expected: old, actual: File.GetLastWriteTimeUtc(path: pack));
        var kept = await CompileInChild(directory: files.RootPath, fact: fact, annotation: "changed");
        Assert.Equal(expected: changed.Output, actual: kept.Output);
        Assert.Equal(expected: 1, actual: kept.Served);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewProcessRebuildsDamagedKeptRecords(bool damageIndex) {
        using var files = new TemporaryDirectory();
        _ = files.WriteText(name: "root.puck", text: DiskSource);
        var first = await CompileInChild(directory: files.RootPath);
        var warm = await CompileInChild(directory: files.RootPath);
        var cache = Path.Combine(files.RootPath, "compilations");

        foreach (var path in Directory.EnumerateFiles(path: cache, searchPattern: "*.kept", searchOption: SearchOption.AllDirectories)) {
            using var pack = File.Open(path: path, mode: FileMode.Open, access: FileAccess.ReadWrite);
            if (damageIndex) {
                pack.SetLength(value: (pack.Length - 1));
            } else {
                var value = pack.ReadByte();
                pack.Position = 0;
                pack.WriteByte(value: (byte)(value ^ 1));
            }
        }

        var recovered = await CompileInChild(directory: files.RootPath);
        Assert.Equal(expected: first.Output, actual: recovered.Output);
        Assert.True(condition: recovered.Recorded > warm.Recorded);
    }

    private static async Task<(long Served, long Recorded, long Missed, string Output)> CompileInChild(
        string directory, string? fact = null, string annotation = "original") {
        var info = new ProcessStartInfo(fileName: "dotnet") {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { typeof(KeptExpansionLawTests).Assembly.Location, "--filter-method",
                $"{typeof(KeptExpansionLawTests).FullName}.{nameof(CompileChild)}", "--explicit", "only" }) {
            info.ArgumentList.Add(item: argument);
        }
        var cancellation = TestContext.Current.CancellationToken;
        using var process = Process.Start(startInfo: info)!;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken: cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken: cancellation);
        await process.StandardInput.WriteLineAsync(buffer: directory.AsMemory(), cancellationToken: cancellation);
        if (fact is not null) {
            await process.StandardInput.WriteLineAsync(buffer: fact.AsMemory(), cancellationToken: cancellation);
            await process.StandardInput.WriteLineAsync(buffer: annotation.AsMemory(), cancellationToken: cancellation);
        }
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken: cancellation);
        var printed = $"{await stdout}{await stderr}";
        Assert.True(condition: (process.ExitCode == 0), userMessage: printed);
        Assert.Contains(expectedSubstring: "succeeded: 1", actualString: printed);

        using var reader = new BinaryReader(input: File.OpenRead(path: Path.Combine(directory, "result")));
        return (reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadString());
    }

    [Fact(Explicit = true)]
    public async Task CompileChild() {
        var cancellation = TestContext.Current.CancellationToken;
        var directory = (await Console.In.ReadLineAsync(cancellationToken: cancellation))!;
        var fact = await Console.In.ReadLineAsync(cancellationToken: cancellation);
        Puck.Assets.DerivedBytes.DefaultDirectory = Path.Combine(directory, "derived");
        var session = new WorldCompileSession(directory: Path.Combine(directory, "compilations"));
        using var writer = new BinaryWriter(output: File.Create(path: Path.Combine(directory, "result")));

        if (fact is not null) {
            var annotation = await Console.In.ReadLineAsync(cancellationToken: cancellation);
            using var batch = session.OpenKept(vocabulary: WorldDocumentVocabulary.Instance)!;
            var scope = Scope(store: session.Kept, persistence: batch);
            LawInput.Set(scope: scope, value: annotation);
            var result = Expand(scope: scope, sink: (_, target, local) => target["answer"] = (fact == "annotation")
                ? LawInput.Read(scope: local)
                : Encoding.UTF8.GetString(bytes: Puck.Assets.CompileInputs.ReadAllBytes(path: Path.Combine(directory, "guest.wat"))));
            batch.Complete();
            writer.Write(value: (long)scope.Budget.KeptServed);
            writer.Write(value: (long)scope.Budget.KeptRecorded);
            writer.Write(value: (long)scope.Budget.KeptMissed);
            writer.Write(value: result.ToJsonString());
        } else {
            var compilation = session.CompileFile(path: Path.Combine(directory, "root.puck"), cancellationToken: cancellation);
            Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport(filePath: "root.puck"));
            writer.Write(value: compilation.KeptServed);
            writer.Write(value: WorldBootWork.Process.Read(kind: WorldBootWork.KeptRecorded));
            writer.Write(value: WorldBootWork.Process.Read(kind: WorldBootWork.KeptMissed));
            writer.Write(value: Snapshot(compilation: compilation));
        }
        // Give this law a completed publication even when the ordinary exit budget would drop some writes.
        Assert.True(condition: WorldCompileSession.PublishKeptEvaluations(timeout: TimeSpan.FromSeconds(seconds: 30)));
    }

    private static string Snapshot(WorldCompilation compilation) => JsonSerializer.Serialize(value: new {
        Json = compilation.RequireJson().ToJsonString(),
        Origins = compilation.SourceMap.Snapshot().OrderBy(keySelector: static entry => entry.Key, comparer: StringComparer.Ordinal),
        Work = compilation.EvaluationWork,
    });

    [Fact]
    public void ABindingChainUsesTheReadersActiveEvaluationDepth() {
        var source = new StringBuilder("let f00 = 1\n");
        var calls = string.Concat(Enumerable.Repeat(element: "absolute(", count: 8));
        var closes = new string(c: ')', count: 8);
        for (var index = 1; index <= 44; index++) {
            source.AppendLine($"let f{index:00} = {calls}f{(index - 1):00}{closes}");
        }
        const string Call = "\ntemplate start() { description: $\"{which}-{sum(range(0, 16))}\" }\nmetadata { start() }\n";
        var shallow = (source.ToString() + "let which = f00" + Call);
        var deep = (source.ToString() + "let which = f44" + Call);
        var session = new WorldCompileSession();

        var cancellation = TestContext.Current.CancellationToken;
        Assert.True(condition: session.Compile(source: shallow, cancellationToken: cancellation).Success);
        Assert.True(condition: (session.Compile(source: shallow, cancellationToken: cancellation).KeptServed > 0));
        var served = session.Compile(source: deep, cancellationToken: cancellation);
        var fresh = new WorldCompileSession().Compile(source: deep, cancellationToken: cancellation);
        var refusal = Assert.Single(collection: fresh.Diagnostics, predicate: static item => (item.Code == PuckDiagnosticCodes.EvaluationLimit));

        Assert.Contains(expectedSubstring: "Evaluation nests at most", actualString: refusal.Message);
        Assert.Equal(expected: fresh.Diagnostics.Select(selector: static item => (item.Code, item.Span, item.Message)),
            actual: served.Diagnostics.Select(selector: static item => (item.Code, item.Span, item.Message)));
    }

    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [Theory]
    public void UnsupportedScalarsLeaveTheExpansionUnkept(string spelling) {
        var unsupported = spelling switch {
            "nan" => JsonValue.Create(value: double.NaN),
            "infinity" => JsonValue.Create(value: float.PositiveInfinity),
            _ => NonScalarElement(spelling: spelling),
        };
        var store = new DocumentKeptEvaluations();
        for (var attempt = 0; attempt < 2; attempt++) {
            var scope = Scope(store: store);
            var result = Expand(scope: scope, sink: (_, target, _) => {
                target["unsupported"] = unsupported;
                target["tail"] = "tail";
            });

            Assert.Same(expected: unsupported, actual: result["unsupported"]);
            Assert.Equal(expected: "tail", actual: result["tail"]!.GetValue<string>());
            Assert.Equal(expected: 0, actual: scope.Budget.KeptServed);
            result.Clear();
        }
    }

    [Fact]
    public void ATemplateWritingAnOlderBindingChainRunsOnEveryCompile() {
        var store = new DocumentKeptEvaluations();
        for (var attempt = 0; attempt < 2; attempt++) {
            var scope = Scope(store: store);
            _ = Expand(scope: scope, sink: (_, target, _) => {
                scope.Constants["older"] = new LiteralExpressionNode(Value: 42L);
                target["result"] = true;
            });

            Assert.True(condition: scope.TryReadBinding(name: "older", value: out var value));
            Assert.Equal(expected: 42L, actual: value!.GetValue<long>());
        }
    }

    // A binding the session keeps, whose value carries a file path its module writes.
    private const string BoardModule = """
        let files = map(range(0, 16), index => "board.graph.json")

        module board() {
          views {
            graph "board" {
              source: files[3]
            }
          }
        }
        """;

    private static JsonObject CompileRoot(WorldCompileSession session, string path, Action<WorldCompilation>? inspect = null) {
        var source = File.ReadAllText(path: path);
        var compilation = session.Compile(source: source, sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(sourceText: source));
        inspect?.Invoke(compilation);
        return compilation.RequireJson();
    }

    // What a session kept while compiling a root beside a module reads no answer about that root: served to a root in
    // another directory, the module's expansion re-expresses its file path for that root, as a compile from nothing does.
    [Fact]
    public void AnExpansionKeptBesideOneRootRelocatesItsPathsForARootElsewhere() {
        using var directory = new TemporaryDirectory();
        _ = directory.WriteText(name: "modules/board.puck", text: BoardModule);
        var beside = directory.WriteText(name: "modules/world.puck", text: WorldSources.Header + "import \"board\"\nuse board()\n");
        var far = directory.WriteText(name: "far/world.puck", text: WorldSources.Header + "import \"../modules/board\"\nuse board()\n");
        var session = new WorldCompileSession();

        Assert.Equal(expected: "board.graph.json", actual: CompileRoot(path: beside, session: session)["views"]!["graphs"]![0]!["source"]!.GetValue<string>());
        var served = CompileRoot(path: far, session: session, inspect: static compilation => Assert.True(condition: (compilation.KeptServed > 0)));

        Assert.Equal(expected: CompileRoot(path: far, session: new WorldCompileSession()).ToJsonString(), actual: served.ToJsonString());
        Assert.Equal(expected: "../modules/board.graph.json", actual: served["views"]!["graphs"]![0]!["source"]!.GetValue<string>());
    }

    // A file a kept expansion read, by whichever reader (an addon's pin reads its module through CompileInputs), is a fact
    // of its record: after an edit to the file the expansion runs again and writes what the file holds now; while the
    // file is unchanged it is served.
    [Fact]
    public void AFileAKeptExpansionReadIsAFactOfItsRecord() {
        using var directory = new TemporaryDirectory();
        var store = new DocumentKeptEvaluations();
        var module = directory.PathOf(name: "guest.wat");

        foreach (var (text, served) in (ReadOnlySpan<(string, bool)>)[("(module)", false), ("(module)", true), ("(module (func))", false), ("(module)", true)]) {
            var bytes = Encoding.UTF8.GetBytes(s: text);

            _ = directory.WriteBytes(bytes: bytes, name: "guest.wat");
            var scope = Scope(store: store);
            var result = Expand(scope: scope, sink: (_, target, _) => target["hash"] = Puck.Assets.ContentPin.Compute(content: Puck.Assets.CompileInputs.ReadAllBytes(path: module)).ToString());

            Assert.Equal(expected: Puck.Assets.ContentPin.Compute(content: bytes).ToString(), actual: result["hash"]!.GetValue<string>());
            Assert.Equal(expected: served, actual: (scope.Budget.KeptServed > 0));
        }
    }

    private static readonly DocumentAnnotation<string> LawInput = DocumentAnnotation<string>.Input(name: "KeptExpansionLawInput", digest: DocumentCatalogDigests.Text);
    private static readonly DocumentAnnotation<string> LawPosition = DocumentAnnotation<string>.Context(name: "KeptExpansionLawPosition", digest: DocumentCatalogDigests.Text);

    // An annotation a kept expansion read is a fact of its record, an input wherever it was set and a position held
    // before the expansion began: served only where the annotation holds what it held.
    [Fact]
    public void AnAnnotationAKeptExpansionReadIsAFactOfItsRecord() {
        foreach (var key in (ReadOnlySpan<DocumentAnnotation<string>>)[LawInput, LawPosition]) {
            var store = new DocumentKeptEvaluations();

            foreach (var (value, served) in (ReadOnlySpan<(string, bool)>)[("a", false), ("a", true), ("b", false), ("a", true)]) {
                var scope = Scope(store: store);
                using var held = ((key.Kind == DocumentAnnotationKind.Context) ? key.Hold(scope: scope, value: value) : default);

                if (key.Kind == DocumentAnnotationKind.Input) { key.Set(scope: scope, value: value); }
                var result = Expand(scope: scope, sink: (_, target, local) => target["read"] = key.Read(scope: local));

                Assert.Equal(expected: value, actual: result["read"]!.GetValue<string>());
                Assert.Equal(expected: served, actual: (scope.Budget.KeptServed > 0));
            }
        }
    }

    private static JsonValue NonScalarElement(string spelling) {
        using var document = JsonDocument.Parse(json: spelling);
        // JsonValue.Create rejects containers directly. A vocabulary can still supply a wrapped element.
        var wrapper = typeof(JsonValue).Assembly.GetType(name: "System.Text.Json.Nodes.JsonValueCustomized`1")!.MakeGenericType(typeof(JsonElement));
        return (JsonValue)Activator.CreateInstance(type: wrapper, bindingAttr: (BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            binder: null, args: [document.RootElement.Clone(), JsonSerializerOptions.Default.GetTypeInfo(type: typeof(JsonElement)), null], culture: null)!;
    }

    private static DocumentScope Scope(DocumentKeptEvaluations store, IDocumentKeptPersistence? persistence = null) {
        var scope = new DocumentScope(vocabulary: WorldDocumentVocabulary.Instance) {
            Budget = new DocumentEvaluationBudget { Kept = store, KeptPersistence = persistence },
        };

        scope.IndexDeclarations(statements: PuckParser.ParseDocument(source: "template sample() { metadata {} }", vocabulary: scope.Vocabulary).Statements);
        return scope;
    }

    private static JsonObject Expand(DocumentScope scope, Action<StatementNode, JsonObject, DocumentScope> sink) {
        var overlay = new JsonObject();
        var call = new CallExpressionNode("sample", [], 0, 8, 1, 1);

        _ = DocumentLowering.ExpandTemplateOverlay(call: call, overlay: ref overlay, scope: scope,
            sink: (statement, target, local) => {
                local.Budget.Spend(count: 32, span: statement.Span);
                sink(statement, target, local);
            }, entries: null, context: "law", landing: new JsonObject(), replay: static (_, _, _, _) => null, proving: false);
        return overlay;
    }
}
