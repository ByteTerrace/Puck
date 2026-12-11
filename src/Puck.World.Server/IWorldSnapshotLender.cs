using Puck.World.Protocol;

namespace Puck.World.Server;

// The storage one built snapshot lends its subscribers: its entries, the action-state register file their State slices
// point into, its lattice runs and its document-cell writes.
internal sealed class WorldSnapshotStorage {
    public EntitySnapshot[] Entries { get; set; } = [];
    public long[] State { get; set; } = [];
    public WorldFieldChangeBuffer Fields { get; } = new();
    public DocumentCellDelta[] Cells { get; set; } = [];

    // Whether a snapshot's lattice runs or document cells live in this storage.
    public bool HoldsCells(in WorldSnapshot snapshot) => (Fields.Lends(changes: snapshot.Fields) ||
        (!snapshot.DocumentCells.IsEmpty && System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory: snapshot.DocumentCells, segment: out var segment) &&
            ReferenceEquals(objA: segment.Array, objB: Cells)));
}

// The owner of the storage a built snapshot lends, which hands that storage to the outbox for as long as a recorded
// delivery holds it, instead of the outbox copying it. The owner builds its next snapshot into other storage, and the
// outbox returns the surrendered storage once the last record holding it is replayed.
//
// Invariant: storage the owner surrendered is written by no one until it is returned. Enforced by the owner forgetting
// the storage in Surrender and taking storage for its next snapshot only from what Return handed back or from new
// arrays; the outbox's loans are the only callers, and a loan reads the storage and never writes it.
internal interface IWorldSnapshotLender {
    // Whether the entries live in the storage the owner still holds: those of the snapshot it built last.
    bool Lends(ReadOnlyMemory<EntitySnapshot> entries);
    // Whether a state-only delivery's nonempty runs or cells live in the storage still held by the carrier.
    bool LendsCells(in WorldSnapshot snapshot);
    // Gives up the storage the owner's last snapshot lends; the owner builds its next snapshot elsewhere.
    WorldSnapshotStorage Surrender();
    // Hands surrendered storage back for the owner to build a later snapshot into. Safe from any thread.
    void Return(WorldSnapshotStorage storage);
}
