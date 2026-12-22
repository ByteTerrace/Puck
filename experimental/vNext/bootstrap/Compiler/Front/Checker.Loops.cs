using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Tracks accumulators (variables modified only by addition and subtraction inside a loop) so a bounded loop
// narrows each accumulator by its per-iteration delta times the iteration count.

/// <summary>
/// What steps, each an addition or a subtraction, do to a place. A fixed-point place stops at the ends of its type at each step (<c>spec/arithmetic.md §2</c>),
/// so <c>acc -= 4 acc += 4</c> leaves it as it was only where the first step does not stop. That is so if all sums of <paramref name="First"/> steps stay
/// inside of the type; then <paramref name="All"/> says what the steps do. Otherwise what came before a stop is lost, and <paramref name="Last"/> bounds it.
/// </summary>
/// <param name="All">What all steps add up to.</param>
/// <param name="First">What the first of them add up to, however many, from none to all: how far they come on the way.</param>
/// <param name="Last">What the last of them add up to, however many, from none to all: how far they come from where one stopped, and no further from the start.</param>
readonly record struct Gain(Range All, Range First, Range Last) {
    public static readonly Gain None = new(Range.Exactly(0), Range.Exactly(0), Range.Exactly(0));
    public static Gain Of(Range step) => new(step, step.Join(None.All), step.Join(None.All));

    static Range Sum(Range a, Range b) => Range.Arith(Arith.Add, a, b);
    /// <summary>These steps and then those of <paramref name="next"/>.</summary>
    public Gain Then(Gain next) => new(Sum(All, next.All), First.Join(Sum(All, next.First)), next.Last.Join(Sum(Last, next.All)));
    /// <summary>These steps, or those of <paramref name="other"/>.</summary>
    public Gain Join(Gain other) => new(All.Join(other.All), First.Join(other.First), Last.Join(other.Last));

    /// <summary>These steps up to <paramref name="turns"/> times one after the other.</summary>
    public Gain Times(BigInteger turns) {
        if (turns.Sign <= 0) return None;
        var (low, high) = (BigInteger.Min(0, All.Low), BigInteger.Max(0, All.High));
        Range Behind(Range one) => new(one.Low + (turns - 1) * low, one.High + (turns - 1) * high);
        return new(new(turns * low, turns * high), Behind(First), Behind(Last));
    }

    /// <summary>Where these steps take a place of <paramref name="type"/> that lies in <paramref name="start"/>. A step of whole numbers is proved to fit, so none stops.</summary>
    public Range From(Range start, PType type) => Sum(start, type.IsInt || Sum(start, First).Within(Range.Of(type)) ? All : Last);
}

sealed partial class Flow {
    /// <summary>What the steps since loop-body entry do to each place during a trial pass (absent means nothing).</summary>
    public IReadOnlyDictionary<Place, Gain> Gains { get; set; } = None;
    public static readonly IReadOnlyDictionary<Place, Gain> None = new Dictionary<Place, Gain>();

    /// <summary>During a trial pass, what the loop body modifies in ways not modeled as accumulator steps: a leaf of a variable, or all of it.</summary>
    public HashSet<(Variable Root, int? Leaf)>? Changed { get; set; }

    /// <summary>Returns whether <paramref name="changed"/> holds a place or the whole variable that it lies in.</summary>
    public static bool Holds(HashSet<(Variable Root, int? Leaf)> changed, Place p) => changed.Contains((p.Root, null)) || changed.Contains((p.Root, p.Leaf));

    public void Add(Place v, Gain steps) => Gains = new Dictionary<Place, Gain>(Gains) { [v] = Gains.GetValueOrDefault(v, Gain.None).Then(steps) };

    /// <summary>Joins accumulator deltas at a control-flow merge point.</summary>
    public static IReadOnlyDictionary<Place, Gain> Either(IReadOnlyDictionary<Place, Gain> a, IReadOnlyDictionary<Place, Gain> b) =>
        a.Count + b.Count == 0 ? a : a.Keys.Union(b.Keys).ToDictionary(v => v, v => a.GetValueOrDefault(v, Gain.None).Join(b.GetValueOrDefault(v, Gain.None)));
}

