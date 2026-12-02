using Puck.State.Rules;

namespace Puck.State;

/// <summary>A judge that runs compiled rules: one candidate's verdict is <see cref="RuleEvaluator"/> evaluating the
/// job's judge rules over the scoped arena through an <see cref="IEffectHost"/>, and its score is a compiled
/// expression read over the same host.</summary>
/// <remarks>
/// <para>The latch is <see cref="RuleLatch.Fresh"/>: it keeps no edge bit, so a candidate's verdict depends on the
/// position it reached and never on the candidate judged before it, and a closed gate writes nothing into the
/// candidate's scope.</para>
/// </remarks>
public sealed class RuleArenaSearchJudge : IArenaSearchJudge {
    private readonly RuleEvaluator m_evaluator;
    private readonly ArenaSearchEffectHost m_host;
    private readonly int[] m_keyRows;
    private readonly RuleLatch m_latch = new(fresh: true);
    private readonly CompiledRule[] m_rules;
    private readonly CompiledProgram? m_score;
    private readonly bool m_readsTick;

    /// <summary>Initializes a judge over the rules one search job judges its candidates with.</summary>
    /// <param name="host">The host every rule fires through; its arena is the one the search scopes.</param>
    /// <param name="rules">The judge rules, in the order they evaluate.</param>
    /// <param name="score">The compiled score program read in <see cref="CellKind.Int"/>, or
    /// <see langword="null"/> for a job that compares no plies.</param>
    /// <param name="member">The one family index the judge binds a sweep over a row family to, for a job over one member
    /// of a set of rules (<see cref="RuleEvaluator.MemberScope"/>), or <see langword="null"/> for every member.</param>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> or <paramref name="rules"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Two of <paramref name="rules"/> share a name, so they would share latch
    /// state and one could read the other's crossing within a candidate.</exception>
    public RuleArenaSearchJudge(ArenaSearchEffectHost host, CompiledRule[] rules, CompiledProgram? score = null, int? member = null) {
        ArgumentNullException.ThrowIfNull(argument: host);
        ArgumentNullException.ThrowIfNull(argument: rules);

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var rule in rules) {
            if (!names.Add(item: rule.Name)) {
                throw new ArgumentException(message: $"judge rule '{rule.Name}' is named twice", paramName: nameof(rules));
            }
        }

