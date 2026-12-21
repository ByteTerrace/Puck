using System.Globalization;

namespace Puck.Compiler.X64;

/// <summary>
/// Prints an emitted instruction in Intel syntax, with the names and operand order that llvm-objdump gives. The forms are those of
/// <see cref="Families"/> and of the table below, as <see cref="Instruction.Read"/> decodes them: each line is map, opcode, prefix, REX.W or
/// VEX.W, VEX (0 none, 1 a 128-bit or scalar form, 2 a 256-bit one), memory, the ModR/M reg field where it names the operation (`*` where it
/// names a register), the mnemonic, and the operands. An operand is `r`, `m` or `v` (the reg, r/m and VEX.vvvv fields) with its width (1, 2, 4
/// or 8 bytes, `x` an xmm and `y` a ymm register), a memory operand with its size, `i` the immediate, `t` a jump or call target, or `=` and a
/// register the form always uses.
/// </summary>
/// <remarks>
/// Made by pairing each instruction of the node, the stub, the seven worlds and every x86/forms form with the text llvm-objdump 23.1 gives
/// at the same offset (2026-12-20). A family the emitter picks among by a parameter is whole, so a member not yet emitted prints by name too.
/// x86/printed holds the forms to every instruction the emitter writes and to every member of each family the assembler can make.
/// </remarks>
public static class Listing {
    readonly record struct Form(string Mnemonic, string[] Shape);

    static readonly Dictionary<(int Map, int Opcode, int Prefix, bool Wide, int Vex, bool Memory, int Field), Form> Forms = Read();

