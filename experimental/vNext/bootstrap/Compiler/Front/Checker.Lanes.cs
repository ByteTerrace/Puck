using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks <c>sum</c>, <c>all</c>, and <c>any</c> over vector lanes.
/// </summary>
/// <remarks>
/// Each operator rebuilds its argument lane by lane so proofs, rounding, and lowered code match explicit scalar code.
/// Subexpressions that are not reads, literals, or lane operations are evaluated once ahead of the lanes.
/// </remarks>
public sealed partial class Checker {
    /// <summary>
    /// True inside comparisons under <c>all</c>/<c>any</c> and inside <c>sum</c> before an <c>else</c>, deferring
    /// integer overflow checks until lanes are rebuilt at exact width.
    /// </summary>
    bool lanesLater;

    /// <summary>Adds the lanes of a vector, keeping fixed-point formulas exact.</summary>
    /// <param name="saturates">Saturates an integer sum at the limits of its element type for <c>sat</c>.</param>
    Expr Summed(Syntax s, Syntax inner, Ty? want, bool saturates = false) {
        // A `unit64` product's result type depends on context, so request the inferred lane count when probing.
        var lanes = Flexible(inner) ? LanesOf(inner) : want is { Pir.Kind: Kind.Fixed64 } && Unwrapped(() => Own(inner))?.Pir is { Kind: Kind.Unit64 } unit && Unwrapped(() => Quietly(inner, Lanes(Kind.Fixed64, unit.Lanes))).Type.Pir is { Kind: Kind.Fixed64 } ? unit.Lanes : 0;
        // In a comparison or before `else`, only the final result must fit.
        var (later, compared) = (lanesLater, asItIs.ContainsKey(s));
        var exacts = (later || compared) && !wrapping && where != Where.Shader;
        var of = WithWrapping(wrapping, () => {
            lanesLater = exacts;
            return Bind(inner, lanes is >= 1 and <= MostLanes && want?.Pir is { IsNumeric: true, IsVector: false } to ? Lanes(to.Kind, lanes) : null);
        });
        if (of.Type.IsUnknown) {
            return of;
        }
        if (of.Type.Pir is not { IsNumeric: true, IsVector: true } t) {
            return Bad("T001", inner.Span, new($"`sum` expects a number or a numeric vector, but found `{of.Type}`") {
                Help = of.Type is Ty.Array or Ty.View or Ty.Table ? "Add the elements in a `for` loop." : null,
            }, Stand(s.Span, inner.Text));
        }
        if (LongNumber(of) is { } error) {
            return error;
        }
        var first = new List<Statement>();
        of = Steadied(of, first);
        if (later && t.IsInt && !saturates) {
            // Defer overflow proof until the enclosing comparison or sum rebuilds this at exact width; preserve side effects first.
            var parts = Enumerable.Range(0, t.Lanes).Select(i => LaneOf(of, i, inner)).ToList();
            var waiting = parts.Skip(1).Aggregate(parts[0], (x, y) => x.Type.IsUnknown || y.Type.IsUnknown ? UnknownValue : new Operate(x.Type, Arith.Add, Mode.Proved, x, y) { Range = Range.Arith(Arith.Add, x.Range, y.Range) });
            return waiting.Type.IsUnknown ? waiting : Afterwards(first, waiting);
        }
        lanesLater = false;
        var made = Added();
        lanesLater = later;
        return made;

        Expr Added() {
        // Under `sat` or before `else`, only the final sum must fit.
        var exact = t.IsInt && where != Where.Shader && (saturates || exacts);
        var total = LaneOf(of, 0, inner);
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
        } else if (exact) {
            var full = Range.Of(t.Element);
            if (!total.Range.Within(full)) {
                return Bad("R001", s.Span, new($"Cannot prove that {Quoted(Text(s.Span), "this sum")} fits `{t.Element}`") {
                    Note = $"The inferred sum is {Bounds.Show(t.Element.Kind, total.Range.Low, total.Range.High)}, and `{t.Element}` holds `{full.Low}..={full.High}`.",
                    Help = "Narrow the lanes, handle overflow with `let` and `else`, or use `wrap(...)` or `sat(...)`.",
                }, Stand(s.Span, $"wrap({s.Text})"));
            }
            total = In(total, type);
        }
        return Afterwards(first, total);
        }
    }

    /// <summary>Whether an operand is a vector, told by its parts, so that nothing is bound twice but a call, a member or an element.</summary>
    bool Laned(Syntax s) => s.Kind switch {
        SyntaxKind.Number or SyntaxKind.Text or SyntaxKind.Dotted => false,
        SyntaxKind.Group => s.Nodes.Count > 1 || s.Nodes.Count == 1 && Laned(s.Nodes[0]),
        SyntaxKind.Unary => s.Nodes.Count == 1 && Laned(s.Nodes[0]),
        SyntaxKind.Binary => s.Nodes.Count >= 2 && s.Operator is { } op && ArithOf(op.Kind) is not null && !s.Has("and") && !s.Has("or") && (Laned(s.Nodes[0]) || Laned(s.Nodes[^1])),
        SyntaxKind.Conditional => s.Nodes.Count == 3 && (Laned(s.Nodes[1]) || Laned(s.Nodes[2])),
        SyntaxKind.Name when Find(s.Text) is { } v => v.Type.Pir is { IsNumeric: true, IsVector: true },
        _ => Unwrapped(() => Own(s))?.Pir is { IsNumeric: true, IsVector: true },
    };

    /// <summary>Checks whether a comparison holds in every lane (<c>all</c>) or at least one lane (<c>any</c>).</summary>
    Expr AskedOfLanes(Syntax s, string name, Syntax inner, bool every) {
        var asked = Ungroup(inner);
        if (asked is not { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } || CompareOf(op.Kind) is not { } cmp) {
            return Nothing(inner) ? UnknownValue : Bad("T007", inner.Span, new($"`{name}` expects a comparison of numbers or vectors") {
                Help = asked.Has("and") || asked.Has("or") ? $"Write one `{name}(...)` for each comparison." : $"Write a comparison such as `{name}(a <= b)`.",
            }, Stand(s.Span, "true"));
        }
        var (l, r) = (asked.Nodes[0], asked.Nodes[^1]);
        // Keep bare numbers exact and widen lanes to match, as in scalar comparisons.
        var (a, b) = Unwrapped(() => {
            lanesLater = where != Where.Shader;
            return Pair(AsItIs(l), AsItIs(r), null, null, where != Where.Shader);
        });
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        if (a.Type.Pir is not { IsNumeric: true } x || b.Type.Pir is not { IsNumeric: true } y || !(x.IsVector || y.IsVector) || x.IsVector && y.IsVector && x.Lanes != y.Lanes) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        var lanes = Math.Max(x.Lanes, y.Lanes);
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

    /// <summary>Sequences <paramref name="first"/> ahead of <paramref name="e"/>, attaching it to the first formula leaf so the formula stays exact.</summary>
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
        // Lowering evaluates exact expressions from their formula plan, so sequenced statements must attach to a leaf.
        return new Sequence(all, e) { Range = e.Range, Exact = e.Exact is { } plan ? Put(plan) ?? Carried(plan) : null };

        // Constant-folded plans have no leaf; adding a zero leaf carries the sequenced statements without changing the value.
        Formula Carried(Formula plan) =>
            Formula.Binary(Arith.Add, plan, Formula.Whole(new Sequence(all, Constant(Ty.U32, 0)) { Range = Range.Exactly(0) }));
    }

    /// <summary>Returns whether evaluating <paramref name="e"/> can change memory that another part of the expression reads.</summary>
    static bool Disturbs(Expr e) => e is Invoke or Draw or AtomicUpdate or Sequence || Escapes.Children(e).Any(Disturbs);

    /// <summary>Extracts subexpressions that are not pure lane operations into temporaries in source order.</summary>
    /// <param name="all">Also extracts memory reads when another subexpression may write to memory.</param>
    Expr Steadied(Expr e, List<Statement> first, bool? all = null) {
        var keeps = all ?? Disturbs(e);
        Expr Go(Expr x, List<Statement> to) {
            switch (x) {
                case Literal or Read:
                    return x;
                // Preserve prior sequenced statements without binding the expression to a temporary that could round `sum`.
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
                    // `sum`, `all`, and `any` remain exact, so compiler temporaries must never introduce rounding.
                    // Explicit typed bindings and conversions handle rounding according to language rules.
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

    /// <summary>Rebuilds one lane of a steadied vector expression, broadcasting scalars to every lane.</summary>
    Expr LaneOf(Expr e, int lane, Syntax s) {
        var several = e.Type.Pir!.IsVector;
        var type = several ? ((Ty.Plain)e.Type).Lane : e.Type;
        switch (e) {
            case Literal l:
                return !several ? l : new Literal(type, new[] { l.Lanes[lane] }) { Range = Known(type, l.Lanes[lane]), Exact = l.Exact?.Numbers is { } each ? each[each.Length == 1 ? 0 : lane] : null };
            case Read:
                // Propagate facts narrowed on the whole vector (for example, inside an `if` branch) to each lane.
                return several ? Part(e, type, 0, 1, lane) is var read && read.Type.IsUnknown ? read : read with { Range = read.Range.Meet(e.Range) } : e;
            case MemoryRead m:
                // Emit a separate read at each lane access site.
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
                // Exact-width lanes may have different integer widths; widen all three to a common type.
                if (type.Pir is { IsInt: true } && Whole(x, low, high) && (x.Type != low.Type || x.Type != high.Type || x.Type != type) && Meeting(x, low) is { } part && Meeting(In(x, part), high) is { } all) {
                    (x, low, high, type) = (In(x, all), In(low, all), In(high, all), all);
                }
                var value = new Limit(type, x, low, high);
                return type.Pir!.IsFixed ? Exact(value, Formula.Binary(Arith.Min, Formula.Binary(Arith.Max, Formula.Of(x), Formula.Of(low)), Formula.Of(high)), s.Span, type) : value with { Range = e.Range };
            }
            case Choose c: {
                var (a, b) = (LaneOf(c.A, lane, s), LaneOf(c.B, lane, s));
                // Exact-width branch arms may have different integer widths; widen both to a common type.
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

    /// <summary>Applies <c>min</c> or <c>max</c> to two lanes after widening mixed integer widths to a common type.</summary>
    Expr Least(Syntax s, Arith op, (Expr A, Expr B) both, Syntax at) =>
        Least(s, op, both.A, both.B, at, at);

    (Expr, Expr) Met(Expr a, Expr b) => Whole(a, b) && a.Type != b.Type && Meeting(a, b) is { } both ? (In(a, both), In(b, both)) : (a, b);

    /// <summary>Returns whether every expression has a known scalar integer type.</summary>
    static bool Whole(params ReadOnlySpan<Expr> all) {
        foreach (var e in all) {
            if (e.Type is not Ty.Plain { IsWhole: true, Type.IsVector: false }) {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Lane <c>v[k]</c> of a vector: in memory the number that lies there, else a choice between the lanes. It is a value and no
    /// place, since what is known of a vector is known of each lane by its name.
    /// </summary>
    Expr LaneOf(Syntax s, Expr from, Ty.Plain vector) {
        var (scalar, count) = (vector.Lane, vector.Type.Lanes);
        var at = Index(s, count);
        if (at.Type.IsUnknown) return at;
        if (at is Literal known) return from is MemoryRead whole ? LaneRead(whole, scalar, (int)known.Range.Low, s.Span) : Part(from, scalar, 0, 1, (int)known.Range.Low);
        if (from is MemoryRead lies) {
            var there = new Advance(lies.At, at, Measure.Of(scalar.InMemory(), LayoutRule.State).Size);
            var (store, name) = Keep(lies.Viewed ? Through(scalar, there, lies.Only) : Remembered(scalar, there, s.Span));
            return After(store, name);
        }
        return Once(from, all => Once(In(at, Ty.U32), k => Enumerable.Range(0, count).Select(lane => Part(all, scalar, 0, 1, lane)).Reverse().Aggregate((rest: (Expr?)null, lane: count - 1),
            (now, one) => (now.rest is null ? one : new Choose(scalar, new Comparison(Cmp.Eq, k, Constant(Ty.U32, now.lane)), one, now.rest) { Range = one.Range.Join(now.rest.Range) }, now.lane - 1)).rest!));
    }

    /// <summary>Reads one lane of a vector in memory.</summary>
    Expr LaneRead(MemoryRead vector, Ty scalar, int lane, Span span) {
        var at = Past(vector.At, lane * Measure.Of(scalar.InMemory(), LayoutRule.State).Size);
        var part = vector.Viewed ? Through(scalar, at, vector.Only) : Remembered(scalar, at, span);
        return vector.Of is { } of && part is MemoryRead lone ? lone with { Of = of } : part;  // A lane of a member can go with it.
    }
}
