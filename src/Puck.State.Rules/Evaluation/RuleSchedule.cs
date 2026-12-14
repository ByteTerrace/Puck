using System.Runtime.InteropServices;
using System.Text;

namespace Puck.State.Rules;

/// <summary>Why a schedule cannot prove an evaluation's reads unchanged from versions alone.</summary>
[Flags]
public enum RuleVolatility : byte {
    /// <summary>Every read is named and versioned.</summary>
    None = 0,

    /// <summary>The reads include the tick pair, which moves every tick with no state write.</summary>
    ReadsTick = 1,

    /// <summary>The reads include the search ply, which a search host moves with no state write.</summary>
    ReadsSearchPly = 2,

    /// <summary>The reads include a host fact the host advertises no version for.</summary>
    HostFacet = 4,

    /// <summary>The reads include a row the host's own storage serves instead of the arena.</summary>
    HostOwnedRow = 8,

    /// <summary>The reads include a row the layout does not carry.</summary>
    UnknownRow = 32,
}
/// <summary>How one judgement reaches the cells of a row it reads: which of the row's cells moving can change what
/// the judgement reads.</summary>
[Flags]
public enum RowReach : byte {
    /// <summary>The row is named for its versions alone.</summary>
    None = 0,

    /// <summary>The cell under the key bound to <c>$each</c>: a move of one cell reaches the one binding it names.</summary>
    Each = 1,

    /// <summary>Literal cells, listed in <see cref="RuleSchedule.Cells"/>: a move of another cell reaches nothing.</summary>
    Cells = 2,

    /// <summary>A cell no compile-time key names (a key read from another cell, a fold, a host fact's row): a move of
    /// any cell reaches every binding.</summary>
    Any = 4,

    /// <summary>The row's key set, which a sweep binds: only a change to its members or their order reaches the
    /// judgement, and no cell's value does.</summary>
    Members = 8,

    /// <summary>Every cell of a family member the binding's own <c>$each</c> key selects
    /// (<see cref="RuleSchedule.MemberIndices"/>): a move of any cell of the row, or of the row whole, reaches the one
    /// binding whose key spells the member's family index.</summary>
    Member = 16,

    /// <summary>The cell under the key a sweep over a row family binds to <c>$member</c>: a move of the cell keyed
    /// <c>m</c> reaches the bindings of member <c>m</c>.</summary>
    MemberKey = 32,

