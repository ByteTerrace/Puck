using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks that a loop whose steps run in ranges on several cores (<see cref="Compiler.Split"/>) leaves the same bits as the loop as written.
/// </summary>
/// <remarks>
/// <see cref="Ranges"/> interprets each loop as written, then its ranges with a drawn number of steps, in a drawn order and at drawn places, over drawn numbers.
/// <see cref="Machine"/> runs the machine code of the ranges with the stub's own team on one, two, four and eight cores, where now and then a helper takes its time.
/// </remarks>
public static unsafe class CoresLaws {
    const string Source = """
        module Loops

        export fn fill(to: &[u32; 200], from: [u32; 200]) {
          for i in 0..200 { to[i] = wrap(from[i] * 3 + i) }
        }

        export fn sums(to: &[u32; 200], from: [u32; 200]) -> u32 {
          var many: u32 in 0..=200 = 0
          var least = 4000000000u32
          var most = 7u32
          var odd = false
          for i in 0..200 {
            let x = from[i]
            to[i] = x / 2
            if x % 7 < 3 { many += 1 }
            least = min(least, x)
            most = max(most, x)
          }
          return wrap(many * 1000003 + least * 31 + most)
        }

        export fn lanes(to: &[u32; 200], from: [u32; 200]) -> u32 {
          var sum = u32x3(0)
          var least = u32x2(~0u32)
          for i in 0..200 {
            let x = from[i]
            sum = wrap(sum + (x, i, x & 7))
            least = min(least, (x, 200 - i))
            to[i] = x
          }
          return wrap(sum.x + sum.y * 3 + sum.z * 5 + least.x + least.y)
        }

        export fn counted(to: &[u32; 200], from: [u32; 200], n: u32 in 0..=200) -> u64 {
          var all: u64 = 5
          for i in 0..n {
            to[i] = from[i] ^ i
            all = wrap(all + from[i])
          }
          return all
        }

        export fn later(to: &[u32; 200], first: u32 in 0..=200, n: u32 in 0..=200) -> u32 {
          var last = 9u32
          for i in first..n {
            to[i] = wrap(to[i] * 3 + i)
            last = to[i]
          }
          return last
        }

        export fn numbered(to: &[u32; 200], from: [u32; 200]) -> u32 {
          var count = 4294967200u32
          for i in 0..200 {
            to[i] = count ^ from[i]
            count = wrap(count + 3)
          }
          return count
        }

        export fn scratch(to: &[u32; 200], from: [u32; 200]) {
          for i in 0..200 {
            let near = stack([u32; 9])
            for k in 0..from[i] % 9 { near[k] = wrap(from[(i + k) % 200] * k) }
            var sum = 0u32
            for k in 0..9 { sum = wrap(sum + near[k]) }
            to[i] = sum
          }
        }

        export fn left(to: &[u32; 200], from: [u32; 200]) -> bool {
          let next = stack([u32; 200])
          for i in 0..200 {
            if from[i] % 64 == 9 { return false }
            next[i] = wrap(from[i] * 5 + 1)
          }
          for i in 0..200 { to[i] = next[i] }
          return true
        }

        export fn found(from: [u32; 200], n: u32 in 0..=200) -> u32 {
          var at = 1000u32
          for i in 0..n {
            if from[i] % 32 == 9 {
              at = i
              break
            }
          }
          return at
        }

        export fn flood(to: &[[u8; 40]; 20], from: [[u8; 40]; 20]) {
          for y in 0..20 {
            for x in 0..40 {
              let own = from[y][x]
              let up = if y > 0 and own & 1 == 1 then from[y - 1][x] else 0
              let down = from[y + 1][x] else 0
              let left = from[y][x - 1] else 0
              to[y][x] = if own > 250 then 7 else max(own / 2, max(min(up, down), sat(left - 1)))
            }
          }
        }

        export fn smoke(to: &[u8; 800], from: [u8; 800]) {
          for i in 0..800 { to[i] = if from[i] > to[i] then sat(to[i] + 3) else min(from[i], 200) ^ 1 }
        }

        export fn wrong(to: &[u32; 200], from: [u32; 200]) -> u32 {
          for i in 0..200 {
            if from[i] % 64 == 9 { return i }
            var k = from[i] % 70
            while k > 0 bound 66 { k -= 1 }
          }
          return 200
        }

        export fn asked(from: [u32; 200], n: u32 in 0..=200) -> u32 {
          let goal = n * 3
          var at = 0u32
          var sum = 0u32
          while at < goal bound 199 {
            sum = wrap(sum + (from[at] ^ at))
            at += 1
          }
          return wrap(sum + at)
        }

        export fn beside(from: [u32; 200], n: u32 in 0..=200) -> u32 {
          var next = 0u32
          var at = 150u32
          var sum = 0u32
          while next < n bound 199 {
            sum = wrap(sum + (from[at % 200] ^ at))
            at = wrap(at + 1)
            next = at
          }
          return wrap(sum + at)
        }
        """;

