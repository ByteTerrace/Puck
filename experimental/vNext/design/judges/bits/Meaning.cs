using System.Numerics; using Puck.Formats; using Puck.Pir; using PRegion = Puck.Pir.Region;
// What PIR means, over decision diagrams, by spec/pir.md and spec/arithmetic.md: each value a vector of bits, lowest
// first, as wide as its type. It is written apart from the compiler's interpreter and shares no code with it.
//
// Every claim the PIR makes is a duty here, never a fact: a `prove`, an exact `add sub mul shl neg abs`, a shift count
// below the width, a nonzero divisor, clamp limits in order. `Bad` gathers the inputs on a way where one fails, and
// `Claims` says which. What is not modelled throws Unknown: a guess is never made.
public sealed class Unknown(string why) : Exception(why);

/// `callee` finds a called function from the module of its caller: the function and the module it lies in.
public sealed class Meaning(Bdd b, Func<string, string, (Function F, string Module)?> callee, string module, int budget = 64) {
    public int Bad = Bdd.False;
    public readonly List<(string What, int Where)> Claims = [];
    int depth;
    string here = module;

    public static int Width(PType t) => t.Kind == Kind.Bool ? 1 : t.IsVector || !(t.IsInt) || t.Width > 64 ? throw new Unknown($"a value of {t}") : t.Width;
    static BigInteger Low(PType t) => t.Kind == Kind.Bool ? 0 : t.IsSigned ? -(BigInteger.One << t.Width - 1) : 0;
    static BigInteger High(PType t) => t.Kind == Kind.Bool ? 1 : t.IsSigned ? (BigInteger.One << t.Width - 1) - 1 : (BigInteger.One << t.Width) - 1;
    Whole Of(int[] v, PType t) => t.IsSigned ? Whole.Signed(b, v) : Whole.Unsigned(b, v);
    int Fits(Whole x, PType t) => x.Same(x.Within(Low(t), High(t)));
    static int[] Cut(Whole x, int w) => x.Low(w);
    void Claim(int path, int holds, string what) {
        var fails = b.And(path, holds ^ 1);
        if (fails == Bdd.False) return;
        Bad = b.Or(Bad, fails); Claims.Add((what, fails));
    }

    /// Gives the results of `f` on these arguments, where `path` holds.
    public int[][] Run(Function f, int[][] args, int path) {
        if (++depth > 8) throw new Unknown("calls nested more than 8 deep");
        try {
            var values = new Dictionary<string, (int[] Bits, PType Type)>(StringComparer.Ordinal);
            foreach (var (p, a) in f.Params.Zip(args)) { Width(p.Type); values[p.Name] = (a, p.Type); }
            var ret = Region(f.Body, values, path, out var _);
            return ret ?? throw new Unknown("a function body that does not return");
        } finally { depth--; }
    }

    int[] Get(Dictionary<string, (int[] Bits, PType Type)> v, Value x) => v.TryGetValue(x.Name, out var k) ? k.Bits : throw new Unknown($"%{x.Name} is not defined");

