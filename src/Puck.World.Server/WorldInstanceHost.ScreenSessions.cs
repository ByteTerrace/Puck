using Puck.Commands;
using Puck.Hosting;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The declared surface that observes another world: a physical screen index or a named infinity layer.
/// The two arms have separate identities even when their authored names contain the same digits.</summary>
public abstract record WorldObservationSite : IComparable<WorldObservationSite> {
    private WorldObservationSite() { }

    /// <summary>A screen or placement face on the owning world.</summary>
    /// <param name="Index">The screen's resolved index.</param>
    public sealed record Screen(int Index) : WorldObservationSite;
    /// <summary>A named view layer in the owning world's sky.</summary>
    /// <param name="Name">The authored layer name.</param>
    public sealed record InfinityLayer(string Name) : WorldObservationSite;

    /// <summary>Orders screens by index, then infinity layers by ordinal name.</summary>
    /// <param name="other">The other surface, or null.</param>
    /// <returns>The comparison result.</returns>
    public int CompareTo(WorldObservationSite? other) => (this, other) switch {
        (_, null) => 1,
        (Screen left, Screen right) => left.Index.CompareTo(value: right.Index),
        (Screen, InfinityLayer) => -1,
        (InfinityLayer, Screen) => 1,
        (InfinityLayer left, InfinityLayer right) => StringComparer.Ordinal.Compare(x: left.Name, y: right.Name),
        _ => throw new InvalidOperationException(message: "Unknown world observation site."),
    };
    /// <summary>Describes the screen index or named infinity layer.</summary>
    /// <returns>The surface's diagnostic label.</returns>
    public sealed override string ToString() => this switch {
        Screen screen => screen.Index.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
        InfinityLayer layer => $"sky '{layer.Name}'",
        _ => throw new InvalidOperationException(message: "Unknown world observation site."),
    };
}
/// <summary>One session a world's screen or infinity layer observes its destination through, owned by the authority that
/// declares it: the destination it resolved, the mirror its observation feeds, and the observation itself. A presentation
/// reads it through <see cref="WorldInstanceHost.ScreenSession"/> or <see cref="WorldInstanceHost.InfinitySession"/>
/// and renders the mirror; it never admits or ends one.</summary>
public sealed class WorldObservationSession {
    private volatile WorldSessionObservation? m_observation;

    internal WorldObservationSession(string owner, WorldObservationSite site, WorldScreenSource.Session source, bool unread) {
        Owner = owner;
        Site = site;
        Source = RequestedSource = source;
        Mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed, unread: unread, shares: true);
    }

    /// <summary>Gets the destination instance's generation id, once resolved.</summary>
    public ulong GenerationId { get; internal set; }
    /// <summary>Gets the destination instance's name, or <see langword="null"/> when the destination did not resolve.</summary>
    public string? InstanceName { get; internal set; }
    /// <summary>Gets a value indicating whether the resolution minted a fresh generation.</summary>
    public bool IsNewGeneration { get; internal set; }
    /// <summary>Gets the mirror the session's observation feeds: what the destination discloses to the observer.</summary>
    public WorldSessionMirror Mirror { get; }
    /// <summary>Gets the live observation, or <see langword="null"/> when the destination refused one.</summary>
    public WorldSessionObservation? Observation {
        get => m_observation;
        internal set => m_observation = value;
    }
    /// <summary>Gets the name of the instance that declares the observing surface.</summary>
    public string Owner { get; }
    /// <summary>Gets why the surface observes nothing, or <see langword="null"/> while it observes.</summary>
    public string? Refusal { get; internal set; }
    /// <summary>Gets why the surface's own destination gave it nothing, when it observes its own world in that
    /// destination's place (a routed face's mirror), or <see langword="null"/> when it observes what it declares.</summary>
    public string? Declined { get; internal set; }
    /// <summary>Gets why the surface does not show the destination it declares: <see cref="Refusal"/> while it observes
    /// nothing, else <see cref="Declined"/>; <see langword="null"/> while it shows its destination.</summary>
    public string? Why => (Observation is null) ? Refusal : Declined;
    /// <summary>Gets the physical screen or named infinity layer that owns this observation.</summary>
    public WorldObservationSite Site { get; }
    /// <summary>Gets the session source the surface declares, following an edit of its rendering members; an
    /// edit of its destination opens a new session instead.</summary>
    public WorldScreenSource.Session Source { get; internal set; }
    internal WorldScreenSource.Session RequestedSource { get; set; }

    /// <summary>Gets how closely the declaring surface attends its destination, as the declaring world's last settle
    /// read it from its own population and the surface's authored reach (<see cref="WorldSessionAttention"/>). The
    /// destination's attention is at most this, and at most what the declaring world's own attention passes on.</summary>
    public WorldAttention Attention { get; internal set; } = WorldAttention.Watched;

    // A refusal remains settled until the destination definition changes.
    internal WorldDefinition? RefusedDefinition { get; set; }
    // Whether the refusal is a standing read's wait for a destination nothing runs, which is asked again whenever an
    // instance of the host starts or stops.
    internal bool Waiting { get; set; }
    // Whether the last settle forwarded input through this screen, so a stop sends one cancellation boundary.
    internal bool WasForwarding { get; set; }
    internal WorldPortalInputProducer? Input { get; set; }
}
public sealed partial class WorldInstanceHost {
    // Each owning instance's observations, and the definition, door closures, document admissions and set of running
    // instances they were reconciled against.
    private readonly Dictionary<string, (WorldDefinition? Reconciled, long Closures, int Admissions, long Running, SortedList<WorldObservationSite, WorldObservationSession> Rows)> m_screenSessions = new(comparer: StringComparer.Ordinal);

