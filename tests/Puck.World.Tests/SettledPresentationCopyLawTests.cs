using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;
using static Puck.World.Tests.WorldScreenBinderLawTests;

namespace Puck.World.Tests;

[Collection(AllocationCollection.Name)]
public sealed class SettledPresentationCopyLawTests {
    [Fact]
    public void CopyingStandingSessionsAndMachinesReusesBothTablesWithoutAllocating() {
        using var scene = new BinderScene();
        var rows = new WorldPresentationCopy.ObservationScratch();
        var devices = new List<KeyValuePair<string, WorldMachinePresentation>>();
        var sessions = scene.Feed.Observations;
        var machines = scene.Feed.Machines;
        void Copy() {
            scene.Machines.Advance(BinderScene.Step, ReadOnlyMemory<ScreenPadSnapshot>.Empty);
            sessions = WorldPresentationCopy.Observations(scene.Host, sessions, rows);
            machines = WorldPresentationCopy.Machines(scene.Host, machines, devices);
        }

        for (var frame = 0; frame < 16; frame++) { Copy(); }
        Assert.NotEmpty(sessions.Screens);
        Assert.True(machines.Count > 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 64; frame++) { Copy(); }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Same(scene.Feed.Observations, sessions);
        Assert.Same(scene.Feed.Machines, machines);
    }

    [Fact]
    public void ARunningMachinesClockMovesWithoutChangingAnEarlierFrame() {
        using var scene = new BinderScene(options: new BinderOptions(Cabinet: true));
        var held = scene.Machines.CapturePresentation();
        Assert.NotNull(held.VideoOutput("cabinet", "video"));
        var before = held.Clock;
        scene.Machines.Advance(BinderScene.Step, ReadOnlyMemory<ScreenPadSnapshot>.Empty);
        var next = scene.Machines.CapturePresentation();
        Assert.NotSame(held, next);
        Assert.Equal(before, held.Clock);
        Assert.Equal(before + BinderScene.Step, next.Clock);
        Assert.Equal(BinderScene.Step, next.Step);
        Assert.Same(held.VideoOutput("cabinet", "video"), next.VideoOutput("cabinet", "video"));
    }
}
