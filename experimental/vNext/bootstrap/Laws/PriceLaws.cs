using Puck.Compiler;

namespace Puck.Laws;

// Holds the estimates to `spec/prices.txt`.
public static class PriceLaws {
    // Verifies the Zen 2 timing baseline matches `spec/prices.txt` (0.1 ns resolution; 1 Steam Deck cycle is 2/7 ns), and compiles
    // `src/node`, `src/std`, and `worlds` twice in parallel to confirm deterministic machine code.
    public static void Board() {
        var stored = Prices.Lines(File.ReadAllLines(Path.Combine(Paths.Root, "spec", "prices.txt")));
        Dictionary<string, byte[]> Compiled() => new[] { "src/node", "src/std", "worlds" }.SelectMany(directory => new Session()
            .Compile(MappedModules.Sources(directory, "src/std"), true).Modules.Where(m => m.Value.Machine is not null)
            .Select(m => (Key: $"{directory} {m.Key}", m.Value.Machine!.Text))).DistinctBy(m => m.Key).ToDictionary(m => m.Key, m => m.Text);
        var board = Task.Run(() => Prices.Lines(Paths.Root, Compiler.X64.Zen2.Core));
        var codes = new[] { 0, 1 }.Select(_ => Task.Run(Compiled)).ToArray();
        Task.WaitAll([board, .. codes]);
        var now = board.Result;
        var wrong = now.Where(p => stored.GetValueOrDefault(p.Key) != p.Value).Select(p => $"{p.Key}: {p.Value}, spec/prices.txt has {stored.GetValueOrDefault(p.Key) ?? "no line"}")
            .Concat(stored.Keys.Where(k => !now.ContainsKey(k)).Select(k => $"{k}: spec/prices.txt has {stored[k]}, and the board no line"))
            .Concat(codes[0].Result.Where(m => !codes[1].Result.TryGetValue(m.Key, out var other) || !other.AsSpan().SequenceEqual(m.Value))
                .Select(m => $"{m.Key}: its machine code differs from the same compile beside it")).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} lines differ:\n{string.Join("\n", wrong.Take(20))}");
        Console.WriteLine($"prices/board: {now.Count} Zen 2 baseline lines match spec/prices.txt; {codes[0].Result.Count} modules emit identical machine code in parallel");
    }
}

// Compares Zen 2 (Steam Deck) and Zen 4 (Steam Machine) timing models against cycle measurements in `spec/best.txt`
// using the `workload` blocks in `spec/best.puck`. Zen 2 models cold branch cases; Zen 4 models learned branches
// (`Core.Learned`). A number holds for the code that was timed, which its row names: a row whose function has other code by now
// is listed as to be timed again and not compared, and a processor with fewer than `Fewest` rows left fails. So does one
// whose mean error exceeds `Bar`, or that has more rows further than 15% off than `Bar` allows.
public static class MeasuredLaws {
    /// <summary>Target core model, the `spec/best.txt` columns of our cycles and of the code that took them, the greatest mean error, and how many may be more than 15% off.</summary>
    static readonly (Compiler.X64.Core Core, int Column, int Code, double Mean, int Beyond)[] Cores = [
        (Compiler.X64.Zen2.Core, 3, 6, Bar.Zen2Mean, Bar.Zen2Beyond), (Compiler.X64.Zen4.Core.Learned(), 1, 5, Bar.Zen4Mean, Bar.Zen4Beyond),
    ];

    /// <summary>With fewer rows the mean says which rows were timed last, and no longer how good the model is.</summary>
    /// <remarks>
    /// Drawn 20,000 times from the 81 rows of Zen 2 (their errors spread by 7.9 points around a mean of 9.3) and from the 42 of Zen 4 (8.7 around 7.7): the mean of 15 rows is more than
    /// half off the mean of all in 1 draw of 100 and in 3. Of 10 rows it is in 5 and in 11, and of 6 in 13 and in 25.
    /// </remarks>
    const int Fewest = 15;

    // Zen 2 stands just above what the model gives for the 18 rows whose code is as it was timed: a mean error of 5.85 %, and none
    // further off than 15 %. The mean is that of the `Fewest` rows furthest off, rounded up to 0.01 %, which the law prints: whichever rows
    // go stale, what is left stays below it, so only a change of the model fails here and has to say why. Zen 4 stands just above what the
    // model gives for all 42 rows, 8.38 %: it lets too little run side by side, and seven functions are faster than it says. Set both again from what the law prints when rows are timed again.
    static class Bar {
        public const double Zen2Mean = 0.0686, Zen4Mean = 0.0839;
        public const int Zen2Beyond = 0, Zen4Beyond = 7;
    }