    /// <summary>The cell under the binding's <c>$each</c> key of the family member its own <c>$member</c> selects
    /// (<see cref="RuleSchedule.MemberIndices"/>): a move of cell <c>k</c> reaches the one binding of that member keyed
    /// <c>k</c>, and a move of the row whole that member's bindings.</summary>
    MemberEach = 64,
}
/// <summary>A rule's or a binding's memoized read schedule, the one declaration of what can change what the rule
/// does: every dependency one judgement can have (the arena rows its locals, live-row selection and gate read, each
/// with how the judgement reaches its cells, and the host facts they read, each for the scope it is read for) and, for
/// a sweep, what decides the bindings it holds (<see cref="Set"/>). A schedule names a dependency or is volatile: an
/// elided or reused evaluation is admitted only when the schedule is not volatile and every dependency's version is
/// the one captured with the verdict (<see cref="RuleEvaluator"/>'s one door), and a due list wakes a rule or a
/// binding from nothing but what a schedule declares (<see cref="RuleDueList"/>). Built once per compiled rule,
/// evaluator and host fact epoch, and cached in the rule's latch state; never hashed.</summary>
/// <param name="Rows">The distinct catalog row ordinals a judgement reads, ascending.</param>
/// <param name="Facts">The distinct host facts a judgement reads, in walk order: each for a scope the host names, for
/// the body bound to <c>$each</c> (<see cref="FactRead.EachBody"/>), which a move of one body reaches one binding
/// through, or for its source as a whole (<see cref="FactRead.Whole"/>), which any move of the source reaches every
/// binding through.</param>
/// <param name="Volatility">Why versions alone cannot prove the reads unchanged; <see cref="RuleVolatility.None"/>
/// when they can.</param>
/// <param name="UnprovenRows">The rows that made the schedule volatile — a host-owned row no version covers, or an
/// ordinal the layout does not carry — ascending, for the read-back.</param>
/// <param name="UnversionedFacts">The host facts no version names, in walk order, which the read-back spells by kind
/// (<see cref="Describe"/>), each kind once.</param>
/// <param name="Set">What decides the bindings a sweep holds (<see cref="SweepSet"/>): the keyed row a sweep iterates
/// or every member row of the family it iterates, for their members; the roster a body sweep iterates; whatever a host
/// iteration or a host-evaluated rule kind declares. A due list visits the sweep when one of them moves, since an
/// in-place sweep would judge a binding that joined and close the latch entry of one that left; a set no version names
/// (<see cref="SweepSet.Versioned"/> false) is swept every tick, its bindings' own skip unaffected.
/// <see cref="SweepSet.None"/> for a rule evaluated once and for a schedule of one judgement alone.</param>
/// <param name="Deadline">The gate's deadline conjunct, whose tick read is the wake a closed verdict carries rather
/// than a read that makes the schedule volatile, or <see langword="null"/>.</param>
public sealed record RuleSchedule(int[] Rows, FactRead[] Facts, RuleVolatility Volatility, int[] UnprovenRows, ICompiledFact[] UnversionedFacts, SweepSet Set, RuleDeadline? Deadline = null) {
    /// <summary>Gets how the judgement reaches each row of <see cref="Rows"/>, aligned with it: what a due list reads
    /// to wake one binding, rather than every one, when one cell moves.</summary>
    public RowReach[] Reaches { get; init; } = [];
    /// <summary>Gets the literal cells the judgement reads, each a row of <see cref="Rows"/> and a key.</summary>
    public CellAccess[] Cells { get; init; } = [];
    /// <summary>Gets, aligned with <see cref="Rows"/>, the family index of each row the judgement reaches as
    /// <see cref="RowReach.Member"/> alone, and <c>-1</c> for every other row.</summary>
    public int[] MemberIndices {
        get;
        init {
            field = value;
            var first = value.AsSpan().IndexOfAnyInRange(0, int.MaxValue);
            m_firstMember = ((first < 0) ? int.MaxValue : first);
        }
    } = [];
    private readonly int m_firstMember = int.MaxValue;
    /// <summary>Gets the rows of <see cref="Rows"/> whose live read moves with the clocks (an advance or a cycle,
    /// <see cref="ArenaLayout.VariesWithTime"/>), ascending. Their versions prove a read unchanged only until the
    /// earliest tick one of them next moves by itself (<see cref="StateArena.NextLiveChange"/>), which a captured
    /// verdict carries as its wake.</summary>
    public int[] ClockRows { get; init; } = [];
    /// <summary>Gets a value indicating whether versions alone cannot prove the reads unchanged.</summary>
    public bool Volatile => (Volatility != RuleVolatility.None);
    /// <summary>Gets how many versions one capture of the whole schedule holds: one per row, then one per fact. A binding's
    /// own capture holds one per row of <see cref="RowsFor"/>, then one per fact.</summary>
    public int Dependencies => (Rows.Length + Facts.Length);
    /// <summary>Gets a value indicating whether some row of <see cref="Rows"/> is read only by the bindings whose own key
    /// selects one family member (<see cref="MemberIndices"/>), so a binding depends on fewer rows than the rule.</summary>
    public bool HasMemberRows => (m_firstMember < Rows.Length);

    /// <summary>Returns the rows of <see cref="Rows"/> one binding's judgement depends on, ascending: every row but those
    /// only another member's bindings read. A row <see cref="MemberIndices"/> tags with family index <c>m</c> is reached
    /// only through the member the binding's own key selects (<see cref="RuleReads.BoundOwnIndex"/>), so a binding whose
    /// own index is not <c>m</c> never reads it, and the version door that stands for the binding's verdict names only
    /// the rows it can read. This is the per-binding twin of the due list's member marks (<see cref="RowReach.Member"/>,
    /// <see cref="RowReach.MemberEach"/>), which wake only that member's bindings when such a row moves.</summary>
    /// <param name="own">The family index the binding's own key selects, or <see langword="null"/> when it spells none,
    /// which answers every row.</param>
    /// <returns>The rows; <see cref="Rows"/> itself when no row is tagged or <paramref name="own"/> is
    /// <see langword="null"/>. Each array is built once per schedule and member and kept.</returns>
    public int[] RowsFor(long? own) {
        if ((own is not { } index) || (MemberIndices.Length == 0)) {
            return Rows;
        }

        var projection = Projection();

        if (projection.ByMember.Length == 0) {
            return Rows;
        }

        return (((ulong)index < (ulong)projection.ByMember.Length) ? projection.ByMember[index] : projection.Shared);
    }

    // The per-member projections of Rows, derived from Rows and MemberIndices once and published whole, so a reader on
    // any thread sees either none or a complete one. It names the arrays it was derived from, so a copy made with other
    // rows derives its own.
    private sealed record MemberProjection(int[] Rows, int[] Indices, int[][] ByMember, int[] Shared);

    private MemberProjection? m_projection;

