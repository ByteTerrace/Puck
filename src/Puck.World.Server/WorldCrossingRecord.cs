using Puck.Networking;
using Puck.World.Protocol;
namespace Puck.World.Server;

/// <summary>One destination arrival exactly as it landed: the reservation the source's cohort bound, the body indices
/// the destination assigned, and the commit that embodied the cohort there. The destination's tape carries it so a
/// replay lands the cohort again through the same escrow doors, and the destination's crossing log carries it so a
/// restarted destination lands it again before it answers anyone.</summary>
/// <param name="Request">The reservation request the lease was bound by.</param>
/// <param name="Slots">The destination body indices the reservation assigned, in member order.</param>
/// <param name="Members">The committed travelers, in member order.</param>
/// <param name="Readopted">The companions this arrival re-adopted at their home: each lands in its held slot and its
/// title comes home one epoch above the custody it left.</param>
/// <param name="Generations">The occupant generation each member took where it landed, in member order; empty before the
/// commit has landed it.</param>
/// <param name="Leased">The request-local ids the lease held when the commit landed only part of them, so the partial
/// verdict outlives the transaction's receipt; empty for an arrival that landed every leased member.</param>
/// <param name="Guest">Whether the destination's door admitted the source as a guest's session of a closed rewind
/// group. A recovery and a replay land the arrival as that, so the session's rows go when it holds nothing live
/// whether or not the escrow that lands it has a boundary.</param>
/// <param name="Identities">The decisions for members who proved a personal identity, keyed by request-local id.</param>
/// <remarks>Its wire form refuses an arrival no commit could have landed (<see cref="Fault"/>).</remarks>
[WireRecord(Check = nameof(CheckFault))]
public sealed partial record WorldCrossingArrival(
    [WireSent] WorldTransferReservationRequest Request,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int> Slots,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldTransferCommitMember> Members,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldEntityAddress>? Readopted = null,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int>? Generations = null,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int>? Leased = null,
    [WireSent] bool Guest = false,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldTransferMemberAdmission>? Identities = null
) {
    /// <summary>Returns why no commit could have landed an arrival — a cohort whose body indices and members do not
    /// pair with its travelers, an index outside every world's capacity or named twice, a traveler with no mobility
    /// identity, or a member whose carried motion has no sound shape — or <see langword="null"/> for a sound one.</summary>
    /// <param name="arrival">The arrival.</param>
    /// <returns>The fault, or <see langword="null"/>.</returns>
    public static string? Fault(WorldCrossingArrival arrival) {
        ArgumentNullException.ThrowIfNull(argument: arrival);

        var count = arrival.Request.Members.Count;

        if (count == 0) { return "arrival binds no traveler"; }
        if ((arrival.Slots.Count != count) || (arrival.Members.Count != count)) {
            return $"arrival binds {count} traveler(s) but carries {arrival.Slots.Count} slot(s) and {arrival.Members.Count} member(s)";
        }
        if (arrival.Identities is { Count: > 0 } identities) {
            var human = new HashSet<int>();
            for (var ordinal = 0; ordinal < count; ordinal++) {
                var member = arrival.Request.Members[ordinal];
                if (member.LandsHuman) { _ = human.Add(member.IdAt(ordinal)); }
            }
            if (!arrival.Request.PeerAdmission || identities.Any(identity => !human.Remove(identity.MemberId))) {
                return "arrival binds a personal admission to no unique human member";
            }
        }
        for (var index = 0; (index < count); index++) {
            if (arrival.Members[index].Proof is not null) { return "arrival retains an unverified member proof"; }
            var slot = arrival.Slots[index];

            if (((uint)slot) >= WorldBodiesLimits.IndexLimit) {
                return $"arrival traveler {(index + 1)} lands at body:{slot}, outside 0..{(WorldBodiesLimits.IndexLimit - 1)}";
            }
            for (var earlier = 0; (earlier < index); earlier++) {
                if (arrival.Slots[earlier] == slot) { return $"arrival lands two travelers at body:{slot}"; }
            }
            if (arrival.Request.Members[index].Mobility is null) { return $"arrival traveler {(index + 1)} carries no mobility identity"; }
            if (WorldTransferEscrow.CommitMemberFault(member: arrival.Members[index]) is { } fault) { return $"arrival traveler {(index + 1)} {fault}"; }
        }
        return null;
    }
    private static void CheckFault(ref WireReader reader, in WorldCrossingArrival arrival) {
        if (Fault(arrival: arrival) is { } fault) { reader.Fail(detail: fault, refusal: WireRefusal.PayloadMalformed); }
    }

    /// <summary>Gets the companions this arrival re-adopted at their home; empty for one that re-adopts none.</summary>
    public IReadOnlyList<WorldEntityAddress> Readopted { get; init; } = (Readopted ?? []);
    /// <summary>Gets the occupant generation each member took where it landed, in member order.</summary>
    public IReadOnlyList<int> Generations { get; init; } = (Generations ?? []);
    /// <summary>Gets the ids the lease held when the commit landed only part of them; empty when it landed them all.</summary>
    public IReadOnlyList<int> Leased { get; init; } = (Leased ?? []);
    /// <summary>Gets the handoff token this arrival committed under.</summary>
    public WorldTransferKey Key => new(
        SourceAuthority: Request.SourceAuthority,
        TransferId: Request.TransferId
    );
}
/// <summary>What one commit decided about an arrival it landed at least one traveler of: the occupant generation each
/// landed traveler's index took, in member order, whether the commit rolled those landings back, and the projection each
/// traveler that came home was bound to. A commit that stood landed every traveler. A rolled-back one landed the leading
/// travelers and then undid them, because the next member was refused or, with every member landed, because its arrival
/// record could not be made durable. A landing advances its index's generation, which outlives the rollback, so a
/// replay reproduces both. A traveler coming home binds its owned identity once that identity adopts what it carried,
/// which can refuse part of it, so the bound projection is the commit's decision too, and a replay binds it rather than
/// deciding the adoption again.</summary>
/// <param name="Generations">The generation each landed traveler's index took, in member order.</param>
/// <param name="RolledBack">Whether the commit rolled its landings back.</param>
/// <param name="Adopted">For a commit that stood, one entry per traveler in member order: the projection a traveler
/// coming home was bound to after its adoption, or <see langword="null"/> for one that did not come home. Empty for a
/// commit that rolled back, which adopts nothing.</param>
/// <param name="Readopted">The companions the commit re-adopted at their home; empty for one that rolled back.</param>
/// <param name="Bindings">For a commit that stood, one entry per traveler in member order: a companion's recorded
/// binding to the player member it follows, or <see langword="null"/> for a traveler that follows none.</param>
public sealed record WorldArrivalOutcome(IReadOnlyList<int> Generations, bool RolledBack, IReadOnlyList<WorldIdentityProjection?> Adopted, IReadOnlyList<WorldEntityAddress>? Readopted = null, IReadOnlyList<WorldCompanionBinding?>? Bindings = null) {
    /// <summary>Gets the companions the commit re-adopted at their home.</summary>
    public IReadOnlyList<WorldEntityAddress> Readopted { get; init; } = (Readopted ?? []);
    /// <summary>Gets each traveler's recorded binding, in member order; empty when none follows anyone.</summary>
    public IReadOnlyList<WorldCompanionBinding?> Bindings { get; init; } = (Bindings ?? []);
}
/// <summary>One crossing step an authority makes durable before the step becomes visible to its peer. Every authority
/// operation appends at most one record, so recovery finds the state between any two of them. A source records
/// its <see cref="Allocation"/> before it reserves under a transfer key, its <see cref="Departure"/> before it sends the
/// commit and its <see cref="Settlement"/> before it acknowledges; a destination records its <see cref="Lease"/> before
/// it accepts a reservation, its <see cref="Arrival"/> before it answers the commit, and a <see cref="Tombstone"/>
/// before it first answers <see cref="WorldTransferStatus.Missing"/> for a key whose death no earlier record shows.
/// Recovery restores the authority's latest checkpoint and redoes, in order, every record that checkpoint does not
/// reflect, so a crash at any step leaves the traveler arrived or never departed and never both, and leaves every key
/// leased at most once. A destination whose arrival record is <see cref="WorldCrossingDurability.Uncertain"/> answers
/// <see cref="WorldTransferStatus.Uncertain"/> until its recovery decides.</summary>
[WireRecord]
public abstract partial record WorldCrossingRecord {
    private WorldCrossingRecord() { }

