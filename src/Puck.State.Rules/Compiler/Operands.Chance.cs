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
    public static bool RequiresTarget(OddsQuery query) => (query is not (OddsQuery.Total or OddsQuery.Expected or OddsQuery.ExpectedInt));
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
    public static long Evaluate(GeneratingFunction distribution, OddsQuery query, long target) => query switch {
        OddsQuery.Count => ((long)distribution.CountAt(exponent: target)),
        OddsQuery.AtLeast => ((long)distribution.CountAtLeast(minimum: target)),
        OddsQuery.AtMost => ((long)distribution.CountAtMost(maximum: target)),
        OddsQuery.Total => ((long)distribution.TotalWeight),
        OddsQuery.Probability => RoundProbabilityFixed(numerator: distribution.CountAt(exponent: target), denominator: distribution.TotalWeight),
        OddsQuery.ProbabilityAtLeast => RoundProbabilityFixed(numerator: distribution.CountAtLeast(minimum: target), denominator: distribution.TotalWeight),
        OddsQuery.ProbabilityAtMost => RoundProbabilityFixed(numerator: distribution.CountAtMost(maximum: target), denominator: distribution.TotalWeight),
        OddsQuery.Expected => distribution.RoundedExpectedValue(fractionBitCount: 16),
        OddsQuery.ExpectedInt => distribution.RoundedExpectedValue(),
        _ => 0L,
    };
}

/// <summary>An exact generating-function query (<see cref="RuleFacts.OddsPrefix"/>) compiled once over a declared
/// numeric generator. The distribution's running weights and first moment are measured when the operand is built,
/// so every runtime read is O(1) with zero heap allocation.</summary>
public sealed class OddsOperand : RuleOperand {
    private readonly OperandAddress[] m_addresses;
    private readonly GeneratingFunction m_distribution;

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
        m_distribution = distribution;
        // Measures the running weights and first moment now, so no read is the one that allocates them.
        _ = distribution.RoundedExpectedValue();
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

        return Fact.Finite(
            kind: ValueKind,
            value: OddsQueryHelper.Evaluate(distribution: m_distribution, query: Query, target: target)
        );
    }
}
/// <summary>An exact without-replacement bag-draw query (<see cref="RuleFacts.BagOddsPrefix"/>) evaluated over the
/// live integer cells of a keyed state row: the answer
/// <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/> gives for
/// the row's numbers.</summary>
/// <remarks>The distribution is a <see cref="BagDrawDistribution"/> every query over the same row and draw count in one
/// compilation shares, so a firing that reads several queries of one bag builds the distribution once.</remarks>
public sealed class BagOddsOperand : RuleOperand {
    private readonly OperandAddress[] m_addresses;
    private readonly long? m_valueSpan;
    private readonly BagDrawDistribution m_bag;

    /// <summary>Initializes the operand.</summary>
    /// <param name="distribution">The bag's kept distribution: its row and draw count.</param>
    /// <param name="query">The compiled query.</param>
    /// <param name="target">The literal target value.</param>
    /// <param name="targetProgram">The dynamic target program, or <see langword="null"/>.</param>
    /// <param name="valueSpan">The bag row's declared greatest value less its least, or <see langword="null"/> when the
    /// row declares no range; it tightens the price.</param>
    /// <exception cref="ArgumentNullException"><paramref name="distribution"/> is <see langword="null"/>.</exception>
    public BagOddsOperand(BagDrawDistribution distribution, OddsQuery query, long target, CompiledProgram? targetProgram = null, long? valueSpan = null)
        : base(valueKind: OddsQueryHelper.ResultKind(query: query)) {
        ArgumentNullException.ThrowIfNull(argument: distribution);
        m_bag = distribution;
        DrawCount = distribution.DrawCount;
        Query = query;
        RowOrdinal = distribution.RowOrdinal;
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
    /// <summary>Gets the mirror that keeps the distribution current, whose counts say how its work was spent.</summary>
    public ArenaRowMirror Mirror => m_bag.Mirror;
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
            ? Math.Min(val1: BagDrawDistribution.RebuildWork, val2: GeneratingFunction.BagDrawWork(drawCount: DrawCount, groupCount: capacity, valueSpan: span))
            : BagDrawDistribution.RebuildWork);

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

