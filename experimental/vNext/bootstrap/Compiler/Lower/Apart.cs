using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Whether the steps of a loop are free of each other: no step touches memory that another one writes, and what goes from step to step only counts,
/// gathers, or belongs to the last step. Free steps may run in any order, several at once, and leave the same bits.
/// </summary>
/// <remarks>
/// The answer trusts what the front end proved: a sum that is <see cref="Mode.Proved"/> does not overflow, a <c>prove</c> holds, and an access lies in the buffer
/// that its address starts from. It holds before and after inlining: a call counts as the bytes that the called function reads and writes through each pointer it gets.
/// </remarks>
public abstract record Apart {
    /// <summary>The steps are free of each other, once the pairs in <paramref name="Unless"/> are found not to overlap.</summary>
    /// <param name="Counts">
    /// The carried values that each step finds without the steps before it. Where a step can leave, what is proved of them holds only for the steps that are reached: one that is run
    /// ahead would count on past the end.
    /// </param>
    /// <param name="Sums">The carried values that gather over the steps. One that is in neither list is read by no step after: it is what the last step says.</param>
    /// <param name="Unless">Bytes of two buffers of which it is only known when the loop runs whether they overlap.</param>
    /// <param name="Writes">The buffers that the steps write and that outlive a step: a parameter, a <c>stack</c>, a loaded pointer.</param>
    /// <param name="Leaves">Whether a step may end the loop for another reason than the count of steps, so that those after it must not have run.</param>
    public sealed record Free(IReadOnlyList<Counted> Counts, IReadOnlyList<Gathered> Sums, IReadOnlyList<Meeting> Unless, IReadOnlyList<Value> Writes, bool Leaves) : Apart;
    /// <summary>The steps are not free, or not provably so. The mark of <paramref name="Because"/> is the place in the source.</summary>
    public sealed record Not(Instr Because, string Why) : Apart;

    /// <summary>A carried value that step <c>k</c> finds at its start plus <c>k * Step</c>. With a step of zero it stays as it was. After the last step it may have wrapped.</summary>
    /// <param name="Carry">Its place among the carried values.</param>
    public sealed record Counted(int Carry, long Step);
    /// <summary>
    /// A carried value that only gathers: <paramref name="Op"/> is <c>add</c>, <c>min</c>, <c>max</c>, <c>and</c>, <c>or</c> or <c>xor</c> of whole numbers, and a subtraction counts as <c>add</c>.
    /// </summary>
    /// <param name="Carry">Its place among the carried values.</param>
    /// <param name="Through">The operations and <c>prove</c>s that the sum runs through. What they claim holds for the steps in order; a sum of a part of the steps has to wrap.</param>
    public sealed record Gathered(int Carry, Arith Op, IReadOnlyList<Instr> Through);
    /// <summary>Bytes that the steps touch: step <c>k</c> stays within <c>Base + Step * k + From</c> up to and without <c>Base + Step * k + Past</c>. The base is known before the loop.</summary>
    public sealed record Span(Value Base, long Step, long From, long Past);
    /// <summary>Two spans, at least one of them written, that must not overlap over all steps of the loop.</summary>
    public sealed record Meeting(Span A, Span B);

    /// <summary>Asks about <paramref name="l"/>, which stands in the body of <paramref name="f"/>. Functions that it calls are read from <paramref name="m"/>.</summary>
    /// <param name="faults">Whether whoever runs the steps lets the fault of the earliest one stand, and drops it if a step before that one left the loop. Without that, a step that may fault is not free.</param>
    public static Apart Of(Module m, Function f, Loop l, bool faults = false) => Asked(m, faults)(f, l);

    /// <summary>Asks about many loops of one module, as <see cref="Of"/> does about one, and reads each function that they call once.</summary>
    public static Func<Function, Loop, Apart> Asked(Module m, bool faults = false) {
        var summaries = new Dictionary<string, Steps.Summary?>(StringComparer.Ordinal);
        return (f, l) => new Steps(m, f, l, faults, summaries).Answer();
    }
}

/// <summary>Reads one function for <see cref="Apart"/>: where its addresses lie, what its values can be, and what a loop carries.</summary>
sealed class Steps {
    /// <summary>A whole range of values, both ends included.</summary>
    internal readonly record struct Ends(BigInteger Low, BigInteger High) {
        public static Ends operator +(Ends a, Ends b) => new(a.Low + b.Low, a.High + b.High);
        public static Ends operator *(Ends a, BigInteger by) => by.Sign < 0 ? new(a.High * by, a.Low * by) : new(a.Low * by, a.High * by);
        public Ends Both(Ends b) => new(BigInteger.Min(Low, b.Low), BigInteger.Max(High, b.High));
        public bool Within(Ends b) => Low >= b.Low && High <= b.High;
    }

    /// <summary><c>Base + Σ factor · term + Plus</c>. A term is a value that is read as it is, or the number of the step of a loop.</summary>
    sealed record Line(Value? Base, IReadOnlyDictionary<string, (BigInteger By, Ends Ends, bool Outside)> Terms, BigInteger Plus) {
        public static readonly IReadOnlyDictionary<string, (BigInteger, Ends, bool)> None = new Dictionary<string, (BigInteger, Ends, bool)>();
        public Line Add(Line b, BigInteger by) {
            var terms = new Dictionary<string, (BigInteger By, Ends Ends, bool Outside)>(Terms, StringComparer.Ordinal);
            foreach (var (name, t) in b.Terms) {
                var sum = terms.GetValueOrDefault(name).By + t.By * by;
                if (sum.IsZero) terms.Remove(name);
                else terms[name] = t with { By = sum };
            }
            return new(Base ?? b.Base, terms, Plus + b.Plus * by);
        }
    }

    /// <summary>An access of a step, or what a call may touch: the bytes from <c>At</c> on, <c>Bytes.Low</c> up to and with <c>Bytes.High</c>.</summary>
    sealed record Access(Instr By, bool Writes, Line? At, Line? Near, Ends Bytes) {
        /// <summary>
        /// All that the access may touch when lanes run the steps: a step that does not get there writes back what stands there (<see cref="Abreast"/>). What is proved of an
        /// address holds only where a step gets there, so it counts for nothing here. This matters where two steps write.
        /// </summary>
        public Access Whole { get => field ?? this; init; }
    }

    /// <summary>What a function reads and writes through each of its parameters, in bytes from the pointer, and what else it does.</summary>
    /// <param name="Gives">The parameter whose buffer a pointer among the results lies in, by the place of the result.</param>
    internal sealed record Summary(Dictionary<int, Ends> Reads, Dictionary<int, Ends> Writes, bool Elsewhere, bool Keeps, string? Stops, Dictionary<int, int> Gives);

    /// <summary>What a value is on one way through a body: <c>Of + Plus</c>, or a constant when <c>Of</c> is empty. If it <c>Wraps</c>, the sum holds in the low bits only, and says nothing of an order or an address.</summary>
    readonly record struct Known(string Of, BigInteger Plus, bool Wraps = false);

    /// <summary>More ways than this through a body, or more states of an inner loop, and what a loop carries counts as unknown.</summary>
    const int Ways = 512;
    /// <summary>The number of the step of the loop that is asked about.</summary>
    const string Turn = "#";
    /// <summary>Farther than any buffer reaches: the bytes of a call whose extent is not known.</summary>
    static readonly BigInteger Far = BigInteger.One << 64;

    readonly Module module;
    readonly Function function;
    readonly Loop? loop;
    /// <summary>Whether a step may stop with a fault.</summary>
    readonly bool faults;
    readonly Dictionary<string, Summary?> summaries;
    /// <summary>Whether an address is followed without what is proved of it (<see cref="Access.Whole"/>).</summary>
    bool unproved;
    readonly Dictionary<string, Instr> made = new(StringComparer.Ordinal);
    /// <summary>The loop and the place among its parameters of each value that a loop hands to its body.</summary>
    readonly Dictionary<string, (Loop Of, int At)> handed = new(StringComparer.Ordinal);
    readonly HashSet<string> inside = new(StringComparer.Ordinal);
    readonly Dictionary<string, (Value From, BigInteger Step, Loop Of)?> counts = new(StringComparer.Ordinal);
    readonly Dictionary<string, Ends> ranges = new(StringComparer.Ordinal);
    /// <summary>The bases whose address goes into memory anywhere in the function: a pointer read from memory may be one of them. Null stands for one that nothing names.</summary>
    HashSet<string?>? kept;

