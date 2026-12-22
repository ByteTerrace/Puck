using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The heap of <c>src/std/heaps.puck</c> as machine code, on the system at hand. Drawn takes, frees and resizes go beside a model: blocks start at a multiple of 16, begin as zeros,
/// overlap no other, keep what they hold until they are freed, and all memory goes back in the end. Then four cores, each with its own heap, free each other's blocks until each has
/// freed as many as the law asks, so the frees do meet; after that no heap holds a byte. Each part is seen to fail with faults planted in the source.
/// </summary>
static unsafe class HeapLaws {
    const string Entered = """
        raw module Try
        import Heaps
        import Lists
        import Maps
        import Pages
        import Rooms

        foreign c {
          fn calloc(count: u64, bytes: u64) -> ptr
          fn system_free(block: ptr)
        }

        export fn windows(s: ptr, a: ptr, b: ptr) -> u64 {
          Pages.windows(to = &Pages.System(s), virtual_alloc = a, virtual_free = b)
          return Pages.System(s).kind
        }
        export fn linux(s: ptr, a: ptr, b: ptr, c: ptr, d: ptr) -> u64 {
          Pages.linux(to = &Pages.System(s), map = a, protect = b, advise = c, unmap = d)
          return Pages.System(s).kind
        }
        export fn sizes() -> u64 { return size(Heaps.Heap) }
        export fn open(h: ptr, s: ptr) -> u64 {
          Heaps.open(of = &Heaps.Heap(h), by = &Pages.System(s))
          return 0
        }
        export fn take(h: ptr, bytes: u64) -> ptr { return Heaps.take(of = &Heaps.Heap(h), bytes = bytes) }
        export fn resize(h: ptr, at: ptr, had: u64, bytes: u64) -> ptr {
          return Heaps.resize(of = &Heaps.Heap(h), at = at, had = had, bytes = bytes)
        }
        export fn trim(h: ptr) -> u64 {
          Heaps.trim(of = &Heaps.Heap(h))
          return Heaps.held(of = &Heaps.Heap(h))
        }
        export fn close(h: ptr) -> u64 {
          Heaps.close(of = &Heaps.Heap(h))
          return Heaps.held(of = &Heaps.Heap(h))
        }
        export fn held(h: ptr) -> u64 { return Heaps.held(of = &Heaps.Heap(h)) }

        // A list and a map that grow to `count` numbers in the heap and are given back. Returns how many of them both have.
        export fn grow(h: ptr, count: u64) -> u64 {
          let heap = &Heaps.Heap(h)
          let list = stack(Lists.List(u64))
          let map = stack(Maps.Map)
          var right: u64 = 0
          for i in 0..min(count, 1000000) {
            if not Rooms.push(to = &list, item = i * 3, from = &heap.source) { return 0 }
            if not Rooms.put(into = &map, hash = Maps.hash_u64(value = i), number = i, from = &heap.source) { return 0 }
          }
          for i in 0..min(count, 1000000) {
            let item = Lists.get(of = &list, index = i) else { return 0 }
            if item == i * 3 and Maps.find(of = &map, hash = Maps.hash_u64(value = i), same = (n) { n == i }) != none { right = wrap(right + 1) }
          }
          let items = room([u64; 0], &heap.source, list.items) else { return 0 }
          let slots = room([u64; 0], &heap.source, map.slots) else { return 0 }
          return right
        }

        fn wrong(done: ptr, cores: u64, step: u64) -> u64 {
          let _ = atomic_add(u64, done, cores)
          return step
        }

        // One of `cores` cores: puts blocks of drawn sizes that it takes from its heap into 64 shared places, and frees what lay there, until each core has freed `goal` blocks of
        // others. A block holds its length, the core that took it, and a stamp in its last word. Returns 0, or the step at which a block was not as it should be.
        export fn trade(h: ptr, core: u64, cores: u64, places: ptr, done: ptr, goal: u64) -> u64 {
          let heap = &Heaps.Heap(h)
          var draw = wrap(core * 0x9E3779B97F4A7C15 + 1)
          var others: u64 = 0
          var step: u64 = 0
          while atomic_add(u64, done, 0) < cores unbounded {
            step = wrap(step + 1)
            draw = draw ^ (draw << 13)
            draw = draw ^ (draw >> 7)
            draw = draw ^ (draw << 17)
            let kind = (draw >> 8) & 1023
            let bytes = if kind == 0 then 1500000 else if kind < 200 then 8192 else if kind < 220 then 60000 else 32 + ((draw >> 20) & 3) * 16
            let at = Heaps.take(of = &heap, bytes = bytes)
            if at == null or load(u64, at) != 0 or load(u64, at + (bytes - 8)) != 0 { return wrong(done = done, cores = cores, step = step) }
            store(u64, at, bytes)
            store(u64, at + 8, core)
            store(u64, at + (bytes - 8), u64(at) ^ bytes)
            let before = ptr(atomic_exchange(u64, places + (draw & 63) * 8, u64(at)))
            if before == null { continue }
            let had = load(u64, before)
            if had < 32 or had > 1500000 or load(u64, before + (had - 8)) != u64(before) ^ had { return wrong(done = done, cores = cores, step = step) }
            if load(u64, before + 8) != core {
              others = wrap(others + 1)
              if others == goal { let _ = atomic_add(u64, done, 1) }
            }
            Heaps.free(of = &heap, at = before, had = had)
          }
          return 0
        }

        // Runs a tape of `count` pairs, a place and a number of bytes, over and over: what lies in the place is freed, and a block of so many bytes taken and written once. The
        // blocks are the heap's, or the system's where the address of its calloc is given.
        export fn run(h: ptr, tape: ptr, count: u64, places: ptr, rounds: u64, a: ptr, f: ptr) -> u64 {
          let heap = &Heaps.Heap(h)
          for r in 0..rounds bound greatest(u32) {
            for i in 0..count bound greatest(u32) {
              let place = places + wrap(load(u64, tape + i * 16) * 16)
              let bytes = load(u64, tape + i * 16 + 8)
              let before = load(ptr, place)
              if a == null {
                if before != null { Heaps.free(of = &heap, at = before, had = load(u64, place + 8)) }
                let at = if bytes == 0 then null else Heaps.take(of = &heap, bytes = bytes)
                if at != null { store(u8, at, 1) }
                store(ptr, place, at)
              } else {
                if before != null { system_free(at = f, block = before) }
                let at = if bytes == 0 then null else calloc(at = a, count = 1, bytes = bytes)
                if at != null { store(u8, at, 1) }
                store(ptr, place, at)
              }
              store(u64, place + 8, bytes)
            }
          }
          return 0
        }
        """;

