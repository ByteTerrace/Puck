using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Performs dominator-based global value numbering, range propagation, algebraic simplification, address canonicalization,
/// and loop strength reduction on PIR before instruction selection.
/// </summary>
/// <remarks>
/// The back end runs this pass right before selection, so cost budgets measure the pre-pass IR.
/// <list type="bullet">
/// <item>Value numbering down the dominator tree (Briggs, Cooper, and Simpson, <i>Value Numbering</i>, SP&amp;E 1997): in structured SSA,
/// enclosing regions dominate inner ones, so scope tables mirror open regions. Loads are never numbered because another thread may write
/// between them (spec/pir.md §3.4).</item>
/// <item>Integer range tracking combines checker proofs, conversions, masks, and constants to fold comparisons and simplify inlined code.</item>
/// <item>Branch conditions substitute as boolean constants inside their <c>if</c> arms, folding nested identical checks.</item>
/// <item>Addresses canonicalize to <c>Base + Count * Scale + Past</c> mod 2^64, absorbing 32-bit sums only when proved non-wrapping.</item>
/// <item>Loop induction variables scaled by non-addressing strides become loop-carried pointers (strength reduction: Cocke and Kennedy,
/// <i>An Algorithm for Reduction of Operator Strength</i>, CACM 1977).</item>
/// </list>
/// </remarks>
public sealed partial class Values {
    /// <summary>Maximum pointers introduced per loop by strength reduction. Each adds a live value for the allocator.</summary>
    const int Carried = 3;
    /// <summary>Maximum constant offset folded into a base address, leaving headroom inside a signed 32-bit displacement for later adjustments.</summary>
    const long Far = 1 << 30;

    /// <summary>Affine address or integer expression representing <c>Base + Count × Scale + Past</c> modulo 2^64.</summary>
    readonly record struct Line(Value? Base, Value? Count, ulong Scale, ulong Past);

    /// <summary>Canonical value-numbering key over congruence classes; equal keys produce equal results.</summary>
    readonly record struct Key(string Op, PType Type, string A = "", string B = "", string C = "", long Detail = 0);

    /// <summary>Open region scope holding loop nesting depth, emitted instructions, and visible value-number entries.</summary>
    sealed class Block(int level) {
        public int Level { get; } = level;
        public List<Instr> Made { get; } = [];
        public Dictionary<Key, Value[]> Known { get; } = [];
    }

    /// <summary>Active loop metadata: preheader block index, constant-step induction variables, and strength-reduced pointers.</summary>
    sealed class Walk(int before) {
        public int Before { get; } = before;
        public Dictionary<string, (Line Start, ulong Step)> Counters { get; } = new(StringComparer.Ordinal);
        public List<(string Base, string Count, ulong Scale, Value Start, Value At, int Step)> Moving { get; } = [];
    }

    readonly Module module;
    readonly List<Block> blocks = [];
    /// <summary>Enclosing loops ordered outermost-first (nesting level <c>n</c> is at index <c>n - 1</c>).</summary>
    readonly List<Walk> walks = [];
    readonly Dictionary<string, Value> now = new(StringComparer.Ordinal);
    /// <summary>Congruence-class representative for proved or widened values that share a register.</summary>
    readonly Dictionary<string, string> classes = new(StringComparer.Ordinal);
    readonly Dictionary<string, Line> lines = new(StringComparer.Ordinal);
    readonly Dictionary<string, BigInteger> constants = new(StringComparer.Ordinal);
    readonly Dictionary<string, Select> choices = new(StringComparer.Ordinal);
    /// <summary>Defining comparisons, masks, shifts, and conversions inspected by peephole simplifications.</summary>
    readonly Dictionary<string, Instr> makers = new(StringComparer.Ordinal);
    /// <summary>Tracked integer ranges strictly narrower than the value's type.</summary>
    readonly Dictionary<string, Range> within = new(StringComparer.Ordinal);
    /// <summary>Base operand and constant mask for each bitwise AND tracked for <c>x - (x &amp; mask)</c> folding.</summary>
    readonly Dictionary<string, (Value Of, BigInteger By)> masks = new(StringComparer.Ordinal);
    readonly Dictionary<string, (Value Of, int By)> shifts = new(StringComparer.Ordinal);
    /// <summary>Loop nesting depth where each value is defined (0 for function parameters).</summary>
    readonly Dictionary<string, int> levels = new(StringComparer.Ordinal);
    /// <summary>Boolean constant substitutions for conditions known inside the current <c>if</c> branch.</summary>
    readonly Dictionary<string, Value> answers = new(StringComparer.Ordinal);
    int fresh;

