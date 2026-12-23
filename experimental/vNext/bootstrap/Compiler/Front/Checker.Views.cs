using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Checks views (address plus element length) and proves every access lies in bounds, or records checks for an
/// enclosing <c>else</c> branch.
/// </summary>
public sealed partial class Checker {
    /// <summary>Statements emitted before the current statement to evaluate <c>else</c> guards and temporaries.</summary>
    List<Statement>? ahead;
    /// <summary>Body of the enclosing <c>else</c> branch; null when accesses must be proved statically.</summary>
    Seq<Statement>? failing;

    /// <summary>
    /// <summary>True when an optional value, bounds check, or range check permits an <c>else</c> clause even if proof eliminates the branch.</summary>
    bool asked;

    /// <summary>Returns whether an expression requires no local failure branch (calls are checked only through their arguments).</summary>
    static bool Gives(Expr e) => e switch {
        Literal or Read => true,
        Operate o => Gives(o.A) && Gives(o.B) && (o.Op is Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max
            || o.Op is Arith.Add or Arith.Sub or Arith.Mul && (o.Mode != Mode.Proved || o.Type.Pir is { IsFixed: true } or { IsFloat: true })),
        Apply a => a.Op is UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Not && (a.Op == UnaryOp.Not || a.Type.Pir is { IsInt: false }) && Gives(a.A),
        Comparison c => Gives(c.A) && Gives(c.B), Logic l => Gives(l.A) && Gives(l.B), Lanewise l => Gives(l.Each), Choose c => Gives(c.Condition) && Gives(c.A) && Gives(c.B),
        Limit l => Gives(l.X) && Gives(l.Low) && Gives(l.High), Build b => b.Parts.All(Gives), Pick p => Gives(p.From), Invoke i => i.Args.All(Gives),
        Cast c => Gives(c.A) && (c.ResultMode != Mode.Proved || c.Op == ConvertOp.Convert && c.Type.Pir?.Kind is Kind.Fixed64 or Kind.Float32),
        _ => false,
    };

    /// <summary>Returns whether a statement only computes values and stores them in locals.</summary>
    static bool Gives(Statement s) => s switch {
        Declare { } => true,
        Store kept => Gives(kept.Value),
        Branch b => Gives(b.Condition) && b.Then.All(Gives) && b.Else.All(Gives),
        _ => false,
    };

    /// <summary>Bounds facts proved for the access currently being constructed, attached via <see cref="Vouch"/>.</summary>
    readonly List<(Expr A, BigInteger Plus, Expr B)> proved = [];

    /// <summary>Splits a view into address and length, running <see cref="First"/> before either.</summary>
    readonly record struct Seen(Ty.View Type, Expr At, Expr Length, Statement? First);

    static bool IsType(SyntaxKind k) => k is SyntaxKind.RangedType or SyntaxKind.NamedType or SyntaxKind.ArrayType or SyntaxKind.ViewType or SyntaxKind.ReferenceType or SyntaxKind.MaybeType or SyntaxKind.BehaviourType;

    // ---- View types

    /// <summary>Parses <c>[T]</c>, <c>&amp;[T]</c>, and (when allowed as a place) <c>[T; N]</c>; returns null for other syntax.</summary>
    Ty? Viewed(Syntax s, bool place) {
        var inner = s.Kind == SyntaxKind.ReferenceType && s.Nodes.Count > 0 ? s.Nodes[0] : s;
        if (inner.Kind != SyntaxKind.ViewType && !(inner.Kind == SyntaxKind.ArrayType && (place || s.Kind == SyntaxKind.ReferenceType)) || inner.Nodes.Count == 0) {
            return null;
        }
        if (Made(inner) is not (var element, var count)) return Ty.Unknown;
        var view = new Ty.View(element, s.Kind == SyntaxKind.ReferenceType);
        if (count is { } length) {
            if (Whole(length, "a view's length") is not { } n) return Ty.Unknown;
            if (n > view.Lengths.High) {
                Error("R008", length.Span, new($"View length `{n}` exceeds the `{view.Lengths.High}`-element limit for `{element}`") {
                    Note = $"Each element has a stride of {Many(Range.Exactly(view.Stride), "byte")}, and a view holds at most 4294967295 bytes.",
                    Help = $"Use at most `{view.Lengths.High}` elements.",
                }, Stand(length.Span, $"{view.Lengths.High}"));
                return Ty.Unknown;
            }
            view = view with { Count = (uint)n };
        }
        if (place || !view.IsPlace) return view;
        Error("T026", s.Span, new($"Fixed-length view `{view}` cannot be stored here") {
            Note = "Fixed-length views are allowed only as parameters or inferred `let` bindings.",
            Help = "Use a view without a length for storage.",
        }, Stand(s.Span, $"{view with { Count = null }}"));
        return Ty.Unknown;
    }

    /// <summary>Parses the element type and optional length expression of <c>[T]</c> or <c>[T; N]</c>.</summary>
    (Ty Element, Syntax? Count)? Made(Syntax s) {
        if (s.Kind is not (SyntaxKind.ViewType or SyntaxKind.ArrayType) || s.Nodes.Count == 0 || Elsewhere(s)) {
            return null;
        }
        var element = Stored(s.Nodes[0]);
        return element.IsBroken ? null : (element, s.Kind == SyntaxKind.ArrayType && s.Nodes.Count > 1 ? s.Nodes[1] : null);
    }

    // ---- View decomposition

    static Expr Number(BigInteger n) => Constant(Ty.U64, n);

    /// <summary>Decomposes a view or array-in-memory expression into address and length; returns null otherwise.</summary>
    Seen? See(Expr e) {
        if (e is MemoryRead { Type: Ty.Array array } place) {
            var at = place.At.Type == Ty.Ptr ? place.At : new Retyped(Ty.Ptr, place.At);
            e = View(new Ty.View(array.Element, !place.Only, (uint)array.Count), at, Number(array.Count));
        }
        if (e.Type is not Ty.View type) {
            return null;
        }
        // A projection may discard either part, so split eagerly only if neither needs to run first.
        if (e is Build { Eager: true, Parts: var parts }) {
            return new(type, parts[0], parts.Count > 1 ? parts[1] : Number(type.Count!.Value), null);
        }
        Statement? first = null;
        if (e is not Read) {
            (first, e) = Keep(e);
        }
        return new(type, Part(e, Ty.Ptr, 0, 1, -1), type.Count is { } n ? Number(n) : Part(e, Ty.U64, 1, 1, -1), first);
    }

    /// <summary>Binds <paramref name="e"/> to a temporary local so it evaluates once and can be referenced by name.</summary>
    (Statement Store, Read Name) Keep(Expr e) {
        var v = new Variable("kept", e.Type, VariableKind.Local, current.Syntax.Span);
        flow.Assign(v);
        return (Written(Whole(v), e), (Read)ReadPlace(Whole(v)));
    }

    /// <summary>Returns whether a binding of <paramref name="e"/>'s declared type would round or overflow its exact formula.</summary>
    internal static bool Rounds(Expr e) {
        if (e.Exact is not { Op: not (Form.Read or Form.Number) } plan || e.Type.Pir is not { } held) {
            return false;
        }
        var scale = held.IsFixed ? Fixed.Scale(held.Kind) : 1;
        return !plan.To(scale).D.IsOne || !plan.At(scale).Within(Range.Of(held.Element));
    }

    /// <summary>Evaluates <paramref name="e"/> once into a temporary before calling <paramref name="use"/> unless it is already eager.</summary>
    Expr Once(Expr e, Func<Expr, Expr> use) {
        if (e.Eager || e.Type.IsUnknown) {
            return use(e);
        }
        var (store, name) = Keep(e);
        return After(store, use(name));
    }

    static Expr After(Statement? first, Expr e) => first is null ? e : new Sequence(new[] { first }, e) { Range = e.Range };

    static Expr View(Ty.View type, Expr at, Expr length) => new Build(type, type.Count is null ? new[] { at, length } : [at]);

    /// <summary>Materializes an expression in source order when an enclosing <c>else</c> branch is active.</summary>
    Expr Settled(Expr e, Span span) {
        if (e is Sampled { Place: not null } or ShownStruct) {
            return e;  // Handled directly by `match` or `let`.
        }
        if (e.Type is Ty.Maybe maybe) {
            asked = true;
            if (failing is null && Drops(span)) {
                return e;
            }
            if (failing is null && current.Result.IsBroken) {
                return UnknownValue;  // The result type is already broken. Suppress the secondary error.
            }
            if (failing is null) {
                var fix = fallback is { } site ? Stand(Span.At(site.End), $" else {{ {Exit(site.Result)} }}") : Stand(span, Zero(maybe.Of));
                return Bad("T032", span, new($"Optional value {Quoted(Text(span), "here")} of type `{maybe}` may be `none`") {
                    Help = span == dropped ? "Unwrap it with `if let`, bind it with `let` and an exiting `else` branch, or drop it with `let _ =`."
                        : $"Say what to take instead of `none`, as in `({(Quoted(Text(span), "") is { Length: > 0 } ? Text(span) : "...")} else {(maybe.Of.Pir is null ? "..." : Zero(maybe.Of))})`, unwrap it with `if let`, or bind it with `let` and an exiting `else` branch.",
                }, fix);
            }
            var (store, name) = Keep(e);
            ahead!.Add(store);
            var (there, answer) = Answer(name, maybe);
            Fail(there);
            if (ending.TryGetValue(e, out var end)) {
                answer = Known(answer, end.Facts, end.Of);
            }
            return answer;
        }
        if (ahead is null || e.Exact is not null || lanesLater && e is Operate { Type.Pir.IsInt: true } || e.Eager || e.Type.IsUnknown || e.Type == Ty.None || e.Type.InPlace || failing is null && Still(e)) {
            return e;
        }
        var (kept, read) = Keep(e);
        ahead!.Add(kept);
        return read;
    }

    /// <summary>Returns whether <paramref name="e"/> depends only on locals and constants (no calls, random draws, or memory reads).</summary>
    static bool Still(Expr e) => (e.Eager || e is Operate or Apply or Comparison or Logic or Lanewise or Choose or Limit or Cast or TableRead) && Escapes.Children(e).All(Still);

    /// <summary>
    /// Hoists calls, random draws, and memory reads from both arms of a conditional expression into an earlier branch
    /// that stores their results in locals, preserving source evaluation order relative to later calls. Returns the
    /// condition (cached in a local if non-eager) shared by the branch and the conditional.
    /// </summary>
    Expr InTurn(Expr condition, List<Statement> ifTrue, List<Statement> ifFalse) {
        if (!condition.Eager) {
            (var store, condition) = Keep(condition);
            ahead!.Add(store);
        }
        var (one, other) = (Within(ahead!, ifTrue), Within(ahead!, ifFalse));
        ahead!.Add(new Branch(condition, one.ToArray(), other.ToArray()));
        return condition;
    }

    /// <summary>Hoists local declarations from <paramref name="behind"/> into <paramref name="before"/> so they stay in scope afterward, returning the remaining statements.</summary>
    static List<Statement> Within(List<Statement> before, List<Statement> behind) {
        before.AddRange(behind.Select(s => s is Store kept ? new Declare(kept.Place.Root) : s).OfType<Declare>());
        return [.. behind.Where(s => s is not Declare { })];
    }

    /// <summary>Tests presence and extracts the value. An absent view uses <c>u64</c> maximum as its length instead of a separate flag.</summary>
    (Expr There, Expr Value) Answer(Read name, Ty.Maybe maybe) {
        if (maybe.Of is not Ty.View { Count: null } of) {
            return (Part(name, Ty.Bool, maybe.Of.Leaves.Count(), 1, -1), Part(name, maybe.Of, 0, maybe.Of.Leaves.Count(), -1));
        }
        var length = new Read(new Place(name.Place.Root, 1, 1, -1, Ty.U64));
        flow.Know(length.Place, of.Lengths);
        return (new Comparison(Cmp.Ne, length, Number(ulong.MaxValue)), Part(name, maybe.Of, 0, maybe.Of.Leaves.Count(), -1));
    }

