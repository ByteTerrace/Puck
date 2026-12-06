using Puck.Testing;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a session generation is minted only when its instance comes to run. A start that fails and an
/// activation that adopts an instance already running mint nothing, so the next instance the resolver creates takes the
/// generation it would have taken had neither happened, and the adopted instance keeps the generation zero a passive
/// read of it already reads.
/// </summary>
public sealed class SessionGenerationLawTests {
    [Fact]
    public void AFailedStartAndAnAdoptionLeaveTheNextCreatedGenerationUnchanged() {
        using var files = new TemporaryDirectory(prefix: "puck-session-generation-");

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        var running = files.WriteText(name: "running.world.json", text: """{"imports":[{"document":"basis","defaults":true}]}""");
        var created = files.WriteText(name: "created.world.json", text: """{"imports":[{"document":"basis","defaults":true}]}""");
        var source = Fixtures.BuildDocument() with {
            References = [
                new WorldReference(SafeName.Parse(candidate: "absent"), WorldDocumentName.OfDocumentFile(path: Path.Combine(files.RootPath, "absent.world.json"))),
                new WorldReference(SafeName.Parse(candidate: "running"), WorldDocumentName.OfDocumentFile(path: running)),
                new WorldReference(SafeName.Parse(candidate: "created"), WorldDocumentName.OfDocumentFile(path: created)),
            ],
            Destinations = [
                new WorldDestination(SafeName.Parse(candidate: "broken"), "absent", WorldDestinationDurability.Persisted, WorldDestinationScope.Global, Starts: true),
                new WorldDestination(SafeName.Parse(candidate: "home"), "running", WorldDestinationDurability.Persisted, WorldDestinationScope.Global, Starts: true),
                new WorldDestination(SafeName.Parse(candidate: "fresh"), "created", WorldDestinationDurability.Persisted, WorldDestinationScope.Global, Starts: true),
            ],
        };
        using var boot = HostRow.Build(definition: source, name: WorldInstanceHost.BootInstanceName);
        var resolver = new WorldSessionResolver();
        using var host = new WorldInstanceHost(
            applicationStopping: CancellationToken.None,
            machineHostFactory: Fixtures.MachineHostFactory,
            machineId: Guid.NewGuid(),
            resolver: resolver,
            seats: WorldEmbodiedSeats.None,
            stateRoot: new WorldStateRoot(path: files.RootPath),
            waitsForAdmissions: true
        );

        host.AdmitBoot(row: boot.Instance);
        Assert.Equal(expected: 1UL, actual: resolver.NextGenerationId);

        // A start whose document is absent creates nothing.
        Assert.False(condition: host.TryResolveObservedProjection(boot.Instance, "broken", out _, out _, out _, out _, out var pending, out var reason));
        Assert.False(condition: pending, userMessage: reason);
        Assert.Equal(expected: 1UL, actual: resolver.NextGenerationId);

        // An instance started by name runs under no generation; the activation that adopts it keeps that.
        Assert.True(condition: host.TryStart(name: "elsewhere", path: running, instance: out _, reason: out reason), userMessage: reason);
        Assert.True(condition: host.TryResolveObservedProjection(boot.Instance, "home", out var adopted, out var adoptedGeneration, out _, out _, out _, out reason), userMessage: reason);
        Assert.Equal(expected: "elsewhere", actual: adopted);
        Assert.Equal(expected: 0UL, actual: adoptedGeneration);
        Assert.Equal(expected: 1UL, actual: resolver.NextGenerationId);

        // The first instance the resolver creates takes the first generation, and only its running moves the counter.
        Assert.True(condition: host.TryResolveObservedProjection(boot.Instance, "fresh", out var started, out var generation, out _, out _, out _, out reason), userMessage: reason);
        Assert.True(condition: host.TryGet(name: started, instance: out _));
        Assert.Equal(expected: 1UL, actual: generation);
        Assert.Equal(expected: 2UL, actual: resolver.NextGenerationId);
    }
}