    /// <summary>Loops of which a step is proved to stay in the memory only because an earlier one would have left. They may be split only if no step after that one trusts it.</summary>
    const string Past = """
        module Loops

        export fn walked(from: [u32; 200]) -> u32 {
          var at: u32 in 0..=199 = 100
          for step in 0..800 {
            if from[at] % 64 == 9 { break }
            if at == 199 { break }
            at += 1
          }
          return at
        }

        export fn held(from: [u32; 200]) -> u32 {
          var at: u32 in 0..=199 = 100
          for step in 0..800 {
            let own = stack([u32; 2])
            own[0] = at
            if from[at] % 64 == 9 { break }
            if own[0] >= 199 { break }
            at = own[0] + 1
          }
          return at
        }
        """;

    /// <summary>A loop whose steps meet eight apart, which no order but its own runs right.</summary>
    const string Met = """
        module Loops

        export fn met(to: &[u32; 200], from: [u32; 200]) {
          for i in 0..200 { to[i] = wrap((if i >= 8 then to[i - 8] else 0) + from[i]) }
        }
        """;

    /// <summary>Loops that a step leaves because of what it counts. A step after that one would read past <c>from</c>, or divide by zero, though every step in its order is proved not to.</summary>
    const string Counting = """
        module Loops

        export fn beside(from: [u32; 200]) -> u32 {
          var at: u32 in 0..=199 = 0
          for i in 0..5000 {
            if from[at] == 9 or at == 199 { break }
            at += 1
          }
          return at
        }

        export fn itself(from: [u32; 200], n: u32 in 0..=5000) -> u32 {
          var at: u32 in 0..=199 = 0
          while at < n bound 5000 {
            if from[at] == 9 { break }
            if at == 199 { break }
            at += 1
          }
          return at
        }

        export fn shares(from: [u32; 200]) -> u32 {
          var left: u32 in 1..=100 = 100
          for i in 0..5000 {
            if from[0] / left > from[1] { break }
            if left < 2 { break }
            left -= 1
          }
          return left
        }
        """;

    public static void Ranges() {
        Run(1, 60);
        var counting = Compiled(Counting);
        foreach (var name in new[] { "beside", "itself", "shares" }) {
            var tried = Compiler.Split.Run(counting, (f, l) => f.Name == name && Apart.Of(counting, f, l, faults: true) is Apart.Free free ? (free, 1) : null);
            Assert.True(tried.Loops.All(l => l.Steps is null), $"`{name}` runs in ranges, and a step behind the one that leaves trusts what it counts");
        }
        Assert.True(Differs(Met, "met", new Random(1), 60, new([], [], [], [], false)) is not null, "steps that meet eight apart were called free, and no order of their ranges showed it");
    }