    public Steps(Module module, Function function, Loop? loop, bool faults = false, Dictionary<string, Summary?>? summaries = null) {
        (this.module, this.function, this.loop, this.faults, this.summaries) = (module, function, loop, faults, summaries ?? new(StringComparer.Ordinal));
        foreach (var i in Rewrite.All(function.Body)) {
            foreach (var d in i.Defines) made[d.Name] = i;
            if (i is Loop l) {
                for (var k = 0; k < l.Body.Params.Count; k++) handed[l.Body.Params[k].Name] = (l, k);
            }
        }
        if (loop is null) return;
        foreach (var p in loop.Body.Params) inside.Add(p.Name);
        foreach (var i in Rewrite.All(loop.Body)) {
            foreach (var d in i.Defines) inside.Add(d.Name);
            foreach (var p in i.Regions.SelectMany(r => r.Params)) inside.Add(p.Name);
        }
    }

    // ---- what a loop carries

    static IReadOnlyList<Value> Carried(Loop l) => [.. l.Body.Params.Skip(l.Index ? 1 : 0)];
    static Next Last(Loop l) => (Next)l.Body.Body[^1];

    public Apart Answer() {
        var l = loop!;
        var carried = Carried(l);
        var sums = new List<Apart.Gathered>();
        for (var k = 0; k < carried.Count; k++) {
            // A count is known at every step, so no partial sums need to meet. One that takes the same constant at each step is a count that may wrap.
            if (CountOf(carried[k].Name) is null && Gathers(l, k) is { } sum && !(sum is { Op: Arith.Add, Through: [Binary x] } && (One(x.A) ?? One(x.B)) is not null)) sums.Add(sum);
        }
        var plain = Enumerable.Range(0, carried.Count).Where(k => !sums.Exists(s => s.Carry == k)).ToList();
        var leaves = false;
        if (WaysOf(l, plain) is not { } ways) return new Apart.Not(l, "its body has too many branches to follow what goes from step to step");
        foreach (var way in ways) {
            // A way that goes on either way at the last step ends the loop by its count only if the count is what is asked there.
            leaves |= way.While is { Of: "" } w ? w.Plus.IsZero : way.While is not null && !IsCount(l, way.While.Value.Of);
        }
        var counted = new List<Apart.Counted>();
        var staying = ways.Where(w => w.While is not { Of: "" } x || !x.Plus.IsZero).ToList();
        foreach (var (k, at) in plain.Select((k, at) => (k, at))) {
            var p = carried[k];
            var next = staying.Select(w => w.Next[at]).Distinct().ToList();
            if (next.Count <= 1 && next.All(n => n.Of == p.Name && BigInteger.Abs(n.Plus) < int.MaxValue)) {
                counted.Add(new(k, next.Count == 0 ? 0 : (long)next[0].Plus));
                continue;
            }
            if (ways.All(w => w.Next[at].Of != p.Name) && Reader(l, p) is null) continue;    // the last step's own
            var reads = Reader(l, p);
            return new Apart.Not(reads ?? Defining(Last(l).Values[k], l), "a step reads what the step before it left");
        }

        var accesses = new List<Access>();
        foreach (var i in Rewrite.All(l.Body)) {
            if (Touched(i, accesses) is { } why) return new Apart.Not(i, why);
        }
        var meetings = new List<(Apart.Span A, Apart.Span B)>();
        foreach (var w in accesses.Where(a => a.Writes)) {
            foreach (var a in accesses) {
                if (a.Writes && accesses.IndexOf(a) < accesses.IndexOf(w)) continue;
                var (one, other) = a.Writes ? (w.Whole, a.Whole) : (w, a);
                switch (Meet(one, other)) {
                    case Relation.Apart: break;
                    case Relation.Asked when Spanned(one) is { } x && Spanned(other) is { } y: meetings.Add((x, y)); break;
                    case var r: return Because(w, a, r);
                }
            }
        }
        var writes = accesses.Where(a => a.Writes && a.At?.Base is not null).Select(a => a.At!.Base!).DistinctBy(v => v.Name).ToList();
        return new Apart.Free(counted, sums, Merged(meetings), writes, leaves);
    }

    Apart.Not Because(Access w, Access a, Relation r) {
        if (w.At?.Base is { } b && made.GetValueOrDefault(b.Name) is Stack s && !w.At.Terms.ContainsKey(Turn) && w.At.Base == a.At?.Base) {
            return new(s, "every step writes this buffer, and it outlives the step. Declare it inside the loop");
        }
        return r == Relation.Asked || w.At is null || a.At is null ? new(w.At is null || a.At is not null && Spanned(w) is null ? w.By : a.By, "nothing says which bytes this reaches")
            : new(w.By, ReferenceEquals(w, a) ? "two steps may write the same place" : a.Writes ? "a step may write what another one writes" : "a step may write what another one reads");
    }

    /// <summary>Pairs of the same two bases at the same steps become one, over all that they touch.</summary>
    static List<Apart.Meeting> Merged(List<(Apart.Span A, Apart.Span B)> pairs) => [.. pairs
        .Select(p => string.CompareOrdinal(p.A.Base.Name, p.B.Base.Name) <= 0 ? p : (A: p.B, B: p.A))
        .GroupBy(p => (p.A.Base.Name, p.A.Step, p.B.Base.Name, p.B.Step))
        .Select(g => new Apart.Meeting(One(g.Select(p => p.A)), One(g.Select(p => p.B))))];

    static Apart.Span One(IEnumerable<Apart.Span> all) => all.Aggregate((a, b) => a with { From = Math.Min(a.From, b.From), Past = Math.Max(a.Past, b.Past) });

    Instr Defining(Value v, Loop l) => made.GetValueOrDefault(v.Name) ?? l;

    /// <summary>Whether the condition compares a count of the steps with something that no step changes.</summary>
    bool IsCount(Loop l, string condition) => made.GetValueOrDefault(condition) is Compare { Op: not Cmp.Eq } c && c.A.Type is { IsInt: true, Lanes: 1 }
        && Whole(c.A) is var a && Whole(c.B) is var b && a.Terms.Keys.Concat(b.Terms.Keys).Contains(Turn)
        && a.Terms.Concat(b.Terms).All(t => t.Key == Turn || t.Value.Outside);

    /// <summary>
    /// The instruction that reads the value which <paramref name="p"/> hands to a step, or null if a step only passes it on. The names it is passed on under,
    /// through branches and inner loops, count as it.
    /// </summary>
    static Instr? Reader(Loop l, Value p) {
        var names = new HashSet<string>(StringComparer.Ordinal) { p.Name };
        Instr? found = null;
        void Pass(IReadOnlyList<Value> from, IReadOnlyList<Value> to) {
            for (var k = 0; k < from.Count; k++) {
                if (names.Contains(from[k].Name)) names.Add(to[k].Name);
            }
        }
        void Of(Region r) {
            foreach (var i in r.Body) {
                switch (i) {
                    case Loop x:
                        Pass([.. x.Inits], Carried(x));
                        // What an inner loop hands on can come back to its own start, in another place each time.
                        for (var had = -1; had != names.Count;) {
                            had = names.Count;
                            Of(x.Body);
                            Pass([.. Last(x).Values], Carried(x));
                        }
                        Pass([.. Last(x).Values], [.. x.Results]);
                        break;
                    case If x:
                        if (names.Contains(x.Cond.Name)) found ??= x;
                        foreach (var arm in x.Regions) {
                            Of(arm);
                            Pass([.. ((Yield)arm.Body[^1]).Values], [.. x.Results]);
                        }
                        break;
                    case Prove x when names.Contains(x.A.Name): names.Add(x.Result.Name); break;
                    case Next x:
                        if (x.While is { } w && names.Contains(w.Name)) found ??= x;
                        break;
                    case Yield: break;
                    case Select x when !names.Contains(x.Cond.Name) && x.Uses.Any(u => names.Contains(u.Name)): names.Add(x.Result.Name); break;
                    default:
                        if (i.Uses.Any(u => names.Contains(u.Name))) found ??= i;
                        break;
                }
            }
        }
        Of(l.Body);
        // Passed on to another place of the loop, it is read there by the step after.
        var next = Last(l).Values.ToList();
        var carried = Carried(l);
        for (var k = 0; k < next.Count; k++) {
            if (names.Contains(next[k].Name) && carried[k] != p) found ??= Last(l);
        }
        return found;
    }

