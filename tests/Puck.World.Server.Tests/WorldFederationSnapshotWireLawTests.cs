using System.Numerics;
using System.Reflection;
using Puck.Physics.Motion;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// Laws for what one snapshot entity and one snapshot record carry across the federation wire: a continuity hint
/// round-trips whatever kind holds a carried motion, a carry kind with no motion is refused, and a record the receiver
/// would refuse for its size is refused by the encoder or the sink instead.
/// </summary>
public sealed class WorldFederationSnapshotWireLawTests(ITestOutputHelper output) {
    private static readonly WorldPoseCarry Motion = new(
        Rotation: Quaternion.Normalize(value: new Quaternion(x: 0.1f, y: 0.2f, z: 0.3f, w: 0.9f)),
        Scale: 2f,
        Translation: new Vector3(x: 4f, y: -5f, z: 6f)
    );

    private static EntitySnapshot Entity(int index, EntityContinuity continuity, ReadOnlyMemory<long> state = default, ReadOnlyMemory<short> wears = default) => new(
        Active: true,
        BodyColor: Vector3.One,
        Continuity: continuity,
        Generation: 7,
        Heading: 0.25f,
        Index: index,
        Kit: 1,
        // Past one byte, so a look index that narrowed on the wire would fail every round trip here.
        Look: 300,
        Orientation: Quaternion.Identity,
        PlacementId: "placed/one",
        Position: new Vector3(x: index, y: 1f, z: 2f),
        State: state,
        Wears: wears
    );
    private static WorldSnapshot Snapshot(EntitySnapshot[] entries) => new(
        Authority: "wire",
        Entries: entries,
        Revision: 1,
        StepTicks: 1UL,
        Tick: 1UL
    );

    // Discover the fields on the delivered record, independently of the wire declaration. An unfamiliar type
    // must ask for a witness, never make the round trip pass by comparing two defaults.
    private static readonly MemberInfo[] Members = [.. typeof(EntitySnapshot)
        .GetMembers(BindingFlags.Public | BindingFlags.Instance).Where(member => member is PropertyInfo or FieldInfo)];

    public static TheoryData<string> EntityMembers => new(Members.Select(member => member.Name));

    private static EntitySnapshot PopulatedExcept(string? omitted = null) {
        object entry = default(EntitySnapshot);
        foreach (var member in Members) {
            if (member.Name == omitted) { continue; }
            var type = member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;
            object value = type switch {
                _ when type == typeof(int) => member.Name == nameof(EntitySnapshot.Index) ? 7 : 3,
                _ when type == typeof(byte) => (byte)2,
                _ when type == typeof(ushort) => (ushort)300,
                _ when type == typeof(float) => -0.25f,
                _ when type == typeof(bool) => true,
                _ when type == typeof(string) => "placed/one",
                _ when type == typeof(Vector3) => new Vector3(1.5f, -2f, 3f),
                _ when type == typeof(Quaternion) => Motion.Rotation,
                _ when type == typeof(BodyFacts) => BodyFacts.Grounded | BodyFacts.Carrying,
                _ when type == typeof(EntityContinuity) => new EntityContinuity(EntityContinuityKind.Carry, 0.5f, Motion),
                _ when type == typeof(ReadOnlyMemory<long>) => new ReadOnlyMemory<long>([long.MinValue, 17]),
                _ when type == typeof(ReadOnlyMemory<short>) => new ReadOnlyMemory<short>([-1, 300]),
                _ => throw new InvalidOperationException($"Supply a non-default value for EntitySnapshot.{member.Name} ({type})."),
            };
            if (member is PropertyInfo p) { p.SetValue(entry, value); }
            else { ((FieldInfo)member).SetValue(entry, value); }
        }
        return (EntitySnapshot)entry;
    }

    private static string Render(byte[] encoded) {
        var payload = WorldFederationCodec.Stamped(new WorldStreamStamp(1, 1, 1), encoded);
        var text = WorldDisclosureComparison.Render(new WorldDisclosureEvent("observer", 1, 1, WorldDisclosureSession.SnapshotDoor, false, payload));
        Assert.Contains(" | body ", text, StringComparison.Ordinal); // A hex fallback would hide a missing report field.
        return text;
    }

