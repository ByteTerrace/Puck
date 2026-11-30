using System.Numerics;

namespace Puck.Maths.Tests;

internal static partial class Subjects {
    // Every case's still box spans [0, 5] raws on each axis and its moving box is 3 raws wide, so the gaps and moves
    // are the millimetre scale at which a squared gap falls below one raw of the carrier.
    private const long AabbTargetSpan = 5L;
    private const long AabbMovingSpan = 3L;
    private static readonly long[] AabbOneAxisGaps = [1, 2, 3, 4, 5, 7, 8, 13, 16, 32, 64, 100, 199, 200, 256, 300, 1000, 4096, 65536];
    private static readonly long[] AabbOneAxisSpeeds = [0, 1, 2, 3, 5, 7, 16, 50, 199, 200, 300, 301, 400, 1000, 65536, 300000];
    private static readonly long[] AabbMargins = [0, 1, 13, 100, 200, 65536];
    // Lateral placements as (moving low, speed) on the two other axes: inside, touching either face, and sliding off.
    private static readonly (long Low, long Speed)[][] AabbLaterals = [
        [(1, 0), (1, 0)],
        [(-AabbMovingSpan, 0), (AabbTargetSpan, 0)],
        [(1, 9), (-AabbMovingSpan, -2)],
        [(AabbTargetSpan, 40), (1, -300)],
    ];
    // Diagonal placements on each axis: apart by a gap on either side, or inside; each paired with every speed.
    private static readonly long[] AabbDiagonalLows = [-AabbMovingSpan - 2, -AabbMovingSpan - 200, AabbTargetSpan + 3, AabbTargetSpan + 50, 1];
    private static readonly long[] AabbDiagonalSpeeds = [0, 3, -3, 250, -250, 1000];
    private static readonly long[] AabbDiagonalMargins = [0, 1, 100, 200];

    /// <summary>Proves <see cref="FixedAabb.ClearFraction"/> never reports a fraction of the move past the first time the
    /// boxes come within the margin, and is within one raw of that time wherever its bound is exact (zero margin, and a
    /// positive margin with one axis apart and the others still), checked against
    /// <see cref="Oracles.LeastSquaredBoxDistance"/> over millimetre gaps and moves on one axis and on diagonals.</summary>
    /// <returns>The count of failing cases and the first counterexample, or <see langword="null"/> when the claim
    /// holds.</returns>
    public static string? AabbClearFractionBoundsContact() {
        var (cases, unsafeCount, looseCount) = (0, 0, 0);
        var (firstUnsafe, firstLoose) = ((string?)null, (string?)null);
        Span<long> low = stackalloc long[3];
        Span<long> speed = stackalloc long[3];

        for (var axis = 0; (axis < 3); ++axis) {
            var (lateralA, lateralB) = (((axis + 1) % 3), ((axis + 2) % 3));

            foreach (var gap in AabbOneAxisGaps) {
                foreach (var side in (ReadOnlySpan<long>)[-1, 1]) {
                    foreach (var magnitude in AabbOneAxisSpeeds) {
                        foreach (var sign in (ReadOnlySpan<long>)[-1, 1]) {
                            if ((magnitude == 0L) && (sign < 0L)) {
                                continue;
                            }

                            foreach (var lateral in AabbLaterals) {
                                low[axis] = ((side < 0L) ? (-AabbMovingSpan - gap) : (AabbTargetSpan + gap));
                                speed[axis] = (sign * magnitude);
                                (low[lateralA], speed[lateralA]) = lateral[0];
                                (low[lateralB], speed[lateralB]) = lateral[1];

                                foreach (var margin in AabbMargins) {
                                    var still = ((speed[lateralA] == 0L) && (speed[lateralB] == 0L));

                                    Record(failure: CheckClearFraction(low: low, speed: speed, margin: margin, exact: ((margin == 0L) || still)));
                                }
                            }
                        }
                    }
                }
            }
        }

        foreach (var x in AabbDiagonalLows) {
            foreach (var y in AabbDiagonalLows) {
                foreach (var z in AabbDiagonalLows) {
                    foreach (var sx in AabbDiagonalSpeeds) {
                        foreach (var sy in AabbDiagonalSpeeds) {
                            foreach (var sz in AabbDiagonalSpeeds) {
                                (low[0], low[1], low[2]) = (x, y, z);
                                (speed[0], speed[1], speed[2]) = (sx, sy, sz);

                                foreach (var margin in AabbDiagonalMargins) {
                                    Record(failure: CheckClearFraction(low: low, speed: speed, margin: margin, exact: (margin == 0L)));
                                }
                            }
                        }
                    }
                }
            }
        }

        return (((unsafeCount + looseCount) == 0)
            ? null
            : $"of {cases} cases, {unsafeCount} pass the first contact and {looseCount} fall more than one raw short of it; first: {firstUnsafe ?? firstLoose}");

        void Record((bool Unsafe, string? Message) failure) {
            ++cases;

            if (failure.Message is null) {
                return;
            }
            if (failure.Unsafe) {
                ++unsafeCount;
                firstUnsafe ??= failure.Message;
            } else {
                ++looseCount;
                firstLoose ??= failure.Message;
            }
        }
    }

