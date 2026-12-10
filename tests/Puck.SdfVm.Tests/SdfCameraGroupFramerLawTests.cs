using System.Numerics;

using Xunit;

using Puck.SdfVm.Views;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for the group fit. The oracle is the angular form of containment, which shares nothing with the framer's
/// plane-distance arithmetic: a sphere lies inside a side of the frustum when the angle from the axis to its centre
/// plus the angle it subtends is within the side's half angle.
/// </summary>
public sealed class SdfCameraGroupFramerLawTests {
    private static readonly SdfCameraGroupFit Plain = new(Margin: 0f, MinimumDistance: 0f, MaximumDistance: float.PositiveInfinity, MaximumFieldOfView: 0f, CloseRate: 0f, Centre: false);

    // The slack of the tightest side, in radians: negative when a sphere pokes out, near zero when one touches.
    private static float Slack(Vector4 sphere, float margin, Vector3 eye, Vector3 target, float fieldOfView, float aspect) {
        var forward = Vector3.Normalize(target - eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        var offset = (new Vector3(sphere.X, sphere.Y, sphere.Z) - eye);
        var radius = (sphere.W + margin);
        var depth = Vector3.Dot(offset, forward);
        var halfVertical = (fieldOfView * 0.5f);
        var halfHorizontal = MathF.Atan(MathF.Tan(halfVertical) * aspect);
        var lateral = Vector3.Dot(offset, right);
        var vertical = Vector3.Dot(offset, up);
        var across = MathF.Sqrt((lateral * lateral) + (depth * depth));
        var along = MathF.Sqrt((vertical * vertical) + (depth * depth));
        var horizontal = (halfHorizontal - (MathF.Atan2(MathF.Abs(lateral), depth) + MathF.Asin(MathF.Min(1f, radius / across))));
        var tilted = (halfVertical - (MathF.Atan2(MathF.Abs(vertical), depth) + MathF.Asin(MathF.Min(1f, radius / along))));

        return MathF.Min(horizontal, tilted);
    }

    private static Vector4[] Group(Random random, int count) {
        var spheres = new Vector4[count];

        for (var index = 0; (index < count); index++) {
            spheres[index] = new Vector4(
                x: ((random.NextSingle() * 40f) - 20f),
                y: (random.NextSingle() * 6f),
                z: ((random.NextSingle() * 40f) - 20f),
                w: (0.3f + (random.NextSingle() * 1.2f))
            );
        }

        return spheres;
    }

    [Theory]
    [InlineData(1.0f, false)]
    [InlineData(1.0f, true)]
    [InlineData(1.78f, true)]
    [InlineData(0.5f, false)]
    public void EveryMemberLiesInsideTheViewAndTheTightestSideTouches(float aspect, bool centre) {
        var random = new Random(Seed: 17);
        var fit = (Plain with { Centre = centre, Margin = 0.25f });

        for (var trial = 0; (trial < 200); trial++) {
            var spheres = Group(random: random, count: (2 + (trial % 5)));
            var framer = new SdfCameraGroupFramer();
            var target = new Vector3(x: 1f, y: 1f, z: -2f);
            var eye = (target + new Vector3(x: 0f, y: 9f, z: 12f));
            var fieldOfView = 1.0f;

            Assert.True(framer.Apply(fit: in fit, spheres: spheres, aspect: aspect, shiftRate: 4f, deltaSeconds: 0.016f, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));

            Assert.True(float.IsFinite(eye.X + eye.Y + eye.Z + target.X + target.Y + target.Z + fieldOfView), $"trial {trial}: eye {eye} target {target} fov {fieldOfView}");

            var tightest = float.PositiveInfinity;

            foreach (var sphere in spheres) {
                tightest = MathF.Min(tightest, Slack(sphere: sphere, margin: fit.Margin, eye: eye, target: target, fieldOfView: fieldOfView, aspect: aspect));
            }

            // A group that lies so far in front of the aim point that no distance is needed leaves the eye at its nearest,
            // inside with room to spare; any other group touches the view on its tightest side.
            Assert.True(tightest >= -1e-3f, $"trial {trial}: a member lies outside by {-tightest} rad");

            if (Vector3.Distance(eye, target) > 1e-2f) {
                Assert.InRange(tightest, -1e-3f, 1e-3f);
            }
        }
    }

    [Fact]
    public void ACentredFitIsNoFartherThanAnUncentredOne() {
        var random = new Random(Seed: 5);

        for (var trial = 0; (trial < 100); trial++) {
            var spheres = Group(random: random, count: 4);
            var distances = new float[2];

            for (var pass = 0; (pass < 2); pass++) {
                var fit = (Plain with { Centre = (pass == 1) });
                var target = Vector3.Zero;
                var eye = new Vector3(x: 0f, y: 8f, z: 10f);
                var fieldOfView = 0.9f;

                Assert.True(new SdfCameraGroupFramer().Apply(fit: in fit, spheres: spheres, aspect: 1.5f, shiftRate: 4f, deltaSeconds: 0.016f, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));
                distances[pass] = Vector3.Distance(eye, target);
            }

            Assert.True(distances[1] <= (distances[0] + 1e-3f));
        }
    }

    [Fact]
    public void AFrameOpensAtOnceAndClosesNoFasterThanItsRate() {
        var fit = (Plain with { CloseRate = 0.5f });
        var framer = new SdfCameraGroupFramer();
        Vector4[] wide = [new(-20f, 0f, 0f, 0.5f), new(20f, 0f, 0f, 0.5f)];
        Vector4[] tight = [new(-1f, 0f, 0f, 0.5f), new(1f, 0f, 0f, 0.5f)];

        float Stand(Vector4[] spheres, float seconds) {
            var target = Vector3.Zero;
            var eye = new Vector3(x: 0f, y: 0f, z: 10f);
            var fieldOfView = 1f;

            Assert.True(framer.Apply(fit: in fit, spheres: spheres, aspect: 1f, shiftRate: 4f, deltaSeconds: seconds, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));

            return Vector3.Distance(eye, target);
        }

        var far = Stand(spheres: wide, seconds: 0.016f);
        var after = Stand(spheres: tight, seconds: 0.5f);

        Assert.True(far > 30f);
        Assert.Equal(far * MathF.Exp(-0.25f), after, tolerance: 1e-3f);
        // Coming back out is immediate.
        Assert.Equal(far, Stand(spheres: wide, seconds: 0.016f), tolerance: 1e-3f);
    }

    [Fact]
    public void TheDistanceStaysWithinItsLimitsAndTheLensOpensToHoldWhatTheDistanceCannot() {
        Vector4[] wide = [new(-20f, 0f, 0f, 0.5f), new(20f, 0f, 0f, 0.5f)];
        var fit = (Plain with { MinimumDistance = 8f, MaximumDistance = 20f, MaximumFieldOfView = 2.2f });
        var target = Vector3.Zero;
        var eye = new Vector3(x: 0f, y: 0f, z: 10f);
        var fieldOfView = 0.8f;

        Assert.True(new SdfCameraGroupFramer().Apply(fit: in fit, spheres: wide, aspect: 1.5f, shiftRate: 4f, deltaSeconds: 0.016f, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));
        Assert.Equal(20f, Vector3.Distance(eye, target), tolerance: 1e-4f);
        Assert.InRange(fieldOfView, 0.81f, 2.2f);
        foreach (var sphere in wide) {
            Assert.True(Slack(sphere: sphere, margin: 0f, eye: eye, target: target, fieldOfView: fieldOfView, aspect: 1.5f) >= -1e-3f);
        }

        Vector4[] near = [new(0f, 0f, 0f, 0.5f)];

        eye = new Vector3(x: 0f, y: 0f, z: 10f);
        target = Vector3.Zero;
        fieldOfView = 0.8f;
        Assert.True(new SdfCameraGroupFramer().Apply(fit: in fit, spheres: near, aspect: 1.5f, shiftRate: 4f, deltaSeconds: 0.016f, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));
        Assert.Equal(8f, Vector3.Distance(eye, target), tolerance: 1e-4f);
        Assert.Equal(0.8f, fieldOfView, tolerance: 1e-5f);
    }

    [Fact]
    public void NoMembersLeavesThePoseAsTheProgramResolvedIt() {
        var target = Vector3.Zero;
        var eye = new Vector3(x: 0f, y: 3f, z: 7f);
        var fieldOfView = 1f;

        Assert.False(new SdfCameraGroupFramer().Apply(fit: in Plain, spheres: default, aspect: 1f, shiftRate: 4f, deltaSeconds: 0.016f, eye: ref eye, target: ref target, fieldOfView: ref fieldOfView));
        Assert.Equal(new Vector3(0f, 3f, 7f), eye);
    }
}
