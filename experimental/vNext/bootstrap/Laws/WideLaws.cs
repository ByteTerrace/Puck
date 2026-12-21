using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks integer sums, differences, and products compared past 128 bits (spec/lang.md §4, "Exact width") against
/// <see cref="BigInteger"/>. Comparison operands stay exact through <c>+ - *</c> up to <c>Formula.ComparedBits</c> bits;
/// wider expressions fail with <c>R001</c>.
/// </summary>
/// <remarks>
/// Generates one comparison per function using two <c>+ - *</c> trees over 6 parameters (<c>i32</c>, <c>i64</c>, or <c>u64</c>)
/// and small literals, plus <c>u128</c>/<c>i128</c> comparisons. Runs native code on 24 inputs biased toward endpoints.
/// Every refusal must be <c>R001</c>, and at least 1/8 of accepted comparisons must exceed 128 bits.
/// </remarks>
static class WideLaws {
    const int Functions = 40, Runs = 24;

    /// <summary>An expression, its value, interval bounds from parameter endpoints, and peak bit width across subexpressions.</summary>
    sealed record Tree(string Text, Func<BigInteger[], BigInteger> Value, BigInteger Low, BigInteger High, int Bits);

    /// <summary>Signed bit width matching <c>Formula.Width</c>.</summary>
    static int Width(BigInteger low, BigInteger high) => (int)Math.Max(low.GetBitLength(), high.GetBitLength()) + 1;

    static Tree Of(string text, Func<BigInteger[], BigInteger> value, BigInteger[] ends, Tree x, Tree y) {
        var (low, high) = (ends.Min(), ends.Max());
        return new(text, value, low, high, Math.Max(Width(low, high), Math.Max(x.Bits, y.Bits)));
    }

    public static void Check() => Check(Random.Shared.Next(1_000_000), 1);

    /// <summary>Regression cases where a factor becomes the formula's unit and triggers 257-bit overflow.</summary>
    static readonly (string Text, bool Accepted)[] Fixed = [
        ("fn f(s: i128) -> bool { return s >= (s * s) * (s * s) * 16 }", false),
        ("fn f(s: i128) -> bool { return s >= s * s * s * s * 16 }", false),
        ("fn f(s: u256) -> bool { return s >= s * 18446744073709551615 }", true),
        ("fn f(s: u256) -> bool { return s >= s * s }", true),
        ("fn f(s: u256) -> bool { return s >= s * s + 1 }", true),
        ("fn f(s: u256) -> bool { return s >= s * s * 2 }", false),
        ("fn f(s: i128) -> bool { return s >= s * s * 2 }", true),
        ("fn f(s: i128 in -85070591730234615865843651857942052864..=85070591730234615865843651857942052863) -> bool { return s >= (s * (s * 2)) }", true),
    ];

    /// <summary>Regression cases where a literal factor sets the formula's unit and its integer range crosses 128 bits.</summary>
    static readonly (string Body, Func<BigInteger[], bool> Holds)[] Answers = [
        ("((67 * ((c * e) * (b * d))) - (f * f)) > (d - 62)", x => 67 * (x[2] * x[4] * (x[1] * x[3])) - x[5] * x[5] > x[3] - 62),
        ("67 * ((c * e) * (b * d)) - 5 > 0", x => 67 * (x[2] * x[4] * (x[1] * x[3])) - 5 > 0),
        ("f * f - 67 * ((c * e) * (b * d)) < 0", x => x[5] * x[5] - 67 * (x[2] * x[4] * (x[1] * x[3])) < 0),
        ("67 * ((c * e) * (b * d)) > 0", x => 67 * (x[2] * x[4] * (x[1] * x[3])) > 0),
        // A sum of a u128 and an i128 that only an unsigned pair of words holds (front/ranges-hold, seed 672050: its two types met in one operation).
        ("wrap(u64(b)) < wrap(u64(a)) * wrap(u64(c)) - (66 - 85) * i64(max(e, 0))", x => Word(x[1]) < Word(x[0]) * Word(x[2]) + 19 * BigInteger.Max(x[4], 0)),
        ("(66 - 85) * i64(min(e, 0)) + wrap(u64(a)) * wrap(u64(c)) > wrap(u64(d))", x => -19 * BigInteger.Min(x[4], 0) + Word(x[0]) * Word(x[2]) > Word(x[3])),
        // A product that fills three words completely is no negative number, also beside a number that can be one.
        ("wrap(u64(a)) * (wrap(u64(b)) * wrap(u64(c)) + wrap(u64(d))) <= e * f - 5", x => Word(x[0]) * (Word(x[1]) * Word(x[2]) + Word(x[3])) <= x[4] * x[5] - 5),
    ];
    static BigInteger Word(BigInteger v) => v & ulong.MaxValue;
    static readonly long[][] Ends = [[-1, -1, -1, -1, 1, 1], [2147483647, 2147483647, 2147483647, 2046790124, -2147483648, 256244188], [-2147483648, -2147483648, -2147483648, -2147483648, -2147483648, -2147483648],
        [2147483647, 2147483647, 2147483647, 2147483647, 2147483647, 2147483647], [1, 2147483647, -2147483648, 2147483647, 2147483647, 0], [1, 2, 3, 4, -5, 6], [0, 0, 0, 0, 0, 0]];

