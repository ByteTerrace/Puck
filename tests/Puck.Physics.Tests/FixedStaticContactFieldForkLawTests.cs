using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Maths;
using static Puck.Testing.FixedTestValues;

namespace Puck.Physics.Tests;

/// <summary>
/// THE LAW: <see cref="FixedStaticContactField.ForkForRefit"/> shares unmodified collider and grid storage with
/// copy-on-write ordinal overrides while leaving the original published field completely immutable and matching a
/// freshly constructed field across every query.
/// </summary>
public sealed class FixedStaticContactFieldForkLawTests {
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
    public void ForkForRefitAllocatesWithinBudgetPreservesOriginalAndMatchesFreshFieldQueries() {
        const int Count = 4000;
        const int TargetIndex = 2048;
        var solver = Solver();
        var originalColliders = new FixedStaticCollider[Count];

        for (var i = 0; (i < Count); i++) {
            originalColliders[i] = FixedStaticCollider.AxisAlignedBox(
                center: Vector(x: (i * 4d), y: 0d, z: 0d),
                halfExtents: Vector(x: 1d, y: 1d, z: 1d)
            );
        }

        var original = new FixedStaticContactField(colliders: [.. originalColliders], solver: solver);
        var movedCollider = FixedStaticCollider.AxisAlignedBox(
            center: Vector(x: (TargetIndex * 4d), y: 2d, z: 6d),
            halfExtents: Vector(x: 1.5d, y: 1.5d, z: 1.5d)
        );

        // Warm one-time JIT / type tables on a tiny field before measuring 4,000-collider fork+refit allocation.
        var warmOriginal = new FixedStaticContactField(colliders: [originalColliders[0], originalColliders[1]], solver: solver);
        var warmFork = warmOriginal.ForkForRefit();

        warmFork.Refit(first: 0, colliders: [movedCollider]);

        var forked = default(FixedStaticContactField)!;
        var alloc = AllocationWindow.Total(window: () => {
            forked = original.ForkForRefit();
            forked.Refit(first: TargetIndex, colliders: [movedCollider]);
        });

        Assert.True(condition: (alloc < 65536L), userMessage: $"expected fork+refit allocation < 65536 B on {Count} colliders, got {alloc} B");

        var expectedColliders = (FixedStaticCollider[])originalColliders.Clone();

        expectedColliders[TargetIndex] = movedCollider;
        var fresh = new FixedStaticContactField(colliders: expectedColliders, solver: solver);

        // Original stays completely untouched.
        Assert.True(condition: original.Set.Colliders.SequenceEqual(other: originalColliders));
        Assert.Equal(expected: originalColliders[TargetIndex], actual: original.Set.ColliderAt(index: TargetIndex));

        // Equality and difference match a fresh field.
        Assert.Equal(expected: fresh, actual: forked);
        Assert.Equal(expected: fresh.GetHashCode(), actual: forked.GetHashCode());
        Assert.True(condition: forked.TryDifference(other: original, changed: out var forkedDiff));
        Assert.True(condition: fresh.TryDifference(other: original, changed: out var freshDiff));
        Assert.Equal(expected: freshDiff, actual: forkedDiff);

        // Within region query matches.
        var region = FixedAabb.Around(center: Vector(x: (TargetIndex * 4d), y: 2d, z: 6d), radius: FixedQ4816.FromInteger(value: 8));

        Assert.Equal(expected: fresh.Within(region: in region), actual: forked.Within(region: in region));

        // Resolve, ResolveSweep, CollectContacts, TrySupportDistance, TryCast all match fresh.
        var scratch = new ScratchContext();
        var volumes = new[] { UnitSphere() };
        var up = Vector(x: 0d, y: 1d, z: 0d);

        var posA = Vector(x: (TargetIndex * 4d), y: 3.5d, z: 6d);
        var velA = Vector(x: 0d, y: -1d, z: 0d);
        var posB = posA;
        var velB = velA;
        var resFresh = fresh.Resolve(position: ref posA, velocity: ref velA, orientation: FixedQuaternion.Identity, volumes: volumes, up: up, scratch: scratch);
        var resFork = forked.Resolve(position: ref posB, velocity: ref velB, orientation: FixedQuaternion.Identity, volumes: volumes, up: up, scratch: scratch);

        Assert.Equal(expected: resFresh, actual: resFork);
        Assert.Equal(expected: posA, actual: posB);
        Assert.Equal(expected: velA, actual: velB);

        var prev = Vector(x: (TargetIndex * 4d), y: 6d, z: 6d);
        var sweepPosA = Vector(x: (TargetIndex * 4d), y: 3d, z: 6d);
        var sweepVelA = Vector(x: 0d, y: -1d, z: 0d);
        var sweepPosB = sweepPosA;
        var sweepVelB = sweepVelA;
        var sweepFresh = fresh.ResolveSweep(previousPosition: in prev, position: ref sweepPosA, velocity: ref sweepVelA, orientation: FixedQuaternion.Identity, volumes: volumes, up: up, scratch: scratch);
        var sweepFork = forked.ResolveSweep(previousPosition: in prev, position: ref sweepPosB, velocity: ref sweepVelB, orientation: FixedQuaternion.Identity, volumes: volumes, up: up, scratch: scratch);

        Assert.Equal(expected: sweepFresh, actual: sweepFork);
        Assert.Equal(expected: sweepPosA, actual: sweepPosB);

        Span<FixedSurfaceContact> contactsA = stackalloc FixedSurfaceContact[16];
        Span<FixedSurfaceContact> contactsB = stackalloc FixedSurfaceContact[16];
        var probe = Vector(x: (TargetIndex * 4d), y: 4.4d, z: 6d);
        var countA = fresh.CollectContacts(position: in probe, orientation: FixedQuaternion.Identity, volume: volumes[0], margin: FixedQ4816.FromInteger(value: 1), destination: contactsA, scratch: scratch);
        var countB = forked.CollectContacts(position: in probe, orientation: FixedQuaternion.Identity, volume: volumes[0], margin: FixedQ4816.FromInteger(value: 1), destination: contactsB, scratch: scratch);

        Assert.Equal(expected: countA, actual: countB);
        Assert.True(condition: contactsA[..countA].SequenceEqual(other: contactsB[..countB]));

        var hitA = fresh.TrySupportDistance(position: Vector(x: (TargetIndex * 4d), y: 6d, z: 6d), orientation: FixedQuaternion.Identity, volumes: volumes, up: up, reach: FixedQ4816.FromInteger(value: 10), descent: out var descentA, scratch: scratch);
        var hitB = forked.TrySupportDistance(position: Vector(x: (TargetIndex * 4d), y: 6d, z: 6d), orientation: FixedQuaternion.Identity, volumes: volumes, up: up, reach: FixedQ4816.FromInteger(value: 10), descent: out var descentB, scratch: scratch);

        Assert.Equal(expected: hitA, actual: hitB);
        Assert.Equal(expected: descentA, actual: descentB);

        var castOrigin = Vector(x: (TargetIndex * 4d), y: 10d, z: 6d);
        var castDir = Vector(x: 0d, y: -1d, z: 0d);
        var castHitA = fresh.TryCast(origin: in castOrigin, direction: in castDir, maxDistance: FixedQ4816.FromInteger(value: 20), dynamicColliders: FixedStaticColliderSet.Empty, candidate: out var candA, scratch: scratch);
        var castHitB = forked.TryCast(origin: in castOrigin, direction: in castDir, maxDistance: FixedQ4816.FromInteger(value: 20), dynamicColliders: FixedStaticColliderSet.Empty, candidate: out var candB, scratch: scratch);

        Assert.Equal(expected: castHitA, actual: castHitB);
        Assert.Equal(expected: candA, actual: candB);
    }
}
