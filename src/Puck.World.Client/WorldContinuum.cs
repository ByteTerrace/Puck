using System.Numerics;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World.Client;

/// <summary>
/// The read side of the seamless world continuum. It resolves a seat's CAS-published authority claim into the boot
/// presentation frame, whether the claimed entity is local, directly adjacent, or a compiler-derived corner peer.
/// Every seat-facing consumer uses this one mapping instead of inventing local/remote presentation rules.
/// </summary>
public sealed class WorldContinuum(WorldClient client, WorldSeatAuthorityRouter routes, IWorldAdjacencySource adjacencies, WorldPerceptionAnchor? perception = null) {
    private readonly WorldClient m_client = (client ?? throw new ArgumentNullException(paramName: nameof(client)));
    private readonly WorldPerceptionAnchor? m_perception = perception;

    /// <summary>Gets the latest simulation tick the boot client has received.</summary>
    public ulong Tick => m_client.Tick;
    /// <summary>Returns the latest simulation tick delivered of the world a seat is presented in: the tick of the
    /// authority it is presented in elsewhere (<see cref="PresentedElsewhere"/>), else the boot client's
    /// <see cref="Tick"/>.</summary>
    /// <param name="slot">The seat's slot.</param>
    /// <returns>The tick of the world the seat sees.</returns>
    public ulong PresentedTick(int slot) => ((PresentedElsewhere(slot: slot) is { } endpoint) ? endpoint.Mirror.Tick : m_client.Tick);
    private readonly WorldSeatAuthorityRouter m_routes = (routes ?? throw new ArgumentNullException(paramName: nameof(routes)));
    private readonly IWorldAdjacencySource m_adjacencies = (adjacencies ?? throw new ArgumentNullException(paramName: nameof(adjacencies)));
    private readonly WorldAuthorityRoute?[] m_selectedRoutes = new WorldAuthorityRoute?[WorldSeatBindings.SeatCount];
    private readonly string?[] m_selectedProjectionNames = new string?[WorldSeatBindings.SeatCount];
    private readonly Vector3[] m_lastPositions = new Vector3[WorldSeatBindings.SeatCount];
    private readonly bool[] m_hasLastPosition = new bool[WorldSeatBindings.SeatCount];
    private readonly WorldAuthorityRoute?[] m_frameRoutes = new WorldAuthorityRoute?[WorldSeatBindings.SeatCount];
    private readonly WorldAuthorityEndpoint?[] m_frameElsewhere = new WorldAuthorityEndpoint?[WorldSeatBindings.SeatCount];

    private bool m_inFrame;
    private int m_frameRouteRevision;
    private int m_presentationRevision;

    /// <summary>Presentation rebuild watch for the complete local seat-route table.</summary>
    public int Revision => (m_inFrame ? m_frameRouteRevision : m_routes.Revision);
    /// <summary>The revision of the routes and presentation frames pinned by <see cref="BeginFrame"/>.</summary>
    public int PresentationRevision => m_presentationRevision;

    /// <summary>Pins each seat's route and choice of presentation frame until <see cref="EndFrame"/>, so delivery
    /// threads cannot change them between the boot program's emission and its camera dress. Called on the frame thread.</summary>
    public void BeginFrame() {
        m_frameRouteRevision = m_routes.Revision;
        for (var slot = 0; (slot < m_frameRoutes.Length); slot++) {
            var route = m_routes.TryRoute(slot: slot);
            var elsewhere = ResolvePresentedElsewhere(route: route);

            if (!ReferenceEquals(objA: route, objB: m_frameRoutes[slot]) || !ReferenceEquals(objA: elsewhere, objB: m_frameElsewhere[slot])) {
                m_presentationRevision++;
            }
            m_frameRoutes[slot] = route;
            m_frameElsewhere[slot] = elsewhere;
        }
        m_inFrame = true;
    }
    /// <summary>Ends the frame-thread capture's pinned route reads.</summary>
    public void EndFrame() => m_inFrame = false;

