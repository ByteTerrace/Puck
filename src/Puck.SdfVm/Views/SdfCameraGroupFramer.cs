using System.Numerics;

namespace Puck.SdfVm.Views;

/// <summary>What a program's <see cref="SdfCameraOp.FitGroup"/> asks of the group the camera is anchored on, every
/// parameter a number. The caller applies it (<see cref="SdfCameraGroupFramer"/>): the program reports it and never moves
/// the pose itself.</summary>
/// <param name="Margin">The metres added to every member's radius before it must lie inside the view.</param>
/// <param name="MinimumDistance">The nearest the eye stands to the aim point, in metres.</param>
/// <param name="MaximumDistance">The farthest the eye stands from the aim point, in metres;
/// <see cref="float.PositiveInfinity"/> for no limit.</param>
/// <param name="MaximumFieldOfView">The widest vertical field of view, in radians, the fit may open the lens to once the
/// eye stands at <paramref name="MaximumDistance"/>; at or below the program's own field of view the lens stays fixed.</param>
/// <param name="CloseRate">The fastest the frame closes, as the fraction of its current size it may shed each second;
/// zero or less closes at once. A frame always opens at once, so no member waits outside the view.</param>
/// <param name="Centre">Whether the aim point slides across the view to the middle of the group's extent; false keeps the
/// aim point the program chose.</param>
public readonly record struct SdfCameraGroupFit(float Margin, float MinimumDistance, float MaximumDistance, float MaximumFieldOfView, float CloseRate, bool Centre);

/// <summary>
/// Fits a camera to a group's bounding spheres in closed form: the smallest distance along the view axis at which every
/// sphere lies inside the view frustum, and when the distance is capped, the narrowest field of view that holds them.
/// </summary>
/// <remarks>
/// <para>The view's basis comes from the program's own eye and target, as <c>CameraSnapshot.LookAt</c> builds it (right
/// is forward × world up, up is right × forward), so the program keeps choosing the orientation and the fit chooses only
/// how far back. A sphere of radius r centred at lateral offset x and depth a from the aim point lies inside the side
/// plane of half-angle tangent t, with the eye at distance d, exactly when <c>|x| + r·√(1+t²) ≤ t·(d + a)</c>. Each of
/// the four sides turns that into one bound on d, so d is a maximum over the members, with no search. Sliding the aim
/// point by s across the view moves the two opposite sides' bounds by ±s, which meet when s is half the difference of the
/// extremes, so centring is also closed form.</para>
/// <para>The invariant is that every frame's distance, shift and lens are the ones computed from that frame's spheres, or
/// farther and wider only where the authored limits stop them. The distance is solved against the shift the frame
/// actually applies (the smoothed one), so the smoothing never lets a member out. The easing only slows how fast a frame
/// closes. Presentation only: float, nothing here feeds simulation.</para>
/// </remarks>
public sealed class SdfCameraGroupFramer {
    // The shortest view axis a fit trusts: below this the target sits on the eye and has no direction.
    private const float MinimumAxisLength = 1e-4f;

    private float m_distance;
    private float m_shiftRight;
    private float m_shiftUp;
    private float m_tanHalf;
    private bool m_seeded;

    /// <summary>Drops the held distance, shift and lens, so the next <see cref="Apply"/> frames the group at once.</summary>
    public void Reseed() => m_seeded = false;

    // The smallest tangent whose side plane holds a sphere of `radius` at lateral offset `lateral` and depth `depth`: the
    // larger root of (t·depth − lateral)² = radius²·(1 + t²), infinite when the eye is inside the sphere's depth.
    private static float TanHolding(float lateral, float depth, float radius) {
        var gap = ((depth * depth) - (radius * radius));

        if (!(gap > 0f)) {
            return float.PositiveInfinity;
        }

        var offset = MathF.Abs(x: lateral);

        return (((offset * depth) + (radius * MathF.Sqrt(x: ((offset * offset) + gap)))) / gap);
    }

