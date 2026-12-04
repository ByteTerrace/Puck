using Puck.Abstractions;
using Puck.SdfVm;
using Puck.World.Client;

namespace Puck.World;

// The worlds seats are presented in elsewhere (WorldContinuum.PresentedElsewhere): a view of the boot frame whose seat is
// presented in another world renders the scene of that world (WorldRoutedScene) instead, from a residency of its own that
// every seat presented there shares, and every window attached to that world (TryResolveWindowView). The presenter
// latches which views route where in its Dress, which the package starts before any instance resolves, so a frame's views
// and its residencies agree. A routed residency films the boot frame
// before it captures its own, so the cameras it frames with are this frame's.
public sealed partial class WorldScreenBinder {
    // Each routed scene's residency, and the scenes gone from the presenter's table, released after Dress.
    private readonly Dictionary<WorldRoutedScene, SdfWorldResidency> m_routedResidencies = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<WorldRoutedScene> m_retiredRoutedScenes = [];
    // The residencies made and released for each endpoint's scene, by the endpoint's identity: its counters row.
    private readonly Dictionary<string, (long Created, long Released)> m_routedResidencyCounts = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets or sets the presenter whose views route a seat presented elsewhere into its world's scene;
    /// <see langword="null"/> in a presentation with no render graph.</summary>
    public WorldFramePresenter? Presenter {
        get => m_presenter;
        set {
            if (m_presenter is not null) { m_presenter.FitSkyViews = null; }
            m_presenter = value;
            if (value is not null) { value.FitSkyViews = FitBootSky; }
        }
    }

    private WorldFramePresenter? m_presenter;

    /// <summary>Gets or sets the capture armed for a seat's crossing, which each presented frame asks whether the seat
    /// has crossed on it; <see langword="null"/> in a presentation with no render graph.</summary>
    public WorldCrossingCapture? CrossingCapture { get; set; }

    /// <summary>Returns the view a world view instance renders when its seat is presented elsewhere: the view's index in
    /// the residency of the scene of the world the seat is presented in, created the first time a view resolves to
    /// it.</summary>
    /// <param name="name">The instance's name.</param>
    /// <param name="view">The view, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the instance's view is presented in another world and the views are
    /// configured.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public bool TryResolveRoutedView(string name, out SdfWorldView view) {
        ArgumentNullException.ThrowIfNull(argument: name);

        view = default;

        if (
            (m_viewPipelines is null) ||
            (ViewHost is not { } host) ||
            (Presenter is not { } presenter) ||
            !presenter.TryRoutedView(
                index: out var index,
                scene: out var scene,
                view: (WorldViewNames.ViewOf(instance: name) ?? 0)
            )
        ) {
            return false;
        }

        view = new SdfWorldView(
            Residency: RoutedResidencyOf(
                host: host,
                scene: scene
            ),
            View: index
        );

