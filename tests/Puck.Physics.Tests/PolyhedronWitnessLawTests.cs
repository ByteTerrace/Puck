using Puck.Maths;

namespace Puck.Physics.Tests;

/// <summary>Laws for <see cref="FixedBodyColliderKind.Polyhedron"/>: support manifolds across regular and multi-piece
/// solids, core rounding floor, inset, scaling, minimum support radius, asymmetric bounds, and dynamic convex push.</summary>
public sealed class PolyhedronWitnessLawTests {
    public static TheoryData<byte, int> DieFaceVertexCounts() => new() {
        { 0, 3 }, // Tetrahedron (d4)
        { 1, 4 }, // Cube (d6)
        { 2, 3 }, // Octahedron (d8)
        { 3, 5 }, // Dodecahedron (d12)
        { 4, 3 }, // Icosahedron (d20)
    };

    [Theory]
    [MemberData(memberName: nameof(DieFaceVertexCounts))]
    public void SupportManifoldReturnsExactFaceVertexCountForAllFiveDice(byte solid, int expectedVertices) {
        var radius = FixedQ4816.FromDouble(value: 0.4);
        var rounding = FixedQ4816.FromDouble(value: 0.02);
        var volume = FixedBodyColliderVolume.Polyhedron(
            solid: solid,
            center: FixedVector3.Zero,
            radius: radius,
            rounding: rounding,
            rotation: FixedQuaternion.Identity
        );
        Span<FixedVector3> anchors = stackalloc FixedVector3[FixedRigidWitness.MaximumSupportPoints];
        Span<int> features = stackalloc int[FixedRigidWitness.MaximumSupportPoints];

        foreach (ref readonly var face in FixedPolyhedra.Faces(solid: solid)) {
            var contactNormal = -face.Normal;
            var count = FixedRigidWitness.SupportManifold(
                volume: volume,
                centerOffset: FixedVector3.Zero,
                orientation: FixedQuaternion.Identity,
                normal: contactNormal,
                anchors: anchors,
                features: features
            );

            Assert.Equal(expected: expectedVertices, actual: count);

            var expectedProjection = (face.Offset * radius);
            var seenFeatures = new HashSet<int>();

            for (var i = 0; (i < count); i++) {
                Assert.True(condition: seenFeatures.Add(item: features[i]));
                var projection = FixedVector3.Dot(left: anchors[i], right: face.Normal);
                Assert.InRange(actual: Math.Abs(value: (projection.Value - expectedProjection.Value)), low: 0L, high: 8L);
            }
        }
    }

    [Theory]
    [InlineData(5)] // TruncatedTetrahedron (6-gons)
    [InlineData(6)] // TruncatedCube (8-gons)
    [InlineData(8)] // TruncatedDodecahedron (10-gons)
    public void SupportManifoldCapsLargeFacesAtFiveEvenlySampledVertices(byte solid) {
        var radius = FixedQ4816.FromDouble(value: 0.5);
        var smallRounding = FixedQ4816.FromDouble(value: 0.02);
        var volume = FixedBodyColliderVolume.Polyhedron(
            solid: solid,
            center: FixedVector3.Zero,
            radius: radius,
            rounding: smallRounding,
            rotation: FixedQuaternion.Identity
        );
        var face = FixedPolyhedra.PieceFaces(solid: solid, piece: 0)[0];
        Span<FixedVector3> anchors = stackalloc FixedVector3[FixedRigidWitness.MaximumSupportPoints];
        Span<int> features = stackalloc int[FixedRigidWitness.MaximumSupportPoints];
        var count = FixedRigidWitness.SupportManifold(
            volume: volume,
            centerOffset: FixedVector3.Zero,
            orientation: FixedQuaternion.Identity,
            normal: -face.Normal,
            anchors: anchors,
            features: features
        );

        Assert.Equal(expected: FixedRigidWitness.MaximumSupportPoints, actual: count);

        var distinct = new HashSet<int>();

        for (var i = 0; (i < count); i++) {
            Assert.True(condition: distinct.Add(item: features[i]));
        }
    }

