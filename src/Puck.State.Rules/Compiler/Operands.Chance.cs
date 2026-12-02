using System.Buffers;
using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>The query an <c>$odds:</c> or <c>$bagOdds:</c> channel asks of an exact
/// <see cref="GeneratingFunction"/>.</summary>
public enum OddsQuery : byte {
    /// <summary>Exact integer outcome count at <c>target</c> (<c>Int</c>).</summary>
    Count,
    /// <summary>Exact integer outcome count at or above <c>target</c> (<c>Int</c>).</summary>
    AtLeast,
    /// <summary>Exact integer outcome count at or below <c>target</c> (<c>Int</c>).</summary>
    AtMost,
    /// <summary>Exact integer total weight across all outcomes (<c>Int</c>, no target).</summary>
    Total,
    /// <summary>Exact probability <c>CountAt(target) / TotalWeight</c> rounded once to Q48.16 (<c>Fixed</c>).</summary>
    Probability,
    /// <summary>Exact tail probability <c>CountAtLeast(target) / TotalWeight</c> rounded once to Q48.16 (<c>Fixed</c>).</summary>
    ProbabilityAtLeast,
    /// <summary>Exact cumulative probability <c>CountAtMost(target) / TotalWeight</c> rounded once to Q48.16 (<c>Fixed</c>).</summary>
    ProbabilityAtMost,
    /// <summary>Exact expected value rounded once to Q48.16 (<c>Fixed</c>, no target).</summary>
    Expected,
    /// <summary>Exact expected value rounded once to nearest integer, ties to even (<c>Int</c>, no target).</summary>
    ExpectedInt,
}

internal static class OddsQueryHelper {
    public static bool TryParse(string text, out OddsQuery query) {
        switch (text) {
            case "count":
                query = OddsQuery.Count;
                return true;
            case "atLeast":
                query = OddsQuery.AtLeast;
                return true;
            case "atMost":
                query = OddsQuery.AtMost;
                return true;
            case "total":
                query = OddsQuery.Total;
                return true;
            case "prob":
                query = OddsQuery.Probability;
                return true;
            case "probAtLeast":
                query = OddsQuery.ProbabilityAtLeast;
                return true;
            case "probAtMost":
                query = OddsQuery.ProbabilityAtMost;
                return true;
            case "expected":
                query = OddsQuery.Expected;
                return true;
            case "expectedInt":
                query = OddsQuery.ExpectedInt;
                return true;
            default:
                query = default;
                return false;
        }
    }
    public static bool RequiresTarget(OddsQuery query) => query is not (OddsQuery.Total or OddsQuery.Expected or OddsQuery.ExpectedInt);
    public static CellKind ResultKind(OddsQuery query) => query switch {
        OddsQuery.Probability or OddsQuery.ProbabilityAtLeast or OddsQuery.ProbabilityAtMost or OddsQuery.Expected => CellKind.Fixed,
        _ => CellKind.Int,
    };
    public static long RoundProbabilityFixed(ulong numerator, ulong denominator) => ((denominator == 0UL)
        ? 0L
        : ((long)FixedPointRounding.RoundRational(
            denominator: denominator,
            fractionBitCount: 16,
            numerator: ((Int128)numerator)
        )));
    public static long RoundExpectedFixed(GeneratingFunction distribution) {
        if (distribution.TotalWeight == 0UL) {
            return 0L;
        }

        var coefficients = distribution.Coefficients;
        var offset = distribution.Offset;
        var numerator = Int128.Zero;

        for (var i = 0; (i < coefficients.Length); ++i) {
            var weight = coefficients[i];

            if (weight != 0UL) {
                numerator += (((Int128)(offset + i)) * weight);
            }
        }

        return ((long)FixedPointRounding.RoundRational(
            denominator: distribution.TotalWeight,
            fractionBitCount: 16,
            numerator: numerator
        ));
    }
    public static long Evaluate(GeneratingFunction distribution, OddsQuery query, long target) => query switch {
        OddsQuery.Count => ((long)distribution.CountAt(exponent: target)),
        OddsQuery.AtLeast => ((long)distribution.CountAtLeast(minimum: target)),
        OddsQuery.AtMost => ((long)distribution.CountAtMost(maximum: target)),
        OddsQuery.Total => ((long)distribution.TotalWeight),
        OddsQuery.Probability => RoundProbabilityFixed(numerator: distribution.CountAt(exponent: target), denominator: distribution.TotalWeight),
        OddsQuery.ProbabilityAtLeast => RoundProbabilityFixed(numerator: distribution.CountAtLeast(minimum: target), denominator: distribution.TotalWeight),
        OddsQuery.ProbabilityAtMost => RoundProbabilityFixed(numerator: distribution.CountAtMost(maximum: target), denominator: distribution.TotalWeight),
        OddsQuery.Expected => RoundExpectedFixed(distribution: distribution),
        OddsQuery.ExpectedInt => distribution.RoundedExpectedValue(),
        _ => 0L,
    };
}

