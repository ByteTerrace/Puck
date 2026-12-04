using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Hosting;
using Puck.Maths;

using Xunit;

using Puck.World.Protocol;

using static Puck.World.Testing.AdmissionWireFixture;

namespace Puck.World.Server.Tests;

/// <summary>A running authority's admission changes by mutation, with no restart or reload, and the change reaches a
/// peer it already admitted: the law an operator relies on when a hosted authority admits a player live. It drives the
/// real wire door and the ordered mutation and undo paths; nothing a running World prints can show that the removed
/// row took the connected peer's grants in the same tick, or that undo gives them back.</summary>
public sealed class AdmissionLiveEditLawTests {
    [Fact]
    public async Task APinAddedLiveAdmitsRemovedRefusesAndUndoRestores() {
        var identity = GenerateIdentity(subject: "live-pin");

        try {
            var drive = GrantSubject.Body(index: PeerBodyIndex);
            var pin = (WorldAdmissionEntry.Pin(subject: identity.Subject, subjectPublicKeyInfo: identity.Spki) with {
                Grants = [new WorldAdmissionGrant(Capability: WorldCapability.Drive, Subject: drive, Budget: 100)],
            });
            var document = (BuildAdmissionDocument(entry: pin) with { Admission = null });

            using var fixture = Fixtures.FreshServer(definition: document);
            using var host = StartHost(clock: out _, server: fixture.Server);
            var server = fixture.Server;

            fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertAdmission(Principal: Principal.Console, Entry: pin));
            fixture.Step();
            Assert.Equal(expected: identity.Domain, actual: Assert.Single(collection: server.AdmissionPolicy ?? []).Domain);

            var admitted = await AdmitAsync(fixture: fixture, host: host, identity: identity);

            using (admitted.Client) {
                var peer = Principal.Peer(index: admitted.PeerIndex, generation: admitted.Generation);
                var trust = server.Population.Admission(bodyIndex: admitted.PeerIndex).Trust;

                bool Trusted() => WorldAdmissionDoor.TryMatchEntry(entries: server.AdmissionPolicy, domain: identity.Domain, subject: identity.Subject,
                    trustIdentity: trust, verdict: out _);
                bool Drives() => server.Grants.Allows(capability: WorldCapability.Drive, principal: peer, subject: drive).IsAllowed;

                Assert.True(condition: (Trusted() && Drives()), userMessage: "the pin added live was expected to admit the peer and mint its Drive row");

                server.EnqueueMutation(mutation: new WorldMutation.RemoveAdmission(Principal: Principal.Console, Domain: identity.Domain, Subject: identity.Subject));
                fixture.Step();
                Assert.False(condition: Trusted(), userMessage: "the removed pin was expected to admit nothing");
                Assert.False(condition: Drives(), userMessage: "the removed pin was expected to take the connected peer's Drive row in the tick it applied");

                server.EnqueueUndo(count: 1, principal: Principal.Console);
                fixture.Step();
                Assert.True(condition: (Trusted() && Drives()), userMessage: "undo was expected to restore the pin and re-mint the still-connected peer's Drive row");
            }
        } finally {
            identity.Key.Dispose();
        }
    }

    [Fact]
    public void ConnectionsAndSessionsEndedBeforeTheirAdmissionAppliedLeaveNoRows() {
        // A tick held for its prepared hand-off queues every lifecycle event a connection or a screen dispatches, so a
        // connection or session that ends before the queue drains has its end queued behind its admission. The queue
        // drains them in that order, which is what these applies replay: the end must take what the admission mints.
        const int Count = 3;
        var document = Fixtures.BuildDocument();

        using var fixture = Fixtures.FreshServer(definition: (document with {
            PopulationRaw = (document.Population with { CapacityRaw = (WorldBodiesLimits.LocalSeatCount + Count), NetworkPlayers = Count }),
        }));
        var ended = new List<Principal>();

        for (var index = 0; (index < Count); index++) {
            var body = (WorldBodiesLimits.LocalSeatCount + index);
            var peer = new WorldPeerEventEntry(BodyIndex: body, Source: IntentSource.Live, Admission: (WorldAdmissionFacts.Empty with {
                Generation = 1, IdentityDomain = "dropped", IdentitySubject = $"peer-{index}", RemoteHuman = true,
            }));
            var session = Principal.Session(epoch: 1, ordinal: index);

            fixture.Server.ApplyServerEvent(serverEvent: new WorldServerEvent.PeerAdmitted(Entries: [peer], MintedGrants: [
                new WorldGrant(Grantee: peer.Identity, Capability: WorldCapability.Drive, Subject: GrantSubject.Body(index: body), Exclusive: false, Budget: 100),
            ]));
            fixture.Server.ApplyServerEvent(serverEvent: new WorldServerEvent.SessionAdmitted(Session: session, Templates: [], MintedGrants: [
                new WorldGrant(Grantee: session, Capability: WorldCapability.Mutate, Subject: GrantSubject.Placement(id: SlotRow), Exclusive: false, Budget: 16,
                    KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.Placements)),
            ]));
            Assert.NotEmpty(collection: fixture.Server.GrantRows(principal: peer.Identity));
            Assert.NotEmpty(collection: fixture.Server.GrantRows(principal: session));

            fixture.Server.ApplyServerEvent(serverEvent: new WorldServerEvent.PeerDisconnected(Entries: [peer]));
            fixture.Server.ApplyServerEvent(serverEvent: new WorldServerEvent.SessionEnded(Session: session));
            ended.Add(item: peer.Identity);
            ended.Add(item: session);
        }

        foreach (var principal in ended) {
            Assert.Empty(collection: fixture.Server.GrantRows(principal: principal));
        }
    }

    [Fact]
    public void TransferRollbacksDuringAHeldTickLeaveNoRowsAndFreeTheirSlots() {
        // A tick held between its prepare and its execute queues every lifecycle event dispatched on its preparing
        // thread. Each traveler lands (its body activates and an admission carrying a row for it waits in the queue) and is rolled back (its body leaves) before the queue drains. The admission must find its generation
        // gone and mint nothing, and the index must take the next arrival.
        const int Count = 3;
        var document = Fixtures.PeerPopulationDocument(networkPlayers: Count);

        using var fixture = Fixtures.FreshServer(definition: (document with {
            PopulationRaw = (document.Population with { CapacityRaw = (document.Population.LocalSeats + Count) }),
        }));
        var server = fixture.Server;
        var population = server.Population;
        var occupant = new WorldTransferredOccupant(TravelTurn: FixedQ4816.Zero, Placed: false);
        var context = new FixedStepContext(0, Fixtures.StepTicks, Fixtures.StepTicks);
        var rolledBack = new List<Principal>();
        var prepared = WorldServerStepShell.Prepare(server, null, in context, WaitDeadline.In(TimeSpan.FromSeconds(10)));

        for (var index = 0; (index < Count); index++) {
            var slot = (document.Population.LocalSeats + index);

            Assert.True(condition: population.TryAdmitTransferredEntityAt(admitted: out var landed, occupant: occupant, refusal: out var refusal, slot: slot, source: IntentSource.Idle),
                userMessage: refusal);
            server.DispatchServerEvent(ordered: false, input: false, serverEvent: new WorldServerEvent.PeerAdmitted(Entries: [landed], MintedGrants: [
                new WorldGrant(Grantee: landed.Identity, Capability: WorldCapability.Control, Subject: GrantSubject.All, Exclusive: false),
            ]));
            Assert.Empty(collection: server.GrantRows(principal: landed.Identity));
            Assert.True(condition: population.TryDetachSeatForTransfer(profile: out _, slot: slot));
            rolledBack.Add(item: landed.Identity);
        }

        Assert.True(condition: WorldServerStepShell.Execute(in prepared).Completed);
        fixture.Step();

        foreach (var principal in rolledBack) {
            Assert.Empty(collection: server.GrantRows(principal: principal));
            Assert.False(condition: population.IsActive(index: principal.Index), userMessage: $"{principal.Describe()}'s admission was expected to leave its body where the rollback left it");
            Assert.True(condition: population.TryAdmitTransferredEntityAt(admitted: out var next, occupant: occupant, refusal: out var refusal, slot: principal.Index, source: IntentSource.Idle),
                userMessage: refusal);
            Assert.Equal(expected: (principal.Generation + 1), actual: next.Admission.Generation);
        }
    }

    /// <summary>The authority a session observes from, admitted by <see cref="Admitting"/>.</summary>
    private const string Viewer = "viewer/a";
    /// <summary>The placement row the admitting row lets a session mutate.</summary>
    private const string SlotRow = "slot-nw";

    // A federated row admitting sessions from one authority, minting Mutate over one placement row unless narrowed.
    private static WorldAdmissionEntry SessionRow(string domain, bool narrowed = false) => new(
        Domain: domain,
        Mode: WorldAdmissionTrustMode.FederatedAuthority,
        Grants: (narrowed ? [] : [new WorldAdmissionGrant(Capability: WorldCapability.Mutate, Subject: GrantSubject.Placement(id: SlotRow), Budget: 16,
            KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.Placements))]),
        Admits: WorldAdmissionArrival.Session
    );
    private static WorldAdmissionEntry Admitting => SessionRow(domain: Viewer);

    // A server whose admission holds the admitting row and another federated row, with one session admitted from Viewer.
    private static (WorldFixture Fixture, Principal Session) AdmittedSession() {
        var fixture = Fixtures.FreshServer(definition: (Fixtures.BuildGradientUpDocument(gradientUp: false) with {
            Admission = [Admitting, SessionRow(domain: "viewer/b")],
        }));

        Assert.True(condition: fixture.Server.TryAdmitSession(sourceAuthority: Viewer, session: out var session, tier: out _, refusal: out var refusal), userMessage: refusal);
        fixture.Step();
        return (fixture, session);
    }
    private static bool Mutates(WorldFixture fixture, Principal session) =>
        fixture.Server.Grants.Allows(capability: WorldCapability.Mutate, principal: session, subject: GrantSubject.Placement(id: SlotRow)).IsAllowed;

    [Fact]
    public void RemovingAnotherFederatedRowKeepsTheSessionAndNarrowingItsRowTakesOnlyWhatItNoLongerMints() {
        var (fixture, session) = AdmittedSession();

        using (fixture) {
            Assert.True(condition: (fixture.Server.GrantTable.IsLiveSession(principal: session) && Mutates(fixture: fixture, session: session)),
                userMessage: "the admitting row was expected to admit the session and mint its Mutate row");

            fixture.Server.EnqueueMutation(mutation: new WorldMutation.RemoveAdmission(Principal: Principal.Console, Domain: "viewer/b"));
            fixture.Step();
            Assert.True(condition: (fixture.Server.GrantTable.IsLiveSession(principal: session) && Mutates(fixture: fixture, session: session)),
                userMessage: "removing a row that did not admit the session was expected to leave it live with its rows");

            fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertAdmission(Principal: Principal.Console, Entry: SessionRow(domain: Viewer, narrowed: true)));
            fixture.Step();
            Assert.True(condition: fixture.Server.GrantTable.IsLiveSession(principal: session), userMessage: "narrowing the admitting row was expected to keep the session");
            Assert.False(condition: Mutates(fixture: fixture, session: session), userMessage: "the narrowed row no longer mints Mutate, so the session was expected to lose it");

            fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
            fixture.Step();
            Assert.True(condition: Mutates(fixture: fixture, session: session), userMessage: "undoing the narrowing was expected to mint the Mutate row again");
        }
    }

    [Fact]
    public void RemovingTheAdmittingRowEndsTheSession() {
        var (fixture, session) = AdmittedSession();

        using (fixture) {
            fixture.Server.EnqueueMutation(mutation: new WorldMutation.RemoveAdmission(Principal: Principal.Console, Domain: Viewer));
            fixture.Step();
            Assert.False(condition: fixture.Server.GrantTable.IsLiveSession(principal: session), userMessage: "removing the admitting row was expected to end the session");
            Assert.False(condition: Mutates(fixture: fixture, session: session), userMessage: "the ended session was expected to hold no rows");
        }
    }

    /// <summary>The grant reset stays honest over a world with inhabitants: a world booted with a placement's
    /// inhabitants and one admission, edited live by a pinned admission row and then loaded again from a source with a
    /// different admission, holds exactly the table a fresh boot of that source holds. Inhabitants mint nothing, so
    /// neither table holds a row for one. Running cannot show this: a live world prints rows, never another boot's.</summary>
    [Fact]
    public void ALoadAfterALiveAdmissionPinLeavesTheTableAFreshBootHolds() {
        var identity = GenerateIdentity(subject: "reset-pin");

        try {
            var before = InhabitedDocument(admission: SessionRow(domain: Viewer));
            var after = InhabitedDocument(admission: SessionRow(domain: "viewer/b"));

            using var reloaded = Fixtures.FreshServer(definition: before);
            reloaded.Step();
            AssertInhabitantsHoldNothing(fixture: reloaded);

            reloaded.Server.EnqueueMutation(mutation: new WorldMutation.UpsertAdmission(Principal: Principal.Console,
                Entry: WorldAdmissionEntry.Pin(subject: identity.Subject, subjectPublicKeyInfo: identity.Spki)));
            reloaded.Step();
            Assert.Equal(expected: 2, actual: (reloaded.Server.AdmissionPolicy ?? []).Count);

            reloaded.Server.EnqueueRebuild(
                request: new WorldRebuildRequest(
                    ContentHash: WorldDefinitionFileSource.ComputeContentHash(content: WorldDefinitionSerialization.Serialize(definition: after)),
                    Definition: after,
                    Force: true,
                    Kind: WorldRebuildKind.Load,
                    Origin: new WorldRebuildOrigin.File(Path: "inhabited.world.json")
                ),
                principal: Principal.Console
            );
            reloaded.Step();
            Assert.Equal(expected: "viewer/b", actual: Assert.Single(collection: reloaded.Server.AdmissionPolicy ?? []).Domain);
            AssertInhabitantsHoldNothing(fixture: reloaded);

            using var fresh = Fixtures.FreshServer(definition: after);
            fresh.Step();
            Assert.Equal(expected: TableOf(fixture: fresh), actual: TableOf(fixture: reloaded));
        } finally {
            identity.Key.Dispose();
        }
    }

    /// <summary>The placement whose inhabitants the reset law stands.</summary>
    private const string InhabitedPlacement = "crowd";

    // A world standing two inhabitants of one placement, admitting by `admission`.
    private static WorldDefinition InhabitedDocument(WorldAdmissionEntry admission) {
        var document = Fixtures.BuildDocument();

        return (document with {
            Admission = [admission],
            CreationsRaw = [CreationFixtures.UnitSphere(id: "crowd-npc")],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: InhabitedPlacement,
                    PrototypeId: "crowd-npc",
                    Position: new Puck.Assets.Documents.DocumentVector3(value: new System.Numerics.Vector3(x: 5f, y: 0f, z: 5f)),
                    YawDegrees: 0f,
                    Scale: 1f,
                    Inhabit: new WorldPlacementInhabit(
                        Kit: Fixtures.SeatKitName,
                        Look: null,
                        Source: IntentSource.Idle,
                        Count: new WorldPlacementInhabitCount(Literal: 2),
                        Distribution: new WorldDistribution(
                            Region: new WorldDistributionRegion.Disc(Radius: 2f, SampleCount: 2),
                            Fill: new WorldSequence(Name: WorldSequence.Additive, Offset: 0, Step: 0.618034f)
                        )
                    )
                ),
            ],
            PopulationRaw = (document.Population with { CapacityRaw = (document.Population.LocalSeats + 4) }),
        });
    }
    private static void AssertInhabitantsHoldNothing(WorldFixture fixture) {
        var population = fixture.Server.Population;
        var inhabitants = 0;

        for (var index = population.LocalSeatCount; (index < population.Capacity); index++) {
            if (!population.IsActive(index: index) || (population.InhabitantPlacementId(index: index) is null)) { continue; }
            inhabitants++;
            Assert.Empty(collection: fixture.Server.GrantRows(principal: population.PeerPrincipal(index: index)));
        }
        Assert.Equal(expected: 2, actual: inhabitants);
    }
    // Every row the grant table holds, with its exclusivity, budget and kind mask, in one order: what two boots compare by.
    private static string[] TableOf(WorldFixture fixture) {
        var table = fixture.Server.GrantTable.Capture();
        var rows = new List<string>();

        foreach (var grantee in table.Grantees) {
            foreach (var (capability, subjects) in new[] {
                (WorldCapability.Drive, grantee.Drive), (WorldCapability.Observe, grantee.Observe), (WorldCapability.Control, grantee.Control),
                (WorldCapability.Mutate, grantee.Mutate), (WorldCapability.Edit, grantee.Edit), (WorldCapability.Operate, grantee.Operate),
            }) {
                rows.AddRange(collection: subjects.Select(selector: subject => $"row {grantee.Grantee} {capability} {subject.Describe()}"));
            }
            rows.AddRange(collection: grantee.Applications.Select(selector: application => $"applies {grantee.Grantee} {application}"));
        }
        rows.AddRange(collection: table.Exclusive.Select(selector: static row => $"exclusive {row.Holder} {row.Capability} {row.Subject.Describe()}"));
        rows.AddRange(collection: table.Budgets.Select(selector: static row => $"budget {row.Grantee} {row.Capability} {row.Subject.Describe()} {row.Budget}"));
        rows.AddRange(collection: table.KindMasks.Select(selector: static row => $"kinds {row.Grantee} {row.Capability} {row.Subject.Describe()} {row.Bits}"));
        rows.AddRange(collection: table.SeededSections.Select(selector: static row => $"seeded {row.Grantee} {row.Capability} {row.Subject.Describe()}"));
        return [.. rows.Order(comparer: StringComparer.Ordinal)];
    }

    [Fact]
    public void AMutateGrantOverTheAdmissionSectionIsRefused() {
        using var fixture = Fixtures.FreshServer();

        var refused = !fixture.Server.GrantTable.TryGrant(
            actor: Principal.Console,
            grant: new WorldGrant(Grantee: Principal.Seat(slot: 1), Capability: WorldCapability.Mutate, Subject: GrantSubject.Section(section: WorldSection.Admission),
                Exclusive: false, Budget: 4, KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.Admission)),
            reason: out var reason
        );

        Assert.True(condition: refused, userMessage: "a Mutate grant over section:admission was expected to be refused at grant time");
        Assert.Contains(expectedSubstring: "operator-only", actualString: reason);
    }
}
