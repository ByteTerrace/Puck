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

internal enum Form { Number, Read, Add, Sub, Product, Neg, Abs, Min, Max, If, Vector, Factor }

// Bounds count whole steps, before rounding or holding. Degree is syntactic, even for a
// variable whose interval happens to be a point. Only a stored leaf asks for a rounded value.
internal sealed record Formula(Form Op, Step Unit, Range Bounds, int Degree, Expr? Leaf = null, params Formula[] Parts) {
    public static Formula Number(BigInteger n, BigInteger d) =>
        new(Form.Number, n.IsZero ? new(1, 1) : Step.Of(BigInteger.Abs(n), d), Range.Exactly(n.Sign), 0);

    public static Formula Stored(Expr e) {
        var scale = Fixed.Scale(e.Type.Pir!.Kind);
        if (e is Literal l) {
            var lane = e.Type.Pir.Element;
            return Pack([.. l.Lanes.Select(x => Number(Literals.Value(lane, x), scale))]);
        }
        return new(Form.Read, new(1, scale), e.Range, 1, e);
    }
    public static Formula Of(Expr e) => e.Exact ?? Stored(e);
    public int Lanes => Op switch {
        Form.Number => 1, Form.Read => Leaf!.Type.Pir!.Lanes,
        Form.Vector => Parts.Sum(p => p.Lanes), Form.Factor => FactorLanes,
        _ => Parts.Max(p => p.Lanes),
    };

    // A constructor can mix products, affine expressions and coefficients. Even a
    // broadcast product can need both its exact and its stored value in one use.
    int FactorLanes { get; init; }
    int RoundMask { get; init; }
    public bool Rounds(int lane) => (RoundMask & (1 << lane)) != 0;

    (int Degree, Range Bounds) Lane(int lane) {
        if (Op == Form.Read || Lanes == 1) return (Degree, Bounds);
        (int Degree, Range Bounds) Aligned(Formula part) {
            var (degree, bounds) = part.Lane(lane);
            return (degree, Times(bounds, part.Count(Unit)));
        }
        if (Op == Form.Vector) {
            foreach (var part in Parts) {
                if (lane < part.Lanes) return Aligned(part);
                lane -= part.Lanes;
            }
        }
        if (Op == Form.Factor) return Aligned(Rounds(lane) ? B : A);
        if (Op == Form.Product) {
            var (x, y) = (A.Lane(lane), B.Lane(lane));
            return (x.Degree + y.Degree, Range.Arith(Arith.Mul, x.Bounds, y.Bounds).Meet(Bounds));
        }
        var (a, left) = Aligned(A);
        if (Op is Form.Neg or Form.Abs) return (a, UnaryBounds(left, Op == Form.Abs));
        var (b, right) = Aligned(B);
        if (Op == Form.If) return (Math.Max(1, Math.Max(a, b)), left.Join(right));
        var op = Op switch { Form.Add => Arith.Add, Form.Sub => Arith.Sub, Form.Min => Arith.Min, _ => Arith.Max };
        return (Math.Max(a, b), Range.Arith(op, left, right).Meet(Bounds));
    }

    public bool AtMost(Formula upper) {
        var step = With(upper);
        if (At(step).High <= upper.At(step).Low) return true;
        for (var i = 0; i < Math.Max(Lanes, upper.Lanes); i++) {
            if (Lane(i).Bounds.High * Count(step) > upper.Lane(i).Bounds.Low * upper.Count(step)) return false;
        }
        return true;
    }

    public Formula Factor(Expr e, Formula other) {
        if (Degree < 2 || other.Degree == 0) return this;
        int lanes = Math.Max(Lanes, other.Lanes), mask = 0;
        for (var i = 0; i < lanes; i++)
            if (Lane(i).Degree == 2 && other.Lane(i).Degree != 0) mask |= 1 << i;
        if (mask == 0) return this;
        var stored = Stored(e);
        if (mask == (1 << lanes) - 1) return stored;
        var unit = With(stored);
        var factor = new Formula(Form.Factor, unit, default, 2, e, this, stored) {
            FactorLanes = lanes, RoundMask = mask,
        };
        return factor with { Bounds = Across(lanes, i => factor.Lane(i).Bounds) };
    }

    static Range Across(int lanes, Func<int, Range> lane) =>
        Enumerable.Range(0, lanes).Select(lane).Aggregate((a, b) => a.Join(b));

