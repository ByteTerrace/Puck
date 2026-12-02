namespace Puck.Maths;

/// <summary>A closed world-axis box over <see cref="FixedQ4816"/> coordinates, held as its least and greatest corners,
/// and the one owner of the axis-aligned box queries the simulation asks: overlap, containment, enclosure and growth.
/// </summary>
/// <param name="Minimum">The least corner.</param>
/// <param name="Maximum">The greatest corner; a box whose maximum lies below its minimum on some axis is empty.</param>
/// <remarks>
/// <para>Corners are exact for every box: a box built from a centre and half-extent keeps both (its
/// <see cref="Center"/> and <see cref="Extent"/> read back exactly), and enclosure never rounds. The overlap and
/// containment tests are corner comparisons, which no operand can overflow.</para>
/// <para>Construction and growth saturate at the carrier's extremes rather than wrapping, so a box never covers less
/// than it was asked to. <see cref="Everywhere"/> spans the whole carrier, for a solid without bounds, and every
/// non-empty box meets it; <see cref="Empty"/> meets nothing and is the identity of <see cref="Enclose(in FixedAabb)"/>.
/// The <see langword="default"/> value is the single point at the origin, not <see cref="Empty"/>.</para>
/// </remarks>
public readonly record struct FixedAabb(FixedVector3 Minimum, FixedVector3 Maximum) {
    /// <summary>Gets the empty box: it meets and contains nothing, and enclosing it changes no box.</summary>
    public static FixedAabb Empty { get; } = new(
        Maximum: new FixedVector3(X: FixedQ4816.MinValue, Y: FixedQ4816.MinValue, Z: FixedQ4816.MinValue),
        Minimum: new FixedVector3(X: FixedQ4816.MaxValue, Y: FixedQ4816.MaxValue, Z: FixedQ4816.MaxValue)
    );
    /// <summary>Gets the box spanning the whole carrier: the bounds of a solid without any (a half-space), which every
    /// non-empty box meets.</summary>
    public static FixedAabb Everywhere { get; } = new(
        Maximum: new FixedVector3(X: FixedQ4816.MaxValue, Y: FixedQ4816.MaxValue, Z: FixedQ4816.MaxValue),
        Minimum: new FixedVector3(X: FixedQ4816.MinValue, Y: FixedQ4816.MinValue, Z: FixedQ4816.MinValue)
    );

    /// <summary>Gets the box's centre: the midpoint of its corners on each axis, rounded to nearest with ties to even,
    /// formed without overflow; exact for a box built from a centre and half-extent. Meaningless for an empty box.</summary>
    public FixedVector3 Center => new(
        X: FixedQ4816.FromRawBits(value: Midpoint(low: Minimum.X.Value, high: Maximum.X.Value)),
        Y: FixedQ4816.FromRawBits(value: Midpoint(low: Minimum.Y.Value, high: Maximum.Y.Value)),
        Z: FixedQ4816.FromRawBits(value: Midpoint(low: Minimum.Z.Value, high: Maximum.Z.Value))
    );
    /// <summary>Gets the box's half-extent about <see cref="Center"/>: on each axis the farther corner's distance from
    /// the centre, so the centre and half-extent together cover the box. Exact for a box built from a centre and
    /// half-extent; one raw past half the span when the corners' sum is odd; saturated at
    /// <see cref="FixedQ4816.MaxValue"/> for a span wider than the carrier's half. Meaningless for an empty box.</summary>
    public FixedVector3 Extent => new(
        X: FixedQ4816.FromRawBits(value: HalfSpan(low: Minimum.X.Value, high: Maximum.X.Value)),
        Y: FixedQ4816.FromRawBits(value: HalfSpan(low: Minimum.Y.Value, high: Maximum.Y.Value)),
        Z: FixedQ4816.FromRawBits(value: HalfSpan(low: Minimum.Z.Value, high: Maximum.Z.Value))
    );
    /// <summary>Gets a value indicating whether the box holds no point: its maximum lies below its minimum on some
    /// axis.</summary>
    public bool IsEmpty => ((Maximum.X < Minimum.X) || (Maximum.Y < Minimum.Y) || (Maximum.Z < Minimum.Z));
    /// <summary>Gets a value indicating whether the box spans the whole carrier, as <see cref="Everywhere"/> does.</summary>
    public bool IsEverywhere => (this == Everywhere);

    /// <summary>Creates the box about a centre with a half-extent on each axis.</summary>
    /// <param name="center">The box's centre.</param>
    /// <param name="extent">The box's half-extent on each axis, at least zero; a negative half-extent makes the box
    /// empty on that axis.</param>
    /// <returns>The box from <c>center − extent</c> to <c>center + extent</c>, each corner saturated at the carrier's
    /// extremes.</returns>
    public static FixedAabb FromCenter(FixedVector3 center, FixedVector3 extent) => new(
        Maximum: new FixedVector3(
            X: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.X.Value) + extent.X.Value))),
            Y: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.Y.Value) + extent.Y.Value))),
            Z: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.Z.Value) + extent.Z.Value)))
        ),
        Minimum: new FixedVector3(
            X: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.X.Value) - extent.X.Value))),
            Y: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.Y.Value) - extent.Y.Value))),
            Z: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)center.Z.Value) - extent.Z.Value)))
        )
    );
    /// <summary>Creates the cube about a centre with one half-extent on every axis: the bounds of a sphere.</summary>
    /// <param name="center">The cube's centre.</param>
    /// <param name="radius">The half-extent on every axis, at least zero.</param>
    /// <returns><see cref="FromCenter"/> of the centre and the radius on all three axes.</returns>
    public static FixedAabb Around(FixedVector3 center, FixedQ4816 radius) =>
        FromCenter(center: center, extent: new FixedVector3(X: radius, Y: radius, Z: radius));
    /// <summary>Creates the world-axis box about an oriented box.</summary>
    /// <param name="center">The oriented box's centre.</param>
    /// <param name="rotation">The unit box-to-world rotation.</param>
    /// <param name="halfExtent">The half-extent along the box's own axes, at least zero.</param>
    /// <returns><see cref="FromCenter"/> of the centre and <see cref="OrientedHalfExtent(in FixedQuaternion, FixedVector3)"/>.</returns>
    public static FixedAabb AboutOriented(FixedVector3 center, in FixedQuaternion rotation, FixedVector3 halfExtent) =>
        FromCenter(center: center, extent: OrientedHalfExtent(halfExtent: halfExtent, rotation: in rotation));
    /// <summary>Returns the world-axis half-extent of a box whose own axes point along three world directions: on each
    /// world axis, <c>|axisX|·h.X + |axisY|·h.Y + |axisZ|·h.Z</c> of that axis's components.</summary>
    /// <param name="axisX">The world image of the box's local +X axis; its length scales the extent.</param>
    /// <param name="axisY">The world image of the box's local +Y axis.</param>
    /// <param name="axisZ">The world image of the box's local +Z axis.</param>
    /// <param name="halfExtent">The half-extent along the box's own axes.</param>
    /// <returns>The half-extent: each product rounded once to nearest with ties to even and the sums exact, wrapping
    /// like the carrier's bare operators.</returns>
    public static FixedVector3 OrientedHalfExtent(FixedVector3 axisX, FixedVector3 axisY, FixedVector3 axisZ, FixedVector3 halfExtent) =>
        (((FixedVector3.Abs(value: axisX) * halfExtent.X) + (FixedVector3.Abs(value: axisY) * halfExtent.Y)) + (FixedVector3.Abs(value: axisZ) * halfExtent.Z));
    /// <summary>Returns the world-axis half-extent of a box turned by a rotation.</summary>
    /// <param name="rotation">The unit box-to-world rotation.</param>
    /// <param name="halfExtent">The half-extent along the box's own axes.</param>
    /// <returns><see cref="OrientedHalfExtent(FixedVector3, FixedVector3, FixedVector3, FixedVector3)"/> of the three unit
    /// axes the rotation turns.</returns>
    public static FixedVector3 OrientedHalfExtent(in FixedQuaternion rotation, FixedVector3 halfExtent) => OrientedHalfExtent(
        axisX: rotation.Rotate(vector: FixedVector3.UnitX),
        axisY: rotation.Rotate(vector: FixedVector3.UnitY),
        axisZ: rotation.Rotate(vector: FixedVector3.UnitZ),
        halfExtent: halfExtent
    );

    /// <summary>Returns whether a point lies in the closed box.</summary>
    /// <param name="point">The point.</param>
    /// <returns><see langword="true"/> when every coordinate lies between the corners, either included.</returns>
    public bool Contains(FixedVector3 point) =>
        ((Minimum.X <= point.X) && (point.X <= Maximum.X) &&
        (Minimum.Y <= point.Y) && (point.Y <= Maximum.Y) &&
        (Minimum.Z <= point.Z) && (point.Z <= Maximum.Z));
    /// <summary>Returns whether another non-empty box lies wholly in this closed box.</summary>
    /// <param name="inner">The box to test, not empty.</param>
    /// <returns><see langword="true"/> when both of <paramref name="inner"/>'s corners lie in this box.</returns>
    public bool Contains(in FixedAabb inner) => (Contains(point: inner.Minimum) && Contains(point: inner.Maximum));
    /// <summary>Returns the distance from the closed box to a point.</summary>
    /// <param name="point">The point.</param>
    /// <returns>The Euclidean distance to the nearest point of the box, in metres; zero inside it.</returns>
    public FixedQ4816 DistanceTo(FixedVector3 point) => new FixedVector3(
        X: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (Minimum.X - point.X), y: (point.X - Maximum.X))),
        Y: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (Minimum.Y - point.Y), y: (point.Y - Maximum.Y))),
        Z: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (Minimum.Z - point.Z), y: (point.Z - Maximum.Z)))
    ).Length;
    /// <summary>Returns the distance between two closed boxes.</summary>
    /// <param name="other">The other box.</param>
    /// <returns>The Euclidean distance between their nearest points, in metres; zero where they overlap or touch.</returns>
    public FixedQ4816 DistanceTo(in FixedAabb other) => new FixedVector3(
        X: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (other.Minimum.X - Maximum.X), y: (Minimum.X - other.Maximum.X))),
        Y: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (other.Minimum.Y - Maximum.Y), y: (Minimum.Y - other.Maximum.Y))),
        Z: FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedQ4816.Max(x: (other.Minimum.Z - Maximum.Z), y: (Minimum.Z - other.Maximum.Z)))
    ).Length;
    /// <summary>Returns the smallest box holding this box and another.</summary>
    /// <param name="other">The other box; <see cref="Empty"/> leaves this box unchanged.</param>
    /// <returns>The componentwise least minimum and greatest maximum, exact.</returns>
    public FixedAabb Enclose(in FixedAabb other) => new(
        Maximum: FixedVector3.Max(left: Maximum, right: other.Maximum),
        Minimum: FixedVector3.Min(left: Minimum, right: other.Minimum)
    );
    /// <summary>Returns the smallest box holding this box and a point.</summary>
    /// <param name="point">The point.</param>
    /// <returns>The componentwise least minimum and greatest maximum, exact; the point alone when this box is
    /// <see cref="Empty"/>.</returns>
    public FixedAabb Enclose(FixedVector3 point) => new(
        Maximum: FixedVector3.Max(left: Maximum, right: point),
        Minimum: FixedVector3.Min(left: Minimum, right: point)
    );
    /// <summary>Returns the box grown by a margin on every side.</summary>
    /// <param name="margin">The margin, in metres; a negative margin shrinks the box.</param>
    /// <returns>The box with each corner moved outward by the margin and saturated at the carrier's extremes; an empty
    /// box grown stays empty only while the margin does not close it.</returns>
    public FixedAabb Grow(FixedQ4816 margin) => Grow(margin: new FixedVector3(X: margin, Y: margin, Z: margin));
    /// <summary>Returns the box grown by a margin on each axis.</summary>
    /// <param name="margin">The margin on each axis, in metres; a negative component shrinks the box on that axis.</param>
    /// <returns>The box with each corner moved outward by the margin and saturated at the carrier's extremes.</returns>
    public FixedAabb Grow(FixedVector3 margin) => new(
        Maximum: FixedSaturate.Add(left: Maximum, right: margin),
        Minimum: new FixedVector3(
            X: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)Minimum.X.Value) - margin.X.Value))),
            Y: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)Minimum.Y.Value) - margin.Y.Value))),
            Z: FixedQ4816.FromRawBits(value: FixedSaturate.ToInt64(value: (((Int128)Minimum.Z.Value) - margin.Z.Value)))
        )
    );
    /// <summary>Returns whether two closed boxes share a point.</summary>
    /// <param name="other">The other box.</param>
    /// <returns><see langword="true"/> when the boxes overlap or touch on every axis; <see langword="false"/> when
    /// either is empty.</returns>
    public bool Intersects(in FixedAabb other) =>
        ((FixedQ4816.Max(x: Minimum.X, y: other.Minimum.X) <= FixedQ4816.Min(x: Maximum.X, y: other.Maximum.X)) &&
        (FixedQ4816.Max(x: Minimum.Y, y: other.Minimum.Y) <= FixedQ4816.Min(x: Maximum.Y, y: other.Maximum.Y)) &&
        (FixedQ4816.Max(x: Minimum.Z, y: other.Minimum.Z) <= FixedQ4816.Min(x: Maximum.Z, y: other.Maximum.Z)));

    /// <summary>The largest displacement component, and the largest gap the margin bound reads, in raws, that
    /// <see cref="ClearFraction"/> evaluates: a move past it proves nothing (the fraction is zero), and a gap past it is
    /// read as the limit, which only lowers the bound.</summary>
    public const long ClearFractionRawLimit = (1L << 36);

    /// <summary>Returns the fraction of a straight move a box may travel while staying farther than a margin from
    /// another box: at zero margin the exact time the translating boxes first touch, rounded down, and at a positive
    /// margin a bound from below on the time their Euclidean distance first falls to the margin, set by their
    /// separation's own closing speed rather than by the move's length.</summary>
    /// <param name="moving">The box that translates by <c>fraction · displacement</c>.</param>
    /// <param name="target">The box that stays.</param>
    /// <param name="displacement">The whole move, each component below <see cref="ClearFractionRawLimit"/> raws.</param>
    /// <param name="margin">The clearance, in metres, to keep; a margin below zero is read as zero.</param>
    /// <returns>A fraction <c>f</c> in <c>[0, 1]</c> such that, for every <c>t</c> in <c>[0, f]</c>, the boxes moved
    /// by <c>t · displacement</c> lie farther apart than <paramref name="margin"/>. Zero proves nothing: it is the
    /// answer when the boxes are within the margin already, when a move component is past
    /// <see cref="ClearFractionRawLimit"/>, or when the first contact comes within one raw of the start. One means the
    /// whole move stays clear; either box empty answers one.</returns>
    /// <remarks>
    /// <para>Every quantity is an integer in raws, formed in <see cref="Int128"/> without rounding, and the one division
    /// rounds down to the largest raw strictly before the bounded time, so the result never reaches the true first
    /// contact.</para>
    /// <para><b>Zero margin.</b> On each axis the moving box overlaps the target over the closed interval of times
    /// <c>t</c> with <c>targetLow − moveHigh ≤ s·t ≤ targetHigh − moveLow</c> (<c>s</c> the axis's displacement); the
    /// boxes touch where all three intervals meet, so the first contact is the latest entry time, provided it is no
    /// later than the earliest exit time. The times are compared as exact fractions, and the result is within one raw
    /// below the true contact.</para>
    /// <para><b>Positive margin.</b> The boxes' distance along the move, <c>D(t)</c>, is at least
    /// <c>√Σ max(0, gₖ − cₖt)²</c> over the axes on which they are apart at the start (gap <c>gₖ</c>, the signed
    /// closing speed <c>cₖ</c>), a convex function of <c>t</c> that lies on or above its tangent at the start, so
    /// <c>D(t) &gt; margin</c> for every <c>t</c> below
    /// <c>(D₀ − margin) · D₀ / C = (S − margin · D₀) / C</c>, where <c>S = Σ gₖ²</c>, <c>D₀ = √S</c> and
    /// <c>C = Σ gₖcₖ</c>. <c>S</c> and <c>C</c> are exact integer sums (no gap is squared on the fixed-point grid, so a
    /// millimetre gap keeps all its bits) and <c>D₀</c> is raised to <c>⌈√S⌉</c>, which only lowers the bound. A
    /// separation that does not close (<c>C ≤ 0</c>) never falls, and answers one. The bound is exact on a single
    /// separated axis and conservative on a diagonal, where the distance curves above its tangent. Conservative
    /// advancement by the Lipschitz bound advances by <c>(D − margin) / |displacement|</c> instead, which a move that
    /// grazes past the target, or runs along it, takes many more steps to cover.</para>
    /// </remarks>
    public static FixedQ4816 ClearFraction(in FixedAabb moving, in FixedAabb target, FixedVector3 displacement, FixedQ4816 margin) {
        if (moving.IsEmpty || target.IsEmpty) {
            return FixedQ4816.One;
        }

        if ((FusedArithmetic.RawMagnitude(value: displacement.X.Value) >= ((ulong)ClearFractionRawLimit)) ||
            (FusedArithmetic.RawMagnitude(value: displacement.Y.Value) >= ((ulong)ClearFractionRawLimit)) ||
            (FusedArithmetic.RawMagnitude(value: displacement.Z.Value) >= ((ulong)ClearFractionRawLimit))) {
            return FixedQ4816.Zero;
        }

        return ((margin.Value <= 0L)
            ? ContactFraction(moving: in moving, target: in target, displacement: displacement)
            : ClearanceFraction(moving: in moving, target: in target, displacement: displacement, margin: margin.Value));
    }

    // The zero-margin answer: the exact first contact of the slab test. The running entry starts at zero and the exit
    // at one, so the boxes meet within the move exactly when entry ≤ exit, and an entry still at zero then means they
    // overlap at the start. Numerators are differences of two raws (below 2^65) and denominators below the raw limit,
    // so every cross product stays below 2^102.
    private static FixedQ4816 ContactFraction(in FixedAabb moving, in FixedAabb target, FixedVector3 displacement) {
        Int128 entryNumerator = 0, entryDenominator = 1, exitNumerator = 1, exitDenominator = 1;

        if (!NarrowContact(moveLow: moving.Minimum.X.Value, moveHigh: moving.Maximum.X.Value, targetLow: target.Minimum.X.Value, targetHigh: target.Maximum.X.Value, speed: displacement.X.Value,
                entryNumerator: ref entryNumerator, entryDenominator: ref entryDenominator, exitNumerator: ref exitNumerator, exitDenominator: ref exitDenominator) ||
            !NarrowContact(moveLow: moving.Minimum.Y.Value, moveHigh: moving.Maximum.Y.Value, targetLow: target.Minimum.Y.Value, targetHigh: target.Maximum.Y.Value, speed: displacement.Y.Value,
                entryNumerator: ref entryNumerator, entryDenominator: ref entryDenominator, exitNumerator: ref exitNumerator, exitDenominator: ref exitDenominator) ||
            !NarrowContact(moveLow: moving.Minimum.Z.Value, moveHigh: moving.Maximum.Z.Value, targetLow: target.Minimum.Z.Value, targetHigh: target.Maximum.Z.Value, speed: displacement.Z.Value,
                entryNumerator: ref entryNumerator, entryDenominator: ref entryDenominator, exitNumerator: ref exitNumerator, exitDenominator: ref exitDenominator) ||
            ((entryNumerator * exitDenominator) > (exitNumerator * entryDenominator))) {
            return FixedQ4816.One;
        }

        if (entryNumerator <= Int128.Zero) {
            return FixedQ4816.Zero;
        }

        // The largest raw r with r / 2^16 < entry; the entry is at most one, so r stays below One.
        return FixedQ4816.FromRawBits(value: ((long)(((entryNumerator << FixedQ4816.FractionBitCount) - 1) / entryDenominator)));
    }
    // One axis of the slab test: narrows the running entry up and exit down to this axis's overlap interval, both kept
    // as fractions over a positive denominator. False when the axis never overlaps (a still axis that is apart).
    private static bool NarrowContact(long moveLow, long moveHigh, long targetLow, long targetHigh, long speed,
        ref Int128 entryNumerator, ref Int128 entryDenominator, ref Int128 exitNumerator, ref Int128 exitDenominator) {
        var low = (((Int128)targetLow) - moveHigh);
        var high = (((Int128)targetHigh) - moveLow);

        if (speed == 0L) {
            return ((low <= Int128.Zero) && (high >= Int128.Zero));
        }

        // low ≤ s·t ≤ high: over a positive speed the entry is low / s and the exit high / s; a negative speed swaps
        // them and both signs.
        var (entry, exit, denominator) = ((speed > 0L) ? (low, high, (Int128)speed) : (-high, -low, -(Int128)speed));

        if ((entry * entryDenominator) > (entryNumerator * denominator)) {
            entryNumerator = entry;
            entryDenominator = denominator;
        }
        if ((exit * exitDenominator) < (exitNumerator * denominator)) {
            exitNumerator = exit;
            exitDenominator = denominator;
        }

        return true;
    }
    // The positive-margin answer: the tangent bound (S − margin·⌈√S⌉) / C over exact integer sums. Gaps are read up to
    // the raw limit and speeds lie below it, so S stays below 2^74, C below 2^74 in magnitude, and margin·⌈√S⌉ below
    // 2^101.
    private static FixedQ4816 ClearanceFraction(in FixedAabb moving, in FixedAabb target, FixedVector3 displacement, long margin) {
        Int128 squared = 0, closing = 0;

        AccumulateGap(moveLow: moving.Minimum.X.Value, moveHigh: moving.Maximum.X.Value, targetLow: target.Minimum.X.Value, targetHigh: target.Maximum.X.Value, speed: displacement.X.Value, squared: ref squared, closing: ref closing);
        AccumulateGap(moveLow: moving.Minimum.Y.Value, moveHigh: moving.Maximum.Y.Value, targetLow: target.Minimum.Y.Value, targetHigh: target.Maximum.Y.Value, speed: displacement.Y.Value, squared: ref squared, closing: ref closing);
        AccumulateGap(moveLow: moving.Minimum.Z.Value, moveHigh: moving.Maximum.Z.Value, targetLow: target.Minimum.Z.Value, targetHigh: target.Maximum.Z.Value, speed: displacement.Z.Value, squared: ref squared, closing: ref closing);

        if (squared <= (((Int128)margin) * margin)) {
            return FixedQ4816.Zero;
        }
        if (closing <= Int128.Zero) {
            return FixedQ4816.One;
        }

        var room = (squared - (((Int128)margin) * ((Int128)FusedArithmetic.CeilingSquareRoot(radicand: (UInt128)squared))));

        if (room <= Int128.Zero) {
            return FixedQ4816.Zero;
        }

        // The largest raw r with r / 2^16 < room / C.
        var fraction = (((room << FixedQ4816.FractionBitCount) - 1) / closing);

        return FixedQ4816.FromRawBits(value: ((long)Int128.Min(x: fraction, y: FixedQ4816.One.Value)));
    }
    // One axis of the margin bound: on an axis where the boxes are apart, adds the gap's square to S and the gap times
    // its signed closing speed (positive while the gap shrinks) to C. The gap is read up to the raw limit.
    private static void AccumulateGap(long moveLow, long moveHigh, long targetLow, long targetHigh, long speed, ref Int128 squared, ref Int128 closing) {
        var above = (((Int128)targetLow) - moveHigh);
        var below = (((Int128)moveLow) - targetHigh);
        var (gap, rate) = ((above > Int128.Zero) ? (above, (Int128)speed) : (below, -(Int128)speed));

        if (gap <= Int128.Zero) {
            return;
        }

        gap = Int128.Min(x: gap, y: ClearFractionRawLimit);
        squared += (gap * gap);
        closing += (gap * rate);
    }

    // The floor average (low & high) + ((low ^ high) >> 1) cannot overflow; an odd sum's half rounds to the even
    // neighbour.
    private static long Midpoint(long low, long high) {
        var floor = ((low & high) + ((low ^ high) >> 1));

        return ((((low ^ high) & floor & 1L) != 0L) ? (floor + 1L) : floor);
    }
    // Both distances are at least zero for a non-empty axis, so they fit an unsigned word.
    private static long HalfSpan(long low, long high) {
        var center = Midpoint(low: low, high: high);
        var reach = Math.Max(val1: unchecked((ulong)(center - low)), val2: unchecked((ulong)(high - center)));

        return ((reach > long.MaxValue) ? long.MaxValue : ((long)reach));
    }
}
