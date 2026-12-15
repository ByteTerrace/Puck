using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Presentation.Tests;

public sealed class WorldBodyReplicationLawTests(ITestOutputHelper output) {
    // Take the two 100-body cohorts with the highest steering rates from the authored debug crowd.
    private sealed class Crowd(WorldOutputHub wire) : IClientSink {
        public List<ulong> Digests { get; } = [];
        public void DeliverAnswer(in QueryAnswer answer) { }
        public void DeliverComposition(WorldComposition composition) { }
        public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) { }
        public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) { }
        public void DeliverSessionLever(WorldSessionLever lever) { }
        public void DeliverCut(in WorldStreamStamp stream, bool terminal) { }
        public void CloseSpan(ulong stream) { }
        public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) { }
        public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) {
            if (snapshot.Tick == 0) { return; }
            var entries = snapshot.Entries[^200..];
            Digests.Add(WorldFederationCodec.SnapshotDigest(new WorldSnapshot(snapshot.Tick, 0, 1, entries)));
            wire.DeliverSnapshot(new WorldSnapshot(snapshot.Tick, 0, snapshot.StepTicks, entries, snapshot.Authority));
        }
    }

    [Fact]
    public async Task TwoHundredMovingBodiesRebuildExactlyAfterAStall() {
        using var fixture = CompiledWorldFixtures.BootAuthored("worlds/debug/steering-cadence-tests.puck");
        var wire = new WorldOutputHub();
        var sink = new WorldFederationProjectionSink(WorldDisclosureTier.Replica,
            static () => new WorldSinkDisclosure(new WorldObserverDisclosure(UpdateSeconds: 0), -1));
        using var subscription = wire.Subscribe(sink);
        var crowd = new Crowd(wire);
        using var lease = fixture.Server.AttachSink(crowd);
        long bodies = 0, bytes = 0;
        for (var i = 0; i < 120; i++) {
            fixture.Step();
            bodies += wire.EncodedBodies.Bodies;
            bytes += wire.EncodedBodies.Bytes;
        }
        output.WriteLine($"Moving debug crowd {bytes:N0} bytes in {bodies:N0} samples, {(double)bytes / bodies:F2} B/body");
        Assert.Equal(120, crowd.Digests.Count);
        Assert.Equal(120, sink.PendingDeliveries);
        // The pre-delta encoder wrote 120 bytes per body on this route, 2,880,000 bytes over 120 ticks.
        Assert.True(bodies > 200 && bytes * 5 <= bodies * 120);
        using var buffered = new MemoryStream();
        using var drained = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var work = new WorldProjectionWork();
        using var attributed = WorldProjectionWork.Attribute(work);
        var pumping = sink.PumpAsync(buffered, drained.Token);
        Assert.Equal(0, sink.PendingDeliveries);
        await drained.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pumping);
        Assert.Equal(120, work.Read(WorldProjectionWork.SamplesSent));
        Assert.Equal(119, work.Read(WorldProjectionWork.StalledSamples));
        Assert.Equal(120 * 119 / 2, work.Read(WorldProjectionWork.SampleAgeTicks));
        buffered.Position = 0;
        var receiver = new WorldProjectionSamples();
        foreach (var expected in crowd.Digests) {
            var record = await WorldFederationCodec.ReadResponseAsync(buffered, TestContext.Current.CancellationToken);
            Assert.True(record.Ok);
            Assert.True(WorldFederationCodec.TryReadStamped(record.Body.Span, out var stamp, out var body, out _));
            Assert.True(receiver.TryReceive(stamp, record.Kind == (byte)WorldFederationResponse.SnapshotDelta, body,
                out var decoded, out var failure), failure.ToString());
            Assert.Equal(200, decoded.Entries.Length);
            Assert.Equal(expected, WorldFederationCodec.SnapshotDigest(new WorldSnapshot(decoded.Tick, 0, 1, decoded.Entries)));
        }
        Assert.Equal(buffered.Length, buffered.Position);
    }
}
