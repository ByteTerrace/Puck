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

// prices/measured: the model against the machines. spec/best.txt holds the cycles that ours took on the Steam Deck (Zen 2) and the Steam
// Machine (Zen 4), measured; each core prices the board, and each function that both give is compared, its error printed. A change to the
// model may move any one of them, but the mean error and the count within 15% may not fall below the bar each core held when the law was
// written. The bar holds the model to its machines; it does not make the measured set the goal.
public static class MeasuredLaws {
    /// <summary>Each core, the column of spec/best.txt that its machine measured, and the bar: the mean error and the count within 15%.</summary>
    static readonly (Compiler.X64.Core Core, int Column, double Mean, int Within)[] Cores = [
        (Compiler.X64.Zen2.Core, 3, Bar.Zen2Mean, Bar.Zen2Within), (Compiler.X64.Zen4.Core, 1, Bar.Zen4Mean, Bar.Zen4Within),
    ];

    // The bar each core held when the law was written: the model priced from every slot of a dispatch group, with the Deck's reach of 7 for a
    // free reload, on spec/best.txt's numbers of 2026-12-20, each mean rounded up to a hundredth of a percent. From one slot and a reach of 8 the
    // model had 19.15% and 50 on Zen 2, 12.65% and 26 on Zen 4, but one slot priced Rotations.turn 6 cycles apart by where it began, and the
    // Deck's probes of steam-one moved the other way than its hardware.
    static class Bar {
        public const double Zen2Mean = 0.1894, Zen4Mean = 0.1271;
        public const int Zen2Within = 47, Zen4Within = 25;
    }

    public static void Measured() {
        var rows = File.ReadAllLines(Path.Combine(Paths.Root, "spec", "best.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 5).ToList();
        var wrong = new List<string>();
        foreach (var (core, column, bar, within) in Cores) {
            var board = Prices.Lines(Paths.Root, core);
            var errors = new List<(string Name, double Measured, double Model, double Error)>();
            foreach (var p in rows) {
                if (!double.TryParse(p[column], System.Globalization.CultureInfo.InvariantCulture, out var measured)) continue;
                var line = board.Keys.Where(k => k == p[0] || k.StartsWith(p[0] + " for ", StringComparison.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault();
                if (line is null || board[line].Contains(" each", StringComparison.Ordinal) || board[line].Contains(" a turn", StringComparison.Ordinal)) continue;
                var ns = double.Parse(board[line].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0], System.Globalization.CultureInfo.InvariantCulture);
                var model = ns * core.Gigahertz;
                errors.Add((p[0], measured, model, model / measured - 1));
            }
            var (mean, near) = (errors.Average(e => Math.Abs(e.Error)), errors.Count(e => Math.Abs(e.Error) <= 0.15));
            Console.WriteLine($"prices/measured: {core.Name}, {errors.Count} functions: mean error {100 * mean:0.00}%, {near} within 15% (bar {100 * bar:0.00}%, {within})");
            foreach (var e in errors.OrderByDescending(e => Math.Abs(e.Error))) {
                Console.WriteLine(System.FormattableString.Invariant($"  {e.Name,-28} measured {e.Measured,8:0.0}  model {e.Model,8:0.0}  {100 * e.Error,+6:+0;-0;0}%"));
            }
            if (mean > bar + 1e-9 || near < within) wrong.Add($"{core.Name}: mean error {100 * mean:0.0}% against a bar of {100 * bar:0.0}%, {near} within 15% against {within}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}

// prices/again: a turn of a loop that is known not to be its last drops its ways out uncopied, and if such a turn ends the loop after all the
// loop is walked again from where it began, with the calls it priced forgotten. Walked again every time, loops in std price as walked once, at
// both ends of the usual and the longest and on every line.
public static class AgainLaws {
    public static void Again() {
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(Paths.Root, f))], true);
        var wrong = new List<string>();
        foreach (var (module, function) in new[] { ("Sha256", "compress"), ("Views", "copy"), ("Sorts", "by_key"), ("Primes", "is_prime"), ("Sha384", "update"), ("Bytes", "unhex") }) {
            if (!made.Modules.TryGetValue(module, out var m) || m.Machine is not { } code) {
                wrong.Add($"{module}.{function} is not in std");
                continue;
            }
            Cost Of(bool again) {
                Cost Callee(ModuleProduct x) => new(x.Machine!, Compiler.X64.Zen2.Core) { WalkAgain = again, Others = e => made.Modules.TryGetValue(e.Library, out var y) ? Callee(y) : null };
                return new(code, Compiler.X64.Zen2.Core) { WalkAgain = again, Others = e => made.Modules.TryGetValue(e.Library, out var y) ? Callee(y) : null };
            }
            foreach (var longest in new[] { false, true }) {
                var (once, again) = (Of(false).Time(function, longest), Of(true).Time(function, longest));
                if (once != again) wrong.Add($"{module}.{function} {(longest ? "longest" : "usual")}: {once} ps walked once, {again} walked again");
            }
            var (lines, linesAgain) = (Of(false).Lines(function), Of(true).Lines(function));
            if (lines.Count != linesAgain.Count || lines.Any(l => !linesAgain.TryGetValue(l.Key, out var v) || v != l.Value)) wrong.Add($"{module}.{function}: its lines differ walked again");
        }
        if (wrong.Count > 0) throw new InvalidOperationException(string.Join(" | ", wrong));
    }
}
