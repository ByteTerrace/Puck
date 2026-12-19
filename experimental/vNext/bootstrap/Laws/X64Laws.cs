using System.Globalization;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>Emitted arithmetic against the reference evaluator (spec/arithmetic.md), by running it.</summary>
public static class X64Laws {
    static string Pure(string name, string parameters, string result, string body) => $"fn @{name}({parameters}) -> ({result}) effect pure {{\n{body}  return %r\n}}\n";
    static readonly string[] Ints = ["i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64"];

    /// <summary>One function for every operation and type the vectors name; <c>op_type</c>, with '.' as '_'.</summary>
    static string Operations() {
        var sb = new System.Text.StringBuilder("module m\n");
        foreach (var t in new[] { "fixed", "fixed32" }) {
            foreach (var op in new[] { "add", "sub", "mul", "min", "max" }) {
                sb.Append(Pure($"{op}_{t}", $"%a: {t}, %b: {t}", t, $"  %r = {op} %a, %b\n"));
            }
            var most = t == "fixed" ? "140737488355327.99998" : "32767.99998";
            sb.Append(Pure($"div_{t}", $"%a: {t}, %b: {t}", t, $"  %d = prove %b, -{most}, {most}, nonzero\n  %r = div %a, %d\n"));
            sb.Append(Pure($"neg_{t}", $"%a: {t}", t, "  %r = neg %a\n"));
            sb.Append(Pure($"abs_{t}", $"%a: {t}", t, "  %r = abs %a\n"));
            sb.Append(Pure($"clamp_{t}", $"%a: {t}, %b: {t}, %c: {t}", t, "  %r = clamp %a, %b, %c\n"));
            sb.Append(Pure($"round_{t}", $"%a: {t}", "i64", "  %r = round i64, %a\n"));
            sb.Append(Pure($"floor_{t}", $"%a: {t}", "i64", "  %r = floor i64, %a\n"));
            sb.Append(Pure($"snorm_{t}", "%a: snorm16", t, $"  %r = convert {t}, %a\n"));
            foreach (var i in Ints) {
                sb.Append(Pure($"from_{i}_{t}", $"%a: {i}", t, $"  %r = convert {t}, %a\n"));
            }
        }
        sb.Append(Pure("crc32", "%a: u32, %b: u64", "u32", "  %r = crc32 %a, %b\n"));
        sb.Append(Pure("narrow", "%a: fixed", "fixed32", "  %r = narrow fixed32, %a\n"));
        sb.Append(Pure("widen", "%a: fixed32", "fixed", "  %r = convert fixed, %a\n"));
        foreach (var t in Ints) {
            var it = Enum.Parse<IntType>(t, true);
            foreach (var op in new[] { "add", "sub", "mul" }) {
                foreach (var mode in new[] { "", ".wrap", ".sat" }) {
                    sb.Append(Pure($"{op}{mode.Replace('.', '_')}_{t}", $"%a: {t}, %b: {t}", t, $"  %r = {op}{mode} %a, %b\n"));
                }
            }
            foreach (var op in new[] { "and", "or", "xor", "min", "max" }) {
                sb.Append(Pure($"{op}_{t}", $"%a: {t}, %b: {t}", t, $"  %r = {op} %a, %b\n"));
            }
            foreach (var op in new[] { "div", "rem" }) {
                var least = Int.Signed(it) ? Int.MinOf(it) + 1 : 0;
                sb.Append(Pure($"{op}_{t}", $"%a: {t}, %b: {t}", t, $"  %n = prove %a, {least}, {Int.MaxOf(it)}\n  %d = prove %b, {Int.MinOf(it)}, {Int.MaxOf(it)}, nonzero\n  %r = {op} %n, %d\n"));
            }
            foreach (var op in new[] { "shl", "shr" }) {
                sb.Append(Pure($"{op}_{t}", $"%a: {t}, %b: {t}", t, $"  %n = prove %b, 0, {Int.Width(it) - 1}\n  %r = {op} %a, %n\n"));
            }
            foreach (var op in t is "u32" or "u64" ? ["rotl", "rotr"] : Array.Empty<string>()) {
                sb.Append(Pure($"{op}_{t}", $"%a: {t}, %b: {t}", t, $"  %r = {op} %a, %b\n"));
            }
            foreach (var op in t is "u32" or "u64" ? ["bswap", "popcount", "lzcnt", "tzcnt"] : t == "u16" ? ["bswap"] : Array.Empty<string>()) {
                sb.Append(Pure($"{op}_{t}", $"%a: {t}", t, $"  %r = {op} %a\n"));
            }
            sb.Append(Pure($"not_{t}", $"%a: {t}", t, "  %r = not %a\n"));
            foreach (var u in Ints.Where(u => u != t)) {
                sb.Append(Pure($"wrap_{t}_{u}", $"%a: {t}", u, $"  %r = wrap {u}, %a\n"));
                if (Int.Width(it) > Int.Width(Enum.Parse<IntType>(u, true)) || Int.Signed(it) != Int.Signed(Enum.Parse<IntType>(u, true))) {
                    sb.Append(Pure($"narrow_{t}_{u}", $"%a: {t}", u, $"  %r = narrow {u}, %a\n"));
                }
            }
            foreach (var c in new[] { "eq", "ne", "lt", "le", "gt", "ge" }) {
                sb.Append(Pure($"{c}_{t}", $"%a: {t}, %b: {t}", "bool", $"  %r = {c} %a, %b\n"));
            }
        }
        return sb.ToString();
    }

