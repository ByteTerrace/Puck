using Puck.Testing;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: where a followed row stands against its leader is part of the follower's checkpoint. A
/// follower captured while a delayed follow holds its leader's line in flight, and restored into a fresh host beside its
/// leader, reads exactly what the uninterrupted run reads, tick for tick: the line arrives at the tick it was due, not a
/// delay after the restore. The control restores the same images without the follow states and diverges, so the law
/// reads the checkpoint, not a coincidence.
/// </summary>
public sealed class FollowCheckpointLawTests {
    private const string Follower = "follower";

    [Fact]
    public void ADelayedFollowRestoredMidDelayReadsAsTheUninterruptedRun() {
        using var files = new TemporaryDirectory(prefix: "puck-follow-checkpoint-");

        var level = CellName.Parse(candidate: "level");
        var leaderDocument = files.WriteBytes(
            bytes: WorldDefinitionSerialization.Serialize(definition: Fixtures.BuildDocument() with {
                // The leader discloses its rows to an observing session, as follows-leader.puck does.
                Admission = [new WorldAdmissionEntry(
                    Admits: WorldAdmissionArrival.Session,
                    Disclosure: WorldDisclosureTier.Replica,
                    Domain: WorldAdmissionEntry.AnyAuthority,
                    Grants: [new WorldAdmissionGrant(Budget: 64, Capability: WorldCapability.Observe, Subject: GrantSubject.All)],
                    Mode: WorldAdmissionTrustMode.FederatedAuthority
                )],
                StateRaw = new WorldStateSection(World: [new WorldStateRow(Name: level, Kind: CellKind.Fixed, Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(3L))], Advance: new StateAdvance(PerSecondNumerator: 1L, PerSecondDenominator: 1L))]),
            }),
            name: "leader.world.json"
        );
        var definition = Fixtures.BuildDocument() with {
            References = [new WorldReference(SafeName.Parse(candidate: "leader"), WorldDocumentName.OfDocumentFile(path: leaderDocument))],
            Destinations = [new WorldDestination(SafeName.Parse(candidate: "leader"), "leader", WorldDestinationDurability.Persisted, WorldDestinationScope.Global, Starts: true)],
            StateRaw = new WorldStateSection(World: [new WorldStateRow(Name: level, Kind: CellKind.Fixed, Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(0L))], Follows: new WorldStateFollow(Destination: "leader", DelaySeconds: 1m))]),
        };
        using var owned = new Disposables();
        var machineId = Guid.NewGuid();
        var live = owned.Add(item: NewHost(machineId: machineId, root: files.RootPath));
        var follower = owned.Add(item: HostRow.Build(definition: definition, name: Follower));

        follower.Server.Adjacencies = owned.Add(item: new WorldAdjacencyFields(instances: live, sourceInstanceName: Follower));
        // A boot row holds the account every instance the host starts shares; the host steps the others.
        live.AdmitBoot(row: owned.Add(item: HostRow.Build(name: WorldInstanceHost.BootInstanceName)).Instance);
        live.Admit(row: follower.Instance);

        // Step until the follower holds the leader's first line in flight, then into the middle of its delay.
        var ticks = 0;

        while (live.CaptureRow(row: follower.Instance).Follows is not [{ InFlight.Count: > 0 }]) {
            Assert.True(condition: (++ticks < 600), userMessage: "the follower never held a line in flight");
            Step(host: live);
        }
        for (var tick = 0; (tick < 20); tick++) { Step(host: live); }
        Assert.Single(collection: live.CaptureRow(row: follower.Instance).Follows!.Single().InFlight);

        var leaderName = live.CaptureRow(row: follower.Instance).Follows!.Single().LeaderInstance;

        Assert.True(condition: live.TryGet(name: leaderName, instance: out var leader), userMessage: leaderName);

        var followerImage = Capture(host: live, row: follower.Instance);
        var leaderImage = Capture(host: live, row: leader!);
        var (restored, restoredFollower) = Restore(files: files, followerImage: followerImage, leaderImage: leaderImage, leaderName: leaderName, machineId: machineId, owned: owned);
        var (control, controlFollower) = Restore(files: files, followerImage: (followerImage with { HostRow = followerImage.HostRow with { Follows = [] } }), leaderImage: leaderImage, leaderName: leaderName, machineId: machineId, owned: owned);
        var start = follower.Server.Arena.ComputeHash();
        var diverged = false;

        for (var tick = 0; (tick < 120); tick++) {
            Step(host: live);
            Step(host: restored);
            Step(host: control);
            Assert.Equal(expected: follower.Server.Arena.ComputeHash(), actual: restoredFollower.Arena.ComputeHash());
            diverged |= (follower.Server.Arena.ComputeHash() != controlFollower.Arena.ComputeHash());
        }
        Assert.NotEqual(expected: start, actual: follower.Server.Arena.ComputeHash());
        Assert.True(condition: diverged, userMessage: "a follower restored without its follow states read as the uninterrupted run, so the law reads nothing of the checkpoint");
    }

    private static void Step(WorldInstanceHost host) {
        host.DrainPendingTransfers();
        host.StepInstances(masterDeltaTicks: Fixtures.StepTicks);
    }

    private static WorldInstanceHost NewHost(Guid machineId, string root) => new(
        applicationStopping: CancellationToken.None,
        machineHostFactory: Fixtures.MachineHostFactory,
        machineId: machineId,
        resolver: new WorldSessionResolver(),
        seats: WorldEmbodiedSeats.None,
        stateRoot: new WorldStateRoot(path: root),
        waitsForAdmissions: true
    );

    private static WorldAuthorityCheckpoint Capture(WorldInstanceHost host, WorldInstance row) {
        Assert.True(condition: row.Server.TryCaptureCheckpoint(checkpoint: out var checkpoint, hostRow: host.CaptureRow(row: row), reason: out var reason), userMessage: reason);
        return HostRoundtripFixture.EncodeDecode(checkpoint: checkpoint!);
    }

    // A fresh host holding the leader under the name it ran under and the follower beside it, each restored from its
    // image: the leader's slice gives the resolver back its key and generation, so the follower reads the same leader.
    private static (WorldInstanceHost Host, WorldServer Follower) Restore(TemporaryDirectory files, WorldAuthorityCheckpoint followerImage, WorldAuthorityCheckpoint leaderImage, string leaderName, Guid machineId, Disposables owned) {
        var host = owned.Add(item: NewHost(machineId: machineId, root: files.RootPath));

        HostRow Row(WorldAuthorityCheckpoint image, string name) {
            var definition = WorldDefinitionSerialization.Deserialize(utf8Json: image.Server.DefinitionJson);
            var machines = new WorldMachineHost(engines: [], screens: definition.Screens);
            var scratch = owned.Add(item: new TemporaryDirectory(bestEffortDelete: true, prefix: $"puck-follow-checkpoint-{name}-"));
            var (server, _) = WorldServer.FromCheckpoint(
                checkpoint: image,
                instanceIdentity: name,
                machines: machines,
                profiles: new WorldOwnedWorlds(directory: scratch.RootPath, machineId: Guid.NewGuid(), template: definition)
            );

            return owned.Add(item: HostRow.Wrap(machines: machines, name: name, server: server));
        }

        var leader = Row(image: leaderImage, name: leaderName);
        var follower = Row(image: followerImage, name: Follower);

        follower.Server.Adjacencies = owned.Add(item: new WorldAdjacencyFields(instances: host, sourceInstanceName: Follower));
        host.AdmitBoot(row: owned.Add(item: HostRow.Build(name: WorldInstanceHost.BootInstanceName)).Instance);
        host.Admit(row: leader.Instance);
        host.Admit(row: follower.Instance);
        host.RestoreRow(row: leader.Instance, slice: leaderImage.HostRow);
        host.RestoreRow(row: follower.Instance, slice: followerImage.HostRow);
        return (host, follower.Server);
    }

    // Disposes what a law built, last first.
    private sealed class Disposables : IDisposable {
        private readonly List<IDisposable> m_items = [];

        public T Add<T>(T item) where T : IDisposable {
            m_items.Add(item: item);
            return item;
        }

        public void Dispose() {
            for (var index = (m_items.Count - 1); (index >= 0); index--) { m_items[index].Dispose(); }
        }
    }
}
