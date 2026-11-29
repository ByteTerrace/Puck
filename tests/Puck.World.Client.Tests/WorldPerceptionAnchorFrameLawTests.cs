using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>The seat cycles through the screen's authored view sequence and resets it when the engagement ends.</summary>
public sealed class WorldPerceptionAnchorFrameLawTests {
    [Fact]
    public void AnEngagementStartsOnThePictureAndTheToggleSwitchesToTheRoomUntilTheSeatLeaves() {
        var anchor = new WorldPerceptionAnchor();
        WorldScreenEngagementFrame[] frames = [WorldScreenEngagementFrame.Picture, WorldScreenEngagementFrame.Room];

        Assert.False(condition: anchor.ScreenFramed(slot: 0));
        Assert.False(condition: anchor.ToggleFrame(slot: 0));

        anchor.PublishEngagedScreen(screenIndex: 2, slot: 0, frames: frames);
        Assert.True(condition: anchor.ScreenFramed(slot: 0));
        Assert.True(condition: anchor.ToggleFrame(slot: 0));
        Assert.False(condition: anchor.ScreenFramed(slot: 0));

        // The same screen published again keeps the choice; a seat engaging another or none starts over.
        anchor.PublishEngagedScreen(screenIndex: 2, slot: 0, frames: frames);
        Assert.False(condition: anchor.ScreenFramed(slot: 0));
        anchor.PublishEngagedScreen(screenIndex: -1, slot: 0);
        anchor.PublishEngagedScreen(screenIndex: 2, slot: 0, frames: frames);
        Assert.True(condition: anchor.ScreenFramed(slot: 0));
    }
    [Fact]
    public void ACarriedScreenWithAHeldViewStartsOnItAndTheToggleFramesThePicture() {
        var anchor = new WorldPerceptionAnchor();

        anchor.PublishEngagedScreen(screenIndex: 0, slot: 1, frames: [WorldScreenEngagementFrame.Held, WorldScreenEngagementFrame.Picture]);
        Assert.Equal(WorldScreenEngagementFrame.Held, anchor.Frame(slot: 1));
        Assert.False(condition: anchor.ScreenFramed(slot: 1));
        Assert.True(condition: anchor.ToggleFrame(slot: 1));
        Assert.True(condition: anchor.ScreenFramed(slot: 1));

        // The next request wraps to the first authored view.
        Assert.True(condition: anchor.ToggleFrame(slot: 1));
        Assert.False(condition: anchor.ScreenFramed(slot: 1));
        Assert.False(condition: anchor.ScreenFramed(slot: 0));
    }
    [Fact]
    public void ASlotOutOfRangeFramesNothing() {
        var anchor = new WorldPerceptionAnchor();

        anchor.PublishEngagedScreen(screenIndex: 0, slot: WorldSeatBindings.SeatCount);
        Assert.False(condition: anchor.ScreenFramed(slot: WorldSeatBindings.SeatCount));
        Assert.False(condition: anchor.ToggleFrame(slot: WorldSeatBindings.SeatCount));
    }
}
