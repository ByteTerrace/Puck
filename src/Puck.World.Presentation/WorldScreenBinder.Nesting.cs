using Puck.Abstractions.Cameras;
using Puck.Abstractions.Sources;
using Puck.Commands;
using Puck.Hosting;
using Puck.World.Client;

namespace Puck.World;

// The screens of every world the presentation shows other than the boot world: a world seats are presented in, at depth
// 0, and every session's destination, one level deeper than the screen showing it. Each is a WorldNestedScreens whose
// session screens are session feeds of their own, to the boot world's views.nestingDepth, so a portal seen through a
// portal renders its own destination, recursively. Every other screen shows that world's own sources: a machine or a
// probe its own host's (MachinesOf), a camera its own camera (WorldScreenBinder.NestedCameras), and text its own font
// catalog's (WorldSessionSceneEmitter). Every feed renders as any session does: its destination's endpoint
// scene while its session's proof says it is handed the whole scene, which every seat presented there and every other such feed at any depth
// shares, a scene shared with the feeds proved to be handed the same scene, or a residency of its own. Each view of a residency binds the screens of the level it renders
// (ISdfScreenSources.ReadOf takes the view), so one world seen at two depths shows each level's own images.
public sealed partial class WorldScreenBinder {
    // The presentation's nesting depth (the boot world's views.nestingDepth), read each produced frame.
    private int m_nestingDepth = RenderGraphInstanceSet.DefaultNestingDepth;
    // The screens of each world seats are presented in, by its scene.
    private readonly Dictionary<WorldRoutedScene, WorldNestedScreens<SessionFeed>> m_routedScreens = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<WorldRoutedScene> m_retiredRoutedScreens = [];
    // What each set of nested screens presents: its world's instance and the eye a window among its screens fits to.
    private readonly Dictionary<WorldNestedScreens<SessionFeed>, NestedOwner> m_nestedOwners = new(comparer: ReferenceEqualityComparer.Instance);
    // Every session feed, the boot world's first, then each level's beneath its world, and each by its view's name;
    // rebuilt when a feed opens or closes.
    private readonly List<SessionFeed> m_feeds = [];
    private readonly Dictionary<string, SessionFeed> m_feedsByName = new(comparer: StringComparer.Ordinal);
    private bool m_feedsMoved = true;
    // The source instances the routed worlds' screens show, and those only sessions' screens show, as the last moved
    // frame published them.
    private IReadOnlyList<RenderGraphInstance> m_nestedSources = [];

    private NestedSessions? m_nestedSessions;

