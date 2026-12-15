using Puck.Abstractions.Counting;
using Puck.Hosting;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// Laws for the views a world renders beside its own: a declared extent past the display keeps its aspect, a camera reads
/// only the views a screen shows (so its previous-frame reads, and the leases the runtime acquires for them each refresh,
/// scale with the views shown rather than with every view), and a presentation that sets its views as they were allocates
/// nothing and publishes nothing, a seat-relative camera's registration name included.
/// </summary>
public sealed class WorldViewInstancesLawTests {
    private static WorldView View(string name, WorldViewDemand demand, bool filmsWorld = true) => new(
        Demand: demand,
        FilmsWorld: filmsWorld,
        Height: 0.25,
        Name: name,
        Refresh: RenderGraphRefresh.EveryFrame,
        Width: 0.25
    );

    [Fact]
    public void ADeclaredExtentPastTheDisplayKeepsItsAspect() {
        var (width, height) = WorldViewInstances.Fit(
            displayHeight: 720,
            displayWidth: 1280,
            height: 256,
            width: 2048
        );

        // Scaled by one factor: the full display width, and the height that keeps 8:1.
        Assert.Equal(
            actual: (width, (height * 720.0)),
            expected: (1.0, 160.0)
        );
        Assert.Equal(
            actual: WorldViewInstances.Fit(
                displayHeight: 720,
                displayWidth: 1280,
                height: 72,
                width: 128
            ),
            expected: ((128.0 / 1280.0), (72.0 / 720.0))
        );
    }
    [Fact]
    public void CameraAndSessionInstancesRetainTheirAuthoredPixels() {
        var views = WorldViewInstances.Of(views: [
            View(name: "camera", demand: WorldViewDemand.Screen) with { OutputExtent = new RenderGraphPixelExtent(Height: 256, Width: 2048) },
            View(demand: WorldViewDemand.Screen, filmsWorld: false, name: "session") with { OutputExtent = new RenderGraphPixelExtent(Height: 144, Width: 160) },
        ]);

        Assert.Equal(expected: views.Views.Select(selector: static view => view.OutputExtent),
            actual: views.Instances(sources: []).Select(selector: static instance => instance.OutputExtent));
    }
    [Fact]
    public void ACameraReadsOnlyTheViewsAScreenShows() {
        const int Cameras = 6;
        var views = WorldViewInstances.Of(views: [
            View(name: "shown", demand: WorldViewDemand.Screen | WorldViewDemand.Root),
            .. Enumerable.Range(count: (Cameras - 1), start: 0).Select(selector: static index => View(
                demand: WorldViewDemand.Root,
                name: $"hud{index}"
            )),
        ]);
        var instances = views.Instances(sources: []);
        var previousFrameReads = instances.Sum(selector: static instance => instance.Reads.Count(predicate: static read => read.PreviousFrame));

        // One view a screen shows: each camera reads it once, so the reads grow with the cameras, never with their square.
        Assert.Equal(
            actual: previousFrameReads,
            expected: Cameras
        );
        Assert.All(
            action: static instance => Assert.Equal(
                actual: instance.Reads.Single().Producer,
                expected: "shown"
            ),
            collection: instances
        );
    }
    [Fact]
    public void EightSleepingHomeSkiesKeepTheirRegistrationsAndReleaseChangedReads() {
        var set = new WorldViewSet();
        var feeds = Enumerable.Range(0, 8).Select(i => View($"session${i}", WorldViewDemand.Screen, false)).ToArray();
        var layers = feeds.Select(feed => View($"{feed.Name}$sky$moon", WorldViewDemand.Sky | WorldViewDemand.SkySeen, false)
            with { SkyConsumer = feed.Name }).ToArray();

        void Step(bool filmed) {
            set.Begin();
            for (var i = 0; i < feeds.Length; i++) {
                set.Set(feeds[i]);
                set.SetSky(layers[i], filmed);
            }
            _ = set.TryPublish(out _);
        }
        Step(true);
        var active = set.Instances;
        Step(false);
        var asleep = set.Instances;
        Assert.Equal(16, asleep.Views.Count);
        Assert.Equal(8, asleep.Views.Count(view => view.Demand == WorldViewDemand.Sky));
        Assert.Equal(8, active.Views.Count(view => view.Demand.HasFlag(WorldViewDemand.SkySeen)));
        Assert.Equal(0L, AllocationWindow.Least(window: () => {
            for (var i = 0; i < 32; i++) { Step(true); Step(false); }
        }));
        Assert.Same(asleep, set.Instances);
        Step(true);
        Assert.Same(active, set.Instances);
        layers[0] = layers[0] with { PreviousReads = ["replacement"] };
        Step(false);
        Assert.NotSame(asleep, set.Instances);
        Step(true);
        Assert.NotSame(active, set.Instances);
        set.Begin();
        Assert.True(set.TryPublish(out var empty));
        Assert.Empty(empty.Views);
    }

    [Fact]
    public void ASteadyFrameOfViewsAllocatesNothingAndPublishesNothing() {
        var set = new WorldViewSet();
        var names = new WorldViewRegistrationNames();
        var shown = View(name: "shown", demand: WorldViewDemand.Screen);
        var session = View(demand: WorldViewDemand.Screen, filmsWorld: false, name: "session$0");
        var hud = View(name: "hud", demand: WorldViewDemand.Root);
        // A camera riding the seat, whose view a probe polls every frame under its seat view name.
        var chase = new WorldCamera(
            Anchor: new WorldAnchor.Seat(),
            Name: "chase",
            RenderHeight: 72U,
            RenderWidth: 128U,
            Rig: new WorldCameraProgram(
                Name: "chase-rig",
                Operations: [],
                Version: WorldCameraProgram.CurrentVersion
            )
        );

        bool Frame() {
            set.Begin();
            set.Set(view: in session);
            set.Set(view: in shown);
            set.Set(view: in hud);
            set.Set(view: View(demand: WorldViewDemand.Root, name: names.Of(camera: chase, seat: 1)));

            return set.TryPublish(instances: out _);
        }

        Assert.True(condition: Frame());
        // Cameras before sessions, each group by name.
        Assert.Equal(
            actual: set.Instances.Views.Select(selector: static view => view.Name),
            expected: [WorldSeatAnchors.RegistrationName(camera: chase, seat: 1), "hud", "shown", "session$0"]
        );
        Assert.False(condition: Frame());
        Assert.Equal(
            actual: AllocationWindow.Least(window: () => _ = Frame()),
            expected: 0L
        );

        // A changed demand and a view the frame no longer sets are each published.
        hud = View(name: "hud", demand: WorldViewDemand.Root | WorldViewDemand.Screen);
        Assert.True(condition: Frame());
        set.Begin();
        set.Set(view: in shown);
        Assert.True(condition: set.TryPublish(instances: out var published));
        Assert.Equal(
            actual: published.Views.Single().Name,
            expected: "shown"
        );
    }
}
