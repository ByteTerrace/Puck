using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Check examples in the node and host stub source sets against their assertions in bounded PIR and native x86-64.
// Skip the native run if interpretation throws.
public static class ExampleLaws {
    const long Most = 100_000_000;

    // Effectful arguments referenced multiple times by lowering; p counts evaluations.
    const string Once = """
        raw module Once
        fn clamped(p: ptr) -> i64 {
          let zero: fixed64x4 = (0, 0, 0, 0)
          let v = clamp(zero, fixed64(atomic_add(u32, p, 1)), 140737488355327.99998) + clamp((9, 9, 9, 9), 0, max(0, fixed64(atomic_add(u32, p, 1))))
          return round(v.x) * 1000 + round(v.y) * 100 + round(v.z) * 10 + round(v.w)
        }
        example {
          let p = stack(16)
          clamped(p = p) == 1111
          load(u32, p) == 2
        }
        fn least(p: ptr) -> i64 {
          let v = min((9, 9, 9, 9), fixed64(atomic_add(u32, p, 1))) + max((0, 0, 0, 0), fixed64(atomic_add(u32, p, 1))) * fixed64(atomic_add(u32, p, 1))
          return round(v.x) * 1000 + round(v.y) * 100 + round(v.z) * 10 + round(v.w)
        }
        example {
          let p = stack(16)
          least(p = p) == 2222
          load(u32, p) == 3
        }
        struct Stick { dir: fixed64x2 }
        fn held(p: ptr) -> Stick {
          atomic_add(u32, p, 1)
          return Stick(p + 8)
        }
        fn aimed(p: ptr) -> i64 { return round((held(p = p).dir * 2).y) + round((Stick(p + (8 & ~u64(atomic_add(u32, p, 1)))).dir * 2).y) }
        example {
          let p = stack(24)
          store(i64, p + 16, 65536)
          aimed(p = p) == 4
          load(u32, p) == 2
        }
        """;

    /// <summary>Side-effecting call in a product whose constant value folds away; the call must still execute.</summary>
    const string Kept = """
        raw module Kept
        fn bump(c: ptr) -> fixed64x2 in 1..=1 {
          store(u32, c, wrap(load(u32, c) + 1))
          return (1, 1)
        }
        fn f(x: fixed64, c: ptr) -> fixed64 {
          let _ = x + sum(bump(c = c) * (1, 1))
          return 0
        }
        example {
          let c = stack(8)
          store(u32, c, 0)
          let _ = f(x = 1, c = c)
          load(u32, c) == 1
        }
        """;

    /// <summary>Boundary tests for exact-width results meeting their target type (spec/lang.md §4, "Exact width").</summary>
    const string Meets = """
        raw module Meets
        fn whole_less(a: TxN, s: T) -> T where T in i32, N in 1..=1 { let t: T = sum(abs(s)) - a else { return s } return t }
        fn whole(a: TxN, s: T) -> T where T in i32, N in 1..=1 { let t: T = sum(abs(s)) else { return s } return t }
        fn lanes(v: u8xN) -> u8 where N in 1..=2 { let s: u8 = sum(v) else { return 0 } return s }
        fn pair() -> i32x2 { return (1, 2) }
        fn below(v: i32x2) -> bool { return all(v < sum(pair())) }
        fn under(a: u8x2, b: u8x2) -> bool { return all(a + b < 300) }
        fn over(a: i32x2, b: i32x2 in -3..=-1) -> bool { return all(a / b > 0) }
        fn turned(u: unit64, n: i64 in -9..=9) -> fixed64 { return u * n }
        fn high(a: u8 in 0..=100, b: u8 in 0..=100) -> bool { return ((a + b) >> 8) == 1 }
        fn negated(x: i8) -> bool { return -x == 128 }
        fn held(x: i8) -> i8 { let y: i8 = -x else { return 0 } return y }
        fn arm(c: u32) -> bool { return (if c > 5 then 6 - 12 else c) < 3 }
        fn magnitude(a: i32, s: i32) -> i32 { let t: i32 = abs(s) - a else { return 0 } return t }
        fn larger(a: i32x2, b: i32x2) -> bool { return all(max(a + b, b) <= b) }
        fn never(a: i64 in 0..=1125899906842624, b: i64, c: i64 in -34359738368..=34359738368) -> i64 { let t: i64 = abs(max(c, a) + max(a, b)) else { return 77 } return t }
        fn moved(x: u64) -> bool { let y = (x & 255) + 1 return (y << 62) < 4 }
        example {
          whole_less(a = 1, s = -2147483648) == 2147483647
          whole(a = 0, s = -2147483648) == -2147483648
          whole(a = 0, s = -3) == 3
          lanes(v = (200, 100)) == 0
          lanes(v = (200, 50)) == 250
          below(v = (1, 2)) and not below(v = (2, 3))
          under(a = (200, 1), b = (99, 1)) and not under(a = (201, 1), b = (99, 1))
          over(a = (-2147483648, -4), b = (-1, -2)) and not over(a = (4, 4), b = (-1, -1))
          turned(u = 0.5, n = 4) == 2
          not high(a = 100, b = 100)
          negated(x = -128) and not negated(x = 127)
          held(x = -128) == 0 and held(x = 5) == -5
          arm(c = 9) and not arm(c = 4)
          magnitude(a = 1, s = -2147483648) == 2147483647
          larger(a = (-1, -1), b = (2, 2)) and not larger(a = (1, 1), b = (2, 2))
          never(a = 0, b = 9223372036854775807, c = 1) == 77
          never(a = 2, b = -5, c = 1) == 4
          moved(x = 3) and not moved(x = 0)
        }
        """;