    public Formula A => Parts[0];
    public Formula B => Parts[1];
    public bool Zero => Op == Form.Number && Bounds.Low == 0;
    public Step With(Formula b) => Zero ? b.Unit : b.Zero ? Unit : Unit.Common(b.Unit);
    public BigInteger Count(Step step) => Zero ? 0 : Unit.Count(step);
    public Range At(Step step) => Times(Bounds, Count(step));
    public static Range Times(Range range, BigInteger n) => Range.Arith(Arith.Mul, range, Range.Exactly(n));
    public Step To(BigInteger scale) => Unit.Times(new(scale, 1));

    public Range Rounded(BigInteger scale, bool floor = false, bool root = false) {
        var s = To(root ? scale * scale : scale);
        BigInteger End(BigInteger n) => root ? s.Root(n) : floor ? s.Floor(n) : s.Round(n);
        return new(End(Bounds.Low), End(Bounds.High), Bounds.ExcludesZero && End(1) != 0);
    }

    // A constant vector contributes a separate coefficient in each lane and no
    // variable factors. Flatten nested constructors before broadcasting a scalar.
    public Formula[] Numbers => Op == Form.Vector ? Parts : [this];
    static Formula Pack(Formula[] lanes) => lanes.Length == 1 ? lanes[0] : Join(null, lanes);
    public Formula Reciprocal() => Pack([.. Numbers.Select(p => Number(p.Bounds.Low * p.Unit.D, p.Unit.N))]);

    // A repeated affine expression made only from names and numbers is a square
    // when multiplied by itself. Calls and reads through addresses can differ.
    bool SameValue(Formula other) => Op == other.Op && Unit == other.Unit && Bounds == other.Bounds && Op switch {
        Form.Read => Leaf is Read && Leaf == other.Leaf,
        Form.If or Form.Factor => false,
        _ => Parts.Length == other.Parts.Length && Parts.Zip(other.Parts).All(pair => pair.First.SameValue(pair.Second)),
    };

    public static Formula Binary(Arith op, Formula a, Formula b) {
        if (a.Degree == 0 && b.Degree == 0) {
            var (x, y) = (a.Numbers, b.Numbers);
            return Pack([.. Enumerable.Range(0, Math.Max(x.Length, y.Length)).Select(i => {
                var (p, q) = (x[i % x.Length], y[i % y.Length]);
                if (op == Arith.Mul) return Number(p.Bounds.Low * q.Bounds.Low * p.Unit.N * q.Unit.N, p.Unit.D * q.Unit.D);
                var unit = p.With(q);
                return Number(Range.Arith(op, p.At(unit), q.At(unit)).Low * unit.N, unit.D);
            })]);
        }
        if (op == Arith.Mul) {
            // A product in one lane and a large coefficient in another never multiply each other.
            var product = a.Op == Form.Factor || b.Op == Form.Factor
                ? Across(Math.Max(a.Lanes, b.Lanes), i => Range.Arith(op, a.Lane(i).Bounds, b.Lane(i).Bounds))
                : Range.Arith(op, a.Bounds, b.Bounds);
            if (product.Low < 0 && a.SameValue(b)) product = product with { Low = 0 };
            // x(c - x) = c²/4 - (x - c/2)², in the two factors' common steps.
            if (a.Unit == b.Unit && b.Op == Form.Sub && a.SameValue(b.B) && b.A.Op == Form.Number) {
                var c = b.A.At(b.Unit).Low;
                product = product with { High = BigInteger.Min(product.High, c * c / 4) };
            }
            return new(Form.Product, a.Unit.Times(b.Unit), product, Math.Min(2, a.Degree + b.Degree), null, a, b);
        }
        var step = a.With(b);
        var kind = op switch { Arith.Add => Form.Add, Arith.Sub => Form.Sub, Arith.Min => Form.Min, _ => Form.Max };
        return new(kind, step, Range.Arith(op, a.At(step), b.At(step)), Math.Max(a.Degree, b.Degree), null, a, b);
    }

    public Formula Unary(bool abs) {
        if (Degree == 0) return Pack([.. Numbers.Select(p => Number((abs ? BigInteger.Abs(p.Bounds.Low) : -p.Bounds.Low) * p.Unit.N, p.Unit.D))]);
        return new(abs ? Form.Abs : Form.Neg, Unit, UnaryBounds(Bounds, abs), Degree, null, this);
    }