public sealed partial class Checker {
    /// <summary>Accumulators tracked during the active trial pass, or null outside a trial.</summary>
    HashSet<Place>? following;
    /// <summary>Joined per-iteration deltas observed across completed paths in the active loop trial.</summary>
    IReadOnlyDictionary<Place, Gain> turn = Flow.None;
    /// <summary>Enclosing loop body offset, tracked accumulators with entry ranges, and iteration limit (0 if unknown).</summary>
    (int Body, IEnumerable<(Place Of, Range Start)> All, BigInteger Turns) around = (0, [], 0);
    /// <summary>Assignment start offsets reached during the active trial pass.</summary>
    readonly HashSet<int> visited = [];
    /// <summary>Cached per-iteration delta per accumulator name, keyed by specialization and loop body offset.</summary>
    Dictionary<(Chosen? For, int Body), Dictionary<string, Gain>> gains = [];

    /// <summary>Extracts additive and subtractive terms from <c>n = n + a - b</c>, or returns null for other assignments.</summary>
    static List<(Syntax Term, bool Less)>? Steps(Syntax s) {
        if (s.Kind != SyntaxKind.Assign || s.Nodes.Count != 2 || Path(s.Nodes[0]) is not { } path) {
            return null;
        }
        var (rest, terms) = (s.Nodes[1], new List<(Syntax Term, bool Less)>());
        while (rest is { Kind: SyntaxKind.Binary, Nodes.Count: 2, Operator.Kind: TokenKind.Plus or TokenKind.Minus }) {
            terms.Add((rest.Nodes[1], rest.Operator!.Value.Kind == TokenKind.Minus));
            rest = rest.Nodes[0];
        }
        terms.Add((rest, false));
        var own = terms.FindIndex(t => !t.Less && Path(t.Term) == path);
        if (own < 0) {
            return null;
        }
        terms.RemoveAt(own);
        var name = path.Split('.')[0];
        return terms.Any(t => Names(t.Term, name)) ? null : terms;
        static bool Names(Syntax s, string name) => s.Kind == SyntaxKind.Name && s.Text == name || s.Nodes.Any(n => Names(n, name));
        // `n`, or `sum.n` for a member of a struct.
        static string? Path(Syntax s) => s.Kind == SyntaxKind.Name ? s.Text
            : s is { Kind: SyntaxKind.Select, Nodes: [var of] } && s.Token(TokenKind.Name) is { } member && Path(of) is { } root ? $"{root}.{s.TextOf(member)}" : null;
    }

    /// <summary>The place that a name, or a chain of members of a struct held as a value, names; null for anything in memory, and where nothing is found.</summary>
    Place? Spot(Syntax s) {
        if (s.Kind == SyntaxKind.Name) {
            return Find(s.Text) is { Type: { InPlace: false, IsPlace: false } } v ? Whole(v) : null;
        }
        return s is { Kind: SyntaxKind.Select, Nodes: [var of] } && s.Token(TokenKind.Name) is { } member && Spot(of) is { Type: Ty.Record r } p && r.Find(s.TextOf(member)) is >= 0 and var i ? Member(p, r, i) : null;
    }

    static Place Member(Place p, Ty.Record r, int i) => new(p.Root, p.Leaf + r.Members.Take(i).Sum(x => x.Type.Leaves.Count()), r.Members[i].Type.Leaves.Count(), -1, r.Members[i].Type);

