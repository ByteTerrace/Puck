using System.Numerics;
using System.Text.Json.Nodes;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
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
            composedJson: out _,
            diagnostics: compilation.Diagnostics,
            loweredJson: json,
            sourceMap: compilation.SourceMap,
            sourcePath: sourcePath
        );

        Assert.True(condition: composedOk, userMessage: compilation.Diagnostics.FormatReport(Source));
        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(Source));
        Assert.NotNull(@object: composedTree);
    }

    // A compiled number, whichever numeric kind the document holds it as.
    private static float Number(JsonNode? node) => float.Parse(provider: System.Globalization.CultureInfo.InvariantCulture, s: node!.ToJsonString());

    // Each standard die lies on a face: its own field, built from the compiled shape (solid, radius, rounding, position
    // and rotation), reads zero across the ground under its centre, a flat face's contact, and positive just below it,
    // so it neither hovers nor sinks nor balances on an edge or a vertex.
    [Theory]
    [InlineData("dieD4")]
    [InlineData("dieD6")]
    [InlineData("dieD8")]
    [InlineData("dieD12")]
    [InlineData("dieD20")]
    public void AStandardDieLiesOnAFace(string template) {
        var sourcePath = Path.Combine(path1: WorldsDirectory(), path2: "_synthetic_polyhedra_rest_test.puck");
        var source = $$"""
            schema: "puck.world.definition.v1"

            import "standard/polyhedra"

            prototypes {
              {{template}}(id: "die")
            }
            """;
        var compilation = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: source, sourcePath: sourcePath);

        Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(source));

        var shape = Assert.IsType<JsonObject>(@object: compilation.RequireJson()["prototypes"]![0]!["document"]!["shapes"]![0]);
        var solid = Enum.Parse<SdfPolyhedron>(value: shape["polyhedron"]!.ToString());
        var radius = Number(node: shape["scale"]![0]);
        var rounding = ((shape["rounding"] is { } rounded) ? Number(node: rounded) : 0f);
        var position = new Vector3(x: Number(node: shape["position"]![0]), y: Number(node: shape["position"]![1]), z: Number(node: shape["position"]![2]));
        var rotation = ((shape["rotation"] is JsonArray turn)
            ? new Quaternion(x: Number(node: turn[0]), y: Number(node: turn[1]), z: Number(node: turn[2]), w: Number(node: turn[3]))
            : Quaternion.Identity);
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.ResetPoint().Polyhedron(material: material, radius: radius, rounding: rounding, solid: solid);

        var field = new SdfFieldEvaluator(program: builder.Build(), reading: SdfFieldReading.Contact);
        var unturn = Quaternion.Inverse(value: Quaternion.Normalize(value: rotation));

        float Distance(Vector3 world) {
            var local = Vector3.Transform(rotation: unturn, value: (world - position));

            Assert.True(condition: field.TryDistance(distance: out var distance, material: out _, position: FixedPosition.FromLocal(local: new FixedVector3(X: FixedQ4816.FromDouble(value: local.X), Y: FixedQ4816.FromDouble(value: local.Y), Z: FixedQ4816.FromDouble(value: local.Z)))));
            return ((float)((double)distance));
        }

        // A tenth of a millimetre: the stored turn's six places and the fixed-point field, far under a die's size.
        const float Contact = 0.0001f;

        for (var step = 0; (step <= 8); step++) {
            var reach = ((step == 0) ? 0f : (0.15f * radius));
            var angle = ((step * MathF.PI) / 4f);
            var ground = new Vector3(x: (reach * MathF.Cos(x: angle)), y: 0f, z: (reach * MathF.Sin(x: angle)));

            Assert.InRange(actual: Distance(world: ground), high: Contact, low: -Contact);
            Assert.True(condition: (Distance(world: (ground - new Vector3(x: 0f, y: 0.0005f, z: 0f))) > 0f), userMessage: $"{template} sinks below the ground at {ground}.");
        }
    }
}
