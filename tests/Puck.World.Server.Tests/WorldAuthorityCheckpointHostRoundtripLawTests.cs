using Puck.Commands;
using Puck.Testing;
using Xunit;
using Puck.World.Protocol;

namespace Puck.World.Server.Tests;

/// <summary>
/// <c>host-roundtrip-identity</c> (brief O-ORLEANS-V3 §3.5): ONE <see cref="WorldInstanceHost"/>, TWO rows, an
/// in-process <c>world.transfer</c> — exercising escrow, applied-id tables, and the peer-call seam the
/// single-authority <see cref="WorldAuthorityCheckpointLawTests.Activation_roundtrip_identity"/> never reaches. Two
/// scenarios: (i) below, a COMMITTED transfer; (ii)
/// <see cref="Host_roundtrip_identity_in_doubt_transfer"/>, an IN-DOUBT one, reachable in-process only through the
/// faulting <see cref="Puck.World.Server.IWorldPeerCall"/> decorator <see cref="FaultingPeerCall"/> — exercising the
/// forwarding, applied-id, and peer-handle tables (i) never reaches. Both: checkpoint both rows at the relevant
/// boundary, restore both into a FRESH host from the encoded blobs (through <see cref="WorldAuthorityCheckpointCodec"/>),
/// then run both the restored and the uninterrupted host 5000 more ticks with identical (empty) input. PASS =
/// per-row pose-hash agreement every tick AND byte-identical second checkpoints. Scenario and setup:
/// <see cref="HostRoundtripFixture"/>; discriminating controls:
/// <see cref="WorldAuthorityCheckpointHostRoundtripControlTests"/>.
/// </summary>
/// <remarks>
/// The moved seat is a LOCAL one (never a peer-range body), and row-a keeps a second occupant so it is never emptied
/// by the crossing: landing a transfer into the PEER range marks the entry <c>RemoteHuman</c> regardless of its
/// intent source (<c>WorldServer.TryAdmitVerifiedParticipant</c>'s reserved-slot arm always calls
/// <c>WorldPopulation.TryAdmitRemotePeerAt</c>), and <c>WorldPopulation.Restore</c> correctly parks a captured
/// non-parked <c>RemoteHuman</c> entry with a grace deadline — genuinely correct restart semantics (the socket
/// that fed it is gone), but a deliberate DIVERGENCE from an uninterrupted comparison object once that grace
/// expires, since nothing here ever disconnects the uninterrupted side. Combining that with a multi-thousand-tick
/// identical-trajectory comparison needs either a shorter tail than the compiled grace or a synchronized disconnect
/// on both sides — not built here; the remote-human control proves parking-on-restore on its own, and
/// <see cref="WorldInstanceHostTwoRowTransferLawTests"/> proves <c>ForwardedBodies</c> capture (the one section this
/// scenario therefore does not reach) without a round-trip. And an emptied, non-retained source row auto-reaps
/// (<c>CompleteCommittedTransfer</c>'s own <c>ReapIfEmpty(transfer.SourceInstance)</c>), after which
/// <c>StepInstances</c> silently stops advancing it — comparing its further trajectory would then be meaningless
/// rather than a genuine round-trip proof, which is the second reason row-a keeps an occupant.
/// </remarks>
public sealed class WorldAuthorityCheckpointHostRoundtripLawTests {
    // Sorts the grant capture's per-row dictionary-derived lists by row key, so a revoke-then-re-grant of the same
    // row (the restore-release/reconnect-re-mint pair) compares equal to a table that never moved. The Grantees
    // list and its per-capability sets are left untouched — their order survives a same-row release/re-mint.
    private static WorldAuthorityCheckpoint NormalizeGrantRowOrder(WorldAuthorityCheckpoint checkpoint) {
        static string KeyOf(Grantee grantee, WorldCapability capability, GrantSubject subject) =>
            $"{grantee.Describe()}|{capability}|{subject.Describe()}";

        var grants = checkpoint.Grants;

        return (checkpoint with {
            Grants = (grants with {
                Budgets = [.. grants.Budgets.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                EventBudgets = [.. grants.EventBudgets.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                HoldCeilings = [.. grants.HoldCeilings.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                ChannelReach = [.. grants.ChannelReach.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                KindMasks = [.. grants.KindMasks.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                WriteMasks = [.. grants.WriteMasks.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Grantee,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
                Exclusive = [.. grants.Exclusive.OrderBy(
                keySelector: static row => KeyOf(
                    capability: row.Capability,
                    grantee: row.Holder,
                    subject: row.Subject
                ),
                comparer: StringComparer.Ordinal
            )],
            }),
        });
    }

    [Fact]
    public void Host_roundtrip_identity_committed_transfer() {
        var (host, rowA, rowB, machineId, stateRoot) = HostRoundtripFixture.BuildCommittedScenario();
        using var disposeHost = host;
        using var disposeStateRoot = stateRoot;
        using var disposeA = rowA;
        using var disposeB = rowB;

        var (checkpointA, checkpointB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );
        var decodedA = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointA);
        var decodedB = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointB);

        var (restoredHost, restoredA, restoredB, restoredStateRoot) = HostRoundtripFixture.RestoreBoth(
            checkpointA: decodedA,
            checkpointB: decodedB,
            machineId: machineId
        );
        using var disposeRestoredHost = restoredHost;
        using var disposeRestoredStateRoot = restoredStateRoot;
        using var disposeRestoredA = restoredA;
        using var disposeRestoredB = restoredB;

        HostRoundtripFixture.RunIdenticalTail(
            restoredA: restoredA,
            restoredB: restoredB,
            restoredHost: restoredHost,
            ticks: 5000,
            uninterruptedA: rowA,
            uninterruptedB: rowB,
            uninterruptedHost: host
        );

        var (finalUninterruptedA, finalUninterruptedB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );
        var (finalRestoredA, finalRestoredB) = HostRoundtripFixture.CaptureBoth(
            host: restoredHost,
            rowA: restoredA,
            rowB: restoredB
        );

        Assert.True(
            condition: DeepEqual.Compare(
                a: finalUninterruptedA,
                b: finalRestoredA
            ),
            userMessage: DeepEqual.LastMismatchPath
        );
        Assert.True(
            condition: DeepEqual.Compare(
                a: finalUninterruptedB,
                b: finalRestoredB
            ),
            userMessage: DeepEqual.LastMismatchPath
        );
    }
    /// <summary>Scenario (ii): checkpoint both rows with a crossing reserved at the destination but IN DOUBT at the
    /// source (<see cref="HostRoundtripFixture.BuildInDoubtScenario"/>), restore both into a fresh host, and run the
    /// same identical tail. The FIRST <see cref="WorldInstanceHost.DrainPendingTransfers"/> call on either side
    /// resolves the standing reservation — the uninterrupted host's own faulting decorator only faults ONCE, so its
    /// retry lands for real, and the restored host's re-materialized entry (no fault decorator at all) lands on its
    /// own first retry — so both sides commit on the SAME tail tick and the hash trajectories never diverge.</summary>
    [Fact]
    public void Host_roundtrip_identity_in_doubt_transfer() {
        var (host, rowA, rowB, machineId, _, stateRoot) = HostRoundtripFixture.BuildInDoubtScenario();
        using var disposeHost = host;
        using var disposeStateRoot = stateRoot;
        using var disposeA = rowA;
        using var disposeB = rowB;

        var (checkpointA, checkpointB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );

        Assert.Single(collection: checkpointA.HostRow.InDoubtTransfers);

        var decodedA = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointA);
        var decodedB = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointB);

        var (restoredHost, restoredA, restoredB, restoredStateRoot) = HostRoundtripFixture.RestoreBoth(
            checkpointA: decodedA,
            checkpointB: decodedB,
            machineId: machineId
        );
        using var disposeRestoredHost = restoredHost;
        using var disposeRestoredStateRoot = restoredStateRoot;
        using var disposeRestoredA = restoredA;
        using var disposeRestoredB = restoredB;

        HostRoundtripFixture.RunIdenticalTail(
            restoredA: restoredA,
            restoredB: restoredB,
            restoredHost: restoredHost,
            ticks: 5000,
            uninterruptedA: rowA,
            uninterruptedB: rowB,
            uninterruptedHost: host
        );

        Assert.True(condition: rowB.Server.Population.IsActive(index: 0));
        Assert.True(condition: restoredB.Server.Population.IsActive(index: 0));

        var (finalUninterruptedA, finalUninterruptedB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );
        var (finalRestoredA, finalRestoredB) = HostRoundtripFixture.CaptureBoth(
            host: restoredHost,
            rowA: restoredA,
            rowB: restoredB
        );

        Assert.True(
            condition: DeepEqual.Compare(
                a: finalUninterruptedA,
                b: finalRestoredA
            ),
            userMessage: DeepEqual.LastMismatchPath
        );
        Assert.True(
            condition: DeepEqual.Compare(
                a: finalUninterruptedB,
                b: finalRestoredB
            ),
            userMessage: DeepEqual.LastMismatchPath
        );
    }
    /// <summary>Scenario (i)'s own trade-off, resolved: a PEER-range crossing (never reached by the local-seat
    /// scenario above) restores its destination entry PARKED (<c>WorldPopulation.Restore</c>'s own rule for a
    /// captured non-parked <c>RemoteHuman</c> row), which would diverge a multi-thousand-tick pose comparison
    /// against an uninterrupted object nothing ever disconnects — UNLESS the restored side resumes immediately,
    /// matching a genuine reconnect that follows right behind a restart. <see cref="WorldPopulation.ResumeParkedPeer"/>
    /// makes that the third option beside a synchronized disconnect or a tail shorter than the
    /// compiled grace: resume before comparing, so the pose divergence a NEVER-reconnecting peer would introduce
    /// never enters the tail at all — proven over the full 5000 ticks below.
    /// <para><b>The byte-identical second-checkpoint half does NOT extend the same way</b>, and this is not a
    /// checkpoint-completeness gap: <c>ResumeParkedPeer</c> bumps <c>WorldPopulation</c>'s own revision counter
    /// exactly once, because a genuine reconnect IS one more population-state event than the uninterrupted object's
    /// timeline ever has — nothing disconnected it, so nothing ever resumes it. The captured Revision is honest on
    /// both sides; they legitimately differ by the one real event that occurred on only one of them. Asserted
    /// exactly (the delta is exactly 1, on row B only) rather than silently normalized away, so a second, unrelated
    /// divergence would still fail this law.</para></summary>
    [Fact]
    public void Host_roundtrip_identity_peer_range_transfer() {
        var (host, rowA, rowB, machineId, peerSlot, stateRoot) = HostRoundtripFixture.BuildPeerRangeCommittedScenario();
        using var disposeHost = host;
        using var disposeStateRoot = stateRoot;
        using var disposeA = rowA;
        using var disposeB = rowB;

        var (checkpointA, checkpointB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );
        var destinationEntry = checkpointB.Population.Entries.Single(predicate: e => (e.Index == peerSlot)).Admission;

        var destinationFacts = destinationEntry.Facts;

        Assert.True(condition: destinationFacts.RemoteHuman);
        Assert.False(condition: destinationEntry.Parked);

        var decodedA = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointA);
        var decodedB = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointB);

        var (restoredHost, restoredA, restoredB, restoredStateRoot) = HostRoundtripFixture.RestoreBoth(
            checkpointA: decodedA,
            checkpointB: decodedB,
            machineId: machineId
        );
        using var disposeRestoredHost = restoredHost;
        using var disposeRestoredStateRoot = restoredStateRoot;
        using var disposeRestoredA = restoredA;
        using var disposeRestoredB = restoredB;

        Assert.True(condition: restoredB.Server.Population.IsParked(index: peerSlot));

        // The restore released the parked generation's rows (a parked peer's authority never survives the
        // connection it belonged to), so model the genuine reconnect the way a traveller's own door does
        // (WorldGrants.TryResumeTransferredPeer): its credential names the body, which resumes in place, then the
        // entry's own admission templates are re-minted through the ordinary grant door. The arrival door admitted
        // it under the source authority with no subject, which names no one player, so an ordinary connection's
        // identity match never takes it.
        var restoredPeerHeld = restoredB.Server.Grants.Held(grantee: Principal.Peer(
            index: peerSlot,
            generation: destinationFacts.Generation
        ));

        Assert.Empty(collection: restoredPeerHeld);
        Assert.True(condition: destinationFacts.AuthorityTransferred);
        Assert.Empty(collection: destinationFacts.IdentitySubject);
        Assert.False(condition: restoredB.Server.Population.TryFindParkedPeer(
            identityDomain: destinationFacts.IdentityDomain,
            identitySubject: destinationFacts.IdentitySubject,
            admissionTrust: destinationFacts.Trust,
            index: out _
        ));
        var resumedEntry = restoredB.Server.Population.ResumeParkedPeer(index: peerSlot);

        Assert.False(condition: restoredB.Server.Population.IsParked(index: peerSlot));

        var remintedRows = 0;

        foreach (var template in destinationEntry.InstalledGrantTemplates) {
            restoredB.Server.Grant(
                actor: Principal.Console,
                grant: new WorldGrant(
                    Grantee: resumedEntry.Identity,
                    Capability: template.Capability,
                    Subject: template.SubjectFor(bodyIndex: peerSlot),
                    Exclusive: template.Exclusive,
                    Budget: template.Budget,
                    EventBudget: template.EventBudget,
                    KindMask: template.KindMask
                )
            );
            remintedRows++;
        }

        Assert.True(
            condition: (remintedRows > 0),
            userMessage: "the scenario's arrival verdict must carry at least one template, or the release/re-mint half of this law asserts nothing"
        );

        HostRoundtripFixture.RunIdenticalTail(
            restoredA: restoredA,
            restoredB: restoredB,
            restoredHost: restoredHost,
            ticks: 5000,
            uninterruptedA: rowA,
            uninterruptedB: rowB,
            uninterruptedHost: host
        );

        var (finalUninterruptedA, finalUninterruptedB) = HostRoundtripFixture.CaptureBoth(
            host: host,
            rowA: rowA,
            rowB: rowB
        );
        var (finalRestoredA, finalRestoredB) = HostRoundtripFixture.CaptureBoth(
            host: restoredHost,
            rowA: restoredA,
            rowB: restoredB
        );

        Assert.True(
            condition: DeepEqual.Compare(
                a: finalUninterruptedA,
                b: finalRestoredA
            ),
            userMessage: DeepEqual.LastMismatchPath
        );

        Assert.Equal(
            actual: finalRestoredB.Population.Revision,
            expected: (finalUninterruptedB.Population.Revision + 1)
        );
        // The grant table's delta is likewise exact: the restore released each of the parked generation's rows and
        // the modeled reconnect re-minted each, two revision moves per row, on row B alone. Asserted rather than
        // silently normalized, so an unrelated grant-table divergence still fails this law.
        Assert.Equal(
            actual: finalRestoredB.Grants.Revision,
            expected: (finalUninterruptedB.Grants.Revision + (2 * remintedRows))
        );
        // The release/re-mint pair moves the re-minted rows to the tail of the capture's dictionary-derived lists,
        // so those lists compare as sets (sorted by row key on both sides); everything else stays order-sensitive.
        var normalizedUninterruptedB = NormalizeGrantRowOrder(checkpoint: finalUninterruptedB);
        var normalizedRestoredB = NormalizeGrantRowOrder(checkpoint: finalRestoredB) with {
            Population = finalRestoredB.Population with { Revision = finalUninterruptedB.Population.Revision },
        };

        normalizedRestoredB = normalizedRestoredB with {
            Grants = (normalizedRestoredB.Grants with { Revision = normalizedUninterruptedB.Grants.Revision }),
        };

        Assert.True(
            condition: DeepEqual.Compare(
                a: normalizedUninterruptedB,
                b: normalizedRestoredB
            ),
            userMessage: DeepEqual.LastMismatchPath
        );
    }
    /// <summary>A checkpoint taken while a transferred peer stands parked restores it parked, with the admission facts,
    /// grace deadline and park bookkeeping it was captured with, and the traveller's own door resumes it on the restored
    /// authority: the body unparks at the same generation and its admission templates are minted again. The park and the
    /// resume both go through the colocated forwarded arm (<see cref="WorldLocalForwardedAuthority.SetPresence"/>), the
    /// door a traveller's source uses when it stops and starts attending.</summary>
    [Fact]
    public void A_parked_transferred_peer_restores_parked_and_resumes_through_its_own_door() {
        var (host, rowA, rowB, machineId, peerSlot, stateRoot) = HostRoundtripFixture.BuildPeerRangeCommittedScenario();
        using var disposeHost = host;
        using var disposeStateRoot = stateRoot;
        using var disposeA = rowA;
        using var disposeB = rowB;

        var (_, arrived) = HostRoundtripFixture.CaptureBoth(host: host, rowA: rowA, rowB: rowB);
        var alias = arrived.Escrow.MobilityAdmissions.Single();
        var mobility = new WorldMobilityIdentity(Incarnation: alias.Incarnation, Epoch: alias.Epoch, DepartedFrom: default);
        WorldLocalForwardedAuthority Arm(HostRow row) => new(server: row.Server, endpoint: "row-b", sourceAuthority: alias.SourceAuthority, mobility: in mobility);

        Assert.Equal(expected: PrincipalKind.Peer, actual: alias.Principal.Kind);
        Assert.Equal(expected: peerSlot, actual: alias.Principal.Index);
        using (var arm = Arm(row: rowB)) { arm.SetPresence(present: false); }
        HostRoundtripFixture.AdvanceSettledTicks(host: host, ticks: 2);
        Assert.True(condition: rowB.Server.Population.IsParked(index: peerSlot));

        var (checkpointA, checkpointB) = HostRoundtripFixture.CaptureBoth(host: host, rowA: rowA, rowB: rowB);
        var parked = checkpointB.Population.Entries.Single(predicate: e => (e.Index == peerSlot)).Admission;

        Assert.True(condition: parked.Parked);
        Assert.True(condition: parked.Facts.AuthorityTransferred);
        Assert.True(condition: parked.Facts.RemoteHuman);

        var (restoredHost, restoredA, restoredB, restoredStateRoot) = HostRoundtripFixture.RestoreBoth(
            checkpointA: HostRoundtripFixture.EncodeDecode(checkpoint: checkpointA),
            checkpointB: HostRoundtripFixture.EncodeDecode(checkpoint: checkpointB),
            machineId: machineId
        );
        using var disposeRestoredHost = restoredHost;
        using var disposeRestoredStateRoot = restoredStateRoot;
        using var disposeRestoredA = restoredA;
        using var disposeRestoredB = restoredB;

        var (_, restoredCheckpoint) = HostRoundtripFixture.CaptureBoth(host: restoredHost, rowA: restoredA, rowB: restoredB);
        var restored = restoredCheckpoint.Population.Entries.Single(predicate: e => (e.Index == peerSlot)).Admission;

        Assert.True(condition: restoredB.Server.Population.IsParked(index: peerSlot));
        Assert.True(condition: DeepEqual.Compare(a: parked, b: restored), userMessage: DeepEqual.LastMismatchPath);
        Assert.Empty(collection: restoredB.Server.Grants.Held(grantee: Principal.Peer(index: peerSlot, generation: parked.Facts.Generation)));

        using (var arm = Arm(row: restoredB)) { arm.SetPresence(present: true); }
        HostRoundtripFixture.AdvanceSettledTicks(host: restoredHost, ticks: 2);

        var resumed = restoredB.Server.Population.Admission(bodyIndex: peerSlot);

        Assert.False(condition: restoredB.Server.Population.IsParked(index: peerSlot));
        Assert.Equal(expected: parked.Facts.Generation, actual: resumed.Generation);
        Assert.True(condition: resumed.AuthorityTransferred);
        Assert.True(condition: resumed.RemoteHuman);
        Assert.NotEmpty(collection: restoredB.Server.Grants.Held(grantee: Principal.Peer(index: peerSlot, generation: resumed.Generation)));
    }
    /// <summary>A row stopped and started again under the same name carries its lifetime-qualified authority identity
    /// (<c>row-a~1</c>) through checkpoint capture and restore, so <see cref="WorldInstanceHost.RestoreRow"/> accepts
    /// the forwarding record it minted after the restart and a subsequent restart advances to <c>row-a~2</c>.</summary>
    [Fact]
    public void Host_roundtrip_restores_restarted_row_lifetime_authority_and_accepts_its_forwarding_record() {
        var machineId = Guid.NewGuid();
        using var stateRoot = new TemporaryDirectory(prefix: "puck-host-roundtrip-lifetime-tests-");
        using var boot = HostRow.Build(name: WorldInstanceHost.BootInstanceName);
        using var host = new WorldInstanceHost(
            applicationStopping: CancellationToken.None,
            admitsSpawn: true,
            machineHostFactory: Fixtures.MachineHostFactory,
            machineId: machineId,
            resolver: new WorldSessionResolver(),
            seats: WorldEmbodiedSeats.None,
            stateRoot: new WorldStateRoot(path: stateRoot.RootPath)
        );

        host.AdmitBoot(row: boot.Instance);

        var document = Fixtures.BuildDocument() with {
            PopulationRaw = Fixtures.BuildDocument().Population with {
                CapacityRaw = (WorldBodiesLimits.LocalSeatCount + 1),
                NetworkPlayers = 1,
            },
            Admission = [Fixtures.AnyAuthorityArrivals()],
        };
        var documentPath = stateRoot.WriteBytes(
            bytes: WorldDefinitionSerialization.Serialize(definition: document),
            name: "lifetime.world.json"
        );

        Assert.True(condition: host.TryStart(instance: out _, name: "row-a", path: documentPath, reason: out var startReason), userMessage: startReason);
        Assert.True(condition: host.TryRetire(name: "row-a", reason: out var stopReason), userMessage: stopReason);
        Assert.True(condition: host.TryStart(instance: out var restartedA, name: "row-a", path: documentPath, reason: out startReason), userMessage: startReason);
        Assert.True(condition: host.TryStart(instance: out var rowB, name: "row-b", path: documentPath, reason: out startReason), userMessage: startReason);
        Assert.Equal(expected: "row-a~1", actual: restartedA!.Server.AuthorityIdentity);

        const int PeerSlot = WorldBodiesLimits.LocalSeatCount;

        Assert.True(condition: restartedA.Server.ApplySession(request: new SessionRequest.Join(
            IdentityName: null,
            Principal: Principal.Seat(slot: 0),
            Slot: 0        )).Accepted);
        Assert.True(condition: restartedA.Server.ExecuteAuthorityOperation(operation: () => restartedA.Server.Population.TryAdmitRemotePeerAt(
            slot: PeerSlot,
            source: IntentSource.Live,
            grantTemplates: [],
            identityDomain: "example.test",
            identitySubject: "traveler-lifetime",
            admitted: out _,
            refusal: out _
        )));

        _ = host.EnqueueTransfer(
            actingPrincipal: Principal.Console,
            destination: WorldInstanceHost.TransferDestination.Existing(name: "row-b"),
            scope: WorldInstanceHost.TransferScope.Body,
            sourceInstance: "row-a",
            sourceSlot: PeerSlot
        );
        host.DrainPendingTransfers();

        Assert.Equal(
            expected: "row-a~1",
            actual: Assert.Single(collection: host.CaptureRow(row: restartedA).ForwardedBodies).SourceAuthority
        );
        Assert.True(
            condition: restartedA.Server.TryCaptureCheckpoint(
                checkpoint: out var checkpointA,
                hostRow: host.CaptureRow(row: restartedA),
                reason: out var reasonA
            ),
            userMessage: reasonA
        );
        Assert.True(
            condition: rowB!.Server.TryCaptureCheckpoint(
                checkpoint: out var checkpointB,
                hostRow: host.CaptureRow(row: rowB),
                reason: out var reasonB
            ),
            userMessage: reasonB
        );

        var decodedA = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointA!);
        var decodedB = HostRoundtripFixture.EncodeDecode(checkpoint: checkpointB!);
        var (restoredHost, restoredA, restoredB, restoredStateRoot) = HostRoundtripFixture.RestoreBoth(
            machineId: machineId,
            checkpointA: decodedA,
            checkpointB: decodedB,
            documentDirectory: stateRoot.RootPath
        );
        using var restoredHostScope = restoredHost;
        using var restoredAScope = restoredA;
        using var restoredBScope = restoredB;
        using var restoredStateRootScope = restoredStateRoot;

        Assert.Equal(expected: "row-a~1", actual: restoredA.Server.AuthorityIdentity);
        Assert.Equal(
            expected: "row-a~1",
            actual: Assert.Single(collection: restoredHost.CaptureRow(row: restoredA.Instance).ForwardedBodies).SourceAuthority
        );

        using var restoredBoot = HostRow.Build(name: WorldInstanceHost.BootInstanceName);

        restoredHost.AdmitBoot(row: restoredBoot.Instance);
        Assert.True(condition: restoredHost.TryRetire(name: "row-a", reason: out stopReason), userMessage: stopReason);
        Assert.True(condition: restoredHost.TryStart(instance: out var thirdA, name: "row-a", path: documentPath, reason: out startReason), userMessage: startReason);
        Assert.Equal(expected: "row-a~2", actual: thirdA!.Server.AuthorityIdentity);
    }
}
