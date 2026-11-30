using System.Numerics;
using System.Text;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Abstractions.Counting;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for the GPU work <see cref="SdfWorldTables"/> counts, driven over <see cref="FakeGpuDevice"/> so the tables' whole
/// CPU path runs without a device: the passes an upload counts, the exact counts of a first and of a still upload, that
/// the descriptor pools the tables state are the ones they create and that a device heap that cannot hold them refuses the
/// tables by name before they allocate, that a frame with no view is refused by name, what moves the revision, that
/// submission identity keeps increasing across a rebuild on the owner's ledger, and that a steady-state upload allocates
/// nothing.
/// </summary>
public sealed partial class SdfWorldTablesWorkLawTests {
    private const uint Extent = 64;

    [Fact]
    public void TheUploadPassesArePinned() {
        Assert.Equal(
            // The posed vertices and the world's shadows draw in the residency's upload, ahead of every view (SdfWorldShadows).
            expected: ["fillers", "upload", "environment", "pose", "shadows"],
            actual: SdfWorldTables.PassLabels.ToArray()
        );
        Assert.Equal(
            expected: [WorkClass.Deterministic, WorkClass.PerBackendDeterministic, WorkClass.Deterministic, WorkClass.Deterministic, WorkClass.PerBackendDeterministic],
            actual: SdfWorldTables.PassClasses.ToArray()
        );
    }
    [Fact]
    public void CopiedTransformRowsKeepCadenceWhileActualRowsAndCountChangesInvalidateIt() {
        using var rig = new Rig();
        var frame = rig.Frame;
        var empty = Signature();

        rig.Engine.SubmitUpload();
        var poses = rig.Engine.PoseRevision;

        frame = frame with { DynamicTransforms = Array.AsReadOnly(array: Array.Empty<DynamicTransform>()) };
        Assert.Equal(empty, Signature());
        rig.Engine.SubmitUpload();
        Assert.Equal((poses + 1), rig.Engine.PoseRevision);

        // Adding or removing an identity row changes the active count even though the always-bound empty row
        // already contains those same bytes. Collection copies still reseed history without changing geometry.
        var identity = new DynamicTransform(Vector3.Zero, Quaternion.Identity);

        frame = frame with { DynamicTransforms = new[] { identity } };
        var populated = Signature();

        Assert.NotEqual(actual: populated, expected: empty);
        frame = frame with { DynamicTransforms = Array.AsReadOnly(array: frame.DynamicTransforms.ToArray()) };
        Assert.Equal(populated, Signature());
        frame = frame with { DynamicTransforms = Array.Empty<DynamicTransform>() };
        var removed = Signature();

        Assert.NotEqual(actual: removed, expected: populated);
        frame = frame with { DynamicTransforms = Array.AsReadOnly(array: Array.Empty<DynamicTransform>()) };
        Assert.Equal(removed, Signature());

        // Each component changes independently; reverting the previous case must not supply its invalidation.
        foreach (var changed in new[] {
            identity with { Position = Vector3.UnitX },
            identity with { Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f) },
            identity with { Lanes = Vector4.One },
        }) {
            frame = frame with { DynamicTransforms = new[] { identity } };
            var previous = Signature();

            frame = frame with { DynamicTransforms = new[] { changed } };
            var current = Signature();

            Assert.NotEqual(actual: current, expected: previous);
            frame = frame with { DynamicTransforms = Array.AsReadOnly(array: frame.DynamicTransforms.ToArray()) };
            Assert.Equal(current, Signature());
        }

