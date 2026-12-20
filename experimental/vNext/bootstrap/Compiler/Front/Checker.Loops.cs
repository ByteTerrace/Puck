using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// An accumulator is a number that a loop body changes only by adding to it and taking from it. After k turns it
// lies within k times the most that one turn can add, so a loop with a known limit gives it a range.
sealed partial class Flow {
    /// <summary>What each accumulator has gained since the top of the body in a trial; one that is missing has gained nothing.</summary>
    public IReadOnlyDictionary<Variable, Range> Gains { get; set; } = None;
    public static readonly IReadOnlyDictionary<Variable, Range> None = new Dictionary<Variable, Range>();

    /// <summary>In a trial, every variable that the current loop body changes in another way than by a step that the trial follows.</summary>
    public HashSet<Variable>? Changed { get; set; }

    static Range Gained(IReadOnlyDictionary<Variable, Range> gains, Variable v) => gains.TryGetValue(v, out var gain) ? gain : Range.Exactly(0);

    public void Gain(Variable v, Range step) =>
        Gains = new Dictionary<Variable, Range>(Gains) { [v] = Range.Arith(Arith.Add, Gained(Gains, v), step) };

    /// <summary>Returns the gains on two paths that meet.</summary>
    public static IReadOnlyDictionary<Variable, Range> Either(IReadOnlyDictionary<Variable, Range> a, IReadOnlyDictionary<Variable, Range> b) =>
        a.Count + b.Count == 0 ? a : a.Keys.Union(b.Keys).ToDictionary(v => v, v => Gained(a, v).Join(Gained(b, v)));
}

public sealed partial class Checker {
    /// <summary>The accumulators that a trial follows; null outside one.</summary>
    HashSet<Variable>? following;
    /// <summary>In a trial, the gains of the current loop's turns that have ended so far.</summary>
    IReadOnlyDictionary<Variable, Range> turn = Flow.None;
    /// <summary>The innermost loop: where its body starts, its accumulators, and the most turns it can take, or zero if that is not known.</summary>
    (int Body, IEnumerable<(Variable Of, Range Start)> All, BigInteger Turns) around = (0, [], 0);
    /// <summary>The assignments that a trial has come to.</summary>
    readonly HashSet<int> visited = [];
    /// <summary>What one turn adds to each accumulator, by name, for the loop bodies tried since the outermost loop began.</summary>
    Dictionary<(Chosen? For, int Body), Dictionary<string, Range>> gains = [];

    /// <summary>Returns the terms that <c>n = n + a - b</c> adds to <c>n</c> and takes from it, or null for a statement of another form.</summary>
    static List<(Syntax Term, bool Less)>? Steps(Syntax s) {
        if (s.Kind != SyntaxKind.Assign || s.Nodes.Count != 2 || s.Nodes[0].Kind != SyntaxKind.Name) {
            return null;
        }
        var (name, rest, terms) = (s.Nodes[0].Text, s.Nodes[1], new List<(Syntax Term, bool Less)>());
        while (rest is { Kind: SyntaxKind.Binary, Nodes.Count: 2, Operator.Kind: TokenKind.Plus or TokenKind.Minus }) {
            terms.Add((rest.Nodes[1], rest.Operator!.Value.Kind == TokenKind.Minus));
            rest = rest.Nodes[0];
        }
        terms.Add((rest, false));
        var own = terms.FindIndex(t => !t.Less && t.Term.Kind == SyntaxKind.Name && t.Term.Text == name);
        if (own < 0) {
            return null;
        }
        terms.RemoveAt(own);
        return terms.Any(t => Names(t.Term, name)) ? null : terms;
        static bool Names(Syntax s, string name) => s.Kind == SyntaxKind.Name && s.Text == name || s.Nodes.Any(n => Names(n, name));
    }

    /// <summary>
    /// Returns the accumulators of a loop and the range of each before it. A variable is none if the text assigns it in another form or, for a state field, gives
    /// <c>&amp;state</c> to a call anywhere. The trial strikes off whatever else changes: it can stop at an error before it comes to a call, and the text cannot name every way.
    /// </summary>
    List<(Variable Of, Range Start)> Accumulators(Syntax body, Syntax? condition = null) {
        var (found, others, given) = (new HashSet<Variable>(), new HashSet<Variable>(), false);
        void Look(Syntax s) {
            if (s.Kind == SyntaxKind.Assign && s.Nodes.Count > 0 && Find(RootOf(s.Nodes[0]).Text) is { } v) {
                (Steps(s) is not null && v.Type is Ty.Plain { Pir: { IsFloat: false } and ({ IsInt: true } or { IsFixed: true }) } ? found : others).Add(v);
            }
            given |= IsOwnState(s);
            foreach (var n in s.Nodes) {
                Look(n);
            }
        }
        Look(body);
        if (condition is { } asked) {
            Look(asked);
        }
        return [.. found.Where(v => !others.Contains(v) && !(given && v.Kind == VariableKind.State)).Select(v => (v, flow.Of(Whole(v))))];
    }

