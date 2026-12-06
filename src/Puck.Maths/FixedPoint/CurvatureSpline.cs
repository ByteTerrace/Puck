using System.Numerics;

namespace Puck.Maths;

/// <summary>Names why a <see cref="CurvatureSpline.Compile"/> call refused a curve, in the order the compile checks
/// them.</summary>
public enum CurvatureSplineRefusal : byte {
    /// <summary>An open curve declared fewer than two knots, or a closed curve fewer than three.</summary>
    TooFewKnots,
    /// <summary>A knot's coordinate or elevation leaves <see cref="CurvatureSpline.MaxCoordinate"/>, or its
    /// curvature leaves <see cref="CurvatureSpline.MaxCurvature"/>.</summary>
    KnotOutOfRange,
    /// <summary>Two consecutive knots' planar chord is shorter than <see cref="CurvatureSpline.MinChordLength"/>.</summary>
    ZeroLengthChord,
    /// <summary>The tangent-length system's cross product <c>w = cross2(T0, T1)</c> is zero and the remaining
    /// linear equation on the affected side is inconsistent with the authored curvature.</summary>
    TangentCurvatureInconsistent,
    /// <summary>No tangent-length pair within the authoring bounds solves the curvature system.</summary>
    CurvatureUnreachable,
    /// <summary>The segment's speed <c>|B'(t)|</c> dips below <see cref="CurvatureSpline.MinSpeedFloor"/> somewhere
    /// on <c>[0, 1]</c>.</summary>
    InteriorCusp,
    /// <summary>The arc-length table's Richardson-estimated Simpson-quadrature or linear-interpolation error would
    /// not fall under its scaled bound (<see cref="CurvatureSpline.ArcLengthRelativeErrorShift"/>, floored at
    /// <see cref="CurvatureSpline.ArcLengthMinimumErrorBoundRaw"/>) within the panel-doubling budget.</summary>
    ArcLengthErrorUnbounded,
    /// <summary>A compiled raw's exact rational value does not fit the Q32 coefficient carrier.</summary>
    CarrierOverflow,
}
/// <summary>Reports a <see cref="CurvatureSpline.Compile"/>-time refusal.</summary>
public sealed class CurvatureSplineException : ArgumentException {
    internal CurvatureSplineException(CurvatureSplineRefusal refusal, int segmentIndex, string detail)
        : base(message: ((segmentIndex >= 0)
        ? $"Curvature spline refused {refusal} at segment {segmentIndex}: {detail}"
        : $"Curvature spline refused {refusal}: {detail}")) {
        Refusal = refusal;
        SegmentIndex = segmentIndex;
    }

