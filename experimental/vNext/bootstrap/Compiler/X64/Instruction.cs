using System.Runtime.InteropServices;

namespace Puck.Compiler.X64;

/// <summary>Decoded emitted x86-64 instruction (Intel SDM Vol. 2, "Instruction Format").</summary>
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

    /// <summary>One <c>Instructions.Step</c> of <c>src/compiler/instructions.puck</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Step {
        public long Disp, Immediate;
        public uint At, Next, Written;
        public byte Map, Opcode, Prefix, Reg, First, Rm, Base, Index, Scale, Size, Wide, Memory, Vex, Evex;
    }

    /// <summary>The number of a base or an index that is not there.</summary>
    const byte None = 255;

    Instruction(in Step s) : this((int)s.At, (int)s.Next, s.Map, s.Opcode, s.Prefix, s.Wide != 0, s.Reg, s.First, s.Rm, s.Memory != 0, s.Base == None ? -1 : s.Base, s.Index == None ? -1 : s.Index, s.Scale, s.Disp, s.Immediate, s.Size) =>
        (Vex, Evex, Written) = (s.Vex != 0, s.Evex != 0, (int)s.Written);

    /// <summary>
    /// The instructions of <paramref name="code"/> from <paramref name="at"/> until <paramref name="end"/>, read by <c>src/compiler/instructions.puck</c>.
    /// <paramref name="whole"/> tells whether the last one reaches <paramref name="end"/>: the next one is none that the assembler writes, or the code ends within it.
    /// </summary>
    public static List<Instruction> Read(ReadOnlySpan<byte> code, int at, int end, out bool whole) {
        const int Most = 64;
        Span<Step> steps = stackalloc Step[Most];
        var all = new List<Instruction>();
        while (at < end) {
            var read = Front.Decode(code, at, end, steps) ?? throw new InvalidOperationException("this puckc was built with a seed from before src/compiler/instructions.puck: run `puckc seed` and build again");
            foreach (ref readonly var s in steps[..read]) all.Add(new(s));
            if (read > 0) at = all[^1].Next;
            if (read < Most) break;
        }
        whole = at >= end;
        return all;
    }

    /// <summary>The instruction at <paramref name="at"/>, by <c>src/compiler/instructions.puck</c>, or null where there is none that the assembler writes.</summary>
    public static Instruction? Told(ReadOnlySpan<byte> code, int at) => Read(code, at, at + 1, out _) is [var one] ? one : null;

    public static Instruction Read(ReadOnlySpan<byte> code, int at) {
        var (p, prefix, wide, whole, map, r, x, b, first, vex, evex) = (at, 0, false, false, 0, 0, 0, 0, 0, false, 0);
        while (code[p] is 0x66 or 0xF2 or 0xF3 or 0xF0) {
            prefix = code[p++];
        }
        if (code[p] == 0xC5) {                                          // 2-byte VEX: only vzeroupper.
            return new(at, p + 3, 1, 0x77, 0, false, 0, 0, 0, false, 0, -1, 1, 0, 0, 0);
        }
        if (code[p] == 0x62) {
            var (one, two, three) = (~code[p + 1], code[p + 2], code[p + 3]);
            // The assembler names no register past 15, no mask and no broadcast. Another form would read wrong here, so it is refused.
            if ((one & 0x10) != 0 || (three & 0x9F) != 8) throw new InvalidOperationException($"the EVEX prefix at {at} uses registers past 15, a mask or a broadcast");
            (r, x, b, map) = (one >> 4 & 8, one >> 3 & 8, one >> 2 & 8, code[p + 1] & 7);
            (wide, first, prefix, evex) = (two >= 0x80, ~two >> 3 & 15, (two & 3) switch { 0 => 0, 1 => 0x66, 2 => 0xF3, _ => 0xF2 }, 16 << (three >> 5 & 3));
            p += 4;
        } else if (code[p] == 0xC4) {
            var (one, two) = (~code[p + 1], code[p + 2]);
            (r, x, b, map) = (one >> 4 & 8, one >> 3 & 8, one >> 2 & 8, code[p + 1] & 31);
            (wide, whole, first, prefix) = (two >= 0x80, (two & 4) != 0, ~two >> 3 & 15, (two & 3) switch { 0 => 0, 1 => 0x66, 2 => 0xF3, _ => 0xF2 });
            (p, vex) = (p + 3, true);
        } else {
            if ((code[p] & 0xF0) == 0x40) {
                int rex = code[p++];
                (wide, r, x, b) = ((rex & 8) != 0, rex << 1 & 8, rex << 2 & 8, rex << 3 & 8);
            }
            if (code[p] == 0x0F) {
                map = code[++p] switch { 0x38 => 2, 0x3A => 3, _ => 1 };
                p += map == 1 ? 0 : 1;
            }
        }
        int opcode = code[p++];
        var (reg, rm, memory, index, scale, disp, relative) = (0, opcode & 7 | b, false, -1, 1, 0L, false);
        if (map >= 2 || (map == 0 ? opcode is < 0x40 or 0x63 or 0x69 or 0x6B or >= 0x80 and < 0x90 or 0xC1 or 0xC7 or 0xD3 or 0xF6 or 0xF7 or 0xFF
            : opcode is not (0x77 or >= 0x80 and < 0x90 or 0xA2 or >= 0xC8 and < 0xD0))) {
            int modrm = code[p++];
            (reg, rm, memory) = (modrm >> 3 & 7 | r, modrm & 7 | b, modrm < 0xC0);
            if (memory) {
                relative = (modrm & 0xC7) == 5;
                if ((modrm & 7) == 4) {
                    int sib = code[p++];
                    (rm, scale) = (sib & 7 | b, 1 << (sib >> 6));
                    index = (sib >> 3 & 7 | x) is not 4 and var i ? i : -1;
                }
                if (relative || modrm >= 0x80) {
                    disp = BitConverter.ToInt32(code[p..]);
                    p += 4;
                } else if (modrm >= 0x40) {
                    disp = (sbyte)code[p++] * (long)Math.Max(evex, 1);
                }
            }
        }
        var bytes = (map, opcode) switch {
            // Of the 0xF6 and 0xF7 group only /0 and /1 (test) take an immediate; not, neg, mul, imul, div and idiv take none.
            (0, 0xF6 or 0xF7) when (reg & 7) >= 2 => 0,
            (0, 0x80 or 0x83 or 0x6B or 0xC1 or 0xEB or >= 0x70 and < 0x80) or (0, 0xF6) => 1,
            (0, 0x81 or 0x69 or 0xC7 or 0xF7 or 0xE8 or 0xE9) or (1, >= 0x80 and < 0x90) => 4,
            (0, >= 0xB8 and < 0xC0) => wide ? 8 : 4,
            (1, 0x70 or 0x71 or 0x72 or 0x73 or 0xC6 or 0xBA or 0xA4 or 0xAC) or (3, _) => 1,
            _ => 0,
        };
        var immediate = bytes switch { 1 => (sbyte)code[p], 4 => BitConverter.ToInt32(code[p..]), 8 => BitConverter.ToInt64(code[p..]), _ => 0L };
        p += bytes;
        var vector = map == 1 && opcode is 0x10 or 0x11 or 0x28 or 0x29 or 0x6F or 0x7F;
        var size = evex > 0 ? evex : whole ? 32 : vector && prefix != 0xF3 ? 16 : (map, opcode) is (0, 0x80 or 0x84 or 0x88 or 0xF6) or (1, 0xB6 or 0xBE) ? 1 : prefix == 0x66 && map == 0 || (map, opcode) is (1, 0xB7 or 0xBF) ? 2
            : (map, opcode) == (0, 0x63) ? 4 : wide || (map, opcode) is (0, 0xFF or >= 0x50 and < 0x60) ? 8 : 4;  // movsxd loads 4 bytes, whatever REX.W.
        return new(at, p, map, opcode, prefix, wide, reg, first, rm, memory, relative ? -1 : rm, index, scale, relative ? p + disp : disp, immediate, size) { Vex = vex, Evex = evex > 0 };
    }

    /// <summary>Gets whether this VEX form reserves <c>vvvv</c> as <c>1111</c> (Intel SDM Vol. 2): a move, broadcast, or extract with no first source.</summary>
    public bool Reserved => (Map, Opcode) is (1, 0x10 or 0x11 or 0x28 or 0x29 or >= 0x2C and <= 0x2F or 0x5B or 0x6E or 0x6F or 0x70 or 0x7E or 0x7F or 0xD6 or 0xD7) or (2, 0x41) or (3, >= 0x14 and <= 0x17);
}
