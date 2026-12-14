using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

// These tests drain the process-wide idle list and read the shared restore counters.
[Collection(ProcessWorkCollection.Name)]
public sealed class SdfMeshLibraryLawTests {
    [Fact]
    public void ACacheClaimMovesItsPayloadBetweenCachedAndLive() {
        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator());
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0012ul);
        var mesh = library.Store(geometry: geometry, materials: [10, 20], mesh: Piece(offset: 0f, skinned: false));
        var held = library.Account.Read();

        mesh.Release();
        var cached = library.Account.Read();
        Assert.True(cached.Cached > held.Cached);
        Assert.Equal(held.Live - cached.Live, cached.Cached - held.Cached);
        Assert.True(library.TryTake(geometry: geometry, materials: [10, 20], mesh: out var live));
        try {
            Assert.Same(mesh, live);
            Assert.Equal(held.Cached, library.Account.Read().Cached);
        } finally { live.Release(); }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1048576L)]
    public void AClaimSurvivesEvictionAndAnotherResidencyTakesTheSamePayload(long budget) {
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-share-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: true, Hash: 0x5EED_0010ul);
        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), byteBudget: budget, store: store);
        var original = library.Store(form: 11, geometry: geometry, identity: 7, materials: [10, 20], mesh: Piece(offset: 0f, skinned: false));

        try {
            library.Account.TrimCaches();
            Assert.Equal(expected: 0L, actual: library.RetainedBytes);
            Assert.True(condition: library.TryTakeForm(form: 11, identity: 7, materials: [10, 20], mesh: out var dynamicMesh));
            try { Assert.Same(expected: original, actual: dynamicMesh); } finally { dynamicMesh.Release(); }
            library.Account.TrimCaches();
            Assert.True(condition: library.TryLoad(geometry: geometry, identity: 7, materials: [10, 20], mesh: out var other, refusal: out _, declined: out _));
            try { Assert.Same(expected: original, actual: other); } finally { other!.Release(); }
            Assert.True(library.TryTake(geometry: geometry, identity: 7, materials: [30, 40], mesh: out var renumbered));
            try {
                library.Account.TrimCaches();
                Assert.True(library.TryTake(geometry: geometry, identity: 7, materials: [30, 40], mesh: out var second));
                try { Assert.Same(renumbered, second); } finally { second.Release(); }
            } finally { renumbered.Release(); }
            Assert.Equal(0L, library.Cache.Read(kind: SdfMeshCache.DuplicateDecodes));
            Assert.True(condition: (library.RetainedBytes <= budget));
        } finally { original.Release(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ATemporaryRefusalLeavesOneRestorableMeshForTheNextFrame(bool pump, bool plane) {
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-retry-");
        var account = new Puck.Hosting.Jobs.MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30));
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes")) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0011ul);
        var original = library.Store(geometry: geometry, identity: 7, materials: [10, 20], mesh: Piece(offset: 0f, skinned: false));

        try {
            Vector3[] positions;

            using (var held = original.Hold()) { positions = held.Positions.ToArray(); }
            SdfMesh.ReleaseIdle(all: true);
            using var other = account.CreateOwner(memoryClass: Puck.Abstractions.Memory.MemoryClass.Workspace, name: "competing build");
            if (plane) {
                // One read can run alone, but an elastic destination still has to fit the host bar.
                account.SetHostBar(bytes: 1);
            } else {
                account.SetBudget(bytes: account.Headroom);
                Assert.True(condition: other.TryReserveWithin(patience: TimeSpan.Zero, peak: (1L << 20), reason: new Puck.Abstractions.Waiting.WaitReason(Subsystem: "law", WaitsFor: "room")));
            }
            if (pump) { Puck.Abstractions.Waiting.HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero); }
            try {
                using var pending = original.Hold();
                Assert.False(condition: pending.Readable);
                Assert.Equal(expected: 0L, actual: library.LostRevision);
                other.Dispose();
                if (plane) { account.SetHostBar(bytes: null); }
                Assert.True(condition: SpinWait.SpinUntil(condition: () => {
                    using var held = original.Hold();
                    return held.Readable && held.Positions.Span.SequenceEqual(positions);
                }, millisecondsTimeout: 10000));
                Assert.False(condition: pending.Readable);
                Assert.Equal(expected: 0L, actual: library.LostRevision);
                Assert.Contains(expectedSubstring: "mesh-frame-restore-waits=0", actualString: SdfMesh.DescribeRestores());
            } finally {
                if (pump) { Puck.Abstractions.Waiting.HostWaits.EndPump(); }
            }
        } finally { original.Release(); }
    }

    [Fact]
    public void TwoFactsWhosePayloadsShareTheirBytesKeyTwoGeometries() {
        // A glass group and a clamped opaque group of the same shapes: before facts were tagged, the glass marker and a
        // reach of the same bits appended the same four bytes, so the glass group could load the chunked opaque mesh.
        SdfMeshGeometry Of(Action<SdfMeshGeometryBuilder> append) {
            var geometry = new SdfMeshGeometryBuilder(dynamic: false);

            append(geometry);
            geometry.Seal();

            return geometry.Geometry;
        }

        var glass = Of(append: static geometry => geometry.AppendGlass());
        var reach = Of(append: static geometry => geometry.AppendReach(reach: BitConverter.UInt32BitsToSingle(value: 0x47_4C_41_53u)));

        Assert.NotEqual(actual: reach, expected: glass);
        Assert.NotEqual(expected: glass, actual: Of(append: static _ => { }));
        Assert.Equal(expected: glass, actual: Of(append: static geometry => geometry.AppendGlass()));
    }
    [Fact]
    public void BakeGroupsKeepTheirOwnDetailWhileSharingOneMotionSlot() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Vector3.One));

        for (var index = 0; (index < 2); index++) {
            builder.BeginInstanceDynamic(3, new Vector3(x: (index * 10), y: 0, z: 0), 1, detail: ((index == 0) ? 0.002f : 0), separateBake: true, boundInSlotFrame: true);
            builder.ResetPoint().TransformDynamic(slot: 3).Translate(offset: new Vector3(x: (index * 10), y: 0, z: 0)).Sphere(material: material, radius: 0.5f);
            builder.EndInstance();
        }
        var transforms = Enumerable.Repeat(new DynamicTransform(Vector3.Zero, Quaternion.Identity), 4).ToArray();

        transforms[3] = new DynamicTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (MathF.PI / 2)));
        var program = builder.Build();
        var groups = SdfMeshBakeGroup.Plan(program, transforms, 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector));

        Assert.Equal(2, groups.Count);
        Assert.All(groups, group => Assert.Equal(3, group.Slot));
        Assert.NotEqual(groups[0].Selector, groups[1].Selector);
        Assert.Equal(0.002f, groups[0].Detail);
        Assert.Equal(0, groups[1].Detail);
        Assert.True(condition: (groups[0].High.X < groups[1].Low.X));
        Assert.Equal(new Vector3(x: 9, y: -1, z: -1), groups[1].Low);
        Assert.Equal(new Vector3(x: 11, y: 1, z: 1), groups[1].High);
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake());

        // A grid lattice is bounded on the pool before it samples, so the batch read is the take once both groups offer one.
        var batch = bakeRun.TakeOffered(frame: new SdfFrame(Program: program, ProgramChanged: true, Time: 0, Views: []) { DynamicTransforms = transforms });

        Assert.All(batch.Lattices, lattice => Assert.Equal(3, lattice.FrameSlot));
    }
    // A body drawn at another size keys the skin poses of its own size, since its slots carry the scale and the bake reads
    // another slot in the group's own units; its geometry is its own size's until the scale crosses a rung.
    [Fact]
    public void AScaledBodyKeysTheGeometryOfItsOwnSize() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Vector3.One));

        builder.BeginInstanceDynamic(0, Vector3.Zero, 2);
        builder.ResetPoint().TransformDynamic(slot: 0).Box(halfExtents: new Vector3(value: 0.3f), round: 0f, material: material);
        builder.ResetPoint().TransformDynamic(slot: 1).Sphere(material: material, radius: 0.2f);
        builder.EndInstance();
        var program = builder.Build();
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);

        DynamicTransform[] Body(float scale) => [
            new DynamicTransform(new Vector3(x: 5, y: 0, z: 2), turn) { Scale = scale },
            new DynamicTransform((new Vector3(x: 5, y: 0, z: 2) + Vector3.Transform((new Vector3(x: 0, y: 0.6f, z: 0.1f) * scale), turn)), turn) { Scale = scale },
        ];
        SdfMeshBakeGroup Group(float scale) => SdfMeshBakeGroup.Plan(program, Body(scale: scale), 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)).Single(predicate: group => group.Dynamic);

        var full = Group(scale: 1f);
        var near = Group(scale: 1.01f);
        var quarter = Group(scale: 0.25f);

        // A size within half a step of the body's own takes no scale step and keys its geometry; a quarter size takes two
        // rungs' steps (SdfMeshTier.ScaleSteps), which state the bake's metre spacings in other units, so it keys another.
        Assert.Equal(full.Sealed, near.Sealed);
        Assert.Equal(-(2 * SdfMeshTier.StepsPerRung), quarter.ScaleSteps);
        Assert.Equal(4f, quarter.Metre);
        Assert.NotEqual(full.Sealed, quarter.Sealed);
        // Either way the skin poses are in the slot's own units.
        Assert.Equal(full.Geometry.Poses[1].Position, near.Geometry.Poses[1].Position);
        Assert.Equal(full.Geometry.Poses[1].Position, quarter.Geometry.Poses[1].Position);
        // A scale that is not positive reads as one.
        Assert.Equal(1f, SdfMeshGeometryBuilder.UnitsOf(transform: default));
        Assert.Equal(0.25f, SdfMeshGeometryBuilder.UnitsOf(transform: Body(scale: 0.25f)[0]));
    }
    [Fact]
    public void AnUnrepresentableSkinIsRefusedBeforeAnyBakeIsQueued() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Vector3.One));

        builder.BeginInstanceDynamic(0, Vector3.Zero, 1);
        for (var slot = 1; (slot <= 256); slot++) { builder.ResetPoint().TransformDynamic(slot: slot).Sphere(material: material, radius: 0.01f); }
        builder.EndInstance();
        var transforms = Enumerable.Repeat(new DynamicTransform(Vector3.Zero, Quaternion.Identity), 257).ToArray();
        var refusal = Assert.Throws<InvalidOperationException>(testCode: () => SdfMeshBakeGroup.Plan(builder.Build(), transforms, 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));

        Assert.Contains("instance 0", refusal.Message);
        Assert.Contains("256 skin members", refusal.Message);
    }

    private static readonly Vector2[] Triangle = [new(x: 0f, y: 0.5f), new(x: 0.5f, y: -0.5f), new(x: -0.5f, y: -0.5f)];

    [Fact]
    public void ByteBudgetEvictsOnlyTheOldestGeometryAndKeepsAMissDerivable() {
        var mesh = new SdfMesh(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, indices: new uint[] { 0, 1, 2 });
        using var library = new SdfMeshLibrary(byteBudget: (2 * mesh.StorageBytes));

        static SdfMeshGeometry Key(float x) {
            var builder = new SdfMeshGeometryBuilder(dynamic: false);
            var field = new SdfProgramBuilder();
            var material = field.AddMaterial(material: new SdfMaterial(Vector3.One));
            var program = field.ResetPoint().Translate(offset: new Vector3(x: x, y: 0, z: 0)).Sphere(material: material, radius: 1).Build();

            for (var index = 0; (index < program.Instructions.Count); index++) { builder.AppendInstruction(index: index, program: program, transforms: [], sampled: SdfSampledSet.Empty); }
            return builder.Geometry;
        }
        var first = Key(x: 0); var recent = Key(x: 1); var incoming = Key(x: 2);

        // Each store and take answers an owned claim, released here. A managed mesh has no claims that tell whether it
        // lives, so the cache keeps nothing of one it let go of and a take of it misses (SdfMeshLibrary.Revived counts
        // only native meshes taken back).
        static bool Takes(SdfMeshLibrary library, SdfMeshGeometry geometry) {
            if (!library.TryTake(geometry: geometry, materials: [], mesh: out var taken)) { return false; }
            taken.Release();
            return true;
        }

        // The budget counts each mesh's storage bytes: two meshes fit, and a third evicts the oldest alone.
        library.Store(geometry: first, materials: [], mesh: mesh).Release();
        library.Store(geometry: recent, materials: [], mesh: mesh).Release();
        library.Store(geometry: incoming, materials: [], mesh: mesh).Release();
        Assert.False(condition: Takes(geometry: first, library: library));
        Assert.True(condition: Takes(geometry: recent, library: library));
        Assert.True(condition: Takes(geometry: incoming, library: library));
        Assert.Equal((2 * mesh.StorageBytes), library.RetainedBytes);
        library.Store(geometry: first, materials: [], mesh: mesh).Release();
        Assert.True(condition: Takes(geometry: first, library: library));
        Assert.Equal(2, library.Count);
    }
    [Fact]
    public void OneBodyHashesAlikeInEveryProgramThatCarriesIt() {
        var crowded = Body(crowd: true, slot: 3, offset: Vector3.Zero);
        var alone = Body(crowd: false, slot: 7, offset: Vector3.Zero);

        var (crowdedGeometry, crowdedMaterials) = Geometry(instance: 1, program: crowded);
        var (aloneGeometry, aloneMaterials) = Geometry(instance: 0, program: alone);

        // Another palette numbering, slot and side-table offset leave the body's geometry alone; its
        // materials are the program's own.
        Assert.Equal(actual: aloneGeometry, expected: crowdedGeometry);
        Assert.True(condition: crowdedGeometry.Dynamic);
        Assert.Equal(actual: crowdedMaterials, expected: [1, 2]);
        Assert.Equal(actual: aloneMaterials, expected: [0, 1]);

        // Another surface is another geometry, and so is the same surface baked in world space.
        var other = new SdfMeshGeometryBuilder(dynamic: true);
        var world = new SdfMeshGeometryBuilder(dynamic: false);

        other.AppendInstance(instance: 0, program: crowded, transforms: [], sampled: SdfSampledSet.Empty);
        world.AppendInstruction(index: 0, program: crowded, transforms: [], sampled: SdfSampledSet.Empty);
        Assert.NotEqual(expected: crowdedGeometry, actual: other.Geometry);
        Assert.NotEqual(expected: crowdedGeometry.Hash, actual: world.Geometry.Hash);
    }
    [Fact]
    public void AnOffsetWorldBoundKeysTheTurnThatPlacesItsBakeBox() {
        var program = Body(crowd: false, slot: 0, offset: new Vector3(x: 0.25f, y: 0f, z: 0f));

        SdfMeshBakeGroup Plan(Quaternion turn) => SdfMeshBakeGroup.Plan(
            program, [new DynamicTransform(Vector3.Zero, turn)], 40,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)).Single();

        var forward = Plan(turn: Quaternion.Identity);
        var turned = Plan(turn: Quaternion.CreateFromAxisAngle(Vector3.UnitY, (MathF.PI / 2)));

        Assert.NotEqual(forward.PlannedLow, turned.PlannedLow);
        Assert.NotEqual(forward.Sealed, turned.Sealed);
        Assert.NotEqual(forward.Form, turned.Form);
    }
    [Fact]
    public void ABakeTakesAGroupAnotherBakeOfItsLibraryMeshedRatherThanBakingIt() {
        using var library = new SdfMeshLibrary();
        var crowded = Body(crowd: true, slot: 3, offset: Vector3.Zero);
        var alone = Body(crowd: false, slot: 7, offset: Vector3.Zero);

        var (geometry, materials) = Planned(program: crowded, transforms: Identities(count: 8), which: static group => group.Dynamic);

        library.Store(geometry: geometry, materials: [.. materials], mesh: Mesh(materials: [1u, 2u, 2u]));

        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Library = library, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "alone" }, ownsLibrary: false);

        var bake = bakeRun.Bake;

        var dresser = bakeRun.Dresser;
        var dressed = dresser.Dress(frame: new SdfFrame(Program: alone, ProgramChanged: true, Time: 0f, Views: []) {
            DynamicTransforms = Identities(count: 8),
        });

        Assert.False(condition: bake.Pending);

        var draw = Assert.Single(collection: dressed.DressedDraws());

        Assert.Equal(expected: 7, actual: draw.FrameSlot);
        // The take keeps the held mesh's ids, which the draw's material offset carries onto the group's.
        Assert.Equal(expected: [0u, 1u, 1u], actual: draw.Mesh.TriangleMaterials.ToArray().Select(selector: id => unchecked((uint)(id + draw.Material))).ToArray());
    }
    [Fact]
    public void APooledGroupKeysEveryShapesPlaceTurnBlendAndSizeAndSharesWhereverItStands() {
        var plate = Plate.Rest;

        var (geometry, _) = PlateGeometry(plate: plate);

        // A later shape rides its own slot inside the group's instance, so the frame's transforms place and turn it.
        Assert.NotEqual(expected: geometry, actual: PlateGeometry(plate: (plate with { CutPosition = new Vector3(x: 0.02f, y: 0.01f, z: 0f) })).Geometry);
        Assert.NotEqual(expected: geometry, actual: PlateGeometry(plate: (plate with { CutRotation = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitZ, angle: 0.3f) })).Geometry);
        Assert.NotEqual(expected: geometry, actual: PlateGeometry(plate: (plate with { CutBlend = SdfBlendOp.Union })).Geometry);
        Assert.NotEqual(expected: geometry, actual: PlateGeometry(plate: (plate with { CutHalfExtents = new Vector3(x: 0.1f, y: 0.2f, z: 0.1f) })).Geometry);
        Assert.NotEqual(expected: geometry, actual: PlateGeometry(plate: (plate with { VentLane = 0.5f })).Geometry);

        // The same plate on other slots, under a root elsewhere and turned, is the same geometry.
        var elsewhere = (plate with {
            RootPosition = new Vector3(x: 41.5f, y: 3.25f, z: -27f),
            RootRotation = Quaternion.CreateFromYawPitchRoll(pitch: 0.2f, roll: -0.4f, yaw: 1.1f),
            SlotBase = 23,
        });

        Assert.Equal(expected: geometry, actual: PlateGeometry(plate: elsewhere).Geometry);
    }
    [Fact]
    public void ABakeTakesAPooledGroupOnlyWhileItsShapesStandWhereTheStoredMeshHadThem() {
        using var library = new SdfMeshLibrary();

        var (geometry, materials) = Planned(program: Plate.Rest.Program(), transforms: Plate.Rest.Transforms(), which: static group => group.Dynamic);

        library.Store(geometry: geometry, materials: materials, mesh: Mesh(materials: [0u, 0u, 1u]));

        var elsewhere = (Plate.Rest with { RootPosition = new Vector3(x: -12f, y: 0.5f, z: 30f), SlotBase = 40 });
        var moved = (Plate.Rest with { CutPosition = new Vector3(x: 0f, y: 0.08f, z: 0f) });

        Assert.False(condition: Baking(library: library, plate: elsewhere));
        Assert.True(condition: Baking(library: library, plate: moved));
    }
    [Fact]
    public void AWorldGroupKeysTheTransformsAheadOfItsFirstShape() {
        static SdfProgram Ball(float x) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            return builder.ResetPoint().Translate(offset: new Vector3(x: x, y: 0f, z: 0f)).Sphere(material: material, radius: 0.5f).Build();
        }

        // The world group bakes over a box the frame's reach wide, which its geometry holds.
        var (geometry, materials) = Planned(program: Ball(x: 0f), transforms: [], which: static _ => true);

        using var library = new SdfMeshLibrary();

        library.Store(geometry: geometry, materials: materials, mesh: Mesh(materials: [0u, 0u, 0u]));

        bool Bakes(SdfProgram ball) {
            using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Library = library, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "ball" }, ownsLibrary: false);
            var bake = bakeRun.Bake;
            var dresser = bakeRun.Dresser;

            _ = dresser.Dress(frame: new SdfFrame(Program: ball, ProgramChanged: true, Time: 0f, Views: []));

            return bake.Pending;
        }

        Assert.False(condition: Bakes(ball: Ball(x: 0f)));
        Assert.True(condition: Bakes(ball: Ball(x: 0.25f)));
    }

    // One pod plate the way the stamp pool emits a blend group: one dynamic instance on its first shape's slot, each shape
    // riding its own slot (SlotBase on), whose transforms place the shapes under the creation's root; a superellipsoid
    // shell, a box it is intersected with, and a vent box subtracted under a lane erosion.
    private sealed record Plate(Vector3 RootPosition, Quaternion RootRotation, int SlotBase, Vector3 CutPosition, Quaternion CutRotation, Vector3 CutHalfExtents, SdfBlendOp CutBlend, float VentLane) {
        public static Plate Rest { get; } = new(
            CutBlend: SdfBlendOp.Intersection,
            CutHalfExtents: new Vector3(x: 0.1f, y: 0.1f, z: 0.1f),
            CutPosition: new Vector3(x: 0.05f, y: 0f, z: 0f),
            CutRotation: Quaternion.Identity,
            RootPosition: new Vector3(x: 2f, y: 1f, z: 0f),
            RootRotation: Quaternion.Identity,
            SlotBase: 5,
            VentLane: 0f
        );

        public SdfProgram Program() {
            var builder = new SdfProgramBuilder();
            var shell = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));
            var vent = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY));

            return builder.BeginInstanceDynamic(boundOffset: Vector3.Zero, boundRadius: 0.5f, slot: SlotBase)
                .PushField(compose: SdfBlendOp.Union)
                .ResetPoint().TransformDynamic(slot: SlotBase)
                .Superellipsoid(exponent: SdfProgramBuilder.MinSuperellipsoidExponent, material: shell, radii: new Vector3(x: 0.15f, y: 0.15f, z: 0.05f))
                .ResetPoint().TransformDynamic(slot: (SlotBase + 1))
                .Box(blend: CutBlend, halfExtents: CutHalfExtents, material: shell, round: 0f)
                .ResetPoint().TransformDynamic(slot: (SlotBase + 2))
                .LaneErode(from: 0f, lane: 0, noiseScale: 8f, reach: 0.05f, to: 1f)
                .Box(blend: SdfBlendOp.Subtraction, halfExtents: new Vector3(x: 0.02f, y: 0.02f, z: 0.2f), material: vent, round: 0f)
                .PopField()
                .EndInstance()
                .Build();
        }
        public DynamicTransform[] Transforms() {
            var transforms = new DynamicTransform[(SlotBase + 3)];

            DynamicTransform Shape(Vector3 position, Quaternion rotation, float lane = 0f) => new(
                Lanes: new Vector4(w: 0f, x: lane, y: 0f, z: 0f),
                Orientation: (RootRotation * rotation),
                Position: (RootPosition + Vector3.Transform(rotation: RootRotation, value: position))
            );

            transforms[SlotBase] = Shape(position: Vector3.Zero, rotation: Quaternion.Identity);
            transforms[(SlotBase + 1)] = Shape(position: CutPosition, rotation: CutRotation);
            transforms[(SlotBase + 2)] = Shape(lane: VentLane, position: new Vector3(x: -0.05f, y: 0.03f, z: 0f), rotation: Quaternion.CreateFromAxisAngle(axis: Vector3.UnitY, angle: 0.5f));

            return transforms;
        }
    }

    private static DynamicTransform[] Identities(int count) =>
        [.. Enumerable.Repeat(element: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity), count: count)];
    // The sealed geometry and material order of the one group a plan of the program makes that the predicate names: the
    // key a bake of the program takes a stored mesh under.
    private static (SdfMeshGeometry Geometry, int[] Materials) Planned(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, Func<SdfMeshBakeGroup, bool> which) {
        var group = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: program,
            tier: MeshBakeTestRun.PlannedTier,
            transforms: transforms
        ).Single(predicate: which);

        return (group.Sealed, group.MaterialOrder);
    }
    private static (SdfMeshGeometry Geometry, int[] Materials) PlateGeometry(Plate plate) {
        var builder = new SdfMeshGeometryBuilder(dynamic: true);

        builder.AppendInstance(instance: 0, program: plate.Program(), transforms: plate.Transforms(), sampled: SdfSampledSet.Empty);

        return (builder.Geometry, [.. builder.Materials]);
    }
    // Whether a bake of the plate holding the library still owes a lattice: it bakes the plate rather than taking a mesh.
    private static bool Baking(SdfMeshLibrary library, Plate plate) {
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Library = library, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "plate" }, ownsLibrary: false);
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;

        _ = dresser.Dress(frame: new SdfFrame(Program: plate.Program(), ProgramChanged: true, Time: 0f, Views: []) { DynamicTransforms = plate.Transforms() });

        return bake.Pending;
    }
    // A program holding a body on a dynamic slot: a sphere and a convex prism of two materials. A crowded program
    // registers a material and a static prism of its own first, so the body's materials and side-table entry sit later.
    private static SdfProgram Body(bool crowd, int slot, Vector3 offset) {
        var builder = new SdfProgramBuilder();

        if (crowd) {
            var first = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));

            _ = builder.BeginInstance(boundCenter: new Vector3(x: 5f, y: 0f, z: 0f), boundRadius: 1f)
                .Translate(offset: new Vector3(x: 5f, y: 0f, z: 0f))
                .ConvexPolygon(Triangle, 0f, SdfLift.Extrude, 0.5f, first)
                .EndInstance();
        }

        var skin = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY));
        var shell = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitZ));

        _ = builder.BeginInstanceDynamic(boundOffset: offset, boundRadius: 1f, slot: slot)
            .ResetPoint()
            .TransformDynamic(slot: slot)
            .Sphere(material: skin, radius: 0.5f)
            .ResetPoint()
            .TransformDynamic(slot: slot)
            .ConvexPolygon(Triangle, 0f, SdfLift.Extrude, 0.25f, shell)
            .EndInstance();

        return builder.Build();
    }
    private static (SdfMeshGeometry Geometry, int[] Materials) Geometry(SdfProgram program, int instance) {
        var builder = new SdfMeshGeometryBuilder(dynamic: program.Instances[instance].IsDynamic);

        builder.AppendInstance(instance: instance, program: program, transforms: [], sampled: SdfSampledSet.Empty);

        return (builder.Geometry, [.. builder.Materials]);
    }

    // A native library publishes a stored mesh in its first taker's ids only when later takers can renumber from them: a
    // triangle id no shape of the baking group owns keeps its value in every variant, even when the first taker carries
    // that id at a place.
    [Fact]
    public void AnIdNoShapeOwnsKeepsItsValueThroughEveryRenumberedVariant() {
        // A host library that publishes from its store leases the set until the process ends (SdfMeshStore.Hold), so the
        // scratch store is deleted as far as the lease allows.
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-library-outside-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0001ul);
        UInt128 identity = 3;

        // The baking group carries 10 at its one place; 7 is an id none of its shapes owns.
        Assert.True(condition: store.Write(geometry: geometry, identity: identity, materials: [10], mesh: Mesh(materials: [10u, 7u, 10u])));

        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);

        Assert.True(condition: library.TryLoad(geometry: geometry, identity: identity, materials: [7], mesh: out var first, refusal: out _, declined: out _));
        Assert.True(condition: library.TryTake(geometry: geometry, identity: identity, materials: [20], mesh: out var second));
        Assert.Equal(expected: [7u, 7u, 7u], actual: first!.TriangleMaterials.ToArray());
        Assert.Equal(expected: [20u, 7u, 20u], actual: second.TriangleMaterials.ToArray());
        first!.Release();
        second.Release();
    }
    // One decoder writes every plane into the storage a caller names: a host library's native blocks hold the planes an
    // offline read holds in arrays, a chunked mesh's chunks view the attributes they share, and the words a region writes
    // again from a restore are the words it wrote first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANativeDecodeHoldsTheManagedDecodesPlanesAndARestoreWritesTheSameWords(bool chunked) {
        // A host library that publishes from its store leases the set until the process ends (SdfMeshStore.Hold), so the
        // scratch store is deleted as far as the lease allows.
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-library-native-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0002ul);
        UInt128 identity = 4;
        var source = (chunked ? SdfMeshChunks.Join(chunks: [Piece(offset: 0f, skinned: false), Piece(offset: 3f, skinned: false)]) : Piece(offset: 0f, skinned: true));

        Assert.True(condition: store.Write(geometry: geometry, identity: identity, materials: [10, 20], mesh: source));
        Assert.True(condition: store.TryRead(geometry: geometry, identity: identity, materials: out _, mesh: out var arrays, refusal: out _));
        Assert.NotNull(@object: arrays);

        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);

        Assert.True(condition: library.TryLoad(geometry: geometry, identity: identity, materials: [0, 1], mesh: out var native, refusal: out _, declined: out _));
        Assert.NotNull(@object: native);
        AssertSamePlanes(actual: native, expected: arrays);
        AssertARestoreWritesTheSameWords(native: native);
        native.Release();
    }
    // A mesh the library stores is published as its entry answers, written from the baked mesh with no read of the entry:
    // every plane equals the decode's, the quantized positions and octahedral normals included, and a restore from the
    // entry writes the words a region first wrote.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoredMeshIsWhatItsEntryAnswersWithoutTheEntryBeingRead(bool chunked) {
        // A published mesh's store leases its set until the process ends (SdfMeshStore.Hold), so the scratch store is
        // deleted as far as the lease allows.
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-library-stored-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0003ul);
        UInt128 identity = 5;
        // The entry numbers materials by place, so a group whose ids are its places reads back the ids it stored.
        var source = (chunked ? SdfMeshChunks.Join(chunks: [Piece(first: 0u, offset: 0f, second: 1u, skinned: false), Piece(first: 0u, offset: 3f, second: 1u, skinned: false)]) : Piece(first: 0u, offset: 0f, second: 1u, skinned: true));

        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);

        var stored = library.Store(geometry: geometry, identity: identity, materials: [0, 1], mesh: source);

        Assert.True(condition: store.TryRead(geometry: geometry, identity: identity, materials: out _, mesh: out var arrays, refusal: out _));
        Assert.NotNull(@object: arrays);
        Assert.NotEqual(expected: source.Normals.ToArray(), actual: stored.Normals.ToArray());
        AssertSamePlanes(actual: stored, expected: arrays);
        Assert.True(condition: library.TryTake(geometry: geometry, identity: identity, materials: [0, 1], mesh: out var taken));
        AssertSamePlanes(actual: taken, expected: arrays);
        AssertARestoreWritesTheSameWords(native: stored);
        taken.Release();
        stored.Release();
    }
    // The entry numbers materials by place, so a mesh whose group's ids are not its places (a decode for a taking group,
    // a bake's published copy) carries ids the entry does not: a restore writes its triangle materials, its levels'
    // included, in the ids it carries, never the entry's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APublishedMeshRestoresItsTriangleMaterialsInTheIdsItCarries(bool stored) {
        // A published mesh's store leases its set until the process ends (SdfMeshStore.Hold), so the scratch store is
        // deleted as far as the lease allows.
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-library-restore-ids-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0004ul);
        UInt128 identity = 6;
        var source = Piece(offset: 0f, skinned: false);

        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);
        SdfMesh? mesh;

        if (stored) {
            mesh = library.Store(geometry: geometry, identity: identity, materials: [10, 20], mesh: source);
        } else {
            Assert.True(condition: store.Write(geometry: geometry, identity: identity, materials: [10, 20], mesh: source));
            Assert.True(condition: library.TryLoad(geometry: geometry, identity: identity, materials: [30, 40], mesh: out mesh, refusal: out _, declined: out _));
        }
        Assert.NotNull(@object: mesh);
        AssertARestoreWritesTheSameWords(native: mesh);
        SdfMesh.ReleaseIdle(all: true);
        Assert.Equal(expected: (stored ? [10u, 20u] : [30u, 40u]), actual: mesh.TriangleMaterials.ToArray());
        SdfMesh.ReleaseIdle(all: true);
        Assert.Equal(expected: (stored ? [20u] : [40u]), actual: mesh.LevelMaterials(level: 1).ToArray());
        mesh.Release();
    }
    // A published mesh whose entry the store can no longer answer turns lost on whichever take first holds it: a take
    // that would renumber it (a retier's replacement in another program's ids) is a counted miss, never a throw, and the
    // library forgets the geometry so its groups read the store again or bake.
    [Fact]
    public void ATakeOfAMeshTheStoreCouldNotRestoreIsACountedMissNotAThrow() {
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: "puck-mesh-library-lost-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes"));
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0005ul);
        UInt128 identity = 7;

        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);
        var stored = library.Store(geometry: geometry, identity: identity, materials: [10, 20], mesh: Piece(offset: 0f, skinned: false));
        var misses = RestoreMisses();

        // A hold's end idles the planes, which the release then lets go.
        using (stored.Hold()) { }
        SdfMesh.ReleaseIdle(all: true);
        foreach (var path in store.EntryPaths()) { File.Delete(path: path); }

        Assert.False(condition: library.TryTake(geometry: geometry, identity: identity, materials: [30, 40], mesh: out _));
        Assert.Equal(expected: (misses + 1), actual: RestoreMisses());
        Assert.Equal(expected: 1L, actual: library.LostRevision);
        Assert.Equal(expected: 1L, actual: library.Cache.Read(kind: SdfMeshCache.TakesLost));
        // The library forgot it: a later take of either numbering misses before it reads anything.
        Assert.False(condition: library.TryTake(geometry: geometry, identity: identity, materials: [10, 20], mesh: out _));
        Assert.False(condition: library.TryTake(geometry: geometry, identity: identity, materials: [30, 40], mesh: out _));
        stored.Release();
    }

    private static void AssertSamePlanes(SdfMesh expected, SdfMesh actual) {
        Assert.Equal(expected: expected.Chunks.Count, actual: actual.Chunks.Count);
        Assert.Equal(expected: expected.Positions.ToArray(), actual: actual.Positions.ToArray());
        Assert.Equal(expected: expected.Normals.ToArray(), actual: actual.Normals.ToArray());
        Assert.Equal(expected: expected.TriangleMaterials.ToArray(), actual: actual.TriangleMaterials.ToArray());
        Assert.Equal(expected: expected.PositionLow, actual: actual.PositionLow);
        Assert.Equal(expected: expected.PositionHigh, actual: actual.PositionHigh);
        Assert.Equal(expected: expected.TriangleCount, actual: actual.TriangleCount);
        for (var index = 0; (index < expected.PieceCount); index++) {
            var wanted = expected.Piece(index: index);
            var got = actual.Piece(index: index);

            Assert.Equal(expected: wanted.Positions.ToArray(), actual: got.Positions.ToArray());
            Assert.Equal(expected: wanted.Normals.ToArray(), actual: got.Normals.ToArray());
            Assert.Equal(expected: wanted.Indices.ToArray(), actual: got.Indices.ToArray());
            Assert.Equal(expected: wanted.TriangleMaterials.ToArray(), actual: got.TriangleMaterials.ToArray());
            Assert.Equal(expected: wanted.Members.ToArray(), actual: got.Members.ToArray());
            Assert.Equal(expected: wanted.VertexMembers.ToArray(), actual: got.VertexMembers.ToArray());
            Assert.Equal(expected: wanted.Influences.ToArray(), actual: got.Influences.ToArray());
            Assert.Equal(expected: wanted.BakeCell, actual: got.BakeCell);
            Assert.Equal(expected: wanted.Levels.Count, actual: got.Levels.Count);
            for (var level = 0; (level < wanted.Levels.Count); level++) {
                Assert.Equal(expected: wanted.LevelIndices(level: (level + 1)).ToArray(), actual: got.LevelIndices(level: (level + 1)).ToArray());
                Assert.Equal(expected: wanted.LevelMaterials(level: (level + 1)).ToArray(), actual: got.LevelMaterials(level: (level + 1)).ToArray());
                Assert.Equal(expected: wanted.Levels[level].Error, actual: got.Levels[level].Error);
            }
        }
    }
    // A region write holds the mesh, so its normals and coarser levels are resident for it, and let go after it. The next
    // one finds them let go and restores them from the entry's normals and level indices alone.
    private static void AssertARestoreWritesTheSameWords(SdfMesh native) {
        var meshes = new Dictionary<SdfMesh, SdfMeshRegionMesh>(comparer: ReferenceEqualityComparer.Instance);
        var words = 0;

        for (var index = 0; (index < native.PieceCount); index++) {
            var piece = native.Piece(index: index);
            var material = (words + SdfMeshRegion.VertexWordsOf(mesh: piece));
            var indices = (material + SdfMeshRegion.MaterialWordsOf(mesh: piece));

            meshes[piece] = new SdfMeshRegionMesh(VertexWord: words, MaterialWord: material, IndexWord: indices, IndexCount: piece.Indices.Length, SkinWord: (piece.VertexMembers.IsEmpty ? 0 : (indices + SdfMeshRegion.IndexWordsOf(mesh: piece))));
            words += SdfMeshRegion.WordsOf(mesh: piece);
        }

        var first = new uint[words];
        var again = new uint[words];
        var misses = RestoreMisses();

        SdfMeshRegion.WriteMeshes(destination: first, layout: default, meshes: meshes);
        // Every unneeded mesh lets its planes go, so the second write restores them from the entry.
        SdfMesh.ReleaseIdle(all: true);
        SdfMeshRegion.WriteMeshes(destination: again, layout: default, meshes: meshes);
        Assert.Equal(actual: again, expected: first);
        Assert.Equal(expected: misses, actual: RestoreMisses());
    }
    // The process's restores the store could not answer, which every library's meshes count together.
    private static long RestoreMisses() => long.Parse(
        s: System.Text.RegularExpressions.Regex.Match(input: SdfMesh.DescribeRestores(), pattern: @"mesh-restore-misses=(\d+)").Groups[1].Value,
        provider: System.Globalization.CultureInfo.InvariantCulture);
    // A mesh of two triangles, two materials, a coarser level, and, when it is skinned, a member and a blended vertex.
    private static SdfMesh Piece(float offset, bool skinned, uint first = 10u, uint second = 20u) => new(
        indices: new uint[] { 0, 1, 2, 2, 1, 3 },
        influences: (skinned ? new SdfMeshInfluence[] { SdfMeshInfluence.Rigid, SdfMeshSkinTuple.Of(first: 0, second: 1, share: 0x4000, gradient: new Vector3(x: 1f, y: 0f, z: 2f)).Influence, SdfMeshInfluence.Rigid, SdfMeshInfluence.Rigid } : default),
        members: (skinned ? new SdfMeshMember[] { new(SlotOffset: 1, Position: Vector3.UnitX, Orientation: Quaternion.Identity), new(SlotOffset: 2, Position: Vector3.UnitY, Orientation: Quaternion.Identity) } : default),
        normals: new Vector3[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.Normalize(value: Vector3.One), Vector3.UnitX },
        positions: new Vector3[] { new(x: offset, y: 0f, z: 0f), new(x: (offset + 1f), y: 0f, z: 0f), new(x: offset, y: 1f, z: 0f), new(x: (offset + 1f), y: 1f, z: 0.5f) },
        triangleMaterials: new uint[] { first, second },
        vertexMembers: (skinned ? new byte[] { 0, 0, SdfMesh.NoMember, SdfMesh.NoMember } : default)) {
        BakeCell = new Vector3(value: 0.05f),
        Levels = [new SdfMeshLevel(Error: 0.1f, Indices: new uint[] { 0, 1, 3 }, TriangleMaterials: new uint[] { second })],
    };
    private static SdfMesh Mesh(uint[] materials) => new(
        indices: new uint[] { 0, 1, 2, 0, 2, 1, 1, 2, 0 },
        positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
        triangleMaterials: materials
    );

    [InlineData("cell-jitter")]
    [InlineData("repeat-polar")]
    [InlineData("wallpaper-square")]
    [InlineData("wallpaper-hex")]
    [Theory]
    public void APositionallyRecoloredGroupClosesBaseVariantAndClipMaterialsIntoMaterialOrder(string kind) {
        var (program, expectedOrder) = BuildRecoloredProgram(kind: kind, leadingPadding: 3);
        var group = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: program,
            tier: MeshBakeTestRun.PlannedTier,
            transforms: []
        ).Single(predicate: static planned => !planned.IsWorld);

        Assert.True(condition: group.Geometry.MaterialsClosed);
        Assert.Equal(expected: expectedOrder, actual: group.MaterialOrder);
    }
    [Fact]
    public void PositionalRecolorGuardsZeroOverrideResetPointScreensScopesAndAliasing() {
        // A zero-variant/zero-stride fold leaves an active positional recolor intact; ResetPoint clears it; a screen
        // sentinel is never recolored; and a PushField/PopField scope preserves the active chain recolor.
        var builder = new SdfProgramBuilder();
        var baseMat = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));
        var variantMat = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY));
        var clipMat = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitZ));

        _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
            .ResetPoint()
            .WallpaperFold(cell: new Vector2(value: 1f), group: SdfWallpaperGroup.Pmm, limit: new Vector2(value: 2f), materialStride: 1)
            .CellJitter(jitter: 0.2f, materialVariants: 0, spacing: new Vector3(value: 1f))
            .PushField()
            .Sphere(material: baseMat, radius: 0.2f)
            .PopField()
            .ResetPoint()
            .CellJitter(jitter: 0.2f, materialVariants: 2, spacing: new Vector3(value: 1f))
            .Sphere(material: SdfProgramBuilder.ScreenMaterialId, radius: 0.1f)
            .ResetPoint()
            .Box(blend: SdfBlendOp.Intersection, halfExtents: new Vector3(value: 0.5f), material: clipMat, round: 0f)
            .EndInstance();
        var group = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: builder.Build(),
            tier: MeshBakeTestRun.PlannedTier,
            transforms: []
        ).Single(predicate: static planned => !planned.IsWorld);

        Assert.True(condition: group.Geometry.MaterialsClosed);
        Assert.Equal(expected: [baseMat, variantMat, SdfProgramBuilder.ScreenMaterialId, clipMat], actual: group.MaterialOrder);

        // Variant aliasing discrimination: two programs whose rewritten ShapeBlend materials match (0 and 1) must hash
        // to distinct geometries when one aliases an earlier material in the group and the other opens a new slot.
        static (SdfMeshGeometry Geometry, int[] Order) AliasedGeometry(bool alias) {
            var b = new SdfProgramBuilder();
            var m0 = b.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));
            var m1 = b.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY));
            var m2 = b.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitZ));

            _ = b.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
                .ResetPoint()
                .Sphere(material: (alias ? m1 : m2), radius: 0.2f)
                .ResetPoint()
                .CellJitter(jitter: 0.2f, materialVariants: 2, spacing: new Vector3(value: 1f))
                .Sphere(material: m0, radius: 0.2f)
                .EndInstance();
            var planned = SdfMeshBakeGroup.Plan(
                create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
                farDistance: SdfFrame.DefaultFarDistance,
                program: b.Build(),
                tier: MeshBakeTestRun.PlannedTier,
                transforms: []
            ).Single(predicate: static g => !g.IsWorld);

            return (planned.Sealed, planned.MaterialOrder);
        }

        var (aliasedGeometry, aliasedOrder) = AliasedGeometry(alias: true);
        var (distinctGeometry, distinctOrder) = AliasedGeometry(alias: false);

        Assert.Equal(expected: 2, actual: aliasedOrder.Length);
        Assert.Equal(expected: 3, actual: distinctOrder.Length);
        Assert.NotEqual(expected: aliasedGeometry, actual: distinctGeometry);
    }
    [Fact]
    public void PositionalRecolorIncludesVariantsInGlassShadowlessAndGlassShadowMeasurement() {
        var acrylic = new SdfGlass(Depth: 0.004f, Ior: 1.49f);
        var coloredAcrylic = new SdfGlass(CastsColor: 1f, Depth: 0.004f, Ior: 1.49f, ShadowDensity: 1f);

        static SdfProgram JitterProgram(SdfMaterial first, SdfMaterial second) {
            var builder = new SdfProgramBuilder();
            var m0 = builder.AddMaterial(material: first);

            _ = builder.AddMaterial(material: second);

            return builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
                .ResetPoint()
                .CellJitter(jitter: 0.2f, materialVariants: 2, spacing: new Vector3(value: 1f))
                .Sphere(material: m0, radius: 0.2f)
                .EndInstance()
                .Build();
        }

        var mixed = JitterProgram(
            first: new SdfMaterial(Albedo: Vector3.One, CastsNoShadow: true, Glass: acrylic),
            second: new SdfMaterial(Albedo: Vector3.UnitX)
        );
        var mixedGroup = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: mixed,
            tier: MeshBakeTestRun.PlannedTier,
            transforms: []
        ).Single(predicate: static g => !g.IsWorld);

        Assert.False(condition: mixed.IsGlassRange(first: 0, end: mixed.Instructions.Count));
        Assert.False(condition: mixed.IsShadowlessRange(first: 0, end: mixed.Instructions.Count));
        Assert.False(condition: mixedGroup.Glass);
        Assert.False(condition: mixedGroup.CastsNoShadow);

        var uniformGlass = JitterProgram(
            first: new SdfMaterial(Albedo: Vector3.One, CastsNoShadow: true, Glass: acrylic),
            second: new SdfMaterial(Albedo: new Vector3(x: 0.9f, y: 0.2f, z: 0.2f), CastsNoShadow: true, Glass: coloredAcrylic)
        );
        var glassGroup = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: uniformGlass,
            tier: MeshBakeTestRun.PlannedTier,
            transforms: []
        ).Single(predicate: static g => !g.IsWorld);

        Assert.True(condition: uniformGlass.IsGlassRange(first: 0, end: uniformGlass.Instructions.Count));
        Assert.True(condition: uniformGlass.IsShadowlessRange(first: 0, end: uniformGlass.Instructions.Count));
        Assert.True(condition: glassGroup.Glass);
        Assert.True(condition: glassGroup.CastsNoShadow);
        Assert.True(condition: uniformGlass.HasGlassShadows);
        Assert.True(condition: uniformGlass.HasColoredGlassShadows);
    }
    [InlineData("cell-jitter")]
    [InlineData("repeat-polar")]
    [InlineData("wallpaper-square")]
    [InlineData("wallpaper-hex")]
    [Theory]
    public void APositionallyRecoloredMeshRemapsBaseVariantAndClipMaterialsInMemoryAndOnDisk(string kind) {
        var (sourceProgram, sourceOrder) = BuildRecoloredProgram(kind: kind, leadingPadding: 0);
        var (targetProgram, targetOrder) = BuildRecoloredProgram(kind: kind, leadingPadding: 7);
        var (thirdProgram, thirdOrder) = BuildRecoloredProgram(kind: kind, leadingPadding: 19);

        static SdfMeshBakeGroup PlanGroup(SdfProgram program) => SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: SdfFrame.DefaultFarDistance,
            program: program,
            tier: MeshBakeTestRun.PlannedTier,
            transforms: []
        ).Single(predicate: static g => !g.IsWorld);

        var sourceGroup = PlanGroup(program: sourceProgram);
        var targetGroup = PlanGroup(program: targetProgram);
        var thirdGroup = PlanGroup(program: thirdProgram);

        Assert.Equal(expected: sourceGroup.Sealed, actual: targetGroup.Sealed);
        Assert.Equal(expected: sourceGroup.Sealed, actual: thirdGroup.Sealed);
        Assert.Equal(expected: sourceOrder, actual: sourceGroup.MaterialOrder);
        Assert.Equal(expected: targetOrder, actual: targetGroup.MaterialOrder);
        Assert.Equal(expected: thirdOrder, actual: thirdGroup.MaterialOrder);
        Assert.NotEqual(expected: sourceOrder, actual: targetOrder);
        Assert.True(condition: sourceGroup.Geometry.MaterialsClosed);
        Assert.True(condition: targetGroup.Geometry.MaterialsClosed);

        // Synthetic mesh containing every material place in sourceOrder (base, every variant, and the clip shape).
        var sourceTriangles = Array.ConvertAll(array: sourceOrder, converter: static id => unchecked((uint)id));
        var expectedTargetTriangles = Array.ConvertAll(array: targetOrder, converter: static id => unchecked((uint)id));
        var expectedThirdTriangles = Array.ConvertAll(array: thirdOrder, converter: static id => unchecked((uint)id));
        var mesh = RecolorMesh(materials: sourceTriangles);

        // In-memory SdfMeshLibrary round-trip across palette offsets.
        using (var memoryLibrary = new SdfMeshLibrary()) {
            var stored = memoryLibrary.Store(geometry: sourceGroup.Sealed, materials: sourceGroup.MaterialOrder, mesh: mesh);

            Assert.True(condition: memoryLibrary.TryTake(geometry: targetGroup.Sealed, materials: targetGroup.MaterialOrder, mesh: out var taken));
            Assert.Equal(expected: expectedTargetTriangles, actual: taken.TriangleMaterials.ToArray());
            taken.Release();
            stored.Release();
        }

        // Disk SdfMeshStore + native SdfMeshLibrary round-trip (Canonical + TryDecode + TryTake).
        using var scratch = new Puck.Testing.TemporaryDirectory(bestEffortDelete: true, prefix: $"puck-mesh-library-recolor-{kind}-");
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes")) {
            Account = new Puck.Hosting.Jobs.MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30), lowMemorySignaled: static () => false),
        };
        UInt128 identity = 0x5EED_0010ul;

        Assert.True(condition: store.Write(geometry: sourceGroup.Sealed, identity: identity, materials: sourceGroup.MaterialOrder, mesh: mesh));

        using var diskLibrary = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator(), store: store);

        Assert.True(condition: diskLibrary.TryLoad(geometry: targetGroup.Sealed, identity: identity, materials: targetGroup.MaterialOrder, mesh: out var loaded, refusal: out var refusal, declined: out _), userMessage: refusal);
        Assert.NotNull(@object: loaded);
        Assert.Equal(expected: expectedTargetTriangles, actual: loaded!.TriangleMaterials.ToArray());
        Assert.True(condition: diskLibrary.TryTake(geometry: thirdGroup.Sealed, identity: identity, materials: thirdGroup.MaterialOrder, mesh: out var renumbered));
        Assert.Equal(expected: expectedThirdTriangles, actual: renumbered.TriangleMaterials.ToArray());
        renumbered.Release();
        loaded.Release();
    }

    private static (SdfProgram Program, int[] ExpectedOrder) BuildRecoloredProgram(string kind, int leadingPadding) {
        var builder = new SdfProgramBuilder();

        for (var i = 0; (i < leadingPadding); i++) {
            _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        }

        // Register base + up to stride 2 over 3 sectors (5 slots), plus a separate clip material.
        var m0 = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX));

        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY));
        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitZ));
        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: 0.5f, y: 0.5f, z: 0.5f)));
        var clip = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: 0.25f, y: 0.75f, z: 0.5f)));

        _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
            .ResetPoint();

        int[] expectedOrder;

        switch (kind) {
            case "cell-jitter":
                _ = builder.CellJitter(jitter: 0.2f, materialVariants: 2, seed: 7u, spacing: new Vector3(value: 1f), tumble: 0.5f);
                expectedOrder = [m0, (m0 + 1), clip];
                break;
            case "repeat-polar":
                _ = builder.RepeatPolar(axis: SdfAxis.Y, count: 3, materialStride: 2);
                expectedOrder = [m0, (m0 + 2), (m0 + 4), clip];
                break;
            case "wallpaper-square":
                _ = builder.WallpaperFold(cell: new Vector2(value: 1f), group: SdfWallpaperGroup.Pmm, limit: new Vector2(value: 2f), materialStride: 1, plane: SdfPlane.XZ);
                expectedOrder = [m0, (m0 + 1), clip];
                break;
            case "wallpaper-hex":
                _ = builder.WallpaperFold(cell: new Vector2(x: 1f, y: 0f), group: SdfWallpaperGroup.P3M1, limit: new Vector2(value: SdfWallpaperFold.UnboundedLimit), materialStride: 1, plane: SdfPlane.XZ);
                expectedOrder = [m0, (m0 + 1), (m0 + 2), clip];
                break;
            default:
                throw new ArgumentOutOfRangeException(paramName: nameof(kind), actualValue: kind, message: null);
        }

        var program = builder
            .Sphere(material: m0, radius: 0.2f)
            .ResetPoint()
            .Box(blend: SdfBlendOp.Intersection, halfExtents: new Vector3(value: 0.5f), material: clip, round: 0f)
            .EndInstance()
            .Build();

        return (program, expectedOrder);
    }
    private static SdfMesh RecolorMesh(uint[] materials) {
        var indices = new uint[(3 * materials.Length)];

        for (var triangle = 0; (triangle < materials.Length); triangle++) {
            indices[(3 * triangle)] = 0u;
            indices[((3 * triangle) + 1)] = 1u;
            indices[((3 * triangle) + 2)] = 2u;
        }

        return new SdfMesh(
            indices: indices,
            positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
            triangleMaterials: materials
        );
    }
}
