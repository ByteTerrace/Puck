using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>One compiled family's due list: which rules, and which bindings of a keyed sweep, must be visited this
/// tick, and the dependency index that pushes a rule or one of its bindings onto it when something it reads moves.
/// Built per compiled array, latch and host fact epoch; never hashed, and dropped whenever anything it relied on could
/// have moved unseen (the arena replaced, the latch's scheduler caches forgotten), which marks every rule due.</summary>
/// <remarks>
/// <para>The invariant is <see cref="RuleEvaluator"/>'s: a sweep the list leaves alone is one an in-place sweep would
/// reproduce, in the bindings it holds, each binding's verdict, the latch and the firings it spends. The list routes a
/// move from nothing but what the rule's schedules declare (<see cref="RuleSchedule"/>), each dependency at the
/// granularity declared for it, and one method turns the declarations into the readers a move reaches
/// (<c>Follow</c>):</para>
/// <list type="bullet">
/// <item><description>What decides a sweep's bindings (<see cref="RuleSchedule.Set"/>): a row for its members
/// (<see cref="SetReach.Members"/>) is reached by a move that takes the row whole, a row for its values
/// (<see cref="SetReach.Values"/>) by any move of it, and a host fact by any move the host reports for its scope. A
/// body sweep's next visit then finds who joined or left by comparing the bodies it binds with those its last visit
/// bound (<see cref="SnapshotLive"/>); any other rule is due in full.</description></item>
/// <item><description>What a judgement or a settled firing reads: a row by how the judgement reaches its cells
/// (<see cref="RowReach"/>), a host fact by the scope it is read for. A read under the binding's own key or for its
/// own body (<see cref="RowReach.Each"/>, <see cref="FactRead.EachBody"/>) is reached as the one binding the move
/// names; a read of one host scope by that scope's moves, and a read of a whole source
/// (<see cref="FactRead.Whole"/>) by any move of the source, in full.</description></item>
/// </list>
/// <para>A rule also goes on in full when its schedule is volatile or its set is one no version covers (always), and
/// when its last visit left a verdict to judge again (a Level gate that held, a refusal); a binding stays on while
/// its outcome spends a firing ceiling the sweep's later bindings are counted against
/// (<see cref="RuleEvaluator"/>'s <c>FiringCap</c>). The only producers of a move are the arena's moved-cell feed, fed
/// by the one door every committed change is described through (<see cref="StateArena.TryReadCellMoves"/>), and the
/// host's moved-fact feed (<see cref="IStateReader.DrainFactMoves"/>), whose versions are what
/// <see cref="RuleEvaluator"/>'s version door reads; a dependency neither feed can report keeps its schedule volatile
/// or its set unversioned.</para>
/// <para>Order: a mark lands where the walk has not yet reached (this tick) or has passed (next tick), which is exactly
/// where an in-place version check would first see the move.</para>
/// </remarks>
internal sealed class RuleDueList : IDisposable {
    /// <summary>How a rule is visited when it is due.</summary>
    public enum Visit : byte {
        /// <summary>Every tick, in full.</summary>
        Always,

        /// <summary>When due, in full.</summary>
        Whole,

        /// <summary>A keyed row's sweep, due per key.</summary>
        RowSweep,

        /// <summary>A sweep whose keys are body indices (the live bodies, or a host set that binds bodies), due per body.</summary>
        BodySweep,

        /// <summary>A sweep over a row family's members, due per member and key.</summary>
        FamilySweep,
    }

    private readonly record struct WakeEntry(int Key, ulong Wake);

    // Binding indices are non-negative. A cancelled deadline keeps its slot until the next
    // scan or growth so a lookup never stops in the middle of a probe chain.
    private struct NativeWakeMap {
        private OwnedBuffer<WakeEntry>? m_entries;
        private int m_used;

        public readonly bool Initialized => (m_entries is not null);

        public void Clear() {
            if (m_used == 0) { return; }
            m_entries!.GetSpan().Fill(value: new WakeEntry(Key: -1, Wake: 0));
            m_used = 0;
        }

        public void Set(int key, ulong wake, NativeStorage storage) {
            if (m_entries is { } entries) {
                var slot = Find(entries: entries, key: key);
                if (entries[slot].Key == key) {
                    entries[slot] = new WakeEntry(Key: key, Wake: wake);
                    return;
                }
            }
            if (wake == ulong.MaxValue) { return; }
            if ((m_entries is null) || (m_used >= (m_entries.Length / 2))) {
                var previous = m_entries;
                m_entries = storage.Buffer<WakeEntry>(length: ArrayCapacity.TableSlots(count: (m_used + 1)));
                m_entries.GetSpan().Fill(value: new WakeEntry(Key: -1, Wake: 0));
                m_used = 0;
                if (previous is not null) {
                    foreach (var entry in previous) {
                        if ((entry.Key >= 0) && (entry.Wake != ulong.MaxValue)) { Insert(entry: entry); }
                    }
                    storage.Free(held: previous);
                }
            }
            Insert(entry: new WakeEntry(Key: key, Wake: wake));
        }

        private static int Find(OwnedBuffer<WakeEntry> entries, int key) {
            var mask = (entries.Length - 1);
            var slot = (int)(InvertibleBitMix.Mix64(value: (ulong)key) & (ulong)mask);
            while ((entries[slot].Key >= 0) && (entries[slot].Key != key)) {
                slot = ((slot + 1) & mask);
            }
            return slot;
        }

        private void Insert(WakeEntry entry) {
            m_entries![Find(entries: m_entries, key: entry.Key)] = entry;
            m_used++;
        }

        public void WakeDue(ulong tick, RuleDueList list, int ruleIndex, OwnedBuffer<WakeEntry> scratch, out ulong earliest) {
            earliest = ulong.MaxValue;
            if (m_used == 0) { return; }
            scratch.Clear();
            foreach (var entry in m_entries!) {
                if ((entry.Key < 0) || (entry.Wake == ulong.MaxValue)) { continue; }
                if (entry.Wake <= tick) {
                    list.SetBinding(binding: entry.Key, index: ruleIndex);
                } else {
                    earliest = Math.Min(val1: earliest, val2: entry.Wake);
                    scratch.Add(item: entry);
                }
            }
            Clear();
            foreach (var entry in scratch) { Insert(entry: entry); }
        }
    }

    // The table owns each key's identity and generation. Snapshots only need its local ordinal.
    private static void SnapshotKeys(List<CellKey> keys, OwnedBuffer<int> into) {
        into.Resize(length: keys.Count, clear: false, preserve: false);
        for (var index = 0; (index < keys.Count); index++) { into[index] = keys[index].Ordinal; }
    }

    // The keys a swept row held when a sweep last snapshotted it, shared by every rule sweeping the row. It stands
    // while the row's structure version does: the row then holds the same cells in the same order, so a position
    // names the same binding for every rule and across ticks.
    public sealed class RowSnapshot(NativeStorage storage) {
        public readonly OwnedBuffer<int> KeyOrdinals = storage.Buffer<int>(length: 0);
        public int Count => KeyOrdinals.Length;
        public ulong Structure = ulong.MaxValue;
        private readonly OwnedLongMap<int> m_positions = storage.Hold(new OwnedLongMap<int>(allocator: storage.Allocator, observer: storage.Observer));
        private bool m_indexed;

        public void Take(List<CellKey> keys, ulong structure) {
            SnapshotKeys(keys: keys, into: KeyOrdinals);
            Structure = structure;
            m_indexed = false;
        }

        public void Reset() {
            KeyOrdinals.Clear();
            Structure = ulong.MaxValue;
            m_positions.Clear();
            m_indexed = false;
        }

        public bool TryPositionOf(CellKey key, out int position) {
            if (!m_indexed) {
                m_positions.Clear();
                for (var index = 0; (index < Count); index++) {
                    m_positions.Set(key: KeyOrdinals[index], value: index);
                }
                m_indexed = true;
            }

            return m_positions.TryGetValue(key: key.Ordinal, value: out position);
        }
    }

