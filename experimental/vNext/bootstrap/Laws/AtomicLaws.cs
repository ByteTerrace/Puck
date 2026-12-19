using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// The language's indivisible operations (spec/lang.md §5, spec/pir.md §3.4), compiled and run on several threads: what
/// they give, against C#'s <see cref="Interlocked"/>, and the order they keep, against what plain memory does.
/// </summary>
public static unsafe class AtomicLaws {
    const string Source = """
        module Atomics
        export fn exchange32(p: ptr, x: u32) -> u32 { return exchange(u32, p + 4, x) }
        export fn exchange64(p: ptr, x: u64) -> u64 { return exchange(u64, p + 8, x) }
        export fn add32(p: ptr, x: u32) -> u32 { return add(u32, p + 4, x) }
        export fn add64(p: ptr, x: u64) -> u64 { return add(u64, p + 8, x) }
        export fn swap32(p: ptr, expected: u32, x: u32) -> u32 { return swap_if(u32, p + 4, expected, x) }
        export fn swap64(p: ptr, expected: u64, x: u64) -> u64 { return swap_if(u64, p + 8, expected, x) }

        // More values alive than registers, so each operand also comes from the frame, and a constant where one encodes.
        export fn crowded(p: ptr, a: u64, b: u64) -> u64 {
          let c = a ^ 1  let d = a ^ 2  let e = a ^ 3  let f = a ^ 4  let g = a ^ 5  let h = a ^ 6
          let i = b ^ 7  let j = b ^ 8  let k = b ^ 9  let l = b ^ 10  let m = b ^ 11  let n = b ^ 12
          let r = exchange(u64, p, c)
          let s = add(u64, p + 8, d)
          let t = swap_if(u64, p + 16, e, f)
          let u = exchange(u64, p + 24, 0x1234567890)
          let v = add(u64, p + 32, 1)
          let w = swap_if(u64, p + 40, 5, 6)
          exchange(u64, p + 48, g)
          add(u64, p + 56, h)
          swap_if(u64, p + 64, i, j)
          return wrap(r + s * 3 + t * 5 + u * 7 + v * 11 + w * 13 + c + d + e + f + g + h + i + j + k + l + m + n + a + b)
        }

        // A counter raised three ways by every thread at once.
        export fn added(p: ptr, times: u32) {
          for i in 0..times bound 1000000 { add(u64, p, 1) }
        }
        export fn raised(p: ptr, times: u32) {
          for i in 0..times bound 1000000 {
            var was = load(u64, p)
            while swap_if(u64, p, was, wrap(was + 1)) != was bound 4294967295 { was = load(u64, p) }
          }
        }
        export fn guarded(p: ptr, times: u32) {
          for i in 0..times bound 1000000 {
            while exchange(u32, p, 1) != 0 bound 4294967295 { }
            store(u64, p + 8, wrap(load(u64, p + 8) + 1))
            store(u32, p, 0)
          }
        }

        // The store-buffer litmus. Two threads meet at each round, wait a little, then each writes its word of that round
        // and reads the other's. One's wait changes every round and the other's every 64, so the rounds pass through every
        // offset of one thread from the other. The words are lines of their own, 1024 of them in turn.
        export fn plain(mine: ptr, theirs: ptr, missed: ptr, rounds: u32, lag: u32) {
          for i in 0..rounds bound 1000000 {
            store(u32, mine, i + 1)
            while load(u32, theirs) <= i bound 4294967295 { }
            let word = 128 + (i & 1023) * 128
            var wait = (i >> (lag & 31)) & 63
            while wait > 0 bound 63 { wait = wait - 1 }
            store(u32, mine + word, i + 1)
            store(u8, missed + i, wrap(u8(if load(u32, theirs + word) <= i then 1 else wait)))
          }
        }
        export fn exchanged(mine: ptr, theirs: ptr, missed: ptr, rounds: u32, lag: u32) {
          for i in 0..rounds bound 1000000 {
            store(u32, mine, i + 1)
            while load(u32, theirs) <= i bound 4294967295 { }
            let word = 128 + (i & 1023) * 128
            var wait = (i >> (lag & 31)) & 63
            while wait > 0 bound 63 { wait = wait - 1 }
            exchange(u32, mine + word, i + 1)
            store(u8, missed + i, wrap(u8(if load(u32, theirs + word) <= i then 1 else wait)))
          }
        }
        """;

