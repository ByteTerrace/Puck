using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// 128-bit integers and the operations that make them (spec/arithmetic.md §3, spec/pir.md §3.5), as emitted code against
/// .NET's own <see cref="Int128"/>, <see cref="UInt128"/> and <see cref="Math.BigMul(ulong, ulong)"/>, and the reference
/// interpreter against both. Each case is a function over memory: operands at 0, 16 and 32, the result at 48.
/// </summary>
public static unsafe class WideLaws {
    const string Most = "340282366920938463463374607431768211455", Least = "-170141183460469231731687303715884105728", Top = "170141183460469231731687303715884105727";
    static readonly string[] Words = ["i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64"];

    /// <summary>One case: its PIR between the operands' loads and the result's store, and what .NET says of the same bits.</summary>
    sealed record Case(string Name, string[] Operands, string Result, string Body, Func<UInt128, UInt128, UInt128, UInt128?> Expected) {
        public string Function => $"fn @{Name}(%p: ptr) -> () effect sim {{\n"
            + string.Concat(Operands.Select((t, i) => $"  %{"abc"[i]} = load {t}, %p + {16 * i}\n")) + Body + "  store %r, %p + 48\n  return\n}\n";
    }

    static Case Signed(string name, string body, Func<Int128, Int128, Int128?> f, string result = "i128") =>
        new($"{name}_i128", ["i128", "i128"], result, body, (a, b, _) => f((Int128)a, (Int128)b) is { } r ? (UInt128)r : null);
    static Case Unsigned(string name, string body, Func<UInt128, UInt128, UInt128?> f, string result = "u128") =>
        new($"{name}_u128", ["u128", "u128"], result, body, (a, b, _) => f(a, b));

    static Int128? Held(BigInteger v, bool sat) => sat || v >= Int128.MinValue && v <= Int128.MaxValue ? (Int128)BigInteger.Clamp(v, Int128.MinValue, Int128.MaxValue) : null;
    static UInt128? HeldUnsigned(BigInteger v, bool sat) => sat || v >= 0 && v <= UInt128.MaxValue ? (UInt128)BigInteger.Clamp(v, 0, UInt128.MaxValue) : null;
    static UInt128 Bool(bool b) => b ? 1u : 0u;

    static IEnumerable<Case> Arithmetic() {
        (string Op, Func<BigInteger, BigInteger, BigInteger> Exact, Func<Int128, Int128, Int128> Wrapped, Func<UInt128, UInt128, UInt128> Plain)[] three = [
            ("add", (a, b) => a + b, (a, b) => unchecked(a + b), (a, b) => unchecked(a + b)),
            ("sub", (a, b) => a - b, (a, b) => unchecked(a - b), (a, b) => unchecked(a - b)),
            ("mul", (a, b) => a * b, (a, b) => unchecked(a * b), (a, b) => unchecked(a * b)),
        ];
        foreach (var (op, exact, signed, unsigned) in three) {
            yield return Signed(op, $"  %r = {op} %a, %b\n", (a, b) => Held(exact(a, b), false));
            yield return Signed($"{op}_wrap", $"  %r = {op}.wrap %a, %b\n", (a, b) => signed(a, b));
            yield return Signed($"{op}_sat", $"  %r = {op}.sat %a, %b\n", (a, b) => Held(exact(a, b), true));
            yield return Unsigned(op, $"  %r = {op} %a, %b\n", (a, b) => HeldUnsigned(exact(a, b), false));
            yield return Unsigned($"{op}_wrap", $"  %r = {op}.wrap %a, %b\n", (a, b) => unsigned(a, b));
            yield return Unsigned($"{op}_sat", $"  %r = {op}.sat %a, %b\n", (a, b) => HeldUnsigned(exact(a, b), true));
        }
        foreach (var op in new[] { "div", "rem" }) {
            // Either the dividend is not the least value or the divisor is not -1 (PIR13): one case rests on each.
            yield return Signed(op, $"  %n = prove %a, -{Top}, {Top}\n  %d = prove %b, {Least}, {Top}, nonzero\n  %r = {op} %n, %d\n",
                (a, b) => b == 0 || a == Int128.MinValue ? null : op == "div" ? a / b : a % b);
            yield return Signed($"{op}_any", $"  %one = const i128 1\n  %m = max %b, %one\n  %d = prove %m, 1, {Top}\n  %r = {op} %a, %d\n",
                (a, b) => op == "div" ? a / Int128.Max(b, 1) : a % Int128.Max(b, 1));
            yield return Unsigned(op, $"  %d = prove %b, 1, {Most}\n  %r = {op} %a, %d\n", (a, b) => b == 0 ? null : op == "div" ? a / b : a % b);
        }
        foreach (var (op, f) in new (string, Func<UInt128, UInt128, UInt128>)[] { ("and", (a, b) => a & b), ("or", (a, b) => a | b), ("xor", (a, b) => a ^ b) }) {
            yield return Unsigned(op, $"  %r = {op} %a, %b\n", (a, b) => f(a, b));
        }
        yield return Signed("min", "  %r = min %a, %b\n", (a, b) => Int128.Min(a, b));
        yield return Signed("max", "  %r = max %a, %b\n", (a, b) => Int128.Max(a, b));
        yield return Unsigned("min", "  %r = min %a, %b\n", (a, b) => UInt128.Min(a, b));
        yield return Unsigned("max", "  %r = max %a, %b\n", (a, b) => UInt128.Max(a, b));
        yield return Signed("neg", "  %r = neg %a\n", (a, _) => a == Int128.MinValue ? null : -a);
        yield return Signed("abs", "  %r = abs %a\n", (a, _) => a == Int128.MinValue ? null : Int128.Abs(a));
        yield return Unsigned("not", "  %r = not %a\n", (a, _) => ~a);
        yield return new("clamp_i128", ["i128", "i128", "i128"], "i128", "  %lo = min %b, %c\n  %hi = max %b, %c\n  %r = clamp %a, %lo, %hi\n",
            (a, b, c) => (UInt128)Int128.Clamp((Int128)a, Int128.Min((Int128)b, (Int128)c), Int128.Max((Int128)b, (Int128)c)));
        yield return new("clamp_u128", ["u128", "u128", "u128"], "u128", "  %lo = min %b, %c\n  %hi = max %b, %c\n  %r = clamp %a, %lo, %hi\n",
            (a, b, c) => UInt128.Clamp(a, UInt128.Min(b, c), UInt128.Max(b, c)));
    }