    /// <summary>Gets the refusal category.</summary>
    public CurvatureSplineRefusal Refusal { get; }
    /// <summary>Gets the segment index the refusal names, or <c>-1</c> for a whole-curve refusal
    /// (<see cref="CurvatureSplineRefusal.TooFewKnots"/>).</summary>
    public int SegmentIndex { get; }
}
/// <summary>One authored knot of a curvature-first spline: a planar position and elevation, a tangent direction, and
/// the signed curvature the compiled segments on either side must reach there.</summary>
/// <param name="X">The planar X position.</param>
/// <param name="Z">The planar Z position.</param>
/// <param name="Elevation">The Y position — outside the planar curvature solve; the compiled curve carries it through
/// the knot at a grade continuous across the knot (see <see cref="CurvatureSpline.Compile"/>).</param>
/// <param name="TangentYaw">The tangent direction, in radians; the unit tangent is <c>(cos, sin)</c> in the XZ
/// plane, the same convention <see cref="FixedQ4816.SinCos"/> uses.</param>
/// <param name="Curvature">The signed planar curvature at this knot, under the <c>cross2(a, b) = a.X·b.Z − a.Z·b.X</c>
/// convention: positive curvature turns from the tangent toward +Z faster than toward −Z. The segment leaving the
/// knot always reaches it; the segment arriving reaches it too unless <paramref name="IncomingCurvature"/> says
/// otherwise.</param>
/// <param name="IncomingCurvature">The signed curvature the segment arriving at this knot reaches there, when it differs
/// from <paramref name="Curvature"/>: an arc ending into a straight declares the arc's curvature here and zero as
/// <paramref name="Curvature"/>, so the curve keeps its tangent across the knot while its curvature jumps.
/// <see langword="null"/> for a knot whose curvature is continuous.</param>
public readonly record struct CurvatureSplineKnot(
    FixedQ4816 X,
    FixedQ4816 Z,
    FixedQ4816 Elevation,
    FixedQ4816 TangentYaw,
    FixedQ4816 Curvature,
    FixedQ4816? IncomingCurvature = null
) {
    /// <summary>Gets the curvature the segment arriving at this knot reaches there: <see cref="IncomingCurvature"/>
    /// when declared, else <see cref="Curvature"/>.</summary>
    public FixedQ4816 ArrivingCurvature => (IncomingCurvature ?? Curvature);
}
/// <summary>One evaluated sample of a <see cref="CompiledCurvatureSpline"/>.</summary>
/// <param name="Position">The world position.</param>
/// <param name="Tangent">The unit tangent along the three-dimensional curve, in the direction of increasing arc
/// length.</param>
/// <param name="Curvature">The signed curvature of the curve's plan (its XZ projection) at the sampled arc length,
/// under <see cref="CurvatureSplineKnot.Curvature"/>'s convention; zero where the curve runs vertically.</param>
public readonly record struct CurvatureSplineSample(FixedVector3 Position, FixedVector3 Tangent, FixedQ4816 Curvature);
/// <summary>One compiled cubic-Bézier segment in three dimensions: every raw at
/// <see cref="CurvatureSpline.CoefficientFractionBitCount"/> (Q32), rounded once from the exact construction — the seam
/// a presentation float twin converts from, and the shape the law suite reads back to check continuity and the
/// deterministic branch pick.</summary>
public readonly record struct CurvatureSplineSegment {
    /// <summary>The cumulative Simpson arc-length table over this segment's parameter <c>t</c> (<c>ArcTable[0] ==
    /// 0</c>, <c>ArcTable[^1] == LengthRaw</c>), measured along the three-dimensional curve, each entry Q32 and
    /// strictly increasing. The panel count — always a power of two, starting at 64 — is derived per segment, doubled
    /// until the table's own estimated error falls under its scaled bound
    /// (<see cref="CurvatureSpline.ArcLengthRelativeErrorShift"/>).</summary>
    public required long[] ArcTable { get; init; }
    /// <summary>The quadratic derivative control point at <c>t = 0</c>, Q32.</summary>
    public required long D0X { get; init; }
    /// <inheritdoc cref="D0X"/>
    public required long D0Y { get; init; }
    /// <inheritdoc cref="D0X"/>
    public required long D0Z { get; init; }
    /// <summary>The quadratic derivative control point at the midpoint, Q32.</summary>
    public required long D1X { get; init; }
    /// <inheritdoc cref="D1X"/>
    public required long D1Y { get; init; }
    /// <inheritdoc cref="D1X"/>
    public required long D1Z { get; init; }
    /// <summary>The quadratic derivative control point at <c>t = 1</c>, Q32.</summary>
    public required long D2X { get; init; }
    /// <inheritdoc cref="D2X"/>
    public required long D2Y { get; init; }
    /// <inheritdoc cref="D2X"/>
    public required long D2Z { get; init; }
    /// <summary>The linear second-derivative control point at <c>t = 0</c>, Q32.</summary>
    public required long E0X { get; init; }
    /// <inheritdoc cref="E0X"/>
    public required long E0Y { get; init; }
    /// <inheritdoc cref="E0X"/>
    public required long E0Z { get; init; }
    /// <summary>The linear second-derivative control point at <c>t = 1</c>, Q32.</summary>
    public required long E1X { get; init; }
    /// <inheritdoc cref="E1X"/>
    public required long E1Y { get; init; }
    /// <inheritdoc cref="E1X"/>
    public required long E1Z { get; init; }
    /// <summary>This segment's own arc length — equal to the last <see cref="ArcTable"/> entry, Q32.</summary>
    public required long LengthRaw { get; init; }
    /// <summary>The shared start point's control point, Q32.</summary>
    public required long P0X { get; init; }
    /// <inheritdoc cref="P0X"/>
    public required long P0Y { get; init; }
    /// <inheritdoc cref="P0X"/>
    public required long P0Z { get; init; }
    /// <summary>The derived first interior control point, Q32.</summary>
    public required long P1X { get; init; }
    /// <inheritdoc cref="P1X"/>
    public required long P1Y { get; init; }
    /// <inheritdoc cref="P1X"/>
    public required long P1Z { get; init; }
    /// <summary>The derived second interior control point, Q32.</summary>
    public required long P2X { get; init; }
    /// <inheritdoc cref="P2X"/>
    public required long P2Y { get; init; }
    /// <inheritdoc cref="P2X"/>
    public required long P2Z { get; init; }
    /// <summary>The shared end point's control point, Q32.</summary>
    public required long P3X { get; init; }
    /// <inheritdoc cref="P3X"/>
    public required long P3Y { get; init; }
    /// <inheritdoc cref="P3X"/>
    public required long P3Z { get; init; }
    /// <summary>The global arc station this segment starts at, Q32.</summary>
    public required long StationRaw { get; init; }
    /// <summary>The start handle's length in plan, <c>|P1 − P0|</c> over X and Z, Q32: for the knots form, the tangent
    /// length <c>l0</c> the curvature solve derived.</summary>
    public required long Tangent0LengthRaw { get; init; }
    /// <summary>The end handle's length in plan, <c>|P3 − P2|</c> over X and Z, Q32: for the knots form, the tangent
    /// length <c>l1</c> the curvature solve derived.</summary>
    public required long Tangent1LengthRaw { get; init; }
}
/// <summary>
/// The engine's one curve construction: two authoring forms compiled to one form, a
/// <see cref="CompiledCurvatureSpline"/> of three-dimensional cubic-Bézier segments in Q32 with a Simpson arc-length
/// table along the three-dimensional curve. <see cref="Compile"/> takes the curvature-first form: knot positions,
/// tangent directions and signed endpoint curvatures, whose planar tangent lengths it derives exactly (Steven Wittens'
/// curvature-continuous construction, "Making Curvature Front and Center"); the plan's tangent is continuous at every
/// knot (to within <see cref="StraightHeadingToleranceRaw"/> where a straight meets its neighbour) and so is its
/// curvature, except where a knot declares a different <see cref="CurvatureSplineKnot.IncomingCurvature"/>, and the
/// elevation follows at a grade continuous through every knot. <see cref="CompileThroughPoints"/> takes plain points
/// and passes a centripetal Catmull-Rom spline through them, with no curvature solve.
/// <see cref="CompiledCurvatureSpline.EvaluateRaw"/> is the zero-allocation per-tick and per-frame form; both compiles
/// allocate and run exact <see cref="System.Numerics.BigInteger"/>/<see cref="Rational"/> arithmetic, never on a
/// per-tick path.
/// </summary>
public static class CurvatureSpline {
    /// <summary>The floor <see cref="ArcLengthRelativeErrorShift"/>'s own scaled bound never drops below, Q32 raw —
    /// one Q16 unit, the coarsest scale any <see cref="FixedQ4816"/>-typed consumer of a compiled raw (a position, a
    /// station) could ever observe, so a very short segment is never asked for an unreachable absolute precision.
    /// <see cref="CurvatureSplineRefusal.ArcLengthErrorUnbounded"/> refuses a segment whose table cannot reach
    /// either bound within 65,536 panels.</summary>
    public const long ArcLengthMinimumErrorBoundRaw = (1L << 16);
    /// <summary>The relative error a segment's <see cref="CurvatureSplineSegment.ArcTable"/>'s Richardson-estimated
    /// Simpson-quadrature or linear-interpolation error must fall under before <see cref="Compile"/> accepts its
    /// panel count, expressed as a right shift applied to the segment's own (estimated) arc length — scale-aware,
    /// since a segment's length ranges from a few units up to <see cref="MaxCoordinate"/>'s own reach, and a fixed
    /// absolute bound tight enough to matter at the small end is unreachable within any sane panel budget at the
    /// large end (Simpson's own error term scales with the integrand's magnitude, not just the panel width).</summary>
    public const int ArcLengthRelativeErrorShift = 20;
    /// <summary>The fraction bit count every compiled raw is carried at (<c>32</c>) — the
    /// <see cref="SecondOrderDynamics.CoefficientFractionBitCount"/> precedent.</summary>
    public const int CoefficientFractionBitCount = 32;
    /// <summary>The largest ratio a derived tangent length may take over the segment's planar chord length.</summary>
    public const long MaxTangentChordRatio = 4L;
    /// <summary>The largest angle, as a <see cref="FixedQ4816"/> raw count of radians, by which a knot's authored
    /// tangent may miss its segment's chord while the segment still compiles as a straight line: one raw, the
    /// resolution of <see cref="CurvatureSplineKnot.TangentYaw"/> itself. A segment whose two end curvatures are zero
    /// and whose two tangents each point along the chord within this bound (sine of the angle at most
    /// <c>2^-16</c>, and pointing forward) compiles to the exact line between its knots, its tangent the chord's
    /// direction at both ends. A heading of π or ±π/2, which no Q16 yaw holds exactly, therefore compiles straight, as
    /// does a diagonal whose yaw is the knots' own bearing rounded to the nearest raw; the tangent then turns by at
    /// most this angle across the knot it shares with its neighbour.</summary>
    public const long StraightHeadingToleranceRaw = 1L;