    /// <summary>Maps a `spec/best.txt` row name to its `spec/best.puck` wrapper function (for example, `Angles.sincos_half` to `angles_sincos_half`).</summary>
    static string Wrapper(string row) => row.Replace('.', '_').ToLowerInvariant();

    public static void Measured() {
        var rows = File.ReadAllLines(Path.Combine(Paths.Root, "spec", "best.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 7).ToList();
        var sources = Files.Find([Programs.Standard!]).Select(f => Files.Read(Paths.Root, f)).Append(Files.Read(Paths.Root, Path.Combine("spec", "best.puck"))).ToList();
        var made = new Session().Compile(sources, true);
        Assert.True(made.All.Count == 0, $"spec/best.puck does not compile:\n{string.Join("\n", made.All.Take(5))}");
        var best = made.Modules["Best"];
        var codes = best.Symbol!.Functions.Where(f => f.Exported).AsParallel().ToDictionary(f => f.Name, f => CodeListing.Identity(made.Modules, best, f.Name, Compiler.X64.Tier.Low), StringComparer.Ordinal);
        var wrong = new List<string>();
        foreach (var (core, column, timed, bar, beyond) in Cores) {
            var priced = Usuals.Price(made.Modules, best, core, Compiler.X64.Tier.Low).ToDictionary(p => p.Function, StringComparer.Ordinal);
            foreach (var refused in priced.Values.Where(p => p.Refusal is not null)) wrong.Add($"{core.Name}: the cases of `{refused.Function}` are refused: {refused.Refusal}");
            var (errors, missing, stale) = (new List<(string Name, double Measured, double Model, double Error)>(), new List<string>(), new List<(string Name, string Was, string Now)>());
            foreach (var p in rows) {
                if (!double.TryParse(p[column], System.Globalization.CultureInfo.InvariantCulture, out var measured)) continue;
                if (!priced.TryGetValue(Wrapper(p[0]), out var blocked) || blocked.Refusal is not null) {
                    missing.Add(p[0]);
                    continue;
                }
                if (codes[Wrapper(p[0])] is var now && p[timed] != now) {
                    stale.Add((p[0], p[timed], now));
                    continue;
                }
                var model = blocked.Usual / 1000.0 * core.Gigahertz;
                errors.Add((p[0], measured, model, model / measured - 1));
            }
            var far = errors.Select(e => Math.Abs(e.Error)).OrderDescending().ToList();
            var (mean, off) = (far.DefaultIfEmpty().Average(), far.Count(e => e > 0.15));
            Console.WriteLine($"prices/measured: {core.Name}, {errors.Count} of {errors.Count + stale.Count} functions have the code that was timed: mean error {100 * mean:0.00}%, {off} more than 15% off (threshold {100 * bar:0.00}%, {beyond});"
                + $" the {Fewest} furthest off have {100 * far.Take(Fewest).DefaultIfEmpty().Average():0.00}%; {missing.Count} rows without cases in spec/best.puck skipped");
            if (stale.Count > 0) Console.WriteLine($"prices/measured: {core.Name}, to be timed again, since their code has changed: {string.Join(", ", stale.Select(s => s.Name))}");
            foreach (var e in errors.OrderByDescending(e => Math.Abs(e.Error))) {
                Console.WriteLine(System.FormattableString.Invariant($"  {e.Name,-28} measured {e.Measured,8:0.0}  model {e.Model,8:0.0}  {100 * e.Error,+6:+0;-0;0}%"));
            }
            foreach (var (name, was, now) in stale) Console.WriteLine($"  {name,-28} to be timed again: its code was {was} and is {now}");
            if (errors.Count < Fewest) wrong.Add($"{core.Name}: {errors.Count} rows have the code that was timed, and fewer than {Fewest} say nothing of the model. Time more of them again, as the head of spec/best.txt says");
            else if (mean > bar + 1e-9 || off > beyond) wrong.Add($"{core.Name}: mean error {100 * mean:0.00}% against a bar of {100 * bar:0.00}%, {off} more than 15% off against {beyond}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