    public static void Run(int seed, int runs) {
        var rng = new Random(seed);
        Kept();
        Drawn(rng, 25 * runs);
        foreach (var name in new[] { "fill", "sums", "lanes", "counted", "later", "numbered", "scratch", "left", "found", "flood", "smoke", "wrong", "asked", "beside" }) {
            Assert.True(Differs(Source, name, rng, runs) is null, Differs(Source, name, new Random(seed), runs) ?? $"`{name}` differs in some run of seed {seed}");
        }
        foreach (var name in new[] { "walked", "held" }) {
            Assert.True(Differs(Past, name, new Random(seed), runs, whole: true) is null, Differs(Past, name, new Random(seed), runs, whole: true) ?? "");
        }
    }

    /// <summary>
    /// Whether a session that keeps what it decided about a function makes the image that a build from nothing makes, when another function calls the same ones more or less often: then they are
    /// put in or not. With twenty turns inside, that alone decided whether the loop was worth several cores.
    /// </summary>
    static void Kept() {
        static Source Text(int calls) => new("pair.puck", $$"""
            module Pair

            export state { a: [u64; 512] b: [u64; 512] c: u64 = 0 }

            fn mix(x: u64, k: u64) -> u64 {
              var y = wrap(x * 6364136223846793005 + k)
              y = y ^ (y >> 29)
              y = wrap(y * 1442695040888963407 + k)
              y = y ^ (y >> 31)
              y = wrap(y * 2862933555777941757 + k)
              y = y ^ (y >> 27)
              y = wrap(y * 3202034522624059733 + k)
              y = y ^ (y >> 33)
              y = wrap(y * 3935559000370003845 + k)
              return y ^ (y >> 28)
            }

            fn all(from: [u64; 512], to: &[u64; 512]) {
              for i in 0..512 {
                var y = mix(x = from[i] | 1, k = 1)
                for k in 0..20 { y = wrap(y * 6364136223846793005 + k) ^ 5 }
                y = mix(x = y, k = 2)
                for k in 0..20 { y = wrap(y * 6364136223846793005 + k) ^ 9 }
                to[i] = mix(x = y, k = 3)
              }
            }

            tick {
              all(from = a, to = b)
              {{string.Join("\n  ", Enumerable.Range(0, calls).Select(k => $"c = mix(x = c, k = {k + 3})"))}}
            }

            """.ReplaceLineEndings("\n"));
        static Digest Image(Session s, int calls) {
            var c = s.Compile([Text(calls)], false);
            Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
            return c.Modules["Pair"].Image;
        }
        var kept = new Session();
        foreach (var calls in new[] { 1, 14, 20, 0, 5 }) Assert.Equal(Image(new Session(), calls), Image(kept, calls), $"with {calls} calls beside the loop, the image from nothing and that of a session");
    }

    /// <summary>
    /// Splits each loop of <c>front/apart</c>'s that is free, drawn with indices of any kind, carried values, early ends and views that overlap now and then, and runs its ranges in a drawn order
    /// against the loop as written. Where the views do overlap, the check in front has to find it.
    /// </summary>
    static void Drawn(Random rng, int loops) {
        var split = 0;
        for (var k = 0; k < loops; k++) {
            var text = ApartLaws.Drawn(rng, guarded: k % 3 == 0);
            var written = Pir.Parser.Parse(text);
            var (ranged, all) = Compiler.Split.Run(written, (f, l) => Apart.Of(written, f, l, faults: true) is Apart.Free free ? (free, 1) : null);
            if (!all.Any(l => l.Steps is not null)) continue;
            Verifier.Verify(ranged);
            split++;
            foreach (var shift in new[] { 0, rng.Next(-40, 41), 200 }) {
                BigInteger[][] args = [[1024], [1024 + 4 * shift]];
                var memory = ApartLaws.Memory(rng);
                var (plain, parted) = ((byte[])memory.Clone(), (byte[])memory.Clone());
                var want = new Interpreter(written, plain).Call("f", args);
                var grain = rng.Next(1, 5);
                var got = new Interpreter(ranged, parted) { Ranges = (count, _) => Shuffled(rng, count, grain) }.Call("f", args);
                Assert.True(want[0][0] == got[0][0] && plain.AsSpan().SequenceEqual(parted), $"with b {shift} numbers from a and {grain} steps in a range the loop gives {want[0][0]}, and its ranges {got[0][0]}:\n{text}\n{Printer.Print(ranged)}");
            }
        }
        Assert.True(split > loops / 10, $"only {split} of {loops} drawn loops were split");
        Console.WriteLine($"cores/ranges: {split} of {loops} drawn loops split, each run on three memories");
    }

