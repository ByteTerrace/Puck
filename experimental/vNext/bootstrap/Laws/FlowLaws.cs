using System.Buffers.Binary;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// A lowering error can fool both PIR and native code. Compare both with Walker on 16 inputs per program
// (spec/lang.md §4). Writer budgets 40 statement choices each for part and main, plus exits. Smaller shrinks
// failures. The final variable and memory word hash steps and side effects, so different paths can collide.
// Covers bounded loops and local calls, excluding view bounds exits and cross-module calls.
public static class FlowLaws {
    abstract record Node;
    // Updates n = wrap(n * 31 + k). Counter substitutes the innermost for index when available.
    sealed record Step(int K, bool Counter) : Node;
    sealed record If(Ask When, Node[] Then, Node[] Else) : Node;
    // Visit From up to but excluding To (default n & 7 at entry). If the count exceeds Most, return n before iterating.
    sealed record For(int From, int? To, int Most, Node[] Body) : Node;
    sealed record While(Ask When, int Most, Node[] Body) : Node;
    sealed record Match(int[][] Arms, Node[][] Bodies, Node[]? Other) : Node;
    sealed record Go(string How) : Node;
    sealed record Part : Node;
    // Add count(p, a) to n with wrap or XOR n with count(p, b). Only the selected call runs.
    sealed record Either(Ask When, int A, int B) : Node;
    // `two[put(A) & 1] += put(B)`. Each call writes both elements, so a repeated call or a late read of the old value shows.
    sealed record Add(int A, int B) : Node;

    abstract record Ask;
    // Side-effecting call that hashes k into memory and returns whether the result is odd.
    sealed record Note(int K) : Ask;
    sealed record Below(int K) : Ask;
    sealed record Both(bool And, Ask A, Ask B) : Ask;
    sealed record Not(Ask A) : Ask;

    sealed class Writer(Random rng) {
        int left = 40, counters;

        Ask Asks(int deep) => rng.Next(deep > 0 ? 6 : 2) switch {
            0 => new Note(rng.Next(1, 99)), 1 => new Below(rng.Next(0, 9)), 5 => new Not(Asks(deep - 1)), var k => new Both(k < 4, Asks(deep - 1), Asks(deep - 1)),
        };