    static readonly Shared<Native> All = new("the vectors' operations", () => {
        var m = Parser.Parse(Operations());
        return Native.Load(m, [.. m.Functions.Select(f => f.Name)]);
    });

    static long Run(string name, params BigInteger[] a) => All.Value.Call(name, [.. a.Select(x => (long)(ulong)(x & ulong.MaxValue))]);

    /// <summary>A result as its type's value: the register must hold it extended to 64 bits (spec/abi.md §1).</summary>
    static BigInteger Value(string type, long register) {
        var t = PType.Of(Enum.Parse<Kind>(type, true));
        var v = Literals.Value(t, (ulong)register);
        Assert.Equal(register, (long)(ulong)(v & ulong.MaxValue), $"a {type} result fills its register by its type");
        return v;
    }

    static BigInteger I(string s) => BigInteger.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Every table vector that gives a value, run as emitted code.</summary>
    [LawSource]
    public static IEnumerable<Law> Vectors() {
        foreach (var file in Directory.GetFiles(Path.Combine(Paths.Vectors, "fixed"), "*.txt").Order(StringComparer.Ordinal)) {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name == "refuse") {
                continue;  // rejected inputs have no emitted result
            }
            if (name == "stream") {
                yield return new Law("x86/vectors-stream", () => Streams(file));
                continue;
            }
            yield return new Law($"x86/vectors-{name}", () => {
                var cases = 0;
                foreach (var raw in File.ReadAllLines(file)) {
                    var line = raw.Split('#')[0].Trim();
                    var eq = line.LastIndexOf(" = ", StringComparison.Ordinal);
                    if (eq < 0) {
                        continue;
                    }
                    var a = line[..eq].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var want = I(line[(eq + 3)..].Trim());
                    if (a[0] == "literal") {
                        var c = FrontLaws.Compile($"module Lit\nfn value() -> {a[1]} {{ return {a[2]} }}");
                        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
                        using var code = Native.Load(c.Modules["Lit"].Pir!, ["value"]);
                        Assert.Equal(want, Value(a[1], code.Call("value")), line);
                        cases++;
                        continue;
                    }
                    if (a[1] is "i128" or "u128" || a[0] == "clmul") {
                        Assert.Equal(want, WideLaws.Run(a[0].Replace('.', '_'), a[0] == "clmul" ? "u128" : a[1], I(a[2]), I(a[3])), $"{name}.txt '{line[..eq]}' as emitted code");
                        cases++;
                        continue;
                    }
                    var (function, type, operands) = a[0] switch {
                        "to-fixed32" => ("narrow", "fixed32", a[1..]),
                        "to-fixed" => ("widen", "fixed", a[1..]),
                        "round" or "floor" => ($"{a[0]}_{a[1]}", "i64", a[2..]),
                        "snorm16" => ("snorm_fixed", "fixed", a[1..]),
                        "crc32" => ("crc32", "u32", a[2..]),
                        "from-int" => (I(a[2]) < long.MinValue || I(a[2]) > long.MaxValue ? $"from_u64_{a[1]}" : $"from_i64_{a[1]}", a[1], a[2..]),
                        _ => ($"{a[0].Replace('.', '_')}_{a[1]}", a[1], a[2..]),
                    };
                    Assert.Equal(want, Value(type, Run(function, [.. operands.Select(I)])), $"{name}.txt '{line[..eq]}' as emitted code");
                    cases++;
                }
                Assert.True(cases > 5, $"{name}.txt gave {cases} cases");
            });
        }
    }

    /// <summary>O'Neill's PCG32-XSH-RR from spec/arithmetic.md §4, expressed using the stub's integer operations.
    /// Formats supplies the field digest. The seed arithmetic, state transition and rotation all run as emitted code.</summary>
    static void Streams(string file) {
        var c = FrontLaws.Compile("""
            module Random
            fn inc(seq: u64) -> u64 { return (seq << 1) | 1 }
            fn step(s: u64, delta: u64) -> u64 {
              return wrap(s * 6364136223846793005 + delta)
            }
            fn seed(initial: u64, delta: u64) -> u64 {
              return step(wrap(initial + delta), delta)
            }
            fn draw(s: u64) -> u32 {
              let x = wrap(u32(((s >> 18) ^ s) >> 27))
              let r = u32(s >> 59)
              return (x >> r) | (x << ((32 - r) & 31))
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var code = Native.Load(c.Modules["Random"].Pir!, ["inc", "step", "seed", "draw"]);
        var cases = 0;
        foreach (var raw in File.ReadLines(file)) {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) {
                continue;
            }
            var parts = line.Split(" = ");
            var a = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long initial, sequence;
            if (a[0] == "field") {
                var data = new ByteWriter().D(Digest.Parse(a[1], "LAW", "world")).Str(a[2]).Str(a[3]);
                var bytes = Hash.Tagged("puck.stream.v1", data.ToArray()).Bytes;
                initial = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes);
                sequence = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(bytes[8..]);
            } else {
                initial = (long)(ulong)I(a[1]);
                sequence = (long)(ulong)I(a[2]);
            }
            var delta = code.Call("inc", sequence);
            var s = code.Call("seed", initial, delta);
            var oracle = Pcg32.Seed((ulong)initial, (ulong)sequence);
            Assert.Equal((oracle.State, oracle.Inc), ((ulong)s, (ulong)delta), "seed");
            if (a[0] is "field" or "seed") {
                Assert.Equal(parts[1], $"{s:x16} {delta:x16}", line);
            } else {
                Assert.Equal("draws", a[0], line);
                foreach (var draw in parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)) {
                    var value = code.Call("draw", s);
                    s = code.Call("step", s, delta);
                    Assert.Equal((oracle.Next(), oracle.State), ((uint)value, (ulong)s), line);
                    Assert.Equal(draw, value.ToString("x8", CultureInfo.InvariantCulture), line);
                }
            }
            cases++;
        }
        Assert.True(cases >= 2, "both the reference sequence and the field seed ran");
    }

    static long Pick(Random rng, long max) => rng.Next(6) switch {
        0 => rng.NextInt64(-max, max),
        1 => rng.NextInt64(-65536 * 4, 65536 * 4),
        2 => (rng.NextInt64(-1000, 1000) * 32768) + rng.Next(-1, 2),
        3 => (max - rng.Next(0, 3)) * (rng.Next(2) == 0 ? 1 : -1),
        4 => Math.Clamp(rng.NextInt64(-max, max) >> rng.Next(0, 63), -max, max),
        _ => rng.Next(-3, 4),
    };

    [Law("x86/fixed-random")]
    public static void FixedRandom() {
        var rng = new Random(1);
        for (var i = 0; i < 120_000; i++) {
            var t = (i & 1) == 0 ? FixedType.Fixed : FixedType.Fixed32;
            var (a, b) = (Pick(rng, Fixed.Max(t)), Pick(rng, Fixed.Max(t)));
            var n = Fixed.Name(t);
            void Same(string op, long want, params BigInteger[] args) => Assert.Equal(want, Value(op is "round" or "floor" ? "i64" : n, Run($"{op}_{n}", args)), $"{op} {n} {string.Join(' ', args)}");
            Same("add", Fixed.Add(t, a, b), a, b);
            Same("sub", Fixed.Sub(t, a, b), a, b);
            Same("mul", Fixed.Mul(t, a, b), a, b);
            Same("min", Fixed.Min(t, a, b), a, b);
            Same("max", Fixed.MaxOf(t, a, b), a, b);
            Same("neg", Fixed.Neg(t, a), a);
            Same("abs", Fixed.Abs(t, a), a);
            Same("round", Fixed.RoundToInt(t, a), a);
            Same("floor", Fixed.FloorToInt(t, a), a);
            Same("clamp", Fixed.Clamp(t, Pick(new Random(i), Fixed.Max(t)), Math.Min(a, b), Math.Max(a, b)), Pick(new Random(i), Fixed.Max(t)), Math.Min(a, b), Math.Max(a, b));
            if (b != 0) {
                Same("div", Fixed.Div(t, a, b), a, b);
            }
            if (t == FixedType.Fixed) {
                Assert.Equal(Fixed.ToFixed32(a), Value("fixed32", Run("narrow", a)), $"narrow {a}");
            }
        }
    }

    /// <summary>Every pair of ±2^i, ±2^i ± 1: where a result lands exactly on a tie, on MIN or just past an end.</summary>
    [Law("x86/fixed-powers")]
    public static void FixedPowers() {
        foreach (var t in new[] { FixedType.Fixed, FixedType.Fixed32 }) {
            var n = Fixed.Name(t);
            var values = Enumerable.Range(0, t == FixedType.Fixed ? 63 : 31).SelectMany(i => new[] { 1L << i, (1L << i) - 1, (1L << i) + 1 })
                .SelectMany(v => new[] { v, -v }).Append(Fixed.Max(t)).Append(-Fixed.Max(t)).Where(v => Math.Abs(v) <= Fixed.Max(t)).Distinct().ToList();
            foreach (var a in values) {
                foreach (var b in values) {
                    Assert.Equal(Fixed.Add(t, a, b), Value(n, Run($"add_{n}", a, b)), $"add {n} {a} {b}");
                    Assert.Equal(Fixed.Sub(t, a, b), Value(n, Run($"sub_{n}", a, b)), $"sub {n} {a} {b}");
                    Assert.Equal(Fixed.Mul(t, a, b), Value(n, Run($"mul_{n}", a, b)), $"mul {n} {a} {b}");
                    if (b != 0) {
                        Assert.Equal(Fixed.Div(t, a, b), Value(n, Run($"div_{n}", a, b)), $"div {n} {a} {b}");
                    }
                }
            }
        }
    }

    [Law("x86/snorm16-all")]
    public static void Snorm16() {
        for (int v = short.MinValue; v <= short.MaxValue; v++) {
            Assert.Equal(Fixed.FromSnorm16(v), Value("fixed", Run("snorm_fixed", v)), $"snorm16 {v} to fixed");
            Assert.Equal(Fixed.FromSnorm16(v), Value("fixed32", Run("snorm_fixed32", v)), $"snorm16 {v} to fixed32");
        }
    }

    static BigInteger Pick(Random rng, IntType t) {
        var (lo, hi) = (Int.MinOf(t), Int.MaxOf(t));
        return rng.Next(4) switch {
            0 => Int.Wrap(t, rng.NextInt64()), 1 => lo + rng.Next(0, 3), 2 => hi - rng.Next(0, 3),
            _ => BigInteger.Clamp(rng.Next(-5, 6), lo, hi),
        };
    }

    /// <summary>The types a register holds; x86/wide-integers has the others.</summary>
    static readonly IntType[] Words = [.. Enum.GetValues<IntType>().Where(t => Int.Width(t) <= 64)];

    [Law("x86/integers-random")]
    public static void IntegersRandom() {
        var rng = new Random(2);
        foreach (var t in Words) {
            var n = Int.Name(t);
            for (var i = 0; i < 4_000; i++) {
                var (a, b) = (Pick(rng, t), Pick(rng, t));
                void Same(string op, BigInteger want, string type, params BigInteger[] args) => Assert.Equal(want, Value(type, Run($"{op}_{n}", args)), $"{op} {n} {string.Join(' ', args)}");
                foreach (var op in new[] { "add", "sub", "mul" }) {
                    var exact = op switch { "add" => a + b, "sub" => a - b, _ => a * b };
                    Same($"{op}_wrap", Int.Wrap(t, exact), n, a, b);
                    Same($"{op}_sat", Int.Sat(t, exact), n, a, b);
                    if (exact >= Int.MinOf(t) && exact <= Int.MaxOf(t)) {
                        Same(op, exact, n, a, b);
                    }
                }
                Same("and", Int.Wrap(t, a & b), n, a, b);
                Same("or", Int.Wrap(t, a | b), n, a, b);
                Same("xor", Int.Wrap(t, a ^ b), n, a, b);
                Same("min", BigInteger.Min(a, b), n, a, b);
                Same("max", BigInteger.Max(a, b), n, a, b);
                Same("not", Int.Wrap(t, ~a), n, a);
                if (b != 0 && !(Int.Signed(t) && a == Int.MinOf(t))) {
                    Same("div", Int.Div(t, a, b), n, a, b);
                    Same("rem", Int.Rem(t, a, b), n, a, b);
                }
                var count = rng.Next(Int.Width(t));
                Same("shl", Int.Shl(t, a, count), n, a, count);
                Same("shr", Int.Shr(t, a, count), n, a, count);
                Same("eq", a == b ? 1 : 0, "bool", a, b);
                Same("ne", a != b ? 1 : 0, "bool", a, b);
                Same("lt", a < b ? 1 : 0, "bool", a, b);
                Same("le", a <= b ? 1 : 0, "bool", a, b);
                Same("gt", a > b ? 1 : 0, "bool", a, b);
                Same("ge", a >= b ? 1 : 0, "bool", a, b);
                foreach (var u in Words.Where(u => u != t)) {
                    Assert.Equal(Int.Wrap(u, a), Value(Int.Name(u), Run($"wrap_{n}_{Int.Name(u)}", a)), $"wrap {n} {a} to {Int.Name(u)}");
                    if (Int.Width(t) > Int.Width(u) || Int.Signed(t) != Int.Signed(u)) {
                        Assert.Equal(Int.Sat(u, a), Value(Int.Name(u), Run($"narrow_{n}_{Int.Name(u)}", a)), $"narrow {n} {a} to {Int.Name(u)}");
                    }
                }
                Assert.Equal(Fixed.FromInt(FixedType.Fixed, a), Value("fixed", Run($"from_{n}_fixed", a)), $"{n} {a} to fixed");
                Assert.Equal(Fixed.FromInt(FixedType.Fixed32, a), Value("fixed32", Run($"from_{n}_fixed32", a)), $"{n} {a} to fixed32");
            }
        }
    }
}
