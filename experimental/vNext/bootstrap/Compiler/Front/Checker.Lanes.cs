using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks <c>sum</c>, <c>all</c> and <c>any</c>, which add up the lanes of a vector or ask about them.
/// </summary>
/// <remarks>
/// Each rebuilds its argument lane by lane, so that proofs, rounding and code are those of the lanes written out. What is not a name,
/// a number or an operation on lanes is evaluated once, ahead of the lanes.
/// </remarks>
public sealed partial class Checker {
    /// <summary>
    /// True in a comparison inside <c>all</c> or <c>any</c>, and in the argument of <c>sum</c> before an <c>else</c>: integer sums, differences and
    /// products need not fit, because their lanes are rebuilt at exact width, as in a comparison or a sum that is written out.
    /// </summary>
    bool lanesLater;

    /// <summary>True in a version for one lane, where a vector is a single number.</summary>
    bool OneLane => chosen is { Lanes: 1 };

    /// <summary>Adds the lanes of a vector. In a fixed-point formula the sum stays exact.</summary>
    /// <param name="saturates">Holds an integer sum at the ends of its type, for <c>sat</c>.</param>
    Expr Summed(Syntax s, Syntax inner, Ty? want, bool saturates = false) {
        // What a product of `unit64` gives depends on the type that is wanted, so the lanes are asked for it too.
        var lanes = Flexible(inner) ? LanesOf(inner) : want is { Pir.Kind: Kind.Fixed64 } && Unwrapped(() => Own(inner))?.Pir is { Kind: Kind.Unit64 } unit && Unwrapped(() => Quietly(inner, Lanes(Kind.Fixed64, unit.Lanes))).Type.Pir is { Kind: Kind.Fixed64 } ? unit.Lanes : 0;
        // In a comparison, and in a sum before an `else`, only what is compared or stored has to fit.
        var (later, compared, alone) = (lanesLater, asItIs.ContainsKey(s), failing is not null && whole == s);
        var exacts = (later || compared || alone) && !wrapping && where != Where.Shader;
        // In a version of one lane the sum of a single number is that number, in every exact context, before an `else` too: the same marks
        // reach it, and it says the type its argument says. Only vectors wait to be rebuilt lane by lane.
        if (exacts && !later && !saturates && OneLane && Quiet() is var probe && Unwrapped(() => probe.Bind(probe.AsItIs(inner), null)).Type.Pir is not { IsVector: true }) {
            return OneNumber(s, inner, want, compared, alone);
        }
        var of = WithWrapping(wrapping, () => {
            lanesLater = exacts;
            return Bind(inner, lanes is >= 1 and <= MostLanes && want?.Pir is { IsNumeric: true, IsVector: false } to ? Lanes(to.Kind, lanes) : null);
        });
        if (of.Type.IsUnknown) {
            return of;
        }
        if (of.Type.Pir is not { IsNumeric: true } t || !t.IsVector && !OneLane) {
            return Bad("T001", inner.Span, new($"`sum` expects a vector of numbers, but found `{of.Type}`") {
                Help = of.Type.Pir is { IsNumeric: true } ? "Leave out `sum`, since a single number has no lanes to add." : of.Type is Ty.Array or Ty.View or Ty.Table ? "Add the elements in a `for` loop." : null,
            }, Stand(s.Span, inner.Text));
        }
        if (LongNumber(of) is { } error) {
            return error;
        }
        var first = new List<Statement>();
        if (t.IsVector) {
            of = Steadied(of, first);
        }
        if (later && t.IsInt && !saturates) {
            // Nothing is proved yet: the comparison or the sum around this one rebuilds it at exact width. What runs first stays before it.
            var parts = Enumerable.Range(0, t.Lanes).Select(i => t.IsVector ? LaneOf(of, i, inner) : of).ToList();
            var waiting = parts.Skip(1).Aggregate(parts[0], (x, y) => x.Type.IsUnknown || y.Type.IsUnknown ? UnknownValue : new Operate(x.Type, Arith.Add, Mode.Proved, x, y) { Range = Range.Arith(Arith.Add, x.Range, y.Range) });
            return waiting.Type.IsUnknown ? waiting : Afterwards(first, waiting);
        }
        lanesLater = false;
        var made = Added();
        lanesLater = later;
        return made;

        Expr Added() {
        // Only the whole sum has to fit under `sat` and before an `else`, as in a sum that is written out.
        var exact = t.IsInt && where != Where.Shader && (saturates || exacts);
        var total = t.IsVector ? LaneOf(of, 0, inner) : Exacted(of, inner);
        for (var i = 1; i < t.Lanes && !total.Type.IsUnknown; i++) {
            total = Arithmetic(Arith.Add, total, LaneOf(of, i, inner), inner.Span, inner.Span, s.Span, wrapping ? Mode.Wrap : Mode.Proved, exact);
        }
        if (total.Type.IsUnknown) {
            return total;
        }
        var type = new Ty.Plain(t.Element);
        if (exact && saturates) {
            total = Converted(type, total, Mode.Sat, s.Span, s);
        } else if (exact && compared) {
            asItIs[s] = type;
        } else if (exact && alone) {
            total = Held(total, type);
        } else if (exact) {
            var full = Range.Of(t.Element);
            if (!total.Range.Within(full)) {
                return Bad("R001", s.Span, new($"Cannot prove that {Quoted(Text(s.Span), "this sum")} fits `{t.Element}`") {
                    Note = $"The inferred sum is {Bounds.Show(t.Element.Kind, total.Range.Low, total.Range.High)}, and `{t.Element}` holds `{full.Low}..={full.High}`.",
                    Help = "Bind the sum to a name first, with an `else` or with `wrap(...)` or `sat(...)`.",
                }, Stand(s.Span, $"wrap({s.Text})"));
            }
            total = In(total, type);
        }
        return Afterwards(first, total);
        }
    }

