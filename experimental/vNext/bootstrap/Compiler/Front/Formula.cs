using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Each integer in a formula counts steps of N/D. Keeping N lets x * 60 / 60 avoid
// multiplication and lets both sides of a comparison cancel a common factor.
internal readonly record struct Step(BigInteger N, BigInteger D) {
    public static Step Of(BigInteger n, BigInteger d) {
        var g = BigInteger.GreatestCommonDivisor(n, d);
        return new(n / g, d / g);
    }
    public static readonly Step One = new(1, 1);
    public Step Inverse => new(D, N);
    public Step Times(Step b) => Of(N * b.N, D * b.D);
    public Step Common(Step b) => new(BigInteger.GreatestCommonDivisor(N, b.N), D / BigInteger.GreatestCommonDivisor(D, b.D) * b.D);
    public BigInteger Count(Step unit) => N * unit.D / (D * unit.N);

    public BigInteger Floor(BigInteger x) => BigInteger.DivRem(x * N, D, out var r) + (r.Sign < 0 ? -1 : 0);
    public BigInteger Round(BigInteger x) {
        var q = BigInteger.DivRem(x * N, D, out var r);
        var c = (2 * BigInteger.Abs(r)).CompareTo(D);
        return c > 0 || c == 0 && !q.IsEven ? q + r.Sign : q;
    }

    // Search 63 bits of the floor, then round at (2q+1)^2 / 4, ties to even. Negative inputs return zero.
    public BigInteger Root(BigInteger x) {
        BigInteger q = 0;
        var n = BigInteger.Max(0, x * N);
        for (var bit = 62; bit >= 0; bit--) {
            var trial = q | (BigInteger.One << bit);
            if (trial * trial * D <= n) q = trial;
        }
        var c = (4 * n).CompareTo((2 * q + 1) * (2 * q + 1) * D);
        return c > 0 || c == 0 && !q.IsEven ? q + 1 : q;
    }
}

/// <summary>
/// Holds the inclusive minimum and maximum value of a formula, counted in steps of <see cref="Formula.Unit"/>.
/// </summary>
/// <remarks>
/// Kept distinct from <see cref="Range"/> (which counts integers or raw fixed-point steps). Only
/// <see cref="Formula.At"/> and <see cref="Formula.Rounded"/> convert back to a <see cref="Range"/>.
/// </remarks>
internal readonly record struct StepRange(BigInteger Low, BigInteger High, bool NotZero = false) {
    public static readonly StepRange Nothing = new(Range.Nothing);
    public static StepRange Exactly(BigInteger n) => new(Range.Exactly(n));

    /// <summary>Returns step counts whose values lie in <paramref name="values"/>, where one step equals <paramref name="worth"/>.</summary>
    public static StepRange Of(Range values, Step worth) => values.IsEmpty ? Nothing
        : new(-worth.Inverse.Floor(-values.Low), worth.Inverse.Floor(values.High), values.NotZero);

    StepRange(Range counts) : this(counts.Low, counts.High, counts.NotZero) { }
    Range Counts => new(Low, High, NotZero);

    public bool IsEmpty => Counts.IsEmpty;
    public bool ExcludesZero => Counts.ExcludesZero;
    /// <summary>Gets the signed bit width for both step bounds.</summary>
    public int Width => Formula.Width(Counts);
    /// <summary>Returns whether a machine word of type <paramref name="t"/> holds every count.</summary>
    public bool Fits(PType t) => Counts.Within(Range.Of(t));

    public StepRange Join(StepRange o) => new(Counts.Join(o.Counts));
    public StepRange Meet(StepRange o) => new(Counts.Meet(o.Counts));
    public StepRange Times(BigInteger n) => Arith(Pir.Arith.Mul, this, Exactly(n));
    /// <summary>Bounds arithmetic on two counts of one unit; a product counts the product of its units.</summary>
    public static StepRange Arith(Arith op, StepRange a, StepRange b) => new(Range.Arith(op, a.Counts, b.Counts));
}

internal enum Form { Number, Read, Add, Sub, Product, Neg, Abs, Min, Max, If, Vector }

// Bounds count unrounded integer steps before rounding or clamping.
internal sealed record Formula(Form Op, Step Unit, StepRange Bounds, Expr? Leaf = null, params Formula[] Parts) {
    /// <summary>Maximum bit width for intermediates in an exact fixed-point formula (<c>spec/arithmetic.md</c>, "Fixed formulas").</summary>
    public const int MostBits = 256;
    /// <summary>Maximum bit width of a sum or difference in a comparison. The word above <see cref="MostBits"/> holds what a few numbers of 256 bits add up to, and costs one addition each.</summary>
    public const int SumBits = MostBits + 64;
    public bool Constant => Op == Form.Number || Op == Form.Vector && Parts.All(p => p.Constant);