    // The (member, key) bindings a family's members held when a sweep last snapshotted them, shared by every rule
    // sweeping the family: in family order, then each member's cell order. It stands while every member's structure
    // version does, so a position names the same binding for every rule and across ticks.
    public sealed class FamilySnapshot(NativeStorage storage) {
        public readonly OwnedBuffer<int> KeyOrdinals = storage.Buffer<int>(length: 0);
        public readonly OwnedBuffer<int> Members = storage.Buffer<int>(length: 0);
        public int Count => KeyOrdinals.Length;
        public long Generation;
        private readonly OwnedBuffer<ulong> m_structures = storage.Buffer<ulong>(length: 0);
        private readonly OwnedBuffer<int> m_starts = storage.Buffer<int>(length: 0);
        private readonly OwnedLongMap<int> m_positions = storage.Hold(new OwnedLongMap<int>(allocator: storage.Allocator, observer: storage.Observer));
        private readonly OwnedLongMap<long> m_byKeyRanges = storage.Hold(new OwnedLongMap<long>(allocator: storage.Allocator, observer: storage.Observer));
        private readonly OwnedBuffer<int> m_byKeyPositions = storage.Buffer<int>(length: 0);
        private bool m_indexed;
        private bool m_rangesIndexed;

        public void Take(List<CellKey> keys, List<int> members, StateArena arena, RowFamily family, int span) {
            SnapshotKeys(keys: keys, into: KeyOrdinals);
            Members.CopyFrom(source: CollectionsMarshal.AsSpan(list: members));
            m_starts.Resize(length: (span + 2), clear: false, preserve: false);
            var position = 0;

            for (var member = 0; (member <= (span + 1)); member++) {
                while ((position < Count) && (Members[position] < member)) {
                    position++;
                }
                m_starts[member] = position;
            }
            m_structures.Clear();
            foreach (var ordinal in family.Ordinals()) {
                m_structures.Add(item: arena.RowStructureVersion(rowOrdinal: ordinal));
            }
            Generation++;
            m_indexed = m_rangesIndexed = false;
        }

        public void Reset() {
            KeyOrdinals.Clear();
            Members.Clear();
            Generation = 0L;
            m_positions.Clear();
            m_byKeyRanges.Clear();
            m_indexed = m_rangesIndexed = false;
        }

        public bool Stands(StateArena arena, RowFamily family) {
            if (Generation == 0L) {
                return false;
            }

            var index = 0;

            foreach (var ordinal in family.Ordinals()) {
                if ((index >= m_structures.Length) || (m_structures[index++] != arena.RowStructureVersion(rowOrdinal: ordinal))) {
                    return false;
                }
            }

            return (index == m_structures.Length);
        }
        // The positions of one member's bindings, empty for a member the snapshot holds none of.
        public (int Start, int End) RangeOf(int member) => ((((uint)member) < ((uint)(m_starts.Length - 1)))
            ? (m_starts[member], m_starts[member + 1])
            : (0, 0));
        public bool TryPositionOf(int member, CellKey key, out int position) {
            if (!m_indexed) {
                m_positions.Clear();
                for (var index = 0; (index < Count); index++) {
                    m_positions.Set(key: PositionKey(member: Members[index], ordinal: KeyOrdinals[index]), value: index);
                }
                m_indexed = true;
            }
            return m_positions.TryGetValue(key: PositionKey(member: member, ordinal: key.Ordinal), value: out position);
        }

        private static long PositionKey(int member, int ordinal) => (((long)member << 32) | (uint)ordinal);

        public ReadOnlySpan<int> PositionsOf(CellKey key) {
            if (!m_rangesIndexed) { IndexRanges(); }
            return (m_byKeyRanges.TryGetValue(key: key.Ordinal, value: out var range)
                ? m_byKeyPositions.AsSpan(start: (int)(range >> 32), length: (int)(uint)range)
                : []);
        }

        // Each range holds the start in the upper word and the length in the lower. Reserve its
        // end first, then fill backwards so each key visits its bindings in snapshot order.
        private void IndexRanges() {
            m_byKeyRanges.Clear();
            m_byKeyPositions.Resize(length: Count, clear: false, preserve: false);
            foreach (var ordinal in KeyOrdinals) {
                m_byKeyRanges.TryGetValue(key: ordinal, value: out var length);
                m_byKeyRanges.Set(key: ordinal, value: (length + 1));
            }
            var end = 0;
            for (var index = (Count - 1); (index >= 0); index--) {
                var key = KeyOrdinals[index];
                m_byKeyRanges.TryGetValue(key: key, value: out var range);
                var cursor = (int)(range >> 32);
                if (cursor == 0) {
                    end += (int)range;
                    cursor = end;
                }
                m_byKeyPositions[--cursor] = index;
                m_byKeyRanges.Set(key: key, value: (((long)cursor << 32) | (uint)range));
            }
            m_rangesIndexed = true;
        }
    }

    private readonly RuleEvaluator m_evaluator;
    private readonly IStateReader m_host;
    private readonly Visit[] m_kinds;
    private readonly ulong[] m_due;
    // The walk each rule was last visited in, or -1: what a rule's elided ticks are counted from when it is next
    // visited or read, so a walk that visits few rules costs nothing for the rest.
    private readonly long[] m_settledWalk;
    private long m_walk;
    private int m_visits;
    private readonly bool[] m_full;
    // Why each rule was last marked due in full, and the row a whole-row move named (-1 for none): what a full visit
    // records in its rule's spent counts (RuleLatch.RuleSpent.LastFull), so a sweep that keeps walking every binding
    // says what sent it.
    private readonly RuleFullCause[] m_fullCause;
    private readonly int[] m_fullRow;
    // The earliest deadline a rule's verdicts must be judged again at: for a keyed sweep, never later than the
    // earliest of its bindings' own (m_bindingWakes), which a lower one only costs a look at.
    private readonly ulong[] m_wake;
    // A keyed sweep's bindings' deadlines, by the binding the sweep's due bits name: what a deadline coming due marks,
    // so it judges the bindings whose deadline it is rather than the whole sweep. Every binding a visit judges records
    // its own (RuleEvaluator.SweepBinding), and a full visit judges every binding, so it starts the table afresh.
    private readonly NativeWakeMap[] m_bindingWakes;
    private readonly OwnedBuffer<WakeEntry> m_wakeScratch;
    // The due bindings of a keyed sweep: by body index for a body sweep, by position in the row's snapshot for a row
    // sweep.
    private readonly ulong[]?[] m_bindings;
    // The bodies a body sweep's last visit bound, and whether something that decides them moved since
    // (RuleSchedule.Set): the visit that follows compares the bodies it binds with these.
    private readonly ulong[]?[] m_live;
    private readonly bool[] m_setMoved;
    private ulong[] m_liveScratch = [];
    // A row sweep's snapshot, and the structure version of the row the rule's due positions were marked against.
    private readonly RowSnapshot?[] m_snapshots;
    private readonly ulong[] m_sweptStructure;
    // A family sweep's snapshot, and the snapshot generation the rule's due positions were marked against.
    private readonly FamilySnapshot?[] m_familySnapshots;
    private readonly long[] m_sweptGeneration;
    private int m_epoch;
    // The schedules the index follows, per rule: the judgement's, and the settled firing's or null (Follow). A list
    // whose rules derive these same schedules under a new fact epoch follows the same declarations (TryRestart).
    private readonly RuleSchedule[] m_followed;
    private readonly RuleSchedule?[] m_followedFirings;
    // A rule a move reaches whole, and whether the move reached what decides its bindings (RuleSchedule.Set) rather
    // than something a judgement or a settled firing reads.
    private readonly record struct Reader(int Rule, bool Set);

