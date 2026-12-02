using System.Numerics;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class PlacementScatterValidationTests {
    private static WorldPrototype SolidBoxCreation(string id, IReadOnlyList<ShapeDomainOp>? domain = null) {
        var doc = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: id,
                Palette: null,
                Shapes: [
                    new ShapeDocument(
                        Id: 0,
                        Name: "body",
                        Type: SdfSolidPrimitive.Box,
                        Position: Vector3.Zero,
                        Rotation: Quaternion.Identity,
                        Scale: (Vector3.One * 0.5f),
                        Material: 0,
                        Blend: SdfBlendOp.Union,
                        Smooth: 0f,
                        Group: 0,
                        Domain: domain
                    ),
                ],
                Frames: null
            ),
            source: id
        );

        return new WorldPrototype(Id: id, Document: doc.Document, HashRaw: doc.Hash);
    }
    private static WorldDefinition BaseScatterWorld(WorldPlacementScatter scatter, bool withField = false, bool withStateTable = false, WorldPrototype? extraCreation = null) {
        var source = Fixtures.BuildDocument();
        var primary = SolidBoxCreation(id: "rock");
        var creations = ((extraCreation is null) ? new[] { primary } : new[] { primary, extraCreation });
        var topologies = (withField
            ? [new WorldFieldTopology(Name: "terrain", Origin: new DocumentVector3(x: -64f, y: 0f, z: -64f), CellSize: 2f, Width: 64, Depth: 64)]
            : Array.Empty<LatticeTopology>());
        var worldRows = new List<WorldStateRow>();

        if (withField) {
            worldRows.Add(item: new WorldStateRow(
                Name: CellName.Parse(candidate: "moisture"),
                Kind: CellKind.Fixed,
                Domain: new StateDomain.CellsOf(Topology: "terrain"),
                Field: new WorldStateFieldTrait(Initial: 0.5f, Min: 0f, Max: 1f)
            ));
        }
        if (withStateTable) {
            worldRows.Add(item: new WorldStateRow(
                Name: CellName.Parse(candidate: "scatter_state"),
                Kind: CellKind.Int,
                Domain: StateDomain.Keys.Instance,
                Capacity: 64
            ));
        }

        return (source with {
            StateRaw = (((topologies.Length > 0) || (worldRows.Count > 0))
                ? new WorldStateSection(Lattices: topologies, World: worldRows)
                : source.StateRaw),
            CreationsRaw = creations,
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "scattered",
                    PrototypeId: "rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: scatter
                ),
            ],
        });
    }

    [Fact]
    public void AdmitsValidPlanarVolumetricAndRadialScatterDefinitions() {
        var planar = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2.5f,
                Domain: WorldScatterDomainKind.Planar,
                Bounds: new WorldScatterBounds(Min: new Vector3(x: -64f, y: 0f, z: -64f), Max: new Vector3(x: 64f, y: 20f, z: 64f)),
                CellSize: 32f,
                Program: new SdfSpatialProgramDefinition(
                    Name: "field-gate",
                    Outputs: [
                        new SdfSpatialOutput(
                            Name: "density",
                            Value: new SdfSpatialExpression(
                                Op: "field",
                                Args: [new SdfSpatialExpression(Op: "input", Name: "sample.position")],
                                FieldName: "terrain",
                                ColumnName: "moisture"
                            )
                        ),
                    ]
                ),
                Variants: [
                    new WorldScatterPrototypeVariant(MaterialOffset: 0, PrototypeId: "rock", ScaleMax: 1.2f, ScaleMin: 0.8f, Weight: 1f),
                    new WorldScatterPrototypeVariant(MaterialOffset: 1, PrototypeId: "pebble", ScaleMax: 0.7f, ScaleMin: 0.4f, Weight: 2f),
                ],
                ThinFrom: 40f,
                ThinTo: 90f,
                AlignToSurface: 0.5f,
                StateTable: "scatter_state"
            ),
            withField: true,
            withStateTable: true,
            extraCreation: SolidBoxCreation(id: "pebble")
        );

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: planar, reason: out var reason), userMessage: reason);
        Assert.False(condition: planar.Placements[0].HasStaticFrame);
        Assert.Equal(expected: 0L, actual: WorldPlacementStamp.MaterializedCopyCeiling(placement: planar.Placements[0]));

        var volumetric = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 3f,
                Domain: WorldScatterDomainKind.Volumetric,
                Bounds: new WorldScatterBounds(Min: new Vector3(x: -16f, y: 1f, z: -16f), Max: new Vector3(x: 16f, y: 17f, z: 16f))
            )
        );
        var radial = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 4f,
                Domain: WorldScatterDomainKind.Radial,
                Radius: 30f,
                AltitudeMin: -2f,
                AltitudeMax: 8f
            )
        );

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: volumetric, reason: out reason), userMessage: reason);
        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: radial, reason: out reason), userMessage: reason);
    }
    [Fact]
    public void RefusesInvalidDomainsFieldsStateTablesAndConflictingFacets() {
        var missingBounds = BaseScatterWorld(
            scatter: new WorldPlacementScatter(MinSpacing: 2f, Domain: WorldScatterDomainKind.Planar, Bounds: null)
        );
        var badVolBounds = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2f,
                Domain: WorldScatterDomainKind.Volumetric,
                Bounds: new WorldScatterBounds(Min: new Vector3(x: 0f, y: 5f, z: 0f), Max: new Vector3(x: 10f, y: 5f, z: 10f))
            )
        );
        var badThin = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2f,
                Domain: WorldScatterDomainKind.Radial,
                Radius: 20f,
                ThinFrom: 50f,
                ThinTo: 40f
            )
        );
        var unknownField = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2f,
                Domain: WorldScatterDomainKind.Radial,
                Radius: 20f,
                Program: new SdfSpatialProgramDefinition(
                    Name: "bad-field",
                    Outputs: [
                        new SdfSpatialOutput(
                            Name: "density",
                            Value: new SdfSpatialExpression(
                                Op: "field",
                                Args: [new SdfSpatialExpression(Op: "input", Name: "sample.position")],
                                FieldName: "terrain",
                                ColumnName: "missing"
                            )
                        ),
                    ]
                )
            ),
            withField: true
        );
        var missingStateTable = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2f,
                Domain: WorldScatterDomainKind.Radial,
                Radius: 20f,
                StateTable: "no_such_table"
            )
        );
        var combinedWithMirror = BaseScatterWorld(
            scatter: new WorldPlacementScatter(
                MinSpacing: 2f,
                Domain: WorldScatterDomainKind.Radial,
                Radius: 20f
            )
        );

        combinedWithMirror = (combinedWithMirror with {
            PlacementRowsRaw = [
                combinedWithMirror.Placements[0] with {
                    Mirror = new WorldPlacementMirror(Normal: Vector3.UnitX, Offset: 0f),
                },
            ],
        });

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: missingBounds, reason: out _));
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: badVolBounds, reason: out _));
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: badThin, reason: out _));
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: unknownField, reason: out _));
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: missingStateTable, reason: out _));
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: combinedWithMirror, reason: out _));
    }
    [Fact]
    public void ValidateSampledGridUsesScatterInstanceCeilingInsteadOfNoiseCeiling() {
        var source = Fixtures.BuildDocument();
        var creation = SolidBoxCreation(id: "post");
        // Width*Depth = 256*256 = 65536 (> SdfProgramBuilder.MaxInstances 4096 under Noise),
        // but with spacing=16 -> ceil(256/16)^2 = 256 copies <= 4096 under Scatter!
        var world = (source with {
            CreationsRaw = [creation],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "grid",
                    PrototypeId: "post",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Distribution: new WorldDistribution(
                        Region: new WorldDistributionRegion.Scatter(CellSize: 1f, Depth: 256, Radius: 2, Seed: 5u, Spacing: 16, Width: 256),
                        Fill: new WorldSequence(Name: WorldSequence.None, Offset: 0, Step: 0f)
                    )
                ),
            ],
        });

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: world, reason: out var reason), userMessage: reason);
    }
}