    [Theory]
    [InlineData(5, 0.05, 4)]  // TruncatedTetrahedron -> Tetrahedron at high rounding
    [InlineData(6, 0.05, 6)]  // TruncatedCube -> Cube at high rounding
    [InlineData(8, 0.05, 12)] // TruncatedDodecahedron -> Dodecahedron at high rounding
    public void SupportManifoldFollowsPieceTransitionAcrossRounding(byte solid, double lowShare, int expectedHighFaces) {
        var radius = FixedQ4816.FromDouble(value: 0.6);
        var inradius = FixedPolyhedra.InradiusFixed(solid: solid);
        var lowRounding = FixedQ4816.FromDouble(value: (0.6 * ((double)inradius) * lowShare));
        var highRounding = FixedQ4816.FromDouble(value: (0.6 * ((double)inradius) * 0.85));

        var lowPiece = FixedPolyhedra.SelectPiece(solid: solid, radius: radius, rounding: lowRounding);
        var highPiece = FixedPolyhedra.SelectPiece(solid: solid, radius: radius, rounding: highRounding);

        Assert.Equal(expected: 0, actual: lowPiece);
        Assert.True(condition: (highPiece > 0));
        Assert.Equal(expected: expectedHighFaces, actual: FixedPolyhedra.PieceFaces(solid: solid, piece: highPiece).Length);

        var volumeHigh = FixedBodyColliderVolume.Polyhedron(
            solid: solid,
            center: FixedVector3.Zero,
            radius: radius,
            rounding: highRounding,
            rotation: FixedQuaternion.Identity
        );
        var face = FixedPolyhedra.PieceFaces(solid: solid, piece: highPiece)[0];
        Span<FixedVector3> anchors = stackalloc FixedVector3[FixedRigidWitness.MaximumSupportPoints];
        Span<int> features = stackalloc int[FixedRigidWitness.MaximumSupportPoints];
        var count = FixedRigidWitness.SupportManifold(
            volume: volumeHigh,
            centerOffset: FixedVector3.Zero,
            orientation: FixedQuaternion.Identity,
            normal: -face.Normal,
            anchors: anchors,
            features: features
        );

        Assert.True(condition: (count >= 3));
        Assert.Equal(expected: highPiece, actual: (features[0] >> 8));
    }

    [Fact]
    public void CoreRadiusFloorsAtTwoPercentAndRespectsCeiling() {
        var radius = FixedQ4816.FromDouble(value: 1.0);
        var sharp = FixedBodyColliderVolume.Polyhedron(0, FixedVector3.Zero, radius, FixedQ4816.Zero, FixedQuaternion.Identity);
        var moderate = FixedBodyColliderVolume.Polyhedron(0, FixedVector3.Zero, radius, FixedQ4816.FromDouble(value: 0.1), FixedQuaternion.Identity);
        var extreme = FixedBodyColliderVolume.Polyhedron(0, FixedVector3.Zero, radius, FixedQ4816.FromDouble(value: 0.9), FixedQuaternion.Identity);

        Assert.Equal(expected: FixedQ4816.FromDouble(value: 0.02).Value, actual: FixedRigidWitness.CoreRadius(volume: sharp).Value);
        Assert.Equal(expected: FixedQ4816.FromDouble(value: 0.1).Value, actual: FixedRigidWitness.CoreRadius(volume: moderate).Value);
        Assert.Equal(expected: FixedPolyhedra.InradiusFixed(solid: 0).Value, actual: FixedRigidWitness.CoreRadius(volume: extreme).Value);
    }

    [Fact]
    public void InsetScaledAndMinimumSupportRadiusFollowGeometryLaws() {
        var radius = FixedQ4816.FromDouble(value: 0.5);
        var rounding = FixedQ4816.FromDouble(value: 0.08);
        var depth = FixedQ4816.FromDouble(value: 0.03);
        var cube = FixedBodyColliderVolume.Polyhedron(1, new FixedVector3(FixedQ4816.FromDouble(0.1), FixedQ4816.Zero, FixedQ4816.Zero), radius, rounding, FixedQuaternion.Identity);

        Assert.Equal(expected: cube, actual: cube.Inset(depth: FixedQ4816.Zero));

        var inset = cube.Inset(depth: depth);
        var inradius = FixedPolyhedra.InradiusFixed(solid: 1);
        var beforeFaceDist = (cube.HalfExtents.X * inradius);
        var afterFaceDist = (inset.HalfExtents.X * inradius);

        Assert.InRange(actual: Math.Abs(value: ((beforeFaceDist - afterFaceDist) - depth).Value), low: 0L, high: 4L);
        Assert.Equal(expected: (rounding - depth).Value, actual: inset.Radius.Value);

        var deepInset = cube.Inset(depth: FixedQ4816.FromDouble(value: 0.4));

        Assert.Equal(expected: (radius / FixedQ4816.FromInteger(value: 2L)).Value, actual: deepInset.HalfExtents.X.Value);

        var halfScale = FixedQ4816.FromDouble(value: 0.5);
        var scaled = cube.Scaled(scale: halfScale);

        Assert.Equal(expected: (cube.HalfExtents.X * halfScale).Value, actual: scaled.HalfExtents.X.Value);
        Assert.Equal(expected: (cube.Radius * halfScale).Value, actual: scaled.Radius.Value);
        Assert.Equal(expected: cube.Solid, actual: scaled.Solid);
        Assert.Equal(expected: beforeFaceDist.Value, actual: FixedColliderBounds.MinimumSupportRadius(volume: in cube).Value);
    }

