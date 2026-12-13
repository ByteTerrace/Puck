using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Holds shade lowering to its closures: identical closures reuse one lowering while a distinct capture
/// changes the program, and a shade refusal names the library source it came from.</summary>
public sealed class ShadeGradientTests {
    [Fact]
    public void IdenticalShadeClosuresReuseLoweringAndDistinctCapturesChangeTheProgram() {
        var reused = Lower(first: "offset(0.2)", second: "offset(0.2)");
        var separatelyLowered = Lower(first: "offset(0.2)", second: "anotherOffset(0.2)");
        var distinct = Lower(first: "offset(0.2)", second: "offset(0.4)");

        Assert.True(condition: System.Text.Json.Nodes.JsonNode.DeepEquals(node1: reused.Json, node2: separatelyLowered.Json));
        Assert.True(condition: (reused.EvaluationWork < separatelyLowered.EvaluationWork));
        Assert.Single(collection: reused.Json!["shades"]!.AsObject());
        Assert.Equal(2, distinct.Json!["shades"]!.AsObject().Count);

        static WorldCompilation Lower(string first, string second) {
            var source = $$"""
                schema: "puck.world.definition.v1"
                documentId: "shade-closure-laws"
                function offset(k) = x => x + k
                function anotherOffset(k) = x => x + k
                function apply(f, x) = f(x)
                shade template materialSample(f) {
                  surface { roughness = f(apply(abs, surface.position.x)) }
                }
                prototypes { prototype "p" { document {
                  palette [
                    { color: "#808080", shade: materialSample({{first}}) }
                    { color: "#808081", shade: materialSample({{second}}) }
                  ]
                  shape Box "box" { scale [1, 1, 1] }
                } } }
                """;
            var result = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(condition: result.Success, userMessage: result.Diagnostics.FormatReport(source));
            return result;
        }
    }
    [Fact]
    public void AShadeRefusalNamesItsLibrarySource() {
        using var directory = new TemporaryDirectory(prefix: "puck-shade-diagnostic-");
        var library = Path.Combine(path1: directory.RootPath, path2: "shade.puck");
        var root = Path.Combine(path1: directory.RootPath, path2: "root.puck");

        File.WriteAllText(contents: """
            shade template sample() {
              surface { roughness = missingShadeOperation(0) }
            }
            """, path: library);
        var result = WorldCompileSession.Shared.Compile(source: """
            schema: "puck.world.definition.v1"
            documentId: "shade-diagnostic-law"
            import "shade"
            prototypes { prototype "p" { document {
              palette [ { color: "#808080", shade: sample() } ]
              shape Box "box" { scale [1, 1, 1] }
            } } }
            """, sourcePath: root, cancellationToken: TestContext.Current.CancellationToken);

        var refusal = Assert.Single(collection: result.Diagnostics, predicate: static diagnostic => (diagnostic.Code == "PUCK126"));

        Assert.Equal(expected: library, actual: refusal.SourcePath);
        Assert.Equal(expected: 2, actual: refusal.Span.Line);
    }
}
