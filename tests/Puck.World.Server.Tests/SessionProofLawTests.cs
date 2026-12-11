using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Every scene proof, local or relayed, holds from a record of each stream it judges, never from a tick: an
/// image a mirror applied before that record, at the same tick or any other, is not covered, and the first image applied
/// from it on is, without another step.</summary>
public sealed class SessionProofLawTests {
    /// <summary>A paused world's edit that turns a local session shown delivers at the tick the world stands at, so the
    /// images before and after it share a tick. The proof the edit's delivery settles refuses the frames read before it,
    /// from the world's own fan-out and from the session's stream, and covers the ones read once each reader applied the
    /// edit, with no step between.</summary>
    [Fact]
    public void ALocalProofSettledByAPausedEditCoversOnlyImagesAppliedFromItsRecords() {
        var table = StreamGenerationLawTests.Table();
        using var fixture = Fixtures.FreshServer(table with {
            PopulationRaw = (table.Population with { Disclosure = new WorldObserverDisclosure(Mode: WorldObserverDisclosureMode.SelfOnly) }),
        });
        var replica = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        using var attached = fixture.Server.AttachSink(sink: replica);
        var session = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        using var observation = fixture.Server.TryObserveAsSession(refusal: out var refusal, sink: session, sourceAuthority: "spectator");

        Assert.True(observation is not null, refusal);
        fixture.Step();
        // The policy redacts bodies, so the session is handed less than the whole scene.
        Assert.False(Assert.IsType<WorldSceneProof>(observation.SceneProof).Share.SharesAuthority);
        var replicaBefore = Read(mirror: replica);
        var sessionBefore = Read(mirror: session);

        fixture.Server.EnqueueMutation(new WorldMutation.SetPopulationDefaults(Principal: Principal.Console,
            Population: (fixture.Server.Definition.Population with { Disclosure = new WorldObserverDisclosure(Mode: WorldObserverDisclosureMode.All) })));
        Assert.True(fixture.Server.DrainAdministrative());
        var proof = Assert.IsType<WorldSceneProof>(observation.SceneProof).Share;

        Assert.True(proof.SharesAuthority);
        Assert.Equal(replicaBefore.First, proof.Start.Tick);
        Assert.False(proof.CoversWhole(frame: replicaBefore));
        Assert.True(replicaBefore.Lags);
        Assert.False(proof.Covers(frame: sessionBefore));

        // No step: the paused world covers what its readers applied from the edit on.
        var replicaAfter = Read(mirror: replica);
        var sessionAfter = Read(mirror: session);

        Assert.Equal(replicaBefore.First, replicaAfter.First);
        Assert.True(proof.CoversWhole(frame: replicaAfter));
        Assert.True(proof.Covers(frame: sessionAfter));
    }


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
        var before = Read(mirror: mirror);
        // The edit at the same tick opens a shown run at the table's own record.
        var table = new WorldStreamStamp(Generation: 0L, Ordinal: 56L, Stream: Stream);
        var proof = Assert.IsType<WorldSceneShare>(new WorldRelayedSession(Screen: 0, Self: true, Tier: WorldDisclosureTier.Replica, Withheld: null, Since: table.Ordinal).Proof(table: in table));

        Assert.Equal(55L, before.Revision);
        Assert.False(proof.CoversWhole(frame: before));
        Assert.True(before.Lags);

        mirror.DeliverSnapshot(snapshot: Snapshot(tick: Tick), stream: new WorldStreamStamp(Generation: 0L, Ordinal: 57L, Stream: Stream));
        var after = Read(mirror: mirror);

        Assert.True(proof.CoversWhole(frame: after));
        // A relayed proof names no fan-out, so it covers no frame of one, and the default value covers nothing.
        Assert.False(proof.CoversWhole(frame: new WorldFrameDelivery(first: Tick, generation: 0L, last: Tick, revision: long.MaxValue, stream: 0UL)));
        Assert.False(default(WorldSceneShare).CoversWhole(frame: after));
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
        Fields: new WorldFieldChanges(Catalog: null, Cells: default, Full: true, Runs: default, Values: default),
        Revision: 0,
        StepTicks: 1UL,
        Tick: tick
    );
    // A frame's stamp as its stamper takes it at a capture's start: the span, the tick and the revision, in that order.
    private static WorldFrameDelivery Read(WorldSessionMirror mirror) {
        var span = mirror.Span;
        var tick = mirror.Tick;

        return new WorldFrameDelivery(first: tick, generation: span.Generation, last: tick, revision: mirror.Revision, stream: span.Stream);
    }
}
