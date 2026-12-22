using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// The memory of std as machine code, on the system at hand. <c>std/arenas</c>: an arena of <c>src/std/arenas.puck</c> gives what a model of it gives,
/// address by address, over drawn takes, resizes, marks and resets: room at a multiple of 16 that is zero and overlaps no other, contents that stay
/// until the mark goes below them, memory handed back to the system. <c>std/rooms</c>: lists and maps that grow in an arena through
/// <c>src/std/rooms.puck</c> answer drawn operations as .NET's List and Dictionary do. Each is seen to fail with faults planted in the sources.
/// </summary>
static unsafe class MemoryLaws {
    /// <summary>The functions that the laws enter: each takes addresses and numbers, and answers with one.</summary>
    const string Entered = """
        raw module Try
        import Arenas
        import Lists
        import Maps
        import Memory
        import Pages
        import Rooms

        struct Pair { key: u64 = 0 at: u32 = 0 kind: u8 = 0 }
        struct Op { kind: u32 = 0 a: u32 = 0 b: u64 = 0 }

        fn yes(b: bool) -> u64 { return if b then 1 else 0 }

        export fn windows(s: ptr, a: ptr, b: ptr) -> u64 {
          Pages.windows(to = &Pages.System(s), virtual_alloc = a, virtual_free = b)
          return Pages.System(s).kind
        }
        export fn linux(s: ptr, a: ptr, b: ptr, c: ptr, d: ptr) -> u64 {
          Pages.linux(to = &Pages.System(s), map = a, protect = b, advise = c, unmap = d)
          return Pages.System(s).kind
        }
        export fn sizes() -> u64 { return (size(Arenas.Arena) << 32) | size(Pages.System) }
        export fn open(a: ptr, s: ptr, most: u64) -> u64 {
          return yes(b = Arenas.open(of = &Arenas.Arena(a), by = &Pages.System(s), most = most))
        }
        export fn over(a: ptr, at: ptr, bytes: u64) -> u64 {
          let room = view_from_pointer(&[u8], at, bytes) else { return 0 }
          Arenas.over(of = &Arenas.Arena(a), room = room)
          return 1
        }
        export fn take(a: ptr, bytes: u64) -> ptr { return Arenas.take(of = &Arenas.Arena(a), bytes = bytes) }
        export fn resize(a: ptr, at: ptr, had: u64, bytes: u64) -> ptr {
          return Arenas.resize(of = &Arenas.Arena(a), at = at, had = had, bytes = bytes)
        }
        export fn mark(a: ptr) -> u64 { return Arenas.mark(of = &Arenas.Arena(a)) }
        export fn reset(a: ptr, to: u64) -> u64 {
          Arenas.reset(of = &Arenas.Arena(a), to = to)
          return 0
        }
        export fn close(a: ptr) -> u64 {
          Arenas.close(of = &Arenas.Arena(a))
          return yes(b = Arenas.is_open(of = &Arenas.Arena(a)))
        }
        export fn held(a: ptr) -> u64 { return Arenas.held(of = &Arenas.Arena(a)) }
        export fn in_use(a: ptr) -> u64 { return Arenas.in_use(of = &Arenas.Arena(a)) }

        // Typed room through the source: `n` pairs, written, made `m` long, and what they hold then. 0 where none is given.
        export fn typed(a: ptr, n: u64, m: u64) -> u64 {
          let arena = &Arenas.Arena(a)
          let pairs = room([Pair; n], &arena.source) else { return 0 }
          var sum: u64 = 1
          for i in 0..length(pairs) bound greatest(u32) {
            let p = pairs[i]
            if p.key != 0 or p.at != 0 or p.kind != 0 { return 0 }
            pairs[i] = Pair(key = i * 3 + 1, at = 7, kind = 9)
          }
          let more = room([Pair; m], &arena.source, pairs) else { return 0 }
          for i in 0..length(more) bound greatest(u32) {
            let p = more[i]
            sum = wrap(sum * 31 + p.key + p.at + p.kind)
          }
          return sum
        }

        // A tape of operations on a list of pairs and a list of bytes that grow in the arena. Each answers into `out`.
        export fn lists(a: ptr, tape: ptr, count: u64, out: ptr) -> u64 {
          let arena = &Arenas.Arena(a)
          let ops = view_from_pointer([Op], tape, count) else { return greatest(u64) }
          let answers = view_from_pointer(&[u64], out, count) else { return greatest(u64) }
          let list = stack(Lists.List(Pair))
          let small = stack(Lists.List(u8))
          let three = stack([u8; 3])
          for i in 0..length(ops) bound greatest(u32) {
            let op = ops[i]
            let item = Pair(key = op.b, at = op.a, kind = u8(op.a & 255))
            let pairs = list.count
            let bytes = small.count
            var answer: u64 = 0
            if op.kind == 0 {
              answer = yes(b = Rooms.push(to = &list, item = item, from = &arena.source))
            } else if op.kind == 1 {
              if let gone = Lists.pop(from = &list) { answer = wrap(gone.key + gone.at + 1) }
            } else if op.kind == 2 {
              let at = op.a % (pairs + 1) else { return greatest(u64) }
              answer = yes(b = Rooms.insert(to = &list, index = at, item = item, from = &arena.source))
            } else if op.kind == 3 and pairs > 0 {
              if let gone = Lists.remove_at(from = &list, index = op.a % pairs) { answer = wrap(gone.key + gone.at + 1) }
            } else if op.kind == 4 and pairs > 0 {
              if let gone = Lists.swap_remove(from = &list, index = op.a % pairs) { answer = wrap(gone.key + gone.at + 1) }
            } else if op.kind == 5 and pairs > 0 {
              if let p = Lists.get(of = &list, index = op.a % pairs) { answer = wrap(p.key + p.at + p.kind + 1) }
            } else if op.kind == 6 {
              answer = yes(b = Rooms.push(to = &small, item = u8(op.a & 255), from = &arena.source))
            } else if op.kind == 7 {
              three[0] = u8(op.a & 255)
              three[1] = u8((op.a >> 8) & 255)
              three[2] = u8((op.a >> 16) & 255)
              answer = yes(b = Rooms.push_all(to = &small, items = three, from = &arena.source))
            } else if op.kind == 8 and bytes > 0 {
              if let b = Lists.get(of = &small, index = op.a % bytes) { answer = u64(b) + 1 }
            } else if op.kind == 9 {
              answer = yes(b = Rooms.reserve(of = &list, least = op.a % 5000, from = &arena.source))
            }
            answers[i] = answer
          }
          return (u64(list.count) << 32) | small.count
        }

        fn is_key(keys: [u64], at: u32, key: u64) -> bool {
          let k = keys[at] else { return false }
          return k == key
        }

        // A tape of operations on an index from numbers to their places in a list, and on a map from them to the step that put each last,
        // all growing in the arena. The two must agree on which numbers they hold.
        export fn maps(a: ptr, tape: ptr, count: u64, out: ptr) -> u64 {
          let arena = &Arenas.Arena(a)
          let ops = view_from_pointer([Op], tape, count) else { return greatest(u64) }
          let answers = view_from_pointer(&[u64], out, count) else { return greatest(u64) }
          let keys = stack(Lists.List(u64))
          let map = stack(Maps.Index)
          let last = stack(Maps.Map(u64, u32))
          last.seed = count
          for i in 0..length(ops) bound greatest(u32) {
            let op = ops[i]
            let key = op.b
            let hash = hash(key)
            var answer: u64 = 0
            let known = Lists.used(of = &keys)
            let step = Maps.get(of = &last, key = key) else greatest(u32)
            if op.kind == 0 {
              if let at = Maps.find(of = &map, hash = hash, same = (n) { is_key(keys = known, at = n, key = key) }) {
                answer = u64(at) + 1
              } else {
                let n = keys.count
                if n >= Maps.most { return greatest(u64) }
                if not Rooms.push(to = &keys, item = key, from = &arena.source) { return greatest(u64) }
                if not Rooms.put_number(into = &map, hash = hash, number = n, from = &arena.source) { return greatest(u64) }
              }
              if not Rooms.put(into = &last, key = key, value = i, from = &arena.source) { return greatest(u64) }
            } else if op.kind == 1 {
              if let at = Maps.find(of = &map, hash = hash, same = (n) { is_key(keys = known, at = n, key = key) }) {
                answer = u64(at) + 1
              }
            } else {
              if (Maps.remove(from = &last, key = key) else greatest(u32)) != step { return greatest(u64) }
              if let at = Maps.take(from = &map, hash = hash, same = (n) { is_key(keys = known, at = n, key = key) }) {
                answer = u64(at) + 1
              }
            }
            if op.kind != 0 and (answer != 0) != (step < i) { return greatest(u64) }
            // One more comes and one goes at each step, so that gaps are closed and not only outgrown.
            if not Rooms.put(into = &last, key = wrap(greatest(u64) - i), value = i, from = &arena.source) { return greatest(u64) }
            if i >= 3 and Maps.remove(from = &last, key = wrap(greatest(u64) - i + 3)) == none { return greatest(u64) }
            answers[i] = answer
          }
          // The entries come in the order of the keys, each put by a step before the end.
          var held: u32 = 0
          Maps.each(of = &last, do = (key, value) { if value < count { held = wrap(held + 1) } })
          if held != wrap(map.count + 3) or Maps.count(of = &last) != held { return greatest(u64) }
          return (u64(keys.count) << 32) | map.count
        }

        // The time of `rounds` rounds of `count` rooms of `bytes` bytes, each written once, and the arena emptied.
        export fn churn(a: ptr, rounds: u64, count: u64, bytes: u64) -> u64 {
          let arena = &Arenas.Arena(a)
          var sum: u64 = 0
          for r in 0..rounds bound greatest(u32) {
            for i in 0..count bound greatest(u32) {
              let at = Arenas.take(of = &arena, bytes = bytes)
              if u64(at) == 0 { return greatest(u64) }
              store(u8, at, 1)
              sum = wrap(sum + u64(at) % 16)
            }
            Arenas.reset(of = &arena, to = 0)
          }
          return sum
        }
        """;

