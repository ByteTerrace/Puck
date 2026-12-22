using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Random draws (spec/lang.md §4): <c>next</c> and <c>draw</c>, the per-run draw count for <c>next</c>,
/// and detection of <c>draw</c> calls that can reuse an index (<c>R019</c>).
/// </summary>
public sealed partial class Checker {
    /// <summary>Per-source draw counter for the current <c>begin</c> or <c>tick</c> run.</summary>
    readonly Dictionary<SourceSymbol, Variable> counts = [];
    /// <summary>Records whether each source uses <c>next</c> or <c>draw</c>, and the span of its first draw.</summary>
    readonly Dictionary<SourceSymbol, (bool Counted, Span At)> drawnBy = [];

    /// <summary>Declares a random source: <c>random sea</c>, <c>random land timeless</c> or <c>random spray from foam</c>.</summary>
    void Source(Syntax s, Token n) {
        var name = s.TextOf(n);
        if (!Declare(name, "a random source", n.Span)) {
            return;
        }
        var earlier = EarlierNames(s);
        var timeless = s.Token(TokenKind.Name, 2) is { } kind && s.TextOf(kind) == "timeless";
        module.Sources.Add(new SourceSymbol(name, earlier.Count > 0 ? earlier[0] : name, timeless, n.Span));
    }

    /// <summary>Checks <c>next(src)</c> or <c>draw(src, j)</c> in <c>begin</c>, <c>tick</c> or a script.</summary>
    Expr Drawn(Syntax s, string name, Syntax first, Syntax? index) {
        var counted = name == "next_random";
        if (where != Where.Tick) {
            return Bad("E005", s.Span, new($"Cannot call `{name}` outside `begin`, `tick` or a script") {
                Note = "Only `begin`, `tick` and scripts can draw from random sources. Functions receive drawn words as arguments.",
                Help = "Draw in `begin`, `tick` or a script and pass the result, such as `Chance.below(draw = next_random(sea), n = 6)`.",
            }, Stand(s.Span, "0"));
        }
        if (first.Kind != SyntaxKind.Name || module.Sources.FirstOrDefault(x => x.Name == first.Text) is not { } source) {
            var near = first.Kind == SyntaxKind.Name ? Nearest.To(first.Text, module.Sources.Select(x => x.Name)) : null;
            return Nothing(first) && near is null && module.Sources.Count > 0 ? UnknownValue
                : Bad("T001", first.Span, new($"`{name}` requires a random source declared in this module") {
                    Note = module.Sources.Count == 0 ? "This module declares no random source." : $"Declared random sources: {string.Join(", ", module.Sources.Select(x => $"`{x.Name}`"))}.",
                    Help = near is not null ? $"Did you mean `{near}`?" : module.Sources.Count == 0 ? $"Declare one beside `state`, as `random {(first.Kind == SyntaxKind.Name ? first.Text : "sea")}`." : "Pass one of this module's declared random sources.",
                }, near is not null ? Replace(first.Span, near) : Stand(s.Span, "0"));
        }
        if (counted && source.Timeless) {
            return Bad("T042", s.Span, new($"`next` cannot draw from timeless random source `{source.Name}`") {
                Note = "A timeless source ignores the tick number, so sequential `next` draws would repeat every tick.",
                Help = $"Use an explicit index with `draw({source.Name}, index)` instead.",
            }, Stand(s.Span, $"draw({source.Name}, 0)"));
        }
        if (drawnBy.TryGetValue(source, out var by) && by.Counted != counted) {
            return Bad("T042", s.Span, new($"Random source `{source.Name}` mixes `next` and `draw`") {
                Note = "A sequential `next` draw and an indexed `draw` on the same source can collide on the same index.",
                Places = [(by.At, $"first drawn with `{(by.Counted ? "next_random" : "random_at")}` here")],
                Help = "Use only `next` or only `draw` on this source, or declare a second random source.",
            }, Stand(s.Span, "0"));
        }
        if (drawnBy.TryAdd(source, (counted, s.Span))) {
            Did(new KeptBody.Deed.Drew(source.Name, counted, s.Span));
        }
        if (scripting is { Of: { } each } script && !source.Timeless && (!counted || script.Many > 1 << (32 - ScriptSymbol.DrawBits))) {
            return Bad("E005", s.Span, new(counted ? $"Script `{script.Name}` runs for {script.Many} structs, too many for `next`" : $"A script of `{each}` draws with `next`") {
                Note = counted ? $"Each of them has {1 << ScriptSymbol.DrawBits} draws of its own in a tick, and a source has 2^32." : $"The scripts of two `{each}` would take the same word at the same index.",
                Help = counted ? "Draw in `tick`, and pass the word to the script." : $"Write `next({source.Name})`, which gives each its own words.",
            }, Stand(s.Span, counted ? "0" : $"next({source.Name})"));
        }
        if (counted) {
            if (!counts.TryGetValue(source, out var count)) {
                counts[source] = count = new Variable($"{source.Name}{FunctionSymbol.Made}count", Ty.U32, VariableKind.Local, source.Span) { Mutable = true };
            }
            // Read the counter, fault before it would wrap, then increment it (spec/arithmetic.md §4).
            var (kept, at) = Keep(new Read(Whole(count)));
            const uint Own = (1 << ScriptSymbol.DrawBits) - 1;
            var past = new Branch(scripting?.Of is null ? new Comparison(Cmp.Eq, at, Constant(Ty.U32, uint.MaxValue)) : new Comparison(Cmp.Eq, new Operate(Ty.U32, Arith.And, Mode.Proved, at, Constant(Ty.U32, Own)), Constant(Ty.U32, Own)),
                new Statement[] { new Fault(Text(Nameless.Value ? "a draw\0" : $"{module.Name}.{current.Name} draws {source.Name}\0")) }, Seq<Statement>.Empty);
            var step = new Store(Whole(count), new Operate(Ty.U32, Arith.Add, Mode.Wrap, at, Constant(Ty.U32, 1)));
            return new Sequence(new Statement[] { kept, past, step }, new Draw(source, at, s.Span));
        }
        var wide = source.Timeless ? Ty.U64 : Ty.U32;
        var j = Unwrapped(() => Fit(index!.Value, wide));
        return j.Type.IsUnknown ? UnknownValue : new Draw(source, j, s.Span);
    }

