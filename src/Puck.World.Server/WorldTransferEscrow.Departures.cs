using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldTransferEscrow {
    // Every traveller this authority sent away and has not landed again since, with the ownership epoch it left at, in
    // departure order. A departure is recorded where a crossing detaches its body (WorldServer.DetachForTransfer, and a
    // crossing log's redo of a departure) and forgotten where the body comes back (a rollback restoring it, or a landing
    // here) or is retired for good. It is checkpointed with the escrow, so a replay and a recovery hold the same table
    // as the live authority without asking any other.
    private readonly LinkedList<(WorldEntityAddress Incarnation, ulong Epoch)> m_departureOrder = [];
    private readonly Dictionary<WorldEntityAddress, LinkedListNode<(WorldEntityAddress Incarnation, ulong Epoch)>> m_departures = new();

    /// <summary>Records that a traveller left this authority at <paramref name="mobility"/>'s epoch, replacing any
    /// earlier departure of the same incarnation. The table keeps the latest
    /// <see cref="WorldTransferEscrowCheckpoint.MaxRows"/> departures; past that it forgets the oldest, whose traveller
    /// then takes its origin door's fallback rather than coming back here. The caller holds the authority gate.</summary>
    /// <param name="mobility">The traveller's credential as it departs.</param>
    internal void RecordDeparture(in WorldMobilityIdentity mobility) {
        ForgetDeparture(incarnation: mobility.Incarnation);
        if (m_departures.Count >= WorldTransferEscrowCheckpoint.MaxRows) {
            ForgetDeparture(incarnation: m_departureOrder.First!.Value.Incarnation);
        }
        m_departures[mobility.Incarnation] = m_departureOrder.AddLast(value: (mobility.Incarnation, mobility.Epoch));
    }
    /// <summary>Forgets a traveller's departure: it is back here, or it no longer exists anywhere.</summary>
    /// <param name="incarnation">The traveller's incarnation.</param>
    internal void ForgetDeparture(WorldEntityAddress incarnation) {
        if (m_departures.Remove(key: incarnation, value: out var node)) {
            m_departureOrder.Remove(node: node);
        }
    }
    // The one door a return lands by: a world lands a member as a return to its origin only if it recorded that member's
    // departure, and the member comes back at a later ownership epoch than the one it left at, so a return names a
    // traveller this world sent away and holds it as it stands after leaving. The epoch is compared, not matched: a
    // traveller that walked on across seams after it left carries a later epoch and no further door, and comes back
    // honestly. A forged way back that names this world for a traveller it never sent, or replays one that came back
    // already, is refused here, whoever sends it.
    private bool Departed(in WorldMobilityIdentity mobility) =>
        (m_departures.TryGetValue(key: mobility.Incarnation, value: out var node) && (mobility.Epoch > node.Value.Epoch));

    // The departures as a checkpoint carries them, oldest first.
    private IReadOnlyList<(WorldEntityAddress Incarnation, ulong Epoch)> CaptureDepartures() => [.. m_departureOrder];
    private void RestoreDepartures(IReadOnlyList<(WorldEntityAddress Incarnation, ulong Epoch)> departures) {
        m_departures.Clear();
        m_departureOrder.Clear();
        foreach (var (incarnation, epoch) in departures) {
            RecordDeparture(mobility: new WorldMobilityIdentity(DepartedFrom: incarnation, Epoch: epoch, Incarnation: incarnation));
        }
    }
}
