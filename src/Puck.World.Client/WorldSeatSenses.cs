using System.Runtime.InteropServices;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Client;

/// <summary>
/// What a seat's client knows of the world its seat stands in, read only from what that world's authority delivered
/// through the seat's route (<see cref="WorldAuthorityRoute.Endpoint"/>): the body from the latest complete delivery,
/// the places from the delivered document's region placements, and paths from the navigation that document describes.
/// It is the same reading whether the authority runs in this process or another, since both deliver through one
/// mirror; nothing here reaches an authority's own objects, and this project cannot name one.
/// </summary>
/// <remarks>
/// <para>A place is a region placement of the delivered document. A body stands in it when the region's volume holds
/// the body's delivered foot point, the test the authority's occupancy latches make on the same document, here against
/// the single-precision position a delivery carries. A region attached to a body stands at that body's delivered
/// pose.</para>
/// <para>Every member runs on the thread that pumps and presents.</para>
/// </remarks>
/// <param name="routes">The seats' authority routes.</param>
/// <param name="client">The presentation client whose seat views hold the cameras' facings.</param>
/// <param name="navigation">Compiles the navigation one delivered document describes, given the navigation compiled
/// from the document's earlier revision or <see langword="null"/>.</param>
/// <param name="prediction">Predicts a remote seat's own body, or <see langword="null"/> on a host that predicts none.</param>
public sealed class WorldSeatSenses(WorldSeatAuthorityRouter routes, WorldClient client, Func<WorldDefinition, IWorldSeatNavigation?, IWorldSeatNavigation> navigation, IWorldSeatPrediction? prediction = null) {
    /// <summary>One seat's body this tick, as its client was delivered it.</summary>
    /// <param name="Endpoint">The authority the seat is routed to.</param>
    /// <param name="Index">The body's 0-based index in that authority.</param>
    /// <param name="Body">The body's latest complete delivery.</param>
    /// <param name="Position">The body's delivered foot point.</param>
    /// <param name="Places">The places the body stands in, innermost first.</param>
    /// <param name="Yaw">The seat camera's logical yaw, in radians.</param>
    /// <param name="YawPerTick">The yaw one tick of full look deflection turns the camera by, in radians.</param>
    /// <param name="LatchedMoveYaw">The latched yaw the seat's move stick is framed against while held in third-person or
    /// free-look, or <see langword="null"/> when stick movement follows the live look yaw.</param>
    /// <param name="Predicted">Whether the body's pose is the seat's prediction of it (<see cref="Predict"/>) rather than
    /// the latest delivery's; its ticks, generation and epochs stay the delivery's either way.</param>
    public readonly record struct Reading(WorldAuthorityEndpoint Endpoint, int Index, WorldDeliveredBody Body, FixedVector3 Position, IReadOnlyList<string> Places, FixedQ4816 Yaw, FixedQ4816 YawPerTick, FixedQ4816? LatchedMoveYaw = null, bool Predicted = false) {
        /// <summary>Gets the innermost place the body stands in, or <c>none</c>.</summary>
        public string Place => ((Places.Count == 0) ? "none" : Places[0]);
        /// <summary>Gets whether the body's pose is current for the input the seat sends now: its authority runs in this
        /// process, or the pose is the seat's prediction. A seat steering from such a pose steers as a local one does.</summary>
        public bool SteersLocally => (Endpoint.ClockOwnedHere || Predicted);
        /// <summary>Gets the body's delivered planar speed, in metres per second.</summary>
        public FixedQ4816 PlanarSpeed {
            get {
                var velocity = Body.Velocity;

                return FixedQ4816.FromDouble(value: MathF.Sqrt(x: ((velocity.X * velocity.X) + (velocity.Z * velocity.Z))));
            }
        }
        /// <summary>Gets the identity of the world the seat stands in.</summary>
        public string World => Endpoint.Identity;
    }