    // Both indexes publish together. Presentation's per-frame lookups use value keys, so reading an existing session
    // does not construct another observation identity.
    private sealed record PublishedObservations(
        IReadOnlyDictionary<(string Owner, int Screen), WorldObservationSession> Screens,
        IReadOnlyDictionary<(string Owner, string Layer), WorldObservationSession> InfinityLayers
    );

    private volatile PublishedObservations m_publishedScreenSessions = new(Screens: new Dictionary<(string Owner, int Screen), WorldObservationSession>(), InfinityLayers: new Dictionary<(string Owner, string Layer), WorldObservationSession>());

    /// <summary>Gets every session a world's screen observes its destination through, by owning instance and screen,
    /// as the host last published them. Safe from any thread.</summary>
    public IReadOnlyDictionary<(string Owner, int Screen), WorldObservationSession> ScreenSessions => m_publishedScreenSessions.Screens;
    /// <summary>Gets every session a named infinity layer observes its destination through, by owning instance and layer,
    /// as the host last published them. Safe from any thread.</summary>
    public IReadOnlyDictionary<(string Owner, string Layer), WorldObservationSession> InfinitySessions => m_publishedScreenSessions.InfinityLayers;
    /// <summary>Reads the session a world's screen observes its destination through. Safe from any thread.</summary>
    /// <param name="instanceName">The owning instance.</param>
    /// <param name="screenIndex">The screen index.</param>
    /// <returns>The session, or <see langword="null"/> when the screen declares none or its owner holds none now.</returns>
    public WorldObservationSession? ScreenSession(string instanceName, int screenIndex) => m_publishedScreenSessions.Screens.GetValueOrDefault(key: (instanceName, screenIndex));
    /// <summary>Reads the authority-owned session a named infinity layer observes its destination through.
    /// It follows the same admission and nesting lifetime as a screen session. Safe from any thread.</summary>
    /// <param name="instanceName">The owning instance.</param>
    /// <param name="layerName">The authored layer name.</param>
    /// <returns>The session, or null when the layer declares none or its owner holds none now.</returns>
    public WorldObservationSession? InfinitySession(string instanceName, string layerName) => m_publishedScreenSessions.InfinityLayers.GetValueOrDefault(key: (instanceName, layerName));