    /// <summary>Initializes each draw counter of <paramref name="f"/> to zero and rejects <c>draw</c> calls that can share an index.</summary>
    void Drawn(FunctionSymbol f) {
        if (counts.Count > 0) {
            Expr first = f.Parameters.Find(p => p.Name == Nth) is { } number ? new Operate(Ty.U32, Arith.Shl, Mode.Wrap, new Read(Whole(number)), Constant(Ty.U32, ScriptSymbol.DrawBits)) : Constant(Ty.U32, 0);
            f.Body = counts.Values.Select(c => (Statement)new Store(Whole(c), first)).Concat(f.Body).ToArray();
            counts.Clear();
        }
        var sites = new List<Site>();
        var lets = new Dictionary<Variable, Expr?>();
        Lets(f.Body, lets);
        Sites(f.Body, [], sites, lets);
        var told = new HashSet<Draw>();
        foreach (var group in sites.GroupBy(x => x.Draw.Source)) {
            var all = group.ToList();
            for (var i = 0; i < all.Count; i++) {
                if (Again(all[i]) is { } turn && told.Add(all[i].Draw)) {
                    var said = Text(all[i].Draw.Span);
                    diagnostics.Add("R019", source, all[i].Draw.Span, new($"`{said}` reuses the same index across iterations of {turn}") {
                        Note = "Drawing the same index twice returns the same random word.",
                        Help = "Include the loop counter in the index, such as `random_at(sea, i)`, or move the draw before the loop.",
                    }, Stand(all[i].Draw.Span, "0"));
                    continue;
                }
                for (var k = 0; k < i; k++) {
                    if (Meet(all[k], all[i]) is not { } met || !told.Add(all[i].Draw)) {
                        continue;
                    }
                    var (one, other) = (Text(all[k].Draw.Span), Text(all[i].Draw.Span));
                    diagnostics.Add("R019", source, all[i].Draw.Span, new($"`{other}` can collide with `{one}` at index `{met.Index}`") {
                        Note = $"{Said(one, met.A)} and {Said(other, met.B)} both evaluate to index `{met.Index}`, which returns the same random word.",
                        Places = [(all[k].Draw.Span, "earlier draw can use the same index")],
                        Help = "Assign disjoint index expressions to each draw, such as `random_at(sea, 2 * i)` and `random_at(sea, 2 * i + 1)`.",
                    }, Stand(all[i].Draw.Span, "0"));
                    break;
                }
            }
        }

        static string Said(string draw, IReadOnlyDictionary<Variable, BigInteger> at) =>
            at.Count == 0 ? $"`{draw}`" : $"`{draw}` at {string.Join(", ", at.Select(x => $"`{x.Key.Name} = {x.Value}`"))}";
    }

