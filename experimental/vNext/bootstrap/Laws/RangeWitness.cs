using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;
using Plan = Puck.Compiler.Formula;
using Range = Puck.Compiler.Range;
using Statement = Puck.Compiler.Statement;
using Store = Puck.Compiler.Store;
using Fault = Puck.Compiler.Fault;

namespace Puck.Laws;

/// <summary>
/// Runs checked code in exact arithmetic and holds every value to what the checker claims of it: each integer and fixed-point expression to its
/// range, each part of a formula to its bounds in steps, each formula to the expression it stands for, and each stored, returned and
/// <see cref="Vouched"/> value to what was proved of it.
/// </summary>
/// <remarks>
/// It reads the checked tree and not the lowered code, which takes its widths from the very ranges in question. Its arithmetic is <see cref="Exact"/>,
/// <see cref="BigInteger"/> and what is written here from <c>spec/arithmetic.md</c>; of the compiler it uses the tree, the kinds' widths and the
/// layouts. What it does not run (floating point, hosts, state) it says by <see cref="Uncovered"/>.
/// </remarks>
sealed class RangeWitness(Func<string, ModuleSymbol?> modules) {
    /// <summary>Code that the witness does not run.</summary>
    public sealed class Uncovered(string what) : Exception(what);
    /// <summary>The run used up its steps, or stopped as the program says it may (a limit reached, a fault).</summary>
    public sealed class Stopped(string why) : Exception(why);
    /// <summary>A value lies outside what the checker claims.</summary>
    public sealed class Underclaim(string words) : Exception(words);

    /// <summary>Values held to a claim so far.</summary>
    public long Held { get; private set; }
    /// <summary>Expressions still to be run before <see cref="Stopped"/>.</summary>
    public int Steps { get; set; }

    /// <summary>One call: its module's tables, its variables by leaf and lane, what it returns, and the last value of each part of a formula.</summary>
    sealed class Frame(ModuleSymbol module, FunctionSymbol of) {
        public ModuleSymbol Module => module;
        public FunctionSymbol Of => of;
        public readonly Dictionary<Variable, BigInteger[][]> Now = [];
        public readonly Dictionary<Expr, Exact[]> Met = new(ReferenceEqualityComparer.Instance);
        public BigInteger[][] Result = [];
        /// <summary>What this call was given for each of its parameters of type `fn(...)`: the block and the call that it stands in.</summary>
        public readonly Dictionary<Variable, (Frame Around, Handed Block)> Given = [];
        /// <summary>What stands for the types that the function leaves open, or null.</summary>
        public Seq<Ty>? With { get; init; }
    }

    /// <summary>A type as it is in this call.</summary>
    Ty Now(Ty t) => at.With is { } with ? t.Closed(with) : t;
    Seq<Ty>? Now(Seq<Ty>? all) => all is null ? null : [.. all.Select(t => Now(t))];
    /// <summary>Which value of a <paramref name="type"/> as written value number <paramref name="leaf"/> is in this call.</summary>
    int Now(Ty type, int leaf) => at.With is { } with ? Ty.LeafIn(type, with, leaf) : leaf;
    BigInteger[][] Some(BigInteger[][] all, Ty type, int leaf, int count) => all[Now(type, leaf)..Now(type, leaf + count)];

    enum Way { On, Break, Continue, Return }

    Frame at = null!;

    // ---- numbers: bits and signs, written from the spec

    static BigInteger Unsigned(BigInteger v, int width) => v & ((BigInteger.One << width) - 1);
    static BigInteger Wrapped(BigInteger v, PType t) {
        var low = Unsigned(v, t.Element.Width);
        return t.Kind.IsSigned && low >> (t.Element.Width - 1) != 0 ? low - (BigInteger.One << t.Element.Width) : low;
    }
    static (BigInteger Low, BigInteger High) Ends(PType t) => t.IsFixed ? (FormulaJudge.Least(t.Kind), FormulaJudge.Most(t.Kind)) : t.Kind == Kind.Bool ? (0, 1)
        : t.Kind.IsSigned ? (-(BigInteger.One << (t.Element.Width - 1)), (BigInteger.One << (t.Element.Width - 1)) - 1) : (0, (BigInteger.One << (t.Kind == Kind.Ptr ? 64 : t.Element.Width)) - 1);
    static BigInteger Saturated(BigInteger v, PType t) => Ends(t) is var (low, high) ? BigInteger.Min(BigInteger.Max(v, low), high) : v;
    static bool Holds(PType t, BigInteger v) => Ends(t) is var (low, high) && v >= low && v <= high;
    /// <summary>Raw steps of one whole.</summary>
    static Exact Scale(PType t) => t.IsFixed ? FormulaJudge.Steps(t.Kind) : 1;
    static BigInteger Rounded(Exact x, PType t) => FormulaJudge.Held(t.Kind, Exact.Nearest(x * Scale(t)));

    /// <summary>The kinds whose values are whole numbers of steps, so that a range says something of them.</summary>
    static bool Counts(PType? t) => t is { } k && (k.IsInt || k.IsFixed);

    static T[] Lanes<T>(T[] a, T[] b, Func<T, T, T> both) => [.. Enumerable.Range(0, Math.Max(a.Length, b.Length)).Select(i => both(a[i % a.Length], b[i % b.Length]))];