    // Every authored observation: screens, placement faces and named infinity layers. Their destinations all use the
    // same resolver and the owning authority's principal; presentation never opens an observation itself. A face whose
    // door stands closed (WorldPortalClosures) observes nothing: its session closes when the door shuts and opens again
    // when it opens, so a shut door holds no session and its glass shows no picture.
    // A routed face's site also names the session its self route observes (`selves`), which the settle opens in place of a
    // session its destination cannot give it, so a door whose destination is unresolved or refuses shows a mirror.
    private static SortedList<WorldObservationSite, WorldScreenSource.Session> DeclaredSessions(WorldDefinition definition, WorldPortalClosures? closures) =>
        DeclaredSessions(closures: closures, definition: definition, selves: null);
    private static SortedList<WorldObservationSite, WorldScreenSource.Session> DeclaredSessions(WorldDefinition definition, WorldPortalClosures? closures, Dictionary<WorldObservationSite, WorldScreenSource.Session>? selves) {
        var declared = new SortedList<WorldObservationSite, WorldScreenSource.Session>();

        foreach (var screen in definition.Screens) {
            if (screen.Source is WorldScreenSource.Session session) {
                declared[new WorldObservationSite.Screen(Index: screen.Index)] = session;
            }
        }

        foreach (var row in WorldFaceCatalog.For(definition: definition).Rows) {
            if (
                (row.ScreenIndex >= 0) &&
                (row.Source is WorldScreenSource.Session session) &&
                (closures?.IsClosed(placementId: row.PlacementId, face: row.FaceName) != true)
            ) {
                var site = new WorldObservationSite.Screen(Index: row.ScreenIndex);

                declared[site] = (RoutedSession(closures: closures, definition: definition, row: in row) ?? session);
                if ((selves is not null) && (RoutedFace(definition: definition, row: in row) is { } routed) && (WorldFaceRouting.Self(face: routed).Source is WorldScreenSource.Session self)) {
                    selves[site] = self;
                }
            }
        }

        foreach (var layer in (definition.Render.Sky?.Layers ?? [])) {
            if (layer is WorldRenderSkyLayer.View { Name: { } name, Destination: { } destination }) {
                declared[new WorldObservationSite.InfinityLayer(Name: name)] = new WorldScreenSource.Session(Destination: destination);
            }
        }

        return declared;
    }
    // The session a routed face observes on the route the door scan last recorded for it (WorldPortalClosures), or null
    // for a face with no routes, or one no scan has read yet, which observes its own source.
    private static WorldScreenSource.Session? RoutedSession(WorldDefinition definition, WorldPortalClosures? closures, in WorldFaceRow row) {
        if (
            (closures is null) ||
            !closures.TryRoute(face: row.FaceName, placementId: row.PlacementId, route: out var route) ||
            (RoutedFace(definition: definition, row: in row) is not { } face)
        ) {
            return null;
        }

        return (WorldFaceRouting.On(face: face, route: route).Source as WorldScreenSource.Session);
    }
    // The authored face row of a catalog row, when it carries routes.
    private static WorldPlacementFace? RoutedFace(WorldDefinition definition, in WorldFaceRow row) => (
        (WorldDefinitionRows.FindPlacement(id: row.PlacementId, placements: definition.Placements) is { } placement) &&
        (WorldDefinitionRows.FindPlacementFace(face: row.FaceName, placement: placement) is { Routes: not null } face)
    )
        ? face
        : null;
    // A value-only state write publishes a new definition every tick. Observation declarations depend only on
    // these immutable sections, including the effective face catalog (which changes when a bound face changes).


    // How many observations deep each running instance is seen, as of the sessions open now (ScreenDepths), and the queue its
    // walk takes; both reused, so a steady step allocates nothing.
    private readonly Dictionary<string, int> m_screenDepths = new(comparer: StringComparer.Ordinal);
    private readonly Queue<string> m_screenDepthQueue = new();

    // Whether an instance has a body a human occupies: someone stands in it. An instance that holds a tick (prepared,
    // executing or held on a dependency while another row of its wave settles) answers as it stood before that tick:
    // its population is its authority's until the tick completes.
    private static bool IsOccupied(WorldInstance instance) {
        if (instance.Server.Tick.PendingReason is not null) {
            return instance.OccupiedBetweenTicks;
        }

        var occupied = (instance.Server.Population.NextHumanOccupied(from: 0) >= 0);

        instance.OccupiedBetweenTicks = occupied;

        return occupied;
    }

    // The boot world's nesting depth (views.nestingDepth): how many observations deep a presentation shows another
    // world, through screens or infinity layers. The boot world's document decides it for authority and presentation.
    private int NestingDepth => (m_instances.TryGetValue(
        key: BootInstanceName,
        value: out var boot
    )
        ? boot.Server.Configuration.Views.NestingDepth
        : RenderGraphInstanceSet.DefaultNestingDepth);

