using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Estimates the time a <see cref="Core"/> takes to run x86-64 machine code, by running it on a <see cref="Pipeline"/> (spec/budget.md §2).
/// </summary>
/// <remarks>
/// Extrapolates loop times and simulates known calls. Longest joins both arms of unresolved branches and uses full quotient widths.
/// Usual avoids an arm marked by <see cref="Hints.Seldom"/> when the other is unmarked (e.g. a sum rarely needs a second word)
/// and uses <see cref="Hints.Widths"/>: the usual quotient of a division and set bits of a deposit's mask.
/// Usual takes a loop that only the data ends (<see cref="Turns"/>) for as many turns as it is told, and charges one wrong guess where it ends.
/// Against the Steam Deck clock (fresh inputs each pass), 195 of 228 functions/formulas match usual within 10% and 211 within 15%, <c>gcd</c> and <c>lcm</c> at the
/// turns of the Deck's cases. <c>Zorder.next2</c>, <c>before3</c> and <c>Chance.between</c> mispredict less than average.
/// Half the <c>isqrt</c> inputs were ≥ 2^63, a case marked rare. A 64-bit quotient of 10 bits is narrower than the Deck's cases of <c>align_down</c> and
/// <c>ceil_divide</c> (about 30% low).
/// </remarks>
public sealed class Cost(MachineCode code, Core core) {
    /// <summary>The core the code is timed on; imported functions are timed on it too.</summary>
    public Core Core { get; } = core;
    /// <summary>Resolves imported Puck functions to simulate inline, or null.</summary>
    public Func<External, Cost?> Others { get; init; } = _ => null;
    /// <summary>Basic block with decoded steps, longest/usual timings, and successor offsets (or <see cref="Returned"/>).</summary>
    sealed record Block(Instruction[] Steps, Timing[] Forms, Timing[] Usual, int Jumps, int Falls);
    sealed class Loop { public int Head; public ulong Turns; public double? Usual; public int Steps; public HashSet<int> Blocks = [], Latches = []; }
    /// <summary>Unresolved loop-exit branch inside a loop.</summary>
    /// <param name="Faults">The way out ends in a fault: the check of the iteration limit, which no usual run takes.</param>
    readonly record struct Test(int Block, Compared Compared, int Opcode, bool Leaves, bool Faults);
    sealed record Graph(PlacedFunction Function, Dictionary<int, Block> Blocks, List<int> Order, Dictionary<int, Loop> Loops, HashSet<int> Guessed, HashSet<int> Seldom, Dictionary<int, double> Taken);

    /// <summary>Path carrying pipeline state, cycle log, and longest flag.</summary>
    sealed record Way(Pipeline At, Spent? Spent, bool Longest) {
        public Way Copy() => this with { At = At.Copy() };
        public static Way Join(Way? a, Way b) {
            if (a is null) return b;
            var later = b.At.Cycles > a.At.Cycles ? b : a;
            return later with { At = Pipeline.Join(a.At, b.At) };
        }
    }
    /// <summary>Cycles at a source offset, or <c>Again</c> extra copies of entries after <c>Since</c> through <c>Before</c>.</summary>
    sealed record Spent(Spent? Before, int Line, ulong Cycles, Spent? Since = null, ulong Again = 0);

    readonly Dictionary<int, Graph> graphs = [];
    readonly Dictionary<(int, int, bool, bool, int, (Past, Past, Past, Past, Past, Past)), ulong> known = [];
    /// <summary>A jump with a share from a `usual` block's cases that this run sends the less usual way, or -1.</summary>
    int flipped = -1;
    readonly Dictionary<int, Fixup> slots = code.Fixups.Where(f => f.Target.Kind == SymbolKind.Import).ToDictionary(f => f.Next);
    const int Returned = -1;
    /// <summary>Callee cycle threshold for memoizing past the reorder window.</summary>
    const ulong Long = 500;
    /// <summary>Unknown-count threshold covering full counters and maximum view lengths for strides up to 4 KiB.</summary>
    const ulong Nobody = uint.MaxValue / 4096;

