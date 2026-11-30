using System.Numerics;

namespace Puck.State.Rules;

/// <summary>Exact multiple-choice knapsack with fixed eligibility and a bounded shared capacity.</summary>
internal sealed class LoadoutAssignment(int[][] weights, int[][] values, ulong[] domains) {
    internal const int MaxCapacity = 1024;
    private const long Impossible = long.MinValue;
    private readonly int m_candidates = domains.Sum(static domain => BitOperations.PopCount(domain));

    internal int FillWork(int capacity) => (capacity + 1) * m_candidates;
    internal int TableLength(int capacity) => (domains.Length + 1) * (capacity + 1);

    internal FiniteConstraintResult Solve(int capacity, Span<int> items, int budget, Span<long> table) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)capacity, (uint)MaxCapacity);
        ArgumentOutOfRangeException.ThrowIfNotEqual(items.Length, domains.Length);
        var stride = capacity + 1;
        var work = FillWork(capacity);
        if (work > budget) { return FiniteConstraintResult.WorkLimit; }

        // Scratch may contain an earlier solve. The terminal row is the only
        // row we read before overwriting it in this invocation.
        var dp = table[..TableLength(capacity)];
        dp[^stride..].Clear();
        for (var group = domains.Length - 1; group >= 0; group--) {
            var row = group * stride;
            var current = dp.Slice(row, stride);
            var next = dp.Slice(row + stride, stride);
            var groupWeights = weights[group];
            var groupValues = values[group];
            for (var remaining = 0; remaining < stride; remaining++) {
                var best = Impossible;
                for (var candidates = domains[group]; candidates != 0; candidates &= candidates - 1) {
                    var item = BitOperations.TrailingZeroCount(candidates);
                    var spare = remaining - groupWeights[item];
                    if (spare >= 0 && next[spare] != Impossible) {
                        best = Math.Max(best, groupValues[item] + next[spare]);
                    }
                }
                current[remaining] = best;
            }
        }
        if (dp[capacity] == Impossible) { return FiniteConstraintResult.Unsatisfiable; }
        for (var group = 0; group < domains.Length; group++) {
            var row = group * stride;
            for (var candidates = domains[group]; candidates != 0; candidates &= candidates - 1) {
                if (work >= budget) { return FiniteConstraintResult.WorkLimit; }
                work++;
                var item = BitOperations.TrailingZeroCount(candidates);
                var spare = capacity - weights[group][item];
                if (spare >= 0 && dp[row + stride + spare] is var suffix && suffix != Impossible &&
                    values[group][item] + suffix == dp[row + capacity]) {
                    items[group] = item;
                    capacity = spare;
                    break;
                }
            }
        }
        return FiniteConstraintResult.Solved;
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
