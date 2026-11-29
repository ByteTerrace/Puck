using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>A kit's mount facet: where the participant driving a body of this kit rides. While a participant's control
/// set names the body and leaves its own body out, the participant's own body takes <paramref name="Seat"/> in the
/// driven body's frame every tick in place of its own motion, so it goes wherever the driven body goes, across an
/// adjacency included. When the set dissolves it stands at <paramref name="Exit"/> and moves on its own again. A kit
/// without the facet carries no one: a participant driving such a body leaves its own body where it stood.</summary>
/// <param name="Seat">Where the rider's origin is held, in the driven body's own axes at full scale.</param>
/// <param name="Exit">Where the rider's origin is set down when it stops driving, in the same axes.</param>
/// <param name="Board">Optional interaction and reach for boarding the body.</param>
/// <param name="Camera">The camera program a seat takes in place of <c>views.seatRig</c> while it rides or drives a
/// body of this kit: a program of the <c>views</c> section, framed about the ridden body. Its orbit is the one the
/// seat's look steers, so it reaches an <c>orbit</c> op as the seat rig does. Absent keeps the seat rig.</param>
public sealed record WorldMount(
    DocumentVector3 Seat,
    DocumentVector3 Exit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldMountBoard? Board = null,
    [property: DocumentText("a camera program name")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Camera = null
);
/// <summary>The reach and input policy for boarding a body.</summary>
/// <param name="Radius">Positive reach in world units at full scale.</param>
/// <param name="Interaction">Optional input edges for composing and releasing this route.</param>
/// <param name="Distance">Metric for measuring the route's reach.</param>
public sealed record WorldMountBoard(float Radius, WorldRouteInteraction? Interaction = null, WorldRouteDistance? Distance = null);
/// <summary>The one-time fixed-point compilation of a kit's <see cref="WorldMount"/> facet.</summary>
/// <param name="Seat">The compiled seat point.</param>
/// <param name="Exit">The compiled exit point.</param>
/// <param name="Board">The authored boarding policy.</param>
/// <param name="BoardRadius">The boarding distance at full scale; zero with no channel.</param>
public readonly record struct FixedWorldMount(FixedVector3 Seat, FixedVector3 Exit, WorldMountBoard? Board, FixedQ4816 BoardRadius) {
    /// <summary>Compiles an authored mount facet.</summary>
    /// <param name="mount">The authored facet.</param>
    /// <returns>The facet in fixed point.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mount"/> is <see langword="null"/>.</exception>
    public static FixedWorldMount Compile(WorldMount mount) {
        ArgumentNullException.ThrowIfNull(argument: mount);

        return new FixedWorldMount(
            Board: mount.Board,
            BoardRadius: ((mount.Board is { } board) ? FixedQ4816.FromDouble(value: board.Radius) : FixedQ4816.Zero),
            Exit: FixedVector3.FromVector3(value: mount.Exit),
            Seat: FixedVector3.FromVector3(value: mount.Seat)
        );
    }
}
