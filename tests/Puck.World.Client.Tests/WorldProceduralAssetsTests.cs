using System.Numerics;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.Testing;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// Verifies client-side procedural streaming through <see cref="WorldRigidAssets"/> and
/// <see cref="WorldProceduralAssets"/>: stream-radius admission with <c>CellSize</c> hysteresis eviction,
/// linear progressive rank thinning, single template admission across scatter variants,
/// <see cref="Puck.SdfVm.SdfMeshInstance.MaterialOffset"/> palette clamping, and pending work status.
/// </summary>
public sealed class WorldProceduralAssetsTests {
    private static WorldPrototype BuildPrototype(string id, bool withInset) {
        PaletteEntryDocument[] palette = (withInset
            ? [
                new PaletteEntryDocument(
                    Color: "#7F776D",
                    Emissive: null,
                    Inset: new PaletteInsetDocument(
                        Depth: 0.1f,
                        Ior: 1.3f,
                        Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f),
                        Paint: new PaletteRadialPaintDocument(Stops: [new PaletteRadialStopDocument(Color: "#333333", Radius: 1f)]),
                        Rotation: new DocumentQuaternion(value: Quaternion.Identity)
                    ),
                    Roughness: null,
                    Specular: null
                ),
                new PaletteEntryDocument(Color: "#5C6870", Emissive: null, Roughness: null, Specular: null),
                new PaletteEntryDocument(Color: "#8A8478", Emissive: null, Roughness: null, Specular: null),
            ]
            : [
                new PaletteEntryDocument(Color: "#7F776D", Emissive: null, Roughness: null, Specular: null),
                new PaletteEntryDocument(Color: "#5C6870", Emissive: null, Roughness: null, Specular: null),
                new PaletteEntryDocument(Color: "#8A8478", Emissive: null, Roughness: null, Specular: null),
            ]);
        var canonical = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: id,
                Palette: palette,
                Shapes: [
                    new ShapeDocument(
                        Id: 0,
                        Name: "body",
                        Type: SdfSolidPrimitive.Box,
                        Position: Vector3.Zero,
                        Rotation: Quaternion.Identity,
                        Scale: new Vector3(x: 0.5f, y: 0.5f, z: 0.5f),
                        Material: 0,
                        Blend: SdfBlendOp.Union,
                        Smooth: 0f,
                        Group: 0
                    ),
                ],
                Frames: null
            ),
            source: id
        );

        return new WorldPrototype(Id: id, Document: canonical.Document, HashRaw: canonical.Hash);
    }
    private static WorldRigidAssets EmitRigid(WorldDefinition definition) {
        var rigid = new WorldRigidAssets();

        rigid.ReconcileStatic(definition: definition, placements: definition.Placements);
        rigid.Emit(
            builder: new SdfProgramBuilder(),
            colors: WorldBakedColors.Of(definition: definition),
            picks: new WorldPickMapBuilder(),
            slotBase: 0,
            text: null
        );
        return rigid;
    }

    [Fact]
    public void HysteresisAdmitsAtStreamRadiusRetainsInMarginAndEvictsBeyondCellSize() {
        var proto = BuildPrototype(id: "rock", withInset: false);
        var definition = Fixtures.BuildDocument() with {
            CreationsRaw = [proto],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "hysteresis_scatter",
                    PrototypeId: "rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 5f,
                        Domain: WorldScatterDomainKind.Planar,
                        // Single cell in X=[0..20], Z=[0..20].
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: 1f, y: 0f, z: 1f), Max: new Vector3(x: 19f, y: 2f, z: 19f)),
                        CellSize: 20f,
                        StreamRadius: 30f
                    )
                ),
            ],
        };
        var rigid = EmitRigid(definition: definition);

        // Inside StreamRadius (viewer at x=-20 => distance to [0..20] AABB is 20 <= 30): admits cell.
        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: new Vector3(x: -20f, y: 0f, z: 10f));
        var admittedCount = rigid.Copies.Count;

        Assert.True(condition: (admittedCount > 0));

        // Move into the hysteresis band: distance to cell AABB [0..20] is 40 (between StreamRadius=30 and StreamRadius+CellSize=50).
        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: new Vector3(x: -40f, y: 0f, z: 10f));
        Assert.Equal(expected: admittedCount, actual: rigid.Copies.Count);

        // Move past StreamRadius + CellSize (distance = 55 > 50): cell evicts.
        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: new Vector3(x: -55f, y: 0f, z: 10f));
        Assert.Empty(collection: rigid.Copies);
    }
    [Fact]
    public void ProgressiveThinningMonotonicallyThinnsByRankAcrossThinRange() {
        var proto = BuildPrototype(id: "tuft", withInset: false);
        var definition = Fixtures.BuildDocument() with {
            CreationsRaw = [proto],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "thin_scatter",
                    PrototypeId: "tuft",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 2f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -4f, y: 0f, z: -4f), Max: new Vector3(x: 4f, y: 2f, z: 4f)),
                        CellSize: 16f,
                        StreamRadius: 120f,
                        ThinFrom: 10f,
                        ThinTo: 50f
                    )
                ),
            ],
        };
        var rigid = EmitRigid(definition: definition);

        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: Vector3.Zero);
        var nearCount = rigid.Copies.Count;

        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: new Vector3(x: 30f, y: 0f, z: 0f));
        var midCount = rigid.Copies.Count;

        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: new Vector3(x: 60f, y: 0f, z: 0f));
        var farCount = rigid.Copies.Count;

        Assert.True(condition: (nearCount > midCount), userMessage: $"Expected thinning: near={nearCount}, mid={midCount}");
        Assert.True(condition: (midCount > 0));
        Assert.Equal(actual: farCount, expected: 0);
    }
    [Fact]
    public void RigidAssetsAdmitsScatterVariantsOnceAndClampsMaterialOffset() {
        var plain = BuildPrototype(id: "rock_plain", withInset: false);
        var inset = BuildPrototype(id: "rock_inset", withInset: true);
        // Spatial program sets variant 0 (plain) or variant 1 (inset) alternating by cellId, with materialOffset = 5.
        var program = new SdfSpatialProgramDefinition(
            Name: "variant-shift",
            Outputs: [
                new SdfSpatialOutput(Name: "density", Value: new SdfSpatialExpression(Op: "literal", Number: 1f)),
                new SdfSpatialOutput(
                    Name: "variant",
                    Value: new SdfSpatialExpression(
                        Op: "mod",
                        Args: [
                            new SdfSpatialExpression(Op: "input", Name: "sample.cellId"),
                            new SdfSpatialExpression(Op: "literal", Number: 2f),
                        ]
                    )
                ),
                new SdfSpatialOutput(Name: "materialOffset", Value: new SdfSpatialExpression(Op: "literal", Number: 5f)),
            ]
        );
        var definition = Fixtures.BuildDocument() with {
            CreationsRaw = [plain, inset],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "shifted_scatter",
                    PrototypeId: "rock_plain",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 8f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -24f, y: 0f, z: -24f), Max: new Vector3(x: 24f, y: 2f, z: 24f)),
                        CellSize: 24f,
                        StreamRadius: 64f,
                        Program: program,
                        Variants: [
                            new WorldScatterPrototypeVariant(MaterialOffset: 5, PrototypeId: "rock_plain", Weight: 1f),
                            new WorldScatterPrototypeVariant(MaterialOffset: 5, PrototypeId: "rock_inset", Weight: 1f),
                        ]
                    )
                ),
            ],
        };
        var rigid = EmitRigid(definition: definition);

        // Both primary and variant prototypes must be emitted once even though IsStaticStamp skips scatter emission.
        Assert.Equal(expected: 2, actual: rigid.TemplateRanges.Count);

        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: true, viewerPosition: Vector3.Zero);
        Assert.False(condition: rigid.HasPendingProceduralCells);
        Assert.NotEmpty(collection: rigid.Copies);

        var plainRange = rigid.TemplateRanges[0];
        var insetRange = rigid.TemplateRanges[1];
        var sawPlainClamped = false;
        var sawInsetZeroed = false;

        foreach (var copy in rigid.Copies) {
            if (copy.TemplateRange == plainRange) {
                Assert.Equal(expected: 2, actual: copy.MaterialOffset);
                sawPlainClamped = true;
            } else if (copy.TemplateRange == insetRange) {
                Assert.Equal(expected: 0, actual: copy.MaterialOffset);
                sawInsetZeroed = true;
            }
        }

        Assert.True(condition: sawPlainClamped);
        Assert.True(condition: sawInsetZeroed);
    }
    [Fact]
    public void AsyncStreamingReportsPendingAndCompletesInBackground() {
        var proto = BuildPrototype(id: "rock", withInset: false);
        var definition = Fixtures.BuildDocument() with {
            CreationsRaw = [proto],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "async_scatter",
                    PrototypeId: "rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 6f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -20f, y: 0f, z: -20f), Max: new Vector3(x: 20f, y: 2f, z: 20f)),
                        CellSize: 20f,
                        StreamRadius: 40f
                    )
                ),
            ],
        };
        var rigid = EmitRigid(definition: definition);

        rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: false, viewerPosition: Vector3.Zero);
        Assert.True(condition: (rigid.HasPendingProceduralCells || (rigid.Copies.Count > 0)));

        TestLiveness.Until(
            reason: static () => "procedural scatter background cells did not drain",
            step: () => {
                rigid.UpdateProcedural(definition: definition, mirror: null, synchronous: false, viewerPosition: Vector3.Zero);

                return (!rigid.HasPendingProceduralCells && (rigid.Copies.Count > 0));
            }
        );

        Assert.False(condition: rigid.HasPendingProceduralCells);
        Assert.NotEmpty(collection: rigid.Copies);
    }
}
