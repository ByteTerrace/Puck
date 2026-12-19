using System.Numerics;

namespace Puck.Compiler;

/// <summary>A whole number that code has a name for, some times over: a variable, or the length of one that is a view.</summary>
readonly record struct Term(Variable Root, int Leaf, BigInteger Times) {
    public bool Is(Term o) => Root == o.Root && Leaf == o.Leaf;
}

/// <summary>
/// What is known of two names together: <c>a + k &lt;= b</c>, with <c>k</c> exact (Bodík, Gupta and Sarkar's ABCD, PLDI 2000: the π-nodes' inequality
/// graph). A question is answered by a chain of these, and the ranges are facts against zero. There is no solver, so every compiler answers alike.
/// </summary>
sealed partial class Flow {
    readonly Dictionary<(Term A, Term B), BigInteger> facts = [];
    /// <summary>The facts by the name they begin with, made when one is asked and gone when one changes.</summary>
    Dictionary<(Variable, int), List<(Term A, Term B, BigInteger By)>>? leading;

    Range Of(Term t) => ranges.TryGetValue((t.Root, t.Leaf), out var r) ? r : Unproved(t.Root, t.Leaf);

    /// <summary>What a name may be where nothing is proved of it.</summary>
    static Range Unproved(Variable v, int leaf) => v.Type is Ty.View { Count: null } view && leaf == 1 ? view.Lengths : Range.Of(v.Type.Leaves.ElementAt(leaf));

    /// <summary>Learns that <c>a + k &lt;= b</c>, where either may be nothing, which is zero; and what that says of the range of each.</summary>
    public void Learn(Term? a, BigInteger k, Term? b) {
        if (a is { } x && b is { } y) {
            if (x.Is(y)) {
                return;
            }
            leading = null;
            facts[(x, y)] = facts.TryGetValue((x, y), out var known) ? BigInteger.Max(known, k) : k;
            Narrow(x, high: (Of(y).High * y.Times) - k);
            Narrow(y, low: (Of(x).Low * x.Times) + k);
        } else if (a is { } only) {
            Narrow(only, high: -k);
        } else if (b is { } sole) {
            Narrow(sole, low: k);
        }
    }

    void Narrow(Term t, BigInteger? low = null, BigInteger? high = null) {
        var r = Of(t);
        var now = r.Meet(new(low is { } l ? Ceiling(l, t.Times) : r.Low, high is { } h ? Floor(h, t.Times) : r.High));
        if (!now.IsEmpty) {
            ranges[(t.Root, t.Leaf)] = now;
        }
    }

    static BigInteger Floor(BigInteger a, BigInteger b) => BigInteger.DivRem(a, b, out var left) is var q && left.Sign < 0 ? q - 1 : q;
    static BigInteger Ceiling(BigInteger a, BigInteger b) => -Floor(-a, b);

    /// <summary>Drops what was known of one number, which is another now.</summary>
    void Drop(Variable v, int? leaf = null) {
        foreach (var k in facts.Keys.Where(k => (k.A.Root == v && (leaf is null || k.A.Leaf == leaf)) || (k.B.Root == v && (leaf is null || k.B.Leaf == leaf))).ToList()) {
            facts.Remove(k);
            leading = null;
        }
    }

    /// <summary>
    /// Whether the facts prove <c>a + k &lt;= b</c>: some chain from a to b adds up to k. It takes as many rounds as there are names. Where a round more would
    /// still better a sum, they go round in a circle that adds up to more than nothing: no run comes here, and nothing is proved.
    /// </summary>
    public bool Proves(Term? a, BigInteger k, Term? b) {
        // The sum so far, by name; nothing, which is zero, stands for itself.
        var best = new Dictionary<Term, BigInteger>();
        BigInteger? zero = null;
        if (a is { } from) {
            best[from] = 0;
        } else {
            zero = 0;
        }
        leading ??= facts.GroupBy(f => (f.Key.A.Root, f.Key.A.Leaf)).ToDictionary(g => g.Key, g => g.Select(f => (f.Key.A, f.Key.B, f.Value)).ToList());
        var names = facts.Keys.SelectMany(f => new[] { f.A, f.B }).Concat(b is { } goal ? [goal] : Array.Empty<Term>()).Distinct().ToList();
        // A name is taken no more times over than some fact or the question takes one: or a circle of facts would take it ever more.
        var most = names.Append(a ?? new Term(null!, 0, 1)).Max(t => t.Times);
        for (var round = 0; round <= names.Count + 2; round++) {
            var (bettered, found) = (false, false);
            void Reach(Term t, BigInteger sum) {
                if (t.Times > most) {
                    return;
                }
                if (!best.TryGetValue(t, out var had)) {
                    (best[t], found) = (sum, true);
                } else if (sum > had) {
                    (best[t], bettered) = (sum, true);
                }
            }
            foreach (var (t, sum) in best.ToList()) {
                foreach (var (x, y, by) in leading.TryGetValue((t.Root, t.Leaf), out var some) ? some : []) {
                    if ((t.Times % x.Times).IsZero && t.Times / x.Times is var times) {
                        Reach(y with { Times = y.Times * times }, sum + (by * times));
                    }
                }
                if (Of(t) is var range && sum - (range.High * t.Times) is var down && (zero is null || down > zero)) {
                    (zero, bettered) = (down, bettered || zero is not null);
                    found = true;
                }
            }
            if (zero is { } ground) {
                foreach (var t in names) {
                    Reach(t, ground + (Of(t).Low * t.Times));
                }
            }
            if (!bettered && !found) {
                return b is { } to ? best.TryGetValue(to, out var sum) && sum >= k : zero is { } least && least >= k;
            }
        }
        return false;
    }
}
