using Puck.Maths;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class FixedSpatialProgramTests {
    private sealed class StubFieldReader(Dictionary<(string? Region, string Column), FixedQ4816> values) : ISpatialFieldReader {
        public bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value) {
            if (values.TryGetValue(key: (regionName, fieldRowName), value: out value)) {
                return true;
            }
            if ((regionName is null) && values.TryGetValue(key: ("terrain", fieldRowName), value: out value)) {
                return true;
            }
            value = FixedQ4816.Zero;
            return false;
        }
    }

    [Fact]
    public void IntrospectsSurfaceCurvatureAndFieldDependencies() {
        var pureDef = new SdfSpatialProgramDefinition(
            Name: "pure",
            Outputs: [
                new SdfSpatialOutput(
                    Name: "density",
                    Value: new SdfSpatialExpression(
                        Op: "+",
                        Args: [
                            new SdfSpatialExpression(Op: "literal", Number: 0.5f),
                            new SdfSpatialExpression(
                                Op: "*",
                                Args: [
                                    new SdfSpatialExpression(Op: "literal", Number: 0.25f),
                                    new SdfSpatialExpression(Op: "input", Name: "surface.footprint"),
                                ]
                            ),
                        ]
                    )
                ),
            ]
        );

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: pureDef, program: out var pure, reason: out var pureErr), userMessage: pureErr);
        Assert.False(condition: pure!.ReadsSurface);
        Assert.False(condition: pure.ReadsCurvature);
        Assert.Empty(collection: pure.ReferencedFields);

        var surfaceAndFieldDef = new SdfSpatialProgramDefinition(
            Name: "surfaceAndField",
            Outputs: [
                new SdfSpatialOutput(
                    Name: "density",
                    Value: new SdfSpatialExpression(
                        Op: "*",
                        Args: [
                            new SdfSpatialExpression(
                                Op: "step",
                                Args: [
                                    new SdfSpatialExpression(Op: "literal", Number: 0f),
                                    new SdfSpatialExpression(Op: "input", Name: "surface.curvature"),
                                ]
                            ),
                            new SdfSpatialExpression(
                                Op: "field",
                                Args: [new SdfSpatialExpression(Op: "input", Name: "surface.position")],
                                FieldName: "terrain",
                                ColumnName: "moisture"
                            ),
                        ]
                    )
                ),
            ]
        );

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: surfaceAndFieldDef, program: out var full, reason: out var fullErr), userMessage: fullErr);
        Assert.True(condition: full!.ReadsSurface);
        Assert.True(condition: full.ReadsCurvature);
        var fieldRef = Assert.Single(collection: full.ReferencedFields);

        Assert.Equal(actual: fieldRef, expected: ("terrain", "moisture"));
    }
    [Fact]
    public void EvaluatesDeterministicLatticeHashVectorBroadcastAndSafeSelect() {
        var point = new FixedVector3(
            X: FixedQ4816.FromDouble(value: 3.5),
            Y: FixedQ4816.FromDouble(value: -1.25),
            Z: FixedQ4816.FromDouble(value: 7.75)
        );
        var seed = 9127u;
        var scaledPlusOffset = ((point * FixedQ4816.FromDouble(value: 2.0)) + new FixedVector3(X: FixedQ4816.FromInteger(value: 17L), Y: FixedQ4816.FromInteger(value: 17L), Z: FixedQ4816.FromInteger(value: 17L)));
        var expectedNoise = Pcg3dLatticeNoise.LatticeNoise3(point: scaledPlusOffset, seed: seed ^ 2654435769u);
        var expectedDensity = FixedQ4816.Clamp(
            value: ((expectedNoise * FixedQ4816.FromDouble(value: 0.5)) + FixedQ4816.FromDouble(value: 0.5)),
            minimum: FixedQ4816.Zero,
            maximum: FixedQ4816.One
        );

        var programDef = new SdfSpatialProgramDefinition(
            Name: "noise-and-select",
            Outputs: [
                new SdfSpatialOutput(
                    Name: "density",
                    Value: new SdfSpatialExpression(
                        Op: "+",
                        Args: [
                            new SdfSpatialExpression(
                                Op: "*",
                                Args: [
                                    new SdfSpatialExpression(
                                        Op: "lattice",
                                        Args: [
                                            new SdfSpatialExpression(
                                                Op: "+",
                                                Args: [
                                                    new SdfSpatialExpression(
                                                        Op: "*",
                                                        Args: [
                                                            new SdfSpatialExpression(Op: "input", Name: "sample.position"),
                                                            new SdfSpatialExpression(Op: "literal", Number: 2.0f),
                                                        ]
                                                    ),
                                                    new SdfSpatialExpression(Op: "literal", Number: 17f),
                                                ]
                                            ),
                                            new SdfSpatialExpression(
                                                Op: "xor",
                                                Args: [
                                                    new SdfSpatialExpression(Op: "uint", UInt: seed),
                                                    new SdfSpatialExpression(Op: "uint", UInt: 2654435769u),
                                                ]
                                            ),
                                        ]
                                    ),
                                    new SdfSpatialExpression(Op: "literal", Number: 0.5f),
                                ]
                            ),
                            new SdfSpatialExpression(Op: "literal", Number: 0.5f),
                        ]
                    )
                ),
                // Zero divisor inside inactive select branch must not throw.
                new SdfSpatialOutput(
                    Name: "scale",
                    Value: new SdfSpatialExpression(
                        Op: "select",
                        Args: [
                            new SdfSpatialExpression(Op: "literal", Number: 0f),
                            new SdfSpatialExpression(
                                Op: "/",
                                Args: [
                                    new SdfSpatialExpression(Op: "literal", Number: 1f),
                                    new SdfSpatialExpression(Op: "literal", Number: 0f),
                                ]
                            ),
                            new SdfSpatialExpression(
                                Op: "+",
                                Args: [
                                    new SdfSpatialExpression(Op: "literal", Number: 0.8f),
                                    new SdfSpatialExpression(
                                        Op: "field",
                                        Args: [new SdfSpatialExpression(Op: "input", Name: "sample.position")],
                                        FieldName: null,
                                        ColumnName: "moisture"
                                    ),
                                ]
                            ),
                        ]
                    )
                ),
                new SdfSpatialOutput(
                    Name: "materialOffset",
                    Value: new SdfSpatialExpression(
                        Op: "*",
                        Args: [
                            new SdfSpatialExpression(Op: "hash01", Args: [new SdfSpatialExpression(Op: "input", Name: "sample.cellId")]),
                            new SdfSpatialExpression(Op: "literal", Number: 3f),
                        ]
                    )
                ),
            ]
        );

        Assert.True(condition: FixedSpatialProgram.TryCompile(definition: programDef, program: out var compiled, reason: out var reason), userMessage: reason);

        var fields = new StubFieldReader(values: new Dictionary<(string? Region, string Column), FixedQ4816> {
            [("terrain", "moisture")] = FixedQ4816.FromDouble(value: 0.35),
        });
        var context = new FixedSpatialContext(
            Position: point,
            LocalPosition: point,
            CellId: 0x123456789ABCDEF0UL,
            Rank: FixedQ4816.FromDouble(value: 0.25),
            Seed: 77u,
            HasSurface: true,
            Normal: FixedVector3.UnitY,
            Up: FixedVector3.UnitY,
            Slope: FixedQ4816.Zero,
            Altitude: point.Y,
            Curvature: FixedQ4816.Zero,
            Depth: FixedQ4816.Zero,
            Material: 0
        );

        var resultA = compiled!.Evaluate(context: in context, fields: fields);
        var resultB = compiled.Evaluate(context: in context, fields: fields);

        Assert.Equal(actual: resultB, expected: resultA);
        Assert.Equal(expected: expectedDensity, actual: resultA.Density);
        Assert.True(condition: resultA.HasScale);
        Assert.InRange(actual: ((double)resultA.Scale), low: 1.149, high: 1.151);
        Assert.True(condition: resultA.HasMaterialOffset);
        Assert.InRange(actual: resultA.MaterialOffset, low: 0, high: 3);
    }
    [Fact]
    public void RefusesUnknownOpsDuplicateOutputsAndStepOverflow() {
        var unknownOp = new SdfSpatialProgramDefinition(
            Name: "bad-op",
            Outputs: [new SdfSpatialOutput(Name: "density", Value: new SdfSpatialExpression(Op: "doesNotExist"))]
        );
        var dupOutput = new SdfSpatialProgramDefinition(
            Name: "dup",
            Outputs: [
                new SdfSpatialOutput(Name: "density", Value: new SdfSpatialExpression(Op: "literal", Number: 1f)),
                new SdfSpatialOutput(Name: "density", Value: new SdfSpatialExpression(Op: "literal", Number: 0f)),
            ]
        );
        var overBudget = new SdfSpatialProgramDefinition(
            Name: "budget",
            Outputs: [
                new SdfSpatialOutput(
                    Name: "density",
                    Value: new SdfSpatialExpression(
                        Op: "+",
                        Args: [
                            new SdfSpatialExpression(Op: "literal", Number: 0.2f),
                            new SdfSpatialExpression(Op: "literal", Number: 0.3f),
                        ]
                    )
                ),
            ],
            MaxSteps: 2
        );

        Assert.False(condition: FixedSpatialProgram.TryCompile(definition: unknownOp, program: out _, reason: out _));
        Assert.False(condition: FixedSpatialProgram.TryCompile(definition: dupOutput, program: out _, reason: out _));
        Assert.False(condition: FixedSpatialProgram.TryCompile(definition: overBudget, program: out _, reason: out _));
    }
}
