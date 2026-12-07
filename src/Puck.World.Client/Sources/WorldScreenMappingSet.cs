using System.Diagnostics.CodeAnalysis;
using Puck.Commands;
using Puck.Hosting;

namespace Puck.World.Client;

/// <summary>What a screen shows at run time, as <see cref="WorldScreenMappingSet"/> reads it: the extent of an image only
/// the running producer knows.</summary>
public interface IWorldScreenImages {
    /// <summary>Gets a revision that moves whenever any screen image's extent may have changed, or
    /// <see langword="null"/> when the caller tracks no revision and dynamic rows are polled on every publish.</summary>
    long? ExtentRevision => null;

    /// <summary>Finds the extent of the image a producer, machine or probe source shows on a screen.</summary>
    /// <param name="screen">The screen's index.</param>
    /// <param name="width">The image's width, in pixels, when this returns <see langword="true"/>.</param>
    /// <param name="height">The image's height, in pixels, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the image's extent is known and positive.</returns>
    bool TryExtent(int screen, out int width, out int height);
}
/// <summary>
/// The mapping every screen publishes (<see cref="WorldScreenMappings.Of"/>)
/// for the source it shows — its row's, or the source a live presentation verb bound over the row — named by the handle
/// of the instance that source is: a producer, machine or probe source by its source instance
/// (<see cref="WorldSourceInstances"/>, <c>source$&lt;producer&gt;$&lt;digest&gt;</c>), a view by its camera's
/// registration (<see cref="WorldSeatAnchors.RegistrationName"/>) and a session by its screen's session view
/// (<see cref="WorldViewNames.Session"/>). A view's and a session's extent is document data; a source instance's is the
/// running image's (<see cref="IWorldScreenImages.TryExtent"/>). A screen showing nothing, text, or an image of unknown
/// extent publishes no mapping, and <see cref="Describe"/> says why.
/// <para><see cref="Reconcile"/> runs when the rows, the live binds or the cameras change and allocates;
/// <see cref="Publish"/> runs every frame and, while every row's handle and extent hold, publishes the mappings it
/// published before without allocating.</para>
/// </summary>
public sealed class WorldScreenMappingSet {
    private const string NoExtent = "the image's extent is not known yet";
    private const string NoImage = "no image source";
    private const string Unpublished = "not published";

    private readonly List<SourceMapping> m_published = [];
    private Row[] m_rows = [];
    // Rows whose extent comes from IWorldScreenImages (producer, machine, probe): fixed-extent rows (view, session)
    // and handle-less rows never change after the first publish following a Reconcile.
    private Row[] m_dynamicRows = [];

    private bool m_publishedOnce;
    private bool m_hasUnresolvedDynamic;
    private IWorldScreenImages? m_publishedImages;
    private long m_publishedRevision;
    // The source instances the rows show, before the routed worlds' are joined to them (Sources), and those routed
    // worlds' instances as ReconcileRouted last set them.
    private WorldSourceInstances m_rowSources;

    // Whether each row's session shows its fallback colour (WorldPortalFallback) in place of its view, by position.
    private bool[] m_fallsBack = [];
    private IReadOnlyList<RenderGraphInstance> m_routedSources = [];
    private IReadOnlyList<RenderGraphInstance> m_frameSources = [];

    /// <summary>Initializes a new instance of the <see cref="WorldScreenMappingSet"/> class for one world's screens.</summary>
    /// <param name="world">The name of the world instance the screens stand in, whose own hosts run the machines and
    /// probes they show (<see cref="WorldSourceInstances.Of"/>).</param>
    /// <exception cref="ArgumentException"><paramref name="world"/> is empty.</exception>
    public WorldScreenMappingSet(string world) {
        ArgumentException.ThrowIfNullOrEmpty(argument: world);

        World = world;
        m_rowSources = WorldSourceInstances.Of(
            shown: [],
            world: world
        );
        Sources = m_rowSources;
    }

    /// <summary>Gets the name of the world instance the screens stand in.</summary>
    public string World { get; }
    /// <summary>Gets the mapping of every screen that publishes one, in row order, as <see cref="Publish"/> last
    /// published them. The set rewrites the list in place.</summary>
    public IReadOnlyList<SourceMapping> Mappings => m_published;

