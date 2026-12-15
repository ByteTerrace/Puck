using System.Buffers.Binary;
using Puck.Commands;
using Puck.Maths;
using Puck.Networking;
using Xunit;

namespace Puck.World.Protocol.Tests;

public sealed class WorldInputWireRecordLawTests {
    private static WorldInputSwitch Boundary() => new(
        Interval: new WorldInputInterval(3, 4, 5), Epoch: 9, From: 1, To: 2,
        ConsumedActivations: new ulong[] { 17 }, Reset: true,
        Decisions: new[] { new WorldInputContinuation(2, 33, 44, WorldInputContinuationReason.Reset, 17, FixedQ4816.One) });

    [Fact]
    public void SwitchesKeepTheShortDecisionCountAndCompleteHoldOrigin() {
        var boundary = Boundary();
        var wire = WireRecordSupport.Encode(boundary);

        // An interval without a music coordinate, epoch, two mappings, one consumed activation and reset.
        const int CountOffset = 25 + 8 + 4 + 4 + 8 + 1;
        Assert.Equal(CountOffset + sizeof(ushort) + 35, wire.Length);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(CountOffset)));
        Assert.True(WireRecordSupport.TryDecode(wire, out WorldInputSwitch decoded, out var failure), failure.ToString());
        Assert.Equal(boundary.Decisions.Span[0], decoded.Decisions.Span[0]);
        Assert.Equal(wire, WireRecordSupport.Encode(decoded));

        BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(CountOffset), ushort.MaxValue);
        Assert.False(WireRecordSupport.TryDecode(wire, out decoded, out failure));
        Assert.Equal(WireRefusal.CountOutOfRange, failure.Refusal);
        BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(CountOffset), 2);
        Assert.False(WireRecordSupport.TryDecode(wire, out decoded, out failure));
        Assert.Equal(WireRefusal.PayloadTruncated, failure.Refusal);
    }

    [Fact]
    public void OwnerTablesRoundTripWithinTheirExistingSnapshotWidths() {
        var writer = new WireWriter();
        var owner = Principal.Seat(0);
        var publication = new WorldInputPublication(
            Owner: owner, Body: 4, Generation: 2, Revision: 3, Epoch: 9, Mapping: 1, Baseline: default,
            Sources: new[] { new WorldInputSourceState(new WorldInputSource(2, 3, WorldInputContributionKind.Level, "stick"), -33, 17, false) },
            Boundary: Boundary(), SeatStates: new[] { new WorldInputSeatState("controls", "walk") },
            Engagement: "free", DrivesDevice: false, Screen: -1, Tabletop: null, TickSpace: 3);
        var answer = new WorldInputAnswer(owner, 9, 33, 42, 2);
        var body = new WorldOwnBody(owner, 42, 108, 4, 2, new byte[] { 1, 2, 3 });
        Assert.True(WorldWireCodec.TryWriteInputPublications(writer, [publication]));
        Assert.True(WorldWireCodec.TryWriteInputAnswers(writer, [answer]));
        Assert.True(WorldWireCodec.TryWriteOwnBodies(writer, [body]));
        var bytes = writer.ToArray();
        var reader = new WireReader(bytes);
        var delivered = Assert.Single(WorldWireCodec.ReadInputPublications(ref reader));
        Assert.Equal(publication.Sources.Span[0], delivered.Sources.Span[0]);
        Assert.Equal(publication.SeatStates.Span[0], delivered.SeatStates.Span[0]);
        Assert.Equal(answer, Assert.Single(WorldWireCodec.ReadInputAnswers(ref reader)));
        var landed = Assert.Single(WorldWireCodec.ReadOwnBodies(ref reader));
        Assert.Equal(body.Entry.ToArray(), landed.Entry.ToArray());
        Assert.True(reader.TryFinish(out var failure), failure.ToString());
        Assert.Equal(3 * sizeof(ushort) + WireRecordSupport.Encode(publication).Length +
            WireRecordSupport.Encode(answer).Length + WireRecordSupport.Encode(body).Length, bytes.Length);

        BinaryPrimitives.WriteUInt16LittleEndian(bytes, ushort.MaxValue);
        var truncated = new WireReader(bytes);
        Assert.Empty(WorldWireCodec.ReadInputPublications(ref truncated));
        Assert.False(truncated.TryFinish(out failure));
    }

    [Fact]
    public void GeneratedLeavesRetainLogicalAndTextBounds() {
        var invalid = new WorldInputSource(2, 0, WorldInputContributionKind.Level, " ");
        Assert.False(WireRecordSupport.TryDecode(WireRecordSupport.Encode(invalid), out WorldInputSource _, out _));
        var contribution = new WorldInputContribution(1, 2, WorldInputContributionKind.Toggle, -7, 8, true);
        var encoded = WireRecordSupport.Encode(contribution);
        Assert.Equal(22, encoded.Length);
        Assert.True(WireRecordSupport.TryDecode(encoded, out WorldInputContribution delivered, out var failure), failure.ToString());
        Assert.Equal(contribution, delivered);
        var input = new WorldInputEvent(1, WorldInputEventKind.AxisSample, -3, 4, FixedQ4816.One, 7, 8);
        var image = WireRecordSupport.Encode(input);
        Assert.Equal(39, image.Length);
        Assert.True(WireRecordSupport.TryDecode(image, out WorldInputEvent result, out failure), failure.ToString());
        Assert.Equal(input, result);
        image[2] = byte.MaxValue;
        Assert.False(WireRecordSupport.TryDecode(image, out result, out _));
    }
}