    /// <summary>Each compare as a value and as the branch it is held back for.</summary>
    static IEnumerable<Case> Compares() {
        var orders = new (string, Func<int, bool>)[] { ("eq", c => c == 0), ("ne", c => c != 0), ("lt", c => c < 0), ("le", c => c <= 0), ("gt", c => c > 0), ("ge", c => c >= 0) };
        foreach (var (op, holds) in orders) {
            var branch = $"  %t = {op} %a, %b\n  %r = if %t -> (u128) {{\n    %one = const u128 1\n    yield %one\n  }} else {{\n    %none = const u128 0\n    yield %none\n  }}\n";
            yield return Signed(op, $"  %r = {op} %a, %b\n", (a, b) => holds(a.CompareTo(b)) ? 1 : 0, "bool");
            yield return Unsigned(op, $"  %r = {op} %a, %b\n", (a, b) => Bool(holds(a.CompareTo(b))), "bool");
            yield return Signed($"if_{op}", branch, (a, b) => holds(a.CompareTo(b)) ? 1 : 0, "u128");
            yield return Unsigned($"if_{op}", branch, (a, b) => Bool(holds(a.CompareTo(b))));
        }
    }

    /// <summary>By a count in a register, and by every constant: each of the emitter's and selector's forms.</summary>
    static IEnumerable<Case> Shifts() {
        const string count = "  %k = const u128 127\n  %m = and %b, %k\n  %n = prove %m, 0, 127\n";
        yield return Unsigned("shl", count + "  %r = shl %a, %n\n", (a, b) => a << (int)(b & 127));
        yield return Unsigned("shr", count + "  %r = shr %a, %n\n", (a, b) => a >> (int)(b & 127));
        yield return new("shl_i128", ["i128", "u128"], "i128", count + "  %i = wrap i128, %n\n  %j = prove %i, 0, 127\n  %r = shl %a, %j\n", (a, b, _) => a << (int)(b & 127));
        yield return new("shr_i128", ["i128", "u128"], "i128", count + "  %i = wrap i128, %n\n  %j = prove %i, 0, 127\n  %r = shr %a, %j\n", (a, b, _) => (UInt128)((Int128)a >> (int)(b & 127)));
        for (var k = 0; k < 128; k++) {
            var n = k;
            yield return Unsigned($"shl_{n}", $"  %n = const u128 {n}\n  %r = shl %a, %n\n", (a, _) => a << n);
            yield return Unsigned($"shr_{n}", $"  %n = const u128 {n}\n  %r = shr %a, %n\n", (a, _) => a >> n);
            yield return Signed($"shr_{n}", $"  %n = const i128 {n}\n  %r = shr %a, %n\n", (a, _) => a >> n);
        }
    }

