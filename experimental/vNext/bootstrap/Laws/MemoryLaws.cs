using System.Runtime.InteropServices;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// The arena of <c>src/std/memory/arenas.puck</c> on memory of the system at hand, as machine code: what a property beside it cannot ask, since it has no
/// system. Room is zero and holds what is written to its end, a reset hands back all but what it keeps, and the range ends where it was said to.
/// </summary>
static unsafe class MemoryLaws {
    /// <summary>Two functions that make a system of the addresses of its own functions, for a module that imports Pages.</summary>
    internal const string Systems = """


        export fn windows(s: ptr, a: ptr, b: ptr) -> u64 {
          Pages.windows(to = &Pages.System(s), virtual_alloc = a, virtual_free = b)
          return Pages.System(s).kind
        }
        export fn linux(s: ptr, a: ptr, b: ptr, c: ptr, d: ptr) -> u64 {
          Pages.linux(to = &Pages.System(s), map = a, protect = b, advise = c, unmap = d)
          return Pages.System(s).kind
        }
        """;

    const string Entered = """
        raw module Try
        import Arenas
        import Bytes
        import Pages

        // Whether [bytes] bytes from [at] are zero. Then they are written, so that what comes back must have been cleared.
        fn fresh(at: ptr, bytes: u64) -> bool {
          let room = view_from_pointer(&[u8], at, bytes) else { return false }
          if any(for byte in room where byte != 0) { return false }
          Bytes.fill(to = at, value = 255, count = bytes)
          return true
        }

        // Returns 0, or the number of the first thing that is not so.
        export fn walk(s: ptr, seed: u64, steps: u64) -> u64 {
          let by = &Pages.System(s)
          let arena = stack(Arenas.Arena)
          let most: u64 = 1 << 26
          if not arena.open(by = &by, most = most) or arena.held() != 0 or arena.in_use() != 0 { return 1 }
          for i in 0..min(steps, 1000000) {
            let draw = hash(wrap(seed + i))
            let used = arena.mark()
            if draw % 8 == 0 {
              let to = (draw >> 8) % (used + 1)
              let stay = min((to + Arenas.kept + (Pages.page - 1)) / Pages.page * Pages.page, arena.held())
              arena.reset(to)
              if to < used and (arena.in_use() != to or arena.held() != stay) { return 2 }
              continue
            }
            let bytes = (draw >> 8) % (if draw % 8 == 1 then 3 << 20 else 70000)
            let start = (used + 15) / 16 * 16
            let at = arena.take(bytes)
            if start + bytes > most {
              if at != null or arena.in_use() != used { return 3 }
            } else if at != arena.base + start or arena.held() < arena.in_use() or not fresh(at = at, bytes = bytes) {
              return 4
            }
          }
          arena.reset(0)
          if arena.held() > Arenas.kept or not fresh(at = arena.take(3 << 20), bytes = 3 << 20) { return 5 }
          arena.close()
          if arena.is_open() or arena.take(16) != null { return 6 }

          // 100,000 bytes are 131,072 in whole steps, and all of them can be used.
          if not arena.open(by = &by, most = 100000) { return 7 }
          for _ in 0..32 { if not fresh(at = arena.take(4096), bytes = 4096) { return 8 } }
          if arena.take(1) != null or arena.in_use() != 131072 { return 9 }
          arena.close()
          if arena.open(by = &by, most = 0) or arena.open(by = &by, most = 1 << 47) { return 10 }

          // An arena at the start of its own room.
          let own = Arenas.root(by = &by, most = 1 << 20, bytes = 5000)
          if own == null or u64(own) % Pages.step != 0 { return 11 }
          let root = &Arenas.Arena(own)
          if root.base != own or root.source.of != own or root.in_use() != 5000 or not fresh(at = root.take(70000), bytes = 70000) { return 12 }
          root.close()
          if Arenas.root(by = &by, most = 1 << 16, bytes = 65537) != null or Arenas.root(by = &by, most = 1 << 16, bytes = 8) != null { return 13 }
          return 0
        }
        """ + Systems;

    public static void Arenas() => Arenas(1);

    public static void Arenas(int seed) {
        var (native, names) = Made(Entered, ["windows", "linux", "walk"]);
        using var _ = native;
        long Call(string name, params long[] a) => native.Call(names[name], a);
        var system = System(Call);
        var wrong = Call("walk", system, seed, 6000);
        NativeMemory.Free((void*)system);
        Assert.True(wrong == 0, $"seed {seed}: what `walk` counts as {wrong} is not so");
    }

    /// <summary>The functions <paramref name="called"/> of the module <c>Try</c> in <paramref name="entered"/> as machine code, and their full names.</summary>
    internal static (Native Native, Dictionary<string, string> Names) Made(string entered, string[] called) {
        var made = MappedModules.Tried(entered, "src/std");
        var tried = made.Modules["Try"].Pir!;
        string Full(string name) => tried.Functions.First(f => f.Name == name || f.Name.EndsWith("." + name, StringComparison.Ordinal)).Name;
        var native = Native.Enter([tried, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], [.. called.Select(Full)]);
        return (native, called.ToDictionary(n => n, Full));
    }

    /// <summary>A <c>Pages.System</c> of the system at hand, in memory that the caller frees.</summary>
    internal static nint System(Func<string, long[], long> call) {
        var system = (nint)NativeMemory.AllocZeroed(64);
        long kind;
        if (OperatingSystem.IsWindows()) {
            var kernel = NativeLibrary.Load("kernel32.dll");
            kind = call("windows", [system, NativeLibrary.GetExport(kernel, "VirtualAlloc"), NativeLibrary.GetExport(kernel, "VirtualFree")]);
        } else {
            var libc = NativeLibrary.Load("libc.so.6");
            kind = call("linux", [system, NativeLibrary.GetExport(libc, "mmap"), NativeLibrary.GetExport(libc, "mprotect"), NativeLibrary.GetExport(libc, "madvise"), NativeLibrary.GetExport(libc, "munmap")]);
        }
        Assert.True(kind == (OperatingSystem.IsWindows() ? 1 : 2), $"the system is not taken: kind {kind}");
        return system;
    }
}
