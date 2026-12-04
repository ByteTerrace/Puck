using Puck.Commands;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldGrants {
    /// <summary>Commits an autonomous traveler into the entity-table index reserved by destination escrow. Its
    /// authored intent source survives the crossing; unlike a live peer, it receives no connection route or Drive
    /// grant and remains server-authored.</summary>
    internal SessionReply AdmitTransferredEntity(int slot, IntentSource source, WorldIdentity? identity, WorldTransferredOccupant occupant) {
        if (source.IsLive) {
            return new SessionReply(
                Accepted: false,
                AssignedIndex: -1,
                Reason: "an autonomous transfer cannot carry the Live intent source",
                RosterEcho: string.Empty
            );
        }
        if (!Host.Population.TryAdmitTransferredEntityAt(
            admitted: out var admitted,
            occupant: occupant,
            refusal: out var refusal,
            slot: slot,
            source: source
        )) {
            return new SessionReply(
                Accepted: false,
                AssignedIndex: -1,
                Reason: refusal,
                RosterEcho: string.Empty
            );
        }

        ApplyLifecycleEvents(
            admitted: [admitted],
            disconnected: [],
            ordered: false,
            input: false
        );
        if (identity is not null) {
            Host.Population.SetSeatProfile(
                profile: identity,
                slot: slot
            );
        }
        return new SessionReply(
            Accepted: true,
            AssignedIndex: (slot + 1),
            Reason: string.Empty,
            RosterEcho: string.Empty
        );
    }
    /// <summary>Commits a federated transfer into the peer body index destination escrow reserved. Admission assigns
    /// the ordinary <see cref="PrincipalKind.Peer"/> principal and body together; no transfer-only principal exists.</summary>
    /// <param name="slot">The reserved destination body index.</param>
    /// <param name="verdict">The arrival verdict the reservation's own admission decision produced. The traveler's
    /// wire-supplied profile does not reach the identity columns: they name the authenticated authority the verdict
    /// was decided against.</param>
    /// <returns>The admission verdict.</returns>
    /// <param name="occupant">What the traveler brings, which the admitted event records.</param>
    /// <param name="source">The traveler's carried intent source. A human keeps its human classification, and its
    /// count against the <c>networkPlayers</c> cap, whatever its control source.</param>
    /// <param name="generation">The generation the traveler left this index with, for one that lands on the index it
    /// left from while that index stands as it left it (<see cref="WorldTransferEscrow"/>'s landing decides): it lands
    /// as the same peer principal. <see langword="null"/> for any other arrival, which takes the index's next
    /// generation.</param>
    internal SessionReply AdmitTransferredPeer(int slot, WorldAdmissionVerdict? verdict, WorldTransferredOccupant occupant, IntentSource source, int? generation = null) {
        if (!TryAdmitVerifiedParticipant(
            admitted: out _,
            authorityTransferred: true,
            generation: generation,
            occupant: occupant,
            refusal: out var refusal,
            reservedSlot: slot,
            source: source,
            verdict: verdict
        )) {
            return new SessionReply(
                Accepted: false,
                AssignedIndex: -1,
                Reason: refusal,
                RosterEcho: string.Empty
            );
        }

        return new SessionReply(
            Accepted: true,
            AssignedIndex: (slot + 1),
            Reason: string.Empty,
            RosterEcho: string.Empty
        );
    }
    /// <summary>Disconnects one remote-human peer connection: revokes every grant that generation held and drops the
    /// body, through the same <see cref="WorldServerEvent.PeerDisconnected"/> ordered-domain path a census shrink
    /// uses. <c>Server.WorldPeerHost</c> calls this from the tick thread on socket teardown (graceful or dead).</summary>
    /// <param name="peer">The peer entry <see cref="TryAdmitPeerConnection"/> returned at admission.</param>
    internal void DisconnectPeerConnection(WorldPeerEventEntry peer) {
        lock (Host.AuthorityGate) {
            if (!Host.IsLivePeer(principal: peer.Identity)) { return; }
            ApplyLifecycleEvents(
                admitted: [],
                disconnected: [peer],
                ordered: true,
                input: true
            );
        }
    }

    // Parks the body a traveler's credential names, when its source has stopped attending to it. A traveler that has
    // walked on keeps its credential here and its body at the authority the host forwards to, so its absence is passed
    // on: the body parks, and its reconnect grace runs, wherever it stands.
    internal void ParkTransferredPeer(string sourceAuthority, in WorldMobilityIdentity mobility) {
        lock (Host.AuthorityGate) {
            if (
                !Host.TransferEscrow.TryMobilityPrincipal(sourceAuthority: sourceAuthority, mobility: in mobility, principal: out var principal) ||
                (principal.Kind != PrincipalKind.Peer)
            ) {
                return;
            }
            if (!Host.IsLivePeer(principal: principal)) {
                Host.TransferForwarder?.SetTravelerPresence(mobility: in mobility, present: false, source: Host);
                return;
            }
            if (
                Host.Population.IsParked(index: principal.Index) ||
                !Host.Population.TryCaptureTransferredPeer(index: principal.Index, peer: out var peer)
            ) {
                return;
            }
            ApplyLifecycleEvents(
                admitted: [],
                disconnected: [peer],
                ordered: true,
                input: true
            );
        }
    }

    internal void ParkUnattachedTransferredPeers(string sourceAuthority, Func<WorldEntityAddress, bool> hasActiveStream) {
        lock (Host.AuthorityGate) {
            foreach (var (incarnation, epoch) in Host.TransferEscrow.SourceMobilities(sourceAuthority: sourceAuthority)) {
                if (hasActiveStream(incarnation)) {
                    continue;
                }
                var mobility = new WorldMobilityIdentity(
                    Incarnation: incarnation,
                    Epoch: epoch,
                    DepartedFrom: default
                );
                ParkTransferredPeer(sourceAuthority: sourceAuthority, mobility: in mobility);
            }
        }
    }

    // Resumes the parked body a traveler's credential names, when its source attends to it again. A traveler that has
    // walked on is resumed at the authority the host forwards to, as ParkTransferredPeer parks it there.
    internal bool TryResumeTransferredPeer(string sourceAuthority, in WorldMobilityIdentity mobility) {
        lock (Host.AuthorityGate) {
            if (
                !Host.TransferEscrow.TryMobilityPrincipal(sourceAuthority: sourceAuthority, mobility: in mobility, principal: out var principal) ||
                (principal.Kind != PrincipalKind.Peer)
            ) {
                return false;
            }
            if (!Host.Population.HoldsPeer(principal: principal)) {
                Host.TransferForwarder?.SetTravelerPresence(mobility: in mobility, present: true, source: Host);
                return false;
            }
            if (!Host.Population.IsParked(index: principal.Index)) {
                return true;
            }
            if (
                (Protocol.WorldAdmissionDoor.TryAdmitArrival(
                    entries: Host.Definition.Admission,
                    sourceAuthority: sourceAuthority,
                    verdict: out var verdict,
                    kind: Protocol.WorldAdmissionArrival.Visitor
                ) is not null) ||
                (verdict is null)
            ) {
                return false;
            }
            // Read before the unpark: the park's kept rows and revocations decide what the resume mints. A traveller's
            // credential names this body, so it resumes in place whatever bodies.reconnect says of a fresh body.
            var templates = Host.Population.ResumeTemplates(index: principal.Index, templates: verdict.Templates);

            if (!Host.Population.TryUnparkTransferredPeer(
                index: principal.Index,
                tier: verdict.Tier,
                admissionTrust: verdict.TrustIdentity,
                admitted: out var admitted
            )) {
                return false;
            }
            ApplyLifecycleEvents(
                admitted: [admitted],
                disconnected: [],
                ordered: true,
                input: true,
                mintedGrants: MintGrants(
                    grantee: admitted.Identity,
                    bodyIndex: admitted.BodyIndex,
                    templates: templates
                )
            );
            return true;
        }
    }
    /// <summary>Removes a peer admitted by a transfer whose multi-member commit is rolling back, including every
    /// generation-scoped grant minted with it. Its admission, should it not have applied yet, finds the generation gone
    /// and mints nothing (<see cref="WorldPopulation.Stands"/>).</summary>
    internal void RollbackTransferredEntity(int slot) {
        if (Host.Population.TryCaptureTransferredEntity(
            index: slot,
            peer: out var peer
        )) {
            foreach (var grant in Rows(principal: peer.Identity)) {
                ApplyRevoke(
                    actor: Principal.Console,
                    grant: grant
                );
            }
        }
        _ = Host.Population.TryDetachSeatForTransfer(
            profile: out _,
            slot: slot
        );
    }
    /// <summary>Admits one remote-human peer connection through the population door and dispatches the
    /// <see cref="WorldServerEvent.PeerAdmitted"/> event through the same ordered domain every other lifecycle event
    /// drains through. Trusted QUIC and OAuth host adapters call this only from the
    /// tick thread (the population/grant tables carry no lock), only after <see cref="Protocol.WorldAdmissionDoor"/>
    /// has already matched the identity verified by the transport. Refused by name on whichever
    /// capacity bound <see cref="WorldPopulation.TryAdmitRemotePeer"/> names.</summary>
    /// <param name="verdict">What <see cref="Protocol.WorldAdmissionDoor"/> decided this identity is authorized —
    /// the only shape this method accepts, so no ingress can hand it grant rows of its own. Empty templates mint
    /// nothing, which is a legitimate authored outcome (see <see cref="Protocol.WorldAdmissionEntry.Grants"/>).</param>
    /// <param name="expectedAdmissionEntries">The <c>admission</c> section <c>Protocol.WorldAdmissionDoor.TryAdmit</c>
    /// actually consulted to decide <paramref name="verdict"/>, captured by the caller before crossing onto
    /// the tick thread. Identity verification runs off the tick thread against a snapshot of the document, but this
    /// method is where the decision commits, on the tick thread, single-threaded with every mutation and rebuild —
    /// the one place that can prove the policy has not moved in between. Compared by reference against the live
    /// <see cref="WorldServer.Definition"/>'s own <c>Admission</c> list: <c>WorldDefinition</c>'s sections are immutable
    /// records, so an unrelated mutation or rebuild that never touches <c>Admission</c> leaves this exact reference
    /// standing, while one that does (a concurrent <c>world.reset</c>/<c>load</c>/<c>reload</c>, or a live edit to
    /// the section) mints a new list, which this method treats as the policy having moved and asks the peer to
    /// reconnect.</param>
    /// <param name="admitted">The admitted peer entry on success.</param>
    /// <param name="refusal">The named refusal on failure.</param>
    /// <returns><see langword="true"/> on success.</returns>
    internal bool TryAdmitPeerConnection(WorldAdmissionVerdict? verdict, IReadOnlyList<WorldAdmissionEntry>? expectedAdmissionEntries, out WorldPeerEventEntry admitted, out string refusal) {
        if (!ReferenceEquals(
            objA: Host.Definition.Admission,
            objB: expectedAdmissionEntries
        )) {
            admitted = default;
            refusal = "the world's admission policy changed while this connection was verifying its identity — reconnect to be re-evaluated against the current policy";

            return false;
        }

        return TryAdmitVerifiedParticipant(
            verdict: verdict,
            reservedSlot: null,
            source: IntentSource.Live,
            authorityTransferred: false,
            admitted: out admitted,
            refusal: out refusal
        );
    }

    /// <summary>Admits one verified participant onto a population body and mints exactly what the admission door's
    /// verdict authorizes — the single entry every authority-materializing ingress crosses.</summary>
    /// <remarks>There is no arm that accepts grant rows. A caller with no verdict is refused by name rather than
    /// admitted with a default seed: an ingress that cannot say who it admitted has nothing to authorize.</remarks>
    /// <param name="verdict">The door's decision.</param>
    /// <param name="reservedSlot">The body index a destination escrow already reserved, or <see langword="null"/> to
    /// take the first free visitor body (<see cref="WorldPopulation.ArrivalOrder"/>).</param>
    /// <param name="source">The admitted body's intent source.</param>
    /// <param name="authorityTransferred">Whether this admission commits a transfer rather than opening a
    /// connection.</param>
    /// <param name="admitted">The admitted peer entry on success.</param>
    /// <param name="refusal">The named refusal on failure.</param>
    /// <param name="occupant">What a transferred traveler brings; <see langword="null"/> for a connection.</param>
    /// <param name="generation">The generation a returning traveler's reserved index is admitted at, or
    /// <see langword="null"/> for the index's next.</param>
    /// <returns><see langword="true"/> on success.</returns>
    private bool TryAdmitVerifiedParticipant(WorldAdmissionVerdict? verdict, int? reservedSlot, IntentSource source, bool authorityTransferred, out WorldPeerEventEntry admitted, out string refusal, WorldTransferredOccupant? occupant = null, int? generation = null) {
        if (verdict is not { } decision) {
            admitted = default;
            refusal = "admission carries no door verdict — nothing authorizes this ingress";

            return false;
        }

        // BODY-RESUME (peer range): an ordinary connect (never a transfer commit — that always reserves a specific
        // slot) whose verified identity matches a body still parked from an earlier disconnect takes it back as
        // bodies.reconnect says, mirroring the local-seat Join resume (WorldPopulation.TryResumeParkedSeat's own
        // caller). The resumed generation's rows died with its previous connection (the PeerDisconnected event
        // releases them, and a checkpoint restore releases a restored park's the same way), so the new connection's
        // verdict, less what the generation had revoked from it and plus what a Grants park kept
        // (WorldPopulation.ResumeTemplates), is minted through the SAME PeerAdmitted event a new admission rides —
        // idempotent over the already-resumed entry, and what unparks and re-mints a replayed resume at the identical
        // tick. A kept row a rival acquired since is refused by the grant door by name. Under Fresh the parked body is
        // retired through a recorded disconnect and the connection falls through to a new admission below.
        if (
            (reservedSlot is null) &&
            Host.Population.TryFindParkedPeer(
            identityDomain: decision.IdentityDomain,
            identitySubject: decision.IdentitySubject,
            admissionTrust: decision.TrustIdentity,
            index: out var parked
        )
        ) {
            if (Host.Population.ReconnectResume == WorldReconnectResume.Fresh) {
                ApplyLifecycleEvents(
                    admitted: [],
                    disconnected: [Host.Population.SupersedeParkedPeer(index: parked)],
                    ordered: true,
                    input: true
                );
            } else {
                var templates = Host.Population.ResumeTemplates(index: parked, templates: decision.Templates);

                admitted = Admitted(peer: Host.Population.ResumeParkedPeer(index: parked), decision: decision);
                ApplyLifecycleEvents(
                    admitted: [admitted],
                    disconnected: [],
                    ordered: true,
                    input: true,
                    mintedGrants: MintGrants(
                        grantee: admitted.Identity,
                        bodyIndex: admitted.BodyIndex,
                        templates: templates
                    )
                );
                refusal = string.Empty;

                return true;
            }
        }

        var admittedOk = ((reservedSlot is { } slot)
            ? Host.Population.TryAdmitRemotePeerAt(
                slot: slot,
                source: source,
                grantTemplates: decision.Templates,
                identityDomain: decision.IdentityDomain,
                identitySubject: decision.IdentitySubject,
                admitted: out admitted,
                refusal: out refusal,
                authorityTransferred: authorityTransferred,
                generation: generation,
                occupant: occupant
            )
            : Host.Population.TryAdmitRemotePeer(
                source: source,
                grantTemplates: decision.Templates,
                identityDomain: decision.IdentityDomain,
                identitySubject: decision.IdentitySubject,
                admitted: out admitted,
                refusal: out refusal
            )
        );

        if (!admittedOk) {
            return false;
        }

        admitted = Admitted(peer: admitted, decision: decision);
        // A transfer commit's admission is its landing's consequence: the tape's arrival entry lands it again.
        ApplyLifecycleEvents(
            admitted: [admitted],
            disconnected: [],
            ordered: !authorityTransferred,
            input: !authorityTransferred,
            mintedGrants: MintGrants(
                grantee: admitted.Identity,
                bodyIndex: admitted.BodyIndex,
                templates: decision.Templates
            )
        );

        return true;
    }
    // The admitted row stamped with the trust and tier the door's verdict carries, which its PeerAdmitted event installs.
    private static WorldPeerEventEntry Admitted(WorldPeerEventEntry peer, WorldAdmissionVerdict decision) =>
        (peer with { Admission = (peer.Admission with { Trust = decision.TrustIdentity, Tier = decision.Tier }) });

    // PeerAdmitted already records concrete minted rows. Stripping their generated principal reconstructs the exact
    // admission templates without duplicating those rows in the tape; the verified domain/subject on the peer entry
    // distinguishes a genuine zero-grant remote admission from ordinary simulated-population lifecycle events.
    internal static IReadOnlyList<WorldAdmissionGrant> AdmissionTemplatesFor(WorldPeerEventEntry peer, IReadOnlyList<WorldGrant> mintedGrants) {
        if (string.IsNullOrEmpty(value: peer.Admission.IdentityDomain)) {
            return [];
        }

        var templates = new List<WorldAdmissionGrant>();

        foreach (var grant in mintedGrants) {
            if (grant.Grantee != peer.Identity) {
                continue;
            }

            templates.Add(item: new WorldAdmissionGrant(
                Capability: grant.Capability,
                Subject: grant.Subject,
                Exclusive: grant.Exclusive,
                Budget: grant.Budget,
                EventBudget: grant.EventBudget,
                KindMask: grant.KindMask
            ));
        }

        return templates;
    }
    // input: whether these events are authority inputs (a connection opened or closed) rather than the consequences of a
    // recorded cause a replay re-executes; WorldTick.DispatchServerEvent states the rule.
    internal void ApplyLifecycleEvents(IReadOnlyList<WorldPeerEventEntry> admitted, IReadOnlyList<WorldPeerEventEntry> disconnected, bool ordered, bool input, IReadOnlyList<WorldGrant>? mintedGrants = null) {
        if (disconnected.Count > 0) {
            Host.DispatchServerEvent(
                serverEvent: new WorldServerEvent.PeerDisconnected(Entries: [.. disconnected]),
                ordered: ordered,
                input: input
            );
        }

        if (admitted.Count > 0) {
            // Every admitted body's own WorldBody instance postdates the last Install/construction-time resync
            // (the same reasoning the Join case in ApplySession carries) — catch it up from its registers here,
            // the one choke point every admission path in this file funnels an admitted list through.
            Host.Population.SyncBodyCells(definition: Host.Definition);

            // mintedGrants is supplied only by TryAdmitVerifiedParticipant, built from the door's verdict. Every
            // other admitted-list caller (boot inhabitant reconciliation, world.population's SetSimulatedCount, a
            // definition swap's post-Rebuild reconciliation) activates a locally-simulated body with no connecting
            // identity to verify, and mints the census Control/all seed instead.
            var minted = (mintedGrants ?? BuildDefaultPeerControlGrants(admitted: admitted));

            Host.DispatchServerEvent(
                serverEvent: new WorldServerEvent.PeerAdmitted(
                    Entries: [.. admitted],
                    MintedGrants: minted
                ),
                ordered: ordered,
                input: input
            );
        }
    }

    // Mints a verdict's templates for one grantee once admission has assigned it a principal and a body
    // (WorldAdmissionGrant.MintFor fills in only those). A peer takes every template; a session takes only the rows
    // that name a subject (named: true), and an embodiment only the body-relative rest (named: false).
    private static List<WorldGrant> MintGrants(Principal grantee, int bodyIndex, IReadOnlyList<WorldAdmissionGrant> templates, bool? named = null) {
        var minted = new List<WorldGrant>(capacity: templates.Count);

        foreach (var template in templates) {
            if ((named is not { } wanted) || ((template.Subject is not null) == wanted)) {
                minted.Add(item: template.MintFor(grantee: grantee, bodyIndex: bodyIndex));
            }
        }

        return minted;
    }
    private static List<WorldGrant> BuildDefaultPeerControlGrants(IReadOnlyList<WorldPeerEventEntry> admitted) {
        var minted = new List<WorldGrant>(capacity: admitted.Count);

        foreach (var peer in admitted) {
            minted.Add(item: new WorldGrant(
                Grantee: peer.Identity,
                Capability: WorldCapability.Control,
                Subject: GrantSubject.All,
                Exclusive: false
            ));
        }

        return minted;
    }

    // The rows every connected peer (admitted, not parked) holds, by body index: what an authority transition that
    // re-authorizes peers reads as each peer's standing before it changes anything. A parked peer has no live session
    // to act through, so it is re-authorized only when it reconnects.
    internal IReadOnlyDictionary<int, IReadOnlyList<WorldGrant>> CapturePeerRows() {
        var rows = new Dictionary<int, IReadOnlyList<WorldGrant>>();
        if (m_host is null) { return rows; }
        for (var index = Host.Population.LocalSeatCount; (index < Host.Population.Capacity); index++) {
            if (!Host.Population.IsAdmittedPeer(bodyIndex: index) || Host.Population.IsParked(index: index)) { continue; }
            rows[index] = Rows(principal: Host.Population.PeerPrincipal(index: index));
        }
        return rows;
    }

    // What a connected peer is minted under a candidate's admission section, decided by the door that admitted it: an
    // arrival against its source authority's row, a connection against its verified identity and retained trust (mode and
    // pinned key), so a different proof cannot inherit the connection. Null when no row admits it any longer.
    private WorldAdmissionVerdict? Reauthorized(WorldDefinition candidate, int index) {
        var admission = Host.Population.Admission(bodyIndex: index);

        if (admission.AuthorityTransferred) {
            return ((WorldAdmissionDoor.TryAdmitArrival(entries: candidate.Admission, sourceAuthority: admission.IdentityDomain,
                verdict: out var arrival, kind: WorldAdmissionArrival.Visitor) is null) ? arrival : null);
        }
        return (WorldAdmissionDoor.TryMatchEntry(entries: candidate.Admission, domain: admission.IdentityDomain, subject: admission.IdentitySubject,
            trustIdentity: admission.Trust, verdict: out var matched) ? matched : null);
    }

    // The rows an admission change takes from connected peers, folded into the change's own authority transition so the
    // transition validates the table as it will stand: every row a peer no row admits any longer holds, as a document
    // replacement's reset would take them, and each row a still-admitted peer's prior admission minted that its current
    // row no longer mints with the same terms. ReauthorizePeers mints the rest once the transition installs.
    internal IReadOnlyList<WorldGrant> PeerAdmissionRemovals(WorldDefinition candidate, IReadOnlyDictionary<int, IReadOnlyList<WorldGrant>> peerRows) {
        var removes = new List<WorldGrant>();

        foreach (var (index, rows) in peerRows) {
            var current = Reauthorized(candidate: candidate, index: index);
            var baseline = Host.Population.PeerAdmissionInstalledGrantTemplates(bodyIndex: index)
                .Select(selector: template => (template.Capability, template.SubjectFor(bodyIndex: index))).ToHashSet();

            removes.AddRange(collection: AdmissionRowsTaken(held: rows, priorKeys: baseline,
                next: ((current?.Templates is { } templates) ? MintGrants(bodyIndex: index, grantee: Host.Population.PeerPrincipal(index: index), templates: templates).ToHashSet() : null)));
        }
        return removes;
    }
    // The rows a re-decided admission takes from what one grantee holds: every row, when no admission row admits it any
    // longer (next is null); otherwise each row its prior admission minted (priorKeys) that the admitting row no longer
    // mints with the same terms. Peers (PeerAdmissionRemovals) and sessions (SessionAdmissionChanges) are re-decided
    // through this one rule.
    private static IEnumerable<WorldGrant> AdmissionRowsTaken(IReadOnlyList<WorldGrant> held, HashSet<(WorldCapability Capability, GrantSubject Subject)> priorKeys, HashSet<WorldGrant>? next) =>
        ((next is null) ? held : held.Where(predicate: row => (priorKeys.Contains(item: (row.Capability, row.Subject)) && !next.Contains(item: row))));

    // Re-establishes admission grants for every peer connection an authority transition captured (CapturePeerRows),
    // once the transition has installed: after a reset wiped the whole runtime grant table (a peer is a CONNECTION, not a
    // document row or a boot-time seat, so nothing in the reset or the document-Grants replay re-establishes it), or
    // after a live admission change's transition took the rows PeerAdmissionRemovals named. One routine for both, so a
    // mutation, an undo and a document replacement re-authorize a peer alike.
    //
    // Re-authorizes each peer rather than replaying its stored, connection-time templates, so a world.revoke
    // against a peer, or an operator narrowing/removing its admission entry, is honored rather than silently undone:
    //
    //  1. Re-match the peer through Reauthorized. No match (the verifying entry was removed or replaced) ends
    //     transferred embodiments; connection owners evict their own live sessions and disconnect once.
    //  2. A match's CURRENT Grants list governs, not the stored connection-time templates — narrower or wider than
    //     what was minted at connection, exactly as if this peer connected fresh right now.
    //  3. Any row that WAS successfully installed in the peer's prior authorization, but is missing from the captured
    //     priorPeerRows (taken before the transition changed anything), was explicitly revoked live — that omission is
    //     preserved rather than re-derived, because live revocation is runtime state a document can never express. The
    //     baseline advances to the successfully-installed rows after every re-authorization, so a policy row rejected by
    //     the grant door is retried later rather than misremembered as revoked.
    //
    // A re-grant of an already-held row is a no-op acceptance, not a duplicate (WorldGrants keys on the (principal,
    // capability, subject) triple).
    internal void ReauthorizePeers(WorldDefinition candidate, IReadOnlyDictionary<int, IReadOnlyList<WorldGrant>> priorPeerRows) {
        foreach (var (index, priorRows) in priorPeerRows) {
            var principal = Host.Population.PeerPrincipal(index: index);
            var baselineTemplates = Host.Population.PeerAdmissionInstalledGrantTemplates(bodyIndex: index);

            var admission = Host.Population.Admission(bodyIndex: index);

            // Everything in baselineTemplates that is NOT still present in priorRows (the live snapshot taken right
            // before the wipe) was revoked at runtime since connection — never resurrect it. Anything never in
            // the baseline is not a revocation candidate (there was nothing to revoke under that policy generation).
            var revokedKeys = new HashSet<(WorldCapability Capability, GrantSubject Subject)>(collection: Host.Population.PeerAdmissionRevokedKeys(bodyIndex: index));

            foreach (var template in baselineTemplates) {
                revokedKeys.Add(item: (template.Capability, template.SubjectFor(bodyIndex: index)));
            }

            foreach (var row in priorRows) {
                // A live re-grant is just as explicit as a live revoke: if the row is held again when the next
                // rebuild snapshots it, forget any older remembered revocation for this key.
                revokedKeys.Remove(item: (row.Capability, row.Subject));
            }

            Host.Population.SetPeerAdmissionRevokedKeys(
                bodyIndex: index,
                revokedKeys: revokedKeys
            );

            if (Reauthorized(candidate: candidate, index: index) is not { } current) {
                if (admission.AuthorityTransferred &&
                    Host.Population.TryCaptureTransferredEntity(index: index, peer: out var peer)) {
                    ApplyLifecycleEvents(admitted: [], disconnected: [peer], ordered: false, input: false);
                } else {
                    // The socket/control-session owner still owes its one cleanup. Disconnecting here too could
                    // park this body, let a fresh credential resume its generation, then revoke that fresh session
                    // when the old owner's delayed cleanup arrives. Its owner rechecks the live admission policy.
                    Host.Population.SetPeerAdmissionInstalledGrantTemplates(bodyIndex: index, grantTemplates: []);
                }

                continue;
            }

            Host.Population.SetPeerAdmissionTier(
                bodyIndex: index,
                tier: current.Tier
            );
            var installedTemplates = new List<WorldAdmissionGrant>();

            foreach (var template in current.Templates.OrderByDescending(keySelector: row => (row.Capability == WorldCapability.Operate))) {
                if (revokedKeys.Contains(item: (template.Capability, template.SubjectFor(bodyIndex: index)))) { continue; }
                if (TryGrant(template.MintFor(grantee: principal, bodyIndex: index), Principal.World, out var reason)) { installedTemplates.Add(item: template); } else { Host.Document.DenyGrantTable(("admission grant refused: " + reason), SubmissionEnvelope.LocalConnectionId, 0); }
            }

            // The next absence comparison may only contain rows that ACTUALLY reached the live table. An authored
            // row rejected by exclusivity or another grant-door rule was never present to revoke; recording it here
            // would turn that refusal into a permanent remembered revoke and prevent a later conflict-free rebuild
            // from retrying the current policy. Explicitly revoked rows need no baseline entry — revokedKeys already
            // carries them independently until a live re-grant clears them.
            Host.Population.SetPeerAdmissionInstalledGrantTemplates(
                bodyIndex: index,
                grantTemplates: installedTemplates
            );
        }
    }

    private void StageOwnedState(int slot, WorldIdentity? profile) {
        if (
            (profile is null) ||
            (Host.Body(index: slot) is not { } body)
        ) {
            return;
        }
        var declarations = new List<(string Name, ActionStateKind Kind)>();
        var values = new List<DurableStateValue>();

        body.AppendDurableStateDeclarations(declarations: declarations);
        foreach (var declaration in declarations) {
            if (Host.Profiles.TryReadDurableState(
                ownerId: profile.Id,
                sourceDocumentId: (Host.Definition.DocumentId ?? string.Empty),
                slot: declaration.Name,
                kind: declaration.Kind,
                value: out var value,
                reason: out _
            )) {
                values.Add(item: value);
            }
        }
        if (values.Count > 0) {
            _ = body.TryStageRegisters(
                tick: Host.NextInputTick,
                values: values,
                operatorWrite: false,
                requirePlayerWritable: false,
                writer: $"world:{profile.Id}",
                reason: out _
            );
        }
    }

    /// <summary>Applies a session request synchronously and returns the reply. Seat allocation is validated: an
    /// out-of-range slot is rejected, as is an unknown profile name on a <see cref="SessionRequest.SetIdentity"/> — a
    /// <see cref="SessionRequest.Join"/> naming an unresolved profile seats with no identity rather than refusing.</summary>
    /// <param name="request">The session request.</param>
    /// <returns>The session reply.</returns>
    internal SessionReply ApplySession(SessionRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);

        switch (request) {
            case SessionRequest.Join join: {
                    // LOOPBACK STAYS CREDENTIAL-FREE BY CONSTRUCTION. This is the in-process Session.Join path — the
                    // boot client, the console, and every local seat all reach it through LoopbackTransport, never a
                    // socket — so it checks no wire dialect or identity; it never
                    // calls Protocol.WorldAdmissionDoor. The reason is the BOUNDARY, not the code path: an identity
                    // check exists to answer "is the party on the other side of this wire who they claim to be", and
                    // there is no wire here — the caller is this same process, already running as whichever principal
                    // the OS session grants it. The trust boundary this door polices is the process boundary itself;
                    // requiring a signed claim from your own process to talk to your own process would authenticate
                    // nothing real while adding a key-management burden with no attacker on the other side of it. A
                    // REMOTE connection (Server.WorldPeerHost) crosses a real wire and passes through WorldAdmissionDoor
                    // in addition to this check, once this one succeeds.
                    if (((uint)join.Slot) >= Host.Population.LocalSeatCount) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            RosterEcho: string.Empty,
                            Reason: $"slot {join.Slot} out of range"
                        );
                    }

                    // A seat's own Drive/body:slot grant (seeded at construction) is the "this principal legitimately IS
                    // this seat" check for the whole session-lifecycle family: a principal with no drive claim on the slot
                    // (an addon, which is seeded nothing) can never mint or reseat its participant.
                    if (Allows(
                        principal: join.Principal,
                        capability: WorldCapability.Drive,
                        subject: GrantSubject.Body(index: join.Slot)
                    ) is { IsAllowed: false } joinVerdict) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            RosterEcho: string.Empty,
                            Reason: $"{join.Principal.Describe()} cannot join slot {join.Slot} ({joinVerdict.DescribeDenial()})"
                        );
                    }

                    var profile = ((join.IdentityName is { } name)
                        ? Host.Profiles.Find(name: name)
                        : null
                    );

                    // BODY-RESUME: a re-Join against a slot still PARKED from an earlier leave tries to recover that
                    // retained body first — see TryResumeParkedSeat's own remarks for the identity match rule. A resumed
                    // seat is active, so ActivateSeat's own no-op guard leaves it; a slot that is not parked, or whose
                    // parked body bodies.reconnect's Fresh retired, gets ActivateSeat's fresh spawn.
                    if (
                        Host.Population.IsSeatParked(slot: join.Slot) &&
                        !Host.Population.TryResumeParkedSeat(
                            slot: join.Slot,
                            profile: profile,
                            mismatch: out _
                        )
                    ) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            RosterEcho: string.Empty,
                            Reason: $"slot {join.Slot} is parked by a different identity — it can only resume for the identity that disconnected, or reactivate once its park ends"
                        );
                    }
                    Host.Population.ActivateSeat(
                        slot: join.Slot,
                        profile: profile
                    );

                    // The freshly admitted (or resumed) body's own WorldBody instance postdates the last
                    // Install/construction-time resync, so it starts at the constructed default (Scale == One)
                    // until this catches it up from its registers — the same reason a reused slot never inherits
                    // a previous occupant's scale.
                    Host.Population.SyncBodyCells(definition: Host.Definition);
                    RevokeStaleEmbodiments(index: join.Slot);

                    StageOwnedState(
                        slot: join.Slot,
                        profile: profile
                    );

                    return new SessionReply(
                        Accepted: true,
                        AssignedIndex: (join.Slot + 1),
                        RosterEcho: string.Empty,
                        Reason: string.Empty
                    );
                }
            case SessionRequest.Leave leave:
                if (((uint)leave.Slot) >= Host.Population.LocalSeatCount) {
                    return new SessionReply(
                        Accepted: false,
                        AssignedIndex: -1,
                        RosterEcho: string.Empty,
                        Reason: $"slot {leave.Slot} out of range"
                    );
                }

                if (Allows(
                    principal: leave.Principal,
                    capability: WorldCapability.Drive,
                    subject: GrantSubject.Body(index: leave.Slot)
                ) is { IsAllowed: false } leaveVerdict) {
                    return new SessionReply(
                        Accepted: false,
                        AssignedIndex: -1,
                        RosterEcho: string.Empty,
                        Reason: $"{leave.Principal.Describe()} cannot leave slot {leave.Slot} ({leaveVerdict.DescribeDenial()})"
                    );
                }

                Host.Input.Reset(Principal.Seat(slot: leave.Slot));
                Host.Population.DeactivateSeat(
                    slot: leave.Slot,
                    tick: Host.NextInputTick
                );

                return new SessionReply(
                    Accepted: true,
                    AssignedIndex: (leave.Slot + 1),
                    RosterEcho: string.Empty,
                    Reason: string.Empty
                );
            case SessionRequest.SetIdentity setProfile: {
                    if (
                        (((uint)setProfile.Slot) >= Host.Population.LocalSeatCount) ||
                        (Host.Profiles.Find(name: setProfile.IdentityName) is not { } profile)
                    ) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            Reason: "slot or identity not found",
                            RosterEcho: string.Empty
                        );
                    }

                    if (Allows(
                        principal: setProfile.Principal,
                        capability: WorldCapability.Drive,
                        subject: GrantSubject.Body(index: setProfile.Slot)
                    ) is { IsAllowed: false } profileVerdict) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            RosterEcho: string.Empty,
                            Reason: $"{setProfile.Principal.Describe()} cannot set the profile of slot {setProfile.Slot} ({profileVerdict.DescribeDenial()})"
                        );
                    }

                    Host.Population.SetSeatProfile(
                        slot: setProfile.Slot,
                        profile: profile
                    );
                    StageOwnedState(
                        slot: setProfile.Slot,
                        profile: profile
                    );

                    return new SessionReply(
                        Accepted: true,
                        AssignedIndex: (setProfile.Slot + 1),
                        RosterEcho: string.Empty,
                        Reason: string.Empty
                    );
                }
            case SessionRequest.SetPopulation setPopulation: {
                    // A global census lever, not a per-slot one: gated the same way SetPopulationDefaults' document edit
                    // is (Mutate over the Population section) rather than a per-body Drive check.
                    if (Allows(
                        principal: setPopulation.Principal,
                        capability: WorldCapability.Mutate,
                        subject: GrantSubject.Section(section: WorldSection.Population)
                    ) is { IsAllowed: false } populationVerdict) {
                        return new SessionReply(
                            Accepted: false,
                            AssignedIndex: -1,
                            RosterEcho: string.Empty,
                            Reason: $"{setPopulation.Principal.Describe()} cannot mutate section:population ({populationVerdict.DescribeDenial()})"
                        );
                    }

                    var admitted = new List<WorldPeerEventEntry>();
                    var disconnected = new List<WorldPeerEventEntry>();
                    var applied = Host.Population.SetSimulatedCount(
                        count: setPopulation.Count,
                        admitted: admitted,
                        disconnected: disconnected
                    );

                    // The session request is the recorded input; re-executing it re-derives these events.
                    ApplyLifecycleEvents(
                        admitted: admitted,
                        disconnected: disconnected,
                        ordered: true,
                        input: false
                    );

                    return new SessionReply(
                        Accepted: true,
                        AssignedIndex: applied,
                        Reason: string.Empty,
                        RosterEcho: string.Empty
                    );
                }
            case SessionRequest.SetPeerSource setPeerSource:
                if (Allows(
                    principal: setPeerSource.Principal,
                    capability: WorldCapability.Mutate,
                    subject: GrantSubject.Section(section: WorldSection.Population)
                ) is { IsAllowed: false } peerSourceVerdict) {
                    return new SessionReply(
                        Accepted: false,
                        AssignedIndex: -1,
                        RosterEcho: string.Empty,
                        Reason: $"{setPeerSource.Principal.Describe()} cannot mutate section:population ({peerSourceVerdict.DescribeDenial()})"
                    );
                }

                if (!Host.Population.TrySetPeerSource(
                    source: setPeerSource.Source,
                    refusal: out var peerSourceRefusal
                )) {
                    return new SessionReply(
                        Accepted: false,
                        AssignedIndex: -1,
                        Reason: peerSourceRefusal,
                        RosterEcho: string.Empty
                    );
                }

                return new SessionReply(
                    Accepted: true,
                    AssignedIndex: -1,
                    Reason: string.Empty,
                    RosterEcho: string.Empty
                );
            case SessionRequest.RememberPreferredController rememberPreferred:
                if (Host.Profiles.Find(name: rememberPreferred.IdentityName) is not { } rememberedIdentity) {
                    return new SessionReply(
                        Accepted: false,
                        AssignedIndex: -1,
                        RosterEcho: string.Empty,
                        Reason: $"identity '{rememberPreferred.IdentityName}' not found"
                    );
                }

                Host.Profiles.RememberPreferredController(
                    device: rememberPreferred.Device,
                    profile: rememberedIdentity
                );

                return new SessionReply(
                    Accepted: true,
                    AssignedIndex: -1,
                    Reason: string.Empty,
                    RosterEcho: string.Empty
                );
            default:
                return new SessionReply(
                    Accepted: false,
                    AssignedIndex: -1,
                    Reason: "unknown session request",
                    RosterEcho: string.Empty
                );
        }
    }
    /// <summary>Applies a live session lever — the same shape as <see cref="WorldServer.ApplyComposition"/> one section over:
    /// checked against <see cref="WorldCapability.Mutate"/> over the section the lever folds into, then pushed to the
    /// client to write onto its presentation service. Synchronous at submit (like a command), never journaled, and
    /// never a <see cref="WorldMutation"/> — a slider must not mint an undo entry, and "live now, document owns boot"
    /// is the asymmetry a lever exists for.</summary>
    /// <remarks>Writing the injected presentation service directly, bypassing this method, skips the grant check
    /// below and lets an ungranted caller move — and persist through <c>world.save</c> — a knob in a section it
    /// holds no grant over.</remarks>
    /// <param name="lever">The lever write.</param>
    /// <param name="principal">The acting identity the lever is checked against.</param>
    /// <param name="connectionId">The submitting envelope's connection id (see <see cref="WorldEditEcho.ConnectionId"/>);
    /// defaults to the local connection for a direct caller with no originating envelope.</param>
    /// <param name="correlationId">The submitting envelope's correlation id; defaults to none.</param>
    internal void ApplySessionLever(WorldSessionLever lever, Principal principal, int connectionId = SubmissionEnvelope.LocalConnectionId, long correlationId = 0) {
        if (Allows(
            principal: principal,
            capability: WorldCapability.Mutate,
            subject: GrantSubject.Section(section: lever.Section)
        ) is { IsAllowed: false } verdict) {
            Host.Document.DenyGrantTable(
                denial: $"{principal.Describe()} cannot mutate section:{lever.Section.ToString().ToLowerInvariant()} ({verdict.DescribeDenial()}) — {lever.Name} lever dropped",
                connectionId: connectionId,
                correlationId: correlationId
            );

            return;
        }

        Host.Output.DeliverSessionLever(lever: lever);
    }
}
