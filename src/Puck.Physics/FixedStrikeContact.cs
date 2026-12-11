using Puck.Maths;

namespace Puck.Physics;

/// <summary>Where a strike's sphere first meets a body over one tick: the fraction of the tick, the point and the
/// normal in world axes, and the point in the struck body's own frame.</summary>
/// <param name="Fraction">The fraction of the tick at the first touch, in <c>[0, 1]</c>.</param>
/// <param name="Point">The sphere's point nearest the body at the touch, in world units.</param>
/// <param name="Normal">The struck body's unit surface normal at the touch, pointing toward the striker.</param>
/// <param name="LocalPoint">The same point in the struck body's frame (<c>−Z</c> forward), unscaled world units.</param>
public readonly record struct FixedStrikeMeeting(FixedQ4816 Fraction, FixedVector3 Point, FixedVector3 Normal, FixedVector3 LocalPoint) {
    /// <summary>Gets the signed angle, in radians, from the struck body's facing to the point it was met at, about its
    /// up: zero met from the front, a positive angle from its left (Puck's yaw convention), <c>π</c> from behind.</summary>
    /// <returns>The angle in <c>(−π, π]</c>; zero for a point on the body's up axis.</returns>
    public FixedQ4816 Bearing => new FixedVector3(X: LocalPoint.X, Y: FixedQ4816.Zero, Z: LocalPoint.Z).Yaw();
}
/// <summary>The first touch of a strike's sphere and a body's compound collider over a searched span of one tick, each
/// sampled at the same instants: the sphere's centre in world units, and the body's pose.</summary>
/// <remarks>
/// <para>The caller chooses the instants so that between two of them both paths stray from straight motion in the
/// struck body's frame by less than the tolerance it accepts (the strike stage's sub-steps). Over each sub-step the meeting
/// is taken in the struck body's frame: the sphere's centre stands at <c>a</c> in the body's frame at the sub-step's
/// start and <c>b</c> in its frame at the end, and its path relative to the body is the straight line between. Each
/// convex volume against a sphere moving along a line is a convex separation <c>s(t)</c> in the sub-step's parameter
/// <c>t</c>, and the search is Newton from below on it in <c>t</c> itself: the separation falls at the rate
/// <c>n·(b − a)</c>, the push normal against the unnormalized relative travel, so a closing component of a few raws is
/// never rounded away by normalizing the travel first. A step that would not move <c>t</c> by one raw, or a search that
/// spends its steps, is confirmed by measuring the separation exactly, and only a separation within
/// <see cref="Converged"/> is a touch, so a near miss never reports one.</para>
/// <para>The sub-steps are searched in order and the first that meets wins; within it the earliest volume, the earlier
/// on a tie. Every quantity is fixed point and a function of the samples alone: the same samples give the same meeting
/// on every machine.</para>
/// </remarks>
public static class FixedStrikeContact {
    /// <summary>The most Newton steps one volume spends in one sub-step.</summary>
    public const int SearchSteps = 32;

    // A separation this small is a touch.
    private static readonly FixedQ4816 Converged = FixedQ4816.FromRawBits(value: 4L);
    // The rounding a padded query carries: the reach is padded by this, so a volume exactly the travel away is still
    // measured.
    private static readonly FixedQ4816 PaddingSlack = FixedQ4816.FromRawBits(value: 4L);
    // The skin the normal's confirming query is padded by, so a touch the search stopped just short of still answers a
    // push and its normal.
    private static readonly FixedQ4816 NormalSkin = FixedQ4816.FromRawBits(value: 64L);
    private static readonly FixedQ4816 OneRaw = FixedQ4816.FromRawBits(value: 1L);

    /// <summary>Finds where a strike's sphere first meets a body over a searched span of a tick.</summary>
    /// <param name="volumes">The body's collider volumes in its own frame, at its live scale.</param>
    /// <param name="times">The instants sampled, as fractions of the tick, ascending; at least two.</param>
    /// <param name="centres">The sphere's centre at each instant, in world units.</param>
    /// <param name="positions">The body's position at each instant.</param>
    /// <param name="orientations">The body's orientation at each instant.</param>
    /// <param name="radius">The sphere's radius, in world units, positive.</param>
    /// <param name="meeting">The first touch on success.</param>
    /// <param name="step">The sub-step it lies in: between instants <c>step</c> and <c>step + 1</c>.</param>
    /// <returns><see langword="true"/> when the sphere touches one of the volumes within the span.</returns>
    /// <exception cref="ArgumentException">The sample spans differ in length or hold fewer than two instants.</exception>
    public static bool TryFirstContact(ReadOnlySpan<FixedBodyColliderVolume> volumes, ReadOnlySpan<FixedQ4816> times, ReadOnlySpan<FixedVector3> centres,
        ReadOnlySpan<FixedVector3> positions, ReadOnlySpan<FixedQuaternion> orientations, FixedQ4816 radius, out FixedStrikeMeeting meeting, out int step) {
        if ((times.Length < 2) || (centres.Length != times.Length) || (positions.Length != times.Length) || (orientations.Length != times.Length)) {
            throw new ArgumentException(message: "The samples hold at least two instants, one centre and pose each.", paramName: nameof(times));
        }

        meeting = default;
        step = -1;
        if (volumes.IsEmpty) { return false; }

        var start = orientations[0].RotateInverse(vector: (centres[0] - positions[0]));

        for (var index = 0; (index < (times.Length - 1)); index++) {
            var end = orientations[(index + 1)].RotateInverse(vector: (centres[(index + 1)] - positions[(index + 1)]));
            var travel = (end - start);
            var best = -1;
            var earliest = FixedQ4816.MaxValue;

            for (var volume = 0; (volume < volumes.Length); volume++) {
                if (TryTouch(at: out var at, radius: radius, start: start, travel: travel, volume: in volumes[volume]) && (at < earliest)) {
                    earliest = at;
                    best = volume;
                }
            }
            if (best >= 0) {
                step = index;
                meeting = Meet(at: earliest, orientationEnd: orientations[(index + 1)], orientationStart: orientations[index], positionEnd: positions[(index + 1)],
                    positionStart: positions[index], radius: radius, start: start, timeEnd: times[(index + 1)], timeStart: times[index], travel: travel,
                    volume: in volumes[best]);
                return true;
            }
            start = end;
        }
        return false;
    }

