using Puck.Attestation;
using Puck.Commands;
using Puck.Testing;
using Puck.Networking;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class WorldTransferMemberChallengeLawTests {
    private const string Client = "source-transport";
    private const string Server = "destination-transport";

    private static WorldTransferMemberProof Sign(TestIdentity identity, ReadOnlySpan<byte> bound) {
        var codec = new CborAttestationCodec();
        var now = AdmissionWireFixture.ClaimInstant.ToUnixTimeSeconds();
        var claim = AttestationSigner.SignClaim(
            codec: codec, domain: identity.Domain, subject: identity.Subject,
            signerKey: identity.Key, signerAlgorithm: AttestationAlgorithms.EcdsaP256Sha256,
            purpose: WorldAdmissionDoor.Purpose, notBefore: now - 1, notAfter: now + 60,
            audience: WorldAdmissionDoor.Audience, sequence: null, claimBytes: bound.ToArray());
        return new(codec.EncodeAttestation(claim), []);
    }

    private sealed class ArrivalLog : IWorldCrossingLog {
        public byte[]? Encoded { get; private set; }
        public ValueTask<WorldCrossingAppend> Append(in WorldCrossingEntry entry) {
            if (entry.Record is WorldCrossingRecord.Arrival arrival) {
                Encoded = WorldAuthorityCheckpointCodec.EncodeCrossingArrival(arrival.Value);
            }
            return new(new WorldCrossingAppend(WorldCrossingDurability.Durable, string.Empty));
        }
    }

    private const string SourceAuthority = "upstream";

    private static WorldTransferCaller Source() => WorldTransferCaller.Authenticated(
        new VerifiedPeerIdentity(SourceAuthority, long.MaxValue), Client, Server,
        new VirtualClock(start: AdmissionWireFixture.ClaimInstant));

    private static WorldTransferReservationRequest Request(WorldServer server, ulong transferId, int humans = 4) => new(
        SourceAuthority: SourceAuthority, TransferId: transferId, SourceTick: 0,
        DeadlineSourceTick: 600, SourceRateHz: server.Configuration.SimulationRateHz,
        Border: string.Empty, BorderCapacity: null, PartyAllOrNothing: true, PeerAdmission: true,
        Members: [.. Enumerable.Range(0, humans).Select(i => {
            var address = new WorldEntityAddress(Authority: SourceAuthority, Index: i, Generation: 1);
            return new WorldTransferReservationMember(
                Principal: Principal.Seat(i), PreferredSlot: -1, Identity: null, Source: IntentSource.Live,
                BodyColor: default, MemberId: 10 + i,
                Mobility: new WorldMobilityIdentity(DepartedFrom: address, Epoch: 0, Incarnation: address));
        })]);

    private static async Task<WorldTransferReservationReply> Reserve(WorldServer server, ulong id, int count = 4) {
        var reserved = await server.ReserveTransferAsync(Request(server, id, count), caller: Source(),
            ct: TestContext.Current.CancellationToken);
        Assert.True(reserved.Accepted, reserved.Reason);
        Assert.True(WorldFederationCodec.TryDecodeReservationReply(WorldFederationCodec.EncodeReservationReply(reserved),
            out var wire, out var failure), failure.ToString());
        Assert.Equal(count, wire!.Challenges.Count);
        Assert.Equal(count, wire.Challenges.Select(c => Convert.ToHexString(c.Nonce.Span)).Distinct().Count());
        return wire;
    }

    private static async Task<(WorldTransferStatus Status, string Reason)> Commit(WorldServer server, ulong id,
        WorldTransferMemberProof?[] proofs) {
        var members = proofs.Select((proof, i) => new WorldTransferCommitMember(
            Profile: null, Arrival: WorldTransferArrival.Spawn, BodyMotionProgramName: string.Empty,
            Position: default, YawRadians: default, PlanarVelocity: default, VerticalVelocity: default,
            MemberId: 10 + i, Proof: proof)).ToArray();
        var encoded = WorldFederationCodec.EncodeCommit(SourceAuthority, id, members);
        Assert.True(WorldFederationCodec.TryDecodeCommit(encoded, out var authority, out var transfer, out var wire,
            out var failure), failure.ToString());
        return await server.CommitTransferAsync(authority, transfer, wire, caller: Source(),
            ct: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReservationAndCommitFramesRequireTheCompleteBoundedCohort() {
        using var row = HostRow.Build("destination", Fixtures.PeerPopulationDocument(4));
        var lease = await Reserve(row.Server, 1);
        var duplicate = lease with { Challenges = [lease.Challenges[0], lease.Challenges[0]] };
        Assert.False(WorldFederationCodec.TryDecodeReservationReply(
            WorldFederationCodec.EncodeReservationReply(duplicate), out _, out _));
        var challenge = WorldFederationCodec.EncodeReservationReply(lease);
        for (var n = 0; n < challenge.Length; n++) {
            Assert.False(WorldFederationCodec.TryDecodeReservationReply(challenge.AsSpan(0, n), out _, out _));
        }
        var empty = WorldFederationCodec.EncodeCommit(SourceAuthority, 1, []);
        Assert.False(WorldFederationCodec.TryDecodeCommit(empty, out _, out _, out _, out _));

        var member = new WorldTransferCommitMember(null, WorldTransferArrival.Spawn, string.Empty,
            default, default, default, default, Proof: new WorldTransferMemberProof([1, 2], []));
        var full = WorldFederationCodec.EncodeCommit(SourceAuthority, 1, [member]);
        for (var n = 0; n < full.Length; n++) {
            Assert.False(WorldFederationCodec.TryDecodeCommit(full.AsSpan(0, n), out _, out _, out _, out _));
        }
        Assert.True(WorldFederationCodec.TryDecodeCommit(full, out _, out _, out var decoded, out var failure),
            failure.ToString());
        Assert.Equal(member.Proof!.Claim, Assert.Single(decoded).Proof!.Claim);
    }

    [Fact]
    public async Task TheLeaseSurvivesACheckpointAndEveryPinnedSeatLandsUnderItsOwnGrants() {
        var identities = Enumerable.Range(0, 5).Select(i => AdmissionWireFixture.GenerateIdentity($"seat-{i}")).ToArray();
        try {
            var pins = identities.Take(4).Select(identity => AdmissionWireFixture.BuildEntry(identity, [
                new WorldAdmissionGrant(Capability: WorldCapability.Drive, Exclusive: true, Budget: 8)
            ]));
            var definition = Fixtures.PeerPopulationDocument(4) with {
                Admission = [Fixtures.AnyAuthorityArrivals() with { Guests = 3 }, .. pins],
            };
            using var row = HostRow.Build("destination", definition);
            var server = row.Server;
            var log = new ArrivalLog();
            server.InstallCrossingLog(log);
            WorldTransferMemberProof[] Answers(WorldTransferReservationReply lease, ulong id) =>
                [.. lease.Challenges.Select((challenge, i) => Sign(identities[i],
                    challenge.Bind(new WorldTransferKey(SourceAuthority, id), Client, Server)))];

            var first = await Reserve(server, 1);
            var unpinned = Answers(first, 1);
            unpinned[3] = Sign(identities[4], first.Challenges[3].Bind(new WorldTransferKey(SourceAuthority, 1), Client, Server));
            var refused = await Commit(server, 1, unpinned);
            Assert.Equal(WorldTransferStatus.Missing, refused.Status);
            Assert.Contains("member 13 identity refused", refused.Reason, StringComparison.Ordinal);
            Assert.All(first.BodyIndices, slot => Assert.False(server.Population.IsActive(slot)));

            var second = await Reserve(server, 2);
            var swapped = Answers(second, 2);
            (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
            var wrongMember = await Commit(server, 2, swapped);
            Assert.Equal(WorldTransferStatus.Missing, wrongMember.Status);
            Assert.Contains("ChallengeMismatch", wrongMember.Reason, StringComparison.Ordinal);

            _ = await Reserve(server, 3);
            var stale = await Commit(server, 3, Answers(second, 2));
            Assert.Equal(WorldTransferStatus.Missing, stale.Status);
            Assert.Contains("ChallengeMismatch", stale.Reason, StringComparison.Ordinal);

            var accepted = await Reserve(server, 4);
            var good = Answers(accepted, 4);
            Assert.True(server.TryCaptureCheckpoint(WorldAuthorityHostRowCheckpoint.Empty, out var checkpoint,
                out var reason), reason);
            Assert.True(WorldAuthorityCheckpointCodec.TryDecode(WorldAuthorityCheckpointCodec.Encode(checkpoint!),
                out var decoded, out reason), reason);
            var outstanding = Assert.Single(decoded!.Escrow.Leases);
            var wrongIds = outstanding with { Challenges = [.. outstanding.Challenges.Reverse()] };
            Assert.False(WireRecordSupport.TryDecode(WireRecordSupport.Encode(wrongIds), out WorldTransferLeaseCheckpoint _, out _));
            server.TransferEscrow.Restore(decoded.Escrow);
            var retry = await Reserve(server, 4);
            Assert.Equal(WorldFederationCodec.EncodeReservationReply(accepted), WorldFederationCodec.EncodeReservationReply(retry));
            var result = await Commit(server, 4, good);
            Assert.True(result.Status == WorldTransferStatus.Committed, result.Reason);
            for (var i = 0; i < 4; i++) {
                var slot = accepted.BodyIndices[i];
                var admitted = server.Population.Admission(slot);
                Assert.Equal(identities[i].Subject, admitted.IdentitySubject);
                Assert.Equal(identities[i].Domain, admitted.IdentityDomain);
                var grant = Assert.Single(server.GrantRows(server.Population.PeerPrincipal(slot)));
                Assert.Equal(WorldCapability.Drive, grant.Capability);
                Assert.Equal(GrantSubject.Body(slot), grant.Subject);
            }
            var escrow = server.TransferEscrow.Capture();
            Assert.All(Assert.Single(escrow.Committed).Members, member => Assert.Null(member.Proof));

            Assert.NotNull(log.Encoded);
            Assert.True(WorldAuthorityCheckpointCodec.TryDecodeCrossingArrival(log.Encoded, out var recorded, out reason), reason);
            Assert.Equal(4, recorded!.Identities!.Count);
            Assert.All(recorded.Members, member => Assert.Null(member.Proof));
            using var replay = HostRow.Build("destination", definition);
            Assert.True(replay.Server.TransferEscrow.TryReland(recorded, recorded: null, out reason), reason);
            for (var i = 0; i < 4; i++) {
                var admission = replay.Server.Population.Admission(accepted.BodyIndices[i]);
                Assert.Equal(identities[i].Domain, admission.IdentityDomain);
                Assert.Equal(identities[i].Subject, admission.IdentitySubject);
            }
        } finally {
            foreach (var identity in identities) { identity.Key.Dispose(); }
        }
    }

    [Theory]
    [InlineData(-1, WorldAdmissionArrival.Visitor)]
    [InlineData(4, WorldAdmissionArrival.Visitor)]
    [InlineData(1, WorldAdmissionArrival.Session)]
    public void GuestPlacesAreBoundedAndOnlyApplyToVisitors(int guests, WorldAdmissionArrival arrival) {
        var definition = Fixtures.PeerPopulationDocument(4) with {
            Admission = [Fixtures.AnyAuthorityArrivals() with { Guests = guests, Admits = arrival }],
        };
        Assert.False(WorldDefinitionValidator.TryValidate(definition, out var refusal, neighbours: null));
        Assert.Contains("guests", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, 2, false)]
    [InlineData(2, 4, false)]
    [InlineData(3, 4, true)]
    public async Task OnlyTheAuthoredNumberOfUnidentifiedCoSeatsMayJoin(int guests, int humans, bool admitted) {
        var definition = Fixtures.PeerPopulationDocument(4) with {
            Admission = [Fixtures.AnyAuthorityArrivals() with { Guests = guests }],
        };
        using var row = HostRow.Build("destination", definition);
        var lease = await Reserve(row.Server, 1, humans);
        var result = await Commit(row.Server, 1, new WorldTransferMemberProof?[humans]);
        Assert.Equal(admitted ? WorldTransferStatus.Committed : WorldTransferStatus.Missing, result.Status);
        if (!admitted) { Assert.Contains("guest seat", result.Reason, StringComparison.Ordinal); }
        Assert.All(lease.BodyIndices, slot => Assert.Equal(admitted, row.Server.Population.IsActive(slot)));
    }

    [Fact]
    public void TheAdmissionDoorChecksEachSeatAgainstItsOwnLeaseMemberAndTransport() {
        var key = new WorldTransferKey("source", 19);
        var identities = Enumerable.Range(0, 5).Select(i => AdmissionWireFixture.GenerateIdentity($"member-{i}")).ToArray();
        try {
            var policy = identities.Take(4).Select(i => AdmissionWireFixture.BuildEntry(i, [])).ToArray();
            var now = AdmissionWireFixture.ClaimInstant;
            var bound = new WorldTransferMemberChallenge(5, WorldAdmissionDoor.NewChallenge());
            for (var i = 0; i < identities.Length; i++) {
                // Holding the nonce constant here isolates the member discriminator from the nonce check.
                var challenge = bound with { MemberId = i };
                var proof = Sign(identities[i], challenge.Bind(key, Client, Server));
                Assert.True(WireRecordSupport.TryDecode(WireRecordSupport.Encode(proof), out WorldTransferMemberProof decoded,
                    out var failure), failure.ToString());
                var outcome = challenge.Verify(key, decoded, policy, Client, Server, now);
                if (i == 4) {
                    Assert.False(outcome.Admitted);
                    Assert.Null(outcome.Verdict);
                    continue;
                }
                Assert.True(outcome.Admitted, outcome.Detail);
                Assert.Equal(identities[i].Subject, outcome.Verdict!.IdentitySubject);
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, bound.Verify(key, decoded, policy, Client, Server, now).Refusal);
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, challenge.Verify(key with { TransferId = 20 }, decoded, policy, Client, Server, now).Refusal);
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, challenge.Verify(key with { SourceAuthority = "other" }, decoded, policy, Client, Server, now).Refusal);
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, challenge.Verify(key, decoded, policy, "other", Server, now).Refusal);
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, challenge.Verify(key, decoded, policy, Client, "other", now).Refusal);
                var later = new WorldTransferMemberChallenge(i, WorldAdmissionDoor.NewChallenge());
                Assert.Equal(WorldAdmissionRefusal.ChallengeMismatch, later.Verify(key, decoded, policy, Client, Server, now).Refusal);
            }
        } finally {
            foreach (var identity in identities) { identity.Key.Dispose(); }
        }
    }
}
