using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
