using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Puck.Compiler.X64;

public enum Gpr : byte { Rax, Rcx, Rdx, Rbx, Rsp, Rbp, Rsi, Rdi, R8, R9, R10, R11, R12, R13, R14, R15 }
public enum Xmm : byte { X0, X1, X2, X3, X4, X5, X6, X7, X8, X9, X10, X11, X12, X13, X14, X15 }

/// <summary>The family of <c>add</c> in the order of the table of instructions (<c>src/compiler/instructions.puck</c>), as the next ones are in theirs.</summary>
public enum Alu : byte { Add, Or, Adc, Sbb, And, Sub, Xor, Cmp }
public enum Shift : byte { Left = 4, Right = 5, ArithmeticRight = 7 }
/// <summary>x86 condition codes, numbered by their encoding.</summary>
public enum Cc : byte { Overflow, NoOverflow, Below, AboveEqual, Equal, NotEqual, BelowEqual, Above, Sign, NoSign, Parity, NoParity, Less, GreaterEqual, LessEqual, Greater }
public enum Sse : byte { Add, Mul, Sub = 4, Min, Div, Max }

/// <summary>Target section category for a RIP-relative relocation resolved by the linker.</summary>
public enum SymbolKind : byte { Function, Table, Import, Cell }
public readonly record struct Symbol(SymbolKind Kind, string Name);

/// <summary>
/// Memory operand <c>[base + index × scale + disp]</c>, or a RIP-relative reference <c>disp</c> bytes past <see cref="Symbol"/>.
/// Absolute addressing is omitted so generated code remains position-independent (spec/image.md §3).
/// </summary>
public readonly record struct Mem(Gpr Base, int Disp, Gpr? Index = null, byte Scale = 1, Symbol? Symbol = null) {
    public static Mem Of(Symbol s) => new(Gpr.Rax, 0, null, 1, s);
}

/// <summary>Signed 32-bit RIP-relative relocation patched after layout: written at <see cref="At"/>, relative to <see cref="Next"/>, targeting <see cref="Target"/> + <see cref="Past"/>.</summary>
public readonly record struct Fixup(int At, int Next, Symbol Target, int Past = 0);

public readonly record struct Label(int Id);

/// <summary>An operand of an instruction: a register, memory or a number.</summary>
public readonly record struct Arg(byte At, Mem Memory = default, long Number = 0) {
    internal const byte InMemory = 32, IsNumber = 33;
    public static implicit operator Arg(Gpr r) => new((byte)r);
    public static implicit operator Arg(Xmm r) => new((byte)(16 + (int)r));
    public static implicit operator Arg(Mem m) => new(InMemory, m);
    public static implicit operator Arg(long n) => new(IsNumber, default, n);
}