    /// <summary>To and from every width, and fixed point.</summary>
    static IEnumerable<Case> Conversions() {
        static BigInteger Value(string type, UInt128 bits) => Literals.Value(PType.Of(Enum.Parse<Kind>(type, true)), bits);
        static UInt128 Bits(string type, BigInteger v) => Literals.Bits(PType.Of(Enum.Parse<Kind>(type, true)), v);
        static IntType Int(string type) => Enum.Parse<IntType>(type, true);
        foreach (var wide in new[] { "i128", "u128" }) {
            foreach (var t in Words.Append(wide == "i128" ? "u128" : "i128")) {
                yield return new($"wrap_{t}_{wide}", [t], wide, $"  %r = wrap {wide}, %a\n", (a, _, _) => Bits(wide, Value(t, a)));
                yield return new($"wrap_{wide}_{t}", [wide], t, $"  %r = wrap {t}, %a\n", (a, _, _) => Bits(t, Value(wide, a)));
                yield return new($"narrow_{wide}_{t}", [wide], t, $"  %r = narrow {t}, %a\n", (a, _, _) => Bits(t, Formats.Int.Sat(Int(t), Value(wide, a))));
                if (Formats.Int.Signed(Int(t)) != Formats.Int.Signed(Int(wide))) {
                    yield return new($"narrow_{t}_{wide}", [t], wide, $"  %r = narrow {wide}, %a\n", (a, _, _) => Bits(wide, Formats.Int.Sat(Int(wide), Value(t, a))));
                }
                if (Formats.Int.Width(Int(t)) < 128 && (wide == "i128" || t[0] == 'u')) {
                    yield return new($"convert_{t}_{wide}", [t], wide, $"  %r = convert {wide}, %a\n", (a, _, _) => Bits(wide, Value(t, a)));
                }
            }
            foreach (var (f, ft) in new[] { ("fixed", FixedType.Fixed), ("fixed32", FixedType.Fixed32) }) {
                yield return new($"convert_{wide}_{f}", [wide], f, $"  %r = convert {f}, %a\n", (a, _, _) => Bits(f, Fixed.FromInt(ft, Value(wide, a))));
                foreach (var op in new[] { "round", "floor" }) {
                    yield return new($"{op}_{f}_{wide}", [f], wide, $"  %r = {op} {wide}, %a\n", (a, _, _) => {
                        var raw = (long)Value(f, a);
                        var whole = raw < -Fixed.Max(ft) ? (long?)null : op == "round" ? Fixed.RoundToInt(ft, raw) : Fixed.FloorToInt(ft, raw);
                        return whole is null || (whole < 0 && wide == "u128") ? null : Bits(wide, whole.Value);
                    });
                }
            }
        }
    }

