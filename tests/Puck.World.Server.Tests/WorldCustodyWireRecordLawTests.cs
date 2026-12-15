using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class WorldCustodyWireRecordLawTests {
    private delegate bool Accepts(ReadOnlySpan<byte> bytes);

    private static void CheckFrame(byte[] encoded, Accepts accepts) {
        Assert.True(accepts(encoded));
        for (var n = 0; n < encoded.Length; n++) {
            Assert.False(accepts(encoded.AsSpan(0, n)));
        }
        Assert.False(accepts([.. encoded, 0]));
    }

    [Fact]
    public void HopFramesRetainOrderPhaseAndAbsentAnswers() {
        var key = new WorldTransferKey("source", 7);
        var first = new WorldEntityAddress(Authority: "home", Index: 0, Generation: 1);
        var second = first with { Index = 4 };
        var query = WorldFederationCodec.EncodeHopQuery(key, [second, first], WorldHopPhase.Commit);
        CheckFrame(query, static bytes => WorldFederationCodec.TryDecodeHopQuery(bytes, out _, out _, out _, out _));
        Assert.True(WorldFederationCodec.TryDecodeHopQuery(query, out var which, out var queried, out var phase, out _));
        Assert.Equal(key, which);
        Assert.Equal(WorldHopPhase.Commit, phase);
        Assert.Equal([second, first], queried);

        var epochs = WorldFederationCodec.EncodeHopQueryReply([null, 55]);
        CheckFrame(epochs, static bytes => WorldFederationCodec.TryDecodeHopQueryReply(bytes, out _, out _));
        Assert.True(WorldFederationCodec.TryDecodeHopQueryReply(epochs, out var confirmed, out _));
        Assert.Equal(new ulong?[] { null, 55 }, confirmed);

        var request = WorldFederationCodec.EncodeHopRequest(key, "next", [new WorldHopRequestMember(first, 54)]);
        CheckFrame(request, static bytes => WorldFederationCodec.TryDecodeHopRequest(bytes, out _, out _, out _, out _));
        Assert.True(WorldFederationCodec.TryDecodeHopRequest(request, out which, out var destination, out var members, out _));
        Assert.Equal(key, which);
        Assert.Equal("next", destination);
        Assert.Equal(new WorldHopRequestMember(first, 54), Assert.Single(members));
        var blank = WorldFederationCodec.EncodeHopRequest(key, " ", members);
        Assert.False(WorldFederationCodec.TryDecodeHopRequest(blank, out _, out _, out _, out _));

        var granted = new WorldHopAnswer(first, WorldHopVerdict.Granted, 55);
        var reply = WorldFederationCodec.EncodeHopAnswer([granted]);
        CheckFrame(reply, static bytes => WorldFederationCodec.TryDecodeHopAnswer(bytes, out _, out _));
        Assert.True(WorldFederationCodec.TryDecodeHopAnswer(reply, out var answers, out _));
        Assert.Equal(granted, Assert.Single(answers));

        var hop = WorldFederationCodec.EncodeCompanionHop(key, second);
        CheckFrame(hop, static bytes => WorldFederationCodec.TryDecodeCompanionHop(bytes, out _, out _, out _));
        Assert.True(WorldFederationCodec.TryDecodeCompanionHop(hop, out which, out var companion, out _));
        Assert.Equal(key, which);
        Assert.Equal(second, companion);
    }

    [Fact]
    public void StatusDistinguishesAnAbsentReceiptFromAnEmptyOne() {
        foreach (var ids in new int[]?[] { null, [], [9, 3] }) {
            var wire = WorldFederationCodec.EncodeStatus(WorldTransferStatus.Committed, ids);
            CheckFrame(wire, static bytes => WorldFederationCodec.TryDecodeStatus(bytes, out _, out _));
            Assert.True(WorldFederationCodec.TryDecodeStatus(wire, out var status, out var landed));
            Assert.Equal(WorldTransferStatus.Committed, status);
            Assert.Equal(ids, landed);
            wire[0] = byte.MaxValue;
            Assert.False(WorldFederationCodec.TryDecodeStatus(wire, out _, out _));
        }
    }
}
