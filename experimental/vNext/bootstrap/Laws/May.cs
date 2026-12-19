using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// What one lane of a GPU value may be. A whole number or a bool is exact. An <c>float32</c> is every value the Vulkan specification lets a
/// device give: from <see cref="Low"/> to <see cref="High"/>, a zero of either sign being one value. Otherwise nothing is promised of it
/// (<see cref="Known"/> is false): what an infinity, a NaN or an order that the promised range leaves open has reached.
///
/// The method is the WebGPU conformance suite's acceptance intervals (gpuweb/cts, docs/fp_primer.md): an operation on intervals gives the
/// hull of what it may give for any values in them. The promises are the Vulkan specification's (appendix "Vulkan Environment for SPIR-V",
/// "Precision and Operation of SPIR-V Instructions"):
/// <list type="bullet">
/// <item>+, -, × and a whole number's conversion are correctly rounded, in a mode that is the device's own: the exact result where it is a
/// float, else either of the two around it;</item>
/// <item>/ is within 2.5 units in the last place of the exact quotient, for a divisor of magnitude 2^-126 to 2^126;</item>
/// <item>negation, magnitude, the lesser and the greater, and comparisons are exact;</item>
/// <item>a subnormal may be flushed to zero, as an operand or as a result;</item>
/// <item>without SignedZeroInfNanPreserve, which target 1 does not ask for, there is no infinity, no NaN and no sign of a zero.</item>
/// </list>
/// They are promises about one operation. A device may rearrange several "using any of the mathematical properties governing the
/// expressions in precise arithmetic" unless they are decorated NoContraction, and then nothing bounds a whole expression: see
/// <see cref="SpirVMeaning.Precise"/>.
/// </summary>
public readonly record struct May(bool Known, bool Real, BigInteger Whole, float Low, float High) {
    public static readonly May Nothing = default;
    public static May Of(BigInteger whole) => new(true, false, whole, 0, 0);

    /// <summary>From one float to another, with zero where a subnormal among them may become it.</summary>
    public static May Between(float low, float high) {
        if (!float.IsFinite(low) || !float.IsFinite(high)) {
            return Nothing;
        }
        const float Least = 1.17549435e-38f;  // 2^-126, the least normal magnitude
        if (low > 0 && low < Least) {
            low = 0;
        }
        if (high < 0 && high > -Least) {
            high = 0;
        }
        return new(true, true, default, low, high);
    }

    public static May Exactly(float f) => Between(f, f);

    /// <summary>A lane's bits as a device or a constant holds them.</summary>
    public static May FromBits(PType t, uint bits) => t.IsFloat ? Exactly(BitConverter.UInt32BitsToSingle(bits)) : Of(Literals.Value(t.Element, bits));

    /// <summary>Whether a device that gave these bits kept every promise.</summary>
    public bool Allows(PType t, uint bits) {
        if (!Known) {
            return true;
        }
        if (!Real) {
            return Literals.Value(t.Element, bits) == Whole;
        }
        var f = BitConverter.UInt32BitsToSingle(bits);
        return f >= Low && f <= High;  // false for a NaN, and -0 == 0
    }

    /// <summary>What holds whichever of the two it is.</summary>
    public May Or(May o) => !Known || !o.Known ? Nothing
        : Real ? Between(Math.Min(Low, o.Low), Math.Max(High, o.High))
        : Whole == o.Whole ? this : Nothing;

    /// <summary>Whether everything this allows is allowed by <paramref name="o"/>.</summary>
    public bool Within(May o) => !o.Known || (Known && Real == o.Real && (Real ? Low >= o.Low && High <= o.High : Whole == o.Whole));

    /// <summary>The floats between the ends: 1 for an exact one, so a law can say how tight its reference is.</summary>
    public long Width => Real ? Place(High) - Place(Low) + 1 : 1;
    static long Place(float f) => BitConverter.SingleToInt32Bits(f) is var b && b < 0 ? -(long)(b & int.MaxValue) : b;

    public override string ToString() => !Known ? "anything" : !Real ? Whole.ToString() : Low == High ? $"{Low:R}" : $"{Low:R} to {High:R}";

    // ---- the operations

    /// <summary>The floats around an exact value given as a double and what it lacks of it.</summary>
    static (float Down, float Up) Around(double value, double rest) {
        var f = (float)value;
        var side = f > value ? 1 : f < value ? -1 : -Math.Sign(rest);  // f is above, below or at the exact value
        return (side > 0 ? MathF.BitDecrement(f) : f, side < 0 ? MathF.BitIncrement(f) : f);
    }

    /// <summary>The exact sum of two floats as a double and its error (Knuth's TwoSum).</summary>
    static (float Down, float Up) Sum(float a, float b) {
        double x = a, y = b, s = x + y;
        var t = s - x;
        return Around(s, (x - (s - t)) + (y - t));
    }

    /// <summary>The product of two floats is exact in a double: 48 bits of 53, and no exponent leaves its range.</summary>
    static (float Down, float Up) Product(float a, float b) => Around((double)a * b, 0);

    static May Hull(May a, May b, Func<float, float, (float Down, float Up)> f) {
        if (!a.Known || !b.Known) {
            return Nothing;
        }
        var corners = new[] { f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High) };
        return corners.Any(c => !float.IsFinite(c.Down) || !float.IsFinite(c.Up)) ? Nothing : Between(corners.Min(c => c.Down), corners.Max(c => c.Up));
    }

    public static May operator +(May a, May b) => Hull(a, b, Sum);
    public static May operator -(May a, May b) => Hull(a, -b, Sum);
    public static May operator *(May a, May b) => Hull(a, b, Product);
    public static May operator -(May a) => a.Known ? Between(-a.High, -a.Low) : Nothing;

    /// <summary>2.5 units in the last place of the exact quotient: the distance between the floats on its two sides.</summary>
    public static May operator /(May a, May b) {
        const float Least = 1.17549435e-38f, Most = 8.50705917e37f;  // 2^-126 and 2^126
        if (!a.Known || !b.Known || (b.Low <= 0 && b.High >= 0) || Math.Min(Math.Abs(b.Low), Math.Abs(b.High)) < Least || Math.Max(Math.Abs(b.Low), Math.Abs(b.High)) > Most) {
            return Nothing;
        }
        return Hull(a, b, (x, y) => {
            var exact = (double)x / y;  // its own error is 2^-29 of a float's unit, which the reach is widened by
            var below = Math.Abs((float)exact);
            below = below > Math.Abs(exact) ? MathF.BitDecrement(below) : below;
            var reach = 2.5 * ((double)MathF.BitIncrement(below) - below) * (1 + 1e-6);
            return (Down((float)(exact - reach), exact - reach), Up((float)(exact + reach), exact + reach));
        });
    }

    static float Down(float f, double v) => f > v ? MathF.BitDecrement(f) : f;
    static float Up(float f, double v) => f < v ? MathF.BitIncrement(f) : f;

    /// <summary>One of the operands, unchanged.</summary>
    public static May Least(May a, May b) => a.Known && b.Known ? Between(Math.Min(a.Low, b.Low), Math.Min(a.High, b.High)) : Nothing;
    public static May Greatest(May a, May b) => -Least(-a, -b);
    public static May Magnitude(May a) => !a.Known ? Nothing : a.Low >= 0 ? a : a.High <= 0 ? -a : Between(0, Math.Max(-a.Low, a.High));

    /// <summary>A whole number as an float32, correctly rounded either way.</summary>
    public static May Real32(BigInteger n) {
        var (down, up) = Around((double)n, 0);  // 32 bits are exact in a double
        return Between(down, up);
    }

    /// <summary>"And" and "or" of two bools: one side can settle the answer whatever the other is.</summary>
    public static May Both(May a, May b) => a is { Known: true, Whole.IsZero: true } ? a : b is { Known: true, Whole.IsZero: true } ? b : a.Known ? b : Nothing;
    public static May Any(May a, May b) => a is { Known: true, Whole.IsZero: false } ? a : b is { Known: true, Whole.IsZero: false } ? b : a.Known ? b : Nothing;

    /// <summary>A comparison's answer, where every value the two may be gives the same one.</summary>
    public static May Compare(Cmp op, May a, May b) {
        if (!a.Known || !b.Known) {
            return Nothing;
        }
        if (!a.Real) {
            var c = a.Whole.CompareTo(b.Whole);
            return Of(op switch { Cmp.Eq => c == 0, Cmp.Ne => c != 0, Cmp.Lt => c < 0, Cmp.Le => c <= 0, Cmp.Gt => c > 0, _ => c >= 0 } ? 1 : 0);
        }
        bool? answer = op switch {
            Cmp.Lt => a.High < b.Low ? true : a.Low >= b.High ? false : null,
            Cmp.Le => a.High <= b.Low ? true : a.Low > b.High ? false : null,
            Cmp.Gt => a.Low > b.High ? true : a.High <= b.Low ? false : null,
            Cmp.Ge => a.Low >= b.High ? true : a.High < b.Low ? false : null,
            _ => (a.High < b.Low || a.Low > b.High ? false : a.Low == a.High && b.Low == b.High ? true : (bool?)null) is { } same ? same == (op == Cmp.Eq) : null,
        };
        return answer is { } known ? Of(known ? 1 : 0) : Nothing;
    }
}