/// <summary>An exact generating-function query (<see cref="RuleFacts.OddsPrefix"/>) compiled once over a declared
/// numeric generator. Prefix sums and expectation are precomputed at compile time, so every runtime read is O(1)
/// with zero heap allocation.</summary>
public sealed class OddsOperand : RuleOperand {
    private readonly OperandAddress[] m_addresses;
    private readonly ulong[] m_prefixSums;
    private readonly long m_offset;
    private readonly ulong m_totalWeight;
    private readonly long m_expectedFixedRaw;
    private readonly long m_expectedInt;

    /// <summary>Initializes the operand from a precomputed generating function.</summary>
    public OddsOperand(GeneratingFunction distribution, OddsQuery query, long target, CompiledProgram? targetProgram = null)
        : base(valueKind: OddsQueryHelper.ResultKind(query: query)) {
        ArgumentNullException.ThrowIfNull(argument: distribution);

        Query = query;
        Target = target;
        TargetFrom = ((targetProgram is null)
            ? null
            : new CompiledCellRef(
                Key: default,
                Program: targetProgram,
                RowOrdinal: -1
            ));
        m_addresses = OperandAddress.List(
            first: TargetFrom,
            use: AddressUse.Index
        );
        m_offset = distribution.Offset;
        m_totalWeight = distribution.TotalWeight;
        m_expectedFixedRaw = OddsQueryHelper.RoundExpectedFixed(distribution: distribution);
        m_expectedInt = distribution.RoundedExpectedValue();

        var coefficients = distribution.Coefficients;
        var prefix = new ulong[(coefficients.Length + 1)];
        var running = 0UL;

        for (var i = 0; (i < coefficients.Length); ++i) {
            running += coefficients[i];
            prefix[(i + 1)] = running;
        }

        m_prefixSums = prefix;
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the compiled query kind.</summary>
    public OddsQuery Query { get; }
    /// <summary>Gets the literal target value when <see cref="TargetFrom"/> is <see langword="null"/>.</summary>
    public long Target { get; }
    /// <summary>Gets the dynamic target expression address, or <see langword="null"/> for a literal target or targetless query.</summary>
    public CompiledCellRef? TargetFrom { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        CompiledCellRef.CollectReference(
            into: into,
            reference: TargetFrom
        );
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => 1L;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var target = Target;

        if (TargetFrom is not null) {
            if (!keys[0].Named) {
                return Fact.Absent(kind: ValueKind);
            }

            target = keys[0].Index;
        }

        var raw = Query switch {
            OddsQuery.Total => ((long)m_totalWeight),
            OddsQuery.Expected => m_expectedFixedRaw,
            OddsQuery.ExpectedInt => m_expectedInt,
            OddsQuery.Count => ((long)CountAt(exponent: target)),
            OddsQuery.AtLeast => ((long)CountAtLeast(minimum: target)),
            OddsQuery.AtMost => ((long)CountAtMost(maximum: target)),
            OddsQuery.Probability => OddsQueryHelper.RoundProbabilityFixed(numerator: CountAt(exponent: target), denominator: m_totalWeight),
            OddsQuery.ProbabilityAtLeast => OddsQueryHelper.RoundProbabilityFixed(numerator: CountAtLeast(minimum: target), denominator: m_totalWeight),
            OddsQuery.ProbabilityAtMost => OddsQueryHelper.RoundProbabilityFixed(numerator: CountAtMost(maximum: target), denominator: m_totalWeight),
            _ => 0L,
        };

        return Fact.Finite(
            kind: ValueKind,
            value: raw
        );
    }

    private ulong CountAt(long exponent) {
        var span = (m_prefixSums.Length - 1);

        if ((span <= 0) || (exponent < m_offset)) {
            return 0UL;
        }

        var delta = (exponent - m_offset);

        if (delta >= span) {
            return 0UL;
        }

        var index = ((int)delta);

        return (m_prefixSums[(index + 1)] - m_prefixSums[index]);
    }
    private ulong CountAtMost(long maximum) {
        var span = (m_prefixSums.Length - 1);

        if ((span <= 0) || (maximum < m_offset)) {
            return 0UL;
        }

        var delta = (maximum - m_offset);

        if (delta >= span) {
            return m_totalWeight;
        }

        return m_prefixSums[(((int)delta) + 1)];
    }
    private ulong CountAtLeast(long minimum) {
        var span = (m_prefixSums.Length - 1);

        if (span <= 0) {
            return 0UL;
        }
        if (minimum <= m_offset) {
            return m_totalWeight;
        }

        var delta = (minimum - m_offset);

        if (delta >= span) {
            return 0UL;
        }

        return (m_totalWeight - m_prefixSums[((int)delta)]);
    }
}

/// <summary>An exact without-replacement bag-draw query (<see cref="RuleFacts.BagOddsPrefix"/>) evaluated over the
/// live integer cells of a keyed state row through <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/>.</summary>
/// <remarks>The distribution is kept between reads, keyed by the arena and the row's
/// <see cref="StateArena.RowGeneration"/> (which moves on every mutation of the row, a rewind included), and also by
/// both clocks when the row declares a value-over-time trait, so a read rebuilds only when the bag it reads changed.
/// A rebuild may make at most <see cref="RebuildWork"/> table updates, and a bag needing more reads as a fault, so the
/// price of one read is the row's reads plus that bound, or the tighter bound the row's declared value range
/// gives.</remarks>
public sealed class BagOddsOperand : RuleOperand {
    /// <summary>The most bivariate table updates one rebuild of the distribution may make
    /// (<see cref="GeneratingFunction.BagDrawWork"/>).</summary>
    public const long RebuildWork = (1L << 16);

