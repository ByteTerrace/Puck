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
        WindowMonoid.MinMax => MinMaxCodec.Width,
        WindowMonoid.Summary => SummaryCodec.Width,
        _ => SumCodec.Width,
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

        var operation = new ReadOperation(arena: arena, back: back, front: front, rowOrdinal: rowOrdinal, time: time, window: window);

        return Dispatch<ReadOperation, WindowReading>(monoid: window.Monoid, operation: ref operation);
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

        var operation = new PushOperation(arena: arena, back: back, front: front, rowOrdinal: rowOrdinal, time: time, value: value, window: window, writeCell: writeCell);

        return Dispatch<PushOperation, bool>(monoid: window.Monoid, operation: ref operation);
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

    // ---- One generic body per operation over SlidingAggregate; the window's monoid picks the instantiation ----

    // What a monoid's aggregate occupies in a row's cells, and how it reads as a WindowReading.
    private interface IWindowCodec<TAggregate> {
        static abstract int Width { get; }
        static abstract TAggregate Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time);
        static abstract bool Write(WindowCellWriter writeCell, int cellStart, TAggregate value);
        static abstract WindowReading Reading(int count, TAggregate value, long oldestTick);
    }
    private interface IWindowOperation<TResult> {
        TResult Run<TMonoid, TAggregate, TCodec>()
            where TMonoid : struct, IAggregateMonoid<long, TAggregate>
            where TCodec : struct, IWindowCodec<TAggregate>;
    }
    private static TResult Dispatch<TOperation, TResult>(WindowMonoid monoid, ref TOperation operation)
        where TOperation : struct, IWindowOperation<TResult> => monoid switch {
            WindowMonoid.Sum => operation.Run<SumMonoid<long>, long, SumCodec>(),
            WindowMonoid.Min => operation.Run<MinMonoid<long>, long, MinCodec>(),
            WindowMonoid.Max => operation.Run<MaxMonoid<long>, long, MaxCodec>(),
            WindowMonoid.MinMax => operation.Run<MinMaxMonoid<long>, MinMax<long>, MinMaxCodec>(),
            _ => operation.Run<SampleSummaryMonoid<long>, SampleSummary<long>, SummaryCodec>(),
        };

    private struct ReadOperation(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, ArenaTime time) : IWindowOperation<WindowReading> {
        public WindowReading Run<TMonoid, TAggregate, TCodec>()
            where TMonoid : struct, IAggregateMonoid<long, TAggregate>
            where TCodec : struct, IWindowCodec<TAggregate> {
            var timed = (window.Ticks > 0L);
            var header = HeaderCells(monoid: window.Monoid, timed: timed);

            if (!timed) {
                var store = new CellStore<TAggregate, TCodec>(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: time, write: null);
                var backAggregate = ((back == 0) ? TMonoid.Empty : TCodec.Read(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
                var value = SlidingAggregate.Aggregate<TMonoid, long, TAggregate, CellStore<TAggregate, TCodec>>(backAggregate: backAggregate, front: front, store: ref store);

                return TCodec.Reading(count: (front + back), oldestTick: 0L, value: value);
            }

            var timedStore = new TimedCellStore<TAggregate, TCodec>(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: time, write: null);
            var timedBack = ((back == 0)
                ? TimestampedMonoid<TMonoid, long, TAggregate>.Empty
                : ReadTimedSlot<TAggregate, TCodec>(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));
            var since = SlidingAggregate.AggregateSince<TMonoid, long, TAggregate, TimedCellStore<TAggregate, TCodec>>(
                back: back,
                backAggregate: timedBack,
                front: front,
                liveCount: out var live,
                minTickInclusive: MinLiveTick(currentTick: checked((long)time.Tick), ticks: window.Ticks),
                store: ref timedStore
            );

            return ((live == 0) ? EmptyReading(window: window) : TCodec.Reading(count: live, oldestTick: since.OldestTick, value: since.Value));
        }
    }
    // A timed push evicts the entries that have expired before it pushes, so a full window drops its oldest only when
    // every entry is still live.
    private struct PushOperation(StateArena arena, int rowOrdinal, StateDomain.Window window, int front, int back, long value, ArenaTime time, WindowCellWriter writeCell) : IWindowOperation<bool> {
        public bool Run<TMonoid, TAggregate, TCodec>()
            where TMonoid : struct, IAggregateMonoid<long, TAggregate>
            where TCodec : struct, IWindowCodec<TAggregate> {
            var timed = (window.Ticks > 0L);
            var header = HeaderCells(monoid: window.Monoid, timed: timed);
            var depthFront = front;
            var depthBack = back;

            if (!timed) {
                var store = new CellStore<TAggregate, TCodec>(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: time, write: writeCell);
                var backAggregate = ((depthBack == 0) ? TMonoid.Empty : TCodec.Read(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

                SlidingAggregate.Push<TMonoid, long, TAggregate, CellStore<TAggregate, TCodec>>(back: ref depthBack, backAggregate: ref backAggregate, front: ref depthFront, store: ref store, value: value);
                return (!store.Refused && writeCell(FrontCell, depthFront) && writeCell(BackCell, depthBack) && TCodec.Write(cellStart: BackAggregateStart, value: backAggregate, writeCell: writeCell));
            }

            var tick = checked((long)time.Tick);
            var timedStore = new TimedCellStore<TAggregate, TCodec>(arena: arena, capacity: window.Capacity, header: header, rowOrdinal: rowOrdinal, time: time, write: writeCell);
            var timedBack = ((depthBack == 0)
                ? TimestampedMonoid<TMonoid, long, TAggregate>.Empty
                : ReadTimedSlot<TAggregate, TCodec>(arena: arena, cellStart: BackAggregateStart, rowOrdinal: rowOrdinal, time: in time));

            EvictExpired<TMonoid, long, TAggregate, TimedCellStore<TAggregate, TCodec>>(back: ref depthBack, backAgg: ref timedBack, front: ref depthFront, minTick: MinLiveTick(currentTick: tick, ticks: window.Ticks), store: ref timedStore);
            SlidingAggregate.Push<TimestampedMonoid<TMonoid, long, TAggregate>, (long, long), TimestampedAggregate<TAggregate>, TimedCellStore<TAggregate, TCodec>>(back: ref depthBack, backAggregate: ref timedBack, front: ref depthFront, store: ref timedStore, value: (tick, value));
            return (!timedStore.Refused && writeCell(FrontCell, depthFront) && writeCell(BackCell, depthBack) && WriteTimedSlot<TAggregate, TCodec>(cellStart: BackAggregateStart, value: timedBack, writeCell: writeCell));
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

    // ---- Cell codecs and ISlidingAggregateStore structs ----

    // A timed slot is its aggregate's cells followed by the oldest entry's tick.
    private static TimestampedAggregate<TAggregate> ReadTimedSlot<TAggregate, TCodec>(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time)
        where TCodec : struct, IWindowCodec<TAggregate> => new(
            HasValue: true,
            OldestTick: ReadRaw(arena: arena, cell: (cellStart + TCodec.Width), rowOrdinal: rowOrdinal, time: in time),
            Value: TCodec.Read(arena: arena, cellStart: cellStart, rowOrdinal: rowOrdinal, time: in time)
        );
    private static bool WriteTimedSlot<TAggregate, TCodec>(WindowCellWriter writeCell, int cellStart, TimestampedAggregate<TAggregate> value)
        where TCodec : struct, IWindowCodec<TAggregate> =>
        (TCodec.Write(cellStart: cellStart, value: value.Value, writeCell: writeCell) && writeCell((cellStart + TCodec.Width), value.OldestTick));

    private readonly struct SumCodec : IWindowCodec<long> {
        public static int Width => 1;
        public static long Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => ReadRaw(arena: arena, cell: cellStart, rowOrdinal: rowOrdinal, time: in time);
        public static bool Write(WindowCellWriter writeCell, int cellStart, long value) => writeCell(cellStart, value);
        public static WindowReading Reading(int count, long value, long oldestTick) =>
            new(Count: count, Maximum: 0L, Minimum: 0L, OldestTick: oldestTick, Sum: value, Valid: true, Value: value);
    }
    private readonly struct MinCodec : IWindowCodec<long> {
        public static int Width => SumCodec.Width;
        public static long Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => SumCodec.Read(arena: arena, cellStart: cellStart, rowOrdinal: rowOrdinal, time: in time);
        public static bool Write(WindowCellWriter writeCell, int cellStart, long value) => SumCodec.Write(cellStart: cellStart, value: value, writeCell: writeCell);
        public static WindowReading Reading(int count, long value, long oldestTick) =>
            new(Count: count, Maximum: 0L, Minimum: value, OldestTick: oldestTick, Sum: 0L, Valid: true, Value: value);
    }
    private readonly struct MaxCodec : IWindowCodec<long> {
        public static int Width => SumCodec.Width;
        public static long Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => SumCodec.Read(arena: arena, cellStart: cellStart, rowOrdinal: rowOrdinal, time: in time);
        public static bool Write(WindowCellWriter writeCell, int cellStart, long value) => SumCodec.Write(cellStart: cellStart, value: value, writeCell: writeCell);
        public static WindowReading Reading(int count, long value, long oldestTick) =>
            new(Count: count, Maximum: value, Minimum: 0L, OldestTick: oldestTick, Sum: 0L, Valid: true, Value: value);
    }
    private readonly struct MinMaxCodec : IWindowCodec<MinMax<long>> {
        public static int Width => 2;
        public static MinMax<long> Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
            Minimum: ReadRaw(arena: arena, cell: cellStart, rowOrdinal: rowOrdinal, time: in time),
            Maximum: ReadRaw(arena: arena, cell: (cellStart + 1), rowOrdinal: rowOrdinal, time: in time)
        );
        public static bool Write(WindowCellWriter writeCell, int cellStart, MinMax<long> value) =>
            (writeCell(cellStart, value.Minimum) && writeCell((cellStart + 1), value.Maximum));
        public static WindowReading Reading(int count, MinMax<long> value, long oldestTick) =>
            new(Count: count, Maximum: value.Maximum, Minimum: value.Minimum, OldestTick: oldestTick, Sum: 0L, Valid: true, Value: value.Minimum);
    }
    private readonly struct SummaryCodec : IWindowCodec<SampleSummary<long>> {
        public static int Width => 4;
        public static SampleSummary<long> Read(StateArena arena, int rowOrdinal, int cellStart, in ArenaTime time) => new(
            Count: ReadRaw(arena: arena, cell: cellStart, rowOrdinal: rowOrdinal, time: in time),
            Sum: ReadRaw(arena: arena, cell: (cellStart + 1), rowOrdinal: rowOrdinal, time: in time),
            Minimum: ReadRaw(arena: arena, cell: (cellStart + 2), rowOrdinal: rowOrdinal, time: in time),
            Maximum: ReadRaw(arena: arena, cell: (cellStart + 3), rowOrdinal: rowOrdinal, time: in time)
        );
        public static bool Write(WindowCellWriter writeCell, int cellStart, SampleSummary<long> value) =>
            (writeCell(cellStart, value.Count) && writeCell((cellStart + 1), value.Sum) &&
             writeCell((cellStart + 2), value.Minimum) && writeCell((cellStart + 3), value.Maximum));
        public static WindowReading Reading(int count, SampleSummary<long> value, long oldestTick) =>
            new(Count: count, Maximum: value.Maximum, Minimum: value.Minimum, OldestTick: oldestTick, Sum: value.Sum, Valid: true, Value: value.Sum);
    }

    private struct CellStore<TAggregate, TCodec>(StateArena arena, int rowOrdinal, int header, int capacity, ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<TAggregate>
        where TCodec : struct, IWindowCodec<TAggregate> {
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly TAggregate Read(int index) => TCodec.Read(arena: arena, cellStart: (header + (index * TCodec.Width)), rowOrdinal: rowOrdinal, time: in time);
        public void Write(int index, TAggregate value) {
            if (!Refused && (write is not null) && !TCodec.Write(cellStart: (header + (index * TCodec.Width)), value: value, writeCell: write)) { Refused = true; }
        }
    }
    private struct TimedCellStore<TAggregate, TCodec>(StateArena arena, int rowOrdinal, int header, int capacity, ArenaTime time, WindowCellWriter? write) : ISlidingAggregateStore<TimestampedAggregate<TAggregate>>
        where TCodec : struct, IWindowCodec<TAggregate> {
        public bool Refused { get; private set; }
        public readonly int Capacity => capacity;
        public readonly TimestampedAggregate<TAggregate> Read(int index) =>
            ReadTimedSlot<TAggregate, TCodec>(arena: arena, cellStart: (header + (index * (TCodec.Width + 1))), rowOrdinal: rowOrdinal, time: in time);
        public void Write(int index, TimestampedAggregate<TAggregate> value) {
            if (!Refused && (write is not null) && !WriteTimedSlot<TAggregate, TCodec>(cellStart: (header + (index * (TCodec.Width + 1))), value: value, writeCell: write)) { Refused = true; }
        }
    }
}