    // ---- claims

    static string Name(Expr e) => $"{(e switch { Operate o => $"{o.Op}{(o.Mode == Mode.Proved ? "" : $" ({o.Mode})")}", Apply a => $"{a.Op}", Cast c => $"{c.Op}", Read r => $"read of {r.Place.Root.Name}", _ => e.GetType().Name })} of type {e.Type}";
    static string Span(BigInteger low, BigInteger high, bool not0) => $"{low}..={high}{(not0 ? " without 0" : "")}";

    void Claim(bool holds, Func<string> words) {
        Held++;
        if (!holds) throw new Underclaim(words());
    }

    void Within(Range r, BigInteger v, Func<string> what) =>
        Claim(v >= r.Low && v <= r.High && !(r.NotZero && v.IsZero), () => $"{what()} is {v}, and the checker says {(r.Low > r.High ? "it is never reached" : Span(r.Low, r.High, r.NotZero))}");

    BigInteger[][] Claimed(Expr e, BigInteger[][] made) {
        if (Counts(e.Type.Held)) {
            foreach (var v in Row(e.Type.Held, made)) Within(e.Range, v, () => Name(e));
        }
        return made;
    }

    /// <summary>Holds a value to the declared type of the place, parameter or result that takes it.</summary>
    BigInteger[][] Given(Ty type, BigInteger[][] made, Func<string> what) {
        if (type is Ty.Plain { Type: var t } && Counts(t)) {
            foreach (var v in Row(t, made)) Within(type.Domain, v, what);
        }
        if (type is Ty.Record { Facts.Count: > 0 } r && Broken(r, made) is { } wrong) Claim(false, () => $"`{wrong.Said}` of `{r}` does not hold in {what()}");
        return made;
    }

    /// <summary>What a struct says of its members that these do not satisfy, if anything.</summary>
    public static Fact? Broken(Ty.Record r, BigInteger[][] made) {
        int Leaf(FactName n) => r.Members.Take(n.Of).Sum(m => m.Type.Leaves.Count()) + n.Leaf;
        return r.Facts.FirstOrDefault(f => f.Names.Aggregate(f.Plus, (sum, n) => sum + n.Times * made[Leaf(n)][Math.Max(0, n.Lane)]) > 0);
    }

    /// <summary>Writes a value where nothing is checked, as the caller of a function would have made it.</summary>
    public void Lay(byte[] bytes, int offset, Ty type, BigInteger[][] values) => Put(bytes, offset, type, values, type.InMemory());

    // ---- formulas

    /// <summary>
    /// Values of a formula by its own parts, from the last value of each expression it reads. Each part's value is a whole number of steps of its
    /// unit inside its bounds. An <c>if</c> looks only at the side that was taken, since the other's bounds hold only there.
    /// </summary>
    Exact[] Of(Plan f) {
        var unit = new Exact(f.Unit.N, f.Unit.D);
        Exact[] v = f.Op switch {
            Form.Number => [f.Bounds.Low * unit],
            Form.Read => Last(f.Leaf!),
            Form.Add => Lanes(Of(f.A), Of(f.B), (a, b) => a + b),
            Form.Sub => Lanes(Of(f.A), Of(f.B), (a, b) => a - b),
            Form.Product => Lanes(Of(f.A), Of(f.B), (a, b) => a * b),
            Form.Min => Lanes(Of(f.A), Of(f.B), (a, b) => a.Compare(b) <= 0 ? a : b),
            Form.Max => Lanes(Of(f.A), Of(f.B), (a, b) => a.Compare(b) >= 0 ? a : b),
            Form.Neg => [.. Of(f.A).Select(a => 0 - a)],
            Form.Abs => [.. Of(f.A).Select(a => a.Abs)],
            Form.Vector => [.. f.Parts.SelectMany(Of)],
            Form.If => Of(Last(f.Leaf!)[0].N.IsZero ? f.B : f.A),
        };
        foreach (var x in v) {
            var steps = x / unit;
            Claim(steps.D.IsOne && steps.N >= f.Bounds.Low && steps.N <= f.Bounds.High && !(f.Bounds.NotZero && steps.N.IsZero),
                () => $"{f.Op} in a formula is {x.N}/{x.D}, {steps.N}{(steps.D.IsOne ? "" : $"/{steps.D}")} steps of {f.Unit.N}/{f.Unit.D}, and its bounds say {Span(f.Bounds.Low, f.Bounds.High, f.Bounds.NotZero)}");
        }
        if (f.Folded is { } written) {
            var same = Of(written);
            Claim(Enumerable.Range(0, Math.Max(same.Length, v.Length)).All(i => same[i % same.Length].Compare(v[i % v.Length]) == 0), () => $"a {written.Op} that its ranges fold is not the operand kept for it");
        }
        return v;
    }

    /// <summary>
    /// The value that <paramref name="e"/> had when the expression around it ran. A formula carries what runs before it on its first part, a
    /// <see cref="Sequence"/> that the tree holds elsewhere, so the value is that of its end.
    /// </summary>
    Exact[] Last(Expr e) => at.Met.TryGetValue(e, out var met) ? met : e is Sequence q ? Last(q.Then) : e.Eager ? True(e) : throw new Uncovered("a formula's part that its expression does not hold");