    /// <summary>
    /// Gets the unsimplified <c>min</c> or <c>max</c> expression replaced by this formula when ranges prove it never crosses the limit, or null.
    /// </summary>
    /// <remarks>
    /// Lowering emits this simplified formula; polynomial bounding also bounds the original so tighter ranges never widen the result.
    /// </remarks>
    public Formula? Folded { get; init; }

    public static Formula Number(BigInteger n, BigInteger d) =>
        new(Form.Number, n.IsZero ? new(1, 1) : Step.Of(BigInteger.Abs(n), d), StepRange.Exactly(n.Sign));

    public static Formula Stored(Expr e) {
        var scale = ScaleOf(e.Type.Pir!);
        if (e is Literal l) {
            return Pack([.. l.Numbers.Select(x => Number(x, scale))]);
        }
        // A converted integer that cannot saturate counts whole units so `fixed64(n) / 32768` avoids rounding.
        // Wider conversions stay stored because unguarded ranges can exceed formula precision.
        // Prerequisite statements stay attached to the leaf while proofs inspect the inner expression.
        if (Checker.Unled(e) is Cast { Op: ConvertOp.Convert, A: { Type.Pir: { IsInt: true, Width: <= 32 } } n } && n.Range.Through(x => x * scale).Within(Range.Of(e.Type.Pir!.Element))) return Whole(Led(e, n));
        return new(Form.Read, new(1, scale), StepRange.Of(e.Range, Step.One), e);
    }
    public static Formula Of(Expr e) => e.Exact ?? Stored(e);

    /// <summary>Returns raw steps per whole unit: 2^16 or 2^62 for fixed-point types, or 1 for integers.</summary>
    internal static BigInteger ScaleOf(PType t) => t.IsFixed ? Fixed.Scale(t.Kind) : 1;

    /// <summary>Places <paramref name="inner"/> after any statements sequenced ahead of <paramref name="e"/>.</summary>
    static Expr Led(Expr e, Expr inner) => e is Sequence q ? q with { Then = Led(q.Then, inner), Range = inner.Range, Exact = null } : inner;

    /// <summary>Returns an exact integer formula without rounding.</summary>
    public static Formula Whole(Expr e) => e is Literal ? Number(e.Range.Low, 1) : new(Form.Read, new(1, 1), StepRange.Of(e.Range, Step.One), e);
    /// <summary>Gets the integer expression if this formula is a single integer read; otherwise null.</summary>
    public Expr? WholeLeaf => Op == Form.Read && Leaf!.Type.Pir is { IsInt: true } ? Leaf : null;
    public int Lanes => Op switch {
        Form.Number => 1, Form.Read => Leaf!.Type.Pir?.Lanes ?? 1,  // Limbs hold one number.
        Form.Vector => Parts.Sum(p => p.Lanes),
        Form.Add or Form.Sub or Form.Product or Form.Neg or Form.Abs or Form.Min or Form.Max or Form.If => Parts.Max(p => p.Lanes),
    };

    StepRange Lane(int lane) {
        if (Op == Form.Read || Lanes == 1) return Bounds;
        StepRange Aligned(Formula part) => part.Lane(lane).Times(part.Count(Unit));
        if (Op == Form.Vector) {
            foreach (var part in Parts) {
                if (lane < part.Lanes) return Aligned(part);
                lane -= part.Lanes;
            }
        }
        if (Op == Form.Product) return StepRange.Arith(Arith.Mul, A.Lane(lane), B.Lane(lane)).Meet(Bounds);
        var left = Aligned(A);
        if (Op is Form.Neg or Form.Abs) return UnaryBounds(left, Op == Form.Abs);
        var right = Aligned(B);
        if (Op == Form.If) return left.Join(right);
        return StepRange.Arith(ArithOf(Op), left, right).Meet(Bounds);
    }

    /// <summary>Returns the arithmetic operation applied by a binary formula node.</summary>
    static Arith ArithOf(Form op) => op switch {
        Form.Add => Arith.Add, Form.Sub => Arith.Sub, Form.Product => Arith.Mul, Form.Min => Arith.Min, Form.Max => Arith.Max,
        Form.Number or Form.Read or Form.Neg or Form.Abs or Form.If or Form.Vector => throw new UnreachableException($"`{op}` applies no arithmetic"),
    };