    /// <summary>A destination landed a cohort.</summary>
    /// <param name="Value">The arrival as it landed.</param>
    [WireRecord, WireTag(0)]
    public sealed partial record Arrival([WireSent] WorldCrossingArrival Value) : WorldCrossingRecord;
    /// <summary>A destination leased a transfer key. Recovery leaves the key dead unless an arrival later in the log
    /// lands it, so no reservation can lease it again.</summary>
    /// <param name="Key">The leased key.</param>
    /// <param name="Floor">The source's settled floor the reservation carried
    /// (<see cref="WorldTransferReservationRequest.SourceFloor"/>).</param>
    /// <param name="Guest">Whether the door admitted the source as a guest's session of a closed rewind group.</param>
    [WireRecord, WireTag(3)]
    public sealed partial record Lease([WireSent] WorldTransferKey Key, [WireSent] ulong Floor, [WireSent] bool Guest = false) : WorldCrossingRecord;
    /// <summary>A destination is about to answer <see cref="WorldTransferStatus.Missing"/> for a key: from here no
    /// reservation leases it and no commit lands under it, and a live lease a recovered checkpoint holds for it dies.
    /// A commit that landed members and rolled them back names their slots, whose generations outlive the rollback, so
    /// recovery advances them as the landings did.</summary>
    /// <param name="Key">The dead key.</param>
    /// <param name="Burned">The body indices the refused commit landed at before it rolled them back; empty for a key
    /// that landed nothing.</param>
    /// <param name="Guest">Whether the key's source is a guest's session of a closed rewind group.</param>
    [WireRecord, WireTag(4)]
    public sealed partial record Tombstone([WireSent] WorldTransferKey Key, [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int>? Burned = null, [WireSent] bool Guest = false) : WorldCrossingRecord {
        /// <summary>Gets the body indices the refused commit landed at before it rolled them back.</summary>
        public IReadOnlyList<int> Burned { get; init; } = (Burned ?? []);
    }
    /// <summary>A source allocated every transfer id below <paramref name="Next"/>: recovery never mints one of them
    /// again. A crossing that sets out with companions names them here, before anything is sent under its key, so a key
    /// that never departs is abandoned on record and each companion's title authority is told.</summary>
    /// <param name="Next">The first id the source has not allocated.</param>
    /// <param name="Mint">The crossing minted under the allocation and the companions it set out with, or
    /// <see langword="null"/> for an allocation that minted no crossing with companions.</param>
    [WireRecord, WireTag(5)]
    public sealed partial record Allocation([WireSent] ulong Next, [WireSent] WorldTransferMint? Mint = null) : WorldCrossingRecord;
    /// <summary>A source detached a cohort and is about to send its commit. The transfer is in doubt from here until a
    /// settlement: recovery detaches the cohort again and asks the destination for the outcome.</summary>
    /// <param name="Transfer">The source's complete recovery record for the transfer.</param>
    [WireRecord, WireTag(1)]
    public sealed partial record Departure([WireSent] WorldInDoubtTransferCheckpoint Transfer) : WorldCrossingRecord;
    /// <summary>A source settled a departed transfer, per member: the landed members arrived, the retired ones were
    /// destroyed on home's definitive word, and every other member is restored to the slot it left.</summary>
    /// <param name="TransferId">The source-scoped transfer id the departure was recorded under.</param>
    /// <param name="Landed">The request-local ids of the members the destination landed.</param>
    /// <param name="Retired">The request-local ids of the unlanded members the source retired rather than restored.</param>
    /// <param name="Forwarded">The forwarding routes the settlement left for the cohort's admitted travelers.</param>
    [WireRecord, WireTag(2)]
    public sealed partial record Settlement(
        [WireSent] ulong TransferId,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int> Landed,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int> Retired,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldForwardedBodyCheckpoint> Forwarded
    ) : WorldCrossingRecord {
        /// <summary>Gets whether any member arrived.</summary>
        public bool Arrived => (Landed.Count > 0);
    }
    /// <summary>Home authorized the hop of every listed companion under one key; each entry is its own title's
    /// fact. From here the title is pending until the hop settles.</summary>
    /// <param name="Key">The crossing's transfer key.</param>
    /// <param name="From">The custodian the hop leaves.</param>
    /// <param name="To">The destination it lands at.</param>
    /// <param name="Members">Each granted companion with the epoch it leaves at and the epoch it lands at.</param>
    [WireRecord, WireTag(6)]
    public sealed partial record Hop(
        [WireSent] WorldTransferKey Key,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string From,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string To,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldCustodyHopMember> Members
    ) : WorldCrossingRecord;
    /// <summary>Home settled one companion's hop from the destination's authenticated word (or its own settlement for a
    /// hop of its own). A settlement that reaches home before its hop cancels that hop when it is recorded.</summary>
    /// <param name="Key">The hop's key.</param>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="Arrived">Whether the destination landed it.</param>
    [WireRecord, WireTag(7)]
    public sealed partial record HopDone([WireSent] WorldTransferKey Key, [WireSent] WorldEntityAddress Incarnation, [WireSent] bool Arrived) : WorldCrossingRecord;
    /// <summary>Home acknowledged this custodian's settlement notice for one companion's hop.</summary>
    /// <param name="Key">The hop's key.</param>
    /// <param name="Incarnation">The companion.</param>
    [WireRecord, WireTag(8)]
    public sealed partial record HopAcked([WireSent] WorldTransferKey Key, [WireSent] WorldEntityAddress Incarnation) : WorldCrossingRecord;
    /// <summary>Home recalled a companion that was away: its last committed image is embodied in the held slot at
    /// <paramref name="Epoch"/>, above every epoch home issued, and every pending hop of it is superseded.</summary>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="Epoch">The recall's epoch.</param>
    [WireRecord, WireTag(9)]
    public sealed partial record Recall([WireSent] WorldEntityAddress Incarnation, [WireSent] ulong Epoch) : WorldCrossingRecord;
    /// <summary>Home told the player of a recall or a release, discharging that notice.</summary>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="What">What the notice told.</param>
    /// <param name="Epoch">The recall's epoch, or zero for a release.</param>
    [WireRecord, WireTag(10)]
    public sealed partial record Noticed([WireSent] WorldEntityAddress Incarnation, [WireSent] WorldCustodyNotice What, [WireSent] ulong Epoch) : WorldCrossingRecord;
    /// <summary>A definition install removed the placement's role: the title is released (once its pending hop, if
    /// any, resolves).</summary>
    /// <param name="Incarnation">The companion.</param>
    [WireRecord, WireTag(11)]
    public sealed partial record Release([WireSent] WorldEntityAddress Incarnation) : WorldCrossingRecord;
    /// <summary>A custodian destroyed its embodied copy on home's definitive answer.</summary>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="Cause">What home answered.</param>
    [WireRecord, WireTag(12)]
    public sealed partial record Retire([WireSent] WorldEntityAddress Incarnation, [WireSent] WorldCustodyRetireCause Cause) : WorldCrossingRecord;
    /// <summary>A custodian found a companion separated with no way home during the player's
    /// <paramref name="Visit"/>th visit here: its grace window runs to <paramref name="DeadlineTick"/>.</summary>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="Visit">The visit the stranding belongs to.</param>
    /// <param name="DeadlineTick">The custodian tick the grace window ends at.</param>
    [WireRecord, WireTag(13)]
    public sealed partial record Stranded([WireSent] WorldEntityAddress Incarnation, [WireSent] int Visit, [WireSent] ulong DeadlineTick) : WorldCrossingRecord;
    /// <summary>A stranded companion's grace window passed.</summary>
    /// <param name="Incarnation">The companion.</param>
    /// <param name="Visit">The visit the stranding belongs to.</param>
    [WireRecord, WireTag(14)]
    public sealed partial record GraceElapsed([WireSent] WorldEntityAddress Incarnation, [WireSent] int Visit) : WorldCrossingRecord;
}
/// <summary>One record in an authority's crossing log, in the order the authority made it durable.</summary>
/// <param name="Sequence">The authority's crossing sequence: dense from zero, never reused, and captured by every
/// checkpoint as the first sequence that checkpoint does not reflect.</param>
/// <param name="Tick">The authority tick the record was made at.</param>
/// <param name="Record">The record.</param>
public readonly record struct WorldCrossingEntry(ulong Sequence, ulong Tick, WorldCrossingRecord Record);
/// <summary>What became of one crossing record: what a crossing log answers about an append, and what an authority's
/// crossing door answers a step.</summary>
public enum WorldCrossingDurability : byte {
    /// <summary>The record is durable; recovery redoes it.</summary>
    Durable = 0,

