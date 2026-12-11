using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The light selection law reads the process-wide cadence counts as a delta, so the class runs alone.
[Collection(name: ProcessWorkCollection.Name)]
public sealed class SdfShadeDispatchTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPaddedGroupIsCoveredOnceAndEveryJobFits(bool glass) {
        var shade = SdfShadeProgram.Compile(new("clock", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "clock"))]));
        var plan = SdfShadeDispatch.Plan(8193, 4321, [shade, shade], SdfShadeProgram.MaxLightWalk, glass);
        Assert.Equal([shade.Identity], plan.Identities);
        uint end = 0;
        foreach (var job in plan.Jobs) {
            Assert.Equal(end, job.FirstGroup);
            Assert.InRange(job.Groups, 1u, 65535u);
            // Glass prices every interface of the pixel's layer list (SdfWorldPackage.GlassLayers, the same number).
            Assert.Equal(job.Groups * 64UL * shade.PixelWork(SdfShadeProgram.MaxLightWalk) * (glass ? SdfShadeProgram.GlassInterfaces : 1UL), job.Work);
            Assert.InRange(job.Work, 1UL, SdfShadeDispatch.MaxJobWork);
            end += job.Groups;
        }
        Assert.Equal(((8193u + 7) / 8) * ((4321u + 7) / 8), end);
    }

    // A bin's count exists only on the GPU, so each bin records enough jobs to hold every tile of the extent, and each job
    // of a bin that may run a program fits the bound; tiles with no program, and an extent with no program, run only the
    // engine's fixed stage and are one dispatch within the group-count limit.
    [Fact]
    public void EveryBinHoldsTheExtentAndEveryAuthoredJobFits() {
        var shade = SdfShadeProgram.Compile(new("clock", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "clock"))]));
        var tiles = ((1920u + 7) / 8) * ((1080u + 7) / 8);
        var plan = SdfShadeDispatch.PlanBins(1920, 1080, [shade], SdfShadeProgram.MaxLightWalk);

        Assert.True(plan.Binned);
        Assert.Empty(plan.Jobs);
        Assert.Equal([shade.Identity], plan.Identities);
        Assert.Equal(2, plan.Bins.Count);
        Assert.Equal(1u, plan.Bins[0].Jobs);
        Assert.Equal(65535u, plan.Bins[0].Width);
        Assert.Equal(64UL * shade.PixelWork(SdfShadeProgram.MaxLightWalk), plan.Bins[1].TileWork);
        Assert.InRange(plan.Bins[1].Width * plan.Bins[1].TileWork, 1UL, SdfShadeDispatch.MaxJobWork);
        foreach (var bin in plan.Bins) {
            Assert.InRange(bin.Jobs, 1u, tiles);
            Assert.True((ulong)bin.Jobs * bin.Width >= tiles);
            Assert.True((ulong)(bin.Jobs - 1u) * bin.Width < tiles);
        }

        var job = Assert.Single(SdfShadeDispatch.Plan(1920, 1080, [], SdfShadeProgram.MaxLightWalk, glass: false).Jobs);

        Assert.Equal(0u, job.FirstGroup);
        Assert.Equal(tiles, job.Groups);
    }

    // The views filter rates a tile only while its pass block's first quarter width is nonzero (sdfShadeQuarterRecorded),
    // and the bins pass writes the arguments of every bin whose width is nonzero, both from the one committed plan. So the
    // widths a plan writes hold its quarter bins all or none, and all only for a binned plan of a view that asks for a
    // coarser rate and runs a program: a filter never rates a tile no quarter job shades.
    [Theory]
    [InlineData(false, false, 2, true)]
    [InlineData(true, false, 1, true)]
    [InlineData(true, true, 2, true)]
    [InlineData(true, false, 2, false)]
    [InlineData(true, false, 2, true)]
    public void APlanWritesItsQuarterWidthsAllOrNoneAndOnlyWhenRated(bool binned, bool glass, int maxRate, bool programs) {
        var shade = SdfShadeProgram.Compile(new("clock", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "clock"))]));
        var basis = SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: 64u);
        var frame = basis with { Settings = basis.Settings with { ViewsRate = new SdfViewsRate(MaxRate: maxRate), ShadeDefault = shade, ShadePrograms = programs } };
        var plan = SdfShadeDispatch.For(previous: null, frame: frame, view: 0, width: 1920u, height: 1080u, tableLights: 0, selectedLights: 0, glass: glass,
            tier: SdfShadeTier.Interpreted, binned: binned);
        var block = new byte[SdfFrameBlock.SizeBytes];
        var widths = (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.ShadeBinWidths);

        SdfFrameBlock.WriteShadeBins(block: block, plan: plan);
        uint Width(uint bin) => BinaryPrimitives.ReadUInt32LittleEndian(source: block.AsSpan(start: widths + ((int)bin * sizeof(uint))));
        var rated = (binned && !glass && (maxRate > 1) && programs);

        for (var bin = SdfWorldPackage.ShadeBinQuarter; (bin < SdfWorldPackage.ShadeBins); bin++) {
            Assert.Equal(expected: rated, actual: (Width(bin: bin) != 0u));
        }
    }

    [Fact]
    public void SelectedProgramsAloneSupplyCadenceReads() {
        SdfShadeProgram Read(string name) => SdfShadeProgram.Compile(new(name, [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: name))]));
        var appearance = new SdfAppearance([new(System.Numerics.Vector3.One)]);
        Assert.Equal(SdfShadeReads.Clock, appearance.ResolveShadeReads(true, Read("clock")));
        Assert.Equal(SdfShadeReads.World2, appearance.ResolveShadeReads(true, Read("lanes.world2")));
        Assert.Equal(SdfShadeReads.None, appearance.ResolveShadeReads(true, Read("material.roughness")));
        Assert.Equal(SdfShadeReads.None, appearance.ResolveShadeReads(false, Read("clock")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PlanPricesTheViewsMaskByStepAndSteadyDispatchAllocatesNothing(bool glass, bool binned) {
        var surface = SdfShadeProgram.Compile(new("surface", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "clock"))]));
        var rim = SdfShadeProgram.Compile(new("rim", [], [new(SdfShadePhase.Surface, "specular", new("input", Name: "material.roughness"))]));
        var fallback = SdfShadeProgram.Compile(new("fallback", [], [new(SdfShadePhase.Surface, "roughness", new("input", Name: "lanes.world2"))]));
        var builder = new SdfProgramBuilder();
        var m0 = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One) { Shade = surface });
        var m1 = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One) { Shade = rim });

        builder.Sphere(radius: 1f, material: m0);
        builder.Sphere(radius: 0.5f, material: m1);
        var program = builder.Build();

        // 32 point lights spaced along +Z so moving the camera crosses light ranges and changes visible light count.
        var lights = new SdfLights { Count = 32 };

        for (var index = 0; (index < 32); index++) {
            lights.Set(index: index, light: new SdfLight(
                Color: Vector3.One,
                Direction: new Vector3(x: 0f, y: 0f, z: (index * 5f)),
                DynamicSlot: SdfProgram.NoDynamicTransformSlot,
                Kind: SdfLightKind.Point,
                Param: 6f,
                Shadows: false,
                Weight: 10f
            ));
        }

        SdfViewSnapshot ViewAt(float z) => new(
            Camera: CameraSnapshot.LookAt(
                fieldOfViewRadians: 1f,
                position: new Vector3(x: 0f, y: 0f, z: z),
                target: new Vector3(x: 0f, y: 0f, z: (z + 10f)),
                viewportHeight: 1080,
                viewportWidth: 1920
            ),
            Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
        );

        var views = new SdfViewSnapshot[] { ViewAt(z: -20f) };
        var frame = new SdfFrame(Program: program, ProgramChanged: false, Time: 0f, Views: views) {
            FarDistance = 40f,
            Lights = lights,
            ShadeDefault = fallback,
            ShadePrograms = true,
        };

        Span<int> scratch = stackalloc int[32];
        var camNear = views[0].Camera;
        var countNear = SdfLightSelection.Select(camera: in camNear, destination: scratch, exposure: 0f, far: frame.FarDistance, lights: lights);

        views[0] = ViewAt(z: 50f);
        var camMid = views[0].Camera;
        var countMid = SdfLightSelection.Select(camera: in camMid, destination: scratch, exposure: 0f, far: frame.FarDistance, lights: lights);

        views[0] = ViewAt(z: 180f);
        var camFar = views[0].Camera;
        var countFar = SdfLightSelection.Select(camera: in camFar, destination: scratch, exposure: 0f, far: frame.FarDistance, lights: lights);

        // Prove the test actually crosses light ranges with distinct visible counts.
        Assert.NotEqual(expected: countNear, actual: countMid);
        Assert.NotEqual(expected: countMid, actual: countFar);

        SdfShadeDispatch Plan(SdfShadeDispatch? previous, int selectedLights) =>
            SdfShadeDispatch.For(previous: previous, frame: frame, view: 0, width: 1920u, height: 1080u, tableLights: lights.Count, selectedLights: selectedLights, glass: glass, tier: SdfShadeTier.Interpreted, binned: binned);

        // A count within the same walk step keeps the plan; one past it prices the walk it bounds, and city-scale counts
        // clamp to SdfShadeProgram.MaxLightWalk.
        var full = Plan(previous: null, selectedLights: 32);
        var stepped = Plan(previous: full, selectedLights: 30);
        var near = Plan(previous: stepped, selectedLights: countNear);

        Assert.Same(expected: full, actual: stepped);
        Assert.Equal(expected: SdfShadeDispatch.WalkStep * 4u, actual: SdfShadeDispatch.WalkBound(selectedLights: 32, tableLights: 32));
        Assert.Equal(expected: SdfShadeProgram.MaxLightWalk, actual: SdfShadeDispatch.WalkBound(selectedLights: 512, tableLights: 512));
        Assert.True(SdfShadeDispatch.WalkBound(selectedLights: countNear, tableLights: 32) < 32u);
        Assert.NotSame(expected: full, actual: near);
        Assert.True(Cost(plan: near) <= Cost(plan: full));

        var current = near;

        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => current = Plan(previous: current, selectedLights: countNear)));
        Assert.Same(expected: near, actual: current);

        static ulong Cost(SdfShadeDispatch plan) =>
            ((plan.Bins.Count != 0) ? plan.Bins[^1].TileWork : plan.Jobs.Max(selector: static job => (job.Work / job.Groups)));
    }

    [Fact]
    public void ViewLightSelectionIsComputedOncePerViewAcrossPassBlocks() {
        const int SplitViews = 4;
        const int PassesPerView = 12;

        var program = SdfTestFrames.UnitSphere();
        var gpu = new FakeGpuDevice();
        var ledger = new GpuWorkLedger(framesInFlight: SdfWorldTables.FrameRingSize, name: "gpu.sdf-tables.light-selection");
        var cache = new GpuPassPipelineCache();

        using var regionCopy = SdfTestPipelines.RegionCopy(device: gpu, ledger: ledger);
        using var meshRaster = SdfTestPipelines.MeshRaster(device: gpu, ledger: ledger);
        using var shadowRaster = SdfTestPipelines.ShadowRaster(device: gpu, ledger: ledger);
        using var glassRaster = SdfTestPipelines.GlassRaster(device: gpu, ledger: ledger);
        using var occlusion = SdfTestPipelines.Occlusion(device: gpu, ledger: ledger);
        using var pipelines = SdfTestPipelines.Build(device: gpu, kernels: SdfTestPipelines.Kernels(), cache: cache);
        using var tables = new SdfWorldTables(
            device: gpu,
            options: new SdfWorldTablesOptions(Program: program, WorkLedger: ledger),
            pipelines: pipelines,
            meshRaster: meshRaster,
            shadowEntryRaster: shadowRaster,
            shadowRaster: shadowRaster,
            shadowExitRaster: shadowRaster,
            shadowGlassRaster: shadowRaster,
            glassRaster: glassRaster,
            occlusion: occlusion,
            regionCopy: regionCopy.Compute!
        );

        var lights = new SdfLights { Count = 200 };

        for (var index = 0; (index < 200); index++) {
            lights.Set(index: index, light: new SdfLight(
                Color: Vector3.One,
                Direction: new Vector3(x: (index * 8f), y: 0f, z: 0f),
                DynamicSlot: SdfProgram.NoDynamicTransformSlot,
                Kind: SdfLightKind.Point,
                Param: 10f,
                Shadows: false,
                Weight: 10f
            ));
        }

        var occluders = new SdfOccluders();

        Assert.True(condition: occluders.TryAdd(occluder: new SdfOccluder { Center = new Vector3(x: 40f, y: 0f, z: -2f), Radius = 1f, Reach = 4f, Strength = 1f }));

        var views = new SdfViewSnapshot[SplitViews];

        for (var view = 0; (view < SplitViews); view++) {
            var x = (view * 40f);

            views[view] = new SdfViewSnapshot(
                Camera: CameraSnapshot.LookAt(
                    fieldOfViewRadians: 1f,
                    position: new Vector3(x: x, y: 0f, z: -10f),
                    target: new Vector3(x: x, y: 0f, z: 0f),
                    viewportHeight: 540,
                    viewportWidth: 960
                ),
                Region: new NormalizedRect(Height: 0.5f, Width: 0.5f, X: 0f, Y: 0f)
            );
        }

        var frame = new SdfFrame(Program: program, ProgramChanged: false, Time: 0f, Views: views) {
            FarDistance = 40f,
            Lights = lights,
            Occluders = occluders,
        };
        tables.Pack(frame: frame);
        var block = new byte[SdfFrameBlock.SizeBytes];
        var occluderOffset = checked((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.OccluderMask));
        var directionalOffset = checked((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.DirectionalLightMask));
        var rangedOffset = checked((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.RangedLightMask));
        var before = SdfCadenceWork.ProcessWork.Read(kind: SdfCadenceWork.LightSelections);

        var selectedScratch = new int[lights.Count];

        for (var view = 0; (view < SplitViews); view++) {
            var camera = views[view].Camera;
            var expectedCount = SdfLightSelection.Select(camera: in camera, destination: selectedScratch, exposure: 1f, far: frame.FarDistance, lights: lights);
            var expectedOccluders = SdfLightSelection.SelectOccluders(camera: in camera, exposure: 1f, far: frame.FarDistance, selectedLights: selectedScratch.AsSpan(start: 0, length: expectedCount), lights: lights, occluders: occluders);
            var expectedLights = SdfViewLights.Of(lights: lights, occluders: expectedOccluders, selected: selectedScratch.AsSpan(start: 0, length: expectedCount));
            var expectedMasked = selectedScratch.AsSpan(start: 0, length: expectedCount).ToArray().Count(predicate: index => (index < BitWords.MaskBits));

            for (var pass = 0; (pass < PassesPerView); pass++) {
                Assert.Equal(expected: expectedCount, actual: tables.SelectedLightCountOf(frame: frame, view: view, glass: false));
                SdfFrameBlock.Write(
                    block: block,
                    frame: frame,
                    height: 540u,
                    selection: tables.ViewLightsOf(frame: frame, view: view),
                    tables: tables.PassValues,
                    view: view,
                    width: 960u
                );

                Assert.Equal(expected: expectedOccluders, actual: MaskAt(block: block, offset: occluderOffset));
                Assert.Equal(expected: expectedLights.Directional, actual: MaskAt(block: block, offset: directionalOffset));
                Assert.Equal(expected: expectedLights.Ranged, actual: MaskAt(block: block, offset: rangedOffset));
                Assert.Equal(expected: expectedMasked, actual: BitWords.Count(mask: (expectedLights.Directional | expectedLights.Ranged)));
                Assert.Equal(expected: UInt128.Zero, actual: (expectedLights.Directional & expectedLights.Ranged));
            }
        }

        // 48 pass blocks across 4 views computed light selection once per view (4 total).
        Assert.Equal(expected: SplitViews, actual: (SdfCadenceWork.ProcessWork.Read(kind: SdfCadenceWork.LightSelections) - before));

        // Invalidating view inputs recomputes once on the next frame.
        tables.UpdateTablesSignature();
        var afterReset = SdfCadenceWork.ProcessWork.Read(kind: SdfCadenceWork.LightSelections);

        for (var pass = 0; (pass < PassesPerView); pass++) {
            _ = tables.SelectedLightCountOf(frame: frame, view: 0, glass: false);
        }
        Assert.Equal(expected: 1L, actual: (SdfCadenceWork.ProcessWork.Read(kind: SdfCadenceWork.LightSelections) - afterReset));

        static UInt128 MaskAt(byte[] block, int offset) {
            var mask = UInt128.Zero;

            for (var word = 0; (word < 4); word++) {
                mask |= (((UInt128)BinaryPrimitives.ReadUInt32LittleEndian(source: block.AsSpan(start: (offset + (word * sizeof(uint)))))) << (32 * word));
            }

            return mask;
        }
    }
}
