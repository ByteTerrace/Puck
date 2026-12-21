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
    // A model never prices the same code two ways. Laws run side by side, and one that plants a fault in the compiler (front/usual) once
    // reached the board beside it: a block's written `to = 64` priced as drawn, align_down's usual line 5.4 ns for 0.3. So the board is priced
    // twice side by side while a sibling flow holds that plant, and std, the node and the worlds are compiled twice side by side: the two
    // boards and every module's machine code must be the same.
    public static void Board() {
        var stored = Prices.Lines(File.ReadAllLines(Path.Combine(Paths.Root, "spec", "prices.txt")));
        using var set = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var planter = Task.Run(() => {
            Plants.Now = Plants.DrawnAsWritten;
            set.Set();
            done.Wait();
            Plants.Now = null;
        });
        set.Wait();
        Dictionary<string, byte[]> Compiled() => new[] { "src/node", "src/std", "worlds" }.SelectMany(directory => new Session()
            .Compile(MappedModules.Sources(directory, "src/std"), true).Modules.Where(m => m.Value.Machine is not null)
            .Select(m => (Key: $"{directory} {m.Key}", m.Value.Machine!.Text))).DistinctBy(m => m.Key).ToDictionary(m => m.Key, m => m.Text);
        var (boards, codes) = (new[] { 0, 1 }.Select(_ => Task.Run(() => Prices.Lines(Paths.Root, Compiler.X64.Zen2.Core))).ToArray(),
            new[] { 0, 1 }.Select(_ => Task.Run(Compiled)).ToArray());
        try {
            Task.WaitAll([.. boards, .. codes]);
        } finally {
            done.Set();
            planter.Wait();
        }
        var (now, again) = (boards[0].Result, boards[1].Result);
        var wrong = now.Where(p => stored.GetValueOrDefault(p.Key) != p.Value).Select(p => $"{p.Key}: {p.Value}, spec/prices.txt has {stored.GetValueOrDefault(p.Key) ?? "no line"}")
            .Concat(stored.Keys.Where(k => !now.ContainsKey(k)).Select(k => $"{k}: spec/prices.txt has {stored[k]}, and the board no line"))
            .Concat(now.Where(p => again.GetValueOrDefault(p.Key) != p.Value).Select(p => $"{p.Key}: {p.Value} once and {again.GetValueOrDefault(p.Key) ?? "no line"} beside it"))
            .Concat(codes[0].Result.Where(m => !codes[1].Result.TryGetValue(m.Key, out var other) || !other.AsSpan().SequenceEqual(m.Value))
                .Select(m => $"{m.Key}: its machine code differs from the same compile beside it")).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} lines differ:\n{string.Join("\n", wrong.Take(20))}");
        Console.WriteLine($"prices/board: the {now.Count} lines that the Zen 2 core prices are those of spec/prices.txt, twice side by side under a plant"
            + $" held beside them, and {codes[0].Result.Count} modules compile to the same machine code twice side by side");
    }
}