    /// <summary>Another solid walking body delivered on the same floor of the seat's authority.</summary>
    /// <param name="Index">The body's 0-based index in that authority.</param>
    /// <param name="Position">The body's delivered foot point.</param>
    /// <param name="Velocity">The body's delivered velocity, in metres per second.</param>
    /// <param name="PlanarSpeed">The body's delivered planar speed, in metres per second.</param>
    /// <param name="Radius">The body's scaled planar collider radius, in metres.</param>
    public readonly record struct SolidWalker(int Index, FixedVector3 Position, FixedVector3 Velocity, FixedQ4816 PlanarSpeed, FixedQ4816 Radius);

    private static readonly WorldDocumentInputs NavigationFilteredInputs = WorldDocumentInputs.Of(
        WorldDocumentInput.PlacementRows,
        WorldDocumentInput.Prototypes
    );

    // What one delivered document compiles to, kept by (authority, documentId) so a seat returning from a secondary
    // world or companion seats sharing one authority reuse its baked navigation without rebuilding it.
    private sealed class Document {
        public IWorldSeatNavigation? LastNavigation;
        public WorldDefinition? NavigationSource;
        public WorldDocumentInputs NavigationInputs;
        public long NavigationRevision;
    }

    private sealed class EndpointHold {
        public Document? NavigationDocument;
        public WorldDefinition? NavigationDefinition;
        public long NavigationRevision;
        public WorldDefinition? PlacesDefinition;
        public WorldPlaces? PlacesValue;
        public WorldPlaces? LastPlaceSource;
        public readonly List<int> LastPlaceOrdinals = [];
        public readonly List<int> ScratchPlaceOrdinals = [];
        public string[] LastPlaceNames = [];
        public WorldStateLease? Scales;
    }

    private readonly Dictionary<(string Authority, string DocumentId), Document> m_documents = [];
    private readonly Dictionary<WorldAuthorityEndpoint, EndpointHold> m_endpoints = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Gets the navigation the endpoint's delivered document describes, compiled when a part its build read
    /// changed (<see cref="WorldDocumentProduct{T}"/>), carrying over what stands from an earlier compilation of the
    /// same document.</summary>
    /// <param name="endpoint">The authority.</param>
    /// <returns>The navigation.</returns>
    public IWorldSeatNavigation Navigation(WorldAuthorityEndpoint endpoint) {
        var definition = endpoint.Definition;
        var documentId = (definition.DocumentId ?? endpoint.Identity);
        var document = DocumentOf(authority: endpoint.Authority, documentId: documentId);
        var cache = EndpointOf(endpoint: endpoint);

        if (
            (document.LastNavigation is not null) &&
            ReferenceEquals(objA: cache.NavigationDocument, objB: document) &&
            (cache.NavigationRevision == document.NavigationRevision) &&
            ReferenceEquals(objA: cache.NavigationDefinition, objB: definition)
        ) {
            return document.LastNavigation;
        }

        var baseline = ((
            ReferenceEquals(objA: cache.NavigationDocument, objB: document) &&
            (cache.NavigationRevision == document.NavigationRevision) &&
            (cache.NavigationDefinition is { } endpointPrior)
        )
            ? endpointPrior
            : document.NavigationSource);

        if (
            (document.LastNavigation is null) ||
            (baseline is null) ||
            !SameNavigationGeometry(before: baseline, after: definition, inputs: document.NavigationInputs)
        ) {
            var previous = (document.LastNavigation ?? ((definition.DocumentId is { Length: > 0 } named) ? AnyNavigationFor(documentId: named) : null));

            document.LastNavigation = BuildNavigation(definition: definition, previous: previous, inputs: out document.NavigationInputs);
            document.NavigationSource = definition;
            document.NavigationRevision++;
        }

        cache.NavigationDocument = document;
        cache.NavigationDefinition = definition;
        cache.NavigationRevision = document.NavigationRevision;
        return document.LastNavigation;
    }
    private IWorldSeatNavigation BuildNavigation(WorldDefinition definition, IWorldSeatNavigation? previous, out WorldDocumentInputs inputs) =>
        WorldDocumentReads.Record(build: () => navigation(arg1: definition, arg2: previous), inputs: out inputs);

