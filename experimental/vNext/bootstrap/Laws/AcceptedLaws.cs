using System.Globalization;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks that the compiler still accepts each generated function marked in <c>spec/accepted.txt</c>.
/// </summary>
/// <remarks>
/// <see cref="Maker"/> builds 2,000 <c>i32</c> and <c>fixed64</c> functions from seeds 0..=1999.
/// Integer inputs and a grid of fixed-point inputs guide range declarations, division, square roots, indexing and casts.
/// <see cref="Session.Check"/> tests acceptance only. The samples cannot establish safety between grid points.
/// Keep generation deterministic so each bit keeps referring to the same program; update text only when syntax changes.
/// </remarks>
public static class AcceptedLaws {
    const int Programs = 2000, Together = 100;
    static string Board => Path.Combine(Paths.Root, "spec", "accepted.txt");

    /// <summary>Expression text and a decimal evaluator for sampling, without fixed-point rounding.</summary>
    sealed record Code(string Text, Func<decimal[], decimal> Of);

    sealed class Maker(int seed) {
        readonly Random rng = new(seed);
        static readonly (string Name, int Low, int High)[] Fixed = [("t", 0, 1), ("t", 0, 1), ("t", -1, 1), ("t", 0, 3), ("t", 1, 4)], Whole = [("i", 0, 7), ("i", -5, 5), ("i", 1, 12), ("i", 0, 40)];

        T Any<T>(params T[] of) => of[rng.Next(of.Length)];
        static string Said(decimal x) => x.ToString("0.###", CultureInfo.InvariantCulture);
        Code Number(bool whole) => (whole ? rng.Next(1, 9) : rng.Next(1, 13) / 4m) is var n ? new(Said(n), _ => n) : null!;

        Code Make(bool whole, int names, int size) {
            if (size <= 1) return rng.Next(names) is var at && at == 0 ? new(whole ? "i" : "t", v => v[0]) : new(whole ? "j" : "u", v => v[1]);
            var (a, b) = (Make(whole, names, size / 2), rng.Next(3) == 0 ? Number(whole) : Make(whole, names, size - (size / 2)));
            var (x, y) = (a.Of, b.Of);
            switch (rng.Next(whole ? 12 : 10)) {
                case 0 or 1: return new($"({a.Text} + {b.Text})", v => x(v) + y(v));
                case 2 or 3: return rng.Next(2) == 0 ? new($"({a.Text} - {b.Text})", v => x(v) - y(v)) : new($"({b.Text} - {a.Text})", v => y(v) - x(v));
                case 4 or 5 or 6: return new($"({a.Text} * {b.Text})", v => x(v) * y(v));
                case 7: return rng.Next(2) == 0 ? new($"min({a.Text}, {b.Text})", v => Math.Min(x(v), y(v))) : new($"max({a.Text}, {b.Text})", v => Math.Max(x(v), y(v)));
                case 8: return new($"abs({a.Text})", v => Math.Abs(x(v)));
                case 9: {
                    var (edge, name) = (Number(whole), whole ? "i" : "t");
                    var other = Make(whole, names, size / 2);
                    return new($"(if {name} < {edge.Text} then {a.Text} else {other.Text})", v => v[0] < edge.Of(v) ? x(v) : other.Of(v));
                }
                case 10: return rng.Next(2, 8) is var by ? new($"({a.Text} / {by})", v => decimal.Truncate(x(v) / by)) : null!;
                default: return rng.Next(2, 8) is var of ? new($"({a.Text} % {of})", v => x(v) % of) : null!;
            }
        }

