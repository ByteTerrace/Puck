using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// How long a function's machine code takes on the Steam Deck (spec/budget.md §2): <see cref="Zen2"/> runs it, both ways at each branch, a loop until its
/// turns take alike and then all of them, and a call with what it calls. At the longest that is every way there is. Usually what seldom runs is left out, as
/// the end of a type or the second word of a sum, and a quotient is as wide as those of its kind mostly are (<see cref="Hints"/>).
/// </summary>
/// <remarks>
/// Beside the Deck's clock, 202 of 228 functions and formulas that were timed over new cases in every pass take what is usually said here to within 15 of 100. What is further off:
/// a loop that ends by its data is given its bound (<c>Wholes.gcd</c> and <c>lcm</c>, up to three times too long, which is right only at the longest); of the choices by data in
/// <c>Zorder.next2</c>, <c>before3</c> and <c>Chance.between</c> fewer are guessed wrong than most; a root of a whole number from 2^63 on is taken to be rare, and was half of
/// the cases; and not explained are <c>Rotations.between</c> and <c>about</c>, <c>Headings.between</c>, <c>Vectors.unit2</c>, <c>unit3</c> and <c>unit4</c>, all a third to three quarters too long.
/// </remarks>
public sealed class Cost(MachineCode code) {
    /// <summary>The code of what is imported, where it is at hand: a call then runs through it as through one of its own.</summary>
    public Func<External, Cost?> Others { get; init; } = _ => null;
    /// <summary>A stretch that only its end leaves, with the stretches that may follow.</summary>
    sealed record Block(Instruction[] Steps, Timing[] Forms, Timing[] Usual, int Jumps, int Falls);
    sealed class Loop { public int Head; public ulong Turns; public int Steps; public HashSet<int> Blocks = [], Latches = []; }
    /// <summary>A jump that leaves a loop, or does not, by a compare of what is not known.</summary>
    readonly record struct Test(int Block, Compared Compared, int Opcode, bool Leaves);
    sealed record Graph(PlacedFunction Function, Dictionary<int, Block> Blocks, List<int> Order, Dictionary<int, Loop> Loops, HashSet<int> Guessed, HashSet<int> Seldom);

    /// <summary>A way so far: the processor as it stands, and which lines its time went to.</summary>
    sealed record Way(Zen2 At, Spent? Spent, bool Longest) {
        public Way Copy() => this with { At = At.Copy() };
        public static Way Join(Way? a, Way b) {
            if (a is null) return b;
            var later = b.At.Cycles > a.At.Cycles ? b : a;
            return later with { At = Zen2.Join(a.At, b.At) };
        }
    }
    /// <summary>Cycles that went to a line; or the ones since <see cref="Since"/>, so many times more.</summary>
    sealed record Spent(Spent? Before, int Line, ulong Cycles, Spent? Since = null, ulong Again = 0);

    readonly Dictionary<int, Graph> graphs = [];
    readonly Dictionary<(int, bool, bool, (Past, Past, Past, Past, Past, Past)), ulong> known = [];
    readonly Dictionary<int, Fixup> slots = code.Fixups.Where(f => f.Target.Kind == SymbolKind.Import).ToDictionary(f => f.Next);
    const int Returned = -1;
    /// <summary>Of a callee that is longer than the processor looks ahead, the time is found once.</summary>
    const ulong Long = 500;
    /// <summary>So many turns or more are no count that anybody gave, but a counter's whole range, or all that a view can have of elements of up to 4 KiB.</summary>
    const ulong Nobody = uint.MaxValue / 4096;

    /// <summary>The turns that a loop is given whose count nobody can know; without it, its bound.</summary>
    public ulong? Elements { get; init; }
    /// <summary>Whether the last way gone had such a loop.</summary>
    public bool IsUnknown { get; private set; }

    /// <summary>
    /// Of a hundred jumps that go by data (<see cref="Hints.Guessed"/>), how many the processor guesses wrong. Counted on the Deck for the
    /// fifteen functions of std that have such jumps, with cases drawn anew in every pass and the middle of seven passes: 8.7 of the 29 on their ways. With
    /// the same cases again and again it learns them.
    /// </summary>
    const uint Wrong = 30;

    /// <summary>In picoseconds, at the Deck's 3.5 GHz: the way with every guess right, and the share of what it takes longer with every one wrong.</summary>
    public ulong Time(string function, bool longest) {
        var (right, wrong) = (Run(function, longest, false).At.Cycles, Run(function, longest, true).At.Cycles);
        return Picoseconds(wrong <= right ? right : Zen2.Saturated(right, (ulong)((UInt128)(wrong - right) * Wrong / 100)));
    }
    PlacedFunction Function(string name) => code.Function(name);
    static ulong Picoseconds(ulong cycles) => cycles > ulong.MaxValue / 2000 ? ulong.MaxValue : cycles * 2000 / 7;

    Way Run(string function, bool longest, bool fooled) => Run(GraphOf(Function(function).Offset), new(new() { Fooled = fooled }, null, longest), null);

    /// <summary>What it usually takes by line, where its statement starts in the source.</summary>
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
        // Depth first: an edge back to what is still open is a loop's, for our code has no other.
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
                loops.Add(head, loop = new() { Head = head, Blocks = [head], Turns = turns == 0 ? throw new InvalidOperationException($"nobody has said how often {f.Name} turns at {head - offset:x}; give the label its turns") : turns });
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
        return left.GetValueOrDefault(Returned) ?? way;      // what never returns ends the program
    }

    /// <summary>Goes from one block on, once through a loop or through the whole function, and gives the way that is back at the start; the ways out go to <paramref name="left"/>.</summary>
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
            // A loop's own jump and one that leaves it go the same way each turn but one.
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

    /// <summary>
    /// A loop's turns: each, until as many as the processor looks ahead over have taken alike, one by one or in twos, threes or fours; then the
    /// rest at once, but for the last. Its bound is the most; what it compares may say that it ends before.
    /// </summary>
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

    /// <summary>Whether every turn comes to a block: without it, no way leads from the head back to it.</summary>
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

    /// <summary>How many more turns a loop has that started this one with these names, before a test ends it: what each turn adds, from where it began, up to the limit.</summary>
    static ulong Until(Test test, Dictionary<long, (long Cell, Past First)> names, Known after) {
        // Each side is a first value and a step; a limit's step is none.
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
        // Through a slot: another module's function, or the platform's, whose time nobody knows.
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

    /// <summary>The steps of one instruction, by which the passes tell a body's size: one for each lane of its result, or of what it stores.</summary>
    public static ulong Own(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return => 0,
        Pir.Store s => (ulong)s.Stored.Type.Lanes,
        Carry or CallPointer => 1,
        _ => (ulong)i.Defines.Sum(d => d.Type.Lanes),
    };

}
