using System.Diagnostics;
using System.Globalization;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A world of 4 MiB in the real node, beside its window.</summary>
public static class SaveLargeLaws {
    /// <summary>
    /// The slice beside 64 pieces of ground of 64 KiB each, 4 MiB in all; each tick changes 16 words of each piece, so that no two ticks have one arena. A tick's state
    /// holds no arrays yet, so a piece is structs in structs.
    /// </summary>
    static Compiled Large() {
        static string All(int n, Func<int, string> f, string between = " ") => string.Join(between, Enumerable.Range(0, n).Select(f));
        var row = $"Row({All(16, i => $"a{i} = 0", ", ")})";
        var strip = $"Strip({All(16, i => $"r{i} = {row}", ", ")})";
        var land = $"Land({All(16, i => $"s{i} = {strip}", ", ")})";
        var ground = $"module ground\nstruct Row {{ {All(16, i => $"a{i}: u64")} }}\nstruct Strip {{ {All(16, i => $"r{i}: Row")} }}\nstruct Land {{ {All(16, i => $"s{i}: Strip")} }}\n"
            + $"state {{\n  turn: u64 = 0\n  low: Land = {land}\n  high: Land = {land}\n}}\ntick {{\n  turn = wrap(turn + 1)\n{string.Concat(Enumerable.Range(0, 16).Select(i => $"  {(i % 2 == 0 ? "low" : "high")}.s{i}.r{15 - i}.a{i} = wrap({(i % 2 == 0 ? "low" : "high")}.s{i}.r{15 - i}.a{i} + turn)\n"))}}}\n";
        var text = Slices.Text;
        foreach (var (from, to) in new[] {
            ("  shape(steer = pad)\n", "  shape(steer = pad)\n" + string.Concat(Enumerable.Range(0, 64).Select(i => $"  ground{i}: ground()\n"))),
            ("cpu 64 KiB", "cpu 48 MiB"), ("tick 20 us @ deck", "tick 4 ms @ deck"),
        }) {
            Assert.Equal(2, text.Split(from).Length, $"the slice has '{from}' once");
            text = text.Replace(from, to, StringComparison.Ordinal);
        }
        var c = new Session().Compile([new Source("slice.puck", text), new Source("ground.puck", ground)], true);
        Assert.True(c.Succeeded, $"the large world composes:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }

    /// <summary>The node, which says what each tick, copy and save took, and saves as often as asked.</summary>
    static Compiled Told(ulong every) => new Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => {
        if (!s.Path.EndsWith("scheduler.puck", StringComparison.Ordinal)) {
            return s;
        }
        var text = s.Text;
        foreach (var (from, to) in new[] {
            ("const save_every: u64 = 60000000000\n", $"const save_every: u64 = {every}\n"),
            ("    advance(host, &node, &w)\n  }\n", "    let begun = host.now_ns()\n    advance(host, &node, &w)\n    told(host, \"tick \", sat(begun - next), sat(host.now_ns() - begun))\n  }\n"),
            ("  copied(host, &node, &node.worlds[min(pick, worlds_most - 1)], min(pick, worlds_most - 1), now)\n",
                "  let begun = host.now_ns()\n  copied(host, &node, &node.worlds[min(pick, worlds_most - 1)], min(pick, worlds_most - 1), now)\n  told(host, \"copy \", 0, sat(host.now_ns() - begun))\n"),
            ("      node.saver.answer = host.save(", "      let begun = host.now_ns()\n      node.saver.answer = host.save("),
            ("      // The tick thread took the word back if the save was dropped.\n", "      told(host, \"save \", u64(node.saver.answer), sat(host.now_ns() - begun))\n"),
            ("fn saves() -> ptr {", "fn told(host: Host, what: ptr, a: u64, b: u64) {\n  let line = stack(128)\n  var at = add_number(line, add_text(line, 0, what), a)\n  at = add_number(line, add_text(line, at, \" \"), b)\n  host.log(line, min(at, 127))\n}\n\nfn saves() -> ptr {"),
        }) {
            Assert.Equal(2, text.Split(from).Length, $"the scheduler has '{from}' once");
            text = text.Replace(from, to, StringComparison.Ordinal);
        }
        return new Source(s.Path, text);
    })], true);

    /// <summary>
    /// What saves cost a world of 4 MiB that draws: the real stub and node in a window, with a save each 300 ms and with none, in turn. How late each tick
    /// begins and how long it takes, how much later one is that follows a copy, what a save takes from end to end, what the frames report, and what an hour
    /// at one save a minute writes. A record of the machine.
    /// </summary>
    [Law("measure/save-large", Slow = true, Most = 256, Keeps = 128, Within = 300)]   // two nodes and a large world compiled, and the window's own
    public static void SaveLarge() {
        var large = Large();
        var (with, without) = (Told(300_000_000), Told(3_600_000_000_000));
        foreach (var node in new[] { with, without }) {
            Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        }
        Console.WriteLine($"save-large: the arena is {large.Worlds.Single().Plan.ArenaSize} bytes");
        for (var round = 0; round < 2; round++) {
            foreach (var (name, node) in new[] { ("saved", with), ("not saved", without) }) {
                using var desk = WinDesk.Slice(large, node);
                string[] Reports() => [.. desk.Log.Where(l => l.StartsWith("frames: ", StringComparison.Ordinal))];
                desk.Wait(() => Reports().Length >= 1, 30_000);                   // the first has the start in it
                var (from, wrote, cpu, watch) = (desk.Log.Length, desk.Written, desk.Cpu, Stopwatch.StartNew());
                desk.Wait(() => Reports().Length >= 4, 60_000);
                var (log, seconds) = (desk.Log[from..], watch.Elapsed.TotalSeconds);
                var (bytes, used) = (desk.Written - wrote, (desk.Cpu - cpu).TotalSeconds);
                var log0 = desk.Log;
                desk.Close();
                Assert.True(log.Any(l => l.StartsWith("tick ", StringComparison.Ordinal)), $"it ticks; the log: {string.Join(" | ", log0.Take(12))}");
                double[] Of(string what, int i) => [.. log.Where(l => l.StartsWith(what, StringComparison.Ordinal)).Select(l => double.Parse(l.Split(' ')[i], CultureInfo.InvariantCulture) / 1000)];
                var after = new List<double>();
                var copied = false;
                foreach (var l in log) {
                    copied |= l.StartsWith("copy ", StringComparison.Ordinal);
                    if (copied && l.StartsWith("tick ", StringComparison.Ordinal)) {
                        after.Add(double.Parse(l.Split(' ')[1], CultureInfo.InvariantCulture) / 1000);
                        copied = false;
                    }
                }
                Console.WriteLine($"save-large, {name}: {seconds:0.0} s, {bytes / 1048576.0:0.0} MiB written, {used / seconds * 100:0} % of a processor");
                Console.WriteLine($"save-large, {name}: a tick begins late by {Spread(Of("tick ", 1))}; it takes {Spread(Of("tick ", 2))}");
                if (Of("copy ", 2) is { Length: > 0 } copies) {
                    Console.WriteLine($"save-large, {name}: the copy {Spread(copies)}; the tick after one begins late by {Spread(after)}; a save end to end {Spread(Of("save ", 2))}, {log.Count(l => l.StartsWith("save ", StringComparison.Ordinal) && !l.StartsWith("save 0 ", StringComparison.Ordinal))} failed");
                }
                foreach (var l in Reports().Skip(1)) {
                    Console.WriteLine($"save-large, {name}: {l[..Math.Min(l.Length, 420)]}");
                }
            }
        }
    }

    static string Spread(IEnumerable<double> us) {
        var s = us.Order().ToArray();
        return s.Length == 0 ? "nothing" : $"{s[s.Length / 2]:0} us (p99 {s[Math.Min(s.Length - 1, s.Length * 99 / 100)]:0}, longest {s[^1]:0}, of {s.Length})";
    }
}