    private const int StackCapacity = 256;

    private readonly OperandAddress[] m_addresses;
    private readonly long? m_valueSpan;
    private Memo? m_memo;

    /// <summary>Initializes the operand.</summary>
    /// <param name="rowOrdinal">The bag row's catalog ordinal.</param>
    /// <param name="drawCount">The number of items drawn without replacement.</param>
    /// <param name="query">The compiled query.</param>
    /// <param name="target">The literal target value.</param>
    /// <param name="targetProgram">The dynamic target program, or <see langword="null"/>.</param>
    /// <param name="valueSpan">The bag row's declared greatest value less its least, or <see langword="null"/> when the
    /// row declares no range; it tightens the price.</param>
    public BagOddsOperand(int rowOrdinal, int drawCount, OddsQuery query, long target, CompiledProgram? targetProgram = null, long? valueSpan = null)
        : base(valueKind: OddsQueryHelper.ResultKind(query: query)) {
        DrawCount = drawCount;
        Query = query;
        RowOrdinal = rowOrdinal;
        Target = target;
        m_valueSpan = valueSpan;
        TargetFrom = ((targetProgram is null)
            ? null
            : new CompiledCellRef(
                Key: default,
                Program: targetProgram,
                RowOrdinal: -1
            ));
        m_addresses = OperandAddress.List(
            first: TargetFrom,
            use: AddressUse.Index
        );
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets how many items are drawn without replacement.</summary>
    public int DrawCount { get; }
    /// <summary>Gets the compiled query kind.</summary>
    public OddsQuery Query { get; }
    /// <summary>Gets the bag row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <summary>Gets the literal target value when <see cref="TargetFrom"/> is <see langword="null"/>.</summary>
    public long Target { get; }
    /// <summary>Gets the dynamic target expression address, or <see langword="null"/>.</summary>
    public CompiledCellRef? TargetFrom { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
        CompiledCellRef.CollectReference(
            into: into,
            reference: TargetFrom
        );
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) {
        var capacity = context.RowCapacity(rowOrdinal: RowOrdinal);
        var rebuild = ((m_valueSpan is { } span)
            ? Math.Min(val1: RebuildWork, val2: GeneratingFunction.BagDrawWork(drawCount: DrawCount, groupCount: capacity, valueSpan: span))
            : RebuildWork);

        return (RuleWork.Known(units: capacity) + RuleWork.Known(units: rebuild));
    }
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var target = Target;

        if (TargetFrom is not null) {
            if (!keys[0].Named) {
                return Fact.Absent(kind: ValueKind);
            }

            target = keys[0].Index;
        }

        var arena = frame.Arena;
        var time = frame.Time;
        var generation = arena.RowGeneration(rowOrdinal: RowOrdinal);
        var memo = Volatile.Read(location: ref m_memo);

        if ((memo is null) || !memo.Holds(arena: arena, generation: generation, time: in time)) {
            memo = new Memo(
                Arena: arena,
                Distribution: Build(arena: arena, time: in time),
                EngineTick: time.EngineTick,
                Generation: generation,
                Tick: time.Tick,
                Timed: arena.Layout[RowOrdinal].HasTraits
            );
            Volatile.Write(location: ref m_memo, value: memo);
        }

        return ((memo.Distribution is { } distribution)
            ? Fact.Finite(kind: ValueKind, value: OddsQueryHelper.Evaluate(distribution: distribution, query: Query, target: target))
            : Fact.Faulted(kind: ValueKind));
    }