        return ((m_bag.Read(arena: frame.Arena, scratch: frame.Reader.Scratch, time: frame.Time) is { } distribution)
            ? Fact.Finite(kind: ValueKind, value: OddsQueryHelper.Evaluate(distribution: distribution, query: Query, target: target))
            : Fact.Faulted(kind: ValueKind));
    }
}
/// <summary>The exact distribution of a draw without replacement from the live integer cells of a keyed state row, kept
/// between reads and shared by every <see cref="BagOddsOperand"/> one compilation builds over the same row and draw count
/// (<see cref="RuleCompileContext"/> hands out one per pair), so every query of one bag reads one distribution.</summary>
/// <remarks>The distribution is kept by an <see cref="ArenaRowAggregate{TFold, TResult}"/>: a read whose row has not moved
/// (its <see cref="StateArena.RowGeneration"/>, and both clocks when the row declares a trait) takes the published answer,
/// and one whose row moved hands a <see cref="BagDrawAccumulator"/> only the items that left or joined, each one exact
/// polynomial division or multiplication. A bag whose rebuild would make more than <see cref="RebuildWork"/> table updates
/// reads as a fault, exactly as a rebuild refuses it, so the price of one read stays the row's reads plus that bound, or
/// the tighter bound the row's declared value range gives.</remarks>
public sealed class BagDrawDistribution {
    /// <summary>The most bivariate table updates one rebuild of the distribution may make
    /// (<see cref="GeneratingFunction.BagDrawWork"/>).</summary>
    public const long RebuildWork = (1L << 16);

    private readonly ArenaRowAggregate<BagFold, GeneratingFunction?> m_bag;

    /// <summary>Initializes a new instance of the <see cref="BagDrawDistribution"/> class over one row.</summary>
    /// <param name="rowOrdinal">The bag row's catalog ordinal.</param>
    /// <param name="drawCount">The number of items drawn without replacement.</param>
    public BagDrawDistribution(int rowOrdinal, int drawCount) {
        RowOrdinal = rowOrdinal;
        DrawCount = drawCount;
        m_bag = new ArenaRowAggregate<BagFold, GeneratingFunction?>(create: () => new BagFold(drawCount: drawCount), rowOrdinal: rowOrdinal);
    }

    /// <summary>Gets the bag row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <summary>Gets how many items are drawn without replacement.</summary>
    public int DrawCount { get; }
    /// <summary>Gets the mirror that keeps the distribution current, whose counts say how its work was spent.</summary>
    public ArenaRowMirror Mirror => m_bag.Mirror;

    /// <summary>Returns the distribution over the row's live numbers.</summary>
    /// <param name="arena">The arena.</param>
    /// <param name="time">The clocks live numbers are read at.</param>
    /// <param name="scratch">The calling thread's scratch.</param>
    /// <returns>The distribution, or <see langword="null"/> for a bag the field or the rebuild bound refuses.</returns>
    public GeneratingFunction? Read(StateArena arena, in ArenaTime time, Puck.Abstractions.Memory.ScratchContext scratch) =>
        ((DrawCount == 0) ? GeneratingFunction.One : m_bag.Read(arena: arena, scratch: scratch, time: in time));

    // The bag's distribution, or null for a bag the field or the rebuild bound refuses. A table of BagDrawAccumulator
    // keeps it while the table fits MaxTableLength; a change it cannot take (a value outside the table's room) rebuilds
    // the table around the bag as it stands.
    private sealed class BagFold(int drawCount) : IArenaRowAnswer<GeneratingFunction?> {
        // The most words a table may take; past it the fold keeps the values and every change rebuilds from them.
        private const long MaxTableLength = (1L << 18);

        private BagDrawAccumulator? m_table;
        // The bag's values, sorted, while no table keeps them; a sorting scratch otherwise.
        private long[] m_values = [];
        private int m_count;
        private GeneratingFunction? m_answer;
        private bool m_answered;