    /// <summary>The record did not land and never will; recovery cannot see it.</summary>
    Refused = 1,

    /// <summary>The record may or may not be durable, and only a later activation's recovery from the log can tell.
    /// The authority records nothing more until it recovers: a later record would take the same sequence.</summary>
    Uncertain = 2,

    /// <summary>The authority's door only, never a log: the step's record is in flight to the log, or another step's
    /// record is, and the step waits. Nothing the step would do once its record is durable has happened yet; the
    /// authority learns the record's fate at a later tick boundary and the step resumes from there.</summary>
    Pending = 3,
}
/// <summary>A crossing log's answer about one append.</summary>
/// <param name="Durability">What became of the record: <see cref="WorldCrossingDurability.Durable"/>,
/// <see cref="WorldCrossingDurability.Refused"/> or <see cref="WorldCrossingDurability.Uncertain"/>, never
/// <see cref="WorldCrossingDurability.Pending"/>.</param>
/// <param name="Reason">Why the record is not known to be durable, when it is not; empty otherwise.</param>
public readonly record struct WorldCrossingAppend(WorldCrossingDurability Durability, string Reason) {
    /// <summary>Gets the answer for a record that is durable.</summary>
    public static WorldCrossingAppend Durable => new(Durability: WorldCrossingDurability.Durable, Reason: string.Empty);
}
/// <summary>The durable log an authority writes its crossing records ahead through. An implementation answers only
/// once it knows what became of the record, and refuses an append from an activation its store has fenced off, so a
/// superseded authority can never claim a step its successor will not recover. An authority with no log installed
/// records nothing and keeps no crossing beyond its own process. The authority never blocks on an answer: an append
/// that completes synchronously is acted on at once, and one that does not parks its step until the answer arrives
/// (<see cref="WorldServer.RecordCrossing"/>). The authority sends at most one record at a time, so the sequence stays
/// dense whatever the log answers.</summary>
public interface IWorldCrossingLog {
    /// <summary>Appends one record and reports what became of it, now or later.</summary>
    /// <param name="entry">The record and its sequence.</param>
    /// <returns><see cref="WorldCrossingDurability.Durable"/> once the record is durable,
    /// <see cref="WorldCrossingDurability.Refused"/> when it certainly did not land, or
    /// <see cref="WorldCrossingDurability.Uncertain"/> when the store's answer was lost.</returns>
    ValueTask<WorldCrossingAppend> Append(in WorldCrossingEntry entry);
}