    static readonly string[] Names = ["windows", "linux", "sizes", "open", "take", "resize", "trim", "close", "held", "grow", "trade", "run"];

    public static void Heaps() => Heaps(1);

    public static void Heaps(int seed) {
        With(null, (call, system, heaps) => Console.WriteLine($"std/heaps: seed {seed}; {Walk(call, heaps, seed)}; {Trade(call, system, heaps, 300_000)}\nstd/heaps: {Timed(call, heaps)}"));
        // A block that is used again and not cleared, one that moves without what it held, blocks of others taken over in two steps, and a sleeping page that nobody tells of.
        Caught("clear(at = block + start, count = sat(bytes - start))", "", (call, _, heaps) => Walk(call, heaps, seed));
        Caught("Bytes.copy(to = to, from = at, count = same)", "", (call, _, heaps) => Walk(call, heaps, seed));
        var runs = 0;
        Caught("let list = atomic_exchange(u64, address(page.shared), 0)", "let list = page.shared\n  page.shared = 0", (call, system, heaps) => { while (runs++ < 100) Trade(call, system, heaps, 100_000); });
        Console.WriteLine($"std/heaps: a list taken over in two steps loses a block in run {runs} of 100,000 blocks a core");
        Caught("let _ = push(onto = address(Heap(heap).woken), link = address(page.told))", "", (call, system, heaps) => Trade(call, system, heaps, 20_000));
    }

    delegate long Calling(string name, params long[] a);

