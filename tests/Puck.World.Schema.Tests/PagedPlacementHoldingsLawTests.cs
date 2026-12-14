using Puck.Assets.Documents;
using Puck.Maths;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class PagedPlacementHoldingsLawTests {
    [Fact]
    public void ACarriedSpaceIndexFindsTheNearestMovingAncestorInEitherRowOrder() {
        var live = System.Text.Json.JsonSerializer.Deserialize<DocumentScalar>(json: "\"state.zoom\"", jsonTypeInfo: Puck.World.Authoring.CreationJsonContext.Document.DocumentScalar)!;
        WorldPlacement Row(string id, string? parent = null, bool moving = false) => new(
            Id: id, PrototypeId: "box", Parent: parent, YawDegrees: 0f, Scale: (moving ? live : new DocumentScalar(1f)),
            Position: new DocumentVector3(x: 0f, y: 0f, z: 0f),
            Respond: [new WorldPlacementResponse(When: new WorldPlacementResponseCondition.StateCondition(State: "flag", Comparison: ExpressionOp.Equal, Value: 1L), PrototypeId: "open")]);
        var definition = new WorldDefinition() with {
            PlacementRowsRaw = [Row("child", "inner"), Row("outer", moving: true), Row("fixed"), Row("inner", "outer", true), Row("sibling", "outer")],
        };
        var spaces = WorldPlacementFrameCompilation.MovingSpaces(definition: definition);

        Assert.Equal(expected: 4, actual: spaces.Count);
        Assert.False(condition: spaces.ContainsKey("fixed"));
        Assert.False(condition: spaces.ContainsKey("absent"));
        Assert.Equal(expected: "inner", actual: spaces["child"]);
        Assert.Equal(expected: "outer", actual: spaces["sibling"]);
        Assert.Equal(expected: ["child", "outer", "inner", "sibling"], actual: spaces.Keys.ToArray());
        Assert.Equal(expected: ["inner", "outer", "inner", "outer"], actual: spaces.Values.ToArray());
        var next = definition.WithPlacementHoldings(holdings: [(0, WorldResponseHolding.Single(entry: 0))]);
        Assert.Same(expected: spaces, actual: WorldPlacementFrameCompilation.MovingSpaces(definition: next));
    }

    [Fact]
    public void HoldingMovesOverLargeDefinitionsShareRowsAndCarryDerivedPlacesAndShades() {
        var rows = new WorldPlacement[150];

        rows[0] = new WorldPlacement(Id: "outer", PrototypeId: "box", Position: new DocumentVector3(x: 0f, y: 0f, z: 0f), YawDegrees: 0f, Scale: 1f,
            Region: new WorldPlacementRegion(Radius: 10f));
        rows[1] = new WorldPlacement(Id: "inner", PrototypeId: "box", Position: new DocumentVector3(x: 0f, y: 0f, z: 0f), YawDegrees: 0f, Scale: 1f,
            Region: new WorldPlacementRegion(Radius: 2f));
        for (var i = 2; (i < rows.Length); i++) {
            rows[i] = new WorldPlacement(Id: $"door-{i}", PrototypeId: "closed", Position: new DocumentVector3(x: i, y: 0f, z: 0f), YawDegrees: 0f, Scale: 1f,
                Respond: [new WorldPlacementResponse(When: new WorldPlacementResponseCondition.StateCondition(State: "flag", Comparison: ExpressionOp.Equal, Value: 1L), PrototypeId: "open")]);
        }

        var definition = new WorldDefinition() with { PlacementRowsRaw = rows };
        var placesBefore = WorldPlaces.Of(definition: definition);
        var shadesBefore = WorldShadeTable.Of(definition: definition);

        Assert.Null(@object: shadesBefore);

        var updated = definition.WithPlacementHoldings(holdings: [
            (3, WorldResponseHolding.Single(entry: 0)),
            (130, WorldResponseHolding.Single(entry: 0)),
        ]);

        Assert.Equal(expected: rows.Length, actual: updated.Placements.Count);
        Assert.Equal(expected: "open", actual: updated.Placements[3].ShownPrototypeId);
        Assert.Equal(expected: "open", actual: updated.Placements[130].ShownPrototypeId);
        Assert.Same(expected: definition.Placements[0], actual: updated.Placements[0]);
        Assert.Same(expected: definition.Placements[64], actual: updated.Placements[64]);
        Assert.Same(expected: placesBefore, actual: WorldPlaces.Of(definition: updated));

        // Enumeration matches indexer order element for element.
        var enumerated = new List<WorldPlacement>(capacity: updated.Placements.Count);

        foreach (var row in updated.Placements) {
            enumerated.Add(item: row);
        }
        Assert.Equal(expected: updated.Placements.Count, actual: enumerated.Count);
        for (var i = 0; (i < enumerated.Count); i++) {
            Assert.Same(expected: updated.Placements[i], actual: enumerated[i]);
        }

        // Sequential swap keeps carried WorldPlaces and preserves earlier unmodified pages.
        var second = updated.WithPlacementHoldings(holdings: [(131, WorldResponseHolding.Single(entry: 0))]);

        Assert.Same(expected: placesBefore, actual: WorldPlaces.Of(definition: second));
        Assert.Equal(expected: "open", actual: second.Placements[130].ShownPrototypeId);
        Assert.Equal(expected: "open", actual: second.Placements[131].ShownPrototypeId);
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => second.WithPlacementHoldings(holdings: [(150, WorldResponseHolding.None)]));

        // CollectHolding matches Holding innermost-first order with zero mismatched ordinals.
        var ordinals = new List<int>();
        var origin = FixedVector3.Zero;

        placesBefore.CollectHolding(state: origin, holds: static (row, _, point) => row.StaticShape.Contains(point: point), ordinals: ordinals);
        var names = placesBefore.Holding(state: origin, holds: static (row, _, point) => row.StaticShape.Contains(point: point));

        Assert.Equal(expected: ["inner", "outer"], actual: names);
        Assert.Equal(expected: 2, actual: ordinals.Count);
        Assert.Equal(expected: "inner", actual: placesBefore.Rows[ordinals[0]].Placement.Id);
        Assert.Equal(expected: "outer", actual: placesBefore.Rows[ordinals[1]].Placement.Id);
    }
}
