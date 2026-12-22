using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tracks a variable, lane or view length in a range proof. A null <see cref="Root"/> means zero.
/// </summary>
readonly record struct Term(Variable? Root, int Leaf, int Lane = -1);

/// <summary>Identifies a memory location by its base variable, leaf index, byte offset, and stride-scaled index terms.</summary>
readonly record struct Spot(Variable Root, int Leaf, BigInteger Past, Seq<(Term Of, int Stride)> By);

/// <summary>A sum of names, each times a number other than 0. Two are equal whatever the order in which they were written.</summary>
sealed class Sum(IReadOnlyDictionary<Term, BigInteger> names) : IEquatable<Sum> {
    public IReadOnlyDictionary<Term, BigInteger> Names { get; } = names;
    public static Sum Of(Term name) => new(new Dictionary<Term, BigInteger> { [name] = 1 });
    public static Sum Of(IEnumerable<(Term Of, BigInteger Times)> names) =>
        new(names.GroupBy(n => n.Of, n => n.Times).Select(g => (g.Key, Times: g.Aggregate(BigInteger.Add))).Where(n => !n.Times.IsZero).ToDictionary(n => n.Key, n => n.Times));
    IEnumerable<(Term, BigInteger)> Times(int by) => Names.Select(n => (n.Key, n.Value * by));
    public static Sum operator -(Sum a) => Of(a.Times(-1));
    public static Sum operator -(Sum a, Sum b) => Of(a.Times(1).Concat(b.Times(-1)));
    public bool Equals(Sum? other) => other is not null && Names.Count == other.Names.Count && Names.All(n => other.Names.TryGetValue(n.Key, out var times) && times == n.Value);
    public override bool Equals(object? other) => Equals(other as Sum);
    public override int GetHashCode() => Names.Aggregate(0, (sum, n) => sum + HashCode.Combine(n.Key, n.Value));
}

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
        // The first word of a long number stands for the whole.
        Ty.Plain { Type.IsWide: true } p => [p.Domain, .. p.Leaves.Skip(1).Select(Range.Of)],
        Ty.Plain p => [p.Domain],
        Ty.Maybe m => [.. LeafRanges(m.Of), new(0, 1)],
        Ty.Record r => r.Members.SelectMany(m => LeafRanges(m.Type)),
        _ => t.Leaves.Select(Range.Of),
    };

    /// <summary>Returns the full unrefined domain of a variable's leaf.</summary>
    static Range Unproved(Variable v, int leaf) => LeafRanges(v.Type).ElementAt(leaf);

    /// <summary>Records <c>a + k &lt;= b</c>, ignoring self-constraints.</summary>
    public void Learn(Term a, BigInteger k, Term b) {
        if (a != b) {
            facts[(a, b)] = facts.TryGetValue((a, b), out var known) ? BigInteger.Max(known, k) : k;
        }
    }

    /// <summary>Maps each tracked memory location to the symbolic variable holding its current value until a possible write invalidates it.</summary>
    Dictionary<Spot, Variable> places = [];

    /// <summary>What conditions say of a sum of names, each times a constant, such as <c>start + count - length</c>: the most that it can be, until one of the names may change.</summary>
    Dictionary<Sum, BigInteger> sums = [];

    public bool KnowsSums => sums.Count > 0;

    /// <summary>The range of a sum of names, from what conditions say of sums and pairs and from the ranges of the names.</summary>
    public Range Total(Sum of) => new(-Most(-of, MostSteps), Most(of, MostSteps));

    /// <summary>Records that a sum of names is at most <paramref name="most"/>.</summary>
    public void Know(Sum of, BigInteger most) => sums[of] = sums.TryGetValue(of, out var known) ? BigInteger.Min(known, most) : most;

    /// <summary>How many known relations are added up to bound one sum.</summary>
    const int MostSteps = 3;

    /// <summary>
    /// The most that a sum can be: what the ranges of its names say, or a relation that is known plus the most of what the sum has beside it. So of
    /// <c>a + b &lt;= n</c> and <c>n &lt;= m</c> follows that <c>a + b - m</c> is at most 0. Fourier and Motzkin's step, a few times over and only where it takes a name away.
    /// </summary>
    BigInteger Most(Sum of, int steps) {
        var most = BigInteger.Zero;
        foreach (var (name, times) in of.Names) {
            var range = RangeOf(name);
            if (range.IsEmpty) return Range.Any.Low;
            most += times * (times.Sign > 0 ? range.High : range.Low);
        }
        // `4 * i - 4 * n` is four times what `i - n` is.
        if (of.Names.Count > 1 && of.Names.Values.Aggregate(BigInteger.GreatestCommonDivisor) is { IsOne: false } by) {
            return BigInteger.Min(most, by * Most(Sum.Of(of.Names.Select(n => (n.Key, n.Value / by))), steps));
        }
        var pair = false;
        if (of.Names.Count == 2 && of.Names.Where(n => n.Value == 1).ToList() is [var more] && of.Names.Where(n => n.Value == -1).ToList() is [var less]) {
            var (known, apart) = Most(more.Key, less.Key);
            if (!known) return Range.Any.Low;
            (most, pair) = (BigInteger.Min(most, -apart), true);
        }
        if (steps == 0) return most;
        if (of.Names.Count > 1 && !pair) {
            // What is known of two of the names takes one of them away: of `i + 1 <= n` follows that `i - 2 * n` is at most -1 less one `n`.
            foreach (var (a, many) in of.Names.Where(n => n.Value.Sign > 0)) {
                foreach (var (b, few) in of.Names.Where(n => n.Value.Sign < 0)) {
                    var (known, apart) = Most(a, b);
                    if (!known) return Range.Any.Low;
                    var times = BigInteger.Min(many, -few);
                    if (apart > RangeOf(b).Low - RangeOf(a).High) most = BigInteger.Min(most, Most(Sum.Of(of.Names.Select(n => (n.Key, n.Key == a ? n.Value - times : n.Key == b ? n.Value + times : n.Value))), steps - 1) - times * apart);
                }
            }
        }
        void Beside(Sum known, BigInteger at, int left) {
            if (!known.Names.Any(n => of.Names.TryGetValue(n.Key, out var times) && times == n.Value)) return;
            var rest = of - known;
            if (rest.Names.Count <= left) most = BigInteger.Min(most, at + Most(rest, steps - 1));
        }
        foreach (var (known, at) in sums) Beside(known, at, of.Names.Count);
        // Between two names the pairs have said all above. Of another sum, a pair may put one name in the place of another once, and later only take one away.
        if (of.Names.Count > 1 && !pair) {
            foreach (var ((a, b), at) in facts) {
                if (a.Root is not null && b.Root is not null) Beside(Sum.Of(a) - Sum.Of(b), -at, steps == MostSteps ? of.Names.Count : of.Names.Count - 1);
            }
        }
        return most;
    }

    Range RangeOf(Term t) => ranges.TryGetValue((t.Root!, t.Leaf), out var r) ? r : Unproved(t.Root!, t.Leaf);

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
            if (by.Key is not { Root: { } root, Leaf: var leaf, Lane: < 0 }) return false;
            var index = ranges.TryGetValue((root, leaf), out var known) ? known : Unproved(root, leaf);
            between = Range.Arith(Arith.Add, between, Range.Arith(Arith.Mul, index, Range.Exactly(stride)));
        }
        return between.High + size <= 0 || between.Low >= other;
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

    /// <summary>Drops all places based on or indexed by <paramref name="v"/>. A leaf limits which facts are dropped.</summary>
    void Drop(Variable v, int? leaf = null) {
        Changed?.Add((v, leaf));
        End(p => p.Root == v || p.By.Any(b => b.Of.Root == v));
        if (tellings.Any(t => t.Key == v || Names(t.Value.Condition))) tellings = new(tellings.Where(t => t.Key != v && !Names(t.Value.Condition)));
        bool Names(Expr condition) => Escapes.Within(condition, e => e is Read or MemoryRead or Sampled && Checker.Named(e)?.Root == v);
        bool Is(Term t) => t.Root == v && (leaf is null || t.Leaf == leaf);
        foreach (var k in sums.Keys.Where(k => k.Names.Keys.Any(Is)).ToList()) {
            sums.Remove(k);
        }
        // What follows through the name outlives it: of `a <= v` and `v <= b` stays `a <= b`.
        var gone = facts.Where(f => Is(f.Key.A) || Is(f.Key.B)).ToList();
        foreach (var k in gone) facts.Remove(k.Key);
        foreach (var under in gone.Where(f => f.Key.A.Root is not null && !Is(f.Key.A))) {
            foreach (var over in gone.Where(f => f.Key.A == under.Key.B && f.Key.B.Root is not null && !Is(f.Key.B))) Learn(under.Key.A, under.Value + over.Value, over.Key.B);
        }
    }

    /// <summary>A name gets another value that is not less, or not more, than the one that it had: what lay below it, or above it, still does.</summary>
    public void Become(Place p, Range now, Term? name, bool grows, bool shrinks) {
        var kept = facts.Where(f => grows && f.Key.B == name || shrinks && f.Key.A == name).ToList();
        Become(p, now);
        foreach (var (k, more) in kept) Learn(k.A, more, k.B);
    }

    /// <summary>A number is added to a name: what is known of it beside others moves along, as `a + 1 &lt;= b` of `a &lt;= b` after `b += 1`.</summary>
    public void Move(Place p, Term name, BigInteger by, Range now) {
        var (pairs, whole) = (facts.Where(f => f.Key.A == name || f.Key.B == name).ToList(), sums.Where(s => s.Key.Names.ContainsKey(name)).ToList());
        Become(p, now);
        foreach (var (k, more) in pairs) Learn(k.A, more + (k.B == name ? by : -by), k.B);
        foreach (var (k, most) in whole) Know(k, most + k.Names[name] * by);
    }

    /// <summary>The name that a spot in memory has now, or null where nothing follows it.</summary>
    public Variable? Held(Spot s, Ty type) => places.TryGetValue(s, out var known) && known.Type == type ? known : null;

    /// <summary>The most names of a sum that <see cref="Shifted"/> makes.</summary>
    const int MostShifted = 5;

    /// <summary>
    /// A name takes exactly what a name was, plus other names and a number: <c>vault = vault - pay</c>, or the value that follows <c>own.vault</c> in memory.
    /// What is known of sums and pairs with the old value is then known with the new one in its place: of <c>vault + escrow &lt;= 9</c> follows
    /// <c>vault + pay + escrow &lt;= 9</c>, and a second write of <c>escrow = escrow + pay</c> gives the first sum back. Gives what follows, for the caller
    /// to <see cref="Know"/> once the write itself is told, which forgets the old value where both go by one name.
    /// </summary>
    /// <param name="rest">The other names of the new value, each times a number. None of them is the name itself.</param>
    public List<(Sum Of, BigInteger Most)> Shifted(Term old, Term now, IReadOnlyList<(Term Of, BigInteger Times)> rest, BigInteger plus) {
        var made = new List<(Sum, BigInteger)>();
        void Take(Sum known, BigInteger most) {
            if (!known.Names.TryGetValue(old, out var times)) return;
            // times * old + others <= most, and old is now less the rest and the number.
            var moved = Sum.Of(known.Names.Where(n => n.Key != old).Select(n => (n.Key, n.Value)).Append((now, times)).Concat(rest.Select(r => (r.Of, -times * r.Times))));
            if (moved.Names.Count is > 0 and <= MostShifted) made.Add((moved, most + times * plus));
        }
        foreach (var (known, most) in sums) Take(known, most);
        foreach (var ((a, b), k) in facts) {
            if (a.Root is not null && b.Root is not null && (a == old || b == old)) Take(Sum.Of(a) - Sum.Of(b), -k);
        }
        return made;
    }

    /// <summary>
    /// Returns whether the constraints prove <c>a + k &lt;= b</c>.
    /// </summary>
    /// <remarks>
    /// Bellman-Ford relaxes edges for up to n + 2 rounds for n nonzero terms plus the zero vertex.
    /// An improvement in the last round implies a contradiction, so every query holds.
    /// </remarks>
    public bool Proves(Term a, BigInteger k, Term b) => Most(a, b) is var (known, most) && (!known || most >= k);

    /// <summary>Whether something is known of the two by way of other names, and not by their ranges alone.</summary>
    bool Follows(Term a, Term b, out BigInteger most) {
        most = 0;
        return a.Root is not null && b.Root is not null && facts.Keys.Any(f => f.A == a) && facts.Keys.Any(f => f.B == b) && Between(a, b) is { } known && (most = known) == known;
    }

    /// <summary>The names that relations are known of.</summary>
    public IEnumerable<Term> Related => facts.Keys.SelectMany(f => new[] { f.A, f.B }).Where(t => t.Root is not null).Distinct();
    /// <summary>The largest <c>k</c> for which <c>a + k &lt;= b</c> is known.</summary>
    public BigInteger? Between(Term a, Term b) => Most(a, b) is (true, var most) ? most : null;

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
            var range = RangeOf(t);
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
