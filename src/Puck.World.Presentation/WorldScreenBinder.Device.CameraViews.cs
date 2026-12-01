using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SdfVm.Views;
using Puck.SignedDistance;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // The quality a nested view renders at: the frame's first view's, or full quality in a frame with none, with what the
    // world's nested-view table gives up at the view's presented size added (WorldRenderSettings.NestedRestriction). It may
    // add restrictions to the world's quality but never lift one.
    private SdfViewQuality NestedQuality(List<SdfViewSnapshot> views, string name) {
        var restriction = (Settings?.NestedRestriction(view: name) ?? default);

        return ((views.Count > 0) ? views[0].Quality.Restrict(other: restriction) : restriction);
    }

    /// <inheritdoc/>
    /// <remarks>Each camera view is a view of the frame after the presentation's own, at the quality of its first view
    /// with what the world's nested-view table gives up at its presented size added
    /// (<see cref="WorldRenderSettings.NestedRestriction(string?)"/>). The view's instance renders it from the world's
    /// residency (<see cref="TryResolveView"/>), and the registration's export is set on its node.</remarks>
    public void FilmViews(DynamicTransform[] transforms, ulong authoritativeTick, float presentationSeconds, List<SdfViewSnapshot> views) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: views);

        m_viewTransforms = transforms;
        var clock = new SdfCameraClock(AuthoritativeTick: authoritativeTick, PresentationSeconds: presentationSeconds);
        m_hostViewCount = views.Count;
        m_cameraViewIndices.Clear();
        m_hostLevels.Clear();

        foreach (var (name, registration) in m_cameraViews) {
            m_cameraViewIndices[name] = views.Count;
            var row = registration.Row;
            var pose = registration.Framer.Resolve(
                anchors: registration.Anchors,
                camera: row,
                client: m_client,
                clock: in clock,
                definition: m_client.Definition,
                domains: m_domains,
                facts: m_facts(),
                mirror: m_client.StateMirror,
                slot: PlayerRoster.SlotFromDisplay(number: registration.Seat)
            );
            var camera = pose.Project(width: row.RenderWidth, height: row.RenderHeight);

            m_viewCameras[name] = camera;
            views.Add(item: new SdfViewSnapshot(
                Camera: camera,
                Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
            ) {
                CutRevision = registration.CutRevision,
                Source = registration,
                Bloom = Settings?.ResolveBloom((BootDefinition()?.Render ?? WorldRenderDefaults.Absent), registration.Row.Rig.Bloom),
                BloomQuality = (Settings?.BloomQualityOf(view: name) ?? Puck.Hosting.BloomQuality.Off),
                Quality = NestedQuality(views: views, name: name),
            });

            views[^1] = ResolveResolution(views[^1], name, registration.Row.RenderWidth, registration.Row.RenderHeight);
            m_hostLevels.Add(item: null);

            if (Runtime?.NodeOf(instance: name) is { } node) {
                node.Export = registration.Export;
            }
        }

        FilmHomeViews(views: views);
    }
    // Films every session of the boot world, at any depth, as a view of the world's own frame after its camera views
    // (SettleSessionRoutes), then the cameras of each level those sessions show: the world is resident once, however many
    // windows show it. Each view records the level whose screens it shows (ReadOf).
    private void FilmHomeViews(List<SdfViewSnapshot> views) {
        m_homeViewIndices.Clear();
        m_homeCameras.Clear();
        EnsureFeeds();

        foreach (var feed in m_feeds) {
            if (!(feed.Home && feed.Registered)) {
                continue;
            }

            var view = SharedViewOf(feed: feed);

            m_homeViewIndices[feed.RegistrationName] = views.Count;
            m_homeCameras[feed.RegistrationName] = view.Camera;
            m_hostLevels.Add(item: feed.Nested);
            views.Add(item: view);
        }

        m_nestedFilms.Begin(target: m_homeFilms);

        foreach (var feed in m_feeds) {
            if (!(feed.Home && feed.Registered) || (feed.Nested is not { } level)) {
                continue;
            }

            var first = views.Count;

            FilmLevel(
                level: level,
                mirror: feed.Mirror,
                target: m_homeFilms,
                views: views
            );

            for (var index = first; (index < views.Count); index++) {
                // A camera the session's level shows films the World's residency for the session's disclosure too.
                views[index] = (views[index] with { Audience = feed.Audience });
                m_hostLevels.Add(item: level);
            }
        }

        m_nestedFilms.End(target: m_homeFilms);
    }
    // The camera a session the presentation routed rendered its last frame from: a session of the boot world's, filmed
    // into the world's frame, or the routed window's.
    private bool TryPresentedSessionCamera(SessionFeed feed, string view, out CameraSnapshot camera) => (feed.Home
        ? m_homeCameras.TryGetValue(
            key: view,
            value: out camera
        )
        : RoutedWindowOf(feed: feed)!.Scene.TryCamera(
            camera: out camera,
            view: RoutedWindowOf(feed: feed)!.Index
        ));
    // The surface a pick through a session the presentation routed lands on: the boot world's own, through the camera it
    // filmed the session with, or the routed window's.
    private bool TryPresentedSessionSurface(SessionFeed feed, string view, SourceRay ray, out FixedVector3 point) {
        if (
            feed.Home &&
            m_homeCameras.TryGetValue(
                key: view,
                value: out var camera
            ) &&
            (Presenter is { } presenter)
        ) {
            return presenter.TrySurface(
                from: camera.Position,
                point: out point,
                ray: ray
            );
        }
        if (RoutedWindowOf(feed: feed) is { } window) {
            return window.Scene.TrySurface(
                point: out point,
                ray: ray,
                view: window.Index
            );
        }
        if (feed.Emitter is { } session) {
            return session.TrySurface(
                point: out point,
                ray: ray
            );
        }

        point = default;

        return false;
    }
}