    /// <summary>Gets the screen rows the set last reconciled, in order.</summary>
    public IReadOnlyList<WorldScreen> Screens { get; private set; } = [];

    /// <summary>Gets the source instances the screens show, then those the screens of the worlds seats are presented in
    /// show (<see cref="ReconcileRouted"/>) and those HUD frames show (<see cref="ReconcileFrames"/>), a new value on
    /// every <see cref="Reconcile"/> and whenever the routed worlds' or the frames' change: the render graph runs them,
    /// every view of a world the display shows reads them, each screen showing one samples its image, and the overlay
    /// reads the frames'.</summary>
    public WorldSourceInstances Sources { get; private set; }

    /// <summary>Gets the view instances the world renders beside its own, a new value whenever
    /// <see cref="ReconcileViews"/> replaces them: the render graph runs them, and each screen showing one samples its
    /// image.</summary>
    public WorldViewInstances Views { get; private set; } = WorldViewInstances.Empty;

    private const string AwaitsSession = "the session awaits its authority";

    // The row a screen's source names: its handle and document extent, or why it names none.
    private static Row RowOf(WorldScreen screen, int position, WorldSourceInstances sources, IReadOnlyList<WorldCamera> cameras, Func<WorldCamera, string> cameraView, Func<int, string?> sessionView, bool fallsBack) {
        switch (screen.Source) {
            case WorldScreenSource.View view:
                foreach (var camera in cameras) {
                    if (string.Equals(
                        a: camera.Name,
                        b: view.CameraName,
                        comparisonType: StringComparison.Ordinal
                    )) {
                        return new Row(
                            extent: (((int)camera.RenderWidth), ((int)camera.RenderHeight)),
                            handle: SourceHandle.Instance(name: cameraView(arg: camera)),
                            refusal: null,
                            screen: screen
                        );
                    }
                }

                return new Row(
                    extent: null,
                    handle: null,
                    refusal: $"camera '{view.CameraName}' not declared",
                    screen: screen
                );
            case WorldScreenSource.Session session when fallsBack:
                // The fallback colour's source instance, drawn as the session would be, so a face draws alike whatever
                // level shows it and whatever kept its view from it.
                return new Row(
                    extent: ((session.Resolution is { } fallbackResolution)
                        ? (fallbackResolution.Width, fallbackResolution.Height)
                        : (WorldViewInstances.DefaultSessionWidth, WorldViewInstances.DefaultSessionHeight)),
                    handle: sources.HandleOf(screen: position),
                    refusal: null,
                    screen: screen
                );
            case WorldScreenSource.Session session:
                var shownView = sessionView(arg: screen.Index);

                return new Row(
                    extent: ((session.Resolution is { } resolution)
                        ? (resolution.Width, resolution.Height)
                        : (WorldViewInstances.DefaultSessionWidth, WorldViewInstances.DefaultSessionHeight)),
                    handle: ((shownView is null)
                        ? null
                        : SourceHandle.Instance(name: shownView)),
                    refusal: ((shownView is null)
                        ? AwaitsSession
                        : null),
                    screen: screen
                );
            default:
                var handle = sources.HandleOf(screen: position);

                return new Row(
                    extent: null,
                    handle: handle,
                    refusal: ((handle is null)
                        ? NoImage
                        : null),
                    screen: screen
                );
        }
    }

