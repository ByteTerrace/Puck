using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // One level's probes by cell: tables of native arenas (no object per key) that readers walk without a lock under a
    // hold of the volume's reader epochs, and that the volume's gate serializes every write to.
    //
    // Invariant: no hold of the gate visits more than a bounded run of a table's slots, so a frame's staging never waits
    // on a whole-table scan. Enforced by the cache's shape: no method copies, retains or releases a table in one hold.
    // A growth (TrySet) or a retention (BeginRetain) publishes its successor at once, linked to the table it replaces
    // (Table.Older), and the volume's upkeep moves the older table's entries into the newest one StepSlots slots a hold
    // (Step); a table unlinked from the chain (drained, or cleared) releases the blocks its unmoved entries name the same
    // way before it retires. Writes never grow the chain. A batch claims room in the head before its job is submitted
    // (Promise); the room counts what the head's older table may still move in (Room), so a drain never takes a promised
    // entry, and a promised write (TrySet) cannot fail for room. A claim the head cannot hold is refused
    // (CacheTablesUnreserved), and the batch commits nothing for those cells. Every table is allocated outside the gate,
    // and only the upkeep publishes one (PublishReserved): a level's first once a claim asked for it, and a growth or a
    // retention only while no drain stands. So the chain holds at most two tables.
    //
    // Readers walk the chain newest first and take the first entry of their key. Every write goes to the newest table,
    // and an older entry moves only where no newer table holds its key, so a newer table always holds a value as new as
    // any older one's. A moved entry stays readable in the older table (its used flag reads Moved) under the block
    // references the move handed over: a reader that missed the newer copy reads the same value. Every live entry names
    // its blocks once (ProbeStorage); a write names the new value's blocks before it releases the old value's, and an
    // unmoved entry of an unlinked table is released only after the unlink, so a block returns to the pool only after
    // every reader that could have taken it has closed its hold. A table retires to the same epochs once its entries
    // are released, and comes back as the cache's spare once no hold that could read it is open.
    private sealed class ProbeCache(ReaderEpochs<Reclaimable> blocks, IAllocator allocator, WorkCounterSet counters) {
        private const int InitialCapacity = (1 << 16);
        // The slots one hold of the gate visits at most (Step).
        public const int StepSlots = 2048;
        // The holds one round of the upkeep takes at most (Upkeep).
        private const int StepsPerRound = 16;
        // A table slot's used flag: free, a live entry, or an entry moved into a newer table.
        private const int Free = 0;
        private const int Live = 1;
        private const int Moved = 2;

        private Table? m_table;
        private Table? m_spare;
        // The table allocated outside the gate for the newest table's next growth.
        private Table? m_reserved;
        private int m_capacity = InitialCapacity;
        // Set once a write found no table at all, so the upkeep reserves the level's first (GrowthDue): a level no window
        // measures holds none.
        private bool m_firstWanted;
        // The tables no chain names whose unmoved entries still name blocks, released StepSlots slots a hold, oldest first.
        // Sized so the unlinks a chain of two tables and a clear make need no growth under the gate.
        private readonly Queue<Table> m_unlinked = new(capacity: 8);
        // The box the latest window move keeps (AskRetain), and whether its retention is still to begin.
        private bool m_retainOwed;
        private (int X, int Y, int Z) m_retainLow;
        private (int X, int Y, int Z) m_retainHigh;
        // Set once the volume is released: a table the epochs hand back is freed rather than kept as the spare.
        private volatile bool m_closed;

        // Whether the cache owes the upkeep any work: a retention to begin, a growth to reserve, a drain or a release.
        // The volume gate is held.
        public bool Owes => (m_retainOwed || (m_table?.Older is not null) || (m_unlinked.Count > 0) || GrowthDue(capacity: out _, entries: out _));

        // A table of the size asked for: the spare, emptied, when it has that size; a spare of another size is freed. Takes
        // no gate: the spare moves by exchange.
        private Table NewTable(int capacity, int entries = 0) {
            var spare = Interlocked.Exchange(location1: ref m_spare, value: null);
            var arena = ((entries == 0) ? (capacity / 2) : entries);

            if ((spare is not null) && (spare.Capacity == capacity) && (spare.Values.Capacity == arena)) {
                spare.Reset();
                return spare;
            }
            spare?.Dispose();
            return new Table(allocator: allocator, capacity: capacity, owner: this, entries: entries);
        }
        // Keeps a table no reader can reach (handed back by the epochs, or never published) as the spare, freeing the spare
        // it replaces, or frees it once the volume is released.
        private void Recycle(Table table) {
            if (m_closed) {
                table.Dispose();
                return;
            }
            Interlocked.Exchange(location1: ref m_spare, value: table)?.Dispose();
        }
        // Frees the spare and the reserved table, and every table the epochs hand back from now on; the volume's release
        // calls it under the gate after Clear and Settle.
        public void Close() {
            m_closed = true;
            Interlocked.Exchange(location1: ref m_spare, value: null)?.Dispose();
            m_reserved?.Dispose();
            m_reserved = null;
        }

        // The probes cached: each table's entries less those it moved into a newer one. Any thread; a read beside a write
        // is approximate.
        public int Count {
            get {
                var count = 0;

                for (var table = Volatile.Read(location: ref m_table); (table is not null); table = Volatile.Read(location: ref table.Older)) { count += (table.Count - table.Moved); }
                return count;
            }
        }

        // The bytes of every table the cache holds (the chain, the reserved table and the unlinked tables): its arena
        // machinery, keys and inline storage, and the newest table's capacity. The blocks the entries name are the
        // volume's running figure (ProbeStorage.Charge). The volume gate is held.
        public (long Table, int Capacity) Bytes() {
            var bytes = 32L;

            for (var table = m_table; (table is not null); table = table.Older) { bytes += table.Bytes; }
            if (m_reserved is { } reserved) { bytes += reserved.Bytes; }
            foreach (var unlinked in m_unlinked) { bytes += unlinked.Bytes; }
            return (bytes, (m_table?.Capacity ?? 0));
        }

        // Forgets every probe: the chain is unlinked at once, and its tables release their entries' blocks through the
        // upkeep (Step); the next write starts a table of the capacity the cache last reached. The volume gate is held.
        public void Clear() {
            m_retainOwed = false;
            if (m_table is not { } table) { return; }
            m_capacity = table.Capacity;
            Volatile.Write(location: ref m_table, value: null);
            for (var unlinked = table; (unlinked is not null); unlinked = unlinked.Older) {
                unlinked.Cursor = 0;
                m_unlinked.Enqueue(item: unlinked);
            }
        }
        // Runs every step the cache owes in this hold, for the volume's release alone. The volume gate is held.
        public void Settle() {
            while (Step(budget: int.MaxValue) > 0) { }
        }

        // Asks that the probes outside a box of cells, from low inclusive to high exclusive, be forgotten once the cache
        // holds more probes than the box has cells; the upkeep begins it (Upkeep). The volume gate is held.
        public void AskRetain((int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            m_retainOwed = true;
            m_retainLow = low;
            m_retainHigh = high;
        }

        // One round of the upkeep's work for this cache, on the volume's upkeep task: a retention's table and the next
        // growth's are allocated outside the gate and published under it, then the drains and releases run StepSlots
        // slots a hold, at most StepsPerRound holds, so a refill owed meanwhile waits no longer than that.
        public void Upkeep(Lock gate) {
            int capacity;
            int entries;
            bool due;

            lock (gate) { due = RetentionDue(capacity: out capacity, entries: out entries); }
            if (due) {
                var table = NewTable(capacity: capacity, entries: entries);

                lock (gate) { if (!BeginRetain(table: table)) { Recycle(table: table); } }
            }
            lock (gate) { due = GrowthDue(capacity: out capacity, entries: out entries); }
            if (due) {
                var table = NewTable(capacity: capacity, entries: entries);

                lock (gate) { if (!Reserve(table: table)) { Recycle(table: table); } }
            }
            lock (gate) { PublishReserved(); }
            for (var step = 0; (step < StepsPerRound); step++) {
                int visited;

                lock (gate) { visited = Step(budget: StepSlots); }
                if (visited == 0) { break; }
                counters.Add(amount: visited, kind: CacheSlots);
                counters.Count(kind: CacheSteps);
            }
            lock (gate) { PublishReserved(); }
        }
        // Publishes the reserved table where it is wanted: as the level's first table, or as the head a low head grows into
        // once no drain stands, so the chain never holds more than two tables. The volume gate is held.
        private void PublishReserved() {
            if (m_reserved is not { } reserved) { return; }
            if (m_table is null) {
                if (!m_firstWanted || (reserved.Capacity != m_capacity) || (reserved.Values.Capacity != (m_capacity / 2))) { return; }
                m_reserved = null;
                m_firstWanted = false;
                Volatile.Write(location: ref m_table, value: reserved);
                return;
            }
            var table = m_table;
            if ((table.Older is not null) || !GrowthWanted(table: table)) { return; }
            GrowthOf(table: table, capacity: out var capacity, entries: out var entries);
            if ((reserved.Capacity != capacity) || (reserved.Values.Capacity != entries)) { return; }
            m_reserved = null;
            table.Cursor = 0;
            reserved.Older = table;
            Volatile.Write(location: ref m_table, value: reserved);
        }

        // Whether a retention may begin now, and its table's size: the box's cells, plus one, in the arena. One waits while
        // a drain stands. The volume gate is held.
        private bool RetentionDue(out int capacity, out int entries) {
            capacity = 0;
            entries = 0;
            if (!m_retainOwed) { return false; }
            if (m_table is not { } table) {
                m_retainOwed = false;
                return false;
            }
            if (table.Older is not null) { return false; }

            var cells = ((((long)(m_retainHigh.X - m_retainLow.X)) * (m_retainHigh.Y - m_retainLow.Y)) * (m_retainHigh.Z - m_retainLow.Z));

            if (table.Count <= cells) {
                m_retainOwed = false;
                return false;
            }
            // Room for the box's kept cells and as many more: the drain moves at most the box's cells in (Room counts them),
            // and the incoming window's writes take the rest, so the window refills without waiting on a growth.
            entries = checked((((int)cells) * 2) + 1);
            capacity = Math.Max(val1: InitialCapacity, val2: checked((int)(((ulong)entries) * 2UL).NextPowerOfTwo()));
            return true;
        }
        // Publishes a retention's table, linked to the table it drains, which keeps only the entries inside the box; false,
        // publishing nothing, when the retention is no longer due at that size. The volume gate is held.
        private bool BeginRetain(Table table) {
            if (!RetentionDue(capacity: out var capacity, entries: out var entries) || (table.Capacity != capacity) || (table.Values.Capacity != entries)) { return false; }

            var current = m_table!;

            current.Filtered = true;
            current.KeepLow = m_retainLow;
            current.KeepHigh = m_retainHigh;
            current.Cursor = 0;
            table.Older = current;
            m_capacity = capacity;
            m_retainOwed = false;
            Volatile.Write(location: ref m_table, value: table);
            return true;
        }
        // Whether a table is wanted reserved and the reserved one is not of its size, and its size: the level's first, once
        // a promise asked for it, or the head's next growth, once its free room is under a quarter of its arena. The volume
        // gate is held.
        private bool GrowthDue(out int capacity, out int entries) {
            capacity = 0;
            entries = 0;
            if (m_closed) { return false; }
            if (m_table is not { } table) {
                if (!m_firstWanted) { return false; }
                capacity = m_capacity;
                entries = (m_capacity / 2);
            } else {
                if (!GrowthWanted(table: table)) { return false; }
                GrowthOf(table: table, capacity: out capacity, entries: out entries);
            }
            return ((m_reserved is not { } reserved) || (reserved.Capacity != capacity) || (reserved.Values.Capacity != entries));
        }
        private bool GrowthWanted(Table table) => (Room(table: table) < (table.Values.Capacity / 4));
        // The head's entries no write or drain has claimed: its free arena less the writes promised (Promise) and the
        // entries its older table may still move in: its unmoved entries, and for a retention at most the box's cells it has
        // not moved yet, the box holding one entry a cell. Each move adds one entry to the head and takes one from this, so
        // a drain never eats room a promise holds. The volume gate is held.
        private long Room(Table table) {
            var older = 0L;

            if (table.Older is { } drained) {
                older = (drained.Count - drained.Moved);
                if (drained.Filtered) {
                    var cells = ((((long)(drained.KeepHigh.X - drained.KeepLow.X)) * (drained.KeepHigh.Y - drained.KeepLow.Y)) * (drained.KeepHigh.Z - drained.KeepLow.Z));
                    older = Math.Min(val1: older, val2: (cells - drained.Moved));
                }
            }
            return (((long)table.Values.Capacity - table.Count) - m_promised - older);
        }
        // The size of the table a full table grows into: twice the hash table once a full arena would leave it more than
        // half full, and twice the arena within half the hash table.
        private static void GrowthOf(Table table, out int capacity, out int entries) {
            capacity = ((((table.Values.Capacity + 1) * 2) > table.Capacity) ? (table.Capacity * 2) : table.Capacity);
            entries = Math.Min(val1: (capacity / 2), val2: (table.Values.Capacity * 2));
        }
        // Keeps a table allocated outside the gate for the next growth, in place of a reserved table of another size, which
        // was never published and becomes the spare; false when it no longer fits. The volume gate is held.
        private bool Reserve(Table table) {
            if (!GrowthDue(capacity: out var capacity, entries: out var entries) || (table.Capacity != capacity) || (table.Values.Capacity != entries)) { return false; }
            if (m_reserved is { } stale) { Recycle(table: stale); }
            m_reserved = table;
            return true;
        }
        private static bool Inside((int X, int Y, int Z) key, (int X, int Y, int Z) low, (int X, int Y, int Z) high) =>
            ((key.X >= low.X) && (key.X < high.X) && (key.Y >= low.Y) && (key.Y < high.Y) && (key.Z >= low.Z) && (key.Z < high.Z));

        public bool ContainsKey((int X, int Y, int Z) key) {
            for (var table = Volatile.Read(location: ref m_table); (table is not null); table = Volatile.Read(location: ref table.Older)) {
                if (Find(key: key, table: table) >= 0) { return true; }
            }
            return false;
        }
        // A read of a probe's blocks is good for as long as the hold it was taken under stays open.
        public bool TryGetValue((int X, int Y, int Z) key, out ProbeData value, in ReaderEpochs<Reclaimable>.Hold hold) {
            if (!hold.IsOpen) { throw new InvalidOperationException(message: "A probe cache read needs an open hold of the volume's reader epochs."); }
            for (var table = Volatile.Read(location: ref m_table); (table is not null); table = Volatile.Read(location: ref table.Older)) {
                var slot = Find(key: key, table: table);

                if (slot >= 0) { return table.Values.TrySnapshot(entry: table.Entries[slot], value: out value); }
            }
            value = default;
            return false;
        }

        // The head's entries promised to writes not yet made (Promise, TrySet). The volume gate is held.
        private long m_promised;
        // Claims room in the head for `count` writes, before the job that makes them is submitted: false, claiming nothing,
        // when the level has no table yet (the upkeep then reserves its first) or the head's room (Room) holds fewer, which
        // CacheTablesUnreserved counts and the upkeep answers by growing the head once no drain stands. A promise is spent
        // by TrySet or given back by Unpromise, so a promised write never fails for room. The volume gate is held.
        public bool Promise(int count) {
            if (count <= 0) { return true; }
            if ((m_table is not { } table) || (Room(table: table) < count)) {
                m_firstWanted |= (m_table is null);
                counters.Count(kind: CacheTablesUnreserved);
                return false;
            }
            m_promised += count;
            return true;
        }
        // Gives back promised room no write will take. The volume gate is held.
        public void Unpromise(int count) => m_promised = Math.Max(val1: 0L, val2: (m_promised - count));
        // Writes a cell's entry into the head, spending one promise (Promise) and naming its blocks first; false, writing
        // nothing, when a block it names was already retired, or when the level holds no table (a clear since the promise,
        // which only a new publication of the volume makes). An older table's entry of the key is left to its drain, which
        // drops it. Nothing here grows the chain or allocates. The volume's gate is held.
        public bool TrySet((int X, int Y, int Z) key, in ProbeData value) {
            Unpromise(count: 1);
            if (m_table is not { } table) { return false; }

            var slot = Find(key: key, table: table);

            if ((slot < 0) && ((table.Count + 1) > table.Values.Capacity)) { return false; }
            if (!ProbeStorage.TryAddReferences(epochs: blocks, probe: in value)) { return false; }
            if (slot >= 0) {
                var held = table.Values.TrySnapshot(entry: table.Entries[slot], value: out var previous);

                table.Values.Publish(entry: table.Entries[slot], value: value);
                if (held) { ProbeStorage.Release(epochs: blocks, probe: in previous); }

                return true;
            }
            Insert(key: key, slot: ~slot, table: table, value: value);
            return true;
        }

        // Visits up to a budget of slots: first the oldest drained table's (unlinking it once every slot is visited), then
        // the unlinked tables' (retiring each once its entries are released). Returns the slots visited, zero when the
        // cache owes no step. The volume gate is held.
        private int Step(int budget) {
            var visited = 0;
            var retired = false;

            while (visited < budget) {
                if (OldestDrained(newer: out var newer) is not { } oldest) { break; }
                visited += Drain(budget: (budget - visited), table: oldest);
                if (oldest.Cursor < oldest.Capacity) { break; }
                Volatile.Write(location: ref newer!.Older, value: null);
                oldest.Cursor = 0;
                m_unlinked.Enqueue(item: oldest);
            }
            while ((visited < budget) && m_unlinked.TryPeek(result: out var unlinked)) {
                visited += ReleaseUnmoved(budget: (budget - visited), table: unlinked);
                if (unlinked.Cursor < unlinked.Capacity) { break; }
                _ = m_unlinked.Dequeue();
                blocks.Retire(item: unlinked);
                retired = true;
            }
            // A table no hold can read any more becomes the spare at once.
            if (retired) { _ = blocks.Reclaim(release: static item => item.Reclaim()); }
            return visited;
        }
        // The oldest table of the chain that drains into a newer one, and the table that links it; null when the chain
        // holds one table or none.
        private Table? OldestDrained(out Table? newer) {
            newer = m_table;
            if (newer?.Older is not { } oldest) { return null; }
            while (oldest.Older is { } older) {
                newer = oldest;
                oldest = older;
            }
            return oldest;
        }
        // Moves a drained table's live entries into the newest table from its cursor on, up to a budget of slots: an entry
        // a newer table holds the key of, or one outside a retention's box, stays unmoved for the release. Returns the
        // slots visited.
        private int Drain(Table table, int budget) {
            var visited = 0;

            for (; ((table.Cursor < table.Capacity) && (visited < budget)); table.Cursor++, visited++) {
                var slot = table.Cursor;

                if (table.Used[slot] != Live) { continue; }

                var key = table.Keys[slot];

                if (table.Filtered && !Inside(high: table.KeepHigh, key: key, low: table.KeepLow)) { continue; }
                if (NewerHolds(key: key, table: table) || !table.Values.TrySnapshot(entry: table.Entries[slot], value: out var value)) { continue; }

                var newest = m_table!;

                // The head's room counts every entry this table may still move (Room), so it never fills here; the test
                // keeps the arena whole should that bound be broken, and the drain then waits.
                if ((newest.Count + 1) > newest.Values.Capacity) { break; }
                Insert(key: key, slot: ~Find(key: key, table: newest), table: newest, value: value);
                Volatile.Write(location: ref table.Used[slot], value: Moved);
                table.Moved++;
            }
            return visited;
        }
        // Whether a table newer than the one given holds the key.
        private bool NewerHolds((int X, int Y, int Z) key, Table table) {
            for (var newer = m_table; ((newer is not null) && !ReferenceEquals(objA: newer, objB: table)); newer = newer.Older) {
                if (Find(key: key, table: newer) >= 0) { return true; }
            }
            return false;
        }
        // Releases the blocks of an unlinked table's unmoved entries from its cursor on, up to a budget of slots. Returns
        // the slots visited.
        private int ReleaseUnmoved(Table table, int budget) {
            var visited = 0;

            for (; ((table.Cursor < table.Capacity) && (visited < budget)); table.Cursor++, visited++) {
                var slot = table.Cursor;

                if ((table.Used[slot] == Live) && table.Values.TrySnapshot(entry: table.Entries[slot], value: out var value)) { ProbeStorage.Release(epochs: blocks, probe: in value); }
            }
            return visited;
        }

        private static void Insert(Table table, int slot, (int X, int Y, int Z) key, in ProbeData value) {
            table.Values.Publish(entry: table.Count, value: value);
            table.Entries[slot] = table.Count;
            table.Keys[slot] = key;
            Volatile.Write(location: ref table.Used[slot], value: Live);
            table.Count++;
        }
        // The slot holding a key, or the complement of the free slot it would take: linear probing from the key's hash,
        // over a table never more than half full. A moved entry still holds its slot.
        private static int Find((int X, int Y, int Z) key, Table table) {
            var used = table.Used;
            var keys = table.Keys;
            var mask = (keys.Length - 1);

            for (var slot = Hash(key: key) & mask; ; slot = (slot + 1) & mask) {
                if (Volatile.Read(location: ref used[slot]) == Free) { return ~slot; }
                if (keys[slot] == key) { return slot; }
            }
        }
        private static int Hash((int X, int Y, int Z) key) => unchecked(((key.X * 73856093) ^ (key.Y * 19349663)) ^ (key.Z * 83492791));

        // A table's keys, used flags, dense-entry indices and entry arena, all native: read under a hold while a chain
        // names the table or a reader that entered before its retirement may still read it, and freed (Dispose) only once
        // the epochs handed it back (Reclaim) and the cache keeps it no longer as its spare. The cursor, the moved count,
        // the retention's box and the link to the older table it drains are the gate's.
        private sealed class Table : Reclaimable, IDisposable {
            private readonly ProbeCache m_owner;
            private readonly OwnedBuffer<(int X, int Y, int Z)> m_keys;
            private readonly OwnedBuffer<int> m_used;
            private readonly OwnedBuffer<int> m_entries;

            public Table(IAllocator allocator, int capacity, ProbeCache owner, int entries = 0) {
                m_owner = owner;
                m_keys = OwnedBuffer<(int X, int Y, int Z)>.OfLength(allocator: allocator, clear: true, length: capacity);
                m_used = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: capacity);
                m_entries = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: capacity);
                Values = new PublishArena<ProbeData>(allocator: allocator, capacity: ((entries == 0) ? (capacity / 2) : entries));
                Capacity = capacity;
            }

            public int Capacity { get; }
            public Span<(int X, int Y, int Z)> Keys => m_keys.GetSpan();
            public Span<int> Used => m_used.GetSpan();
            public Span<int> Entries => m_entries.GetSpan();
            public PublishArena<ProbeData> Values { get; }
            // x64: table 56, three buffer owners 72, plus each key, used flag and dense-entry index, and the arena.
            public long Bytes => ((128L + (((long)Capacity) * (System.Runtime.CompilerServices.Unsafe.SizeOf<(int, int, int)>() + (2 * sizeof(int))))) + Values.InlineStorageBytes);

            public int Count;
            // The older table this one drains, which readers walk on to; null once every entry of it has been visited.
            public Table? Older;
            // The next slot a drain or a release visits, the entries moved into a newer table, and the box a retention
            // keeps (Filtered), when this table is drained.
            public int Cursor;
            public int Moved;
            public bool Filtered;
            public (int X, int Y, int Z) KeepLow;
            public (int X, int Y, int Z) KeepHigh;

            // Empties the table for its cache to publish again; no reader can reach it (it came back reclaimed, or was never
            // published).
            public void Reset() {
                Used.Clear();
                Values.Reset();
                Count = 0;
                Older = null;
                Cursor = 0;
                Moved = 0;
                Filtered = false;
            }
            public override void Reclaim() => m_owner.Recycle(table: this);
            public void Dispose() {
                Values.Dispose();
                m_keys.Dispose();
                m_used.Dispose();
                m_entries.Dispose();
            }
        }
    }
}
