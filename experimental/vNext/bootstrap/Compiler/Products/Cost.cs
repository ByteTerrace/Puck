using System.Collections.Concurrent;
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
/// Usual assumes the iteration count supplied by <see cref="Turns"/> for data-dependent loops and charges one misprediction on loop exit.
/// Against the Steam Deck clock (fresh inputs each pass), 195 of 228 functions/formulas match usual within 10% and 211 within 15%, with <c>gcd</c> and <c>lcm</c> using the
/// iteration counts of the Steam Deck cases. <c>Morton.next_in_box2</c>, <c>before3</c> and <c>Chance.uniform</c> mispredict less than average.
/// Half the <c>isqrt</c> inputs were ≥ 2^63, a case marked rare. A 64-bit quotient of 10 bits is narrower than the Steam Deck cases of <c>align_down</c> and
/// <c>ceil_divide</c> (about 30% low).
/// </remarks>
public sealed class Cost(MachineCode code, Core core) {
    /// <summary>The core the code is timed on; imported functions are timed on it too.</summary>
    public Core Core { get; } = core;
    public MachineCode Code => code;
    /// <summary>Resolves imported Puck functions to simulate inline, or null.</summary>
    public Func<External, Cost?> Others { get; init; } = _ => null;
    /// <summary>The cost of <paramref name="code"/> and of the images of <paramref name="modules"/> that it calls, each of them made once.</summary>
    /// <param name="elements">Sets <see cref="Elements"/>, and <paramref name="turns"/>, <paramref name="cores"/> and <paramref name="watched"/> their like, for all of them.</param>
    public static Cost Of(MachineCode code, Core core, IReadOnlyDictionary<string, ModuleProduct> modules, Tier? tier = null, ulong? elements = null, double? turns = null, int cores = 1, int watched = 32) =>
        For(core, modules, tier, elements, turns, cores, watched)(code);

    /// <summary>The same for the code of several functions, which share the costs of the images that they call.</summary>
    /// <param name="shares">Sets <see cref="Shares"/>. The same code then has one cost, however often it is asked for.</param>
    public static Func<MachineCode, Cost> For(Core core, IReadOnlyDictionary<string, ModuleProduct> modules, Tier? tier = null, ulong? elements = null, double? turns = null, int cores = 1, int watched = 32, bool shares = false) {
        var made = new ConcurrentDictionary<string, Cost?>(StringComparer.Ordinal);
        var had = new ConcurrentDictionary<MachineCode, Cost>(ReferenceEqualityComparer.Instance);
        Cost New(MachineCode code) => new(code, core) { Elements = elements, Turns = turns, Cores = cores, Watched = watched, Shares = shares, Others = e => made.GetOrAdd(e.Library, Image) };
        Cost? Image(string name) => modules.TryGetValue(name, out var m) && (tier == Tier.Upper ? m.Machines?.Upper : m.Machine) is { } code ? One(code) : null;
        Cost One(MachineCode code) => shares ? had.GetOrAdd(code, New) : New(code);
        return One;
    }
    /// <summary>The iterations after which a loop without a repeating period is taken to go on as it did (<see cref="Rounds"/>). Each loop inside another multiplies the walks by it,
    /// so from the fourth on it is no more than <see cref="Deep"/>, which moves a time by some percent.</summary>
    int Watched { get => keeping < 4 ? field : Math.Min(field, Deep); init; } = 32;
    const int Deep = 16;
    /// <summary>The cores that share a loop whose steps are free of each other. A plan is admitted by what its tick takes on one.</summary>
    public int Cores { get; init; } = 1;
    /// <summary>Picoseconds until a helper that sleeps begins its first range (<see cref="Splitting"/>). A tick comes so seldom that its helpers sleep before each.</summary>
    const ulong Waking = 10_000_000;
    /// <summary>Basic block with decoded steps, longest/usual timings, and successor offsets (or <see cref="Returned"/>).</summary>
    sealed record Block(Instruction[] Steps, Timing[] Forms, Timing[] Usual, int Jumps, int Falls);
    sealed class Loop { public int Head; public ulong Turns; public double? Usual; public int Steps; public HashSet<int> Blocks = [], Latches = []; }
    /// <summary>Unresolved loop-exit branch inside a loop.</summary>
    /// <param name="Faults">The way out ends in a fault: the check of the iteration limit, which no usual run takes.</param>
    readonly record struct Test(int Block, Compared Compared, int Opcode, bool Leaves, bool Faults);
    sealed record Graph(PlacedFunction Function, Dictionary<int, Block> Blocks, List<int> Order, Dictionary<int, Loop> Loops, HashSet<int> Guessed, HashSet<int> Seldom, Dictionary<int, double> Taken);