        return true;
    }
    /// <summary>Returns the view a window onto an endpoint's world renders (<see cref="WorldFramePresenter.AttachWindow"/>):
    /// the window's index in the residency of its scene, the one every seat presented in that world renders from,
    /// created the first time a view resolves to it. Until the presenter's latch includes the window, it renders the
    /// scene's first view, as a camera view does before its first dress, and follows its own index in place from the
    /// next frame.</summary>
    /// <param name="window">The window.</param>
    /// <param name="view">The view, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the presenter presents the window's scene and the views are configured.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is <see langword="null"/>.</exception>
    public bool TryResolveWindowView(WorldRoutedWindow window, out SdfWorldView view) {
        ArgumentNullException.ThrowIfNull(argument: window);

        view = default;

        if (
            (m_viewPipelines is null) ||
            (ViewHost is not { } host) ||
            (Presenter is not { } presenter) ||
            !presenter.Presents(scene: window.Scene)
        ) {
            return false;
        }

        view = new SdfWorldView(
            Residency: RoutedResidencyOf(
                host: host,
                scene: window.Scene
            ),
            View: Math.Max(
                val1: 0,
                val2: window.Index
            )
        );

        return true;
    }

    // A scene's residency, created the first time a view resolves to it.
    private SdfWorldResidency RoutedResidencyOf(SdfWorldResidency host, WorldRoutedScene scene) {
        if (!m_routedResidencies.TryGetValue(
            key: scene,
            value: out var residency
        )) {
            residency = CreateRoutedResidency(
                host: host,
                scene: scene
            );
            m_routedResidencies.Add(
                key: scene,
                value: residency
            );
        }

        return residency;
    }
    // A routed scene's residency: built like the world's own, with the full quality its frame carries,
    // and its work counted under the scene's name in world.counters. Its instances are sized to the world's own (the count
    // a view's scratch is sized by), so the view the seat renders through follows it in place at the crossing, with no
    // frame held, whenever the scene fits; a scene that needs more grows its tables, and the view rebuilds against it.
    // Its tables build in the frame that creates it, from the pipelines the world's own residency already holds.
    private SdfWorldResidency CreateRoutedResidency(SdfWorldResidency host, WorldRoutedScene scene) {
        var source = scene.FrameSource;
        var name = RoutedViewName(scene: scene);
        var residency = new SdfWorldResidency(
            capturePackingDomain: scene.Mirror,
            dynamicTransformCapacity: Math.Max(
                val1: source.DynamicTransformCapacity,
                val2: m_viewDynamicTransformCapacity
            ),
            film: context => {
                if (host.HostFrame(context: in context) is null) {
                    return false;
                }

                FitRoutedWindows(scene: scene);
                // The composition's packers can follow this mirror on a worker. Publish the state they read here.
                scene.Follow();

                return true;
            },
            frameSource: source,
            height: ((uint)m_viewDisplayHeight),
            instanceCapacity: ((int)host.CapacityRevision),
            kernels: ViewKernels(),
            name: name,
            meshLibrary: MeshLibrary,
            pipelines: m_viewPipelines!,
            programWordCapacity: Math.Max(
                val1: source.ProgramWordCapacity,
                val2: m_viewProgramWordCapacity
            ),
            screenSources: new RoutedScreenSources(
                binder: this,
                scene: scene
            ),
            width: ((uint)m_viewDisplayWidth)
        );

        var identity = scene.Name;

        // The sight judges a routed scene from its first frame, as it judges the world's own: one no rendering view sees or
        // is led to (Want) parks on the pressed wait rather than staying resident because a reader binds its image, so a
        // scene no view demands bakes nothing past its arrival.
        residency.JudgeBySight();
        scene.Film = views => FilmScene(
            scene: scene,
            views: views
        );
        scene.FitSkyViews = (views, sky, width, height) => FitRoutedSky(height: height, scene: scene, sky: sky, views: views, width: width);
        CountRoutedResidency(
            created: 1,
            identity: identity,
            released: 0
        );
        RegisterViewWork(
            lifetime: new WorldRoutedResidencyCounts(
                lifetime: residency.WorkLifetime,
                residencies: () => m_routedResidencyCounts.GetValueOrDefault(key: identity),
                tables: () => residency.TableBytes
            ),
            name: name,
            transforms: source.MovedTransforms,
            work: residency.Work
        );
        EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: ((scene.Endpoint is null) ? $"[world.view: '{scene.Name}' renders '{scene.Authority}' for every session screen its authority proved is handed that scene]" : $"[world.view: '{scene.Name}' is shown here; its seats and windows render that world's scene]"));

        return residency;
    }
    // Releases the residency of every scene no seat is presented in and no window is attached to any longer: its views
    // have left the render graph's resolves, whose passes give back their holds once the device has finished with them.
    private void ReconcileRoutedResidencies() {
        if (Presenter is not { } presenter) {
            return;
        }

        foreach (var scene in m_routedResidencies.Keys) {
            if (!presenter.Presents(scene: scene)) {
                m_retiredRoutedScenes.Add(item: scene);
            }
        }
        foreach (var scene in m_retiredRoutedScenes) {
            if (m_routedResidencies.Remove(
                key: scene,
                value: out var residency
            )) {
                UnregisterViewWork(name: RoutedViewName(scene: scene));
                residency.Dispose();
                CountRoutedResidency(
                    created: 0,
                    identity: scene.Name,
                    released: 1
                );
            }
        }

        m_retiredRoutedScenes.Clear();
    }
    private void ReleaseRoutedResidencies() {
        foreach (var (scene, residency) in m_routedResidencies) {
            residency.Dispose();
            CountRoutedResidency(
                created: 0,
                identity: scene.Name,
                released: 1
            );
        }

        m_routedResidencies.Clear();
    }
    private static string RoutedViewName(WorldRoutedScene scene) => $"routed${scene.Name}";
    // Counts residencies made or released for an endpoint's scene.
    private void CountRoutedResidency(string identity, long created, long released) {
        var (made, gone) = m_routedResidencyCounts.GetValueOrDefault(key: identity);

        m_routedResidencyCounts[identity] = ((made + created), (gone + released));
    }
}