    static Range UnaryBounds(Range bounds, bool abs) {
        var (l, h) = (bounds.Low, bounds.High);
        return abs ? new Range(BigInteger.Max(0, BigInteger.Max(l, -h)), BigInteger.Max(-l, h), bounds.ExcludesZero)
            : new Range(-h, -l, bounds.ExcludesZero);
    }

    public static Formula Join(Expr? condition, params Formula[] parts) {
        var degree = Math.Max(condition is null ? 0 : 1, parts.Max(p => p.Degree));
        if (degree == 0) parts = [.. parts.SelectMany(p => p.Numbers)];
        var step = parts.Where(p => !p.Zero).Select(p => p.Unit).DefaultIfEmpty(new Step(1, 1)).Aggregate((a, b) => a.Common(b));
        var bounds = parts.Select(p => p.At(step)).Aggregate((a, b) => a.Join(b));
        return new(condition is null ? Form.Vector : Form.If, step, bounds, degree, condition, parts);
    }

    public static int Width(Range r) => (int)Math.Max(r.Low.GetBitLength(), r.High.GetBitLength()) + 1;
    public int Bits => Op is Form.Product or Form.Factor || Parts.Length == 0 ? Width(Bounds)
        : Math.Max(Width(Bounds), Parts.Max(p => Width(p.At(Unit))));
    public int EndBits(Step step) {
        var n = Times(Bounds, step.N);
        return Math.Max(Bits, Math.Max(Width(n with { High = n.High + step.D / 2 }), (int)step.D.GetBitLength() + 1));
    }
}

public sealed partial class Checker {
    int? statementStart;

    Expr NamePart(Span part, Ty type, string why) {
        var name = Fresh("part");
        var text = Text(part);
        var hint = $"{why}. Give a part a name to round it first, such as 'let {name}: {type} = {text}'";
        if (statementStart is { } at && at < part.Start && where != Where.Constant) {
            return Bad("R016", part, hint, StandAt(at, $"let {name}: {type} = {text}\n  "), Stand(part, name));
        }
        return Bad("R016", part, hint, Stand(part, Zero(type)));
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
        if (plan.Degree == 0) {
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
            if (y.Degree != 0) {
                // The divisor is stored first. The numerator keeps its denominator to the very end.
                BigInteger scale = Fixed.Scale(type.Type.Kind);
                var step = x.To(scale * scale);
                if (x.EndBits(step) > 192 || Formula.Width(Formula.Times(b.Range, step.D)) > 192)
                    return NamePart(left, a.Type, "this quotient needs more than 192 bits");
                var full = Range.Of(type.Type.Element);
                if (b.Range.Low <= 0 && b.Range.High >= 0) return value with { Range = full };
                var ends = from n in new[] { x.Bounds.Low, x.Bounds.High }
                           from d in new[] { b.Range.Low, b.Range.High }
                           select new Step(step.N, step.D * BigInteger.Abs(d)).Round(n * d.Sign);
                return value with { Range = new Range(ends.Min(), ends.Max()).Saturate(full) };
            }
            plan = Formula.Binary(Arith.Mul, x, y.Reciprocal());
        } else {
            if (op == Arith.Mul) (x, y) = (x.Factor(a, y), y.Factor(b, x));
            plan = Formula.Binary(op, x, y);
            if (op == Arith.Add && (Between(a, b) ?? Between(b, a)) is { } hull)
                plan = plan with { Bounds = plan.Bounds.Meet(hull) };
        }
        return Exact(value, plan, left, a.Type);
    }

    // a + (b - a) * t. Recognize only the same repeatable read and a genuinely affine
    // difference, and test t before rounding. Return the hull in the sum's own units.
    static Range? Between(Expr a, Expr product) {
        if (a is not Read || product is not Operate { Op: Arith.Mul } m) return null;
        return Interpolate(m.A, m.B) ?? Interpolate(m.B, m.A);

        Range? Interpolate(Expr delta, Expr t) {
            if (delta is not Operate { Op: Arith.Sub } d || d.B != a || Formula.Of(delta).Degree > 1) return null;
            var f = Formula.Of(t);
            if (f.Degree > 1 || f.Bounds.Low < 0 || f.Bounds.High * f.Unit.N > f.Unit.D) return null;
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
            if (name is not Read) return;
            var f = Formula.Of(other);
            var step = f.To(Fixed.Scale(name.Type.Pir!.Kind));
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
