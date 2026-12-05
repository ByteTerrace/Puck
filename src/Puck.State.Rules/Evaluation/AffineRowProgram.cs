namespace Puck.State.Rules;

/// <summary>The affine lowering of a compiled program over the cells of one row: a proof, read once from the tokens,
/// that the program answers <c>value + sum(slope[c] * (x[c] - origin[c]))</c> at every assignment <c>x</c> of the row's
/// cells, and the evaluation that finds that value and those integer slopes at one origin.</summary>
/// <remarks>
/// <para>Each subprogram that does not read the row is evaluated whole by the one evaluator
/// (<see cref="RuleExpressions.Evaluate"/>), so a fold, a call, a board query or a local keeps exactly the meaning a
/// live evaluation gives it. Only the steps that carry the row's cells are lowered here: a literal cell read, a sum
/// over the whole row, addition, subtraction, negation, a product with one factor that does not read the row, and a
/// select whose condition does not. Each such step is held in the <see cref="CellKind.Int"/> carrier and computes its
/// value through the same <see cref="ExpressionArithmetic"/> operation the evaluator's node for it applies, so whole
/// numbers stay exact and the affine form is exact. A Fixed, Bool or Text carrier on any step that carries the row,
/// or any other operation over the row, leaves the program unlowered.</para>
/// <para>An evaluation answers only over a box of assignments it is given: it proves that no step overflows its
/// carrier at any assignment inside the box, so the evaluator answers the affine form there and never faults. A
/// subprogram that does not read the row answering an absence or a fault refuses the evaluation, since the live
/// program would answer the same at every assignment and the caller's own path already handles that.</para>
/// <para>An instance keeps its evaluation scratch, so it serves one evaluation at a time.</para>
/// </remarks>
public sealed class AffineRowProgram {
    private enum StepKind : byte {
        Invariant,
        Cell,
        Sum,
        Add,
        Subtract,
        Negate,
        Multiply,
        Select,
    }

    private readonly record struct Step(StepKind Kind, int Index);

    private readonly int m_cellCount;
    private readonly CompiledProgram[] m_invariants;
    private readonly CellKind m_kind;
    private readonly Step[] m_steps;
    private readonly long[] m_values;
    private readonly bool[] m_carries;
    private readonly long[] m_slopes;
    private readonly UInt128[] m_reach;

    private AffineRowProgram(Step[] steps, CompiledProgram[] invariants, CellKind kind, int cellCount, int depth, bool readsWholeRow) {
        m_cellCount = cellCount;
        m_invariants = invariants;
        m_kind = kind;
        m_steps = steps;
        m_values = new long[depth];
        m_carries = new bool[depth];
        m_slopes = new long[(depth * cellCount)];
        m_reach = new UInt128[cellCount];
        ReadsWholeRow = readsWholeRow;
    }

    /// <summary>Gets how many cells of the row the slopes cover, in the order of the keys the program was lowered
    /// with.</summary>
    public int CellCount => m_cellCount;
    /// <summary>Gets whether the program sums the whole row, which holds only while the row's cells are exactly the
    /// keys the program was lowered with.</summary>
    public bool ReadsWholeRow { get; }

    /// <summary>Lowers a program to its affine form over one row's cells.</summary>
    /// <param name="program">The compiled program.</param>
    /// <param name="kind">The kind the program evaluates in.</param>
    /// <param name="rowOrdinal">The row whose cells vary.</param>
    /// <param name="keys">The row's cells, in the order the slopes are answered in.</param>
    /// <returns>The lowering, or <see langword="null"/> when the program is not provably affine in the row's cells.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    public static AffineRowProgram? Lower(CompiledProgram program, CellKind kind, int rowOrdinal, ReadOnlySpan<CellKey> keys) {
        ArgumentNullException.ThrowIfNull(argument: program);

        var tokens = program.Tokens;

        if (tokens.Length == 0) {
            return null;
        }

        // Each slot is the subtree whose root token stands at End: a subtree is the contiguous run of postfix tokens
        // from Start to End, so one that reads nothing of the row is evaluated as that span, whole.
        var slots = new List<Node>();
        var reads = new List<CellAccess>();
        var readsWholeRow = false;

