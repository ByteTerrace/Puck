using System.Numerics;

using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>Scenery drivers animate without borrowing an inhabitant's facts or duplicating static geometry.</summary>
public sealed class PlacementDriverLawTests {
    [Fact]
    public void AnAnimatedRootUsesItsResolvedParentFrame() {
        var creation = CreationDomainParentLawTests.Prototype(document: CreationDomainParentLawTests.FollowRig());
        var parent = new WorldPlacement("anchor", creation.Id, new Vector3(x: 10, y: 2, z: 3), 90, 1);
        var child = new WorldPlacement("animated", creation.Id, new Vector3(x: 2, y: 0, z: 0), 15, 1, Parent: parent.Id);
        var definition = CreationDomainParentLawTests.Definition(creation) with { PlacementRowsRaw = [parent, child] };
        var pool = new WorldCreationInstances();

        pool.Reconcile(definition.PlacementFrames, [child], [creation], [], []);
        var client = ClientFixtures.Client(definition: definition);
        var transforms = new DynamicTransform[pool.DynamicSlotCount];

        CreationDomainParentLawTests.Advance(client: client, pool: pool, tick: 1, transforms: transforms);
        Assert.Equal(definition.PlacementFrames[child.Id].Position, transforms[0].Position);
    }
    [Fact]
    public void DriverOnlyPlacementCannotBypassAnimatedDistributionRestrictions() {
        var document = CreationDomainParentLawTests.FollowRig() with {
            Drivers = [new CreationDriverDocument(
                Name: "sway",
                Signal: "time",
                Cadence: 1f
            )],
        };
        var creation = CreationDomainParentLawTests.Prototype(document: document);
        var placement = new WorldPlacement(
            "grass",
            creation.Id,
            Vector3.Zero,
            0f,
            1f,
            Distribution: new WorldDistribution(
                Region: new WorldDistributionRegion.Noise(
                    CellSize: 1f,
                    Depth: 10,
                    Frequency: 4,
                    Octaves: 1,
                    Seed: 3u,
                    Threshold: 0.4f,
                    Width: 10
                ),
                Fill: new WorldSequence(
                    Name: WorldSequence.None,
                    Offset: 0,
                    Step: 0f
                )
            )
        );
        var definition = Fixtures.BuildDocument() with {
            CreationsRaw = [creation],
            PlacementRowsRaw = [placement],
        };

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: definition,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            expectedSubstring: "distribution/mirror facets are static-stamp-only"
        );
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: definition with { PlacementRowsRaw = [placement with { Distribution = null }] },
                reason: out reason
            ),
            userMessage: reason
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void UninhabitedTimeDriverMovesOnlyWhenItsOwnGateHolds(bool requireGrounded) {
        var shape = new ShapeDocument(
            Id: 0,
            Name: "blade",
            Type: SdfSolidPrimitive.Box,
            Position: Vector3.UnitY,
            Rotation: Quaternion.Identity,
            Scale: new Vector3(
                x: .05f,
                y: 1f,
                z: .01f
            ),
            Material: 0,
            Blend: SdfBlendOp.Union,
            Smooth: 0f,
            Group: null,
            Swings: [new ShapeSwingDocument(
                    Driver: "wind",
                    Pivot: Vector3.Zero,
                    Axis: Vector3.UnitZ,
                    Amplitude: .5f
                )]
        );
        var creation = CreationDomainParentLawTests.Prototype(document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema,
            Name: "wind",
            Palette: [new(
                    "#779944",
                    null,
                    null,
                    null
                )],
            Shapes: [shape],
            Frames: null,
            Drivers: [new CreationDriverDocument(
                    Name: "wind",
                    Signal: "time",
                    Cadence: 1f,
                    When: (requireGrounded
            ? ["Grounded"]
            : null),
                    BlendInSeconds: 0f
                )]
        ));
        var placement = new WorldPlacement(
            "grass",
            creation.Id,
            new Vector3(
                x: 3f,
                y: 0f,
                z: 4f
            ),
            0f,
            1f
        );

        Assert.True(condition: WorldPlacementStamper.IsAnimated(creation: creation));
        Assert.False(condition: WorldPlacementStamper.IsStaticStamp(
            creation: creation,
            placement: placement
        ));
        Assert.Equal(
            0,
            WorldPlacementStamper.StaticStampInstances(
                definition: new WorldDefinition(CreationsRaw: [creation]) { PlacementRowsRaw = [placement] },
                placements: [placement]
            )
        );
        var pool = new WorldCreationInstances();

        pool.Reconcile(placementFrames: WorldPlacementFrameCompilation.Compile(placements: [placement], worldSeed: 0UL),
            bodyStamps: [],
            creations: [creation],
            dynamics: [],
            placements: [placement]
        );
        var definition = CreationDomainParentLawTests.Definition(creation);
        var client = ClientFixtures.Client(definition: definition);
        var transforms = new DynamicTransform[pool.DynamicSlotCount];

        CreationDomainParentLawTests.Advance(
            client: client,
            pool: pool,
            tick: 1,
            transforms: transforms
        );
        var root = transforms[0];

        Assert.True(condition: WorldAnchorPoses.TryPlacement(placementId: "grass", shapeId: 0, source: client, stamps: pool, pose: out var initialPose));
        var initial = initialPose.Position;

        for (ulong tick = 2; (tick <= 31); tick++) {
            CreationDomainParentLawTests.Advance(
                client: client,
                pool: pool,
                tick: tick,
                transforms: transforms
            );
        }
        Assert.Equal(
            root.Position,
            transforms[0].Position
        );
        Assert.Equal(
            root.Orientation,
            transforms[0].Orientation
        );
        Assert.True(condition: WorldAnchorPoses.TryPlacement(placementId: "grass", shapeId: 0, source: client, stamps: pool, pose: out var currentPose));
        var current = currentPose.Position;
        var movement = Vector3.Distance(value1: initial, value2: current);

        if (requireGrounded) {
            // The fixture has a grounded body, but this placement does not ride it.
            Assert.InRange(
                actual: movement,
                high: 1e-6f,
                low: 0f
            );
        } else {
            Assert.InRange(
                actual: movement,
                high: .5f,
                low: .1f
            );
        }
    }
}