    /// <summary>The largest magnitude a knot's X, Z, or elevation coordinate may take. Chosen so a Q32 raw
    /// (<c>2^20 · 2^32 = 2^52</c>) stays well inside the signed 64-bit carrier under de Casteljau's convex-hull
    /// boundedness, including the derivative control points' <c>3×</c> scaling.</summary>
    public static readonly FixedQ4816 MaxCoordinate = FixedQ4816.FromInteger(value: (1 << 20));
    /// <summary>The shortest planar chord a segment may declare between consecutive knots — keeps arc-table
    /// increments far above one Q32 raw unit and bounds the curvature solve's sensitivity to the authored
    /// positions.</summary>
    public static readonly FixedQ4816 MinChordLength = FixedQ4816.FromRawBits(value: 4096L); // 1/16
    /// <summary>The shortest tangent length <see cref="Compile"/> admits. Below it, a Q32 rounding of the derived
    /// control points perturbs the reconstructed endpoint curvature by more than half a Q16 unit, which would make
    /// the compiled joint curvature law's "exact at the compiled scale" claim false.</summary>
    public static readonly FixedQ4816 MinTangentLength = FixedQ4816.FromRawBits(value: 1024L); // 1/64
    /// <summary>The largest signed curvature magnitude a knot may declare — a minimum authored turn radius of
    /// <c>1/8</c> unit, and the bound that keeps the tangent-length solve's sensitivity to curvature comfortable
    /// alongside <see cref="MinTangentLength"/>.</summary>
    public static readonly FixedQ4816 MaxCurvature = FixedQ4816.FromRawBits(value: 524288L); // 8
    /// <summary>The smallest speed <c>|B'(t)|</c> a compiled segment may reach anywhere on <c>[0, 1]</c> — conditions
    /// the arc-length integrand and the runtime tangent normalization away from the origin.</summary>
    public static readonly FixedQ4816 MinSpeedFloor = FixedQ4816.FromRawBits(value: 1024L); // 1/64

    private static void ValidateKnotRange(CurvatureSplineKnot knot, int knotIndex) {
        if (
            (knot.X.Value > MaxCoordinate.Value) ||
            (knot.X.Value < -MaxCoordinate.Value) ||
            (knot.Z.Value > MaxCoordinate.Value) ||
            (knot.Z.Value < -MaxCoordinate.Value) ||
            (knot.Elevation.Value > MaxCoordinate.Value) ||
            (knot.Elevation.Value < -MaxCoordinate.Value)
        ) {
            throw new CurvatureSplineException(
                detail: $"a coordinate leaves ±{MaxCoordinate}.",
                refusal: CurvatureSplineRefusal.KnotOutOfRange,
                segmentIndex: knotIndex
            );
        }
        if (
            (knot.Curvature.Value > MaxCurvature.Value) ||
            (knot.Curvature.Value < -MaxCurvature.Value) ||
            (knot.ArrivingCurvature.Value > MaxCurvature.Value) ||
            (knot.ArrivingCurvature.Value < -MaxCurvature.Value)
        ) {
            throw new CurvatureSplineException(
                detail: $"the curvature leaves ±{MaxCurvature}.",
                refusal: CurvatureSplineRefusal.KnotOutOfRange,
                segmentIndex: knotIndex
            );
        }
    }

