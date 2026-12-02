using Puck.Abstractions;
using Puck.Maths;

namespace Puck.State;

/// <summary>Which component of a <see cref="StateDomain.Window"/> row an operand reads.</summary>
public enum WindowReadField : byte {
    /// <summary>The primary aggregate of a single-value monoid (<see cref="WindowMonoid.Sum"/>,
    /// <see cref="WindowMonoid.Min"/> or <see cref="WindowMonoid.Max"/>).</summary>
    Default = 0,
    /// <summary>The count of live entries currently inside the window (always <see cref="CellKind.Int"/>).</summary>
    Count,
    /// <summary>The sum of live entries (<see cref="WindowMonoid.Sum"/> or <see cref="WindowMonoid.Summary"/>).</summary>
    Sum,
    /// <summary>The least live entry (<see cref="WindowMonoid.Min"/>, <see cref="WindowMonoid.MinMax"/> or
    /// <see cref="WindowMonoid.Summary"/>).</summary>
    Min,
    /// <summary>The greatest live entry (<see cref="WindowMonoid.Max"/>, <see cref="WindowMonoid.MinMax"/> or
    /// <see cref="WindowMonoid.Summary"/>).</summary>
    Max,
    /// <summary>The mean of live entries (<see cref="WindowMonoid.Summary"/>; truncated integer quotient for
    /// <see cref="CellKind.Int"/>, exact ties-to-even <see cref="FixedQ4816"/> quotient for
    /// <see cref="CellKind.Fixed"/>).</summary>
    Mean,
}

/// <summary>The pure reading of a <see cref="StateDomain.Window"/> row at a simulation tick.</summary>
/// <param name="Valid"><see langword="false"/> when the row's cells hold an inconsistent state no window write could leave.</param>
/// <param name="Count">How many live entries contribute to the summary.</param>
/// <param name="Value">The primary aggregate (sum for Sum/Summary, min for Min/MinMax, max for Max).</param>
/// <param name="Sum">The sum of live entries (valid for Sum and Summary).</param>
/// <param name="Minimum">The least live entry, or the window's empty value when <paramref name="Count"/> is zero.</param>
/// <param name="Maximum">The greatest live entry, or the window's empty value when <paramref name="Count"/> is zero.</param>
/// <param name="OldestTick">The simulation tick the oldest live entry of a timed window was pushed at; zero for an
/// untimed window or an empty one.</param>
public readonly record struct WindowReading(bool Valid, int Count, long Value, long Sum, long Minimum, long Maximum, long OldestTick = 0L);

/// <summary>Callback writing one indexed cell of a <see cref="StateDomain.Window"/> row through the caller's mutation
/// door; returns <see langword="false"/> if the write was refused.</summary>
public delegate bool WindowCellWriter(int cell, long value);

/// <summary>
/// The one home of a <see cref="StateDomain.Window"/> row's arena-backed storage and its operations over
/// <see cref="Puck.Maths.SlidingAggregate"/>.
/// </summary>
/// <remarks>
/// <para>Every piece of working state — the front stack depth (cell 0), back stack depth (cell 1), the back stack's
/// running aggregate (cells <c>2 .. 2 + SlotWidth - 1</c>) and all <c>Capacity</c> two-stack slots (cells
/// <c>HeaderCells .. CellCount - 1</c>) — lives in indexed cells of the row's own arena storage. Undo, hashing,
/// snapshots, checkpoints, scoped live replay and disclosure therefore cover every window row automatically.</para>
/// <para>Every push, pop and read delegates directly to <see cref="Puck.Maths.SlidingAggregate"/> through a zero-overhead
/// <see cref="ISlidingAggregateStore{TAggregate}"/> struct over the arena, so the engine keeps a single implementation
/// of the two-stack algorithm.</para>
/// </remarks>
public static class StateWindow {
    /// <summary>The cell holding the front stack's entry count.</summary>
    public const int FrontCell = 0;
    /// <summary>The cell holding the back stack's entry count.</summary>
    public const int BackCell = 1;
    /// <summary>The first cell of the back stack's running aggregate.</summary>
    public const int BackAggregateStart = 2;

