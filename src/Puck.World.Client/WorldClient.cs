using Puck.Abstractions.Memory;
using Puck.Commands;
using System.Numerics;
using Puck.Maths;
using Puck.SdfVm;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Client;

/// <summary>
/// The per-machine client half: consumes the server's per-tick <see cref="WorldSnapshot"/> into a double-buffered
/// entity view (previous/current pose per entity, colors, archetypes, per-entity correction easers), submits each
/// joined seat's device intent over the server link every tick, and resolves the per-frame render poses the frame
/// source and the SDF anchor consumers read (position <c>Lerp</c> + orientation shortest-path nlerp at the frame's
/// interpolation alpha, plus the eased correction offset). Poses flow in via snapshots only; intents, commands, and
/// session requests flow out over the link.
/// </summary>
/// <remarks>Single-threaded on the launcher's window-pump thread: snapshots arrive synchronously inside the server
/// step, submissions run immediately before it, and the render-pose refresh runs during frame produce.</remarks>
public sealed class WorldClient : IClientSink, ISdfAnchorSource, IWorldStampSource {
    /// <summary>Gets the number of entity slots the view holds: the highest body a delivery has named, rounded up as the
    /// view grows with the world, never more than <see cref="WorldBodiesLimits.IndexLimit"/>. A slot past it is
    /// unseen.</summary>
    public int EntityCapacity => m_poses.Capacity;
    /// <summary>How many counters <see cref="WriteRevision"/> reports — the component count
    /// <c>WorldSceneEmitter</c> folds into its own when it lays out its revision vector.</summary>
    public const int RevisionComponentCount = 4;

    // The shared live composition-override store — the frame source's composer reads it; DeliverComposition writes it.
    private readonly WorldCompositionState m_composition;
    private readonly PlayerRoster m_roster;
    // The authority claim is the sole source for both the entity an input drives and the endpoint that accepts it.
    // There is no boot/away distinction in this client.
    private readonly WorldSeatAuthorityRouter m_seatRouter;

    private readonly IReadOnlyList<BindingSourceContract>?[] m_inputProfiles = new IReadOnlyList<BindingSourceContract>?[PlayerRoster.MaxSlots];
    private readonly WorldAuthorityRoute?[] m_inputRoutes = new WorldAuthorityRoute?[PlayerRoster.MaxSlots];
    private readonly WorldDefinition?[] m_inputDefinitions = new WorldDefinition?[PlayerRoster.MaxSlots];
    private readonly WorldAuthorityRoute?[] m_submissionRoutes = new WorldAuthorityRoute?[PlayerRoster.MaxSlots];

    private InputRouter? m_inputRouter;

    /// <summary>Attaches the host router once, for authority-published destination latch cancellations.</summary>
    public void UseInputRouter(InputRouter router) => m_inputRouter = router;
    /// <summary>Admits a changed routed binding profile and applies the authority's published source decisions.</summary>
    public void SynchronizeInput(int slot, IReadOnlyList<BindingSourceContract> sources) {
        if (m_roster.IsPending(slot: slot) || (m_roster.Seat(slot: slot) is not { } seat) || (m_seatRouter.TryRoute(slot: slot) is not { } route)) { return; }
        var principal = m_roster.PrincipalOf(slot: slot);

        if ((seat.Input is null) || !ReferenceEquals(objA: m_inputProfiles[slot], objB: sources) || !ReferenceEquals(objA: m_inputRoutes[slot], objB: route) ||
            !ReferenceEquals(objA: m_inputDefinitions[slot], objB: route.Endpoint.Definition)) {
            var freshAttachment = ((seat.Input is null) || (m_inputRoutes[slot] is not { } priorRoute) ||
                !ReferenceEquals(objA: priorRoute.Endpoint, objB: route.Endpoint) || (priorRoute.Entity != route.Entity));
            var sameProfile = ((m_inputProfiles[slot] is { } previous) && previous.SequenceEqual(second: sources));
            var sameContract = ((m_inputDefinitions[slot] is { } definition) && WorldInputCatalog.SameContract(left: definition, right: route.Endpoint.Definition));
            var replace = (freshAttachment || !sameProfile || !sameContract);

            if (replace) { seat.Input = new WorldSeatInput(route.Endpoint.Definition, sources, (freshAttachment ? null : seat.Input)); }
            m_inputProfiles[slot] = sources;
            m_inputRoutes[slot] = route;
            m_inputDefinitions[slot] = route.Endpoint.Definition;
            if (replace) { seat.Input!.Admit(route.Endpoint, principal, route.EntityIndex, freshAttachment); }
        }
        // A publication of another source registry is not this seat's: the authority holds a profile the seat did not
        // send (the one a landed traveller starts with, or the one before a changed profile), so the seat sends its own.
        if (!TryRouteInput(principal: principal, publication: out var publication, route: route) ||
            !seat.Input!.Reconcile(publication: publication, router: m_inputRouter, seat: seat, slot: slot)) {
            seat.Input!.Admit(route.Endpoint, principal, route.EntityIndex, freshAttachment: false);
        }
        if (m_inputRouter is { } router) { seat.Input!.AcknowledgeReleasedButtons(router: router, slot: slot); }
    }
    // The one door a seat's input publication at its route's authority is read through: under the seat's own principal,
    // else under whichever owner that authority answers the routed body's input as (a forwarded authority stamps a
    // traveler as its peer, a principal this client never names).
    private static bool TryRouteInput(WorldAuthorityRoute route, Principal principal, out WorldInputPublication publication) =>
        (route.Endpoint.Mirror.TryInput(owner: principal, publication: out publication) || route.Endpoint.Mirror.TryInputOf(entity: route.Entity, publication: out publication));

    /// <summary>Reads the engagement context the seat's routed authority published with the seat's input
    /// (<see cref="WorldEngagementContext.Of"/>, derived there over that authority's grant table): the context group a
    /// seat playing from another machine binds in, and the screen or tabletop its view frames, which no grant table in this
    /// process holds. A seat whose authority's clock runs in this process reads that authority's grant table directly
    /// instead.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="context">The published context, its screen and tabletop the routed world's own, possessing nothing;
    /// default when this returns <see langword="false"/>.</param>
    /// <param name="screens">The screens the routed world declares, which its <see cref="WorldEngagementContext.Screen"/>
    /// indexes; empty when this returns <see langword="false"/>.</param>
    /// <returns>Whether the seat's routed authority published an engagement context for it.</returns>
    public bool TryRoutedEngagement(int slot, out WorldEngagementContext context, out IReadOnlyList<WorldScreen> screens) {
        if (!TryRemotePublication(slot: slot, publication: out var publication, route: out var route) || (publication.Engagement is null)) {
            context = default;
            screens = [];

            return false;
        }

        context = new WorldEngagementContext(State: publication.Engagement, Possessed: -1, Screen: publication.Screen, Tabletop: publication.Tabletop);
        screens = route.Endpoint.Definition.Screens;

        return true;
    }
    // The input publication of a seat whose authority's clock runs on another machine, the one record that carries
    // what the seat's applications engage there; a seat whose authority runs here reads that authority directly.
    private bool TryRemotePublication(int slot, out WorldInputPublication publication) => TryRemotePublication(slot: slot, publication: out publication, route: out _);
    private bool TryRemotePublication(int slot, out WorldInputPublication publication, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldAuthorityRoute? route) {
        publication = default;
        route = null;

        if (m_roster.IsPending(slot: slot) || (m_seatRouter.TryRoute(slot: slot) is not { Endpoint.ClockOwnedHere: false } routed)) {
            return false;
        }

        route = routed;

        return TryRouteInput(principal: m_roster.PrincipalOf(slot: slot), publication: out publication, route: routed);
    }
    /// <summary>Reports whether the seat's input source registry is currently admitted by its routed authority.</summary>
    public bool IsSeatInputAdmitted(int slot) => (!m_roster.IsPending(slot: slot) && (m_roster.Seat(slot: slot)?.Input is { Admitted: true }));
    /// <summary>Reports whether the seat's current continuous move push has been answered by its routed authority at or
    /// before <paramref name="bodyTick"/>.</summary>
    public bool IsSeatMoveAnswered(int slot, ulong bodyTick) =>
        (TrySeatInputAnswer(slot: slot, input: out var input, route: out var route, answer: out var answer) &&
        (route.Endpoint.ClockOwnedHere || input.IsMoveAnswered(answer: answer, bodyTick: bodyTick)));
    /// <summary>Reports whether the seat's latest move release to neutral has been answered by its routed authority at
    /// or before <paramref name="bodyTick"/>.</summary>
    public bool IsSeatMoveStoppedAnswered(int slot, ulong bodyTick) =>
        (TrySeatInputAnswer(slot: slot, input: out var input, route: out var route, answer: out var answer) &&
        (route.Endpoint.ClockOwnedHere || input.IsMoveStoppedAnswered(answer: answer, bodyTick: bodyTick)));
    /// <summary>Reports whether a held press on <paramref name="source"/> has been answered by the seat's routed
    /// authority at or before <paramref name="bodyTick"/>.</summary>
    public bool IsSeatSourcePressAnswered(int slot, string source, ulong bodyTick) =>
        (TrySeatInputAnswer(slot: slot, input: out var input, route: out var route, answer: out var answer) &&
        (route.Endpoint.ClockOwnedHere || input.IsSourcePressAnswered(source: source, answer: answer, bodyTick: bodyTick)));
    /// <summary>Reads the authority-tick round-trip lag observed on a seat's input stream.</summary>
    public ulong SeatMoveLagTicks(int slot, ulong bodyTick) =>
        ((TrySeatInputAnswer(slot: slot, input: out var input, route: out var route, answer: out var answer) && !route.Endpoint.ClockOwnedHere)
            ? input.ObservedLagTicks(answer: answer, bodyTick: bodyTick)
            : 0UL);

    /// <summary>Gets the simulated time the seats' views have advanced through, in seconds: the client's own clock, which
    /// runs on through a stalled delivery as the host steps, and what a seat's sent input and its prediction are timed
    /// against. Presentation time, never simulation state.</summary>
    public double SeatClockSeconds { get; private set; }
    /// <summary>Reads the seat clock in ticks of a simulation rate.</summary>
    /// <param name="rateHz">The rate, in ticks per second.</param>
    /// <returns>The whole ticks the seat clock has advanced through.</returns>
    public ulong SeatClockTicks(int rateHz) => ((ulong)Math.Floor(d: (SeatClockSeconds * rateHz)));
    /// <summary>Gets the batches a seat sent to an authority in another process, with the client tick each was sent at.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <returns>The seat's sent input.</returns>
    public WorldSeatSentInput SeatSentInput(int slot) => m_sentInput[slot];
    /// <summary>Reads the principal a seat's routed authority answers its input under, and the seat's route.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="owner">The input owner, when this returns <see langword="true"/>: the seat's own principal, or the
    /// one a forwarding authority stamps the seat's traveller with.</param>
    /// <param name="route">The seat's route, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the seat's input is admitted at its routed authority.</returns>
    public bool TrySeatInputOwner(int slot, out Principal owner, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldAuthorityRoute? route) {
        owner = default;
        route = null;
        if (!TryAdmittedSeat(input: out _, route: out var resolved, slot: slot) ||
            !TryRouteInput(principal: m_roster.PrincipalOf(slot: slot), publication: out var publication, route: resolved)) {
            return false;
        }

        owner = publication.Owner;
        route = resolved;
        return true;
    }
    // A seat whose input its routed authority admitted, with that input and route.
    private bool TryAdmittedSeat(int slot, out WorldSeatInput input, out WorldAuthorityRoute route) {
        input = null!;
        route = null!;
        if (
            m_roster.IsPending(slot: slot) ||
            (m_roster.Seat(slot: slot)?.Input is not { Admitted: true } resolvedInput) ||
            (m_seatRouter.TryRoute(slot: slot) is not { } resolvedRoute)
        ) {
            return false;
        }

        input = resolvedInput;
        route = resolvedRoute;
        return true;
    }
    private bool TrySeatInputAnswer(int slot, out WorldSeatInput input, out WorldAuthorityRoute route, out WorldInputAnswer? answer) {
        answer = null;
        if (!TryAdmittedSeat(input: out input, route: out route, slot: slot)) {
            return false;
        }
        if (!route.Endpoint.ClockOwnedHere &&
            TryRouteInput(principal: m_roster.PrincipalOf(slot: slot), publication: out var publication, route: route) &&
            route.Endpoint.Mirror.TryInputAnswer(answer: out var resolvedAnswer, owner: publication.Owner)) {
            answer = resolvedAnswer;
        }

        return true;
    }

    private readonly SeatGuessView m_seatGuess = new();

    /// <inheritdoc/>
    /// <remarks>This client's own world's scene asks here: <see cref="SeatGuessAt"/> with no endpoint.</remarks>
    public IWorldSeatGuess? SeatGuess => SeatGuessAt(endpoint: null);

    /// <summary>Returns the presenting seat's guess on its own input for the scene of one world: offered only while this
    /// client presents exactly one seat, and only to the scene of the world whose authority the seat's route names, for
    /// the body the route drives there.</summary>
    /// <param name="endpoint">The authority whose world the asking scene draws, or <see langword="null"/> for this
    /// client's own world.</param>
    /// <returns>The guess, or <see langword="null"/> when no guess is offered (<see cref="DescribeGuess"/> names why) or
    /// the seat's route names another world than the asking scene's.</returns>
    /// <remarks>The guess is drawn in that seat's own view alone (<see cref="WorldCreationInstances.GuessOverlay"/>),
    /// whatever else renders the scene, so the audience test counts every joined seat, pending ones included, only
    /// because a scene holds one guess layer.</remarks>
    public IWorldSeatGuess? SeatGuessAt(WorldAuthorityEndpoint? endpoint) {
        if ((BindGuessAudience(slot: out _) is not null) || (m_seatGuess.Route is not { } route)) { return null; }
        // The body index names a body of the route's world only, so no other world's scene is offered it.
        var here = ((endpoint is null)
            ? Mirrors(endpoint: route.Endpoint)
            : ReferenceEquals(objA: route.Endpoint, objB: endpoint));

        return (here ? m_seatGuess : null);
    }
    /// <summary>Reads whether this client offers a seat a guess and, when it does, the state of the seat's latest edge
    /// on a led channel and the figures it rests on. It writes nothing.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="channel">The led channel's name.</param>
    /// <returns>A one-line reading: <c>off(reason)</c> when no guess is offered to the seat, else the state, the seat's
    /// outstanding event sequence, the authority's answer (epoch, sequence, tick) and the presented tick and fraction.
    /// How long an outstanding edge shows is the guess layer's (<c>body.rig</c>'s <c>layer:</c> readings).</returns>
    public string DescribeGuess(int slot, string channel) {
        if (BindGuessAudience(slot: out var audience) is { } refusal) { return $"off({refusal})"; }
        if (audience != slot) { return "off(another seat presents)"; }

        return m_seatGuess.Describe(channel: channel);
    }
    // Decides the guess's audience once for a frame and binds the one seat's guess to it: null when exactly one seat is
    // joined on this client and it is admitted and routed to a body, else why not.
    private string? BindGuessAudience(out int slot) {
        var found = -1;

        slot = -1;
        for (var candidate = 0; (candidate < PlayerRoster.MaxSlots); candidate++) {
            if (m_roster.Seat(slot: candidate) is null) { continue; }
            if (found >= 0) { return "two or more seats"; }
            found = candidate;
        }
        if (found < 0) { return "no seat"; }
        if (m_roster.IsPending(slot: found)) { return "seat pending"; }
        if (m_roster.Seat(slot: found)!.Input is not { Admitted: true } input) { return "seat input not admitted"; }
        if ((m_seatRouter.TryRoute(slot: found) is not { } route) || (route.EntityIndex < 0)) { return "seat routes to no body"; }
        m_seatGuess.Bind(body: route.EntityIndex, input: input, presented: StateMirrorFor(endpoint: route.Endpoint), principal: m_roster.PrincipalOf(slot: found), route: route, slot: found);
        slot = found;

        return null;
    }

