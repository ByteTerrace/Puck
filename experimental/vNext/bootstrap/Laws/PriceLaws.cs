using Puck.Compiler;

namespace Puck.Laws;

// prices/keep: `puckc prices --keep` writes every line the board shows. A line withdrawn because its replay parts from the run keeps the
// stored board's line; only a line that is neither priced nor withdrawn goes. The stored board reads back into all of its own lines.
public static class PriceLaws {
    public static void Keep() {
        var wrong = new List<string>();
        Dictionary<string, string> Of(params (string, string)[] lines) => lines.ToDictionary(l => l.Item1, l => l.Item2, StringComparer.Ordinal);
        var now = Of(("A", "1.0  1.0"), ("B by the worlds", "2.0  2.0  0.50 a tick"));
        var stored = Of(("A", "0.9  0.9"), ("C by the worlds", "3.0  3.0  0.20 a tick, 0.7 with `to` written in"), ("D", "4.0  4.0"));
        var kept = Prices.Kept(now, stored, ["C by the worlds", "E by the worlds"]);
        var meant = Of(("A", "1.0  1.0"), ("B by the worlds", "2.0  2.0  0.50 a tick"), ("C by the worlds", "3.0  3.0  0.20 a tick, 0.7 with `to` written in"));
        if (!kept.OrderBy(p => p.Key).SequenceEqual(meant.OrderBy(p => p.Key))) {
            wrong.Add($"kept {string.Join("; ", kept.Select(p => $"{p.Key}: {p.Value}"))}, not {string.Join("; ", meant.Select(p => $"{p.Key}: {p.Value}"))}");
        }
        // The board on disk: each line reads back, and the lines kept from it alone write it again as it is.
        var file = Path.Combine(Paths.Root, "spec", "prices.txt");
        var lines = File.ReadAllLines(file);
        var read = Prices.Lines(lines);
        var priced = lines.Count(l => !l.StartsWith('#') && l.Trim().Length > 0);
        if (read.Count != priced) {
            wrong.Add($"{file} has {priced} lines and reads back as {read.Count}");
        }
        var again = Prices.Kept(read, read, []);
        var width = again.Keys.Max(n => n.Length);
        var written = lines.Where(l => l.StartsWith('#')).Concat(again.Select(p => $"{p.Key.PadRight(width)}  {p.Value}"));
        if (!written.SequenceEqual(lines)) {
            var first = written.Zip(lines).FirstOrDefault(p => p.First != p.Second);
            wrong.Add($"{file} written again differs, first at: {first.Second}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Console.WriteLine($"prices/keep: a withdrawn line keeps its stored line, and the {priced} lines of the board read back and write again as they are");
    }

    // prices/board: the board that the Zen 2 core prices is spec/prices.txt, line for line, as the landing kept it. A line gives tenths of a
    // nanosecond and the Deck's cycle is 2/7 of one, so a change to the pipeline or to the core's widths, buffers, rows or clock that moves a
    // call by a cycle shows here; a change to the code made shows here too, until the landing keeps the board again.
    public static void Board() {
        var stored = Prices.Lines(File.ReadAllLines(Path.Combine(Paths.Root, "spec", "prices.txt")));
        var now = Prices.Lines(Paths.Root, Compiler.X64.Zen2.Core);
        var wrong = now.Where(p => stored.GetValueOrDefault(p.Key) != p.Value).Select(p => $"{p.Key}: {p.Value}, spec/prices.txt has {stored.GetValueOrDefault(p.Key) ?? "no line"}")
            .Concat(stored.Keys.Where(k => !now.ContainsKey(k)).Select(k => $"{k}: spec/prices.txt has {stored[k]}, and the board no line")).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} lines differ:\n{string.Join("\n", wrong.Take(20))}");
        Console.WriteLine($"prices/board: the {now.Count} lines that the Zen 2 core prices are those of spec/prices.txt");
    }
}