    // One case: the fraction must leave the boxes farther apart than the margin over all of [0, f], and where the bound
    // is exact the boxes must come within the margin by one raw past f.
    private static (bool Unsafe, string? Message) CheckClearFraction(ReadOnlySpan<long> low, ReadOnlySpan<long> speed, long margin, bool exact) {
        const long One = (1L << 16);
        Span<long> high = [(low[0] + AabbMovingSpan), (low[1] + AabbMovingSpan), (low[2] + AabbMovingSpan)];
        ReadOnlySpan<long> targetLow = [0, 0, 0];
        ReadOnlySpan<long> targetHigh = [AabbTargetSpan, AabbTargetSpan, AabbTargetSpan];
        var fraction = FixedAabb.ClearFraction(
            displacement: RawVectors.Of(lanes: speed),
            margin: FixedQ4816.FromRawBits(value: margin),
            moving: new FixedAabb(Minimum: RawVectors.Of(lanes: low), Maximum: RawVectors.Of(lanes: high)),
            target: new FixedAabb(Minimum: RawVectors.Of(lanes: targetLow), Maximum: RawVectors.Of(lanes: targetHigh))
        ).Value;
        var marginSquared = Oracles.ExactFraction.Of(value: (((BigInteger)margin) * margin));
        var (isUnsafe, failure) = (((fraction < 0L) || (fraction > One))
            ? (true, "outside [0, One]")
            : (((fraction > 0L) && (Least(low: low, high: high, speed: speed, targetLow: targetLow, targetHigh: targetHigh, upper: fraction).CompareTo(other: marginSquared) <= 0))
                ? (true, "but the boxes come within the margin by then")
                : ((exact && (fraction < One) && (Least(low: low, high: high, speed: speed, targetLow: targetLow, targetHigh: targetHigh, upper: (fraction + 1L)).CompareTo(other: marginSquared) > 0))
                    ? (false, "more than one raw before the boxes come within the margin")
                    : (false, (string?)null))));

        return (isUnsafe, ((failure is null)
            ? null
            : $"moving low ({low[0]}, {low[1]}, {low[2]}) speed ({speed[0]}, {speed[1]}, {speed[2]}) margin {margin} returned raw {fraction}, {failure}"));

        static Oracles.ExactFraction Least(ReadOnlySpan<long> low, ReadOnlySpan<long> high, ReadOnlySpan<long> speed, ReadOnlySpan<long> targetLow, ReadOnlySpan<long> targetHigh, long upper) =>
            Oracles.LeastSquaredBoxDistance(
                movingHigh: high,
                movingLow: low,
                speed: speed,
                targetHigh: targetHigh,
                targetLow: targetLow,
                upper: new Oracles.ExactFraction(Numerator: upper, Denominator: One)
            );
    }
}