    // The bag's distribution as the row holds it now, or null for a bag the field or the rebuild bound refuses.
    private GeneratingFunction? Build(StateArena arena, in ArenaTime time) {
        var count = arena.CellCount(rowOrdinal: RowOrdinal);
        var rented = ((count <= StackCapacity) ? null : ArrayPool<long>.Shared.Rent(minimumLength: count));
        var values = ((rented is null) ? stackalloc long[count] : rented.AsSpan(start: 0, length: count));

        try {
            return GeneratingFunction.FromBagDraw(
                drawCount: DrawCount,
                maxWork: RebuildWork,
                values: values[..ReadValues(arena: arena, destination: values, rowOrdinal: RowOrdinal, time: in time)]
            );
        } catch (OverflowException) {
            return null;
        } finally {
            if (rented is not null) {
                ArrayPool<long>.Shared.Return(array: rented);
            }
        }
    }

    // One published answer: immutable, so concurrent readers see it whole or not at all.
    private sealed record Memo(StateArena Arena, ulong Generation, ulong Tick, ulong EngineTick, bool Timed, GeneratingFunction? Distribution) {
        public bool Holds(StateArena arena, ulong generation, in ArenaTime time) =>
            (ReferenceEquals(objA: Arena, objB: arena) && (Generation == generation) && (!Timed || ((Tick == time.Tick) && (EngineTick == time.EngineTick))));
    }

    internal static int ReadValues(StateArena arena, int rowOrdinal, in ArenaTime time, Span<long> destination) {
        var cursor = 0;
        var filled = 0;

        while (arena.TryNextLiveNumber(rowOrdinal: rowOrdinal, cursor: ref cursor, time: in time, key: out _, value: out var value)) {
            if (filled < destination.Length) {
                destination[filled++] = value;
            }
        }

        return filled;
    }
}

/// <summary>An exact Schwartz–Zippel multiset fingerprint (<see cref="RuleFacts.FingerprintPrefix"/>) over the live
/// integer cells of a keyed state row through <see cref="MultisetFingerprint"/>.</summary>
public sealed class FingerprintOperand : RuleOperand {
    private const int StackCapacity = 256;

    private readonly MultisetFingerprint m_empty;

    /// <summary>Initializes the operand with a pre-sampled evaluation point for <paramref name="seed"/>.</summary>
    public FingerprintOperand(int rowOrdinal, ulong seed) : base(valueKind: CellKind.Int) {
        RowOrdinal = rowOrdinal;
        Seed = seed;
        m_empty = MultisetFingerprint.Empty(seed: seed);
    }

    /// <summary>Gets the row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <summary>Gets the evaluation-point seed.</summary>
    public ulong Seed { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            Key: default,
            RowOrdinal: RowOrdinal
        ));
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) =>
        (((long)context.RowCapacity(rowOrdinal: RowOrdinal)) * RuleWork.Known(units: 2L));
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        var arena = frame.Arena;
        var count = arena.CellCount(rowOrdinal: RowOrdinal);
        var time = frame.Time;

        if (count == 0) {
            return Fact.Finite(
                kind: CellKind.Int,
                value: ((long)m_empty.Value)
            );
        }
        if (count <= StackCapacity) {
            Span<long> values = stackalloc long[count];
            var filled = BagOddsOperand.ReadValues(arena: arena, destination: values, rowOrdinal: RowOrdinal, time: in time);

            return Fact.Finite(
                kind: CellKind.Int,
                value: ((long)m_empty.AddRange(elements: values[..filled]).Value)
            );
        }

        var rented = ArrayPool<long>.Shared.Rent(minimumLength: count);

        try {
            var filled = BagOddsOperand.ReadValues(arena: arena, destination: rented.AsSpan(start: 0, length: count), rowOrdinal: RowOrdinal, time: in time);

            return Fact.Finite(
                kind: CellKind.Int,
                value: ((long)m_empty.AddRange(elements: rented.AsSpan(start: 0, length: filled)).Value)
            );
        } finally {
            ArrayPool<long>.Shared.Return(array: rented);
        }
    }
}
