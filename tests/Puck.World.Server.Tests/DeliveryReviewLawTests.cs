using Puck.Assets.Documents;
using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Counterexamples from the step-one delivery review, through live views and actual session deliveries.</summary>
public sealed class DeliveryReviewLawTests {
    private static WorldAdmissionEntry Admission(WorldDisclosureTier tier) => new(Domain: "*", Disclosure: tier,
        Mode: WorldAdmissionTrustMode.FederatedAuthority,
        Grants: [new WorldAdmissionGrant(Capability: WorldCapability.Observe, Subject: GrantSubject.All, Budget: 100)]);
    private static WorldStateRow Row(long value = 3, HiddenCells hidden = HiddenCells.Omit, bool secret = true) => new(
        Name: CellName.Parse("hand"), Kind: CellKind.Int, Visibility: new StateVisibility(Hidden: hidden), CellVisibility: true,
        Cells: new[] { new StateCell(CellName.Parse("pub"), CellValue.Int(value)) }
            .Concat(secret ? [new StateCell(CellName.Parse("secret"), CellValue.Int(7), Visibility: new StateVisibility(Readers: ["seat1"]))] : []).ToArray());
    private static WorldDefinition Document(WorldStateRow? row = null, WorldDisclosureTier tier = WorldDisclosureTier.Replica) =>
        Fixtures.BuildDocument() with { Admission = [Admission(tier)], StateRaw = new WorldStateSection(World: [row ?? Row()]) };
    private static WorldRecipientView View(WorldFixture fixture, WorldDisclosureImages images, WorldDisclosureTier tier = WorldDisclosureTier.Replica) =>
        new(() => fixture.Server.Definition, () => fixture.Server.Arena, Principal.Seat(1), tier, () => true, images,
            fixture.Server.AuthorityIdentity, () => fixture.Server.DeliveryTime);
    private static WorldSessionObservation Observe(WorldFixture fixture, SessionReplica sink) {
        var observation = fixture.Server.TryObserveAsSession(refusal: out var refusal, sink: sink, sourceAuthority: "reader");
        Assert.NotNull(observation);
        Assert.True(string.IsNullOrEmpty(refusal), refusal);
        return observation!;
    }

    [Theory]
    [InlineData(WorldDisclosureTier.Replica)]
    [InlineData(WorldDisclosureTier.Presentation)]
    public void PublicAndAdmittedPhysicalFieldsReachBothTiersWhileExcludedFieldsDoNot(WorldDisclosureTier tier) {
        var region = new WorldFieldsSection(Name: "ground",
            Lattice: new WorldFieldLatticeDefinition(new DocumentVector3(0, 0, 0), 1, 2, 2, 2, StepEveryTicks: 1),
            Fields: [new WorldFieldRow(Name: "publicField", Min: 0, Max: 100), new WorldFieldRow(Name: "admittedField", Min: 0, Max: 100),
                new WorldFieldRow(Name: "excludedField", Min: 0, Max: 100)],
            Reactions: [.. new[] { "publicField", "admittedField", "excludedField" }.Select(name =>
                new WorldReaction.Transform(When: [], Then: [new WorldFieldWrite(Field: name, Op: WorldFieldWriteOp.Add, Value: 1)]))]);
        var section = WorldFieldsSection.ToStateSection([region]);
        section = section with { World = section.World!.Select(row => row.Name.Value switch {
            "admittedField" => row with { Visibility = new StateVisibility(ReadersFrom: "readers") },
            "excludedField" => row with { Visibility = new StateVisibility(Readers: ["seat1"]) },
            _ => row,
        }).Append(new WorldStateRow(Name: CellName.Parse("readers"), Kind: CellKind.Text, Domain: StateDomain.Keys.Instance,
            Cells: [new StateCell(CellName.Parse("allowed"), CellValue.Text("session:0:1"))])).ToArray() };
        using var fixture = Fixtures.FreshServer(Document(tier: tier) with { StateRaw = section });
        var sink = new SessionReplica();
        using var observation = Observe(fixture, sink);
        Assert.Equal("session:0:1", observation.Session.Describe());
        Assert.Contains(sink.Deltas, delta => delta.FieldName == "publicField");
        Assert.Contains(sink.Deltas, delta => delta.FieldName == "admittedField");
        Assert.DoesNotContain(sink.Deltas, delta => delta.FieldName == "excludedField");
        sink.Deltas.Clear();
        fixture.Step();
        Assert.Contains(sink.Deltas, delta => delta.FieldName == "publicField" && delta.Raw != 0);
        Assert.Contains(sink.Deltas, delta => delta.FieldName == "admittedField" && delta.Raw != 0);
        Assert.DoesNotContain(sink.Deltas, delta => delta.FieldName == "excludedField");
    }