    /// <summary>Branches to the active <c>else</c> when <paramref name="condition"/> is false, then narrows the fallthrough path.</summary>
    void Fail(Expr condition) {
        Narrow(condition, true);
        var steps = ahead!;
        // Repeat simple exits. Share a larger failure branch and run intervening stores only if earlier checks passed.
        if (failing is not ([Break or Continue or Leave { Value: null or { Eager: true } }])
            && steps.FindLastIndex(s => s is Branch b && b.Else == failing) is >= 0 and var i) {
            var (store, passed) = Keep(((Branch)steps[i]).Condition);
            var between = steps.GetRange(i + 1, steps.Count - i - 1);
            steps.RemoveRange(i, steps.Count - i);
            steps.Add(store);
            between = Within(steps, between);
            between.Add(new Store(passed.Place, condition));
            steps.Add(new Branch(passed, between.ToArray(), Seq<Statement>.Empty));
            condition = passed;
        }
        steps.Add(new Branch(condition, Seq<Statement>.Empty, failing!));
    }

    /// <summary>Checks a conditionally executed subexpression without letting its guards attach to an enclosing <c>else</c>.</summary>
    /// <param name="turn">Collects the statements that must run before the expression, for <see cref="InTurn"/>; null if they stay in place.</param>
    T Behind<T>(Func<T> bind, List<Statement>? turn = null) {
        var saved = (ahead, failing, fallback);
        (ahead, failing, fallback) = (turn, null, null);
        behind++;
        var made = bind();
        behind--;
        (ahead, failing, fallback) = saved;
        return made;
    }

    /// <summary>Nesting depth of conditional expressions whose side effects may not run.</summary>
    int behind;

    // ---- Range and linear facts

    /// <summary>Returns the inner value of <paramref name="e"/> without leading setup statements (which do not affect its value).</summary>
    internal static Expr Unled(Expr e) => e is Sequence q ? Unled(q.Then) : e;

    /// <summary>Returns the solver term for a scalar read or vector lane, or null if untracked.</summary>
    static Term? TermOf(Expr e, int lane = -1) => Unled(e) switch {
        Read { Place: { Root: { Kind: not VariableKind.Old } root } p } r when r.Type.Pir is { IsVector: var several } single && several == lane >= 0 && (p.Count == 1 || single.IsWide) => new(root, p.Leaf, several ? lane : p.Lane),
        MemoryRead { Holds: { } held } => new(held, 0),
        Sampled { Holds: { } held } => new(held, 0),
        // The steps of a fixed-point number go by its name.
        Cast { Op: ConvertOp.Raw, A: { Type.Pir: { IsFixed: true, IsVector: false } } of } when lane < 0 => TermOf(of),
        _ => null,
    };

    /// <summary>Returns the proved range of <c>a - b</c> (or the union across lanes for vectors).</summary>
    Range Apart(Expr a, Expr b) {
        if (Linear(a) is var (x, p) && Linear(b) is var (y, q)) {
            return flow.Apart(x, y) is { } known ? known.IsEmpty ? known : new(known.Low + p - q, known.High + p - q) : Range.Any;
        }
        // A scalar beside a vector broadcasts to every lane.
        if (a.Type.Pir is not { } t || b.Type.Pir is not { } u || t.Element != u.Element || t.IsVector && u.IsVector && t.Lanes != u.Lanes) {
            return Range.Any;
        }
        var all = Range.Nothing;
        for (var i = 0; i < Math.Max(t.Lanes, u.Lanes); i++) {
            if (TermOf(a, t.IsVector ? i : -1) is not { } one || TermOf(b, u.IsVector ? i : -1) is not { } two || flow.Apart(one, two) is not { } here) {
                return Range.Any;
            }
            all = all.Join(here);
        }
        return all;
    }