    /// <summary>
    /// The sum of a single number, in a version of one lane: that number, bound as it would be without `sum`. Where the sum is exact its
    /// argument is too, and the sum says the type that the argument says; where it is the whole value before an `else`, its argument is.
    /// Marks made inside stay with this version, since the same syntax is bound again for other numbers of lanes.
    /// </summary>
    Expr OneNumber(Syntax s, Syntax inner, Ty? want, bool compared, bool alone) {
        var (marks, outside) = (asItIs.Keys.ToHashSet(), whole);
        if (alone) {
            whole = Ungroup(inner);
        }
        var of = Unwrapped(() => Bind(compared && !alone ? AsItIs(inner) : inner, want));
        whole = outside;
        if (compared && !of.Type.IsUnknown) {
            asItIs[s] = Said(inner, of);
        }
        foreach (var k in asItIs.Keys.Where(k => k != s && !marks.Contains(k)).ToList()) {
            asItIs.Remove(k);
        }
        return of;
    }

    /// <summary>Asks whether a comparison holds in every lane, or in one.</summary>
    Expr AskedOfLanes(Syntax s, string name, Syntax inner, bool every) {
        var asked = Ungroup(inner);
        if (asked is not { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } || CompareOf(op.Kind) is not { } cmp) {
            return Nothing(inner) ? UnknownValue : Bad("T007", inner.Span, new($"`{name}` expects a comparison of vectors") {
                Help = asked.Has("and") || asked.Has("or") ? $"Write one `{name}(...)` for each comparison." : $"Compare two vectors inside, as in `{name}(a <= b)`.",
            }, Stand(s.Span, "true"));
        }
        var (l, r) = (asked.Nodes[0], asked.Nodes[^1]);
        // In a version of one lane both sides may be single numbers; they are then compared as any two numbers are, exact as far as the rule
        // carries, `min`, `max`, `clamp`, `abs` and `if` included.
        // Such numbers compare past 128 bits as any two numbers do (spec/lang.md, "Exact width"): the spine is marked for both.
        if (OneLane && where != Where.Shader && Quiet() is var probe && probe.Spined(l, r) && Unwrapped(() => probe.Pair(probe.AsItIs(l), probe.AsItIs(r), null, null, true)) is var (p, q)
            && p.Type.Pir is not { IsVector: true } && q.Type.Pir is not { IsVector: true }) {  // A refused side is told as a plain one would be.
            // Its marks stay with this version: the same syntax is bound again for other numbers of lanes.
            var outer = asItIs;
            asItIs = [];
            Spined(l, r);
            var (left, right) = Unwrapped(() => Pair(AsItIs(l), AsItIs(r), null, null, true));
            var made = left.Type.IsUnknown || right.Type.IsUnknown ? UnknownValue : Compared(cmp, left, right, l, r, asked);
            asItIs = outer;
            return made;
        }
        // As in a comparison of two numbers, a bare number keeps its value and the lanes meet it, exact as they are.
        var (a, b) = Unwrapped(() => {
            lanesLater = where != Where.Shader;
            return Pair(l, r, null, null, where != Where.Shader);
        });
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        var lanes = Math.Max(a.Type.Pir?.Lanes ?? 0, b.Type.Pir?.Lanes ?? 0);
        if (lanes < 2 && !(lanes == 1 && OneLane)) {
            return Bad("T007", inner.Span, new($"`{name}` expects a comparison of vectors, but found `{a.Type}` and `{b.Type}`") {
                Help = $"Leave out `{name}`, since single values have only one comparison.",
            }, Stand(s.Span, $"({inner.Text})"));
        }
        if (a.Type.Pir is not { IsNumeric: true } x || b.Type.Pir is not { IsNumeric: true } y || x.IsVector && y.IsVector && x.Lanes != y.Lanes) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        if (lanes == 1) {
            return Compared(cmp, Exacted(a, l), Exacted(b, r), l, r, asked);
        }
        var first = new List<Statement>();
        (a, b) = (Steadied(a, first, Disturbs(a) || Disturbs(b)), Steadied(b, first, Disturbs(b)));
        Expr? whole = null;
        for (var i = 0; i < lanes; i++) {
            var lane = Compared(cmp, LaneOf(a, i, l), LaneOf(b, i, r), l, r, asked);
            if (lane.Type.IsUnknown) {
                return lane;
            }
            whole = whole is null ? lane : new Logic(every, whole, lane);
        }
        whole = new Lanewise(every, cmp, a, b, whole!);
        return first.Count == 0 ? whole : new Sequence(first.ToArray(), whole);
    }