    Apart.Gathered? Gathers(Loop l, int carry) {
        var p = Carried(l)[carry];
        if (p.Type is not ({ IsInt: true } or { Kind: Kind.Bool }) || Last(l).Values[carry] == p) return null;
        Arith? op = null;
        var through = new HashSet<Instr>(ReferenceEqualityComparer.Instance);
        // The names of the sum on its way, and those that a name is tried under now.
        var names = new HashSet<string>(StringComparer.Ordinal) { p.Name };
        bool Same(Arith o) => (op ??= o) == o;
        bool Sum(Value v) {
            if (names.Contains(v.Name)) return true;
            var ok = made.GetValueOrDefault(v.Name) switch {
                Binary { Op: Arith.Add or Arith.Sub, Mode: not Mode.Sat, Result.Type.IsInt: true } b when inside.Contains(v.Name) || loop != l =>
                    (Sum(b.A) || Sum(b.B)) && Same(Arith.Add) && through.Add(b),
                Binary { Op: Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor } b => (Sum(b.A) || Sum(b.B)) && Same(b.Op) && through.Add(b),
                Prove x => Sum(x.A) && through.Add(x),
                Select s => Sum(s.A) && Sum(s.B) && through.Add(s),
                If x when Place(x.Results, v) is var k && x.Else is { } other => Sum(((Yield)x.Then.Body[^1]).Values[k]) && Sum(((Yield)other.Body[^1]).Values[k]) && through.Add(x),
                Loop x when x != l && Place(x.Results, v) is var k && Sum(x.Inits[k]) && names.Add(Carried(x)[k].Name) => Sum(Last(x).Values[k]) && through.Add(x),
                _ => false,
            };
            if (ok) names.Add(v.Name);
            return ok;
        }
        if (!Sum(Last(l).Values[carry]) || op is null) return null;
        // Nothing else may read the sum on its way, and no operation may take it twice.
        foreach (var i in Rewrite.All(l.Body)) {
            var uses = i.Uses.Where(u => names.Contains(u.Name)).ToList();
            if (uses.Count == 0) continue;
            var held = i switch {
                Binary b => through.Contains(b) && uses.Count == 1 && (b.Op != Arith.Sub || names.Contains(b.A.Name)),
                Prove or Select => through.Contains(i) && (i is not Select s || !names.Contains(s.Cond.Name)),
                Loop x => through.Contains(x) && x.Inits.Select((v, k) => !names.Contains(v.Name) || names.Contains(x.Results[k].Name)).All(ok => ok),
                Yield => true,                                                       // held below, with the branch it ends
                Next n => (n.While is null || !names.Contains(n.While.Name)),
                _ => false,
            };
            if (!held) return null;
        }
        foreach (var x in Rewrite.All(l.Body)) {
            var (results, ends) = x switch {
                If b => (b.Results.ToList(), b.Regions.Select(e => ((Yield)e.Body[^1]).Values.ToList()).ToList()),
                Loop b => (Carried(b).ToList(), new List<List<Value>> { Last(b).Values.ToList() }),
                _ => (new List<Value>(), new List<List<Value>>()),
            };
            if (ends.Any(e => e.Where((v, k) => names.Contains(v.Name) != names.Contains(results[k].Name)).Any())) return null;
        }
        return Last(l).Values.Where((v, k) => k != carry && names.Contains(v.Name)).Any() ? null : new(carry, op.Value, [.. Rewrite.All(l.Body).Where(through.Contains)]);
    }

    static int Place(Seq<Value> among, Value v) => among.ToList().FindIndex(x => x.Name == v.Name);

    // ---- the ways through a body

    /// <summary>
    /// What the carried values at <paramref name="places"/> and the condition are after a step, on each way through the body of <paramref name="l"/>. Null if there are too many ways.
    /// </summary>
    List<(Known[] Next, Known? While)>? WaysOf(Loop l, IReadOnlyList<int> places) {
        var next = Last(l);
        var values = next.Values.ToList();
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        Want([.. places.Select(k => values[k]), .. next.While is { } w ? new[] { w } : []]);
        var ways = new List<(Known[], Known?)>();
        var left = Ways;
        if (!Go(l.Body, 0, System.Collections.Immutable.ImmutableDictionary<string, Known>.Empty, now => ways.Add(([.. places.Select(k => Read(values[k], now))], next.While is { } x ? Read(x, now) : null)))) return null;
        return [.. ways.DistinctBy(x => (string.Join("|", x.Item1), x.Item2))];

        // Which values decide the asked ones. A branch that yields none of them is one way.
        void Want(IEnumerable<Value> from) {
            var work = new Stack<Value>(from);
            while (work.TryPop(out var v)) {
                if (!wanted.Add(v.Name)) continue;
                switch (made.GetValueOrDefault(v.Name)) {
                    case If x when Place(x.Results, v) is var k:
                        work.Push(x.Cond);
                        foreach (var r in x.Regions) work.Push(((Yield)r.Body[^1]).Values[k]);
                        break;
                    case Loop x when Place(x.Results, v) is var k:
                        for (var n = 0; n < x.Inits.Count; n++) {
                            work.Push(x.Inits[n]);
                            work.Push(Last(x).Values[n]);
                            wanted.Add(x.Results[n].Name);
                        }
                        if (Last(x).While is { } y) work.Push(y);
                        break;
                    case Select or Compare or Binary or Prove or Unary:
                        foreach (var u in made[v.Name].Uses) work.Push(u);
                        break;
                }
            }
        }

        Known Read(Value v, System.Collections.Immutable.ImmutableDictionary<string, Known> now) =>
            now.TryGetValue(v.Name, out var k) ? k : made.GetValueOrDefault(v.Name) is Const { Result.Type.Lanes: 1 } c ? new("", Literals.Value(c.Result.Type, c.Lanes[0])) : new(v.Name, 0);

        // Follows the body from `at`, and calls `end` once for each different way that comes out of it. False when there are too many.
        bool Go(Region r, int at, System.Collections.Immutable.ImmutableDictionary<string, Known> now, Action<System.Collections.Immutable.ImmutableDictionary<string, Known>> end) {
            for (; at < r.Body.Count; at++) {
                switch (r.Body[at]) {
                    case If x when x.Results.Any(v => wanted.Contains(v.Name)): {
                        var outs = new Dictionary<string, Known[]>(StringComparer.Ordinal);
                        foreach (var holds in new[] { true, false }) {
                            if (Read(x.Cond, now) is { Of: "" } c && c.Plus.IsZero == holds) continue;
                            var arm = holds ? x.Then : x.Else!;
                            var yields = ((Yield)arm.Body[^1]).Values;
                            if (!Go(arm, 0, Learn(now, x.Cond, holds), done => {
                                var made = yields.Select((v, k) => wanted.Contains(x.Results[k].Name) ? Read(v, done) : new Known(x.Results[k].Name, 0)).ToArray();
                                outs.TryAdd(string.Join("|", made), made);
                            })) return false;
                        }
                        return Each(outs.Values, x.Results);
                    }
                    case Select x when wanted.Contains(x.Result.Name): {
                        var outs = new List<Known[]>();
                        var (a, b) = (Read(x.A, now), Read(x.B, now));
                        if (Read(x.Cond, now) is { Of: "" } c) outs.Add([c.Plus.IsZero ? b : a]);
                        else outs.AddRange(a == b ? [[a]] : [[a], [b]]);
                        return Each(outs, new[] { x.Result });
                    }
                    case Loop x when x.Results.Any(v => wanted.Contains(v.Name)): {
                        if (Through(x, x.Inits.Select(v => Read(v, now)).ToArray()) is not { } outs) return false;
                        return Each(outs, x.Results);
                    }
                    case var i when i.Defines.Any(d => wanted.Contains(d.Name)) && Worked(i, now) is { } known:
                        now = now.SetItem(i.Defines.First().Name, known);
                        break;
                }
            }
            if (--left < 0) return false;
            end(now);
            return true;

            bool Each(IEnumerable<Known[]> outs, Seq<Value> results) {
                foreach (var one in outs) {
                    if (!Go(r, at + 1, now.SetItems(results.Select((v, k) => KeyValuePair.Create(v.Name, one[k]))), end)) return false;
                }
                return true;
            }
        }

        // What an inner loop can come out with: its ways, from what it starts with, until nothing new comes.
        IReadOnlyList<Known[]>? Through(Loop x, Known[] start) {
            if (WaysOf(x, [.. Enumerable.Range(0, x.Inits.Count)]) is not { } ways) return null;
            var names = Carried(x).Select(v => v.Name).ToList();
            var (outs, states, work) = (new Dictionary<string, Known[]>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) { string.Join("|", start) }, new Queue<Known[]>([start]));
            while (work.TryDequeue(out var state)) {
                foreach (var way in ways) {
                    // A name of the inner body says nothing outside it, and a count that goes on is no longer known.
                    var made = way.Next.Select((n, k) => n.Of == "" ? n : names.IndexOf(n.Of) is >= 0 and var from && n.Plus.IsZero ? state[from] : new Known(x.Results[k].Name, 0)).ToArray();
                    var key = string.Join("|", made);
                    outs.TryAdd(key, made);
                    if (way.While is { Of: "" } w && w.Plus.IsZero) continue;
                    if (states.Add(key)) work.Enqueue(made);
                    if (states.Count > Ways) return null;
                }
            }
            return [.. outs.Values];
        }

