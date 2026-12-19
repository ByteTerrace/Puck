using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

public static unsafe partial class AgainstClang {
    const int Batch = 2048, Trials = 61;

    // Pin only the measuring thread and restore its exact mask, including under a restricted Linux cpuset.
    [LibraryImport("kernel32")] private static partial nint GetCurrentThread();
    [LibraryImport("kernel32")] private static partial nuint SetThreadAffinityMask(nint thread, nuint mask);
    [LibraryImport("libc")] private static partial int sched_getaffinity(int pid, nuint size, ulong* mask);
    [LibraryImport("libc")] private static partial int sched_setaffinity(int pid, nuint size, ulong* mask);

    internal static void Pinned(Action measure) {
        if (OperatingSystem.IsWindows()) {
            using var process = Process.GetCurrentProcess();
            var mask = (nuint)process.ProcessorAffinity;
            var index = BitOperations.Log2(mask);
            var saved = SetThreadAffinityMask(GetCurrentThread(), (nuint)1 << index);
            if (saved == 0) { throw new LawFailure("not run: cannot pin measuring thread"); }
            try {
                Console.WriteLine($"  CPU {index}");
                measure();
            } finally {
                Assert.True(SetThreadAffinityMask(GetCurrentThread(), saved) != 0, "restore affinity");
            }
        } else {
            const int bytes = 128;
            ulong* saved = stackalloc ulong[16];
            ulong* one = stackalloc ulong[16];
            new Span<ulong>(one, 16).Clear();
            if (sched_getaffinity(0, bytes, saved) != 0) { throw new LawFailure("not run: cannot read affinity"); }
            var i = 15;
            while (i > 0 && saved[i] == 0) { --i; }
            var index = BitOperations.Log2(saved[i]);
            one[i] = 1UL << index;
            if (sched_setaffinity(0, bytes, one) != 0) { throw new LawFailure("not run: cannot pin measuring thread"); }
            try {
                Console.WriteLine($"  CPU {64 * i + index}");
                measure();
            } finally {
                Assert.Equal(0, sched_setaffinity(0, bytes, saved), "restore affinity");
            }
        }
    }

    static string Stats(IEnumerable<double> samples) {
        var a = samples.Order().ToArray();
        return FormattableString.Invariant($"{a[Trials/2]:0.000} [{a[Trials/10]:0.000}, {a[Trials-1-Trials/10]:0.000}]");
    }

    // Optional developer input to llvm-objdump. No tool runs during the comparison.
    static void Dump(string module, Native image) {
        if (Environment.GetEnvironmentVariable("PUCK_M9_DUMP") != "1") { return; }
        foreach (var f in image.Code.Functions.Where(f => !f.Name.Contains(' '))) {
            Console.WriteLine($"M9 {module}.{f.Name} {Convert.ToHexString(image.Code.Text.AsSpan(f.Offset, f.Size))}");
        }
    }

    sealed class Bench(Native clang, Native scalar) {
        public void Compare(Native puck, string name, int calls, int units, Span<byte> result, Action<nint> run,
                ReadOnlySpan<byte> expected = default, string? own = null) {
            nint[] entries = [puck.Entry(own ?? name), clang.Entry(name), scalar.Entry(name)];
            var start = result.ToArray();
            var want = new byte[result.Length];
            double[][] ns = [new double[Trials], new double[Trials], new double[Trials]];
            // Check a single call too: repeating a state transition can hide a bad first step.
            for (var trial = -13; trial < Trials; ++trial) {
                var repeats = trial == -13 ? 1 : calls;
                for (var j = 0; j < 3; ++j) {
                    // All six permutations in each six consecutive trials.
                    var side = (trial + 15 + ((trial & 1) == 0 ? j : 2*j)) % 3;
                    start.CopyTo(result);
                    var entry = entries[side];
                    var before = Stopwatch.GetTimestamp();
                    for (var k = 0; k < repeats; ++k) { run(entry); }
                    var elapsed = Stopwatch.GetElapsedTime(before).TotalNanoseconds;
                    if (trial >= 0) { ns[side][trial] = elapsed / (units * repeats); }
                    if (j == 0) { result.CopyTo(want); }
                    else { Assert.Bytes(want, result, $"{name} trial {trial}, side {side}"); }
                    if (!expected.IsEmpty && trial == -13) { Assert.Bytes(expected, result, name); }
                }
            }
            string Ratio(int side) => Stats(ns[0].Zip(ns[side], (p, c) => p / c));
            Console.WriteLine($"| {name} | {Stats(ns[0])} | {Stats(ns[1])} | {Ratio(1)} | {Stats(ns[2])} | {Ratio(2)} |");
        }
    }