    /// <summary>Puts <paramref name="first"/> ahead of <paramref name="e"/>. In a formula it goes into the first part that is evaluated, so that the formula stays whole.</summary>
    static Expr Afterwards(List<Statement> first, Expr e) {
        if (first.Count == 0) {
            return e;
        }
        var all = first.ToArray();
        Formula? Put(Formula f) {
            if (f.Op is Form.Read or Form.If) {
                return f with { Leaf = new Sequence(all, f.Leaf!) { Range = f.Leaf!.Range } };
            }
            for (var i = 0; i < f.Parts.Length; i++) {
                if (Put(f.Parts[i]) is { } put) {
                    return f with { Parts = [.. f.Parts[..i], put, .. f.Parts[(i + 1)..]] };
                }
            }
            return null;
        }
        // Lowering computes a value that has a plan from the plan alone, so what runs first must stand in one of its leaves.
        return new Sequence(all, e) { Range = e.Range, Exact = e.Exact is { } plan ? Put(plan) ?? Carried(plan) : null };

        // A plan whose names all folded to numbers has no leaf to carry what runs first: a whole zero added to it does, and leaves its value.
        Formula Carried(Formula plan) =>
            Formula.Binary(Arith.Add, plan, Formula.Whole(new Sequence(all, Constant(Ty.U32, 0)) { Range = Range.Exactly(0) }));
    }

    /// <summary>Returns whether evaluating <paramref name="e"/> can change memory that another part of the expression reads.</summary>
    static bool Disturbs(Expr e) => e is Invoke or Draw or AtomicUpdate or Sequence || Escapes.Children(e).Any(Disturbs);

