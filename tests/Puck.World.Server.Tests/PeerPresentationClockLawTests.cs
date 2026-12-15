using System.Numerics;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>A peer's presentation clock reads the destination's ticks at their own width, however its stream is
/// sampled, and an image at the tick already held moves none of it.</summary>
public sealed class PeerPresentationClockLawTests {
    [Fact]
    public void BootAndPeerCoverEqualDistancesWhileAFrameRunsBesideAnOutstandingStep() {
        var clock = new WorldPresentationClock();
        var mirror = new WorldSessionMirror(placeholder: Fixtures.BuildDocumentAtRate(rateHz: 30));
        const ulong Step = 1680;
        var ordinal = 0L;
        foreach (var (due, collected) in new (ulong, ulong)[] { (2100, 1), (2940, 1), (3780, 1), (4620, 2), (5460, 3), (6300, 3) }) {
            var end = collected * Step;
            var moment = new WorldPresentationMoment(end, due - end, Step, false);
            var boot = clock.Begin(moment, end, Step);
            // The peer started ten steps earlier. Advancing its delivered end late must preserve
            // the distance covered since the previous frame, including when the frame sees the old end.
            mirror.DeliverSnapshot(new WorldSnapshot(Tick: collected + 10, Revision: 0, StepTicks: Step, Entries: ReadOnlyMemory<EntitySnapshot>.Empty,
                Authority: "peer", EngineTick: end + 10 * Step), new WorldStreamStamp(Generation: 0, Ordinal: ++ordinal, Stream: 1));
            var peer = clock.Fraction(mirror);

            Assert.Equal(expected: due - Step, actual: WorldSessionMirror.PresentationTicksAt(end, Step, boot));
            Assert.Equal(expected: boot, actual: peer);
            Assert.Equal(expected: peer, actual: clock.Fraction(mirror));
        }

        Assert.Equal(expected: 1f, actual: clock.Begin(new WorldPresentationMoment(5040, 320, Step, true), 5040, Step));
        Assert.Equal(expected: 1f, actual: clock.Fraction(mirror));
    }

    [Fact]
    public void RemotePhaseFollowsSenderTimeWithBoundedJitterCorrection() {
        var clock = new WorldPresentationClock();
        var mirror = new WorldSessionMirror(placeholder: Fixtures.BuildDocumentAtRate(rateHz: 30)) { Remote = true };
        const ulong Step = 1680;
        for (ulong i = 1; i <= 2; i++) {
            var end = i * Step;
            _ = clock.Begin(new WorldPresentationMoment(end, i == 1 ? 0UL : Step / 4, Step, false), end, Step);
            mirror.DeliverSnapshot(new WorldSnapshot(Tick: i, Revision: 0, StepTicks: Step, Entries: ReadOnlyMemory<EntitySnapshot>.Empty,
                Authority: "remote", EngineTick: end), new WorldStreamStamp(Generation: 0, Ordinal: (long)i, Stream: 1));
            var alpha = clock.Fraction(mirror);
            Assert.Equal(expected: alpha, actual: clock.Fraction(mirror));
            if (i == 2) {
                Assert.InRange(alpha, 0.25f - 1f / 32f, 0.25f);
            }
        }
    }

