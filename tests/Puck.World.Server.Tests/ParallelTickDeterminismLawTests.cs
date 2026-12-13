using System.Numerics;
using Puck.Hosting.Jobs;
using Puck.SignedDistance;
using Puck.World.Authoring;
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

    private static (ulong[] Hashes, long Forks) MixedPolyhedronAndCompoundTrace(int? workers) {
        using var pool = ((workers is { } count) ? new JobPool(workers: new JobWorkers(requested: count)) : null);
        var source = WorldRigidDynamicsLawTests.FallingRigidBallDocument();
        var baseKit = source.Kits[0];
        var dieCreation = CreationCanonicalizer.Canonicalize(document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema, Name: "die", Palette: null, Frames: null,
            Shapes: [new ShapeDocument(0, "die", SdfSolidPrimitive.Polyhedron, Vector3.Zero, Quaternion.Identity, new Vector3(0.12f), 0, SdfBlendOp.Union, 0f, 0, Rounding: 0.01f, Polyhedron: SdfPolyhedron.Dodecahedron)]),
            source: "die");
        var horizZ = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (-MathF.PI / 2f));
        var dumbbellCreation = CreationCanonicalizer.Canonicalize(document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema, Name: "dumbbell", Palette: null, Frames: null,
            Shapes: [
                new ShapeDocument(0, "left", SdfSolidPrimitive.Sphere, new Vector3(-0.15f, 0f, 0f), Quaternion.Identity, new Vector3(0.06f), 0, SdfBlendOp.Union, 0f, 0),
                new ShapeDocument(1, "bar", SdfSolidPrimitive.Capsule, new Vector3(-0.15f, 0f, 0f), horizZ, new Vector3(0.025f, 0.6f, 0.025f), 0, SdfBlendOp.Union, 0f, 0),
                new ShapeDocument(2, "right", SdfSolidPrimitive.Sphere, new Vector3(0.15f, 0f, 0f), Quaternion.Identity, new Vector3(0.06f), 0, SdfBlendOp.Union, 0f, 0),
            ]),
            source: "dumbbell");

        const int Total = 160;
        var document = source with {
            CollisionRaw = source.Collision with { ContactSkin = 0.005f },
            CreationsRaw = [
                .. source.Creations,
                new WorldPrototype("die", dieCreation.Document, dieCreation.Hash),
                new WorldPrototype("dumbbell", dumbbellCreation.Document, dumbbellCreation.Hash),
            ],
            PopulationRaw = source.Population with { CapacityRaw = (Total + 16) },
            KitRowsRaw = [
                .. source.Kits,
                baseKit with { Name = "die", Collider = new WorldCollider.FromCreation("die"), Rigid = baseKit.Rigid! with { Mass = 0.2f } },
                baseKit with { Name = "dumbbell", Collider = new WorldCollider.FromCreation("dumbbell"), Rigid = baseKit.Rigid! with { Mass = 0.6f } },
            ],
            AssignmentRaw = new WorldRowAssignment(WorldSequence.IndexDefault, ["die", "dumbbell"]),
        };
        using var fixture = Fixtures.FreshServer(definition: document, jobs: pool);
        var population = fixture.Server.Population;

        Assert.Equal(expected: Total, actual: population.SetSimulatedCount(count: Total));

        var first = population.LocalSeatCount;

        for (var i = 0; (i < Total); i++) {
            fixture.Server.Body(index: (first + i))!.Pose(
                pitchRadians: (0.3f + (0.1f * (i % 5))),
                rollRadians: (0.2f + (0.05f * (i % 4))),
                x: (-6f + (0.65f * (i % 16))),
                y: (0.4f + (0.6f * (i % 4))),
                yawRadians: (0.25f * i),
                z: (-4f + (1.0f * (i / 16)))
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

    [Fact]
    public void PolyhedronDiceAndCompoundBodiesStepDeterministicallyAcrossWorkers() {
        var serial = MixedPolyhedronAndCompoundTrace(workers: null);

        Assert.True(condition: (serial.Hashes.Distinct().Count() > (Ticks / 2)), userMessage: "The bodies stood still, so every worker count matched trivially.");

        foreach (var workers in (int[])[2, 4]) {
            var pooled = MixedPolyhedronAndCompoundTrace(workers: workers);

            Assert.True(condition: (pooled.Forks > 0), userMessage: $"With {workers} workers no rigid phase forked.");
            for (var tick = 0; (tick < Ticks); tick++) {
                Assert.True(condition: (serial.Hashes[tick] == pooled.Hashes[tick]), userMessage: $"With {workers} workers the mixed polyhedron/compound state diverged at tick {tick}.");
            }
        }
    }
}
