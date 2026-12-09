using System.Runtime.InteropServices;

namespace Puck.State;

/// <summary>What an <see cref="ArenaRowMirror"/> keeps current over a row's live numbers (a product, a sum, a
/// distribution, an index by key): it is handed the row's cells whole, or the number one key's cell lost and the one it
/// took, and never reads the row itself.</summary>
public interface IArenaRowFold {
    /// <summary>Replaces everything the fold holds with the row's live numbers.</summary>
    /// <param name="keys">Each number's key, parallel to <paramref name="values"/>; a key repeats only in a row that is not
    /// plainly keyed. Valid only for the call.</param>
    /// <param name="values">The numbers, in no particular order; valid only for the call.</param>
    void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values);
    /// <summary>Folds one key's change: the number its cell held out, the number it holds in, or both.</summary>
    /// <param name="key">The cell's key.</param>
    /// <param name="removes">Whether <paramref name="removed"/> leaves the row.</param>
    /// <param name="removed">The number that leaves; a value the fold holds when <paramref name="removes"/> holds.</param>
    /// <param name="adds">Whether <paramref name="added"/> joins the row.</param>
    /// <param name="added">The number that joins.</param>
    /// <returns><see langword="false"/> when the fold cannot take the change in place; the mirror then rebuilds it
    /// once every change is known, so the fold may be left in any state.</returns>
    bool TryChange(CellKey key, bool removes, long removed, bool adds, long added);
}
/// <summary>How an <see cref="ArenaRowMirror.Sync"/> brought its fold up to the row.</summary>
public enum ArenaRowSync : byte {
    /// <summary>Nothing the row holds moved since the last sync; the fold was not called.</summary>
    Unchanged,
    /// <summary>The fold took only the numbers that changed.</summary>
    Changed,
    /// <summary>The fold was rebuilt from every number the row holds.</summary>
    Rebuilt,
}
/// <summary>
/// Follows one row's live numbers for an <see cref="IArenaRowFold"/>, so the fold's work is proportional to what
/// changed rather than to the row. It keeps the number it last handed the fold under each key and, at each
/// <see cref="Sync"/>, finds the keys whose number may differ from that copy: the cells the arena's committed change
/// door reported since (<see cref="StateArena.TryReadCellMoves"/>: written cells, and members that joined or left,
/// whose order moves it can pass over), the keys the open scopes touch now
/// (<see cref="StateArena.TryCollectOpenKeys"/>), and the keys they touched at the last sync, whose copied numbers a
/// rewind may since have taken back with nothing reported. Where those cannot name the keys (a restore or another
/// change taken whole, the move feed overflowed, the open scopes changed the row in a way no key describes, a row that
/// is not plainly keyed), it walks the row once and compares every cell with its copy instead, still handing the fold
/// only what changed. It rebuilds the fold whole for a new arena, a row whose numbers move with the clock, a change set
/// larger than the row, or a fold that refuses a change.
/// </summary>
/// <remarks>
/// <para>
/// <b>Invariant.</b> After every <see cref="Sync"/>, the copy holds exactly the row's live numbers by key, and the
/// fold has been handed every difference between the copy before and after; so a fold built from nothing but those
/// calls equals the same fold rebuilt from the row. The copy differs from the row's committed numbers only at keys an
/// open scope touched, which it keeps pending. The mirror is the only reader of the row a fold has, which is what makes
/// a missed change impossible: every key whose number can differ is named by the arena's one change door, by the open
/// scopes' journal now, or by the pending keys, or else the whole row is walked.
/// </para>
/// <para>An instance is not safe for concurrent use; an owner shared across threads serializes its syncs.</para>
/// </remarks>
public sealed class ArenaRowMirror {
    [StructLayout(LayoutKind.Auto)]
    private struct Held {
        public long Value;
        public uint Mark;
    }
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Change(CellKey Key, bool Removes, long Removed, bool Adds, long Added);