    private MemberProjection Projection() {
        if ((System.Threading.Volatile.Read(location: ref m_projection) is { } held) && ReferenceEquals(objA: held.Rows, objB: Rows) && ReferenceEquals(objA: held.Indices, objB: MemberIndices)) {
            return held;
        }

        var highest = -1;
        var taggedEnd = Math.Min(val1: Rows.Length, val2: MemberIndices.Length);
        var sharedCount = 0;

        for (var position = 0; (position < taggedEnd); position++) {
            var tag = MemberIndices[position];

            if (tag < 0) {
                sharedCount++;
            } else if (tag > highest) {
                highest = tag;
            }
        }
        sharedCount += (Rows.Length - taggedEnd);

        MemberProjection projection;

        if (highest < 0) {
            projection = new MemberProjection(ByMember: [], Indices: MemberIndices, Rows: Rows, Shared: Rows);
        } else {
            var counts = ((highest < 256) ? stackalloc int[(highest + 1)] : ((Span<int>)new int[(highest + 1)]));

            for (var position = 0; (position < taggedEnd); position++) {
                var tag = MemberIndices[position];

                if (tag >= 0) {
                    counts[tag]++;
                }
            }

            var shared = ((sharedCount == 0) ? [] : new int[sharedCount]);
            var sharedWrite = 0;

            for (var position = 0; (position < Rows.Length); position++) {
                if ((position >= taggedEnd) || (MemberIndices[position] < 0)) {
                    shared[sharedWrite++] = Rows[position];
                }
            }

            var byMember = new int[(highest + 1)][];

            for (var member = 0; (member <= highest); member++) {
                var extra = counts[member];

                if (extra == 0) {
                    byMember[member] = shared;
                    continue;
                }

                var kept = new int[(sharedCount + extra)];
                var write = 0;

                for (var position = 0; (position < Rows.Length); position++) {
                    var tag = ((position < taggedEnd) ? MemberIndices[position] : -1);

                    if ((tag < 0) || (tag == member)) {
                        kept[write++] = Rows[position];
                    }
                }
                byMember[member] = kept;
            }
            projection = new MemberProjection(ByMember: byMember, Indices: MemberIndices, Rows: Rows, Shared: shared);
        }

        System.Threading.Volatile.Write(location: ref m_projection, value: projection);

        return projection;
    }
    /// <summary>Gets a value indicating whether any host fact is read for the body bound to <c>$each</c>.</summary>
    public bool ReadsEachBody => Array.Exists(array: Facts, match: static fact => (fact.Body == FactRead.EachBody));

    /// <summary>Builds a schedule from what one judgement observes.</summary>
    /// <param name="reads">The rows the judgement reads.</param>
    /// <param name="needs">The judgement's needs: whether it reads the tick or the search ply.</param>
    /// <param name="facts">The facet-bearing facts the judgement reads, each asked of the host
    /// (<see cref="IStateReader.TryScheduleFact"/>).</param>
    /// <param name="reader">The host, which names the facts' dependencies and whose layout the trait test reads.</param>
    /// <param name="set">What decides the bindings the rule's sweep holds, or <see langword="null"/> for a schedule of
    /// one judgement, which holds one binding (<see cref="SweepSet.None"/>).</param>
    /// <param name="deadline">The gate's deadline conjunct, whose tick side <paramref name="reads"/> and
    /// <paramref name="needs"/> leave out, or <see langword="null"/>.</param>
    /// <param name="held">The schedule derived before from the same judgement, or <see langword="null"/>: a schedule
    /// derived again because the host's fact epoch moved, over a host that answers as it did, is the schedule it was,
    /// and a due list following it follows the same declarations.</param>
    /// <returns>The schedule: <paramref name="held"/> itself when the derivation names exactly what it names, which
    /// allocates nothing.</returns>
    public static RuleSchedule Build(IReadOnlyList<CellAccess> reads, RuleNeeds needs, IReadOnlyList<ICompiledFact> facts, IStateReader reader, SweepSet? set = null, RuleDeadline? deadline = null, RuleSchedule? held = null) {
        ArgumentNullException.ThrowIfNull(argument: needs);
        ArgumentNullException.ThrowIfNull(argument: facts);
        ArgumentNullException.ThrowIfNull(argument: reader);
        ArgumentNullException.ThrowIfNull(argument: reads);

        if (reads is CellAccess[] array) {
            return BuildCore(reads: array.AsSpan(), readsTick: needs.ReadsTick, readsSearchPly: needs.ReadsSearchPly, hostOwnedRows: needs.HostOwnedRows, facts: facts, reader: reader, hostDependent: out _, set: set, deadline: deadline, held: held);
        }
        if (reads is List<CellAccess> list) {
            return BuildCore(reads: CollectionsMarshal.AsSpan(list: list), readsTick: needs.ReadsTick, readsSearchPly: needs.ReadsSearchPly, hostOwnedRows: needs.HostOwnedRows, facts: facts, reader: reader, hostDependent: out _, set: set, deadline: deadline, held: held);
        }

        var copy = new CellAccess[reads.Count];

        for (var index = 0; (index < reads.Count); index++) {
            copy[index] = reads[index];
        }
        return BuildCore(reads: copy.AsSpan(), readsTick: needs.ReadsTick, readsSearchPly: needs.ReadsSearchPly, hostOwnedRows: needs.HostOwnedRows, facts: facts, reader: reader, hostDependent: out _, set: set, deadline: deadline, held: held);
    }

