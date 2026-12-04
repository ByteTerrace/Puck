using System.Diagnostics.CodeAnalysis;
using Puck.Maths;

namespace Puck.State;

/// <summary>Exact integer vector transform kernels for mixing, mean, nearest search, and remember.</summary>
public static class VectorTransforms {
    /// <summary>A ranked match from a nearest search.</summary>
    /// <param name="Key">The candidate cell key.</param>
    /// <param name="Score">The similarity score (dot or Q48.16 cosine).</param>
    public readonly record struct NearestMatch(CellName Key, long Score);

    /// <summary>Writes the normalized weighted sum of 1 to <see cref="StateCapacity.MaxMixTerms"/> vector terms.</summary>
    /// <param name="vectors">The component spans of each vector term.</param>
    /// <param name="weights">The integer weights for each term ([-1000, 1000], non-zero).</param>
    /// <param name="destination">The destination component span, matching the vectors' dimensions.</param>
    /// <param name="sum">Working storage for the weighted sum, at least as wide as
    /// <paramref name="destination"/>.</param>
    /// <param name="refusal">The refusal reason if the operation fails — a <see cref="RuleRefusal"/> for a shape the
    /// compiler also checks, a <see cref="RuleEffectRefusal"/> for one only the data decides; otherwise
    /// <see langword="null"/>.</param>
    /// <param name="metric">The destination space's metric: a cosine space renormalizes the sum to unit length; a
    /// Euclidean space writes the weighted mean, rounded half to even, which only a zero weight total refuses.</param>
    /// <returns><see langword="true"/> on success; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="sum"/> is narrower than
    /// <paramref name="destination"/>.</exception>
    public static bool TryMix(
        ReadOnlySpan<ReadOnlyMemory<sbyte>> vectors,
        ReadOnlySpan<int> weights,
        Span<sbyte> destination,
        Span<long> sum,
        [NotNullWhen(false)] out Enum? refusal,
        VectorMetric metric = VectorMetric.Cosine
    ) {
        if ((vectors.Length == 0) || (vectors.Length > StateCapacity.MaxMixTerms) || (vectors.Length != weights.Length)) {
            refusal = RuleRefusal.VectorMixTerms;

            return false;
        }

        var dimensions = destination.Length;

        for (var termIndex = 0; (termIndex < vectors.Length); termIndex++) {
            if (vectors[termIndex].Length != dimensions) {
                refusal = RuleRefusal.VectorSpaceMismatch;

                return false;
            }

            var weight = weights[termIndex];

            if ((weight < -StateCapacity.MaxMixWeight) || (weight > StateCapacity.MaxMixWeight) || (weight == 0)) {
                refusal = RuleRefusal.VectorMixTerms;

                return false;
            }
        }

        if (sum.Length < dimensions) {
            throw new ArgumentException(
                message: $"The working storage holds {sum.Length} sums where the destination has {dimensions} dimensions.",
                paramName: nameof(sum)
            );
        }

        sum = sum[..dimensions];
        sum.Clear();

        for (var termIndex = 0; (termIndex < vectors.Length); termIndex++) {
            var vector = vectors[termIndex].Span;
            long weight = weights[termIndex];

            for (var dimensionIndex = 0; (dimensionIndex < dimensions); dimensionIndex++) {
                sum[dimensionIndex] += (weight * vector[dimensionIndex]);
            }
        }

        // Positions mix as their weighted mean, the origin included; only a zero weight total has no mean.
        if (metric == VectorMetric.Euclidean) {
            var total = 0L;

            for (var termIndex = 0; (termIndex < weights.Length); termIndex++) {
                total += weights[termIndex];
            }
            if ((total == 0L) || !SignedByteVectorFunctions.TryDivideRounded(components: sum, destination: destination, divisor: total)) {
                refusal = RuleEffectRefusal.VectorMixZero;

                return false;
            }

            refusal = null;

            return true;
        }

        var isAllZero = true;

        for (var dimensionIndex = 0; (dimensionIndex < dimensions); dimensionIndex++) {
            if (sum[dimensionIndex] != 0L) {
                isAllZero = false;

                break;
            }
        }

        if (isAllZero) {
            refusal = RuleEffectRefusal.VectorMixZero;

            return false;
        }

        if (!SignedByteVectorFunctions.TryNormalize(components: sum, destination: destination)) {
            refusal = RuleEffectRefusal.VectorMixZero;

            return false;
        }

        refusal = null;

        return true;
    }
    /// <summary>Writes the normalized centroid (mean) of candidate vectors.</summary>
    /// <param name="candidates">The candidate vector component spans.</param>
    /// <param name="destination">The destination component span.</param>
    /// <param name="sum">Working storage for the component sums, at least as wide as
    /// <paramref name="destination"/>.</param>
    /// <param name="refusal">The refusal reason if the operation fails — a <see cref="RuleRefusal"/> for a shape the
    /// compiler also checks, a <see cref="RuleEffectRefusal"/> for one only the data decides; otherwise
    /// <see langword="null"/>.</param>
    /// <param name="metric">The destination space's metric: a cosine space renormalizes the centroid to unit length; a
    /// Euclidean space writes the arithmetic mean, rounded half to even, which may be the origin.</param>
    /// <returns><see langword="true"/> on success; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="sum"/> is narrower than
    /// <paramref name="destination"/>.</exception>
    public static bool TryMean(
        ReadOnlySpan<ReadOnlyMemory<sbyte>> candidates,
        Span<sbyte> destination,
        Span<long> sum,
        [NotNullWhen(false)] out Enum? refusal,
        VectorMetric metric = VectorMetric.Cosine
    ) {
        if (candidates.Length == 0) {
            refusal = RuleEffectRefusal.VectorMeanEmpty;

            return false;
        }

        var dimensions = destination.Length;

        for (var candidateIndex = 0; (candidateIndex < candidates.Length); candidateIndex++) {
            if (candidates[candidateIndex].Length != dimensions) {
                refusal = RuleRefusal.VectorSpaceMismatch;

                return false;
            }
        }

        if (sum.Length < dimensions) {
            throw new ArgumentException(
                message: $"The working storage holds {sum.Length} sums where the destination has {dimensions} dimensions.",
                paramName: nameof(sum)
            );
        }

        sum = sum[..dimensions];
        sum.Clear();

        for (var candidateIndex = 0; (candidateIndex < candidates.Length); candidateIndex++) {
            var candidate = candidates[candidateIndex].Span;

            for (var dimensionIndex = 0; (dimensionIndex < dimensions); dimensionIndex++) {
                sum[dimensionIndex] += candidate[dimensionIndex];
            }
        }

        // Positions average to their arithmetic mean, which may be the origin.
        if (metric == VectorMetric.Euclidean) {
            if (!SignedByteVectorFunctions.TryDivideRounded(components: sum, destination: destination, divisor: candidates.Length)) {
                refusal = RuleEffectRefusal.VectorMeanEmpty;

                return false;
            }

            refusal = null;

            return true;
        }

        var isAllZero = true;

        for (var dimensionIndex = 0; (dimensionIndex < dimensions); dimensionIndex++) {
            if (sum[dimensionIndex] != 0L) {
                isAllZero = false;

                break;
            }
        }

        if (isAllZero) {
            refusal = RuleEffectRefusal.VectorMeanEmpty;

            return false;
        }

        if (!SignedByteVectorFunctions.TryNormalize(components: sum, destination: destination)) {
            refusal = RuleEffectRefusal.VectorMeanEmpty;

            return false;
        }

        refusal = null;

        return true;
    }
    /// <summary>The one ranking policy for vectors: a single-pass, scratch-bounded selector over a borrowed result
    /// buffer. Runtime <c>nearest</c> and <c>puck embed probe</c> both rank through it, so a score and the order of equal
    /// scores (by key, ordinal) are the same wherever a ranking is shown.</summary>
    /// <remarks>Offer all candidates, then call <see cref="Finish"/> once before reading the ranked buffer.</remarks>
    public ref struct NearestSelection {
        private readonly ReadOnlySpan<sbyte> m_query;
        private readonly Span<NearestMatch> m_results;
        private readonly long? m_threshold;
        private readonly long m_queryNorm;
        private readonly bool m_cosine;
        private readonly bool m_euclidean;
        private readonly bool m_farthest;
        private readonly bool m_heap;
        private int m_count;

        /// <summary>Creates a selector that will keep up to the full length of its result buffer.</summary>
        /// <param name="query">The query vector.</param>
        /// <param name="results">The buffer the retained matches are ranked into; its length is k.</param>
        /// <param name="isFixedScore">Whether a cosine space scores by cosine similarity rather than dot product.</param>
        /// <param name="farthest">Whether the lowest score ranks first.</param>
        /// <param name="threshold">The score past which a candidate is dropped, or <see langword="null"/> to keep every one.</param>
        /// <param name="metric">The space's metric. A <see cref="VectorMetric.Euclidean"/> space scores each candidate by
        /// its negated exact squared distance, so the nearest scores highest and every ranking rule, threshold and tie
        /// break applies unchanged; <see cref="EuclideanDistance"/> reads a score back as a distance.</param>
        public NearestSelection(ReadOnlySpan<sbyte> query, Span<NearestMatch> results, bool isFixedScore, bool farthest, long? threshold, VectorMetric metric = VectorMetric.Cosine) {
            m_query = query;
            m_results = results;
            m_threshold = threshold;
            m_euclidean = (metric == VectorMetric.Euclidean);
            m_cosine = (isFixedScore && !m_euclidean);
            m_queryNorm = ((m_cosine || m_euclidean) ? SignedByteVectorFunctions.SumOfSquares(components: query) : 0L);
            m_farthest = farthest;
            m_heap = results.Length >= 16;
        }

        /// <summary>Returns the exact squared distance, in component steps squared, that a Euclidean score stands for.</summary>
        /// <param name="score">A score this selector produced in a Euclidean space.</param>
        /// <returns>The squared distance.</returns>
        public static long EuclideanDistance(long score) => -score;

        /// <summary>Offers a candidate with an optional exact squared norm computed from its current bytes.</summary>
        public void Consider(CellName key, scoped ReadOnlySpan<sbyte> vector, int? squaredNorm = null) {
            if (m_results.IsEmpty) {
                return;
            }

            var dot = SignedByteVectorFunctions.Dot(left: vector, right: m_query);
            var score = m_euclidean
                ? -SignedByteVectorFunctions.SquaredDistanceFromProducts(
                    dot: dot,
                    sumA: squaredNorm ?? SignedByteVectorFunctions.SumOfSquares(components: vector),
                    sumB: m_queryNorm
                )
                : m_cosine
                ? SignedByteVectorFunctions.CosineFromProductsQ16(
                    dot: dot,
                    sumA: squaredNorm ?? SignedByteVectorFunctions.SumOfSquares(components: vector),
                    sumB: m_queryNorm
                )
                : dot;
            if (m_threshold is { } limit && (m_farthest ? score > limit : score < limit)) {
                return;
            }

            var match = new NearestMatch(Key: key, Score: score);
            if (m_heap) {
                KeepBest(results: m_results, count: ref m_count, farthest: m_farthest, item: match);
            } else {
                InsertRanked(results: m_results, count: ref m_count, capacity: m_results.Length, farthest: m_farthest, item: match);
            }
        }

        /// <summary>Orders the retained candidates and returns the occupied prefix length.</summary>
        public int Finish() {
            if (m_heap) {
                for (var end = m_count - 1; end > 0; end--) {
                    var tail = m_results[end];
                    m_results[end] = m_results[0];
                    SinkWorst(results: m_results[..end], farthest: m_farthest, item: tail);
                }
            }

            return m_count;
        }
    }

