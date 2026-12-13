using Xunit;

namespace Puck.Maths.Tests;

/// <summary>Laws for <see cref="FixedPolyhedra"/>: face planes, eroded vertex orbits, inradii, volume coefficients, and
/// isotropic tetrahedral-decomposition inertia coefficients across all twelve solids.</summary>
public sealed class FixedPolyhedraLawTests(ITestOutputHelper output) {
    public static TheoryData<int> EverySolid() {
        var data = new TheoryData<int>();

        for (var solid = 0; (solid < FixedPolyhedra.Count); solid++) {
            data.Add(solid);
        }
        return data;
    }

    [Theory]
    [MemberData(memberName: nameof(EverySolid))]
    public void UnitGeometryAndFacePlanesAreConsistent(int solid) {
        var vertices = FixedPolyhedra.UnitVerticesDouble(solid: solid);
        var faces = FixedPolyhedra.Faces(solid: solid);
        var inradius = FixedPolyhedra.Inradius(solid: solid);

        Assert.True(condition: (vertices.Length >= 4));
        Assert.True(condition: (faces.Length >= 4));

        foreach (var v in vertices) {
            var length = Math.Sqrt(d: (((v[0] * v[0]) + (v[1] * v[1])) + (v[2] * v[2])));

            Assert.InRange(actual: length, low: (1.0 - 1e-12), high: (1.0 + 1e-12));
        }

        var minOffset = double.PositiveInfinity;

        foreach (ref readonly var face in faces) {
            var normalLength = Math.Sqrt(d: (((face.NormalX * face.NormalX) + (face.NormalY * face.NormalY)) + (face.NormalZ * face.NormalZ)));

            Assert.InRange(actual: normalLength, low: (1.0 - 1e-12), high: (1.0 + 1e-12));
            Assert.True(condition: (face.VertexCount >= 3));
            minOffset = Math.Min(val1: minOffset, val2: face.OffsetDouble);

            foreach (var v in vertices) {
                var dot = (((v[0] * face.NormalX) + (v[1] * face.NormalY)) + (v[2] * face.NormalZ));

                Assert.True(condition: (dot <= (face.OffsetDouble + 1e-9)), userMessage: $"solid={solid} dot={dot} > offset={face.OffsetDouble}");
            }
        }

        Assert.InRange(actual: minOffset, low: (inradius - 1e-9), high: (inradius + 1e-9));
        Assert.InRange(actual: ((double)FixedPolyhedra.InradiusFixed(solid: solid) - inradius), low: -2e-5, high: 2e-5);
    }

    [Theory]
    [MemberData(memberName: nameof(EverySolid))]
    public void ErodedVertexOrbitMatchesDoubleSolveAcrossValidRounding(int solid) {
        var inradius = FixedPolyhedra.Inradius(solid: solid);
        const double Radius = 0.8;

        foreach (var fraction in (double[])[0.05, 0.25, 0.45, 0.6, 0.75, 0.9]) {
            var rounding = (Radius * inradius * fraction);
            var exactVertices = FixedPolyhedra.Vertices(solid: solid, radius: Radius, rounding: rounding);
            var fixedRadius = FixedQ4816.FromDouble(value: Radius);
            var fixedRounding = FixedQ4816.FromDouble(value: rounding);
            var piece = FixedPolyhedra.SelectPiece(solid: solid, radius: fixedRadius, rounding: fixedRounding);
            var orbit = FixedPolyhedra.ErodedOrbit(solid: solid, piece: piece);

            Assert.Equal(expected: exactVertices.Length, actual: orbit.Length);

            for (var i = 0; (i < exactVertices.Length); i++) {
                var target = new FixedVector3(
                    X: FixedQ4816.FromDouble(value: exactVertices[i][0]),
                    Y: FixedQ4816.FromDouble(value: exactVertices[i][1]),
                    Z: FixedQ4816.FromDouble(value: exactVertices[i][2])
                );

                var bestError = long.MaxValue;

                for (var j = 0; (j < orbit.Length); j++) {
                    var candidate = FixedPolyhedra.ErodedVertex(solid: solid, piece: piece, erodedIndex: j, radius: fixedRadius, rounding: fixedRounding);
                    var dx = Math.Abs(value: (candidate.X.Value - target.X.Value));
                    var dy = Math.Abs(value: (candidate.Y.Value - target.Y.Value));
                    var dz = Math.Abs(value: (candidate.Z.Value - target.Z.Value));

                    bestError = Math.Min(val1: bestError, val2: Math.Max(val1: dx, val2: Math.Max(val1: dy, val2: dz)));
                }

                Assert.True(condition: (bestError <= 4L), userMessage: $"solid={solid} frac={fraction} vertex={i} errRaws={bestError}");
            }

            foreach (ref readonly var face in FixedPolyhedra.PieceFaces(solid: solid, piece: piece)) {
                var indices = FixedPolyhedra.FaceVertexIndices(solid: solid, piece: piece, face: in face);

                Assert.True(condition: (indices.Length >= 3), userMessage: $"solid={solid} frac={fraction} piece={piece} vertices={indices.Length}");

                var expectedOffset = ((face.Offset * fixedRadius) - fixedRounding);

                for (var k = 0; (k < indices.Length); k++) {
                    var v = FixedPolyhedra.ErodedVertex(solid: solid, piece: piece, erodedIndex: indices[k], radius: fixedRadius, rounding: fixedRounding);
                    var err = Math.Abs(value: (FixedVector3.Dot(left: face.Normal, right: v).Value - expectedOffset.Value));

                    Assert.True(condition: (err <= 4L), userMessage: $"solid={solid} frac={fraction} piece={piece} faceErrRaws={err}");
                }
            }
        }
    }

