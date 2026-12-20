using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Each integer in a formula counts steps of N/D. Keeping N too means that x * 60 / 60
// needs no multiplication and the two sides of a comparison can shed a common factor.
internal readonly record struct Step(BigInteger N, BigInteger D) {
    public static Step Of(BigInteger n, BigInteger d) {
        var g = BigInteger.GreatestCommonDivisor(n, d);
        return new(n / g, d / g);
    }
    public Step Times(Step b) => Of(N * b.N, D * b.D);
    public Step Common(Step b) => new(BigInteger.GreatestCommonDivisor(N, b.N), D / BigInteger.GreatestCommonDivisor(D, b.D) * b.D);
    public BigInteger Count(Step unit) => N * unit.D / (D * unit.N);

    public BigInteger Floor(BigInteger x) => BigInteger.DivRem(x * N, D, out var r) + (r.Sign < 0 ? -1 : 0);
    public BigInteger Round(BigInteger x) {
        var q = BigInteger.DivRem(x * N, D, out var r);
        var c = (2 * BigInteger.Abs(r)).CompareTo(D);
        return c > 0 || c == 0 && !q.IsEven ? q + r.Sign : q;
    }

    // The boundary between q and q+1 is (2q+1)^2 / 4. The result never needs more than 63 bits.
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

internal enum Form { Number, Read, Add, Sub, Product, Neg, Abs, Min, Max, If, Vector }

// Bounds count whole steps before rounding or holding.
internal sealed record Formula(Form Op, Step Unit, Range Bounds, Expr? Leaf = null, params Formula[] Parts) {
    public bool Constant => Op == Form.Number || Op == Form.Vector && Parts.All(p => p.Constant);

    public static Formula Number(BigInteger n, BigInteger d) =>
        new(Form.Number, n.IsZero ? new(1, 1) : Step.Of(BigInteger.Abs(n), d), Range.Exactly(n.Sign));

    public static Formula Stored(Expr e) {
        var scale = Fixed.Scale(e.Type.Pir!.Kind);
        if (e is Literal l) {
            var lane = e.Type.Pir.Element;
            return Pack([.. l.Lanes.Select(x => Number(Literals.Value(lane, x), scale))]);
        }
        return new(Form.Read, new(1, scale), e.Range, e);
    }
    public static Formula Of(Expr e) => e.Exact ?? Stored(e);

    /// <summary>A whole number in a formula: the number that it is, of which nothing is rounded.</summary>
    public static Formula Whole(Expr e) => e is Literal ? Number(e.Range.Low, 1) : new(Form.Read, new(1, 1), e.Range, e);
    /// <summary>The whole number that this is alone, or null.</summary>
    public Expr? WholeLeaf => Op == Form.Read && Leaf!.Type.Pir!.IsInt ? Leaf : null;
    public int Lanes => Op switch {
        Form.Number => 1, Form.Read => Leaf!.Type.Pir!.Lanes,
        Form.Vector => Parts.Sum(p => p.Lanes),
        _ => Parts.Max(p => p.Lanes),
    };

    Range Lane(int lane) {
        if (Op == Form.Read || Lanes == 1) return Bounds;
        Range Aligned(Formula part) => Times(part.Lane(lane), part.Count(Unit));
        if (Op == Form.Vector) {
            foreach (var part in Parts) {
                if (lane < part.Lanes) return Aligned(part);
                lane -= part.Lanes;
            }
        }
        if (Op == Form.Product) return Range.Arith(Arith.Mul, A.Lane(lane), B.Lane(lane)).Meet(Bounds);
        var left = Aligned(A);
        if (Op is Form.Neg or Form.Abs) return UnaryBounds(left, Op == Form.Abs);
        var right = Aligned(B);
        if (Op == Form.If) return left.Join(right);
        var op = Op switch { Form.Add => Arith.Add, Form.Sub => Arith.Sub, Form.Min => Arith.Min, _ => Arith.Max };
        return Range.Arith(op, left, right).Meet(Bounds);
    }

    public bool AtMost(Formula upper) {
        var step = With(upper);
        if (Bounds.IsEmpty || upper.Bounds.IsEmpty || At(step).High <= upper.At(step).Low) return true;
        for (var i = 0; i < Math.Max(Lanes, upper.Lanes); i++) {
            if (Lane(i).High * Count(step) > upper.Lane(i).Low * upper.Count(step)) return false;
        }
        return true;
    }

    static Range Across(int lanes, Func<int, Range> lane) =>
        Enumerable.Range(0, lanes).Select(lane).Aggregate((a, b) => a.Join(b));

    // Arithmetic on ranges forgets that two parts read the same name, and t(1 - t) seems to reach what t alone reaches.
    // Cut the name's range into pieces and that can only go wrong within a piece. The cuts stand at multiples of a power of two,
    // so those of a tighter range, or of more pieces, are cuts of the same pieces: knowing more never proves less.
    const int PieceCount = 64;
    /// <summary>Another number of pieces, for a law. One leaves what spec/lang.md §5 promises.</summary>
    internal static readonly AsyncLocal<int?> Asked = new();

    internal readonly record struct Grid(BigInteger First, int Bits, int Count) {
        public static Grid Over(Range whole, int most) {
            var bits = Math.Max(0, (int)((whole.High - whole.Low) / most).GetBitLength() - 1);
            while (true) {
                var (first, end) = (whole.Low >> bits, -(-whole.High >> bits));
                if (end - first <= most) return new(first, bits, (int)BigInteger.Max(1, end - first));
                bits++;
            }
        }
        // Neighbours share an end.
        public Range At(int i) => new((First + i) << Bits, (First + i + 1) << Bits);
    }

    (Grid Grid, Range[] Pieces)? cut;

    /// <summary>The name that a formula reads and is, or the one for what a place in memory holds. A choice has its condition for a leaf, and is none.</summary>
    internal static Place? Reads(Formula f) => f.Op == Form.Read ? Checker.Named(f.Leaf!) : null;

    // The one name it reads, where it reads no other and nothing but names and numbers, and all that its reads may be.
    Place? Name => Op switch {
        Form.Read => Reads(this),
        Form.Number or Form.Vector => null,
        _ => Parts.Where(p => p.Op != Form.Number).Select(p => p.Name).Distinct().ToArray() is [{ } name] ? name : null,
    };
    Range Reach => Op == Form.Read ? Bounds : Parts.Where(p => p.Op != Form.Number).Aggregate(Range.Nothing, (all, p) => all.Join(p.Reach));

    Range[] Pieces(Grid grid) {
        if (cut is { } had && had.Grid == grid) return had.Pieces;
        Range[] Aligned(Formula part) => [.. part.Pieces(grid).Select(p => Times(p, part.Count(Unit)))];
        Range[] Each(Range[] a, Range[] b, Func<Range, Range, Range> both) =>
            [.. Enumerable.Range(0, Math.Max(a.Length, b.Length)).Select(i => both(a[i % a.Length], b[i % b.Length]).Meet(Bounds))];
        Range[] made = Op switch {
            Form.Number => [Bounds],
            Form.Read => [.. Enumerable.Range(0, grid.Count).Select(i => grid.At(i).Meet(Bounds))],
            Form.Product => Each(A.Pieces(grid), B.Pieces(grid), (p, q) => Range.Arith(Arith.Mul, p, q)),
            Form.Neg or Form.Abs => [.. A.Pieces(grid).Select(p => UnaryBounds(p, Op == Form.Abs))],
            Form.If => Each(Aligned(A), Aligned(B), (p, q) => p.Join(q)),
            _ => Each(Aligned(A), Aligned(B), (p, q) => Range.Arith(Op switch { Form.Add => Arith.Add, Form.Sub => Arith.Sub, Form.Min => Arith.Min, _ => Arith.Max }, p, q)),
        };
        cut = (grid, made);
        return made;
    }

    // Only where both parts read a name can the pieces or the polynomial say more.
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
    public Range At(Step step) => Times(Bounds, Count(step));
    public static Range Times(Range range, BigInteger n) => Range.Arith(Arith.Mul, range, Range.Exactly(n));
    public Step To(BigInteger scale) => Unit.Times(new(scale, 1));
    public bool BetweenSteps(BigInteger scale) {
        var d = To(scale).D;
        if (d.IsOne) return false;
        if (Bounds.Low == Bounds.High) return Bounds.Low % d != 0;
        // The two halves of one value share the same numerator.
        if (Op is Form.Add or Form.Sub && A.SameValue(B)) return Op == Form.Add && A.BetweenSteps(2 * scale);
        return true;
    }

    // A local known to hold one value costs no more bits as a coefficient than
    // that value written out. Never elide an access through memory or a call.
    Formula Coefficient() => Leaf is Read && Op == Form.Read && Lanes == 1 && Bounds.Low == Bounds.High
        ? Number(Bounds.Low, Unit.D) : this;

    public Range Rounded(BigInteger scale, bool floor = false, bool root = false) {
        var s = To(root ? scale * scale : scale);
        BigInteger End(BigInteger n) => root ? s.Root(n) : floor ? s.Floor(n) : s.Round(n);
        return Bounds.Through(End, Bounds.ExcludesZero && End(1) != 0);
    }

    // Flatten constant constructors before broadcasting a scalar.
    public Formula[] Numbers => Op == Form.Vector ? Parts : [this];
    static Formula Pack(Formula[] lanes) => lanes.Length == 1 ? lanes[0] : Join(null, lanes);
    public Formula Reciprocal() => Pack([.. Numbers.Select(p => Number(p.Bounds.Low * p.Unit.D, p.Unit.N))]);

    // A repeated expression made only from names and numbers is a square
    // when multiplied by itself. Calls can differ, and so can reads of memory that nothing says are of one value.
    internal bool SameValue(Formula other) => Op == other.Op && Unit == other.Unit && Bounds == other.Bounds && Op switch {
        Form.Read => Reads(this) is { } name && name == Reads(other),
        Form.If => false,
        _ => Parts.Length == other.Parts.Length && Parts.Zip(other.Parts).All(pair => pair.First.SameValue(pair.Second)),
    };

    public static Formula Binary(Arith op, Formula a, Formula b) {
        if (a.Constant && b.Constant) {
            var (x, y) = (a.Numbers, b.Numbers);
            return Pack([.. Enumerable.Range(0, Math.Max(x.Length, y.Length)).Select(i => {
                var (p, q) = (x[i % x.Length], y[i % y.Length]);
                if (op == Arith.Mul) return Number(p.Bounds.Low * q.Bounds.Low * p.Unit.N * q.Unit.N, p.Unit.D * q.Unit.D);
                var unit = p.With(q);
                return Number(Range.Arith(op, p.At(unit), q.At(unit)).Low * unit.N, unit.D);
            })]);
        }
        if (op == Arith.Mul) {
            // Reduce after testing for a constant expression. A product of locals
            // is still a variable divisor even if both ranges are singletons.
            (a, b) = (a.Coefficient(), b.Coefficient());
            if (a.Op == Form.Number) (a, b) = (b, a);
            // A product in one lane and a large coefficient in another never multiply each other.
            var product = a.Lanes > 1 && b.Lanes > 1
                ? Across(a.Lanes, i => Range.Arith(op, a.Lane(i), b.Lane(i)))
                : Range.Arith(op, a.Bounds, b.Bounds);
            if (product.Low < 0 && a.SameValue(b)) product = product with { Low = 0 };
            return new Formula(Form.Product, a.Unit.Times(b.Unit), product, null, a, b).Tight();
        }
        var step = a.With(b);
        if (op is Arith.Min or Arith.Max) {
            // A limit that its other side is proved never to pass is no work.
            if (Idle(a, b)) return a;
            if (Idle(b, a)) return b;
            bool Idle(Formula x, Formula limit) => limit.Constant && x.Lanes >= limit.Lanes && (op == Arith.Min ? x.AtMost(limit) : limit.AtMost(x));
        }
        var kind = op switch { Arith.Add => Form.Add, Arith.Sub => Form.Sub, Arith.Min => Form.Min, _ => Form.Max };
        // What a limit was dropped for is proved lane by lane, so the bounds know as much.
        var bounds = a.Lanes > 1 && b.Lanes > 1
            ? Across(a.Lanes, i => Range.Arith(op, Times(a.Lane(i), a.Count(step)), Times(b.Lane(i), b.Count(step))))
            : Range.Arith(op, a.At(step), b.At(step));
        return new Formula(kind, step, bounds, null, a, b).Tight();
    }

    /// <summary>The same without what a condition says of its names: each read may be all that its type holds.</summary>
    public Formula Unasked() => Op switch {
        Form.Number => this,
        Form.Read => new(Form.Read, Unit, Leaf!.Type.Domain, Leaf),
        Form.Neg or Form.Abs => A.Unasked().Unary(Op == Form.Abs),
        Form.If or Form.Vector => Join(Leaf, [.. Parts.Select(p => p.Unasked())]),
        _ => Binary(Op switch { Form.Add => Arith.Add, Form.Sub => Arith.Sub, Form.Product => Arith.Mul, Form.Min => Arith.Min, _ => Arith.Max }, A.Unasked(), B.Unasked()),
    };

    public Formula Unary(bool abs) {
        if (Constant) return Pack([.. Numbers.Select(p => Number((abs ? BigInteger.Abs(p.Bounds.Low) : -p.Bounds.Low) * p.Unit.N, p.Unit.D))]);
        return new(abs ? Form.Abs : Form.Neg, Unit, UnaryBounds(Bounds, abs), null, this);
    }

    static Range UnaryBounds(Range bounds, bool abs) {
        var (l, h) = (bounds.Low, bounds.High);
        return bounds.IsEmpty ? bounds : abs ? new Range(BigInteger.Max(0, BigInteger.Max(l, -h)), BigInteger.Max(-l, h), bounds.ExcludesZero)
            : new Range(-h, -l, bounds.ExcludesZero);
    }

    public static Formula Join(Expr? condition, params Formula[] parts) {
        if (condition is null && parts.All(p => p.Constant)) parts = [.. parts.SelectMany(p => p.Numbers)];
        var step = parts.Where(p => !p.Zero).Select(p => p.Unit).DefaultIfEmpty(new Step(1, 1)).Aggregate((a, b) => a.Common(b));
        var bounds = parts.Select(p => p.At(step)).Aggregate((a, b) => a.Join(b));
        return new(condition is null ? Form.Vector : Form.If, step, bounds, condition, parts);
    }

    public static int Width(Range r) => (int)Math.Max(r.Low.GetBitLength(), r.High.GetBitLength()) + 1;
    public int Bits => Op == Form.Product || Parts.Length == 0 ? Width(Bounds)
        : Math.Max(Width(Bounds), Parts.Max(p => Width(p.At(Unit))));
    public int EndBits(Step step) {
        var n = Times(Bounds, step.N);
        return Math.Max(Bits, Math.Max(Width(n with { High = n.High + step.D / 2 }), (int)step.D.GetBitLength() + 1));
    }
}

public sealed partial class Checker {
    int? statementStart;

    Expr NamePart(Span part, Ty type, string why, string code = "R016") {
        var name = Fresh("part");
        var text = Text(part);
        var hint = $"{why}. Round it first with 'let {name}: {type} = {text.ReplaceLineEndings(" ")}'";
        if (statementStart is { } at && at <= part.Start && where != Where.Constant) {
            return Bad(code, part, hint, StandAt(at, $"let {name}: {type} = {text}\n  "), Stand(part, name));
        }
        return Bad(code, part, hint, Stand(part, Zero(type)));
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
        if (plan.EndBits(plan.To(scale)) > 192) return NamePart(part, type, "this formula needs more than 192 bits");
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
                // The divisor is stored first. The numerator keeps its denominator to the very end.
                BigInteger scale = Fixed.Scale(type.Type.Kind);
                var (under, whole) = y.WholeLeaf is { } count ? (count.Range, true) : (b.Range, false);
                var step = x.To(whole ? scale : scale * scale);
                if (x.EndBits(step) > 192 || Formula.Width(Formula.Times(under, step.D)) > 192)
                    return NamePart(left, a.Type, "this quotient needs more than 192 bits");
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
            if (op == Arith.Sub && a.Type == b.Type) plan = plan with { Bounds = plan.Bounds.Meet(Apart(a, b)) };
            if (op == Arith.Add && (Between(a, b) ?? Between(b, a)) is { } hull)
                plan = plan with { Bounds = plan.Bounds.Meet(hull) };
        }
        return SecondFirst(a, b) ? Exact(value, plan, right, b.Type) : Exact(value, plan, left, a.Type);
    }

    /// <summary>Which of two sides to round first where both together are too long: one that is a formula yet, since a name is rounded, and of two the longer.</summary>
    static bool SecondFirst(Expr a, Expr b) => b.Exact is not null && (a.Exact is null || Formula.Of(b).Bits > Formula.Of(a).Bits);

    /// <summary>
    /// A whole number beside a fixed one as the number that it is, so that <c>speed * i</c> needs no conversion. Both stay as they are where it may be more
    /// than a fixed64 holds, and in a shader, whose numbers round.
    /// </summary>
    /// <param name="asItIs">Whether the sides are sums that are worked out as they are. Before an else one that a fixed64 does not hold goes there.</param>
    (Expr A, Expr B) Numbered(Expr a, Expr b, Span left, Span right, Ty? want = null, bool asItIs = false) {
        if (where == Where.Shader || a.Type.Pir is not { } ta || b.Type.Pir is not { } tb || !(ta.IsInt && tb.IsFixed || ta.IsFixed && tb.IsInt)) {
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
            // Where code runs before its condition is asked, a name may be all that its type holds, and 64 bits are more than a formula reckons with.
            if (e.Type.Pir!.Width > 32 && e is not Literal) return AsNumber(e, beside.Element, at);
            var t = beside.Kind == Kind.Unit64 && want?.Pir?.Kind == Kind.Fixed64 ? PType.Fixed64 : beside.Element;
            var type = new Ty.Plain(t with { Lanes = e.Type.Pir!.Lanes });
            var plan = Formula.Whole(e);
            return (e is Literal ? (Expr)Constant(type.Lane, plan.Rounded(Fixed.Scale(t.Kind)).Saturate(Range.Of(t)).Low) : new Cast(type, ConvertOp.Convert, e)) with {
                Exact = plan, Range = plan.Rounded(Fixed.Scale(t.Kind)).Saturate(Range.Of(t)),
            };
        }
    }

    /// <summary>
    /// A whole number where a fixed one is wanted, as that one: nothing is rounded, so nothing has to be said. It stays what it is where its range
    /// is not proved to lie within the type, and in a shader, whose numbers round.
    /// </summary>
    Expr AsNumber(Expr e, PType to, Span at) {
        if (where == Where.Shader || !to.IsFixed || e.Type.Pir is not { IsInt: true } t) return e;
        var (type, scale) = (new Ty.Plain(to.Element with { Lanes = t.Lanes }), Fixed.Scale(to.Kind));
        var range = e.Range.Through(n => n * scale, e.Range.ExcludesZero);
        if (!range.Within(Range.Of(to.Element))) return e;
        return Remainderless(e, to.Element, at) ?? (e is Literal && !t.IsVector ? Constant(type, range.Low) : new Cast(type, ConvertOp.Convert, e) { Range = range });
    }

    /// <summary>The refusal of a quotient of whole numbers where a fixed one is meant, or null. Around bare numbers a conversion says nothing, so <paramref name="bare"/> is what to convert instead.</summary>
    Expr? Remainderless(Expr e, PType beside, Span at, Syntax? bare = null) {
        if (!Divides(e)) return null;
        var (parts, to) = (Text(at), beside.IsFloat ? "float32" : "fixed64");
        return Bad("T001", at, $"expected {beside}, found the quotient of whole numbers '{parts}': whole-number division drops the remainder; convert the dividend with {to}(...) to keep the fraction{(bare is null ? ", or the quotient to drop it" : "")}",
            bare is not { } b ? Stand(at, $"{to}({parts})") : b.Span == at ? Stand(at, "0") : Stand(b.Span, $"{to}({b.Text})"));

        // Nobody may miss that 1 / 2 is nothing. Behind a name it was said to be a whole number.
        static bool Divides(Expr e) => e switch {
            Operate o => o.Op == Arith.Div || Divides(o.A) || Divides(o.B), Cast c => Divides(c.A), Apply a => Divides(a.A), Sequence q => Divides(q.Then),
            Choose c => Divides(c.A) || Divides(c.B), _ => false,
        };
    }

    // a + (b - a) * t. Recognize only the same repeatable read and test t before rounding.
    static Range? Between(Expr a, Expr product) {
        if (a is not Read || product is not Operate { Op: Arith.Mul } m) return null;
        return Interpolate(m.A, m.B) ?? Interpolate(m.B, m.A);

        Range? Interpolate(Expr delta, Expr t) {
            if (delta is not Operate { Op: Arith.Sub } d || d.B != a) return null;
            var f = Formula.Of(t);
            if (f.Bounds.Low < 0 || f.Bounds.High * f.Unit.N > f.Unit.D) return null;
            var step = Formula.Of(a).With(Formula.Of(product));
            var end = Formula.Of(d.A);
            var units = end.Unit.Times(new(step.D, step.N));
            var outside = new Range(units.Floor(end.Bounds.Low), -units.Floor(-end.Bounds.High));
            return Formula.Of(a).At(step).Join(outside) with { NotZero = false };
        }
    }

    void NarrowExact(Cmp op, Expr a, Expr b) {
        LearnSide(a, b, op);
        LearnSide(b, a, op switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, _ => op });
        void LearnSide(Expr name, Expr other, Cmp relation) {
            var whole = name.Exact?.WholeLeaf;
            name = whole ?? name;
            // A number, or a difference of two, whatever its sign.
            if (Named(name) is null && !((name is Apply { Op: UnaryOp.Abs, A: var of } ? of : name) is Operate { Op: Arith.Sub, A: var x, B: var y } && x.Type == name.Type && y.Type == name.Type)) return;
            var f = Formula.Of(other);
            var step = f.To(whole is null ? Fixed.Scale(name.Type.Pir!.Kind) : 1);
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
            }
        }
    }
}