    private static void KeepBest(Span<NearestMatch> results, ref int count, bool farthest, NearestMatch item) {
        if (count == results.Length) {
            if (CompareMatches(a: item, b: results[0], farthest: farthest) < 0) {
                SinkWorst(results: results, farthest: farthest, item: item);
            }

            return;
        }

        var index = count++;
        while (index > 0) {
            var parent = (index - 1) / 2;
            if (CompareMatches(a: item, b: results[parent], farthest: farthest) <= 0) {
                break;
            }

            results[index] = results[parent];
            index = parent;
        }

        results[index] = item;
    }

    private static void SinkWorst(Span<NearestMatch> results, bool farthest, NearestMatch item) {
        var index = 0;

        while (index < results.Length / 2) {
            var child = (index * 2) + 1;
            var right = child + 1;
            if ((right < results.Length) && (CompareMatches(a: results[right], b: results[child], farthest: farthest) > 0)) {
                child = right;
            }
            if (CompareMatches(a: item, b: results[child], farthest: farthest) >= 0) {
                break;
            }

            results[index] = results[child];
            index = child;
        }

        results[index] = item;
    }

    private static void InsertRanked(
        Span<NearestMatch> results,
        ref int count,
        int capacity,
        bool farthest,
        NearestMatch item
    ) {
        if ((count == capacity) && (CompareMatches(a: item, b: results[count - 1], farthest: farthest) >= 0)) {
            return;
        }

        var pos = 0;

        while (pos < count) {
            var cmp = CompareMatches(a: item, b: results[pos], farthest: farthest);

            if (cmp < 0) {
                break;
            }

            pos++;
        }

        if (pos >= capacity) {
            return;
        }

        var shiftCount = (Math.Min(val1: count, val2: (capacity - 1)) - pos);

        if (shiftCount > 0) {
            results.Slice(length: shiftCount, start: pos)
                .CopyTo(destination: results.Slice(length: shiftCount, start: (pos + 1)));
        }

        results[pos] = item;

        if (count < capacity) {
            count++;
        }
    }
    private static int CompareMatches(NearestMatch a, NearestMatch b, bool farthest) {
        // Return < 0 if a ranks before b, > 0 if a ranks after b.
        // Primary: score
        if (a.Score != b.Score) {
            if (!farthest) {
                // Higher score ranks first
                return ((a.Score > b.Score) ? -1 : 1);
            }

            // Lower score ranks first
            return ((a.Score < b.Score) ? -1 : 1);
        }

        // Secondary tie-break: Key in ordinal order (ascending)
        return string.CompareOrdinal(strA: a.Key.Value, strB: b.Key.Value);
    }
}
