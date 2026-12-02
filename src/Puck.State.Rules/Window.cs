namespace Puck.State.Rules;

/// <summary>The work units of a sliding-window row's reads, pushes and resets, priced from its declared monoid and
/// capacity alone.</summary>
public static class WindowWork {
    /// <summary>The units one write of a window cell costs: what any state write costs.</summary>
    public const long CellWrite = RuleWorkBudget.DoorUnits;

    /// <summary>Returns the units one aggregate read costs: O(1) for an untimed window, O(log capacity) for a timed one.</summary>
    public static long Read(StateDomain.Window window) {
        var width = StateWindow.SlotWidth(monoid: window.Monoid, timed: (window.Ticks > 0L));

        if (window.Ticks <= 0L) {
            return (2L + (2L * width));
        }

        var logCap = (1 + System.Numerics.BitOperations.Log2(value: ((uint)Math.Max(val1: 1, val2: window.Capacity))));

        return (2L + (((long)width) * (2L + logCap)));
    }
    /// <summary>Returns the amortised units one push costs: header reads plus O(1) amortised slot and header writes.</summary>
    public static long Push(StateDomain.Window window) {
        var width = StateWindow.SlotWidth(monoid: window.Monoid, timed: (window.Ticks > 0L));

        return (2L + ((2L + (3L * width)) * CellWrite));
    }
    /// <summary>Returns the amortised mutation-door count of one push.</summary>
    public static long PushDoors(StateDomain.Window window) =>
        (2L + (2L * StateWindow.SlotWidth(monoid: window.Monoid, timed: (window.Ticks > 0L))));
}

/// <summary>An aggregate read from a <see cref="StateDomain.Window"/> row: <c>row</c> (for Sum/Min/Max) or
/// <c>row.count</c> / <c>row.sum</c> / <c>row.min</c> / <c>row.max</c> / <c>row.mean</c>.</summary>
public sealed class WindowOperand : RuleOperand {
    private readonly OperandAddress[] m_addresses;

    /// <summary>Initializes the operand.</summary>
    public WindowOperand(
        int rowOrdinal,
        StateDomain.Window window,
        WindowReadField field,
        CellKind rowKind,
        CellKind valueKind,
        LiveRow? rowFrom = null
    ) : base(valueKind: valueKind) {
        Field = field;
        RowFrom = rowFrom;
        RowKind = rowKind;
        RowOrdinal = rowOrdinal;
        Window = window;
        m_addresses = ((rowFrom is { } live)
            ? OperandAddress.List(first: live.Index, use: AddressUse.Index)
            : []);
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets which summary component this operand reads.</summary>
    public WindowReadField Field { get; }
    /// <summary>Gets the family member a read selects live, or <see langword="null"/> for the fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <summary>Gets the window row's declared value kind (<see cref="CellKind.Int"/> or <see cref="CellKind.Fixed"/>).</summary>
    public CellKind RowKind { get; }
    /// <summary>Gets the window row's catalog ordinal, the first member's for a live row.</summary>
    public int RowOrdinal { get; }
    /// <summary>Gets the window's declared domain.</summary>
    public StateDomain.Window Window { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        LiveRow.CollectWholeRowReads(into: into, live: RowFrom, rowOrdinal: RowOrdinal);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => WindowWork.Read(window: Window);
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var ordinal = RowOrdinal;

        if (RowFrom is { } live) {
            if (!live.Select(each: (live.SelectsByBinding ? RuleReads.BoundOwnIndex(reader: frame.Reader) : null), index: in keys[0]).TryNamed(value: out ordinal)) {
                return Fact.Absent(kind: ValueKind);
            }
        }

        var time = frame.Time;
        var reading = StateWindow.Read(arena: frame.Arena, rowOrdinal: ordinal, time: in time, window: Window);

        if (!reading.Valid) {
            return Fact.Faulted(kind: ValueKind);
        }

        return Fact.Finite(
            kind: ValueKind,
            value: StateWindow.ExtractField(field: Field, reading: in reading, rowKind: RowKind, window: Window)
        );
    }
}

/// <summary>Pushes one numeric value into a <see cref="StateDomain.Window"/> row (<c>push row = value</c>), maintaining
/// its <see cref="Puck.Maths.SlidingAggregate"/> in amortised constant time per push.</summary>
public sealed class WindowPushEffect : RuleEffect, IValueSourcedEffect {
    /// <summary>Initializes the effect.</summary>
    public WindowPushEffect(
        int rowOrdinal,
        StateDomain.Window window,
        CellKind rowKind,
        in CompiledValueSource source,
        string describe,
        LiveRow? rowFrom = null
    ) : base(describe: describe) {
        RowFrom = rowFrom;
        RowKind = rowKind;
        RowOrdinal = rowOrdinal;
        Source = source;
        Window = window;
    }

    /// <summary>Gets the family member a firing selects live, or <see langword="null"/> for the fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <summary>Gets the window row's declared value kind.</summary>
    public CellKind RowKind { get; }
    /// <summary>Gets the window row's catalog ordinal, the first member's for a live row.</summary>
    public int RowOrdinal { get; }
    /// <inheritdoc/>
    public CompiledValueSource Source { get; }
    /// <summary>Gets the window's declared domain.</summary>
    public StateDomain.Window Window { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        Source.CollectReads(into: into);
        LiveRow.CollectWholeRowReads(into: into, live: RowFrom, rowOrdinal: RowOrdinal);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        LiveRow.CollectWholeRowWrites(into: into, live: RowFrom, rowOrdinal: RowOrdinal);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) =>
        (WindowWork.Push(window: Window) + Source.Cost(context: context));
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => WindowWork.PushDoors(window: Window);
}

/// <summary>Empties a <see cref="StateDomain.Window"/> row (<c>row = 0</c>) in constant time.</summary>
public sealed class WindowResetEffect : RuleEffect {
    /// <summary>Initializes the effect.</summary>
    public WindowResetEffect(int rowOrdinal, string describe, LiveRow? rowFrom = null) : base(describe: describe) {
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
    }

    /// <summary>Gets the family member a firing selects live, or <see langword="null"/> for the fixed row.</summary>
    public LiveRow? RowFrom { get; }
    /// <summary>Gets the window row's catalog ordinal, the first member's for a live row.</summary>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        LiveRow.CollectWholeRowReads(into: into, live: RowFrom, rowOrdinal: RowOrdinal);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        LiveRow.CollectWholeRowWrites(into: into, live: RowFrom, rowOrdinal: RowOrdinal);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (2L + (2L * WindowWork.CellWrite));
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 2L;
}