    static IEnumerable<(uint, uint, uint)> Shuffled(Random rng, uint count, int grain) {
        var ranges = Enumerable.Range(0, (int)(count + grain - 1) / grain).Select(k => ((uint)(k * grain), (uint)Math.Min(count, (k + 1) * grain), (uint)rng.Next(Pir.Split.Places))).ToArray();
        rng.Shuffle(ranges);
        return ranges;
    }

    internal static Module Compiled(string source) {
        var c = new Session().Compile([new Source("loops.puck", source)], false);
        Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
        return c.Modules["Loops"].Pir!;
    }

    /// <summary>Two arrays of 200 numbers, of which some leave a loop and some let a step fault.</summary>
    static byte[] Numbers(Random rng) {
        var memory = new byte[1600];
        var often = rng.Next(2, 60);
        for (var i = 0; i < 400; i++) BitConverter.GetBytes((uint)(rng.Next(often) == 0 ? rng.NextInt64(1L << 32) : rng.Next(1000) * 2240)).CopyTo(memory, 4 * i);
        return memory;
    }

    /// <summary>Runs <paramref name="name"/> as written and in ranges, and returns what differs, or <see langword="null"/>. <paramref name="free"/> stands for what <see cref="Apart"/> says. With <paramref name="whole"/> the loop may as well not be split.</summary>
    static string? Differs(string source, string name, Random rng, int runs, Apart.Free? free = null, bool whole = false) {
        var written = Compiled(source);
        var split = Compiler.Split.Run(written, (f, l) => f.Name == name && l.Bound is 200 or 20 or 800 ? (free ?? Asked(written, f, l), 1) : null).Made;
        Verifier.Verify(split);
        if (whole && split.Functions.Count == written.Functions.Count) return null;
        Assert.True(split.Functions.Count > written.Functions.Count, $"no loop of `{name}` was split");
        Assert.Equal(Printer.Print(split), Printer.Print(Pir.Parser.Parse(Printer.Print(split))), $"`{name}` printed and parsed again");
        var takes = written.Functions.First(f => f.Name == name).Params;
        for (var run = 0; run < runs; run++) {
            var memory = Numbers(rng);
            var pointers = 0;
            BigInteger[][] args = [.. takes.Select(p => new BigInteger[] { p.Type == PType.Ptr ? 800 * pointers++ + 16 : rng.Next(201) })];
            var grain = rng.Next(1, rng.Next(2, 220));
            var (want, got) = (Said(new Interpreter(written, (byte[])memory.Clone()) { MemoryBase = 16 }), Said(new Interpreter(split, (byte[])memory.Clone()) { MemoryBase = 16, Ranges = (count, _) => Shuffled(rng, count, grain) }));
            if (want.Said != got.Said) return $"`{name}`, run {run} with {grain} steps in a range: as written {want.Said}, in ranges {got.Said}\n{Printer.Print(split)}";
            // A fault ends the world, so nobody reads what the steps before it wrote.
            if (!want.Said.StartsWith("fault", StringComparison.Ordinal) && want.Memory.AsSpan().CommonPrefixLength(got.Memory) is var at && at < memory.Length) return $"`{name}`, run {run} with {grain} steps in a range: byte {at} is {want.Memory[at]} as written and {got.Memory[at]} in ranges\n{Printer.Print(split)}";

            (string Said, byte[] Memory) Said(Interpreter i) {
                try {
                    return (string.Join(' ', i.Call(name, args).SelectMany(r => r)), i.Memory);
                } catch (Refusal r) when (r.Code == "fault") {
                    return ($"fault {r.Text}", i.Memory);
                }
            }
        }
        return null;
    }

