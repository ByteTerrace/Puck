using System.Buffers.Binary;

namespace Puck.Compiler.X64;

public enum Gpr : byte { Rax, Rcx, Rdx, Rbx, Rsp, Rbp, Rsi, Rdi, R8, R9, R10, R11, R12, R13, R14, R15 }
public enum Xmm : byte { X0, X1, X2, X3, X4, X5, X6, X7, X8, X9, X10, X11, X12, X13, X14, X15 }

/// <summary>The two-operand integer operations, by their opcode extension (Intel SDM vol. 2, "ADD" and its kin).</summary>
public enum Alu : byte { Add, Or, Adc, Sbb, And, Sub, Xor, Cmp }
public enum Shift : byte { Left = 4, Right = 5, ArithmeticRight = 7 }
/// <summary>Condition codes, by their encoding.</summary>
public enum Cc : byte { Overflow, NoOverflow, Below, AboveEqual, Equal, NotEqual, BelowEqual, Above, Sign, NoSign, Parity, NoParity, Less, GreaterEqual, LessEqual, Greater }
/// <summary>Scalar single operations, by opcode.</summary>
public enum Sse : byte { Add = 0x58, Mul = 0x59, Sub = 0x5C, Min = 0x5D, Div = 0x5E, Max = 0x5F }

/// <summary>What a rip-relative reference names; the linker knows where each lies.</summary>
public enum SymbolKind : byte { Function, Table, Import, Cell }
public readonly record struct Symbol(SymbolKind Kind, string Name);

/// <summary>
/// An address: <c>[base + index × scale + disp]</c>, or a place <c>disp</c> past a symbol by <c>rip</c>. There is no absolute form,
/// so code cannot hold an address (spec/image.md §3).
/// </summary>
public readonly record struct Mem(Gpr Base, int Disp, Gpr? Index = null, byte Scale = 1, Symbol? Symbol = null) {
    public static Mem Of(Symbol s) => new(Gpr.Rax, 0, null, 1, s);
}

/// <summary>A 32-bit displacement to patch once the sections are placed: at <see cref="At"/>, counted from <see cref="Next"/>, to the byte <see cref="Past"/> into the target.</summary>
public readonly record struct Fixup(int At, int Next, Symbol Target, int Past = 0);

public readonly record struct Label(int Id);

/// <summary>
/// A typed x86-64 encoder (Intel SDM vol. 2): a register, an xmm register and an address are different types, so an
/// operand that does not encode does not compile. Branches take labels and are sized at the end, each starting short and
/// growing only when its target is out of reach (Szymanski, <i>Assembling Code for Machines with Span-Dependent
/// Instructions</i>, 1978); growth is monotonic, so it ends.
/// </summary>
public sealed class Assembler {
    readonly List<byte> code = [];
    readonly List<Fixup> fixups = [];
    readonly List<int> labels = [];
    /// <summary>
    /// What has no size yet, in order: where the bytes so far stand, and a branch's condition (null: jmp) and target; or, with no target,
    /// the room up to the next 16-byte line.
    /// </summary>
    readonly List<(int At, Cc? Condition, int Target)> branches = [];
    const int ToLine = -1;

    /// <summary>Bytes so far, without the branches, whose size is not yet known.</summary>
    public int Position => code.Count;

    public Label NewLabel() {
        labels.Add(-1);
        return new Label(labels.Count - 1);
    }

