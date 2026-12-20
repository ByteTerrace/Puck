using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Makes each pure value once, and each address from as little as it can. The back end runs it on a function it is about to
/// select, so what the budget counts is the code before it.
/// <list type="bullet">
/// <item>Value numbering down the dominator tree (Briggs, Cooper and Simpson, <i>Value Numbering</i>, SP&amp;E 1997): an expression over
/// the same operands as one that is visible is that one. In structured SSA what dominates a block is what encloses it, so the
/// tables are the open regions'. A load is never such an expression: another thread may write between two (spec/pir.md §3.4).</item>
/// <item>What a whole number may be is followed from what the checker proved, what a conversion and a mask leave, and constants. A comparison that this
/// settles has its answer, so what a copied function asks for every caller costs nothing where its caller knows.</item>
/// <item>In the arms of an <c>if</c> its condition has an answer, so another <c>if</c> that asks the same there is one of its arms.</item>
/// <item>Every address is a base, a count, a scale and a constant, modulo 2^64. What adds or multiplies by a constant goes into
/// the last two, through a 32-bit sum only where the checker proved that it does not wrap.</item>
/// <item>In a loop, a count that steps by a constant and is scaled by what no instruction scales by becomes an address that the loop
/// carries and moves (Cocke and Kennedy, <i>An Algorithm for Reduction of Operator Strength</i>, CACM 1977).</item>
/// </list>
/// </summary>
public sealed partial class Values {
    /// <summary>The addresses one loop may carry for its counters: each holds a register while the loop runs. A further one is scaled each time.</summary>
    const int Carried = 3;
    /// <summary>How far past a register an address may lie: a displacement is 32 bits, and what is added to it later stays inside them.</summary>
    const long Far = 1 << 30;

    /// <summary>What a pointer or a word's register holds: <c>Base + Count × Scale + Past</c>, modulo 2^64.</summary>
    readonly record struct Line(Value? Base, Value? Count, ulong Scale, ulong Past);

    /// <summary>An operation and what it works on, by their classes: two with equal keys give equal results.</summary>
    readonly record struct Key(string Op, PType Type, string A = "", string B = "", string C = "", long Detail = 0);

    /// <summary>A region being made: how many loops are around its code, and what is known in it.</summary>
    sealed class Block(int level) {
        public int Level { get; } = level;
        public List<Instr> Made { get; } = [];
        public Dictionary<Key, Value[]> Known { get; } = [];
    }

    /// <summary>A loop being walked: the place before it, the values that step by a constant, and the addresses made to move with them.</summary>
    sealed class Walk(int before) {
        public int Before { get; } = before;
        public Dictionary<string, (Line Start, ulong Step)> Counters { get; } = new(StringComparer.Ordinal);
        public List<(string Base, string Count, ulong Scale, Value Start, Value At, int Step)> Moving { get; } = [];
    }

    readonly Module module;
    readonly List<Block> blocks = [];
    /// <summary>The loops the code being made is in, outermost first: one of level n is the n-th.</summary>
    readonly List<Walk> walks = [];
    readonly Dictionary<string, Value> now = new(StringComparer.Ordinal);
    /// <summary>The value whose number and register a proved or widened one shares.</summary>
    readonly Dictionary<string, string> classes = new(StringComparer.Ordinal);
    readonly Dictionary<string, Line> lines = new(StringComparer.Ordinal);
    readonly Dictionary<string, BigInteger> constants = new(StringComparer.Ordinal);
    readonly Dictionary<string, Select> choices = new(StringComparer.Ordinal);
    /// <summary>The comparisons, masks and shifts that gave a value, for what goes on from them.</summary>
    readonly Dictionary<string, Instr> makers = new(StringComparer.Ordinal);
    /// <summary>What a whole number lies in, where that is less than its type holds.</summary>
    readonly Dictionary<string, Range> within = new(StringComparer.Ordinal);
    /// <summary>What was masked by which constant.</summary>
    readonly Dictionary<string, (Value Of, BigInteger By)> masks = new(StringComparer.Ordinal);
    /// <summary>How many loops are around a value's definition; a parameter of the function has none.</summary>
    readonly Dictionary<string, int> levels = new(StringComparer.Ordinal);
    /// <summary>What a condition is in the arm being made, as the constant it is there.</summary>
    readonly Dictionary<string, Value> answers = new(StringComparer.Ordinal);
    int fresh;

    Values(Module module) => this.module = module;

    public static Function Run(Module module, Function f) {
        var v = new Values(module);
        return Optimizer.Clean(f with { Body = v.Make(f.Body, 0) });
    }

    // ---- what is known of a value

    Block Here => blocks[^1];
    Value Of(Value v) => now.GetValueOrDefault(v.Name, v) is var made && answers.TryGetValue(made.Name, out var answer) ? answer : made;
    string Class(Value v) => classes.GetValueOrDefault(v.Name, v.Name);
    BigInteger? Constant(Value v) => constants.TryGetValue(v.Name, out var c) ? c : null;
    int Level(Value v) => levels.GetValueOrDefault(v.Name);

    /// <summary>An integer one register holds, extended to 64 bits by its type.</summary>
    static bool Word(PType t) => t is { IsVector: false, IsInt: true, Width: <= 64 };

    Line LineOf(Value v) => lines.TryGetValue(v.Name, out var line) ? line
        : v.Type.Kind == Kind.Ptr ? new(v, null, 0, 0)
        : Constant(v) is { } c ? new(null, null, 0, (ulong)(c & ulong.MaxValue)) : new(null, v, 1, 0);

