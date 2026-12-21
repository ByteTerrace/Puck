using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/wide-integers: integer sums, differences and products compared past 128 bits (spec/lang.md §4, "Exact width"), each answer judged
/// by BigInteger. A comparison's operands are exact through <c>+ - *</c> to Formula.MostBits (256) bits; past that the checker refuses (R001).
/// </summary>
/// <remarks>
/// Generator: one comparison a function, of two trees of <c>+ - *</c> over six parameters of one integer type (i32, i64 or u64, at full or narrow
/// ranges) and small numbers, products of three or four parameters among them, and comparisons of a u128 with an i128. Native code on 24 inputs,
/// many at the ends. A refusal must be R001; one in eight accepted must pass 128 bits or the law says it saw too few.
/// </remarks>
static class WideLaws {
    const int Functions = 40, Runs = 24;

    /// <summary>An expression, its value, its bounds by intervals from the parameters' ends, and the most bits any part of it needs.</summary>
    sealed record Tree(string Text, Func<BigInteger[], BigInteger> Value, BigInteger Low, BigInteger High, int Bits);

    /// <summary>Bits with a sign, as the checker counts them (Formula.Width).</summary>
    static int Width(BigInteger low, BigInteger high) => (int)Math.Max(low.GetBitLength(), high.GetBitLength()) + 1;

    static Tree Of(string text, Func<BigInteger[], BigInteger> value, BigInteger[] ends, Tree x, Tree y) {
        var (low, high) = (ends.Min(), ends.Max());
        return new(text, value, low, high, Math.Max(Width(low, high), Math.Max(x.Bits, y.Bits)));
    }

    public static void Check() => Check(Random.Shared.Next(1_000_000), 1);

    /// <summary>Fixed cases: a factor that becomes the formula's unit (seed 230959 of front/formulas, which lowering met at 257 bits).</summary>
    static readonly (string Text, bool Accepted)[] Fixed = [
        ("fn f(s: i128) -> bool { return s >= (s * (s * 2)) }", false),
        ("fn f(s: i128) -> bool { return s >= s * s * 2 }", false),
        ("fn f(s: i128 in -85070591730234615865843651857942052864..=85070591730234615865843651857942052863) -> bool { return s >= (s * (s * 2)) }", true),
    ];

    /// <summary>Fixed answers: a literal factor is the formula's unit, and its range in whole numbers decides whether a value is past 128
    /// bits (seed 919691, where `67` times a product near 2^124 was taken as an i128 and wrapped).</summary>
    static readonly (string Body, Func<BigInteger[], bool> Holds)[] Answers = [
        ("((67 * ((c * e) * (b * d))) - (f * f)) > (d - 62)", x => 67 * (x[2] * x[4] * (x[1] * x[3])) - x[5] * x[5] > x[3] - 62),
        ("67 * ((c * e) * (b * d)) - 5 > 0", x => 67 * (x[2] * x[4] * (x[1] * x[3])) - 5 > 0),
        ("f * f - 67 * ((c * e) * (b * d)) < 0", x => x[5] * x[5] - 67 * (x[2] * x[4] * (x[1] * x[3])) < 0),
        ("67 * ((c * e) * (b * d)) > 0", x => 67 * (x[2] * x[4] * (x[1] * x[3])) > 0),
        // A sum of a u128 and an i128 that only an unsigned pair of words holds (front/ranges-hold, seed 672050: its two types met in one operation).
        ("wrap(u64(b)) < wrap(u64(a)) * wrap(u64(c)) - (66 - 85) * i64(max(e, 0))", x => Word(x[1]) < Word(x[0]) * Word(x[2]) + 19 * BigInteger.Max(x[4], 0)),
        ("(66 - 85) * i64(min(e, 0)) + wrap(u64(a)) * wrap(u64(c)) > wrap(u64(d))", x => -19 * BigInteger.Min(x[4], 0) + Word(x[0]) * Word(x[2]) > Word(x[3])),
    ];
    static BigInteger Word(BigInteger v) => v & ulong.MaxValue;
    static readonly long[][] Ends = [[2147483647, 2147483647, 2147483647, 2046790124, -2147483648, 256244188], [-2147483648, -2147483648, -2147483648, -2147483648, -2147483648, -2147483648],
        [2147483647, 2147483647, 2147483647, 2147483647, 2147483647, 2147483647], [1, 2147483647, -2147483648, 2147483647, 2147483647, 0], [1, 2, 3, 4, -5, 6], [0, 0, 0, 0, 0, 0]];