    // The one seat's guess for a frame: its producer, its route (whose authority answers it) and the mirror its picture
    // presents.
    private sealed class SeatGuessView : IWorldSeatGuess {
        private WorldSeatInput? m_input;
        private WorldStateMirror? m_presented;
        private Principal m_principal;

        public int Body { get; private set; } = -1;
        public int Slot { get; private set; } = -1;
        public WorldAuthorityRoute? Route { get; private set; }

        public void Bind(WorldSeatInput input, WorldAuthorityRoute route, WorldStateMirror presented, Principal principal, int body, int slot) {
            (m_input, Route, m_presented, m_principal, Body, Slot) = (input, route, presented, principal, body, slot);
        }
        public bool TryLead(string channel, out float level, out ulong edge) {
            level = 0f;
            edge = 0UL;
            if ((m_input is not { } input) || (m_presented is not { } presented)) { return false; }

            return input.TryLead(
                answer: Answer(),
                channel: channel,
                edge: out edge,
                level: out level,
                presentedFraction: presented.PresentationFraction,
                presentedTick: presented.Tick
            );
        }
        public string Describe(string channel) {
            if ((m_input is not { } input) || (m_presented is not { } presented)) { return "off(unbound)"; }

            var answer = Answer();
            var reading = input.ReadGuess(answer: answer, channel: channel, presentedFraction: presented.PresentationFraction, presentedTick: presented.Tick);
            var answered = ((answer is { } given) ? $"{given.Epoch}/{given.Sequence}@{given.Tick}" : "none");

            return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{(reading.State == WorldGuessState.InForce ? "lead" : "cell")}({reading.State}) level={reading.Level:0.##} outstanding={reading.Outstanding} epoch={reading.Epoch} answer={answered} presented={presented.Tick}+{presented.PresentationFraction:0.##}");
        }
        // The answer is read under the owner the route's authority publishes this body's input as.
        private WorldInputAnswer? Answer() => (((Route is { } route) && TryRouteInput(principal: m_principal, publication: out var publication, route: route) &&
            route.Endpoint.Mirror.TryInputAnswer(answer: out var answer, owner: publication.Owner)) ? answer : null);
    }
    /// <summary>Delivers committed text to the admitted input owner at its authority's next input tick.</summary>
    public void ObserveText(CommittedTextInput input) {
        if ((m_roster.PrincipalOf(slot: input.Slot) != input.Principal) || m_roster.IsPending(slot: input.Slot) ||
            (m_roster.Seat(slot: input.Slot)?.Input is not { } producer) || (m_seatRouter.TryRoute(slot: input.Slot) is not { } route)) { return; }
        _ = producer.ObserveText(input: input, tick: route.Endpoint.NextInputTick);
    }

    private int m_activePeerCount;
    private long m_activeRevision;
    private long m_renderPoseRevision;
    private WorldChannelTable m_channels;
    private int m_definitionRevision;
    private int m_responseRevision;
    private int m_holdingRevision;
    // The definition the latest state delivery handed over, before live state values were bound into it.
    private WorldDefinition? m_lastDelivered;
    private int m_solidResponseRevision;
    private int m_solidHoldingRevision;
    private WorldDocumentVersion m_documentVersion;

    // The rows a snapshot moved, handed to the state mirror's one refresh: the field and document rows its cell writes
    // moved, then the action-state rows its entries moved.
    private readonly int[] m_movedRows = new int[StateCapacity.MaxRows + WorldDocumentStateView.MaxMovedBodyState];

    // The accepted-lever applier (see WorldSessionLeverSink). Optional so a client composed without the presentation
    // services — a headless or test host — simply drops accepted levers rather than failing to construct.
    private WorldSessionLeverSink? m_levers;
    private int m_serverRevision;
    // The static-scene query field, rebuilt by WorldFramePresenter whenever the composed program changes and parked
    // here so every presentation consumer reads ONE evaluator: the chase camera's clearance sweep and the stamp
    // pool's limb probes ask the same geometry the same way. Unsupported placements are excluded individually;
    // null means no program has been composed yet, or the remaining combined field could not be built.
    private readonly WorldFieldSlot m_staticField = new();
    private WorldTargetRegisterTable m_targets;
    private ulong m_tick;
    private ulong m_engineTick;

    private readonly WorldStateMirror m_stateMirror;
    private readonly Dictionary<(string Name, int Slot), WorldNamedCameraFramer> m_namedCameras = new();

    /// <summary>Gets the named camera's presentation history for a seat. The window and filmed views share it.</summary>
    public WorldNamedCameraFramer NamedCameraFramer(string name, int slot) {
        var key = (name, slot);
        if (!m_namedCameras.TryGetValue(key, out var framer)) {
            m_namedCameras[key] = framer = new WorldNamedCameraFramer();
        }

        return framer;
    }
    private readonly WorldDocumentStateView m_stateView;

    private bool m_pendingStateInstall;

    /// <summary>The authority stamped on the latest delivered entity image.</summary>
    public string Authority => m_authority;
    /// <summary>Returns whether this client mirrors an endpoint's world, so that world's bodies, poses and rows are this
    /// client's own: the endpoint is an authority this process steps (<see cref="WorldAuthorityEndpoint.ClockOwnedHere"/>)
    /// under the identity this client's deliveries are stamped with. The one test of "the boot presentation's own world":
    /// an authority in another process is never mirrored here, even were it to carry the same identity (a join
    /// that would make it so is refused at the handshake, by name).</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns><see langword="true"/> when the endpoint's world is the one this client mirrors.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoint"/> is <see langword="null"/>.</exception>
    public bool Mirrors(WorldAuthorityEndpoint endpoint) {
        ArgumentNullException.ThrowIfNull(argument: endpoint);

        return (endpoint.ClockOwnedHere && string.Equals(a: endpoint.Authority, b: m_authority, comparisonType: StringComparison.Ordinal));
    }
    /// <summary>Returns whether two document identities name one document. An unstamped definition (a placeholder the
    /// authority has not yet delivered over) names no document, so two of them are never the same one: the one test every
    /// presentation read of "the same document" asks.</summary>
    /// <param name="left">One definition's <see cref="WorldDefinition.DocumentId"/>.</param>
    /// <param name="right">The other's.</param>
    /// <returns><see langword="true"/> when both are stamped and equal.</returns>
    public static bool SameDocument(string? left, string? right) =>
        (left is { Length: > 0 }) && string.Equals(a: left, b: right, comparisonType: StringComparison.Ordinal);
    /// <summary>The client's own world definition: the boot definition, then whatever the authority last delivered after
    /// an applied mutation batch or swap, each adopted through the state view so every state-bound value in it reads the
    /// cells this client was delivered, never the authority's arena. The frame source reads scene/screens from here on
    /// its next rebuild.</summary>
    public WorldDefinition Definition => m_stateView.Definition;
    /// <summary>The monotonic definition-delivery counter — bumped each time the server delivers a new definition. The
    /// frame source watches it to know a scene/screen change landed (distinct from a population/roster change).</summary>
    public int DefinitionRevision => m_definitionRevision;
    /// <summary>Gets the local selection used by all consumers of the displayed scene.</summary>
    public WorldPresentationFrames PresentationFrames { get; } = new();
    /// <summary>Gets the delivered rows with locally hidden frames removed.</summary>
    public WorldDefinition PresentationDefinition => PresentationFrames.Of(Definition);
    /// <summary>Gets the revision of a structural delivery or a local change in frame selection.</summary>
    public int PresentationRevision => unchecked(m_definitionRevision + PresentationFrames.Revision);
    WorldDefinition IWorldStampSource.Definition => PresentationDefinition;
    /// <summary>Monotonic counter bumped whenever any entity's active status changes across a snapshot delivery.</summary>
    public long ActiveRevision => m_activeRevision;
    /// <summary>Monotonic counter bumped whenever any active entity's render pose or active status changes.</summary>
    public long RenderPoseRevision => m_renderPoseRevision;
    /// <summary>Gets the monotonic solid-response counter: bumped with the response revision only when a solid
    /// placement is among the rows the delivery moved, so a consumer of solid geometry alone (the static query field)
    /// holds across a lamp or a display swapping its creation.</summary>
    public int SolidResponseRevision => m_solidResponseRevision;
    /// <summary>Gets the monotonic holding counter: bumped instead of the response revision (<see cref="WriteRevision"/>)
    /// when a delivery moved only placement holdings, so the scene reconciles its rows and composes again only for a row
    /// whose shown response it does not keep at hand.</summary>
    public int HoldingRevision => m_holdingRevision;
    /// <summary>Gets the monotonic counter bumped instead of <see cref="SolidResponseRevision"/> when a delivery moved
    /// only holdings and a solid row is among the rows it moved: the presentation query field rebuilds its responding part
    /// alone (<see cref="WorldQueryField"/>).</summary>
    public int SolidHoldingRevision => m_solidHoldingRevision;
    /// <summary>The version of the latest delivered definition, or <see langword="default"/> before the first delivery.</summary>
    public WorldDocumentVersion DocumentVersion => m_documentVersion;
    /// <summary>The client seat table.</summary>
    public PlayerRoster Roster => m_roster;
    /// <summary>Borrows the current static scene. Dispose the borrow when its last query has returned.</summary>
    public WorldFieldRead StaticField => m_staticField.Read();
    /// <summary>The latest snapshot's tick.</summary>
    public ulong Tick => m_tick;
    /// <summary>Gets the span of the stream the latest snapshot came in: the authority's own fan-out (stream zero) on its
    /// timeline, which moves at each restored checkpoint, or the spanned stream that feeds a remote client. Moves only
    /// with a snapshot, so every frame read in it reads that snapshot's poses; read it before <see cref="Tick"/>.</summary>
    public WorldStreamSpan Span => new(Closed: false, Generation: Volatile.Read(location: ref m_spanGeneration), Ordinal: 0L, Stream: m_spanStream);

    /// <summary>Gets the client's image revision: the ordinal of the latest record of <see cref="Span"/> whose content the
    /// client has applied, a document, rows, values or a snapshot; zero before any, and from the moment a span ends until
    /// the next span's first snapshot is applied. It moves only after a record's content is applied, so a reader that
    /// reads <see cref="Span"/>, then this, then the content reads content at least as new as the revision
    /// (<see cref="WorldFrameDelivery.Revision"/>).</summary>
    public long Revision => Interlocked.Read(location: ref m_revision);

    private ulong m_spanStream;
    private long m_spanGeneration;
    private long m_revision;
    // The client's one door: every record passes it on its stamp before anything the record carries is applied, so a
    // record of a replaced timeline never moves the client, and the first record of the next one runs WithdrawSpan
    // before it is applied.
    private readonly WorldStreamIngress m_ingress;
    /// <summary>Gets the number of records the client's ingress dropped: records of a timeline, or a stream, that a
    /// later one replaced.</summary>
    public long IngressRefusals => m_ingress.Refusals;
    /// <summary>The latest snapshot's engine tick — what a <c>StateAdvance</c> row's live value is computed at;
    /// never derived from <see cref="Tick"/> at a simulation rate.</summary>
    public ulong EngineTick => m_engineTick;

    private long m_arrivalTimestamp;

    /// <summary>Gets the engine ticks the authority's clock advanced between the latest image that advanced the tick and
    /// the image before it: the interval the interpolation spans, a sampled stream's whole interval rather than one
    /// tick's width. An image at the tick already held leaves it as it was.</summary>
    public ulong StepTicks { get; private set; }
    /// <summary>The presentation fraction since the last snapshot arrived, shared with session views.</summary>
    public float InterpolationAlpha => WorldSessionMirror.ResolveInterpolationAlpha(
        stepSeconds: ((float)FixedTickConversion.ToSeconds(ticks: StepTicks)), arrivalTimestamp: m_arrivalTimestamp);
    /// <summary>Gets the state mirror every presentation binding of this client reads through, refreshed at each
    /// state delivery and each tick, and resolved to row ordinals at each definition delivery.</summary>
    public WorldStateMirror StateMirror => m_stateMirror;

    /// <summary>Publishes the client's coherent definition, structural revision and delivered samples after each
    /// mirror delivery. The callback borrows the mirror synchronously on the boot client's presentation thread.</summary>
    public event Action<WorldDefinition, int, WorldStateMirror>? DeliveredState;

    private void PublishDeliveredState() => DeliveredState?.Invoke(Definition, m_definitionRevision, m_stateMirror);

    /// <summary>Returns the state mirror presentation reads an authority's rows through: this client's own
    /// <see cref="StateMirror"/> for the authority this client observes, and the authority's own followed mirror
    /// (<see cref="WorldAuthorityEndpoint.FollowState"/>) for any other, so a seat routed to another authority reads the
    /// rows of the document its rig names, at that authority's delivered tick.</summary>
    /// <param name="endpoint">The authority whose rows are read.</param>
    /// <returns>The mirror over that authority's delivered rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="endpoint"/> is <see langword="null"/>.</exception>
    public WorldStateMirror StateMirrorFor(WorldAuthorityEndpoint endpoint) {
        ArgumentNullException.ThrowIfNull(argument: endpoint);

        return (Mirrors(endpoint: endpoint) ? m_stateMirror : endpoint.FollowState());
    }

