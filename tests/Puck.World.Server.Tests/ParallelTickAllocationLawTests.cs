using Puck.Hosting.Jobs;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>The process's allocation count, which work on another test's thread would move: the laws reading it run
/// alone.</summary>
[CollectionDefinition(name: Name, DisableParallelization = true)]
public sealed class ProcessAllocationCollection {
    /// <summary>The collection's name.</summary>
    public const string Name = "world.server process allocation";
}
// The parallel tick allocates nothing at its median once warm, on every thread it runs on: the two hundred rigid balls
// and the two hundred kit bodies of ParallelTickDeterminismLawTests, stepped on a pool of two workers, counted across the
// process (a fork's partitions allocate on the workers, which the calling thread's count misses).
[Collection(name: ProcessAllocationCollection.Name)]
public sealed class ParallelTickAllocationLawTests {
    private const int Bodies = 200;
    private const int Warm = 90;
    private const int Measured = 33;

    // The median of the measured ticks' process allocation, each tick's phase of `forks` forked, or the ticks ran serial
    // and proved nothing of the workers.
    private static long MedianTick(WorldFixture fixture, Puck.Abstractions.Counting.WorkKind forks) {
        for (var tick = 0; (tick < Warm); tick++) { fixture.Step(); }

        var samples = new long[Measured];
        var forked = WorldBodyWork.Process.Read(kind: forks);

        for (var tick = 0; (tick < Measured); tick++) {
            var before = GC.GetTotalAllocatedBytes(precise: true);

            fixture.Step();
            samples[tick] = (GC.GetTotalAllocatedBytes(precise: true) - before);
        }
        Assert.True(condition: (WorldBodyWork.Process.Read(kind: forks) > forked), userMessage: "No measured tick forked, so the workers ran nothing.");
        Array.Sort(array: samples);
        return samples[(Measured / 2)];
    }
    private static WorldFixture Placed(WorldDefinition source, JobPool pool, float yaw, Func<int, float> height) {
        var document = source with { PopulationRaw = source.Population with { CapacityRaw = (Bodies + 16) } };
        var fixture = Fixtures.FreshServer(definition: document, jobs: pool);
        var population = fixture.Server.Population;

        Assert.Equal(expected: Bodies, actual: population.SetSimulatedCount(count: Bodies));

        var first = population.LocalSeatCount;

        for (var body = 0; (body < Bodies); body++) {
            fixture.Server.Body(index: (first + body))!.Pose(pitchRadians: 0, rollRadians: 0, x: (-7f + (0.7f * (body % 20))), y: height(arg: body), yawRadians: (yaw * body), z: (-5f + (body / 20)));
        }
        return fixture;
    }

    [Fact]
    public void TwoHundredRigidBallsTickAllocatesNothingAtTheMedian() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        using var fixture = Placed(height: static ball => (0.5f + (0.9f * (ball % 5))), pool: pool, source: WorldRigidDynamicsLawTests.FallingRigidBallDocument(), yaw: 0f);

        Assert.Equal(expected: 0L, actual: MedianTick(fixture: fixture, forks: WorldBodyWork.RigidForks));
    }
    [Fact]
    public void TwoHundredKitBodiesTickAllocatesNothingAtTheMedian() {
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));
        using var fixture = Placed(height: static _ => 0f, pool: pool, source: Fixtures.BuildDocument(), yaw: 0.3f);

        Assert.Equal(expected: 0L, actual: MedianTick(fixture: fixture, forks: WorldBodyWork.KitForks));
    }
}