    /// <summary>A field grid is disclosed whole or not at all, so admitting one changes the recipient's document and owes
    /// its stream a primer that carries the field whole: every cell, in a full image, under a catalog that now names it.
    /// Before it, the stream carries nothing of the field.</summary>
    [Fact]
    public void AdmittingAFieldOwesAPrimerThatCarriesItWhole() {
        var region = new WorldFieldsSection(Name: "ground",
            Lattice: new WorldFieldLatticeDefinition(new DocumentVector3(0, 0, 0), 1, 2, 2, 2, StepEveryTicks: 1),
            Fields: [new WorldFieldRow(Name: "publicField", Min: 0, Max: 100), new WorldFieldRow(Name: "admittedField", Min: 0, Max: 100)],
            Reactions: [.. new[] { "publicField", "admittedField" }.Select(name =>
                new WorldReaction.Transform(When: [], Then: [new WorldFieldWrite(Field: name, Op: WorldFieldWriteOp.Add, Value: 1)]))]);
        var section = WorldFieldsSection.ToStateSection([region]);
        section = section with { World = section.World!.Select(row => (row.Name.Value == "admittedField")
            ? row with { Visibility = new StateVisibility(ReadersFrom: "readers") } : row)
            .Append(new WorldStateRow(Name: CellName.Parse("readers"), Kind: CellKind.Text, Domain: StateDomain.Keys.Instance,
                Cells: [new StateCell(CellName.Parse("allowed"), CellValue.Text("session:9:9"))])).ToArray() };
        using var fixture = Fixtures.FreshServer(Document() with { StateRaw = section });
        var sink = new SessionReplica();
        using var observation = Observe(fixture, sink);

        fixture.Step();
        Assert.Contains(sink.Deltas, delta => delta.FieldName == "publicField");
        Assert.DoesNotContain(sink.Deltas, delta => delta.FieldName == "admittedField");
        sink.Deltas.Clear();
        sink.Fulls.Clear();
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "readers", "allowed", 0, WorldDocumentWriteKind.Set, Text: "session:0:1"));
        Assert.True(fixture.Server.DrainAdministrative());
        Assert.Contains(true, sink.Fulls);
        Assert.Equal(8, sink.Deltas.Where(delta => delta.FieldName == "admittedField").Select(delta => delta.Cell).Distinct().Count());
    }

    [Fact]
    public void ARestrictedAdministrativeWriteBeforeTheFirstTickCannotPoisonTheSharedImage() {
        using var fixture = Fixtures.FreshServer(Document());
        var sink = new SessionReplica();
        using var observation = Observe(fixture, sink);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 11, WorldDocumentWriteKind.Set));
        Assert.True(fixture.Server.DrainAdministrative());
        Assert.Equal(0UL, fixture.Server.CompletedTick);
        Assert.Equal(11L, sink.Read("hand", "pub"));
        fixture.Step();
        Assert.Equal(11L, sink.Read("hand", "pub"));
    }

    [Fact]
    public void AReadableWriteMissedByAThrottledStreamCannotUseTheNextWindowsKeyProof() {
        using var fixture = Fixtures.FreshServer(Document());
        var images = new WorldDisclosureImages();
        var view = View(fixture, images);
        var changes = new ArenaChangedKeys();
        images.BeginTick(changes);
        Assert.Equal(3L, view.Image(0).Cells[0].Value.Raw);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 11, WorldDocumentWriteKind.Set));
        Assert.True(fixture.Server.DrainAdministrative());
        changes.Clear();
        images.BeginTick(changes);
        Assert.Equal(11L, view.Image(0).Cells[0].Value.Raw);
    }

    [Fact]
    public void AStateClockCorrectionIsDeliveredEvenWhenItsSourceIsNotAnObservation() {
        var document = Document(tier: WorldDisclosureTier.Presentation) with {
            StateRaw = new WorldStateSection(World: [new WorldStateRow(Name: CellName.Parse("phase"), Kind: CellKind.Fixed,
                Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(0))])]),
            TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock(Name: "day", State: "phase")]),
            RenderRaw = new WorldRenderDefaults(Atmosphere: new WorldRenderAtmosphere(Fog: new WorldRenderFog(
                Density: new BindableScalar(keys: new WorldKeyTrack<BindableScalar>(clock: "day", keys: [
                    new WorldKey<BindableScalar>(At: 0, Value: 0, Ease: WorldEase.Linear), new WorldKey<BindableScalar>(At: 0.5, Value: 0.1f, Ease: WorldEase.Linear)])))))
        };
        using var fixture = Fixtures.FreshServer(document);
        var images = new WorldDisclosureImages();
        var view = View(fixture, images, WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Equal(WorldProjectionDeliveryKind.Document, feed.Compose(view, cursor).Kind);
        Assert.Null(view.Image(0).Observation);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "phase", WorldStateRow.SlotKey.Value, 16384, WorldDocumentWriteKind.Set));
        Assert.True(fixture.Server.DrainAdministrative());
        var correction = feed.Compose(view, cursor);
        Assert.Equal(WorldProjectionDeliveryKind.Delta, correction.Kind);
        Assert.NotEqual(0UL, Assert.Single(correction.Projection!.Timeline!.Clocks!).Anchor!.Phase);
        Assert.Equal(2L, cursor.Sequence);
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
    }

    [Fact]
    public void AStateOnlyTickDeliversItsRowsWithoutComposingTheDisclosedDefinitionAgain() {
        using var fixture = Fixtures.FreshServer(Document(Row(hidden: HiddenCells.Count)));
        var sink = new SessionReplica();
        using var observation = Observe(fixture, sink);
        fixture.Step();
        var work = fixture.Server.DisclosureWorkSource;
        long Read(Puck.Abstractions.Counting.WorkKind kind) {
            Assert.True(work.TryRead(kind, out var value));
            return value;
        }
        var compositions = Read(WorldDisclosureImages.DefinitionCompositions);
        var bytes = Read(WorldDisclosureImages.DefinitionBytes);
        for (var value = 20L; value < 23L; value++) {
            fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", value, WorldDocumentWriteKind.Set));
            fixture.Step();
            Assert.Equal(value, sink.Read("hand", "pub"));
        }
        Assert.Equal(compositions, Read(WorldDisclosureImages.DefinitionCompositions));
        Assert.Equal(bytes, Read(WorldDisclosureImages.DefinitionBytes));
        // A new row is definition-level content: the next delivery composes the document again and carries it.
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateRow(Principal.Console,
            new WorldStateRow(Name: CellName.Parse("public"), Kind: CellKind.Int, Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Int(4))])));
        fixture.Step();
        Assert.True(Read(WorldDisclosureImages.DefinitionCompositions) > compositions);
        Assert.Equal(4L, sink.Read("public", WorldStateRow.SlotKey.Value));
    }

    [Fact]
    public void WholeReplicaRowsKeepTheirStorageMetadata() {
        var row = Row() with { Visibility = null, CellVisibility = false, Domain = new StateDomain.Ring(Capacity: 8),
            Cells = [new StateCell(CellName.Parse("0"), CellValue.Int(3))], HistoryCursor = 12 };
        using var fixture = Fixtures.FreshServer(Document(row));
        var view = View(fixture, new WorldDisclosureImages());
        var expected = WorldStateDisclosure.Disclose(fixture.Server.Definition, fixture.Server.Arena, Principal.Seat(1)).Definition.AuthoredState[0];
        var actual = view.Definition.AuthoredState[0];
        Assert.NotEqual(0, expected.HistoryCursor);
        Assert.Equal(expected.DrawCursor, actual.DrawCursor);
        Assert.Equal(expected.HistoryCursor, actual.HistoryCursor);
        Assert.Equal(expected.ReservedCapacity, actual.ReservedCapacity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AuthorityAndAdmittedRecipientsCannotSeedEachOthersStorageMetadata(bool authorityFirst) {
        var row = Row() with { Domain = new StateDomain.Ring(Capacity: 8), HistoryCursor = 12,
            Cells = [new StateCell(CellName.Parse("0"), CellValue.Int(3), Visibility: new StateVisibility(Readers: ["seat2"]))] };
        using var fixture = Fixtures.FreshServer(Document(row));
        var images = new WorldDisclosureImages();
        var recipient = View(fixture, images);
        var authority = new WorldRecipientView(() => fixture.Server.Definition, () => fixture.Server.Arena,
            Principal.Console, WorldDisclosureTier.Replica, () => true, images, fixture.Server.AuthorityIdentity, () => fixture.Server.DeliveryTime, () => fixture.Server.Grants.IsOperator(Principal.Console));
        var authorityCursor = new WorldDeliveryCursor();
        var recipientCursor = new WorldDeliveryCursor();
        var first = (authorityFirst ? authorityCursor.DeliverDefinition(authority) : recipientCursor.DeliverDefinition(recipient))!;
        var second = (authorityFirst ? recipientCursor.DeliverDefinition(recipient) : authorityCursor.DeliverDefinition(authority))!;
        Assert.Equal(12, (authorityFirst ? first : second).AuthoredState[0].HistoryCursor);
        Assert.Equal(0, (authorityFirst ? second : first).AuthoredState[0].HistoryCursor);
    }

    [Theory]
    [InlineData(HiddenCells.Omit)]
    [InlineData(HiddenCells.Count)]
    [InlineData(HiddenCells.Placeholder)]
    public void ReplicaMetadataPrimingAndReplacementNeverDependOnTheCurrentHiddenCount(HiddenCells policy) {
        static (long[] Versions, bool[] Metadata, long[] Quiet) Run(HiddenCells hidden, bool secret) {
            using var fixture = Fixtures.FreshServer(Document(Row(hidden: hidden, secret: secret)));
            var sink = new SessionReplica();
            using var observation = Observe(fixture, sink);
            var metadata = new List<bool> { sink.State.Observation(0) is not null };
            // A public definition change replaces StateRaw in the disclosed document just as a placement refresh
            // does; its metadata must be complete before a subsequent quiet tick.
            fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateRow(Principal.Console,
                new WorldStateRow(Name: CellName.Parse("public"), Kind: CellKind.Int, Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Int(4))])));
            fixture.Step();
            metadata.Add(sink.State.Observation(0) is not null);
            var before = sink.Versions.ToArray();
            fixture.Step();
            return (before, metadata.ToArray(), sink.Versions.Skip(before.Length).ToArray());
        }
        var zero = Run(policy, false);
        var one = Run(policy, true);
        Assert.Equal(zero.Versions, one.Versions);
        Assert.Equal(zero.Quiet, one.Quiet);
        Assert.All(zero.Metadata.Concat(one.Metadata), Assert.True);
        Assert.All(one.Quiet, version => Assert.Equal(one.Versions[^1], version));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplicaRestoreCompletesItsObservationHeadersBeforeAnyFollowingTick(bool secret) {
        using var fixture = Fixtures.FreshServer(Document(Row(hidden: HiddenCells.Count, secret: secret)));
        var sink = new SessionReplica();
        using var observation = Observe(fixture, sink);
        Assert.True(fixture.Server.TryCaptureCheckpoint(WorldAuthorityHostRowCheckpoint.Empty, out var checkpoint, out var reason), reason);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 11, WorldDocumentWriteKind.Set));
        fixture.Step();
        Assert.Equal(11L, sink.Read("hand", "pub"));
        // Restore delivers a document outside the tick, with no ordinary snapshot following it.
        fixture.Server.RestoreCheckpoint(checkpoint!);
        Assert.Equal(3L, sink.Read("hand", "pub"));
        Assert.NotNull(sink.State.Observation(0));
        Assert.Equal(secret ? 1 : 0, sink.State.Observation(0)!.HiddenCount);
        var sequence = sink.Versions[^1];
        fixture.Step();
        Assert.Equal(sequence, sink.Versions[^1]);
    }

    [Fact]
    public async Task AFrameMoveCompletesTheReplicaWithItsRowsAloneAndLeavesItAsAFreshPrimeWould() {
        var accounts = new WorldStateRow(Name: CellName.Parse("accounts"), Kind: CellKind.Text, Capacity: 4, Cells: []);
        var template = new WorldPlacement(Id: "stores", PrototypeId: "store", Position: new DocumentVector3(10, 0, 10), YawDegrees: 0f, Scale: 1f,
            Distribution: new WorldDistribution(
                Region: new WorldDistributionRegion.Lattice(StepA: new DocumentVector3(2, 0, 0), CountA: 4, StepB: new DocumentVector3(0, 0, 1), CountB: 1),
                Fill: new WorldSequence(Name: WorldSequence.None, Offset: 0, Step: 0f)),
            Deal: new WorldPlacementDeal(Row: "accounts"));
        using var fixture = Fixtures.FreshServer(Document(Row(hidden: HiddenCells.Count)) with {
            StateRaw = new WorldStateSection(World: [Row(hidden: HiddenCells.Count), accounts]),
            CreationsRaw = [CreationFixtures.UnitSphere(id: "store")],
            PlacementRowsRaw = [template],
        });
        var dealt = new SessionReplica();
        using var observation = Observe(fixture, dealt);
        // A federation peer, the public observer, whose cadence samples none of this law's ticks.
        var current = true;
        var peer = new WorldFederationProjectionSink(WorldDisclosureTier.Replica,
            () => new WorldSinkDisclosure(new WorldObserverDisclosure(UpdateSeconds: WorldObserverDisclosure.MaximumUpdateSeconds), -1), server: fixture.Server, isCurrent: () => current);
        using var attached = fixture.Server.AttachSink(peer);
        fixture.Step();
        // A grant moves no reader's disclosure, so a value it shares a step with travels in the tick's cells alone: no
        // document and no primer.
        var definitions = dealt.Definitions;
        var states = dealt.States;
        var snapshots = dealt.Snapshots;
        Assert.True(fixture.Server.GrantTable.TryGrant(new WorldGrant(Principal.Seat(2), WorldCapability.Edit, GrantSubject.State(name: "accounts"), false), Principal.Console, out var reason), reason);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 9L, WorldDocumentWriteKind.Set));
        fixture.Step();
        Assert.Equal((definitions, states, snapshots + 1), (dealt.Definitions, dealt.States, dealt.Snapshots));
        Assert.Equal(9L, dealt.Read("hand", "pub"));
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "accounts", "a", 0L, WorldDocumentWriteKind.Set, Text: "a"));
        fixture.Step();
        // The deal moved the observer's frame, so its document was replaced; only the tick's own snapshot followed it,
        // carrying the restricted row's header the replaced arena dropped.
        Assert.Equal(states + 1, dealt.States);
        Assert.Equal(snapshots + 2, dealt.Snapshots);
        Assert.Contains(dealt.Definition.Placements, placement => placement.Id == WorldPlacementDeal.ChildId(key: "a", template: "stores"));
        Assert.NotNull(dealt.State.Observation(0));
        var fresh = new SessionReplica();
        using var primed = Observe(fixture, fresh);
        Assert.Equal(Describe(fresh), Describe(dealt));
        // The peer was handed the deal's document and, in the same step and whatever its cadence, the tick's snapshot
        // carrying the header; the grant's step handed it no document.
        current = false;
        peer.DeliverDefinition(fixture.Server.Definition, fixture.Server.DocumentVersion, stream: default);
        using var wire = new ProjectionWire();
        await peer.StreamAsync(wire, TestContext.Current.CancellationToken);
        using var read = new MemoryStream(wire.ToArray());
        var records = new List<(byte Kind, byte[] Body)>();
        while (read.Position < read.Length) {
            var frame = await WorldFederationCodec.ReadResponseAsync(read, TestContext.Current.CancellationToken);
            Assert.True(frame.Ok);
            records.Add((frame.Kind, frame.Body.ToArray()));
        }
        Assert.Equal(2, records.Count(record => record.Kind == (byte)WorldFederationResponse.Definition));
        var completing = records[records.FindLastIndex(record => record.Kind == (byte)WorldFederationResponse.Definition) + 1];
        Assert.Equal((byte)WorldFederationResponse.Snapshot, completing.Kind);
        Assert.True(WorldFederationCodec.TryDecodeSnapshot(completing.Body.AsSpan(WorldFederationCodec.StreamStampBytes), out var completed, out var failure), failure.ToString());
        Assert.Contains(completed.DocumentCells.ToArray(), delta => (delta.Row == 0) && (delta.Cell == -1) && (delta.Observation is not null));
    }

    // Every value, motion and observation header a replica's state view reads, in row order.
    private static string Describe(SessionReplica replica) {
        var text = new System.Text.StringBuilder();
        var definition = replica.Definition;
        text.Append(Convert.ToHexString(WorldDefinitionSerialization.SerializeCompact(definition))).Append('\n');
        var rows = definition.State;
        for (var ordinal = 0; ordinal < rows.Count; ordinal++) {
            foreach (var cell in rows[ordinal].Cells ?? []) {
                foreach (var target in new[] { false, true }) {
                    Assert.True(replica.State.TryRead(ordinal, cell.Key.Value, target, 40, 40 * 1680, out var sample));
                    text.Append($"{rows[ordinal].Name}.{cell.Key}:{target}={sample}\n");
                }
            }
            var header = replica.State.Observation(ordinal);
            text.Append($"{rows[ordinal].Name}#{(header is null ? "-" : System.Text.Json.JsonSerializer.Serialize(header, WorldJsonContext.Default.For<WorldObservedRow>()))}\n");
        }
        return text.ToString();
    }

    [Fact]
    public void AValueCompositionHoldsWhatAWholeCompositionComposesAndItsDeltasRebuildItForTheRecipient() {
        var other = new WorldStateRow(Name: CellName.Parse("tally"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance,
            Cells: [new StateCell(CellName.Parse("a"), CellValue.Int(1))]);
        var phase = new WorldStateRow(Name: CellName.Parse("phase"), Kind: CellKind.Fixed,
            Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(0))]);
        using var fixture = Fixtures.FreshServer(Document(tier: WorldDisclosureTier.Presentation) with {
            StateRaw = new WorldStateSection(World: [Row(), other, phase]),
            TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock(Name: "day", State: "phase")]),
            RenderRaw = new WorldRenderDefaults(Atmosphere: new WorldRenderAtmosphere(Fog: new WorldRenderFog(
                Density: new BindableScalar(keys: new WorldKeyTrack<BindableScalar>(clock: "day", keys: [
                    new WorldKey<BindableScalar>(At: 0, Value: 0, Ease: WorldEase.Linear), new WorldKey<BindableScalar>(At: 0.5, Value: 0.1f, Ease: WorldEase.Linear)]))))),
        });
        var images = new WorldDisclosureImages();
        var view = View(fixture, images, WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        var hold = new WorldProjectionHold();
        var work = new WorldProjectionWork();
        using var attributed = WorldProjectionWork.Attribute(work);
        long Read(Puck.Abstractions.Counting.WorkKind kind) {
            Assert.True(work.TryRead(kind, out var value));
            return value;
        }
        void Deliver() {
            var delivery = feed.Compose(view, cursor);
            switch (delivery.Kind) {
                case WorldProjectionDeliveryKind.Document:
                    Assert.True(hold.TryHold(delivery.Payload, out _, out var reason), reason);
                    break;
                case WorldProjectionDeliveryKind.Delta:
                    Assert.True(hold.TryApply(delivery.Payload, out _, out _, out _, out var refusal), refusal);
                    break;
            }
            Assert.Null(feed.Verify(view));
            Assert.Equal(WorldProjection.SerializeCompact(feed.Held!), WorldProjection.SerializeCompact(hold.Projection!));
        }
        void Write(WorldMutation mutation) {
            fixture.Server.EnqueueMutation(mutation);
            fixture.Step();
            Deliver();
        }

        Deliver();
        var whole = Read(WorldProjectionWork.WholeCompositions);
        // A value, a membership write elsewhere (which moves the policy revision) and a cell joining the restricted row
        // are each composed from the moved rows alone.
        Write(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 9, WorldDocumentWriteKind.Set));
        Write(new WorldMutation.UpsertStateCell(Principal.Console, "tally", "b", 2, WorldDocumentWriteKind.Set));
        Write(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "extra", 5, WorldDocumentWriteKind.Set));
        Write(new WorldMutation.RemoveStateCell(Principal.Console, "hand", "extra"));
        // A state clock's correction travels as its anchor alone.
        Write(new WorldMutation.UpsertStateCell(Principal.Console, "phase", WorldStateRow.SlotKey.Value, 16384, WorldDocumentWriteKind.Set));
        Assert.NotNull(Assert.Single(hold.Projection!.Timeline!.Clocks!).Anchor);
        Assert.Equal(whole, Read(WorldProjectionWork.WholeCompositions));
        Assert.Equal(9L, Assert.Single(hold.Projection!.Observations!).Cells.Single(cell => cell.Key == "pub").Value);
        // A policy that withholds the recipient's cell, and one that stops the row crossing as an observation at all.
        var row = Row(value: 9);
        Write(new WorldMutation.UpsertStateRow(Principal.Console, row with {
            Cells = [row.Cells![0], row.Cells[1] with { Visibility = new StateVisibility(Readers: ["seat2"]) }],
        }));
        Write(new WorldMutation.UpsertStateRow(Principal.Console, row with { Visibility = null, CellVisibility = false, Cells = [row.Cells[0]] }));
        Assert.Null(hold.Projection!.Observations);
    }

    // A first document composed off the tick from that tick's image is the document a composition on the tick sends,
    // byte for byte, and the deltas after it rebuild what the authority holds, so the client cannot tell which it got.
    [Fact]
    public void AWholeComposedOffTheTickIsTheWholeComposedOnItAndItsDeltasFollow() {
        using var fixture = Fixtures.FreshServer(Document(tier: WorldDisclosureTier.Presentation));
        var onTick = new WorldProjectionFeed(Principal.Seat(1));
        var offTick = new WorldProjectionFeed(Principal.Seat(1));
        var onCursor = new WorldDeliveryCursor();
        var offCursor = new WorldDeliveryCursor();
        var onView = View(fixture, new WorldDisclosureImages(), WorldDisclosureTier.Presentation);
        var offView = View(fixture, new WorldDisclosureImages(), WorldDisclosureTier.Presentation);
        var hold = new WorldProjectionHold();

        var pending = offTick.TryBeginWhole(offView, offCursor);
        Assert.NotNull(pending);
        Assert.True(offTick.Pending);
        // The authority moves on while the pool thread composes: the pending document still describes its own tick.
        var expected = onTick.Compose(onView, onCursor);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 9, WorldDocumentWriteKind.Set));
        fixture.Step();
        Assert.True(SpinWait.SpinUntil(() => pending!.IsCompleted, TimeSpan.FromSeconds(10)));
        var adopted = offTick.Adopt(pending!);
        Assert.Equal(WorldProjectionDeliveryKind.Document, adopted.Kind);
        Assert.Equal(expected.Payload.ToArray(), adopted.Payload.ToArray());
        Assert.True(hold.TryHold(adopted.Payload, out _, out var reason), reason);
        Assert.Equal(WorldProjectionParts.None, hold.Audit());
        // What moved since the image's tick follows as a delta, and both feeds agree on it.
        var catchUp = offTick.Compose(offView, offCursor);
        var onCatchUp = onTick.Compose(onView, onCursor);
        Assert.Equal(WorldProjectionDeliveryKind.Delta, catchUp.Kind);
        Assert.Equal(onCatchUp.Payload.ToArray(), catchUp.Payload.ToArray());
        Assert.True(hold.TryApply(catchUp.Payload, out _, out _, out _, out var refusal), refusal);
        Assert.Equal(WorldProjectionParts.None, hold.Audit());
        Assert.Null(offTick.Verify(offView));
        Assert.Equal(WorldProjection.SerializeCompact(offTick.Held!), WorldProjection.SerializeCompact(hold.Projection!));
        Assert.Equal(9L, Assert.Single(hold.Projection!.Observations!).Cells.Single(cell => cell.Key == "pub").Value);
    }

    [Fact]
    public void ReclaimingAnObsoleteImageCannotTurnAHiddenOnlyInstallIntoAPresentationDelivery() {
        using var fixture = Fixtures.FreshServer(Document(tier: WorldDisclosureTier.Presentation));
        var images = new WorldDisclosureImages();
        var view = View(fixture, images, WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Equal(WorldProjectionDeliveryKind.Document, feed.Compose(view, cursor).Kind);
        var before = WorldProjection.SerializeCompact(feed.Held!);
        var row = Row();
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateRow(Principal.Console, row with {
            Cells = row.Cells!.Append(new StateCell(CellName.Parse("secret2"), CellValue.Int(19),
                Visibility: new StateVisibility(Readers: ["seat1"]))).ToArray()
        }));
        fixture.Step();
        // The image table is a cache whose entries go when it next brings itself current, so a table that has never
        // composed stands for one that reclaimed every obsolete image: none of the images the feed holds come back.
        var reclaimed = new WorldDisclosureImages();
        var fresh = View(fixture, reclaimed, WorldDisclosureTier.Presentation);
        Assert.NotSame(Assert.Single(feed.Held!.Observations!), fresh.Image(0).Observation);
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(fresh, cursor).Kind);
        Assert.Equal(1L, cursor.Sequence);
        Assert.Equal(before, WorldProjection.SerializeCompact(feed.Held!));
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 5, WorldDocumentWriteKind.Set));
        fixture.Step();
        Assert.Equal(WorldProjectionDeliveryKind.Delta, feed.Compose(fresh, cursor).Kind);
        Assert.Equal(2L, cursor.Sequence);
        Assert.Equal(5L, Assert.Single(Assert.Single(feed.Held!.Observations!).Cells).Value);
    }

    [Fact]
    public void AWholeCompositionAfterAHiddenOnlyInstallDeliversNothingTheRecipientIsNotShown() {
        // A hidden-only install whose cell brings a policy the store did not hold changes every audience's key, so the
        // next move the recipient's identity follows (a cell added to a public row its presentation does not carry) is
        // composed whole. That composition shows the recipient nothing new and is owed no delivery, as in a world where
        // the install never happened.
        var pile = new WorldStateRow(Name: CellName.Parse("pile"), Kind: CellKind.Int, Cells: [new StateCell(CellName.Parse("top"), CellValue.Int(0))]);
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument() with {
            Admission = [Admission(WorldDisclosureTier.Presentation)],
            StateRaw = new WorldStateSection(World: [Row(secret: false), pile]),
        });
        var images = new WorldDisclosureImages();
        var view = View(fixture, images, WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Equal(WorldProjectionDeliveryKind.Document, feed.Compose(view, cursor).Kind);
        var before = WorldProjection.SerializeCompact(feed.Held!);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateRow(Principal.Console, Row()));
        fixture.Step();
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "pile", "next", 1, WorldDocumentWriteKind.Add));
        fixture.Step();
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
        Assert.Equal(1L, cursor.Sequence);
        Assert.Equal(before, WorldProjection.SerializeCompact(feed.Held!));
    }

    /// <summary>A presentation stream holds only what its recipient was delivered: no keys of a row its presentation never
    /// carried. Restricting such a row is hidden throughout, so the next visible delivery after it is a plain delta in the
    /// same generation, whether or not the row held cells, as in a world where the install never happened.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestrictingARowAPresentationNeverCarriedCutsNothing(bool orderedZone) {
        var stash = new WorldStateRow(Name: CellName.Parse("stash"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance,
            Cells: [new StateCell(CellName.Parse("k"), CellValue.Int(1))]);
        var zone = new WorldStateRow(Name: CellName.Parse("zone"), Kind: CellKind.Bool,
            Domain: new StateDomain.KeysOf(stash.Name, Ordered: true), Visibility: new StateVisibility(Readers: ["seat1", "seat2"]));
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument() with {
            Admission = [Admission(WorldDisclosureTier.Presentation)],
            StateRaw = new WorldStateSection(World: orderedZone ? [Row(secret: false), stash, zone] : [Row(secret: false), stash]),
        });
        var view = View(fixture, new WorldDisclosureImages(), WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Equal(WorldProjectionDeliveryKind.Document, feed.Compose(view, cursor).Kind);
        // The recipient (seat2) is not among the restricted row's readers.
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateRow(Principal.Console, stash with { Visibility = new StateVisibility(Readers: ["seat1"]) }));
        fixture.Step();
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "hand", "pub", 9, WorldDocumentWriteKind.Set));
        fixture.Step();
        Assert.Equal(WorldProjectionDeliveryKind.Delta, feed.Compose(view, cursor).Kind);
        Assert.False(cursor.CutOwed);
        Assert.Equal(0L, cursor.Generation);
        Assert.Equal(2L, cursor.Sequence);
    }

    private static WorldStateRow Clock(string name, string? by = null, StateVisibility? visibility = null) => new(
        Name: CellName.Parse(name), Kind: CellKind.Fixed, Visibility: visibility,
        Advance: new StateAdvance(PerSecondNumerator: 1L, PerSecondDenominator: 1L, By: by),
        Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(0))]);
    private static WorldDefinition KeyedOn(WorldStateRow[] rows, string row) => Fixtures.BuildDocument() with {
        Admission = [Admission(WorldDisclosureTier.Replica)],
        StateRaw = new WorldStateSection(World: rows),
        TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock(Name: "day", State: row)]),
        RenderRaw = new WorldRenderDefaults(Atmosphere: new WorldRenderAtmosphere(Fog: new WorldRenderFog(
            Density: new BindableScalar(keys: new WorldKeyTrack<BindableScalar>(clock: "day", keys: [
                new WorldKey<BindableScalar>(At: 0, Value: 0, Ease: WorldEase.Linear), new WorldKey<BindableScalar>(At: 0.5, Value: 0.1f, Ease: WorldEase.Linear)]))))),
    };

    /// <summary>A nested row's value, and the base it settles to whenever its parent's line moves, are readings of its
    /// parent: a recipient its parent withholds from reads the nested row as withheld everywhere, in its replica cells,
    /// its scene's sharing and a clock keyed on it, while a reader of the whole chain reads all of it.</summary>
    [Fact]
    public void ARowNestedOnAWithheldParentIsWithheldWithIt() {
        // seat1 reads the parent; the recipient, seat2, does not.
        var document = KeyedOn([Clock("secretRate", visibility: new StateVisibility(Readers: ["seat1"])), Clock("publicPhase", by: "secretRate")], "publicPhase");
        using var fixture = Fixtures.FreshServer(document);
        Assert.Contains("secretRate", WorldSceneInputs.Rows(fixture.Server.Definition));
        WorldRecipientView ViewOf(Principal principal, WorldDisclosureTier tier) => new(() => fixture.Server.Definition, () => fixture.Server.Arena,
            principal, tier, () => true, new WorldDisclosureImages(), fixture.Server.AuthorityIdentity, () => fixture.Server.DeliveryTime);

        var withheld = ViewOf(Principal.Seat(1), WorldDisclosureTier.Replica);
        Assert.False(withheld.ReadsWhole("publicPhase"));
        Assert.False(withheld.Discloses("publicPhase", null));
        Assert.True(Assert.IsType<WorldWithheldRow>(withheld.Withheld("publicPhase")).WholeRow);
        Assert.Empty(withheld.Definition.State.Single(row => row.Name.Value == "publicPhase").Cells ?? []);
        Assert.False(withheld.ReadsSceneInputsWhole);
        Assert.Throws<WorldDisclosureException>(() => ViewOf(Principal.Seat(1), WorldDisclosureTier.Presentation).Project());

        var reader = ViewOf(Principal.Seat(0), WorldDisclosureTier.Replica);
        Assert.True(reader.ReadsWhole("publicPhase"));
        Assert.True(reader.ReadsSceneInputsWhole);
        Assert.NotNull(ViewOf(Principal.Seat(0), WorldDisclosureTier.Presentation).Project()!.Timeline);
    }

    /// <summary>A feed composing from the authority's document, with no cursor, numbers and seals what it delivers as a
    /// cursor's feed does: a revision that moved over unchanged content sends nothing, and an anchor step carries the seal
    /// of what its recipient holds once it applies.</summary>
    [Fact]
    public void AFeedWithoutACursorSendsNoProvenanceAloneAndSealsItsSteps() {
        using var fixture = Fixtures.FreshServer(KeyedOn([Clock("phase")], "phase"));
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var hold = new WorldProjectionHold();
        var whole = feed.Compose(fixture.Server.Definition, "boot", 1, fixture.Server.Arena, fixture.Server.DeliveryTime);
        Assert.Equal(WorldProjectionDeliveryKind.Document, whole.Kind);
        Assert.True(hold.TryHold(whole.Payload, out _, out var reason), reason);
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(fixture.Server.Definition, "boot", 2, fixture.Server.Arena, fixture.Server.DeliveryTime).Kind);
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "phase", WorldStateRow.SlotKey.Value, 16384, WorldDocumentWriteKind.Set));
        fixture.Step();
        var time = fixture.Server.DeliveryTime;
        var step = feed.Step(fixture.Server.Definition, time.Tick, time.EngineTick, fixture.Server.Arena);
        Assert.Equal(WorldProjectionDeliveryKind.Delta, step.Kind);
        Assert.True(hold.TryApply(step.Payload, out _, out _, out _, out var refusal), refusal);
        Assert.Equal(WorldProjectionParts.None, hold.Audit());
        Assert.Equal(WorldProjection.SerializeCompact(feed.Held!), WorldProjection.SerializeCompact(hold.Projection!));
    }

    /// <summary>A row that crosses a projection by its own policy crosses with the rows its advance nests on, so its
    /// reader evaluates it as the authority does, even when the only other reader of its parent is a state clock.</summary>
    [Fact]
    public void ARestrictedNestedRowCrossesWithItsParent() {
        var document = KeyedOn([Clock("dayBase"), Clock("secretTimer", by: "dayBase", visibility: new StateVisibility(Readers: ["seat2"]))], "dayBase");
        using var fixture = Fixtures.FreshServer(document);
        var view = View(fixture, new WorldDisclosureImages(), WorldDisclosureTier.Presentation);
        var observed = view.Project()!.Observations!.Select(row => row.Name).ToArray();
        Assert.Contains("secretTimer", observed);
        Assert.Contains("dayBase", observed);
    }

    [Fact]
    public void InstallingOrRemovingAHiddenNestedRowDoesNotDeliverItsPublicParent() {
        using var fixture = Fixtures.FreshServer(KeyedOn([Clock("dayBase")], "dayBase"));
        var view = View(fixture, new WorldDisclosureImages(), WorldDisclosureTier.Presentation);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Null(feed.Compose(view, cursor).Projection!.Observations);

        void Apply(WorldMutation mutation) {
            fixture.Server.EnqueueMutation(mutation);
            Assert.True(fixture.Server.DrainAdministrative());
        }
        Apply(new WorldMutation.UpsertStateRow(Principal.Console,
            Clock("secretTimer", by: "dayBase", visibility: new StateVisibility(Readers: ["seat1"]))));
        Assert.Contains(fixture.Server.Definition.AuthoredState, row => row.Name.Value == "secretTimer");
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
        Apply(new WorldMutation.RemoveStateRow(Principal.Console, "secretTimer"));
        Assert.DoesNotContain(fixture.Server.Definition.AuthoredState, row => row.Name.Value == "secretTimer");
        Assert.Equal(WorldProjectionDeliveryKind.None, feed.Compose(view, cursor).Kind);
        Assert.Equal(1L, cursor.Sequence);
    }

    [Fact]
    public void UndoAndRedoACellBatchUsingAnAncestorClocksLiveReaderList() {
        var actor = Principal.Seat(0);
        var readers = new WorldStateRow(Name: CellName.Parse("readers"), Kind: CellKind.Text, Domain: StateDomain.Keys.Instance,
            Cells: [new StateCell(CellName.Parse("reader"), CellValue.Text(actor.Describe()))]);
        var marker = new WorldStateRow(Name: CellName.Parse("marker"), Kind: CellKind.Int,
            Cells: [new StateCell(StateRow.SlotKey, CellValue.Int(0))]);
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument().WithWorldState([
            readers, Clock("parent", visibility: new StateVisibility(ReadersFrom: "readers")),
            Clock("middle", by: "parent"), Clock("child", by: "middle"), marker]));
        foreach (var row in new[] { "marker", "child" }) {
            Assert.True(fixture.Server.GrantTable.TryGrant(new WorldGrant(actor, WorldCapability.Edit, GrantSubject.State(row), false),
                Principal.Console, out var reason), reason);
        }
        var batch = new WorldMutation.Batch(actor, [
            new WorldMutation.UpsertStateCell(actor, "marker", StateRow.SlotKey.Value, 9, WorldDocumentWriteKind.Set),
            new WorldMutation.UpsertStateCell(actor, "child", StateRow.SlotKey.Value, 16384, WorldDocumentWriteKind.Set)]);
        var results = new List<WorldSubmissionResult>();
        fixture.Server.Submit(new SubmissionEnvelope(ConnectionId: SubmissionEnvelope.LocalConnectionId,
            SessionGeneration: 0, Sequence: 1, CorrelationId: 1, Principal: actor, OperationId: Guid.NewGuid(),
            Payload: new WorldSubmissionPayload.Mutation(batch)), results.Add);
        fixture.Step();
        var outcome = Assert.IsType<WorldSubmissionResult.Mutation>(Assert.Single(results)).Outcome;
        var state = fixture.Server.ExportDefinition().State;
        Assert.True(state.Single(row => row.Name.Value == "marker").Cells![0].Value.AsInt == 9, $"{outcome.Code} {outcome.Detail}");
        Assert.Equal(16384L, state.Single(row => row.Name.Value == "child").Cells![0].Value.AsFixed);
        var edits = new List<string>();
        fixture.Server.EchoTap = echo => edits.Add(echo.Message);
        fixture.Server.EnqueueUndo(count: 1, principal: actor);
        Assert.True(fixture.Server.DrainAdministrative(), string.Join(Environment.NewLine, edits));
        Assert.Equal(0L, fixture.Server.ExportDefinition().State.Single(row => row.Name.Value == "marker").Cells![0].Value.AsInt);
        fixture.Server.EnqueueUndo(count: 1, principal: actor, redo: true);
        Assert.True(fixture.Server.DrainAdministrative(), string.Join(Environment.NewLine, edits));
        Assert.Equal(9L, fixture.Server.ExportDefinition().State.Single(row => row.Name.Value == "marker").Cells![0].Value.AsInt);
    }

    [Fact]
    public void LosingAnEmptyAncestorClockCutsAPreviouslyShownPlacementResponse() {
        var parent = Clock("parent", visibility: new StateVisibility(Readers: ["seat2"])) with { Cells = [] };
        var child = Clock("child", by: "parent") with { Cells = [new StateCell(StateRow.SlotKey, CellValue.Fixed(65536))] };
        var beacon = new WorldPlacement(Id: "beacon", PrototypeId: "off", Position: new DocumentVector3(0, 0, 0), YawDegrees: 0, Scale: 1,
            Respond: [new WorldPlacementResponse(new WorldPlacementResponseCondition.StateCondition(
                State: "child", Comparison: ExpressionOp.GreaterOrEqual, Value: 1), "on")],
            Holding: WorldResponseHolding.Single(0));
        var definition = Fixtures.BuildDocument().WithWorldState([parent, child]) with {
            CreationsRaw = [CreationFixtures.UnitSphere(id: "off"), CreationFixtures.UnitSphere(id: "on")],
            PlacementRowsRaw = [beacon],
        };
        StateArena ArenaOf(WorldDefinition source) => new(catalog: source.StateCatalog, section: source.StateRaw, time: ArenaTime.Origin);
        var arena = ArenaOf(definition);
        var view = new WorldRecipientView(() => definition, () => arena, Principal.Seat(1), WorldDisclosureTier.Presentation,
            () => true, new WorldDisclosureImages(), "boot", () => ArenaTime.Origin);
        var feed = new WorldProjectionFeed(Principal.Seat(1));
        var cursor = new WorldDeliveryCursor();
        Assert.Equal("on", feed.Compose(view, cursor).Projection!.Placements!.Single().ShownPrototypeId);
        definition = definition.WithWorldState([parent with { Visibility = new StateVisibility(Readers: ["seat1"]) }, child]);
        arena = ArenaOf(definition);
        Assert.Equal("off", feed.Compose(view, cursor).Projection!.Placements!.Single().ShownPrototypeId);
        Assert.True(cursor.TakeCut());
        Assert.Equal(1L, cursor.Generation);
    }
}