    [Fact]
    public void ASampledPeerReadsTickTimesWidthAndASameTickImageMovesNothing() {
        var definition = Fixtures.BuildDocumentAtRate(rateHz: 60);
        var width = FixedTickConversion.PerRate(ratePerSecond: 60U);
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        var ordinal = 0L;
        WorldStreamStamp Next() => new(Generation: 0L, Ordinal: ++ordinal, Stream: 5UL);
        void Deliver(ulong tick, ulong stepTicks) => mirror.DeliverSnapshot(
            snapshot: new WorldSnapshot(Tick: tick, Revision: 0, StepTicks: stepTicks, Entries: Array.Empty<EntitySnapshot>(), Authority: "leader", EngineTick: (tick * width)),
            stream: Next());

        mirror.DeliverDefinition(definition: definition, stream: Next(), version: default);
        Deliver(tick: 1UL, stepTicks: width);
        // A cadence sampled every sixty ticks delivers the whole interval as the image's step.
        Deliver(tick: 61UL, stepTicks: (60UL * width));

        Assert.Equal(expected: width, actual: mirror.TickWidthTicks);
        Assert.Equal(expected: (60UL * width), actual: mirror.StepTicks);
        // Settled, the clock reads the held tick at its width; as the image arrives, it reads the image before it, so it
        // goes on from there without a jump.
        Assert.Equal(expected: (61d * FixedTickConversion.ToSeconds(ticks: width)), actual: WorldSessionMirror.PresentationSecondsAt(alpha: 1f, engineTick: mirror.EngineTick, intervalTicks: mirror.StepTicks), precision: 9);
        Assert.Equal(expected: FixedTickConversion.ToSeconds(ticks: width), actual: WorldSessionMirror.PresentationSecondsAt(alpha: 0f, engineTick: mirror.EngineTick, intervalTicks: mirror.StepTicks), precision: 9);

        var (engineTick, interval, arrival) = (mirror.EngineTick, mirror.StepTicks, mirror.SnapshotArrivalTimestamp);

        // A paused world's edit reaches the sampled peer at the tick it already holds, carrying no step.
        Deliver(tick: 61UL, stepTicks: 0UL);
        Assert.Equal(expected: ordinal, actual: mirror.Revision);
        Assert.Equal(expected: 61UL, actual: mirror.Tick);
        Assert.Equal(expected: (engineTick, interval, arrival), actual: (mirror.EngineTick, mirror.StepTicks, mirror.SnapshotArrivalTimestamp));
    }
    [Fact]
    public void ASameTickImageKeepsThePreviousPoseAndMovesTheCurrentInPlace() {
        var width = FixedTickConversion.PerRate(ratePerSecond: 60U);
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        var ordinal = 0L;
        void Deliver(ulong tick, ulong stepTicks, float x) => mirror.DeliverSnapshot(
            snapshot: new WorldSnapshot(Tick: tick, Revision: 0, StepTicks: stepTicks, Authority: "leader", EngineTick: (tick * width),
                Entries: new[] { new EntitySnapshot(Active: true, BodyColor: Vector3.One, Continuity: EntityContinuity.Continuous, Index: 0, Kit: 0, Look: 0,
                    Orientation: Quaternion.Identity, Position: new Vector3(x: x, y: 0f, z: 0f)) }),
            stream: new WorldStreamStamp(Generation: 0L, Ordinal: ++ordinal, Stream: 5UL));

        mirror.DeliverDefinition(definition: Fixtures.BuildDocumentAtRate(rateHz: 60), stream: new WorldStreamStamp(Generation: 0L, Ordinal: ++ordinal, Stream: 5UL), version: default);
        Deliver(tick: 1UL, stepTicks: width, x: 0f);
        Deliver(tick: 2UL, stepTicks: width, x: 1f);
        Assert.Equal(expected: (Vector3.Zero, Vector3.UnitX), actual: (mirror.PreviousPosition(index: 0), mirror.CurrentPosition(index: 0)));

        // A paused edit at the held tick, carrying no step and carrying the step it held alike, moves the current
        // endpoint alone, so the interpolation under way goes on from where it was.
        Deliver(tick: 2UL, stepTicks: 0UL, x: 3f);
        Assert.Equal(expected: (Vector3.Zero, new Vector3(x: 3f, y: 0f, z: 0f)), actual: (mirror.PreviousPosition(index: 0), mirror.CurrentPosition(index: 0)));
        Deliver(tick: 2UL, stepTicks: width, x: 5f);
        Assert.Equal(expected: (Vector3.Zero, new Vector3(x: 5f, y: 0f, z: 0f)), actual: (mirror.PreviousPosition(index: 0), mirror.CurrentPosition(index: 0)));

        // The next tick starts an interval from the pose the edit left.
        Deliver(tick: 3UL, stepTicks: width, x: 6f);
        Assert.Equal(expected: (new Vector3(x: 5f, y: 0f, z: 0f), new Vector3(x: 6f, y: 0f, z: 0f)), actual: (mirror.PreviousPosition(index: 0), mirror.CurrentPosition(index: 0)));
    }
}
