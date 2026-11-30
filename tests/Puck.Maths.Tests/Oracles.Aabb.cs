using System.Numerics;

namespace Puck.Maths.Tests;

internal static partial class Oracles {
    /// <summary>The least squared Euclidean distance between a translating box and a still one over a closed interval of
    /// the move, exact: the interval is cut wherever an axis's gap reaches zero, so on each piece every axis's gap is
    /// one linear function of the time (or zero) and the squared distance one quadratic, whose least value over the
    /// piece lies at an end or at its vertex.</summary>
    /// <param name="movingLow">The moving box's least corner, three raws.</param>
    /// <param name="movingHigh">The moving box's greatest corner, three raws.</param>
    /// <param name="targetLow">The still box's least corner, three raws.</param>
    /// <param name="targetHigh">The still box's greatest corner, three raws.</param>
    /// <param name="speed">The whole move, three raws; at time <c>t</c> the moving box is offset by <c>t · speed</c>.</param>
    /// <param name="upper">The interval's upper end, at least zero; the interval is <c>[0, upper]</c>.</param>
    /// <returns>The least squared distance, in raws squared, over the interval.</returns>
    public static ExactFraction LeastSquaredBoxDistance(ReadOnlySpan<long> movingLow, ReadOnlySpan<long> movingHigh, ReadOnlySpan<long> targetLow,
        ReadOnlySpan<long> targetHigh, ReadOnlySpan<long> speed, ExactFraction upper) {
        var zero = ExactFraction.Of(value: BigInteger.Zero);
        var cuts = new List<ExactFraction> { zero, upper };

        for (var axis = 0; (axis < 3); ++axis) {
            if (speed[axis] == 0L) {
                continue;
            }

            // The moving box's high face reaches the target's low face, and its low face the target's high face.
            foreach (var reach in (ReadOnlySpan<BigInteger>)[(((BigInteger)targetLow[axis]) - movingHigh[axis]), (((BigInteger)targetHigh[axis]) - movingLow[axis])]) {
                var cut = (ExactFraction.Of(value: reach) / speed[axis]);

                if ((cut.CompareTo(other: zero) > 0) && (cut.CompareTo(other: upper) < 0)) {
                    cuts.Add(item: cut);
                }
            }
        }

        cuts.Sort(comparison: static (left, right) => left.CompareTo(other: right));

        ExactFraction? least = null;
        var offsets = new BigInteger[3];
        var slopes = new BigInteger[3];

        for (var index = 0; ((index + 1) < cuts.Count); ++index) {
            var from = cuts[index];
            var to = cuts[(index + 1)];
            var middle = ((from + to) / 2);

            // On this piece the gap on each axis is offset + slope · t: the target above the moving box, the target
            // below it, or zero where they overlap.
            for (var axis = 0; (axis < 3); ++axis) {
                var aboveOffset = (((BigInteger)targetLow[axis]) - movingHigh[axis]);
                var belowOffset = (((BigInteger)movingLow[axis]) - targetHigh[axis]);
                var above = (ExactFraction.Of(value: aboveOffset) - (ExactFraction.Of(value: speed[axis]) * middle));
                var below = (ExactFraction.Of(value: belowOffset) + (ExactFraction.Of(value: speed[axis]) * middle));

                (offsets[axis], slopes[axis]) = ((above.Numerator.Sign > 0)
                    ? (aboveOffset, -(BigInteger)speed[axis])
                    : ((below.Numerator.Sign > 0) ? (belowOffset, (BigInteger)speed[axis]) : (BigInteger.Zero, BigInteger.Zero)));
            }

            var crossSum = BigInteger.Zero;
            var slopeSquares = BigInteger.Zero;

            for (var axis = 0; (axis < 3); ++axis) {
                crossSum += (offsets[axis] * slopes[axis]);
                slopeSquares += (slopes[axis] * slopes[axis]);
            }

            least = Least(current: least, candidate: SquaredDistanceAt(offsets: offsets, slopes: slopes, time: from));
            least = Least(current: least, candidate: SquaredDistanceAt(offsets: offsets, slopes: slopes, time: to));

            if (!slopeSquares.IsZero) {
                var vertex = new ExactFraction(Numerator: -crossSum, Denominator: slopeSquares);

                if ((vertex.CompareTo(other: from) > 0) && (vertex.CompareTo(other: to) < 0)) {
                    least = Least(current: least, candidate: SquaredDistanceAt(offsets: offsets, slopes: slopes, time: vertex));
                }
            }
        }

        return least!.Value;

        static ExactFraction SquaredDistanceAt(ReadOnlySpan<BigInteger> offsets, ReadOnlySpan<BigInteger> slopes, ExactFraction time) {
            var sum = ExactFraction.Of(value: BigInteger.Zero);

            for (var axis = 0; (axis < 3); ++axis) {
                var gap = (ExactFraction.Of(value: offsets[axis]) + (ExactFraction.Of(value: slopes[axis]) * time));

                sum += (gap * gap);
            }

            return sum;
        }
        static ExactFraction Least(ExactFraction? current, ExactFraction candidate) =>
            (((current is { } held) && (held.CompareTo(other: candidate) <= 0)) ? held : candidate);
    }
}