    /// <summary>Names a place by its variable and leaf, as the same text names it in another version of the function.</summary>
    static string KeyOf(Place p) => $"{p.Root.Name}.{p.Leaf}";
    /// <summary>
    /// Returns candidate loop accumulators and their pre-loop ranges. Excludes variables assigned in non-step forms
    /// and state fields when <c>&amp;state</c> is passed to a call; the trial removes any other mutated variable.
    /// </summary>
    List<(Place Of, Range Start)> Accumulators(Syntax body, Syntax? condition = null) {
        var (found, others, given) = (new HashSet<Place>(), new HashSet<Place>(), false);
        void Look(Syntax s) {
            if (s.Kind == SyntaxKind.Assign && s.Nodes.Count > 0 && Find(RootOf(s.Nodes[0]).Text) is { } v) {
                var at = Spot(s.Nodes[0]);
                (at is not null && Steps(s) is not null && at.Value.Type is Ty.Plain { Pir: { IsFloat: false } and ({ IsInt: true } or { IsFixed: true }) } ? found : others).Add(at ?? Whole(v));
            }
            given |= IsOwnState(s) || StartsFields(s);
            foreach (var n in s.Nodes) {
                Look(n);
            }
        }
        Look(body);
        if (condition is { } asked) {
            Look(asked);
        }
        return [.. found.Where(p => !others.Any(o => o.Root == p.Root && o.Leaf <= p.Leaf && p.Leaf < o.Leaf + o.Count) && !(given && p.Root.Kind == VariableKind.State)).Select(p => (p, flow.Of(p)))];
    }

    /// <summary>The most names that are looked at together for what a loop leaves standing between them.</summary>
    const int MostStanding = 10;

    /// <summary>
    /// What is known before a loop of the names that it writes, beside each other and beside others: <c>low + 0 &lt;= high</c> of a binary search. It holds in
    /// each turn if one turn leaves it standing, which <see cref="Still(Syntax, Ty, List{ValueTuple{Term, BigInteger, Term}}, Syntax?)"/> tries.
    /// </summary>
    List<(Term A, BigInteger More, Term B)> Relations(Syntax body, Syntax? condition = null) {
        if (standing is not null || following is not null) return [];
        var written = new HashSet<Term>();
        var beside = new List<Term>();
        void Written(Syntax s) {
            if (s.Kind == SyntaxKind.Assign && s.Nodes.Count > 0 && Spot(s.Nodes[0]) is { Lane: < 0, Root.Kind: VariableKind.Local, Type: Ty.Plain { IsWhole: true, Type.IsVector: false } } p) written.Add(new(p.Root, p.Leaf));
            foreach (var n in s.Nodes) Written(n);
        }
        void Read(Syntax s) {
            if (s.Kind == SyntaxKind.Name && Find(s.Text) is { Kind: VariableKind.Local or VariableKind.Parameter } v) {
                if (v.Type is Ty.Plain { IsWhole: true, Type.IsVector: false }) beside.Add(new(v, 0));
                else if (v.Type is Ty.View { Count: null }) beside.Add(new(v, 1));
            }
            foreach (var n in s.Nodes) Read(n);
        }
        Written(body);
        // What a loop asks, in its head or on the way, names what it keeps to: `if at >= n { break }` keeps `at <= n`.
        void Conditions(Syntax s) {
            if (s.Kind == SyntaxKind.If && s.Nodes.Count > 0) Read(s.Nodes[0]);
            foreach (var n in s.Nodes) Conditions(n);
        }
        if (condition is { } asked) Read(asked);
        Conditions(body);
        if (written.Count == 0) return [];
        var names = written.Concat(beside).Concat(flow.Related.Where(t => t.Leaf >= 0 && t.Lane < 0 && t.Root!.Kind is VariableKind.Local or VariableKind.Parameter)).Distinct().Take(MostStanding).ToList();
        var found = new List<(Term, BigInteger, Term)>();
        foreach (var (a, b) in names.SelectMany(a => names.Select(b => (a, b))).Where(p => p.a != p.b && (written.Contains(p.a) || written.Contains(p.b)))) {
            if (flow.Between(a, b) is not { } most || most <= Range.Any.Low) continue;
            found.Add((a, most, b));
            if (most > 0) found.Add((a, 0, b));
        }
        return found;
    }

    /// <summary>The relations that a loop is tried with, and how deep the loop lies: each end of a turn takes out those that no longer hold.</summary>
    (List<(Term A, BigInteger More, Term B)> All, int Depth)? standing;