    // The shared per-seat live orbit. Camera-relative movement reads only its already-integrated yaw while composing
    // a world-frame intent; the deterministic simulation still receives ordinary fixed-point role channels and has
    // no camera dependency of its own.
    private readonly ulong[] m_lastSubmissionEpoch = new ulong[PlayerRoster.MaxSlots];
    private readonly ulong[] m_lastSubmissionTick = new ulong[PlayerRoster.MaxSlots];
    private readonly PlayerIntent[] m_lastSubmittedIntent = new PlayerIntent[PlayerRoster.MaxSlots];
    // Each seat's batches sent to an authority in another process, which its prediction replays.
    private readonly WorldSeatSentInput[] m_sentInput = [.. Enumerable.Range(start: 0, count: PlayerRoster.MaxSlots).Select(selector: static _ => new WorldSeatSentInput())];
    // The double-buffered per-entity tick poses (the interpolation endpoints), active flags, placements and pose epochs
    // (m_poses), the tick's palette/archetype image, and the per-entity correction easers. Every column grows with the
    // pose table (FitEntities) to the highest body a delivery names, never a fixed slot count; a reader asking past it
    // reads an unseen slot.
    private readonly WorldPoseTable m_poses = new();
    private Vector3[] m_color = [];
    // The kit row index per entity: the chase camera reads the framed body's collider through it.
    private byte[] m_kit = [];
    // The LOOK row index per entity — the frame source reads it to resolve each body's appearance (catalog rig vs.
    // creation stamp), scale, and gait amplitude. PRESENTATION-ONLY.
    private ushort[] m_look = [];
    // The attachment cases each entity's look composes it with, as the authority delivered them (EntitySnapshot.Wears),
    // each array replaced when a case moves and never written in place; and one more each time any entity's moved.
    private short[][] m_wears = [];
    private int m_wearsRevision;
    private BodyFacts[] m_facts = [];
    // The occupant-owned procedural rig. This is deliberately distinct from the authority-local entity index: a
    // seamless transfer may move the occupant to another slot without changing its implicit shape.
    private int[] m_generation = [];
    private RenderErrorEaser[] m_easers = [];
    // The per-frame resolved render poses (alpha-interpolated + eased) — what the frame source and anchors read.
    private Vector3[] m_renderPosition = [];
    private Quaternion[] m_renderOrientation = [];
    private string m_authority = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="WorldClient"/> class over the seat table it submits for
    /// through the authority table.</summary>
    /// <param name="roster">The client seat table (device metadata, seat controllers, pending state).</param>
    /// <param name="definition">The boot world definition — the initial live definition the frame source reads.</param>
    /// <param name="composition">The shared live composition-override store (also read by the frame source's composer);
    /// <see cref="DeliverComposition"/> applies accepted overrides into it.</param>
    /// <param name="seatRouter">The CAS-published authority table every seat-facing consumer shares.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldClient(PlayerRoster roster, WorldDefinition definition, WorldCompositionState composition, WorldSeatAuthorityRouter seatRouter) {
        ArgumentNullException.ThrowIfNull(argument: roster);
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: composition);
        ArgumentNullException.ThrowIfNull(argument: seatRouter);