    /// <summary>Whether every fixed answer is BigInteger's, the first wrong one otherwise.</summary>
    static string? Answered() {
        var text = "module A\n" + string.Concat(Answers.Select((f, i) => $"export fn f{i}(a: i32, b: i32, c: i32, d: i32, e: i32, f: i32) -> i32 {{ return if {f.Body} then 1 else 0 }}\n"));
        var made = new Session().Compile([new Source("answers.puck", text)], false);
        Assert.True(made.Succeeded, $"fixed answers refused: {string.Join('\n', made.All.Take(3))}");
        string[] roots = [.. Answers.Select((_, i) => $"f{i}")];
        using var native = Native.Load(Inliner.Run(made.Modules["A"].Pir!, roots), roots);
        for (var i = 0; i < Answers.Length; i++) {
            foreach (var x in Ends) {
                var (got, want) = (native.Call($"f{i}", [.. x.Select(v => (long)(uint)(int)v)]), Answers[i].Holds([.. x.Select(v => (BigInteger)v)]) ? 1 : 0);
                if (got != want) return $"for a..f = {string.Join(", ", x)} the code gives {got}, BigInteger {want}: {Answers[i].Body}";
            }
        }
        return null;
    }

    /// <summary>front/wide-plants: the fixed answers go wrong with each planted mistake, so the law is not blind to them.</summary>
    public static void Planted() {
        Plants.Now = Plants.InSteps;
        try {
            Assert.True(Answered() is not null, "with the range of a widened product taken in steps of its unit, every fixed answer is still right");
        } finally {
            Plants.Now = null;
        }
        Console.WriteLine("front/wide-plants: the fixed answers go wrong with a widened product's range in steps of its unit");
    }

    sealed record Case(string Text, (BigInteger Low, BigInteger High)[] Ends, Func<BigInteger[], bool> Holds, int Bits);

    static List<Case> Drawn(Random rng) {
        var cases = new List<Case>();
        for (var n = 0; n < Functions; n++) {
            var kind = new[] { Kind.I64, Kind.I64, Kind.U64, Kind.U64, Kind.I32 }[rng.Next(5)];
            var full = Puck.Compiler.Range.Of(PType.Of(kind));
            (BigInteger Low, BigInteger High)[] ends = [.. Enumerable.Range(0, 6).Select(_ => rng.Next(3) != 0 ? (full.Low, full.High)
                : (BigInteger.Max(full.Low, -(BigInteger.One << rng.Next(8, 40))), BigInteger.Min(full.High, BigInteger.One << rng.Next(8, 40))))];
            Tree Make(int size) {
                if (size <= 0) {
                    if (rng.Next(7) == 0) {
                        var k = rng.Next(1, 100);
                        return new($"{k}", _ => k, k, k, Width(k, k));
                    }
                    var i = rng.Next(6);
                    return new("abcdef"[i].ToString(), v => v[i], ends[i].Low, ends[i].High, Width(ends[i].Low, ends[i].High));
                }
                var (x, y) = (Make(rng.Next(size)), Make(rng.Next(size)));
                return rng.Next(5) switch {
                    0 => Of($"({x.Text} + {y.Text})", v => x.Value(v) + y.Value(v), [x.Low + y.Low, x.High + y.High], x, y),
                    1 => Of($"({x.Text} - {y.Text})", v => x.Value(v) - y.Value(v), [x.Low - y.High, x.High - y.Low], x, y),
                    _ => Of($"({x.Text} * {y.Text})", v => x.Value(v) * y.Value(v), [x.Low * y.Low, x.Low * y.High, x.High * y.Low, x.High * y.High], x, y),
                };
            }
            var (l, r) = (Make(rng.Next(2, 6)), Make(rng.Next(1, 5)));
            var cmp = new[] { "<", "<=", ">", ">=", "==", "!=" }[rng.Next(6)];
            Func<BigInteger[], bool> holds = v => (l.Value(v), r.Value(v)) switch {
                var (p, q) => cmp switch { "<" => p < q, "<=" => p <= q, ">" => p > q, ">=" => p >= q, "==" => p == q, _ => p != q },
            };
            var takes = string.Join(", ", "abcdef".Zip(ends, (name, e) => $"{name}: {kind.Name}{(e == (full.Low, full.High) ? "" : $" in {e.Low}..={e.High}")}"));
            cases.Add(new($"export fn f{n}({takes}) -> i32 {{ return if {l.Text} {cmp} {r.Text} then 1 else 0 }}", ends, holds, Math.Max(l.Bits, r.Bits)));
        }
        return cases;
    }

