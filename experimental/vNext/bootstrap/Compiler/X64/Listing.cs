using System.Globalization;

namespace Puck.Compiler.X64;

/// <summary>
/// Prints an emitted instruction in Intel syntax, with the names and operand order that llvm-objdump gives. The table below holds every form
/// the emitter writes, as <see cref="Instruction.Read"/> decodes it: each line is map, opcode, prefix, REX.W or VEX.W, VEX, memory, the ModR/M
/// reg field where it names the operation (`*` where it names a register), the mnemonic, and the operands. An operand is `r`, `m` or `v` (the
/// reg, r/m and VEX.vvvv fields) with its width (1, 2, 4 or 8 bytes, `x` an xmm and `y` a ymm register), a memory operand with its size,
/// `i` the immediate, `t` a jump or call target, or `=` and a register the form always uses.
/// </summary>
/// <remarks>
/// Made by pairing each instruction of the node, the stub, the seven worlds and every x86/forms form with the text llvm-objdump 23.1 gives
/// at the same offset (2026-12-20). x86/printed holds the table to every instruction the emitter writes.
/// </remarks>
public static class Listing {
    readonly record struct Form(string Mnemonic, string[] Shape);

    static readonly Dictionary<(int Map, int Opcode, int Prefix, bool Wide, bool Vex, bool Memory, int Field), Form> Forms = Read();

    static Dictionary<(int, int, int, bool, bool, bool, int), Form> Read() {
        var forms = new Dictionary<(int, int, int, bool, bool, bool, int), Form>();
        foreach (var line in Names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            var parts = line.Split('|');
            var key = parts[0].Split(' ');
            forms[(int.Parse(key[0], CultureInfo.InvariantCulture), Convert.ToInt32(key[1], 16), Convert.ToInt32(key[2], 16), key[3] == "1", key[4] == "1", key[5] == "1",
                key[6] == "*" ? -1 : int.Parse(key[6], CultureInfo.InvariantCulture))] = new(parts[1], parts[2].Length == 0 ? [] : parts[2].Split(", "));
        }
        return forms;
    }

    static Form? Find(Instruction i) =>
        Forms.TryGetValue((i.Map, i.Opcode, i.Prefix, i.Wide, i.Vex, i.Memory, i.Reg & 7), out var f) || Forms.TryGetValue((i.Map, i.Opcode, i.Prefix, i.Wide, i.Vex, i.Memory, -1), out f) ? f : null;

    /// <summary>Tests whether the table holds the form of <paramref name="i"/>.</summary>
    public static bool Knows(Instruction i) => Find(i) is not null;

    static readonly string[] Words = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi"], Doubles = ["eax", "ecx", "edx", "ebx", "esp", "ebp", "esi", "edi"],
        Halves = ["ax", "cx", "dx", "bx", "sp", "bp", "si", "di"], Bytes = ["al", "cl", "dl", "bl", "spl", "bpl", "sil", "dil"];

    static string Register(int n, char width) => width switch {
        'x' => $"xmm{n}",
        'y' => $"ymm{n}",
        _ when n >= 8 => $"r{n}{width switch { '1' => "b", '2' => "w", '4' => "d", _ => "" }}",
        '1' => Bytes[n],
        '2' => Halves[n],
        '4' => Doubles[n],
        _ => Words[n],
    };

    static string Word(int n) => n < 8 ? Words[n] : $"r{n}";

    static string Number(long v, int size) => v is > -4096 and < 4096 ? v.ToString(CultureInfo.InvariantCulture)
        : "0x" + (size >= 8 ? (ulong)v : (ulong)v & (size == 4 ? uint.MaxValue : size == 2 ? ushort.MaxValue : byte.MaxValue)).ToString("x", CultureInfo.InvariantCulture);

