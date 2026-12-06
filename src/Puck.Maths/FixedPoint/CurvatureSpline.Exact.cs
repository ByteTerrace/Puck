using System.Numerics;

namespace Puck.Maths;

/// <summary>
/// The <see cref="BigInteger"/>/<see cref="Rational"/> derivation behind <see cref="CurvatureSpline.Compile"/> —
/// never on a per-tick or per-frame path. Solves the curvature-first quadratic system of Wittens' "Making Curvature
/// Front and Center" for the two tangent lengths, isolates every real root of the general branch's quartic exactly
/// (a Sturm sequence over <see cref="Rational"/> coefficients — no float, no iteration-order dependence), then
/// CERTIFIES two downstream decisions the isolation alone does not decide: whether an isolated root's (l0, l1) pair
/// is admissible, and — when more than one is — which minimizes l0² + l1². Both certify by refining the isolating
/// interval (never searching for a different root) until the decision holds for the WHOLE interval or a bounded
/// budget is spent, at which point compile refuses rather than guess across a boundary or an unresolved tie; see
/// <see cref="CertificationRefinementBudget"/>. The single-root branches (one or both curvatures zero) need no such
/// certification — their (l0, l1) is an exact closed-form rational, decided outright against the same bounds. Every
/// compiled raw rounds ONCE, from a representative point of its final certified interval, to
/// <see cref="CurvatureSpline.CoefficientFractionBitCount"/> — safe because that interval is always many orders of
/// magnitude narrower than the Q32 rounding grid (the same remarks), not because the point is the algebraic root
/// itself: <c>SinCosExact</c> and <c>ExactSqrt</c> are themselves guard-precision roundings of transcendental and
/// irrational values, so no step in this pipeline is exact in the sense of carrying an unrounded real number
/// end to end.
/// </summary>
internal static class CurvatureSplineExactMath {
    // The number of EXTRA bisections IsolateRoots' own GuardWidth (2^-96) isolation may be refined by when a
    // downstream decision (an admissibility bound, the minimum-l0²+l1² tie) is not yet decided at that width — never
    // to find a NEW root (exactly one is already certified inside the bracket), only to narrow where inside it a
    // boundary or a tie sits. 64 further halvings reaches 2^-160, a margin no engineered-adversarial admissibility
    // or tie case in this suite has exhausted; a case that does is refused rather than guessed at.
    private const int CertificationRefinementBudget = 64;
    // Bisection/root-isolation working precision (fraction bits past the decimal point); far past the Q32 the caller
    // rounds to, so which endpoint of a fully isolated bracket is read makes no difference to the final rounding.
    private const int GuardBits = 96;
    private const int MaxSubintervalCount = (1 << 16);
    // The arc table's error contract: refine the panel count (always a power of two, starting at 64) until two
    // successive doublings agree at every matching cumulative station to within the segment's own scaled bound (a
    // Richardson estimate of the Simpson quadrature error) AND every panel's own midpoint-vs-chord check (a
    // conservative proxy for the linear-in-t interpolation error CompiledCurvatureSpline.InvertArcTable itself
    // commits to within an accepted panel — see MaxLinearizationError) falls under the same bound. Neither check
    // alone covers what the runtime does: the table only ever gets READ by binary search plus a linear
    // interpolation within one panel, so an accurate cumulative total at coarse stations is not sufficient on its
    // own. The bound itself (ScaledErrorBound) is relative to the segment's own arc length, not a fixed absolute
    // Q32 raw — Simpson's own error term scales with the integrand's magnitude, so a bound tight enough to matter on
    // a five-unit segment is unreachable within any sane panel budget on a million-unit one.
    private const int MinSubintervalCount = 64;

    // Below this width an isolating bracket is certified to contain exactly one root and refinement stops.
    private static readonly Rational GuardWidth = new(
        BigInteger.One,
        (BigInteger.One << GuardBits)
    );
    // The nudge applied to a bisection query point that lands exactly on a root, so root isolation never has to
    // special-case an exact hit — astronomically small relative to GuardWidth, so it never perturbs which bracket a
    // genuine root lands in.
    private static readonly Rational RootNudge = new(
        BigInteger.One,
        (BigInteger.One << 200)
    );
    private static readonly Rational RationalZero = new(
        BigInteger.Zero,
        BigInteger.One
    );
    private static readonly Rational RationalTwo = Rational.Two;
    private static readonly Rational OneHalf = new(
        BigInteger.One,
        (2 * BigInteger.One)
    );
    private static readonly Rational ThreeHalves = new(
        (3 * BigInteger.One),
        (2 * BigInteger.One)
    );
    private static readonly Rational NineHalves = new(
        (9 * BigInteger.One),
        (2 * BigInteger.One)
    );
    private static readonly Rational TwentySevenEighths = new(
        (27 * BigInteger.One),
        (8 * BigInteger.One)
    );
    private static readonly Rational TwoThirds = new(
        (2 * BigInteger.One),
        (3 * BigInteger.One)
    );
    private static readonly Rational OneThird = new(
        BigInteger.One,
        (3 * BigInteger.One)
    );
    private static readonly Rational RationalThree = new(
        (3 * BigInteger.One),
        BigInteger.One
    );
    private static readonly Rational RationalFour = new(
        (4 * BigInteger.One),
        BigInteger.One
    );

