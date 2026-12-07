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

    private const string BoardModule = """
        template boardView() {
          views {
            graph "board" {
              source: "board.graph.json"
            }
          }
        }

        module board() {
          boardView()
        }
        """;

    private static JsonObject CompileRoot(WorldCompileSession session, string path) {
        var source = File.ReadAllText(path: path);
        var compilation = session.Compile(source: source, sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(sourceText: source));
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
        var served = CompileRoot(path: far, session: session);

        Assert.Equal(expected: CompileRoot(path: far, session: new WorldCompileSession()).ToJsonString(), actual: served.ToJsonString());
        Assert.Equal(expected: "../modules/board.graph.json", actual: served["views"]!["graphs"]![0]!["source"]!.GetValue<string>());
    }

    // A kept expansion that pinned an addon's module read that module's bytes: after an edit to them, the session's next
    // compile pins the bytes the module holds now.
    [Fact]
    public void AnAddonPinnedInsideAKeptExpansionFollowsItsModulesBytes() {
        using var directory = new TemporaryDirectory();
        const string Source = """
            schema: "puck.world.definition.v1"
            template guest() {
              addon "guest" {
                modulePath: "guest.wat"
                hash: auto
              }
            }
            guest()
            """;
        var root = directory.WriteText(name: "world.puck", text: Source);
        var session = new WorldCompileSession();

        foreach (var text in (ReadOnlySpan<string>)["(module)", "(module (func))", "(module)"]) {
            var bytes = Encoding.UTF8.GetBytes(s: text);

            _ = directory.WriteBytes(bytes: bytes, name: "guest.wat");
            Assert.Equal(expected: Puck.Assets.ContentPin.Compute(content: bytes).ToString(),
                actual: CompileRoot(path: root, session: session)["addons"]![0]!["hash"]!.GetValue<string>());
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
