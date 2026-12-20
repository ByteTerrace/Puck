using System.Numerics;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// A u64 that code has a name for: a variable, or the length of one that is a view; or, where <see cref="Leaf"/> is below zero, so many times a
/// variable, as a loop over blocks counts. Without a variable it is nothing, which is zero.
/// </summary>
readonly record struct Term(Variable? Root, int Leaf, int Lane = -1);

/// <summary>A place in memory as it is written: the name that it is reached by, so many bytes past it, and an index by a name with the size of its elements.</summary>
readonly record struct Spot(Variable Root, int Leaf, BigInteger Past, Seq<(Term Of, int Stride)> By);

/// <summary>
/// What is known of two names together, and of one and a constant: <c>a + k &lt;= b</c>, with <c>k</c> exact (Bodík, Gupta and Sarkar's ABCD, PLDI 2000: the
/// π-nodes' inequality graph). A question is answered by a chain of these and of the ranges. There is no solver, so every compiler answers alike.
/// </summary>
sealed partial class Flow {
    readonly Dictionary<(Term A, Term B), BigInteger> facts = [];

    static IEnumerable<Range> LeafRanges(Ty t) => t switch {
        Ty.View { Count: null } v => [Range.Of(Pir.PType.Ptr), v.Lengths],
        Ty.Plain p => [p.Domain],
        Ty.Maybe m => [.. LeafRanges(m.Of), new(0, 1)],
        Ty.Record r => r.Members.SelectMany(m => LeafRanges(m.Type)),
        _ => t.Leaves.Select(Range.Of),
    };

    /// <summary>What a name may be where nothing is proved of it.</summary>
    static Range Unproved(Variable v, int leaf) => LeafRanges(v.Type).ElementAt(leaf);

    /// <summary>Learns that <c>a + k &lt;= b</c>. Of a name and itself, or so many times itself, it would say nothing, or be of the name's last value.</summary>
    public void Learn(Term a, BigInteger k, Term b) {
        if (a != b && !(a.Root == b.Root && (a.Leaf < 0 || b.Leaf < 0))) {
            facts[(a, b)] = facts.TryGetValue((a, b), out var known) ? BigInteger.Max(known, k) : k;
        }
    }

    /// <summary>The name that stands for what a place in memory holds, from where it was read or written until something may write it: what is proved, is proved of that name.</summary>
    Dictionary<Spot, Variable> places = [];

    static BigInteger SizeOf(Ty t) => Measure.Of(t.InMemory(), LayoutRule.State).Size;

    public Variable In(Spot s, Ty type) => places.TryGetValue(s, out var known) && known.Type == type ? known : places[s] = new Variable("place", type, VariableKind.Place, default);

    /// <summary>A write: every place ends that is not surely another one; all do where nobody can say which is written.</summary>
    public void Wrote(Spot? at = null, Ty? type = null) => End(p => at is not { } s || type is null || !(p.Root != s.Root && p.Root.Kind == VariableKind.State && s.Root.Kind == VariableKind.State
        || p.Root == s.Root && p.Leaf == s.Leaf && p.By == s.By && (p.Past + SizeOf(places[p].Type) <= s.Past || s.Past + SizeOf(type) <= p.Past)));

    public void End(Func<Spot, bool> which) {
        foreach (var p in places.Keys.Where(which).ToList()) {
            places.Remove(p);
        }
    }

    /// <summary>What is known here, where an arm ran or did not: a place that it may have written has ended.</summary>
    public Flow Past(Flow arm) {
        places = arm.places;
        return this;
    }

    /// <summary>Drops what was known of one number, or of all that a variable holds, which are others now.</summary>
    void Drop(Variable v, int? leaf = null) {
        End(p => p.Root == v || p.By.Any(b => b.Of.Root == v));
        bool Is(Term t) => t.Root == v && (leaf is null || t.Leaf == leaf || t.Leaf < 0);
        foreach (var k in facts.Keys.Where(k => Is(k.A) || Is(k.B)).ToList()) {
            facts.Remove(k);
        }
    }

    /// <summary>
    /// Whether the facts prove <c>a + k &lt;= b</c>: some chain from a to b adds up to k (Bellman and Ford's search, which ends after as many rounds as there are
    /// names). Where a round more would still better a sum, the facts contradict each other: no run comes here, and all holds.
    /// </summary>
    public bool Proves(Term a, BigInteger k, Term b) => Most(a, b) is var (known, most) && (!known || most >= k);

    /// <summary>Where one number less another lies by what is known of the two together, or null where nothing is.</summary>
    public Range? Apart(Term a, Term b) {
        if (a == b || !facts.Keys.Any(f => f.A == a || f.B == a) || !facts.Keys.Any(f => f.A == b || f.B == b)) {
            return null;
        }
        var ((one, low), (two, high)) = (Most(b, a), Most(a, b));
        return one && two ? new Range(low, -high) : Range.Nothing;
    }

    /// <summary>The greatest k for which <c>a + k &lt;= b</c>; or false, where the facts contradict each other.</summary>
    (bool Known, BigInteger Most) Most(Term a, Term b) {
        var best = new Dictionary<Term, BigInteger> { [a] = 0 };
        var names = facts.Keys.SelectMany(f => new[] { f.A, f.B }).Append(a).Append(b).Where(t => t.Root is not null).Distinct().ToList();
        var steps = facts.Select(f => (f.Key.A, f.Key.B, f.Value)).ToList();
        foreach (var t in names) {
            var (leaf, times) = t.Leaf < 0 ? (0, -t.Leaf) : (t.Leaf, 1);
            var one = ranges.TryGetValue((t.Root!, leaf), out var r) ? r : Unproved(t.Root!, leaf);
            var range = new Range(one.Low * times, one.High * times);
            steps.Add((default, t, range.Low));
            steps.Add((t, default, -range.High));
        }
        for (var round = 0; round <= names.Count + 1; round++) {
            var bettered = false;
            foreach (var (from, to, by) in steps) {
                if (best.TryGetValue(from, out var sum) && (!best.TryGetValue(to, out var had) || sum + by > had)) {
                    (best[to], bettered) = (sum + by, true);
                }
            }
            if (!bettered) {
                return (true, best[b]);
            }
        }
        return (false, 0);
    }
}