    /// <summary>Returns the elevation grade (rise per unit of planar distance) the knots form's curve carries through
    /// each knot, so its elevation is C1: every segment leaves and arrives at its knots' grades, which with the planar
    /// tangent the curvature solve already shares makes the three-dimensional tangent continuous. An interior knot
    /// takes the Catmull-Rom grade over its two planar chords, <c>(y[k+1] − y[k−1]) / (c[k−1] + c[k])</c>, limited
    /// the way Fritsch and Carlson keep a cubic monotone: zero where the chords on either side rise and fall (or one
    /// is level), so a level stretch stays level and a crest or trough does not overshoot, and at most three times the
    /// shallower chord's grade. An open curve's end knots take their one chord's grade; a closed curve wraps.</summary>
    /// <param name="knots">The authored knots, in curve order.</param>
    /// <param name="closed">Whether the last knot connects back to the first.</param>
    /// <returns>One grade per knot.</returns>
    internal static Rational[] KnotGrades(ReadOnlySpan<CurvatureSplineKnot> knots, bool closed) {
        var count = knots.Length;
        var chordCount = (closed ? count : (count - 1));
        var chordGrades = new Rational[chordCount];
        var chords = new Rational[chordCount];

        for (var index = 0; (index < chordCount); index++) {
            var start = knots[index];
            var end = knots[((index + 1) % count)];
            var dx = (ExactQ16(value: end.X) - ExactQ16(value: start.X));
            var dz = (ExactQ16(value: end.Z) - ExactQ16(value: start.Z));
            var chord = ExactSqrt(value: ((dx * dx) + (dz * dz)));

            chords[index] = chord;
            // A chord too short to compile is refused by its segment; its grade is never read past that refusal.
            chordGrades[index] = (RationalIsZero(value: chord)
                ? RationalZero
                : ((ExactQ16(value: end.Elevation) - ExactQ16(value: start.Elevation)) / chord));
        }

        var grades = new Rational[count];

        for (var knot = 0; (knot < count); knot++) {
            var hasBefore = (closed || (knot > 0));
            var hasAfter = (closed || (knot < (count - 1)));

            if (!hasBefore || !hasAfter) {
                grades[knot] = chordGrades[(hasAfter ? knot : (knot - 1))];

                continue;
            }

            var before = (((knot - 1) + chordCount) % chordCount);
            var after = (knot % chordCount);
            var left = chordGrades[before];
            var right = chordGrades[after];
            var leftSign = SignOf(value: left);

            if ((leftSign == 0) || (leftSign != SignOf(value: right))) {
                grades[knot] = RationalZero;

                continue;
            }

            var span = (chords[before] + chords[after]);
            var grade = (((left * chords[before]) + (right * chords[after])) / span);
            var limit = (RationalThree * ((SignOf(value: (Abs(value: left) - Abs(value: right))) < 0) ? Abs(value: left) : Abs(value: right)));

            grades[knot] = ((SignOf(value: (Abs(value: grade) - limit)) > 0)
                ? ((leftSign < 0) ? -limit : limit)
                : grade);
        }

        return grades;
    }
    /// <summary>Compiles one segment of the points form: the centripetal Catmull-Rom cubic from <paramref name="p1"/>
    /// to <paramref name="p2"/> (Yuksel, Schaefer and Keyser, "Parameterization and applications of Catmull-Rom
    /// curves", Computer-Aided Design 43(7), 2011), written as a cubic Bézier, with the shared three-dimensional arc
    /// table and rounding of <see cref="CompileSegment"/>.</summary>
    /// <param name="p0">The point before the segment (a phantom reflected through an open curve's first point).</param>
    /// <param name="p1">The segment's start point.</param>
    /// <param name="p2">The segment's end point.</param>
    /// <param name="p3">The point after the segment (a phantom reflected through an open curve's last point).</param>
    /// <param name="t01">The knot gap from <paramref name="p0"/> to <paramref name="p1"/>, <c>|p1 − p0|^α</c>.</param>
    /// <param name="t12">The knot gap across the segment.</param>
    /// <param name="t23">The knot gap from <paramref name="p2"/> to <paramref name="p3"/>.</param>
    /// <param name="segmentIndex">The segment's index, which a refusal names.</param>
    internal static CurvatureSplineSegment CompileCatmullRomSegment(FixedVector3 p0, FixedVector3 p1, FixedVector3 p2, FixedVector3 p3, FixedQ4816 t01, FixedQ4816 t12, FixedQ4816 t23, int segmentIndex) {
        var gap01 = ExactQ16(value: t01);
        var gap12 = ExactQ16(value: t12);
        var gap23 = ExactQ16(value: t23);
        // m1 = (p2 − p1) + t12·((p1 − p0)/t01 − (p2 − p0)/(t01 + t12)), and m2 symmetrically; the Bézier handles are
        // a third of each, every term exact.
        Rational Start(FixedQ4816 a0, FixedQ4816 a1, FixedQ4816 a2) {
            var q0 = ExactQ16(value: a0);
            var q1 = ExactQ16(value: a1);
            var q2 = ExactQ16(value: a2);

            return ((q2 - q1) + (gap12 * (((q1 - q0) / gap01) - ((q2 - q0) / (gap01 + gap12)))));
        }
        Rational End(FixedQ4816 a1, FixedQ4816 a2, FixedQ4816 a3) {
            var q1 = ExactQ16(value: a1);
            var q2 = ExactQ16(value: a2);
            var q3 = ExactQ16(value: a3);

            return ((q2 - q1) + (gap12 * (((q3 - q2) / gap23) - ((q3 - q1) / (gap12 + gap23)))));
        }

        var m1X = Start(a0: p0.X, a1: p1.X, a2: p2.X);
        var m1Y = Start(a0: p0.Y, a1: p1.Y, a2: p2.Y);
        var m1Z = Start(a0: p0.Z, a1: p1.Z, a2: p2.Z);
        var m2X = End(a1: p1.X, a2: p2.X, a3: p3.X);
        var m2Y = End(a1: p1.Y, a2: p2.Y, a3: p3.Y);
        var m2Z = End(a1: p1.Z, a2: p2.Z, a3: p3.Z);
        var start = new Rational3(X: ExactQ16(value: p1.X), Y: ExactQ16(value: p1.Y), Z: ExactQ16(value: p1.Z));
        var end = new Rational3(X: ExactQ16(value: p2.X), Y: ExactQ16(value: p2.Y), Z: ExactQ16(value: p2.Z));

        return FinishSegment(
            p0: start,
            p1: new Rational3(X: (start.X + (m1X * OneThird)), Y: (start.Y + (m1Y * OneThird)), Z: (start.Z + (m1Z * OneThird))),
            p2: new Rational3(X: (end.X - (m2X * OneThird)), Y: (end.Y - (m2Y * OneThird)), Z: (end.Z - (m2Z * OneThird))),
            p3: end,
            segmentIndex: segmentIndex,
            tangent0: (ExactSqrt(value: ((m1X * m1X) + (m1Z * m1Z))) * OneThird),
            tangent1: (ExactSqrt(value: ((m2X * m2X) + (m2Z * m2Z))) * OneThird)
        );
    }
    /// <summary>Compiles one cubic-Bézier segment between two authored knots: solves the curvature-first system for
    /// the planar tangent lengths, lifts the elevation onto the knots' grades (<see cref="KnotGrades"/>) over those
    /// same handles, rounds every control point and derivative point once from the exact geometry, and builds the
    /// Simpson arc-length table along the three-dimensional curve.</summary>
    internal static CurvatureSplineSegment CompileSegment(CurvatureSplineKnot start, CurvatureSplineKnot end, Rational startGrade, Rational endGrade, int segmentIndex) {
        var p0X = ExactQ16(value: start.X);
        var p0Z = ExactQ16(value: start.Z);
        var p3X = ExactQ16(value: end.X);
        var p3Z = ExactQ16(value: end.Z);

        var chordX = (p3X - p0X);
        var chordZ = (p3Z - p0Z);
        var chordLengthSquared = ((chordX * chordX) + (chordZ * chordZ));

        if (SignOf(value: (chordLengthSquared - Square(value: ExactQ16(value: CurvatureSpline.MinChordLength)))) < 0) {
            throw new CurvatureSplineException(
                detail: $"the planar chord is shorter than {CurvatureSpline.MinChordLength}.",
                refusal: CurvatureSplineRefusal.ZeroLengthChord,
                segmentIndex: segmentIndex
            );
        }

        var (sin0, cos0) = SecondOrderExactMath.SinCosExact(
            numerator: start.TangentYaw.Value,
            denominator: (1L << FixedQ4816.FractionBitCount)
        );
        var (sin1, cos1) = SecondOrderExactMath.SinCosExact(
            numerator: end.TangentYaw.Value,
            denominator: (1L << FixedQ4816.FractionBitCount)
        );
        var t0X = new Rational(
            cos0,
            (BigInteger.One << SecondOrderExactMath.GuardFractionBitCount)
        );
        var t0Z = new Rational(
            sin0,
            (BigInteger.One << SecondOrderExactMath.GuardFractionBitCount)
        );
        var t1X = new Rational(
            cos1,
            (BigInteger.One << SecondOrderExactMath.GuardFractionBitCount)
        );
        var t1Z = new Rational(
            sin1,
            (BigInteger.One << SecondOrderExactMath.GuardFractionBitCount)
        );

        var s0 = Cross2(
            ax: t0X,
            az: t0Z,
            bx: chordX,
            bz: chordZ
        );
        var s1 = Cross2(
            ax: t1X,
            az: t1Z,
            bx: chordX,
            bz: chordZ
        );
        var w = Cross2(
            ax: t0X,
            az: t0Z,
            bx: t1X,
            bz: t1Z
        );
        var kappa0 = ExactQ16(value: start.Curvature);
        var kappa1 = ExactQ16(value: end.ArrivingCurvature);
        Rational tangent0, tangent1, p1X, p1Z, p2X, p2Z;

        if (
            RationalIsZero(value: kappa0) &&
            RationalIsZero(value: kappa1) &&
            TangentAlongChord(tangentX: t0X, tangentZ: t0Z, cross: s0, chordX: chordX, chordZ: chordZ, chordLengthSquared: chordLengthSquared) &&
            TangentAlongChord(tangentX: t1X, tangentZ: t1Z, cross: s1, chordX: chordX, chordZ: chordZ, chordLengthSquared: chordLengthSquared)
        ) {
            // A straight: the exact line between the knots, its control points a third of the chord in from each end.
            (tangent0, tangent1) = AdmitOrRefuse(
                chordLengthSquared: chordLengthSquared,
                l0: (ExactSqrt(value: chordLengthSquared) * OneThird),
                l1: (ExactSqrt(value: chordLengthSquared) * OneThird),
                segmentIndex: segmentIndex
            );
            p1X = (p0X + (chordX * OneThird));
            p1Z = (p0Z + (chordZ * OneThird));
            p2X = (p3X - (chordX * OneThird));
            p2Z = (p3Z - (chordZ * OneThird));
        } else {
            var searchHigh = (((Abs(value: chordX) + Abs(value: chordZ)) * new Rational(
                ((BigInteger)CurvatureSpline.MaxTangentChordRatio),
                BigInteger.One
            )) + Rational.One);

            (tangent0, tangent1) = SolveTangentLengths(
                chordLengthSquared: chordLengthSquared,
                kappa0: kappa0,
                kappa1: kappa1,
                s0: s0,
                s1: s1,
                searchHigh: searchHigh,
                segmentIndex: segmentIndex,
                w: w
            );
            p1X = (p0X + (tangent0 * t0X));
            p1Z = (p0Z + (tangent0 * t0Z));
            p2X = (p3X - (tangent1 * t1X));
            p2Z = (p3Z - (tangent1 * t1Z));
        }

        var y0 = ExactQ16(value: start.Elevation);
        var y3 = ExactQ16(value: end.Elevation);

        return FinishSegment(
            p0: new Rational3(X: p0X, Y: y0, Z: p0Z),
            p1: new Rational3(X: p1X, Y: (y0 + (startGrade * tangent0)), Z: p1Z),
            p2: new Rational3(X: p2X, Y: (y3 - (endGrade * tangent1)), Z: p2Z),
            p3: new Rational3(X: p3X, Y: y3, Z: p3Z),
            segmentIndex: segmentIndex,
            tangent0: tangent0,
            tangent1: tangent1
        );
    }
    // The tail both forms share: derivative control points from the exact (pre-rounding) geometry, the speed floor,
    // the three-dimensional arc table, and one rounding of every raw to Q32.
    private static CurvatureSplineSegment FinishSegment(Rational3 p0, Rational3 p1, Rational3 p2, Rational3 p3, Rational tangent0, Rational tangent1, int segmentIndex) {
        var d0 = ((p1 - p0) * RationalThree);
        var d1 = ((p2 - p1) * RationalThree);
        var d2 = ((p3 - p2) * RationalThree);
        var e0 = ((d1 - d0) * RationalTwo);
        var e1 = ((d2 - d1) * RationalTwo);

        CheckInteriorCusp(
            a0: d0,
            a1: d1,
            a2: d2,
            segmentIndex: segmentIndex
        );

        var table = BuildArcTable(
            d0: d0,
            d1: d1,
            d2: d2,
            segmentIndex: segmentIndex
        );
        long Round(Rational value, string name) => RoundQ32(
            detail: $"the control point {name}",
            segmentIndex: segmentIndex,
            value: value
        );

        return new() {
            ArcTable = table,
            D0X = Round(value: d0.X, name: "D0.x"),
            D0Y = Round(value: d0.Y, name: "D0.y"),
            D0Z = Round(value: d0.Z, name: "D0.z"),
            D1X = Round(value: d1.X, name: "D1.x"),
            D1Y = Round(value: d1.Y, name: "D1.y"),
            D1Z = Round(value: d1.Z, name: "D1.z"),
            D2X = Round(value: d2.X, name: "D2.x"),
            D2Y = Round(value: d2.Y, name: "D2.y"),
            D2Z = Round(value: d2.Z, name: "D2.z"),
            E0X = Round(value: e0.X, name: "E0.x"),
            E0Y = Round(value: e0.Y, name: "E0.y"),
            E0Z = Round(value: e0.Z, name: "E0.z"),
            E1X = Round(value: e1.X, name: "E1.x"),
            E1Y = Round(value: e1.Y, name: "E1.y"),
            E1Z = Round(value: e1.Z, name: "E1.z"),
            LengthRaw = table[^1],
            P0X = Round(value: p0.X, name: "P0.x"),
            P0Y = Round(value: p0.Y, name: "P0.y"),
            P0Z = Round(value: p0.Z, name: "P0.z"),
            P1X = Round(value: p1.X, name: "P1.x"),
            P1Y = Round(value: p1.Y, name: "P1.y"),
            P1Z = Round(value: p1.Z, name: "P1.z"),
            P2X = Round(value: p2.X, name: "P2.x"),
            P2Y = Round(value: p2.Y, name: "P2.y"),
            P2Z = Round(value: p2.Z, name: "P2.z"),
            P3X = Round(value: p3.X, name: "P3.x"),
            P3Y = Round(value: p3.Y, name: "P3.y"),
            P3Z = Round(value: p3.Z, name: "P3.z"),
            StationRaw = 0L, // filled in by the caller once every segment's LengthRaw is known.
            Tangent0LengthRaw = Round(value: tangent0, name: "handle length l0"),
            Tangent1LengthRaw = Round(value: tangent1, name: "handle length l1"),
        };
    }
    // An exact three-dimensional point or vector of the compile chain.
    private readonly record struct Rational3(Rational X, Rational Y, Rational Z) {
        public static Rational3 operator +(Rational3 left, Rational3 right) => new(X: (left.X + right.X), Y: (left.Y + right.Y), Z: (left.Z + right.Z));
        public static Rational3 operator -(Rational3 left, Rational3 right) => new(X: (left.X - right.X), Y: (left.Y - right.Y), Z: (left.Z - right.Z));
        public static Rational3 operator *(Rational3 vector, Rational scalar) => new(X: (vector.X * scalar), Y: (vector.Y * scalar), Z: (vector.Z * scalar));
        public Rational Dot(Rational3 other) => (((X * other.X) + (Y * other.Y)) + (Z * other.Z));
    }