    private readonly NativeStorage m_storage = new();
    private readonly FrozenEdges<int, Reader> m_anyRowReaders;
    private readonly FrozenEdges<int, int> m_eachRowReaders;
    private readonly FrozenEdges<(int Row, int Key), Reader> m_cellReaders;
    private readonly FrozenEdges<int, Reader> m_wholeRowReaders;
    // The keyed sweeps that read a row as the family member one binding's key selects, with that member's index.
    private readonly FrozenEdges<int, (int Rule, int Member)> m_memberRowReaders;
    // The family sweeps that read the cell under $each of the member $member selects: a move of cell k of member m's row
    // reaches member m's binding keyed k, and a move of the row whole member m's bindings.
    private readonly FrozenEdges<int, (int Rule, int Member)> m_memberEachRowReaders;
    // The family sweeps that read a row's cell under $member: a move of the cell whose key spells index m reaches
    // member m's bindings.
    private readonly FrozenEdges<int, int> m_memberKeyRowReaders;
    // Readers by the scope they read a host source for: one scope the host names (that scope's moves), the body bound
    // to $each (the binding the moved body is), and the source as a whole (any move of it).
    private readonly FrozenEdges<(int Source, int Body), Reader> m_scopedFactReaders;
    // Every reader of one scope of a source, whatever scope it names: a move the host reports for the source as a
    // whole (FactRead.Whole) reaches each of them, as it reaches the source's $each and whole readers.
    private readonly FrozenEdges<int, Reader> m_scopedFactReadersBySource;
    private readonly FrozenEdges<int, int> m_eachFactReaders;
    private readonly FrozenEdges<int, Reader> m_wholeFactReaders;
    private readonly List<ArenaCellMove> m_moves = [];

    /// <summary>Releases native CSR index storage held by the due list.</summary>
    public void Dispose() => m_storage.Dispose();

    private StateArena? m_arena;
    // The list's place in the arena's cell moves: every cell that moved before it has been pushed onto the list.
    private long m_movesRead = -1L;
    private long m_latchEpoch = -1L;

    /// <summary>Initializes a due list over one compiled family, every rule due.</summary>
    /// <param name="evaluator">The evaluator whose schedules and host the list reads.</param>
    /// <param name="rules">The compiled family.</param>
    /// <param name="latch">The family's edge latch.</param>
    public RuleDueList(RuleEvaluator evaluator, CompiledRule[] rules, RuleLatch latch) {
        m_evaluator = evaluator;
        m_host = evaluator.Host;
        m_epoch = m_host.FactScheduleEpoch;
        Rules = rules;
        Latch = latch;
        States = latch.States(rules: rules);
        m_kinds = new Visit[rules.Length];
        m_due = new ulong[rules.Length.CeilingDivide(divisor: 64)];
        m_settledWalk = new long[rules.Length];
        m_full = new bool[rules.Length];
        m_fullCause = new RuleFullCause[rules.Length];
        m_fullRow = new int[rules.Length];
        m_wake = new ulong[rules.Length];
        Array.Fill(array: m_wake, value: ulong.MaxValue);
        m_bindingWakes = new NativeWakeMap[rules.Length];
        m_wakeScratch = m_storage.Buffer<WakeEntry>(length: 0);
        m_bindings = new ulong[]?[rules.Length];
        m_live = new ulong[]?[rules.Length];
        m_setMoved = new bool[rules.Length];
        m_snapshots = new RowSnapshot?[rules.Length];
        m_sweptStructure = new ulong[rules.Length];
        Array.Fill(array: m_sweptStructure, value: ulong.MaxValue);
        m_familySnapshots = new FamilySnapshot?[rules.Length];
        m_sweptGeneration = new long[rules.Length];
        m_followed = new RuleSchedule[rules.Length];
        m_followedFirings = new RuleSchedule?[rules.Length];

        var index = (ThreadIndex ?? new Index());
        ThreadIndex = null;

        try {
            for (var rule = 0; (rule < rules.Length); rule++) {
                var schedule = evaluator.ScheduleOf(rule: rules[rule], state: States[rule]);
                var kind = Classify(evaluator: evaluator, rule: rules[rule], schedule: schedule);

                m_kinds[rule] = kind;
                m_followed[rule] = schedule;
                m_followedFirings[rule] = SettledFiring(state: States[rule]);
                if (kind == Visit.Always) {
                    continue;
                }
                if (kind == Visit.RowSweep) {
                    m_snapshots[rule] = index.Snapshot(storage: m_storage, row: rules[rule].ForEachOrdinal);
                }
                if ((kind == Visit.FamilySweep) && (rules[rule].ForEachFamily is { } swept)) {
                    m_familySnapshots[rule] = index.FamilySnapshot(storage: m_storage, family: swept.Name.Value);
                }
                // A Level firing taken as settled stands on everything the firing reads or writes, so a move of any of it
                // puts the rule, or the binding it reaches, back on the list.
                Follow(firing: m_followedFirings[rule], index: index, kind: kind, rule: rule, schedule: schedule);
            }

            m_anyRowReaders = Freeze(edges: index.AnyRow, seen: ref index.ReaderSeen, storage: m_storage);
            m_eachRowReaders = Freeze(edges: index.EachRow, seen: ref index.IntSeen, storage: m_storage);
            m_cellReaders = Freeze(edges: index.Cell, seen: ref index.ReaderSeen, storage: m_storage);
            m_wholeRowReaders = Freeze(edges: index.WholeRow, seen: ref index.ReaderSeen, storage: m_storage);
            m_scopedFactReaders = Freeze(edges: index.ScopedFact, seen: ref index.ReaderSeen, storage: m_storage);
            m_scopedFactReadersBySource = Freeze(edges: index.ScopedFactBySource, seen: ref index.ReaderSeen, storage: m_storage);
            m_eachFactReaders = Freeze(edges: index.EachFact, seen: ref index.IntSeen, storage: m_storage);
            m_wholeFactReaders = Freeze(edges: index.WholeFact, seen: ref index.ReaderSeen, storage: m_storage);
            m_memberRowReaders = Freeze(edges: index.MemberRow, seen: ref index.MemberSeen, storage: m_storage);
            m_memberEachRowReaders = Freeze(edges: index.MemberEachRow, seen: ref index.MemberSeen, storage: m_storage);
            m_memberKeyRowReaders = Freeze(edges: index.MemberKeyRow, seen: ref index.IntSeen, storage: m_storage);
        } finally {
            index.Reset();
            ThreadIndex = index;
        }
        MarkAll();
    }

    [ThreadStatic] private static Index? ThreadIndex;

    // The dependency index as it is gathered into reusable flat native edge buffers per thread, then sorted and
    // deduplicated into compact native CSR runs per key.
    private sealed class Index {
        private readonly NativeStorage m_storage;
        public readonly OwnedBuffer<(int Key, Reader Reader)> AnyRow;
        public readonly OwnedBuffer<(int Key, int Reader)> EachRow;
        public readonly OwnedBuffer<((int Row, int Key) Key, Reader Reader)> Cell;
        public readonly OwnedBuffer<(int Key, Reader Reader)> WholeRow;
        public readonly OwnedBuffer<(int Key, (int Rule, int Member) Reader)> MemberRow;
        public readonly OwnedBuffer<(int Key, (int Rule, int Member) Reader)> MemberEachRow;
        public readonly OwnedBuffer<(int Key, int Reader)> MemberKeyRow;
        public readonly OwnedBuffer<((int Source, int Body) Key, Reader Reader)> ScopedFact;
        public readonly OwnedBuffer<(int Key, Reader Reader)> ScopedFactBySource;
        public readonly OwnedBuffer<(int Key, int Reader)> EachFact;
        public readonly OwnedBuffer<(int Key, Reader Reader)> WholeFact;

        public Index() {
            m_storage = new NativeStorage();
            AnyRow = m_storage.Buffer<(int Key, Reader Reader)>(length: 0);
            EachRow = m_storage.Buffer<(int Key, int Reader)>(length: 0);
            Cell = m_storage.Buffer<((int Row, int Key) Key, Reader Reader)>(length: 0);
            WholeRow = m_storage.Buffer<(int Key, Reader Reader)>(length: 0);
            MemberRow = m_storage.Buffer<(int Key, (int Rule, int Member) Reader)>(length: 0);
            MemberEachRow = m_storage.Buffer<(int Key, (int Rule, int Member) Reader)>(length: 0);
            MemberKeyRow = m_storage.Buffer<(int Key, int Reader)>(length: 0);
            ScopedFact = m_storage.Buffer<((int Source, int Body) Key, Reader Reader)>(length: 0);
            ScopedFactBySource = m_storage.Buffer<(int Key, Reader Reader)>(length: 0);
            EachFact = m_storage.Buffer<(int Key, int Reader)>(length: 0);
            WholeFact = m_storage.Buffer<(int Key, Reader Reader)>(length: 0);
        }

