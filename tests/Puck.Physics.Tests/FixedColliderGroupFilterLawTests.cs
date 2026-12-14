using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Maths;
using static Puck.Testing.FixedTestValues;

namespace Puck.Physics.Tests;

/// <summary>
/// THE LAW: a group filter on <see cref="FixedStaticContactField"/> and <see cref="FixedStaticContactSolver"/> excludes
/// refused dynamic groups on both indexed candidate paths and fallback full-set paths without copying the dynamic set.
/// </summary>
public sealed class FixedColliderGroupFilterLawTests {
    private readonly struct ExcludeKeyFilter(int excluded) : IColliderGroupFilter {
        public bool Keeps(int key) => (key != excluded);
    }

    private static FixedStaticContactSolver Solver() => new(
        ContactSkin: FixedQ4816.Zero,
        GroundedThreshold: FixedQ4816.FromDouble(value: 0.70710678d),
        MaxIterations: 4
    );

    private static FixedBodyColliderVolume UnitSphere() => new(
        Center: FixedVector3.Zero,
        Endpoint: FixedVector3.Zero,
        HalfExtents: FixedVector3.Zero,
        Kind: FixedBodyColliderKind.Sphere,
        Radius: FixedQ4816.One,
        Rotation: FixedQuaternion.Identity
    );

    [Fact]
    public void ExcludedDynamicGroupIsSkippedAcrossRegionAndFallbackQueriesWithoutCopying() {
        var boxOne = FixedStaticCollider.Box(
            center: Vector(x: 0d, y: 0d, z: 0d),
            halfExtents: Vector(x: 2d, y: 1d, z: 2d),
            rotation: FixedQuaternion.Identity
        );
        var boxTwo = FixedStaticCollider.Box(
            center: Vector(x: 0d, y: -3d, z: 0d),
            halfExtents: Vector(x: 2d, y: 1d, z: 2d),
            rotation: FixedQuaternion.Identity
        );
        var dynamic = new FixedStaticColliderSet();

        dynamic.Refresh(colliders: [boxOne, boxTwo], groups: [10, 20]);

        var field = new FixedStaticContactField(colliders: [], solver: Solver());
        var scratch = new ScratchContext();
        var volumes = new[] { UnitSphere() };
        var up = Vector(x: 0d, y: 1d, z: 0d);
        var filter = new ExcludeKeyFilter(excluded: 10);

        // Indexed candidate path: group 10 overlaps the body at y=0, group 20 lies below it.
        var pos = Vector(x: 0d, y: 0.5d, z: 0d);
        var vel = Vector(x: 0d, y: -1d, z: 0d);
        var resolved = field.Resolve(
            dynamicColliders: dynamic,
            dynamicFilter: filter,
            orientation: FixedQuaternion.Identity,
            position: ref pos,
            scratch: scratch,
            up: up,
            velocity: ref vel,
            volumes: volumes
        );

        Assert.False(condition: resolved.Grounded);
        Assert.Equal(expected: Vector(x: 0d, y: 0.5d, z: 0d), actual: pos);

        // Support distance query skipping group 10 finds group 20 at y=-2 (-2 + radius 1 -> distance from y=0.5 is 1.5).
        var hit = field.TrySupportDistance(
            descent: out var descent,
            dynamicColliders: dynamic,
            dynamicFilter: filter,
            orientation: FixedQuaternion.Identity,
            position: Vector(x: 0d, y: 0.5d, z: 0d),
            reach: FixedQ4816.FromDouble(value: 10d),
            scratch: scratch,
            up: up,
            volumes: volumes
        );

        Assert.True(condition: hit);
        Assert.Equal(expected: FixedQ4816.FromDouble(value: 1.5d), actual: descent);

        // Unindexed solver fallback path (dynamicCandidates: default) must still skip group 10.
        var fallbackPos = Vector(x: 0d, y: 0.5d, z: 0d);
        var fallbackVel = Vector(x: 0d, y: -1d, z: 0d);
        var fallbackResolved = Solver().Resolve(
            candidates: default,
            colliders: FixedStaticColliderSet.Empty,
            dynamicCandidates: default,
            dynamicColliders: dynamic,
            dynamicFilter: filter,
            orientation: FixedQuaternion.Identity,
            position: ref fallbackPos,
            up: up,
            velocity: ref fallbackVel,
            volumes: volumes
        );

        Assert.False(condition: fallbackResolved.Grounded);
        Assert.Equal(expected: Vector(x: 0d, y: 0.5d, z: 0d), actual: fallbackPos);

        // Steady-state filtered queries allocate zero managed bytes.
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => {
            var p = Vector(x: 0d, y: 0.5d, z: 0d);
            var v = Vector(x: 0d, y: -1d, z: 0d);

            _ = field.ResolveSweep(
                dynamicColliders: dynamic,
                dynamicFilter: filter,
                orientation: FixedQuaternion.Identity,
                position: ref p,
                previousPosition: Vector(x: 0d, y: 1.5d, z: 0d),
                scratch: scratch,
                up: up,
                velocity: ref v,
                volumes: volumes
            );
            _ = field.TrySupportDistance(
                descent: out _,
                dynamicColliders: dynamic,
                dynamicFilter: filter,
                orientation: FixedQuaternion.Identity,
                position: Vector(x: 0d, y: 0.5d, z: 0d),
                reach: FixedQ4816.FromDouble(value: 5d),
                scratch: scratch,
                up: up,
                volumes: volumes
            );
        }));
    }

    [Fact]
    public void StaticColliderSetAllocatesConstantGroupStorageRegardlessOfColliderCount() {
        var many = new FixedStaticCollider[4096];

        for (var i = 0; (i < many.Length); i++) {
            many[i] = FixedStaticCollider.Sphere(center: Vector(x: i, y: 0d, z: 0d), radius: FixedQ4816.One);
        }

        var set = default(FixedStaticColliderSet);
        var baseline = AllocationWindow.Measure(window: () => {
            _ = new FixedAabb[many.Length];
            _ = new FixedColliderFrame[many.Length];
        });
        var actual = AllocationWindow.Measure(window: () => set = new FixedStaticColliderSet(colliders: many));

        Assert.Equal(expected: many.Length, actual: set!.Count);
        Assert.True(condition: (actual <= (baseline + 2048L)), userMessage: $"expected constant group overhead over boxes+frames ({baseline}), got {actual}");
    }
}
