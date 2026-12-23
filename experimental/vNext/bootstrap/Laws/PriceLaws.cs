using Puck.Compiler;

namespace Puck.Laws;

// Holds the estimates to `spec/prices.txt`.
public static class PriceLaws {
    // Verifies the Zen 2 timing baseline matches `spec/prices.txt` (0.1 ns resolution; 1 Steam Deck cycle is 2/7 ns), and compiles
    // `src/node`, `src/std`, and `worlds` twice in parallel to confirm deterministic machine code. A stored line that cannot be worked out any more fails, though
    // `puckc prices --keep` would keep it.
    public static void Board() {
        var stored = Prices.Lines(File.ReadAllLines(Path.Combine(Paths.Root, "spec", "prices.txt")));
        Dictionary<string, byte[]> Compiled() => new[] { "src/node", "src/std", "worlds" }.SelectMany(directory => new Session()
            .Compile(MappedModules.Sources(directory, "src/std"), true).Modules.Where(m => m.Value.Machine is not null)
            .Select(m => (Key: $"{directory} {m.Key}", m.Value.Machine!.Text))).DistinctBy(m => m.Key).ToDictionary(m => m.Key, m => m.Text);
        var board = Task.Run(() => Prices.Lines(Paths.Root, Compiler.X64.Zen2.Core));
        var codes = new[] { 0, 1 }.Select(_ => Task.Run(Compiled)).ToArray();
        Task.WaitAll([board, .. codes]);
        var (now, withdrawn) = board.Result;
        var wrong = now.Where(p => stored.GetValueOrDefault(p.Key) != p.Value).Select(p => $"{p.Key}: {p.Value}, spec/prices.txt has {stored.GetValueOrDefault(p.Key) ?? "no line"}")
            .Concat(stored.Keys.Where(k => !now.ContainsKey(k)).Select(k => $"{k}: spec/prices.txt has {stored[k]}, and {(withdrawn.TryGetValue(k, out var why) ? $"it can no longer be worked out: {why}" : "the board no line")}"))
            .Concat(codes[0].Result.Where(m => !codes[1].Result.TryGetValue(m.Key, out var other) || !other.AsSpan().SequenceEqual(m.Value))
                .Select(m => $"{m.Key}: its machine code differs from the same compile beside it")).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} lines differ:\n{string.Join("\n", wrong.Take(20))}");
        Console.WriteLine($"prices/board: {now.Count} Zen 2 baseline lines match spec/prices.txt; {codes[0].Result.Count} modules emit identical machine code in parallel");
    }
}

// Compares Zen 2 (Steam Deck) and Zen 4 (Steam Machine) timing models against cycle measurements in `spec/best.txt`
// using the `workload` blocks in `spec/best.puck`. Zen 2 models cold branch cases; Zen 4 models learned branches
// (`Core.Learned`). A number holds for the code that was timed and for its cases, which its row names: a row whose function has
// other code or other cases by now is listed as to be timed again and not compared. A row also has what the model said on the day it was timed. Its code is the
// same, so only the model can have moved, and over these rows its mean error may not be greater than on that day. A processor with fewer
// than `Fewest` rows left fails, or the law would pass once every row is stale.
public static class MeasuredLaws {
    /// <summary>Target core model, and the `spec/best.txt` columns of our cycles, of the code that took them and of what the model said of it.</summary>
    static readonly (Compiler.X64.Core Core, int Column, int Code, int Said)[] Cores = [(Compiler.X64.Zen2.Core, 3, 6, 8), (Compiler.X64.Zen4.Core.Learned(), 1, 5, 7)];

    /// <summary>With fewer rows of one processor the mean says which were timed last, and no longer how good the model is.</summary>
    /// <remarks>
    /// Drawn 20,000 times from the 81 rows of Zen 2 (their errors spread by 7.9 points around a mean of 9.3) and from the 42 of Zen 4 (8.7 around 7.7): the mean of 15 rows is more than
    /// half off the mean of all in 1 draw of 100 and in 3. Of 10 rows it is in 5 and in 11, and of 6 in 13 and in 25.
    /// </remarks>
    const int Fewest = 15;

    /// <summary>Maps a `spec/best.txt` row name to its `spec/best.puck` wrapper function (for example, `Angles.sincos_half` to `angles_sincos_half`).</summary>
    static string Wrapper(string row) => row.Replace('.', '_').ToLowerInvariant();