    /// <summary>Boundary tests for `wrap`, `sat`, full-precision decimal literals, and lane-wise `raw`/`from_raw`/`unit_from_raw`.</summary>
    const string Pages = """
        raw module Pages
        const tiny: fixed64 = 0.0000152587890625
        fn small(v: fixed64) -> fixed64 { return v }
        fn stored() -> fixed64 { let v: fixed64 = 0.0000152587890625 return v }
        fn wrapped(y: i32) -> i8 { return wrap(i8(y) * 3) }
        fn deep(y: i32) -> i8 { return wrap(i8(y * 3)) }
        fn turned(x: i8) -> i8 { return wrap(abs(x)) }
        fn held(x: i8) -> i8 { return sat(abs(x)) }
        fn narrowed(y: i32) -> i8 { return sat(i8(y)) }
        fn rounded(q: fixed64) -> i8 { return sat(round(q)) }
        fn negated(x: i8) -> i8 { return wrap(-x) }
        fn lanes_raw(v: fixed64x2) -> i64x2 { return raw(v) }
        fn back(v: i64x2) -> fixed64x2 { return from_raw(v) }
        fn units(v: i64x3) -> unit64x3 { return unit_from_raw(v) }
        example {
          raw(tiny) == 1 and raw(stored()) == 1 and raw(small(v = 0.0000152587890625)) == 1
          wrapped(y = 300) == -124 and deep(y = 100) == 44
          turned(x = -128) == -128 and held(x = -128) == 127
          narrowed(y = 300) == 127 and rounded(q = 1000.5) == 127 and negated(x = -128) == -128
          all(lanes_raw(v = (1.5, -2)) == (98304, -131072))
          all(back(v = (65536, -32768)) == (1, -0.5))
          all(raw(units(v = (1, 2, 3))) == (1, 2, 3))
        }
        """;

    /// <summary>What `check` says of a module: the notes of its failures and on what its `property` blocks were tried.</summary>
    static string Tried(string text, string? plant = null) {
        var made = new Session().Check([new Source("T.puck", text)]);
        Assert.True(made.All.Count == 0, string.Join('\n', made.All));
        var trials = new Trials();
        Plants.Now = plant;
        try {
            return string.Join(" ", trials.Try(made).Select(d => d.Message.Note)) + " " + trials.Said();
        } finally {
            Plants.Now = null;
        }
    }