    Value Fresh(PType type) => new($"~{fresh++}", type);

    Value Literal(PType type, BigInteger v, int block) => Number(new Const(Fresh(type), new[] { Literals.Bits(type, v) }), block)[0];

    // ---- regions

    /// <summary>An arm of an <c>if</c>, in which the condition is known.</summary>
    Region Arm(Region r, Value condition, bool holds) {
        if (Constant(condition) is not null) {
            return Make(r, Here.Level);
        }
        var known = facts.Count;
        Learn(condition, holds);
        var made = Make(r, Here.Level, () => answers[condition.Name] = Literal(PType.Bool, holds ? 1 : 0, blocks.Count - 1));
        facts.RemoveRange(known, facts.Count - known);
        answers.Remove(condition.Name);
        return made;
    }

    Region Make(Region r, int level, Action? begin = null) {
        blocks.Add(new Block(level));
        begin?.Invoke();
        foreach (var p in r.Params) {
            levels[p.Name] = level;
        }
        foreach (var i in r.Body) {
            Add(i);
        }
        var made = Here.Made;
        blocks.RemoveAt(blocks.Count - 1);
        return new Region(r.Params, made.ToArray());
    }

    void Add(Instr i) {
        switch (i) {
            case If x when Constant(Of(x.Cond)) is { } known: {
                if ((known.IsZero ? x.Else : x.Then) is { } chosen) {
                    foreach (var one in chosen.Body.Take(chosen.Body.Count - 1)) {
                        Add(one);
                    }
                    foreach (var (r, v) in x.Results.Zip(chosen.Body[^1].Uses)) {
                        now[r.Name] = Of(v);
                    }
                }
                return;
            }
            case If x: {
                var condition = Of(x.Cond);
                var made = x with { Cond = condition, Then = Arm(x.Then, condition, true), Else = x.Else is null ? null : Arm(x.Else, condition, false) };
                Put(made);
                if (made.Else is { } other) {
                    foreach (var (n, r) in made.Results.Index()) {
                        if (Word(r.Type) && made.Then.Body[^1].Uses.ElementAtOrDefault(n) is { } one && other.Body[^1].Uses.ElementAtOrDefault(n) is { } two) {
                            Lies(r, In(one).Join(In(two)));
                        }
                    }
                }
                return;
            }
            case Loop l:
                Put(Walked(l));
                return;
            case Load l: {
                var (at, past) = Place(Of(l.Address), l.Offset);
                Put(l with { Address = at, Offset = past });
                return;
            }
            case Pir.Store s: {
                var (at, past) = Place(Of(s.Address), s.Offset);
                Put(s with { Stored = Of(s.Stored), Address = at, Offset = past });
                return;
            }
            case Atomic a: {
                var (at, past) = Place(Of(a.Address), a.Offset);
                Put(a with { Address = at, Offset = past, Expected = a.Expected is null ? null : Of(a.Expected), Operand = Of(a.Operand) });
                return;
            }
        }
        var next = Rewrite.Map(i, Of, v => v, r => r);
        switch (next) {
            case Offset o:
                var held = LineOf(o.Address);
                Pointer(o.Result, held with { Past = held.Past + (ulong)(long)o.Bytes }, next);
                return;
            case Indexed x:
                Pointer(x.Result, Advanced(x), next);
                return;
            case Prove p:
                classes[p.Result.Name] = Class(p.A);
                lines[p.Result.Name] = LineOf(p.A);
                break;
            case Conversion { Op: ConvertOp.Convert } c when Word(c.A.Type) && Word(c.Result.Type):
                // Every word is held extended to 64 bits, so a wider type has the same number and the same register.
                if (c.A.Type == c.Result.Type) {
                    now[c.Result.Name] = c.A;
                    return;
                }
                classes[c.Result.Name] = Class(c.A);
                lines[c.Result.Name] = LineOf(c.A);
                break;
            case Conversion { Op: ConvertOp.Wrap } c when Word(c.A.Type) && Word(c.Result.Type) && c.Result.Type.Width == 64:
                lines[c.Result.Name] = LineOf(c.A);  // the same register, though not the same number
                break;
            case Binary b when Word(b.Result.Type) && Sum(b) is { } line:
                lines[b.Result.Name] = line;
                break;
            case Lookup { Result.Type.IsFloat: false } l when Constant(l.Index) is { } at && module.Tables.FirstOrDefault(t => t.Name == l.Table) is { } table:
                next = new Const(l.Result, new[] { table.Values[(int)at] });
                break;
            case MultiplyWide m when Constant(m.A) == 0 || Constant(m.B) == 0:
                next = new Const(m.Result, new UInt128[] { 0 });
                break;
            case AddressOf a:
                // It is the same wherever it is asked for, so it stands before everything, and a loop's addresses start from it.
                Number(a, 0);
                return;
        }
        if (Exits.Folded(next, v => constants.TryGetValue(v.Name, out var c) ? [c] : null) is [[var whole]] && next.Defines.First() is { Type.IsVector: false } folded) {
            next = new Const(folded, new[] { Literals.Bits(folded.Type, whole) });
        }
        if ((next switch {
            Binary plain => Settled(plain) ?? Simpler(plain, blocks.Count - 1) ?? (plain.Result.Type.Kind == Kind.Bool ? Between(plain) : Spread(plain)),
            Compare test => Settled(test) is { } answer ? (new Const(test.Result, new UInt128[] { answer ? 1u : 0u }), null) : Chosen(test),
            Clamp limit => Held(limit),
            Select { Result.Type.IsVector: false } pick when Constant(pick.Cond) is { } known => ((Instr?)null, known.IsZero ? pick.B : pick.A),
            _ => null,
        }) is var (instead, value)) {
            if (value is not null) {
                now[next.Defines.First().Name] = value;
                return;
            }
            next = instead!;
        }
        if (next is Compare compared && Decided(compared) is { } holds) {
            next = new Const(compared.Result, new UInt128[] { holds ? 1u : 0u });
        }
        Describe(next);
        if (next is Select { Result.Type.IsVector: false } choice) {
            choices[choice.Result.Name] = choice;
        } else if (next is Compare or Binary { Op: Arith.And or Arith.Shl } or Conversion { Op: ConvertOp.Convert or ConvertOp.Raw }) {
            makers[next.Defines.First().Name] = next;
        }
        if (next is Binary { Op: Arith.And } mask && Word(mask.Result.Type) && Constant(mask.B) is { } bits) {
            masks[mask.Result.Name] = (mask.A, bits);
        }
        var range = next.Defines.FirstOrDefault() is { } result && Word(result.Type) ? Followed(next) : null;
        if (Number(next) is [var own, ..] && Word(own.Type)) {
            // An equal one was made by what was known there, which need not hold here.
            Lies(own, own == next.Defines.First() ? range ?? Full(own.Type) : In(own).Join(range ?? Full(own.Type)));
        }
    }