    /// <summary>What <see cref="Apart"/> says of a loop, which must be free.</summary>
    static Apart.Free Asked(Module m, Function f, Loop l) => Apart.Of(m, f, l, faults: true) switch {
        Apart.Free free => free,
        Apart.Not not => throw new LawFailure($"`{f.Name}` runs on one core: {not.Why}"),
        _ => throw new LawFailure("no answer"),
    };

    // ---- on the machine

    /// <summary>A stub whose helpers are late with one range in eight, with <paramref name="planted"/> in place of a line of <c>team.puck</c>.</summary>
    static Func<Native> Stub((string From, string To)? planted = null) {
        string Read(string file) {
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            if (Path.GetFileName(file) != "team.puck") return text;
            text = Once(text, "    let left = Faults.run(", "    if place > 0 and from / max(l.grain, 1) % 8 == 5 { Os.sleep_ms(milliseconds = 1) }\n    let left = Faults.run(");
            // The process goes on, and the text of the fault stands in the line of a cell that uses four bytes of it.
            text = Once(text, "if fault != null { Os.fault(text = fault) }", "if fault != null {\n    store(ptr, address(inside) + 56, fault)\n    return to\n  }");
            return planted is var (from, to) ? Once(text, from, to) : text;
        }
        static string Once(string text, string from, string to) {
            Assert.Equal(2, text.Split(from).Length, $"expected `{from}` once in team.puck");
            return text.Replace(from, to, StringComparison.Ordinal);
        }
        var c = new Session().Compile([.. StubLaws.Sources.Select(f => new Source(Path.GetFileName(f), Read(f)))], false);
        Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
        return Native.Linked([c.Modules["Team"].Pir!, .. c.Modules.Values.Where(m => m.Name is not ("Team" or "Stub") && m.Pir is not null).Select(m => m.Pir!)], ["limit", "begin", "entry_point", "Os.hear_faults"]);
    }

    // Helpers live as long as the process, so no stub that has some may be unmapped.
    static readonly List<Native> kept = [];

    public static void Machine() {
        var stub = Stub();
        if (Wrong(stub, 1, 400) is { } wrong) throw new LawFailure(wrong);
        Assert.True(Ended(stub), "a loop on several cores returned before all of its ranges had ended");
        Assert.True(Least(stub), "a loop on several cores ended with a step that is not the first one to leave it");
        Named(stub);
        Assert.True(Least(stub), "a loop took a later step that left it and not the first");
        Stopped(stub);
        // Plants: the loop returns when its ranges are claimed, and the first step that leaves wins and not the least.
        Assert.True(!Ended(Stub(("add(u32, address(inside), 0) != 0 unbounded", "add(u32, address(inside), 0) == 77 unbounded"))), "a loop that does not wait for the ranges of its helpers was not noticed");
        Assert.True(!Least(Stub(("while event < was unbounded", "while was == nothing unbounded"))), "a loop that takes the first step to leave and not the least was not noticed");
    }

    /// <summary>
    /// Whether each of 200 steps has written its place once the loop returns, in twenty runs in which a helper took part. A helper works ten times as long at a step as the caller, so
    /// that it is at one when the caller has none left. What the steps use stays, as a late helper may still read it.
    /// </summary>
    static bool Ended(Func<Native> stub) {
        var steps = Native.Load("""
            module late
            fn @steps(%to: ptr, %from: u32, %end: u32, %place: u32) -> (u32) effect sim {
              %one = const u32 1
              %zero = const u32 0
              %few = const u32 20000
              %many = const u32 200000
              %own = eq %place, %zero
              %turns = select %own, %few, %many
              %rest, %taken = loop bound 200000 ends carry(%n: u32 = %turns, %x: u32 = %one) -> (u32, u32) {
                %y = mul.wrap %x, %few
                %z = xor %y, %n
                %m = sub.wrap %n, %one
                %on = ne %m, %zero
                next %m, %z while %on
              }
              %room = offset %to + 800
              %mine = index %room, %place, 4
              store %taken, %mine + 0
              %who = add.wrap %place, %one
              %last = loop bound 200 ends carry(%i: u32 = %from) -> (u32) {
                %p = index %to, %i, 4
                store %who, %p + 0
                %next = add %i, %one
                %more = lt %next, %end
                next %next while %more
              }
              return %end
            }
            """, ["steps"]);
        kept.Add(steps);
        var team = Team(stub, 4);
        for (var (run, helped) = (0, 0); helped < 20; run++) {
            Assert.True(run < 2000, "no helper took part in 2000 loops");
            var to = Marshal.AllocHGlobal(1600);
            new Span<byte>((void*)to, 1600).Clear();
            Enter.Puck(Entry(team), to, 0, 200, 1, steps.Body("steps"));
            var wrote = new Span<uint>((void*)to, 200);
            if (wrote.Contains(0u)) return false;
            if (wrote.ContainsAnyExcept(1u)) helped++;
        }
        return true;
    }