    /// <summary>Describes a screen's mapping on one line: <see cref="SourceMapping.Describe"/> of the mapping it
    /// publishes, or <c>none (&lt;reason&gt;)</c>.</summary>
    /// <param name="screen">The screen's index.</param>
    /// <returns>The description, or <see langword="null"/> when no reconciled row has that index.</returns>
    public string? Describe(int screen) {
        foreach (var row in m_rows) {
            if (row.Screen.Index == screen) {
                return ((row.Mapping is { } mapping)
                    ? mapping.Describe()
                    : $"none ({row.Refusal})");
            }
        }

        return null;
    }
    /// <summary>Publishes every row's mapping for this frame, reading the running images' extents. A row whose handle
    /// and extent hold keeps the mapping it published before.</summary>
    /// <param name="images">What each screen shows at run time.</param>
    /// <exception cref="ArgumentNullException"><paramref name="images"/> is <see langword="null"/>.</exception>
    public void Publish(IWorldScreenImages images) {
        ArgumentNullException.ThrowIfNull(argument: images);

        var revision = images.ExtentRevision;

        if (m_publishedOnce) {
            if (m_dynamicRows.Length == 0) {
                return;
            }
            if (
                !m_hasUnresolvedDynamic &&
                revision.HasValue &&
                ReferenceEquals(objA: m_publishedImages, objB: images) &&
                (revision.Value == m_publishedRevision)
            ) {
                return;
            }

            var changed = false;
            var unresolved = false;

            for (var index = 0; (index < m_dynamicRows.Length); index++) {
                var row = m_dynamicRows[index];

                if (row.Publish(images: images)) {
                    changed = true;
                }
                if (row.Mapping is null) {
                    unresolved = true;
                }
            }

            m_hasUnresolvedDynamic = unresolved;
            m_publishedImages = images;
            m_publishedRevision = revision.GetValueOrDefault();

            if (!changed) {
                return;
            }

            RebuildPublished();

            return;
        }

        var initialUnresolved = false;

        m_published.Clear();
        for (var index = 0; (index < m_rows.Length); index++) {
            var row = m_rows[index];

            _ = row.Publish(images: images);
            if (row.Mapping is { } mapping) {
                m_published.Add(item: mapping);
            } else if (row.IsDynamic) {
                initialUnresolved = true;
            }
        }

        m_publishedOnce = true;
        m_hasUnresolvedDynamic = initialUnresolved;
        m_publishedImages = images;
        m_publishedRevision = revision.GetValueOrDefault();
    }

    private void RebuildPublished() {
        m_published.Clear();
        for (var index = 0; (index < m_rows.Length); index++) {
            if (m_rows[index].Mapping is { } mapping) {
                m_published.Add(item: mapping);
            }
        }
    }