    private static Rational Abs(Rational value) =>
        ((SignOf(value: value) < 0)
            ? -value
            : value
        );
    private static (Rational L0, Rational L1) AdmitOrRefuse(Rational l0, Rational l1, Rational chordLengthSquared, int segmentIndex) {
        if (!IsAdmissible(
            chordLengthSquared: chordLengthSquared,
            l0: l0,
            l1: l1
        )) {
            throw new CurvatureSplineException(
                detail: "the unique tangent-length solution falls outside the authoring bounds.",
                refusal: CurvatureSplineRefusal.CurvatureUnreachable,
                segmentIndex: segmentIndex
            );
        }

        return (l0, l1);
    }
    private static long[] BuildArcTable(Rational3 d0, Rational3 d1, Rational3 d2, int segmentIndex) {
        var subintervalCount = MinSubintervalCount;

        var (table, speeds) = BuildArcTableAt(
            coarseSpeeds: null,
            d0: d0,
            d1: d1,
            d2: d2,
            segmentIndex: segmentIndex,
            subintervalCount: subintervalCount
        );

        while (true) {
            var refinedCount = (subintervalCount * 2);

            if (refinedCount > MaxSubintervalCount) {
                throw new CurvatureSplineException(
                    detail: $"the arc-length table's estimated error did not fall under its scaled bound within {MaxSubintervalCount} panels.",
                    refusal: CurvatureSplineRefusal.ArcLengthErrorUnbounded,
                    segmentIndex: segmentIndex
                );
            }

            var (refinedTable, refinedSpeeds) = BuildArcTableAt(
                coarseSpeeds: speeds,
                d0: d0,
                d1: d1,
                d2: d2,
                segmentIndex: segmentIndex,
                subintervalCount: refinedCount
            );
            var quadratureError = MaxQuadratureError(
                coarse: table,
                fine: refinedTable
            );
            var linearError = MaxLinearizationError(
                speeds: refinedSpeeds,
                subintervalCount: refinedCount
            );
            var boundRaw = ScaledErrorBoundRaw(lengthRaw: refinedTable[^1]);
            var errorBound = new Rational(
                boundRaw,
                (BigInteger.One << CurvatureSpline.CoefficientFractionBitCount)
            );

            if (
                (quadratureError <= boundRaw) &&
                (SignOf(value: (linearError - errorBound)) <= 0)
            ) {
                return refinedTable;
            }

            table = refinedTable;
            speeds = refinedSpeeds;
            subintervalCount = refinedCount;
        }
    }
    // Composite Simpson over `subintervalCount` subintervals of |B'(t)|, evaluated exactly at t = j/(2·count) from
    // the pre-rounding derivative control points, cumulative sums formed exactly and rounded ONCE each to Q32.
    // Returns the speed samples alongside the table — BuildArcTable's own Richardson/linearization checks read them
    // without re-evaluating |B'(t)|.
    private static (long[] Table, Rational[] Speeds) BuildArcTableAt(int subintervalCount, Rational[]? coarseSpeeds, Rational3 d0, Rational3 d1, Rational3 d2, int segmentIndex) {
        var speeds = new Rational[((2 * subintervalCount) + 1)];

        for (var j = 0; (j <= (2 * subintervalCount)); ++j) {
            // A doubling's even-indexed samples sit exactly on the coarse grid, so the coarse speeds carry over and
            // only the odd half is rooted afresh.
            if (
                (coarseSpeeds is not null) &&
                (0 == (j & 1))
            ) {
                speeds[j] = coarseSpeeds[(j >> 1)];

                continue;
            }

            var t = new Rational(
                (BigInteger.One * j),
                (BigInteger.One * (2 * subintervalCount))
            );
            var oneMinusT = (Rational.One - t);
            var velocity = (((d0 * (oneMinusT * oneMinusT)) + (d1 * ((RationalTwo * oneMinusT) * t))) + (d2 * (t * t)));

            speeds[j] = ExactSqrt(value: velocity.Dot(other: velocity));
        }

        var table = new long[(subintervalCount + 1)];
        var cumulative = RationalZero;
        var panelTimesSix = new Rational(
            ((subintervalCount * 6) * BigInteger.One),
            BigInteger.One
        );

        table[0] = 0L;

        for (var j = 0; (j < subintervalCount); ++j) {
            var increment = (((speeds[(2 * j)] + (RationalFour * speeds[((2 * j) + 1)])) + speeds[((2 * j) + 2)]) / panelTimesSix);

            cumulative += increment;
            table[(j + 1)] = RoundQ32(
                detail: $"the arc-length table entry at t = {(j + 1)}/{subintervalCount}",
                segmentIndex: segmentIndex,
                value: cumulative
            );
        }

        for (var j = 1; (j < table.Length); ++j) {
            if (table[j] <= table[(j - 1)]) {
                throw new CurvatureSplineException(
                    detail: "the arc-length table failed to advance strictly — the segment's speed underflowed the Q32 raw carrier.",
                    refusal: CurvatureSplineRefusal.InteriorCusp,
                    segmentIndex: segmentIndex
                );
            }
        }

        return (table, speeds);
    }
    private static List<Rational[]> BuildSturmSequence(Rational[] polynomial) {
        var sequence = new List<Rational[]> { polynomial, RationalPolynomial.DerivativeOf(coefficients: polynomial) };

        while (!IsZeroPolynomial(coefficients: sequence[^1])) {
            var remainder = RationalPolynomial.RemainderOf(
                dividend: sequence[^2],
                divisor: sequence[^1]
            );
            var negated = new Rational[remainder.Length];

            for (var i = 0; (i < remainder.Length); ++i) { negated[i] = -remainder[i]; }

            sequence.Add(item: negated);
        }

        return sequence;
    }
    // Certifies whether the root isolated inside [lo, hi] is admissible, refining the bracket up to
    // CertificationRefinementBudget extra bisections when the interval straddles a bound. Returns Uncertain, with
    // the bracket at whatever width the budget reached, when a bound cannot be decided within it — the caller
    // refuses rather than picking a side.
    private static (AdmissibilityVerdict Verdict, Rational Lo, Rational Hi) CertifyAdmissibility(Rational[] quartic, Rational lo, Rational hi, Rational s0, Rational kappa0, Rational w, Rational chordLengthSquared) {
        for (var attempt = 0; ; ++attempt) {
            var (l1Lo, l1Hi) = L1Range(
                hi: hi,
                kappa0: kappa0,
                lo: lo,
                s0: s0,
                w: w
            );
            var verdict = ClassifyAdmissibility(
                chordLengthSquared: chordLengthSquared,
                l0Hi: hi,
                l0Lo: lo,
                l1Hi: l1Hi,
                l1Lo: l1Lo
            );

            if (
                (verdict != AdmissibilityVerdict.Uncertain) ||
                (attempt >= CertificationRefinementBudget)
            ) {
                return (verdict, lo, hi);
            }

            (lo, hi) = RefineBracket(
                hi: hi,
                lo: lo,
                polynomial: quartic
            );
        }
    }
    // Bounds the minimum of |B'(t)|² over t ∈ [0, 1] (a degree-4 polynomial in t, built from the quadratic
    // derivative control points): the endpoints, plus, at every critical point the tangent-length solve's own Sturm
    // isolation finds exactly (applied here to the cubic derivative — no float, no iteration-order dependence), the
    // smallest of the speed evaluated at that bracket's two endpoints and its midpoint. That is a GUARD-PRECISION
    // approximation of the true minimum, not a certified interval bound the way the admissibility/tie decisions
    // above are: a rigorous bound would need a derivative-magnitude bound on this quartic, which has no cheap closed
    // form. The residual is bounded in practice by how much |B'|² can vary across a bracket already isolated to
    // width < 2^-96 (IsolateRoots' own GuardWidth) — for the polynomial coefficients this method builds (bounded by
    // the admitted tangent lengths, themselves capped at 4·chord ≤ 8·MaxCoordinate), that variation is many orders
    // of magnitude below MinSpeedFloor²'s own scale, so sampling three points per bracket rather than one costs
    // nothing observable while remaining conservative: taking the SMALLEST of the three can only lower the reported
    // minimum, never raise it, so this can only refuse a curve the single-sample check would have admitted, never
    // the reverse.
    private static void CheckInteriorCusp(Rational3 a0, Rational3 a1, Rational3 a2, int segmentIndex) {
        // B'(t) = a0 + t·b1 + t²·b2, with b1 = 2(a1 − a0) and b2 = a0 − 2a1 + a2, in every axis.
        var b1 = ((a1 - a0) * RationalTwo);
        var b2 = ((a0 - (a1 * RationalTwo)) + a2);

        // |B'|²(t) expanded to a degree-4 polynomial in t.
        var c0 = a0.Dot(other: a0);
        var c1 = (RationalTwo * a0.Dot(other: b1));
        var c2 = (b1.Dot(other: b1) + (RationalTwo * a0.Dot(other: b2)));
        var c3 = (RationalTwo * b1.Dot(other: b2));
        var c4 = b2.Dot(other: b2);
        var speedSquared = new[] { c0, c1, c2, c3, c4 };

        var minimum = RationalPolynomial.Evaluate(
            coefficients: speedSquared,
            x: RationalZero
        );
        var atOne = RationalPolynomial.Evaluate(
            coefficients: speedSquared,
            x: Rational.One
        );

        if (SignOf(value: (atOne - minimum)) < 0) { minimum = atOne; }

        var derivative = RationalPolynomial.DerivativeOf(coefficients: speedSquared);

        if (!IsZeroPolynomial(coefficients: derivative)) {
            foreach (var (lo, hi) in IsolateRoots(
                polynomial: derivative,
                lo: RationalZero,
                hi: Rational.One
            )) {
                var candidate = RationalPolynomial.Evaluate(
                    coefficients: speedSquared,
                    x: ((lo + hi) * OneHalf)
                );
                var atLo = RationalPolynomial.Evaluate(
                    coefficients: speedSquared,
                    x: lo
                );
                var atHi = RationalPolynomial.Evaluate(
                    coefficients: speedSquared,
                    x: hi
                );

                if (SignOf(value: (atLo - candidate)) < 0) { candidate = atLo; }
                if (SignOf(value: (atHi - candidate)) < 0) { candidate = atHi; }
                if (SignOf(value: (candidate - minimum)) < 0) { minimum = candidate; }
            }
        }

        var floorSquared = Square(value: ExactQ16(value: CurvatureSpline.MinSpeedFloor));

        if (SignOf(value: (minimum - floorSquared)) < 0) {
            throw new CurvatureSplineException(
                detail: "the segment's speed |B'(t)| dips below the speed floor somewhere on [0, 1].",
                refusal: CurvatureSplineRefusal.InteriorCusp,
                segmentIndex: segmentIndex
            );
        }
    }
    // Classifies the FOUR admissibility inequalities (l0 ≥ min, l1 ≥ min, l0² ≤ cap², l1² ≤ cap²) against the
    // interval [l0Lo, l0Hi] × [l1Lo, l1Hi]: Inadmissible when the interval's OWN best case already fails one
    // inequality (so the true root fails it too, wherever inside the interval it sits), Admissible when the
    // interval's OWN worst case already satisfies every inequality, Uncertain — the interval straddles at least one
    // bound — otherwise.
    private static AdmissibilityVerdict ClassifyAdmissibility(Rational l0Lo, Rational l0Hi, Rational l1Lo, Rational l1Hi, Rational chordLengthSquared) {
        var min = ExactQ16(value: CurvatureSpline.MinTangentLength);
        var capSquared = (chordLengthSquared * new Rational(
            (((BigInteger)CurvatureSpline.MaxTangentChordRatio) * CurvatureSpline.MaxTangentChordRatio),
            BigInteger.One
        ));

        var (l0SqLo, l0SqHi) = SquareRange(
            hi: l0Hi,
            lo: l0Lo
        );
        var (l1SqLo, l1SqHi) = SquareRange(
            hi: l1Hi,
            lo: l1Lo
        );

        if (
            (SignOf(value: (l0Hi - min)) < 0) ||
            (SignOf(value: (l1Hi - min)) < 0) ||
            (SignOf(value: (l0SqLo - capSquared)) > 0) ||
            (SignOf(value: (l1SqLo - capSquared)) > 0)
        ) {
            return AdmissibilityVerdict.Inadmissible;
        }

        return (
            (
                (SignOf(value: (l0Lo - min)) >= 0) &&
                (SignOf(value: (l1Lo - min)) >= 0) &&
                (SignOf(value: (l0SqHi - capSquared)) <= 0) &&
                (SignOf(value: (l1SqHi - capSquared)) <= 0)
            )
            ? AdmissibilityVerdict.Admissible
            : AdmissibilityVerdict.Uncertain
        );
    }
    private static Rational Cross2(Rational ax, Rational az, Rational bx, Rational bz) =>
        ((ax * bz) - (az * bx));
    // --- Sturm-sequence real-root isolation over RationalPolynomial's coefficient kernels, shared by the tangent-length
    // quartic and the interior-cusp cubic. Coefficients are ascending by degree, and the zero polynomial has degree −1,
    // so callers never confuse it with a nonzero constant. ---

