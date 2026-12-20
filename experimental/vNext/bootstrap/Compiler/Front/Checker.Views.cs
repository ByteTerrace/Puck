using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Views (spec/lang.md §11): addresses that carry their length. Every access is proved to lie inside, or the <c>let</c> or assignment it stands in has an
/// <c>else</c>, which then runs where it does not: a check before the statement, after which what it found is known.
/// </summary>
public sealed partial class Checker {
    /// <summary>What the statement being checked runs before itself: the checks of its <c>else</c>, and the values they are of.</summary>
    List<Statement>? ahead;
    /// <summary>What its <c>else</c> does, which leaves. Null where it has none, or stands behind a condition: there an access is proved.</summary>
    Seq<Statement>? failing;

    /// <summary>
    /// Whether something before the <c>else</c> being bound is of a kind that may have no value: a T?, a place in a view, what a written range holds. Where it was
    /// proved it counts too, since another compiler may prove less.
    /// </summary>
    bool asked;

    /// <summary>Whether a value is made of nothing but what always gives one, whatever the numbers are. What is not known to is not.</summary>
    static bool Gives(Expr e) => e switch {
        Literal or Read => true,
        Operate o => Gives(o.A) && Gives(o.B) && (o.Op is Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max
            || o.Op is Arith.Add or Arith.Sub or Arith.Mul && (o.Mode != Mode.Proved || o.Type.Pir is { IsFixed: true } or { IsFloat: true })),
        Apply a => a.Op is UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Not && (a.Op == UnaryOp.Not || a.Type.Pir is { IsInt: false }) && Gives(a.A),
        Comparison c => Gives(c.A) && Gives(c.B), Logic l => Gives(l.A) && Gives(l.B), Choose c => Gives(c.Condition) && Gives(c.A) && Gives(c.B),
        Limit l => Gives(l.X) && Gives(l.Low) && Gives(l.High), Build b => b.Parts.All(Gives), Pick p => Gives(p.From), Invoke i => i.Args.All(Gives),
        Cast c => Gives(c.A) && (c.ResultMode != Mode.Proved || c.Op == ConvertOp.Convert && c.Type.Pir?.Kind is Kind.Fixed64 or Kind.Float32),
        _ => false,
    };

    static bool Gives(Statement s) => s switch {
        Declare { } => true,
        Store kept => Gives(kept.Value),
        Branch b => Gives(b.Condition) && b.Then.All(Gives) && b.Else.All(Gives),
        _ => false,
    };

    /// <summary>What was proved of the access being made, for the address it makes to carry.</summary>
    readonly List<(Expr A, BigInteger Plus, Expr B)> proved = [];

    /// <summary>A view as its two numbers. What gives both is kept in <see cref="First"/>, which runs before either.</summary>
    readonly record struct Seen(Ty.View Type, Expr At, Expr Length, Statement? First);

    static bool IsType(SyntaxKind k) => k is SyntaxKind.RangedType or SyntaxKind.NamedType or SyntaxKind.ArrayType or SyntaxKind.ViewType or SyntaxKind.ReferenceType or SyntaxKind.MaybeType;

    // ---- types

