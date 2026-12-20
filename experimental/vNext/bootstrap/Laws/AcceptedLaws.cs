using System.Globalization;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// What a compiler once accepted, every later one accepts. Two thousand small programs from fixed seeds each promise what is true of them, and
/// seldom what the page proves; spec/accepted.txt has a bit for each that has been accepted. Change nothing in how they are made, or every bit
/// speaks of another program; where the language is spelled anew, only their text follows.
/// </summary>
public static class AcceptedLaws {
    const int Programs = 2000, Together = 100;
    static string Board => Path.Combine(Paths.Root, "spec", "accepted.txt");

    /// <summary>Code, and what it gives for what its names hold.</summary>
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

        /// <summary>A function in one line. What it says of its answer is true wherever it was looked at, and a little wider.</summary>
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

    /// <summary>Each program, and what is wrong with it.</summary>
    static (string Text, string? Wrong)[] Asked() {
        var made = Enumerable.Range(0, Programs).Select(n => (Text: new Maker(n).Function($"f{n}"), Wrong: (string?)null)).ToArray();
        Parallel.For(0, Programs / Together, part => {
            var at = part * Together;
            var head = $"module Accepted const few: [i32; 16] = [{string.Join(", ", Enumerable.Range(0, 16))}]\n";
            var found = new Session().Check([new Source("accepted.puck", head + string.Join('\n', made[at..(at + Together)].Select(m => m.Text)) + "\n")]).Diagnostics;
            Assert.True(found.Count < Diagnostics.Most, "more may be wrong than is told");
            foreach (var d in found) {
                var line = d.Source.Position(d.Span.Start).Line - 2;
                // A refusal of another kind is of a program that is no program.
                Assert.True(line >= 0 && d.Code[0] == 'R', $"{d}\n{(line < 0 ? "" : made[at + line].Text)}");
                made[at + line].Wrong = $"{d.Code} {d.Problem}";
            }
        });
        return made;
    }

    static bool[] Read() => !File.Exists(Board) ? new bool[Programs]
        : [.. File.ReadLines(Board).Where(l => !l.StartsWith('#')).SelectMany(l => l).SelectMany(c => Enumerable.Range(0, 4).Select(k => (Convert.ToInt32($"{c}", 16) >> k & 1) != 0))];

    public static void Kept() => Compare(false);
    /// <summary>Writes in what is newly accepted. What was accepted stays.</summary>
    public static void Keep() => Compare(true);

    static void Compare(bool keep) {
        var (was, now) = (Read(), Asked());
        Assert.Equal(Programs, was.Length, "spec/accepted.txt has a bit for each program");
        var lost = now.Index().Where(p => was[p.Index] && p.Item.Wrong is not null).ToArray();
        Assert.True(lost.Length == 0, $"{lost.Length} programs that were accepted are refused now: {string.Join('\n', lost.Take(5).Select(p => $"{p.Item.Wrong}\n  {p.Item.Text}"))}");
        var found = now.Index().Where(p => !was[p.Index] && p.Item.Wrong is null).ToArray();
        if (found.Length == 0) return;
        if (!keep) {
            Console.WriteLine($"front/accepted: {found.Length} programs more are accepted; who lands this keeps them with 'dotnet run --project bootstrap/Laws -c Release -- --keep'");
            return;
        }
        var bits = now.Select((p, k) => was[k] || p.Wrong is null).Chunk(4).Select(c => c.Select((b, k) => b ? 1 << k : 0).Sum().ToString("x")).Chunk(100).Select(l => string.Concat(l));
        File.WriteAllText(Board, $"# Which of the {Programs} programs of bootstrap/Laws/AcceptedLaws.cs have been accepted, four to a digit, the first lowest.\n{string.Join('\n', bits)}\n");
        Console.WriteLine($"{found.Length} programs more are kept, {was.Count(b => b) + found.Length} of {Programs} in all");
    }
}