    private readonly Dictionary<CellKey, Held> m_held = [];
    private readonly List<ArenaCellMove> m_moves = [];
    private readonly List<CellKey> m_keys = [];
    private readonly HashSet<CellKey> m_distinct = [];
    private readonly List<Change> m_changes = [];

    private long[] m_values = [];
    private CellKey[] m_valueKeys = [];
    private StateArena? m_arena;
    private ulong m_generation;
    private ulong m_tick;
    private ulong m_engineTick;
    private long m_place = -1L;

    // The keys whose copied number an open scope wrote at the last sync, which a rewind may take back with no change
    // reported; and whether some such key went unnamed, so only a walk finds them.
    private readonly List<CellKey> m_pending = [];

    private bool m_pendingUnknown;
    // The row repeats a key, so no copy by key can describe it: every sync rebuilds.
    private bool m_unkeyed;
    private uint m_mark;

    /// <summary>Initializes a new instance of the <see cref="ArenaRowMirror"/> class following one row.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    public ArenaRowMirror(int rowOrdinal) {
        RowOrdinal = rowOrdinal;
    }

    /// <summary>Gets the followed row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <summary>Gets how many syncs rebuilt the fold whole.</summary>
    public long Rebuilds { get; private set; }
    /// <summary>Gets how many syncs walked the whole row to find what changed without rebuilding the fold.</summary>
    public long Walks { get; private set; }
    /// <summary>Gets how many changes the fold was handed in place.</summary>
    public long Changes { get; private set; }

    /// <summary>Brings a fold up to the row's live numbers in an arena.</summary>
    /// <param name="arena">The arena; a different arena from the last sync's rebuilds the fold.</param>
    /// <param name="time">The clocks live numbers are read at.</param>
    /// <param name="fold">The fold, the same one at every sync of this mirror.</param>
    /// <returns>How the fold was brought up.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> or <paramref name="fold"/> is <see langword="null"/>.</exception>
    public ArenaRowSync Sync(StateArena arena, in ArenaTime time, IArenaRowFold fold) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: fold);
        var generation = arena.RowGeneration(rowOrdinal: RowOrdinal);
        var timed = arena.Layout[RowOrdinal].HasTraits;

        if (ReferenceEquals(objA: arena, objB: m_arena) && (generation == m_generation) && (!timed || ((time.Tick == m_tick) && (time.EngineTick == m_engineTick)))) {
            return ArenaRowSync.Unchanged;
        }
        var adopted = !ReferenceEquals(objA: arena, objB: m_arena);

        if (adopted) {
            m_arena = arena;
            m_place = -1L;
            m_unkeyed = false;
            m_pending.Clear();
            arena.WatchCellMoves(rowOrdinal: RowOrdinal);
        }
        (m_generation, m_tick, m_engineTick) = (generation, time.Tick, time.EngineTick);
        m_moves.Clear();
        m_keys.Clear();
        // Read on every sync, so the place stays current however the copy is brought up.
        var described = arena.TryReadCellMoves(into: m_moves, place: ref m_place);
        // The keys an open scope wrote now: the copy settles on their uncommitted numbers, so they stay pending until
        // a later sync compares them again, after a commit the feed reports or a rewind nothing reports.
        var pending = m_pending.Count;
        var open = (NamesKeys(arena: arena) && arena.TryCollectOpenKeys(ignoreOrder: true, keys: m_pending, rows: [RowOrdinal]));

        if (adopted || timed || m_unkeyed) {
            Rebuild(arena: arena, fold: fold, time: in time);
            Settle(open: open, pending: pending);
            return ArenaRowSync.Rebuilt;
        }
        var walk = (!described || m_pendingUnknown || !open);

        foreach (var move in CollectionsMarshal.AsSpan(list: m_moves)) {
            if (move.Row != RowOrdinal) { continue; }
            // A member that joined or left is compared like a written cell; a slots move changes no key's number, since
            // every key it carried in or out has a member move of its own.
            if (move.Kind is ArenaCellMoveKind.Cell or ArenaCellMoveKind.Member) {
                m_keys.Add(item: move.Key);
            } else if (move.Kind != ArenaCellMoveKind.Slots) {
                walk = true;
                break;
            }
        }
        m_keys.AddRange(collection: m_pending);
        Settle(open: open, pending: pending);
        // A key is named once per write and once per open-scope entry, so the walk is weighed against the distinct
        // keys alone.
        m_distinct.Clear();
        foreach (var key in CollectionsMarshal.AsSpan(list: m_keys)) { if (m_distinct.Count > m_held.Count) { break; } _ = m_distinct.Add(item: key); }
        walk |= (m_distinct.Count > m_held.Count);
        m_changes.Clear();
        if (walk) {
            if (!TryWalk(arena: arena, time: in time)) {
                Rebuild(arena: arena, fold: fold, time: in time);
                return ArenaRowSync.Rebuilt;
            }
            Walks++;
        } else {
            foreach (var key in m_distinct) { Compare(arena: arena, key: key, time: in time); }
        }
        if (m_changes.Count == 0) {
            return ArenaRowSync.Unchanged;
        }
        if (m_changes.Count > m_held.Count) {
            RebuildFromCopy(fold: fold);
            return ArenaRowSync.Rebuilt;
        }
        foreach (var change in CollectionsMarshal.AsSpan(list: m_changes)) {
            if (!fold.TryChange(added: change.Added, adds: change.Adds, key: change.Key, removed: change.Removed, removes: change.Removes)) {
                RebuildFromCopy(fold: fold);
                return ArenaRowSync.Rebuilt;
            }
        }
        Changes += m_changes.Count;
        return ArenaRowSync.Changed;
    }

    // Whether the open scopes' journal can name the keys of the row it touched: a keyed row not held by a pool's
    // instances.
    private bool NamesKeys(StateArena arena) =>
        ((arena.Layout[RowOrdinal].Shape == RowShape.Keyed) && !arena.Catalog.IsPoolRow(rowOrdinal: RowOrdinal));
    // Keeps only the keys the open scopes touch now as pending, the earlier pending keys having been compared; when the
    // open scopes could not name them, a later sync walks instead.
    private void Settle(bool open, int pending) {
        m_pendingUnknown = !open;
        if (!open) {
            m_pending.Clear();
            return;
        }
        m_pending.RemoveRange(count: pending, index: 0);
    }
    // Compares one key's live number with the copy, records the difference and settles the copy.
    private void Compare(StateArena arena, CellKey key, in ArenaTime time) {
        var live = arena.TryReadHeldNumber(key: key, rowOrdinal: RowOrdinal, time: in time, value: out var value);
        ref var held = ref CollectionsMarshal.GetValueRefOrNullRef(dictionary: m_held, key: key);

        if (System.Runtime.CompilerServices.Unsafe.IsNullRef(source: ref held)) {
            if (live) {
                m_held.Add(key: key, value: new Held { Mark = m_mark, Value = value });
                m_changes.Add(item: new Change(Added: value, Adds: true, Key: key, Removed: 0L, Removes: false));
            }
            return;
        }
        if (!live) {
            m_changes.Add(item: new Change(Added: 0L, Adds: false, Key: key, Removed: held.Value, Removes: true));
            _ = m_held.Remove(key: key);
            return;
        }
        if (held.Value != value) {
            m_changes.Add(item: new Change(Added: value, Adds: true, Key: key, Removed: held.Value, Removes: true));
            held.Value = value;
        }
    }
    // Walks every cell of the row against the copy, recording each difference and settling the copy; false when the
    // row repeats a key.
    private bool TryWalk(StateArena arena, in ArenaTime time) {
        var mark = ++m_mark;
        var cursor = 0;

        while (arena.TryNextLiveNumber(cursor: ref cursor, key: out var key, rowOrdinal: RowOrdinal, time: in time, value: out var value)) {
            ref var held = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary: m_held, exists: out var exists, key: key);

            if (!exists) {
                held = new Held { Mark = mark, Value = value };
                m_changes.Add(item: new Change(Added: value, Adds: true, Key: key, Removed: 0L, Removes: false));
                continue;
            }
            if (held.Mark == mark) {
                m_unkeyed = true;
                return false;
            }
            held.Mark = mark;
            if (held.Value != value) {
                m_changes.Add(item: new Change(Added: value, Adds: true, Key: key, Removed: held.Value, Removes: true));
                held.Value = value;
            }
        }
        m_keys.Clear();
        foreach (var (key, held) in m_held) {
            if (held.Mark != mark) {
                m_keys.Add(item: key);
                m_changes.Add(item: new Change(Added: 0L, Adds: false, Key: key, Removed: held.Value, Removes: true));
            }
        }
        foreach (var key in CollectionsMarshal.AsSpan(list: m_keys)) { _ = m_held.Remove(key: key); }
        return true;
    }
    // Takes a fresh copy of the row and rebuilds the fold from it.
    private void Rebuild(StateArena arena, IArenaRowFold fold, in ArenaTime time) {
        var mark = ++m_mark;
        var count = 0;
        var cursor = 0;

        m_held.Clear();
        while (arena.TryNextLiveNumber(cursor: ref cursor, key: out var key, rowOrdinal: RowOrdinal, time: in time, value: out var value)) {
            if (count == m_values.Length) {
                Array.Resize(array: ref m_values, newSize: Math.Max(val1: 16, val2: (count * 2)));
                Array.Resize(array: ref m_valueKeys, newSize: m_values.Length);
            }
            m_valueKeys[count] = key;
            m_values[count++] = value;
            if (m_unkeyed) { continue; }
            ref var held = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary: m_held, exists: out var exists, key: key);

            if (exists) {
                m_unkeyed = true;
                m_held.Clear();
                continue;
            }
            held = new Held { Mark = mark, Value = value };
        }
        Rebuilds++;
        fold.Rebuild(keys: m_valueKeys.AsSpan(length: count, start: 0), values: m_values.AsSpan(length: count, start: 0));
    }

    /// <summary>Rebuilds a fold from a row's live numbers once, following nothing afterwards.</summary>
    /// <param name="arena">The arena.</param>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="time">The clocks live numbers are read at.</param>
    /// <param name="fold">The fold.</param>
    /// <param name="scratch">The calling thread's scratch, which lends the numbers' buffer for the call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/>, <paramref name="fold"/> or
    /// <paramref name="scratch"/> is <see langword="null"/>.</exception>
    public static void Fill(StateArena arena, int rowOrdinal, in ArenaTime time, IArenaRowFold fold, Puck.Abstractions.Memory.ScratchContext scratch) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: fold);
        ArgumentNullException.ThrowIfNull(argument: scratch);
        using var values = scratch.List<long>(capacity: arena.CellCount(rowOrdinal: rowOrdinal));
        using var keys = scratch.List<CellKey>(capacity: arena.CellCount(rowOrdinal: rowOrdinal));
        var cursor = 0;

        while (arena.TryNextLiveNumber(cursor: ref cursor, key: out var key, rowOrdinal: rowOrdinal, time: in time, value: out var value)) {
            keys.Add(item: key);
            values.Add(item: value);
        }
        fold.Rebuild(keys: keys.Span, values: values.Span);
    }

    private void RebuildFromCopy(IArenaRowFold fold) {
        var count = 0;

        if (m_values.Length < m_held.Count) {
            m_values = new long[m_held.Count];
            m_valueKeys = new CellKey[m_held.Count];
        }
        foreach (var (key, held) in m_held) {
            m_valueKeys[count] = key;
            m_values[count++] = held.Value;
        }
        Rebuilds++;
        fold.Rebuild(keys: m_valueKeys.AsSpan(length: count, start: 0), values: m_values.AsSpan(length: count, start: 0));
    }
}