    /// <summary>The exact value of a number before any rounding: what a formula or a comparison around it takes.</summary>
    Exact[] True(Expr e) {
        if (e.Type.Held is not { } t || !Counts(t) && t.Kind != Kind.Bool) throw new Uncovered($"the exact value of `{e.Type}`");
        Exact[] v;
        if (e.Exact is not { } plan) {
            var scale = Scale(t);
            v = [.. Row(e).Select(x => x / scale)];
        } else {
            if (--Steps < 0) throw new Stopped("steps");
            v = e switch {
                Literal => [.. plan.Numbers.Select(n => n.Bounds.Low * new Exact(n.Unit.N, n.Unit.D))],
                Operate { Op: Arith.Div } o => Lanes(True(o.A), True(o.B), (a, b) => a / b),
                Operate o => Lanes(True(o.A), True(o.B), o.Op switch {
                    Arith.Add => (a, b) => a + b, Arith.Sub => (a, b) => a - b, Arith.Mul => (a, b) => a * b,
                    Arith.Min => (a, b) => a.Compare(b) <= 0 ? a : b, Arith.Max => (a, b) => a.Compare(b) >= 0 ? a : b,
                    _ => throw new Uncovered($"{o.Op} in a formula"),
                }),
                Apply { Op: UnaryOp.Neg } a => [.. True(a.A).Select(x => 0 - x)],
                Apply { Op: UnaryOp.Abs } a => [.. True(a.A).Select(x => x.Abs)],
                Limit l => (True(l.X), True(l.Low), True(l.High)) is var (x, low, high)
                    ? Lanes(Lanes(x, low, (a, b) => a.Compare(b) >= 0 ? a : b), high, (a, b) => a.Compare(b) <= 0 ? a : b) : [],
                Choose c => True(Asked(c.Condition) ? c.A : c.B),
                Build b => [.. b.Parts.SelectMany(True)],
                Cast { Op: ConvertOp.Convert, A.Type.Pir.IsInt: true } c => True(c.A),
                Sequence q => Led(q, () => True(q.Then)),
                Retyped r => True(r.A),
                _ => throw new Uncovered($"{Name(e)} as a formula"),
            };
            if (e is not Literal) {
                var said = Of(plan);
                Claim(Enumerable.Range(0, Math.Max(said.Length, v.Length)).All(i => said[i % said.Length].Compare(v[i % v.Length]) == 0),
                    () => $"{Name(e)} is {v[0].N}/{v[0].D}, and the formula that stands for it is {said[0].N}/{said[0].D}");
                foreach (var x in v) Within(e.Range, t.IsFixed ? Rounded(x, t) : x.N, () => Name(e));
            }
        }
        return at.Met[e] = v;
    }

    bool Asked(Expr condition) {
        var holds = !Row(condition)[0].IsZero;
        at.Met[condition] = [holds ? 1 : 0];
        return holds;
    }

    // ---- expressions

    /// <summary>Values by leaf and lane, as they are stored: whole numbers, raw steps, 0 or 1, addresses.</summary>
    BigInteger[][] Eval(Expr e) {
        if (e.Exact is not null && e is not Literal && e.Type.Held is { } held) return [[.. True(e).Select(x => held.IsFixed ? Rounded(x, held) : x.N)]];
        if (--Steps < 0) throw new Stopped("steps");
        return Claimed(e, Stored(e.Type.Held, Made(e)));
    }
    BigInteger One(Expr e) => Row(e)[0];

    /// <summary>The lanes of a value that is one number or a vector. A number of 256 bits is stored as its words, and is one lane here.</summary>
    static BigInteger[] Row(PType? type, BigInteger[][] made) => type is { IsWide: true } ? [Literals.Number(type, made.Select(word => (UInt128)word[0]).ToArray())] : made[0];
    BigInteger[] Row(Expr e) => Row(e.Type.Held, Eval(e));
    /// <summary>Stores a number of 256 bits, which an operation gives as one, as its words.</summary>
    static BigInteger[][] Stored(PType? type, BigInteger[][] made) => type is { IsWide: true } && made.Length == 1 ? [.. Literals.Words(type, made[0][0]).Select(word => new BigInteger[] { word })] : made;

    T Led<T>(Sequence q, Func<T> then) {
        foreach (var s in q.First) {
            if (Run(s) != Way.On) throw new Uncovered("a jump inside an expression");
        }
        return then();
    }

