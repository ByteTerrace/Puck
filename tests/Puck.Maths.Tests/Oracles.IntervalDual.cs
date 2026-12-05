using System.Numerics;

namespace Puck.Maths.Tests;

internal static partial class Oracles {
    public static (BigInteger Numerator, BigInteger Denominator) RationalSurfaceSlope(long x, long y, long dx, long dy) {
        BigInteger a = x, b = y, da = dx, db = dy;
        var unit = BigInteger.One << 16;
        // f(x, y) = (xy + 1)/(x + 3). Differentiate the closed form and express the slope in raw units.
        var denominator = a + (3 * unit);
        return (((3 * unit * b - unit * unit) * da) + (a * denominator * db), denominator * denominator);
    }

    // Compare n / sqrt(r) with integer endpoints by squaring the cross-products after accounting for signs.
    public static bool RadicalSlopeInside(long lower, long upper, BigInteger numerator, BigInteger radicand) =>
        CompareRadical(lower, numerator, radicand) <= 0 && CompareRadical(upper, numerator, radicand) >= 0;

    private static int CompareRadical(long endpoint, BigInteger numerator, BigInteger radicand) {
        var sign = Math.Sign(endpoint);
        if (sign != numerator.Sign) { return sign.CompareTo(numerator.Sign); }
        return sign * (((BigInteger)endpoint * endpoint * radicand).CompareTo(numerator * numerator));
    }
}