    /// <summary>A module of comparisons as this law draws them, one a line below the first, for front/ranges-hold.</summary>
    internal static string[] Lines(Random rng) => ["module W", .. Drawn(rng).Select(c => c.Text)];

    public static void Check(int seed, int modules) {
        foreach (var (text, fits) in Fixed) {
            var made = new Session().Compile([new Source("fixed.puck", $"module F\n{text}\n")], false);
            Assert.True(made.Succeeded == fits && (fits || made.All.All(d => d.Code == "R001")), $"fixed case: expected {(fits ? "accepted" : "refused with R001")}:\n{text}\n{string.Join('\n', made.All.Take(3))}");
        }
        Assert.True(Answered() is not { } wrong, $"fixed answer: {Answered()}");
        var rng = new Random(seed);
        var (accepted, past, refused, values) = (0, 0, 0, 0);
        for (var m = 0; m < modules; m++) {
            var cases = Drawn(rng);
            string[] all = [.. cases.Select(c => c.Text)];
            var fit = Enumerable.Range(0, all.Length).ToHashSet();
            Compiled made;
            while (true) {
                made = new Session().Compile([new Source("wide.puck", $"module W\n{string.Join('\n', all.Select((f, i) => fit.Contains(i) ? f : ""))}\n")], false);
                if (made.Succeeded) break;
                foreach (var d in made.All) {
                    var line = d.Source.Position(d.Span.Start).Line - 2;
                    Assert.True(line >= 0 && line < all.Length && d.Code == "R001", $"seed {seed}: expected only R001 past 256 bits:\n{d}\n{(line >= 0 && line < all.Length ? all[line] : "")}");
                    // Bounds by intervals are never narrower than the checker's, so what they hold in 256 bits it must accept.
                    Assert.True(cases[line].Bits > 256, $"seed {seed}: refused, though each part needs at most {cases[line].Bits} bits:\n{d}\n{all[line]}");
                    if (fit.Remove(line)) refused++;
                }
                Assert.True(made.All.Count > 0, $"seed {seed}: the module is refused with nothing said");
            }
            string[] roots = [.. fit.Order().Select(i => $"f{i}")];
            if (roots.Length == 0) continue;
            using var native = Native.Load(Inliner.Run(made.Modules["W"].Pir!, roots), roots);
            foreach (var i in fit.Order()) {
                accepted++;
                for (var run = 0; run < Runs; run++) {
                    var args = cases[i].Ends.Select(e => run switch { 0 => e.Low, 1 => e.High, _ => rng.Next(3) == 0 ? (rng.Next(2) == 0 ? e.Low : e.High) : e.Low + (e.High - e.Low) * rng.Next() / int.MaxValue }).ToArray();
                    var right = cases[i].Holds(args) ? 1 : 0;
                    var got = native.Call($"f{i}", [.. args.Select(a => (long)(ulong)(a & ulong.MaxValue))]);
                    Assert.True(got == right, $"seed {seed}: for a..f = {string.Join(", ", args)} the code gives {got}, BigInteger {right}:\n{all[i]}");
                    values++;
                }
                past += cases[i].Bits > 129 ? 1 : 0;
            }
        }
        Assert.True(past * 8 >= accepted && past > 0, $"seed {seed}: {past} of {accepted} accepted comparisons reach past 128 bits: too few to judge");
        Console.WriteLine($"front/wide-integers: seed {seed}, {accepted} comparisons accepted ({past} past 128 bits), {values} answers matched BigInteger; {refused} refused past 256 bits (R001)");
    }
}
