using System.Buffers.Binary;

namespace Puck.Compiler.X64;

public enum Gpr : byte { Rax, Rcx, Rdx, Rbx, Rsp, Rbp, Rsi, Rdi, R8, R9, R10, R11, R12, R13, R14, R15 }
public enum Xmm : byte { X0, X1, X2, X3, X4, X5, X6, X7, X8, X9, X10, X11, X12, X13, X14, X15 }

/// <summary>Two-operand integer ALU operations, numbered by x86 opcode extension (Intel SDM vol. 2, "ADD").</summary>
public enum Alu : byte { Add, Or, Adc, Sbb, And, Sub, Xor, Cmp }
public enum Shift : byte { Left = 4, Right = 5, ArithmeticRight = 7 }
/// <summary>x86 condition codes, numbered by their encoding.</summary>
public enum Cc : byte { Overflow, NoOverflow, Below, AboveEqual, Equal, NotEqual, BelowEqual, Above, Sign, NoSign, Parity, NoParity, Less, GreaterEqual, LessEqual, Greater }
/// <summary>Scalar single-precision SSE operations, numbered by opcode.</summary>
public enum Sse : byte { Add = 0x58, Mul = 0x59, Sub = 0x5C, Min = 0x5D, Div = 0x5E, Max = 0x5F }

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

/// <summary>
/// Typed x86-64 instruction encoder (Intel SDM vol. 2) that separates GPR, XMM, and memory operand types at compile time.
/// </summary>
/// <remarks>
/// Branches reference labels and start as 2-byte short encodings, growing monotonically to 5/6-byte near forms only when
/// their targets fall out of range (Szymanski, <i>Assembling Code for Machines with Span-Dependent Instructions</i>, 1978), guaranteeing termination.
/// </remarks>
public sealed class Assembler {
    readonly List<byte> code = [];
    readonly List<Fixup> fixups = [];
    readonly List<int> labels = [];
    /// <summary>
    /// Variable-size placeholders in emission order: a branch's byte offset, condition (<see langword="null"/> for <c>jmp</c>),
    /// and target label ID, or <see cref="ToLine"/> for 16-byte alignment with extra padding to keep loops of at most 40 bytes in one 64-byte line.
    /// </summary>
    readonly List<(int At, Cc? Condition, int Target)> branches = [];
    const int ToLine = -1;

    /// <summary>Pre-relaxation byte count excluding variable-size branches and alignment padding.</summary>
    public int Position => code.Count;

    public Label NewLabel() {
        labels.Add(-1);
        return new Label(labels.Count - 1);
    }

