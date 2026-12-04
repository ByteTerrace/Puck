using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldInstanceHost {
    // A capture for an authority's crossing log, or for a checkpoint: what a restart reads back. A departure recorded
    // where no log keeps it is folded and dropped (WorldServer.LogsCrossings), so it carries no destination document,
    // whose serialization is the bulk of the capture and which only a recovery reads.
    private static WorldInDoubtTransferCheckpoint CaptureInDoubt(InDoubtTransfer pending, bool keepsDefinition = true) => new(
        RestoreOnly: pending.RestoreOnly,
        RollbackOnly: pending.RollbackOnly,
        CommitConfirmed: pending.CommitConfirmed,
        Continuation: CaptureTransferContinuation(
            pending.Transfer,
            pending.Landed
        ),
        TargetDefinitionJson: ((keepsDefinition && ((pending.TargetAuthority?.Remote?.Definition ?? pending.RecoveryDefinition) is { } remoteDefinition))
        ? WorldDefinitionSerialization.SerializeCompact(definition: remoteDefinition)
        : null),
        CommitMembers: [.. pending.CommitMembers],
        Landed: [.. pending.Landed.Select(selector: static member => new WorldLandedMemberCheckpoint(
                AdmissionGrants: member.AdmissionGrants,
                BodyColor: member.BodyColor,
                Designations: member.Designations,
                DynamicState: member.DynamicState,
                Mobility: member.Mobility,
                FollowedSeatMask: member.FollowedSeatMask,
                Peer: member.Peer,
                Position: member.Position,
                SourceGrants: member.SourceGrants,
                SourceSlot: member.SourceSlot,
                TargetSlot: member.TargetSlot,
                Yaw: member.Yaw
            ))],
        CohortSize: pending.MemberCount,
        SourceDeadlineTick: pending.SourceDeadlineTick,
        SourceInstance: pending.Transfer.SourceInstance,
        Spawned: pending.Spawned,
        TargetAuthority: (pending.TargetAuthority?.Local?.Server.AuthorityIdentity
            ?? (pending.TargetAuthority?.Remote?.PeerAuthority ?? (pending.RecoveryAuthority ?? string.Empty))),
        TargetEndpoint: (pending.TargetAuthority?.Remote?.Endpoint ?? pending.RecoveryEndpoint),
        TargetName: pending.TargetName,
        TransferId: pending.Transfer.TransferId
    );
    private static WorldForwardedBodyCheckpoint CaptureForwarded(ForwardedBody body, WorldEntityAddress incarnation) {
        var destination = body.Authority.DescribeForCheckpoint();

        return new WorldForwardedBodyCheckpoint(
            SourceIncarnation: incarnation,
            DestinationAddress: new WorldEntityAddress(
                Authority: destination.DestinationAuthority,
                Index: body.BodyIndex,
                Generation: 0
            ),
            DestinationBodyIndex: body.BodyIndex,
            Mobility: destination.Mobility,
            SourceAuthority: destination.SourceAuthority,
            DestinationEndpoint: destination.Endpoint,
            DestinationDefinitionJson: ((destination.Definition is { } definition)
            ? WorldDefinitionSerialization.SerializeCompact(definition: definition)
            : null)
        );
    }
    // Written ahead of the commit: once the destination may hold the cohort, a restart of this source must find the
    // cohort in doubt rather than at home. A departure in flight opens a step the cohort waits on.
    private WorldCrossingDurability RecordDeparture(InDoubtTransfer departure, out WorldCrossingStep? opened, out string reason) {
        if (!m_instances.TryGetValue(
            key: departure.Transfer.SourceInstance,
            value: out var source
        )) {
            opened = null;
            reason = $"no instance named '{departure.Transfer.SourceInstance}'";
            return WorldCrossingDurability.Refused;
        }

        return source.Server.RecordCrossing(
            opened: out opened,
            reason: out reason,
            record: new WorldCrossingRecord.Departure(Transfer: CaptureInDoubt(keepsDefinition: source.Server.LogsCrossings, pending: departure))
        );
    }
    // Written ahead of the acknowledgement for an arrival, and ahead of the restore for a cohort that stays: a restart
    // then redoes the outcome this source already acted on instead of asking the destination again. A settlement
    // that does not land keeps the transfer where it is, and the next drain tries again.
    // A commit member's request-local id: the one it carries, or its ordinal.
    private static int MemberIdAt(IReadOnlyList<WorldTransferCommitMember> commits, int ordinal) => ((commits[ordinal].MemberId < 0) ? ordinal : commits[ordinal].MemberId);
    // A settlement in flight is matched by the step this transfer holds, never by the settlement it would build now:
    // the next attempt reads that step's fate, and builds a new record only after a refused or lost one.
    private bool TrySettle(InDoubtTransfer pending, bool arrived, IReadOnlyList<int>? landed = null, IReadOnlyList<int>? retired = null) {
        if (pending.SettlementRecorded) {
            return true;
        }
        if (pending.Settlement is { } inFlight) {
            if (!inFlight.IsSettled) {
                return false;
            }
            pending.Settlement = null;
            if (inFlight.Outcome == WorldCrossingDurability.Durable) {
                pending.SettlementRecorded = true;
                return true;
            }
            NoteSettlementFailure(arrived: arrived, pending: pending, reason: inFlight.Reason);
            return false;
        }
        if (!m_instances.TryGetValue(
            key: pending.Transfer.SourceInstance,
            value: out var source
        )) {
            return false;
        }

        var forwarded = new List<WorldForwardedBodyCheckpoint>();

        if (arrived) {
            foreach (var (member, ordinal) in pending.Landed.Select(selector: static (member, ordinal) => (member, ordinal))) {
                if (((landed is null) || landed.Contains(value: MemberIdAt(commits: pending.CommitMembers, ordinal: ordinal))) && m_forwardedBodies.TryGetValue(
                    left: source.Server,
                    right: member.Mobility.Incarnation,
                    value: out var body
                )) {
                    forwarded.Add(item: CaptureForwarded(
                        body: body,
                        incarnation: member.Mobility.Incarnation
                    ));
                }
            }
        }

        var durability = source.Server.RecordCrossing(
            opened: out var opened,
            reason: out var reason,
            record: new WorldCrossingRecord.Settlement(
                Forwarded: forwarded,
                Landed: (arrived
                    ? (landed is { } ids
                        ? [.. ids]
                        : [.. Enumerable.Range(start: 0, count: pending.CommitMembers.Count).Select(selector: ordinal => MemberIdAt(commits: pending.CommitMembers, ordinal: ordinal))])
                    : []),
                Retired: [.. (retired ?? [])],
                TransferId: pending.Transfer.TransferId
            )
        );

        if (durability == WorldCrossingDurability.Durable) {
            pending.SettlementRecorded = true;
            return true;
        }
        if (durability == WorldCrossingDurability.Pending) {
            // In flight (this record, or another this source sent first): a later drain settles it.
            pending.Settlement = opened;
            return false;
        }
        NoteSettlementFailure(arrived: arrived, pending: pending, reason: reason);
        return false;
    }
    private void NoteSettlementFailure(InDoubtTransfer pending, bool arrived, string reason) {
        if (
            !pending.SettlementFailureReported &&
            m_narration.HasNarrationSink
        ) {
            m_narration.Narrate(
                channel: "world.transfer",
                text: $"[world.transfer: transfer={pending.Transfer.TransferId} SETTLEMENT-PENDING — the {(arrived
                    ? "arrival"
                    : "return")} could not be made durable ({reason}); recovery state retained]"
            );
        }
        pending.SettlementFailureReported = true;
    }

    /// <summary>Redoes, in order, every crossing record <paramref name="row"/>'s restored checkpoint does not reflect:
    /// the records at or past the checkpoint's crossing sequence, read back from the row's durable crossing log. An
    /// arrival lands its cohort again through the row's own escrow; a departure detaches its cohort again and puts the
    /// transfer back in doubt; a settlement publishes the cohort's forwarding routes or returns it home; an allocation
    /// raises the row's next transfer id past every id it allocated; a lease raises its source's floor and leaves its
    /// key dead until an arrival later in the log lands it; a tombstone kills its key, and a live lease the checkpoint
    /// holds for it. Each record sets the fate of the key it names, so the redo is a fold whose result does not depend on
    /// how the records are split across calls: a silo redoes its journal one record at a time, a restarted row all at
    /// once. The ordinary drain then reconciles whatever is still in doubt with
    /// its destination, so the traveler ends arrived or never departed. Call after <see cref="Admit"/> and
    /// <see cref="RestoreRow"/>, before the row steps; a fresh row with no checkpoint redoes its whole log.</summary>
    /// <param name="row">The restored row.</param>
    /// <param name="entries">The row's crossing log, in any order; records the checkpoint reflects are skipped.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The log skips or repeats a sequence past the checkpoint, or a departure
    /// record is malformed. Records before the first malformed one stay redone.</exception>
    /// <exception cref="InvalidOperationException">A durable arrival cannot land again. Its sequence stays
    /// unapplied so recovery cannot discard the traveler.</exception>
    public void RecoverCrossings(WorldInstance row, IReadOnlyList<WorldCrossingEntry> entries) {
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: entries);

        var next = row.Server.CrossingSequence;

        foreach (var entry in entries.Where(predicate: entry => (entry.Sequence >= row.Server.CrossingSequence)).OrderBy(keySelector: static entry => entry.Sequence)) {
            if (entry.Sequence != next) {
                throw new ArgumentException(
                    message: $"crossing log for '{row.Name}' skips or repeats sequence {next} (found {entry.Sequence})",
                    paramName: nameof(entries)
                );
            }

            switch (entry.Record) {
                case WorldCrossingRecord.Arrival arrival:
                    RedoArrival(
                        arrival: arrival.Value,
                        row: row
                    );
                    break;
                case WorldCrossingRecord.Departure departure:
                    RedoDeparture(
                        record: departure.Transfer,
                        row: row
                    );
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.Custody.Apply(record: departure));
                    break;
                case WorldCrossingRecord.Settlement settlement:
                    RedoSettlement(
                        row: row,
                        settlement: settlement
                    );
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.Custody.Apply(record: settlement));
                    break;
                case WorldCrossingRecord.Lease lease:
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.RedoLease(
                        floor: lease.Floor,
                        guest: lease.Guest,
                        key: lease.Key
                    ));
                    break;
                case WorldCrossingRecord.Tombstone tombstone:
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.RedoTombstone(burned: tombstone.Burned, guest: tombstone.Guest, key: tombstone.Key));
                    break;
                case WorldCrossingRecord.Allocation allocation:
                    row.NextTransferId = Math.Max(
                        val1: row.NextTransferId,
                        val2: allocation.Next
                    );
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.Custody.Apply(record: allocation));
                    break;
                case WorldCrossingRecord.Hop or WorldCrossingRecord.HopDone or WorldCrossingRecord.HopAcked or WorldCrossingRecord.Recall or
                    WorldCrossingRecord.Noticed or WorldCrossingRecord.Release or WorldCrossingRecord.Retire or
                    WorldCrossingRecord.Stranded or WorldCrossingRecord.GraceElapsed:
                    row.Server.ExecuteAuthorityOperation(operation: () => row.Server.ApplyCustodyRecord(record: entry.Record));
                    break;
                default:
                    throw new ArgumentException(
                        message: $"crossing log for '{row.Name}' carries an undeclared record '{entry.Record.GetType().Name}'",
                        paramName: nameof(entries)
                    );
            }

            next = checked((next + 1UL));
            row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.ResumeCrossingSequence(next: next));
        }
    }

    private void RedoArrival(WorldInstance row, WorldCrossingArrival arrival) {
        var reason = string.Empty;
        var landed = row.Server.ExecuteAuthorityOperation(operation: () => row.Server.TransferEscrow.TryReland(
            arrival: arrival,
            reason: out reason,
            recorded: null
        ));

        if (!landed) {
            throw new InvalidOperationException(message: $"crossing recovery refused: transfer={arrival.Request.TransferId} from '{arrival.Request.SourceAuthority}' could not land again in '{row.Name}' — {reason}");
        }
    }
    private void RedoDeparture(WorldInstance row, WorldInDoubtTransferCheckpoint record) {
        var restored = PrepareInDoubtTransfers(
            records: [record],
            row: row
        );

        if (m_inDoubtTransfers.Any(predicate: pending => (string.Equals(
            a: pending.Transfer.SourceInstance,
            b: row.Name,
            comparisonType: StringComparison.Ordinal
        ) && (pending.Transfer.TransferId == record.TransferId)))) {
            throw new ArgumentException(
                message: $"crossing log for '{row.Name}' departs transfer {record.TransferId} twice",
                paramName: nameof(record)
            );
        }

        // The checkpoint may predate the cohort's departure: its members are detached again by identity, wherever they
        // stand. A member the checkpoint never held has nothing to detach.
        row.Server.ExecuteAuthorityOperation(operation: () => {
            // This log entry is newer than the checkpoint. Restore this authority's own departing state now, before
            // live writes resume, rather than adopting an old projection when an eventual abort returns the seat.
            // Restoring a checkpoint's retained transfer never does this: that catalog already includes later writes.
            for (var ordinal = 0; (ordinal < restored[0].Landed.Count); ordinal++) {
                var member = restored[0].Landed[ordinal];

                if (
                    (member.Profile is { } owned) &&
                    row.Server.Profiles.Owns(identity: owned) &&
                    (record.CommitMembers[ordinal].Profile is { } departing) &&
                    !owned.TryAdopt(
                        carried: WorldIdentity.FromProjection(defaults: row.Server.Definition.PlayerDefaults, projection: in departing),
                        reason: out var reason
                    ) &&
                    row.Server.Output.HasNarrationSink
                ) {
                    row.Server.Output.Narrate(
                        channel: "world.identity",
                        text: $"[world.identity: world:{owned.Id} recovered its departure but did not adopt everything it departed with — {reason}]"
                    );
                }
            }
            foreach (var member in record.Landed) {
                for (var slot = 0; (slot < row.Server.Population.Capacity); slot++) {
                    if (row.Server.Population.ResolveIncarnation(
                        authority: row.Server.AuthorityIdentity,
                        index: slot
                    ) != member.Mobility.Incarnation) {
                        continue;
                    }
                    // The rows the live departure dissolved, dissolved again — administration, as the live detach is.
                    foreach (var grant in member.SourceGrants) {
                        row.Server.Revoke(
                            actor: Principal.Console,
                            grant: grant
                        );
                    }
                    _ = row.Server.Population.TryDetachSeatForTransfer(
                        profile: out _,
                        slot: slot
                    );
                    row.Server.TransferEscrow.RecordDeparture(mobility: member.Mobility);
                    break;
                }
            }
        });

        m_inDoubtTransfers.AddRange(collection: restored);
        row.NextTransferId = Math.Max(
            val1: row.NextTransferId,
            val2: checked((record.TransferId + 1UL))
        );
        row.DrainedTransfers.DrainThrough(transferId: record.TransferId);
    }
    // Restores the members a settlement did not land; whichever cannot be restored now (its slot is taken) stays a
    // restore-only obligation of the source, retried at every drain and carried by its checkpoint.
    private bool RestoreOrRetain(InDoubtTransfer pending, WorldInstance source, List<LandedMember> members, List<WorldTransferCommitMember> commits) {
        if (RestoreDetachedMembers(
            commits: commits,
            members: members,
            source: source,
            transferId: pending.Transfer.TransferId
        )) {
            return true;
        }
        // Settled already, the row asks no destination: it owes only the restoration, neither a commit nor a rollback.
        var retained = pending with {
            CommitConfirmed = false,
            CommitMembers = commits,
            Landed = members,
            RestoreOnly = true,
            RollbackOnly = true,
        };

        retained.SettlementRecorded = true;
        m_inDoubtTransfers.Add(item: retained);
        return false;
    }
    private void RedoSettlement(WorldInstance row, WorldCrossingRecord.Settlement settlement) {
        var index = m_inDoubtTransfers.FindIndex(match: pending => (string.Equals(
            a: pending.Transfer.SourceInstance,
            b: row.Name,
            comparisonType: StringComparison.Ordinal
        ) && (pending.Transfer.TransferId == settlement.TransferId)));

        if (settlement.Arrived) {
            if (index >= 0) {
                // A member the settlement names neither landed nor retired is restored: a companion the destination
                // left out of the commit.
                var remaining = m_inDoubtTransfers[index];
                var unlanded = Enumerable.Range(start: 0, count: remaining.CommitMembers.Count).Where(predicate: ordinal => {
                    var id = MemberIdAt(commits: remaining.CommitMembers, ordinal: ordinal);

                    return !settlement.Landed.Contains(value: id) && !settlement.Retired.Contains(value: id);
                }).ToArray();

                m_inDoubtTransfers.RemoveAt(index: index);
                if (unlanded.Length > 0) {
                    RestoreOrRetain(
                        commits: [.. unlanded.Select(selector: ordinal => remaining.CommitMembers[ordinal])],
                        members: [.. unlanded.Select(selector: ordinal => remaining.Landed[ordinal])],
                        pending: remaining,
                        source: row
                    );
                }
            }
            foreach (var (incarnation, body) in PrepareForwardedBodies(
                row,
                settlement.Forwarded
            )) {
                if (m_forwardedBodies.Set(left: row.Server, right: incarnation, value: body, replaced: out var superseded)) {
                    (superseded.Authority as IDisposable)?.Dispose();
                }
            }
            ResolveForwardedRecoveries();
            return;
        }
        if (index < 0) {
            return;
        }

        var pending = m_inDoubtTransfers[index] with { RollbackOnly = true };
        var kept = Enumerable.Range(start: 0, count: pending.CommitMembers.Count).Where(predicate: ordinal => !settlement.Retired.Contains(value: MemberIdAt(commits: pending.CommitMembers, ordinal: ordinal))).ToArray();

        pending.SettlementRecorded = true;
        m_inDoubtTransfers.RemoveAt(index: index);
        RestoreOrRetain(
            commits: [.. kept.Select(selector: ordinal => pending.CommitMembers[ordinal])],
            members: [.. kept.Select(selector: ordinal => pending.Landed[ordinal])],
            pending: pending,
            source: row
        );
    }
}
