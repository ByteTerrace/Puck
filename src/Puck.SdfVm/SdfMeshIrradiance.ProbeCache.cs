using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // One level's probes by cell: tables of native arenas (no object per key) that readers walk without a lock under a
    // hold of the volume's reader epochs, and that the volume's gate serializes every write to.
    //
    // Invariant (bounded holds): no hold of the gate visits more than a bounded run of a table's slots, so a frame's
    // staging never waits on a whole-table scan. Enforced by the cache's shape: no method copies, retains or releases a
    // table in one hold. A growth or a retention publishes its successor at once, linked to the table it replaces
    // (Table.Older), and the volume's upkeep moves the older table's entries into the newest one StepSlots slots a hold
    // (Step); a table unlinked from the chain (drained, or cleared) releases the blocks its unmoved entries name the same
    // way before it retires. Every table is allocated outside the gate, and only the upkeep publishes one (PublishHead),
    // only while no older table still drains, so the chain holds at most two tables.
    //
    // Invariant (what a reader finds): the entry a reader finds for a key changes only at a write (TrySet), at a
    // retention's start (BeginRetain, which hides every entry outside its box at once, Table.Keep) and at a clear. A
    // drain, an unlink and a growth change nothing a reader finds. Enforced by Shown, the one test every read of a table
    // passes: an entry of a table a retention drains is found only inside the retention's box, so the entries the drain
    // will drop are already gone when it starts, and none disappears while it runs.
    //
    // Invariant (a drain never waits for room): the head's entries plus the entries its older table may still move in
    // (Remaining) never exceed its arena. Enforced at the two doors that add an entry to the head: TrySet admits a key
    // the head lacks only while Room holds one (a key the drain was about to move takes the place the drain held for
    // it), and a move takes one entry from Remaining as it adds one to the head. So a drain always finishes, and a head
    // that stands in the way of a growth always clears.
    //
    // Room is asked for, never claimed. A caller that knows it will add entries asks first (Request), and a write refused
    // for room asks as it is refused (TrySet): either leaves a demand the cache keeps until the upkeep has published a
    // head that holds it, so no request is lost when the batch that made it ends, and the upkeep owes work for as long as
    // one stands (Owes).
    //
    // Readers walk the chain newest first and take the first entry of their key. Every write goes to the newest table,
    // and an older entry moves only where the newest table lacks its key, so a newer table always holds a value as new
    // as any older one's. A moved entry stays readable in the older table (its used flag reads Moved) under the block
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
        // A table slot's used flag: free, a live entry, an entry moved into a newer table, or an entry a write to the
        // newer table replaced before the drain reached it.
        private const int Free = 0;
        private const int Live = 1;
        private const int Moved = 2;
        private const int Superseded = 3;

        private Table? m_table;
        private Table? m_spare;
        // The table allocated outside the gate for the level's next head.
        private Table? m_reserved;
        private int m_capacity = InitialCapacity;
        // The entries the head was asked to have room for and did not (Request, TrySet), until a head that holds them is
        // published or the standing head is found to (PublishHead). Zero for none. A level nothing asked of holds no table.
        private long m_demand;
        // The tables no chain names whose unmoved entries still name blocks, released StepSlots slots a hold, oldest
        // first: a list threaded through the tables (Table.NextUnlinked), so an unlink allocates nothing.
        private Table? m_unlinkedFirst;
        private Table? m_unlinkedLast;
        // The box the latest window move keeps (AskRetain), and whether its retention is still to begin.
        private bool m_retainOwed;
        private (int X, int Y, int Z) m_retainLow;
        private (int X, int Y, int Z) m_retainHigh;
        // Set once the volume is released: a table the epochs hand back is freed rather than kept as the spare.
        private volatile bool m_closed;

        // Whether the cache owes the upkeep any work: a retention to begin, a head to reserve or publish, a drain or a
        // release. It holds for as long as a head is wanted, whether or not a table is already reserved for it, so a
        // reserved table never stands unpublished with nothing to wake the upkeep. The volume gate is held.
        public bool Owes => (m_retainOwed || (m_table?.Older is not null) || (m_unlinkedFirst is not null) || HeadWanted(capacity: out _, entries: out _));

        // A table of the size asked for: the spare, emptied and laid out at that size in the storage it already holds, which
        // grows only where the size asks for more; a new table where the cache keeps none. Takes no gate: the spare moves by
        // exchange.
        private Table NewTable(int capacity, int entries) {
            if (Interlocked.Exchange(location1: ref m_spare, value: null) is { } spare) {
                try {
                    spare.Resize(capacity: capacity, entries: entries);
                } catch {
                    spare.Dispose();
                    throw;
                }
                return spare;
            }
            return new Table(allocator: allocator, capacity: capacity, owner: this, entries: entries);
        }
        // Keeps a table no reader can reach (handed back by the epochs, or never published) as the spare, or frees it once
        // the volume is released. Of it and the spare it would replace, the one holding the larger storage stays and the
        // other is freed, so a cache that moves between sizes keeps the storage its largest needed.
        private void Recycle(Table table) {
            if (m_closed) {
                table.Dispose();
                return;
            }
            var replaced = Interlocked.Exchange(location1: ref m_spare, value: table);

            if ((replaced is not null) && (replaced.Bytes > table.Bytes) && (Interlocked.CompareExchange(location1: ref m_spare, value: replaced, comparand: table) == table)) {
                table.Dispose();
                return;
            }
            replaced?.Dispose();
        }
        // Frees the spare and the reserved table, and every table the epochs hand back from now on; the volume's release
        // calls it under the gate after Clear and Settle.
        public void Close() {
            m_closed = true;
            Interlocked.Exchange(location1: ref m_spare, value: null)?.Dispose();
            m_reserved?.Dispose();
            m_reserved = null;
        }

        // The probes cached: each table's entries less those a newer table took over. Any thread; a read beside a write
        // is approximate, and counts the entries a retention hides until its drain has passed them.
        public int Count {
            get {
                var count = 0;

                for (var table = Volatile.Read(location: ref m_table); (table is not null); table = Volatile.Read(location: ref table.Older)) { count += ((table.Count - table.Moved) - table.Replaced); }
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
            for (var unlinked = m_unlinkedFirst; (unlinked is not null); unlinked = unlinked.NextUnlinked) { bytes += unlinked.Bytes; }
            return (bytes, (m_table?.Capacity ?? 0));
        }

        // Forgets every probe: the chain is unlinked at once, and its tables release their entries' blocks through the
        // upkeep (Step); the next head is a table of the capacity the cache last reached. A demand stands through it. The
        // volume gate is held.
        public void Clear() {
            m_retainOwed = false;
            if (m_table is not { } table) { return; }
            m_capacity = table.Capacity;
            Volatile.Write(location: ref m_table, value: null);
            for (var unlinked = table; (unlinked is not null); unlinked = unlinked.Older) { Unlink(table: unlinked); }
        }
        // Queues a table no chain names any more for the release of its unmoved entries. The volume gate is held.
        private void Unlink(Table table) {
            table.Cursor = 0;
            table.NextUnlinked = null;
            if (m_unlinkedLast is { } last) { last.NextUnlinked = table; } else { m_unlinkedFirst = table; }
            m_unlinkedLast = table;
        }
        // Runs every step the cache owes in this hold, for the volume's release alone. The volume gate is held.
        public void Settle() {
            while (Step(budget: int.MaxValue) > 0) { }
        }

        // Upkeep is the sole publisher of new heads. A draining head waits for the move. Published slots are dense by entry, sparse by hash slot.
        public bool CollectSparse(ref int cursor, List<CacheMove> moves) {
            if (m_table is not { } table) { return true; }
            if (table.Older is not null) { cursor = 0; return false; }
            var end = Math.Min(table.Capacity, cursor + StepSlots);
            while (cursor < end && moves.Count < CompactRows) {
                var slot = cursor++;
                if (table.Used[slot] != Live || !table.Values.TrySnapshot(table.Entries[slot], out var probe)) { continue; }
                if (probe.Hits is { Sparse: true } hits) { moves.Add(new(table.Keys[slot], probe, hits)); }
                if (probe.Shading is { Sparse: true } light) { moves.Add(new(table.Keys[slot], probe, light)); }
            }
            return cursor >= table.Capacity;
        }

        // Asks that the probes outside a box of cells, from low inclusive to high exclusive, be forgotten once the cache
        // holds more probes than the box has cells; the upkeep begins it (Upkeep). The volume gate is held.
        public void AskRetain((int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            m_retainOwed = true;
            m_retainLow = low;
            m_retainHigh = high;
        }

        // One round of the upkeep's work for this cache, on the volume's upkeep task: a retention's table and the next
        // head's are allocated outside the gate and published under it, then the drains and releases run StepSlots
        // slots a hold, at most StepsPerRound holds, so a refill owed meanwhile waits no longer than that. What the
        // round retired is reclaimed outside the gate, so a reader's late exit never lengthens a hold of it.
        public void Upkeep(Lock gate) {
            int capacity;
            int entries;
            (int X, int Y, int Z) low;
            (int X, int Y, int Z) high;
            bool due;

            lock (gate) { due = RetentionDue(capacity: out capacity, entries: out entries, high: out high, low: out low); }
            if (due) {
                var table = NewTable(capacity: capacity, entries: entries);
                var keep = new KeepBox(high: high, low: low);

                lock (gate) { if (!BeginRetain(keep: keep, table: table)) { Recycle(table: table); } }
            }
            lock (gate) { due = (HeadWanted(capacity: out capacity, entries: out entries) && !Fits(capacity: capacity, entries: entries, table: m_reserved)); }
            if (due) {
                var table = NewTable(capacity: capacity, entries: entries);

                lock (gate) { if (!Reserve(table: table)) { Recycle(table: table); } }
            }
            lock (gate) { PublishHead(); }
            for (var step = 0; (step < StepsPerRound); step++) {
                int visited;

                lock (gate) { visited = Step(budget: StepSlots); }
                if (visited == 0) { break; }
                counters.Add(amount: visited, kind: CacheSlots);
                counters.Count(kind: CacheSteps);
            }
            lock (gate) { PublishHead(); }
            _ = blocks.Reclaim(release: static item => item.Reclaim());
        }
        // Whether the level wants a head other than the one it has, and the least size of it: its first table once room
        // was asked of it, or a growth once the head's room is under a quarter of its arena or under the demand. A growth
        // holds every entry of the head it replaces, the demand, and a quarter free. The volume gate is held.
        private bool HeadWanted(out int capacity, out int entries) {
            capacity = 0;
            entries = 0;
            if (m_closed) { return false; }
            if (m_table is not { } table) {
                if (m_demand <= 0L) { return false; }
                capacity = Math.Max(val1: m_capacity, val2: checked((int)(((ulong)m_demand) * 2UL).NextPowerOfTwo()));
                entries = (capacity / 2);
                return true;
            }

            var room = Room(table: table);

            if ((room >= (table.EntryCapacity / 4)) && (room >= m_demand)) { return false; }
            capacity = table.Capacity;
            entries = table.EntryCapacity;
            // Twice the arena within half the hash table, and twice the hash table once a full arena would leave it more
            // than half full, until the new head holds what is asked of it.
            do {
                if (((((long)entries) + 1L) * 2L) > capacity) { capacity = checked(capacity * 2); }
                entries = Math.Min(val1: (capacity / 2), val2: checked(entries * 2));
            } while ((((long)entries) - table.Count) < Math.Max(val1: m_demand, val2: (entries / 4)));
            return true;
        }
        private static bool Fits(Table? table, int capacity, int entries) => ((table is not null) && (table.Capacity >= capacity) && (table.EntryCapacity >= entries));
        // Publishes the reserved table where a head is wanted and none drains: as the level's first table, or as the head
        // the standing one grows into, linked to it. A demand ends here and nowhere else: with the head that holds it, or
        // once the standing head, its drain done, is found to hold it. The volume gate is held.
        private void PublishHead() {
            if ((m_table is { Older: null } settled) && (m_demand > 0L) && (Room(table: settled) >= m_demand)) { m_demand = 0L; }
            if ((m_reserved is not { } reserved) || !HeadWanted(capacity: out var capacity, entries: out var entries) || !Fits(capacity: capacity, entries: entries, table: reserved)) { return; }
            if (m_table is { } table) {
                // One drain at a time: the head grows only once it drains nothing.
                if (table.Older is not null) { return; }
                table.BeginDrain(keep: null);
                reserved.Older = table;
            }
            m_reserved = null;
            m_capacity = reserved.Capacity;
            m_demand = 0L;
            Volatile.Write(location: ref m_table, value: reserved);
        }

        // Whether a retention may begin now, its table's size and its box: the box's cells, twice and one, in the arena.
        // One waits while a drain stands. The volume gate is held.
        private bool RetentionDue(out int capacity, out int entries, out (int X, int Y, int Z) low, out (int X, int Y, int Z) high) {
            capacity = 0;
            entries = 0;
            low = m_retainLow;
            high = m_retainHigh;
            if (!m_retainOwed) { return false; }
            if (m_table is not { } table) {
                m_retainOwed = false;
                return false;
            }
            if (table.Older is not null) { return false; }

            var cells = KeepBox.CellsOf(high: high, low: low);

            if (table.Count <= cells) {
                m_retainOwed = false;
                return false;
            }
            // Room for the box's kept cells and as many more: the drain moves at most the box's cells in (Remaining counts
            // them), and the incoming window's writes take the rest, so the window refills without waiting on a growth.
            entries = checked((((int)cells) * 2) + 1);
            capacity = Math.Max(val1: InitialCapacity, val2: checked((int)(((ulong)entries) * 2UL).NextPowerOfTwo()));
            return true;
        }
        // Publishes a retention's table, linked to the table it drains, whose entries outside the box no reader finds from
        // here on (Shown); false, publishing nothing, when the retention is no longer due at that size and box. The volume
        // gate is held.
        private bool BeginRetain(Table table, KeepBox keep) {
            if (!RetentionDue(capacity: out var capacity, entries: out var entries, high: out var high, low: out var low) || (table.Capacity != capacity) || (table.EntryCapacity != entries) ||
                (keep.Low != low) || (keep.High != high)) {
                return false;
            }

            var current = m_table!;

            current.BeginDrain(keep: keep);
            table.Older = current;
            m_capacity = capacity;
            m_retainOwed = false;
            Volatile.Write(location: ref m_table, value: table);
            return true;
        }
        // The head's entries no write or drain has taken: its free arena less what its older table may still move in.
        // The volume gate is held.
        private static long Room(Table table) => ((((long)table.EntryCapacity) - table.Count) - ((table.Older is { } drained) ? Remaining(drained: drained) : 0L));
        // The most entries a drained table may still move into the head: its live entries the drain has not reached, and
        // for a retention at most the box's cells not already moved or replaced, the box holding one entry a cell.
        private static long Remaining(Table drained) => ((drained.Keep is null) ? drained.Ahead : Math.Min(val1: drained.Ahead, val2: drained.KeepLeft));
        // Keeps a table allocated outside the gate for the next head, in place of a reserved table that does not fit it,
        // which was never published and becomes the spare; false when the table is not wanted. The volume gate is held.
        private bool Reserve(Table table) {
            if (!HeadWanted(capacity: out var capacity, entries: out var entries) || !Fits(capacity: capacity, entries: entries, table: table) || Fits(capacity: capacity, entries: entries, table: m_reserved)) { return false; }
            if (m_reserved is { } stale) { Recycle(table: stale); }
            m_reserved = table;
            return true;
        }
        // Whether a reader finds a table's entry of a key: always, but in a table a retention drains, only inside its box.
        private static bool Shown(Table table, (int X, int Y, int Z) key) => ((table.Keep is not { } keep) || keep.Holds(key: key));

        // A reader walks the chain from the head, taking each table's older link before it searches the table: the upkeep
        // moves an entry into the head before it unlinks the older table, so a key the search missed in the head is still in
        // the older table the reader took, whose storage outlives the reader's hold. Read after the search, the link could
        // already be gone, and a key that never left the cache would read as absent.
        public bool ContainsKey((int X, int Y, int Z) key) {
            for (var table = Volatile.Read(location: ref m_table); (table is not null);) {
                var older = Volatile.Read(location: ref table.Older);

                if (Find(key: key, table: table) >= 0) { return Shown(key: key, table: table); }
                table = older;
            }
            return false;
        }
        // A read of a probe's blocks is good for as long as the hold it was taken under stays open. It walks the chain as
        // ContainsKey does.
        public bool TryGetValue((int X, int Y, int Z) key, out ProbeData value, in ReaderEpochs<Reclaimable>.Hold hold) {
            if (!hold.IsOpen) { throw new InvalidOperationException(message: "A probe cache read needs an open hold of the volume's reader epochs."); }
            for (var table = Volatile.Read(location: ref m_table); (table is not null);) {
                var older = Volatile.Read(location: ref table.Older);
                var slot = Find(key: key, table: table);

                if (slot >= 0) {
                    if (Shown(key: key, table: table)) { return table.Values.TrySnapshot(entry: table.Entries[slot], value: out value); }
                    break;
                }
                table = older;
            }
            value = default;
            return false;
        }
        // Whether a write of a key would take a place in the head (TrySet): false for a key the head holds, which the write
        // replaces, and for one the drain would still move, whose place the head already keeps (Room). The volume gate is
        // held.
        public bool Adds((int X, int Y, int Z) key) =>
            ((m_table is not { } table) || ((Find(key: key, table: table) < 0) && !((table.Older is { } older) && (AwaitingMove(drained: older, key: key) >= 0))));

        // Asks that the head have room for `count` entries it does not hold: true when it has, and otherwise false with
        // the demand left for the upkeep, which the caller starts and waits for or returns to. Nothing is claimed: a
        // write is admitted by the room that stands as it is made (TrySet). The volume gate is held.
        public bool Request(long count) {
            if (count <= 0L) { return true; }
            if ((m_table is { } table) && (Room(table: table) >= count)) { return true; }
            if (count > m_demand) { m_demand = count; }
            return false;
        }
        // Writes a cell's entry into the head, naming its blocks first: false, writing nothing, when the head has no room
        // for a key it lacks (or the level has no head), which leaves a demand for the upkeep, or when a block the value
        // names was already retired. A write of a key the head holds replaces it and needs no room, and so does a write of
        // a key the drain was about to move, which takes the place the drain held for it. Whatever it returns or throws,
        // it either wrote the whole entry or changed nothing. Nothing here grows the chain. The volume's gate is held.
        public bool TrySet((int X, int Y, int Z) key, in ProbeData value) {
            if (m_table is not { } table) { return Refuse(); }

            var slot = Find(key: key, table: table);
            var older = table.Older;
            var replaced = -1;

            if (slot < 0) {
                if (older is not null) { replaced = AwaitingMove(drained: older, key: key); }
                if ((Room(table: table) + ((replaced >= 0) ? 1L : 0L)) < 1L) { return Refuse(); }
            }
            if (!ProbeStorage.TryAddReferences(epochs: blocks, probe: in value)) { return false; }

            var entry = ((slot >= 0) ? table.Entries[slot] : table.Count);
            var held = false;
            var previous = default(ProbeData);

            // The arena's publication is the write's last step that can fail; the references it took go back with it.
            try {
                if (slot >= 0) { held = table.Values.TrySnapshot(entry: entry, value: out previous); }
                table.Values.Publish(entry: entry, value: value);
            } catch {
                ProbeStorage.Release(epochs: blocks, probe: in value);
                throw;
            }
            if (slot >= 0) {
                if (held) { ProbeStorage.Release(epochs: blocks, probe: in previous); }
                return true;
            }
            Link(key: key, slot: ~slot, table: table);
            if (replaced >= 0) {
                Volatile.Write(location: ref older!.Used[replaced], value: Superseded);
                older.Ahead--;
                older.KeepLeft--;
                older.Replaced++;
            }
            return true;
        }
        // Refuses a write for room, leaving a demand of one more entry for the upkeep.
        private bool Refuse() {
            m_demand++;
            counters.Count(kind: CacheRoomRefused);
            return false;
        }
        // The slot of a drained table's entry of a key that its drain would still move into the head (live, at or past the
        // cursor, shown), or a negative value for none.
        private static int AwaitingMove(Table drained, (int X, int Y, int Z) key) {
            var slot = Find(key: key, table: drained);

            return (((slot >= drained.Cursor) && (drained.Used[slot] == Live) && Shown(key: key, table: drained)) ? slot : -1);
        }

        // Visits up to a budget of slots: first the drained table's (unlinking it once every slot is visited), then the
        // unlinked tables' (retiring each once its entries are released). Returns the slots visited, zero when the cache
        // owes no step. The volume gate is held.
        private int Step(int budget) {
            var visited = 0;

            while (visited < budget) {
                if (OldestDrained(newer: out var newer) is not { } oldest) { break; }
                visited += Drain(budget: (budget - visited), table: oldest);
                if (oldest.Cursor < oldest.Capacity) { break; }
                Volatile.Write(location: ref newer!.Older, value: null);
                Unlink(table: oldest);
            }
            while ((visited < budget) && (m_unlinkedFirst is { } unlinked)) {
                visited += ReleaseUnmoved(budget: (budget - visited), table: unlinked);
                if (unlinked.Cursor < unlinked.Capacity) { break; }
                m_unlinkedFirst = unlinked.NextUnlinked;
                if (m_unlinkedFirst is null) { m_unlinkedLast = null; }
                unlinked.NextUnlinked = null;
                blocks.Retire(item: unlinked);
            }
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
        // outside a retention's box stays unmoved for the release. Returns the slots visited.
        private int Drain(Table table, int budget) {
            var visited = 0;

            for (; ((table.Cursor < table.Capacity) && (visited < budget)); table.Cursor++, visited++) {
                var slot = table.Cursor;

                if (table.Used[slot] != Live) { continue; }

                var key = table.Keys[slot];

                if (Shown(key: key, table: table) && table.Values.TrySnapshot(entry: table.Entries[slot], value: out var value)) {
                    var newest = m_table!;
                    var free = Find(key: key, table: newest);

                    // A write to the head marks the entry it replaces (TrySet), so the head never holds a live entry's
                    // key, and the head's room counts every entry this table may still move (Room), so it never fills
                    // here. Either test keeps the tables whole should its law be broken: the entry is left for the
                    // release, or the drain waits.
                    if (free < 0) {
                        if ((newest.Count + 1) > newest.EntryCapacity) { break; }
                        newest.Values.Publish(entry: newest.Count, value: value);
                        Link(key: key, slot: ~free, table: newest);
                        Volatile.Write(location: ref table.Used[slot], value: Moved);
                        table.Moved++;
                        table.KeepLeft--;
                    }
                }
                table.Ahead--;
            }
            return visited;
        }
        // Releases the blocks of an unlinked table's unmoved entries from its cursor on, up to a budget of slots. Returns
        // the slots visited.
        private int ReleaseUnmoved(Table table, int budget) {
            var visited = 0;

            for (; ((table.Cursor < table.Capacity) && (visited < budget)); table.Cursor++, visited++) {
                var slot = table.Cursor;

                if ((table.Used[slot] is Live or Superseded) && table.Values.TrySnapshot(entry: table.Entries[slot], value: out var value)) { ProbeStorage.Release(epochs: blocks, probe: in value); }
            }
            return visited;
        }

        // Names a table's newest arena entry, already published, from a free slot. It cannot fail.
        private static void Link(Table table, int slot, (int X, int Y, int Z) key) {
            table.Entries[slot] = table.Count;
            table.Keys[slot] = key;
            Volatile.Write(location: ref table.Used[slot], value: Live);
            table.Count++;
        }
        // The slot holding a key, or the complement of the free slot it would take: linear probing from the key's hash,
        // over a table never more than half full. A moved or replaced entry still holds its slot.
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

        // The box of cells a retention keeps, from low inclusive to high exclusive: made outside the gate and published
        // whole (Table.Keep), so a reader never reads half of one.
        private sealed class KeepBox((int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            public (int X, int Y, int Z) Low { get; } = low;
            public (int X, int Y, int Z) High { get; } = high;
            public long Cells { get; } = CellsOf(high: high, low: low);

            public static long CellsOf((int X, int Y, int Z) low, (int X, int Y, int Z) high) => ((((long)(high.X - low.X)) * (high.Y - low.Y)) * (high.Z - low.Z));
            public bool Holds((int X, int Y, int Z) key) => ((key.X >= Low.X) && (key.X < High.X) && (key.Y >= Low.Y) && (key.Y < High.Y) && (key.Z >= Low.Z) && (key.Z < High.Z));
        }

        // A table's keys, used flags, dense-entry indices and entry arena, all native: read under a hold while a chain
        // names the table or a reader that entered before its retirement may still read it, and freed (Dispose) only once
        // the epochs handed it back (Reclaim) and the cache keeps it no longer as its spare. The cursor, the drain's
        // counts and the links to the older table it drains and to the next unlinked table are the gate's.
        // Its size (Capacity, EntryCapacity) is the one the cache asked for; its storage may be larger, kept from a size it
        // was laid out at before (Resize), so a spare taken at another size allocates only where it must grow.
        private sealed class Table : Reclaimable, IDisposable {
            private readonly ProbeCache m_owner;
            private readonly IAllocator m_allocator;
            private readonly OwnedBuffer<(int X, int Y, int Z)> m_keys;
            private readonly OwnedBuffer<int> m_used;
            private readonly OwnedBuffer<int> m_entries;

            public Table(IAllocator allocator, int capacity, ProbeCache owner, int entries) {
                m_owner = owner;
                m_allocator = allocator;
                m_keys = OwnedBuffer<(int X, int Y, int Z)>.OfLength(allocator: allocator, clear: true, length: capacity);
                m_used = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: capacity);
                m_entries = OwnedBuffer<int>.OfLength(allocator: allocator, clear: true, length: capacity);
                Values = new PublishArena<ProbeData>(allocator: allocator, capacity: entries);
                Capacity = capacity;
                EntryCapacity = entries;
            }

            // The hash table's slots, a power of two, and the entries the arena holds at most, as the cache sized them.
            public int Capacity { get; private set; }
            public int EntryCapacity { get; private set; }
            public Span<(int X, int Y, int Z)> Keys => m_keys.GetSpan();
            public Span<int> Used => m_used.GetSpan();
            public Span<int> Entries => m_entries.GetSpan();
            // The arena, whose own capacity is at least EntryCapacity.
            public PublishArena<ProbeData> Values { get; private set; }
            // x64: table 64, three buffer owners 72, plus the storage each key, used flag and dense-entry index holds, and the
            // arena.
            public long Bytes => (((136L + (((long)m_keys.Capacity) * System.Runtime.CompilerServices.Unsafe.SizeOf<(int, int, int)>())) + ((((long)m_used.Capacity) + m_entries.Capacity) * sizeof(int))) + Values.InlineStorageBytes);

            public int Count;
            // The older table this one drains, which readers walk on to; null once every entry of it has been visited.
            public Table? Older;
            // The table unlinked after this one (ProbeCache.Unlink).
            public Table? NextUnlinked;
            // While this table is drained: the next slot the drain or the release visits, the entries moved into the newer
            // table and those a write there replaced, the live entries the drain has not reached (Ahead), and, for a
            // retention, the box it keeps and the box's cells not yet moved or replaced (KeepLeft).
            public int Cursor;
            public int Moved;
            public int Replaced;
            public long Ahead;
            public long KeepLeft;
            // Written under the gate, read by any reader (Shown): null for a table that drains whole or not at all.
            public volatile KeepBox? Keep;

            // Starts this table's drain into the head about to be linked to it: every entry is live and ahead of the
            // cursor, and with a box, hidden outside it from here on.
            public void BeginDrain(KeepBox? keep) {
                Cursor = 0;
                Moved = 0;
                Replaced = 0;
                Ahead = Count;
                KeepLeft = (keep?.Cells ?? 0L);
                Keep = keep;
            }
            // Empties the table and lays it out at a size for its cache to publish again, in the storage it holds, which
            // grows (keys, flags and indices; the arena, made again) only where the size asks for more than it holds; no
            // reader can reach it (it came back reclaimed, or was never published). The arena is made before anything
            // changes, so a refusal of its storage leaves the table as it was.
            public void Resize(int capacity, int entries) {
                if (entries > Values.Capacity) {
                    var grown = new PublishArena<ProbeData>(allocator: m_allocator, capacity: entries);

                    Values.Dispose();
                    Values = grown;
                } else {
                    Values.Reset();
                }
                m_keys.Resize(clear: true, length: capacity, preserve: false);
                m_used.Resize(clear: true, length: capacity, preserve: false);
                m_entries.Resize(clear: true, length: capacity, preserve: false);
                Capacity = capacity;
                EntryCapacity = entries;
                Count = 0;
                Older = null;
                NextUnlinked = null;
                Cursor = 0;
                Moved = 0;
                Replaced = 0;
                Ahead = 0L;
                KeepLeft = 0L;
                Keep = null;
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