    static string Offset(long at) => "0x" + at.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>
    /// Prints <paramref name="i"/>, decoded from a buffer whose offset <paramref name="origin"/> is shown as 0. <paramref name="named"/> names the
    /// symbol that a field inside the instruction refers to, if any. A form the table lacks prints as its bytes.
    /// </summary>
    public static string Text(Instruction i, ReadOnlySpan<byte> code, int origin = 0, Func<Instruction, string?>? named = null) {
        if (Find(i) is not { } f) {
            return $"({Convert.ToHexString(code[i.At..i.Next]).ToLowerInvariant()})";
        }
        string Operand(string s) {
            if (s.StartsWith('=')) return s[1..];
            if (s == "i") return Number(i.Immediate, i.Size);
            if (s == "t") return named?.Invoke(i) ?? Offset(i.Target - origin);
            if (s == "m" || s.EndsWith(" m", StringComparison.Ordinal)) {
                var size = s.Length > 1 ? s[..^2] + " ptr " : "";
                if (i.Base < 0) return $"{size}[rip + {named?.Invoke(i) ?? Offset(i.Disp - origin)}]";
                var at = Word(i.Base);
                if (i.Index >= 0) at += " + " + (i.Scale > 1 ? $"{i.Scale}*" : "") + Word(i.Index);
                if (i.Disp != 0) at += (i.Disp < 0 ? " - " : " + ") + Offset(Math.Abs(i.Disp));
                return $"{size}[{at}]";
            }
            return Register(s[0] switch { 'r' => i.Reg, 'v' => i.First, _ => i.Rm }, s[1]);
        }
        return f.Shape.Length == 0 ? f.Mnemonic : $"{f.Mnemonic} {string.Join(", ", f.Shape.Select(Operand))}";
    }

