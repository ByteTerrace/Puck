using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tracks a variable, lane, view length or multiple of a variable in a range proof.
/// A negative <see cref="Leaf"/> encodes the negated multiplier on leaf zero. A null <see cref="Root"/> means zero.
/// </summary>
readonly record struct Term(Variable? Root, int Leaf, int Lane = -1);

/// <summary>Identifies a memory location by its base variable, leaf index, byte offset, and stride-scaled index terms.</summary>
readonly record struct Spot(Variable Root, int Leaf, BigInteger Past, Seq<(Term Of, int Stride)> By);

/// <summary>
/// Tracks difference constraints <c>a + k &lt;= b</c> with exact integer offsets <c>k</c>.
/// </summary>
/// <remarks>
/// Uses the π-node inequality graph of Bodík, Gupta and Sarkar (ABCD, PLDI 2000).
/// A chain of inequalities and range bounds proves the sum of its offsets.
/// </remarks>
sealed partial class Flow {
    readonly Dictionary<(Term A, Term B), BigInteger> facts = [];

    static IEnumerable<Range> LeafRanges(Ty t) => t switch {
        Ty.View { Count: null } v => [Range.Of(Pir.PType.Ptr), v.Lengths],
        Ty.Plain p => [p.Domain],
        Ty.Maybe m => [.. LeafRanges(m.Of), new(0, 1)],
        Ty.Record r => r.Members.SelectMany(m => LeafRanges(m.Type)),
        _ => t.Leaves.Select(Range.Of),
    };

    /// <summary>Returns the full unrefined domain of a variable's leaf.</summary>
    static Range Unproved(Variable v, int leaf) => LeafRanges(v.Type).ElementAt(leaf);

    /// <summary>Records <c>a + k &lt;= b</c>, ignoring self-constraints and constraints between a variable and a multiple of itself.</summary>
    public void Learn(Term a, BigInteger k, Term b) {
        if (a != b && !(a.Root == b.Root && (a.Leaf < 0 || b.Leaf < 0))) {
            facts[(a, b)] = facts.TryGetValue((a, b), out var known) ? BigInteger.Max(known, k) : k;
        }
    }

    /// <summary>Maps each tracked memory location to the symbolic variable holding its current value until a possible write invalidates it.</summary>
    Dictionary<Spot, Variable> places = [];

    /// <summary>What conditions say of a sum of names, each times a constant, such as <c>y * 16 + x</c>, until one of the names may change.</summary>
    Dictionary<Seq<(Term Of, BigInteger Times)>, Range> sums = [];

    public bool KnowsSums => sums.Count > 0;
    public Range? Sum(Seq<(Term Of, BigInteger Times)> names) {
        Range? known = sums.TryGetValue(names, out var said) ? said : null;
        if (names is not [var (x, times), var (y, same)] || x == y || times != same || !BigInteger.Abs(times).IsOne) return known;
        // Of `x + z` at most 4 and `y <= z` follows `x + y` at most 4.
        var both = known is { } own && times.Sign < 0 ? new Range(-own.High, -own.Low) : known ?? Range.Any;
        foreach (var (of, range) in sums) {
            if (of is not [var (a, one), var (b, two)] || !one.IsOne || !two.IsOne) continue;
            foreach (var (shared, rest, other) in new[] { (a, b, y), (b, a, y), (a, b, x), (b, a, x) }) {
                if (shared != (other == y ? x : y)) continue;
                both = rest == other ? both.Meet(range) : Apart(other, rest) is { IsEmpty: false } apart
                    ? both.Meet(new(range.Low + apart.Low, range.High + apart.High)) : both;
            }
        }
        return both == Range.Any ? known : times.Sign > 0 ? both : new(-both.High, -both.Low);
    }
    public void Know(Seq<(Term Of, BigInteger Times)> names, Range r) => sums[names] = sums.TryGetValue(names, out var known) ? known.Meet(r) : r;

    static BigInteger SizeOf(Ty t) => Measure.Of(t.InMemory(), LayoutRule.State).Size;