    /// <summary>Reconciles the set with the sources the screens now show and the cameras they name: derives each screen's
    /// source instance and handle, and drops every mapping, which the next <see cref="Publish"/> rebuilds. A screen shows
    /// the source a live presentation verb bound over its row, or else its row's.</summary>
    /// <param name="screens">The screen rows, in order.</param>
    /// <param name="cameras">The cameras a view source names.</param>
    /// <param name="live">The source a live presentation verb shows over a row, by screen index, or
    /// <see langword="null"/> for none; the set reads it only while it reconciles.</param>
    /// <param name="sessionView">Names the view a session screen shows, by screen index, or answers
    /// <see langword="null"/> while it shows none; <see langword="null"/> names the boot world's
    /// (<see cref="WorldViewNames.Session"/>). The set reads it only while it reconciles.</param>
    /// <param name="sessionsPastDepth">Whether the screens' world is as many screens deep as the presentation nests, so
    /// every session screen shows its fallback colour's source instance (<see cref="WorldPortalFallback"/>) instead of a
    /// view.</param>
    /// <param name="fallbacks">The screens whose session shows nothing (its authority refused it), each of which shows
    /// its fallback colour's source instance too, as one past the depth does; <see langword="null"/> for none. The set
    /// reads it only while it reconciles.</param>
    /// <param name="cameraView">Names the view a camera a view screen names renders under, or <see langword="null"/>
    /// for the boot world's (<see cref="WorldSeatAnchors.RegistrationName"/> for seat 1). The set reads it only while it
    /// reconciles.</param>
    /// <exception cref="ArgumentNullException"><paramref name="screens"/> or <paramref name="cameras"/> is
    /// <see langword="null"/>.</exception>
    public void Reconcile(IReadOnlyList<WorldScreen> screens, IReadOnlyList<WorldCamera> cameras, IReadOnlyDictionary<int, WorldScreenSource>? live = null, Func<int, string?>? sessionView = null, bool sessionsPastDepth = false, Func<WorldCamera, string>? cameraView = null, IReadOnlySet<int>? fallbacks = null) {
        ArgumentNullException.ThrowIfNull(argument: screens);
        ArgumentNullException.ThrowIfNull(argument: cameras);

        var shown = new WorldScreen[screens.Count];

        for (var position = 0; (position < screens.Count); position++) {
            var screen = screens[position];

            shown[position] = (((live is not null) && live.TryGetValue(
                key: screen.Index,
                value: out var bound
            ))
                ? (screen with { Source = bound })
                : screen);
        }

        // The sampling plane can move without changing any producer. Preserve the source table (and
        // the graph keyed on it) while the effective sources at its ordered positions still stand.
        var fallsBack = new bool[shown.Length];

        for (var position = 0; (position < shown.Length); position++) {
            fallsBack[position] = (sessionsPastDepth || (fallbacks?.Contains(item: shown[position].Index) == true));
        }
        var sourcesChanged = (!fallsBack.AsSpan().SequenceEqual(other: m_fallsBack) || (shown.Length != m_rows.Length));

        for (var position = 0; (!sourcesChanged && (position < shown.Length)); position++) {
            sourcesChanged = !Equals(objA: m_rows[position].Screen.Source, objB: shown[position].Source);
        }
        var sources = (sourcesChanged ? WorldSourceInstances.Of(
            shown: [.. shown.Select(selector: (screen, position) => ((fallsBack[position] && (screen.Source is WorldScreenSource.Session session))
                ? WorldPortalFallback.SourceOf(session: session)
                : screen.Source))],
            world: World
        ) : m_rowSources);
        var rows = new Row[shown.Length];

        for (var position = 0; (position < shown.Length); position++) {
            rows[position] = RowOf(
                cameraView: (cameraView ?? (static camera => WorldSeatAnchors.RegistrationName(
                    camera: camera,
                    seat: 1
                ))),
                cameras: cameras,
                position: position,
                screen: shown[position],
                sessionView: (sessionView ?? (static screen => WorldViewNames.Session(screen: screen))),
                fallsBack: fallsBack[position],
                sources: sources
            );
        }

        var dynamicCount = 0;

        for (var position = 0; (position < rows.Length); position++) {
            if (rows[position].IsDynamic) {
                dynamicCount++;
            }
        }

        var dynamicRows = ((dynamicCount == 0) ? [] : new Row[dynamicCount]);
        var dynamicWrite = 0;

        for (var position = 0; (position < rows.Length); position++) {
            if (rows[position].IsDynamic) {
                dynamicRows[dynamicWrite++] = rows[position];
            }
        }

        m_rows = rows;
        m_dynamicRows = dynamicRows;
        m_publishedOnce = false;
        m_hasUnresolvedDynamic = false;
        m_publishedImages = null;
        m_publishedRevision = 0L;
        m_published.Clear();
        Screens = screens;
        if (sourcesChanged) {
            m_fallsBack = fallsBack;
            m_rowSources = sources;
            Sources = Joined();
        }
    }
    /// <summary>Joins the source instances the screens of the worlds seats are presented in show to <see cref="Sources"/>,
    /// which then changes only when an instance joins or leaves.</summary>
    /// <param name="sources">Those worlds' source instances.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sources"/> is <see langword="null"/>.</exception>
    public void ReconcileRouted(IReadOnlyList<RenderGraphInstance> sources) => Rejoin(held: ref m_routedSources, sources: sources);
    /// <summary>Joins the source instances HUD frames read to <see cref="Sources"/>, after the screens' and the routed
    /// worlds', as what the overlay reads (<see cref="WorldSourceInstances.Frames"/>); <see cref="Sources"/> then changes
    /// only when a frame's instance joins or leaves.</summary>
    /// <param name="frames">The HUD frames' source instances, in the order the HUD first named each.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> is <see langword="null"/>.</exception>
    public void ReconcileFrames(IReadOnlyList<RenderGraphInstance> frames) => Rejoin(held: ref m_frameSources, sources: frames);

    // Replaces one contribution to Sources and joins them again, unless it names the same instances it named.
    private void Rejoin(ref IReadOnlyList<RenderGraphInstance> held, IReadOnlyList<RenderGraphInstance> sources) {
        ArgumentNullException.ThrowIfNull(argument: sources);

        if (SameNames(
            left: sources,
            right: held
        )) {
            return;
        }

        held = sources;
        Sources = Joined();
    }
    // The screens' source instances, then the routed worlds' and the HUD frames' each lacks by name.
    private WorldSourceInstances Joined() => m_rowSources.Including(others: m_routedSources).WithFrames(frames: m_frameSources);

