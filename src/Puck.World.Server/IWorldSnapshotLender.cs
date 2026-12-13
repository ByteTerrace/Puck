using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.World.Protocol;

namespace Puck.World.Server;

// The storage one built snapshot lends its subscribers: its entries, the action-state register file their State slices
// point into, its lattice runs and its document-cell writes. The register file holds no reference, so it is native
// storage from its carrier's (WorldDeliveryMemory), and every typed subscriber reads an entry's State as the memory the
// snapshot hands it, whatever backs it; the entries and cells carry references and stay managed.
internal sealed class WorldSnapshotStorage(NativeStorage native) {
    // The storage the register file is registered with, kept alive by every holder of this storage (a loan that adopted
    // it included), so the register file is freed only once nothing can read it.
    public NativeStorage Native { get; } = native;
    public EntitySnapshot[] Entries { get; set; } = [];
    public OwnedBuffer<long> State { get; } = native.Buffer<long>(length: 0);
    public WorldFieldChangeBuffer Fields { get; } = new();
    public DocumentCellDelta[] Cells { get; set; } = [];

    // Whether a snapshot's lattice runs or document cells live in this storage.
    public bool HoldsCells(in WorldSnapshot snapshot) => (Fields.Lends(changes: snapshot.Fields) ||
        (!snapshot.DocumentCells.IsEmpty && System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory: snapshot.DocumentCells, segment: out var segment) &&
            ReferenceEquals(objA: segment.Array, objB: Cells)));
}

// The native storage of a world's tick deliveries: the register files its snapshot carriers lend and the reference-free
// copies its outbox's loans hold. Each carrier and each outbox holds one NativeStorage for the storage it pools, freed
// with its owner, which nothing disposes: the collector's finding the owner unreachable frees it. Charged to one account
// row, play storage that cannot give way, since a delivery is built inside the tick.
internal static class WorldDeliveryMemory {
    private static readonly Lazy<MemoryAccount.Owner> Owner = new(valueFactory: static () => MemoryAccount.Shared.CreateOwner(name: "world-deliveries"));

    // A new pooling owner's storage: the process's allocator, charged to the deliveries' row.
    public static NativeStorage Storage() => new(allocator: null, observer: Owner.Value);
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