    Values(Module module) => this.module = module;

    /// <summary>Whether an <c>offset</c> that says what its result holds stays, where it stands: it says so only of a way that gets there.</summary>
    bool told;

    /// <param name="told">Whether what an <c>offset</c> says of its result is still asked for. Else no such <c>offset</c> is left.</param>
    public static Function Run(Module module, Function f, bool told = false) {
        var v = new Values(module) { told = told };
        return Optimizer.Clean(f with { Body = v.Make(f.Body, 0) });
    }

    // ---- what is known of a value

    Block Here => blocks[^1];
    Value Of(Value v) => now.GetValueOrDefault(v.Name, v) is var made && answers.TryGetValue(made.Name, out var answer) ? answer : made;
    string Class(Value v) => classes.GetValueOrDefault(v.Name, v.Name);
    BigInteger? Constant(Value v) => constants.TryGetValue(v.Name, out var c) ? c : null;
    int Level(Value v) => levels.GetValueOrDefault(v.Name);

    /// <summary>Returns whether <paramref name="t"/> is a scalar integer fitting in one 64-bit register.</summary>
    static bool Word(PType t) => t is { IsVector: false, IsInt: true, Width: <= 64 };

    Line LineOf(Value v) => lines.TryGetValue(v.Name, out var line) ? line
        : v.Type.Kind == Kind.Ptr ? new(v, null, 0, 0)
        : Constant(v) is { } c ? new(null, null, 0, (ulong)(c & ulong.MaxValue)) : new(null, v, 1, 0);

    Value Fresh(PType type) => new($"~{fresh++}", type);

    Value Literal(PType type, BigInteger v, int block) => Number(new Const(Fresh(type), new[] { Literals.Bits(type, v) }), block)[0];

    // ---- regions

