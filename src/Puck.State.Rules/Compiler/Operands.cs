using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>A declared row's named cell — or, through a live row, the named cell of whichever row the index selects
/// this evaluation (the absent fact when it selects none).</summary>
public sealed class StateCellOperand : RuleOperand, IStateAddressedOperand {
    private readonly OperandAddress[] m_addresses;
    private readonly bool m_planned;
    private readonly bool m_slot;
    // The arena's cached slot for a literal key of a fixed row; only the arena's planned read makes or reads it.
    private CellReadPlan? m_plan;

    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal, or <c>-1</c> when <paramref name="rowFrom"/> applies.</param>
    /// <param name="key">The literal cell key, or the invalid default when <paramref name="keyFrom"/> applies.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/> for a literal key.</param>
    /// <param name="valueKind">The row's own cell kind.</param>
    /// <param name="rowFrom">The live row, or <see langword="null"/> for a fixed row.</param>
    /// <param name="positional">Whether the fixed row, or every row <paramref name="rowFrom"/> can select, is one the
    /// arena stores by position, a lattice or a ring whose every in-range position's decimal spelling the catalog
    /// interns, so an integer key reads the cell at that position in the row read.</param>
    /// <param name="planned">Whether a literal key of the fixed row reads through a slot the arena plans once
    /// (<see cref="StateCatalog.PlansReads"/>); a row with value-over-time traits, a row of another lane and a text or
    /// vector row resolve the key on every read.</param>
    /// <param name="slot">Whether the literal key names the sole cell of a stored slot row.</param>
    public StateCellOperand(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, CellKind valueKind, LiveRow? rowFrom = null, bool positional = false, bool planned = false, bool slot = false) : base(valueKind: valueKind) {
        Key = key;
        KeyFrom = keyFrom;
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
        m_planned = planned && rowFrom is null && keyFrom is null;
        m_slot = slot && m_planned;
        ReadsByPosition = (positional && (keyFrom is { } reference) && SpellsPosition(reference: in reference));
        AddressLookups = m_planned ? 0 : Lookups(rowFrom: rowFrom, keyFrom: keyFrom, readsByPosition: ReadsByPosition, positional: positional);
        m_addresses = OperandAddress.List(
            first: rowFrom?.Index,
            second: keyFrom,
            secondUse: (ReadsByPosition ? AddressUse.Index : AddressUse.Key),
            use: AddressUse.Index
        );
    }
    private StateCellOperand(StateCellOperand read, bool absent) : base(valueKind: read.ValueKind) {
        Key = read.Key;
        KeyFrom = read.KeyFrom;
        RowFrom = read.RowFrom;
        RowOrdinal = read.RowOrdinal;
        ReadsByPosition = read.ReadsByPosition;
        AddressLookups = read.AddressLookups;
        m_addresses = read.m_addresses;
        m_planned = read.m_planned;
        m_slot = read.m_slot;
        UnheldAbsent = absent;
    }

    // What Read looks up before it reads the cell's value, following its path: a live row resolves its index as an
    // integer and then picks the member (one), a lattice or ring position resolves its address as an integer and is
    // its own slot, and any other cell finds its key through the key table and the row's slot map (two).
    // A planned literal read looks nothing up: its plan stands until the row's key-to-slot map changes (a member
    // joining, leaving or moving, a reindex, a relayout), so the one slot resolution a refresh makes is paid by that
    // change, not by every read of every tick (StateArena.TryReadPlannedNumber). Rows the catalog does not plan
    // (StateCatalog.PlansReads: traited, text or vector, host-owned or another lane's) resolve on every read.
    // A positional row also decodes the key's integer on a map miss (StateArena.TryCellSlot, one).
    // A key fact's own path is priced apart (Cost), since it needs the cost context.
    private static int Lookups(LiveRow? rowFrom, CompiledCellRef? keyFrom, bool readsByPosition, bool positional) {
        var select = ((rowFrom is { } live) ? (1 + live.Index.Lookups(use: AddressUse.Index)) : 0);

        if (readsByPosition) {
            return (select + keyFrom!.Value.Lookups(use: AddressUse.Index));
        }
        return (select + 2 + (keyFrom?.Lookups(use: AddressUse.Key) ?? 0) + (positional ? 1 : 0));
    }

    /// <summary>Returns this read with a cell the row does not hold reading as the absent fact rather than zero, for a
    /// read whose consumer answers absence (the left side of <c>??</c>, or <c>isAbsent</c>).</summary>
    /// <returns>The read.</returns>
    public StateCellOperand AnsweringAbsence() => AnsweringAbsence(true);

    internal StateCellOperand AnsweringAbsence(bool absent) => UnheldAbsent == absent ? this : new StateCellOperand(this, absent);