    /// <summary>
    /// Path carrying pipeline state, cycle log, longest flag, the jumps with a share that it sends their less usual way, whether it logs its cycles
    /// (only <see cref="Lines"/> reads the log, which holds a record for every instruction that took a cycle), and the jumps with a share that it met.
    /// </summary>
    sealed record Way(Pipeline At, Spent? Spent, bool Longest, Flip? Flipped = null, bool Logs = false, HashSet<int>? Met = null) {
        /// <summary>The number of the cycle of calls whose function is being walked, or 0.</summary>
        public int Cycle { get; init; }
        public Way Copy() => this with { At = At.Copy() };
        public static Way Join(Way? a, Way b) {
            if (a is null) return b;
            var later = b.At.Cycles > a.At.Cycles ? b : a;
            return later with { At = Pipeline.Join(a.At, b.At) };
        }
    }
    /// <summary>A jump that goes its less usual way, and those before it that lead there.</summary>
    sealed record Flip(int At, Flip? Before) {
        public bool Has(int at) => At == at || Before?.Has(at) == true;
    }
    /// <summary>Cycles at a source offset, or <c>Again</c> extra copies of entries after <c>Since</c> through <c>Before</c>.</summary>
    sealed record Spent(Spent? Before, int Line, ulong Cycles, Spent? Since = null, double Again = 0);

    // Slots execute in parallel inside Time, so shared caches are concurrent.
    readonly ConcurrentDictionary<int, Graph> graphs = [];
    readonly ConcurrentDictionary<(int, int, bool, bool, Flip?, (Past, Past, Past, Past, Past, Past)), (ulong Time, HashSet<int>? Met)> known = [];
    /// <summary>
    /// Calls estimated while walking a loop that may be re-walked (<see cref="Turn"/>), recorded per thread so they can be invalidated on re-walk.
    /// </summary>
    [ThreadStatic] static List<(Cost Cost, (int, int, bool, bool, Flip?, (Past, Past, Past, Past, Past, Past)) Key)>? journal;
    /// <summary>
    /// Whether a call that takes long has one time for the same arguments, whoever makes it, so that the functions of a program share the times of what they call. Without it a time
    /// is that of the first call that was walked, with what its caller left in the pipeline, and belongs to the one function that was asked for. For <see cref="Own(string, out bool)"/> alone, and only where <see cref="Watched"/> is no more than <see cref="Deep"/>, as it
    /// would else depend on the loops around the call.
    /// </summary>
    /// <remarks>Of 326 functions of the compiler that take 20 ns and more, 311 have the same time as without it to within a tenth, and the other 15 have 0.67 to 2 times that.</remarks>
    public bool Shares { get; init; }
    readonly ConcurrentDictionary<(int, (Past, Past, Past, Past, Past, Past)), Lazy<(ulong Time, bool IsUnknown)>> shared = [];
    /// <summary>Whether the call that is walked on this thread met what makes a time unknown (<see cref="IsUnknown"/>).</summary>
    [ThreadStatic] static bool unknown;

    /// <summary>The time of a call that finds nothing in the pipeline, with what its arguments say.</summary>
    (ulong Time, bool IsUnknown) Alone(int offset, (Past, Past, Past, Past, Past, Past) arguments) {
        var outer = unknown;
        unknown = false;
        try {
            return (Whole(offset, new(new(Core, 0) { Known = new(arguments) }, null, false), null).At.Cycles, unknown);
        } finally {
            unknown = outer;
        }
    }
    /// <summary>Nesting depth of active loops on this thread that may be re-walked.</summary>
    [ThreadStatic] static int keeping;
    /// <summary>
    /// Cached import estimators resolved once by <see cref="Others"/> before parallel slot simulation begins.
    /// </summary>
    readonly ConcurrentDictionary<string, Cost?> resolved = new(StringComparer.Ordinal);
    /// <summary>True once every import this code reaches is resolved.</summary>
    bool resolvedAll;
    readonly Dictionary<int, Fixup> slots = code.Fixups.Where(f => f.Target.Kind == SymbolKind.Import).ToDictionary(f => f.Next);
    const int Returned = -1;
    /// <summary>Callee cycle threshold for memoizing past the reorder window.</summary>
    const ulong Long = 500;
    /// <summary>Unknown-count threshold covering full counters and maximum view lengths for strides up to 4 KiB. Below it only the 65,535 of a count of 16 bits
    /// says no more than its type.</summary>
    const ulong Nobody = uint.MaxValue / 4096;
    /// <summary>The element counts that a function of an unknown count is priced at (<see cref="Elements"/>): what 100 more take is the time for each.</summary>
    public const ulong Few = 100, Many = 200;