    // Whether an adjacency of the boot document that presents its neighbour joined to it projects the authority: a seat
    // routed there stays in the boot frame. An edge authored apart (WorldAdjacencyPresentation.Apart) projects no seat.
    private bool ProjectionExists(IReadOnlyList<WorldAdjacencyProjection> projections, string authority, string? documentId) {
        foreach (var projection in projections) {
            if (PresentsApart(name: projection.Name)) {
                continue;
            }

            if (string.Equals(
                a: projection.Neighbour.Authority,
                b: authority,
                comparisonType: StringComparison.Ordinal
            ) && string.Equals(
                a: projection.Neighbour.Definition.DocumentId,
                b: documentId,
                comparisonType: StringComparison.Ordinal
            )) {
                return true;
            }
        }

        return false;
    }
    private bool PresentsApart(string name) =>
        (WorldDefinitionRows.FindAdjacency(adjacencies: m_client.Definition.Adjacencies, name: name)?.Presentation == WorldAdjacencyPresentation.Apart);
    private float ProjectionScore(int? seatSlot, string projectionName, Vector3 position) {
        if (seatSlot is not { } slot) {
            return 0f;
        }
        if (string.Equals(
            a: m_selectedProjectionNames[slot],
            b: projectionName,
            comparisonType: StringComparison.Ordinal
        )) {
            return -1f;
        }
        return (m_hasLastPosition[slot]
            ? Vector3.DistanceSquared(
                value1: m_lastPositions[slot],
                value2: position
            )
            : 0f
        );
    }
    private void Remember(int? seatSlot, Vector3 position, string? projectionName) {
        if (seatSlot is not { } slot) {
            return;
        }
        m_lastPositions[slot] = position;
        m_hasLastPosition[slot] = true;
        m_selectedProjectionNames[slot] = projectionName;
    }
    private bool TryResolve(WorldAuthorityRoute route, float interpolationAlpha, int? seatSlot, out Vector3 position, out Quaternion orientation) {
        ArgumentNullException.ThrowIfNull(argument: route);
        if (
            (seatSlot is { } slot) &&
            !ReferenceEquals(
            objA: m_selectedRoutes[slot],
            objB: route
        )
        ) {
            m_selectedRoutes[slot] = route;
            m_selectedProjectionNames[slot] = null;
        }
        var authority = route.Endpoint.Authority;
        var entity = route.Entity;

        // A seat that rides a body of another authority is framed through that body, which the authority delivers
        // with the rider's own (EntitySnapshot.Mount); in the boot authority the perception anchor has already chosen.
        var mirrored = m_client.Mirrors(endpoint: route.Endpoint);

        if ((seatSlot is not null) && !mirrored && route.Endpoint.TryMount(rider: in entity, mount: out var ridden)) {
            entity = ridden;
        }

        var entityIndex = entity.Index;

        if (authority.Length > 0) {
            if (mirrored) {
                if (
                    WorldBodiesLimits.IsBodyIndex(index: entityIndex) &&
                    m_client.IsActive(index: entityIndex) &&
                    (m_client.EntityAddress(index: entityIndex) == entity)
                ) {
                    position = m_client.Position(index: entityIndex);
                    orientation = m_client.Orientation(index: entityIndex);
                    Remember(
                        position: position,
                        projectionName: null,
                        seatSlot: seatSlot
                    );
                    return true;
                }

                // A committed route seed may arrive before the boot client's next ordinary snapshot. It is already
                // expressed in the boot authority's frame, so no adjacency mapping is necessary.
                if (route.Endpoint.TryEntityPose(
                    entity: in entity,
                    orientation: out orientation,
                    position: out position
                )) {
                    Remember(
                        position: position,
                        projectionName: null,
                        seatSlot: seatSlot
                    );
                    return true;
                }
            }

            using var read = m_adjacencies.Visuals();
            var projections = read.Projections;
            // Prefer the same pinned neighbour image that emits the visible avatar. Camera and body therefore use
            // one generation-addressed record rather than two independently arriving copies of the same authority.
            var foundProjection = false;
            var bestProjectionName = string.Empty;
            var bestPosition = default(Vector3);
            var bestOrientation = Quaternion.Identity;
            var bestScore = float.PositiveInfinity;

            foreach (var projection in projections) {
                var neighbour = projection.Neighbour;

                if (
                    !string.Equals(
                        a: neighbour.Definition.DocumentId,
                        b: route.Endpoint.Definition.DocumentId,
                        comparisonType: StringComparison.Ordinal
                    ) ||
                    (((uint)entityIndex) >= ((uint)neighbour.EntityCapacity)) ||
                    !neighbour.IsEntityActive(index: entityIndex) ||
                    (neighbour.EntityAddress(index: entityIndex) != entity)
                ) {
                    continue;
                }

                // A remote mirror owns its snapshot arrival clock. Reusing the boot world's fixed-step fraction here
                // makes every asynchronously arriving neighbour snapshot jump backward before advancing again.
                var alpha = neighbour.InterpolationAlpha;
                var neighbourPosition = WorldPoseInterpolation.Position(
                    previous: neighbour.PreviousPosition(index: entityIndex),
                    current: neighbour.CurrentPosition(index: entityIndex),
                    alpha: alpha
                );
                var neighbourOrientation = WorldPoseInterpolation.Orientation(
                    previous: neighbour.PreviousOrientation(index: entityIndex),
                    current: neighbour.CurrentOrientation(index: entityIndex),
                    alpha: alpha
                );
                var mapped = WorldAdjacencySceneEmitter.MapPoseIntoSource(
                    position: neighbourPosition,
                    orientation: neighbourOrientation,
                    path: projection.Path
                );
                var score = ProjectionScore(
                    seatSlot: seatSlot,
                    projectionName: projection.Name,
                    position: mapped.Position
                );

                if (
                    !foundProjection ||
                    (score < bestScore)
                ) {
                    foundProjection = true;
                    bestScore = score;
                    bestProjectionName = projection.Name;
                    bestPosition = mapped.Position;
                    bestOrientation = mapped.Orientation;
                }
            }
            if (foundProjection) {
                position = bestPosition;
                orientation = bestOrientation;
                Remember(
                    position: position,
                    projectionName: bestProjectionName,
                    seatSlot: seatSlot
                );
                return true;
            }

            // Until that shared neighbour record catches up, the route endpoint carries the final writer's exact
            // commit-time pose. This closes the handoff interval without inventing or extrapolating state.
            if (route.Endpoint.TryEntityPose(
                entity: in entity,
                orientation: out var routedOrientation,
                position: out var routedPosition
            )) {
                // A directly connected authority running this same document already speaks the presentation frame;
                // requiring an adjacency path here would discard a valid live pose merely because no coordinate
                // conversion is necessary. Different documents still require the authored adjacency isometry below.
                if (string.Equals(
                    a: route.Endpoint.Definition.DocumentId,
                    b: m_client.Definition.DocumentId,
                    comparisonType: StringComparison.Ordinal
                )) {
                    position = routedPosition;
                    orientation = routedOrientation;
                    Remember(
                        position: position,
                        projectionName: null,
                        seatSlot: seatSlot
                    );
                    return true;
                }
                foundProjection = false;
                bestProjectionName = string.Empty;
                bestScore = float.PositiveInfinity;
                foreach (var projection in projections) {
                    if (
                        !string.Equals(
                        a: projection.Neighbour.Authority,
                        b: authority,
                        comparisonType: StringComparison.Ordinal
                    ) ||
                        !string.Equals(
                        a: projection.Neighbour.Definition.DocumentId,
                        b: route.Endpoint.Definition.DocumentId,
                        comparisonType: StringComparison.Ordinal
                    )
                    ) {
                        continue;
                    }

                    var mapped = WorldAdjacencySceneEmitter.MapPoseIntoSource(
                        position: routedPosition,
                        orientation: routedOrientation,
                        path: projection.Path
                    );
                    var score = ProjectionScore(
                        seatSlot: seatSlot,
                        projectionName: projection.Name,
                        position: mapped.Position
                    );

                    if (
                        !foundProjection ||
                        (score < bestScore)
                    ) {
                        foundProjection = true;
                        bestScore = score;
                        bestProjectionName = projection.Name;
                        bestPosition = mapped.Position;
                        bestOrientation = mapped.Orientation;
                    }
                }
                if (foundProjection) {
                    position = bestPosition;
                    orientation = bestOrientation;
                    Remember(
                        position: position,
                        projectionName: bestProjectionName,
                        seatSlot: seatSlot
                    );
                    return true;
                }
            }
        }

        position = default;
        orientation = Quaternion.Identity;
        return false;
    }