    // An address whose key is an integer it computes or a pointer cell carries: resolved as that integer, it names
    // nothing exactly when resolved as a key it does, so reading the integer's position answers what reading the key
    // its spelling interns would, without the key table.
    private static bool SpellsPosition(in CompiledCellRef reference) => ((reference.Custom is null) && ((reference.Program is not null) ||
        ((reference.Binding == BoundKey.None) && (reference.RowOrdinal >= 0) && (reference.Kind != CellKind.Text))));

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the literal cell key, or the invalid default when <see cref="KeyFrom"/> applies.</summary>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets a value indicating whether the key address is read as the position of a lattice or ring cell
    /// (<see cref="StateArena.TryReadLiveNumberAt"/>) rather than resolved through the key table.</summary>
    public bool ReadsByPosition { get; }
    /// <summary>Gets the live row, or <see langword="null"/> for a fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }
    /// <summary>Gets a value indicating whether a cell the row does not hold reads as the absent fact rather than zero
    /// (<see cref="AnsweringAbsence()"/>).</summary>
    public bool UnheldAbsent { get; }
    /// <summary>Gets the table lookups one read makes before it reads the value, derived from its compiled address path:
    /// a live row's index (<see cref="CompiledCellRef.Lookups"/>) and its member pick, the key's own resolution, and
    /// two to find a key that is not a lattice or ring position (the key table, then the row's slot map). A planned
    /// literal read makes none in the steady state its price describes: its plan is refreshed only when the row's
    /// key-to-slot map changes.</summary>
    public int AddressLookups { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        if (RowFrom is { } live) {
            live.CollectCellReads(into: into, key: KeyFrom);
        } else {
            into.Add(item: new CellAccess(
                Key: ((KeyFrom is null)
                ? Key
                : default),
                Reach: (KeyFrom?.KeyReach ?? CellReach.Key),
                RowOrdinal: RowOrdinal
            ));
        }

        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
    }
    /// <inheritdoc/>
    /// <remarks>One unit for the value and one for each of <see cref="AddressLookups"/>, so a keyed read prices above
    /// a slot read, and a repeated one is read once and reused within its program (<c>ProgramReuse</c>); a key fact the
    /// row or the key resolves through adds its own path (<see cref="IRuleKey.ResolveCost"/>).</remarks>
    public override RuleWork Cost(IRuleCostContext context) =>
        context is RuleCompileContext { Pricing: { } pricing } && pricing.Loads(this) ? LocalOperand.LoadUnits :
        ((1L + AddressLookups) +
        (RowFrom?.Index.Custom?.ResolveCost(context: context, use: AddressUse.Index) ?? RuleWork.Zero) +
        (KeyFrom?.Custom?.ResolveCost(context: context, use: (ReadsByPosition ? AddressUse.Index : AddressUse.Key)) ?? RuleWork.Zero));
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var next = 0;
        var ordinal = RowOrdinal;

        if (RowFrom is { } live) {
            if (!live.Select(each: (live.SelectsByBinding ? RuleReads.BoundOwnIndex(reader: frame.Reader) : null), index: in keys[next++]).TryNamed(value: out ordinal)) {
                return Fact.Absent(kind: ValueKind);
            }
        }
        if (ReadsByPosition) {
            return RuleReads.ReadPosition(
                frame: ref frame,
                kind: ValueKind,
                position: in keys[next],
                rowOrdinal: ordinal,
                unheldAbsent: UnheldAbsent
            );
        }
        if (m_planned && Key.IsValid && ordinal >= 0) {
            var time = frame.Time;
            var held = m_slot
                ? frame.Arena.TryReadLiveNumberAt(rowOrdinal: ordinal, position: 0, time: in time, value: out var value)
                : frame.Arena.TryReadPlannedNumber(key: Key, plan: ref m_plan, rowOrdinal: ordinal, time: in time, value: out value);

            return (held
                ? Fact.Finite(kind: ValueKind, value: value)
                : RuleReads.Unheld(absent: UnheldAbsent, kind: ValueKind));
        }

