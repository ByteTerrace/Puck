using System.Numerics;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Numbers longer than 128 bits, written in the language from <c>mul_wide</c>, <c>add_carry</c> and <c>sub_borrow</c>
/// (spec/lang.md §4): what the code gives, and that it is the instructions one would write by hand.
/// </summary>
public static unsafe class LongLaws {
    const int Limbs = 4;

    /// <summary>
    /// Four words by four, by columns (Comba, <i>Exponentiation cryptosystems on the IBM PC</i>, IBM Systems Journal 29:4, 1990):
    /// each product is added into three words that then move down by one.
    /// </summary>
    static string Multiply() {
        static string At(string p, int i) => i == 0 ? p : $"{p} + {8 * i}";
        static string Product(int i, int j) => $"  let p{i}{j} = mul_wide(load(u64, {At("a", i)}), load(u64, {At("b", j)}))\n";
        var sb = new System.Text.StringBuilder("module Long\nexport fn multiply(a: ptr, b: ptr, r: ptr) {\n");
        sb.Append(Product(0, 0)).Append("  store(u64, r, wrap(u64(p00)))\n  var c0 = u64(p00 >> 64)\n  var c1: u64 = 0\n  var c2: u64 = 0\n");
        const int last = (2 * Limbs) - 2;
        for (var column = 1; column <= last; column++) {
            for (var i = Math.Max(0, column - Limbs + 1); i <= Math.Min(column, Limbs - 1); i++) {
                var n = $"{i}{column - i}";
                sb.Append(Product(i, column - i)).Append($"  let x{n} = add_carry(c0, wrap(u64(p{n})), false)\n  let y{n} = add_carry(c1, u64(p{n} >> 64), x{n}.carry)\n");
                sb.Append(column < last ? $"  c2 = add_carry(c2, 0, y{n}.carry).sum\n" : "").Append($"  c0 = x{n}.sum\n  c1 = y{n}.sum\n");
            }
            sb.Append($"  store(u64, {At("r", column)}, c0)\n  c0 = c1\n").Append(column < last ? "  c1 = c2\n  c2 = 0\n" : "");
        }
        return sb.Append($"  store(u64, {At("r", last + 1)}, c0)\n}}\n").ToString();
    }

    static BigInteger Number(ulong* words, int count) => new(new ReadOnlySpan<byte>(words, 8 * count), isUnsigned: true);

    static void Fill(Random rng, ulong* words, int count) {
        for (var i = 0; i < count; i++) {
            words[i] = rng.Next(4) switch { 0 => ulong.MaxValue, 1 => 0, 2 => 1UL << rng.Next(64), _ => (ulong)rng.NextInt64() << 1 | (uint)rng.Next(2) };
        }
    }

    [Law("x86/long-multiply")]
    public static void LongMultiply() {
        var c = FrontLaws.Compile(Multiply());
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Load(c.Modules["Long"].Pir!, ["multiply"]);
        ulong* a = stackalloc ulong[Limbs], b = stackalloc ulong[Limbs], r = stackalloc ulong[2 * Limbs];
        var rng = new Random(4);
        for (var i = 0; i < 20_000; i++) {
            if (i == 0) {
                new Span<ulong>(a, Limbs).Fill(ulong.MaxValue);
                new Span<ulong>(b, Limbs).Fill(ulong.MaxValue);
            } else {
                Fill(rng, a, Limbs);
                Fill(rng, b, Limbs);
            }
            native.Call("multiply", (long)a, (long)b, (long)r);
            Assert.Equal(Number(a, Limbs) * Number(b, Limbs), Number(r, 2 * Limbs), $"{Number(a, Limbs)} × {Number(b, Limbs)}");
        }

        // By hand: one mul a product, then an add and an adc for its words and an adc for the column's third.
        var placed = native.Code.Function("multiply");
        var made = X64Text.Names(native.Code.Text.AsSpan(placed.Offset, placed.Size));
        string[] moves = ["mov", "lea", "push", "pop", "frame", "ret"];
        var products = Enumerable.Repeat("mulx add adc adc", (Limbs * Limbs) - 2);
        Assert.Equal($"mulx {string.Join(' ', products)} mulx add adc", string.Join(' ', made.Where(n => !moves.Contains(n))), "the instructions that compute");
        // Two loads and rdx for each product, eight stores, and the columns' moves and the frame: nothing spilled, no address made apart.
        Assert.True(made.Count(moves.Contains) <= 5 * Limbs * Limbs, $"{made.Count(moves.Contains)} instructions move: {string.Join(' ', made)}");
    }

