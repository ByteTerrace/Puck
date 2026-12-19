using System.Globalization;
using System.Numerics;
using Puck.Formats;

namespace Puck.Laws;

public static class FixedLaws {
    public static IEnumerable<Law> Tables() {
        yield return new Law("fixed/numbers", Numbers);
        foreach (var name in new[] { "add", "convert", "mul", "div", "refuse" })
            yield return new Law($"fixed/{name}", () => RunTable(Path.Combine(Paths.Vectors, "fixed", name + ".txt")));
    }

    static void Numbers() {
        var c = FrontLaws.Compile("""
            module Roots
            export fn root(x: fixed64) -> fixed64 { return sqrt(max(x, 0)) }
            export fn inverse(d: fixed64) -> fixed64 { return 1 / sqrt(max(d, 1)) }
            export fn small(x: fixed32) -> fixed32 { return sqrt(abs(x)) }
            export fn whole(n: u64) -> u64 { return isqrt(n) }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var code = Native.Enter([c.Modules["Roots"].Pir!], ["root", "inverse", "small", "whole"]);
        Assert.Equal(92682L, code.Call("root", 131072), "sqrt(2)");
        Assert.Equal(32768L, code.Call("inverse", 262144), "1 / sqrt(4)");
        Assert.Equal(256L, code.Call("small", 1), "sqrt(ulp)");
        Assert.Equal(4294967295L, code.Call("whole", -1), "isqrt(u64.max)");
    }

    static void RunTable(string file) {
        var cases = 0;
        var lineNo = 0;
        foreach (var raw in File.ReadAllLines(file)) {
            lineNo++;
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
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
            if (actual != rhs) throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} '{line[..eq]}' gives {actual}, the vector says {rhs}");
            cases++;
        }
        Assert.True(cases > 0, $"{file} holds no case");
    }

    static Kind FT(string s) => s switch {
        "fixed64" => Kind.Fixed64,
        "fixed32" => Kind.Fixed32,
        _ => throw new LawFailure($"unknown fixed type {s}"),
    };

    static long L(string s) => long.Parse(s, CultureInfo.InvariantCulture);
    static BigInteger I(string s) => BigInteger.Parse(s, CultureInfo.InvariantCulture);
    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);

    static string Evaluate(string[] a) {
        var op = a[0];
        if (op is "from-int") { return S(Fixed.FromInt(FT(a[1]), I(a[2]))); }
        if (op is "to-fixed32") { return S(Fixed.ToFixed32(L(a[1]))); }
        if (op is "to-fixed64") { return S(Fixed.ToFixed(L(a[1]))); }
        if (op is "round") { return S(Fixed.RoundToInt(FT(a[1]), L(a[2]))); }
        if (op is "floor") { return S(Fixed.FloorToInt(FT(a[1]), L(a[2]))); }
        if (op is "snorm16") { return S(Fixed.FromSnorm16(int.Parse(a[1], CultureInfo.InvariantCulture))); }
        if (op is "literal") { return S(Fixed.Literal(FT(a[1]), a[2])); }
        if (a[1] is "fixed64" or "fixed32") {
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
        throw new LawFailure($"unknown fixed operation {op}");
    }
}
