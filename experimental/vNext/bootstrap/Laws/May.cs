using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Models one lane as an exact integer or boolean, a conservative <c>float32</c> interval
/// <c>[Low, High]</c> (both zeros equal), or unknown. Unknown lanes accept any bits, for example after
/// non-finite results or a merge of distinct integers.
/// </summary>
/// <remarks>
/// Follows the WebGPU CTS interval method (<c>gpuweb/cts</c>, <c>docs/fp_primer.md</c>). The model uses
/// Vulkan's "Precision and Operation of SPIR-V Instructions" with these allowances
/// <list type="bullet">
/// <item><c>+</c>, <c>-</c>, <c>*</c>, and integer-to-float conversion are correctly rounded in a device-chosen mode
/// (exact if representable, otherwise either adjacent <c>float32</c>);</item>
/// <item><c>/</c> uses 2.5 ULP for divisor magnitudes in <c>[2^-126, 2^126]</c>, widening and rounding outwards. Outside that range the result is unknown.</item>
/// <item>Square root expands each endpoint by two float steps, with a lower bound of zero. A negative input bound gives unknown.</item>
/// <item>Negation, absolute value, min, max and comparisons use exact endpoint comparisons.</item>
/// <item>subnormals may flush to zero as inputs or outputs;</item>
/// <item>without <c>SignedZeroInfNanPreserve</c> (not required by target 1), infinities, NaNs, and zero signs are unconstrained.</item>
/// </list>
/// Bounds apply per operation. Without <c>NoContraction</c>, reassociation can invalidate a bound
/// for the expression as written. See <see cref="SpirVMeaning.Precise"/>.
/// </remarks>
public readonly record struct May(bool Known, bool Real, BigInteger Whole, float Low, float High) {
    public static readonly May Nothing = default;
    public static May Of(BigInteger whole) => new(true, false, whole, 0, 0);

    // Include zero for subnormal endpoints. Non-finite endpoints give Nothing.
    public static May Between(float low, float high) {
        if (!float.IsFinite(low) || !float.IsFinite(high)) return Nothing;
        const float Least = 1.17549435e-38f;  // 2^-126, smallest normal float32 magnitude
        if (low > 0 && low < Least) low = 0;
        if (high < 0 && high > -Least) high = 0;
        return new(true, true, default, low, high);
    }

    public static May Exactly(float f) => Between(f, f);
    // Decodes raw 32-bit lane bits into a May value.
    public static May FromBits(PType t, uint bits) => t.IsFloat ? Exactly(BitConverter.UInt32BitsToSingle(bits)) : Of(Literals.Value(t.Element, bits));

    // Returns whether bits satisfies every constraint represented by this interval.
    public bool Allows(PType t, uint bits) {
        if (!Known) return true;
        if (!Real) return Literals.Value(t.Element, bits) == Whole;
        var f = BitConverter.UInt32BitsToSingle(bits);
        return f >= Low && f <= High;  // NaN compares false; -0 == 0
    }
    // Merge floating-point intervals by their hull. Unequal integers or an unknown operand give Nothing.
    public May Or(May o) => !Known || !o.Known ? Nothing
        : Real ? Between(Math.Min(Low, o.Low), Math.Max(High, o.High))
        : Whole == o.Whole ? this : Nothing;
    // Returns whether every value allowed by this interval is also allowed by o.
    public bool Within(May o) => !o.Known || (Known && Real == o.Real && (Real ? Low >= o.Low && High <= o.High : Whole == o.Whole));
    // Count representable values in a known float32 interval, counting both zeros once. Otherwise return 1.
    public long Width => Real ? Place(High) - Place(Low) + 1 : 1;
    static long Place(float f) => BitConverter.SingleToInt32Bits(f) is var b && b < 0 ? -(long)(b & int.MaxValue) : b;

    public override string ToString() => !Known ? "anything" : !Real ? Whole.ToString() : Low == High ? $"{Low:R}" : $"{Low:R} to {High:R}";

    // ---- the operations

    // Returns the float32 pair bracketing (value + rest).
    static (float Down, float Up) Around(double value, double rest) {
        var f = (float)value;
        var side = f > value ? 1 : f < value ? -1 : -Math.Sign(rest);  // f is above, below or at the exact value
        return (side > 0 ? MathF.BitDecrement(f) : f, side < 0 ? MathF.BitIncrement(f) : f);
    }

    // Bracket the exact sum using a double and its residual (Knuth's TwoSum).
    static (float Down, float Up) Sum(float a, float b) {
        double x = a, y = b, s = x + y;
        var t = s - x;
        return Around(s, (x - (s - t)) + (y - t));
    }
    // Product of two float32 values is exact in double (48 of 53 mantissa bits, exponent in range).
    static (float Down, float Up) Product(float a, float b) => Around((double)a * b, 0);

    static May Hull(May a, May b, Func<float, float, (float Down, float Up)> f) {
        if (!a.Known || !b.Known) return Nothing;
        var corners = new[] { f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High) };
        return corners.Any(c => !float.IsFinite(c.Down) || !float.IsFinite(c.Up)) ? Nothing : Between(corners.Min(c => c.Down), corners.Max(c => c.Up));
    }

    public static May operator +(May a, May b) => Hull(a, b, Sum);
    public static May operator -(May a, May b) => Hull(a, -b, Sum);
    public static May operator *(May a, May b) => Hull(a, b, Product);
    public static May operator -(May a) => a.Known ? Between(-a.High, -a.Low) : Nothing;

    // Enclose 2.5 ULP around each corner quotient, widening for double error and rounding outwards.
    public static May operator /(May a, May b) {
        const float Least = 1.17549435e-38f, Most = 8.50705917e37f;  // 2^-126 and 2^126
        if (!a.Known || !b.Known || (b.Low <= 0 && b.High >= 0) || Math.Min(Math.Abs(b.Low), Math.Abs(b.High)) < Least || Math.Max(Math.Abs(b.Low), Math.Abs(b.High)) > Most) {
            return Nothing;
        }
        return Hull(a, b, (x, y) => {
            var exact = (double)x / y;  // double rounding error is <= 2^-29 float32 ULP, absorbed by (1 + 1e-6)
            var below = Math.Abs((float)exact);
            below = below > Math.Abs(exact) ? MathF.BitDecrement(below) : below;
            var reach = 2.5 * ((double)MathF.BitIncrement(below) - below) * (1 + 1e-6);
            return (Down((float)(exact - reach), exact - reach), Up((float)(exact + reach), exact + reach));
        });
    }

    static float Down(float f, double v) => f > v ? MathF.BitDecrement(f) : f;
    static float Up(float f, double v) => f < v ? MathF.BitIncrement(f) : f;
    // Bound min/max by applying the operation to corresponding endpoints.
    public static May Least(May a, May b) => a.Known && b.Known ? Between(Math.Min(a.Low, b.Low), Math.Min(a.High, b.High)) : Nothing;
    public static May Greatest(May a, May b) => -Least(-a, -b);
    public static May Root(May a) => !a.Known || a.Low < 0 ? Nothing :
        Between(Math.Max(0, MathF.BitDecrement(MathF.BitDecrement(MathF.Sqrt(a.Low)))), MathF.BitIncrement(MathF.BitIncrement(MathF.Sqrt(a.High))));
    public static May Magnitude(May a) => !a.Known ? Nothing : a.Low >= 0 ? a : a.High <= 0 ? -a : Between(0, Math.Max(-a.Low, a.High));

    // Integer converted to float32, rounded down or up (32-bit integers are exact in double).
    public static May Real32(BigInteger n) {
        var (down, up) = Around((double)n, 0);  // 32 bits are exact in a double
        return Between(down, up);
    }
    // Three-valued boolean AND/OR: a known false (AND) or true (OR) dominates an unknown operand.
    public static May Both(May a, May b) => a is { Known: true, Whole.IsZero: true } ? a : b is { Known: true, Whole.IsZero: true } ? b : a.Known ? b : Nothing;
    public static May Any(May a, May b) => a is { Known: true, Whole.IsZero: false } ? a : b is { Known: true, Whole.IsZero: false } ? b : a.Known ? b : Nothing;

    // Returns the comparison result when all pairs of values in a and b agree, otherwise Nothing.
    public static May Compare(Cmp op, May a, May b) {
        if (!a.Known || !b.Known) return Nothing;
        if (!a.Real) {
            var c = a.Whole.CompareTo(b.Whole);
            return Of(op switch { Cmp.Eq => c == 0, Cmp.Ne => c != 0, Cmp.Lt => c < 0, Cmp.Le => c <= 0, Cmp.Gt => c > 0, Cmp.Ge => c >= 0 } ? 1 : 0);
        }
        bool? answer = op switch {
            Cmp.Lt => a.High < b.Low ? true : a.Low >= b.High ? false : null,
            Cmp.Le => a.High <= b.Low ? true : a.Low > b.High ? false : null,
            Cmp.Gt => a.Low > b.High ? true : a.High <= b.Low ? false : null,
            Cmp.Ge => a.Low >= b.High ? true : a.High < b.Low ? false : null,
            Cmp.Eq or Cmp.Ne => (a.High < b.Low || a.Low > b.High ? false : a.Low == a.High && b.Low == b.High ? true : (bool?)null) is { } same ? same == (op == Cmp.Eq) : null,
        };
        return answer is { } known ? Of(known ? 1 : 0) : Nothing;
    }
}