    /// <summary>The cycles of the model as a file has them.</summary>
    public static string Said(double cycles) => cycles.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    public static double Read(string cycles) => double.Parse(cycles, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The mean error of the model now, and on the day when each was timed, and why that fails if it is greater now. Each model number is as <see cref="Said"/> writes it, so a model that did not move is equal.</summary>
    public static (string Says, string? Wrong) Held(string of, IReadOnlyCollection<(string Name, double Measured, double Then, double Now)> timed) {
        if (timed.Count == 0) return ($"{of}: nothing left to compare", null);
        var (then, now) = (timed.Average(t => Math.Abs(t.Then / t.Measured - 1)), timed.Average(t => Math.Abs(t.Now / t.Measured - 1)));
        var says = $"{of}: mean error {100 * now:0.00}%, and {100 * then:0.00}% on the days they were timed; {timed.Count(t => Math.Abs(t.Now / t.Measured - 1) > 0.15)} of {timed.Count} more than 15% off";
        if (now < then - 1e-9) says += ". The model came nearer: whoever mended it writes what it says now in place of what it said, or this still allows the old error";
        if (now <= then + 1e-9) return (says, null);
        var worse = timed.OrderByDescending(t => Math.Abs(t.Now / t.Measured - 1) - Math.Abs(t.Then / t.Measured - 1)).Take(5).Select(t => $"{t.Name} measured {Said(t.Measured)}, {Said(t.Then)} then and {Said(t.Now)} now");
        return (says, $"{says}. The model moved away from what was measured, the most in {string.Join("; ", worse)}");
    }

    public static void Measured() {
        var rows = File.ReadAllLines(Path.Combine(Paths.Root, "spec", "best.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 9).ToList();
        var sources = Files.Find([Programs.Standard!]).Select(f => Files.Read(Paths.Root, f)).Append(Files.Read(Paths.Root, Path.Combine("spec", "best.puck"))).ToList();
        var made = new Session().Compile(sources, true);
        Assert.True(made.All.Count == 0, $"spec/best.puck does not compile:\n{string.Join("\n", made.All.Take(5))}");
        var best = made.Modules["Best"];
        var codes = best.Symbol!.Functions.Where(f => f.Exported).AsParallel().ToDictionary(f => f.Name, f => CodeListing.Identity(made.Modules, best, f.Name, Compiler.X64.Tier.Low), StringComparer.Ordinal);
        var wrong = new List<string>();
        foreach (var (core, column, timed, said) in Cores) {
            var priced = Usuals.Price(made.Modules, best, core, Compiler.X64.Tier.Low).ToDictionary(p => p.Function, StringComparer.Ordinal);
            string Code(string wrapper) => $"{codes[wrapper]}.{Puck.Formats.Digest.Of(System.Text.Encoding.UTF8.GetBytes(priced[wrapper].Block.Text))}"[..17];  // the code, and four digits of its cases
            foreach (var refused in priced.Values.Where(p => p.Refusal is not null)) wrong.Add($"{core.Name}: the cases of `{refused.Function}` are refused: {refused.Refusal}");
            var (held, missing, stale) = (new List<(string Name, double Measured, double Then, double Now)>(), new List<string>(), new List<(string Name, string Was, string Now)>());
            foreach (var p in rows) {
                if (!double.TryParse(p[column], System.Globalization.CultureInfo.InvariantCulture, out var measured)) continue;
                if (!priced.TryGetValue(Wrapper(p[0]), out var blocked) || blocked.Refusal is not null) {
                    missing.Add(p[0]);
                    continue;
                }
                if (Code(Wrapper(p[0])) is var now && p[timed] != now) {
                    stale.Add((p[0], p[timed], now));
                    continue;
                }
                var model = Said(blocked.Chained!() / 1000.0 * core.Gigahertz);
                if (p[said] == "-") {
                    wrong.Add($"{core.Name}: {p[0]} has the code and cases that were timed, and not what the model says of it: write {model} in its row");
                    continue;
                }
                held.Add((p[0], measured, Read(p[said]), Read(model)));
            }
            var (says, worse) = Held($"{core.Name}, {held.Count} of {held.Count + stale.Count} functions have the code and cases that were timed", held);
            if (worse is not null) wrong.Add(worse);
            if (held.Count < Fewest) {
                wrong.Add($"{core.Name}: {held.Count} rows have the code and cases that were timed, and fewer than {Fewest} say nothing of the model. Time these again, as the head of spec/best.txt says: {string.Join(", ", stale.Select(s => s.Name))}");
            }
            Console.WriteLine($"prices/measured: {says}; {missing.Count} rows without cases in spec/best.puck skipped");
            foreach (var e in held.OrderByDescending(e => Math.Abs(e.Now / e.Measured - 1))) {
                Console.WriteLine(System.FormattableString.Invariant($"  {e.Name,-28} measured {e.Measured,8:0.0}  model {e.Now,8:0.00}{(e.Now == e.Then ? "" : $", {Said(e.Then)} when it was timed")}  {100 * (e.Now / e.Measured - 1),+6:+0;-0;0}%"));
            }
            foreach (var (name, was, now) in stale) Console.WriteLine($"  {name,-28} to be timed again: its code and cases were {was} and are {now}, of which the model says {Said(priced[Wrapper(name)].Chained!() / 1000.0 * core.Gigahertz)}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