    /// <summary>Returns null if all fixed answers match <see cref="BigInteger"/>; otherwise returns the first mismatch.</summary>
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

    /// <summary>
    /// Compares numbers of four words with every operator, signed and unsigned, among them pairs that are equal or differ in one bit of any word. The trees that are
    /// drawn hardly ever give two values that are close to each other. Returns the first difference from <see cref="BigInteger"/>, or null.
    /// </summary>
    static string? Close(Random rng, int runs) {
        // A number is high * 2^Low + low, and high has the sign.
        const int Low = 120, High = 125;
        var (functions, text) = (new List<(string Name, string Op, bool Signed)>(), new System.Text.StringBuilder("module A\n"));
        foreach (var signed in new[] { true, false }) {
            var (type, from) = signed ? ("i128", $"-(1 << {High})") : ("u128", "0");
            foreach (var op in new[] { "<", "<=", ">", ">=", "==", "!=" }) {
                var name = $"f{functions.Count}";
                functions.Add((name, op, signed));
                text.Append($$"""
                    fn {{name}}_compared(a: {{type}} in {{from}}..1 << {{High}}, b: {{type}} in 0..1 << {{Low}}, c: {{type}} in {{from}}..1 << {{High}}, d: {{type}} in 0..1 << {{Low}}) -> bool {
                      return a * (1 << {{Low}}) + b {{op}} c * (1 << {{Low}}) + d
                    }
                    fn {{name}}_joined(high: u64, low: u64) -> {{type}} { return wrap((u128(high) << 64) | low) }
                    export fn {{name}}(a: u64, b: u64, c: u64, d: u64, e: u64, f: u64, g: u64, h: u64) -> i32 {
                      let answer = {{name}}_compared(
                        a = {{name}}_joined(high = a, low = b),
                        b = {{name}}_joined(high = c, low = d),
                        c = {{name}}_joined(high = e, low = f),
                        d = {{name}}_joined(high = g, low = h),
                      ) else { return 2 }
                      return if answer then 1 else 0
                    }

                    """);
            }
        }
        var made = new Session().Compile([new Source("close.puck", text.ToString())], false);
        Assert.True(made.Succeeded, $"comparisons of four words are refused: {string.Join('\n', made.All.Take(3))}");
        string[] roots = [.. functions.Select(f => f.Name)];
        using var native = Native.Load(Inliner.Run(made.Modules["A"].Pir!, roots), roots);
        foreach (var (name, op, signed) in functions) {
            var (least, most) = (signed ? -(BigInteger.One << (High + Low)) : 0, (BigInteger.One << (High + Low)) - 1);
            for (var run = 0; run < runs; run++) {
                BigInteger Any() => least + ((new BigInteger(Enumerable.Range(0, 32).Select(_ => (byte)rng.Next(256)).ToArray(), true) >> rng.Next(250)) % (most - least + 1));
                var x = rng.Next(8) switch { 0 => least, 1 => most, _ => Any() };
                var y = rng.Next(5) switch { 0 => Any(), 1 => x, _ => x + ((rng.Next(2) == 0 ? 1 : -1) * (BigInteger.One << rng.Next(High + Low))) };
                y = BigInteger.Clamp(y, least, most);
                long[] Words(BigInteger v) {
                    var (high, low) = (v >> Low, v & ((BigInteger.One << Low) - 1));
                    return [.. new[] { high >> 64, high, low >> 64, low }.Select(w => (long)(ulong)(w & ulong.MaxValue))];
                }
                var want = op switch { "<" => x < y, "<=" => x <= y, ">" => x > y, ">=" => x >= y, "==" => x == y, _ => x != y } ? 1UL : 0;
                var got = (ulong)native.Call(name, [.. Words(x), .. Words(y)]);
                if (got != want) return $"{x} {op} {y} gives {got} and not {want}";
            }
        }
        return null;
    }