    /// <summary>Compiles authored knots into a spline: each segment's plan leaves its start knot at that knot's
    /// <see cref="CurvatureSplineKnot.Curvature"/> and arrives at its end knot at that knot's
    /// <see cref="CurvatureSplineKnot.ArrivingCurvature"/>. The elevation passes through each knot at one grade
    /// (rise per unit of planar distance) on both sides, so the three-dimensional tangent is continuous: an interior
    /// knot's grade is the Catmull-Rom grade over its two planar chords, zero where those chords rise and fall or one
    /// is level, and at most three times the shallower chord's grade (Fritsch and Carlson's monotone limit); an open
    /// curve's end knots take their one chord's grade.</summary>
    /// <param name="knots">The authored knots, in curve order.</param>
    /// <param name="closed">Whether the last knot connects back to the first.</param>
    /// <returns>The compiled spline.</returns>
    /// <exception cref="CurvatureSplineException">The knots do not compile — see <see cref="CurvatureSplineRefusal"/>.</exception>
    public static CompiledCurvatureSpline Compile(ReadOnlySpan<CurvatureSplineKnot> knots, bool closed) {
        var knotCount = knots.Length;

        if (
            (closed && (knotCount < 3)) ||
            (!closed && (knotCount < 2))
        ) {
            throw new CurvatureSplineException(
                detail: $"a {(closed
                ? "closed"
                : "open")} curve needs at least {(closed
                ? 3
                : 2)} knots; {knotCount} were declared.",
                refusal: CurvatureSplineRefusal.TooFewKnots,
                segmentIndex: -1
            );
        }

        for (var i = 0; (i < knotCount); ++i) {
            ValidateKnotRange(
                knot: knots[i],
                knotIndex: i
            );
        }

        var segments = new CurvatureSplineSegment[(closed ? knotCount : (knotCount - 1))];
        var grades = CurvatureSplineExactMath.KnotGrades(
            closed: closed,
            knots: knots
        );

        for (var segment = 0; (segment < segments.Length); ++segment) {
            var next = ((segment + 1) % knotCount);

            segments[segment] = CurvatureSplineExactMath.CompileSegment(
                end: knots[next],
                endGrade: grades[next],
                segmentIndex: segment,
                start: knots[segment],
                startGrade: grades[segment]
            );
        }

        return Assemble(
            closed: closed,
            segments: segments
        );
    }
    /// <summary>Compiles plain points into a spline that passes through every one: the centripetal Catmull-Rom
    /// construction of Yuksel, Schaefer and Keyser ("Parameterization and applications of Catmull-Rom curves",
    /// Computer-Aided Design 43(7), 2011), each segment between consecutive points the cubic whose knot gaps are
    /// <c>|p[j] − p[i]|^α</c>. An open curve's first and last segments read a phantom point reflected through its end
    /// point, so each end leaves along its chord. There is no curvature solve, so this compile is cheap beside
    /// <see cref="Compile"/>. The knot gaps are formed by <see cref="FixedQ4816.Pow"/> and every later step is exact,
    /// so the result is the same on every machine.</summary>
    /// <param name="points">The points, in curve order; each coordinate within ±<see cref="MaxCoordinate"/>.</param>
    /// <param name="alpha">The parameterization exponent in <c>[0, 1]</c>: <c>0</c> uniform, <c>0.5</c> centripetal
    /// (no cusps or self-intersections within a segment), <c>1</c> chordal.</param>
    /// <param name="closed">Whether the last point connects back to the first.</param>
    /// <returns>The compiled spline, one segment per consecutive pair of points.</returns>
    /// <exception cref="CurvatureSplineException">The points do not compile: too few
    /// (<see cref="CurvatureSplineRefusal.TooFewKnots"/>), a coordinate or <paramref name="alpha"/> out of range
    /// (<see cref="CurvatureSplineRefusal.KnotOutOfRange"/>), two consecutive points nearer than
    /// <see cref="MinChordLength"/> (<see cref="CurvatureSplineRefusal.ZeroLengthChord"/>), or a segment refused by
    /// the speed floor, the arc table or the carrier.</exception>
    public static CompiledCurvatureSpline CompileThroughPoints(ReadOnlySpan<FixedVector3> points, FixedQ4816 alpha, bool closed) {
        var count = points.Length;

        if ((closed && (count < 3)) || (!closed && (count < 2))) {
            throw new CurvatureSplineException(
                detail: $"a {(closed ? "closed" : "open")} curve needs at least {(closed ? 3 : 2)} points; {count} were declared.",
                refusal: CurvatureSplineRefusal.TooFewKnots,
                segmentIndex: -1
            );
        }
        if ((alpha.Value < 0L) || (alpha.Value > FixedQ4816.One.Value)) {
            throw new CurvatureSplineException(
                detail: $"alpha {alpha} leaves [0, 1].",
                refusal: CurvatureSplineRefusal.KnotOutOfRange,
                segmentIndex: -1
            );
        }

        var chordCount = (closed ? count : (count - 1));
        var gaps = new FixedQ4816[chordCount];

        for (var index = 0; (index < count); ++index) {
            var point = points[index];

            if (!WithinCoordinate(value: point.X) || !WithinCoordinate(value: point.Y) || !WithinCoordinate(value: point.Z)) {
                throw new CurvatureSplineException(
                    detail: $"a coordinate leaves ±{MaxCoordinate}.",
                    refusal: CurvatureSplineRefusal.KnotOutOfRange,
                    segmentIndex: index
                );
            }
        }
        for (var index = 0; (index < chordCount); ++index) {
            var chord = (points[((index + 1) % count)] - points[index]);

            if (
                !FixedVectorMath.TryMagnitude(x: chord.X.Value, y: chord.Y.Value, z: chord.Z.Value, result: out var length) ||
                (length.Value < MinChordLength.Value)
            ) {
                throw new CurvatureSplineException(
                    detail: $"the chord is shorter than {MinChordLength}.",
                    refusal: CurvatureSplineRefusal.ZeroLengthChord,
                    segmentIndex: index
                );
            }

            // A chord of at least MinChordLength raised to α in [0, 1] is at least MinChordLength, so the floor of one
            // raw only guards the division the construction makes by every gap.
            gaps[index] = FixedQ4816.FromRawBits(value: Math.Max(val1: 1L, val2: FixedQ4816.Pow(x: length, y: alpha).Value));
        }

        var segments = new CurvatureSplineSegment[chordCount];

        for (var segment = 0; (segment < chordCount); ++segment) {
            var p1 = points[segment];
            var p2 = points[((segment + 1) % count)];
            var hasBefore = (closed || (segment > 0));
            var hasAfter = (closed || (segment < (chordCount - 1)));
            // A phantom reflected through an end point lies one chord beyond it, so its gap is that chord's own.
            var (p0, t01) = (hasBefore
                ? (points[(((segment - 1) + count) % count)], gaps[(((segment - 1) + chordCount) % chordCount)])
                : ((p1 + p1) - p2, gaps[segment]));
            var (p3, t23) = (hasAfter
                ? (points[((segment + 2) % count)], gaps[((segment + 1) % chordCount)])
                : ((p2 + p2) - p1, gaps[segment]));

            segments[segment] = CurvatureSplineExactMath.CompileCatmullRomSegment(
                p0: p0,
                p1: p1,
                p2: p2,
                p3: p3,
                segmentIndex: segment,
                t01: t01,
                t12: gaps[segment],
                t23: t23
            );
        }

        return Assemble(
            closed: closed,
            segments: segments
        );
    }

    private static bool WithinCoordinate(FixedQ4816 value) => ((value.Value <= MaxCoordinate.Value) && (value.Value >= -MaxCoordinate.Value));
    // Stamps each segment's station, refusing a cumulative length past the Q32 carrier.
    private static CompiledCurvatureSpline Assemble(CurvatureSplineSegment[] segments, bool closed) {
        var station = 0L;

        for (var segment = 0; (segment < segments.Length); ++segment) {
            var nextStation = unchecked((station + segments[segment].LengthRaw));

            if (nextStation < station) {
                throw new CurvatureSplineException(
                    detail: "the cumulative arc-length station overflowed the Q32 raw carrier.",
                    refusal: CurvatureSplineRefusal.CarrierOverflow,
                    segmentIndex: segment
                );
            }

            segments[segment] = (segments[segment] with { StationRaw = station });
            station = nextStation;
        }

        return new CompiledCurvatureSpline(
            closed: closed,
            segments: segments,
            totalLengthRaw: station
        );
    }
}
/// <summary>The compiled form of an authored curve — zero-allocation, exception-free evaluation
/// over its whole arc-length domain.</summary>
public sealed partial class CompiledCurvatureSpline {
    private const int NarrowingShift = (CurvatureSpline.CoefficientFractionBitCount - FixedQ4816.FractionBitCount); // Q32 -> Q16

