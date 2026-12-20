using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// How long the longest way through a function's machine code takes on the Steam Deck (spec/budget.md §2): <see cref="Zen2"/> runs it, both
/// ways at each branch, a loop until its turns take alike and then all of them, and a call with what it calls. What it imports takes what its interface says.
/// </summary>
public sealed class Cost(MachineCode code, Func<External, ulong> imports) {
    /// <summary>A stretch that only its end leaves, with the stretches that may follow.</summary>
    sealed record Block(Instruction[] Steps, Form[] Forms, int Jumps, int Falls);
    sealed class Loop { public int Head; public ulong Turns; public int Steps; public HashSet<int> Blocks = []; }
    sealed record Graph(PlacedFunction Function, Dictionary<int, Block> Blocks, List<int> Order, Dictionary<int, Loop> Loops);

    /// <summary>A way so far: the processor as it stands, and which lines its time went to.</summary>
    sealed record Way(Zen2 At, Spent? Spent) {
        public Way Copy() => new(At.Copy(), Spent);
        public static Way Join(Way? a, Way b) {
            if (a is null) return b;
            var later = b.At.Cycles > a.At.Cycles ? b : a;
            return new(Zen2.Join(a.At, b.At), later.Spent);
        }
    }
    /// <summary>Cycles that went to a line; or the ones since <see cref="Since"/>, so many times more.</summary>
    sealed record Spent(Spent? Before, int Line, ulong Cycles, Spent? Since = null, ulong Again = 0);

    readonly Dictionary<int, Graph> graphs = [];
    readonly Dictionary<int, ulong> known = [];
    readonly Dictionary<int, Fixup> slots = code.Fixups.Where(f => f.Target.Kind == SymbolKind.Import).ToDictionary(f => f.Next);
    const int Returned = -1;
    /// <summary>Of a callee that is longer than the processor looks ahead, the time is found once.</summary>
    const ulong Long = 2000;

    /// <summary>In picoseconds, at the Deck's 3.5 GHz.</summary>
    public ulong Time(string function) => Picoseconds(Run(function).At.Cycles);
    static ulong Picoseconds(ulong cycles) => cycles > ulong.MaxValue / 2000 ? ulong.MaxValue : cycles * 2000 / 7;

    Way Run(string function) => Run(GraphOf(code.Function(function).Offset), new(new(), null), null);

    /// <summary>The same by line, where its statement starts in the source.</summary>
    public Dictionary<int, double> Lines(string function) {
        var lines = new Dictionary<int, double>();
        void Sum(Spent? s, Spent? until, double times) {
            for (; s is not null && s != until; s = s.Before) {
                if (s.Again > 0) {
                    Sum(s.Before, s.Since, times * s.Again);
                } else {
                    lines[s.Line] = lines.GetValueOrDefault(s.Line) + times * s.Cycles;
                }
            }
        }
        Sum(Run(function).Spent, null, 1);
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
        for (var i = 0; i < steps.Count;) {
            var from = i;
            while (++i < steps.Count && !starts.Contains(steps[i].At) && !(steps[i - 1].IsReturn || steps[i - 1].IsFault)) { }
            var last = steps[i - 1];
            blocks.Add(steps[from].At, new([.. steps[from..i]], Zen2.Of([.. steps[from..i]]), last.IsJump ? last.Target : Returned,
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
        return graphs[offset] = new(f, blocks, order, loops);
    }

    Way Run(Graph g, Way way, int? line) {
        var left = new Dictionary<int, Way>();
        Walk(g, null, g.Function.Offset, way, left, line);
        return left.GetValueOrDefault(Returned) ?? way;      // what never returns ends the program
    }

    /// <summary>Goes from one block on, once through a loop or through the whole function, and gives the way that is back at the start; the ways out go to <paramref name="left"/>.</summary>
    Way? Walk(Graph g, Loop? within, int from, Way way, Dictionary<int, Way> left, int? line) {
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
            if (block.Falls != Returned) {
                Go(block.Falls, block.Jumps == Returned ? here : here.Copy());
            }
            if (block.Jumps != Returned) {
                if (block.Steps[^1].IsConditional) {
                    here.At.Taken();
                }
                Go(block.Jumps, here);
            }
        }
        return back;
    }

    /// <summary>A loop's turns: each, until as many as the processor looks ahead over have taken alike, one by one or in twos, threes or fours; then the rest at once, but for the last.</summary>
    void Turn(Graph g, Loop loop, Way way, Dictionary<int, Way> left, int? line) {
        var ends = new List<(ulong Cycles, Spent? Spent)>();
        for (ulong turn = 1; ; turn++) {
            left.Clear();
            if (Walk(g, loop, loop.Head, way, left, line) is not { } back || turn == loop.Turns) {
                return;
            }
            way = back;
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
            if (period > 0 && (loop.Turns - turn - 1) / (ulong)period is > 0 and var more) {
                var took = ends[^1].Cycles - ends[^(1 + period)].Cycles;
                way.At.Past = took != 0 && more > ulong.MaxValue / took ? ulong.MaxValue : Zen2.Saturated(way.At.Past, more * took);
                way = way with { Spent = new(way.Spent, 0, 0, ends[^(1 + period)].Spent, more) };
                turn += more * (ulong)period;
                ends.AddRange(Enumerable.Repeat(ends[^1], 41));
            }
        }
    }

    Way Through(Graph g, Block b, Way way, int? line) {
        for (var i = 0; i < b.Steps.Length; i++) {
            ref var step = ref b.Steps[i];
            var before = way.At.Cycles;
            way.At.Run(step, b.Forms[i]);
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
            var callee = GraphOf(step.Target);
            if (known.TryGetValue(step.Target, out var time)) {
                way.At.Wait(time);
                return way;
            }
            var before = way.At.Cycles;
            way = Run(callee, way with { Spent = null }, line) with { Spent = way.Spent };
            if (way.At.Cycles - before > Long) {
                known[step.Target] = way.At.Cycles - before;
            }
            return way;
        }
        // Through a slot: another module's function, or the platform's, whose time nobody knows.
        var import = slots.TryGetValue(step.Next, out var slot) ? code.Imports.FirstOrDefault(e => e.Name == slot.Target.Name) : null;
        way.At.Wait(import is { Convention: Convention.Puck } && imports(import) is var picoseconds ? picoseconds == ulong.MaxValue ? picoseconds : picoseconds / 2000 * 7 + picoseconds % 2000 * 7 / 2000 : 0);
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
