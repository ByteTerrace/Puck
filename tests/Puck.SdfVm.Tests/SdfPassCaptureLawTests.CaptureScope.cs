using Puck.Abstractions.Presentation;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassCaptureLawTests : SdfWorldPassesTestBase {
    [Fact]
    public void CapturingOneResidencyDoesNotFreezeAnUnrelatedHeldOrLaterResolvedSource() {
        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(gpu);
        var pipelines = SdfTestPipelines.Cache();
        var source = Frame();
        var ownCaptures = 0;
        var unrelatedCaptures = 0;
        var laterCaptures = 0;
        using var own = new SdfWorldResidency(pipelines, new CapturingFrameSource(capture: () => { ownCaptures++; return source; }),
            SdfTestPipelines.Kernels(), "own", Extent, Extent);
        using var unrelated = new SdfWorldResidency(pipelines, new CapturingFrameSource(capture: () => { unrelatedCaptures++; return source; }),
            SdfTestPipelines.Kernels(), "unrelated", Extent, Extent);
        using var later = new SdfWorldResidency(pipelines, new CapturingFrameSource(capture: () => { laterCaptures++; return source; }),
            SdfTestPipelines.Kernels(), "later", Extent, Extent);
        var views = new SdfWorldPasses(name => new SdfWorldView(Residency: name switch { "own" => own, "later" => later, _ => unrelated }, View: 0));
        var context = ContextOf(gpu: gpu);

        _ = views.ViewOf(instance: "own");
        _ = views.ViewOf(instance: "unrelated");
        own.ProduceFirstFrame(context: context);
        unrelated.ProduceFirstFrame(context: context);
        views.BeginConvergence(instance: "own", convergence: new RenderGraphConvergence(request: new FrameCaptureRequest("unused-scoped-capture.png")));
        views.BeginFrame(context: context);
        _ = views.ViewOf(instance: "later");
        later.ProduceFirstFrame(context: context);
        var ownBefore = ownCaptures;
        var unrelatedBefore = unrelatedCaptures;
        var laterBefore = laterCaptures;

        // Each frame reads all three views; only the converging one holds its frame.
        for (var frame = 0; (frame < 3); frame++) {
            views.BeginFrame(context: context);
            foreach (var instance in (string[])["own", "unrelated", "later"]) { views.PrepareRead(context: context, instance: instance); }
        }
        Assert.Equal(actual: ownCaptures, expected: ownBefore);
        Assert.Equal(actual: unrelatedCaptures, expected: (unrelatedBefore + 3));
        Assert.Equal(actual: laterCaptures, expected: (laterBefore + 3));
    }
}