    static readonly string[] Names = ["windows", "linux", "sizes", "open", "over", "take", "resize", "mark", "reset", "close", "held", "in_use", "typed", "lists", "maps", "churn"];

    /// <summary>The functions of <see cref="Entered"/> as machine code, with <paramref name="plant"/> in the source of a module of std where it is given.</summary>
    static Native Made((string File, string Was, string Is)? plant = null) {
        (var native, names) = Made(Entered, Names, plant);
        return native;
    }

    /// <summary>The functions <paramref name="called"/> of the module <c>Try</c> in <paramref name="entered"/> as machine code, and their full names.</summary>
    internal static (Native Native, Dictionary<string, string> Names) Made(string entered, string[] called, (string File, string Was, string Is)? plant) {
        var std = Directory.GetFiles(Path.Combine(Paths.Root, "src", "std"), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => {
            var text = File.ReadAllText(f);
            if (plant is var (file, was, with) && Path.GetFileName(f) == file) {
                Assert.True(text.Contains(was, StringComparison.Ordinal), $"the plant in {file} finds no `{was}`");
                text = text.Replace(was, with, StringComparison.Ordinal);
            }
            return new Source(f, text);
        });
        var made = new Session().Compile([new Source("entered.puck", entered), .. std], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        var tried = made.Modules["Try"].Pir!;
        string Full(string name) => tried.Functions.First(f => f.Name == name || f.Name.EndsWith("." + name, StringComparison.Ordinal)).Name;
        var native = Native.Enter([tried, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], [.. called.Select(Full)]);
        return (native, called.ToDictionary(n => n, Full));
    }

    [ThreadStatic] static Dictionary<string, string>? names;
    static long Call(Native native, string name, params long[] a) => native.Call(names![name], a);

    /// <summary>A <c>Pages.System</c> of the system at hand, in memory that the caller frees.</summary>
    static nint System(Native native) => System((name, a) => Call(native, name, a));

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

    // ---- std/arenas

    public static void Arenas() => Arenas(1);

    public static void Arenas(int seed) {
        using (var native = Made()) {
            var said = Walk(native, seed, 6000);
            Console.WriteLine($"std/arenas: seed {seed}; {said}");
            Console.WriteLine($"std/arenas: {Timed(native)}");
        }
        foreach (var plant in ArenaPlants) {
            using var native = Made(plant);
            var caught = false;
            try {
                Walk(native, seed, 6000);
            } catch (LawFailure) {
                caught = true;
            }
            Assert.True(caught, $"seed {seed}: the arena passes with `{plant.Was}` made `{plant.Is}` in {plant.File}");
        }
    }

    /// <summary>Mistakes for the sources that the walk must notice: room that is not aligned, a reset that clears nothing, a room that moves without what it held, and one that shrinks and leaves its bytes above the mark.</summary>
    static readonly (string File, string Was, string Is)[] ArenaPlants = [
        ("arenas.puck", "let start = (of.used + (aligned - 1)) / aligned * aligned", "let start = of.used"),
        ("arenas.puck", "if clear > to { Bytes.fill(to = base + to, value = 0, count = clear - to) }", ""),
        ("arenas.puck", "Bytes.copy(to = to, from = at, count = had)", ""),
        ("arenas.puck", "Bytes.fill(to = at + bytes, value = 0, count = had - bytes)", ""),
        ("arenas.puck", "let stay = min((to + kept + (Pages.page - 1)) / Pages.page * Pages.page, ready)", "let stay = ready"),
    ];

    /// <summary>One room of the model: where it starts from the base, how long it is, and the number that its bytes are made from.</summary>
    sealed record Room(long Start, long Bytes, int Number);

    static byte Byte(int number, long at) => (byte)(number * 31 + at * 7 + 1);

    /// <summary>Walks an arena from the system and one over a block of its own through drawn operations beside the model, and says what it did.</summary>
    static string Walk(Native native, int seed, int steps) {
        var sizes = Call(native, "sizes");
        var system = System(native);
        var arena = (nint)NativeMemory.AllocZeroed((nuint)(sizes >> 32));
        var block = (byte*)NativeMemory.AllocZeroed(8192 + 64);
        try {
            const long Most = 64L << 20;
            Assert.True(Call(native, "open", arena, system, Most) == 1, "an arena of 64 MiB does not open");
            Assert.True(Call(native, "held", arena) == 0 && Call(native, "in_use", arena) == 0, "a new arena holds memory");
            var first = Walked(native, arena, new Random(seed), steps, Most, system: true);
            // Emptied, it keeps little and gives zeros again.
            Call(native, "reset", arena, 0);
            Assert.True(Call(native, "in_use", arena) == 0, "an arena that is reset to 0 has bytes in use");
            Assert.True(Call(native, "held", arena) <= (1 << 20) + 4096, $"an empty arena holds {Call(native, "held", arena)} bytes");
            var again = (byte*)Call(native, "take", arena, 3 << 20);
            Assert.True(again != null && new ReadOnlySpan<byte>(again, 3 << 20).IndexOfAnyExcept((byte)0) < 0, "room taken after a reset is not zero");
            // Typed room: values that begin as zeros, kept where the room grows.
            long sum = 1;
            for (var i = 0; i < 3000; i++) sum = unchecked(sum * 31 + (i < 1000 ? i * 3 + 1 + 7 + 9 : 0));
            Assert.True(Call(native, "typed", arena, 1000, 3000) == sum, "typed room does not begin as zeros or loses its elements where it grows");
            // The range ends where it was said to, and a take that fails changes nothing.
            Assert.True(Call(native, "close", arena) == 0, "a closed arena is open");
            Assert.True(Call(native, "open", arena, system, 100000) == 1, "a small arena does not open");
            var (given, taken) = (0, 0L);
            while (Call(native, "take", arena, 4096) != 0) (given, taken) = (given + 1, taken + 4096);
            Assert.True(given == 32, $"an arena of 100,000 bytes, which is 131,072 in whole steps, gives {given} rooms of 4,096");
            var before = Call(native, "in_use", arena);
            Assert.True(Call(native, "take", arena, 1) == 0 && Call(native, "resize", arena, 0, 0, 16) == 0 && Call(native, "in_use", arena) == before, "a full arena gives room or changes");
            Call(native, "close", arena);
            Assert.True(Call(native, "take", arena, 16) == 0, "a closed arena gives room");
            Assert.True(Call(native, "open", arena, system, 0) == 0 && Call(native, "open", arena, system, 1L << 47) == 0, "an arena of no bytes or of too many opens");
            // Over room of its owner: no system, and the end of the room is the end.
            Assert.True(Call(native, "over", arena, (nint)(block + 3), 8192) == 1, "an arena over a block is not made");
            var second = Walked(native, arena, new Random(seed + 1), steps / 10, 8192 - 13, system: false);
            Call(native, "close", arena);
            return $"{first}; over a block of its own {second}";
        } finally {
            NativeMemory.Free((void*)arena);
            NativeMemory.Free((void*)system);
            NativeMemory.Free(block);
        }
    }

    static string Walked(Native native, nint arena, Random random, int steps, long most, bool system) {
        var rooms = new List<Room>();
        var marks = new List<(long Used, int Rooms)>();
        var (used, numbered, taken, moved, grown, resets, refused) = (0L, 0, 0, 0, 0, 0, 0);
        byte* origin = null;
        long Size() => random.Next(60) switch {
            < 3 => 0, < 36 => random.Next(1, 257), < 58 => system ? random.Next(257, 70000) : random.Next(1, 900), _ => system ? random.Next(70000, 3 << 20) : random.Next(1, 4000),
        };
        void Fill(Room r, long from = 0) {
            for (var i = from; i < r.Bytes; i++) origin[r.Start + i] = Byte(r.Number, i);
        }
        void Holds(Room r, long count, string when) {
            for (var i = 0L; i < count; i++) {
                if (origin[r.Start + i] != Byte(r.Number, i)) Assert.True(false, $"{when}: room {r.Number} at {r.Start} of {r.Bytes} bytes has lost its byte {i}");
            }
        }
        void Zero(long start, long count, string what) {
            if (count > 0 && new ReadOnlySpan<byte>(origin + start, checked((int)count)).IndexOfAnyExcept((byte)0) is >= 0 and var at) Assert.True(false, $"{what}: byte {at} of {count} at {start} is not zero");
        }
        long Up(long x) => (x + 15) / 16 * 16;
        for (var step = 0; step < steps; step++) {
            var what = $"step {step}";
            switch (random.Next(10)) {
                case < 5: {
                    var bytes = Size();
                    var start = Up(used);
                    var got = (byte*)Call(native, "take", arena, bytes);
                    if (start + bytes > most) {
                        Assert.True(got == null && Call(native, "in_use", arena) == used, $"{what}: {bytes} bytes are given past the end of the arena");
                        refused++;
                        break;
                    }
                    Assert.True(got != null, $"{what}: {bytes} bytes are refused at {start} of {most}");
                    origin = origin == null ? got - start : origin;
                    Assert.True(got == origin + start && (nint)got % 16 == 0, $"{what}: room lies at {got - origin}, not at {start}, or not at a multiple of 16");
                    Zero(start, bytes, $"{what}: new room");
                    var room = new Room(start, bytes, ++numbered);
                    Fill(room);
                    rooms.Add(room);
                    (used, taken) = (start + bytes, taken + 1);
                    break;
                }
                case < 7 when rooms.Count > 0: {
                    var k = random.Next(4) == 0 ? rooms.Count - 1 : random.Next(rooms.Count);
                    var (room, bytes) = (rooms[k], Size());
                    var last = room.Start + room.Bytes == used && room.Bytes > 0;
                    // A room of no bytes is taken anew; the last grows where it lies; another stays if it does not grow, and else moves.
                    var start = room.Bytes == 0 ? Up(used) : last || bytes <= room.Bytes ? room.Start : Up(used);
                    var end = room.Bytes == 0 || last || bytes > room.Bytes ? start + bytes : used;
                    var got = (byte*)Call(native, "resize", arena, (nint)(origin + room.Start), room.Bytes, bytes);
                    if (end > most) {
                        Assert.True(got == null && Call(native, "in_use", arena) == used, $"{what}: a room grows past the end of the arena");
                        refused++;
                        break;
                    }
                    Assert.True(got == origin + start, $"{what}: room {room.Number} of {room.Bytes} bytes at {room.Start} made {bytes} long lies at {got - origin}, not at {start}");
                    var same = Math.Min(room.Bytes, bytes);
                    var next = room with { Start = start, Bytes = bytes };
                    Holds(next with { Bytes = same }, same, $"{what}: resized");
                    Zero(start + same, bytes - same, $"{what}: the rest of a room that grew");
                    if (last && bytes < room.Bytes) Zero(start + bytes, room.Bytes - bytes, $"{what}: what the last room gave back");
                    Fill(next, same);
                    rooms[k] = next;
                    (used, moved, grown) = (end, moved + (start != room.Start ? 1 : 0), grown + (start == room.Start && bytes > room.Bytes ? 1 : 0));
                    break;
                }
                case 7:
                    Assert.True(Call(native, "mark", arena) == used, $"{what}: the mark is {Call(native, "mark", arena)}, not {used}");
                    marks.Add((used, rooms.Count));
                    break;
                case 8 when marks.Count > 0: {
                    var k = random.Next(marks.Count);
                    var (to, count) = marks[k];
                    marks.RemoveRange(k, marks.Count - k);
                    if (to >= used) {
                        // The last room has shrunk below this mark since: a mark above the one that stands does nothing.
                        Call(native, "reset", arena, to);
                        break;
                    }
                    // A room that was resized since may lie above the mark though it was made before it.
                    rooms.RemoveAll(r => r.Start + r.Bytes > to || r.Start >= to);
                    var held = Call(native, "held", arena);
                    Call(native, "reset", arena, to);
                    if (system) {
                        var stay = Math.Min(held, (to + (1 << 20) + 4095) / 4096 * 4096);
                        Assert.True(Call(native, "held", arena) == stay, $"{what}: after a reset to {to} the arena holds {Call(native, "held", arena)} bytes, not {stay}");
                    }
                    (used, resets) = (to, resets + 1);
                    break;
                }
                default:
                    foreach (var r in rooms) Holds(r, r.Bytes, $"{what}: looked over");
                    break;
            }
            Assert.True(Call(native, "in_use", arena) == used, $"{what}: {Call(native, "in_use", arena)} bytes are in use, not {used}");
        }
        foreach (var r in rooms) Holds(r, r.Bytes, "at the end");
        return $"{taken} rooms taken, {grown} grown where they lay, {moved} moved, {resets} resets, {refused} refused at the end of the range";
    }

    /// <summary>The time of a small room from the arena and from the system's malloc, alone on a core.</summary>
    static string Timed(Native native) {
        var sizes = Call(native, "sizes");
        var system = System(native);
        var arena = (nint)NativeMemory.AllocZeroed((nuint)(sizes >> 32));
        try {
            Assert.True(Call(native, "open", arena, system, 1L << 30) == 1, "an arena of 1 GiB does not open");
            const int Rounds = 200, Count = 10000, Bytes = 48;
            Call(native, "churn", arena, 20, Count, Bytes);
            var best = double.MaxValue;
            for (var k = 0; k < 7; k++) {
                var clock = Stopwatch.StartNew();
                Assert.True(Call(native, "churn", arena, Rounds, Count, Bytes) != -1, "the arena is full");
                best = Math.Min(best, clock.Elapsed.TotalNanoseconds / (Rounds * Count));
            }
            var kept = new void*[Count];
            var system2 = double.MaxValue;
            for (var k = 0; k < 7; k++) {
                var clock = Stopwatch.StartNew();
                for (var r = 0; r < Rounds; r++) {
                    for (var i = 0; i < Count; i++) {
                        kept[i] = NativeMemory.AllocZeroed(Bytes);
                        *(byte*)kept[i] = 1;
                    }
                    for (var i = 0; i < Count; i++) NativeMemory.Free(kept[i]);
                }
                system2 = Math.Min(system2, clock.Elapsed.TotalNanoseconds / (Rounds * Count));
            }
            Call(native, "close", arena);
            return $"a room of {Bytes} bytes that is zero, written once and freed with {Count - 1} others, takes {best:0.0} ns from an arena and {system2:0.0} ns from the system's calloc and free (the least of 7 runs of {Rounds * Count:N0})";
        } finally {
            NativeMemory.Free((void*)arena);
            NativeMemory.Free((void*)system);
        }
    }

    // ---- std/rooms

    public static void Rooms() => Rooms(1);

    public static void Rooms(int seed) {
        using (var native = Made()) {
            Console.WriteLine($"std/rooms: seed {seed}; {Taped(native, seed, 40000)}");
        }
        foreach (var plant in RoomPlants) {
            using var native = Made(plant);
            var caught = false;
            try {
                Taped(native, seed, 40000);
            } catch (LawFailure) {
                caught = true;
            }
            Assert.True(caught, $"seed {seed}: lists and maps that grow pass with `{plant.Was}` made `{plant.Is}` in {plant.File}");
        }
    }

    /// <summary>Mistakes that the tapes must notice: a list that grows into too little room, a map that is not given more room, and an arena that moves a room without what it held.</summary>
    static readonly (string File, string Was, string Is)[] RoomPlants = [
        ("rooms.puck", "if not reserve(of = &to, least = u64(to.count) + 1, from = &from) { return false }\n  return Lists.push(to = &to, item = item)", "if not reserve(of = &to, least = u64(to.count), from = &from) { return false }\n  return Lists.push(to = &to, item = item)"),
        ("rooms.puck", "least = (u64(into.count) + 1) * 2", "least = u64(into.count) / 2"),
        ("maps.puck", "into = &of.index, hash = hash(entry.key, of.seed), number = at", "into = &of.index, hash = hash(entry.key), number = at"),
        ("arenas.puck", "Bytes.copy(to = to, from = at, count = had)", ""),
    ];

    static string Taped(Native native, int seed, int count) {
        var sizes = Call(native, "sizes");
        var system = System(native);
        var arena = (nint)NativeMemory.AllocZeroed((nuint)(sizes >> 32));
        var tape = (uint*)NativeMemory.AllocZeroed((nuint)count, 16);
        var answers = (ulong*)NativeMemory.AllocZeroed((nuint)count, 8);
        try {
            Assert.True(Call(native, "open", arena, system, 1L << 30) == 1, "an arena of 1 GiB does not open");
            var random = new Random(seed);
            // Lists: pairs and bytes beside what List gives.
            var (pairs, bytes) = (new List<(ulong Key, uint At)>(), new List<byte>());
            var expected = new ulong[count];
            for (var i = 0; i < count; i++) {
                var (kind, a, b) = ((uint)(random.Next(100) switch { < 40 => 0, < 48 => 1, < 58 => 2, < 64 => 3, < 70 => 4, < 80 => 5, < 90 => 6, < 94 => 7, < 99 => 8, _ => 9 }), (uint)random.Next(), (ulong)random.NextInt64());
                (tape[4 * i], tape[4 * i + 1], *(ulong*)(tape + 4 * i + 2)) = (kind, a, b);
                ulong Gone((ulong Key, uint At) p) => unchecked(p.Key + p.At + 1);
                switch (kind) {
                    case 0: pairs.Add((b, a)); expected[i] = 1; break;
                    case 1 when pairs.Count > 0: expected[i] = Gone(pairs[^1]); pairs.RemoveAt(pairs.Count - 1); break;
                    case 2: pairs.Insert((int)(a % (uint)(pairs.Count + 1)), (b, a)); expected[i] = 1; break;
                    case 3 when pairs.Count > 0: { var at = (int)(a % (uint)pairs.Count); expected[i] = Gone(pairs[at]); pairs.RemoveAt(at); break; }
                    case 4 when pairs.Count > 0: { var at = (int)(a % (uint)pairs.Count); expected[i] = Gone(pairs[at]); pairs[at] = pairs[^1]; pairs.RemoveAt(pairs.Count - 1); break; }
                    case 5 when pairs.Count > 0: { var p = pairs[(int)(a % (uint)pairs.Count)]; expected[i] = unchecked(p.Key + p.At + (p.At & 255) + 1); break; }
                    case 6: bytes.Add((byte)a); expected[i] = 1; break;
                    case 7: bytes.AddRange([(byte)a, (byte)(a >> 8), (byte)(a >> 16)]); expected[i] = 1; break;
                    case 8 when bytes.Count > 0: expected[i] = bytes[(int)(a % (uint)bytes.Count)] + 1UL; break;
                    case 9: expected[i] = 1; break;
                }
            }
            var ended = Call(native, "lists", arena, (nint)tape, count, (nint)answers);
            for (var i = 0; i < count; i++) Assert.True(answers[i] == expected[i], $"seed {seed}, lists: operation {i} of kind {tape[4 * i]} answers {answers[i]}, and List gives {expected[i]}");
            Assert.True(ended == ((long)pairs.Count << 32 | (uint)bytes.Count), $"seed {seed}, lists: {ended >> 32} pairs and {ended & uint.MaxValue} bytes are left, and List has {pairs.Count} and {bytes.Count}");
            var listed = Call(native, "in_use", arena);
            Call(native, "reset", arena, 0);
            // Maps: numbers to the places where they were first put, beside what Dictionary gives.
            var (places, next) = (new Dictionary<ulong, uint>(), 0u);
            for (var i = 0; i < count; i++) {
                var (kind, b) = ((uint)(random.Next(100) switch { < 55 => 0, < 85 => 1, _ => 2 }), (ulong)random.Next(count / 3));
                (tape[4 * i], tape[4 * i + 1], *(ulong*)(tape + 4 * i + 2)) = (kind, 0, b);
                expected[i] = places.TryGetValue(b, out var at) ? at + 1UL : 0;
                if (kind == 0 && expected[i] == 0) places[b] = next++;
                if (kind == 2) places.Remove(b);
            }
            ended = Call(native, "maps", arena, (nint)tape, count, (nint)answers);
            Assert.True(ended != -1, $"seed {seed}, maps: the arena gives no room");
            for (var i = 0; i < count; i++) Assert.True(answers[i] == expected[i], $"seed {seed}, maps: operation {i} of kind {tape[4 * i]} on {*(ulong*)(tape + 4 * i + 2)} answers {answers[i]}, and Dictionary gives {expected[i]}");
            Assert.True(ended == ((long)next << 32 | (uint)places.Count), $"seed {seed}, maps: {ended >> 32} keys were put and {ended & uint.MaxValue} are in the map, and Dictionary says {next} and {places.Count}");
            var mapped = Call(native, "in_use", arena);
            Call(native, "close", arena);
            return $"{count} operations on two lists agree with List, which end with {pairs.Count} pairs and {bytes.Count} bytes in {listed:N0} bytes of arena; {count} on a map agree with Dictionary, which ends with {places.Count} of {next} keys in {mapped:N0} bytes";
        } finally {
            NativeMemory.Free(tape);
            NativeMemory.Free(answers);
            NativeMemory.Free((void*)arena);
            NativeMemory.Free((void*)system);
        }
    }
}