        return RuleReads.ReadCell(
            frame: ref frame,
            kind: ValueKind,
            resolved: ((KeyFrom is null)
                ? RuleReads.Literal(literal: Key)
                : RuleReads.Named(key: in keys[next])),
            rowOrdinal: ordinal,
            unheldAbsent: UnheldAbsent
        );
    }
}
/// <summary>A value the enclosing rule bound for this evaluation (<see cref="RuleFacts.LocalPrefix"/>).</summary>
public sealed class LocalOperand : RuleOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="ordinal">The binding's slot in the evaluation's bound-value scratch.</param>
    /// <param name="name">The authored binding name, for the read-back.</param>
    /// <param name="valueKind">The kind of the binding's result.</param>
    /// <param name="source">The referenced binding's own compiled form, or <see langword="null"/>.</param>
    public LocalOperand(int ordinal, string name, CellKind valueKind, CompiledRuleLocal? source = null) : base(valueKind: valueKind) {
        Name = name;
        Ordinal = ordinal;
        Source = source;
    }

    /// <summary>Gets the authored binding name.</summary>
    public string Name { get; }
    /// <summary>Gets the binding's slot in the evaluation's bound-value scratch.</summary>
    public int Ordinal { get; }
    /// <summary>Gets the referenced binding's own compiled form, so a read chained through <c>$local:</c> folds the
    /// whole chain it rests on.</summary>
    public CompiledRuleLocal? Source { get; }

    /// <summary>Returns whether the binding is a compile-time constant: the constant folder reduced its program to
    /// one constant, so every evaluation binds that value and a read of it is that literal.</summary>
    /// <param name="raw">The constant, in this operand's <see cref="RuleOperand.ValueKind"/> encoding.</param>
    /// <returns><see langword="true"/> for a numeric binding whose program is one constant. A Bool binding never
    /// answers one, since its raw value is read through a conversion a literal skips.</returns>
    public bool TryConstant(out long raw) {
        if ((ValueKind is CellKind.Int or CellKind.Fixed) && (Source?.Expression is [{ Operation: ExpressionOp.Constant } constant])) {
            raw = constant.Constant;

            return true;
        }

        raw = 0L;

        return false;
    }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        if (Source is { } source) {
            into.AddRange(collection: source.Reads);
        }
    }
    /// <summary>The units one read of a binding's slot costs: a register load.</summary>
    public const long LoadUnits = 1L;
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => LoadUnits;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(
        kind: ValueKind,
        value: frame.Reader.LocalValue(ordinal: Ordinal)
    );
}
/// <summary>A static table entry (<see cref="RuleFacts.TablePrefix"/>). A key the table does not carry names no
/// entry and reads as the absent fact: an expression over it refuses and a gate over it never holds.</summary>
public sealed class TableOperand : RuleOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="table">The compiled table.</param>
    /// <param name="name">The table's authored name, for the read-back.</param>
    /// <param name="key">The literal key, or 0 when <paramref name="keyFrom"/> applies.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/> for a literal key.</param>
    /// <param name="column">The column index; 0 for a single-value table.</param>
    /// <param name="valueKind">The table's value kind.</param>
    public TableOperand(CompiledTable table, string name, long key, CompiledCellRef? keyFrom, int column, CellKind valueKind) : base(valueKind: valueKind) {
        ArgumentNullException.ThrowIfNull(argument: table);

        Column = column;
        Key = key;
        KeyFrom = keyFrom;
        Name = name;
        Table = table;
        m_addresses = OperandAddress.List(
            first: keyFrom,
            use: AddressUse.Index
        );
    }

    private readonly OperandAddress[] m_addresses;

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the column index.</summary>
    public int Column { get; }
    /// <summary>Gets the literal key.</summary>
    public long Key { get; }
    /// <summary>Gets the live key indirection, or <see langword="null"/> for a literal key.</summary>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the table's authored name.</summary>
    public string Name { get; }
    /// <summary>Gets the compiled table.</summary>
    public CompiledTable Table { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(
        into: into,
        reference: KeyFrom
    );
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (2L + System.Numerics.BitOperations.Log2(value: ((uint)Math.Max(
        val1: Table.Count,
        val2: 1
    ))));
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var key = Key;

        if (KeyFrom is not null) {
            if (!keys[0].Named) {
                return Fact.Absent(kind: ValueKind);
            }

            key = keys[0].Index;
        }

        return (Table.TryLookup(
            column: Column,
            key: key,
            raw: out var raw
        )
            ? Fact.Finite(
                kind: ValueKind,
                value: raw
            )
            : Fact.Absent(kind: ValueKind)
        );
    }
}
/// <summary>The completed-tick counter (<see cref="RuleFacts.Tick"/>). Stateless: every read shares
/// <see cref="Instance"/>.</summary>
public sealed class TickOperand : RuleOperand {
    /// <summary>The shared instance.</summary>
    public static readonly TickOperand Instance = new();

