using Puck.Networking;

namespace Puck.World.Server;

/// <summary>One door a traveller came through: the authority it left, the face it crossed there, and where that authority
/// is reached, which an origin door (<see cref="WorldFaceRoutes.OriginDestination"/>) sets it back out of.</summary>
/// <remarks>The address is the one every remote destination is reached by: an endpoint and the namespace the authority
/// answering there must prove (<see cref="WorldRemoteAuthority"/>). The endpoint is only where to dial; whatever answers
/// there is held to <paramref name="Authority"/> at the handshake, so a wrong or forged endpoint reaches no other
/// world. And the world it reaches lands the traveller as a return only if it sent it
/// (<see cref="WorldTransferReservationRequest.ReturnsToOrigin"/>).</remarks>
/// <param name="Authority">The authenticated namespace of the authority the traveller left
/// (<see cref="WorldTransferReservationRequest.SourceAuthority"/>).</param>
/// <param name="Door">The face it crossed there, <c>&lt;placementId&gt;/&lt;face&gt;</c>
/// (<see cref="WorldTransferReservationRequest.Border"/> of a portal crossing).</param>
/// <param name="Endpoint">The <c>host:port</c> that authority said it is reached at when it sent the traveller
/// (<see cref="WorldTransferReservationRequest.SourceEndpoint"/>), or <see langword="null"/> for one that listens
/// nowhere, which only a world in the same host reaches.</param>
[WireRecord]
public readonly partial record struct WorldTravelOrigin(
    [WireSent(Cap = WireLimits.MaxStringBytes)] string Authority,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string Door,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? Endpoint = null
) {
    /// <inheritdoc/>
    public override string ToString() => ((Endpoint is { } endpoint) ? $"{Authority}:{Door}@{endpoint}" : $"{Authority}:{Door}");
}
/// <summary>A traveller's way back: the doors it came through, first to last, held on its mobility identity
/// (<see cref="WorldMobilityIdentity.Origins"/>) so it travels with the traveller to every authority and into every
/// checkpoint. It is recorded state, changed only where a destination lands a traveller (<see cref="Arrive"/>), so a
/// replay that lands the same crossings holds the same way.</summary>
/// <remarks>The way is loop-free: arriving in a world it names ends every trip taken from there, so a traveller that
/// comes back by any route (an origin door, a fixed door, a seam, a pose) holds only the way to where it stands, and
/// the first door is the one it left its first world by. A way longer than <see cref="MaxDepth"/> forgets its oldest
/// doors after that first one.</remarks>
/// <param name="Doors">The doors, first to last. Never empty: a traveller with no way back carries no record.</param>
[WireRecord]
public sealed partial record WorldTravelOrigins([WireSent(Cap = WorldTravelOrigins.MaxDepth)] IReadOnlyList<WorldTravelOrigin> Doors) {
    /// <summary>The most doors a way holds: a representation bound on what a traveller carries across every crossing.</summary>
    public const int MaxDepth = 16;

    /// <summary>Gets the door the traveller last came through, where an origin door sets it back down, or
    /// <see langword="null"/> for a record a peer sent empty.</summary>
    public WorldTravelOrigin? Last => ((Doors.Count > 0) ? Doors[(Doors.Count - 1)] : null);

    /// <summary>Returns the way a traveller holds once it lands at <paramref name="here"/>. Landing in a world the way
    /// names ends the way before that world's door; otherwise a crossing through a door adds the door it came through, and
    /// any other arrival (a seam, a pose, a join) adds nothing.</summary>
    /// <param name="held">The way the traveller carried, or <see langword="null"/> for none.</param>
    /// <param name="here">The authority it lands at.</param>
    /// <param name="from">The authority it left.</param>
    /// <param name="door">The face it crossed there for a portal crossing, or <see langword="null"/> for any other.</param>
    /// <param name="endpoint">Where the authority it left is reached, as that authority said, or <see langword="null"/>
    /// for one that listens nowhere.</param>
    /// <returns>The way it holds here, or <see langword="null"/> for none.</returns>
    public static WorldTravelOrigins? Arrive(WorldTravelOrigins? held, string here, string from, string? door, string? endpoint = null) {
        var doors = (held?.Doors ?? []);

        for (var index = 0; (index < doors.Count); index++) {
            if (string.Equals(a: doors[index].Authority, b: here, comparisonType: StringComparison.Ordinal)) {
                return ((index == 0) ? null : new WorldTravelOrigins(Doors: [.. doors.Take(count: index)]));
            }
        }
        if ((door is null) || string.Equals(a: from, b: here, comparisonType: StringComparison.Ordinal)) {
            return ((doors.Count > 0) ? held : null);
        }

        var kept = ((doors.Count < MaxDepth) ? doors : [doors[0], .. doors.Skip(count: ((doors.Count - MaxDepth) + 2))]);

        return new WorldTravelOrigins(Doors: [.. kept, new WorldTravelOrigin(Authority: from, Door: door, Endpoint: endpoint)]);
    }

    /// <inheritdoc/>
    public bool Equals(WorldTravelOrigins? other) => ((other is not null) && Doors.SequenceEqual(second: other.Doors));
    /// <inheritdoc/>
    public override int GetHashCode() {
        var hash = new HashCode();

        foreach (var door in Doors) {
            hash.Add(value: door);
        }

        return hash.ToHashCode();
    }
    /// <inheritdoc/>
    public override string ToString() => string.Join(separator: ",", values: Doors);
}