        /// <param name="loop">Whether this block is inside an enclosing loop.</param>
        public Node[] Some(int deep, bool loop, bool part) {
            var list = new List<Node>();
            for (var count = rng.Next(1, 5); count > 0 && left > 0; count--) {
                left--;
                if (rng.Next(8) == 0) {
                    list.Add(new Add(rng.Next(1, 99), rng.Next(1, 99)));
                    continue;
                }
                var kind = rng.Next(deep > 0 ? 12 : 4);
                list.Add(kind switch {
                    0 or 1 => new Step(rng.Next(1, 99), rng.Next(2) == 0), 2 => new Either(Asks(1), rng.Next(1, 99), rng.Next(1, 99)), 3 => new If(Asks(1), Leaving(loop), []),
                    4 or 5 or 6 => new If(Asks(2), Some(deep - 1, loop, part), rng.Next(2) == 0 ? Some(deep - 1, loop, part) : []),
                    7 or 8 => new For(rng.Next(-3, 4), rng.Next(3) == 0 ? null : rng.Next(-3, 9), rng.Next(1, 8), Some(deep - 1, true, part)),
                    9 => new While(Asks(1), rng.Next(1, 6), Some(deep - 1, true, part)), 10 => Chosen(deep, loop, part), _ => part ? new Part() : new Step(7, false),
                });
                if (Ends([.. list])) return [.. list];
            }
            // Emit exits only at the end of a block to avoid unreachable-code errors (A006).
            if (loop && rng.Next(4) == 0) list.AddRange(Leaving(loop));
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
                    case Add a: sb.Append($"two.at[put(two = &two, p = p, k = {a.A}) & 1] += put(two = &two, p = p, k = {a.B}) else {{ return n }}\nn = wrap(n * 31 + two.at[0] * 64 + two.at[1])\n"); break;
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
                        sb.Append($"for {name} in {f.From}..{(f.To is { } to ? $"{to}" : "i32(n & 7)")} bound {f.Most} else {{ return n }} {{\n");
                        Write(sb, f.Body, name);
                        sb.Append("}\n");
                        break;
                    case While w:
                        sb.Append($"while {Say(w.When)} bound {w.Most} else {{ return n }} {{\n");
                        Write(sb, w.Body, counter);
                        sb.Append("}\n");
                        break;
                    case Match m:
                        sb.Append($"if let i{counters} = Six(u8((n >> 3) & 7)) {{\nmatch i{counters++} {{\n");
                        for (var a = 0; a < m.Arms.Length; a++) {
                            sb.Append($"{string.Join(", ", m.Arms[a].Select(x => $"k{x}"))} {{\n");
                            Write(sb, m.Bodies[a], counter);
                            sb.Append("}\n");
                        }
                        sb.Append("}\n}");
                        if (m.Other is { } other) {
                            sb.Append(" else {\n");
                            Write(sb, other, counter);
                            sb.Append('}');
                        }
                        sb.Append('\n');
                        break;
                    case Go g: sb.Append(g.How == "return" ? "return n\n" : $"{g.How}\n"); break;
                    case Part: sb.Append("n = part(p = p, start = n)\n"); break;
                }
            }
        }
    }

    // Reference evaluator for the generated AST per spec/lang.md §4.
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
                    case Add a: {
                        var two = new ulong[2];
                        ulong Put(int k) {
                            var now = Count(k);
                            (two[0], two[1]) = (now & 7, now >> 3 & 7);
                            return now & 15;
                        }
                        var place = Put(a.A) & 1;
                        var old = two[place];
                        two[place] = Put(a.B) + old;
                        n = unchecked(n * 31 + two[0] * 64 + two[1]);
                        break;
                    }
                    case If c: left = Walk(Says(c.When, n) ? c.Then : c.Else, ref n, counter); break;
                    case For f: {
                        var to = f.To ?? (long)(n & 7);
                        if (to - f.From > f.Most) return "return";
                        for (long i = f.From; i < to; i++) {
                            left = Walk(f.Body, ref n, i);
                            if (left is "break" or "return") break;
                        }
                        left = left == "return" ? left : null;
                        break;
                    }
                    case While w:
                        for (var round = 0; Says(w.When, n); round++) {
                            if (round == w.Most) return "return";
                            left = Walk(w.Body, ref n, counter);
                            if (left is "break" or "return") break;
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
                if (left is not null) return left;
            }
            return null;
        }
    }

    public static void Flow() => Run(60, 1);

    // Generates ASTs that are one statement smaller or replace a compound statement with one of its sub-blocks.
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
            foreach (var node in less) yield return With(node);
        }
    }

    // Returns null on agreement, "" for A005/A006 alone (possible after shrinking), otherwise the failure.
    static unsafe string? Fault(Node[] part, Node[] main, int seed) {
        var sb = new StringBuilder("raw module Flow\nenum Six: u8 { k0 = 0 k1 = 1 k2 = 2 k3 = 3 k4 = 4 k5 = 5 }\n");
        sb.Append("fn count(p: ptr, k: u64) -> u64 {\nlet now = wrap(load(u64, p) * 33 + k)\nstore(u64, p, now)\nreturn now\n}\nfn note(p: ptr, k: u64) -> bool { return count(p = p, k = k) & 1 == 1 }\n");
        sb.Append("struct Two { at: [u64 in 0..99; 2] }\nfn put(two: &Two, p: ptr, k: u64) -> u64 in 0..16 {\nlet now = count(p = p, k = k)\ntwo.at[0] = now & 7\ntwo.at[1] = (now >> 3) & 7\nreturn now & 15\n}\n");
        sb.Append("fn part(p: ptr, start: u64) -> u64 {\nvar n = start\nlet two = stack(Two)\n");
        new Writer(new Random(0)).Write(sb, part);
        sb.Append("return n\n}\nexport fn run(p: ptr, start: u64) -> u64 {\nvar n = start\nlet two = stack(Two)\n");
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
            if (fault is null) continue;
            // Shrink the failing program before reporting it.
            for (var less = true; less;) {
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