    BigInteger[][] Made(Expr e) {
        switch (e) {
            case Literal l:
                return l.Type == Ty.Ptr ? [[0]] : l.Type.Held is { IsWide: true } ? [[l.Numbers.First()]] : l.Type.Held is { IsFloat: false } word ? [[.. l.Lanes.Select(b => Stored(word, (BigInteger)b))]] : throw new Uncovered("a floating-point number");
            case Read r: {
                if (!at.Now.TryGetValue(r.Place.Root, out var all)) throw new Uncovered($"a {r.Place.Root.Kind} variable");
                var whole = r.Place.Root.Type;
                return r.Place.Lane >= 0 ? [[all[Now(whole, r.Place.Leaf)][r.Place.Lane]]] : Some(all, whole, r.Place.Leaf, r.Place.Count);
            }
            case Operate { Type.Held: { IsFixed: true } t, Op: Arith.Div } o: {
                // A stored divisor is rounded first; one that is a whole number stays as it is.
                var (a, b) = (True(o.A), o.B.Exact?.WholeLeaf is not null ? True(o.B) : [.. Row(o.B).Select(x => x / Scale(o.B.Type.Held!))]);
                foreach (var x in b) Claim(!x.N.IsZero, () => $"a divisor of {Name(e)} is 0");
                return [[.. Lanes(a, b, (x, y) => x / y).Select(x => Rounded(x, t))]];
            }
            case Operate { Type.Held: { IsInt: true } or { Kind: Kind.Bool } } o: {
                var (a, b) = (Row(o.A), Row(o.B));
                return [Lanes(a, b, (x, y) => Moded(e, o.Type.Held!, o.Mode, Whole(o, x, y)))];
            }
            case Apply { Op: UnaryOp.Sqrt, Type.Held: { IsFixed: true } t } a:
                return [[.. True(a.A).Select(x => {
                    Claim(x.N.Sign >= 0, () => $"the argument of a square root is {x.N}/{x.D}");
                    return FormulaJudge.Held(t.Kind, Exact.NearestRoot(x * Scale(t) * Scale(t)));
                })]];
            case Apply { Op: UnaryOp.Direction, Type.Held: { } t } a: {
                var v = Row(a.A);
                var square = v.Aggregate(BigInteger.Zero, (sum, x) => sum + x * x);
                if (square.IsZero) throw new Uncovered("the direction of a zero vector");
                return [[.. v.Select(x => FormulaJudge.Held(t.Kind, x.Sign * Exact.NearestRoot(new Exact(x * x, square) * Scale(t) * Scale(t))))]];
            }
            case Apply { Type.Held: { IsFloat: false } t } a:
                return [[.. Row(a.A).Select(x => Bits(a, a.A.Type.Held!, x)).Select(x => Moded(e, t, a.Op == UnaryOp.Not ? Mode.Wrap : Mode.Proved, x))]];
            case Comparison c when Counts(c.A.Type.Held): {
                var all = (True(c.A), True(c.B)) is var (a, b) ? Enumerable.Range(0, Math.Max(a.Length, b.Length)).Select(i => a[i % a.Length].Compare(b[i % b.Length])).ToArray() : [];
                return Truth(c.Op switch {
                    Cmp.Eq => all.All(x => x == 0), Cmp.Ne => all.Any(x => x != 0), Cmp.Lt => all.All(x => x < 0), Cmp.Le => all.All(x => x <= 0), Cmp.Gt => all.All(x => x > 0), Cmp.Ge => all.All(x => x >= 0),
                });
            }
            case Comparison { Op: Cmp.Eq or Cmp.Ne } c: {
                var same = Eval(c.A).Zip(Eval(c.B)).All(x => x.First.SequenceEqual(x.Second));
                return Truth(same == (c.Op == Cmp.Eq));
            }
            case Comparison c when (One(c.A).CompareTo(One(c.B)), c.Op) is var (order, op):
                return Truth(op switch { Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, _ => order >= 0 });
            case Lanewise l:
                return Eval(l.Each);
            case Logic l:
                return Truth(l.And ? Asked(l.A) && Asked(l.B) : Asked(l.A) || Asked(l.B));
            case Choose c:
                return Eval(Asked(c.Condition) ? c.A : c.B);
            case Limit l: {
                var (x, low, high) = (Row(l.X), Row(l.Low), Row(l.High));
                return [Lanes(Lanes(x, low, BigInteger.Max), high, BigInteger.Min)];
            }
            case Cast c:
                return Converted(c);
            case Build { Type: Ty.Maybe, Parts: [Retyped { Type: Ty.Enum } name, var there] }:
                return [.. Eval(name.A), .. Eval(there)];  // Whether the number names a variant is what the second part says.
            case Build b when b.Type is Ty.Record or Ty.View or Ty.Maybe or Ty.Enum || b.Type.Held is { IsWide: true }:
                return [.. b.Parts.SelectMany(Eval)];
            case Build b:
                return [[.. b.Parts.SelectMany(p => Row(p))]];
            case Pick p when Eval(p.From) is var from:
                return p.Lane >= 0 ? [[from[Now(p.From.Type, p.Leaf)][p.Lane]]] : Some(from, p.From.Type, p.Leaf, p.Count);
            case TableRead r: {
                var index = One(r.At);
                var table = at.Module.Tables.First(x => x.Name == r.Table);
                if (table.Element.IsFloat) throw new Uncovered("a floating-point table");
                Claim(index >= 0 && index < table.Values.Count, () => $"an index into a table of {table.Values.Count} is {index}");
                return [[Stored(table.Element, (BigInteger)table.Values[(int)index])]];
            }
            case Vouched v: {
                foreach (var (a, plus, b) in v.Facts) {
                    var (from, to) = (One(a), One(b));
                    Claim(from + plus <= to, () => $"{from} + {plus} is at most {to}, says a proof of an address");
                }
                return Eval(v.At);
            }
            case Sequence q:
                return Led(q, () => Eval(q.Then));
            case Retyped { Type: Ty.Enum { Set: false } of } r: {
                var number = Eval(r.A);
                Claim(of.Values.Any(v => v.Number == number[0][0]), () => $"{Name(r.A)} is {number[0][0]}, which names no variant of `{of}`, and the checker says that it always does");
                return number;
            }
            case Retyped r:
                return Eval(r.A);
            case HeldPlace h:
                return Eval(h.Address);
            case Hashed h: {
                // The bytes of the values in their order, no number across two words of eight, and for each word the halves of a product.
                var seed = h.Seed is null ? 0 : One(h.Seed);
                BigInteger Step(BigInteger h, BigInteger w) => (h ^ w) * (0xBB67AE8584CAA73B ^ seed) is var p ? p >> 64 ^ p & ulong.MaxValue : 0;
                var (state, bytes, filled) = (0x6A09E667F3BCC909 ^ seed, BigInteger.Zero, 0);
                foreach (var (t, lanes) in Now(h.A.Type).Leaves.Zip(Eval(h.A))) {
                    if (t.IsFloat || t.Kind == Kind.Snorm16) throw new Uncovered("the hash of such a number");
                    foreach (var (part, size) in lanes.SelectMany(v => t.Element.Width == 128 ? [(Unsigned(v, 128) & ulong.MaxValue, 8), (Unsigned(v, 128) >> 64, 8)] : new[] { (Unsigned(v, t.Kind.Size * 8), t.Kind.Size) })) {
                        if (filled + size > 8) (state, bytes, filled) = (Step(state, bytes), 0, 0);
                        (bytes, filled) = (bytes | part << 8 * filled, filled + size);
                    }
                }
                return [[Step(state, bytes)]];
            }
            case WideProduct w: {
                var (a, b) = (One(w.A), One(w.B));
                return [[Moded(e, w.Type.Held!, Mode.Proved, w.Carryless ? Carryless(a, b) : a * b)]];
            }
            case DepositStep d: {
                var (bits, mask, made, from) = (One(d.Bits), One(d.Mask), BigInteger.Zero, 0);
                for (var i = 0; mask >> i != 0; i++) {
                    if ((mask >> i).IsEven) continue;
                    made |= (d.Extracts ? bits >> i & 1 : bits >> from & 1) << (d.Extracts ? from : i);
                    from++;
                }
                return [[made]];
            }
            case CarryStep c: {
                var (a, b, into) = (One(c.A), One(c.B), One(c.In));
                var exact = c.Borrow ? a - b - into : a + b + into;
                return [[Unsigned(exact, 64)], [Unsigned(exact, 64) == exact ? 0 : 1]];
            }
            case Filled f: {
                var bytes = new byte[f.Enum.Placed.Size];
                bytes[0] = (byte)f.Name.Number;
                if (f.Holds is not null) Put(bytes, f.Enum.Placed.Room, f.Name.Of!, Eval(f.Holds), f.Name.Of!.ToLayout());
                return [.. f.Enum.WordTypes.Select((t, i) => new[] { Unsigned(new BigInteger(bytes.AsSpan(8 * i, t.Width / 8), true), t.Width) })];
            }
            case Taken taken: {
                var words = Eval(taken.From);
                var of = (Ty.Enum)taken.From.Type;
                var bytes = of.WordTypes.Zip(words).SelectMany(w => Bytes(w.Second[0], w.First.Width / 8)).ToArray();
                return taken.Name?.Of is { } holds ? Got(bytes, of.Placed.Room, holds, holds.ToLayout()) : [[bytes[0]]];
            }
            case Puck.Compiler.Buffer b:
                if (b.Used is not null) Claim(One(b.Used) is var used && used >= 0 && used <= b.Bytes, () => $"a buffer of {b.Bytes} bytes has {One(b.Used)} in use");
                return [[Place(new byte[b.Bytes])]];
            case SymbolAddress s when at.Module.Tables.FirstOrDefault(x => x.Name == s.Symbol) is { } table:
                {
                if (!tables.TryGetValue((at.Module, s.Symbol), out var place)) {
                    laid.Add([.. table.Values.SelectMany(x => Bytes((BigInteger)x, Size(table.Element)))]);
                    tables.Add((at.Module, s.Symbol), place = (BigInteger)(FirstTable + laid.Count - 1) << BlockBits);
                }
                return [[place]];
            }
            case Advance { Over: { } over } a when Now(over) is var of:
                return [[One(a.From) + (a.Member >= 0 ? Measure.Struct((StructType)of.InMemory(), LayoutRule.State).Offsets[a.Member] : One(a.By) * new Ty.View(of, false).Stride)]];
            case Advance a:
                return [[One(a.From) + One(a.By) * a.Stride]];
            case MemoryRead m: {
                var made = Block(One(m.At)) is var (bytes, offset) && Now(m.Type) is var type ? Got(bytes, offset, type, type.InMemory()) : [];
                if (m.Holds is { } held) at.Now[held] = made;
                return made;
            }
            case Handed:
                return [];
            case Invoke i: {
                var args = i.Args.Select(Eval).ToArray();
                handed = [.. i.Args.Select(a => a is not Handed h ? ((Frame, Handed)?)null : h.On is { } on ? at.Given[on] : (at, h))];
                return i.Callee switch {
                    Callee.Given g => Block(at.Given[g.Parameter], args),
                    Callee.Local l => Call(at.Module, l.Function, args, Now(l.With)),
                    Callee.Outside { External: { Convention: Convention.Puck, Library: { } home } x, With: var x0 } when modules(home) is { } m && m.Functions.FirstOrDefault(f => f.Name == x.Symbol) is { } f => Call(m, f, args, Now(x0)),
                    _ => throw new Uncovered("a call outside the program"),
                };
            }
            default:
                throw new Uncovered(e.GetType().Name);
        }
        static BigInteger[][] Truth(bool holds) => [[holds ? 1 : 0]];
    }

