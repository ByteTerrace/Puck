using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Estimates Steam Deck execution time for a function's x86-64 machine code using <see cref="Zen2"/> (spec/budget.md §2).
/// </summary>
/// <remarks>
/// Explores both paths at conditional branches, steps loops to steady-state periodicity and fast-forwards remaining iterations, and descends into known callees.
/// Longest mode includes every path and worst-case division latency; usual mode skips <see cref="Hints.Seldom"/> blocks (such as type boundaries or multi-word carry paths) and uses typical quotient widths from <see cref="Hints.Quotients"/>.
/// Measured against the Steam Deck clock with fresh inputs each pass, 202 of 228 timed functions and formulas match the usual estimate within 15%.
/// Larger discrepancies: data-dependent loops charge their iteration limit (<c>Wholes.gcd</c> and <c>lcm</c>, up to 3x too high, accurate only at the longest);
/// data-dependent branches in <c>Zorder.next2</c>, <c>before3</c>, and <c>Chance.between</c> mispredict less than average;
/// integer square roots &gt;= 2^63 are marked seldom-taken though they were half the test cases;
/// and <c>Rotations.between</c>, <c>about</c>, <c>Headings.between</c>, <c>Vectors.unit2</c>, <c>unit3</c>, and <c>unit4</c> run 33% to 75% faster than estimated for unexplained reasons.
/// </remarks>
public sealed class Cost(MachineCode code) {
    /// <summary>Resolves an imported Puck function to its <see cref="Cost"/> model to simulate inline, or returns <see langword="null"/> if unavailable.</summary>
    public Func<External, Cost?> Others { get; init; } = _ => null;
    /// <summary>Basic block of decoded instructions, longest and usual timings, and jump/fallthrough successor offsets (or <see cref="Returned"/>).</summary>
    sealed record Block(Instruction[] Steps, Timing[] Forms, Timing[] Usual, int Jumps, int Falls);
    sealed class Loop { public int Head; public ulong Turns; public int Steps; public HashSet<int> Blocks = [], Latches = []; }
    /// <summary>Unresolved conditional branch inside a loop where one target exits the loop and the other stays inside.</summary>
    readonly record struct Test(int Block, Compared Compared, int Opcode, bool Leaves);
    sealed record Graph(PlacedFunction Function, Dictionary<int, Block> Blocks, List<int> Order, Dictionary<int, Loop> Loops, HashSet<int> Guessed, HashSet<int> Seldom);

    /// <summary>Simulation path carrying <see cref="Zen2"/> pipeline state, per-line cycle attribution, and longest-vs-usual mode.</summary>
    sealed record Way(Zen2 At, Spent? Spent, bool Longest) {
        public Way Copy() => this with { At = At.Copy() };
        public static Way Join(Way? a, Way b) {
            if (a is null) return b;
            var later = b.At.Cycles > a.At.Cycles ? b : a;
            return later with { At = Zen2.Join(a.At, b.At) };
        }
    }
    /// <summary>Linked log of cycles attributed to a source offset, or a fast-forwarded loop span replaying entries back to <paramref name="Since"/> <paramref name="Again"/> times.</summary>
    sealed record Spent(Spent? Before, int Line, ulong Cycles, Spent? Since = null, ulong Again = 0);

    readonly Dictionary<int, Graph> graphs = [];
    readonly Dictionary<(int, bool, bool, (Past, Past, Past, Past, Past, Past)), ulong> known = [];
    readonly Dictionary<int, Fixup> slots = code.Fixups.Where(f => f.Target.Kind == SymbolKind.Import).ToDictionary(f => f.Next);
    const int Returned = -1;
    /// <summary>Cycle threshold above which a callee exceeds the reorder window and is memoized by argument constants.</summary>
    const ulong Long = 500;
    /// <summary>Iteration count at or above which a loop bound is treated as unknown (a full counter range or maximum view length for elements up to 4 KiB).</summary>
    const ulong Nobody = uint.MaxValue / 4096;

