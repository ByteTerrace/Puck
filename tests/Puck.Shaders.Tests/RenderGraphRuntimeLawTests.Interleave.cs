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