    /// <summary>Trials as machine code: a small product is tried whole and its one bad input found, a loop past its limit ends neither the check nor the other blocks, and code that differs from the interpreter is told.</summary>
    static void Trialled() {
        foreach (var (text, plant, says) in new[] {
            ("module T\nfn f(a: u32 in 0..10, b: u32 in 0..601) -> u32 { return a * 601 + b }\nproperty(a: u32 in 0..10, b: u32 in 0..601) { f(a = a, b = b) != 4540 }\n", null, "`a = 7, b = 333`"),
            ("module T\nfn f(a: u8, b: u8, c: u8 in 0..16) -> u32 { return u32(a) + u32(b) + u32(c) }\nproperty(a: u8, b: u8, c: u8 in 0..16) { f(a = a, b = b, c = c) <= 525 }\n", null, "`T.f` on all 1,048,576 inputs"),
            ("module T\nfn f(n: u32) -> u32 { var k: u32 = 0 while k < n bound 100 { k += 1 } return k }\nproperty(n: u32) { f(n = n) == n }\nfn g(x: u8, y: u8) -> u8 { return x ^ y }\nproperty(x: u8, y: u8) { g(x = g(x = x, y = y), y = y) == x }\n", null, "`T.g` on all 65,536 inputs"),
            ("module T\nfn f(n: u32) -> u32 { var k: u32 = 0 while k < n bound 100 { k += 1 } return k }\nproperty(n: u32) { f(n = n) == n }\n", null, "Execution stopped: fault"),
            ("module T\nfn f(a: u32 in 0..9, b: u32 in 0..9) -> u32 { return a + b }\nproperty(a: u32 in 0..9, b: u32 in 0..9) { f(a = a, b = b) >= a }\n", Plants.OtherCode, "a fault of puckc"),
        }) {
            var said = Tried(text, plant);
            Assert.True(said.Contains(says, StringComparison.Ordinal), $"trials say `{said}` and not `{says}` of\n{text}");
        }
        // Code for ISA 2 is tried where the processor runs it, and only code that differs is said to be of one instruction set.
        const string Taken = "module T\nfn f(x: u64, mask: u64) -> u64 { return extract(x, mask) }\nproperty(x: u64, mask: u64) { popcount(f(x = x, mask = mask)) == popcount(x & mask) and (mask != 1 or f(x = x, mask = mask) == x & 1) and f(x = x, mask = 2) <= 1 }\n";
        Assert.True(Tried(Taken) is var fine && !fine.Contains("ISA", StringComparison.Ordinal), $"trials say `{fine}` of\n{Taken}");
        if (Compiler.X64.Tier.UpperRuns) Assert.True(Tried(Taken, Plants.Swapped) is var swapped && swapped.Contains("the machine code for ISA 2 fails this test", StringComparison.Ordinal), $"planted: trials say `{swapped}` of code for ISA 2 that takes the mask for the bits");
        // Views of structs, and enums with what their variants hold.
        const string Balls = "module T\nstruct Ball { at: fixed64x3 size: fixed64 in 0..=4 }\nenum Shape { point ball(Ball) line(u8) }\n"
            + "fn size(of: Shape) -> fixed64 { match of { point { return 0 } ball(b) { return b.size } line(n) { return fixed64(n) } } }\nproperty(of: Shape) { size(of = of) < 200 }\n"
            + "fn full(of: [Ball]) -> bool { return length(of) >= 3 and of[2].size > 3 }\nproperty(of: [Ball]) { not full(of = of) }\n";
        foreach (var says in new[] { "`of = Shape.line(200)`", "`of = [Ball(at = (0, 0, 0), size = 0), Ball(at = (0, 0, 0), size = 0), Ball(at = (0, 0, 0), size = 3.00002)]`" }) {
            Assert.True(Tried(Balls).Contains(says, StringComparison.Ordinal), $"trials say `{Tried(Balls)}` and not `{says}`");
        }
        // A function that gives nothing and writes: the mistake shows in what it left.
        var up = new Source("T.puck", "module T\nfn up(of: &[u32]) { for i in 0..length(of) bound 100 { of[i] = wrap(of[i] + 1) } }\nexample {\n  let one = stack([u32; 1])\n  up(of = one)\n  one[0] > 0\n}\n");
        var told = new List<string>();
        Planting.Say([up], up, null, false, told.Add);
        Assert.True(told.Any(t => t.Contains("`up(of = [0])` leaves `of[0]` = `1`, and with the mistake `2`", StringComparison.Ordinal)), $"mistakes in what is written are told as\n{string.Join('\n', told)}");
        // A constant, the function that only the constant asks, and one that nothing asks.
        var cap = new Source("T.puck", "module T\nfn half(n: u32) -> u32 { return n / 2 }\nconst most: u32 = half(n = 9)\nexport fn cap(n: u32) -> u32 { return min(n, most) }\nproperty(n: u32) { cap(n = n) <= n }\nexport fn alone(n: u32) -> u32 { return n / 3 }\n");
        told.Clear();
        Planting.Say([cap], cap, null, false, told.Add);
        foreach (var says in new[] { "nobody notices `10` for `9` in `most`", "nobody notices `3` for `2` in `half`", "reaches `alone`" }) {
            Assert.True(told.Any(t => t.Contains(says, StringComparison.Ordinal)), $"mistakes in a constant are told as\n{string.Join('\n', told)}\nand not with `{says}`");
        }
        // The comparison turned gives the greater number, which no block notices. `<=` for `<` gives the same answers, and is not told.
        var least = new Source("T.puck", "module T\nfn least(a: u32 in 0..=9, b: u32 in 0..=9) -> u32 { return if a < b then a else b }\nproperty(a: u32 in 0..=9, b: u32 in 0..=9) { least(a = a, b = b) <= 9 }\n");
        told.Clear();
        Planting.Say([least], least, null, false, told.Add);
        Assert.True(told is [var one, var sum] && one.Contains("nobody notices `>=` for `<` in `least`", StringComparison.Ordinal) && one.Contains("`least(a = 0, b = 1)` is `0`, and with the mistake `1`", StringComparison.Ordinal) && sum.Contains(": 0 noticed, 1 not, 1 shows no difference", StringComparison.Ordinal),
            $"planted mistakes are told as\n{string.Join('\n', told)}");
        // `0` for `1` shows for odd numbers alone, of which the sentence says that nothing is promised.
        var half = new Source("T.puck", "module T\nfn half(n: u32 in 0..=99) -> u32 { return (n + 1) / 2 }\nproperty(n: u32 in 0..=99) { n % 2 == 1 or half(n = n) * 2 == n }\n");
        told.Clear();
        Planting.Say([half], half, null, false, told.Add);
        Assert.True(told is [var alone] && alone.Contains("0 not", StringComparison.Ordinal) && alone.Contains("1 shows only for inputs that each `property` passes over", StringComparison.Ordinal), $"mistakes that only odd numbers show are told as\n{string.Join('\n', told)}");
    }