    internal static RuleSchedule BuildCore(ReadOnlySpan<CellAccess> reads, bool readsTick, bool readsSearchPly, IReadOnlyList<int> hostOwnedRows, IReadOnlyList<ICompiledFact> facts, IStateReader reader, out bool hostDependent, SweepSet? set = null, RuleDeadline? deadline = null, RuleSchedule? held = null, RuleSchedule? shareFrom = null) {
        // A derivation the host's own answers start (a host that schedules a fact by building another schedule) takes a
        // builder of its own; every other one runs on the thread's.
        var builder = (ThreadBuilder ??= new Builder());

        if (builder.InUse) {
            builder = new Builder();
        }
        builder.InUse = true;
        try {
            builder.Derive(reads: reads, readsTick: readsTick, readsSearchPly: readsSearchPly, hostOwnedRows: hostOwnedRows, facts: facts, reader: reader);
            hostDependent = builder.HostDependent;

            var resolved = (set ?? SweepSet.None);

            if ((held is not null) && builder.Matches(deadline: deadline, held: held, set: resolved)) {
                return held;
            }
            if ((shareFrom is not null) && builder.Matches(deadline: deadline, held: shareFrom, set: resolved)) {
                return shareFrom;
            }
            return builder.Schedule(deadline: deadline, set: resolved, shareFrom: shareFrom);
        } finally {
            builder.Clear();
            builder.InUse = false;
        }
    }

    internal RuleSchedule WithSet(SweepSet set) => (SameSet(left: Set, right: set) ? this : (this with { Set = set }));

    // Each thread's schedule derivation scratch: what Build gathers before it knows the schedule, kept across builds so a
    // build allocates the schedule's own arrays alone, and nothing when it keeps the one held.
    [ThreadStatic] private static Builder? ThreadBuilder;

    // One derivation of a schedule from a judgement's observations (Build). Its order is the walk's: the host is asked
    // for each host-owned row and each fact in the order the judgement names them, a row the reads name is visited once
    // per read, and the facts and literal cells keep their first-read order.
    private sealed class Builder {
        public bool InUse;

        private readonly Dictionary<int, RowReach> m_reaches = [];
        private readonly Dictionary<int, int> m_members = [];
        private readonly List<int> m_rows = [];
        private readonly List<int> m_unproven = [];
        private readonly List<int> m_clockRows = [];
        private readonly List<CellAccess> m_cells = [];
        private readonly HashSet<CellAccess> m_cellSet = [];
        private readonly List<CellAccess> m_factRows = [];
        private readonly List<FactRead> m_factReads = [];
        private readonly List<FactRead> m_distinctFacts = [];
        private readonly HashSet<FactRead> m_factSet = [];
        private readonly List<ICompiledFact> m_unversioned = [];
        private IStateReader? m_reader;
        private ArenaLayout? m_layout;
        private IReadOnlyList<StateDescriptor>? m_descriptors;
        private RuleVolatility m_volatility;
        private bool m_hostDependent;

        public bool HostDependent => m_hostDependent;