    private readonly CurvatureSplineSegment[] m_segments;

    internal CompiledCurvatureSpline(CurvatureSplineSegment[] segments, bool closed, long totalLengthRaw) {
        m_segments = segments;
        Closed = closed;
        TotalLengthRaw = totalLengthRaw;
        TotalLength = NarrowToQ16(raw: totalLengthRaw);
    }

    /// <summary>Gets a value indicating whether the last knot connects back to the first.</summary>
    public bool Closed { get; }
    /// <summary>Gets the number of compiled segments (knot count for a closed curve; knot count minus one for an
    /// open one).</summary>
    public int SegmentCount => m_segments.Length;
    /// <summary>Gets the total arc length of the curve.</summary>
    public FixedQ4816 TotalLength { get; }
    /// <summary>Gets the total arc length, Q32 raw — the twin-sync and law seam.</summary>
    public long TotalLengthRaw { get; }

    // Cubic de Casteljau at a Q32 fraction `tRaw` (0 = t0, 2^32 = t1) — one rounding per lerp, through the shared
    // FixedQ4816.RoundProduct kernel, so every narrowing in the evaluate path rounds the same way.
    private static long DeCasteljau(long p0, long p1, long p2, long p3, long tRaw) {
        var q0 = Lerp(
            a: p0,
            b: p1,
            tRaw: tRaw
        );
        var q1 = Lerp(
            a: p1,
            b: p2,
            tRaw: tRaw
        );
        var q2 = Lerp(
            a: p2,
            b: p3,
            tRaw: tRaw
        );
        var r0 = Lerp(
            a: q0,
            b: q1,
            tRaw: tRaw
        );
        var r1 = Lerp(
            a: q1,
            b: q2,
            tRaw: tRaw
        );

        return Lerp(
            a: r0,
            b: r1,
            tRaw: tRaw
        );
    }
    private static long InvertArcTable(long[] table, long withinSegment) {
        var lo = Math.Max(
            val1: 0,
            val2: (PartitionPoint.Of(span: table, state: withinSegment, isBefore: static (within, entry) => (entry <= within)) - 1)
        );

        if (lo >= (table.Length - 1)) { return (1L << 32); }

        var bracketLo = table[lo];
        var bracketHi = table[(lo + 1)];
        var span = (bracketHi - bracketLo);

        if (
            !FusedArithmetic.TryDivideMagnitudeRounded(
            denominatorMagnitude: ((UInt128)span),
            fractionBitCount: 32,
            numeratorMagnitude: ((UInt128)(withinSegment - bracketLo)),
            quotient: out var fraction
        ) ||
            (fraction > (1UL << 32))
        ) {
            fraction = 0UL; // unreachable given the compile-time monotonicity guarantee; a total, finite fallback.
        }

        // The table's panel count (table.Length - 1) is always a power of two — Compile only ever doubles it while
        // refining to its scaled error bound — so dividing the panel-local fraction by it is a shift, never a
        // general division, whatever panel count a given segment settled on.
        var panelShift = BitOperations.Log2(value: ((uint)(table.Length - 1)));
        var numerator = ((((long)lo) << 32) + ((long)fraction));
        var quotientPart = (numerator >> panelShift);
        var mask = ((1L << panelShift) - 1L);
        var remainder = numerator & mask;
        var half = (1L << (panelShift - 1));

        if (
            (remainder > half) ||
            ((remainder == half) && ((quotientPart & 1L) != 0L))
        ) { ++quotientPart; }

        return quotientPart;
    }
    private static long Lerp(long a, long b, long tRaw) =>
        (a + FixedQ4816.RoundProduct(
            fractionBitCount: 32,
            product: (((Int128)(b - a)) * tRaw)
        ));
    private static long LinearAt(long a0, long a1, long tRaw) =>
        Lerp(
            a: a0,
            b: a1,
            tRaw: tRaw
        );
    private CurvatureSplineSample LookupAndSample(long local) {
        // Stations ascend strictly, so the last segment whose station is at or below the local arc length is found by
        // bisection over the same ascending table Compile wrote.
        var lo = Math.Max(
            val1: 0,
            val2: (PartitionPoint.Of(span: m_segments, state: local, isBefore: static (at, entry) => (entry.StationRaw <= at)) - 1)
        );
        var segment = m_segments[lo];
        var t = InvertArcTable(
            table: segment.ArcTable,
            withinSegment: (local - segment.StationRaw)
        );

        return SampleAt(
            segment: segment,
            tRaw: t
        );
    }
    private static FixedQ4816 NarrowToQ16(long raw) =>
        FixedQ4816.FromRawBits(value: FixedQ4816.RoundProduct(
            fractionBitCount: NarrowingShift,
            product: ((Int128)raw)
        ));
    private static long QuadraticAt(long a0, long a1, long a2, long tRaw) {
        var q0 = Lerp(
            a: a0,
            b: a1,
            tRaw: tRaw
        );
        var q1 = Lerp(
            a: a1,
            b: a2,
            tRaw: tRaw
        );

        return Lerp(
            a: q0,
            b: q1,
            tRaw: tRaw
        );
    }
    private static CurvatureSplineSample SampleAt(CurvatureSplineSegment segment, long tRaw) {
        var velocityX = QuadraticAt(a0: segment.D0X, a1: segment.D1X, a2: segment.D2X, tRaw: tRaw);
        var velocityY = QuadraticAt(a0: segment.D0Y, a1: segment.D1Y, a2: segment.D2Y, tRaw: tRaw);
        var velocityZ = QuadraticAt(a0: segment.D0Z, a1: segment.D1Z, a2: segment.D2Z, tRaw: tRaw);
        // The unit tangent is the shared scale-free normalizer on the Q32 velocity raws.
        var (tangentX, tangentY, tangentZ) = FixedVectorMath.Normalize(
            x: velocityX,
            y: velocityY,
            z: velocityZ
        );

        return new(
            Curvature: PlanCurvature(
                accelerationX: LinearAt(a0: segment.E0X, a1: segment.E1X, tRaw: tRaw),
                accelerationZ: LinearAt(a0: segment.E0Z, a1: segment.E1Z, tRaw: tRaw),
                velocityX: velocityX,
                velocityZ: velocityZ
            ),
            Position: PointAt(segment: segment, tRaw: tRaw),
            Tangent: new(
                X: FixedQ4816.FromRawBits(value: tangentX),
                Y: FixedQ4816.FromRawBits(value: tangentY),
                Z: FixedQ4816.FromRawBits(value: tangentZ)
            )
        );
    }
    // The position at a Q32 fraction of one segment, each axis by de Casteljau and narrowed once to Q16.
    private static FixedVector3 PointAt(CurvatureSplineSegment segment, long tRaw) => new(
        X: NarrowToQ16(raw: DeCasteljau(p0: segment.P0X, p1: segment.P1X, p2: segment.P2X, p3: segment.P3X, tRaw: tRaw)),
        Y: NarrowToQ16(raw: DeCasteljau(p0: segment.P0Y, p1: segment.P1Y, p2: segment.P2Y, p3: segment.P3Y, tRaw: tRaw)),
        Z: NarrowToQ16(raw: DeCasteljau(p0: segment.P0Z, p1: segment.P1Z, p2: segment.P2Z, p3: segment.P3Z, tRaw: tRaw))
    );
    // The plan's signed curvature κ = (v × a) / |v|³ from the Q32 plan velocity and acceleration, rounded once. It is
    // formed as (û × a) / |v|² with û carried at Q30 — the velocity landed in [2^45, 2^46) and divided by its own norm
    // — so the numerator is exact in Int128 and the single rounding is the closing division, which keeps a curvature
    // at the speed floor (1/64) instead of rounding |v|³ to zero.
    private static FixedQ4816 PlanCurvature(long velocityX, long velocityZ, long accelerationX, long accelerationZ) {
        if ((velocityX | velocityZ) == 0L) {
            return FixedQ4816.Zero;
        }

        var maximum = Math.Max(
            val1: FusedArithmetic.RawMagnitude(value: velocityX),
            val2: FusedArithmetic.RawMagnitude(value: velocityZ)
        );
        var shift = FixedVectorMath.DirectionShift(rawMagnitude: maximum);
        var landedX = FixedVectorMath.ScaleRaw(
            shift: shift,
            value: velocityX
        );
        var landedZ = FixedVectorMath.ScaleRaw(
            shift: shift,
            value: velocityZ
        );
        var landedNorm = (FusedArithmetic.SquareMagnitude(value: landedX) + FusedArithmetic.SquareMagnitude(value: landedZ)).SquareRoot();
        // û at Q30: each component's raw times 2^30 over the landed norm, rounded once; below 2^31 in magnitude.
        var unitX30 = FixedVectorMath.DivideRounded(
            denominator: ((UInt128)landedNorm),
            shift: 30,
            value: landedX
        );
        var unitZ30 = FixedVectorMath.DivideRounded(
            denominator: ((UInt128)landedNorm),
            shift: 30,
            value: landedZ
        );
        // (û × a) at Q62 — Q30 times Q32 — exact; |v|² at Q64 exact; κ at Q16 is their ratio times 2^18.
        var cross = ((((Int128)unitX30) * accelerationZ) - (((Int128)unitZ30) * accelerationX));
        var speedSquared = (FusedArithmetic.SquareMagnitude(value: velocityX) + FusedArithmetic.SquareMagnitude(value: velocityZ));
        var negative = (cross < Int128.Zero);

        if (
            !FusedArithmetic.TryDivideMagnitudeRounded(
            denominatorMagnitude: speedSquared,
            fractionBitCount: 18,
            numeratorMagnitude: ((UInt128)(negative
            ? -cross
            : cross)),
            quotient: out var curvatureMagnitude
        ) ||
            (curvatureMagnitude > ((UInt128)long.MaxValue))
        ) {
            // A plan curvature past the carrier: the curve runs all but vertically here, and the plan reads straight.
            curvatureMagnitude = UInt128.Zero;
        }

        var curvatureRaw = ((long)curvatureMagnitude);

        return FixedQ4816.FromRawBits(value: (negative
            ? -curvatureRaw
            : curvatureRaw));
    }
    // The one wrap ((closed)) / clamp ((open)) implementation both Evaluate and EvaluateRaw stand on, worked in
    // Int128 so a Q16 argument's exact promotion (up to 2^16 wider than a Q32 raw already close to the long carrier's
    // own extremes) cannot silently truncate before it is reduced inside [0, TotalLengthRaw]. The post-reduction
    // value is always safe to narrow: TotalLengthRaw itself is bounded far below long's range by CurvatureSpline's
    // own authoring caps (MaxCoordinate/MaxTangentChordRatio; see their remarks).
    private long WrapOrClamp(Int128 argument) {
        if (Closed) {
            var modulus = ((Int128)TotalLengthRaw);

            if (modulus <= Int128.Zero) { return 0L; }

            var wrapped = (argument % modulus);

            if (wrapped < Int128.Zero) { wrapped += modulus; }

            return ((long)wrapped);
        }

        return ((long)((argument < Int128.Zero)
            ? Int128.Zero
            : ((argument > TotalLengthRaw)
                ? ((Int128)TotalLengthRaw)
                : argument)));
    }

