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
    static Compiled Told(ulong every) => Node([
            ("const save_every: u64 = 60000000000\n", $"const save_every: u64 = {every}\n"),
            ("    advance(host, &node, &w)\n  }\n", "    let begun = host.now_ns()\n    advance(host, &node, &w)\n    told(host, \"tick \", sat(begun - next), sat(host.now_ns() - begun))\n  }\n"),
            ("  copied(host, &node, &node.worlds[min(pick, worlds_most - 1)], min(pick, worlds_most - 1), now)\n",
                "  let begun = host.now_ns()\n  copied(host, &node, &node.worlds[min(pick, worlds_most - 1)], min(pick, worlds_most - 1), now)\n  told(host, \"copy \", 0, sat(host.now_ns() - begun))\n"),
            ("      node.saver.answer = host.save(", "      let begun = host.now_ns()\n      node.saver.answer = host.save("),
            ("      // The tick thread took the word back if the save was dropped.\n", "      told(host, \"save \", u64(node.saver.answer), sat(host.now_ns() - begun))\n"),
            ("fn saves() -> ptr {", "fn told(host: Host, what: ptr, a: u64, b: u64) {\n  let line = stack(128)\n  var at = add_number(line, add_text(line, 0, what), a)\n  at = add_number(line, add_text(line, at, \" \"), b)\n  host.log(line, min(at, 127))\n}\n\nfn saves() -> ptr {"),
        ]);

    /// <summary>The node, its scheduler edited in these places.</summary>
    static Compiled Node((string From, string To)[] edits) => new Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => {
        if (!s.Path.EndsWith("scheduler.puck", StringComparison.Ordinal)) {
            return s;
        }
        var text = s.Text;
        foreach (var (from, to) in edits) {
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

    static readonly string[] Parts = ["sealing the input", "present, before", "previous", "input", "the rule", "the state hash", "the chain", "present, after"];

    /// <summary>
    /// Where a tick goes, in the real node beside its window: each part of compute by the clock, and how late the thread is when its wait ends and when the tick
    /// begins. The slice and the world of 4 MiB.
    /// </summary>
    [Law("measure/tick-parts", Slow = true, Most = 256, Keeps = 128, Within = 200)]
    public static void TickParts() {
        static string Mark(int i) => $"  store(u64, parts + {i * 8}, host.now_ns())\n";
        (string, string)[] edits = [
            ("fn compute(w: &World, g: &Generation, t: u64, input: ptr, length: u64, applied: bool, flags: u32) {\n", "fn compute(host: Host, w: &World, g: &Generation, t: u64, input: ptr, length: u64, applied: bool, flags: u32) {\n  let parts = stack(80)\n" + Mark(1)),
            ("  compute(&w, &w.generations[running], t, out, length, true, 1)\n", "  compute(host, &w, &w.generations[running], t, out, length, true, 1)\n"),
            ("    compute(&w, &a, t, out, length, false, 1)\n", "    compute(host, &w, &a, t, out, length, false, 1)\n"),
            ("  compute(&w, &b, t, out, length, true, if same then 1 else 0)\n", "  compute(host, &w, &b, t, out, length, true, if same then 1 else 0)\n"),
            ("  Plans.previous(p, base)\n  if applied {", Mark(2) + "  Plans.previous(p, base)\n" + Mark(3) + "  if applied {"),
            ("  Plans.advance(p, t)\n  hash_state(&w, &g, t, address(w.hash))\n  chain_next(&w, &g, t, input, length)\n",
                Mark(4) + "  Plans.advance(p, t)\n" + Mark(5) + "  hash_state(&w, &g, t, address(w.hash))\n" + Mark(6) + "  chain_next(&w, &g, t, input, length)\n" + Mark(7)),
            ("  mark(&w.marks[t & 63], &w, t)\n  w.tick = t\n}\n", "  mark(&w.marks[t & 63], &w, t)\n  w.tick = t\n" + Mark(8) + """
                  store(u64, parts, w.told)
                  let line = stack(256)
                  var at = add_text(line, 0, "parts")
                  for i in 0..8 { at = add_number(line, add_text(line, at, " "), sat(load(u64, parts + u64(i) * 8 + 8) - load(u64, parts + u64(i) * 8))) }
                  host.log(line, min(at, 255))
                }

                """.ReplaceLineEndings("\n")),
            ("    advance(host, &node, &w)\n  }\n", "    w.told = host.now_ns()\n    let begun = w.told\n    advance(host, &node, &w)\n    told(host, \"late \", sat(now - next), sat(begun - next))\n  }\n"),
            ("struct World {\n", "struct World {\n  told: u64\n"),
            ("fn saves() -> ptr {", "fn told(host: Host, what: ptr, a: u64, b: u64) {\n  let line = stack(128)\n  var at = add_number(line, add_text(line, 0, what), a)\n  at = add_number(line, add_text(line, at, \" \"), b)\n  host.log(line, min(at, 127))\n}\n\nfn saves() -> ptr {"),
        ];
        var node = Node(edits);
        var fresh = Node([.. edits, ("if next > now { let woken = host.wait(address(node.bell), rung, if next == never then never else wrap(next - now)) }",
            "let late = host.now_ns()\n    if next > late { let woken = host.wait(address(node.bell), rung, if next == never then never else wrap(next - late)) }")]);
        Assert.True(node.Succeeded && fresh.Succeeded, string.Join("\n", node.Diagnostics.Concat(fresh.Diagnostics)));
        var large = Large();
        Rule(large.Modules["ground"].Pir!);
        foreach (var (name, world, run) in new[] { ("the slice", Slices.First, node), ("4 MiB", large, node), ("the slice, the clock read before the wait", Slices.First, fresh), ("4 MiB, the clock read before the wait", large, fresh) }) {
            using var desk = WinDesk.Slice(world, run);
            int Reports() => desk.Log.Count(l => l.StartsWith("frames: ", StringComparison.Ordinal));
            desk.Wait(() => Reports() >= 1, 30_000);
            var from = desk.Log.Length;
            desk.Wait(() => Reports() >= 4, 60_000);
            var log = desk.Log[from..];
            desk.Close();
            double[][] Of(string what) => [.. log.Where(l => l.StartsWith(what, StringComparison.Ordinal)).Select(l => l.Split(' ').Skip(1).Select(x => double.Parse(x, CultureInfo.InvariantCulture) / 1000).ToArray())];
            var parts = Of("parts ");
            Assert.True(parts.Length > 100, $"it ticks; the log: {string.Join(" | ", desk.Log.Take(12))}");
            Console.WriteLine($"tick-parts, {name}: in all {Spread(parts.Select(p => p.Sum()))}");
            for (var i = 0; i < Parts.Length; i++) {
                Console.WriteLine($"tick-parts, {name}: {Parts[i]} {Spread(parts.Select(p => p[i]))}");
            }
            var late = Of("late ");
            Console.WriteLine($"tick-parts, {name}: the wait ends late by {Spread(late.Select(l => l[0]))}; the tick begins late by {Spread(late.Select(l => l[1]))}");
        }
    }

    /// <summary>What the rule of one piece of ground stores, and what it takes as compiled and without the stores that put back what was loaded from the same place.</summary>
    static unsafe void Rule(Pir.Module ground) {
        var tick = ground.Functions.Single(f => f.Name == "tick");
        var loaded = tick.Body.Body.OfType<Pir.Load>().ToDictionary(l => l.Result.Name, l => (l.Address.Name, l.Offset));
        bool Back(Pir.Instr i) => i is Pir.Store s && loaded.TryGetValue(s.Stored.Name, out var from) && from == (s.Address.Name, s.Offset);
        var fewer = Optimizer.Clean(tick with { Body = tick.Body with { Body = tick.Body.Body.Where(i => !Back(i)).ToArray() } });
        var blocks = fewer.Body.Body.OfType<Pir.Store>().Select(s => s.Offset / 4096).Distinct().Count();
        Console.WriteLine($"tick-parts, 4 MiB: a piece's rule stores {tick.Body.Body.Count(i => i is Pir.Store)} words, {tick.Body.Body.Count(Back)} of them what it loaded from there; the others lie in {blocks} of its 16 or 17 blocks");
        var state = new byte[64 * 65 * 1024 + 64];
        fixed (byte* at = state) {
            var self = ((nint)at + 63) & ~63;
            foreach (var (name, f) in new[] { ("as compiled", tick), ("without those", fewer), ("as compiled", tick), ("without those", fewer) }) {
                using var native = Native.Enter([ground with { Functions = new[] { f } }], ["tick"]);
                var run = (delegate* unmanaged<nint, nint, void>)native.Entry("tick");
                var us = Enumerable.Range(0, 400).Select(_ => {
                    var began = Stopwatch.GetTimestamp();
                    for (var i = 0; i < 64; i++) {
                        run(self + i * 65 * 1024, 0);
                    }
                    return Stopwatch.GetElapsedTime(began).TotalMicroseconds;
                }).ToArray();
                Console.WriteLine($"tick-parts, 4 MiB: the rule of all 64 pieces in a loop, {name}: {Spread(us)}");
            }
        }
    }

    static string Spread(IEnumerable<double> us) {
        var s = us.Order().ToArray();
        return s.Length == 0 ? "nothing" : $"{s[s.Length / 2]:0.0} us (p99 {s[Math.Min(s.Length - 1, s.Length * 99 / 100)]:0.0}, longest {s[^1]:0.0}, of {s.Length})";
    }
}