    /// <summary>
    /// Whether a loop that every step leaves ends with step 0, in twenty runs in which a later step left before it. Step 0 waits until another place has written that it leaves at a later
    /// one, and then goes on for long enough that this is known, so nothing hangs on which of them happens to be faster.
    /// </summary>
    static bool Least(Func<Native> stub) {
        var steps = Native.Load("""
            module least
            fn @steps(%to: ptr, %from: u32, %end: u32, %place: u32) -> (u32) effect sim {
              %zero = const u32 0
              %one = const u32 1
              %first = eq %from, %zero
              if %first {
                %many = const u32 1000000
                %rest = loop bound 1000000 ends carry(%n: u32 = %many) -> (u32) {
                  %later = load u32, %to + 0
                  %none = eq %later, %zero
                  %m = sub.wrap %n, %one
                  %some = ne %m, %zero
                  %on = and %none, %some
                  next %m while %on
                }
                %few = const u32 50000
                %spent, %taken = loop bound 50000 ends carry(%k: u32 = %few, %x: u32 = %one) -> (u32, u32) {
                  %y = mul.wrap %x, %many
                  %z = xor %y, %k
                  %j = sub.wrap %k, %one
                  %goes = ne %j, %zero
                  next %j, %z while %goes
                }
                store %taken, %to + 64
                yield
              } else {
                store %one, %to + 0
                yield
              }
              return %from
            }
            """, ["steps"]);
        kept.Add(steps);
        var team = Team(stub, 4);
        var to = Marshal.AllocHGlobal(128);
        for (var (run, helped) = (0, 0); helped < 20; run++) {
            Assert.True(run < 2000, "no helper took part in 2000 loops");
            new Span<byte>((void*)to, 128).Clear();
            if (Enter.Puck(Entry(team), to, 0, 200, 1, steps.Body("steps")) != 0) return false;
            if (*(uint*)to != 0) helped++;
        }
        return true;
    }

    /// <summary>
    /// Holds a fault to its own text. In the first loop a helper faults at step 1, and step 0 leaves after it, so nobody hears of that fault. In the second the caller faults at step 1, and the
    /// helper, which slept, has run nothing since.
    /// </summary>
    static void Named(Func<Native> stub) {
        var steps = Paired(("hidden", [Long, 1, 1], 1, 0b1), ("shown", [1, 1, 1], 1, 0));
        var team = Team(stub, 2);
        for (var (run, met) = (0, 0); met < 20; run++) {
            Assert.True(run < 2000, "a helper did not fault before the caller in 2000 runs");
            var hidden = Ran(team, steps, "hidden");
            Assert.Equal((0u, ""), (hidden.Left, hidden.Fault), "a loop that step 0 leaves, with a fault after it");
            Thread.Sleep(1);
            var shown = Ran(team, steps, "shown");
            Assert.True(shown.Fault == "shown", $"a fault in `shown` says `{shown.Fault}`");
            if (hidden.Places[1] == 2 && shown.Places[1] == 1) met++;
        }
    }

