using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>Verifies <see cref="SdfPolyhedra"/> and <see cref="FixedPolyhedra"/> agree on every solid's group, vertex
/// direction, inradius, and vertex orbits.</summary>
public sealed class PolyhedraTableAgreementLawTests {
    public static TheoryData<SdfPolyhedron> EverySolid() => new(values: Enum.GetValues<SdfPolyhedron>());

    [Theory]
    [MemberData(memberName: nameof(EverySolid))]
    public void SignedDistancePolyhedraMatchFixedPolyhedraTables(SdfPolyhedron solid) {
        var ordinal = ((int)solid);

        Assert.Equal(expected: ((int)SdfPolyhedra.GroupOf(solid: solid)), actual: FixedPolyhedra.GroupOf(solid: ordinal));
        Assert.Equal(expected: (float)FixedPolyhedra.Inradius(solid: ordinal), actual: SdfPolyhedra.Inradius(solid: solid));

        var gen = FixedPolyhedra.GeneratorDirection(solid: ordinal);
        var dir = SdfPolyhedra.VertexDirection(solid: solid);

        Assert.Equal(expected: (float)gen[0], actual: dir.X);
        Assert.Equal(expected: (float)gen[1], actual: dir.Y);
        Assert.Equal(expected: (float)gen[2], actual: dir.Z);

        var fixedVerts = FixedPolyhedra.UnitVertices(solid: ordinal);
        var doubleVerts = SdfPolyhedra.Vertices(solid: solid, radius: 1.0, rounding: 0.0);

        Assert.Equal(expected: doubleVerts.Length, actual: fixedVerts.Length);

        for (var i = 0; (i < doubleVerts.Length); i++) {
            Assert.InRange(actual: Math.Abs(value: ((double)fixedVerts[i].X - doubleVerts[i][0])), low: 0.0, high: 2e-5);
            Assert.InRange(actual: Math.Abs(value: ((double)fixedVerts[i].Y - doubleVerts[i][1])), low: 0.0, high: 2e-5);
            Assert.InRange(actual: Math.Abs(value: ((double)fixedVerts[i].Z - doubleVerts[i][2])), low: 0.0, high: 2e-5);
        }
    }

    [Theory]
    [MemberData(memberName: nameof(EverySolid))]
    public void PiecewiseErodedOrbitAndFacesAgreeWithSdfFieldEvaluation(SdfPolyhedron solid) {
        const float Radius = 0.8f;
        var ordinal = ((int)solid);
        var inradius = FixedPolyhedra.Inradius(solid: ordinal);
        var fixedRadius = FixedQ4816.FromDouble(value: Radius);

        foreach (var fraction in (float[])[0.05f, 0.85f]) {
            var rounding = (Radius * ((float)inradius) * fraction);
            var fixedRounding = FixedQ4816.FromDouble(value: rounding);
            var piece = FixedPolyhedra.SelectPiece(solid: ordinal, radius: fixedRadius, rounding: fixedRounding);
            var orbit = FixedPolyhedra.ErodedOrbit(solid: ordinal, piece: piece);

            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            _ = builder.ResetPoint().Polyhedron(material: material, radius: Radius, rounding: rounding, solid: solid);

            var evaluator = new SdfFieldEvaluator(program: builder.Build(), reading: SdfFieldReading.Contact);

            for (var v = 0; (v < orbit.Length); v++) {
                var eroded = FixedPolyhedra.ErodedVertex(solid: ordinal, piece: piece, erodedIndex: v, radius: fixedRadius, rounding: fixedRounding);

                Assert.True(condition: evaluator.TryDistance(distance: out var dist, material: out _, position: FixedPosition.FromLocal(local: eroded)));
                Assert.InRange(actual: Math.Abs(value: (((double)dist) + rounding)), low: 0.0, high: 1e-3);
            }

            foreach (ref readonly var face in FixedPolyhedra.PieceFaces(solid: ordinal, piece: piece)) {
                var indices = FixedPolyhedra.FaceVertexIndices(solid: ordinal, piece: piece, face: in face);
                var sum = FixedVector3.Zero;

                for (var k = 0; (k < indices.Length); k++) {
                    sum += FixedPolyhedra.ErodedVertex(solid: ordinal, piece: piece, erodedIndex: indices[k], radius: fixedRadius, rounding: fixedRounding);
                }

                var erodedCentroid = (sum / FixedQ4816.FromInteger(value: indices.Length));
                var surfacePoint = (erodedCentroid + (face.Normal * fixedRounding));

                Assert.True(condition: evaluator.TryDistance(distance: out var dist, material: out _, position: FixedPosition.FromLocal(local: surfacePoint)));
                Assert.InRange(actual: Math.Abs(value: ((double)dist)), low: 0.0, high: 1e-3);
            }
        }
    }
}
