using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Functions that call themselves and each other (<c>spec/lang.md §4</c>). Random programs run in the interpreter and as machine code, beside a model in C# that
/// counts open calls and all calls by itself: the results, which call takes its <c>else</c>, which one is a fault, and the most stack in use have to agree.
/// </summary>
public static unsafe class RecursionLaws {
    public static void Hold() {
        OwnAddress();
        Limits();
        Priced();
        Edited();
        Run(1, 60);
    }

    /// <summary>
    /// A function that takes its own address does not call itself: it compiles without a depth, from PIR and from a source, and gives an address.
    /// A function that does call itself without one is refused as before, so the rule counts calls and not nothing.
    /// </summary>
    static void OwnAddress() {
        Verifier.Verify(Pir.Parser.Parse("""
            module points
            fn @here() -> (ptr) effect node {
              %at = address @here
              return %at
            }
            """));
        try {
            Verifier.Verify(Pir.Parser.Parse("""
                module again
                fn @again(%x: u32) -> (u32) effect pure {
                  %r = call @again(%x) -> (u32)
                  return %r
                }
                """));
            throw new LawFailure("a function that calls itself without a depth passed the verifier");
        } catch (Refusal r) when (r.Code == "PIR09") {
        }
        var made = new Session().Compile([new Source("self.puck", "raw module Self\nexport fn here() -> ptr { return address(here) }\n")], false);
        Assert.True(made.Succeeded, $"a function that returns its own address: {string.Join('\n', made.Diagnostics.Take(3))}");
        using var native = Native.Load(made.Modules["Self"].Pir!, ["here"]);
        Assert.True(native.Call("here") != 0, "a function gave no address for itself");
    }

    // ---- one function

    /// <summary>A step of a drawn function. <c>To</c> is the function that it calls, or -1.</summary>
    sealed record Step(int Kind, int To, uint A, uint B, uint C, bool Else);
    sealed record Drawn(Step[] Steps, bool Counts);

    /// <summary>How the functions of a program state their limits: each by the same numbers, each by the formula <c>n + 1</c>, or some by numbers and the others not at all.</summary>
    enum Stated { Numbers, Formula, Some }

    sealed record Program(Stated How, Drawn[] Functions, uint Depth, uint Bound) {
        const int Most = 5;

        public static Program Of(Random random) {
            var how = (Stated)random.Next(3);
            var count = random.Next(1, 5);
            var counts = Enumerable.Range(0, count).Select(k => how == Stated.Numbers || how == Stated.Some && (k == 0 || random.Next(3) == 0)).ToArray();
            var all = Enumerable.Range(0, count).Select(k => new Drawn([.. Enumerable.Range(0, random.Next(2, 6)).Select(_ => {
                // Without the calls of functions that count, no cycle may be left.
                int[] callees = [.. Enumerable.Range(0, count).Where(j => how != Stated.Some || counts[j] || !counts[k] && j > k || counts[k])];
                var kind = random.Next(4);
                var to = kind == 0 ? -1 : callees[random.Next(callees.Length)];
                return new Step(kind, to, (uint)random.Next(1, 1 << 20), (uint)random.Next(2, 4), (uint)random.Next(4), kind == 3);
            })], counts[k])).ToArray();
            return new(how, all, (uint)random.Next(1, 40), how == Stated.Formula && random.Next(2) == 0 ? 0 : (uint)random.Next(1, 200));
        }

        public string Text() {
            var text = new StringBuilder("module Drawn\n");
            for (var k = 0; k < Functions.Length; k++) {
                var f = Functions[k];
                var limits = How == Stated.Formula ? $" depth n + 1{(Bound > 0 ? $" bound {Bound}" : "")}" : f.Counts ? $" depth {Depth} bound {Bound}" : "";
                text.Append($"{(k == 0 ? "export " : "")}fn f{k}(n: u32 in 0..={Most}, x: u32) -> u32{limits} {{\n  var y = x\n");
                foreach (var s in f.Steps) {
                    var call = $"f{s.To}(n = {(How == Stated.Formula ? "n - 1" : "n")}, x = wrap(y + {s.A}))";
                    var asks = $"if {(How == Stated.Formula ? "n > 0 and " : "")}y % {s.B} != {s.C} {{";
                    text.Append(s.Kind switch {
                        0 => $"  y = wrap(y * {s.A | 1} + {s.C})\n",
                        1 => $"  {asks} y = wrap((y ^ {call}) + 1) }}\n",
                        2 => $"  {asks} for i in 0..{s.B} {{ y = wrap(y * 3 + {call} + i) }} }}\n",
                        _ => $"  {asks}\n    let t = {call} else {{ return wrap(y + {s.C}) }}\n    y = wrap(y * 31 + t)\n  }}\n",
                    });
                }
                text.Append("  return y\n}\n");
            }
            return text.ToString();
        }

