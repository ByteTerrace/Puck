using System.Buffers.Binary;
using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>The operations on a word's bits (spec/arithmetic.md §3): rotates, the byte order, and the counts, against .NET's BitOperations and BinaryPrimitives.</summary>
public static unsafe class BitLaws {
    static readonly string[] Reads = ["bswap", "popcount", "lzcnt", "tzcnt"];

    /// <summary>What .NET gives for an operation on a word of 16, 32 or 64 bits.</summary>
    static ulong Reference(string op, int width, ulong x, ulong n = 0) => (op, width) switch {
        ("rotl", 32) => BitOperations.RotateLeft((uint)x, (int)(uint)n), ("rotl", _) => BitOperations.RotateLeft(x, (int)n),
        ("rotr", 32) => BitOperations.RotateRight((uint)x, (int)(uint)n), ("rotr", _) => BitOperations.RotateRight(x, (int)n),
        ("bswap", 16) => BinaryPrimitives.ReverseEndianness((ushort)x), ("bswap", 32) => BinaryPrimitives.ReverseEndianness((uint)x), ("bswap", _) => BinaryPrimitives.ReverseEndianness(x),
        ("popcount", _) => (ulong)BitOperations.PopCount(x),
        ("lzcnt", 32) => (ulong)BitOperations.LeadingZeroCount((uint)x), ("lzcnt", _) => (ulong)BitOperations.LeadingZeroCount(x),
        ("tzcnt", 32) => (ulong)BitOperations.TrailingZeroCount((uint)x), _ => (ulong)BitOperations.TrailingZeroCount(x),
    };

    static IEnumerable<ulong> Words(int width, int random) {
        var rng = new Random(width);
        var most = ulong.MaxValue >> (64 - width);
        ulong[] edges = [0, most, 0x0123456789ABCDEF & most, 0x00FF00FF00FF00FF & most];
        return edges.Concat(Enumerable.Range(0, width).SelectMany(i => new[] { 1UL << i, (1UL << i) - 1, most << i & most })).Concat(Enumerable.Range(0, random).Select(_ => (ulong)rng.NextInt64() << 1 >> rng.Next(64) & most));
    }

