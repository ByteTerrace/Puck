using System.Numerics;

namespace Puck.World.Client;

/// <summary>
/// The presented pose of a placement row whose root moves (<see cref="WorldPlacement.MovesRoot"/>): it rides a body
/// (<see cref="WorldPlacement.Attach"/>), shifts (<see cref="WorldPlacement.Shift"/>) or turns
/// (<see cref="WorldPlacement.Turn"/>). <see cref="Root"/> is the one place every presentation reader of such a row (the
/// stamp pool, the rigid copies, the anchors a camera, light or speaker rides) composes it: the carrier's pose or the
/// row's static frame, then the shift in world axes, then the turn's yaw about the row's local up axis.
/// <para>Presentation float over the values the state mirror presents, interpolated between ticks, so a turntable moves
/// smoothly at any frame rate. The authoritative answer is the fixed-point one
/// (<see cref="WorldPlacementTurn.YawRadiansAt"/>, <see cref="WorldPlacementShift.OffsetAt"/>), which a solid row's
/// colliders take, composed in the same order.</para>
/// </summary>
public static class WorldTurnedPose {
    /// <summary>Returns the presented root of a row: the body it rides (<see cref="WorldAttachedPose.Root"/>) or its static
    /// frame, moved by its shift and turned by its turn.</summary>
    /// <param name="row">The placement row.</param>
    /// <param name="position">The row's static frame position, read only when the row rides no body.</param>
    /// <param name="orientation">The row's static frame orientation, read only when the row rides no body.</param>
    /// <param name="source">The world whose interpolated body poses and state mirror the row reads.</param>
    /// <param name="reads">The holder's lease the shift's members are read through, so a holder that sleeps until a cell
    /// it holds moves wakes when the shift does; <see langword="null"/> reads them through the state mirror alone, for a
    /// reader that holds no lease (an anchor resolved once a frame).</param>
    /// <returns>The row's presented root position and orientation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> or <paramref name="source"/> is
    /// <see langword="null"/>.</exception>
    public static (Vector3 Position, Quaternion Orientation) Root(WorldPlacement row, Vector3 position, Quaternion orientation, IWorldStampSource source, WorldStateLease? reads) {
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: source);

        if (row.Attach is { } attach) {
            (position, orientation) = WorldAttachedPose.Root(attach: attach, source: source);
        }

        if (row.Shift is { } shift) {
            var mirror = source.StateMirror;

            position += ((reads is not null)
                ? shift.PresentedOffset(source: reads, read: static (lease, scalar) => lease.Scalar(fallback: 0f, scalar: in scalar))
                : shift.PresentedOffset(source: mirror, read: static (state, scalar) => state.Scalar(fallback: 0f, scalar: in scalar)));
        }

        return (position, Turned(mirror: source.StateMirror, orientation: orientation, turn: row.Turn));
    }
    /// <summary>Returns a row's orientation turned by its turn facet.</summary>
    /// <param name="turn">The row's turn facet, or <see langword="null"/> for a row that does not turn.</param>
    /// <param name="orientation">The row's orientation before the turn.</param>
    /// <param name="mirror">The state mirror whose presented values the turn's bindings read.</param>
    /// <returns>The turned orientation; <paramref name="orientation"/> itself for a row that does not turn.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public static Quaternion Turned(WorldPlacementTurn? turn, Quaternion orientation, WorldStateMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        if (turn is null) {
            return orientation;
        }

        var yaw = turn.PresentedYawRadians(source: mirror, read: Presented);

        return Quaternion.Normalize(value: (orientation * Quaternion.CreateFromAxisAngle(axis: Vector3.UnitY, angle: ((float)yaw))));
    }

    // A member's presented value at full precision: a binding's presented number, which a long-running clock needs in
    // double to keep its fraction, else the literal.
    private static double Presented(WorldStateMirror mirror, BindableScalar scalar, double fallback) {
        if (scalar.State is { } binding) {
            return (mirror.TryValue(slot: mirror.SlotOf(binding: in binding, conversion: WorldStateConversion.Number), value: out var value) ? value : fallback);
        }

        return mirror.Scalar(fallback: ((float)fallback), scalar: in scalar);
    }
}