    /// <summary>Whether the least step that leaves is the one that counts, in twenty runs in which a helper left at step 1 while the caller was still at step 0, which leaves as well.</summary>
    static bool Least(Func<Native> stub) {
        var steps = Paired(("both", [Long, 1, 1], null, 0b11));
        var team = Team(stub, 2);
        for (var (run, met) = (0, 0); met < 20; run++) {
            Assert.True(run < 2000, "a helper did not leave beside the caller in 2000 runs");
            var both = Ran(team, steps, "both");
            if (both.Left != 0) return false;
            if (both.Places[1] == 2) met++;
        }
        return true;
    }

    /// <summary>
    /// Holds a loop that a step has left to its end, however long the steps behind that one go on: here some ten seconds. In the first loop a helper has begun such a step, in the second the caller.
    /// </summary>
    static void Stopped(Func<Native> stub) {
        var steps = Paired(("helper", [Long, uint.MaxValue, uint.MaxValue], null, 0b01), ("caller", [Long, 3 * Long, uint.MaxValue], null, 0b10));
        var team = Team(stub, 2);
        foreach (var (name, left, step, place) in new[] { ("helper", 0u, 1, 2u), ("caller", 1u, 2, 1u) }) {
            for (var (run, met) = (0, 0); met < 20; run++) {
                Assert.True(run < 2000, $"no step went on behind the one that left in 2000 runs of `{name}`");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var ran = Ran(team, steps, name);
                Assert.Equal((left, ""), (ran.Left, ran.Fault), $"what `{name}` returned");
                Assert.True(watch.ElapsedMilliseconds < 3000, $"`{name}` waited {watch.ElapsedMilliseconds} ms for a step behind the one that left it");
                if (ran.Places[step] == place) met++;
            }
        }
    }

    /// <summary>Turns that take a step some 0.3 ms, in which a helper comes to the next.</summary>
    const uint Long = 200000;

    /// <summary>Runs eight steps, one in a range, and returns for each one more than the place that ran it, or 0, with what the loop returned and the text of its fault.</summary>
    static (uint[] Places, uint Left, string Fault) Ran(Native team, Native steps, string name) {
        // What the steps use stays, as a late helper may still read it.
        var to = Marshal.AllocHGlobal(1600);
        new Span<byte>((void*)to, 1600).Clear();
        *(nint*)(team.Cell("inside") + 56) = 0;
        var left = (uint)Enter.Puck(Entry(team), to, 0, 8, 1, steps.Body(name));
        return (new Span<uint>((void*)to, 8).ToArray(), left, *(nint*)(team.Cell("inside") + 56) is not 0 and var text ? Marshal.PtrToStringUTF8(text)! : "");
    }

    /// <summary>Bodies of loops that note who ran a step: the turns of step 0, of step 1 and of any other, the step that faults, and those of the first two that leave, a bit for each.</summary>
    static Native Paired(params (string Name, uint[] Turns, int? Faults, int Leaves)[] all) {
        static string Text(string name) => $"table @{name}_text u8 [{string.Join(", ", Encoding.UTF8.GetBytes(name))}, 0]";
        static string Body(string name, uint[] turns, int? faults, int leaves) => $$"""
            fn @{{name}}(%to: ptr, %from: u32, %end: u32, %place: u32) -> (u32) effect sim {
              %zero = const u32 0
              %one = const u32 1
              %many = const u32 {{turns[0]}}
              %more = const u32 {{turns[1]}}
              %most = const u32 {{turns[2]}}
              %mine = index %to, %from, 4
              %who = add.wrap %place, %one
              store %who, %mine + 0
              %least = eq %from, %zero
              %second = eq %from, %one
              %later = select %second, %more, %most
              %turns = select %least, %many, %later
              %rest, %taken = loop bound 4294967295 ends carry(%n: u32 = %turns, %x: u32 = %one) -> (u32, u32) {
                %y = mul.wrap %x, %turns
                %z = xor %y, %n
                %m = sub.wrap %n, %one
                %on = ne %m, %zero
                next %m, %z while %on
              }
              store %taken, %to + 800
              %faults = const u32 {{faults ?? 99}}
              %bad = eq %from, %faults
              %text = address @{{name}}_text
              if %bad {
                fault %text
                yield
              }
              %leave0 = const u32 {{leaves & 1}}
              %leave1 = const u32 {{leaves >> 1}}
              %leave = select %second, %leave1, %zero
              %leaves = select %least, %leave0, %leave
              %goes = eq %leaves, %one
              %left = select %goes, %from, %end
              return %left
            }
            """;
        var steps = Native.Load($"module paired\n{string.Join('\n', all.Select(b => $"{Text(b.Name)}\n{Body(b.Name, b.Turns, b.Faults, b.Leaves)}"))}\n", [.. all.Select(b => b.Name)]);
        kept.Add(steps);
        return steps;
    }