        // A count that wraps does so after the last step at the earliest: every number that a step finds fits.
        bool Stays(Binary x) => handed.TryGetValue(x.A.Name, out var at) && at.Of == l && at.At >= (l.Index ? 1 : 0) && One(x.B) is { } by
            && (RangeOf(l.Inits[at.At - (l.Index ? 1 : 0)]) + new Ends(0, Turns(l) - 1) * (x.Op == Arith.Add ? by : -by)).Within(Fits(x.Result.Type));

        Known? Worked(Instr i, System.Collections.Immutable.ImmutableDictionary<string, Known> now) {
            switch (i) {
                case Prove x: return Read(x.A, now);
                case Offset x: return Read(x.Address, now) is var p ? p with { Plus = p.Plus + x.Bytes } : null;
                case Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Proved or Mode.Wrap, Result.Type: { IsInt: true, Lanes: 1 } } x when x.Mode == Mode.Proved || Stays(x): {
                    var (a, b) = (Read(x.A, now), Read(x.B, now));
                    return b.Of == "" ? a with { Plus = x.Op == Arith.Add ? a.Plus + b.Plus : a.Plus - b.Plus } : a.Of == "" && x.Op == Arith.Add ? b with { Plus = a.Plus + b.Plus } : null;
                }
                // The number of a draw counts so.
                case Binary { Op: Arith.Add or Arith.Sub, Mode: Mode.Wrap, Result.Type: { IsInt: true, Lanes: 1 } } x: {
                    var (a, b) = (Read(x.A, now), Read(x.B, now));
                    return a.Of != "" && b.Of == "" && !b.Wraps ? new(a.Of, x.Op == Arith.Add ? a.Plus + b.Plus : a.Plus - b.Plus, true)
                        : a.Of == "" && b.Of != "" && !a.Wraps && x.Op == Arith.Add ? new(b.Of, a.Plus + b.Plus, true) : null;
                }
                case Binary { Op: Arith.And or Arith.Or, Result.Type: { Kind: Kind.Bool, Lanes: 1 } } x: {
                    var (a, b) = (Read(x.A, now), Read(x.B, now));
                    var decides = x.Op == Arith.And ? BigInteger.Zero : BigInteger.One;
                    return a.Of == "" ? a.Plus == decides ? a : b : b.Of == "" ? b.Plus == decides ? b : a : null;
                }
                case Unary { Op: UnaryOp.Not, Result.Type: { Kind: Kind.Bool, Lanes: 1 } } x: return Read(x.A, now) is { Of: "" } n ? new("", 1 - n.Plus) : null;
                case Compare { A.Type: { IsInt: true, Lanes: 1 } or { Kind: Kind.Bool, Lanes: 1 } } x: {
                    var (a, b) = (Read(x.A, now), Read(x.B, now));
                    if (a.Of != b.Of || a.Wraps || b.Wraps) return null;
                    var by = a.Plus.CompareTo(b.Plus);
                    return new("", x.Op switch { Cmp.Eq => by == 0, Cmp.Ne => by != 0, Cmp.Lt => by < 0, Cmp.Le => by <= 0, Cmp.Gt => by > 0, _ => by >= 0 } ? 1 : 0);
                }
                default: return null;
            }
        }

        // What the arm of a branch knows: its condition, and a value that the condition found equal to a constant.
        System.Collections.Immutable.ImmutableDictionary<string, Known> Learn(System.Collections.Immutable.ImmutableDictionary<string, Known> now, Value condition, bool holds) {
            now = now.SetItem(condition.Name, new("", holds ? 1 : 0));
            if (made.GetValueOrDefault(condition.Name) is Compare { Op: Cmp.Eq or Cmp.Ne } c && c.Op == Cmp.Eq == holds) {
                var (a, b) = (Read(c.A, now), Read(c.B, now));
                if (b.Of == "") now = now.SetItem(c.A.Name, b);
                else if (a.Of == "") now = now.SetItem(c.B.Name, a);
            }
            return now;
        }
    }

    /// <summary>A carried value that every step moves by the same constant: where it starts, and by how much.</summary>
    (Value From, BigInteger Step, Loop Of)? CountOf(string name) {
        if (counts.TryGetValue(name, out var known)) return known;
        counts[name] = null;
        if (!handed.TryGetValue(name, out var at) || at.At < (at.Of.Index ? 1 : 0)) return null;
        var k = at.At - (at.Of.Index ? 1 : 0);
        if (WaysOf(at.Of, [k]) is not { } ways) return null;
        var next = ways.Where(w => w.While is not { Of: "" } x || !x.Plus.IsZero).Select(w => w.Next[0]).Distinct().ToList();
        return counts[name] = next is [{ Wraps: false } one] && one.Of == name ? (at.Of.Inits[k], one.Plus, at.Of) : null;
    }

    // ---- what a value can be

    static Ends Fits(PType t) => t.Kind == Kind.Bool ? new(0, 1) : t.IsSigned || t.IsFixed ? new(-(BigInteger.One << (t.Width - 1)), (BigInteger.One << (t.Width - 1)) - 1) : new(0, (BigInteger.One << t.Width) - 1);

    static BigInteger Turns(Loop l) => l.Bound == 0 ? Far : l.Bound;

    Ends RangeOf(Value v) {
        if (ranges.TryGetValue(v.Name, out var known)) return known;
        var whole = v.Type.Kind == Kind.Ptr ? new(0, Far) : Fits(v.Type.Element);
        if (v.Type.IsVector) return whole;
        ranges[v.Name] = whole;
        Ends Exact(Ends r) => r.Within(whole) ? r : whole;
        var found = made.GetValueOrDefault(v.Name) switch {
            Const c => new Ends(Literals.Value(c.Result.Type, c.Lanes[0]), Literals.Value(c.Result.Type, c.Lanes[0])),
            Prove p => Narrowed(RangeOf(p.A), p),
            Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.IsInt: true } c when v.Type.IsInt => Exact(RangeOf(c.A)),
            Binary { Op: Arith.Add } b when v.Type.IsInt => Exact(RangeOf(b.A) + RangeOf(b.B)),
            Binary { Op: Arith.Sub } b when v.Type.IsInt => Exact(RangeOf(b.A) + RangeOf(b.B) * -1),
            Binary { Op: Arith.Min } b when v.Type.IsInt => new(BigInteger.Min(RangeOf(b.A).Low, RangeOf(b.B).Low), BigInteger.Min(RangeOf(b.A).High, RangeOf(b.B).High)),
            Binary { Op: Arith.Mul } b when v.Type.IsInt && One(b.B) is { } by => Exact(RangeOf(b.A) * by),
            Binary { Op: Arith.Shl } b when v.Type.IsInt && One(b.B) is { } by => Exact(RangeOf(b.A) * BigInteger.Pow(2, (int)by)),
            Binary { Op: Arith.And } b when v.Type.IsInt && One(b.B) is { Sign: >= 0 } mask => new(0, mask),
            Binary { Op: Arith.Rem } b when v.Type.IsInt && !v.Type.IsSigned && One(b.B) is { Sign: > 0 } by => new(0, by - 1),
            Select s => RangeOf(s.A).Both(RangeOf(s.B)),
            Lookup t when module.Tables.FirstOrDefault(x => x.Name == t.Table) is { } table && v.Type.IsInt => table.Values.Select(x => Literals.Value(table.Element, x)).Aggregate(new Ends(Far, -Far), (a, x) => a.Both(new(x, x))),
            If x when Place(x.Results, v) is var k && x.Else is not null => x.Regions.Select(r => RangeOf(((Yield)r.Body[^1]).Values[k])).Aggregate((a, b) => a.Both(b)),
            null when function.Holds.Any(h => h.Times == v) => new(0, uint.MaxValue),
            null when handed.TryGetValue(v.Name, out var at) => at.Of.Index && at.At == 0 ? new(0, Turns(at.Of) - 1)
                : v.Type.IsInt && CountOf(v.Name) is { } n ? Exact(RangeOf(n.From) + new Ends(0, Turns(n.Of) - 1) * n.Step) : whole,
            _ => whole,
        };
        return ranges[v.Name] = found;
    }

    static Ends Narrowed(Ends r, Prove p) => p.Result.Type.IsVector ? r : new(BigInteger.Max(r.Low, p.Low), BigInteger.Min(r.High, p.High));

    BigInteger? One(Value v) => made.GetValueOrDefault(v.Name) is Const { Result.Type.Lanes: 1 } c ? Literals.Value(c.Result.Type, c.Lanes[0]) : null;

    // ---- where an address lies

    Line Term(string name, Ends ends, bool outside) => new(null, new Dictionary<string, (BigInteger, Ends, bool)>(StringComparer.Ordinal) { [name] = (1, ends, outside) }, 0);

    /// <summary>A whole number as a sum of terms. The sum is exact: an operation that may wrap is a term of its own.</summary>
    Line Whole(Value v) {
        var self = Term(v.Name, RangeOf(v), !inside.Contains(v.Name));
        bool Exact(Ends r) => r.Within(Fits(v.Type));
        switch (made.GetValueOrDefault(v.Name)) {
            case Const { Result.Type.Lanes: 1 } c: return new(null, Line.None, Literals.Value(c.Result.Type, c.Lanes[0]));
            case Prove p: {
                var of = Whole(p.A);
                // One term alone takes over what is proved of the sum.
                return !unproved && of.Terms.Count == 1 && of.Terms.First() is var (name, t) && t.By.IsOne
                    ? of with { Terms = new Dictionary<string, (BigInteger, Ends, bool)>(StringComparer.Ordinal) { [name] = (1, new(BigInteger.Max(t.Ends.Low, p.Low - of.Plus), BigInteger.Min(t.Ends.High, p.High - of.Plus)), t.Outside) } } : of;
            }
            case Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: { IsInt: true, Lanes: 1 } } c when v.Type.IsInt && Exact(RangeOf(c.A)): return Whole(c.A);
            case Binary { Op: Arith.Add or Arith.Sub, Mode: not Mode.Sat, Result.Type: { IsInt: true, Lanes: 1 } } b: {
                var by = b.Op == Arith.Add ? 1 : -1;
                return b.Mode == Mode.Proved || Exact(RangeOf(b.A) + RangeOf(b.B) * by) ? Whole(b.A).Add(Whole(b.B), by) : self;
            }
            case Binary { Op: Arith.Mul or Arith.Shl, Mode: not Mode.Sat, Result.Type: { IsInt: true, Lanes: 1 } } b when (One(b.B) ?? (b.Op == Arith.Mul ? One(b.A) : null)) is { } n: {
                var (of, by) = (One(b.B) is null ? b.B : b.A, b.Op == Arith.Mul ? n : BigInteger.Pow(2, (int)n));
                return b.Mode == Mode.Proved || Exact(RangeOf(of) * by) ? new Line(null, Line.None, 0).Add(Whole(of), by) : self;
            }
            case null when handed.TryGetValue(v.Name, out var at):
                return at.Of.Index && at.At == 0 ? Step(at.Of) : CountOf(v.Name) is { } k ? Whole(k.From).Add(Step(k.Of), k.Step) : self;
            default: return self;
        }
    }

    /// <summary>The number of the step of a loop.</summary>
    Line Step(Loop l) => l == loop ? Term(Turn, new(0, Turns(l) - 1), false) : Term(Turn + l.Body.Params[0].Name, new(0, Turns(l) - 1), loop is null || !inside.Contains(l.Body.Params[0].Name));

    /// <summary>An address from the pointer that it starts at, or null if nothing says which that is. With <paramref name="near"/> a pointer that is known before the loop is a start itself.</summary>
    Line? Address(Value p, bool near) {
        if (near && !inside.Contains(p.Name)) return new(p, Line.None, 0);
        switch (made.GetValueOrDefault(p.Name)) {
            case Offset o: return Address(o.Address, near) is { } a ? a with { Plus = a.Plus + o.Bytes } : null;
            case Indexed x: return Address(x.Address, near)?.Add(Whole(x.Count), x.Stride);
            case Stack or AddressOf: return new(p, Line.None, 0);
            case null when handed.ContainsKey(p.Name) && CountOf(p.Name) is { } c: return Address(c.From, near)?.Add(Step(c.Of), c.Step);
            case null when !handed.ContainsKey(p.Name): return new(p, Line.None, 0);
            // How far a pointer that a branch, a loop or a call hands out lies past the start of its buffer is a term of its own.
            case var _ when !near && Origin(p) is { } start && start.Name != p.Name: return Term(p.Name, new(0, Far), !inside.Contains(p.Name)) with { Base = start };
            case null: return null;
            default: return inside.Contains(p.Name) ? null : new(p, Line.None, 0);
        }
    }

    /// <summary>
    /// The one buffer that a pointer lies in, whichever way branches and loops went and whatever a call gave back, or null if nothing says that it is one alone. A constant
    /// stands for <c>none</c>, through which nothing is read or written.
    /// </summary>
    Value? Origin(params IEnumerable<Value> pointers) {
        var (seen, left, start) = (new HashSet<string>(StringComparer.Ordinal), new Stack<Value>(pointers), default(Value));
        while (left.TryPop(out var p)) {
            if (!seen.Add(p.Name)) continue;
            IEnumerable<Value>? from = made.GetValueOrDefault(p.Name) switch {
                Const => [],
                Offset x => [x.Address],
                Indexed x => [x.Address],
                Select x => [x.A, x.B],
                If { Else: { } other } x when Place(x.Results, p) is var k => [((Yield)x.Then.Body[^1]).Values[k], ((Yield)other.Body[^1]).Values[k]],
                Loop x when Place(x.Results, p) is var k => [x.Inits[k], Last(x).Values[k]],
                Call x when SummaryOf(x.Callee) is { } does && does.Gives.TryGetValue(Place(x.Results, p), out var k) => [x.Args[k]],
                null when handed.TryGetValue(p.Name, out var at) => at.At - (at.Of.Index ? 1 : 0) is var k ? [at.Of.Inits[k], Last(at.Of).Values[k]] : null,
                _ => null,
            };
            if (from is not null) {
                foreach (var v in from) left.Push(v);
            } else if (made.GetValueOrDefault(p.Name) is null or Stack or AddressOf || made[p.Name] is Load && !inside.Contains(p.Name)) {
                if (start is not null && start.Name != p.Name) return null;
                start = p;
            } else {
                return null;
            }
        }
        return start;
    }

    bool IsTable(Line? at) => at?.Base is { } b && made.GetValueOrDefault(b.Name) is AddressOf a && module.Tables.Any(t => t.Name == a.Symbol);

    /// <summary>Adds what <paramref name="i"/> touches to <paramref name="accesses"/>, or says why a step that does it is not free.</summary>
    string? Touched(Instr i, List<Access> accesses) {
        void Add(bool writes, Value address, Ends bytes) {
            var at = Address(address, false);
            // A buffer made in the step belongs to the step, and nothing writes a table.
            if (at?.Base is { } b && inside.Contains(b.Name) && made.GetValueOrDefault(b.Name) is Stack || IsTable(at)) return;
            if (at?.Base is { } s && made.GetValueOrDefault(s.Name) is Stack buffer) {
                // No access leaves its buffer.
                var before = Reach(at);
                if (at.Terms.Count == 0) bytes = new(BigInteger.Max(bytes.Low, -before.Low), BigInteger.Min(bytes.High, buffer.Bytes - 1 - before.Low));
            }
            var access = new Access(i, writes, at, Address(address, true), bytes);
            if (writes) {
                unproved = true;
                access = access with { Whole = new(i, writes, Address(address, false), Address(address, true), bytes) };
                unproved = false;
            }
            accesses.Add(access);
        }
        switch (i) {
            case Load x: Add(false, x.Address, new(x.Offset, (BigInteger)x.Offset + Size(x.Result.Type) - 1)); return null;
            case Pir.Store x: Add(true, x.Address, new(x.Offset, (BigInteger)x.Offset + Size(x.Stored.Type) - 1)); return null;
            case Call x: {
                if (SummaryOf(x.Callee) is not { } does) {
                    return module.Functions.Any(f => f.Name == x.Callee && f.Depth > 0) ? $"`{Cycle.Written(x.Callee)}` calls itself, and nothing says what all of its calls touch" : $"nothing says what `{x.Callee}` touches";
                }
                if (does.Stops is { } stops) return stops;
                if (does.Elsewhere) return $"`{x.Callee}` reads or writes through a pointer that it loads";
                var args = x.Args.ToList();
                foreach (var (k, bytes) in does.Reads) Add(false, args[k], bytes);
                foreach (var (k, bytes) in does.Writes) Add(true, args[k], bytes);
                return null;
            }
            case Pir.Fault: return faults ? null : "a step may stop here with a fault";
            case Atomic or CallPointer or CpuId or Xcr0: return "a step does this in its order";
            default: return null;
        }
    }

    static int Size(PType t) => t.Kind.Size * t.Lanes;

    HashSet<string?> Kept() {
        if (kept is not null) return kept;
        kept = new(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(function.Body)) {
            var stored = i switch {
                Pir.Store x => [x.Stored],
                Atomic x => [x.Operand],
                Call x when SummaryOf(x.Callee) is null or { Keeps: true } => x.Args.ToArray(),
                CallPointer x => x.Args.ToArray(),
                _ => Array.Empty<Value>(),
            };
            // A pointer that a branch or a call hands out is not followed back.
            foreach (var v in stored.Where(v => v.Type.Kind == Kind.Ptr)) kept.Add(Address(v, false)?.Base is { } b && made.GetValueOrDefault(b.Name) is null or Stack or AddressOf or Load ? Address(v, false)!.Base!.Name : null);
        }
        return kept;
    }

    /// <summary>What the terms of a line can add up to, those in <paramref name="but"/> left out.</summary>
    static Ends Reach(Line l, params string[] but) => l.Terms.Where(t => !but.Contains(t.Key)).Select(t => t.Value.Ends * t.Value.By).Aggregate(new Ends(l.Plus, l.Plus), (a, b) => a + b);

    Summary? SummaryOf(string name) {
        if (summaries.TryGetValue(name, out var known)) return known;
        summaries[name] = null;
        if (module.Functions.FirstOrDefault(f => f.Name == name) is not { } f) {
            return summaries[name] = module.Externals.FirstOrDefault(e => e.Name == name) is { Effect: Effect.Pure } ? new([], [], false, false, null, []) : null;
        }
        var own = new Steps(module, f, null, faults, summaries);
        var accesses = new List<Access>();
        string? stops = null;
        foreach (var i in Rewrite.All(f.Body)) stops ??= own.Touched(i, accesses);
        var (reads, writes, elsewhere) = (new Dictionary<int, Ends>(), new Dictionary<int, Ends>(), false);
        foreach (var a in accesses) {
            if (a.At?.Base is not { } b || own.made.GetValueOrDefault(b.Name) is not (null or Stack)) {
                elsewhere = true;
            } else if (own.made.GetValueOrDefault(b.Name) is null) {
                var at = f.Params.ToList().FindIndex(p => p.Name == b.Name);
                var bytes = Reach(a.Whole.At!) + a.Bytes;
                var into = a.Writes ? writes : reads;
                into[at] = into.TryGetValue(at, out var had) ? had.Both(bytes) : bytes;
            }
        }
        var gives = new Dictionary<int, int>();
        var ends = Rewrite.All(f.Body).OfType<Return>().Select(r => r.Values).ToList();
        for (var k = 0; ends.Count > 0 && k < ends[0].Count; k++) {
            if (ends[0][k].Type.Kind == Kind.Ptr && own.Origin(ends.Select(e => e[k])) is { } from && f.Params.ToList().FindIndex(p => p.Name == from.Name) is >= 0 and var at) gives[k] = at;
        }
        return summaries[name] = new(reads, writes, elsewhere, own.Kept().Any(k => k is null || f.Params.Any(p => p.Name == k)), stops, gives);
    }

    // ---- what lanes ask

    /// <summary>Where step <c>k</c> reaches: <c>Base + Step * k + From</c>, and each of <c>Others</c> times its factor. No step changes these.</summary>
    public sealed record Start(Value Base, Seq<(Value Of, long By)> Others, long Step, long From);

    /// <summary>Where the load or store <paramref name="i"/> reaches, or null if it is not known as such a sum.</summary>
    public Start? Row(Instr i) {
        var accesses = new List<Access>();
        _ = Touched(i, accesses);
        return accesses is [{ Near: { Base: { } b } near } a] && Small(near.Plus + a.Bytes.Low) is { } from && Small(near.Terms.GetValueOrDefault(Turn).By) is { } step && Parts(near) is { } others
            ? new(b, others.ToArray(), step, from) : null;
    }

    /// <summary>The number of the last step, worked out before the loop: each of <c>Others</c> times its factor, and <c>Plus</c>. Below zero it is the first step.</summary>
    /// <param name="Low">It is never below this.</param>
    /// <param name="High">It is never above this.</param>
    /// <param name="Counting">The comparisons that hold at every step but the last, by name.</param>
    public sealed record Final(IReadOnlyList<(Value Of, long By)> Others, long Plus, BigInteger Low, BigInteger High, IReadOnlySet<string> Counting);

    /// <summary>
    /// The number of the last step, if the loop ends by a count, or by its bound alone. A loop that its bound stops first has its last step there, and one that a step
    /// may leave ends there if none does.
    /// </summary>
    public Final? Last() {
        var l = loop!;
        var counting = new HashSet<string>(StringComparer.Ordinal);
        if (Last(l).While is not { } w || Asked(w, counting) is not var (past, op)) {
            // A condition that says nothing of a count is a step's own. The loop promises that it is over by its bound only if a count ends it.
            return l.Bound is 0 or > uint.MaxValue || l.Ends || counting.Count > 0 ? null : new([], l.Bound - 1, l.Bound - 1, l.Bound - 1, counting);
        }
        if (past.Terms[Turn].By.Sign < 0) (past, op) = (new Line(null, Line.None, 0).Add(past, -1), op switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, _ => op });
        // Step k goes on while k + rest is below zero, or up to it.
        if (op is not (Cmp.Lt or Cmp.Le or Cmp.Ne)) return null;
        var rest = past.Add(Term(Turn, new(0, 0), false), -1);
        var last = new Line(null, Line.None, op == Cmp.Le ? 1 : 0).Add(rest, -1);
        if (Parts(last) is not { } others || Small(last.Plus) is not { } plus) return null;
        var ends = Reach(last);
        if (last.Terms.Count > 0) return new(others, plus, ends.Low, ends.High, counting);
        var stops = BigInteger.Max(0, last.Plus);
        if (l.Bound != 0) stops = BigInteger.Min(stops, l.Bound - 1);
        return new([], (long)stops, stops, stops, counting);
    }

    /// <summary>
    /// What <paramref name="condition"/> holds against zero as it counts the steps. A <c>continue</c> asks the same on each way through a step, and one that leaves asks nothing.
    /// The comparisons that count go into <paramref name="counting"/>.
    /// </summary>
    (Line Past, Cmp Op)? Asked(Value condition, HashSet<string> counting) {
        switch (made.GetValueOrDefault(condition.Name)) {
            case Compare { A.Type: { IsInt: true, Lanes: 1 } } c when Whole(c.A).Add(Whole(c.B), -1) is { Base: null } past && BigInteger.Abs(past.Terms.GetValueOrDefault(Turn).By).IsOne:
                counting.Add(condition.Name);
                return (past, c.Op);
            case Binary { Op: Arith.And } b: {
                var (a, c) = (Asked(b.A, counting), Asked(b.B, counting));
                return a is null ? c : c is null ? a : null;
            }
            case If { Else: { } other } x: {
                var at = x.Results.ToList().IndexOf(condition);
                var (a, b) = (((Yield)x.Then.Body[^1]).Values[at], ((Yield)other.Body[^1]).Values[at]);
                if (One(a) is { IsZero: true }) return Asked(b, counting);
                if (One(b) is { IsZero: true }) return Asked(a, counting);
                return Asked(a, counting) is var (one, how) && Asked(b, counting) is var (two, too) && how == too && one.Add(two, -1) is { Terms.Count: 0, Plus.IsZero: true } ? (one, how) : null;
            }
            default: return null;
        }
    }

    static long? Small(BigInteger v) => BigInteger.Abs(v) <= int.MaxValue ? (long)v : null;

    /// <summary>What a sum has beside the number of the step, if none of it changes from step to step.</summary>
    List<(Value Of, long By)>? Parts(Line of) {
        var parts = new List<(Value, long)>();
        foreach (var (name, t) in of.Terms.OrderBy(t => t.Key, StringComparer.Ordinal)) {
            if (name == Turn) continue;
            var v = name.StartsWith(Turn, StringComparison.Ordinal) ? handed[name[1..]].Of is { Index: true } l ? l.Body.Params[0] : null
                : made.TryGetValue(name, out var maker) ? maker.Defines.First(r => r.Name == name) : handed.TryGetValue(name, out var at) ? at.Of.Body.Params[at.At] : function.Params.FirstOrDefault(p => p.Name == name);
            if (!t.Outside || v is null || v.Type.IsSigned || Small(t.By) is not { } by) return null;
            parts.Add((v, by));
        }
        return parts;
    }

    /// <summary>The <c>stack</c>, table or parameter that <paramref name="address"/> lies in, or null if nothing says which.</summary>
    public Value? Buffer(Value address) => Address(address, false)?.Base;

    /// <summary>Whether <paramref name="condition"/> holds at each of the first <paramref name="turns"/> steps, or null where it asks for more than the number of the step.</summary>
    public bool[]? Along(Value condition, int turns) {
        if (made.GetValueOrDefault(condition.Name) is not Compare { A.Type: { IsInt: true, Lanes: 1 } } c || Whole(c.A).Add(Whole(c.B), -1) is not { } past || past.Terms.Keys.Any(t => t != Turn)) return null;
        var by = past.Terms.GetValueOrDefault(Turn).By;
        return [.. Enumerable.Range(0, turns).Select(k => (past.Plus + by * k).Sign is var s && c.Op switch { Cmp.Eq => s == 0, Cmp.Ne => s != 0, Cmp.Lt => s < 0, Cmp.Le => s <= 0, Cmp.Gt => s > 0, _ => s >= 0 })];
    }

    /// <summary>
    /// Whether the bytes of the load or store <paramref name="access"/> at the steps from <paramref name="first"/> up to and without <paramref name="past"/> can be read even
    /// where no step touches them. It trusts nothing that is proved inside the loop, only the numbers of the steps, what is known before it, and what a <c>stack</c>, a parameter,
    /// an <c>offset</c> or a loaded pointer holds. No step asked about lies behind the last one that <see cref="Last()"/> gives.
    /// </summary>
    /// <param name="under">Conditions that hold there.</param>
    public bool Readable(Instr access, long first, long past, IReadOnlyList<(Value Condition, bool Holds)> under) {
        var (address, offset, size) = access is Pir.Store s1 ? (s1.Address, s1.Offset, Size(s1.Stored.Type)) : access is Load l1 ? (l1.Address, l1.Offset, Size(l1.Result.Type)) : throw new ArgumentException(null, nameof(access));
        if (Address(address, false) is not { Base: { } b } at || !at.Terms.All(t => t.Key.StartsWith(Turn, StringComparison.Ordinal) || t.Value.Outside)) return false;
        Ends Of(string term) {
            if (term == Turn) return new(first, past - 1);
            // What is known of a value from before the loop holds at each of its steps.
            if (!term.StartsWith(Turn, StringComparison.Ordinal)) return RangeOf(made.TryGetValue(term, out var maker) ? maker.Defines.First(d => d.Name == term) : handed.TryGetValue(term, out var given) ? given.Of.Body.Params[given.At] : function.Params.First(p => p.Name == term));
            var l = handed[term[1..]].Of;
            var ends = new Ends(0, Turns(l) - 1);
            foreach (var (condition, held) in under) {
                if (made.GetValueOrDefault(condition.Name) is not Compare { A.Type: { IsInt: true, Lanes: 1 } } c || !Sure(c.A) || !Sure(c.B)) continue;
                var gap = Whole(c.A).Add(Whole(c.B), -1);
                if (gap.Terms.Count != 1 || !gap.Terms.TryGetValue(term, out var t) || !BigInteger.Abs(t.By).IsOne) continue;
                // term * by + plus is held against zero.
                var (op, edge) = (held ? c.Op : c.Op.Inverse, -gap.Plus * t.By);
                if (t.By.Sign < 0) op = op switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, _ => op };
                ends = op switch {
                    Cmp.Lt => ends with { High = BigInteger.Min(ends.High, edge - 1) }, Cmp.Le => ends with { High = BigInteger.Min(ends.High, edge) },
                    Cmp.Gt => ends with { Low = BigInteger.Max(ends.Low, edge + 1) }, Cmp.Ge => ends with { Low = BigInteger.Max(ends.Low, edge) },
                    _ => ends,
                };
            }
            return ends;
        }
        Ends All(Line x) => x.Terms.Select(t => Of(t.Key) * t.Value.By).Aggregate(new Ends(x.Plus, x.Plus), (a, y) => a + y);

        // The last step by the values that count it: a view holds as many elements as its length says, which is one of them.
        final ??= Last() is { } last ? last.Others.Aggregate(new Line(null, Line.None, last.Plus), (sum, x) => sum.Add(Whole(x.Of), x.By)) : null;
        return Held(address).Any(h => {
            var past = at.Add(Address(h.From, false)!, -1);
            if (All(past).Low + offset < 0) return false;
            var room = new Line(null, Line.None, h.Holds.Times is null ? h.Holds.Bytes : 0);
            if (h.Holds.Times is { } times) room = room.Add(Whole(times), h.Holds.Bytes);
            var left = room.Add(past, -1) is var all ? all with { Plus = all.Plus - offset - size } : null;
            var step = past.Terms.GetValueOrDefault(Turn).By;
            // The conditions around the loop compare numbers of elements, and each has as many bytes as a step moves on by.
            bool Fits(Line room) => Positive(room, Around(), All, BigInteger.Max(1, step));
            return Fits(left!) || step.Sign > 0 && final is not null && Fits(left!.Add(Term(Turn, new(0, 0), false), step).Add(final, -step));
        });
    }

    Line? final;
    List<Line>? around;

    /// <summary>Whether <paramref name="sum"/>, of values from before the loop, is never below zero: by their ranges, or because one that is <paramref name="known"/> not to be is no greater, taken <paramref name="by"/> times.</summary>
    static bool Positive(Line sum, IReadOnlyList<Line> known, Func<Line, Ends> range, BigInteger by) => range(sum).Low >= 0 || known.Any(k => range(sum.Add(k, -by)).Low >= 0);

    /// <summary>What the conditions around the loop say: sums that are never below zero there.</summary>
    IReadOnlyList<Line> Around() {
        if (around is not null) return around;
        var all = around = [];
        var way = new Stack<(Value Condition, bool Holds)>();
        _ = Within(function.Body);
        foreach (var (condition, holds) in way) Learn(condition, holds);
        return all;

        // From the inside out, so that the outermost condition is learned first.
        bool Within(Region r) => r.Body.Any(i => ReferenceEquals(i, loop) || (i is If x ? Side(x, x.Then, true) || x.Else is { } other && Side(x, other, false) : i.Regions.Any(Within)));

        bool Side(If x, Region arm, bool holds) {
            if (!Within(arm)) return false;
            way.Push((x.Cond, holds));
            return true;
        }

        // A difference that would wrap below zero does not where an earlier condition says so, as in `a < n and b <= n - a`.
        Line Exact(Value v) {
            var (of, types) = (v, new List<PType> { v.Type });
            for (; made.GetValueOrDefault(of.Name) is Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.IsInt: true } c; types.Add(of.Type)) of = c.A;
            return made.GetValueOrDefault(of.Name) is Binary { Op: Arith.Sub, Mode: Mode.Wrap, Result.Type: { IsSigned: false, Lanes: 1 } } b && types.TrueForAll(t => RangeOf(b.A).Within(Fits(t)))
                && Whole(b.A).Add(Whole(b.B), -1) is var gap && Positive(gap, all, x => Reach(x), 1) ? gap : Whole(v);
        }

        void Learn(Value condition, bool holds) {
            switch (made.GetValueOrDefault(condition.Name)) {
                case Compare { A.Type: { IsInt: true, Lanes: 1 } } c: {
                    var (op, gap) = (holds ? c.Op : c.Op.Inverse, Exact(c.A).Add(Exact(c.B), -1));
                    if (op is Cmp.Gt or Cmp.Ge or Cmp.Eq) all.Add(gap with { Plus = gap.Plus - (op == Cmp.Gt ? 1 : 0) });
                    if (op is Cmp.Lt or Cmp.Le or Cmp.Eq) all.Add(new Line(null, Line.None, op == Cmp.Lt ? -1 : 0).Add(gap, -1));
                    break;
                }
                case Unary { Op: UnaryOp.Not } n: Learn(n.A, !holds); break;
                case Binary { Op: Arith.And or Arith.Or } b when b.Op == Arith.And == holds: Learn(b.A, holds); Learn(b.B, holds); break;
                case If { Else: { } other } x: {
                    // `a and b` is an `if` that gives a constant where `a` decides.
                    var at = x.Results.ToList().IndexOf(condition);
                    var (a, b) = (((Yield)x.Then.Body[^1]).Values[at], ((Yield)other.Body[^1]).Values[at]);
                    if (One(b) is { } no && no.IsZero == holds) { Learn(x.Cond, true); Learn(a, holds); }
                    else if (One(a) is { } yes && yes.IsZero == holds) { Learn(x.Cond, false); Learn(b, holds); }
                    break;
                }
            }
        }
    }

    /// <summary>The pointers that lie on the way to <paramref name="at"/> of which something says what they hold, where that is known before the loop.</summary>
    IEnumerable<(Value From, Extent Holds)> Held(Value at) {
        while (true) {
            var maker = made.GetValueOrDefault(at.Name);
            var holds = inside.Contains(at.Name) ? default : maker switch {
                Stack { Used: null } s => new(s.Bytes),
                Load l => new(l.Holds),
                Offset o => o.Holds,
                null when function.Params.ToList().FindIndex(p => p.Name == at.Name) is >= 0 and var k && k < function.Holds.Count => function.Holds[k],
                _ => default,
            };
            if (holds.Bytes > 0) yield return (at, holds);
            if ((maker switch { Offset o => o.Address, Indexed x => x.Address, null when handed.ContainsKey(at.Name) => CountOf(at.Name)?.From, _ => null }) is not { } from) yield break;
            at = from;
        }
    }

    /// <summary>Whether <paramref name="v"/> is worked out without overflow from numbers of steps and constants, whether or not a step gets there.</summary>
    bool Sure(Value v) => made.GetValueOrDefault(v.Name) switch {
        Const { Result.Type.Lanes: 1 } => true,
        Prove p => Sure(p.A),
        Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type.IsInt: true } c => Sure(c.A) && Loosely(c.A).Within(Fits(v.Type)),
        Binary { Op: Arith.Add or Arith.Sub } b => Sure(b.A) && Sure(b.B) && Loosely(v).Within(Fits(v.Type)),
        null => handed.TryGetValue(v.Name, out var at) && at.Of.Index && at.At == 0,
        _ => false,
    };

    /// <summary>The range of a <see cref="Sure"/> value by the numbers of the steps alone.</summary>
    Ends Loosely(Value v) => made.GetValueOrDefault(v.Name) switch {
        Const c => new(Literals.Value(c.Result.Type, c.Lanes[0]), Literals.Value(c.Result.Type, c.Lanes[0])),
        Prove p => Loosely(p.A),
        Conversion c => Loosely(c.A),
        Binary b => Loosely(b.A) + Loosely(b.B) * (b.Op == Arith.Add ? 1 : -1),
        _ => new(0, Turns(handed[v.Name].Of) - 1),
    };

    /// <summary>The instruction in this function that makes <paramref name="v"/>, or null for one that a loop hands to a step or a caller gives.</summary>
    public Instr? Maker(Value v) => made.GetValueOrDefault(v.Name);
    /// <summary>Whether <paramref name="v"/> is made in the loop that is asked about, or handed to its steps.</summary>
    public bool Inside(Value v) => inside.Contains(v.Name);

    // ---- whether two steps meet

    enum Relation { Apart, Asked, Meets }

    Relation Meet(Access w, Access a) {
        if (w.At is null || a.At is null) return Relation.Meets;
        var (x, y) = (w.At.Base!, a.At.Base!);
        if (Symbol(x) != Symbol(y)) return IsApart(x, y) || IsApart(y, x) ? Relation.Apart : Relation.Asked;
        // How far the write of one step lies past the access of another: the turn that lies between them, and what else tells the two apart. A term
        // that no step changes is the same for both and falls out.
        var same = w.At.Terms.Where(t => t.Key != Turn && t.Value.Outside && a.At.Terms.TryGetValue(t.Key, out var u) && u.By == t.Value.By).Select(t => t.Key).ToArray();
        var past = Reach(w.At, [Turn, .. same]) + Reach(a.At, [Turn, .. same]) * -1;
        var (mine, other) = (w.At.Terms.GetValueOrDefault(Turn).By, a.At.Terms.GetValueOrDefault(Turn).By);
        // Apart if the write starts behind the end of the access, or ends before its start.
        bool Clear(Ends by) => by.Low + w.Bytes.Low > a.Bytes.High || by.High + w.Bytes.High < a.Bytes.Low;
        var turns = Turns(loop!) - 1;
        if (turns.IsZero || Clear(past + new Ends(0, turns) * mine + new Ends(0, turns) * -other)) return Relation.Apart;
        if (mine != other || mine.IsZero) return Relation.Meets;
        return Clear(past + new Ends(1, turns) * mine) && Clear(past + new Ends(-turns, -1) * mine) ? Relation.Apart : Relation.Meets;
    }

    string Symbol(Value v) => made.GetValueOrDefault(v.Name) is AddressOf a ? "@" + a.Symbol : v.Name;

    /// <summary>A <c>stack</c> buffer lies apart from every other one, from what a caller gave, and from a pointer out of memory unless its address went there.</summary>
    /// <remarks>Whoever split a loop has asked for the buffers that its steps get.</remarks>
    bool IsApart(Value x, Value y) => made.GetValueOrDefault(x.Name) is Load { Buffer: > 0 } a && made.GetValueOrDefault(y.Name) is Load { Buffer: > 0 } b && a.Buffer != b.Buffer
        || made.GetValueOrDefault(x.Name) is Stack && made.GetValueOrDefault(y.Name) switch {
        null or Stack or AddressOf => true,
        Load => !Kept().Contains(null) && !Kept().Contains(x.Name),
        _ => false,                                                                                  // a branch or a call may hand out the buffer itself
    };

    /// <summary>The bytes of an access from a pointer that is known before the loop, or null if they have no end.</summary>
    Apart.Span? Spanned(Access a) {
        if (a.Near?.Base is not { } b || inside.Contains(b.Name)) return null;
        var bytes = Reach(a.Near, Turn) + a.Bytes;
        var step = a.Near.Terms.GetValueOrDefault(Turn).By;
        return BigInteger.Max(BigInteger.Abs(bytes.Low), BigInteger.Max(BigInteger.Abs(bytes.High), BigInteger.Abs(step))) < int.MaxValue ? new(b, (long)step, (long)bytes.Low, (long)bytes.High + 1) : null;
    }
}
