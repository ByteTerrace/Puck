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

    private static async Task<(long Served, long Recorded, long Missed, string Output)> CompileInChild(string directory) {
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
        // The parent waits for process exit, including the compile cache's ordinary exit drain.
        var cancellation = TestContext.Current.CancellationToken;
        var directory = (await Console.In.ReadLineAsync(cancellationToken: cancellation))!;
        Puck.Assets.DerivedBytes.DefaultDirectory = Path.Combine(directory, "derived");
        var compilation = new WorldCompileSession(directory: Path.Combine(directory, "compilations")).CompileFile(
            path: Path.Combine(directory, "root.puck"), cancellationToken: cancellation);
        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport(filePath: "root.puck"));

        using var writer = new BinaryWriter(output: File.Create(path: Path.Combine(directory, "result")));
        writer.Write(value: compilation.KeptServed);
        writer.Write(value: WorldBootWork.Process.Read(kind: WorldBootWork.KeptRecorded));
        writer.Write(value: WorldBootWork.Process.Read(kind: WorldBootWork.KeptMissed));
        writer.Write(value: Snapshot(compilation: compilation));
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

    private static JsonValue NonScalarElement(string spelling) {
        using var document = JsonDocument.Parse(json: spelling);
        // JsonValue.Create rejects containers directly. A vocabulary can still supply a wrapped element.
        var wrapper = typeof(JsonValue).Assembly.GetType(name: "System.Text.Json.Nodes.JsonValueCustomized`1")!.MakeGenericType(typeof(JsonElement));
        return (JsonValue)Activator.CreateInstance(type: wrapper, bindingAttr: (BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            binder: null, args: [document.RootElement.Clone(), JsonSerializerOptions.Default.GetTypeInfo(type: typeof(JsonElement)), null], culture: null)!;
    }

    private static DocumentScope Scope(DocumentKeptEvaluations store) {
        var scope = new DocumentScope(vocabulary: WorldDocumentVocabulary.Instance) { Budget = new DocumentEvaluationBudget { Kept = store } };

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
