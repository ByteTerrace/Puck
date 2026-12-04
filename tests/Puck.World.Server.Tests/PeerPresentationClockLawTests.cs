using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>A peer's presentation clock reads the destination's ticks at their own width, however its stream is
/// sampled, and an image at the tick already held moves none of it.</summary>
public sealed class PeerPresentationClockLawTests {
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
}
