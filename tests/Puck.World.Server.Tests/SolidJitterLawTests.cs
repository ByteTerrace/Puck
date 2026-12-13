using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Solid hashed jitter placements — bounded analytic expansion and field-backed 3×3×3 evaluation — collide
/// identically across both physics providers.</summary>
public sealed class SolidJitterLawTests {
    private static WorldDefinition BuildJitterWorld(bool fieldProvider, DocumentVector3? limit, float tumble = 0.1f, bool holdable = true) {
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var jitter = new ShapeDomainOp.Jitter(
            Spacing: new Vector3(x: 6f, y: 100f, z: 6f),
            Amount: 1.5f,
            Seed: 17u,
            Tumble: tumble,
            MaterialVariants: 0,
            Flavor: SdfNoiseFlavor.Blue,
            Origin: null,
            Limit: limit
        );
        var creationDoc = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: "jitter_boulders",
                Palette: null,
                Shapes: [
                    new ShapeDocument(
                        Id: 0,
                        Name: "boulder",
                        Type: SdfSolidPrimitive.Box,
                        Position: Vector3.Zero,
                        Rotation: Quaternion.Identity,
                        Scale: new Vector3(x: 0.7f, y: 0.4f, z: 0.7f),
                        Material: 0,
                        Blend: SdfBlendOp.Union,
                        Smooth: 0f,
                        Group: 0,
                        Domain: [jitter]
                    ),
                ],
                Frames: null
            ),
            source: "jitter_boulders"
        );
        var creation = new WorldPrototype(Id: "jitter_boulders", Document: creationDoc.Document, HashRaw: creationDoc.Hash);

        return (source with {
            CollisionRaw = (source.Collision with {
                DefaultHold = holdable,
                Requirements = (fieldProvider ? [WorldContactRequirement.SmoothUnionContact] : []),
            }),
            CreationsRaw = [creation],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "jitter_field",
                    PrototypeId: "jitter_boulders",
                    Position: new Vector3(x: 0f, y: 1.5f, z: 0f),
                    YawDegrees: 0f,
                    Scale: 1f,
                    Grip: (holdable ? new WorldPlacementGrip(Holdable: true) : null),
                    Solid: new WorldSolid(Margin: 0f)
                ),
            ],
        });
    }
    private static IContactField BuildContactProvider(WorldDefinition definition, bool fieldProvider) {
        if (!fieldProvider) {
            return WorldColliderSet.Build(definition: definition);
        }

        Assert.True(condition: WorldSolidField.TryBuild(definition: definition, built: out var solidField, reason: out var buildReason), userMessage: buildReason);

        return solidField!;
    }

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void BoundedSmallJitterExpandsAndCollidesOnBothProviders(bool fieldProvider) {
        var definition = BuildJitterWorld(fieldProvider: fieldProvider, limit: new Vector3(x: 1f, y: 0f, z: 1f));

        Assert.True(condition: WorldDefinitionValidator.TryValidate(definition: definition, reason: out var reason, neighbours: null), userMessage: reason);

        SdfCellJitterMath.CellTransform(
            cellX: 1,
            cellY: 0,
            cellZ: -1,
            amount: FixedQ4816.FromDouble(value: 1.5),
            seed: 17u,
            tumble: FixedQ4816.FromDouble(value: 0.1),
            flavor: SdfNoiseFlavor.Blue,
            centerOffset: out var offset,
            rotation: out _,
            materialHash: out _
        );

        var copyCenter = (new FixedVector3(
            X: FixedQ4816.FromInteger(value: 6L),
            Y: FixedQ4816.FromDouble(value: 1.5),
            Z: FixedQ4816.FromInteger(value: -6L)
        ) + offset);
        var contact = BuildContactProvider(definition: definition, fieldProvider: fieldProvider);

        Assert.True(condition: contact.TryHoldableSurfaceAlongDirection(
            origin: (copyCenter + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 3L), Z: FixedQ4816.Zero)),
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 6L),
            girth: FixedQ4816.FromDouble(value: 0.1),
            candidate: out var hit,
            grantedByOverride: out var granted,
            scratch: ScratchContext.OfThread
        ));
        Assert.True(condition: granted);
        Assert.InRange(actual: ((double)hit.Point.Y), low: (((double)copyCenter.Y) + 0.25), high: (((double)copyCenter.Y) + 0.55));

        // Outside the (1, 0, 1) cell limit there must be no copy at cell (3, 0, 0).
        Assert.False(condition: contact.TryHoldableSurfaceAlongDirection(
            origin: new FixedVector3(X: FixedQ4816.FromInteger(value: 18L), Y: FixedQ4816.FromInteger(value: 5L), Z: FixedQ4816.Zero),
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 10L),
            girth: FixedQ4816.FromDouble(value: 0.1),
            candidate: out _,
            grantedByOverride: out _,
            scratch: ScratchContext.OfThread
        ));

        using var fixture = Fixtures.FreshServer(definition: definition);
        var body = fixture.JoinSeat(slot: 0);

        body.Pose(
            pitchRadians: 0f,
            rollRadians: 0f,
            x: ((float)copyCenter.X),
            y: ((float)(copyCenter.Y + FixedQ4816.FromDouble(value: 0.6))),
            yawRadians: 0f,
            z: ((float)copyCenter.Z)
        );

        for (var i = 0; (i < 40); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: (((double)hit.Point.Y) - 0.05), high: (((double)hit.Point.Y) + 0.15));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void LargeLimitFieldBackedJitterCollidesPastRigidExpansionBudget(bool fieldProvider) {
        // (10*2+1)^2 = 441 copies > DefaultCopyBudget (64) -> field-backed SdfJitterContactField.
        var definition = BuildJitterWorld(fieldProvider: fieldProvider, limit: new Vector3(x: 10f, y: 0f, z: 10f));

        Assert.True(condition: WorldDefinitionValidator.TryValidate(definition: definition, reason: out var reason, neighbours: null), userMessage: reason);

        SdfCellJitterMath.CellTransform(
            cellX: 6,
            cellY: 0,
            cellZ: -5,
            amount: FixedQ4816.FromDouble(value: 1.5),
            seed: 17u,
            tumble: FixedQ4816.FromDouble(value: 0.1),
            flavor: SdfNoiseFlavor.Blue,
            centerOffset: out var offset,
            rotation: out _,
            materialHash: out _
        );

        var copyCenter = (new FixedVector3(
            X: FixedQ4816.FromInteger(value: 36L),
            Y: FixedQ4816.FromDouble(value: 1.5),
            Z: FixedQ4816.FromInteger(value: -30L)
        ) + offset);
        var contact = BuildContactProvider(definition: definition, fieldProvider: fieldProvider);

        Assert.True(condition: contact.TryHoldableSurfaceAlongDirection(
            origin: (copyCenter + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 3L), Z: FixedQ4816.Zero)),
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 6L),
            girth: FixedQ4816.FromDouble(value: 0.1),
            candidate: out var hit,
            grantedByOverride: out var granted,
            scratch: ScratchContext.OfThread
        ));
        Assert.True(condition: granted);
        Assert.InRange(actual: ((double)hit.Point.Y), low: (((double)copyCenter.Y) + 0.25), high: (((double)copyCenter.Y) + 0.55));

        using var fixture = Fixtures.FreshServer(definition: definition);
        var body = fixture.JoinSeat(slot: 0);

        body.Pose(
            pitchRadians: 0f,
            rollRadians: 0f,
            x: ((float)copyCenter.X),
            y: ((float)(copyCenter.Y + FixedQ4816.FromDouble(value: 0.6))),
            yawRadians: 0f,
            z: ((float)copyCenter.Z)
        );

        for (var i = 0; (i < 40); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: (((double)hit.Point.Y) - 0.05), high: (((double)hit.Point.Y) + 0.15));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void UnboundedFieldBackedJitterCollidesAcrossDistantCells(bool fieldProvider) {
        var definition = BuildJitterWorld(fieldProvider: fieldProvider, limit: null, tumble: 0.45f);

        Assert.True(condition: WorldDefinitionValidator.TryValidate(definition: definition, reason: out var reason, neighbours: null), userMessage: reason);

        SdfCellJitterMath.CellTransform(
            cellX: 25,
            cellY: 0,
            cellZ: 18,
            amount: FixedQ4816.FromDouble(value: 1.5),
            seed: 17u,
            tumble: FixedQ4816.FromDouble(value: 0.45),
            flavor: SdfNoiseFlavor.Blue,
            centerOffset: out var offset,
            rotation: out _,
            materialHash: out _
        );

        var copyCenter = (new FixedVector3(
            X: FixedQ4816.FromInteger(value: 150L),
            Y: FixedQ4816.FromDouble(value: 1.5),
            Z: FixedQ4816.FromInteger(value: 108L)
        ) + offset);
        var contact = BuildContactProvider(definition: definition, fieldProvider: fieldProvider);

        Assert.True(condition: contact.TryHoldableSurfaceAlongDirection(
            origin: (copyCenter + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 4L), Z: FixedQ4816.Zero)),
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 8L),
            girth: FixedQ4816.FromDouble(value: 0.1),
            candidate: out var rayHit,
            grantedByOverride: out var granted,
            scratch: ScratchContext.OfThread
        ));
        Assert.True(condition: granted);
        Assert.InRange(actual: ((double)rayHit.Point.Y), low: (((double)copyCenter.Y) - 0.1), high: (((double)copyCenter.Y) + 0.9));

        Assert.True(condition: contact.TryNearestSurfaceAlongDirection(
            origin: (copyCenter + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 4L), Z: FixedQ4816.Zero)),
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 8L),
            assistHalfAngle: FixedQ4816.FromDouble(value: 0.8),
            candidate: out var nearHit,
            scratch: ScratchContext.OfThread
        ));
        Assert.InRange(actual: ((double)nearHit.Point.Y), low: (((double)copyCenter.Y) - 0.1), high: (((double)copyCenter.Y) + 1.0));
    }
}
