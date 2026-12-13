using System.Numerics;
using Xunit;

namespace Puck.World.Schema.Tests;

// A world that authors no population distribution stands its stand-ins about the spawn its first seat boots at, or with
// no seat spawn its first spawn point, never at the origin, which it may hold no ground at (the half gallery's stand-ins
// fell from there without end); an authored distribution stands as authored, and a world with no spawn point keeps the
// inert default.
public sealed class WorldPopulationDistributionLawTests {
    private static readonly WorldSpawnPoint[] Spawns = [
        new(Id: "tree", Position: new Vector3(x: 28f, y: 0f, z: 22f)),
        new(Id: "forecourt", Position: new Vector3(x: 3f, y: 0f, z: 24f)),
    ];

    private static string[] NamesOf(WorldDistribution distribution) =>
        [.. Assert.IsType<WorldDistributionRegion.Points>(@object: distribution.Region).Names];

    [Fact]
    public void AnUnauthoredDistributionStandsAtTheFirstSeatsSpawn() {
        var definition = new WorldDefinition(PopulationRaw: new WorldBodiesDefaults(SeatSpawnsRaw: ["forecourt"]), SpawnPointsRaw: Spawns);

        Assert.Equal(expected: ["forecourt"], actual: NamesOf(distribution: definition.PopulationDistribution));
    }
    [Fact]
    public void WithNoSeatSpawnItStandsAtTheFirstSpawnPoint() {
        var definition = new WorldDefinition(SpawnPointsRaw: Spawns);

        Assert.Equal(expected: ["tree"], actual: NamesOf(distribution: definition.PopulationDistribution));
    }
    [Fact]
    public void AnAuthoredDistributionAndASpawnlessWorldKeepTheirOwn() {
        var authored = new WorldDistribution(Region: new WorldDistributionRegion.Disc(Radius: 5f), Fill: WorldSequence.AdditiveDefault);

        Assert.Same(expected: authored, actual: new WorldDefinition(PopulationRaw: new WorldBodiesDefaults(DistributionRaw: authored), SpawnPointsRaw: Spawns).PopulationDistribution);
        Assert.Same(expected: WorldDistribution.Default, actual: new WorldDefinition().PopulationDistribution);
    }
}