    // Opens and closes nested session feeds over the sessions the authority holds.
    private NestedSessions NestedSessionsOf() => (m_nestedSessions ??= new NestedSessions(binder: this));
    // The presentation's nesting depth: the boot world's, as its authority holds it.
    private int BootNestingDepth() => (BootDefinition()?.Views.NestingDepth ?? RenderGraphInstanceSet.DefaultNestingDepth);
    // Whether a producer's content is a pure function of its settings, which every world a screen shows shares; a
    // producer of the local device's content (a camera, a desktop capture) is never opened for a world a screen shows.
    private static bool SharesProducer(string id) => (
        WorldImageProducerVocabulary.TryGet(
            id: id,
            shape: out var shape
        ) &&
        (shape.Content == ImageContentClass.Deterministic)
    );
    // Follows every presented world's screens for the frame being prepared: the nesting depth, the boot world's session
    // feeds' destinations, each world a seat is presented in, and every level beneath them. Allocates only when a level's
    // screens or the feeds they show move.
    private void ReconcileNesting() {
        var depth = BootNestingDepth();
        var moved = false;

        if (depth != m_nestingDepth) {
            m_nestingDepth = depth;
            moved = true;
            ReconcileMappings();
        }

        var sessions = NestedSessionsOf();

        foreach (var slot in m_slots.Values) {
            if (m_nestingDepth == 0) {
                ReleaseSlotSession(slot: slot);

                continue;
            }

            if (slot.Session is { } feed) {
                moved |= ReconcileFeed(
                    feed: feed,
                    sessions: sessions
                );
            }
        }

        moved |= ReconcilePresentedLevels(sessions: sessions);

        if (!(moved || m_feedsMoved)) {
            return;
        }

        RebuildFeeds();
        PublishNesting();
        PruneNestedFilms();
        ReconcileViews();
    }
    // Follows one level's screens and every feed they show.
    private bool ReconcileLevel(WorldNestedScreens<SessionFeed> screens, NestedSessions sessions, bool expand = true) {
        var cameras = screens.Cameras;
        var moved = screens.Reconcile(
            displayed: expand,
            nestingDepth: m_nestingDepth,
            sessions: sessions
        );

        m_cameraLevelsMoved |= !ReferenceEquals(objA: cameras, objB: screens.Cameras);

        // Indexed, since a level's views may close while the frame walks them.
        for (var index = 0; (index < screens.Views.Count); index++) {
            moved |= ReconcileFeed(
                feed: screens.Views[index],
                sessions: sessions
            );
        }

        return moved;
    }
    // Follows a feed's destination's screens, opening them the first time it shows its destination.
    private bool ReconcileFeed(SessionFeed feed, NestedSessions sessions) {
        var moved = false;

        if (feed.Nested is not { } screens) {
            screens = NestFeed(feed: feed);
            moved = true;
        }

        // The feed itself stays registered so a camera cut can discover it. Its session children are only needed
        // once this level has a reader. A camera exported independently of the parent can also show this level.
        var share = Settings?.DisplayHeightShare;
        var expand = ((share is null) || (share(feed.RegistrationName) > 0d));

        if (!expand && (share is not null)) {
            foreach (var camera in screens.Cameras) {
                if (m_nestedViewExports.ContainsKey(key: camera.Name) || (share(camera.Name) > 0d)) {
                    expand = true;
                    break;
                }
            }
        }
        // Keep an observed level across held refreshes, just as the host keeps a parked portal's storage.
        // Rebuilding its children on every low-rate refresh would recompose the graph every few frames.
        // A window drawing its world's far product, or waiting on it, shows none of that world's screens (FarWindowOf).
        if (feed.FarDraw != FarWindow.Whole) {
            expand = false;
            feed.NestingHold = 0;
        } else if (expand) { feed.NestingHold = WorldViewGraphHost.ParkedShrinkFrames; } else if (feed.NestingHold > 0) { feed.NestingHold--; expand = true; }
        return moved | ReconcileLevel(
            expand: expand,
            screens: screens,
            sessions: sessions
        );
    }
    // Opens a feed's level of screens. Apart from ReconcileFeed, whose every call would otherwise allocate the closure
    // the definition reader captures.
    private WorldNestedScreens<SessionFeed> NestFeed(SessionFeed feed) {
        var screens = new WorldNestedScreens<SessionFeed>(
            definition: () => feed.Mirror.Definition,
            depth: feed.Depth,
            head: feed.RegistrationName,
            shares: SharesProducer,
            world: feed.InstanceName
        );

        feed.Nested = screens;
        m_nestedOwners[screens] = new NestedOwner(
            Viewer: ViewerOf(feed: feed),
            Feed: feed,
            Instance: feed.InstanceName,
            Local: DestinationOf(feed: feed),
            Scene: null
        );
        m_accessBindingsVersion++;

        return screens;
    }
    // Lists the feeds again when one opened or closed since they were last listed.
    private void EnsureFeeds() {
        if (m_feedsMoved) {
            RebuildFeeds();
        }
    }
    // Lists every feed, the boot world's first, then each level beneath its world, and names them.
    private void RebuildFeeds() {
        m_feeds.Clear();
        m_feedsByName.Clear();

        foreach (var slot in m_slots.Values) {
            if (slot.Session is { } feed) {
                AddFeed(feed: feed);
            }
        }

        AddPresentedFeeds();

        m_feedsMoved = false;
        m_cameraLevelsMoved = true;
        m_accessBindingsVersion++;
    }
    private void AddFeed(SessionFeed feed) {
        m_feeds.Add(item: feed);
        m_feedsByName[feed.RegistrationName] = feed;

        if (feed.Nested is { } screens) {
            for (var index = 0; (index < screens.Views.Count); index++) {
                AddFeed(feed: screens.Views[index]);
            }
        }
    }
    // Publishes the source instances the levels' screens show: a routed world's beside the boot world's, which every
    // view of a world the display shows reads, and every other level's beside the views, which only the session whose
    // screens show them reads.
    private void PublishNesting() {
        Mappings.ReconcileRouted(sources: RoutedSources());

        var nested = new List<RenderGraphInstance>();

        foreach (var feed in m_feeds) { AddSources(feed.Nested); }
        foreach (var entry in InfinityEntries()) { AddSources(entry.Screens); }
        m_nestedSources = nested;

        void AddSources(WorldNestedScreens<SessionFeed>? screens) {
            if (screens is null) { return; }
            for (var index = 0; index < screens.Sources.Count; index++) {
                var source = screens.Sources[index];
                if (
                    !WorldSourceInstances.Holds(
                        instances: Mappings.Sources.Instances,
                        name: source.Name
                    ) &&
                    !WorldSourceInstances.Holds(
                        instances: nested,
                        name: source.Name
                    )
                ) {
                    nested.Add(item: source);
                }
            }
        }
    }

