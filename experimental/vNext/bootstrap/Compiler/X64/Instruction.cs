using System.Runtime.InteropServices;

namespace Puck.Compiler.X64;

/// <summary>One x86-64 instruction that the assembler emitted, as <c>src/compiler/instructions.puck</c> reads it.</summary>
public readonly record struct Instruction(int At, int Next, int Map, int Opcode, int Prefix, bool Wide, int Reg, int First, int Rm, bool Memory, int Base, int Index, int Scale, long Disp, long Immediate, int Size) {
    /// <summary>Encoded with a VEX prefix: its first source is <see cref="First"/>, from VEX.vvvv, and an operation does not read its destination.</summary>
    public bool Vex { get; init; }
    /// <summary>Encoded with an EVEX prefix, which only code for ISA 2 has. <see cref="Size"/> is the length of its vectors, 16, 32 or 64 bytes.</summary>
    public bool Evex { get; init; }
    /// <summary>3-bit ModR/M opcode extension (<c>reg</c> bits 2..0).</summary>
    public int Extension => Reg & 7;
    public bool IsJump => (Map, Opcode) is (0, 0xE9 or 0xEB or >= 0x70 and < 0x80) or (1, >= 0x80 and < 0x90);
    public bool IsConditional => IsJump && (Map, Opcode) is not (0, 0xE9 or 0xEB);
    public bool IsCall => (Map, Opcode) == (0, 0xE8) || (Map, Opcode, Extension) == (0, 0xFF, 2);
    public bool IsReturn => (Map, Opcode) == (0, 0xC3);
    /// <summary>True for unconditional traps (<c>int3</c>, <c>ud1</c>).</summary>
    public bool IsFault => (Map, Opcode) is (0, 0xCC) or (1, 0xB9);
    public int Target => Next + (int)Immediate;

    /// <summary>The general registers that it may write, as a mask with <c>rax</c> in bit 0: never fewer than it does write.</summary>
    public int Written { get; init; }
    /// <summary>Whether it writes the memory that it names, by the table of instructions.</summary>
    public bool Stores { get; init; }

    /// <summary>Its line in <c>Instructions.rows</c>, which of a family it is there, and the bytes of a whole vector.</summary>
    internal byte Row { get; init; }
    internal byte Member { get; init; }
    internal byte Vector { get; init; }

    /// <summary>One <c>Instructions.Step</c> of <c>src/compiler/instructions.puck</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Step {
        public long Disp, Immediate;
        public uint At, Next, Written;
        public byte Map, Opcode, Prefix, Reg, First, Rm, Base, Index, Scale, Size, Wide, Memory, Vex, Evex, Row, Member, Vector, Stores;
    }

    /// <summary>The number of a base or an index that is not there.</summary>
    const byte None = 255;

    Instruction(in Step s) : this((int)s.At, (int)s.Next, s.Map, s.Opcode, s.Prefix, s.Wide != 0, s.Reg, s.First, s.Rm, s.Memory != 0, s.Base == None ? -1 : s.Base, s.Index == None ? -1 : s.Index, s.Scale, s.Disp, s.Immediate, s.Size) =>
        (Vex, Evex, Written, Row, Member, Vector, Stores) = (s.Vex != 0, s.Evex != 0, (int)s.Written, s.Row, s.Member, s.Vector, s.Stores != 0);

    /// <summary>
    /// The instructions of <paramref name="code"/> from <paramref name="at"/> until <paramref name="end"/>, read by <c>src/compiler/instructions.puck</c>.
    /// <paramref name="whole"/> tells whether the last one reaches <paramref name="end"/>: the next one is none that the assembler writes, or the code ends within it.
    /// </summary>
    public static List<Instruction> Read(ReadOnlySpan<byte> code, int at, int end, out bool whole) {
        const int Most = 64;
        Span<Step> steps = stackalloc Step[Most];
        var all = new List<Instruction>();
        while (at < end) {
            var read = Front.Decode(code, at, end, steps) ?? throw Front.Older("instructions.puck");
            foreach (ref readonly var s in steps[..read]) all.Add(new(s));
            if (read > 0) at = all[^1].Next;
            if (read < Most) break;
        }
        whole = at >= end;
        return all;
    }

    /// <summary>The instructions of the code from <paramref name="at"/> until <paramref name="end"/>, all of which the assembler wrote.</summary>
    public static List<Instruction> All(ReadOnlySpan<byte> code, int at, int end) {
        var all = Read(code, at, end, out var whole);
        if (!whole) _ = Read(code, all.Count > 0 ? all[^1].Next : at);
        return all;
    }

    /// <summary>The instruction at <paramref name="at"/>, by <c>src/compiler/instructions.puck</c>, or null where there is none that the assembler writes.</summary>
    public static Instruction? Told(ReadOnlySpan<byte> code, int at) => Read(code, at, at + 1, out _) is [var one] ? one : null;

    /// <summary>The instruction at <paramref name="at"/>, where there has to be one.</summary>
    public static Instruction Read(ReadOnlySpan<byte> code, int at) => Told(code, at)
        ?? throw new InvalidOperationException($"no instruction that the assembler writes begins at {at}: {Convert.ToHexString(code[Math.Min(at, code.Length)..Math.Min(at + 15, code.Length)])}");

    /// <summary>The instruction as <c>src/compiler/listing.puck</c> takes it.</summary>
    internal Step Laid() => new() {
        Disp = Disp, Immediate = Immediate, At = (uint)At, Next = (uint)Next, Written = (uint)Written, Map = (byte)Map, Opcode = (byte)Opcode, Prefix = (byte)Prefix, Reg = (byte)Reg, First = (byte)First,
        Rm = (byte)Rm, Base = Base < 0 ? None : (byte)Base, Index = Index < 0 ? None : (byte)Index, Scale = (byte)Scale, Size = (byte)Size, Wide = Wide ? (byte)1 : (byte)0, Memory = Memory ? (byte)1 : (byte)0,
        Vex = Vex ? (byte)1 : (byte)0, Evex = Evex ? (byte)1 : (byte)0, Row = Row, Member = Member, Vector = Vector, Stores = Stores ? (byte)1 : (byte)0,
    };

    /// <summary>Gets whether this VEX form reserves <c>vvvv</c> as <c>1111</c> (Intel SDM Vol. 2): a move, broadcast, or extract with no first source.</summary>
    public bool Reserved => (Map, Opcode) is (1, 0x10 or 0x11 or 0x28 or 0x29 or >= 0x2C and <= 0x2F or 0x5B or 0x6E or 0x6F or 0x70 or 0x7E or 0x7F or 0xD6 or 0xD7) or (2, 0x41) or (3, >= 0x14 and <= 0x17);
}
