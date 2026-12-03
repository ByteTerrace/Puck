using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public abstract partial class SdfWorldPassesTestBase {
    private const string Feed = "test.feed";

    // One sdf.world instance, "world", over a frame on the upload model, optionally reading a feed that hands out a
    // tainted image until it fills. Construction produces until the view has rendered its installed graph.
    private protected sealed class TemporalRig : IDisposable {
        private static readonly string[] Names = ["world"];
        private static readonly RenderGraphRoot[] Roots = [new RenderGraphRoot(Height: 1, Instance: "world", Width: 1)];
        // The device's clock moves one display period for each frame the rig produces, so the frames it drives, never the
        // wall time they take, decide when the background work they meter lands.
        private readonly VirtualClock m_clock = VirtualClock.ForDevice();
        // The frames that carry the clock past the volume's lighting interval (a tenth of a second).
        private const int SettledFrames = 8;
        // The most uploads one shadow redraw is spread over (SdfMeshOcclusion.MaxSlices), which bounds a first redraw.
        private const int MostShadowShares = 256;
        // The most frames the volume's first lighting, or a relight, may take to settle. Each frame is a round trip of the
        // probe service's jobs (the rig waits out host work between frames), and a first lighting traces and relights every
        // probe of the window at the jobs' unmeasured prior rates.
        private const int SettleFrames = 200_000;
        private readonly UploadModelGpu m_gpu;

        private readonly FrameContext m_context;
        private readonly TaintingFeed? m_feed;
        private readonly SdfSkyEnvironmentPasses? m_environment;

        private SdfFrame m_sourceFrame;
        private long m_index;
        private ulong m_rendered;

        public TemporalRig(int views, bool cadence = false, bool feed = false, bool secondResidency = false, bool temporal = false, float renderScale = 1f, Puck.SignedDistance.SdfLights? lights = null, Action<SdfSky>? sky = null, bool environment = false, bool glass = false, int displayHertz = 0) {
            m_gpu = new UploadModelGpu(clock: m_clock);
            // The residencies, the runtime and the feed own native storage that has no finalizer, so a construction that throws
            // (a volume that never settles) releases what it built before it propagates.
            try {
                var pipelines = SdfTestPipelines.Cache(regionCopy: UploadModelGpu.RegionCopyBytecode);
                // A cadence rig holds the shadows as a World does (SdfUpdateRates.ShadowDistant): with the levers off every
                // static layer is drawn again on every upload, so no pass that samples the shadows could stand.
                var frame = Frame() with {
                    EnableCadenceGate = cadence,
                    Sky = SdfEnvironmentFixture.GradientSky(),
                    Lights = (lights ?? SdfEnvironmentFixture.ShadowedDirectional()),
                    UpdateRates = (cadence ? (SdfUpdateRates.ShadowFar | SdfUpdateRates.ShadowDistant) : SdfUpdateRates.None),
                };

                if (glass) { frame = frame with { Program = GlassProgram() }; }

                frame = frame with { Views = [frame.Views[0] with { Quality = new SdfViewQuality { Temporal = temporal }, RenderScale = renderScale }] };

                frame = frame with { Views = [.. Enumerable.Repeat(element: frame.Views[0], count: views)] };
                sky?.Invoke(obj: frame.Sky);
                m_sourceFrame = frame;
                Selected = Residency(name: "first");
                Second = (secondResidency ? Residency(name: "second") : null);
                Passes = new SdfWorldPasses(resolve: _ => new SdfWorldView(Residency: Selected, View: ViewIndex));
                var packages = new RenderGraphPackageRecorders(regionCopy: pipelines.RegionCopy);

                packages.Register(factory: Passes, package: RenderGraphPackageCatalog.SdfWorld);
                RenderGraphRead[] reads = [.. (feed ? new[] { new RenderGraphRead(Producer: "feed") } : []),
                    .. (environment ? new[] { new RenderGraphRead(Producer: SdfTestView.EnvironmentInstance, Kind: ShaderPipelineResourceKind.Buffer) } : [])];
                RenderGraphInstance[] instances = [
                    new RenderGraphInstance(ExternalPackage: RenderGraphPackageCatalog.SdfWorld, Name: "world",
                        Passes: SdfWorldPackage.Fragment.Passes.Count, Reads: reads, Refresh: RenderGraphRefresh.EveryFrame),
                ];

                if (environment) {
                    m_environment = new SdfSkyEnvironmentPasses(views: Passes);
                    m_environment.Register(name: SdfTestView.EnvironmentInstance, residency: Selected, view: 0);
                    packages.Register(factory: m_environment, package: RenderGraphPackageCatalog.SkyEnvironment);
                    instances = [.. instances, new RenderGraphInstance(ExternalPackage: RenderGraphPackageCatalog.SkyEnvironment,
                        Name: SdfTestView.EnvironmentInstance, Passes: SdfSkyEnvironmentGraph.Fragment.Passes.Count, Reads: [], Output: ShaderPipelineResourceKind.Buffer,
                        Refresh: RenderGraphRefresh.EveryFrame)];
                }

                if (feed) {
                    m_feed = new TaintingFeed(gpu: m_gpu);
                    packages.RegisterProducer(factory: _ => m_feed, package: Feed);
                    instances = [new RenderGraphInstance(ExternalPackage: Feed, Name: "feed", Passes: 1, Reads: [], Refresh: RenderGraphRefresh.EveryFrame), .. instances];
                }
                Assert.True(condition: RenderGraphInstanceSet.TryCreate(instances: instances, refusal: out var setRefusal, set: out var set), userMessage: setRefusal?.Message);
                Assert.True(condition: RenderGraphRuntime.TryCreate(
                    deviceContext: m_gpu, graphs: new RenderGraphRuntimeGraph?[instances.Length], hostsOnDirectX: false,
                    packages: packages, pipelines: pipelines.Pipelines, refusal: out var refusal,
                    root: "world", runtime: out var runtime, set: set), userMessage: refusal?.Message);
                Runtime = runtime!;
                // A paced display shows each frame for one refresh of a fixed signal at its rate.
                m_context = new FrameContext(AccumulatorTicks: 0, DeltaTicks: 0, ElapsedTicks: 0,
                    FrameDeltaTicks: ((displayHertz > 0) ? (Puck.Maths.FixedTickConversion.TicksPerSecond / ((ulong)displayHertz)) : 0UL),
                    Host: new HostContext(capabilities: new Dictionary<Type, object> { [typeof(IGpuDeviceContext)] = m_gpu }),
                    StepTicks: 0, TargetHeight: Extent, TargetWidth: Extent, DisplayHertz: displayHertz, GridHertz: displayHertz);
                // The pipelines build on the thread pool, so the rig waits on them under the liveness bound.
                TestLiveness.Until(step: () => {
                    Produce();
                    return (Selected.IsReady && Passes.HasRenderedResolvedView(instance: "world") &&
                        (World.Extent == (Extent, Extent)) && !World.IsBuildingCandidate && !Selected.MeshPathBake.Pending);
                }, reason: () => $"{Selected.NotReadyReason} ready={Selected.IsReady} resolved={Passes.HasRenderedResolvedView(instance: "world")} extent={World.Extent} candidate={World.IsBuildingCandidate} bake={Selected.MeshPathBake.Pending}", wait: Selected.WaitPipelineBuilds);
                // The irradiance volume's first lighting lands over the frames it is granted, so the rig settles it before a law
                // counts frames: each publication renders the view again (SdfWorldTables.UpdateTablesSignature).
                SettleLighting();
                // Past one lighting interval, so the capture the volume throttles to it has run, and then settled again: a
                // law counts frames from a rig the periodic lighting work has nothing more to change.
                for (var settled = 0; (settled < SettledFrames); settled++) { Produce(); }
                // A held world's shadows spread their first redraws over several uploads; a cadence law counts frames once
                // they stand.
                for (var shadowed = 0; (cadence && (Selected.Tables is { ShadowsStand: false })); shadowed++) {
                    Assert.True(condition: (shadowed < MostShadowShares), userMessage: $"The world's shadows never stood: {Selected.Tables.DescribeShadows()}");
                    Produce();
                }
                SettleLighting();
                Produce();

                SdfWorldResidency Residency(string name) => new(
                    frameSource: new CapturingFrameSource(capture: () => m_sourceFrame),
                    height: Extent, kernels: SdfTestPipelines.Kernels(), name: name, pipelines: pipelines, width: Extent);
            }
            catch {
                Dispose();
                throw;
            }
        }

        public IReadOnlyList<UploadModelBufferBarrier> BufferBarriers => m_gpu.BufferBarriers;
        public bool Filling {
            set => m_feed!.Filling = value;
        }
        public Puck.SignedDistance.SdfLights Lights => m_sourceFrame.Lights;
        public GpuMemoryProfile MemoryProfile {
            set => m_gpu.MemoryProfile = value;
        }
        public SdfWorldPasses Passes { get; }
        public bool ShadowsEnabled {
            set => m_sourceFrame = m_sourceFrame with { Views = [m_sourceFrame.Views[0] with { Quality = m_sourceFrame.Views[0].Quality with { DisableSoftShadows = !value } }] };
        }

        public float RenderGrid {
            set => m_sourceFrame = m_sourceFrame with { Views = [m_sourceFrame.Views[0] with { ResolvedRenderScale = value }] };
        }
        public RenderGraphRuntime Runtime { get; }
        public SdfWorldResidency? Second { get; }
        public SdfWorldResidency Selected { get; set; }
        public SdfFrame SourceFrame { get => m_sourceFrame; set => m_sourceFrame = value; }
        public int ViewIndex { get; set; }

        public uint OutputExtent { get; set; } = Extent;

        // Whether the display shows nothing, so the scheduler leaves the view unread.
        public bool Parked { get; set; }
        public float ResolvedScale {
            set => m_sourceFrame = m_sourceFrame with { Views = [.. m_sourceFrame.Views.Select(selector: view => view with { ResolvedRenderScale = value })] };
        }
        public ShaderPipelineRenderNode World => Runtime.Node(instance: Runtime.Instances.IndexOf(name: "world"));

        public void Produce(bool named = true) {
            m_clock.Advance(by: VirtualClock.Frame);
            m_rendered = World.FrameCounter;
            var scheduled = new RenderGraphFrame(DisplayHeight: ((int)OutputExtent), DisplayHertz: 60, DisplayWidth: ((int)OutputExtent),
                Footprints: ((m_feed is null) ? [] : [new RenderGraphFootprint(Consumer: "world", Height: 1.0, Producer: "feed", Width: 1.0)]),
                Index: m_index, Named: (named ? Names : []), Roots: ((named && !Parked) ? Roots : []), Tick: m_index++);

            var context = m_context with { TargetHeight = OutputExtent, TargetWidth = OutputExtent };

            _ = Runtime.ProduceFrame(context: in context, frame: in scheduled);
        }
        // Produces frames until the irradiance volume's lighting has settled, which a lighting change relights over the
        // frames it is granted: each publication renders the view again (SdfWorldTables.UpdateTablesSignature).
        // The frames bound it, not the clock: after each frame the rig waits out the volume's host work (a scene build, the
        // worker between device jobs), so a volume that never settles fails the law within them however the pool runs.
        public void SettleLighting() => TestLiveness.Within(frames: SettleFrames, step: () => {
            Produce();
            return !(Selected.MeshIrradiance.Settling || (Second?.MeshIrradiance.Settling ?? false));
        }, building: () => (Selected.MeshIrradiance.HostWorking || (Second?.MeshIrradiance.HostWorking ?? false)),
            reason: () => $"The irradiance volume's lighting never settled within {SettleFrames} frames: {Selected.MeshIrradiance.Describe()} | {Selected.MeshIrradiance.DescribeCache()} | {Selected.Tables?.MeshStore.Describe()} |{Selected.Tables?.GpuWork.Describe()}");
        // Produces frames until the view has stood a converged period of frames in a row and the irradiance volume is
        // not settling, within StandFrames: waits out settling host work between frames so frame counts, never
        // thread-pool timing, decide when the view stands.
        public void StandConverged() {
            var standing = 0U;

            TestLiveness.Within(frames: StandFrames, step: () => {
                Produce();
                standing = (Stood() ? (standing + 1U) : 0U);
                return ((standing >= SdfWorldPackage.ConvergedRenders) && !Selected.MeshIrradiance.Settling && !(Second?.MeshIrradiance.Settling ?? false));
            }, building: () => ((Selected.MeshIrradiance.Settling && Selected.MeshIrradiance.HostWorking) || ((Second?.MeshIrradiance.Settling ?? false) && Second.MeshIrradiance.HostWorking)),
                reason: () => $"The view never stood {SdfWorldPackage.ConvergedRenders} frames in a row within {StandFrames} frames: {Selected.MeshIrradiance.Describe()} | {Selected.Tables?.MeshStore.Describe()} |{Selected.Tables?.GpuWork.Describe()}");
        }
        private const int StandFrames = 4096;
        // Whether the latest frame let the view's previous output stand.
        public bool Stood() => (World.FrameCounter == m_rendered);
        // Refuses the next frame's render submission, after its passes recorded: the residency's table upload is the
        // frame's first fenced submission and the view's node submits second. Background jobs submit between them
        // whenever their work runs, so the fake counts frame submissions apart from theirs.
        public void RefuseRenderSubmission() => m_gpu.FencedSubmissionsBeforeRefusal = 1;
        // Refuses the next background job's submission (a bake's or the lighting's), whichever frame submits it.
        public void RefuseBackgroundSubmission() => m_gpu.BackgroundSubmissionsBeforeRefusal = 0;
        public uint HistoryFrames() => BitConverter.ToUInt32(value: Block(), startIndex: Offset(member: SdfWorldPackage.HistoryFrames));
        public bool Temporal() => (BitConverter.ToUInt32(value: Block(), startIndex: Offset(member: SdfWorldPackage.Temporal)) != 0u);
        // Whether the latest render settled from a moved change, the resolve's phase restart armed (passGroup.temporalMoved).
        public bool TemporalMoved() => (BitConverter.ToUInt32(value: Block(), startIndex: Offset(member: SdfWorldPackage.TemporalMoved)) != 0u);
        public Vector2 Jitter() {
            var block = Block();
            var jitter = Offset(member: SdfWorldPackage.Jitter);

            return new Vector2(x: BitConverter.ToSingle(startIndex: jitter, value: block), y: BitConverter.ToSingle(startIndex: (jitter + sizeof(float)), value: block));
        }
        public bool PreviousValid() => (BitConverter.ToSingle(value: Block(), startIndex: (Offset(member: SdfWorldPackage.PreviousView) + (3 * sizeof(float)))) != 0f);
        public Vector2 PreviousExtent() {
            var block = Block();
            var offset = (Offset(member: SdfWorldPackage.PreviousView) + (16 * sizeof(float)));

            return new Vector2(
                x: BitConverter.ToSingle(value: block, startIndex: offset),
                y: BitConverter.ToSingle(value: block, startIndex: (offset + sizeof(float)))
            );
        }
        // The bytes of the history surface the resolve of one more frame writes.
        public uint HistorySurfaceBytes() {
            Produce();

            return ((uint)m_gpu.Memory(bufferHandle: m_gpu.BufferAt(
                set: m_gpu.BoundSetOf(group: ((uint)ShaderInterfaceGroup.Pass), part: SdfWorldPackage.Resolve),
                binding: SdfKernelInterfaces.BindingOf(layout: SdfWorldInterfaces.ResolveParameters.Layout, member: SdfWorldPackage.HistorySurfaceWritten))).Length);
        }
        public void Dispose() {
            // A constructor that threw part-way disposes through here, so a field it never reached is null.
            Runtime?.Dispose();
            m_feed?.Dispose();
            m_environment?.Dispose();
            Selected?.Dispose();
            Second?.Dispose();
            // A released residency's tables wait in the device's retirement until the host's teardown drains it, as the
            // windowed host's does.
            if (DrainsOnDispose) { m_gpu?.Services.Retirement.Drain(); }
        }
        // Whether disposing the rig also drains the device's retirement, which a law reading what a release leaves there turns
        // off.
        public bool DrainsOnDispose { get; set; } = true;
        public void Drain() => m_gpu.Services.Retirement.Drain();
        // Moves the device's clock on without producing a frame.
        public void Advance(TimeSpan by) => m_clock.Advance(by: by);

        // The composite's latest block. Its temporal values match the world passes, but its sky interface has different
        // offsets, so read the layout that the production sky recorder actually wrote.
        private byte[] Block() => m_gpu.Memory(bufferHandle: m_gpu.BufferAt(set: m_gpu.BoundSetOf(group: ((uint)ShaderInterfaceGroup.Pass), part: SdfWorldPackage.Parts.Composite), binding: 0));
        private static int Offset(string member) => ((int)SdfWorldInterfaces.SkyParameters.BlockOffsetOf(member: member));
    }
    // An external producer handing out one image, tainted until it fills.
    private sealed class TaintingFeed(UploadModelGpu gpu) : IRenderGraphExternalProducer {
        private IGpuImage? m_image;

        public bool Filling { get; set; }
        public GpuPixelFormat Format => GpuPixelFormat.R8G8B8A8Unorm;
        public string? NotReadyReason => ((m_image is null) ? "the feed has not produced" : null);
        public string? PendingCapturePath => null;
        public IGpuWorkSource Work { get; } = new GpuWorkLedger(framesInFlight: 3, name: Feed);

        public void Dispose() {
            m_image?.Dispose();
            m_image = null;
        }
        public void OnDeviceLost() => Dispose();
        public FrameRender Produce(in FrameContext context, uint width, uint height, RenderGraphExternalReads? reads = null) {
            m_image ??= gpu.Services.ImageFactory.Create(format: Format, height: height, name: default, usage: GpuImageUsage.Sampled | GpuImageUsage.Storage, width: width);

            return FrameRender.Rendered;
        }
        public void RequestCapture(FrameCaptureRequest request) => _ = request.TryFail(error: new NotSupportedException(message: "The feed is captured through the view that reads it."));
        public bool TryAcquireOutput(out RenderGraphExternalOutput output) {
            if (m_image is not { } image) {
                output = default;
                return false;
            }
            output = new RenderGraphExternalOutput(
                image: Surface.SameDeviceImage(format: Format, height: image.Height, imageHandle: image.ImageHandle, imageViewHandle: image.ImageViewHandle, width: image.Width),
                label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(
                    external: !Filling,
                    source: Puck.Abstractions.Presentation.DeliveryPublicSource.DeviceOrCapture
                ),
                layout: GpuImageLayout.ShaderReadOnly,
                lease: image.ImageViewHandle
            );
            return true;
        }
    }
}