    /// <summary>Returns <paramref name="e"/> with every part that is no operation on lanes kept in a name, in the order of the source.</summary>
    /// <param name="all">Keeps memory reads too, because something else in the expression can write there.</param>
    Expr Steadied(Expr e, List<Statement> first, bool? all = null) {
        var keeps = all ?? Disturbs(e);
        Expr Go(Expr x, List<Statement> to) {
            switch (x) {
                case Literal or Read:
                    return x;
                // What was put before a value goes first, whatever it is, and the value stays whole: a name for it could round a `sum`.
                case Sequence q:
                    to.AddRange(q.First);
                    return Go(q.Then, to);
                case MemoryRead m when !keeps && Still(m.At):
                    return x;
                case Operate { Op: not (Arith.Rotl or Arith.Rotr) } o:
                    return o with { A = Go(o.A, to), B = Go(o.B, to) };
                case Apply { Op: UnaryOp.Neg or UnaryOp.Abs } a:
                    return a with { A = Go(a.A, to) };
                case Limit l:
                    return l with { X = Go(l.X, to), Low = Go(l.Low, to), High = Go(l.High, to) };
                case Build { Type.Pir.IsVector: true } b:
                    return b with { Parts = b.Parts.Select(p => Go(p, to)).ToArray() };
                case Cast { Op: ConvertOp.Convert, A: { Type.Pir.IsInt: true, Exact: null } } c:
                    return c with { A = Go(c.A, to) };
                case Choose c: {
                    var condition = c.Condition;
                    if (!condition.Eager) {
                        (var kept, condition) = Keep(condition);
                        to.Add(kept);
                    }
                    var (one, other) = (new List<Statement>(), new List<Statement>());
                    var (a, b) = (Go(c.A, one), Go(c.B, other));
                    if (one.Count > 0 || other.Count > 0) {
                        var (then, otherwise) = (Within(to, one), Within(to, other));
                        to.Add(new Branch(condition, then.ToArray(), otherwise.ToArray()));
                    }
                    return c with { Condition = condition, A = a, B = b };
                }
                default: {
                    // A lane keeps its value as written: `sum`, `all` and `any` are exact, so a name of the checker's own here must not round.
                    // Elsewhere a name stands for a typed place (a typed `let`, a conversion, a destructured part), which rounds by the language.
                    if (Rounds(x)) {
                        throw new InvalidOperationException($"{x.GetType().Name} of type `{x.Type}` would be rounded by a name the lanes keep.");
                    }
                    var (store, name) = Keep(x);
                    to.Add(store);
                    return name;
                }
            }
        }
        return Go(e, first);
    }

    /// <summary>Rebuilds one lane of a steadied vector expression. A single number stands for each lane.</summary>
    Expr LaneOf(Expr e, int lane, Syntax s) {
        var several = e.Type.Pir!.IsVector;
        var type = several ? ((Ty.Plain)e.Type).Lane : e.Type;
        switch (e) {
            case Literal l:
                return !several ? l : new Literal(type, new[] { l.Lanes[lane] }) { Range = Known(type, l.Lanes[lane]), Exact = l.Exact?.Numbers is { } each ? each[each.Length == 1 ? 0 : lane] : null };
            case Read:
                // What was known where the vector was read, in the arm of an `if` for one, holds for each of its lanes.
                return several ? Part(e, type, 0, 1, lane) is var read && read.Type.IsUnknown ? read : read with { Range = read.Range.Meet(e.Range) } : e;
            case MemoryRead m:
                // Each place in the code reads by itself.
                return several ? LaneRead(m, type, lane, s.Span) is var one && one.Type.IsUnknown ? one : one with { Range = one.Range.Meet(m.Range) } : m with { };
            case Operate { Op: Arith.Min or Arith.Max } o:
                return Least(s, o.Op, Met(LaneOf(o.A, lane, s), LaneOf(o.B, lane, s)), s);
            case Operate o:
                return Arithmetic(o.Op, LaneOf(o.A, lane, s), LaneOf(o.B, lane, s), s.Span, s.Span, s.Span, o.Mode, o.Type.Pir!.IsInt && where != Where.Shader);
            case Apply { Op: UnaryOp.Abs } a:
                return Absolute(Magnitude(LaneOf(a.A, lane, s)), s, s);
            case Apply a: {
                var x = LaneOf(a.A, lane, s);
                var value = new Apply(type, a.Op, x);
                return type.Pir!.IsFixed ? Exact(value, Formula.Of(x).Unary(false), s.Span, type) : value with { Range = e.Range };
            }
            case Limit l: {
                var (x, low, high) = (LaneOf(l.X, lane, s), LaneOf(l.Low, lane, s), LaneOf(l.High, lane, s));
                // An exact lane may come out wider than its neighbours: all meet in a type that holds them.
                if (type.Pir is { IsInt: true } && Whole(x, low, high) && (x.Type != low.Type || x.Type != high.Type || x.Type != type) && Meeting(x, low) is { } part && Meeting(In(x, part), high) is { } all) {
                    (x, low, high, type) = (In(x, all), In(low, all), In(high, all), all);
                }
                var value = new Limit(type, x, low, high);
                return type.Pir!.IsFixed ? Exact(value, Formula.Binary(Arith.Min, Formula.Binary(Arith.Max, Formula.Of(x), Formula.Of(low)), Formula.Of(high)), s.Span, type) : value with { Range = e.Range };
            }
            case Choose c: {
                var (a, b) = (LaneOf(c.A, lane, s), LaneOf(c.B, lane, s));
                // An exact arm may come out wider than the other: both meet in a type that holds them.
                if (type.Pir is { IsInt: true } && Whole(a, b) && (a.Type != b.Type || a.Type != type) && Meeting(a, b) is { } both) {
                    (a, b, type) = (In(a, both), In(b, both), both);
                }
                var value = new Choose(type, c.Condition, a, b);
                return type.Pir!.IsFixed ? Exact(value, Formula.Join(c.Condition, Formula.Of(a), Formula.Of(b)), s.Span, type) : value with { Range = a.Range.Join(b.Range) };
            }
            case Cast c: {
                var n = LaneOf(c.A, lane, s);
                return c with { Type = type, A = n, Exact = c.Exact is null ? null : Formula.Whole(n) };
            }
            case Build b: {
                foreach (var part in b.Parts) {
                    var held = part.Type.Pir!.Lanes;
                    if (lane < held) {
                        return LaneOf(part, lane, s);
                    }
                    lane -= held;
                }
                break;
            }
        }
        throw new InvalidOperationException($"{e.GetType().Name} of type `{e.Type}` was not kept before its lanes were taken.");
    }