    // The least t in [0, 1] at which the sphere at start + travel·t comes within Converged of the volume, held at the
    // origin: Newton from below on the convex separation, confirmed by an exact measure where it cannot close.
    private static bool TryTouch(FixedVector3 start, FixedVector3 travel, FixedQ4816 radius, in FixedBodyColliderVolume volume, out FixedQ4816 at) {
        var length = (FixedDirectedRounding.TryCeilingMagnitude(result: out var raw, x: travel.X.Value, y: travel.Y.Value, z: travel.Z.Value)
            ? FixedQ4816.FromRawBits(value: raw)
            : FixedQ4816.MaxValue);

        at = FixedQ4816.Zero;
        for (var step = 0; (step < SearchSteps); step++) {
            if (!TrySeparation(gap: out var gap, normal: out var normal, radius: radius, reach: Remaining(length: length, at: at), centre: (start + (travel * at)), volume: in volume)) {
                return false;
            }
            if (gap <= Converged) { return true; }

            // The separation falls at the rate the push normal, from the sphere toward the volume, meets the travel.
            var rate = FixedVector3.Dot(left: normal, right: travel);

            if (rate <= FixedQ4816.Zero) { return false; }

            var advance = (gap / rate);

            if (advance <= FixedQ4816.Zero) {
                // The touch, if any, lies within one raw of t: measure there.
                return Confirm(at: (at + OneRaw), radius: radius, start: start, travel: travel, volume: in volume);
            }
            at += advance;
            if (at > FixedQ4816.One) { return false; }
        }
        return Confirm(at: at, radius: radius, start: start, travel: travel, volume: in volume);
    }
    // Whether the sphere at start + travel·at lies within Converged of the volume, measured exactly.
    private static bool Confirm(FixedVector3 start, FixedVector3 travel, FixedQ4816 radius, in FixedBodyColliderVolume volume, FixedQ4816 at) =>
        ((at <= FixedQ4816.One) && TrySeparation(gap: out var gap, normal: out _, radius: radius, reach: FixedQ4816.Zero, centre: (start + (travel * at)), volume: in volume) &&
            (gap <= Converged));
    // What is left of the travel's length from t on, rounded up, plus the padding.
    private static FixedQ4816 Remaining(FixedQ4816 length, FixedQ4816 at) =>
        ((FixedDirectedRounding.TryCeilingProduct(a: length.Value, b: (FixedQ4816.One - at).Value, fractionBitsA: FixedQ4816.FractionBitCount,
            fractionBitsB: FixedQ4816.FractionBitCount, fractionBitsOut: FixedQ4816.FractionBitCount, result: out var left)
            ? FixedQ4816.FromRawBits(value: left)
            : FixedQ4816.MaxValue) + PaddingSlack);
    // The separation of the sphere and the volume, measured by the push query with its skin padded by the reach (its
    // penetration is the padded skin less the separation): false when the volume lies farther than the reach.
    private static bool TrySeparation(FixedVector3 centre, FixedQ4816 radius, in FixedBodyColliderVolume volume, FixedQ4816 reach, out FixedQ4816 gap, out FixedVector3 normal) {
        var padded = (reach + PaddingSlack);
        var pushes = FixedStaticCollider.Sphere(center: centre, radius: radius).TryGetPush(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero,
            push: out var push, skin: padded, uncertain: out _, volume: in volume);

        FixedStaticContactWork.Process.CountQuery(pushed: pushes);
        gap = (pushes ? (padded - push.Penetration) : FixedQ4816.MaxValue);
        normal = push.Normal;
        return pushes;
    }
    private static FixedStrikeMeeting Meet(FixedVector3 start, FixedVector3 travel, FixedQ4816 at, FixedQ4816 radius, in FixedBodyColliderVolume volume,
        FixedQ4816 timeStart, FixedQ4816 timeEnd, FixedVector3 positionStart, FixedVector3 positionEnd, FixedQuaternion orientationStart, FixedQuaternion orientationEnd) {
        var centre = (start + (travel * at));
        // The push moves the volume out of the sphere: it points from the sphere's centre toward the body.
        var pushed = FixedStaticCollider.Sphere(center: centre, radius: radius).TryGetPush(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero,
            push: out var push, skin: NormalSkin, uncertain: out _, volume: in volume);

        FixedStaticContactWork.Process.CountQuery(pushed: pushed);
        var toward = ((pushed && (push.Normal != FixedVector3.Zero))
            ? push.Normal
            : ((travel == FixedVector3.Zero) ? -centre : travel).Normalize());
        var local = (centre + (toward * radius));
        var position = (positionStart + ((positionEnd - positionStart) * at));
        var orientation = ((orientationStart == orientationEnd)
            ? orientationEnd
            : FixedQuaternion.Slerp(amount: at, from: orientationStart, to: orientationEnd));

        return new FixedStrikeMeeting(
            Fraction: (timeStart + ((timeEnd - timeStart) * at)),
            LocalPoint: local,
            Normal: orientation.Rotate(vector: -toward),
            Point: (position + orientation.Rotate(vector: local))
        );
    }
}
