using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldInstanceHost {
    private static void CloseAdjacency(WorldInstance instance, in WorldAdjacencyFaceHit hit, string reason) {
        CloseAdjacencyEdge(
            instance: instance,
            adjacencyName: hit.Adjacency.Name.Value,
            onUnavailable: hit.Adjacency.OnUnavailable,
            seat: hit.Seat,
            frame: hit.Frame,
            boundaryPoint: hit.Frame.PointAt(
                u: hit.SeamU,
                v: hit.SeamV
            ),
            reason: reason
        );
    }
    // A drain-time refusal against an adjacency border, routed back to that border's own authored treatment.
    // A portal crossing its destination refused for good, or could not start, does what the door authors
    // (WorldPlacementPortal.OnRefused). Pass leaves each member where its own motion took it. Mirror takes the door's
    // self route: each member steps back out of the face it walked into, turned about, into the room it left, and is
    // held from the face (PortalOccupancy.Refuse) until it stands clear of it, the face a mirror for it meanwhile without
    // asking the destination again (ScanPortalFace). A portal transfer's border is "<placement>/<face>"; an adjacency's
    // carries its counterpart, and a verb's transfer has no source frame. A return to the travellers' origin that origin
    // refused for good, or that never reached it, takes the origin door's fallback first, as a traveller with no way back
    // does, so a gone or unreachable origin never strands one; only a door with no fallback does what OnRefused says.
    private void ReturnRefusedPortalCrossing(in PendingTransfer transfer, IReadOnlyList<int> members) {
        if (
            (transfer.Origin is { } origin) &&
            (origin.Portal.FallbackDoor() is { } fallback) &&
            m_instances.TryGetValue(key: transfer.SourceInstance, value: out var source) &&
            ReferenceEquals(objA: source, objB: (transfer.Source ?? source))
        ) {
            if (m_narration.HasNarrationSink) {
                m_narration.Narrate(
                    channel: "world.portal",
                    text: $"[world.portal: '{source.Name}'/{origin.Placement.Id}/{origin.Face.Face} transfer={transfer.TransferId} could not go back the way it came; it takes the door's fallback '{fallback.Destination}']"
                );
            }
            ResolveAndEnqueueCoalescedTransfers(
                hits: [.. members.Select(selector: slot => origin with { Portal = fallback, Seat = slot })],
                instance: source
            );

            return;
        }
        if (
            (transfer.OnRefused != WorldPortalRefusal.Mirror) ||
            (transfer.AdjacencyCounterpart is not null) ||
            (transfer.SourceFrame is null) ||
            (transfer.Border.LastIndexOf(value: '/') is not (> 0 and var cut)) ||
            !m_instances.TryGetValue(
            key: transfer.SourceInstance,
            value: out var instance
        ) ||
            (instance is null)
        ) {
            return;
        }

        var placementId = transfer.Border[..cut];
        var faceName = transfer.Border[(cut + 1)..];

        foreach (var slot in members) {
            instance.PortalOccupancy.Refuse(faceName: faceName, placementId: placementId, seat: slot);
        }

        var frame = transfer.SourceFrame.Value;

        MoveInPlace(
            border: transfer.Border,
            counterpart: transfer.Border,
            counterpartFrame: in frame,
            members: [.. members],
            source: instance,
            sourceFrame: in frame,
            transferId: transfer.TransferId
        );
    }
    private void CloseAdjacencyAfterRefusal(in PendingTransfer transfer, string reason) {
        if (
            (transfer.AdjacencyCounterpart is null) ||
            (transfer.SourceFrame is not { } frame) ||
            !m_instances.TryGetValue(
            key: transfer.SourceInstance,
            value: out var instance
        ) ||
            (instance is null)
        ) {
            return;
        }

        const string Prefix = "adjacency/";
        var adjacencyName = (transfer.Border.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: Prefix
        )
            ? transfer.Border[Prefix.Length..]
            : transfer.Border
        );
        var onUnavailable = WorldDefinitionRows.FindAdjacency(
            adjacencies: instance.Server.Configuration.Adjacencies,
            name: adjacencyName
        )?.OnUnavailable;

        foreach (var slot in (transfer.FrozenCohortSlots ?? [transfer.SourceSlot])) {
            CloseAdjacencyEdge(
                instance: instance,
                adjacencyName: adjacencyName,
                onUnavailable: onUnavailable,
                seat: slot,
                frame: in frame,
                boundaryPoint: transfer.SourceCrossingPoint,
                reason: reason
            );
        }
    }
    // The authored `unavailable: closed` treatment, applied wherever a crossing fails for good: press the authored
    // channel once and name the refusal, and on a wall clamp the body one raw fixed-point unit inside the boundary it
    // tried to leave through and drop its velocity. Clamping is what makes a wall's refusal terminal — a body left
    // standing beyond the ownership threshold re-satisfies the same edge on the very next scan
    // (WorldAdjacencyRegion.Sweep answers Crossed for a body already outside), so a refusal that does not move it is
    // a refusal per tick.
    //
    // A boundary the body leaves through vertically gets no clamp, because closed terrain has no meaning under a
    // falling body: holding it level at the plane with its velocity dropped leaves it standing on nothing, in mid
    // air, with no way back to the terrain it left. It stays the source authority's problem and keeps falling, which
    // its own floor or kill plane answers for. The clamp would not make the refusal terminal there either — gravity
    // re-crosses the vertical deadband within a few ticks.
    private static void CloseAdjacencyEdge(WorldInstance instance, string adjacencyName, string? onUnavailable, int seat, in WorldFaceFrame frame, FixedVector3 boundaryPoint, string reason) {
        if (instance.Server.Population.EntryBody(index: seat) is not { } body) {
            return;
        }

        if (frame.IsYawOnly) {
            var inward = FixedQ4816.FromRawBits(value: 1L);

            body.Pose(
                position: (boundaryPoint - (frame.Normal * inward)),
                yawRadians: body.FixedYaw,
                pitchRadians: FixedQ4816.Zero,
                rollRadians: FixedQ4816.Zero
            );
            body.SetArrivalVelocity(
                planarVelocity: FixedVector3.Zero,
                verticalVelocity: FixedQ4816.Zero
            );
        }

        body.ClearPendingContinuum();
        var binding = "engine-only";

        if (
            (onUnavailable is { } channel) &&
            body.Channels.TryGetOrdinal(
            name: channel,
            ordinal: out var ordinal
        )
        ) {
            body.PressChannel(
                ordinal: ordinal,
                value: FixedQ4816.One
            );
            binding = $"channel:{channel}";
        }
        if (instance.Server.Output.HasNarrationSink) {
            instance.Server.Output.Narrate(
                channel: "world.adjacency",
                text: $"[world.adjacency: '{instance.Name}/{adjacencyName}' seat {(seat + 1)} CLOSED ({reason}); response={binding}]"
            );
        }
    }
    private WorldAuthorityEndpoint EndpointFor(WorldInstance instance) {
        if (m_authorityEndpoints.TryGetValue(
            key: instance.Name,
            value: out var endpoint
        )) {
            return endpoint;
        }

        endpoint = new WorldAuthorityEndpoint(
            identity: instance.Name,
            definition: () => instance.Server.Configuration,
            submissions: instance.Link,
            observe: instance.Server.AttachSink,
            adjacencies: () => instance.Server.Adjacencies,
            nextInputTick: () => instance.Server.NextInputTick,
            clockOwnedHere: true,
            drivesDevice: index => instance.Server.Engagement.DrivesDevice(bodyIndex: index)
        );
        m_authorityEndpoints[instance.Name] = endpoint;
        return endpoint;
    }
    private WorldAuthorityEndpoint EndpointFor(string identity, WorldRemoteAuthority authority, WorldAuthorityRouteDescription? seed = null) {
        if (m_authorityEndpoints.TryGetValue(
            key: identity,
            value: out var endpoint
        )) {
            if (seed is { } existingSeed) {
                endpoint.SeedRoute(route: in existingSeed);
            }
            return endpoint;
        }

        endpoint = new WorldAuthorityEndpoint(
            identity: identity,
            definition: () => authority.Definition,
            submissions: authority.Link,
            observe: authority.AttachSink,
            adjacencies: static () => null,
            nextInputTick: () => authority.NextInputTick,
            clockOwnedHere: false,
            seed: seed
        );
        m_authorityEndpoints[identity] = endpoint;
        return endpoint;
    }
    private static string TravellerName(int index, int localSeatCount) => ((index < localSeatCount)
        ? $"seat {(index + 1)}"
        : $"body:{index}");
    // Whether the world's own program authors this body, the one pairing a World principal may leave a body under.
    private static bool IsWorldAuthoredBody(WorldServer server, int slot) =>
        ((slot >= server.Population.LocalSeatCount) && !server.Population.IsAdmittedPeer(bodyIndex: slot));
    // Adjacencies are ownership topology, not portal furniture. Every local body is tested against the authored
    // invisible rectangles after its authority step; geometry selects the earliest edge. A genuine equal-parameter
    // junction tie is distributed by a stable hash of the entity generation and authority identity over the sorted
    // eligible edges—not document order. Each body transfers independently, which is what keeps a melee straddling a
    // seam live instead of sweeping unrelated party members through it.
    private void ScanInstanceAdjacencies(WorldInstance instance, bool decides, Dictionary<int, ulong> heldSeats, ReadOnlySpan<int> seats) {
        if (instance.Server.Configuration.Adjacencies is not { Count: > 0 }) {
            return;
        }

        var population = instance.Server.Population;

        AnnounceCrossingHolds(heldSeats: heldSeats, instance: instance);

        var candidates = instance.BoundaryScan.Candidates;

        WorldAdjacencyOwnership.Sweep(
            candidates: candidates,
            held: heldSeats,
            pendingOnly: false,
            seats: seats,
            server: instance.Server
        );

        // A body the scan passed by holds no pending continuum (WorldBoundaryScan), so clearing it is the selected
        // bodies' alone.
        foreach (var seat in seats) {
            if (candidates[seat] is not { Count: > 0 } hits) {
                population.EntryBody(index: seat)?.ClearPendingContinuum();
                continue;
            }
            candidates[seat] = null;
            instance.BoundaryScan.Found(seat: seat);

            // A rider crosses with the body it rides (EnqueueAdjacencyTransfer queues it behind that body), never on
            // its own while that body stands here.
            if ((population.EntryBody(index: seat)?.MountedOn is { } ridden) && population.IsActive(index: ridden)) {
                continue;
            }

            var winner = CrossingWinner(
                authority: instance.Server.AuthorityIdentity,
                generation: population.Generation(index: seat),
                hits: hits,
                seat: seat
            );

            if (
                (population.EntryBody(index: seat)?.PendingContinuum is { } pending) &&
                (pending.BoundaryEvents >= WorldContinuumTrajectory.MaxBoundaryEvents)
            ) {
                var winnerFrame = winner.Frame;

                population.EntryBody(index: seat)!.ClampContinuum(
                    frame: in winnerFrame,
                    seamU: winner.SeamU,
                    seamV: winner.SeamV
                );
                if (instance.Server.Output.HasNarrationSink) {
                    instance.Server.Output.Narrate(
                        channel: "world.adjacency",
                        text: $"[world.adjacency: '{instance.Name}/{winner.Adjacency.Name}' body:{seat} continuum safety-clamped after {pending.BoundaryEvents} boundary events]"
                    );
                }
                continue;
            }

            if (decides) {
                EnqueueAdjacencyTransfer(
                    hit: in winner,
                    instance: instance
                );
            }
        }
    }
    // Narrates each seat a queued or in-flight crossing newly holds, in seat order, once per transfer, and forgets the
    // announcements of this instance's seats no crossing holds any longer: the work follows the holds, never the slots.
    private void AnnounceCrossingHolds(WorldInstance instance, Dictionary<int, ulong> heldSeats) {
        if (m_announcedCrossingHolds.Count != 0) {
            m_releasedCrossingHolds.Clear();
            foreach (var key in m_announcedCrossingHolds.Keys) {
                if (string.Equals(a: key.Instance, b: instance.Name, comparisonType: StringComparison.Ordinal) && !heldSeats.ContainsKey(key: key.Seat)) {
                    m_releasedCrossingHolds.Add(item: key);
                }
            }
            foreach (var key in m_releasedCrossingHolds) { _ = m_announcedCrossingHolds.Remove(key: key); }
        }
        if (heldSeats.Count == 0) {
            return;
        }
        m_heldCrossingOrder.Clear();
        m_heldCrossingOrder.AddRange(collection: heldSeats.Keys);
        m_heldCrossingOrder.Sort();
        foreach (var seat in m_heldCrossingOrder) {
            var heldTransferId = heldSeats[seat];

            if (m_announcedCrossingHolds.TryGetValue(key: (instance.Name, seat), value: out var announcedTransferId) && (announcedTransferId == heldTransferId)) {
                continue;
            }
            m_announcedCrossingHolds[(instance.Name, seat)] = heldTransferId;
            if (instance.Server.Output.HasNarrationSink) {
                instance.Server.Output.Narrate(
                    channel: "world.adjacency",
                    text: $"[world.adjacency: '{instance.Name}' seat {(seat + 1)} crossing HELD (transfer={heldTransferId} is queued or in flight); no further crossing is minted until it resolves]"
                );
            }
        }
    }
    private readonly List<(string Instance, int Seat)> m_releasedCrossingHolds = [];
    private readonly List<int> m_heldCrossingOrder = [];
    // The hit a body crosses by: the earliest crossing parameter, and among equal ones the stable junction seed's
    // choice from the hits in ordinal name order. A method of its own, so the scan makes the selection's closure for a
    // body that crossed something, never once a slot on every tick.
    private static WorldAdjacencyFaceHit CrossingWinner(List<WorldAdjacencyFaceHit> hits, string authority, int seat, int generation) {
        var earliest = hits.Min(selector: static hit => hit.Parameter);
        var eligible = hits.Where(predicate: hit => (hit.Parameter == earliest))
            .OrderBy(
            keySelector: static hit => hit.Adjacency.Name.Value,
            comparer: StringComparer.Ordinal
        )
            .ToArray();

        return eligible[((eligible.Length == 1)
            ? 0
            : (int)(StableJunctionSeed(
                authority: authority,
                entity: seat,
                generation: generation
            ) % ((ulong)eligible.Length))
        )];
    }
    private void ScanInstanceBoundaries(WorldInstance instance) {
        instance.Server.ExecuteAuthorityAction(state: (Host: this, Instance: instance),
            operation: static state => state.Host.ScanInstanceBoundariesCore(instance: state.Instance));
    }
    // An instance driving its own tape takes every crossing from the tape: each recorded in-place crossing re-applies at
    // its own position among the tick's authority inputs (WorldReplaySnapshot.ApplyRecordedTick), as the offline
    // re-drive applies it, and a tape that departs travelers does not drive live (WorldReplayTape.TryBeginDrive). A crossing the scan minted as well would move the body a second time, so a replaying
    // instance's scan still observes every face (its occupancy latch follows the driven bodies and is current when live
    // input returns) but mints nothing.
    // Both scans visit the bodies the instance's boundary scan selects (WorldBoundaryScan): those whose answer at a face
    // can differ from the last scan's.
    private void ScanInstanceBoundariesCore(WorldInstance instance) {
        var decides = (instance.Tape is not { Mode: WorldReplayMode.Replaying });
        var held = HeldCrossingSeats(instance: instance);
        var scan = instance.BoundaryScan;
        var everyBody = scan.Select(held: held, instance: instance);

        ScanInstanceAdjacencies(
            decides: decides,
            heldSeats: held,
            instance: instance,
            seats: scan.Seats
        );
        ScanInstancePortals(
            decides: decides,
            everyBody: everyBody,
            instance: instance
        );
    }

    // One instance's own portal scan: every placement's every portal-carrying face, against every body that can
    // travel (TryTraveller, the set the seam scan reads). Placement/face iteration order is the document's own declared
    // order; body order is ascending 0..Capacity-1 — deterministic within one process run, though this scan's queue
    // sits outside the boot-only replay tape (see m_freshCounters).
    //
    // One winner per seat: a step that crosses two doors resolves to the face with the earliest crossing
    // parameter, tie-broken by the face's own document identity (WorldFaceCrossingClaim), never by
    // dictionary enumeration order.
    //
    // Every surviving edge is gathered into `hits` first, never resolved/enqueued inline, because two
    // different edges in the same scan (two seats entering the same party-travel doorway together, or two
    // independent body-travel doors resolving the same destination/scope key) must land as one transfer
    // with one merged cohort. ResolveAndEnqueueCoalescedTransfers does the grouping once the whole scan is
    // in hand.
    private PortalEdgeHit?[]? m_portalWinners;
    private List<PortalFace>? m_portalFaces;

    // One portal face the scan tests, with whether its door stands closed this tick.
    private readonly record struct PortalFace(WorldPlacement Placement, WorldPlacementFace Face, WorldPlacementPortal Portal, WorldFaceAperture Aperture, bool Closed);

    private void ScanInstancePortals(WorldInstance instance, bool decides, bool everyBody) {
        var seeded = SeedFederatedArrivalOccupancy(instance: instance);

        var definition = instance.Server.Configuration;
        var population = instance.Server.Population;
        var server = instance.Server;
        var catalog = WorldFaceCatalog.For(definition: definition);
        // Every tick scans every instance, so the per-body winners and the faces reuse one buffer each; a scan entered
        // from inside another takes fresh ones.
        var winners = (((m_portalWinners is { } held) && (held.Length >= population.Capacity))
            ? held
            : new PortalEdgeHit?[population.Capacity]);
        var portalFaces = (m_portalFaces ?? []);

        m_portalWinners = null;
        m_portalFaces = null;
        portalFaces.Clear();
        Array.Clear(
            array: winners,
            index: 0,
            length: population.Capacity
        );

        // Every door's closure is read first, since a door that opened or closed since the last scan moves what a body
        // standing still in it answers. Indexed loops: this runs every tick, and enumerating the lists through their
        // interfaces allocates.
        var doors = catalog.PortalDoors(definition: definition);

        for (var index = 0; (index < doors.Count); index++) {
            var (row, face, portal, aperture) = doors[index];
            var placement = definition.Placements[row];
            var closed = ((portal.Open is WorldPlacementResponseCondition.StateCondition open) && !open.Holds(arena: server.Arena, definition: server.Configuration, engineTick: server.CompletedEngineTicks, tick: server.CompletedTick));

            // A routed door leads by the route its cell names this tick, and is closed while it names none; the record
            // is what the door's window session observes (DeclaredSessions), so the two never part.
            if (face.Routes is { } routes) {
                var route = routes.Pick(arena: server.Arena, definition: server.Configuration, engineTick: server.CompletedEngineTicks, tick: server.CompletedTick);

                population.PortalClosures.SetRoute(face: face.Face, placementId: placement.Id, route: route);
                closed |= (route == WorldFaceRoutes.Closed);
                face = WorldFaceRouting.On(face: face, route: route);
                portal = (face.Portal ?? portal);
            }

            population.PortalClosures.Set(closed: closed, face: face.Face, placementId: placement.Id);
            portalFaces.Add(item: new PortalFace(Aperture: aperture, Closed: closed, Face: face, Placement: placement, Portal: portal));
        }
        if (portalFaces.Count != 0) {
            instance.PortalClosures = population.PortalClosures;
        }

        var doorsMoved = instance.BoundaryScan.ClosuresMoved(revision: population.PortalClosures.Revision);
        var seats = ((everyBody || seeded || doorsMoved) ? instance.BoundaryScan.All(capacity: population.Capacity) : instance.BoundaryScan.Seats);

        foreach (var portalFace in portalFaces) {
            ScanPortalFace(
                face: portalFace,
                instance: instance,
                population: population,
                seats: seats,
                winners: winners
            );
        }

        List<PortalEdgeHit>? hits = null;

        foreach (var seat in seats) {
            if (winners[seat] is { } hit) {
                (hits ??= []).Add(item: hit);
            }
        }

        m_portalWinners = winners;
        m_portalFaces = portalFaces;

        if (
            decides &&
            (hits is not null)
        ) {
            ResolveAndEnqueueCoalescedTransfers(
                hits: hits,
                instance: instance
            );
        }
    }
    // One portal face against every body that can travel. The face's geometry is the shared per-revision derivation
    // (WorldFaceCatalog) — the SAME frame rendering draws and arrival maps through, so a rotated or shape-offset door
    // triggers exactly where it is drawn. The region test sweeps the segment from the body's previous scan origin
    // (WorldBody.FixedPreviousPosition) to its current one, so no speed, rate, or motion program can tunnel a body
    // through a face between two samples.
    //
    // A body whose segment's bounds miss the face's bounds grown by the segment (WorldFaceAperture.Box.Reaches) can neither end inside the face
    // nor cross it, so it takes the outside observation without the region test, and only a body that holds a latch
    // somewhere is observed at all: the scan costs a bounds compare per body and face, and a region test only near a
    // face.
    //
    // A door authored `open` fires only while its condition holds: closed, every body reads as outside it, so a body that
    // stands in it when it closes keeps the side it is on and a body walking into it meets the frame alone. A door's
    // `gate` reads the traveller's own cell of its row once a crossing fires; a body it refuses passes the frame without
    // crossing, and its latch keeps that one crossing from firing again until it leaves the face.
    // The scan visits the bodies its selection names (seats, ascending): a latched body is always among them.
    private void ScanPortalFace(WorldInstance instance, WorldPopulation population, PortalFace face, ReadOnlySpan<int> seats, PortalEdgeHit?[] winners) {
        var (placement, portal, aperture) = (face.Placement, face.Portal, face.Aperture);
        var faceName = face.Face.Face;
        var bounds = ((aperture is WorldFaceAperture.Box box) ? box.Bounds : FixedAabb.Everywhere);
        var occupancy = instance.PortalOccupancy;
        var server = instance.Server;
        var scan = instance.BoundaryScan;

        if (face.Closed) {
            foreach (var seat in seats) {
                if (occupancy.Holds(seat: seat)) {
                    _ = occupancy.Observe(placementId: placement.Id, faceName: faceName, seat: seat, inside: false, crossed: false);
                }
            }

            return;
        }

        foreach (var seat in seats) {
            if (!WorldAdjacencyOwnership.TryTraveller(
                body: out var body,
                index: seat,
                population: population
            )) {
                occupancy.Forget(
                    placementId: placement.Id,
                    faceName: faceName,
                    seat: seat
                );
                occupancy.Release(placementId: placement.Id, faceName: faceName, seat: seat);

                continue;
            }

            var from = body.FixedPreviousPosition;
            var to = body.FixedPosition;

            // A body this face's destination refused for good asks again only once it has stood a body's radius clear of
            // the face, so one walk into the glass is one attempt however often its origin crosses the region's edge.
            // Until then the face is a mirror for it: an entry steps it back out of the face, never through the frame.
            var mirrored = false;

            if (occupancy.IsRefused(placementId: placement.Id, faceName: faceName, seat: seat)) {
                if (bounds.Grow(margin: body.BroadphaseRadius).Contains(point: to)) {
                    mirrored = true;
                } else {
                    occupancy.Release(placementId: placement.Id, faceName: faceName, seat: seat);
                }
            }
            if (!WorldFaceAperture.Box.Reaches(bounds: in bounds, from: in from, to: in to)) {
                if (occupancy.Holds(seat: seat)) {
                    _ = occupancy.Observe(placementId: placement.Id, faceName: faceName, seat: seat, inside: false, crossed: false);
                }

                continue;
            }

            var crossing = WorldFaceRegion.Sweep(
                aperture: aperture,
                from: from,
                to: to
            );

            if (crossing.Inside || crossing.Crossed) { scan.Found(seat: seat); }
            var fired = occupancy.Observe(
                placementId: placement.Id,
                faceName: faceName,
                seat: seat,
                inside: crossing.Inside,
                crossed: crossing.Crossed
            );

            if (!fired) {
                continue;
            }
            if (!mirrored && (portal.Gate is { } gate) && !gate.Admits(arena: server.Arena, bodyIndex: seat, definition: server.Configuration, engineTick: server.CompletedEngineTicks, tick: server.CompletedTick)) {
                if (server.Output.HasNarrationSink) {
                    server.Output.Narrate(
                        channel: "world.portal",
                        text: $"[world.portal: '{instance.Name}/{placement.Id}/{faceName}' gate '{gate.State}' refuses {TravellerName(index: seat, localSeatCount: population.LocalSeatCount)}; it passes the frame without crossing]"
                    );
                }

                continue;
            }

            var claim = new WorldFaceCrossingClaim(
                PlacementId: placement.Id,
                FaceName: faceName,
                Parameter: crossing.Parameter
            );

            if (
                (winners[seat] is { } standing) &&
                !claim.Outranks(other: standing.Claim)
            ) {
                continue;
            }

            winners[seat] = new PortalEdgeHit(
                Placement: placement,
                Face: face.Face,
                Portal: portal,
                Seat: seat,
                Frame: crossing.Frame,
                SeamU: crossing.SeamU,
                SeamV: crossing.SeamV,
                Claim: claim,
                Mirrored: mirrored
            );
        }
    }

    /// <inheritdoc/>
    public bool HasOnwardRoute(WorldServer source, in WorldMobilityIdentity mobility) => m_forwardedBodies.TryGetValue(left: source, right: mobility.Incarnation, value: out _);
    private bool TryFindOnwardRoute(WorldServer source, in WorldMobilityIdentity mobility, out ForwardedBody route, out string reason) {
        if (m_forwardedBodies.TryGetValue(
            left: source,
            right: mobility.Incarnation,
            value: out route
        )) {
            reason = string.Empty;

            return true;
        }

        reason = $"traveler {mobility.Incarnation} has no committed onward route";

        return false;
    }
    /// <inheritdoc/>
    public ValueTask<(WorldAuthorityRouteDescription? Route, string Reason)> DescribeForwardingAsync(WorldServer source, WorldMobilityIdentity mobility) =>
        TryFindOnwardRoute(source: source, mobility: in mobility, reason: out var reason, route: out var route)
            ? route.Authority.DescribeRouteAsync() : new((null, reason));
    /// <summary>Read-back for <c>world.rate</c>: one instance's declared rate, live schedule state, step width and
    /// completed ticks — the boot instance included, under its reserved name.</summary>
    /// <param name="name">The instance name.</param>
    /// <param name="status">The described status, when found.</param>
    /// <param name="reason">The refusal reason on failure (an unknown name only).</param>
    /// <returns><see langword="true"/> when the instance exists.</returns>
    public bool TryDescribeRate(string name, out WorldInstanceRateStatus status, out string reason) {
        if (!m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            status = default;
            reason = $"no instance named '{name}'";

            return false;
        }

        var rateHz = instance.Server.Configuration.SimulationRateHz;
        var stopped = (rateHz <= 0);

        status = new WorldInstanceRateStatus(
            RateHz: rateHz,
            Stopped: stopped,
            Paused: instance.IsPaused,
            StepWidthTicks: (stopped
            ? (ulong?)null
            : FixedTickConversion.PerRate(ratePerSecond: ((uint)rateHz))),
            CompletedTicks: instance.CompletedTicks,
            Attention: instance.Attention,
            StepsAt: instance.Server.Configuration.SimulationStepsAt,
            LapsedTicks: instance.LapsedTicks,
            BodyAdvances: instance.Server.Population.BodyAdvances,
            BodySteers: instance.Server.Population.BodySteers
        );
        reason = string.Empty;

        return true;
    }
    /// <summary>Read-back for <c>world.adjacencies</c>: whether one started authority's own document came from a
    /// composed image this process already held, rather than one that start merged itself — the fact naming a
    /// shard's shared basis, or a corner destination reached a second time, as <c>composed=shared</c> instead of
    /// <c>composed=fresh</c>.</summary>
    /// <param name="name">The instance name.</param>
    /// <param name="shared">Whether the instance's document came from a held image.</param>
    /// <returns><see langword="true"/> when the instance is running and its outcome was recorded.</returns>
    public bool TryDescribeDocumentSharing(string name, out bool shared) =>
        m_documentShared.TryGetValue(
            key: name,
            value: out shared
        );
    /// <summary>Finds the local roster seat currently following one concrete instance-local seat. This is the
    /// instance-addressed <c>player.leave</c> join: a raw instance leave must not bypass the roster/router half when
    /// the named body is the local traveler's current embodiment.</summary>
    public bool TryFindFollowedRosterSlot(string instanceName, int instanceSlot, out int rosterSlot) {
        for (var slot = 0; (slot < m_seats.SeatCount); slot++) {
            if (
                m_seats.IsOccupied(slot: slot) &&
                (m_seats.RoutedEndpoint(slot: slot) is { } endpoint) &&
                string.Equals(
                a: endpoint.Identity,
                b: instanceName,
                comparisonType: StringComparison.Ordinal
            ) &&
                (m_seats.RoutedEntity(slot: slot).Index == instanceSlot)
            ) {
                rosterSlot = slot;

                return true;
            }
        }

        rosterSlot = -1;

        return false;
    }
    /// <inheritdoc/>
    public bool TryForwardIntent(WorldServer source, in WorldMobilityIdentity mobility, in IntentSubmission submission, out string reason) {
        if (!TryFindOnwardRoute(
            mobility: in mobility,
            reason: out reason,
            route: out var route,
            source: source
        )) {
            return false;
        }

        // The stamp is carried as the seat wrote it: it counts the ticks of the authority whose deliveries the seat read,
        // which for a traveller this authority forwards is the one it stands at, whose stream this authority relays.
        return route.Authority.TryForwardIntent(
            reason: out reason,
            submission: in submission
        );
    }
    /// <inheritdoc/>
    public bool TryForwardSubmission(WorldServer source, in WorldMobilityIdentity mobility, WorldSubmissionPayload payload, Guid operationId, Action<WorldSubmissionResult> completion, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: completion);

        if (!TryFindOnwardRoute(
            mobility: in mobility,
            reason: out reason,
            route: out var route,
            source: source
        )) {
            return false;
        }

        if (
            (m_instances.GetValueOrDefault(key: BootInstanceName) is { } boot) &&
            ReferenceEquals(objA: source, objB: boot.Server) &&
            (payload is WorldSubmissionPayload.Command { Value: WorldCommand.PoseSpawn poseSpawn }) &&
            (route.Authority.DescribeForCheckpoint().Endpoint is null)
        ) {
            m_pendingPoseHomes.Enqueue(item: (
                Mobility: mobility,
                Pose: poseSpawn,
                OperationId: operationId,
                Completion: completion
            ));
            reason = string.Empty;
            return true;
        }

        var traveler = mobility;
        var answering = route.Authority;

        return route.Authority.TryForwardSubmission(
            completion: result => {
                // An accepted leave retires the forwarded traveler once its answer arrives. The hop that answered it
                // retired the traveler before it answered. The answer can arrive on any thread, the destination's gate
                // held, and retiring enters each source's gate, so the retirement is queued for the host loop.
                if (
                    (payload is WorldSubmissionPayload.Session { Value: SessionRequest.Leave }) &&
                    (result is WorldSubmissionResult.Session { Reply.Accepted: true })
                ) {
                    m_endedTravelers.Enqueue(item: (traveler.Incarnation, answering));
                }

                completion(obj: result);
            },
            operationId: operationId,
            payload: RebindForwardedPayload(
                payload: payload,
                bodyIndex: route.BodyIndex
            ),
            reason: out reason
        );
    }

    // Drains colocated PoseSpawn requests on the host pump thread so m_instances and m_pendingTransfers are only read
    // and mutated from their owning thread: poses in place when the secondary world declares the spawn point, and
    // carries the traveler back to boot when only boot declares it.
    private void DrainPendingPoseHomes() {
        while (m_pendingPoseHomes.TryDequeue(result: out var request)) {
            if (
                (m_instances.GetValueOrDefault(key: BootInstanceName) is not { } boot) ||
                !TryFindOnwardRoute(
                    mobility: request.Mobility,
                    reason: out var routeReason,
                    route: out var route,
                    source: boot.Server
                )
            ) {
                request.Completion(obj: new WorldSubmissionResult.Refusal(
                    Code: "body.pose.route-unknown",
                    Detail: "traveler has no committed onward route from boot"
                ));
                continue;
            }

            if (TryForwardPoseHome(
                boot: boot,
                completion: request.Completion,
                mobility: request.Mobility,
                poseSpawn: request.Pose,
                reason: out _,
                route: route
            )) {
                continue;
            }

            if (!route.Authority.TryForwardSubmission(
                completion: request.Completion,
                operationId: request.OperationId,
                payload: RebindForwardedPayload(
                    payload: new WorldSubmissionPayload.Command(Value: request.Pose),
                    bodyIndex: route.BodyIndex
                ),
                reason: out var forwardReason
            )) {
                request.Completion(obj: new WorldSubmissionResult.Refusal(
                    Code: WorldFederatedServerLink.CompletionUnavailableCode,
                    Detail: forwardReason
                ));
            }
        }
    }

    // When a federated seat standing in a colocated secondary instance of this host poses at a spawn point that only
    // this host's boot world declares, carry the traveler back to boot at that spawn point just as a local seat does.
    private bool TryForwardPoseHome(WorldInstance boot, ForwardedBody route, in WorldMobilityIdentity mobility, WorldCommand.PoseSpawn poseSpawn, Action<WorldSubmissionResult> completion, out string reason) {
        reason = string.Empty;
        var current = route;
        WorldInstance? located = null;
        WorldForwardingDestination? descriptor = null;

        for (var hop = 0; (hop < 64); hop++) {
            var candidate = current.Authority.DescribeForCheckpoint();

            if (candidate.Endpoint is not null) {
                return false;
            }

            WorldInstance? instance = null;

            foreach (var row in m_instances.Values) {
                if (
                    !ReferenceEquals(objA: row, objB: boot) &&
                    string.Equals(a: row.Server.AuthorityIdentity, b: candidate.DestinationAuthority, comparisonType: StringComparison.Ordinal)
                ) {
                    instance = row;
                    break;
                }
            }
            if (instance is null) {
                return false;
            }
            if (m_forwardedBodies.TryGetValue(left: instance.Server, right: mobility.Incarnation, value: out var onward)) {
                current = onward;
                continue;
            }

            located = instance;
            descriptor = candidate;
            break;
        }
        if ((located is null) || (descriptor is null)) {
            return false;
        }

        var resolved = located.Server.ExecuteAuthorityOperation(operation: () => {
            if (
                !located.Server.TryTransferredPrincipal(
                    mobility: descriptor.Mobility,
                    principal: out var peerPrincipal,
                    sourceAuthority: descriptor.SourceAuthority
                ) ||
                !WorldLocalForwardedAuthority.IsLiveTransferredPrincipal(
                    principal: peerPrincipal,
                    server: located.Server
                )
            ) {
                return (Live: false, HasLocalSpawn: false, Generation: 0, Principal: default(Principal));
            }

            var hasLocalSpawn = (WorldDefinitionRows.FindSpawnPoint(
                spawnPoints: located.Server.Definition.SpawnPoints,
                id: poseSpawn.SpawnId
            ) is not null);

            return (
                Live: true,
                HasLocalSpawn: hasLocalSpawn,
                Generation: located.Server.Population.Generation(index: peerPrincipal.Index),
                Principal: peerPrincipal
            );
        });

        if (!resolved.Live || resolved.HasLocalSpawn) {
            return false;
        }
        if (WorldDefinitionRows.FindSpawnPoint(
            spawnPoints: boot.Server.Definition.SpawnPoints,
            id: poseSpawn.SpawnId
        ) is not { } homePoint) {
            completion(obj: new WorldSubmissionResult.Refusal(
                Code: "body.pose.spawn-unknown",
                Detail: $"spawnPoint '{poseSpawn.SpawnId}' is not declared by '{located.Name}' or '{BootInstanceName}'"
            ));
            return true;
        }
        if (!TryEnqueuePoseHome(
            actingPrincipal: resolved.Principal,
            arrivalPose: FixedSpawnPoint.Compile(point: in homePoint),
            reason: out var homeRefusal,
            sourceInstance: located.Name,
            transferId: out _,
            traveller: new WorldEntityAddress(
                Authority: located.Server.AuthorityIdentity,
                Index: resolved.Principal.Index,
                Generation: resolved.Generation
            )
        )) {
            completion(obj: new WorldSubmissionResult.Refusal(
                Code: "body.pose.home-refused",
                Detail: homeRefusal
            ));
            return true;
        }

        completion(obj: WorldSubmissionResult.Ack.Instance);
        return true;
    }

    // One edge-triggered portal hit, collected during a scan rather than acted on immediately — see
    // ScanInstancePortals' own remarks on why every hit in one scan is gathered before any of them resolves. Claim
    // carries the crossing parameter and the face's own identity, which is what decides a seat's ONE winner when its
    // step crosses several faces.
    private readonly record struct PortalEdgeHit(WorldPlacement Placement, WorldPlacementFace Face, WorldPlacementPortal Portal, int Seat, WorldFaceFrame Frame, FixedQ4816 SeamU, FixedQ4816 SeamV, WorldFaceCrossingClaim Claim, bool Mirrored = false);
    // The key includes the source door's complete mapping identity. Doors sharing a destination and scope therefore
    // retain their own arrival frames without relying on the document model's one-portal-per-face rule.
    private readonly record struct CoalescedPortalGroupKey(string DestinationName, string ScopeKey, string SourcePlacementId, string SourceFace, WorldPortalArrival Arrival, string? Counterpart);
    // One destination, scope, and source-door group accumulated before enqueueing a transfer.
    private sealed class CoalescedPortalGroup {
        // Captured when the source face is scanned, so later document mutation cannot move it.
        public required WorldPortalArrival Arrival { get; init; }
        public required string Border { get; init; }
        public required int? BorderCapacity { get; init; }
        public required string? Counterpart { get; init; }
        public required WorldDestination Destination { get; init; }
        public required WorldTransferFullPolicy FullPolicy { get; init; }
        public required int FullRetries { get; init; }
        public required WorldPortalRefusal OnRefused { get; init; }
        public required double HoldSeconds { get; init; }
        public required bool PartyAllOrNothing { get; init; }
        public required string ReferenceDocument { get; init; }
        public TransferScope Scope { get; set; }
        public required WorldFaceFrame SourceFrame { get; init; }
        public required WorldPortalTravel Travel { get; init; }

        public readonly SortedSet<int> Slots = new();
        public readonly List<string> Descriptions = new();
    }
}
