using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;
using static Puck.World.Tests.WorldScreenBinderLawTests;

namespace Puck.World.Tests;

[Collection(AllocationCollection.Name)]
public sealed class SettledPresentationCopyLawTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectCopiesStandingAndRunningMachinesWithoutAllocating(bool cabinet) {
        using var scene = new BinderScene(options: new BinderOptions(Cabinet: cabinet));
        var rows = new WorldPresentationCopy.ObservationScratch();
        var devices = new List<KeyValuePair<string, WorldMachinePresentation>>();
        var sessions = scene.Feed.Observations;
        var initial = sessions;
        var held = scene.Feed.Machines.Of(WorldInstanceHost.BootInstanceName)!.Value;
        void Copy() {
            scene.Machines.Advance(BinderScene.Step, ReadOnlyMemory<ScreenPadSnapshot>.Empty);
            sessions = WorldPresentationCopy.Observations(scene.Host, sessions, rows);
            scene.Feed.Publish(scene.Feed.Tick, WorldPresentationCopy.Machines(scene.Host, devices), sessions, scene.Feed.Diagnostics);
        }

        for (var frame = 0; frame < 16; frame++) { Copy(); }
        Assert.NotEmpty(sessions.Screens);
        Assert.True(scene.Feed.Machines.Count > 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 64; frame++) { Copy(); }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Same(initial, sessions);
        var latest = scene.Feed.Machines.Of(WorldInstanceHost.BootInstanceName)!.Value;
        Assert.Equal(held.Clock + (cabinet ? 80UL * BinderScene.Step : 0UL), latest.Clock);
        Assert.Same(held.VideoOutput("cabinet", "video"), latest.VideoOutput("cabinet", "video"));
    }

    [Fact]
    public void ARunningMachinesClockMovesWithoutChangingAnEarlierFrame() {
        using var scene = new BinderScene(options: new BinderOptions(Cabinet: true));
        var held = scene.Machines.CapturePresentation();
        Assert.NotNull(held.VideoOutput("cabinet", "video"));
        var before = held.Clock;
        scene.Machines.Advance(BinderScene.Step, ReadOnlyMemory<ScreenPadSnapshot>.Empty);
        var next = scene.Machines.CapturePresentation();
        Assert.NotEqual(held, next);
        Assert.Equal(before, held.Clock);
        Assert.Equal(before + BinderScene.Step, next.Clock);
        Assert.Equal(BinderScene.Step, next.Step);
        Assert.Same(held.VideoOutput("cabinet", "video"), next.VideoOutput("cabinet", "video"));
    }
}