    /// <summary>Every operation on every edge and on random words, with the count a constant and not, in the interpreter and as code.</summary>
    [Law("x86/bits")]
    public static void Bits() {
        int[] counts = [0, 1, 7, 8, 31, 32, 33, 63, 64, 100];
        var text = new System.Text.StringBuilder("module bits\n");
        foreach (var t in new[] { "u32", "u64" }) {
            foreach (var op in new[] { "rotl", "rotr" }) {
                text.Append($"\nfn @{op}_{t}(%x: {t}, %n: {t}) -> ({t}) effect pure {{\n  %r = {op} %x, %n\n  return %r\n}}\n");
                // The count and the word each want cl's register, and five values stand across the turn.
                text.Append($"\nfn @{op}_{t}_full(%n: {t}, %x: {t}, %c: {t}) -> ({t}) effect pure {{\n  %a = {op} %x, %n\n  %b = {op} %n, %x\n  %d = {op} %a, %c\n  %e = {op} %c, %b\n  %f = {op} %n, %n\n  %g = xor %a, %b\n  %h = xor %d, %e\n  %i = xor %g, %h\n  %j = xor %i, %f\n  %k = xor %j, %c\n  return %k\n}}\n");
                foreach (var c in counts) {
                    text.Append($"\nfn @{op}_{t}_{c}(%x: {t}) -> ({t}) effect pure {{\n  %n = const {t} {c}\n  %r = {op} %x, %n\n  return %r\n}}\n");
                }
            }
        }
        foreach (var (op, t) in Reads.SelectMany(op => new[] { (op, "u32"), (op, "u64") }).Append(("bswap", "u16"))) {
            text.Append($"\nfn @{op}_{t}(%x: {t}) -> ({t}) effect pure {{\n  %r = {op} %x\n  return %r\n}}\n");
        }
        var module = Pir.Parser.Parse(text.ToString());
        Verifier.Verify(module);
        Assert.Equal(text.ToString().Trim(), Printer.Print(module).Trim(), "the text form reads back");
        using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
        var interpreter = new Interpreter(module, []);
        void Same(string function, int width, ulong want, params ulong[] a) {
            Assert.Equal(want, (ulong)interpreter.Call(function, [.. a.Select(x => new BigInteger[] { x })])[0][0], $"{function}({string.Join(", ", a.Select(x => $"0x{x:x}"))}) in the interpreter");
            Assert.Equal(want, (ulong)native.Call(function, [.. a.Select(x => (long)x)]) & ulong.MaxValue >> (64 - width), $"{function}({string.Join(", ", a.Select(x => $"0x{x:x}"))}) as code");
        }
        foreach (var width in new[] { 32, 64 }) {
            var words = Words(width, 200).ToList();
            foreach (var op in new[] { "rotl", "rotr" }) {
                for (var i = 0; i < words.Count; i++) {
                    var (x, n, c) = (words[i], i % 3 == 0 ? (ulong)(i % 140) : words[(i * 7 + 3) % words.Count], words[(i * 5 + 1) % words.Count]);
                    Same($"{op}_u{width}", width, Reference(op, width, x, n), x, n);
                    ulong R(ulong a, ulong b) => Reference(op, width, a, b);
                    Same($"{op}_u{width}_full", width, R(x, n) ^ R(n, x) ^ R(R(x, n), c) ^ R(c, R(n, x)) ^ R(n, n) ^ c, n, x, c);
                    var k = counts[i % counts.Length];
                    Same($"{op}_u{width}_{k}", width, Reference(op, width, x, (ulong)k), x);
                }
            }
            foreach (var op in Reads) {
                foreach (var x in words) {
                    Same($"{op}_u{width}", width, Reference(op, width, x), x);
                }
            }
        }
        foreach (var x in Words(16, 100)) {
            Same("bswap_u16", 16, Reference("bswap", 16, x), x);
        }
    }

    static Module Lowered(string text) {
        var c = FrontLaws.Compile(text);
        Assert.True(c.Succeeded, $"it checks:\n{string.Join("\n", c.Diagnostics)}\n{text}");
        return c.Modules.Values.Single().Pir!;
    }

    static byte[] Code(Module m, string function) {
        var code = Compiler.X64.Linker.Compile(m, [function], false);
        var f = code.Function(function);
        return code.Text[f.Offset..(f.Offset + f.Size)];
    }

    /// <summary>
    /// The instructions of a leaf that holds nothing but rorx (C4, map 3, F2, F0 with its immediate), xor and mov between registers of 64
    /// bits or of 32, and ret (Intel SDM); anything else is named by its bytes.
    /// </summary>
    static List<string> Instructions(byte[] code) {
        var found = new List<string>();
        for (var i = 0; i < code.Length;) {
            var (name, size) = code.AsSpan(i) switch {
                [0xC4, var map, var pre, 0xF0, >= 0xC0, var count, ..] when (map & 31) == 3 && (pre & 0x7F) == 0x7B => ($"rorx {count}", 6),
                [0x48 or 0x49 or 0x4C or 0x4D, 0x33, >= 0xC0, ..] => ("xor", 3),
                [0x48 or 0x49 or 0x4C or 0x4D, 0x8B, >= 0xC0, ..] => ("mov", 3),
                [>= 0x40 and <= 0x47, 0x33, >= 0xC0, ..] => ("xor", 3),
                [0x33, >= 0xC0, ..] => ("xor", 2),
                [0xC3] => ("ret", 1),
                var rest => (Convert.ToHexString(rest), rest.Length),
            };
            found.Add(name);
            i += size;
        }
        return found;
    }

    static int Uses(byte[] code, params byte[] opcode) => Enumerable.Range(0, code.Length - opcode.Length).Count(i => code.AsSpan(i, opcode.Length).SequenceEqual(opcode));

