using System.Numerics;

namespace Puck.Compiler;

/// <summary>
/// A u64 that code has a name for: a variable, or the length of one that is a view; or, where <see cref="Leaf"/> is below zero, so many times a
/// variable, as a loop over blocks counts. Without a variable it is nothing, which is zero.
/// </summary>
readonly record struct Term(Variable? Root, int Leaf);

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

    /// <summary>Drops what was known of one number, or of all that a variable holds, which are others now.</summary>
    void Drop(Variable v, int? leaf = null) {
        bool Is(Term t) => t.Root == v && (leaf is null || t.Leaf == leaf || t.Leaf < 0);
        foreach (var k in facts.Keys.Where(k => Is(k.A) || Is(k.B)).ToList()) {
            facts.Remove(k);
        }
    }

    /// <summary>
    /// Whether the facts prove <c>a + k &lt;= b</c>: some chain from a to b adds up to k (Bellman and Ford's search, which ends after as many rounds as there are
    /// names). Where a round more would still better a sum, the facts contradict each other: no run comes here, and all holds.
    /// </summary>
    public bool Proves(Term a, BigInteger k, Term b) {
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
                return best.TryGetValue(b, out var most) && most >= k;
            }
        }
        return true;
    }
}