    [Theory]
    [MemberData(memberName: nameof(EverySolid))]
    public void TetrahedralInertiaTensorIsIsotropicAndMatchesClosedForms(int solid) {
        var vertices = FixedPolyhedra.UnitVerticesDouble(solid: solid);
        var faces = FixedPolyhedra.Faces(solid: solid);
        var totalVolume = 0.0;
        var cxx = 0.0;
        var cyy = 0.0;
        var czz = 0.0;
        var cxy = 0.0;
        var cxz = 0.0;
        var cyz = 0.0;

        foreach (ref readonly var face in faces) {
            var n = new[] { face.NormalX, face.NormalY, face.NormalZ };
            double[] seed = (Math.Abs(value: n[0]) < 0.9) ? [1.0, 0.0, 0.0] : [0.0, 1.0, 0.0];
            var t1 = Normalize(value: Cross(left: n, right: seed));
            var t2 = Normalize(value: Cross(left: n, right: t1));
            var ring = new List<(double[] P, double Angle)>();

            foreach (var v in vertices) {
                var dot = (((v[0] * n[0]) + (v[1] * n[1])) + (v[2] * n[2]));

                if (dot >= (face.OffsetDouble - 1e-6)) {
                    var x = ((v[0] * t1[0]) + (v[1] * t1[1])) + (v[2] * t1[2]);
                    var y = ((v[0] * t2[0]) + (v[1] * t2[1])) + (v[2] * t2[2]);

                    ring.Add(item: (v, Math.Atan2(y: y, x: x)));
                }
            }

            ring.Sort(comparison: static (a, b) => a.Angle.CompareTo(value: b.Angle));
            var p0 = ring[0].P;

            for (var j = 1; (j < (ring.Count - 1)); j++) {
                var p1 = ring[j].P;
                var p2 = ring[j + 1].P;
                var tetVol = (Dot(left: p0, right: Cross(left: p1, right: p2)) / 6.0);
                var covScale = (tetVol / 10.0);

                totalVolume += tetVol;
                cxx += (covScale * ((p0[0] * p0[0]) + (p1[0] * p1[0]) + (p2[0] * p2[0]) + (p0[0] * p1[0]) + (p0[0] * p2[0]) + (p1[0] * p2[0])));
                cyy += (covScale * ((p0[1] * p0[1]) + (p1[1] * p1[1]) + (p2[1] * p2[1]) + (p0[1] * p1[1]) + (p0[1] * p2[1]) + (p1[1] * p2[1])));
                czz += (covScale * ((p0[2] * p0[2]) + (p1[2] * p1[2]) + (p2[2] * p2[2]) + (p0[2] * p1[2]) + (p0[2] * p2[2]) + (p1[2] * p2[2])));
                cxy += ((tetVol / 20.0) * (((2 * p0[0] * p0[1]) + (2 * p1[0] * p1[1]) + (2 * p2[0] * p2[1])) + (p0[0] * p1[1]) + (p1[0] * p0[1]) + (p0[0] * p2[1]) + (p2[0] * p0[1]) + (p1[0] * p2[1]) + (p2[0] * p1[1])));
                cxz += ((tetVol / 20.0) * (((2 * p0[0] * p0[2]) + (2 * p1[0] * p1[2]) + (2 * p2[0] * p2[2])) + (p0[0] * p1[2]) + (p1[0] * p0[2]) + (p0[0] * p2[2]) + (p2[0] * p0[2]) + (p1[0] * p2[2]) + (p2[0] * p1[2])));
                cyz += ((tetVol / 20.0) * (((2 * p0[1] * p0[2]) + (2 * p1[1] * p1[2]) + (2 * p2[1] * p2[2])) + (p0[1] * p1[2]) + (p1[1] * p0[2]) + (p0[1] * p2[2]) + (p2[1] * p0[2]) + (p1[1] * p2[2]) + (p2[1] * p1[2])));
            }
        }

        var kxx = ((cyy + czz) / totalVolume);
        var kyy = ((cxx + czz) / totalVolume);
        var kzz = ((cxx + cyy) / totalVolume);
        var reportedVolume = FixedPolyhedra.VolumeCoefficient(solid: solid);
        var reportedInertia = FixedPolyhedra.InertiaCoefficient(solid: solid);

        output.WriteLine(message: $"solid={solid}: c={reportedVolume:0.12f}, k={reportedInertia:0.12f}");

        Assert.InRange(actual: reportedVolume, low: (totalVolume - 1e-12), high: (totalVolume + 1e-12));
        Assert.InRange(actual: reportedInertia, low: (kxx - 1e-12), high: (kxx + 1e-12));
        Assert.InRange(actual: kyy, low: (kxx - 1e-12), high: (kxx + 1e-12));
        Assert.InRange(actual: kzz, low: (kxx - 1e-12), high: (kxx + 1e-12));
        Assert.InRange(actual: Math.Abs(value: cxy), low: 0.0, high: 1e-12);
        Assert.InRange(actual: Math.Abs(value: cxz), low: 0.0, high: 1e-12);
        Assert.InRange(actual: Math.Abs(value: cyz), low: 0.0, high: 1e-12);

        switch (solid) {
            case 0: // Tetrahedron
                Assert.InRange(actual: reportedVolume, low: ((8.0 / (9.0 * Math.Sqrt(d: 3.0))) - 1e-12), high: ((8.0 / (9.0 * Math.Sqrt(d: 3.0))) + 1e-12));
                Assert.InRange(actual: reportedInertia, low: ((2.0 / 15.0) - 1e-12), high: ((2.0 / 15.0) + 1e-12));
                break;
            case 1: // Cube
                Assert.InRange(actual: reportedVolume, low: ((8.0 / (3.0 * Math.Sqrt(d: 3.0))) - 1e-12), high: ((8.0 / (3.0 * Math.Sqrt(d: 3.0))) + 1e-12));
                Assert.InRange(actual: reportedInertia, low: ((2.0 / 9.0) - 1e-12), high: ((2.0 / 9.0) + 1e-12));
                break;
            case 2: // Octahedron
                Assert.InRange(actual: reportedVolume, low: ((4.0 / 3.0) - 1e-12), high: ((4.0 / 3.0) + 1e-12));
                Assert.InRange(actual: reportedInertia, low: ((1.0 / 5.0) - 1e-12), high: ((1.0 / 5.0) + 1e-12));
                break;
        }
    }

    private static double Dot(double[] left, double[] right) => (((left[0] * right[0]) + (left[1] * right[1])) + (left[2] * right[2]));
    private static double[] Cross(double[] left, double[] right) => [((left[1] * right[2]) - (left[2] * right[1])), ((left[2] * right[0]) - (left[0] * right[2])), ((left[0] * right[1]) - (left[1] * right[0]))];
    private static double[] Normalize(double[] value) { var len = Math.Sqrt(d: Dot(left: value, right: value)); return [(value[0] / len), (value[1] / len), (value[2] / len)]; }
}