    /// <summary>Iteration count for unknown loops (at least two already simulated), or null to keep the limit.</summary>
    public ulong? Elements { get; init; }
    /// <summary>Stays true if a loop has no limit (<see cref="IsEndless"/>), a counter goes toward an unknown end that may lie past <see cref="Many"/>, or an imported
    /// estimator reports an unknown count.</summary>
    public bool IsUnknown { get; private set; }
    /// <summary>Stays true if a loop was met of which nobody knows a limit: one that remains ≥ <see cref="Nobody"/> after iteration two, or is past <see cref="Many"/> all that a
    /// count of 16 bits holds. A time without <see cref="Elements"/> then says nothing.</summary>
    public bool IsEndless { get; private set; }

    /// <summary>Usual iteration count for a data-dependent loop such as Stein's loop in <c>Integers.gcd</c>; null charges its limit.</summary>
    /// <remarks>Such a count depends on the workload. Measured on the Steam Deck, <c>gcd</c> took 12.6 iterations over numbers below 2^20 and 43.7 over any <c>u64</c>,
    /// against its limit of 64.</remarks>
    public double? Turns { get; init; }
    /// <summary>Gets whether the usual estimate encountered a data-dependent loop (<see cref="Turns"/>).</summary>
    public bool IsTurned { get; private set; }

    /// <summary>The share in percent of unresolved data branches (<see cref="Hints.Guessed"/>), loop exits aside, that the core guesses wrong.</summary>
    /// <remarks>Repeated identical inputs are learned; the core's share is of fresh ones (<see cref="Core.Miss"/>).</remarks>
    uint Wrong => (uint)Core.Miss.Wrong;

    /// <summary>Returns estimated picoseconds at the core's clock, or <c>ulong.MaxValue</c> on conversion overflow.</summary>
    /// <remarks>
    /// Code can start at any slot of a dispatch group depending on prior instructions, shifting execution across shared units: on Zen 2, one multiplier
    /// estimated <c>Rotations.rotate_vector</c> at 78 cycles from one slot and 84 from another. Averages full runs across all dispatch slots in parallel, adds
    /// <see cref="Wrong"/>% of any extra cycles with all guesses wrong, and truncates the share, clock ratio, and mean.
    /// </remarks>
    public ulong Time(string function, bool longest) => Mean(slot => Once(function, longest, slot, null));

    /// <summary>
    /// The usual picoseconds from the answer of one call to that of the next, as <see cref="Time"/> takes them, where each call waits for the answer of the one before:
    /// how a clock times a function in a loop. A call alone waits until its last instruction is dispatched; here the core has dispatched the next call before the answer is there.
    /// </summary>
    /// <param name="arguments">The words that the function takes. Each waits for the answer, and what takes none of them does not.</param>
    public ulong Chained(string function, int arguments) => Mean(slot => Once(function, false, slot, arguments)) is not ulong.MaxValue and var all ? all / Followed : ulong.MaxValue;
    /// <summary>The calls that fill the core before those that are timed, and those that are.</summary>
    const int Before = 8, Followed = 24;

    ulong Mean(Func<int, ulong> once) {
        Resolve();
        var each = new ulong[Core.Dispatch];
        Parallel.For(0, each.Length, slot => each[slot] = once(slot));
        return each.Contains(ulong.MaxValue) ? ulong.MaxValue : (ulong)(each.Aggregate(UInt128.Zero, (sum, x) => sum + x) / (uint)each.Length);
    }

    /// <summary>Returns the usual picoseconds from the first slot alone with every guess right, for a question that an edit waits for and that a tenth more or less does not change.</summary>
    public ulong About(string function) {
        Resolve();
        return Core.Picoseconds(Run(function, false, false, 0).At.Cycles);
    }

    /// <summary>As <see cref="About"/>, without the calls that a function on a cycle of calls makes of its cycle. <see langword="null"/> where it calls such a cycle, whose calls nobody knows.</summary>
    /// <param name="isUnknown">What <see cref="IsUnknown"/> says of this function alone.</param>
    public ulong? Own(string function, out bool isUnknown) {
        Resolve();
        unknown = false;
        var graph = GraphOf(Function(function).Offset);
        var took = Run(graph, new(new(Core, 0), null, false) { Cycle = graph.Function.Cycle.Number }, null).At.Cycles;
        isUnknown = unknown;
        return Core.Picoseconds(took) is not ulong.MaxValue and var time ? time : null;
    }

