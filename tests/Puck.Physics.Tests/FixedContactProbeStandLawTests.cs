using static Puck.Testing.FixedTestValues;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics.Tests;

/// <summary>The standing probe over the analytic field: a foot point stands exactly when a body lifted a step is clear of
/// every solid, ground lies under it within the fall, and the body lowered onto that ground rests on a walkable
/// surface.</summary>
public sealed class FixedContactProbeStandLawTests {
    private static readonly FixedQ4816 Rise = FixedQ4816.FromDouble(value: 0.3d);
    private static readonly FixedQ4816 Fall = FixedQ4816.FromDouble(value: 0.35d);
    private static readonly FixedBodyColliderVolume[] Capsule = [new(
        Kind: FixedBodyColliderKind.Capsule,
        Center: Vector(x: 0d, y: 0.35d, z: 0d),
        Endpoint: Vector(x: 0d, y: 1.71d, z: 0d),
        HalfExtents: FixedVector3.Zero,
        Rotation: FixedQuaternion.Identity,
        Radius: FixedQ4816.FromDouble(value: 0.35d)
    )];
    private static readonly FixedStaticCollider Ground = FixedStaticCollider.HalfSpace(
        normal: FixedVector3.UnitY,
        point: FixedVector3.Zero
    );

    private static FixedStanding Stand(FixedStaticCollider[] colliders, FixedVector3 at, FixedQ4816 fall, FixedQ4816 reach) =>
        Stand(at: at, colliders: colliders, fall: fall, landed: out _, reach: reach);
    private static FixedStanding Stand(FixedStaticCollider[] colliders, FixedVector3 at, FixedQ4816 fall, FixedQ4816 reach, out FixedVector3 landed) =>
        FixedContactProbe.Stand(
            drop: out _,
            landed: out landed,
            fall: fall,
            field: new FixedStaticContactField(colliders: colliders, solver: new FixedStaticContactSolver(ContactSkin: FixedQ4816.FromDouble(value: 0.02d), GroundedThreshold: FixedQ4816.FromDouble(value: 0.5d), MaxIterations: 4)),
            orientation: FixedQuaternion.Identity,
            position: in at,
            reach: reach,
            rise: Rise,
            scratch: ScratchContext.OfThread,
            up: FixedVector3.UnitY,
            volumes: Capsule
        );

    [Fact]
    public void ABodyOnOpenGroundStandsAndOneBesideAKerbItCanStepOntoStillDoes() {
        Assert.Equal(expected: FixedStanding.Stands, actual: Stand(colliders: [Ground], at: Vector(x: 0d, y: 0d, z: 0d), fall: Fall, reach: Fall));

        var kerb = FixedStaticCollider.AxisAlignedBox(center: Vector(x: 0.2d, y: 0.1d, z: 0d), halfExtents: Vector(x: 0.3d, y: 0.1d, z: 2d));

        Assert.Equal(expected: FixedStanding.Stands, actual: Stand(colliders: [Ground, kerb], at: Vector(x: 0.2d, y: 0d, z: 0d), fall: Fall, reach: Fall));
    }
    [Fact]
    public void ABodyThatStandsIsSetDownOnItsGroundWithinASkinOfIt() {
        var kerb = FixedStaticCollider.AxisAlignedBox(center: Vector(x: 0d, y: 0.1d, z: 0d), halfExtents: Vector(x: 2d, y: 0.1d, z: 2d));

        Assert.Equal(expected: FixedStanding.Stands, actual: Stand(colliders: [Ground, kerb], at: Vector(x: 0d, y: 0d, z: 0d), fall: Fall, reach: Fall, landed: out var raised));
        Assert.InRange(actual: raised.Y, low: FixedQ4816.FromDouble(value: 0.2d), high: FixedQ4816.FromDouble(value: 0.23d));
        Assert.Equal(expected: FixedStanding.Stands, actual: Stand(colliders: [Ground], at: Vector(x: 0d, y: 0.25d, z: 0d), fall: Fall, reach: Fall, landed: out var lowered));
        Assert.InRange(actual: lowered.Y, low: FixedQ4816.Zero, high: FixedQ4816.FromDouble(value: 0.03d));
    }
    [Fact]
    public void ABodyInsideAWallOrBelowACeilingItCannotClearIsEmbedded() {
        var wall = FixedStaticCollider.AxisAlignedBox(center: Vector(x: 0d, y: 1d, z: 0d), halfExtents: Vector(x: 0.5d, y: 1d, z: 2d));

        Assert.Equal(expected: FixedStanding.Embedded, actual: Stand(colliders: [Ground, wall], at: Vector(x: 0d, y: 0d, z: 0d), fall: Fall, reach: Fall));
        Assert.Equal(expected: FixedStanding.Embedded, actual: Stand(colliders: [Ground, wall], at: Vector(x: 0.6d, y: 0d, z: 0d), fall: Fall, reach: Fall));
        Assert.Equal(expected: FixedStanding.Stands, actual: Stand(colliders: [Ground, wall], at: Vector(x: 1.2d, y: 0d, z: 0d), fall: Fall, reach: Fall));
    }
    [Fact]
    public void ABodyOverADropFindsNoGroundWithinItsFallOrReportsTheDropWhenTheSearchReachesFarther() {
        var high = Vector(x: 0d, y: 1d, z: 0d);

        Assert.Equal(expected: FixedStanding.NoGround, actual: Stand(colliders: [Ground], at: high, fall: Fall, reach: Fall));
        Assert.Equal(expected: FixedStanding.Drop, actual: Stand(colliders: [Ground], at: high, fall: Fall, reach: FixedQ4816.FromInteger(value: 8L)));
    }
    [Fact]
    public void ABodyOverGroundTooSteepToRestOnDoesNotStand() {
        // A face 70 degrees from level, past the 60 degrees the field walks.
        var steep = FixedStaticCollider.HalfSpace(
            normal: Vector(x: -0.93969262d, y: 0.34202014d, z: 0d),
            point: Vector(x: 0.895d, y: 0d, z: 0d)
        );

        Assert.Equal(expected: FixedStanding.Unwalkable, actual: Stand(colliders: [steep], at: Vector(x: -0.3d, y: 0d, z: 0d), fall: FixedQ4816.FromInteger(value: 5L), reach: FixedQ4816.FromInteger(value: 5L)));
    }
}
