using Puck.Assets.Documents;
using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class WorldPlacementAudienceLawTests {
    [Fact]
    public void AResponseOverANestedClockRequiresAnAudienceOverlay() {
        var parent = new WorldStateRow(CellName.Parse("rate"), CellKind.Fixed, Advance: new StateAdvance(1, 1),
            Visibility: new StateVisibility(Readers: ["seat1"]), Cells: [new StateCell(StateRow.SlotKey, CellValue.Fixed(65536))]);
        var child = new WorldStateRow(CellName.Parse("phase"), CellKind.Fixed, Advance: new StateAdvance(1, 1, By: "rate"),
            Cells: [new StateCell(StateRow.SlotKey, CellValue.Fixed(65536))]);
        var beacon = new WorldPlacement("beacon", "off", new DocumentVector3(0, 0, 0), 0, 1,
            Respond: [new WorldPlacementResponse(new WorldPlacementResponseCondition.StateCondition(
                State: "phase", Comparison: ExpressionOp.GreaterOrEqual, Value: 1), "on")],
            Holding: WorldResponseHolding.Single(0));
        var definition = new WorldDefinition(StateRaw: new WorldStateSection(World: [parent, child])) with { PlacementRowsRaw = [beacon] };
        var arena = new StateArena(definition.StateCatalog, definition.StateRaw, time: ArenaTime.Origin);
        var images = new WorldDisclosureImages();
        WorldRecipientView Viewer(int seat) => new(() => definition, () => arena, Principal.Seat(seat),
            WorldDisclosureTier.Replica, () => true, images, "boot", () => ArenaTime.Origin);

        Assert.True(Viewer(1).ReadsSceneInputsWhole);
        Assert.Equal("on", Assert.Single(Viewer(0).Placements).ShownPrototypeId);
        Assert.Equal("off", Assert.Single(Viewer(1).Placements).ShownPrototypeId);
        Assert.True(WorldPlacementAudiences.CanWithhold(definition, child));
        Assert.True(WorldPlacementAudiences.Varies(definition, beacon, WorldPlacementIndex.ById(definition.Placements)));
    }
}
