using System.Buffers.Binary;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// What runs, how often and in which order, against this law's own reading of the language (spec/lang.md §4). The interpreter and the machine
/// code both start from what the lowering made, so neither can say that a break went on as a continue does: here C# walks the same tree.
/// Every step leaves its number in a hash, in memory and in a variable, so one step too many, too few or out of turn shows at the end.
/// </summary>
public static class FlowLaws {
    abstract record Node;
    /// <summary><c>n = wrap(n * 31 + k)</c>, or with the innermost counter for k.</summary>
    sealed record Step(int K, bool Counter) : Node;
    sealed record If(Ask When, Node[] Then, Node[] Else) : Node;
    /// <summary>Counts from a number to one, or to <c>n &amp; 7</c> as it was when the loop began, at most Most times.</summary>
    sealed record For(int From, int? To, int Most, Node[] Body) : Node;
    sealed record While(Ask When, int Most, Node[] Body) : Node;
    sealed record Match(int[][] Arms, Node[][] Bodies, Node[]? Other) : Node;
    sealed record Go(string How) : Node;
    sealed record Part : Node;
    /// <summary><c>n = if c then wrap(n + note(p = p, k = a)) else wrap(n ^ note(p = p, k = b))</c>: only the arm taken is evaluated.</summary>
    sealed record Either(Ask When, int A, int B) : Node;

    abstract record Ask;
    /// <summary>A function that leaves its number in memory and answers by what is there: its turn shows, and whether it ran at all.</summary>
    sealed record Note(int K) : Ask;
    sealed record Below(int K) : Ask;
    sealed record Both(bool And, Ask A, Ask B) : Ask;
    sealed record Not(Ask A) : Ask;

    sealed class Writer(Random rng) {
        int left = 40, counters;

        Ask Asks(int deep) => rng.Next(deep > 0 ? 6 : 2) switch {
            0 => new Note(rng.Next(1, 99)), 1 => new Below(rng.Next(0, 9)), 5 => new Not(Asks(deep - 1)), var k => new Both(k < 4, Asks(deep - 1), Asks(deep - 1)),
        };

        /// <param name="loop">Whether a loop is around it.</param>
        public Node[] Some(int deep, bool loop, bool part) {
            var list = new List<Node>();
            for (var count = rng.Next(1, 5); count > 0 && left > 0; count--) {
                left--;
                var kind = rng.Next(deep > 0 ? 12 : 4);
                list.Add(kind switch {
                    0 or 1 => new Step(rng.Next(1, 99), rng.Next(2) == 0), 2 => new Either(Asks(1), rng.Next(1, 99), rng.Next(1, 99)), 3 => new If(Asks(1), Leaving(loop), []),
                    4 or 5 or 6 => new If(Asks(2), Some(deep - 1, loop, part), rng.Next(2) == 0 ? Some(deep - 1, loop, part) : []),
                    7 or 8 => new For(rng.Next(-3, 4), rng.Next(3) == 0 ? null : rng.Next(-3, 9), rng.Next(1, 8), Some(deep - 1, true, part)),
                    9 => new While(Asks(1), rng.Next(1, 6), Some(deep - 1, true, part)), 10 => Chosen(deep, loop, part), _ => part ? new Part() : new Step(7, false),
                });
                if (Ends([.. list])) {
                    return [.. list];
                }
            }
            // What follows a way out is never reached, which the language refuses (A006), so it is the last of its block.
            if (loop && rng.Next(4) == 0) {
                list.AddRange(Leaving(loop));
            }
            return [.. list];
        }

        static bool Ends(Node[] list) => list is [.., var last] && last switch {
            Go => true, If i => Ends(i.Then) && Ends(i.Else), Match m => m.Bodies.All(Ends) && m.Other is { } other && Ends(other), _ => false,
        };

        Node[] Leaving(bool loop) => [new Step(rng.Next(1, 99), false), new Go(loop ? rng.Next(5) switch { 0 or 1 => "break", 2 or 3 => "continue", _ => "return" } : "return")];

