using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfPassHistoryLawTests : SdfWorldPassesTestBase {
    [Fact]
    public void FollowingAViewOrCrossingToAnotherResidencyRestartsTheSequenceWithoutARebuild() {
        using var rig = new TemporalRig(views: 2, secondResidency: true);
        var request = new FrameCaptureRequest(converge: 256, path: "unused-temporal-law.png");

        rig.Runtime.RequestCapture(request: request);
        rig.Produce();
        Assert.Equal(expected: 0u, actual: rig.HistoryFrames());
        rig.Produce();
        Assert.Equal(expected: 1u, actual: rig.HistoryFrames());
        var revision = rig.Passes.CounterOf(instance: "world")!.Revision;

        rig.ViewIndex = 1;
        rig.Produce();
        Assert.Equal(expected: 0u, actual: rig.HistoryFrames());
        Assert.Equal(expected: revision, actual: rig.Passes.CounterOf(instance: "world")!.Revision);
        rig.Produce();
        Assert.Equal(expected: 1u, actual: rig.HistoryFrames());
        rig.Selected = rig.Second!;
        rig.Produce();
        Assert.Equal(expected: 0u, actual: rig.HistoryFrames());
        Assert.Equal(expected: revision, actual: rig.Passes.CounterOf(instance: "world")!.Revision);
        rig.Produce();
        Assert.Equal(expected: 1u, actual: rig.HistoryFrames());
        Assert.True(condition: request.TryFail(error: new OperationCanceledException()));
    }

    // A reconfiguration that keeps the view leaves its still output standing: the view rendered once and renders no
    // more, whatever set the runtime runs around it.
    [Fact]
    public void AStillViewKeptByAReconfigurationRendersNoMore() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.StandConverged();
        // The rig has stood converged with its lighting and history fill at rest; the still view stands from there.
        var rendered = rig.World.FrameCounter;
        var before = new GpuWorkSample();

        Assert.True(condition: rig.World.TryReadCompleted(sample: before));
        for (var reconfiguration = 0; (reconfiguration < 3); reconfiguration++) {
            Assert.True(condition: RenderGraphInstanceSet.TryCreate(instances: [.. rig.Runtime.Instances.Instances], refusal: out _, set: out var set));
            Assert.True(condition: rig.Runtime.TryReconfigure(graphs: new RenderGraphRuntimeGraph?[set.Instances.Count], refusal: out var refusal, root: "world", set: set), userMessage: refusal?.Message);
            for (var frame = 0; (frame < 4); frame++) {
                rig.Produce();
                Assert.True(condition: rig.Stood(), userMessage: $"reconfiguration {reconfiguration}, frame {frame}");
            }
        }
        Assert.Equal(expected: rendered, actual: rig.World.FrameCounter);

        var completed = new GpuWorkSample();

        Assert.True(condition: rig.World.TryReadCompleted(sample: completed));
        Assert.Equal(expected: before.Submission, actual: completed.Submission);
    }
    // The motion view reads the previous view: turned on over a still scene it renders once with none, once with the
    // stationary previous view, and only then stands.
    [Fact]
    public void TheMotionViewRendersItsStationaryMotionUnderCadenceBeforeStanding() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.StandConverged();
        rig.Selected.DebugMode = DebugViewModes.Motion;
        rig.Produce();
        Assert.False(condition: rig.Stood());
        Assert.False(condition: rig.PreviousValid());
        rig.Produce();
        Assert.False(condition: rig.Stood());
        Assert.True(condition: rig.PreviousValid());
        rig.Produce();
        Assert.True(condition: rig.Stood());
        Assert.True(condition: rig.PreviousValid());
    }
    [Fact]
    public void RebuildingAnUnnamedViewDiscardsItsPreviousCameraEvenWhenItsEpochAndPosesStayStill() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.Selected.DebugMode = DebugViewModes.Motion;
        rig.Produce();
        rig.Produce();
        Assert.True(condition: rig.PreviousValid());
        var revision = rig.Passes.CounterOf(instance: "world")!.Revision;

        rig.Produce(named: false);
        Assert.Equal(expected: 0UL, actual: rig.Runtime.Node(instance: 0).OwnedBytes);
        Assert.False(condition: rig.Passes.HasRenderedResolvedView(instance: "world"));
        TestLiveness.Within(frames: 128, step: () => {
            rig.Produce();
            return !rig.Stood();
        }, building: () => (rig.Selected.MeshIrradiance.HostWorking || rig.World.IsBuildingCandidate),
            reason: () => "The released view never rendered again.");

        Assert.Equal(expected: revision, actual: rig.Passes.CounterOf(instance: "world")!.Revision);
        Assert.False(condition: rig.PreviousValid());
        Assert.Equal(expected: 0U, actual: rig.HistoryFrames());
        rig.Produce();
        Assert.True(condition: rig.PreviousValid());
    }
    // A temporal view's resolve pipeline is leased into the residency it crosses to, so its passes follow in place, with
    // no rebuild and so no frame held of the departed world, and its history restarts at the pixel center.
    [Fact]
    public void ATemporalViewCrossesToAnotherResidencyInPlace() {
        using var rig = new TemporalRig(views: 1, secondResidency: true, temporal: true);
        var revision = rig.Passes.CounterOf(instance: "world")!.Revision;

        rig.Produce();
        Assert.NotEqual(expected: 0u, actual: rig.HistoryFrames());
        rig.Selected = rig.Second!;
        rig.Produce();
        Assert.Equal(expected: revision, actual: rig.Passes.CounterOf(instance: "world")!.Revision);
        Assert.True(condition: rig.Passes.HasRenderedResolvedView(instance: "world"));
        Assert.Equal(expected: 0u, actual: rig.HistoryFrames());
        Assert.Equal(expected: Vector2.Zero, actual: rig.Jitter());
    }

    // A view the display stops showing is parked: nothing renders it. Shown again, a temporal view starts a new epoch, its
    // first render at the pixel center with no history, and it stands only once it converges, even though its binding,
    // camera, poses and extent never moved; a spatial view's still output stands at once, costing no render.
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public void AParkedViewShownAgainStartsANewEpochOnlyWhereItReconstructs(bool temporal) {
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: temporal);

        rig.StandConverged();
        rig.Parked = true;
        for (var frame = 0; (frame < 3); frame++) {
            rig.Produce();
            Assert.True(condition: rig.Stood(), userMessage: $"parked frame {frame}");
        }
        rig.Parked = false;
        rig.Produce();
        if (!temporal) {
            Assert.True(condition: rig.Stood());
            return;
        }
        for (var sample = 0U; (sample < SdfWorldPackage.ConvergedRenders); sample++) {
            if (sample != 0U) { rig.Produce(); }
            Assert.False(condition: rig.Stood(), userMessage: $"sample {sample} after it is shown again");
            Assert.Equal(expected: sample, actual: rig.HistoryFrames());
            Assert.Equal(expected: SdfTemporalHistory.Sample(index: sample), actual: rig.Jitter());
        }
        rig.Produce();
        Assert.True(condition: rig.Stood());
    }
    // A render whose submission fails after its passes recorded commits no temporal sample: the retry takes the same
    // jitter sample the failed attempt took.
    [Fact]
    public void ARetryAfterAFailedSubmissionTakesTheSameSample() {
        using var rig = new TemporalRig(views: 1, temporal: true);

        rig.Produce();
        var frames = rig.HistoryFrames();

        rig.RefuseRenderSubmission();
        Assert.Throws<InvalidOperationException>(testCode: () => rig.Produce());
        rig.Produce();
        Assert.Equal(expected: (frames + 1u), actual: rig.HistoryFrames());
    }
    // A still view whose input changed on a frame whose submission failed renders again rather than standing on an
    // image that was never written.
    [Fact]
    public void AStillViewChangedOnAFailedSubmissionRendersAgain() {
        using var rig = new TemporalRig(views: 1, cadence: true);

        rig.StandConverged();
        rig.Selected.DebugMode = 1;
        rig.RefuseRenderSubmission();
        Assert.Throws<InvalidOperationException>(testCode: () => rig.Produce());
        rig.Produce();
        Assert.False(condition: rig.Stood());
        rig.Produce();
        Assert.True(condition: rig.Stood());
    }
    // A background job whose submission fails throws on its frame alone: the residency gives back the tables whose
    // background service failed and builds new ones, and its view renders and stands converged again.
    [Fact]
    public void AFailedBackgroundSubmissionThrowsOnceAndTheResidencyRendersAgain() {
        using var rig = new TemporalRig(views: 1, cadence: true);
        var lamp = new Puck.SignedDistance.SdfLights();

        rig.StandConverged();
        // A lamp where none stood relights the volume, which runs as background work.
        lamp.Set(index: 0, light: new Puck.SignedDistance.SdfLight(Color: Vector3.One, Direction: new Vector3(x: 2f, y: 1.5f, z: 2f),
            Kind: Puck.SignedDistance.SdfLightKind.Point, Param: 40f, Shadows: false, Weight: Puck.SignedDistance.SdfPhotometry.PositionalWeight(candela: 20000f)));
        lamp.Count = 1;
        rig.SourceFrame = rig.SourceFrame with { Lights = lamp };
        rig.RefuseBackgroundSubmission();

        var tables = rig.Selected.Tables;
        var thrown = 0;

        for (var frame = 0; ((frame < 256) && (thrown == 0)); frame++) {
            try { rig.Produce(); } catch (InvalidOperationException) { thrown++; }
        }
        Assert.Equal(expected: 1, actual: thrown);
        rig.StandConverged();
        Assert.NotSame(expected: tables, actual: rig.Selected.Tables);
    }
}