    // ---- what a whole number lies in

    static readonly Dictionary<Kind, Range> Fulls = Enum.GetValues<Kind>().Where(k => Word(PType.Of(k))).ToDictionary(k => k, k => Range.Of(PType.Of(k)));
    static Range Full(PType t) => Fulls[t.Kind];

    Range In(Value v) => Constant(v) is { } c ? Range.Exactly(c) : within.TryGetValue(v.Name, out var r) ? r : Full(v.Type);
    bool IsKnown(Value v) => constants.ContainsKey(v.Name) || within.ContainsKey(v.Name);

    void Lies(Value v, Range r) {
        var full = Full(v.Type);
        // Where no number is left no run comes, and nothing needs to be known.
        if (r.IsEmpty || full.Within(r) && !r.NotZero) {
            within.Remove(v.Name);
        } else {
            within[v.Name] = r.Meet(full);
        }
    }

    /// <summary>What an instruction leaves of what its operands lie in; null where that is all its type holds.</summary>
    Range? Followed(Instr i) {
        switch (i) {
            case Prove p:
                return In(p.A).Meet(new(p.Low, p.High, p.NotZero));
            case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap } c when Word(c.A.Type):
                return In(c.A) is var from && from.Within(Full(c.Result.Type)) ? from : null;
            case Select s:
                return IsKnown(s.A) && IsKnown(s.B) ? In(s.A).Join(In(s.B)) : null;
            case Binary b when Word(b.A.Type) && Word(b.B.Type) && (IsKnown(b.A) || IsKnown(b.B)): {
                var (all, full) = (Range.Arith(b.Op, In(b.A), In(b.B)), Full(b.Result.Type));
                // A shift loses what passes the type's end, so only of these three does a proof say that nothing does.
                return all.Within(full) ? all : b is { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub or Arith.Mul } ? all.Meet(full) : b.Mode == Mode.Sat ? all.Saturate(full) : null;
            }
            default:
                return null;
        }
    }

    /// <summary>The answer of a comparison that what its two sides lie in settles.</summary>
    bool? Settled(Compare c) {
        if (!Word(c.A.Type) || !Word(c.B.Type) || !IsKnown(c.A) && !IsKnown(c.B)) {
            return null;
        }
        var (a, b) = (In(c.A), In(c.B));
        bool? Less(Range x, Range y, int by) => x.High + by <= y.Low ? true : x.Low + by > y.High ? false : null;
        return c.Op switch {
            Cmp.Lt => Less(a, b, 1), Cmp.Le => Less(a, b, 0), Cmp.Gt => Less(b, a, 1), Cmp.Ge => Less(b, a, 0),
            _ => a.High < b.Low || b.High < a.Low || a.ExcludesZero && b is { Low.IsZero: true, High.IsZero: true } || b.ExcludesZero && a is { Low.IsZero: true, High.IsZero: true } ? c.Op == Cmp.Ne : null,
        };
    }

    /// <summary>A limit that is never met, and a number less what a mask left of it, which is the mask's other bits.</summary>
    (Instr? Instead, Value? Value)? Settled(Binary b) {
        if (!Word(b.Result.Type) || !Word(b.A.Type) || !Word(b.B.Type)) {
            return null;
        }
        if (b.Op == Arith.Sub && b.Mode != Mode.Sat && masks.TryGetValue(b.B.Name, out var mask) && Class(mask.Of) == Class(b.A) && !b.Result.Type.IsSigned
            && mask.By <= int.MaxValue) {  // what is left fits an instruction
            return (new Binary(b.Result, Arith.And, Mode.Proved, b.A, Literal(b.Result.Type, Full(b.Result.Type).High - mask.By, blocks.Count - 1)), null);
        }
        if (b.Op is not (Arith.Min or Arith.Max) || !IsKnown(b.A) && !IsKnown(b.B)) {
            return null;
        }
        var (x, y) = (In(b.A), In(b.B));
        return b.Op switch {
            Arith.Min when x.High <= y.Low => (null, b.A), Arith.Min when y.High <= x.Low => (null, b.B),
            Arith.Max when x.Low >= y.High => (null, b.A), Arith.Max when y.Low >= x.High => (null, b.B),
            _ => null,
        };
    }

    /// <summary>Adds an instruction that stands where it is written.</summary>
    void Put(Instr i) {
        foreach (var d in i.Defines) {
            levels[d.Name] = Here.Level;
        }
        Here.Made.Add(i);
    }

    // ---- one value for equal expressions

    Value[] Number(Instr i) => Number(i, blocks.Count - 1);

    /// <summary>The values an expression gives: those of an equal one that is visible, or its own, made in the block given.</summary>
    Value[] Number(Instr i, int block) {
        var key = KeyOf(i);
        Value[]? given = null;
        for (var b = block; key is { } k && b >= 0 && given is null; b--) {
            blocks[b].Known.TryGetValue(k, out given);
        }
        var defines = i.Defines.ToArray();
        if (given is null) {
            foreach (var d in defines) {
                levels[d.Name] = blocks[block].Level;
            }
            if (i is Const { Result.Type.IsVector: false } c && !c.Result.Type.IsFloat) {
                constants[c.Result.Name] = Literals.Value(c.Result.Type, c.Lanes[0]);
            }
            blocks[block].Made.Add(i);
            if (key is { } own) {
                blocks[block].Known.Add(own, defines);
            }
            return defines;
        }
        foreach (var (d, g) in defines.Zip(given)) {
            now[d.Name] = g;
        }
        return given;
    }

    /// <summary>Whether an instruction only computes: it has no effect and reads nothing that may change, so it may be done elsewhere or again.</summary>
    public static bool IsExpression(Instr i) => i is Const or Binary or Unary or MultiplyWide or Checksum or Carry or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert or Lookup or AddressOf or Offset or Indexed;

    /// <summary>What makes an expression equal to another, or null for what is no expression: it has an effect, or reads what may change.</summary>
    Key? KeyOf(Instr i) {
        switch (i) {
            case Const c: return new("const", c.Result.Type, string.Join(' ', c.Lanes));
            case Binary b: {
                var (x, y) = (Class(b.A), Class(b.B));
                var swaps = !b.Result.Type.IsFloat && b.Op is Arith.Add or Arith.Mul or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor;
                if (swaps && b.A.Type == b.B.Type && string.CompareOrdinal(x, y) > 0) {
                    (x, y) = (y, x);
                }
                // Proved integers can share wrapped results. Plain fixed addition saturates.
                return new("binary", b.Result.Type, x, y, b.A.Type.IsVector == b.B.Type.IsVector ? "" : b.A.Type.IsVector ? "a" : "b", (int)b.Op | (b.Mode == Mode.Sat || b.Result.Type.IsFixed && b.Mode != Mode.Wrap ? 256 : 0));
            }
            case Unary u: return new("unary", u.Result.Type, Class(u.A), Detail: (int)u.Op);
            case MultiplyWide m: {
                var (x, y) = string.CompareOrdinal(Class(m.A), Class(m.B)) > 0 ? (m.B, m.A) : (m.A, m.B);
                return new(m.Carryless ? "clear" : "wide", m.Result.Type, Class(x), Class(y));
            }
            case Checksum c: return new("crc32", c.Result.Type, Class(c.State), Class(c.Word));
            case Carry c: return new("carry", c.Result.Type, Class(c.A), Class(c.B), Class(c.In), c.Borrow ? 1 : 0);
            case Compare c: return new("compare", c.A.Type, Class(c.A), Class(c.B), Detail: (int)c.Op);
            case Select s: return new("select", s.Result.Type, Class(s.Cond), Class(s.A), Class(s.B));
            case Clamp c: return new("clamp", c.Result.Type, Class(c.X), Class(c.Lo), Class(c.Hi));
            case Conversion c: return new("convert", c.Result.Type, Class(c.A), c.A.Type.ToString(), Detail: (int)c.Op);
            case Prove p: return new("prove", p.Result.Type, Class(p.A), p.Low.ToString(), p.High.ToString(), p.NotZero ? 1 : 0);
            case Construct c: return new("vec", c.Result.Type, string.Join(' ', c.Parts.Select(Class)));
            case Extract e: return new("extract", e.Result.Type, Class(e.Vector), Detail: e.Lane);
            case Insert x: return new("insert", x.Result.Type, Class(x.Vector), Class(x.Part), Detail: x.Lane);
            case Lookup l: return new("lookup", l.Result.Type, l.Table, Class(l.Index));
            case AddressOf a: return new("address", a.Result.Type, a.Symbol);
            case Offset o: return new("offset", o.Result.Type, Class(o.Address), Detail: o.Bytes);
            case Indexed x: return new("index", x.Result.Type, Class(x.Address), Class(x.Count), Detail: x.Stride);
            // A function that only computes gives the same for the same: sin(t) beside cos(t) runs their one function once.
            case Call c when c.Results.Count > 0 && module.Functions.FirstOrDefault(f => f.Name == c.Callee)?.Effect == Effect.Pure:
                return new("call", c.Results[0].Type, c.Callee, string.Join(' ', c.Args.Select(Class)));
            default: return null;
        }
    }

    /// <summary>Which of two constants a choice gave is what chose: <c>(if c then 3 else 0) == 3</c> is <c>c</c>.</summary>
    (Instr? Instead, Value? Value)? Chosen(Compare c) {
        if (c.Op is not (Cmp.Eq or Cmp.Ne) || Constant(c.B) is not { } by || !choices.TryGetValue(c.A.Name, out var s) || Constant(s.A) is not { } a || Constant(s.B) is not { } b || (a == by) == (b == by)) {
            return null;
        }
        return a == by == (c.Op == Cmp.Eq) ? (null, s.Cond) : (new Unary(c.Result, UnaryOp.Not, s.Cond), null);
    }

    /// <summary>The numbers a comparison with a constant lets through, as raw ones; null for any other.</summary>
    (Value X, Range Lets)? Lets(Value condition) {
        if (makers.GetValueOrDefault(condition.Name) is not Compare c || c.A.Type is not { IsVector: false } t || !(Word(t) || t.Kind is Kind.Fixed64 or Kind.Unit64)) {
            return null;
        }
        var all = Word(t) ? Range.Of(t) : new(long.MinValue, long.MaxValue);
        var (x, op, by) = Constant(c.B) is { } right ? (c.A, c.Op, right) : Constant(c.A) is { } left ? (c.B, c.Op switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, var same => same }, left) : default;
        return op switch {
            _ when x == default => null,
            Cmp.Lt => (x, new(all.Low, by - 1)),
            Cmp.Le => (x, new(all.Low, by)),
            Cmp.Gt => (x, new(by + 1, all.High)),
            Cmp.Ge => (x, new(by, all.High)),
            _ => null,
        };
    }

    /// <summary>Whether a number lies between two constants, or outside them, is one comparison: how far it is above the lower one, without a sign.</summary>
    (Instr? Instead, Value? Value)? Between(Binary b) {
        if (b.Op is not (Arith.And or Arith.Or) || Lets(b.A) is not var (x, p) || Lets(b.B) is not var (y, q) || Class(x) != Class(y) || x.Type != y.Type) {
            return null;
        }
        var all = Word(x.Type) ? Range.Of(x.Type) : new(long.MinValue, long.MaxValue);
        if (b.Op == Arith.Or) {
            // What neither side lets through lies between.
            static Range Rest(Range r, Range all) => r.Low == all.Low ? new(r.High + 1, all.High) : new(all.Low, r.Low - 1);
            (p, q) = (Rest(p, all), Rest(q, all));
        }
        var (low, high) = (BigInteger.Max(p.Low, q.Low), BigInteger.Min(p.High, q.High));
        if (low > high || p.Low == q.Low || p.High == q.High) {
            return null;
        }
        var block = blocks.Count - 1;
        Value As(ConvertOp op, PType type, Value v) => Number(new Conversion(Fresh(type), op, v), block)[0];
        var signed = Word(x.Type) ? x.Type.Width == 64 ? x : As(ConvertOp.Convert, PType.Of(x.Type.IsSigned ? Kind.I64 : Kind.U64), x) : As(ConvertOp.Raw, PType.Of(Kind.I64), x);
        var word = signed.Type.Kind == Kind.U64 ? signed : As(ConvertOp.Wrap, PType.Of(Kind.U64), signed);
        var above = low.IsZero ? word : Number(new Binary(Fresh(word.Type), Arith.Sub, Mode.Wrap, word, Literal(word.Type, low & ulong.MaxValue, block)), block)[0];
        return (new Compare(b.Result, b.Op == Arith.And ? Cmp.Le : Cmp.Gt, above, Literal(word.Type, high - low, block)), null);
    }

    /// <summary>A limit at the end of a type holds nothing back.</summary>
    (Instr? Instead, Value? Value)? Held(Clamp c) {
        if (!Word(c.Result.Type)) {
            return null;
        }
        var all = Range.Of(c.Result.Type);
        return (Constant(c.Lo) <= all.Low, Constant(c.Hi) >= all.High) switch {
            (true, true) => (null, c.X),
            (true, _) => (new Binary(c.Result, Arith.Min, Mode.Proved, c.X, c.Hi), null),
            (_, true) => (new Binary(c.Result, Arith.Max, Mode.Proved, c.X, c.Lo), null),
            _ => null,
        };
    }

    /// <summary>x | x &lt;&lt; k, where x has only bits of a mask that do not meet themselves k places up, is a sum: x times 3, 5 or 9 in one address.</summary>
    (Instr? Instead, Value? Value)? Spread(Binary b) {
        if (b.Op != Arith.Or || b.Result.Type is not { Kind: Kind.U64, IsVector: false }) {
            return null;
        }
        foreach (var (x, moved) in new[] { (b.A, b.B), (b.B, b.A) }) {
            if (makers.GetValueOrDefault(moved.Name) is Binary { Op: Arith.Shl } s && Class(s.A) == Class(x) && Constant(s.B) is { } k && k >= 1 && k <= 3
                && makers.GetValueOrDefault(x.Name) is Binary { Op: Arith.And } m && (Constant(m.A) ?? Constant(m.B)) is { } mask && (mask & (mask << (int)k)).IsZero) {
                return (new Binary(b.Result, Arith.Mul, Mode.Wrap, x, Literal(b.Result.Type, 1 + (BigInteger.One << (int)k), blocks.Count - 1)), null);
            }
        }
        return null;
    }

    /// <summary>The whole number of at most 32 bits that these raw steps are the fixed number of.</summary>
    Value? Whole(Value raw) => makers.GetValueOrDefault(raw.Name) is Conversion { Op: ConvertOp.Raw, A: { Type: { Kind: Kind.Fixed64, IsVector: false } } of }
        && makers.GetValueOrDefault(of.Name) is Conversion { Op: ConvertOp.Convert, A: { Type: { IsInt: true, IsVector: false, Width: <= 32 } } number } ? number : null;

    /// <summary>An operation with a constant that a cheaper one does, or that leaves its other operand as it is.</summary>
    (Instr? Instead, Value? Value)? Simpler(Binary b, int block) {
        var type = b.Result.Type;
        if (type.IsVector || !type.IsInt && !type.IsFixed && type.Kind != Kind.Bool) {
            return null;
        }
        var (x, c) = (b.A, Constant(b.B));
        if (c is null && b.Op is Arith.Add or Arith.Mul or Arith.And or Arith.Or or Arith.Xor) {
            (x, c) = (b.B, Constant(b.A));
        }
        if (c is not { } by) {
            return null;
        }
        if (type.IsFixed) {
            // No fixed number is the least of its bits, so none of these saturates or rounds (spec/arithmetic.md §2).
            var same = x.Type == type && b.A.Type == b.B.Type;
            return same && (by.IsZero && b.Op is Arith.Add or Arith.Sub || by == BigInteger.One << Fixed.Bits(type.Kind) && b.Op is Arith.Mul or Arith.Div) ? (null, x)
                : by.IsZero && b.Op == Arith.Mul ? (null, Literal(type, 0, block)) : null;
        }
        if (by.IsZero && b.Op is Arith.Add or Arith.Sub or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
            || by.IsOne && b.Op is Arith.Mul or Arith.Div
            || b.Op == Arith.And && by == (type.IsSigned ? BigInteger.MinusOne : type.IsInt ? (BigInteger.One << type.Width) - 1 : BigInteger.One)) {
            return (null, x);
        }
        if (b.Op == Arith.Rem && type is { IsInt: true, Width: <= 64 } && !by.IsZero && (type.IsSigned || !by.IsPowerOfTwo)) {
            // Share the quotient with a division of the same operands, as in decimal output.
            var q = Number(new Binary(Fresh(type), Arith.Div, Mode.Proved, x, b.B), block)[0];
            var product = Number(new Binary(Fresh(type), Arith.Mul, Mode.Proved, q, b.B), block)[0];
            return (new Binary(b.Result, Arith.Sub, Mode.Proved, x, product), null);
        }
        if (b.Op == Arith.Shr && Whole(x) is { } number && by.Sign > 0 && by <= Fixed.Bits(Kind.Fixed64)) {
            // A fixed number made of a whole one of 32 bits, shifted down: the whole one, shifted up by what is left.
            var left = Fixed.Bits(Kind.Fixed64) - (int)by;
            var word = Number(new Conversion(Fresh(type), ConvertOp.Convert, number), block)[0];
            return left == 0 ? (null, word) : (new Binary(b.Result, Arith.Shl, Mode.Proved, word, Literal(type, left, block)), null);
        }
        if (!type.IsInt || by.Sign <= 0 || !by.IsPowerOfTwo || b.Mode == Mode.Sat && b.Op == Arith.Mul) {
            return null;
        }
        var log = (int)(by.GetBitLength() - 1);
        return b.Op switch {
            Arith.Mul => (new Binary(b.Result, Arith.Shl, Mode.Proved, x, Literal(type, log, block)), null),
            Arith.Div when !type.IsSigned => (new Binary(b.Result, Arith.Shr, Mode.Proved, x, Literal(type, log, block)), null),
            Arith.Rem when !type.IsSigned => (new Binary(b.Result, Arith.And, Mode.Proved, x, Literal(type, by - 1, block)), null),
            _ => null,
        };
    }

    // ---- addresses

    /// <summary>What a sum or a product with a constant holds, where it is that modulo 2^64: a 64-bit word's, or one proved not to leave its type.</summary>
    Line? Sum(Binary b) {
        if (b.Mode != Mode.Proved && !(b.Mode == Mode.Wrap && b.Result.Type.Width == 64) || b.Op == Arith.Shl && b.Result.Type.Width != 64) {
            return null;
        }
        var (x, y) = (LineOf(b.A), LineOf(b.B));
        static Line Times(Line l, ulong by) => l with { Scale = l.Scale * by, Past = l.Past * by };
        switch (b.Op) {
            case Arith.Add or Arith.Sub: {
                if (b.Op == Arith.Sub) {
                    y = Times(y, ulong.MaxValue);
                }
                if (x.Count is null) {
                    (x, y) = (y, x);
                }
                return y.Count is null ? x with { Past = x.Past + y.Past }
                    : Class(x.Count!) == Class(y.Count) ? x with { Scale = x.Scale + y.Scale, Past = x.Past + y.Past } : null;
            }
            case Arith.Mul:
                return y.Count is null ? Times(x, y.Past) : x.Count is null ? Times(y, x.Past) : null;
            case Arith.Shl:
                return y.Count is null ? Times(x, 1UL << (int)y.Past) : null;
            default:
                return null;
        }
    }

    Line Advanced(Indexed x) {
        var (at, count) = (LineOf(x.Address), LineOf(x.Count));
        var (scale, past) = (count.Scale * (ulong)x.Stride, at.Past + count.Past * (ulong)x.Stride);
        if (count.Count is null) {
            return at with { Past = past };
        }
        if (at.Count is null) {
            return new(at.Base, count.Count, scale, past);
        }
        // A second count goes on from the address the first one gives.
        return Class(at.Count) == Class(count.Count) ? at with { Scale = at.Scale + scale, Past = past } : new(x.Address, count.Count, scale, count.Past * (ulong)x.Stride);
    }

    /// <summary>A pointer that is wanted as a value, or only as the address of loads and stores, which then take its parts.</summary>
    void Pointer(Value result, Line line, Instr written) {
        if (line.Count is not null && line.Scale == 0) {
            line = line with { Count = null };
        }
        lines[result.Name] = line;
        if (Parts(line) is var (at, past)) {
            now[result.Name] = past == 0 ? at : Number(new Offset(result, at, past), Hoisted(at))[0];
            lines[Of(result).Name] = line;
        } else {
            Number(written);
        }
    }

    /// <summary>A load's or a store's address and offset, from its address's parts.</summary>
    (Value At, int Past) Place(Value address, int offset) {
        var line = LineOf(address);
        return Parts(line with { Past = line.Past + (ulong)(long)offset }) ?? (address, offset);
    }

    /// <summary>The block that computes from these values: this one, or the one outside the loops that none of them changes in.</summary>
    int Hoisted(params Value[] from) {
        var level = from.Max(Level);
        var block = blocks.Count - 1;
        while (blocks[block].Level > level) {
            block--;
        }
        return block;
    }

    /// <summary>A line as an address some instruction takes with a displacement: a base, or a base and a count it can scale. Null where that is not so.</summary>
    (Value At, int Past)? Parts(Line line) {
        if ((long)line.Past is < -Far or > Far || line.Base is not { } from) {
            return null;
        }
        var past = (int)(long)line.Past;
        if (line.Count is not { } count || line.Scale == 0) {
            return (from, past);
        }
        if (line.Scale is not (1 or 2 or 4 or 8) && Moving(from, count, line.Scale) is { } moving) {
            return (moving, past);
        }
        if (line.Scale > int.MaxValue) {
            return null;
        }
        var by = Math.Min(8, (int)(line.Scale & (0 - line.Scale)));
        var times = (int)line.Scale / by;
        if (times > 1) {
            var type = count.Type.Width == 64 ? count.Type : PType.Of(count.Type.IsSigned ? Kind.I64 : Kind.U64);
            var at = Hoisted(count);
            if (type != count.Type) {
                count = Number(new Conversion(Fresh(type), ConvertOp.Convert, count), at)[0];
            }
            var product = new Binary(Fresh(type), Arith.Mul, Mode.Wrap, count, Literal(type, times, at));
            count = Number(Simpler(product, at)?.Instead ?? product, at)[0];
        }
        return (Number(new Indexed(Fresh(PType.Ptr), from, count, by), Hoisted(from, count))[0], past);
    }

    // ---- loops

    /// <summary>The address a loop carries for a count of its own from a base that stays, or null where it has none and may have no more.</summary>
    Value? Moving(Value from, Value count, ulong scale) {
        var level = Level(count);
        if (level == 0 || Level(from) >= level || walks[level - 1] is not { } walk || !walk.Counters.TryGetValue(count.Name, out var counter)) {
            return null;
        }
        foreach (var m in walk.Moving) {
            if (m.Scale == scale && m.Count == count.Name && m.Base == from.Name) {
                return m.At;
            }
        }
        var step = (long)(counter.Step * scale);
        if (walk.Moving.Count == Carried || step is < -Far or > Far) {
            return null;
        }
        // Where the loop begins: the same line with the counter's first value, made before the loop.
        var inner = blocks[walk.Before..];
        var deeper = walks[(level - 1)..];
        blocks.RemoveRange(walk.Before + 1, blocks.Count - walk.Before - 1);
        walks.RemoveRange(level - 1, walks.Count - level + 1);
        var start = new Line(from, counter.Start.Count, counter.Start.Scale * scale, counter.Start.Past * scale);
        var first = Parts(start);
        var at = first is not var (known, past) ? null : past == 0 ? known : Number(new Offset(Fresh(PType.Ptr), known, past), walk.Before)[0];
        blocks.AddRange(inner[1..]);
        walks.AddRange(deeper);
        if (at is null) {
            return null;
        }
        var moving = Fresh(PType.Ptr);
        levels[moving.Name] = level;
        walk.Moving.Add((from.Name, count.Name, scale, at, moving, (int)step));
        return moving;
    }

    static Seq<T> More<T>(IEnumerable<T> all, IEnumerable<T> more) => new([.. all, .. more]);

    Loop Walked(Loop l) {
        var level = Here.Level + 1;
        var walk = new Walk(blocks.Count - 1);
        var ps = l.Body.Params;
        var first = l.Index ? 1 : 0;
        if (l.Index && l.Bound > 1) {
            walk.Counters.Add(ps[0].Name, (default, 1));
        }
        var inits = l.Inits.Select(Of).ToArray();
        var next = (Next)l.Body.Body[^1];
        for (var k = 0; k < inits.Length; k++) {
            // The body's own sum of the parameter and a constant is where it steps.
            if (l.Bound > 1 && Word(ps[first + k].Type) && Step(l.Body, ps[first + k], next.Values[k]) is { } step) {
                walk.Counters.Add(ps[first + k].Name, (LineOf(inits[k]), step));
            }
        }
        walks.Add(walk);
        var known = facts.Count;
        Turning(l, inits);
        var body = Make(l.Body, level);
        facts.RemoveRange(known, facts.Count - known);
        if (l.Ends && ((Next)body.Body[^1]) is { While: { } goes } last && Always(goes, body)) {
            // It is proved to end, and never would: no run comes here, since what the branches around it say cannot all hold.
            body = body with { Body = More(body.Body.Take(body.Body.Count - 1), [last with { While = Literal(PType.Bool, 0, blocks.Count - 1) }]) };
        }
        walks.RemoveAt(walks.Count - 1);
        if (walk.Moving.Count == 0) {
            return l with { Inits = inits, Body = body };
        }
        // Each moves once in a turn, after everything that reads it; what it ends as, nothing reads.
        var end = (Next)body.Body[^1];
        var moves = walk.Moving.Select(m => new Offset(Fresh(PType.Ptr), m.At, m.Step)).ToArray();
        return new Loop(More(l.Results, walk.Moving.Select(_ => Fresh(PType.Ptr))), l.Index, l.Bound, More(inits, walk.Moving.Select(m => m.Start)),
            new Region(More(ps, walk.Moving.Select(m => m.At)), More(body.Body.Take(body.Body.Count - 1), moves.Append<Instr>(end with { Values = More(end.Values, moves.Select(m => m.Result)) }))), l.Ends);
    }

    /// <summary>Whether a condition holds on every way through the region that gives it.</summary>
    bool Always(Value condition, Region r) => Constant(condition) is { } known ? !known.IsZero
        : r.Body.OfType<If>().FirstOrDefault(i => i.Results.Contains(condition)) is { Else: { } other } x && x.Results.ToList().IndexOf(condition) is var k
            && Always(((Yield)x.Then.Body[^1]).Values[k], x.Then) && Always(((Yield)other.Body[^1]).Values[k], other);

    /// <summary>What a turn adds to a parameter, as a constant modulo 2^64, when its next value is the body's own sum of the two.</summary>
    ulong? Step(Region body, Value p, Value next) {
        if (body.Body.FirstOrDefault(i => i.Defines.Any(d => d.Name == next.Name)) is not Binary { Op: Arith.Add or Arith.Sub, Mode: not Mode.Sat } b
            || b.Mode == Mode.Wrap && p.Type.Width != 64 || b.A.Name != p.Name) {
            return null;
        }
        var by = body.Body.FirstOrDefault(i => i is Const c && c.Result.Name == b.B.Name) is Const own ? Literals.Value(own.Result.Type, own.Lanes[0]) : Constant(Of(b.B));
        return by is not { } c ? null : (ulong)((b.Op == Arith.Sub ? -c : c) & ulong.MaxValue);
    }
}