    /// <summary>Returns the range of what <paramref name="term"/> can add to <paramref name="to"/>, in whole steps of its type. Rounding a sum can move it to the next step either way.</summary>
    Range Added(Syntax term, Variable to) {
        var e = Bind(term, to.Type);
        if (e.Type.Pir is not { } of || of.IsFloat || !(of.IsInt || of.IsFixed && to.Type.Pir!.IsFixed)) {
            return Range.Any;
        }
        if (to.Type.Pir!.IsInt || e.Range.IsEmpty) {
            return e.Range.IsEmpty ? Range.Exactly(0) : e.Range;
        }
        var exact = of.IsInt ? Formula.Whole(e) : Formula.Of(e);
        var step = exact.To(Fixed.Scale(to.Type.Pir.Kind));
        return new(step.Floor(exact.Bounds.Low), -step.Floor(-exact.Bounds.High));
    }

    /// <summary>In a trial, records what an assignment adds to an accumulator and returns true.</summary>
    bool Follows(Syntax s) {
        if (following is null) {
            return false;
        }
        visited.Add(s.Span.Start);
        if (Steps(s) is not { } terms || Find(s.Nodes[0].Text) is not { } v || !following.Contains(v)) {
            return false;
        }
        foreach (var (term, less) in terms) {
            var added = Added(term, v);
            flow.Gain(v, less ? Range.Arith(Arith.Sub, Range.Exactly(0), added) : added);
        }
        flow.Forget(v, step: true);
        return true;
    }

    /// <summary>Returns what one turn of a loop adds to its accumulators. The first call goes through the body in a copy of this checker, which knows nothing of them.</summary>
    Dictionary<string, Range> Gains(Syntax body, Ty result, List<(Variable Of, Range Start)> all, Syntax? condition = null) {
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
            foreach (var v in trial.flow.Changed) {
                gains[(chosen, body.Span.Start)].Remove(v.Name);
            }
            // What the trial has not come to, after an error that only a trial finds, could have added anything.
            if (!Met(body)) {
                gains.Clear();
            }
            bool Met(Syntax s) => (s.Kind != SyntaxKind.Assign || trial.visited.Contains(s.Span.Start)) && s.Nodes.All(Met);
        }
        return gains.GetValueOrDefault((chosen, body.Span.Start)) ?? [];
    }

    /// <summary>Adds to the refusals of an assignment since <paramref name="said"/> how far the loop around it can take <paramref name="v"/>.</summary>
    void Paced(Variable v, int said) {
        if (diagnostics.All.Count == said || !around.All.Any(a => a.Of == v)) {
            return;
        }
        if (around.Turns.IsZero) {
            diagnostics.Amend(said, m => m with { Note = "This loop has no known number of turns.", Help = "Give the loop a `bound`, or choose how to handle overflow with `sat(...)` or `wrap(...)`." });
        } else if (gains.TryGetValue((chosen, around.Body), out var all) && all.TryGetValue(v.Name, out var gain) && BigInteger.Max(gain.High, -gain.Low) <= Range.Of(v.Type.Pir!).High) {
            string Spell(BigInteger n) => Bounds.Spell(v.Type.Pir!.Kind, n);
            var pace = gain.Low >= 0 ? $"grows by up to `{Spell(gain.High)}`" : gain.High <= 0 ? $"falls by up to `{Spell(-gain.Low)}`" : $"changes by `{Spell(gain.Low)}..={Spell(gain.High)}`";
            diagnostics.Amend(said, m => m with { Note = $"`{v.Name}` {pace} in each of up to `{around.Turns}` turns of this loop. {m.Note}" });
        }
    }

    /// <summary>Gives each accumulator the range that it can have reached after at most <paramref name="turns"/> turns.</summary>
    static void Reach(Flow at, List<(Variable Of, Range Start)> all, Dictionary<string, Range> gains, BigInteger turns) {
        foreach (var (v, start) in all) {
            if (gains.TryGetValue(v.Name, out var gain) && !start.IsEmpty) {
                at.Know(Whole(v), new Range(start.Low + turns * BigInteger.Min(0, gain.Low), start.High + turns * BigInteger.Max(0, gain.High)).Meet(v.Type.Domain));
            }
        }
    }

    /// <summary>After a loop, gives its accumulators their range, and adds what it can have added to what the trial around it follows.</summary>
    void Reached(Syntax body, List<(Variable Of, Range Start)> all, BigInteger turns) {
        var gained = gains.GetValueOrDefault((chosen, body.Span.Start)) ?? [];
        Reach(flow, all, gained, turns);
        foreach (var (v, _) in all.Where(a => following?.Contains(a.Of) == true)) {
            var gain = gained.GetValueOrDefault(v.Name, Range.Exactly(0));
            flow.Gain(v, new(turns * BigInteger.Min(0, gain.Low), turns * BigInteger.Max(0, gain.High)));
        }
    }

    /// <summary>After a loop with no known number of turns, lets it have added anything to what the trial around it follows.</summary>
    void Unfollowed(Syntax body, List<(Variable Of, Range Start)> all) {
        if (following is not null) {
            gains.Remove((chosen, body.Span.Start));
            all.ForEach(a => flow.Gain(a.Of, Range.Any));
        }
    }
}
