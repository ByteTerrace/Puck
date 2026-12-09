namespace Puck.State.Rules;

// How a kept fold answers: with a value, an absence or a domain fault exactly as the ordered walk would, or Ordered
// when the answer turns on the row's order and only the walk can give it.
internal enum FoldVerdict : byte {
    Value,
    Absent,
    Domain,
    Ordered,
}
internal readonly record struct FoldAnswer(FoldVerdict Verdict, long Value);
// A row fold (all, any, count, sum, argmin, argmax) whose body reads only its member, kept over the row's numbers by
// their changes (ArenaRowMirror hands it each one). The body is scored once per number that arrives or leaves, under
// a default frame, which is exact because the body reads nothing a frame holds (ProgramNode.ReadsOnlyMember). What it
// keeps answers the ordered walk (FoldNode.Reduce) exactly whenever the walk's answer does not depend on the order it
// visits the members in, and says Ordered otherwise:
//   - A member whose body faults stops the walk where it stands, so any fault leaves the answer to the walk.
//   - A member whose body is absent stops a non-choosing walk, so count is absent; all, any and sum are absent unless
//     a zero (all), a nonzero (any) or an overflow (sum) could stop the walk first, which only the walk can order.
//   - A sum refuses where a prefix of the walk leaves the carrier. Every prefix lies between the sum of the negative
//     terms and the sum of the positive terms, both kept exactly in 128 bits, so a refusal is impossible while those
//     lie inside the carrier, and certain when the whole sum does not; between the two only the walk can say.
//   - argmin and argmax keep each (score, member) pair. The winner is the least (or greatest) score; the walk keeps the
//     first member its order reaches on a tie, so a tie between different members is the walk's to break.
internal sealed class FoldAggregate(ProgramNode body, ExpressionOp operation, CellKind memberKind) : IArenaRowAnswer<FoldAnswer> {
    private readonly bool m_choosing = (operation is ExpressionOp.ArgMinimum or ExpressionOp.ArgMaximum);
    private readonly SortedSet<(long Score, long Member)> m_scores = [];
    private readonly Dictionary<(long Score, long Member), int> m_scoreCounts = [];

    private int m_absent;
    private int m_faulted;
    private int m_values;
    private int m_nonzero;
    private Int128 m_positive;
    private Int128 m_negative;

    public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) {
        m_scores.Clear();
        m_scoreCounts.Clear();
        m_absent = 0;
        m_faulted = 0;
        m_values = 0;
        m_nonzero = 0;
        m_positive = 0;
        m_negative = 0;
        foreach (var value in values) { Apply(member: value, sign: 1); }
    }
    public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
        if (removes) { Apply(member: removed, sign: -1); }
        if (adds) { Apply(member: added, sign: 1); }
        return true;
    }
    public FoldAnswer Answer() {
        if (m_faulted > 0) { return new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Ordered); }
        if (m_choosing) {
            if (m_scores.Count == 0) { return new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Absent); }
            var least = (operation == ExpressionOp.ArgMinimum);

            var (score, member) = (least ? m_scores.Min : m_scores.Max);
            var tied = (least
                ? ((member < long.MaxValue) && Any(view: m_scores.GetViewBetween(lowerValue: (score, (member + 1)), upperValue: (score, long.MaxValue))))
                : ((member > long.MinValue) && Any(view: m_scores.GetViewBetween(lowerValue: (score, long.MinValue), upperValue: (score, (member - 1))))));

            return (tied ? new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Ordered) : new FoldAnswer(Value: member, Verdict: FoldVerdict.Value));
        }

        var bounded = ((m_positive <= long.MaxValue) && (m_negative >= long.MinValue));

        if (m_absent > 0) {
            var absent = operation switch {
                ExpressionOp.Count => true,
                ExpressionOp.All => (m_nonzero == m_values),
                ExpressionOp.Any => (m_nonzero == 0),
                _ => ((m_values == 0) || (bounded && (memberKind is (CellKind.Int or CellKind.Fixed)))),
            };

            return new FoldAnswer(Value: 0L, Verdict: (absent ? FoldVerdict.Absent : FoldVerdict.Ordered));
        }

        switch (operation) {
            case ExpressionOp.All:
                return new FoldAnswer(Value: ((m_nonzero == m_values) ? 1L : 0L), Verdict: FoldVerdict.Value);
            case ExpressionOp.Any:
                return new FoldAnswer(Value: ((m_nonzero > 0) ? 1L : 0L), Verdict: FoldVerdict.Value);
            case ExpressionOp.Count:
                return new FoldAnswer(Value: m_nonzero, Verdict: FoldVerdict.Value);
        }
        if (m_values == 0) { return new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Value); }
        // ExpressionArithmetic.TryBinary refuses an addition outside these kinds at the walk's first member.
        if (memberKind is not (CellKind.Int or CellKind.Fixed)) { return new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Domain); }

        var total = (m_positive + m_negative);

        if ((total < long.MinValue) || (total > long.MaxValue)) { return new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Domain); }
        return (bounded ? new FoldAnswer(Value: ((long)total), Verdict: FoldVerdict.Value) : new FoldAnswer(Value: 0L, Verdict: FoldVerdict.Ordered));
    }

    private static bool Any(SortedSet<(long Score, long Member)> view) {
        using var members = view.GetEnumerator();

        return members.MoveNext();
    }
    // Scores one member arriving (sign 1) or leaving (sign -1). The body is a function of the member alone, so a
    // member leaves with the score it arrived with.
    private void Apply(long member, int sign) {
        var frame = default(EvaluationFrame);
        var context = ProgramContext.Start();

        context.Member = member;
        context.HasMember = true;

        var applied = body.Run(context: ref context, frame: ref frame);

        switch (context.Halt) {
            case Halt.None:
                break;
            case Halt.Marked:
            case Halt.Absent:
                m_absent += sign;
                return;
            default:
                m_faulted += sign;
                return;
        }
        if (m_choosing) {
            var key = (applied, member);
            var held = (m_scoreCounts.GetValueOrDefault(key: key) + sign);

            if (held == 0) {
                _ = m_scoreCounts.Remove(key: key);
                _ = m_scores.Remove(item: key);
            } else {
                m_scoreCounts[key] = held;
                _ = m_scores.Add(item: key);
            }
            return;
        }
        m_values += sign;
        if (applied != 0L) { m_nonzero += sign; }
        if (applied > 0L) { m_positive += (((Int128)applied) * sign); } else { m_negative += (((Int128)applied) * sign); }
    }
}