/// <summary>
/// Removes what nothing reads, in one walk from the end: an instruction that only gives results, such as the load of a field a tick never
/// reads, an arm's result, and a value a loop carries only for itself.
/// </summary>
public static class Optimizer {
    public static Module Run(Module m) => m with { Functions = m.Functions.Select(Clean).ToArray() };
    public static Function Clean(Function f) => f with { Body = Of(f.Body, new(StringComparer.Ordinal)) };

    static Region Of(Region r, HashSet<string> used) {
        var kept = new List<Instr>();
        for (var k = r.Body.Count - 1; k >= 0; k--) {
            var i = r.Body[k];
            if (Pure(i) && !i.Defines.Any(d => used.Contains(d.Name))) {
                continue;
            }
            switch (i) {
                case If x: {
                    var results = Wanted(x.Results, used);
                    // An arm reads nothing the other makes, so one set serves both.
                    var other = x.Else is null ? null : Of(Ending(x.Else, results), used);
                    var then = Of(Ending(x.Then, results), used);
                    i = x with { Results = Pick(x.Results, results), Then = then, Else = other is not null && results.Length == 0 && other.Body.Count == 1 ? null : other };
                    break;
                }
                case Loop l:
                    i = Of(l, used);
                    break;
            }
            foreach (var u in i.Uses) {
                used.Add(u.Name);
            }
            kept.Add(i);
        }
        kept.Reverse();
        return r with { Body = kept.ToArray() };
    }

