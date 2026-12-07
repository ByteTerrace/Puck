using Puck.Testing;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a standing read whose destinations row does not start for reads only looks up what already
/// runs. Reading a running world, once or again, mints no generation of the session resolver, adopts nothing and asks
/// no admission, so the generation counter (whose ids a replay tape records) moves only when an instance is created.
/// </summary>
public sealed class StandingReadLawTests {
    [Fact]
    public void AStandingReadOfARunningWorldMintsNoGeneration() {
        using var files = new TemporaryDirectory(prefix: "puck-standing-read-");

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        var target = files.WriteText(name: "target.world.json", text: """{"imports":[{"document":"basis","defaults":true}]}""");
        var source = Fixtures.BuildDocument() with {
            References = [new WorldReference(SafeName.Parse(candidate: "target"), WorldDocumentName.OfDocumentFile(path: target))],
            Destinations = [
                new WorldDestination(SafeName.Parse(candidate: "reader"), "target", WorldDestinationDurability.Persisted, WorldDestinationScope.Global),
                new WorldDestination(SafeName.Parse(candidate: "starter"), "target", WorldDestinationDurability.Persisted, WorldDestinationScope.Global, Starts: true),
            ],
        };
        using var boot = HostRow.Build(definition: source, name: WorldInstanceHost.BootInstanceName);
        using var host = new WorldInstanceHost(
            applicationStopping: CancellationToken.None,
            machineHostFactory: Fixtures.MachineHostFactory,
            machineId: Guid.NewGuid(),
            resolver: new WorldSessionResolver(),
            seats: WorldEmbodiedSeats.None,
            stateRoot: new WorldStateRoot(path: files.RootPath),
            waitsForAdmissions: true
        );

        host.AdmitBoot(row: boot.Instance);

        Assert.True(condition: host.TryResolveObservedProjection(boot.Instance, "starter", out var started, out var first, out _, out _, out _, out var reason), userMessage: reason);
        for (var ask = 0; (ask < 2); ask++) {
            Assert.True(condition: host.TryResolveObservedProjection(boot.Instance, "reader", out var read, out _, out _, out _, out var pending, out reason), userMessage: reason);
            Assert.Equal(expected: started, actual: read);
            Assert.False(condition: pending);
        }

        // The next instance the resolver creates takes the very next generation: the reads consumed none.
        Assert.True(condition: host.TryRetire(name: started, reason: out reason), userMessage: reason);
        Assert.True(condition: host.TryResolveObservedProjection(boot.Instance, "starter", out _, out var second, out _, out _, out _, out reason), userMessage: reason);
        Assert.Equal(expected: (first + 1UL), actual: second);
    }
}