    /// <summary>What makes and consumes a wide value from words; and the values in vectors, tables and memory.</summary>
    static IEnumerable<Case> Widening() {
        yield return new("mul_wide_u64", ["u64", "u64"], "u128", "  %r = mul.wide %a, %b\n", (a, b, _) => Math.BigMul((ulong)a, (ulong)b));
        yield return new("mul_wide_i64", ["i64", "i64"], "i128", "  %r = mul.wide %a, %b\n", (a, b, _) => (UInt128)Math.BigMul((long)(ulong)a, (long)(ulong)b));
        // The plain loop of its definition (spec/arithmetic.md §3): b's ones say how far up a goes in, and nothing carries.
        static UInt128 Carryless(ulong a, ulong b) => Enumerable.Range(0, 64).Where(i => (b >> i & 1) != 0).Aggregate(UInt128.Zero, (r, i) => r ^ (UInt128)a << i);
        yield return new("clmul_u128", ["u64", "u64"], "u128", "  %r = clmul %a, %b\n", (a, b, _) => Carryless((ulong)a, (ulong)b));
        yield return new("clmul_square", ["u64"], "u128", "  %r = clmul %a, %a\n", (a, _, _) => Carryless((ulong)a, (ulong)a));
        yield return new("clmul_constant", ["u64"], "u128", "  %k = const u64 13564551349226283307\n  %r = clmul %k, %a\n", (a, _, _) => Carryless((ulong)a, 13564551349226283307));
        // Each word alone, and both operands read after it.
        yield return new("clmul_folded", ["u64", "u64"], "u64", "  %p0 = clmul %a, %b\n  %w = const u128 64\n  %s = shr %p0, %w\n  %h = wrap u64, %s\n  %l = wrap u64, %p0\n  %x = xor %h, %l\n  %y = xor %x, %a\n  %r = xor %y, %b\n",
            (a, b, _) => Carryless((ulong)a, (ulong)b) is var r ? (ulong)(r >> 64) ^ (ulong)r ^ (ulong)a ^ (ulong)b : 0);
        yield return new("mul_extended", ["u64", "u64"], "u128", "  %x = convert u128, %a\n  %y = convert u128, %b\n  %r = mul %x, %y\n", (a, b, _) => Math.BigMul((ulong)a, (ulong)b));
        yield return new("div_words", ["u64", "u64"], "u128", "  %x = convert u128, %a\n  %y = convert u128, %b\n  %d = prove %y, 1, 18446744073709551615\n  %q = div %x, %d\n  %m = rem %x, %d\n  %w = const u128 64\n  %h = shl %m, %w\n  %r = or %q, %h\n",
            (a, b, _) => (ulong)b == 0 ? null : (ulong)a / (ulong)b | (UInt128)((ulong)a % (ulong)b) << 64);
        foreach (var (text, borrow) in new[] { ("add.carry", false), ("sub.borrow", true) }) {
            static UInt128 Step(ulong x, ulong y, bool into, bool borrow) {
                var exact = borrow ? (Int128)x - y - (into ? 1 : 0) : (Int128)x + y + (into ? 1 : 0);
                return (ulong)(UInt128)exact | (UInt128)(exact < 0 || exact > ulong.MaxValue ? 1u : 0u) << 64;
            }
            const string joined = "  %sw = convert u128, %s\n  %z = const u128 0\n  %one = const u128 18446744073709551616\n  %ow = select %o, %one, %z\n  %r = or %sw, %ow\n";
            var name = text.Replace('.', '_');
            yield return new($"{name}_in", ["u64", "u64", "u64"], "u128", $"  %n = const u64 0\n  %i = ne %c, %n\n  %s, %o = {text} %a, %b, %i\n{joined}", (a, b, c) => Step((ulong)a, (ulong)b, (ulong)c != 0, borrow));
            foreach (var into in new[] { false, true }) {
                yield return new($"{name}_{into.ToString().ToLowerInvariant()}", ["u64", "u64"], "u128", $"  %i = const bool {into.ToString().ToLowerInvariant()}\n  %s, %o = {text} %a, %b, %i\n{joined}", (a, b, _) => Step((ulong)a, (ulong)b, into, borrow));
            }
            // Two steps, with the carry between them used twice, and memory read between: the flag passes and the value is made.
            yield return new($"{name}_chain", ["u128", "u128"], "u128", $"  %none = const bool false\n  %a0 = load u64, %p + 0\n  %b0 = load u64, %p + 16\n  %s, %o = {text} %a0, %b0, %none\n  %a1 = load u64, %p + 8\n  %b1 = load u64, %p + 24\n  %t, %u = {text} %a1, %b1, %o\n"
                + "  %x = convert u128, %s\n  %y = convert u128, %t\n  %w = const u128 64\n  %h = shl %y, %w\n  %v = or %x, %h\n  %g = xor %o, %u\n  %m = const u128 1\n  %n = xor %v, %m\n  %r = select %g, %n, %v\n",
                (a, b, _) => {
                    var r = borrow ? unchecked(a - b) : unchecked(a + b);
                    var low = borrow ? (ulong)a < (ulong)b : (ulong)r < (ulong)a;
                    var out_ = borrow ? a < b : r < a;
                    return low != out_ ? r ^ 1 : r;
                });
        }
        // What stands between two steps may write the flags itself: here it carries when the step does not, and the other way round.
        yield return new("add_carry_across", ["u64", "u64", "u64"], "u128", "  %none = const bool false\n  %s, %o = add.carry %a, %b, %none\n  %k = mul.wrap %s, %c\n  %j = add.wrap %k, %a\n  %t, %u = add.carry %j, %c, %o\n  %x = convert u128, %t\n  %y = convert u128, %s\n  %w = const u128 64\n  %h = shl %y, %w\n  %r = or %x, %h\n",
            (a, b, c) => {
                var s = unchecked((ulong)a + (ulong)b);
                var j = unchecked((s * (ulong)c) + (ulong)a);
                return (UInt128)s << 64 | unchecked(j + (ulong)c + (s < (ulong)a ? 1UL : 0));
            });
        yield return new("add_carry_across_clmul", ["u64", "u64", "u64"], "u128", "  %none = const bool false\n  %s, %o = add.carry %a, %b, %none\n  %k = clmul %s, %c\n  %t, %u = add.carry %a, %c, %o\n  %x = convert u128, %t\n  %r = xor %x, %k\n",
            (a, b, c) => unchecked((ulong)a + (ulong)b) is var s ? Carryless(s, (ulong)c) ^ unchecked((ulong)a + (ulong)c + (s < (ulong)a ? 1UL : 0)) : 0);
        yield return new("add_carry_across_signed", ["u64", "u64", "i64"], "i128", "  %none = const bool false\n  %s, %o = add.carry %a, %b, %none\n  %k = mul.wide %c, %c\n  %t, %u = add.carry %a, %b, %o\n  %x = convert i128, %t\n  %y = convert i128, %s\n  %z = xor %x, %y\n  %r = add.wrap %z, %k\n",
            (a, b, c) => {
                var s = unchecked((ulong)a + (ulong)b);
                return unchecked((s ^ (s + (s < (ulong)a ? 1UL : 0))) + (UInt128)Math.BigMul((long)(ulong)c, (long)(ulong)c));
            });
        yield return new("sub_borrow_reversed", ["u64", "u64"], "u64", "  %none = const bool false\n  %r, %o = sub.borrow %b, %a, %none\n", (a, b, _) => unchecked((ulong)b - (ulong)a));
        // A word that only one half has: the result's low word may take the register the operand's high word leaves.
        foreach (var (op, f) in new (string, Func<UInt128, UInt128, UInt128>)[] { ("add", (x, y) => unchecked(x + y)), ("sub", (x, y) => unchecked(x - y)) }) {
            yield return new($"{op}_from_high", ["u64", "u128"], "u128", $"  %x = convert u128, %a\n  %w = const u128 64\n  %h = shl %x, %w\n  %r = {op}.wrap %h, %b\n", (a, b, _) => f((UInt128)(ulong)a << 64, b));
            yield return new($"{op}_to_high", ["u64", "u128"], "u128", $"  %x = convert u128, %a\n  %w = const u128 64\n  %h = shl %x, %w\n  %r = {op}.wrap %b, %h\n", (a, b, _) => f(b, (UInt128)(ulong)a << 64));
            yield return new($"{op}_highs", ["u64", "u64"], "u128", $"  %x = convert u128, %a\n  %y = convert u128, %b\n  %w = const u128 64\n  %h = shl %x, %w\n  %k = shl %y, %w\n  %l = or %h, %y\n  %r = {op}.wrap %l, %k\n", (a, b, _) => f((UInt128)(ulong)a << 64 | (ulong)b, (UInt128)(ulong)b << 64));
        }
        yield return new("vector", ["vec2<u64>", "vec2<u64>"], "i128", "  %x = load vec2<i128>, %p + 0\n  %y = insert %x, 0, %e\n  %z = add.wrap %y, %x\n  %m = mul.wrap %z, %e\n  %k = abs %m\n  %0 = extract %k, 0\n  %1 = extract %k, 1\n  %r = xor %0, %1\n".Replace("%0", "%q0").Replace("%1", "%q1").Insert(0, "  %e = load i128, %p + 16\n"),
            (a, b, _) => {
                var (x, e) = ((Int128)a, (Int128)b);
                var (p, q) = (unchecked((e + x) * e), unchecked((e + e) * e));
                return p == Int128.MinValue || q == Int128.MinValue ? null : (UInt128)(Int128.Abs(p) ^ Int128.Abs(q));
            });
        yield return new("table", ["u64", "u64"], "u128", "  %k = const u64 3\n  %m = and %a, %k\n  %i = prove %m, 0, 3\n  %x = lookup u128, @wides, %i\n  %j = const u32 2\n  %y = lookup u128, @wides, %j\n  %r = xor %x, %y\n",
            (a, _, _) => Table[(int)(a & 3)] ^ Table[2]);
    }