        public HashSet<Reader>? ReaderSeen;
        public HashSet<int>? IntSeen;
        public HashSet<(int Rule, int Member)>? MemberSeen;

        private readonly Dictionary<int, RowSnapshot> m_snapshots = [];
        private readonly Dictionary<string, FamilySnapshot> m_familySnapshots = new(comparer: StringComparer.Ordinal);

        // One snapshot per swept row and per swept family, shared by every rule sweeping it.
        public RowSnapshot Snapshot(NativeStorage storage, int row) => (m_snapshots.TryGetValue(key: row, value: out var held) ? held : (m_snapshots[row] = new RowSnapshot(storage: storage)));
        public FamilySnapshot FamilySnapshot(NativeStorage storage, string family) => (m_familySnapshots.TryGetValue(key: family, value: out var held) ? held : (m_familySnapshots[family] = new FamilySnapshot(storage: storage)));

        public void Reset() {
            AnyRow.Clear();
            EachRow.Clear();
            Cell.Clear();
            WholeRow.Clear();
            MemberRow.Clear();
            MemberEachRow.Clear();
            MemberKeyRow.Clear();
            ScopedFact.Clear();
            ScopedFactBySource.Clear();
            EachFact.Clear();
            WholeFact.Clear();
            ReaderSeen?.Clear();
            IntSeen?.Clear();
            MemberSeen?.Clear();
            m_snapshots.Clear();
            m_familySnapshots.Clear();
        }

        public static void Add<TKey, TReader>(OwnedBuffer<(TKey Key, TReader Reader)> edges, TKey key, TReader reader)
            where TKey : unmanaged
            where TReader : unmanaged =>
            edges.Add(item: (key, reader));
    }

    // The one place a rule's declared dependencies become the readers a move reaches: what decides its bindings
    // (schedule.Set), what its judgement reads (schedule) and what its settled firing reads (firing). Drain and
    // ApplyFactMoves route by the index this fills and by nothing else, so a dependency reaches a rule only as its
    // schedule declared it.
    private static void Follow(Index index, int rule, Visit kind, RuleSchedule schedule, RuleSchedule? firing) {
        var whole = new Reader(Rule: rule, Set: false);
        var set = new Reader(Rule: rule, Set: true);

        foreach (var row in schedule.Set.Rows) {
            // The row's members and order move only with a move that takes it whole; its values with any move.
            Index.Add(edges: index.WholeRow, key: row.Row, reader: set);
            if (row.Reach == SetReach.Values) {
                Index.Add(edges: index.AnyRow, key: row.Row, reader: set);
            }
        }
        foreach (var fact in schedule.Set.Facts) {
            Fact(fact: fact, reader: set);
        }
        Rows(read: schedule);
        if (firing is not null) {
            Rows(read: firing);
        }
        foreach (var fact in schedule.Facts) {
            if (fact.Body == FactRead.EachBody) {
                Index.Add(edges: index.EachFact, key: fact.Source, reader: rule);
            } else {
                Fact(fact: fact, reader: whole);
            }
        }
        if (firing is not null) {
            foreach (var fact in firing.Facts) {
                if (fact.Body == FactRead.EachBody) {
                    Index.Add(edges: index.EachFact, key: fact.Source, reader: rule);
                } else {
                    Fact(fact: fact, reader: whole);
                }
            }
        }

        // A fact read for one scope the host names, or for its source as a whole. A set's facts are always one of
        // the two, since a set is chosen before any binding is bound (SweepSet.Builder.Fact).
        void Fact(FactRead fact, Reader reader) {
            if (fact.Body == FactRead.Whole) {
                Index.Add(edges: index.WholeFact, key: fact.Source, reader: reader);
            } else {
                Index.Add(edges: index.ScopedFact, key: (fact.Source, fact.Body), reader: reader);
                Index.Add(edges: index.ScopedFactBySource, key: fact.Source, reader: reader);
            }
        }
        void Rows(RuleSchedule read) {
            for (var position = 0; (position < read.Rows.Length); position++) {
                var row = read.Rows[position];
                var reach = ((position < read.Reaches.Length) ? read.Reaches[position] : RowReach.Any);
                var member = ((position < read.MemberIndices.Length) ? read.MemberIndices[position] : -1);

                // A family member the binding's own key selects: any move of the row, a cell or the row whole,
                // reaches the one binding whose key spells the member's index. Only a keyed sweep has such a
                // binding; any other rule reading it, or a row read some other way too, is reached whole.
                // A family sweep's swept rows are read for their members too, which the snapshot stands on; the
                // schedule's set names every member, so a move that changes a member's structure makes the sweep due
                // in full.
                var memberOnly = ((kind == Visit.FamilySweep) ? (reach & ~RowReach.Members) : reach);

                if ((memberOnly == RowReach.Member) && (member >= 0) && (kind is Visit.RowSweep or Visit.BodySweep or Visit.FamilySweep)) {
                    Index.Add(edges: index.MemberRow, key: row, reader: (rule, member));

                    continue;
                }
                // The cell under $each of the member $member selects: a move of cell k reaches member m's binding
                // keyed k, and a move of the row whole member m's bindings.
                if ((memberOnly == RowReach.MemberEach) && (member >= 0) && (kind == Visit.FamilySweep)) {
                    Index.Add(edges: index.MemberEachRow, key: row, reader: (rule, member));

                    continue;
                }
                // A cell under $member: a move of the cell keyed m reaches member m's bindings, and a move of the
                // row whole every binding.
                if ((kind == Visit.FamilySweep) && (memberOnly == RowReach.MemberKey)) {
                    Index.Add(edges: index.WholeRow, key: row, reader: whole);
                    Index.Add(edges: index.MemberKeyRow, key: row, reader: rule);

                    continue;
                }
                if ((reach & (RowReach.Member | RowReach.MemberKey | RowReach.MemberEach)) != RowReach.None) {
                    reach = RowReach.Any;
                }

                Index.Add(edges: index.WholeRow, key: row, reader: whole);
                // Only a keyed sweep has a binding a moved key can name; any other rule that reads under $each is
                // evaluated whole.
                // A row named for its key set alone is reached only by a move that names it whole.
                if (
                    ((reach & RowReach.Any) != RowReach.None) ||
                    (reach == RowReach.None) ||
                    (((reach & RowReach.Each) != RowReach.None) && (kind == Visit.Whole))
                ) {
                    Index.Add(edges: index.AnyRow, key: row, reader: whole);
                } else if ((reach & RowReach.Each) != RowReach.None) {
                    Index.Add(edges: index.EachRow, key: row, reader: rule);
                }
            }
            foreach (var cell in read.Cells) {
                Index.Add(edges: index.Cell, key: (cell.RowOrdinal, cell.Key.Ordinal), reader: whole);
            }
        }
    }

    /// <summary>Gets the compiled family.</summary>
    public CompiledRule[] Rules { get; }
    /// <summary>Gets the family's edge latch.</summary>
    public RuleLatch Latch { get; }
    /// <summary>Gets each rule's latch state, aligned with <see cref="Rules"/>.</summary>
    public RuleLatch.RuleState[] States { get; }

