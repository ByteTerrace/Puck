using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class SpatialProgramLoweringTests {
    private static SdfShadeProgram CompileShade(JsonObject json) {
        var key = json["prototypes"]![1]!["document"]!["palette"]![0]!["shade"]!.GetValue<string>();
        var shade = json["shades"]![key]!;

        return SdfShadeProgram.Compile(definition: shade.Deserialize(jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)!);
    }

    [Fact]
    public void LowersBlockExpressionAndSharedHelperBetweenShadeAndScatter() {
        const string Source = """
            schema: "puck.world.definition.v1"
            documentId: "spatial-lowering-laws"

            function sharedSlopeMask(slope, lo, hi, width) =
              smoothstep(lo - width * 0.5, lo + width * 0.5, slope) *
              (1 - smoothstep(hi - width * 0.5, hi + width * 0.5, slope))

            function makeScatter(maxSlope) = {
              density: sharedSlopeMask(surface.slope, 10, maxSlope, 4) * (0.5 + 0.5 * field("moisture", surface.position))
              scale: 0.85 + 0.3 * hash01(sample.cellId)
              materialOffset: floor(hash01(sample.cellId) * 2)
            }

            shade template sharedShade(maxSlope) {
              surface {
                let m = sharedSlopeMask(acos(clamp(surface.normal.y, -1, 1)) * 57.29578, 10, maxSlope, 4)
                albedo: mix(material.albedo, #6B7077, m)
              }
            }

            state {
              lattices [
                field(name: "terrain", origin: [-32, 0, -32], cellSize: 2, width: 32, depth: 32)
              ]
              world {
                row {
                  name: "moisture"
                  kind: "Fixed"
                  domain: cellsOf(topology: terrain)
                  field { initial: 0.75, min: 0, max: 1 }
                }
              }
            }

            prototypes {
              prototype "rock" {
                document {
                  schema: "puck.creation.v2"
                  palette [ { color: "#777777" } ]
                  shape Box "box" { scale [0.5, 0.4, 0.5] }
                }
              }
              prototype "ground" {
                document {
                  schema: "puck.creation.v2"
                  palette [ { color: "#4D6B3C", shade: sharedShade(45) } ]
                  shape Box "floor" { scale [32, 1, 32] }
                }
              }
            }

            placements {
              placement "blockScatter" {
                prototypeId: "rock"
                position [0, 0, 0]
                yawDegrees: 0
                scale: 1
                scatter {
                  minSpacing: 3
                  domain: Planar
                  bounds { min [-16, 0, -16], max [16, 10, 16] }
                  program {
                    let mask = sharedSlopeMask(surface.slope, 15, 50, 6)
                    density: mask * saturate(0.5 + 0.5 * lattice(surface.position * 0.1, uint(11)))
                    tilt: mask * 8
                  }
                }
              }
              placement "exprScatter" {
                prototypeId: "rock"
                position [0, 0, 0]
                yawDegrees: 0
                scale: 1
                scatter {
                  minSpacing: 4
                  domain: Planar
                  bounds { min [-16, 0, -16], max [16, 10, 16] }
                  program: makeScatter(45)
                }
              }
            }
            """;

        var compilation = WorldCompileSession.Shared.Compile(Source, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport());
        var shade = CompileShade(json: compilation.Json!);

        Assert.NotNull(@object: shade);

        var def = JsonSerializer.Deserialize(node: compilation.Json!, jsonTypeInfo: WorldJsonContext.Default.WorldDefinition)!;

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: def, reason: out var reason), userMessage: reason);

        var blockProgram = def.Placements[0].Scatter!.Program!;
        var exprProgram = def.Placements[1].Scatter!.Program!;

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: blockProgram, program: out var compiledBlock, reason: out var blockErr), userMessage: blockErr);
        Assert.True(condition: compiledBlock!.ReadsSurface);

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: exprProgram, program: out var compiledExpr, reason: out var exprErr), userMessage: exprErr);
        Assert.True(condition: compiledExpr!.ReadsSurface);
        var fieldRef = Assert.Single(collection: compiledExpr.ReferencedFields);

        Assert.Equal(actual: fieldRef, expected: (null, "moisture"));
    }
    [Fact]
    public void LowersBlueNoisePoints2DAnd3DBuiltinsDeterministically() {
        var lowered = WorldSources.LowerClean(body: """
            _pts2: blueNoisePoints(width: 16, depth: 16, minSpacing: 3, seed: 41, worldSeed: 99)
            _pts3: blueNoisePoints3D(width: 8, height: 6, depth: 8, minSpacing: 2.5, seed: 41, worldSeed: 99)
            """);

        var pts2 = Assert.IsType<JsonArray>(@object: lowered["_pts2"]);
        var pts3 = Assert.IsType<JsonArray>(@object: lowered["_pts3"]);

        Assert.NotEmpty(collection: pts2);
        Assert.NotEmpty(collection: pts3);

        var expected2 = new List<ProgressiveBlueNoiseSample2D>();
        var half8 = FixedQ4816.FromInteger(value: 8L);

        ProgressiveBlueNoise.SampleRegion2D(
            minX: -half8,
            minZ: -half8,
            maxX: half8,
            maxZ: half8,
            spacing: FixedQ4816.FromInteger(value: 3L),
            seed: 41u ^ PackedIntPair.FoldXor(value: 99UL),
            destination: expected2
        );
        Assert.Equal(expected: expected2.Count, actual: pts2.Count);
        for (var i = 0; (i < expected2.Count); i++) {
            Assert.Equal(expected: ((double)expected2[i].X), actual: Convert.ToDouble(value: pts2[i]![0]!.GetValue<object>(), provider: System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(expected: 0d, actual: Convert.ToDouble(value: pts2[i]![1]!.GetValue<object>(), provider: System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(expected: ((double)expected2[i].Z), actual: Convert.ToDouble(value: pts2[i]![2]!.GetValue<object>(), provider: System.Globalization.CultureInfo.InvariantCulture));
        }
    }
    [Fact]
    public void LowersTerrainBandMaskAcrossShadeAndSpatialAndFoldsUnusedReadings() {
        const string Source = """
            schema: "puck.world.definition.v1"
            documentId: "terrain-band-mask-folding"

            import "terrain"
            import "scatter"

            let slopeBand = terrainBand("#7E776E", slope: [20, 90], slopeWidth: 8)
            let ridgeBand = terrainBand("#AAA093", slope: [0, 42], curvature: [0.035, 2], curvatureWidth: 0.04)

            shade template bandMaskPreview() {
              surface {
                let slopeAngle = acos(clamp(surface.normal.y, -1, 1)) * 57.29578
                albedo = material.albedo * terrainBandMask(
                  slopeBand,
                  slopeAngle,
                  surface.position.y,
                  surface.curvature,
                  surface.position,
                  terrainBreakup,
                  surface.footprint
                )
              }
            }

            prototypes {
              prototype "ground" {
                document {
                  name: "ground"
                  schema: "puck.creation.v2"
                  palette [
                    { color: "#687344", shade: bandMaskPreview() }
                  ]
                  shape Box "box" {
                    material: 0
                    scale [20, 1, 20]
                  }
                }
              }
              prototype "rock" {
                document {
                  name: "rock"
                  schema: "puck.creation.v2"
                  palette [ { color: "#7E776E" } ]
                  shape Box "box" {
                    material: 0
                    scale [0.5, 0.5, 0.5]
                  }
                }
              }
            }

            placements {
              placement "ground" {
                prototype: "ground"
                position [0, 0, 0]
                solid
              }
              placement "slope-rocks" {
                prototype: "rock"
                position [0, 0, 0]
                groundScatter(
                  bounds: scatterBounds([-10, -2, -10], [10, 4, 10]),
                  minSpacing: 2,
                  program: { density: terrainBandScatterDensity(slopeBand) }
                )
              }
              placement "ridge-rocks" {
                prototype: "rock"
                position [0, 0, 0]
                groundScatter(
                  bounds: scatterBounds([-10, -2, -10], [10, 4, 10]),
                  minSpacing: 2,
                  program: { density: terrainBandScatterDensity(ridgeBand) }
                )
              }
            }
            """;

        var compilation = WorldCompileSession.Shared.Compile(
            cancellationToken: TestContext.Current.CancellationToken,
            source: Source,
            sourcePath: Puck.RepositoryPaths.Resolve(relativePath: "worlds/standard/terrain-band-mask-test.puck")
        );

        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport(Source));

        var shadeKey = compilation.Json!["prototypes"]![0]!["document"]!["palette"]![0]!["shade"]!.GetValue<string>();
        var shadeJson = compilation.Json!["shades"]![shadeKey]!;
        var compiledShade = SdfShadeProgram.Compile(definition: System.Text.Json.JsonSerializer.Deserialize(
            jsonTypeInfo: Puck.World.Authoring.CreationJsonContext.Document.SdfShadeDefinition,
            node: shadeJson
        )!);
        var shadeText = shadeJson.ToJsonString();

        Assert.NotNull(@object: compiledShade);
        Assert.DoesNotContain(actualString: shadeText, comparisonType: StringComparison.Ordinal, expectedSubstring: "surface.curvature");
        Assert.DoesNotContain(actualString: shadeText, comparisonType: StringComparison.Ordinal, expectedSubstring: "2654435840");

        var rows = Assert.IsType<JsonArray>(@object: compilation.Json!["placements"]!["rows"]);
        var slopeProgramNode = rows[1]!["scatter"]!["program"]!;
        var ridgeProgramNode = rows[2]!["scatter"]!["program"]!;
        var slopeDef = System.Text.Json.JsonSerializer.Deserialize(
            jsonTypeInfo: Puck.World.WorldJsonContext.Default.SdfSpatialProgramDefinition,
            node: slopeProgramNode
        )!;
        var ridgeDef = System.Text.Json.JsonSerializer.Deserialize(
            jsonTypeInfo: Puck.World.WorldJsonContext.Default.SdfSpatialProgramDefinition,
            node: ridgeProgramNode
        )!;

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: slopeDef, program: out var compiledSlope, reason: out var slopeErr), userMessage: slopeErr);
        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: ridgeDef, program: out var compiledRidge, reason: out var ridgeErr), userMessage: ridgeErr);
        Assert.True(condition: compiledSlope!.ReadsSurface);
        Assert.False(condition: compiledSlope.ReadsCurvature);
        Assert.True(condition: (compiledSlope.StepCount < 128), userMessage: $"Expected CSE to compact slope-only program, got {compiledSlope.StepCount} steps.");
        Assert.True(condition: compiledRidge!.ReadsSurface);
        Assert.True(condition: compiledRidge.ReadsCurvature);
        Assert.True(condition: (compiledRidge.StepCount < 160), userMessage: $"Expected CSE to compact ridge program, got {compiledRidge.StepCount} steps.");

        var slopeText = slopeProgramNode.ToJsonString();

        Assert.Contains(actualString: slopeText, comparisonType: StringComparison.Ordinal, expectedSubstring: "2654435769");
        Assert.DoesNotContain(actualString: slopeText, comparisonType: StringComparison.Ordinal, expectedSubstring: "2654435840");
    }
}
