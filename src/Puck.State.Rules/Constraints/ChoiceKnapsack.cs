using Puck.Maths;
using System.Numerics;

namespace Puck.State.Rules;

/// <summary>Exact multiple-choice knapsack with fixed eligibility and a bounded shared capacity.</summary>
internal sealed class ChoiceKnapsack(int[][] weights, int[][] values, ulong[] domains) {
    internal const int MaxCapacity = 1024;
    private const long Impossible = long.MinValue;
    private readonly int m_candidates = domains.Sum(static domain => BitOperations.PopCount(domain));

    internal int FillWork(int capacity) => (capacity + 1) * m_candidates;
    /// <summary>The scratch length <see cref="Solve"/> needs: a table of best values, then a table of how many choices
    /// reach each, both indexed by group and remaining capacity.</summary>
    internal int TableLength(int capacity) => 2 * (domains.Length + 1) * (capacity + 1);

    /// <summary>Fills the table of best values and of how many choices reach each (the best value is the max-plus
    /// semiring, the count its tie-count pairing), then reads one optimal choice back.</summary>
    /// <param name="capacity">The shared capacity, 0 through <see cref="MaxCapacity"/>.</param>
    /// <param name="items">Receives the chosen item of each group.</param>
    /// <param name="budget">The counted-operation allowance.</param>
    /// <param name="variant">Which optimal choice to read back, in item order (0 is the lexicographically smallest); taken
    /// modulo <paramref name="ties"/>.</param>
    /// <param name="table">At least <see cref="TableLength"/> longs of scratch.</param>
    /// <param name="ties">How many choices reach the optimum, clamped at <see cref="long.MaxValue"/>; 0 when none fits.</param>
    internal FiniteConstraintResult Solve(int capacity, Span<int> items, int budget, long variant, Span<long> table, out long ties) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)capacity, (uint)MaxCapacity);
        ArgumentOutOfRangeException.ThrowIfNotEqual(items.Length, domains.Length);
        ties = 0;
        var stride = capacity + 1;
        var work = FillWork(capacity);
        if (work > budget) { return FiniteConstraintResult.WorkLimit; }

        // Scratch may contain an earlier solve. The terminal row is the only
        // row we read before overwriting it in this invocation.
        var cells = (domains.Length + 1) * stride;
        var dp = table.Slice(0, cells);
        var ways = table.Slice(cells, cells);
        dp[^stride..].Clear();
        ways[^stride..].Fill(1);
        for (var group = domains.Length - 1; group >= 0; group--) {
            var row = group * stride;
            var current = dp.Slice(row, stride);
            var currentWays = ways.Slice(row, stride);
            var next = dp.Slice(row + stride, stride);
            var nextWays = ways.Slice(row + stride, stride);
            var groupWeights = weights[group];
            var groupValues = values[group];
            for (var remaining = 0; remaining < stride; remaining++) {
                var best = Impossible;
                var count = 0L;
                for (var candidates = domains[group]; candidates != 0; candidates &= candidates - 1) {
                    var item = BitOperations.TrailingZeroCount(candidates);
                    var spare = remaining - groupWeights[item];
                    if (spare < 0 || next[spare] == Impossible) { continue; }
                    var total = groupValues[item] + next[spare];
                    if (total > best) {
                        best = total;
                        count = nextWays[spare];
                    } else if (total == best) {
                        count = count.AddSaturating(nextWays[spare]);
                    }
                }
                current[remaining] = best;
                currentWays[remaining] = count;
            }
        }
        if (dp[capacity] == Impossible) { return FiniteConstraintResult.Unsatisfiable; }
        ties = ways[capacity];
        var rank = variant % ties;
        if (rank < 0) { rank += ties; }
        for (var group = 0; group < domains.Length; group++) {
            var row = group * stride;
            for (var candidates = domains[group]; candidates != 0; candidates &= candidates - 1) {
                if (work >= budget) { return FiniteConstraintResult.WorkLimit; }
                work++;
                var item = BitOperations.TrailingZeroCount(candidates);
                var spare = capacity - weights[group][item];
                var suffix = spare >= 0 ? dp[row + stride + spare] : Impossible;
                if (suffix == Impossible || values[group][item] + suffix != dp[row + capacity]) { continue; }
                var reaching = ways[row + stride + spare];
                if (rank < reaching) {
                    items[group] = item;
                    capacity = spare;
                    break;
                }
                rank -= reaching;
            }
        }
        return FiniteConstraintResult.Solved;
    }

    /// <summary>The total value of one choice per group: the optimum when <paramref name="items"/> came from
    /// <see cref="Solve"/>.</summary>
    internal long ValueOf(ReadOnlySpan<int> items) {
        var total = 0L;
        for (var group = 0; group < items.Length; group++) { total += values[group][items[group]]; }
        return total;
    }

    internal bool Satisfies(ReadOnlySpan<int> items, int capacity) {
        if (items.Length != domains.Length || (uint)capacity > MaxCapacity) { return false; }
        for (var group = 0; group < domains.Length; group++) {
            var item = items[group];
            if ((uint)item >= 64 || (domains[group] & (1UL << item)) == 0) { return false; }
            capacity -= weights[group][item];
            if (capacity < 0) { return false; }
        }
        return true;
    }
}