    /// <summary>Iteration count substituted for loops whose bound is at least <see cref="Nobody"/>, or <see langword="null"/> to use the loop's bound.</summary>
    public ulong? Elements { get; init; }
    /// <summary>Gets whether any simulated path on this instance encountered an unknown-bound loop (&gt;= <see cref="Nobody"/>).</summary>
    public bool IsUnknown { get; private set; }

    /// <summary>Percentage of data-dependent branches (<see cref="Hints.Guessed"/>) assumed mispredicted.</summary>
    /// <remarks>
    /// Measured on the Steam Deck across the 15 standard-library functions with such branches, using fresh inputs each pass and the median of 7 passes:
    /// 8.7 mispredictions out of 29 branches (~30%). Repeated identical inputs are learned by the branch predictor.
    /// </remarks>
    const uint Wrong = 30;

    /// <summary>Returns estimated execution time in picoseconds at the Steam Deck's 3.5 GHz clock (2/7 ns per cycle), adding <see cref="Wrong"/>% of the misprediction penalty to the predicted path.</summary>
    public ulong Time(string function, bool longest) {
        var (right, wrong) = (Run(function, longest, false).At.Cycles, Run(function, longest, true).At.Cycles);
        return Picoseconds(wrong <= right ? right : Zen2.Saturated(right, (ulong)((UInt128)(wrong - right) * Wrong / 100)));
    }
    PlacedFunction Function(string name) => code.Function(name);
    static ulong Picoseconds(ulong cycles) => cycles > ulong.MaxValue / 2000 ? ulong.MaxValue : cycles * 2000 / 7;

    Way Run(string function, bool longest, bool fooled) => Run(GraphOf(Function(function).Offset), new(new() { Fooled = fooled }, null, longest), null);

    /// <summary>Returns usual estimated cycles for <paramref name="function"/> keyed by statement start offset in source (0 before the first statement).</summary>
    public Dictionary<int, double> Lines(string function) {
        var lines = new Dictionary<int, double>();
        void Sum(Spent? s, Spent? until, double times) {
            for (; s is not null && !ReferenceEquals(s, until); s = s.Before) {
                if (s.Again > 0) {
                    Sum(s.Before, s.Since, times * s.Again);
                } else {
                    lines[s.Line] = lines.GetValueOrDefault(s.Line) + times * s.Cycles;
                }
            }
        }
        Sum(Run(function, false, false).Spent, null, 1 - Wrong / 100.0);
        Sum(Run(function, false, true).Spent, null, Wrong / 100.0);
        return lines;
    }