    /// <summary>Evaluates the curve at an arc length. Promotes <paramref name="arcLength"/> to the compiled solve's
    /// own Q32 station scale EXACTLY (a left shift; no rounding) and delegates to <see cref="EvaluateRaw"/>, which
    /// owns wrap/clamp/lookup. A caller already holding a Q32 raw — a curve-follow producer's per-tick accumulator —
    /// must call <see cref="EvaluateRaw"/> directly rather than narrow to <see cref="FixedQ4816"/> first; see
    /// <see cref="EvaluateRaw"/>'s own remarks for why that narrowing is lossy at the wrap/clamp boundary.</summary>
    /// <param name="arcLength">The arc length to sample. A closed curve wraps modulo <see cref="TotalLength"/> (the
    /// canonical non-negative residue); an open curve clamps to <c>[0, TotalLength]</c>. Total over every input —
    /// never throws, never returns a non-finite component.</param>
    /// <returns>The sampled position, unit tangent and plan curvature.</returns>
    public CurvatureSplineSample Evaluate(FixedQ4816 arcLength) {
        var argument = (((Int128)arcLength.Value) << NarrowingShift); // exact Q16 -> Q32 promotion, no rounding.
        var bounded = WrapOrClamp(argument: argument); // pre-bounded in Int128 so the narrow to `long` below is safe.

        return EvaluateRaw(arcRaw: bounded);
    }
    /// <summary>Evaluates the curve at an arc length expressed at the compiled solve's own Q32 station scale — the
    /// station <see cref="CurvatureSplineSegment.StationRaw"/>/<see cref="TotalLengthRaw"/> and every
    /// <see cref="CurvatureSplineSegment.ArcTable"/> entry already carry. This is the seam a per-tick raw accumulator
    /// (a curve-follow producer's own travelled arc, held at Q32 precisely so a sub-Q16 authored rate still
    /// accumulates instead of rounding to a standstill) must call directly: narrowing such an accumulator to
    /// <see cref="FixedQ4816"/> (Q16) BEFORE evaluating loses up to 65,535 Q32 raws of precision on every call, which
    /// silently shifts where an open curve's endpoint clamp engages and where a closed curve's modulus wrap lands
    /// whenever <see cref="TotalLengthRaw"/> is not itself a multiple of <c>2^16</c> — true of almost every compiled
    /// curve, since the Simpson arc-length integral has no reason to land on a Q16 boundary. <see cref="Evaluate"/>
    /// is the Q16-typed convenience overload for authored/UI-scale callers; it promotes exactly (no rounding) and
    /// delegates here, which owns the one wrap/clamp/lookup implementation both overloads share.</summary>
    /// <param name="arcRaw">The Q32 arc-length raw to sample. A closed curve wraps modulo <see cref="TotalLengthRaw"/>
    /// (the canonical non-negative residue); an open curve clamps to <c>[0, TotalLengthRaw]</c>. Total over every
    /// input — never throws, never returns a non-finite component.</param>
    /// <returns>The sampled position, unit tangent and plan curvature.</returns>
    public CurvatureSplineSample EvaluateRaw(long arcRaw) {
        var local = WrapOrClamp(argument: ((Int128)arcRaw));

        return LookupAndSample(local: local);
    }
    /// <summary>Gets one compiled segment's raw data — the twin-sync and law seam.</summary>
    /// <param name="index">The segment index, from zero to <see cref="SegmentCount"/> minus one.</param>
    public CurvatureSplineSegment GetSegment(int index) => m_segments[index];
    /// <summary>Gets the arc station of a knot.</summary>
    /// <param name="index">The knot index. Ranges to <see cref="SegmentCount"/> inclusive: for an open curve that is
    /// the last authored knot; for a closed curve it is the wraparound back to knot zero, at
    /// <see cref="TotalLength"/>.</param>
    public FixedQ4816 KnotStation(int index) {
        ArgumentRange.ThrowIfNotThrough(
            maximum: SegmentCount,
            value: index
        );

        return NarrowToQ16(raw: ((index == SegmentCount)
            ? TotalLengthRaw
            : m_segments[index].StationRaw));
    }
    /// <summary>Returns the arc station, a Q32 raw, of the point on the curve nearest a position in three dimensions:
    /// the nearest of the curve's arc-table samples, refined by projecting the position onto the chord from that
    /// sample to each neighbouring sample, the same linear-in-arc reading <see cref="EvaluateRaw"/> makes within a
    /// panel. Total and allocation-free; a tie keeps the earliest station.</summary>
    /// <param name="position">The position to join the curve from.</param>
    /// <returns>The station, in <c>[0, TotalLengthRaw]</c>.</returns>
    public long NearestStationRaw(FixedVector3 position) {
        var point = position;
        var bestSegment = 0;
        var bestSample = 0;
        var bestDistance = UInt128.MaxValue;

        for (var segmentIndex = 0; (segmentIndex < m_segments.Length); ++segmentIndex) {
            var segment = m_segments[segmentIndex];

            for (var sample = 0; (sample < segment.ArcTable.Length); ++sample) {
                var distance = DistanceSquared(
                    from: point,
                    to: SamplePoint(sample: sample, segment: segment)
                );

                if (distance < bestDistance) {
                    bestDistance = distance;
                    bestSegment = segmentIndex;
                    bestSample = sample;
                }
            }
        }

        var best = m_segments[bestSegment];
        var anchor = SamplePoint(sample: bestSample, segment: best);
        var anchorStation = (best.StationRaw + best.ArcTable[bestSample]);
        var station = anchorStation;

        foreach (var neighbour in (ReadOnlySpan<int>)[(bestSample - 1), (bestSample + 1)]) {
            if (((uint)neighbour) >= ((uint)best.ArcTable.Length)) { continue; }

            var chord = (SamplePoint(sample: neighbour, segment: best) - anchor);
            var along = FixedVector3.SegmentParameter(
                point: (point - anchor),
                segment: chord
            );
            var distance = DistanceSquared(
                from: point,
                to: (anchor + (chord * along))
            );

            if (distance < bestDistance) {
                bestDistance = distance;
                station = (anchorStation + FixedQ4816.RoundProduct(
                    fractionBitCount: FixedQ4816.FractionBitCount,
                    product: (((Int128)(best.ArcTable[neighbour] - best.ArcTable[bestSample])) * along.Value)
                ));
            }
        }

        return WrapOrClamp(argument: station);
    }
    private static UInt128 DistanceSquared(FixedVector3 from, FixedVector3 to) =>
        ((FusedArithmetic.SquareMagnitude(value: (to.X.Value - from.X.Value)) + FusedArithmetic.SquareMagnitude(value: (to.Y.Value - from.Y.Value))) + FusedArithmetic.SquareMagnitude(value: (to.Z.Value - from.Z.Value)));
    // The position at one arc-table sample: the table's panels split t evenly, a power of two of them.
    private static FixedVector3 SamplePoint(CurvatureSplineSegment segment, int sample) => PointAt(
        segment: segment,
        tRaw: ((((long)sample) << CurvatureSpline.CoefficientFractionBitCount) >> BitOperations.Log2(value: ((uint)(segment.ArcTable.Length - 1))))
    );
}