    static readonly Shared<Module> Lowered = new("the atomic operations, lowered", () => {
        var c = FrontLaws.Compile(Source);
        Assert.True(c.Succeeded, $"the atomic operations compile:\n{string.Join("\n", c.Diagnostics)}");
        return c.Modules["Atomics"].Pir!;
    });

    static readonly Shared<Native> Code = new("the atomic operations, as code", () => Native.Load(Lowered.Value, [.. Lowered.Value.Functions.Select(f => f.Name)]));

    static void Together(params Action[] bodies) {
        var threads = bodies.Select(b => new Thread(() => b())).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
    }

    static void RequireCores(int cores) {
        if (Environment.ProcessorCount < cores) {
            throw new LawFailure($"not run: an order between threads shows only on {cores} processors at once");
        }
    }

    static ulong Pick(Random rng) => rng.Next(4) switch { 0 => 0, 1 => ulong.MaxValue - (ulong)rng.Next(3), 2 => (ulong)rng.Next(3), _ => (ulong)rng.NextInt64() << rng.Next(2) };

    /// <summary>Each operation, at each width, gives the word that was there and leaves the word Interlocked leaves.</summary>
    [Law("atomic/interlocked")]
    public static void AgainstInterlocked() {
        var rng = new Random(7);
        ulong* ours = stackalloc ulong[2], theirs = stackalloc ulong[2];
        var memory = new byte[16];
        for (var i = 0; i < 100_000; i++) {
            var (was, x) = (Pick(rng), Pick(rng));
            var expected = rng.Next(2) == 0 ? was : Pick(rng);
            foreach (var (name, wide) in new[] { ("exchange32", false), ("exchange64", true), ("add32", false), ("add64", true), ("swap32", false), ("swap64", true) }) {
                for (var k = 0; k < 2; k++) {
                    ours[k] = theirs[k] = was ^ (ulong)k;
                    BitConverter.TryWriteBytes(memory.AsSpan(8 * k), ours[k]);
                }
                ref var narrow = ref *((uint*)theirs + 1);
                ref var whole = ref theirs[1];
                var compare = wide ? expected ^ 1 : (uint)(expected >> 32);
                var want = name switch {
                    "exchange32" => Interlocked.Exchange(ref narrow, (uint)x),
                    "exchange64" => Interlocked.Exchange(ref whole, x),
                    "add32" => Interlocked.Add(ref narrow, (uint)x) - (uint)x,
                    "add64" => Interlocked.Add(ref whole, x) - x,
                    "swap32" => Interlocked.CompareExchange(ref narrow, (uint)x, (uint)compare),
                    _ => Interlocked.CompareExchange(ref whole, x, compare),
                };
                long[] args = name.StartsWith("swap", StringComparison.Ordinal) ? [(long)ours, (long)compare, (long)x] : [(long)ours, (long)x];
                Assert.Equal(want, (ulong)Code.Value.Call(name, args), $"{name} of {x} on {was}: the word that was there");
                Assert.Equal((theirs[0], theirs[1]), (ours[0], ours[1]), $"{name} of {x} on {was}: the words it leaves");
                if (i < 2_000) {
                    BigInteger[][] lanes = [[0], .. args.Skip(1).Select(a => new BigInteger[] { wide ? (ulong)a : (uint)a })];
                    Assert.Equal(want, (ulong)new Interpreter(Lowered.Value, memory).Call(name, lanes)[0][0], $"{name}: the interpreter's answer");
                    Assert.Equal((theirs[0], theirs[1]), (BitConverter.ToUInt64(memory), BitConverter.ToUInt64(memory, 8)), $"{name}: the words the interpreter leaves");
                }
            }
        }
    }

