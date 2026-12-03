using System.Numerics;
using Puck.Abstractions.Presentation;
using Puck.Shaders;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassCaptureLawTests : SdfWorldPassesTestBase {
    [InlineData(0, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [Theory]
    public void AnOrdinaryCaptureKeepsCleanHistoryWhileConvergenceAndTaintRestartIt(int samples, bool tainted) {
        using var rig = new TemporalRig(views: 1, feed: tainted, temporal: true);

        rig.Produce();
        var preceding = rig.HistoryFrames();

        Assert.NotEqual(actual: preceding, expected: 0u);
        Assert.True(condition: rig.PreviousValid());
        Assert.Equal(expected: tainted, actual: (rig.Passes.TaintOf(instance: "world") is not null));
        if (tainted) { rig.Filling = true; }
        var request = new FrameCaptureRequest(converge: samples, path: "unused-capture-history-law.png");
        var convergence = new RenderGraphConvergence(request: request);

        // Exercise the package's capture notification without asking the fake device to write a PNG. The recorded
        // production pass block must retain the ordinary sequence, or start the requested clean sequence at zero.
        rig.Passes.BeginConvergence(convergence: convergence, instance: "world");
        rig.Produce();
        var restart = ((samples > 0) || tainted);
        var first = (restart ? 0u : (preceding + 1u));

        Assert.Equal(expected: first, actual: rig.HistoryFrames());
        Assert.Equal(expected: !restart, actual: rig.PreviousValid());
        Assert.Equal(expected: SdfTemporalHistory.Sample(index: first), actual: rig.Jitter());
        Assert.Null(@object: rig.Passes.TaintOf(instance: "world"));
        if (convergence.IsActive) { convergence.Count(); }
        rig.Produce();
        Assert.Equal(expected: (first + 1u), actual: rig.HistoryFrames());
        Assert.True(condition: rig.PreviousValid());
        Assert.Equal(expected: SdfTemporalHistory.Sample(index: (first + 1u)), actual: rig.Jitter());
        Assert.True(condition: request.TryFail(error: new OperationCanceledException()));
    }
    // A presented capture holds nothing, so tainted history is discarded on its own: once, restarting the sequence for
    // until it converges, while clean history keeps its samples.
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void DiscardingTaintedHistoryRestartsItForOnePeriodAndLeavesCleanHistoryAlone(bool tainted) {
        using var rig = new TemporalRig(views: 1, feed: tainted, temporal: true);

        rig.Produce();
        var preceding = rig.HistoryFrames();

        if (tainted) { rig.Filling = true; }
        Assert.Equal(expected: (tainted ? ((int)SdfWorldPackage.ConvergedRenders) : 0), actual: rig.Passes.DiscardTaintedState(instance: "world"));
        Assert.Equal(expected: 0, actual: rig.Passes.DiscardTaintedState(instance: "world"));
        rig.Produce();
        Assert.Equal(expected: (tainted ? 0u : (preceding + 1u)), actual: rig.HistoryFrames());
        Assert.Null(@object: rig.Passes.TaintOf(instance: "world"));
    }
    // The glass fragment (SdfWorldPackage.WithGlass) adds passes between views and the resolve; a capture's discard
    // must leave its renders as clean as the plain fragment's, and a capture of it must complete.
    [Fact]
    public void ACaptureOfTheGlassFragmentDiscardsTaintedHistoryAndCompletes() {
        using var rig = new TemporalRig(views: 1, feed: true, glass: true, temporal: true);

        rig.Produce();
        Assert.Contains(expectedSubstring: SdfWorldPackage.Parts.GlassShade, actualString: string.Join(separator: ' ', values: rig.Passes.FragmentOf(instance: "world")!.Passes.Select(selector: static pass => pass.Name)), comparisonType: StringComparison.Ordinal);
        Assert.NotNull(@object: rig.Passes.TaintOf(instance: "world"));
        rig.Filling = true;

        var request = new FrameCaptureRequest(path: "unused-glass-capture-law.png");

        rig.Runtime.RequestCapture(request: request);
        rig.Produce();
        Assert.Null(@object: rig.Passes.TaintOf(instance: "world"));
        Assert.Null(@object: rig.Runtime.UnservedCaptureReason);
        Assert.True(condition: request.TryFail(error: new OperationCanceledException()) || request.Completion.IsCompleted);
    }
    // A capture holds the frame it serves, and every render of the held frame under the motion view reads the motion
    // that frame was presented with: its previous view stays valid and the tables keep both pose revisions, rather than
    // settling to still on the hold's first upload. The hold's end settles them as a still frame does.
    [Fact]
    public void AnOrdinaryCaptureOfTheMotionViewKeepsTheHeldFramesMotion() {
        using var rig = new TemporalRig(views: 1);
        var moved = new SdfMovedTransforms();
        var transforms = new[] { new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.Zero) };

        void Step() {
            moved.Begin(everything: false, tableRows: transforms.Length);
            transforms[0] = (transforms[0] with { Position = (transforms[0].Position + Vector3.UnitX) });
            moved.Owe(count: 1, start: 0);
            rig.SourceFrame = (rig.SourceFrame with { DynamicTransforms = transforms, MovedTransforms = moved });
        }

        rig.Selected.DebugMode = DebugViewModes.Motion;
        for (var frame = 0; (frame < 3); frame++) {
            Step();
            rig.Produce();
        }
        var tables = rig.Selected.Tables!;
        var presented = (tables.PreviousPoseRevision, tables.PoseRevision);

        Assert.True(condition: rig.PreviousValid());
        Assert.NotEqual(expected: presented.PreviousPoseRevision, actual: presented.PoseRevision);

        var request = new FrameCaptureRequest(path: "unused-motion-capture-law.png");

        rig.Passes.BeginConvergence(convergence: new RenderGraphConvergence(request: request), instance: "world");
        for (var frame = 0; (frame < 3); frame++) {
            rig.Produce();
            Assert.True(condition: rig.Selected.HoldsFrame);
            Assert.True(condition: rig.PreviousValid());
            Assert.Equal(expected: presented, actual: (tables.PreviousPoseRevision, tables.PoseRevision));
        }
        Assert.True(condition: request.TryFail(error: new OperationCanceledException()));
        rig.Produce();
        Assert.Equal(expected: (presented.PoseRevision, presented.PoseRevision), actual: (tables.PreviousPoseRevision, tables.PoseRevision));
        Assert.True(condition: rig.PreviousValid());
    }

    // A frame the runtime does not count, because the view read a tainted image, renders the same sample again, so the
    // capture's Nth counted render, the one it serves, is at jitter index N-1 however many tainted frames came first.
    [Fact]
    public void ARenderOverATaintedReadTakesTheSameSampleAgain() {
        const int Converge = 4;
        const int Tainted = 3;
        using var rig = new TemporalRig(views: 1, feed: true);
        var request = new FrameCaptureRequest(converge: Converge, path: "unused-tainted-temporal-law.png");

        rig.Runtime.RequestCapture(request: request);
        for (var frame = 0; (frame < Tainted); frame++) {
            rig.Produce();
            Assert.Equal(expected: 0u, actual: rig.HistoryFrames());
        }
        rig.Filling = true;
        for (var sample = 0U; (sample < Converge); sample++) {
            rig.Produce();
            Assert.Equal(expected: sample, actual: rig.HistoryFrames());
        }
        _ = request.TryFail(error: new OperationCanceledException());
    }
    // Cadence never keeps a jittered sample: once the converging capture ends, a still view renders once more at the
    // pixel center and then stands. The capture asks for one sample more than the law renders, so it is still waiting,
    // never served, when the law withdraws it.
    [Fact]
    public void AStillViewRendersOnceUnjitteredAfterItsCaptureEndsAndThenStands() {
        const int Rendered = 8;
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.StandConverged();
        var request = new FrameCaptureRequest(converge: (Rendered + 1), path: "unused-still-temporal-law.png");

        rig.Runtime.RequestCapture(request: request);
        for (var sample = 0U; (sample < Rendered); sample++) {
            rig.Produce();
            Assert.Equal(expected: sample, actual: rig.HistoryFrames());
        }
        Assert.NotEqual(expected: Vector2.Zero, actual: rig.Jitter());
        Assert.True(condition: request.TryFail(error: new OperationCanceledException()));
        rig.Produce();
        Assert.False(condition: rig.Stood());
        Assert.Equal(expected: Vector2.Zero, actual: rig.Jitter());
        rig.Produce();
        Assert.True(condition: rig.Stood());
    }
}
