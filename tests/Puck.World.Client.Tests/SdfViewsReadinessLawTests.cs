using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a residency waits on its one views kernel. While the driver holds that kernel's creation the
/// residency keeps producing without being ready, its reason names the kernel, and a readiness wait started then stays
/// pending; once the kernel is built the residency is ready, the wait completes and the captured program is live, even if
/// the film gate has captured nothing since. The fake driver holds the views kernel's creation until the law releases it.
/// </summary>
public sealed class SdfViewsReadinessLawTests {
    private const uint Extent = 32;

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AResidencyWaitsOnItsViewsKernelWhetherOrNotItKeepsFilming(bool keepsFilming) {
        using var gate = new ManualResetEventSlim(initialState: false);
        var gpu = new FakeGpuDevice() {
            BeforeComputePipeline = description => {
                if (description.Name is "sdf-world-views") {
                    gate.Wait();
                }
            },
        };
        var source = new FixedFrameSource(frame: Frame(program: SdfTestFrames.UnitSphere()));
        var films = true;

        using var residency = new SdfWorldResidency(
            film: _ => films,
            frameSource: source,
            height: Extent,
            kernels: SdfTestPipelines.Kernels(),
            name: "world",
            pipelines: SdfTestPipelines.Cache(),
            width: Extent
        );
        // Disposed before the residency, so a failing assertion releases the held build instead of leaving the
        // residency's disposal waiting on it.
        using var opener = new GateOpener(gate: gate);
        var context = SdfTestFrames.Context(device: gpu, extent: Extent);

        TestLiveness.Until(
            reason: () => residency.NotReadyReason,
            step: () => {
                _ = residency.Produce(context: in context);
                films = keepsFilming;

                return (residency.NotReadyReason?.Contains(value: "'sdf-world-views'", comparisonType: StringComparison.Ordinal) ?? false);
            }
        );
        for (var frame = 0; (frame < 4); frame++) {
            _ = residency.Produce(context: in context);
            Assert.False(condition: residency.IsReady);
        }
        Assert.Contains(actualString: residency.NotReadyReason, expectedSubstring: "'sdf-world-views'");
        using var cancellation = new CancellationTokenSource();
        var ready = residency.WaitReadyAsync(cancellationToken: cancellation.Token);

        Assert.False(condition: ready.IsCompleted);

        // Released, the views kernel builds and the captured program becomes live, including when the film gate has stayed
        // closed since the first capture.
        gate.Set();
        TestLiveness.Until(
            reason: () => residency.NotReadyReason,
            step: () => {
                _ = residency.Produce(context: in context);

                return residency.IsReady;
            },
            wait: residency.WaitPipelineBuilds
        );
        TestLiveness.Until(step: () => ready.IsCompleted);
        Assert.True(condition: ready.IsCompletedSuccessfully);
        Assert.Same(
            actual: residency.Frame!.Program,
            expected: source.Frame.Program
        );
        Assert.Equal(actual: residency.CopyLiveProgramWords(), expected: source.Frame.Program.CopyWords());
    }

    private static SdfFrame Frame(SdfProgram program) => SdfTestFrames.Of(program: program, extent: Extent);

    private sealed class GateOpener(ManualResetEventSlim gate) : IDisposable {
        public void Dispose() => gate.Set();
    }
}
