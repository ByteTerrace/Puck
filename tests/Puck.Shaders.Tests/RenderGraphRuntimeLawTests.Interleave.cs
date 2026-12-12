using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Testing;

namespace Puck.Shaders.Tests;

// Joints: view instances of one wave that read nothing of one another reach the queue stage by stage, every instance's
// pass of a stage beside the others' with no barrier between them; an instance that reads another's output, this frame
// or its previous one, reaches the queue wholly after it.
public sealed partial class RenderGraphRuntimeLawTests {
    private const string Neighbour = "neighbour";
    private const uint ViewTag = 101u;
    private const uint NeighbourTag = 102u;

    [Fact]
    public void ARecorderCannotSendAnUploadOrWaitOnItsPendingAlias() {
        var gpu = new FakePipelineGpu { CompletedThrough = 0 };
        gpu.BatchSubmissions();
        using var alias = gpu.CreateSubmissionFence(new("tables", "upload", index: 0));
        using var owner = gpu.CreateSubmissionFence(new("tables", "upload", index: 1));
        var timeline = gpu.Timeline;
        gpu.BeginBatch();
        using (GpuQueueWork.Attribute(GpuQueueCategory.Upload)) {
            gpu.Submit([1], alias);
            gpu.Submit([2], owner);
        }
        Exception? wait = null;
        Exception? checkpoint = null;
        var recorder = Task.Run(() => {
            wait = Record.Exception(alias.Wait);
            checkpoint = Record.Exception(() => _ = timeline.Checkpoint());
        }, TestContext.Current.CancellationToken);
        TestLiveness.Until(step: () => recorder.IsCompleted, reason: () => "The recorder could not leave the pending upload.");
        Assert.True(recorder.IsCompletedSuccessfully);
        Assert.Contains("tables/upload[0]", Assert.IsType<InvalidOperationException>(wait).Message);
        Assert.IsType<InvalidOperationException>(checkpoint);
        Assert.False(alias.ReachedQueue);
        Assert.False(owner.ReachedQueue);
        Assert.Equal(0, gpu.SubmissionsMade);

        // The submitter can still hand both over once. Waiting on one retires neither slot early
        // and the other stays tied to that submission across reuse of its owner.
        owner.HandOff();
        Assert.True(alias.ReachedQueue);
        Assert.False(alias.IsSignaled);
        Assert.Equal(1, gpu.SubmissionsMade);
        owner.Wait();
        gpu.Submit([3], owner);
        gpu.FlushBatch();
        alias.Wait();
        Assert.False(owner.IsSignaled);
        Assert.Equal(2, gpu.SubmissionsMade);
    }

    [Fact]
    public void AProducerCannotRetireDuringItsHandOffAndARefusalRollsBackBothViews() {
        var gpu = new FakePipelineGpu();
        gpu.BatchSubmissions();
        using var jobs = new Puck.Hosting.Jobs.JobPool(new Puck.Hosting.Jobs.JobWorkers(requested: 2));
        var recorders = new Recorders { Jobs = jobs };
        var view = new ViewPackage { DispatchTurn = 0, EmitTags = new() { [PackageView] = ViewTag, [Neighbour] = NeighbourTag } };
        recorders.Registry.Register(factory: view, package: RenderGraphPackageCatalog.SdfWorld);
        using var runtime = Runtime(gpu, recorders, Set(PackageInstance(), PackageInstance() with {
            Name = Neighbour, Reads = [new RenderGraphRead(Producer: PackageView)]
        }), Neighbour, new RenderGraphRuntimeGraph[2]);
        var frames = new Frames(runtime, [new(Height: 1, Instance: PackageView, Width: 1), new(Height: 1, Instance: Neighbour, Width: 1)],
            [new(Consumer: Neighbour, Height: 1, Producer: PackageView, Width: 1)]);
        frames.Settle();
        frames.Next(6);
        var producer = runtime.Node(0).FrameCounter;
        var reader = runtime.Node(1).FrameCounter;
        var queued = gpu.SubmissionsMade;
        IGpuSubmissionFence? refused = null;
        Exception? premature = null;

        // Stop the producer exactly between the split taking the lists and the backend accepting them.
        // A wait here used to see an empty batch, return success and let the caller recycle the slot.
        gpu.BeforeQueue = fence => {
            gpu.BeforeQueue = null;
            refused = fence;
            premature = Record.Exception(fence.Wait);
            throw new InvalidDataException("The fake queue refused the producer.");
        };
        Assert.Throws<InvalidDataException>(() => frames.Next());
        Assert.Contains(PackageView, Assert.IsType<InvalidOperationException>(premature).Message);
        Assert.NotNull(refused);
        Assert.Contains(PackageView, Assert.Throws<GpuSubmissionAbandonedException>(() => _ = refused.IsSignaled).Message);
        Assert.Equal(queued, gpu.SubmissionsMade);
        Assert.Equal(producer, runtime.Node(0).FrameCounter);
        Assert.Equal(reader, runtime.Node(1).FrameCounter);

        // Reuse every slot, including the abandoned one, and check both sides of the emission cut.
        frames.Next(6);
        Assert.Equal(producer + 6, runtime.Node(0).FrameCounter);
        Assert.Equal(reader + 6, runtime.Node(1).FrameCounter);
        Assert.Equal(queued + 12, gpu.SubmissionsMade);
    }