    static void With((string, string, string)? plant, Action<Calling, nint, nint[]> run) {
        var (native, names) = MemoryLaws.Made(Entered, Names, plant);
        using var _ = native;
        long Call(string name, params long[] a) => native.Call(names[name], a);
        var system = MemoryLaws.System(Call);
        var heaps = Enumerable.Range(0, Environment.ProcessorCount < 4 ? 2 : 4).Select(_ => (nint)NativeMemory.AllocZeroed((nuint)Call("sizes"))).ToArray();
        foreach (var h in heaps) Call("open", h, system);
        try {
            run(Call, system, heaps);
        } finally {
            foreach (var h in heaps) Call("close", h);
        }
        Assert.True(Call("take", heaps[0], 16) == 0, "a closed heap gives a block");
    }

    static void Caught(string was, string with, Action<Calling, nint, nint[]> run) {
        try {
            With(("heaps.puck", was, with), run);
        } catch (LawFailure) {
            return;
        }
        Assert.True(false, $"the heap passes with `{was}` made `{with}`");
    }

    static string Walk(Calling call, nint[] heaps, int seed) {
        var (random, h, live) = (new Random(seed), heaps[0], new List<(nint At, long Bytes, byte Mark)>());
        var (taken, stayed, moved, bytes, peak, held) = (0, 0, 0, 0L, 0L, 0L);
        long Size() => random.Next(100) switch { < 70 => random.Next(1, 257), < 90 => random.Next(257, 8193), < 98 => random.Next(8193, 200_000), _ => random.Next(200_000, 3 << 20) };
        void Checked(nint at, long had, long now, byte mark, string what) {
            Assert.True(at != 0 && at % 16 == 0, $"{what}: a block of {now} bytes lies at {at:x}");
            foreach (var o in live) Assert.True(at + now <= o.At || o.At + o.Bytes <= at, $"{what}: a block of {now} bytes at {at:x} overlaps one of {o.Bytes} at {o.At:x}");
            var all = new Span<byte>((void*)at, (int)now);
            Assert.True(all[..(int)had].IndexOfAnyExcept(mark) < 0, $"{what}: {had} bytes that stay in a block of {now} are not what was written");
            Assert.True(all[(int)had..].IndexOfAnyExcept((byte)0) < 0, $"{what}: a block of {now} bytes is not zero from byte {had} on");
        }
        void Free(int k, nint by) {
            var (at, had, mark) = live[k];
            live.RemoveAt(k);
            Checked(at, had, had, mark, $"block {taken}: freed");
            Assert.True(call("resize", by, at, had, 0) != 0, "a free gives null");
            bytes -= had;
        }
        for (var round = 0; round < 2; round++) {
            for (var step = 0; step < 30_000; step++) {
                var mark = (byte)random.Next(1, 256);
                if (live.Count < 50 || (live.Count < 600 && random.Next(100) < 40)) {
                    var now = Size();
                    var at = (nint)call("take", h, now);
                    Checked(at, 0, now, mark, $"step {step}: taken");
                    new Span<byte>((void*)at, (int)now).Fill(mark);
                    live.Add((at, now, mark));
                    (taken, bytes) = (taken + 1, bytes + now);
                } else if (random.Next(3) == 0) {
                    var k = random.Next(live.Count);
                    var (at, had, was) = live[k];
                    var now = random.Next(2) == 0 ? Size() : Math.Max(1, had + random.Next(-40, 41));
                    live.RemoveAt(k);
                    var to = (nint)call("resize", h, at, had, now);
                    Checked(to, Math.Min(had, now), now, was, $"step {step}: {had} bytes made {now}");
                    new Span<byte>((void*)to, (int)now).Fill(mark);
                    live.Add((to, now, mark));
                    (stayed, moved, bytes) = (stayed + (to == at ? 1 : 0), moved + (to == at ? 0 : 1), bytes + now - had);
                } else {
                    Free(random.Next(live.Count), round == 1 && random.Next(4) == 0 ? heaps[1] : h);  // then also through another heap, as if on another core
                }
                (peak, held) = (Math.Max(peak, bytes), Math.Max(held, call("held", h)));
            }
            while (live.Count > 0) Free(random.Next(live.Count), h);
            // Empty, it keeps `Heaps.kept` bytes, a page of 64 KiB for each of 32 classes, and the header of a segment of each kind; trimmed, nothing.
            Assert.True(round == 1 || call("held", h) <= (4 << 20) + (32 << 16) + (3 * 12288), $"an empty heap holds {call("held", h)} bytes");
            Assert.True(call("grow", h, 200_000) == 200_000, "a list or a map that grows in the heap loses a number");
            Assert.True(call("trim", h) == 0, $"a trimmed heap with no block holds {call("held", h)} bytes");
            Assert.True(call("take", h, (1L << 46) + 1) == 0 && call("take", h, 0) != 0 && call("held", h) == 0, "too many bytes are given, or none are refused");
        }
        return $"{taken} blocks taken, {moved} moved, {stayed} grown or shrunk in place, {peak >> 20} MiB live and {held >> 20} MiB held at most";
    }