        /// <summary>Builds a one-line function using the sampled extrema of an expression.</summary>
        public string Function(string name) {
            var whole = rng.Next(4) == 0;
            var names = rng.Next(3) == 0 ? 2 : 1;
            (string Name, int Low, int High)[] of = [.. Enumerable.Range(0, names).Select(k => Any(whole ? Whole : Fixed) with { Name = whole ? k == 0 ? "i" : "j" : k == 0 ? "t" : "u" })];
            var code = Make(whole, names, rng.Next(3, 9));
            decimal[] At(int k) => whole ? [.. Enumerable.Range(of[k].Low, of[k].High - of[k].Low + 1).Select(n => (decimal)n)] : [.. Enumerable.Range(0, names == 1 ? 65 : 17).Select(n => of[k].Low + ((of[k].High - of[k].Low) * n / (names == 1 ? 64m : 16m)))];
            decimal[] all = [.. names == 1 ? At(0).Select(v => code.Of([v])) : At(0).SelectMany(v => At(1).Select(w => code.Of([v, w])))];
            var (low, high) = (all.Min(), all.Max());
            var type = whole ? "i32" : "fixed64";
            var room = whole ? rng.Next(3) : (Math.Max(high - low, 0.1m) * Any(0.01m, 0.03m, 0.1m, 0.3m)) + 0.001m;
            var (least, most) = (Math.Floor((low - room) * 1000) / 1000, Math.Ceiling((high + room) * 1000) / 1000);
            var gives = $"{type} in {Said(least)}..={Said(most)}";
            var body = rng.Next(6) switch {
                0 when low > 0 || high < 0 => whole ? $"return 100 / {code.Text}" : $"return 1 / {code.Text}",
                1 when low >= 0 && !whole => $"return sqrt({code.Text})",
                1 when low >= 0 && high < 16 => $"return few[{code.Text}]",
                2 when low >= 0 && high <= 255 && whole => $"return i32(u8({code.Text}))",
                var k => k > 3 ? $"let x: {gives} = {code.Text} return x" : $"return {code.Text}",
            };
            return $"fn {name}({string.Join(", ", of.Select(n => $"{n.Name}: {type} in {n.Low}..={n.High}"))}) -> {(body.Contains(code.Text + " return x") || body == $"return {code.Text}" ? gives : type)} {{ {body} }}";
        }
    }

    /// <summary>Checks the generated functions in batches and keeps the last diagnostic per function.</summary>
    static (string Text, string? Wrong)[] Asked() {
        var made = Enumerable.Range(0, Programs).Select(n => (Text: new Maker(n).Function($"f{n}"), Wrong: (string?)null)).ToArray();
        Parallel.For(0, Programs / Together, part => {
            var at = part * Together;
            var head = $"module Accepted const few: [i32; 16] = [{string.Join(", ", Enumerable.Range(0, 16))}]\n";
            var found = new Session().Check([new Source("accepted.puck", head + string.Join('\n', made[at..(at + Together)].Select(m => m.Text)) + "\n")]).Diagnostics;
            Assert.True(found.Count < Diagnostics.Most, $"batch hit diagnostic limit ({Diagnostics.Most}); some refusals may be dropped");
            foreach (var d in found) {
                var line = d.Source.Position(d.Span.Start).Line - 2;
                // Expect only range diagnostics on generated function lines, never on the module header.
                Assert.True(line >= 0 && d.Code[0] == 'R', $"expected a range diagnostic on a generated function, got:\n{d}\n{(line < 0 ? "" : made[at + line].Text)}");
                made[at + line].Wrong = $"{d.Code} {d.Problem}";
            }
        });
        return made;
    }

    /// <summary>Formulas at the limits of the polynomial rule in <c>spec/lang.md §4</c>. The rules without it refuse both.</summary>
    static readonly (string Limit, string Text)[] Limits = [
        ("degree 15", $"fn steep(x: fixed64 in 0..=1, i: u32 in 0..=1) -> fixed64 in 0..=1 {{ return x * {string.Join(" * ", Enumerable.Repeat("i", 14))} - x * {string.Join(" * ", Enumerable.Repeat("i", 15))} }}"),
        ("1,024 coefficients of ten names", $"fn broad({string.Join(", ", "abcdefghkt".Select(n => $"{n}: fixed64 in 0..=1"))}) -> fixed64 in 0..=8 {{ return a * (1 - t) + c + d + e + f + g + h + k + b * t }}"),
    ];

    /// <summary>Calls of bare numbers alone, which choose <c>fixed64</c> (<c>spec/lang.md §4</c>, "Functions for several types").</summary>
    static readonly (string Where, string Text)[] Calls = [
        ("a letter range", "export const zero = '0'\nfn digit(c: u8 in '0'..='9') -> u8 in 0..=9 { return c - zero }\nexample {\n  digit(c = '9') == 9\n  near(a = (zero, '.'), r = 'a')\n}"),
        ("a plain function", "fn check() -> bool { return near(a = (1, 2), r = 5) }"),
        ("an example", "example {\n  let d = total(a = twice(a = (1, 2)))\n  d == 6\n}"),
        ("an arm of an `if` over lanes, which knows its condition", "fn root(v: fixed64x2) -> fixed64 { return sqrt(sum(if all(v >= (0, 0)) then v else (0, 0))) }"),
        ("a call with a decimal", "fn least(a: T, b: T) -> T where T in number { return min(a, b) }\nexample { least(a = 0.5, b = 7) == 0.5 }"),
        ("a shader", "fn least(a: T, b: T) -> T where T in number { return min(a, b) }\npass p: graphics(screen, clear = (0, 0, 0, 1)) { vertex(i: vertex_index) -> position { (corner(i), 0, 1) } fragment -> color0 { (least(a = 0.5, b = 7), 0, 0, 1) } draw 3 }"),
    ];

