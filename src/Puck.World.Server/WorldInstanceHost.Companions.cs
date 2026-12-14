using Puck.Commands;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldInstanceHost {
    // One companion a crossing carries: the body it leaves, the ordinal of the member it follows in the cohort, and the
    // leaf it carries (its role, home and driver; the ticket comes from its title authority's grant).
    private readonly record struct CompanionMember(int Slot, int FollowsOrdinal, WorldTransferCompanion Leaf);

    // The companions that follow this crossing's travelers. At home a companion follows the seat its placement names,
    // while its title is home. Abroad it follows, by member id, the member it arrived with, bound to the slot and
    // generation that member landed at, while that slot still holds that member at that generation.
    private static List<CompanionMember> CompanionsFollowing(WorldInstance source, int[] members) => source.Server.ExecuteAuthorityOperation(operation: () => {
        var server = source.Server;
        var authority = server.AuthorityIdentity;
        var custody = server.TransferEscrow.Custody;
        var population = server.Population;
        var found = new List<CompanionMember>();

        for (var slot = 0; (slot < population.Capacity); slot++) {
            if (
                !population.IsActive(index: slot) ||
                members.Contains(value: slot) ||
                (population.ResolveIncarnation(authority: authority, index: slot) is not { } incarnation)
            ) {
                continue;
            }
            if (string.Equals(a: incarnation.Authority, b: authority, comparisonType: StringComparison.Ordinal)) {
                var placementId = population.InhabitantPlacementId(index: slot);
                var inhabit = server.Definition.Placements.FirstOrDefault(predicate: placement => string.Equals(a: placement.Id, b: placementId, comparisonType: StringComparison.Ordinal))?.Inhabit;

                if (
                    (inhabit is not { Role: { } role, Follows: { } followedSeat }) ||
                    (custody.TitleOf(incarnation: incarnation) is not { Kind: WorldCustodyKind.Home }) ||
                    (Array.IndexOf(array: members, value: followedSeat) is var seatOrdinal && (seatOrdinal < 0))
                ) {
                    continue;
                }
                found.Add(item: new CompanionMember(
                    FollowsOrdinal: seatOrdinal,
                    Leaf: new WorldTransferCompanion(
                        Driver: null,
                        FollowsMember: seatOrdinal,
                        Home: authority,
                        Role: role,
                        Ticket: null
                    ),
                    Slot: slot
                ));
                continue;
            }
            if (!custody.TryBinding(
                arrival: out _,
                binding: out var binding,
                carried: out var carried,
                follows: out var follows,
                incarnation: incarnation
            ) || (carried is null)) {
                continue;
            }

            var ordinal = Array.IndexOf(array: members, value: binding.Slot);

            if (
                (ordinal < 0) ||
                (population.Generation(index: binding.Slot) != binding.Generation) ||
                (population.ResolveIncarnation(authority: authority, index: binding.Slot) != follows)
            ) {
                continue;
            }
            found.Add(item: new CompanionMember(
                FollowsOrdinal: ordinal,
                Leaf: carried with {
                    FollowsMember = ordinal,
                    Ticket = null,
                },
                Slot: slot
            ));
        }
        return found;
    });
    // Asks each companion's title authority to grant its hop under this crossing's key: this authority's own title is
    // granted by one record here; another authority's is asked through the host's custody door. A granted companion
    // carries the ticket home recorded; any other is left out of the cohort and stays where it is. Returns whether an
    // answer was transient (Pending or Unavailable), which keeps the attempt for the next drain to ask again.
    private sealed record HopQuestion(string Home, int[] Ordinals, Task<IReadOnlyList<WorldHopAnswer>> Answer);

    private static HopQuestion[] AskCompanionHomes(WorldInstance source, WorldTransferKey key, string destination,
        WorldTransferReservationMember[] members) {
        var server = source.Server;
        return [.. Enumerable.Range(0, members.Length).Where(i => members[i].Companion is not null)
            .GroupBy(i => members[i].Companion!.Home, StringComparer.Ordinal).Select(home => {
                var ordinals = home.ToArray();
                var requests = ordinals.Select(i => new WorldHopRequestMember(members[i].Mobility!.Value.Incarnation,
                    members[i].Mobility!.Value.Epoch)).ToArray();
                Task<IReadOnlyList<WorldHopAnswer>> answer;
                if (home.Key == server.AuthorityIdentity) {
                    answer = server.AuthorizeOwnHopAsync(key, destination, requests.Select(member => member.Incarnation).ToArray());
                } else if (server.CustodyPeers?.Invoke(home.Key) is { } door) {
                    answer = door.RequestHopAsync(key, server.AuthorityIdentity, destination, requests).AsTask();
                } else {
                    answer = Task.FromResult<IReadOnlyList<WorldHopAnswer>>([]);
                }
                return new HopQuestion(home.Key, ordinals, answer);
            })];
    }

    private bool AuthorizeCompanions(WorldTransferKey key, WorldTransferReservationMember[] reservationMembers, bool[] keep,
        HopQuestion[] questions) {
        var transient = false;
        foreach (var (home, group, task) in questions) {
            var answers = task.IsCompletedSuccessfully ? task.Result : [];
            for (var index = 0; (index < group.Length); index++) {
                var ordinal = group[index];
                var member = reservationMembers[ordinal];
                var answer = ((index < answers.Count) ? answers[index] : new WorldHopAnswer(member.Mobility!.Value.Incarnation, WorldHopVerdict.Unavailable, 0));
                var expected = checked((member.Mobility!.Value.Epoch + 1UL));

                transient |= (answer.Verdict is WorldHopVerdict.Pending or WorldHopVerdict.Unavailable);
                if ((answer.Verdict == WorldHopVerdict.Granted) && (answer.Incarnation == member.Mobility!.Value.Incarnation) && (answer.Next == expected)) {
                    reservationMembers[ordinal] = member with {
                        Companion = member.Companion! with {
                            Ticket = new WorldCustodyTicket(
                                Epoch: answer.Next,
                                Home: home,
                                Hop: key,
                                Incarnation: member.Mobility!.Value.Incarnation
                            ),
                        },
                    };
                    continue;
                }
                keep[ordinal] = false;
                if (m_narration.HasNarrationSink) {
                    m_narration.Narrate(
                        channel: "world.transfer",
                        text: $"[world.transfer: transfer={key.TransferId} companion {member.Mobility!.Value.Incarnation} stays — its title authority answered {((answer.Incarnation == member.Mobility!.Value.Incarnation) ? answer.Verdict.ToString() : "nothing")}]"
                    );
                }
            }
        }
        return transient;
    }
    /// <summary>Queues a visiting companion's return to the authority that holds its title: a crossing of its own, under
    /// a key this custodian allocates durably, carrying the ticket the companion landed with and following no one. Home
    /// decides it from its own records alone (the copy its title says is away, at exactly this custodian and epoch) and
    /// re-adopts it into its held slot one epoch above, bound to its placement as installed then; every later refusal is
    /// narrated at drain time.</summary>
    /// <param name="sourceInstance">The name of the custodian instance the companion stands in.</param>
    /// <param name="slot">The companion's body index there.</param>
    /// <param name="transferId">The queued transfer's id, on success.</param>
    /// <param name="reason">Why nothing was queued, on failure.</param>
    /// <returns><see langword="false"/> when <paramref name="sourceInstance"/> runs no such visiting companion at
    /// <paramref name="slot"/>, or no instance this host runs holds its title.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceInstance"/> is <see langword="null"/>.</exception>
    public bool TryEnqueueCompanionReturn(string sourceInstance, int slot, out ulong transferId, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: sourceInstance);

        transferId = 0UL;
        if (!m_instances.TryGetValue(key: sourceInstance, value: out var source) || source.Server.IsRetiring) {
            reason = $"no running instance named '{sourceInstance}'";
            return false;
        }
        if (ReturnLeaf(slot: slot, source: source) is not { } leaf) {
            reason = $"body:{slot} in '{sourceInstance}' is no visiting companion that can go home";
            return false;
        }
        if (RunningAuthority(authority: leaf.Home) is not { } home) {
            reason = $"no instance this host runs holds the title of body:{slot} in '{sourceInstance}' ('{leaf.Home}')";
            return false;
        }
        transferId = EnqueuePending(
            actingPrincipal: Principal.Console,
            adjacencyCounterpart: null,
            arrival: WorldPortalArrival.Spawn,
            border: null,
            borderCapacity: null,
            companionReturn: true,
            continuum: null,
            counterpart: null,
            destination: TransferDestination.Existing(name: home.Name),
            frozenCohortSlots: null,
            frozenGenerationId: null,
            frozenScopeKey: null,
            fullPolicy: WorldTransferFullPolicy.Retry,
            holdSeconds: 2.0,
            partyAllOrNothing: true,
            posed: null,
            resolvedDestinationRow: null,
            scope: TransferScope.Body,
            sourceCrossingPoint: default,
            sourceFrame: null,
            sourceInstance: sourceInstance,
            sourceSlot: slot,
            testForceJoinRefusalOrdinal: null
        );
        reason = string.Empty;
        return true;
    }
    // The leaf a visiting companion goes home with: the one it landed here with, following no one. Null for a body that
    // is no visiting companion (this authority's own, or one no arrival here landed as a companion).
    private static WorldTransferCompanion? ReturnLeaf(WorldInstance source, int slot) => source.Server.ExecuteAuthorityOperation(operation: () => {
        var server = source.Server;

        if (
            (((uint)slot) >= ((uint)server.Population.Capacity)) ||
            !server.Population.IsActive(index: slot) ||
            (server.Population.ResolveIncarnation(authority: server.AuthorityIdentity, index: slot) is not { } incarnation) ||
            string.Equals(a: incarnation.Authority, b: server.AuthorityIdentity, comparisonType: StringComparison.Ordinal) ||
            (server.TransferEscrow.Custody.CarriedOf(incarnation: incarnation) is not { } carried)
        ) {
            return null;
        }
        return carried with { FollowsMember = null };
    });
    // The companions of a departure from their title's home that did not land and whose title an install released while
    // the departure was in doubt: install wins over the departure, so each is retired, never restored.
    private static int[] InstallRetired(WorldInstance source, IReadOnlyList<WorldTransferCommitMember> commits, IReadOnlyList<int> landed) => source.Server.ExecuteAuthorityOperation(operation: () => {
        var server = source.Server;
        var custody = server.TransferEscrow.Custody;

        return Enumerable.Range(start: 0, count: commits.Count).Where(predicate: ordinal => (
            (commits[ordinal].Companion?.Ticket is { } ticket) &&
            string.Equals(a: ticket.Home, b: server.AuthorityIdentity, comparisonType: StringComparison.Ordinal) &&
            !landed.Contains(value: MemberIdAt(commits: commits, ordinal: ordinal)) &&
            (custody.TitleOf(incarnation: ticket.Incarnation) is { Installed: true })
        )).Select(selector: ordinal => MemberIdAt(commits: commits, ordinal: ordinal)).ToArray();
    });
    private void CollectUnfrozenRows(List<WorldInstance> into) {
        into.Clear();
        foreach (var row in m_instances.Values) {
            if (!row.Server.IsRetiring) {
                into.Add(item: row);
            }
        }
    }

    private bool IsTransferPendingOrInDoubt(string sourceInstance, ulong transferId) {
        foreach (var pending in m_pendingTransfers) {
            if ((pending.TransferId == transferId) && string.Equals(a: pending.SourceInstance, b: sourceInstance, comparisonType: StringComparison.Ordinal)) {
                return true;
            }
        }
        foreach (var pending in m_inDoubtTransfers) {
            if ((pending.Transfer.TransferId == transferId) && string.Equals(a: pending.Transfer.SourceInstance, b: sourceInstance, comparisonType: StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }

    // Tells each title authority of every hop this custodian settled under its title, until it acknowledges: home
    // settles the hop from the destination's own word and the acknowledgement is recorded here, one record each.
    private void NotifySettledHops() {
        CollectUnfrozenRows(into: m_unfrozenScratch);
        try {
            foreach (var row in m_unfrozenScratch) {
                var owed = row.Server.ExecuteAuthorityOperation(state: row.Server, operation: static server => server.TransferEscrow.Custody.OwedHopNotices());

                foreach (var (key, incarnation, home) in owed) {
                    if (
                        (row.Server.CustodyPeers?.Invoke(arg: home)?.SettleHop(incarnation: incarnation, key: key, source: row.Server.AuthorityIdentity) == true) &&
                        (row.Server.RecordCustody(reason: out _, record: new WorldCrossingRecord.HopAcked(Incarnation: incarnation, Key: key)) != WorldCrossingDurability.Durable)
                    ) {
                        break;
                    }
                }
            }
        } finally {
            m_unfrozenScratch.Clear();
        }
    }
    // Abandons every key this authority minted a crossing with companions under, or granted its own hop under, whose
    // attempt ended without departing (a settlement landing nothing, one record each), then settles every own hop whose
    // key is settled: one record per companion, each its own operation. A key still queued, and a departure in doubt,
    // wait.
    private void SettleOwnHops() {
        CollectUnfrozenRows(into: m_unfrozenScratch);
        try {
            foreach (var row in m_unfrozenScratch) {
                foreach (var transferId in row.Server.ExecuteAuthorityOperation(state: row.Server, operation: static server => server.TransferEscrow.Custody.UnsettledOwnKeys())) {
                    if (IsTransferPendingOrInDoubt(sourceInstance: row.Name, transferId: transferId)) {
                        continue;
                    }
                    if (!row.Server.TryRecordCrossing(reason: out _, record: new WorldCrossingRecord.Settlement(Forwarded: [], Landed: [], Retired: [], TransferId: transferId))) {
                        break;
                    }
                }

                var owed = row.Server.ExecuteAuthorityOperation(state: row.Server, operation: static server => server.TransferEscrow.Custody.OwedOwnHopSettlements());

                foreach (var (key, incarnation, arrived) in owed) {
                    if (row.Server.RecordCustody(
                        reason: out _,
                        record: new WorldCrossingRecord.HopDone(
                            Arrived: arrived,
                            Incarnation: incarnation,
                            Key: key
                        )
                    ) != WorldCrossingDurability.Durable) {
                        break;
                    }
                }
            }
        } finally {
            m_unfrozenScratch.Clear();
        }
    }
}