    /// <summary>Iteration count for unknown loops (at least two already simulated), or null to keep the limit.</summary>
    public ulong? Elements { get; init; }
    /// <summary>Stays true if a limit remains ≥ <see cref="Nobody"/> after iteration two or an imported estimator reports an unknown count.</summary>
    public bool IsUnknown { get; private set; }

    /// <summary>Usual turns of a loop whose end only the data decides, as Stein's loop in <c>Wholes.gcd</c>; null charges its limit.</summary>
    /// <remarks>Such a count belongs to the cases. Measured on the Steam Deck, <c>gcd</c> took 12.6 turns over numbers below 2^20 and 43.7 over any <c>u64</c>,
    /// against its limit of 64.</remarks>
    public double? Turns { get; init; }
    /// <summary>True if the usual estimate met a loop whose end only the data decides (<see cref="Turns"/>).</summary>
    public bool IsTurned { get; private set; }

    /// <summary>The share in percent of unresolved data branches (<see cref="Hints.Guessed"/>), loop exits aside, that the core guesses wrong.</summary>
    /// <remarks>Repeated identical inputs are learned; the core's share is of fresh ones (<see cref="Core.Miss"/>).</remarks>
    uint Wrong => (uint)Core.Miss.Wrong;

    /// <summary>The slot of the first dispatch group that the run being made begins at (<see cref="Pipeline"/>).</summary>
    int slot;

    /// <summary>Returns estimated picoseconds at the core's clock, or <c>ulong.MaxValue</c> on conversion overflow.</summary>
    /// <remarks>
    /// A core begins code at any slot of a dispatch group, as the code before it leaves the group, and the start can cascade through a unit that
    /// many instructions share: Zen 2's one multiplier priced <c>Rotations.turn</c> 78 cycles from one slot and 84 from another. So the price is
    /// the mean over every slot, each run whole. Adds <see cref="Wrong"/>% of any extra cycles with all guesses wrong. That share, the clock's
    /// ratio and the mean truncate.
    /// </remarks>
    public ulong Time(string function, bool longest) {
        var sum = UInt128.Zero;
        try {
            for (slot = 0; slot < Core.Dispatch; slot++) {
                var once = Once(function, longest);
                if (once == ulong.MaxValue) return ulong.MaxValue;
                sum += once;
            }
        } finally {
            slot = 0;
        }
        return (ulong)(sum / (uint)Core.Dispatch);
    }

    /// <summary>The picoseconds of one run from <see cref="slot"/>.</summary>
    ulong Once(string function, bool longest) {
        var (right, wrong) = (Run(function, longest, false).At.Cycles, Run(function, longest, true).At.Cycles);
        var usual = wrong <= right ? right : Pipeline.Saturated(right, (ulong)((UInt128)(wrong - right) * Wrong / 100));
        if (longest) return Core.Picoseconds(usual);
        // Each jump with a share from a `usual` block's cases goes the usual way above. Its other way adds what it costs, as often as the cases take it.
        var more = 0.0;
        foreach (var (at, share) in code.Functions.SelectMany(f => (f.Hints.Taken ?? []).Select(t => (At: f.Offset + t.At, t.Share))).Where(t => t.Share is > 0 and < 1)) {
            flipped = at;
            var other = Run(function, false, false).At.Cycles;
            flipped = -1;
            more += Math.Min(share, 1 - share) * Math.Max(0, (double)other - right);
        }
        return Core.Picoseconds(Pipeline.Saturated(usual, (ulong)Math.Round(more)));
    }
    PlacedFunction Function(string name) => code.Function(name);

    Way Run(string function, bool longest, bool fooled) => Run(GraphOf(Function(function).Offset), new(new(Core, slot) { Fooled = fooled }, null, longest), null);

