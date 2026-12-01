using Puck.Maths;

namespace Puck.Physics.Tests;

public sealed class CylinderContactLawTests {
    private static FixedQ4816 Q(double value) => FixedQ4816.FromDouble(value: value);
    private static FixedVector3 V(double x, double y, double z) => new(X: Q(value: x), Y: Q(value: y), Z: Q(value: z));

    private static readonly FixedStaticCollider Disc = FixedStaticCollider.Cylinder(
        center: FixedVector3.Zero, radius: Q(value: 1), halfHeight: Q(value: 0.1), rotation: FixedQuaternion.Identity);
    private static readonly FixedBodyColliderVolume Capsule = new(Kind: FixedBodyColliderKind.Capsule,
        Center: V(x: 0, y: 0.35, z: 0), Endpoint: V(x: 0, y: 1.7, z: 0), HalfExtents: FixedVector3.Zero,
        Rotation: FixedQuaternion.Identity, Radius: Q(value: 0.35));

    [Fact]
    public void ARoundDaisHasNoSquareCornerAndItsRimReturnsTheClosestPointNormal() {
        Assert.False(condition: Disc.TryGetPush(uncertain: out _, position: V(x: 1.1, y: 0, z: 1.1), orientation: FixedQuaternion.Identity,
            volume: Capsule, skin: FixedQ4816.Zero, push: out _));
        Assert.True(condition: Disc.TryGetPush(uncertain: out _, position: V(x: 0, y: 0.09, z: 0), orientation: FixedQuaternion.Identity,
            volume: Capsule, skin: FixedQ4816.Zero, push: out var cap));
        Assert.Equal(FixedVector3.UnitY, cap.Normal);
        Assert.InRange(((double)cap.Penetration), 0.0099, 0.0101);
        Assert.True(condition: Disc.TryGetPush(uncertain: out _, position: V(x: 1.1, y: 0, z: 0), orientation: FixedQuaternion.Identity,
            volume: Capsule, skin: FixedQ4816.Zero, push: out var rim));
        Assert.True(condition: ((rim.Normal.X > FixedQ4816.Zero) && (rim.Normal.Y > FixedQ4816.Zero)));
        Assert.InRange(((double)rim.Penetration), 0.0806, 0.0809);
    }

    // A drum 1 m in radius and half-height drawn rounded by 0.2 m: the core inset by the rounding and offset back out.
    private static readonly FixedStaticCollider RoundedDrum = FixedStaticCollider.Cylinder(center: FixedVector3.Zero, halfHeight: Q(value: 0.8),
        offset: Q(value: 0.2), radius: Q(value: 0.8), rotation: FixedQuaternion.Identity);
    // The same drum drawn with 0.2 m chamfers instead.
    private static readonly FixedStaticCollider ChamferedDrum = FixedStaticCollider.Cylinder(center: FixedVector3.Zero, chamfer: Q(value: 0.2),
        halfHeight: Q(value: 1), radius: Q(value: 1), rotation: FixedQuaternion.Identity);

    [Fact]
    public void ARoundedRimMeasuresItsFacesAtTheOuterExtentAndItsFilletExactly() {
        // The top and side read at the drawn 1 m, not the inset core's 0.8 m.
        Assert.InRange(((double)FixedCylinderContact.Nearest(cylinder: in RoundedDrum, point: V(x: 0.3, y: 1.5, z: 0)).Distance), 0.4999, 0.5001);
        Assert.InRange(((double)FixedCylinderContact.Nearest(cylinder: in RoundedDrum, point: V(x: 0, y: 0.1, z: 1.25)).Distance), 0.2499, 0.2501);
        // Along the rim's diagonal the fillet is the quarter circle about (0.8, 0.8): distance |p − c| − 0.2.
        var diagonal = FixedCylinderContact.Nearest(cylinder: in RoundedDrum, point: V(x: 1.1, y: 1.1, z: 0));

        Assert.InRange(((double)diagonal.Distance), (Math.Sqrt(0.18) - 0.2001), (Math.Sqrt(0.18) - 0.1999));
        Assert.InRange(((double)diagonal.Point.X), 0.9413, 0.9416);
        // Inside, the depth to the nearest face.
        Assert.InRange(((double)FixedCylinderContact.Nearest(cylinder: in RoundedDrum, point: V(x: 0, y: 0.7, z: 0)).Distance), -0.3001, -0.2999);
    }
    [Fact]
    public void AChamferedRimMeasuresItsCutExactly() {
        // A point outside the cut's middle stands off it along its 45-degree normal: the cut's line s + y = 1.8.
        var cut = FixedCylinderContact.Nearest(cylinder: in ChamferedDrum, point: V(x: 1, y: 1, z: 0));

        Assert.InRange(((double)cut.Distance), ((0.2 / Math.Sqrt(2)) - 0.0001), ((0.2 / Math.Sqrt(2)) + 0.0001));
        Assert.InRange(((double)cut.Normal.X), 0.7070, 0.7072);
        Assert.InRange(((double)cut.Normal.Y), 0.7070, 0.7072);
        // Past the cut's end the nearest point is its vertex (1, 0.8).
        var vertex = FixedCylinderContact.Nearest(cylinder: in ChamferedDrum, point: V(x: 1.3, y: 0.85, z: 0));

        Assert.InRange(((double)vertex.Point.X), 0.9999, 1.0001);
        Assert.InRange(((double)vertex.Point.Y), 0.7999, 0.8001);
        // Inside the rectangle but past the cut is outside the solid; the faces still read at the full extent.
        Assert.True(condition: (FixedCylinderContact.Nearest(cylinder: in ChamferedDrum, point: V(x: 0.95, y: 0.95, z: 0)).Distance > FixedQ4816.Zero));
        Assert.InRange(((double)FixedCylinderContact.Nearest(cylinder: in ChamferedDrum, point: V(x: 0, y: 1.25, z: 0)).Distance), 0.2499, 0.2501);
        // A capsule standing on the top settles on the drawn face, not 0.2 m into it.
        Assert.False(condition: ChamferedDrum.TryGetPush(uncertain: out _, position: V(x: 0, y: 1.01, z: 0), orientation: FixedQuaternion.Identity,
            volume: Capsule, skin: FixedQ4816.Zero, push: out _));
        Assert.True(condition: ChamferedDrum.TryGetPush(uncertain: out _, position: V(x: 0, y: 0.99, z: 0), orientation: FixedQuaternion.Identity,
            volume: Capsule, skin: FixedQ4816.Zero, push: out var top));
        Assert.Equal(FixedVector3.UnitY, top.Normal);
    }
}