    /// <summary>Frames the spheres: moves <paramref name="eye"/> along the view axis, optionally slides the aim point across
    /// the view, and optionally opens the field of view.</summary>
    /// <param name="fit">The authored fit.</param>
    /// <param name="spheres">The group's bounding spheres, centre in <c>XYZ</c> and radius in <c>W</c>; none leaves the pose
    /// as the program resolved it.</param>
    /// <param name="aspect">The view's width over its height.</param>
    /// <param name="shiftRate">The exponential rate, per second, the aim point's slide eases at.</param>
    /// <param name="deltaSeconds">The presentation delta since the last fit.</param>
    /// <param name="eye">The program's eye, replaced by the fitted one.</param>
    /// <param name="target">The program's aim point, replaced by the slid one.</param>
    /// <param name="fieldOfView">The program's vertical field of view, in radians, replaced by the fitted one.</param>
    /// <returns><see langword="true"/> when the spheres were fitted; <see langword="false"/> when there were none to fit or
    /// the program's eye stands on its target.</returns>
    public bool Apply(in SdfCameraGroupFit fit, ReadOnlySpan<Vector4> spheres, float aspect, float shiftRate, float deltaSeconds, ref Vector3 eye, ref Vector3 target, ref float fieldOfView) {
        var axis = (target - eye);
        var length = axis.Length();

        if (spheres.IsEmpty || !(length > MinimumAxisLength) || !(aspect > 0f) || !float.IsFinite(f: aspect)) {
            return false;
        }

        var forward = (axis / length);
        var right = Vector3.Cross(vector1: forward, vector2: Vector3.UnitY);
        var rightLength = right.Length();

        right = ((rightLength > 1e-6f) ? (right / rightLength) : Vector3.UnitX);

        var up = Vector3.Cross(vector1: right, vector2: forward);
        var tanVertical = MathF.Tan(x: (fieldOfView * 0.5f));

        if (!(tanVertical > 0f) || !float.IsFinite(f: tanVertical)) {
            return false;
        }

        var tanHorizontal = (tanVertical * aspect);
        var hypotenuseVertical = MathF.Sqrt(x: (1f + (tanVertical * tanVertical)));
        var hypotenuseHorizontal = MathF.Sqrt(x: (1f + (tanHorizontal * tanHorizontal)));
        // For each side, the largest of (lateral + radius·hypotenuse − tan·depth) over the members: tan·distance must reach
        // it, less what the aim point's slide gives that side.
        var rightBound = float.NegativeInfinity;
        var leftBound = float.NegativeInfinity;
        var upBound = float.NegativeInfinity;
        var downBound = float.NegativeInfinity;

        foreach (var sphere in spheres) {
            var offset = (new Vector3(x: sphere.X, y: sphere.Y, z: sphere.Z) - target);
            var radius = (sphere.W + fit.Margin);
            var x = Vector3.Dot(vector1: offset, vector2: right);
            var y = Vector3.Dot(vector1: offset, vector2: up);
            var depth = Vector3.Dot(vector1: offset, vector2: forward);
            var reachH = ((radius * hypotenuseHorizontal) - (tanHorizontal * depth));
            var reachV = ((radius * hypotenuseVertical) - (tanVertical * depth));

            rightBound = MathF.Max(x: rightBound, y: (x + reachH));
            leftBound = MathF.Max(x: leftBound, y: (reachH - x));
            upBound = MathF.Max(x: upBound, y: (y + reachV));
            downBound = MathF.Max(x: downBound, y: (reachV - y));
        }

        var goalRight = (fit.Centre ? (0.5f * (rightBound - leftBound)) : 0f);
        var goalUp = (fit.Centre ? (0.5f * (upBound - downBound)) : 0f);

        if (!m_seeded) {
            (m_shiftRight, m_shiftUp) = (goalRight, goalUp);
        } else {
            var alpha = FirstOrderLag.Alpha(rate: shiftRate, deltaSeconds: deltaSeconds);

            m_shiftRight += ((goalRight - m_shiftRight) * alpha);
            m_shiftUp += ((goalUp - m_shiftUp) * alpha);
        }

        var needed = MathF.Max(
            x: (MathF.Max(x: (rightBound - m_shiftRight), y: (leftBound + m_shiftRight)) / tanHorizontal),
            y: (MathF.Max(x: (upBound - m_shiftUp), y: (downBound + m_shiftUp)) / tanVertical)
        );
        if (!float.IsFinite(f: needed)) {
            return false;
        }

        var closing = ((fit.CloseRate > 0f) ? MathF.Exp(x: -(fit.CloseRate * MathF.Max(x: deltaSeconds, y: 0f))) : 0f);
        var distance = (m_seeded ? MathF.Max(x: needed, y: (m_distance * closing)) : needed);

        // The eye stays on its own side of the aim point however the group lies about it, so the view direction holds.
        distance = MathF.Min(x: fit.MaximumDistance, y: MathF.Max(x: MathF.Max(x: fit.MinimumDistance, y: MinimumAxisLength), y: distance));

        // Past the farthest the eye may stand, the lens opens to hold what the distance cannot, up to the widest the
        // author allows, and closes back at the same relative rate.
        var tanFitted = tanVertical;

        if (fit.MaximumFieldOfView > fieldOfView) {
            var tanWidest = MathF.Tan(x: (0.5f * MathF.Min(x: fit.MaximumFieldOfView, y: 3f)));
            var tanNeeded = 0f;

            foreach (var sphere in spheres) {
                var offset = (new Vector3(x: sphere.X, y: sphere.Y, z: sphere.Z) - target);
                var radius = (sphere.W + fit.Margin);
                var depth = (distance + Vector3.Dot(vector1: offset, vector2: forward));
                var across = TanHolding(lateral: (Vector3.Dot(vector1: offset, vector2: right) - m_shiftRight), depth: depth, radius: radius);
                var vertical = TanHolding(lateral: (Vector3.Dot(vector1: offset, vector2: up) - m_shiftUp), depth: depth, radius: radius);

                tanNeeded = MathF.Max(x: tanNeeded, y: MathF.Max(x: (across / aspect), y: vertical));
            }

            tanFitted = MathF.Min(x: tanWidest, y: MathF.Max(x: tanVertical, y: tanNeeded));

            if (m_seeded) {
                tanFitted = MathF.Max(x: tanFitted, y: MathF.Min(x: tanWidest, y: (m_tanHalf * closing)));
            }
        }

        m_distance = distance;
        m_tanHalf = tanFitted;
        m_seeded = true;
        target += ((right * m_shiftRight) + (up * m_shiftUp));
        eye = (target - (forward * distance));
        fieldOfView = (2f * MathF.Atan(x: tanFitted));

        return true;
    }
}