    [Theory]
    [MemberData(nameof(EntityMembers))]
    public void EveryEntityMemberReachesThePeerTheBatchAndTheDisclosureReport(string member) {
        var full = Snapshot([PopulatedExcept()]);
        var changed = Snapshot([PopulatedExcept(member)]);

        static byte[] RoundTrip(WorldSnapshot snapshot) {
            var encoded = WorldFederationCodec.EncodeSnapshot(in snapshot);
            Assert.True(WorldFederationCodec.TryDecodeSnapshot(encoded, out var decoded, out var failure), failure.ToString());
            Assert.True(DeepEqual.Compare(snapshot.Entries, decoded.Entries), DeepEqual.LastMismatchPath);
            return encoded;
        }

        var first = RoundTrip(full);
        var second = RoundTrip(changed);
        Assert.Multiple(
            () => Assert.NotEqual(WorldFederationCodec.SnapshotEntriesDigest(in full), WorldFederationCodec.SnapshotEntriesDigest(in changed)),
            () => Assert.NotEqual(Render(first), Render(second)));
    }

    [Fact]
    public async Task EachMemberCanChangeAloneAgainstTheLastQueuedSample() {
        var ct = TestContext.Current.CancellationToken;
        var current = true;
        var sink = new WorldFederationProjectionSink(WorldDisclosureTier.Replica,
            static () => new WorldSinkDisclosure(new WorldObserverDisclosure(UpdateSeconds: 0), -1), isCurrent: () => current);
        var full = PopulatedExcept();
        var rows = new List<EntitySnapshot> { full };
        foreach (var member in Members) {
            rows.Add(PopulatedExcept(member.Name));
            rows.Add(full);
        }
        // Numeric equality alone would drop a change in the sign bit of zero.
        var zero = full with { Position = default, Orientation = Quaternion.Identity, BodyColor = default, Heading = 0 };
        rows.Add(zero);
        rows.Add(zero with { Position = new(-0f, 0, 0), Orientation = new(0, 0, -0f, 1), BodyColor = new(0, -0f, 0), Heading = -0f });
        rows.Add(zero);

        foreach (var row in rows) { sink.DeliverSnapshot(Snapshot([row]), default); }
        current = false;
        sink.DeliverSnapshot(default, default); // Close the producer before draining its reliable queue.
        using var wire = new MemoryStream();
        await sink.PumpAsync(wire, ct);
        wire.Position = 0;
        var receiver = new WorldProjectionSamples();
        for (var i = 0; i < rows.Count; i++) {
            var frame = await WorldFederationCodec.ReadResponseAsync(wire, ct);
            Assert.True(frame.Ok);
            Assert.Equal((byte)(i == 0 ? WorldFederationResponse.Snapshot : WorldFederationResponse.SnapshotDelta), frame.Kind);
            Assert.True(WorldFederationCodec.TryReadStamped(frame.Body.Span, out var stamp, out var body, out _));
            Assert.True(receiver.TryReceive(stamp, i != 0, body, out var actual, out var failure), failure.ToString());
            var expected = Snapshot([rows[i]]);
            Assert.True(DeepEqual.Compare(expected.Entries, actual.Entries), DeepEqual.LastMismatchPath);
            Assert.Equal(WorldFederationCodec.SnapshotEntriesDigest(expected), WorldFederationCodec.SnapshotEntriesDigest(actual));
        }
        Assert.Equal(wire.Length, wire.Position);
    }

    /// <summary>Every continuity kind that may hold a carried motion decodes to the entity that was encoded, and the
    /// fields after the continuity head (generation, placement id, state, attachment cases) decode to theirs, so no kind
    /// shifts the record.</summary>
    [Theory]
    [InlineData(EntityContinuityKind.Continuous, false)]
    [InlineData(EntityContinuityKind.Continuous, true)]
    [InlineData(EntityContinuityKind.Teleport, false)]
    [InlineData(EntityContinuityKind.Teleport, true)]
    [InlineData(EntityContinuityKind.Correction, false)]
    [InlineData(EntityContinuityKind.Correction, true)]
    [InlineData(EntityContinuityKind.Carry, true)]
    public void AContinuityRoundTripsWhetherOrNotItHoldsACarry(EntityContinuityKind kind, bool carried) {
        var continuity = new EntityContinuity(
            Carried: (carried ? Motion : null),
            Kind: kind,
            Seconds: ((kind == EntityContinuityKind.Correction) ? 0.5f : 0f)
        );
        long[] state = [3L, -4L];
        short[] wears = [1, -1, 300];
        var snapshot = Snapshot(entries: [Entity(index: 0, continuity: continuity), Entity(index: 1, continuity: continuity, state: state, wears: wears)]);

        Assert.True(
            condition: WorldFederationCodec.TryDecodeSnapshot(body: WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot), failure: out var failure, snapshot: out var decoded),
            userMessage: failure.ToString()
        );
        Assert.Equal(expected: 2, actual: decoded.Entries.Length);