    /// Runs a region; gives what `return` gives, or null after a `yield` (whose values come back in `yields`).
    int[][]? Region(PRegion r, Dictionary<string, (int[] Bits, PType Type)> v, int path, out int[][]? yields) {
        yields = null;
        foreach (var i in r.Body) {
            if (path == Bdd.False) { yields = []; return null; }
            switch (i) {
                case Return x: return [.. x.Values.Select(y => Get(v, y))];
                case Yield x: yields = [.. x.Values.Select(y => Get(v, y))]; return null;
                case Next x: yields = [.. x.Values.Select(y => Get(v, y)), x.While is null ? [Bdd.True] : Get(v, x.While)]; return null;
                case Loop l: {
                    // Turn by turn, while some input still turns, up to the budget: a value is what the turn that stopped gave.
                    if (l.Bound <= 0 || l.Bound > budget) throw new Unknown(l.Bound <= 0 ? "an unbounded loop" : $"a loop of up to {l.Bound} turns, past the budget of {budget}");
                    var carries = l.Inits.Select(y => Get(v, y)).ToArray(); var results = carries; var active = path;
                    var first = l.Index ? 1 : 0;
                    for (var turn = 0L; turn < l.Bound && active != Bdd.False; turn++) {
                        var inner = new Dictionary<string, (int[], PType)>(v, StringComparer.Ordinal);
                        if (l.Index) inner[l.Body.Params[0].Name] = (Vec.Of((ulong)turn, 32), PType.Of(Kind.U32));
                        for (var k = 0; k < carries.Length; k++) inner[l.Body.Params[first + k].Name] = (carries[k], l.Body.Params[first + k].Type);
                        if (Region(l.Body, inner, active, out var next) is not null) throw new Unknown("a return inside a loop");
                        if (next is null || next.Length == 0) break;
                        var more = next[^1][0]; var stop = turn == l.Bound - 1 ? active : b.And(active, more ^ 1);
                        if (l.Ends && turn == l.Bound - 1) Claim(active, more ^ 1, "the loop ends by its bound");
                        var given = next[..^1];
                        results = [.. results.Select((r, k) => r.Select((e, n) => b.Pick(stop, given[k][n], e)).ToArray())];
                        carries = given; active = b.And(active, more);
                    }
                    for (var k = 0; k < l.Results.Count; k++) v[l.Results[k].Name] = (results[k], l.Results[k].Type);
                    break;
                }
                case If x: {
                    var c = Get(v, x.Cond)[0];
                    var then = new Dictionary<string, (int[], PType)>(v, StringComparer.Ordinal); var other = new Dictionary<string, (int[], PType)>(v, StringComparer.Ordinal);
                    var a = Region(x.Then, then, b.And(path, c), out var ya);
                    int[][]? e = null, ye = null;
                    if (x.Else is { } el) e = Region(el, other, b.And(path, c ^ 1), out ye);
                    if (a is not null || e is not null) throw new Unknown("a return inside an if");
                    for (var k = 0; k < x.Results.Count; k++) {
                        var t = ya is { Length: > 0 } ? ya[k] : null; var f = ye is { Length: > 0 } ? ye[k] : null;
                        var bits = t is null ? f ?? new int[Width(x.Results[k].Type)].Select(_ => Bdd.False).ToArray() : f is null ? t : [.. t.Select((p, n) => b.Pick(c, p, f[n]))];
                        v[x.Results[k].Name] = (bits, x.Results[k].Type);
                    }
                    break;
                }
                default: foreach (var (name, bits, type) in Step(i, v, path)) v[name] = (bits, type); break;
            }
        }
        throw new Unknown("a region without an end");
    }

    IEnumerable<(string, int[], PType)> Step(Instr i, Dictionary<string, (int[] Bits, PType Type)> v, int path) {
        PType T(Value x) { Width(x.Type); return x.Type; }
        switch (i) {
            case Const c: { var t = T(c.Result); var n = c.Lanes[0]; var w = Width(t); return [(c.Result.Name, Vec.Of((ulong)(n & ulong.MaxValue), w), t)]; }
            case Prove p: {
                var t = T(p.Result); var x = Of(Get(v, p.A), t);
                Claim(path, x.Same(x.Within(p.Low, p.High)), $"prove %{p.A.Name} in {p.Low}..={p.High}");
                if (p.NotZero) Claim(path, x.Same(Whole.Of(b, 0)) ^ 1, $"prove %{p.A.Name} is not zero");
                return [(p.Result.Name, Get(v, p.A), t)];
            }
            case Binary x: return [(x.Result.Name, Arith(x, v, path), T(x.Result))];
            case Compare x: {
                var t = T(x.A); var (p, q) = (Of(Get(v, x.A), t), Of(Get(v, x.B), t));
                var r = x.Op switch { Cmp.Eq => p.Same(q), Cmp.Ne => p.Same(q) ^ 1, Cmp.Lt => p.Less(q), Cmp.Ge => p.Less(q) ^ 1, Cmp.Gt => q.Less(p), _ => q.Less(p) ^ 1 };
                return [(x.Result.Name, [r], PType.Bool)];
            }
            case Select x: { var c = Get(v, x.Cond)[0]; var (p, q) = (Get(v, x.A), Get(v, x.B)); return [(x.Result.Name, [.. p.Select((e, n) => b.Pick(c, e, q[n]))], T(x.Result))]; }
            case Clamp x: {
                var t = T(x.Result); var (y, lo, hi) = (Of(Get(v, x.X), t), Of(Get(v, x.Lo), t), Of(Get(v, x.Hi), t));
                Claim(path, hi.Less(lo) ^ 1, "clamp limits in order");
                var up = lo.If(y.Less(lo), y); return [(x.Result.Name, Cut(hi.If(hi.Less(up), up), Width(t)), t)];
            }
            case Unary x: return [(x.Result.Name, Unary(x, v, path), T(x.Result))];
            case Conversion x: {
                var (from, to) = (T(x.A), T(x.Result)); var a = Of(Get(v, x.A), from);
                switch (x.Op) {
                    case ConvertOp.Wrap: return [(x.Result.Name, Cut(a, Width(to)), to)];
                    case ConvertOp.Narrow: return [(x.Result.Name, Cut(a.Within(Low(to), High(to)), Width(to)), to)];
                    case ConvertOp.Convert: Claim(path, Fits(a, to), $"convert %{x.A.Name} to {to} keeps its value"); return [(x.Result.Name, Cut(a, Width(to)), to)];
                    default: throw new Unknown($"{x.Op} of {from} to {to}");
                }
            }
            case Deposit d: return [(d.Result.Name, Scatter(Get(v, d.Bits), Get(v, d.Mask), d.Extracts), T(d.Result))];
            case Call c: {
                var (f, there) = callee(here, c.Callee) ?? throw new Unknown($"a call of @{c.Callee}, whose PIR is not at hand");
                var was = here; here = there;
                try { var got = Run(f, [.. c.Args.Select(a => Get(v, a))], path); return [.. c.Results.Select((r, n) => (r.Name, got[n], T(r)))]; } finally { here = was; }
            }
            default: throw new Unknown($"{i.GetType().Name} is not modelled");
        }
    }