    /// <summary>The world a seat is presented in when it is not the boot presentation: its routed authority, when that
    /// authority is not the one the boot presentation mirrors and no adjacency relates it to the boot world, so nothing
    /// maps the seat into the boot frame. The seat's view then draws that authority's own scene, from its own delivered
    /// definition and state, even when it runs the boot document: the boot frame draws the boot authority's bodies,
    /// machines and state, never another authority's. <see langword="null"/> while the seat is presented in the boot
    /// frame.</summary>
    /// <param name="slot">The seat's slot.</param>
    /// <returns>The routed endpoint the seat is presented in, or <see langword="null"/>.</returns>
    public WorldAuthorityEndpoint? PresentedElsewhere(int slot) => (m_inFrame
        ? m_frameElsewhere[slot]
        : ResolvePresentedElsewhere(route: m_routes.TryRoute(slot: slot)));
    /// <summary>Resolves how a seat's presentation frame relates to the frame of the world it is routed to, which is the
    /// frame it edits in: the same frame for a seat presented in its own world (the boot world, or the scene of a world it
    /// is presented elsewhere in), or the path of the adjacency projection its
    /// pose is presented through in the boot frame, whose isometry (<see cref="WorldAdjacencyPath"/>) carries a point from
    /// the frame the seat sees into its world's own.</summary>
    /// <param name="slot">The seat's slot.</param>
    /// <param name="path">The projection's path, or <see langword="null"/> when the two frames are one.</param>
    /// <returns><see langword="false"/> when the seat is routed to another document through no projection this
    /// presentation holds, so nothing relates what it sees to the world it edits.</returns>
    public bool TryEditingPath(int slot, out IReadOnlyList<WorldAdjacencyFramePair>? path) {
        path = null;

        if (
            ((m_inFrame ? m_frameRoutes[slot] : m_routes.TryRoute(slot: slot))?.Endpoint is not { } endpoint) ||
            (PresentedElsewhere(slot: slot) is not null)
        ) {
            return true;
        }

        var authority = endpoint.Authority;

        if (
            (authority.Length == 0) ||
            m_client.Mirrors(endpoint: endpoint)
        ) {
            return true;
        }

        if (m_selectedProjectionNames[slot] is { } name) {
            using var read = m_adjacencies.Visuals();
            foreach (var projection in read.Projections) {
                if (
                    string.Equals(a: projection.Name, b: name, comparisonType: StringComparison.Ordinal) &&
                    string.Equals(a: projection.Neighbour.Authority, b: authority, comparisonType: StringComparison.Ordinal)
                ) {
                    path = projection.Path;

                    return true;
                }
            }
        }

        return false;
    }

