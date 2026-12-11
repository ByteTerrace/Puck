using Puck.Maths;

namespace Puck.State.Rules;

// The deadline proof follows the expression graph's original operations. The gate still runs its ordinary closure.
// Each varying intermediate supplies its own carrier boundary, so a rearrangement cannot skip over its fault.
internal sealed class TickAffine(TickAffine.Step[] steps, CellKind kind, int depth, int tickReads = 1) {
    private const long FixedUnit = 1L << FixedQ4816.FractionBitCount;

    // The distinct tick reads the side holds, each one the compiler counted (RuleNeeds.TickReads): what a deadline
    // takes off the rule's count, so a firing that reads the tick elsewhere still reads as moving with it.
    internal int TickReads => tickReads;

    internal readonly record struct Step(ExpressionOp Operation, CellKind Carrier, int Arity, CompiledProgram? Invariant = null);
    private readonly record struct Line(long? Value, long Coefficient);
    internal readonly record struct Proof(long Coefficient, Int128 Offset, ulong Through);

    internal static TickAffine? Lower(in CompiledValueSource source, CellKind kind) {
        if (source.Operand is TickOperand) { return new TickAffine([new Step(ExpressionOp.Operand, CellKind.Int, 0)], kind, 1); }
        if (source.Expression is not { } program || program.Nodes is not [var root]) { return null; }
        kind = RuleEvaluation.ComputedKind(source, kind);

        root = root.OpenLexical();
        ProgramGraph.Node[] roots = [root];
        var varying = new HashSet<ProgramGraph.Node>();
        var tickReads = 0;
        foreach (var node in ProgramGraph.Postfix(roots, openLexical: true)) {
            var token = node.Token;
            var carrier = token.CarrierKind ?? kind;
            if (token.Operand is TickOperand && carrier is CellKind.Int or CellKind.Fixed) {
                if (varying.Add(node)) { tickReads++; }
                continue;
            }

            var moving = node.Inputs.Count(child => varying.Contains(child.OpenLexical()));
            if (moving == 0) {
                var facts = new RuleNeedsBuilder();
                RuleDataflow.CollectExpressionSchedulingFacts([token], facts);
                if (facts.Build().ReadsTick) { return null; }
                continue;
            }
            if (carrier is not (CellKind.Int or CellKind.Fixed) || token.Operation switch {
                ExpressionOp.Add or ExpressionOp.Subtract or ExpressionOp.Negate => false,
                ExpressionOp.Multiply => moving != 1,
                ExpressionOp.ToFixed => carrier != CellKind.Int,
                _ => true,
            }) {
                return null;
            }
            varying.Add(node);
        }
        if (!varying.Contains(root)) { return null; }

        var proof = new List<Step>();
        var height = 0;
        var max = 0;
        foreach (var node in ProgramGraph.Postfix(roots, varying.Contains, openLexical: true)) {
            var token = node.Token;
            if (!varying.Contains(node)) {
                if (node.HasLexicalRead) { return null; }
                proof.Add(new Step(default, kind, 0, node.Program));
                height++;
            } else {
                proof.Add(new Step(token.Operation, token.CarrierKind ?? kind, node.Inputs.Length));
                height += 1 - node.Inputs.Length;
            }
            max = Math.Max(max, height);
        }

        return new TickAffine([.. proof], kind, max, tickReads);
    }

    internal void CollectReads(List<CellAccess> reads, RuleNeedsBuilder? facts) {
        foreach (var step in steps) {
            if (step.Invariant is not { } program) { continue; }
            RuleDataflow.CollectExpression(tokens: program, into: reads);
            if (facts is not null) { RuleDataflow.CollectExpressionSchedulingFacts(program, facts); }
        }
    }

    internal bool TryRead(ref EvaluationFrame frame, ulong tick, out Proof proof) {
        proof = default;
        if (tick > long.MaxValue) { return false; }
        Span<Line> stack = stackalloc Line[depth];
        var count = 0;
        var through = (ulong)long.MaxValue;

        foreach (var step in steps) {
            if (step.Invariant is { } invariant) {
                var answer = RuleExpressions.Evaluate(ref frame, invariant, kind);
                if (answer.TryFinite(out var constant)) {
                    stack[count++] = new Line(constant, 0);
                } else if (answer.Case == FaultCase.Absent) {
                    stack[count++] = default;
                } else {
                    return false;
                }
                continue;
            }

            var start = count - step.Arity;
            long raw;
            Int128 slope;
            if (step.Operation == ExpressionOp.Operand) {
                slope = step.Carrier == CellKind.Fixed ? FixedUnit : 1;
                var scaled = slope * tick;
                if (scaled > long.MaxValue) { return false; }
                raw = (long)scaled;
            } else if (stack[start].Value is not { } leftRaw || (step.Arity == 2 && stack[start + 1].Value is null)) {
                // An absent input closes the comparison, while other intermediates still bound its wake.
                count = start + 1;
                stack[start] = default;
                continue;
            } else if (step.Arity == 1) {
                var input = stack[start];
                if (!ExpressionArithmetic.TryUnary(step.Operation, step.Carrier, leftRaw, out raw)) { return false; }
                slope = step.Operation == ExpressionOp.Negate ? -(Int128)input.Coefficient : (Int128)input.Coefficient * FixedUnit;
            } else {
                var left = stack[start];
                var right = stack[start + 1];
                var rightRaw = right.Value.GetValueOrDefault();
                if (!ExpressionArithmetic.TryBinary(step.Operation, step.Carrier, leftRaw, rightRaw, out raw)) { return false; }
                if (step.Operation == ExpressionOp.Multiply) {
                    var (line, factor) = left.Coefficient != 0 ? (left, rightRaw) : (right, leftRaw);
                    var unit = step.Carrier == CellKind.Fixed ? FixedUnit : 1;
                    var scaledSlope = (Int128)line.Coefficient * factor;
                    if (scaledSlope % unit != 0) { return false; }
                    slope = scaledSlope / unit;
                    // An even integer shift preserves ties-to-even. An odd shift also works when the product
                    // does not begin on a tie, since its fractional part is constant across integer ticks.
                    if (unit > 1 && (slope & 1) != 0 &&
                        Int128.Abs((Int128)leftRaw * rightRaw % unit) == unit / 2) { return false; }
                } else {
                    slope = (Int128)left.Coefficient +
                        (step.Operation == ExpressionOp.Add ? (Int128)right.Coefficient : -(Int128)right.Coefficient);
                }
            }
            if (slope < long.MinValue || slope > long.MaxValue) { return false; }
            if (slope != 0) {
                var remaining = slope > 0 ? ((Int128)long.MaxValue - raw) / slope : ((Int128)raw - long.MinValue) / -slope;
                through = (ulong)Int128.Min(through, tick + remaining);
            }
            count = start + 1;
            stack[start] = new Line(raw, (long)slope);
        }

        var result = stack[0];
        proof = new Proof(result.Coefficient, (Int128)result.Value.GetValueOrDefault() - (Int128)result.Coefficient * tick, through);
        return true;
    }
}