    Graph GraphOf(int offset) {
        if (graphs.TryGetValue(offset, out var known)) return known;
        var f = code.Functions.First(f => f.Offset == offset);
        var steps = new List<Instruction>();
        for (var at = offset; at < offset + f.Size; at = steps[^1].Next) {
            steps.Add(Instruction.Read(code.Text, at));
        }
        var starts = steps.Where(s => s.IsJump).SelectMany(s => new[] { s.Target, s.Next }).Append(offset).ToHashSet();
        var blocks = new Dictionary<int, Block>();
        var quotients = f.Hints.Quotients.ToDictionary(q => offset + q.At, q => q.Bits);
        for (var i = 0; i < steps.Count;) {
            var from = i;
            while (++i < steps.Count && !starts.Contains(steps[i].At) && !(steps[i - 1].IsReturn || steps[i - 1].IsFault)) { }
            var last = steps[i - 1];
            var forms = Zen2.Of([.. steps[from..i]]);
            var usual = forms.Select((form, k) => quotients.TryGetValue(steps[from + k].At, out var bits) ? Zen2.Divided(form, bits) : form).ToArray();
            blocks.Add(steps[from].At, new([.. steps[from..i]], forms, usual, last.IsJump ? last.Target : Returned,
                last.IsReturn || last.IsFault || last.IsJump && !last.IsConditional || i == steps.Count ? Returned : last.Next));
        }
        // DFS over the reducible CFG: every back-edge to an active ancestor identifies a natural loop.
        var (order, open, done, loops, before) = (new List<int>(), new HashSet<int>(), new HashSet<int>(), new Dictionary<int, Loop>(), new Dictionary<int, List<int>>());
        var ends = new List<(int Head, int Latch)>();
        var waiting = new Stack<(int At, bool Left)>([(offset, false)]);
        while (waiting.TryPop(out var next)) {
            if (next.Left) {
                open.Remove(next.At);
                order.Add(next.At);
            } else if (done.Add(next.At)) {
                open.Add(next.At);
                waiting.Push((next.At, true));
                foreach (var to in new[] { blocks[next.At].Jumps, blocks[next.At].Falls }.Where(to => to != Returned)) {
                    (before.TryGetValue(to, out var all) ? all : before[to] = []).Add(next.At);
                    if (open.Contains(to)) {
                        ends.Add((to, next.At));
                    } else {
                        waiting.Push((to, false));
                    }
                }
            }
        }
        order.Reverse();
        foreach (var (head, latch) in ends) {
            if (!loops.TryGetValue(head, out var loop)) {
                var turns = f.Loops.FirstOrDefault(l => offset + l.At == head).Turns;
                loops.Add(head, loop = new() { Head = head, Blocks = [head], Turns = turns == 0 ? throw new InvalidOperationException($"Missing loop iteration bound for `{f.Name}` at offset 0x{head - offset:x}; attach a bound to the loop label.") : turns });
            }
            loop.Latches.Add(latch);
            var inside = new Stack<int>([latch]);
            while (inside.TryPop(out var at)) {
                if (loop.Blocks.Add(at)) {
                    before[at].ForEach(inside.Push);
                }
            }
        }
        foreach (var l in loops.Values) {
            l.Steps = l.Blocks.Sum(b => blocks[b].Steps.Length);
        }
        return graphs[offset] = new(f, blocks, order, loops, [.. f.Hints.Guessed.Select(at => offset + at)], [.. f.Hints.Seldom.Select(at => offset + at)]);
    }

    Way Run(Graph g, Way way, int? line) {
        var left = new Dictionary<int, Way>();
        Walk(g, null, g.Function.Offset, way, left, line, []);
        return left.GetValueOrDefault(Returned) ?? way;      // Functions that only fault never reach Returned.
    }

    /// <summary>Simulates from <paramref name="from"/> across one iteration of <paramref name="within"/> (or the whole function when null), returning the state reaching the loop head and recording exits in <paramref name="left"/>.</summary>
    Way? Walk(Graph g, Loop? within, int from, Way way, Dictionary<int, Way> left, int? line, List<Test> tests) {
        var at = new Dictionary<int, Way> { [from] = way };
        Way? back = null;
        void Go(int to, Way w) {
            if (within?.Head == to) {
                back = Way.Join(back, w);
            } else if (to != Returned && (within is null || within.Blocks.Contains(to))) {
                at[to] = Way.Join(at.GetValueOrDefault(to), w);
            } else {
                left[to] = Way.Join(left.GetValueOrDefault(to), w);
            }
        }
        foreach (var b in g.Order) {
            if (!at.Remove(b, out var here)) {
                continue;
            }
            if (g.Loops.TryGetValue(b, out var loop) && loop != within) {
                var after = new Dictionary<int, Way>();
                Turn(g, loop, here, after, line);
                foreach (var (to, w) in after) {
                    Go(to, w);
                }
                continue;
            }
            var block = g.Blocks[b];
            here = Through(g, block, here, line);
            if (block.Steps[^1].IsReturn) {
                Go(Returned, here);
            }
            var last = block.Steps[^1];
            var goes = last.IsConditional ? here.At.Known.Flags?.Holds(last.Opcode) : null;
            if (goes is null && within is not null && last.IsConditional && within.Blocks.Contains(block.Jumps) != within.Blocks.Contains(block.Falls) && here.At.Known.Flags is { } flags) {
                tests.Add(new(b, flags, last.Opcode, !within.Blocks.Contains(block.Jumps)));
            }
            if (goes is null && last.IsConditional && !here.Longest && g.Seldom.Contains(block.Jumps) is var there && there != g.Seldom.Contains(block.Falls)) {
                goes = !there;
            }
            // Loop-closing and loop-exit branches take the same direction on every iteration except the last.
            if (goes is null && last.IsConditional && g.Guessed.Contains(last.At) && (within is null || within.Blocks.Contains(block.Jumps) && within.Blocks.Contains(block.Falls))) {
                here.At.Guess();
            }
            var jumps = block.Jumps != Returned && goes != false;
            if (block.Falls != Returned && goes != true) {
                Go(block.Falls, jumps ? here.Copy() : here);
            }
            if (jumps) {
                if (last.IsConditional) {
                    here.At.Taken();
                }
                Go(block.Jumps, here);
            }
        }
        return back;
    }

