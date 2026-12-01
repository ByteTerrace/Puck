using Xunit;

using Puck.Testing;

namespace Puck.World.Server.Tests;

/// <summary>
/// The host's custody-peer door: <see cref="WorldInstanceHost.Admit"/> is the one place an identity becomes a peer, and an
/// identity another live row already answers to is refused by name rather than replacing that row.
/// </summary>
public sealed class WorldInstanceHostCustodyDoorLawTests {
    [Fact]
    public void AnIdentityAnotherLiveRowAnswersToIsRefusedByName() {
        var document = Fixtures.BuildDocument();
        document = document with { HostRaw = document.Host with { AuthorityNamespace = "custody-door" } };

        using var stateRoot = new TemporaryDirectory(prefix: "puck-custody-door-tests-");
        using var host = new WorldInstanceHost(
            applicationStopping: CancellationToken.None,
            admitsSpawn: true,
            machineHostFactory: Fixtures.MachineHostFactory,
            machineId: Guid.NewGuid(),
            resolver: new WorldSessionResolver(),
            seats: WorldEmbodiedSeats.None,
            stateRoot: new WorldStateRoot(path: stateRoot.RootPath)
        );
        using var first = HostRow.Build(definition: document, name: "first");
        using var second = HostRow.Build(definition: document, name: "second");

        host.Admit(row: first.Instance);

        var refusal = Assert.Throws<InvalidOperationException>(testCode: () => host.Admit(row: second.Instance));

        Assert.Contains(expectedSubstring: "custody identity 'custody-door'", actualString: refusal.Message);
        Assert.False(condition: host.TryGet(instance: out _, name: "second"));
    }
}