    static readonly UInt128[] Table = [0, UInt128.MaxValue, ((UInt128)0x0123456789ABCDEF << 64) | 0xFEDCBA9876543210, (UInt128)1 << 64];

    static readonly Shared<(Case[] Cases, Module Module, Native Native)> All = new("the 128-bit operations", () => {
        Case[] cases = [.. Arithmetic(), .. Compares(), .. Shifts(), .. Conversions().DistinctBy(c => c.Name), .. Widening()];
        var text = $"module m\n\ntable @wides u128 [{string.Join(", ", Table)}]\n\n" + string.Join("\n", cases.Select(c => c.Function));
        var module = Parser.Parse(text);
        Verifier.Verify(module);
        Assert.Equal(text, Printer.Print(module), "the text form gives itself back");
        return (cases, module, Native.Load(module, [.. cases.Select(c => c.Name)]));
    });

    /// <summary>One operation on 128-bit operands as emitted code, for the vectors of spec/vectors/fixed.</summary>
    internal static BigInteger Run(string name, string type, BigInteger a, BigInteger b) {
        var t = PType.Of(Enum.Parse<Kind>(type, true));
        var memory = stackalloc UInt128[4];
        (memory[0], memory[1]) = (Literals.Bits(t, a), Literals.Bits(t, b));
        Native.Call(All.Value.Native.Entry($"{name}_{type}"), [(long)memory]);
        return Literals.Value(t, memory[3]);
    }

