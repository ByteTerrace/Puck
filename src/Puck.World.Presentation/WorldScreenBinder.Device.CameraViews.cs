using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Maths;
using Puck.SdfVm;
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
    public void FilmViews(DynamicTransform[] transforms, double worldSeconds, List<SdfViewSnapshot> views) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: views);

        m_viewTransforms = transforms;
        m_hostViewCount = views.Count;
        m_cameraViewIndices.Clear();
        m_hostLevels.Clear();

        foreach (var (name, registration) in m_cameraViews) {
            m_cameraViewIndices[name] = views.Count;
            var row = registration.Row;
            var pose = registration.Framer.Resolve(
                anchors: registration.Anchors,
                aspect: (((float)row.RenderWidth) / row.RenderHeight),
                camera: row,
                client: m_client,
                definition: m_client.Definition,
                domains: m_domains,
                facts: m_facts(),
                mirror: m_client.StateMirror,
                slot: PlayerRoster.SlotFromDisplay(number: registration.Seat),
                worldSeconds: worldSeconds
            );
            var camera = pose.Project(width: row.RenderWidth, height: row.RenderHeight);

            m_viewCameras[name] = camera;
            var resolution = ResolutionOf(name: name, width: row.RenderWidth, height: row.RenderHeight);

            views.Add(item: new SdfViewSnapshot(
                Camera: camera,
                Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
            ) {
                CutRevision = registration.CutRevision,
                Source = registration,
                Bloom = Settings?.ResolveBloom((BootDefinition()?.Render ?? WorldRenderDefaults.Absent), registration.Row.Rig.Bloom),
                BloomQuality = resolution.BloomQualityOr(own: (Settings?.BloomQualityOf(view: name) ?? Puck.Hosting.BloomQuality.Off)),
                Quality = resolution.Dress(quality: NestedQuality(views: views, name: name)),
                RenderScale = resolution.RenderScaleOr(own: 1f),
                ResolvedRenderScale = resolution.ResolvedRenderScaleOr(own: 0f),
                UpscaleSharpness = resolution.UpscaleSharpnessOr(own: 0f),
                DemandHeight = row.RenderHeight,
                DisplayHeight = resolution.DisplayHeight,
            });
            m_hostLevels.Add(item: null);

            if (Runtime?.NodeOf(instance: name) is { } node) {
                node.Export = registration.Export;
            }
        }

        FilmHomeViews(views: views);
    }
    // Films each read session of the boot world, at any depth, as a view of the world's own frame after its camera views
    // (SettleSessionRoutes), then the cameras of each level those sessions show: the world is resident once, however many
    // windows show it. Each view records the level whose screens it shows (ReadOf).
    private void FilmHomeViews(List<SdfViewSnapshot> views) {
        m_homeViewIndices.Clear();
        m_homeCameras.Clear();
        EnsureFeeds();

        var placed = views.Count;
        foreach (var feed in m_feeds) {
            // A filming camera can turn to a new glass before the previous graph
            // has a reader for it. Use the cameras just placed by this capture.
            if (!feed.Home || !feed.Registered || !Available(feed) ||
                (feed.ReadAt != m_frameSerial - 1 && Runtime?.HasReader(feed.RegistrationName) != true &&
                !VisibleToPlacedCamera(feed))) { continue; }

            var view = SharedViewOf(feed: feed);

            m_homeViewIndices[feed.RegistrationName] = views.Count;
            m_homeCameras[feed.RegistrationName] = view.Camera;
            m_hostLevels.Add(item: feed.Nested);
            views.Add(item: view);
        }

        m_nestedFilms.Begin(target: m_homeFilms);

        foreach (var feed in m_feeds) {
            if (!m_homeViewIndices.ContainsKey(feed.RegistrationName) || feed.Nested is not { } level) {
                continue;
            }

            var first = views.Count;

            // A camera the session's level shows films the World's residency for the session's disclosure too.
            FilmLevel(
                audience: feed.Audience,
                level: level,
                mirror: feed.Mirror,
                target: m_homeFilms,
                views: views
            );

            for (var index = first; (index < views.Count); index++) { m_hostLevels.Add(item: level); }
        }

        m_nestedFilms.End(target: m_homeFilms);

        bool VisibleToPlacedCamera(SessionFeed feed) {
            if (BootGlass(feed, out var glass) != WorldPortalGlass.Found || glass is null) { return false; }
            for (var i = 0; i < placed; i++) {
                var view = views[i];
                if (!view.Elsewhere && WorldPortalVisibility.Sees(view.Camera, glass)) { return true; }
            }
            return false;
        }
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