    /// <summary>Returns whether the list was built for this family, latch and host fact epoch.</summary>
    public bool Covers(CompiledRule[] rules, RuleLatch latch, int epoch) => (
        ReferenceEquals(objA: Rules, objB: rules) &&
        ReferenceEquals(objA: Latch, objB: latch) &&
        (m_epoch == epoch)
    );
    /// <summary>Takes the host's new fact epoch when every rule of the list derives, under it, the schedules the list
    /// was built from (a schedule derived again keeps itself where its derivation names what it named,
    /// <see cref="RuleSchedule.Build"/>), and starts the list over as a list built afresh over the family starts: every
    /// rule due in full, no wake, binding, snapshot or arena held, and no walk counted. Its index stands, since it is a
    /// function of the schedules alone. Changes nothing and answers <see langword="false"/> when the family, the latch
    /// or any schedule differs, for the caller to build a new list.</summary>
    /// <param name="rules">The family the caller evaluates.</param>
    /// <param name="latch">The family's latch.</param>
    /// <param name="epoch">The host's fact epoch.</param>
    /// <returns><see langword="true"/> when the list stands for the epoch.</returns>
    public bool TryRestart(CompiledRule[] rules, RuleLatch latch, int epoch) {
        if (!ReferenceEquals(objA: Rules, objB: rules) || !ReferenceEquals(objA: Latch, objB: latch) || !ReferenceEquals(objA: latch.States(rules: rules), objB: States)) {
            return false;
        }
        for (var rule = 0; (rule < Rules.Length); rule++) {
            var schedule = m_evaluator.ScheduleOf(rule: Rules[rule], state: States[rule]);

            if (
                !ReferenceEquals(objA: schedule, objB: m_followed[rule]) ||
                !ReferenceEquals(objA: SettledFiring(state: States[rule]), objB: m_followedFirings[rule]) ||
                (Classify(evaluator: m_evaluator, rule: Rules[rule], schedule: schedule) != m_kinds[rule])
            ) {
                return false;
            }
        }

        m_epoch = epoch;
        Array.Clear(array: m_due);
        Array.Clear(array: m_settledWalk);
        m_walk = 0L;
        m_visits = 0;
        Array.Clear(array: m_full);
        Array.Clear(array: m_fullCause);
        Array.Clear(array: m_fullRow);
        Array.Fill(array: m_wake, value: ulong.MaxValue);
        foreach (ref var wakes in m_bindingWakes.AsSpan()) {
            wakes.Clear();
        }
        Array.Clear(array: m_bindings);
        Array.Clear(array: m_live);
        Array.Clear(array: m_setMoved);
        foreach (var snapshot in m_snapshots) {
            snapshot?.Reset();
        }
        Array.Fill(array: m_sweptStructure, value: ulong.MaxValue);
        foreach (var snapshot in m_familySnapshots) {
            snapshot?.Reset();
        }
        Array.Clear(array: m_sweptGeneration);
        m_moves.Clear();
        m_arena = null;
        m_movesRead = -1L;
        m_latchEpoch = -1L;
        MarkAll();

        return true;
    }
    // The settled firing's schedule a rule's moves are followed by, or null for a rule whose firing is never taken as
    // settled or whose firing schedule is volatile.
    private static RuleSchedule? SettledFiring(RuleLatch.RuleState state) => ((state.FiringSchedule is { Volatile: false } settles) ? settles : null);
    /// <summary>Returns the first due rule at or after <paramref name="from"/>, or -1.</summary>
    public int NextDue(int from) => BitWords.NextMember(from: from, words: m_due);
    /// <summary>Takes a rule off the list for its visit and records the visit, counting the walks since its last one
    /// into its <see cref="RuleLatch.RuleSpent.Elided"/>.</summary>
    public void BeginVisit(int index) {
        BitWords.Remove(index: index, words: m_due);
        States[index].Spent.Elided += (m_walk - m_settledWalk[index]);
        m_settledWalk[index] = (m_walk + 1L);
        m_visits++;
    }
    /// <summary>Returns how a rule is visited when it is due.</summary>
    public Visit KindOf(int index) => m_kinds[index];
    /// <summary>Puts a visited rule back on the list for next tick when its verdict must be judged again: always for a
    /// rule no schedule names, when any binding's verdict asks for it, and for a keyed sweep while any binding (or
    /// the whole sweep) is still due or its set moved after the visit bound it.</summary>
    public void Settle(int index, bool rerun) {
        var again = m_kinds[index] switch {
            Visit.Always => true,
            Visit.BodySweep or Visit.RowSweep or Visit.FamilySweep => (m_full[index] || m_setMoved[index] || AnyBinding(index: index)),
            _ => rerun,
        };

        if (again) {
            SetDue(index: index);
        }
    }
    /// <summary>Records the earliest deadline a visit's verdicts must be judged again at. A visit that judged or kept
    /// every binding replaces the rule's wake; one that judged only some bindings keeps the earlier of the two, since
    /// the bindings it passed over keep theirs.</summary>
    public void RecordWake(int index, ulong wake, bool whole) {
        if (m_kinds[index] == Visit.Always) {
            return;
        }
        m_wake[index] = (whole ? wake : Math.Min(val1: m_wake[index], val2: wake));
    }
    /// <summary>Records the deadline one binding of a keyed sweep must be judged again at, as its judgement just
    /// answered: <see cref="ulong.MaxValue"/> for none.</summary>
    /// <param name="index">The rule.</param>
    /// <param name="binding">The binding, as the sweep's due bits name it: a body's index, or a snapshot position.</param>
    /// <param name="wake">The binding's deadline.</param>
    public void RecordBindingWake(int index, int binding, ulong wake) {
        if (m_kinds[index] is not (Visit.RowSweep or Visit.BodySweep or Visit.FamilySweep)) {
            return;
        }
        m_bindingWakes[index].Set(key: binding, wake: wake, storage: m_storage);
    }
    /// <summary>Marks what each deadline that has come due opens, so it is judged against the tick that may now open
    /// it: the bindings of a keyed sweep whose own deadline it is, while the positions they were recorded at still name
    /// them, and otherwise the whole rule.</summary>
    public void Wake(ulong tick) {
        for (var index = 0; (index < m_wake.Length); index++) {
            if (m_wake[index] > tick) {
                continue;
            }
            m_wake[index] = ulong.MaxValue;
            if (!m_bindingWakes[index].Initialized || !BindingsStand(index: index)) {
                m_bindingWakes[index].Clear();
                MarkFull(cause: RuleFullCause.Deadline, index: index);

                continue;
            }

            m_bindingWakes[index].WakeDue(tick: tick, list: this, ruleIndex: index, scratch: m_wakeScratch, earliest: out m_wake[index]);
        }
    }
    // Whether a keyed sweep's binding numbers still name the bindings they were recorded for: a body's index always
    // does, and a position does while the snapshot it was taken in stands.
    private bool BindingsStand(int index) => (m_kinds[index] switch {
        Visit.BodySweep => true,
        Visit.RowSweep => SnapshotStands(index: index, structure: m_host.Arena.RowStructureVersion(rowOrdinal: Rules[index].ForEachOrdinal)),
        Visit.FamilySweep => FamilySnapshotStands(index: index),
        _ => false,
    });
    /// <summary>Closes one walk of the list and answers how many rules it did not visit. A rule's own
    /// <see cref="RuleLatch.RuleSpent.Elided"/> takes the walks it was left out of when it is next visited or when
    /// <see cref="SettleElided"/> runs, so closing a walk costs nothing per rule.</summary>
    /// <returns>How many rules the walk did not visit.</returns>
    public long CountElided() {
        var elided = (Rules.Length - m_visits);

        m_visits = 0;
        m_walk++;

        return elided;
    }
    /// <summary>Brings every rule's <see cref="RuleLatch.RuleSpent.Elided"/> up to the walks closed so far: what a
    /// read of the spent counts calls first.</summary>
    public void SettleElided() {
        for (var index = 0; (index < Rules.Length); index++) {
            var owed = (m_walk - m_settledWalk[index]);

            if (owed > 0L) {
                States[index].Spent.Elided += owed;
                m_settledWalk[index] = m_walk;
            }
        }
    }
    /// <summary>Marks every rule due in full.</summary>
    public void MarkAll() {
        for (var index = 0; (index < Rules.Length); index++) {
            MarkFull(cause: RuleFullCause.All, index: index);
        }
    }
    /// <summary>Marks every rule compiled under a name due in full.</summary>
    public void MarkNamed(string name) {
        for (var index = 0; (index < Rules.Length); index++) {
            if (string.Equals(a: Rules[index].Name, b: name, comparisonType: StringComparison.Ordinal)) {
                MarkFull(cause: RuleFullCause.Named, index: index);
            }
        }
    }
    /// <summary>Pushes every move the arena and the host recorded since the last drain onto the list: the readers of
    /// each moved cell (only the binding a moved key names, for a keyed sweep that reads the cell under
    /// <c>$each</c>), and the readers of each moved host fact (only the moved body's binding, for a keyed sweep
    /// reading it for <c>$each</c>). A replaced arena, a latch whose scheduler caches were forgotten, or a feed that
    /// reports every dependency moved marks every rule due in full.</summary>
    public void Drain() {
        var arena = m_host.Arena;

        if (!ReferenceEquals(objA: arena, objB: m_arena)) {
            // A replaced store restarts its versions, so a cache captured against the old one proves nothing.
            if (m_arena is not null) {
                Latch.InvalidateScheduler();
            }
            m_arena = arena;
            m_movesRead = -1L;
            // Every row a schedule names is one the list follows; the read below takes every row as moved.
            WatchRows(arena: arena, keys: m_wholeRowReaders.Keys);
            WatchRows(arena: arena, keys: m_memberRowReaders.Keys);
            WatchRows(arena: arena, keys: m_memberEachRowReaders.Keys);
            WatchRows(arena: arena, keys: m_memberKeyRowReaders.Keys);
            // Another arena counts its structure versions from its own start, so no snapshot stands against it.
            Array.Fill(array: m_sweptStructure, value: ulong.MaxValue);
            foreach (var snapshot in m_snapshots) {
                snapshot?.Structure = ulong.MaxValue;
            }
            Array.Clear(array: m_sweptGeneration);
            MarkAll();
        }
        if (Latch.SchedulerEpoch != m_latchEpoch) {
            m_latchEpoch = Latch.SchedulerEpoch;
            MarkAll();
        }

        m_moves.Clear();
        if (!arena.TryReadCellMoves(into: m_moves, place: ref m_movesRead)) {
            MarkAll();
        } else {
            foreach (var move in m_moves) {
                var members = m_memberRowReaders.Get(key: move.Row);

                if (!members.IsEmpty) {
                    foreach (var (reader, member) in members) {
                        MarkMember(index: reader, member: member);
                    }
                }

                var cells = m_memberEachRowReaders.Get(key: move.Row);

                if (!cells.IsEmpty) {
                    foreach (var (reader, member) in cells) {
                        if (move.NamesCell) {
                            MarkMemberKey(index: reader, key: move.Key, member: member);
                        } else {
                            MarkMember(index: reader, member: member);
                        }
                    }
                }
                // A membership or order move names a member for readers that follow numbers by key; a sweep takes
                // every such move as a move of its set, since a member joining or leaving adds or drops one of its
                // bindings, and a reader of the row's cells takes it whole.
                if (!move.NamesCell) {
                    MarkReaders(index: in m_wholeRowReaders, key: move.Row, row: move.Row);

                    continue;
                }

                var keyReaders = m_memberKeyRowReaders.Get(key: move.Row);

                if (!keyReaders.IsEmpty) {
                    var member = (m_host.Arena.Keys.TryKeyInteger(integer: out var spelled, key: move.Key) ? spelled : -1L);

                    foreach (var reader in keyReaders) {
                        if ((member >= 0L) && (member <= int.MaxValue)) {
                            MarkMember(index: reader, member: (int)member);
                        }
                    }
                }
                MarkReaders(index: in m_anyRowReaders, key: move.Row, row: move.Row);
                MarkReaders(index: in m_cellReaders, key: (move.Row, move.Key.Ordinal), row: move.Row);

                var readers = m_eachRowReaders.Get(key: move.Row);

                if (!readers.IsEmpty) {
                    foreach (var reader in readers) {
                        MarkKey(index: reader, key: move.Key);
                    }
                }
            }
        }

        m_evaluator.DrainFactMoves();
    }