    /// <summary>Returns whether two instance lists name the same instances in the same order.</summary>
    /// <param name="left">One list.</param>
    /// <param name="right">The other.</param>
    /// <returns><see langword="true"/> when both name the same instances in order.</returns>
    public static bool SameNames(IReadOnlyList<RenderGraphInstance> left, IReadOnlyList<RenderGraphInstance> right) {
        ArgumentNullException.ThrowIfNull(argument: left);
        ArgumentNullException.ThrowIfNull(argument: right);

        if (left.Count != right.Count) {
            return false;
        }

        for (var index = 0; (index < left.Count); index++) {
            if (!string.Equals(
                a: left[index].Name,
                b: right[index].Name,
                comparisonType: StringComparison.Ordinal
            )) {
                return false;
            }
        }

        return true;
    }
    /// <summary>Replaces the view instances the world renders beside its own, which the render graph runs from its next
    /// reconciliation.</summary>
    /// <param name="views">The views.</param>
    /// <exception cref="ArgumentNullException"><paramref name="views"/> is <see langword="null"/>.</exception>
    public void ReconcileViews(WorldViewInstances views) {
        ArgumentNullException.ThrowIfNull(argument: views);

        Views = views;
    }
    /// <summary>Returns the name of the source instance a screen shows, without allocating.</summary>
    /// <param name="screen">The screen's index.</param>
    /// <returns>The instance's name, or <see langword="null"/> when no reconciled row has that index or its source is
    /// no source instance.</returns>
    public string? InstanceOf(int screen) {
        for (var position = 0; (position < m_rows.Length); position++) {
            if (m_rows[position].Screen.Index == screen) {
                return Sources.InstanceOf(screen: position);
            }
        }

        return null;
    }
    /// <summary>Finds the mapping a screen last published.</summary>
    /// <param name="screen">The screen's index.</param>
    /// <param name="mapping">The mapping when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the screen published a mapping.</returns>
    public bool TryGet(int screen, [NotNullWhen(returnValue: true)] out SourceMapping? mapping) {
        foreach (var row in m_rows) {
            if (
                (row.Screen.Index == screen) &&
                (row.Mapping is { } published)
            ) {
                mapping = published;

                return true;
            }
        }

        mapping = null;

        return false;
    }

    // One screen row: the handle its source names, the extent the document gives it (a view or a session), and the
    // mapping it last published.
    private sealed class Row(WorldScreen screen, SourceHandle? handle, (int Width, int Height)? extent, string? refusal) {
        private readonly (int Width, int Height)? m_extent = extent;
        private readonly SourceHandle? m_handle = handle;
        private readonly string? m_refusal = refusal;

        public bool IsDynamic => ((m_handle is not null) && (m_extent is null));
        public SourceMapping? Mapping { get; private set; }

        public string? Refusal { get; private set; } = (refusal ?? Unpublished);
        public WorldScreen Screen { get; } = screen;

        public bool Publish(IWorldScreenImages images) {
            if (m_handle is not { } handle) {
                var hadMapping = (Mapping is not null);

                Mapping = null;
                Refusal = m_refusal;

                return hadMapping;
            }
            var width = 0;
            var height = 0;

            if (m_extent is { } known) {
                (width, height) = known;
            } else if (!images.TryExtent(
                height: out height,
                screen: Screen.Index,
                width: out width
            )) {
                var hadMapping = (Mapping is not null);

                Mapping = null;
                Refusal = NoExtent;

                return hadMapping;
            }
            if (
                (Mapping is { } published) &&
                (published.SourceWidth == width) &&
                (published.SourceHeight == height)
            ) {
                return false;
            }

            var mapping = WorldScreenMappings.Of(
                screen: Screen,
                source: handle,
                sourceHeight: height,
                sourceWidth: width
            );

            if (mapping.TryValidate(refusal: out var invalid)) {
                Mapping = mapping;
                Refusal = null;

                return true;
            } else {
                var hadMapping = (Mapping is not null);

                Mapping = null;
                Refusal = invalid;

                return hadMapping;
            }
        }
    }
}
