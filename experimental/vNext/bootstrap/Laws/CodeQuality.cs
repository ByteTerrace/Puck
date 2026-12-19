using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// A measurement to keep, not a bar: the slice's tick and the fixed-point vectors as our emitted x86-64 against the same
/// code under RyuJIT. Each side is one call into a loop of its own code, so neither pays for crossing over; the law
/// requires only that both compute the same.
/// </summary>
public static unsafe class CodeQuality {
    /// <summary>spec/arithmetic.md §2, written in C# as the text states it: exact in 128 bits, RNE, then S_k.</summary>
    static class Straight {
        const long Max = long.MaxValue;

        static long Saturate(Int128 n, long max) => n > max ? max : n < -max ? -max : (long)n;

        static Int128 Round(Int128 product) {
            var q = product >> 16;
            var r = (uint)product & 0xFFFF;
            return r > 0x8000 || (r == 0x8000 && ((uint)q & 1) != 0) ? q + 1 : q;
        }

        public static long Add(long a, long b) => Saturate((Int128)a + b, Max);
        public static long Mul(long a, long b) => Saturate(Round((Int128)a * b), Max);

        public static long Div(long a, long b) {
            Int128 n = (Int128)a << 16, d = b;
            if (d < 0) {
                (n, d) = (-n, -d);
            }
            var negative = n < 0;
            var (q, r) = UInt128.DivRem((UInt128)(negative ? -n : n), (UInt128)d);
            if (2 * r > (UInt128)d || (2 * r == (UInt128)d && (q & 1) != 0)) {
                q += 1;
            }
            return Saturate(negative ? -(Int128)q : (Int128)q, Max);
        }

        public static long Snorm(short v) {
            var n = v == short.MinValue ? -short.MaxValue : v;
            var (q, r) = Math.DivRem(Math.Abs(n) * 65536, 32767);
            q += 2 * r > 32767 ? 1 : 0;
            return n < 0 ? -q : q;
        }

