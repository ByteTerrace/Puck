using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>One bounded volume's world-space box as a pick's frame posed it.</summary>
/// <param name="Index">The volume's index in its frame's <see cref="SdfFrame.Volumes"/>.</param>
/// <param name="Volume">The volume as the frame holds it.</param>
/// <param name="Owner">The host identity the frame names for it (<see cref="SdfFrame.VolumeOwners"/>), or
/// <see langword="null"/> where it names none.</param>
/// <param name="Center">The box's world-space centre, its dynamic slot applied.</param>
/// <param name="Rotation">The box's world-space orientation, its dynamic slot applied.</param>
public readonly record struct SdfPickVolumeBox(int Index, SdfVolume Volume, object? Owner, Vector3 Center, Quaternion Rotation);

/// <summary>One bounded volume a pick's ray crosses before its opaque hit.</summary>
/// <param name="Box">The crossed volume's posed box.</param>
/// <param name="Enter">The ray distance, in world units, at which the ray enters the box; zero when the eye stands
/// inside it.</param>
/// <param name="Exit">The ray distance, in world units, at which the ray leaves the box, or reaches the opaque hit first.</param>
public readonly record struct SdfPickVolume(SdfPickVolumeBox Box, float Enter, float Exit);

/// <summary>Finds the bounded volumes a pick's ray crosses. The visibility record a pick reads holds only surfaces,
/// and the volumes composite after it, so a pick through a plume or cloud names what stands behind it; this names the
/// volume too, by its box (<see cref="SdfVolume.Position"/>, <see cref="SdfVolume.Rotation"/>,
/// <see cref="SdfVolume.HalfExtent"/>), which bounds every sample its integration takes. Presentation-only.</summary>
public static class SdfPickVolumes {
    /// <summary>Poses every volume of <paramref name="frame"/> in world space, as the frame draws it.</summary>
    /// <param name="frame">The frame the pick renders.</param>
    /// <returns>The posed boxes, empty for a frame with no volumes; a volume whose slot the frame lacks is left out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public static SdfPickVolumeBox[] Capture(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        var volumes = frame.Volumes;

        if (volumes.Count == 0) { return []; }

        var owners = frame.VolumeOwners;
        var transforms = frame.DynamicTransforms;
        var boxes = new List<SdfPickVolumeBox>(capacity: volumes.Count);

        for (var index = 0; (index < volumes.Count); index++) {
            var volume = volumes[index];
            var (center, rotation) = (volume.Position, volume.Rotation);

            if (volume.DynamicSlot != SdfProgram.NoDynamicTransformSlot) {
                if (((uint)volume.DynamicSlot) >= ((uint)transforms.Count)) { continue; }
                var slot = transforms[volume.DynamicSlot];

                center = (slot.Position + Vector3.Transform(value: center, rotation: slot.Orientation));
                rotation = (slot.Orientation * rotation);
            }
            boxes.Add(item: new SdfPickVolumeBox(Center: center, Index: index, Owner: ((index < owners.Count) ? owners[index] : null), Rotation: rotation, Volume: volume));
        }
        return [.. boxes];
    }
    /// <summary>Returns the captured volumes the pick's ray enters before its opaque hit, or anywhere along it for a
    /// miss, nearest entry first.</summary>
    /// <param name="result">The completed pick; it carries a ray and boxes only when its request captured the camera.</param>
    /// <returns>The crossed volumes, empty when the pick captured no ray or crosses none.</returns>
    public static SdfPickVolume[] Crossed(in SdfPickResult result) {
        if ((result.Ray is not { } ray) || (result.VolumeBoxes is not { Count: > 0 } boxes)) { return []; }

        var reach = (result.Hit ? result.Distance : float.PositiveInfinity);
        var crossed = new List<SdfPickVolume>();

        for (var index = 0; (index < boxes.Count); index++) {
            var box = boxes[index];

            if (Clip(origin: ray.Origin, direction: ray.Direction, center: box.Center, rotation: box.Rotation, halfExtent: box.Volume.HalfExtent, reach: reach) is { } span) {
                crossed.Add(item: new SdfPickVolume(Box: box, Enter: span.Enter, Exit: span.Exit));
            }
        }
        crossed.Sort(comparison: static (left, right) => left.Enter.CompareTo(value: right.Enter));

        return [.. crossed];
    }
    /// <summary>Clips a ray to an oriented box by the slab test, in the box's own frame.</summary>
    /// <param name="origin">The ray's origin, in world units.</param>
    /// <param name="direction">The ray's unit direction.</param>
    /// <param name="center">The box's centre, in world units.</param>
    /// <param name="rotation">The box's orientation.</param>
    /// <param name="halfExtent">The box's half extent along its own axes, in world units; each must be non-negative.</param>
    /// <param name="reach">The farthest ray distance considered, in world units.</param>
    /// <returns>The ray distances at which the ray enters and leaves the box within [0, <paramref name="reach"/>], or
    /// <see langword="null"/> when it misses the box there.</returns>
    public static (float Enter, float Exit)? Clip(Vector3 origin, Vector3 direction, Vector3 center, Quaternion rotation, Vector3 halfExtent, float reach) {
        var inverse = Quaternion.Conjugate(value: rotation);
        var local = Vector3.Transform(value: (origin - center), rotation: inverse);
        var heading = Vector3.Transform(value: direction, rotation: inverse);
        // A zero component divides to an infinity of the right sign, which the comparisons below take as the slab's
        // whole line or none of it.
        var inverseHeading = (Vector3.One / heading);
        var near = ((-halfExtent - local) * inverseHeading);
        var far = ((halfExtent - local) * inverseHeading);
        var low = Vector3.Min(value1: near, value2: far);
        var high = Vector3.Max(value1: near, value2: far);
        var enter = MathF.Max(x: 0f, y: MathF.Max(x: low.X, y: MathF.Max(x: low.Y, y: low.Z)));
        var exit = MathF.Min(x: reach, y: MathF.Min(x: high.X, y: MathF.Min(x: high.Y, y: high.Z)));

        return ((float.IsNaN(f: enter) || float.IsNaN(f: exit) || (enter > exit)) ? null : (enter, exit));
    }
}