    /// <summary>Returns how many 64-bit cells one aggregate value of <paramref name="monoid"/> occupies.</summary>
    public static int AggregateWidth(WindowMonoid monoid) => monoid switch {
        WindowMonoid.Sum or WindowMonoid.Min or WindowMonoid.Max => 1,
        WindowMonoid.MinMax => 2,
        WindowMonoid.Summary => 4,
        _ => 1,
    };
    /// <summary>Returns how many 64-bit cells one two-stack slot occupies (including the timestamp cell when
    /// <paramref name="timed"/> is <see langword="true"/>).</summary>
    public static int SlotWidth(WindowMonoid monoid, bool timed) => (AggregateWidth(monoid: monoid) + (timed ? 1 : 0));
    /// <summary>Returns how many header cells precede slot 0.</summary>
    public static int HeaderCells(WindowMonoid monoid, bool timed) => (BackAggregateStart + SlotWidth(monoid: monoid, timed: timed));
    /// <summary>Returns the total indexed arena cells a window of these parameters spans.</summary>
    public static int CellCount(int capacity, WindowMonoid monoid, bool timed) =>
        (HeaderCells(monoid: monoid, timed: timed) + (capacity * SlotWidth(monoid: monoid, timed: timed)));
    /// <summary>Returns the largest capacity that fits within <see cref="StateCapacity.MaxCellsPerRow"/>.</summary>
    public static int MaxCapacity(WindowMonoid monoid, bool timed) {
        var stride = SlotWidth(monoid: monoid, timed: timed);

        return (((StateCapacity.MaxCellsPerRow - BackAggregateStart) / stride) - 1);
    }
    /// <summary>Returns the interned key of one window cell.</summary>
    public static CellKey KeyOf(StateArena arena, int cell) {
        ArgumentNullException.ThrowIfNull(argument: arena);

        return arena.Catalog.IndexKey(position: cell);
    }
    /// <summary>Returns the inclusive earliest simulation tick that remains live at <paramref name="currentTick"/> for
    /// a tick-span of <paramref name="ticks"/> ticks (positive).</summary>
    public static long MinLiveTick(long currentTick, long ticks) => (currentTick - (ticks - 1L));