    /// <summary>Extracts <c>term + constant</c> from a checked (non-wrapping, non-saturating) integer expression.</summary>
    static (Term Name, BigInteger Plus)? Linear(Expr e) => e.Type is not Ty.Plain { IsWhole: true } ? null : Unled(e) switch {
        Literal l => (default, l.Range.Low),
        Read or MemoryRead or Sampled or Cast { Op: ConvertOp.Raw } => TermOf(e) is { } name ? (name, 0) : null,
        Cast { Op: ConvertOp.Convert or ConvertOp.Wrap } c when c.A.Range.Within(Range.Of(c.Type.Pir!)) => Linear(c.A),
        Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub } o when Unled(o.B) is Literal by && Linear(o.A) is var (x, p) => (x, o.Op == Arith.Add ? p + by.Range.Low : p - by.Range.Low),
        Operate { Mode: Mode.Proved, Op: Arith.Add } o when Unled(o.A) is Literal by && Linear(o.B) is var (x, p) => (x, p + by.Range.Low),
        _ => null,
    };

    /// <summary>Enumerates <c>(expr, delta)</c> pairs where <paramref name="e"/> is at most <c>expr - delta</c>.</summary>
    static IEnumerable<(Expr At, BigInteger Less)> Over(Expr e) {
        IEnumerable<(Expr, BigInteger)> Less(Expr of, BigInteger by) => Over(of).Select(o => (o.At, o.Less + by));
        e = Unled(e);
        IEnumerable<(Expr, BigInteger)> all = [(e, 0)];
        if (e is Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: Ty.Plain { IsWhole: true } } c && c.A.Range.Within(Range.Of(c.Type.Pir!))) {
            return Over(c.A);
        }
        if (e is Limit { Type: Ty.Plain { IsWhole: true } } l) {
            return [.. all, .. Over(l.High)];
        }
        if (e is not Operate { Type: Ty.Plain { IsWhole: true } } o) {
            return all;
        }
        var (a, b) = (o.A.Range, o.B.Range);
        return o.Op switch {
            Arith.Min => [.. all, .. Over(o.A), .. Over(o.B)],
            Arith.Div when a.Low >= 0 && b.Low >= 1 => [.. all, .. Less(o.A, a.Low >= 1 && b.Low >= 2 ? 1 : 0)],  // A part of 1 or more is less than the whole.
            Arith.Shr when a.Low >= 0 => [.. all, .. Less(o.A, a.Low >= 1 && b.Low >= 1 ? 1 : 0), .. Scaled(o)],
            Arith.Rem when b.Low >= 1 => [.. all, .. Less(o.B, 1), .. a.Low >= 0 ? Over(o.A) : []],
            Arith.And => [.. all, .. a.Low >= 0 ? Over(o.A) : [], .. b.Low >= 0 ? Over(o.B) : []],
            // The part of a number times no more than what it was divided by, as in `length(v) / 16 * 16`.
            Arith.Mul when Quotient(o.A) is var (x, by) && b.Low >= 0 && b.High <= by => [.. all, .. Over(x)],
            Arith.Mul when Quotient(o.B) is var (x, by) && a.Low >= 0 && a.High <= by => [.. all, .. Over(x)],
            Arith.Sub when o.Mode == Mode.Sat && b.Low >= 0 => [.. all, .. Over(o.A)],
            Arith.Sub when o.Mode == Mode.Proved && b.Low >= 0 => [.. all, .. Less(o.A, b.Low)],
            Arith.Add when o.Mode == Mode.Proved => [.. all, .. b.High <= 0 || Unled(o.B) is Literal ? Less(o.A, -b.High) : [], .. a.High <= 0 || Unled(o.A) is Literal ? Less(o.B, -a.High) : []],
            Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.Max or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => all,
        };
    }

    /// <summary>Reads a nonnegative number that is divided by a constant, with <c>/</c> or <c>&gt;&gt;</c>.</summary>
    static (Expr Of, BigInteger By)? Quotient(Expr e) => Unled(e) switch {
        Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: Ty.Plain { IsWhole: true } } c when c.A.Range.Within(Range.Of(c.Type.Pir!)) => Quotient(c.A),
        Operate { Type: Ty.Plain { IsWhole: true }, Op: Arith.Div, A.Range.Low.Sign: >= 0 } o when Unled(o.B) is Literal { Range.Low: { Sign: > 0 } by } => (o.A, by),
        Operate { Type: Ty.Plain { IsWhole: true }, Op: Arith.Shr, A.Range.Low.Sign: >= 0 } o when Unled(o.B) is Literal { Range.Low: var by } => (o.A, BigInteger.One << (int)by),
        _ => null,
    };

    /// <summary>Bounds <c>(x * y) &gt;&gt; n</c> below positive <c>y</c> (or at zero when <c>y == 0</c>) for nonnegative factors with <c>x &lt; 2^n</c>.</summary>
    static IEnumerable<(Expr, BigInteger)> Scaled(Operate shift) {
        if (Unled(shift.A) is not Operate { Op: Arith.Mul, Mode: Mode.Proved } of || Unled(shift.B) is not Literal by || of.A.Range.Low < 0 || of.B.Range.Low < 0) {
            return [];
        }
        var whole = BigInteger.One << (int)by.Range.Low;
        IEnumerable<(Expr, BigInteger)> Part(Expr x, Expr y) => x.Range.High < whole ? Over(y).Select(o => (o.At, o.Less + (y.Range.Low >= 1 ? 1 : 0))) : [];
        return [.. Part(of.A, of.B), .. Part(of.B, of.A)];
    }

    /// <summary>Enumerates <c>(expr, delta)</c> pairs where <paramref name="e"/> is at least <c>expr + delta</c>.</summary>
    static IEnumerable<(Expr At, BigInteger More)> Under(Expr e) => Unled(e) switch {
        Operate { Type: Ty.Plain { IsWhole: true }, Mode: Mode.Proved, Op: Arith.Add } o => [(o, 0), (o.A, o.B.Range.Low), (o.B, o.A.Range.Low)],
        // What is added and stopped at the end of the type is at least what it was added to.
        Operate { Type: Ty.Plain { IsWhole: true }, Mode: Mode.Sat, Op: Arith.Add } o => [(o, 0), .. o.B.Range.Low >= 0 ? new[] { (o.A, BigInteger.Zero) } : [], .. o.A.Range.Low >= 0 ? new[] { (o.B, BigInteger.Zero) } : []],
        Operate { Type: Ty.Plain { IsWhole: true }, Op: Arith.Max } o => [(o, 0), .. Under(o.A), .. Under(o.B)],
        Limit { Type: Ty.Plain { IsWhole: true } } l => [(l, 0), .. Under(l.Low)],  // Its lower end is proved to be at most its upper one.
        _ => [(e, 0)],
    };

    /// <summary>Returns whether current ranges and difference constraints prove <c>a + k &lt;= b</c>.</summary>
    bool Proves(Expr a, BigInteger k, Expr b) {
        if (a.Range.IsEmpty || b.Range.IsEmpty || a.Range.High + k <= b.Range.Low) {
            return true;
        }
        // max(x, y) <= b holds only if both operands are <= b.
        if (Unled(a) is Operate { Op: Arith.Max } m) {
            return Proves(m.A, k, b) && Proves(m.B, k, b);
        }
        // What lies under both sides lies under the lesser, and what lies under a number and its upper stop lies under it once it is stopped there.
        if (Unled(b) is Operate { Op: Arith.Min } n && Proves(a, k, n.A) && Proves(a, k, n.B) || Unled(b) is Limit stopped && Proves(a, k, stopped.X) && Proves(a, k, stopped.High)) {
            return true;
        }
        if (Middle(a) is var (_, high, less) && Proves(high, k - less, b) || Middle(b) is var (low, _, _) && Proves(a, k, low)) {
            return true;
        }
        // Names that stand on both sides fall out, as in `bag - taken + taken <= bag`.
        if (Terms(a) is var (few, plus) && Terms(b) is var (more, added) && Sum.Of([.. few, .. more.Select(n => (n.Of, -n.Times))]) is var sum
            && (flow.KnowsSums || sum.Names.Count < few.Length + more.Length) && flow.Total(sum).High + plus + k <= added) {
            return true;
        }
        return Under(b).Any(u => (Linear(u.At) ?? (default, u.At.Range.Low)) is var (y, q)
            && Over(a).Any(o => (Linear(o.At) ?? (default, o.At.Range.High)) is var (x, p) && flow.Proves(x, k + p - q - o.Less - u.More, y)));
    }

    /// <summary>Records <c>a + k &lt;= b</c> into the current flow from a satisfied condition.</summary>
    void Learn(Expr a, BigInteger k, Expr b) {
        if (Middle(b) is var (_, high, less)) Learn(a, k + less, high);
        if (Middle(a) is var (low, _, _)) Learn(low, k, b);
        if (Terms(a) is ({ Length: > 0 } names, var by)) Learn(names, by + k, b);
        foreach (var u in Under(a)) {
            foreach (var o in Over(b)) {
                if (Linear(u.At) is var (x, p) && Linear(o.At) is var (y, q)) {
                    flow.Learn(x, k + p - q + o.Less + u.More, y);
                } else if (Terms(u.At) is var (few, plus) && Terms(o.At) is var (more, added)) {
                    // `taken <= 4 - bag` bounds the sum of the two names, and `start + count <= length(v)` a sum of three.
                    flow.Know(Sum.Of([.. few, .. more.Select(n => (n.Of, -n.Times))]), added - plus - k - o.Less - u.More);
                }
            }
        }
    }

    /// <summary>Records of <c>of + plus &lt;= x / 4</c> that four times the left side is at most <c>x</c>, for each quotient that <paramref name="b"/> is at most.</summary>
    void Learn((Term Of, BigInteger Times)[] of, BigInteger plus, Expr b) {
        foreach (var (at, less) in Over(b)) {
            if (Quotient(at) is not var (x, by)) continue;
            var (many, more) = (of.Select(n => (n.Of, n.Times * by)).ToArray(), (plus + less) * by);
            foreach (var o in Over(x)) {
                if (Terms(o.At) is ({ Length: > 0 } all, var added)) flow.Know(Sum.Of([.. many, .. all.Select(n => (n.Of, -n.Times))]), added - more - o.Less);
            }
            Learn(many, more, x);
        }
    }

    /// <summary>Records difference constraints implied by a satisfied comparison <paramref name="op"/>.</summary>
    void Compare(Cmp op, Expr a, Expr b) {
        if (op is Cmp.Lt or Cmp.Le or Cmp.Eq) {
            Learn(a, op == Cmp.Lt ? 1 : 0, b);
        }
        if (op is Cmp.Gt or Cmp.Ge or Cmp.Eq) {
            Learn(b, op == Cmp.Gt ? 1 : 0, a);
        }
        // What is at most a number and is not that number is less.
        if (op == Cmp.Ne) {
            if (Proves(a, 0, b)) Learn(a, 1, b);
            else if (Proves(b, 0, a)) Learn(b, 1, a);
        }
    }

    // ---- Bounds checks

    /// <summary>Checks an index, length, or slice bound as a nonnegative <c>u64</c>.</summary>
    Expr? AsCount(Syntax s, Edit fix) => AsCount(s, fix, out _);

    /// <summary>Checks an index, length, or slice bound as a nonnegative <c>u64</c>, returning any proved sum expression in <paramref name="sum"/>.</summary>
    Expr? AsCount(Syntax s, Edit fix, out Operate? sum) {
        var e = Unwrapped(() => Bind(s, Ty.U64));
        // Under an active `else`, unwrap the temporary store just emitted.
        var value = e is Read { Place.Root: var root } && ahead is [.., Store { Place.Root: var last, Value: var given }] && last == root ? given : e;
        while (Unled(value) is Cast c && c.A.Range.Within(Range.Of(c.Type.Pir!))) {
            value = c.A;
        }
        sum = Unled(value) is Operate { Mode: Mode.Proved, Op: Arith.Add } o ? o : null;
        if (e.Type.IsUnknown) {
            return null;
        }
        if (e.Type.Scalar is not { IsInt: true } t) {
            Error("T001", s.Span, new($"View index or length requires an integer, found `{e.Type}`") { Help = e.Type is Ty.Enum en ? $"Convert `{s.Text}` to `{en.Number}` explicitly." : "Pass a nonnegative integer expression." }, e.Type is Ty.Enum n ? Convert(s.Span, n, n.Number, s.Text) : Stand(s.Span, "0"));
            return null;
        }
        if (failing is not null && e is not (Literal or Read) && Linear(e) is null) {
            var (store, name) = Keep(e);
            ahead!.Add(store);
            e = name;
        }
        if (t.IsSigned && e.Range.Low < 0 && !Inside(Constant(e.Type, 0), 0, e, "R011", s.Span, () => e.Range.High < 0 ? new($"Negative view index or length {Said(e)}") { Note = e.Range.Low == e.Range.High ? null : "Every value in its inferred range is negative.", Help = "Use a nonnegative integer index or length." }
            : new($"Cannot prove that {Quoted(s.Text, "this value")} is nonnegative") { Note = $"Its inferred range is {Said(e)}, and indices and lengths start at `0`.", Help = Guard(s.Text, ">=", "0", e) }, fix)) {
            return null;
        }
        var most = (BigInteger)ulong.MaxValue;
        if (e.Range.High > most && !Inside(e, 0, Constant(e.Type, most), "R011", s.Span, () => e.Range.Low > most ? new($"View index or length {Said(e)} exceeds the maximum `u64` value `{most}`") { Help = "Use a value that fits in `u64`." }
            : new($"Cannot prove that {Quoted(s.Text, "this value")} fits in `u64`") { Note = $"Its inferred range is {Said(e)}.", Help = Guard(s.Text, "<=", $"{most}", e) }, fix)) {
            return null;
        }
        return Counted(e);
    }

    /// <summary>Converts an integer proved to fit in <c>u64</c> to <c>u64</c>.</summary>
    static Expr Counted(Expr e) => e is Literal ? Number(BigInteger.Max(0, e.Range.Low)) : In(e with { Range = e.Range.Through(n => BigInteger.Clamp(n, 0, ulong.MaxValue)) }, Ty.U64);

    /// <summary>Requires <c>a + k &lt;= b</c> (<c>k</c> is 0 or 1), via proof, active <c>else</c>, or diagnostic.</summary>
    bool Inside(Expr a, int k, Expr b, string code, Span span, Func<Message> problem, Edit fix) {
        asked = true;
        if (Proves(a, k, b)) {
            proved.Add((a, k, b));
            return true;
        }
        if (failing is not null) {
            Fail(new Comparison(k == 0 ? Cmp.Le : Cmp.Lt, a, b));
            return true;
        }
        Error(code, span, problem(), unstored ?? fix);
        return false;
    }

    /// <summary>Placeholder edit deleting an enclosing assignment while its target expression is being checked.</summary>
    Edit? unstored;

    T Storing<T>(Span statement, Func<T> bind) {
        unstored = Stand(statement, "");
        var made = bind();
        unstored = null;
        return made;
    }

    /// <summary>Attaches proved bounds facts that are safe to re-evaluate to an address expression.</summary>
    Expr Vouch(Expr at) {
        var facts = proved.Where(f => Again(f.A) && Again(f.B) && !(f.A is Literal && f.B is Literal)).ToArray();
        proved.Clear();
        return facts.Length == 0 ? at : new Vouched(at, facts);
    }

    /// <summary>Recognizes bounds expressions that can be repeated without repeating calls. Memory reads are allowed.</summary>
    static bool Again(Expr e) => e switch {
        Literal or Read => true, Operate o => Again(o.A) && Again(o.B), Cast c => Again(c.A), Pick p => Again(p.From), MemoryRead m => Again(m.At), Advance a => Again(a.From) && Again(a.By), Retyped r => Again(r.A),
        Vouched v => Again(v.At), _ => false,
    };

    /// <summary>Formats a value range using <see cref="Bounds.Show"/>.</summary>
    static string Said(Expr e) => Bounds.Show(e.Type.Pir!.Kind, e.Range.Low, e.Range.High);

    /// <summary>Formats an element or byte count range with singular/plural agreement.</summary>
    static string Many(Range of, string one = "element") => of.Low == of.High ? $"{of.Low} {one}{(of.Low.IsOne ? "" : "s")}"
        : of.High >= uint.MaxValue ? of.Low.IsZero ? $"an unknown number of {one}s" : $"at least {Many(Range.Exactly(of.Low), one)}" : $"from {of.Low} to {of.High} {one}s";

    /// <summary>Formats a short source snippet in backticks, or returns <paramref name="otherwise"/> if too long or multiline.</summary>
    static string Quoted(string text, string otherwise) => text.Length <= 40 && !text.Contains('\n') ? $"`{text}`" : otherwise;

    /// <summary>Builds a bounds diagnostic message for an out-of-range index, start, or end on <paramref name="view"/>.</summary>
    Message Outside(string what, Expr at, string text, int more, Expr length, string view) {
        var has = $"`{view}` has {Many(length.Range)}";
        if (!at.Range.IsEmpty && at.Range.Low + more > length.Range.High) {
            return new($"{what} {Said(at)} is outside `{view}`") { Note = $"{has}{(more == 1 && length.Range.High > 0 ? ", indexed from `0`" : "")}." };
        }
        return new($"Cannot prove that {what.ToLowerInvariant()} {Quoted(text, "here")} is within the bounds of {Quoted(view, "the view")}") {
            Note = at.Range.Low == at.Range.High ? $"{has}." : $"The inferred {what.ToLowerInvariant()} is {Said(at)}. {has}.",
            Help = Guard(text, more == 1 ? "<" : "<=", length.Range.Low == length.Range.High ? $"{length.Range.Low}" : $"length({view})", at),
        };
    }

    /// <summary>
    /// Suggests a guard, binding unstable reads and expressions the range solver cannot track directly.
    /// </summary>
    static string Guard(string a, string op, string b, params Expr[] of) {
        static bool InMemory(Expr e) => e is MemoryRead { Holds: null } || e is Cast c && InMemory(c.A);
        // A call written twice runs twice, and may draw or write each time.
        static bool Calls(Expr e) => e is Invoke or Sequence or Draw || Escapes.Children(e).Any(Calls);
        var bind = of.Any(InMemory) ? "Bind the value to a name with `let`, since memory may change between two reads. Then check"
            : of.Any(e => Linear(e) is null || Calls(e)) ? "Bind the value to a name with `let`, then check" : "Check";
        var test = a.Length + b.Length <= 60 && !$"{a}{b}".Contains('\n') ? $" `{a} {op} {b}`" : " it";
        return $"{bind}{test} before use.{(bind != "Check" ? " Use the same binding in the check and the operation." : b.StartsWith("length(", StringComparison.Ordinal) && b[7..].IndexOfAny(['.', '(', '[']) >= 0 ? " Bind the view with `let` first and use that binding for both reads." : "")}";
    }

    /// <summary>Checks <c>v[i]</c> with a proved or <c>else</c>-guarded index.</summary>
    Expr ElementOf(Syntax s, Seen v) {
        if (v.First is not null && failing is not null) {
            ahead!.Add(v.First);
            v = v with { First = null };
        }
        var fix = Stand(s.Span, Zero(v.Type.Element));
        if (AsCount(AsItIs(s.Nodes[1]), fix) is not { } i
            || !Inside(i, 1, v.Length, "R011", s.Nodes[1].Span, () => Outside("Index", i, s.Nodes[1].Text, 1, v.Length, s.Nodes[0].Text), fix)) {
            return UnknownValue;
        }
        if (v.Type.Element is { Packs: true, InPlace: false }) {
            Packed(v.Type.Element, s.Span);
            return UnknownValue;
        }
        return Through(v.Type.Element, After(v.First, Vouch(Stepped(v.At, i, v.Type))), !v.Type.Writes);
    }

    /// <summary>The address of element <paramref name="nth"/> of a view at <paramref name="at"/>.</summary>
    static Advance Stepped(Expr at, Expr nth, Ty.View view) => new(at, nth, view.Stride) { Over = view.Element.IsOpen ? view.Element : null };

    /// <summary>Returns <paramref name="type"/> with write permission removed from all nested views.</summary>
    static Ty ReadOnly(Ty type) => type switch {
        Ty.View v => new Ty.View(ReadOnly(v.Element), false, v.Count),
        Ty.Array a => new Ty.Array(ReadOnly(a.Element), a.Count),
        Ty.Record r when Writable(r) => r with { Members = r.Members.Select(m => m with { Type = ReadOnly(m.Type) }).ToArray() },
        _ => type,
    };

    static bool Writable(Ty type) => type switch {
        Ty.View v => v.Writes || Writable(v.Element),
        Ty.Array a => Writable(a.Element),
        Ty.Record r => r.Members.Any(m => Writable(m.Type)),
        _ => false,
    };

    /// <summary>Creates a memory read through a view (allowed in simulation, disallowed in shaders).</summary>
    Expr Through(Ty type, Expr at, bool only) {
        if (where == Where.Shader) {
            Error("E003", current.Syntax.Span, new("Cannot read a view in a shader") {
                Help = "Read state fields with `shown(...)` instead.",
            }, Stand(current.Syntax.Span, ""));
            return UnknownValue;
        }
        current.Effect |= Effect.Sim;
        if (only) {
            type = ReadOnly(type);
        }
        return Counts(type) && SpotOf(at) is { } spot && flow.In(spot, type) is var held
            ? new MemoryRead(type, at) { Only = only, Viewed = true, Holds = held, Range = flow.Of(Whole(held)) } : new MemoryRead(type, at) { Only = only, Viewed = true };
    }

    static bool Counts(Ty type) => type is Ty.Plain { Type: { IsVector: false, IsFloat: false, Kind: not Kind.Bool } };

    /// <summary>Tracks addresses based on names and linear indices. Raw modules can have concurrent writers, so they return null.</summary>
    Spot? SpotOf(Expr at) => module.Raw ? null : at switch {
        Read { Place: { Lane: < 0, Count: 1 } p } => new(p.Root, p.Leaf, 0, Seq<(Term, int)>.Empty),
        StateAddress s => new(s.Field, 0, 0, Seq<(Term, int)>.Empty),
        Vouched v => SpotOf(v.At),
        Retyped r => SpotOf(r.A),
        Advance a when SpotOf(a.From) is { } whole && Terms(a.By) is var (names, plus) && names.All(n => n.Times * a.Stride is var step && step <= int.MaxValue && step >= int.MinValue) => whole with {
            Past = whole.Past + plus * a.Stride, By = names.Length == 0 ? whole.By : whole.By.Concat(names.Select(n => (n.Of, (int)(n.Times * a.Stride)))).ToArray(),
        },
        _ => null,
    };

    /// <summary>Reads an index as a sum of names, each times a constant, and a constant, in the order written: <c>y * 16 + x + 1</c>.</summary>
    static ((Term Of, BigInteger Times)[] Names, BigInteger Plus)? Terms(Expr e) => e.Type is not Ty.Plain { IsWhole: true } ? null : Unled(e) switch {
        Literal l => ([], l.Range.Low),
        Read or MemoryRead or Sampled or Cast { Op: ConvertOp.Raw } => TermOf(e) is { } name ? ([(name, 1)], 0) : null,
        Cast { Op: ConvertOp.Convert or ConvertOp.Wrap } c when c.A.Range.Within(Range.Of(c.Type.Pir!)) => Terms(c.A),
        Operate { Mode: Mode.Proved, Op: Arith.Mul } m when Unled(m.B) is Literal by && Terms(m.A) is var (names, plus) => ([.. names.Select(n => (n.Of, n.Times * by.Range.Low))], plus * by.Range.Low),
        Operate { Mode: Mode.Proved, Op: Arith.Mul } m when Unled(m.A) is Literal by && Terms(m.B) is var (names, plus) => ([.. names.Select(n => (n.Of, n.Times * by.Range.Low))], plus * by.Range.Low),
        Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub } o when Terms(o.A) is var (names, plus) && Terms(o.B) is var (more, by) =>
            ([.. names, .. more.Select(n => (n.Of, o.Op == Arith.Add ? n.Times : -n.Times))], o.Op == Arith.Add ? plus + by : plus - by),
        _ => null,
    };

    /// <summary>Checks slicing syntax <c>v[a..b]</c>, <c>v[a..=b]</c>, and <c>v[a..]</c>.</summary>
    Expr PartOf(Syntax s) {
        if (s.Nodes.Count == 0 || Source(s.Nodes[0], s) is not { } v) {
            return UnknownValue;
        }
        if (s.Nodes.Count == 1) {
            return After(v.First, View(v.Type, v.At, v.Length));
        }
        var before = v.First;
        if (before is not null && failing is not null) {
            ahead!.Add(before);
            before = null;
        }
        var (b, empty) = (v.Length, Stand(s.Span, $"{s.Nodes[0].Text}[0..0]"));
        if (AsCount(AsItIs(s.Nodes[1]), empty) is not { } a) {
            return UnknownValue;
        }
        Operate? sum = null;
        if (s.Nodes.Count > 2) {
            if (AsCount(AsItIs(s.Nodes[2]), empty, out sum) is not { } end) {
                return UnknownValue;
            }
            b = end;
            var inclusive = s.Token(TokenKind.Inclusive) is not null;
            if (!Inside(b, inclusive ? 1 : 0, v.Length, "R011", s.Nodes[2].Span, () => Outside("End", b, s.Nodes[2].Text, inclusive ? 1 : 0, v.Length, s.Nodes[0].Text), empty)) {
                return UnknownValue;
            }
            if (inclusive) {
                sum = null;
                b = b is Literal ? Number(b.Range.Low + 1) : new Operate(Ty.U64, Arith.Add, Mode.Proved, b, Number(1)) {
                    Range = b.Range.Through(n => n + 1).Meet(new(0, v.Length.Range.High))
                };
            }
        }
        if (!Inside(a, 0, b, s.Nodes.Count > 2 ? "R012" : "R011", s.Nodes[1].Span, () => s.Nodes.Count > 2
            ? new(a.Range.Low > b.Range.High ? "Slice starts past its exclusive end" : "Cannot prove that this slice starts at or before its exclusive end") {
                Note = $"The start is in {Said(a)}. The exclusive end is in {Said(b)}.",
                Help = a.Range.Low > b.Range.High ? "Change the bounds so the start is at most the exclusive end." : Guard(s.Nodes[1].Text, "<=", s.Nodes[2].Text, a, b),
            }
            : Outside("Start", a, s.Nodes[1].Text, 0, v.Length, s.Nodes[0].Text), empty)) {
            return UnknownValue;
        }
        // Evaluate start once after source and before end; it supplies both base address and length.
        Statement? start = null;
        var begin = a;
        if (!a.Eager) {
            (start, a) = Keep(a);
        }
        // If end preceded start, the `else` branch already exited.
        var (low, high) = Linear(begin) is var (x, p) && Linear(b) is var (y, q) && x == y ? (BigInteger.Max(0, q - p), q - p + a.Range.Low)  // Both endpoints offset from the same base variable.
            : (BigInteger.Max(0, b.Range.Low - a.Range.High), BigInteger.Min(b.Range.High, v.Length.Range.High));
        var none = a is Literal { Range.High.IsZero: true };
        // Recognize a..a + count so the slice inherits count's symbolic variable.
        Expr? Beside(Expr side, Expr count) => Proves(side, 0, begin) && Proves(begin, 0, side) && count.Range.Low >= 0 && Linear(count) is not null ? Counted(count) : null;
        var many = sum is null ? null : Beside(sum.A, sum.B) ?? Beside(sum.B, sum.A);
        if (many is not null) {
            Learn(b, 0, v.Length);
        }
        var length = many ?? (none ? (b.Range.High <= high ? b : b with { Range = new(b.Range.Low, BigInteger.Max(b.Range.Low, high), b.Range.NotZero) })
            : a is Literal from && b is Literal to ? Number(BigInteger.Max(0, to.Range.Low - from.Range.Low))
            : new Operate(Ty.U64, Arith.Sub, Mode.Proved, b, a) { Range = new(low, BigInteger.Max(low, high - a.Range.Low)) });
        var part = View(v.Type with { Count = null }, Vouch(none ? v.At : Stepped(v.At, a, v.Type)), length);
        return After(before, After(start, part));
    }

    /// <summary>Resolves the receiver of an index or slice expression (view, array, or constant table).</summary>
    Seen? Source(Syntax s, Syntax all) {
        if (TableView(s) is { } table) {
            return table;
        }
        var from = BindPlace(s, null);
        if (from.Type.IsUnknown) {
            return null;
        }
        if (See(from) is { } seen) {
            return seen;
        }
        Error("T020", s.Span, new($"Cannot slice {Quoted(s.Text, "this value")} of type `{from.Type}`") {
            Note = "Slicing requires a view, array, or table.",
            Help = "Slice a view, array, or table instead.",
        }, Stand(all.Span, "0"));
        return null;
    }

    Seen? TableView(Syntax s) {
        if (s.Kind is not (SyntaxKind.Name or SyntaxKind.Select) || s.Kind == SyntaxKind.Name && locals.ContainsKey(s.Text) || (s.Kind == SyntaxKind.Name ? ResolveTable(s.Text, s.Span) : ImportedTable(s)) is not { } table) {
            return null;
        }
        var element = Tabled(s, table.Name, s.Span);
        current.Effect |= Effect.Sim;
        if (LevelsOf(s) is var (_, sizes)) {
            foreach (var size in sizes.Skip(1).Reverse()) element = new Ty.Array(element, size);
            return new(new Ty.View(element, false), new SymbolAddress(table.Name), Number(sizes[0]), null);
        }
        // In a constant a table of bytes is the text that it holds.
        if (where == Where.Constant && table.Element == PType.Of(Kind.U8)) {
            byte[] bytes = [.. table.Values.Select(b => (byte)b)];
            if (System.Text.Encoding.UTF8.GetString(bytes) is var text && System.Text.Encoding.UTF8.GetBytes(text).AsSpan().SequenceEqual(bytes)) return new(new Ty.View(element, false), Text(text), Number(bytes.Length), null);
        }
        return new(new Ty.View(element, false), new SymbolAddress(table.Name), Number(table.Values.Count), null);
    }

    // ---- Constructing views and buffers

    static readonly Ty Byte = new Ty.Plain(PType.Of(Kind.U8));

    static Expr Scaled(Expr count, int stride) => stride == 1 ? count : count is Literal l ? Number(l.Range.Low * stride)
        : new Operate(Ty.U64, Arith.Mul, Mode.Proved, count, Number(stride)) { Range = count.Range.Through(n => n * stride) };

    /// <summary>Checks the length and size of <c>view_from_pointer([T], p, n)</c>. The caller guarantees address, alignment, contents and lifetime.</summary>
    Expr Claimed(Syntax s) {
        var args = ArgumentsOf(s);
        var type = args[0].Value;
        var writes = type.Kind == SyntaxKind.Unary && type.Nodes.Count > 0;
        if (Made(writes ? type.Nodes[0] : type) is not (var element, null)) {
            return Bad("T001", type.Span, new("`view_from_pointer` requires a view type `[T]` or `&[T]` as its first argument") { Help = "Write `[T]` for a read-only view or `&[T]` for a writable view, such as `view_from_pointer([u8], p, n)`." }, Stand(type.Span, "[u8]"));
        }
        if (element.IsOpen) {
            return Unsized(element, type.Span, s.Span);
        }
        Node(s.Span, "it constructs a view from a raw address");
        var at = Unwrapped(() => Fit(args[1].Value, Ty.Ptr));
        if (at.Type.IsUnknown || AsCount(args[2].Value, Stand(args[2].Value.Span, "0")) is not { } n) {
            return UnknownValue;
        }
        var view = new Ty.View(element, writes);
        return Inside(n, 0, Number(view.Lengths.High), "R011", args[2].Value.Span, () => new(n.Range.Low > view.Lengths.High
            ? $"View length {Said(n)} exceeds the limit of `{view.Lengths.High}` for `{element}`"
            : $"Cannot prove that the view length is at most `{view.Lengths.High}`") {
            Note = $"A view holds at most 4294967295 bytes at a stride of {Many(Range.Exactly(view.Stride), "byte")}.",
            Help = n.Range.Low > view.Lengths.High ? "Use a shorter view or split the data across views." : Guard(args[2].Value.Text, "<=", $"{view.Lengths.High}", n),
        }, Stand(args[2].Value.Span, $"min({args[2].Value.Text}, {view.Lengths.High})"))
            ? View(view, Vouch(at), n.Range.High <= view.Lengths.High ? n : n with { Range = new(n.Range.Low, BigInteger.Max(n.Range.Low, view.Lengths.High), n.Range.NotZero) }) : UnknownValue;
    }

    /// <summary>The struct of std that gives room, and its module (<c>src/std/memory/memory.puck</c>).</summary>
    const string RoomFrom = "Source", RoomIn = "Memory";

    /// <summary>
    /// Checks <c>room([T; n], from)</c> and <c>room([T; n], from, old)</c> (<c>spec/lang.md</c> §11): a writable view of n values of T whose bytes are zero, in
    /// memory that <c>from</c> gives, a <c>&amp;Memory.Source</c>. A source holds the addresses of two functions and what they work on: the first is called as
    /// <c>(of, bytes) -> ptr</c>, the second, for a view <c>old</c> that the same source gave, as <c>(of, at, had, bytes) -> ptr</c>, which lets the room begin with the
    /// elements of <c>old</c>, where it lay or moved. Each returns null where it has no room, else zeroed bytes at a multiple of 16; then the <c>else</c> is taken.
    /// The calls go through the addresses, so a function that leaves a type open can make room and still travel into its callers.
    /// </summary>
    Expr Roomed(Syntax s) {
        var args = ArgumentsOf(s);
        var first = args[0].Value;
        if (first.Kind != SyntaxKind.ArrayType || Made(first) is not (var element, { } written)) {
            return Bad("T016", first.Span, new("`room` takes the type of the elements and how many there are, as `[T; n]`") {
                Help = "Write `[T; n]`, for example `room([u32; count], &arena.source)`.",
            }, Stand(first.Span, "[u8; 64]"));
        }
        if (element.IsBroken) {
            return UnknownValue;
        }
        if (element.Opens.FirstOrDefault(o => !o.Zeroed) is { } any) {
            return Bad("T049", first.Span, new($"Cannot make room for `{element}` here") {
                Note = $"`{any}` stands for every type, and zero is not a value of each one.",
                Help = $"Say `where {any} in {OfZeros}`: then every call gives a type of which all-zero bytes are a value.",
            }, Stand(s.Span, "0"));
        }
        if (element.IsPeopled) {
            return Bad("T048", first.Span, new($"`{element}` holds a population, which only a state has") {
                Note = "A world gives each population the number that the names of its members carry.",
                Help = "Keep the members in a list, or give the function the population of the state.",
            }, Stand(s.Span, "0"));
        }
        if (!element.HasZero) {
            return Bad("A003", first.Span, new($"`room` cannot make a `{element}`") {
                Note = "The room that an allocator gives is all-zero bytes, and zero is no value of this type.",
                Help = "Let zero be a value of it, or make room of a type that has one and write the elements.",
            }, Stand(s.Span, "0"));
        }
        if (failing is null && !Drops(s.Span)) {
            return Bad("T032", s.Span, new($"{Quoted(Text(s.Span), "This room")} may not be given") {
                Note = "An allocator that has no room left gives none.",
                Help = "Bind it with `let` and an `else` that leaves, or with `if let`. Where it is given back, drop it with `let _ =`.",
            }, fallback is { } site ? Stand(Span.At(site.End), $" else {{ {Exit(site.Result)} }}") : Stand(s.Span, "0"));
        }
        var count = Unwrapped(() => Fit(written, Ty.U64));
        var from = Unwrapped(() => Bind(args[1].Value, null));
        if (count.Type.IsUnknown || from.Type.IsUnknown) {
            return UnknownValue;
        }
        if (from.Type is not Ty.Ref { Target: { Name: RoomFrom, Members: [{ Name: "take", Type: var first0 }, { Name: "resize", Type: var second0 }, { Name: "of", Type: var third0 }, ..] } giver }
            || first0 != Ty.Ptr || second0 != Ty.Ptr || third0 != Ty.Ptr || (giver.Home is { Length: > 0 } home ? home : module.Name) != RoomIn) {
            return Bad("T001", args[1].Value.Span, new($"`room` takes its memory from a `&{RoomIn}.{RoomFrom}`, but found `{from.Type}`") {
                Note = "A source holds the functions of what gives the room: an arena has one as its member `source`.",
                Help = from.Type is Ty.Record { Name: RoomFrom } ? $"Pass a reference, as in `&{Text(args[1].Value.Span)}`." : "Pass the source of an arena, as in `room([u32; count], &arena.source)`.",
            }, Stand(s.Span, "0"));
        }
        var again = args.Count == 3;
        Expr? had = null;
        if (failing is null) {
            // Nobody waits for this room, so only that it is not given needs no proof, and not what its arguments read.
            if (again) had = Unwrapped(() => Bind(args[2].Value, null));
            (failing, ahead) = (new Statement[] { dropping!.Value.Missing }, []);
            if (!count.Eager) count = Kept(count);
            if (!from.Eager) from = Kept(from);
        }
        var view = new Ty.View(element, true);
        var most = view.Lengths.High;
        // What a check reads has to be worked out before it, so each part is kept where it stands.
        Read Kept(Expr e) {
            var (store, name) = Keep(e);
            ahead!.Add(store);
            return name;
        }
        Expr n = count.Eager ? count : Kept(count);
        if (n.Range.High > most) {
            Fail(new Comparison(Cmp.Le, n, Number(most)));
            n = n with { Range = new(BigInteger.Min(n.Range.Low, most), most) };
        }
        // The bytes of n elements. Of a type left open only the code that is made for each type knows the size, so the bytes are a step from nothing.
        Expr Bytes(Expr elements) {
            if (!element.IsOpen) {
                return Scaled(elements, view.Stride);
            }
            var bytes = Kept(new Cast(Ty.U64, ConvertOp.Convert, Stepped(Constant(Ty.Ptr, 0), elements, view)));
            Fail(new Comparison(Cmp.Le, bytes, Number(Ty.View.Most)));
            return bytes with { Range = new(0, Ty.View.Most) };
        }
        Expr[] given;
        if (again) {
            had ??= Unwrapped(() => Bind(args[2].Value, null));
            if (had.Type.IsUnknown) {
                return UnknownValue;
            }
            if (had.Type is not Ty.View { Writes: true, Count: null } before || before.Element != element || See(had) is not { } old) {
                return Bad("T001", args[2].Value.Span, new($"The view that grows is a `&[{element}]`, but found `{had.Type}`") {
                    Help = "Pass the view that `room` made of the same type, with the same allocator.",
                }, Stand(s.Span, "0"));
            }
            if (old.First is { } step) ahead!.Add(step);
            var (at, length) = (old.At.Eager ? old.At : Kept(old.At), old.Length.Eager ? old.Length : Kept(old.Length));
            given = [at, Bytes(length), Bytes(n)];
        } else {
            given = [Bytes(n)];
        }
        // The source lies in memory: the address of the function to call, and what it takes first.
        Node(s.Span, "it takes memory from a source");
        var source = from.Eager ? from : Kept(from);
        Expr Member(int nth) => new MemoryRead(Ty.Ptr, new Advance(new Retyped(Ty.Ptr, source), Number(8 * nth)));
        var asked = new ExternalSymbol(again ? "room'resize" : "room'take", Convention.Puck, null, again ? "room'resize" : "room'take", null,
            again ? new[] { Ty.Ptr, Ty.Ptr, Ty.U64, Ty.U64 } : [Ty.Ptr, Ty.U64], Ty.Ptr, false, Effect.Node, default);
        var memory = Kept(new Invoke(new Callee.Pointer(asked), [Member(again ? 1 : 0), Member(2), .. given]));
        flow.Wrote();
        Fail(new Comparison(Cmp.Ne, new Cast(Ty.U64, ConvertOp.Convert, memory), Number(0)));
        return View(view, memory, n);
    }

    /// <summary>The most bytes that one buffer takes in a frame.</summary>
    const int MostRoom = 1 << 20;

    /// <summary>Checks zeroed storage local to the function for <c>stack([T; N])</c> and <c>stack(Struct)</c>. Returns null for untyped byte buffers.</summary>
    /// <param name="held">The struct of the value that is written into the buffer next, for <c>stack(value)</c>.</param>
    Expr? Buffered(Syntax s, Syntax first, Ty.Record? held = null) {
        var asks = held is null ? AsksFor(first) : null;
        var named = held ?? (first.Kind is SyntaxKind.Name or SyntaxKind.Select ? TypeNamed(first) as Ty.Record ?? asks as Ty.Record : first.Kind == SyntaxKind.Invoke ? GivenStruct(first) as Ty.Record : null);
        if (named is null && first.Kind is not (SyntaxKind.ViewType or SyntaxKind.ArrayType)) {
            return null;
        }
        long count = 1;
        Expr? some = null;
        var element = (Ty?)named;
        if (asks is Ty.Array places) {
            (element, count) = (places.Element, places.Count);
        } else if (named is null) {
            if (Made(first) is not (var made, { } written)) {
                return Unlimited(first);
            }
            // A length known only when the code runs takes the room of its proved limit.
            if (where != Where.Constant && Exactly(written) is null && Quiet().Whole(written, "") is null) {
                some = Fit(written, Ty.U64);
                if (some.Type.IsUnknown) return UnknownValue;
                (element, count) = (made, (long)BigInteger.Min(some.Range.High, long.MaxValue / 4096));
            } else if (Whole(written, "a buffer's length") is { } n) {
                (element, count) = (made, n);
            } else {
                return UnknownValue;
            }
        }
        if (element!.IsBroken) {
            return UnknownValue;
        }
        if (element is Ty.Record { Of: [Ty.Open, ..] left } && first.Kind is (SyntaxKind.Name or SyntaxKind.Select)) {
            Ungiven(first.Span, first.Text, left);
            return UnknownValue;
        }
        if (element.IsOpen) return Roomless(element, first.Span, s.Span);
        if (element.IsPeopled) {
            return Bad("T048", first.Span, new($"`{element}` holds a population, which only a state has") {
                Note = "A world gives each population the number that the names of its members carry.",
                Help = "Give the function the one in the state, with `&`. In an `example`, take `stack(State)`.",
            }, Stand(s.Span, "0"));
        }
        if (held is null && Unmet(element) is var (told, wrong, carrier)) {
            return Bad("R021", first.Span, new($"The start values of `{told}` do not satisfy `{wrong.Said}`") {
                Note = carrier is null ? "`stack` starts every member with its default, or with zero." : $"An enum starts with its first value, and `{carrier}` carries zeros then.",
                Help = carrier is null ? $"Give the members of `{told}` defaults that do." : "Put a value first that carries nothing.",
            }, Stand(s.Span, "0"));
        }
        if (held is null && !element.CanStart) {
            return Bad("A003", first.Span, new($"Stack buffer element type `{element}` has nothing to start with") {
                Note = "`stack` starts every member with its default, or with zero.",
                Help = "Give each member that cannot be zero a default.",
            }, Stand(s.Span, "0"));
        }
        // Arrays without addresses or floats can stay in simulation. A struct buffer yields a reference.
        if (named is null) {
            Lying(element, s.Span);
        } else {
            Node(s.Span, "it takes the address of a buffer");
        }
        var stride = new Ty.View(element, true).Stride;
        var bytes = (BigInteger)count * stride;
        if (bytes > MostRoom && some is not null) {
            var length = Text(Made(first)!.Value.Item2!.Value.Span);
            return Bad("R008", first.Span, new($"Stack buffer has no length limit that fits {MostRoom} bytes") {
                Note = $"`{length}` can be {Said(some)}, and an element takes {stride} bytes. The buffer takes the room of its longest length, and only the part in use is cleared.",
                Help = $"Limit the length first, as in `if {length} > 1024 {{ {Exit(Returns)} }}`.",
            }, Stand(s.Span, "0"));
        }
        if (bytes > MostRoom) {
            return Bad("R008", first.Span, new($"Stack buffer size {bytes} bytes exceeds the 1048576-byte limit") {
                Help = "Use a smaller buffer or pass in storage from the caller.",
            }, Stand(s.Span, "0"));
        }
        if (some is not null) {
            // At least one element, so that a buffer of none has an address too.
            var room = (int)BigInteger.Max(bytes, stride);
            return Once(some, n => Started(element, n, new Ty.View(element, true), new Buffer(room, new Operate(Ty.U64, Arith.Mul, Mode.Proved, n, Number((ulong)stride)) { Range = new(n.Range.Low * stride, n.Range.High * stride) })));
        }
        var buffer = new Buffer((int)bytes);
        return held is not null ? new Retyped(new Ty.Ref(held), buffer) : Started(element, Number((ulong)count), named is not null ? new Ty.Ref(named) : new Ty.View(element, true, (uint)count), buffer);
    }

    /// <summary>Tells that a function that leaves <paramref name="element"/> open has no buffer for it: how many bytes one takes is known only of each version.</summary>
    Expr Roomless(Ty element, Span at, Span all) => Bad("T049", at, new($"Cannot make room for `{element}` here") {
        Note = $"`{Letter(element)}` stands for every type, and not each one has a value to start with.",
        Help = "Take the room as a parameter, such as `room: &[T]`, or keep indices.",
    }, Stand(all, "0"));

    Expr Unlimited(Syntax type) => Bad("T016", type.Span, new("Stack buffer array type requires an explicit length") {
        Help = "Write `[T; N]`, for example `[u8; 64]`.",
    }, Stand(type.Span, type.Text.Replace("]", "; 64]", StringComparison.Ordinal)));

    /// <summary>Checks <c>stack(value)</c>: room for a struct or for the elements of a list, with the value in it. Returns null where <paramref name="first"/> is neither, as for a count of bytes.</summary>
    /// <param name="want">What is expected of it. If that is a view, it says the type of the elements.</param>
    Expr? Stacked(Syntax s, Syntax first, Ty? want) {
        if (first.Kind == SyntaxKind.List) {
            if (first.Nodes is []) return Bad("T011", first.Span, new("An empty list does not say of what it is") { Help = "Write the type and how many, for example `[u8; 64]`." }, Stand(first.Span, "[u8; 64]"));
            if (first.Nodes is [var one] && (Plains.ContainsKey(one.Text) || Quiet().TypeNamed(one) is not null)) return Unlimited(first);
            return first.Nodes is [{ Kind: SyntaxKind.For }] ? Shown(first, new Ty.View(Ty.U32, true), true) : ((want as Ty.View)?.Element ?? ElementOf(first)) is { } element ? Shown(first, new Ty.View(element, true, (uint)first.Nodes.Count), true, want is not Ty.View) : UnknownValue;
        }
        // The type that a call names is known before its members are read, also where they are wrong or lie in it.
        var named = first.Kind == SyntaxKind.Invoke ? Quiet().TypeCalled(first.Nodes[0]) as Ty.Record : null;
        if ((named ?? Quietly(first, null).Type as Ty.Record) is not { } type) return null;
        if (Buffered(s, first, type) is not { Type: Ty.Ref } room) return UnknownValue;
        var (store, at) = Keep(room);
        return (module.Raw ? Remembered(type, at, s.Span) : Through(type, at, false)) is MemoryRead place && Remember(place, s, first) is { } write ? new Sequence(new[] { store, write }, at) : UnknownValue;
    }

    /// <summary>The type of the elements of a list that stands alone: that of the first one that says its own, or <c>i32</c> for bare whole numbers. Null after a message.</summary>
    Ty? ElementOf(Syntax list) {
        var says = list.Nodes.FirstOrDefault(n => !Flexible(n), list.Nodes[0]);
        var bare = Numbers(says) == Bare.Whole ? Ty.I32 : null;
        var type = Quietly(says, bare).Type;
        if (type.IsUnknown) Bind(says, bare);
        return type switch { { IsUnknown: true } => null, Ty.Plain p => p.Bare, Ty.View v => v with { Count = null }, _ => type };
    }

    /// <summary>A new buffer as a view or a reference, its elements started with their members' defaults where those are not zero.</summary>
    Expr Started(Ty element, Expr count, Ty type, Expr buffer) {
        Expr As(Expr at) => type is Ty.View view ? View(view, at, count) : new Retyped(type, at);
        if (!element.BeginsApart) return As(buffer);
        var (store, at) = Keep(buffer);
        var i = new Variable("i", Ty.U64, VariableKind.Local, default);
        var most = (long)count.Range.High;
        var nth = new Read(Whole(i)) { Range = new(0, Math.Max(most - 1, 0)) };
        return new Sequence(new[] { store, new Count(i, Constant(Ty.U64, 0), count, most, Beginning(element, null)(Stepped(at, nth, new Ty.View(element, true))).ToArray()) }, As(at));
    }

    // ---- A list given to a parameter

    /// <summary>Binds an argument for a parameter of type <paramref name="type"/>, where a list in brackets shows its elements to a view.</summary>
    Expr Passed(Syntax s, Ty type) => s.Kind == SyntaxKind.List && type is Ty.View view && where is not (Where.Shader or Where.Constant) ? Shown(s, view) : Fit(s, type);

    /// <summary>
    /// A view of the elements that a list says. Numbers known while compiling lie in the module, others in a buffer of this function,
    /// written in the order of the list.
    /// </summary>
    /// <param name="stays">Whether the elements lie in a buffer in any case, which the view may write.</param>
    /// <param name="alone">Whether the first element says the type of the others, so that it has to name its enum.</param>
    Expr Shown(Syntax s, Ty.View view, bool stays = false, bool alone = false) {
        var (element, nodes) = (view.Element, s.Nodes);
        if (element.IsBroken) return UnknownValue;
        if (element.IsOpen) return Roomless(element, s.Span, s.Span);
        if (view.Writes && !stays && nodes.Count > 0) {
            return Bad("T011", s.Span, new($"`{view}` needs room to write in, and a list has none") {
                Help = $"Make the room before the call, as in `let room = stack([{element}; {Math.Max(nodes.Count, 1)}])`, and pass `room`.",
            }, Stand(s.Span, Zero(view)));
        }
        if (nodes is [{ Kind: SyntaxKind.For }]) {
            return Bad("T011", s.Span, new("Only a constant table is made with `for`") { Help = "Declare the list as a constant, and pass its name." }, Stand(s.Span, "[]"));
        }
        if (view.Count is { } asked && asked != nodes.Count) {
            return Bad("R011", s.Span, new($"`{view}` needs {Many(Range.Exactly(asked), "element")}, and this list has {nodes.Count}") { Help = "Write as many as the type says." }, Stand(s.Span, "0"));
        }
        var first = new List<Statement>();
        var writes = new List<Writes?>();
        var values = new List<Expr>();
        foreach (var n in nodes) {
            if (element.InPlace) {
                writes.Add(Started(n, element, first));
            } else {
                var value = alone && element is Ty.Enum && n == nodes[0] ? Bind(n, null) : Passed(n, element);
                values.Add(value);
                writes.Add(value.Type.IsUnknown ? null : at => [new MemoryWrite(element, at, value)]);
            }
        }
        if (writes.Contains(null)) return UnknownValue;
        if (!stays && new Ty.View(element, false).IsRun && values.All(v => v is Literal)) {
            current.Effect |= Effect.Sim;
            return Run(view, new([.. values.Select(v => ((Literal)v).Lanes[0])]));
        }
        if (nodes.Count == 0) return View(view, Constant(Ty.Ptr, 0), Number(0));
        var stride = new Ty.View(element, true).Stride;
        if ((BigInteger)nodes.Count * stride > MostRoom) {
            return Bad("R008", s.Span, new($"This list takes more than {MostRoom} bytes") { Help = "Keep the elements in the state or in room from the caller." }, Stand(s.Span, "[]"));
        }
        Lying(element, s.Span);
        var (store, room) = Keep(new Buffer(nodes.Count * (int)stride));
        return new Sequence([.. first, store, .. writes.SelectMany((w, k) => w!(Past(room, k * (int)stride)))], View(view, room, Number(nodes.Count)));
    }

    /// <summary>A list in a constant, also one made with <c>for</c>.</summary>
    Expr Run(Syntax s, Ty.View view) {
        var wrong = wrongs;
        var values = Listed(s.Nodes, view.Element, MostRoom, "a list");
        return wrong != wrongs ? UnknownValue : Run(view, new([.. values.Select(v => v[0][0])]));
    }

    /// <summary>A view of numbers that lie in the module.</summary>
    Expr Run(Ty.View view, Seq<UInt128> values) => View(view, values.Count == 0 ? Constant(Ty.Ptr, 0) : Listed(view.Element.Held!, values), Number(values.Count));

    /// <summary>How the name of a list's table begins; the digest of its numbers follows.</summary>
    const string ListName = $"{FunctionSymbol.Made}list";

    /// <summary>The address of numbers that lie in the module. Lists of the same numbers lie there once.</summary>
    Expr Listed(PType kind, Seq<UInt128> values) {
        Did(new KeptBody.Deed.Listed(kind, values));
        var name = $"{ListName}{Digest.Of(System.Text.Encoding.UTF8.GetBytes($"{kind} {string.Join(' ', values)}")).ToString()[..16]}";
        if (tables.TryAdd(name, new Table(name, kind, values))) module.Tables.Add(tables[name]);
        return new SymbolAddress(name);
    }

    /// <summary>Notes that values of <paramref name="element"/> lie in a buffer. Simulation holds neither addresses nor floats there.</summary>
    void Lying(Ty element, Span at) {
        if (where != Where.Shader && element.Parts.All(p => !p.IsFloat && p.Kind != Kind.Ptr)) {
            current.Effect |= Effect.Sim;
        } else {
            Node(at, "it takes the address of a buffer");
        }
    }

    // ---- Whole-array copy and compare

    /// <summary>Returns a fixed-length view covering a whole array in memory or fixed-length view, or null otherwise.</summary>
    static Ty.View? Entire(Expr e) => e switch {
        MemoryRead { Type: Ty.Array a, Only: var only } => new(a.Element, !only, (uint)a.Count), { Type: Ty.View { Count: not null } v } => v, _ => null,
    };

    /// <summary>Checks bytewise equality support. Outside enums, rejects padding, floats, vectors and pointers.</summary>
    static bool Bitwise(Ty type) => type switch {
        Ty.Array a => Bitwise(a.Element), Ty.Record r => r.Members.All(m => Bitwise(m.Type)) && r.Members.Sum(m => Bytes(m.Type)) == Bytes(r),
        Ty.Enum => true,  // Unused payload bytes are zeroed.
        _ => type.Held is { IsFloat: false, IsVector: false, Kind: not Kind.Ptr },
    };

    static long Bytes(Ty type) => Measure.Of(type.InMemory(), LayoutRule.State).Size;

    /// <summary>Rejects byte copies of views, which may outlive their buffers.</summary>
    static bool Copies(Ty type) => type switch { Ty.Array a => Copies(a.Element), Ty.Record r => r.Members.All(m => Copies(m.Type)), Ty.Enum or Ty.Population => true, _ => type.Held is not null };

    /// <summary>Returns whether <paramref name="e"/> is copied or compared in place as an array or array-containing struct.</summary>
    static bool Lies(Expr e) => Entire(e) is not null || e is MemoryRead { Type: Ty.Record { InPlace: true } or Ty.Population };

    /// <summary>Checks the right-hand side of a whole-array copy or comparison.</summary>
    Expr Like(Expr b, Ty type, Span at, Edit stand) =>
        // In `migrate` a population moves whole, with its number, so that the names from before go on.
        type is Ty.Population now && b.Type is Ty.Population was && now.Count == was.Count && IsMoved(was.Element, now.Element) ? b :
        type is Ty.Record or Ty.Population && b.Type.Held is not null ? Bad("T001", at, $"Expected `{type}`, but {Quoted(Text(at), "the right operand")} has type `{b.Type}`", stand) : Coerce(b, type, at);

    /// <summary>Byte size threshold above which copies and comparisons emit a loop instead of unrolled operations.</summary>
    const int Unrolled = 128;

    /// <summary>Validates and evaluates both operands of a whole-array copy or comparison once in source order.</summary>
    (List<Statement> First, Expr A, Expr B, long Bytes)? Arrays(Expr a, Func<Ty, Expr> other, Span span, bool compared) {
        var record = a.Type is Ty.Record or Ty.Population ? a.Type : null;
        var type = record ?? (Ty)(Entire(a)! with { Writes = false });
        var held = record ?? ((Ty.View)type).Element;
        if (held.IsOpen) {
            Error("T049", span, new($"Cannot {(compared ? "compare" : "copy")} `{held}` whole here") {
                Note = $"The size of `{Letter(held)}` is not known in this function.",
                Help = $"{(compared ? "Compare" : "Assign")} the elements in a loop.",
            }, Stand(span, compared ? "false" : ""));
            return null;
        }
        if (compared ? !Bitwise(held) : !Copies(held)) {
            Error("T011", span, compared ? new($"Cannot compare `{held}` whole") {
                    Note = "Whole comparisons exclude views, floating-point numbers, pointers, vectors and padding outside enum storage.",
                    Help = "Compare its members or elements individually.",
                }
                : new($"Cannot copy `{held}` whole") {
                    Note = $"`{held}` contains a view.",
                    Help = "Assign its members or elements individually.",
                }, Stand(span, compared ? "false" : ""));
            return null;
        }
        if (record is not null) {
            if (other(record) is not MemoryRead source) {
                return null;
            }
            var ((one, p), (two, q)) = (Keep(new Retyped(Ty.Ptr, ((MemoryRead)a).At)), Keep(new Retyped(Ty.Ptr, source.At)));
            return ([one, two], p, q, Bytes(record));
        }
        var b = other(type);
        if (b.Type.IsUnknown || See(a) is not { } x || See(b) is not { } y) {
            return null;
        }
        var ((first, from), (second, to)) = (Keep(After(x.First, x.At)), Keep(After(y.First, y.At)));
        return ([first, second], from, to, (long)((Ty.View)type).Stride * ((Ty.View)type).Count!.Value);
    }

    /// <summary>Decomposes byte range <c>[at, end)</c> into the largest available chunks up to <paramref name="most"/> bytes.</summary>
    static IEnumerable<(Ty Type, long At)> Words(long at, long end, int most) {
        foreach (var (type, size) in new[] { (Ty.Words, 16), (Ty.U64, 8), (Ty.U32, 4), (new Ty.Plain(PType.Of(Kind.U16)), 2), (Byte, 1) }) {
            for (; size <= most && end - at >= size; at += size) {
                yield return (type, at);
            }
        }
    }

    /// <summary>The fewest words of up to 8 bytes that have each byte of <c>[at, end)</c> and none past <paramref name="end"/>. The last can begin in the one before it.</summary>
    static IEnumerable<(Ty Type, long At)> Covering(long at, long end) {
        for (; end - at >= 8; at += 8) yield return (Ty.U64, at);
        if (at == end) yield break;
        var size = (long)BitOperations.RoundUpToPowerOf2((ulong)(end - at));
        Ty Word() => size switch { 8 => Ty.U64, 4 => Ty.U32, 2 => new Ty.Plain(PType.Of(Kind.U16)), _ => Byte };
        if (size > end) {
            size /= 2;
            yield return (Word(), at);
        }
        yield return (Word(), end - size);
    }

    /// <summary>Whether the two words of each pair, of which there is one at least, are the same.</summary>
    static Expr Even(IEnumerable<(Expr A, Expr B)> words) {
        if (words.ToList() is [var one]) return new Comparison(Cmp.Eq, one.A, one.B);
        Expr Bits((Expr A, Expr B) w) => new Operate(w.A.Type, Arith.Xor, Mode.Proved, w.A, w.B) is var bits && w.A.Type == Ty.U64 ? bits : new Cast(Ty.U64, ConvertOp.Convert, bits);
        return new Comparison(Cmp.Eq, words.Select(Bits).Aggregate((a, b) => new Operate(Ty.U64, Arith.Or, Mode.Proved, a, b)), Number(0));
    }

    Place Counter() {
        var counter = new Variable("at", Ty.U32, VariableKind.Local, current.Syntax.Span);
        flow.Assign(counter);
        return Whole(counter);
    }

    /// <summary>Copies <paramref name="bytes"/> bytes in increasing address order, in chunks up to 16 bytes.</summary>
    IEnumerable<Statement> Moved(Expr to, Expr from, long bytes) {
        var looped = bytes > Unrolled ? bytes & ~15L : 0;
        if (looped > 0) {
            var at = Counter();
            yield return new Count(at.Root, Constant(Ty.U32, 0), Constant(Ty.U32, looped / 16), looped / 16, new[] { new MemoryWrite(Ty.Words, new Advance(to, new Read(at), 16), new MemoryRead(Ty.Words, new Advance(from, new Read(at), 16))) });
        }
        foreach (var w in Words(looped, bytes, 16)) {
            yield return new MemoryWrite(w.Type, Past(to, w.At), new MemoryRead(w.Type, Past(from, w.At)));
        }
    }

    /// <summary>Emits a whole-array or in-place struct copy.</summary>
    Statement? Copied(Expr target, Syntax left, Syntax right) {
        if (Entire(target) is { Writes: false } || target is MemoryRead { Only: true }) {
            Error("N011", left.Span, new($"Cannot assign to read-only target `{left.Text}`") {
                Help = "Use a writable view (`&[...]`) to modify its contents.",
            }, Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (target is not MemoryRead { Type: Ty.Record or Ty.Population } && Entire(target) is null) {
            Error("T011", left.Span, new($"Cannot assign directly to `{left.Text}` of type `{target.Type}`") {
                Help = "Assign its members or elements individually.",
            }, Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        var whole = (target as MemoryRead)?.Type ?? Entire(target)!.Element;
        if (whole.IsPeopled && whole != ownState && whole is not Ty.Population { IsWithin: false } && where != Where.Migrate) {
            Error("T048", new(left.Span.Start, right.Span.End), new($"`{left.Text}` holds a population, which is not copied whole") {
                Note = "The names of its members are of that one alone, so a copy would have members without names.",
                Help = "Begin it anew, add what is to be in it, and copy the other members one by one.",
            }, Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (Arrays(target, type => Like(Bind(right, type), type, right.Span, Stand(new Span(left.Span.Start, right.Span.End), "")), new(left.Span.Start, right.Span.End), false) is not var (code, to, from, bytes)) {
            return null;
        }
        flow.Wrote(target is MemoryRead m ? SpotOf(m.At) : null, target.Type);
        code.AddRange(Moved(to, from, bytes));
        if (((target as MemoryRead)?.Type ?? Entire(target)) is { } copied) {
            adds.Add(copied);  // Another population may come with it, in the middle of a loop over this one.
            removes.Add(copied);
            if (copied is Ty.Population { Home: "" } crowd && ToRows(crowd) is { } rows) {
                // The scripts came with it, and when they are due did not. All members are new here.
                code.AddRange(Enumerable.Range(0, 2 * crowd.Rows).Select(i => new MemoryWrite(Ty.U64, Past(to, rows + (8 * i)), Constant(Ty.U64, i < crowd.Rows ? 0 : ulong.MaxValue))));
            }
        }
        return new Do(new Sequence(code.ToArray(), Constant(Ty.U32, 0))) { Overwrites = (target as MemoryRead)?.Type ?? Entire(target) };
    }

    /// <summary>Emits a whole-array or in-place struct equality comparison in chunks up to 8 bytes.</summary>
    Expr Alike(bool same, Expr a, Expr b, Syntax s) {
        if (Arrays(a, type => Like(b, type, s.Nodes[^1].Span, Stand(s.Span, "false")), s.Span, true) is not var (code, x, y, bytes)) {
            return UnknownValue;
        }
        Expr? one = null;
        var looped = bytes > Unrolled ? bytes & ~7L : 0;
        if (looped > 0) {
            var (counter, times) = (Counter(), looped / 8);
            var (at, end) = (new Read(counter) { Range = new(0, times) }, Constant(Ty.U32, times));
            code.Add(new Store(counter, Constant(Ty.U32, 0)));
            code.Add(new Repeat(new Logic(true, new Comparison(Cmp.Lt, at, end), new Comparison(Cmp.Eq, new MemoryRead(Ty.U64, new Advance(x, at, 8)), new MemoryRead(Ty.U64, new Advance(y, at, 8)))),
                times, new[] { new Store(counter, new Operate(Ty.U32, Arith.Add, Mode.Proved, at, Constant(Ty.U32, 1)) { Range = new(1, times) }) }));
            one = new Comparison(Cmp.Eq, at, end);
        }
        if (looped < bytes) {
            var rest = Even(Covering(looped, bytes).Select(w => ((Expr)new MemoryRead(w.Type, Past(x, w.At)), (Expr)new MemoryRead(w.Type, Past(y, w.At)))));
            one = one is null ? rest : new Logic(true, one, rest);
        }
        return new Sequence(code.ToArray(), same ? one! : new Apply(Ty.Bool, UnaryOp.Not, one!));
    }

    /// <summary>Compares two views by what they show: as many elements, and the same bytes in each.</summary>
    Expr SameViews(bool same, Expr a, Expr b, Syntax s) {
        if (See(a) is not { } x || See(b) is not { } y) return UnknownValue;
        var (one, other) = (x.Type.Element, y.Type.Element);
        if (one.Bare != other.Bare) return Mismatch(x.Type with { Writes = false, Count = null }, y.Type with { Writes = false, Count = null }, s.Nodes[0], s.Nodes[^1]);
        if (one.IsOpen || !Bitwise(one)) {
            return Bad(one.IsOpen ? "T049" : "T011", s.Span, new($"Cannot compare views of `{one}` whole") {
                Note = one.IsOpen ? $"The size of `{one}` is not known in this function." : "Whole comparisons exclude views, floating-point numbers, pointers, vectors and padding outside enum storage.",
                Help = "Compare their lengths and then their elements.",
            }, Stand(s.Span, "false"));
        }
        List<Statement> first = [.. new[] { x.First, y.First }.OfType<Statement>()];
        Expr Named(Expr e) {
            if (e is Literal or SymbolAddress or Read) return e;
            var (store, name) = Keep(e);
            first.Add(store);
            return name with { Range = e.Range };
        }
        var (at, count, to, length) = (Named(x.At), Named(x.Length), Named(y.At), Named(y.Length));
        if ((x.Type.Count ?? y.Type.Count) is not null && count is Literal && length is Literal && count.Range != length.Range) {
            return Bad("R011", s.Span, new($"A view of {Many(count.Range, "element")} never equals one of {length.Range.Low}") { Help = "Compare the part that is meant." }, Stand(s.Span, "false"));
        }
        Expr answer = new Logic(true, new Comparison(Cmp.Eq, count, length), Bytes());
        if (!same) answer = new Apply(Ty.Bool, UnaryOp.Not, answer);
        answer = first.Count == 0 ? answer : new Sequence(first.ToArray(), answer);
        // A lookup asks for what stands on the other side before the loop: it is no more than a name or a text.
        static bool Plain(Seen v) => v.First is null && v.At is Literal or SymbolAddress or Read && v.Length is Literal or Read;
        if (same && Plain(y)) Compared(answer, a, to, length, x.Type);
        if (same && Plain(x)) Compared(answer, b, at, count, x.Type);
        return answer;

        // A few bytes of a known length are compared in place.
        Expr Bytes() {
            if ((x.Type.Count ?? y.Type.Count) is { } many && (long)many * x.Type.Stride <= Unrolled) {
                Expr Whole(Expr at) => View(new Ty.View(one.Bare, false, many), at, Number(many));
                return Alike(true, Whole(at), Whole(to), s);
            }
            // They are as long, so a length that is known is that of both.
            if (count is Literal && length is Literal && count.Range != length.Range) return Constant(Ty.Bool, 0);
            return Same(at, to, Scaled(length is Literal ? length : count, x.Type.Stride), s);
        }
    }

    /// <summary>The module of std whose <c>equal</c> says whether two views hold the same bytes. Every program that has it compiles it first, so <c>==</c> finds it without an import.</summary>
    internal const string ViewsIn = "Views";

    /// <summary>The most bytes of a known number that are compared in place where the other side can be shorter or longer: four words and their loads are no more code than the call.</summary>
    const int InPlace = 32;

    /// <summary>Whether as many bytes at two places are the same: in place if they are few and their number is known, else by <c>Views.equal</c>.</summary>
    Expr Same(Expr a, Expr b, Expr count, Syntax s) {
        if (count is Literal { Range.Low: var known } && known <= InPlace) {
            return known.IsZero ? Constant(Ty.Bool, 1) : Even(Covering(0, (long)known).Select(w => (Word(a, w.Type, w.At), Word(b, w.Type, w.At))));
        }
        Expr[] sides = [View(new Ty.View(Byte, false), a, count), View(new Ty.View(Byte, false), b, count)];
        if (module.Name == ViewsIn && functions.GetValueOrDefault("equal") is { } own) {
            current.Calls.Add((own, s.Span));
            return new Invoke(new Callee.Local(own), sides);
        }
        if (doors.Beyond(ViewsIn)?.Function("equal") is not { } equal || !equal.Parameters.SequenceEqual(sides.Select(v => v.Type)) || equal.Result != Ty.Bool) {
            return Bad("N004", s.Span, new($"A comparison of two views needs the module `{ViewsIn}` of std") {
                Help = "Pass its folder on the command line (for example `puckc check mine src/std`).",
            }, Stand(s.Span, "false"));
        }
        var symbol = new ExternalSymbol($"{ViewsIn}.{equal.Name}", Convention.Puck, ViewsIn, equal.Name, null, equal.Parameters, equal.Result, false, equal.Effect, default);
        Use(symbol);
        current.OutsideCalls.Add((symbol, s.Span));
        return new Invoke(new Callee.Outside(symbol), sides);
    }

    /// <summary>Notes that the function calls what mixes the words of a <c>hash</c>, the two functions of <see cref="Hashing.In"/>, and returns whether they are there.</summary>
    bool Mixes(Syntax s) {
        if (module.Name == Hashing.In) {
            foreach (var name in new[] { Hashing.Start, Hashing.Fold }) {
                if (functions.GetValueOrDefault(name) is { } own) current.Calls.Add((own, s.Span));
            }
            return true;
        }
        var symbols = new List<ExternalSymbol>();
        foreach (var (name, words) in new[] { (Hashing.Start, 1), (Hashing.Fold, 3) }) {
            if (doors.Beyond(Hashing.In)?.Function(name) is not { } made || made.Parameters.Count != words || made.Parameters.Any(p => p != Ty.U64) || made.Result != Ty.U64) {
                Error("N004", s.Span, new($"`hash` needs the module `{Hashing.In}` of std") {
                    Help = "Pass its folder on the command line (for example `puckc check mine src/std`).",
                }, Stand(s.Span, "0"));
                return false;
            }
            symbols.Add(new($"{Hashing.In}.{name}", Convention.Puck, Hashing.In, name, null, made.Parameters, made.Result, false, made.Effect, default));
        }
        foreach (var symbol in symbols) {
            Use(symbol);
            current.OutsideCalls.Add((symbol, s.Span));
        }
        return true;
    }

    /// <summary>The word at <paramref name="past"/> bytes past <paramref name="at"/>, which for a text that the program writes is a number.</summary>
    Expr Word(Expr at, Ty type, long past) => at is SymbolAddress { Symbol: var name } && module.Tables.FirstOrDefault(t => t.Name == name) is { Element.Kind: Kind.U8, Values: var bytes }
        ? Constant(type, Enumerable.Range(0, type.Pir!.Width / 8).Aggregate(BigInteger.Zero, (n, i) => n | (BigInteger)bytes[(int)past + i] << (8 * i))) : new MemoryRead(type, Past(at, past)) { Viewed = true };

    // ---- View coercion and memory checks

    /// <summary>Checks that a byte or integer view contains enough bytes to load or store <paramref name="type"/>.</summary>
    bool Start(Ty type, Seen bytes, Syntax s, Syntax named, Edit fix) {
        if (bytes.Type.Element is not Ty.Plain { Limits: null, Type: { IsInt: true, IsVector: false } }) {
            Error("T001", s.Span, new($"Cannot load or store from view `{bytes.Type}`") {
                Note = "Byte-level `load` and `store` require a view of scalar integers without a declared range.",
                Help = "Index an element directly instead.",
            }, Stand(s.Span, "null"));
            return false;
        }
        if (!type.IsTotal) {
            Error("T031", named.Span, new($"Cannot load or store `{type}` directly as raw bytes") {
                Note = "Through a view, `load` and `store` accept unrestricted integers, flag sets and aggregates of those.",
                Help = "Read or write the integer representation and handle the conversion explicitly.",
            }, Stand(named.Span, "u32"));
            return false;
        }
        var size = Measure.Of(type.InMemory(), LayoutRule.State).Size;
        return Inside(Number((size + bytes.Type.Stride - 1) / bytes.Type.Stride), 0, bytes.Length, "R011", s.Span, () => new(bytes.Length.Range.High * bytes.Type.Stride < size
            ? $"View is too short for a {size}-byte access" : $"Cannot prove that this view has at least {Many(Range.Exactly(size), "byte")}") {
            Note = $"It has {Many(bytes.Length.Range, bytes.Type.Stride == 1 ? "byte" : "element")}{(bytes.Type.Stride == 1 ? "" : $" of {bytes.Type.Stride} bytes each")}.", Help = bytes.Length.Range.High * bytes.Type.Stride < size ? "Use a larger view or a smaller access." : $"Check `length` for at least {Many(Range.Exactly((size + bytes.Type.Stride - 1) / bytes.Type.Stride))} before this access.",
        }, fix);
    }

    /// <summary>Returns a view over a view, array, or constant table for <c>length(...)</c>; returns null otherwise.</summary>
    Seen? Lengths(Syntax s) {
        if (TableView(s) is { } table) {
            return table;
        }
        if (s.Kind is SyntaxKind.Name && Find(s.Text) is null || s.Kind is SyntaxKind.ViewType or SyntaxKind.ArrayType || TypeNamed(s) is not null) {
            return null;
        }
        return Quiet().BindPlace(s, null).Type is Ty.View or Ty.Array or Ty.Maybe { Of: Ty.View } ? See(Bind(s, null)) : null;
    }

    /// <summary>Converts a view, array, or table to expected view type <paramref name="want"/>; returns null if not applicable.</summary>
    Expr? Fitted(Expr e, Ty want, Span span) {
        if (want is Ty.View { One: true, Element: var one, Writes: var writes } && e is MemoryRead place && Same(place.Type, one)) {
            if (writes && place.Only) {
                return Bad("N011", span, new($"Cannot pass `{Text(span)}` as `{want}`, because it is only read here") { Help = $"Give the parameter that it comes from the type `{want}`." }, Stand(span, "0"));
            }
            return OneOf(place, writes, span);
        }
        if (want is Ty.View { One: true, Writes: false, Element: var read } && e.Type is Ty.Ref held && Same(held.Target, read)) {
            return new Retyped(want, e);  // What may be written may be read.
        }
        if (e.Type is Ty.Record rx && want is Ty.Record ry && (rx.Home, rx.Name) == (ry.Home, ry.Name) && rx != ry) {
            return Writable(ry) ? Bad("N011", span, new($"Cannot pass read-only `{rx}` as writable `{ry}`") { Help = "Pass writable storage, or change the parameter to a read-only type." }, Stand(span, Zero(ry))) : new Retyped(ry, e);
        }
        if (want is not Ty.View to || See(e) is not { } v || !(Same(v.Type.Element, to.Element) || !to.Writes && Same(ReadOnly(v.Type.Element), ReadOnly(to.Element)) || !to.Writes && v.Type.Element is Ty.Plain a && to.Element is Ty.Plain b && a.Type == b.Type && a.Domain.Within(b.Domain))) {
            return null;
        }
        if (to.Writes && !v.Type.Writes) {
            return Bad("N011", span, new($"Cannot pass read-only `{v.Type}` as writable `{to}`") {
                Help = "Pass writable storage or change the parameter to read-only if the function only reads it.",
            }, Stand(span, "0"));
        }
        if (to.Count is { } n && !(v.Length.Range.Low == n && v.Length.Range.High == n)) {
            Message Other() => new($"Expected a view of {Many(Range.Exactly(n))}, but the inferred length is {Said(v.Length)}") {
                Help = $"{(v.Length.Range.Low > n ? "Pass a slice of the required length" : v.Length.Range.High < n ? "Pass a longer view" : $"Check that `length` equals `{n}` before passing the view")}."
            };
            if (!Inside(Number(n), 0, v.Length, "R011", span, Other, Stand(span, "0")) || !Inside(v.Length, 0, Number(n), "R011", span, Other, Stand(span, "0"))) {
                return UnknownValue;
            }
        }
        return View(to, After(v.First, Vouch(v.At)), v.Length);
    }
}
