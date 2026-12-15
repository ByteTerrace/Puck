using System.Runtime.CompilerServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Testing;

namespace Puck.Shaders.Tests;

/// <summary>
/// Laws of <see cref="RenderGraphRuntime"/> on <see cref="FakePipelineGpu"/>: no device, no shader compiler. Cameras are
/// instances of a one-pass package graph whose fake recorder counts what it records; screens and panes are compute
/// graphs reading their producers through external versions; a mirror reads its own previous frame through its graph's
/// history. Every instance renders through its own node, so its renders are that node's submissions.
/// </summary>
public sealed partial class RenderGraphRuntimeLawTests : IDisposable {
    private const int Display = 64;
    private const string Camera = "test.camera";
    private const string Over = "test.over";
    private const string Place = "test.place";
    private const string Pool = "test.pool";
    private const ulong PoolBytes = 256;

    private static readonly RenderGraphPackageCatalog Catalog = new(packages: [
        new RenderGraphPackage(
            Members: [],
            Id: Camera,
            Inputs: [],
            Outputs: [RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ComputeWrite)],
            Summary: "A camera view whose recorder counts its renders."
        ),
        new RenderGraphPackage(
            Members: [],
            Id: Over,
            Inputs: [RenderGraphPackagePort.Image(access: RenderGraphPortAccess.FragmentSampled)],
            Outputs: [RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ColorAttachmentWrite)],
            Summary: "A pass drawn over its input, which may draw nothing."
        ),
        new RenderGraphPackage(
            Members: [],
            Id: Place,
            Inputs: [
                RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ComputeRead),
                RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ComputeRead),
            ],
            Outputs: [RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ComputeWrite)],
            Summary: "A source placed over a base, which may draw nothing and stand for its base."
        ),
        new RenderGraphPackage(
            Members: [],
            Id: Pool,
            Inputs: [],
            Outputs: [RenderGraphPackagePort.Buffer(
                access: RenderGraphPortAccess.ComputeWrite,
                count: null,
                strideBytes: null
            )],
            Summary: "A raw buffer its readers bind."
        ),
    ]);

    private readonly TemporaryDirectory m_captures = new(prefix: "puck-render-graph-capture-");

    public void Dispose() => m_captures.Dispose();

    private static CompiledShader Shader(string name) {
        ReadOnlyMemory<byte> bytecode = new byte[] { 0x03, 0x02, 0x23, 0x07 };
        var stages = new Dictionary<ShaderStage, ReadOnlyMemory<byte>> { [ShaderStage.Compute] = bytecode };

        return new CompiledShader(
            diagnostics: [],
            dxil: stages,
            name: name,
            sourceHash: name,
            sourcePath: $"{name}.hlsl",
            spirv: stages
        );
    }
    private static CompiledShaderPipeline Compile(RenderGraphDefinition definition) {
        var plan = new RenderGraphCompiler(packages: Catalog).Compile(definition: definition);

        return new CompiledShaderPipeline(
            plan: plan.Pipeline,
            shaders: plan.Steps.Where(predicate: static step => (step.Package is null)).ToDictionary(
                elementSelector: static step => Shader(name: step.Name),
                keySelector: static step => step.Name
            )
        );
    }
    // A frame-relative RGBA8 image: every instance's images follow the extent the scheduler gives it.
    private static ShaderPipelineResource Image(string name, bool external = false, bool history = false) => new(
        Dimensions: ShaderPipelineDimensions.Relative(),
        Format: "R8G8B8A8Unorm",
        History: history,
        Initialization: (external
            ? ShaderPipelineInitialization.External
            : (history
                ? ShaderPipelineInitialization.Zero
                : ShaderPipelineInitialization.Undefined)),
        Name: name
    );
    // A camera: one package pass writing the image its consumers read.
    private static CompiledShaderPipeline CameraGraph() => Compile(definition: new RenderGraphDefinition(
        Name: "camera",
        Outputs: ["color"],
        Packages: [new RenderGraphPackagePass(
            Name: "view",
            Outputs: ["color"],
            Package: Camera
        )],
        Resources: [Image(name: "color")],
        Schema: RenderGraphSchemas.Graph
    ));
    // World-scoped work: one package pass writing a raw buffer its readers bind.
    private static CompiledShaderPipeline PoolGraph() => Compile(definition: new RenderGraphDefinition(
        Name: "pool",
        Outputs: ["pool"],
        Packages: [new RenderGraphPackagePass(
            Name: "fill",
            Outputs: ["pool"],
            Package: Pool
        )],
        Resources: [new ShaderPipelineResource(
            Kind: ShaderPipelineResourceKind.Buffer,
            Name: "pool",
            SizeBytes: PoolBytes
        )],
        Schema: RenderGraphSchemas.Graph
    ));
    // A view that shows its screens, and reads the pool when asked: one compute pass whose pass group binds its block at
    // 0, every screen from 1 (each image, then its sampler), then the pool, and the image it writes last. A law reads a
    // pass's first input at binding 1.
    private static CompiledShaderPipeline ScreensGraph(bool pool, params string[] screens) {
        var inputs = screens.Select(selector: static (screen, index) => new ResourceReference(
            Name: screen
        )).ToList();
        var resources = screens.Select(selector: static screen => Image(
            external: true,
            name: screen
        )).Append(element: Image(name: "image")).ToList();

        if (pool) {
            inputs.Add(item: new ResourceReference(
                Name: "pool"
            ));
            resources.Add(item: new ShaderPipelineResource(
                Initialization: ShaderPipelineInitialization.External,
                Kind: ShaderPipelineResourceKind.Buffer,
                Name: "pool",
                SizeBytes: PoolBytes
            ));
        }

        return Compile(definition: new RenderGraphDefinition(
            Name: "screens",
            Outputs: ["image"],
            Passes: [new ShaderPipelinePass(
                EntryPoint: "main",
                Inputs: inputs,
                Kind: ShaderPipelineDocumentPassKind.Compute,
                Name: "compose",
                Outputs: [new ResourceReference(
                    Name: "image"
                )],
                Source: "compose.hlsl"
            )],
            Resources: resources,
            Schema: RenderGraphSchemas.Graph
        ));
    }
    // A mirror facing itself: one compute pass reading the frame's previous contents and writing them again.
    private static CompiledShaderPipeline MirrorGraph() => Compile(definition: new RenderGraphDefinition(
        Name: "mirror",
        Outputs: ["mirror"],
        Passes: [new ShaderPipelinePass(
            EntryPoint: "main",
            Inputs: [new ResourceReference(
                Name: "mirror",
                PreviousFrame: true
            )],
            Kind: ShaderPipelineDocumentPassKind.Compute,
            Name: "reflect",
            Outputs: [new ResourceReference(
                Name: "mirror"
            )],
            Source: "reflect.hlsl"
        )],
        Resources: [Image(
            history: true,
            name: "mirror"
        )],
        Schema: RenderGraphSchemas.Graph
    ));
    private static RenderGraphInstance Instance(string name, ShaderPipelineResourceKind output = ShaderPipelineResourceKind.Image, params RenderGraphRead[] reads) => new(
        Name: name,
        Output: output,
        Passes: 1,
        Reads: reads,
        Refresh: RenderGraphRefresh.EveryFrame
    );
    private static RenderGraphInstanceSet Set(params RenderGraphInstance[] instances) {
        Assert.True(
            condition: RenderGraphInstanceSet.TryCreate(
                instances: instances,
                refusal: out var refusal,
                set: out var set
            ),
            userMessage: refusal?.Message
        );

        return set;
    }
    private static RenderGraphRuntime Runtime(IGpuDeviceContext gpu, Recorders recorders, RenderGraphInstanceSet set, string root, params RenderGraphRuntimeGraph[] graphs) {
        Assert.True(
            condition: RenderGraphRuntime.TryCreate(
                pipelines: new GpuPassPipelineCache(),
                deviceContext: gpu,
                graphs: graphs,
                hostsOnDirectX: false,
                jobs: recorders.Jobs,
                packages: recorders.Registry,
                refusal: out var refusal,
                root: root,
                runtime: out var runtime,
                set: set
            ),
            userMessage: refusal?.Message
        );

        return runtime;
    }
    private static RenderGraphRuntimeGraph Graph(CompiledShaderPipeline pipeline, params (string Version, string Producer)[] inputs) => new(
        Inputs: [.. inputs.Select(selector: static input => new RenderGraphRuntimeInput(
            Producer: input.Producer,
            Version: input.Version
        ))],
        Pipeline: pipeline
    );

    /// <summary>The fake recorders and what they recorded, per instance.</summary>
    private sealed class Recorders : IRenderGraphPackageFactory {
        public Puck.Hosting.Jobs.JobPool? Jobs { get; init; }
        public Action? Capture { get; init; }
        public Action<string>? Reader { get; init; }
        public void BeginFrame(in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs) => Capture?.Invoke();
        public void PrepareRead(string instance, in FrameContext context) => Reader?.Invoke(instance);

        public Recorders(params string[] serves) {
            foreach (var package in serves) {
                Registry.Register(
                    factory: this,
                    package: package
                );
            }
        }

        public ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken) => ValueTask.FromResult<IDisposable?>(result: null);
        public IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups) => Create(context: context);

        public Dictionary<string, Counter> ByInstance { get; } = new(comparer: StringComparer.Ordinal);

        // A fake's default profile stages a host buffer port's region, which copies through this kernel's pipeline, the
        // one UploadModelGpu runs.
        public RenderGraphPackageRecorders Registry { get; } = new(regionCopy: new GpuRegionCopyPass(pipelines: new GpuPassPipelineCache(), kernel: new byte[] { UploadModelGpu.RegionCopyBytecode }));

        public Counter Of(string instance) => (ByInstance.TryGetValue(
            key: instance,
            value: out var counter
        )
            ? counter
            : new Counter());

        private IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context) {
            if (!ByInstance.TryGetValue(
                key: context.Instance,
                value: out var counter
            )) {
                counter = new Counter();
                ByInstance.Add(
                    key: context.Instance,
                    value: counter
                );
            }

            counter.Created++;

            return new FakeRecorder(
                counter: counter,
                pass: context.Pass
            );
        }
    }
    /// <summary>What one instance's package recorders recorded: creations, disposals, records, and the last record's
    /// extent, output buffer and the image layouts it was handed.</summary>
    private sealed class Counter {
        public int Created;
        public int Disposed;
        // Whether a record told it may not stand in draws instead of drawing nothing, as a shipped package does.
        public bool DrawsWhenRefused;
        public uint Height;
        public nint InputImage;
        public GpuImageLayout InputLayout;
        // Whether the last record was told it may stand in.
        public bool MayStandIn;
        // A lease every recording holds in its frame's list, or none.
        public GpuImageLease Lease;
        public nint OutputBuffer;
        public nint OutputImage;
        public GpuImageLayout OutputLayout;
        public RenderGraphPackageOutcome Outcome;
        public bool PredictsEmpty;

        // A pass's own outcome, in place of Outcome, and each pass's last record: its first input's and its output's
        // images and whether it was told it may stand in.
        public readonly Dictionary<string, RenderGraphPackageOutcome> PassOutcomes = new(comparer: StringComparer.Ordinal);
        public readonly Dictionary<string, (nint Input, nint Output, bool MayStandIn)> PassRecords = new(comparer: StringComparer.Ordinal);

        public long Records;
        public ulong? CadenceSignature;

        public readonly Dictionary<nint, long> ImageWrites = [];
        public readonly Dictionary<string, long> SampledWrites = new(comparer: StringComparer.Ordinal);

        public bool RefuseRecording;
        public uint Width;
    }
    private sealed class FakeRecorder(Counter counter, string pass) : IRenderGraphPackageRecorder {
        public void Dispose() => counter.Disposed++;
        public bool DrawsNothing(ReadOnlySpan<byte> passBlock) => (counter.PredictsEmpty && (counter.Outcome == RenderGraphPackageOutcome.DrewNothing));
        public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) => counter.CadenceSignature;
        public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
            if (counter.RefuseRecording) { throw new InvalidOperationException(message: "Injected history writer recording refusal."); }
            counter.Records++;
            counter.MayStandIn = recording.MayStandIn;
            recording.Leases.Hold(lease: in counter.Lease);
            counter.Width = recording.Width;
            counter.Height = recording.Height;
            counter.OutputBuffer = (recording.Outputs[0].Buffer?.BufferHandle ?? 0);
            _ = recording.Outputs[0].Image.TryRead(latch: recording.Latch, image: out var outputImage);
            var hasInput = ((recording.Inputs.Length != 0) && recording.Inputs[0].Image.TryRead(latch: recording.Latch, image: out _));
            ShaderPipelineResolvedImage inputImage = default;
            if (hasInput) { _ = recording.Inputs[0].Image.TryRead(latch: recording.Latch, image: out inputImage); }
            counter.OutputLayout = outputImage.Layout;
            counter.InputImage = (hasInput ? inputImage.ImageHandle : 0);
            counter.InputLayout = (hasInput ? inputImage.Layout : GpuImageLayout.Undefined);
            counter.OutputImage = outputImage.ImageHandle;
            counter.PassRecords[pass] = (counter.InputImage, counter.OutputImage, recording.MayStandIn);
            if (counter.CadenceSignature.HasValue) {
                if (recording.Inputs.Length == 0) { counter.ImageWrites[counter.OutputImage] = counter.Records; } else { counter.SampledWrites[pass] = (counter.ImageWrites.TryGetValue(key: counter.InputImage, value: out var written) ? written : -1); }
            }

            var outcome = (counter.PassOutcomes.TryGetValue(
                key: pass,
                value: out var passOutcome
            )
                ? passOutcome
                : counter.Outcome);

            return ((counter.DrawsWhenRefused && !recording.MayStandIn)
                ? RenderGraphPackageOutcome.Drew
                : outcome);
        }
    }
    /// <summary>Describes each frame to a runtime over the same roots and footprints, counting frame indices. The count is
    /// the runtime's, shared by every <see cref="Frames"/> over it, so frames keep following one another across a
    /// reconfiguration, as a host's do.</summary>
    private sealed class Frames(RenderGraphRuntime runtime, IReadOnlyList<RenderGraphRoot> roots, IReadOnlyList<RenderGraphFootprint> footprints) {
        private static readonly ConditionalWeakTable<RenderGraphRuntime, StrongBox<long>> Counts = [];

        private readonly StrongBox<long> m_count = Counts.GetValue(createValueCallback: static _ => new StrongBox<long>(), key: runtime);

        public long Index => m_count.Value;

        public Surface Next() {
            var frame = new RenderGraphFrame(
                DisplayHeight: Display,
                DisplayHertz: 60,
                DisplayWidth: Display,
                Footprints: footprints,
                Index: m_count.Value++,
                Roots: roots
            );

            return runtime.ProduceFrame(
                context: default,
                frame: in frame
            );
        }
        public void Next(int count) {
            for (var frame = 0; (frame < count); frame++) {
                _ = Next();
            }
        }
        // Produces until every instance a frame scheduled has built its graph and produced, then one frame more, so every
        // consumer has read a completed output of each producer that frame scheduled. An instance refreshed at a divisor
        // that frame did not schedule may still be building.
        public void Settle() {
            TestLiveness.Until(
                reason: () => "The runtime's scheduled instances never all produced.",
                step: () => {
                    _ = Next();

                    return runtime.IsSettled;
                }
            );
            _ = Next();
        }
    }
}