    /// <summary>Validates that <paramref name="row"/> is a well-formed <see cref="StateDomain.Window"/> row.</summary>
    public static bool TryValidate(StateRow row, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (row.EffectiveDomain is not StateDomain.Window window) {
            reason = "the row does not declare a window domain";
            return false;
        }
        if (row.Kind is not (CellKind.Int or CellKind.Fixed)) {
            reason = "a window aggregates over an Int or Fixed row";
            return false;
        }
        if (!Enum.IsDefined(value: window.Monoid)) {
            reason = $"window monoid '{window.Monoid}' is not a defined WindowMonoid";
            return false;
        }
        if (window.Ticks < 0L) {
            reason = $"window ticks {window.Ticks} must be non-negative (0 for an entry window, positive for a tick span)";
            return false;
        }

        var timed = (window.Ticks > 0L);
        var maxCapacity = MaxCapacity(monoid: window.Monoid, timed: timed);

        if ((window.Capacity < 1) || (window.Capacity > maxCapacity)) {
            reason = $"window capacity {window.Capacity} must be between 1 and {maxCapacity} for monoid={window.Monoid}{(timed ? " (timed)" : string.Empty)}";
            return false;
        }
        if (row.Capacity is not null) {
            reason = "a window's capacity lives on its domain, not the row's own 'capacity' member";
            return false;
        }
        if (
            (row.Min is not null) || (row.Max is not null) || row.Evicts || (row.Advance is not null) ||
            (row.Dynamics is not null) || (row.Cycle is not null) || row.IsDraw || (row.Phase is not null) ||
            (row.ValuesFrom is not null) || (row.Inverse is not null) || (row.Knowledge is not null) ||
            (row.Enum is not null) || row.HostOwned || row.CellVisibility
        ) {
            reason = "a window admits no envelope, eviction, time, draw, phase, value-typing, knowledge, enum or per-cell visibility trait: its cells are the engine's sliding aggregate";
            return false;
        }

        var cells = CellCount(capacity: window.Capacity, monoid: window.Monoid, timed: timed);

        foreach (var cell in (row.Cells ?? [])) {
            if (!CanonicalDecimal.TryParse(text: cell.Key.Value, value: out var index) || (((ulong)index) >= ((ulong)cells))) {
                reason = $"cell '{cell.Key.Value}' is not one of the window's {cells} aggregate cells";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Resolves an authored cell-read key on a <see cref="StateDomain.Window"/> row to its
    /// <see cref="WindowReadField"/> and result <see cref="CellKind"/>.</summary>
    public static bool TryResolveField(
        StateDomain.Window window,
        CellKind rowKind,
        string? key,
        out WindowReadField field,
        out CellKind valueKind,
        out string reason
    ) {
        ArgumentNullException.ThrowIfNull(argument: window);

        reason = string.Empty;

        if ((key is null) || string.Equals(a: key, b: StateRow.SlotKey.Value, comparisonType: StringComparison.Ordinal)) {
            if (window.Monoid is WindowMonoid.Sum or WindowMonoid.Min or WindowMonoid.Max) {
                field = WindowReadField.Default;
                valueKind = rowKind;
                return true;
            }

            field = WindowReadField.Default;
            valueKind = rowKind;
            reason = ((window.Monoid == WindowMonoid.MinMax)
                ? "a MinMax window carries no single aggregate; read '.min', '.max' or '.count'"
                : "a Summary window carries no single aggregate; read '.count', '.sum', '.min', '.max' or '.mean'"
            );
            return false;
        }

        switch (key) {
            case "value":
                if (window.Monoid is WindowMonoid.Sum or WindowMonoid.Min or WindowMonoid.Max) {
                    field = WindowReadField.Default;
                    valueKind = rowKind;
                    return true;
                }
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"monoid={window.Monoid} has no '.value' field; name a summary component instead";
                return false;
            case "count":
                field = WindowReadField.Count;
                valueKind = CellKind.Int;
                return true;
            case "sum":
                if (window.Monoid is WindowMonoid.Sum or WindowMonoid.Summary) {
                    field = WindowReadField.Sum;
                    valueKind = rowKind;
                    return true;
                }
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"monoid={window.Monoid} does not track a sum (use monoid=Sum or monoid=Summary)";
                return false;
            case "min":
            case "minimum":
                if (window.Monoid is WindowMonoid.Min or WindowMonoid.MinMax or WindowMonoid.Summary) {
                    field = WindowReadField.Min;
                    valueKind = rowKind;
                    return true;
                }
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"monoid={window.Monoid} does not track a minimum (use monoid=Min, MinMax or Summary)";
                return false;
            case "max":
            case "maximum":
                if (window.Monoid is WindowMonoid.Max or WindowMonoid.MinMax or WindowMonoid.Summary) {
                    field = WindowReadField.Max;
                    valueKind = rowKind;
                    return true;
                }
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"monoid={window.Monoid} does not track a maximum (use monoid=Max, MinMax or Summary)";
                return false;
            case "mean":
                if (window.Monoid == WindowMonoid.Summary) {
                    field = WindowReadField.Mean;
                    valueKind = rowKind;
                    return true;
                }
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"monoid={window.Monoid} does not track a mean (use monoid=Summary)";
                return false;
            default:
                field = WindowReadField.Default;
                valueKind = rowKind;
                reason = $"unknown window field '{key}' — expected '.count', '.value', '.sum', '.min', '.max' or '.mean'";
                return false;
        }
    }

    /// <summary>Extracts one numeric field from a <see cref="WindowReading"/>.</summary>
    public static long ExtractField(in WindowReading reading, WindowReadField field, CellKind rowKind, StateDomain.Window window) => field switch {
        WindowReadField.Count => reading.Count,
        WindowReadField.Sum => ((reading.Count == 0) ? 0L : reading.Sum),
        WindowReadField.Min => ((reading.Count == 0) ? window.Empty : reading.Minimum),
        WindowReadField.Max => ((reading.Count == 0) ? window.Empty : reading.Maximum),
        WindowReadField.Mean => ComputeMean(count: reading.Count, rowKind: rowKind, sum: reading.Sum),
        _ => ((reading.Count == 0)
            ? ((window.Monoid == WindowMonoid.Sum) ? 0L : window.Empty)
            : reading.Value),
    };

    /// <summary>Returns the simulation tick at which a timed window's live read next changes with nothing pushed: the
    /// tick its oldest live entry leaves the window.</summary>
    /// <param name="arena">The arena holding the row.</param>
    /// <param name="rowOrdinal">The window row's catalog ordinal.</param>
    /// <param name="window">The row's window domain; its <see cref="StateDomain.Window.Ticks"/> is positive.</param>
    /// <param name="time">The clocks the row is read at.</param>
    /// <returns>The tick, after <paramref name="time"/>'s; <see langword="null"/> when no entry is live, so the read
    /// never moves by itself.</returns>
    public static long? NextExpiry(StateArena arena, int rowOrdinal, StateDomain.Window window, in ArenaTime time) {
        var reading = Read(arena: arena, rowOrdinal: rowOrdinal, time: in time, window: window);

        // An entry pushed at tick t is live while t >= MinLiveTick(current), that is through tick t + Ticks - 1.
        return ((reading.Valid && (reading.Count > 0)) ? checked(reading.OldestTick + window.Ticks) : null);
    }

    /// <summary>Reads the window's aggregate at <paramref name="time"/> without mutating the arena.</summary>
    public static WindowReading Read(StateArena arena, int rowOrdinal, StateDomain.Window window, in ArenaTime time) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: window);

        if (!TryReadHeader(arena: arena, back: out var back, capacity: window.Capacity, front: out var front, rowOrdinal: rowOrdinal, time: in time)) {
            return new WindowReading(Count: 0, Maximum: 0L, Minimum: 0L, Sum: 0L, Valid: false, Value: 0L);
        }
        if ((front + back) == 0) {
            return EmptyReading(window: window);
        }

        var timed = (window.Ticks > 0L);

        if (!timed) {
            return ReadUntimed(arena: arena, back: back, front: front, rowOrdinal: rowOrdinal, time: in time, window: window);
        }

        var minTick = MinLiveTick(currentTick: checked((long)time.Tick), ticks: window.Ticks);

        return ReadTimed(arena: arena, back: back, front: front, minTick: minTick, rowOrdinal: rowOrdinal, time: in time, window: window);
    }

    /// <summary>Pushes <paramref name="value"/> into the window at <paramref name="time"/> through
    /// <paramref name="writeCell"/>, evicting expired entries first when timed and the oldest entry when full.</summary>
    /// <returns><see langword="true"/> when every cell write succeeded; <see langword="false"/> if the table was
    /// inconsistent (<paramref name="consistent"/> is <see langword="false"/>) or <paramref name="writeCell"/> refused.</returns>
    public static bool TryPush(
        StateArena arena,
        int rowOrdinal,
        StateDomain.Window window,
        long value,
        in ArenaTime time,
        WindowCellWriter writeCell,
        out bool consistent
    ) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: window);
        ArgumentNullException.ThrowIfNull(argument: writeCell);

