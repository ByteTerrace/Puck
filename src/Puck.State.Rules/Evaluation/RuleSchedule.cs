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
/// <summary>A rule's or a binding's memoized read schedule: every dependency one judgement can have — the arena rows
/// its locals, live-row selection and gate read, and the host facts they read, each versioned — and, for a sweep, the
/// dependencies of the set of bindings it sweeps. A schedule names a dependency or is volatile: an elided or reused
/// evaluation is admitted only when the schedule is not volatile and every dependency's version is the one captured
/// with the verdict (<see cref="RuleEvaluator"/>'s one door). Built once per compiled rule, evaluator and host fact
/// epoch, and cached in the rule's latch state; never hashed.</summary>
/// <param name="Rows">The distinct catalog row ordinals a judgement reads, ascending.</param>
/// <param name="Facts">The distinct host facts a judgement reads, in walk order.</param>
/// <param name="Volatility">Why versions alone cannot prove the reads unchanged; <see cref="RuleVolatility.None"/>
/// when they can.</param>
/// <param name="UnprovenRows">The rows that made the schedule volatile — a host-owned row no version covers, or an
/// ordinal the layout does not carry — ascending, for the read-back.</param>
/// <param name="UnversionedFacts">The kinds of the host facts no version names, for the read-back.</param>
/// <param name="IterationRows">The rows whose structure moves when a sweep's binding set changes: the keyed row a sweep
/// iterates, or every member row of the family it iterates. A due list visits the sweep in full when one moves, since an
/// in-place sweep would judge a binding that joined and close the latch entry of one that left.</param>
/// <param name="IterationFacts">The host sources whose version moves when a sweep's binding set changes: the live-body
/// roster a body sweep iterates.</param>
/// <param name="IterationVersioned">Whether the rule's binding set is one these dependencies name: a rule evaluated
/// once, a keyed-row or row-family sweep, or a body sweep over a versioned roster. A pool, zone or document-owned sweep is not, and
/// a due list visits it every tick; its bindings' own skip is unaffected.</param>
/// <param name="Deadline">The gate's deadline conjunct, whose tick read is the wake a closed verdict carries rather
/// than a read that makes the schedule volatile, or <see langword="null"/>.</param>
public sealed record RuleSchedule(int[] Rows, FactRead[] Facts, RuleVolatility Volatility, int[] UnprovenRows, string[] UnversionedFacts, int[] IterationRows, FactRead[] IterationFacts, bool IterationVersioned, RuleDeadline? Deadline = null) {
    /// <summary>Gets how the judgement reaches each row of <see cref="Rows"/>, aligned with it: what a due list reads
    /// to wake one binding, rather than every one, when one cell moves.</summary>
    public RowReach[] Reaches { get; init; } = [];
    /// <summary>Gets the literal cells the judgement reads, each a row of <see cref="Rows"/> and a key.</summary>
    public CellAccess[] Cells { get; init; } = [];
    /// <summary>Gets, aligned with <see cref="Rows"/>, the family index of each row the judgement reaches as
    /// <see cref="RowReach.Member"/> alone, and <c>-1</c> for every other row.</summary>
    public int[] MemberIndices { get; init; } = [];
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
    public bool HasMemberRows => (Projection().ByMember.Length > 0);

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
        var projection = Projection();