        /// <summary>A call past a limit that has no <c>else</c>.</summary>
        public sealed class Past : Exception;

        /// <summary>The counts that the calls of one cycle share, from one call from outside.</summary>
        sealed class Counts { public uint Calls; }

        bool Reaches(int from, int to) {
            var (seen, waiting) = (new HashSet<int>(), new Queue<int>([from]));
            while (waiting.TryDequeue(out var k)) {
                foreach (var j in Functions[k].Steps.Select(s => s.To).Where(j => j >= 0 && seen.Add(j))) waiting.Enqueue(j);
            }
            return seen.Contains(to);
        }

        public uint Answer(uint n, uint x) => Enter(0, n, x);

        uint Enter(int f, uint n, uint x) => Run(f, n, x, Functions[f].Counts ? 1u : 0, new Counts { Calls = Functions[f].Counts || How == Stated.Formula ? 1u : 0 });

        uint Run(int k, uint n, uint x, uint open, Counts counts) {
            var y = x;
            foreach (var s in Functions[k].Steps) {
                // Returns null for a call that takes its else.
                uint? Call() {
                    var with = How == Stated.Formula ? n - 1 : n;
                    if (!Reaches(s.To, k)) return Enter(s.To, with, y + s.A);
                    var (numbers, bound) = (Functions[s.To].Counts, Bound > 0 && (Functions[s.To].Counts || How == Stated.Formula));
                    if (numbers && open == Depth || bound && counts.Calls == Bound) return s.Else ? null : throw new Past();
                    if (bound) counts.Calls++;
                    return Run(s.To, with, y + s.A, open + (numbers ? 1u : 0), counts);
                }
                if (s.Kind == 0) {
                    y = y * (s.A | 1) + s.C;
                } else if ((How != Stated.Formula || n > 0) && y % s.B != s.C) {
                    if (s.Kind == 1) {
                        y = (y ^ Call()!.Value) + 1;
                    } else if (s.Kind == 2) {
                        for (var i = 0u; i < s.B; i++) y = y * 3 + Call()!.Value + i;
                    } else if (Call() is { } t) {
                        y = y * 31 + t;
                    } else {
                        return y + s.C;
                    }
                }
            }
            return y;
        }
    }

    public static void Run(int seed, int programs) {
        var random = new Random(seed);
        var (faults, answers) = (0, 0);
        for (var number = 0; number < programs; number++) {
            var program = Program.Of(random);
            var text = program.Text();
            string Which() => $"seed {seed}, program {number}\n{text}";
            var made = new Session().Compile([new Source("drawn.puck", text)], false);
            Assert.True(made.Succeeded, $"{string.Join('\n', made.Diagnostics.Take(3))}\n{Which()}");
            var pir = made.Modules["Drawn"].Pir!;
            Assert.True(Printer.Print(Pir.Parser.Parse(Printer.Print(pir))) == Printer.Print(pir), $"PIR text does not read back\n{Which()}");
            using var low = Native.Load(Inliner.Run(pir, ["f0"]), ["f0"]);
            using var upper = Tier.UpperRuns ? Native.Load(Inliner.Run(pir, ["f0"]), ["f0"], tier: Tier.Upper) : null;
            var promised = low.Code.Function(Thunks.Inbound("f0").Name).Stack;
            for (var k = 0; k < 6; k++) {
                var (n, x) = ((uint)random.Next(6), (uint)random.NextInt64(1L << 32));
                uint? wanted;
                try {
                    wanted = program.Answer(n, x);
                } catch (Program.Past) {
                    wanted = null;
                }
                string? fault = null;
                BigInteger? got = null;
                try {
                    got = new Interpreter(pir, []).Call("f0", [n], [x])[0][0];
                } catch (Refusal r) when (r.Code == "fault") {
                    fault = r.Text;
                }
                Assert.True(got == wanted && fault is null == wanted is not null, $"f0({n}, {x}) is {got?.ToString() ?? fault} in the interpreter, and {wanted?.ToString() ?? "a fault"} by the model; {Which()}");
                if (wanted is null) {
                    faults++;
                    Assert.True(fault!.Contains(" -> ") && (fault.Contains($"calls deep (`depth {program.Depth}`)") || fault.Contains($"calls in all (`bound {program.Bound}`)")), $"fault `{fault}`; {Which()}");
                    continue;
                }
                answers++;
                foreach (var native in new[] { low, upper }.OfType<Native>()) {
                    var (run, used) = OnPaintedStack(native, "f0", n, x);
                    Assert.True((uint)run == wanted, $"f0({n}, {x}) is {(uint)run} as machine code, and {wanted} by the model; {Which()}");
                    Assert.True(native != low || used <= promised + Around, $"f0({n}, {x}) uses {used} bytes of stack, and {promised} are promised; {Which()}");
                }
            }
        }
        Assert.True(programs < 40 || faults > programs / 2 && answers > programs, $"seed {seed}: only {faults} faults and {answers} answers were compared");
    }

