using Puck.Commands;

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
}