    const string Names = """
        0 01 00 0 0 1 *|add|dword m, r4
        0 01 00 1 0 1 *|add|qword m, r8
        0 03 00 0 0 0 *|add|r4, m4
        0 03 00 0 0 1 *|add|r4, dword m
        0 03 00 1 0 0 *|add|r8, m8
        0 03 00 1 0 1 *|add|r8, qword m
        0 0A 00 0 0 0 *|or|r1, m1
        0 0B 00 0 0 0 *|or|r4, m4
        0 0B 00 0 0 1 *|or|r4, dword m
        0 0B 00 1 0 0 *|or|r8, m8
        0 0B 00 1 0 1 *|or|r8, qword m
        0 13 00 1 0 0 *|adc|r8, m8
        0 13 00 1 0 1 *|adc|r8, qword m
        0 1B 00 1 0 0 *|sbb|r8, m8
        0 1B 00 1 0 1 *|sbb|r8, qword m
        0 22 00 0 0 0 *|and|r1, m1
        0 23 00 0 0 0 *|and|r4, m4
        0 23 00 1 0 0 *|and|r8, m8
        0 23 00 1 0 1 *|and|r8, qword m
        0 29 00 1 0 1 *|sub|qword m, r8
        0 2B 00 0 0 0 *|sub|r4, m4
        0 2B 00 0 0 1 *|sub|r4, dword m
        0 2B 00 1 0 0 *|sub|r8, m8
        0 2B 00 1 0 1 *|sub|r8, qword m
        0 31 00 1 0 1 *|xor|qword m, r8
        0 33 00 0 0 0 *|xor|r4, m4
        0 33 00 0 0 1 *|xor|r4, dword m
        0 33 00 1 0 0 *|xor|r8, m8
        0 33 00 1 0 1 *|xor|r8, qword m
        0 39 00 1 0 1 *|cmp|qword m, r8
        0 3B 00 0 0 0 *|cmp|r4, m4
        0 3B 00 0 0 1 *|cmp|r4, dword m
        0 3B 00 1 0 0 *|cmp|r8, m8
        0 3B 00 1 0 1 *|cmp|r8, qword m
        0 53 00 0 0 0 *|push|m8
        0 54 00 0 0 0 *|push|m8
        0 55 00 0 0 0 *|push|m8
        0 56 00 0 0 0 *|push|m8
        0 57 00 0 0 0 *|push|m8
        0 5B 00 0 0 0 *|pop|m8
        0 5C 00 0 0 0 *|pop|m8
        0 5D 00 0 0 0 *|pop|m8
        0 5E 00 0 0 0 *|pop|m8
        0 5F 00 0 0 0 *|pop|m8
        0 63 00 1 0 0 *|movsxd|r8, m4
        0 63 00 1 0 1 *|movsxd|r8, dword m
        0 69 00 0 0 0 *|imul|r4, m4, i
        0 69 00 1 0 0 *|imul|r8, m8, i
        0 6B 00 1 0 0 *|imul|r8, m8, i
        0 70 00 0 0 0 *|jo|t
        0 72 00 0 0 0 *|jb|t
        0 73 00 0 0 0 *|jae|t
        0 74 00 0 0 0 *|je|t
        0 75 00 0 0 0 *|jne|t
        0 76 00 0 0 0 *|jbe|t
        0 77 00 0 0 0 *|ja|t
        0 78 00 0 0 0 *|js|t
        0 79 00 0 0 0 *|jns|t
        0 7C 00 0 0 0 *|jl|t
        0 7D 00 0 0 0 *|jge|t
        0 7E 00 0 0 0 *|jle|t
        0 7F 00 0 0 0 *|jg|t
        0 80 00 0 0 1 *|cmp|byte m, i
        0 81 00 0 0 0 0|add|m4, i
        0 81 00 0 0 0 4|and|m4, i
        0 81 00 0 0 0 6|xor|m4, i
        0 81 00 0 0 0 7|cmp|m4, i
        0 81 00 0 0 1 *|cmp|dword m, i
        0 81 00 1 0 0 0|add|m8, i
        0 81 00 1 0 0 2|adc|m8, i
        0 81 00 1 0 0 4|and|m8, i
        0 81 00 1 0 0 5|sub|m8, i
        0 81 00 1 0 0 7|cmp|m8, i
        0 81 00 1 0 1 0|add|qword m, i
        0 81 00 1 0 1 7|cmp|qword m, i
        0 83 00 0 0 0 0|add|m4, i
        0 83 00 0 0 0 1|or|m4, i
        0 83 00 0 0 0 2|adc|m4, i
        0 83 00 0 0 0 4|and|m4, i
        0 83 00 0 0 0 5|sub|m4, i
        0 83 00 0 0 0 6|xor|m4, i
        0 83 00 0 0 0 7|cmp|m4, i
        0 83 00 0 0 1 0|add|dword m, i
        0 83 00 0 0 1 5|sub|dword m, i
        0 83 00 0 0 1 7|cmp|dword m, i
        0 83 00 1 0 0 0|add|m8, i
        0 83 00 1 0 0 1|or|m8, i
        0 83 00 1 0 0 2|adc|m8, i
        0 83 00 1 0 0 3|sbb|m8, i
        0 83 00 1 0 0 4|and|m8, i
        0 83 00 1 0 0 5|sub|m8, i
        0 83 00 1 0 0 6|xor|m8, i
        0 83 00 1 0 0 7|cmp|m8, i
        0 83 00 1 0 1 0|add|qword m, i
        0 83 00 1 0 1 7|cmp|qword m, i
        0 85 00 0 0 0 *|test|m4, r4
        0 85 00 0 0 1 *|test|dword m, r4
        0 85 00 1 0 0 *|test|m8, r8
        0 85 00 1 0 1 *|test|qword m, r8
        0 87 00 0 0 1 *|xchg|dword m, r4
        0 87 00 1 0 1 *|xchg|qword m, r8
        0 88 00 0 0 1 *|mov|byte m, r1
        0 89 00 0 0 1 *|mov|dword m, r4
        0 89 00 1 0 1 *|mov|qword m, r8
        0 89 66 0 0 1 *|mov|word m, r2
        0 8B 00 0 0 0 *|mov|r4, m4
        0 8B 00 0 0 1 *|mov|r4, dword m
        0 8B 00 1 0 0 *|mov|r8, m8
        0 8B 00 1 0 1 *|mov|r8, qword m
        0 8D 00 0 0 1 *|lea|r4, m
        0 8D 00 1 0 1 *|lea|r8, m
        0 90 00 0 0 0 *|nop|
        0 90 66 0 0 0 *|nop|
        0 99 00 0 0 0 *|cdq|
        0 99 00 1 0 0 *|cqo|
        0 B8 00 0 0 0 *|mov|m4, i
        0 B8 00 1 0 0 *|movabs|m8, i
        0 B9 00 0 0 0 *|mov|m4, i
        0 B9 00 1 0 0 *|movabs|m8, i
        0 BA 00 0 0 0 *|mov|m4, i
        0 BA 00 1 0 0 *|movabs|m8, i
        0 BB 00 0 0 0 *|mov|m4, i
        0 BB 00 1 0 0 *|movabs|m8, i
        0 BC 00 0 0 0 *|mov|m4, i
        0 BC 00 1 0 0 *|movabs|m8, i
        0 BD 00 0 0 0 *|mov|m4, i
        0 BE 00 0 0 0 *|mov|m4, i
        0 BE 00 1 0 0 *|movabs|m8, i
        0 BF 00 0 0 0 *|mov|m4, i
        0 BF 00 1 0 0 *|movabs|m8, i
        0 C1 00 0 0 0 4|shl|m4, i
        0 C1 00 0 0 0 5|shr|m4, i
        0 C1 00 1 0 0 4|shl|m8, i
        0 C1 00 1 0 0 5|shr|m8, i
        0 C1 00 1 0 0 7|sar|m8, i
        0 C3 00 0 0 0 *|ret|
        0 C7 00 0 0 1 *|mov|dword m, i
        0 C7 00 1 0 0 *|mov|m8, i
        0 C7 00 1 0 1 *|mov|qword m, i
        0 D3 00 0 0 0 0|rol|m4, =cl
        0 D3 00 0 0 0 1|ror|m4, =cl
        0 D3 00 1 0 0 0|rol|m8, =cl
        0 D3 00 1 0 0 1|ror|m8, =cl
        0 E8 00 0 0 0 *|call|t
        0 E9 00 0 0 0 *|jmp|t
        0 EB 00 0 0 0 *|jmp|t
        0 F6 00 0 0 0 *|test|m1, i
        0 F7 00 0 0 0 0|test|m4, i
        0 F7 00 0 0 0 2|not|m4
        0 F7 00 0 0 0 6|div|m4
        0 F7 00 0 0 0 7|idiv|m4
        0 F7 00 0 0 1 *|test|dword m, i
        0 F7 00 1 0 0 2|not|m8
        0 F7 00 1 0 0 3|neg|m8
        0 F7 00 1 0 0 4|mul|m8
        0 F7 00 1 0 0 5|imul|m8
        0 F7 00 1 0 0 6|div|m8
        0 F7 00 1 0 0 7|idiv|m8
        0 F7 00 1 0 1 *|imul|qword m
        0 FF 00 0 0 0 *|call|m8
        0 FF 00 0 0 1 *|call|qword m
        1 01 00 0 0 0 *|xgetbv|
        1 10 00 0 0 1 *|movups|rx, xmmword m
        1 10 00 0 1 1 *|vmovups|rx, xmmword m
        1 10 66 0 1 1 *|vmovupd|ry, ymmword m
        1 10 F3 0 0 1 *|movss|rx, dword m
        1 11 00 0 0 1 *|movups|xmmword m, rx
        1 11 00 0 1 1 *|vmovups|xmmword m, rx
        1 11 66 0 1 1 *|vmovupd|ymmword m, ry
        1 11 F3 0 0 1 *|movss|dword m, rx
        1 1F 00 0 0 1 *|nop|dword m
        1 1F 66 0 0 1 *|nop|word m
        1 28 00 0 0 0 *|movaps|rx, mx
        1 2A F2 1 0 0 *|cvtsi2sd|rx, m8
        1 2A F3 1 0 0 *|cvtsi2ss|rx, m8
        1 2A F3 1 1 0 *|vcvtsi2ss|rx, vx, m8
        1 2C F2 1 0 0 *|cvttsd2si|r8, mx
        1 2D F2 1 0 0 *|cvtsd2si|r8, mx
        1 2E 00 0 0 0 *|ucomiss|rx, mx
        1 40 00 0 0 0 *|cmovo|r4, m4
        1 40 00 0 0 1 *|cmovo|r4, dword m
        1 40 00 1 0 0 *|cmovo|r8, m8
        1 40 00 1 0 1 *|cmovo|r8, qword m
        1 41 00 0 0 0 *|cmovno|r4, m4
        1 41 00 0 0 1 *|cmovno|r4, dword m
        1 41 00 1 0 0 *|cmovno|r8, m8
        1 41 00 1 0 1 *|cmovno|r8, qword m
        1 42 00 0 0 0 *|cmovb|r4, m4
        1 42 00 0 0 1 *|cmovb|r4, dword m
        1 42 00 1 0 0 *|cmovb|r8, m8
        1 42 00 1 0 1 *|cmovb|r8, qword m
        1 43 00 0 0 0 *|cmovae|r4, m4
        1 43 00 0 0 1 *|cmovae|r4, dword m
        1 43 00 1 0 0 *|cmovae|r8, m8
        1 43 00 1 0 1 *|cmovae|r8, qword m
        1 44 00 0 0 0 *|cmove|r4, m4
        1 44 00 0 0 1 *|cmove|r4, dword m
        1 44 00 1 0 0 *|cmove|r8, m8
        1 44 00 1 0 1 *|cmove|r8, qword m
        1 45 00 0 0 0 *|cmovne|r4, m4
        1 45 00 0 0 1 *|cmovne|r4, dword m
        1 45 00 1 0 0 *|cmovne|r8, m8
        1 45 00 1 0 1 *|cmovne|r8, qword m
        1 46 00 0 0 0 *|cmovbe|r4, m4
        1 46 00 0 0 1 *|cmovbe|r4, dword m
        1 46 00 1 0 0 *|cmovbe|r8, m8
        1 46 00 1 0 1 *|cmovbe|r8, qword m
        1 47 00 0 0 0 *|cmova|r4, m4
        1 47 00 0 0 1 *|cmova|r4, dword m
        1 47 00 1 0 0 *|cmova|r8, m8
        1 47 00 1 0 1 *|cmova|r8, qword m
        1 48 00 0 0 0 *|cmovs|r4, m4
        1 48 00 0 0 1 *|cmovs|r4, dword m
        1 48 00 1 0 0 *|cmovs|r8, m8
        1 48 00 1 0 1 *|cmovs|r8, qword m
        1 49 00 0 0 0 *|cmovns|r4, m4
        1 49 00 0 0 1 *|cmovns|r4, dword m
        1 49 00 1 0 0 *|cmovns|r8, m8
        1 49 00 1 0 1 *|cmovns|r8, qword m
        1 4A 00 0 0 0 *|cmovp|r4, m4
        1 4A 00 0 0 1 *|cmovp|r4, dword m
        1 4A 00 1 0 0 *|cmovp|r8, m8
        1 4A 00 1 0 1 *|cmovp|r8, qword m
        1 4B 00 0 0 0 *|cmovnp|r4, m4
        1 4B 00 0 0 1 *|cmovnp|r4, dword m
        1 4B 00 1 0 0 *|cmovnp|r8, m8
        1 4B 00 1 0 1 *|cmovnp|r8, qword m
        1 4C 00 0 0 0 *|cmovl|r4, m4
        1 4C 00 0 0 1 *|cmovl|r4, dword m
        1 4C 00 1 0 0 *|cmovl|r8, m8
        1 4C 00 1 0 1 *|cmovl|r8, qword m
        1 4D 00 0 0 0 *|cmovge|r4, m4
        1 4D 00 0 0 1 *|cmovge|r4, dword m
        1 4D 00 1 0 0 *|cmovge|r8, m8
        1 4D 00 1 0 1 *|cmovge|r8, qword m
        1 4E 00 0 0 0 *|cmovle|r4, m4
        1 4E 00 0 0 1 *|cmovle|r4, dword m
        1 4E 00 1 0 0 *|cmovle|r8, m8
        1 4E 00 1 0 1 *|cmovle|r8, qword m
        1 4F 00 0 0 0 *|cmovg|r4, m4
        1 4F 00 0 0 1 *|cmovg|r4, dword m
        1 4F 00 1 0 0 *|cmovg|r8, m8
        1 4F 00 1 0 1 *|cmovg|r8, qword m
        1 51 F2 0 0 0 *|sqrtsd|rx, mx
        1 51 F3 0 0 0 *|sqrtss|rx, mx
        1 57 00 0 0 0 *|xorps|rx, mx
        1 57 00 0 1 0 *|vxorps|vx, vx, mx
        1 58 F2 0 0 0 *|addsd|rx, mx
        1 58 F3 0 0 0 *|addss|rx, mx
        1 58 F3 0 1 0 *|vaddss|vx, vx, mx
        1 59 F2 0 0 0 *|mulsd|rx, mx
        1 59 F3 0 0 0 *|mulss|rx, mx
        1 5C F3 0 0 0 *|subss|rx, mx
        1 5D F3 0 0 0 *|minss|rx, mx
        1 5E F2 0 0 0 *|divsd|rx, mx
        1 5E F3 0 0 0 *|divss|rx, mx
        1 5F F3 0 0 0 *|maxss|rx, mx
        1 62 66 0 0 0 *|punpckldq|rx, mx
        1 6C 66 0 0 0 *|punpcklqdq|rx, mx
        1 6E 66 0 0 0 *|movd|rx, m4
        1 6E 66 0 1 0 *|vmovd|rx, m4
        1 6E 66 1 0 0 *|movq|rx, m8
        1 6E 66 1 1 0 *|vmovq|rx, m8
        1 6F 66 0 1 0 *|vmovdqa|ry, my
        1 70 66 0 0 0 *|pshufd|rx, mx, i
        1 70 66 0 1 0 *|vpshufd|ry, my, i
        1 73 66 0 1 0 2|vpsrlq|vy, my, i
        1 73 66 0 1 0 6|vpsllq|vy, vy, i
        1 76 66 0 0 0 *|pcmpeqd|rx, mx
        1 77 00 0 0 0 *|vzeroupper|
        1 7E 66 0 0 0 *|movd|m4, rx
        1 7E 66 0 1 0 *|vmovd|r4, mx
        1 7E 66 1 0 0 *|movq|m8, rx
        1 7E 66 1 1 0 *|vmovq|m8, rx
        1 80 00 0 0 0 *|jo|t
        1 82 00 0 0 0 *|jb|t
        1 83 00 0 0 0 *|jae|t
        1 84 00 0 0 0 *|je|t
        1 85 00 0 0 0 *|jne|t
        1 86 00 0 0 0 *|jbe|t
        1 87 00 0 0 0 *|ja|t
        1 88 00 0 0 0 *|js|t
        1 89 00 0 0 0 *|jns|t
        1 8C 00 0 0 0 *|jl|t
        1 8D 00 0 0 0 *|jge|t
        1 8E 00 0 0 0 *|jle|t
        1 8F 00 0 0 0 *|jg|t
        1 90 00 0 0 0 *|seto|m1
        1 91 00 0 0 0 *|setno|m1
        1 92 00 0 0 0 *|setb|m1
        1 93 00 0 0 0 *|setae|m1
        1 94 00 0 0 0 *|sete|m1
        1 95 00 0 0 0 *|setne|m1
        1 96 00 0 0 0 *|setbe|m1
        1 97 00 0 0 0 *|seta|m1
        1 98 00 0 0 0 *|sets|m1
        1 99 00 0 0 0 *|setns|m1
        1 9A 00 0 0 0 *|setp|m1
        1 9B 00 0 0 0 *|setnp|m1
        1 9C 00 0 0 0 *|setl|m1
        1 9D 00 0 0 0 *|setge|m1
        1 9E 00 0 0 0 *|setle|m1
        1 9F 00 0 0 0 *|setg|m1
        1 A2 00 0 0 0 *|cpuid|
        1 A4 00 1 0 0 *|shld|m8, r8, i
        1 AC 00 1 0 0 *|shrd|m8, r8, i
        1 AF 00 0 0 0 *|imul|r4, m4
        1 AF 00 1 0 0 *|imul|r8, m8
        1 AF 00 1 0 1 *|imul|r8, qword m
        1 B1 F0 0 0 1 *|lock|
        1 B6 00 0 0 0 *|movzx|r4, m1
        1 B6 00 0 0 1 *|movzx|r4, byte m
        1 B7 00 0 0 0 *|movzx|r4, m2
        1 B7 00 0 0 1 *|movzx|r4, word m
        1 B8 F3 0 0 0 *|popcnt|r4, m4
        1 B8 F3 1 0 0 *|popcnt|r8, m8
        1 B9 00 0 0 1 *|ud1|r4, dword m
        1 BA 00 1 0 0 *|bt|m8, i
        1 BC F3 0 0 0 *|tzcnt|r4, m4
        1 BC F3 1 0 0 *|tzcnt|r8, m8
        1 BD F3 0 0 0 *|lzcnt|r4, m4
        1 BD F3 1 0 0 *|lzcnt|r8, m8
        1 BE 00 1 0 0 *|movsx|r8, m1
        1 BF 00 1 0 0 *|movsx|r8, m2
        1 BF 00 1 0 1 *|movsx|r8, word m
        1 C1 F0 0 0 1 *|lock|
        1 C1 F0 1 0 1 *|lock|
        1 C8 00 1 0 0 *|bswap|m8
        1 C9 00 0 0 0 *|bswap|m4
        1 C9 00 1 0 0 *|bswap|m8
        1 CB 00 1 0 0 *|bswap|m8
        1 CE 00 1 0 0 *|bswap|m8
        1 CF 00 0 0 0 *|bswap|m4
        1 CF 00 1 0 0 *|bswap|m8
        1 D4 66 0 1 0 *|vpaddq|ry, vy, my
        1 DB 66 0 0 0 *|pand|rx, mx
        1 DB 66 0 1 0 *|vpand|ry, vy, my
        1 EB 66 0 0 0 *|por|rx, mx
        1 EB 66 0 1 0 *|vpor|ry, vy, my
        1 EF 66 0 0 0 *|pxor|rx, mx
        1 EF 66 0 1 0 *|vpxor|ry, vy, my
        1 F4 66 0 1 0 *|vpmuludq|ry, vy, my
        1 FA 66 0 0 0 *|psubd|rx, mx
        1 FE 66 0 0 0 *|paddd|rx, mx
        2 00 66 0 0 0 *|pshufb|rx, mx
        2 17 66 0 1 0 *|vptest|ry, my
        2 3B 66 0 0 0 *|pminud|rx, mx
        2 3F 66 0 0 0 *|pmaxud|rx, mx
        2 40 66 0 0 0 *|pmulld|rx, mx
        2 59 66 0 1 0 *|vpbroadcastq|ry, mx
        2 CB 00 0 0 0 *|sha256rnds2|rx, mx, =xmm0
        2 CC 00 0 0 0 *|sha256msg1|rx, mx
        2 CD 00 0 0 0 *|sha256msg2|rx, mx
        2 F0 00 0 0 1 *|movbe|r4, dword m
        2 F0 00 1 0 1 *|movbe|r8, qword m
        2 F1 00 1 0 1 *|movbe|qword m, r8
        2 F1 F2 1 0 0 *|crc32|r8, m8
        2 F2 00 0 1 0 *|andn|r4, v4, m4
        2 F2 00 1 1 0 *|andn|r8, v8, m8
        2 F5 F2 0 1 0 *|pdep|r4, v4, m4
        2 F5 F2 1 1 0 *|pdep|r8, v8, m8
        2 F5 F3 0 1 0 *|pext|r4, v4, m4
        2 F5 F3 1 1 0 *|pext|r8, v8, m8
        2 F6 F2 1 1 0 *|mulx|r8, v8, m8
        2 F6 F2 1 1 1 *|mulx|r8, v8, qword m
        2 F7 66 0 1 0 *|shlx|r4, m4, v4
        2 F7 66 1 1 0 *|shlx|r8, m8, v8
        2 F7 F2 0 1 0 *|shrx|r4, m4, v4
        2 F7 F2 1 1 0 *|shrx|r8, m8, v8
        2 F7 F3 1 1 0 *|sarx|r8, m8, v8
        3 0F 66 0 0 0 *|palignr|rx, mx, i
        3 16 66 0 0 0 *|pextrd|m4, rx, i
        3 16 66 0 1 0 *|vpextrd|m4, rx, i
        3 16 66 1 0 0 *|pextrq|m8, rx, i
        3 16 66 1 1 0 *|vpextrq|m8, rx, i
        3 22 66 0 0 0 *|pinsrd|rx, m4, i
        3 22 66 0 1 0 *|vpinsrd|rx, vx, m4, i
        3 22 66 1 0 0 *|pinsrq|rx, m8, i
        3 22 66 1 1 0 *|vpinsrq|rx, vx, m8, i
        3 38 66 0 1 0 *|vinserti128|ry, vy, mx, i
        3 39 66 0 1 0 *|vextracti128|mx, ry, i
        3 44 66 0 0 0 *|pclmulqdq|rx, mx, i
        3 F0 F2 0 1 0 *|rorx|r4, m4, i
        3 F0 F2 1 1 0 *|rorx|r8, m8, i
        """;
}