    /// A plant in the meaning: each set bit of the mask takes the source bit one place too high.
    public static bool Shifted = Environment.GetEnvironmentVariable("MEANING_SHIFTED") is not null;
    // `bits.deposit` and `bits.extract` (spec/pir.md §3): the low bits of `a` placed at the set bits of `m`, or the bits of
    // `a` under `m` gathered low, lowest first. Each result bit is built as a walk down the mask that carries c, how many
    // of its bits so far are set: for a deposit, bit i is m[i] and a[c] once the walk reaches i; for an extract, bit k is
    // a[j] at the first set bit j where c is k. Machine.cs counts in a binary number instead.
    public int[] Scatter(int[] a, int[] m, bool extracts) {
        var w = a.Length; var r = new int[w];
        for (var t = 0; t < w; t++) {
            // at[c]: what the walk gives from the place it has reached, with c set bits behind it.
            var at = new int[w + 1];
            if (!extracts) {
                for (var c = 0; c <= t; c++) at[c] = a[Shifted ? Math.Min(c + 1, w - 1) : c];
                for (var j = t - 1; j >= 0; j--) for (var c = 0; c <= j; c++) at[c] = b.Pick(m[j], at[c + 1], at[c]);
                r[t] = b.And(m[t], at[0]);
            } else {
                Array.Fill(at, Bdd.False);
                for (var j = w - 1; j >= 0; j--) for (var c = 0; c <= Math.Min(j, t); c++) at[c] = b.Pick(m[j], c == t ? a[j] : at[c + 1], at[c]);
                r[t] = at[0];
            }
        }
        return r;
    }