    /// <summary>The distance, in metres, by which the authority may last have missed a prediction for it still to be
    /// steered from: a miss wider than a walker's corner reach turns the next corner on a body that is not there, and the
    /// seat steers from the delivery until the authority confirms the prediction again.</summary>
    public const double ConfirmedMetres = 0.25;
    /// <summary>Describes a seat's latest prediction, or that this host predicts none.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <returns>A one-line reading.</returns>
    public string DescribePrediction(int slot) => (prediction?.Describe(slot: slot) ?? "off(this host predicts no body)");
    /// <summary>Returns the seat's reading with its body posed where the seat predicts it now (<see cref="IWorldSeatPrediction"/>):
    /// what a remote seat steers from, so its control loop does not hold the round trip. Walls, corridors and a chapter's
    /// clock stay judged from the delivered reading.</summary>
    /// <param name="reading">The seat's delivered reading this tick.</param>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <returns>The predicted reading, or <paramref name="reading"/> when the seat's body is not predicted at the authority
    /// and index it read.</returns>
    public Reading Predict(in Reading reading, int slot) {
        if ((prediction is not { } predictor) || !predictor.TryPredict(body: out var body, slot: slot) ||
            !ReferenceEquals(objA: body.Endpoint, objB: reading.Endpoint) || (body.Index != reading.Index) ||
            (body.Error is not { } missed) || (missed > FixedQ4816.FromDouble(value: ConfirmedMetres))) {
            return reading;
        }

        var position = body.Position.ToVector3();
        var step = reading.Body.StepSeconds;

        return reading with {
            Body = reading.Body with {
                Orientation = body.Orientation.ToQuaternion(),
                Position = position,
                PreviousPosition = ((step > 0f) ? (position - (body.Velocity.ToVector3() * step)) : position),
            },
            Places = PlacesAt(endpoint: reading.Endpoint, point: body.Position),
            Position = body.Position,
            Predicted = true,
        };
    }
    /// <summary>Reports whether a seat's input source registry is admitted by its routed authority.</summary>
    public bool InputAdmitted(int slot) => client.IsSeatInputAdmitted(slot: slot);
    /// <summary>Reports whether a seat's current continuous move push has been answered by its routed authority.</summary>
    public bool MoveInputAnswered(int slot, ulong bodyTick) => client.IsSeatMoveAnswered(slot: slot, bodyTick: bodyTick);
    /// <summary>Reports whether a seat's latest move release to neutral has been answered by its routed authority.</summary>
    public bool MoveStoppedAnswered(int slot, ulong bodyTick) => client.IsSeatMoveStoppedAnswered(slot: slot, bodyTick: bodyTick);
    /// <summary>Reports whether a held press on a physical input source has been answered by its routed authority.</summary>
    public bool SourcePressAnswered(int slot, string source, ulong bodyTick) => client.IsSeatSourcePressAnswered(slot: slot, source: source, bodyTick: bodyTick);
    /// <summary>Reads the authority-tick round-trip control lag observed on a seat's input stream.</summary>
    public ulong MoveLagTicks(int slot, ulong bodyTick) => client.SeatMoveLagTicks(slot: slot, bodyTick: bodyTick);
    /// <summary>Reads the body's live scale in the delivered document's state.</summary>
    public FixedQ4816 BodyScale(in Reading reading) => FixedQ4816.FromDouble(value: Scale(endpoint: reading.Endpoint, bodyIndex: reading.Index));
    /// <summary>Reads the body's scaled planar collider radius in the delivered document.</summary>
    public FixedQ4816 PlanarRadius(in Reading reading) => (ColliderRadius(endpoint: reading.Endpoint, index: reading.Index) * FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.05), y: BodyScale(reading: in reading)));
    /// <summary>Copies every other active solid walking body on the same floor of the seat's authority.</summary>
    public void CopySolidWalkers(in Reading reading, List<(int Index, WorldDeliveredBody Body)> scratch, List<SolidWalker> walkers) {
        ArgumentNullException.ThrowIfNull(argument: scratch);
        ArgumentNullException.ThrowIfNull(argument: walkers);
        walkers.Clear();
        reading.Endpoint.Mirror.CopySolidBodies(bodies: scratch, excludeIndex: reading.Index);
        if (scratch.Count == 0) {
            return;
        }

        var definition = reading.Endpoint.Definition;
        var selfScale = FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.05), y: BodyScale(reading: in reading));

        foreach (var (index, body) in scratch) {
            if ((body.Kit >= definition.Kits.Count) || (definition.Kits[body.Kit].Motion.StepHeight <= 0.0)) {
                continue;
            }

            var otherScale = FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.05), y: FixedQ4816.FromDouble(value: Scale(endpoint: reading.Endpoint, bodyIndex: index)));
            var position = FixedVector3.FromVector3(value: body.Position);
            var floorTolerance = (FixedQ4816.FromDouble(value: 0.85) * FixedQ4816.Max(x: selfScale, y: otherScale));

            if (FixedQ4816.Abs(value: (position.Y - reading.Position.Y)) > floorTolerance) {
                continue;
            }

            var velocity = body.Velocity;
            var planarSpeed = FixedQ4816.FromDouble(value: MathF.Sqrt(x: ((velocity.X * velocity.X) + (velocity.Z * velocity.Z))));
            var radius = (ColliderRadius(endpoint: reading.Endpoint, index: index) * otherScale);

            walkers.Add(item: new SolidWalker(
                Index: index,
                PlanarSpeed: planarSpeed,
                Position: position,
                Radius: radius,
                Velocity: FixedVector3.FromVector3(value: velocity)
            ));
        }
    }

    /// <summary>Lists the places of the endpoint's delivered document whose volume holds a point, innermost first.</summary>
    /// <param name="endpoint">The authority.</param>
    /// <param name="point">The world point.</param>
    /// <returns>The carrying placements' ids.</returns>
    public IReadOnlyList<string> PlacesAt(WorldAuthorityEndpoint endpoint, FixedVector3 point) {
        var definition = endpoint.Definition;
        var cache = EndpointOf(endpoint: endpoint);
        var places = PlacesOf(cache: cache, definition: definition);

        places.CollectHolding(
            state: (Endpoint: endpoint, Point: point),
            holds: static (row, _, args) => (TryShape(endpoint: args.Endpoint, row: in row, shape: out var shape) && shape.Contains(point: args.Point)),
            ordinals: cache.ScratchPlaceOrdinals
        );

        var matched = CollectionsMarshal.AsSpan(list: cache.ScratchPlaceOrdinals);

        if (ReferenceEquals(objA: cache.LastPlaceSource, objB: places) &&
            matched.SequenceEqual(other: CollectionsMarshal.AsSpan(list: cache.LastPlaceOrdinals))) {
            return cache.LastPlaceNames;
        }

        cache.LastPlaceOrdinals.Clear();
        foreach (var ordinal in matched) {
            cache.LastPlaceOrdinals.Add(item: ordinal);
        }
        cache.LastPlaceSource = places;

        if (matched.IsEmpty) {
            cache.LastPlaceNames = [];
        } else {
            var rows = places.Rows;
            var names = new string[matched.Length];

            for (var index = 0; (index < matched.Length); index++) {
                names[index] = rows[matched[index]].Placement.Id;
            }
            cache.LastPlaceNames = names;
        }
        return cache.LastPlaceNames;
    }
    /// <summary>Gets every portal door the endpoint's delivered document declares
    /// (<see cref="WorldFaceCatalog.PortalDoors"/>, cached per document by the catalog): the glass a body crossing carries
    /// it through, which only the authority decides.</summary>
    /// <param name="endpoint">The authority.</param>
    /// <returns>Each portal door's face row and opening.</returns>
    public IReadOnlyList<WorldPortalDoor> PortalDoors(WorldAuthorityEndpoint endpoint) {
        var definition = endpoint.Definition;

        return WorldFaceCatalog.For(definition: definition).PortalDoors(definition: definition);
    }
    /// <summary>Reads a seat's body from its route.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="reading">The reading, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the seat is routed to an authority whose latest delivery holds its body: a
    /// seat between authorities has no body to read until its new route's first delivery.</returns>
    public bool TryRead(int slot, out Reading reading) {
        reading = default;
        if (!TryBody(body: out var body, route: out var route, slot: slot) ||
            (!route.Endpoint.ClockOwnedHere && ReferenceEquals(objA: route.Endpoint.Definition, objB: WorldProjection.Undisclosed)) ||
            !client.TrySeatLook(slot: slot, yaw: out var yaw, yawPerTick: out var perTick, latchedMoveYaw: out var latchedMoveYaw)) {
            return false;
        }

        var position = FixedVector3.FromVector3(value: body.Position);

        reading = new Reading(
            Body: body,
            Endpoint: route.Endpoint,
            Index: route.EntityIndex,
            Places: PlacesAt(endpoint: route.Endpoint, point: position),
            Position: position,
            Yaw: FixedQ4816.FromDouble(value: yaw),
            YawPerTick: FixedQ4816.FromDouble(value: perTick),
            LatchedMoveYaw: ((latchedMoveYaw is { } latched) ? FixedQ4816.FromDouble(value: latched) : null)
        );
        return true;
    }
    /// <summary>Reads a seat's body from its route, without the places it stands in or its camera's look.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="body">The body's latest complete delivery, when this returns <see langword="true"/>.</param>
    /// <param name="route">The seat's route, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the seat is routed to an authority whose latest delivery holds its body.</returns>
    public bool TryBody(int slot, out WorldDeliveredBody body, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldAuthorityRoute? route) {
        body = default;
        route = routes.TryRoute(slot: slot);
        return ((route is not null) && route.Endpoint.Mirror.TryReadBody(body: out body, index: route.EntityIndex) && (body.Generation == route.Entity.Generation));
    }
    /// <summary>Gets a place's volume in the endpoint's delivered document.</summary>
    /// <param name="endpoint">The authority.</param>
    /// <param name="placementId">The placement carrying the region facet.</param>
    /// <param name="shape">The region's volume, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the delivered document declares the place and, for one attached to a body,
    /// the latest delivery holds that body.</returns>
    public bool TryPlaceShape(WorldAuthorityEndpoint endpoint, string placementId, out FixedSpatialShape shape) {
        foreach (ref readonly var row in PlacesOf(endpoint: endpoint).Rows) {
            if (string.Equals(a: row.Placement.Id, b: placementId, comparisonType: StringComparison.Ordinal)) {
                return TryShape(endpoint: endpoint, row: in row, shape: out shape);
            }
        }

        shape = default;
        return false;
    }
    /// <summary>Describes a read body as a path is planned for it: its delivered pose, and its kit's collider and step
    /// height in the delivered document at the scale the delivered state gives the body.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns>The walker; one with no volumes when the delivered document gives the body's kit no collider.</returns>
    public WorldSeatWalker Walker(in Reading reading) {
        var definition = reading.Endpoint.Definition;
        var scale = FixedQ4816.FromDouble(value: Scale(endpoint: reading.Endpoint, bodyIndex: reading.Index));
        var step = ((reading.Body.Kit < definition.Kits.Count) ? FixedQ4816.FromDouble(value: definition.Kits[reading.Body.Kit].Motion.StepHeight) : FixedQ4816.Zero);
        var volumes = ((reading.Endpoint.Mirror.Collider(index: reading.Index) is { } collider) ? collider.Volumes.ToArray() : []);

        if (scale != FixedQ4816.One) {
            for (var index = 0; (index < volumes.Length); index++) {
                volumes[index] = volumes[index].Scaled(scale: scale);
            }
        }

        return new WorldSeatWalker(
            Orientation: FixedQuaternion.FromQuaternion(value: reading.Body.Orientation),
            Position: reading.Position,
            StepHeight: (step * scale),
            Volumes: volumes
        );
    }

    private EndpointHold EndpointOf(WorldAuthorityEndpoint endpoint) {
        if (!m_endpoints.TryGetValue(key: endpoint, value: out var cache)) {
            cache = new EndpointHold();
            m_endpoints[endpoint] = cache;
        }

        return cache;
    }
    private static WorldPlaces PlacesOf(EndpointHold cache, WorldDefinition definition) {
        if (ReferenceEquals(objA: cache.PlacesDefinition, objB: definition) && (cache.PlacesValue is { } held)) {
            return held;
        }

        var compiled = WorldPlaces.Of(definition: definition);

        cache.PlacesDefinition = definition;
        cache.PlacesValue = compiled;
        return compiled;
    }
    private WorldPlaces PlacesOf(WorldAuthorityEndpoint endpoint) =>
        PlacesOf(cache: EndpointOf(endpoint: endpoint), definition: endpoint.Definition);
    private static bool SameNavigationGeometry(WorldDefinition before, WorldDefinition after, WorldDocumentInputs inputs) {
        var changed = WorldDocumentInputs.Changed(before: before, after: after).Intersect(other: inputs);

        if (changed.IsEmpty) {
            return true;
        }

        var remaining = changed.Except(other: NavigationFilteredInputs);

        if (!remaining.IsEmpty) {
            for (var index = 0; (index < WorldDocumentInputs.Count); index++) {
                var input = ((WorldDocumentInput)index);

                if (remaining.Contains(input: input) && !WorldDocumentInputs.SameContent(before: before, after: after, input: input)) {
                    return false;
                }
            }
        }
        if (!changed.Overlaps(other: NavigationFilteredInputs)) {
            return true;
        }

        using (WorldDocumentReads.Unrecorded()) {
            var leftPlacements = CollectNavigationPlacements(definition: before);
            var rightPlacements = CollectNavigationPlacements(definition: after);

            if (changed.Contains(input: WorldDocumentInput.PlacementRows)) {
                if (leftPlacements.Count != rightPlacements.Count) {
                    return false;
                }
                for (var index = 0; (index < leftPlacements.Count); index++) {
                    var lp = leftPlacements[index];
                    var rp = rightPlacements[index];

                    if (!ReferenceEquals(objA: lp, objB: rp) &&
                        (!string.Equals(a: lp.Id, b: rp.Id, comparisonType: StringComparison.Ordinal) ||
                        !CanonicalJsonDocument.SerializeCompact(value: lp, jsonTypeInfo: WorldJsonContext.Default.WorldPlacement).AsSpan().SequenceEqual(
                            other: CanonicalJsonDocument.SerializeCompact(value: rp, jsonTypeInfo: WorldJsonContext.Default.WorldPlacement)))) {
                        return false;
                    }
                }
            }
            if (changed.Contains(input: WorldDocumentInput.Prototypes)) {
                var prototypeIds = new HashSet<string>(comparer: StringComparer.Ordinal);

                foreach (var placement in rightPlacements) {
                    _ = prototypeIds.Add(item: placement.ShownPrototypeId);
                }
                foreach (var kit in after.Kits) {
                    if (kit.Collider is WorldCollider.FromCreation fromCreation) {
                        _ = prototypeIds.Add(item: fromCreation.PrototypeId);
                    }
                }
                if (prototypeIds.Count > 0) {
                    foreach (var id in prototypeIds) {
                        var lp = WorldRowKeys.Creations.Find(rows: before.Creations, key: id);
                        var rp = WorldRowKeys.Creations.Find(rows: after.Creations, key: id);

                        if ((lp is null) != (rp is null)) {
                            return false;
                        }
                        if ((lp is not null) && (rp is not null) && !ReferenceEquals(objA: lp, objB: rp) &&
                            (WorldProjectionContent.PinOf(prototype: lp) != WorldProjectionContent.PinOf(prototype: rp))) {
                            return false;
                        }
                    }
                }
            }

            return true;
        }
    }
    private static List<WorldPlacement> CollectNavigationPlacements(WorldDefinition definition) {
        var placements = definition.Placements;

        if (placements.Count == 0) {
            return [];
        }

        HashSet<string>? areaIds = null;

        foreach (var area in definition.Navigation.AreaRows) {
            if (area.Placement is { Length: > 0 } id) {
                _ = (areaIds ??= new HashSet<string>(comparer: StringComparer.Ordinal)).Add(item: id);
            }
        }

        var included = new bool[placements.Count];
        WorldRowIndex<WorldPlacement, string>? byId = null;

        for (var index = 0; (index < placements.Count); index++) {
            var placement = placements[index];

            if ((placement is null) ||
                ((placement.Solid is null) &&
                (placement.FaceSources is not { Count: > 0 }) &&
                (placement.Spatial is not { Count: > 0 }) &&
                ((areaIds is null) || !areaIds.Contains(item: placement.Id)))) {
                continue;
            }

            included[index] = true;

            var parentId = placement.Parent;

            for (var hop = 0; ((parentId is { Length: > 0 }) && (hop < placements.Count)); hop++) {
                byId ??= WorldRowKeys.Placements.IndexOf(rows: placements);
                if (!byId.TryGetPosition(key: parentId, position: out var parentIndex) || included[parentIndex]) {
                    break;
                }
                included[parentIndex] = true;
                parentId = placements[parentIndex]?.Parent;
            }
        }

        var result = new List<WorldPlacement>();

        for (var index = 0; (index < placements.Count); index++) {
            if (included[index]) {
                result.Add(item: placements[index]);
            }
        }

        return result;
    }
    private static FixedQ4816 ColliderRadius(WorldAuthorityEndpoint endpoint, int index) {
        var radius = FixedQ4816.Zero;

        if (endpoint.Mirror.Collider(index: index) is { } collider) {
            foreach (ref readonly var volume in collider.Volumes) {
                radius = FixedQ4816.Max(x: radius, y: volume.Radius);
            }
        }

        return ((radius > FixedQ4816.Zero) ? radius : FixedQ4816.FromDouble(value: 0.35));
    }
    // The body's live scale: the register the delivered document's bodies.scale names, read through the delivered state:
    // the client's own state mirror for the authority it observes, which its presentation already follows, rather than a
    // second mirror over the same deliveries (WorldClient.StateMirrorFor), and the authority's followed mirror for any
    // other.
    private float Scale(WorldAuthorityEndpoint endpoint, int bodyIndex) {
        var definition = endpoint.Definition;

        if (definition.Population.Scale is not { } register) {
            return 1f;
        }

        var cache = EndpointOf(endpoint: endpoint);
        var reads = (cache.Scales ??= new WorldStateLease());

        reads.Bind(bodyIndex: bodyIndex, mirror: client.StateMirrorFor(endpoint: endpoint));
        reads.Arrive(first: definition, second: null);
        return WorldGaitDrivers.LiveBodyScale(reads: reads, scaleRow: WorldBodyStateReads.BindingRow(slot: register));
    }
    // A place's volume: its static volume, or for a region attached to a body the volume at that body's delivered pose.
    private static bool TryShape(WorldAuthorityEndpoint endpoint, in WorldPlaces.Row row, out FixedSpatialShape shape) {
        if (row.Placement.Attach is not { } attach) {
            shape = row.StaticShape;
            return true;
        }
        if (!attach.TryCarrier(carriers: endpoint.Mirror, index: out var carrierIndex) || !endpoint.Mirror.TryReadBody(body: out var carrier, index: carrierIndex)) {
            shape = default;
            return false;
        }

        var orientation = FixedQuaternion.FromQuaternion(value: carrier.Orientation);
        // Facing is -Z at yaw zero, the convention FixedVector3.Yaw reads back.
        var forward = orientation.Rotate(vector: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.Zero, Z: -FixedQ4816.One));

        shape = row.Region.ShapeAt(
            origin: (FixedVector3.FromVector3(value: carrier.Position) + orientation.Rotate(vector: FixedVector3.FromVector3(value: attach.LocalOffset))),
            yawRadians: (new FixedVector3(X: forward.X, Y: FixedQ4816.Zero, Z: forward.Z).Yaw() + ((attach.LocalYawDegrees == 0f) ? FixedQ4816.Zero : FixedQ4816.FromDegrees(degrees: attach.LocalYawDegrees))),
            scale: FixedQ4816.One
        );
        return true;
    }
    private Document DocumentOf(string authority, string documentId) {
        var key = (Authority: authority, DocumentId: documentId);

        if (!m_documents.TryGetValue(key: key, value: out var document)) {
            document = new Document();
            m_documents[key] = document;
        }

        return document;
    }
    private IWorldSeatNavigation? AnyNavigationFor(string documentId) {
        foreach (var (key, document) in m_documents) {
            if ((document.LastNavigation is not null) && string.Equals(a: key.DocumentId, b: documentId, comparisonType: StringComparison.Ordinal)) {
                return document.LastNavigation;
            }
        }

        return null;
    }
}
