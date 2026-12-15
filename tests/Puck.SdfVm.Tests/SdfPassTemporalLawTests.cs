using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfPassTemporalLawTests : SdfWorldPassesTestBase {
    [Theory]
    [InlineData(1f, 8u)]
    [InlineData(0.75f, 14u)]
    public void DiagnosticsReadTheInstalledTemporalCycle(float scale, uint period) {
        using var rig = new TemporalRig(views: 1, temporal: true, renderScale: scale);
        Assert.Null(rig.Passes.TemporalStatus("unknown"));
        var live = rig.Passes.TemporalStatus("world");
        Assert.True(live.HasValue);
        Assert.Equal(period, live.Value.Period);
        // The rig warms through a completed render. Its constants describe the history
        // entering that render, and the installed cycle includes that render's contribution.
        Assert.Equal(rig.HistoryFrames() + 1u, live.Value.Frames);
        Assert.Equal(live, rig.Passes.TemporalStatus("world"));
        rig.Produce();
        Assert.Equal(live.Value.Frames + 1u, rig.Passes.TemporalStatus("world")?.Frames);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CompactDeviceTargets")]
    private static extern bool Compact(SdfResidencySelector selector);

    [Theory]
    [InlineData(1f, 8u)]
    [InlineData(0.75f, 14u)]
    [InlineData(0.5f, 32u)]
    [InlineData(0.25f, 128u)]
    public void JitterAndThePassBlocksMovingWeightUseTheLiveGrid(float scale, uint period) {
        Assert.Equal(period, SdfWorldPackage.TemporalPeriod(scale));
        using var rig = new TemporalRig(views: 1, temporal: true, renderScale: scale);
        var seen = new HashSet<Vector2>();
        var first = rig.Jitter();
        for (var i = 0; i < period; i++) {
            Assert.Equal(period, rig.Period());
            Assert.Equal(SdfTemporalHistory.Sample(rig.HistoryFrames(), period), rig.Jitter());
            Assert.True(seen.Add(rig.Jitter()));
            rig.Produce();
        }
        Assert.Equal(first, rig.Jitter());
        Assert.Contains(Vector2.Zero, seen);
    }

    [Theory]
    [InlineData(4608, 6u, 449u, SdfKernel.ResolveCompact)]
    [InlineData(8192, 10u, 833u, SdfKernel.Resolve)]
    public void TheDeviceBudgetChoosesMatchingOpaqueAndGlassStorageAndBytecode(int limit, uint words, uint slot, SdfKernel kernel) {
        var account = SdfTestMemory.Account();
        account.SetBudget(PhysicalMemory.Device, (long)limit << 20);
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device);
        var fragment = SdfWorldPackage.WithGlass(Compact(selector)
            ? SdfWorldPackage.CompactTemporalFragment : SdfWorldPackage.TemporalFragment);
        var history = fragment.Resources.Single(resource => resource.Name == SdfWorldPackage.Parts.HistoryWindow).Count!.Single();
        var glass = fragment.Resources.Single(resource => resource.Name == SdfWorldPackage.Parts.GlassWindow).Count!;
        Assert.Equal(words, history.Elements);
        Assert.Equal(slot, glass[1].Elements);
        Assert.Equal(kernel, SdfKernelSet.ResolveOf(history.Elements));
        Assert.True(SdfWorldPipelines.AcquiredOnDemand(kernel));
        Assert.Equal(14u, SdfWorldPackage.TemporalPeriod(0.75));
    }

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

    // A view that asks for temporal reconstruction runs the temporal fragment even at native scale: a resolve after views,
    // the sky and the composite after it, and history the next frame reads: an image and a surface at the output extent, and
    // the probe lookup's gathers at the render extent's tiles.
    [Fact]
    public void ATemporalViewRunsTheTemporalFragmentWithHistoryAtItsOutput() {
        using var rig = new TemporalRig(views: 1, temporal: true);

        // The temporal fragment with its composite's output-tile survey and its display stage; no view draws shadows, which
        // are its world's.
        Assert.Equal(
            actual: rig.Passes.FragmentOf(instance: "world")!.Passes.Select(selector: static pass => pass.Name),
            expected: SdfWorldPackage.WithDisplay(fragment: SdfWorldPackage.WithCompositeTiles(fragment: SdfWorldPackage.TemporalFragment), quality: BloomQuality.Off).Passes.Select(selector: static pass => pass.Name)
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
            for (var sample = 0U; (sample < SdfWorldPackage.TemporalPeriod(grid)); sample++) {
                rig.Produce();
                Assert.False(condition: rig.Stood(), userMessage: $"grid {grid}, sample {sample}");
                if (sample == 0U) {
                    first = rig.HistoryFrames();
                    Assert.True(condition: (first >= SdfWorldPackage.NativeTemporalPeriod), userMessage: $"grid {grid}: the history restarted at {first}");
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
            for (var sample = 0U; (sample < SdfWorldPackage.TemporalPeriod(scale)); sample++) {
                rig.Produce();
                Assert.False(condition: rig.Stood(), userMessage: $"scale {scale}, sample {sample}");
            }
            rig.Produce();
            Assert.True(condition: rig.Stood());
        }
    }
}