    readonly Dictionary<int, int> branchesBefore = [];
    readonly List<(int Label, ulong Turns)> loops = [];
    readonly List<int> guessed = [], seldom = [];
    readonly List<(int Branch, double Share)> taken = [];
    readonly List<(int Label, double Turns)> usual = [];
    readonly List<(int At, int Branches, int Bits)> widths = [];
    /// <summary>Final byte offsets of loop-entry labels paired with their iteration limits.</summary>
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; private set; } = [];
    public Hints Hints { get; private set; } = Hints.None;
    /// <summary>Whether the code emitted from here on seldom runs.</summary>
    public bool Seldom { get; set; }
    /// <summary>Required function alignment in bytes (64 if it contains a short loop aligned inside one cache line, otherwise 16).</summary>
    public int Line { get; private set; } = 16;

    /// <summary>Binds <paramref name="l"/> at the current position, recording <paramref name="turns"/> as the iteration limit when nonzero.</summary>
    public void Bind(Label l, ulong turns = 0, bool seldom = false, double? usual = null) {
        if (usual is { } u) {
            this.usual.Add((l.Id, u));
        }
        if (seldom || Seldom) {
            this.seldom.Add(l.Id);
        }
        if (turns > 0) {
            loops.Add((l.Id, turns));
        }
        labels[l.Id] = code.Count;
        branchesBefore[l.Id] = branches.Count;
        left = default;
        // Code comes here from elsewhere, with whatever its registers hold.
        if (!Plants.Has(Plants.LabelKeeps)) (holding, read) = (0, code.Count);
    }

    /// <summary>Returns whether <paramref name="l"/> has already been bound to a position.</summary>
    public bool Bound(Label l) => labels[l.Id] >= 0;

    /// <summary>
    /// Aligns a loop to 16 bytes and keeps loops up to 40 bytes in one 64-byte line. On Steam Deck Zen 2 a line split
    /// cost up to 0.75 cycles per iteration in measurements through 37 bytes.
    /// </summary>
    public void Align() => branches.Add((code.Count, null, ToLine));

    public void Jump(Label l) {
        branches.Add((code.Count, null, l.Id));
        // What follows is reached only through a label.
        holding = 0;
    }
    /// <param name="taken">The share of runs that take the jump, when a `workload` block supplies it.</param>
    public void Jump(Cc c, Label l, bool guessed = false, double? taken = null) {
        if (guessed) {
            this.guessed.Add(branches.Count);
        }
        if (taken is { } t) {
            this.taken.Add((branches.Count, t));
        }
        branches.Add((code.Count, c, l.Id));
    }

    // ---- encoding

    void Byte(int b) => code.Add((byte)b);

    void Int32(int v) {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        foreach (var x in b) {
            code.Add(x);
        }
    }

    /// <summary>Encodes an 8-bit or 32-bit immediate operand.</summary>
    void Immediate(int v, bool small) {
        if (small) {
            Byte(v);
        } else {
            Int32(v);
        }
    }

    static bool Small(int v) => v is >= -128 and <= 127;

    void Rex(bool w, int reg, int index, int rm, bool force = false) {
        var b = 0x40 | (w ? 8 : 0) | (reg >> 3 << 2) | (index >> 3 << 1) | (rm >> 3);
        if (b != 0x40 || force) {
            Byte(b);
        }
    }

    void Direct(int reg, int rm) => Byte(0xC0 | (reg & 7) << 3 | (rm & 7));

    /// <summary><paramref name="m"/> with base and index swapped when that drops a displacement: rbp or r13 as a base needs one, and on Zen 2
    /// an address of three parts costs an <c>lea</c> 2 cycles where one of two costs 1.</summary>
    static Mem Plain(Mem m) => m is { Symbol: null, Disp: 0, Scale: 1, Index: { } i } && ((int)m.Base & 7) == 5 && ((int)i & 7) != 5 ? m with { Base = i, Index = m.Base } : m;

    /// <summary>
    /// Encodes ModRM, optional SIB, and displacement; <paramref name="trailing"/> is the byte size of any following immediate. A displacement of one
    /// byte counts in <paramref name="unit"/>s, which are the bytes of the vector under an EVEX prefix (Intel SDM vol. 2, §2.7.5).
    /// </summary>
    void Address(int reg, Mem m, int trailing = 0, int unit = 1) {
        reg = (reg & 7) << 3;
        if (m.Symbol is { } s) {
            Byte(reg | 5);
            fixups.Add(new Fixup(code.Count, code.Count + 4 + trailing, s, m.Disp));
            Int32(0);
            return;
        }
        var b = (int)m.Base & 7;
        var mod = m.Disp == 0 && b != 5 ? 0 : m.Disp % unit == 0 && m.Disp / unit is >= -128 and <= 127 ? 0x40 : 0x80;
        if (m.Index is { } index) {
            if (index == Gpr.Rsp) {
                throw new ArgumentException("rsp is no index");
            }
            Byte(mod | reg | 4);
            Byte((m.Scale switch { 1 => 0, 2 => 1, 4 => 2, 8 => 3, _ => throw new ArgumentException("a scale is 1, 2, 4 or 8") }) << 6 | ((int)index & 7) << 3 | b);
        } else if (b == 4) {
            Byte(mod | reg | 4);
            Byte(0x24);
        } else {
            Byte(mod | reg | b);
        }
        if (mod == 0x40) {
            Byte(m.Disp / unit);
        } else if (mod == 0x80) {
            Int32(m.Disp);
        }
    }

    /// <summary>Encodes the register form of an instruction with a ModRM byte.</summary>
    void Op(int prefix, bool w, int escape, int opcode, int reg, Gpr rm, bool force = false) {
        if (Wide && OnVectors(escape, opcode)) {
            Vex(prefix, w, escape, opcode, reg, opcode is 0x72 or 0x73 ? (int)rm : First(escape, opcode, reg), rm);
            return;
        }
        if (prefix != 0) { Byte(prefix); }
        Rex(w, reg, 0, (int)rm, force);
        Escape(escape);
        Byte(opcode);
        Direct(reg, (int)rm);
    }

    void Op(int prefix, bool w, int escape, int opcode, int reg, Mem m, int trailing = 0, bool force = false) {
        m = Plain(m);
        if (Wide && OnVectors(escape, opcode)) {
            Vex(prefix, w, escape, opcode, reg, First(escape, opcode, reg), m, trailing: trailing);
            return;
        }
        if (prefix != 0) { Byte(prefix); }
        Rex(w, reg, m.Index is { } i ? (int)i : 0, m.Symbol is null ? (int)m.Base : 0, force);
        Escape(escape);
        Byte(opcode);
        Address(reg, m, trailing);
    }

    void Escape(int escape) {
        if (escape != 0) {
            Byte(0x0F);
        }
        if (escape > 1) {
            Byte(escape);
        }
    }

    // ---- moves

    public void Move(Gpr d, Gpr s) {
        if (d != s) {
            Kept(d, () => Op(0, true, 0, 0x8B, (int)d, s));
        }
    }

    /// <summary>Copies the low 32 bits of <paramref name="s"/> into <paramref name="d"/>, zero-extending to 64 bits.</summary>
    public void Move32(Gpr d, Gpr s) => Kept(d, () => Op(0, false, 0, 0x8B, (int)d, s));

    /// <summary>Emits a <c>mov</c>, which sets no flags: the flags tracked by <see cref="left"/> for another register remain valid.</summary>
    void Kept(Gpr d, Action move) {
        var kept = left.Until == code.Count && left.Of != d;
        move();
        if (kept) {
            left = left with { Until = code.Count };
        }
    }

    /// <summary>
    /// The number that each general register in <see cref="holding"/> is known to hold: the one <see cref="Move(Gpr, ulong)"/> loaded into it,
    /// while no label has been bound and no instruction that may write the register has been emitted since (<see cref="Written"/>).
    /// </summary>
    /// <remarks>
    /// Between two labels code runs in the order it is emitted: a jump leaves it and nothing enters it. So where a register still holds a
    /// number there, it holds it whenever the code runs, and the number is not loaded a second time. Lane by lane a saturating formula asks
    /// for the same bound in the same scratch register again and again, each time in ten bytes.
    /// </remarks>
    readonly ulong[] held = new ulong[16];
    /// <summary>The registers <see cref="held"/> speaks of, as a mask, and where the code that has been read for what it writes ends.</summary>
    int holding, read;

    /// <summary>Forgets every register that the code emitted since <see cref="read"/> may have written.</summary>
    void Settle() {
        var bytes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(code);
        try {
            while (holding != 0 && read < bytes.Length) {
                var i = Instruction.Read(bytes, read);
                holding &= ~Written(i);
                read = i.Next;
            }
        } catch (Exception e) when (e is InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
            // A form that the reader of instructions refuses may write anything.
            holding = 0;
        }
        read = bytes.Length;
    }

    /// <summary>
    /// The general registers that <paramref name="i"/> may write, as a mask with <c>rax</c> in bit 0: never fewer than it does write, and all
    /// of them for a form that is not listed here. x86/kept holds it against the table of x86/declared over all code that is emitted.
    /// </summary>
    /// <remarks>
    /// The whole-number forms are listed by what they write. A vector form is counted as writing every register its operands name by number
    /// (ModR/M's two and VEX's <c>vvvv</c>), general or not, which is more than it does and costs nothing that matters.
    /// </remarks>
    internal static int Written(Instruction i) {
        const int All = 0xFFFF, Rax = 1, Rdx = 4, Rsp = 16;
        var (reg, rm) = (1 << i.Reg, i.Memory ? 0 : 1 << i.Rm);
        var named = reg | rm | (i.Vex || i.Evex ? 1 << i.First : 0);
        return (i.Map, i.Opcode) switch {
            _ when i.IsCall => All,
            // The eight operations of two operands: a comparison writes nothing, the others the operand that bit 1 of the opcode names.
            (0, < 0x40) when (i.Opcode & 7) < 4 => i.Opcode >> 3 == 7 ? 0 : (i.Opcode & 2) != 0 ? reg : rm,
            (0, >= 0x50 and < 0x58) => Rsp,
            (0, >= 0x58 and < 0x60) => rm | Rsp,
            (0, 0x63 or 0x69 or 0x6B or 0x8A or 0x8B or 0x8D) => reg,
            (0, 0x80 or 0x81 or 0x83) => i.Extension == 7 ? 0 : rm,
            (0, 0x84 or 0x85 or 0x90 or 0xC3 or 0xCC or 0xF9) => 0,
            (0, 0x86 or 0x87) => reg | rm,
            (0, 0x88 or 0x89 or 0xC1 or 0xD3 or >= 0xB8 and < 0xC0) => rm,
            (0, 0xC7) when i.Extension == 0 => rm,
            (0, 0x99) => Rdx,
            // test; not and neg; the products and quotients of one operand, which write rax and rdx.
            (0, 0xF6 or 0xF7) => i.Extension < 2 ? 0 : i.Extension < 4 ? rm : Rax | Rdx,
            (0, 0xFF) when i.Extension < 2 => rm,
            (0, 0xFF) when i.Extension == 6 => Rsp,
            (1, >= 0x40 and < 0x50 or 0xAF or 0xB6 or 0xB7 or 0xB8 or 0xBC or 0xBD or 0xBE or 0xBF) => reg,
            (1, >= 0x90 and < 0xA0 or 0xA4 or 0xAC or 0xAB or 0xAE or 0xB3 or 0xBB or >= 0xC8 and < 0xD0) => rm,
            (1, 0x1F or 0xA3 or 0xB9) => 0,
            (1, 0xBA) => i.Extension == 4 ? 0 : rm,
            // cmpxchg loads rax where it does not store.
            (1, 0xB0 or 0xB1) => rm | Rax,
            (1, 0xC1) => reg | rm,
            (1, >= 0x10 and < 0x18 or >= 0x28 and < 0x30 or >= 0x50 and < 0x80 or 0xC6 or >= 0xD0 and < 0xFF) => named,
            // andn, bzhi with pdep and pext, and the shifts by a register write their first operand; mulx writes two.
            (2, 0xF2 or 0xF5 or 0xF7) when i.Vex => reg,
            (2, 0xF6) when i.Vex => reg | 1 << i.First,
            (2, _) => named,
            (3, 0xF0) when i.Vex => reg,
            // The comparisons of texts (0x60 to 0x63) write rcx.
            (3, < 0x60 or >= 0x64) => named,
            _ => All,
        };
    }

    /// <summary>
    /// Loads <paramref name="v"/> without changing flags, preferring zero- or sign-extended 32-bit immediates when possible. A register that
    /// still holds <paramref name="v"/> is left as it is, and a number that takes ten bytes is copied from another register that holds it.
    /// </summary>
    public void Move(Gpr d, ulong v) {
        if (Plants.Has(Plants.NothingKept)) {
            Number(d, v);
            return;
        }
        Settle();
        var (bit, wide) = (1 << (int)d, v > uint.MaxValue && (long)v is not (>= int.MinValue and < 0));
        if ((holding & bit) != 0 && held[(int)d] == v) {
            return;
        }
        if (wide && Holder(v) is { } other) {
            Move(d, other);
            (held[(int)d], holding, read) = (v, holding | bit, code.Count);
            return;
        }
        Number(d, v);
        (held[(int)d], holding, read) = (v, holding | bit, code.Count);
    }

    /// <summary>The first register that still holds <paramref name="v"/>, if one does.</summary>
    Gpr? Holder(ulong v) {
        for (var r = 0; r < 16; r++) {
            if ((holding >> r & 1) != 0 && held[r] == v) return (Gpr)r;
        }
        return null;
    }

    /// <summary>Writes the shortest move of <paramref name="v"/> into <paramref name="d"/>.</summary>
    void Number(Gpr d, ulong v) {
        if (v <= uint.MaxValue) {
            Rex(false, 0, 0, (int)d);
            Byte(0xB8 | ((int)d & 7));
            Int32((int)(uint)v);
        } else if ((long)v is >= int.MinValue and < 0) {
            Rex(true, 0, 0, (int)d);
            Byte(0xC7);
            Direct(0, (int)d);
            Int32((int)(long)v);
        } else {
            Rex(true, 0, 0, (int)d);
            Byte(0xB8 | ((int)d & 7));
            Int32((int)(uint)v);
            Int32((int)(uint)(v >> 32));
        }
    }

    public void Load(Gpr d, Mem m) => Op(0, true, 0, 0x8B, (int)d, m);

    /// <summary>Loads 1, 2, 4, or 8 bytes from <paramref name="m"/> into <paramref name="d"/>, sign- or zero-extended to 64 bits.</summary>
    public void Load(Gpr d, Mem m, int size, bool signed) {
        switch (size, signed) {
            case (1, false): Op(0, false, 1, 0xB6, (int)d, m); break;
            case (1, true): Op(0, true, 1, 0xBE, (int)d, m); break;
            case (2, false): Op(0, false, 1, 0xB7, (int)d, m); break;
            case (2, true): Op(0, true, 1, 0xBF, (int)d, m); break;
            case (4, false): Op(0, false, 0, 0x8B, (int)d, m); break;
            case (4, true): Op(0, true, 0, 0x63, (int)d, m); break;
            default: Load(d, m); break;
        }
    }

    /// <summary>Sign- or zero-extends the low 1, 2, 4, or 8 bytes of <paramref name="s"/> into <paramref name="d"/>.</summary>
    public void Extend(Gpr d, Gpr s, int size, bool signed) {
        switch (size, signed) {
            case (1, false): Op(0, false, 1, 0xB6, (int)d, s, s >= Gpr.Rsp); break;
            case (1, true): Op(0, true, 1, 0xBE, (int)d, s); break;
            case (2, false): Op(0, false, 1, 0xB7, (int)d, s); break;
            case (2, true): Op(0, true, 1, 0xBF, (int)d, s); break;
            case (4, false): Move32(d, s); break;
            case (4, true): Op(0, true, 0, 0x63, (int)d, s); break;
            default: Move(d, s); break;
        }
    }

    public void Store(Mem m, Gpr s, int size) {
        switch (size) {
            case 1: Op(0, false, 0, 0x88, (int)s, m, 0, s >= Gpr.Rsp); break;
            case 2: Op(0x66, false, 0, 0x89, (int)s, m); break;
            case 4: Op(0, false, 0, 0x89, (int)s, m); break;
            default: Op(0, true, 0, 0x89, (int)s, m); break;
        }
    }

    /// <summary>Stores a 32-bit immediate to <paramref name="m"/>, sign-extended to 64 bits when <paramref name="size"/> is 8.</summary>
    public void Store(Mem m, int v, int size) {
        Op(0, size == 8, 0, 0xC7, 0, m, 4);
        Int32(v);
    }

    // ---- Atomic 4- or 8-byte memory operations: each is a full memory barrier (Intel SDM vol. 3 §9.2.3.9)

    /// <summary>Atomically exchanges <paramref name="r"/> with memory at <paramref name="m"/> (<c>xchg</c> implicitly locks memory).</summary>
    public void Exchange(Mem m, Gpr r, int size) => Op(0, size == 8, 0, 0x87, (int)r, m);
    /// <summary>Swaps two general registers: <c>xchg</c> with no memory operand, so it does not lock.</summary>
    public void Exchange(Gpr x, Gpr y) => Op(0, true, 0, 0x87, (int)x, y);
    /// <summary>Atomically adds <paramref name="r"/> to memory at <paramref name="m"/> and returns the previous memory value in <paramref name="r"/> (<c>lock xadd</c>).</summary>
    public void LockedAdd(Mem m, Gpr r, int size) => Op(0xF0, size == 8, 1, 0xC1, (int)r, m);
    /// <summary>Atomically replaces memory with <paramref name="r"/> on equality with the accumulator. The old value ends in <c>eax</c> or <c>rax</c> (<c>lock cmpxchg</c>).</summary>
    public void LockedSwapIfRax(Mem m, Gpr r, int size) => Op(0xF0, size == 8, 1, 0xB1, (int)r, m);

    public void Address(Gpr d, Mem m, bool wide = true) => Op(0, wide, 0, 0x8D, (int)d, m);
    public void Push(Gpr r) { Rex(false, 0, 0, (int)r); Byte(0x50 | ((int)r & 7)); }
    public void Pop(Gpr r) { Rex(false, 0, 0, (int)r); Byte(0x58 | ((int)r & 7)); }

    // ---- integer operations, 64-bit by default

    public void Arith(Alu op, Gpr d, Gpr s, bool wide = true) {
        Op(0, wide, 0, (int)op << 3 | 3, (int)d, s);
        Leaves(op, d, wide);
    }

    public void Arith(Alu op, Gpr d, Mem s, bool wide = true) {
        Op(0, wide, 0, (int)op << 3 | 3, (int)d, s);
        Leaves(op, d, wide);
    }

    public void Arith(Alu op, Gpr d, int v, bool wide = true) {
        Op(0, wide, 0, Small(v) ? 0x83 : 0x81, (int)op, d);
        Immediate(v, Small(v));
        Leaves(op, d, wide);
    }

    /// <summary>Tracks the register whose sign and zero flags remain valid from the preceding ALU instruction at the current offset.</summary>
    (int Until, Gpr Of, bool Wide) left;
    void Leaves(Alu op, Gpr d, bool wide) => left = op == Alu.Cmp ? default : (code.Count, d, wide);

    /// <summary>Ensures SF and ZF reflect <paramref name="d"/>, omitting <c>test</c> when the preceding ALU instruction already set them.</summary>
    public void SignOf(Gpr d, bool wide = true) {
        if (left != (code.Count, d, wide)) {
            Test(d, d, wide);
        }
    }

    /// <summary>Applies <paramref name="op"/> to 1, 4 or 8 bytes at <paramref name="d"/> and an immediate (sign-extended for 8 bytes). <see cref="Alu.Cmp"/> only reads memory.</summary>
    public void Arith(Alu op, Mem d, int v, int size = 8) {
        var small = size == 1 || Small(v);
        Op(0, size == 8, 0, size == 1 ? 0x80 : small ? 0x83 : 0x81, (int)op, d, small ? 1 : 4);
        Immediate(v, small);
    }

    /// <summary>Applies <paramref name="op"/> to 1, 4 or 8 bytes at <paramref name="d"/> and the low bytes of <paramref name="s"/>. <see cref="Alu.Cmp"/> only reads memory.</summary>
    public void Arith(Alu op, Mem d, Gpr s, int size) => Op(0, size == 8, 0, (int)op << 3 | (size == 1 ? 0 : 1), (int)s, d, 0, size == 1 && s >= Gpr.Rsp);

    public void And32(Gpr d, int v) => Arith(Alu.And, d, v, wide: false);

    public void Test(Gpr a, Gpr b, bool wide = true) => Op(0, wide, 0, 0x85, (int)b, a);
    public void Test(Mem a, Gpr b, int size) => Op(0, size == 8, 0, size == 1 ? 0x84 : 0x85, (int)b, a, 0, size == 1 && b >= Gpr.Rsp);

    /// <summary>Tests 1, 4 or 8 bytes at <paramref name="a"/> against an immediate mask (sign-extended for 8 bytes).</summary>
    public void Test(Mem a, int bits, int size) {
        Op(0, size == 8, 0, size == 1 ? 0xF6 : 0xF7, 0, a, size == 1 ? 1 : 4);
        Immediate(bits, size == 1);
    }

    /// <summary>Tests the low 1, 4 or 8 bytes of <paramref name="a"/> against an immediate mask (sign-extended for 8 bytes).</summary>
    public void Test(Gpr a, int bits, int size) {
        Op(0, size == 8, 0, size == 1 ? 0xF6 : 0xF7, 0, a, size == 1 && a >= Gpr.Rsp);
        Immediate(bits, size == 1);
    }
    /// <summary>Reads 4 bytes at <paramref name="m"/> via <c>test</c> to probe a stack guard page.</summary>
    public void Touch(Mem m) => Op(0, false, 0, 0x85, 0, m);
    public void Zero(Gpr d) => Op(0, false, 0, 0x33, (int)d, d);
    public void Multiply(Gpr d, Gpr s, bool wide = true) => Op(0, wide, 1, 0xAF, (int)d, s);
    public void Multiply(Gpr d, Mem s, bool wide = true) => Op(0, wide, 1, 0xAF, (int)d, s);
    public void Multiply(Gpr d, Gpr s, int v, bool wide = true) {
        Op(0, wide, 0, Small(v) ? 0x6B : 0x69, (int)d, s);
        Immediate(v, Small(v));
    }
    /// <summary>Multiplies <c>rax</c> by <paramref name="s"/>, writing the 128-bit product to <c>rdx:rax</c>.</summary>
    public void MultiplyWide(Gpr s, bool signed) => Op(0, true, 0, 0xF7, signed ? 5 : 4, s);
    public void MultiplyWide(Mem s, bool signed) => Op(0, true, 0, 0xF7, signed ? 5 : 4, s);
    /// <summary>Usual quotient bits for 32-bit, 64-bit, and 128/64-bit divisions used to estimate division time (<see cref="Core.Divided"/>).</summary>
    /// <remarks>
    /// Assuming independent uniform operand bit lengths yields roughly 1/6 of the width for the quotient (5, 10).
    /// <see cref="LongQuotient"/> (32) matches Steam Deck measurements of std divisions.
    /// </remarks>
    public const int HalfQuotient = 5, WholeQuotient = 10, LongQuotient = 32;

    /// <summary>Divides <c>rdx:rax</c> by <paramref name="s"/>, leaving quotient in <c>rax</c> and remainder in <c>rdx</c>. The 32-bit form uses <c>edx:eax</c>.</summary>
    /// <param name="bits">The usual size of the quotient in bits, which determines the estimated time.</param>
    public void Divide(Gpr s, bool signed, int bits, bool wide = true) {
        widths.Add((code.Count, branches.Count, bits));
        Op(0, wide, 0, 0xF7, signed ? 7 : 6, s);
    }
    public void Negate(Gpr d) => Op(0, true, 0, 0xF7, 3, d);
    public void Not(Gpr d, bool wide = true) => Op(0, wide, 0, 0xF7, 2, d);
    /// <summary>Sign-extends <c>rax</c> into <c>rdx</c> (<c>cqo</c>, or <c>cdq</c> for 32-bit).</summary>
    public void SignIntoRdx(bool wide) {
        if (wide) {
            Byte(0x48);
        }
        Byte(0x99);
    }

    public void Shifted(Shift op, Gpr d, int count, bool wide = true) {
        if (count != 0) {
            Op(0, wide, 0, 0xC1, (int)op, d);
            Byte(count);
        }
    }

    /// <summary>Shifts by a register count without changing flags or requiring <c>cl</c> (BMI2 <c>shlx</c>, <c>shrx</c>, <c>sarx</c>).</summary>
    public void Shifted(Shift op, Gpr d, Gpr s, Gpr count, bool wide = true) => Vex(op switch { Shift.Left => 0x66, Shift.Right => 0xF2, Shift.ArithmeticRight => 0xF3 }, wide, 0x38, 0xF7, (int)d, (int)count, s);

    /// <summary>Sets <paramref name="d"/> to the low 64 bits of <c>high:d &gt;&gt; count</c> (<c>shrd</c>).</summary>
    public void ShiftRightDouble(Gpr d, Gpr high, int count) {
        Op(0, true, 1, 0xAC, (int)high, d);
        Byte(count);
    }

    /// <summary>Sets <paramref name="d"/> to the high 64 bits of <c>d:low &lt;&lt; count</c> (<c>shld</c>).</summary>
    public void ShiftLeftDouble(Gpr d, Gpr low, int count) {
        Op(0, true, 1, 0xA4, (int)low, d);
        Byte(count);
    }

    /// <summary>Computes unsigned <c>high:low = rdx × s</c> without modifying flags (BMI2 <c>mulx</c>), preserving carry chains.</summary>
    public void MultiplyWide(Gpr high, Gpr low, Gpr s) => Vex(0xF2, true, 0x38, 0xF6, (int)high, (int)low, s);
    public void MultiplyWide(Gpr high, Gpr low, Mem s) => Vex(0xF2, true, 0x38, 0xF6, (int)high, (int)low, s);

    /// <summary>Counts leading zeros of <paramref name="s"/> into <paramref name="d"/>, returning bit width for zero (<c>lzcnt</c>).</summary>
    public void LeadingZeros(Gpr d, Gpr s, int size = 8) => Op(0xF3, size == 8, 1, 0xBD, (int)d, s);
    /// <summary>Counts trailing zeros of <paramref name="s"/> into <paramref name="d"/>, returning bit width for zero (<c>tzcnt</c>).</summary>
    public void TrailingZeros(Gpr d, Gpr s, int size) => Op(0xF3, size == 8, 1, 0xBC, (int)d, s);
    public void CountOnes(Gpr d, Gpr s, int size) => Op(0xF3, size == 8, 1, 0xB8, (int)d, s);

    /// <summary>BMI2 <c>pdep</c> or, with <paramref name="extracts"/>, <c>pext</c>: <paramref name="d"/> from <paramref name="bits"/> under <paramref name="mask"/>.</summary>
    /// <param name="ones">The usual set bits of the mask, which set the time where the processor runs it in microcode.</param>
    public void Deposit(Gpr d, Gpr bits, Gpr mask, bool extracts, bool wide, int ones) {
        widths.Add((code.Count, branches.Count, ones));
        Vex(extracts ? 0xF3 : 0xF2, wide, 0x38, 0xF5, (int)d, (int)bits, mask);
    }
    /// <summary>Computes <c>d = ~a &amp; b</c> (BMI1 <c>andn</c>).</summary>
    public void AndNot(Gpr d, Gpr a, Gpr b, bool wide = true) => Vex(0, wide, 0x38, 0xF2, (int)d, (int)a, b);
    public void AndNot(Gpr d, Gpr a, Mem b, bool wide = true) => Vex(0, wide, 0x38, 0xF2, (int)d, (int)a, b);

    /// <summary>Rotates 32- or 64-bit <paramref name="s"/> right by immediate <paramref name="count"/> into <paramref name="d"/> without modifying flags (BMI2 <c>rorx</c>).</summary>
    public void RotateRight(Gpr d, Gpr s, int count, int size) {
        Vex(0xF2, size == 8, 0x3A, 0xF0, (int)d, 0, s);
        Byte(count);
    }

    /// <summary>Rotates 32- or 64-bit <paramref name="d"/> by <c>cl</c> modulo its width (<c>rol</c>/<c>ror</c>).</summary>
    public void RotateByCl(bool right, Gpr d, int size) => Op(0, size == 8, 0, 0xD3, right ? 1 : 0, d);

    /// <summary>Reverses the byte order of 32- or 64-bit <paramref name="d"/> (<c>bswap</c>).</summary>
    public void SwapBytes(Gpr d, int size) {
        Rex(size == 8, 0, 0, (int)d);
        Byte(0x0F);
        Byte(0xC8 | ((int)d & 7));
    }

    /// <summary>Loads 4 or 8 bytes in reverse order (<c>movbe</c>).</summary>
    public void LoadSwapped(Gpr d, Mem m, int size) => Op(0, size == 8, 0x38, 0xF0, (int)d, m);
    /// <summary>Stores 4 or 8 bytes in reverse order (<c>movbe</c>).</summary>
    public void StoreSwapped(Mem m, Gpr s, int size) => Op(0, size == 8, 0x38, 0xF1, (int)s, m);
    /// <summary>Copies bit <paramref name="bit"/> of <paramref name="s"/> into the carry flag (<c>bt</c>).</summary>
    public void BitTest(Gpr s, int bit) {
        Op(0, true, 1, 0xBA, 4, s);
        Byte(bit);
    }
    public void SetCarry() => Byte(0xF9);

    public void Set(Cc c, Gpr d) {
        Op(0, false, 1, 0x90 | (int)c, 0, d, d >= Gpr.Rsp);
        Extend(d, d, 1, false);
    }

    /// <summary>Writes 0 or 1 into the low byte of <paramref name="d"/> according to <paramref name="c"/>, leaving upper bytes unchanged.</summary>
    public void SetByte(Cc c, Gpr d) => Op(0, false, 1, 0x90 | (int)c, 0, d, d >= Gpr.Rsp);
    public void AndByte(Gpr d, Gpr s) => Op(0, false, 0, 0x22, (int)d, s, d >= Gpr.Rsp || s >= Gpr.Rsp);
    public void OrByte(Gpr d, Gpr s) => Op(0, false, 0, 0x0A, (int)d, s, d >= Gpr.Rsp || s >= Gpr.Rsp);
    public void Select(Cc c, Gpr d, Gpr s) => Op(0, true, 1, 0x40 | (int)c, (int)d, s);
    public void Select(Cc c, Gpr d, Mem s) => Op(0, true, 1, 0x40 | (int)c, (int)d, s);

    // ---- control

    public void Return() {
        Byte(0xC3);
        holding = 0;
    }
    public void Trap() => Byte(0xCC);
    /// <summary>Emits <c>ud1</c> to trap. The memory operand identifies the message, RIP-relative for a symbol.</summary>
    public void Fault(Mem at) => Op(0, false, 1, 0xB9, 0, at);
    public void Call(Symbol function) {
        Byte(0xE8);
        fixups.Add(new Fixup(code.Count, code.Count + 4, function));
        Int32(0);
    }
    public void Call(Mem target) => Op(0, false, 0, 0xFF, 2, target);
    public void Call(Gpr target) => Op(0, false, 0, 0xFF, 2, target);

    // ---- scalar single precision

    public void Move(Xmm d, Xmm s) {
        if (d != s && Wide) {
            Whole(0x6F, d, 0, s);
        } else if (d != s) {
            Op(0, false, 1, 0x28, (int)d, (Gpr)s);
        }
    }

    public void Load(Xmm d, Mem m) => Op(0xF3, false, 1, 0x10, (int)d, m);
    public void Store(Mem m, Xmm s) => Op(0xF3, false, 1, 0x11, (int)s, m);
    public void Move(Xmm d, Gpr s) => Op(0x66, false, 1, 0x6E, (int)d, s);
    public void Move(Gpr d, Xmm s) => Op(0x66, false, 1, 0x7E, (int)s, d);
    public void Arith(Sse op, Xmm d, Xmm s) => Op(0xF3, false, 1, (int)op, (int)d, (Gpr)s);
    public void Compare(Xmm a, Xmm b) => Op(0, false, 1, 0x2E, (int)a, (Gpr)b);
    /// <summary>Converts signed 64-bit integer <paramref name="s"/> to nearest <c>float32</c> in <paramref name="d"/>.</summary>
    public void Convert(Xmm d, Gpr s) => Op(0xF3, true, 1, 0x2A, (int)d, s);
    public void Sqrt(Xmm d, Xmm s) => Op(0xF3, false, 1, 0x51, (int)d, (Gpr)s);

    // Truncates the binary64 estimate of <c>scale / sqrt(input)</c> to a signed integer. The scale register holds binary64 bits.
    public void EstimateReciprocalRoot(Gpr d, Gpr input, Gpr scale) {
        const int x = (int)Xmm.X15, y = (int)Xmm.X14;
        Zero(Xmm.X15);
        Op(0xF2, true, 1, 0x2A, x, input);
        Op(0xF2, false, 1, 0x51, x, (Gpr)x);
        MoveWord(Xmm.X14, scale);
        Op(0xF2, false, 1, 0x5E, y, (Gpr)x);
        Op(0xF2, true, 1, 0x2C, (int)d, (Gpr)y);
    }

    // Zero xmm15 first to break cvtsi2sd's false dependency on upper lanes.
    public void EstimateRoot(Gpr d, Gpr input, Xmm? scale = null, bool nearest = false, Gpr? low = null, bool single = false) {
        const int x = (int)Xmm.X15;
        var prefix = single ? 0xF3 : 0xF2;
        Zero(Xmm.X15);
        Op(prefix, true, 1, 0x2A, x, input);
        if (scale is { } s) Op(prefix, false, 1, 0x59, x, (Gpr)s);
        if (low is { } l) {
            Zero(Xmm.X14);
            Op(prefix, true, 1, 0x2A, (int)Xmm.X14, l);
            Op(prefix, false, 1, 0x58, x, (Gpr)Xmm.X14);
        }
        Op(prefix, false, 1, 0x51, x, (Gpr)x);
        Op(prefix, true, 1, nearest ? 0x2D : 0x2C, (int)d, (Gpr)x);
    }
    public void Zero(Xmm d) => Op(0, false, 1, 0x57, (int)d, (Gpr)d);
    /// <summary>pcmpeqd d, d: every bit of the low lane set.</summary>
    public void Ones(Xmm d) => Op(0x66, false, 1, 0x76, (int)d, (Gpr)d);
    // ---- four u32 (SSE4.1 and SSSE3, two operands: the first is changed)

    public void LoadAll(Xmm d, Mem m) => Op(0, false, 1, 0x10, (int)d, m);
    /// <summary>Encodes packed SSE using the high byte of <paramref name="opcode"/> as the optional escape after <c>66 0F</c>.</summary>
    public void Packed(int opcode, Xmm d, Xmm s) => Op(0x66, false, opcode > 0xFF ? opcode >> 8 : 1, opcode & 0xFF, (int)d, (Gpr)s);
    void Packed(int escape, int opcode, int reg, Gpr rm, int immediate, bool wide = false, int prefix = 0x66) {
        Op(prefix, wide, escape, opcode, reg, rm);
        Byte(immediate);
    }
    public void Shuffle(Xmm d, Xmm s, int lanes) => Packed(1, 0x70, (int)d, (Gpr)s, lanes);
    /// <summary>Fills the low two result lanes from <paramref name="d"/> and the high two from <paramref name="s"/> as selected by <paramref name="lanes"/> (<c>shufps</c>).</summary>
    public void Halves(Xmm d, Xmm s, int lanes) => Packed(1, 0xC6, (int)d, (Gpr)s, lanes, prefix: 0);
    /// <summary>Extracts 16 bytes starting <paramref name="bytes"/> into <c>d:s</c> (<c>palignr</c>).</summary>
    public void Align(Xmm d, Xmm s, int bytes) => Packed(0x3A, 0x0F, (int)d, (Gpr)s, bytes);
    public void ShiftLanes(Xmm d, int count, bool left) => Packed(1, 0x72, left ? 6 : 2, (Gpr)d, count);
    public void Insert(Xmm d, Gpr s, int lane) => Packed(0x3A, 0x22, (int)d, s, lane);
    public void Lane(Gpr d, Xmm s, int lane) {
        if (lane == 0) {
            Move(d, s);
        } else {
            Packed(0x3A, 0x16, (int)s, d, lane);
        }
    }
    /// <summary>Copies 64-bit <paramref name="s"/> into the low lane of <paramref name="d"/>, zeroing the upper lane (<c>movq</c>).</summary>
    public void MoveWord(Xmm d, Gpr s) => Op(0x66, true, 1, 0x6E, (int)d, s);
    /// <summary>Inserts 64-bit <paramref name="s"/> into the high lane of <paramref name="d"/> (<c>pinsrq</c>).</summary>
    public void InsertWord(Xmm d, Gpr s) => Packed(0x3A, 0x22, (int)d, s, 1, wide: true);
    /// <summary>Copies the low 64-bit lane of <paramref name="s"/> into <paramref name="d"/> (<c>movq</c>).</summary>
    public void MoveWord(Gpr d, Xmm s) => Op(0x66, true, 1, 0x7E, (int)s, d);
    /// <summary>Copies the high 64-bit lane of <paramref name="s"/> into <paramref name="d"/> (<c>pextrq</c>).</summary>
    public void HighWord(Gpr d, Xmm s) => Packed(0x3A, 0x16, (int)s, d, 1, wide: true);
    /// <summary>Computes the carryless 64×64→128-bit product of the low lanes of <paramref name="d"/> and <paramref name="s"/> into <paramref name="d"/> (<c>pclmulqdq</c>).</summary>
    public void MultiplyCarryless(Xmm d, Xmm s) => Packed(0x3A, 0x44, (int)d, (Gpr)s, 0);
    /// <summary>Updates CRC-32C in the low 32 bits of <paramref name="d"/> with 8 bytes from <paramref name="s"/>, zero-extending to 64 bits.</summary>
    public void Crc32(Gpr d, Gpr s) => Op(0xF2, true, 0x38, 0xF1, (int)d, s);
    public void Crc32(Gpr d, Mem s) => Op(0xF2, true, 0x38, 0xF1, (int)d, s);
    /// <summary>Encodes a SHA-NI instruction (<c>0F 38 CB..CD</c>); <c>sha256rnds2</c> implicitly reads <c>xmm0</c>.</summary>
    public void Sha256(int opcode, Xmm d, Xmm s) => Op(0, false, 0x38, opcode, (int)d, (Gpr)s);
    public void CpuId() { Byte(0x0F); Byte(0xA2); }
    public void Xgetbv() { Byte(0x0F); Byte(0x01); Byte(0xD0); }
    public void StoreAll(Mem m, Xmm s) => Op(0, false, 1, 0x11, (int)s, m);
    public void SaveAligned(Mem m, Xmm s) => Op(0, false, 1, 0x29, (int)s, m);
    public void RestoreAligned(Xmm d, Mem m) => Op(0, false, 1, 0x28, (int)d, m);
    public void SaveControl(Mem m) => Op(0, false, 1, 0xAE, 3, m);
    public void LoadControl(Mem m) => Op(0, false, 1, 0xAE, 2, m);

    // ---- four u64 (AVX2, VEX.256.66: three operands, at any address)

    /// <summary>
    /// Enables full YMM register copies and VEX forms for eligible SSE instructions. Preserving dirty upper halves
    /// with legacy SSE cost 80 ns per instruction on Steam Deck Zen 2.
    /// </summary>
    public bool Wide { get; init; }

    /// <summary>Emits the 3-byte VEX prefix and opcode. <paramref name="whole"/> sets the L bit for 256-bit vector operations.</summary>
    void Vex(int prefix, bool w, int escape, int opcode, int reg, int first, int index, int rm, bool whole) {
        Byte(0xC4);
        Byte((reg < 8 ? 0x80 : 0) | (index < 8 ? 0x40 : 0) | (rm < 8 ? 0x20 : 0) | escape switch { 1 => 1, 0x38 => 2, _ => 3 });
        Byte((w ? 0x80 : 0) | (~first & 15) << 3 | (whole ? 4 : 0) | prefix switch { 0 => 0, 0x66 => 1, 0xF3 => 2, _ => 3 });
        Byte(opcode);
    }

    void Vex(int prefix, bool w, int escape, int opcode, int reg, int first, Gpr rm, bool whole = false) {
        Vex(prefix, w, escape, opcode, reg, first, 0, (int)rm, whole);
        Direct(reg, (int)rm);
    }

    void Vex(int prefix, bool w, int escape, int opcode, int reg, int first, Mem m, bool whole = false, int trailing = 0) {
        m = Plain(m);
        Vex(prefix, w, escape, opcode, reg, first, (int)(m.Index ?? 0), m.Symbol is null ? (int)m.Base : 0, whole);
        Address(reg, m, trailing);
    }

    /// <summary>Tests whether this encoder uses the VEX form in wide mode. SHA-NI has no VEX form.</summary>
    static bool OnVectors(int escape, int opcode) => escape switch {
        1 => opcode is 0x10 or 0x11 or >= 0x28 and <= 0x2F or >= 0x50 and <= 0x7F or 0xC6 or >= 0xD0,
        0x38 or 0x3A => opcode < 0xC0,
        _ => false,
    };

    /// <summary>Returns the source register before inversion for VEX.vvvv, using zero when the field is reserved (as for <c>vptest</c>, whose
    /// vvvv must be 1111b or it raises #UD).</summary>
    static int First(int escape, int opcode, int reg) => (escape, opcode) is (1, 0x10 or 0x11 or 0x28 or 0x29 or >= 0x2C and <= 0x2F or 0x5B or 0x6E or 0x6F or 0x70 or 0x7E or 0x7F or 0xD6) or (0x3A, >= 0x14 and <= 0x17) or (0x38, 0x17) ? 0 : reg;

    /// <summary>Encodes a 256-bit VEX <c>0F xx</c> or <c>0F 38 xx</c> (when <paramref name="opcode"/> &gt; <c>0xFF</c>) instruction.</summary>
    public void Whole(int opcode, Xmm d, Xmm x, Xmm y) => Vex(0x66, false, opcode > 0xFF ? 0x38 : 1, opcode & 0xFF, (int)d, (int)x, (Gpr)y, true);
    void Whole(int opcode, Xmm r, Mem m) => Vex(0x66, false, 1, opcode, (int)r, 0, m, true);
    void Whole(int escape, int opcode, int reg, int first, Xmm rm, int immediate, bool w = false) {
        Vex(0x66, w, escape, opcode, reg, first, (Gpr)rm, true);
        Byte(immediate);
    }
    public void LoadWhole(Xmm d, Mem m) => Whole(0x10, d, m);
    public void StoreWhole(Mem m, Xmm s) => Whole(0x11, s, m);
    /// <summary>Shifts each lane of <paramref name="size"/> bytes, 2, 4 or 8, by a constant (<c>vpsllw</c> to <c>vpsrlq</c>).</summary>
    public void ShiftEach(Xmm d, Xmm s, int count, bool left, int size) => Whole(1, size switch { 2 => 0x71, 4 => 0x72, 8 => 0x73, _ => throw new ArgumentOutOfRangeException(nameof(size)) }, left ? 6 : 2, (int)d, s, count);
    /// <summary>Takes the lower lane of each two of <paramref name="size"/> bytes, 2 or 4, from <paramref name="s"/>, and the upper one from <paramref name="upper"/> (<c>vpblendw</c>, <c>vpblendd</c>).</summary>
    public void LowerOfPairs(Xmm d, Xmm upper, Xmm s, int size) => Whole(0x3A, size == 2 ? 0x0E : 0x02, (int)d, (int)upper, s, 0x55);
    /// <summary>Permutes four 64-bit lanes with <c>vpshufd</c> when both halves use the same within-half permutation, otherwise <c>vpermq</c>.</summary>
    public void ShuffleWords(Xmm d, Xmm s, int lanes) {
        var (x, y) = (lanes & 3, lanes >> 2 & 3);
        if ((x | y) < 2 && lanes >> 4 == (lanes & 15 | 0b1010)) {
            Whole(1, 0x70, (int)d, 0, s, (x == 0 ? 0b0100 : 0b1110) | (y == 0 ? 0b0100 : 0b1110) << 4);
        } else {
            Whole(0x3A, 0x00, (int)d, 0, s, lanes, w: true);
        }
    }
    /// <summary>Copies the first <paramref name="size"/> bytes of <paramref name="s"/> into each lane (<c>vpbroadcastb</c> to <c>vpbroadcastq</c>).</summary>
    public void Broadcast(Xmm d, Xmm s, int size) => Whole(size switch { 1 => 0x3878, 2 => 0x3879, 4 => 0x3858, _ => 0x3859 }, d, 0, s);
    /// <summary>Takes each byte of <paramref name="x"/> where the top bit of the byte in <paramref name="mask"/> is set, and of <paramref name="y"/> elsewhere (<c>vpblendvb</c>).</summary>
    public void Blend(Xmm d, Xmm mask, Xmm x, Xmm y) => Whole(0x3A, 0x4C, (int)d, (int)y, x, (int)mask << 4);
    /// <summary>Gathers the top bit of each of 32 bytes (<c>vpmovmskb</c>).</summary>
    public void TopBits(Gpr d, Xmm s) => Vex(0x66, false, 1, 0xD7, (int)d, 0, (Gpr)s, true);
    /// <summary>Takes the lesser of each two lanes of <paramref name="size"/> bytes in 16 bytes (<c>vpminub</c>, <c>vpminuw</c>, <c>vpminud</c>).</summary>
    public void Least(Xmm d, Xmm x, Xmm y, int size) => Vex(0x66, false, size == 1 ? 1 : 0x38, size switch { 1 => 0xDA, 2 => 0x3A, _ => 0x3B }, (int)d, (int)x, (Gpr)y);
    /// <summary>Moves the upper byte of each of 8 pairs to the lower one, and clears it (<c>vpsrlw</c>).</summary>
    public void NextBytes(Xmm d, Xmm s) {
        Vex(0x66, false, 1, 0x71, 2, (int)d, (Gpr)s);
        Byte(8);
    }
    /// <summary>Finds the least of 8 numbers of 16 bits, and behind it its place (<c>vphminposuw</c>).</summary>
    public void LeastPair(Xmm d, Xmm s) => Vex(0x66, false, 0x38, 0x41, (int)d, 0, (Gpr)s);
    public void UpperHalf(Xmm d, Xmm s) => Whole(0x3A, 0x39, (int)s, 0, d, 1);
    public void Join(Xmm d, Xmm low, Xmm high) => Whole(0x3A, 0x38, (int)d, (int)low, high, 1);
    /// <summary>Emits <c>vzeroupper</c> to avoid SSE transition penalties in callers/callees while upper YMM lanes are dirty.</summary>
    public void ClearUppers() { Byte(0xC5); Byte(0xF8); Byte(0x77); }

    // ---- ISA 2 (EVEX: vectors of 16, 32 or 64 bytes, three operands, no masks). Only registers 0 to 15 are named, as VEX reaches no others.

    /// <summary>Emits the 4-byte EVEX prefix and opcode (Intel SDM vol. 2, §2.7.1), whose length field is <paramref name="bytes"/>. Registers are stored inverted.</summary>
    void Evex(int prefix, bool w, int escape, int opcode, int reg, int first, int index, int rm, int bytes) {
        Byte(0x62);
        Byte((reg < 8 ? 0x80 : 0) | (index < 8 ? 0x40 : 0) | (rm < 8 ? 0x20 : 0) | 0x10 | escape switch { 1 => 1, 0x38 => 2, _ => 3 });
        Byte((w ? 0x80 : 0) | (~first & 15) << 3 | 4 | prefix switch { 0 => 0, 0x66 => 1, 0xF3 => 2, _ => 3 });
        Byte(bytes switch { 16 => 0, 32 => 0x20, 64 => 0x40, _ => throw new ArgumentException("a vector has 16, 32 or 64 bytes") } | 8);
        Byte(opcode);
    }

    void Evex(int prefix, bool w, int escape, int opcode, int reg, int first, Xmm rm, int bytes) {
        Evex(prefix, w, escape, opcode, reg, first, 0, (int)rm, bytes);
        Direct(reg, (int)rm);
    }

    void Evex(int prefix, bool w, int escape, int opcode, int reg, int first, Mem m, int bytes, int trailing = 0) {
        m = Plain(m);
        Evex(prefix, w, escape, opcode, reg, first, (int)(m.Index ?? 0), m.Symbol is null ? (int)m.Base : 0, bytes);
        Address(reg, m, trailing, bytes);
    }

    /// <summary>
    /// Computes any bitwise function of three vectors into the first (<c>vpternlogd</c>/<c>vpternlogq</c>): bit <c>4 × d + 2 × x + y</c> of
    /// <paramref name="table"/> for the bits <c>d</c>, <c>x</c> and <c>y</c> of the three. Without a mask the two forms do the same.
    /// </summary>
    public void Ternary(Xmm d, Xmm x, Xmm y, byte table, int bytes, bool words) {
        Evex(0x66, words, 0x3A, 0x25, (int)d, (int)x, y, bytes);
        Byte(table);
    }
    public void Ternary(Xmm d, Xmm x, Mem y, byte table, int bytes, bool words) {
        Evex(0x66, words, 0x3A, 0x25, (int)d, (int)x, y, bytes, trailing: 1);
        Byte(table);
    }
    /// <summary>Copies a vector of 64 bytes (<c>vmovdqa64</c>), or loads or stores one at any address (<c>vmovdqu64</c>).</summary>
    public void MoveFull(Xmm d, Xmm s) => Evex(0x66, true, 1, 0x6F, (int)d, 0, s, 64);
    public void LoadFull(Xmm d, Mem m) => Evex(0xF3, true, 1, 0x6F, (int)d, 0, m, 64);
    public void StoreFull(Mem m, Xmm s) => Evex(0xF3, true, 1, 0x7F, (int)s, 0, m, 64);

    // ---- layout

    /// <summary>Canonical multi-byte NOP encodings of length 1..=8 (Intel SDM vol. 2, "NOP").</summary>
    static readonly byte[][] Nothing = [
        [0x90], [0x66, 0x90], [0x0F, 0x1F, 0x00], [0x0F, 0x1F, 0x40, 0x00], [0x0F, 0x1F, 0x44, 0x00, 0x00], [0x66, 0x0F, 0x1F, 0x44, 0x00, 0x00],
        [0x0F, 0x1F, 0x80, 0x00, 0x00, 0x00, 0x00], [0x0F, 0x1F, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00],
    ];

    /// <summary>Relaxes branch encodings, aligns loops, and returns final code bytes, adjusted fixups, and a position-remapping function.</summary>
    public (byte[] Code, List<Fixup> Fixups, Func<int, int> Place) Finish() {
        var longForm = new bool[branches.Count];
        var starts = new int[branches.Count + 1];  // Cumulative variable-size bytes before entry i.
        // Index of the last back-edge branch targeting each aligned loop header.
        var turns = branches.Select((b, i) => b.Target != ToLine || loops.FindIndex(l => branchesBefore[l.Label] == i + 1) is not (>= 0 and var l) ? -1 : branches.FindLastIndex(x => x.Target == loops[l].Label)).ToArray();
        int Size(int i) => branches[i].Target == ToLine ? ToStart(i, branches[i].At + starts[i]) : longForm[i] ? branches[i].Condition is null ? 5 : 6 : 2;
        int ToStart(int i, int at) {
            var pad = 15 & -at;
            var left = 64 - (at + pad & 63);
            return pad + (Short(i) > left ? left : 0);
        }
        // Returns loop body length in bytes if <= 40, else 0.
        int Short(int i) {
            var size = turns[i] < 0 ? 0 : branches[turns[i]].At - branches[i].At + Enumerable.Range(i + 1, turns[i] - i).Sum(Size);
            return size <= 40 ? size : 0;
        }
        for (var grown = true; grown;) {
            for (var i = 0; i < branches.Count; i++) {
                starts[i + 1] = starts[i] + Size(i);
            }
            grown = false;
            for (var i = 0; i < branches.Count; i++) {
                if (longForm[i] || branches[i].Target == ToLine) {
                    continue;
                }
                var distance = Target(i) - (branches[i].At + starts[i] + 2);
                if (distance is < -128 or > 127) {
                    longForm[i] = true;
                    grown = true;
                }
            }
        }
        int Target(int i) => Where(branches[i].Target);
        int Where(int label) => labels[label] < 0 ? throw new InvalidOperationException("a branch's label was never bound") : labels[label] + starts[branchesBefore[label]];
        Loops = [.. loops.Select(l => (Where(l.Label), l.Turns))];
        Hints = new([.. guessed.Select(i => branches[i].At + starts[i])], [.. seldom.Select(Where)], [.. widths.Select(q => (q.At + starts[q.Branches], q.Bits))],
            [.. taken.Select(t => (branches[t.Branch].At + starts[t.Branch], t.Share))], [.. usual.Select(u => (Where(u.Label), u.Turns))]);
        Line = Enumerable.Range(0, branches.Count).Any(i => branches[i].Target == ToLine && Short(i) > 0) ? 64 : 16;
        var output = new List<byte>(code.Count + starts[^1]);
        var at = 0;
        for (var i = 0; i < branches.Count; i++) {
            var (position, condition, _) = branches[i];
            output.AddRange(code.GetRange(at, position - at));
            at = position;
            if (branches[i].Target == ToLine) {
                for (var left = Size(i); left > 0; left -= Math.Min(left, 8)) {
                    output.AddRange(Nothing[Math.Min(left, 8) - 1]);
                }
                continue;
            }
            var distance = Target(i) - (output.Count + Size(i));
            if (!longForm[i]) {
                output.Add((byte)(condition is { } c ? 0x70 | (int)c : 0xEB));
                output.Add((byte)distance);
                continue;
            }
            if (condition is { } far) {
                output.Add(0x0F);
                output.Add((byte)(0x80 | (int)far));
            } else {
                output.Add(0xE9);
            }
            output.AddRange(BitConverter.GetBytes(distance));
        }
        output.AddRange(code.GetRange(at, code.Count - at));
        // Shift offsets by preceding variable-size entries; `after` advances past entries at the same offset (fixups precede them).
        int Moved(int p, bool after) {
            var n = 0;
            while (n < branches.Count && (branches[n].At < p || after && branches[n].At == p)) {
                n++;
            }
            return p + starts[n];
        }
        return ([.. output], [.. fixups.Select(f => f with { At = Moved(f.At, false), Next = Moved(f.At, false) + (f.Next - f.At) })], p => Moved(p, true));
    }
}