    private TickOperand() : base(valueKind: CellKind.Int) { }

    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(
        kind: CellKind.Int,
        value: unchecked((long)frame.Reader.Tick)
    );
}
/// <summary>A numeric aggregate over a row's cells (<see cref="RuleFacts.ReducePrefix"/>). Count is always integer
/// regardless of the row's declared kind; Max/Min/Sum preserve the row's kind. An empty row reads as zero for every
/// op.</summary>
public sealed class ReductionOperand : RuleOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The aggregated row's catalog ordinal, or <c>-1</c> when <paramref name="rowFrom"/>
    /// applies.</param>
    /// <param name="reduce">The aggregate.</param>
    /// <param name="filterOrdinal">The filter row's catalog ordinal, or <c>-1</c>.</param>
    /// <param name="domainOrdinal">The token domain row's catalog ordinal, for an arrangement rank; <c>-1</c>
    /// otherwise.</param>
    /// <param name="valueKind">Int for <see cref="StateReduceOp.Count"/>, else the aggregated row's own kind.</param>
    /// <param name="range">Optional inclusive bounds in the source row's raw numeric encoding.</param>
    /// <param name="rowFrom">The live row aggregated, or <see langword="null"/> for a fixed row.</param>
    public ReductionOperand(int rowOrdinal, StateReduceOp reduce, int filterOrdinal, int domainOrdinal, CellKind valueKind, (long Lower, long Upper)? range = null, LiveRow? rowFrom = null) : base(valueKind: valueKind) {
        DomainOrdinal = domainOrdinal;
        FilterOrdinal = filterOrdinal;
        Range = range;
        Reduce = reduce;
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
        m_addresses = OperandAddress.List(
            first: rowFrom?.Index,
            use: AddressUse.Index
        );
    }

    private readonly OperandAddress[] m_addresses;

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the token domain row's catalog ordinal, for an arrangement rank; <c>-1</c> otherwise.</summary>
    public int DomainOrdinal { get; }
    /// <summary>Gets the filter row's catalog ordinal, or <c>-1</c>.</summary>
    public int FilterOrdinal { get; }
    /// <summary>Gets the optional inclusive bounds applied to each candidate's live raw value.</summary>
    public (long Lower, long Upper)? Range { get; }
    /// <summary>Gets the aggregate.</summary>
    public StateReduceOp Reduce { get; }
    /// <summary>Gets the live row aggregated, or <see langword="null"/> for a fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <summary>Gets the aggregated row's catalog ordinal, or <c>-1</c> for a live row.</summary>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        LiveRow.CollectWholeRowReads(
            into: into,
            live: RowFrom,
            rowOrdinal: RowOrdinal
        );
        if (FilterOrdinal >= 0) {
            into.Add(item: new CellAccess(
                Key: default,
                RowOrdinal: FilterOrdinal
            ));
        }
        // An arrangement rank reads its domain row too.
        if (DomainOrdinal >= 0) {
            into.Add(item: new CellAccess(
                Key: default,
                RowOrdinal: DomainOrdinal
            ));
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (((long)((RowFrom is { } live)
        ? live.SelectionCapacity(context: context)
        : context.RowCapacity(rowOrdinal: RowOrdinal))) * RuleWork.Known(units: ((Range is null)
            ? 1L
            : 3L
        )));
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var ordinal = RowOrdinal;

        if (RowFrom is { } live) {
            if (!live.Select(each: (live.SelectsByBinding ? RuleReads.BoundOwnIndex(reader: frame.Reader) : null), index: in keys[0]).TryNamed(value: out ordinal)) {
                return Fact.Absent(kind: ValueKind);
            }
        }
        if (ordinal < 0) {
            return Fact.Finite(
                kind: ValueKind,
                value: 0L
            );
        }
        if (Reduce == StateReduceOp.ArrangementRank) {
            return Fact.Finite(
                kind: ValueKind,
                value: RuleReads.ArrangementRank(
                    domainOrdinal: DomainOrdinal,
                    reader: frame.Reader,
                    rowOrdinal: ordinal
                )
            );
        }

        return Fact.Finite(
            kind: ValueKind,
            value: RuleReads.Reduce(
                filterOrdinal: FilterOrdinal,
                frame: ref frame,
                op: Reduce,
                range: Range,
                rowOrdinal: ordinal
            )
        );
    }
}
/// <summary>A key's zero-based position among a row's cells in their order (<see cref="StateReduceOp.Position"/>), read
/// from the arena's position view (<see cref="StateArena.TryPositionOf"/>): one lookup per read, the view itself
/// derived once per row generation. A key the row does not hold reads <c>-1</c>; an address that names no cell reads
/// absent, and one whose computation faulted reads faulted.</summary>
public sealed class PositionOperand : RuleOperand, IStateAddressedOperand {
    private readonly OperandAddress[] m_addresses;

    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal, or <c>-1</c> when <paramref name="rowFrom"/> applies.</param>
    /// <param name="key">The literal key whose position is read, or the invalid default when
    /// <paramref name="keyFrom"/> applies.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/> for a literal key.</param>
    /// <param name="rowFrom">The live row, or <see langword="null"/> for a fixed row.</param>
    public PositionOperand(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, LiveRow? rowFrom = null) : base(valueKind: CellKind.Int) {
        Key = key;
        KeyFrom = keyFrom;
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
        m_addresses = OperandAddress.List(
            first: rowFrom?.Index,
            second: keyFrom,
            secondUse: AddressUse.Key,
            use: AddressUse.Index
        );
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the literal key, or the invalid default when <see cref="KeyFrom"/> applies.</summary>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the live row, or <see langword="null"/> for a fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        // A position moves when any cell of the row is added, removed or reordered, so the read spans the row.
        LiveRow.CollectWholeRowReads(
            into: into,
            live: RowFrom,
            rowOrdinal: RowOrdinal
        );

        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var next = 0;
        var ordinal = RowOrdinal;

        if (RowFrom is { } live) {
            if (!live.Select(each: (live.SelectsByBinding ? RuleReads.BoundOwnIndex(reader: frame.Reader) : null), index: in keys[next++]).TryNamed(value: out ordinal)) {
                return Fact.Absent(kind: ValueKind);
            }
        }

        var resolved = ((KeyFrom is null)
            ? RuleReads.Literal(literal: Key)
            : RuleReads.Named(key: in keys[next]));

        if (!resolved.TryNamed(value: out var key)) {
            return ((resolved.Case == FaultCase.Faulted)
                ? Fact.Faulted(kind: ValueKind)
                : Fact.Absent(kind: ValueKind));
        }

        return Fact.Finite(
            kind: ValueKind,
            value: (((ordinal >= 0) && key.IsValid && frame.Arena.TryPositionOf(
                key: key,
                position: out var position,
                rowOrdinal: ordinal
            ))
                ? position
                : -1L)
        );
    }
}
/// <summary>One value of a history ring by age (<see cref="RuleFacts.HistoryPrefix"/>).</summary>
public sealed class HistoryOperand : RuleOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The history row's catalog ordinal.</param>
    /// <param name="age">0 is the latest push; an age the ring no longer holds reads the trait's empty value. Read
    /// only when <paramref name="ageProgram"/> is <see langword="null"/>.</param>
    /// <param name="ring">The row's ring domain.</param>
    /// <param name="valueKind">The row's own cell kind.</param>
    /// <param name="ageProgram">The int program the age is computed by per evaluation, or
    /// <see langword="null"/> for a constant age. It is lowered into the enclosing program, and the age arrives as
    /// this operand's one address.</param>
    public HistoryOperand(int rowOrdinal, long age, StateDomain.Ring ring, CellKind valueKind, CompiledProgram? ageProgram = null) : base(valueKind: valueKind) {
        ArgumentNullException.ThrowIfNull(argument: ring);

        Age = age;
        AgeFrom = ((ageProgram is null)
            ? null
            : new CompiledCellRef(
                Key: default,
                Program: ageProgram,
                RowOrdinal: -1
            ));
        Ring = ring;
        RowOrdinal = rowOrdinal;
        m_addresses = OperandAddress.List(
            first: AgeFrom,
            use: AddressUse.Index
        );
    }

    private readonly OperandAddress[] m_addresses;

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the age: 0 is the latest push.</summary>
    public long Age { get; }
    /// <summary>Gets the address the age is computed through per evaluation, or <see langword="null"/> for a
    /// constant age.</summary>
    public CompiledCellRef? AgeFrom { get; }
    /// <summary>Gets the row's ring domain.</summary>
    public StateDomain.Ring Ring { get; }
    /// <summary>Gets the history row's catalog ordinal.</summary>
    public int RowOrdinal { get; }

    /// <summary>Reads the slot pushed <paramref name="age"/> pushes ago: (cursor - 1 - age) mod capacity, since the
    /// ring's cells are its slots in order; a slot never written, and an age outside 0..capacity-1, read the empty
    /// value.</summary>
    /// <param name="arena">The arena.</param>
    /// <param name="rowOrdinal">The history row's catalog ordinal.</param>
    /// <param name="ring">The row's ring domain.</param>
    /// <param name="age">The age.</param>
    /// <returns>The slot's raw value.</returns>
    public static long ReadSlot(StateArena arena, int rowOrdinal, StateDomain.Ring ring, long age) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: ring);

        var cursor = arena.HistoryCursor(rowOrdinal: rowOrdinal);

        if (
            (age < 0L) ||
            (age >= Math.Min(
            val1: cursor,
            val2: ring.Capacity
        ))
        ) {
            return ring.Empty;
        }

        return (arena.TryReadRawAt(
            position: ((int)(((cursor - 1L) - age) % ring.Capacity)),
            raw: out var value,
            rowOrdinal: rowOrdinal
        )
            ? value
            : ring.Empty
        );
    }
    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
        CompiledCellRef.CollectReference(
            into: into,
            reference: AgeFrom
        );
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var age = Age;

        // An age that names nothing selects no slot, which the ring answers with its empty value the same way an age
        // past what it holds does.
        if (AgeFrom is not null) {
            age = (keys[0].Named
                ? keys[0].Index
                : -1L);
        }

        return Fact.Finite(
            kind: ValueKind,
            value: ReadSlot(
                age: age,
                arena: frame.Arena,
                ring: Ring,
                rowOrdinal: RowOrdinal
            )
        );
    }
}
/// <summary>A phase protocol progression value (the <c>$phase:</c> channel) — the row's own generation, the same
/// value a <see cref="PhaseGuard"/> checks against it.</summary>
public sealed class PhaseOperand : RuleOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The phase row's catalog ordinal.</param>
    public PhaseOperand(int rowOrdinal) : base(valueKind: CellKind.Int) => RowOrdinal = rowOrdinal;

    /// <summary>Gets the phase row's catalog ordinal.</summary>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(
        kind: CellKind.Int,
        value: frame.Arena.PhaseSequence(rowOrdinal: RowOrdinal)
    );
}
/// <summary>A reserved channel read whose argument names a family member under the binding's own key
/// (<c>board(mask, board[$member], 1, 6)</c>, <c>physics(quiescent, pieces[$member])</c>): the channel compiled once per
/// member with that member's row in the argument, and the binding's member's read answered. A family index the sweep
/// binds that selects no member reads absent.</summary>
/// <remarks>Every member's operand is compiled from one spelling that differs only in the row, so they declare the same
/// addresses and are read with the same resolved keys. A read one member makes and the others do not reaches only the
/// bindings of that member (<see cref="CellReach.Member"/>).</remarks>
public sealed class MemberOperand : RuleOperand, ICompositeFact {
    private readonly IRuleOperand?[] m_members;
    private readonly OperandAddress[] m_addresses;