    /// <summary>Checks that a widened product range counted in steps of its unit causes a fixed-answer mismatch.</summary>
    public static void Planted() {
        Plants.Now = Plants.InSteps;
        try {
            Assert.True(Answered() is not null, "a widened product range counted in steps of its unit must fail at least one fixed answer");
        } finally {
            Plants.Now = null;
        }
        Console.WriteLine("front/wide-plants: fixed answers catch a widened product range counted in steps of its unit");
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
        var close = Close(rng, 300);
        Assert.True(close is null, $"seed {seed}: {close}");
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
                    Assert.True(line >= 0 && line < all.Length && d.Code == "R001", $"seed {seed}: expected only R001 past {Compiler.Formula.ComparedBits} bits:\n{d}\n{(line >= 0 && line < all.Length ? all[line] : "")}");
                    // Interval bounds are never narrower than the checker's, so expressions fitting in those bits must pass.
                    Assert.True(cases[line].Bits > Compiler.Formula.ComparedBits, $"seed {seed}: refused even though each part fits in {cases[line].Bits} bits:\n{d}\n{all[line]}");
                    if (fit.Remove(line)) refused++;
                }
                Assert.True(made.All.Count > 0, $"seed {seed}: module rejected with no diagnostics");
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
        for (var m = 0; m < modules; m++) Placed(rng, seed);
        Assert.True(past * 8 >= accepted && past > 0, $"seed {seed}: only {past} of {accepted} accepted comparisons exceed 128 bits; too few to verify");
        Console.WriteLine($"front/wide-integers: seed {seed}, {accepted} comparisons accepted ({past} past 128 bits), {values} answers matched BigInteger; {refused} refused past {Compiler.Formula.ComparedBits} bits (R001)");
    }

    /// <summary>
    /// A whole number given to a typed place (spec/lang.md §4, "Exact width"): expressions over mixed whole types, clamped to what the place holds or
    /// followed by `else`, as a result, a typed `let`, an assignment, an argument, a member and an element. Each value is BigInteger's.
    /// </summary>
    static void Placed(Random rng, int seed) {
        Kind[] kinds = [Kind.U8, Kind.I16, Kind.U16, Kind.I32, Kind.U32, Kind.I64, Kind.U64];
        Puck.Compiler.Range Full(Kind k) => Puck.Compiler.Range.Of(PType.Of(k));
        var lines = new List<string>();
        var cases = new List<((BigInteger Low, BigInteger High)[] Ends, Kind To, Func<BigInteger[], BigInteger> Right)>();
        for (var n = 0; n < 2 * Functions; n++) {
            var given = Enumerable.Range(0, 4).Select(_ => kinds[rng.Next(kinds.Length)]).ToArray();
            (BigInteger Low, BigInteger High)[] ends = [.. given.Select(k => rng.Next(3) == 0 ? (Full(k).Low, Full(k).High)
                : (BigInteger.Max(Full(k).Low, -rng.Next(0, 300)), BigInteger.Min(Full(k).High, rng.Next(1, 300))))];
            (string Text, Func<BigInteger[], BigInteger> Value) Make(int size) {
                if (size <= 0) {
                    var at = rng.Next(4);
                    return ($"{"abcd"[at]}", x => x[at]);
                }
                var (x, y) = (Make(rng.Next(size)), Make(rng.Next(size)));
                var k = rng.Next(1, 20);
                return rng.Next(9) switch {
                    0 or 1 => ($"({x.Text} + {y.Text})", v => x.Value(v) + y.Value(v)),
                    2 or 3 => ($"({x.Text} - {y.Text})", v => x.Value(v) - y.Value(v)),
                    4 => ($"({x.Text} * {y.Text})", v => x.Value(v) * y.Value(v)),
                    5 => ($"({x.Text} / {k})", v => BigInteger.Divide(x.Value(v), k)),
                    6 => ($"({x.Text} % {k})", v => BigInteger.Remainder(x.Value(v), k)),
                    7 => ($"min({x.Text}, {y.Text})", v => BigInteger.Min(x.Value(v), y.Value(v))),
                    _ => ($"(if a < b then {x.Text} else {y.Text})", v => v[0] < v[1] ? x.Value(v) : y.Value(v)),
                };
            }
            var of = Make(rng.Next(1, 5));
            var to = kinds[rng.Next(kinds.Length)];
            var (low, high) = (BigInteger.Max(Full(to).Low, -rng.Next(0, 200)), BigInteger.Min(Full(to).High, rng.Next(1, 200)));
            var (held, way) = ($"clamp({of.Text}, {low}, {high})", rng.Next(8));
            var body = way switch {
                0 => $"return {held}",
                1 => $"let v: {to.Name} = {held} return v",
                2 => $"var v: {to.Name} = 0 v = {held} return v",
                3 => $"return take{to.Name}(v = {held})",
                4 => $"let s = Held{to.Name}(v = {held}) return s.v",
                5 => $"let s = stack([{to.Name}; 2]) s[1] = {held} return s[1]",
                7 => $"return wrap({of.Text})",
                _ => $"let v: {to.Name} = {of.Text} else {{ return 77 }} return v",
            };
            lines.Add($"fn p{n}({string.Join(", ", given.Select((k, i) => $"{"abcd"[i]}: {k.Name} in {ends[i].Low}..={ends[i].High}"))}) -> {to.Name} {{ {body} }}");
            cases.Add((ends, to, v => of.Value(v) is var exact && way >= 7 ? exact & ulong.MaxValue : way == 6 ? exact < Full(to).Low || exact > Full(to).High ? 77 : exact : BigInteger.Min(BigInteger.Max(exact, low), high)));
        }
        var helpers = string.Join('\n', kinds.Select(k => $"fn take{k.Name}(v: {k.Name}) -> {k.Name} {{ return v }}\nstruct Held{k.Name} {{ v: {k.Name} }}"));
        string[] all = [.. lines];
        Compiled made;
        while (!(made = new Session().Compile([new Source("placed.puck", $"raw module P\n{string.Join('\n', lines)}\n{helpers}\n")], false)).Succeeded) {
            foreach (var d in made.All) {
                var line = d.Source.Position(d.Span.Start).Line - 2;
                // Past 128 bits (R001), and an `else` that nothing can take (T032), are refused.
                Assert.True(line >= 0 && line < all.Length && d.Code is "R001" or "T032" or "A006", $"seed {seed}: {d}\n{(line >= 0 && line < all.Length ? all[line] : "")}");
                lines[line] = "";
            }
        }
        int[] fit = [.. Enumerable.Range(0, all.Length).Where(i => lines[i] != "")];
        Assert.True(2 * fit.Length > all.Length, $"seed {seed}: only {fit.Length} of {all.Length} expressions are accepted in a typed place");
        string[] roots = [.. fit.Select(i => $"p{i}")];
        using var native = Native.Load(Inliner.Run(made.Modules["P"].Pir!, roots), roots);
        foreach (var i in fit) {
            for (var run = 0; run < Runs; run++) {
                BigInteger[] args = [.. cases[i].Ends.Select(e => rng.Next(4) switch { 0 => e.Low, 1 => e.High, _ => e.Low + (e.High - e.Low) * rng.Next() / int.MaxValue })];
                var (got, right) = (native.Call($"p{i}", [.. args.Select(a => (long)(ulong)(a & ulong.MaxValue))]), (long)(ulong)(cases[i].Right(args) & ulong.MaxValue));
                var mask = PType.Of(cases[i].To).Width is < 64 and var width ? (1L << width) - 1 : -1;
                Assert.True((got & mask) == (right & mask), $"seed {seed}: for a..d = {string.Join(", ", args)} the code gives {got & mask}, BigInteger {right & mask}:\n{all[i]}");
            }
        }
        Console.WriteLine($"front/wide-integers: {fit.Length} of {all.Length} mixed expressions went into typed places and matched BigInteger");
    }
}