    /// <summary>An exact whole-number result as its mode leaves it.</summary>
    BigInteger Moded(Expr e, PType t, Mode mode, BigInteger exact) {
        if (mode == Mode.Wrap) return Wrapped(exact, t);
        if (mode == Mode.Sat) return Saturated(exact, t);
        Claim(Holds(t, exact), () => $"{Name(e)} is {exact}, which its type does not hold, and the checker says that it does");
        return exact;
    }

    BigInteger Whole(Operate o, BigInteger a, BigInteger b) {
        var width = o.Type.Held!.Element.Width;
        if (o.Op is Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr) Claim(b >= 0 && b < width, () => $"{Name(o)} by {b}");
        if (o.Op is Arith.Div or Arith.Rem) Claim(!b.IsZero, () => $"{Name(o)} by 0");
        BigInteger Turned(int left) => Wrapped(Unsigned(a, width) << left | Unsigned(a, width) >> (width - left), o.Type.Held!);
        return o.Op switch {
            Arith.Add => a + b, Arith.Sub => a - b, Arith.Mul => a * b,
            Arith.Div => BigInteger.Divide(a, b), Arith.Rem => a - b * BigInteger.Divide(a, b),
            Arith.Min => a < b ? a : b, Arith.Max => a > b ? a : b,
            Arith.And => a & b, Arith.Or => a | b, Arith.Xor => a ^ b,
            Arith.Shl => a << (int)b, Arith.Shr => a >> (int)b,
            Arith.Rotl => Turned((int)b), Arith.Rotr => Turned((width - (int)b) % width),
        };
    }

