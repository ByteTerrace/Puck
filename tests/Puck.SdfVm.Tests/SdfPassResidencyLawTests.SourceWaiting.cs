using Puck.Hosting;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassResidencyLawTests : SdfWorldPassesTestBase {
    [InlineData(SdfProductOutcome.Pending, SdfProductOutcome.Refused)]
    [InlineData(SdfProductOutcome.ShapeRefused, SdfProductOutcome.Pending)]
    [InlineData(SdfProductOutcome.Failed, SdfProductOutcome.Pending)]
    [InlineData(SdfProductOutcome.Ready, SdfProductOutcome.Failed)]
    [Theory]
    public void AnUnavailableShapeCannotReadAsACompletedBake(SdfProductOutcome geometry, SdfProductOutcome placement) {
        var wait = SdfResidencyWait.ForShapes(geometry: geometry, owed: 0, placement: placement);

        Assert.Equal(expected: SdfResidencyWaitKind.ShapesUnavailable, actual: wait.Kind);
        Assert.Equal(expected: SdfResidencyWaitKind.Shapes, actual: SdfResidencyWait.ForShapes(geometry: SdfProductOutcome.Ready, owed: 0, placement: SdfProductOutcome.Pending).Kind);
    }
    [Fact]
    public void APredictedArrivalStagesWithoutRenderingAndAnUnreadNeighbourCostsNoCapture() {
        var source = new WaitingFrameSource(frame: Frame());
        var idle = new WaitingFrameSource(frame: Frame());
        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(device: gpu);
        using var approaching = new SdfWorldResidency(frameSource: source, height: Extent, width: Extent,
            name: "approaching", kernels: SdfTestPipelines.Kernels(), pipelines: SdfTestPipelines.Cache());
        using var unread = new SdfWorldResidency(frameSource: idle, height: Extent, width: Extent,
            name: "unread", kernels: SdfTestPipelines.Kernels(), pipelines: SdfTestPipelines.Cache());
        var passes = new SdfWorldPasses(resolve: name => new SdfWorldView(Residency: ((name == "lead") ? approaching : unread), View: 0));
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);

        _ = passes.CounterOf(instance: "lead");
        _ = passes.CounterOf(instance: "other");
        approaching.Want("root", "lead", 4f);
        approaching.Until(step: () => {
            passes.BeginFrame(in context);
            passes.ReadsPrepared(in context, jobs: null);
            return (approaching.IsReady && (approaching.MeshResidencyPending is null));
        }, reason: () => (approaching.MeshResidencyPending ?? approaching.NotReadyReason));
        Assert.True(condition: (source.Captures > 0));
        Assert.Equal(0, idle.Captures);
        Assert.Equal(["unread"], passes.UnloadedWorlds());
        Assert.False(condition: passes.HasRenderedResolvedView(instance: "lead"));
        Assert.False(condition: passes.HasRenderedResolvedView(instance: "other"));
        Assert.Equal(0, approaching.LateStagings);
    }
    // THE LAW (C0.4): a frame source that waits on a build answers through the residency, never by blocking. Before its
    // first frame the residency's not-ready reason names the build; once it renders, a capture that films nothing keeps
    // the frame standing, the view is withheld, and the graph answers waiting with the build's reason, which is what a
    // lockstep host holds its tick on and what world.wait names; the next frame the source films renders again.
    [Fact]
    public void AFrameSourceWaitingOnABuildAnswersWaitingWithItsReasonAndKeepsTheFrameStanding() {
        const string BuildReason = "the test program is building";
        var gpu = new FakeGpuDevice();
        var pipelines = SdfTestPipelines.Cache();
        var source = new WaitingFrameSource(frame: Frame()) { Building = BuildReason };
        using var view = new SdfTestView(
            device: gpu,
            extent: Extent,
            hostsOnDirectX: false,
            pipelines: pipelines,
            residency: new SdfWorldResidency(
                frameSource: source,
                height: Extent,
                kernels: SdfTestPipelines.Kernels(),
                name: SdfTestView.Instance,
                pipelines: pipelines,
                width: Extent
            )
        );
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);

        _ = view.Produce(context: in context);
        Assert.Contains(expectedSubstring: BuildReason, actualString: view.Residency.NotReadyReason);
        Assert.Equal(expected: BuildReason, actual: view.Residency.SourceWaiting);

        source.Building = null;
        view.Residency.Until(
            step: () => (view.Produce(context: in context) && view.Runtime.Render.IsRendered),
            reason: () => (view.NotReadyReason ?? view.Runtime.Render.Reason)
        );

        var captures = source.Captures;

        source.Building = BuildReason;
        _ = view.Produce(context: in context);

        Assert.Equal(expected: (captures + 1), actual: source.Captures);
        Assert.Equal(expected: FrameCompletion.NotYetRenderable, actual: view.Runtime.Render.Completion);
        Assert.Contains(expectedSubstring: BuildReason, actualString: view.Runtime.Render.Reason);
        Assert.Contains(expectedSubstring: BuildReason, actualString: view.Passes.WithheldOf(instance: SdfTestView.Instance, published: true));
        Assert.Null(@object: view.Passes.WithheldOf(SdfTestView.Instance, published: false));
        Assert.True(condition: view.Residency.IsReady);

        source.Building = null;
        TestLiveness.Until(
            step: () => (view.Produce(context: in context) && view.Runtime.Render.IsRendered),
            reason: () => view.Runtime.Render.Reason
        );
        Assert.Null(@object: view.Residency.SourceWaiting);
        Assert.Null(@object: view.Passes.WithheldOf(instance: SdfTestView.Instance, published: true));
    }

    // Films its frame, or nothing while a build stands, naming the build.
    private sealed class WaitingFrameSource(SdfFrame frame) : ISdfFrameSource {
        public string? Building { get; set; }
        public int Captures { get; private set; }
        public string? Waiting => Building;

        public SdfFrame? CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            Captures++;

            return ((Building is null) ? frame : null);
        }
    }
}
