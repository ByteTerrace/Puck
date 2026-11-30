namespace Puck.Maths;

/// <summary>Exclusive prefix sums over non-negative bucket counts: turns per-bucket counts into the starting offsets of
/// a flat packed array, in place or into a separate span, with checked arithmetic so overflow refuses rather than wraps.</summary>
public static class PrefixSum {
    /// <summary>Writes the exclusive prefix sum of <paramref name="counts"/> into <paramref name="offsets"/>, and writes
    /// the total into <c>offsets[counts.Length]</c> when <paramref name="offsets"/> has room for the sentinel.</summary>
    /// <param name="counts">The non-negative bucket counts; may alias <paramref name="offsets"/> for an in-place scan.</param>
    /// <param name="offsets">The destination offsets, at least <paramref name="counts"/> long.</param>
    /// <returns>The total across every bucket.</returns>
    /// <exception cref="ArgumentException"><paramref name="offsets"/> is shorter than <paramref name="counts"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An element of <paramref name="counts"/> is negative.</exception>
    /// <exception cref="OverflowException">The running sum exceeds <see cref="int.MaxValue"/>.</exception>
    public static int Exclusive(ReadOnlySpan<int> counts, Span<int> offsets) {
        if (offsets.Length < counts.Length) {
            throw new ArgumentException(message: $"an exclusive scan of {counts.Length} buckets needs at least {counts.Length} offset slots", paramName: nameof(offsets));
        }

        var total = 0;

        for (var index = 0; (index < counts.Length); index++) {
            var count = counts[index];

            ArgumentOutOfRangeException.ThrowIfNegative(value: count, paramName: nameof(counts));
            offsets[index] = total;
            total = checked(total + count);
        }
        if (offsets.Length > counts.Length) {
            offsets[counts.Length] = total;
        }

        return total;
    }
}
