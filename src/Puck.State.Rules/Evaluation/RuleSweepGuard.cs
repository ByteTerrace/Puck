namespace Puck.State.Rules;

/// <summary>The leading conjuncts of a sweep's gate that read nothing a binding names but its member: a gate's guard,
/// which answers the same for every key of one member's sweep. When the guard reads closed without a fault, every
/// binding of the member reads closed at the same conjunct, since each stops there on the same values and no binding
/// before it fired to move them.</summary>
/// <remarks>A conjunct joins the guard only when each operand it reads is one this analysis can prove free of
/// <c>$each</c>: a literal, the search ply, the tick, or a declared row's cell addressed by a literal, by
/// <c>$member</c> or by such a cell. Anything else (a host fact, a fold, a call, a board query) ends the guard, so a
/// reading it cannot prove only costs a skipped saving. Every guard conjunct but the last stops its group when it
/// reads false, so a binding's gate never reads a later conjunct, which could fault, once one of them is false.
/// <para>A guard reads no local, so a closed guard spares a binding its judged locals too: a Level gate it closes fires
/// nothing whatever those locals answer, as a local that cannot evaluate fires nothing. An Edge rule with judged locals
/// takes no guard, since a local that cannot evaluate holds its edge where a closed gate would reset it.</para></remarks>
internal static class RuleSweepGuard {
    internal static CompiledGate? ForRule(CompiledRule rule) {
        if (rule.EvaluatesOnce || rule.Zones is { References.Count: > 0 }) {
            return null;
        }
        if (rule.Mode == ActionTriggerMode.Edge) {
            for (var ordinal = 0; ordinal < (rule.Locals?.Length ?? 0); ordinal++) {
                if (!rule.IsDeferred(ordinal)) { return null; }
            }
        }
        return rule.Gate.SweepGuard();
    }

    /// <summary>Returns the guard of a gate, or <see langword="null"/> when its first conjunct already reads a binding
    /// or the gate is not a conjunction of comparisons a guard can lead.</summary>
    /// <param name="gate">The compiled gate.</param>
    /// <returns>The guard, a gate of its own.</returns>
    public static CompiledGate? Of(CompiledGate gate) {
        ArgumentNullException.ThrowIfNull(argument: gate);

        var tokens = gate.Tokens;

        if (tokens.Length == 0) {
            return null;
        }
        if (tokens[^1].Op != GateOp.All) {
            // A lone comparison is its own guard.
            return (((tokens.Length == 1) && (tokens[0].Op == GateOp.Compare) && Invariant(token: in tokens[0])) ? gate : null);
        }

        // Each root operand's first token index, and whether it stops its group when it reads false.
        var starts = new List<(int Start, bool StopsOnFalse)>(capacity: tokens.Length);

        for (var index = 0; (index < (tokens.Length - 1)); index++) {
            var token = tokens[index];

            switch (token.Op) {
                case GateOp.ShortCircuit:
                    starts[^1] = (starts[^1].Start, !token.SkipWhen);
                    continue;
                case GateOp.Not:
                    starts[^1] = (starts[^1].Start, false);
                    continue;
                case GateOp.All:
                case GateOp.Any: {
                        var first = starts[(starts.Count - token.Arity)].Start;

                        starts.RemoveRange(count: token.Arity, index: (starts.Count - token.Arity));
                        starts.Add(item: (first, false));
                        continue;
                    }
                default:
                    starts.Add(item: (index, false));
                    continue;
            }
        }
        if (starts.Count != tokens[^1].Arity) {
            return null;
        }

        var length = 0;
        var end = 0;

        for (var operand = 0; (operand < starts.Count); operand++) {
            var stop = ((operand + 1) < starts.Count) ? starts[(operand + 1)].Start : (tokens.Length - 1);

            if (!Invariant(tokens: tokens.AsSpan(start: starts[operand].Start, length: (stop - starts[operand].Start)))) {
                break;
            }

            length = (operand + 1);
            end = stop;

            // A conjunct that does not stop on false lets a binding read the next one even when it is false.
            if (!starts[operand].StopsOnFalse) {
                break;
            }
        }
        if (length == 0) {
            return null;
        }
        if (length == starts.Count) {
            return gate;
        }

        var guard = new GateToken[(end + 1)];

        tokens.AsSpan(start: 0, length: end).CopyTo(destination: guard);
        guard[end] = (tokens[^1] with { Arity = length });

        return new CompiledGate(tokens: guard);
    }

    private static bool Invariant(ReadOnlySpan<GateToken> tokens) {
        foreach (ref readonly var token in tokens) {
            if ((token.Op == GateOp.Compare) && !Invariant(token: in token)) {
                return false;
            }
        }

        return true;
    }
    private static bool Invariant(in GateToken token) => (Invariant(source: token.LeftSource) && Invariant(source: token.RightSource));
    private static bool Invariant(CompiledValueSource source) => (source.Operand is { } operand)
        ? Invariant(operand: operand)
        : ((source.Expression is not { } program) || Invariant(program, []));
    private static bool Invariant(CompiledProgram program, HashSet<CompiledProgram> visited) {
        if (!visited.Add(program)) { return true; }
        foreach (var token in program.Tokens) {
            if (token.Operation is ExpressionOp.Let or ExpressionOp.LetRead && token.Call is { } lexical) {
                if (!Invariant(lexical.Body, visited)) { return false; }
                continue;
            }
            if ((token.Fold is not null) || (token.Call is not null) || (token.Board is not null) ||
                (token.Step is ExpressionStep.Argument or ExpressionStep.Member)) {
                return false;
            }
            if ((token.Operand is { } operand) && !Invariant(operand: operand)) {
                return false;
            }
        }

        return true;
    }
    private static bool Invariant(IRuleOperand operand) => (operand switch {
        SearchPlyOperand or TickOperand => true,
        StateCellOperand cell => (((cell.RowFrom is not { } row) || Invariant(reference: row.Index)) &&
            ((cell.KeyFrom is not { } key) || Invariant(reference: key))),
        _ => false,
    });
    // An address free of $each: a literal key, $member, or a declared cell so addressed.
    private static bool Invariant(in CompiledCellRef reference) => ((reference.Custom is null) &&
        (reference.Binding is BoundKey.None or BoundKey.Member) &&
        (reference.InnerKeyBinding is BoundKey.None or BoundKey.Member) &&
        ((reference.Program is not { } program) || Invariant(program, [])));
}
