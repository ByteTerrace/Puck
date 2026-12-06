using System.Text.Json.Nodes;
using Puck.World.Transpiler;
using Puck.World.Transpiler.Decompiler;
using Xunit;

namespace Puck.World.Games.Tests;

public sealed partial class WorldDecompileRoundTripLawTests {
    [Fact]
    public void GenericPlacementRowsRetainQuotedPrototypeNamesAndExplicitNulls() {
        var original = JsonNode.Parse(json: """
            {
              "schema": "puck.world.definition.v1",
              "placements": {
                "rows": [
                  { "id": "tile", "prototypeId": "floor", "distribution": null }
                ]
              }
            }
            """)!.AsObject();
        // The explicit null keeps the placement in the generic row form used by a serialized live world.
        var printed = WorldDecompiler.Decompile(root: original);
        var compiled = WorldCompileSession.Shared.Compile(source: printed, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: string.Join(separator: "\n", values: compiled.Diagnostics));
        var restored = compiled.RequireJson();

        Assert.Equal(expected: "floor", actual: restored["placements"]!["rows"]![0]!["prototypeId"]!.GetValue<string>());
        Assert.True(condition: JsonNode.DeepEquals(node1: original, node2: restored), userMessage: printed);
    }
    // A full scatter program is a tree of shade expressions whose value enums (a literal's type, a shape's primitive) a
    // source writes bare, so printing one quoted refuses to compile as a closed-vocabulary word written as a string.
    [Fact]
    public void AFullScatterProgramSurvivesDecompileAndCompile() {
        var path = RepositoryPaths.Resolve(relativePath: "worlds/debug/labs/highland.puck");
        var original = WorldCompileSession.Shared.CompileFile(
            cancellationToken: TestContext.Current.CancellationToken,
            path: path
        ).RequireJson();

        Assert.Contains(
            expectedSubstring: "\"program\"",
            actualString: original["placements"]!.ToJsonString()
        );

        var printed = WorldDecompiler.Decompile(root: original);
        var compiled = WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: printed,
            sourcePath: path
        );

        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: string.Join(separator: "\n", values: compiled.Diagnostics));
        Assert.Equal(
            actual: compiled.RequireJson()["placements"]!.ToJsonString(),
            expected: original["placements"]!.ToJsonString()
        );
    }
}
