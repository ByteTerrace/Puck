using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

[Collection(ProcessWorkCollection.Name)]
public sealed class SdfMeshArrivalLawTests(ITestOutputHelper output) {
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "PublishMeshIrradiance")]
    private static extern void PublishIrradiance(SdfWorldTables tables, IGpuBuffer feedback, bool moved);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "SettleMeshIrradiance")]
    private static extern void SettleIrradiance(SdfWorldTables tables);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "ServiceMemoryTrim")]
    private static extern bool ServiceTrim(SdfWorldTables tables);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "PublishKeyedLights")]
    private static extern void PublishLights(SdfWorldTables tables, IGpuBuffer lights);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "get_BoundMeshIrradianceLights")]
    private static extern IGpuBuffer? BoundLights(SdfWorldTables tables);

    [Fact]
    public void ACompletedMaskJobLeavesTheLiveBindingIntactUntilItsUpload() {
        using var rig = new Rig(1);
        var services = rig.Gpu.Services;
        using var lights = new GpuRegion(GpuResidencyPolicy.InPlace, GpuHostVisibleMemory.Host, 64, 1,
            services.BufferFactory, services.Bindings, services.Recorder, null, default);
        var buffer = lights.Buffer(slot: 0);

        rig.Engine.SubmitUpload();
        PublishLights(rig.Engine, buffer);
        Assert.Null(@object: BoundLights(tables: rig.Engine));
        rig.Engine.SubmitUpload();
        Assert.Same(buffer, BoundLights(tables: rig.Engine));
    }
    [Fact]
    public void ARetiredFeedbackTableTheViewsBindStaysHeldUntilTheUploadThatUnbindsItIsSubmitted() {
        using var rig = new Rig(1);
        var services = rig.Gpu.Services;
        using var feedback = new GpuRegion(GpuResidencyPolicy.InPlace, GpuHostVisibleMemory.Host,
            (SdfMeshIrradianceProbe.ProbeWords * 4L), 1, services.BufferFactory, services.Bindings,
            services.Recorder, null, default);

        PublishIrradiance(rig.Engine, feedback.Buffer(slot: 0), moved: true);
        rig.Engine.RetireBackgroundResource(replaced: feedback);
        ServiceTrim(tables: rig.Engine);
        ServiceTrim(tables: rig.Engine); // A hidden residency may service retirements repeatedly before its next upload.
        Assert.NotEqual(0, feedback.Buffer(slot: 0).BufferHandle);
        // An upload no preparation unbound it before still leaves the World sets naming it.
        rig.Engine.SubmitUpload();
        ServiceTrim(tables: rig.Engine);
        Assert.NotEqual(0, feedback.Buffer(slot: 0).BufferHandle);
        // The preparation unbinds it; the upload that carries the unbinding lets the retirement follow every view.
        SettleIrradiance(tables: rig.Engine);
        ServiceTrim(tables: rig.Engine);
        Assert.NotEqual(0, feedback.Buffer(slot: 0).BufferHandle);
        rig.Engine.SubmitUpload();
        ServiceTrim(tables: rig.Engine);
        Assert.Throws<ObjectDisposedException>(testCode: () => feedback.Buffer(slot: 0));
    }
    [Fact]
    public void ARetiredFeedbackTableNoViewBindsGoesBehindTheSubmittedWorkAlone() {
        using var rig = new Rig(1);
        var services = rig.Gpu.Services;
        using var feedback = new GpuRegion(GpuResidencyPolicy.InPlace, GpuHostVisibleMemory.Host,
            (SdfMeshIrradianceProbe.ProbeWords * 4L), 1, services.BufferFactory, services.Bindings,
            services.Recorder, null, default);

        rig.Engine.RetireBackgroundResource(replaced: feedback);
        rig.Engine.SubmitUpload();
        ServiceTrim(tables: rig.Engine);
        Assert.Throws<ObjectDisposedException>(testCode: () => feedback.Buffer(slot: 0));
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "get_RowStamp")]
    private static extern SdfMeshRowStamp Stamp(SdfWorldTables tables);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "Original")]
    private static extern uint Original(ref SdfMeshRowStamp stamp, uint identity);
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "set_ResidentReach")]
    private static extern void Reach(SdfResidencyGrant grant, float value);

    [InlineData("mesh-draws")]
    [InlineData("mesh-entries")]
    [Theory]
    public void RefusedGrowthKeepsTheNearTailThroughLandingAndRestoresTheHeldFrame(string part) {
        using var rig = new Rig(1);
        const int Count = SdfWorldTables.MinimumDrawCapacity;
        var surface = HostDraw(identity: "standing", x: 0);
        var rows = Enumerable.Range(count: (Count + 1), start: 0).Select(selector: i =>
            surface.PlacedAt(objectToWorld: Matrix4x4.CreateTranslation(xPosition: (Count - i), yPosition: 0, zPosition: 0)) with { Identity = i }).ToArray();
        var frame = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with { MeshDraws = rows };

        rig.Engine.MeshDemand = new SdfMeshDemand();
        rig.Engine.MeshDemand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Gpu.DestinationPages = (name, bytes) => ((name.Part == part)
            ? throw new GpuMemoryRefusedException(((long)bytes), "local", name.Part, byDevice: true) : null);

        rig.Engine.Pack(frame: frame);
        Assert.Equal(((uint)Count), rig.Engine.MeshDrawCount);
        Assert.Equal(Count, rig.Engine.MeshEntryCount);
        Assert.Contains("draws-shed=1 ", rig.Engine.DescribeLanding());
        var stamp = Stamp(tables: rig.Engine);
        var last = SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: (Count - 1));

        Assert.Equal(((uint)Count), SdfVisibility.SourceOf(identity: Original(identity: last, stamp: ref stamp)));
        Assert.Equal(1u, SdfVisibility.SourceOf(identity: Original(ref stamp, SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: 0))));
        rig.Engine.SubmitUpload();

        Puck.Testing.TestLiveness.Until(reason: rig.Engine.DescribeLanding, step: () => {
            rig.Engine.GpuWork.Pump(rig.Engine);
            return rig.Engine.MeshStands(mesh: surface.Mesh);
        });
        Assert.True(condition: rig.Engine.DrawsAwaitMeshes);
        Assert.False(condition: rig.Engine.HasDrawableMesh);
        rig.Engine.StageLandedMeshes(frame: frame);
        rig.Engine.SubmitUpload();
        Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        Assert.True(condition: rig.Engine.HasDrawableMesh);
        Assert.Equal(stamp, Stamp(tables: rig.Engine));

        rig.Gpu.DestinationPages = null;
        rig.Engine.StageLandedMeshes(frame: frame);
        rig.Engine.SubmitUpload();
        Assert.Equal((((uint)Count) + 1), rig.Engine.MeshDrawCount);
        Assert.Contains("draws-shed=0 ", rig.Engine.DescribeLanding());
        var restored = Stamp(tables: rig.Engine);

        Assert.Equal(last, Original(identity: last, stamp: ref restored));
        Assert.Equal(((uint)Count), SdfVisibility.SourceOf(identity: Original(identity: last, stamp: ref stamp)));
    }
    [Fact]
    public void AnEntryLimitStillAdmitsEveryPlacementOfAKeptLook() {
        using var rig = new Rig(1);

        var (rows, writer) = SdfMeshRows.Create();
        const int Count = SdfWorldTables.MinimumEntryCapacity;
        var looks = writer.AllocateEntries(count: (Count + 1));
        var placements = writer.Allocate(count: (Count + 2));
        var surface = HostDraw(identity: "shared", x: 0);

        SdfRowChecks.Enabled = true;
        try {
            for (var index = 0; (index <= Count); index++) {
                writer.SetEntry(looks, index, surface.OwnLook);
                var draw = surface.PlacedAt(objectToWorld: Matrix4x4.CreateTranslation(xPosition: (Count - index), yPosition: 0, zPosition: 0)) with { Entry = index };

                writer.Set(placements, index, draw, new(Host: index));
            }
            // The most distant placement still fits because the nearest one secured its look.
            writer.Set(placements, (Count + 1), surface.PlacedAt(objectToWorld: Matrix4x4.CreateTranslation(xPosition: 500, yPosition: 0, zPosition: 0)) with { Entry = Count }, new(Host: (Count + 1)));
            writer.Publish();
            var frame = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with { MeshRows = rows };

            rig.Engine.MeshDemand = new SdfMeshDemand();
            rig.Engine.MeshDemand.Observe(SdfDisplayDemand.Capture(frame, 1080));
            rig.Gpu.DestinationPages = static (name, bytes) => ((name.Part == "mesh-entries")
                ? throw new GpuMemoryRefusedException(((long)bytes), "local", name.Part, byDevice: true) : null);
            LandRootCut(frame: frame, rig: rig);
            Assert.Equal(Count, rig.Engine.MeshEntryCount);
            Assert.Equal((((uint)Count) + 1), rig.Engine.MeshDrawCount);
            var stamp = Stamp(tables: rig.Engine);

            Assert.Same(rows, stamp.Rows);
            Assert.Equal(1u, SdfVisibility.SourceOf(identity: Original(ref stamp, SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: 0))));
            Assert.Equal((((uint)Count) + 1), SdfVisibility.SourceOf(identity: Original(ref stamp, SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: Count))));
            var replacement = HostDraw(identity: "replacement", x: 0);

            writer.SetEntry(looks, Count, replacement.OwnLook);
            writer.Publish();
            LandRootCut(frame: frame, rig: rig);
            Assert.True(condition: rig.Engine.MeshStands(mesh: replacement.Mesh));
            Assert.Null(@object: rig.Engine.RowCheckFailure);
        } finally {
            SdfRowChecks.Enabled = false;
            writer.StartOver();
        }
    }
    [Fact]
    public void ReachKeepsTheBoundaryAndEveryRenderedEyeBeforeRequestingGrowth() {
        using var rig = new Rig(1);
        var rows = Enumerable.Range(count: (SdfWorldTables.MinimumDrawCapacity + 1), start: 0).Select(selector: i => HostDraw(identity: $"far-{i}", x: (20 + i))).ToList();

        rows.Add(item: HostDraw(identity: "boundary", x: 0));
        var frame = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with { MeshDraws = rows };
        var demand = rig.Engine.MeshDemand = new SdfMeshDemand();

        demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        Reach(grant: rig.Engine.Grant, value: 5f);
        rig.Gpu.DestinationPages = static (name, _) => ((name.Part is "mesh-draws" or "mesh-entries")
            ? throw new InvalidOperationException(message: "Out-of-reach draws asked for growth.") : null);
        LandRootCut(frame: frame, rig: rig);
        Assert.Equal(1u, rig.Engine.MeshDrawCount);
        Assert.Equal(1, rig.Engine.MeshEntryCount);
        Assert.Contains($"draws-shed=0 reach-shed={(rows.Count - 1)} ", rig.Engine.DescribeLanding());
        var stamp = Stamp(tables: rig.Engine);
        var first = SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: 0);

        Assert.Equal((((uint)rows.Count) - 1), SdfVisibility.SourceOf(identity: Original(identity: first, stamp: ref stamp)));

        var camera = CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: 20, y: 0, z: -5),
            target: new Vector3(x: 20, y: 0, z: 0), viewportHeight: 64, viewportWidth: 64);

        demand.Observe(SdfDisplayDemand.Capture([frame.Views[0], frame.Views[0] with { Camera = camera }], 1080));
        rig.Engine.StageLandedMeshes(frame: frame);
        rig.Engine.SubmitUpload();
        Assert.Equal(2u, rig.Engine.MeshDrawCount);
        var second = Stamp(tables: rig.Engine);

        Assert.Equal(first, Original(identity: first, stamp: ref second));
        Assert.Equal((((uint)rows.Count) - 1), SdfVisibility.SourceOf(identity: Original(identity: first, stamp: ref stamp)));

        rig.Gpu.DestinationPages = null;
        Reach(grant: rig.Engine.Grant, value: float.PositiveInfinity);
        rig.Engine.StageLandedMeshes(frame: frame);
        rig.Engine.SubmitUpload();
        Assert.Equal(((uint)rows.Count), rig.Engine.MeshDrawCount);
        Assert.Contains("draws-shed=0 reach-shed=0 ", rig.Engine.DescribeLanding());
    }
    [Fact]
    public void ARefusedDrawGrowthKeepsAStandingFloorUnconditionallyAndRestoresItsBand() {
        using var rig = new Rig(1);
        var fine = HostDraw(identity: "fine", x: 0) with { Band = new(SdfMeshBandRole.Fine, Vector3.Zero, 1, 1, 1, 1) };
        var floor = HostDraw(identity: "floor", x: 0) with { Band = new(SdfMeshBandRole.Floor, Vector3.Zero, 1, 1, 0, 0) };
        var frame = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with { MeshDraws = [fine, floor] };

        rig.Engine.MeshDemand = new SdfMeshDemand();
        rig.Engine.MeshDemand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        LandRootCut(frame: frame, rig: rig);
        float BandPixel() => MemoryMarshal.Cast<byte, float>(span: rig.Gpu.DeviceLocalOf(part: "mesh-entries").AsSpan())[(SdfMeshRecord.EntryBandWord + 4)];

        Assert.Equal(1f, BandPixel());
        var other = fine with { Band = default, Identity = "other" };
        var enlarged = frame with {
            MeshDraws = [fine, floor, .. Enumerable.Repeat(count: (SdfWorldTables.MinimumDrawCapacity - 1), element: other)],
        };

        rig.Gpu.DestinationPages = static (name, bytes) => ((name.Part == "mesh-draws")
            ? throw new GpuMemoryRefusedException(((long)bytes), "local", name.Part, byDevice: true) : null);
        RenderRootCut(frame: enlarged, rig: rig);
        Assert.Equal(((uint)SdfWorldTables.MinimumDrawCapacity), rig.Engine.MeshDrawCount);
        Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        var stamp = Stamp(tables: rig.Engine);

        Assert.Equal(1u, SdfVisibility.SourceOf(identity: Original(ref stamp, SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: 0))));
        Assert.Equal(0f, BandPixel());

        rig.Gpu.DestinationPages = null;
        RenderRootCut(frame: frame, rig: rig);
        Assert.Equal(2u, rig.Engine.MeshDrawCount);
        Assert.Equal(1f, BandPixel());
    }
    [Fact]
    public void AReachCutPreservesBothTiersAndRemapsTheSharedFloorRun() {
        using var rig = new Rig(1);

        var (rows, writer) = SdfMeshRows.Create();
        SdfRowChecks.Enabled = true;
        try {
            var entries = writer.AllocateEntries(count: 3);
            var placements = writer.Allocate(count: 5);
            var other = HostDraw(identity: "far", x: 50);
            var fine = HostDraw(identity: "detail", x: 0) with { Band = new(SdfMeshBandRole.Fine, Vector3.Zero, 1, 1, 2, 1) };
            var floor = HostDraw(identity: "floor", x: 0) with { Band = new(SdfMeshBandRole.Floor, Vector3.Zero, 1, 1, 0, 0) };

            writer.SetEntry(entries, 0, other.OwnLook);
            writer.SetEntry(entries, 1, fine.OwnLook);
            writer.SetEntry(entries, 2, floor.OwnLook);
            writer.Set(placements, 0, other with { Entry = 0 }, new(Host: 0));
            for (var copy = 0; (copy < 2); copy++) {
                var pose = Matrix4x4.CreateTranslation(xPosition: copy, yPosition: 0, zPosition: 0);

                writer.Set(placements, (1 + (2 * copy)), fine.PlacedAt(objectToWorld: pose) with { Entry = 1 }, new(Host: (copy + 1)));
                writer.Set(placements, (2 + (2 * copy)), floor.PlacedAt(objectToWorld: pose) with { Entry = 2 }, new(Host: (copy + 1)));
            }
            writer.Publish();
            var frame = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with { MeshRows = rows };

            rig.Engine.MeshDemand = new SdfMeshDemand();
            rig.Engine.MeshDemand.Observe(SdfDisplayDemand.Capture(frame, 1080));
            LandRootCut(frame: frame, rig: rig);
            Reach(grant: rig.Engine.Grant, value: 6f);
            rig.Engine.StageLandedMeshes(frame: frame);
            rig.Engine.SubmitUpload();
            Assert.Equal(4u, rig.Engine.MeshDrawCount);
            Assert.Equal(2, rig.Engine.MeshEntryCount);
            Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
            Assert.Contains("draws-shed=0 reach-shed=1 ", rig.Engine.DescribeLanding());
            var words = MemoryMarshal.Cast<byte, uint>(span: rig.Gpu.DeviceLocalOf(part: "mesh-entries").AsSpan());
            const int Band = SdfMeshRecord.EntryBandWord;

            Assert.Equal(BitConverter.SingleToUInt32Bits(value: 1f), words[(Band + 4)]);
            Assert.Equal(1u, words[(Band + 5)]);
            Assert.Equal(1u, words[(Band + 6)]);
            Assert.Equal(BitConverter.SingleToUInt32Bits(value: -1f), words[((SdfMeshRecord.EntryWords + Band) + 4)]);
            var records = MemoryMarshal.Cast<byte, uint>(span: rig.Gpu.DeviceLocalOf(part: "mesh-draws").AsSpan());

            for (var i = 0; (i < 4); i++) { Assert.Equal((i % 2), SdfMeshRegion.EntryOf(record: records[(i * SdfMeshRecord.DrawWords)..])); }
            Reach(grant: rig.Engine.Grant, value: float.PositiveInfinity);
            rig.Engine.StageLandedMeshes(frame: frame);
            rig.Engine.SubmitUpload();
            Assert.Equal(5u, rig.Engine.MeshDrawCount);
            Assert.Equal(3, rig.Engine.MeshEntryCount);
            Assert.Null(@object: rig.Engine.RowCheckFailure);
        } finally {
            SdfRowChecks.Enabled = false;
            writer.StartOver();
        }
    }
    [Fact]
    public void AStandingPrefixGrowsAndShrinksOnTheDeviceWithoutLandingItAgain() {
        using var rig = new Rig(1, meshPages: new GpuBufferPages((16L << 20)));

        rig.Gpu.DestinationPages = static (name, bytes) => ((name.Part == "mesh-region") ? new GpuBufferPages(((long)bytes)) : null);
        var small = HostDraw(identity: "standing", x: 1);
        var tail = small with { Mesh = new SdfMesh(new Vector3[(1 << 21)], new uint[] { 0, 1, 2 }) };
        var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1)) with { MeshDraws = new[] { small } };

        LandRootCut(frame: frame, rig: rig);
        frame = frame with { MeshDraws = new[] { small, tail }, MeshDrawsRevision = 1 };
        rig.Engine.Pack(frame: frame);
        Assert.False(condition: rig.Engine.OwesMesh(mesh: small.Mesh));
        Assert.True(condition: rig.Engine.MeshStands(mesh: small.Mesh));
        rig.Engine.SubmitUpload();
        var held = rig.Engine.MeshRegionBytes;
        // The arena's relocations of standing meshes are its compactions (the mesh store's line), which forgetting only
        // the tail leaves as they were.
        var relocations = rig.Engine.DescribeLanding().Split(' ').Single(predicate: value => value.StartsWith(comparisonType: StringComparison.Ordinal, value: "compactions="));

        frame = frame with { MeshDraws = new[] { small }, MeshDrawsRevision = 2 };
        rig.Engine.Pack(frame: frame);
        rig.Engine.SubmitUpload();
        var written = rig.Engine.DescribeLanding().Split(' ').Single(predicate: value => value.StartsWith(comparisonType: StringComparison.Ordinal, value: "written="));
        // The trim is served on the frame thread, as a residency serves it before every prepared frame.
        MemoryAccount.Shared.TrimCaches();
        ServiceTrim(tables: rig.Engine);
        rig.Engine.Pack(frame: frame);
        rig.Engine.SubmitUpload();
        LandRootCut(frame: frame, rig: rig);
        Assert.True(condition: (rig.Engine.MeshRegionBytes < held));
        Assert.True(condition: rig.Engine.MeshStands(mesh: small.Mesh));
        Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        Assert.Contains(relocations, rig.Engine.DescribeLanding());
        Assert.Contains(written, rig.Engine.DescribeLanding());
        Assert.Contains("owed=0B ", rig.Engine.DescribeLanding());
        Assert.DoesNotContain("gpu-carried=0B ", rig.Engine.DescribeLanding());
    }
    [Fact]
    public void ARefusedCachedFloorIsEvictedAndDoesNotCountAsPendingOrFailed() {
        var (program, _) = SdfMeshPathBakeLawTests.Program([SdfMeshPathBakeLawTests.Shapes[2]]);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            PlannedTier = group => group.FloorTier,
            Residency = "cached-floor",
        });
        var nominal = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, 100f,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            tier: group => group.FloorTier));
        var large = new SdfMesh(new Vector3[(1 << 21)], new uint[] { 0, 1, 2 });

        try {
            run.Bake.Library.Store(nominal.Sealed, large, nominal.MaterialOrder).Release();
            var draw = Assert.Single(collection: run.Dresser.Dress(frame).DressedDraws());

            Assert.Contains("floor-not-ready=1 ", run.Bake.DescribeFloors());

            using var rig = new Rig(1);

            rig.Engine.ForceMeshLimit(bytes: 0);
            var packed = Frame(program: rig.LiveProgram, time: 0f, transforms: Transforms(slots: 1)) with {
                MeshDraws = [HostDraw(identity: "floor", x: 1f) with { Mesh = draw.Mesh }],
            };

            RenderRootCut(frame: packed, rig: rig);
            Assert.True(condition: rig.Engine.RefusesMesh(mesh: draw.Mesh));
            run.Bake.ObserveResidency(tables: rig.Engine);
            var counts = run.Bake.DescribeFloors();

            Assert.Contains(actualString: counts, expectedSubstring: "floor-not-ready=0 ");
            Assert.Contains(actualString: counts, expectedSubstring: "floor-bake-failed=0 ");
            Assert.Contains(actualString: counts, expectedSubstring: "floor-evicted=1 ");
        } finally { large.Release(); }
    }
    [Fact]
    public void EachDrainedLandingReturnsItsStagingPromise() {
        using var rig = new Rig(1);
        var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1));

        string Reserved() => rig.Engine.DescribeLanding().Split(' ').Single(predicate: word =>
            word.StartsWith(comparisonType: StringComparison.Ordinal, value: "staging-reserved="));
        var before = Reserved();

        for (var i = 1; (i <= 8); i++) {
            var draw = HostDraw(identity: $"arrival-{i}", x: i);

            LandRootCut(frame: frame with { MeshDraws = new[] { draw } }, rig: rig);
            rig.Engine.GpuWork.Pump(tables: rig.Engine);
            Assert.True(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
            Assert.Equal(before, Reserved());
        }
    }
    [Fact]
    public void LandingCompletionAndStandingRequireTheRecordedPageGeneration() {
        var pages = new GpuBufferPages((16L << 20), GpuBufferPages.MinimumPageBytes);
        using var rig = new Rig(1, meshPages: pages);
        var draw = HostDraw(identity: "page-generation", x: 1);
        var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1)) with { MeshDraws = new[] { draw } };

        rig.Engine.Pack(frame: frame);
        rig.Engine.SubmitUpload();
        // A landing's words are packed on a worker ahead of the take (SdfMeshRegionStore.TryTakePackedLanding), so the pump
        // that starts the packing takes nothing: the job is in flight from the pump after the packing ends.
        Puck.Testing.TestLiveness.Until(reason: rig.Engine.DescribeLanding, step: () => {
            rig.Engine.GpuWork.Pump(tables: rig.Engine);
            return (rig.Engine.GpuWork.InFlight > 0);
        });
        Assert.False(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
        pages.SetWritable(count: 4096, firstPage: 0, writable: false);
        pages.SetWritable(count: 4096, firstPage: 0, writable: true);
        rig.Engine.GpuWork.Pump(tables: rig.Engine);
        Assert.False(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
        Assert.Contains("landing-stale=1", rig.Engine.DescribeLanding());
        LandRootCut(frame: frame, rig: rig);
        Assert.True(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
        pages.SetWritable(count: 4096, firstPage: 0, writable: false);
        pages.SetWritable(count: 4096, firstPage: 0, writable: true);
        Assert.False(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
        LandRootCut(frame: frame, rig: rig);
        Assert.True(condition: rig.Engine.MeshStands(mesh: draw.Mesh));
    }
    [Fact]
    public void ForcedAdmissionAndTrimShrinkAnOversizedRegionThroughTheOrdinaryRelocation() {
        SdfRowChecks.Enabled = true;
        try {
            using var rig = new Rig(slots: 1);
            // Large enough that its region is past the least region (SdfMeshRegionStore.GranuleBytes), which no fit shrinks.
            var mesh = new SdfMesh(positions: new Vector3[(1 << 21)], indices: new uint[] { 0, 1, 2 });
            var draw = new SdfMeshDraw(mesh, Matrix4x4.Identity, 0, "large");
            var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1)) with { MeshDraws = new[] { draw } };

            RenderRootCut(frame: frame, rig: rig);
            var held = rig.Engine.MeshRegionBytes;
            var shrinks = SdfRowChecks.ProcessWork.Read(kind: SdfRowChecks.Shrinks);

            rig.Engine.ForceMeshLimit(bytes: 0);
            MemoryAccount.Shared.TrimCaches();
            ServiceTrim(tables: rig.Engine);
            RenderRootCut(frame: frame, rig: rig);
            Assert.True(condition: (rig.Engine.MeshRegionBytes < held));
            Assert.Equal((shrinks + 1), SdfRowChecks.ProcessWork.Read(kind: SdfRowChecks.Shrinks));
            Assert.True(condition: rig.Engine.DrawsAwaitMeshes);
            Assert.Null(@object: rig.Engine.RowCheckFailure);
            output.WriteLine(message: $"region-before={held} region-after={rig.Engine.MeshRegionBytes} shrinks=1");
        } finally { SdfRowChecks.Enabled = false; }
    }
}
