using System.Numerics;
using IntervalDual = Puck.Maths.FixedDual<Puck.Maths.FixedInterval>;

namespace Puck.Maths.Tests;

internal static partial class Subjects {
    public static string? IntervalDualEnclosesDirectionalDerivative(long[] left, long[] right) {
        const long Unit = 1L << 16;
        var x = new IntervalDual(IntervalOf(left[0] >> 47, left[1] >> 47), IntervalOf(right[0] >> 47, right[1] >> 47));
        var y = new IntervalDual(IntervalOf(left[2] >> 47, left[3] >> 47), IntervalOf(right[2] >> 47, right[3] >> 47));
        var one = IntervalDual.MultiplicativeIdentity;
        var two = one + one;
        var shifted = x + (two + one);
        var rational = FixedDual.Divide((x * y) + one, shifted);
        var root = FixedDual.Sqrt(shifted);
        var norm = FixedDual.Magnitude(x, y, two);
        var min = FixedDual.Min(x, y);
        var max = FixedDual.Max(x, y);
        var abs = FixedDual.Abs(x);

        if (rational.Dual.IsUnbounded || root.Dual.IsUnbounded || norm.Dual.IsUnbounded ||
            min.Dual.IsUnbounded || max.Dual.IsUnbounded || abs.Dual.IsUnbounded) { return "A regular operand box lost its slope enclosure."; }
        if (FixedDual.Divide(one, IntervalDual.AdditiveIdentity).Dual != FixedInterval.Entire ||
            FixedDual.Sqrt(FixedDual.Variable(FixedInterval.AdditiveIdentity)).Dual != FixedInterval.Entire) {
            return "A singular quotient or root returned a finite slope.";
        }
        var rising = FixedDual.Variable(FixedInterval.MultiplicativeIdentity);
        var falling = -rising;
        if (FixedDual.Min(rising, falling).Dual != falling.Dual || FixedDual.Max(rising, falling).Dual != rising.Dual) {
            return "An inactive branch affected a strictly separated minimum or maximum.";
        }
        var atOrigin = FixedDual.Magnitude(new IntervalDual(default, rising.Dual), default, default);
        if (atOrigin.Dual != new FixedInterval(-FixedQ4816.One, FixedQ4816.One)) { return "The norm at the origin lost a one-sided slope."; }
        var noise = Pcg3dLatticeNoise.Fbm3GradientBound(5, FixedInterval.Enclosing(0.75), two.Real);
        // Five terms with ratio 3/2 sum to 211/16. The one-octave bound is (15/4)·sqrt(3).
        if (noise.IsUnbounded || !Oracles.RadicalSlopeInside(0, noise.Upper.Value, 15 * 211 * 3 * Unit / 64, 3)) {
            return "The fBm gradient bound lost part of the octave sum.";
        }

        foreach (var a in Points(x.Real)) {
            foreach (var b in Points(y.Real)) {
                foreach (var da in Points(x.Dual)) {
                    foreach (var db in Points(y.Dual)) {
                        var (numerator, denominator) = Oracles.RationalSurfaceSlope(a, b, da, db);
                        if ((rational.Dual.Lower.Value * denominator > numerator) || (rational.Dual.Upper.Value * denominator < numerator)) {
                            return $"The rational slope for ({a}, {b}) along ({da}, {db}) escapes {rational.Dual}.";
                        }
                        var radicand = ((BigInteger)a * a) + ((BigInteger)b * b) + (4 * (BigInteger)Unit * Unit);
                        var tangent = ((BigInteger)a * da) + ((BigInteger)b * db);
                        if (!Oracles.RadicalSlopeInside(norm.Dual.Lower.Value, norm.Dual.Upper.Value, tangent, radicand) ||
                            !Oracles.RadicalSlopeInside(root.Dual.Lower.Value, root.Dual.Upper.Value, (BigInteger)da * Unit, 4 * (a + (3 * Unit)) * Unit)) {
                            return $"The norm or root slope for ({a}, {b}) along ({da}, {db}) escapes its enclosure.";
                        }
                        if ((a <= b && !Has(min, da)) || (b <= a && !Has(min, db)) ||
                            (a >= b && !Has(max, da)) || (b >= a && !Has(max, db)) ||
                            (a >= 0 && !Has(abs, da)) || (a <= 0 && !Has(abs, -da))) {
                            return $"The active branch at ({a}, {b}) along ({da}, {db}) escapes its enclosure.";
                        }
                    }
                }
            }
        }
        return null;

        static long[] Points(FixedInterval interval) => [interval.Lower.Value, (interval.Lower.Value + interval.Upper.Value) / 2, interval.Upper.Value];
        static bool Has(IntervalDual dual, long raw) => dual.Dual.Contains(FixedQ4816.FromRawBits(raw));
    }
}
