namespace Puck.Maths;

public static partial class FixedDual {
    /// <summary>Encloses the square root and its directional derivative. The derivative is unbounded when
    /// the value reaches zero or the root is outside its domain.</summary>
    /// <param name="value">The operand over the region.</param>
    /// <returns>The interval dual of the root.</returns>
    public static FixedDual<FixedInterval> Sqrt(FixedDual<FixedInterval> value) {
        var root = FixedInterval.Sqrt(value: value.Real);

        return new(Real: root, Dual: value.Dual / (root + root));
    }

    /// <summary>Encloses the Euclidean norm and its directional slopes, including one-sided slopes at zero.</summary>
    /// <param name="x">The first coordinate over the region and its derivative.</param>
    /// <param name="y">The second coordinate over the region and its derivative.</param>
    /// <param name="z">The third coordinate over the region and its derivative.</param>
    /// <returns>The interval dual of the norm.</returns>
    public static FixedDual<FixedInterval> Magnitude(FixedDual<FixedInterval> x, FixedDual<FixedInterval> y, FixedDual<FixedInterval> z) {
        var length = FixedInterval.Magnitude(x: x.Real, y: y.Real, z: z.Real);
        if (length.IsUnbounded) { return new(Real: length, Dual: FixedInterval.Entire); }

        var speed = FixedInterval.Magnitude(x: x.Dual, y: y.Dual, z: z.Dual);
        var slope = ((length.Lower > FixedQ4816.Zero)
            ? ((((x.Real / length) * x.Dual) + ((y.Real / length) * y.Dual)) + ((z.Real / length) * z.Dual))
            : FixedInterval.Entire);

        // The norm changes at most as fast as its argument, even where the argument is zero.
        if (!speed.IsUnbounded) {
            slope = (slope.IsUnbounded
                ? speed.SymmetricHull()
                : FixedInterval.Clamp(value: slope, minimum: -speed.Upper, maximum: speed.Upper));
        }
        return new(Real: length, Dual: slope);
    }

    /// <summary>Encloses the absolute value and the slopes of its possible active branches.</summary>
    /// <param name="value">The operand over the region.</param>
    /// <returns>The interval dual of the absolute value.</returns>
    public static FixedDual<FixedInterval> Abs(FixedDual<FixedInterval> value) => Max(value, -value);

    /// <summary>Encloses the minimum and the slopes of its possible active branches.</summary>
    /// <param name="left">The first operand over the region.</param>
    /// <param name="right">The second operand over the region.</param>
    /// <returns>The interval dual of the minimum.</returns>
    public static FixedDual<FixedInterval> Min(FixedDual<FixedInterval> left, FixedDual<FixedInterval> right) =>
        Extremum(left, right, minimum: true);

    /// <summary>Encloses the maximum and the slopes of its possible active branches.</summary>
    /// <param name="left">The first operand over the region.</param>
    /// <param name="right">The second operand over the region.</param>
    /// <returns>The interval dual of the maximum.</returns>
    public static FixedDual<FixedInterval> Max(FixedDual<FixedInterval> left, FixedDual<FixedInterval> right) =>
        Extremum(left, right, minimum: false);

    private static FixedDual<FixedInterval> Extremum(FixedDual<FixedInterval> left, FixedDual<FixedInterval> right, bool minimum) {
        var real = minimum ? FixedInterval.Min(left.Real, right.Real) : FixedInterval.Max(left.Real, right.Real);
        if (real.IsUnbounded) { return new(Real: real, Dual: FixedInterval.Entire); }

        var slope = Wins(left.Real, right.Real) ? left.Dual
            : Wins(right.Real, left.Real) ? right.Dual
            : FixedInterval.Union(first: left.Dual, second: right.Dual);
        return new(Real: real, Dual: slope);

        bool Wins(FixedInterval first, FixedInterval second) =>
            minimum ? (first.Upper < second.Lower) : (first.Lower > second.Upper);
    }
}
