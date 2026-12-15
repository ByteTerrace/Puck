using System.Runtime.CompilerServices;
using Puck.Abstractions.Counting;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.Testing;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Presentation.Tests;

public sealed partial class WorldViewPaneMappingLawTests {
    // Advance the package's resolution stamp without a device capture. The host and scheduler
    // still perform their complete frame, through the package's normal ViewOf resolver.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_frame")]
    private static extern ref long PackageFrame(SdfWorldPasses passes);

    [Fact]
    public void SettledFramesAllocateNothingAsRegisteredViewsSleepAndSkySightChanges() {
        using var residency = new SdfWorldResidency(frameSource: new UnusedFrameSource(), height: 4,
            kernels: SdfTestPipelines.Kernels(), name: "boot", pipelines: SdfTestPipelines.Cache(), width: 4);
        var filmed = false;
        var passes = new SdfWorldPasses(resolve: name => name.StartsWith("home.", StringComparison.Ordinal)
            ? (filmed ? new SdfWorldView(residency, 1) : null)
            : new SdfWorldView(residency, 0));
        using var environment = new SdfSkyEnvironmentPasses(passes);
        var screens = new WorldScreenMappingSet(world: WorldDefinitionLoader.BootInstanceName);
        var views = new List<WorldView>();
        for (var i = 0; i < 12; i++) {
            views.Add(new($"home.{i}", false, WorldViewDemand.Screen, 0.25, 0.25, RenderGraphRefresh.EveryFrame));
        }
        views.Add(new("sky.layer", false, WorldViewDemand.Sky, 0.25, 0.25, RenderGraphRefresh.EveryFrame));
        var hidden = WorldViewInstances.Of(views);
        views[^1] = views[^1] with { Demand = WorldViewDemand.Sky | WorldViewDemand.SkySeen };
        var seen = WorldViewInstances.Of(views);
        m_host.ViewScenes = new SightScenes(Elsewhere: false, Shared: residency);
        m_host.Pickers = passes;
        m_host.Environment = environment;
        m_host.Screens = screens;
        m_views.Add(new SdfViewSnapshot(Camera: Camera(0f), Region: Left));

        void Step(bool show) {
            filmed = show;
            PackageFrame(passes)++;
            screens.ReconcileViews(show ? seen : hidden);
            Frame(pane: TopLeft);
        }
        for (var i = 0; i < 8; i++) { Step(false); Step(true); }
        Assert.Contains(m_host.Footprints, static footprint => footprint.Producer == "sky.layer");
        Step(false);
        Assert.DoesNotContain(m_host.Footprints, static footprint => footprint.Producer == "sky.layer");
        Assert.Null(passes.ViewOf("home.0"));
        var set = m_instances.Instances;
        var changes = m_instances.Reconfigurations;
        Assert.Equal(0L, AllocationWindow.Least(window: () => {
            for (var i = 0; i < 32; i++) { Step(false); Step(true); }
        }));
        Assert.Equal(changes, m_instances.Reconfigurations);
        Assert.Same(set, m_instances.Instances);
    }
}