        // Each candidate runs once over a fresh latch. There is no prior evaluation to memoize.
        m_evaluator = new RuleEvaluator(host: host) { MemberScope = member, SchedulingEnabled = false };
        m_host = host;
        m_rules = rules;
        m_score = score;
        m_keyRows = RuleDataflow.KeyRows(
            member: member,
            rules: rules,
            score: score
        );
        m_readsTick = ReadsTickOf(
            rules: rules,
            score: score
        );
    }

    /// <inheritdoc/>
    public StateArena Arena => m_host.Arena;
    /// <inheritdoc/>
    public IReadOnlyList<int> KeyRows => m_keyRows;
    /// <inheritdoc/>
    public bool ReadsTick => m_readsTick;
    /// <inheritdoc/>
    public int RuleCount => m_rules.Length;
    /// <inheritdoc/>
    public bool Scores => (m_score is not null);

    /// <inheritdoc/>
    public JudgeOutcome Judge(in ArenaSearchView view) {
        m_host.SearchPly = view.Ply;
        m_host.Advance(
            engineTick: view.EngineTick,
            tick: view.Tick
        );

        // Whatever the candidate queued is dropped however the evaluation ends, so nothing it queued is counted
        // against the next candidate.
        try {
            var outcome = m_evaluator.Evaluate(
                applied: out var applied,
                latch: m_latch,
                rules: m_rules,
                stepTicks: 1UL
            );

            return new JudgeOutcome(
                Applied: applied,
                Faulted: (outcome == RuleOutcome.Faulted)
            );
        } finally {
            m_host.DiscardQueuedArms();
        }
    }
    /// <inheritdoc/>
    public Outcome Score(in ArenaSearchView view) {
        if (m_score is not { } program) {
            return Outcome.Finite(raw: 0L);
        }

        m_host.SearchPly = view.Ply;
        m_host.Advance(
            engineTick: view.EngineTick,
            tick: view.Tick
        );

        var frame = new EvaluationFrame(reader: m_host);

        return RuleExpressions.Evaluate(
            frame: ref frame,
            kind: CellKind.Int,
            program: program
        );
    }
    /// <inheritdoc/>
    public bool TryFoldChance(in ArenaSearchView view, ArenaSearchChancePlan chance, ReadOnlySpan<CellKey> chanceKeys, out Int128 weightedSum, out ulong totalWeight) {
        weightedSum = Int128.Zero;
        totalWeight = 0UL;

        if ((m_score is not { } program) || (chance.Weights.Length == 0) || (chance.CellCount <= 0) || (chanceKeys.Length != chance.CellCount)) {
            return false;
        }

        var wTotal = chance.TotalWeight;

        if (wTotal == 0UL) {
            return false;
        }

        m_host.SearchPly = view.Ply;
        m_host.Advance(
            engineTick: view.EngineTick,
            tick: view.Tick
        );

        var frame = new EvaluationFrame(reader: m_host);

        if (!TryEvaluateAffineAtOutcomeZero(
            chance: chance,
            chanceKeys: chanceKeys,
            frame: ref frame,
            tokens: program.Tokens,
            valueAtZero: out var valueAtZero,
            coefficients: out var coefficients
        )) {
            return false;
        }

        // Verify that no outcome in the chance table can overflow 64-bit signed arithmetic in the final affine form.
        var minCells = chance.MinCellValues;
        var maxCells = chance.MaxCellValues;
        var expectedNums = chance.ExpectedCellNumerators;
        var bound = Int128.Abs(value: ((Int128)valueAtZero));
        var linearDeltaSum = Int128.Zero;

        if (coefficients is not null) {
            for (var c = 0; (c < chance.CellCount); ++c) {
                var a = coefficients[c];

                if (a == 0L) { continue; }

                var x0 = chance.Outcomes[c];
                var dMin = Int128.Abs(value: (((Int128)minCells[c]) - x0));
                var dMax = Int128.Abs(value: (((Int128)maxCells[c]) - x0));
                var maxDelta = ((dMin > dMax) ? dMin : dMax);

                bound += (Int128.Abs(value: ((Int128)a)) * maxDelta);

                if (bound >= (long.MaxValue / 4L)) {
                    return false;
                }

                linearDeltaSum += (((Int128)a) * (expectedNums[c] - (((Int128)x0) * wTotal)));
            }
        }

        weightedSum = ((((Int128)valueAtZero) * wTotal) + linearDeltaSum);
        totalWeight = wTotal;
        return true;
    }

    private readonly record struct AffineSlot(long Value, long[]? Coeffs);

    private bool TryEvaluateAffineAtOutcomeZero(
        ref EvaluationFrame frame,
        CompiledExpressionToken[] tokens,
        ArenaSearchChancePlan chance,
        ReadOnlySpan<CellKey> chanceKeys,
        out long valueAtZero,
        out long[]? coefficients
    ) {
        valueAtZero = 0L;
        coefficients = null;

        var cellCount = chance.CellCount;
        var stack = new List<AffineSlot>(capacity: Math.Max(val1: 8, val2: tokens.Length));
        List<CellAccess>? readsScratch = null;
        Span<long> fnArgs = stackalloc long[RuleExpressions.MaxArguments];

        try {
            foreach (var token in tokens) {
                if ((token.Fold is not null) || (token.Call is not null) || (token.Board is not null)) {
                    return false;
                }

                switch (token.Operation) {
                    case ExpressionOp.Constant:
                        stack.Add(item: new AffineSlot(Value: token.Constant, Coeffs: null));
                        break;

                    case ExpressionOp.Operand: {
                            var operand = token.Operand;

                            if (operand is null) { return false; }

                            readsScratch ??= [];
                            readsScratch.Clear();
                            operand.CollectReads(into: readsScratch);

                            var readsChance = false;

                            for (var i = 0; (i < readsScratch.Count); ++i) {
                                if (readsScratch[i].RowOrdinal == chance.RowOrdinal) {
                                    readsChance = true;
                                    break;
                                }
                            }

                            if (!readsChance) {
                                if (operand.Addresses.Length > 0) {
                                    return false;
                                }

                                var fact = operand.Read(frame: ref frame, keys: []);

                                if ((fact.Kind is not (CellKind.Int or CellKind.Bool)) || !fact.Outcome.TryFinite(raw: out var raw)) {
                                    return false;
                                }

                                stack.Add(item: new AffineSlot(Value: raw, Coeffs: null));
                                break;
                            }

                            if (operand is StateCellOperand { RowFrom: null, KeyFrom: null } cell && (cell.RowOrdinal == chance.RowOrdinal)) {
                                var matched = -1;

                                for (var c = 0; (c < cellCount); ++c) {
                                    if (chanceKeys[c] == cell.Key) {
                                        matched = c;
                                        break;
                                    }
                                }
                                if (matched < 0) { return false; }

                                var coeffs = new long[cellCount];
                                coeffs[matched] = 1L;
                                stack.Add(item: new AffineSlot(Value: chance.Outcomes[matched], Coeffs: coeffs));
                                break;
                            }

                            if (operand is ReductionOperand { RowFrom: null, FilterOrdinal: < 0, Range: null, Reduce: StateReduceOp.Sum } red
                                && (red.RowOrdinal == chance.RowOrdinal)
                                && (m_host.Arena.CellCount(rowOrdinal: chance.RowOrdinal) == cellCount)) {
                                var coeffs = new long[cellCount];
                                var sumAtZero = 0L;

                                for (var c = 0; (c < cellCount); ++c) {
                                    coeffs[c] = 1L;
                                    sumAtZero = checked((sumAtZero + chance.Outcomes[c]));
                                }

                                stack.Add(item: new AffineSlot(Value: sumAtZero, Coeffs: coeffs));
                                break;
                            }

                            return false;
                        }

                    case ExpressionOp.Add:
                    case ExpressionOp.Subtract: {
                            if (stack.Count < 2) { return false; }

                            var right = stack[^1];
                            var left = stack[^2];
                            stack.RemoveRange(index: (stack.Count - 2), count: 2);

                            var val = ((token.Operation == ExpressionOp.Add)
                                ? checked((left.Value + right.Value))
                                : checked((left.Value - right.Value)));

                            if ((left.Coeffs is null) && (right.Coeffs is null)) {
                                stack.Add(item: new AffineSlot(Value: val, Coeffs: null));
                                break;
                            }

                            var coeffs = new long[cellCount];
                            var any = false;

                            for (var c = 0; (c < cellCount); ++c) {
                                var lc = (left.Coeffs is not null ? left.Coeffs[c] : 0L);
                                var rc = (right.Coeffs is not null ? right.Coeffs[c] : 0L);
                                var combined = ((token.Operation == ExpressionOp.Add)
                                    ? checked((lc + rc))
                                    : checked((lc - rc)));

                                coeffs[c] = combined;
                                any |= (combined != 0L);
                            }

                            stack.Add(item: new AffineSlot(Value: val, Coeffs: (any ? coeffs : null)));
                            break;
                        }

                    case ExpressionOp.Negate: {
                            if (stack.Count < 1) { return false; }

                            var top = stack[^1];
                            var val = checked((-top.Value));

                            if (top.Coeffs is null) {
                                stack[^1] = new AffineSlot(Value: val, Coeffs: null);
                                break;
                            }

                            var coeffs = new long[cellCount];

                            for (var c = 0; (c < cellCount); ++c) { coeffs[c] = checked((-top.Coeffs[c])); }

                            stack[^1] = new AffineSlot(Value: val, Coeffs: coeffs);
                            break;
                        }

                    case ExpressionOp.Multiply: {
                            if (stack.Count < 2) { return false; }

                            var right = stack[^1];
                            var left = stack[^2];
                            stack.RemoveRange(index: (stack.Count - 2), count: 2);

                            if ((left.Coeffs is not null) && (right.Coeffs is not null)) {
                                return false;
                            }

                            var val = checked((left.Value * right.Value));

                            if ((left.Coeffs is null) && (right.Coeffs is null)) {
                                stack.Add(item: new AffineSlot(Value: val, Coeffs: null));
                                break;
                            }

                            var scale = (left.Coeffs is null ? left.Value : right.Value);
                            var src = (left.Coeffs ?? right.Coeffs)!;

                            if (scale == 0L) {
                                stack.Add(item: new AffineSlot(Value: 0L, Coeffs: null));
                                break;
                            }

                            var coeffs = new long[cellCount];

                            for (var c = 0; (c < cellCount); ++c) { coeffs[c] = checked((src[c] * scale)); }

                            stack.Add(item: new AffineSlot(Value: val, Coeffs: coeffs));
                            break;
                        }

                    case ExpressionOp.Select: {
                            if (stack.Count < 3) { return false; }

                            var whenFalse = stack[^1];
                            var whenTrue = stack[^2];
                            var cond = stack[^3];
                            stack.RemoveRange(index: (stack.Count - 3), count: 3);

                            if (cond.Coeffs is not null) { return false; }

                            stack.Add(item: (cond.Value != 0L ? whenTrue : whenFalse));
                            break;
                        }

                    case ExpressionOp.And:
                    case ExpressionOp.Or: {
                            if (stack.Count < 2) { return false; }

                            var right = stack[^1];
                            var left = stack[^2];
                            stack.RemoveRange(index: (stack.Count - 2), count: 2);

                            if ((left.Coeffs is not null) || (right.Coeffs is not null)) { return false; }

                            var result = ((token.Operation == ExpressionOp.And)
                                ? ((left.Value != 0L) && (right.Value != 0L))
                                : ((left.Value != 0L) || (right.Value != 0L)));

                            stack.Add(item: new AffineSlot(Value: (result ? 1L : 0L), Coeffs: null));
                            break;
                        }

                    case ExpressionOp.Not: {
                            if (stack.Count < 1) { return false; }

                            var top = stack[^1];

                            if (top.Coeffs is not null) { return false; }

                            stack[^1] = new AffineSlot(Value: (top.Value == 0L ? 1L : 0L), Coeffs: null);
                            break;
                        }

                    default: {
                            var op = ExpressionOperators.Find(operation: token.Operation);

                            if ((op is null) || (op.Signature is ExpressionSignature.Payload or ExpressionSignature.Fold or ExpressionSignature.Absence or ExpressionSignature.Coalesce or ExpressionSignature.Conversion)) {
                                return false;
                            }

                            var arity = op.Arity;

                            if ((arity <= 0) || (arity > fnArgs.Length) || (stack.Count < arity)) {
                                return false;
                            }

                            var baseIdx = (stack.Count - arity);

                            for (var i = 0; (i < arity); ++i) {
                                if (stack[(baseIdx + i)].Coeffs is not null) { return false; }

                                fnArgs[i] = stack[(baseIdx + i)].Value;
                            }

                            stack.RemoveRange(index: baseIdx, count: arity);

                            long evalResult;

                            if (op.Function) {
                                if (!ExpressionArithmetic.TryValidatedFunction(
                                    arguments: fnArgs[..arity],
                                    kind: CellKind.Int,
                                    operation: token.Operation,
                                    value: out evalResult
                                )) {
                                    return false;
                                }
                            } else if (arity == 1) {
                                if (!ExpressionArithmetic.TryUnary(
                                    kind: CellKind.Int,
                                    operand: fnArgs[0],
                                    operation: token.Operation,
                                    value: out evalResult
                                )) {
                                    return false;
                                }
                            } else if (arity == 2) {
                                if (!ExpressionArithmetic.TryBinary(
                                    kind: CellKind.Int,
                                    left: fnArgs[0],
                                    operation: token.Operation,
                                    right: fnArgs[1],
                                    value: out evalResult
                                )) {
                                    return false;
                                }
                            } else {
                                return false;
                            }

                            stack.Add(item: new AffineSlot(Value: evalResult, Coeffs: null));
                            break;
                        }
                }
            }
        } catch (OverflowException) {
            return false;
        }

        if (stack.Count != 1) {
            return false;
        }

        valueAtZero = stack[0].Value;
        coefficients = stack[0].Coeffs;
        return true;
    }
    /// <inheritdoc/>
    public bool TryAdmit(ArenaSearchPlan plan, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: plan);

        foreach (var rule in m_rules) {
            if (RuleEffects.ContainsRewind(effects: rule.Effects)) {
                refusal = $"search '{plan.Name}' judges with rule '{rule.Name}', whose rewindGroup effect requires a settled authoritative turn boundary";
                return false;
            }
            if (!RuleNeeds.Admit(
                needs: rule.Needs,
                reader: m_host,
                refusal: out var named
            )) {
                refusal = $"search '{plan.Name}' judges with rule '{rule.Name}', which {named}";

                return false;
            }
        }

        refusal = string.Empty;

        return true;
    }

    // Tick is an operand rather than a state row, so the row reach above cannot express this dependency. Rules
    // carry compiler-owned needs; a standalone score has no rule needs, so walk its already-bounded token DAG.
    private static bool ReadsTickOf(CompiledRule[] rules, CompiledExpressionToken[]? score) {
        if (rules.Any(predicate: static rule => rule.Needs.ReadsTick)) {
            return true;
        }

        return ContainsTick(tokens: score);
    }
    private static bool ContainsTick(CompiledExpressionToken[]? tokens) {
        foreach (var token in (tokens ?? [])) {
            if (token.Operand is TickOperand) {
                return true;
            }
            if (
                (token.Fold is { } fold) &&
                ContainsTick(tokens: fold.Body)
            ) {
                return true;
            }
            if (
                (token.Call is { } call) &&
                ContainsTick(tokens: call.Body)
            ) {
                return true;
            }
        }

        return false;
    }
}