        public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) {
            m_answered = false;
            if (m_values.Length < values.Length) { m_values = new long[Math.Max(val1: values.Length, val2: (m_values.Length * 2))]; }
            var sorted = m_values.AsSpan(start: 0, length: values.Length);

            values.CopyTo(destination: sorted);
            sorted.Sort();
            m_count = sorted.Length;
            m_table = null;
            if (sorted.IsEmpty) { return; }
            var (least, greatest) = (sorted[0], sorted[^1]);
            // Room beyond the bag's present values, a quarter of their spread each way, so a value a little outside
            // them joins in place; without it when the room would not fit.
            var pad = (((((Int128)greatest) - least) / 4) + 1);

            var (low, high) = (((long)Int128.Max(x: long.MinValue, y: (least - pad))), ((long)Int128.Min(x: long.MaxValue, y: (greatest + pad))));

            if (BagDrawAccumulator.TableLength(drawCount: drawCount, maximum: high, minimum: low) > MaxTableLength) {
                (low, high) = (least, greatest);
                if (BagDrawAccumulator.TableLength(drawCount: drawCount, maximum: high, minimum: low) > MaxTableLength) { return; }
            }
            var table = new BagDrawAccumulator(drawCount: drawCount, maximum: high, minimum: low);

            for (var start = 0; (start < sorted.Length);) {
                var end = (start + 1);

                while ((end < sorted.Length) && (sorted[end] == sorted[start])) { ++end; }
                table.Add(multiplicity: (end - start), value: sorted[start]);
                start = end;
            }
            m_table = table;
        }
        public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
            if ((m_table is not { } table) || (adds && !table.Holds(value: added))) {
                return false;
            }
            m_answered = false;
            if (removes) { table.Remove(value: removed); }
            if (adds) { table.Add(value: added); }
            return true;
        }
        public GeneratingFunction? Answer() {
            if (m_answered) {
                return m_answer;
            }
            try {
                m_answer = ((m_table is { } table)
                    ? table.Distribution(maxWork: RebuildWork)
                    : GeneratingFunction.FromBagDraw(drawCount: drawCount, maxWork: RebuildWork, values: m_values.AsSpan(length: m_count, start: 0)));
            } catch (OverflowException) {
                m_answer = null;
            }
            m_answered = true;
            return m_answer;
        }
    }
}
/// <summary>An exact Schwartz–Zippel multiset fingerprint (<see cref="RuleFacts.FingerprintPrefix"/>) over the live
/// integer cells of a keyed state row through <see cref="MultisetFingerprint"/>.</summary>
/// <remarks>The fingerprint is kept between reads by an <see cref="ArenaRowAggregate{TFold, TResult}"/>: a cell whose
/// number moves from <c>a</c> to <c>b</c> multiplies the product by <c>(r - b) / (r - a)</c> through the field
/// inverse, so a change costs O(1) field operations, and the value stays the exact product a fold of every cell
/// gives.</remarks>
public sealed class FingerprintOperand : RuleOperand {
    private readonly ArenaRowAggregate<FingerprintFold, ulong> m_fingerprint;

    /// <summary>Initializes the operand with a pre-sampled evaluation point for <paramref name="seed"/>.</summary>
    public FingerprintOperand(int rowOrdinal, ulong seed) : base(valueKind: CellKind.Int) {
        RowOrdinal = rowOrdinal;
        Seed = seed;
        var empty = MultisetFingerprint.Empty(seed: seed);

        m_fingerprint = new ArenaRowAggregate<FingerprintFold, ulong>(create: () => new FingerprintFold(empty: empty), rowOrdinal: rowOrdinal);
    }

    /// <summary>Gets the mirror that keeps the fingerprint current, whose counts say how its work was spent.</summary>
    public ArenaRowMirror Mirror => m_fingerprint.Mirror;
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
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) => Fact.Finite(
        kind: CellKind.Int,
        value: ((long)m_fingerprint.Read(arena: frame.Arena, scratch: frame.Reader.Scratch, time: frame.Time))
    );

    private sealed class FingerprintFold(MultisetFingerprint empty) : IArenaRowAnswer<ulong> {
        private readonly MultisetFingerprint m_empty = empty;
        private MultisetFingerprint m_value = empty;

        public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) => m_value = m_empty.AddRange(elements: values);
        public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
            if (removes) { m_value = m_value.Remove(element: removed); }
            if (adds) { m_value = m_value.Add(element: added); }
            return true;
        }
        public ulong Answer() => m_value.Value;
    }
}
