using System.Numerics;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// A view that shades in bins records with two on-demand kernels (SdfWorldPasses.BinnedViewsKernels), whose package build
// asks for them only once the residency is ready, after its whole up-front set. On a cold driver the interpreted binned
// shade is one of the largest translations the engine has (22 s on the Steam Machine's RADV), so asked for only then it
// held the first view for as long again after the up-front set (64.8 s to the world drawn, 46.7 s once leased early).
// A residency whose frame waits on its up-front set and will shade in bins leases them meanwhile, so they translate
// beside the set's kernels.
public sealed class SdfBinnedViewsKernelsLawTests : SdfWorldPassesTestBase {
    // The binned shade kernel and its plain counterpart (SdfWorldPasses.BinnedViewsKernels).
    private static readonly string[] BinnedViews = [SdfKernelSet.StemOf(kernel: SdfKernel.ViewsShade), SdfKernelSet.StemOf(kernel: SdfKernel.ViewsShadePlain)];

    [Fact]
    public void AFrameWaitingOnItsUpFrontKernelsTranslatesTheBinnedViewsKernelsBesideThem() {
        var gpu = new UploadModelGpu(clock: VirtualClock.ForDevice());
        // A pool of the law's own, as a host's composition has, so other laws' builds on the process's offline pool never
        // decide when these translate.
        using var jobs = new Puck.Hosting.Jobs.JobPool(workers: new Puck.Hosting.Jobs.JobWorkers(requested: 8));
        var pipelines = SdfTestPipelines.Cache(jobs: jobs, regionCopy: UploadModelGpu.RegionCopyBytecode);
        var frame = SdfTestFrames.Of(program: Programmed(), extent: Extent) with { ShadePrograms = true };
        using var gate = new ManualResetEventSlim(initialState: false);

        // The up-front views kernel translates as a cold driver does, until the law lets it through.
        gpu.ComputePipelineGateName = SdfKernelSet.StemOf(kernel: SdfKernel.Views);
        gpu.ComputePipelineGate = gate;
        // Held for as long as the law runs, however loaded the machine: the law opens it, and TestLiveness bounds it.
        gpu.ComputePipelineGateTimeout = Timeout.InfiniteTimeSpan;
        try {
            using var view = new SdfTestView(device: gpu, extent: Extent, hostsOnDirectX: false, pipelines: pipelines,
                residency: new SdfWorldResidency(frameSource: new CapturingFrameSource(capture: () => frame), height: Extent,
                    kernels: SdfTestPipelines.Kernels(), name: SdfTestView.Instance, pipelines: pipelines, width: Extent));
            var context = SdfTestFrames.Context(device: gpu, extent: Extent);

            view.Residency.Until(step: () => {
                _ = view.Produce(context: in context);

                return BinnedViews.All(predicate: gpu.CreatedPipelineNames.Contains);
            }, reason: () => $"created: [{string.Join(separator: ", ", values: gpu.CreatedPipelineNames.Order())}]; {view.NotReadyReason}");
            // Built while the views kernel is still held: the frame still waits on it, so the residency is not ready yet.
            Assert.DoesNotContain(collection: gpu.CreatedPipelineNames, expected: SdfKernelSet.StemOf(kernel: SdfKernel.Views));
            Assert.False(condition: view.Residency.IsReady);
        } finally {
            gate.Set();
        }
    }

    // A sphere whose one material shades through an authored program, so the residency shades in bins.
    private static SdfProgram Programmed() {
        var shade = SdfShadeProgram.Compile(definition: new("wrap", [], [new(Phase: SdfShadePhase.Surface, Name: "wrap",
            Value: new("constant", Bits: [BitConverter.SingleToUInt32Bits(value: 0.5f)]))]));

        return SdfProgram.Of(SdfFieldGraph.Admit(emission: new SdfFieldEmission(Instructions: SdfTestFrames.UnitSphere().Instructions), appearance: new SdfAppearance([new(Vector3.One, Shade: shade)])));
    }
}
