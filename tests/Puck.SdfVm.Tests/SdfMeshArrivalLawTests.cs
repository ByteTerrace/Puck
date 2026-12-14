using System.Numerics;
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
        Assert.Null(BoundLights(rig.Engine));
        rig.Engine.SubmitUpload();
        Assert.Same(buffer, BoundLights(rig.Engine));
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
    [Fact]
    public void ForgettingOnlyATailRelandsStandingMeshesWhenTheDestinationShrinks() {
        using var rig = new Rig(1);
        var small = HostDraw(identity: "standing", x: 1);
        var tail = small with { Mesh = new SdfMesh(new Vector3[(1 << 21)], new uint[] { 0, 1, 2 }) };
        var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1)) with { MeshDraws = new[] { small } };

        LandRootCut(frame: frame, rig: rig);
        frame = frame with { MeshDraws = new[] { small, tail }, MeshDrawsRevision = 1 };
        rig.Engine.Pack(frame: frame);
        rig.Engine.SubmitUpload();
        var held = rig.Engine.MeshRegionBytes;
        // The arena's relocations of standing meshes are its compactions (the mesh store's line), which forgetting only
        // the tail leaves as they were.
        var relocations = rig.Engine.DescribeLanding().Split(' ').Single(predicate: value => value.StartsWith(comparisonType: StringComparison.Ordinal, value: "compactions="));

        frame = frame with { MeshDraws = new[] { small }, MeshDrawsRevision = 2 };
        rig.Engine.Pack(frame: frame);
        rig.Engine.SubmitUpload();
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
    }
    [Fact]
    public void ARefusedCachedFloorIsEvictedAndDoesNotCountAsPendingOrFailed() {
        var (program, _) = SdfMeshPathBakeLawTests.Program([SdfMeshPathBakeLawTests.Shapes[2]]);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            Residency = "cached-floor",
            PlannedTier = group => group.FloorTier,
        });
        var nominal = Assert.Single(SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, 100f,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            tier: group => group.FloorTier));
        var large = new SdfMesh(new Vector3[1 << 21], new uint[] { 0, 1, 2 });
        try {
            run.Bake.Library.Store(nominal.Sealed, large, nominal.MaterialOrder).Release();
            var draw = Assert.Single(run.Dresser.Dress(frame).DressedDraws());
            Assert.Contains("floor-not-ready=1 ", run.Bake.DescribeFloors());

            using var rig = new Rig(1);
            rig.Engine.ForceMeshLimit(0);
            var packed = Frame(rig.LiveProgram, 0f, Transforms(1)) with {
                MeshDraws = [HostDraw("floor", 1f) with { Mesh = draw.Mesh }],
            };
            RenderRootCut(rig, packed);
            Assert.True(rig.Engine.RefusesMesh(draw.Mesh));
            run.Bake.ObserveResidency(rig.Engine);
            var counts = run.Bake.DescribeFloors();
            Assert.Contains("floor-not-ready=0 ", counts);
            Assert.Contains("floor-bake-failed=0 ", counts);
            Assert.Contains("floor-evicted=1 ", counts);
        } finally { large.Release(); }
    }

    [Fact]
    public void EachDrainedLandingReturnsItsStagingPromise() {
        using var rig = new Rig(1);
        var frame = Frame(program: rig.LiveProgram, time: 0, transforms: Transforms(slots: 1));
        string Reserved() => rig.Engine.DescribeLanding().Split(' ').Single(word =>
            word.StartsWith("staging-reserved=", StringComparison.Ordinal));
        var before = Reserved();
        for (var i = 1; i <= 8; i++) {
            var draw = HostDraw(identity: $"arrival-{i}", x: i);
            LandRootCut(frame: frame with { MeshDraws = new[] { draw } }, rig: rig);
            rig.Engine.GpuWork.Pump(tables: rig.Engine);
            Assert.True(rig.Engine.MeshStands(draw.Mesh));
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
