using Puck.Commands;
using System.Numerics;

using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One buffered live-edit op awaiting the next <c>Step</c>'s drain — the checkpointed mirror of
/// <c>WorldServer</c>'s own private <c>WorldPendingOp</c> union, carrying the identical payload under a public shape a
/// checkpoint's record graph can hold.</summary>
[WireRecord]
public abstract partial record WorldPendingOpCheckpoint {
    /// <summary>A buffered document mutation. An external submission keeps the live actor restriction, so its mutation
    /// is the submitted form, not the journal's committed one.</summary>
    [WireRecord, WireTag(0)]
    public sealed partial record Mutate(
        [WireSent, WireLeaf(typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteSubmittedMutation), nameof(WorldAuthorityCheckpointCodec.ReadSubmittedMutation),
            nameof(WorldAuthorityCheckpointCodec.SubmittedMutationSize), WorldAuthorityCheckpointCodec.LeafBlockMinimumBytes)] WorldMutation Mutation,
        [WireSent] int ConnectionId, [WireSent] long CorrelationId, [WireSent] long SourceAddonInstanceId, [WireSent] ushort ActOrdinal) : WorldPendingOpCheckpoint;
    /// <summary>A buffered whole-document rebuild-and-swap.</summary>
    [WireRecord, WireTag(1)]
    public sealed partial record Rebuild([WireSent] WorldRebuildRequest Request, [WireSent] Principal Principal, [WireSent] int ConnectionId, [WireSent] long CorrelationId,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string? ExpectedContentHash, [WireSent(Cap = WireLimits.MaxStringBytes)] string? PreparationFailure) : WorldPendingOpCheckpoint;
    /// <summary>A buffered journal undo or redo.</summary>
    [WireRecord, WireTag(2)]
    public sealed partial record Undo([WireSent] int Count, [WireSent] Principal Principal, [WireSent] int ConnectionId, [WireSent] long CorrelationId, [WireSent] bool Redo = false) : WorldPendingOpCheckpoint;
}
/// <summary>One landed member's checkpointed state — the subset of the host engine's own private
/// <c>WorldInstanceHost.LandedMember</c> that a co-hosted <c>Committed</c> resolution
/// (<c>WorldInstanceHost.PublishCommittedTransfer</c>) and an <c>Aborted</c>/<c>Missing</c> rollback
/// (<c>WorldInstanceHost.RestoreDetachedMember</c>) each read on restore. Two of the live type's fields are
/// deliberately absent: <c>Profile</c> is re-derived from the corresponding entry of
/// <see cref="WorldInDoubtTransferCheckpoint.CommitMembers"/> at the SAME ordinal (both lists are built from the one
/// <c>profile</c> local in the same detach loop, so the two never disagree), and <c>SourcePrincipal</c> is stamped at
/// construction but read by neither resolution path — a value nothing downstream reads earns no place in the
/// checkpoint.</summary>
/// <param name="SourceSlot">The source row's own local seat this member detached from.</param>
/// <param name="TargetSlot">The destination's reserved body index this member is bound for.</param>
/// <param name="BodyColor">The source body's exact rendered material color, preserved across a rollback.</param>
/// <param name="Position">The member's exact SOURCE pose position at detach — the rollback anchor, distinct from
/// <see cref="WorldTransferCommitMember.Position"/>'s (possibly frame-mapped) ARRIVAL pose.</param>
/// <param name="Yaw">The member's exact SOURCE yaw at detach — see <paramref name="Position"/>.</param>
/// <param name="DynamicState">The member's captured <c>WorldBodyTransferState</c> at detach (velocity, dash
/// overlay, in-flight timed presses) — the rollback restores this verbatim.</param>
/// <param name="Designations">The member's captured designation rows at detach.</param>
/// <param name="Peer">The member's peer admission record when it detached from the PEER range, or
/// <see langword="null"/> for a local seat — read by a co-hosted commit resolution to decide whether an onward
/// forwarded arm is owed.</param>
/// <param name="AdmissionGrants">The peer's own admission grant templates, re-installed on a rollback.</param>
/// <param name="SourceGrants">The exact source-held grant rows this member carried, re-administered on a
/// rollback.</param>
/// <param name="Mobility">The member's stable mobility identity, at the epoch it held when it detached — advanced
/// once more by a co-hosted commit resolution when it mints the onward forwarded arm's lease.</param>
/// <param name="FollowedSeatMask">Local roster slots following this member at detach. Retained through partial
/// route publication so a retry cannot vacate a participant whose route already moved.</param>
/// <param name="Companion">What the member carries as a companion (its role, the member it follows, its title authority,
/// driver and custody ticket), or <see langword="null"/> for a traveler that is not one.</param>
/// <param name="Shed">Whether a stranded custodian detached the companion into this departure as a durable return
/// toward home, with no body left here.</param>
[WireRecord]
public sealed partial record WorldLandedMemberCheckpoint(
    [WireSent] int SourceSlot,
    [WireSent] int TargetSlot,
    [WireSent] Vector3 BodyColor,
    [WireSent] FixedVector3 Position,
    [WireSent] FixedQ4816 Yaw,
    [WireSent] WorldBodyTransferState DynamicState,
    [WireSent(Cap = WorldTargetRegisterTable.MaxRegisters)] IReadOnlyList<WorldTargetDesignation> Designations,
    [WireSent] WorldPeerEventEntry? Peer,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldAdmissionGrant> AdmissionGrants,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldGrant> SourceGrants,
    [WireSent] WorldMobilityIdentity Mobility,
    [WireSent] byte FollowedSeatMask = 0,
    [WireSent] WorldTransferCompanion? Companion = null,
    [WireSent] bool Shed = false
);
/// <summary>One unresolved or publication-pending transfer's checkpointed state, addressed as data — never the live
/// <see cref="WorldInstanceHost"/> peer handle a restore re-materializes on demand.</summary>
/// <param name="SourceInstance">The source row's own registry name.</param>
/// <param name="TransferId">The transfer id, scoped to <paramref name="SourceInstance"/>.</param>
/// <param name="TargetName">The destination's diagnostic or registry name, or null when unknown. A name is not
/// proof of authority identity and cannot bind a restored transaction by itself.</param>
/// <param name="TargetAuthority">The target row's required authority identity. Its registry name or endpoint alone
/// cannot prove that a later peer is the authority that accepted this transaction.</param>
/// <param name="TargetEndpoint">The target row's own federation endpoint (host:port) when the target was REMOTE at
/// capture time, or <see langword="null"/> for a co-hosted target — not re-derivable (a remote peer call's endpoint
/// is live connection state). Unresolved endpoints remain checkpointed until a matching authority is available.</param>
/// <param name="Spawned">Whether this crossing minted a fresh destination instance.</param>
/// <param name="SourceDeadlineTick">The source authority tick past which this in-doubt transfer's retry ceiling is
/// reached.</param>
/// <param name="CohortSize">The original cohort size, including members already restored during rollback.</param>
/// <param name="CommitMembers">The exact commit payload a retried <c>Commit</c> call must resubmit — the data
/// <c>WorldInstanceHost.ReconcileInDoubtTransfers</c> needs to retry a still-<c>Reserved</c> destination correctly;
/// without it a restore could only ask <c>TryStatus</c>, never drive a reservation to resolution itself. For a
/// rollback-only row, only remaining members' paired profile payloads survive and are never submitted.</param>
/// <param name="Landed">The remaining members' rollback states — see <see cref="WorldLandedMemberCheckpoint"/>.</param>
/// <param name="RollbackOnly">A non-commit has been established. Remaining member pairs are restoration work only;
/// they must never be sent to Commit, even if a destination lease remains live.</param>
/// <param name="Continuation">The source boundary and resolver bookkeeping needed after the verdict, or
/// <see langword="null"/> for a transfer without boundary or resolver context.</param>
/// <param name="TargetDefinitionJson">The captured destination definition used to construct a remote peer before
/// its next observation; required for a remote endpoint and null for a local destination.</param>
/// <param name="CommitConfirmed">A destination commit is known. Only source-side publication remains; status,
/// commit, and rollback must never run again, including after another checkpoint restore.</param>
/// <param name="RestoreOnly">The crossing is settled and the remaining members are the ones its settlement did not land
/// whose restoration failed (their slot was taken meanwhile): only their restoration remains, and the destination is
/// never asked again.</param>
[WireRecord]
public sealed partial record WorldInDoubtTransferCheckpoint(
    [WireSent(Cap = WireLimits.MaxStringBytes)] string SourceInstance,
    [WireSent] ulong TransferId,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? TargetName,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string TargetAuthority,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? TargetEndpoint,
    [WireSent] bool Spawned,
    [WireSent] ulong SourceDeadlineTick,
    [WireSent] int CohortSize,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldTransferCommitMember> CommitMembers,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldLandedMemberCheckpoint> Landed,
    [WireSent] bool RollbackOnly = false,
    [WireSent] WorldTransferContinuationCheckpoint? Continuation = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[]? TargetDefinitionJson = null,
    [WireSent] bool CommitConfirmed = false,
    [WireSent] bool RestoreOnly = false
);
/// <summary>Preserves the source-side completion of an unresolved crossing. Arrival motion and action continuity
/// are already in the exact commit payload; these fields instead own rollback clamping and outcome narration.</summary>
/// <param name="CohortSlots">The original source slots, including members already restored during partial rollback.</param>
/// <param name="SourceSlot">The slot that initiated the crossing.</param>
/// <param name="Border">The source boundary identity.</param>
/// <param name="AdjacencyCounterpart">The reciprocal adjacency name, or null for portal furniture.</param>
/// <param name="SourceCrossingPoint">The exact fixed-point source boundary intersection.</param>
/// <param name="SourceFrame">The source boundary frame captured before departure, or null for spawn travel.</param>
/// <param name="DestinationName">The resolved authored destination name, or null for console travel.</param>
/// <param name="ScopeKey">The resolver's captured scope key, or null for console travel.</param>
/// <param name="GenerationId">The resolver's captured generation, or null for console travel.</param>
[WireRecord]
public sealed partial record WorldTransferContinuationCheckpoint(
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int> CohortSlots,
    [WireSent] int SourceSlot,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string Border,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? AdjacencyCounterpart,
    [WireSent] FixedVector3 SourceCrossingPoint,
    [WireSent] WorldFaceFrame? SourceFrame,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? DestinationName,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? ScopeKey,
    [WireSent] ulong? GenerationId
);
/// <summary>One forwarded body's checkpointed state, addressed as data — the destination identity and mobility
/// credential a restore re-materializes a fresh <see cref="IWorldForwardedAuthority"/> arm from, never the live
/// arm itself (which holds a lease id or a lane no checkpoint may carry).</summary>
/// <param name="SourceIncarnation">The traveler's durable origin identity and the source route table key.</param>
/// <param name="DestinationAddress">The destination hop's authority and body index, with generation zero as an
/// unresolved route marker. The live generation is resolved through the mobility credential.</param>
/// <param name="DestinationBodyIndex">The destination-local body index, matching DestinationAddress.Index.</param>
/// <param name="Mobility">The traveler's incarnation and committed ownership epoch at this hop.</param>
/// <param name="SourceAuthority">The source authority namespace that authenticated the transfer, preserved across restarts.</param>
/// <param name="DestinationEndpoint">The remote IP endpoint, or null for a local-only destination.</param>
/// <param name="DestinationDefinitionJson">The serialized remote definition, present exactly when DestinationEndpoint
/// is present. Restore copies it into a definition before installing host state.</param>
[WireRecord]
public sealed partial record WorldForwardedBodyCheckpoint(
    [WireSent] WorldEntityAddress SourceIncarnation,
    [WireSent] WorldEntityAddress DestinationAddress,
    [WireSent] int DestinationBodyIndex,
    [WireSent] WorldMobilityIdentity Mobility,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string SourceAuthority,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? DestinationEndpoint = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[]? DestinationDefinitionJson = null
);
/// <summary>One row's slice of the host engine's cross-instance tables — everything <see cref="WorldInstanceHost"/>
/// owns on this row's behalf that a later tick reads and nothing on the restore path re-derives. Every table is keyed
/// by a body index, a transfer this row's bodies took part in or a portal seat, so none holds more rows than a world
/// has body indices (<see cref="WorldBodiesLimits.IndexLimit"/>). Beside them ride the session resolver's generation
/// counter and the keys it gives this row (<see cref="WorldSessionResolver.DescribeRunning"/>), and where each of the
/// row's followed rows stands against its leader (<see cref="WorldFollowCheckpoint"/>), one entry per authored row.</summary>
[WireRecord]
public sealed partial record WorldAuthorityHostRowCheckpoint(
    [WireSent] ulong ScheduleAccumulatorTicks,
    [WireSent] ulong ElapsedEngineTicks,
    [WireSent] bool IsPaused,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(string PlacementId, string FaceName, int Seat)> PortalOccupancy,
    [WireSent] ulong NextTransferId,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldInDoubtTransferCheckpoint> InDoubtTransfers,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldForwardedBodyCheckpoint> ForwardedBodies,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<ulong> AppliedTransferIds,
    [WireSent] ulong? AppliedTransferHighWater,
    [WireSent] int FreshCounter,
    [WireSent] bool Retained,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<(int Seat, ulong TransferId)> AnnouncedCrossingHolds,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(int Seat, string Border)> SeededArrivals,
    [WireSent] bool Stopping = false,
    [WireSent] ulong NextGenerationId = 1UL,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<WorldSessionGeneration>? Generations = null,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxAuthoredRows)] IReadOnlyList<WorldFollowCheckpoint>? Follows = null
) {
    /// <summary>Gets a detached row with no scheduling residue, transfers, or portal history. Used by a replay
    /// shadow that owns no host-side activity.</summary>
    public static WorldAuthorityHostRowCheckpoint Empty { get; } = new(
        AnnouncedCrossingHolds: [],
        AppliedTransferHighWater: null,
        AppliedTransferIds: [],
        ElapsedEngineTicks: 0,
        ForwardedBodies: [],
        FreshCounter: 0,
        InDoubtTransfers: [],
        IsPaused: false,
        NextTransferId: 0,
        PortalOccupancy: [],
        Retained: false,
        ScheduleAccumulatorTicks: 0,
        SeededArrivals: []
    );
}
/// <summary>Where one followed row (<see cref="WorldStateFollow"/>) stands against its leader, as its row's checkpoint slice
/// carries it, so a restored follower reads exactly what the run it was captured from reads, tick for tick: the
/// leader it was measured against, the leader's ticks ahead of this authority's, the line last adopted at a tick's value,
/// the line last observed, and a delayed follow's lines in flight, oldest first, each with the tick it arrives at. A
/// restore that finds another leader answering drops it, as a live leader change does.</summary>
/// <param name="Row">The followed row's name.</param>
/// <param name="LeaderInstance">The instance or remote authority name the leader was read under.</param>
/// <param name="LeaderGeneration">The generation the leader was read under.</param>
/// <param name="Adopted">Whether the row has adopted or observed a line, which fixes <paramref name="LeaderAhead"/>.</param>
/// <param name="LeaderAhead">The leader's simulation ticks ahead of this authority's.</param>
/// <param name="Inexact">The line last adopted at a tick's value because this authority's clock could not carry it yet,
/// or <see langword="null"/>.</param>
/// <param name="Observed">The line a delayed follow last observed, or <see langword="null"/>.</param>
/// <param name="InFlight">A delayed follow's lines in flight, oldest first, each with this authority's tick it arrives
/// at.</param>
[WireRecord]
public sealed partial record WorldFollowCheckpoint(
    [WireSent(Cap = WireLimits.MaxStringBytes)] string Row,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string LeaderInstance,
    [WireSent] ulong LeaderGeneration,
    [WireSent] bool Adopted,
    [WireSent] long LeaderAhead,
    [WireSent] WorldFollowLineCheckpoint? Inexact,
    [WireSent] WorldFollowLineCheckpoint? Observed,
    [WireSent(Cap = WorldAdjacencyFields.MaxFollowValuesInFlight)] IReadOnlyList<WorldFollowArrivalCheckpoint> InFlight
);
/// <summary>One line of a delayed follow in flight: the tick it arrives at and the line.</summary>
/// <param name="DueTick">This authority's simulation tick the line arrives at.</param>
/// <param name="Line">The line.</param>
[WireRecord]
public sealed partial record WorldFollowArrivalCheckpoint(
    [WireSent] ulong DueTick,
    [WireSent] WorldFollowLineCheckpoint Line
);
/// <summary>A leader's line as a followed row reads it: its base and epoch on the leader's engine ticks, the advance a
/// row of this world carries it with, its envelope, the leader's value, and how far the leader's engine ticks stand ahead
/// of this authority's.</summary>
/// <param name="Base">The line's stored base, raw.</param>
/// <param name="Epoch">The leader's engine tick the base stands at.</param>
/// <param name="AdvanceNumerator">The carried advance's per-second numerator, or <see langword="null"/> for a line that
/// holds still or that no row here can carry.</param>
/// <param name="AdvanceDenominator">The carried advance's per-second denominator; zero without an advance.</param>
/// <param name="Uncarried">Whether the leader's line moves by a trait no row here carries.</param>
/// <param name="Min">The envelope's floor, raw, or <see langword="null"/>.</param>
/// <param name="Max">The envelope's ceiling, raw, or <see langword="null"/>.</param>
/// <param name="Value">The leader's value at the tick standing beside the one the line is adopted at, raw.</param>
/// <param name="Shift">The leader's engine ticks ahead of this authority's, a signed 128-bit count in two's
/// complement.</param>
[WireRecord]
public sealed partial record WorldFollowLineCheckpoint(
    [WireSent] long Base,
    [WireSent] long Epoch,
    [WireSent] long? AdvanceNumerator,
    [WireSent] long AdvanceDenominator,
    [WireSent] bool Uncarried,
    [WireSent] long? Min,
    [WireSent] long? Max,
    [WireSent] long Value,
    [WireSent] UInt128 Shift
);
/// <summary>
/// A full simulation-state image of one <see cref="WorldServer"/> and the subsystems it owns, plus this row's slice
/// of the host engine — see <see cref="WorldServer.TryCaptureCheckpoint"/> for the capture point, the arm gate, and
/// what each section excludes and why. <see cref="WorldAuthorityCheckpoint.Fields"/> is present exactly when the
/// captured definition declares a field lattice. An image never holds an owned identity: the account is an identity's
/// only truth, so restoring a world, seeking its history or replaying it never writes or rolls back a character, and a
/// seat's identity rides the population as the projection its body carries.
/// </summary>
public sealed record WorldAuthorityCheckpoint(
    WorldServerCheckpoint Server,
    WorldPopulationCheckpoint Population,
    WorldGrantsCheckpoint Grants,
    WorldTransferEscrowCheckpoint Escrow,
    WorldInputHoldCheckpoint InputHold,
    WorldEventFeedCheckpoint EventFeed,
    WorldAuthorityHostRowCheckpoint HostRow,
    IReadOnlyList<WorldFieldRegionCheckpoint>? Fields = null,
    ArenaSearchCheckpoint? Search = null,
    WorldBoardEnforcementCheckpoint? BoardEnforcement = null,
    WorldMachineHostCheckpoint? Machines = null,
    byte[]? Addons = null
);