    /// <summary>Sums and differences in a loop, where the carry goes round as a bool, against BigInteger.</summary>
    [Law("x86/long-sums")]
    public static void Sums() {
        var page = FrontLaws.LanguageExamples().Single(s => s.StartsWith("module Long\n", StringComparison.Ordinal));
        var c = FrontLaws.Compile(page);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Load(c.Modules["Long"].Pir!, ["add", "subtract", "scale"]);
        ulong* a = stackalloc ulong[4], b = stackalloc ulong[4], r = stackalloc ulong[4];
        var rng = new Random(5);
        var full = BigInteger.One << 256;
        for (var i = 0; i < 20_000; i++) {
            Fill(rng, a, 4);
            Fill(rng, b, 4);
            var (x, y) = (Number(a, 4), Number(b, 4));
            Assert.Equal(x + y >= full ? 1L : 0, native.Call("add", (long)a, (long)b, (long)r) & 1, $"{x} + {y} carries");
            Assert.Equal((x + y) % full, Number(r, 4), $"{x} + {y}");
            Assert.Equal(x < y ? 1L : 0, native.Call("subtract", (long)a, (long)b, (long)r) & 1, $"{x} - {y} borrows");
            Assert.Equal(((x - y) % full + full) % full, Number(r, 4), $"{x} - {y}");
            var high = (ulong)native.Call("scale", (long)a, (long)b[0], (long)r);
            Assert.Equal(x * b[0], ((BigInteger)high << 256) + Number(r, 4), $"{x} × {b[0]}");
        }
    }
}

/// <summary>The names of the instructions the compiler emits, for laws about what code is made of. It knows only those.</summary>
static class X64Text {
    static readonly string[] Group = ["add", "or", "adc", "sbb", "and", "sub", "xor", "cmp"];

    public static List<string> Names(ReadOnlySpan<byte> code) {
        var names = new List<string>();
        for (var at = 0; at < code.Length;) {
            names.Add(One(code, ref at));
        }
        return names;
    }

    static string One(ReadOnlySpan<byte> code, ref int at) {
        var from = at;
        while (code[at] is 0x66 or 0xF2 or 0xF3 or 0xF0) {
            at++;
        }
        if (code[at] == 0xC4) {
            var map = code[at + 1] & 31;
            var opcode = code[at + 3];
            at += 4;
            Operand(code, ref at, out _, out _);
            return (map, opcode) switch { (2, 0xF6) => "mulx", (2, 0xF7) => "shiftx", _ => throw Unknown(code, from) };
        }
        var rex = code[at] is >= 0x40 and <= 0x4F ? code[at++] : 0;
        var op = code[at++];
        int reg, rm;
        switch (op) {
            case >= 0x50 and <= 0x57: return "push";
            case >= 0x58 and <= 0x5F: return "pop";
            case 0xC3: return "ret";
            case >= 0xB8 and <= 0xBF:
                at += (rex & 8) != 0 ? 8 : 4;
                return "mov";
            case >= 0x70 and <= 0x7F or 0xEB:
                at++;
                return op == 0xEB ? "jmp" : "jcc";
            case 0xE8 or 0xE9:
                at += 4;
                return op == 0xE8 ? "call" : "jmp";
            case < 0x40 when (op & 7) is 1 or 3:
                Operand(code, ref at, out _, out _);
                return Group[op >> 3];
            case 0x81 or 0x83:
                Operand(code, ref at, out reg, out rm);
                at += op == 0x83 ? 1 : 4;
                return rm == 4 && (rex & 1) == 0 ? "frame" : Group[reg];
            case 0x88 or 0x89 or 0x8B or 0x63:
                Operand(code, ref at, out _, out _);
                return "mov";
            case 0xC7:
                Operand(code, ref at, out _, out _);
                at += 4;
                return "mov";
            case 0x8D:
                Operand(code, ref at, out _, out _);
                return "lea";
            case 0x85:
                Operand(code, ref at, out _, out _);
                return "test";
            case 0xC1:
                Operand(code, ref at, out _, out _);
                at++;
                return "shift";
            case 0xF7:
                Operand(code, ref at, out reg, out _);
                return reg switch { 2 => "not", 3 => "neg", 4 => "mul", 5 => "imul", 6 => "div", 7 => "idiv", _ => throw Unknown(code, from) };
            case 0x0F: {
                var second = code[at++];
                if (second is >= 0x80 and <= 0x8F) {
                    at += 4;
                    return "jcc";
                }
                Operand(code, ref at, out _, out _);
                at += second is 0xA4 or 0xAC or 0xBA ? 1 : 0;
                return second switch {
                    0xB6 or 0xB7 or 0xBE or 0xBF => "movx", 0xAF => "imul", 0xBA => "bt", 0xA4 or 0xAC => "shiftd", 0xBD => "lzcnt",
                    >= 0x40 and <= 0x4F => "cmov", >= 0x90 and <= 0x9F => "set", _ => throw Unknown(code, from),
                };
            }
            default: throw Unknown(code, from);
        }
    }

    static LawFailure Unknown(ReadOnlySpan<byte> code, int at) => new($"no name is known for the bytes {Convert.ToHexString(code[at..Math.Min(at + 8, code.Length)])} at {at}");

    /// <summary>Passes a ModRM byte, its SIB byte and its displacement. <paramref name="rm"/> is a register's number, or -1 for memory.</summary>
    static void Operand(ReadOnlySpan<byte> code, ref int at, out int reg, out int rm) {
        var b = code[at++];
        var (mod, low) = (b >> 6, b & 7);
        (reg, rm) = (b >> 3 & 7, mod == 3 ? low : -1);
        if (mod == 3) {
            return;
        }
        var wide = mod == 0 && low == 5;
        if (low == 4) {
            wide = mod == 0 && (code[at++] & 7) == 5;
        }
        at += wide ? 4 : mod switch { 1 => 1, 2 => 4, _ => 0 };
    }
}