    /// <summary>The picoseconds of one run from <paramref name="slot"/> of the first dispatch group, or of the <see cref="Followed"/> calls of a chain (<see cref="Chained"/>).</summary>
    ulong Once(string function, bool longest, int slot, int? chained) {
        ulong Took(bool fooled, Flip? flipped, HashSet<int>? met) => chained is { } arguments ? Chain(function, arguments, fooled, slot, flipped, met) : Run(function, longest, fooled, slot, flipped, met: met).At.Cycles;
        // A way of the code costs what it takes with every guess right, and the core's share of what more it takes with every guess wrong.
        ulong Guessed(Flip? flipped, HashSet<int>? met) {
            var (right, wrong) = (Took(false, flipped, met), Took(true, flipped, null));
            return wrong <= right ? right : Pipeline.Saturated(right, (ulong)((UInt128)(wrong - right) * Wrong / 100));
        }
        if (longest) return Core.Picoseconds(Guessed(null, null));
        var shares = code.Standing.SelectMany(f => (f.Hints.Taken ?? []).Select(t => (At: f.Offset + t.At, t.Share))).ToDictionary(t => t.At, t => Math.Min(t.Share, 1 - t.Share));
        // Each jump with a share from cases or a play goes the usual way at first. Its other way adds what it costs, its own wrong guesses among it, as
        // often as it is taken, and so do the jumps that only the other way meets, as often as both are.
        double More(Flip? way, ulong took, HashSet<int> met, HashSet<int> before, double often) {
            var (more, all) = (0.0, before.Union(met).ToHashSet());
            // A jump is met as often as the way to it is taken: each other way before it that does not meet it takes its share away.
            var flipped = new List<(double Share, HashSet<int> Met)>();
            foreach (var at in met.Except(before).Order()) {
                var reached = flipped.Where(f => !f.Met.Contains(at)).Aggregate(1.0, (p, f) => p * (1 - f.Share));
                if (often * reached * shares[at] is var both && both < Least) continue;
                var (flip, further) = (new Flip(at, way), new HashSet<int>());
                var other = Guessed(flip, further);
                flipped.Add((shares[at], further));
                // What the other way saves counts as what it adds does: the estimate is the mean over the ways, and stays so when a share passes one half
                // and the ways change places.
                more += both * ((double)other - took) + More(flip, other, further, all, both);
            }
            return more;
        }
        var first = new HashSet<int>();
        var usual = Guessed(null, first);
        var extra = More(null, usual, first, [], 1);
        return Core.Picoseconds(extra >= 0 ? Pipeline.Saturated(usual, (ulong)Math.Round(extra)) : (ulong)Math.Max(0, Math.Round(usual + extra)));
    }
    /// <summary>The share of runs below which the less usual way of a jump is not walked.</summary>
    const double Least = 1.0 / 64;
    PlacedFunction Function(string name) => code.Function(name);

    Way Run(string function, bool longest, bool fooled, int slot, Flip? flipped = null, bool logs = false, HashSet<int>? met = null) =>
        Whole(Function(function).Offset, new(new(Core, slot) { Fooled = fooled }, null, longest, flipped, logs, met), null);

    /// <summary>The cycles of <see cref="Followed"/> calls, all of which go the same way, after the first <see cref="Before"/>.</summary>
    ulong Chain(string function, int arguments, bool fooled, int slot, Flip? flipped, HashSet<int>? met) {
        var way = Run(function, false, fooled, slot, flipped, met: met);
        var begun = 0UL;
        for (var k = 1; k < Before + Followed; k++) {
            if (k == Before) begun = way.At.Cycles;
            way.At.Follow(arguments);
            way = Whole(Function(function).Offset, way, null);
        }
        return way.At.Cycles == ulong.MaxValue ? ulong.MaxValue : way.At.Cycles - begun;
    }

    /// <summary>The cost of an import, resolved once by <see cref="Others"/>.</summary>
    Cost? Resolved(External e) => resolved.TryGetValue(e.Name, out var other) ? other : resolved.GetOrAdd(e.Name, _ => Others(e));