    /// <summary>Initializes the operand.</summary>
    /// <param name="members">Each family index's operand, <see langword="null"/> at a gap.</param>
    /// <param name="valueKind">The kind every member answers in.</param>
    public MemberOperand(IRuleOperand?[] members, CellKind valueKind) : base(valueKind: valueKind) {
        ArgumentNullException.ThrowIfNull(argument: members);

        m_members = members;
        m_addresses = (Array.Find(array: members, match: static member => (member is not null))?.Addresses.ToArray() ?? []);
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets each family index's operand, <see langword="null"/> at a gap.</summary>
    public IReadOnlyList<IRuleOperand?> Members => m_members;
    /// <inheritdoc/>
    public IReadOnlyList<ICompiledFact?> Parts => m_members;

    [ThreadStatic] private static ReadScratch? MemberScratch;

    private sealed class ReadScratch {
        internal readonly List<CellAccess> AllReads = [];
        internal readonly List<(int Member, int Start, int Count)> Ranges = [];
        internal readonly List<CellAccess> Shared = [];
        internal readonly HashSet<CellAccess> CurrentSet = [];
        internal readonly HashSet<CellAccess> SharedSet = [];
    }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        var scratch = (MemberScratch ?? new ReadScratch());

        MemberScratch = null;
        try {
            var allReads = scratch.AllReads;
            var ranges = scratch.Ranges;
            var shared = scratch.Shared;
            var currentSet = scratch.CurrentSet;
            var sharedSet = scratch.SharedSet;

            for (var index = 0; (index < m_members.Length); index++) {
                if (m_members[index] is not { } member) {
                    continue;
                }

                var start = allReads.Count;

                member.CollectReads(into: allReads);
                var count = (allReads.Count - start);

                ranges.Add(item: (index, start, count));
                if (ranges.Count == 1) {
                    for (var at = start; (at < (start + count)); at++) {
                        shared.Add(item: allReads[at]);
                    }
                } else {
                    currentSet.Clear();
                    for (var at = start; (at < (start + count)); at++) {
                        _ = currentSet.Add(item: allReads[at]);
                    }
                    var kept = 0;

                    for (var at = 0; (at < shared.Count); at++) {
                        var candidate = shared[at];

                        if (currentSet.Contains(item: candidate)) {
                            shared[kept++] = candidate;
                        }
                    }
                    if (kept < shared.Count) {
                        shared.RemoveRange(index: kept, count: (shared.Count - kept));
                    }
                }
            }
            // A read every member's operand makes is every binding's; with one member there is no such read, since a
            // binding of another index reads absent and nothing.
            if (ranges.Count < 2) {
                shared.Clear();
            }
            for (var at = 0; (at < shared.Count); at++) {
                var access = shared[at];

                _ = sharedSet.Add(item: access);
                into.Add(item: access);
            }
            // A read one member's operand makes is made by that member's bindings alone, at whatever cell it names: any
            // cell of the row for those bindings covers it, a keyed read's included.
            for (var rangeIndex = 0; (rangeIndex < ranges.Count); rangeIndex++) {
                var (memberIndex, start, count) = ranges[rangeIndex];

                for (var at = start; (at < (start + count)); at++) {
                    var access = allReads[at];

                    if (!sharedSet.Contains(item: access)) {
                        into.Add(item: (access with { Key = default, Member = memberIndex, Reach = CellReach.Member }));
                    }
                }
            }
        } finally {
            scratch.AllReads.Clear();
            scratch.Ranges.Clear();
            scratch.Shared.Clear();
            scratch.CurrentSet.Clear();
            scratch.SharedSet.Clear();
            MemberScratch = scratch;
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) {
        var cost = RuleWork.Zero;

        foreach (var member in m_members) {
            if (member is not null) {
                cost = RuleWork.Max(left: cost, right: member.Cost(context: context));
            }
        }

        return cost;
    }
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => ((Selected(reader: frame.Reader) is { } member)
        ? member.Read(frame: ref frame, keys: keys)
        : Fact.Absent(kind: ValueKind));
    /// <summary>Returns the operand of the member the binding's own key selects, which every read of this operand
    /// reads through, a numeric read and a text copy alike.</summary>
    /// <param name="reader">The evaluation in flight.</param>
    /// <returns>The member's operand, or <see langword="null"/> when the binding selects a gap or no member.</returns>
    public IRuleOperand? Selected(IStateReader reader) => ((RuleReads.BoundOwnIndex(reader: reader) is { } index) && (((ulong)index) < ((ulong)m_members.Length))
        ? m_members[index]
        : null);
}
/// <summary>A bounded discrete topology query over a board row (the <c>$board:</c> channel).</summary>
public sealed class BoardOperand : RuleOperand, IStateAddressedOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The board row's catalog ordinal.</param>
    /// <param name="key">The literal source cell key, or the invalid default.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="board">The compiled query.</param>
    /// <param name="targetFrom">The live destination indirection a <c>pathCost</c> or <c>jumpDistance</c> query
    /// reads every evaluation. A jump destination is an in-range integer ordinal; <see langword="null"/> selects a
    /// compile-time target.</param>
    /// <param name="boundsFrom">The value bounds of a flood or mask the rule computes while it runs, each read as an
    /// integer every evaluation; a bound it leaves out is the query's compiled one.</param>
    public BoardOperand(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, BoardQuery board, CompiledCellRef? targetFrom = null, BoardBoundsFrom boundsFrom = default) : base(valueKind: CellKind.Int) {
        ArgumentNullException.ThrowIfNull(argument: board);

        Board = board;
        BoundsFrom = boundsFrom;
        Key = key;
        KeyFrom = keyFrom;
        RowOrdinal = rowOrdinal;
        TargetFrom = targetFrom;

        var addresses = new List<OperandAddress>(capacity: 5);

        if (keyFrom is { } source) {
            addresses.Add(item: new OperandAddress(reference: source, use: AddressUse.Key));
        }

        m_lowerSlot = Slot(addresses: addresses, reference: boundsFrom.Lower);
        m_upperSlot = Slot(addresses: addresses, reference: boundsFrom.Upper);
        m_boundaryLowerSlot = Slot(addresses: addresses, reference: boundsFrom.BoundaryLower);
        m_boundaryUpperSlot = Slot(addresses: addresses, reference: boundsFrom.BoundaryUpper);
        m_addresses = [.. addresses];
    }