    private static void WatchRows(StateArena arena, Dictionary<int, (int Start, int Length)>.KeyCollection? keys) {
        if (keys is null) {
            return;
        }
        foreach (var row in keys) {
            arena.WatchCellMoves(rowOrdinal: row);
        }
    }

    internal void ApplyFactMoves(bool all, List<FactRead> moves) {
        if (all) {
            MarkAll();

            return;
        }
        foreach (var moved in moves) {
            // A reader of the source as a whole takes every move of it, whichever scope the move names.
            MarkReaders(cause: RuleFullCause.Whole, index: in m_wholeFactReaders, key: moved.Source);
            if (moved.Body >= 0) {
                MarkReaders(cause: RuleFullCause.Fact, index: in m_scopedFactReaders, key: (moved.Source, moved.Body));
            }
            if (moved.Body == FactRead.Whole) {
                MarkReaders(cause: RuleFullCause.Fact, index: in m_scopedFactReadersBySource, key: moved.Source);
            }

            var each = m_eachFactReaders.Get(key: moved.Source);

            if (!each.IsEmpty) {
                // A source that names its moves by key reaches the keyed sweep's binding under that key; any other
                // rule reading it for $each is judged whole.
                if ((moved.Body >= 0) && m_host.TryFactKey(body: moved.Body, key: out var movedKey, source: moved.Source)) {
                    foreach (var reader in each) {
                        if (m_kinds[reader] is Visit.RowSweep or Visit.FamilySweep) {
                            if (movedKey.IsValid) {
                                MarkKey(index: reader, key: movedKey);
                            }
                        } else {
                            MarkFull(cause: RuleFullCause.Fact, index: reader);
                        }
                    }
                } else {
                    foreach (var reader in each) {
                        if (Binds(index: reader, body: moved.Body)) {
                            MarkBody(index: reader, body: moved.Body);
                        }
                    }
                }
            }
        }
    }
    /// <summary>Returns whether a keyed sweep is due in full, and clears that with every binding's own mark.</summary>
    /// <param name="index">The rule.</param>
    /// <param name="force">Whether the sweep runs in full whatever was marked: its binding marks name nothing, since
    /// the positions they were made against no longer stand.</param>
    public bool TakeFull(int index, bool force = false) {
        var full = (m_full[index] | force);

        if (full) {
            var spent = States[index].Spent;

            spent.FullVisits++;
            spent.LastFull = (m_full[index] ? m_fullCause[index] : RuleFullCause.Forced);
            spent.LastFullRow = (m_full[index] ? m_fullRow[index] : -1);
        }
        m_full[index] = false;
        if (full && (m_bindings[index] is { } bindings)) {
            Array.Clear(array: bindings);
        }
        if (full) {
            // A full visit judges every binding, and each records its deadline afresh.
            m_bindingWakes[index].Clear();
        }

        return full;
    }
    /// <summary>Returns whether a keyed sweep became due in full while it runs.</summary>
    public bool IsFull(int index) => m_full[index];
    /// <summary>Returns whether one body of a body sweep is due.</summary>
    public bool IsBodyDue(int index, int body) => (
        (m_bindings[index] is { } bodies) &&
        BitWords.Contains(index: body, words: bodies)
    );
    /// <summary>Takes one binding of a keyed sweep off the list for its evaluation: a body's index, or a row sweep's
    /// snapshot position.</summary>
    public void ClearBinding(int index, int binding) {
        if ((m_bindings[index] is { } bindings) && ((binding >> 6) < bindings.Length)) {
            BitWords.Remove(index: binding, words: bindings);
        }
    }
    /// <summary>Keeps one binding of a keyed sweep due for next tick: its verdict must be judged again.</summary>
    public void MarkBindingNext(int index, int binding) => SetBinding(binding: binding, index: index);
    /// <summary>Returns the first due snapshot position of a row sweep at or after <paramref name="from"/>, or -1.</summary>
    public int NextBindingDue(int index, int from) => ((m_bindings[index] is { } bindings) ? BitWords.NextMember(from: from, words: bindings) : -1);
    /// <summary>Returns a row sweep's snapshot of the swept row's keys.</summary>
    public RowSnapshot SnapshotOf(int index) => m_snapshots[index]!;
    /// <summary>Returns a family sweep's snapshot of the swept members' bindings.</summary>
    public FamilySnapshot FamilySnapshotOf(int index) => m_familySnapshots[index]!;
    /// <summary>Returns whether a family sweep's due positions still name the bindings they were marked for: the rule
    /// last swept in full over the snapshot as it stands, and every member still has the structure it was taken at.</summary>
    public bool FamilySnapshotStands(int index) => (
        (m_familySnapshots[index] is { } snapshot) &&
        (m_sweptGeneration[index] == snapshot.Generation) &&
        (Rules[index].ForEachFamily is { } family) &&
        snapshot.Stands(arena: m_host.Arena, family: family)
    );
    /// <summary>Records the snapshot generation a family sweep's full visit ran over.</summary>
    public void NoteFamilySwept(int index) => m_sweptGeneration[index] = m_familySnapshots[index]!.Generation;
    /// <summary>Returns whether a row sweep's due positions still name the bindings they were marked for: the rule
    /// last swept the row in full at the structure the snapshot was taken at, and the row still has it.</summary>
    public bool SnapshotStands(int index, ulong structure) => ((m_sweptStructure[index] == structure) && (m_snapshots[index]!.Structure == structure));
    /// <summary>Records the structure of the swept row a row sweep's full visit ran over.</summary>
    public void NoteSwept(int index, ulong structure) => m_sweptStructure[index] = structure;
    /// <summary>Records the bodies a body sweep's visit binds, and marks due each body that joined or left the set
    /// since the sweep's last visit bound it: a body that joined is judged by this visit, as an in-place sweep judges
    /// it on the first tick it binds it, and one that left has its binding closed by this visit
    /// (<see cref="ForgetUnswept"/>), as that sweep's end closes it. The comparison is the visit's own, of the bodies
    /// it binds now with the bodies it bound then, so which bodies moved never rests on what a feed reported: a move
    /// of the set (<see cref="RuleSchedule.Set"/>) has only to bring the visit about.</summary>
    /// <param name="index">The rule.</param>
    /// <param name="live">The bodies the visit binds, in ascending index order.</param>
    /// <param name="full">Whether the visit judges every body it binds and its end closes every other binding, so no
    /// body is marked.</param>
    public void SnapshotLive(int index, List<int> live, bool full) {
        var words = ((((live.Count == 0) ? 0 : live[^1]) + 64) >> 6);

        if (m_liveScratch.Length < words) {
            m_liveScratch = new ulong[words];
        }

        var now = m_liveScratch.AsSpan(start: 0, length: words);

        now.Clear();
        foreach (var body in live) {
            BitWords.Add(index: body, words: now);
        }

        var bound = m_live[index];

        if (!full && (bound is not null)) {
            for (var word = 0; (word < Math.Max(val1: words, val2: bound.Length)); word++) {
                var moved = (((word < words) ? now[word] : 0UL) ^ ((word < bound.Length) ? bound[word] : 0UL));

                // The visit under way judges or closes each of them, so the rule's own place on the list is left to
                // its end (Settle).
                while (moved != 0UL) {
                    AddBinding(binding: ((word << 6) + System.Numerics.BitOperations.TrailingZeroCount(value: moved)), index: index);
                    moved &= (moved - 1UL);
                }
            }
        }
        if ((bound is null) || (bound.Length < words)) {
            m_live[index] = bound = new ulong[words];
        } else {
            Array.Clear(array: bound);
        }
        now.CopyTo(destination: bound);
        // The visit binds the set as it stands, so it has taken every move of the set so far.
        m_setMoved[index] = false;
    }
    /// <summary>Closes a body sweep's visit over the bodies still due that the visit did not judge because it does not
    /// bind them: each one's binding is forgotten as a full sweep's end forgets a key it no longer holds (already done
    /// by that end after a full sweep), and its mark is cleared. A body that joins after the visit bound its set is
    /// found by the next visit (<see cref="SnapshotLive"/>).</summary>
    public void ForgetUnswept(int index, ArenaJournal journal, CellKeyTable keys, RuleLatch latch, RuleLatch.RuleState state, bool swept) {
        if ((m_bindings[index] is not { } bodies) || !AnyBinding(index: index)) {
            return;
        }

        var live = m_live[index];

        for (var word = 0; (word < bodies.Length); word++) {
            var bits = bodies[word] & ~(((live is not null) && (word < live.Length)) ? live[word] : 0UL);

            bodies[word] &= ~bits;
            while (bits != 0UL) {
                var body = ((word << 6) + System.Numerics.BitOperations.TrailingZeroCount(value: bits));

                bits &= (bits - 1UL);
                if (!swept && keys.TryResolveIndex(index: body, key: out var key)) {
                    latch.Forget(binding: m_evaluator.SweepLatchKey(key: key, rule: Rules[index]), journal: journal, state: state);
                }
            }
        }
    }