        for (var index = 0; (index < 2); index++) {
            var expected = snapshot.Entries.Span[index];
            var actual = decoded.Entries.Span[index];

            Assert.Equal(expected: expected.Continuity, actual: actual.Continuity);
            Assert.Equal(expected: (expected with { State = default, Wears = default }), actual: (actual with { State = default, Wears = default }));
            Assert.Equal(expected: expected.State.ToArray(), actual: actual.State.ToArray());
            Assert.Equal(expected: expected.Wears.ToArray(), actual: actual.Wears.ToArray());
        }
    }
    /// <summary>An attachment case below -1 names no case and is refused as malformed.</summary>
    [Fact]
    public void AnAttachmentCaseBelowNoneIsRefused() {
        var snapshot = Snapshot(entries: [Entity(index: 0, continuity: EntityContinuity.Teleport, wears: new short[] { -2 })]);

        Assert.False(condition: WorldFederationCodec.TryDecodeSnapshot(body: WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot), failure: out var failure, snapshot: out _));
        output.WriteLine(message: failure.ToString());
    }
    /// <summary>A carry kind that arrives without its motion is refused as malformed rather than decoded into an entity
    /// a consumer cannot apply.</summary>
    [Fact]
    public void ACarryKindWithNoCarriedMotionIsRefused() {
        var snapshot = Snapshot(entries: [Entity(index: 0, continuity: new EntityContinuity(Kind: EntityContinuityKind.Carry))]);

        Assert.False(condition: WorldFederationCodec.TryDecodeSnapshot(body: WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot), failure: out var failure, snapshot: out _));
        Assert.Equal(expected: Puck.Networking.WireRefusal.PayloadMalformed, actual: failure.Refusal);
    }
    /// <summary>A dense 4,096-body table, every body carrying the most register slots a definition may
    /// declare, encodes larger than the 4 MiB the receiver's cap once was, and is within the cap now.</summary>
    [Fact]
    public void ADenseTableOfFullRegisterFilesIsWithinTheReceiversCap() {
        var state = new long[StateCapacity.MaxBodySlots];
        var entries = new EntitySnapshot[4096];

        for (var index = 0; (index < entries.Length); index++) {
            entries[index] = Entity(index: index, continuity: EntityContinuity.Continuous, state: state);
        }

        var snapshot = Snapshot(entries: entries);
        var encoded = WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot);
        var stamped = (WorldFederationCodec.StreamStampBytes + encoded.Length);

        output.WriteLine(message: $"ceiling table with {state.Length} register slots per body: {encoded.Length:N0} bytes");
        Assert.True(condition: (encoded.Length > ((4 * 1024) * 1024)));
        Assert.True(condition: WorldFederationCodec.WithinResponseCap(kind: WorldFederationResponse.Snapshot, length: stamped));
        Assert.True(
            condition: WorldFederationCodec.TryDecodeSnapshot(body: encoded, failure: out var failure, snapshot: out var decoded),
            userMessage: failure.ToString()
        );
        Assert.Equal(expected: entries.Length, actual: decoded.Entries.Length);
    }
    /// <summary>An encoder asked for a snapshot the receiver's cap would refuse refuses it first, as an unencodable
    /// snapshot (<see cref="ArgumentException"/>) every caller already handles.</summary>
    [Fact]
    public void AnOverCapSnapshotIsRefusedByTheEncoder() {
        var snapshot = Snapshot(entries: OverCap());

        Assert.Throws<ArgumentException>(testCode: () => WorldFederationCodec.EncodeSnapshot(snapshot: in snapshot));
    }
    /// <summary>A projection sink whose composed snapshot record is over the receiver's cap detaches by name and queues
    /// nothing, so the peer is never sent a record it must drop the stream to refuse.</summary>
    [Fact]
    public void AnOverCapSnapshotDetachesTheSinkByName() {
        var sink = new WorldFederationProjectionSink(
            disclosure: static () => new WorldSinkDisclosure(ObserverBodyIndex: -1, Policy: new WorldObserverDisclosure(UpdateSeconds: 0f)),
            tier: WorldDisclosureTier.Replica
        );
        var hub = new WorldOutputHub();

        using var lease = hub.Subscribe(sink: sink);

        var snapshot = Snapshot(entries: OverCap());

        hub.DeliverSnapshot(snapshot: in snapshot);
        Assert.False(condition: hub.HasTypedSubscribers);
        Assert.Equal(expected: WorldFederationProjectionSink.OversizeDetachReason, actual: sink.DetachReason);
        Assert.Equal(expected: 0, actual: sink.PendingDeliveries);
    }

    // Enough full-register bodies that one record cannot fit the frame ceiling.
    private static EntitySnapshot[] OverCap() {
        var state = new long[StateCapacity.MaxBodySlots];
        var entries = new EntitySnapshot[31_000];

        for (var index = 0; (index < entries.Length); index++) {
            entries[index] = Entity(index: index, continuity: EntityContinuity.Continuous, state: state);
        }

        return entries;
    }
}
