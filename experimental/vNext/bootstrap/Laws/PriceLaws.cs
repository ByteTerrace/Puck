using Puck.Compiler;

namespace Puck.Laws;

// Checks `puckc prices --keep` retention: lines omitted due to replay divergence keep their stored baseline entry;
// lines neither freshly estimated nor diverged are dropped. Also verifies `spec/prices.txt` round-trips cleanly.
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
        // Verify `spec/prices.txt` parses every entry and serializes identically.
        var file = Path.Combine(Paths.Root, "spec", "prices.txt");
        var lines = File.ReadAllLines(file);
        var read = Prices.Lines(lines);
        var priced = lines.Count(l => !l.StartsWith('#') && l.Trim().Length > 0);
        if (read.Count != priced) {
            wrong.Add($"{file} has {priced} entries but parsed {read.Count}");
        }
        var again = Prices.Kept(read, read, []);
        var width = again.Keys.Max(n => n.Length);
        var written = lines.Where(l => l.StartsWith('#')).Concat(again.Select(p => $"{p.Key.PadRight(width)}  {p.Value}"));
        if (!written.SequenceEqual(lines)) {
            var first = written.Zip(lines).FirstOrDefault(p => p.First != p.Second);
            wrong.Add($"{file} differs after round-trip, first at: {first.Second}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Console.WriteLine($"prices/keep: diverged entries keep stored values; {priced} baseline lines round-trip");
    }

    // Verifies the Zen 2 timing baseline matches `spec/prices.txt` (0.1 ns resolution; 1 Steam Deck cycle is 2/7 ns).
    // Runs estimation twice in parallel while a background task holds `Plants.DrawnAsWritten` to catch shared-state
    // leaks, and compiles `src/node`, `src/std`, and `worlds` twice in parallel to confirm deterministic machine code.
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
        Console.WriteLine($"prices/board: {now.Count} Zen 2 baseline lines match spec/prices.txt under concurrent fault injection; {codes[0].Result.Count} modules emit identical machine code in parallel");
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

// Verifies loop exit re-walking (`Cost.WalkAgain`): forcing every loop iteration to re-walk from loop start
// with cleared callee caches must match normal estimation for usual time, longest time, and per-line estimates.
public static class AgainLaws {
    public static void Again() {
        var made = new Session().Compile([.. Files.Find([Programs.Standard!]).Select(f => Files.Read(Paths.Root, f))], true);
        var wrong = new List<string>();
        foreach (var (module, function) in new[] { ("Sha256", "compress"), ("Views", "copy"), ("Sorts", "sort_by_key"), ("Primes", "is_prime"), ("Sha384", "update"), ("Bytes", "decode_hex") }) {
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
            if (lines.Count != linesAgain.Count || lines.Any(l => !linesAgain.TryGetValue(l.Key, out var v) || v != l.Value)) wrong.Add($"{module}.{function}: per-line estimates differ when walked again");
        }
        if (wrong.Count > 0) throw new InvalidOperationException(string.Join(" | ", wrong));
    }
}

// Verifies that `workload` timing reflects actual operand widths and branch predictability:
// narrow vs. ~58-bit quotients differ by divider throughput, and drawn boolean flags in `pick` pay
// branch-misprediction cost (30% on undecided `and` flags) rather than matching inlined constants.
public static class QuotientLaws {
    const string Module = """
        /// Divides and picks, for usual/widths.
        module Widths

        /// `a` divided by `b`.
        export fn quotient(a: u64, b: u64 in 1..) -> u64 { return a / b }

        workload narrow(a: u64 in 0..1024, b: u64 in 512..1024) { quotient(a = a, b = b) }

        workload wide(a: u64 in 1152921504606846976..2305843009213693952, b: u64 in 1..16) { quotient(a = a, b = b) }

        /// `a`, or more where it divides by 4, and by 3 or 5 as its flags say.
        export fn pick(a: u64, f: bool, g: bool) -> u64 {
          if a % 4 == 0 {
            var r = a
            if a % 3 == 0 and f { r = wrap(r + 1) }
            if a % 5 == 0 and g { r = wrap(r + 2) }
            return r
          }
          return a
        }

        workload drawn(a: u64, f: bool, g: bool) { pick(a = a, f = f, g = g) }

        workload written(a: u64) { pick(a = a, f = true, g = true) }
        """;

    public static void Widths() {
        var made = new Session().Compile([new Source("widths.puck", Module)], true);
        Assert.True(made.All.Count == 0, $"widths.puck does not compile:\n{string.Join("\n", made.All.Take(5))}");
        var wrong = new List<string>();
        var said = new List<string>();
        // Quotient width gap is ~57 bits: Zen 2 (Steam Deck) retires 2 bits/cycle and Zen 4 (Steam Machine) 8 bits/cycle.
        foreach (var (core, least) in new[] { (Compiler.X64.Zen2.Core, 24.0), (Compiler.X64.Zen4.Core, 6.0) }) {
            var priced = Usuals.Price(made.Modules, made.Modules["Widths"], core, Compiler.X64.Tier.Low).ToDictionary(p => p.Name ?? "", StringComparer.Ordinal);
            double Cycles(string block) => priced[block].Usual / 1000.0 * core.Gigahertz;
            var (narrow, wide, drawn, written) = (Cycles("narrow"), Cycles("wide"), Cycles("drawn"), Cycles("written"));
            said.Add(System.FormattableString.Invariant($"{core.Name} {narrow:0.0} and {wide:0.0} cycles, pick drawn {drawn:0.0} and written {written:0.0}"));
            if (wide - narrow < least) wrong.Add(System.FormattableString.Invariant($"{core.Name}: 58-bit quotient costs only {wide - narrow:0.0} cycles more than 1-2 bit quotient; expected at least {least:0}"));
            if (drawn < written - 0.5) wrong.Add(System.FormattableString.Invariant($"{core.Name}: drawn `pick` costs {drawn:0.0} cycles vs. {written:0.0} with inlined flags"));
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Console.WriteLine($"usual/widths: {string.Join(", ", said)}");
    }
}
