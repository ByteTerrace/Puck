using System.Numerics;
using System.Text;

namespace Puck.Maths;

/// <summary>
/// A three-dimensional vector of <see cref="FixedQ4816"/> components. Every operation is integer-only fixed point, so it
/// is deterministic and bit-identical across machines — the basis for reproducible world-space simulation. The
/// <see cref="ToVector3"/> seam converts to single precision for presentation only (it never feeds back into the sim).
/// </summary>
/// <param name="X">The first component.</param>
/// <param name="Y">The second component.</param>
/// <param name="Z">The third component.</param>
public readonly record struct FixedVector3(FixedQ4816 X, FixedQ4816 Y, FixedQ4816 Z)
    : IAdditionOperators<FixedVector3, FixedVector3, FixedVector3>,
      ISubtractionOperators<FixedVector3, FixedVector3, FixedVector3>,
      IMultiplyOperators<FixedVector3, FixedQ4816, FixedVector3>,
      IDivisionOperators<FixedVector3, FixedQ4816, FixedVector3>,
      IUnaryNegationOperators<FixedVector3, FixedVector3>,
      IAdditiveIdentity<FixedVector3, FixedVector3> {
    /// <summary>Gets the additive identity, the zero vector.</summary>
    public static FixedVector3 AdditiveIdentity => default;
    /// <summary>Gets the full-width length, saturating when it exceeds the scalar carrier. Unlike taking the square
    /// root of <see cref="LengthSquared"/>, this rounds only the final raw Q32 root.</summary>
    public FixedQ4816 Length => (TryLength(length: out var length)
        ? length
        : FixedQ4816.MaxValue
    );
    /// <summary>Gets the exact raw Q32 sum of squares rounded once to Q16, saturating when it exceeds the scalar
    /// carrier. Use <see cref="TryLengthSquared"/> when overflow must be distinguished.</summary>
    public FixedQ4816 LengthSquared => (TryLengthSquared(squaredLength: out var squaredLength)
        ? squaredLength
        : FixedQ4816.MaxValue
    );
    /// <summary>Gets the unit vector along the X axis.</summary>
    public static FixedVector3 UnitX => new(
        X: FixedQ4816.One,
        Y: FixedQ4816.Zero,
        Z: FixedQ4816.Zero
    );
    /// <summary>Gets the unit vector along the Y axis.</summary>
    public static FixedVector3 UnitY => new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.One,
        Z: FixedQ4816.Zero
    );
    /// <summary>Gets the unit vector along the Z axis.</summary>
    public static FixedVector3 UnitZ => new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.Zero,
        Z: FixedQ4816.One
    );
    /// <summary>Gets the zero vector.</summary>
    public static FixedVector3 Zero => AdditiveIdentity;

    /// <summary>Gets a component by its axis.</summary>
    /// <param name="axis">The axis: 0 for <see cref="X"/>, 1 for <see cref="Y"/>, 2 for <see cref="Z"/>.</param>
    /// <returns>The component.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="axis"/> is not 0, 1 or 2.</exception>
    public FixedQ4816 this[int axis] => axis switch {
        0 => X,
        1 => Y,
        2 => Z,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(axis)),
    };

    /// <summary>Returns the vector with one component replaced.</summary>
    /// <param name="axis">The axis: 0 for <see cref="X"/>, 1 for <see cref="Y"/>, 2 for <see cref="Z"/>.</param>
    /// <param name="value">The new component.</param>
    /// <returns>This vector with the component of <paramref name="axis"/> set to <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="axis"/> is not 0, 1 or 2.</exception>
    public FixedVector3 With(int axis, FixedQ4816 value) => axis switch {
        0 => (this with { X = value }),
        1 => (this with { Y = value }),
        2 => (this with { Z = value }),
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(axis)),
    };

    /// <summary>Adds two vectors componentwise.</summary>
    /// <param name="left">The first addend.</param>
    /// <param name="right">The second addend.</param>
    /// <returns>The componentwise sum.</returns>
    public static FixedVector3 operator +(FixedVector3 left, FixedVector3 right) =>
        new(
            X: (left.X + right.X),
            Y: (left.Y + right.Y),
            Z: (left.Z + right.Z)
        );
    /// <summary>Adds two vectors componentwise, throwing when any component sum leaves the carrier.</summary>
    /// <param name="left">The first addend.</param>
    /// <param name="right">The second addend.</param>
    /// <returns>The componentwise sum.</returns>
    /// <exception cref="OverflowException">A component sum is outside the representable range. Components are summed
    /// in X, Y, Z order, so the first one that overflows is the one that throws.</exception>
    public static FixedVector3 operator checked +(FixedVector3 left, FixedVector3 right) =>
        new(
            X: checked((left.X + right.X)),
            Y: checked((left.Y + right.Y)),
            Z: checked((left.Z + right.Z))
        );
    /// <summary>Subtracts <paramref name="right"/> from <paramref name="left"/> componentwise.</summary>
    /// <param name="left">The minuend.</param>
    /// <param name="right">The subtrahend.</param>
    /// <returns>The componentwise difference.</returns>
    public static FixedVector3 operator -(FixedVector3 left, FixedVector3 right) =>
        new(
            X: (left.X - right.X),
            Y: (left.Y - right.Y),
            Z: (left.Z - right.Z)
        );
    /// <summary>Subtracts <paramref name="right"/> from <paramref name="left"/> componentwise, throwing when any
    /// component difference leaves the carrier.</summary>
    /// <param name="left">The minuend.</param>
    /// <param name="right">The subtrahend.</param>
    /// <returns>The componentwise difference.</returns>
    /// <exception cref="OverflowException">A component difference is outside the representable range. Components are
    /// subtracted in X, Y, Z order, so the first one that overflows is the one that throws.</exception>
    public static FixedVector3 operator checked -(FixedVector3 left, FixedVector3 right) =>
        new(
            X: checked((left.X - right.X)),
            Y: checked((left.Y - right.Y)),
            Z: checked((left.Z - right.Z))
        );
    /// <summary>Negates a vector componentwise.</summary>
    /// <param name="value">The vector to negate.</param>
    /// <returns>The vector pointing the opposite way, each component negated.</returns>
    public static FixedVector3 operator -(FixedVector3 value) =>
        new(
            X: (-value.X),
            Y: (-value.Y),
            Z: (-value.Z)
        );
    /// <summary>Negates a vector componentwise, throwing when any component has no representable negation.</summary>
    /// <param name="value">The vector to negate.</param>
    /// <returns>The vector pointing the opposite way, each component negated.</returns>
    /// <exception cref="OverflowException">A component is <see cref="FixedQ4816.MinValue"/>. Components are negated
    /// in X, Y, Z order, so the first such component is the one that throws.</exception>
    public static FixedVector3 operator checked -(FixedVector3 value) =>
        new(
            X: checked(-value.X),
            Y: checked(-value.Y),
            Z: checked(-value.Z)
        );
    /// <summary>Scales a vector by a scalar.</summary>
    /// <param name="vector">The vector to scale.</param>
    /// <param name="scalar">The scale factor.</param>
    /// <returns>The scaled vector.</returns>
    public static FixedVector3 operator *(FixedVector3 vector, FixedQ4816 scalar) =>
        new(
            X: (vector.X * scalar),
            Y: (vector.Y * scalar),
            Z: (vector.Z * scalar)
        );
    /// <summary>Scales a vector by a scalar, throwing when any rounded component product leaves the carrier.</summary>
    /// <param name="vector">The vector to scale.</param>
    /// <param name="scalar">The scale factor.</param>
    /// <returns>The scaled vector, each component rounded to nearest with ties to even.</returns>
    /// <exception cref="OverflowException">A rounded component product is outside the representable range. Components
    /// are scaled in X, Y, Z order, so the first one that overflows is the one that throws.</exception>
    public static FixedVector3 operator checked *(FixedVector3 vector, FixedQ4816 scalar) =>
        new(
            X: checked((vector.X * scalar)),
            Y: checked((vector.Y * scalar)),
            Z: checked((vector.Z * scalar))
        );
    /// <summary>Divides a vector by a scalar componentwise.</summary>
    /// <param name="vector">The dividend vector.</param>
    /// <param name="scalar">The divisor.</param>
    /// <returns>The vector with each component divided by <paramref name="scalar"/> — genuine per-component division rounded to nearest, more accurate than multiplying by a reciprocal.</returns>
    /// <exception cref="System.DivideByZeroException"><paramref name="scalar"/> is zero.</exception>
    public static FixedVector3 operator /(FixedVector3 vector, FixedQ4816 scalar) =>
        new(
            X: (vector.X / scalar),
            Y: (vector.Y / scalar),
            Z: (vector.Z / scalar)
        );

    private static long NudgeOffMinValue(long raw) =>
        ((raw == long.MinValue)
            ? (raw + 1L)
            : raw
        );
    /// <summary>Prints the three declared components, and nothing derived from them.</summary>
    /// <param name="builder">The builder the record's <c>ToString</c> assembles into.</param>
    /// <returns><see langword="true"/>, because a member was written.</returns>
    /// <remarks>Hand-written because the compiler-synthesized body walks every public readable instance property — the saturating <see cref="Length"/> and <see cref="LengthSquared"/> included — which would run the full norm computation on every format and print the saturation sentinel <see cref="FixedQ4816.MaxValue"/> in the position of a measured length.</remarks>
    private bool PrintMembers(StringBuilder builder) {
        builder.Append(value: "X = ");
        builder.Append(value: X.ToString());
        builder.Append(value: ", Y = ");
        builder.Append(value: Y.ToString());
        builder.Append(value: ", Z = ");
        builder.Append(value: Z.ToString());

        return true;
    }

    /// <summary>Takes the absolute value of each component.</summary>
    /// <param name="value">The vector whose components are made non-negative.</param>
    /// <returns>The vector of <see cref="FixedQ4816.Abs"/> applied to each component.</returns>
    /// <exception cref="OverflowException">A component is <see cref="FixedQ4816.MinValue"/>, whose magnitude is
    /// unrepresentable.</exception>
    public static FixedVector3 Abs(FixedVector3 value) =>
        new(
            X: FixedQ4816.Abs(value: value.X),
            Y: FixedQ4816.Abs(value: value.Y),
            Z: FixedQ4816.Abs(value: value.Z)
        );
    /// <summary>Restricts each component to the inclusive range its bounds' matching components give.</summary>
    /// <param name="value">The vector to clamp.</param>
    /// <param name="minimum">The inclusive lower bound, per component.</param>
    /// <param name="maximum">The inclusive upper bound, per component.</param>
    /// <returns>The vector of <see cref="FixedQ4816.Clamp"/> applied to each component.</returns>
    /// <exception cref="ArgumentException">A component of <paramref name="minimum"/> is greater than the matching
    /// component of <paramref name="maximum"/>.</exception>
    public static FixedVector3 Clamp(FixedVector3 value, FixedVector3 minimum, FixedVector3 maximum) =>
        new(
            X: FixedQ4816.Clamp(
                value: value.X,
                minimum: minimum.X,
                maximum: maximum.X
            ),
            Y: FixedQ4816.Clamp(
                value: value.Y,
                minimum: minimum.Y,
                maximum: maximum.Y
            ),
            Z: FixedQ4816.Clamp(
                value: value.Z,
                minimum: minimum.Z,
                maximum: maximum.Z
            )
        );
    /// <summary>The cross product of two vectors — integer-only, deterministic.</summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The vector cross product — the wedge product <c>left ∧ right</c> read as an axis
    /// (see <see cref="FixedVector2.Wedge"/> for the planar case). Each component accumulates two Q32 products and
    /// rounds once to Q16.</returns>
    public static FixedVector3 Cross(FixedVector3 left, FixedVector3 right) {
        const ulong NarrowLimit = (1UL << 31);
        var combinedMagnitude = FusedArithmetic.RawMagnitude(value: left.X.Value) |
                                 FusedArithmetic.RawMagnitude(value: left.Y.Value) |
                                 FusedArithmetic.RawMagnitude(value: left.Z.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.X.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.Y.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.Z.Value);

        if (combinedMagnitude < NarrowLimit) {
            return new(
                X: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((left.Y.Value * right.Z.Value) - (left.Z.Value * right.Y.Value))))),
                Y: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((left.Z.Value * right.X.Value) - (left.X.Value * right.Z.Value))))),
                Z: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((left.X.Value * right.Y.Value) - (left.Y.Value * right.X.Value)))))
            );
        }

        return new(
            X: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((((Int128)left.Y.Value) * right.Z.Value) - (((Int128)left.Z.Value) * right.Y.Value))))),
            Y: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((((Int128)left.Z.Value) * right.X.Value) - (((Int128)left.X.Value) * right.Z.Value))))),
            Z: FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(((((Int128)left.X.Value) * right.Y.Value) - (((Int128)left.Y.Value) * right.X.Value)))))
        );
    }
    /// <summary>Divides one vector by another componentwise.</summary>
    /// <param name="left">The dividend vector.</param>
    /// <param name="right">The divisor vector.</param>
    /// <returns>The vector of <see cref="FixedQ4816"/> quotients, each rounded to nearest with ties to even and
    /// wrapping on overflow, exactly as the scalar <c>/</c> operator does.</returns>
    /// <exception cref="DivideByZeroException">A component of <paramref name="right"/> is zero.</exception>
    public static FixedVector3 Divide(FixedVector3 left, FixedVector3 right) =>
        new(
            X: (left.X / right.X),
            Y: (left.Y / right.Y),
            Z: (left.Z / right.Z)
        );
    /// <summary>The dot product of two vectors — integer-only, deterministic.</summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The scalar dot product, with all three Q32 products accumulated before a single Q16 rounding.</returns>
    public static FixedQ4816 Dot(FixedVector3 left, FixedVector3 right) {
        const ulong NarrowLimit = (1UL << 30);
        var combinedMagnitude = FusedArithmetic.RawMagnitude(value: left.X.Value) |
                                 FusedArithmetic.RawMagnitude(value: left.Y.Value) |
                                 FusedArithmetic.RawMagnitude(value: left.Z.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.X.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.Y.Value) |
                                 FusedArithmetic.RawMagnitude(value: right.Z.Value);

        if (combinedMagnitude < NarrowLimit) {
            return FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(
                (((left.X.Value * right.X.Value) + (left.Y.Value * right.Y.Value)) + (left.Z.Value * right.Z.Value)))));
        }

        return FixedQ4816.FromRawBits(value: FixedQ4816.RoundProductSum(productSum: unchecked(
            (((((Int128)left.X.Value) * right.X.Value) +
            (((Int128)left.Y.Value) * right.Y.Value)) +
            (((Int128)left.Z.Value) * right.Z.Value)))));
    }
    /// <summary>Returns the parameter of <paramref name="point"/>'s projection onto the segment from the origin to
    /// <paramref name="segment"/>, <c>clamp(dot(point, segment) / dot(segment, segment), 0, 1)</c>, with both dot products
    /// exact and one rounding.</summary>
    /// <param name="point">The point, relative to the segment's start.</param>
    /// <param name="segment">The segment's end, relative to its start.</param>
    /// <returns>The clamped parameter in <c>[0, 1]</c>; zero for a zero <paramref name="segment"/>.</returns>
    /// <remarks>Dividing the carrier-rounded dot products keeps only <c>2^-16</c> of each: a centimetre segment's
    /// squared length is a few dozen raws, so its parameter would move by a few percent.</remarks>
    public static FixedQ4816 SegmentParameter(FixedVector3 point, FixedVector3 segment) {
        static (bool Negative, UInt128 Magnitude) DotOf(FixedVector3 left, FixedVector3 right) {
            var pair = FusedArithmetic.AddProducts(firstLeft: left.X.Value, firstRight: right.X.Value, secondLeft: left.Y.Value, secondRight: right.Y.Value);
            var third = FusedArithmetic.Product(left: left.Z.Value, right: right.Z.Value);

            return FusedArithmetic.CombineSigned(firstMagnitude: pair.Magnitude, firstNegative: pair.Negative, secondMagnitude: third.Magnitude, secondNegative: third.Negative);
        }

        return FusedArithmetic.ClampedUnitQuotient(denominator: DotOf(left: segment, right: segment).Magnitude, numerator: DotOf(left: point, right: segment));
    }
    /// <summary>Intersects the ray <c>origin + t·direction</c>, <c>t ≥ 0</c>, with the plane through
    /// <paramref name="planePoint"/> whose normal is <paramref name="planeNormal"/> — integer-only, deterministic.</summary>
    /// <param name="origin">The ray's origin.</param>
    /// <param name="direction">The ray's direction; it need not be unit length, and <paramref name="distance"/> is
    /// measured in multiples of it.</param>
    /// <param name="planePoint">Any point on the plane.</param>
    /// <param name="planeNormal">The plane's normal; it need not be unit length, and either orientation names the same
    /// plane.</param>
    /// <param name="distance">The ray parameter <c>t</c> of the hit when this returns <see langword="true"/>, zero
    /// otherwise: <c>n / d</c> rounded once to nearest with ties to even, where <c>n</c> is
    /// <see cref="Dot"/><c>(planePoint − origin, planeNormal)</c> (the difference wrapping as the <c>-</c> operator
    /// does) and <c>d</c> is <see cref="Dot"/><c>(direction, planeNormal)</c>.</param>
    /// <returns><see langword="false"/> when <c>d</c> is zero (the ray runs parallel to the plane, or a vector is
    /// zero), when the exact quotient <c>n / d</c> is negative (the plane lies behind the origin), or when the rounded
    /// quotient leaves the carrier; <see langword="true"/> otherwise, including an origin on the plane
    /// (<c>t = 0</c>).</returns>
    public static bool TryIntersectPlane(FixedVector3 origin, FixedVector3 direction, FixedVector3 planePoint, FixedVector3 planeNormal, out FixedQ4816 distance) {
        var denominator = Dot(
            left: direction,
            right: planeNormal
        ).Value;
        var numerator = Dot(
            left: (planePoint - origin),
            right: planeNormal
        ).Value;

        distance = FixedQ4816.Zero;

        if (
            (denominator == 0L) ||
            ((numerator != 0L) && ((numerator < 0L) != (denominator < 0L)))
        ) {
            return false;
        }
        if (
            !FusedArithmetic.TryDivideMagnitudeRounded(
                denominatorMagnitude: FusedArithmetic.RawMagnitude(value: denominator),
                fractionBitCount: FixedQ4816.FractionBitCount,
                numeratorMagnitude: FusedArithmetic.RawMagnitude(value: numerator),
                quotient: out var magnitude
            ) ||
            !FusedArithmetic.TryNarrowSignedMagnitude(
                magnitude: magnitude,
                negative: false,
                result: out var raw
            )
        ) {
            return false;
        }

        distance = FixedQ4816.FromRawBits(value: raw);

        return true;
    }
    /// <summary>Converts a single-precision <see cref="System.Numerics.Vector3"/> componentwise into fixed point —
    /// the inbound counterpart of <see cref="ToVector3"/>, and the ONE door an authored or renderer-side float takes
    /// into the deterministic world, so the rounding a caller gets is not a per-caller decision.</summary>
    /// <param name="value">The vector to convert.</param>
    /// <returns>The nearest fixed-point vector, each component rounded to nearest with ties to even by
    /// <see cref="FixedQ4816.FromDouble"/>, saturating at the carrier's extremes; a not-a-number component
    /// becomes zero.</returns>
    public static FixedVector3 FromVector3(System.Numerics.Vector3 value) =>
        new(
            X: FixedQ4816.FromDouble(value: value.X),
            Y: FixedQ4816.FromDouble(value: value.Y),
            Z: FixedQ4816.FromDouble(value: value.Z)
        );
    /// <summary>Linearly interpolates each component from <paramref name="from"/> to <paramref name="to"/> by <paramref name="amount"/>.</summary>
    /// <param name="from">The vector returned when <paramref name="amount"/> is zero.</param>
    /// <param name="to">The vector returned when <paramref name="amount"/> is one.</param>
    /// <param name="amount">The interpolation fraction; values outside <c>[0, 1]</c> extrapolate.</param>
    /// <returns>The componentwise <see cref="FixedQ4816.Lerp"/> — exactly <paramref name="from"/> at zero and <paramref name="to"/> at one.</returns>
    public static FixedVector3 Lerp(FixedVector3 from, FixedVector3 to, FixedQ4816 amount) =>
        new(
            X: FixedQ4816.Lerp(
                from: from.X,
                to: to.X,
                amount: amount
            ),
            Y: FixedQ4816.Lerp(
                from: from.Y,
                to: to.Y,
                amount: amount
            ),
            Z: FixedQ4816.Lerp(
                from: from.Z,
                to: to.Z,
                amount: amount
            )
        );
    /// <summary>Takes the greater of each pair of matching components.</summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The vector of <see cref="FixedQ4816.Max"/> applied to each component pair.</returns>
    public static FixedVector3 Max(FixedVector3 left, FixedVector3 right) =>
        new(
            X: FixedQ4816.Max(
                x: left.X,
                y: right.X
            ),
            Y: FixedQ4816.Max(
                x: left.Y,
                y: right.Y
            ),
            Z: FixedQ4816.Max(
                x: left.Z,
                y: right.Z
            )
        );
    /// <summary>Takes the lesser of each pair of matching components.</summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The vector of <see cref="FixedQ4816.Min"/> applied to each component pair.</returns>
    public static FixedVector3 Min(FixedVector3 left, FixedVector3 right) =>
        new(
            X: FixedQ4816.Min(
                x: left.X,
                y: right.X
            ),
            Y: FixedQ4816.Min(
                x: left.Y,
                y: right.Y
            ),
            Z: FixedQ4816.Min(
                x: left.Z,
                y: right.Z
            )
        );
    /// <summary>Takes the greatest of a vector's three components.</summary>
    /// <param name="value">The vector to read.</param>
    /// <returns>The largest of <see cref="X"/>, <see cref="Y"/> and <see cref="Z"/>.</returns>
    public static FixedQ4816 MaxComponent(FixedVector3 value) =>
        FixedQ4816.Max(
            x: value.X,
            y: FixedQ4816.Max(
                x: value.Y,
                y: value.Z
            )
        );
    /// <summary>Sums the magnitudes of a vector's three components, its L1 norm. No component of the vector under any
    /// rotation exceeds it, so it bounds how far a turned offset reaches along any axis without the rotation.</summary>
    /// <param name="value">The vector to read.</param>
    /// <returns><c>|X| + |Y| + |Z|</c>, saturated at <see cref="FixedQ4816.MaxValue"/>.</returns>
    /// <exception cref="OverflowException">A component is <see cref="FixedQ4816.MinValue"/>, whose magnitude is
    /// unrepresentable.</exception>
    public static FixedQ4816 L1Norm(FixedVector3 value) => FixedSaturate.Add(
        left: FixedSaturate.Add(left: FixedQ4816.Abs(value: value.X), right: FixedQ4816.Abs(value: value.Y)),
        right: FixedQ4816.Abs(value: value.Z)
    );
    /// <summary>Moves a vector toward a target by no more than a non-negative distance.</summary>
    /// <param name="current">The current vector.</param>
    /// <param name="target">The target vector.</param>
    /// <param name="maxDelta">The greatest distance to move.</param>
    /// <returns>The target when it is within range; otherwise, the point <paramref name="maxDelta"/> toward it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDelta"/> is negative.</exception>
    /// <remarks>Ordering is read per axis from the two raw carrier readings directly, in the unsigned 64-bit domain —
    /// never from a componentwise <c>target − current</c>, whose true per-axis magnitude can exceed what the signed
    /// 64-bit carrier can hold even though both endpoints are individually representable (the opposing carrier
    /// extremes, for instance). Whenever every axis separation fits the signed carrier, the ordinary
    /// delta/<see cref="Length"/> path below is exact and bit-for-bit identical to comparing the componentwise
    /// difference directly. Only when some axis separation does not fit does this fall back to a widened-domain step: a
    /// single axis separation that already exceeds a representable <paramref name="maxDelta"/> (whose raw is at most
    /// <see cref="long.MaxValue"/>) refutes landing outright, since the 3D distance can only be at least as large as
    /// its largest axis component.</remarks>
    public static FixedVector3 MoveToward(FixedVector3 current, FixedVector3 target, FixedQ4816 maxDelta) {
        // The parameter name is passed explicitly: the throw helper's caller-argument expression would otherwise report
        // the literal string "maxDelta.Value", a property expression rather than a parameter of this method.
        ArgumentOutOfRangeException.ThrowIfNegative(
            value: maxDelta.Value,
            paramName: nameof(maxDelta)
        );

        var (separationX, targetGreaterX) = FixedVectorMath.RawSeparation(
            currentRaw: current.X.Value,
            targetRaw: target.X.Value
        );
        var (separationY, targetGreaterY) = FixedVectorMath.RawSeparation(
            currentRaw: current.Y.Value,
            targetRaw: target.Y.Value
        );
        var (separationZ, targetGreaterZ) = FixedVectorMath.RawSeparation(
            currentRaw: current.Z.Value,
            targetRaw: target.Z.Value
        );
        var maxSeparation = Math.Max(
            val1: separationX,
            val2: Math.Max(
                val1: separationY,
                val2: separationZ
            )
        );

        if (maxSeparation <= ((ulong)long.MaxValue)) {
            var delta = (target - current);
            var distance = delta.Length;

            return (((distance <= maxDelta) || (distance <= FixedQ4816.Zero))
                ? target
                : (current + ((delta / distance) * maxDelta))
            );
        }

        // Some axis separation exceeds what the signed 64-bit carrier can hold, so it also exceeds every
        // representable maxDelta.Value (at most long.MaxValue) — landing is therefore impossible, and the step is a
        // proportional share of maxDelta along the unit direction of the (halved, to fit the sign/magnitude
        // reconstruction) per-axis separations. The addition below cannot overflow: the true separation on every axis
        // that moves is strictly larger than that axis's own step, so the landed point stays strictly between
        // current and target on the real line, a range both endpoints already witness is representable.
        var dx = FusedArithmetic.WrapSignedMagnitude(
            magnitude: (separationX >> 1),
            negative: !targetGreaterX
        );
        var dy = FusedArithmetic.WrapSignedMagnitude(
            magnitude: (separationY >> 1),
            negative: !targetGreaterY
        );
        var dz = FusedArithmetic.WrapSignedMagnitude(
            magnitude: (separationZ >> 1),
            negative: !targetGreaterZ
        );

        var (unitX, unitY, unitZ) = FixedVectorMath.Normalize(
            x: dx,
            y: dy,
            z: dz
        );
        var stepX = (FixedQ4816.FromRawBits(value: unitX) * maxDelta);
        var stepY = (FixedQ4816.FromRawBits(value: unitY) * maxDelta);
        var stepZ = (FixedQ4816.FromRawBits(value: unitZ) * maxDelta);

        return new(
            X: (current.X + stepX),
            Y: (current.Y + stepY),
            Z: (current.Z + stepZ)
        );
    }
    /// <summary>Multiplies two vectors componentwise (the Hadamard product).</summary>
    /// <param name="left">The first factor.</param>
    /// <param name="right">The second factor.</param>
    /// <returns>The vector of <see cref="FixedQ4816"/> products, each rounded to nearest with ties to even and
    /// wrapping on overflow, exactly as the scalar <c>*</c> operator does.</returns>
    public static FixedVector3 Multiply(FixedVector3 left, FixedVector3 right) =>
        new(
            X: (left.X * right.X),
            Y: (left.Y * right.Y),
            Z: (left.Z * right.Z)
        );
    /// <summary>Normalizes the vector to Q16 unit length at every representable input scale. The calculation applies
    /// one common power-of-two scale before its exact sum of squares, so tiny directions do not disappear and extreme
    /// directions do not overflow. Zero normalizes to <see cref="Zero"/>.</summary>
    /// <returns>The unit-length vector along the same direction, or <see cref="Zero"/> when this vector is zero.</returns>
    public FixedVector3 Normalize() {
        var (x, y, z) = FixedVectorMath.Normalize(
            x: X.Value,
            y: Y.Value,
            z: Z.Value
        );

        if ((x | y | z) == 0L) {
            return Zero;
        }

        return new(
            X: FixedQ4816.FromRawBits(value: x),
            Y: FixedQ4816.FromRawBits(value: y),
            Z: FixedQ4816.FromRawBits(value: z)
        );
    }
    /// <summary>Builds an orthonormal basis with <paramref name="normal"/> as its third axis: two mutually
    /// perpendicular tangent directions, deterministic in the input raws.</summary>
    /// <param name="normal">The axis the two tangents are built perpendicular to. Not required to be unit — the
    /// branch selection below does not depend on it, though a non-unit input leaves <paramref name="tangent2"/>
    /// scaled by its magnitude (see remarks).</param>
    /// <param name="tangent1">The first tangent, unit length whenever <paramref name="normal"/> is non-zero.</param>
    /// <param name="tangent2">The second tangent, <c><see cref="Cross"/>(tangent1, normal)</c> — perpendicular to
    /// both <paramref name="tangent1"/> and <paramref name="normal"/>, but not renormalized.</param>
    /// <remarks>Branches on which axis component of <paramref name="normal"/> has the smallest magnitude and crosses
    /// that axis with <paramref name="normal"/> to build <paramref name="tangent1"/>, then normalizes — the same
    /// deterministic perpendicular construction <see cref="FixedQuaternion.FromTo"/> uses for exactly antiparallel
    /// inputs, factored out here so both callers share one implementation. When <paramref name="normal"/> is unit,
    /// <paramref name="tangent2"/> is unit too, to within the fused-rounding envelope <see cref="Cross"/> already
    /// carries; when it is not, <paramref name="tangent2"/>'s magnitude tracks <paramref name="normal"/>'s. The
    /// branch boundary is a discontinuity in which axis pair is CHOSEN, not a claim that the chosen vectors vary
    /// continuously across it.</remarks>
    public static void OrthonormalBasis(FixedVector3 normal, out FixedVector3 tangent1, out FixedVector3 tangent2) {
        // FixedQ4816.Abs throws at MinValue, whose magnitude has no representable positive counterpart; the branch
        // selection only ever COMPARES magnitudes, so the unsigned face is both sufficient and total.
        var absX = FusedArithmetic.RawMagnitude(value: normal.X.Value);
        var absY = FusedArithmetic.RawMagnitude(value: normal.Y.Value);
        var absZ = FusedArithmetic.RawMagnitude(value: normal.Z.Value);
        // MinValue negates to itself under unchecked wraparound — the one raw value whose sign a wrap gets wrong
        // rather than merely saturating its magnitude. Nudging it one raw unit off MinValue before any of the three
        // negations below changes a legitimate near-unit normal by nothing measurable and keeps every negation exact.
        var negatable = new FixedVector3(
            X: FixedQ4816.FromRawBits(value: NudgeOffMinValue(raw: normal.X.Value)),
            Y: FixedQ4816.FromRawBits(value: NudgeOffMinValue(raw: normal.Y.Value)),
            Z: FixedQ4816.FromRawBits(value: NudgeOffMinValue(raw: normal.Z.Value))
        );

        tangent1 = (((absX <= absY) && (absX <= absZ))
            ? new FixedVector3(
                X: FixedQ4816.Zero,
                Y: negatable.Z,
                Z: -negatable.Y
            )
            : ((absY <= absZ)
                ? new FixedVector3(
                    X: -negatable.Z,
                    Y: FixedQ4816.Zero,
                    Z: negatable.X
                )
                : new FixedVector3(
                    X: negatable.Y,
                    Y: -negatable.X,
                    Z: FixedQ4816.Zero
                ))).Normalize();
        tangent2 = Cross(
            left: tangent1,
            right: normal
        );
    }
    /// <summary>Rounds each component to the nearest whole number, ties to even.</summary>
    /// <param name="value">The vector to round.</param>
    /// <returns>The vector of <see cref="FixedQ4816.Round"/> applied to each component.</returns>
    /// <exception cref="OverflowException">A rounded component exceeds <see cref="FixedQ4816.MaxValue"/>.</exception>
    public static FixedVector3 Round(FixedVector3 value) =>
        new(
            X: FixedQ4816.Round(value: value.X),
            Y: FixedQ4816.Round(value: value.Y),
            Z: FixedQ4816.Round(value: value.Z)
        );
    /// <summary>Converts to a single-precision <see cref="System.Numerics.Vector3"/> for presentation (the renderer).</summary>
    /// <returns>The nearest single-precision vector; precision may be lost for large magnitudes.</returns>
    public System.Numerics.Vector3 ToVector3() =>
        new(
            x: ((float)X),
            y: ((float)Y),
            z: ((float)Z)
        );
    /// <summary>Folds the vector's raw components into a running hash, X, Y then Z.</summary>
    /// <param name="hash">The running hash, advanced in place.</param>
    public void AppendHash(ref ProbeHash hash) {
        hash.Add(value: X.Value);
        hash.Add(value: Y.Value);
        hash.Add(value: Z.Value);
    }
    /// <summary>Returns whether the vector lies within a sphere of the given radius: the exact predicate
    /// <c>|d|² ≤ r²</c> on the raw sums of squares, without a square root and without rounding.</summary>
    /// <param name="radius">The sphere's radius.</param>
    /// <returns><see langword="true"/> when the exact squared length is at most <c>radius²</c>; always
    /// <see langword="false"/> for a negative radius.</returns>
    /// <remarks>Both sides stay below <c>2¹²⁸</c>, so the compare is exact for every vector and radius. This is the
    /// geometric test itself, not the rounded <see cref="Length"/> compared with the radius: a vector whose exact
    /// length is a hair past the radius is outside here even where its nearest Q16 length equals the radius.</remarks>
    public bool IsWithin(FixedQ4816 radius) =>
        FixedVectorMath.IsMagnitudeAtMost(
            bound: radius.Value,
            x: X.Value,
            y: Y.Value,
            z: Z.Value
        );
    /// <summary>Returns whether this offset lies inside the closed cone about <paramref name="forward"/> whose
    /// half-angle has the cosine <paramref name="cosineHalfAngle"/>: <c>offset · f̂ ≥ |offset| · cos θ</c>, with
    /// <c>f̂</c> the normalized forward.</summary>
    /// <param name="forward">The cone's axis, of any non-zero length; a zero axis names no cone.</param>
    /// <param name="cosineHalfAngle">The cosine of the half-angle, clamped to <c>[−1, 1]</c>; a negative cosine is a
    /// cone wider than a quarter turn, <c>−1</c> admits every offset and <c>1</c> only the axis ray.</param>
    /// <returns><see langword="true"/> when the offset is inside or on the cone, the apex (a zero offset) included;
    /// <see langword="false"/> for a zero <paramref name="forward"/>.</returns>
    /// <remarks>Decided as <c>(offset · forward)·2¹⁶ ≥ cos θ · √(|offset|²·|forward|²)</c> on exact integers — the
    /// squares compared as exact 256-bit products with the signs handled first — so the answer is exact whenever every
    /// component of both vectors is below <c>2³¹</c> raw in magnitude. Above that, each vector is first scaled down
    /// by its own power of two with one rounding per component, which is the one approximation: an offset far beyond
    /// 32768 units can be misjudged within that rounding of the cone's surface. A caller that must exclude itself
    /// does so by identity, never by the cone.</remarks>
    public bool IsWithinCone(FixedVector3 forward, FixedQ4816 cosineHalfAngle) =>
        FixedVectorMath.IsWithinCone(
            cosine: cosineHalfAngle.Value,
            fx: forward.X.Value,
            fy: forward.Y.Value,
            fz: forward.Z.Value,
            ox: X.Value,
            oy: Y.Value,
            oz: Z.Value
        );
    /// <summary>Removes this vector's component along a unit axis.</summary>
    /// <param name="unitAxis">The axis to reject from, which must be unit length.</param>
    /// <returns><c>v − axis·(v·axis)</c>: the rounded <see cref="Dot"/>, then the axis scaled by it (one rounding
    /// per component), subtracted componentwise.</returns>
    public FixedVector3 RejectFrom(FixedVector3 unitAxis) =>
        (this - (unitAxis * Dot(
            left: this,
            right: unitAxis
        )));
    /// <summary>Moves this vector along a unit axis until it lies in a plane: the oblique projection, which keeps every
    /// part of the vector across the axis. A body held on walkable ground follows it this way along its up, so the
    /// planar motion it drives is the same down a slope as up one, where <see cref="RejectFrom"/> along the plane's
    /// tilted normal would take some of it away.</summary>
    /// <param name="unitNormal">The plane's normal, which must be unit length.</param>
    /// <param name="unitAxis">The axis to move along, which must be unit length.</param>
    /// <returns><c>v − axis·((v·n)/(axis·n))</c>: the rounded <see cref="Dot"/>s, their quotient, then the axis scaled by
    /// it (one rounding per component), subtracted componentwise; this vector unchanged when the axis lies in the plane
    /// (a zero <c>axis·n</c>), which no movement along the axis reaches.</returns>
    public FixedVector3 ProjectOntoPlaneAlong(FixedVector3 unitNormal, FixedVector3 unitAxis) {
        var rise = Dot(
            left: unitAxis,
            right: unitNormal
        );

        return ((rise == FixedQ4816.Zero)
            ? this
            : (this - (unitAxis * (Dot(left: this, right: unitNormal) / rise))));
    }
    /// <summary>Removes the part of this vector's component along a unit axis that exceeds a bound, keeping every other
    /// part: a one-sided <see cref="RejectFrom"/>. Contact responses remove a velocity's approach to a surface with the
    /// inward axis (the negated surface normal) and a zero bound, which leaves a separating velocity untouched.</summary>
    /// <param name="unitAxis">The axis to limit along, which must be unit length.</param>
    /// <param name="maximum">The greatest component allowed along <paramref name="unitAxis"/>.</param>
    /// <returns>This vector unchanged when its rounded <see cref="Dot"/> with the axis is at most
    /// <paramref name="maximum"/>; otherwise <c>v − axis·(v·axis − maximum)</c>, the axis scaled by the excess with one
    /// rounding per component.</returns>
    public FixedVector3 LimitAlong(FixedVector3 unitAxis, FixedQ4816 maximum) {
        var along = Dot(
            left: this,
            right: unitAxis
        );

        return ((along > maximum)
            ? (this - (unitAxis * (along - maximum)))
            : this);
    }
    /// <summary>Removes this vector's component along a unit axis and normalizes what remains, producing its length
    /// in the same pass.</summary>
    /// <param name="unitAxis">The axis to reject from, which must be unit length.</param>
    /// <param name="unit">The unit vector along the rejection when this returns <see langword="true"/>;
    /// <see cref="Zero"/> otherwise.</param>
    /// <param name="length">The rejection's length, rounded once to nearest, when this returns <see langword="true"/>;
    /// <see cref="FixedQ4816.Zero"/> otherwise.</param>
    /// <returns><see langword="false"/> when the rejection is zero (the vector lies along the axis) or when its length
    /// does not fit the carrier.</returns>
    /// <remarks>Built over <see cref="FixedVectorMath.TryNormalizeWithMagnitude"/>: one root serves both the unit
    /// direction and the length, where dividing the rejection by its separately rounded length would round every
    /// component against an already rounded divisor.</remarks>
    public bool TryRejectNormalized(FixedVector3 unitAxis, out FixedVector3 unit, out FixedQ4816 length) {
        var rejected = RejectFrom(unitAxis: unitAxis);

        if (
            !FixedVectorMath.TryNormalizeWithMagnitude(
                rawMagnitude: out var rawMagnitude,
                unitX: out var x,
                unitY: out var y,
                unitZ: out var z,
                x: rejected.X.Value,
                y: rejected.Y.Value,
                z: rejected.Z.Value
            ) ||
            (rawMagnitude > ((ulong)long.MaxValue))
        ) {
            unit = Zero;
            length = FixedQ4816.Zero;
            return false;
        }

        unit = new(
            X: FixedQ4816.FromRawBits(value: x),
            Y: FixedQ4816.FromRawBits(value: y),
            Z: FixedQ4816.FromRawBits(value: z)
        );
        length = FixedQ4816.FromRawBits(value: ((long)rawMagnitude));
        return true;
    }
    /// <summary>Shortens the vector to a length of at most <paramref name="maximum"/>, keeping its direction.</summary>
    /// <param name="maximum">The greatest length allowed.</param>
    /// <returns>This vector unchanged when <see cref="IsWithin"/> admits it at <paramref name="maximum"/>; otherwise
    /// <see cref="WithLength"/> at <paramref name="maximum"/>, whose length never exceeds it.</returns>
    public FixedVector3 ClampLength(FixedQ4816 maximum) =>
        (IsWithin(radius: maximum)
            ? this
            : WithLength(length: maximum));
    /// <summary>Shortens this vector only when its exact length exceeds another vector's exact length.</summary>
    /// <param name="maximum">The vector supplying the length bound.</param>
    /// <returns>This vector when already within the bound; otherwise a vector rounded toward zero within it.</returns>
    public FixedVector3 ClampLength(FixedVector3 maximum) {
        static UInt128 Squared(FixedVector3 value) => FusedArithmetic.SquareMagnitude(value.X.Value) +
            FusedArithmetic.SquareMagnitude(value.Y.Value) + FusedArithmetic.SquareMagnitude(value.Z.Value);
        var squared = Squared(maximum);
        if (Squared(this) <= squared) { return this; }
        var length = maximum.Length;
        if (FusedArithmetic.SquareMagnitude(length.Value) > squared) { length -= FixedQ4816.Epsilon; }
        return WithLength(length: length);
    }
    /// <summary>Rescales the vector to a length of at most <paramref name="length"/> along its own direction, each
    /// component rounded toward zero.</summary>
    /// <param name="length">The length to scale to.</param>
    /// <returns>The vector along this direction whose exact length never exceeds <paramref name="length"/>, each
    /// component within one raw (plus <c>2⁻⁴⁵</c> of its magnitude) below the exact scaled component; <see cref="Zero"/>
    /// for a zero vector or a non-positive length.</returns>
    /// <remarks>The exact sum of squares is rooted up and each component is truncated toward zero, so the bound holds
    /// by direction, never by a repair after a nearest rounding — where <c>(v / v.Length) * length</c> rounds three
    /// times and can land above the length it was asked for.</remarks>
    public FixedVector3 WithLength(FixedQ4816 length) {
        var (x, y, z) = FixedVectorMath.WithLengthTowardZero(
            length: length.Value,
            x: X.Value,
            y: Y.Value,
            z: Z.Value
        );

        return new(
            X: FixedQ4816.FromRawBits(value: x),
            Y: FixedQ4816.FromRawBits(value: y),
            Z: FixedQ4816.FromRawBits(value: z)
        );
    }
    /// <summary>Adds two vectors componentwise, refusing rather than wrapping when a component sum leaves the carrier.</summary>
    /// <param name="left">The first addend.</param>
    /// <param name="right">The second addend.</param>
    /// <param name="sum">The componentwise sum when this returns <see langword="true"/>; <see cref="Zero"/> otherwise.</param>
    /// <returns><see langword="false"/> when any component's exact sum, formed in <see cref="Int128"/>, lies outside
    /// the signed 64-bit raw.</returns>
    public static bool TryAdd(FixedVector3 left, FixedVector3 right, out FixedVector3 sum) =>
        TryNarrowLanes(
            result: out sum,
            x: (((Int128)left.X.Value) + right.X.Value),
            y: (((Int128)left.Y.Value) + right.Y.Value),
            z: (((Int128)left.Z.Value) + right.Z.Value)
        );
    /// <summary>Subtracts <paramref name="right"/> from <paramref name="left"/> componentwise, refusing rather than
    /// wrapping when a component difference leaves the carrier.</summary>
    /// <param name="left">The minuend.</param>
    /// <param name="right">The subtrahend.</param>
    /// <param name="difference">The componentwise difference when this returns <see langword="true"/>;
    /// <see cref="Zero"/> otherwise.</param>
    /// <returns><see langword="false"/> when any component's exact difference, formed in <see cref="Int128"/>, lies
    /// outside the signed 64-bit raw.</returns>
    public static bool TrySubtract(FixedVector3 left, FixedVector3 right, out FixedVector3 difference) =>
        TryNarrowLanes(
            result: out difference,
            x: (((Int128)left.X.Value) - right.X.Value),
            y: (((Int128)left.Y.Value) - right.Y.Value),
            z: (((Int128)left.Z.Value) - right.Z.Value)
        );
    /// <summary>Returns the yaw of this facing under the engine's −Z-forward convention: zero facing −Z, a positive
    /// yaw turning left about +Y.</summary>
    /// <returns><c>Atan2(−X, −Z)</c> in fixed-point radians, in <c>(−π, π]</c>; zero for a vector with no planar part.</returns>
    public FixedQ4816 Yaw() =>
        FixedQ4816.Atan2(
            x: -Z,
            y: -X
        );

    private static bool TryNarrowLanes(Int128 x, Int128 y, Int128 z, out FixedVector3 result) {
        if (
            (x < long.MinValue) || (x > long.MaxValue) ||
            (y < long.MinValue) || (y > long.MaxValue) ||
            (z < long.MinValue) || (z > long.MaxValue)
        ) {
            result = Zero;
            return false;
        }

        result = new(
            X: FixedQ4816.FromRawBits(value: ((long)x)),
            Y: FixedQ4816.FromRawBits(value: ((long)y)),
            Z: FixedQ4816.FromRawBits(value: ((long)z))
        );
        return true;
    }
    /// <summary>Compares this vector's length with <paramref name="other"/>'s on the exact sums of squares, without
    /// a square root.</summary>
    /// <param name="other">The vector to compare with.</param>
    /// <returns>−1, 0 or 1 as this vector is shorter than, exactly as long as, or longer than
    /// <paramref name="other"/>.</returns>
    /// <remarks>Each raw sum of squares is at most <c>3·2¹²⁶</c>, so both fit 128 bits and the compare is exact for
    /// every pair. Two vectors the compare tells apart may still report the same <see cref="Length"/>, which rounds;
    /// the one it calls longer never reports the shorter <see cref="Length"/>, because <see cref="Length"/> is a
    /// rounded, saturating, monotone root of the same sum. So the longer of two vectors can be chosen first and
    /// rooted once.</remarks>
    public int CompareLengthTo(FixedVector3 other) =>
        FixedVectorMath.CompareMagnitude(
            otherX: other.X.Value,
            otherY: other.Y.Value,
            otherZ: other.Z.Value,
            x: X.Value,
            y: Y.Value,
            z: Z.Value
        );
    /// <summary>Tries to get the full-width vector length.</summary>
    public bool TryLength(out FixedQ4816 length) =>
        FixedVectorMath.TryMagnitude(
            x: X.Value,
            y: Y.Value,
            z: Z.Value,
            result: out length
        );
    /// <summary>Tries to get the full-width squared vector length after one ties-to-even Q16 rounding.</summary>
    public bool TryLengthSquared(out FixedQ4816 squaredLength) =>
        FixedVectorMath.TrySquaredMagnitude(
            x: X.Value,
            y: Y.Value,
            z: Z.Value,
            result: out squaredLength
        );
}