    /// <summary>Lowers an <c>if</c> branch with <paramref name="condition"/> assumed equal to <paramref name="holds"/>.</summary>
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
            case Offset { Holds.Bytes: > 0 } when told:
                Put(next);
                return;
            case Offset o:
                var held = LineOf(o.Address);
                Pointer(o.Result, held with { Past = held.Past + (ulong)(long)o.Bytes }, o with { Holds = default });
                return;
            case Indexed x:
                Pointer(x.Result, Advanced(x), next);
                return;
            case Prove p:
                classes[p.Result.Name] = Class(p.A);
                lines[p.Result.Name] = LineOf(p.A);
                break;
            case Conversion { Op: ConvertOp.Convert } c when Word(c.A.Type) && Word(c.Result.Type):
                // Scalar integers up to 64 bits are already extended to register width, so widening preserves the value number.
                if (c.A.Type == c.Result.Type) {
                    now[c.Result.Name] = c.A;
                    return;
                }
                classes[c.Result.Name] = Class(c.A);
                lines[c.Result.Name] = LineOf(c.A);
                break;
            case Conversion { Op: ConvertOp.Wrap } c when Word(c.A.Type) && Word(c.Result.Type) && In(c.A).Within(Full(c.Result.Type)):
                // A wrap that loses nothing keeps the value and its register bits, as a widening does.
                classes[c.Result.Name] = Class(c.A);
                lines[c.Result.Name] = LineOf(c.A);
                break;
            case Conversion { Op: ConvertOp.Wrap } c when Word(c.A.Type) && Word(c.Result.Type) && c.Result.Type.Width == 64:
                lines[c.Result.Name] = LineOf(c.A);  // Same register bits, though not the same value number.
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
                // Symbol addresses are function-invariant; hoist to entry block so loop-carried addresses can reference them.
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
        if (next is Binary { Op: Arith.Shr } shift && Word(shift.Result.Type) && Constant(shift.B) is { } places) {
            shifts[shift.Result.Name] = (shift.A, (int)places);
        }
        var range = next.Defines.FirstOrDefault() is { } result && Word(result.Type) ? Followed(next) : null;
        if (Number(next) is [var own, ..] && Word(own.Type)) {
            // A reused value number was proved under its defining scope's range, which may not hold here.
            Lies(own, own == next.Defines.First() ? range ?? Full(own.Type) : In(own).Join(range ?? Full(own.Type)));
        }
    }

    // ---- integer ranges

    static readonly Dictionary<Kind, Range> Fulls = Enum.GetValues<Kind>().Where(k => Word(PType.Of(k))).ToDictionary(k => k, k => Range.Of(PType.Of(k)));
    static Range Full(PType t) => Fulls[t.Kind];

    Range In(Value v) => Constant(v) is { } c ? Range.Exactly(c) : within.TryGetValue(v.Name, out var r) ? r : Full(v.Type);
    bool IsKnown(Value v) => constants.ContainsKey(v.Name) || within.ContainsKey(v.Name);

    void Lies(Value v, Range r) {
        var full = Full(v.Type);
        // Empty ranges mark unreachable code; drop tracking when nothing tighter than the type remains.
        if (r.IsEmpty || full.Within(r) && !r.NotZero) {
            within.Remove(v.Name);
        } else {
            within[v.Name] = r.Meet(full);
        }
    }

    /// <summary>Returns an inferred range for the result of <paramref name="i"/>, or <see langword="null"/> if none is inferred.</summary>
    Range? Followed(Instr i) {
        switch (i) {
            case Prove p:
                return In(p.A).Meet(new(p.Low, p.High, p.NotZero));
            case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap } c when Word(c.A.Type):
                return In(c.A) is var from && from.Within(Full(c.Result.Type)) ? from : null;
            case Deposit d when Constant(d.Mask) is { } mask && mask.Sign >= 0:
                // An extract has one bit for each bit of its mask, and a deposit has no bit outside its mask.
                return new(0, d.Extracts ? (BigInteger.One << (int)BigInteger.PopCount(mask)) - 1 : mask, false);
            case Select s:
                return IsKnown(s.A) && IsKnown(s.B) ? In(s.A).Join(In(s.B)) : null;
            case Binary b when Word(b.A.Type) && Word(b.B.Type) && (IsKnown(b.A) || IsKnown(b.B)): {
                var (all, full) = (Range.Arith(b.Op, In(b.A), In(b.B)), Full(b.Result.Type));
                return all.Within(full) ? all : b.Mode switch { Mode.Proved => all.Meet(full), Mode.Sat => all.Saturate(full), Mode.Wrap => null };
            }
            default:
                return null;
        }
    }

    /// <summary>Returns the constant outcome of <paramref name="c"/> when inferred operand ranges decide it, or <see langword="null"/>.</summary>
    bool? Settled(Compare c) {
        if (!Word(c.A.Type) || !Word(c.B.Type) || !IsKnown(c.A) && !IsKnown(c.B)) {
            return null;
        }
        var (a, b) = (In(c.A), In(c.B));
        bool? Less(Range x, Range y, int by) => x.High + by <= y.Low ? true : x.Low + by > y.High ? false : null;
        return c.Op switch {
            Cmp.Lt => Less(a, b, 1), Cmp.Le => Less(a, b, 0), Cmp.Gt => Less(b, a, 1), Cmp.Ge => Less(b, a, 0),
            Cmp.Eq or Cmp.Ne => a.High < b.Low || b.High < a.Low || a.ExcludesZero && b is { Low.IsZero: true, High.IsZero: true } || b.ExcludesZero && a is { Low.IsZero: true, High.IsZero: true } ? c.Op == Cmp.Ne : null,
        };
    }

    /// <summary>Rewrites unsigned <c>x - (x &amp; mask)</c> as <c>x &amp; ~mask</c> and folds redundant <c>min</c>/<c>max</c> operations using inferred ranges.</summary>
    (Instr? Instead, Value? Value)? Settled(Binary b) {
        if (!Word(b.Result.Type) || !Word(b.A.Type) || !Word(b.B.Type)) {
            return null;
        }
        if (b.Op == Arith.Sub && b.Mode != Mode.Sat && masks.TryGetValue(b.B.Name, out var mask) && Class(mask.Of) == Class(b.A) && !b.Result.Type.IsSigned
            && mask.By <= int.MaxValue) {  // Keeps the inverted mask inside a signed 32-bit immediate.
            return (new Binary(b.Result, Arith.And, Mode.Proved, b.A, Literal(b.Result.Type, Full(b.Result.Type).High - mask.By, blocks.Count - 1)), null);
        }
        if (b.Op is not (Arith.Min or Arith.Max) || !IsKnown(b.A) && !IsKnown(b.B)) {
            return null;
        }
        var (x, y) = (In(b.A), In(b.B));
        return b.Op switch {
            Arith.Min when x.High <= y.Low => (null, b.A), Arith.Min when y.High <= x.Low => (null, b.B),
            Arith.Max when x.Low >= y.High => (null, b.A), Arith.Max when y.Low >= x.High => (null, b.B),
            Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => null,
        };
    }

    /// <summary>Appends an instruction to the current region without value numbering.</summary>
    void Put(Instr i) {
        foreach (var d in i.Defines) {
            levels[d.Name] = Here.Level;
        }
        Here.Made.Add(i);
    }

    // ---- one value for equal expressions

    Value[] Number(Instr i) => Number(i, blocks.Count - 1);

    /// <summary>Returns the values of a matching visible expression, or emits <paramref name="i"/> in <paramref name="block"/> and records its key.</summary>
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

    /// <summary>Tests for an expression without side effects or mutable reads. Moving it must preserve its operand and range proofs.</summary>
    public static bool IsExpression(Instr i) => i is Const or Binary or Unary or MultiplyWide or MatchLanes or BlendLanes or GatherLanes or Checksum or Deposit or Carry or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert or Lookup or AddressOf or Offset or Indexed;

    /// <summary>Returns a key for supported expressions and pure calls with results, or <see langword="null"/> otherwise.</summary>
    Key? KeyOf(Instr i) {
        switch (i) {
            case Const c: return new("const", c.Result.Type, string.Join(' ', c.Lanes));
            case Binary b: {
                var (x, y) = (Class(b.A), Class(b.B));
                var swaps = !b.Result.Type.IsFloat && b.Op is Arith.Add or Arith.Mul or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor;
                if (swaps && b.A.Type == b.B.Type && string.CompareOrdinal(x, y) > 0) {
                    (x, y) = (y, x);
                }
                // Proved integer arithmetic shares wrapped results; default fixed-point arithmetic saturates.
                return new("binary", b.Result.Type, x, y, b.A.Type.IsVector == b.B.Type.IsVector ? "" : b.A.Type.IsVector ? "a" : "b", (int)b.Op | (b.Mode == Mode.Sat || b.Result.Type.IsFixed && b.Mode != Mode.Wrap ? 256 : 0));
            }
            case Unary u: return new("unary", u.Result.Type, Class(u.A), Detail: (int)u.Op);
            case MultiplyWide m: {
                var (x, y) = string.CompareOrdinal(Class(m.A), Class(m.B)) > 0 ? (m.B, m.A) : (m.A, m.B);
                return new(m.Carryless ? "clear" : "wide", m.Result.Type, Class(x), Class(y));
            }
            case MatchLanes m: return new("lanes.eq", m.Result.Type, Class(m.A), Class(m.B));
            case BlendLanes b: return new("lanes.blend", b.Result.Type, Class(b.Mask), Class(b.A), Class(b.B));
            case GatherLanes g: return new("lanes.gather", g.Result.Type, Class(g.A), Detail: (int)g.How);
            case Checksum c: return new("crc32", c.Result.Type, Class(c.State), Class(c.Word));
            case Deposit d: return new(d.Extracts ? "bits.extract" : "bits.deposit", d.Result.Type, Class(d.Bits), Class(d.Mask));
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
            // The inlined `sin` and `cos` wrappers can share an identical pure call to `sincos`.
            case Call c when c.Results.Count > 0 && module.Functions.FirstOrDefault(f => f.Name == c.Callee)?.Effect == Effect.Pure:
                return new("call", c.Results[0].Type, c.Callee, string.Join(' ', c.Args.Select(Class)));
            default: return null;
        }
    }

    /// <summary>Simplifies <c>(if c then a else b) == k</c> to <c>c</c> or <c>!c</c> when constants <c>a</c> and <c>b</c> differ with respect to <c>k</c>.</summary>
    (Instr? Instead, Value? Value)? Chosen(Compare c) {
        if (c.Op is not (Cmp.Eq or Cmp.Ne) || Constant(c.B) is not { } by || !choices.TryGetValue(c.A.Name, out var s) || Constant(s.A) is not { } a || Constant(s.B) is not { } b || (a == by) == (b == by)) {
            return null;
        }
        return a == by == (c.Op == Cmp.Eq) ? (null, s.Cond) : (new Unary(c.Result, UnaryOp.Not, s.Cond), null);
    }

    /// <summary>Returns the operand and accepted raw range for an ordered comparison against a constant, or <see langword="null"/> otherwise.</summary>
    (Value X, Range Lets)? Lets(Value condition) {
        if (makers.GetValueOrDefault(condition.Name) is not Compare c || c.A.Type is not { IsVector: false } t || !(Word(t) || t.Kind is Kind.Fixed64 or Kind.Unit64)) {
            return null;
        }
        var all = Word(t) ? Range.Of(t) : new(long.MinValue, long.MaxValue);
        var (x, op, by) = Constant(c.B) is { } right ? (c.A, c.Op, right) : Constant(c.A) is { } left ? (c.B, c.Op.Mirrored, left) : default;
        if (x == default) {
            return null;
        }
        return op switch {
            Cmp.Lt => (x, new(all.Low, by - 1)),
            Cmp.Le => (x, new(all.Low, by)),
            Cmp.Gt => (x, new(by + 1, all.High)),
            Cmp.Ge => (x, new(by, all.High)),
            Cmp.Eq or Cmp.Ne => null,
        };
    }

    /// <summary>Tests the inclusive interval with unsigned <c>(x - lo) &lt;= (hi - lo)</c> and its complement with <c>&gt;</c>.</summary>
    (Instr? Instead, Value? Value)? Between(Binary b) {
        if (b.Op is not (Arith.And or Arith.Or) || Lets(b.A) is not var (x, p) || Lets(b.B) is not var (y, q) || Class(x) != Class(y) || x.Type != y.Type) {
            return null;
        }
        var all = Word(x.Type) ? Range.Of(x.Type) : new(long.MinValue, long.MaxValue);
        if (b.Op == Arith.Or) {
            // Complement both outside ranges so their intersection is the excluded interval.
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

    /// <summary>Removes <c>clamp</c> bounds that reach or exceed the ends of the result integer type.</summary>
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

    /// <summary>Rewrites <c>x | (x &lt;&lt; k)</c> (<c>k</c> in 1..=3) as <c>x * (1 + 2^k)</c> when the mask guarantees disjoint bits, matching <c>lea</c>.</summary>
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

    /// <summary>Returns the &lt;=32-bit integer underlying a raw-bit <c>fixed64</c> conversion, or <see langword="null"/> otherwise.</summary>
    Value? Whole(Value raw) => makers.GetValueOrDefault(raw.Name) is Conversion { Op: ConvertOp.Raw, A: { Type: { Kind: Kind.Fixed64, IsVector: false } } of }
        && makers.GetValueOrDefault(of.Name) is Conversion { Op: ConvertOp.Convert, A: { Type: { IsInt: true, IsVector: false, Width: <= 32 } } number } ? number : null;

    /// <summary>Applies algebraic identities and strength reductions for binary operations with a constant operand.</summary>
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
            // Adding or subtracting zero and multiplying or dividing by one preserve every fixed-point value, including the unit64 minimum.
            var same = x.Type == type && b.A.Type == b.B.Type;
            return same && (by.IsZero && b.Op is Arith.Add or Arith.Sub || by == BigInteger.One << Fixed.Bits(type.Kind) && b.Op is Arith.Mul or Arith.Div) ? (null, x)
                : by.IsZero && b.Op == Arith.Mul ? (null, Literal(type, 0, block)) : null;
        }
        if (by.IsZero && b.Op is Arith.Add or Arith.Sub or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
            || by.IsOne && b.Op is Arith.Mul or Arith.Div
            || b.Op == Arith.And && by == (type.IsSigned ? BigInteger.MinusOne : type.IsInt ? (BigInteger.One << type.Width) - 1 : BigInteger.One)) {
            return (null, x);
        }
        if (b.Op == Arith.And && masks.TryGetValue(x.Name, out var first)) {
            // Two masks in a row are one.
            var both = first.By & by;
            return both == first.By ? (null, x) : (new Binary(b.Result, Arith.And, Mode.Proved, first.Of, Literal(type, both, block)), null);
        }
        if (b.Op == Arith.And && Word(type) && In(x) is { Low.Sign: >= 0 } held && ((BigInteger.One << (int)held.High.GetBitLength()) - 1 & ~by).IsZero) {
            // The mask keeps every bit that the value can have.
            return (null, x);
        }
        if (b.Op == Arith.Shr && shifts.TryGetValue(x.Name, out var before) && before.Of.Type == type) {
            // Two shifts in a row are one.
            var places = before.By + (int)by;
            return places < type.Width ? (new Binary(b.Result, Arith.Shr, b.Mode, before.Of, Literal(type, places, block)), null)
                : !type.IsSigned ? (null, Literal(type, 0, block)) : null;
        }
        if (b.Op == Arith.Rem && type is { IsInt: true, Width: <= 64 } && !by.IsZero && (type.IsSigned || !by.IsPowerOfTwo)) {
            // Share the quotient with a division of the same operands, as in decimal output.
            var q = Number(new Binary(Fresh(type), Arith.Div, Mode.Proved, x, b.B), block)[0];
            var product = Number(new Binary(Fresh(type), Arith.Mul, Mode.Proved, q, b.B), block)[0];
            return (new Binary(b.Result, Arith.Sub, Mode.Proved, x, product), null);
        }
        if (b.Op == Arith.Shr && Whole(x) is { } number && by.Sign > 0 && by <= Fixed.Bits(Kind.Fixed64)) {
            // A fixed64 widened from a <=32-bit integer shifted right becomes a left shift of that integer.
            var left = Fixed.Bits(Kind.Fixed64) - (int)by;
            var word = Number(new Conversion(Fresh(type), ConvertOp.Convert, number), block)[0];
            // At most 32 bits move up by less than 16, so the 64-bit word loses none.
            return left == 0 ? (null, word) : (new Binary(b.Result, Arith.Shl, Mode.Proved, word, Literal(type, left, block)), null);
        }
        if (!type.IsInt || by.Sign <= 0 || !by.IsPowerOfTwo || b.Mode == Mode.Sat && b.Op == Arith.Mul) {
            return null;
        }
        var log = (int)(by.GetBitLength() - 1);
        return b.Op switch {
            Arith.Mul => (new Binary(b.Result, Arith.Shl, b.Mode, x, Literal(type, log, block)), null),
            Arith.Div when !type.IsSigned => (new Binary(b.Result, Arith.Shr, Mode.Proved, x, Literal(type, log, block)), null),
            Arith.Rem when !type.IsSigned => (new Binary(b.Result, Arith.And, Mode.Proved, x, Literal(type, by - 1, block)), null),
            Arith.Add or Arith.Sub or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => null,
        };
    }

    // ---- addresses

    /// <summary>Returns the affine <see cref="Line"/> for a 64-bit or proved non-wrapping integer expression, or <see langword="null"/>.</summary>
    Line? Sum(Binary b) {
        if (b.Mode != Mode.Proved && !(b.Mode == Mode.Wrap && b.Result.Type.Width == 64)) {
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
            case Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shr or Arith.Rotl or Arith.Rotr:
                return null;
            default:
                throw new UnreachableException($"`{b.Op}` has no arm");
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
        // With two distinct indices, materialize the first address as the new base.
        return Class(at.Count) == Class(count.Count) ? at with { Scale = at.Scale + scale, Past = past } : new(x.Address, count.Count, scale, count.Past * (ulong)x.Stride);
    }

    /// <summary>Records <paramref name="line"/> for <paramref name="result"/>, replacing it with a hoisted offset when encodable or emitting <paramref name="written"/> otherwise.</summary>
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

    /// <summary>Decomposes an address plus byte offset into an encodable base and displacement, falling back to the original pair.</summary>
    (Value At, int Past) Place(Value address, int offset) {
        var line = LineOf(address);
        return Parts(line with { Past = line.Past + (ulong)(long)offset }) ?? (address, offset);
    }

    /// <summary>Finds the nearest block outside loops deeper than the deepest operand definition.</summary>
    int Hoisted(params Value[] from) {
        var level = from.Max(Level);
        var block = blocks.Count - 1;
        while (blocks[block].Level > level) {
            block--;
        }
        return block;
    }

    /// <summary>Converts <paramref name="line"/> to a base/scaled-index operand and signed displacement, or <see langword="null"/> if unencodable.</summary>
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

    /// <summary>Reuses or creates a carried pointer for an invariant base and constant-step counter, or returns <see langword="null"/> if the start, step, or pointer count prevents it.</summary>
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
        // Emit the pointer's initial address in the loop's preheader block.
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
            // Detect induction variables updated directly by adding or subtracting a constant.
            if (l.Bound > 1 && Word(ps[first + k].Type) && Step(l.Body, ps[first + k], next.Values[k]) is { } step) {
                walk.Counters.Add(ps[first + k].Name, (LineOf(inits[k]), step));
            }
        }
        walks.Add(walk);
        var known = facts.Count;
        Turning(l, inits);
        var body = Make(l.Body, level);
        facts.RemoveRange(known, facts.Count - known);
        if (l.Ends && l.Bound != 0 && ((Next)body.Body[^1]) is { While: { } goes } last && Always(goes, body)) {
            // Loop is proved to terminate but its guard is always true: enclosing branch facts are contradictory (dead path).
            // An unbounded loop carries `ends` without that proof (every node loop must), so its guard may stay true forever.
            body = body with { Body = More(body.Body.Take(body.Body.Count - 1), [last with { While = Literal(PType.Bool, 0, blocks.Count - 1) }]) };
        }
        walks.RemoveAt(walks.Count - 1);
        if (walk.Moving.Count == 0) {
            return l with { Inits = inits, Body = body };
        }
        // Advance each pointer after its last use in the iteration. The final update is never dereferenced.
        var end = (Next)body.Body[^1];
        var moves = walk.Moving.Select(m => new Offset(Fresh(PType.Ptr), m.At, m.Step)).ToArray();
        return new Loop(More(l.Results, walk.Moving.Select(_ => Fresh(PType.Ptr))), l.Index, l.Bound, More(inits, walk.Moving.Select(m => m.Start)),
            new Region(More(ps, walk.Moving.Select(m => m.At)), More(body.Body.Take(body.Body.Count - 1), moves.Append<Instr>(end with { Values = More(end.Values, moves.Select(m => m.Result)) }))), l.Ends) with { Usual = l.Usual };
    }

    /// <summary>Returns whether <paramref name="condition"/> evaluates to <see langword="true"/> on every branch path yielding it in <paramref name="r"/>.</summary>
    bool Always(Value condition, Region r) => Constant(condition) is { } known ? !known.IsZero
        : r.Body.OfType<If>().FirstOrDefault(i => i.Results.Contains(condition)) is { Else: { } other } x && x.Results.ToList().IndexOf(condition) is var k
            && Always(((Yield)x.Then.Body[^1]).Values[k], x.Then) && Always(((Yield)other.Body[^1]).Values[k], other);

    /// <summary>Returns the constant per-iteration delta modulo 2^64 when <paramref name="next"/> is <c>p + c</c> or <c>p - c</c>, or <see langword="null"/>.</summary>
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
/// Removes unused results and side-effect-free instructions by walking backward, revisiting loop bodies until the live carried values stabilize.
/// </summary>
public static class Optimizer {
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Function, Function> cleaned = [];
    /// <summary>Cleans every function, once for each object: a session keeps the function that it lowered from a body.</summary>
    public static Module Run(Module m) => m with { Functions = m.Functions.Select(f => cleaned.GetValue(f, Clean)).ToArray() };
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
                    // Sibling branches cannot read each other's definitions, so one live set serves both.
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
            // A carried value's update expression is live only once the value itself becomes live; iterate to a fixed point.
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

    /// <summary>Returns <paramref name="r"/> with its terminator trimmed to the result indices in <paramref name="which"/>.</summary>
    static Region Ending(Region r, int[] which) => r with {
        Body = new Seq<Instr>([.. r.Body.Take(r.Body.Count - 1), r.Body[^1] switch { Yield y => new Yield(Pick(y.Values, which)), Next n => n with { Values = Pick(n.Values, which) }, var other => other }]),
    };

    /// <summary>
    /// Returns whether <paramref name="i"/> can be removed when nothing reads its results: it writes nothing, cannot fault, and is sure to end.
    /// Atomics order memory, and proved divisions cannot trap. A loop without a bound may run for ever, which its caller can observe
    /// by never getting its turn, so it stays even when its results are unused.
    /// </summary>
    static bool Pure(Instr i) => !i.IsTerminator && i is not (Pir.Store or Atomic or Pir.Call or CallPointer or Pir.Split or Discard or Pir.Fault or Loop { Bound: 0 }) && i.Regions.All(r => r.Body.All(x => x.IsTerminator || Pure(x)));
}
