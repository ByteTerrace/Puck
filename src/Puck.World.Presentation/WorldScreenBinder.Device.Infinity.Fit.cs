using System.Runtime.CompilerServices;
using Puck.Abstractions.Presentation;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    [SideTable(reason: "live view bindings bounded by the lifetime of their presenter or routed scene")]
    private readonly ConditionalWeakTable<object, SharedInfinityScreens> m_infinityScreenMaps = new();

    // Recording reads an immutable map. Later sky fits can change their own window lists while a view is recording.
    private sealed class SharedInfinityScreens {
        private (int View, WorldNestedScreens<SessionFeed> Screens)[] m_published = [];
        private readonly List<(int View, WorldNestedScreens<SessionFeed> Screens)> m_building = [];

        public void Begin() => m_building.Clear();
        public void Add(int view, WorldNestedScreens<SessionFeed> screens) => m_building.Add((view, screens));
        public void Publish() {
            if (!m_building.SequenceEqual(m_published)) { Volatile.Write(ref m_published, m_building.ToArray()); }
        }
        public WorldNestedScreens<SessionFeed>? Read(int view) {
            foreach (var entry in Volatile.Read(ref m_published)) {
                if (entry.View == view) { return entry.Screens; }
            }
            return null;
        }
    }

    private static QualityTier InfinityTier(SdfSky sky) => sky.Quality switch {
        SdfSkyTier.High => QualityTier.High,
        SdfSkyTier.Medium => QualityTier.Medium,
        _ => QualityTier.Low,
    };
    private void FitBootSky(List<SdfViewSnapshot> views, SdfSky sky, uint width, uint height) {
        if ((Presenter is not { } presenter)
            || (Observations.BootEndpoint is not { } endpoint)) { return; }
        BeginInfinityConsumers(target: presenter);
        var root = InfinityRootOf(endpoint.Mirror, WorldDefinitionLoader.BootInstanceName, 0, WorldViewGraphs.WorldInstance);

        for (var index = 0; (index < Math.Min(val1: m_hostViewCount, val2: views.Count)); index++) {
            if (presenter.TryRoutedView(index: out _, scene: out _, view: index)) { continue; }
            FitInfinity(root, null, ((index == 0) ? WorldViewGraphs.WorldInstance : WorldViewNames.World(view: (index + 1))), presenter, views, index, sky,
                ((uint)Math.Max(val1: 1, val2: (width * views[index].Region.Width))), ((uint)Math.Max(val1: 1, val2: (height * views[index].Region.Height))));
        }
        foreach (var (name, index) in m_cameraViewIndices) {
            if ((((uint)index) >= ((uint)views.Count)) || !m_cameraViews.TryGetValue(key: name, value: out var camera)) { continue; }
            FitInfinity(root, null, name, presenter, views, index, sky, camera.Row.RenderWidth, camera.Row.RenderHeight);
        }
        // The home films' end below rebuilds the outputs and reconciles the views once for both ends.
        EndInfinityConsumers(target: presenter, publish: false);
        // The boot world's sessions filmed into its own frame, and the cameras of the levels they show.
        BeginInfinityConsumers(target: m_homeFilms);
        foreach (var feed in m_feeds) {
            if (!feed.Home || !m_homeViewIndices.TryGetValue(key: feed.RegistrationName, value: out var index) || (((uint)index) >= ((uint)views.Count))) { continue; }
            FitFeedSky(feed, m_homeFilms, views, index, sky);
        }
        EndInfinityConsumers(target: m_homeFilms);
        var screens = m_infinityScreenMaps.GetValue(presenter, static _ => new());
        screens.Begin();
        foreach (var entry in InfinityEntries()) {
            if (!ReferenceEquals(entry.Endpoint, endpoint)) { continue; }
            entry.HostIndices.Clear();
            foreach (var index in entry.Indices.Values) {
                entry.HostIndices[index] = views.Count;
                if (entry.Screens is { } level) { screens.Add(view: views.Count, screens: level); }
                views.Add(entry.Views[index]);
            }
            FilmSharedInfinity(entry, views, sky, screens);
        }
        screens.Publish();
    }
    private void FitSessionSky(SessionFeed feed, List<SdfViewSnapshot> views, SdfSky sky, uint width, uint height) {
        BeginInfinityConsumers(target: feed);
        var root = InfinityRootOf(feed.Mirror, feed.InstanceName, feed.Depth, feed.RegistrationName);

        if (views.Count != 0) { FitInfinity(root, null, feed.RegistrationName, feed, views, 0, sky, width, height); }
        FitNestedCameraSkies(feed.Nested, root, null, feed, views, sky);
        EndInfinityConsumers(target: feed);
    }
    private void FitRoutedSky(WorldRoutedScene scene, List<SdfViewSnapshot> views, SdfSky sky, uint width, uint height) {
        BeginInfinityConsumers(target: scene);
        var root = InfinityRootOf(scene.Mirror, scene.Authority, 0, name: null, routed: scene);

        if (Presenter is { } presenter) {
            for (var index = 0; (index < m_hostViewCount); index++) {
                if (presenter.TryRoutedView(index: out var destination, scene: out var routed, view: index)
                    && ReferenceEquals(objA: routed, objB: scene) && (((uint)destination) < ((uint)views.Count))) {
                    var view = views[destination];

                    FitInfinity(root, null, ((index == 0) ? WorldViewGraphs.WorldInstance : WorldViewNames.World(view: (index + 1))), scene, views, destination, sky,
                        ((uint)Math.Max(val1: 1, val2: (width * view.Region.Width))), ((uint)Math.Max(val1: 1, val2: (height * view.Region.Height))));
                }
            }
        }
        foreach (var feed in m_feeds) {
            if ((feed.Route.Window is not { } window) || !ReferenceEquals(objA: window.Scene, objB: scene)
                || (((uint)window.Index) >= ((uint)views.Count))) { continue; }
            FitFeedSky(feed, scene, views, window.Index, sky);
        }
        FitNestedCameraSkies(m_routedScreens.GetValueOrDefault(key: scene), root, null, scene, views, sky);
        var screens = m_infinityScreenMaps.GetValue(scene, static _ => new());
        screens.Begin();
        foreach (var entry in InfinityEntries()) {
            if (entry.Endpoint is not null && ReferenceEquals(entry.Endpoint, scene.Endpoint) && entry.Windows.Count != 0) {
                if (entry.Screens is { } level) {
                    foreach (var window in entry.Windows.Values) {
                        if (window.Index >= 0) { screens.Add(view: window.Index, screens: level); }
                    }
                }
                FilmSharedInfinity(entry, views, sky, screens);
            }
        }
        screens.Publish();
        EndInfinityConsumers(target: scene);
    }
    private void FitFeedSky(SessionFeed feed, object target, List<SdfViewSnapshot> views, int index, SdfSky sky) {
        var root = InfinityRootOf(feed.Mirror, feed.InstanceName, feed.Depth, feed.RegistrationName);

        FitInfinity(root, null, feed.RegistrationName, target, views, index, sky,
            ((uint)(feed.Resolution?.Width ?? WorldViewInstances.DefaultSessionWidth)),
            ((uint)(feed.Resolution?.Height ?? WorldViewInstances.DefaultSessionHeight)));
        FitNestedCameraSkies(feed.Nested, root, null, target, views, sky);
    }
    private void FilmInfinity(InfinityEntry entry, List<SdfViewSnapshot> views, SdfSky sky, uint width, uint height) {
        entry.Tier = InfinityTier(sky: sky);
        // The entry's consumer indices precede the camera screens. Their child fits share this plan's existing scenes.
        foreach (var root in entry.Roots) {
            foreach (var consumer in root.Consumers.Values) {
                if (!entry.Indices.TryGetValue(key: consumer, value: out var index) || (((uint)index) >= ((uint)views.Count))) { continue; }
                UpdateInfinityFit(root, consumer);
                var camera = views[index].Camera;

                views[index] = views[index] with {
                    SkyViews = consumer.Fit.BindingsOf(entry.Planned.Name, camera,
                    ((uint)Math.Max(val1: 1, val2: width)), ((uint)Math.Max(val1: 1, val2: height)), entry.Tier),
                };
            }
        }
        BeginInfinityConsumers(target: entry);
        m_nestedFilms.Begin(target: entry);
        if (entry.Screens is { } level) {
            FilmLevel(level: level, mirror: entry.Mirror, target: entry, views: views);
            FitNestedCameraSkies(level, entry.Root, entry.Planned.Name, entry, views, sky);
        }
        m_nestedFilms.End(target: entry);
        EndInfinityConsumers(target: entry);
    }
    private void FitNestedCameraSkies(WorldNestedScreens<SessionFeed>? level, InfinityRoot root, string? parent,
        object target, List<SdfViewSnapshot> views, SdfSky sky) {
        if (level is null) { return; }
        foreach (var camera in level.Cameras) {
            if (!m_nestedFilms.TryGet(camera.Name, out var film) || !ReferenceEquals(objA: film.Target, objB: target)
                || (((uint)film.Index) >= ((uint)views.Count))) { continue; }
            FitInfinity(root, parent, camera.Name, target, views, film.Index, sky, camera.Camera.RenderWidth, camera.Camera.RenderHeight);
        }
    }
    private void FitInfinity(InfinityRoot root, string? parent, string name, object target, List<SdfViewSnapshot> views,
        int index, SdfSky sky, uint width, uint height) {
        if (!root.Consumers.TryGetValue(key: name, value: out var consumer) || (consumer.Parent != parent)) {
            root.Consumers[name] = consumer = new InfinityConsumer(name, parent, target, root.PlanOf(parent: parent));
        }
        consumer.Target = target;
        consumer.Seen = true;
        consumer.FittedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        consumer.Viewer = views[index];
        consumer.Width = width;
        consumer.Height = height;
        consumer.Tier = InfinityTier(sky: sky);
        UpdateInfinityFit(consumer: consumer, root: root);
        views[index] = views[index] with { SkyViews = consumer.Fit.BindingsOf(null, views[index].Camera, width, height, consumer.Tier) };
    }
    private void UpdateInfinityFit(InfinityRoot root, InfinityConsumer consumer) {
        var fit = consumer.Fit;

        if ((Runtime?.NodeOf(instance: fit.Consumer) is { } node) && node.TryReadCompleted(sample: consumer.Sample)) { fit.Report(parent: null, sample: consumer.Sample); }
        var plannedViews = fit.Plan.Views;

        for (var planned = 0; (planned < plannedViews.Count); planned++) {
            var view = plannedViews[planned];

            if ((Runtime?.NodeOf(instance: fit.ProducerOf(name: view.Name)) is { } child) && child.TryReadCompleted(sample: consumer.Sample)) {
                fit.Report(parent: view.Name, sample: consumer.Sample);
            }
        }
        consumer.Views.Begin();
        fit.Update(consumer.Viewer.Camera, consumer.Width, consumer.Height, consumer.Tier, consumer.Views,
            available: root.Available,
            readsOf: root.ReadsOf,
            tierOf: (consumer.TierOf ??= TierOf(consumer: consumer, root: root)));
        _ = consumer.Views.TryPublish(instances: out _);
        foreach (var view in consumer.Views.Instances.Views) {
            var planned = (PlannedOf(fit: fit, view: view.Name) ?? throw new InvalidOperationException(message: $"No planned layer renders through '{view.Name}'."));
            var entry = root.Entries[planned.Name];
            var frame = fit.FrameOf(name: planned.Name);

            if (!entry.Indices.TryGetValue(key: consumer, value: out var index)) {
                index = 0;
                while (entry.Indices.ContainsValue(value: index)) { index++; }
                entry.Indices.Add(key: consumer, value: index);
                if (index == entry.Views.Count) { entry.Views.Add(item: default); }
            }
            var extent = view.OutputExtent!.Value;

            var snapshot = new SdfViewSnapshot(Camera: (frame.Visible ? frame.Camera : consumer.Viewer.Camera), Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)) {
                Quality = WorldInfinityViewScene.QualityOf(levers: planned.Spec.Levers) with { GeometryOnly = planned.Spec.Covers },
                FarDistance = planned.Spec.FarDistance,
                DemandHeight = extent.Height,
                DisplayHeight = frame.Visible ? extent.Height : 0f,
                Source = consumer,
                // The sky shows another world's luminance at infinity, which the consumer's own view exposes.
                Unexposed = true,
                SkyViews = fit.BindingsOf(planned.Name, frame.Camera, ((uint)extent.Width), ((uint)extent.Height), entry.Tier),
            };
            entry.Views[index] = snapshot;
            if (entry.Endpoint is { } endpoint && !ReferenceEquals(endpoint, Observations.BootEndpoint) && Presenter is { } presenter) {
                if (!entry.Windows.TryGetValue(index, out var window)) {
                    entry.Windows.Add(index, window = presenter.AttachWindow(endpoint));
                }
                window.View = snapshot;
                window.DisplayShare = frame.Visible
                    ? MathF.Min(1f, ((float)extent.Width * extent.Height) / Math.Max(1f, (float)m_viewDisplayWidth * m_viewDisplayHeight))
                    : 0f;
            }
            SetInfinityOutput(name: view.Name, output: new InfinityOutput(Entry: entry, Index: index));
        }
    }
    // A consumer's tier lookup, made once and kept: a lambda in UpdateInfinityFit would allocate its closure on every call.
    private static Func<string, QualityTier> TierOf(InfinityRoot root, InfinityConsumer consumer) =>
        name => (root.Entries.GetValueOrDefault(key: name)?.Tier ?? consumer.Tier);
    // Scratch for the consumers one end retires; the binder runs on the presentation thread alone.
    private readonly List<string> m_retiredConsumers = [];

    private void BeginInfinityConsumers(object target) {
        foreach (var root in m_infinityRoots.Values) {
            foreach (var consumer in root.Consumers.Values) {
                if (ReferenceEquals(objA: consumer.Target, objB: target)) { consumer.Seen = false; }
            }
        }
    }
    // Retires the target's consumers this frame did not fit and, unless a later end in the same frame will, republishes the
    // views their outputs feed.
    private void EndInfinityConsumers(object target, bool publish = true) {
        foreach (var root in m_infinityRoots.Values) {
            m_retiredConsumers.Clear();
            foreach (var (name, consumer) in root.Consumers) {
                if (ReferenceEquals(objA: consumer.Target, objB: target) && !consumer.Seen) { m_retiredConsumers.Add(item: name); }
            }
            foreach (var name in m_retiredConsumers) { _ = root.Consumers.Remove(key: name); }
            PruneInfinityIndices(root: root);
        }

        if (!publish) {
            return;
        }

        RebuildInfinityOutputs();
        ReconcileViews();
    }
    private void RebuildInfinityOutputs() {
        (m_infinityOutputs, m_infinityOutputsPrev) = (m_infinityOutputsPrev, m_infinityOutputs);
        m_infinityOutputs.Clear();
        foreach (var root in m_infinityRoots.Values) {
            foreach (var consumer in root.Consumers.Values) {
                foreach (var view in consumer.Views.Instances.Views) {
                    if ((PlannedOf(fit: consumer.Fit, view: view.Name) is { } planned) && root.Entries.TryGetValue(key: planned.Name, value: out var entry) && entry.Indices.TryGetValue(key: consumer, value: out var index)) {
                        m_infinityOutputs[view.Name] = new InfinityOutput(Entry: entry, Index: index);
                    }
                }
            }
        }
        if (!SameInfinityEntries(left: m_infinityOutputs, right: m_infinityOutputsPrev)) {
            m_accessBindingsVersion++;
        }
        m_infinityOutputsPrev.Clear();
    }
    private static bool SameInfinityEntries(Dictionary<string, InfinityOutput> left, Dictionary<string, InfinityOutput> right) {
        if (left.Count != right.Count) {
            return false;
        }
        foreach (var (name, output) in left) {
            if (!right.TryGetValue(key: name, value: out var other) || !ReferenceEquals(objA: output.Entry, objB: other.Entry)) {
                return false;
            }
        }
        return true;
    }
    // The planned layer a fit's produced view renders, or null.
    private static WorldInfinityView? PlannedOf(WorldInfinityViews fit, string view) {
        var layers = fit.Plan.Views;

        for (var index = 0; (index < layers.Count); index++) {
            if (fit.ProducerOf(name: layers[index].Name) == view) { return layers[index]; }
        }
        return null;
    }
    private static void PruneInfinityIndices(InfinityRoot root) {
        foreach (var entry in root.Entries.Values) { PruneInfinityIndices(entry: entry); }
    }
    // Drops the views of the consumers no root holding the entry still has.
    private static void PruneInfinityIndices(InfinityEntry entry) {
        // A dictionary's enumeration survives a removal of the entry it stands on.
        foreach (var (consumer, index) in entry.Indices) {
            if (HoldsConsumer(entry: entry, consumer: consumer)) { continue; }
            _ = entry.Indices.Remove(key: consumer);
            if (entry.Windows.Remove(index, out var window)) { window.Dispose(); }
            _ = entry.HostIndices.Remove(index);
        }
        while ((entry.Views.Count != 0) && !entry.Indices.ContainsValue(value: (entry.Views.Count - 1))) { entry.Views.RemoveAt(index: (entry.Views.Count - 1)); }

        static bool HoldsConsumer(InfinityEntry entry, InfinityConsumer consumer) {
            foreach (var root in entry.Roots) {
                if (root.Consumers.TryGetValue(key: consumer.Fit.Consumer, value: out var held) && ReferenceEquals(objA: held, objB: consumer)) { return true; }
            }
            return false;
        }
    }

    private void FilmSharedInfinity(InfinityEntry entry, List<SdfViewSnapshot> views, SdfSky sky, SharedInfinityScreens screens) {
        if (entry.Screens is not { } level) { return; }
        BeginInfinityConsumers(target: entry);
        m_nestedFilms.Begin(target: entry);
        var first = views.Count;
        FilmLevel(level: level, mirror: entry.Mirror, target: entry, views: views);
        for (var index = first; index < views.Count; index++) { screens.Add(view: index, screens: level); }
        FitNestedCameraSkies(level, entry.Root, entry.Planned.Name, entry, views, sky);
        m_nestedFilms.End(target: entry);
        EndInfinityConsumers(target: entry, publish: false);
    }

    private WorldNestedScreens<SessionFeed>? SharedInfinityScreensOf(WorldRoutedScene? scene, int view) {
        var target = (object?)scene ?? Presenter;
        return target is not null && m_infinityScreenMaps.TryGetValue(target, out var screens) ? screens.Read(view) : null;
    }
    private void SetInfinityViews() {
        foreach (var root in m_infinityRoots.Values) {
            foreach (var consumer in root.Consumers.Values) {
                foreach (var view in consumer.Views.Instances.Views) {
                    if (m_infinityOutputs.ContainsKey(key: view.Name)) { m_views.Set(view: view); }
                }
            }
        }
    }
    private string? InfinityParent(InfinityEntry entry) {
        foreach (var (name, output) in m_infinityOutputs) {
            if (ReferenceEquals(objA: output.Entry, objB: entry)) { return name; }
        }
        return null;
    }
    private bool InfinityShown(SessionFeed feed) {
        while (feed.ParentFeed is { } parent) { feed = parent; }
        return ((feed.ParentInfinity is not { } infinity) || (InfinityParent(entry: infinity) is not null));
    }
}