    /// <summary>Simulates a loop up to its bound or an earlier exit inferred from dominating counter tests, fast-forwarding remaining iterations once cycle deltas stabilize (period 1–4, or 16 after 32 iterations) and leaving the final iteration to run normally.</summary>
    void Turn(Graph g, Loop loop, Way way, Dictionary<int, Way> left, int? line) {
        var (ends, turns, names) = (new List<(ulong Cycles, Spent? Spent)>(), loop.Turns, new Dictionary<long, (long Cell, Past First)>());
        for (ulong turn = 1; ; turn++) {
            left.Clear();
            var (start, tests) = (way.At.Known.Copy(), new List<Test>());
            if (Walk(g, loop, loop.Head, way, left, line, tests) is not { } back) {
                return;
            }
            if (turn == 2) {
                turns = Math.Min(turns, tests.Where(t => Always(g, loop, t.Block)).Select(t => Zen2.Saturated(2, Until(t, names, back.At.Known))).DefaultIfEmpty(ulong.MaxValue).Min());
                if (turns >= Nobody) {
                    IsUnknown = true;
                    turns = Elements ?? turns;
                }
            }
            if (turn >= turns) {
                return;
            }
            way = back;
            if (turn == 1) {
                names = way.At.Known.Loosen(start);
            }
            if (ends.Count > 40) {
                continue;
            }
            ends.Add((way.At.Cycles, way.Spent));
            var n = ends.Count;
            if (n * loop.Steps < 448 && n < 32) {
                continue;
            }
            bool Alike(int p) => n > 3 * p && ends[^1].Cycles - ends[^(1 + p)].Cycles is var took && ends[^(1 + p)].Cycles - ends[^(1 + 2 * p)].Cycles == took && ends[^(1 + 2 * p)].Cycles - ends[^(1 + 3 * p)].Cycles == took;
            var period = Enumerable.Range(1, 4).FirstOrDefault(Alike, n >= 32 ? 16 : 0);
            if (period > 0 && turns > turn + 1 && (turns - turn - 1) / (ulong)period is > 0 and var more) {
                var took = ends[^1].Cycles - ends[^(1 + period)].Cycles;
                way.At.Past = took != 0 && more > ulong.MaxValue / took ? ulong.MaxValue : Zen2.Saturated(way.At.Past, more * took);
                way = way with { Spent = new(way.Spent, 0, 0, ends[^(1 + period)].Spent, more) };
                turn += more * (ulong)period;
                ends.AddRange(Enumerable.Repeat(ends[^1], 41));
            }
        }
    }

    /// <summary>Returns whether <paramref name="block"/> dominates every latch of <paramref name="loop"/> (so no iteration can loop back without visiting it).</summary>
    static bool Always(Graph g, Loop loop, int block) {
        var (seen, waiting) = (new HashSet<int> { block }, new Stack<int>([loop.Head]));
        while (waiting.TryPop(out var at)) {
            if (!loop.Blocks.Contains(at) || !seen.Add(at)) {
                continue;
            }
            if (loop.Latches.Contains(at)) {
                return false;
            }
            waiting.Push(g.Blocks[at].Jumps);
            waiting.Push(g.Blocks[at].Falls);
        }
        return true;
    }

