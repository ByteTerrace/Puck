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
// (`Core.Learned`). Fails if mean absolute error exceeds or the count within 15% falls below `Bar`.
public static class MeasuredLaws {
    /// <summary>Target core model, `spec/best.txt` column index, maximum mean error, and minimum count within 15%.</summary>
    static readonly (Compiler.X64.Core Core, int Column, double Mean, int Within)[] Cores = [
        (Compiler.X64.Zen2.Core, 3, Bar.Zen2Mean, Bar.Zen2Within), (Compiler.X64.Zen4.Core.Learned(), 1, Bar.Zen4Mean, Bar.Zen4Within),
    ];

    // The limits stand just above what the model gives against spec/best.txt today: a mean error of 9.27 % on Zen 2 with
    // 69 of 81 functions within 15 %, and 7.81 % on Zen 4 with 34 of 42. Each mean is rounded up to 0.01 %, and each count is
    // the one measured, so a change of the model that makes an estimate worse fails here and has to say why.
    static class Bar {
        public const double Zen2Mean = 0.0928, Zen4Mean = 0.0782;
        public const int Zen2Within = 69, Zen4Within = 34;
    }

    /// <summary>Maps a `spec/best.txt` row name to its `spec/best.puck` wrapper function (for example, `Angles.sincos_half` to `angles_sincos_half`).</summary>
    static string Wrapper(string row) => row.Replace('.', '_').ToLowerInvariant();

    public static void Measured() {
        var rows = File.ReadAllLines(Path.Combine(Paths.Root, "spec", "best.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 5).ToList();
        var sources = Files.Find([Programs.Standard!]).Select(f => Files.Read(Paths.Root, f)).Append(Files.Read(Paths.Root, Path.Combine("spec", "best.puck"))).ToList();
        var made = new Session().Compile(sources, true);
        Assert.True(made.All.Count == 0, $"spec/best.puck does not compile:\n{string.Join("\n", made.All.Take(5))}");
        var best = made.Modules["Best"];
        var wrong = new List<string>();
        foreach (var (core, column, bar, within) in Cores) {
            var priced = Usuals.Price(made.Modules, best, core, Compiler.X64.Tier.Low).ToDictionary(p => p.Function, StringComparer.Ordinal);
            foreach (var refused in priced.Values.Where(p => p.Refusal is not null)) wrong.Add($"{core.Name}: the cases of `{refused.Function}` are refused: {refused.Refusal}");
            var (errors, missing) = (new List<(string Name, double Measured, double Model, double Error)>(), new List<string>());
            foreach (var p in rows) {
                if (!double.TryParse(p[column], System.Globalization.CultureInfo.InvariantCulture, out var measured)) continue;
                if (!priced.TryGetValue(Wrapper(p[0]), out var blocked) || blocked.Refusal is not null) {
                    missing.Add(p[0]);
                    continue;
                }
                var model = blocked.Usual / 1000.0 * core.Gigahertz;
                errors.Add((p[0], measured, model, model / measured - 1));
            }
            var (mean, near) = (errors.Average(e => Math.Abs(e.Error)), errors.Count(e => Math.Abs(e.Error) <= 0.15));
            Console.WriteLine($"prices/measured: {core.Name}, {errors.Count} functions: mean error {100 * mean:0.00}%, {near} within 15% (threshold {100 * bar:0.00}%, {within});"
                + $" {missing.Count} rows without cases in spec/best.puck skipped");
            foreach (var e in errors.OrderByDescending(e => Math.Abs(e.Error))) {
                Console.WriteLine(System.FormattableString.Invariant($"  {e.Name,-28} measured {e.Measured,8:0.0}  model {e.Model,8:0.0}  {100 * e.Error,+6:+0;-0;0}%"));
            }
            if (mean > bar + 1e-9 || near < within) wrong.Add($"{core.Name}: mean error {100 * mean:0.0}% against a bar of {100 * bar:0.0}%, {near} within 15% against {within}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