    private static Visit Classify(RuleEvaluator evaluator, CompiledRule rule, RuleSchedule schedule) {
        // A sweep bounded by maxFirings is visited by change too: the bindings its cap leaves stay due
        // (RuleEvaluator's Defer), so it judges the bindings left and those something moved.
        if (
            schedule.Volatile ||
            !schedule.Set.Versioned ||
            (rule.Zones is { References.Count: > 0, PerBinding: false })
        ) {
            return Visit.Always;
        }
        // A rule its host evaluates binds what the host chooses, so no key or body of it is the list's to name.
        if (evaluator.Owns(rule: rule)) {
            return Visit.Whole;
        }

        return SweepKind(rule: rule);
    }
    /// <summary>Returns how a rule the list visits by change, and its host does not evaluate itself, is visited: per
    /// body, per family member and key, per key of one row, or whole. The work sheet reads the same answer for what a
    /// change or a deadline reaches (<see cref="RuleResponse.Of"/>).</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <returns>The visit.</returns>
    internal static Visit SweepKind(CompiledRule rule) {
        if (rule.ForEachBodies || (rule.Iteration is { BindsBodies: true })) {
            return Visit.BodySweep;
        }
        if (rule.ForEachFamily is not null) {
            return Visit.FamilySweep;
        }

        return (((rule.ForEachOrdinal >= 0) && (rule.Iteration is null)) ? Visit.RowSweep : Visit.Whole);
    }
    private readonly struct FrozenEdges<TKey, TReader>(
        OwnedBuffer<TReader>? values,
        Dictionary<TKey, (int Start, int Length)>? ranges
    ) where TKey : notnull where TReader : unmanaged {
        public Dictionary<TKey, (int Start, int Length)>.KeyCollection? Keys => ranges?.Keys;

        public ReadOnlySpan<TReader> Get(TKey key) =>
            (((ranges is not null) && (values is not null) && ranges.TryGetValue(key: key, value: out var range))
                ? values.AsSpan(start: range.Start, length: range.Length)
                : []);
    }

