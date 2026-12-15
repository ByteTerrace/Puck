using System.Numerics;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Client;

/// <summary>
/// The world a <see cref="WorldCreationInstances"/> roots its stamps on: the definition it stamps, each entity's live pose and
/// facts, and the state its looks read. The local world's <see cref="WorldClient"/> is one; a session view's
/// <see cref="WorldSessionStampSource"/>, over the destination's mirror, is the other, so a session screen draws its
/// destination's animated, inhabited and attached creations through the same pool the local scene does.
/// </summary>
public interface IWorldStampSource : IWorldCarriers {
    /// <summary>Gets the definition the stamps are registered from.</summary>
    WorldDefinition Definition { get; }
    /// <summary>Gets the state mirror a look's lanes and a body's live scale read.</summary>
    WorldStateMirror StateMirror { get; }

    /// <summary>Returns the version covering every key of a row an attachment reads, including its bound values.</summary>
    /// <param name="row">The row an attachment reads.</param>
    /// <returns>Null when a target may change without a version change, including sources with no journal.</returns>
    ulong? CarrierVersion(string row) => null;

    /// <summary>The contact-sampled size of a solid placement, when the authority publishes one.</summary>
    float? SolidScale(string placementId);

    /// <summary>Gets the static solid field an effector plants against, or <see langword="null"/> when this world
    /// carries none.</summary>
    WorldFieldRead StaticField { get; }
    /// <summary>Gets the presenting seat's guess on its own input for the world this source presents, or
    /// <see langword="null"/> unless the client presents exactly one seat and that seat's body is in this world
    /// (<see cref="WorldClient.SeatGuessAt"/>). A stamp pool reads it into its guess layer alone
    /// (<see cref="WorldCreationInstances.GuessOverlay"/>).</summary>
    IWorldSeatGuess? SeatGuess => null;
    /// <summary>Gets the journal of the entities whose presented inputs moved, a frame at a time, its rows the entity
    /// indices: an entity's <see cref="Position"/>, <see cref="Orientation"/>, <see cref="PoseEpoch"/>,
    /// <see cref="EntityAddress"/>, <see cref="Carries"/>, <see cref="Facts"/> or <see cref="IsActive"/> answers
    /// differently only on a frame that names it, so a consumer holding a cursor visits only the entities that changed
    /// since it last looked. <see langword="null"/>, the default, for a source that keeps none: its consumer asks every
    /// entity it draws each frame.</summary>
    Puck.Abstractions.Gpu.GpuRowChanges? BodyChanges => null;
    /// <summary>Gets the serial of the latest frame <see cref="BodyChanges"/> holds, which a consumer collects
    /// through; zero for a source that keeps no journal.</summary>
    long BodyChangesSerial => 0L;
    /// <summary>Gets the journal of the entities whose drawn creation may have moved, a frame at a time, its rows the
    /// entity indices: an entity's <see cref="IsActive"/>, <see cref="Look"/>, <see cref="Wears"/>,
    /// <see cref="PlacementId"/> or occupant (<see cref="EntityAddress"/>'s generation) answers differently only on a
    /// frame that names it, so a consumer resolving what each body wears asks again only for the bodies it names.
    /// <see langword="null"/>, the default, for a source that keeps none: its consumer resolves every body whenever any
    /// may have moved.</summary>
    Puck.Abstractions.Gpu.GpuRowChanges? AppearanceChanges => null;
    /// <summary>Gets the serial of the latest frame <see cref="AppearanceChanges"/> holds, which a consumer collects
    /// through; zero for a source that keeps no journal.</summary>
    long AppearanceChangesSerial => 0L;
    /// <summary>Gets the number of entity slots the source holds: the highest body a delivery named, rounded up as the
    /// source grows with its world. An entity past it is inactive.</summary>
    int EntityCapacity { get; }

    /// <summary>Appends the index of every active entity, in ascending order, so a consumer that visits each active
    /// entity never asks every index of the capacity. The default, for a source that keeps no list of them, asks every
    /// index below <see cref="EntityCapacity"/>.</summary>
    /// <param name="bodies">The list the indices are appended to.</param>
    void CopyActiveBodies(List<int> bodies) {
        ArgumentNullException.ThrowIfNull(argument: bodies);

        for (var index = 0; (index < EntityCapacity); index++) {
            if (IsActive(index: index)) {
                bodies.Add(item: index);
            }
        }
    }

    /// <summary>Gets an entity's entity-and-generation address, which a follower reseeds on when it changes.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The address.</returns>
    WorldEntityAddress EntityAddress(int index);
    /// <summary>Gets the compiled collider of an entity's kit (<see cref="WorldKit.Collider"/>): the volumes the authority
    /// resolves the body's contact with, in the body's frame at unit scale.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The collider, or <see langword="null"/> for an entity whose kit authors none.</returns>
    FixedWorldCollider? Collider(int index);
    /// <summary>Gets an entity's latest fact mask.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The facts.</returns>
    BodyFacts Facts(int index);
    /// <summary>Determines whether an entity is active this frame.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns><see langword="true"/> when the entity is drawn.</returns>
    bool IsActive(int index);
    /// <summary>Gets the look an entity wears.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The resolved look.</returns>
    WorldLook Look(int index);
    /// <summary>Gets the attachment cases an entity's look composes it with, as the authority delivered them
    /// (<c>EntitySnapshot.Wears</c>): one case index per choice of the look, -1 for none.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The cases; empty for a look with no choices, or from a source that delivers none, whose bodies wear their
    /// look's creation alone.</returns>
    ReadOnlySpan<short> Wears(int index) => default;
    /// <summary>Gets one more each time an entity's delivered <see cref="Wears"/> moved, so a reader that composed what
    /// they picked asks again only once it moves; zero for a source that delivers none.</summary>
    int WearsRevision => 0;
    /// <summary>Gets an entity's presented orientation.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The orientation.</returns>
    Quaternion Orientation(int index);
    /// <summary>Gets the placement an entity inhabits.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The placement id, or <see langword="null"/> when the entity inhabits none.</returns>
    string? PlacementId(int index);
    /// <summary>Gets an entity's pose epoch, which moves when its pose is discontinuous (it became active or
    /// teleported), so a follower seeds rather than eases across the jump.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The epoch.</returns>
    int PoseEpoch(int index);
    /// <summary>Reads cumulative travel at the displayed pose, or null for a pose measured locally.</summary>
    WorldBodyTravel? Travel(int index) => null;

    /// <summary>Gets the in-place portal crossings each entity has made
    /// (<see cref="EntityContinuityKind.Carry"/>): a consumer that latched a world-space pose for an entity at one
    /// crossing count carries it to the current count rather than seeing a jump.</summary>
    WorldPoseCarries Carries { get; }

    /// <summary>Gets an entity's presented position.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The position.</returns>
    Vector3 Position(int index);
}
