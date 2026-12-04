using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The escrow's own checkpointed state — every table this row's slice owns, and the first crossing sequence
/// the checkpoint does not reflect, which is where recovery starts redoing the authority's crossing log.</summary>
/// <param name="Leases">The live reservation leases.</param>
/// <param name="Committed">The committed transactions whose exact-retry payload is retained.</param>
/// <param name="LatestCommittedTransfer">Each traveler incarnation's latest committed transfer here.</param>
/// <param name="MobilityLeases">The traveler incarnations a live lease holds, with the epoch it expects.</param>
/// <param name="MobilityAdmissions">The authenticated source aliases of admitted travelers.</param>
/// <param name="BorderAdmissions">The arrived bodies still consuming their border's capacity.</param>
/// <param name="CrossingSequence">The first crossing sequence the checkpoint does not reflect.</param>
/// <param name="SpentKeys">The transfer-key ledger: every key above its source's floor that holds nothing live here any
/// more, whether it committed, and whether its death is recoverable from the crossing log.</param>
/// <param name="Floors">Each source namespace's highest settled floor.</param>
/// <param name="Custody">Every custody record the authority folded, in fold order
/// (<see cref="WorldCompanionCustody.History"/>); a restore folds them again through the same reducer.</param>
/// <param name="RewindBaseline">The authority namespaces of the closed rewind group this image is a recovery point
/// of, or empty for an ordinary image. Restoring an image that carries them ends every traveler minted outside them
/// and every row of a source outside them, inside the restore, so each reader of the same bytes restores the same
/// world. A live capture never sets it; only a recovery point's capture does
/// (<see cref="WorldReleaseRewindBoundary.Baseline"/>).</param>
/// <param name="Guests">The source namespaces the door admitted as guests' sessions of a closed rewind group and that
/// still hold a row, in ordinal order. The restored ledger drops a session's rows when it holds nothing live by this
/// mark, whether or not the world that restores it has a boundary.</param>
/// <param name="Departures">Every traveller the authority sent away and has not landed again since, with the ownership
/// epoch it left at, oldest first: the evidence a return to this authority lands by.</param>
[WireRecord(Check = nameof(CheckCustody))]
public sealed partial record WorldTransferEscrowCheckpoint(
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<WorldTransferLeaseCheckpoint> Leases,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<WorldTransferCommittedCheckpoint> Committed,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<(WorldEntityAddress Incarnation, WorldTransferKey Transfer)> LatestCommittedTransfer,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<(WorldEntityAddress Incarnation, WorldTransferKey Transfer, ulong ExpectedEpoch)> MobilityLeases,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(string SourceAuthority, WorldEntityAddress Incarnation, ulong Epoch, Principal Principal)> MobilityAdmissions,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(int Slot, string Border)> BorderAdmissions,
    [WireSent] ulong CrossingSequence,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<(WorldTransferKey Key, bool Committed, bool Durable)> SpentKeys,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<(string SourceAuthority, ulong Floor)> Floors,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<WorldCrossingRecord>? Custody = null,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<string>? RewindBaseline = null,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<string>? Guests = null,
    [WireSent(Cap = WorldTransferEscrowCheckpoint.MaxRows)] IReadOnlyList<(WorldEntityAddress Incarnation, ulong Epoch)>? Departures = null
) {
    /// <summary>The most rows one escrow table holds. Every row is keyed by a body index, a traveler incarnation or a
    /// source this authority admitted a traveler from, or by a transfer key whose cohort holds one, so no table outgrows
    /// the body index space (<see cref="WorldBodiesLimits.IndexLimit"/>).</summary>
    public const int MaxRows = WorldBodiesLimits.IndexLimit;

    // A restore folds the custody history again through the same reducer, so it holds only records the reducer folds.
    private static void CheckCustody(ref WireReader reader, in WorldTransferEscrowCheckpoint escrow) {
        foreach (var record in escrow.Custody) {
            if ((record is null) || !WorldCompanionCustody.Folds(record: record)) {
                reader.Fail(detail: "escrow custody history carries a record the custody reducer does not fold", refusal: WireRefusal.PayloadMalformed);
                return;
            }
        }
    }

    /// <summary>Gets every traveller the authority sent away and has not landed again since, oldest first.</summary>
    public IReadOnlyList<(WorldEntityAddress Incarnation, ulong Epoch)> Departures { get; init; } = (Departures ?? []);
    /// <summary>Gets the source namespaces admitted as guests' sessions that still hold a row.</summary>
    public IReadOnlyList<string> Guests { get; init; } = (Guests ?? []);
    /// <summary>Gets every custody record the authority folded, in fold order.</summary>
    public IReadOnlyList<WorldCrossingRecord> Custody { get; init; } = (Custody ?? []);
    /// <summary>Gets the authority namespaces of the closed rewind group this image is a recovery point of, or empty
    /// for an ordinary image.</summary>
    public IReadOnlyList<string> RewindBaseline { get; init; } = (RewindBaseline ?? []);
}