    /// <summary>Ends of words and of the type, powers of two and their neighbours, and values of every length.</summary>
    static UInt128 Pick(Random rng) {
        UInt128 Any() => new((ulong)rng.NextInt64() << 1 | (uint)rng.Next(2), (ulong)rng.NextInt64() << 1 | (uint)rng.Next(2));
        var x = rng.Next(6) switch {
            0 => (UInt128)(uint)rng.Next(4),
            1 => (UInt128)1 << rng.Next(128),
            2 => ((UInt128)1 << rng.Next(128)) - 1,
            3 => new UInt128((ulong)rng.Next(3) - 1, (ulong)rng.Next(3) - 1),
            _ => Any() >> rng.Next(128),
        };
        return rng.Next(3) == 0 ? unchecked((UInt128)0 - x) : x;
    }

    [Law("x86/wide-integers")]
    public static void Operations() {
        var (cases, module, native) = All.Value;
        var interpreted = new Interpreter(module, new byte[64]);
        var memory = stackalloc UInt128[4];
        var rng = new Random(128);
        foreach (var c in cases) {
            var entry = native.Entry(c.Name);
            var size = PType.Of(Enum.Parse<Kind>(c.Result, true)).Width / 8;
            var ran = 0;
            for (var i = 0; i < 1200; i++) {
                var (x, y, z) = (Pick(rng), Pick(rng), Pick(rng));
                if (rng.Next(8) == 0) {
                    y = x;  // equal, or one apart
                } else if (rng.Next(8) == 0) {
                    y = unchecked(x + (uint)rng.Next(3) - 1);
                }
                if (c.Expected(x, y, z) is not { } want) {
                    continue;  // .NET refuses it, or the plain form's proof would be false
                }
                (memory[0], memory[1], memory[2], memory[3]) = (x, y, z, 0);
                string At() => $"{c.Name} of {x:x32}, {y:x32}, {z:x32}";
                if (ran++ < 60) {
                    new Span<byte>(memory, 64).CopyTo(interpreted.Memory);
                    interpreted.Call(c.Name, [0]);
                    Assert.Equal(want.ToString("x32"), BitConverter.ToUInt128(interpreted.Memory, 48).ToString("x32"), $"{At()}, interpreted");
                }
                Native.Call(entry, [(long)memory]);
                Assert.Equal(want.ToString("x32"), memory[3].ToString("x32"), $"{At()}, as emitted code storing {size} bytes");
            }
            Assert.True(ran > 50, $"{c.Name} ran {ran} times");
        }
    }