        if ((own is not { } index) || (projection.ByMember.Length == 0)) {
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

        for (var position = 0; (position < Math.Min(val1: Rows.Length, val2: MemberIndices.Length)); position++) {
            highest = Math.Max(val1: highest, val2: MemberIndices[position]);
        }

        int[] Keep(int member) {
            var kept = new List<int>(capacity: Rows.Length);

            for (var position = 0; (position < Rows.Length); position++) {
                var tag = ((position < MemberIndices.Length) ? MemberIndices[position] : -1);

                if ((tag < 0) || (tag == member)) {
                    kept.Add(item: Rows[position]);
                }
            }

            return [.. kept];
        }

        var byMember = new int[(highest + 1)][];

        for (var member = 0; (member <= highest); member++) {
            byMember[member] = Keep(member: member);
        }

        var projection = new MemberProjection(ByMember: byMember, Indices: MemberIndices, Rows: Rows, Shared: ((highest < 0) ? Rows : Keep(member: -1)));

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
    /// <param name="iterationRow">The keyed row a sweep iterates, or -1.</param>
    /// <param name="iterationFamily">The row family a sweep iterates, every member of which is an iteration row, or
    /// <see langword="null"/>.</param>
    /// <param name="iteratesBodies">Whether the rule sweeps the live bodies.</param>
    /// <param name="iterationVersioned">Whether the rule's binding set is one a version can name: no sweep, a keyed
    /// row, a row family, or the live bodies.</param>
    /// <param name="deadline">The gate's deadline conjunct, whose tick side <paramref name="reads"/> and
    /// <paramref name="needs"/> leave out, or <see langword="null"/>.</param>
    /// <returns>The schedule.</returns>
    public static RuleSchedule Build(IReadOnlyList<CellAccess> reads, RuleNeeds needs, IReadOnlyList<ICompiledFact> facts, IStateReader reader, int iterationRow = -1, RowFamily? iterationFamily = null, bool iteratesBodies = false, bool iterationVersioned = true, RuleDeadline? deadline = null) {
        ArgumentNullException.ThrowIfNull(argument: needs);
        ArgumentNullException.ThrowIfNull(argument: facts);
        ArgumentNullException.ThrowIfNull(argument: reader);
        ArgumentNullException.ThrowIfNull(argument: reads);

        var volatility = RuleVolatility.None;

        if (needs.ReadsTick) {
            volatility |= RuleVolatility.ReadsTick;
        }
        if (needs.ReadsSearchPly && !reader.SearchPlyIsFixed) {
            volatility |= RuleVolatility.ReadsSearchPly;
        }

        var layout = reader.Arena.Layout;
        var descriptors = reader.Catalog.Descriptors;
        var seen = new SortedSet<int>();
        var reaches = new Dictionary<int, RowReach>();
        var cells = new List<CellAccess>();
        var unproven = new SortedSet<int>();
        var clockRows = new SortedSet<int>();
        var factRows = new List<CellAccess>();
        var factReads = new List<FactRead>();
        var unversioned = new List<string>();

        foreach (var row in needs.HostOwnedRows) {
            var factsBefore = factReads.Count;

            if (reader.TryScheduleHostOwnedRow(facts: factReads, rowOrdinal: row)) {
                continue;
            }
            CollectionsTrim(count: factsBefore, list: factReads);
            volatility |= RuleVolatility.HostOwnedRow;
            _ = unproven.Add(item: row);
        }
        foreach (var fact in facts) {
            var rowsBefore = factRows.Count;
            var factsBefore = factReads.Count;

            if (reader.TryScheduleFact(fact: fact, rows: factRows, facts: factReads)) {
                continue;
            }

            CollectionsTrim(list: factRows, count: rowsBefore);
            CollectionsTrim(list: factReads, count: factsBefore);
            volatility |= RuleVolatility.HostFacet;

            var kind = Kind(fact: fact);

            if (!unversioned.Contains(item: kind)) {
                unversioned.Add(item: kind);
            }
        }

        void Row(int ordinal) {
            if (((uint)ordinal) >= ((uint)layout.RowCount)) {
                // A read whose row the layout does not carry is unprovable rather than absent: whatever answers it
                // answers outside the arena's versions.
                volatility |= RuleVolatility.UnknownRow;
                _ = unproven.Add(item: ordinal);

                return;
            }

            // A row whose slot or any declared cell advances or cycles computes a new live value from the same stored
            // bits as the clocks move, so its version proves a read unchanged only until that next move, which the
            // verdict carries as its wake (a dynamics trait alone reads its stored target, ArenaLayout.VariesWithTime);
            // a host-owned row answers from storage no row version covers.
            if (layout[ordinal].VariesWithTime) {
                _ = clockRows.Add(item: ordinal);
            }
            if ((((uint)ordinal) < ((uint)descriptors.Count)) && descriptors[ordinal].HostOwned) {
                var factsBefore = factReads.Count;

                if (!reader.TryScheduleHostOwnedRow(facts: factReads, rowOrdinal: ordinal)) {
                    CollectionsTrim(count: factsBefore, list: factReads);
                    volatility |= RuleVolatility.HostOwnedRow;
                    _ = unproven.Add(item: ordinal);
                }
            }
            _ = seen.Add(item: ordinal);
        }

        // A member's row read whole covers its cells under $each, so a judgement that reads it both ways (a firing that
        // reads one cell and writes the row) reaches the member's bindings rather than every binding.
        void Reach(int ordinal, RowReach reach) {
            var reached = (reaches.GetValueOrDefault(key: ordinal) | reach);

            reaches[ordinal] = (((reached & RowReach.Member) != RowReach.None) ? (reached & ~RowReach.MemberEach) : reached);
        }

        var members = new Dictionary<int, int>();

        foreach (var access in reads) {
            Row(ordinal: access.RowOrdinal);
            // A row two family indices reach is no one binding's member, so any move of it reaches every binding.
            var member = (access.OwnMember && (!members.TryGetValue(key: access.RowOrdinal, value: out var held) || (held == access.Member)));

            if (access.OwnMember) {
                members[access.RowOrdinal] = (member ? access.Member : -1);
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

                if (!cells.Contains(item: cell)) {
                    cells.Add(item: cell);
                }
            }
        }
        // A row a host fact answers from is read for whichever cell the fact resolves: the cell under the binding's
        // own key when the host says so, any cell otherwise.
        foreach (var access in factRows) {
            Row(ordinal: access.RowOrdinal);
            Reach(ordinal: access.RowOrdinal, reach: (access.Each ? RowReach.Each : RowReach.Any));
        }

        var iterationRows = new List<int>(capacity: 1);
        var iterationFacts = new List<FactRead>(capacity: 1);

        var versionedIteration = (iterationVersioned && (!iteratesBodies || reader.TryScheduleLiveBodies(facts: iterationFacts)));

        if (iterationRow >= 0) {
            iterationRows.Add(item: iterationRow);
        }
        // A family sweep binds every member's keys, so a member joining or leaving any of its rows changes the set.
        if (iterationFamily is { } family) {
            foreach (var member in family.Ordinals()) {
                iterationRows.Add(item: member);
            }
        }

        return new RuleSchedule(
            Deadline: deadline,
            Facts: [.. factReads.Distinct()],
            IterationFacts: [.. iterationFacts],
            IterationRows: [.. iterationRows],
            IterationVersioned: versionedIteration,
            Rows: [.. seen],
            UnprovenRows: [.. unproven],
            UnversionedFacts: [.. unversioned],
            Volatility: volatility
        ) {
            Cells = [.. cells.Where(predicate: cell => seen.Contains(item: cell.RowOrdinal))],
            ClockRows = [.. clockRows],
            Reaches = [.. seen.Select(selector: ordinal => reaches.GetValueOrDefault(key: ordinal, defaultValue: RowReach.Any))],
            MemberIndices = [.. seen.Select(selector: ordinal => (((reaches.GetValueOrDefault(key: ordinal) & ~RowReach.Members) is RowReach.Member or RowReach.MemberEach) ? members.GetValueOrDefault(key: ordinal, defaultValue: -1) : -1))],
        };
    }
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
        if ((IterationRows.Length > 0) || (IterationFacts.Length > 0)) {
            text.Append(value: "; sweeps ");
            AppendRows(reader: reader, rows: IterationRows, text: text, none: false);
            foreach (var fact in IterationFacts) {
                text.Append(value: ((IterationRows.Length > 0) ? "," : string.Empty)).Append(value: DescribeFact(reader: reader, fact: fact));
            }
        }
        if (!IterationVersioned) {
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
        foreach (var kind in UnversionedFacts) {
            Reason(reason: $"fact {kind} has no version");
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
    private static void AppendRows(IStateReader reader, int[] rows, StringBuilder text, bool none = true, RowReach[]? reaches = null) {
        if (rows.Length == 0) {
            if (none) {
                text.Append(value: "none");
            }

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
