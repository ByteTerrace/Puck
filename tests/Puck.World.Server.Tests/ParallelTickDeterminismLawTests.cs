using Puck.Hosting.Jobs;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for the parallel tick's contract (docs/reference/jobs.md, the parallel tick's contract): a world steps
/// to the same state, tick for tick, with no pool and with a pool of any worker count, its partitioned phases forked or
/// not. Each pooled run must have forked, or it compared two serial runs and proved nothing.</summary>
public sealed class ParallelTickDeterminismLawTests {
    private const int Balls = 200;
    private const int Ticks = 180;

    // Two hundred rigid balls dropped onto one floor in a 20 × 10 grid: 0.7 m apart along x, closer than a ball's
    // 0.8 m diameter, at heights each column staggers 0.9 m so none starts in contact. They fall, land and push their
    // x neighbours sideways, so contacts cross the rigid partitions' boundaries every tick they move.
    private static (ulong[] Hashes, long Forks) Trace(int? workers) {
        using var pool = ((workers is { } count) ? new JobPool(workers: new JobWorkers(requested: count)) : null);
        var source = WorldRigidDynamicsLawTests.FallingRigidBallDocument();
        var document = source with { PopulationRaw = source.Population with { CapacityRaw = (Balls + 16) } };
        using var fixture = Fixtures.FreshServer(definition: document, jobs: pool);
        var population = fixture.Server.Population;

        Assert.Equal(expected: Balls, actual: population.SetSimulatedCount(count: Balls));

        var first = population.LocalSeatCount;

        for (var ball = 0; (ball < Balls); ball++) {
            fixture.Server.Body(index: (first + ball))!.Pose(
                pitchRadians: 0,
                rollRadians: 0,
                x: (-7f + (0.7f * (ball % 20))),
                y: (0.5f + (0.9f * (ball % 5))),
                yawRadians: 0,
                z: (-5f + (ball / 20))
            );
        }

        var forks = WorldBodyWork.Process.Read(kind: WorldBodyWork.RigidForks);
        var hashes = new ulong[Ticks];

        for (var tick = 0; (tick < Ticks); tick++) {
            fixture.Step();
            hashes[tick] = WorldReplaySnapshot.HashState(population: population);
        }

        return (hashes, (WorldBodyWork.Process.Read(kind: WorldBodyWork.RigidForks) - forks));
    }

    // Two hundred simulated kit bodies, each running its producer, in a 20 × 10 grid 0.7 m apart, so a step's sweeps meet
    // their neighbours across the kit partitions' runs along the curve.
    private static (ulong[] Hashes, long Forks) KitTrace(int? workers) {
        using var pool = ((workers is { } count) ? new JobPool(workers: new JobWorkers(requested: count)) : null);
        var source = Fixtures.BuildDocument();
        var document = source with { PopulationRaw = source.Population with { CapacityRaw = (Balls + 16) } };
        using var fixture = Fixtures.FreshServer(definition: document, jobs: pool);
        var population = fixture.Server.Population;

        Assert.Equal(expected: Balls, actual: population.SetSimulatedCount(count: Balls));

        var first = population.LocalSeatCount;

        for (var body = 0; (body < Balls); body++) {
            fixture.Server.Body(index: (first + body))!.Pose(pitchRadians: 0, rollRadians: 0, x: (-7f + (0.7f * (body % 20))), y: 0f, yawRadians: (0.3f * body), z: (-5f + (body / 20)));
        }

        var forks = WorldBodyWork.Process.Read(kind: WorldBodyWork.KitForks);
        var hashes = new ulong[Ticks];

        for (var tick = 0; (tick < Ticks); tick++) {
            fixture.Step();
            hashes[tick] = WorldReplaySnapshot.HashState(population: population);
        }

        return (hashes, (WorldBodyWork.Process.Read(kind: WorldBodyWork.KitForks) - forks));
    }

    [Fact]
    public void KitBodiesStepToTheSameStateAtAnyWorkerCount() {
        var serial = KitTrace(workers: null);

        Assert.True(condition: (serial.Hashes.Distinct().Count() > (Ticks / 2)), userMessage: "The kit bodies stood still, so every worker count matched trivially.");

        foreach (var workers in (int[])[2, 4]) {
            var pooled = KitTrace(workers: workers);

            Assert.True(condition: (pooled.Forks > 0), userMessage: $"With {workers} workers no kit phase forked, so the run was serial.");
            for (var tick = 0; (tick < Ticks); tick++) {
                Assert.True(condition: (serial.Hashes[tick] == pooled.Hashes[tick]), userMessage: $"With {workers} workers the state diverged at tick {tick}.");
            }
        }
    }
    [Fact]
    public void RigidBodiesStepToTheSameStateAtAnyWorkerCount() {
        var serial = Trace(workers: null);

        Assert.True(condition: (serial.Hashes.Distinct().Count() > (Ticks / 2)), userMessage: "The balls stood still, so every worker count matched trivially.");

        foreach (var workers in (int[])[2, 4]) {
            var pooled = Trace(workers: workers);

            Assert.True(condition: (pooled.Forks > 0), userMessage: $"With {workers} workers no rigid phase forked, so the run was serial.");
            for (var tick = 0; (tick < Ticks); tick++) {
                Assert.True(condition: (serial.Hashes[tick] == pooled.Hashes[tick]), userMessage: $"With {workers} workers the state diverged at tick {tick}.");
            }
        }
    }
}