    private readonly OperandAddress[] m_addresses;
    private readonly int m_boundaryLowerSlot;
    private readonly int m_boundaryUpperSlot;
    private readonly int m_lowerSlot;
    private readonly int m_upperSlot;

    // A live bound's place among the resolved addresses, or -1 for a bound the query keeps.
    private static int Slot(List<OperandAddress> addresses, CompiledCellRef? reference) {
        if (reference is not { } live) {
            return -1;
        }

        addresses.Add(item: new OperandAddress(reference: live, use: AddressUse.Index));

        return (addresses.Count - 1);
    }
    // A bound read from its resolved address, or the compiled one; false when the address resolved to nothing.
    private static bool TryBound(scoped ReadOnlySpan<ResolvedKey> keys, int slot, ref long bound) {
        if (slot < 0) {
            return true;
        }
        if (!keys[slot].Named) {
            return false;
        }

        bound = keys[slot].Index;

        return true;
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the compiled query.</summary>
    public BoardQuery Board { get; }
    /// <summary>Gets the value bounds the rule computes while it runs.</summary>
    public BoardBoundsFrom BoundsFrom { get; }
    /// <summary>Gets the live destination indirection a <c>pathCost</c> or <c>jumpDistance</c> query reads. A jump
    /// destination must be an in-range integer ordinal, or this is <see langword="null"/> for a compile-time target.</summary>
    public CompiledCellRef? TargetFrom { get; }
    /// <summary>Gets the literal source cell key, or the invalid default.</summary>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
        CompiledCellRef.CollectReference(
            into: into,
            reference: TargetFrom
        );
        CompiledCellRef.CollectReference(into: into, reference: BoundsFrom.Lower);
        CompiledCellRef.CollectReference(into: into, reference: BoundsFrom.Upper);
        CompiledCellRef.CollectReference(into: into, reference: BoundsFrom.BoundaryLower);
        CompiledCellRef.CollectReference(into: into, reference: BoundsFrom.BoundaryUpper);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) =>
        Board.ReadVisits;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var reader = frame.Reader;
        var arena = frame.Arena;
        var key = ((KeyFrom is null)
            ? Key
            : keys[0].Key);
        var origin = -1;