    static void Neighbors() {
        const string blocks = """
            module Test
            fn same(x: u8) -> u8 { return x }
            example { same(x = 1) == 1 }
            example { same(x = 2) == 3 }
            property(x: u8) { same(x = x) != 4 }
            example { property(x = 4) }
            property(y: u8) { same(x = y) != 5 }
            property(z: u8) { same(x = z) == z }
            example { property(z = 0) }
            workload(x: u8) { same(x = x) }
            """;
        var made = new Session().Check([new Source("test.puck", blocks)]);
        Assert.True(made.All.Count == 0, string.Join('\n', made.All));
        var failures = new Trials().Try(made);
        Assert.True(failures.All(d => d.Code == "X004") && failures.Select(d => d.Source.Position(d.Span.Start).Line).SequenceEqual([4, 5, 6, 7]),
            $"Each failed block must report its own line.\n{string.Join('\n', failures)}");
        Assert.True(failures[1].Message.Help is { } action && !action.Contains("Add an `example`"), $"The failing input already has an example.\n{failures[1]}");
    }

    static void Checked() {
        var folder = Scratch.Fresh("check");
        var file = Path.Combine(folder, "test.puck");
        string Check(params string[] options) {
            using var process = Process.Start(new ProcessStartInfo("dotnet", [typeof(Compiler.Program).Assembly.Location, "check", file, "--out", folder, .. options]) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, Environment = { [Standby.Alone] = "1" },
            })!;
            var output = process.StandardOutput.ReadToEnd().TrimEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode, output);
            return output;
        }
        // Other check processes share the checkout cache, even with a separate output folder.
        var module = $"Test{Guid.NewGuid():N}";
        var source = $"module {module}\n" + "fn same(x: u8) -> u8 { return x }\nexample { same(x = 1) == 1 }\n";
        File.WriteAllText(file, source);
        var first = Check();
        File.WriteAllText(file, source.Replace("1) == 1", "2) == 2"));
        var edited = Check();
        var again = Check();
        foreach (var line in new[] { first, edited, again }) Assert.True(line.StartsWith("All checks passed.") && !line.Contains('\n'), $"Expected one success line, got `{line}`.");
        Assert.True(edited.Contains("1 example") && again.Contains("cached"), $"Expected the changed example to run once.\n{edited}\n{again}");
        Assert.Equal("", Check("--json"), "A successful JSON check must print no diagnostics.");
        File.WriteAllText(file, source + "property(x: u8) { same(x = x) == x }\nproperty(x: u8 in 1..=4) { same(x = x) > 0 }\n");
        var mixed = Check();
        Assert.True(mixed.Contains("1 example") && mixed.Contains("2 `property` tests") && !mixed.Contains("(every 2)"), $"Summarize repeated tests under the declared name.\n{mixed}");
        File.WriteAllText(file, $"module {module}\nimport Chance\nfn f() {{}}\nexample {{ Chance.below(10, 5) == 0 }}\n");
        var fixedCall = Check("--fix");
        Assert.True(fixedCall.EndsWith("All checks passed. Ran 1 example."), $"`--fix` must skip imported modules’ tests.\n{fixedCall}");
        // A passing check says which of the files given holds no test: "All checks passed" says nothing of what it does.
        File.WriteAllText(file, $"module {module}\nfn f() -> u32 {{ return 1 }}\n");
        var bare = Check();
        Assert.True(bare.StartsWith("All checks passed.") && bare.EndsWith("has no `property` and no `example`."), $"A module without tests must be named.\n{bare}");
    }

    public static void Hold() {
        Checked();
        Neighbors();
        Trialled();
        Assert.Equal("F.puck:5 (2 == 3) F.puck:5 (2 == 3)", string.Join(' ', Run([new Source("F.puck", "module F\nfn f(x: u32) -> u32 { return x }\nexample {\n  f(x = 1) == 1\n  f(x = 2) == 3\n}\n")], out _, [])), "failing example must be reported by both interpreter and native code");
        Assert.Equal("", string.Join(' ', Run([new Source("Once.puck", Once)], out _, [])), "effectful argument must be evaluated once");
        Assert.Equal("", string.Join(' ', Run([new Source("Kept.puck", Kept)], out _, [])), "call whose value folds to a constant must still execute");
        Assert.Equal("", string.Join(' ', Run([new Source("Meets.puck", Meets)], out _, [])), "exact-width results must match target type rules across scalars, lanes, `if`, built-ins, and calls");
        Assert.Equal("", string.Join(' ', Run([new Source("Pages.puck", Pages)], out _, [])), "`wrap`, `sat`, full-precision decimals, and `raw` must match spec");
        string[] system = [.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"];
        var (count, spread) = (0, 0);
        // Run once as written and once with `Scattered` evaluation so proofs cannot rely on contiguous lowering.
        foreach (var scattered in new[] { false, true }) {
            var ran = new HashSet<string>();
            foreach (var sources in new[] { MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), MappedModules.Sources(system) }) {
                var wrong = Run(sources, out var some, ran, scattered);
                Assert.Equal("", string.Join(' ', wrong), scattered ? "one or more example assertions failed with `Scattered` enabled" : "one or more example assertions failed");
                if (scattered) spread += some; else count += some;
            }
        }
        Console.WriteLine($"examples: {count} passed (interpreter and native), {spread} passed with `Scattered` enabled");
    }

    // Returns failing example locations from both the interpreter and native execution.
    static List<string> Run(Source[] sources, out int count, HashSet<string> ran, bool scattered = false) {
        var c = new Session { Scattered = scattered }.Compile(sources, false);
        Assert.True(c.All.Count == 0, string.Join('\n', c.All));
        var examples = new List<(Module Pir, string Name, string Path)>();
        foreach (var m in c.Modules.Values.Select(m => m.Examples).OfType<ModuleSymbol>().Where(m => ran.Add($"{m.Source.Path}:{m.Name}"))) {
            var pir = c.ExampleCode(m, out var names);
            examples.AddRange(names.Select(n => (pir, n, m.Source.Path + ":" + m.Source.Position(m.Functions.First(f => f.Name == n).Syntax.Span.Start).Line)));
        }
        count = examples.Count;
        // Each example spawns a child process; run up to core count in parallel while preserving order.
        return [.. Partitioner.Create(examples, true).AsParallel().AsOrdered().SelectMany(e => Failures(e.Pir, e.Name, e.Path))];
    }

    // Runs one example in the interpreter and natively, returning any failure messages.
    static List<string> Failures(Module pir, string name, string path) {
        var wrong = new List<string>();
        var report = new byte[ExampleReport.Size];
        var interpreter = new Interpreter(pir, report) { MemoryBase = 4096, Steps = Most };
        try {
            if (interpreter.Call(name, [interpreter.MemoryBase])[0][0] != 0) wrong.Add(Failure(path, report));
        } catch (Exception e) {
            wrong.Add($"{Failure(path, report)} in {name}: {e.Message}");
            return wrong;
        }
        if (NativeFailure(pir, name, path) is { } failure) wrong.Add(failure);
        return wrong;
    }

    // The report counts lines from 1 at the example's starting line in path.
    static string Failure(string path, byte[] report) {
        var begins = path.LastIndexOf(':');
        var where = $"{path[..begins]}:{int.Parse(path[(begins + 1)..]) - 1 + BinaryPrimitives.ReadUInt32LittleEndian(report.AsSpan(ExampleReport.Line))}";
        if (report[ExampleReport.Type] == 0) return where;
        var type = PType.Of((Kind)report[ExampleReport.Type]);
        string Value(int offset) => Literals.Print(type, BinaryPrimitives.ReadUInt128LittleEndian(report.AsSpan(offset)));
        return $"{where} ({Value(ExampleReport.Left)} == {Value(ExampleReport.Right)})";
    }

    // A child process keeps the last reported line available to the parent even after a native trap.
    // Only the example's reachable PIR is passed across, with no world, host, or external imports.
    static string? NativeFailure(Module pir, string name, string path) {
        var directory = Scratch.Fresh("example");
        File.WriteAllText(Path.Combine(directory, "code"), Printer.Print(Inliner.Reached(pir, [name])));
        var file = Path.Combine(directory, "report");
        File.WriteAllBytes(file, new byte[ExampleReport.Size]);
        using var child = Process.Start(new ProcessStartInfo("dotnet") {
            ArgumentList = { typeof(Runner).Assembly.Location, "--example", name, directory },
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        if (!child.WaitForExit(10000)) {
            child.Kill();
            child.WaitForExit();
        }
        if (child.ExitCode == 0) return null;
        var where = Failure(path, File.ReadAllBytes(file));
        return child.ExitCode switch {
            1 => where,
            2 => $"{where} in {name}: native execution exceeded {Most} steps",
            _ => $"{where} in {name}: native execution stopped (exit {child.ExitCode})",
        };
    }

    const string Counter = "example.steps";
    static long left;

    [UnmanagedCallersOnly]
    static void Charge(uint count) {
        if ((left -= count) < 0) Environment.Exit(2);
    }

    // Charge every instruction in a region (including its terminator) on region entry, bounding native execution
    // even if pointer comparisons diverge across runs.
    internal static unsafe int Machine(string name, string directory) {
        var module = Pir.Parser.Parse(File.ReadAllText(Path.Combine(directory, "code")));
        Verifier.Verify(module);
        int next = 0;
        Region Counted(Region region) {
            var steps = new Value($"example.steps.{next++}", PType.U32);
            Instr[] start = [new Const(steps, new UInt128[] { (uint)region.Body.Count }), new Call(Seq<Value>.Empty, Counter, new[] { steps })];
            return region with { Body = start.Concat(region.Body.Select(i => i switch {
                If b => b with { Then = Counted(b.Then), Else = b.Else is null ? null : Counted(b.Else) },
                Loop l => l with { Body = Counted(l.Body) },
                _ => i,
            })).ToArray() };
        }
        var counted = module with {
            Functions = module.Functions.Select(f => f with { Body = Counted(f.Body), Effect = Effect.Node }).ToArray(),
            Externals = new[] { new External(Counter, Native.Platform, "laws", Counter, null, new[] { PType.U32 }, Seq<PType>.Empty, false, Effect.Node) },
        };
        using var native = Native.Load(counted, [name], new Dictionary<string, nint> { [Counter] = (nint)(delegate* unmanaged<uint, void>)&Charge });
        using var map = MemoryMappedFile.CreateFromFile(Path.Combine(directory, "report"), FileMode.Open);
        using var view = map.CreateViewAccessor();
        byte* at = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref at);
        try {
            left = Most;
            return native.Call(name, (long)at) == 0 ? 0 : 1;
        } finally {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }
}