    // ---- the stack

    /// <summary>What C# needs to come to the code and back, and what is painted below the bytes that are promised.</summary>
    const int Around = 1024, Below = 1 << 16;
    const byte Paint = 0xA5;
    /// <summary>The most rounds of one measurement.</summary>
    const int Rounds = 50;

    /// <summary>Calls <paramref name="function"/> over a stack filled with one byte, and returns with the answer how many bytes below this call were written.</summary>
    /// <remarks>
    /// To collect garbage, .NET interrupts a thread on its own stack, and leaves the registers there. So a round in which more was written than is promised is
    /// tried again: the code writes the same bytes each time, and the interruption comes at another.
    /// </remarks>
    static (long Answer, ulong Used) OnPaintedStack(Native native, string function, params long[] args) {
        (long Answer, ulong Used) result = (0, ulong.MaxValue);
        var (entry, promised) = (native.Entry(function), native.Code.Function(Thunks.Inbound(function).Name).Stack);
        var painted = (int)promised + Below;
        var thread = new Thread(() => {
            // The first round compiles what the second one runs.
            for (var round = 0; round < 2 || round < Rounds && result.Used > promised + Around; round++) {
                var (answer, used) = Once(entry, args, painted);
                result = (answer, Math.Min(result.Used, used));
            }
        }, 4 * painted + (1 << 20));
        thread.Start();
        thread.Join();
        return result;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (long, ulong) Once(nint entry, long[] args, int painted) {
            byte here;
            var lowest = Painter(null, painted);
            var answer = Native.Call(entry, args);
            var touched = Painter(lowest, painted);
            return (answer, (ulong)(&here - touched));
        }

        // Fills the room below, or finds the lowest byte of it that was written since.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static byte* Painter(byte* from, int painted) {
            if (from != null) {
                return from + new ReadOnlySpan<byte>(from, painted).IndexOfAnyExcept(Paint);
            }
            var room = stackalloc byte[painted];
            new Span<byte>(room, painted).Fill(Paint);
            return room;
        }
    }

    // ---- the limits themselves

    const string Tree = """
        module Limits

        export struct Node { value: u32 = 0 left: u32 = 0 right: u32 = 0 }

        export fn total(of: [Node; 256], at: u32) -> u64 depth 64 bound 120 {
          if at == 0 { return 0 }
          let n = of[at] else { return 0 }
          return wrap(total(of = of, at = n.left) + n.value + total(of = of, at = n.right))
        }

        struct Text { from: [u8] at: u32 failed: bool }

        fn value(t: &Text) -> i64 { return sum(t = &t, least = 1) }

        fn sum(t: &Text, least: u32 in 1..=3) -> i64 depth 4 - least {
          var all = operand(t = &t)
          while true bound 4096 {
            let sign = next(t = &t)
            let tight: u32 in 0..=2 = if sign == '*' then 2 else if sign == '+' then 1 else 0
            if tight == 0 or tight < least { break }
            t.at = wrap(t.at + 1)
            let more = sum(t = &t, least = tight + 1)
            all = if sign == '*' then wrap(all * more) else wrap(all + more)
          }
          return all
        }

        fn operand(t: &Text) -> i64 {
          let first = next(t = &t)
          if first != '(' and first != '-' {
            t.at = wrap(t.at + 1)
            return if first >= '0' and first <= '9' then i64(first) - 48 else 0
          }
          t.at = wrap(t.at + 1)
          let inner = nested(t = &t, sign = first == '-') else {
            t.failed = true
            return 0
          }
          return inner
        }

        fn nested(t: &Text, sign: bool) -> i64 depth 200 bound 4096 {
          if sign { return wrap(-operand(t = &t)) }
          let inner = value(t = &t)
          t.at = wrap(t.at + 1)
          return inner
        }

        fn next(t: &Text) -> u8 { return t.from[t.at] else 0 }

        /// Returns the value of a text, or -1 where it is nested too deep.
        export fn read(from: [u8; 512]) -> i64 {
          let t = stack(Text)
          t.from = from
          let found = value(t = &t)
          return if t.failed then -1 else found
        }

        fn won(b: u32) -> bool { return b & 7 == 7 }

        /// Returns how many positions lie at most four moves ahead.
        export fn ahead(taken: u32, left: u32 in 0..=4) -> u32 depth left + 1 {
          var all: u32 = 1
          if left == 0 { return all }
          for i in 0..9 { all = wrap(all + ahead(taken = taken | (1u32 << i), left = left - 1)) }
          return all
        }
        """;

    static void Limits() {
        var made = new Session().Compile([new Source("limits.puck", Tree)], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(3)));
        var pir = made.Modules["Limits"].Pir!;
        string[] roots = ["total", "read", "ahead"];
        using var native = Native.Load(Inliner.Run(pir, roots), roots);
        const int At = 4096;
        string Both(string function, byte[] memory, params long[] rest) {
            string said;
            try {
                said = $"{(long)new Interpreter(pir, memory) { MemoryBase = At }.Call(function, [.. new long[] { At }.Concat(rest).Select(x => new[] { (BigInteger)x })])[0][0]}";
            } catch (Refusal r) when (r.Code == "fault") {
                return r.Text;
            }
            fixed (byte* p = memory) {
                var (answer, used) = OnPaintedStack(native, function, [(nint)p, .. rest]);
                Assert.True($"{answer}" == said, $"{function} is {said} in the interpreter and {answer} as machine code");
                deepest = used;
            }
            return said;
        }
        // A list of nodes, each the left one of the node before.
        string List(int nodes) {
            var memory = new byte[256 * 12];
            for (var k = 1; k <= nodes; k++) {
                BitConverter.TryWriteBytes(memory.AsSpan(12 * k), k);
                BitConverter.TryWriteBytes(memory.AsSpan(12 * k + 4), k < nodes ? k + 1 : 0);
            }
            return Both("total", memory, 1);
        }
        // Each node makes two calls. The last one of a list is as deep as the list is long, and 1.
        Assert.True(List(59) == $"{59 * 60 / 2}", $"59 nodes add up to {List(59)}");
        Assert.True(List(60).Contains("total -> total: more than 120 calls in all (`bound 120`)"), List(60));
        Assert.True(List(64).Contains("total -> total: more than 64 calls deep (`depth 64`)"), List(64));

        string Brackets(int many) => Both("read", [.. Encoding.ASCII.GetBytes(new string('(', many) + "7" + new string(')', many)), .. new byte[512 - 2 * many - 1]]);
        Assert.True((Brackets(1), Brackets(200), Brackets(201)) is ("7", "7", "-1"), $"1, 200 and 201 brackets are read as {Brackets(1)}, {Brackets(200)} and {Brackets(201)}");
        Assert.True(Both("read", [.. "2*(3+-4)+5"u8, .. new byte[502]]) == "3", "2*(3+-4)+5 is read wrong");
        // At full depth nearly all of the stack that is promised is in use, so nothing is left out of the promise and little is there for nothing.
        var text = string.Concat(Enumerable.Repeat("0+0*(", 100)) + "7";
        Assert.True(Both("read", [.. Encoding.ASCII.GetBytes(text), .. new byte[512 - text.Length]]) == "0", "sums and products in brackets are read wrong");
        var half = native.Code.Function(Thunks.Inbound("read").Name).Stack;
        Assert.True(deepest <= half / 2 + 2 * Around && deepest > half * 2 / 5, $"half of the depth uses {deepest} bytes of stack, and {half} are promised for all of it");

        // 1 + 9 + 81 + 729 + 6561 calls, which the header lets the compiler work out.
        var count = pir.Functions.First(f => f.Name == "ahead");
        Assert.True((count.Depth, count.Counted, count.Calls) == (5, false, 7381), $"`ahead` states depth {count.Depth}, counted {count.Counted}, calls {count.Calls}");
        using var again = Native.Load(Inliner.Run(pir, ["ahead"]), ["ahead"]);
        Assert.True(again.Call("ahead", 0, 4) == 7381 && new Interpreter(pir, []).Call("ahead", [0], [4])[0][0] == 7381, "`ahead` counts other than 7381 positions");
        // The longest time is that of every call the limits allow, and no walk through them.
        ulong Longest(string function) => new Cost(Linker.Compile(Inliner.Run(pir, [function]), [function], false), Zen2.Core).Time(function, true);
        var (one, all) = (Longest("won"), Longest("ahead"));
        Assert.True(all > 7381 * 1000 && all < 7381UL * 200_000, $"the longest time of `ahead` is {all} ps, and {one} ps of a function that calls nothing");
    }

    static ulong deepest;

    /// <summary>A <c>workload</c> block of a recursive function is priced for the calls that its limits allow, and with twice as many the price is about twice as high.</summary>
    static void Priced() {
        static ulong Usual(int bound) {
            var made = new Session().Compile([new Source("ways.puck", $$"""
                module Ways
                export fn ways(east: u32, north: u32) -> u32 depth 40 bound {{bound}} {
                  if east == 0 or north == 0 { return 1 }
                  return wrap(ways(east = east - 1, north = north) + ways(east = east, north = north - 1))
                }
                workload(n: u32 in 0..=4) { ways(east = n, north = 3) }
                """)], false);
            Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(3)));
            return Usuals.Price(made.Modules, made.Modules["Ways"], Zen2.Core, Tier.Low) is [{ Refused: null } one] ? one.Usual : throw new LawFailure("the block of `ways` has no price");
        }
        var (few, many) = (Usual(4096), Usual(8192));
        Assert.True(few > 4096 * 500 && many > few * 19 / 10 && many < few * 21 / 10, $"4096 calls are priced at {few} ps, and 8192 at {many}");
    }

    /// <summary>A build after an edit of a limit, or of what makes a function recursive, gives what a build from nothing gives.</summary>
    static void Edited() {
        const string text = """
            module Edited
            const most: u32 = 40
            fn first(n: u32, x: u32) -> u32 depth most bound 300 {
              return wrap(second(n = n, x = wrap(x * 3)) + 1)
            }
            fn second(n: u32, x: u32) -> u32 {
              let more = first(n = wrap(n + 1), x = x ^ n) else { return x }
              return wrap(more + n)
            }
            fn third(n: u32, x: u32) -> u32 depth 9 bound 20 { return if n == 0 then x else wrap(third(n = n - 1, x = x) * 5) }
            export fn go(n: u32, x: u32) -> u32 { return wrap(first(n = n, x = x) + third(n = n % 9, x = x)) }
            """;
        (string From, string To)[] edits = [
            ("most: u32 = 40", "most: u32 = 3"), ("bound 300", "bound 299"), ("depth 9", "depth 90"), ("first(n = wrap(n + 1), x = x ^ n) else { return x }", "wrap(n + x)"),
            ("depth 9 bound 20", "depth 20"), ("wrap(second(n = n, x = wrap(x * 3)) + 1)", "wrap(third(n = n, x = x) + 1)"), ("fn second(n: u32, x: u32) -> u32 {", "fn second(n: u32, x: u32) -> u32 depth most bound 300 {"),
        ];
        foreach (var (from, to) in edits) {
            Assert.True(text.Contains(from), $"the program has no `{from}`");
            var edited = text.Replace(from, to);
            var session = new Session();
            var built = session.Compile([new Source("edited.puck", text)], false);
            Assert.True(built.Succeeded, string.Join('\n', built.Diagnostics.Take(3)));
            foreach (var step in new[] { edited, text, edited }) {
                var (kept, fresh) = (session.Compile([new Source("edited.puck", step)], false), new Session().Compile([new Source("edited.puck", step)], false));
                var (one, other) = (string.Join('\n', kept.Diagnostics), string.Join('\n', fresh.Diagnostics));
                Assert.True(one == other, $"after `{from}` became `{to}`, the kept build says\n{one}\nand a fresh one\n{other}");
                if (!fresh.Succeeded) continue;
                Assert.True(Printer.Print(kept.Modules["Edited"].Pir!) == Printer.Print(fresh.Modules["Edited"].Pir!), $"after `{from}` became `{to}`, the kept build has other PIR than a fresh one");
                Assert.True(kept.Modules["Edited"].Machine!.Text.AsSpan().SequenceEqual(fresh.Modules["Edited"].Machine!.Text), $"after `{from}` became `{to}`, the kept build has other code than a fresh one");
            }
        }
    }
}
