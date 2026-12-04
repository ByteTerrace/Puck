using System.Numerics;

using Puck.World.Protocol;

using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// Pins that a restored checkpoint reaches a client's frames as a new timeline: no pose, correction or interpolation
/// endpoint of the replaced timeline reaches the first frame of the restored one, and a late record of the replaced
/// timeline moves nothing. A frame between two snapshots blends the earlier pose into the later, so only this law,
/// not a run, can show that the restored span's first frame starts from the restored pose at every fraction.
/// </summary>
public sealed class WorldClientRestoreLawTests {
    private static readonly Vector3 Before = new(x: 1f, y: 0f, z: 0f);
    private static readonly Vector3 Moved = new(x: 2f, y: 0f, z: 0f);
    private static readonly Vector3 Restored = new(x: 40f, y: 3f, z: -7f);

    [Fact]
    public void TheFirstRestoredFrameStartsFromTheRestoredPose() {
        var client = ClientFixtures.Client(definition: Fixtures.BuildDocument());

        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Before, tick: 1UL, timeline: 0L);
        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Moved, tick: 2UL, timeline: 0L);
        // A correction on the replaced timeline arms the easer with an offset that would otherwise drag the first
        // restored frame towards the old pose.
        Deliver(client: client, continuity: EntityContinuity.Correction(seconds: 10f), position: (Moved + Vector3.UnitY), tick: 3UL, timeline: 0L);
        client.UpdateRenderPoses(alpha: 0.5f);
        var epoch = client.PoseEpoch(index: 0);

        client.DeliverDefinition(definition: client.Definition, stream: WorldStreamStamp.Own(timeline: 1L), version: client.DocumentVersion);
        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Restored, tick: 1UL, timeline: 1L);

        Assert.NotEqual(expected: epoch, actual: client.PoseEpoch(index: 0));
        Assert.Equal(expected: 1L, actual: client.Span.Generation);
        foreach (var alpha in (ReadOnlySpan<float>)[0f, 0.25f, 0.5f, 0.75f, 1f]) {
            client.UpdateRenderPoses(alpha: alpha);
            Assert.Equal(expected: Restored, actual: client.Position(index: 0));
        }
    }

    [Fact]
    public void ARecordOfTheReplacedTimelineMovesNothing() {
        var client = ClientFixtures.Client(definition: Fixtures.BuildDocument());

        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Before, tick: 1UL, timeline: 0L);
        client.DeliverDefinition(definition: client.Definition, stream: WorldStreamStamp.Own(timeline: 1L), version: client.DocumentVersion);
        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Restored, tick: 1UL, timeline: 1L);
        Deliver(client: client, continuity: EntityContinuity.Continuous, position: Moved, tick: 2UL, timeline: 0L);

        client.UpdateRenderPoses(alpha: 0.5f);
        Assert.Equal(expected: Restored, actual: client.Position(index: 0));
        Assert.Equal(expected: 1UL, actual: client.Tick);
        Assert.Equal(expected: 1L, actual: client.IngressRefusals);
    }

    private static void Deliver(WorldClient client, ulong tick, Vector3 position, EntityContinuity continuity, long timeline) => client.DeliverSnapshot(snapshot: new WorldSnapshot(
        Authority: "a",
        Entries: new[] { new EntitySnapshot(
            Active: true,
            BodyColor: Vector3.One,
            Continuity: continuity,
            Generation: 1,
            Index: 0,
            Kit: 0,
            Look: 0,
            Orientation: Quaternion.Identity,
            Position: position
        ) },
        Revision: 0,
        StepTicks: 1UL,
        Tick: tick
    ), stream: WorldStreamStamp.Own(timeline: timeline));
}