    /// <summary>Describes every level the presentation nests, one segment each: the nesting depth, then each world seats
    /// are presented in (<c>routed$&lt;digest&gt; depth 0 world &lt;authority&gt;</c>) and each session view, at every
    /// depth, by name — its
    /// depth, destination, the residency it renders through (<c>world</c>, the World's own, for a session of the boot
    /// world; <c>endpoint:&lt;authority&gt;</c>, shared with every seat and window presenting that world; or <c>own</c>), and what each of its world's screens shows: a session view one
    /// level deeper, a camera view of that world, a source instance (a machine's or a probe's of that world's own host,
    /// with the fault that leaves it dark in parentheses), a fallback colour's source past the depth, <c>text</c>, or
    /// <c>none</c>; then <c>text-fault</c> and why, when the world's font catalog does not resolve. A host that draws
    /// nothing builds no scene for a world a seat is routed to on another authority, and lists it as
    /// <c>routed$&lt;digest&gt; depth 0 world &lt;authority&gt; unread fonts &lt;n&gt; machines &lt;n&gt;</c>, the fonts and
    /// machines its delivered document carries, with <c>text-resolved</c> when every font pin is held or <c>text-fault</c> and the reason.</summary>
    /// <returns>The description.</returns>
    public string DescribeNesting() {
        EnsureFeeds();

        var builder = new System.Text.StringBuilder();

        _ = builder.Append(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"depth {BootNestingDepth()} home-filmed={m_homeViewIndices.Count} home-registered={m_feeds.Count(static feed => feed.Home && feed.Registered)}"
        );

        if (Presenter is null) {
            AppendUnreadLevels(builder: builder);
        } else {
            AppendRoutedLevels(builder: builder);
        }

        foreach (var feed in m_feeds) {
            var via = (feed.Home
                ? "world"
                : ((RoutedWindowOf(feed: feed) is { } window)
                    ? ((window.Scene.Endpoint is null) ? $"shared:{window.Scene.Name}" : $"endpoint:{window.Scene.Authority}")
                    : (feed.Registered
                        ? "own"
                        : "unregistered")));

            _ = builder.Append(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $" | {feed.RegistrationName} depth {feed.Depth} destination {feed.Destination} via {via}"
            );

            if (feed.Nested is { } screens) {
                AppendScreens(
                    builder: builder,
                    screens: screens,
                    textFault: (RoutedWindowOf(feed: feed)?.Scene.TextFault ?? feed.Emitter?.TextFault)
                );
            }
        }

        return builder.ToString();
    }

    /// <summary>Gets the reader the composition root wires to its instance host: it adds each authority another process
    /// runs that a local seat is routed to. It reads the seats' routes, which the pump owns, and no authority state. A
    /// binder without one lists no such world.</summary>
    public Action<List<WorldAuthorityEndpoint>>? RemoteSeatEndpoints { get; init; }

