using Puck.Abstractions.Counting;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfPassResidencyLawTests {
    [Fact]
    public void AHomeSessionWaitsForItsOwnCameraBeforeBuildingOrResuming() {
        const string Session = "session$98$88";
        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(gpu);
        var pipelines = SdfTestPipelines.Cache();
        var image = Frame();
        var source = new WaitingFrameSource(image with { Views = [image.Views[0], image.Views[0]] });
        using var home = new SdfWorldResidency(frameSource: source, height: Extent, width: Extent,
            name: "home", kernels: SdfTestPipelines.Kernels(), pipelines: pipelines);
        SdfWorldView? filmed = null;
        var passes = new SdfWorldPasses(resolve: _ => filmed);
        var packages = new RenderGraphPackageRecorders(regionCopy: pipelines.RegionCopy);
        packages.Register(RenderGraphPackageCatalog.SdfWorld, passes);
        Assert.True(RenderGraphInstanceSet.TryCreate(instances: [
            new RenderGraphInstance(Name: Session, ExternalPackage: RenderGraphPackageCatalog.SdfWorld,
                Passes: SdfWorldPackage.Fragment.Passes.Count, Reads: [], Refresh: RenderGraphRefresh.EveryFrame),
        ], refusal: out var setError, set: out var set), setError?.Message);
        Assert.True(RenderGraphRuntime.TryCreate(deviceContext: gpu, graphs: new RenderGraphRuntimeGraph?[1],
            hostsOnDirectX: false, packages: packages, pipelines: pipelines.Pipelines, root: Session,
            refusal: out var error, runtime: out var runtime, set: set), error?.Message);
        using var owned = runtime;
        var context = ContextOf(gpu);
        var route = new DeliverySpanSource();
        owned.SetRoute(0, DeliveryLabel.Of(route.Span));
        var empty = false;
        var request = new RenderGraphFrame(DisplayHeight: (int)Extent, DisplayWidth: (int)Extent, DisplayHertz: 60,
            Footprints: [], Index: 0, Roots: [new RenderGraphRoot(Height: 1, Instance: Session, Width: 1)]);

        void Produce() {
            request = request with { Index = request.Index + 1 };
            empty = owned.ProduceFrame(context: in context, frame: in request).IsEmpty;
        }
        void AwaitView() => home.Until(step: () => {
            Produce();
            return owned.Render.IsRendered && passes.HasRenderedResolvedView(Session);
        }, reason: () => home.NotReadyReason ?? owned.Render.Reason);

        for (var pass = 0; pass < 6; pass++) { Produce(); }
        Assert.True(owned.HasReader(Session));
        Assert.True(empty);
        Assert.Equal(FrameCompletion.NotYetRenderable, owned.Render.Completion);
        Assert.Null(passes.ViewOf(Session));
        Assert.False(owned.Node(instance: 0).IsBuildingCandidate);
        Assert.Equal(0, source.Captures);
        Assert.Equal(0L, AllocationWindow.Least(window: Produce));

        filmed = new SdfWorldView(home, 1);
        AwaitView();
        Assert.False(empty);
        Assert.Equal(1, passes.ViewOf(Session)?.View);
        var generation = owned.Node(0).Generation.Current;
        filmed = null;
        owned.SetRoute(0, DeliveryLabel.Of(route.Advance()));
        Produce();
        Assert.True(empty);
        Assert.Equal(generation + 1, owned.Node(0).Generation.Current);
        Assert.Equal(FrameCompletion.NotYetRenderable, owned.Render.Completion);
        Assert.False(passes.HasRenderedResolvedView(Session));
        Assert.Null(passes.ViewOf(Session));

        filmed = new SdfWorldView(home, 1);
        AwaitView();
        Assert.False(empty);
        Assert.Equal(1, passes.ViewOf(Session)?.View);
    }
}