    static BigInteger Bits(Apply a, PType from, BigInteger x) {
        var (width, bits) = (from.Element.Width, Unsigned(x, from.Kind == Kind.Bool ? 1 : from.Element.Width));
        return a.Op switch {
            UnaryOp.Neg => -x, UnaryOp.Abs => BigInteger.Abs(x),
            UnaryOp.Not => from.Kind == Kind.Bool ? 1 - x : -x - 1,
            UnaryOp.Isqrt => Root(x),
            UnaryOp.Bswap => Wrapped(new BigInteger(Bytes(bits, width / 8), true, true), from),
            UnaryOp.Popcount => Enumerable.Range(0, width).Count(i => !(bits >> i).IsEven),
            UnaryOp.Lzcnt => Enumerable.Range(0, width).TakeWhile(i => (bits >> (width - 1 - i)).IsZero).Count(),
            UnaryOp.Tzcnt => Enumerable.Range(0, width).TakeWhile(i => (bits >> i).IsEven).Count(),
            UnaryOp.Sqrt or UnaryOp.Direction => throw new Uncovered($"{a.Op}"),
        };
        // The greatest whole number whose square is no greater, bit by bit.
        static BigInteger Root(BigInteger x) {
            var root = BigInteger.Zero;
            for (var bit = 63; bit >= 0; bit--) {
                var next = root | BigInteger.One << bit;
                if (next * next <= x) root = next;
            }
            return root;
        }
    }

    static BigInteger Carryless(BigInteger a, BigInteger b) {
        var made = BigInteger.Zero;
        for (var i = 0; b >> i != 0; i++) {
            if (!(b >> i).IsEven) made ^= a << i;
        }
        return made;
    }

    BigInteger[][] Converted(Cast c) {
        if (c.Type.Held is not { IsFloat: false } to || c.A.Type.Held is not { IsFloat: false } from) throw new Uncovered("a floating-point conversion");
        if (c.Op == ConvertOp.Raw) return [[.. Row(c.A).Select(x => to.IsFixed ? Saturated(x, to) : x)]];
        if (c.Op is ConvertOp.Round or ConvertOp.Floor) {
            return [[.. True(c.A).Select(x => Moded(c, to, c.ResultMode, c.Op == ConvertOp.Round ? Exact.Nearest(x) : Exact.Floor(x)))]];
        }
        if (to.IsFixed) {
            return [[.. True(c.A).Select(x => c.Op == ConvertOp.Wrap ? Wrapped(Exact.Nearest(x * Scale(to)), PType.Of(Kind.I64)) : Rounded(x, to))]];
        }
        return [[.. Row(c.A).Select(x => Moded(c, to, c.Op switch { ConvertOp.Wrap => Mode.Wrap, ConvertOp.Narrow => Mode.Sat, _ => Mode.Proved }, x))]];
    }