        if (!TryReadHeader(arena: arena, back: out var back, capacity: window.Capacity, front: out var front, rowOrdinal: rowOrdinal, time: in time)) {
            consistent = false;
            return false;
        }

        consistent = true;
        var timed = (window.Ticks > 0L);

        return (timed
            ? PushTimed(arena: arena, back: back, front: front, rowOrdinal: rowOrdinal, time: in time, value: value, window: window, writeCell: writeCell)
            : PushUntimed(arena: arena, back: back, front: front, rowOrdinal: rowOrdinal, time: in time, value: value, window: window, writeCell: writeCell)
        );
    }

    /// <summary>Empties a window row by resetting its stack depths to zero; returns <see langword="false"/> only if
    /// <paramref name="writeCell"/> refuses.</summary>
    public static bool TryReset(StateArena arena, int rowOrdinal, in ArenaTime time, WindowCellWriter writeCell, out bool moved) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: writeCell);

        var front = ReadRaw(arena: arena, cell: FrontCell, rowOrdinal: rowOrdinal, time: in time);
        var back = ReadRaw(arena: arena, cell: BackCell, rowOrdinal: rowOrdinal, time: in time);

        if ((front == 0L) && (back == 0L)) {
            moved = false;
            return true;
        }

        moved = true;
        return (writeCell(cell: FrontCell, value: 0L) && writeCell(cell: BackCell, value: 0L));
    }

    private static long ComputeMean(int count, CellKind rowKind, long sum) {
        if (count <= 0) {
            return 0L;
        }
        if (rowKind == CellKind.Fixed) {
            return (FixedQ4816.FromRawBits(value: sum) / FixedQ4816.FromInteger(value: count)).Value;
        }

        return (sum / count);
    }
    private static WindowReading EmptyReading(StateDomain.Window window) => new(
        Count: 0,
        Maximum: window.Empty,
        Minimum: window.Empty,
        Sum: 0L,
        Valid: true,
        Value: ((window.Monoid == WindowMonoid.Sum) ? 0L : window.Empty)
    );
    private static bool TryReadHeader(StateArena arena, int rowOrdinal, int capacity, in ArenaTime time, out int front, out int back) {
        var rawFront = ReadRaw(arena: arena, cell: FrontCell, rowOrdinal: rowOrdinal, time: in time);
        var rawBack = ReadRaw(arena: arena, cell: BackCell, rowOrdinal: rowOrdinal, time: in time);

        if ((rawFront < 0L) || (rawBack < 0L) || (rawFront > capacity) || (rawBack > capacity) || ((rawFront + rawBack) > capacity)) {
            front = 0;
            back = 0;
            return false;
        }

        front = ((int)rawFront);
        back = ((int)rawBack);
        return true;
    }
    private static long ReadRaw(StateArena arena, int rowOrdinal, int cell, in ArenaTime time) =>
        (arena.TryReadLiveNumber(key: arena.Catalog.IndexKey(position: cell), rowOrdinal: rowOrdinal, time: in time, value: out var value)
            ? value
            : 0L);

    // ---- Untimed reads & pushes (delegate directly to Puck.Maths.SlidingAggregate) ----

    private static WindowReading ReadUntimed(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, in ArenaTime time) {
        var count = (front + back);

        switch (window.Monoid) {
            case WindowMonoid.Sum: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: HeaderCells(window.Monoid, false), rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? SumMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                    var sum = SlidingAggregate.Aggregate<SumMonoid<long>, long, long, ScalarStore>(backAggregate: backAgg, front: front, store: ref store);

                    return new(Count: count, Maximum: 0L, Minimum: 0L, Sum: sum, Valid: true, Value: sum);
                }
            case WindowMonoid.Min: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: HeaderCells(window.Monoid, false), rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? MinMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                    var min = SlidingAggregate.Aggregate<MinMonoid<long>, long, long, ScalarStore>(backAggregate: backAgg, front: front, store: ref store);

                    return new(Count: count, Maximum: 0L, Minimum: min, Sum: 0L, Valid: true, Value: min);
                }
            case WindowMonoid.Max: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: HeaderCells(window.Monoid, false), rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? MaxMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                    var max = SlidingAggregate.Aggregate<MaxMonoid<long>, long, long, ScalarStore>(backAggregate: backAgg, front: front, store: ref store);

                    return new(Count: count, Maximum: max, Minimum: 0L, Sum: 0L, Valid: true, Value: max);
                }
            case WindowMonoid.MinMax: {
                    var store = new MinMaxStore(arena: arena, capacity: window.Capacity, header: HeaderCells(window.Monoid, false), rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? MinMaxMonoid<long>.Empty : ReadMinMax(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                    var pair = SlidingAggregate.Aggregate<MinMaxMonoid<long>, long, MinMax<long>, MinMaxStore>(backAggregate: backAgg, front: front, store: ref store);

                    return new(Count: count, Maximum: pair.Maximum, Minimum: pair.Minimum, Sum: 0L, Valid: true, Value: pair.Minimum);
                }
            default: {
                    var store = new SummaryStore(arena: arena, capacity: window.Capacity, header: HeaderCells(window.Monoid, false), rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? SampleSummaryMonoid<long>.Empty : ReadSummary(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                    var summary = SlidingAggregate.Aggregate<SampleSummaryMonoid<long>, long, SampleSummary<long>, SummaryStore>(backAggregate: backAgg, front: front, store: ref store);

                    return new(Count: ((int)summary.Count), Maximum: summary.Maximum, Minimum: summary.Minimum, Sum: summary.Sum, Valid: true, Value: summary.Sum);
                }
        }
    }

    private static bool PushUntimed(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, long value, in ArenaTime time, WindowCellWriter writeCell) {
        var header = HeaderCells(monoid: window.Monoid, timed: false);

        switch (window.Monoid) {
            case WindowMonoid.Sum: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? SumMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                    SlidingAggregate.Push<SumMonoid<long>, long, long, ScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: value);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && writeCell(BackAggregateStart, backAgg));
                }
            case WindowMonoid.Min: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? MinMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                    SlidingAggregate.Push<MinMonoid<long>, long, long, ScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: value);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && writeCell(BackAggregateStart, backAgg));
                }
            case WindowMonoid.Max: {
                    var store = new ScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? MaxMonoid<long>.Empty : ReadRaw(arena: arena, cell: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                    SlidingAggregate.Push<MaxMonoid<long>, long, long, ScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: value);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && writeCell(BackAggregateStart, backAgg));
                }
            case WindowMonoid.MinMax: {
                    var store = new MinMaxStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? MinMaxMonoid<long>.Empty : ReadMinMax(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                    SlidingAggregate.Push<MinMaxMonoid<long>, long, MinMax<long>, MinMaxStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: value);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteMinMax(writeCell, BackAggregateStart, backAgg));
                }
            default: {
                    var store = new SummaryStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? SampleSummaryMonoid<long>.Empty : ReadSummary(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                    SlidingAggregate.Push<SampleSummaryMonoid<long>, long, SampleSummary<long>, SummaryStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: value);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteSummary(writeCell, BackAggregateStart, backAgg));
                }
        }
    }

    // ---- Timed reads & pushes (delegate directly to Puck.Maths.SlidingAggregate + TimestampedMonoid) ----

    private static WindowReading ReadTimed(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, long minTick, in ArenaTime time) {
        var header = HeaderCells(monoid: window.Monoid, timed: true);

        switch (window.Monoid) {
            case WindowMonoid.Sum: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? TimestampedMonoid<SumMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));
                    var res = SlidingAggregate.AggregateSince<SumMonoid<long>, long, long, TimedScalarStore>(back: back, backAggregate: backAgg, front: front, liveCount: out var live, minTickInclusive: minTick, store: ref store);

                    return ((live == 0) ? EmptyReading(window) : new(Count: live, OldestTick: res.OldestTick,Maximum: 0L, Minimum: 0L, Sum: res.Value, Valid: true, Value: res.Value));
                }
            case WindowMonoid.Min: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MinMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));
                    var res = SlidingAggregate.AggregateSince<MinMonoid<long>, long, long, TimedScalarStore>(back: back, backAggregate: backAgg, front: front, liveCount: out var live, minTickInclusive: minTick, store: ref store);

                    return ((live == 0) ? EmptyReading(window) : new(Count: live, OldestTick: res.OldestTick,Maximum: 0L, Minimum: res.Value, Sum: 0L, Valid: true, Value: res.Value));
                }
            case WindowMonoid.Max: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MaxMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));
                    var res = SlidingAggregate.AggregateSince<MaxMonoid<long>, long, long, TimedScalarStore>(back: back, backAggregate: backAgg, front: front, liveCount: out var live, minTickInclusive: minTick, store: ref store);

                    return ((live == 0) ? EmptyReading(window) : new(Count: live, OldestTick: res.OldestTick,Maximum: res.Value, Minimum: 0L, Sum: 0L, Valid: true, Value: res.Value));
                }
            case WindowMonoid.MinMax: {
                    var store = new TimedMinMaxStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MinMaxMonoid<long>, long, MinMax<long>>.Empty : ReadTimedMinMax(arena, rowOrdinal, BackAggregateStart, in time));
                    var res = SlidingAggregate.AggregateSince<MinMaxMonoid<long>, long, MinMax<long>, TimedMinMaxStore>(back: back, backAggregate: backAgg, front: front, liveCount: out var live, minTickInclusive: minTick, store: ref store);

                    return ((live == 0) ? EmptyReading(window) : new(Count: live, OldestTick: res.OldestTick,Maximum: res.Value.Maximum, Minimum: res.Value.Minimum, Sum: 0L, Valid: true, Value: res.Value.Minimum));
                }
            default: {
                    var store = new TimedSummaryStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: null);
                    var backAgg = ((back == 0) ? TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>.Empty : ReadTimedSummary(arena, rowOrdinal, BackAggregateStart, in time));
                    var res = SlidingAggregate.AggregateSince<SampleSummaryMonoid<long>, long, SampleSummary<long>, TimedSummaryStore>(back: back, backAggregate: backAgg, front: front, liveCount: out var live, minTickInclusive: minTick, store: ref store);

                    return ((live == 0) ? EmptyReading(window) : new(Count: live, OldestTick: res.OldestTick,Maximum: res.Value.Maximum, Minimum: res.Value.Minimum, Sum: res.Value.Sum, Valid: true, Value: res.Value.Sum));
                }
        }
    }

    private static void EvictExpired<TMonoid, TValue, TAggregate, TStore>(
        ref TStore store,
        ref int front,
        ref int back,
        ref TimestampedAggregate<TAggregate> backAgg,
        long minTick
    )
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate>
        where TStore : struct, ISlidingAggregateStore<TimestampedAggregate<TAggregate>> {
        while ((front + back) > 0) {
            var oldestTick = ((front > 0) ? store.Read(index: (front - 1)).OldestTick : backAgg.OldestTick);

            if (oldestTick >= minTick) {
                break;
            }

            _ = SlidingAggregate.TryPop<TimestampedMonoid<TMonoid, TValue, TAggregate>, (long, TValue), TimestampedAggregate<TAggregate>, TStore>(
                back: ref back,
                backAggregate: ref backAgg,
                front: ref front,
                store: ref store
            );
        }
    }

    private static bool PushTimed(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, long value, in ArenaTime time, WindowCellWriter writeCell) {
        var header = HeaderCells(monoid: window.Monoid, timed: true);
        var minTick = MinLiveTick(currentTick: checked((long)time.Tick), ticks: window.Ticks);
        var entry = (checked((long)time.Tick), value);

        switch (window.Monoid) {
            case WindowMonoid.Sum: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? TimestampedMonoid<SumMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));

                    EvictExpired<SumMonoid<long>, long, long, TimedScalarStore>(back: ref back, backAgg: ref backAgg, front: ref front, minTick: minTick, store: ref store);
                    SlidingAggregate.Push<TimestampedMonoid<SumMonoid<long>, long, long>, (long, long), TimestampedAggregate<long>, TimedScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: entry);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteTimedScalar(writeCell, BackAggregateStart, backAgg));
                }
            case WindowMonoid.Min: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MinMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));

                    EvictExpired<MinMonoid<long>, long, long, TimedScalarStore>(back: ref back, backAgg: ref backAgg, front: ref front, minTick: minTick, store: ref store);
                    SlidingAggregate.Push<TimestampedMonoid<MinMonoid<long>, long, long>, (long, long), TimestampedAggregate<long>, TimedScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: entry);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteTimedScalar(writeCell, BackAggregateStart, backAgg));
                }
            case WindowMonoid.Max: {
                    var store = new TimedScalarStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MaxMonoid<long>, long, long>.Empty : ReadTimedScalar(arena, rowOrdinal, BackAggregateStart, in time));

                    EvictExpired<MaxMonoid<long>, long, long, TimedScalarStore>(back: ref back, backAgg: ref backAgg, front: ref front, minTick: minTick, store: ref store);
                    SlidingAggregate.Push<TimestampedMonoid<MaxMonoid<long>, long, long>, (long, long), TimestampedAggregate<long>, TimedScalarStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: entry);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteTimedScalar(writeCell, BackAggregateStart, backAgg));
                }
            case WindowMonoid.MinMax: {
                    var store = new TimedMinMaxStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? TimestampedMonoid<MinMaxMonoid<long>, long, MinMax<long>>.Empty : ReadTimedMinMax(arena, rowOrdinal, BackAggregateStart, in time));

                    EvictExpired<MinMaxMonoid<long>, long, MinMax<long>, TimedMinMaxStore>(back: ref back, backAgg: ref backAgg, front: ref front, minTick: minTick, store: ref store);
                    SlidingAggregate.Push<TimestampedMonoid<MinMaxMonoid<long>, long, MinMax<long>>, (long, long), TimestampedAggregate<MinMax<long>>, TimedMinMaxStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: entry);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteTimedMinMax(writeCell, BackAggregateStart, backAgg));
                }
            default: {
                    var store = new TimedSummaryStore(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: in time, write: writeCell);
                    var backAgg = ((back == 0) ? TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>.Empty : ReadTimedSummary(arena, rowOrdinal, BackAggregateStart, in time));

                    EvictExpired<SampleSummaryMonoid<long>, long, SampleSummary<long>, TimedSummaryStore>(back: ref back, backAgg: ref backAgg, front: ref front, minTick: minTick, store: ref store);
                    SlidingAggregate.Push<TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>, (long, long), TimestampedAggregate<SampleSummary<long>>, TimedSummaryStore>(back: ref back, backAggregate: ref backAgg, front: ref front, store: ref store, value: entry);
                    return (!store.Refused && writeCell(FrontCell, front) && writeCell(BackCell, back) && WriteTimedSummary(writeCell, BackAggregateStart, backAgg));
                }
        }
    }

    // ---- Cell codecs and ISlidingAggregateStore structs ----

    private static MinMax<long> ReadMinMax(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
        Minimum: ReadRaw(arena, rowOrdinal, cellStart, in time),
        Maximum: ReadRaw(arena, rowOrdinal, (cellStart + 1), in time)
    );
    private static bool WriteMinMax(WindowCellWriter writeCell, int cellStart, MinMax<long> value) =>
        (writeCell(cellStart, value.Minimum) && writeCell((cellStart + 1), value.Maximum));

    private static SampleSummary<long> ReadSummary(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
        Count: ReadRaw(arena, rowOrdinal, cellStart, in time),
        Sum: ReadRaw(arena, rowOrdinal, (cellStart + 1), in time),
        Minimum: ReadRaw(arena, rowOrdinal, (cellStart + 2), in time),
        Maximum: ReadRaw(arena, rowOrdinal, (cellStart + 3), in time)
    );
    private static bool WriteSummary(WindowCellWriter writeCell, int cellStart, SampleSummary<long> value) =>
        (writeCell(cellStart, value.Count) && writeCell((cellStart + 1), value.Sum) &&
         writeCell((cellStart + 2), value.Minimum) && writeCell((cellStart + 3), value.Maximum));

    private static TimestampedAggregate<long> ReadTimedScalar(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
        HasValue: true,
        OldestTick: ReadRaw(arena, rowOrdinal, (cellStart + 1), in time),
        Value: ReadRaw(arena, rowOrdinal, cellStart, in time)
    );
    private static bool WriteTimedScalar(WindowCellWriter writeCell, int cellStart, TimestampedAggregate<long> value) =>
        (writeCell(cellStart, value.Value) && writeCell((cellStart + 1), value.OldestTick));

    private static TimestampedAggregate<MinMax<long>> ReadTimedMinMax(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
        HasValue: true,
        OldestTick: ReadRaw(arena, rowOrdinal, (cellStart + 2), in time),
        Value: ReadMinMax(arena, rowOrdinal, cellStart, in time)
    );
    private static bool WriteTimedMinMax(WindowCellWriter writeCell, int cellStart, TimestampedAggregate<MinMax<long>> value) =>
        (WriteMinMax(writeCell, cellStart, value.Value) && writeCell((cellStart + 2), value.OldestTick));

    private static TimestampedAggregate<SampleSummary<long>> ReadTimedSummary(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
        HasValue: true,
        OldestTick: ReadRaw(arena, rowOrdinal, (cellStart + 4), in time),
        Value: ReadSummary(arena, rowOrdinal, cellStart, in time)
    );
    private static bool WriteTimedSummary(WindowCellWriter writeCell, int cellStart, TimestampedAggregate<SampleSummary<long>> value) =>
        (WriteSummary(writeCell, cellStart, value.Value) && writeCell((cellStart + 4), value.OldestTick));

    private struct ScalarStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<long> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly long Read(int index) => ReadRaw(arena, rowOrdinal, (header + index), in m_time);
        public void Write(int index, long value) {
            if (!Refused && (write is not null) && !write((header + index), value)) { Refused = true; }
        }
    }
    private struct MinMaxStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<MinMax<long>> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly MinMax<long> Read(int index) => ReadMinMax(arena, rowOrdinal, (header + (index * 2)), in m_time);
        public void Write(int index, MinMax<long> value) {
            if (!Refused && (write is not null) && !WriteMinMax(write, (header + (index * 2)), value)) { Refused = true; }
        }
    }
    private struct SummaryStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<SampleSummary<long>> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly SampleSummary<long> Read(int index) => ReadSummary(arena, rowOrdinal, (header + (index * 4)), in m_time);
        public void Write(int index, SampleSummary<long> value) {
            if (!Refused && (write is not null) && !WriteSummary(write, (header + (index * 4)), value)) { Refused = true; }
        }
    }
    private struct TimedScalarStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<TimestampedAggregate<long>> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly TimestampedAggregate<long> Read(int index) => ReadTimedScalar(arena, rowOrdinal, (header + (index * 2)), in m_time);
        public void Write(int index, TimestampedAggregate<long> value) {
            if (!Refused && (write is not null) && !WriteTimedScalar(write, (header + (index * 2)), value)) { Refused = true; }
        }
    }
    private struct TimedMinMaxStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<TimestampedAggregate<MinMax<long>>> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly TimestampedAggregate<MinMax<long>> Read(int index) => ReadTimedMinMax(arena, rowOrdinal, (header + (index * 3)), in m_time);
        public void Write(int index, TimestampedAggregate<MinMax<long>> value) {
            if (!Refused && (write is not null) && !WriteTimedMinMax(write, (header + (index * 3)), value)) { Refused = true; }
        }
    }
    private struct TimedSummaryStore(StateArena arena, int rowOrdinal, int header, int capacity, in ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<TimestampedAggregate<SampleSummary<long>>> {
        private readonly ArenaTime m_time = time;
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly TimestampedAggregate<SampleSummary<long>> Read(int index) => ReadTimedSummary(arena, rowOrdinal, (header + (index * 5)), in m_time);
        public void Write(int index, TimestampedAggregate<SampleSummary<long>> value) {
            if (!Refused && (write is not null) && !WriteTimedSummary(write, (header + (index * 5)), value)) { Refused = true; }
        }
    }
}