    /// <summary>Represents one enclosing loop: its <c>for</c> counter and bounds, or a <c>while</c> loop with a null counter.</summary>
    sealed record Turn(Variable? Counter, BigInteger Low, BigInteger High);

    /// <summary>Represents an index expression as <c>Constant + Σ Terms[v] × v</c> over enclosing loop counters.</summary>
    sealed record Affine(BigInteger Constant, IReadOnlyDictionary<Variable, BigInteger> Terms);

    /// <summary>Represents an indexed <c>draw</c> call, its affine index form (or null if unsupported), and enclosing loops outermost first.</summary>
    sealed record Site(Draw Draw, Affine? Index, IReadOnlyList<Turn> Loops);

    /// <summary>Collects single-assignment locals so reads can substitute their stored expression.</summary>
    static void Lets(IEnumerable<Statement> list, Dictionary<Variable, Expr?> lets) {
        foreach (var s in list) {
            if (s is Store { Place: { Leaf: 0, Lane: -1 } place } store && place.Root.Kind == VariableKind.Local && !place.Root.Mutable && place.Count == place.Root.Type.Leaves.Count()) {
                lets[place.Root] = lets.ContainsKey(place.Root) ? null : store.Value;
            }
            foreach (var e in Parts(s)) {
                Firsts(e, inner => Lets(inner, lets));
            }
            Lets(Inside(s), lets);
        }
    }

    static IEnumerable<Expr> Parts(Statement s) => s switch {
        Store x => [x.Value], Branch x => [x.Condition], Count x => [x.First, x.Last], Repeat x => [x.Condition], Leave { Value: { } value } => [value],
        Do x => [x.Call], MemoryWrite x => [x.At, x.Value], Fault x => [x.At], _ => [],
    };

    static IEnumerable<Statement> Inside(Statement s) => s switch { Branch b => b.Then.Concat(b.Else), Count c => c.Body, Repeat r => r.Body, _ => [] };

    /// <summary>Visits statement lists embedded inside expressions within <paramref name="e"/>.</summary>
    static void Firsts(Expr e, Action<Seq<Statement>> visit) {
        if (e is Sequence q) {
            visit(q.First);
        }
        if (e is Handed h) {
            visit(h.Body);
        }
        foreach (var c in Escapes.Children(e)) {
            Firsts(c, visit);
        }
    }