    /// <summary>The same with its operands in frame slots and constants, against the interpreter.</summary>
    [Law("atomic/operands")]
    public static void Operands() {
        var rng = new Random(8);
        var words = stackalloc ulong[9];
        for (var i = 0; i < 2_000; i++) {
            var (a, b) = (Pick(rng), Pick(rng));
            var memory = new byte[72];
            for (var k = 0; k < 9; k++) {
                words[k] = k switch { 2 when rng.Next(2) == 0 => a ^ 3, 5 when rng.Next(2) == 0 => 5, 8 when rng.Next(2) == 0 => b ^ 7, _ => Pick(rng) };
                BitConverter.TryWriteBytes(memory.AsSpan(8 * k), words[k]);
            }
            var want = (ulong)new Interpreter(Lowered.Value, memory).Call("crowded", [0], [a], [b])[0][0];
            Assert.Equal(want, (ulong)Code.Value.Call("crowded", (long)words, (long)a, (long)b), $"crowded {a} {b}");
            Assert.Bytes(memory, new Span<byte>(words, 72).ToArray(), $"crowded {a} {b}: the words it leaves");
        }
    }

    /// <summary>No raise is lost, by add, by swap_if's loop, or behind a lock that exchange takes and a plain store gives back.</summary>
    [Law("atomic/contended")]
    public static void Contended() {
        RequireCores(2);
        var code = Code.Value;  // compiled here, where a failure is the law's
        const int Threads = 4, Times = 200_000;
        var words = stackalloc ulong[2];
        var at = (long)words;
        foreach (var name in new[] { "added", "raised", "guarded" }) {
            (words[0], words[1]) = (0, 0);
            Together([.. Enumerable.Repeat<Action>(() => code.Call(name, at, Times), Threads)]);
            Assert.Equal((ulong)(Threads * Times), words[name == "guarded" ? 1 : 0], $"{name} by {Threads} threads, {Times} times each");
        }
    }

    /// <summary>
    /// The store-buffer litmus (Intel SDM vol. 3 §9.2.3.4; Sewell et al., <i>x86-TSO</i>, CACM 2010): with exchange, never do
    /// both threads read before either's write is seen. That is the law, and it runs first. With plain stores both may, and
    /// seeing it is what shows that the litmus can catch an exchange that does not order. But whether two threads meet closely
    /// enough for it is the scheduler's to say, not the code's: a busy machine may show none, and then this law was not run.
    /// </summary>
    [Law("atomic/store-buffer")]
    public static void StoreBuffer() {
        RequireCores(2);
        var code = Code.Value;
        const int Rounds = 200_000, Side = (129 * 1024) + 1024;
        int Both(string name) {
            var shared = new byte[2 * Side + 4096];
            var missed = new byte[2][] { new byte[Rounds], new byte[Rounds] };
            fixed (byte* s = shared, m0 = missed[0], m1 = missed[1]) {
                // Not a whole number of pages apart: a load that shares a waiting store's low twelve address bits waits for it.
                var a = ((long)s + 4095) & ~4095L;
                var b = a + Side;
                var (x, y) = ((long)m0, (long)m1);
                Together(() => code.Call(name, a, b, x, Rounds, 0), () => code.Call(name, b, a, y, Rounds, 6));
            }
            return missed[0].Zip(missed[1]).Count(p => p.First + p.Second == 2);
        }
        for (var run = 0; run < 10; run++) {
            Assert.Equal(0, Both("exchanged"), $"rounds of {Rounds} where both threads read before either's exchange");
        }
        const int Runs = 50;
        for (var run = 0; run < Runs; run++) {
            if (Both("plain") > 0) {
                return;
            }
        }
        throw new LawFailure($"not run: no reordering observed in {Runs * Rounds} rounds of plain stores, so exchange's none shows nothing");
    }
}