    /// <summary>Resolves every import that this code calls, and theirs, on this thread.</summary>
    void Resolve() {
        if (resolvedAll) {
            return;
        }
        resolvedAll = true;
        foreach (var e in code.Imports.Where(e => e.Convention == Convention.Puck)) {
            Resolved(e)?.Resolve();
        }
    }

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
        for (var slot = 0; slot < Core.Dispatch; slot++) {
            Sum(Run(function, false, false, slot, logs: true).Spent, null, (1 - Wrong / 100.0) / Core.Dispatch);
            Sum(Run(function, false, true, slot, logs: true).Spent, null, Wrong / 100.0 / Core.Dispatch);
        }
        return lines;
    }

    Graph GraphOf(int offset) {
        if (graphs.TryGetValue(offset, out var known)) return known;
        var f = code.Functions.First(f => f.Offset == offset);
        var steps = Instruction.All(code.Text, offset, offset + f.Size);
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
        return graphs.GetOrAdd(offset, new Graph(f, blocks, order, loops, [.. f.Hints.Guessed.Select(at => offset + at)], [.. f.Hints.Seldom.Select(at => offset + at)],
            (f.Hints.Taken ?? []).ToDictionary(t => offset + t.At, t => t.Share)));
    }

    /// <summary>Runs a function until it returns. On a cycle of calls, each function is walked once, and the dearest stands for every call that the limits of the cycle allow.</summary>
    /// <remarks>The calls that a walked function makes of its own cycle are among those, so they take no time of their own.</remarks>
    Way Whole(int offset, Way way, int? line) {
        var cycle = GraphOf(offset).Function.Cycle;
        if (cycle.Number == 0) return Run(GraphOf(offset), way, line);
        var (outer, before, spent) = (way.Cycle, way.At.Cycles, way.Spent);
        way = way with { Cycle = cycle.Number };
        var dearest = code.Functions.Where(f => f.Cycle.Number == cycle.Number).MaxBy(f => Run(GraphOf(f.Offset), way.Copy() with { Logs = false, Met = null }, line).At.Cycles)!;
        way = Run(GraphOf(dearest.Offset), way, line);
        var (took, more) = (way.At.Cycles - before, cycle.Calls - 1);
        // No count of elements says how often a recursion calls itself, so without a limit it has no time.
        way.At.Past = cycle.Calls >= Nobody || took != 0 && more > ulong.MaxValue / took ? ulong.MaxValue : Pipeline.Saturated(way.At.Past, more * took);
        return way with { Cycle = outer, Spent = way.Logs && more > 0 ? new(way.Spent, 0, 0, spent, more) : way.Spent };
    }

    Way Run(Graph g, Way way, int? line) {
        var left = new Dictionary<int, Way>();
        Walk(g, null, g.Function.Offset, way, left, line, [], true, out _);
        return left.GetValueOrDefault(Returned) ?? way;      // Fault-only functions never return.
    }

    /// <summary>
    /// Simulates one iteration or function, collecting exits in <paramref name="left"/>. Returns the merged path to the next iteration or null.
    /// Without <paramref name="exits"/>, a branch it cannot decide drops the way that leaves <paramref name="within"/>, uncopied, and
    /// <paramref name="dropped"/> says whether one did.
    /// </summary>
    Way? Walk(Graph g, Loop? within, int from, Way way, Dictionary<int, Way> left, int? line, List<Test> tests, bool exits, out bool dropped) {
        dropped = false;
        bool Leaves(int to) => within is not null && to != within.Head && (to == Returned || !within.Blocks.Contains(to));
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
            // The cases of a `workload` block say how often this jump is taken: the usual way is the more frequent one, and the other share is guessed wrong.
            // Each time the jump is met it is guessed wrong as often on either way: the estimate is the mean of the two (Once), so a wrong guess charged on
            // the usual way alone would count at the share of that way, and half of it at a share of one half, as on each turn of a bit loop.
            // A jump out of the loop being walked takes no share: the cases' count of its turns ends the loop (Turn), and a share that kept the walk in
            // it on every turn would leave nothing to go on after the last.
            if (goes is null && last.IsConditional && !here.Longest && !leaves && g.Taken.TryGetValue(last.At, out var share)) {
                var flipped = here.Flipped?.Has(last.At) == true;
                goes = share >= 0.5 != flipped;
                here.Met?.Add(last.At);
                here.At.Expect(Math.Min(share, 1 - share));
            }
            if (goes is null && last.IsConditional && !here.Longest && g.Seldom.Contains(block.Jumps) is var there && there != g.Seldom.Contains(block.Falls)) {
                goes = !there;
            }
            // Assume loop exits are predictable because only the last iteration changes direction.
            if (goes is null && last.IsConditional && g.Guessed.Contains(last.At) && (within is null || within.Blocks.Contains(block.Jumps) && within.Blocks.Contains(block.Falls))) {
                here.At.Guess();
            }
            var (jumps, falls) = (block.Jumps != Returned && goes != false, block.Falls != Returned && goes != true);
            if (jumps && falls && !exits && Leaves(block.Jumps) != Leaves(block.Falls)) {
                (jumps, falls, dropped) = (!Leaves(block.Jumps), !Leaves(block.Falls), true);
            }
            if (falls) {
                var on = jumps ? here.Copy() : here;
                if (last.IsConditional) on.At.Known.Learn(last.Opcode, false);
                Go(block.Falls, on);
            }
            if (jumps) {
                if (last.IsConditional) {
                    here.At.Known.Learn(last.Opcode, true);
                    here.At.Taken();
                }
                Go(block.Jumps, here);
            }
        }
        return back;
    }

    /// <summary>
    /// Walks a loop's iterations, dropping uncopied exits on iterations known not to be the last (<see cref="Rounds"/>). If such an iteration exits
    /// anyway, forgets calls estimated during the walk and re-walks from the loop entry keeping all exits.
    /// </summary>
    void Turn(Graph g, Loop loop, Way way, Dictionary<int, Way> left, int? line) {
        // Iteration counts only decrease, so a single-iteration loop has no earlier iterations.
        if (loop.Turns <= 1) {
            Rounds(g, loop, way, left, line, false);
            return;
        }
        var (begun, mark) = (way.At.Copy(), (journal ??= []).Count);
        keeping++;
        try {
            if (Rounds(g, loop, way, left, line, true)) {
                begun.Spend();
                return;
            }
            for (var k = journal.Count - 1; k >= mark; k--) {
                journal[k].Cost.known.TryRemove(journal[k].Key, out _);
            }
            journal.RemoveRange(mark, journal.Count - mark);
            // Every way of the first walk is spent, the one it began with among them: none is let go of again, and the one it began with
            // begins again as it was.
            left.Clear();
            Pipeline.Forget();
            way.At.Restore(begun);
            begun.Spend();
            Rounds(g, loop, way, left, line, false);
        } finally {
            if (--keeping == 0) {
                journal.Clear();
            }
        }
    }

    /// <summary>Refines the iteration limit using exit tests that dominate all latches. False if a turn that dropped a way out ended the loop.</summary>
    /// <remarks>Once iterations × loop size reaches 14 × <see cref="Watched"/> instructions or <see cref="Watched"/> iterations pass, extrapolate periods of 1–4 iterations.
    /// From there on, use groups of half as many if no period matches. Leave the last iteration to simulate.
    /// Turns that were counted are a mean: the whole ones are walked, and of what one more takes the share is added that the mean has beyond them.</remarks>
    bool Rounds(Graph g, Loop loop, Way way, Dictionary<int, Way> left, int? line, bool dropping) {
        // Record exits until 41 are kept, stopping once a repeating period has been extrapolated.
        double? counted = way.Longest || loop.Usual is not { } mean ? null : Math.Clamp(mean, 1, loop.Turns);
        var (ends, turns, names, data, passed) = (new List<(ulong Cycles, Spent? Spent)>((int)Math.Min(loop.Turns, 41)), counted is { } all ? (ulong)all : loop.Turns, new Dictionary<long, (long Cell, Past First)>(), false, false);
        var share = counted - turns ?? 0;
        // The ways out of the last whole turn and the way on, while the turn after it is walked, and what the last whole one began with.
        (Dictionary<int, Way> Left, Way On, Spent? Spent)? whole = null;
        for (ulong turn = 1; ; turn++) {
            // Only the final iteration's exits leave the loop; discard earlier exits.
            foreach (var w in left.Values) w.At.Spend();
            left.Clear();
            var (start, tests) = (way.At.Known.Copy(), new List<Test>());
            // An iteration before the last drops its exits; return false if it exits the loop anyway.
            var next = Walk(g, loop, loop.Head, way, left, line, tests, !(dropping && turn < turns), out var dropped);
            if (next is not { } back) {
                if (whole is null) return !dropped;
                // Every way of the turn after the whole ones leaves the loop.
                back = left.Values.MaxBy(w => w.At.Cycles) ?? whole.Value.On;
            }
            if (turn == 2) {
                var limit = Pipeline.Saturated(2, Solved(g, loop, tests, names, back.At.Known));
                if (limit <= turns) (turns, share) = (limit, 0);
                var ended = !tests.Any(t => !t.Faults && (Counts(t, names, back.At.Known) || Always(g, loop, [t.Block]) && Until(t, names, back.At.Known) != ulong.MaxValue));
                if (counted is not null) {
                    // Counted turns end the loop, and an exit that depends on data still pays a misprediction.
                    data = ended;
                } else if ((turns >= Nobody || turns > Many && loop.Turns == ushort.MaxValue) is var endless && (endless || turns > Many && tests.Any(t => !t.Faults && Counts(t, names, back.At.Known) && Until(t, names, back.At.Known, false) == ulong.MaxValue))) {
                    IsUnknown = unknown = true;
                    IsEndless |= endless;
                    turns = Elements ?? turns;
                } else if (!way.Longest && ended) {
                    // Data-dependent exit: charge one misprediction and clamp to the supplied typical iteration count.
                    (IsTurned, data) = (true, true);
                    if (Turns is { } usual) turns = Math.Clamp((ulong)Math.Round(usual), 2, turns);
                }
            }
            if (whole is { } last) {
                // A run leaves by the ways of the nearer count, and takes the mean of leaving after the whole turns and after one more.
                var later = new Dictionary<int, Way>(left);
                left.Clear();
                foreach (var to in (share < 0.5 && last.Left.Count > 0 || later.Count == 0 ? last.Left : later).Keys) {
                    var (w, then) = (last.Left.GetValueOrDefault(to) ?? last.On.Copy(), later.GetValueOrDefault(to) ?? back);
                    w.At.Past = Pipeline.Saturated(w.At.Past, (ulong)Math.Round(share * (Math.Max(then.At.Cycles, w.At.Cycles) - w.At.Cycles)));
                    // Behind the loop only that is known which holds for both.
                    w.At.Known.Meet(then.At.Known);
                    left[to] = w.Logs ? w with { Spent = new(w.Spent, 0, 0, last.Spent, share) } : w;
                }
            } else if (turn >= turns && share > 0) {
                whole = (new(left), back.Copy(), way.Spent);
                left.Clear();
            }
            if (whole is null ? turn >= turns : turn > turns) {
                // Each turn that goes on where most leave, or the one that leaves where most go on, is guessed wrong.
                if (data) foreach (var w in left.Values) if (counted is < 2 and var few) w.At.Expect(few - 1); else w.At.Missed();
                return !dropped;
            }
            way = back;
            if (turn == 1) {
                names = way.At.Known.Loosen(start);
            }
            if (whole is not null) {
                continue;
            }
            if (passed || ends.Count > 40) {
                continue;
            }
            ends.Add((way.At.Cycles, way.Spent));
            var n = ends.Count;
            if (n * loop.Steps < 14 * Watched && n < Watched) {
                continue;
            }
            bool Alike(int p) => n > 3 * p && ends[^1].Cycles - ends[^(1 + p)].Cycles is var took && ends[^(1 + p)].Cycles - ends[^(1 + 2 * p)].Cycles == took && ends[^(1 + 2 * p)].Cycles - ends[^(1 + 3 * p)].Cycles == took;
            var period = Enumerable.Range(1, 4).FirstOrDefault(Alike, n >= Watched ? Watched / 2 : 0);
            if (period > 0 && turns > turn + 1 && (turns - turn - 1) / (ulong)period is > 0 and var more) {
                var took = ends[^1].Cycles - ends[^(1 + period)].Cycles;
                way.At.Past = took != 0 && more > ulong.MaxValue / took ? ulong.MaxValue : Pipeline.Saturated(way.At.Past, more * took);
                if (way.Logs) {
                    way = way with { Spent = new(way.Spent, 0, 0, ends[^(1 + period)].Spent, more) };
                }
                turn += more * (ulong)period;
                passed = true;
            }
        }
    }

    /// <summary>Iterations after the second until the exit tests end the loop, or <c>ulong.MaxValue</c> if they need not.</summary>
    /// <remarks>A loop may carry its test once for each way around, so that no copy lies on every way: the soonest ending tests that every way meets one of end it
    /// together, by the last of them.</remarks>
    static ulong Solved(Graph g, Loop loop, List<Test> tests, Dictionary<long, (long Cell, Past First)> names, Known after) {
        var met = new HashSet<int>();
        foreach (var (block, until) in tests.Select(t => (t.Block, Until: Until(t, names, after))).Where(t => t.Until != ulong.MaxValue).OrderBy(t => t.Until)) {
            if (met.Add(block) && Always(g, loop, met)) return until;
        }
        return ulong.MaxValue;
    }

    /// <summary>True if every way around <paramref name="loop"/> passes one of <paramref name="blocks"/>.</summary>
    static bool Always(Graph g, Loop loop, HashSet<int> blocks) {
        var (seen, waiting) = (new HashSet<int>(blocks), new Stack<int>([loop.Head]));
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

    /// <summary>Estimates iterations to exit from iteration two (0 for exit now, <c>ulong.MaxValue</c> if unknown), an unknown side at its limit where
    /// <paramref name="limits"/> says so.</summary>
    static ulong Until(Test test, Dictionary<long, (long Cell, Past First)> names, Known after, bool limits = true) {
        // Map each operand to (value at iteration 2, step per iteration; 0 if invariant).
        (Past First, long Step)? Side(Past p) => !names.TryGetValue(p.Of, out var n) ? (p, 0)
            : after.Cell(n.Cell) is { } next && next.Of == p.Of ? (n.First with { By = n.First.By + p.By }, next.By) : null;
        if (Side(test.Compared.Left) is not var (left, up) || Side(test.Compared.Right) is not var (right, down)) {
            return ulong.MaxValue;
        }
        var step = up - down;
        // A side known only by its limit is as far from the other as it can be: at the limit if the sides close in on each other from there, else at zero.
        if (left.Of != right.Of) {
            if (!limits) return ulong.MaxValue;
            if (right.IsNumber && after.Limit(left.Of) is { } most) left = left.By + (step < 0 ? most : 0);
            else if (left.IsNumber && after.Limit(right.Of) is { } other) right = right.By + (step > 0 ? other : 0);
            else return ulong.MaxValue;
        }
        var apart = left.By - right.By;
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
            var place = way.Logs ? line ?? LineOf(g, step.At) : 0;
            if (step.IsCall) {
                way = Call(step, way, place);
            }
            if (way.Logs && way.At.Cycles != before) {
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
        var known = slots.TryGetValue(step.Next, out var slot);
        // One core runs all steps, as it may have to. They are where the function of a range takes its own.
        if (known && Selector.SplitBody(slot!.Target) is { } steps) {
            if (Cores == 1) return Into(Function(steps).Offset, way, line);
            // The caller begins at once and the others when they are awake, and all end together.
            var alone = Into(Function(steps).Offset, way.Copy(), line).At.Cycles - way.At.Cycles;
            var waking = (ulong)(Waking * Core.Gigahertz / 1000);
            way.At.Wait(Math.Min(alone, (ulong)(((UInt128)alone + waking * (ulong)(Cores - 1)) / (ulong)Cores)));
            return way;
        }
        var import = known ? code.Imports.FirstOrDefault(e => e.Name == slot.Target.Name) : null;
        if (import is { Convention: Convention.Puck } && Resolved(import) is { } other) {
            if (other.Core != Core) {
                throw new InvalidOperationException($"`{import.Name}` is estimated on {other.Core.Name}, but its caller is estimated on {Core.Name}");
            }
            // The jump a run flips is one of this code's, not the import's.
            way = other.Into(other.Function(import.Symbol).Offset, way with { Flipped = null, Met = null, Cycle = 0 }, line) with { Flipped = way.Flipped, Met = way.Met, Cycle = way.Cycle };
            if (other.IsUnknown) IsUnknown = true;
            if (other.IsEndless) IsEndless = true;
            if (other.IsTurned) IsTurned = true;
            return way;
        }
        way.At.Wait(0);
        return way;
    }

    Way Into(int offset, Way way, int line) {
        if (way.Cycle != 0 && GraphOf(offset).Function.Cycle.Number == way.Cycle) {
            way.At.Wait(0);
            return way;
        }
        if (Shares) {
            var arguments = way.At.Known.Arguments;
            var alone = shared.GetOrAdd((offset, arguments), _ => new(() => Alone(offset, arguments))).Value;
            unknown |= alone.IsUnknown;
            if (alone.Time > Long) {
                way.At.Wait(alone.Time);
                return way;
            }
            way = Whole(offset, way, line);
            way.At.Known.Forget();
            return way;
        }
        var key = (offset, way.At.Slot, way.Longest, way.At.Fooled, way.Flipped, way.At.Known.Arguments);
        if (known.TryGetValue(key, out var one) && (way.Met is null || one.Met is not null)) {
            way.At.Wait(one.Time);
            way.Met?.UnionWith(one.Met!);
            return way;
        }
        var (before, met) = (way.At.Cycles, way.Met);
        if (met is not null) way = way with { Met = [] };
        way = way.Logs ? Whole(offset, way with { Spent = null }, line) with { Spent = way.Spent } : Whole(offset, way, line);
        way.At.Known.Forget();
        if (way.At.Cycles - before > Long) {
            known[key] = (way.At.Cycles - before, way.Met);
            if (keeping > 0) {
                journal!.Add((this, key));
            }
        }
        if (met is not null) {
            met.UnionWith(way.Met!);
            way = way with { Met = met };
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