    static nint Entry(Native team) {
        fixed (byte* signature = Abi.Split.Hash.Bytes) return (nint)team.Puck("entry_point", (nint)signature, 32);
    }

    /// <summary>Starts a stub's team with as many helpers as <paramref name="cores"/> leave.</summary>
    static Native Team(Func<Native> stub, int cores) {
        var team = stub();
        kept.Add(team);
        team.Puck("Os.hear_faults");
        team.Puck("limit", cores);
        Assert.Equal(cores - 1, (int)team.Puck("begin", 15, 1 << 20), "threads that help");
        return team;
    }

    /// <summary>Returns the first difference between the loops as written, interpreted, and their ranges on several cores.</summary>
    static string? Wrong(Func<Native> stub, int seed, int runs) {
        var rng = new Random(seed);
        var written = Compiled(Source);
        string[] names = ["fill", "sums", "lanes", "counted", "later", "numbered", "scratch", "left", "found", "flood", "smoke", "wrong", "asked", "beside"];
        foreach (var cores in new[] { 1, 2, 4, 8 }) {
            var team = Team(stub, cores);
            foreach (var grain in new[] { 1, 13 }) {
                var split = Compiler.Split.Run(written, (f, l) => l.Bound is 200 or 20 or 800 ? (Asked(written, f, l), grain) : null).Made;
                using var code = Native.Load(Inliner.Run(split, names), names, split: Entry(team));
                for (var run = 0; run < runs / 8; run++) {
                    var name = names[run % names.Length];
                    var takes = written.Functions.First(f => f.Name == name).Params;
                    var memory = Numbers(rng);
                    var (at, pointers) = (Marshal.AllocHGlobal(1600), 0);
                    try {
                        Marshal.Copy(memory, 0, at, memory.Length);
                        long[] numbers = [.. takes.Select(p => p.Type == PType.Ptr ? 800 * pointers++ : rng.Next(201))];
                        var want = new Interpreter(written, memory);
                        BigInteger[][]? results = null;
                        var faults = "";
                        try {
                            results = want.Call(name, [.. numbers.Select(n => new BigInteger[] { n })]);
                        } catch (Refusal r) when (r.Code == "fault") {
                            faults = r.Text;
                        }
                        // One core runs a loop as written, and a fault in it ends the process.
                        if (cores == 1 && results is null) continue;
                        *(nint*)(team.Cell("inside") + 56) = 0;
                        var got = code.Call(name, [.. takes.Select((p, k) => p.Type == PType.Ptr ? at + (nint)numbers[k] : numbers[k])]);
                        var fault = *(nint*)(team.Cell("inside") + 56) is not 0 and var text ? Marshal.PtrToStringUTF8(text)! : "";
                        var said = fault != faults ? $"the fault `{fault}` and not `{faults}`" : results is [[var one]] && (ulong)one != (ulong)got ? $"returned {(ulong)got} and not {one}" : "";
                        var now = new Span<byte>((void*)at, 1600);
                        // Nobody reads what a world wrote before a fault ended it.
                        if (results is not null && now.CommonPrefixLength(want.Memory) is < 1600 and var place) said = $"left byte {place} as {now[place]} and not {want.Memory[place]}";
                        if (said != "") return $"`{name}` on {cores} cores with {grain} steps in a range, run {run}: {said}";
                    } finally {
                        Marshal.FreeHGlobal(at);
                    }
                }
            }
        }
        return null;
    }
}