    static string Trade(Calling call, nint system, nint[] heaps, long goal) {
        var shared = (long*)NativeMemory.AllocZeroed(66 * 8);
        var said = new long[heaps.Length];
        var threads = heaps.Select((h, core) => new Thread(() => said[core] = call("trade", h, core, heaps.Length, (nint)shared, (nint)(shared + 65), goal))).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        for (var k = 0; k < 64; k++) if (shared[k] != 0) call("resize", heaps[0], (nint)shared[k], *(long*)shared[k], 0);
        for (var core = 0; core < heaps.Length; core++) {
            Assert.True(said[core] == 0, $"core {core} met a wrong block at step {said[core]}");
            Assert.True(call("trim", heaps[core]) == 0, $"with every block freed, the heap of core {core} still holds {call("held", heaps[core])} bytes");
        }
        return $"{heaps.Length} cores freed {goal:N0} blocks of others each, and no heap holds a byte";
    }

    static string Timed(Calling call, nint[] heaps) {
        var c = NativeLibrary.Load(OperatingSystem.IsWindows() ? "ucrtbase.dll" : "libc.so.6");
        var (random, places, h) = (new Random(7), (nint)NativeMemory.AllocZeroed(10_000 * 16), heaps[0]);
        string Beside(string what, long[] tape, int rounds, int blocks) {
            (double Least, double Most) Of(nint a, nint f) {
                var ran = new List<double>();
                fixed (long* t = tape) {
                    for (var k = 0; k < 12; k++) {
                        var clock = Stopwatch.StartNew();
                        call("run", h, (nint)t, tape.Length / 2, places, rounds, a, f);
                        if (k > 1) ran.Add(clock.Elapsed.TotalNanoseconds / ((double)rounds * blocks));
                    }
                    var none = Enumerable.Range(0, 20_000).Select(i => i % 2 == 0 ? i / 2L : 0L).ToArray();
                    fixed (long* n = none) call("run", h, (nint)n, 10_000, places, 1, a, f);
                }
                return (ran.Min(), ran.Max());
            }
            var (own, theirs) = (Of(0, 0), Of(NativeLibrary.GetExport(c, "calloc"), NativeLibrary.GetExport(c, "free")));
            return $"{what} {own.Least:0.0} to {own.Most:0.0} ns, calloc and free {theirs.Least:0.0} to {theirs.Most:0.0} ns";
        }
        var one = Beside("48 bytes taken, written once and freed", [0, 48], 2_000_000, 1);
        var many = Beside("with 9,999 others", [.. Enumerable.Range(0, 40_000).Select(i => i % 2 == 0 ? i / 2 % 10_000 : i < 20_000 ? 48L : 0L)], 100, 10_000);
        var mix = Beside("16 bytes to 64 KiB, small ones more often, in 1,000 places", [.. Enumerable.Range(0, 40_000).Select(i => i % 2 == 0 ? random.Next(1000) : random.NextInt64(1, 16L << random.Next(random.Next(1, 14))))], 50, 20_000);
        call("trim", h);
        return $"{one}; {many}; {mix} (10 runs each)";
    }
}