        /// <summary>The slice's tick over the same memory: self at pos, vel; env's read[0] at the stick.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Tick(byte* self, byte* env) {
            var state = (long*)self;
            var stick = *(short**)(env + 24);
            for (var i = 0; i < 2; i++) {
                var vel = Add(Add(Mul(state[2 + i], 58982), Mul(Snorm(stick[i]), 262)), -Math.Clamp(state[2 + i], -1, 1));
                state[2 + i] = vel;
                state[i] = Math.Min(Math.Max(Add(state[i], vel), -65536), 65536);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Ticks(byte* self, byte* env) {
            for (var i = 0; i < Batch; i++) {
                Tick(self, env);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AddAll(long* p, long* o) { for (var i = 0; i < Batch; i++) { o[i] = Add(p[2 * i], p[(2 * i) + 1]); } }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MulAll(long* p, long* o) { for (var i = 0; i < Batch; i++) { o[i] = Mul(p[2 * i], p[(2 * i) + 1]); } }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void DivAll(long* p, long* o) { for (var i = 0; i < Batch; i++) { o[i] = Div(p[2 * i], p[(2 * i) + 1]); } }
    }

    const int Batch = 2048;
    const int Trials = 41;

    static string All(string op) => $$"""

        fn @{{op}}_all(%p: ptr, %o: ptr) -> () effect node {
          loop %i bound {{Batch}} {
            %q = index %p, %i, 16
            %a = load fixed64, %q + 0
            %b = load fixed64, %q + 8
            {{(op == "div" ? "%d = prove %b, -140737488355327.99998, 140737488355327.99998, nonzero" : "%d = max %b, %b")}}
            %r = {{op}} %a, %d
            %t = index %o, %i, 8
            store %r, %t + 0
            next
          }
          return
        }
        """;

    static double Once(Action run) {
        var start = Stopwatch.GetTimestamp();
        for (var k = 0; k < 8; k++) { run(); }
        return Stopwatch.GetElapsedTime(start).TotalNanoseconds / (8 * Batch);
    }

    /// <summary>
    /// Times a loop once it has settled. RyuJIT compiles a method up to four times as it heats (tier 0, on-stack
    /// replacement, instrumented, optimized), each in the background 100 ms after the last, so its loop is run and left
    /// alone for at least eight rounds and until its fastest time has stopped falling for four.
    /// </summary>
    static (double Median, double Low, double High) Time(Action run, bool jitted) {
        var (best, still) = (double.MaxValue, 0);
        for (var round = 0; jitted && (round < 8 || (still < 4 && round < 30)); round++) {
            var now = Enumerable.Range(0, 8).Min(_ => Once(run));
            still = now < best * 0.95 ? 0 : still + 1;
            best = Math.Min(best, now);
            Thread.Sleep(110);
        }
        var ns = Enumerable.Range(0, Trials).Select(_ => Once(run)).Order().ToArray();
        return (ns[Trials / 2], ns[Trials / 10], ns[Trials - 1 - (Trials / 10)]);
    }

    [Law("measure/x86-against-ryujit", Alone = true, Slow = true)]
    public static void AgainstRyuJit() {
        var slice = FrontLaws.Compile(FrontLaws.Fixture("slice")).Modules["shape"].Pir!;
        var loops = Parser.Parse($$"""
            module loops
            {{All("add")}}
            {{All("mul")}}
            {{All("div")}}

            fn @ticks(%self: ptr, %env: ptr) -> () effect node {
              loop bound {{Batch}} {
                call @tick(%self, %env)
                next
              }
              return
            }

            fn @tick(%self: ptr, %env: ptr) -> () effect sim {
              return
            }
            """);
        var tick = slice.Functions.Single(f => f.Name == "tick");
        var module = loops with { Functions = loops.Functions.Select(f => f.Name == "tick" ? tick : f).ToArray() };
        Verifier.Verify(module);
        using var native = Native.Load(module, ["add_all", "mul_all", "div_all", "ticks"]);

        var pairs = (long*)NativeMemory.Alloc(16 * Batch);
        var ours = (long*)NativeMemory.Alloc(8 * Batch);
        var theirs = (long*)NativeMemory.Alloc(8 * Batch);
        var memory = (byte*)NativeMemory.AllocZeroed(256);
        try {
            void Report(string what, Action emitted, Action jitted) {
                var (e, j) = (Time(emitted, false), Time(jitted, true));
                string N(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
                Console.WriteLine($"  {what}: emitted {N(e.Median)} ns ({N(e.Low)} to {N(e.High)}), RyuJIT {N(j.Median)} ns ({N(j.Low)} to {N(j.High)}), ratio {N(e.Median / j.Median)}");
            }
            Console.WriteLine($"  median of {Trials} trials of {8 * Batch}, 10th to 90th percentile; .NET {Environment.Version}");
            foreach (var op in new[] { "add", "mul", "div" }) {
                var cases = File.ReadAllLines(Path.Combine(Paths.Vectors, "fixed", $"{op}.txt")).Select(l => l.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    .Where(w => w.Length == 6 && w[0] == op && w[1] == "fixed64").Select(w => (A: long.Parse(w[2], CultureInfo.InvariantCulture), B: long.Parse(w[3], CultureInfo.InvariantCulture))).ToList();
                for (var i = 0; i < Batch; i++) {
                    (pairs[2 * i], pairs[(2 * i) + 1]) = cases[i % cases.Count];
                }
                var entry = (delegate* unmanaged<long*, long*, void>)native.Entry($"{op}_all");
                delegate*<long*, long*, void> straight = op switch { "add" => &Straight.AddAll, "mul" => &Straight.MulAll, _ => &Straight.DivAll };
                Report($"{op}, the vectors", () => entry(pairs, ours), () => straight(pairs, theirs));
                Assert.True(new Span<long>(ours, Batch).SequenceEqual(new Span<long>(theirs, Batch)), $"both give the same {op} results");
            }
            *(uint*)(memory + 16) = 1;
            *(byte**)(memory + 24) = memory + 64;
            ((short*)(memory + 64))[0] = 12345;
            ((short*)(memory + 64))[1] = -32767;
            var run = (delegate* unmanaged<byte*, byte*, void>)native.Entry("ticks");
            Report("the slice's tick", () => run(memory + 128, memory), () => Straight.Ticks(memory + 192, memory));
            NativeMemory.Clear(memory + 128, 128);
            for (var i = 0; i < 100; i++) {
                run(memory + 128, memory);
                Straight.Ticks(memory + 192, memory);
                Assert.True(new Span<byte>(memory + 128, 32).SequenceEqual(new Span<byte>(memory + 192, 32)), "both give the same state");
            }
        } finally {
            NativeMemory.Free(pairs);
            NativeMemory.Free(ours);
            NativeMemory.Free(theirs);
            NativeMemory.Free(memory);
        }
    }

    /// <summary>
    /// The node's state hash (src/node/states.puck) over arenas of 4 KiB and 4 MiB, as a tick takes it: a record of scale, not a bar.
    /// Both sides must agree.
    /// </summary>
    [Law("measure/state-hash", Alone = true, Slow = true)]
    public static void StateHashes() {
        var node = MappedModules.Node.Value.Modules;
        var std = StdModules();
        var data = new byte[4 << 20];
        new Random(4096).NextBytes(data);
        var names = new byte[64];
        new Random(64).NextBytes(names);
        var state = new byte[Fingerprint.Size];
        using var native = Native.Enter([node["States"].Pir!, std["Xxh3"]], ["hash"]);
        var hash = (delegate* unmanaged<nint, ulong, nint, nint, uint, nint, void>)native.Entry("hash");
        fixed (byte* d = data, n = names, s = state) {
            var (arena, world, plan, to) = ((nint)d, (nint)n, (nint)n + 32, (nint)s);
            foreach (var (size, calls) in new[] { (4096, 200), (4 << 20, 1) }) {
                Console.WriteLine($"  the state hash of {size >> 10} KiB: {N(Each(calls, () => hash(world, 77, plan, arena, (uint)size / 4096, to)))}");
                Assert.Equal(StateHash.Compute(new Digest(names.AsSpan(0, 32)), 77, new Digest(names.AsSpan(32)), data.AsSpan(0, size)), Fingerprint.Read(state), $"the C# reference's state over {size} bytes");
            }
        }
    }

    /// <summary>Microseconds a call, from trials of some calls each after a warm-up: the median, with the 10th and 90th percentile.</summary>
    static (double Median, double Low, double High) Each(int calls, Action run) {
        for (var warm = 0; warm < 3 * calls; warm++) { run(); }
        var us = Enumerable.Range(0, Trials).Select(_ => {
            var start = Stopwatch.GetTimestamp();
            for (var k = 0; k < calls; k++) { run(); }
            return Stopwatch.GetElapsedTime(start).TotalMicroseconds / calls;
        }).Order().ToArray();
        return (us[Trials / 2], us[Trials / 10], us[Trials - 1 - (Trials / 10)]);
    }

    static string N((double Median, double Low, double High) t) => string.Create(CultureInfo.InvariantCulture, $"{t.Median:0.00} us ({t.Low:0.00} to {t.High:0.00})");

    /// <summary>
    /// std's SHA-256 and XXH3 over 4 KiB and its P-384 verification, as a program links them, the standard ones beside .NET's (the platform's
    /// own, with the processor's SHA instructions): a record of scale, not a bar. Both sides must agree.
    /// </summary>
    [Law("measure/std", Alone = true, Slow = true)]
    public static void Standard() {
        var std = StdModules();
        var data = new byte[4096];
        new Random(4096).NextBytes(data);
        var (ours, theirs) = (new byte[32], new byte[32]);
        fixed (byte* d = data, o = ours) {
            var (at, to) = ((nint)d, (nint)o);
            var state = stackalloc uint[8];
            var words = (nint)state;
            using (var native = Native.Enter([std["Sha256"], std["Cpu"]], ["hash", "by_word", "by_instruction"])) {
                var hash = (delegate* unmanaged<nint, ulong, nint, void>)native.Entry("hash");
                Console.WriteLine($"  SHA-256 of 4 KiB: emitted {N(Each(500, () => hash(at, 4096, to)))}, .NET {N(Each(500, () => System.Security.Cryptography.SHA256.HashData(data, theirs)))}");
                Assert.Bytes(theirs, ours, "both give the same digest");
                var byWord = (delegate* unmanaged<nint, nint, ulong, void>)native.Entry("by_word");
                Console.WriteLine($"  its 64 blocks by word: {N(Each(50, () => byWord(words, at, 64)))}");
                if (Sha256Laws.Supported) {
                    var byInstruction = (delegate* unmanaged<nint, nint, ulong, void>)native.Entry("by_instruction");
                    Console.WriteLine($"  its 64 blocks by the SHA extensions: {N(Each(500, () => byInstruction(words, at, 64)))}");
                }
            }
            using (var native = Native.Enter([std["Xxh3"]], ["hash"])) {
                var hash = (delegate* unmanaged<nint, ulong, nint, void>)native.Entry("hash");
                foreach (var (size, calls) in new[] { (64, 5000), (4096, 2000), (4 << 20, 2) }) {
                    var large = new byte[size];
                    new Random(size).NextBytes(large);
                    fixed (byte* l = large) {
                        var from = (nint)l;
                        Console.WriteLine($"  XXH3 of {(size < 1024 ? $"{size} bytes" : $"{size >> 10} KiB")}: {N(Each(calls, () => hash(from, (ulong)size, to)))}");
                        Assert.Equal(Xxh3.Of(large), Fingerprint.Read(ours.AsSpan(0, 16)), "the C# reference gives the same");
                    }
                }
            }
            var cert = Certificate.Parse(File.ReadAllText(Path.Combine(Paths.Vectors, "release", "certificate.txt")));
            var manifest = Manifest.Parse(File.ReadAllText(Path.Combine(Paths.Vectors, "release", "manifest-1.txt")));
            var (message, signature, point) = (System.Text.Encoding.ASCII.GetBytes(manifest.SigningInput), Convert.FromHexString(manifest.Signature), Convert.FromHexString(cert.Key));
            using var key = System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters {
                Curve = System.Security.Cryptography.ECCurve.NamedCurves.nistP384, Q = new() { X = point[1..49], Y = point[49..] },
            });
            fixed (byte* m = message, s = signature, k = point) {
                var (ma, sa, ka) = ((nint)m, (nint)s, (nint)k);
                using var native = Native.Enter([std["P384"], std["Sha384"], std["Bytes"]], ["verify"]);
                var verify = (delegate* unmanaged<nint, ulong, nint, nint, byte>)native.Entry("verify");
                Assert.Equal((byte)1, verify(ma, (ulong)message.Length, sa, ka), "std verifies the release's signature");
                Console.WriteLine($"  P-384 verification: emitted {N(Each(2, () => verify(ma, (ulong)message.Length, sa, ka)))}, .NET {N(Each(4, () => key.VerifyData(message, signature, System.Security.Cryptography.HashAlgorithmName.SHA384)))}");
            }
        }
    }

    internal static Dictionary<string, Module> StdModules() {
        var dir = Path.Combine(Paths.Root, "src", "std");
        var c = new Compiler.Session().Compile([.. Directory.GetFiles(dir, "*.puck").Order(StringComparer.Ordinal).Select(f => new Compiler.Source(Path.GetFileName(f), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c.Modules.Values.ToDictionary(m => m.Name, m => m.Pir!, StringComparer.Ordinal);
    }
}
