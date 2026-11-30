using System.Text.Json;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Testing;

namespace Puck.Shaders.Tests;

/// <summary>Retained intermediates preserve their last queued write across flight slots. Explicit disjoint forwarding
/// preserves predecessor identities; ordinary forwarding invalidates them. All barriers still come from the plan.</summary>
public sealed partial class RenderGraphCadenceLawTests {
    private const string Writer = "test.retained-writer";
    private const string MutableWriter = "test.mutable-writer";
    private const string Shade = "test.retained-shade";
    private const string Composite = "test.retained-composite";

    private static readonly IReadOnlyDictionary<string, ShaderConfigField> Config = new Dictionary<string, ShaderConfigField> {
        ["gain"] = new(Default: JsonDocument.Parse("1").RootElement, Type: ShaderValueType.Float),
    };

    private static RenderGraphPackageCatalog Catalog(bool input = false, bool shadeReads = false, bool compositeReadsPredecessor = false) => new(packages: [
        new RenderGraphPackage(Id: MutableWriter, Inputs: [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeReadWrite, strideBytes: null, count: null)], Outputs: [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeWrite, strideBytes: null, count: null)], Members: [], Summary: "Updates an imported buffer."),
        new RenderGraphPackage(Id: Writer, Config: Config, Inputs: (input ? [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeRead, strideBytes: null, count: null)] : []), Outputs: [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeWrite, strideBytes: null, count: null)], Members: [], Summary: "Writes the first field."),
        new RenderGraphPackage(Id: Shade, Inputs: (shadeReads ? [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeRead, strideBytes: null, count: null)] : []), Outputs: [RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeWrite, strideBytes: null, count: null)], Members: [], Summary: "Writes the second field."),
        new RenderGraphPackage(Id: Composite, Inputs: [.. Enumerable.Repeat(RenderGraphPackagePort.Buffer(RenderGraphPortAccess.ComputeRead, strideBytes: null, count: null), (compositeReadsPredecessor ? 2 : 1))], Outputs: [RenderGraphPackagePort.Image(access: RenderGraphPortAccess.ComputeWrite)], Members: [], Summary: "Reads both retained fields.")
    ]);
    private static RenderGraphDefinition Graph(bool preserve = true) => new(
        Schema: RenderGraphSchemas.Graph, Name: "retained", Outputs: ["out"],
        Resources: [
            new ShaderPipelineResource(Name: "a", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16, Retained: true),
            new ShaderPipelineResource(Name: "b", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16, From: "a", PreservesPredecessor: preserve),
            new ShaderPipelineResource(Name: "out", Format: "R8G8B8A8Unorm", Dimensions: ShaderPipelineDimensions.Relative())
        ],
        Packages: [
            new RenderGraphPackagePass(Name: "write", Package: Writer, Outputs: ["a"]),
            new RenderGraphPackagePass(Name: "shade", Package: Shade, Outputs: ["b"]),
            new RenderGraphPackagePass(Name: "composite", Package: Composite, Inputs: ["b"], Outputs: ["out"])
        ]);
    private static ShaderPipelineRenderNode Node(FakePipelineGpu gpu, Model model, RenderGraphDefinition? graph = null, ShaderPipelineResource? input = null, bool previous = false, bool compositeReadsPredecessor = false) {
        var packages = new RenderGraphPackageRecorders(regionCopy: new GpuRegionCopyPass(pipelines: new GpuPassPipelineCache(), kernel: new byte[] { UploadModelGpu.RegionCopyBytecode }));

        foreach (var id in new[] { Writer, MutableWriter, Shade, Composite }) { packages.Register(factory: model, package: id); }
        var node = new ShaderPipelineRenderNode(deviceContext: gpu, width: 32, height: 32, hostsOnDirectX: false,
            name: "retained", packages: packages, outputLayout: GpuImageLayout.ShaderReadOnly, pipelines: new GpuPassPipelineCache());

        graph ??= Graph();
        if (input is not null) {
            graph = graph with {
                Resources = [.. graph.Resources, input],
                Packages = graph.Packages!.Select(selector: pass => ((pass.Name == "write") ? pass with { Inputs = [new ResourceReference(input.Name, PreviousFrame: previous)] } : pass)).ToArray(),
            };
        }
        node.Swap(pipeline: new CompiledShaderPipeline(plan: new RenderGraphCompiler(Catalog(input: (input is not null), compositeReadsPredecessor: compositeReadsPredecessor)).Compile(definition: graph).Pipeline,
            shaders: new Dictionary<string, CompiledShader>(comparer: StringComparer.Ordinal)));
        return node;
    }

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void APackageCanReadItsForwardedBufferOnlyWhilePreservingPredecessorFields(bool preserve) {
        var graph = Graph(preserve: preserve);

        graph = graph with {
            Packages = graph.Packages!.Select(selector: static pass => ((pass.Name == "shade") ? pass with { Inputs = ["a"] } : pass)).ToArray(),
        };
        var compiler = new RenderGraphCompiler(Catalog(shadeReads: true));

        if (!preserve) {
            var failure = Assert.Throws<ShaderPipelineCompilationException>(testCode: () => compiler.Compile(definition: graph));

            Assert.Contains(collection: failure.Diagnostics, filter: static diagnostic => (diagnostic.Code == "SHADERPIPE_DISCARDED_READ"));
            return;
        }
        var plan = compiler.Compile(definition: graph).Pipeline;
        var before = plan.FindResource(name: "a")!;
        var after = plan.FindResource(name: "b")!;
        var shade = Assert.Single(collection: plan.Passes, predicate: static pass => (pass.Name == "shade"));
        var write = Assert.Single(collection: shade.Accesses);

        Assert.Equal(before.Storage, after.Storage);
        Assert.Equal(before.Storage, write.Storage);
        Assert.Equal("b", write.Version);
        Assert.Equal(GpuAccess.ShaderRead | GpuAccess.ShaderWrite, write.Use.Access);
        Assert.Equal(GpuStage.ComputeShader, write.Use.Stage);
        Assert.Equal(GpuImageLayout.Undefined, write.Use.Layout);
        Assert.True(condition: write.Barrier.SourceAccess.HasFlag(flag: GpuAccess.ShaderWrite));
        Assert.Equal(GpuAccess.ShaderRead | GpuAccess.ShaderWrite, write.Barrier.DestinationAccess);
    }
    [Fact]
    public void AReaderCanFollowThePreservingWriterWhoseNewFieldsItAlsoConsumes() {
        var graph = Graph();

        graph = graph with {
            Packages = graph.Packages!.Select(selector: static pass => ((pass.Name == "composite") ? pass with { Inputs = ["a", "b"] } : pass)).ToArray(),
        };
        var plan = new RenderGraphCompiler(Catalog(compositeReadsPredecessor: true)).Compile(definition: graph).Pipeline;
        var reader = Assert.Single(collection: plan.Passes, predicate: pass => (pass.Name == "composite"));
        var writer = Assert.Single(collection: plan.Passes, predicate: pass => (pass.Name == "shade"));

        Assert.Equal(["write", "shade", "composite"], plan.PassOrder);
        Assert.Contains(writer.Index, reader.Dependencies);
        Assert.DoesNotContain(reader.Index, writer.Dependencies);
        Assert.Single(collection: reader.Accesses, predicate: access => (access.Storage == plan.FindResource(name: "a")!.Storage));
        Assert.Equal(["a", "b"], reader.Inputs.Select(selector: static input => input.Name));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ADestructiveSuccessorConsumesEveryPreservedAncestor(bool samePass) {
        var graph = Graph();
        var passes = graph.Packages!;

        graph = graph with {
            Resources = [.. graph.Resources, new ShaderPipelineResource(Name: "c", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16, From: "b")],
            Packages = [passes[0], passes[1] with { Inputs = (samePass ? ["a"] : []) },
                new RenderGraphPackagePass(Name: "destroy", Package: (samePass ? Composite : Shade),
                    Inputs: (samePass ? ["a", "c"] : []), Outputs: [(samePass ? "out" : "c")]),
                .. (samePass ? new[] { new RenderGraphPackagePass(Name: "overwrite", Package: Shade, Inputs: ["a"], Outputs: ["c"]) }
                    : new[] { passes[2] with { Inputs = ["a", "c"] } })],
        };
        var failure = Assert.Throws<ShaderPipelineCompilationException>(testCode: () =>
            new RenderGraphCompiler(Catalog(shadeReads: samePass, compositeReadsPredecessor: true)).Compile(definition: graph));

        Assert.Contains(collection: failure.Diagnostics, filter: diagnostic => (diagnostic.Code == (samePass ? "SHADERPIPE_DISCARDED_READ" : "SHADERPIPE_CYCLE")));
    }
    [Fact]
    public void AStandingIntermediateKeepsItsLastWriteBeyondEveryFlightSlot() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        using var node = Node(gpu, model);

        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 10); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: model.Writes, expected: 1);
        Assert.Equal(actual: model.Shades, expected: 1);
        Assert.Equal(11, model.Samples.Count);
        Assert.All(model.Samples, sample => Assert.Equal(actual: sample, expected: (10, 20)));
        Assert.Single(collection: model.Contents);
        Assert.Single(collection: gpu.CreatedObjects, predicate: item => ((item.Kind == "buffer") && (item.Bytes == 16)));
        var work = new GpuWorkSample();

        Assert.True(condition: node.TryReadCompleted(sample: work));
        Assert.Equal([GpuPassState.Standing, GpuPassState.Standing, GpuPassState.Executed], Enumerable.Range(count: 3, start: 0).Select(selector: work.GetPassState));
        Assert.False(condition: work.TryGetPassCount(column: 0, pass: 0, value: out _));
    }
    [Fact]
    public void UpstreamAndDisjointChangesInvalidateExactlyTheirDependentVersions() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        using var node = Node(gpu, model);

        node.ProduceUntilInstalled();
        model.ShadeSignature = 2; model.ShadeValue = 40;
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 2));
        Assert.Equal((10, 40), model.Samples[^1]);
        model.WriterSignature = 2; model.WriterValue = 30;
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 3));
        Assert.Equal((30, 40), model.Samples[^1]);
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 3));
    }
    [Fact]
    public void AnOrdinaryForwardingWriteCannotLeaveItsPredecessorReusable() {
        var model = new Model();
        using var node = Node(new FakePipelineGpu(), model, Graph(preserve: false));

        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 6); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (7, 7));
    }
    [Fact]
    public void AForcedSignatureAndAnInactivePassAreDistinctFromStanding() {
        var model = new Model();
        using var node = Node(new FakePipelineGpu(), model);

        node.ProduceUntilInstalled();
        model.WriterSignature = null;
        node.ProduceFrame(context: default); node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (3, 3));
        model.WriterSignature = 1;
        node.ProduceFrame(context: default);
        Assert.Equal(actual: model.Writes, expected: 4);
        model.InactiveShade = true;
        node.ProduceFrame(context: default); node.ProduceFrame(context: default);
        var sample = new GpuWorkSample();

        Assert.True(condition: node.TryReadCompleted(sample: sample));
        Assert.Equal(GpuPassState.Standing, sample.GetPassState(pass: 0));
        Assert.Equal(GpuPassState.Skipped, sample.GetPassState(pass: 1));
        model.InactiveShade = false;
        node.ProduceFrame(context: default);
        Assert.Equal(actual: model.Shades, expected: 5);
    }
    [InlineData("reset")]
    [InlineData("resize")]
    [InlineData("loss")]
    [Theory]
    public void LifecycleChangesCannotReuseEarlierContents(string change) {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        using var node = Node(gpu, model);

        node.ProduceUntilInstalled(); node.ProduceFrame(context: default);
        switch (change) {
            case "reset": node.Reset(); node.ProduceFrame(context: default); break;
            case "resize": node.Resize(height: 64, width: 64); node.ProduceBuildStart(gpu: gpu); node.ProduceFrame(context: default); break;
            case "loss": node.OnDeviceLost(); node.ProduceUntilInstalled(); break;
        }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
    }
    [InlineData("zero")]
    [InlineData("external")]
    [Theory]
    public void InputsWithoutARetainedContentVersionAlwaysExecute(string kind) {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            Initialization: ((kind == "external") ? ShaderPipelineInitialization.External : ShaderPipelineInitialization.Zero));
        using var external = gpu.CreateDeviceLocal(16, GpuBufferUsage.Storage, new GpuObjectName("test", "external"));
        using var node = Node(gpu, model, input: input);

        if (kind == "external") { node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: external, label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(source: Puck.Abstractions.Presentation.DeliveryPublicSource.Host)), name: "source"); }
        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 5); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (6, 6));
    }
    [Fact]
    public void KnownBufferImportsStandOnlyForTheSameOwnerPublicationAndAllocation() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            Initialization: ShaderPipelineInitialization.External);
        using var first = gpu.CreateDeviceLocal(16, GpuBufferUsage.Storage, new GpuObjectName("test", "first"));
        using var replacement = gpu.CreateDeviceLocal(16, GpuBufferUsage.Storage, new GpuObjectName("test", "replacement"));
        using var node = Node(gpu, model, input: input);
        var publication = new ReferenceRevision(Owner: new ByReference<object>(first), Revision: 1);
        var hostLabel = Puck.Abstractions.Presentation.DeliveryLabel.ForSource(source: Puck.Abstractions.Presentation.DeliveryPublicSource.Host);

        node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: first, label: hostLabel, publication: publication), name: "source");
        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 4); frame++) {
            node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: first, label: hostLabel, publication: publication), name: "source");
            node.ProduceFrame(context: default);
        }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 1));

        publication = publication with { Revision = 2 };
        node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: first, label: hostLabel, publication: publication), name: "source");
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
        publication = publication with { Owner = new ByReference<object>(replacement) };
        node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: first, label: hostLabel, publication: publication), name: "source");
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (3, 3));
        node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: replacement, label: hostLabel, publication: publication), name: "source");
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (4, 4));
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (4, 4));

        node.BindBuffer(buffer: new ShaderPipelineExternalBuffer(buffer: replacement, label: hostLabel), name: "source");
        node.ProduceFrame(context: default);
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (6, 6));
    }
    [Fact]
    public void AReadOnlyPassCannotStandOnAnImportAnotherPassMutates() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        var graph = Graph() with {
            Resources = [
                new(Name: "a", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16, Retained: true),
                new(Name: "b", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16, Retained: true),
                new(Name: "out", Format: "R8G8B8A8Unorm", Dimensions: ShaderPipelineDimensions.Relative()),
            ],
            Packages = [
                new(Name: "mutate", Package: MutableWriter, Inputs: ["source"], Outputs: ["a"]),
                new(Name: "write", Package: Writer, Inputs: ["source"], Outputs: ["b"]),
                new(Name: "composite", Package: Composite, Inputs: ["b", "a"], Outputs: ["out"]),
            ],
        };
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            Initialization: ShaderPipelineInitialization.External);
        using var buffer = gpu.CreateDeviceLocal(16, GpuBufferUsage.Storage, new GpuObjectName("test", "mutable"));
        using var node = Node(gpu, model, graph: graph, input: input, compositeReadsPredecessor: true);

        node.BindBuffer(
            buffer: new ShaderPipelineExternalBuffer(
                buffer: buffer,
                label: Puck.Abstractions.Presentation.DeliveryLabel.ForSource(source: Puck.Abstractions.Presentation.DeliveryPublicSource.Host),
                publication: new ReferenceRevision(Owner: new ByReference<object>(buffer), Revision: 1)
            ),
            name: "source"
        );
        node.ProduceUntilInstalled();
        var records = model.Writes;

        for (var frame = 0; (frame < 3); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: model.Writes, expected: (records + 6));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void NodeOwnedParameterEditsInvalidateEvenAnUnchangedPackageSignature(bool rebind) {
        var model = new Model();
        using var node = Node(new FakePipelineGpu(), model);

        node.ProduceUntilInstalled(); node.ProduceFrame(context: default);
        if (rebind) {
            using var config = JsonDocument.Parse("{\"gain\":2}");

            Assert.True(condition: node.TrySetConfig("write", config.RootElement, out _));
        } else { Assert.True(condition: node.TryWriteParameter(field: "gain", passName: "write", value: 2)); }
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
        Assert.True(condition: node.TryWriteParameter(field: "gain", passName: "write", value: 2));
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
    }
    [Fact]
    public void APreviousReadOfUnwrittenHistoryDoesNotDemandARetainedWriter() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            History: true, Initialization: ShaderPipelineInitialization.Zero);
        using var node = Node(gpu, model, input: input, previous: true);

        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 9); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 1));
    }
    [Fact]
    public void AFailedFrameCannotPublishAContentIdentityThatNeverSubmitted() {
        var model = new Model { RefuseComposite = true };
        using var node = Node(new FakePipelineGpu(), model);

        node.ProduceUntilInstalled();
        Assert.NotNull(node.LastRecordError);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 1));
        model.RefuseComposite = false;
        node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void FailedRecordingRetriesOnlyUnsubmittedRetainedInitialization(bool previouslySubmitted) {
        var gpu = new FakePipelineGpu { Recording = true };
        var model = new Model();
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            Initialization: ShaderPipelineInitialization.Zero, Retained: true);
        using var node = Node(gpu, model, input: input);

        if (previouslySubmitted) { node.ProduceUntilInstalled(); }
        model.RefuseComposite = true;
        node.ProduceUntilInstalled();
        Assert.NotNull(node.LastRecordError);
        gpu.Events.Clear();
        model.RefuseComposite = false;
        node.ProduceFrame(context: default);
        Assert.Equal((previouslySubmitted ? 0 : 1), gpu.Events.Count(predicate: item => item.StartsWith(comparisonType: StringComparison.Ordinal, value: "clear buffer ")));
        var writes = model.Writes;

        node.ProduceFrame(context: default);
        Assert.Equal(actual: model.Writes, expected: writes);
        Assert.Equal((10, 20), model.Samples[^1]);
    }
    [Fact]
    public void ZeroInitializedRetainedInputsKeepTheirInitializationIdentityUntilReset() {
        var model = new Model();
        var input = new ShaderPipelineResource(Name: "source", Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: 16,
            Initialization: ShaderPipelineInitialization.Zero, Retained: true);
        using var node = Node(new FakePipelineGpu(), model, input: input);

        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 5); frame++) { node.ProduceFrame(context: default); }
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 1));
        node.Reset(); node.ProduceFrame(context: default);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (2, 2));
    }
    [Fact]
    public void SteadyStandingFramesAllocateNeitherGpuObjectsNorManagedStorage() {
        var gpu = new FakePipelineGpu();
        var model = new Model();
        using var node = Node(gpu, model);

        node.ProduceUntilInstalled();
        for (var frame = 0; (frame < 8); frame++) { node.ProduceFrame(context: default); }
        var objects = gpu.CreationCount;
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var frame = 0; (frame < 32); frame++) { node.ProduceFrame(context: default); }
        var allocated = (GC.GetAllocatedBytesForCurrentThread() - before);

        Assert.Equal(actual: allocated, expected: 0);
        Assert.Equal(objects, gpu.CreationCount);
        Assert.Equal(actual: (model.Writes, model.Shades), expected: (1, 1));
    }
    [Fact]
    public void AStandingWriterLeavesTheActualLastAccessForTheNextWriter() {
        var gpu = new FakePipelineGpu { Recording = true };
        var model = new Model();
        using var node = Node(gpu, model);

        node.ProduceUntilInstalled();
        var handle = Assert.Single(collection: model.Contents).Key;

        gpu.Barriers.Clear();
        model.ShadeSignature = 2;
        node.ProduceFrame(context: default);
        var write = Assert.Single(collection: gpu.Barriers, predicate: item => ((item.Handle == handle) && item.Barrier.DestinationAccess.HasFlag(flag: GpuAccess.ShaderWrite)));

        Assert.Equal(GpuAccess.ShaderRead, write.Barrier.SourceAccess);
        Assert.Equal(GpuAccess.ShaderRead | GpuAccess.ShaderWrite, write.Barrier.DestinationAccess);
        Assert.Equal(GpuStage.ComputeShader, write.Barrier.SourceStage);
    }
    [InlineData("transient")]
    [InlineData("history")]
    [InlineData("external")]
    [InlineData("published")]
    [InlineData("forwarded")]
    [InlineData("unretained-preservation")]
    [InlineData("root-preservation")]
    [Theory]
    public void InvalidRetainedContractsAreRefusedByName(string kind) {
        var graph = Graph();
        var resources = graph.Resources.ToArray();

        switch (kind) {
            case "transient": resources[0] = resources[0] with { Transient = true }; break;
            case "history": resources[1] = resources[1] with { History = true }; break;
            case "external": resources[0] = resources[0] with { Initialization = ShaderPipelineInitialization.Host }; graph = graph with { Packages = graph.Packages!.Where(predicate: pass => (pass.Name != "write")).ToArray() }; break;
            case "published": graph = graph with { Outputs = ["out", "b"] }; break;
            case "forwarded": resources[1] = resources[1] with { Retained = true }; break;
            case "unretained-preservation": resources[0] = resources[0] with { Retained = false }; break;
            case "root-preservation": resources[0] = resources[0] with { PreservesPredecessor = true }; break;
        }
        if (kind == "external") {
            resources = [resources[0], resources[2]];
            graph = graph with { Packages = [graph.Packages![^1] with { Inputs = ["a"] }] };
        }
        graph = graph with { Resources = resources };
        var failure = Assert.Throws<ShaderPipelineCompilationException>(testCode: () => new RenderGraphCompiler(Catalog()).Compile(definition: graph));

        Assert.Contains(collection: failure.Diagnostics, filter: diagnostic => (diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'a'") || diagnostic.Message.Contains(comparisonType: StringComparison.Ordinal, value: "'b'")));
        Assert.Contains(collection: failure.Diagnostics, filter: diagnostic => (diagnostic.Code == "SHADERPIPE_RETAINED"));
    }

    private sealed class Model : IRenderGraphPackageFactory {
        public ulong? WriterSignature = 1;
        public ulong? ShadeSignature = 1;
        public int WriterValue = 10;
        public int ShadeValue = 20;

        public int Writes;
        public int Shades;
        public bool InactiveShade;
        public bool RefuseComposite;
        public bool StageRegion;

        public readonly Dictionary<nint, (int First, int Second)> Contents = new(capacity: 4);
        public readonly List<(int First, int Second)> Samples = new(capacity: 128);

        public IReadOnlyList<RenderGraphPackageRegion> Regions(RenderGraphPackageRecorderContext context) =>
            ((StageRegion && (context.Package == Writer)) ? [new RenderGraphPackageRegion(ByteCount: 16, Name: "source")] : []);
        public ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken) => ValueTask.FromResult<IDisposable?>(result: null);
        public IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups) => new Recorder(owner: this, package: context.Package, regions: groups.Regions);

        private sealed class Recorder(Model owner, string package, IReadOnlyList<GpuRegion> regions) : IRenderGraphPackageRecorder {
            public void Dispose() { }
            public bool Skips(in FrameContext context) => ((package == Shade) && owner.InactiveShade);
            public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) => ((package == Writer) ? owner.WriterSignature : owner.ShadeSignature);
            public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
                if (package == Composite) {
                    if (owner.RefuseComposite) { throw new InvalidOperationException(message: "Injected composite refusal."); }
                    if (owner.InactiveShade) { owner.Samples.Add(item: default); } else { owner.Samples.Add(item: owner.Contents[recording.Inputs[0].Buffer!.BufferHandle]); }
                } else {
                    var handle = recording.Outputs[0].Buffer!.BufferHandle;

                    // A staged region owes only the words written into it (its first owe is a clear, which is no copy), so the
                    // writer states its content for the frame's copy.
                    if (regions.Count == 1) { _ = regions[0].Write(bytes: [1, 2, 3, 4], offset: 0); }
                    if (package is Writer or MutableWriter) { owner.Writes++; owner.Contents[handle] = (owner.WriterValue, 0); } else { owner.Shades++; owner.Contents[handle] = (owner.Contents[handle].First, owner.ShadeValue); }
                }
                return RenderGraphPackageOutcome.Drew;
            }
        }
    }
}
