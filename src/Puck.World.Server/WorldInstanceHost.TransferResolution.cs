using Puck.Abstractions;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldInstanceHost {
    private HashSet<string>? m_closedTransferInventory;

    /// <summary>Restricts transfer destinations to this fixed set of colocated rows. Install before activation;
    /// remote authorities and dynamically spawned destinations are outside the rewind boundary.</summary>
    public void ConstrainTransferInventory(IEnumerable<string> names) {
        if (
            (m_closedTransferInventory is not null) ||
            (m_instances.Count != 0)
        ) { throw new InvalidOperationException(message: "transfer inventory must be installed once before activation"); }
        m_closedTransferInventory = new(
            collection: names,
            comparer: StringComparer.Ordinal
        );
        if (m_closedTransferInventory.Count == 0) {
            throw new ArgumentException(
            message: "transfer inventory cannot be empty",
            paramName: nameof(names)
        );
        }
    }

    private void ReconcileInDoubtTransfers() {
        for (var index = 0; (index < m_inDoubtTransfers.Count);) {
            var pending = m_inDoubtTransfers[index];

            // A row frozen for retirement answers no authority operation: its own departures in doubt wait for the
            // activation that replaces it, whose image carries them.
            if (m_instances.TryGetValue(key: pending.Transfer.SourceInstance, value: out var frozen) && frozen.Server.IsRetiring) {
                index++;
                continue;
            }
            // A settled crossing whose unlanded members could not be restored owes their restoration alone.
            if (pending.RestoreOnly) {
                if (
                    m_instances.TryGetValue(key: pending.Transfer.SourceInstance, value: out var restoring) &&
                    RestoreDetachedMembers(commits: pending.CommitMembers, members: pending.Landed, source: restoring, transferId: pending.Transfer.TransferId)
                ) {
                    m_inDoubtTransfers.RemoveAt(index: index);
                } else {
                    index++;
                }
                continue;
            }
            // A destination frozen for retirement is asked nothing: the activation that replaces it answers.
            if (!TryBindRecoveryDestination(pending: ref pending) || (pending.TargetAuthority?.Local?.Server.IsRetiring == true)) {
                index++;
                continue;
            }
            m_inDoubtTransfers[index] = pending;
            var targetAuthority = pending.TargetAuthority!.Value;
            var transfer = pending.Transfer;

            // A departure in flight: the destination is neither asked nor committed to until the record settles. A durable
            // one carries on below, where the live lease takes the commit; any other returns the cohort, as a departure
            // the log refused at once does.
            if (pending.Departure is { } departing) {
                if (!departing.IsSettled) {
                    index++;
                    continue;
                }
                pending.Departure = null;
                if (
                    (departing.Outcome != WorldCrossingDurability.Durable) &&
                    m_instances.TryGetValue(key: transfer.SourceInstance, value: out var returning)
                ) {
                    m_inDoubtTransfers.RemoveAt(index: index);
                    AbortDeparture(
                        abortReason: $"'{transfer.SourceInstance}' could not make its departure durable ({departing.Reason})",
                        departed: false,
                        departure: pending,
                        source: returning,
                        transfer: in transfer
                    );
                    continue;
                }
            }

            try {
                // Every step below may answer "not yet". Leaving the entry exactly where it is and re-asking at the
                // next drain is the whole reconciliation loop already does for an unresolved status. The destination is
                // asked even after it answered Committed once: a settlement that did not land is recorded from the
                // answer of the drain that records it, so what this source settles is a function of its records and
                // the destination's word. A prior confirmed commit still fences restoration.
                var status = WorldTransferStatus.Committed;
                // What the destination said when it answered the commit with anything but a commit, for the narration
                // of the cohort's return.
                var refused = string.Empty;

                if (pending.CommitAnswer is { } commit) {
                    if (!commit.IsCompleted) { index++; continue; }
                    pending = pending with { CommitAnswer = null };
                    m_inDoubtTransfers[index] = pending;
                    if (!commit.IsCompletedSuccessfully || commit.Result.Step != WorldTransferStep.Answered) { index++; continue; }
                    status = commit.Result.Status;
                    refused = commit.Result.Reason;
                    if (status == WorldTransferStatus.Uncertain) { index++; continue; }
                } else if (
                    !targetAuthority.TryStatus(
                    sourceAuthority: pending.SourceAuthority,
                    transferId: pending.Transfer.TransferId,
                    status: out status
                )
                ) {
                    index++;
                    continue;
                }

                if (status == WorldTransferStatus.Reserved) {
                    if (
                        pending.RollbackOnly ||
                        (
                        m_instances.TryGetValue(
                        key: pending.Transfer.SourceInstance,
                        value: out var source
                    ) &&
                        ((source.Server.NextInputTick - 1UL) >= pending.SourceDeadlineTick)
                    )
                    ) {
                        targetAuthority.Abort(
                            sourceAuthority: pending.SourceAuthority,
                            transferId: pending.Transfer.TransferId
                        );

                        if (!targetAuthority.TryStatus(
                            sourceAuthority: pending.SourceAuthority,
                            transferId: pending.Transfer.TransferId,
                            status: out status
                        )) {
                            index++;
                            continue;
                        }
                    } else {
                        var answer = targetAuthority.CommitAsync(pending.SourceAuthority, transfer.TransferId, pending.CommitMembers);
                        if (!answer.IsCompleted) {
                            m_inDoubtTransfers[index] = pending with { CommitAnswer = answer };
                            index++;
                            continue;
                        }
                        if (!answer.IsCompletedSuccessfully) { index++; continue; }
                        var (step, verdict, answered) = answer.Result;

                        refused = answered;
                        if (
                            (step == WorldTransferStep.Answered) &&
                            (verdict == WorldTransferStatus.Committed)
                        ) {
                            status = WorldTransferStatus.Committed;
                        } else if (!targetAuthority.TryStatus(
                            sourceAuthority: pending.SourceAuthority,
                            transferId: pending.Transfer.TransferId,
                            status: out status
                        )) {
                            index++;
                            continue;
                        }
                    }
                }

                // The destination cannot yet say whether its arrival record is durable, so this source neither
                // completes nor returns the cohort; the destination's recovery from its own log decides.
                if (status == WorldTransferStatus.Uncertain) {
                    index++;
                    continue;
                }
                if (status == WorldTransferStatus.Committed) {
                    if (pending.RollbackOnly) {
                        // A contradictory peer verdict cannot authorize another body or crash unrelated worlds.
                        // Keep recovery and report once; only an eventual consistent non-commit may restore it.
                        if (!pending.ConflictingCommitReported) {
                            if (m_narration.HasNarrationSink) {
                                m_narration.Narrate(
                                    channel: "world.transfer",
                                    text: $"[world.transfer: transfer={transfer.TransferId} inconsistent destination status — commit reported after confirmed rollback; recovery retained]"
                                );
                            }
                            m_inDoubtTransfers[index] = pending with { ConflictingCommitReported = true };
                        }
                        index++;
                        continue;
                    }
                    if (!pending.CommitConfirmed) {
                        pending = pending with { CommitConfirmed = true };
                        m_inDoubtTransfers[index] = pending;
                    }
                    if (!TryPublishCommittedTransfer(pending: pending)) { index++; continue; }
                    m_inDoubtTransfers.RemoveAt(index: index);
                    CompleteCommittedTransfer(pending: pending);
                    continue;
                }

                if ((status == WorldTransferStatus.Missing) && pending.CommitConfirmed) {
                    // A committed arrival is monotone. A peer losing or contradicting its record cannot
                    // authorize restoring the source's image; preserve the departure until it can settle.
                    if (!pending.ConflictingCommitReported) {
                        if (m_narration.HasNarrationSink) {
                            m_narration.Narrate(
                                channel: "world.transfer",
                                text: $"[world.transfer: transfer={transfer.TransferId} inconsistent destination status — missing reported after confirmed commit; recovery retained]"
                            );
                        }
                        m_inDoubtTransfers[index] = pending with { ConflictingCommitReported = true };
                    }
                    index++;
                    continue;
                }
                // The destination holds nothing of this source's session and never will under what it sent: terminal for
                // the cohort, a confirmed commit included, since it is the destination's own word that no traveler of
                // the session remains there. The cohort comes home as a refused one does.
                var ended = (status == WorldTransferStatus.Ended);

                if ((status == WorldTransferStatus.Missing) || ended) {
                    if (!m_instances.TryGetValue(
                        key: pending.Transfer.SourceInstance,
                        value: out var source
                    )) {
                        index++;
                        continue;
                    }

                    // Once any member can return, never retry the cohort commit—even after a checkpoint.
                    pending = pending with { RollbackOnly = true, CommitConfirmed = (pending.CommitConfirmed && !ended) };
                    m_inDoubtTransfers[index] = pending;

                    var retired = InstallRetired(commits: pending.CommitMembers, landed: [], source: source);
                    var kept = Enumerable.Range(start: 0, count: pending.CommitMembers.Count).Where(predicate: ordinal => !retired.Contains(value: MemberIdAt(commits: pending.CommitMembers, ordinal: ordinal))).ToArray();
                    var rollingBack = pending;

                    if (!TrySettle(arrived: false, pending: pending, retired: retired)) {
                        index++;
                        continue;
                    }

                    m_inDoubtTransfers.RemoveAt(index: index);
                    if (!RestoreOrRetain(
                        commits: [.. kept.Select(selector: ordinal => rollingBack.CommitMembers[ordinal])],
                        // A traveler an ended entry held comes back two ownership epochs on: past the handoff the
                        // destination may have consumed and the return it never made, so its next entry is never taken
                        // for the traveler that entry held.
                        members: [.. kept.Select(selector: ordinal => (ended
                            ? rollingBack.Landed[ordinal] with { Mobility = rollingBack.Landed[ordinal].Mobility.Advance().Advance() }
                            : rollingBack.Landed[ordinal]))],
                        pending: pending,
                        source: source
                    )) {
                        continue;
                    }
                    if (ended) {
                        // A publication that settled nothing may already have pointed a seat at the destination.
                        foreach (var member in rollingBack.Landed) {
                            for (var followed = 0; (followed < m_seats.SeatCount); followed++) {
                                if ((member.FollowedSeatMask & (1 << followed)) != 0) { ReturnSeatHome(seat: false, slot: followed); }
                            }
                        }
                    }
                    if (m_narration.HasNarrationSink) {
                        m_narration.Narrate(
                            channel: "world.transfer",
                            text: $"[world.transfer: transfer={pending.Transfer.TransferId} RESOLVED {(ended ? "ended" : "absent")} at '{pending.TargetName}'{((refused.Length > 0) ? $" ({refused})" : string.Empty)} — every member restored to '{pending.Transfer.SourceInstance}' from retained recovery state]"
                        );
                    }
                    if (pending.Spawned) { ReapIfEmpty(name: pending.TargetName); }
                    NoteTransferOutcome(
                        transfer: in transfer,
                        sourceName: pending.Transfer.SourceInstance,
                        target: pending.TargetAuthority,
                        outcome: (ended ? "aborted:in-doubt-resolved-ended" : "aborted:in-doubt-resolved-missing")
                    );
                    CloseAdjacencyAfterRefusal(
                        transfer: in transfer,
                        reason: $"'{pending.TargetName}' has no record of the reservation this crossing was committed against"
                    );
                    RetryRemoteJoin(members: rollingBack.Landed);
                    continue;
                }
            } catch (Exception exception) when ((exception is IOException or System.Net.Sockets.SocketException or OperationCanceledException)) {
                // Still ambiguous. Keep the exact recovery and commit records; the next fixed-point drain retries.
            }

            index++;
        }
    }
    // Resolves this scan's hits, coalesces identical mappings, and enqueues one transfer per group. The order list
    // preserves first-seen scan order, keeping transfer and generation ids independent of dictionary enumeration.
    private void ResolveAndEnqueueCoalescedTransfers(WorldInstance instance, List<PortalEdgeHit> hits) {
        var groups = new Dictionary<CoalescedPortalGroupKey, CoalescedPortalGroup>();
        var order = new List<CoalescedPortalGroupKey>();
        Dictionary<OriginReturnKey, OriginReturn>? returns = null;
        var returnOrder = new List<OriginReturnKey>();

        foreach (var scanned in hits) {
            var hit = scanned;
            // A door on its self route steps the traveller back out of itself, and so does a door whose destination
            // refused this traveller under OnRefused Mirror, until it stands clear (the portal observation's hold,
            // WorldBoundaryScan.ObservePortals). A routed door whose destination does not resolve does what its
            // OnRefused says: mirrors, or lets the traveller pass.
            var routed = (hit.Face.Routes is not null);

            if (hit.Mirrored || string.Equals(a: hit.Portal.Destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal)) {
                ApplySelfCrossing(border: $"{hit.Placement.Id}/{hit.Face.Face}", frame: hit.Frame, seat: hit.Seat, source: instance);

                continue;
            }
            // An origin door sets the traveller back out of the door it last came through, in the world it left, on this
            // host or another; one whose way back leads nowhere this host runs or can reach takes the door's fallback,
            // or is refused by name.
            if (hit.Portal.ReturnsToOrigin) {
                if (TryResolveOrigin(instance: instance, seat: hit.Seat, origin: out var origin, endpoint: out var endpoint, reason: out var originReason, target: out var target)) {
                    var party = (((hit.Portal.Travel ?? instance.Server.Definition.Portals?.PortalDefaults.Travel ?? WorldPortalTravel.Body) == WorldPortalTravel.Party) && (hit.Seat < instance.Server.Population.LocalSeatCount));
                    var returnKey = new OriginReturnKey(Target: (target?.Name ?? OriginAddress(authority: origin.Authority, endpoint: endpoint!)), Door: origin.Door, PlacementId: hit.Placement.Id, Face: hit.Face.Face);

                    returns ??= [];
                    if (!returns.TryGetValue(key: returnKey, value: out var way)) {
                        returns[returnKey] = way = new OriginReturn(hit: hit, origin: origin, endpoint: endpoint, target: target);
                        returnOrder.Add(item: returnKey);
                    }
                    way.Party |= party;
                    if (party) {
                        way.Slots.UnionWith(other: ActiveLocalSeats(server: instance.Server));
                    } else {
                        _ = way.Slots.Add(item: hit.Seat);
                    }

                    continue;
                }
                if (hit.Portal.FallbackDoor() is { } fallbackDoor) {
                    if (instance.Server.Output.HasNarrationSink) {
                        instance.Server.Output.Narrate(
                            channel: "world.portal",
                            text: $"[world.portal: '{instance.Name}'/{hit.Placement.Id}/{hit.Face.Face} sends {TravellerName(index: hit.Seat, localSeatCount: instance.Server.Population.LocalSeatCount)} to its fallback '{fallbackDoor.Destination}' ({originReason})]"
                        );
                    }
                    hit = hit with { Portal = fallbackDoor };
                } else {
                    if (instance.Server.Output.HasNarrationSink) {
                        instance.Server.Output.Narrate(
                            channel: "world.portal",
                            text: $"[world.portal: '{instance.Name}'/{hit.Placement.Id}/{hit.Face.Face} refused {TravellerName(index: hit.Seat, localSeatCount: instance.Server.Population.LocalSeatCount)} ({originReason}, and the door names no fallback)]"
                        );
                    }
                    if (hit.Portal.OnRefused == WorldPortalRefusal.Mirror) {
                        ApplySelfCrossing(border: $"{hit.Placement.Id}/{hit.Face.Face}", frame: hit.Frame, seat: hit.Seat, source: instance);
                    }

                    continue;
                }
            }

            if (WorldDefinitionRows.FindDestination(
                destinations: instance.Server.Definition.Destinations,
                name: hit.Portal.Destination
            ) is not { } destination) {
                if (routed) {
                    if (hit.Portal.OnRefused == WorldPortalRefusal.Mirror) {
                        ApplySelfCrossing(border: $"{hit.Placement.Id}/{hit.Face.Face}", frame: hit.Frame, seat: hit.Seat, source: instance);
                    }

                    continue;
                }
                if (instance.Server.Output.HasNarrationSink) {
                    instance.Server.Output.Narrate(
                        channel: "world.portal",
                        text: $"[world.portal: '{instance.Name}'/{hit.Placement.Id}/{hit.Face.Face} refused (destination '{hit.Portal.Destination}' names no destinations row)]"
                    );
                }

                continue;
            }

            if (WorldDefinitionRows.FindReference(
                references: instance.Server.Definition.References,
                name: destination.Reference
            ) is not { } reference) {
                if (instance.Server.Output.HasNarrationSink) {
                    instance.Server.Output.Narrate(
                        channel: "world.portal",
                        text: $"[world.portal: '{instance.Name}'/{hit.Placement.Id}/{hit.Face.Face} refused (destination '{hit.Portal.Destination}' names references row '{destination.Reference}', which does not exist)]"
                    );
                }

                continue;
            }

            // Mirrors WorldPlacementCommandModule.DescribePortals' own resolution order exactly: the facet's own
            // travel, else the document's portals.portalDefaults.travel, else 'body' when the world declares no
            // portals section.
            var defaultTravel = (instance.Server.Definition.Portals?.PortalDefaults.Travel ?? WorldPortalTravel.Body);
            var travel = (hit.Portal.Travel ?? defaultTravel);
            var scope = ((travel == WorldPortalTravel.Party)
                ? TransferScope.Party
                : TransferScope.Body
            );
            var portalDefaults = (instance.Server.Definition.Portals?.PortalDefaults ?? new WorldPortalDefaults(Travel: WorldPortalTravel.Body));

            // This hit's own candidate cohort — the source instance's whole active local-seat set for a
            // `party` door a local seat enters, or just the entering body otherwise: a traveller that is no local seat
            // belongs to no local party. Read live, not cached.
            var cohortSlots = (((scope == TransferScope.Party) && (hit.Seat < instance.Server.Population.LocalSeatCount))
                ? ActiveLocalSeats(server: instance.Server)
                : [hit.Seat]
            );
            var cohort = BuildCohort(
                server: instance.Server,
                slots: cohortSlots
            );

            if (!m_resolver.TryDeriveScopeKey(
                sourceDefinition: instance.Server.Definition,
                destination: destination,
                cohort: cohort,
                scopeKey: out var scopeKey,
                reason: out var scopeReason
            )) {
                if (instance.Server.Output.HasNarrationSink) {
                    instance.Server.Output.Narrate(
                        channel: "world.portal",
                        text: $"[world.portal: '{instance.Name}'/{hit.Placement.Id}/{hit.Face.Face} refused (destination '{hit.Portal.Destination}' — {scopeReason})]"
                    );
                }

                continue;
            }

            var key = new CoalescedPortalGroupKey(
                DestinationName: destination.Name.Value,
                ScopeKey: scopeKey,
                SourcePlacementId: hit.Placement.Id,
                SourceFace: hit.Face.Face,
                Arrival: hit.Portal.Arrival,
                Counterpart: hit.Portal.Counterpart
            );

            if (!groups.TryGetValue(
                key: key,
                value: out var group
            )) {
                group = new CoalescedPortalGroup {
                    Arrival = hit.Portal.Arrival,
                    Border = $"{hit.Placement.Id}/{hit.Face.Face}",
                    BorderCapacity = hit.Portal.Capacity,
                    Counterpart = hit.Portal.Counterpart,
                    Destination = destination,
                    FullPolicy = portalDefaults.Full,
                    FullRetries = portalDefaults.FullRetries,
                    OnRefused = hit.Portal.OnRefused,
                    HoldSeconds = portalDefaults.HoldSeconds,
                    PartyAllOrNothing = portalDefaults.PartyAllOrNothing,
                    ReferenceDocument = reference.NeighbourKey,
                    Scope = scope,
                    SourceFrame = hit.Frame,
                    Travel = travel,
                };
                groups[key] = group;
                order.Add(item: key);
            } else if (
                (scope == TransferScope.Party) &&
                (group.Scope != TransferScope.Party)
            ) {
                // A party-travel hit widens an already-open body-travel group's own reported scope — the merged
                // cohort below is what ApplyTransfer actually moves either way (it prefers FrozenCohortSlots over
                // Scope whenever both are present), so this only affects what the enqueue echo/verb narrates.
                group.Scope = TransferScope.Party;
            }

            foreach (var slot in cohortSlots) {
                group.Slots.Add(item: slot);
            }

            group.Descriptions.Add(item: $"{hit.Placement.Id}/{hit.Face.Face} {TravellerName(index: hit.Seat, localSeatCount: instance.Server.Population.LocalSeatCount)}");
        }

        foreach (var key in order) {
            EnqueueCoalescedGroup(
                instance: instance,
                group: groups[key]
            );
        }
        foreach (var key in returnOrder) {
            EnqueueOriginReturn(
                instance: instance,
                way: returns![key]
            );
        }
    }
    // The world a traveller's way back leads to and the door it steps out of there: the last door it came through, in the
    // authority it left, whether that authority runs in this host or is reached at an endpoint this world vouches for;
    // else the first, the door it left its home world by, so a traveller whose last world is gone goes home rather than
    // nowhere. A traveller that came by no door, or neither of whose worlds this host runs or can reach, has none, and the
    // reason names which. A remote origin is only addressed here: whether it answers, and whether it takes the traveller
    // back, is its reservation's to decide, and a refusal for good takes the door's fallback (ReturnRefusedPortalCrossing).
    //
    // The one door a way back to another host is dialled through: the endpoint comes from this world's own admission rows
    // (WorldAdmissionEntry.ReachedAt), never from the traveller's record, which a peer may have forged. The authority
    // answering there must still prove the recorded namespace at the handshake (TryOpenRemoteAuthority).
    private bool TryResolveOrigin(WorldInstance instance, int seat, out WorldTravelOrigin origin, out string? endpoint, out WorldInstance? target, out string reason) {
        origin = default;
        endpoint = null;
        target = null;

        // Read where the portal scan reads the population: between ticks, on the host's wave.
        if (instance.Server.Population.CurrentMobility(index: seat)?.Origins is not { Doors: { Count: > 0 } doors }) {
            reason = "it came through no door";

            return false;
        }

        reason = string.Empty;

        for (var attempt = 0; (attempt < Math.Min(val1: doors.Count, val2: 2)); attempt++) {
            var door = ((attempt == 0) ? doors[(doors.Count - 1)] : doors[0]);
            var matches = 0;

            foreach (var name in Names) {
                var candidate = m_instances[name];

                if (
                    !ReferenceEquals(objA: candidate, objB: instance) &&
                    !candidate.Server.IsRetiring &&
                    string.Equals(a: candidate.Server.AuthorityIdentity, b: door.Authority, comparisonType: StringComparison.Ordinal)
                ) {
                    target ??= candidate;
                    matches++;
                }
            }
            if (matches == 1) {
                origin = door;

                return true;
            }

            target = null;
            if ((matches == 0) && (WorldAdmissionEntry.ReachedAt(authority: door.Authority, rows: instance.Server.Definition.Admission) is { } vouched)) {
                origin = door;
                endpoint = vouched;

                return true;
            }
            reason += ((reason.Length == 0) ? "" : "; ") + ((matches == 0)
                ? $"'{door.Authority}' (through '{door.Door}') does not run in this host, and no admission row here vouches for an endpoint it is reached at"
                : $"{matches} running instances answer as '{door.Authority}', so which it left is ambiguous");
        }

        return false;
    }
    // Queues one origin door's returns to one origin: every traveller whose way back leads through the same door of the
    // same world, as one transfer onto that world, mapped out of the door it came through. A world this host runs is
    // reached as the running instance; one on another host at the endpoint TryResolveOrigin vouched for, through the same
    // reservation and commit every remote destination takes.
    private void EnqueueOriginReturn(WorldInstance instance, OriginReturn way) {
        var hit = way.Hit;
        var door = way.Origin;
        var slots = way.Slots.ToArray();

        if (slots.Any(HeldCrossingSeats(instance).ContainsKey)) { return; }

        var defaults = (instance.Server.Definition.Portals?.PortalDefaults ?? new WorldPortalDefaults(Travel: WorldPortalTravel.Body));
        // A remote origin is held under its address, a name no instance this host runs can take.
        var destination = ((way.Target is { } running)
            ? TransferDestination.Existing(name: running.Name)
            : TransferDestination.Remote(
                authority: way.Endpoint!,
                authorityNamespace: door.Authority,
                documentPath: null,
                name: OriginAddress(authority: door.Authority, endpoint: way.Endpoint!)
            ));
        var transferId = EnqueuePending(
            sourceInstance: instance.Name,
            scope: (way.Party ? TransferScope.Party : TransferScope.Body),
            sourceSlot: slots[0],
            destination: destination,
            actingPrincipal: TravelPrincipal(
                server: instance.Server,
                slot: slots[0]
            ),
            resolvedDestinationRow: null,
            frozenCohortSlots: slots,
            frozenScopeKey: null,
            frozenGenerationId: null,
            testForceJoinRefusalOrdinal: null,
            arrival: WorldPortalArrival.Mapped,
            counterpart: door.Door,
            adjacencyCounterpart: null,
            sourceCrossingPoint: default,
            sourceFrame: hit.Frame,
            continuum: null,
            holdSeconds: defaults.HoldSeconds,
            fullPolicy: defaults.Full,
            fullRetries: defaults.FullRetries,
            onRefused: hit.Portal.OnRefused,
            partyAllOrNothing: defaults.PartyAllOrNothing,
            borderCapacity: hit.Portal.Capacity,
            border: $"{hit.Placement.Id}/{hit.Face.Face}",
            posed: null,
            origin: hit
        );

        if (m_narration.HasNarrationSink) {
            m_narration.Narrate(
                stream: WorldNarrationStream.Output,
                channel: "world.portal",
                text: $"[world.portal: '{instance.Name}' {hit.Placement.Id}/{hit.Face.Face} entered -> queued transfer={transferId} back the way it came to '{way.Target?.Name ?? OriginAddress(authority: door.Authority, endpoint: way.Endpoint!)}' out of '{door.Door}' (arrival={WorldDestinationTokens.ArrivalToken(arrival: WorldPortalArrival.Mapped)} cohort=[{string.Join(separator: ",", values: slots.Select(selector: static slot => (slot + 1)))}])]"
            );
        }
    }
    // The name a remote origin is held under: its namespace at its vouched endpoint.
    private static string OriginAddress(string authority, string endpoint) => $"{authority}@{endpoint}";
    // One origin door's returns to one origin, keyed so travellers through the same door who came the same way go
    // together: the running instance's name, or the remote authority's address.
    private readonly record struct OriginReturnKey(string Target, string Door, string PlacementId, string Face);
    // The travellers one origin return carries, the first hit that found them, whose frame they cross by, the door they
    // go back through, and the instance it leads to, or null for an origin on another host, which is dialled at the
    // vouched endpoint.
    private sealed class OriginReturn(PortalEdgeHit hit, WorldTravelOrigin origin, string? endpoint, WorldInstance? target) {
        public PortalEdgeHit Hit { get; } = hit;
        public WorldTravelOrigin Origin { get; } = origin;
        public string? Endpoint { get; } = endpoint;
        public WorldInstance? Target { get; } = target;
        public bool Party { get; set; }
        public SortedSet<int> Slots { get; } = [];
    }
    // The shared "reuse-if-running, else start" resolution both TransferLifetime.Persistent and .Resolved use — the
    // ONLY difference between them is whether the retention rule is fixed (Persistent, always retained) or carried
    // per-call (Resolved, from the resolver's own destination durability). Extracted so the name-collision fence
    // below is written, and kept correct, exactly once.
    private bool ResolveByStableName(string name, string documentPath, bool retain, out WorldInstance? resolved, out string resolvedName, out bool spawned, out string reason, PreparedInstanceDocument? prepared = null) {
        resolvedName = name;

        if (m_instances.TryGetValue(
            key: resolvedName,
            value: out resolved
        )) {
            spawned = false;

            // A name-collision fence: a stable-named destination reuses an already-running instance by name
            // alone, so this verifies it was started from the same document — two doors authoring the
            // identical name against different reference documents would otherwise silently route a
            // traveler into whichever world happened to claim the name first. Resolve both sides through
            // the same probe TryStart itself uses (rooted, or relative to the current directory), so a
            // spelling difference alone never false-refuses.
            if (
                !TryResolveDocument(
                path: documentPath,
                resolved: out var expectedPath
            ) ||
                !AnswersForDocument(
                canonicalDocumentPath: expectedPath,
                instance: resolved
            )
            ) {
                reason = $"'{resolvedName}' is already running from '{resolved.SourcePath}', not the document this destination names ('{documentPath}') — a stable-named destination must resolve the same document everywhere it is authored";
                resolved = null;

                return false;
            }

            // Reached by name — from this point on it is retained (if `retain`) even if it happens to be empty right
            // now (e.g. it was only ever started, never yet joined).
            if (retain) {
                m_retainedInstances.Add(item: resolvedName);
            }

            reason = string.Empty;

            return true;
        }

        if (!TryStartCore(
            instance: out resolved,
            name: resolvedName,
            path: documentPath,
            prepared: prepared,
            reason: out reason
        )) {
            spawned = false;

            return false;
        }

        spawned = true;

        if (retain) {
            m_retainedInstances.Add(item: resolvedName);
        }

        return true;
    }
    // Reuse-if-running exactly like Persistent (only the retention rule differs — see
    // TransferDestination.Resolved) unless the resolver-minted name is no longer running. Reaching TryStart
    // under that stale name directly, the way the Persistent path always has, would restart an instance
    // behind the resolver's own back: whatever TryRetire call retired the original already cleared
    // WorldSessionResolver's cache entry via NotifyInstanceRetired, so a blind restart would make one live
    // again with the resolver never told, and the next traveler's resolve would mint a second, different
    // generation for what should be one scoped session. Re-resolving through the resolver instead — using
    // the frozen cohort's still-active members against the frozen destination row — keeps cache and reality
    // from diverging.
    private bool ResolveTransferDestination(in PendingTransfer transfer, WorldInstance source, out WorldInstance? resolved, out string resolvedName, out bool spawned, out string reason) {
        var destination = transfer.Destination;

        if (m_instances.ContainsKey(key: destination.Name!)) {
            return ResolveByStableName(
                name: destination.Name!,
                documentPath: destination.DocumentPath!,
                retain: destination.Retain,
                resolved: out resolved,
                resolvedName: out resolvedName,
                spawned: out spawned,
                reason: out reason
            );
        }

        if (
            (transfer.ResolvedDestinationRow is not { } destinationRow) ||
            (transfer.FrozenCohortSlots is not { } frozenSlots)
        ) {
            // Unreachable for a genuine Resolved-lifetime transfer — EnqueueCoalescedGroup, the only minter of this
            // lifetime, always populates both. Falls back to the ordinary reuse-if-running/else-start path rather
            // than throwing if that invariant is ever violated.
            resolved = null;
            resolvedName = string.Empty;
            spawned = false;
            reason = $"'{destination.Name}' carries no frozen resolution context to re-resolve through — refused rather than restarting it blind";

            return false;
        }

        var liveCohort = LiveCohortForFrozenSlots(
            server: source.Server,
            frozenSlots: frozenSlots
        );

        if (liveCohort.Count == 0) {
            resolved = null;
            resolvedName = string.Empty;
            spawned = false;
            reason = $"'{destination.Name}' is no longer running, and no frozen cohort member is still active in '{source.Name}' to re-resolve it through";

            return false;
        }

        if (!m_resolver.TryResolve(
            sourceDefinition: source.Server.Definition,
            destination: destinationRow,
            referencedDocument: CanonicalDocumentIdentity(documentPath: destination.DocumentPath!),
            cohort: liveCohort,
            resolved: out var reResolved,
            reason: out var resolveReason
        )) {
            resolved = null;
            resolvedName = string.Empty;
            spawned = false;
            reason = $"'{destination.Name}' is no longer running, and re-resolving it failed ({resolveReason})";

            return false;
        }

        return ResolveByStableName(
            name: reResolved.InstanceName,
            documentPath: destination.DocumentPath!,
            retain: destination.Retain,
            resolved: out resolved,
            resolvedName: out resolvedName,
            spawned: out spawned,
            reason: out reason
        );
    }
    private static bool AnswersForDocument(WorldInstance instance, string canonicalDocumentPath) {
        if (!instance.TryResolveCanonicalSourcePath(resolved: out var actualPath)) {
            return false;
        }
        if (string.Equals(
            a: canonicalDocumentPath,
            b: actualPath,
            comparisonType: PuckPaths.Comparison
        )) {
            return true;
        }
        if (
            !string.Equals(
                a: WorldDocumentPaths.DirectoryOf(documentPath: canonicalDocumentPath),
                b: WorldDocumentPaths.DirectoryOf(documentPath: actualPath),
                comparisonType: PuckPaths.Comparison
            ) ||
            (instance.Server.Definition.DocumentId is not { Length: > 0 } documentId)
        ) {
            return false;
        }

        var carrier = Path.GetFileName(path: canonicalDocumentPath);

        return (WorldDocumentName.IsSourceFile(path: carrier) || WorldDocumentName.IsDocumentFile(path: carrier)) &&
            string.Equals(
                a: WorldDocumentName.OfCarrierFile(path: carrier),
                b: documentId,
                comparisonType: StringComparison.Ordinal
            );
    }

    // The "return means home" origin scan: every running instance's own resolved document path against the
    // destination's, through the same WorldFileOrigin.TryResolveCanonicalPath probes ResolveByStableName's name-collision
    // fence already uses, so a spelling difference alone never false-refuses or false-matches. When no running
    // instance carries the exact canonical path, a staged delta in the same directory whose composed definition holds
    // the target document's id (such as a benchmark pair's basis delta over the world's entry) answers for it. Names
    // order (ordinal) for determinism; a stopped instance is invisible by construction (removed from m_instances by
    // TryRetire already). Two or more matches is reported ambiguous rather than adopting one arbitrarily.
    private bool TryFindRunningInstanceByOrigin(string documentPath, out string matchedName, out IReadOnlyList<string>? ambiguous) {
        matchedName = string.Empty;
        ambiguous = null;

        if (!TryResolveDocument(
            path: documentPath,
            resolved: out var targetPath
        )) {
            return false;
        }

        var names = Names;
        // A direct match takes precedence over an instance answering through its document.
        // Only an ambiguous origin needs a collection of names for the error.
        for (var pass = 0; pass < 2; pass++) {
            List<string>? matches = null;
            string? first = null;
            for (var i = 0; i < names.Count; i++) {
                var name = names[i];
                var instance = m_instances[name];
                var found = pass == 0
                    ? instance.TryResolveCanonicalSourcePath(out var candidate) && string.Equals(targetPath, candidate, PuckPaths.Comparison)
                    : AnswersForDocument(canonicalDocumentPath: targetPath, instance: instance);
                if (!found) { continue; }
                if (first is null) { first = name; }
                else { (matches ??= [first]).Add(name); }
            }
            if (matches is not null) { ambiguous = matches; return false; }
            if (first is not null) { matchedName = first; return true; }
        }
        return false;
    }
    // Resolves (spawning or starting as needed) a queued transfer's destination — the one place a
    // TransferDestination becomes a live WorldInstance, so a party's whole member set shares this single
    // resolution (a Fresh destination mints its name once here, not once per member). `spawned` is true
    // only when this call started a brand-new instance (Fresh always; Persistent only when it was not
    // already running) — ApplyTransfer reads it to decide whether an empty destination is worth reaping
    // when every member's join fails. `source` is read only by the Resolved case; every other lifetime
    // resolves from `transfer.Destination` alone.
    // A prepared document is the admission drawn for the destination's stable name: a persistent destination starts
    // from it rather than reading the file again, and every other lifetime, whose name is minted here, reads its own.
    private bool TryResolveDestination(in PendingTransfer transfer, WorldInstance source, out WorldInstance? resolved, out string resolvedName, out bool spawned, out string reason, PreparedInstanceDocument? prepared = null) {
        var destination = transfer.Destination;

        switch (destination.Lifetime) {
            case TransferLifetime.Existing:
                resolvedName = destination.Name!;
                spawned = false;

                if (!m_instances.TryGetValue(
                    key: resolvedName,
                    value: out resolved
                )) {
                    reason = $"no instance named '{resolvedName}'";

                    return false;
                }
                if (resolved.Server.IsRetiring) {
                    reason = $"'{resolvedName}' is retiring and admits no arrival";

                    return false;
                }

                reason = string.Empty;

                return true;

            case TransferLifetime.Persistent:
                return ResolveByStableName(
                    name: destination.Name!,
                    documentPath: destination.DocumentPath!,
                    prepared: (string.Equals(a: prepared?.Name, b: destination.Name, comparisonType: StringComparison.Ordinal) ? prepared : null),
                    retain: true,
                    resolved: out resolved,
                    resolvedName: out resolvedName,
                    spawned: out spawned,
                    reason: out reason
                );

            case TransferLifetime.Resolved:
                return ResolveTransferDestination(
                    reason: out reason,
                    resolved: out resolved,
                    resolvedName: out resolvedName,
                    source: source,
                    spawned: out spawned,
                    transfer: in transfer
                );

            case TransferLifetime.Fresh:
                resolvedName = MintFreshInstanceName(site: destination.Site!);

                if (!TryStart(
                    name: resolvedName,
                    path: destination.DocumentPath!,
                    instance: out resolved,
                    reason: out reason
                )) {
                    spawned = false;

                    return false;
                }

                spawned = true;

                return true;

            default:
                resolved = null;
                resolvedName = string.Empty;
                spawned = false;
                reason = $"unrecognized transfer lifetime '{destination.Lifetime}'";

                return false;
        }
    }
    // The revision of a document an instance here runs from, by its exact resolved path (in name order, so the answer is
    // the same on every run): what loading that file again would compose. Null when none runs from it.
    private WorldDefinition? RunningSourceOf(string resolvedPath) {
        foreach (var name in Names) {
            var instance = m_instances[name];

            if (instance.TryResolveCanonicalSourcePath(resolved: out var sourcePath) && string.Equals(a: sourcePath, b: resolvedPath, comparisonType: PuckPaths.Comparison)) {
                return instance.Server.SourceRevision.Definition;
            }
        }
        return null;
    }
    // Resolves where a transfer goes. Answers false with pending set while the destination's document is still being
    // admitted off the pump: the caller queues the transfer again for a later drain.
    private bool TryResolveWorldPeerCall(in PendingTransfer transfer, WorldInstance source, out WorldPeerCall authority, out string resolvedName, out bool spawned, out bool pending, out string reason) {
        pending = false;
        PreparedInstanceDocument? prepared = null;
        if (m_closedTransferInventory is { } inventory) {
            resolvedName = (transfer.Destination.Name ?? string.Empty);
            spawned = false;
            if (
                inventory.Contains(item: resolvedName) &&
                m_instances.ContainsKey(key: resolvedName) &&
                (transfer.Destination.Authority is null)
            ) {
                if (TryResolveDestination(
                    reason: out reason,
                    resolved: out var contained,
                    resolvedName: out resolvedName,
                    source: source,
                    spawned: out spawned,
                    transfer: transfer
                )) {
                    authority = LocalPeerCall(local: contained!); return true;
                }
                authority = default; return false;
            }
            authority = default; reason = "closed rewind group refuses a destination outside its running inventory"; return false;
        }
        if (
            (transfer.Destination.DocumentPath is { } documentPath) &&
            TryResolveDocument(
            path: documentPath,
            resolved: out var resolvedPath
        )
        ) {
            // A destination running here from this very document already answers the question the load below asks: a
            // document that authors a remote authority never starts a local instance (this load, and
            // TryResolveObservedProjection's, make the remote one instead), so a running instance whose definition
            // names none is the authority. Loading, composing and validating the document again costs a crossing's
            // frame 15 ms.
            if (
                (transfer.Destination.Authority is null) &&
                (transfer.Destination.Name is { } runningName) &&
                m_instances.TryGetValue(
                key: runningName,
                value: out var running
            ) &&
                (running.Server.Definition.Host.Authority is not { Length: > 0 }) &&
                AnswersForDocument(
                canonicalDocumentPath: resolvedPath,
                instance: running
            )
            ) {
                authority = LocalPeerCall(local: running);
                resolvedName = runningName;
                spawned = false;
                reason = string.Empty;
                return true;
            }


            // What the document holds decides whether its world is remote, and stands for a remote one until the
            // authority's own document arrives. A document an instance here already runs from is the revision that
            // instance took (a joining client's boot world is the document it joins); any other is admitted off the
            // pump, and the transfer waits in the queue until its admission answers.
            var identity = (transfer.Destination.Name ?? (transfer.Destination.Site ?? "remote"));
            WorldDefinition definition;

            if (RunningSourceOf(resolvedPath: resolvedPath) is { } runningSource) {
                definition = runningSource;
            } else {
                switch (m_admissions.Ask(admission: out var admitted, instanceIdentity: identity, path: resolvedPath, reason: out var admissionReason, shared: out var documentShared)) {
                    case WorldDocumentAdmissionState.Pending:
                        authority = default;
                        resolvedName = string.Empty;
                        spawned = false;
                        pending = true;
                        reason = admissionReason;
                        return false;
                    case WorldDocumentAdmissionState.Refused:
                        authority = default;
                        resolvedName = string.Empty;
                        spawned = false;
                        reason = admissionReason;
                        return false;
                }
                definition = admitted!.Definition;
                prepared = new PreparedInstanceDocument(Admission: admitted, Name: identity, Path: resolvedPath, Shared: documentShared);
            }

            if ((transfer.Destination.Authority ?? definition.Host.Authority) is { Length: > 0 } endpoint) {
                resolvedName = (transfer.Destination.Name ?? (transfer.Destination.Site ?? endpoint));
                spawned = false;

                // The namespace the remote must prove is the run's own input when it gave one, and the destination
                // document's otherwise.
                return TryOpenRemoteAuthority(
                    authority: out authority,
                    authorityNamespace: (transfer.Destination.AuthorityNamespace ?? definition.Host.AuthorityNamespace),
                    endpoint: endpoint,
                    name: resolvedName,
                    placeholder: definition,
                    reason: out reason,
                    source: source
                );
            }
        } else if ((transfer.Destination.DocumentPath is null) && (transfer.Destination.Authority is { Length: > 0 } addressed)) {
            // A world reached by its address alone (a traveller's way back to another host) has no document here: the
            // remote authority stands for it with an empty one until its own arrives by observation, and a mapped
            // arrival's door is answered by the destination itself (WorldTransferReservationReply.CounterpartFrame).
            // An authority this host already holds open at that address is the same world, whatever name it was opened
            // under.
            spawned = false;
            foreach (var (openName, open) in m_remoteAuthorities) {
                if (
                    string.Equals(a: open.Endpoint, b: addressed, comparisonType: StringComparison.Ordinal) &&
                    string.Equals(a: open.PeerAuthority, b: transfer.Destination.AuthorityNamespace, comparisonType: StringComparison.Ordinal)
                ) {
                    authority = new WorldPeerCall(Local: null, Remote: open);
                    resolvedName = openName;
                    reason = string.Empty;
                    return true;
                }
            }
            resolvedName = (transfer.Destination.Name ?? addressed);

            return TryOpenRemoteAuthority(
                authority: out authority,
                authorityNamespace: transfer.Destination.AuthorityNamespace,
                endpoint: addressed,
                name: resolvedName,
                placeholder: new WorldDefinition(),
                reason: out reason,
                source: source
            );
        }

        // A windowed source may already hold a colocated projection cache for a portal screen. That cache is not
        // transfer authority: an authored remote endpoint still wins above, and only a document with no remote
        // authority may short-circuit through an existing colocated instance here.
        if (
            (transfer.Destination.Name is { } existingName) &&
            m_instances.TryGetValue(
            key: existingName,
            value: out var existing
        )
        ) {
            authority = LocalPeerCall(local: existing);
            resolvedName = existingName;
            spawned = false;
            reason = string.Empty;
            return true;
        }

        if (TryResolveDestination(
            prepared: prepared,
            reason: out reason,
            resolved: out var local,
            resolvedName: out resolvedName,
            source: source,
            spawned: out spawned,
            transfer: in transfer
        )) {
            authority = LocalPeerCall(local: local!);
            return true;
        }

        authority = default;
        return false;
    }
    // Opens the remote authority reached at `endpoint` and held to `authorityNamespace` under `name`, or reuses the one
    // already open there: the one place a remote destination's expected authority is decided, for a fixed destination
    // and a way back alike. Whatever answers at the endpoint must prove the namespace at its handshake, so an endpoint
    // reaches no other world.
    private bool TryOpenRemoteAuthority(WorldInstance source, string name, string endpoint, string? authorityNamespace, WorldDefinition placeholder, out WorldPeerCall authority, out string reason) {
        authority = default;

        try {
            if (string.IsNullOrWhiteSpace(value: authorityNamespace)) {
                throw new InvalidOperationException(message: "remote destination requires the authority namespace it must prove: name it for the run, or declare host.authorityNamespace in the destination document");
            }
            // Entity addresses and custody peers are keyed by authority, so two worlds in one federation never share a
            // namespace: a remote that would answer to a name this host already answers to is refused here.
            if (
                string.Equals(a: authorityNamespace, b: source.Federation.Subject, comparisonType: StringComparison.Ordinal) ||
                m_custodyPeers.ContainsKey(key: authorityNamespace)
            ) {
                throw new InvalidOperationException(message: $"remote destination '{endpoint}' proves the authority namespace '{authorityNamespace}', which this world already answers to: two worlds in one federation cannot share a namespace, so give the remote's document its own host.authorityNamespace or sign this world under another subject");
            }
            if (
                !m_remoteAuthorities.TryGetValue(
                key: name,
                value: out var remote
            ) ||
                !string.Equals(
                a: remote.Endpoint,
                b: endpoint,
                comparisonType: StringComparison.Ordinal
            ) || (remote.PeerAuthority != authorityNamespace)
            ) {
                var replacement = new WorldRemoteAuthority(
                    expectedAuthority: authorityNamespace,
                    endpoint: endpoint,
                    placeholder: placeholder,
                    security: source.Federation.Authenticator,
                    network: source.Federation.Network,
                    observerAuthority: source.Federation.Subject,
                    applicationStopping: m_applicationStopping,
                    narrationHub: m_narration,
                    boundary: m_linkBoundary
                );
                remote?.Dispose();
                remote = replacement;
                m_remoteAuthorities[name] = remote;
                RegisterRemoteCustodyPeer(remote: remote);
            }
            // A resolved generation held as another host's authority answers here from now on.
            m_resolver.NoteRunning(instanceName: name);

            authority = new WorldPeerCall(
                Local: null,
                Remote: remote
            );
            reason = string.Empty;
            return true;
        } catch (Exception exception) when ((exception is FormatException or InvalidOperationException)) {
            reason = exception.Message;
            return false;
        }
    }

    // What a passive standing read (a followed row, a sky view, an adjacency's neighbour, its destinations row not
    // starting for reads) finds of its destination: the generation this host resolved for it, while a running instance or
    // a held remote authority answers it, else an unambiguous running instance of its document, read under its own name.
    // The invariant is that a passive read only looks up identities that already exist: it mints no generation, adopts
    // nothing into the resolver and asks no document's admission, so starting one world never starts every world its links
    // reach and the generation counter moves only when an instance comes to run. This is its one door, which both
    // observed resolutions take for a passive read before anything else; an activation (a door's or a screen's window, a
    // traveller's arrival, a read whose row starts) takes TryResolveSession instead. A running instance no generation names
    // is read under generation zero, which the resolver never mints, and which an activation that adopts the instance
    // keeps (WorldSessionResolver.TryAdopt), so a follower or a seam holding it sees no new identity when one does. A
    // wait it answers holds until an instance starts or stops, so a follower or a seam whose destination nothing runs costs
    // a lookup a boundary, not a scan of the host's instances.
    private bool TryLookUpStandingRead(WorldDestination destination, string referencedDocument, out WorldSessionResolver.Resolved resolved, out bool waiting, out string reason) {
        var canonicalDocument = CanonicalDocumentIdentity(documentPath: referencedDocument);
        var key = (destination.Name.Value, canonicalDocument);

        resolved = default;
        waiting = false;
        if (m_standingWaits.TryGetValue(key: key, value: out var wait) && (wait.Revision == m_runningRevision)) {
            waiting = true;
            reason = wait.Reason;
            return false;
        }
        if (m_resolver.TryGetActive(
            destinationName: destination.Name.Value,
            durability: destination.Durability,
            referencedDocument: canonicalDocument,
            resolved: out var active,
            scopeKey: WorldSessionResolver.GlobalScopeKey
        ) && (m_instances.ContainsKey(key: active.InstanceName) || m_remoteAuthorities.ContainsKey(key: active.InstanceName))) {
            resolved = active;
            reason = string.Empty;
            return true;
        }
        if (destination.Durability == WorldDestinationDurability.Persisted) {
            if (TryFindRunningInstanceByOrigin(ambiguous: out var ambiguousNames, documentPath: referencedDocument, matchedName: out var matchedName)) {
                resolved = new WorldSessionResolver.Resolved(
                    DestinationName: destination.Name.Value,
                    GenerationId: 0UL,
                    InstanceName: matchedName,
                    IsNewGeneration: false,
                    ScopeKey: WorldSessionResolver.GlobalScopeKey
                );
                reason = string.Empty;
                return true;
            }
            if (ambiguousNames is { Count: > 1 }) {
                reason = $"destination '{destination.Name.Value}' resolves document '{referencedDocument}', matching {ambiguousNames.Count} running instances [{string.Join(separator: ",", values: ambiguousNames)}] by origin — ambiguous, refused rather than reading one arbitrarily";
                return false;
            }
        }
        waiting = true;
        reason = $"destination '{destination.Name.Value}' is not running, and a standing read starts nothing (its destinations row's starts)";
        m_standingWaits[key] = (m_runningRevision, reason);
        return false;
    }
    // The running revision at which a passive standing read of each destination, by name and document, last found it not
    // running, and why.
    private readonly Dictionary<(string Destination, string Document), (long Revision, string Reason)> m_standingWaits = [];

    // The session an observation of a global destination reads, both observed resolutions' one path to it: the
    // destination row and its reference, then a passive standing read's lookup (TryLookUpStandingRead), or an activation's
    // resolution (TryResolveSession), which a window and a standing read whose row starts for reads
    // (WorldDestination.Starts) both take. On an activation's success the generation may name no running instance yet,
    // which the caller starts or connects; a passive read's names one that runs.
    private bool TryResolveObservedSession(WorldInstance source, string destinationName, bool standing, out WorldDestination destination, out string referencedDocument, out WorldSessionResolver.Resolved resolved, out bool passive, out bool waiting, out string reason) {
        resolved = default;
        referencedDocument = string.Empty;
        passive = false;
        waiting = false;

        if (WorldDefinitionRows.FindDestination(destinations: source.Server.Definition.Destinations, name: destinationName) is not { } found) {
            destination = null!;
            reason = $"destination '{destinationName}' names no destinations row";
            return false;
        }
        destination = found;
        if (destination.Scope != WorldDestinationScope.Global) {
            reason = $"destination '{destinationName}' is not global: an observation shared by every viewer reads one global destination";
            return false;
        }
        if (WorldDefinitionRows.FindReference(references: source.Server.Definition.References, name: destination.Reference) is not { } reference) {
            reason = $"destination '{destinationName}' names references row '{destination.Reference}', which does not exist";
            return false;
        }

        referencedDocument = ResolveReferenceDocument(neighbourKey: reference.NeighbourKey, source: source);
        // A standing read whose row starts for reads activates its destination as a window does.
        passive = (standing && !destination.Starts);

        return (passive
            ? TryLookUpStandingRead(
                destination: destination,
                reason: out reason,
                referencedDocument: referencedDocument,
                resolved: out resolved,
                waiting: out waiting
            )
            : TryResolveSession(
                cohort: [],
                destination: destination,
                reason: out reason,
                referencedDocument: referencedDocument,
                resolved: out resolved,
                scopeKey: WorldSessionResolver.GlobalScopeKey,
                source: source
            ));
    }
    // The session a destination's activation reaches (an arrival, a window, a standing read whose row starts for reads),
    // every activation's one path to it: an unambiguous running instance of a persisted destination's document is adopted
    // under `scopeKey`, keeping the generation it runs under, before the resolver can install a parallel candidate, an
    // ambiguous one is refused by name, and the resolver then reuses the generation or installs a candidate for `cohort`. A
    // passive standing read never comes here (TryLookUpStandingRead). `scopeKey` is the key the cohort resolves under (the
    // global key for an observation), or null when it does not derive, which skips the adoption and leaves the resolver to
    // refuse by name. On success the generation may name no running instance yet, which the caller starts or connects,
    // and which is minted only once it runs (WorldSessionResolver.NoteRunning). Adoption is for persisted
    // destinations only: an ephemeral destination's generations are the resolver's to mint, and adopting a running
    // instance of the same document would hand a traveller someone else's session.
    private bool TryResolveSession(WorldInstance source, WorldDestination destination, string referencedDocument, string? scopeKey, IReadOnlyList<WorldSessionResolver.CohortMember> cohort, out WorldSessionResolver.Resolved resolved, out string reason) {
        var canonicalDocument = CanonicalDocumentIdentity(documentPath: referencedDocument);

        resolved = default;

        if ((destination.Durability == WorldDestinationDurability.Persisted) && (scopeKey is not null) && !m_resolver.TryGetActive(
            destinationName: destination.Name.Value,
            durability: destination.Durability,
            referencedDocument: canonicalDocument,
            resolved: out _,
            scopeKey: scopeKey
        )) {
            if (TryFindRunningInstanceByOrigin(ambiguous: out var ambiguousNames, documentPath: referencedDocument, matchedName: out var matchedName)) {
                if (!m_resolver.TryAdopt(
                    destination: destination,
                    instanceName: matchedName,
                    reason: out reason,
                    referencedDocument: canonicalDocument,
                    resolved: out _,
                    scopeKey: scopeKey
                )) {
                    return false;
                }
            } else if (ambiguousNames is { Count: > 1 }) {
                reason = $"destination '{destination.Name.Value}' resolves document '{referencedDocument}', matching {ambiguousNames.Count} running instances [{string.Join(separator: ",", values: ambiguousNames)}] by origin — ambiguous, refused rather than adopting one arbitrarily";
                return false;
            }
        }
        return m_resolver.TryResolve(
            cohort: cohort,
            destination: destination,
            reason: out reason,
            referencedDocument: canonicalDocument,
            resolved: out resolved,
            sourceDefinition: source.Server.Definition
        );
    }

    /// <summary>Resolves a shared presentation consumer from one running source instance through the same scoped
    /// session identity portal entry uses. Presentation currently has no viewer identity, so only global
    /// destinations are admissible. Persisted destinations adopt an unambiguous running instance with the same
    /// document origin before minting, preserving the "return means home" rule for a view as well as a traveler. A
    /// destination that is not running is admitted off the pump (<see cref="WorldDocumentAdmissions"/>): until its
    /// admission answers, this answers <see langword="false"/> with <paramref name="pending"/> set, keeping the
    /// generation it resolved for the next ask, and one it starts answers as a new generation. A standing read (a sky
    /// view) whose row does not start for reads (<see cref="WorldDestination.Starts"/>) only looks up a running instance:
    /// it mints no generation, adopts nothing and asks no admission, and answers <see langword="false"/> with
    /// <paramref name="waiting"/> set until something else runs the destination here. A destination another host's
    /// authority holds, or whose document names its authority on another host, is refused rather than started here: an
    /// observation reads only a world this host runs.</summary>
    /// <param name="source">The observing instance.</param>
    /// <param name="destinationName">The observing document's destinations row.</param>
    /// <param name="standing">Whether the read is a standing one, which a world holds for as long as it runs, rather than
    /// a window that opens and closes.</param>
    /// <param name="target">The running destination, on success.</param>
    /// <param name="resolved">The session identity it resolved to, on success.</param>
    /// <param name="pending">Whether the destination's document is still being admitted.</param>
    /// <param name="waiting">Whether a standing read found the destination not running and started nothing.</param>
    /// <param name="reason">The refusal, or why the read waits.</param>
    /// <returns><see langword="true"/> when a running destination answers.</returns>
    public bool TryResolveObservedDestination(WorldInstance source, string destinationName, bool standing, out WorldInstance? target, out WorldSessionResolver.Resolved resolved, out bool pending, out bool waiting, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: destinationName);

        target = null;
        pending = false;

        if (!TryResolveObservedSession(
            destination: out var destination,
            destinationName: destinationName,
            reason: out reason,
            referencedDocument: out var referencedDocument,
            resolved: out resolved,
            passive: out var passive,
            source: source,
            standing: standing,
            waiting: out waiting
        )) {
            return false;
        }

        if (m_instances.TryGetValue(
            key: resolved.InstanceName,
            value: out target
        )) {
            reason = string.Empty;

            return true;
        }
        // A passive read found the destination held only as another host's authority, which this local observation
        // cannot read; it admits nothing to start one here.
        if (passive) {
            waiting = true;
            reason = $"destination '{destinationName}' runs on another host, and a standing read of it here starts nothing";
            return false;
        }
        // An observation reads only a world this host runs, and a world another host's authority holds is never started
        // here for one: a copy would be a second authority for that world, showing it past its own admission. That host
        // relays what a screen onto its world shows, which is not built for a session observed from here.
        if (m_remoteAuthorities.ContainsKey(key: resolved.InstanceName)) {
            reason = RemoteObservationRefusal(destinationName: destinationName, endpoint: null);
            return false;
        }

        if (!TryResolveDocument(
            path: referencedDocument,
            resolved: out var resolvedPath
        )) {
            reason = $"no referenced world document at '{referencedDocument}'";
            m_resolver.AbortGeneration(instanceName: resolved.InstanceName);
            return false;
        }

        // A pending or refused admission keeps the generation, so the next ask names the same instance and finds the same
        // read or the same held refusal.
        switch (m_admissions.Ask(admission: out var admission, instanceIdentity: resolved.InstanceName, path: resolvedPath, reason: out reason, shared: out var documentShared)) {
            case WorldDocumentAdmissionState.Pending:
                pending = true;
                return false;
            case WorldDocumentAdmissionState.Refused:
                return false;
        }
        // A document that names its authority on another host is reached there, as a crossing and a seam reach it
        // (TryOpenRemoteAuthority), never started here; one naming the address a world of this host advertises is this
        // host's to start.
        if ((admission!.Definition.Host.Authority is { Length: > 0 } elsewhere) && !AdvertisesHere(endpoint: elsewhere)) {
            reason = RemoteObservationRefusal(destinationName: destinationName, endpoint: elsewhere);
            if (resolved.IsNewGeneration) { m_resolver.AbortGeneration(instanceName: resolved.InstanceName); }
            return false;
        }

        if (ResolveByStableName(
            name: resolved.InstanceName,
            documentPath: referencedDocument,
            retain: (destination.Durability == WorldDestinationDurability.Persisted),
            resolved: out target,
            resolvedName: out _,
            spawned: out var spawned,
            reason: out reason,
            prepared: new PreparedInstanceDocument(Admission: admission!, Name: resolved.InstanceName, Path: resolvedPath, Shared: documentShared)
        )) {
            // The asks that waited on its admission saw the generation as an existing one; the instance this one started
            // is still the generation's first.
            resolved = (resolved with { IsNewGeneration = (resolved.IsNewGeneration || spawned) });
            return true;
        }

        m_resolver.AbortGeneration(instanceName: resolved.InstanceName);

        return false;
    }
    // Whether a world this host runs advertises an endpoint as its authority's.
    private bool AdvertisesHere(string endpoint) {
        foreach (var instance in m_instances.Values) {
            if (string.Equals(a: instance.AdvertisedEndpoint, b: endpoint, comparisonType: StringComparison.OrdinalIgnoreCase)) { return true; }
        }
        return false;
    }
    private static string RemoteObservationRefusal(string destinationName, string? endpoint) =>
        $"destination '{destinationName}' is held by the authority {((endpoint is null) ? "of another host" : $"at {endpoint}")}, and an observation here reads only a world this host runs";
    /// <summary>Remote-capable form of <see cref="TryResolveObservedDestination"/> for a standing read, an adjacency's
    /// neighbour or a followed row's leader. It resolves the same global session but returns its projection contract
    /// instead of requiring a local <see cref="WorldInstance"/>. A destination that is not running is started only when
    /// its row starts for reads (<see cref="WorldDestination.Starts"/>); otherwise this only looks up an instance or a
    /// remote authority that already answers for it, minting no generation and asking no admission, and answers
    /// <see langword="false"/> until something else runs it, the caller asking again at a later boundary. A destination it
    /// starts is admitted off the pump (<see cref="WorldDocumentAdmissions"/>): until its admission answers, this answers
    /// <see langword="false"/> with <paramref name="pending"/> set.</summary>
    /// <param name="source">The reading instance.</param>
    /// <param name="destinationName">The reading document's destinations row.</param>
    /// <param name="instanceName">The instance or remote authority name that answers, on success.</param>
    /// <param name="generationId">The generation the destination is read under, on success: zero for a running instance
    /// no generation of this host names.</param>
    /// <param name="definition">The destination's projection definition, on success.</param>
    /// <param name="attach">Attaches a sink to the destination's stream, on success.</param>
    /// <param name="pending">Whether the destination's document is still being admitted.</param>
    /// <param name="reason">The refusal, or why the read waits.</param>
    /// <returns><see langword="true"/> when a destination answers.</returns>
    public bool TryResolveObservedProjection(WorldInstance source, string destinationName, out string instanceName, out ulong generationId, out WorldDefinition? definition, out Func<IClientSink, IDisposable>? attach, out bool pending, out string reason) {
        instanceName = string.Empty;
        generationId = 0;
        definition = null;
        attach = null;
        pending = false;

        if (!TryResolveObservedSession(
            destination: out var destination,
            destinationName: destinationName,
            reason: out reason,
            referencedDocument: out var referencedDocument,
            resolved: out var resolved,
            passive: out var passive,
            source: source,
            standing: true,
            waiting: out _
        )) {
            return false;
        }

        instanceName = resolved.InstanceName;
        generationId = resolved.GenerationId;

        if (TryGetProjection(
            adjacencies: out _,
            attach: out attach,
            definition: out definition,
            envelope: out _,
            name: instanceName
        )) {
            reason = string.Empty;
            return true;
        }
        if (passive) {
            reason = $"destination '{destinationName}' is not running, and a standing read starts nothing (its destinations row's starts)";
            return false;
        }

        if (!TryResolveDocument(
            path: referencedDocument,
            resolved: out var resolvedPath
        )) {
            reason = $"no referenced world document at '{referencedDocument}'";
            // A candidate this read installed and can never start is cleared, as a window's is; one another consumer
            // installed is that consumer's to clear.
            if (resolved.IsNewGeneration) {
                m_resolver.AbortGeneration(instanceName: instanceName);
            }
            return false;
        }

        switch (m_admissions.Ask(admission: out var admission, instanceIdentity: instanceName, path: resolvedPath, reason: out reason, shared: out var documentShared)) {
            case WorldDocumentAdmissionState.Pending:
                pending = true;
                return false;
            case WorldDocumentAdmissionState.Refused:
                return false;
        }

        var loaded = admission!.Definition;

        if (loaded.Host.Authority is { Length: > 0 } endpoint) {
            if (!TryOpenRemoteAuthority(
                authority: out var remote,
                authorityNamespace: loaded.Host.AuthorityNamespace,
                endpoint: endpoint,
                name: instanceName,
                placeholder: loaded,
                reason: out reason,
                source: source
            )) {
                return false;
            }
            definition = loaded;
            attach = remote.Remote!.AttachSink;
            return true;
        }

        if (
            ResolveByStableName(
            documentPath: referencedDocument,
            name: instanceName,
            reason: out reason,
            resolved: out var local,
            resolvedName: out _,
            retain: (destination.Durability == WorldDestinationDurability.Persisted),
            spawned: out _,
            // This load selected local hosting; give its exclusively owned document to the ordinary admission
            // path instead of parsing, validating, and drawing the same instance a second time.
            prepared: new PreparedInstanceDocument(Admission: admission!, Name: instanceName, Path: resolvedPath, Shared: documentShared)
        ) &&
            (local is not null)
        ) {
            definition = local.Server.Definition;
            attach = local.Server.AttachSink;
            return true;
        }

        return false;
    }

    // The transfer contract is authority-shaped. A local row invokes the same server escrow directly; a remote row
    // serializes that contract over QUIC. No transfer logic branches on colocation below this adapter. Fault
    // substitutes every interface member below for a row SetPeerCallFault named — see that method's own remarks;
    // Local/Remote/Definition/IsRemote stay pointed at the real destination either way, since narration and
    // post-commit address resolution must still read the row a fault decorates, not the decorator.
    private readonly record struct WorldPeerCall(WorldInstance? Local, WorldRemoteAuthority? Remote, IWorldPeerCall? Fault = null, Func<string, WorldTransferCaller?>? Colocated = null) {
        // Who a call into a row of this process is made as: the colocated row that holds the source authority.
        private WorldTransferCaller? Caller(string sourceAuthority) => Colocated?.Invoke(arg: sourceAuthority);
        public WorldDefinition Definition => (Local?.Server.Definition ?? Remote!.Definition);
        public bool IsRemote => (Remote is not null);

        public void Abort(string sourceAuthority, ulong transferId) {
            if (Fault is not null) {
                Fault.Abort(
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            } else if (Local is not null) {
                Local.Server.AbortTransfer(
                    caller: Caller(sourceAuthority: sourceAuthority),
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            } else {
                Remote!.Abort(
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            }
        }
        public void Acknowledge(string sourceAuthority, ulong transferId) {
            if (Fault is not null) {
                Fault.Acknowledge(
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            } else if (Local is not null) {
                Local.Server.AcknowledgeTransfer(
                    caller: Caller(sourceAuthority: sourceAuthority),
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            } else {
                Remote!.Acknowledge(
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            }
        }
        public async Task<(WorldTransferStep Step, WorldTransferStatus Status, string Reason)> CommitAsync(string sourceAuthority,
            ulong transferId, IReadOnlyList<WorldTransferCommitMember> members) {
            if (Fault is not null) {
                var step = Fault.Commit(sourceAuthority, transferId, members, out var status, out var reason);
                return (step, status, reason);
            }
            if (Local is not null) {
                var (status, reason) = await Local.Server.CommitTransferAsync(sourceAuthority, transferId, members, caller: Caller(sourceAuthority: sourceAuthority)).ConfigureAwait(false);
                return (WorldTransferStep.Answered, status, reason);
            }
            return await Remote!.CommitAsync(sourceAuthority, transferId, members).ConfigureAwait(false);
        }
        public Task<WorldTransferReservationReply> ReserveAsync(WorldTransferReservationRequest request) {
            if (Fault is not null) { return Task.FromResult(Fault.Reserve(request)); }
            return Local is not null ? Local.Server.ReserveTransferAsync(request, caller: Caller(sourceAuthority: request.SourceAuthority)) :
                Remote!.ReserveAsync(request with { PeerAdmission = true });
        }
        public bool TryLanded(string sourceAuthority, ulong transferId, out IReadOnlyList<int>? landed) {
            if (Fault is not null) {
                return Fault.TryLanded(
                    landed: out landed,
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
            }
            if (Local is not null) {
                landed = Local.Server.TransferLanded(
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );
                return true;
            }
            return Remote!.TryLanded(
                landed: out landed,
                sourceAuthority: sourceAuthority,
                transferId: transferId
            );
        }
        public bool TryStatus(string sourceAuthority, ulong transferId, out WorldTransferStatus status) {
            if (Fault is not null) {
                return Fault.TryStatus(
                    sourceAuthority: sourceAuthority,
                    status: out status,
                    transferId: transferId
                );
            }
            if (Local is not null) {
                status = Local.Server.TransferStatus(
                    caller: Caller(sourceAuthority: sourceAuthority),
                    sourceAuthority: sourceAuthority,
                    transferId: transferId
                );

                return true;
            }

            return Remote!.TryStatus(
                sourceAuthority: sourceAuthority,
                status: out status,
                transferId: transferId
            );
        }
    }
}
