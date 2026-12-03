using System.Numerics;

using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for an attached row whose carrier a state cell names (<see cref="WorldPlacementAttach.State"/>): it
/// rides the body the cell holds, follows that body while the cell holds it, moves to another when a write names
/// another, rides none once the cell clears or names no body the table holds, and two runs of the same writes agree
/// tick for tick.</summary>
public sealed class AttachCellCarrierLawTests {
    private const string Row = "holder";
    private const string Key = "0";
    private static readonly Principal Actor = Principal.Addon(name: "holder-writer");
    private static readonly Vector3 Offset = new(x: 0.25f, y: 1f, z: -0.5f);

    private static WorldDefinition Document() {
        var source = Fixtures.BuildDocument();
        var torch = CreationFixtures.Sphere(id: "torch", scale: 0.1f);
        var holder = new WorldStateRow(CellName.Parse(candidate: Row), CellKind.Int, Capacity: 1,
            Cells: [new StateCell(CellName.Parse(candidate: Key), CellValue.Int(value: -1))]);

        return (source with {
            CreationsRaw = [.. source.Creations, torch],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "torch",
                    PrototypeId: torch.Id,
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Attach: new WorldPlacementAttach(BodyIndex: null, LocalOffset: Offset, State: Row, Key: Key)
                ),
            ],
        }).WithWorldState(rows: [holder]);
    }
    private static WorldFixture Boot() {
        var fixture = Fixtures.FreshServer(definition: Document());

        fixture.Server.Grant(new WorldGrant(Grantee: Actor, Capability: WorldCapability.Mutate,
            Subject: GrantSubject.Section(section: WorldSection.State), Exclusive: false, Budget: 64,
            KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.State)), Principal.Console);
        fixture.Server.Grant(new WorldGrant(Grantee: Actor, Capability: WorldCapability.Edit,
            Subject: GrantSubject.State(name: Row), Exclusive: false,
            KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.State)), Principal.Console);
        fixture.JoinSeat(slot: 0).Pose(x: -3f, y: 0.5f, z: 0f, yawRadians: 0f, pitchRadians: 0f, rollRadians: 0f);
        fixture.JoinSeat(slot: 1).Pose(x: 4f, y: 0.5f, z: 2f, yawRadians: 1.1f, pitchRadians: 0f, rollRadians: 0f);
        fixture.Step();

        return fixture;
    }
    private static void Hold(WorldFixture fixture, long body) {
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Actor, Row, Key, body, WorldDocumentWriteKind.Set));
        fixture.Step();
    }
    private static WorldPlacementAttach Attach(WorldFixture fixture) =>
        Assert.Single(collection: fixture.Server.ExportDefinition().Placements).Attach!;
    // The pose the row rides at: the carrier's authoritative pose composed with the authored offset in its own frame.
    private static FixedVector3 Riding(WorldFixture fixture, int body) {
        var carrier = fixture.Server.Body(index: body)!;

        return (carrier.FixedPosition + carrier.FixedOrientation.Rotate(vector: FixedVector3.FromVector3(value: Offset)));
    }
    private static bool TryResolve(WorldFixture fixture, out FixedVector3 position, out string reason) =>
        WorldPlacementAttachment.TryResolve(attach: Attach(fixture: fixture), population: fixture.Server.Population,
            position: out position, reason: out reason, yawRadians: out _);

    // THE LAW: the cell names the carrier. A cleared cell rides nobody; a write rides the named body and follows it as
    // it moves; a second write moves the row to the other body; clearing it, or naming a body past the table, detaches it.
    [Fact]
    public void ACellCarrierRidesTheBodyTheCellNamesFollowsItAndDetachesWhenItClears() {
        using var fixture = Boot();

        Assert.False(condition: TryResolve(fixture: fixture, position: out _, reason: out var cleared));
        Assert.Contains(expectedSubstring: $"cell:{Row}:{Key}", actualString: cleared);

        Hold(fixture: fixture, body: 1);
        Assert.True(condition: TryResolve(fixture: fixture, position: out var held, reason: out var reason), userMessage: reason);
        Assert.Equal(expected: Riding(fixture: fixture, body: 1), actual: held);

        fixture.Server.Body(index: 1)!.Pose(x: -6f, y: 0.5f, z: 7f, yawRadians: 2.4f, pitchRadians: 0f, rollRadians: 0f);
        fixture.Step();
        Assert.True(condition: TryResolve(fixture: fixture, position: out var followed, reason: out reason), userMessage: reason);
        Assert.Equal(expected: Riding(fixture: fixture, body: 1), actual: followed);
        Assert.NotEqual(expected: held, actual: followed);

        Hold(fixture: fixture, body: 0);
        Assert.True(condition: TryResolve(fixture: fixture, position: out var moved, reason: out reason), userMessage: reason);
        Assert.Equal(expected: Riding(fixture: fixture, body: 0), actual: moved);

        Hold(fixture: fixture, body: -1);
        Assert.False(condition: TryResolve(fixture: fixture, position: out _, reason: out _));
        Assert.False(condition: fixture.Server.Population.TryCellBody(index: out var none, key: Key, row: Row));
        Assert.Equal(expected: -1, actual: none);

        Hold(fixture: fixture, body: fixture.Server.Population.Capacity);
        Assert.False(condition: TryResolve(fixture: fixture, position: out _, reason: out _));
    }

    // THE LAW: the carrier is derived from simulation state alone, so two runs of the same writes and poses resolve the
    // same carrier and the same fixed-point pose on every tick, and leave the same state hash.
    [Fact]
    public void TwoRunsOfTheSameWritesResolveTheSameCarrierEveryTick() {
        Assert.Equal(expected: Trace(), actual: Trace());

        static List<string> Trace() {
            using var fixture = Boot();
            var trace = new List<string>();
            long[] writes = [1, 1, 0, -1, 1, 0, 0, -1];

            for (var tick = 0; (tick < writes.Length); tick++) {
                Hold(fixture: fixture, body: writes[tick]);
                var resolved = TryResolve(fixture: fixture, position: out var position, reason: out _);

                _ = fixture.Server.Population.TryCellBody(index: out var carrier, key: Key, row: Row);
                trace.Add(item: $"{carrier} {resolved} {position.X.Value} {position.Y.Value} {position.Z.Value} {WorldReplaySnapshot.HashState(population: fixture.Server.Population)}");
            }

            return trace;
        }
    }
}