        public void Derive(ReadOnlySpan<CellAccess> reads, bool readsTick, bool readsSearchPly, IReadOnlyList<int> hostOwnedRows, IReadOnlyList<ICompiledFact> facts, IStateReader reader) {
            m_reader = reader;
            m_layout = reader.Arena.Layout;
            m_descriptors = reader.Catalog.Descriptors;
            m_volatility = RuleVolatility.None;
            m_hostDependent = (readsSearchPly || (hostOwnedRows.Count > 0) || (facts.Count > 0));
            if (readsTick) {
                m_volatility |= RuleVolatility.ReadsTick;
            }
            if (readsSearchPly && !reader.SearchPlyIsFixed) {
                m_volatility |= RuleVolatility.ReadsSearchPly;
            }
            foreach (var row in hostOwnedRows) {
                var factsBefore = m_factReads.Count;

                if (reader.TryScheduleHostOwnedRow(facts: m_factReads, rowOrdinal: row)) {
                    continue;
                }
                CollectionsTrim(count: factsBefore, list: m_factReads);
                m_volatility |= RuleVolatility.HostOwnedRow;
                m_unproven.Add(item: row);
            }
            for (var index = 0; (index < facts.Count); index++) {
                var fact = facts[index];
                var rowsBefore = m_factRows.Count;
                var factsBefore = m_factReads.Count;

                if (reader.TryScheduleFact(fact: fact, rows: m_factRows, facts: m_factReads)) {
                    continue;
                }

                CollectionsTrim(list: m_factRows, count: rowsBefore);
                CollectionsTrim(list: m_factReads, count: factsBefore);
                m_volatility |= RuleVolatility.HostFacet;
                // The read-back spells the fact's kind (Describe); a derivation only keeps the fact.
                m_unversioned.Add(item: fact);
            }
            for (var index = 0; (index < reads.Length); index++) {
                var access = reads[index];

                Row(ordinal: access.RowOrdinal);
                // A row two family indices reach is no one binding's member, so any move of it reaches every binding.
                var member = (access.OwnMember && (!m_members.TryGetValue(key: access.RowOrdinal, value: out var held) || (held == access.Member)));

                if (access.OwnMember) {
                    m_members[access.RowOrdinal] = (member ? access.Member : -1);
                }
                Reach(ordinal: access.RowOrdinal, reach: (access.Reach switch {
                    CellReach.Each => RowReach.Each,
                    CellReach.Members => RowReach.Members,
                    CellReach.Member when member => RowReach.Member,
                    CellReach.MemberEach when member => RowReach.MemberEach,
                    CellReach.MemberKey => RowReach.MemberKey,
                    CellReach.Key when access.Key.IsValid => RowReach.Cells,
                    _ => RowReach.Any,
                }));
                if ((access.Reach == CellReach.Key) && access.Key.IsValid) {
                    var cell = new CellAccess(Key: access.Key, RowOrdinal: access.RowOrdinal);

                    if (m_cellSet.Add(item: cell)) {
                        m_cells.Add(item: cell);
                    }
                }
            }
            // A row a host fact answers from is read for whichever cell the fact resolves: the cell under the binding's
            // own key when the host says so, any cell otherwise.
            for (var index = 0; (index < m_factRows.Count); index++) {
                var access = m_factRows[index];

                Row(ordinal: access.RowOrdinal);
                Reach(ordinal: access.RowOrdinal, reach: (access.Each ? RowReach.Each : RowReach.Any));
            }
            m_rows.Sort();
            SortDistinct(list: m_unproven);
            SortDistinct(list: m_clockRows);
            foreach (var fact in m_factReads) {
                if (m_factSet.Add(item: fact)) {
                    m_distinctFacts.Add(item: fact);
                }
            }
            // A literal cell of a row the layout does not carry names nothing a version covers.
            var kept = 0;

            for (var index = 0; (index < m_cells.Count); index++) {
                if (IsSeen(ordinal: m_cells[index].RowOrdinal)) {
                    m_cells[kept++] = m_cells[index];
                }
            }
            CollectionsTrim(count: kept, list: m_cells);
        }
        // Whether the derivation names exactly what the held schedule names, the set and the deadline included.
        public bool Matches(RuleSchedule held, SweepSet set, RuleDeadline? deadline) {
            if ((held.Volatility != m_volatility) || !ReferenceEquals(objA: held.Deadline, objB: deadline) || !SameSet(left: held.Set, right: set)) {
                return false;
            }
            if (
                !held.Rows.AsSpan().SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_rows)) ||
                !held.Facts.AsSpan().SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_distinctFacts)) ||
                !held.UnprovenRows.AsSpan().SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_unproven)) ||
                !held.ClockRows.AsSpan().SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_clockRows)) ||
                !held.Cells.AsSpan().SequenceEqual(other: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_cells)) ||
                !SameUnversioned(held: held.UnversionedFacts) ||
                (held.Reaches.Length != m_rows.Count)
            ) {
                return false;
            }
            var heldMembers = held.MemberIndices;
            var hasMembers = (heldMembers.Length > 0);

            if (hasMembers && (heldMembers.Length != m_rows.Count)) {
                return false;
            }
            for (var index = 0; (index < m_rows.Count); index++) {
                var member = MemberOf(ordinal: m_rows[index]);

                if ((held.Reaches[index] != ReachOf(ordinal: m_rows[index])) || ((hasMembers ? heldMembers[index] : -1) != member)) {
                    return false;
                }
            }
            return true;
        }
        private bool SameUnversioned(ICompiledFact[] held) {
            if (held.Length != m_unversioned.Count) { return false; }
            for (var index = 0; (index < held.Length); index++) {
                if (!ReferenceEquals(objA: held[index], objB: m_unversioned[index])) { return false; }
            }
            return true;
        }

        private static T[] Share<T>(List<T> source, T[]? held) => (
            ((held is not null) && held.AsSpan().SequenceEqual(other: CollectionsMarshal.AsSpan(list: source))) ? held : [.. source]
        );

        public RuleSchedule Schedule(SweepSet set, RuleDeadline? deadline, RuleSchedule? shareFrom = null) {
            int[] rows;
            RowReach[] reaches;
            int[] members;
            var anyMember = false;

            if (m_rows.Count == 0) {
                rows = [];
                reaches = [];
                members = [];
            } else if ((shareFrom is not null) && shareFrom.Rows.AsSpan().SequenceEqual(other: CollectionsMarshal.AsSpan(list: m_rows))) {
                rows = shareFrom.Rows;

                var reachesMatch = (shareFrom.Reaches.Length == m_rows.Count);
                var membersMatch = true;
                var sharedHasMembers = (shareFrom.MemberIndices.Length > 0);

                if (sharedHasMembers && (shareFrom.MemberIndices.Length != m_rows.Count)) {
                    membersMatch = false;
                }
                for (var index = 0; (index < m_rows.Count); index++) {
                    var ordinal = m_rows[index];

                    if (reachesMatch && (shareFrom.Reaches[index] != ReachOf(ordinal: ordinal))) {
                        reachesMatch = false;
                    }
                    var member = MemberOf(ordinal: ordinal);

                    if (member >= 0) {
                        anyMember = true;
                    }
                    if (membersMatch && ((sharedHasMembers ? shareFrom.MemberIndices[index] : -1) != member)) {
                        membersMatch = false;
                    }
                }
                reaches = (reachesMatch ? shareFrom.Reaches : BuildReaches());
                if (membersMatch) {
                    members = shareFrom.MemberIndices;
                } else {
                    members = (anyMember ? BuildMembers() : []);
                }
            } else {
                rows = [.. m_rows];
                reaches = new RowReach[m_rows.Count];
                for (var index = 0; (index < m_rows.Count); index++) {
                    var ordinal = m_rows[index];

                    reaches[index] = ReachOf(ordinal: ordinal);
                    if (MemberOf(ordinal: ordinal) >= 0) {
                        anyMember = true;
                    }
                }
                members = (anyMember ? BuildMembers() : []);
            }

            var created = new RuleSchedule(
                Deadline: deadline,
                Facts: Share(source: m_distinctFacts, held: shareFrom?.Facts),
                Rows: rows,
                Set: set,
                UnprovenRows: Share(source: m_unproven, held: shareFrom?.UnprovenRows),
                UnversionedFacts: (((shareFrom is not null) && SameUnversioned(held: shareFrom.UnversionedFacts)) ? shareFrom.UnversionedFacts : [.. m_unversioned]),
                Volatility: m_volatility
            ) {
                Cells = Share(source: m_cells, held: shareFrom?.Cells),
                ClockRows = Share(source: m_clockRows, held: shareFrom?.ClockRows),
                Reaches = reaches,
                MemberIndices = members,
            };

            if ((shareFrom is not null) && ReferenceEquals(objA: rows, objB: shareFrom.Rows) && ReferenceEquals(objA: members, objB: shareFrom.MemberIndices)) {
                created.m_projection = System.Threading.Volatile.Read(location: ref shareFrom.m_projection);
            }
            return created;
        }

        private RowReach[] BuildReaches() {
            var reaches = new RowReach[m_rows.Count];

            for (var index = 0; (index < m_rows.Count); index++) {
                reaches[index] = ReachOf(ordinal: m_rows[index]);
            }
            return reaches;
        }

        private int[] BuildMembers() {
            var members = new int[m_rows.Count];

            for (var index = 0; (index < m_rows.Count); index++) {
                members[index] = MemberOf(ordinal: m_rows[index]);
            }
            return members;
        }
        public void Clear() {
            m_reaches.Clear();
            m_members.Clear();
            m_rows.Clear();
            m_unproven.Clear();
            m_clockRows.Clear();
            m_cells.Clear();
            m_cellSet.Clear();
            m_factRows.Clear();
            m_factReads.Clear();
            m_distinctFacts.Clear();
            m_factSet.Clear();
            m_unversioned.Clear();
            m_reader = null;
            m_layout = null;
            m_descriptors = null;
            m_hostDependent = false;
        }

        private bool IsSeen(int ordinal) => (m_rows.BinarySearch(item: ordinal) >= 0);
        private RowReach ReachOf(int ordinal) => m_reaches.GetValueOrDefault(key: ordinal, defaultValue: RowReach.Any);
        private int MemberOf(int ordinal) => (((m_reaches.GetValueOrDefault(key: ordinal) & ~RowReach.Members) is RowReach.Member or RowReach.MemberEach)
            ? m_members.GetValueOrDefault(key: ordinal, defaultValue: -1)
            : -1);
        private void Row(int ordinal) {
            var reader = m_reader!;
            var layout = m_layout!;

            if (((uint)ordinal) >= ((uint)layout.RowCount)) {
                // A read whose row the layout does not carry is unprovable rather than absent: whatever answers it
                // answers outside the arena's versions.
                m_hostDependent = true;
                m_volatility |= RuleVolatility.UnknownRow;
                m_unproven.Add(item: ordinal);

                return;
            }

            // A row whose slot or any declared cell advances or cycles computes a new live value from the same stored
            // bits as the clocks move, so its version proves a read unchanged only until that next move, which the
            // verdict carries as its wake (a dynamics trait alone reads its stored target, ArenaLayout.VariesWithTime);
            // a host-owned row answers from storage no row version covers.
            if (layout[ordinal].VariesWithTime) {
                m_clockRows.Add(item: ordinal);
            }

            var descriptors = m_descriptors!;

            if ((((uint)ordinal) < ((uint)descriptors.Count)) && descriptors[ordinal].HostOwned) {
                m_hostDependent = true;
                var factsBefore = m_factReads.Count;

                if (!reader.TryScheduleHostOwnedRow(facts: m_factReads, rowOrdinal: ordinal)) {
                    CollectionsTrim(count: factsBefore, list: m_factReads);
                    m_volatility |= RuleVolatility.HostOwnedRow;
                    m_unproven.Add(item: ordinal);
                }
            }
            // A row joins the rows once, at the reach it is first given (Reach), which every in-layout read records.
            if (!m_reaches.ContainsKey(key: ordinal)) {
                m_rows.Add(item: ordinal);
            }
        }
        // A member's row read whole covers its cells under $each, so a judgement that reads it both ways (a firing that
        // reads one cell and writes the row) reaches the member's bindings rather than every binding.
        private void Reach(int ordinal, RowReach reach) {
            var reached = (m_reaches.GetValueOrDefault(key: ordinal) | reach);

            m_reaches[ordinal] = (((reached & RowReach.Member) != RowReach.None) ? (reached & ~RowReach.MemberEach) : reached);
        }
        private static void SortDistinct(List<int> list) {
            if (list.Count < 2) {
                return;
            }
            list.Sort();

            var kept = 1;

            for (var index = 1; (index < list.Count); index++) {
                if (list[index] != list[(kept - 1)]) {
                    list[kept++] = list[index];
                }
            }
            CollectionsTrim(count: kept, list: list);
        }
    }

    private static bool SameSet(SweepSet left, SweepSet right) => (
        ReferenceEquals(objA: left, objB: right) ||
        ((left.Versioned == right.Versioned) && left.Rows.AsSpan().SequenceEqual(other: right.Rows) && left.Facts.AsSpan().SequenceEqual(other: right.Facts))
    );
    /// <summary>Spells the schedule for a read-back: the rows and host facts it depends on by name, and every reason it
    /// is volatile.</summary>
    /// <param name="reader">The reader whose catalog names the rows and which names its fact sources.</param>
    /// <returns>The spelling, such as <c>rows goCell,goMark; facts none; volatile: reads $tick</c>.</returns>
    public string Describe(IStateReader reader) {
        ArgumentNullException.ThrowIfNull(argument: reader);

        var text = new StringBuilder();

        text.Append(value: "rows ");
        AppendRows(reader: reader, reaches: Reaches, rows: Rows, text: text);
        text.Append(value: "; facts ");
        if (Facts.Length == 0) {
            text.Append(value: "none");
        }
        for (var index = 0; (index < Facts.Length); index++) {
            text.Append(value: ((index > 0) ? "," : string.Empty)).Append(value: DescribeFact(reader: reader, fact: Facts[index]));
        }
        if ((Set.Rows.Length > 0) || (Set.Facts.Length > 0)) {
            text.Append(value: "; sweeps ");
            if (Set.Rows.Length > 0) {
                // A row the set holds by value says so, since a held cell's write moves the set; a family's members
                // collapse to one spelling.
                Puck.Abstractions.Text.NameRuns.Append(
                    names: [.. Set.Rows.Select(selector: row => (RowName(reader: reader, rowOrdinal: row.Row) + ((row.Reach == SetReach.Values) ? "(values)" : string.Empty)))],
                    text: text
                );
            }
            foreach (var fact in Set.Facts) {
                text.Append(value: ((Set.Rows.Length > 0) ? "," : string.Empty)).Append(value: DescribeFact(reader: reader, fact: fact));
            }
        }
        if (!Set.Versioned) {
            text.Append(value: "; sweeps a set no version names");
        }
        if (Deadline is { } deadline) {
            text.Append(value: $"; wakes at its {RuleFacts.Tick} deadline (gate comparison {string.Join(separator: ',', values: deadline.Tokens)})");
        }
        if (ClockRows.Length > 0) {
            text.Append(value: "; wakes when ");
            AppendRows(reader: reader, rows: ClockRows, text: text);
            text.Append(value: " next move by themselves");
        }
        if (!Volatile) {
            return text.Append(value: "; versioned").ToString();
        }

        text.Append(value: "; volatile:");

        var first = true;

        void Reason(string reason) {
            text.Append(value: (first ? " " : ", ")).Append(value: reason);
            first = false;
        }

        if (Volatility.HasFlag(flag: RuleVolatility.ReadsTick)) {
            Reason(reason: $"reads {RuleFacts.Tick}");
        }
        if (Volatility.HasFlag(flag: RuleVolatility.ReadsSearchPly)) {
            Reason(reason: $"reads {RuleFacts.SearchPly}");
        }
        var kinds = new List<string>(capacity: UnversionedFacts.Length);

        foreach (var fact in UnversionedFacts) {
            var kind = Kind(fact: fact);

            if (!kinds.Contains(item: kind)) {
                kinds.Add(item: kind);
                Reason(reason: $"fact {kind} has no version");
            }
        }
        foreach (var row in UnprovenRows) {
            var name = RowName(reader: reader, rowOrdinal: row);

            Reason(reason: ((((uint)row) >= ((uint)reader.Arena.Layout.RowCount))
                ? $"row {name} is not in the layout"
                : $"row {name} is host-owned"));
        }

        return text.ToString();
    }

    private static string DescribeFact(IStateReader reader, FactRead fact) => $"{reader.DescribeFactSource(source: fact.Source)}({fact.Body switch {
        FactRead.EachBody => "$each",
        FactRead.Whole => "*",
        _ => fact.Body.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
    }})";
    // A fact's read-back name: its own spelling as an author writes it (a channel's reserved colon form respelled, so
    // `bodyPosition(each, y)` rather than its wire spelling) when it gives one, otherwise its compiled type without the
    // operand or fact suffix.
    private static string Kind(ICompiledFact fact) {
        var spelled = fact.ToString();

        if (!string.IsNullOrEmpty(value: spelled) && !string.Equals(a: spelled, b: fact.GetType().ToString(), comparisonType: StringComparison.Ordinal)) {
            return ExpressionSpelling.ToSourceDialect(text: spelled);
        }

        var name = fact.GetType().Name;

        foreach (var suffix in (ReadOnlySpan<string>)["Operand", "Fact"]) {
            if (name.EndsWith(value: suffix, comparisonType: StringComparison.Ordinal) && (name.Length > suffix.Length)) {
                return name[..^suffix.Length];
            }
        }

        return name;
    }
    private static void CollectionsTrim<T>(List<T> list, int count) {
        if (list.Count > count) {
            list.RemoveRange(index: count, count: (list.Count - count));
        }
    }
    // A row read only under the key bound to $each is spelled with it, since a move of one of its cells wakes one
    // binding; every other row wakes every binding. A family's members collapse to one spelling (NameRuns), so a rule
    // over twelve instances names each family once.
    private static void AppendRows(IStateReader reader, int[] rows, StringBuilder text, RowReach[]? reaches = null) {
        if (rows.Length == 0) {
            text.Append(value: "none");

            return;
        }
        var names = new string[rows.Length];

        for (var index = 0; (index < rows.Length); index++) {
            var name = RowName(reader: reader, rowOrdinal: rows[index]);
            var reach = (((reaches is not null) && (index < reaches.Length)) ? (reaches[index] & ~RowReach.Members) : RowReach.Any);

            names[index] = (name + Spelling(reach: reach));
        }
        Puck.Abstractions.Text.NameRuns.Append(names: names, text: text);

        // The binding a move of the row wakes: the one under its key, the member's (whole, under $each, or keyed by
        // $member), or every binding for a row read any other way.
        static string Spelling(RowReach reach) => reach switch {
            RowReach.Each => "[$each]",
            RowReach.Member => "(member)",
            RowReach.MemberEach => "(member)[$each]",
            RowReach.MemberKey => "[$member]",
            _ => string.Empty,
        };
    }
    private static string RowName(IStateReader reader, int rowOrdinal) {
        var descriptors = reader.Catalog.Descriptors;

        return ((((uint)rowOrdinal) < ((uint)descriptors.Count))
            ? descriptors[rowOrdinal].Name
            : $"#{rowOrdinal}");
    }
}
