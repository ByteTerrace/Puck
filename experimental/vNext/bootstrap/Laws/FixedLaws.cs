using System.Globalization;
using System.Numerics;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>spec/arithmetic.md: the table vectors in spec/vectors/fixed and an exact-rational cross-check.</summary>
public static class FixedLaws {
    [LawSource]
    public static IEnumerable<Law> Tables() {
        var dir = Path.Combine(Paths.Vectors, "fixed");
        foreach (var file in Directory.GetFiles(dir, "*.txt").Order(StringComparer.Ordinal)) {
            var name = Path.GetFileNameWithoutExtension(file);
            yield return new Law($"fixed/{name}", () => RunTable(file));
        }
    }

    static void RunTable(string file) {
        var cases = 0;
        var lineNo = 0;
        foreach (var raw in File.ReadAllLines(file)) {
            lineNo++;
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) {
                continue;
            }
            var eq = line.LastIndexOf(" = ", StringComparison.Ordinal);
            Assert.True(eq > 0, $"{Path.GetFileName(file)}:{lineNo} has no ' = '");
            var lhs = line[..eq].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var rhs = line[(eq + 3)..].Trim();
            string actual;
            try {
                actual = Evaluate(lhs);
            } catch (Refusal r) {
                actual = $"refuse {r.Code}";
            }
            if (actual != rhs) {
                throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} '{line[..eq]}' gives {actual}, the vector says {rhs}");
            }
            cases++;
        }
        Assert.True(cases > 0, $"{file} holds no case");
    }

    static FixedType FT(string s) => s switch {
        "fixed" => FixedType.Fixed,
        "fixed32" => FixedType.Fixed32,
        _ => throw new LawFailure($"unknown fixed type {s}"),
    };

    static IntType IT(string s) => Enum.Parse<IntType>(s, ignoreCase: true);
    static long L(string s) => long.Parse(s, CultureInfo.InvariantCulture);
    static BigInteger I(string s) => BigInteger.Parse(s, CultureInfo.InvariantCulture);
    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);
    static string S(BigInteger v) => v.ToString(CultureInfo.InvariantCulture);

    static string Evaluate(string[] a) {
        var op = a[0];
        if (op is "from-int") { return S(Fixed.FromInt(FT(a[1]), I(a[2]))); }
        if (op is "to-fixed32") { return S(Fixed.ToFixed32(L(a[1]))); }
        if (op is "to-fixed") { return S(Fixed.ToFixed(L(a[1]))); }
        if (op is "round") { return S(Fixed.RoundToInt(FT(a[1]), L(a[2]))); }
        if (op is "floor") { return S(Fixed.FloorToInt(FT(a[1]), L(a[2]))); }
        if (op is "snorm16") { return S(Fixed.FromSnorm16(int.Parse(a[1], CultureInfo.InvariantCulture))); }
        if (op is "literal") { return S(Fixed.Literal(FT(a[1]), a[2])); }
        if (op is "draws") {
            var g = Pcg32.Seed(ulong.Parse(a[1], CultureInfo.InvariantCulture), ulong.Parse(a[2], CultureInfo.InvariantCulture));
            return string.Join(' ', Enumerable.Range(0, 6).Select(_ => g.Next().ToString("x8", CultureInfo.InvariantCulture)));
        }
        if (op is "field") {
            var g = Pcg32.SeedField(Digest.Parse(a[1], "LAW", "world"), a[2], a[3]);
            return $"{g.State:x16} {g.Inc:x16}";
        }
        if (a[1] is "fixed" or "fixed32") {
            var t = FT(a[1]);
            return op switch {
                "add" => S(Fixed.Add(t, L(a[2]), L(a[3]))),
                "sub" => S(Fixed.Sub(t, L(a[2]), L(a[3]))),
                "mul" => S(Fixed.Mul(t, L(a[2]), L(a[3]))),
                "div" => S(Fixed.Div(t, L(a[2]), L(a[3]))),
                "neg" => S(Fixed.Neg(t, L(a[2]))),
                "abs" => S(Fixed.Abs(t, L(a[2]))),
                "min" => S(Fixed.Min(t, L(a[2]), L(a[3]))),
                "max" => S(Fixed.MaxOf(t, L(a[2]), L(a[3]))),
                "clamp" => S(Fixed.Clamp(t, L(a[2]), L(a[3]), L(a[4]))),
                _ => throw new LawFailure($"unknown fixed operation {op}"),
            };
        }
        var it = IT(a[1]);
        return op switch {
            "div" => S(Int.Div(it, I(a[2]), I(a[3]))),
            "rem" => S(Int.Rem(it, I(a[2]), I(a[3]))),
            "rotl" or "rotr" => S(Int.Rotate(it, I(a[2]), I(a[3]), op == "rotr")),
            "bswap" => S(Int.SwapBytes(it, I(a[2]))),
            "popcount" => S(Int.Ones(it, I(a[2]))),
            "lzcnt" => S(Int.LeadingZeros(it, I(a[2]))),
            "tzcnt" => S(Int.TrailingZeros(it, I(a[2]))),
            "clmul" => S(Int.Carryless(I(a[2]), I(a[3]))),
            "crc32" => S(Int.Crc32(I(a[2]), I(a[3]))),
            "shl" => S(Int.Shl(it, I(a[2]), int.Parse(a[3], CultureInfo.InvariantCulture))),
            "shr" => S(Int.Shr(it, I(a[2]), int.Parse(a[3], CultureInfo.InvariantCulture))),
            _ => S(Int.Arith(it, op, I(a[2]), I(a[3]))),
        };
    }

    /// <summary>
    /// The evaluator's mul and div equal an independent exact-rational computation (BigInteger, round half to even
    /// by comparing twice the remainder) on 200,000 seeded operand pairs, half of them near ties and extremes.
    /// </summary>
    [Law("fixed/rational-agrees")]
    public static void RationalAgrees() {
        var rng = new Random(20261218);
        for (var i = 0; i < 200_000; i++) {
            var t = (i & 1) == 0 ? FixedType.Fixed : FixedType.Fixed32;
            var max = Fixed.Max(t);
            var a = Pick(rng, max, i);
            var b = Pick(rng, max, i >> 1);
            var mul = Fixed.Mul(t, a, b);
            var expectMul = Saturate(RoundHalfEven((BigInteger)a * b, 65536), max);
            if (mul != expectMul) {
                throw new LawFailure($"mul {Fixed.Name(t)} {a} {b}: evaluator {mul}, exact {expectMul}");
            }
            if (b != 0) {
                var div = Fixed.Div(t, a, b);
                var expectDiv = Saturate(RoundHalfEven((BigInteger)a * 65536 * b.CompareTo(0), BigInteger.Abs(b)), max);
                if (div != expectDiv) {
                    throw new LawFailure($"div {Fixed.Name(t)} {a} {b}: evaluator {div}, exact {expectDiv}");
                }
            }
        }
    }

    static long Pick(Random rng, long max, int i) => (i % 4) switch {
        0 => rng.NextInt64(-max, max),
        1 => rng.NextInt64(-65536 * 4, 65536 * 4),                 // small values, where ties live
        2 => (rng.NextInt64(-1000, 1000) * 32768) + rng.Next(-1, 2), // multiples of half an ulp, ± 1
        _ => (max - rng.Next(0, 3)) * (rng.Next(2) == 0 ? 1 : -1),        // the extremes, inward
    };

    static long Saturate(BigInteger n, long max) => n > max ? max : n < -max ? -max : (long)n;

    static BigInteger RoundHalfEven(BigInteger n, BigInteger d) {
        // d > 0. Euclidean: n = q·d + r with 0 <= r < d.
        var q = BigInteger.Divide(n, d);
        var r = n - q * d;
        if (r < 0) {
            q -= 1;
            r += d;
        }
        var c = (2 * r).CompareTo(d);
        return c > 0 || (c == 0 && !q.IsEven) ? q + 1 : q;
    }

    /// <summary>Shortest-decimal spelling (the PIR printer's) maps back to the same raw for every value it is given.</summary>
    [Law("fixed/shortest-round-trips")]
    public static void ShortestRoundTrips() {
        var rng = new Random(7);
        long[] fixedCases = [0, 1, -1, 262, 393, 58982, 65536, -65536, 32768, long.MaxValue, -long.MaxValue];
        foreach (var raw in fixedCases.Concat(Enumerable.Range(0, 20_000).Select(_ => rng.NextInt64(-(1L << 40), 1L << 40)))) {
            var text = Fixed.Shortest(FixedType.Fixed, raw);
            Assert.Equal(raw, Fixed.Literal(FixedType.Fixed, text), $"Literal(Shortest({raw}) = '{text}')");
        }
        Assert.Equal("0.004", Fixed.Shortest(FixedType.Fixed, 262), "0.004's spelling");
        Assert.Equal("0.9", Fixed.Shortest(FixedType.Fixed, 58982), "0.9's spelling");
        Assert.Equal("-1", Fixed.Shortest(FixedType.Fixed, -65536), "-1's spelling");
    }
}