    [Law("measure/x86-against-clang", Alone = true, Slow = true)]
    public static void Measure() {
        using var clang = Native.FromClang("clang");
        using var scalar = Native.FromClang("scalar");
        var bench = new Bench(clang, scalar);
        Console.WriteLine($"  {Trials} interleaved trials, median [p10, p90], ns per unit and paired ratios");
        Pinned(() => {
            Console.WriteLine("| Kernel | puckc | clang | puckc/clang | scalar | puckc/scalar |");
            Console.WriteLine("|---|---|---|---|---|---|");
            Arithmetic(bench);
            Engine(bench, clang, scalar);
            Standard(bench, clang, scalar);
        });
    }

    // Calibrate estimates for future passes with work the compiler actually does on this edit.
    [Law("measure/x86-compile-cost", Alone = true, Slow = true)]
    public static void CompileCost() {
        var slice = FrontLaws.Compile(FrontLaws.Fixture("slice")).Modules["shape"].Pir!;
        var tick = slice.Functions.Single(f => f.Name == "tick");
        MachineFunction Select() => Selector.Select(slice, tick, true, Native.Platform);
        var machine = Select();
        Console.WriteLine($"  slice tick: {machine.Operations.Count} machine operations, {machine.IsFloat.Count} virtual registers");
        void Report(string stage, Action work) {
            var us = new double[Trials];
            for (var i = -32; i < Trials; ++i) {
                var start = Stopwatch.GetTimestamp();
                for (var j = 0; j < 4; ++j) { work(); }
                if (i >= 0) { us[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 4; }
            }
            Console.WriteLine($"  {stage} us per tick function, median [p10, p90]: {Stats(us)}");
        }
        Pinned(() => {
            Report("select", () => Select());
            Report("allocate", () => Allocator.Allocate(machine));
            Report("emit including allocation", () => Emitter.Emit(machine));
        });
    }

    static string Loop(string op, int stride, string body) => $$"""

        fn @{{op}}_all(%p: ptr, %o: ptr) -> () effect node {
          loop %i bound {{Batch}} {
            %q = index %p, %i, {{stride}}
            {{body}}
            %t = index %o, %i, 8
            store %r, %t + 0
            next
          }
          return
        }
        """;

    static Native ArithmeticCode() {
        var slice = FrontLaws.Compile(FrontLaws.Fixture("slice")).Modules["shape"].Pir!;
        const string pair = "%a = load fixed64, %q + 0\n    %b = load fixed64, %q + 8\n    ";
        var loops = Parser.Parse($$"""
            module arithmetic
            {{Loop("add", 16, pair + "%r = add %a, %b")}}
            {{Loop("mul", 16, pair + "%r = mul %a, %b")}}
            {{Loop("div", 16, pair + "%d = prove %b, -140737488355327.99998, 140737488355327.99998, nonzero\n    %r = div %a, %d")}}
            {{Loop("clamp", 24, pair + "%c = load fixed64, %q + 16\n    %r = clamp %a, %b, %c")}}
            {{Loop("snorm", 2, "%v = load snorm16, %q + 0\n    %r = convert fixed64, %v")}}

            fn @ticks(%self: ptr, %env: ptr) -> () effect node {
              loop bound {{Batch}} {
                call @tick(%self, %env)
                next
              }
              return
            }
            """);
        var module = loops with { Functions = loops.Functions.Append(slice.Functions.Single(f => f.Name == "tick")).ToArray() };
        Verifier.Verify(module);
        return Native.Load(module, ["add_all", "mul_all", "div_all", "clamp_all", "snorm_all", "ticks"]);
    }

    static void Arithmetic(Bench bench) {
        using var puck = ArithmeticCode();
        Dump("arithmetic", puck);
        var input = new long[3 * Batch];
        var output = new long[Batch];
        var expected = new long[Batch];
        fixed (long* p = input, o = output) {
            var (data, dest) = ((nint)p, (nint)o);
            foreach (var op in new[] { "add", "mul", "div", "clamp", "snorm" }) {
                var file = op switch { "snorm" => "convert", "clamp" => "add", _ => op };
                var cases = File.ReadLines(Path.Combine(Paths.Vectors, "fixed", file + ".txt"))
                    .Select(l => l.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    .Where(w => op == "snorm" ? w is ["snorm16", ..] : w.Length >= 6 && w[0] == op && w[1] == "fixed64")
                    .Select(w => w.Skip(op == "snorm" ? 1 : 2).Where(t => t != "=").Select(long.Parse).ToArray()).ToArray();
                for (var i = 0; i < Batch; ++i) {
                    var row = cases[i % cases.Length];
                    expected[i] = row[^1];
                    if (op == "snorm") { ((short*)p)[i] = (short)row[0]; }
                    else { row.AsSpan(0, row.Length - 1).CopyTo(input.AsSpan(i * (row.Length - 1))); }
                }
                bench.Compare(puck, op + "_all", 64, Batch, MemoryMarshal.AsBytes(output.AsSpan()),
                    f => ((delegate* unmanaged<nint, nint, void>)f)(data, dest), MemoryMarshal.AsBytes(expected.AsSpan()));
            }

            NativeMemory.Clear(p, 128);
            NativeMemory.Clear(o, 32);
            *(uint*)(data + 16) = 1;
            *(nint*)(data + 24) = data + 64;
            *(short*)(data + 64) = 12345;
            *(short*)(data + 66) = -32767;
            bench.Compare(puck, "ticks", 12, Batch, new Span<byte>(o, 32),
                f => ((delegate* unmanaged<nint, nint, void>)f)(dest, data));
        }
    }

    static void Engine(Bench bench, Native clang, Native scalar) {
        var source = File.ReadAllText(Path.Combine(Clang.Directory, "engine.puck"));
        var c = new Compiler.Session().Compile([new Compiler.Source("engine.puck", source)], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var puck = Native.Enter([c.Modules["Engine"].Pir!], ["update", "parse", "matrix"]);
        Dump("engine", puck);
        var random = new Random(9);
        var input = new byte[12 * Batch];
        var output = new byte[8192];
        fixed (byte* p = input, o = output) {
            var (data, dest) = ((nint)p, (nint)o);
            random.NextBytes(input);
            bench.Compare(puck, "update", 64, Batch, input, f => ((delegate* unmanaged<nint, void>)f)(data));
            int length = 0;
            ulong sum = 0;
            for (var i = 0; i < 768; ++i) {
                var size = random.Next(2, 11);
                p[length] = (byte)size;
                sum += (ulong)(p[length + 1] + 256 * p[length + 2]);
                length += size + 1;
            }
            bench.Compare(puck, "parse", 64, 768, output.AsSpan(0, 8),
                f => *(ulong*)dest = ((delegate* unmanaged<nint, ulong, ulong>)f)(data, (ulong)length), BitConverter.GetBytes(sum));
            foreach (var image in new[] { puck, clang, scalar }) {
                var parse = (delegate* unmanaged<nint, ulong, ulong>)image.Entry("parse");
                Assert.Equal(0UL, parse(data, 0), "empty stream");
                Assert.Equal(ulong.MaxValue, parse(data, (ulong)length - 1), "truncated final record");
                var first = p[0];
                p[0] = 1;
                Assert.Equal(ulong.MaxValue, parse(data, (ulong)length), "record shorter than its tag");
                p[0] = first;
            }
            for (var i = 0; i < 2048; ++i) { ((long*)p)[i] = random.Next(-131072, 131073); }
            bench.Compare(puck, "matrix", 48, 256, output, f => ((delegate* unmanaged<nint, nint, void>)f)(data, dest));
        }
    }
}