    /// <summary>A struct with lanes used from another module: in state, in a signature, built from members and from the type expected.</summary>
    static readonly (string Name, string Text)[] Across = [
        ("k.puck", "module K\nexport struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3\nexport struct Spring { place: fixed64xN = fixed64xN(0) } where N in 1..=3\n"
            + "export fn grown(of: Box(N), by: fixed64xN) -> Box(N) where N in 2..=3 { return Box(least = of.least - by, greatest = of.greatest + by) }\n"),
        ("m.puck", "module M\nimport K\nstate { springs: [K.Spring(2); 4] }\nexport fn wide(b: K.Box(2)) -> K.Box(2) { return K.grown(of = b, by = (1, 1)) }\n"
            + "export fn deep() -> K.Box(3) { return K.Box(least = (0, 0, 0), greatest = (1, 1, 1)) }\nexport fn rest() -> K.Spring(1) { return K.Spring() }\n"
            + "example {\n  let b = K.Box(least = (0, 0), greatest = (1, 2))\n  wide(b = b).greatest.y == 3\n  deep().greatest.z == 1\n}\n"),
    ];

    static bool[] Read() => !File.Exists(Board) ? new bool[Programs]
        : [.. File.ReadLines(Board).Where(l => !l.StartsWith('#')).SelectMany(l => l).SelectMany(c => Enumerable.Range(0, 4).Select(k => (Convert.ToInt32($"{c}", 16) >> k & 1) != 0))];

    public static void Kept() => Compare(false);
    /// <summary>Records newly accepted programs in <c>spec/accepted.txt</c> while keeping previously accepted bits set.</summary>
    public static void Keep() => Compare(true);

    static void Compare(bool keep) {
        foreach (var (limit, text) in Limits) {
            var source = new Source("limit.puck", $"module Limit\n{text}\n");
            Assert.True(new Session().Check([source]).Diagnostics is [], $"{limit} must be bounded as a polynomial:\n{text}");
            Assert.True(new Session { Pieces = 1 }.Check([source]).Diagnostics is [{ Code: "R015" }], $"{limit} should need the polynomial rule:\n{text}");
        }
        foreach (var (place, text) in Calls) {
            var told = new Session().Check([new Source("call.puck", $"module Call\nfn near(a: Tx2, r: T) -> bool where T in fraction {{ return a.x + a.y < r }}\nfn twice(a: Tx2) -> Tx2 where T in fraction {{ return a * 2 }}\nfn total(a: Tx2) -> T where T in fraction {{ return a.x + a.y }}\n{text}\n")]).All;
            Assert.True(told is [], $"bare numbers alone must choose a type in {place}:\n{string.Join('\n', told)}");
        }
        var across = new Session().Check([.. Across.Select(m => new Source(m.Name, m.Text))]).All;
        Assert.True(across is [], $"a struct with lanes must be usable from another module:\n{string.Join('\n', across)}");
        var (was, now) = (Read(), Asked());
        Assert.Equal(Programs, was.Length, "spec/accepted.txt bit count does not match Programs");
        var lost = now.Index().Where(p => was[p.Index] && p.Item.Wrong is not null).ToArray();
        Assert.True(lost.Length == 0, $"{lost.Length} previously accepted programs are now refused:\n{string.Join('\n', lost.Take(5).Select(p => $"{p.Item.Wrong}\n  {p.Item.Text}"))}");
        var found = now.Index().Where(p => !was[p.Index] && p.Item.Wrong is null).ToArray();
        if (found.Length == 0) return;
        if (!keep) {
            Console.WriteLine($"front/accepted: {found.Length} more programs accepted; record them with 'dotnet run --project bootstrap/Laws -c Release -- --keep'");
            return;
        }
        var bits = now.Select((p, k) => was[k] || p.Wrong is null).Chunk(4).Select(c => c.Select((b, k) => b ? 1 << k : 0).Sum().ToString("x")).Chunk(100).Select(l => string.Concat(l));
        File.WriteAllText(Board, $"# Which of the {Programs} programs of bootstrap/Laws/AcceptedLaws.cs have been accepted, four to a digit, the first lowest.\n{string.Join('\n', bits)}\n");
        Console.WriteLine($"recorded {found.Length} more accepted programs ({was.Count(b => b) + found.Length} of {Programs} total)");
    }
}
