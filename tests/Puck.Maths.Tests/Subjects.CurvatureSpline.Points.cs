namespace Puck.Maths.Tests;

internal static partial class Subjects {
    private const long CurvatureSplineQ32One = (1L << 32);

    /// <summary>The points form and the three-dimensional sampler, pinned on cases whose exact results follow by hand:
    /// a straight run of points compiles to handles a third of each chord and arc lengths of exactly one; three points
    /// spaced alike in three dimensions place the middle point's handles along half the outer chord whatever the knot
    /// gaps; the sampler halfway along reads the midpoint and the axis exactly; every authored point is reached exactly
    /// at its station; the closed and open forms keep the unit tangent continuous through every point; the knots form
    /// keeps a level stretch level and lifts the next onto its end grade; and the form's refusals are named.</summary>
    public static string? CurvatureSplineThroughPoints() {
        var half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value / 2));
        var alpha = half;
        FixedVector3 At(double x, double y, double z) => new(X: CurvatureSplineD(value: x), Y: CurvatureSplineD(value: y), Z: CurvatureSplineD(value: z));

        var line = CurvatureSpline.CompileThroughPoints(alpha: alpha, closed: false, points: [At(0, 0, 0), At(1, 0, 0), At(2, 0, 0)]);
        const long Third = 1431655765L; // 2^32 / 3 = 1431655765.33…, rounded to nearest.

        for (var index = 0; (index < line.SegmentCount); ++index) {
            var segment = line.GetSegment(index: index);

            if ((segment.P1X != ((index * CurvatureSplineQ32One) + Third)) || (segment.P2X != (((index + 1) * CurvatureSplineQ32One) - Third)) || (segment.LengthRaw != CurvatureSplineQ32One)) {
                return $"straight points segment {index}: P1.x {segment.P1X}, P2.x {segment.P2X}, length {segment.LengthRaw}";
            }
        }

        var middle = line.EvaluateRaw(arcRaw: (CurvatureSplineQ32One / 2));

        if ((middle.Position != new FixedVector3(X: half, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero)) || (middle.Tangent != new FixedVector3(X: FixedQ4816.One, Y: FixedQ4816.Zero, Z: FixedQ4816.Zero))) {
            return $"straight points halfway: position {middle.Position}, tangent {middle.Tangent}";
        }

        var bend = CurvatureSpline.CompileThroughPoints(alpha: alpha, closed: false, points: [At(0, 0, 0), At(1, 1, 1), At(2, 0, 2)]);
        var first = bend.GetSegment(index: 0);
        var twoThirds = (CurvatureSplineQ32One - Third);

        if ((first.P1X, first.P1Y, first.P1Z, first.P2X, first.P2Y, first.P2Z) != (Third, Third, Third, twoThirds, CurvatureSplineQ32One, twoThirds)) {
            return $"bent points segment 0: P1 ({first.P1X}, {first.P1Y}, {first.P1Z}), P2 ({first.P2X}, {first.P2Y}, {first.P2Z})";
        }

        FixedVector3[] ramp = [At(0, 0, 0), At(4, 1, 1), At(6, 3, 5), At(3, 6, 8), At(-1, 7, 6), At(-2, 4, 2)];

        foreach (var closed in (ReadOnlySpan<bool>)[false, true]) {
            var curve = CurvatureSpline.CompileThroughPoints(alpha: alpha, closed: closed, points: ramp);
            var label = (closed ? "closed ramp" : "open ramp");

            for (var index = 0; (index <= curve.SegmentCount); ++index) {
                var station = ((index == curve.SegmentCount) ? curve.TotalLengthRaw : curve.GetSegment(index: index).StationRaw);
                var expected = ramp[(index % ramp.Length)];

                if ((index == curve.SegmentCount) && closed) {
                    continue; // the closed curve's total length wraps back to its start, checked at index zero.
                }
                if (curve.EvaluateRaw(arcRaw: station).Position != expected) {
                    return $"{label}: point {index} at station {station} reads {curve.EvaluateRaw(arcRaw: station).Position}, not {expected}";
                }
                if ((index == 0) || (index == curve.SegmentCount)) {
                    continue;
                }

                var before = curve.EvaluateRaw(arcRaw: (station - 1L)).Tangent;
                var after = curve.EvaluateRaw(arcRaw: station).Tangent;
                var jump = Math.Max(val1: Math.Abs(value: (before.X.Value - after.X.Value)), val2: Math.Max(val1: Math.Abs(value: (before.Y.Value - after.Y.Value)), val2: Math.Abs(value: (before.Z.Value - after.Z.Value))));

                if (jump > 64L) {
                    return $"{label}: the tangent turns by {jump} raws across point {index}";
                }
            }

            using var left = new MemoryStream();
            using var right = new MemoryStream();
            using var leftWriter = new BinaryWriter(output: left);
            using var rightWriter = new BinaryWriter(output: right);

            curve.Write(writer: leftWriter);
            CurvatureSpline.CompileThroughPoints(alpha: alpha, closed: closed, points: ramp).Write(writer: rightWriter);
            if (!left.ToArray().AsSpan().SequenceEqual(other: right.ToArray())) {
                return $"{label}: two compiles of the same points differ";
            }
        }

        var steps = CurvatureSpline.Compile(
            closed: false,
            knots: [
                CurvatureSplineKnotAt(curvature: 0, elevation: 0, tangentYaw: 0, x: 0, z: 0),
                CurvatureSplineKnotAt(curvature: 0, elevation: 0, tangentYaw: 0, x: 3, z: 0),
                CurvatureSplineKnotAt(curvature: 0, elevation: 3, tangentYaw: 0, x: 6, z: 0),
            ]
        );
        var level = steps.GetSegment(index: 0);
        var climb = steps.GetSegment(index: 1);

        if ((level.P0Y, level.P1Y, level.P2Y, level.P3Y) != (0L, 0L, 0L, 0L)) {
            return $"level knots segment: Y controls ({level.P0Y}, {level.P1Y}, {level.P2Y}, {level.P3Y}) are not all zero";
        }
        if ((climb.P0Y, climb.P1Y, climb.P2Y, climb.P3Y) != (0L, 0L, (2L * CurvatureSplineQ32One), (3L * CurvatureSplineQ32One))) {
            return $"climbing knots segment: Y controls ({climb.P0Y}, {climb.P1Y}, {climb.P2Y}, {climb.P3Y}), expected 0, 0, 2 and 3";
        }

        foreach (var (points, pointAlpha, closed, refusal) in new (FixedVector3[] Points, FixedQ4816 Alpha, bool Closed, CurvatureSplineRefusal Refusal)[] {
            ([At(0, 0, 0)], alpha, false, CurvatureSplineRefusal.TooFewKnots),
            ([At(0, 0, 0), At(1, 0, 0)], alpha, true, CurvatureSplineRefusal.TooFewKnots),
            ([At(0, 0, 0), At(0, 0, 0), At(1, 0, 0)], alpha, false, CurvatureSplineRefusal.ZeroLengthChord),
            ([At(0, 0, 0), At(1, 0, 0)], CurvatureSplineD(value: 1.5), false, CurvatureSplineRefusal.KnotOutOfRange),
            ([At(0, 0, 0), new FixedVector3(X: (CurvatureSpline.MaxCoordinate + FixedQ4816.FromRawBits(value: 1L)), Y: FixedQ4816.Zero, Z: FixedQ4816.Zero)], alpha, false, CurvatureSplineRefusal.KnotOutOfRange),
        }) {
            try {
                _ = CurvatureSpline.CompileThroughPoints(alpha: pointAlpha, closed: closed, points: points);

                return $"points refusal {refusal}: the curve compiled";
            } catch (CurvatureSplineException exception) when (exception.Refusal == refusal) {
            }
        }

        return null;
    }
}
