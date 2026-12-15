using Puck.Networking;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class ReplayDefinitionBlockLawTests {
    [Fact]
    public void ReplayHeaderRetainsForkHashRowsMachineDigestsAndMountedReceipts() {
        var world = Fixtures.BuildDocument();
        var pilot = WorldIdentity.Pinned("pilot", Puck.Maths.FixedQ4816.One, null, world.PlayerDefaults).Project();
        var tape = new WorldReplaySnapshot {
            Authority = "origin",
            Instance = "boot",
            SimulationRate = 30,
            DefinitionJson = WorldDefinitionSerialization.Serialize(world),
            PipelineSourceDirectory = "pipelines",
            DocumentDirectory = "documents",
            DocumentPath = "world.puck",
            ForkedFrom = new WorldReplayForkProvenance("source", 1),
            MountedAddons = [new WorldAddonReceipt("hud", "sha256-64/123456789abcdef0", 321)],
            Seats = [new WorldReplaySeat(0, null), new WorldReplaySeat(1, pilot)],
            RecordedHashes = [1],
            RecordedAuthoritativeHashes = [2],
            RecordedMachineDigests = [new WorldReplayMachineDigest("game", 33)],
            RecordedComponentHashes = [new ulong[WorldStateHashComposition.Authoritative.Count]],
            Ticks = [new WorldReplayTickInput([], [])],
        };
        var bytes = WorldReplaySnapshot.Encode(tape);
        using var stream = new MemoryStream(bytes, writable: false);
        var restored = WorldReplaySnapshot.Read(stream);
        Assert.Equal(tape.ForkedFrom, restored.ForkedFrom);
        Assert.Equal(tape.RecordedMachineDigests, restored.RecordedMachineDigests);
        Assert.Equal(tape.MountedAddons, restored.MountedAddons);
        Assert.Null(restored.Seats[0].Profile);
        Assert.Equal(pilot.Name, restored.Seats[1].Profile!.Value.Name);
        Assert.Equal(pilot.MoveSpeed, restored.Seats[1].Profile!.Value.MoveSpeed);
        Assert.Equal(tape.RecordedComponentHashes[0], restored.RecordedComponentHashes[0]);
        Assert.Equal(bytes, WorldReplaySnapshot.Encode(restored));
    }

    [Fact]
    public void ALocalTapeRoundTripsADefinitionLargerThanANetworkDocument() {
        var definition = LargeDefinition();
        var encoded = WorldReplaySnapshot.Encode(Snapshot(definition));
        using var stream = new MemoryStream(encoded, writable: false);
        var restored = WorldReplaySnapshot.Read(stream);

        Assert.Equal(definition.Length, restored.DefinitionJson.Length);
        Assert.True(definition.AsSpan().SequenceEqual(restored.DefinitionJson));
        Assert.Equal(stream.Length, stream.Position);
    }

    [Fact]
    public void ALargeDeclaredDefinitionStillRequiresItsBytesBeforeAllocatingTheBlock() {
        var definition = LargeDefinition();
        var encoded = WorldReplaySnapshot.Encode(Snapshot(definition));
        using var stream = new MemoryStream(encoded, 0, encoded.Length - (definition.Length / 2), writable: false);

        var refusal = Assert.Throws<InvalidDataException>(() => WorldReplaySnapshot.Read(stream));
        Assert.Contains(nameof(WireRefusal.PayloadTruncated), refusal.Message);
    }

    private static byte[] LargeDefinition() {
        var json = WorldDefinitionSerialization.Serialize(Fixtures.BuildDocument());
        var definition = new byte[WireLimits.MaxDocumentBytes + json.Length];
        definition.AsSpan().Fill((byte)' ');
        json.CopyTo(definition, 0);
        return definition;
    }

    private static WorldReplaySnapshot Snapshot(byte[] definition) => new() {
        Authority = "boot",
        Instance = "boot",
        DefinitionJson = definition,
        MountedAddons = [],
        RecordedHashes = [],
        RecordedAuthoritativeHashes = [],
        Seats = [],
        SimulationRate = 30,
        Ticks = [],
    };
}