    /// <summary><c>[T]</c>, <c>&amp;[T]</c> and, where it may be a place, <c>[T; N]</c>; null where the syntax is none of them.</summary>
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
                Error("R008", length.Span, $"a view of {element} holds at most {view.Lengths.High} elements of {view.Stride} bytes", Stand(length.Span, $"{view.Lengths.High}"));
                return Ty.Unknown;
            }
            view = view with { Count = (uint)n };
        }
        return place || !view.IsPlace ? view : OutOfPlace(view, s.Span);
    }

    Ty OutOfPlace(Ty type, Span span) {
        Error("T026", span, type is Ty.View { Count: not null } ? $"{type} says its length in its type, so a parameter holds it and nothing else; memory holds a view with its length, {((Ty.View)type) with { Count = null }}"
            : $"{type} names one place for good, so it stands in a parameter or a let and nowhere else", Replace(span, type is Ty.View v && !v.Element.HoldsView ? $"{v with { Count = null }}" : "ptr"));
        return Ty.Unknown;
    }

    /// <summary>The type that a <c>[T]</c> or a <c>[T; n]</c> names where a value stands, such as <c>stack([u8; 64])</c>: its element, and its count as written.</summary>
    (Ty Element, Syntax? Count)? Made(Syntax s) {
        if (s.Kind is not (SyntaxKind.ViewType or SyntaxKind.ArrayType) || s.Nodes.Count == 0) {
            return null;
        }
        var element = Stored(s.Nodes[0]);
        if (element.HoldsStream) {
            Error("LAY14", s.Span, "a stream needs its own state field", Stand(s.Span, "[u32; 1]"));
            return null;
        }
        return element.IsBroken ? null : (element, s.Kind == SyntaxKind.ArrayType && s.Nodes.Count > 1 ? s.Nodes[1] : null);
    }

    // ---- a view as its parts

    static Expr Number(BigInteger n) => Constant(Ty.U64, n);

    /// <summary>What an expression is as a view: a view, or an array in memory, which is one of itself. Null where it is neither.</summary>
    Seen? See(Expr e) {
        if (e is MemoryRead { Type: Ty.Array array } place) {
            var at = place.At.Type == Ty.Ptr ? place.At : new Retyped(Ty.Ptr, place.At);
            e = View(new Ty.View(array.Element, !place.Only, (uint)array.Count), at, Number(array.Count));
        }
        if (e.Type is not Ty.View type) {
            return null;
        }
        // A projection may discard either part. Only split them if neither needs to run first.
        if (e is Build { Eager: true, Parts: var parts }) {
            return new(type, parts[0], parts.Count > 1 ? parts[1] : Number(type.Count!.Value), null);
        }
        Statement? first = null;
        if (e is not Read) {
            (first, e) = Keep(e);
        }
        return new(type, Part(e, Ty.Ptr, 0, 1, -1), type.Count is { } n ? Number(n) : Part(e, Ty.U64, 1, 1, -1), first);
    }

    /// <summary>A value under a name of its own, so that it is made once, read often and known by name.</summary>
    (Statement Store, Read Name) Keep(Expr e) {
        var v = new Variable("kept", e.Type, VariableKind.Local, current.Syntax.Span);
        flow.Assign(v);
        return (Written(Whole(v), e), (Read)ReadPlace(Whole(v)));
    }

    /// <summary>What takes a value more than once: one that may not be evaluated twice alike is kept first.</summary>
    Expr Once(Expr e, Func<Expr, Expr> use) {
        if (e.Eager || e.Type.IsUnknown) {
            return use(e);
        }
        var (store, name) = Keep(e);
        return After(store, use(name));
    }

    static Expr After(Statement? first, Expr e) => first is null ? e : new Sequence(new[] { first }, e) { Range = e.Range };

    static Expr View(Ty.View type, Expr at, Expr length) => new Build(type, type.Count is null ? new[] { at, length } : [at]);

    /// <summary>A value where an <c>else</c> stands after it: what reads, calls or may have no answer happens now, in the order it is written.</summary>
    Expr Settled(Expr e, Span span) {
        if (e is Sampled { Place: not null }) {
            return e;  // a match or a let goes on from its place
        }
        if (e.Type is Ty.Maybe maybe) {
            asked = true;
            if (failing is null && current.Result.IsBroken) {
                return UnknownValue;  // a return may give it, where the function gives what may be none
            }
            if (failing is null) {
                var fix = fallback is { } site ? Stand(Span.At(site.End), $" else {{ {Exit(site.Result)} }}") : Stand(span, Zero(maybe.Of));
                return Bad("T032", span, "this may be none; put it in a let or assignment with an else that leaves", fix);
            }
            var (store, name) = Keep(e);
            ahead!.Add(store);
            var (there, answer) = Answer(name, maybe);
            Fail(there);
            if (ending.TryGetValue(e, out var end)) {
                answer = EndsAt(answer, end.More, end.End);
            }
            return answer;
        }
        if (ahead is null || e.Exact is not null || e.Eager || e.Type.IsUnknown || e.Type == Ty.None || e.Type.InPlace || failing is null && Still(e)) {
            return e;
        }
        var (kept, read) = Keep(e);
        ahead!.Add(kept);
        return read;
    }

    /// <summary>Whether it makes no difference when a value is made: it only reckons with names, and calls, draws and reads nothing.</summary>
    static bool Still(Expr e) => (e.Eager || e is Operate or Apply or Comparison or Logic or Choose or Limit or Cast or TableRead) && Escapes.Children(e).All(Still);

    /// <summary>
    /// Puts what the two arms of a choice do ahead of what comes after it, each behind the condition and under names that the arm then reads.
    /// Left in the arm, it would run after a call that stands behind the choice. Returns the condition, which both the branch and the choice ask.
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

    /// <summary>Declares the names that get their values behind a branch, so that they are known after it. Returns what remains to be done there.</summary>
    static List<Statement> Within(List<Statement> before, List<Statement> behind) {
        before.AddRange(behind.Select(s => s is Store kept ? new Declare(kept.Place.Root) : s).OfType<Declare>());
        return [.. behind.Where(s => s is not Declare { })];
    }

    /// <summary>Of a result that may be none: whether it is there, and what it is then.</summary>
    (Expr There, Expr Value) Answer(Read name, Ty.Maybe maybe) {
        if (maybe.Of is not Ty.View of) {
            return (Part(name, Ty.Bool, maybe.Of.Leaves.Count(), 1, -1), Part(name, maybe.Of, 0, maybe.Of.Leaves.Count(), -1));
        }
        var length = new Read(new Place(name.Place.Root, 1, 1, -1, Ty.U64));
        flow.Know(length.Place, of.Lengths);
        return (new Comparison(Cmp.Ne, length, Number(ulong.MaxValue)), Part(name, maybe.Of, 0, maybe.Of.Leaves.Count(), -1));
    }

    /// <summary>Goes to the <c>else</c> where this does not hold, and knows from then on that it does.</summary>
    void Fail(Expr condition) {
        Narrow(condition, true);
        var steps = ahead!;
        // A simple exit can be repeated at each check. Give an else that does work one
        // branch of its own, evaluating intervening values only after earlier checks pass.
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

    /// <summary>Binds what may not run: behind a condition, or once a turn. What it needs before itself goes with it, and an access in it is proved.</summary>
    /// <param name="turn">Where what it does goes, for <see cref="InTurn"/>; null where it stays in its place.</param>
    T Behind<T>(Func<T> bind, List<Statement>? turn = null) {
        var saved = (ahead, failing, fallback);
        (ahead, failing, fallback) = (turn, null, null);
        behind++;
        var made = bind();
        behind--;
        (ahead, failing, fallback) = saved;
        return made;
    }

    /// <summary>How many conditions an expression stands behind: what it does may not happen.</summary>
    int behind;

    // ---- what is known

    /// <summary>The name for a number, or for one of a vector's, that facts are of; null where it has none.</summary>
    static Term? TermOf(Expr e, int lane = -1) => e switch {
        Read { Place: { Count: 1, Root: { Kind: not VariableKind.Old } root } p } when e.Type.Pir is { IsVector: var several } && several == lane >= 0 => new(root, p.Leaf, several ? lane : p.Lane),
        MemoryRead { Holds: { } held } => new(held, 0),
        _ => null,
    };

    /// <summary>Where a difference lies by what was asked of its two sides together: for a vector, that of any of its numbers.</summary>
    Range Apart(Expr a, Expr b) {
        if (Linear(a) is var (x, p) && Linear(b) is var (y, q)) {
            return flow.Apart(x, y) is { } known ? known.IsEmpty ? known : new(known.Low + p - q, known.High + p - q) : Range.Any;
        }
        if (a.Type != b.Type || a.Type.Pir is not { } t) {
            return Range.Any;
        }
        var all = Range.Nothing;
        for (var i = 0; i < t.Lanes; i++) {
            if (TermOf(a, t.IsVector ? i : -1) is not { } one || TermOf(b, t.IsVector ? i : -1) is not { } two || flow.Apart(one, two) is not { } here) {
                return Range.Any;
            }
            all = all.Join(here);
        }
        return all;
    }

    /// <summary>A whole number as a name and a constant, where what it was made of is proved: what wraps or saturates is no fact (spec/lang.md §11).</summary>
    static (Term Name, BigInteger Plus)? Linear(Expr e) => e.Type is not Ty.Plain { IsWhole: true } ? null : e switch {
        Literal l => (default, l.Range.Low),
        Read or MemoryRead => TermOf(e) is { } name ? (name, 0) : null,
        Sequence q => Linear(q.Then),
        Cast { Op: ConvertOp.Convert or ConvertOp.Wrap } c when c.A.Range.Within(Range.Of(c.Type.Pir!)) => Linear(c.A),
        Operate { Mode: Mode.Proved, Op: Arith.Mul, A: Read { Place: { Lane: < 0, Leaf: 0, Count: 1, Root: { Kind: not VariableKind.Old } root } }, B: Literal by } when by.Range.Low > 1 && by.Range.Low <= int.MaxValue => (new Term(root, -(int)by.Range.Low), 0),
        Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub, B: Literal by } o when Linear(o.A) is var (x, p) => (x, o.Op == Arith.Add ? p + by.Range.Low : p - by.Range.Low),
        Operate { Mode: Mode.Proved, Op: Arith.Add, A: Literal by } o when Linear(o.B) is var (x, p) => (x, p + by.Range.Low),
        _ => null,
    };

    /// <summary>
    /// What a number is at most, and by how much it is less at least: itself, each side of a least of two, and what a quotient, a remainder, a mask
    /// or a difference is made of, where no side that matters lies below zero.
    /// </summary>
    static IEnumerable<(Expr At, BigInteger Less)> Over(Expr e) {
        IEnumerable<(Expr, BigInteger)> Less(Expr of, BigInteger by) => Over(of).Select(o => (o.At, o.Less + by));
        if (e is Sequence q) {
            return Over(q.Then);
        }
        IEnumerable<(Expr, BigInteger)> all = [(e, 0)];
        if (e is Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: Ty.Plain { IsWhole: true } } c && c.A.Range.Within(Range.Of(c.Type.Pir!))) {
            return Over(c.A);
        }
        if (e is not Operate { Type: Ty.Plain { IsWhole: true } } o) {
            return all;
        }
        var (a, b) = (o.A.Range, o.B.Range);
        return o.Op switch {
            Arith.Min => [.. all, .. Over(o.A), .. Over(o.B)],
            Arith.Div when a.Low >= 0 && b.Low >= 1 => [.. all, .. Over(o.A)],
            Arith.Shr when a.Low >= 0 => [.. all, .. Over(o.A), .. Scaled(o)],
            Arith.Rem when b.Low >= 1 => [.. all, .. Less(o.B, 1), .. a.Low >= 0 ? Over(o.A) : []],
            Arith.And => [.. all, .. a.Low >= 0 ? Over(o.A) : [], .. b.Low >= 0 ? Over(o.B) : []],
            Arith.Sub when o.Mode == Mode.Proved && b.Low >= 0 => [.. all, .. Less(o.A, b.Low)],
            Arith.Add when o.Mode == Mode.Proved => [.. all, .. b.High <= 0 || o.B is Literal ? Less(o.A, -b.High) : [], .. a.High <= 0 || o.A is Literal ? Less(o.B, -a.High) : []],
            _ => all,
        };
    }

    /// <summary>The high part of a product: where x is below 2^n, (x * y) >> n is less than y, or both are zero.</summary>
    static IEnumerable<(Expr, BigInteger)> Scaled(Operate shift) {
        if (shift is not { A: Operate { Op: Arith.Mul, Mode: Mode.Proved } of, B: Literal by } || of.A.Range.Low < 0 || of.B.Range.Low < 0) {
            return [];
        }
        var whole = BigInteger.One << (int)by.Range.Low;
        IEnumerable<(Expr, BigInteger)> Part(Expr x, Expr y) => x.Range.High < whole ? Over(y).Select(o => (o.At, o.Less + (y.Range.Low >= 1 ? 1 : 0))) : [];
        return [.. Part(of.A, of.B), .. Part(of.B, of.A)];
    }

    /// <summary>What a number is at least, and by how much it is more at least: itself, and each side of a sum, by the least that the other side adds.</summary>
    static IEnumerable<(Expr At, BigInteger More)> Under(Expr e) => e switch {
        Sequence q => Under(q.Then),
        Operate { Type: Ty.Plain { IsWhole: true }, Mode: Mode.Proved, Op: Arith.Add } o => [(e, 0), (o.A, o.B.Range.Low), (o.B, o.A.Range.Low)],
        _ => [(e, 0)],
    };

    /// <summary>Whether <c>a + k &lt;= b</c> is proved, by the two ranges alone or by what is known of their names. What has no name is at most the end of its range.</summary>
    bool Proves(Expr a, BigInteger k, Expr b) {
        if (a.Range.IsEmpty || b.Range.IsEmpty || a.Range.High + k <= b.Range.Low) {
            return true;
        }
        // The greatest of two is at most what both are.
        if (a is Operate { Op: Arith.Max } m) {
            return Proves(m.A, k, b) && Proves(m.B, k, b);
        }
        return Under(b).Any(u => (Linear(u.At) ?? (default, u.At.Range.Low)) is var (y, q)
            && Over(a).Any(o => (Linear(o.At) ?? (default, o.At.Range.High)) is var (x, p) && flow.Proves(x, k + p - q - o.Less - u.More, y)));
    }

    /// <summary>Learns <c>a + k &lt;= b</c> from code that was gone past where it holds.</summary>
    void Learn(Expr a, BigInteger k, Expr b) {
        foreach (var u in Under(a)) {
            foreach (var o in Over(b)) {
                if (Linear(u.At) is var (x, p) && Linear(o.At) is var (y, q)) {
                    flow.Learn(x, k + p - q + o.Less + u.More, y);
                }
            }
        }
    }

    /// <summary>What a comparison that holds says of the two sides together.</summary>
    void Compare(Cmp op, Expr a, Expr b) {
        if (op is Cmp.Lt or Cmp.Le or Cmp.Eq) {
            Learn(a, op == Cmp.Lt ? 1 : 0, b);
        }
        if (op is Cmp.Gt or Cmp.Ge or Cmp.Eq) {
            Learn(b, op == Cmp.Gt ? 1 : 0, a);
        }
    }

    // ---- inside

    /// <summary>An index, a count or an end as a u64 that is proved not to be less than nothing, under a name where an <c>else</c> will ask about it.</summary>
    Expr? AsCount(Syntax s, Edit fix) => AsCount(s, fix, out _);

    /// <summary>The same, and where it was a sum, the sum that a name may stand for now.</summary>
    Expr? AsCount(Syntax s, Edit fix, out Operate? sum) {
        var e = Unwrapped(() => Bind(s, Ty.U64));
        // Behind an else it has its name already.
        var value = e is Read { Place.Root: var root } && ahead is [.., Store { Place.Root: var last, Value: var given }] && last == root ? given : e;
        while (value is Cast c && c.A.Range.Within(Range.Of(c.Type.Pir!))) {
            value = c.A;
        }
        sum = value is Operate { Mode: Mode.Proved, Op: Arith.Add } o ? o : null;
        if (e.Type.IsUnknown) {
            return null;
        }
        if (e.Type.Scalar is not { IsInt: true } t) {
            Error("T001", s.Span, $"a view is reached by a whole number, and this is {e.Type}", e.Type is Ty.Enum n ? Convert(s.Span, n, n.Number, s.Text) : Stand(s.Span, "0"));
            return null;
        }
        if (failing is not null && e is not (Literal or Read) && Linear(e) is null) {
            var (store, name) = Keep(e);
            ahead!.Add(store);
            e = name;
        }
        if (t.IsSigned && e.Range.Low < 0 && !Inside(Constant(e.Type, 0), 0, e, "R011", s.Span, () => e.Range.High < 0 ? new($"{Said(e)} is negative, and an index counts from 0") { Note = e.Range.Low == e.Range.High ? null : "Every value that it can have is negative." }
            : new($"Cannot prove that {Quoted(s.Text, "this number")} is not negative") { Note = $"It can be {Said(e)}, and an index counts from 0.", Help = Guard(s.Text, ">=", "0", e) }, fix)) {
            return null;
        }
        var most = (BigInteger)ulong.MaxValue;
        if (e.Range.High > most && !Inside(e, 0, Constant(e.Type, most), "R011", s.Span, () => new($"Cannot prove that {Quoted(s.Text, "this number")} fits `u64`") { Note = $"It can be {Said(e)}, and no view has so many elements.", Help = Guard(s.Text, "<=", $"{most}", e) }, fix)) {
            return null;
        }
        return Counted(e);
    }

    /// <summary>A whole number that is proved to lie in a u64, as one.</summary>
    static Expr Counted(Expr e) => e is Literal ? Number(BigInteger.Max(0, e.Range.Low)) : In(e with { Range = e.Range.Through(n => BigInteger.Clamp(n, 0, ulong.MaxValue)) }, Ty.U64);

    /// <summary>Asks that <c>a + k &lt;= b</c>, of a k that is 0 or 1: proved, or checked by the <c>else</c> that stands after it, or refused.</summary>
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

    /// <summary>What stands in for a statement that stores, while the place it stores in is bound: without the place there is nothing to do.</summary>
    Edit? unstored;

    T Storing<T>(Span statement, Func<T> bind) {
        unstored = Stand(statement, "");
        var made = bind();
        unstored = null;
        return made;
    }

    /// <summary>The address an access makes, with what was proved for it. A number that a call gives is not asked twice.</summary>
    Expr Vouch(Expr at) {
        var facts = proved.Where(f => Again(f.A) && Again(f.B) && !(f.A is Literal && f.B is Literal)).ToArray();
        proved.Clear();
        return facts.Length == 0 ? at : new Vouched(at, facts);
    }

    /// <summary>Whether a number may be worked out a second time: it is made of names and of memory, and of no call.</summary>
    static bool Again(Expr e) => e switch {
        Literal or Read => true, Operate o => Again(o.A) && Again(o.B), Cast c => Again(c.A), Pick p => Again(p.From), MemoryRead m => Again(m.At), Advance a => Again(a.From) && Again(a.By), Retyped r => Again(r.A),
        Vouched v => Again(v.At), _ => false,
    };

    /// <summary>Returns the values that a number may have, as a message shows them.</summary>
    static string Said(Expr e) => Bounds.Show(e.Type.Pir!.Kind, e.Range.Low, e.Range.High);

    /// <summary>Returns a number of elements, or of bytes, as a message shows it.</summary>
    static string Many(Range of, string one = "element") => of.Low == of.High ? $"{of.Low} {one}{(of.Low.IsOne ? "" : "s")}"
        : of.High >= uint.MaxValue ? of.Low.IsZero ? $"an unknown number of {one}s" : $"at least {Many(Range.Exactly(of.Low), one)}" : $"from {of.Low} to {of.High} {one}s";

    /// <summary>Returns a piece of source as a message quotes it, or other words if it is too long to read in a sentence.</summary>
    static string Quoted(string text, string otherwise) => text.Length <= 40 && !text.Contains('\n') ? $"`{text}`" : otherwise;

    /// <summary>Says that an index or an end may lie outside a view.</summary>
    Message Outside(string what, Expr at, string text, int more, Expr length, string view) {
        var has = $"`{view}` has {Many(length.Range)}";
        if (!at.Range.IsEmpty && at.Range.Low + more > length.Range.High) {
            return new($"{what} {Said(at)} is outside `{view}`") { Note = $"{has}{(more == 1 && length.Range.High > 0 ? ", counted from 0" : "")}." };
        }
        return new($"Cannot prove that {what.ToLowerInvariant()} {Quoted(text, "here")} is inside `{view}`") {
            Note = at.Range.Low == at.Range.High ? $"{has}." : $"It can be {Said(at)}, and {has}.", Help = Guard(text, more == 1 ? "<" : "<=", $"length({view})", at),
        };
    }

    /// <summary>
    /// Returns the help for a comparison that has to hold. What was asked of a place in memory, or of a product, is not known when it is read again,
    /// so the author has to give it a name first.
    /// </summary>
    static string Guard(string a, string op, string b, params Expr[] of) {
        static bool InMemory(Expr e) => e is MemoryRead { Holds: null } || e is Cast c && InMemory(c.A);
        var bind = of.Any(InMemory) ? "Bind the value to a name with `let`, since memory may change between two reads. Then check"
            : of.Any(e => Linear(e) is null) ? "Bind the value to a name with `let`, then check" : "Check";
        var test = a.Length + b.Length <= 60 && !$"{a}{b}".Contains('\n') ? $" `{a} {op} {b}`" : " it";
        return $"{bind}{test} with `if` before this line, or add `else` to the `let` or the assignment.";
    }

    /// <summary><c>v[i]</c>, by an index proved inside or checked.</summary>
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
        return Through(v.Type.Element, After(v.First, Vouch(new Advance(v.At, i, v.Type.Stride))), !v.Type.Writes);
    }

    /// <summary>The same type without permission to write through any view it holds.</summary>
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

    /// <summary>What lies at a place reached by a view: reading it is no node's work, for the view answers for the memory.</summary>
    Expr Through(Ty type, Expr at, bool only) {
        if (where == Where.Shader) {
            Error("E003", current.Syntax.Span, "a shader has no views; shown gives it state by its place", Stand(current.Syntax.Span, ""));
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

    /// <summary>Which place an address is; null where it is made of more than names and numbers, or where other threads may write too.</summary>
    Spot? SpotOf(Expr at) => module.Raw ? null : at switch {
        Read { Place: { Lane: < 0, Count: 1 } p } => new(p.Root, p.Leaf, 0, Seq<(Term, int)>.Empty),
        StateAddress s => new(s.Field, 0, 0, Seq<(Term, int)>.Empty),
        Vouched v => SpotOf(v.At),
        Retyped r => SpotOf(r.A),
        Advance a when SpotOf(a.From) is { } whole && Linear(a.By) is var (name, plus) => whole with {
            Past = whole.Past + plus * a.Stride, By = name.Root is null ? whole.By : whole.By.Append((name, a.Stride)).ToArray(),
        },
        _ => null,
    };

    /// <summary><c>v[a..b]</c> and <c>v[a..]</c>.</summary>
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
            ? new("Cannot prove that this slice ends at or after its start") { Note = $"The start can be {Said(a)}, and the end can be {Said(b)}.", Help = Guard(s.Nodes[1].Text, "<=", s.Nodes[2].Text, a, b) }
            : Outside("Start", a, s.Nodes[1].Text, 0, v.Length, s.Nodes[0].Text), empty)) {
            return UnknownValue;
        }
        // The start gives both the address and the length. Read it once, after the source and before the end.
        Statement? start = null;
        var begin = a;
        if (!a.Eager) {
            (start, a) = Keep(a);
        }
        // Where it would end before it begins, an else has left, and no run comes to what is below 0.
        var (low, high) = Linear(begin) is var (x, p) && Linear(b) is var (y, q) && x == y ? (BigInteger.Max(0, q - p), q - p + a.Range.Low)  // both ends count from one name
            : (BigInteger.Max(0, b.Range.Low - a.Range.High), BigInteger.Min(b.Range.High, v.Length.Range.High));
        var none = a is Literal { Range.High.IsZero: true };
        // From a name to it and a count there are so many, under the count's own name.
        Expr? Beside(Expr side, Expr count) => Proves(side, 0, begin) && Proves(begin, 0, side) && count.Range.Low >= 0 && Linear(count) is not null ? Counted(count) : null;
        var many = sum is null ? null : Beside(sum.A, sum.B) ?? Beside(sum.B, sum.A);
        if (many is not null) {
            Learn(b, 0, v.Length);
        }
        var length = many ?? (none ? (b.Range.High <= high ? b : b with { Range = new(b.Range.Low, BigInteger.Max(b.Range.Low, high), b.Range.NotZero) })
            : a is Literal from && b is Literal to ? Number(BigInteger.Max(0, to.Range.Low - from.Range.Low))
            : new Operate(Ty.U64, Arith.Sub, Mode.Proved, b, a) { Range = new(low, BigInteger.Max(low, high - a.Range.Low)) });
        var part = View(v.Type with { Count = null }, Vouch(none ? v.At : new Advance(v.At, a, v.Type.Stride)), length);
        return After(before, After(start, part));
    }

    /// <summary>What <c>[...]</c> stands after: a view, an array in memory, or a table, which is a view that only reads.</summary>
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
        Error("T020", s.Span, $"only a view, an array or a table has parts, and this is {from.Type}", Stand(all.Span, "0"));
        return null;
    }

    Seen? TableView(Syntax s) {
        if (s.Kind is not (SyntaxKind.Name or SyntaxKind.Select) || s.Kind == SyntaxKind.Name && locals.ContainsKey(s.Text) || (s.Kind == SyntaxKind.Name ? ResolveTable(s.Text, s.Span) : ImportedTable(s)) is not { } table) {
            return null;
        }
        var element = Tabled(s, table.Name, s.Span);
        current.Effect |= Effect.Sim;
        return new(new Ty.View(element, false), new SymbolAddress(table.Name), Number(table.Values.Count), null);
    }

    // ---- making one

    static readonly Ty Byte = new Ty.Plain(PType.Of(Kind.U8));

    static Expr Scaled(Expr count, int stride) => stride == 1 ? count : count is Literal l ? Number(l.Range.Low * stride)
        : new Operate(Ty.U64, Arith.Mul, Mode.Proved, count, Number(stride)) { Range = count.Range.Through(n => n * stride) };

    /// <summary><c>claim([T], p, n)</c>: the author's word for what lies at an address, which no one checks but its size.</summary>
    Expr Claimed(Syntax s) {
        var args = ArgumentsOf(s);
        var type = args[0].Value;
        var writes = type.Kind == SyntaxKind.Unary && type.Nodes.Count > 0;
        if (Made(writes ? type.Nodes[0] : type) is not (var element, null)) {
            return Bad("T001", type.Span, "claim names what lies at an address as a view, [T] or &[T], and then says how many", Replace(type.Span, "[u8]"));
        }
        Node(s.Span, "it says what lies at an address");
        var at = Unwrapped(() => Coerce(Bind(args[1].Value, Ty.Ptr), Ty.Ptr, args[1].Value.Span));
        if (at.Type.IsUnknown || AsCount(args[2].Value, Stand(args[2].Value.Span, "0")) is not { } n) {
            return UnknownValue;
        }
        var view = new Ty.View(element, writes);
        return Inside(n, 0, Number(view.Lengths.High), "R011", args[2].Value.Span, () => new($"Cannot prove that this length is at most {view.Lengths.High}") { Note = $"It can be {Said(n)}, and a view holds at most 2^32 - 1 bytes. Each element has {Many(Range.Exactly(view.Stride), "byte")}.", Help = Guard(args[2].Value.Text, "<=", $"{view.Lengths.High}", n) }, Stand(args[2].Value.Span, $"min({args[2].Value.Text}, {view.Lengths.High})"))
            ? View(view, Vouch(at), n.Range.High <= view.Lengths.High ? n : n with { Range = new(n.Range.Low, BigInteger.Max(n.Range.Low, view.Lengths.High), n.Range.NotZero) }) : UnknownValue;
    }

    /// <summary><c>stack([T; N])</c> and <c>stack(Cursor)</c>: zeroed memory of the function's own, as what it is for. Null for <c>stack(64)</c>.</summary>
    Expr? Buffered(Syntax s, Syntax first) {
        var named = first.Kind is SyntaxKind.Name or SyntaxKind.Select ? TypeNamed(first) as Ty.Record : null;
        if (named is null && first.Kind is not (SyntaxKind.ViewType or SyntaxKind.ArrayType)) {
            return null;
        }
        long count = 1;
        var element = (Ty?)named;
        if (named is null) {
            if (Made(first) is not (var made, { } written)) {
                return Bad("T016", first.Span, "a buffer says how many it holds, [T; 64]", Stand(first.Span, first.Text.Replace("]", "; 64]", StringComparison.Ordinal)));
            }
            if (Whole(written, "a buffer's length") is not { } n) {
                return UnknownValue;
            }
            (element, count) = (made, n);
        }
        if (element!.HoldsStream) {
            return Bad("LAY14", first.Span, $"only state can seed the stream in {element}; declare a state field of that type", Stand(s.Span, "0"));
        }
        if (element.IsBroken) {
            return UnknownValue;
        }
        if (!element.CanStart || element.BeginsApart) {
            return Bad("A003", first.Span, $"a buffer is zeros, and {element} begins otherwise; keep it in state, or as a value", Stand(s.Span, "0"));
        }
        // As in state, check every member, even inside nested arrays.
        if (named is null && where != Where.Shader && element.Parts.All(p => !p.IsFloat && p.Kind != Kind.Ptr)) {
            current.Effect |= Effect.Sim;
        } else {
            Node(s.Span, "it takes the address of a buffer");
        }
        var bytes = count * new Ty.View(element, true).Stride;
        if (bytes > 1 << 20) {
            return Bad("R008", first.Span, $"a buffer of {bytes} bytes is over 1048576, the most one function's frame holds; reserve it from a pool", Stand(s.Span, "0"));
        }
        var buffer = new Buffer((int)bytes);
        return named is not null ? new Retyped(new Ty.Ref(named), buffer) : new Build(new Ty.View(element, true, (uint)count), new Expr[] { buffer });
    }

    // ---- an array whole

    /// <summary>What lies in memory as an array of a known length, as a view of it: one in a struct or in state, or what a view that says its length reaches.</summary>
    static Ty.View? Entire(Expr e) => e switch {
        MemoryRead { Type: Ty.Array a, Only: var only } => new(a.Element, !only, (uint)a.Count), { Type: Ty.View { Count: not null } v } => v, _ => null,
    };

    /// <summary>Whether two values of a type are the same where their bytes are, and every byte is one of theirs.</summary>
    static bool Bitwise(Ty type) => type switch {
        Ty.Array a => Bitwise(a.Element), Ty.Record r => r.Members.All(m => Bitwise(m.Type)) && r.Members.Sum(m => Bytes(m.Type)) == Bytes(r),
        Ty.Enum => true,  // what a name does not use of its room is zero
        _ => type.Held is { IsFloat: false, IsVector: false, Kind: not Kind.Ptr },
    };

    static long Bytes(Ty type) => Measure.Of(type.InMemory(), LayoutRule.State).Size;

    /// <summary>Whether a copy of its bytes is as good as it: not a stream, which two would draw from, and no view, whose buffer may end.</summary>
    static bool Copies(Ty type) => type switch { Ty.Array a => Copies(a.Element), Ty.Record r => r.Members.All(m => Copies(m.Type)), Ty.Enum => true, _ => type != Ty.Stream && type.Held is not null };

    /// <summary>What is copied or compared as a whole where it lies: an array, or a struct that holds one.</summary>
    static bool Lies(Expr e) => Entire(e) is not null || e is MemoryRead { Type: Ty.Record { InPlace: true } };

    /// <summary>The other side of a copy or comparison. No literal stands for a struct that holds arrays, so <paramref name="stand"/> does.</summary>
    Expr Like(Expr b, Ty type, Span at, Edit stand) =>
        type is Ty.Record && b.Type.Held is not null ? Bad("T001", at, $"Expected `{type}`, but this is `{b.Type}`", stand) : Coerce(b, type, at);

    /// <summary>Over how many bytes a loop takes an array, and not one load after another.</summary>
    const int Unrolled = 128;

    /// <summary>Two arrays, or two structs that hold some, as where they begin, each made once and in the order written; null where the second is none such.</summary>
    (List<Statement> First, Expr A, Expr B, long Bytes)? Arrays(Expr a, Func<Ty, Expr> other, Span span, bool compared) {
        var record = a.Type as Ty.Record;
        var type = record ?? (Ty)(Entire(a)! with { Writes = false });
        var held = record ?? ((Ty.View)type).Element;
        if (compared ? !Bitwise(held) : !Copies(held)) {
            Error("T011", span, compared ? $"{held} is not compared whole, for it has a float, an address, a vector or a gap in it; compare its parts" : $"{held} is not copied whole, for it has a view or a stream in it; assign its parts", Stand(span, compared ? "false" : ""));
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

    /// <summary>The bytes from one place to another by the largest word that fits, and where each lies.</summary>
    static IEnumerable<(Ty Type, long At)> Words(long at, long end, int most) {
        foreach (var (type, size) in new[] { (Ty.Words, 16), (Ty.U64, 8), (Ty.U32, 4), (new Ty.Plain(PType.Of(Kind.U16)), 2), (Byte, 1) }) {
            for (; size <= most && end - at >= size; at += size) {
                yield return (type, at);
            }
        }
    }

    Place Counter() {
        var counter = new Variable("at", Ty.U32, VariableKind.Local, current.Syntax.Span);
        flow.Assign(counter);
        return Whole(counter);
    }

    /// <summary><c>a = b</c> for arrays, from the start by 16 bytes.</summary>
    Statement? Copied(Expr target, Syntax left, Syntax right) {
        if (Entire(target) is { Writes: false } || target is MemoryRead { Only: true }) {
            Error("N011", left.Span, $"'{left.Text}' only reads; take &[...] to write", Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (target is not MemoryRead { Type: Ty.Record } && Entire(target) is null) {
            Error("T011", left.Span, $"'{left.Text}' is {target.Type}, which names a place and is not assigned; assign its parts", Stand(new Span(left.Span.Start, right.Span.End), ""));
            return null;
        }
        if (Arrays(target, type => Like(Bind(right, type), type, right.Span, Stand(new Span(left.Span.Start, right.Span.End), "")), new(left.Span.Start, right.Span.End), false) is not var (code, to, from, bytes)) {
            return null;
        }
        flow.Wrote(target is MemoryRead m ? SpotOf(m.At) : null, target.Type);
        var looped = bytes > Unrolled ? bytes & ~15L : 0;
        if (looped > 0) {
            var at = Counter();
            code.Add(new Count(at.Root, Constant(Ty.U32, 0), Constant(Ty.U32, looped / 16), looped / 16, new[] { new MemoryWrite(Ty.Words, new Advance(to, new Read(at), 16), new MemoryRead(Ty.Words, new Advance(from, new Read(at), 16))) }));
        }
        code.AddRange(Words(looped, bytes, 16).Select(w => new MemoryWrite(w.Type, Past(to, w.At), new MemoryRead(w.Type, Past(from, w.At)))));
        return new Do(new Sequence(code.ToArray(), Constant(Ty.U32, 0))) { Overwrites = (target as MemoryRead)?.Type ?? Entire(target) };
    }

    /// <summary><c>a == b</c> and <c>a != b</c> for arrays, by eight bytes.</summary>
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
        Expr? differs = null;
        foreach (var (type, at) in Words(looped, bytes, 8)) {
            Expr bits = new Operate(type, Arith.Xor, Mode.Proved, new MemoryRead(type, Past(x, at)), new MemoryRead(type, Past(y, at)));
            bits = type == Ty.U64 ? bits : new Cast(Ty.U64, ConvertOp.Convert, bits);
            differs = differs is null ? bits : new Operate(Ty.U64, Arith.Or, Mode.Proved, differs, bits);
        }
        if (differs is not null) {
            var rest = new Comparison(Cmp.Eq, differs, Number(0));
            one = one is null ? rest : new Logic(true, one, rest);
        }
        return new Sequence(code.ToArray(), same ? one! : new Apply(Ty.Bool, UnaryOp.Not, one!));
    }

    // ---- fitting

    /// <summary>Whether a view of bytes, or of whole numbers, which are bytes too, holds a number of this type at its start.</summary>
    bool Start(Ty type, Seen bytes, Syntax s, Syntax named, Edit fix) {
        if (bytes.Type.Element is not Ty.Plain { Limits: null, Type: { IsInt: true, IsVector: false } }) {
            Error("T001", s.Span, $"a number is read from bytes or whole numbers, and this is {bytes.Type}; name an element", Stand(s.Span, "null"));
            return false;
        }
        if (!type.IsTotal) {
            Error("T031", named.Span, $"bytes may be no {type}; read the number, and make the value of it", Stand(named.Span, "u32"));
            return false;
        }
        var size = Measure.Of(type.InMemory(), LayoutRule.State).Size;
        return Inside(Number((size + bytes.Type.Stride - 1) / bytes.Type.Stride), 0, bytes.Length, "R011", s.Span, () => new($"Cannot prove that this view has {Many(Range.Exactly(size), "byte")}") {
            Note = $"It has {Many(bytes.Length.Range, bytes.Type.Stride == 1 ? "byte" : "element")}{(bytes.Type.Stride == 1 ? "" : $" of {bytes.Type.Stride} bytes each")}.", Help = "Check its `length` with `if` before this line, or add `else` to the `let` or the assignment.",
        }, fix);
    }

    /// <summary>A view, an array in memory or a table, for what asks of the whole; null where the syntax is none of them.</summary>
    Seen? Lengths(Syntax s) {
        if (TableView(s) is { } table) {
            return table;
        }
        if (s.Kind is SyntaxKind.Name && Find(s.Text) is null || s.Kind is SyntaxKind.ViewType or SyntaxKind.ArrayType || TypeNamed(s) is not null) {
            return null;
        }
        return Quiet().BindPlace(s, null).Type is Ty.View or Ty.Array or Ty.Maybe { Of: Ty.View } ? See(Bind(s, null)) : null;
    }

    /// <summary>A view, an array in memory or a table where a view is wanted; null where this is not how it fits.</summary>
    Expr? Fitted(Expr e, Ty want, Span span) {
        if (e.Type is Ty.Record rx && want is Ty.Record ry && (rx.Home, rx.Name) == (ry.Home, ry.Name) && rx != ry) {
            return Writable(ry) ? Bad("N011", span, $"this was reached through a view that only reads, and {ry} writes", Stand(span, Zero(ry))) : new Retyped(ry, e);
        }
        if (want is not Ty.View to || See(e) is not { } v || !(Same(v.Type.Element, to.Element) || !to.Writes && v.Type.Element is Ty.Plain a && to.Element is Ty.Plain b && a.Type == b.Type && a.Domain.Within(b.Domain))) {
            return null;
        }
        if (to.Writes && !v.Type.Writes) {
            return Bad("N011", span, $"this only reads, and {to} writes", Stand(span, "0"));
        }
        if (to.Count is { } n && !(v.Length.Range.Low == n && v.Length.Range.High == n)) {
            Message Other() => new($"Expected {Many(Range.Exactly(n))}, but this view has {Many(v.Length.Range)}") { Help = $"Check its `length` with `if`, or take a slice of {Many(Range.Exactly(n))}, such as `v[a..a + {n}]`." };
            if (!Inside(Number(n), 0, v.Length, "R011", span, Other, Stand(span, "0")) || !Inside(v.Length, 0, Number(n), "R011", span, Other, Stand(span, "0"))) {
                return UnknownValue;
            }
        }
        return View(to, After(v.First, Vouch(v.At)), v.Length);
    }
}