        if (
            key.IsValid &&
            arena.Keys.TryGetName(
            key: key,
            name: out var name
        )
        ) {
            _ = Board.Topology.TryCell(
                cell: out origin,
                key: name.Value
            );
        }

        if (Board is BoardOffsetQuery offset) {
            return Fact.Finite(
                kind: CellKind.Int,
                value: (((origin >= 0) && Board.Topology.TryOffset(
                    origin,
                    offset.Dx,
                    offset.Dz,
                    out var moved
                ))
                ? moved
                : -1L)
            );
        }

        var dynamicTarget = 0;

        if (TargetFrom is { } targetFrom) {
            if (Board is BoardJumpDistanceQuery) {
                var time = frame.Time;

                if (!arena.TryReadLiveNumber(
                    key: targetFrom.Key,
                    rowOrdinal: targetFrom.RowOrdinal,
                    time: in time,
                    value: out var target
                ) || (target < 0L) || (target >= Board.Topology.CellCount)) {
                    return Fact.Finite(
                        kind: CellKind.Int,
                        value: -1L
                    );
                }
                dynamicTarget = ((int)target);
            } else {
                dynamicTarget = ((int)(RuleReads.ReadFixed(
                    key: targetFrom.Key,
                    reader: reader,
                    rowOrdinal: targetFrom.RowOrdinal
                ).Value >> FixedQ4816.FractionBitCount));
            }
        }

        BoardRanges? ranges = null;

        if (BoundsFrom.IsLive) {
            var live = Board switch {
                BoardComponentQuery component => component.Ranges,
                BoardMaskQuery mask => mask.Ranges,
                _ => default,
            };
            var lower = live.Lower;
            var upper = live.Upper;
            var boundaryLower = live.BoundaryLower;
            var boundaryUpper = live.BoundaryUpper;

            // A bound that reads nothing names no colour to flood: the query answers nothing.
            if (
                !TryBound(bound: ref lower, keys: keys, slot: m_lowerSlot) ||
                !TryBound(bound: ref upper, keys: keys, slot: m_upperSlot) ||
                !TryBound(bound: ref boundaryLower, keys: keys, slot: m_boundaryLowerSlot) ||
                !TryBound(bound: ref boundaryUpper, keys: keys, slot: m_boundaryUpperSlot)
            ) {
                return Fact.Absent(kind: CellKind.Int);
            }

            ranges = new BoardRanges(BoundaryLower: boundaryLower, BoundaryUpper: boundaryUpper, Lower: lower, Upper: upper);
        }

        using var values = reader.Scratch.Rent<long>(length: Board.ReadsWholeBoard ? Board.Topology.CellCount : 0);

        return Fact.Finite(
            kind: CellKind.Int,
            value: (ArenaBoards.TryQuery(
                arena: arena,
                dynamicTarget: dynamicTarget,
                query: Board,
                ranges: ranges,
                reason: out _,
                result: out var result,
                rowOrdinal: RowOrdinal,
                source: origin,
                values: values.Span
            )
            ? result
            : -1L)
        );
    }
}
/// <summary>The value bounds of a board flood or mask that its rule computes while it runs, each an address the
/// operand reads as an integer every evaluation; a bound left out is the one the query was compiled with.</summary>
/// <param name="Lower">The member range's live lower bound, or <see langword="null"/>.</param>
/// <param name="Upper">The member range's live upper bound, or <see langword="null"/>.</param>
/// <param name="BoundaryLower">The boundary range's live lower bound, or <see langword="null"/>.</param>
/// <param name="BoundaryUpper">The boundary range's live upper bound, or <see langword="null"/>.</param>
public readonly record struct BoardBoundsFrom(CompiledCellRef? Lower, CompiledCellRef? Upper, CompiledCellRef? BoundaryLower, CompiledCellRef? BoundaryUpper) {
    /// <summary>Gets a value indicating whether any bound is computed while the rule runs.</summary>
    public bool IsLive => ((Lower is not null) || (Upper is not null) || (BoundaryLower is not null) || (BoundaryUpper is not null));
}
/// <summary>A <see cref="RuleFacts.SymmetryPrefix"/> read: a cell's node through one symmetry-lattice map. The
/// source cell's whole part is the node; a cell holding no node reads the neutral value — <c>-1</c> for the
/// node-valued maps, 0 for orthogonal, the inner product, and the projections.</summary>
public sealed class SymmetryOperand : RuleOperand, IStateAddressedOperand {
    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The source row's catalog ordinal.</param>
    /// <param name="key">The literal source cell key, or the invalid default.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="symmetry">The lattice map applied to the source node.</param>
    /// <param name="symmetryArgument">The literal argument, when <paramref name="symmetryOtherCell"/> is
    /// <see langword="null"/>.</param>
    /// <param name="symmetryOtherCell">The cell the other node is read from live, or <see langword="null"/>.</param>
    /// <param name="valueKind">Fixed for the two projection functions, else Int.</param>
    public SymmetryOperand(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, SymmetryFunction symmetry, long symmetryArgument, CompiledCellRef? symmetryOtherCell, CellKind valueKind) : base(valueKind: valueKind) {
        Key = key;
        KeyFrom = keyFrom;
        RowOrdinal = rowOrdinal;
        Symmetry = symmetry;
        SymmetryArgument = symmetryArgument;
        SymmetryOtherCell = symmetryOtherCell;
        m_addresses = OperandAddress.List(
            first: keyFrom,
            use: AddressUse.Key
        );
    }