    private WorldAuthorityEndpoint? ResolvePresentedElsewhere(WorldAuthorityRoute? route) {
        if (route?.Endpoint is not { } endpoint) {
            return null;
        }
        var authority = endpoint.Authority;
        using var read = m_adjacencies.Visuals();

        if (
            (authority.Length == 0) ||
            m_client.Mirrors(endpoint: endpoint) ||
            ProjectionExists(
                authority: authority,
                documentId: endpoint.Definition.DocumentId,
                projections: read.Projections
            )
        ) {
            return null;
        }

        return endpoint;
    }

    /// <summary>Resolves the pose a seat perceives from, in the frame it is presented in: the boot frame, or the frame of
    /// the world it is presented in elsewhere (<see cref="PresentedElsewhere"/>), where its routed authority's own pose
    /// needs no mapping. A seat possessing another body of the boot world (<see cref="WorldPerceptionAnchor.Possessed"/>)
    /// perceives from that body.</summary>
    /// <param name="slot">The seat's slot.</param>
    /// <param name="interpolationAlpha">The boot frame's interpolation fraction.</param>
    /// <param name="position">The pose's position, when this returns <see langword="true"/>.</param>
    /// <param name="orientation">The pose's orientation, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the seat's entity has a pose in the frame it is presented in.</returns>
    public bool TryResolvePresentedSeatPose(int slot, float interpolationAlpha, out Vector3 position, out Quaternion orientation) {
        if (PresentedElsewhere(slot: slot) is not { } endpoint) {
            return TryResolvePossessedPose(
                orientation: out orientation,
                position: out position,
                slot: slot
            ) || TryResolveSeatPose(
                interpolationAlpha: interpolationAlpha,
                orientation: out orientation,
                position: out position,
                slot: slot
            );
        }

        var entity = FramedEntity(endpoint: endpoint, slot: slot);

        // Interpolated as the world's own scene draws the body, so the seat's camera moves every frame, not at each
        // snapshot the world delivers.
        if (!endpoint.TryPresentedEntityPose(
            entity: in entity,
            orientation: out orientation,
            position: out position
        )) {
            return false;
        }

        Remember(
            position: position,
            projectionName: null,
            seatSlot: slot
        );

        return true;
    }
    /// <summary>Returns the index of the body seat <paramref name="slot"/> is framed through, in the world it is
    /// presented in: the body its route names in the world it is presented in elsewhere (or the body it rides there),
    /// else the body its perception anchor perceives in the boot world. A read of the framed body's registers (its live
    /// scale) binds this index against that world's state.</summary>
    /// <param name="slot">The seat's slot.</param>
    /// <returns>The framed body's 0-based index in the world the seat is presented in.</returns>
    public int FramedBody(int slot) => ((PresentedElsewhere(slot: slot) is { } endpoint)
        ? FramedEntity(endpoint: endpoint, slot: slot).Index
        : (m_perception?.PerceivedBody(slot: slot) ?? slot));
    // A rider is framed through the body it rides, as a seat in the boot world is framed through the body it possesses:
    // the authority delivers the ridden body with the rider's own (EntitySnapshot.Mount).
    private WorldEntityAddress FramedEntity(WorldAuthorityEndpoint endpoint, int slot) {
        var entity = Route(slot: slot).Entity;

        return (endpoint.TryMount(rider: in entity, mount: out var mount) ? mount : entity);
    }
    // Possession means possession (WorldPerceptionAnchor): a seat whose control set omits its own body and names another
    // body (Free Cam's camera body, a driven body) perceives from that body. The anchor's indices are the boot authority's,
    // whose grant table it reads, so the swap holds while the seat is routed to the boot authority; the seat's own route
    // still places its avatar (TryResolveSeatPose).
    private bool TryResolvePossessedPose(int slot, out Vector3 position, out Quaternion orientation) {
        var body = (m_perception?.Possessed(slot: slot) ?? -1);

        if (
            (body < 0) ||
            !WorldBodiesLimits.IsBodyIndex(index: body) ||
            !m_client.IsActive(index: body) ||
            !m_client.Mirrors(endpoint: Route(slot: slot).Endpoint)
        ) {
            position = default;
            orientation = Quaternion.Identity;

            return false;
        }

        position = m_client.Position(index: body);
        orientation = m_client.Orientation(index: body);

        return true;
    }
    /// <summary>Whether a locally followed seat owns the primary rendering of this exact traveler.</summary>
    public bool IsFollowed(in WorldEntityAddress entity) {
        if (!m_inFrame) {
            return m_routes.Claims(entity: in entity);
        }
        foreach (var route in m_frameRoutes) {
            if (route?.Entity == entity) {
                return true;
            }
        }
        return false;
    }
    public WorldAuthorityRoute Route(int slot) => (m_inFrame
        ? (m_frameRoutes[slot] ?? throw new InvalidOperationException(message: $"Seat {slot} has no authority route in this frame."))
        : m_routes.Route(slot: slot));
    /// <summary>Resolves the claimed entity's interpolated pose into the boot presentation frame; a seat presented
    /// elsewhere (<see cref="PresentedElsewhere"/>) has none there.</summary>
    public bool TryResolveSeatPose(int slot, float interpolationAlpha, out Vector3 position, out Quaternion orientation) =>
        TryResolve(
            route: Route(slot: slot),
            interpolationAlpha: interpolationAlpha,
            seatSlot: slot,
            position: out position,
            orientation: out orientation
        );
}