    /// <summary>SHA-256's Σ0 and Σ1 (FIPS 180-4 §4.1.2) are three rorx each, with the standard's counts as immediates, and no shift, call or cl.</summary>
    [Law("x86/sigma-is-rorx")]
    public static void Sigma() {
        var m = Lowered("""
            module Sigma
            export fn sum0(x: u32) -> u32 { return rotr(x, 2) ^ rotr(x, 13) ^ rotr(x, 22) }
            export fn sum1(x: u32) -> u32 { return rotr(x, 6) ^ rotr(x, 11) ^ rotr(x, 25) }
            export fn left(x: u64) -> u64 { return rotl(x, 14) ^ rotl(x, 64) }
            """);
        foreach (var (f, want) in new[] { ("sum0", "rorx 2, rorx 13, xor, rorx 22, xor, ret"), ("sum1", "rorx 6, rorx 11, xor, rorx 25, xor, ret"), ("left", "rorx 50, rorx 0, xor, ret") }) {
            Assert.Equal(want, string.Join(", ", Instructions(Code(m, f)).Where(i => i != "mov")), $"{f}, its moves left out");
        }
    }

    /// <summary>In the language: bare numbers, what each count proves, and the refusals with their fixes.</summary>
    [Law("front/bits")]
    public static void Language() {
        var m = Lowered("""
            module Bits
            const turned: u32 = rotl(0x80000001, 33)
            const swapped: u64 = bswap(1)
            export fn top(x: u32) -> u32 {
              if x == 0 { return 32 }
              return (x << lzcnt(x)) ^ (x >> tzcnt(x)) ^ (1 << (popcount(x) - 1))
            }
            export fn known(x: u64) -> u64 {
              let low = x & 255
              return popcount(low) + lzcnt(low) - 56 + u64(turned) + swapped
            }
            export fn wanted(x: bool) -> u64 { return rotl(clamp(5, 1, 9), if x then 1 else 2) ^ lzcnt(min(1, 3)) }
            export fn half(x: u16) -> u16 { return bswap(x) }
            """);
        using var native = Native.Load(m, ["top", "known", "half", "wanted"]);
        foreach (var x in Words(32, 50).Select(x => (uint)x).Where(x => x != 0)) {
            var want = (x << BitOperations.LeadingZeroCount(x)) ^ (x >> BitOperations.TrailingZeroCount(x)) ^ (1u << (BitOperations.PopCount(x) - 1));
            Assert.Equal(want, (uint)native.Call("top", x), $"top({x})");
        }
        Assert.Equal((ulong)(4 + 60 - 56 + 3) + BinaryPrimitives.ReverseEndianness(1UL), (ulong)native.Call("known", 15), "constants, and the ranges of two counts");
        Assert.Equal((10L ^ 63, 20L ^ 63), (native.Call("wanted", 1), native.Call("wanted", 0)), "the place's type reaches both arguments");
        Assert.Equal(0x3412L, native.Call("half", 0x1234) & 0xFFFF, "a u16's bytes");
        foreach (var (body, code, mended) in new[] {
            ("fn f(x: i32) -> u32 { return rotl(x, 3) }", "T001", "rotl(u32(x), 3)"), ("fn f(x: u64, n: u32) -> u64 { return rotr(x, n) }", "T001", "rotr(x, u64(n))"),
            ("fn f(x: i64) -> u64 { return popcount(x) }", "T001", "popcount(u64(x))"), ("fn f(x: fixed) -> u32 { return bswap(x) }", "T001", "return 0"),
            ("fn f(x: u16) -> u32 { return lzcnt(x) }", "T001", "lzcnt(u32(x))"), ("fn f(x: u32) -> u32 { return rotl(x) }", "T018", "rotl(x, 0)"),
            // The count takes the word's type, so the fix converts the count and never the word.
            ("fn f(x: u32, n: i32) -> u32 { return rotl(x, n) }", "T001", "rotl(x, u32(n))"), ("fn f(x: u32, n: i32) -> u32 { return rotl(x, abs(max(n, 0))) }", "T001", "rotl(x, u32(abs(max(n, 0))))"),
        }) {
            var text = $"module M\n{body}\n";
            var c = FrontLaws.Compile(text);
            Assert.Equal(code, c.Diagnostics[0].Code, $"{body}: {string.Join("\n", c.Diagnostics)}");
            Assert.True(Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics).Contains(mended, StringComparison.Ordinal), $"{body} mends to {mended}:\n{Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics)}");
        }
    }

    /// <summary>The checksum's step against .NET's, with either operand a constant, the word in memory, and one value as both; and that it is linear, which is why it alone serves no table.</summary>
    [Law("x86/crc32")]
    public static void Crc32() {
        var module = Pir.Parser.Parse("""
            module checksums

            fn @step(%h: u32, %x: u64) -> (u32) effect pure {
              %r = crc32 %h, %x
              return %r
            }

            fn @zero(%x: u64) -> (u32) effect pure {
              %h = const u32 0
              %r = crc32 %h, %x
              return %r
            }

            fn @fixed(%h: u32) -> (u32) effect pure {
              %x = const u64 13564551349226283307
              %r = crc32 %h, %x
              return %r
            }

            fn @itself(%h: u32) -> (u32) effect pure {
              %x = convert u64, %h
              %r = crc32 %h, %x
              %s = xor %r, %h
              return %s
            }

            fn @kept(%h: u32, %x: u64) -> (u32) effect pure {
              %r = crc32 %h, %x
              %q = mul.wrap %r, %h
              %y = convert u64, %q
              %s = crc32 %h, %y
              %t = xor %s, %h
              return %t
            }

            fn @read(%p: ptr, %h: u32) -> (u32) effect node {
              %x = load u64, %p + 3
              %r = crc32 %h, %x
              %y = load u64, %p + 11
              %s = crc32 %r, %y
              return %s
            }
            """);
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
        var bytes = new byte[19];
        var rng = new Random(3);
        foreach (var x in Words(64, 300)) {
            var h = (uint)rng.NextInt64();
            Assert.Equal((BigInteger)BitOperations.Crc32C(h, x), Int.Crc32(h, x), $"crc32({h}, {x}) by its definition");
            Assert.Equal((long)BitOperations.Crc32C(h, x), native.Call("step", h, (long)x), $"crc32({h}, {x})");
            Assert.Equal((long)BitOperations.Crc32C(0, x), native.Call("zero", (long)x), $"crc32(0, {x})");
            Assert.Equal((long)BitOperations.Crc32C((uint)x, 13564551349226283307), native.Call("fixed", (uint)x), $"crc32({(uint)x}, a constant)");
            Assert.Equal((long)(BitOperations.Crc32C((uint)x, (uint)x) ^ (uint)x), native.Call("itself", (uint)x), $"crc32({(uint)x}, itself)");
            // The state is read again after each step, so the result may take the register its word leaves and not the state's.
            Assert.Equal((long)(BitOperations.Crc32C(h, (ulong)unchecked(BitOperations.Crc32C(h, x) * h)) ^ h), native.Call("kept", h, (long)x), $"crc32({h}, {x}), its state kept");
            rng.NextBytes(bytes);
            fixed (byte* p = bytes) {
                Assert.Equal((long)BitOperations.Crc32C(BitOperations.Crc32C(h, BitConverter.ToUInt64(bytes, 3)), BitConverter.ToUInt64(bytes, 11)), native.Call("read", (nint)p, h), "two words read");
            }
            Assert.Equal(0L, native.Call("zero", (long)x) ^ native.Call("zero", (long)(x ^ 0x5555)) ^ native.Call("zero", 0x5555), "what changes in the word changes the same bits, whatever the word");
        }
    }

    /// <summary>crc32 in the language: RFC 3720's example by words, a constant, and the refusals.</summary>
    [Law("front/crc32")]
    public static void Checksums() {
        var m = Lowered("""
            module Sums
            const first: u32 = crc32(0xFFFFFFFF, 0)
            export fn rising(p: ptr) -> u32 {
              var h: u32 = 0xFFFFFFFF
              for i in 0..4 { h = crc32(h, load(u64, p + u64(i) * 8)) }
              return ~h
            }
            export fn told() -> u32 { return first }
            """);
        using var native = Native.Load(m, ["rising", "told"]);
        fixed (byte* p = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()) {
            Assert.Equal(0x46dd794eL, native.Call("rising", (nint)p), "the 32 bytes 0 to 31 (RFC 3720, appendix B.4)");
        }
        Assert.Equal((long)BitOperations.Crc32C(uint.MaxValue, 0UL), native.Call("told"), "a constant");
        foreach (var (body, code, mended) in new[] {
            ("fn f(h: u64, x: u64) -> u32 { return crc32(h, x) }", "T001", "crc32(u32(h), x)"), ("fn f(h: u32, x: u32) -> u32 { return crc32(h, x) }", "T001", "crc32(h, u64(x))"),
            ("fn f(h: u32) -> u32 { return crc32(h) }", "T018", "crc32(h, 0)"), ("fn f(h: u32, x: u64) -> u64 { return crc32(h, x) }", "T001", "u64(crc32(h, x))"),
            ("state { n: i32 = 0 }\ntick { n = 1 }\npass p: graphics(screen, clear = (0, 0, 0, 1)) {\n  vertex(i: vertex_index) -> position { (corner(i), 0, f32(crc32(1, 2))) }\n  fragment -> color0 { (1, 1, 1, 1) }\n  draw 3\n}", "E003", "f32(0)"),
        }) {
            var c = FrontLaws.Compile($"module M\n{body}\n");
            Assert.Equal(code, c.Diagnostics[0].Code, $"{body}: {string.Join("\n", c.Diagnostics)}");
            Assert.True(Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics).Contains(mended, StringComparison.Ordinal), $"{body} mends to {mended}:\n{Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics)}");
        }
    }

    /// <summary>The product without carries in the language: a constant, what its range proves, a tick that calls it, and the refusals.</summary>
    [Law("front/clmul")]
    public static void Carryless() {
        var m = Lowered("""
            module Clear
            const nine: u128 = clmul(3, 7)
            const primes: [u8; 8] = (2, 3, 5, 7, 11, 13, 17, 19)
            export fn spread(x: u64) -> u64 { return wrap(u64(clmul(x, 18446744073709551615))) }
            export fn proved(x: u64, y: u64) -> u64 { return u64(primes[clmul(x & 3, y & 3)]) + u64(nine) }
            export fn divided(x: u64) -> u64 { return 100 / u64(clmul(max(x & 7, 4), 8)) }
            """);
        using var native = Native.Load(m, ["spread", "proved", "divided"]);
        // Each bit comes out as how many ones lie at or under it, odd or even: the prefix of ones that a quote begins and ends.
        foreach (var x in Words(64, 50)) {
            var want = 0UL;
            for (var i = 0; i < 64; i++) {
                want |= (ulong)(BitOperations.PopCount(x << (63 - i)) & 1) << i;
            }
            Assert.Equal(want, (ulong)native.Call("spread", (long)x), $"spread({x})");
        }
        Assert.Equal((13L + 9, 3L), (native.Call("proved", 3, 3), native.Call("divided", 0)), "3 times 3 is 5, below eight; and 4 times 8 is never zero");
        foreach (var (body, code, mended) in new[] {
            ("fn f(x: i64, y: u64) -> u128 { return clmul(x, y) }", "T001", "clmul(u64(x), y)"), ("fn f(x: u32, y: u64) -> u128 { return clmul(y, x) }", "T001", "clmul(y, u64(x))"),
            ("fn f(x: u64) -> u128 { return clmul(x) }", "T018", "clmul(x, 0)"), ("fn f(x: u64) -> u64 { return clmul(x, 3) }", "T001", "u64(clmul(x, 3))"),
            ("state { n: i32 = 0 }\nfn f(x: u32) -> f32 { return f32(u32(clmul(3, 5) & 7)) }\ntick { n = 1 }\npass p: graphics(screen, clear = (0, 0, 0, 1)) {\n  vertex(i: vertex_index) -> position { (corner(i), 0, f(1)) }\n  fragment -> color0 { (1, 1, 1, 1) }\n  draw 3\n}", "E003", "(corner(i), 0, 0)"),
            ("const t: [u8; 4] = (1, 2, 3, 4)\nfn f(x: u64) -> u8 { return t[clmul(x & 3, 3)] }", "R005", "min(clmul(x & 3, 3), 3)"),
        }) {
            var c = FrontLaws.Compile($"module M\n{body}\n");
            Assert.Equal(code, c.Diagnostics[0].Code, $"{body}: {string.Join("\n", c.Diagnostics)}");
            Assert.True(Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics).Contains(mended, StringComparison.Ordinal), $"{body} mends to {mended}:\n{Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics)}");
        }
    }

    /// <summary>A word read or written in big-endian order is one movbe. One that is also read as it lay keeps its load.</summary>
    [Law("x86/big-endian-is-movbe")]
    public static void BigEndian() {
        var m = Lowered("""
            module Net
            fn big(p: ptr) -> u32 { return bswap(load(u32, p)) }
            export fn flip(to: ptr, from: ptr) {
              store(u64, to, bswap(load(u64, from + 1)))
              store(u32, to + 8, big(from + 9))
              store(u32, to + 12, bswap(big(from + 9)))
              store(u16, to + 16, bswap(load(u16, from + 3)))
              let both = load(u32, from + 5)
              store(u32, to + 18, bswap(both) ^ both)
            }
            """);
        var inlined = Inliner.Run(m, ["flip"]);
        byte[] load = [0x0F, 0x38, 0xF0], store = [0x0F, 0x38, 0xF1];
        // The two 64-bit and 32-bit loads and the reload are movbe; a value turned twice is stored turned back.
        Assert.Equal((3, 1), (Uses(Code(inlined, "flip"), load), Uses(Code(inlined, "flip"), store)), "movbe loads and stores");
        var from = Enumerable.Range(1, 32).Select(i => (byte)(i * 37)).ToArray();
        foreach (var module in new[] { m, inlined }) {
            using var native = Native.Load(module, ["flip"]);
            var to = new byte[32];
            fixed (byte* t = to, f = from) {
                native.Call("flip", (nint)t, (nint)f);
            }
            var want = new byte[32];
            BinaryPrimitives.WriteUInt64LittleEndian(want, BinaryPrimitives.ReadUInt64BigEndian(from.AsSpan(1)));
            BinaryPrimitives.WriteUInt32LittleEndian(want.AsSpan(8), BinaryPrimitives.ReadUInt32BigEndian(from.AsSpan(9)));
            BinaryPrimitives.WriteUInt32LittleEndian(want.AsSpan(12), BinaryPrimitives.ReadUInt32LittleEndian(from.AsSpan(9)));
            BinaryPrimitives.WriteUInt16LittleEndian(want.AsSpan(16), BinaryPrimitives.ReadUInt16BigEndian(from.AsSpan(3)));
            BinaryPrimitives.WriteUInt32LittleEndian(want.AsSpan(18), BinaryPrimitives.ReadUInt32BigEndian(from.AsSpan(5)) ^ BinaryPrimitives.ReadUInt32LittleEndian(from.AsSpan(5)));
            Assert.Bytes(want, to, "BinaryPrimitives' words");
        }
    }

    /// <summary>A fragment whose pixel holds one operation's word as its four bytes: eight rows an operation, and a word made from the pixel's place.</summary>
    const string Pixels = """
        module bits

        fn @whole(%at: f32) -> (u32) effect pure {
          %zero = const u32 0
          %one = const u32 1
          %n = loop bound 64 carry(%k: u32 = %zero) -> (u32) {
            %next = add %k, %one
            %edge = convert f32, %next
            %more = lt %edge, %at
            %r = select %more, %next, %k
            next %r while %more
          }
          return %n
        }

        fn @bits(%pixel: vec4<f32> @frag_coord) -> (vec4<f32> @location(0)) effect gpu stage fragment {
          %px = extract %pixel, 0
          %py = extract %pixel, 1
          %x = call @whole(%px) -> (u32)
          %y = call @whole(%py) -> (u32)
          %row = const u32 64
          %up = mul %y, %row
          %i = add %up, %x
          %golden = const u32 2654435769
          %seven = const u32 7
          %in = and %y, %seven
          %first = const u32 1
          %mixed = mul.wrap %i, %golden
          %bit = rotl %first, %x
          %edge = lt %in, %first
          %w0 = select %edge, %bit, %mixed
          %none = const u32 0
          %blank = eq %i, %none
          %tail = const u32 63
          %last = eq %x, %tail
          %w = select %last, %none, %w0
          %three = const u32 3
          %op = shr %y, %three
          %thirteen = const u32 13
          %r0 = rotl %w, %i
          %r1 = rotr %w, %i
          %r2 = rotl %w, %seven
          %r3 = rotr %w, %thirteen
          %r4 = bswap %w
          %r5 = popcount %w
          %r6 = lzcnt %w
          %r7 = tzcnt %w
          %c1 = eq %op, %first
          %two = const u32 2
          %c2 = eq %op, %two
          %c3 = eq %op, %three
          %four = const u32 4
          %c4 = eq %op, %four
          %five = const u32 5
          %c5 = eq %op, %five
          %six = const u32 6
          %c6 = eq %op, %six
          %c7 = eq %op, %seven
          %s1 = select %c1, %r1, %r0
          %s2 = select %c2, %r2, %s1
          %s3 = select %c3, %r3, %s2
          %s4 = select %c4, %r4, %s3
          %s5 = select %c5, %r5, %s4
          %s6 = select %c6, %r6, %s5
          %s7 = select %c7, %r7, %s6
          %byte = const u32 255
          %eight = const u32 8
          %sixteen = const u32 16
          %high = const u32 24
          %b0 = and %s7, %byte
          %t1 = shr %s7, %eight
          %b1 = and %t1, %byte
          %t2 = shr %s7, %sixteen
          %b2 = and %t2, %byte
          %b3 = shr %s7, %high
          %bytes = vec vec4<u32>, %b0, %b1, %b2, %b3
          %f = convert vec4<f32>, %bytes
          %scale = const f32 255
          %color = div %f, %scale
          return %color
        }
        """;

    static byte[] Fragment() {
        var m = Pir.Parser.Parse(Pixels);
        Verifier.Verify(m);
        return SpirV.Backend.Compile(m, "bits");
    }

    [Law("spirv/bits")]
    public static void Shader() => SpirVLaws.Validate(Fragment());

    /// <summary>The GPU gives .NET's word at every pixel: a count past the width, a word of zero and each single bit among them.</summary>
    [Law("gpu/bits-readback")]
    public static void Readback() {
        var (pixels, device) = GpuLaws.Draw(Fragment(), [0f, 0f, 16f, 0f, 0f, 0f, 0f, 0f]);
        string[] ops = ["rotl", "rotr", "rotl", "rotr", "bswap", "popcount", "lzcnt", "tzcnt"];
        for (var y = 0; y < 64; y++) {
            for (var x = 0; x < 64; x++) {
                var i = (uint)((y * 64) + x);
                var w = x == 63 ? 0 : (y & 7) < 1 ? BitOperations.RotateLeft(1u, x) : unchecked(i * 2654435769u);
                var n = (y >> 3) switch { 2 => 7u, 3 => 13u, _ => i };
                Assert.Equal((uint)Reference(ops[y >> 3], 32, w, n), BitConverter.ToUInt32(pixels, (int)(4 * i)), $"{ops[y >> 3]}(0x{w:x}, {n}) at ({x}, {y}) on {device}");
            }
        }
    }
}