    /// <summary>Returns iterations remaining after iteration 2 before <paramref name="test"/> exits, from the per-iteration linear step of its operands, or <see cref="ulong.MaxValue"/> if indeterminate.</summary>
    static ulong Until(Test test, Dictionary<long, (long Cell, Past First)> names, Known after) {
        // Resolve each operand to its value at iteration 2 and per-iteration step (0 for loop invariants).
        (Past First, long Step)? Side(Past p) => !names.TryGetValue(p.Of, out var n) ? (p, 0)
            : after.Cell(n.Cell) is { } next && next.Of == p.Of ? (n.First with { By = n.First.By + p.By }, next.By) : null;
        if (Side(test.Compared.Left) is not var (left, up) || Side(test.Compared.Right) is not var (right, down) || left.Of != right.Of) {
            return ulong.MaxValue;
        }
        var (apart, step) = (left.By - right.By, up - down);
        bool Ends(long turn) => (test.Compared with { Left = new(1, apart + turn * step), Right = new(1, 0) }).Holds(test.Opcode) == test.Leaves;
        if (Ends(0)) {
            return 0;
        }
        var near = step == 0 ? 0 : -apart / step;
        return near < 0 ? ulong.MaxValue : new[] { near - 1, near, near + 1 }.Where(t => t > 0 && Ends(t)).Select(t => (ulong)t).DefaultIfEmpty(ulong.MaxValue).Min();
    }

    Way Through(Graph g, Block b, Way way, int? line) {
        for (var i = 0; i < b.Steps.Length; i++) {
            ref var step = ref b.Steps[i];
            var before = way.At.Cycles;
            way.At.Run(step, (way.Longest ? b.Forms : b.Usual)[i]);
            var place = line ?? LineOf(g, step.At);
            if (step.IsCall) {
                way = Call(step, way, place);
            }
            if (way.At.Cycles != before) {
                way = way with { Spent = new(way.Spent, place, way.At.Cycles - before) };
            }
        }
        return way;
    }

    Way Call(in Instruction step, Way way, int line) {
        if (step.Opcode == 0xE8) {
            return Into(step.Target, way, line);
        }
        // Indirect call through an import slot: simulate imported Puck functions inline; charge foreign or unresolved calls only for the call itself.
        var import = slots.TryGetValue(step.Next, out var slot) ? code.Imports.FirstOrDefault(e => e.Name == slot.Target.Name) : null;
        if (import is { Convention: Convention.Puck } && Others(import) is { } other) {
            way = other.Into(other.Function(import.Symbol).Offset, way, line);
            IsUnknown |= other.IsUnknown;
            return way;
        }
        way.At.Wait(0);
        return way;
    }

    Way Into(int offset, Way way, int line) {
        var key = (offset, way.Longest, way.At.Fooled, way.At.Known.Arguments);
        if (known.TryGetValue(key, out var time)) {
            way.At.Wait(time);
            return way;
        }
        var before = way.At.Cycles;
        way = Run(GraphOf(offset), way with { Spent = null }, line) with { Spent = way.Spent };
        if (way.At.Cycles - before > Long) {
            known[key] = way.At.Cycles - before;
        }
        return way;
    }

    static int LineOf(Graph g, int at) {
        var lines = g.Function.Lines;
        var (low, high) = (0, lines.Count);
        while (low < high) {
            var middle = (low + high) / 2;
            (low, high) = lines[middle].At <= at - g.Function.Offset ? (middle + 1, high) : (low, middle);
        }
        return low == 0 ? 0 : lines[low - 1].Statement;
    }

    /// <summary>Returns the static operation weight of PIR instruction <paramref name="i"/> for inlining and unrolling budgets: 0 for metadata/wiring/control ops, stored lane count for stores, 1 for carry or indirect calls, and defined lane count otherwise.</summary>
    public static ulong Own(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return => 0,
        Pir.Store s => (ulong)s.Stored.Type.Lanes,
        Carry or CallPointer => 1,
        _ => (ulong)i.Defines.Sum(d => d.Type.Lanes),
    };

}
