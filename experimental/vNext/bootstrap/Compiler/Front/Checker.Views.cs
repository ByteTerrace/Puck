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

    /// <summary>What was proved of the access being made, for the address it makes to carry.</summary>
    readonly List<(Expr A, BigInteger Plus, Expr B)> proved = [];

    /// <summary>A view as its two numbers. What gives both is kept in <see cref="First"/>, which runs before either.</summary>
    readonly record struct Seen(Ty.View Type, Expr At, Expr Length, Statement? First);

    static bool IsType(SyntaxKind k) => k is SyntaxKind.NamedType or SyntaxKind.ArrayType or SyntaxKind.ViewType or SyntaxKind.ReferenceType or SyntaxKind.MaybeType;

    // ---- types

    /// <summary><c>[T]</c>, <c>&amp;[T]</c> and, where it may be a place, <c>[T; N]</c>; null where the syntax is none of them.</summary>
    Ty? Viewed(Syntax s, bool place) {
        var inner = s.Kind == SyntaxKind.ReferenceType && s.Nodes.Count > 0 ? s.Nodes[0] : s;
        if (inner.Kind != SyntaxKind.ViewType && !(inner.Kind == SyntaxKind.ArrayType && (place || s.Kind == SyntaxKind.ReferenceType)) || inner.Nodes.Count == 0) {
            return null;
        }
        var element = Stored(inner.Nodes[0]);
        long? count = null;
        if (inner.Kind == SyntaxKind.ArrayType && inner.Nodes.Count > 1 && (count = Whole(inner.Nodes[1], "a view's length")) is null || element.IsUnknown || element.IsBroken) {
            return Ty.Unknown;
        }
        if (element == Ty.Host || element is Ty.Ref) {
            Error("T026", inner.Nodes[0].Span, $"memory holds no {element}; a view is of numbers, structs or views", Replace(inner.Nodes[0].Span, "ptr"));
            return Ty.Unknown;
        }
        var view = new Ty.View(element, s.Kind == SyntaxKind.ReferenceType, count is { } n ? (int)Math.Min(n, 1 << 24) : null);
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
        return element.IsUnknown || element.IsBroken ? null : (element, s.Kind == SyntaxKind.ArrayType && s.Nodes.Count > 1 ? s.Nodes[1] : null);
    }

    // ---- a view as its parts

    static Expr Number(BigInteger n) => Constant(Ty.U64, n);

    /// <summary>What an expression is as a view: a view, or an array in memory, which is one of itself. Null where it is neither.</summary>
    Seen? See(Expr e) {
        if (e is MemoryRead { Type: Ty.Array array } place) {
            return new(new Ty.View(array.Element, !place.Only, array.Count), place.At, Number(array.Count), null);
        }
        if (e.Type is not Ty.View type) {
            return null;
        }
        if (e is Build { Parts: var parts }) {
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

    static Expr After(Statement? first, Expr e) => first is null ? e : new Sequence(new[] { first }, e) { Range = e.Range };

    static Expr View(Ty.View type, Expr at, Expr length) => new Build(type, type.Count is null ? new[] { at, length } : [at]);

    /// <summary>A value where an <c>else</c> stands after it: what reads, calls or may have no answer happens now, in the order it is written.</summary>
    Expr Settled(Expr e, Span span) {
        if (e.Type is Ty.Maybe maybe) {
            if (failing is null) {
                return Bad("T032", span, $"this may have no answer, and nothing says what happens then; give the let or the assignment it stands in an else that leaves", Insert(span.End, " else { return }"));
            }
            var (store, name) = Keep(e);
            ahead!.Add(store);
            if (maybe.Of is Ty.View of) {
                var length = new Read(new Place(name.Place.Root, 1, 1, -1, Ty.U64));
                Fail(new Comparison(Cmp.Ne, length, Number(ulong.MaxValue)));
                flow.Know(length.Place, of.Lengths);
            } else {
                Fail(Part(name, Ty.Bool, maybe.Of.Leaves.Count(), 1, -1));
            }
            return Part(name, maybe.Of, 0, maybe.Of.Leaves.Count(), -1);
        }
        if (failing is null || e.Eager || e.Type.IsUnknown || e.Type == Ty.None || e.Type.HoldsArray) {
            return e;
        }
        var (kept, read) = Keep(e);
        ahead!.Add(kept);
        return read;
    }

    /// <summary>Goes to the <c>else</c> where this does not hold, and knows from then on that it does.</summary>
    void Fail(Expr condition) {
        ahead!.Add(new Branch(condition, Seq<Statement>.Empty, failing!));
        Narrow(condition, true);
    }

    /// <summary>Binds what may not run: behind a condition, or once a turn. What it needs before itself goes with it, and an access in it is proved.</summary>
    T Behind<T>(Func<T> bind) {
        var (savedAhead, savedFailing) = (ahead, failing);
        (ahead, failing) = (null, null);
        var made = bind();
        (ahead, failing) = (savedAhead, savedFailing);
        return made;
    }

    // ---- what is known

    /// <summary>A whole number as a name some times over and a constant, where what it was made of is proved: what wraps or saturates is no fact (spec/lang.md §11).</summary>
    static (Term? Name, BigInteger Plus)? Linear(Expr e) {
        switch (e) {
            case Literal { Type.Scalar.IsInt: true } l:
                return (null, l.Range.Low);
            case Read { Place: { Lane: < 0, Count: 1, Root: { Kind: not VariableKind.Old } root } p } when e.Type.Scalar is { IsInt: true }:
                return (new Term(root, p.Leaf, 1), 0);
            case Sequence q:
                return Linear(q.Then);
            case Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A: var a } when a.Type.Scalar is { IsInt: true } && e.Type.Scalar is { IsInt: true } t && a.Range.Within(Range.Of(t)):
                return Linear(a);
            case Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub } o when e.Type.Scalar is { IsInt: true } && Linear(o.A) is var (x, p) && Linear(o.B) is var (y, q):
                return y is null ? (x, o.Op == Arith.Add ? p + q : p - q) : x is null && o.Op == Arith.Add ? (y, p + q) : null;
            case Operate { Mode: Mode.Proved, Op: Arith.Mul } o when e.Type.Scalar is { IsInt: true } && Linear(o.A) is var (x, p) && Linear(o.B) is var (y, q):
                return y is null && q > 0 ? (x is { } n ? n with { Times = n.Times * q } : null, p * q) : x is null && p > 0 ? (y is { } m ? m with { Times = m.Times * p } : null, p * q) : null;
            default:
                return null;
        }
    }

    /// <summary>Whether <c>a + k &lt;= b</c> is proved, by the two ranges alone or by what is known of their names.</summary>
    bool Proves(Expr a, BigInteger k, Expr b) {
        if (a.Range.High + k <= b.Range.Low) {
            return true;
        }
        // The least of two is at most either, and the greatest at least either; what is past one of two is past both ways it may come out.
        switch (a, b) {
            case (Operate { Op: Arith.Min } m, _): return Proves(m.A, k, b) || Proves(m.B, k, b);
            case (Operate { Op: Arith.Max } m, _): return Proves(m.A, k, b) && Proves(m.B, k, b);
            case (_, Operate { Op: Arith.Max } m): return Proves(a, k, m.A) || Proves(a, k, m.B);
            case (_, Operate { Op: Arith.Min } m): return Proves(a, k, m.A) && Proves(a, k, m.B);
        }
        // What has no name is at most the end of its range, and at least the other.
        var (x, p) = Linear(a) ?? (null, a.Range.High);
        var (y, q) = Linear(b) ?? (null, b.Range.Low);
        return flow.Proves(x, k + p - q, y);
    }

    /// <summary>Learns <c>a + k &lt;= b</c> from code that was gone past where it holds.</summary>
    void Learn(Expr a, BigInteger k, Expr b) {
        if (Linear(a) is var (x, p) && Linear(b) is var (y, q)) {
            flow.Learn(x, k + p - q, y);
        } else if (Linear(a) is var (only, r)) {
            flow.Learn(only, k + r - b.Range.High, null);
        } else if (Linear(b) is var (sole, s)) {
            flow.Learn(null, k + a.Range.Low - s, sole);
        }
    }

    /// <summary>What a comparison that holds says of the two sides together. A lesser of two is less than either, and more than a greater is more than both.</summary>
    void Compare(Cmp op, Expr a, Expr b) {
        if (a.Type.Scalar is not { IsInt: true }) {
            return;
        }
        switch (op) {
            case Cmp.Gt or Cmp.Ge:
                Compare(op == Cmp.Gt ? Cmp.Lt : Cmp.Le, b, a);
                return;
            case Cmp.Eq:
                Compare(Cmp.Le, a, b);
                Compare(Cmp.Le, b, a);
                return;
            case Cmp.Ne:
                return;
        }
        if (b is Operate { Op: Arith.Min } least) {
            Compare(op, a, least.A);
            Compare(op, a, least.B);
        } else if (a is Operate { Op: Arith.Max } most) {
            Compare(op, most.A, b);
            Compare(op, most.B, b);
        } else {
            Learn(a, op == Cmp.Lt ? 1 : 0, b);
        }
    }

    /// <summary>What a name is to others once it holds this value: what it was before is already forgotten, so a value made of the name itself teaches its range alone.</summary>
    void Named(Place place, Expr value) {
        if (place.Type.Scalar is not { IsInt: true } || place.Lane >= 0) {
            return;
        }
        var name = new Read(place);
        bool Mentions(Expr e) => Linear(e) is ({ } t, _) && t.Root == place.Root && t.Leaf == place.Leaf;
        void Below(Expr lesser, Expr greater, BigInteger k) {
            if (!Mentions(lesser == (Expr)name ? greater : lesser)) {
                Learn(lesser, k, greater);
            }
        }
        while (value is Sequence q) {
            value = q.Then;
        }
        if (Linear(value) is not null) {
            Below(name, value, 0);
            Below(value, name, 0);
        } else if (value is Operate { Op: Arith.Min } least) {
            Below(name, least.A, 0);
            Below(name, least.B, 0);
        } else if (value is Operate { Op: Arith.Max } most) {
            Below(most.A, name, 0);
            Below(most.B, name, 0);
        } else if (value is Operate { Op: Arith.Sub, Mode: Mode.Proved } less) {
            Below(name, less.A, less.B.Range.Low);  // which may be below nothing, and then the name may be more than what it was taken from
        }
    }

    // ---- inside

    /// <summary>An index, a count or an end as a u64 that is proved not to be less than nothing, under a name where an <c>else</c> will ask about it.</summary>
    Expr? AsCount(Syntax s) {
        var e = Unwrapped(() => Bind(s, Ty.U64));
        if (e.Type.IsUnknown) {
            return null;
        }
        if (e.Type.Scalar is not { IsInt: true, Width: <= 64 } t) {
            Error("T001", s.Span, $"a view is reached by a whole number of at most 64 bits, and this is {e.Type}", e.Type is Ty.Enum n ? Convert(s.Span, n, n.Number, s.Text) : Stand(s.Span, "0"));
            return null;
        }
        if (failing is not null && e is not (Literal or Read) && Linear(e) is null) {
            var (store, name) = Keep(e);
            ahead!.Add(store);
            e = name;
        }
        if (t.IsSigned && e.Range.Low < 0 && !Inside(Constant(e.Type, 0), 0, e, "R011", s.Span, () => $"this is proved only to lie from {e.Range.Low}, and a view has nothing before its start", $"max({s.Text}, 0)")) {
            return null;
        }
        var (low, high) = (BigInteger.Max(0, e.Range.Low), e.Range.High);
        return e.Type == Ty.U64 ? e : e is Literal ? Number(low) : new Cast(Ty.U64, t.IsSigned ? ConvertOp.Wrap : ConvertOp.Convert, e) { Range = new Range(low, high) };
    }

    /// <summary>Asks that <c>a + k &lt;= b</c>: proved, or checked by the <c>else</c> that stands after it, or refused.</summary>
    bool Inside(Expr a, BigInteger k, Expr b, string code, Span span, Func<string> problem, string? fix = null) {
        if (Proves(a, k, b)) {
            proved.Add((a, k, b));
            return true;
        }
        if (failing is not null) {
            // Both are numbers of one type that k does not carry past it: a view's length and size lie far below a u64's end.
            Fail(k.IsZero ? new Comparison(Cmp.Le, a, b) : k.IsOne ? new Comparison(Cmp.Lt, a, b)
                : new Comparison(Cmp.Le, Constant(a.Type, k), b) is var least && a is Literal { Range.Low.IsZero: true } ? least : new Logic(true, least, new Comparison(Cmp.Le, a, new Operate(b.Type, Arith.Sub, Mode.Wrap, b, Constant(b.Type, k)))));
            Learn(a, k, b);
            return true;
        }
        Error(code, span, problem(), fix is null ? Stand(span, "0") : Replace(span, fix));
        return false;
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

    string Said(Expr e) => e.Range.Low == e.Range.High ? $"{e.Range.Low}" : $"from {e.Range.Low} to {e.Range.High}";

    /// <summary><c>v[i]</c>, by an index proved inside or checked.</summary>
    Expr ElementOf(Syntax s, Seen v) {
        if (v.First is not null && failing is not null) {
            ahead!.Add(v.First);
            v = v with { First = null };
        }
        if (AsCount(s.Nodes[1]) is not { } i
            || !Inside(i, 1, v.Length, "R011", s.Nodes[1].Span, () => $"this index is not proved to lie in '{s.Nodes[0].Text}': it may be {Said(i)}, and the view has {Said(v.Length)} elements; ask with an if, or give the let or the assignment an else")) {
            return UnknownValue;
        }
        return Through(v.Type.Element, After(v.First, Vouch(new Advance(v.At, i, v.Type.Stride))), !v.Type.Writes);
    }

    /// <summary>What lies at a place reached by a view: reading it is no node's work, for the view answers for the memory.</summary>
    Expr Through(Ty type, Expr at, bool only) {
        if (where is Where.Shader or Where.Push) {
            Error("E003", current.Syntax.Span, "a shader has no views; its buffers are indexed, and a value is pushed", Stand(current.Syntax.Span, ""));
            return UnknownValue;
        }
        current.Effect |= Effect.Sim;
        var read = new MemoryRead(type, at) { Only = only, Viewed = true };
        return type.Scalar?.Kind == Kind.Snorm16 ? new Cast(Ty.Fixed, ConvertOp.Convert, read) { Range = new Range(-Formats.Fixed.One, Formats.Fixed.One) } : read;
    }

    /// <summary><c>v[a..b]</c> and <c>v[a..]</c>.</summary>
    Expr PartOf(Syntax s) {
        if (s.Nodes.Count < 2 || Source(s.Nodes[0], s) is not { } v) {
            return UnknownValue;
        }
        var before = v.First;
        if (before is not null && failing is not null) {
            ahead!.Add(before);
            before = null;
        }
        if (AsCount(s.Nodes[1]) is not { } a) {
            return UnknownValue;
        }
        var b = v.Length;
        if (s.Nodes.Count > 2) {
            if (AsCount(s.Nodes[2]) is not { } end) {
                return UnknownValue;
            }
            b = end;
            if (!Inside(b, 0, v.Length, "R011", s.Nodes[2].Span, () => $"this end is not proved to lie in '{s.Nodes[0].Text}': it may be {Said(b)}, and the view has {Said(v.Length)} elements; ask with an if, or give the let or the assignment an else")) {
                return UnknownValue;
            }
        }
        if (!Inside(a, 0, b, s.Nodes.Count > 2 ? "R012" : "R011", s.Nodes[1].Span, () => s.Nodes.Count > 2 ? $"this part may end before it begins: it begins at {Said(a)} and ends at {Said(b)}"
            : $"this start is not proved to lie in '{s.Nodes[0].Text}': it may be {Said(a)}, and the view has {Said(v.Length)} elements; ask with an if, or give the let or the assignment an else")) {
            return UnknownValue;
        }
        var none = a is Literal { Range.High.IsZero: true };
        var length = none ? b : a is Literal x && b is Literal y ? Number(y.Range.Low - x.Range.Low)
            : new Operate(Ty.U64, Arith.Sub, Mode.Proved, b, a) { Range = new(BigInteger.Max(0, b.Range.Low - a.Range.High), BigInteger.Max(0, b.Range.High - a.Range.Low)) };
        return View(v.Type with { Count = null }, After(before, Vouch(none ? v.At : new Advance(v.At, a, v.Type.Stride))), length);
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
        Ty element = tableTypes.TryGetValue(table.Name, out var named) ? named : new Ty.Plain(table.Element);
        current.Effect |= Effect.Sim;
        return new(new Ty.View(element, false), new SymbolAddress(table.Name), Number(table.Values.Count), null);
    }

    // ---- making one

    /// <summary><c>[T; n](v)</c>, <c>[T](v)</c> and, after <c>&amp;</c>, the ones that write: bytes as what lies in them, and back.</summary>
    Expr Retold(Syntax s, bool writes) {
        if (Made(s.Nodes[0]) is not var (element, written)) {
            return UnknownValue;
        }
        if (!Counted(s, s.Nodes[0].Text, 1) || Source(ArgumentsOf(s)[0].Value, s) is not { } v) {
            return UnknownValue;
        }
        if (v.First is not null) {
            if (ahead is null) {
                return Bad("T020", s.Span, "give this view a name by let, and then make another of it", Stand(s.Span, "0"));
            }
            ahead.Add(v.First);
        }
        if (writes && !v.Type.Writes) {
            return Bad("N011", s.Span, $"{v.Type} only reads, so nothing made of it writes", Stand(s.Span, "0"));
        }
        var type = new Ty.View(element, writes);
        if (element == Byte) {
            if (!IsWhole(v.Type.Element) || writes && !v.Type.Element.IsTotal) {
                return Bad("T031", s.Span, writes ? $"a byte written into {v.Type.Element} may make it no {v.Type.Element}; write its values" : $"{v.Type.Element} holds an address, or has bytes between its members that nobody wrote", Stand(s.Span, "0"));
            }
            return View(type, v.At, Scaled(v.Length, v.Type.Stride));
        }
        if (v.Type.Element != Byte) {
            return Bad("T001", ArgumentsOf(s)[0].Value.Span, $"only bytes become {element}s, and this is {v.Type}", Stand(s.Span, "0"));
        }
        if (!element.IsTotal) {
            return Bad("T031", s.Nodes[0].Span, $"bytes may be no {element}: they become whole numbers, enums, sets, and arrays and structs of them; read the numbers and make the value", Stand(s.Span, "0"));
        }
        var (_, align) = Measure.Of(element.InMemory(), LayoutRule.State);
        Expr length;
        if (written is { } count) {
            if (AsCount(count) is not { } n) {
                return UnknownValue;
            }
            length = n;
            if (!Inside(n, 0, Whole(v.Length, type.Stride), "R011", count.Span, () => $"this many {element}s are not proved to lie in '{ArgumentsOf(s)[0].Value.Text}', which has {Said(v.Length)} bytes; give the let or the assignment an else")) {
                return UnknownValue;
            }
            Learn(Scaled(n, type.Stride), 0, v.Length);
        } else {
            length = Whole(v.Length, type.Stride);
        }
        if (align > 1) {
            // Where bytes lie is no number of a program's: another machine has them elsewhere.
            if (where is Where.Tick or Where.Migrate || failing is null) {
                return where is Where.Tick or Where.Migrate ? Bad("E002", s.Span, $"whether bytes lie where a {element} may differs from machine to machine; read them by load, which takes any address", Stand(s.Span, "0"))
                    : Bad("R011", s.Span, $"{element} lies at multiples of {align}, and nothing says that these bytes do; give the let or the assignment an else, or read by load, which takes any address", Stand(s.Span, "0"));
            }
            current.Node ??= $"it asks whether bytes lie where a {element} may, which differs from machine to machine";
            Fail(new Comparison(Cmp.Eq, new Operate(Ty.U64, Arith.And, Mode.Proved, new Cast(Ty.U64, ConvertOp.Convert, v.At), Number(align - 1)), Number(0)));
        }
        return View(type, Vouch(v.At), length);
    }

    static readonly Ty Byte = new Ty.Plain(PType.Of(Kind.U8));

    /// <summary>How many whole elements so many bytes are.</summary>
    static Expr Whole(Expr bytes, int stride) => stride == 1 ? bytes : bytes is Literal l ? Number(l.Range.Low / stride)
        : new Operate(Ty.U64, Arith.Div, Mode.Proved, bytes, Number(stride)) { Range = new(bytes.Range.Low / stride, bytes.Range.High / stride) };

    static Expr Scaled(Expr count, int stride) => stride == 1 ? count : count is Literal l ? Number(l.Range.Low * stride)
        : new Operate(Ty.U64, Arith.Mul, Mode.Proved, count, Number(stride)) { Range = new(count.Range.Low * stride, count.Range.High * stride) };

    /// <summary>Whether every byte of a type is of some number in it, and of no address: so its bytes say what it is, on every machine.</summary>
    static bool IsWhole(Ty type) {
        static int Sum(Ty t) => t switch { Ty.Array a => a.Count * Sum(a.Element), Ty.Record r => r.Members.Sum(m => Sum(m.Type)), _ => Measure.Of(t.InMemory(), LayoutRule.State).Size };
        return !type.HoldsView && type.Parts.All(p => p.Kind != Kind.Ptr) && Sum(type) == Measure.Round(Measure.Of(type.InMemory(), LayoutRule.State).Size, Measure.Of(type.InMemory(), LayoutRule.State).Align);
    }

    /// <summary><c>claim([T], p, n)</c>: the author's word for what lies at an address, which no one checks but its size.</summary>
    Expr Claimed(Syntax s) {
        var args = ArgumentsOf(s);
        var type = args[0].Value;
        var writes = type.Kind == SyntaxKind.Unary && type.Nodes.Count > 0;
        if (Made(writes ? type.Nodes[0] : type) is not (var element, null)) {
            return diagnostics.Any ? UnknownValue : Bad("T001", type.Span, "claim names what lies at an address as a view, [T] or &[T], and then says how many", Replace(type.Span, "[u8]"));
        }
        Node(s.Span, "it says what lies at an address");
        module.Claims.Add(s.Span.Start);
        var at = Unwrapped(() => Coerce(Bind(args[1].Value, Ty.Ptr), Ty.Ptr, args[1].Value.Span));
        if (at.Type.IsUnknown || AsCount(args[2].Value) is not { } n) {
            return UnknownValue;
        }
        var view = new Ty.View(element, writes);
        return Inside(n, 0, Number(view.Lengths.High), "R011", args[2].Value.Span, () => $"a view has at most {view.Lengths.High} elements of {view.Stride} bytes, 2^47 bytes together, and this may be {Said(n)}", $"min({args[2].Value.Text}, {view.Lengths.High})")
            ? View(view, Vouch(at), n) : UnknownValue;
    }

    /// <summary><c>stack([T; N])</c> and <c>stack(Cursor)</c>: zeroed memory of the function's own, as what it is for. Null for <c>stack(64)</c>.</summary>
    Expr? Buffered(Syntax s, Syntax first) {
        var named = first.Kind is SyntaxKind.Name or SyntaxKind.Select ? TypeNamed(first) as Ty.Record : null;
        if (named is null && first.Kind is not (SyntaxKind.ViewType or SyntaxKind.ArrayType)) {
            return null;
        }
        Node(s.Span, "it takes the address of a buffer");
        long count = 1;
        var element = (Ty?)named;
        if (named is null) {
            if (Made(first) is not (var made, { } written)) {
                return diagnostics.Any ? UnknownValue : Bad("T016", first.Span, "a buffer says how many it holds, [T; 64]", Replace(first.Span, first.Text.Replace("]", "; 64]", StringComparison.Ordinal)));
            }
            if (Whole(written, "a buffer's length") is not { } n) {
                return UnknownValue;
            }
            (element, count) = (made, n);
        }
        if (element!.IsBroken) {
            return UnknownValue;
        }
        var bytes = count * new Ty.View(element, true).Stride;
        if (bytes > 1 << 20) {
            return Bad("R008", first.Span, $"a buffer of {bytes} bytes is over 1048576, the most one function's frame holds; reserve it from a pool", Stand(s.Span, "0"));
        }
        var buffer = new Buffer((int)bytes);
        return named is not null ? new Retyped(new Ty.Ref(named), buffer) : new Build(new Ty.View(element, true, (int)count), new Expr[] { buffer });
    }

    // ---- fitting

    /// <summary>Whether a view of bytes holds a number of this type at its start.</summary>
    bool Start(Ty type, Seen bytes, Syntax s, Syntax named) {
        if (bytes.Type.Element != Byte) {
            Error("T001", s.Span, $"a number is read from bytes, and this is {bytes.Type}; name an element", Stand(s.Span, "null"));
            return false;
        }
        if (!type.IsTotal) {
            Error("T031", named.Span, $"bytes may be no {type}; read the number, and make the value of it", Replace(named.Span, "u32"));
            return false;
        }
        var size = Measure.Of(type.InMemory(), LayoutRule.State).Size;
        return Inside(Number(0), size, bytes.Length, "R011", s.Span, () => $"{(size == 1 ? "a byte is" : $"{size} bytes are")} not proved to lie here: this view has {Said(bytes.Length)} bytes; ask with an if, or give the let or the assignment an else");
    }

    /// <summary>A view, an array in memory or a table, for what asks of the whole; null where the syntax is none of them.</summary>
    Seen? Lengths(Syntax s) {
        if (TableView(s) is { } table) {
            return table;
        }
        if (s.Kind is SyntaxKind.Name && !locals.ContainsKey(s.Text) || s.Kind is SyntaxKind.ViewType or SyntaxKind.ArrayType || TypeNamed(s) is not null) {
            return null;
        }
        var quiet = Quietly(s, null);
        return quiet.Type is Ty.View || Quiet().BindPlace(s, null) is MemoryRead { Type: Ty.Array, Viewed: true } ? See(BindPlace(s, null)) : null;
    }

    /// <summary>A view, an array in memory or a table where a view is wanted; null where this is not how it fits.</summary>
    Expr? Fitted(Expr e, Ty want, Span span) {
        if (want is not Ty.View to || See(e) is not { } v || v.Type.Element != to.Element) {
            return null;
        }
        if (to.Writes && !v.Type.Writes) {
            return Bad("N011", span, $"this only reads, and {to} writes", Stand(span, "0"));
        }
        if (to.Count is { } n && !(v.Length.Range.Low == n && v.Length.Range.High == n)) {
            if (!Inside(Number(n), 0, v.Length, "R011", span, () => $"this is not proved to have {n} elements: it may have {Said(v.Length)}") || !Inside(v.Length, 0, Number(n), "R011", span, () => $"this is not proved to have {n} elements: it may have {Said(v.Length)}")) {
                return UnknownValue;
            }
        }
        return View(to, After(v.First, Vouch(v.At)), v.Length);
    }
}