    /// <summary>Returns usual estimated cycles by UTF-16 source offset (0 before the first mark), charging calls to their callers: the mean over
    /// every slot of the first dispatch group, as <see cref="Time"/> takes.</summary>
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
        try {
            for (slot = 0; slot < Core.Dispatch; slot++) {
                Sum(Run(function, false, false).Spent, null, (1 - Wrong / 100.0) / Core.Dispatch);
                Sum(Run(function, false, true).Spent, null, Wrong / 100.0 / Core.Dispatch);
            }
        } finally {
            slot = 0;
        }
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
        var widths = f.Hints.Widths.ToDictionary(q => offset + q.At, q => q.Bits);
        for (var i = 0; i < steps.Count;) {
            var from = i;
            while (++i < steps.Count && !starts.Contains(steps[i].At) && !(steps[i - 1].IsReturn || steps[i - 1].IsFault)) { }
            var last = steps[i - 1];
            var forms = Core.Of([.. steps[from..i]]);
            var usual = forms.Select((form, k) => widths.TryGetValue(steps[from + k].At, out var bits) ? Core.Sized(steps[from + k], form, bits) : form).ToArray();
            blocks.Add(steps[from].At, new([.. steps[from..i]], forms, usual, last.IsJump ? last.Target : Returned,
                last.IsReturn || last.IsFault || last.IsJump && !last.IsConditional || i == steps.Count ? Returned : last.Next));
        }
        // Reducible CFG: back-edge to active ancestor marks a loop.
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
                loops.Add(head, loop = new() { Head = head, Blocks = [head], Usual = f.Hints.Turns?.Where(t => offset + t.At == head).Select(t => (double?)t.Turns).FirstOrDefault(), Turns = turns == 0 ? throw new InvalidOperationException($"Missing loop iteration bound for `{f.Name}` at offset 0x{head - offset:x}; attach a bound to the loop label.") : turns });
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
        return graphs[offset] = new(f, blocks, order, loops, [.. f.Hints.Guessed.Select(at => offset + at)], [.. f.Hints.Seldom.Select(at => offset + at)],
            (f.Hints.Taken ?? []).ToDictionary(t => offset + t.At, t => t.Share));
    }

    Way Run(Graph g, Way way, int? line) {
        var left = new Dictionary<int, Way>();
        Walk(g, null, g.Function.Offset, way, left, line, []);
        return left.GetValueOrDefault(Returned) ?? way;      // Fault-only functions never return.
    }

    /// <summary>Simulates one iteration or function, collecting exits in <paramref name="left"/>. Returns the merged path to the next iteration or null.</summary>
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
            var leaves = within is not null && last.IsConditional && within.Blocks.Contains(block.Jumps) != within.Blocks.Contains(block.Falls);
            if (goes is null && leaves && here.At.Known.Flags is { } flags) {
                var outside = within!.Blocks.Contains(block.Jumps) ? block.Falls : block.Jumps;
                tests.Add(new(b, flags, last.Opcode, !within.Blocks.Contains(block.Jumps), outside != Returned && g.Blocks[outside].Steps[^1].IsFault));
            }
            // The cases of a `usual` block say how often this jump is taken: the usual way is the more frequent one, and the other share is guessed wrong.
            // A jump out of the loop being walked takes no share: the cases' count of its turns ends the loop (Turn), and a share that kept the walk in
            // it on every turn would leave nothing to go on after the last.
            if (goes is null && last.IsConditional && !here.Longest && !leaves && g.Taken.TryGetValue(last.At, out var share)) {
                goes = share >= 0.5 != (last.At == flipped);
                if (last.At != flipped) here.At.Expect(Math.Min(share, 1 - share));
            }
            if (goes is null && last.IsConditional && !here.Longest && g.Seldom.Contains(block.Jumps) is var there && there != g.Seldom.Contains(block.Falls)) {
                goes = !there;
            }
            // Assume loop exits are predictable because only the last iteration changes direction.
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

    /// <summary>Refines the iteration limit using exit tests that dominate all latches.</summary>
    /// <remarks>Once iterations × loop size reaches 448 instructions or 32 iterations pass, extrapolate periods of 1–4 iterations.
    /// From iteration 32, use groups of 16 if no period matches. Leave the last iteration to simulate.</remarks>
    void Turn(Graph g, Loop loop, Way way, Dictionary<int, Way> left, int? line) {
        var (ends, turns, names, data) = (new List<(ulong Cycles, Spent? Spent)>(), loop.Turns, new Dictionary<long, (long Cell, Past First)>(), false);
        for (ulong turn = 1; ; turn++) {
            left.Clear();
            var (start, tests) = (way.At.Known.Copy(), new List<Test>());
            if (Walk(g, loop, loop.Head, way, left, line, tests) is not { } back) {
                return;
            }
            if (data && turn >= turns) {
                foreach (var w in left.Values) w.At.Missed();
            }
            if (turn == 2) {
                var solved = tests.Where(t => Always(g, loop, t.Block)).Select(t => Pipeline.Saturated(2, Until(t, names, back.At.Known))).DefaultIfEmpty(ulong.MaxValue).Min();
                turns = Math.Min(turns, solved);
                var ended = !tests.Any(t => !t.Faults && (Counts(t, names, back.At.Known) || Always(g, loop, t.Block) && Until(t, names, back.At.Known) != ulong.MaxValue));
                if (!way.Longest && loop.Usual is { } counted) {
                    // The cases of a `usual` block counted this loop's turns. Where only the data ends it, its exit is still guessed wrong about once.
                    (turns, data) = (Math.Clamp((ulong)Math.Round(counted), 1, turns), ended);
                } else if (turns >= Nobody) {
                    IsUnknown = true;
                    turns = Elements ?? turns;
                } else if (!way.Longest && ended) {
                    // Only the data ends this loop: its exit is guessed wrong about once, and its count is that of the cases.
                    (IsTurned, data) = (true, true);
                    if (Turns is { } usual) turns = Math.Clamp((ulong)Math.Round(usual), 2, turns);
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
                way.At.Past = took != 0 && more > ulong.MaxValue / took ? ulong.MaxValue : Pipeline.Saturated(way.At.Past, more * took);
                way = way with { Spent = new(way.Spent, 0, 0, ends[^(1 + period)].Spent, more) };
                turn += more * (ulong)period;
                ends.AddRange(Enumerable.Repeat(ends[^1], 41));
            }
        }
    }

    /// <summary>True if <paramref name="block"/> dominates every latch of <paramref name="loop"/>.</summary>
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

    /// <summary>True if a side of the exit test steps by a constant each turn, as a counter does even toward an unknown end.</summary>
    static bool Counts(Test test, Dictionary<long, (long Cell, Past First)> names, Known after) {
        bool Steps(Past p) => names.TryGetValue(p.Of, out var n) && after.Cell(n.Cell) is { } next && next.Of == p.Of && next.By != 0;
        return Steps(test.Compared.Left) || Steps(test.Compared.Right);
    }

    /// <summary>Estimates iterations to exit from iteration two (0 for exit now, <c>ulong.MaxValue</c> if unknown).</summary>
    static ulong Until(Test test, Dictionary<long, (long Cell, Past First)> names, Known after) {
        // Map each operand to (value at iteration 2, step per iteration; 0 if invariant).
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
        // Import slot: inline Puck functions; charge foreign calls for the call alone.
        var import = slots.TryGetValue(step.Next, out var slot) ? code.Imports.FirstOrDefault(e => e.Name == slot.Target.Name) : null;
        if (import is { Convention: Convention.Puck } && Others(import) is { } other) {
            if (other.Core != Core) {
                throw new InvalidOperationException($"`{import.Name}` is priced on {other.Core.Name} and its caller on {Core.Name}");
            }
            way = other.Into(other.Function(import.Symbol).Offset, way, line);
            IsUnknown |= other.IsUnknown;
            IsTurned |= other.IsTurned;
            return way;
        }
        way.At.Wait(0);
        return way;
    }

    Way Into(int offset, Way way, int line) {
        var key = (offset, way.At.Slot, way.Longest, way.At.Fooled, flipped, way.At.Known.Arguments);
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

    /// <summary>Counts result lanes for body size, stored lanes for stores and one for carry or indirect calls.</summary>
    /// <remarks>Constants, proofs, vector construction, lane extraction/insertion and terminators count zero.</remarks>
    public static ulong Own(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return => 0,
        Pir.Store s => (ulong)s.Stored.Type.Lanes,
        Carry or CallPointer => 1,
        _ => (ulong)i.Defines.Sum(d => d.Type.Lanes),
    };

}
