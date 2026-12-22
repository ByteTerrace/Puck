using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The heap of <c>src/std/memory/heaps.puck</c> as machine code, on the system at hand. Drawn takes, frees and resizes go beside a model: blocks start at a multiple of 16, begin as zeros,
/// overlap no other, keep what they hold until they are freed, and all memory goes back in the end. Then four cores, each with its own heap, free each other's blocks until each has
/// freed as many as the law asks, so the frees do meet; after that no heap holds a byte.
/// </summary>
static unsafe class HeapLaws {
    const string Entered = """
        raw module Try
        import Heaps
        import Pages

        export fn sizes() -> u64 { return size(Heaps.Heap) }
        export fn open(h: ptr, s: ptr) -> u64 {
          Heaps.open(of = &Heaps.Heap(h), by = &Pages.System(s))
          return 0
        }
        export fn free(h: ptr, at: ptr, had: u64) -> u64 {
          Heaps.free(of = &Heaps.Heap(h), at = at, had = had)
          return 0
        }
        export fn trim(h: ptr) -> u64 {
          Heaps.trim(of = &Heaps.Heap(h))
          return Heaps.held(of = &Heaps.Heap(h))
        }
        // Closes a heap. Returns what it holds then, or 1 if it still gives a block.
        export fn close(h: ptr) -> u64 {
          let heap = &Heaps.Heap(h)
          heap.close()
          return if heap.take(16) == null then Heaps.held(of = &heap) else 1
        }

        struct Block { room: &[u8] mark: u8 }

        // Whether [room] starts at a multiple of 16, overlaps none of [live], and is zero from the byte [had] on and [mark] before. Then it is filled with [now].
        fn right(live: [Block], room: &[u8], had: u64, mark: u8, now: u8) -> bool {
          let start = u64(address(room))
          let end = wrap(start + length(room))
          if start % 16 != 0 { return false }
          for i in 0..length(live) {
            let from = u64(address(live[i].room))
            if start < wrap(from + length(live[i].room)) and from < end { return false }
          }
          for i in 0..length(room) {
            if room[i] != (if i < had then mark else 0) { return false }
            room[i] = now
          }
          return true
        }

        // Takes blocks, makes them longer and shorter and frees them, all through `room` and in the second round now and then through [other], as if on another core. Returns 0,
        // or the step at which a block was not as it should be, and past 1,000,000 what the heap holds is not right.
        export fn walk(h: ptr, other: ptr, seed: u64, steps: u64) -> u64 {
          let heap = &Heaps.Heap(h)
          let far = &Heaps.Heap(other)
          let live = stack([Block; 600])
          for round in 0..2u64 {
            var count: u32 in 0..=600 = 0
            for i in 0..min(steps, 1000000) {
              let draw = hash(wrap(seed + i * 2 + round))
              let kind = draw % 64
              let most: u64 = if kind < 45 then 256 else if kind < 58 then 8192 else if kind < 63 then 200000 else 3 << 20
              let size = (draw >> 32) % most + 1
              let now = u8((draw >> 8) & 255) | 1
              if count < 50 or (count < 600 and (draw >> 6) % 5 < 2) {
                let made = room([u8; size], &heap.source) else { return i + 1 }
                if not right(live = live[0..count], room = made, had = 0, mark = 0, now = now) { return i + 1 }
                live[count] = Block(room = made, mark = now) else { return i + 1 }
                count += 1
                continue
              }
              if count == 0 { return i + 1 }
              let k = (draw >> 16) % count
              let was = live[k].room
              let had = length(was)
              let mark = live[k].mark
              count -= 1
              live[k] = live[count]
              if (draw >> 6) % 3 == 0 {
                let long = if draw & (1 << 30) == 0 then size else max(sat(had + (draw >> 32) % 81 - 40), 1)
                let made = room([u8; long], &heap.source, was) else { return i + 1 }
                if not right(live = live[0..count], room = made, had = had, mark = mark, now = now) { return i + 1 }
                live[count] = Block(room = made, mark = now) else { return i + 1 }
                count += 1
              } else {
                if not right(live = live[0..count], room = was, had = had, mark = mark, now = now) { return i + 1 }
                let _ = room([u8; 0], if round == 1 and draw & (3 << 28) == 0 then &far.source else &heap.source, was) else { return i + 1 }
              }
            }
            for i in 0..count { let _ = room([u8; 0], &heap.source, live[i].room) else { return 1000001 } }
            // Empty, it keeps `Heaps.kept` bytes, a page of 64 KiB for each of 32 classes, and the header of a segment of each kind; trimmed, nothing.
            if round == 0 and Heaps.held(of = &heap) > Heaps.kept + (32 << 16) + 3 * 12288 { return 1000002 }
            heap.trim()
            if Heaps.held(of = &heap) != 0 { return 1000003 }
            if heap.take((1 << 46) + 1) != null or heap.take(0) == null or Heaps.held(of = &heap) != 0 { return 1000004 }
          }
          return 0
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
        """ + MemoryLaws.Systems;

    static readonly string[] Names = ["windows", "linux", "sizes", "open", "free", "trim", "close", "walk", "trade"];

    public static void Heaps() => Heaps(1, 5_000, 100_000);

    public static void Heaps(int seed) => Heaps(seed, 30_000, 300_000);

    static void Heaps(int seed, int steps, long goal) {
        var (native, names) = MemoryLaws.Made(Entered, Names);
        using var _ = native;
        long Call(string name, params long[] a) => native.Call(names[name], a);
        var system = MemoryLaws.System(Call);
        var heaps = Enumerable.Range(0, Environment.ProcessorCount < 4 ? 2 : 4).Select(_ => (nint)NativeMemory.AllocZeroed((nuint)Call("sizes"))).ToArray();
        foreach (var h in heaps) Call("open", h, system);
        var step = Call("walk", heaps[0], heaps[1], seed, steps);
        Assert.True(step == 0, $"seed {seed}: `walk` stops at step {step}");
        Trade(Call, heaps, goal);
        foreach (var h in heaps) Assert.True(Call("close", h) == 0, "a closed heap holds memory or gives a block");
    }

    delegate long Calling(string name, params long[] a);

    static void Trade(Calling call, nint[] heaps, long goal) {
        var shared = (long*)NativeMemory.AllocZeroed(66 * 8);
        var said = new long[heaps.Length];
        var threads = heaps.Select((h, core) => new Thread(() => said[core] = call("trade", h, core, heaps.Length, (nint)shared, (nint)(shared + 65), goal))).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        for (var k = 0; k < 64; k++) if (shared[k] != 0) call("free", heaps[0], (nint)shared[k], *(long*)shared[k]);
        for (var core = 0; core < heaps.Length; core++) {
            Assert.True(said[core] == 0, $"core {core} met a wrong block at step {said[core]}");
            Assert.True(call("trim", heaps[core]) == 0, $"with every block freed, the heap of core {core} still holds memory");
        }
    }
}