        Match Chosen(int deep, bool loop, bool part) {
            var names = Enumerable.Range(0, 6).OrderBy(_ => rng.Next()).ToArray();
            var cut = rng.Next(1, 6);
            return new Match([names[..cut], names[cut..]], [Some(deep - 1, loop, part), Some(deep - 1, loop, part)], rng.Next(2) == 0 ? Some(deep - 1, loop, part) : null);
        }

        static string Say(Ask a) => a switch {
            Note n => $"note(p = p, k = {n.K})", Below b => $"(n & 7 < {b.K})", Both b => $"({Say(b.A)} {(b.And ? "and" : "or")} {Say(b.B)})", Not n => $"(not {Say(n.A)})", _ => "",
        };

        public void Write(StringBuilder sb, Node[] list, string? counter = null) {
            foreach (var node in list) {
                switch (node) {
                    case Step s: sb.Append($"n = wrap(n * 31 + {(s.Counter && counter is not null ? $"wrap(u64({counter}))" : s.K)})\n"); break;
                    case Either e: sb.Append($"n = if {Say(e.When)} then wrap(n + count(p = p, k = {e.A})) else wrap(n ^ count(p = p, k = {e.B}))\n"); break;
                    case If i:
                        sb.Append($"if {Say(i.When)} {{\n");
                        Write(sb, i.Then, counter);
                        if (i.Else.Length > 0) {
                            sb.Append("} else {\n");
                            Write(sb, i.Else, counter);
                        }
                        sb.Append("}\n");
                        break;
                    case For f:
                        var name = $"i{counters++}";
                        sb.Append($"for {name} in {f.From}..{(f.To is { } to ? $"{to}" : "i32(n & 7)")} bound {f.Most} {{\n");
                        Write(sb, f.Body, name);
                        sb.Append("}\n");
                        break;
                    case While w:
                        sb.Append($"while {Say(w.When)} bound {w.Most} {{\n");
                        Write(sb, w.Body, counter);
                        sb.Append("}\n");
                        break;
                    case Match m:
                        sb.Append("match Six(u8(n >> 3 & 7)) {\n");
                        for (var a = 0; a < m.Arms.Length; a++) {
                            sb.Append($"{string.Join(", ", m.Arms[a].Select(x => $"k{x}"))} {{\n");
                            Write(sb, m.Bodies[a], counter);
                            sb.Append("}\n");
                        }
                        if (m.Other is { } other) {
                            sb.Append("else {\n");
                            Write(sb, other, counter);
                            sb.Append("}\n");
                        }
                        sb.Append("}\n");
                        break;
                    case Go g: sb.Append(g.How == "return" ? "return n\n" : $"{g.How}\n"); break;
                    case Part: sb.Append("n = part(p = p, start = n)\n"); break;
                }
            }
        }
    }

    /// <summary>The tree walked as the page says: the variable, what memory holds, and how a block was left.</summary>
    sealed class Walker(Node[] part) {
        public ulong Memory;

        ulong Count(int k) => Memory = unchecked(Memory * 33 + (ulong)k);

        bool Says(Ask a, ulong n) => a switch {
            Note x => (Count(x.K) & 1) == 1, Below b => (n & 7) < (ulong)b.K, Both { And: true } b => Says(b.A, n) && Says(b.B, n), Both b => Says(b.A, n) || Says(b.B, n), Not x => !Says(x.A, n), _ => false,
        };

