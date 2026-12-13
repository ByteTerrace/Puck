using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Controller laws at a crest and on a descent, independent of authored art and frame sampling.</summary>
public sealed class GroundSnapLawTests {
    private sealed class Slope(bool crest) : IContactField {
        public bool TryUp(in FixedVector3 position, out FixedVector3 up) {
            up = FixedVector3.UnitY;
            return true;
        }
        private static readonly FixedStaticContactSolver Solver = new(ContactSkin: FixedQ4816.FromDouble(value: 0.001),
            GroundedThreshold: FixedQ4816.FromDouble(value: 0.5), MaxIterations: 4);

        // The ground under a foot point: flat behind a crest's edge, a slope everywhere else.
        private FixedStaticColliderSet Ground(in FixedVector3 position) => new(colliders: [FixedStaticCollider.HalfSpace(point: FixedVector3.Zero,
            normal: ((crest && (position.Z <= FixedQ4816.Zero)) ? FixedVector3.UnitY
                : new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.One, Z: FixedQ4816.FromDouble(value: (crest ? 0.25 : -0.25))).Normalize()))]);
        public ContactResolution Resolve(ref FixedVector3 position, ref FixedVector3 velocity,
            in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, ScratchContext scratch) =>
            Solver.Resolve(colliders: Ground(position: in position), dynamicColliders: FixedStaticColliderSet.Empty, position: ref position,
                velocity: ref velocity, orientation: in orientation, volumes: volumes, up: in up);
        public bool TrySupportDistance(in FixedVector3 position, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes,
            in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent, ScratchContext scratch) =>
            Solver.TrySupportDistance(colliders: Ground(position: in position), descent: out descent, dynamicColliders: FixedStaticColliderSet.Empty,
                orientation: in orientation, position: in position, reach: reach, up: in up, volumes: volumes);
    }

    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public void AWalkerStaysOnTheSurfaceAcrossACrestAndDownASlope(bool crest) {
        // The engine follows no surface unasked, so the kit authors the snap it walks with.
        var document = Fixtures.BuildGradientUpDocument(gradientUp: false);
        using var fixture = Fixtures.FreshServer(definition: document with {
            KitRowsRaw = [.. document.Kits.Select(selector: static kit => kit with { Motion = kit.Motion! with { GroundSnap = 0.3f } })],
        });
        var body = fixture.JoinSeat();

        body.Pose(pitchRadians: 0f, rollRadians: 0f, x: 20f, y: (crest ? -0.5f : 0.5f), yawRadians: 0f, z: 2f);
        body.SetContactField(field: new Slope(crest: crest));
        for (var tick = 0; (tick < 20); tick++) { fixture.Step(); }
        Assert.True(condition: body.Grounded);
        for (var tick = 0; (tick < (Fixtures.DefaultRateHz * 2)); tick++) {
            body.SubmitIntent(intent: default(PlayerIntent).WithChannel(ordinal: 0, value: FixedQ4816.One));
            fixture.Step();
            Assert.True(condition: body.Grounded, userMessage: $"tick {tick}: {body.FixedPosition}");
        }
        Assert.True(condition: (body.FixedPosition.Z < FixedQ4816.Zero));
        if (crest) {
            Assert.InRange(((double)body.FixedPosition.Y), -0.01, 0.02);
        } else {
            Assert.True(condition: (body.FixedPosition.Y < FixedQ4816.Zero));
        }
    }
}
