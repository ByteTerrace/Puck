using Puck.Attestation;
using Puck.Commands;
using Puck.Testing;
using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;
using static Puck.World.Presentation.Tests.FederationSigning;

namespace Puck.World.Presentation.Tests;

public sealed class WorldSignedPartyLawTests {
    private sealed class Seats(TestIdentity[] identities) : IWorldSeatCredentialSource {
        public ValueTask<WorldTransferMemberProof?> ProveAsync(Principal seat, ReadOnlyMemory<byte> challenge, CancellationToken ct) {
            ct.ThrowIfCancellationRequested();
            var codec = new CborAttestationCodec();
            var identity = identities[seat.Index];
            var instant = ClaimNow().ToUnixTimeSeconds();
            var signed = AttestationSigner.SignClaim(
                codec: codec, domain: identity.Domain, subject: identity.Subject,
                signerKey: identity.Key, signerAlgorithm: AttestationAlgorithms.EcdsaP256Sha256,
                purpose: WorldAdmissionDoor.Purpose, notBefore: instant - 1, notAfter: instant + 60,
                audience: WorldAdmissionDoor.Audience, sequence: null, claimBytes: challenge.ToArray());
            return new(new WorldTransferMemberProof(codec.EncodeAttestation(signed), []));
        }
    }

    [Fact]
    public async Task EachSeatProvesItsOwnIdentityAcrossTheAuthenticatedPeerLink() {
        var identities = Enumerable.Range(0, 4).Select(i => AdmissionWireFixture.GenerateIdentity($"seat-{i}")).ToArray();
        try {
            using var source = LocalOracle("source/world");
            var pins = identities.Select(identity => AdmissionWireFixture.BuildEntry(identity, [
                new WorldAdmissionGrant(Capability: WorldCapability.Drive, Exclusive: true, Budget: 8)
            ]));
            var definition = Fixtures.PeerPopulationDocument(4) with {
                Admission = [Fixtures.AnyAuthorityArrivals(), TrustEntryFor(source), .. pins],
            };
            using var fixture = Fixtures.FreshServer(definition: definition);
            using var target = LocalOracle(fixture.Server.AuthorityIdentity);
            var clock = new VirtualClock(start: ClaimNow());
            using var host = new WorldPeerHost(
                server: fixture.Server, authenticator: Authenticator(() => fixture.Server.AdmissionPolicy, target),
                timeProvider: clock, transportHandshakeTimeout: PeerTestClient.TransportHandshakeTimeout);
            PeerTestClient.StartOrSkip(host);
            await using var pump = AdmissionWireFixture.StartMailboxPump(host);
            using var network = new WorldPeerNetwork(timeProvider: clock,
                transportHandshakeTimeout: PeerTestClient.TransportHandshakeTimeout);
            using var remote = new WorldRemoteAuthority(
                endpoint: host.ListenEndpoint!, expectedAuthority: target.Subject, placeholder: fixture.Server.Definition,
                security: Authenticator(() => [TrustEntryFor(target)], source), observerAuthority: source.Subject,
                network: network, applicationStopping: TestContext.Current.CancellationToken) {
                SeatCredentials = new Seats(identities),
            };
            var request = new WorldTransferReservationRequest(
                SourceAuthority: source.Subject, TransferId: 1, SourceTick: 0, DeadlineSourceTick: 600,
                SourceRateHz: fixture.Server.Configuration.SimulationRateHz, Border: string.Empty, BorderCapacity: null,
                PartyAllOrNothing: true, PeerAdmission: true,
                Members: [.. Enumerable.Range(0, 4).Select(i => {
                    var address = new WorldEntityAddress(Authority: source.Subject, Index: i, Generation: 1);
                    return new WorldTransferReservationMember(
                        Principal: Principal.Seat(i), PreferredSlot: -1, Identity: null, Source: IntentSource.Live,
                        BodyColor: default, MemberId: 8 + i,
                        Mobility: new WorldMobilityIdentity(DepartedFrom: address, Epoch: 0, Incarnation: address));
                })]);
            var lease = await remote.ReserveAsync(request).WaitAsync(TestLiveness.Bound, TestContext.Current.CancellationToken);
            Assert.True(lease.Accepted, lease.Reason);
            var commit = request.Members.Select(member => new WorldTransferCommitMember(
                Profile: null, Arrival: WorldTransferArrival.Spawn, BodyMotionProgramName: string.Empty,
                Position: default, YawRadians: default, PlanarVelocity: default, VerticalVelocity: default,
                MemberId: member.MemberId, Proof: lease.ProofFor(member.MemberId))).ToArray();
            Assert.All(commit, member => Assert.NotNull(member.Proof));
            var result = await remote.CommitAsync(source.Subject, 1, commit)
                .WaitAsync(TestLiveness.Bound, TestContext.Current.CancellationToken);
            Assert.True(result.Status == WorldTransferStatus.Committed, result.Reason);
            for (var i = 0; i < identities.Length; i++) {
                var admission = fixture.Server.Population.Admission(lease.BodyIndices[i]);
                Assert.Equal(identities[i].Domain, admission.IdentityDomain);
                Assert.Equal(identities[i].Subject, admission.IdentitySubject);
            }
        } finally {
            foreach (var identity in identities) { identity.Key.Dispose(); }
        }
    }
}