    // Walks the open sessions from every world a presentation shows directly, the boot world and every world a human
    // stands in, at depth 0: a world a session observes is one observation deeper than the world that observes it,
    // at its shallowest observation.
    private void ScreenDepths() {
        m_screenDepths.Clear();
        m_screenDepthQueue.Clear();

        foreach (var (name, instance) in m_instances) {
            var isBoot = string.Equals(
                a: name,
                b: BootInstanceName,
                comparisonType: StringComparison.Ordinal
            );

            if (isBoot ? !SuppressesClientBootScreens(boot: instance) : IsOccupied(instance: instance)) {
                m_screenDepths[name] = 0;
                m_screenDepthQueue.Enqueue(item: name);
            }
        }

        while (m_screenDepthQueue.TryDequeue(result: out var owner)) {
            if (!m_screenSessions.TryGetValue(
                key: owner,
                value: out var owned
            )) {
                continue;
            }

            var depth = (m_screenDepths[owner] + 1);

            for (var index = 0; (index < owned.Rows.Count); index++) {
                var session = owned.Rows.Values[index];

                if (
                    (session.Observation is { Ended: false }) &&
                    (session.InstanceName is { } observed) &&
                    m_screenDepths.TryAdd(
                        key: observed,
                        value: depth
                    )
                ) {
                    m_screenDepthQueue.Enqueue(item: observed);
                }
            }
        }
    }
    // Whether an instance's screens and infinity layers observe right now: a world a presentation shows directly
    // (the boot world and any world a human stands in) and every world they observe, while it is fewer observations
    // deep than the nesting depth. A portal or infinity layer seen through another observation holds its destination
    // to that same depth. A world nobody stands in and nothing within that depth shows boots no destination.
    // Cycles end at the depth, since the walk visits each world once, at its shallowest. The depth is document data
    // and sessions are the authority's, so what a world observes never depends on what a presentation draws.
    private bool PresentsScreens(WorldInstance instance) {
        ScreenDepths();

        return (
            m_screenDepths.TryGetValue(
                key: instance.Name,
                value: out var depth
            ) &&
            (depth < NestingDepth)
        );
    }
    // Why each surface last narrated it does not show its destination, by owning instance and site. A settle reopens a
    // refused session whenever something its refusal rests on may have moved, so the line is said again only when the
    // reason changes.
    private readonly Dictionary<(string Owner, WorldObservationSite Site), string> m_narratedWhy = [];

