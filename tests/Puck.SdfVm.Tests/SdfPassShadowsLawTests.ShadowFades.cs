using System.Buffers.Binary;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassShadowsLawTests : SdfWorldPassesTestBase {
    // The views kernel serves every fade capacity: its recorder writes the live frame's fade count whatever capacity the
    // graph was planned at, and the kernel lights each outgoing handoff from its slot's cascade.
    [Fact]
    public async Task TheViewsRecorderWritesTheLiveFadeCountAsync() {
        const string Part = SdfWorldPackage.Parts.Views;
        var gpu = new UploadModelGpu(clock: VirtualClock.ForDevice());
        var pipelines = SdfTestPipelines.Cache(regionCopy: UploadModelGpu.RegionCopyBytecode);
        var lights = SdfEnvironmentFixture.ShadowedDirectional();

        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 1);
        lights.ShadowSlots.SetSlot(light: 0, slot: 0);
        using var view = new SdfTestView(device: gpu, extent: Extent, hostsOnDirectX: false, pipelines: pipelines,
            residency: new SdfWorldResidency(frameSource: new FixedFrameSource(frame: Frame() with { Lights = lights }), height: Extent,
                kernels: SdfTestPipelines.Kernels(), name: SdfTestView.Instance, pipelines: pipelines, width: Extent));
        var frame = new FrameContext(AccumulatorTicks: 0, DeltaTicks: 0, ElapsedTicks: 0, FrameDeltaTicks: 0,
            Host: new HostContext(capabilities: new Dictionary<Type, object> { [typeof(IGpuDeviceContext)] = gpu }),
            StepTicks: 0, TargetHeight: Extent, TargetWidth: Extent);

        TestLiveness.Until(step: () => view.Produce(context: in frame), reason: () => view.NotReadyReason,
            wait: view.Residency.WaitPipelineBuilds);
        var fragment = view.Passes.FragmentOf(instance: SdfTestView.Instance)!;

        var pass = fragment.Passes.Single(predicate: pass => (pass.Name == Part));
        var context = new RenderGraphPackageRecorderContext(Device: gpu, Services: gpu.Services,
            Instance: SdfTestView.Instance, Pass: $"sdf.world${Part}", Part: Part, Package: RenderGraphPackageCatalog.SdfWorld,
            Pipelines: pipelines.Pipelines, HostsOnDirectX: false, InFlightFrames: 1, Width: Extent, Height: Extent,
            Parameters: SdfWorldInterfaces.WorldParameters,
            Inputs: Declarations(ports: pass.Inputs), Outputs: Declarations(ports: pass.Outputs));
        using var built = await view.Passes.BuildAsync(context: context, cancellationToken: CancellationToken.None);

        // The plan and the completed build describe the planned capacity while the live frame starts a handoff of two.
        lights.ShadowSlots.Configure(fadeCapacity: 2, slots: 1);
        lights.ShadowSlots.SetSlot(light: 0, slot: 0);
        lights.ShadowSlots.SetHandoffs(handoffs: [new SdfShadowHandoff(Incoming: 0, Outgoing: 0, Slot: 0, Weight: 0.5f)]);
        Assert.Equal(expected: 1, actual: view.Residency.Frame!.Lights.ShadowSlots.FadeCount);
        // The pass block carries the fade count the tables packed with the frame's handoffs (SdfWorldTables.Lights), so the
        // frame that starts the handoff is packed before its recording reads it.
        _ = view.Produce(context: in frame);
        using var block = gpu.Services.BufferFactory.CreateHostVisible(name: default, sizeBytes: ((uint)IGpuBindings.ConstantBufferBytes(blockBytes: ((uint)SdfFrameBlock.SizeBytes))), usage: GpuBufferUsage.Uniform);
        using var scratch = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: 4096, usage: GpuBufferUsage.Storage);
        var pool = gpu.Services.Bindings.CreatePool(name: default,
            sizes: GpuDescriptorPoolSizes.ForGroups(groups: context.Parameters.Layout.PipelineLayout(stages: GpuShaderStage.Compute).Groups));

        try {
            using var recorder = view.Passes.Create(context: context, built: built, groups: new RenderGraphPackageGroups(
                DescriptorPool: pool, FrameBlocks: [block], OutputImages: [], PassBlocks: [block], Regions: []));
            using var counters = new GpuKernelCounters(buffers: gpu.Services.BufferFactory, slots: 1, rows: 1,
                owner: "shadow-fades-law", part: "counters");
            using var commands = gpu.Services.CommandPoolFactory.Create(name: default);
            var passBlock = new byte[SdfFrameBlock.SizeBytes];
            var recording = new RenderGraphPackageRecording(CommandBuffer: commands.CommandBufferHandle, Recorder: gpu.Services.Recorder,
                Slot: 0, Width: Extent, Height: Extent, Inputs: Resources(declarations: context.Inputs), Outputs: Resources(declarations: context.Outputs),
                PassBlock: passBlock, Leases: new LeaseRetireList(), Context: (frame with { Latch = Puck.Abstractions.Presentation.DeliveryLatch.Capture() }), MayStandIn: false, WorkCounters: counters.RowOf(row: 0, slot: 0));

            Assert.Equal(expected: RenderGraphPackageOutcome.Drew, actual: recorder.Record(recording: in recording));
            // A frame running no shade program shades through the fixed views kernel (SdfWorldResidency.ShadeFallback).
            Assert.Equal(expected: SdfKernelSet.StemOf(kernel: SdfKernel.ViewsPlain), actual: gpu.BoundPipelineName);
            var offset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.ShadowFadeCount));

            Assert.Equal(expected: 1u, actual: BinaryPrimitives.ReadUInt32LittleEndian(source: passBlock.AsSpan(start: offset)));
        } finally {
            gpu.Services.Bindings.DestroyPool(poolHandle: pool);
        }

        ShaderPipelineResource[] Declarations(IReadOnlyList<ResourceReference> ports) => [.. ports.Select(selector: port =>
            fragment.Resources.Single(predicate: resource => (resource.Name == port.Name)) with { Name = $"sdf.world${port.Name}" })];
        RenderGraphPackageResource[] Resources(IReadOnlyList<ShaderPipelineResource> declarations) => [.. declarations.Select(selector: resource =>
            new RenderGraphPackageResource(Version: resource.Name, Kind: resource.Kind,
                Image: ((resource.Kind == ShaderPipelineResourceKind.Buffer) ? default : new ShaderPipelineExternalImage(
                    ImageHandle: 1, ImageViewHandle: 1, Width: Extent, Height: Extent, Format: RenderGraphPackageCatalog.WorkingFormat,
                    Label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(source: Puck.Abstractions.Presentation.DeliveryPublicSource.Host),
                    Layout: GpuImageLayout.General)),
                Buffer: ((resource.Kind == ShaderPipelineResourceKind.Buffer) ? scratch : null), Owned: null))];
    }
}
