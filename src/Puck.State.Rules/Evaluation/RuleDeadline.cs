using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>The gate's comparisons of an affine tick expression with a side that reads no tick, each of which can wake a
/// standing verdict: while no comparison's truth changes and nothing else the gate reads moves, the gate answers as it
/// did, whatever Boolean shape holds them, so the verdict stands until the earliest tick at which any of them flips.</summary>
public sealed class RuleDeadline {
    private readonly Comparison[] m_comparisons;

    private readonly record struct Comparison(int Token, bool TickOnLeft, ExpressionOp Op, TickAffine Affine);

    private RuleDeadline(Comparison[] comparisons) => m_comparisons = comparisons;

    /// <summary>Gets the gate indices of the comparisons, ascending.</summary>
    public IEnumerable<int> Tokens => m_comparisons.Select(selector: static comparison => comparison.Token);
    /// <summary>Gets whether a comparison tests for equality or inequality, whose truth can last a single tick.</summary>
    public bool Exact => m_comparisons.Any(predicate: static comparison => comparison.Op is ExpressionOp.Equal or ExpressionOp.NotEqual);
    /// <summary>Gets how many reads of the tick the comparisons hold, each one the compiler counted
    /// (<see cref="RuleNeeds.TickReads"/>).</summary>
    public int TickReads => m_comparisons.Sum(selector: static comparison => comparison.Affine.TickReads);

    /// <summary>Finds every affine tick comparison of a gate.</summary>
    /// <param name="gate">The compiled gate.</param>
    /// <returns>The deadline, or <see langword="null"/> when the gate compares no affine tick expression.</returns>
    public static RuleDeadline? Find(GateToken[] gate) {
        ArgumentNullException.ThrowIfNull(gate);

        List<Comparison>? found = null;

        for (var index = 0; index < gate.Length; index++) {
            var token = gate[index];
            if (token.Op != GateOp.Compare || token.ValueKind is not (CellKind.Int or CellKind.Fixed) ||
                token.Comparison is not (ExpressionOp.Equal or ExpressionOp.NotEqual or ExpressionOp.Less
                    or ExpressionOp.LessOrEqual or ExpressionOp.Greater or ExpressionOp.GreaterOrEqual)) {
                continue;
            }
            if (TickAffine.Lower(token.LeftSource, token.ValueKind) is { } left && !ReadsTick(token.RightSource)) {
                (found ??= []).Add(new Comparison(index, true, token.Comparison, left));
            } else if (TickAffine.Lower(token.RightSource, token.ValueKind) is { } right && !ReadsTick(token.LeftSource)) {
                (found ??= []).Add(new Comparison(index, false, token.Comparison.Flip(), right));
            }
        }

        return ((found is null) ? null : new RuleDeadline([.. found]));
    }

    /// <summary>Returns whether a gate index is one of the comparisons, and which side holds its tick.</summary>
    /// <param name="token">The gate index.</param>
    /// <param name="tickOnLeft">Whether the affine tick expression is on the left, on success.</param>
    /// <returns><see langword="true"/> when the index is a deadline comparison.</returns>
    public bool Holds(int token, out bool tickOnLeft) {
        foreach (var comparison in m_comparisons) {
            if (comparison.Token == token) {
                tickOnLeft = comparison.TickOnLeft;

                return true;
            }
        }
        tickOnLeft = false;

        return false;
    }

    internal static bool ReadsTick(in CompiledValueSource source) {
        var facts = new RuleNeedsBuilder();
        RuleDataflow.CollectSourceFacts(source, facts);
        return facts.Build().ReadsTick;
    }

    // What one comparison's tick side reads besides the tick: the cells its invariant terms read.
    internal void CollectTickSide(int token, List<CellAccess> reads, RuleNeedsBuilder? facts = null) {
        foreach (var comparison in m_comparisons) {
            if (comparison.Token == token) {
                comparison.Affine.CollectReads(reads, facts);
            }
        }
    }
    // What every comparison's other side and tick side read: what a due tick is computed from.
    internal void CollectDue(CompiledGate gate, List<CellAccess> reads) {
        foreach (var comparison in m_comparisons) {
            var token = gate[comparison.Token];

            (comparison.TickOnLeft ? token.RightSource : token.LeftSource).CollectReads(into: reads);
            comparison.Affine.CollectReads(reads, null);
        }
    }

    // The earliest tick after this one at which any comparison's truth can change: 0 to judge again at once when a
    // side cannot be read.
    internal ulong Wake(ref EvaluationFrame frame, CompiledGate gate, ulong tick) {
        var earliest = ulong.MaxValue;

        foreach (var comparison in m_comparisons) {
            earliest = Math.Min(val1: earliest, val2: Wake(comparison: comparison, frame: ref frame, tick: tick, token: gate[comparison.Token]));
            if (earliest == 0UL) {
                break;
            }
        }

        return earliest;
    }

    private static ulong Wake(Comparison comparison, ref EvaluationFrame frame, in GateToken token, ulong tick) {
        if (!comparison.Affine.TryRead(ref frame, tick, out var affine)) { return 0; }
        var other = comparison.TickOnLeft ? token.RightSource : token.LeftSource;
        var answer = RuleEvaluation.ReadSource(ref frame, in other, token.ValueKind).Outcome;
        if (answer.Case == FaultCase.Faulted) { return 0; }

        // Revisit at the first tick an intermediate could leave its carrier, including a wrap of the tick itself.
        // A threshold beyond that point cannot authorize an unattended verdict.
        var wake = affine.Through + 1;
        if (!answer.TryFinite(out var target) || affine.Coefficient == 0) { return wake; }

        var coefficient = (Int128)affine.Coefficient;
        var threshold = (Int128)target - affine.Offset;
        var op = comparison.Op;
        if (coefficient < 0) {
            coefficient = -coefficient;
            threshold = -threshold;
            op = op.Flip();
        }

        Int128 first;
        if (op is ExpressionOp.Equal or ExpressionOp.NotEqual) {
            // Equality holds at one tick at most: the tick it begins, or the one after while it holds now.
            if (threshold % coefficient != 0) { return wake; }
            first = threshold / coefficient;
            if (first == tick) { first++; }
        } else {
            first = op is ExpressionOp.Greater or ExpressionOp.LessOrEqual
                ? threshold.FloorDivide(coefficient) + 1
                : threshold.CeilingDivide(coefficient);
        }

        return first > tick && first < wake ? (ulong)first : wake;
    }
}