    // The worlds on other authorities that seats are routed to, on a host with no presenter to build their scenes.
    private void AppendUnreadLevels(System.Text.StringBuilder builder) {
        var endpoints = new List<WorldAuthorityEndpoint>();

        RemoteSeatEndpoints?.Invoke(obj: endpoints);

        foreach (var endpoint in endpoints) {
            var definition = endpoint.Definition;

            _ = builder.Append(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $" | {WorldViewNames.Routed(authority: endpoint.Identity)} depth 0 world {endpoint.Identity} unread fonts {(definition.Text?.Fonts?.Count ?? 0)} machines {definition.Machines.Count}"
            );
            if (WorldTextCatalog.Unheld(definition: definition) is { } fault) {
                _ = builder.Append(value: $" text-fault {fault}");
            } else if (definition.Text?.Fonts is { Count: > 0 }) {
                _ = builder.Append(value: " text-resolved");
            }
            // The world a routed scene of this endpoint resolves its machines in (WorldRoutedScene.Authority, the
            // endpoint's identity), so this listing reads what a windowed host's screens would sample.
            AppendMachineScreens(builder: builder, definition: definition, machines: MachinesOf(world: endpoint.Identity));
            AppendSessionScreens(builder: builder, definition: definition, world: endpoint.Identity);
        }
    }
    // Each session screen of a world this host draws nothing of, and the session its authority relayed for it:
    // `<index>:<destination> relayed` when the presentation would draw it, the session's destination as the relay names
    // it, and otherwise the reason it shows nothing in parentheses.
    private void AppendSessionScreens(System.Text.StringBuilder builder, WorldDefinition definition, string world) {
        var any = false;

        void Append(int index, WorldScreenSource.Session declared) {
            _ = builder.Append(value: (any ? " " : " session-screens "));
            any = true;
            var hosted = Observations.Screen(owner: world, screen: index);
            var destination = (hosted?.Source ?? declared).Destination;
            var shown = ((hosted is null)
                ? " (the authority relays no session for it)"
                : ((hosted.Refusal is { } refusal) ? $" ({refusal})" : ((hosted.Observation is null) ? " (not observed)" : " relayed")));

            _ = builder.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{index}:{destination}{shown}");
        }

        foreach (var screen in definition.Screens) {
            if (screen.Source is WorldScreenSource.Session declared) {
                Append(declared: declared, index: screen.Index);
            }
        }
        foreach (var row in WorldFaceCatalog.For(definition: definition).Rows) {
            if ((row.ScreenIndex >= 0) && (row.Source is WorldScreenSource.Session declared)) {
                Append(declared: declared, index: row.ScreenIndex);
            }
        }
    }
    // Each machine screen of a world this host draws nothing of, and whether the copy of its machines this process runs
    // resolves the screen's output: `<index>:<instance>`, with the reason in parentheses when it does not.
    private static void AppendMachineScreens(System.Text.StringBuilder builder, WorldDefinition definition, Puck.World.Protocol.WorldMachinePresentation? machines) {
        var any = false;

        foreach (var screen in definition.Screens) {
            if (screen.Source is not WorldScreenSource.Machine machine) {
                continue;
            }
            _ = builder.Append(value: (any ? " " : " machine-screens "));
            any = true;
            var reason = ((machines is null)
                ? "no machines run here"
                : ((machines.Value.VideoOutput(instance: machine.Instance, output: machine.Output) is not null)
                    ? null
                    : (machines.Value.Faults.GetValueOrDefault(key: machine.Instance) ?? "no output")));

            _ = builder.Append(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{screen.Index}:{machine.Instance}{((reason is null) ? "" : $" ({reason})")}"
            );
        }
    }
    private void AppendScreens(System.Text.StringBuilder builder, WorldNestedScreens<SessionFeed> screens, string? textFault) {
        _ = builder.Append(value: ((screens.Rows.Count == 0)
            ? " screens none"
            : " screens"));

        foreach (var row in screens.Rows) {
            var instance = screens.InstanceOf(screen: row.Index);
            var shown = (instance ?? ((row.Source is WorldScreenSource.Text)
                ? "text"
                : "none"));
            var fault = (((instance is not null) && (SourceFault(instance: instance) is { } reason))
                ? $" ({reason})"
                : "");

            _ = builder.Append(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $" {row.Index}:{shown}{fault}"
            );
        }

        _ = builder.Append(value: ((textFault is null)
            ? ""
            : $" text-fault {textFault}"));
    }