    /// <summary>Rebuilds integer sums, differences and products of a single number at exact width, like <see cref="LaneOf"/> for a vector.</summary>
    Expr Exacted(Expr e, Syntax s) {
        if (where == Where.Shader || e.Type.Pir is not { IsInt: true } || PastWide(e)) {
            return e;
        }
        switch (e) {
            case Operate { Op: not (Arith.Min or Arith.Max or Arith.Rotl or Arith.Rotr) } o:
                return Arithmetic(o.Op, Exacted(o.A, s), Exacted(o.B, s), s.Span, s.Span, s.Span, o.Mode, true);
            // Under the rule `min`, `max`, `clamp`, `abs` and `if` carry exact width too, so what they hold is exact as well.
            case Operate { Op: Arith.Min or Arith.Max } o when !Older.Value:
                return Least(s, o.Op, Met(Exacted(o.A, s), Exacted(o.B, s)), s);
            case Apply { Op: UnaryOp.Abs } a when !Older.Value:
                return Absolute(Magnitude(Exacted(a.A, s)), s, s);
            case Limit l when !Older.Value: {
                var (x, low, high, type) = (Exacted(l.X, s), Exacted(l.Low, s), Exacted(l.High, s), l.Type);
                if (Whole(x, low, high) && (x.Type != low.Type || x.Type != high.Type || x.Type != type) && Meeting(x, low) is { } part && Meeting(In(x, part), high) is { } all) {
                    (x, low, high, type) = (In(x, all), In(low, all), In(high, all), all);
                }
                return new Limit(type, x, low, high) { Range = l.Range };
            }
            case Choose c when !Older.Value: {
                var (a, b, type) = (Exacted(c.A, s), Exacted(c.B, s), c.Type);
                if (Whole(a, b) && (a.Type != b.Type || a.Type != type) && Meeting(a, b) is { } both) {
                    (a, b, type) = (In(a, both), In(b, both), both);
                }
                return new Choose(type, c.Condition, a, b) { Range = a.Range.Join(b.Range) };
            }
            default:
                return e;
        }
    }

    /// <summary>The smaller or larger of two lanes, which an exact one may have made of two widths: they meet in one type first.</summary>
    Expr Least(Syntax s, Arith op, (Expr A, Expr B) both, Syntax at) =>
        Least(s, op, both.A, both.B, at, at);

    static (Expr, Expr) Met(Expr a, Expr b) => Whole(a, b) && a.Type != b.Type && Meeting(a, b) is { } both ? (In(a, both), In(b, both)) : (a, b);

    /// <summary>Whether every part is a single whole number, so that they can meet in one type. A refused part has none.</summary>
    static bool Whole(params ReadOnlySpan<Expr> all) {
        foreach (var e in all) {
            if (e.Type is not Ty.Plain { IsWhole: true, Type.IsVector: false }) {
                return false;
            }
        }
        return true;
    }

    /// <summary>Reads one lane of a vector in memory.</summary>
    Expr LaneRead(MemoryRead vector, Ty scalar, int lane, Span span) {
        var at = Past(vector.At, lane * Measure.Of(scalar.InMemory(), LayoutRule.State).Size);
        return vector.Viewed ? Through(scalar, at, vector.Only) : Remembered(scalar, at, span);
    }
}