    static Dictionary<(int, int, int, bool, int, bool, int), Form> Read() {
        var forms = new Dictionary<(int, int, int, bool, int, bool, int), Form>();
        foreach (var line in Families().Concat(Names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))) {
            var parts = line.Split('|');
            var key = parts[0].Split(' ');
            forms.Add((int.Parse(key[0], CultureInfo.InvariantCulture), Convert.ToInt32(key[1], 16), Convert.ToInt32(key[2], 16), key[3] == "1", int.Parse(key[4], CultureInfo.InvariantCulture),
                key[5] == "1", key[6] == "*" ? -1 : int.Parse(key[6], CultureInfo.InvariantCulture)), new(parts[1], parts[2].Length == 0 ? [] : parts[2].Split(", ")));
        }
        return forms;
    }

    /// <summary>
    /// The families the emitter picks among by a parameter, whole: each condition of a jump, set and cmov; each operation of the ALU, shift and
    /// unary groups; each register an opcode names; 32 and 64 bits; a register or memory.
    /// </summary>
    static IEnumerable<string> Families() {
        string[] conditions = ["o", "no", "b", "ae", "e", "ne", "be", "a", "s", "ns", "p", "np", "l", "ge", "le", "g"];
        string[] alu = ["add", "or", "adc", "sbb", "and", "sub", "xor", "cmp"], shifts = ["rol", "ror", "rcl", "rcr", "shl", "shr", "", "sar"];
        string[] unary = ["test", "", "not", "neg", "mul", "imul", "div", "idiv"], bits = ["", "", "", "", "bt", "bts", "btr", "btc"];
        (bool Wide, int Width)[] widths = [(false, 4), (true, 8)];
        bool[] places = [false, true];
        static string Line(int map, int opcode, int prefix, bool wide, bool memory, string field, string mnemonic, string shape) =>
            $"{map} {opcode:X2} {prefix:X2} {(wide ? 1 : 0)} 0 {(memory ? 1 : 0)} {field}|{mnemonic}|{shape}";
        // The r/m operand: a register of the width, or memory of its size.
        static string Rm(int width, bool memory) => memory ? $"{width switch { 1 => "byte", 2 => "word", 4 => "dword", _ => "qword" }} m" : $"m{width}";
        for (var c = 0; c < 16; c++) {
            yield return Line(0, 0x70 + c, 0, false, false, "*", "j" + conditions[c], "t");
            yield return Line(1, 0x80 + c, 0, false, false, "*", "j" + conditions[c], "t");
            foreach (var memory in places) {
                yield return Line(1, 0x90 + c, 0, false, memory, "*", "set" + conditions[c], Rm(1, memory));
                foreach (var (wide, width) in widths) yield return Line(1, 0x40 + c, 0, wide, memory, "*", "cmov" + conditions[c], $"r{width}, {Rm(width, memory)}");
            }
        }
        foreach (var memory in places) {
            for (var op = 0; op < 8; op++) {
                yield return Line(0, op << 3, 0, false, memory, "*", alu[op], $"{Rm(1, memory)}, r1");
                yield return Line(0, op << 3 | 2, 0, false, memory, "*", alu[op], $"r1, {Rm(1, memory)}");
                yield return Line(0, 0x80, 0, false, memory, $"{op}", alu[op], $"{Rm(1, memory)}, i");
                if (unary[op].Length > 0) yield return Line(0, 0xF6, 0, false, memory, $"{op}", unary[op], op == 0 ? $"{Rm(1, memory)}, i" : Rm(1, memory));
                foreach (var (wide, width) in widths) {
                    var rm = Rm(width, memory);
                    yield return Line(0, op << 3 | 1, 0, wide, memory, "*", alu[op], $"{rm}, r{width}");
                    yield return Line(0, op << 3 | 3, 0, wide, memory, "*", alu[op], $"r{width}, {rm}");
                    yield return Line(0, 0x81, 0, wide, memory, $"{op}", alu[op], $"{rm}, i");
                    yield return Line(0, 0x83, 0, wide, memory, $"{op}", alu[op], $"{rm}, i");
                    if (shifts[op].Length > 0) {
                        yield return Line(0, 0xC1, 0, wide, memory, $"{op}", shifts[op], $"{rm}, i");
                        yield return Line(0, 0xD3, 0, wide, memory, $"{op}", shifts[op], $"{rm}, =cl");
                    }
                    if (unary[op].Length > 0) yield return Line(0, 0xF7, 0, wide, memory, $"{op}", unary[op], op == 0 ? $"{rm}, i" : rm);
                    if (bits[op].Length > 0) yield return Line(1, 0xBA, 0, wide, memory, $"{op}", bits[op], $"{rm}, i");
                }
            }
            yield return Line(0, 0x84, 0, false, memory, "*", "test", $"{Rm(1, memory)}, r1");
            yield return Line(0, 0x88, 0, false, memory, "*", "mov", $"{Rm(1, memory)}, r1");
            yield return Line(0, 0x8A, 0, false, memory, "*", "mov", $"r1, {Rm(1, memory)}");
            foreach (var (op, name) in new[] { (2, "call"), (4, "jmp"), (6, "push") }) yield return Line(0, 0xFF, 0, false, memory, $"{op}", name, Rm(8, memory));
            foreach (var (wide, width) in widths) {
                var rm = Rm(width, memory);
                yield return Line(0, 0x85, 0, wide, memory, "*", "test", $"{rm}, r{width}");
                yield return Line(0, 0x87, 0, wide, memory, "*", "xchg", $"{rm}, r{width}");
                yield return Line(0, 0x89, 0, wide, memory, "*", "mov", $"{rm}, r{width}");
                yield return Line(0, 0x8B, 0, wide, memory, "*", "mov", $"r{width}, {rm}");
                yield return Line(0, 0xC7, 0, wide, memory, "0", "mov", $"{rm}, i");
                yield return Line(0, 0x69, 0, wide, memory, "*", "imul", $"r{width}, {rm}, i");
                yield return Line(0, 0x6B, 0, wide, memory, "*", "imul", $"r{width}, {rm}, i");
                yield return Line(1, 0xAF, 0, wide, memory, "*", "imul", $"r{width}, {rm}");
                yield return Line(1, 0xA4, 0, wide, memory, "*", "shld", $"{rm}, r{width}, i");
                yield return Line(1, 0xAC, 0, wide, memory, "*", "shrd", $"{rm}, r{width}, i");
                foreach (var (opcode, name) in new[] { (0xB8, "popcnt"), (0xBC, "tzcnt"), (0xBD, "lzcnt") }) yield return Line(1, opcode, 0xF3, wide, memory, "*", name, $"r{width}, {rm}");
                foreach (var (opcode, name, from) in new[] { (0xB6, "movzx", 1), (0xB7, "movzx", 2), (0xBE, "movsx", 1), (0xBF, "movsx", 2) }) {
                    yield return Line(1, opcode, 0, wide, memory, "*", name, $"r{width}, {Rm(from, memory)}");
                }
            }
            // Scalar arithmetic in single and double precision, and its square root.
            foreach (var (opcode, name) in new[] { (0x51, "sqrt"), (0x58, "add"), (0x59, "mul"), (0x5C, "sub"), (0x5D, "min"), (0x5E, "div"), (0x5F, "max") }) {
                yield return Line(1, opcode, 0xF3, false, memory, "*", name + "ss", memory ? "rx, dword m" : "rx, mx");
                yield return Line(1, opcode, 0xF2, false, memory, "*", name + "sd", memory ? "rx, qword m" : "rx, mx");
            }
        }
        // A register in the opcode: push, pop and the move of an immediate (to a 64-bit register, movabs) in the main map, bswap in 0F.
        for (var r = 0; r < 8; r++) {
            yield return Line(0, 0x50 + r, 0, false, false, "*", "push", "m8");
            yield return Line(0, 0x58 + r, 0, false, false, "*", "pop", "m8");
            yield return Line(0, 0xB8 + r, 0, false, false, "*", "mov", "m4, i");
            yield return Line(0, 0xB8 + r, 0, true, false, "*", "movabs", "m8, i");
            yield return Line(1, 0xC8 + r, 0, false, false, "*", "bswap", "m4");
            yield return Line(1, 0xC8 + r, 0, true, false, "*", "bswap", "m8");
        }
    }

    static Form? Find(Instruction i) {
        var length = !i.Vex ? 0 : i.Size == 32 ? 2 : 1;
        return Forms.TryGetValue((i.Map, i.Opcode, i.Prefix, i.Wide, length, i.Memory, i.Reg & 7), out var f) || Forms.TryGetValue((i.Map, i.Opcode, i.Prefix, i.Wide, length, i.Memory, -1), out f) ? f : null;
    }

    /// <summary>Tests whether the forms hold that of <paramref name="i"/>.</summary>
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
        0 63 00 1 0 0 *|movsxd|r8, m4
        0 63 00 1 0 1 *|movsxd|r8, dword m
        0 89 66 0 0 1 *|mov|word m, r2
        0 8D 00 0 0 1 *|lea|r4, m
        0 8D 00 1 0 1 *|lea|r8, m
        0 90 00 0 0 0 *|nop|
        0 90 66 0 0 0 *|nop|
        0 99 00 0 0 0 *|cdq|
        0 99 00 1 0 0 *|cqo|
        0 C3 00 0 0 0 *|ret|
        0 E8 00 0 0 0 *|call|t
        0 E9 00 0 0 0 *|jmp|t
        0 EB 00 0 0 0 *|jmp|t
        1 01 00 0 0 0 *|xgetbv|
        1 10 00 0 0 1 *|movups|rx, xmmword m
        1 10 00 0 1 1 *|vmovups|rx, xmmword m
        1 10 66 0 2 1 *|vmovupd|ry, ymmword m
        1 10 F3 0 0 1 *|movss|rx, dword m
        1 11 00 0 0 1 *|movups|xmmword m, rx
        1 11 00 0 1 1 *|vmovups|xmmword m, rx
        1 11 66 0 2 1 *|vmovupd|ymmword m, ry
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
        1 57 00 0 0 0 *|xorps|rx, mx
        1 57 00 0 1 0 *|vxorps|rx, vx, mx
        1 58 F3 0 1 0 *|vaddss|rx, vx, mx
        1 62 66 0 0 0 *|punpckldq|rx, mx
        1 6C 66 0 0 0 *|punpcklqdq|rx, mx
        1 6E 66 0 0 0 *|movd|rx, m4
        1 6E 66 0 1 0 *|vmovd|rx, m4
        1 6E 66 1 0 0 *|movq|rx, m8
        1 6E 66 1 1 0 *|vmovq|rx, m8
        1 6F 66 0 2 0 *|vmovdqa|ry, my
        1 70 66 0 0 0 *|pshufd|rx, mx, i
        1 70 66 0 2 0 *|vpshufd|ry, my, i
        1 73 66 0 2 0 2|vpsrlq|vy, my, i
        1 73 66 0 2 0 6|vpsllq|vy, my, i
        1 76 66 0 0 0 *|pcmpeqd|rx, mx
        1 77 00 0 0 0 *|vzeroupper|
        1 7E 66 0 0 0 *|movd|m4, rx
        1 7E 66 0 1 0 *|vmovd|m4, rx
        1 7E 66 1 0 0 *|movq|m8, rx
        1 7E 66 1 1 0 *|vmovq|m8, rx
        1 A2 00 0 0 0 *|cpuid|
        1 B1 F0 0 0 1 *|lock|
        1 B9 00 0 0 1 *|ud1|r4, dword m
        1 C1 F0 0 0 1 *|lock|
        1 C1 F0 1 0 1 *|lock|
        1 C6 00 0 0 0 *|shufps|rx, mx, i
        1 C6 00 0 1 0 *|vshufps|rx, vx, mx, i
        1 D4 66 0 2 0 *|vpaddq|ry, vy, my
        1 DB 66 0 0 0 *|pand|rx, mx
        1 DB 66 0 2 0 *|vpand|ry, vy, my
        1 EB 66 0 0 0 *|por|rx, mx
        1 EB 66 0 2 0 *|vpor|ry, vy, my
        1 EF 66 0 0 0 *|pxor|rx, mx
        1 EF 66 0 2 0 *|vpxor|ry, vy, my
        1 F4 66 0 2 0 *|vpmuludq|ry, vy, my
        1 FA 66 0 0 0 *|psubd|rx, mx
        1 FE 66 0 0 0 *|paddd|rx, mx
        2 00 66 0 0 0 *|pshufb|rx, mx
        2 17 66 0 2 0 *|vptest|ry, my
        2 3B 66 0 0 0 *|pminud|rx, mx
        2 3F 66 0 0 0 *|pmaxud|rx, mx
        2 40 66 0 0 0 *|pmulld|rx, mx
        2 59 66 0 2 0 *|vpbroadcastq|ry, mx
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
        2 F6 66 1 0 0 *|adcx|r8, m8
        2 F6 66 1 0 1 *|adcx|r8, qword m
        2 F6 F2 1 1 0 *|mulx|r8, v8, m8
        2 F6 F2 1 1 1 *|mulx|r8, v8, qword m
        2 F6 F3 1 0 0 *|adox|r8, m8
        2 F6 F3 1 0 1 *|adox|r8, qword m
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
        3 38 66 0 2 0 *|vinserti128|ry, vy, mx, i
        3 39 66 0 2 0 *|vextracti128|mx, ry, i
        3 44 66 0 0 0 *|pclmulqdq|rx, mx, i
        3 F0 F2 0 1 0 *|rorx|r4, m4, i
        3 F0 F2 1 1 0 *|rorx|r8, m8, i
        """;
}