    readonly Dictionary<int, int> branchesBefore = [];
    readonly List<(int Label, ulong Turns)> loops = [];
    readonly List<int> guessed = [], seldom = [];
    readonly List<(int At, int Branches, int Bits)> quotients = [];
    /// <summary>Where each loop starts in the finished bytes, and its turns.</summary>
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; private set; } = [];
    public Hints Hints { get; private set; } = Hints.None;
    /// <summary>Whether what is written from now on seldom runs.</summary>
    public bool Seldom { get; set; }
    /// <summary>The line of 16 or 64 bytes that the finished bytes have to begin on.</summary>
    public int Line { get; private set; } = 16;

    /// <summary>Puts a label here, the start of a loop of at most so many turns where that is given.</summary>
    public void Bind(Label l, ulong turns = 0, bool seldom = false) {
        if (seldom || Seldom) {
            this.seldom.Add(l.Id);
        }
        if (turns > 0) {
            loops.Add((l.Id, turns));
        }
        labels[l.Id] = code.Count;
        branchesBefore[l.Id] = branches.Count;
        left = default;
    }

    /// <summary>Whether a label's place lies behind.</summary>
    public bool Bound(Label l) => labels[l.Id] >= 0;

    /// <summary>
    /// A loop begins here, on a line of 16 bytes. One of at most 40 bytes lies in one line of 64 too, for the processor gives what it has decoded by such
    /// lines, and a turn over two of them takes a cycle more.
    /// </summary>
    public void Align() => branches.Add((code.Count, null, ToLine));

    public void Jump(Label l) => branches.Add((code.Count, null, l.Id));
    public void Jump(Cc c, Label l, bool guessed = false) {
        if (guessed) {
            this.guessed.Add(branches.Count);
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

    /// <summary>An instruction's constant, in one byte or in four.</summary>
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

    /// <summary>ModRM, SIB and displacement; <paramref name="trailing"/> is the immediate's size after them.</summary>
    void Address(int reg, Mem m, int trailing = 0) {
        reg = (reg & 7) << 3;
        if (m.Symbol is { } s) {
            Byte(reg | 5);
            fixups.Add(new Fixup(code.Count, code.Count + 4 + trailing, s, m.Disp));
            Int32(0);
            return;
        }
        var b = (int)m.Base & 7;
        var mod = m.Disp == 0 && b != 5 ? 0 : m.Disp is >= -128 and <= 127 ? 0x40 : 0x80;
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
            Byte(m.Disp);
        } else if (mod == 0x80) {
            Int32(m.Disp);
        }
    }

    /// <summary>One instruction with a register and an address or register operand.</summary>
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
            Op(0, true, 0, 0x8B, (int)d, s);
        }
    }

    /// <summary>Copies the low 32 bits and clears the rest.</summary>
    public void Move32(Gpr d, Gpr s) => Op(0, false, 0, 0x8B, (int)d, s);

    /// <summary>A constant, in the shortest form that leaves the flags alone.</summary>
    public void Move(Gpr d, ulong v) {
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

    /// <summary>Loads 1, 2, 4 or 8 bytes, extended to 64 bits.</summary>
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

    /// <summary>Extends a register's low 1, 2 or 4 bytes to 64 bits.</summary>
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

    /// <summary>Stores a 32-bit constant, sign-extended to 64 bits when <paramref name="size"/> is 8.</summary>
    public void Store(Mem m, int v, int size) {
        Op(0, size == 8, 0, 0xC7, 0, m, 4);
        Int32(v);
    }

    // ---- indivisible reads and writes of 4 or 8 bytes: each is a full barrier (Intel SDM vol. 3 §9.2.3.9)

    /// <summary>r and the memory trade words; xchg with memory locks by itself.</summary>
    public void Exchange(Mem m, Gpr r, int size) => Op(0, size == 8, 0, 0x87, (int)r, m);
    /// <summary>The memory takes the sum, and r the word it held (lock xadd).</summary>
    public void LockedAdd(Mem m, Gpr r, int size) => Op(0xF0, size == 8, 1, 0xC1, (int)r, m);
    /// <summary>The memory takes r if it held rax's word; rax then holds the word it held (lock cmpxchg).</summary>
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

    /// <summary>The register whose sign and whose being 0 the flags say, up to that place: what the last operation made.</summary>
    (int Until, Gpr Of, bool Wide) left;
    void Leaves(Alu op, Gpr d, bool wide) => left = op == Alu.Cmp ? default : (code.Count, d, wide);

    /// <summary>Asks the flags for the sign of a register and for its being 0, and for nothing else: the operation that made it may have left both.</summary>
    public void SignOf(Gpr d, bool wide = true) {
        if (left != (code.Count, d, wide)) {
            Test(d, d, wide);
        }
    }

    /// <summary>A word of 1, 4 or 8 bytes in memory op= a constant, which an 8-byte one takes extended from 32 bits; a compare only reads it.</summary>
    public void Arith(Alu op, Mem d, int v, int size = 8) {
        var small = size == 1 || Small(v);
        Op(0, size == 8, 0, size == 1 ? 0x80 : small ? 0x83 : 0x81, (int)op, d, small ? 1 : 4);
        Immediate(v, small);
    }

    /// <summary>The same with a register.</summary>
    public void Arith(Alu op, Mem d, Gpr s, int size) => Op(0, size == 8, 0, (int)op << 3 | (size == 1 ? 0 : 1), (int)s, d, 0, size == 1 && s >= Gpr.Rsp);

    public void And32(Gpr d, int v) => Arith(Alu.And, d, v, wide: false);

    public void Test(Gpr a, Gpr b, bool wide = true) => Op(0, wide, 0, 0x85, (int)b, a);
    public void Test(Mem a, Gpr b, int size) => Op(0, size == 8, 0, size == 1 ? 0x84 : 0x85, (int)b, a, 0, size == 1 && b >= Gpr.Rsp);

    /// <summary>The bits a word in memory shares with a constant, which an 8-byte word takes extended from 32 bits.</summary>
    public void Test(Mem a, int bits, int size) {
        Op(0, size == 8, 0, size == 1 ? 0xF6 : 0xF7, 0, a, size == 1 ? 1 : 4);
        Immediate(bits, size == 1);
    }

    /// <summary>The same of a register: its low byte, its low half, or all of it with the constant extended.</summary>
    public void Test(Gpr a, int bits, int size) {
        Op(0, size == 8, 0, size == 1 ? 0xF6 : 0xF7, 0, a, size == 1 && a >= Gpr.Rsp);
        Immediate(bits, size == 1);
    }
    /// <summary>Reads four bytes and sets flags: a stack probe's touch.</summary>
    public void Touch(Mem m) => Op(0, false, 0, 0x85, 0, m);
    public void Zero(Gpr d) => Op(0, false, 0, 0x33, (int)d, d);
    public void Multiply(Gpr d, Gpr s, bool wide = true) => Op(0, wide, 1, 0xAF, (int)d, s);
    public void Multiply(Gpr d, Mem s, bool wide = true) => Op(0, wide, 1, 0xAF, (int)d, s);
    public void Multiply(Gpr d, Gpr s, int v, bool wide = true) {
        Op(0, wide, 0, Small(v) ? 0x6B : 0x69, (int)d, s);
        Immediate(v, Small(v));
    }
    /// <summary>rdx:rax = rax × s.</summary>
    public void MultiplyWide(Gpr s, bool signed) => Op(0, true, 0, 0xF7, signed ? 5 : 4, s);
    public void MultiplyWide(Mem s, bool signed) => Op(0, true, 0, 0xF7, signed ? 5 : 4, s);
    /// <summary>rax, rdx = rdx:rax ÷ s, its remainder. The quotient mostly has so many <paramref name="bits"/>, by which it takes its time.</summary>
    public void Divide(Gpr s, bool signed, int bits, bool wide = true) {
        quotients.Add((code.Count, branches.Count, bits));
        Op(0, wide, 0, 0xF7, signed ? 7 : 6, s);
    }
    public void Negate(Gpr d) => Op(0, true, 0, 0xF7, 3, d);
    public void Not(Gpr d, bool wide = true) => Op(0, wide, 0, 0xF7, 2, d);
    /// <summary>rdx = the sign of rax (cqo, or cdq for the low halves).</summary>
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

    /// <summary>Shifts by a register without touching flags or rcx (BMI2: shlx, shrx, sarx).</summary>
    public void Shifted(Shift op, Gpr d, Gpr s, Gpr count, bool wide = true) => Vex(op switch { Shift.Left => 0x66, Shift.Right => 0xF2, _ => 0xF3 }, wide, 0x38, 0xF7, (int)d, (int)count, s);

    /// <summary>d = low 64 bits of high:d shifted right (shrd).</summary>
    public void ShiftRightDouble(Gpr d, Gpr high, int count) {
        Op(0, true, 1, 0xAC, (int)high, d);
        Byte(count);
    }

    /// <summary>d = high 64 bits of d:low shifted left (shld).</summary>
    public void ShiftLeftDouble(Gpr d, Gpr low, int count) {
        Op(0, true, 1, 0xA4, (int)low, d);
        Byte(count);
    }

    /// <summary>high:low = rdx × s, unsigned, leaving the flags alone (BMI2's mulx), so a carry can pass it.</summary>
    public void MultiplyWide(Gpr high, Gpr low, Gpr s) => Vex(0xF2, true, 0x38, 0xF6, (int)high, (int)low, s);
    public void MultiplyWide(Gpr high, Gpr low, Mem s) => Vex(0xF2, true, 0x38, 0xF6, (int)high, (int)low, s);

    /// <summary>The zeros above a word's highest one, its width for zero (lzcnt).</summary>
    public void LeadingZeros(Gpr d, Gpr s, int size = 8) => Op(0xF3, size == 8, 1, 0xBD, (int)d, s);
    /// <summary>The zeros below a word's lowest one, its width for zero (tzcnt).</summary>
    public void TrailingZeros(Gpr d, Gpr s, int size) => Op(0xF3, size == 8, 1, 0xBC, (int)d, s);
    public void CountOnes(Gpr d, Gpr s, int size) => Op(0xF3, size == 8, 1, 0xB8, (int)d, s);

    /// <summary>d = ~a and b.</summary>
    public void AndNot(Gpr d, Gpr a, Gpr b, bool wide = true) => Vex(0, wide, 0x38, 0xF2, (int)d, (int)a, b);
    public void AndNot(Gpr d, Gpr a, Mem b, bool wide = true) => Vex(0, wide, 0x38, 0xF2, (int)d, (int)a, b);

    /// <summary>d = a 4 or 8 byte word turned right by a constant, leaving the flags alone (BMI2's rorx).</summary>
    public void RotateRight(Gpr d, Gpr s, int count, int size) {
        Vex(0xF2, size == 8, 0x3A, 0xF0, (int)d, 0, s);
        Byte(count);
    }

    /// <summary>Turns a 4 or 8 byte word by cl, which the processor takes modulo the width (rol, ror).</summary>
    public void RotateByCl(bool right, Gpr d, int size) => Op(0, size == 8, 0, 0xD3, right ? 1 : 0, d);

    /// <summary>The bytes of a 4 or 8 byte word in the other order (bswap).</summary>
    public void SwapBytes(Gpr d, int size) {
        Rex(size == 8, 0, 0, (int)d);
        Byte(0x0F);
        Byte(0xC8 | ((int)d & 7));
    }

    /// <summary>Loads or stores 4 or 8 bytes in the other order (movbe).</summary>
    public void LoadSwapped(Gpr d, Mem m, int size) => Op(0, size == 8, 0x38, 0xF0, (int)d, m);
    public void StoreSwapped(Mem m, Gpr s, int size) => Op(0, size == 8, 0x38, 0xF1, (int)s, m);
    /// <summary>The carry flag takes a register's bit.</summary>
    public void BitTest(Gpr s, int bit) {
        Op(0, true, 1, 0xBA, 4, s);
        Byte(bit);
    }
    public void SetCarry() => Byte(0xF9);

    public void Set(Cc c, Gpr d) {
        Op(0, false, 1, 0x90 | (int)c, 0, d, d >= Gpr.Rsp);
        Extend(d, d, 1, false);
    }

    /// <summary>Sets one byte and leaves the rest of the register.</summary>
    public void SetByte(Cc c, Gpr d) => Op(0, false, 1, 0x90 | (int)c, 0, d, d >= Gpr.Rsp);
    public void AndByte(Gpr d, Gpr s) => Op(0, false, 0, 0x22, (int)d, s, d >= Gpr.Rsp || s >= Gpr.Rsp);
    public void OrByte(Gpr d, Gpr s) => Op(0, false, 0, 0x0A, (int)d, s, d >= Gpr.Rsp || s >= Gpr.Rsp);
    public void Select(Cc c, Gpr d, Gpr s) => Op(0, true, 1, 0x40 | (int)c, (int)d, s);
    public void Select(Cc c, Gpr d, Mem s) => Op(0, true, 1, 0x40 | (int)c, (int)d, s);

    // ---- control

    public void Return() => Byte(0xC3);
    public void Trap() => Byte(0xCC);
    /// <summary>UD1, which no processor runs: the text its operand reaches says where.</summary>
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
    /// <summary>The float32 nearest a signed 64-bit integer.</summary>
    public void Convert(Xmm d, Gpr s) => Op(0xF3, true, 1, 0x2A, (int)d, s);
    public void Sqrt(Xmm d, Xmm s) => Op(0xF3, false, 1, 0x51, (int)d, (Gpr)s);

    // Only an estimate. The scale is supplied as binary64 bits.
    public void EstimateReciprocalRoot(Gpr d, Gpr input, Gpr scale) {
        const int x = (int)Xmm.X15, y = (int)Xmm.X14;
        Zero(Xmm.X15);
        Op(0xF2, true, 1, 0x2A, x, input);
        Op(0xF2, false, 1, 0x51, x, (Gpr)x);
        MoveWord(Xmm.X14, scale);
        Op(0xF2, false, 1, 0x5E, y, (Gpr)x);
        Op(0xF2, true, 1, 0x2C, (int)d, (Gpr)y);
    }

    // Break cvtsi2sd's dependence on the previous scalar's upper lanes.
    public void EstimateRoot(Gpr d, Gpr input, Xmm? scale = null, bool nearest = false, Gpr? low = null) {
        const int x = (int)Xmm.X15;
        Zero(Xmm.X15);
        Op(0xF2, true, 1, 0x2A, x, input);
        if (scale is { } s) Op(0xF2, false, 1, 0x59, x, (Gpr)s);
        if (low is { } l) {
            Zero(Xmm.X14);
            Op(0xF2, true, 1, 0x2A, (int)Xmm.X14, l);
            Op(0xF2, false, 1, 0x58, x, (Gpr)Xmm.X14);
        }
        Op(0xF2, false, 1, 0x51, x, (Gpr)x);
        Op(0xF2, true, 1, nearest ? 0x2D : 0x2C, (int)d, (Gpr)x);
    }
    public void Zero(Xmm d) => Op(0, false, 1, 0x57, (int)d, (Gpr)d);
    // ---- four u32 (SSE4.1 and SSSE3, two operands: the first is changed)

    public void LoadAll(Xmm d, Mem m) => Op(0, false, 1, 0x10, (int)d, m);
    /// <summary>A 66 0F instruction by its opcode, or a 66 0F 38 one by 38 and its opcode.</summary>
    public void Packed(int opcode, Xmm d, Xmm s) => Op(0x66, false, opcode > 0xFF ? opcode >> 8 : 1, opcode & 0xFF, (int)d, (Gpr)s);
    void Packed(int escape, int opcode, int reg, Gpr rm, int immediate, bool wide = false, int prefix = 0x66) {
        Op(prefix, wide, escape, opcode, reg, rm);
        Byte(immediate);
    }
    public void Shuffle(Xmm d, Xmm s, int lanes) => Packed(1, 0x70, (int)d, (Gpr)s, lanes);
    /// <summary>The low two lanes chosen from d, the high two from s (shufps).</summary>
    public void Halves(Xmm d, Xmm s, int lanes) => Packed(1, 0xC6, (int)d, (Gpr)s, lanes, prefix: 0);
    /// <summary>The 16 bytes that begin <paramref name="bytes"/> into s with d after it (palignr).</summary>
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
    /// <summary>The low 8 bytes, the rest cleared; and the high 8 (movq, pinsrq).</summary>
    public void MoveWord(Xmm d, Gpr s) => Op(0x66, true, 1, 0x6E, (int)d, s);
    public void InsertWord(Xmm d, Gpr s) => Packed(0x3A, 0x22, (int)d, s, 1, wide: true);
    public void MoveWord(Gpr d, Xmm s) => Op(0x66, true, 1, 0x7E, (int)s, d);
    public void HighWord(Gpr d, Xmm s) => Packed(0x3A, 0x16, (int)s, d, 1, wide: true);
    /// <summary>The low words of both multiplied without carries, into all of d (pclmulqdq).</summary>
    public void MultiplyCarryless(Xmm d, Xmm s) => Packed(0x3A, 0x44, (int)d, (Gpr)s, 0);
    /// <summary>CRC-32C of the low half of d and the eight bytes of s, into all of d.</summary>
    public void Crc32(Gpr d, Gpr s) => Op(0xF2, true, 0x38, 0xF1, (int)d, s);
    public void Crc32(Gpr d, Mem s) => Op(0xF2, true, 0x38, 0xF1, (int)d, s);
    /// <summary>One of the SHA extensions' steps (0F 38 CB to CD); two rounds read xmm0 besides.</summary>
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
    /// Whether the code holds 32-byte values. A register then moves whole, whatever is in it, and every SSE instruction has its VEX
    /// form: the old one keeps the upper half of what it writes, at 80 ns each on the Deck's Zen 2.
    /// </summary>
    public bool Wide { get; init; }

    /// <summary>An instruction's VEX form: its prefix and escape in three bytes, a further operand, and 16 bytes or 32.</summary>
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
        Vex(prefix, w, escape, opcode, reg, first, (int)(m.Index ?? 0), m.Symbol is null ? (int)m.Base : 0, whole);
        Address(reg, m, trailing);
    }

    /// <summary>Whether an opcode is one of SSE's that has a VEX form; SHA's have none.</summary>
    static bool OnVectors(int escape, int opcode) => escape switch {
        1 => opcode is 0x10 or 0x11 or >= 0x28 and <= 0x2F or >= 0x50 and <= 0x7F or 0xC6 or >= 0xD0,
        0x38 or 0x3A => opcode < 0xC0,
        _ => false,
    };

    /// <summary>The first operand of a VEX form, which SSE's takes from where the result goes; 0 where there is none, which is written the same.</summary>
    static int First(int escape, int opcode, int reg) => (escape, opcode) is (1, 0x10 or 0x11 or 0x28 or 0x29 or >= 0x2C and <= 0x2F or 0x5B or 0x6E or 0x6F or 0x70 or 0x7E or 0x7F or 0xD6) or (0x3A, >= 0x14 and <= 0x17) ? 0 : reg;

    /// <summary>A 0F instruction by its opcode, or a 0F 38 one by 38 and its opcode.</summary>
    public void Whole(int opcode, Xmm d, Xmm x, Xmm y) => Vex(0x66, false, opcode > 0xFF ? 0x38 : 1, opcode & 0xFF, (int)d, (int)x, (Gpr)y, true);
    void Whole(int opcode, Xmm r, Mem m) => Vex(0x66, false, 1, opcode, (int)r, 0, m, true);
    void Whole(int escape, int opcode, int reg, int first, Xmm rm, int immediate, bool w = false) {
        Vex(0x66, w, escape, opcode, reg, first, (Gpr)rm, true);
        Byte(immediate);
    }
    public void LoadWhole(Xmm d, Mem m) => Whole(0x10, d, m);
    public void StoreWhole(Mem m, Xmm s) => Whole(0x11, s, m);
    public void ShiftWords(Xmm d, Xmm s, int count, bool left) => Whole(1, 0x73, left ? 6 : 2, (int)d, s, count);
    /// <summary>The four words in any order: by halves of words where each stays in its half of the register, which is sooner done (vpshufd, vpermq).</summary>
    public void ShuffleWords(Xmm d, Xmm s, int lanes) {
        var (x, y) = (lanes & 3, lanes >> 2 & 3);
        if ((x | y) < 2 && lanes >> 4 == (lanes & 15 | 0b1010)) {
            Whole(1, 0x70, (int)d, 0, s, (x == 0 ? 0b0100 : 0b1110) | (y == 0 ? 0b0100 : 0b1110) << 4);
        } else {
            Whole(0x3A, 0x00, (int)d, 0, s, lanes, w: true);
        }
    }
    public void Broadcast(Xmm d, Xmm s) => Whole(0x3859, d, 0, s);
    public void UpperHalf(Xmm d, Xmm s) => Whole(0x3A, 0x39, (int)s, 0, d, 1);
    public void Join(Xmm d, Xmm low, Xmm high) => Whole(0x3A, 0x38, (int)d, (int)low, high, 1);
    /// <summary>vzeroupper: what other code does to 16 bytes is slow on some processors while the upper halves hold anything.</summary>
    public void ClearUppers() { Byte(0xC5); Byte(0xF8); Byte(0x77); }

    // ---- layout

    /// <summary>One instruction that does nothing, of 1 to 8 bytes (Intel SDM vol. 2, "NOP").</summary>
    static readonly byte[][] Nothing = [
        [0x90], [0x66, 0x90], [0x0F, 0x1F, 0x00], [0x0F, 0x1F, 0x40, 0x00], [0x0F, 0x1F, 0x44, 0x00, 0x00], [0x66, 0x0F, 0x1F, 0x44, 0x00, 0x00],
        [0x0F, 0x1F, 0x80, 0x00, 0x00, 0x00, 0x00], [0x0F, 0x1F, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00],
    ];

    /// <summary>Sizes the branches and gives the bytes, with the fixups moved to where their bytes now lie.</summary>
    public (byte[] Code, List<Fixup> Fixups, Func<int, int> Place) Finish() {
        var longForm = new bool[branches.Count];
        var starts = new int[branches.Count + 1];  // how many branch bytes come before branch i
        // Where a loop begins, the last branch back to there.
        var turns = branches.Select((b, i) => b.Target != ToLine || loops.FindIndex(l => branchesBefore[l.Label] == i + 1) is not (>= 0 and var l) ? -1 : branches.FindLastIndex(x => x.Target == loops[l].Label)).ToArray();
        int Size(int i) => branches[i].Target == ToLine ? ToStart(i, branches[i].At + starts[i]) : longForm[i] ? branches[i].Condition is null ? 5 : 6 : 2;
        int ToStart(int i, int at) {
            var pad = 15 & -at;
            var left = 64 - (at + pad & 63);
            return pad + (Short(i) > left ? left : 0);
        }
        // The bytes of a loop of at most 40, or 0.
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
        Hints = new([.. guessed.Select(i => branches[i].At + starts[i])], [.. seldom.Select(Where)], [.. quotients.Select(q => (q.At + starts[q.Branches], q.Bits))]);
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
        // A position moves by the branches before it, and one right after a branch by that too; a fixup there is the branch's own neighbour, and comes first.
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