    // ---- memory: each buffer is a block of its own, and an address is its number and the byte in it

    const int BlockBits = 32;
    // The number of the first buffer. Raw code takes an address from a drawn number too, and those lie around the constants of a function: ten seconds in
    // nanoseconds would be a place in the second buffer if they were counted from 1. This one stands in no source.
    const int FirstBuffer = 0x2F1D_3A57;
    readonly List<byte[]> blocks = [];

    // A constant table lies in one place, however often its address is taken. Its blocks are numbered behind all buffers.
    const int FirstTable = 0x4B3A_17C5;
    readonly List<byte[]> laid = [];
    readonly Dictionary<(ModuleSymbol, string), BigInteger> tables = [];

    /// <summary>Forgets the blocks and held values of the last run.</summary>
    public void Clear() => blocks.Clear();
    /// <summary>Copies the drawn buffers, including pointers between them, before either witness changes a byte.</summary>
    public (byte[] Memory, Func<ulong, int, int> Map) Copy() {
        var offsets = new int[blocks.Count];
        var bytes = new byte[blocks.Sum(b => b.Length)];
        var next = 0;
        for (var i = 0; i < blocks.Count; i++) {
            offsets[i] = next;
            blocks[i].CopyTo(bytes, next);
            next += blocks[i].Length;
        }
        int Map(ulong address, int size) {
            var block = (long)(address >> BlockBits) - FirstBuffer;
            var offset = (uint)address;
            if (block < 0 || block >= offsets.Length) throw new Uncovered("an address that no buffer gave");
            if (offset + (long)size > blocks[(int)block].Length) throw new Underclaim($"access of {size} bytes at {offset} past the end of buffer {block}");
            return offsets[block] + (int)offset;
        }
        return (bytes, Map);
    }
    public BigInteger Place(byte[] bytes) {
        blocks.Add(bytes);
        return (BigInteger)(FirstBuffer + blocks.Count - 1) << BlockBits;
    }

    (byte[] Bytes, int Offset) Block(BigInteger address) {
        // A drawn address may be any number of 64 bits.
        var block = (long)(address >> BlockBits);
        if (block >= FirstTable && block - FirstTable < laid.Count) return (laid[(int)(block - FirstTable)], (int)Unsigned(address, BlockBits));
        block -= FirstBuffer;
        if (block < 0 || block >= blocks.Count) throw new Uncovered("an address that no buffer gave");
        return (blocks[(int)block], (int)Unsigned(address, BlockBits));
    }

    static byte[] Bytes(BigInteger v, int size) => [.. Enumerable.Range(0, size).Select(i => (byte)(v >> (8 * i) & 255))];
    static BigInteger Stored(PType t, BigInteger bits) => t.Kind == Kind.Bool ? bits.IsZero ? 0 : 1
        : Wrapped(bits, t.IsFixed ? PType.Of(t.Kind == Kind.Fixed32 ? Kind.I32 : Kind.I64) : t.Kind == Kind.Ptr ? PType.Of(Kind.U64) : t.Element);
    static int Size(PType t) => t.Kind == Kind.Ptr ? 8 : t.Kind.Size;

    BigInteger[][] Got(byte[] bytes, int offset, Ty type, LType laid) => [.. type.Leaves.Select((t, i) => {
        if (t.IsFloat) throw new Uncovered("floating-point memory");
        var from = offset + ModuleSymbol.LeafOffset(laid, i, LayoutRule.State, out _);
        Claim(from >= 0 && from + Size(t) * t.Lanes <= bytes.Length, () => $"a read of {Size(t) * t.Lanes} bytes at {from} of {bytes.Length}");
        return Enumerable.Range(0, t.Lanes).Select(k => Stored(t, new BigInteger(bytes.AsSpan(from + k * Size(t), Size(t)), true))).ToArray();
    })];

    void Put(byte[] bytes, int offset, Ty type, BigInteger[][] values, LType laid) {
        foreach (var (t, i) in type.Leaves.Select((t, i) => (t, i))) {
            var to = offset + ModuleSymbol.LeafOffset(laid, i, LayoutRule.State, out _);
            Claim(to >= 0 && to + Size(t) * t.Lanes <= bytes.Length, () => $"a write of {Size(t) * t.Lanes} bytes at {to} of {bytes.Length}");
            for (var k = 0; k < t.Lanes; k++) Bytes(values[i][k], Size(t)).CopyTo(bytes, to + k * Size(t));
        }
    }

    // ---- statements

    /// <summary>What the call about to be made gives for each parameter, beside its values.</summary>
    (Frame Around, Handed Block)?[] handed = [];

    /// <summary>Runs a block for one call of the behaviour that it stands for, among the variables where it is written.</summary>
    BigInteger[][] Block((Frame Around, Handed Block) of, BigInteger[][][] args) {
        var (inside, block, was) = (at, of.Block, giving);
        at = of.Around;
        var outer = at.Result;
        try {
            for (var i = 0; i < args.Length; i++) at.Now[block.Takes[i]] = Given(block.Takes[i].Type, args[i], () => $"`{block.Takes[i].Name}` of a block");
            giving = block.As.Gives;
            Run(block.Body);
            return at.Result;
        } finally {
            at.Result = outer;
            (giving, at) = (was, inside);
        }
    }