    void Sites(IEnumerable<Statement> list, IReadOnlyList<Turn> loops, List<Site> sites, IReadOnlyDictionary<Variable, Expr?> lets) {
        void Of(Expr e, IReadOnlyList<Turn> around) {
            if (e is Draw d && drawnBy.TryGetValue(d.Source, out var by) && !by.Counted) {
                sites.Add(new Site(d, Indexed(d.Index, around, lets, 0), around));
            }
            if (e is Sequence q) {
                Sites(q.First, around, sites, lets);
            }
            if (e is Handed h) {
                // What a block is given counts as a loop's counter: the function that runs it is taken to give each value once.
                Turn[] given = [.. h.Takes.Where(v => v.Type is Ty.Plain { IsWhole: true }).Select(v => new Turn(v, v.Type.Domain.Low, v.Type.Domain.High))];
                Sites(h.Body, [.. around, .. given.Length > 0 ? given : [new Turn(null, 0, uint.MaxValue)]], sites, lets);
            }
            foreach (var c in Escapes.Children(e)) {
                Of(c, around);
            }
        }
        foreach (var s in list) {
            switch (s) {
                case Count c:
                    Of(c.First, loops);
                    Of(c.Last, loops);
                    var high = BigInteger.Min(c.Last.Range.High - (c.Inclusive ? 0 : 1), c.First.Range.Low + c.Bound - 1);
                    Sites(c.Body, [.. loops, new Turn(c.Counter, c.First.Range.Low, high)], sites, lets);
                    break;
                case Repeat r:
                    // Two turns of a loop that waits in each run in one tick, but no statement of them twice.
                    List<Turn> turning = r.Waits ? [.. loops] : [.. loops, new Turn(null, 0, r.Bound == 0 ? uint.MaxValue : r.Bound - 1)];
                    Of(r.Condition, turning);
                    Sites(r.Body, turning, sites, lets);
                    break;
                default:
                    foreach (var e in Parts(s)) {
                        Of(e, loops);
                    }
                    Sites(Inside(s), loops, sites, lets);
                    break;
            }
        }
    }

    /// <summary>Parses <paramref name="e"/> as a constant plus integer multiples of enclosing loop counters, or returns null.</summary>
    static Affine? Indexed(Expr e, IReadOnlyList<Turn> loops, IReadOnlyDictionary<Variable, Expr?> lets, int depth) {
        if (depth > 64 || e.Type.Scalar is not { IsInt: true }) {
            return null;
        }
        if (e.Range.Low == e.Range.High) {
            return new(e.Range.Low, new Dictionary<Variable, BigInteger>());
        }
        Affine? Again(Expr x) => Indexed(x, loops, lets, depth + 1);
        switch (e) {
            case Read { Place: { Leaf: 0, Lane: -1 } place } when loops.Any(t => t.Counter == place.Root):
                return new(0, new Dictionary<Variable, BigInteger> { [place.Root] = 1 });
            case Read { Place: { Leaf: 0, Lane: -1 } place } when lets.TryGetValue(place.Root, out var value) && value is not null:
                return Again(value);
            case Cast { Op: ConvertOp.Convert } c:
                return Again(c.A);
            case Retyped r:
                return Again(r.A);
            case Vouched v:
                return Again(v.At);
            case Operate { Mode: not Mode.Sat, Op: Arith.Add or Arith.Sub } o when Again(o.A) is { } a && Again(o.B) is { } b:
                var sign = o.Op == Arith.Add ? 1 : -1;
                var terms = new Dictionary<Variable, BigInteger>(a.Terms);
                foreach (var (v, k) in b.Terms) {
                    terms[v] = terms.GetValueOrDefault(v) + sign * k;
                }
                return o.Mode == Mode.Wrap && !Fits(o) ? null : new(a.Constant + sign * b.Constant, terms.Where(x => x.Value != 0).ToDictionary());
            case Operate { Mode: not Mode.Sat, Op: Arith.Mul or Arith.Shl } o when Again(o.A) is { } a && Again(o.B) is { } b:
                if (o.Mode == Mode.Wrap && !Fits(o)) {
                    return null;
                }
                if (o.Op == Arith.Shl) {
                    return b.Terms.Count == 0 && b.Constant >= 0 && b.Constant < 128 ? Scaled(a, BigInteger.One << (int)b.Constant) : null;
                }
                return a.Terms.Count == 0 ? Scaled(b, a.Constant) : b.Terms.Count == 0 ? Scaled(a, b.Constant) : null;
            default:
                return null;
        }

        static Affine Scaled(Affine a, BigInteger by) => new(a.Constant * by, a.Terms.Where(x => x.Value * by != 0).ToDictionary(x => x.Key, x => x.Value * by));
        // A wrapping operation is treated as exact only when its inferred range proves no wrap occurs.
        static bool Fits(Operate o) => o.Type.Scalar is { } k && o.Range.Low >= Range.Of(k).Low && o.Range.High <= Range.Of(k).High && o.Range != Range.Of(k);
    }