    [Fact]
    public void WorldBoundsAreAsymmetricForTetrahedron() {
        var axis = new FixedVector3(X: FixedQ4816.Zero, Y: -FixedQ4816.One, Z: FixedQ4816.One).Normalize();
        var rotation = FixedQuaternion.FromAxisAngle(axis: axis, angle: FixedQ4816.FromDouble(value: Math.Acos(d: Math.Sqrt(d: (1.0 / 3.0)))));
        var tet = FixedBodyColliderVolume.Polyhedron(0, FixedVector3.Zero, FixedQ4816.One, FixedQ4816.FromDouble(value: 0.02), rotation);
        var bounds = FixedColliderBounds.WorldBounds(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero, volume: in tet);

        Assert.True(condition: (bounds.Minimum.X < FixedQ4816.Zero));
        Assert.True(condition: (bounds.Maximum.X > FixedQ4816.Zero));
        // Aligned along a tetrahedron symmetry axis, apex distance (+1) and opposite face distance (-1/3) differ strongly.
        Assert.NotEqual(expected: FixedQ4816.Abs(value: bounds.Minimum.X).Value, actual: bounds.Maximum.X.Value);
    }

    [Fact]
    public void TryVolumePushSeparatesOverlappingPolyhedraAndIgnoresSeparatedOnes() {
        var d6 = FixedBodyColliderVolume.Polyhedron(1, FixedVector3.Zero, FixedQ4816.FromDouble(value: 0.5), FixedQ4816.FromDouble(value: 0.02), FixedQuaternion.Identity);
        var d8 = FixedBodyColliderVolume.Polyhedron(2, FixedVector3.Zero, FixedQ4816.FromDouble(value: 0.5), FixedQ4816.FromDouble(value: 0.02), FixedQuaternion.Identity);
        var sphere = FixedBodyColliderVolume.Sphere(center: FixedVector3.Zero, radius: FixedQ4816.FromDouble(value: 0.25));
        var margin = FixedQ4816.FromDouble(value: 0.005);

        // Cube inradius is sqrt(1/3)*0.5 ~= 0.288675. At separation 0.52 along X, left is in +X of right.
        var leftPos = new FixedVector3(FixedQ4816.FromDouble(value: 0.52), FixedQ4816.Zero, FixedQ4816.Zero);

        Assert.True(condition: FixedConvexContact.TryVolumePush(
            leftPosition: leftPos,
            leftOrientation: FixedQuaternion.Identity,
            left: in d6,
            rightPosition: FixedVector3.Zero,
            rightOrientation: FixedQuaternion.Identity,
            right: in d8,
            margin: margin,
            correction: out var polyPush
        ));
        Assert.True(condition: (polyPush.X > FixedQ4816.Zero), userMessage: $"Expected +X push on left, got {polyPush}");

        Assert.True(condition: FixedConvexContact.TryVolumePush(
            leftPosition: new FixedVector3(FixedQ4816.FromDouble(value: 0.50), FixedQ4816.Zero, FixedQ4816.Zero),
            leftOrientation: FixedQuaternion.Identity,
            left: in d6,
            rightPosition: FixedVector3.Zero,
            rightOrientation: FixedQuaternion.Identity,
            right: in sphere,
            margin: margin,
            correction: out var spherePush
        ));
        Assert.True(condition: (spherePush.X > FixedQ4816.Zero), userMessage: $"Expected +X push on cube away from sphere, got {spherePush}");

        Assert.False(condition: FixedConvexContact.TryVolumePush(
            leftPosition: new FixedVector3(FixedQ4816.FromDouble(value: 2.0), FixedQ4816.Zero, FixedQ4816.Zero),
            leftOrientation: FixedQuaternion.Identity,
            left: in d6,
            rightPosition: FixedVector3.Zero,
            rightOrientation: FixedQuaternion.Identity,
            right: in d8,
            margin: margin,
            correction: out var clearPush
        ));
        Assert.Equal(expected: FixedVector3.Zero, actual: clearPush);
    }
}
