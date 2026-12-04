using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>A relayed session table proves a session's picture from the record that opened its run on, never from a
/// tick: an image a mirror applied before the table, at the same tick or any other, is not covered, and the first image
/// applied after it is.</summary>
public sealed class RelayedSessionProofLawTests {
    /// <summary>A paused world's edit delivers again at the tick it stands at, so a table that shows a session only after
    /// the edit shares its tick with the image before it. The proof covers the frame read from the image after the table
    /// and refuses the one read before, which asks its stamper for a later read.</summary>
    [Fact]
    public void ATableRelayedAtATickCoversOnlyImagesAppliedAfterIt() {
        const ulong Stream = 7UL;
        const ulong Tick = 100UL;
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);

        mirror.DeliverDefinition(definition: Fixtures.BuildDocument(), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 54L, Stream: Stream), version: default);
        mirror.DeliverSnapshot(snapshot: Snapshot(tick: Tick), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 55L, Stream: Stream));
        var before = Read(mirror: mirror, tick: Tick);
        // The edit at the same tick opens a shown run at the table's own record.
        var table = new WorldStreamStamp(Generation: 0L, Ordinal: 56L, Stream: Stream);
        var proof = Assert.IsType<WorldSceneShare>(new WorldRelayedSession(Screen: 0, Self: true, Tier: WorldDisclosureTier.Replica, Withheld: null, Since: table.Ordinal).Proof(table: in table));

        Assert.Equal(55L, before.Revision);
        Assert.False(proof.CoversWhole(frame: before));
        Assert.True(before.Lags);

        mirror.DeliverSnapshot(snapshot: Snapshot(tick: Tick), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 57L, Stream: Stream));
        var after = Read(mirror: mirror, tick: Tick);

        Assert.True(proof.CoversWhole(frame: after));
        // A row that withholds, or names a run opened after its own table, proves nothing.
        Assert.Null(new WorldRelayedSession(Screen: 0, Self: true, Tier: WorldDisclosureTier.Replica, Withheld: "withheld").Proof(table: in table));
        Assert.Null(new WorldRelayedSession(Screen: 0, Self: true, Tier: WorldDisclosureTier.Replica, Withheld: null, Since: 57L).Proof(table: in table));
    }

    /// <summary>A cut ends the span the mirror's revision belongs to: until the next generation's first image is
    /// applied, nothing the mirror holds is read at a revision a proof of the new generation covers.</summary>
    [Fact]
    public void ACutLeavesNoRevisionOfTheEndedSpan() {
        const ulong Stream = 7UL;
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);

        mirror.DeliverDefinition(definition: Fixtures.BuildDocument(), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 1L, Stream: Stream), version: default);
        mirror.DeliverSnapshot(snapshot: Snapshot(tick: 40UL), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 90L, Stream: Stream));
        mirror.DeliverCut(stream: new WorldStreamStamp(Generation: 1L, Ordinal: 91L, Stream: Stream), terminal: false);

        Assert.Equal(1L, mirror.Span.Generation);
        Assert.Equal(0L, mirror.Revision);
    }

    private static WorldSnapshot Snapshot(ulong tick) => new(
        Authority: "authority",
        EngineTick: tick,
        Entries: ReadOnlyMemory<EntitySnapshot>.Empty,
        FieldsFull: true,
        Revision: 0,
        StepTicks: 1UL,
        Tick: tick
    );
    // A frame's stamp as its stamper takes it at a capture's start: the span, the tick and the revision, in that order.
    private static WorldFrameDelivery Read(WorldSessionMirror mirror, ulong tick) {
        var span = mirror.Span;

        return new WorldFrameDelivery(first: tick, generation: span.Generation, last: tick, revision: mirror.Revision, stream: span.Stream);
    }
}
