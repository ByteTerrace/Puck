using Puck.Assets.Documents;
using Puck.Maths;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class PagedPlacementHoldingsLawTests {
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