    public Variable In(Spot s, Ty type) => places.TryGetValue(s, out var known) && known.Type == type ? known : places[s] = new Variable("place", type, VariableKind.Place, default);

    /// <summary>Invalidates tracked memory locations that may alias the write at <paramref name="at"/>, or all locations if the target is unknown.</summary>
    public void Wrote(Spot? at = null, Ty? type = null) => End(p => at is not { } s || type is null || !Apart(p, SizeOf(places[p].Type), s, SizeOf(type)));

    /// <summary>
    /// Whether two spots share no byte: in different state fields, or behind one base where the ranges of the indices that they do not have in common
    /// keep them apart, as those of <c>own.pending</c> and <c>own.tiles[i]</c>.
    /// </summary>
    bool Apart(Spot a, BigInteger size, Spot b, BigInteger other) {
        if (a.Root != b.Root) return a.Root.Kind == VariableKind.State && b.Root.Kind == VariableKind.State;
        if (a.Leaf != b.Leaf) return false;
        var between = Range.Exactly(a.Past - b.Past);
        foreach (var by in a.By.Concat(b.By.Select(x => (x.Of, Stride: -x.Stride))).GroupBy(x => x.Of, x => (BigInteger)x.Stride)) {
            var stride = by.Aggregate(BigInteger.Add);
            if (stride.IsZero) continue;
            if (by.Key is not { Root: { } root, Leaf: >= 0 and var leaf, Lane: < 0 }) return false;
            var index = ranges.TryGetValue((root, leaf), out var known) ? known : Unproved(root, leaf);
            between = Range.Arith(Arith.Add, between, Range.Arith(Arith.Mul, index, Range.Exactly(stride)));
        }
        return (Plants.Has(Plants.WriteShort) ? between.Low : between.High) + size <= 0 || between.Low >= other;
    }

    public void End(Func<Spot, bool> which) {
        foreach (var p in places.Keys.Where(which).ToList()) {
            places.Remove(p);
        }
    }

    /// <summary>Adopts the tracked memory locations from a branch that may or may not have executed.</summary>
    public Flow Past(Flow arm) {
        places = arm.places;
        return this;
    }

    /// <summary>Drops all places based on or indexed by <paramref name="v"/>. A leaf limits which facts are dropped, except for multiples.</summary>
    void Drop(Variable v, int? leaf = null) {
        Changed?.Add((v, leaf));
        End(p => p.Root == v || p.By.Any(b => b.Of.Root == v));
        bool Is(Term t) => t.Root == v && (leaf is null || t.Leaf == leaf || t.Leaf < 0);
        foreach (var k in sums.Keys.Where(k => k.Any(n => Is(n.Of))).ToList()) {
            sums.Remove(k);
        }
        foreach (var k in facts.Keys.Where(k => Is(k.A) || Is(k.B)).ToList()) {
            facts.Remove(k);
        }
    }

    /// <summary>
    /// Returns whether the constraints prove <c>a + k &lt;= b</c>.
    /// </summary>
    /// <remarks>
    /// Bellman-Ford relaxes edges for up to n + 2 rounds for n nonzero terms plus the zero vertex.
    /// An improvement in the last round implies a contradiction, so every query holds.
    /// </remarks>
    public bool Proves(Term a, BigInteger k, Term b) => Most(a, b) is var (known, most) && (!known || most >= k);

    /// <summary>Returns the proved range of <c>a - b</c> from difference constraints, or null for equal terms or a term absent from the graph.</summary>
    public Range? Apart(Term a, Term b) {
        if (a == b || !facts.Keys.Any(f => f.A == a || f.B == a) || !facts.Keys.Any(f => f.A == b || f.B == b)) {
            return null;
        }
        var ((one, low), (two, high)) = (Most(b, a), Most(a, b));
        return one && two ? new Range(low, -high) : Range.Nothing;
    }

    /// <summary>Returns the largest proved <c>k</c> such that <c>a + k &lt;= b</c>, or <c>Known = false</c> if the constraints contradict.</summary>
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
