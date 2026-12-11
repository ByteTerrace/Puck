using System.Numerics;

using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>Unused render capacity must not widen a live program's masks or move surviving transform addresses.</summary>
public sealed class WorldCreationInstancesCompactionLawTests {
    // The rows another owner of the table holds before the pool takes any: the pool's slots are seats of the one space,
    // so its first lands past them.
    private const int SlotBase = 23;

    private static WorldCreationInstances Pool() {
        var seats = new Puck.SdfVm.SdfSlotSeats();

        _ = seats.Take(count: SlotBase, tag: "other");
        return new WorldCreationInstances(seats: seats);
    }

    private static WorldPrototype Creation(params ShapeDocument[] shapes) {
        var canonical = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: "compact",
                Palette: [new(
                        "#AA7755",
                        null,
                        null,
                        null
                    )],
                Shapes: shapes,
                Frames: null
            ),
            source: "compact"
        );

        return new WorldPrototype(
            Id: "compact",
            Document: canonical.Document,
            HashRaw: canonical.Hash
        );
    }
    // A creation whose frame poses `mover` at `position`: the shape has a writer, so the creation is not rigid and its
    // body is pooled, the mover riding a slot of its own.
    private static WorldPrototype MovedByAFrame(ShapeDocument mover, Vector3 position, params ShapeDocument[] shapes) {
        var creation = Creation(shapes);
        var canonical = CreationCanonicalizer.Canonicalize(
            document: creation.Document with {
                Frames = [new FrameDocument(
                    Name: "move",
                    Transforms: [new FrameTransformDocument(
                        Id: mover.Id,
                        Position: position,
                        Rotation: Quaternion.Identity
                    )]
                )],
            },
            source: "compact"
        );

        return new WorldPrototype(
            Id: creation.Id,
            Document: canonical.Document,
            HashRaw: canonical.Hash
        );
    }
    private static SdfProgram Emit(WorldCreationInstances pool) {
        var builder = new SdfProgramBuilder();

        pool.Emit(
            builder: builder,
            colors: WorldBakedColors.Of(definition: Fixtures.BuildGradientUpDocument(gradientUp: false))
        );
        return builder.Build();
    }
    private static void Reconcile(WorldCreationInstances pool, WorldPrototype creation, params int[] bodies) => pool.Reconcile(placementFrames: WorldPlacementFrameCompilation.Compile(placements: [], worldSeed: 0UL),
        placements: [],
        creations: [creation],
        dynamics: [],
        bodyStamps: bodies.Select(selector: body => new WorldCreationInstances.BodyStamp(
            BodyIndex: body,
            Creation: creation,
            Scale: 1f,
            Look: WorldLook.Implicit
        )).ToArray()
    );
    private static ShapeDocument Shape(int id, int? group = null, SdfBlendOp blend = SdfBlendOp.Union) => new(
        Id: id,
        Name: $"part-{id}",
        Type: SdfSolidPrimitive.Box,
        Position: new Vector3(
            x: (id * 0.1f),
            y: 0f,
            z: 0f
        ),
        Rotation: Quaternion.Identity,
        Scale: new Vector3(value: 0.1f),
        Material: 0,
        Blend: blend,
        Smooth: 0f,
        Group: group
    );

    [Fact]
    public void AFrameMovingAUnionMemberIsIncludedInTheBound() {
        var pool = Pool();
        var first = Shape(
            id: 0,
            group: 7
        );
        var second = Shape(
            id: 1,
            group: 7
        );
        var creation = MovedByAFrame(
            mover: second,
            position: new Vector3(
                x: 2f,
                y: 0f,
                z: 0f
            ),
            first,
            second
        );

        Reconcile(
            pool,
            creation,
            0
        );
        var group = Assert.Single(collection: Emit(pool: pool).Instances);

        Assert.Equal(
            SlotBase,
            group.Slot
        );
        Assert.True(condition: (group.Radius >= 2.1f));
    }
    [Fact]
    public void ARemoteCutterDoesNotWidenTheGroupsSolidBound() {
        var pool = Pool();
        var solid = Shape(
            id: 0,
            group: 7
        ) with {
            Position = new Vector3(
            x: 0f,
            y: 8f,
            z: 0f
        ),
        };
        var cutter = Shape(
            blend: SdfBlendOp.Subtraction,
            group: 7,
            id: 1
        ) with {
            Position = new Vector3(
            x: 10f,
            y: 0f,
            z: 0f
        ),
            Scale = new Vector3(value: 2f),
        };

        // A third shape on a frame gives the creation part motion, so it is pooled; the solid and the cutter stay on the root.
        var mover = Shape(
            id: 2,
            group: 8
        );

        Reconcile(
            pool,
            MovedByAFrame(
                mover: mover,
                position: new Vector3(
                    x: 0f,
                    y: 0f,
                    z: 1f
                ),
                solid,
                cutter,
                mover
            ),
            0
        );
        var group = Assert.Single(collection: Emit(pool: pool).Instances, predicate: static instance => (instance.Slot == SlotBase));

        Assert.InRange(
            group.Radius,
            0.1f,
            0.3f
        );
    }
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [Theory]
    public void AnInhabitedAnimatedPlacementRendersOnlyThroughItsBody(bool inhabited, int expectedInstances) {
        var initial = Creation(Shape(0));
        var creation = new WorldPrototype(
            initial.Id,
            initial.Document with {
                Frames = [new FrameDocument(
                    Name: "pose",
                    // The frame lifts the shape off its authored pose, so the creation animates.
                    Transforms: [new FrameTransformDocument(
                            Id: 0,
                            Position: Vector3.UnitY,
                            Rotation: Quaternion.Identity
                        )]
                )],
            }
        );
        var row = new WorldPlacement(
            Id: "station",
            PrototypeId: creation.Id,
            Position: Vector3.Zero,
            YawDegrees: 0f,
            Scale: 1f,
            Inhabit: (inhabited
            ? new WorldPlacementInhabit(
                    Kit: "display",
                    Look: null,
                    Source: Puck.World.Protocol.IntentSource.Idle
                )
            : null)
        );
        var pool = Pool();
        var bodies = new[] { new WorldCreationInstances.BodyStamp(
            0,
            creation,
            1f,
            WorldLook.Implicit
        ) };

        pool.Reconcile(placementFrames: WorldPlacementFrameCompilation.Compile(placements: [row], worldSeed: 0UL),
            bodyStamps: bodies,
            creations: [creation],
            dynamics: [],
            placements: [row]
        );
        Assert.Equal(
            expectedInstances,
            Emit(pool: pool).Instances.Count
        );

        // Changing the row's ownership also retires an already-registered placement copy.
        pool.Reconcile(placementFrames: WorldPlacementFrameCompilation.Compile(placements: [row with { Inhabit = new WorldPlacementInhabit(
                    "display",
                    null,
                    Puck.World.Protocol.IntentSource.Idle
                ) }], worldSeed: 0UL),
            [row with { Inhabit = new WorldPlacementInhabit(
                    "display",
                    null,
                    Puck.World.Protocol.IntentSource.Idle
                ) }],
            [creation],
            [],
            bodies
        );
        Assert.Single(collection: Emit(pool: pool).Instances);
        pool.Reconcile(placementFrames: WorldPlacementFrameCompilation.Compile(placements: [row with { Inhabit = new WorldPlacementInhabit(
                    "display",
                    null,
                    Puck.World.Protocol.IntentSource.Idle
                ) }], worldSeed: 0UL),
            [row with { Inhabit = new WorldPlacementInhabit(
                    "display",
                    null,
                    Puck.World.Protocol.IntentSource.Idle
                ) }],
            [creation],
            [],
            []
        );
        Assert.Empty(collection: Emit(pool: pool).Instances);
    }
    [Fact]
    public void EmptyPoolEmitsNoGeometry() {
        var program = Emit(pool: Pool());

        Assert.Empty(collection: program.Instances);
        Assert.DoesNotContain(
            collection: program.Instructions,
            filter: instruction => (instruction.Op == SdfOp.ShapeBlend)
        );
    }
    [Fact]
    public void GroupsAndNewShapesUseAuthorSlotsWithoutPlaceholderInstances() {
        var pool = Pool();
        var shapes = new[] { Shape(
            id: 0,
            group: 7
        ), Shape(id: 1), Shape(
            blend: SdfBlendOp.Subtraction,
            group: 7,
            id: 2
        ) };

        Reconcile(
            pool,
            Creation(shapes),
            0
        );
        var initial = Emit(pool: pool);

        Assert.Single(collection: initial.Instances);
        Assert.Equal(SlotBase, initial.Instances[0].Slot);
        Reconcile(
            pool,
            Creation([.. shapes, Shape(id: 3)]),
            0
        );
        var grown = Emit(pool: pool);

        Assert.Single(collection: grown.Instances);
        Assert.Equal(SlotBase, grown.Instances[0].Slot);
        Assert.Equal(
            1,
            grown.InstanceMaskWordCount
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void OnlyMembersSharingTheSameRigidMotionUseATightBound(bool inheritMotion) {
        var pool = Pool();
        var first = Shape(
            id: 0,
            group: 7
        ) with {
            Swings = [new ShapeSwingDocument(
                Amplitude: 0.7f,
                Axis: Vector3.UnitZ,
                Driver: "sway",
                Pivot: Vector3.Zero
            )],
        };
        var second = Shape(
            id: 1,
            group: 7
        ) with {
            Parent = (inheritMotion
            ? first.Name!.Value
            : null),
        };
        var template = Creation(Shape(id: 0));
        var canonical = CreationCanonicalizer.Canonicalize(
            document: template.Document with {
                Shapes = [first, second],
                Drivers = [new CreationDriverDocument(
                    Name: "sway",
                    Signal: CreationDriverDocument.SignalTime,
                    Cadence: 1f
                )],
            },
            source: "compact"
        );

        Reconcile(
            pool,
            new WorldPrototype(
                Id: template.Id,
                Document: canonical.Document,
                HashRaw: canonical.Hash
            ),
            0
        );
        var group = Assert.Single(collection: Emit(pool: pool).Instances);

        Assert.Equal(
            (inheritMotion
            ? (SlotBase + 1)
            : SlotBase),
            group.Slot
        );
    }
    // A body leaving moves no other body's slots and lays nothing out again, and a body of the same size coming back
    // takes the slots it left; another owner of the table taking rows meanwhile moves none of them either.
    [Fact]
    public void ABodyLeavingOrComingMovesNoOtherBodysSlots() {
        var pool = Pool();
        var mover = Shape(id: 1, group: 7);
        var creation = MovedByAFrame(mover: mover, position: new Vector3(x: 2f, y: 0f, z: 0f), Shape(id: 0, group: 7), mover);

        Reconcile(pool, creation, 0, 1, 2);
        var all = Emit(pool: pool).Instances.Select(selector: static instance => instance.Slot).ToArray();
        var reserved = pool.Seats.End;

        Assert.Equal(expected: 3, actual: all.Distinct().Count());
        Reconcile(pool, creation, 0, 2);
        Assert.Equal(expected: [all[0], all[2]], actual: Emit(pool: pool).Instances.Select(selector: static instance => instance.Slot).ToArray());
        Assert.Equal(expected: reserved, actual: pool.Seats.End);
        Reconcile(pool, creation, 0, 1, 2);
        Assert.Equal(expected: all.Order().ToArray(), actual: Emit(pool: pool).Instances.Select(selector: static instance => instance.Slot).Order().ToArray());
        Assert.Equal(expected: reserved, actual: pool.Seats.End);
        _ = pool.Seats.Take(count: 64, tag: "other");
        Reconcile(pool, creation, 0, 1, 2, 3);
        var joined = Emit(pool: pool).Instances.Select(selector: static instance => instance.Slot).ToHashSet();

        Assert.Equal(expected: 4, actual: joined.Count);
        Assert.Subset(joined, all.ToHashSet());
    }
}