    /// <summary>Returns the loop description across whose iterations <paramref name="site"/> repeats an index, or null.</summary>
    static string? Again(Site site) {
        if (site.Index is not { } form) {
            return null;
        }
        foreach (var turn in site.Loops.Where(t => t.High > t.Low)) {
            if (turn.Counter is null) {
                return "a `while` loop";
            }
            if (!form.Terms.ContainsKey(turn.Counter)) {
                return $"the loop over `{turn.Counter.Name}`";
            }
        }
        // Even when every counter appears, distinct iterations can collide when counter terms cancel out.
        var terms = form.Terms.Select(x => (Step: x.Value, Turn: site.Loops.First(t => t.Counter == x.Key))).OrderBy(x => BigInteger.Abs(x.Step)).ToList();
        var reach = BigInteger.Zero;
        foreach (var (step, turn) in terms) {
            if (BigInteger.Abs(step) <= reach) {
                return Spread(terms) ? null : "its loops";
            }
            reach += BigInteger.Abs(step) * (turn.High - turn.Low);
        }
        return null;

        // Enumerate small loop nests for colliding indices; larger nests are left unproved and accepted.
        static bool Spread(List<(BigInteger Step, Turn Turn)> terms) {
            var count = terms.Aggregate(BigInteger.One, (n, x) => n * (x.Turn.High - x.Turn.Low + 1));
            if (count > 1 << 16) {
                return true;
            }
            var seen = new HashSet<BigInteger>();
            foreach (var at in Points(terms.Select(x => x.Turn).ToList())) {
                if (!seen.Add(terms.Select((x, i) => x.Step * at[i]).Aggregate(BigInteger.Zero, BigInteger.Add))) {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Enumerates every integer point in the box spanned by <paramref name="turns"/>.</summary>
    static IEnumerable<BigInteger[]> Points(IReadOnlyList<Turn> turns) {
        var at = turns.Select(t => t.Low).ToArray();
        while (true) {
            yield return [.. at];
            var i = at.Length - 1;
            while (i >= 0 && at[i] == turns[i].High) {
                at[i] = turns[i].Low;
                i--;
            }
            if (i < 0) {
                yield break;
            }
            at[i]++;
        }
    }

    /// <summary>Finds counter values where two draws collide on the same index, or returns null.</summary>
    static (BigInteger Index, IReadOnlyDictionary<Variable, BigInteger> A, IReadOnlyDictionary<Variable, BigInteger> B)? Meet(Site a, Site b) {
        if (a.Index is not { } x || b.Index is not { } y) {
            return null;
        }
        var (left, right) = (Values(x, a.Loops), Values(y, b.Loops));
        if (left is not null && right is not null) {
            var (few, many, swapped) = left.Count <= right.Count ? (left, right, false) : (right, left, true);
            foreach (var (value, at) in few) {
                if (many.TryGetValue(value, out var other)) {
                    return swapped ? (value, other, at) : (value, at, other);
                }
            }
            return null;
        }
        if (left is not null && One(y, b.Loops) is { } line) {
            foreach (var (value, at) in left) {
                if (line(value) is { } there) {
                    return (value, at, there);
                }
            }
            return null;
        }
        if (right is not null && One(x, a.Loops) is { } line2) {
            foreach (var (value, at) in right) {
                if (line2(value) is { } there) {
                    return (value, there, at);
                }
            }
            return null;
        }
        return Lines(x, a.Loops, y, b.Loops);
    }

    /// <summary>Maps values of a small affine form to a witnessing counter point, or returns null above 2^16 points.</summary>
    static Dictionary<BigInteger, IReadOnlyDictionary<Variable, BigInteger>>? Values(Affine form, IReadOnlyList<Turn> loops) {
        var turns = form.Terms.Keys.Select(v => loops.First(t => t.Counter == v)).ToList();
        if (turns.Aggregate(BigInteger.One, (n, t) => n * (t.High - t.Low + 1)) > 1 << 16 || turns.Any(t => t.High < t.Low)) {
            return turns.Any(t => t.High < t.Low) ? [] : null;
        }
        var all = new Dictionary<BigInteger, IReadOnlyDictionary<Variable, BigInteger>>();
        foreach (var at in Points(turns)) {
            var value = form.Constant + turns.Select((t, i) => form.Terms[t.Counter!] * at[i]).Aggregate(BigInteger.Zero, BigInteger.Add);
            all.TryAdd(value, turns.Select((t, i) => (t.Counter!, at[i])).ToDictionary());
        }
        return all;
    }

    /// <summary>Returns a lookup from index value to counter value for a single-counter affine form, or null.</summary>
    static Func<BigInteger, IReadOnlyDictionary<Variable, BigInteger>?>? One(Affine form, IReadOnlyList<Turn> loops) {
        if (form.Terms.Count != 1) {
            return null;
        }
        var (v, step) = form.Terms.First();
        var turn = loops.First(t => t.Counter == v);
        return value => BigInteger.DivRem(value - form.Constant, step) is (var at, var rest) && rest.IsZero && at >= turn.Low && at <= turn.High
            ? new Dictionary<Variable, BigInteger> { [v] = at } : null;
    }

    /// <summary>Solves <c>x(i) = y(k)</c> for two forms over one counter each by the extended Euclidean algorithm, or returns null.</summary>
    static (BigInteger, IReadOnlyDictionary<Variable, BigInteger>, IReadOnlyDictionary<Variable, BigInteger>)? Lines(Affine x, IReadOnlyList<Turn> xs, Affine y, IReadOnlyList<Turn> ys) {
        if (x.Terms.Count != 1 || y.Terms.Count != 1) {
            return null;
        }
        var ((u, a), (w, b)) = (x.Terms.First(), y.Terms.First());
        var (s, t) = (xs.First(l => l.Counter == u), ys.First(l => l.Counter == w));
        // Solve a * i - b * k = c with i in s and k in t.
        var c = y.Constant - x.Constant;
        var (g, p, _) = Euclid(a, -b);
        if (g.IsZero || !(c % g).IsZero) {
            return null;
        }
        var (i0, k0) = (p * (c / g), (a * p * (c / g) - c) / b);
        var (di, dk) = (-b / g, -a / g);  // i = i0 + di n, k = k0 + dk n
        var (low, high) = (Of(s.Low, s.High, i0, di), Of(t.Low, t.High, k0, dk));
        var (from, to) = (BigInteger.Max(low.From, high.From), BigInteger.Min(low.To, high.To));
        if (from > to) {
            return null;
        }
        var (i, k) = (i0 + di * from, k0 + dk * from);
        return (x.Constant + a * i, new Dictionary<Variable, BigInteger> { [u] = i }, new Dictionary<Variable, BigInteger> { [w] = k });

        // Bounds on n such that lo <= z0 + dz * n <= hi.
        static (BigInteger From, BigInteger To) Of(BigInteger lo, BigInteger hi, BigInteger z0, BigInteger dz) {
            var (one, two) = (Ceiling(lo - z0, dz), Floor(hi - z0, dz));
            return dz.Sign > 0 ? (one, two) : (Ceiling(hi - z0, dz), Floor(lo - z0, dz));
        }
        static BigInteger Floor(BigInteger n, BigInteger d) => BigInteger.DivRem(n, d) is (var q, var r) && !r.IsZero && (r.Sign != d.Sign) ? q - 1 : q;
        static BigInteger Ceiling(BigInteger n, BigInteger d) => -Floor(-n, d);
    }

    /// <summary>Returns <c>(g, p, q)</c> with <c>a p + b q = g = gcd(a, b)</c>.</summary>
    static (BigInteger, BigInteger, BigInteger) Euclid(BigInteger a, BigInteger b) {
        if (b.IsZero) {
            return a.Sign < 0 ? (-a, -1, 0) : (a, 1, 0);
        }
        var (g, p, q) = Euclid(b, BigInteger.Remainder(a, b));
        return (g, q, p - BigInteger.Divide(a, b) * q);
    }
}