        ulong Signature() {
            rig.Engine.Pack(frame: frame);
            rig.Engine.UpdateTablesSignature();
            return rig.Engine.ViewSignature(frame: frame, view: 0);
        }
    }
    [Fact]
    public void AViewsCadenceSignatureTracksOnlyItsOwnQuality() {
        using var rig = new Rig();
        var views = new[] { rig.Frame.Views[0], rig.Frame.Views[0] };
        // An authored obscurance profile, without which no view's ambient occlusion switch changes what it shades.
        var frame = rig.Frame with { Views = views, Settings = rig.Frame.Settings with { AmbientObscurance = new SdfAmbientOcclusion(Radius: 1f, Strength: 1f) } };
        var first = rig.Engine.ViewSignature(frame: frame, view: 0);

        Assert.Equal(actual: rig.Engine.ViewSignature(frame: frame, view: 1), expected: first);
        // A producer rewrites what a frame borrows only in a capture, after which the tables read their frame afresh; a
        // copy stands for one here.
        views[1] = views[1] with { Quality = new SdfViewQuality { DisableAmbientOcclusion = true } };
        frame = frame with { };
        var second = rig.Engine.ViewSignature(frame: frame, view: 1);

        Assert.NotEqual(actual: second, expected: first);
        Assert.Equal(actual: rig.Engine.ViewSignature(frame: frame, view: 0), expected: first);
        views[0] = views[0] with { Quality = new SdfViewQuality { DisableSoftShadows = true } };
        frame = frame with { };
        Assert.NotEqual(actual: rig.Engine.ViewSignature(frame: frame, view: 0), expected: first);
        Assert.Equal(actual: rig.Engine.ViewSignature(frame: frame, view: 1), expected: second);
    }
    [Fact]
    public void TheDescriptorPoolsTheTablesStateAreThePoolsTheyCreate() {
        using var rig = new Rig();

        // Tables create region-copy, the first attached tables the presentation's mesh-region store's (its region's copy,
        // moves and gathers), then strided-history-copy and World pools, then one for each shadow entry the world cannot
        // shadow without, which the shadows take when they are made. Admission also reserves the bake and probe clients'
        // pools (the probe's scatters' copy pool among them), which the residency creates after the tables; a standalone
        // tables fixture has none.
        var copyPool = SdfWorldTables.DescriptorPools[1];
        var stridedPool = GpuBufferStridedCopy.PoolSizes(frameSlotCount: SdfWorldTables.FrameRingSize, recordingCount: 2);
        var shadowPools = SdfWorldTables.DescriptorPools[^7..^3];

        Assert.Equal(
            expected: [copyPool, .. SdfMeshRegionStore.DescriptorPools, stridedPool, SdfWorldTables.DescriptorPoolSizes, .. shadowPools],
            actual: rig.Gpu.PoolsCreated
        );
        Assert.Equal(
            expected: [SdfWorldTables.DescriptorPoolSizes, copyPool, .. SdfMeshRegionStore.DescriptorPools, stridedPool, .. shadowPools],
            actual: SdfWorldTables.DescriptorPools[..^3]
        );
    }
    [Fact]
    public void TablesTheDeviceHeapCannotHoldAreRefusedByNameBeforeTheyAllocate() {
        var gpu = new FakeGpuDevice();
        var demand = SdfWorldTables.DescriptorPools.Aggregate(
            func: static (sum, pool) => (sum + pool.HeapDescriptors),
            seed: 0U
        );
        // The handshake's pass set holds the samplers, so the tables also need sampler descriptors.
        var samplers = SdfWorldTables.DescriptorPools.Aggregate(
            func: static (sum, pool) => (sum + pool.SamplerHeapDescriptors),
            seed: 0U
        );
        var options = new SdfWorldTablesOptions(
            Program: Program()
        );

        GpuDescriptorHeapBudget Heap(uint views) => new(capabilities: (GpuDeviceCapabilities.FromDirectX(
            resourceBindingTier: 3,
            rootSignatureVersion: "1.1",
            samplerHeapSize: 0,
            shaderModel: "6.6",
            staticSamplerHeapSize: 0,
            viewHeapSize: 0
        ) with {
            ViewHeapSize = views,
        }));

        gpu.DescriptorHeap = Heap(views: (demand - 1U));

        var refusal = Assert.Throws<GpuDescriptorHeapRefusalException>(testCode: () => SdfWorldTables.CheckAdmission(
            device: gpu,
            options: options
        ));

        Assert.StartsWith(
            actualString: refusal.Message,
            expectedStartString: $"[{GpuDescriptorHeapBudget.RefusalCode}] 'SDF world tables' needs {demand} view and {samplers} sampler descriptors in {SdfWorldTables.DescriptorPools.Length} pool(s) and is refused: "
        );
        Assert.Empty(collection: gpu.PoolsCreated);

        gpu.DescriptorHeap = Heap(views: demand);
        SdfWorldTables.CheckAdmission(
            device: gpu,
            options: options
        );
        Assert.Equal(
            actual: (gpu.DescriptorHeap.FreeViewDescriptors, gpu.DescriptorHeap.LivePools),
            expected: (demand, 0)
        );
    }
    [Fact]
    public void AFirstUploadWritesTheTablesAndAStillOneWritesNothing() {
        using var rig = new Rig();

        // An upload is published by the next one, which observes its fence.
        rig.Render();
        rig.Render();
        AssertFirstUpload(rig);

        // The world's shadows spread their first redraws over several uploads; once they stand, a still upload, which the
        // one after it publishes, writes, copies and dispatches nothing.
        var uploads = 2L;

        for (; !rig.Engine.ShadowsStand; uploads++) {
            Assert.True(condition: (uploads < 600L), userMessage: "The world's shadows never stood.");
            rig.Render();
        }
        rig.Render();
        rig.Render();
        var sample = new GpuWorkSample();
        Assert.True(rig.Engine.Work.TryReadCompleted(sample));
        Assert.Equal((uploads + 1L), sample.Submission);
        foreach (var kind in new[] { GpuWork.HostVisibleUploadBytes, GpuWork.Copies, GpuWork.Dispatches }) {
            var column = GpuWork.SubmissionKinds.IndexOf(kind);
            for (var pass = 0; pass < sample.PassCount; pass++) {
                sample.TryGetPassCount(pass, column, out var count);
                Assert.Equal(0, count);
            }
        }
    }
    // The tables render no view of their own, so a frame of no views is refused by name before anything is packed, and the
    // next frame packs as the first would have.
    [Fact]
    public void AFrameWithNoViewsIsRefusedByName() {
        using var rig = new Rig();

        var refusal = Assert.Throws<ArgumentException>(testCode: () => rig.Engine.Pack(frame: rig.Frame with {
            Views = [],
        }));

        Assert.StartsWith(
            actualString: refusal.Message,
            expectedStartString: "A frame renders at least one view."
        );

        rig.Render();
        rig.Render();
        AssertFirstUpload(rig);
    }
    [Fact]
    public void ProgramUploadsAndInstalledKernelReloadsMoveTheRevision() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        rig.Render();
        rig.Render();
        Assert.True(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        Assert.Equal(expected: 1L, actual: sample.Revision);

        rig.Engine.UploadProgram(program: rig.Frame.Program);
        Assert.False(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        rig.Render();
        rig.Render();
        Assert.True(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        Assert.Equal(expected: 2L, actual: sample.Revision);

        // Unchanged bytecode installs nothing and keeps the revision; a changed kernel installs and moves it.
        Assert.Equal(expected: 0, actual: rig.Reload(kernels: SdfTestPipelines.Kernels(mask: 1)));
        rig.Render();
        rig.Render();
        Assert.True(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        Assert.Equal(expected: 2L, actual: sample.Revision);

        Assert.Equal(expected: 1, actual: rig.Reload(kernels: SdfTestPipelines.Kernels(mask: 2)));
        Assert.False(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        rig.Render();
        rig.Render();
        Assert.True(condition: rig.Engine.Work.TryReadCompleted(sample: sample));
        Assert.Equal(expected: 3L, actual: sample.Revision);
    }
    [Fact]
    public void SubmissionIdentityKeepsIncreasingAcrossARebuildOnTheOwnersLedger() {
        var ledger = new GpuWorkLedger(
            framesInFlight: SdfWorldTables.FrameRingSize,
            name: "gpu.test"
        );
        var sample = new GpuWorkSample();
        long before;

        var gpu = new FakeGpuDevice();
        using (var rig = new Rig(ledger: ledger, device: gpu)) {
            rig.Render();
            rig.Render();
            Assert.True(condition: ledger.TryReadCompleted(sample: sample));
            before = sample.Submission;
        }

        // What an owner does when it drops the tables: nothing reads available until the rebuilt tables complete.
        ledger.Invalidate();
        Assert.False(condition: ledger.TryReadCompleted(sample: sample));

        using (var rig = new Rig(ledger: ledger, device: gpu)) {
            rig.Render();
            rig.Render();
            Assert.True(condition: ledger.TryReadCompleted(sample: sample));
            Assert.True(
                condition: (sample.Submission > before),
                userMessage: $"The rebuilt tables' submission {sample.Submission} did not follow {before}."
            );
        }
    }
    [Fact]
    public void AFencedUploadPublishesOnTheNextAndASteadyStateUploadAllocatesNothing() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        void Upload() {
            rig.Render();
            _ = rig.Engine.Work.TryReadCompleted(sample: sample);
        }

        for (var warm = 0; (warm < 4); warm++) {
            Upload();
        }

        var submission = sample.Submission;

        Upload();
        Assert.Equal(expected: (submission + 1L), actual: sample.Submission);
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: Upload));
    }

    private static SdfProgram Program() {
        var builder = new SdfProgramBuilder();

        builder.Sphere(
            material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)),
            radius: 1f
        );

        return builder.Build();
    }

    private static void AssertFirstUpload(Rig rig) {
        var sample = new GpuWorkSample();
        Assert.True(rig.Engine.Work.TryReadCompleted(sample));
        Assert.Equal(1, sample.Submission);
        var pass = sample.PassLabels.IndexOf("upload");
        Assert.True(sample.TryGetPassCount(pass, GpuWork.SubmissionKinds.IndexOf(GpuWork.HostVisibleUploadBytes), out var bytes));
        Assert.True(bytes > 0);
        Assert.True(sample.TryGetPassCount(pass, GpuWork.SubmissionKinds.IndexOf(GpuWork.BufferCopyBytes), out var copied));
        Assert.True(copied > 0);
    }
    private sealed class Rig : IDisposable {
        public Rig(GpuWorkLedger? ledger = null, bool holdFences = false, bool distinctBuffers = false, FakeGpuDevice? device = null, SdfShadeProgram? shadeDefault = null) {
            var gpu = device ?? new FakeGpuDevice(holdFences: holdFences, trackObjects: distinctBuffers, clock: VirtualClock.ForDevice()) { DistinctBuffers = distinctBuffers };

            Gpu = gpu;

            var program = Program();
            var owned = (ledger ?? new GpuWorkLedger(
                framesInFlight: SdfWorldTables.FrameRingSize,
                name: "gpu.sdf-tables"
            ));

            RegionCopy = SdfTestPipelines.RegionCopy(
                device: gpu,
                ledger: owned
            );
            MeshRaster = SdfTestPipelines.MeshRaster(
                device: gpu,
                ledger: owned
            );
            ShadowRaster = SdfTestPipelines.ShadowRaster(
                device: gpu,
                ledger: owned
            );
            GlassRaster = SdfTestPipelines.GlassRaster(
                device: gpu,
                ledger: owned
            );
            Occlusion = SdfTestPipelines.Occlusion(
                device: gpu,
                ledger: owned
            );
            Pipelines = SdfTestPipelines.Build(
                device: gpu,
                kernels: SdfTestPipelines.Kernels(),
                cache: Cache
            );
            Engine = new SdfWorldTables(
                device: gpu,
                options: new SdfWorldTablesOptions(
                    Program: program,
                    WorkLedger: owned,
                    ShadeDefault: shadeDefault
                ),
                pipelines: Pipelines,
                meshRaster: MeshRaster,
                shadowEntryRaster: ShadowRaster,
                shadowRaster: ShadowRaster,
                shadowExitRaster: ShadowRaster,
                shadowGlassRaster: ShadowRaster,
                glassRaster: GlassRaster,
                occlusion: Occlusion,
                regionCopy: RegionCopy.Compute!
            );
            // Under the levers a World presents with (WorldRenderSettings): with them off every static shadow layer is drawn
            // again on every upload (SdfUpdateRates.ShadowDistant), so no upload would be still.
            Frame = new SdfFrame(
                Program: program,
                ProgramChanged: false,
                Time: 0f,
                Views: [new SdfViewSnapshot(
                    Camera: CameraSnapshot.LookAt(
                        fieldOfViewRadians: 1f,
                        position: new Vector3(x: 0f, y: 0f, z: -5f),
                        target: Vector3.Zero,
                        viewportHeight: Extent,
                        viewportWidth: Extent
                    ),
                    Region: new NormalizedRect(
                        Height: 1f,
                        Width: 1f,
                        X: 0f,
                        Y: 0f
                    )
                )]
            ) { ShadeDefault = shadeDefault, UpdateRates = SdfUpdateRates.All };
        }

        public GpuPassPipelineCache Cache { get; } = new();
        // The device's clock when it was made with a stepped one; a frame the law drives moves it one display period.
        public VirtualClock? Clock => (Gpu.Clock as VirtualClock);
        // Lets one display period pass, as the next frame a law drives would.
        public void Step() => Clock?.Advance(by: VirtualClock.Frame);
        public SdfWorldTables Engine { get; }
        public SdfFrame Frame { get; }
        public FakeGpuDevice Gpu { get; }
        public GpuPassPipeline MeshRaster { get; }
        public SdfWorldPipelines Pipelines { get; }
        public GpuPassPipeline RegionCopy { get; }
        public GpuPassPipeline ShadowRaster { get; }
        public GpuPassPipeline GlassRaster { get; }
        public GpuPassPipeline Occlusion { get; }

        public void Dispose() {
            Engine.Dispose();
            Pipelines.Dispose();
            RegionCopy.Dispose();
            MeshRaster.Dispose();
            ShadowRaster.Dispose();
            GlassRaster.Dispose();
            Occlusion.Dispose();
        }
        // Prepares a reload of the rig's pipelines and installs it, as a residency does across two produced frames.
        public int Reload(SdfKernelSet kernels) {
            using var reflector = SdfTestPipelines.Reflector();
            using var reload = Pipelines.PrepareReload(
                cache: Cache,
                device: Gpu,
                kernels: kernels,
                reflector: reflector
            );

            reload.WaitAsync(cancellationToken: CancellationToken.None).GetAwaiter().GetResult();

            return Engine.InstallReload(reload: reload);
        }
        // Packs the rig's frame and submits its upload, as a view's first pass of a frame does.
        public void Render() {
            Engine.Pack(frame: Frame);
            Engine.SubmitUpload();
        }
        public string Report() {
            var text = new StringBuilder();

            _ = GpuWorkReport.AppendCompleted(
                builder: text,
                sample: new GpuWorkSample(),
                source: Engine.Work
            );

            return text.ToString();
        }
    }
}