    private static Rational ExactQ16(FixedQ4816 value) =>
        new(
            value.Value,
            (BigInteger.One << FixedQ4816.FractionBitCount)
        );
    // The one guard-scale square root the exact chain uses (§1.6's "guard-scale integer sqrt"): a deterministic,
    // no-float floor(√value · 2^GuardBits), never narrowed until the caller's own closing rounding.
    private static Rational ExactSqrt(Rational value) {
        var numerator = (value.Numerator * value.Denominator.Sign);
        var denominator = BigInteger.Abs(value: value.Denominator);
        var scaled = ((numerator << (2 * GuardBits)) / denominator);
        var root = BigIntegerFunctions.SquareRoot(value: scaled);

        return new Rational(
            root,
            (BigInteger.One << GuardBits)
        );
    }
    private static bool IntervalNarrowerThanGuard(Rational lo, Rational hi) =>
        (SignOf(value: ((hi - lo) - GuardWidth)) < 0);
    private static bool IsAdmissible(Rational l0, Rational l1, Rational chordLengthSquared) {
        var min = ExactQ16(value: CurvatureSpline.MinTangentLength);
        var capSquared = (chordLengthSquared * new Rational(
            (((BigInteger)CurvatureSpline.MaxTangentChordRatio) * CurvatureSpline.MaxTangentChordRatio),
            BigInteger.One
        ));

        return (
            (SignOf(value: (l0 - min)) >= 0) &&
            (SignOf(value: (l1 - min)) >= 0) &&
            (SignOf(value: ((l0 * l0) - capSquared)) <= 0) &&
            (SignOf(value: ((l1 * l1) - capSquared)) <= 0)
        );
    }
    private static bool IsZeroPolynomial(Rational[] coefficients) =>
        (RationalPolynomial.DegreeOf(coefficients: coefficients) < 0);
    // Isolates every real root of `polynomial` within (lo, hi] to width < 2^-GuardBits, as disjoint ascending
    // brackets each certified (by the Sturm sign-variation count) to contain exactly one root. Deterministic: query
    // points that land exactly on a root are nudged by a fixed, tiny epsilon rather than special-cased, so the same
    // sequence of Sturm evaluations runs for a given polynomial and search interval every time.
    private static List<(Rational Lo, Rational Hi)> IsolateRoots(Rational[] polynomial, Rational lo, Rational hi) {
        var sequence = BuildSturmSequence(polynomial: polynomial).Select(selector: IntegerCoefficients).ToArray();
        var results = new List<(Rational, Rational)>();

        if (sequence[0].Length == 0) { return results; }

        var boundedLo = NudgeAwayFromRoot(
            leading: sequence[0],
            x: lo,
            negative: true
        );
        var boundedHi = NudgeAwayFromRoot(
            leading: sequence[0],
            x: hi,
            negative: false
        );
        var stack = new Stack<(Rational Lo, Rational Hi)>();

        stack.Push(item: (boundedLo, boundedHi));

        while (stack.Count > 0) {
            var (a, b) = stack.Pop();
            var count = (SignVariationsAt(
                sequence: sequence,
                x: a
            ) - SignVariationsAt(
                sequence: sequence,
                x: b
            ));

            if (count <= 0) { continue; }

            if (count == 1) {
                var narrowLo = a;
                var narrowHi = b;

                while (!IntervalNarrowerThanGuard(
                    hi: narrowHi,
                    lo: narrowLo
                )) {
                    var mid = NudgeAwayFromRoot(
                        leading: sequence[0],
                        x: ((narrowLo + narrowHi) * OneHalf),
                        negative: false
                    );
                    var leftCount = (SignVariationsAt(
                        sequence: sequence,
                        x: narrowLo
                    ) - SignVariationsAt(
                        sequence: sequence,
                        x: mid
                    ));

                    if (leftCount >= 1) { narrowHi = mid; } else { narrowLo = mid; }
                }

                results.Add(item: (narrowLo, narrowHi));
                continue;
            }

            var split = NudgeAwayFromRoot(
                leading: sequence[0],
                x: ((a + b) * OneHalf),
                negative: false
            );

            stack.Push(item: (split, b));
            stack.Push(item: (a, split));
        }

        return results;
    }
    // l1 as a function of l0 (E0 solved for l1) is monotonic over l0 > 0: its derivative −3·κ0·l0/w has a fixed
    // sign, since κ0 and w are both nonzero constants for one segment's solve. So l1's exact range over [lo, hi] is
    // achieved AT the two endpoints — no interior extremum to miss — and evaluating both and sorting is a tight
    // enclosure, not merely a valid one.
    private static (Rational Lo, Rational Hi) L1Range(Rational lo, Rational hi, Rational s0, Rational kappa0, Rational w) {
        var atLo = ((s0 - (((ThreeHalves * kappa0) * lo) * lo)) / w);
        var atHi = ((s0 - (((ThreeHalves * kappa0) * hi) * hi)) / w);

        return ((SignOf(value: (atHi - atLo)) < 0)
            ? (atHi, atLo)
            : (atLo, atHi)
        );
    }
    // A per-panel proxy for how far CompiledCurvatureSpline.InvertArcTable's own linear-in-t interpolation can drift
    // from the true arc-length parameterization within one panel: the gap between the panel's midpoint speed and
    // the average of its endpoint speeds, scaled by the panel's own t-width — zero for a panel with genuinely
    // constant speed, shrinking toward zero as the panel narrows for a smooth segment. A conservative engineering
    // estimate, not a proven tight bound (the standard Simpson error term depends on a fourth derivative this
    // integrand — a square root of a quadratic — does not carry a cheap closed form for); the scaled bound's own
    // floor (ArcLengthMinimumErrorBoundRaw) is sized so refining a short segment past it buys nothing observable at
    // the Q16 scale a caller ever reads.
    private static Rational MaxLinearizationError(Rational[] speeds, int subintervalCount) {
        var deltaT = new Rational(
            BigInteger.One,
            (BigInteger.One * subintervalCount)
        );
        var max = RationalZero;

        for (var j = 0; (j < subintervalCount); ++j) {
            var left = speeds[(2 * j)];
            var mid = speeds[((2 * j) + 1)];
            var right = speeds[((2 * j) + 2)];
            var estimate = Abs(value: (((((RationalTwo * mid) - left) - right) * deltaT) * OneThird));

            if (SignOf(value: (estimate - max)) > 0) { max = estimate; }
        }

        return max;
    }
    // The largest disagreement between a coarser table's own station and the finer table's matching station (every
    // other entry, since the finer table has exactly double the panels) — a Richardson estimate of the Simpson
    // quadrature error the coarser table carries at every cumulative station, not merely its final total.
    private static long MaxQuadratureError(long[] coarse, long[] fine) {
        var max = 0L;

        for (var j = 0; (j < coarse.Length); ++j) {
            var diff = Math.Abs(value: (fine[(2 * j)] - coarse[j]));

            if (diff > max) { max = diff; }
        }

        return max;
    }
    private static Rational NudgeAwayFromRoot(Rational[] leading, Rational x, bool negative) {
        var step = (negative
            ? -RootNudge
            : RootNudge
        );
        var guard = 0;

        while (SignOf(value: RationalPolynomial.Evaluate(
            coefficients: leading,
            x: x
        )) == 0) {
            x = (x + step);

            if (++guard > 64) { break; } // a polynomial identically zero at every nudge cannot occur for our inputs.
        }

        return x;
    }
    private static Rational NudgeAwayFromRoot(BigInteger[] leading, Rational x, bool negative) {
        var step = (negative ? -RootNudge : RootNudge);
        var guard = 0;

        while (IntegerPolynomialSign(coefficients: leading, x: x) == 0) {
            x += step;
            if (++guard > 64) { break; }
        }
        return x;
    }
    private static bool RationalIsZero(Rational value) =>
        value.Numerator.IsZero;
    // Refines an isolated bracket — known, by construction, to contain exactly one root of `polynomial` — by direct
    // bisection on the polynomial's own sign, halving the width each call. Never used to FIND a root; only to narrow
    // where inside an already-certain one an admissibility bound or an objective tie sits.
    private static (Rational Lo, Rational Hi) RefineBracket(Rational[] polynomial, Rational lo, Rational hi) {
        var signAtLo = SignOf(value: RationalPolynomial.Evaluate(
            coefficients: polynomial,
            x: lo
        ));
        var mid = NudgeAwayFromRoot(
            leading: polynomial,
            negative: false,
            x: ((lo + hi) * OneHalf)
        );
        var signAtMid = SignOf(value: RationalPolynomial.Evaluate(
            coefficients: polynomial,
            x: mid
        ));

        return ((signAtMid == signAtLo)
            ? (mid, hi)
            : (lo, mid)
        );
    }
    private static long RoundQ32(Rational value, int segmentIndex, string detail) {
        if (!FixedPointRounding.TryRoundRational(
            numerator: value.Numerator,
            denominator: value.Denominator,
            fractionBitCount: CurvatureSpline.CoefficientFractionBitCount,
            result: out var raw
        )) {
            throw new CurvatureSplineException(
                detail: $"{detail} does not fit the Q32 coefficient carrier.",
                refusal: CurvatureSplineRefusal.CarrierOverflow,
                segmentIndex: segmentIndex
            );
        }

        return raw;
    }
    // The error bound BuildArcTable's Richardson/linearization checks compare against, Q32 raw: relative to the
    // segment's own (already computed) arc length, floored at ArcLengthMinimumErrorBoundRaw so a very short segment
    // is never asked for an unreachable absolute precision.
    private static long ScaledErrorBoundRaw(long lengthRaw) {
        var scaled = (lengthRaw >> CurvatureSpline.ArcLengthRelativeErrorShift);

        return ((scaled > CurvatureSpline.ArcLengthMinimumErrorBoundRaw)
            ? scaled
            : CurvatureSpline.ArcLengthMinimumErrorBoundRaw
        );
    }
    private static int SignOf(Rational value) =>
        (value.Numerator.Sign * value.Denominator.Sign);
    // A positive common denominator and positive coefficient gcd scale the polynomial without changing any sign
    // or root. Do this once per Sturm member instead of reducing rational intermediates at every bisection point.
    private static BigInteger[] IntegerCoefficients(Rational[] coefficients) {
        var degree = RationalPolynomial.DegreeOf(coefficients: coefficients);

        if (degree < 0) { return []; }
        var denominator = BigInteger.One;

        for (var index = 0; (index <= degree); index++) {
            var next = BigInteger.Abs(value: coefficients[index].Denominator);

            denominator = ((denominator / BigInteger.GreatestCommonDivisor(left: denominator, right: next)) * next);
        }
        var integers = new BigInteger[(degree + 1)];
        var content = BigInteger.Zero;

        for (var index = 0; (index <= degree); index++) {
            integers[index] = (coefficients[index].Numerator * (denominator / coefficients[index].Denominator));
            content = BigInteger.GreatestCommonDivisor(left: content, right: integers[index]);
        }
        if (content > BigInteger.One) {
            for (var index = 0; (index <= degree); index++) { integers[index] /= content; }
        }
        return integers;
    }
    // Homogeneous Horner evaluation computes denominator^degree * polynomial(numerator / denominator).
    // The denominator is positive, so the integer's sign is exactly the rational polynomial's sign, including zero.
    private static int IntegerPolynomialSign(BigInteger[] coefficients, Rational x) {
        if (coefficients.Length == 0) { return 0; }
        var denominator = BigInteger.Abs(value: x.Denominator);
        var numerator = (x.Numerator * x.Denominator.Sign);
        var power = BigInteger.One;
        var value = coefficients[^1];

        for (var index = (coefficients.Length - 2); (index >= 0); index--) {
            power *= denominator;
            value = ((value * numerator) + (coefficients[index] * power));
        }
        return value.Sign;
    }
    private static int SignVariationsAt(BigInteger[][] sequence, Rational x) {
        var variations = 0;
        var previousSign = 0;

        foreach (var polynomial in sequence) {
            var sign = IntegerPolynomialSign(
                coefficients: polynomial,
                x: x
            );

            if (sign == 0) { continue; }
            if (
                (previousSign != 0) &&
                (sign != previousSign)
            ) { ++variations; }

            previousSign = sign;
        }

        return variations;
    }
    // Solves E0: (3/2)κ0·l0² + w·l1 − s0 = 0, E1: (3/2)κ1·l1² + w·l0 + s1 = 0 for the admissible (l0, l1) pair,
    // exactly per the branch table derived from the two equations, and picks deterministically among multiple
    // admissible roots by minimizing l0² + l1² (tie-broken by the smaller l0, which the ascending isolation order
    // already produces first).
    private static (Rational L0, Rational L1) SolveTangentLengths(Rational chordLengthSquared, Rational kappa0, Rational kappa1, Rational s0, Rational s1, int segmentIndex, Rational searchHigh, Rational w) {
        var kappa0Zero = RationalIsZero(value: kappa0);
        var kappa1Zero = RationalIsZero(value: kappa1);
        var wZero = RationalIsZero(value: w);

        if (!wZero) {
            if (
                !kappa0Zero &&
                !kappa1Zero
            ) {
                var c0 = ((((ThreeHalves * kappa1) * s0) * s0) + ((s1 * w) * w));
                var c1 = ((w * w) * w);
                var c2 = -(((NineHalves * kappa0) * kappa1) * s0);
                var c4 = (((TwentySevenEighths * kappa0) * kappa0) * kappa1);
                var quartic = new[] { c0, c1, c2, RationalZero, c4 };
                var brackets = IsolateRoots(
                    polynomial: quartic,
                    lo: ExactQ16(value: CurvatureSpline.MinTangentLength),
                    hi: searchHigh
                );
                var best = default((Rational Lo, Rational Hi, Rational FLo, Rational FHi)?);

                // Recomputes an (Lo, Hi, FLo, FHi) tuple's l0²+l1² objective interval after RefineBracket narrows it.
                (Rational Lo, Rational Hi, Rational FLo, Rational FHi) Recompute(Rational lo, Rational hi) {
                    var (l1Lo, l1Hi) = L1Range(
                        hi: hi,
                        kappa0: kappa0,
                        lo: lo,
                        s0: s0,
                        w: w
                    );
                    var (l0SqLo, l0SqHi) = SquareRange(
                        hi: hi,
                        lo: lo
                    );
                    var (l1SqLo, l1SqHi) = SquareRange(
                        hi: l1Hi,
                        lo: l1Lo
                    );

                    return (lo, hi, (l0SqLo + l1SqLo), (l0SqHi + l1SqHi));
                }

                foreach (var (isolatedLo, isolatedHi) in brackets) {
                    var (verdict, lo, hi) = CertifyAdmissibility(
                        chordLengthSquared: chordLengthSquared,
                        hi: isolatedHi,
                        kappa0: kappa0,
                        lo: isolatedLo,
                        quartic: quartic,
                        s0: s0,
                        w: w
                    );

                    if (verdict == AdmissibilityVerdict.Inadmissible) { continue; }
                    if (verdict == AdmissibilityVerdict.Uncertain) {
                        throw new CurvatureSplineException(
                            detail: $"a tangent-length root lies within {CertificationRefinementBudget} extra bisections of an authoring bound; refusing rather than choosing across the boundary.",
                            refusal: CurvatureSplineRefusal.CurvatureUnreachable,
                            segmentIndex: segmentIndex
                        );
                    }

                    var candidate = Recompute(
                        hi: hi,
                        lo: lo
                    );

                    if (best is null) {
                        best = candidate;
                        continue;
                    }

                    // `best` was visited first (ascending l0). Certainly smaller (candidate.FHi < best.FLo) replaces
                    // it; certainly not smaller (candidate.FLo ≥ best.FHi) keeps it; otherwise the two objective
                    // intervals overlap, and refining WHICHEVER is wider — the one still carrying most of the shared
                    // uncertainty — separates them or exhausts the budget. On exhaustion the two roots' minimum
                    // l0²+l1² values are tied at guard precision: the documented policy keeps `best`, the smaller-l0
                    // root the ascending isolation order visited first, rather than an unproved exact tie rule.
                    for (var attempt = 0; ; ++attempt) {
                        if (SignOf(value: (candidate.FHi - best.Value.FLo)) < 0) {
                            best = candidate;
                            break;
                        }
                        if (
                            (SignOf(value: (candidate.FLo - best.Value.FHi)) >= 0) ||
                            (attempt >= CertificationRefinementBudget)
                        ) {
                            break;
                        }

                        var bestWidth = (best.Value.Hi - best.Value.Lo);
                        var candidateWidth = (candidate.Hi - candidate.Lo);

                        if (SignOf(value: (bestWidth - candidateWidth)) >= 0) {
                            var (refinedLo, refinedHi) = RefineBracket(
                                polynomial: quartic,
                                lo: best.Value.Lo,
                                hi: best.Value.Hi
                            );

                            best = Recompute(
                                hi: refinedHi,
                                lo: refinedLo
                            );
                        } else {
                            var (refinedLo, refinedHi) = RefineBracket(
                                hi: candidate.Hi,
                                lo: candidate.Lo,
                                polynomial: quartic
                            );

                            candidate = Recompute(
                                hi: refinedHi,
                                lo: refinedLo
                            );
                        }
                    }
                }

                if (best is null) {
                    throw new CurvatureSplineException(
                        detail: "no admissible tangent-length pair solves the curvature system within the authoring bounds.",
                        refusal: CurvatureSplineRefusal.CurvatureUnreachable,
                        segmentIndex: segmentIndex
                    );
                }

                // The certified bracket is always far narrower than one Q32 raw (CertificationRefinementBudget's own
                // remarks): even its worst case, 2^-160, is 2^128 narrower than the 2^-32 rounding grid every raw
                // this solve feeds narrows to, so every point inside it — the midpoint, same as an uncertified
                // bracket's representative point — rounds identically. That margin is what makes representing the
                // certified root by its midpoint safe, not a claim that the midpoint IS the algebraic root.
                var winningL0 = ((best.Value.Lo + best.Value.Hi) * OneHalf);
                var winningL1 = ((s0 - (((ThreeHalves * kappa0) * winningL0) * winningL0)) / w);

                return (winningL0, winningL1);
            }
            if (
                kappa0Zero &&
                kappa1Zero
            ) {
                return AdmitOrRefuse(
                    chordLengthSquared: chordLengthSquared,
                    l0: -(s1 / w),
                    l1: (s0 / w),
                    segmentIndex: segmentIndex
                );
            }
            if (kappa0Zero) { // kappa1 != 0
                var l1 = (s0 / w);
                var l0 = ((-s1 - (((ThreeHalves * kappa1) * l1) * l1)) / w);

                return AdmitOrRefuse(
                    chordLengthSquared: chordLengthSquared,
                    l0: l0,
                    l1: l1,
                    segmentIndex: segmentIndex
                );
            }
            { // kappa1Zero, kappa0 != 0
                var l0 = -(s1 / w);
                var l1 = ((s0 - (((ThreeHalves * kappa0) * l0) * l0)) / w);

                return AdmitOrRefuse(
                    chordLengthSquared: chordLengthSquared,
                    l0: l0,
                    l1: l1,
                    segmentIndex: segmentIndex
                );
            }
        }

        // w == 0: the two equations decouple, one per side. The canonical |C|/3 completion (an authored straight
        // segment) needs the chord length regardless of which side's curvature is zero, so it is always formed here.
        var chordLength = ExactSqrt(value: chordLengthSquared);

        Rational tangent0;

        if (!kappa0Zero) {
            var product = (s0 * kappa0);

            if (SignOf(value: product) <= 0) {
                throw new CurvatureSplineException(
                    detail: "w = 0 and κ0 ≠ 0, but s0·κ0 is not strictly positive, so no real tangent length solves the start curvature.",
                    refusal: CurvatureSplineRefusal.TangentCurvatureInconsistent,
                    segmentIndex: segmentIndex
                );
            }

            tangent0 = ExactSqrt(value: (TwoThirds * (s0 / kappa0)));
        } else if (!RationalIsZero(value: s0)) {
            throw new CurvatureSplineException(
                detail: "w = 0 and κ0 = 0, but s0 ≠ 0 — the start tangent and chord geometry cannot meet at zero curvature.",
                refusal: CurvatureSplineRefusal.TangentCurvatureInconsistent,
                segmentIndex: segmentIndex
            );
        } else {
            tangent0 = (chordLength * OneThird);
        }

        Rational tangent1;

        if (!kappa1Zero) {
            var product = (s1 * kappa1);

            if (SignOf(value: product) >= 0) {
                throw new CurvatureSplineException(
                    detail: "w = 0 and κ1 ≠ 0, but s1·κ1 is not strictly negative, so no real tangent length solves the end curvature.",
                    refusal: CurvatureSplineRefusal.TangentCurvatureInconsistent,
                    segmentIndex: segmentIndex
                );
            }

            tangent1 = ExactSqrt(value: -(TwoThirds * (s1 / kappa1)));
        } else if (!RationalIsZero(value: s1)) {
            throw new CurvatureSplineException(
                detail: "w = 0 and κ1 = 0, but s1 ≠ 0 — the end tangent and chord geometry cannot meet at zero curvature.",
                refusal: CurvatureSplineRefusal.TangentCurvatureInconsistent,
                segmentIndex: segmentIndex
            );
        } else {
            tangent1 = (chordLength * OneThird);
        }

        return AdmitOrRefuse(
            chordLengthSquared: chordLengthSquared,
            l0: tangent0,
            l1: tangent1,
            segmentIndex: segmentIndex
        );
    }
    private static Rational Square(Rational value) =>
        (value * value);
    // The exact range of x² over x ∈ [lo, hi]: monotonic on either side of zero, so the extrema sit at the
    // endpoints; when the interval straddles zero the minimum is the exact zero itself.
    // Whether a tangent points along the chord within CurvatureSpline.StraightHeadingToleranceRaw: forward (a positive
    // dot product) and sin²θ = cross² / (|T|²·|C|²) at most (tolerance · 2^-16)², compared exactly with no root taken.
    private static bool TangentAlongChord(Rational tangentX, Rational tangentZ, Rational cross, Rational chordX, Rational chordZ, Rational chordLengthSquared) {
        if (SignOf(value: ((tangentX * chordX) + (tangentZ * chordZ))) <= 0) { return false; }

        var tolerance = new Rational(
            ((BigInteger)CurvatureSpline.StraightHeadingToleranceRaw),
            (BigInteger.One << FixedQ4816.FractionBitCount)
        );

        return (SignOf(value: ((cross * cross) - (((tolerance * tolerance) * ((tangentX * tangentX) + (tangentZ * tangentZ))) * chordLengthSquared))) <= 0);
    }
    private static (Rational Lo, Rational Hi) SquareRange(Rational lo, Rational hi) {
        if (SignOf(value: lo) >= 0) { return ((lo * lo), (hi * hi)); }
        if (SignOf(value: hi) <= 0) { return ((hi * hi), (lo * lo)); }

        var loSquared = (lo * lo);
        var hiSquared = (hi * hi);

        return (RationalZero, ((SignOf(value: (loSquared - hiSquared)) > 0)
            ? loSquared
            : hiSquared));
    }

    private enum AdmissibilityVerdict { Admissible, Inadmissible, Uncertain }
}
