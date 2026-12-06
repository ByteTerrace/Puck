using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>A conjunct whose affine tick comparison can wake a standing gate verdict.</summary>
public sealed class RuleDeadline {
    private readonly TickAffine m_affine;
    private readonly ExpressionOp m_comparison;

    private RuleDeadline(int token, bool tickOnLeft, ExpressionOp comparison, TickAffine affine) {
        Token = token;
        TickOnLeft = tickOnLeft;
        m_comparison = comparison;
        m_affine = affine;
    }

    /// <summary>Gets the comparison's index in the gate.</summary>
    public int Token { get; }
    /// <summary>Gets whether the affine tick expression is on the left.</summary>
    public bool TickOnLeft { get; }
    /// <summary>Gets whether the comparison tests for equality.</summary>
    public bool Exact => m_comparison == ExpressionOp.Equal;
    internal bool Transient => Exact && m_affine.ReadsTickAlone;

    /// <summary>Finds the first affine tick comparison whose falsehood alone closes the gate.</summary>
    /// <param name="gate">The compiled gate.</param>
    /// <returns>The deadline when one can be scheduled.</returns>
    public static RuleDeadline? Find(GateToken[] gate) {
        ArgumentNullException.ThrowIfNull(gate);
        for (var index = 0; index < gate.Length; index++) {
            var token = gate[index];
            if (token.Op != GateOp.Compare || token.ValueKind is not (CellKind.Int or CellKind.Fixed) ||
                token.Comparison is not (ExpressionOp.Equal or ExpressionOp.Less or ExpressionOp.LessOrEqual
                    or ExpressionOp.Greater or ExpressionOp.GreaterOrEqual)) {
                continue;
            }

            if (!Closes(gate, index)) { continue; }
            if (TickAffine.Lower(token.LeftSource, token.ValueKind) is { } left && !ReadsTick(token.RightSource)) {
                return new RuleDeadline(index, true, token.Comparison, left);
            }
            if (TickAffine.Lower(token.RightSource, token.ValueKind) is { } right && !ReadsTick(token.LeftSource)) {
                return new RuleDeadline(index, false, token.Comparison.Flip(), right);
            }
        }

        return null;
    }

    internal static bool ReadsTick(in CompiledValueSource source) {
        var facts = new RuleNeedsBuilder();
        RuleDataflow.CollectSourceFacts(source, facts);
        return facts.Build().ReadsTick;
    }

    internal void CollectTickSide(List<CellAccess> reads, RuleNeedsBuilder? facts = null) => m_affine.CollectReads(reads, facts);

    internal ulong Wake(ref EvaluationFrame frame, in GateToken token, ulong tick) {
        if (!m_affine.TryRead(ref frame, tick, out var affine)) { return 0; }
        var other = TickOnLeft ? token.RightSource : token.LeftSource;
        var answer = RuleEvaluation.ReadSource(ref frame, in other, token.ValueKind).Outcome;
        if (answer.Case == FaultCase.Faulted) { return 0; }

        // Revisit at the first tick an intermediate could leave its carrier, including a wrap of the tick itself.
        // A threshold beyond that point cannot authorize an unattended verdict.
        var wake = affine.Through + 1;
        if (!answer.TryFinite(out var target) || affine.Coefficient == 0) { return wake; }

        var coefficient = (Int128)affine.Coefficient;
        var threshold = (Int128)target - affine.Offset;
        var op = m_comparison;
        if (coefficient < 0) {
            coefficient = -coefficient;
            threshold = -threshold;
            op = op.Flip();
        }

        Int128 first;
        if (op == ExpressionOp.Equal) {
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

    private static bool Closes(GateToken[] gate, int token) =>
        GateTruth.Fold(gate, index => index == token ? GateTruth.False : GateTruth.Unknown) == GateTruth.False;
}