        for (var index = 0; (index < tokens.Length); index++) {
            var token = tokens[index];
            var consumes = token.Consumes;

            if (slots.Count < consumes) {
                return null;
            }

            var children = slots.GetRange(index: (slots.Count - consumes), count: consumes);

            slots.RemoveRange(index: (slots.Count - consumes), count: consumes);

            var start = ((consumes == 0) ? index : children[0].Start);
            Node node;

            if (ReadsRow(reads: reads, rowOrdinal: rowOrdinal, token: in token)) {
                if ((consumes != 0) || ((token.CarrierKind ?? kind) != CellKind.Int)) {
                    return null;
                }

                switch (token.Operand) {
                    case StateCellOperand { RowFrom: null, KeyFrom: null, UnheldAbsent: false, ValueKind: CellKind.Int } cell when (cell.RowOrdinal == rowOrdinal): {
                            var at = keys.IndexOf(value: cell.Key);

                            if (at < 0) {
                                return null;
                            }

                            node = new Node(Kind: StepKind.Cell, Start: start, End: index, Index: at, Children: []);

                            break;
                        }
                    case ReductionOperand { RowFrom: null, FilterOrdinal: < 0, Range: null, Reduce: StateReduceOp.Sum, ValueKind: CellKind.Int } sum when (sum.RowOrdinal == rowOrdinal):
                        readsWholeRow = true;
                        node = new Node(Kind: StepKind.Sum, Start: start, End: index, Index: 0, Children: []);

                        break;
                    default:
                        return null;
                }
            } else if (children.TrueForAll(match: static child => (child.Kind == StepKind.Invariant))) {
                node = new Node(Kind: StepKind.Invariant, Start: start, End: index, Index: 0, Children: []);
            } else {
                var step = (token.Operation switch {
                    ExpressionOp.Add => StepKind.Add,
                    ExpressionOp.Subtract => StepKind.Subtract,
                    ExpressionOp.Negate => StepKind.Negate,
                    ExpressionOp.Multiply => StepKind.Multiply,
                    ExpressionOp.Select => StepKind.Select,
                    _ => StepKind.Invariant,
                });

                if (
                    (step == StepKind.Invariant) ||
                    ((token.CarrierKind ?? kind) != CellKind.Int) ||
                    (token.Call is not null) ||
                    (token.Fold is not null) ||
                    (token.Board is not null) ||
                    (consumes != ((step == StepKind.Negate) ? 1 : ((step == StepKind.Select) ? 3 : 2)))
                ) {
                    return null;
                }
                // A product is affine only while one factor is fixed across the row's assignments; a select only
                // while its condition is.
                if (
                    ((step == StepKind.Multiply) && (children[0].Kind != StepKind.Invariant) && (children[1].Kind != StepKind.Invariant)) ||
                    ((step == StepKind.Select) && (children[0].Kind != StepKind.Invariant))
                ) {
                    return null;
                }
                // An operand that does not read the row joins the Int arithmetic only in the Int carrier; a select's
                // condition is read for its truth alone.
                for (var child = ((step == StepKind.Select) ? 1 : 0); (child < children.Count); child++) {
                    if ((children[child].Kind == StepKind.Invariant) && ((tokens[children[child].End].CarrierKind ?? kind) != CellKind.Int)) {
                        return null;
                    }
                }

                node = new Node(Kind: step, Start: start, End: index, Index: 0, Children: [.. children]);
            }

            slots.Add(item: node);
        }

        if (slots.Count != 1) {
            return null;
        }

        var steps = new List<Step>();
        var invariants = new List<CompiledProgram>();
        var depth = 0;

        Emit(depth: ref depth, height: 0, invariants: invariants, node: slots[0], steps: steps, tokens: tokens);