    [Fact]
    public void AClosedDispatchRunsInOrderAndFollowsTheCurrentArguments() {
        var gpu = new FakePipelineGpu { TracksQueueOrder = true };
        gpu.BatchSubmissions();
        var recorders = new Recorders();
        using var module = gpu.Create(GpuShaderStage.Compute, ReadOnlyMemory<byte>.Empty);
        using var pipeline = gpu.Create(module, new GpuComputePipelineDescription("view", [], null), default);
        var view = new ViewPackage { Pipeline = pipeline, DispatchTurn = 0, EmitTags = new() { [PackageView] = ViewTag, [Neighbour] = NeighbourTag } };
        recorders.Registry.Register(factory: view, package: RenderGraphPackageCatalog.SdfWorld);
        using var runtime = Runtime(gpu, recorders, Set(PackageInstance(), PackageInstance() with {
            Name = Neighbour, Reads = [new RenderGraphRead(Producer: PackageView)]
        }), Neighbour, new RenderGraphRuntimeGraph[2]);
        var frames = new Frames(runtime, [new(Height: 1, Instance: PackageView, Width: 1), new(Height: 1, Instance: Neighbour, Width: 1)],
            [new(Consumer: Neighbour, Height: 1, Producer: PackageView, Width: 1)]);
        frames.Settle();
        for (var frame = 0; frame < 12; frame++) {
            view.DispatchTurn = frame % 2;
            _ = frames.Next();
        }
        gpu.Recording = true;
        Check(offset: 0, recorded: false);
        Check(offset: 100, recorded: true);
        Check(offset: 0, recorded: false);
        gpu.DescriptorRevision++;
        Check(offset: 0, recorded: true);

        gpu.Recording = false;
        frames.Next(12);
        Assert.Equal(0L, AllocationWindow.Least(() => {
            view.Parts.Clear();
            view.AskedUnread.Clear();
            foreach (var unread in view.AskedUnreadBy.Values) { unread.Clear(); }
            gpu.QueueOrder.Clear();
            frames.Next(12);
        }));

        gpu.Recording = true;
        gpu.SupportsResubmission = false;
        Check(offset: 0, recorded: true);

        void Check(uint offset, bool recorded) {
            view.Offset = offset;
            gpu.QueueOrder.Clear();
            gpu.Dispatches.Clear();
            _ = frames.Next();

            var expected = new[] { ViewTag, NeighbourTag }.SelectMany(tag =>
                Enumerable.Range(1, SdfWorldPackage.NativeFragment.Passes.Count).Select(stage => (tag, offset + (uint)stage)));
            Assert.Equal(expected, Tagged(gpu.QueueOrder).Select(at => gpu.QueueOrder[at]!.Value));
            Assert.Equal(recorded, gpu.Dispatches.Any(command => command.X == ViewTag && command.Y == 2 + offset));
        }
    }