    static Loop Of(Loop l, HashSet<string> used) {
        var first = l.Index ? 1 : 0;
        var wanted = Wanted(l.Results, used).ToHashSet();
        while (true) {
            // What a carried value's next one needs counts only once something else reads the value; then the body is read again.
            var inside = new HashSet<string>(used, StringComparer.Ordinal);
            var order = wanted.Order().ToArray();
            var ps = l.Body.Params;
            var body = Of(new Region(new Seq<Value>([.. ps.Take(first), .. order.Select(k => ps[first + k])]), Ending(l.Body, order).Body), inside);
            var more = Enumerable.Range(0, l.Inits.Count).Where(k => !wanted.Contains(k) && inside.Contains(ps[first + k].Name)).ToList();
            if (more.Count == 0) {
                used.UnionWith(inside);
                return l with { Results = Pick(l.Results, order), Inits = Pick(l.Inits, order), Body = body };
            }
            wanted.UnionWith(more);
        }
    }

    static int[] Wanted(Seq<Value> results, HashSet<string> used) => [.. Enumerable.Range(0, results.Count).Where(k => used.Contains(results[k].Name))];
    static Seq<Value> Pick(Seq<Value> all, int[] which) => which.Length == all.Count ? all : which.Select(k => all[k]).ToArray();

    /// <summary>A region whose terminator gives only these of its values.</summary>
    static Region Ending(Region r, int[] which) => r with {
        Body = new Seq<Instr>([.. r.Body.Take(r.Body.Count - 1), r.Body[^1] switch { Yield y => new Yield(Pick(y.Values, which)), Next n => n with { Values = Pick(n.Values, which) }, var other => other }]),
    };

    /// <summary>An instruction whose only effect is its results; an atomic's is also its write and its order. A proved division cannot trap.</summary>
    static bool Pure(Instr i) => !i.IsTerminator && i is not (Pir.Store or Atomic or Pir.Call or CallPointer or Discard or Pir.Fault) && i.Regions.All(r => r.Body.All(x => x.IsTerminator || Pure(x)));
}
