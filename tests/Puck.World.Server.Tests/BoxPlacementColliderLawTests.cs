using System.Numerics;

using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.World.Authoring;

using Xunit;

namespace Puck.World.Server.Tests;

public sealed class BoxPlacementColliderLawTests {
    private static FixedQ4816 Q(double value) => FixedQ4816.FromDouble(value: value);
    private static FixedVector3 V(double x, double y, double z) => new(X: Q(value: x), Y: Q(value: y), Z: Q(value: z));
    private static WorldDefinition Document(float scale = 1f, float chamfer = 0f, SdfSolidPrimitive type = SdfSolidPrimitive.Box, Vector3? halfExtents = null,
        float? exponent = null, Quaternion? rotation = null, float? rounding = null) {
        var shape = new ShapeDocument(Id: 0, Name: "solid", Type: type, Position: Vector3.Zero,
            Rotation: (rotation ?? Quaternion.Identity), Scale: (halfExtents ?? new Vector3(value: 2f)), Material: 0, Blend: SdfBlendOp.Union,
            Smooth: 0f, Group: 0, Chamfer: ((chamfer > 0) ? chamfer : null), Exponent: exponent, Rounding: rounding);
        var canonical = CreationCanonicalizer.Canonicalize(document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema, Name: "solid", Palette: null, Shapes: [shape], Frames: null), source: "solid");
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);

        return source with {
            CreationsRaw = [new WorldPrototype(Id: "solid", Document: canonical.Document, HashRaw: canonical.Hash)],
            PlacementRowsRaw = [new WorldPlacement(Id: "solid", PrototypeId: "solid", Position: Vector3.Zero,
                YawDegrees: 0f, Scale: scale, Solid: new WorldSolid(Margin: 0f))],
        };
    }

    // A Box collides as the solid it draws: sharp without a rounding (its corner is the corner), and under an authored
    // rounding of 0.08 its corner lies on the fillet, 0.08 (1 - 1/sqrt 3) in from the sharp corner, at every scale.
    [InlineData(0.5f, 0f, 2d, 2d)]
    [InlineData(1f, 0f, 2d, 2d)]
    [InlineData(2f, 0f, 2d, 2d)]
    [InlineData(0.5f, 0.08f, 1.966, 1.967)]
    [InlineData(1f, 0.08f, 1.966, 1.967)]
    [InlineData(2f, 0.08f, 1.966, 1.967)]
    [Theory]
    public void AScaledBoxSurfaceAgreesWithTheDrawnCornerAndKeepsTheFace(float scale, float rounding, double cornerLow, double cornerHigh) {
        var definition = Document(scale: scale, rounding: ((rounding > 0f) ? rounding : null));
        var colliders = WorldColliderSet.Build(definition: definition);

        Assert.True(condition: WorldSolidField.TryBuild(definition: definition, built: out var field, reason: out var reason), userMessage: reason);
        var s = Q(value: scale);

        Assert.True(condition: colliders.TryNearestSurfaceAlongDirection(origin: (V(x: 2.2, y: 2.2, z: 2.2) * s), direction: V(x: -1, y: -1, z: -1),
            maxDistance: Q(value: 2), assistHalfAngle: Q(value: 0.01), scratch: ScratchContext.OfThread, candidate: out var corner));
        Assert.True(condition: field!.Probe(position: corner.Point, distance: out var distance, gradient: out _, material: out _));
        Assert.InRange(actual: ((double)distance), high: 0.0002, low: -0.0002);
        Assert.InRange(((double)(corner.Point.X / s)), cornerLow, cornerHigh);
        Assert.True(condition: colliders.TryNearestSurfaceAlongDirection(origin: (V(x: 0, y: 2.2, z: 0) * s), direction: -FixedVector3.UnitY,
            maxDistance: Q(value: 2), assistHalfAngle: Q(value: 0.01), scratch: ScratchContext.OfThread, candidate: out var face));
        Assert.Equal((Q(value: 2) * s), face.Point.Y);
    }
    [InlineData(0.001f)]
    [InlineData(0.04f)]
    [InlineData(0.1f)]
    [InlineData(1f)]
    [InlineData(2f)]
    [Theory]
    public void AChamferColliderStaysInsideTheDrawnSolid(float chamfer) {
        var definition = Document(chamfer: chamfer);
        var colliders = WorldColliderSet.Build(definition: definition);

        Assert.True(condition: WorldSolidField.TryBuild(definition: definition, built: out var field, reason: out var reason), userMessage: reason);

        for (var x = -1; (x <= 1); x++) {
            for (var y = -1; (y <= 1); y++) {
                for (var z = -1; (z <= 1); z++) {
                    if ((x == 0) && (y == 0) && (z == 0)) { continue; }
                    var probe = V(x: (x * 3), y: (y * 3), z: (z * 3));

                    Assert.True(condition: colliders.TryNearestSurfaceAlongDirection(origin: probe, direction: -probe,
                        maxDistance: Q(value: 6), assistHalfAngle: FixedQ4816.Pi, scratch: ScratchContext.OfThread, candidate: out var surface));
                    Assert.True(condition: field!.Probe(position: surface.Point, distance: out var distance, gradient: out _, material: out _));
                    Assert.InRange(actual: ((double)distance), high: 0.0002, low: -0.0002);
                }
            }
        }
    }
    [InlineData(0.1f, 2f)]
    [InlineData(1f, 2f)]
    [InlineData(2f, 10f)]
    [Theory]
    public void AChamferKeepsItsSurvivingFlatFacePlanes(float chamfer, float width) {
        var definition = Document(chamfer: chamfer, halfExtents: new Vector3(x: width, y: 2f, z: width));
        var colliders = WorldColliderSet.Build(definition: definition);
        var normal = FixedVector3.UnitY;
        var origin = V(x: 0, y: 3, z: 0);

        Assert.True(condition: colliders.TryNearestSurfaceAlongDirection(origin: origin, direction: -normal,
            maxDistance: Q(value: 2), assistHalfAngle: Q(value: 0.01), scratch: ScratchContext.OfThread, candidate: out var face));
        Assert.Equal(Q(value: 2), face.Point.Y);
        var position = V(x: 0, y: 1.99, z: 0);
        var velocity = -FixedVector3.UnitY;
        var volume = new Puck.Physics.FixedBodyColliderVolume(Kind: Puck.Physics.FixedBodyColliderKind.Sphere,
            Center: V(x: 0, y: 0.1, z: 0), Endpoint: FixedVector3.Zero, HalfExtents: FixedVector3.Zero,
            Radius: Q(value: 0.1), Rotation: FixedQuaternion.Identity);
        var result = colliders.Resolve(position: ref position, velocity: ref velocity, orientation: FixedQuaternion.Identity,
            volumes: [volume], up: normal, scratch: ScratchContext.OfThread);

        Assert.True(condition: result.Grounded);
        Assert.InRange(actual: ((double)position.Y), low: 2, high: 2.021);
    }
    [Fact]
    public void TheCircularCylinderStillHasItsExactSurface() {
        var colliders = WorldColliderSet.Build(definition: Document(type: SdfSolidPrimitive.Cylinder));

        Assert.Equal(1, colliders.CylinderCount);
        Assert.True(condition: colliders.TryNearestSurfaceAlongDirection(origin: V(x: 3, y: 0, z: 3), direction: V(x: -1, y: 0, z: -1),
            maxDistance: Q(value: 3), assistHalfAngle: Q(value: 0.01), scratch: ScratchContext.OfThread, candidate: out var rim));
        Assert.InRange(((double)rim.Point.Length), 1.9999, 2.0001);
        Assert.InRange(((double)rim.Point.X), 1.4141, 1.4143);
    }
    [InlineData(0.25f, 0.045f, 0.25f, 0f)]
    [InlineData(0.035f, 0.25f, 0.23f, 8f)]
    [Theory]
    public void TheChairSeatAndBackFollowTheirExponentFourSolid(float x, float y, float z, float angle) {
        var definition = Document(type: SdfSolidPrimitive.Superellipsoid, halfExtents: new Vector3(x: x, y: y, z: z), exponent: 4,
            rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ((angle * MathF.PI) / 180)));
        var set = WorldColliderSet.Build(definition: definition);
        var collider = Assert.Single(collection: set.DiagnosticColliders).Collider;

        Assert.Equal(Puck.Physics.FixedStaticColliderKind.Superellipsoid, collider.Kind);
        Assert.True(condition: WorldSolidField.TryBuild(definition, out var field, out var reason), userMessage: reason);
        // The probe measures the Euclidean distance to the drawn solid, which the collider's numerical budget bounds.
        var budget = WorldDiagnosticGeometry.Numerical(collider: collider);

        foreach (var point in WorldDiagnosticGeometry.SurfaceSamples(collider: collider, token: TestContext.Current.CancellationToken)) {
            Assert.True(condition: field!.Probe(FixedVector3.FromVector3(value: point), out var distance, out _, out _));
            Assert.InRange(actual: ((double)distance), high: budget, low: -budget);
        }
    }
    // A round capsule collides as the rounded box around its segment, which runs 0.5·scale.y up its own Y from its
    // position at the placement's exact scale: a hair-thin, 64 m segment ends where the drawn one does at 0.75 and 0.5,
    // and a tilted branch keeps its direction.
    [InlineData(0.0001f, 128f, 0.75f, 0f)]
    [InlineData(0.0001f, 128f, 0.5f, 0f)]
    [InlineData(0.13f, 2.1f, 1.0843f, 41f)]
    [Theory]
    public void ACapsuleCollidesAsItsDrawnSegment(float radius, float length, float scale, float angle) {
        var definition = Document(type: SdfSolidPrimitive.Capsule, halfExtents: new Vector3(x: radius, y: length, z: radius), scale: scale,
            rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ((angle * MathF.PI) / 180)));
        var collider = Assert.Single(collection: WorldColliderSet.Build(definition: definition).DiagnosticColliders).Collider;

        Assert.Equal(Puck.Physics.FixedStaticColliderKind.RoundedBox, collider.Kind);
        Assert.True(condition: WorldSolidField.TryBuild(definition, out var field, out var reason), userMessage: reason);
        var budget = WorldDiagnosticGeometry.Numerical(collider: collider);

        foreach (var point in WorldDiagnosticGeometry.SurfaceSamples(collider: collider, token: TestContext.Current.CancellationToken)) {
            Assert.True(condition: field!.Evaluator.TryDistance(FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point)), out var distance, out _));
            Assert.InRange(actual: ((double)distance), high: budget, low: -budget);
        }

        // The collider's far end is the drawn one's: the segment's end plus the radius along the capsule's own axis, the
        // shape's rotation applied as authored, since a creation is authored in the engine's frame.
        var axis = Vector3.Transform(value: Vector3.UnitY, rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, ((angle * MathF.PI) / 180)));
        var end = (axis * (((0.5f * length) + radius) * scale));
        var support = collider.SupportPoint(direction: FixedVector3.FromVector3(value: axis));

        Assert.InRange(actual: ((double)Vector3.Dot(vector1: support.ToVector3(), vector2: axis)), high: (end.Length() + 0.001), low: (end.Length() - 0.001));
    }
    [InlineData(0.1f, 0f)]
    [InlineData(0f, 0.1f)]
    [Theory]
    public void ARimmedCylinderCollidesAsItsDrawnSolid(float chamfer, float rounding) {
        var definition = Document(type: SdfSolidPrimitive.Cylinder, chamfer: chamfer, rounding: rounding);
        var row = Assert.Single(collection: WorldColliderSet.Build(definition: definition).DiagnosticColliders);
        var budget = new WorldDiagnosticBudget(0, 0, WorldDiagnosticGeometry.Numerical(collider: row.Collider));

        Assert.Equal(Puck.Physics.FixedStaticColliderKind.Cylinder, row.Collider.Kind);
        Assert.True(condition: WorldSolidField.TryBuild(definition, out var field, out var reason), userMessage: reason);
        // Every witness, the face centres and the rim's cut or fillet alike, lies on the drawn surface within arithmetic.
        foreach (var point in WorldDiagnosticGeometry.SurfaceSamples(collider: row.Collider, token: TestContext.Current.CancellationToken)) {
            Assert.True(condition: field!.Probe(FixedVector3.FromVector3(value: point), out var distance, out _, out _));
            Assert.Null(@object: WorldDiagnosticGeometry.ClassifyBoundary(budget: budget, separation: ((double)distance)));
        }
    }
    // A solid screen turned off the world axes collides as the slab it draws, not as that slab's world-axis bounds: every
    // witness of its collider lies on the field provider's slab, and a point the bounds would hold lies clear of it.
    [InlineData(30f, 0f, 0f)]
    [InlineData(30f, 0.05f, 0.02f)]
    [InlineData(-120f, 0.05f, 0f)]
    [Theory]
    public void ATurnedSolidScreenCollidesAsItsDrawnSlab(float yawDegrees, float round, float margin) {
        var yaw = ((yawDegrees * MathF.PI) / 180f);
        var right = new Vector3(x: MathF.Cos(x: yaw), y: 0f, z: -MathF.Sin(x: yaw));
        var tilt = Quaternion.CreateFromAxisAngle(axis: right, angle: 0.3f);
        var up = Vector3.Transform(value: Vector3.UnitY, rotation: tilt);
        var definition = Fixtures.BuildGradientUpDocument(gradientUp: false) with {
            PlacementRowsRaw = [],
            ScreensRaw = [new WorldScreen(Index: 0, Origin: new Vector3(x: 1f, y: 2f, z: -1f), Right: right, Up: up,
                HalfWidth: 1.2f, HalfHeight: 0.7f, HalfDepth: 0.08f, Round: round, Source: new WorldScreenSource.None(),
                Route: WorldScreenRoute.Passive, Solid: new WorldSolid(Margin: margin))],
        };
        var row = Assert.Single(collection: WorldColliderSet.Build(definition: definition).DiagnosticColliders);
        var collider = row.Collider;
        var budget = new WorldDiagnosticBudget(0, 0, (WorldDiagnosticGeometry.Numerical(collider: collider) + 0.0005));

        Assert.NotEqual(Puck.Physics.FixedStaticColliderKind.AxisAlignedBox, collider.Kind);
        Assert.True(condition: WorldSolidField.TryBuild(definition, out var field, out var reason), userMessage: reason);
        foreach (var point in WorldDiagnosticGeometry.SurfaceSamples(collider: collider, token: TestContext.Current.CancellationToken)) {
            Assert.True(condition: field!.Probe(FixedVector3.FromVector3(value: point), out var distance, out _, out _));
            Assert.Null(@object: WorldDiagnosticGeometry.ClassifyBoundary(budget: budget, separation: ((double)distance)));
        }
        // A corner of the world-axis bounds, well off the turned slab.
        var normal = Vector3.Normalize(value: Vector3.Cross(vector1: right, vector2: up));
        var center = (new Vector3(x: 1f, y: 2f, z: -1f) - (normal * 0.08f));
        var bounds = collider.WorldHalfExtent()!.Value.ToVector3();

        Assert.True(condition: (WorldDiagnosticGeometry.SignedDistance(collider: collider, point: (center + (bounds * 0.95f))) > 0.1));
    }
}