    // Records why a surface does not show its destination, answering whether that differs from what was last recorded.
    private bool NoteWhy(string owner, WorldObservationSite site, string? why) {
        if (why is null) {
            return m_narratedWhy.Remove(key: (owner, site));
        }
        if (m_narratedWhy.TryGetValue(key: (owner, site), value: out var was) && string.Equals(a: was, b: why, comparisonType: StringComparison.Ordinal)) {
            return false;
        }
        m_narratedWhy[(owner, site)] = why;
        return true;
    }
    // Narrates, once per reason, why a newly opened session's surface does not show its destination: refused, so its glass
    // shows its fallback colour, or declined, so it shows its own world's mirror. A standing read's wait narrates itself.
    private void NarrateWhy(string owner, WorldObservationSession session) {
        if (session.Waiting || !NoteWhy(owner: owner, site: session.Site, why: session.Why) || (session.Why is not { } why)) {
            return;
        }
        NarrateScreenSession(text: (session.Observation is null)
            ? $"[world.screen: {owner} session {session.Site} refused ({why})]"
            : $"[world.screen: {owner} session {session.Site} shows its own world in place of its destination ({why})]");
    }
    // One screen-session line on the host's narration channel.
    private void NarrateScreenSession(string text) {
        if (m_narration.HasNarrationSink) {
            m_narration.Narrate(
                channel: "world.screen",
                text: text
            );
        }
    }
    private void PublishScreenSessions() {
        var screens = new Dictionary<(string Owner, int Screen), WorldObservationSession>();
        var layers = new Dictionary<(string Owner, string Layer), WorldObservationSession>();

        foreach (var (owner, sessions) in m_screenSessions) {
            // Each world's own sites, which a stream presenting that world on another authority relays (WorldSessionRelay).
            if (m_instances.TryGetValue(key: owner, value: out var instance)) {
                instance.Server.ObservingSites = [.. sessions.Rows.Values];
            }
            foreach (var (site, session) in sessions.Rows) {
                switch (site) {
                    case WorldObservationSite.Screen screen:
                        screens[(owner, screen.Index)] = session;
                        break;
                    case WorldObservationSite.InfinityLayer layer:
                        layers[(owner, layer.Name)] = session;
                        break;
                }
            }
        }

        m_publishedScreenSessions = new PublishedObservations(InfinityLayers: layers, Screens: screens);
    }
    // Opens one declared session: resolves its destination through the observation door, then observes it through the
    // destination's own admission. A refusal that leaves a destination this resolution started with nobody in it stops
    // that instance again. A destination still inside its own tick (another row of the wave) cannot admit an observer
    // now: the open answers null and the settle asks again after the destination's tick.
    private WorldObservationSession? OpenScreenSession(WorldInstance owner, WorldObservationSite site, WorldScreenSource.Session source) {
        // Only a presentation reads a session's mirror; in a host that presents nothing the destination still runs
        // and discloses, and the mirror drops what it is sent.
        var session = new WorldObservationSession(
            owner: owner.Name,
            site: site,
            source: source,
            unread: !m_presents
        );

        // A self route observes the world it stands in: no destination resolves and nothing starts. Its mirror shares
        // the class of every other session onto this authority under the same disclosure (WorldImageClasses), so a
        // world's mirrors and same-world windows apply one stream between them, and a presentation renders each as a
        // view of the world's own residency.
        if (string.Equals(a: source.Destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal)) {
            session.InstanceName = owner.Name;

            if (owner.Server.TryObserveAsSession(refusal: out var selfRefusal, sink: session.Mirror, sourceAuthority: owner.Server.AuthorityIdentity) is { } own) {
                session.Observation = own;
            } else {
                session.RefusedDefinition = owner.Server.Configuration;
                session.Refusal = $"its own world refuses a session: {selfRefusal}";
            }

            return session;
        }

        // A named infinity layer (a sky view) is a standing read, which starts no destination its row does not start
        // for reads; a screen or a door's face is a window, which starts what it opens onto.
        if (!TryResolveObservedDestination(
            destinationName: source.Destination,
            pending: out var pending,
            reason: out var reason,
            resolved: out var resolved,
            source: owner,
            standing: (site is WorldObservationSite.InfinityLayer),
            target: out var target,
            waiting: out var waiting
        )) {
            // A destination still being admitted off the pump opens at a later settle.
            if (pending) {
                return null;
            }
            session.Refusal = reason;
            session.Waiting = waiting;
            // A refusal is narrated once its settle knows what the surface shows instead (NarrateWhy).
            if (waiting) {
                NarrateScreenSession(text: $"[world.screen: {owner.Name} session {site} waits ({reason})]");
            }

            return session;
        }

        if (!resolved.IsNewGeneration && (target!.Server.Tick.PendingReason is not null)) {
            return null;
        }

        session.GenerationId = resolved.GenerationId;
        session.InstanceName = resolved.InstanceName;
        session.IsNewGeneration = resolved.IsNewGeneration;

        if (target!.Server.TryObserveAsSession(
            refusal: out var refusal,
            sink: session.Mirror,
            sourceAuthority: owner.Server.AuthorityIdentity
        ) is { } observation) {
            session.Observation = observation;
            NarrateScreenSession(text: $"[world.screen: {owner.Name} session {site} -> destination '{source.Destination}' resolved to instance '{resolved.InstanceName}' generation {resolved.GenerationId}{(resolved.IsNewGeneration
                ? " (new)"
                : "")} as {observation.Session.Describe()} disclosed {observation.Tier}]");

