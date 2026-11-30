using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldPassesLawTests {
    private const string Feed = "test.feed";

    [InlineData(false, 1f)]
    [InlineData(true, 1f)]
    [InlineData(true, 0.5f)]
    [Theory]
    public void ShadowPassesKeepHistoryInTheCameraSampleGrid(bool temporal, float renderScale) {
        using var rig = new TemporalRig(views: 1, temporal: temporal, renderScale: renderScale);

        if (!temporal) { rig.Selected.DebugMode = DebugViewModes.Motion; }
        rig.Produce();
        rig.Produce();
        Assert.True(condition: rig.PreviousValid());
        Assert.Equal(expected: new Vector2(Extent * renderScale), actual: rig.PreviousExtent());
        rig.ShadowsEnabled = false;
        rig.Produce();
        rig.Produce();
        Assert.True(condition: rig.PreviousValid());
        Assert.Equal(expected: new Vector2(Extent * renderScale), actual: rig.PreviousExtent());
    }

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
    // A view that asks for temporal reconstruction runs the temporal fragment even at native scale: a resolve after views,
    // the sky and the composite after it, and history the next frame reads: an image and a surface at the output extent, and
    // the probe lookup's gathers at the render extent's tiles.
    [Fact]
    public void ATemporalViewRunsTheTemporalFragmentWithHistoryAtItsOutput() {
        using var rig = new TemporalRig(views: 1, temporal: true);

        // The temporal fragment with its display stage; no view draws shadows, which are its world's.
        Assert.Equal(
            actual: rig.Passes.FragmentOf(instance: "world")!.Passes.Select(selector: static pass => pass.Name),
            expected: SdfWorldPackage.WithDisplay(fragment: SdfWorldPackage.TemporalFragment, quality: BloomQuality.Off).Passes.Select(selector: static pass => pass.Name)
        );
        var plan = rig.World.Plan!;

        var resolve = plan.Passes.Single(predicate: static pass => pass.Name.EndsWith(comparisonType: StringComparison.Ordinal, value: $"${SdfWorldPackage.Resolve}"));

        Assert.EndsWith(expectedEndString: $"${SdfWorldPackage.Parts.Composite}", actualString: plan.Passes[^2].Name);
        Assert.EndsWith(expectedEndString: $"${SdfWorldPackage.Display}", actualString: plan.Passes[^1].Name);
        var history = plan.Storages.Where(predicate: static storage => storage.Declaration.History).Select(selector: static storage => storage.Name).Order(comparer: StringComparer.Ordinal);

        Assert.Equal(actual: history, expected: [$"{RenderGraphPackageCatalog.SdfWorld}${SdfWorldPackage.Parts.HistoryColor}", $"{RenderGraphPackageCatalog.SdfWorld}${SdfWorldPackage.Parts.HistorySurface}", $"{RenderGraphPackageCatalog.SdfWorld}${SdfWorldPackage.Parts.ProbeHistory}"]);
        Assert.Contains(collection: resolve.Accesses, filter: static access => access.PreviousFrame);
        Assert.True(condition: rig.Temporal());
        // Every render advances the sequence with no capture converging.
        var frames = rig.HistoryFrames();

        rig.Produce();
        Assert.Equal(expected: (frames + 1u), actual: rig.HistoryFrames());
        // The sample is the sequence's at the frame count, which is the pixel center once a period (the frames the rig's
        // readiness loop took decide which); the next frame's differs from it.
        Assert.Equal(expected: SdfTemporalHistory.Sample(index: rig.HistoryFrames()), actual: rig.Jitter());
        rig.Produce();
        Assert.NotEqual(expected: SdfTemporalHistory.Sample(index: (frames + 1u)), actual: rig.Jitter());
    }
    // Under cadence a still temporal view whose history restarted renders until it converges (SdfWorldPackage.ConvergedRenders),
    // the first at the pixel center with no history, and then stands converged, whatever sample would come next.
    [Fact]
    public void AStillTemporalViewRendersUntilItConvergesAndThenStands() {
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: true);

        rig.StandConverged();
        // A debug view resets the epoch twice: on, then off again.
        rig.Selected.DebugMode = 1;
        rig.Produce();
        rig.Selected.DebugMode = 0;
        for (var sample = 0U; (sample < SdfWorldPackage.ConvergedRenders); sample++) {
            rig.Produce();
            Assert.False(condition: rig.Stood(), userMessage: $"sample {sample}");
            Assert.Equal(expected: sample, actual: rig.HistoryFrames());
            Assert.Equal(expected: SdfTemporalHistory.Sample(index: sample), actual: rig.Jitter());
        }
        for (var frame = 0; (frame < 3); frame++) {
            rig.Produce();
            Assert.True(condition: rig.Stood(), userMessage: $"frame {frame} after the period");
        }
    }
    [Fact]
    public void AGridMoveSettlesForOnePeriodWithoutDiscardingHistoryOrRebuilding() {
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: true, renderScale: 0.75f);

        rig.StandConverged();
        var revision = rig.World.WorkRevision;

        foreach (var grid in new[] { 0.5f, 0.625f }) {
            // The last block before the move may be a resolve's (the count before its sample completed) or a later
            // composite-only frame's (the count after), so the move's own first block is the reference: the history
            // continues from a converged period rather than restarting at zero, one sample a frame.
            var first = 0U;

            rig.RenderGrid = grid;
            for (var sample = 0U; (sample < SdfWorldPackage.TemporalPeriod); sample++) {
                rig.Produce();
                Assert.False(condition: rig.Stood(), userMessage: $"grid {grid}, sample {sample}");
                if (sample == 0U) {
                    first = rig.HistoryFrames();
                    Assert.True(condition: (first >= SdfWorldPackage.TemporalPeriod), userMessage: $"grid {grid}: the history restarted at {first}");
                }
                Assert.Equal(expected: (first + sample), actual: rig.HistoryFrames());
                Assert.True(condition: rig.PreviousValid());
                Assert.Equal(expected: revision, actual: rig.World.WorkRevision);
            }
            // The node records the quantized grid with each submission it renders, as its completed work names them.
            var completed = new GpuWorkSample();
            var node = rig.Runtime.Node(instance: 0);

            Assert.True(condition: node.TryReadCompleted(sample: completed));
            Assert.True(condition: node.TryGetRenderGrid(grid: out var recorded, submission: completed.Submission));
            Assert.Equal(expected: RenderGraphExtent.Quantize(fraction: grid), actual: recorded);
            rig.Produce();
            Assert.True(condition: rig.Stood());
            // A different requested fraction in the same quantized grid needs no new samples.
            rig.RenderGrid = (grid - 0.001f);
            rig.Produce();
            Assert.True(condition: rig.Stood());
        }
    }
    [Fact]
    public void TheCompletionSummaryNamesEveryRenderNotOnlyTheNewest() {
        using var rig = new TemporalRig(views: 1, renderScale: 0.75f);
        var node = rig.Runtime.Node(instance: 0);
        var completed = new GpuWorkSample();

        rig.RenderGrid = 0.625f;
        for (var frame = 0; (frame < 4); frame++) {
            rig.Produce();
        }
        _ = node.TakeCompletions();

        // A render at 0.5 and then renders at 0.625 complete between two reads: the newest completed submission names
        // 0.625, but the summary spans both grids and names none.
        rig.RenderGrid = 0.5f;
        rig.Produce();
        rig.RenderGrid = 0.625f;
        for (var frame = 0; (frame < 3); frame++) {
            rig.Produce();
        }
        var mixed = node.TakeCompletions();

        Assert.True(condition: node.TryReadCompleted(sample: completed));
        Assert.True(condition: node.TryGetRenderGrid(grid: out var newest, submission: completed.Submission));
        Assert.Equal(actual: newest, expected: 0.625d);
        Assert.True(condition: (mixed.Renders >= 2), userMessage: $"{mixed.Renders} renders");
        Assert.Equal(expected: 0d, actual: mixed.Grid);

        // Renders at one grid since the read name it, and a read with nothing new names nothing.
        for (var frame = 0; (frame < 4); frame++) {
            rig.Produce();
        }
        var uniform = node.TakeCompletions();

        Assert.True(condition: (uniform.Renders > 0));
        Assert.Equal(expected: 0.625d, actual: uniform.Grid);
        Assert.Equal(expected: default, actual: node.TakeCompletions());
    }
    [InlineData(16u)]
    [InlineData(128u)]
    [Theory]
    public void AResizeAllocatesTheHistorySurfaceAtTheNewOutputExtent(uint extent) {
        using var rig = new TemporalRig(views: 1, temporal: true);

        Assert.Equal(expected: (((SdfWorldPackage.HistorySurfaceWords * sizeof(uint)) * Extent) * Extent), actual: rig.HistorySurfaceBytes());
        // The three shadow cascades hold 252 MB a view whatever its extent, so the replacement's peak needs the budget of a
        // device that reports its memory rather than the unreported-device fallback.
        rig.MemoryProfile = new GpuMemoryProfile(CoherentUnifiedMemory: false, DeviceLocalBytes: (8UL << 30), HostVisibleDeviceLocalBytes: 0UL, LargestDeviceLocalHeapBytes: (8UL << 30), UnifiedMemory: false);
        rig.OutputExtent = extent;
        TestLiveness.Until(step: () => {
            rig.Produce();
            return ((rig.World.Extent == (extent, extent)) && !rig.World.IsBuildingCandidate);
        }, reason: () => rig.World.LastSwapError?.Message);
        Assert.Equal(expected: (((SdfWorldPackage.HistorySurfaceWords * sizeof(uint)) * extent) * extent), actual: rig.HistorySurfaceBytes());
    }
    [Fact]
    public void ARenderGridDipRendersAFullPeriodBeforeStandingAgain() {
        using var rig = new TemporalRig(views: 1, cadence: true, temporal: true, renderScale: 0.5f);

        rig.StandConverged();
        foreach (var scale in new[] { 0.25f, 0.5f }) {
            rig.ResolvedScale = scale;
            for (var sample = 0U; (sample < SdfWorldPackage.TemporalPeriod); sample++) {
                rig.Produce();
                Assert.False(condition: rig.Stood(), userMessage: $"scale {scale}, sample {sample}");
            }
            rig.Produce();
            Assert.True(condition: rig.Stood());
        }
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

    // One sdf.world instance, "world", over a frame on the upload model, optionally reading a feed that hands out a
    // tainted image until it fills. Construction produces until the view has rendered its installed graph.
    private sealed class TemporalRig : IDisposable {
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
            reason: () => $"The irradiance volume's lighting never settled within {SettleFrames} frames: {Selected.MeshIrradiance.Describe()}");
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
                reason: () => $"The view never stood {SdfWorldPackage.ConvergedRenders} frames in a row within {StandFrames} frames: {Selected.MeshIrradiance.Describe()}");
        }
        private const int StandFrames = 4096;
        // Whether the latest frame let the view's previous output stand.
        public bool Stood() => (World.FrameCounter == m_rendered);
        // Refuses the next frame's render submission, after its passes recorded: the residency's table upload is the
        // frame's first fenced submission and the view's node submits second.
        public void RefuseRenderSubmission() => m_gpu.FencedSubmissionsBeforeRefusal = 1;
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