        return new AffineRowProgram(
            cellCount: keys.Length,
            depth: depth,
            invariants: [.. invariants],
            kind: kind,
            readsWholeRow: readsWholeRow,
            steps: [.. steps]
        );
    }

    /// <summary>Evaluates the affine form at an origin, proving it over a box of the row's assignments.</summary>
    /// <param name="frame">The evaluation in flight; it reads everything but the row's cells.</param>
    /// <param name="origin">The assignment the value is answered at, one raw value per cell; it lies inside the box.</param>
    /// <param name="lower">The least raw value each cell takes inside the box.</param>
    /// <param name="upper">The greatest raw value each cell takes inside the box.</param>
    /// <param name="slopes">Receives each cell's slope.</param>
    /// <param name="value">The program's value at <paramref name="origin"/>.</param>
    /// <returns><see langword="true"/> when the evaluator answers <c>value + sum(slopes[c] * (x[c] - origin[c]))</c> at
    /// every assignment <c>x</c> inside the box, with no fault and no absence; <see langword="false"/> proves
    /// nothing.</returns>
    /// <exception cref="ArgumentException">A span is shorter than <see cref="CellCount"/>.</exception>
    public bool TryEvaluate(ref EvaluationFrame frame, scoped ReadOnlySpan<long> origin, scoped ReadOnlySpan<long> lower, scoped ReadOnlySpan<long> upper, scoped Span<long> slopes, out long value) {
        var cells = m_cellCount;

        if ((origin.Length < cells) || (lower.Length < cells) || (upper.Length < cells) || (slopes.Length < cells)) {
            throw new ArgumentException(message: "every span covers the row's cells");
        }

        value = 0L;

        // How far each cell strays from the origin inside the box; a slot's magnitude anywhere in the box is at most
        // its value's plus each slope times that reach.
        for (var cell = 0; (cell < cells); cell++) {
            if ((lower[cell] > origin[cell]) || (origin[cell] > upper[cell])) {
                return false;
            }

            m_reach[cell] = UInt128.Max(
                x: (UInt128)(((Int128)origin[cell]) - lower[cell]),
                y: (UInt128)(((Int128)upper[cell]) - origin[cell])
            );
        }

        var top = 0;

        foreach (var step in m_steps) {
            switch (step.Kind) {
                case StepKind.Invariant: {
                        if (!RuleExpressions.Evaluate(frame: ref frame, kind: m_kind, program: m_invariants[step.Index]).TryFinite(raw: out var raw)) {
                            return false;
                        }

                        Push(carries: false, top: top++, value: raw);

                        break;
                    }
                case StepKind.Cell:
                    Slopes(slot: top).Clear();
                    Slopes(slot: top)[step.Index] = 1L;
                    Push(carries: true, top: top, value: origin[step.Index]);
                    if (!Bounded(slot: top++)) {
                        return false;
                    }

                    break;
                case StepKind.Sum: {
                        // Every partial sum, in whatever order the reduction adds the cells, stays inside the sum of
                        // the cells' greatest magnitudes over the box.
                        var reach = UInt128.Zero;
                        var total = 0L;

                        for (var cell = 0; (cell < cells); cell++) {
                            reach += UInt128.Max(x: Magnitude(value: lower[cell]), y: Magnitude(value: upper[cell]));
                            total += origin[cell];
                        }
                        if (reach > long.MaxValue) {
                            return false;
                        }

                        Slopes(slot: top).Fill(value: 1L);
                        Push(carries: true, top: top++, value: total);

                        break;
                    }
                case StepKind.Negate: {
                        var operand = (top - 1);

                        if (!ExpressionArithmetic.TryUnary(kind: CellKind.Int, operand: m_values[operand], operation: ExpressionOp.Negate, value: out var negated)) {
                            return false;
                        }
                        if (m_carries[operand]) {
                            foreach (ref var slope in Slopes(slot: operand)) {
                                slope = -slope;
                            }
                        }

                        m_values[operand] = negated;

                        break;
                    }
                case StepKind.Add:
                case StepKind.Subtract: {
                        var (left, right) = ((top - 2), (top - 1));
                        var answered = ((step.Kind == StepKind.Add)
                            ? ExpressionArithmetic.TryAdd(left: m_values[left], right: m_values[right], value: out var sum)
                            : ExpressionArithmetic.TrySubtract(left: m_values[left], right: m_values[right], value: out sum));

                        if (!answered) {
                            return false;
                        }
                        if (!m_carries[left]) {
                            Slopes(slot: left).Clear();
                        }
                        if (m_carries[right]) {
                            var into = Slopes(slot: left);
                            var from = Slopes(slot: right);

                            for (var cell = 0; (cell < cells); cell++) {
                                if (!ExpressionArithmetic.TryBinary(kind: CellKind.Int, left: into[cell], operation: ((step.Kind == StepKind.Add) ? ExpressionOp.Add : ExpressionOp.Subtract), right: from[cell], value: out into[cell])) {
                                    return false;
                                }
                            }
                        }

                        top--;
                        Push(carries: true, top: left, value: sum);
                        if (!Bounded(slot: left)) {
                            return false;
                        }

                        break;
                    }
                case StepKind.Multiply: {
                        var (left, right) = ((top - 2), (top - 1));

                        if (!ExpressionArithmetic.TryBinary(kind: CellKind.Int, left: m_values[left], operation: ExpressionOp.Multiply, right: m_values[right], value: out var product)) {
                            return false;
                        }

                        // At most one factor carries the row (a select may have picked a branch that carries none);
                        // the other is the scale its slopes take.
                        var scale = (m_carries[left] ? m_values[right] : m_values[left]);

                        if (m_carries[right]) {
                            Slopes(slot: right).CopyTo(destination: Slopes(slot: left));
                        } else if (!m_carries[left]) {
                            Slopes(slot: left).Clear();
                        }
                        foreach (ref var slope in Slopes(slot: left)) {
                            if (!ExpressionArithmetic.TryBinary(kind: CellKind.Int, left: slope, operation: ExpressionOp.Multiply, right: scale, value: out slope)) {
                                return false;
                            }
                        }

                        top--;
                        Push(carries: true, top: left, value: product);
                        if (!Bounded(slot: left)) {
                            return false;
                        }

                        break;
                    }
                case StepKind.Select: {
                        // Every operand of a select runs (the evaluator's select is eager), and each was proven over the
                        // box as it was pushed; the condition, fixed across the box, picks one.
                        var (condition, chosen) = ((top - 3), ((m_values[top - 3] != 0L) ? (top - 2) : (top - 1)));

                        if (m_carries[chosen]) {
                            Slopes(slot: chosen).CopyTo(destination: Slopes(slot: condition));
                        }

                        Push(carries: m_carries[chosen], top: condition, value: m_values[chosen]);
                        top -= 2;

                        break;
                    }
            }
        }

        value = m_values[0];
        if (m_carries[0]) {
            Slopes(slot: 0).CopyTo(destination: slopes);
        } else {
            slopes[..cells].Clear();
        }

        return true;
    }

    private Span<long> Slopes(int slot) => m_slopes.AsSpan(start: (slot * m_cellCount), length: m_cellCount);
    private void Push(int top, long value, bool carries) {
        m_values[top] = value;
        m_carries[top] = carries;
    }
    // Whether the slot's magnitude stays inside the Int carrier at every assignment in the box, so the step that left
    // it, run at any of them, neither overflows nor answers the carrier's minimum a later negation would refuse.
    private bool Bounded(int slot) {
        var magnitude = Magnitude(value: m_values[slot]);
        var slopes = Slopes(slot: slot);

        for (var cell = 0; (cell < m_cellCount); cell++) {
            if (slopes[cell] == 0L) {
                continue;
            }
            if (m_reach[cell] > long.MaxValue) {
                return false;
            }

            magnitude += (Magnitude(value: slopes[cell]) * m_reach[cell]);

            if (magnitude > long.MaxValue) {
                return false;
            }
        }

        return true;
    }
    private static UInt128 Magnitude(long value) => (UInt128)Int128.Abs(value: value);
    private static bool ReadsRow(in CompiledExpressionToken token, int rowOrdinal, List<CellAccess> reads) {
        reads.Clear();
        RuleDataflow.CollectExpression(into: reads, tokens: [token]);

        return reads.Exists(match: access => (access.RowOrdinal == rowOrdinal));
    }
    // Writes a subtree's steps in postfix order, counting the deepest slot any of them fills.
    private static void Emit(Node node, int height, ref int depth, List<Step> steps, List<CompiledProgram> invariants, CompiledExpressionToken[] tokens) {
        depth = Math.Max(val1: depth, val2: (height + 1));

        if (node.Kind == StepKind.Invariant) {
            steps.Add(item: new Step(Index: invariants.Count, Kind: StepKind.Invariant));
            invariants.Add(item: new CompiledProgram(tokens: tokens[node.Start..(node.End + 1)]));

            return;
        }

        for (var child = 0; (child < node.Children.Length); child++) {
            Emit(depth: ref depth, height: (height + child), invariants: invariants, node: node.Children[child], steps: steps, tokens: tokens);
        }

        steps.Add(item: new Step(Index: node.Index, Kind: node.Kind));
    }

    private sealed record Node(StepKind Kind, int Start, int End, int Index, Node[] Children);
}