            return session;
        }

        session.RefusedDefinition = target.Server.Configuration;
        session.Refusal = $"destination '{source.Destination}' refuses a session: {refusal}";

        if (
            resolved.IsNewGeneration &&
            ReapIfEmpty(name: resolved.InstanceName)
        ) {
            m_resolver.AbortGeneration(instanceName: resolved.InstanceName);
        }

        return session;
    }
    // Closes one declared session: ends it, and stops its destination when no other session observes it and nobody
    // stands in it (a retained destination stays, by ReapIfEmpty's own rule).
    private void CloseScreenSession(WorldObservationSession session) {
        session.Observation?.Dispose();
        session.Observation = null;

        if (session.InstanceName is not { } name) {
            return;
        }

        foreach (var (_, sessions) in m_screenSessions) {
            foreach (var (_, other) in sessions.Rows) {
                if (
                    !ReferenceEquals(
                    objA: other,
                    objB: session
                ) &&
                    string.Equals(
                    a: other.InstanceName,
                    b: name,
                    comparisonType: StringComparison.Ordinal
                )
                ) {
                    return;
                }
            }
        }

        _ = ReapIfEmpty(name: name);
    }
    // Ends every session an instance's screens and infinity layers hold: it stopped presenting, or it retired.
    private void CloseScreenSessions(string owner) {
        if (!m_screenSessions.Remove(
            key: owner,
            value: out var sessions
        )) {
            return;
        }

        foreach (var (site, session) in sessions.Rows) {
            CloseScreenSession(session: session);
            _ = NoteWhy(owner: owner, site: site, why: null);
        }
        if (m_instances.TryGetValue(key: owner, value: out var instance)) {
            instance.Server.ObservingSites = [];
        }

        PublishScreenSessions();
    }
    // Maps one forward through the portal onto the destination: the glass point and direction through the door the
    // face's portal names, and the channels by name into the destination's own ordinals.
    private static bool TryMapForward(WorldDefinition destination, WorldChannelTable targetChannels, in WorldPortalFace face, in WorldPortalForward forward, out PlayerIntent mapped) {
        mapped = default;

        // The counterpart names a declared creation face on a destination placement: its geometry is what the glass maps
        // onto, whether or not that placement authors a face row of its own.
        if (
            !WorldPortalCounterpart.TryParse(
            counterpart: face.Counterpart,
            face: out var counterpartFace,
            placementId: out var counterpartPlacement
        ) ||
            !WorldFaceCatalog.For(definition: destination).TryFind(
            placementId: counterpartPlacement,
            faceName: counterpartFace,
            out var counterpartRow
        )
        ) {
            return false;
        }

        var channels = new ChannelValues();

        var sourceChannels = forward.Channels;

        for (var index = 0; (index < sourceChannels.ChannelCount); index++) {
            var address = sourceChannels.Address(declaration: index);

            if (targetChannels.TryGetOrdinal(name: sourceChannels.Name(ordinal: address)!, ordinal: out var target)) {
                if ((sourceChannels.Shape(ordinal: address) == ChannelShape.Relative) || (targetChannels.Shape(ordinal: target) == ChannelShape.Relative)) {
                    if ((sourceChannels.Shape(ordinal: address) == ChannelShape.Relative) && (targetChannels.Shape(ordinal: target) == ChannelShape.Relative) &&
                        (sourceChannels.RelativeUnit(ordinal: address) == targetChannels.RelativeUnit(ordinal: target))) {
                        channels.SetRelative(ordinal: target, value: targetChannels.ClampRelative(ordinal: target, raw: forward.Intent.Channels.Relative(ordinal: address).Value));
                    }
                } else {
                    channels[target] = targetChannels.Quantize(ordinal: target, value: forward.Intent[address]);
                }
            }
        }

        var frame = face.Frame;
        var counterpart = counterpartRow.Frame;

        mapped = new PlayerIntent(
            Channels: channels,
            SourceRay: new SourceRay(
                Direction: WorldFrameIsometry.MapVector(
                    destination: in counterpart,
                    source: in frame,
                    value: forward.Direction
                ),
                Origin: WorldFrameIsometry.MapPoint(
                    destination: in counterpart,
                    point: forward.Hit,
                    source: in frame
                )
            )
        );

        return true;
    }
    // Whether an instance takes the live input it is sent: it steps, rather than holding for a pause, a stop, its
    // mirrors or its retirement, and it is not driving its own tape, whose link drops live input.
    private static bool TakesInput(WorldInstance instance) => (
        (instance.Server.Configuration.SimulationRateHz > 0) &&
        !instance.IsPaused &&
        !instance.AwaitingMirrors &&
        !instance.Server.IsRetiring &&
        (instance.Tape is not { Mode: WorldReplayMode.Replaying })
    );
    // Forwards what an instance's engagement routed through its portal faces this step to each face's session, and
    // one cancellation to a face whose forwarding stopped (a disengage, a lost Control hold, a ray off the glass, a replayed
    // tick, or an owner that did not step). Each travels the destination's own link, where its tape records it. A
    // destination that is not taking input (paused, stopped, held, or driving its own tape) is sent nothing, and a
    // cancellation owed to it waits.
    private void ForwardScreenSessions(WorldInstance owner, SortedList<WorldObservationSite, WorldObservationSession> sessions, bool stepped) {
        var engagement = owner.Server.Engagement;

        for (var index = 0; (index < sessions.Count); index++) {
            var screen = sessions.Keys[index];
            var session = sessions.Values[index];

            if (screen is not WorldObservationSite.Screen physical) {
                continue;
            }
            if (
                (session.Observation is not { Ended: false } observation) ||
                (session.InstanceName is not { } name) ||
                !m_instances.TryGetValue(
                key: name,
                value: out var destination
            )
            ) {
                session.WasForwarding = false;

                continue;
            }

            if (!TakesInput(instance: destination)) {
                continue;
            }

            var mapped = default(PlayerIntent);
            var found = false;
            var selected = default(WorldPortalForward);

            // A mirror shows the world it stands in: input pointed through it reaches that world directly, never again
            // through the glass.
            if (
                stepped &&
                !string.Equals(a: session.Source.Destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal) &&
                engagement.TryPortalFace(
                face: out var authored,
                screenIndex: physical.Index
            )
            ) {
                var face = authored.On(destination: session.Source.Destination);
                var forwards = engagement.PortalForwards;

                for (var forwardIndex = 0; (forwardIndex < forwards.Count); forwardIndex++) {
                    var forward = forwards[forwardIndex];

                    if (
                        (forward.ScreenIndex == physical.Index) &&
                        TryMapForward(
                        destination: destination.Server.Configuration,
                        targetChannels: (destination.Server.Input.TryGet(observation.Session, out var inputOwner)
                            ? inputOwner!.Mapping.Channels : destination.Server.Population.InputCatalog.DefaultMapping.Channels),
                        face: in face,
                        forward: in forward,
                        mapped: out mapped
                    )
                    ) {
                        found = true;
                        selected = forward;

                        break;
                    }
                }
            }

            if (
                !found &&
                !session.WasForwarding
            ) {
                continue;
            }

            if (found) {
                session.Input ??= new WorldPortalInputProducer(destination: destination, session: observation.Session);
                _ = session.Input.Forward(destination, owner.Server, in selected, mapped);
            } else {
                session.Input?.Stop(destination: destination);
            }
            session.WasForwarding = found;
        }
    }

    /// <summary>Settles one instance's observations after it stepped (or when it was admitted): opens a session for
    /// each declared screen or named infinity layer that observes a destination, closes removed or re-pointed sessions,
    /// and asks a destination that ended a session to admit it again. Physical portal faces also forward the input
    /// their engagement routed this step. A world holds sessions only while a presentation shows it within the nesting
    /// depth (the boot world's <c>views.nestingDepth</c>): the boot world, a world a human stands in, or a world they
    /// observe through screens or infinity layers, to that depth. A replayed tick routes no input
    /// (<see cref="Server.WorldServer.ReplaysInput"/>), since its destinations are not replaying with it.
    /// Called on the thread that steps the instance.</summary>
    /// <param name="instance">The instance that stepped, or that was admitted or held this tick.</param>
    /// <param name="stepped">Whether the instance stepped: false when it was admitted, or held by a pause or a stop,
    /// when its sessions still follow its definition but it forwards nothing.</param>
    public void SettleScreenSessions(WorldInstance instance, bool stepped) {
        ArgumentNullException.ThrowIfNull(argument: instance);

        if (!PresentsScreens(instance: instance)) {
            CloseScreenSessions(owner: instance.Name);

            return;
        }

        if (!m_screenSessions.TryGetValue(
            key: instance.Name,
            value: out var owned
        )) {
            owned = (null, -1L, m_admissions.Revision, m_runningRevision, new SortedList<WorldObservationSite, WorldObservationSession>());
        }

        var definition = instance.Server.Configuration;
        // The door scan is the closures' one writer, and it runs on this thread just before the settle.
        var closures = instance.PortalClosures;
        var closed = (closures?.Revision ?? owned.Closures);
        // A destination whose admission refused is asked again once something that refusal rests on has moved.
        var admissions = m_admissions.Revision;
        // A standing read waiting for a destination nothing ran is asked again once an instance starts or stops.
        var running = m_runningRevision;
        var changed = false;

        if ((!ReferenceEquals(definition, owned.Reconciled)) || (closed != owned.Closures) || (admissions != owned.Admissions) || (running != owned.Running)) {
            var selves = new Dictionary<WorldObservationSite, WorldScreenSource.Session>();
            var declared = DeclaredSessions(closures: closures, definition: definition, selves: selves);

            foreach (var screen in owned.Rows.Keys.ToList()) {
                var session = owned.Rows[screen];
                var requested = session.RequestedSource;
                var stillDeclared = declared.TryGetValue(screen, out var source) && source.Destination == requested.Destination;
                var fallback = session.Declined is not null;
                var retry = fallback
                    ? admissions != owned.Admissions || (session.Waiting && running != owned.Running) || !selves.ContainsKey(screen)
                    : session.Refusal is not null && (!ReferenceEquals(definition, owned.Reconciled) ||
                        admissions != owned.Admissions || (session.Waiting && running != owned.Running) || source != requested);
                if (!stillDeclared || retry) {
                    CloseScreenSession(session: session);
                    _ = owned.Rows.Remove(key: screen);
                    changed = true;
                } else {
                    session.RequestedSource = source!;
                    var shown = fallback ? selves[screen] : source!;
                    if (session.Source != shown) {
                        session.Source = shown;
                        changed = true;
                    }
                }
            }

            var deferred = false;

            foreach (var (screen, source) in declared) {
                if (!owned.Rows.ContainsKey(key: screen)) {
                    if (OpenScreenSession(owner: instance, site: screen, source: source) is { } opened) {
                        // A routed face whose destination did not resolve or refused it shows its own world instead,
                        // as its crossing falls back to it: a door is never a wall. A mirror its own world refuses too
                        // observes nothing (and its self route started nothing to stop), so the face keeps the
                        // destination's refusal, which names what the author must change.
                        if (
                            (opened.Refusal is not null) && selves.TryGetValue(key: screen, value: out var self) &&
                            (OpenScreenSession(owner: instance, site: screen, source: self) is { Observation: not null } mirror)
                        ) {
                            mirror.Declined = opened.Refusal;
                            mirror.RequestedSource = source;
                            mirror.Waiting = opened.Waiting;
                            CloseScreenSession(session: opened);
                            opened = mirror;
                        }
                        NarrateWhy(owner: instance.Name, session: opened);
                        owned.Rows[screen] = opened;
                        changed = true;
                    } else {
                        deferred = true;
                    }
                }
            }

            // A deferred open leaves the reconciliation owed, so the next settle opens it.
            owned = (deferred ? null : definition, closed, admissions, running, owned.Rows);
            m_screenSessions[instance.Name] = owned;
        }

        // A destination that ended a session (a rebuild ends every one) is asked once to admit the observer again,
        // observing into the same mirror; after a refusal the observer's picture stays withdrawn.
        for (var index = 0; (index < owned.Rows.Count); index++) {
            var screen = owned.Rows.Keys[index];
            var session = owned.Rows.Values[index];

            if (
                (session.Observation is not { Ended: true } && session.Refusal is null) ||
                (session.InstanceName is not { } name) ||
                !m_instances.TryGetValue(
                key: name,
                value: out var destination
            )
            ) {
                continue;
            }

            if (session.Refusal is not null && ReferenceEquals(session.RefusedDefinition, destination.Server.Configuration)) { continue; }
            session.Observation?.Dispose();
            session.RefusedDefinition = destination.Server.Configuration;

            if (destination.Server.TryObserveAsSession(
                refusal: out var refusal,
                sink: session.Mirror,
                sourceAuthority: instance.Server.AuthorityIdentity
            ) is { } observation) {
                session.Observation = observation;
                session.Refusal = null;
                changed = true;
                session.Input = null;
                _ = NoteWhy(owner: instance.Name, site: screen, why: session.Why);
                NarrateScreenSession(text: $"[world.screen: {instance.Name} session {screen} -> destination '{session.Source.Destination}' ended its session — observing again as {observation.Session.Describe()}]");
            } else {
                changed = true;
                session.Refusal = $"destination '{session.Source.Destination}' refuses a session: {refusal}";
                _ = NoteWhy(owner: instance.Name, site: screen, why: session.Why);
                NarrateScreenSession(text: $"[world.screen: {instance.Name} session {screen} -> destination '{session.Source.Destination}' ended its session and refuses another ({refusal}) — its picture is withdrawn]");
            }
        }

        ReadSiteAttention(owner: instance, sessions: owned.Rows);
        ForwardScreenSessions(
            owner: instance,
            sessions: owned.Rows,
            stepped: stepped
        );

        if (changed) {
            PublishScreenSessions();
        }
    }
}
