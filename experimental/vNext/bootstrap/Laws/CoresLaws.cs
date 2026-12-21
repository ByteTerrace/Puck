using System.Numerics;
using System.Runtime.InteropServices;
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

        export fn wrong(to: &[u32; 200], from: [u32; 200]) -> u32 {
          for i in 0..200 {
            if from[i] % 64 == 9 { return i }
            var k = from[i] % 70
            while k > 0 bound 66 { k -= 1 }
          }
          return 200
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
        foreach (var name in new[] { "fill", "sums", "lanes", "counted", "later", "numbered", "scratch", "left", "found", "wrong" }) {
            Assert.True(Differs(Source, name, rng, runs) is null, Differs(Source, name, new Random(seed), runs) ?? $"`{name}` differs in some run of seed {seed}");
        }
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

    /// <summary>Runs <paramref name="name"/> as written and in ranges, and returns what differs, or <see langword="null"/>. <paramref name="free"/> stands for what <see cref="Apart"/> says.</summary>
    static string? Differs(string source, string name, Random rng, int runs, Apart.Free? free = null) {
        var written = Compiled(source);
        var split = Compiler.Split.Run(written, (f, l) => f.Name == name && l.Bound == 200 ? (free ?? Asked(written, f, l), 1) : null).Made;
        Verifier.Verify(split);
        Assert.True(split.Functions.Count > written.Functions.Count, $"no loop of `{name}` was split");
        Assert.Equal(Printer.Print(split), Printer.Print(Pir.Parser.Parse(Printer.Print(split))), $"`{name}` printed and parsed again");
        var takes = written.Functions.First(f => f.Name == name).Params;
        for (var run = 0; run < runs; run++) {
            var memory = Numbers(rng);
            var pointers = 0;
            BigInteger[][] args = [.. takes.Select(p => new BigInteger[] { p.Type == PType.Ptr ? 800 * pointers++ + 16 : rng.Next(201) })];
            var grain = rng.Next(1, rng.Next(2, 220));
            IEnumerable<(uint, uint, uint)> Drawn(uint count, int _) {
                var ranges = Enumerable.Range(0, (int)(count + grain - 1) / grain).Select(k => ((uint)(k * grain), (uint)Math.Min(count, (k + 1) * grain), (uint)rng.Next(Pir.Split.Places))).ToArray();
                rng.Shuffle(ranges);
                return ranges;
            }
            var (want, got) = (Said(new Interpreter(written, (byte[])memory.Clone()) { MemoryBase = 16 }), Said(new Interpreter(split, (byte[])memory.Clone()) { MemoryBase = 16, Ranges = Drawn }));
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
            // The process goes on, and the text of the fault stands where no place writes with eight cores.
            text = Once(text, "if fault != null { Os.fault(text = fault) }", "if fault != null {\n    store(ptr, address(begun) + 56, fault)\n    return to\n  }");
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
        // Plants: the loop returns when its ranges are claimed, and the first step that leaves wins and not the least.
        Assert.True(!Ended(Stub(("add(u32, address(inside), 0) != 0 unbounded", "add(u32, address(inside), 0) == 77 unbounded"))), "a loop that does not wait for the ranges of its helpers was not noticed");
        Assert.True(Wrong(Stub(("while event < was unbounded", "while was == nothing unbounded")), 1, 4000) is not null, "a loop that takes the first step to leave and not the least was not noticed");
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
        string[] names = ["fill", "sums", "lanes", "counted", "later", "numbered", "scratch", "left", "found", "wrong"];
        foreach (var cores in new[] { 1, 2, 4, 8 }) {
            var team = Team(stub, cores);
            foreach (var grain in new[] { 1, 13 }) {
                var split = Compiler.Split.Run(written, (f, l) => l.Bound == 200 ? (Asked(written, f, l), grain) : null).Made;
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
                        *(nint*)(team.Cell("begun") + 56) = 0;
                        var got = code.Call(name, [.. takes.Select((p, k) => p.Type == PType.Ptr ? at + (nint)numbers[k] : numbers[k])]);
                        var fault = *(nint*)(team.Cell("begun") + 56) is not 0 and var text ? Marshal.PtrToStringUTF8(text)! : "";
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