    public bool AtMost(Formula upper) {
        var step = With(upper);
        if (Bounds.IsEmpty || upper.Bounds.IsEmpty || In(step).High <= upper.In(step).Low) return true;
        for (var i = 0; i < Math.Max(Lanes, upper.Lanes); i++) {
            if (Lane(i).High * Count(step) > upper.Lane(i).Low * upper.Count(step)) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether this is at most <paramref name="upper"/>, also where the two move together: `mid - 4` and `mid + 4` keep their order whatever `mid`
    /// is, and their difference says so.
    /// </summary>
    public bool InOrder(Formula upper) => AtMost(upper)
        || Binary(Arith.Sub, upper, this) is var gap && Enumerable.Range(0, gap.Lanes).All(i => gap.Lane(i).Low >= 0);

    static StepRange Across(int lanes, Func<int, StepRange> lane) =>
        Enumerable.Range(0, lanes).Select(lane).Aggregate((a, b) => a.Join(b));

    // Interval arithmetic ignores correlation between reads of the same variable, e.g. t(1 - t).
    // Splitting the range at power-of-two boundaries tightens bounds monotonically: narrower ranges
    // or more pieces refine the same grid, so knowing more never proves less.
    const int PieceCount = 64;
    /// <summary>Overrides the partition count for testing; <c>1</c> disables polynomial bounding (<c>spec/lang.md</c>, "How the checker infers ranges").</summary>
    internal static readonly AsyncLocal<int?> Asked = new();

    internal readonly record struct Grid(BigInteger First, int Bits, int Count) {
        public static Grid Over(StepRange whole, int most) {
            var bits = Math.Max(0, (int)((whole.High - whole.Low) / most).GetBitLength() - 1);
            while (true) {
                var (first, end) = (whole.Low >> bits, -(-whole.High >> bits));
                if (end - first <= most) return new(first, bits, (int)BigInteger.Max(1, end - first));
                bits++;
            }
        }
        // Adjacent cells share an endpoint.
        public StepRange At(int i) => new((First + i) << Bits, (First + i + 1) << Bits);
    }

    (Grid Grid, StepRange[] Pieces)? cut;

    /// <summary>Returns the tracked place read by <paramref name="f"/>, or null if <paramref name="f"/> is not a plain read.</summary>
    /// <remarks>An <c>If</c> node stores its condition in <see cref="Leaf"/>, so <see cref="Op"/> is checked first.</remarks>
    internal static Place? Reads(Formula f) => f.Op == Form.Read ? Checker.Named(f.Leaf!) : null;

    // The sole variable read (when all non-constant leaves refer to it) and the union of its ranges.
    Place? Name => Op switch {
        Form.Read => Reads(this),
        Form.Number or Form.Vector => null,
        Form.Add or Form.Sub or Form.Product or Form.Neg or Form.Abs or Form.Min or Form.Max or Form.If => Parts.Where(p => p.Op != Form.Number).Select(p => p.Name).Distinct().ToArray() is [{ } name] ? name : null,
    };
    StepRange Reach => Op == Form.Read ? Bounds : Parts.Where(p => p.Op != Form.Number).Aggregate(StepRange.Nothing, (all, p) => all.Join(p.Reach));

    StepRange[] Pieces(Grid grid) {
        if (cut is { } had && had.Grid == grid) return had.Pieces;
        StepRange[] Aligned(Formula part) => [.. part.Pieces(grid).Select(p => p.Times(part.Count(Unit)))];
        StepRange[] Each(StepRange[] a, StepRange[] b, Func<StepRange, StepRange, StepRange> both) =>
            [.. Enumerable.Range(0, Math.Max(a.Length, b.Length)).Select(i => both(a[i % a.Length], b[i % b.Length]).Meet(Bounds))];
        StepRange[] made = Op switch {
            Form.Number => [Bounds],
            Form.Read => [.. Enumerable.Range(0, grid.Count).Select(i => grid.At(i).Meet(Bounds))],
            Form.Product => Each(A.Pieces(grid), B.Pieces(grid), (p, q) => StepRange.Arith(Arith.Mul, p, q)),
            Form.Neg or Form.Abs => [.. A.Pieces(grid).Select(p => UnaryBounds(p, Op == Form.Abs))],
            Form.If => Each(Aligned(A), Aligned(B), (p, q) => p.Join(q)),
            Form.Add or Form.Sub or Form.Min or Form.Max => Each(Aligned(A), Aligned(B), (p, q) => StepRange.Arith(ArithOf(Op), p, q)),
            // A vector part has no single name, so Tight never cuts one.
            Form.Vector => throw new UnreachableException("a vector is never cut into pieces"),
        };
        cut = (grid, made);
        return made;
    }

    // Skip refinement unless both operands are nonliteral. A shared variable can then correlate their ranges.
    Formula Tight() {
        if ((Asked.Value ?? PieceCount) is not (> 1 and var most) || Bounds.IsEmpty || Parts is not [{ Op: not Form.Number }, { Op: not Form.Number }]) {
            return this;
        }
        var bounds = Name is not null ? Pieces(Grid.Over(Reach, most)).Aggregate((a, b) => a.Join(b)) : Bounds;
        if (Op is Form.Add or Form.Sub or Form.Product && Polynomial.Bound(this, most) is { } tighter) {
            bounds = bounds.Meet(tighter);
        }
        return this with { Bounds = bounds, cut = null };
    }

    public Formula A => Parts[0];
    public Formula B => Parts[1];
    public bool Zero => Op == Form.Number && Bounds.Low == 0;
    public Step With(Formula b) => Zero ? b.Unit : b.Zero ? Unit : Unit.Common(b.Unit);
    public BigInteger Count(Step step) => Zero ? 0 : Unit.Count(step);
    /// <summary>Returns the bounds expressed in <paramref name="step"/> units (must divide <see cref="Unit"/>).</summary>
    public StepRange In(Step step) => Bounds.Times(Count(step));
    /// <summary>Returns the narrowest range holding the exact values at <paramref name="scale"/> raw steps per unit (1 for integers).</summary>
    public Range At(BigInteger scale) {
        var worth = To(scale);
        return Bounds.IsEmpty ? Range.Nothing : new(worth.Floor(Bounds.Low), -worth.Floor(-Bounds.High), Bounds.ExcludesZero);
    }
    public Step To(BigInteger scale) => Unit.Times(new(scale, 1));
    public bool BetweenSteps(BigInteger scale) {
        var d = To(scale).D;
        if (d.IsOne) return false;
        if (Bounds.Low == Bounds.High) return Bounds.Low % d != 0;
        // Identical halves share the same numerator.
        if (Op is Form.Add or Form.Sub && A.SameValue(B)) return Op == Form.Add && A.BetweenSteps(2 * scale);
        return true;
    }

    // A local known to hold one value needs no more bits as a coefficient than a literal.
    // Never fold memory reads or calls.
    Formula Coefficient() => Leaf is Read && Op == Form.Read && Lanes == 1 && Bounds.Low == Bounds.High
        ? Number(Bounds.Low, Unit.D) : this;

    public Range Rounded(BigInteger scale, bool floor = false, bool root = false) {
        var s = To(root ? scale * scale : scale);
        BigInteger End(BigInteger n) => root ? s.Root(n) : floor ? s.Floor(n) : s.Round(n);
        return Bounds.IsEmpty ? Range.Nothing : new(End(Bounds.Low), !root && Plants.Has(Plants.RoundedDown) ? s.Floor(Bounds.High) : End(Bounds.High), Bounds.ExcludesZero && End(1) != 0);
    }

    // Flatten constant constructors before broadcasting a scalar.
    public Formula[] Numbers => Op == Form.Vector ? Parts : [this];
    static Formula Pack(Formula[] lanes) => lanes.Length == 1 ? lanes[0] : Join(null, lanes);
    public Formula Reciprocal() => Pack([.. Numbers.Select(p => Number(p.Bounds.Low * p.Unit.D, p.Unit.N))]);

    // Repeated expressions made only of tracked reads and constants form a square when multiplied.
    // Calls, and memory reads that no fact ties together, may return different values on each evaluation.
    internal bool SameValue(Formula other) => Op == other.Op && Unit == other.Unit && Bounds == other.Bounds && Op switch {
        Form.Read => Reads(this) is { } name && name == Reads(other),
        Form.If => false,
        Form.Number or Form.Add or Form.Sub or Form.Product or Form.Neg or Form.Abs or Form.Min or Form.Max or Form.Vector => Parts.Length == other.Parts.Length && Parts.Zip(other.Parts).All(pair => pair.First.SameValue(pair.Second)),
    };

    public static Formula Binary(Arith op, Formula a, Formula b) {
        if (a.Constant && b.Constant) {
            var (x, y) = (a.Numbers, b.Numbers);
            return Pack([.. Enumerable.Range(0, Math.Max(x.Length, y.Length)).Select(i => {
                var (p, q) = (x[i % x.Length], y[i % y.Length]);
                if (op == Arith.Mul) return Number(p.Bounds.Low * q.Bounds.Low * p.Unit.N * q.Unit.N, p.Unit.D * q.Unit.D);
                var unit = p.With(q);
                return Number(StepRange.Arith(op, p.In(unit), q.In(unit)).Low * unit.N, unit.D);
            })]);
        }
        if (op == Arith.Mul) {
            // Reduce coefficients only after the constant test. Even singleton locals must keep a product divisor variable.
            (a, b) = (a.Coefficient(), b.Coefficient());
            if (a.Op == Form.Number) (a, b) = (b, a);
            // Keep lane products separate so one lane's coefficient does not widen another.
            var product = a.Lanes > 1 && b.Lanes > 1
                ? Across(a.Lanes, i => StepRange.Arith(op, a.Lane(i), b.Lane(i)))
                : StepRange.Arith(op, a.Bounds, b.Bounds);
            if (product.Low < 0 && a.SameValue(b)) product = product with { Low = 0 };
            return new Formula(Form.Product, a.Unit.Times(b.Unit), product, null, a, b).Tight();
        }
        var step = a.With(b);
        var kind = op switch {
            Arith.Add => Form.Add, Arith.Sub => Form.Sub, Arith.Min => Form.Min, Arith.Max => Form.Max,
            Arith.Mul => throw new UnreachableException("a product is formed above"),
            Arith.Div or Arith.Rem or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
                => throw new UnreachableException($"`{op}` is not exact fixed-point arithmetic"),
        };
        // Preserve lane-by-lane bounds when an idle min/max limit was proved per lane.
        var bounds = a.Lanes > 1 && b.Lanes > 1
            ? Across(a.Lanes, i => StepRange.Arith(op, a.Lane(i).Times(a.Count(step)), b.Lane(i).Times(b.Count(step))))
            : StepRange.Arith(op, a.In(step), b.In(step));
        var made = new Formula(kind, step, bounds, null, a, b).Tight();
        if (op is Arith.Min or Arith.Max) {
            // Drop a min/max limit that the other operand is proved never to cross, and keep the min/max for bounds.
            if (Idle(a, b)) return a with { Folded = made };
            if (Idle(b, a)) return b with { Folded = made };
            bool Idle(Formula x, Formula limit) => limit.Constant && x.Lanes >= limit.Lanes && (op == Arith.Min ? x.AtMost(limit) : limit.AtMost(x));
        }
        return made;
    }

    /// <summary>Returns this formula with every variable read widened to its full type domain.</summary>
    public Formula Unasked() => Op switch {
        Form.Number => this,
        Form.Read when Leaf!.Type == Ty.Limbs => this,  // Words hold any value they are given.
        Form.Read => new(Form.Read, Unit, StepRange.Of(Leaf!.Type.Domain, Step.One), Leaf),
        Form.Neg or Form.Abs => A.Unasked().Unary(Op == Form.Abs),
        Form.If or Form.Vector => Join(Leaf, [.. Parts.Select(p => p.Unasked())]),
        Form.Add or Form.Sub or Form.Product or Form.Min or Form.Max => Binary(ArithOf(Op), A.Unasked(), B.Unasked()),
    };

    public Formula Unary(bool abs) {
        if (Constant) return Pack([.. Numbers.Select(p => Number((abs ? BigInteger.Abs(p.Bounds.Low) : -p.Bounds.Low) * p.Unit.N, p.Unit.D))]);
        return new(abs ? Form.Abs : Form.Neg, Unit, UnaryBounds(Bounds, abs), null, this);
    }

    static StepRange UnaryBounds(StepRange bounds, bool abs) {
        var (l, h) = (bounds.Low, bounds.High);
        return bounds.IsEmpty ? bounds : abs ? new StepRange(BigInteger.Max(0, BigInteger.Max(l, -h)), BigInteger.Max(-l, h), bounds.ExcludesZero)
            : new StepRange(-h, -l, bounds.ExcludesZero);
    }

    public static Formula Join(Expr? condition, params Formula[] parts) {
        if (condition is null && parts.All(p => p.Constant)) parts = [.. parts.SelectMany(p => p.Numbers)];
        var step = parts.Where(p => !p.Zero).Select(p => p.Unit).DefaultIfEmpty(new Step(1, 1)).Aggregate((a, b) => a.Common(b));
        var bounds = parts.Select(p => p.In(step)).Aggregate((a, b) => a.Join(b));
        return new(condition is null ? Form.Vector : Form.If, step, bounds, condition, parts);
    }

    public static int Width(Range r) => (int)Math.Max(r.Low.GetBitLength(), r.High.GetBitLength()) + 1;
    /// <summary>Gets whether the words of a comparison hold this value. A value that cannot be negative needs no bit for its sign.</summary>
    public bool IsComparable => At(1) is var all && (all.Low >= 0 ? all.High.GetBitLength() : Width(all)) <= (Op == Form.Product ? MostBits : SumBits);
    public int Bits => Op == Form.Product || Parts.Length == 0 ? Bounds.Width
        : Math.Max(Bounds.Width, Parts.Max(p => p.In(Unit).Width));
    public int EndBits(Step step) {
        var n = Bounds.Times(step.N);
        return Math.Max(Bits, Math.Max((n with { High = n.High + step.D / 2 }).Width, (int)step.D.GetBitLength() + 1));
    }
}

public sealed partial class Checker {
    int? statementStart;

    Expr NamePart(Span part, Ty type, string why, string code = "R016") {
        var name = Fresh("part");
        var text = Text(part);
        var hint = code == "R017" ? $"Cannot prove that the formula is an exact `{type}` value"
            : why == "a decimal in a formula has at most nine places" ? "Decimal in an exact formula exceeds 9 fractional digits"
            : $"Cannot fit the inferred bounds of this calculation in {Formula.MostBits} bits";
        if (statementStart is { } at && at <= part.Start && where != Where.Constant) {
            return Bad(code, part, new(code == "R017" ? $"Cannot prove that the formula is an exact `{type}` value"
                : why == "a decimal in a formula has at most nine places" ? $"{(char.IsAsciiLetter(text[0]) ? "Constant" : "Decimal literal")} {Quoted(text, "here")} has more than 9 fractional digits"
                : why == "this formula" ? $"Cannot fit the inferred bounds of this formula in {Formula.MostBits} bits"
                : why == "this quotient" ? $"Cannot fit the inferred bounds of this quotient in {Formula.MostBits} bits"
                : why == "this comparison" ? $"Cannot fit the operands of this exact comparison in {Formula.MostBits} bits"
                : why == "this root" ? $"Cannot fit the inferred bounds for `sqrt` in {Formula.MostBits} bits"
                : why == "this conversion" ? $"Cannot fit the inferred bounds of this conversion in {Formula.MostBits} bits"
                : why.StartsWith("this ", StringComparison.Ordinal) ? $"Cannot fit the inferred bounds for `{why.Split(' ')[1]}` in {Formula.MostBits} bits"
                : hint) {
                Note = code == "R017" ? $"The other operand is a stored `{type}` value." : why == "a decimal in a formula has at most nine places" ? "Exact formulas allow at most 9 fractional digits." : null,
                Help = code == "R017" || why == "a decimal in a formula has at most nine places"
                    ? $"To round first, bind `let {name}: {type} = {text.ReplaceLineEndings(" ")}` and use `{name}`."
                    : "Narrow the operand ranges or round an intermediate result first with a typed `let`.",
            }, StandAt(at, $"let {name}: {type} = {text}\n  "), Stand(part, name));
        }
        return Bad(code, part, new(hint) {
            Help = where == Where.Constant ? "Round an intermediate value first in a separate typed `const`." : "Narrow the operands or round an intermediate value before using it here.",
        }, Stand(part, Zero(type)));
    }

    static Expr Stored(Expr value) => value is Literal ? value with { Exact = null, LongNumber = null }
        : value.Exact is null ? value : new Retyped(value.Type, value) { Range = value.Range };

    Expr? LongNumber(params Expr[] args) {
        foreach (var e in args) {
            if (e.LongNumber is { } at) return NamePart(at, e.Type, "a decimal in a formula has at most nine places");
        }
        return null;
    }

    Expr Exact(Expr expression, Formula plan, Span part, Ty type) {
        var t = expression.Type.Pir!;
        var scale = Fixed.Scale(t.Kind);
        if (plan.EndBits(plan.To(scale)) > Formula.MostBits) return NamePart(part, type, "this formula");
        if (plan.Constant) {
            var values = plan.Numbers.Select(p => (long)p.Rounded(scale).Saturate(Range.Of(t.Element)).Low);
            return Fixeds(expression.Type, values) with { Exact = plan };
        }
        return expression with { Exact = plan, Range = plan.Rounded(scale).Saturate(Range.Of(t.Element)) };
    }

    Expr FixedArithmetic(Arith op, Ty.Plain type, Expr a, Expr b, Span left, Span right) {
        var (x, y) = (Formula.Of(a), Formula.Of(b));
        var value = new Operate(type, op, Mode.Proved, a, b);
        Formula plan;
        if (op == Arith.Div) {
            if (!y.Constant) {
                // Store the divisor first; keep the numerator's denominator until the final rounding.
                BigInteger scale = Fixed.Scale(type.Type.Kind);
                var (under, whole) = y.WholeLeaf is { } count ? (count.Range, true) : (b.Range, false);
                var step = x.To(whole ? scale : scale * scale);
                if (x.EndBits(step) > Formula.MostBits || Formula.Width(under.Through(d => d * step.D)) > Formula.MostBits)
                    return NamePart(left, a.Type, "this quotient");
                if (x.Bounds.IsEmpty || under.IsEmpty) return value with { Range = Range.Nothing };
                var full = Range.Of(type.Type.Element);
                if (under.Low <= 0 && under.High >= 0) return value with { Range = full };
                var ends = from n in new[] { x.Bounds.Low, x.Bounds.High }
                           from d in new[] { under.Low, under.High }
                           select new Step(step.N, step.D * BigInteger.Abs(d)).Round(n * d.Sign);
                return value with { Range = new Range(ends.Min(), ends.Max()).Saturate(full) };
            }
            plan = Formula.Binary(Arith.Mul, x, y.Reciprocal());
        } else {
            plan = Formula.Binary(op, x, y);
            if (op == Arith.Sub && a.Type.Pir!.Element == b.Type.Pir!.Element) plan = plan with { Bounds = plan.Bounds.Meet(StepRange.Of(Apart(a, b), plan.To(Fixed.Scale(type.Type.Kind)))) };
            if (op == Arith.Add && (Between(a, b) ?? Between(b, a)) is { } hull)
                plan = plan with { Bounds = plan.Bounds.Meet(hull) };
        }
        return SecondFirst(a, b) ? Exact(value, plan, right, b.Type) : Exact(value, plan, left, a.Type);
    }

    /// <summary>Returns whether the second operand should be rounded before the first when their combined formula exceeds 256 bits.</summary>
    /// <remarks>Prefers rounding an unrounded formula over an already-rounded value, and the wider formula of two.</remarks>
    static bool SecondFirst(Expr a, Expr b) => b.Exact is not null && (a.Exact is null || Formula.Of(b).Bits > Formula.Of(a).Bits);

    /// <summary>
    /// Lifts an integer beside a fixed-point number into a formula, converting wider nonliteral integers first.
    /// Skips shaders and integers outside the supported range unless a failure branch can guard the conversion.
    /// </summary>
    /// <param name="asItIs">Allows an active failure branch to handle scalar integers outside the open interval (−2^47, 2^47).</param>
    (Expr A, Expr B) Numbered(Expr a, Expr b, Span left, Span right, Ty? want = null, bool asItIs = false) {
        if (a.Type.Pir is not { } ta || b.Type.Pir is not { } tb) return (a, b);
        if (ta.IsInt && tb.IsFloat) return (AsNumber(a, tb, left), b);
        if (ta.IsFloat && tb.IsInt) return (a, AsNumber(b, ta, right));
        if (where == Where.Shader || !(ta.IsInt && tb.IsFixed || ta.IsFixed && tb.IsInt)) {
            return (a, b);
        }
        return ta.IsInt ? (One(a, tb, left), b) : (a, One(b, ta, right));

        Expr One(Expr e, PType beside, Span at) {
            var most = BigInteger.One << 47;
            if (!e.Range.IsEmpty && !e.Range.Within(new(1 - most, most - 1))) {
                if (!asItIs || failing is null || e.Type.Pir!.IsVector) return e;
                e = Within(e, new(1 - most, most - 1));
            }
            if (Remainderless(e, beside.Element, at) is { } lost) return lost;
            // Unguarded >32-bit locals may span their full type and exceed formula precision; those proved to fit 32 bits lift like `i32`.
            if (e.Type.Pir!.Width > 32 && e is not Literal && !e.Range.Within(new(int.MinValue, int.MaxValue))) return AsNumber(e, beside.Element, at);
            var t = beside.Kind == Kind.Unit64 && want?.Pir?.Kind == Kind.Fixed64 ? PType.Fixed64 : beside.Element;
            var type = new Ty.Plain(t with { Lanes = e.Type.Pir!.Lanes });
            var plan = Formula.Whole(e);
            return (e is Literal ? (Expr)Constant(type.Lane, plan.Rounded(Fixed.Scale(t.Kind)).Saturate(Range.Of(t)).Low) : new Cast(type, ConvertOp.Convert, e)) with {
                Exact = plan, Range = plan.Rounded(Fixed.Scale(t.Kind)).Saturate(Range.Of(t)),
            };
        }
    }

    /// <summary>Up to here <c>float32</c>, with its 24 bits, holds every integer. A wider one could round, so it says <c>float32(...)</c>.</summary>
    const int WholeFloats = 1 << 24;

    /// <summary>
    /// Converts an integer to a fixed-point type or <c>float32</c> when the full range fits without rounding.
    /// Leaves operands unchanged if out of range or in shaders.
    /// </summary>
    Expr AsNumber(Expr e, PType to, Span at) {
        if (to.IsFloat && e.Type.Pir is { IsInt: true } whole && e.Range.Within(new(-WholeFloats, WholeFloats))) {
            return Remainderless(e, to.Element, at) ?? new Cast(new Ty.Plain(to.Element with { Lanes = whole.Lanes }), ConvertOp.Convert, e);
        }
        // Elsewhere a place takes a whole number of another type at exact width (`Fit`). Shaders have none, and take what fits as it is.
        if (where == Where.Shader && to is { IsInt: true, IsVector: false } && e.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } from && from.Type != to && e.Range.Within(Range.Of(to))) {
            return In(e, new Ty.Plain(to));
        }
        if (where == Where.Shader || !to.IsFixed || e.Type.Pir is not { IsInt: true } t) return e;
        var (type, scale) = (new Ty.Plain(to.Element with { Lanes = t.Lanes }), Fixed.Scale(to.Kind));
        var range = e.Range.Through(n => n * scale, e.Range.ExcludesZero);
        if (!range.Within(Range.Of(to.Element))) return e;
        return Remainderless(e, to.Element, at) ?? (e is Literal && !t.IsVector ? Constant(type, range.Low) : new Cast(type, ConvertOp.Convert, e) { Range = range });
    }

    /// <summary>Reports an error for unacknowledged integer division in a fractional expression; otherwise returns null.</summary>
    /// <param name="bare">Enclosing literal expression to wrap in a conversion for the placeholder edit.</param>
    Expr? Remainderless(Expr e, PType beside, Span at, Syntax? bare = null) {
        if (!Divides(e)) return null;
        var (parts, to) = (Text(at), beside.IsFloat ? "float32" : "fixed64");
        return Bad("T001", at, new($"Expected `{beside}`, but {Quoted(parts, "this")} contains integer division") {
            Note = "Integer division drops the remainder.",
            Help = $"Convert the dividend with `{to}(...)` to keep the fraction{(bare is null ? ", or convert the quotient to drop it" : "")}.",
        },
            bare is not { } b ? Stand(at, $"{to}({parts})") : b.Span == at ? Stand(at, "0") : Stand(b.Span, $"{to}({b.Text})"));

        // A name acknowledges the integer result. Look through unbound arithmetic, including 1 / 2.
        static bool Divides(Expr e) => e switch {
            Operate o => o.Op == Arith.Div || Divides(o.A) || Divides(o.B), Cast c => Divides(c.A), Apply a => Divides(a.A), Sequence q => Divides(q.Then),
            Choose c => Divides(c.A) || Divides(c.B), _ => false,
        };
    }

    // Recognizes a + (b - a) * t when a is a repeatable read and t is in [0, 1] before rounding.
    static StepRange? Between(Expr a, Expr product) {
        if (a is not Read || product is not Operate { Op: Arith.Mul } m) return null;
        return Interpolate(m.A, m.B) ?? Interpolate(m.B, m.A);

        StepRange? Interpolate(Expr delta, Expr t) {
            if (delta is not Operate { Op: Arith.Sub } d || d.B != a) return null;
            var f = Formula.Of(t);
            if (f.Bounds.Low < 0 || f.Bounds.High * f.Unit.N > f.Unit.D) return null;
            var step = Formula.Of(a).With(Formula.Of(product));
            var end = Formula.Of(d.A);
            var units = end.Unit.Times(new(step.D, step.N));
            var outside = new StepRange(units.Floor(end.Bounds.Low), -units.Floor(-end.Bounds.High));
            return Formula.Of(a).In(step).Join(outside) with { NotZero = false };
        }
    }

    void NarrowExact(Cmp op, Expr a, Expr b) {
        LearnSide(a, b, op);
        LearnSide(b, a, op.Mirrored);
        void LearnSide(Expr name, Expr other, Cmp relation) {
            var whole = name.Exact?.WholeLeaf;
            name = whole ?? name;
            // Narrow either a named variable or an absolute/signed difference of two matching values.
            if (Named(name) is null && !((name is Apply { Op: UnaryOp.Abs, A: var of } ? of : name) is Operate { Op: Arith.Sub, A: var x, B: var y } && x.Type == name.Type && y.Type == name.Type)) return;
            var f = Formula.Of(other);
            var step = f.To(whole is null ? Formula.ScaleOf(name.Type.Pir!) : 1);
            if (f.Bounds.IsEmpty) {
                Refine(name, Range.Nothing);
                return;
            }
            var (l, h) = (f.Bounds.Low, f.Bounds.High);
            var (floor, ceil) = (step.Floor(h), -step.Floor(-l));
            switch (relation) {
                case Cmp.Lt: Refine(name, new(Range.Any.Low, -step.Floor(-h) - 1)); break;
                case Cmp.Le: Refine(name, new(Range.Any.Low, floor)); break;
                case Cmp.Gt: Refine(name, new(step.Floor(l) + 1, Range.Any.High)); break;
                case Cmp.Ge: Refine(name, new(ceil, Range.Any.High)); break;
                case Cmp.Eq: Refine(name, new(ceil, floor, f.Bounds.ExcludesZero)); break;
                case Cmp.Ne when l == h && floor == ceil: Exclude(name, Range.Exactly(floor)); break;
                case Cmp.Ne: break;
                default: throw new UnreachableException($"`{relation}` names no comparison");
            }
        }
    }
}