    /// <inheritdoc/>
    /// <remarks>A session reports its destination's screens as it shows them; a world view whose seat is presented in
    /// another world, that world's; a camera view of another world, the screens of the level that films it.</remarks>
    public bool TryPlacements(string view, out IReadOnlyList<SourceMapping> placements) {
        ArgumentNullException.ThrowIfNull(argument: view);

        var (known, level) = PresentedLevelOf(view: view);

        if (!known && (SessionFeedOf(name: view) is { } feed)) {
            (known, level) = (true, feed.Nested);
        }

        if (!known && (NestedCameraLevel(name: view) is { } filmed)) {
            (known, level) = (true, filmed);
        }

        placements = (level?.Mappings.Mappings ?? []);

        return known;
    }
    /// <inheritdoc/>
    /// <remarks>A session's screen stands in its parent's destination, a routed world's in that world, one a camera view
    /// of another world films in the world of the level that films it, and the boot world's in the world every other
    /// world view and every boot camera view renders.</remarks>
    public WorldPortalGlass PortalGlass(string consumer, string producer, out WorldScreen? glass) => ResolveGlass(consumer: consumer, glass: out glass, producer: producer, world: out _);
    /// <inheritdoc/>
    /// <remarks>Resolves the glass as <see cref="PortalGlass(string, string, out WorldScreen?)"/> does.</remarks>
    public WorldPortalGlass PortalGlass(string consumer, string producer, out WorldScreen? glass, out WorldDefinition? world) => ResolveGlass(consumer: consumer, glass: out glass, producer: producer, world: out world);

    // The one resolution of where a consumer's world shows a session's glass, and the definition of that world.
    private WorldPortalGlass ResolveGlass(string consumer, string producer, out WorldScreen? glass, out WorldDefinition? world) {
        glass = null;
        world = null;

        if (!m_feedsByName.TryGetValue(
            key: producer,
            value: out var shown
        )) {
            return WorldPortalGlass.None;
        }

        var (known, level) = PresentedLevelOf(view: consumer);

        if (!known && m_feedsByName.TryGetValue(
            key: consumer,
            value: out var parent
        )) {
            (known, level) = (true, parent.Nested);
        }

        if (!known && (NestedCameraLevel(name: consumer) is { } filmed)) {
            (known, level) = (true, filmed);
        }

        // A consumer that is no level renders the boot world, when it is one of its views or a camera view of it.
        if (!known) {
            if (!(string.Equals(
                a: consumer,
                b: WorldViewGraphs.WorldInstance,
                comparisonType: StringComparison.Ordinal
            ) || (WorldViewNames.ViewOf(instance: consumer) is not null) || m_cameraViews.ContainsKey(key: consumer))) {
                return WorldPortalGlass.None;
            }
            world = BootDefinition();
            return BootGlass(
                glass: out glass,
                shown: shown
            );
        }

        if (
            (level is null) ||
            !(level.Children.TryGetValue(
                key: shown.ScreenIndex,
                value: out var child
            ) && ReferenceEquals(
                objA: child,
                objB: shown
            ))
        ) {
            return WorldPortalGlass.Elsewhere;
        }

        glass = level.RowOf(screen: shown.ScreenIndex);
        world = level.Definition;

        return ((glass is null)
            ? WorldPortalGlass.None
            : WorldPortalGlass.Found);
    }
    // Where a boot world's view shows a session's glass: the boot world's own row for one of its screens, elsewhere for a
    // screen of another level.
    private WorldPortalGlass BootGlass(SessionFeed shown, out WorldScreen? glass) {
        glass = null;

        if (
            (shown.ParentFeed is not null) ||
            (shown.RootScene is not null) ||
            (shown.ParentInfinity is not null)
        ) {
            return WorldPortalGlass.Elsewhere;
        }

        glass = RowOf(screen: shown.ScreenIndex);

        return ((glass is null)
            ? WorldPortalGlass.None
            : WorldPortalGlass.Found);
    }

    /// <inheritdoc/>
    /// <remarks>A session wants its existing residency. Any other view wants the residency it resolves this frame, the
    /// World's own, or the routed scene a seat is presented in.</remarks>
    public void Want(string view, string consumer, string why, float metres, bool displayed = false) {
        // A predicted approach has a distance. It can request staging
        // without asking the host to film an unseen session.
        var session = m_feedsByName.TryGetValue(view, out var feed);
        if (session && float.IsNaN(metres)) { feed!.ReadAt = m_frameSerial; }
        var residency = (session
            ? ResidencyOfFeed(view: view)
            : ((ViewHost is { } host) ? ResolveInstanceView(name: view, world: host)?.Residency : null));

        residency?.Want(consumer: consumer, metres: metres, why: why, displayed: displayed);
    }

    /// <inheritdoc/>
    public float WakeLead(string view) => ResidencyOfFeed(view) is { IsParked: true } asleep ? asleep.WakeLeadSeconds : 0f;