        m_roster = roster;
        m_seatRouter = seatRouter;
        m_stateView = new WorldDocumentStateView(clock: () => (m_tick, m_engineTick), delivered: definition);
        m_channels = WorldChannelTable.For(definition: Definition);
        m_targets = WorldTargetRegisterTable.Compile(
            registers: Definition.TargetRegisters
        );
        m_composition = composition;
        m_levers = null;
        m_stateMirror = new WorldStateMirror(view: m_stateView);
        m_stateMirror.Delivered += PublishDeliveredState;
        m_ingress = new WorldStreamIngress(withdraw: WithdrawSpan);
    }

    // Grows every per-entity column to the pose table's length, the new slots unseen: identity attitudes and reset
    // easers. Called after the pose table admits an entry, before the entry's columns are written.
    private void FitEntities() {
        var length = m_poses.Capacity;
        var from = m_color.Length;

        if (length <= from) { return; }
        Array.Resize(array: ref m_color, newSize: length);
        Array.Resize(array: ref m_kit, newSize: length);
        Array.Resize(array: ref m_look, newSize: length);
        Array.Resize(array: ref m_wears, newSize: length);
        m_wears.AsSpan(start: from).Fill(value: []);
        Array.Resize(array: ref m_facts, newSize: length);
        Array.Resize(array: ref m_generation, newSize: length);
        Array.Resize(array: ref m_easers, newSize: length);
        Array.Resize(array: ref m_renderPosition, newSize: length);
        Array.Resize(array: ref m_renderOrientation, newSize: length);
        m_renderOrientation.AsSpan(start: from).Fill(value: Quaternion.Identity);
        for (var index = from; (index < length); index++) { m_easers[index].Reset(); }
    }

    /// <summary>Whether another live, claimed slot resolves to <paramref name="body"/> this tick. Used only after
    /// <see cref="SubmitAuthorityIntents"/> has established that the unclaimed seat's own submission carries no input, so
    /// only background plumbing yields to the deliberate claim.</summary>
    /// <param name="live">Which roster slots are live for this tick.</param>
    /// <param name="targets">Each live slot's resolved drive target.</param>
    /// <param name="body">The unclaimed seat's target body.</param>
    /// <param name="exceptSlot">The unclaimed seat to exclude from the search.</param>
    /// <returns><see langword="true"/> when another live, claimed slot targets the same body; otherwise
    /// <see langword="false"/>.</returns>
    private bool ClaimedElsewhereTargets(ReadOnlySpan<bool> live, ReadOnlySpan<int> targets, int body, int exceptSlot) {
        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (
                (slot != exceptSlot) &&
                live[slot] &&
                (targets[slot] == body) &&
                m_roster.IsClaimed(slot: slot)
            ) {
                return true;
            }
        }

        return false;
    }
    // The world direction a (forward, strafe) pair commands, laid onto the plane the body stands on.
    //
    // The reference is the CAMERA's own heading in world axes — the same yaw the planar pair is rotated by — never
    // the body's facing. The two are independent whenever the body does not turn to its travel, and resolving the
    // stick against the body would add its heading a second time: a seat looking one way while running another would
    // be sent a direction wrong by exactly the angle between them.
    //
    // The whole camera frame is then carried onto the surface by the shortest arc from world up to the body's up,
    // rather than either camera axis being projected onto it. Projecting ANCHORS the basis to one axis, and every
    // such basis dies on a whole RING — wherever the anchor lines up with the surface normal, its projection
    // vanishes and its direction is decided by rounding, which reverses the commanded direction between ticks on a
    // wobble of a hundredth. Rotating the frame instead leaves one singular POINT, the body's up exactly opposite
    // world up, where the shortest arc is ambiguous; a ring is reachable by walking, a point is not.
    private static Vector3 ComposeMoveDirection(float forward, float strafe, float yaw, Quaternion alignment) {
        UnitDisc(
            forward: ref forward,
            strafe: ref strafe
        );

        if (
            (forward == 0f) &&
            (strafe == 0f)
        ) {
            return Vector3.Zero;
        }

        var sin = MathF.Sin(x: yaw);
        var cos = MathF.Cos(x: yaw);
        // The camera's world heading and the right that goes with it: the pair path's Rotate written as two axes.
        var camForward = new Vector3(
            x: -sin,
            y: 0f,
            z: -cos
        );
        var camRight = new Vector3(
            x: cos,
            y: 0f,
            z: -sin
        );

        if (alignment == Quaternion.Identity) {
            // A body standing on world up gets the pair rotation back exactly — no transform, no rounding.
            return ((camForward * forward) + (camRight * strafe));
        }

        return ((Vector3.Transform(
            rotation: alignment,
            value: camForward
        ) * forward) + (Vector3.Transform(
            rotation: alignment,
            value: camRight
        ) * strafe));
    }
    /// <summary>The move composition — the determinism seam <c>WorldMotion</c>'s <c>MoveFrame</c> remarks
    /// promise: every movement contribution is rotated into WORLD axes here, before it reaches the wire, so the sim
    /// only ever reads a world-frame vector and never a camera pose. Two producers fold: the seat's held channel
    /// rows (already summed by <see cref="SeatController.HeldIntent"/>), rotated by the frame the world declared on
    /// its MoveAdvance/MoveStrafe pair (<see cref="WorldChannelTable.MoveFrame"/> — <see cref="ChannelFrame.Camera"/>
    /// by the camera yaw, <see cref="ChannelFrame.Heading"/> by the body's authoritative HEADING off the wire
    /// (<see cref="WorldAuthorityEndpoint.TryEntityHeading(int, out float)"/> — never the drawn attitude),
    /// <see cref="ChannelFrame.World"/> not at all), and the stick's <c>player.move</c> or <c>player.move.strafe</c>
    /// sample, camera-framed by those verbs' definition. A <c>player.move</c> stick or a camera-framed channel row
    /// latches its camera yaw when movement begins (<see cref="SeatController.CameraFrameYaw"/>) and turns it only with
    /// the look the player turns, so a camera following the body never bends the push, while
    /// <c>player.move.strafe</c> follows the live look yaw every tick. Held free look temporarily resolves that stick against authoritative body
    /// heading instead, fully decoupling camera orbit from locomotion. Each pair is clamped to the
    /// unit disc before its rotation (two full keys are one direction at full speed), the two are summed and clamped
    /// once per axis (the fold's rule). Nothing here writes the body's facing: a kit with
    /// <see cref="WorldMotion.Facing"/> turns the body toward its push in the simulation, and
    /// <c>player.steer</c>, <c>player.look.steer</c> or a first-person look composes the FaceX/FaceZ aim after this,
    /// which outranks it there. Under a kit on the sim's own
    /// <see cref="MotionMoveFrame.Heading"/> arm nothing rotates (the validator keeps such a world's pair
    /// World-framed) — the stick folds in raw beside the rows. The kit is the body's own, as its authority last
    /// delivered it. Under <see cref="MotionMoveFrame.Aim"/>, while the delivered body is held up by a free hold
    /// and the seat is not free-looking, rows and stick both resolve against the camera's live yaw and pitch, the
    /// vertical part riding the <c>MoveUp</c> role. Nothing rotates either for a seat its authority holds
    /// captured on a device (<see cref="WorldAuthorityEndpoint.DrivesDevice"/>): the rows and the stick sum raw, so a
    /// screen's pad and a board's rules read right as right whichever way the camera faces.</summary>
    /// <param name="slot">The 0-based local seat whose camera and body frame the movement.</param>
    /// <param name="bodyIndex">The 0-based entity index this submission will drive.</param>
    /// <param name="endpoint">The authority that owns the body and supplies its current orientation.</param>
    /// <param name="definition">The definition of the instance receiving the intent.</param>
    /// <param name="intent">The seat's held-row intent (no stick sample in it).</param>
    /// <returns><paramref name="intent"/> with <c>MoveAdvance</c>/<c>MoveStrafe</c> composed into world axes; unchanged when
    /// nothing moves or the body pose the frame needs is unavailable.</returns>
    private PlayerIntent ComposeMoveFrame(int slot, int bodyIndex, WorldAuthorityEndpoint endpoint, WorldDefinition definition, PlayerIntent intent) {
        if (m_roster.Seat(slot: slot) is not { } seat) {
            return intent;
        }

        var channels = seat.Channels;
        var roles = channels.RoleOrdinals;
        var rowForward = ((float)((double)roles.Read(
            intent: in intent,
            role: ChannelRole.MoveAdvance
        )));
        var rowStrafe = ((float)((double)roles.Read(
            intent: in intent,
            role: ChannelRole.MoveStrafe
        )));
        var move = seat.Move;
        var stick = move.Value;
        var stickForward = ((float)stick.Y);
        var stickStrafe = ((float)stick.X);
        var rowsMove = ((rowForward != 0f) || (rowStrafe != 0f));
        var stickMoves = ((stickForward != 0f) || (stickStrafe != 0f));
        var stickLatches = (stickMoves && (move.Behavior == SeatMoveBehavior.LatchedCamera));

        if (
            !rowsMove &&
            !stickMoves
        ) {
            // Nothing moves: the camera-frame latch releases, so the next movement re-reads the camera.
            seat.CameraFrameYaw = null;

            return intent;
        }
        if (endpoint.DrivesDevice(index: bodyIndex) || (TryRemotePublication(slot: slot, publication: out var remote) && remote.DrivesDevice)) {
            // A device's controls are the seat's own: the pair reaches the screen's pad or the board's rules as
            // pressed, never rotated into the world, and no facing is written for the idle avatar.
            seat.CameraFrameYaw = null;

            return (stickMoves
                ? WriteMove(
                    forward: (rowForward + stickForward),
                    intent: intent,
                    roles: roles,
                    strafe: (rowStrafe + stickStrafe)
                )
                : intent);
        }

        // The frame is the body's own kit's, as the authority last delivered it: a kit selected by state (noclip, a
        // craft) moves in its own frame, not the world's default seat kit's.
        if (!endpoint.Mirror.TryReadBody(
            body: out var body,
            index: bodyIndex
        )) {
            return intent;
        }

        var kits = definition.Kits;
        var moveFrame = ((body.Kit < kits.Count)
            ? kits[body.Kit].Motion.MoveFrame
            : MotionMoveFrame.Heading
        );

        if (!moveFrame.SubmitsWorldAxes()) {
            return WriteMove(
                forward: (rowForward + stickForward),
                intent: intent,
                roles: roles,
                strafe: (rowStrafe + stickStrafe)
            );
        }

        var frame = channels.MoveFrame;
        // A seat whose control frames a held face by the body (seatControl.faceFrame) moves in the body's own heading while
        // its body holds one: the camera orbits without changing which push climbs, and no travel turns the heading.
        var onFace = (
            ((definition.Views.SeatControl.FaceFrame == WorldSeatFaceFrame.Body) &&
            ((body.Facts & BodyFacts.HoldingUnwalkable) != 0)) ||
            ((definition.Views.SeatControl.HeadingFrame is not null) &&
            HeadingFramed(bodyIndex: bodyIndex, binding: definition.Views.SeatControl.HeadingFrame, mirror: endpoint.Mirror.FollowState(), slot: slot))
        );

        if (onFace) {
            stickLatches = false;

            if (frame == ChannelFrame.Camera) {
                frame = ChannelFrame.Heading;
            }
        }

        var headingFramed = (seat.FreeLooking || onFace);
        var bodyOrientation = Quaternion.Identity;
        var bodyHeading = 0f;

        if (
            ((definition.Views.SeatControl.YawReference == WorldSeatYawReference.Body) || roles.HasMoveDirection) &&
            !endpoint.TryEntityPose(
            index: bodyIndex,
            orientation: out bodyOrientation,
            position: out _
        )
        ) {
            return intent;
        }
        if (
            ((frame == ChannelFrame.Heading) || (headingFramed && stickMoves)) &&
            !endpoint.TryEntityHeading(
            heading: out bodyHeading,
            index: bodyIndex
        )
        ) {
            return intent;
        }

        var liveCameraYaw = seat.View.LogicalYaw(
            views: definition.Views,
            bodyOrientation: bodyOrientation
        );

        if (
            (moveFrame == MotionMoveFrame.Aim) &&
            ((body.Facts & BodyFacts.Unsupported) != 0) &&
            !seat.FreeLooking
        ) {
            seat.CameraFrameYaw = null;

            UnitDisc(
                forward: ref rowForward,
                strafe: ref rowStrafe
            );
            UnitDisc(
                forward: ref stickForward,
                strafe: ref stickStrafe
            );

            return ComposeAim(
                bodyOrientation: bodyOrientation,
                forward: (rowForward + stickForward),
                intent: intent,
                pitch: seat.View.LogicalPitch(views: definition.Views),
                roles: roles,
                strafe: (rowStrafe + stickStrafe),
                view: seat.View,
                yaw: liveCameraYaw
            );
        }

        var latchedCameraYaw = (seat.CameraFrameYaw ?? liveCameraYaw);
        var latchesCameraYaw = (
            ((frame == ChannelFrame.Camera) && rowsMove) ||
            stickLatches
        );

        seat.CameraFrameYaw = (latchesCameraYaw
            ? latchedCameraYaw
            : null
        );

        var rowYaw = (frame switch {
            ChannelFrame.Camera => latchedCameraYaw,
            ChannelFrame.Heading => bodyHeading,
            _ => 0f,
        });
        var stickYaw = (headingFramed
            ? bodyHeading
            : (stickLatches
                ? latchedCameraYaw
                : liveCameraYaw
        ));

        UnitDisc(
            forward: ref rowForward,
            strafe: ref rowStrafe
        );
        UnitDisc(
            forward: ref stickForward,
            strafe: ref stickStrafe
        );

        var (rowWorldForward, rowWorldStrafe) = Rotate(
            forward: rowForward,
            strafe: rowStrafe,
            yaw: rowYaw
        );
        var (stickWorldForward, stickWorldStrafe) = Rotate(
            forward: stickForward,
            strafe: stickStrafe,
            yaw: stickYaw
        );

        intent = WriteMove(
            forward: (rowWorldForward + stickWorldForward),
            intent: intent,
            roles: roles,
            strafe: (rowWorldStrafe + stickWorldStrafe)
        );

        // The full world direction, when the world declares the triple. The planar pair above stays written — the
        // gates that ask merely WHETHER movement was commanded read it, and it remains the answer for a body whose
        // up is world up — but on any other surface it cannot carry the direction, so the sim prefers this.
        //
        // Composed from what the player is LOOKING at, not from a world axis: the camera's forward laid onto the
        // body's own tangent plane, and the stick resolved against that. This is the only frame that stays meaningful
        // when the body's up is arbitrary, and it is one the player can predict, because both terms are on screen.
        // Where the body stands on world up and the camera yaws about it, it reproduces the planar pair exactly.
        if (roles.HasMoveDirection) {
            intent = WriteMoveDirection(
                bodyOrientation: bodyOrientation,
                intent: intent,
                roles: roles,
                view: seat.View,
                rowForward: rowForward,
                rowStrafe: rowStrafe,
                rowYaw: rowYaw,
                stickForward: stickForward,
                stickStrafe: stickStrafe,
                stickYaw: stickYaw
            );
        }

        return intent;
    }
    /// <summary>The steer composition: held pointer <c>player.steer</c> writes the camera's full world facing, while
    /// an Axis2D <c>player.look.steer</c> sample writes planar yaw only so action-game look turns an upright body and
    /// vertical look remains camera pitch. The sim's own facing snap does the turning. Input
    /// composition only, like <see cref="ComposeMoveFrame"/>: no camera pose reaches the sim, only a commanded
    /// direction. Only meaningful under a world yaw reference (the validator refuses steer arming beside a body-relative
    /// one: a camera that follows the body cannot also lead it).</summary>
    private PlayerIntent ComposeSteer(int slot, int bodyIndex, WorldAuthorityEndpoint endpoint, WorldDefinition definition, PlayerIntent intent) {
        if (
            (m_roster.Seat(slot: slot) is not { } seat) ||
            (!seat.PointerSteering && !seat.LookFacesBody && !seat.View.FirstPersonLook) ||
            (definition.Views.SeatControl.YawReference != WorldSeatYawReference.World) ||
            !endpoint.TryEntityPose(
            index: bodyIndex,
            orientation: out var bodyOrientation,
            position: out _
        )
        ) {
            return intent;
        }

        var channels = seat.Channels;
        var roles = channels.RoleOrdinals;

        if (
            (roles.FaceX < 0) ||
            (roles.FaceZ < 0) ||
            (seat.PointerSteering && !seat.View.FirstPersonLook && (roles.FaceY < 0))
        ) {
            return intent;
        }

        var yaw = seat.View.LogicalYaw(
            views: definition.Views,
            bodyOrientation: bodyOrientation
        );
        // The orbit's pitch is the eye's elevation above the target, so the camera looks DOWN by that angle.
        var pitch = seat.View.LogicalPitch(views: definition.Views);
        var planar = ((seat.PointerSteering && !seat.View.FirstPersonLook)
            ? MathF.Cos(x: pitch)
            : 1f
        );

        return WriteFacing(
            facing: new Vector3(
                x: (-MathF.Sin(x: yaw) * planar),
                y: ((seat.PointerSteering && !seat.View.FirstPersonLook)
                    ? -MathF.Sin(x: pitch)
                    : 0f),
                z: (-MathF.Cos(x: yaw) * planar)
            ),
            intent: intent,
            roles: roles
        );
    }
    // The Aim composition (MotionMoveFrame.Aim, while a free hold holds the body): the (forward, strafe) command
    // resolved against the camera's whole view, yaw and pitch. The view direction at yaw ψ and pitch θ is
    // (-sin ψ cos θ, -sin θ, -cos ψ cos θ), the orbit's convention, where a positive pitch is the eye above its target
    // looking down. Forward therefore splits into cos θ along the camera's planar heading, which rides the planar pair
    // (and the triple, when declared) exactly as a World frame's would, and -sin θ along the body's up, which is added
    // to the MoveUp role the free hold's thrust reads, beside whatever the rise rows hold. Strafe stays level. The
    // command's length is kept across the split, so the body flies the view ray at the speed it walks the plane. The
    // body faces the camera's heading while it moves.
    private static PlayerIntent ComposeAim(RoleChannelOrdinals roles, PlayerIntent intent, WorldSeatViewState view, Quaternion bodyOrientation, float forward, float strafe, float yaw, float pitch) {
        UnitDisc(
            forward: ref forward,
            strafe: ref strafe
        );

        var (sinPitch, cosPitch) = MathF.SinCos(x: pitch);
        var level = (forward * cosPitch);
        var (worldForward, worldStrafe) = Rotate(
            forward: level,
            strafe: strafe,
            yaw: yaw
        );

        intent = WriteMove(
            forward: worldForward,
            intent: intent,
            roles: roles,
            strafe: worldStrafe
        );

        if (roles.HasMoveDirection) {
            intent = WriteMoveDirection(
                bodyOrientation: bodyOrientation,
                intent: intent,
                roles: roles,
                rowForward: level,
                rowStrafe: strafe,
                rowYaw: yaw,
                stickForward: 0f,
                stickStrafe: 0f,
                stickYaw: 0f,
                view: view
            );
        }

        intent = roles.Write(
            intent: intent,
            role: ChannelRole.MoveUp,
            value: FixedQ4816.Clamp(
                value: (roles.Read(
                    intent: in intent,
                    role: ChannelRole.MoveUp
                ) + FixedQ4816.FromDouble(value: (-forward * sinPitch))),
                minimum: -FixedQ4816.One,
                maximum: FixedQ4816.One
            )
        );

        if (
            (roles.FaceX < 0) ||
            (roles.FaceZ < 0)
        ) {
            return intent;
        }

        var (sinYaw, cosYaw) = MathF.SinCos(x: yaw);

        return WriteFacing(
            facing: new Vector3(
                x: -sinYaw,
                y: 0f,
                z: -cosYaw
            ),
            intent: intent,
            roles: roles
        );
    }
    // Whether the seat control's heading-frame binding reads nonzero for the seat's body, read through one lease per local
    // seat bound to the mirror and body the composition addresses (WorldSeatViewControl.HeadingFrame).
    private bool HeadingFramed(int slot, int bodyIndex, BindableScalar? binding, WorldStateMirror mirror) {
        if (binding is not { } scalar) {
            return false;
        }
        if ((scalar.State is null) && (scalar.Keys is null)) {
            return ((scalar.Literal ?? 0f) != 0f);
        }
        if (slot >= m_headingReads.Length) {
            Array.Resize(array: ref m_headingReads, newSize: (slot + 1));
        }

        var reads = (m_headingReads[slot] ??= new WorldStateLease());

        reads.Bind(bodyIndex: bodyIndex, mirror: mirror);

        return (reads.Scalar(fallback: 0f, scalar: in scalar) != 0f);
    }

    private WorldStateLease?[] m_headingReads = [];

    // Writes a commanded world facing to the Face roles the world claims; an unclaimed role is left out.
    private static PlayerIntent WriteFacing(RoleChannelOrdinals roles, PlayerIntent intent, Vector3 facing) {
        intent = roles.Write(
            intent: intent,
            role: ChannelRole.FaceX,
            value: FixedQ4816.FromDouble(value: facing.X)
        );
        intent = roles.Write(
            intent: intent,
            role: ChannelRole.FaceY,
            value: FixedQ4816.FromDouble(value: facing.Y)
        );

        return roles.Write(
            intent: intent,
            role: ChannelRole.FaceZ,
            value: FixedQ4816.FromDouble(value: facing.Z)
        );
    }
    // The inverse of WorldBody's world-frame read (planarTarget = (MoveStrafe, -MoveAdvance) in world X/Z): rotate a
    // frame-relative (forward, strafe) pair by the frame's yaw into that same world-frame pair.
    private static (float Forward, float Strafe) Rotate(float forward, float strafe, float yaw) {
        if (yaw == 0f) {
            return (forward, strafe);
        }

        var sin = MathF.Sin(x: yaw);
        var cos = MathF.Cos(x: yaw);

        return (((forward * cos) + (strafe * sin)), ((strafe * cos) - (forward * sin)));
    }
    // Clamps a (forward, strafe) pair to the unit disc BEFORE its rotation (the sim's own PlanarIntent rule): two full
    // keys are one direction at full speed, and a rotated component then never leaves [-1, 1] — a per-axis clamp after
    // the rotation would bend the direction by up to ~8° with the yaw, and the facing would show it.
    private static void UnitDisc(ref float forward, ref float strafe) {
        var length = MathF.Sqrt(x: ((forward * forward) + (strafe * strafe)));

        if (length > 1f) {
            forward /= length;
            strafe /= length;
        }
    }
    private static PlayerIntent WriteMove(RoleChannelOrdinals roles, PlayerIntent intent, float forward, float strafe) {
        var negativeOne = -FixedQ4816.One;

        intent = roles.Write(
            intent: intent,
            role: ChannelRole.MoveAdvance,
            value: FixedQ4816.Clamp(
                value: FixedQ4816.FromDouble(value: forward),
                minimum: negativeOne,
                maximum: FixedQ4816.One
            )
        );

        return roles.Write(
            intent: intent,
            role: ChannelRole.MoveStrafe,
            value: FixedQ4816.Clamp(
                value: FixedQ4816.FromDouble(value: strafe),
                minimum: negativeOne,
                maximum: FixedQ4816.One
            )
        );
    }
    private static PlayerIntent WriteMoveDirection(
        RoleChannelOrdinals roles,
        PlayerIntent intent,
        WorldSeatViewState view,
        Quaternion bodyOrientation,
        float rowForward,
        float rowStrafe,
        float rowYaw,
        float stickForward,
        float stickStrafe,
        float stickYaw
    ) {
        var up = Vector3.Transform(
            rotation: bodyOrientation,
            value: Vector3.UnitY
        );

        if (up.LengthSquared() <= 0f) {
            return intent;
        }

        var alignment = view.CarriedUpAlignment(up: up);

        // The two contributions fold exactly as the planar pair's do: each clamped to the unit disc against its OWN
        // frame yaw, summed, and the sum clamped once.
        var direction = (ComposeMoveDirection(
            alignment: alignment,
            forward: rowForward,
            strafe: rowStrafe,
            yaw: rowYaw
        ) + ComposeMoveDirection(
            alignment: alignment,
            forward: stickForward,
            strafe: stickStrafe,
            yaw: stickYaw
        ));
        var length = direction.Length();

        if (length > 1f) {
            direction /= length;
        }

        intent = roles.Write(
            intent: intent,
            role: ChannelRole.MoveX,
            value: FixedQ4816.FromDouble(value: direction.X)
        );
        intent = roles.Write(
            intent: intent,
            role: ChannelRole.MoveY,
            value: FixedQ4816.FromDouble(value: direction.Y)
        );

        return roles.Write(
            intent: intent,
            role: ChannelRole.MoveZ,
            value: FixedQ4816.FromDouble(value: direction.Z)
        );
    }

    /// <summary>Reads a seat's live facing, the yaw its stick movement is framed against (the same yaw intent
    /// composition reads), and the turn one tick of full right-stick look deflection gives it under the seat's look
    /// preference.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="yaw">The facing yaw, in radians (0 faces -Z, a quarter turn faces -X).</param>
    /// <param name="yawPerTick">The yaw change, in radians, of one tick at full positive X deflection: negative, since
    /// a look to the right lowers the yaw, unless the preference inverts it.</param>
    /// <returns><see langword="true"/> when the seat is joined and its body's pose is known.</returns>
    public bool TrySeatLook(int slot, out float yaw, out float yawPerTick) =>
        TrySeatLook(slot: slot, yaw: out yaw, yawPerTick: out yawPerTick, latchedMoveYaw: out _);
    /// <summary>Reads a seat's live facing, the yaw its stick movement is framed against when latched, and the turn one
    /// tick of full right-stick look deflection gives it under the seat's look preference.</summary>
    public bool TrySeatLook(int slot, out float yaw, out float yawPerTick, out float? latchedMoveYaw) {
        yaw = 0f;
        yawPerTick = 0f;
        latchedMoveYaw = null;
        if ((m_roster.Seat(slot: slot) is not { } seat) || (m_seatRouter.TryRoute(slot: slot) is not { } route)) {
            return false;
        }

        var definition = route.Endpoint.Definition;

        if (!route.Endpoint.TryEntityPose(index: route.EntityIndex, orientation: out var bodyOrientation, position: out _)) {
            return false;
        }

        var preference = (seat.Profile?.SeatLook ?? definition.PlayerDefaults.SeatLook);

        yaw = seat.View.LogicalYaw(bodyOrientation: bodyOrientation, views: definition.Views);
        yawPerTick = ((-preference.StickLookRate / definition.SimulationRateHz) * (preference.InvertYaw ? -1f : 1f));
        latchedMoveYaw = ((seat.FreeLooking && route.Endpoint.TryEntityHeading(heading: out var freeHeading, index: route.EntityIndex))
            ? freeHeading
            : ((seat.Move.Behavior == SeatMoveBehavior.LatchedCamera) ? seat.CameraFrameYaw : null));
        return true;
    }
    /// <summary>Consumes each seat's right-stick and toggled motion-control samples into its seat-owned view state
    /// exactly once this tick, then runs the world's follow camera for a seat with no manual look input. Gyro is
    /// angular velocity in the provider-neutral gamepad frame (+X right, +Y up, +Z back); the seat preference applies
    /// independent per-axis dead zones/inversion and two authored 3D projections to produce semantic look-right/up
    /// rates. Stick and gyro combine before one allocation-free view nudge/lock. An explicit held recenter remains
    /// higher priority and wins that frame. Each seat's view records the tick's whole step, which a frame between
    /// ticks interpolates across (<see cref="WorldSeatViewState.PresentedLook"/>).</summary>
    /// <param name="deltaSeconds">The fixed tick's length, in seconds.</param>
    /// <param name="carried">Whether a tick of the authority behind an endpoint is about to execute beside the frame
    /// and carry this step: a seat routed to such an endpoint holds its step until <see cref="PresentSeatLook"/>
    /// names the endpoint (<see cref="WorldSeatViewState.CompleteTick"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="carried"/> is <see langword="null"/>.</exception>
    public void AdvanceSeatViews(float deltaSeconds, Func<WorldAuthorityEndpoint, bool> carried) {
        ArgumentNullException.ThrowIfNull(argument: carried);
        SeatClockSeconds += deltaSeconds;

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (m_roster.Seat(slot: slot) is not { } seat) {
                continue;
            }

            seat.View.BeginTick();
            AdvanceSeatView(
                deltaSeconds: deltaSeconds,
                seat: seat,
                slot: slot
            );
            seat.View.CompleteTick(held: ((m_seatRouter.TryRoute(slot: slot)?.Endpoint is { } endpoint) && carried(arg: endpoint)));
        }
    }
    /// <summary>Presents the look step each seat routed to an endpoint holds, once that endpoint's tick has been
    /// collected (<see cref="WorldSeatViewState.PresentHeldStep"/>).</summary>
    /// <param name="endpoint">The endpoint whose tick was collected, or <see langword="null"/> for every seat.</param>
    public void PresentSeatLook(WorldAuthorityEndpoint? endpoint) {
        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (
                (m_roster.Seat(slot: slot) is { } seat) &&
                ((endpoint is null) || ReferenceEquals(objA: m_seatRouter.TryRoute(slot: slot)?.Endpoint, objB: endpoint))
            ) {
                seat.View.PresentHeldStep();
            }
        }
    }

    private void AdvanceSeatView(SeatController seat, int slot, float deltaSeconds) {
        var route = m_seatRouter.Route(slot: slot);
        var definition = route.Endpoint.Definition;

        var preference = (seat.Profile?.SeatLook ?? definition.PlayerDefaults.SeatLook);
        var look = seat.Look;
        var motionLook = (seat.MotionControlsActive
            ? preference.Gyro.Project(angularVelocity: seat.MotionAngularVelocity)
            : Vector2.Zero
        );
        var lookRate = (new Vector2(
            x: (((float)look.Value.X) * preference.StickLookRate),
            y: (((float)look.Value.Y) * preference.StickLookRate)
        ) + motionLook);
        var looking = (
            look.IsActive ||
            seat.MotionControlsActive ||
            seat.FreeLooking ||
            seat.Orbiting ||
            seat.PointerSteering
        );

        var inPlaceTurn = seat.View.ObserveCarry(
            carries: route.Endpoint.Mirror.Carries,
            clockOwnedHere: route.Endpoint.ClockOwnedHere,
            index: route.EntityIndex,
            routeEpoch: route.Epoch,
            yawReference: definition.Views.SeatControl.YawReference
        );
        if (inPlaceTurn != 0f) {
            seat.TurnCameraFrame(turn: inPlaceTurn, yawReference: definition.Views.SeatControl.YawReference);
        }

        // A body that jumped (posed, teleported, or handed to another authority) carries the look with it, ahead of
        // this tick's nudge.
        if (route.Endpoint.TryEntityHeading(
            index: route.EntityIndex,
            heading: out var observedHeading,
            poseEpoch: out var observedEpoch
        ) && seat.View.ObserveBody(
            control: definition.Views.SeatControl,
            heading: observedHeading,
            keptTurn: out var keptTurn,
            poseEpoch: observedEpoch,
            routeEpoch: route.Epoch
        )) {
            seat.TurnCameraFrame(turn: keptTurn, yawReference: definition.Views.SeatControl.YawReference);
        }

        seat.TurnLook(
            input: lookRate,
            yawScale: deltaSeconds,
            pitchScale: deltaSeconds,
            preference: preference,
            views: definition.Views
        );

        // A held recenter drives the camera round behind the body EVERY tick — the body turning under it drags
        // the camera along — and wins over both this tick's look nudge and the follow below.
        if (seat.Recentering) {
            if (route.Endpoint.TryEntityHeading(
                index: route.EntityIndex,
                heading: out var recenterHeading
            )) {
                seat.View.RecenterLook(
                    targetYaw: recenterHeading,
                    views: definition.Views
                );
            }

            return;
        }

        if (
            looking || seat.View.FirstPersonLook ||
            (definition.Views.SeatControl.Follow is not { } follow) ||
            (!follow.WhileIdle && !seat.MovementHeld) ||
            !route.Endpoint.TryEntityHeading(
            index: route.EntityIndex,
            heading: out var heading
        )
        ) {
            return;
        }

        seat.View.Follow(
            targetYaw: heading,
            rate: follow.Rate,
            deltaSeconds: deltaSeconds
        );
    }

    /// <summary>Attaches the accepted-lever applier. Composition-root wiring, done after construction because the
    /// presentation services it writes are themselves built around the client.</summary>
    /// <param name="levers">The applier accepted levers dispatch through.</param>
    public void AttachSessionLevers(WorldSessionLeverSink levers) {
        ArgumentNullException.ThrowIfNull(argument: levers);

        m_levers = levers;
    }
    /// <summary>The entity's render body color: a joined seat composes client-side (profile color with the
    /// pending-gray desaturation folded in); every other entity carries the snapshot's color.</summary>
    /// <param name="index">The 0-based entity index.</param>
    public Vector3 BodyColor(int index) {
        return (((index < PlayerRoster.MaxSlots) && m_roster.IsJoined(slot: index))
            ? m_roster.BodyColor(slot: index)
            : ArrayCapacity.ElementOr(array: m_color, index: index)
        );
    }
    /// <summary>The entity-owned procedural catalog rig from the latest snapshot.</summary>
    /// <inheritdoc/>
    public void DeliverAnswer(in QueryAnswer answer) {
        // Queries are synchronous over the loopback (the link returns the answer); nothing arrives on this lane yet.
    }
    /// <inheritdoc/>
    public void DeliverComposition(WorldComposition composition) {
        ArgumentNullException.ThrowIfNull(argument: composition);

        // Apply the accepted override into the shared store the composer reads next frame. A null name clears it (auto).
        switch (composition) {
            case WorldComposition.SetActiveLayout layout:
                m_composition.ActiveLayout = layout.Name;

                break;
            case WorldComposition.SetOperatorCamera free:
                m_composition.SetOperatorCamera(pose: free.Pose, continues: free.Continues);

                break;
            case WorldComposition.SelectCamera camera:
                m_composition.SelectedCamera = camera.Name;
                // Naming a camera, or auto, snaps back to the document's views, so the free camera yields.
                m_composition.SetOperatorCamera(pose: null, continues: false);

                break;
        }
    }
    /// <inheritdoc/>
    public void DeliverDefinition(WorldDefinition definition, WorldDocumentVersion version, in WorldStreamStamp stream) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        if (!m_ingress.Admit(stream: in stream)) { return; }

        // Adopt the definition and bump the delivery revision (one component of WriteRevision), so the frame source rebuilds
        // its program and re-reads scene/screens on its next capture. Poses still flow only through snapshots.
        var adopted = m_stateView.Adopt(delivered: definition);

        m_lastDelivered = definition;

        BeginVersion(version: version);
        m_channels = WorldChannelTable.For(definition: adopted);
        m_targets = WorldTargetRegisterTable.Compile(
            registers: adopted.TargetRegisters
        );
        m_definitionRevision++;
        m_pendingStateInstall = true;
        m_stateMirror.Install(
            engineTick: m_engineTick,
            tick: m_tick
        );
        Applied(stream: in stream);
    }
    // Publishes the revision a record's applied content stands at, after it is applied, while the record belongs to the
    // span frames read (Span). A record of a span Span has not moved to yet leaves the revision where the span's end put
    // it, zero, until the snapshot that moves Span publishes its own.
    private void Applied(in WorldStreamStamp stream) {
        if ((stream.Stream == m_spanStream) && (stream.Generation == Volatile.Read(location: ref m_spanGeneration))) {
            _ = Interlocked.Exchange(location1: ref m_revision, value: stream.Ordinal);
        }
    }
    /// <inheritdoc/>
    /// <remarks>Rows that move placements alone are judged as a state delivery that moved them is
    /// (<see cref="WorldPlacementResponse.CompareRows"/>), reading only the rows they name; creation and shade rows move
    /// <see cref="DefinitionRevision"/>.</remarks>
    public void DeliverPresentation(WorldPresentationRows rows, WorldDocumentVersion version, in WorldStreamStamp stream) {
        if (!m_ingress.Admit(opens: false, stream: in stream)) { return; }
        var previous = Definition;
        if (!rows.TryApply(previous, out var changed)) { throw new InvalidOperationException("A presentation delivery must match the client's creation roster and placement rows."); }
        // The values follow in the snapshots, under the same state section, only within one activation, as for a state
        // delivery.
        var adopted = m_stateView.Adopt(delivered: changed, valuesFollow: (version.Activation == m_documentVersion.Activation));
        m_lastDelivered = changed;
        if ((rows.Creations.Length != 0) || (rows.Shades.Length != 0) || !rows.MovesPlacements) {
            m_definitionRevision++;
        } else {
            var change = WorldPlacementResponse.CompareRows(after: adopted, before: previous, holdings: out var holdings, rows: rows, solid: out var solid);
            NotePlacementChange(change: change, holdings: holdings, solid: solid);
        }
        BeginVersion(version);
        Applied(stream: in stream);
    }
    // Moves the revision a placement change asks for: a sweep that moved only holdings leaves the composition to the
    // scene, which presents a row whose every response it keeps at hand by its copies and composes again only for the
    // rest (WorldSceneEmitter); any other moved row composes again, and a row showing a facet creation reconciles the
    // presentation (DefinitionRevision).
    private void NotePlacementChange(WorldPlacementChange change, bool holdings, bool solid) {
        switch (change) {
            case WorldPlacementChange.Appearance:
                if (holdings) { m_holdingRevision++; } else { m_responseRevision++; }
                if (solid && holdings) { m_solidHoldingRevision++; } else if (solid) { m_solidResponseRevision++; }

                break;
            case WorldPlacementChange.Facets:
                m_definitionRevision++;

                break;
        }
    }
    /// <inheritdoc/>
    /// <remarks>A cut moves the client's ingress as it moves any reader's: what the ended span delivered is withdrawn
    /// (<see cref="WithdrawSpan"/>) before the next span's first record is applied. The span frames read moves with the
    /// snapshots (<see cref="Span"/>).</remarks>
    public void DeliverCut(in WorldStreamStamp stream, bool terminal) => _ = m_ingress.Cut(stream: in stream, terminal: terminal);
    /// <inheritdoc/>
    public void CloseSpan(ulong stream) => _ = m_ingress.Close(stream: stream);
    // Withdraws what the ended span delivered, run by the ingress on the delivering thread before the record that
    // opened the next span is applied (a restored checkpoint's timeline, a cut): every body's interpolation starts over,
    // so the next snapshot seeds both endpoints of each body it carries and resets its correction easer
    // (WorldPoseStep.Seeded), and the sampled sizes and net offsets start over with it in the same way; the state mirror
    // and the cue feed begin a new lifetime now, so no value or one-shot frame of the replaced timeline eases or plays
    // into the next.
    // Frames read until that snapshot keep the old poses under the old span (Span moves with the snapshot), so no
    // frame pairs a pose of one timeline with the other.
    private void WithdrawSpan() {
        _ = Interlocked.Exchange(location1: ref m_revision, value: 0L);
        m_poses.Restart();
        m_solidScales.Restart();
        m_nets.Restart();
        m_stateMirror.BeginLifetime();
        CueFrames.Clear();
        m_bodyChangesWhole = true;
        m_appearanceWhole = true;
    }
    /// <inheritdoc/>
    public void DeliverSessionLever(WorldSessionLever lever) {
        // Already past the server's Mutate check on the lever's folded-into section (see WorldServer.ApplySessionLever),
        // so this only dispatches the write onto the presentation service the lever names.
        m_levers?.Apply(lever: lever);
    }

    private readonly WorldSolidScaleMirror m_solidScales = new();
    /// <summary>The local rig's delivered one-shot frames.</summary>
    public WorldPresentationCueFeed CueFrames { get; } = new();
    /// <summary>Observes the local seat's disclosed presentation events.</summary>
    public Action<WorldDefinition, WorldPresentationCueTick>? PresentCues { get; set; }
    private float m_solidScaleAlpha = 1f;

    /// <inheritdoc/>
    public float? SolidScale(string placementId) => m_solidScales.Read(alpha: m_solidScaleAlpha, placementId: placementId);
    private readonly WorldNetMirror m_nets = new();
    /// <summary>Reads a net's node offsets at the presentation's interpolation fraction, as its body poses are read.</summary>
    /// <param name="placementId">The placement carrying the net.</param>
    /// <param name="destination">Receives one offset per node, row by row.</param>
    public void NetOffsets(string placementId, Span<System.Numerics.Vector3> destination) => m_nets.Read(alpha: m_solidScaleAlpha, destination: destination, placementId: placementId);
    /// <inheritdoc/>
    public void DeliverSnapshot(in WorldSnapshot snapshot, in WorldStreamStamp stream) {
        if (!m_ingress.Admit(opens: false, stream: in stream)) { return; }
        m_solidScaleAlpha = 1f;
        // The one decision every per-image endpoint of this delivery reads: the poses, the sampled sizes, the nets, the
        // easers' decay, the interval and its arrival.
        var elapsed = WorldSessionMirror.StartsInterval(heldTick: m_tick, started: (StepTicks != 0UL), tick: snapshot.Tick);

        m_solidScales.Deliver(sizes: snapshot.SolidScales.Span, startsInterval: elapsed);
        m_nets.Deliver(nodes: snapshot.Nets.Span, startsInterval: elapsed);
        m_poses.Begin(startsInterval: elapsed);

        // Field and document row cells are state the snapshot carries beside the document; the mirror re-reads the
        // rows they moved in the image's one refresh, below.
        var movedRows = m_stateView.ApplyCells(
            cells: snapshot.DocumentCells.Span,
            fields: snapshot.Fields,
            moved: m_movedRows
        );

        // Another authority's snapshot moves every entity's address.
        m_bodyChangesWhole |= (m_authority != snapshot.Authority);
        m_appearanceWhole |= (m_authority != snapshot.Authority);

        foreach (ref readonly var entry in snapshot.Entries.Span) {
            var wasActive = m_poses.IsActive(index: entry.Index);
            var placementBefore = m_poses.PlacementId(index: entry.Index);

            if (!m_poses.TryAdmit(
                admission: out var admission,
                easeCorrections: true,
                entry: in entry
            )) {
                continue;
            }

            FitEntities();

            var index = entry.Index;

            // Everything a stamp pool reads of a body besides its look (BodyChanges): a step other than plain
            // double-buffering moved its pose epoch or its carries.
            if (
                (admission.Step != WorldPoseStep.Interpolated) ||
                (wasActive != entry.Active) ||
                (m_facts[index] != entry.Facts) ||
                (m_generation[index] != entry.Generation) ||
                (m_renderPosition[index] != entry.Position) ||
                (m_renderOrientation[index] != entry.Orientation)
            ) {
                _ = m_changedBodies.Add(index: index);
            }

            var wearsMoved = !entry.Wears.Span.SequenceEqual(other: m_wears[index]);

            // Everything a body's drawn creation is resolved from (AppearanceChanges).
            if (
                (wasActive != entry.Active) ||
                (m_look[index] != entry.Look) ||
                wearsMoved ||
                (m_generation[index] != entry.Generation) ||
                !string.Equals(a: placementBefore, b: m_poses.PlacementId(index: index), comparisonType: StringComparison.Ordinal)
            ) {
                _ = m_appearanceBodies.Add(index: index);
            }

            m_color[index] = entry.BodyColor;
            m_kit[index] = entry.Kit;
            m_look[index] = entry.Look;
            if (wearsMoved) {
                m_wears[index] = entry.Wears.ToArray();
                m_wearsRevision++;
            }
            m_facts[index] = entry.Facts;
            m_stateView.ApplyBodyState(
                body: index,
                values: entry.State.Span
            );
            m_generation[index] = entry.Generation;

            switch (admission.Step) {
                case WorldPoseStep.Seeded:
                    // Both endpoints now hold the fresh pose; any in-flight correction offset is dropped with the jump.
                    m_easers[index].Reset();

                    break;
                case WorldPoseStep.Corrected: {
                        // Authority snapped: ease the render error (last drawn tick pose minus authority) to zero over
                        // the window. Over-threshold corrections snap instead: the easer basis is the previous
                        // snapshot, which may lag same-tick multi-pose batches past the server's own snap-escape check.
                        var positionError = (admission.PriorPosition - entry.Position);

                        if (positionError.Length() > Definition.Motion.MaxSmoothError) {
                            m_easers[index].Reset();
                            m_poses.Discontinue(index: index);
                        } else {
                            m_easers[index].Begin(
                                positionError: positionError,
                                orientationError: Quaternion.Multiply(
                                    value1: admission.PriorOrientation,
                                    value2: Quaternion.Conjugate(value: entry.Orientation)
                                ),
                                seconds: entry.Continuity.Seconds
                            );
                        }

                        break;
                    }
                case WorldPoseStep.Carried:
                    // Any in-flight correction rides the crossing with the previous pose.
                    m_easers[index].Carry(carry: entry.Continuity.Carried!.Value);

                    break;
            }

            // Keep the resolved pose meaningful in a headless composition, where no presentation frame calls
            // UpdateRenderPoses. A windowed frame replaces these with its interpolated/eased values before drawing.
            m_renderPosition[index] = entry.Position;
            m_renderOrientation[index] = entry.Orientation;
        }

        // A body's action state is likewise carried beside the document, on its entry.
        movedRows += m_stateView.TakeMovedBodyState(moved: m_movedRows.AsSpan(start: movedRows));

        var peers = 0;
        var stepSeconds = (elapsed ? ((float)FixedTickConversion.ToSeconds(ticks: snapshot.StepTicks)) : 0f);

        m_poses.Complete();
        m_posesDelivered = true;
        if (m_poses.ActiveChanged) {
            m_activeRevision++;
            // A body that arrived was named with its entry; one that left is in no entry, so the table names it.
            foreach (var index in m_poses.Left) {
                _ = m_changedBodies.Add(index: index);
                _ = m_appearanceBodies.Add(index: index);
            }
        }
        m_renderPoseRevision++;
        foreach (var index in m_poses.Seen) {
            if (index >= PlayerRoster.MaxSlots) {
                peers++;
            }

            // Bleed the correction offsets by the sub-step delta (not the frame delta) — frame-rate independent.
            m_easers[index].Decay(deltaSeconds: stepSeconds);
        }

        m_activePeerCount = peers;
        // ASSIGNED, never incremented — this mirrors the server's own declared-set revision, so it can move DOWN as
        // well as up. That is why WriteRevision reports it as its own component instead of adding it to anything.
        m_serverRevision = snapshot.Revision;
        m_tick = snapshot.Tick;
        if ((stream.Stream != m_spanStream) || (stream.Generation != Volatile.Read(location: ref m_spanGeneration))) {
            // A new span (a restored checkpoint opens the fan-out's next timeline) composes the scene again, so no program
            // read before it is the program a frame of the new span carries (WorldFrameStamper).
            m_definitionRevision++;
            m_spanStream = stream.Stream;
            // Published after the tick, so a reader that sees the new span sees the span's own tick.
            Volatile.Write(location: ref m_spanGeneration, value: stream.Generation);
        }
        // After the span, so a reader that sees this snapshot's revision sees its span.
        _ = Interlocked.Exchange(location1: ref m_revision, value: stream.Ordinal);
        m_engineTick = snapshot.EngineTick;
        if (elapsed) {
            StepTicks = snapshot.StepTicks;
            m_arrivalTimestamp = WorldDeliveryClock.Arrival;
        }
        m_authority = snapshot.Authority;
        if (m_pendingStateInstall) {
            // The install reads every slot, the moved rows among them.
            m_pendingStateInstall = false;
            m_stateMirror.Install(completingDelivery: true, engineTick: m_engineTick, tick: m_tick);
        } else {
            // The image's one mirror refresh: the rows its cells and action state moved, and every bound cell whose
            // value-over-time trait has not rested, under one interval decision (WorldStateMirror.Advance).
            m_stateMirror.Advance(engineTick: m_engineTick, moved: m_movedRows.AsSpan(length: movedRows, start: 0), tick: m_tick);
        }
        var cues = WorldPresentationCueFeed.Capture(snapshot);
        if (cues.Cues.Length != 0) { CueFrames.Publish(cues); }
        PresentCues?.Invoke(Definition, cues);
    }
    /// <inheritdoc/>
    /// <remarks>A value-only mutation cannot have changed channels, target registers, or scene shape: the fresh
    /// definition is stored for state-value reads, and the state mirror refreshes the slots bound to the rows the stamp
    /// names. A delivery that replaced, added or removed placement rows (a holding swap, a dealt child, a contribution)
    /// bumps the response revision, so the frame source composes again, or, when a moved row shows a creation
    /// that derives a face, a camera or a sound, <see cref="DefinitionRevision"/>, so the presentation reconciles them as
    /// well (<see cref="WorldPlacementResponse.ComparePlacements"/>).</remarks>
    public void DeliverState(WorldDefinition definition, WorldDocumentVersion version, in WorldStateStamp stamp, in WorldStreamStamp stream) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        if (!m_ingress.Admit(opens: false, stream: in stream)) { return; }

        var previous = Definition;
        var previousDelivered = m_lastDelivered;
        var adopted = m_stateView.Adopt(delivered: definition, valuesFollow: (stamp.ArenaValues && (version.Activation == m_documentVersion.Activation)));

        m_lastDelivered = definition;
        var change = WorldPlacementResponse.ComparePlacements(after: adopted, before: previous, holdings: out _, solid: out var solid);
        // The delivered rows are judged for holdings, since binding live state values rebuilds an adopted row's state
        // references.
        var holdings = ((change == WorldPlacementChange.Appearance) &&
            (WorldPlacementResponse.ComparePlacements(after: definition, before: previousDelivered, holdings: out var held, solid: out _) == WorldPlacementChange.Appearance) && held);

        NotePlacementChange(change: change, holdings: holdings, solid: solid);

        BeginVersion(version: version);
        m_stateMirror.Refresh(notifyDelivery: false, stamp: in stamp);
        Applied(stream: in stream);
    }

    // Records the version a document was delivered at. A different activation is a different world: the state mirror
    // begins a new lifetime, so what a presentation kept about the previous world's values does not carry over.
    private void BeginVersion(WorldDocumentVersion version) {
        if (version.Activation != m_documentVersion.Activation) {
            m_stateMirror.BeginLifetime();
            CueFrames.Clear();
        }

        m_documentVersion = version;
    }

    /// <summary>The complete durable address of the active occupant in a local slot.</summary>
    public WorldEntityAddress EntityAddress(int index) => new(
        Authority: m_authority,
        Index: index,
        Generation: ArrayCapacity.ElementOr(array: m_generation, index: index)
    );
    /// <summary>The entity's authoritative fact mask from the latest snapshot — the presentation's gate for
    /// fact-keyed animation. An inactive index reports whatever its last snapshot carried.</summary>
    /// <param name="index">The 0-based entity index.</param>
    public BodyFacts Facts(int index) => ArrayCapacity.ElementOr(array: m_facts, index: index);
    /// <summary>Whether the entity is drawn this frame (present in the latest snapshot).</summary>
    /// <param name="index">The 0-based entity index.</param>
    public bool IsActive(int index) => m_poses.IsActive(index: index);
    /// <summary>The look row an entity wears: the delivered look table indexed by <see cref="LookIndex"/>, or the
    /// implicit single catalog look when the world authors no <c>looks</c> section, and for an index the delivered
    /// table cannot cover. The scene emitter and the part resolver read appearance through this one resolve, so a
    /// stamped part and the body it hangs off can never disagree about which row they are wearing.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The entity's look row.</returns>
    public WorldLook Look(int index) => WorldDefinitionRows.ResolveLook(
        rows: Definition.Looks,
        index: LookIndex(index: index)
    );
    /// <summary>Gets the entity's kit row index from the latest snapshot, which selects the collider a chase camera keeps
    /// its eye out of.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns>The index into the delivered definition's kit rows.</returns>
    public int Kit(int index) => ArrayCapacity.ElementOr(array: m_kit, index: index);
    /// <inheritdoc/>
    /// <remarks>The delivered definition's kits compile again only when its kit or creation rows change: a definition
    /// derived for a state change carries both lists, so the colliders it keeps stand.</remarks>
    public FixedWorldCollider? Collider(int index) {
        var definition = Definition;
        var compiled = Volatile.Read(location: ref m_kitColliders);

        if (!ReferenceEquals(objA: compiled.Kits, objB: definition.Kits) || !ReferenceEquals(objA: compiled.Creations, objB: definition.Creations)) {
            compiled = new KitColliders(
                Colliders: FixedWorldCollider.CompileEach(creations: definition.Creations, kits: definition.Kits),
                Creations: definition.Creations,
                Kits: definition.Kits
            );
            Volatile.Write(location: ref m_kitColliders, value: compiled);
        }

        var kit = Kit(index: index);

        return ((((uint)kit) < ((uint)compiled.Colliders.Length)) ? compiled.Colliders[kit] : null);
    }
    // Every kit's compiled collider by kit row, with the kit and creation rows it was compiled from, published whole so a
    // reader on any thread sees one compilation.
    private sealed record KitColliders(FixedWorldCollider?[] Colliders, IReadOnlyList<WorldKit>? Kits, IReadOnlyList<WorldPrototype>? Creations);
    private KitColliders m_kitColliders = new(Colliders: [], Creations: null, Kits: null);
    /// <summary>The entity's resolved look row index from the latest snapshot — the frame source's appearance selector
    /// (presentation-only).</summary>
    /// <param name="index">The 0-based entity index.</param>
    public ushort LookIndex(int index) => ArrayCapacity.ElementOr(array: m_look, index: index);
    /// <inheritdoc/>
    public ReadOnlySpan<short> Wears(int index) => ArrayCapacity.ElementOr(array: m_wears, index: index, fallback: []);
    /// <inheritdoc/>
    public int WearsRevision => m_wearsRevision;
    /// <summary>The entity's per-frame render attitude (interpolated and correction-eased).</summary>
    /// <param name="index">The 0-based entity index.</param>
    public Quaternion Orientation(int index) => ArrayCapacity.ElementOr(array: m_renderOrientation, index: index, fallback: Quaternion.Identity);
    /// <summary>The placement row this entity inhabits, or <see langword="null"/> for a seat/peer — the frame source
    /// renders an inhabitant's creation geometry (a body-rooted stamp) instead of a catalog avatar.</summary>
    /// <param name="index">The 0-based entity index.</param>
    public string? PlacementId(int index) => m_poses.PlacementId(index: index);
    /// <summary>The entity's pose-discontinuity counter — bumped on activation, a <see cref="EntityContinuityKind.Teleport"/>,
    /// and an over-threshold <see cref="EntityContinuityKind.Correction"/> snap. A presentation-side second-order
    /// follower reseeds whenever this changes, so it never chases across a jump.</summary>
    /// <param name="index">The 0-based entity index.</param>
    public int PoseEpoch(int index) => m_poses.PoseEpoch(index: index);

    /// <inheritdoc/>
    public WorldPoseCarries Carries => m_poses.Carries;

    /// <summary>The entity's per-frame render position (interpolated and correction-eased).</summary>
    /// <param name="index">The 0-based entity index.</param>
    public Vector3 Position(int index) => ArrayCapacity.ElementOr(array: m_renderPosition, index: index);
    /// <summary>Transfers the field to this client. Superseded parts are released after their last reader exits.</summary>
    /// <param name="field">The evaluator built over the composed program's static layers, or <see langword="null"/>
    /// when the program admits no fixed-point query.</param>
    public void PublishStaticField(WorldQueryField? field) => m_staticField.Publish(field);
    /// <summary>Submits each joined, active seat's device intent (and live-held lane image) for this tick — the
    /// client's per-tick outbound half, run immediately before the server step. A pending seat submits nothing (its
    /// inputs drive the profile picker, not locomotion), and a seat submits only under
    /// <see cref="IntentSource.Live"/> — off-Live the devices are inert and the server-side source fills the gaps.
    /// The submission's acting identity is <see cref="PlayerRoster.PrincipalOf"/> — the slot's own
    /// <see cref="Principal.Seat"/> ordinarily, or whatever identity a <see cref="PlayerRoster.TryClaimSlot"/> call
    /// overrode it to (e.g. a replay device's) — so a claimed slot's submission is checked under its own principal, never
    /// silently promoted to the seat's. The submission's target is <see cref="PlayerRoster.DriveTarget"/> — the slot
    /// itself for an ordinary unclaimed seat, or a claimed slot's principal's own granted body (or
    /// <see cref="PlayerRoster.NoBody"/> when the claimant has never named one) — so a claimed slot's roster index
    /// never decides which body moves, not even as a fallback: the server's Drive check on
    /// <see cref="IntentSubmission.Principal"/> against <see cref="IntentSubmission.EntityIndex"/> is what actually
    /// decides whether the submission moves anything, and it never sees the slot at all for a claim that resolved no
    /// body.
    /// <para>Every live slot's target is resolved first, in one pass, before anything is sent. An unclaimed seat whose
    /// held intent is empty and held channels are all zero is background plumbing: when a different,
    /// claimed slot's grant-resolved target names that exact body this tick, the empty submission yields and only the
    /// claimed submission is sent. An input-producing unclaimed seat is a co-driver, not background plumbing, so both
    /// submissions go out. The server's existing per-body contention reporter then makes that different-principal
    /// collision loud and attributed, exactly as it does when two claimed slots resolve to one body; no winner is
    /// selected here.</para></summary>
    /// <param name="endpoint">The authority whose clock is about to consume <paramref name="tick"/>.</param>
    /// <param name="tick">The authority-local tick the submissions are for.</param>
    public void SubmitAuthorityIntents(WorldAuthorityEndpoint endpoint, ulong tick) {
        ArgumentNullException.ThrowIfNull(argument: endpoint);
        Span<bool> live = stackalloc bool[PlayerRoster.MaxSlots];
        Span<int> targets = stackalloc int[PlayerRoster.MaxSlots];
        var routes = m_submissionRoutes;

        Array.Clear(array: routes);

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (
                m_roster.IsPending(slot: slot) ||
                (m_roster.Seat(slot: slot) is not { } seat) ||
                !seat.Source.IsLive
            ) {
                continue;
            }

            var route = m_seatRouter.Route(slot: slot);

            if (!ReferenceEquals(
                objA: route.Endpoint,
                objB: endpoint
            )) {
                continue;
            }
            // One batch for each tick the authority delivered, so a stalled stream does not queue copies of a held
            // input. An authority in another process delivers less often than the host steps, so a seat whose devices
            // or camera-framed motion request moved since its last batch sends at once: the movement or turn would
            // otherwise wait for the next delivery.
            if (
                endpoint.ClockOwnedHere &&
                (m_lastSubmissionEpoch[slot] == route.Epoch) &&
                (m_lastSubmissionTick[slot] >= tick)
            ) {
                continue;
            }
            if (!endpoint.ClockOwnedHere && (seat.Input is not { Admitted: true })) {
                continue;
            }

            live[slot] = true;
            targets[slot] = route.EntityIndex;
            routes[slot] = route;
        }

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (!live[slot]) {
                continue;
            }

            var seat = m_roster.Seat(slot: slot)!;
            var definition = endpoint.Definition;
            var intent = ComposeSteer(
                slot: slot,
                bodyIndex: targets[slot],
                endpoint: endpoint,
                definition: definition,
                intent: ComposeMoveFrame(
                    slot: slot,
                    bodyIndex: targets[slot],
                    endpoint: endpoint,
                    definition: definition,
                    intent: seat.ConsumeRelative(intent: seat.HeldIntent())
                )
            );
            var heldChannels = seat.HeldChannels;

            if (
                !m_roster.IsClaimed(slot: slot) &&
                (intent == default) &&
                (heldChannels == default) &&
                ClaimedElsewhereTargets(
                live: live,
                targets: targets,
                body: targets[slot],
                exceptSlot: slot
            )
            ) {
                continue;
            }

            if (seat.Input is not { Admitted: true } input) {
                // A seat no authority admitted carries no contact into a later tick: a stale touch is not a touch.
                _ = seat.TakeContacts();
                continue;
            }
            if (
                !endpoint.ClockOwnedHere &&
                (m_lastSubmissionEpoch[slot] == routes[slot]!.Epoch) &&
                (m_lastSubmissionTick[slot] >= tick) &&
                !input.HoldsUnpublished &&
                !seat.HoldsContacts &&
                (intent == m_lastSubmittedIntent[slot])
            ) {
                continue;
            }
            var submission = input.Publish(m_roster.PrincipalOf(slot: slot), targets[slot], tick, seat, intent);

            if (!endpoint.ClockOwnedHere) {
                // An authority in another process admits the batch on the tick the seat's prediction shows it at, so it
                // is stamped for that tick, the lead sized first from every answer delivered.
                // An authority whose rate is zero is stopped: it admits nothing until it runs again, so its batches are
                // stamped with no lead.
                var sent = m_sentInput[slot];
                var rateHz = definition.SimulationRateHz;
                var clientTick = SeatClockTicks(rateHz: rateHz);
                var stepTicks = ((rateHz > 0) ? FixedTickConversion.PerRate(ratePerSecond: ((uint)rateHz)) : 0UL);

                // The batch names the tick numbering of the publication its input reconciled with, so its authority drops
                // it if that is another authority's, or its own before a restore. The delivery span the history is bound
                // to is read once: one the mirror moves to while the batch is stamped (its reader runs on another
                // thread) restarts the history, and the batch, stamped on the span before, is not recorded in it.
                var span = sent.Bind(endpoint: endpoint, incarnation: input.OwnerIncarnation, rateHz: rateHz);
                var deliveredTick = endpoint.Mirror.Tick;

                if (TrySeatInputOwner(owner: out var owner, route: out _, slot: slot) && endpoint.Mirror.TryInputAnswer(answer: out var answer, owner: owner)) {
                    sent.Observe(answer: in answer);
                }
                submission = (sent.Stamp(clientTick: clientTick, deliveredTick: deliveredTick, stepTicks: stepTicks, submission: in submission) with { TickSpace = input.TickSpace });
                endpoint.Submissions.SubmitIntent(submission: in submission);
                sent.Record(clientTick: clientTick, deliveredTick: deliveredTick, span: span, submission: in submission);
            } else {
                endpoint.Submissions.SubmitIntent(submission: in submission);
            }
            m_lastSubmittedIntent[slot] = intent;
            m_lastSubmissionEpoch[slot] = routes[slot]!.Epoch;
            m_lastSubmissionTick[slot] = tick;
        }
    }
    /// <summary>Resolves the nearest snapshot subject inside a source body's clamped designation cone. This is a
    /// proposal only; the server re-resolves the returned subject and owns the register write.</summary>
    public bool TryFindDesignationSubject(int sourceBody, string registerName, out GrantSubject subject) {
        subject = default;

        if (
            !IsActive(index: sourceBody) ||
            !m_targets.TryGetIndex(
            index: out var registerIndex,
            name: registerName
        )
        ) {
            return false;
        }

        var register = Definition.TargetRegisters[registerIndex];
        var halfAngle = register.MaximumHalfAngleDegrees;
        var range = FixedQ4816.FromDouble(value: register.MaximumRange);
        var minimumDot = FixedQ4816.Cos(angle: FixedQ4816.FromDegrees(degrees: halfAngle));
        var origin = FixedVector3.FromVector3(value: m_poses.CurrentPosition(index: sourceBody));
        var forward = FixedVector3.FromVector3(value: Vector3.Transform(
            value: -Vector3.UnitZ,
            rotation: m_poses.CurrentOrientation(index: sourceBody)
        ));
        var nearest = FixedQ4816.MaxValue;
        var found = -1;

        // The live bodies in ascending order, so the nearest of two equally near candidates is the lower index.
        foreach (var index in LiveBodies) {
            if (
                (index == sourceBody) ||
                !m_poses.IsActive(index: index)
            ) {
                continue;
            }

            var candidate = FixedVector3.FromVector3(value: m_poses.CurrentPosition(index: index));

            if (
                BodyTargetConeSense.Contains(
                candidate: in candidate,
                distanceSquared: out var squared,
                forward: in forward,
                minimumDot: minimumDot,
                origin: in origin,
                range: range
            ) &&
                (squared < nearest)
            ) {
                nearest = squared;
                found = index;
            }
        }

        if (found < 0) {
            return false;
        }

        subject = GrantSubject.Body(index: found);
        return true;
    }
    /// <summary>Resolves the active entity index a placement's first inhabited body occupies (the audio anchor / stamp
    /// pose lookup), or <see langword="false"/> when no active entity inhabits it.</summary>
    /// <param name="placementId">The placement row id.</param>
    /// <param name="index">The resolved 0-based entity index.</param>
    public bool TryInhabitantBody(string placementId, out int index) => m_poses.TryInhabitant(
        index: out index,
        placementId: placementId
    );
    /// <inheritdoc/>
    public ulong? CarrierVersion(string row) => m_stateView.TargetVersion(name: row);
    /// <inheritdoc/>
    /// <remarks>Reads the cell as the latest delivery holds it, at the client's tick.</remarks>
    public bool TryCellBody(string row, string? key, out int index) =>
        m_stateView.TryReadBody(engineTick: m_engineTick, index: out index, key: key, rowName: row, tick: m_tick);
    /// <inheritdoc/>
    public bool TryResolveAnchor(int anchorId, out SdfAnchor anchor) {
        if (
            (((uint)anchorId) >= ((uint)m_renderPosition.Length)) ||
            !m_poses.IsActive(index: anchorId)
        ) {
            anchor = default;

            return false;
        }

        anchor = new SdfAnchor(
            Position: m_renderPosition[anchorId],
            Orientation: m_renderOrientation[anchorId]
        );

        return true;
    }
    /// <summary>Resolves this frame's render pose for every active entity: position <c>Lerp(previous, current,
    /// alpha)</c>, orientation shortest-path nlerp, then the eased correction offset folded in. Called once per
    /// captured frame before anything reads <see cref="Position"/>/<see cref="Orientation"/>. On a frame that banked
    /// zero sub-steps previous == current, so both hold stably (no snap-back). Presentation only: <c>body.where</c>
    /// reports the server sim pose, never this.</summary>
    /// <param name="alpha">How far this frame sits between the last and next fixed sim step, in <c>[0, 1)</c>.</param>
    /// <remarks>The first frame after a delivery resolves every live body and notes which of them moved between the
    /// delivery's two tick poses. A later frame of the same delivery resolves only those: a body whose two poses are
    /// equal resolves to the same pose at every alpha (<see cref="WorldPoseInterpolation"/>), and a correction eases
    /// once a delivery, never between two, so its pose stands until the next delivery. A frame therefore costs the
    /// bodies that moved, and a delivery the bodies that are live, never <see cref="EntityCapacity"/>.</remarks>
    public void UpdateRenderPoses(float alpha) {
        m_solidScaleAlpha = alpha;
        WorldPoseWork.Process.Count(kind: WorldPoseWork.Frames);

        var changed = false;

        if (!m_posesDelivered) {
            foreach (var index in m_moving.AsSpan(start: 0, length: m_movingCount)) {
                _ = ResolveRenderPose(index: index, alpha: alpha, changed: ref changed);
            }
            PresentPredictedSeats(alpha: alpha);
            if (changed) {
                m_renderPoseRevision++;
            }
            WorldPoseWork.Process.Add(kind: WorldPoseWork.Resolved, amount: m_movingCount);

            return;
        }

        var live = m_poses.Live;

        if (m_moving.Length < live.Length) {
            m_moving = new int[((int)System.Numerics.BitOperations.RoundUpToPowerOf2(value: ((uint)live.Length)))];
        }

        var moving = 0;
        var resolved = 0;

        foreach (var index in live) {
            if (!m_poses.IsActive(index: index)) {
                continue;
            }

            resolved++;
            if (ResolveRenderPose(index: index, alpha: alpha, changed: ref changed)) {
                m_moving[moving++] = index;
            }
        }
        PresentPredictedSeats(alpha: alpha);
        if (changed) {
            m_renderPoseRevision++;
        }

        m_movingCount = moving;
        m_posesDelivered = false;
        WorldPoseWork.Process.Add(kind: WorldPoseWork.Resolved, amount: resolved);
    }

    // The bodies whose presented inputs moved since the journal's last frame (a delivery's entries and the poses a
    // frame resolved), and whether the set cannot be named body by body.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_changedBodies = new();
    private bool m_bodyChangesWhole = true;
    private readonly Puck.Abstractions.Gpu.GpuChangedRows m_bodyChanges = new(stableRows: true);

    /// <inheritdoc/>
    /// <remarks>A journal frame names the bodies whose render pose <see cref="UpdateRenderPoses"/> resolved to another
    /// value, and those a delivery moved the pose, pose epoch, generation, carries, facts or active flag of, a body that
    /// left included (<see cref="WorldPoseTable.Left"/>). Another authority's first snapshot, or the end of a span, owes
    /// every body.</remarks>
    public Puck.Abstractions.Gpu.GpuRowChanges BodyChanges => m_bodyChanges.Reader;
    /// <inheritdoc/>
    /// <remarks>Reading it closes a journal frame over whatever moved since the last read, so the first consumer of a
    /// frame publishes the changes and the rest read the same serial, whether or not a presentation frame resolved
    /// poses in between (a composition with no presentation delivers and packs without one).</remarks>
    public long BodyChangesSerial {
        get {
            if (m_bodyChangesWhole || (m_changedBodies.Count > 0)) {
                m_bodyChanges.Begin(everything: m_bodyChangesWhole, rows: EntityCapacity);
                if (!m_bodyChangesWhole) {
                    foreach (var index in m_changedBodies.Members) {
                        m_bodyChanges.Owe(count: 1, start: index);
                    }
                }

                m_changedBodies.Clear();
                m_bodyChangesWhole = false;
            }

            return m_bodyChanges.Serial;
        }
    }

    // The bodies whose drawn creation may have moved since the appearance journal's last frame, and whether the set
    // cannot be named body by body.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_appearanceBodies = new();
    private bool m_appearanceWhole = true;
    private readonly Puck.Abstractions.Gpu.GpuChangedRows m_appearanceChanges = new(stableRows: true);

    /// <inheritdoc/>
    /// <remarks>A journal frame names the bodies a delivery activated, retired, gave another occupant or placement, or
    /// moved the look or delivered cases of. Another authority's first snapshot, or the end of a span, owes every
    /// body.</remarks>
    public Puck.Abstractions.Gpu.GpuRowChanges AppearanceChanges => m_appearanceChanges.Reader;
    /// <inheritdoc/>
    /// <remarks>Reading it closes a journal frame over whatever moved since the last read, as
    /// <see cref="BodyChangesSerial"/> does.</remarks>
    public long AppearanceChangesSerial {
        get {
            if (m_appearanceWhole || (m_appearanceBodies.Count > 0)) {
                m_appearanceChanges.Begin(everything: m_appearanceWhole, rows: EntityCapacity);
                if (!m_appearanceWhole) {
                    foreach (var index in m_appearanceBodies.Members) {
                        m_appearanceChanges.Owe(count: 1, start: index);
                    }
                }

                m_appearanceBodies.Clear();
                m_appearanceWhole = false;
            }

            return m_appearanceChanges.Serial;
        }
    }
    /// <inheritdoc/>
    /// <remarks>Reads the pose table's live set (<see cref="WorldPoseTable.Live"/>), never the capacity.</remarks>
    public void CopyActiveBodies(List<int> bodies) {
        ArgumentNullException.ThrowIfNull(argument: bodies);

        foreach (var index in LiveBodies) {
            if (m_poses.IsActive(index: index)) {
                bodies.Add(item: index);
            }
        }
    }

    // The pose table's live set in ascending order, sorted again only when a delivery changed which bodies are live.
    private readonly List<int> m_liveBodies = [];
    private long m_liveBodiesRevision = -1L;

    /// <summary>Gets the index of every body that may be active, in ascending order: the pose table's live set
    /// (<see cref="WorldPoseTable.Live"/>), which a body a snapshot carried inactive stays in, so a reader still asks
    /// <see cref="IsActive"/>. What a walk of the active bodies visits in place of every index of
    /// <see cref="EntityCapacity"/>; valid until the next delivery.</summary>
    public ReadOnlySpan<int> LiveBodies {
        get {
            if (m_liveBodiesRevision != m_activeRevision) {
                m_liveBodiesRevision = m_activeRevision;
                m_liveBodies.Clear();
                foreach (var index in m_poses.Live) {
                    m_liveBodies.Add(item: index);
                }

                m_liveBodies.Sort();
            }

            return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_liveBodies);
        }
    }

    // The live bodies whose two tick poses differ in the latest delivery (the only ones a frame between two deliveries
    // interpolates), and whether a delivery has arrived since a frame last resolved every live body.
    private int[] m_moving = [];
    private int m_movingCount;
    private bool m_posesDelivered = true;

    // Resolves one body's render pose at alpha, sets changed when the pose it stores differs from the one held, and
    // returns whether the body's two tick poses differ.
    private bool ResolveRenderPose(int index, float alpha, ref bool changed) {
        var previousPosition = m_poses.PreviousPosition(index: index);
        var currentPosition = m_poses.CurrentPosition(index: index);
        var previousOrientation = m_poses.PreviousOrientation(index: index);
        var currentOrientation = m_poses.CurrentOrientation(index: index);
        var position = WorldPoseInterpolation.Position(
            previous: previousPosition,
            current: currentPosition,
            alpha: alpha
        );
        // Quaternion.Lerp is the nlerp: shortest-path dot-sign flip and renormalize.
        var orientation = WorldPoseInterpolation.Orientation(
            previous: previousOrientation,
            current: currentOrientation,
            alpha: alpha
        );

        m_easers[index].Apply(
            orientation: ref orientation,
            position: ref position
        );
        if ((m_renderPosition[index] != position) || (m_renderOrientation[index] != orientation)) {
            m_renderPosition[index] = position;
            m_renderOrientation[index] = orientation;
            changed = true;
            _ = m_changedBodies.Add(index: index);
        }

        return ((previousPosition != currentPosition) || (previousOrientation != currentOrientation));
    }
    /// <summary>Hands this client the prediction of its remote seats' own bodies, which every frame then presents in
    /// place of the delivered pose (<see cref="UpdateRenderPoses"/>), so the body and the seat camera that follows it
    /// move with the seat's own input at once.</summary>
    /// <param name="prediction">The prediction, built where the authority's body step is reachable.</param>
    /// <exception cref="ArgumentNullException"><paramref name="prediction"/> is <see langword="null"/>.</exception>
    public void PresentPrediction(IWorldSeatPrediction prediction) => m_seatPrediction = (prediction ?? throw new ArgumentNullException(paramName: nameof(prediction)));

    private IWorldSeatPrediction? m_seatPrediction;
    private readonly PresentedSeat[] m_presentedSeats = [.. Enumerable.Range(start: 0, count: PlayerRoster.MaxSlots).Select(selector: static _ => new PresentedSeat())];

    // What one seat's own body last presented: the mirror of the world it was presented in and the body there, whether
    // from its prediction, the prediction's correction it last eased, the easer that carries a correction or a switch
    // between the predicted and the delivered pose, and the pose shown.
    private sealed class PresentedSeat {
        public WorldSessionMirror? Mirror;
        public Puck.Abstractions.Presentation.DeliverySpan? Span;
        public int Body = -1;
        public bool Predicted;
        public long Correction;
        public RenderErrorEaser Easer;
        public double EasedAt = double.NaN;
        public Vector3 Position;
        public Quaternion Orientation = Quaternion.Identity;

        // Hands the body back to its delivered blend in the world it was presented in.
        public void Withdraw() {
            Mirror?.WithdrawPresentedPose(index: Body);
            Mirror = null;
            Span = null;
            Body = -1;
        }
    }

    // Presents each joined seat routed to an authority in another process at its prediction, interpolated between the
    // prediction's last two ticks as a delivered body is between its two poses, by setting the pose that world's mirror
    // presents the body at (WorldSessionMirror.PresentPose), which its scene's stamps and the seat's camera both read. A
    // correction of the prediction, and a switch between the predicted and the delivered pose, eases out with the
    // render-error easer, or snaps past the world's smoothing bound. A seat with no prediction is presented at its
    // delivered blend.
    private void PresentPredictedSeats(float alpha) {
        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            var shown = m_presentedSeats[slot];

            if ((m_seatPrediction is not { } prediction) || m_roster.IsPending(slot: slot) || (m_roster.Seat(slot: slot) is null) ||
                (m_seatRouter.TryRoute(slot: slot) is not { } route) || route.Endpoint.ClockOwnedHere || (route.EntityIndex < 0) ||
                !route.Endpoint.Mirror.IsActive(index: route.EntityIndex)) {
                shown.Withdraw();
                continue;
            }

            var index = route.EntityIndex;
            var mirror = route.Endpoint.Mirror;
            var span = mirror.DeliverySpan;
            var rate = Math.Max(val1: 1, val2: route.Endpoint.Definition.SimulationRateHz);
            var now = (SeatClockSeconds + ((double)alpha / rate));

            // A span the mirror moved since the seat was last presented (a cut, a restored timeline) replaced every pose
            // the seat showed, so the pose shown and any easing carried from it start over in the new span.
            if ((shown.Body != index) || !ReferenceEquals(objA: shown.Mirror, objB: mirror) || !ReferenceEquals(objA: shown.Span, objB: span)) {
                shown.Withdraw();
                shown.Mirror = mirror;
                shown.Span = span;
                shown.Body = index;
                shown.Predicted = false;
                shown.Easer.Reset();
                shown.EasedAt = now;
                shown.Position = mirror.PresentedPosition(index: index);
                shown.Orientation = mirror.PresentedOrientation(index: index);
            }
            if (now > shown.EasedAt) {
                shown.Easer.Decay(deltaSeconds: (float)(now - shown.EasedAt));
            }
            shown.EasedAt = now;

            Vector3 position;
            Quaternion orientation;
            var predicted = (prediction.TryPredict(body: out var body, slot: slot) && ReferenceEquals(objA: body.Endpoint, objB: route.Endpoint) && (body.Index == index));
            var bound = Definition.Motion.MaxSmoothError;

            if (predicted) {
                position = WorldPoseInterpolation.Position(alpha: alpha, current: body.Position.ToVector3(), previous: body.PreviousPosition.ToVector3());
                orientation = WorldPoseInterpolation.Orientation(alpha: alpha, current: body.Orientation.ToQuaternion(), previous: body.PreviousOrientation.ToQuaternion());
                if (!shown.Predicted) {
                    shown.Easer.EaseFrom(bound: bound, orientation: orientation, position: position, seconds: ((float)Math.Max(val1: body.Steps, val2: 1UL) / rate), shownOrientation: shown.Orientation, shownPosition: shown.Position);
                } else if (body.Correction.Serial != shown.Correction) {
                    if (body.Correction.Snaps) {
                        shown.Easer.Reset();
                    } else {
                        shown.Easer.Add(orientationError: body.Correction.Orientation.ToQuaternion(), positionError: body.Correction.Position.ToVector3(), seconds: body.Correction.Seconds);
                    }
                }
                shown.Correction = body.Correction.Serial;
            } else {
                var delivered = mirror.InterpolationAlpha;

                position = WorldPoseInterpolation.Position(alpha: delivered, current: mirror.CurrentPosition(index: index), previous: mirror.PreviousPosition(index: index));
                orientation = WorldPoseInterpolation.Orientation(alpha: delivered, current: mirror.CurrentOrientation(index: index), previous: mirror.PreviousOrientation(index: index));
                if (shown.Predicted) {
                    shown.Easer.EaseFrom(bound: bound, orientation: orientation, position: position, seconds: (1f / rate), shownOrientation: shown.Orientation, shownPosition: shown.Position);
                }
            }
            shown.Predicted = predicted;
            shown.Easer.Apply(orientation: ref orientation, position: ref position);
            shown.Position = position;
            shown.Orientation = orientation;
            mirror.PresentPose(index: index, orientation: orientation, position: position, span: span);
        }
    }
    /// <summary>Writes this client's program-rebuild watch counters side by side, never added together: the seat-metadata
    /// revision (colors, pending state), the server's declared-set revision from the latest snapshot, the
    /// definition-delivery revision and the response revision.
    /// <para>
    /// The server term is not monotonic — it is assigned from <c>snapshot.Revision</c>, so it can move down. A sum of
    /// these would therefore stall on a real change whenever the server revision fell by exactly as much as
    /// another term rose, holding a stale program with nothing to report it. Keeping them apart lets the composition
    /// host's componentwise compare see each one move on its own (see <see cref="ISdfSceneEmitter.WriteRevision"/>).
    /// </para></summary>
    /// <param name="destination">The exactly-<see cref="RevisionComponentCount"/>-long span to fill.</param>
    public void WriteRevision(Span<int> destination) {
        destination[0] = m_roster.Revision;
        destination[1] = m_serverRevision;
        destination[2] = PresentationRevision;
        destination[3] = m_responseRevision;
    }

    // The correction error-smoothing state, one per entity, with a Begin/Decay/Apply/Reset lifecycle. Presentation
    // only — the sim never reads it, and it is never part of the pose flowing out to body.where. A
    // default-constructed easer has a zero (non-identity) m_orientation, but Apply is guarded on m_remaining > 0 and
    // Begin always sets the orientation before arming it (and construction calls Reset), so the zero is never observed.
    private struct RenderErrorEaser {
        // The old-minus-new position delta, the world-space orientation error quaternion E = qOld·conj(qNew) that decays
        // to identity, and the total/remaining smoothing seconds.
        private Vector3 m_position;
        private Quaternion m_orientation;
        private float m_window;
        private float m_remaining;

        // Fold the current (smoothstep-eased) offset into an interpolated render pose: the position error adds in and the
        // orientation error E, its angle scaled by the weight (VectorFunctions.ScaleTurn), is applied outermost (world
        // space) to the attitude, so the on-screen craft glides from where it was to authority. A no-op once the window
        // drains.
        public readonly void Apply(ref Vector3 position, ref Quaternion orientation) {
            if (
                (m_remaining > 0f) &&
                (m_window > 0f)
            ) {
                // Smoothstep ease: weight is 1 at receipt (craft sits at its old pose) and eases to 0 as the window drains
                // (craft arrives at authority), with a soft start and a soft settle. fraction = remaining/window runs 1→0.
                var fraction = (m_remaining / m_window);
                var weight = VectorFunctions.Smoothstep(t: fraction);

                position += (m_position * weight);
                // At weight 1 the render attitude is E · interpolated = the old attitude; at weight 0 it is the
                // interpolated (authoritative) attitude — the angular twin of the position offset's decay.
                orientation = (VectorFunctions.ScaleTurn(
                    fraction: weight,
                    turn: m_orientation
                ) * orientation);
            }
        }
        // Arm the easer with a further correction error, on top of the offset still being eased out, over a fresh window:
        // the pose shown moves by neither.
        public void Add(Vector3 positionError, Quaternion orientationError, float seconds) {
            var position = Vector3.Zero;
            var orientation = Quaternion.Identity;

            Apply(orientation: ref orientation, position: ref position);
            Begin(orientationError: Quaternion.Normalize(value: (orientationError * orientation)), positionError: (positionError + position), seconds: seconds);
        }
        // Arm the easer to carry the pose shown last frame onto a pose from another source over a window, or drop any
        // offset where the two lie further apart than the smoothing bound, so a jump that large shows at once.
        public void EaseFrom(Vector3 shownPosition, Quaternion shownOrientation, Vector3 position, Quaternion orientation, float bound, float seconds) {
            var error = (shownPosition - position);

            if (error.Length() > bound) {
                Reset();
                return;
            }
            Begin(orientationError: Quaternion.Normalize(value: (shownOrientation * Quaternion.Conjugate(value: orientation))), positionError: error, seconds: seconds);
        }
        // Arm the easer with a fresh correction error over a smoothing window — the Correction continuity path.
        public void Begin(Vector3 positionError, Quaternion orientationError, float seconds) {
            m_position = positionError;
            m_orientation = orientationError;
            m_window = seconds;
            m_remaining = seconds;
        }
        // Bleed the offset toward zero by the sub-step delta (frame-rate independent — same wall-clock window regardless
        // of how many sub-steps a frame banks).
        public void Decay(float deltaSeconds) {
            if (m_remaining > 0f) {
                m_remaining -= deltaSeconds;

                if (m_remaining < 0f) {
                    m_remaining = 0f;
                }
            }
        }
        // Turn and scale any in-flight offset with an in-place crossing, so it eases on in the carried frame.
        public void Carry(WorldPoseCarry carry) {
            if (m_remaining <= 0f) {
                return;
            }

            var rotation = carry.Rotation;

            m_position = (carry.Direction(direction: m_position) * carry.Scale);
            m_orientation = Quaternion.Normalize(value: ((rotation * m_orientation) * Quaternion.Conjugate(value: rotation)));
        }
        // Drop any in-flight offset (a hard teleport) so it never drags the avatar off an authoritative jump.
        public void Reset() {
            m_position = default;
            m_orientation = Quaternion.Identity;
            m_window = 0f;
            m_remaining = 0f;
        }
    }
}