    /// <summary>
    /// A state field that grows keeps its value across a switch with no migrate written, from every width to every wider one,
    /// signed and unsigned (spec/plan.md §6, sext and zext), and alone or in a vector.
    /// </summary>
    [Law("products/migrate-widens")]
    public static void Widens() {
        int[] widths = [8, 16, 32, 64, 128];
        var fields = (from s in "iu" from a in widths from b in widths where a < b select (Name: $"{s}{a}_{b}", From: $"{s}{a}", To: $"{s}{b}", Value: s == 'i' ? -(BigInteger.One << (a - 2)) - 3 : (BigInteger.One << a) - 2)).ToList();
        string Source(Func<(string Name, string From, string To, BigInteger Value), string> field) => $"module Grows\nstate {{\n{string.Concat(fields.Select(f => $"  {field(f)}\n"))}}}\ntick {{ }}\n\nworld Only {{\n  rate 60\n  Grows()\n  budget {{ cpu 64 KiB, gpu 0 }}\n}}\n";
        var session = new Compiler.Session();
        Compiler.WorldProduct Composed(string text) {
            var c = session.Compile([new Compiler.Source("grows.puck", text)], true);
            Assert.True(c.Succeeded, $"{string.Join("\n", c.Diagnostics)}\n{text}");
            session.Accept(c.Worlds.Single());
            return c.Worlds.Single();
        }
        var before = Composed(Source(f => $"{f.Name}: {f.From} = {f.Value} {f.Name}_v: vec2<{f.From}> = ({f.Value}, 5)"));
        var after = Composed(Source(f => $"{f.Name}: {f.To} = 0 {f.Name}_v: vec2<{f.To}> = (0, 0)"));
        var arena = Arena.Migrate(after.Plan.MigrationFrom(before.Plan.ArenaDigest)!, Arena.Genesis(before.Plan, before.Layout, Slice.World), after.Plan, after.Layout, Slice.World, 2);
        var block = after.Plan.Blocks.Single(b => b.Key == "Grows");
        var layout = after.Layout(block.Layout);
        foreach (var f in fields) {
            var t = PType.Of(Enum.Parse<Kind>(f.To, true));
            BigInteger At(int offset) {
                var bytes = new byte[16];
                arena.AsSpan((int)block.Offset + offset, t.Width / 8).CopyTo(bytes);
                return Literals.Value(t, BitConverter.ToUInt128(bytes));
            }
            var pair = layout.Locate($"{f.Name}_v").Offset;
            Assert.Equal((f.Value, f.Value, (BigInteger)5), (At(layout.Locate(f.Name).Offset), At(pair), At(pair + (t.Width / 8))), $"{f.From} to {f.To}");
        }
    }

    /// <summary>The nearest float to a wide integer, rounded once: BigInteger gives the exact neighbours to choose between.</summary>
    [Law("x86/wide-floats")]
    public static void Floats() {
        var module = Parser.Parse("module m\n\nfn @u(%p: ptr) -> (f32) effect present {\n  %a = load u128, %p + 0\n  %r = convert f32, %a\n  return %r\n}\n\nfn @i(%p: ptr) -> (f32) effect present {\n  %a = load i128, %p + 0\n  %r = convert f32, %a\n  return %r\n}\n");
        Verifier.Verify(module);
        using var native = Native.Load(module, ["u", "i"]);
        var u = (delegate* unmanaged<UInt128*, float>)native.Entry("u");
        var s = (delegate* unmanaged<UInt128*, float>)native.Entry("i");
        static float Nearest(BigInteger v) {
            var m = BigInteger.Abs(v);
            var shift = (int)Math.Max(0, (long)m.GetBitLength() - 24);
            var (q, r) = (m >> shift, m & ((BigInteger.One << shift) - 1));
            var half = shift == 0 ? BigInteger.One : BigInteger.One << (shift - 1);
            q += r > half || (r == half && !q.IsEven) ? 1 : 0;
            return (v.Sign < 0 ? -1 : 1) * (float)(int)q * MathF.ScaleB(1, shift);
        }
        var rng = new Random(32);
        for (var i = 0; i < 40_000; i++) {
            var x = Pick(rng);
            if (rng.Next(2) == 0) {
                // A half-way point of 24 bits, or a bit to either side of one, at any height.
                var top = (UInt128)(uint)(rng.Next(1 << 23, 1 << 24) * 2 + 1);
                var up = rng.Next(1, 104);
                x = (top << up) + (rng.Next(3) switch { 0 => 0, 1 => 1, _ => UInt128.MaxValue });
            }
            Assert.Equal(Nearest(x), u(&x), $"{x} as f32");
            Assert.Equal(Nearest((Int128)x), s(&x), $"{(Int128)x} as f32");
        }
    }
}