    int[] Arith(Binary x, Dictionary<string, (int[] Bits, PType Type)> v, int path) {
        var t = x.Result.Type; var w = Width(t);
        if (t.Kind == Kind.Bool) {
            var (p, q) = (Get(v, x.A)[0], Get(v, x.B)[0]);
            return x.Op switch { Puck.Pir.Arith.And => [b.And(p, q)], Puck.Pir.Arith.Or => [b.Or(p, q)], Puck.Pir.Arith.Xor => [b.Xor(p, q)], _ => throw new Unknown($"{x.Op} of bool") };
        }
        var (ra, rb) = (Get(v, x.A), Get(v, x.B)); var (a, c) = (Of(ra, t), Of(rb, x.B.Type));
        Whole Exact(Whole e, string what) {
            if (x.Mode == Mode.Sat) return e.Within(Low(t), High(t));
            if (x.Mode == Mode.Proved) Claim(path, Fits(e, t), $"{what} fits {t}");
            return e;
        }
        int[] Shift(bool left) {
            var n = rb; Claim(path, Of(n, x.B.Type).Less(Whole.Of(b, w)), $"{(left ? "shl" : "shr")} by %{x.B.Name} below {w}");
            if (Of(n, x.B.Type).Negative is var neg && neg != Bdd.False) Claim(path, neg ^ 1, $"shift by %{x.B.Name} not below zero");
            var r = a;
            for (var k = 0; 1 << k < w; k++) { var moved = left ? r.Times(1 << k) : r.Over(1 << k); r = moved.If(n[k], r); }
            return left ? Cut(Exact(r, $"shl of %{x.A.Name}"), w) : Cut(r, w);
        }
        switch (x.Op) {
            case Puck.Pir.Arith.Add: return Cut(Exact(a + c, "add"), w);
            case Puck.Pir.Arith.Sub: return Cut(Exact(a - c, "sub"), w);
            case Puck.Pir.Arith.Mul: {
                if (!Cpus.Plain(rb) && !Cpus.Plain(ra)) throw new Unknown("a product of two unknowns");
                var (k, y) = Cpus.Plain(rb) ? (Cpus.Number(rb, x.B.Type.IsSigned), a) : (Cpus.Number(ra, x.A.Type.IsSigned), c);
                var sum = Whole.Of(b, 0); var size = BigInteger.Abs(k);
                for (var i = 0; size >> i != 0; i++) if ((size >> i & 1) == 1) sum += y.Times(i);
                return Cut(Exact(k < 0 ? Whole.Of(b, 0) - sum : sum, "mul"), w);
            }
            case Puck.Pir.Arith.And: return [.. ra.Select((p, n) => b.And(p, rb[n]))];
            case Puck.Pir.Arith.Or: return [.. ra.Select((p, n) => b.Or(p, rb[n]))];
            case Puck.Pir.Arith.Xor: return [.. ra.Select((p, n) => b.Xor(p, rb[n]))];
            case Puck.Pir.Arith.Min: return Cut(a.If(a.Less(c), c), w);
            case Puck.Pir.Arith.Max: return Cut(c.If(a.Less(c), a), w);
            case Puck.Pir.Arith.Shl: return Shift(true);
            case Puck.Pir.Arith.Shr: return Shift(false);
            case Puck.Pir.Arith.Rotl or Puck.Pir.Arith.Rotr: {
                var r = ra;
                for (var k = 0; 1 << k < w; k++) { var by = x.Op == Puck.Pir.Arith.Rotl ? 1 << k : w - (1 << k); var u = r; r = [.. u.Select((p, n) => b.Pick(rb[k], u[(n - by + w) % w], p))]; }
                return r;
            }
            case Puck.Pir.Arith.Div or Puck.Pir.Arith.Rem: {
                Claim(path, c.Same(Whole.Of(b, 0)) ^ 1, $"divisor %{x.B.Name} is not zero");
                if (!Cpus.Plain(rb)) throw new Unknown("a division by an unknown");
                var d = Cpus.Number(rb, x.B.Type.IsSigned);
                if (d <= 0 || !BigInteger.IsPow2(d)) throw new Unknown($"a division by {d}");
                var s = (int)BigInteger.Log2(d); var mag = (Whole.Of(b, 0) - a).If(a.Negative, a); var q = mag.Over(s); var quot = (Whole.Of(b, 0) - q).If(a.Negative, q);
                return Cut(x.Op == Puck.Pir.Arith.Div ? quot : a - quot.Times(s), w);
            }
            default: throw new Unknown($"{x.Op} is not modelled");
        }
    }

    int[] Unary(Unary x, Dictionary<string, (int[] Bits, PType Type)> v, int path) {
        var t = x.A.Type; var ra = Get(v, x.A); var w = Width(t);
        if (t.Kind == Kind.Bool && x.Op == UnaryOp.Not) return [ra[0] ^ 1];
        var a = Of(ra, t);
        Whole Fit(Whole e, string what) { Claim(path, Fits(e, t), $"{what} fits {t}"); return e; }
        Whole Count(bool low) { var r = Whole.Of(b, w); for (var i = w - 1; i >= 0; i--) r = Whole.Of(b, i).If(ra[low ? i : w - 1 - i], r); return r; }
        return x.Op switch {
            UnaryOp.Not => [.. ra.Select(Bdd.Not)],
            UnaryOp.Neg => Cut(Fit(Whole.Of(b, 0) - a, "neg"), w),
            UnaryOp.Abs => Cut(Fit((Whole.Of(b, 0) - a).If(a.Negative, a), "abs"), w),
            UnaryOp.Popcount => Cut(ra.Aggregate(Whole.Of(b, 0), (s, p) => s + new Whole(b, [p, Bdd.False])), w),
            UnaryOp.Lzcnt => Cut(Count(false), w),
            UnaryOp.Tzcnt => Cut(Count(true), w),
            UnaryOp.Bswap => [.. Enumerable.Range(0, w).Select(i => ra[w - 8 - i / 8 * 8 + i % 8])],
            _ => throw new Unknown($"{x.Op} is not modelled"),
        };
    }
}