    /// <summary>Where the assignments start that a trial of relations carried out.</summary>
    readonly HashSet<int> carried = [];

    /// <summary>Takes out what no longer stands where a turn ends or the loop is left.</summary>
    void Stands() {
        if (standing is var (all, depth) && loops == depth && !flow.Dead) all.RemoveAll(r => !flow.Proves(r.A, r.More, r.B));
    }

    /// <summary>The relations that a turn of the loop leaves standing, tried again without the others until none falls. What the names can be at all says some of them.</summary>
    void Still(Syntax body, Ty result, List<(Term A, BigInteger More, Term B)> relations, Syntax? condition = null) {
        relations.RemoveAll(r => flow.Proves(r.A, r.More, r.B));
        for (var tries = 0; relations.Count > 0; tries++) {
            if (tries == 3) {
                relations.Clear();
                return;
            }
            var (trial, before) = (Quiet(new Diagnostics()), relations.Count);
            trial.loops = loops;
            trial.turning.UnionWith(turning);
            relations.ForEach(r => trial.flow.Learn(r.A, r.More, r.B));
            if (condition is { } asked) trial.Narrow(trial.Coerce(trial.Bind(asked, Ty.Bool), Ty.Bool, asked.Span), true);
            trial.standing = (relations, loops + 1);
            trial.flow.Asked = relations;
            trial.Loop(body, result, [], 0);
            // What was refused on trial was not carried out there, and says nothing of what it writes.
            void Untried(Syntax s) {
                if (s.Kind == SyntaxKind.Assign && s.Nodes.Count > 0 && !trial.carried.Contains(s.Span.Start) && Find(RootOf(s.Nodes[0]).Text) is { } v) relations.RemoveAll(r => r.A.Root == v || r.B.Root == v);
                foreach (var n in s.Nodes) Untried(n);
            }
            Untried(body);
            if (relations.Count == before) break;
        }
        relations.ForEach(r => flow.Learn(r.A, r.More, r.B));
    }

    /// <summary>Returns the range that <paramref name="term"/> can add to <paramref name="to"/> in steps of <paramref name="to"/>'s type.</summary>
    Range Added(Syntax term, Place to) {
        var e = Bind(term, to.Type);
        if (e.Type.Pir is not { } of || of.IsFloat || !(of.IsInt || of.IsFixed && to.Type.Pir!.IsFixed)) {
            return Range.Any;
        }
        if (to.Type.Pir!.IsInt || e.Range.IsEmpty) {
            return e.Range.IsEmpty ? Range.Exactly(0) : e.Range;
        }
        var exact = of.IsInt ? Formula.Whole(e) : Formula.Of(e);
        return exact.At(Fixed.Scale(to.Type.Pir.Kind));
    }

    /// <summary>Records an accumulator step during a trial pass and returns whether <paramref name="s"/> was handled.</summary>
    bool Follows(Syntax s) {
        if (following is null) {
            return false;
        }
        visited.Add(s.Span.Start);
        if (Steps(s) is not { } terms || Spot(s.Nodes[0]) is not { } v || !following.Contains(v)) {
            return false;
        }
        // The terms of one assignment are one step: a formula is exact until it is stored.
        flow.Add(v, Gain.Of(terms.Aggregate(Range.Exactly(0), (sum, t) => Range.Arith(t.Less ? Arith.Sub : Arith.Add, sum, Added(t.Term, v)))));
        flow.Forget(v, step: true);
        return true;
    }