/// <summary>
/// The instructions of a function in their order, by the names in the table of instructions, and its labels. <see cref="Finish"/> has
/// <c>src/compiler/assembler.puck</c> make the machine code of them.
/// </summary>
public sealed unsafe class Assembler {
    /// <summary><c>Assembler.Note</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Note {
        public long Number;
        public int Disp;
        public uint Label;
        public What What;
        public byte Row, Member, Size;
        public fixed byte Of[3];
        public byte Count, Base, Index, Scale, Numbered;
        public override string ToString() {
            var row = Row;
            var name = rows.FirstOrDefault(r => r.Value.Row == row).Key;
            return $"{What} {name}+{Member} on {Size} bytes: {string.Join(' ', new[] { Of[0], Of[1], Of[2] }.Take(Count))}{(Numbered != 0 ? $" {Number}" : "")}, memory {Base} {Index} {Scale} {Disp}";
        }
    }
    internal enum What : byte { Instruction, Jump, Bind, Align, Load, Sign }
    /// <summary><c>Assembler.Placed</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Placed { public uint At, Size, Field; }

    const byte None = 255;
    static readonly ConcurrentDictionary<string, (byte Row, byte Member)> rows = new(StringComparer.Ordinal);

    readonly List<Note> notes = [];
    readonly List<(int Note, Symbol Target, int Past)> outside = [];
    readonly List<(int Note, ulong Turns)> loops = [];
    readonly List<int> guessed = [], seldom = [];
    readonly List<(int Note, double Share)> taken = [];
    readonly List<(int Note, double Turns)> usual = [];
    readonly List<(int Note, int Bits)> widths = [];
    readonly HashSet<int> bound = [];
    int labels;

    /// <summary>Whether the function has 32-byte vectors, and so the VEX form of every instruction that has one: a legacy form cost 80 ns while upper halves were in use, on the Zen 2 of a Steam Deck.</summary>
    public bool Wide { get; init; }
    /// <summary>Whether the code emitted from here on seldom runs.</summary>
    public bool Seldom { get; set; }
    /// <summary>The offsets of the loops with the most turns of each, once the code is made.</summary>
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; private set; } = [];
    public Hints Hints { get; private set; } = Hints.None;
    /// <summary>What the first byte has to lie on a multiple of: 64 for a function with a short loop, which is kept in one cache line, otherwise 16.</summary>
    public int Line { get; private set; } = 16;
    /// <summary>The place of the next instruction, for the function that <see cref="Finish"/> returns.</summary>
    public int Position => notes.Count;

    // ---- labels

    public Label NewLabel() => new(labels++);
    /// <summary>Whether <paramref name="l"/> has its place already.</summary>
    public bool Bound(Label l) => bound.Contains(l.Id);

    /// <summary>Puts <paramref name="l"/> here. It begins a loop if <paramref name="turns"/>, the most turns of that, is not 0.</summary>
    public void Bind(Label l, ulong turns = 0, bool seldom = false, double? usual = null) {
        if (usual is { } u) this.usual.Add((notes.Count, u));
        if (seldom || Seldom) this.seldom.Add(notes.Count);
        if (turns > 0) loops.Add((notes.Count, turns));
        bound.Add(l.Id);
        notes.Add(new() { What = What.Bind, Label = (uint)l.Id, Number = (long)turns });
    }

    /// <summary>Aligns the loop that follows.</summary>
    public void Align() => notes.Add(new() { What = What.Align });

    public void Jump(Label l) => Jump("jmp", 0, l);
    /// <param name="taken">The share of runs that take the jump, when a `workload` block supplies it.</param>
    public void Jump(Cc c, Label l, bool guessed = false, double? taken = null) {
        if (guessed) this.guessed.Add(notes.Count);
        if (taken is { } t) this.taken.Add((notes.Count, t));
        Jump("jo", (int)c, l);
    }
    void Jump(string name, int member, Label l) {
        var (row, first) = Row(name);
        notes.Add(new() { What = What.Jump, Row = row, Member = (byte)(first + member), Label = (uint)l.Id });
    }

    // ---- instructions

    static (byte Row, byte Member) Row(string name) => rows.GetOrAdd(name, Front.Named);

    /// <summary>
    /// Adds the instruction <paramref name="name"/> on <paramref name="size"/> bytes, or on vectors of that many, with its operands in the order of Intel. A shift by
    /// <c>cl</c> names only what it shifts.
    /// </summary>
    public void Op(string name, int size, params ReadOnlySpan<Arg> of) => Op(name, 0, size, of);

    /// <summary>Adds the instruction that comes <paramref name="member"/> places after <paramref name="first"/> in its family.</summary>
    void Op(string first, int member, int size, ReadOnlySpan<Arg> of) {
        var (row, from) = Row(first);
        var n = new Note { Row = row, Member = (byte)(from + member), Size = (byte)size, Index = None, Scale = 1 };
        foreach (var o in of) {
            if (o.At == Arg.IsNumber) {
                (n.Number, n.Numbered) = (o.Number, 1);
                continue;
            }
            n.Of[n.Count++] = o.At;
            if (o.At != Arg.InMemory) continue;
            var m = o.Memory;
            if (m.Symbol is { } s) {
                outside.Add((notes.Count, s, m.Disp));
                n.Base = None;
            } else {
                (n.Base, n.Disp, n.Index, n.Scale) = ((byte)m.Base, m.Disp, m.Index is { } i ? (byte)i : None, m.Scale);
            }
        }
        notes.Add(n);
    }

    static int Bytes(bool wide) => wide ? 8 : 4;

    // ---- moves

    public void Move(Gpr d, Gpr s) { if (d != s) Op("mov", 8, d, s); }
    /// <summary>Has <paramref name="d"/> hold <paramref name="v"/>, without changing flags. This is no instruction where it does already.</summary>
    public void Move(Gpr d, ulong v) {
        var n = new Note { What = What.Load, Number = (long)v };
        n.Of[0] = (byte)d;
        notes.Add(n);
    }
    /// <summary>Loads 1, 2, 4 or 8 bytes, with the sign or with zeros above them.</summary>
    public void Load(Gpr d, Mem m, int size = 8, bool signed = false) => Extend(d, (Arg)m, size, signed);
    public void Extend(Gpr d, Gpr s, int size, bool signed) { if (size != 8 || d != s) Extend(d, (Arg)s, size, signed); }
    void Extend(Gpr d, Arg s, int size, bool signed) => Op(size == 8 || size == 4 && !signed ? "mov" : size == 4 ? "movsxd" : signed ? "movsx" : "movzx", size, d, s);
    public void Store(Mem m, Arg s, int size) => Op("mov", size, m, s);
    public void Address(Gpr d, Mem m, bool wide = true) => Op("lea", Bytes(wide), d, m);
    public void Push(Gpr r) => Op("push", 8, r);
    public void Pop(Gpr r) => Op("pop", 8, r);

    // ---- integers

    public void Arith(Alu op, Gpr d, Arg s, bool wide = true) => Arith(op, d, s, Bytes(wide));
    /// <summary>On 1, 4 or 8 bytes. <see cref="Alu.Cmp"/> only reads.</summary>
    public void Arith(Alu op, Arg d, Arg s, int size) => Op("add", (int)op, size, [d, s]);
    /// <summary>Has the flags tell the sign of <paramref name="d"/>. This is no instruction where the one before left them so.</summary>
    public void SignOf(Gpr d, bool wide = true) {
        Test(d, d, Bytes(wide));
        CollectionsMarshal.AsSpan(notes)[^1].What = What.Sign;
    }
    public void And32(Gpr d, int v) => Arith(Alu.And, d, v, 4);
    public void Test(Arg a, Arg b, int size = 8) => Op("test", size, a, b);
    /// <summary>Reads 4 bytes at <paramref name="m"/>, to reach the guard page of a stack.</summary>
    public void Touch(Mem m) => Test(m, Gpr.Rax, 4);
    public void Zero(Gpr d) => Arith(Alu.Xor, d, d, 4);
    public void Multiply(Gpr d, Arg s, bool wide = true) => Op("imul", Bytes(wide), d, s);
    public void Multiply(Gpr d, Gpr s, int v, bool wide = true) => Op("imul", Bytes(wide), d, s, v);
    /// <summary>Multiplies <c>rax</c> by <paramref name="s"/> into <c>rdx:rax</c>.</summary>
    public void MultiplyWide(Arg s, bool signed) => Op(signed ? "imul" : "mul", 8, s);
    /// <summary>Multiplies <c>rdx</c> by <paramref name="s"/> without a sign, and leaves the flags as they are.</summary>
    public void MultiplyWide(Gpr high, Gpr low, Arg s) => Op("mulx", 8, high, low, s);
    /// <summary>The usual bits of a quotient of 32 and of 64 bits, and of 128 bits by 64, for the time of a division (<see cref="Core.Divided"/>).</summary>
    /// <remarks>
    /// Assuming independent uniform operand bit lengths yields roughly 1/6 of the width for the quotient (5, 10).
    /// <see cref="LongQuotient"/> (32) matches Steam Deck measurements of std divisions.
    /// </remarks>
    public const int HalfQuotient = 5, WholeQuotient = 10, LongQuotient = 32;
    /// <summary>Divides <c>rdx:rax</c> by <paramref name="s"/>, leaving quotient in <c>rax</c> and remainder in <c>rdx</c>. The 32-bit form uses <c>edx:eax</c>.</summary>
    /// <param name="bits">The usual size of the quotient in bits, which determines the estimated time.</param>
    public void Divide(Gpr s, bool signed, int bits, bool wide = true) => Sized(bits, signed ? "idiv" : "div", Bytes(wide), s);
    /// <summary>Adds an instruction whose time depends on <paramref name="bits"/>: those of a quotient, or the ones of a mask.</summary>
    public void Sized(int bits, string name, int size, params ReadOnlySpan<Arg> of) {
        widths.Add((notes.Count, bits));
        Op(name, size, of);
    }
    public void Negate(Gpr d) => Op("neg", 8, d);
    public void Not(Gpr d, bool wide = true) => Op("not", Bytes(wide), d);
    public void Shifted(Shift op, Gpr d, int count, bool wide = true) { if (count != 0) Op("rol", (int)op, Bytes(wide), [d, count]); }
    /// <summary>Shifts by a register without changing flags.</summary>
    public void Shifted(Shift op, Gpr d, Gpr s, Gpr count, bool wide = true) => Op(op == Shift.Left ? "shlx" : op == Shift.Right ? "shrx" : "sarx", Bytes(wide), d, s, count);
    /// <summary>Writes 0 or 1 into <paramref name="d"/>, or into its low byte alone.</summary>
    public void Set(Cc c, Gpr d) {
        SetByte(c, d);
        Extend(d, d, 1, false);
    }
    public void SetByte(Cc c, Gpr d) => Op("seto", (int)c, 1, [d]);
    public void Select(Cc c, Gpr d, Arg s) => Op("cmovo", (int)c, 8, [d, s]);

    // ---- control

    public void Return() => Op("ret", 4);
    public void Call(Symbol function) {
        outside.Add((notes.Count, function, 0));
        Op("call", 4);
    }
    public void Call(Arg target) => Op("call", 8, target);

    // ---- vectors

    public void Move(Xmm d, Xmm s) { if (d != s) Op(Wide ? "movdqa" : "movaps", Wide ? 32 : 16, d, s); }
    public void Move(Xmm d, Gpr s) => Op("movd", 4, d, s);
    public void Move(Gpr d, Xmm s) => Op("movd", 4, d, s);
    public void MoveWord(Xmm d, Gpr s) => Op("movq", 8, d, s);
    public void MoveWord(Gpr d, Xmm s) => Op("movq", 8, d, s);
    /// <summary>Copies the upper 8 of 16 bytes.</summary>
    public void HighWord(Gpr d, Xmm s) => Op("pextrq", 8, d, s, 1);
    /// <summary>Takes the lower 16 bytes of <paramref name="d"/> from <paramref name="low"/> and the upper ones from <paramref name="high"/>.</summary>
    public void Join(Xmm d, Xmm low, Xmm high) => Op("inserti128", 32, d, low, high, 1);
    public void UpperHalf(Xmm d, Xmm s) => Op("extracti128", 32, d, s, 1);
    public void Load(Xmm d, Mem m) => Op("movss", 4, d, m);
    public void Store(Mem m, Xmm s) => Op("movss", 4, m, s);
    public void Arith(Sse op, Xmm d, Xmm s) => Op("addss", (int)op, 4, [d, s]);
    public void Compare(Xmm a, Xmm b) => Op("ucomiss", 4, a, b);
    public void Zero(Xmm d) => Op("xorps", 16, d, d);

    // Truncates the binary64 estimate of <c>scale / sqrt(input)</c> to a signed integer. The scale register holds binary64 bits.
    public void EstimateReciprocalRoot(Gpr d, Gpr input, Gpr scale) {
        Zero(Xmm.X15);
        Op("cvtsi2sd", 8, Xmm.X15, input);
        Op("sqrtsd", 8, Xmm.X15, Xmm.X15);
        MoveWord(Xmm.X14, scale);
        Op("divsd", 8, Xmm.X14, Xmm.X15);
        Op("cvttsd2si", 8, d, Xmm.X14);
    }

    // Zero xmm15 first to break cvtsi2sd's false dependency on upper lanes.
    public void EstimateRoot(Gpr d, Gpr input, Xmm? scale = null, bool nearest = false, Gpr? low = null, bool single = false) {
        var s = single ? "ss" : "sd";
        Zero(Xmm.X15);
        Op("cvtsi2" + s, 8, Xmm.X15, input);
        if (scale is { } by) Op("mul" + s, 8, Xmm.X15, by);
        if (low is { } l) {
            Zero(Xmm.X14);
            Op("cvtsi2" + s, 8, Xmm.X14, l);
            Op("add" + s, 8, Xmm.X15, Xmm.X14);
        }
        Op("sqrt" + s, 8, Xmm.X15, Xmm.X15);
        Op((nearest ? "cvt" : "cvtt") + s + "2si", 8, d, Xmm.X15);
    }

    // ---- the code

    /// <summary>Returns the code, what it refers to outside itself, and where a <see cref="Position"/> lies in it.</summary>
    public (byte[] Code, List<Fixup> Fixups, Func<int, int> Place) Finish() {
        var places = new Placed[notes.Count];
        var (code, line) = Front.Assembled(CollectionsMarshal.AsSpan(notes), labels, Wide, places);
        int At(int note) => note < places.Length ? (int)places[note].At : code.Length;
        Line = line;
        Loops = [.. loops.Select(l => (At(l.Note), l.Turns))];
        Hints = new([.. guessed.Select(At)], [.. seldom.Select(At)], [.. widths.Select(w => (At(w.Note), w.Bits))], [.. taken.Select(t => (At(t.Note), t.Share))], [.. usual.Select(u => (At(u.Note), u.Turns))]);
        return (code, [.. outside.Select(o => new Fixup((int)(places[o.Note].At + places[o.Note].Field), (int)(places[o.Note].At + places[o.Note].Size), o.Target, o.Past))], At);
    }
}
