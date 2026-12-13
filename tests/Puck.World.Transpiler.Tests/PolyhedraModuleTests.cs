using System.Text.Json.Nodes;
using Puck.SignedDistance;
using Puck.World.Transpiler.Validation;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Verifies <c>worlds/standard/polyhedra.puck</c>: importing it compiles every tabletop die and faceted
/// gem-cut template to valid <c>puck.creation.v2</c> documents carrying <see cref="SdfSolidPrimitive.Polyhedron"/>
/// shapes, and passes semantic world validation.</summary>
public sealed class PolyhedraModuleTests {
    private static string WorldsDirectory() {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(path: Path.Combine(path1: directory, path2: "worlds", path3: "standard", path4: "polyhedra.puck"))) {
            directory = (Path.GetDirectoryName(path: directory) ?? throw new DirectoryNotFoundException(message: "worlds/standard/polyhedra.puck not found above the test assembly."));
        }

        return Path.Combine(path1: directory, path2: "worlds");
    }

    [Fact]
    public void ImportingStandardPolyhedraCompilesAndValidatesAllDiceAndGemTemplates() {
        var sourcePath = Path.Combine(path1: WorldsDirectory(), path2: "_synthetic_polyhedra_test.puck");
        const string Source = """
            schema: "puck.world.definition.v1"

            import "standard/polyhedra"

            prototypes {
              polyhedronDie(id: "die_custom", solid: Cuboctahedron)
              dieD4(id: "d4")
              dieD6(id: "d6")
              dieD8(id: "d8")
              dieD12(id: "d12")
              dieD20(id: "d20")
              octahedronGem(id: "gem_oct")
              emeraldCutGem(id: "gem_emerald")
              roseCutGem(id: "gem_rose")
              brilliantGem(id: "gem_brilliant")
            }

            placements {
              placement "d4" { prototype: "d4" position [0, 0, 0] solid }
              placement "d6" { prototype: "d6" position [0.5, 0, 0] solid }
              placement "d8" { prototype: "d8" position [1.0, 0, 0] solid }
              placement "d12" { prototype: "d12" position [1.5, 0, 0] solid }
              placement "d20" { prototype: "d20" position [2.0, 0, 0] solid }
              placement "die_custom" { prototype: "die_custom" position [2.5, 0, 0] solid }
              placement "gem_oct" { prototype: "gem_oct" position [3.0, 0, 0] solid }
              placement "gem_emerald" { prototype: "gem_emerald" position [3.5, 0, 0] solid }
              placement "gem_rose" { prototype: "gem_rose" position [4.0, 0, 0] solid }
              placement "gem_brilliant" { prototype: "gem_brilliant" position [4.5, 0, 0] solid }
            }
            """;

        var compilation = WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: Source,
            sourcePath: sourcePath
        );

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(Source));

        var json = compilation.RequireJson();
        var prototypes = Assert.IsType<JsonArray>(@object: json["prototypes"]);

        Assert.Equal(expected: 10, actual: prototypes.Count);

        foreach (var proto in prototypes) {
            var doc = Assert.IsType<JsonObject>(@object: proto!["document"]);
            var shapes = Assert.IsType<JsonArray>(@object: doc["shapes"]);

            Assert.Contains(collection: shapes, filter: shape => string.Equals(a: shape!["type"]?.ToString(), b: nameof(SdfSolidPrimitive.Polyhedron), comparisonType: StringComparison.Ordinal));
        }

        var composedOk = WorldSemanticValidator.TryComposeWorld(
            chain: out _,
            composed: out var composedTree,
            diagnostics: compilation.Diagnostics,
            loweredJson: json,
            sourceMap: compilation.SourceMap,
            sourcePath: sourcePath
        );

        Assert.True(condition: composedOk, userMessage: compilation.Diagnostics.FormatReport(Source));
        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(Source));
        Assert.NotNull(@object: composedTree);
    }
}