    /// <summary>Computes per-iteration accumulator deltas using a quiet copy of this checker without prior accumulator bounds.</summary>
    Dictionary<string, Gain> Gains(Syntax body, Ty result, List<(Place Of, Range Start)> all, Syntax? condition = null) {
        if (following is not null) {
            return [];
        }
        if (loops == 0) {
            gains.Clear();
        }
        if (!gains.ContainsKey((chosen, body.Span.Start)) && all.Any(a => a.Start != a.Of.Type.Domain)) {
            var trial = Quiet(new Diagnostics());
            (trial.loops, trial.gains, trial.following) = (loops, gains, [.. all.Select(a => a.Of)]);
            trial.flow.Changed = [];
            if (condition is { } asked) {
                trial.Narrow(trial.Coerce(trial.Bind(asked, Ty.Bool), Ty.Bool, asked.Span), true);
            }
            trial.Loop(body, result, all, 0);
            foreach (var (v, _) in all.Where(a => Flow.Holds(trial.flow.Changed, a.Of))) {
                gains[(chosen, body.Span.Start)].Remove(KeyOf(v));
            }
            // Discard cached deltas if an error prevented the trial from visiting every assignment in the body.
            if (!Met(body)) {
                gains.Clear();
            }
            bool Met(Syntax s) => (s.Kind != SyntaxKind.Assign || trial.visited.Contains(s.Span.Start)) && s.Nodes.All(Met);
        }
        return gains.GetValueOrDefault((chosen, body.Span.Start)) ?? [];
    }

    /// <summary>Appends loop-pace context to diagnostics emitted since <paramref name="said"/> for accumulator <paramref name="v"/>.</summary>
    void Paced(Place v, string name, int said) {
        if (diagnostics.All.Count == said || !around.All.Any(a => a.Of == v)) {
            return;
        }
        if (around.Turns.Sign < 0) {
            diagnostics.Amend(said, m => m with { Note = "This block runs an unknown number of times.", Help = "Check the value first, as in `if n < most { n += 1 }`, or choose how to handle overflow with `sat(...)` or `wrap(...)`." });
        } else if (around.Turns.IsZero) {
            diagnostics.Amend(said, m => m with { Note = "This loop has no known number of turns.", Help = "Give the loop a `bound`, or choose how to handle overflow with `sat(...)` or `wrap(...)`." });
        } else if (gains.TryGetValue((chosen, around.Body), out var all) && all.TryGetValue(KeyOf(v), out var steps) && steps.All is var gain && BigInteger.Max(gain.High, -gain.Low) <= Range.Of(v.Type.Pir!).High) {
            string Spell(BigInteger n) => Bounds.Spell(v.Type.Pir!.Kind, n);
            var pace = gain.Low >= 0 ? $"grows by up to `{Spell(gain.High)}`" : gain.High <= 0 ? $"falls by up to `{Spell(-gain.Low)}`" : $"changes by `{Spell(gain.Low)}..={Spell(gain.High)}`";
            diagnostics.Amend(said, m => m with { Note = $"`{name}` {pace} in each of up to `{around.Turns}` turns of this loop. {m.Note}" });
        }
    }

    /// <summary>Updates each accumulator's range to account for at most <paramref name="turns"/> loop iterations.</summary>
    static void Reach(Flow at, List<(Place Of, Range Start)> all, Dictionary<string, Gain> gains, BigInteger turns) {
        foreach (var (v, start) in all) {
            if (gains.TryGetValue(KeyOf(v), out var gain) && !start.IsEmpty) at.Know(v, gain.Times(turns).From(start, v.Type.Pir!).Meet(v.Type.Domain));
        }
    }

    /// <summary>Applies post-loop accumulator ranges and propagates their total delta into any enclosing trial.</summary>
    void Reached(Syntax body, List<(Place Of, Range Start)> all, BigInteger turns) {
        var gained = gains.GetValueOrDefault((chosen, body.Span.Start)) ?? [];
        Reach(flow, all, gained, turns);
        foreach (var (v, _) in all.Where(a => following?.Contains(a.Of) == true)) flow.Add(v, gained.GetValueOrDefault(KeyOf(v), Gain.None).Times(turns));
    }

    /// <summary>Invalidates accumulator deltas for a loop with an unknown iteration count inside an enclosing trial.</summary>
    void Unfollowed(Syntax body, List<(Place Of, Range Start)> all) {
        if (following is not null) {
            gains.Remove((chosen, body.Span.Start));
            all.ForEach(a => flow.Add(a.Of, Gain.Of(Range.Any)));
        }
    }
}