    /// <inheritdoc/>
    public bool TryArrival(string view, in WorldPortalApproach approach, out Puck.SdfVm.SdfViewSnapshot arrival) {
        arrival = default;
        if (!m_feedsByName.TryGetValue(view, out var feed) || feed.Projection != WorldScreenProjection.Window ||
            !Available(feed) || feed.Local() is not { } local ||
            !WorldWindowFrustumFit.TryMapArrival(local, feed.Mirror.Definition, feed.ScreenIndex, feed.Destination,
                in approach, out var eye)) { return false; }
        arrival = new(eye, new(0f, 0f, 1f, 1f)) {
            Audience = feed.Audience, DemandHeight = approach.PixelHeight, Source = feed.RegistrationName,
            CutRevision = unchecked((long)feed.GenerationId),
        };
        return true;
    }

    // FilmHomeViews gives a registered session a camera only when read. Its environment input
    // stays on the host's graph throughout, without binding an unfilmed camera or starting a feed.
    Puck.SdfVm.SdfWorldResidency? IWorldViewScenes.SharedEnvironment(string view) =>
        m_feedsByName.TryGetValue(view, out var feed) && feed.Home && feed.Registered && Available(feed: feed)
            ? ViewHost : null;

    // The residency a session view renders: the World's own, its endpoint scene's or its own; null for a view no feed
    // names or one whose residency does not exist yet. Creates none.
    private Puck.SdfVm.SdfWorldResidency? ResidencyOfFeed(string view) => (m_feedsByName.TryGetValue(key: view, value: out var feed)
        ? (feed.Home
            ? ViewHost
            : ((feed.Route.Window is { } window)
                ? m_routedResidencies.GetValueOrDefault(key: window.Scene)
                : m_viewResidencies.GetValueOrDefault(key: feed.RegistrationName)?.Residency))
        : null);

    // What one level's screens present: the instance whose screen sessions they show, the world their glass stands in,
    // and the eye a window among them fits to, with the feed or routed scene the level belongs to.
    private sealed record NestedOwner(string Instance, Func<WorldDefinition?> Local, Func<CameraSnapshot?> Viewer, SessionFeed? Feed, WorldRoutedScene? Scene) {
        public InfinityEntry? Infinity { get; init; }
        // The extents of the source instances the level's screens show, which its mappings publish at.
        public NestedImages? Images { get; set; }
    }
    // The extent of the image a level's screen shows: its machine output's framebuffer, from the level's world's own
    // host, or its source instance's running image.
    private sealed class NestedImages(WorldScreenBinder binder, WorldNestedScreens<SessionFeed> screens) : IWorldScreenImages {
        private long m_lastBinderRevision = -1;
        private ulong m_lastMachineRevision = ulong.MaxValue;

        private long m_revision;

        /// <inheritdoc/>
        public long? ExtentRevision {
            get {
                var binderRevision = binder.m_extentRevision;
                var machineRevision = (binder.MachinesOf(world: screens.World)?.InstanceRevision ?? 0UL);

                if (
                    (binderRevision != m_lastBinderRevision) ||
                    (machineRevision != m_lastMachineRevision)
                ) {
                    m_lastBinderRevision = binderRevision;
                    m_lastMachineRevision = machineRevision;
                    m_revision++;
                }

                return m_revision;
            }
        }

        /// <inheritdoc/>
        public bool TryExtent(int screen, out int width, out int height) {
            (width, height) = ((screens.RowOf(screen: screen) is { Source: WorldScreenSource.Machine machine })
                ? ExtentOf(output: binder.MachinesOf(world: screens.World)?.VideoOutput(
                    instance: machine.Instance,
                    output: machine.Output
                ))
                : binder.FeedExtentOf(instance: screens.Mappings.InstanceOf(screen: screen)));

            return ((width > 0) && (height > 0));
        }
    }

    // Publishes every level's mappings for this frame at the extents their images now have.
    private void PublishNestedMappings() {
        foreach (var (screens, owner) in m_nestedOwners) {
            screens.Mappings.Publish(images: (owner.Images ??= new NestedImages(
                binder: this,
                screens: screens
            )));
        }
    }

