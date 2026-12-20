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
    /// <summary>Names that act as built-in functions where a module declares no function of the same name. They are not reserved.</summary>
    internal static readonly string[] OverLanes = ["sum", "all", "any"];

    /// <summary>Adds the lanes of a vector. In a fixed-point formula the sum stays exact.</summary>
    /// <param name="saturates">Holds an integer sum at the ends of its type, for <c>sat</c>.</param>
    Expr Summed(Syntax s, Syntax inner, Ty? want, bool saturates = false) {
        var lanes = LanesOf(inner);
        var of = Unwrapped(() => Bind(inner, Flexible(inner) && lanes is > 1 and <= 4 && want?.Pir is { IsNumeric: true } to ? new Ty.Plain(PType.Vec(to.Kind, lanes)) : null));
        if (of.Type.IsUnknown) {
            return of;
        }
        if (of.Type.Pir is not { IsVector: true, IsNumeric: true } t) {
            return Bad("T001", inner.Span, new($"`sum` expects a vector of numbers, but found `{of.Type}`") {
                Help = of.Type.Pir is { IsNumeric: true } ? "Leave out `sum`, since this is a single number." : of.Type is Ty.Array or Ty.View or Ty.Table ? "Add the elements in a `for` loop." : null,
            }, Stand(s.Span, inner.Text));
        }
        if (LongNumber(of) is { } error) {
            return error;
        }
        var first = new List<Statement>();
        of = Steadied(of, first);
        // Only the whole sum has to fit under `sat` and before an `else`, as in a sum that is written out.
        var exact = t.IsInt && where != Where.Shader && (saturates || failing is not null && !wrapping);
        var total = LaneOf(of, 0, inner);
        for (var i = 1; i < t.Lanes && !total.Type.IsUnknown; i++) {
            total = Arithmetic(Arith.Add, total, LaneOf(of, i, inner), inner.Span, inner.Span, s.Span, wrapping ? Mode.Wrap : Mode.Proved, exact);
        }
        if (total.Type.IsUnknown) {
            return total;
        }
        if (exact) {
            total = saturates ? Converted(new Ty.Plain(t.Element), total, Mode.Sat, s.Span, s) : Held(total, new Ty.Plain(t.Element));
        }
        return Afterwards(first, total);
    }

    /// <summary>Asks whether a comparison holds in every lane, or in one.</summary>
    Expr AskedOfLanes(Syntax s, string name, Syntax inner) {
        var asked = Ungroup(inner);
        if (asked is not { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } || CompareOf(op.Kind) is not { } cmp) {
            return Nothing(inner) ? UnknownValue : Bad("T007", inner.Span, new($"`{name}` expects a comparison of vectors") {
                Help = asked.Has("and") || asked.Has("or") ? $"Write one `{name}(...)` for each comparison." : $"Compare two vectors inside, as in `{name}(a <= b)`.",
            }, Stand(s.Span, "true"));
        }
        var (l, r) = (asked.Nodes[0], asked.Nodes[^1]);
        var (a, b) = Unwrapped(() => Pair(l, r, null));
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        var lanes = Math.Max(a.Type.Pir?.Lanes ?? 0, b.Type.Pir?.Lanes ?? 0);
        if (lanes < 2) {
            return Bad("T007", inner.Span, new($"`{name}` expects a comparison of vectors, but found `{a.Type}` and `{b.Type}`") {
                Help = $"Leave out `{name}` to compare single values.",
            }, Stand(s.Span, $"({inner.Text})"));
        }
        if (a.Type.Pir is not { IsNumeric: true } x || b.Type.Pir is not { IsNumeric: true } y || x.IsVector && y.IsVector && x.Lanes != y.Lanes) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        var first = new List<Statement>();
        (a, b) = (Steadied(a, first, Disturbs(a) || Disturbs(b)), Steadied(b, first, Disturbs(b)));
        Expr? whole = null;
        for (var i = 0; i < lanes; i++) {
            var lane = Compared(cmp, LaneOf(a, i, l), LaneOf(b, i, r), l, r, asked);
            if (lane.Type.IsUnknown) {
                return lane;
            }
            whole = whole is null ? lane : new Logic(name == "all", whole, lane);
        }
        whole = new Lanewise(name == "all", cmp, a, b, whole!);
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
        return new Sequence(all, e) { Range = e.Range, Exact = e.Exact is { } plan ? Put(plan) ?? plan : null };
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
                // A `sum` in a lane: what it kept goes first, and its formula stays whole. A name for it would round.
                case Sequence q when q.First.All(s => s is Store or Branch):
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
                return several ? Part(e, type, 0, 1, lane) : e;
            case MemoryRead m:
                // Each place in the code reads by itself.
                return several ? LaneRead(m, type, lane, s.Span) is var one && one.Type.IsUnknown ? one : one with { Range = one.Range.Meet(m.Range) } : m with { };
            case Operate { Op: Arith.Min or Arith.Max } o:
                return Least(s, o.Op, LaneOf(o.A, lane, s), LaneOf(o.B, lane, s), s, s);
            case Operate o:
                return Arithmetic(o.Op, LaneOf(o.A, lane, s), LaneOf(o.B, lane, s), s.Span, s.Span, s.Span, o.Mode);
            case Apply { Op: UnaryOp.Abs } a:
                return Absolute(LaneOf(a.A, lane, s), s, s);
            case Apply a: {
                var x = LaneOf(a.A, lane, s);
                var value = new Apply(type, a.Op, x);
                return type.Pir!.IsFixed ? Exact(value, Formula.Of(x).Unary(false), s.Span, type) : value with { Range = e.Range };
            }
            case Limit l: {
                var (x, low, high) = (LaneOf(l.X, lane, s), LaneOf(l.Low, lane, s), LaneOf(l.High, lane, s));
                var value = new Limit(type, x, low, high);
                return type.Pir!.IsFixed ? Exact(value, Formula.Binary(Arith.Min, Formula.Binary(Arith.Max, Formula.Of(x), Formula.Of(low)), Formula.Of(high)), s.Span, type) : value with { Range = e.Range };
            }
            case Choose c: {
                var (a, b) = (LaneOf(c.A, lane, s), LaneOf(c.B, lane, s));
                var value = new Choose(type, c.Condition, a, b);
                return type.Pir!.IsFixed ? Exact(value, Formula.Join(c.Condition, Formula.Of(a), Formula.Of(b)), s.Span, type) : value with { Range = e.Range };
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

    /// <summary>Reads one lane of a vector in memory.</summary>
    Expr LaneRead(MemoryRead vector, Ty scalar, int lane, Span span) {
        var at = Past(vector.At, lane * Measure.Of(scalar.InMemory(), LayoutRule.State).Size);
        return vector.Viewed ? Through(scalar, at, vector.Only) : Remembered(scalar, at, span);
    }
}