        public string? Walk(Node[] list, ref ulong n, long? counter) {
            foreach (var node in list) {
                var left = (string?)null;
                switch (node) {
                    case Step s: n = unchecked(n * 31 + (s.Counter && counter is { } at ? (ulong)at : (ulong)s.K)); break;
                    case Either e: n = Says(e.When, n) ? unchecked(n + Count(e.A)) : n ^ Count(e.B); break;
                    case If c: left = Walk(Says(c.When, n) ? c.Then : c.Else, ref n, counter); break;
                    case For f: {
                        var to = f.To ?? (long)(n & 7);
                        for (long i = f.From, round = 0; i < to && round < f.Most; i++, round++) {
                            left = Walk(f.Body, ref n, i);
                            if (left is "break" or "return") {
                                break;
                            }
                        }
                        left = left == "return" ? left : null;
                        break;
                    }
                    case While w:
                        for (var round = 0; round < w.Most && Says(w.When, n); round++) {
                            left = Walk(w.Body, ref n, counter);
                            if (left is "break" or "return") {
                                break;
                            }
                        }
                        left = left == "return" ? left : null;
                        break;
                    case Match m: {
                        var name = (int)(n >> 3 & 7);
                        var arm = Array.FindIndex(m.Arms, a => a.Contains(name));
                        left = arm >= 0 ? Walk(m.Bodies[arm], ref n, counter) : m.Other is { } other ? Walk(other, ref n, counter) : null;
                        break;
                    }
                    case Go g: return g.How;
                    case Part: Walk(part, ref n, null); break;
                }
                if (left is not null) {
                    return left;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// A while asks before each round and not once more when its bound is used up: one that takes things off a queue would lose the
    /// one after the last, and one that reads a buffer would read past it.
    /// </summary>
    [Law("front/while-asks-no-more")]
    public static unsafe void AsksNoMore() {
        const string Text = """
            module Asks
            fn take(p: ptr) -> bool {
              let there = load(u32, p)
              if there == 0 { return false }
              store(u32, p, there - 1)
              return true
            }
            export fn run(p: ptr) -> u64 {
              var got: u64 = 0
              while take(p = p) bound 3 { got = wrap(got + 1) }
              return got
            }
            export fn skip(p: ptr) -> u64 {
              var n: u64 = 0
              while load(u8, p + n) == 32 bound 8 { n = wrap(n + 1) }
              return n
            }
            """;
        var c = FrontLaws.Compile(Text);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var pir = c.Modules["Asks"].Pir!;
        using var native = Native.Load(pir, ["run", "skip"]);
        foreach (var (there, got) in new[] { (0u, 0L), (2u, 2L), (3u, 3L), (4u, 3L), (9u, 3L) }) {
            var memory = BitConverter.GetBytes(there);
            Assert.Equal(got, (long)new Interpreter(pir, memory).Call("run", [0])[0][0], $"rounds over {there}, as PIR");
            Assert.Equal(there - (uint)got, BitConverter.ToUInt32(memory), $"what is left of {there}, as PIR");
            var word = there;
            Assert.Equal((got, there - (uint)got), ((long)native.Call("run", (nint)(&word)), word), $"rounds over {there} and what is left, as code");
        }
        // The interpreter's memory ends with the buffer, and refuses a ninth byte.
        Assert.Equal(8L, (long)new Interpreter(pir, "        "u8.ToArray()).Call("skip", [0])[0][0], "eight spaces in eight bytes");
    }

    [Law("front/flow")]
    public static void Flow() => Run(60, 1);

    /// <summary>Every tree one step smaller: without a statement, or with what is inside one in its place.</summary>
    static IEnumerable<Node[]> Smaller(Node[] list) {
        for (var at = 0; at < list.Length; at++) {
            Node[] With(params Node[] there) => [.. list[..at], .. there, .. list[(at + 1)..]];
            yield return With();
            foreach (var inner in list[at] switch { If i => [i.Then, i.Else], For f => [f.Body], While w => [w.Body], Match m => [.. m.Bodies, m.Other ?? []], _ => Array.Empty<Node[]>() }) {
                yield return With(inner);
            }
            IEnumerable<Node> less = list[at] switch {
                If i => Smaller(i.Then).Select(x => i with { Then = x }).Concat(Smaller(i.Else).Select(x => i with { Else = x })).Concat(i.When is Both b ? [i with { When = b.A }, i with { When = b.B }] : i.When is Not n ? [i with { When = n.A }] : []),
                For f => Smaller(f.Body).Select(x => f with { Body = x }), While w => Smaller(w.Body).Select(x => w with { Body = x }),
                Match m => Enumerable.Range(0, m.Bodies.Length).SelectMany(i => Smaller(m.Bodies[i]).Select(x => m with { Bodies = [.. m.Bodies[..i], x, .. m.Bodies[(i + 1)..]] })).Concat(m.Other is null ? [] : Smaller(m.Other).Select(x => m with { Other = x })),
                _ => [],
            };
            foreach (var node in less) {
                yield return With(node);
            }
        }
    }

    /// <summary>What is wrong with a program: null when it does as the page reads, and "" when taking something out made it none: a break without its loop, or code never reached.</summary>
    static unsafe string? Fault(Node[] part, Node[] main, int seed) {
        var sb = new StringBuilder("module Flow\nenum Six: u8 { k0 = 0 k1 = 1 k2 = 2 k3 = 3 k4 = 4 k5 = 5 }\n");
        sb.Append("fn count(p: ptr, k: u64) -> u64 {\nlet now = wrap(load(u64, p) * 33 + k)\nstore(u64, p, now)\nreturn now\n}\nfn note(p: ptr, k: u64) -> bool { return count(p = p, k = k) & 1 == 1 }\n");
        sb.Append("fn part(p: ptr, start: u64) -> u64 {\nvar n = start\n");
        new Writer(new Random(0)).Write(sb, part);
        sb.Append("return n\n}\nexport fn run(p: ptr, start: u64) -> u64 {\nvar n = start\n");
        new Writer(new Random(0)).Write(sb, main);
        sb.Append("return n\n}\n");
        var text = sb.ToString();
        var c = FrontLaws.Compile(text);
        if (!c.Succeeded) {
            return c.Diagnostics.All(d => d.Code is "A005" or "A006") ? "" : $"it does not check:\n{string.Join("\n", c.Diagnostics)}\n{text}";
        }
        var pir = c.Modules["Flow"].Pir!;
        using var native = Native.Load(Inliner.Run(pir, ["run"]), ["run"]);
        var rng = new Random(seed);
        for (var run = 0; run < 16; run++) {
            var (start, held) = (run < 8 ? (ulong)run * 9 : (ulong)rng.NextInt64(), (ulong)rng.NextInt64());
            var walker = new Walker(part) { Memory = held };
            var n = start;
            walker.Walk(main, ref n, null);
            var memory = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(memory, held);
            var gives = (ulong)new Interpreter(pir, memory).Call("run", [0], [start])[0][0];
            var leaves = BinaryPrimitives.ReadUInt64LittleEndian(memory);
            var word = held;
            var code = (ulong)(long)native.Call("run", (nint)(&word), (nint)start);
            if ((gives, leaves, code, word) != (n, walker.Memory, n, walker.Memory)) {
                return $"from {start} over {held} it gives {n} and leaves {walker.Memory}, as the page reads; as PIR it gives {gives} and leaves {leaves}, as code {code} and {word}:\n{text}";
            }
        }
        return null;
    }

    public static void Run(int programs, int seed) {
        for (var p = 0; p < programs; p++) {
            var rng = new Random((seed * 7919) + p);
            var (part, main) = (new Writer(rng).Some(3, false, false), new Writer(rng).Some(4, false, true));
            var fault = Fault(part, main, p);
            if (fault is null) {
                continue;
            }
            // The least that still goes wrong says most; a planted compiler's mistake needs no telling.
            for (var less = !Planting.Asks; less;) {
                less = false;
                foreach (var (a, b) in Smaller(main).Select(x => (part, x)).Concat(Smaller(part).Select(x => (x, main)))) {
                    if (Fault(a, b, p) is { Length: > 0 } still) {
                        (part, main, fault, less) = (a, b, still, true);
                        break;
                    }
                }
            }
            throw new LawFailure($"program {p} of seed {seed}: {fault}");
        }
    }
}