    [Fact]
    public void IndependentViewInstancesInterleaveTheirPassesByStage() {
        var queue = QueueOfTwoViews(reads: []);
        var dispatches = Tagged(queue: queue);
        var stages = SdfWorldPackage.NativeFragment.Passes.Count;

        Assert.Equal(expected: (2 * stages), actual: dispatches.Count);
        for (var stage = 0; (stage < stages); stage++) {
            var (first, second) = (dispatches[2 * stage], dispatches[(2 * stage) + 1]);

            // Each stage holds both instances' passes of that stage, side by side.
            Assert.Equal(expected: (uint)(stage + 1), actual: queue[first]!.Value.Y);
            Assert.Equal(expected: (uint)(stage + 1), actual: queue[second]!.Value.Y);
            Assert.NotEqual(expected: queue[first]!.Value.X, actual: queue[second]!.Value.X);
            // No barrier separates them, so the queue may run them together.
            for (var at = (first + 1); (at < second); at++) {
                Assert.NotNull(@object: queue[at]);
            }
        }
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AViewThatReadsAnotherReachesTheQueueAfterIt(bool previousFrame) {
        var queue = QueueOfTwoViews(reads: [new RenderGraphRead(PreviousFrame: previousFrame, Producer: PackageView)]);
        var dispatches = Tagged(queue: queue);
        var lastProducer = dispatches.Where(predicate: at => (queue[at]!.Value.X == ViewTag)).Max();
        var firstConsumer = dispatches.Where(predicate: at => (queue[at]!.Value.X == NeighbourTag)).Min();

        Assert.Equal(expected: (2 * SdfWorldPackage.NativeFragment.Passes.Count), actual: dispatches.Count);
        Assert.True(condition: (lastProducer < firstConsumer), userMessage: $"The reader's first pass reached the queue at {firstConsumer}, before its producer's last at {lastProducer}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SiblingConsumersOfOneBufferOverlapOnlyWhenBothRead(bool writes) =>
        CheckSiblingConsumers(writes: writes, fails: false);

    [Fact]
    public void ACarriedFrameCompletesWhenItsSiblingThrowsAfterSubmission() =>
        CheckSiblingConsumers(writes: false, fails: true);

    private static void CheckSiblingConsumers(bool writes, bool fails) {
        var gpu = new FakePipelineGpu();
        using var buffer = new GpuLentBuffer(gpu.Services.BufferFactory.CreateDeviceLocal(4096, GpuBufferUsage.Storage, new("test", "shared")));
        var recorders = new Recorders();
        recorders.Registry.Register(factory: new BorrowedPackage(buffer), package: BufferPackage);
        recorders.Registry.Register(factory: new TaggedBufferPass(stage: 1), package: "cache.update");
        recorders.Registry.Register(factory: new TaggedBufferPass(stage: 1), package: "cache.read");
        var publish = new TaggedBufferPass(stage: 2);
        recorders.Registry.Register(factory: publish, package: Over);
        var set = Set(
            new RenderGraphInstance(Name: PackageView, Passes: 2, Reads: [new("cache", Kind: ShaderPipelineResourceKind.Buffer)], Refresh: RenderGraphRefresh.EveryFrame),
            new RenderGraphInstance(Name: Neighbour, Passes: 2, Reads: [new("cache", Kind: ShaderPipelineResourceKind.Buffer)], Refresh: RenderGraphRefresh.EveryFrame),
            new RenderGraphInstance(Name: "cache", ExternalPackage: BufferPackage, Output: ShaderPipelineResourceKind.Buffer, Passes: 4, Reads: [], Refresh: RenderGraphRefresh.EveryFrame));
        using var runtime = Runtime(gpu, recorders, set, Neighbour, MutableBufferGraph(mutable: writes), MutableBufferGraph(mutable: false), null!);
        var frames = new Frames(runtime, [new(Height: 1, Instance: PackageView, Width: 1), new(Height: 1, Instance: Neighbour, Width: 1)], []);

        TestLiveness.Until(() => {
            frames.Next();
            return (runtime.Node(0).FrameCounter > 1) && (runtime.Node(1).FrameCounter > 1);
        });
        gpu.TracksQueueOrder = true;
        if (fails) {
            var before = runtime.Node(0).FrameCounter + runtime.Node(1).FrameCounter;
            publish.FailNext = true;
            Assert.Throws<InvalidDataException>(() => frames.Next());
            Assert.Equal(before + 2, runtime.Node(0).FrameCounter + runtime.Node(1).FrameCounter);
        } else {
            frames.Next();
        }

        var stages = Tagged(queue: gpu.QueueOrder).Select(at => gpu.QueueOrder[at]!.Value.Y);
        uint[] expected = writes ? [1u, 2u, 1u, 2u] : [1u, 1u, 2u, 2u];
        Assert.Equal(expected, stages);
    }

    private sealed class TaggedBufferPass(uint stage) : IRenderGraphPackageFactory {
        public bool FailNext;

        public ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken) => ValueTask.FromResult<IDisposable?>(null);

        public IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups) =>
            new Recorder(this, context.Instance == PackageView ? ViewTag : NeighbourTag, stage);

        private sealed class Recorder(TaggedBufferPass owner, uint tag, uint stage) : IRenderGraphPackageEmitter, IRenderGraphPackageReadback {
            public RenderGraphPackageOutcome Decide(in RenderGraphPackageRecording recording) => RenderGraphPackageOutcome.Drew;
            public void Emit(in RenderGraphPackageRecording recording) => recording.Recorder.Dispatch(recording.CommandBuffer, tag, stage, 1u);
            public ulong ReadbackBytes => 0;
            public bool TryReadback(int slot, int index, out RenderGraphBufferReadback readback) {
                readback = default;
                return false;
            }
            public void Submitted(int slot) {
                if (!owner.FailNext) { return; }
                owner.FailNext = false;
                throw new InvalidDataException("Readback submission callback failed.");
            }
            public void Abandoned(int slot) { }
            public void Dispose() { }
        }
    }

    // Two emitting view instances, the second reading the first as `reads` say, settled; returns the dispatches and
    // barriers of one further frame in queue order.
    private static List<(uint X, uint Y)?> QueueOfTwoViews(RenderGraphRead[] reads) {
        var gpu = new FakePipelineGpu();
        var recorders = new Recorders();
        var view = new ViewPackage { EmitTags = new() { [PackageView] = ViewTag, [Neighbour] = NeighbourTag } };

        recorders.Registry.Register(factory: view, package: RenderGraphPackageCatalog.SdfWorld);
        using var runtime = Runtime(gpu, recorders,
            Set(PackageInstance(), PackageInstance() with { Name = Neighbour, Reads = reads }),
            Neighbour, new RenderGraphRuntimeGraph[2]);
        var index = 0L;
        RenderGraphFootprint[] footprints = ((reads.Length == 0)
            ? []
            : [new RenderGraphFootprint(Consumer: Neighbour, Height: 1, Producer: PackageView, Width: 1)]);

        void Produce() {
            var frame = new RenderGraphFrame(DisplayHeight: Display, DisplayHertz: 60, DisplayWidth: Display, Footprints: footprints, Index: index,
                Roots: [new RenderGraphRoot(Height: 1, Instance: PackageView, Width: 1), new RenderGraphRoot(Height: 1, Instance: Neighbour, Width: 1)],
                Tick: index++);

            _ = runtime.ProduceFrame(context: default, frame: in frame);
        }

        TestLiveness.Until(step: () => {
            Produce();
            return ((runtime.Node(instance: 0).FrameCounter > 1) && (runtime.Node(instance: 1).FrameCounter > 1) &&
                !runtime.Node(instance: 0).HasPendingCandidate && !runtime.Node(instance: 1).HasPendingCandidate);
        });
        gpu.TracksQueueOrder = true;
        Produce();
        return gpu.QueueOrder;
    }
    // The places in queue order of the two views' dispatches.
    private static List<int> Tagged(List<(uint X, uint Y)?> queue) =>
        [.. Enumerable.Range(start: 0, count: queue.Count).Where(predicate: at => queue[at] is { X: ViewTag or NeighbourTag })];
}
