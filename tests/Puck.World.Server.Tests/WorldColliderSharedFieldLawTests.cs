using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// THE LAW: <see cref="WorldDocumentNavigation.Compile"/> shares <see cref="WorldColliderSet.StaticField"/> across
/// live-bound projections (<see cref="WorldStateDocumentValues.BindLive"/>) while missing after holding or solid geometry moves.
/// </summary>
public sealed class WorldColliderSharedFieldLawTests {
    private static WorldPrototype BoundBoxCreation(string id) => new(
        Document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema,
            Name: id,
            Palette: [new PaletteEntryDocument(Color: "#D8D2C4", Emissive: null, Specular: null, Roughness: null)],
            Shapes: [new ShapeDocument(
                Id: 0,
                Name: System.Text.Json.JsonSerializer.Deserialize<DocumentIdentifier>("\"state.tint\"")!,
                Type: SdfSolidPrimitive.Box,
                Position: Vector3.Zero,
                Rotation: Quaternion.Identity,
                Scale: new Vector3(x: 1f, y: 1f, z: 1f),
                Material: 0,
                Blend: SdfBlendOp.Union,
                Smooth: 0f,
                Group: 0
            )],
            Frames: null
        ),
        Id: id
    );

    [Fact]
    public void SharedStaticFieldHitsAcrossBindLiveProjectionAndMissesWhenGeometryOrHoldingsChange() {
        var box = BoundBoxCreation(id: "bound_box");
        var alt = CreationFixtures.UnitSphere(id: "alt_sphere");
        var baseDoc = Fixtures.BuildDocument().WithWorldState(rows: [
            new WorldStateRow(
                Name: CellName.Parse(candidate: "tint"),
                Kind: CellKind.Text,
                Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Text(value: "#D8D2C4"))]
            ),
        ]);
        var placements = new List<WorldPlacement>(capacity: 256);

        for (var index = 0; (index < 255); index++) {
            placements.Add(item: new WorldPlacement(
                Id: $"tile_{index}",
                PrototypeId: box.Id,
                Position: new Vector3(x: (index * 4f), y: 0f, z: 0f),
                YawDegrees: 0f,
                Scale: 1f,
                Solid: new WorldSolid(Margin: 0.01f)
            ));
        }

        var responder = new WorldPlacement(
            Id: "responder",
            PrototypeId: box.Id,
            Position: new Vector3(x: 2000f, y: 0f, z: 0f),
            YawDegrees: 0f,
            Scale: 1f,
            Respond: [
                new WorldPlacementResponse(
                    PrototypeId: alt.Id,
                    When: new WorldPlacementResponseCondition.FieldCondition(
                        Comparison: ExpressionOp.GreaterOrEqual,
                        Field: "tint",
                        Value: 1f
                    )
                ),
            ],
            Solid: new WorldSolid(Margin: 0.01f)
        );

        placements.Add(item: responder);

        var rawDefinition = baseDoc with {
            CreationsRaw = [box, alt],
            PlacementRowsRaw = placements,
        };

        Assert.True(
            condition: WorldStateDocumentValues.TryResolve(definition: rawDefinition, resolved: out var definition, reason: out var reason),
            userMessage: reason
        );

        var built = WorldColliderSet.Build(definition: definition);
        var arena = new StateArena(catalog: definition.StateCatalog, section: definition.StateRaw, time: default);
        var live = new WorldLiveValues(clock: static () => default) { Arena = arena };
        var projected = WorldStateDocumentValues.BindLive(definition: definition, live: live);

        Assert.False(condition: ReferenceEquals(objA: definition.CreationsRaw, objB: projected.CreationsRaw));

        // Warm once for one-time type/table setup, then verify shared field hit avoids rebuilding 256 colliders.
        _ = WorldDocumentNavigation.Compile(definition: projected);
        var projectedAlloc = AllocationWindow.Measure(window: () => _ = WorldDocumentNavigation.Compile(definition: projected));

        Assert.True(condition: (projectedAlloc < 8192L), userMessage: $"expected shared static field hit (< 8192 B), got {projectedAlloc} B");

        // Holding swap or solid geometry edit misses the cache and recompiles the collider set.
        var swapped = definition.WithPlacementHoldings([(definition.Placements.Count - 1, WorldResponseHolding.Single(entry: 0))]);
        var swappedAlloc = AllocationWindow.Total(window: () => _ = WorldDocumentNavigation.Compile(definition: swapped));

        Assert.True(condition: (swappedAlloc > 32768L), userMessage: $"expected holding swap miss (> 32768 B), got {swappedAlloc} B");

        var movedPlacements = placements.ToArray();

        movedPlacements[0] = movedPlacements[0] with { YawDegrees = 45f };
        var moved = definition with { PlacementRowsRaw = movedPlacements };
        var movedAlloc = AllocationWindow.Total(window: () => _ = WorldDocumentNavigation.Compile(definition: moved));

        Assert.True(condition: (movedAlloc > 32768L), userMessage: $"expected geometry change miss (> 32768 B), got {movedAlloc} B");
        GC.KeepAlive(obj: built);
    }
}