    private static FrozenEdges<TKey, TReader> Freeze<TKey, TReader>(
        NativeStorage storage,
        OwnedBuffer<(TKey Key, TReader Reader)> edges,
        ref HashSet<TReader>? seen
    )
        where TKey : unmanaged, IComparable<TKey>, IEquatable<TKey>
        where TReader : unmanaged, IEquatable<TReader> {
        var count = edges.Length;

        if (count == 0) {
            return default;
        }
        if (count == 1) {
            var entry = edges[0];
            var single = storage.Buffer<TReader>(length: 1, capacity: 1);

            single[0] = entry.Reader;
            return new FrozenEdges<TKey, TReader>(
                ranges: new Dictionary<TKey, (int Start, int Length)>(capacity: 1) {
                    [entry.Key] = (0, 1),
                },
                values: single
            );
        }

        var span = edges.GetSpan();

        span.Sort(comparison: static (left, right) => left.Key.CompareTo(other: right.Key));

        var distinctKeys = 1;

        for (var position = 1; (position < count); position++) {
            if (!span[(position - 1)].Key.Equals(other: span[position].Key)) {
                distinctKeys++;
            }
        }

        var ranges = new Dictionary<TKey, (int Start, int Length)>(capacity: distinctKeys);
        var values = storage.Buffer<TReader>(length: 0, capacity: count);
        var start = 0;

        while (start < count) {
            var key = span[start].Key;
            var end = (start + 1);

            while ((end < count) && span[end].Key.Equals(other: key)) {
                end++;
            }

            var run = (end - start);
            var offset = values.Length;

            if (run == 1) {
                values.Add(item: span[start].Reader);
                ranges[key] = (offset, 1);
            } else if (run == 2) {
                var first = span[start].Reader;
                var second = span[(start + 1)].Reader;

                values.Add(item: first);
                if (first.Equals(other: second)) {
                    ranges[key] = (offset, 1);
                } else {
                    values.Add(item: second);
                    ranges[key] = (offset, 2);
                }
            } else {
                (seen ??= []).Clear();
                var added = 0;

                for (var position = start; (position < end); position++) {
                    var reader = span[position].Reader;

                    if (seen.Add(item: reader)) {
                        values.Add(item: reader);
                        added++;
                    }
                }
                ranges[key] = (offset, added);
            }
            start = end;
        }

        return new FrozenEdges<TKey, TReader>(ranges: ranges, values: values);
    }
    private void MarkReaders<TKey>(in FrozenEdges<TKey, Reader> index, TKey key, int row = -1, RuleFullCause cause = RuleFullCause.Row) where TKey : notnull {
        var readers = index.Get(key: key);

        if (!readers.IsEmpty) {
            foreach (var reader in readers) {
                if (reader.Set) {
                    MarkSet(cause: cause, index: reader.Rule, row: row);
                } else {
                    MarkFull(cause: cause, index: reader.Rule, row: row);
                }
            }
        }
    }
    // A move of something that decides a sweep's bindings. A body sweep's next visit finds who joined or left by
    // comparing the bodies it binds with those its last visit bound (SnapshotLive), so the move has only to bring that
    // visit about. Any other rule is due in full: a positional sweep numbers its bindings by a snapshot the move
    // ended, and a rule its host evaluates binds what the host chooses.
    private void MarkSet(int index, RuleFullCause cause, int row) {
        if (m_kinds[index] != Visit.BodySweep) {
            MarkFull(cause: cause, index: index, row: row);

            return;
        }
        m_setMoved[index] = true;
        SetDue(index: index);
    }
    private void SetDue(int index) => BitWords.Add(index: index, words: m_due);
    private void MarkFull(int index, RuleFullCause cause = RuleFullCause.Whole, int row = -1) {
        SetDue(index: index);
        if (!m_full[index]) {
            m_fullCause[index] = cause;
            m_fullRow[index] = row;
        }
        m_full[index] = true;
    }
    // A move of the cell one key names in a row the rule reads under $each: the binding that key is. A row sweep's
    // binding is the key's position in the swept row's snapshot, a key the row does not hold being no binding of it;
    // a family sweep's is that key's position in every member that holds it; a body sweep's is the body index the key
    // spells. A snapshot that no longer stands names no binding, so the rule
    // is due in full, as it is when it is no keyed sweep.
    private void MarkKey(int index, CellKey key) {
        switch (m_kinds[index]) {
            case Visit.FamilySweep when m_full[index]:
                return;
            case Visit.FamilySweep when FamilySnapshotStands(index: index):
                foreach (var held in m_familySnapshots[index]!.PositionsOf(key: key)) {
                    SetBinding(binding: held, index: index);
                }
                return;
            case Visit.RowSweep when m_full[index]:
                return;
            case Visit.RowSweep when SnapshotStands(index: index, structure: m_host.Arena.RowStructureVersion(rowOrdinal: Rules[index].ForEachOrdinal)):
                if (m_snapshots[index]!.TryPositionOf(key: key, position: out var position)) {
                    SetBinding(binding: position, index: index);
                }

                return;
            case Visit.BodySweep:
                if (m_host.Arena.Keys.TryCandidateIndex(index: out var body, key: key) && Binds(index: index, body: body)) {
                    SetBinding(binding: body, index: index);
                }

                return;
            default:
                MarkFull(cause: RuleFullCause.Key, index: index);

                return;
        }
    }
    // Whether a move read for one body, under $each, can reach a binding of a body sweep: the body was in the set the
    // sweep's last visit bound (SnapshotLive), so its binding stands. A body outside that set has no binding to judge
    // until the set itself moves, and every move of the set reaches the sweep through the set's own declaration
    // (MarkSet), never through this read. A sweep never visited yet is due in full, so nothing is filtered for it.
    private bool Binds(int index, int body) => (
        (m_kinds[index] != Visit.BodySweep) ||
        (body < 0) ||
        (m_live[index] is not { } live) ||
        BitWords.Contains(index: body, words: live)
    );
    // A move of a fact read for the body bound to $each: that body's binding of a keyed sweep, or the whole rule
    // otherwise. A move reported for the source as a whole marks the rule in full. A row sweep's binding for a body is
    // the key that spells the body's index, which is what the host binds $each to for the read.
    private void MarkBody(int index, int body) {
        if (body < 0) {
            MarkFull(index: index);

            return;
        }
        switch (m_kinds[index]) {
            case Visit.BodySweep:
                SetBinding(binding: body, index: index);

                return;
            case Visit.RowSweep or Visit.FamilySweep:
                if (m_host.Arena.Keys.TryResolveIndex(index: body, key: out var key)) {
                    MarkKey(index: index, key: key);
                }

                return;
            default:
                MarkFull(index: index);

                return;
        }
    }
    // A move one family member's bindings read whole (a family selection under $member, or the cell under it): every
    // binding of member m. A snapshot that no longer stands names no binding, so the rule is due in full.
    private void MarkMember(int index, int member) {
        if (m_kinds[index] != Visit.FamilySweep) {
            MarkBody(body: member, index: index);

            return;
        }
        if (m_full[index]) {
            return;
        }
        if (!FamilySnapshotStands(index: index)) {
            MarkFull(cause: RuleFullCause.Snapshot, index: index);

            return;
        }

        var (start, end) = m_familySnapshots[index]!.RangeOf(member: member);

        for (var position = start; (position < end); position++) {
            SetBinding(binding: position, index: index);
        }
    }
    // A move of the cell under one key of member m's row: member m's binding keyed by it. A snapshot that no longer
    // stands names no binding, so the rule is due in full.
    private void MarkMemberKey(int index, int member, CellKey key) {
        if (m_full[index]) {
            return;
        }
        if (!FamilySnapshotStands(index: index)) {
            MarkFull(cause: RuleFullCause.Snapshot, index: index);

            return;
        }
        if (m_familySnapshots[index]!.TryPositionOf(key: key, member: member, position: out var position)) {
            SetBinding(binding: position, index: index);
        }
    }
    private void SetBinding(int index, int binding) {
        AddBinding(binding: binding, index: index);
        SetDue(index: index);
    }
    // Marks one binding of a keyed sweep whose visit is under way or already due: the rule's own place on the list is
    // the caller's.
    private void AddBinding(int index, int binding) {
        var bindings = m_bindings[index];
        var words = ((binding >> 6) + 1);

        if ((bindings is null) || (bindings.Length < words)) {
            var grown = new ulong[Math.Max(val1: words, val2: ((bindings?.Length ?? 0) * 2))];

            bindings?.CopyTo(array: grown, index: 0);
            m_bindings[index] = bindings = grown;
        }
        BitWords.Add(index: binding, words: bindings);
    }
    private bool AnyBinding(int index) {
        if (m_bindings[index] is not { } bindings) {
            return false;
        }
        foreach (var word in bindings) {
            if (word != 0UL) {
                return true;
            }
        }

        return false;
    }
}