    private readonly OperandAddress[] m_addresses;

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the literal source cell key, or the invalid default.</summary>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }
    /// <summary>Gets the lattice map applied to the source node.</summary>
    public SymmetryFunction Symmetry { get; }
    /// <summary>Gets the literal argument, when <see cref="SymmetryOtherCell"/> is <see langword="null"/>.</summary>
    public long SymmetryArgument { get; }
    /// <summary>Gets the cell the other node is read from live, or <see langword="null"/>.</summary>
    public CompiledCellRef? SymmetryOtherCell { get; }

    // A fact's whole part as a lattice node, or -1 when it names none.
    private static int NodeOf(FixedQ4816 value) {
        var whole = (value.Value >> FixedQ4816.FractionBitCount);

        return (((whole < 0L) || (whole >= SymmetryLattice.NodeCount))
            ? -1
            : ((int)whole)
        );
    }
    private FixedQ4816 ReadFixed(IStateReader reader, CellKey key) {
        var node = NodeOf(value: RuleReads.ReadFixed(
            key: key,
            reader: reader,
            rowOrdinal: RowOrdinal
        ));
        var other = ((SymmetryOtherCell is { } otherCell)
            ? NodeOf(value: RuleReads.ReadFixed(
                key: otherCell.Key,
                reader: reader,
                rowOrdinal: otherCell.RowOrdinal
            ))
            : ((int)Math.Clamp(
                max: (SymmetryLattice.NodeCount - 1L),
                min: -1L,
                value: SymmetryArgument
            ))
        );
        var neutral = ((Symmetry is SymmetryFunction.Orthogonal or SymmetryFunction.InnerProduct or SymmetryFunction.ProjectionX or SymmetryFunction.ProjectionY)
            ? 0L
            : -1L
        );

        if (
            (node < 0) ||
            ((Symmetry is SymmetryFunction.Reflect or SymmetryFunction.Orthogonal or SymmetryFunction.InnerProduct) && (other < 0))
        ) {
            return FixedQ4816.FromInteger(value: neutral);
        }

        return Symmetry switch {
            SymmetryFunction.Ring => FixedQ4816.FromInteger(value: SymmetryLattice.Ring(node: node)),
            SymmetryFunction.Antipode => FixedQ4816.FromInteger(value: SymmetryLattice.Antipode(node: node)),
            SymmetryFunction.CanonicalRay => FixedQ4816.FromInteger(value: SymmetryLattice.CanonicalRay(node: node)),
            SymmetryFunction.Cycle => FixedQ4816.FromInteger(value: SymmetryLattice.Cycle(
            node: node,
            steps: SymmetryArgument
        )),
            SymmetryFunction.Reflect => FixedQ4816.FromInteger(value: SymmetryLattice.Reflect(
            mirror: other,
            node: node
        )),
            SymmetryFunction.Orthogonal => FixedQ4816.FromInteger(value: (SymmetryLattice.AreOrthogonal(
            first: node,
            second: other
        )
            ? 1L
            : 0L)),
            SymmetryFunction.InnerProduct => FixedQ4816.FromInteger(value: SymmetryLattice.InnerProduct(
            first: node,
            second: other
        )),
            SymmetryFunction.ProjectionX => SymmetryLattice.Project(node: node).X,
            _ => SymmetryLattice.Project(node: node).Y,
        };
    }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
        CompiledCellRef.CollectReference(into: into, reference: SymmetryOtherCell);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(
        kind: ValueKind,
        value: Fact.RawOf(
            kind: ValueKind,
            value: ReadFixed(
                key: ((KeyFrom is null)
                    ? Key
                    : keys[0].Key),
                reader: frame.Reader
            )
        )
    );
}
/// <summary>The candidate depth supplied by a search host, or zero on a live host.</summary>
public sealed class SearchPlyOperand : RuleOperand {
    /// <summary>The shared instance.</summary>
    public static readonly SearchPlyOperand Instance = new();

    private SearchPlyOperand() : base(valueKind: CellKind.Int) { }

    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(kind: CellKind.Int, value: frame.Reader.SearchPly);
}