    // Opens a nested session feed over the session the authority holds for a screen of a level's world, keeps it while the
    // authority holds that same session, and closes it, with every level beneath it, when the screen moves on.
    private sealed class NestedSessions(WorldScreenBinder binder) : IWorldNestedSessions<SessionFeed> {
        // The session the authority holds for a level's screen, when it holds one for this very source, or for a route of a
        // face that carries routes (ShowsRoute).
        private WorldObservedSession? Hosted(WorldNestedScreens<SessionFeed> screens, int screen, WorldScreenSource.Session source) => ((
            binder.m_nestedOwners.TryGetValue(
                key: screens,
                value: out var owner
            ) &&
            ((owner.Feed is null) || (owner.Feed.Observation is { Ended: false })) &&
            ((owner.Infinity?.Hosted is null) || (owner.Infinity.Hosted.Observation is { Ended: false })) &&
            (binder.Observations.Screen(
                owner: owner.Instance,
                screen: screen
            ) is { } hosted) &&
            ((hosted.Source == source) || ShowsRoute(definition: owner.Local(), index: screen, session: hosted.Source)) &&
            (hosted.Observation is { Ended: false }) &&
            (hosted.InstanceName is not null)
        )
            ? hosted
            : null);

        /// <inheritdoc/>
        public SessionFeed? Open(WorldNestedScreens<SessionFeed> screens, int screen, WorldScreenSource.Session source, string name) {
            if (Hosted(
                screen: screen,
                screens: screens,
                source: source
            ) is not { } hosted) {
                return null;
            }

            // A routed face observes the route the authority chose, which names the destination its window maps through.
            source = hosted.Source;

            var owner = binder.m_nestedOwners[screens];
            var feed = new SessionFeed(
                depth: (screens.Depth + 1),
                destination: source.Destination,
                effectiveCamera: source.CameraName,
                current: binder.Current,
                generationId: hosted.GenerationId,
                hosted: hosted,
                instanceName: hosted.InstanceName!,
                projection: source.Projection,
                registrationName: name,
                requestedCamera: source.CameraName,
                resolution: source.Resolution,
                screenIndex: screen
            ) {
                Viewer = owner.Viewer,
                Local = owner.Local,
                ParentFeed = owner.Feed,
                ParentInfinity = owner.Infinity,
                RootScene = owner.Scene,
                Row = LevelRowOf(
                    screen: screen,
                    screens: screens
                ),
            };

            if (binder.m_viewPipelines is not null) {
                binder.RegisterSessionView(feed: feed);
            }

            binder.m_feedsMoved = true;

            return feed;
        }
        /// <inheritdoc/>
        public bool Holds(SessionFeed child, WorldNestedScreens<SessionFeed> screens, int screen, WorldScreenSource.Session source) => ReferenceEquals(
            objA: child.Hosted.Token,
            objB: Hosted(
                screen: screen,
                screens: screens,
                source: source
            )?.Token
        );
        /// <inheritdoc/>
        public void Close(SessionFeed child) {
            binder.ReleaseSession(
                feed: child,
                index: child.ScreenIndex,
                reason: null
            );
        }
    }

    private readonly Dictionary<string, WorldNestedScreens<SessionFeed>> m_cameraLevels = new(comparer: StringComparer.Ordinal);
    private bool m_cameraLevelsMoved = true;

    // The level whose screens show this camera. A stable frame performs no scans of the held worlds or cameras.
    private WorldNestedScreens<SessionFeed>? NestedCameraLevel(string name) {
        EnsureFeeds();
        if (m_cameraLevelsMoved) { RebuildCameraLevels(); }
        return m_cameraLevels.GetValueOrDefault(key: name);
    }
    private void RebuildCameraLevels() {
        m_cameraLevels.Clear();
        // Earlier levels win name collisions: infinity layers, routed worlds, then feeds.
        foreach (var entry in InfinityEntries()) {
            if (entry.Screens is { } level) { AddCameraLevel(level: level); }
        }
        foreach (var level in m_routedScreens.Values) { AddCameraLevel(level: level); }
        foreach (var feed in m_feeds) {
            if (feed.Nested is { } level) { AddCameraLevel(level: level); }
        }
        m_cameraLevelsMoved = false;
    }
    private void AddCameraLevel(WorldNestedScreens<SessionFeed> level) {
        var cameras = level.Cameras;

        for (var index = 0; (index < cameras.Count); index++) {
            _ = m_cameraLevels.TryAdd(key: cameras[index].Name, value: level);
        }
    }
}