    /// <summary>The type of what a block gives while it runs; null in a function's own code.</summary>
    Ty? giving;

    public BigInteger[][] Call(ModuleSymbol module, FunctionSymbol f, BigInteger[][][] args, Seq<Ty>? with = null) {
        // A reused body names the parameters and fields of the check that made it.
        if (f.Kept is { } kept) (module, f) = (kept.Module, kept.Symbol);
        var (outer, block, own) = (at, giving, blocks.Count);
        var frame = at = new Frame(module, f) { With = with };
        giving = null;
        for (var i = 0; i < Math.Min(handed.Length, f.Parameters.Count); i++) if (handed[i] is { } h) frame.Given[f.Parameters[i]] = h;
        handed = [];
        try {
            for (var i = 0; i < args.Length; i++) frame.Now[f.Parameters[i]] = Given(Now(f.Parameters[i].Type), args[i], () => $"`{f.Parameters[i].Name}` of `{f.Name}`");
            // A fact names a number of 256 bits by its first word.
            BigInteger Named(FactName n) {
                var (type, made) = n.Of < 0 ? (f.Result, frame.Result) : (f.Parameters[n.Of].Type, args[n.Of]);
                return Now(type).Pir is { IsWide: true } wide ? Row(wide, made)[0] : made[Now(type, n.Leaf)][Math.Max(0, n.Lane)];
            }
            void Hold(Fact fact) => Claim(fact.Holds(Named), () => $"`{fact.Said}` of `{f.Name}` does not hold");
            foreach (var fact in f.Facts.Where(x => !x.OfResult)) Hold(fact);
            Run(f.Body);
            if (f.Result is not Ty.Maybe || !frame.Result[^1][0].IsZero) {
                foreach (var fact in f.Facts.Where(x => x.OfResult)) Hold(fact);
            }
            return frame.Result;
        } finally {
            (at, giving) = (outer, block);
            blocks.RemoveRange(own, blocks.Count - own);  // The buffers of a call end with it.
        }
    }

    Way Run(Seq<Statement> list) {
        foreach (var s in list) {
            if (Run(s) is not Way.On and var way) return way;
        }
        return Way.On;
    }

    Way Run(Statement s) {
        switch (s) {
            case Declare d:
                at.Now[d.Variable] = Zeros(Now(d.Variable.Type));
                return Way.On;
            case Store x: {
                var made = Given(Now(x.Place.Type), Eval(x.Value), () => $"what `{x.Place.Root.Name}` takes");
                var all = at.Now.TryGetValue(x.Place.Root, out var known) ? (BigInteger[][])known.Clone() : Zeros(Now(x.Place.Root.Type));
                var leaf = Now(x.Place.Root.Type, x.Place.Leaf);
                if (x.Place.Lane >= 0) {
                    all[leaf] = [.. all[leaf]];
                    all[leaf][x.Place.Lane] = made[0][0];
                } else {
                    made.CopyTo(all, leaf);
                }
                at.Now[x.Place.Root] = all;
                return Way.On;
            }
            case Branch b:
                return Run(Asked(b.Condition) ? b.Then : b.Else);
            case Count c: {
                var (first, last) = (One(c.First), One(c.Last));
                var turns = last - first + (c.Inclusive ? 1 : 0);
                if (turns > c.Bound && c.First is not Literal | c.Last is not Literal) throw new Stopped("a loop's limit");
                for (var i = first; i < first + turns; i++) {
                    at.Now[c.Counter] = [[i]];
                    if (Run(c.Body) is var way && way is Way.Break) break;
                    if (way == Way.Return) return way;
                }
                return Way.On;
            }
            case Repeat r:
                for (var turn = 0L; Asked(r.Condition); turn++) {
                    if (r.Bound > 0 && turn >= r.Bound) throw new Stopped("a loop's limit");
                    if (--Steps < 0) throw new Stopped("steps");
                    if (Run(r.Body) is var way && way is Way.Break) break;
                    if (way == Way.Return) return way;
                }
                return Way.On;
            case Leave l:
                if (l.Discards) throw new Uncovered("a shader");
                if (l.Value is { } value) at.Result = Given(Now(giving ?? at.Of.Result), Eval(value), () => $"what `{at.Of.Name}` gives");
                return Way.Return;
            case Break:
                return Way.Break;
            case Continue:
                return Way.Continue;
            case Fault:
                throw new Stopped("a fault");
            case Do d:
                Eval(d.Call);
                return Way.On;
            case MemoryWrite w: {
                var (bytes, offset) = Block(One(w.At));
                var type = Now(w.Type);
                var values = Given(type, Eval(w.Value), () => "what memory takes");
                Put(bytes, offset, type, values, type.InMemory());
                if (w.Holds is { } held) at.Now[held] = values;
                return Way.On;
            }
            default:
                throw new Uncovered(s.GetType().Name);
        }
    }

    static BigInteger[][] Zeros(Ty type) => [.. type.Leaves.Select(t => new BigInteger[t.Lanes])];
}
