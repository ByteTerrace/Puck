using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.SdfVm;
using Puck.SdfVm.Views;
using Puck.World.Client;

namespace Puck.World;

// Infinity layers use the same admitted mirrors, scene emitters, nested screens and residency retirement as session
// screens. A plan owns at most eight scenes; the cameras showing it add fitted outputs, never another scene or session.
public sealed partial class WorldScreenBinder {
    private readonly Dictionary<(WorldSessionMirror Mirror, int Depth, object? Viewer), InfinityRoot> m_infinityRoots = [];
    private Dictionary<string, InfinityOutput> m_infinityOutputs = new(comparer: StringComparer.Ordinal);
    private Dictionary<string, InfinityOutput> m_infinityOutputsPrev = new(comparer: StringComparer.Ordinal);
    // Scratch for the roots and consumers one reconcile retires; the binder runs on the presentation thread alone.
    private readonly List<(WorldSessionMirror Mirror, int Depth, object? Viewer)> m_staleInfinityRoots = [];
    private readonly List<string> m_deadInfinityConsumers = [];

    private int m_infinityEpoch;

    // A routed scene's root is named by the scene, a name spelled only when the root is made.
    // `access` is what the root's own world is handed through the mirror it is drawn from (RootAccessOf), which a far layer
    // of that world inherits.
    private InfinityRoot InfinityRootOf(WorldSessionMirror mirror, string instance, int depth, string? name, WorldSessionAccess access,
        WorldRoutedScene? routed = null, SessionFeed? feed = null) {
        // A shared transport mirror can be seen by several admissions. Each plans under its own proof.
        var viewer = (object?)feed ?? (routed is { Endpoint: null } ? routed : null);
        var key = (mirror, depth, viewer);

        if (!m_infinityRoots.TryGetValue(key: key, value: out var root)) {
            root = new InfinityRoot(depth: depth, instance: instance, mirror: mirror, name: (name ?? RoutedViewName(scene: routed!)));
            m_infinityRoots.Add(key: key, value: root);
        }
        root.Access = access;
        var delivery = feed ?? (routed?.Key as SharedGroup)?.Lead;
        root.Delivery = ReferenceEquals(delivery?.Mirror, mirror) ? delivery : null;
        root.MirrorAccess = root.Delivery?.Content.Mirror ?? WorldSessionAccess.Everything;
        root.Epoch = m_infinityEpoch;
        FollowInfinity(root: root);
        return root;
    }
    // What a root's world is handed through the mirror it is drawn from: the boot world and a routed scene of an endpoint
    // (a seat presented there, or a window its authority proves is handed the whole scene) everything; a scene several
    // sessions share by scene identity, and a session screen's own session, what their sessions disclose.
    private static WorldSessionAccess RootAccessOf(WorldRoutedScene scene) => ((scene.Endpoint is not null) ? WorldSessionAccess.Everything : WorldSessionAccess.Disclosed);
    private static WorldSessionAccess RootAccessOf(SessionFeed feed) => AccessOf(observation: feed.Observation);
    private void ReconcileInfinityRoots() {
        m_infinityEpoch++;
        PublishFarProducts();
        if (Observations.BootEndpoint is { } boot) {
            _ = InfinityRootOf(boot.Mirror, WorldDefinitionLoader.BootInstanceName, 0, WorldViewGraphs.WorldInstance, WorldSessionAccess.Everything);
        }
        if (Presenter is { } presenter) {
            foreach (var scene in presenter.RoutedScenes) {
                if (presenter.Presents(scene: scene)) {
                    _ = InfinityRootOf(scene.Mirror, scene.Authority, 0, name: null, access: RootAccessOf(scene: scene), routed: scene);
                }
            }
        }
        EnsureFeeds();
        foreach (var feed in m_feeds) {
            _ = InfinityRootOf(feed.Mirror, feed.InstanceName, feed.Depth, feed.RegistrationName, RootAccessOf(feed: feed), feed: feed);
        }
        m_staleInfinityRoots.Clear();
        foreach (var (key, root) in m_infinityRoots) {
            if (root.Epoch != m_infinityEpoch) { m_staleInfinityRoots.Add(item: key); }
        }
        foreach (var key in m_staleInfinityRoots) {
            var root = m_infinityRoots[key];

            foreach (var entry in root.Entries.Values) { LeaveInfinity(entry: entry, root: root); }
            m_renderProbe?.UnregisterInfinityPlan(owner: root);
            _ = m_infinityRoots.Remove(key: key);
        }
        foreach (var root in m_infinityRoots.Values) {
            m_deadInfinityConsumers.Clear();
            foreach (var (name, consumer) in root.Consumers) {
                var alive = consumer.Target switch {
                    WorldFramePresenter retainedPresenter => ReferenceEquals(objA: retainedPresenter, objB: Presenter),
                    WorldRoutedScene scene => (Presenter?.Presents(scene: scene) == true),
                    SessionFeed feed => m_feeds.Contains(item: feed),
                    InfinityEntry entry => (entry.Roots.Count != 0),
                    // The boot frame's home films, which FitBootSky retires by its own begin and end each frame.
                    _ when ReferenceEquals(objA: consumer.Target, objB: m_homeFilms) => (Presenter is not null),
                    _ => false,
                };

                var retireAfter = (Settings?.Parking?.ForgetLightingSeconds ?? 0d);

                if (!alive || ((retireAfter > 0d) && (System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: consumer.FittedAt).TotalSeconds >= retireAfter))) {
                    m_deadInfinityConsumers.Add(item: name);
                }
            }
            foreach (var name in m_deadInfinityConsumers) { _ = root.Consumers.Remove(key: name); }
            PruneInfinityIndices(root: root);
        }
        RebuildInfinityOutputs();
        ReleaseUnreadInfinityResidencies();
    }

    // Scratch for the entries the outputs name; the binder runs on the presentation thread alone.
    private readonly HashSet<InfinityEntry> m_namedInfinityEntries = new(comparer: ReferenceEqualityComparer.Instance);

    // Releases the residency of every layer no output names: one is made the first time its view is resolved
    // (InfinityResidencyOf), and a layer whose consumers all retired has no view left to render, so its residency would
    // otherwise stand for as long as the world whose sky lists it, one for every session that ever showed that sky. The
    // entry stays planned, and makes a residency again when a consumer fits it and its view is next resolved.
    private void ReleaseUnreadInfinityResidencies() {
        m_namedInfinityEntries.Clear();
        foreach (var output in m_infinityOutputs.Values) { _ = m_namedInfinityEntries.Add(item: output.Entry); }
        foreach (var root in m_infinityRoots.Values) {
            foreach (var entry in root.Entries.Values) {
                if ((entry.Residency is not { } residency) || m_namedInfinityEntries.Contains(item: entry)) { continue; }
                entry.Residency = null;
                UnregisterViewWork(name: entry.Name);
                residency.Dispose();
                m_feedsMoved = true;
            }
        }
    }
    // Called for every root several times a frame, so the check that nothing it planned from moved runs apart from
    // the replan, whose closures would otherwise be allocated on every call.
    private void FollowInfinity(InfinityRoot root) {
        var depth = Math.Max(val1: 0, val2: (BootNestingDepth() - root.Depth));

        if ((root.NestingDepth != depth) || InfinityInputsMoved(root: root)) {
            ReplanInfinity(depth: depth, root: root);
        }
    }
    private bool InfinityInputsMoved(InfinityRoot root) {
        if (root.FarInputsMoved) { return true; }
        // A root whose own access moved moves whether its world's far layers may draw the product.
        if (root.PlannedAccess != root.Access) { return true; }
        if (root.PlannedMirrorAccess != root.MirrorAccess ||
            !ReferenceEquals(root.PlannedAdmission, root.Delivery?.Hosted.Token)) { return true; }
        foreach (var row in root.Skies) {
            if (!ReferenceEquals(objA: row.Mirror.Definition.Render?.Sky, objB: row.Sky)) { return true; }
        }
        foreach (var entry in root.Entries.Values) {
            if (entry.Far is not null && !ReferenceEquals(entry.Endpoint, InfinityEndpointOf(entry.Planned, entry.Hosted, entry.Far))) { return true; }
        }
        foreach (var row in root.Observations) {
            var hosted = Observations.Infinity(layer: row.Layer, owner: row.Owner);

            if (!ReferenceEquals(objA: hosted?.Token, objB: row.Hosted?.Token)
                || !ReferenceEquals(hosted?.Mirror, row.Hosted?.Mirror)
                || !ReferenceEquals(objA: hosted?.Observation?.Token, objB: row.Observation?.Token)
                || (row.Available != (hosted?.Observation is { Ended: false }))
                || !ReferenceEquals(row.Endpoint, WholeEndpointOf(hosted))
                // A proof that comes or goes keeps the admission's token, and moves whether a far view may draw the product.
                || (row.Whole != SeesWhole(access: AccessOf(observation: hosted?.Observation)))) {
                return true;
            }
        }
        return false;
    }
    private void ReplanInfinity(InfinityRoot root, int depth) {
        root.Skies.Clear();
        root.Observations.Clear();
        root.FarWants.Clear();
        root.PlannedAccess = root.Access;
        root.PlannedMirrorAccess = root.MirrorAccess;
        root.PlannedAdmission = root.Delivery?.Hosted.Token;
        root.Skies.Add(item: (root.Mirror, root.Mirror.Definition.Render?.Sky));
        // Each layer's owner: the world whose sky declares it, the mirror that world is drawn from, and what that mirror is
        // handed, which a far layer of the owner's own world inherits (it opens no session of its own).
        var owners = new Dictionary<string, InfinitySource>(comparer: StringComparer.Ordinal);
        var sources = new Dictionary<string, InfinitySource>(comparer: StringComparer.Ordinal);
        var roots = WorldInfinityViewSpecs.Of(root.Mirror.Definition.Render?.Sky);

        foreach (var spec in roots) {
            owners[WorldViewNames.Sky(layer: spec.Name)] = new(root.Mirror, root.Instance, root.Delivery?.Hosted, root.Access);
        }
        var plan = WorldInfinityViewPlan.Resolve(roots, Children, depth);

        foreach (var view in plan.Views) {
            var source = Source(name: view.Name, spec: view.Spec);
            var prototypes = ((view.Spec.Kind == InfinityViewKind.Far)
                ? source.Mirror?.Definition.Render?.Sky?.Layers?.OfType<WorldRenderSkyLayer.Far>()
                    .FirstOrDefault(predicate: layer => (layer.Name == view.Spec.Name))?.Prototypes
                : null);
            var ready = source.Mirror is not null && source.Owner != WorldSessionAccess.None &&
                (source.Hosted is null || AccessOf(source.Hosted.Observation) != WorldSessionAccess.None) &&
                (view.Parent is not null || view.Spec.Kind != InfinityViewKind.Far || root.MirrorAccess <= source.Owner);
            var asks = (ready && view.Spec.FarProduct);
            // A view asking for its world's far product draws it only while its session is proven handed that world's
            // whole scene (SeesWhole); handed less, it draws its world as its session delivers it, as any view does, and
            // neither names nor builds a product.
            var whole = (asks && SeesWhole(access: LayerAccessOf(hosted: source.Hosted)) && SeesWhole(access: source.Owner));
            var planned = ((asks && !whole) ? (view with { Spec = (view.Spec with { FarProduct = false }) }) : view);
            // A view drawing its world's far product draws the product once it is built. Until then it draws its
            // fallback while the presentation holds a residency of that world anyway, the product's source (FarSourceOf),
            // and only otherwise the world whole, its own residency then the source.
            // Register before looking for a product. A waiting view and one drawing the full world
            // after a miss both need to see the eventual product.
            if (whole) { root.FarWants[source.Instance!] = source.Hosted; }

            var far = (whole ? FarProductOf(instance: source.Instance!, mirror: source.Mirror!) : null);
            var waits = (whole && (far is null) && FarWaits(hosted: source.Hosted, instance: source.Instance!));

            // Each answer is told once, as it changes: a replan that answers as the last one did says nothing.
            if (asks) {
                var shown = ((far is not null) ? FarShown.Product
                    : waits ? ((FarSourceOf(hosted: source.Hosted, instance: source.Instance!) is not null) ? FarShown.WaitsResident : FarShown.Waits)
                    : (whole ? FarShown.Whole : FarShown.Delivered));

                if (!root.FarAnswers.TryGetValue(key: planned.Name, value: out var told) || (told != shown)) {
                    var how = shown switch {
                        FarShown.Product => "from its far product",
                        FarShown.Waits => "once its far product is built (the store has not answered for its version)",
                        FarShown.WaitsResident => "once its far product is built (from the residency of it the presentation holds)",
                        FarShown.Whole => "whole until its far product is built",
                        _ => "whole as its session delivers it, which is handed less than its whole scene",
                    };

                    root.FarAnswers[planned.Name] = shown;
                    Console.Out.WriteLine(value: $"[world.far: {root.Name}/{planned.Name} shows '{source.Instance}' {how}]");
                    if (shown == FarShown.WaitsResident) {
                        Puck.Abstractions.EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.far: {root.Name}/{planned.Name} waits on {DescribeHolders(hosted: source.Hosted)}]");
                    }
                }
            }

            var content = ready && !waits
                ? ContentOf(root, planned, source.Mirror!, source.Hosted, prototypes, far)
                : (InfinityContent?)null;
            if (root.Entries.TryGetValue(key: planned.Name, value: out var held) && held.Identity != content) {
                _ = root.Entries.Remove(key: planned.Name);
                LeaveInfinity(entry: held, root: root);
            }
            if (content is { } key && !root.Entries.ContainsKey(key: planned.Name)) {
                root.Entries.Add(key: planned.Name, value: JoinInfinity(root, planned, source, prototypes, key));
            }
        }
        foreach (var (name, entry) in root.Entries) {
            var index = 0;
            while (index < plan.Views.Count && plan.Views[index].Name != name) { index++; }
            if (index != plan.Views.Count) { continue; }
            _ = root.Entries.Remove(key: name);
            LeaveInfinity(entry: entry, root: root);
        }

        root.Plan = plan;
        root.FarInputsMoved = false;
        m_renderProbe?.RegisterInfinityPlan(root, root.Name, plan);
        root.NestingDepth = depth;
        root.Subplans.Clear();
        foreach (var consumer in root.Consumers.Values) {
            consumer.Fit.Apply(plan: root.PlanOf(parent: consumer.Parent));
            consumer.Views.Begin();
            _ = consumer.Views.TryPublish(instances: out _);
        }
        return;

        InfinitySource Source(string name, InfinityViewSpec spec) {
            if (sources.TryGetValue(key: name, value: out var cached)) { return cached; }
            if (!owners.TryGetValue(key: name, value: out var owner) || owner.Instance is not { } ownerInstance) { return default; }
            if (spec.Kind == InfinityViewKind.Far) {
                cached = owner;
            } else {
                var hosted = Observations.Infinity(layer: spec.Name, owner: ownerInstance);

                root.Observations.Add(item: new InfinityObservation(ownerInstance, spec.Name, hosted,
                    hosted?.Observation, (hosted?.Observation is { Ended: false }), SeesWhole(access: AccessOf(observation: hosted?.Observation)),
                    WholeEndpointOf(hosted)));
                cached = ((hosted is { InstanceName: { } instance, Observation: { Ended: false } })
                    ? new InfinitySource(hosted.Mirror, instance, hosted)
                    : default);
            }
            sources.Add(key: name, value: cached);
            return cached;
        }

        IReadOnlyList<InfinityViewSpec> Children(string name, InfinityViewSpec spec) {
            var source = Source(name: name, spec: spec);

            if (source.Mirror is not { } mirror) { return []; }
            root.Skies.Add(item: (mirror, mirror.Definition.Render?.Sky));
            var children = WorldInfinityViewSpecs.Of(mirror.Definition.Render?.Sky);

            foreach (var child in children) {
                owners[WorldViewNames.NestedSky(name, child.Name)] = spec.Kind == InfinityViewKind.Far
                    ? source : source with { Owner = LayerAccessOf(hosted: source.Hosted) };
            }
            return children;
        }
    }
    // Every layer of one content, whichever roots plan it: a layer is a function of the world it shows (the mirror and
    // the hosted session it is drawn from), its spec, the far product it draws when it draws one, the prototypes a far
    // layer keeps and, where the world holds screens,
    // the nesting depth they open at. The roots planning one content hold one entry, so one residency, whose views are
    // every holder's consumers'. JoinInfinity and LeaveInfinity are the only doors an entry enters or leaves a root by.
    private readonly Dictionary<InfinityContent, InfinityEntry> m_infinityContents = [];

    private InfinityContent ContentOf(InfinityRoot root, WorldInfinityView planned, WorldSessionMirror mirror,
        WorldObservedSession? hosted, IReadOnlyList<string>? prototypes, SdfFarProduct? far) => new(
            Far: far,
            Mirror: mirror,
            Hosted: hosted?.Token,
            Spec: planned.Spec,
            RootAccess: root.Access,
            Viewer: SeesWhole(root.Access) ? null : root,
            Endpoint: InfinityEndpointOf(planned, hosted, far),
            Prototypes: string.Join(separator: '\n', values: (prototypes ?? [])),
            Path: planned.Name,
            ScreenDepth: (((planned.Spec.Kind == InfinityViewKind.World) && (mirror.Definition.Screens.Count != 0)) ? (root.Depth + planned.Depth) : -1));
    // The entry of a planned layer's content, made by the first root that plans it and joined by every other.
    private InfinityEntry JoinInfinity(InfinityRoot root, WorldInfinityView planned, InfinitySource source,
        IReadOnlyList<string>? prototypes, InfinityContent content) {
        if (!m_infinityContents.TryGetValue(key: content, value: out var entry)) {
            entry = CreateInfinity(root, planned, source, prototypes, content);
            entry.Identity = content;
            m_infinityContents.Add(key: content, value: entry);
        }
        entry.Roots.Add(item: root);
        m_infinityEntriesMoved = true;
        return entry;
    }
    // Takes a root's hold on an entry away, its consumers' views with it, and releases the entry once no root holds it.
    private void LeaveInfinity(InfinityEntry entry, InfinityRoot root) {
        _ = entry.Roots.Remove(item: root);
        m_infinityEntriesMoved = true;
        if (entry.Roots.Count != 0) {
            PruneInfinityIndices(entry: entry);
            return;
        }
        _ = m_infinityContents.Remove(key: entry.Identity);
        ReleaseInfinity(entry: entry);
    }
    // A layer's entry. A layer that draws its world's far product composes that product alone, and the world's own session
    // emitter only dresses its frames with that world's sky, lights and exposure, holding none of the world (no prototype,
    // so no placement, body, stamp or screen); it films no camera screen and measures no envelope.
    private InfinityEntry CreateInfinity(InfinityRoot root, WorldInfinityView planned, InfinitySource source,
        IReadOnlyList<string>? prototypes, InfinityContent content) {
        var mirror = content.Mirror;
        var instance = source.Instance!;
        var far = content.Far;
        var name = ((root.Name == WorldViewGraphs.WorldInstance) ? planned.Name : ((root.Name + Puck.State.GeneratedName.Joiner) + planned.Name));
        var entry = new InfinityEntry(current: Current, hosted: source.Hosted, instance: instance, mirror: mirror, name: name,
            planned: planned, prototypes: (prototypes ?? []), ownerAccess: planned.Spec.Kind == InfinityViewKind.Far ? source.Owner : WorldSessionAccess.Everything) {
            Far = far,
            Endpoint = content.Endpoint,
        };

        if (entry.Endpoint is null) { MakeInfinitySource(entry: entry); }
        if ((far is null) && (planned.Spec.Kind == InfinityViewKind.World)) {
            var screens = new WorldNestedScreens<SessionFeed>(definition: () => mirror.Definition,
                depth: (root.Depth + planned.Depth), head: name, shares: SharesProducer, world: instance);

            entry.Screens = screens;
            m_nestedOwners.Add(key: screens, value: new NestedOwner(instance, () => mirror.Definition,
                () => ((entry.Views.Count == 0) ? null : entry.Views[0].Camera), null, null) { Infinity = entry });
            m_accessBindingsVersion++;
        }
        if ((far is null) && entry.Emitter is { } emitter && (Observations.EnvelopeOf(instance: instance) is { } envelope)) {
            entry.Envelope = envelope.Configure(
                measure: candidate => ((entry.Hosted is not { } session) ? emitter.MeasureCandidate(candidate: candidate)
                    : ((session.Observation?.Disclose(arg: candidate) is { } disclosed) ? emitter.MeasureCandidate(candidate: disclosed) : default)));
        }
        m_feedsMoved = true;
        m_infinityEntriesMoved = true;
        return entry;
    }
    private void MakeInfinitySource(InfinityEntry entry) {
        var spec = entry.Planned.Spec;
        var emitter = new WorldSessionSceneEmitter(clock: m_client.Presentation, mirror: entry.Mirror, effectiveCameraName: null, domains: m_domains, jobs: m_stamps.Jobs,
            onlyPrototypes: entry.Far is not null
                ? FarDresserPrototypes
                : spec.Kind == InfinityViewKind.Far ? new HashSet<string>(entry.Prototypes, StringComparer.Ordinal) : null) {
            SkyLayers = SkyLayers,
            Session = Settings,
            ViewPointOf = entry.FirstViewPoint,
        };
        var scene = new WorldInfinityViewScene(emitter, () => entry.Views, spec) {
            FitSkyViews = (views, sky, width, height) => FilmInfinity(entry: entry, height: height, sky: sky, views: views, width: width),
        };
        entry.Emitter = emitter;
        entry.Scene = scene;
        entry.Source = new SdfCompositionFrameSource(dresser: scene,
            emitters: entry.Far is { } far ? [new WorldFarProductEmitter(product: far)] : [emitter],
            jobs: m_stamps.Jobs,
            storage: SdfCompositionFrameSource.ProcessStorage);
    }

    private static WorldAuthorityEndpoint? WholeEndpointOf(WorldObservedSession? hosted) =>
        hosted?.Observation is { Ended: false, CanObserve: true, Window: { } endpoint, Proof.SharesAuthority: true } ? endpoint : null;

    private WorldAuthorityEndpoint? InfinityEndpointOf(WorldInfinityView planned, WorldObservedSession? hosted, SdfFarProduct? far) =>
        InfinityEndpointOf(planned, hosted, far, out _);

    private WorldAuthorityEndpoint? InfinityEndpointOf(WorldInfinityView planned, WorldObservedSession? hosted, SdfFarProduct? far, out string? dedicated) {
        dedicated = null;
        if (planned.Spec.Kind != InfinityViewKind.World || Presenter is null || WholeEndpointOf(hosted) is not { } endpoint) {
            dedicated = "separate-observation";
            return null;
        }
        if (far is null) { return endpoint; }
        // A settled layer may join an already rendered authority of the same version. Keep its dedicated source
        // when the layer needs its own shadows, atmosphere, animated lights or particles, or is the only reader.
        if (!planned.Spec.Covers || planned.Spec.Levers != InfinityViewLevers.None) { dedicated = "layer-lighting"; }
        else if (ReferenceEquals(endpoint, Observations.BootEndpoint)) { dedicated = "boot"; }
        else if (hosted?.InstanceName is not { } instance || !ReferenceEquals(FarProductOf(instance, hosted.Mirror), far)) { dedicated = "product"; }
        // FarProductOf already checks the reader's activation. A replica can still hold an older
        // install sequence. Match the product to the authority that draws it and require its live
        // proof over both actual deliveries in CoversInfinityFrames.
        else if (m_farProducts[instance].Revision != endpoint.Mirror.Document.Version) { dedicated = "source-version"; }
        else if (FarSourceOf(instance, hosted) is not { } source) { dedicated = "no-reader"; }
        else if (source.Residency.PressureFallback) { dedicated = "pressure"; }
        else if (source.Residency.CapturedFrame is not { } frame) { dedicated = "no-capture"; }
        else if (!WorldRoutedScene.CanOverlayProduct(frame)) { dedicated = "scene-effects"; }
        return dedicated is null ? endpoint : null;
    }

    private SdfWorldResidency? InfinityResidencyOf(InfinityEntry entry) {
        if (entry.Endpoint is not null) {
            // An endpoint exposes the whole authority's scene. Charge that access before selecting or creating the
            // residency, then CoversInfinityFrames checks both of the actual frame deliveries before it can draw.
            if (!entry.Content.MayMake(access: entry.Access.Level, product: true) ||
                !ReferenceEquals(entry.Endpoint, WholeEndpointOf(entry.Hosted))) { return null; }
            if (ReferenceEquals(entry.Endpoint, Observations.BootEndpoint)) { return ViewHost; }
            return ViewHost is { } viewHost && entry.Windows.Values.FirstOrDefault(static window => window.Index >= 0) is { } window
                ? RoutedResidencyOf(host: viewHost, scene: window.Scene)
                : null;
        }
        if (entry.Residency is { } held) { return held; }
        if ((m_viewPipelines is null) || (entry.Source is not { } source) || !entry.Content.MayMake(access: entry.Access.Level, product: (entry.Far is not null))) { return null; }
        entry.Content.Made(product: (entry.Far is not null));
        var residency = new SdfWorldResidency(
            dynamicTransformCapacity: source.DynamicTransformCapacity,
            frameSource: new WorldSessionFrameSource(source, CaptureHostFirst),
            height: ((uint)m_viewDisplayHeight), width: ((uint)m_viewDisplayWidth),
            instanceCapacity: source.InstanceCapacity,
            programWordCapacity: source.ProgramWordCapacity,
            kernels: ViewKernels(), meshLibrary: MeshLibrary, name: entry.Name, pipelines: m_viewPipelines,
            screenSources: new InfinityScreenSources(entry: entry));

        entry.Residency = residency;
        if (ViewHost is { } host) { residency.FollowShaderReload(publisher: host); }
        RegisterViewWork(lifetime: residency.WorkLifetime, name: entry.Name, transforms: source.MovedTransforms, work: residency.Work);
        return residency;
    }
    private bool TryResolveInfinityView(string name, out SdfWorldView view) {
        view = default;
        if (!m_infinityOutputs.TryGetValue(key: name, value: out var output) || (InfinityResidencyOf(entry: output.Entry) is not { } residency)) { return false; }
        var entry = output.Entry;
        var index = entry.Endpoint is null ? output.Index
            : ReferenceEquals(entry.Endpoint, Observations.BootEndpoint) ? entry.HostIndices.GetValueOrDefault(output.Index, -1)
            : entry.Windows.GetValueOrDefault(output.Index)?.Index ?? -1;
        if (index < 0) { return false; }
        view = new SdfWorldView(Residency: residency, View: index);
        return true;
    }
    private void ReleaseInfinity(InfinityEntry entry) {
        if (entry.Screens is { } screens) {
            screens.Close(sessions: NestedSessionsOf());
            if (m_nestedOwners.Remove(key: screens)) {
                m_accessBindingsVersion++;
            }
        }
        entry.Access.Close();
        entry.Envelope?.Dispose();
        foreach (var window in entry.Windows.Values) { window.Dispose(); }
        entry.Windows.Clear();
        entry.Emitter?.Dispose();
        if (entry.Residency is { } residency) {
            UnregisterViewWork(name: entry.Name);
            residency.Dispose();
        }
        // The composition's and the scene's claims on the programs they hold; the residency's frames keep their own.
        entry.Source?.Dispose();
        entry.Scene?.Release();
        m_feedsMoved = true;
        m_infinityEntriesMoved = true;
    }
    private void ReleaseInfinityRoots() {
        foreach (var entry in m_infinityContents.Values) {
            entry.Roots.Clear();
            ReleaseInfinity(entry: entry);
        }
        m_infinityContents.Clear();
        foreach (var root in m_infinityRoots.Values) { m_renderProbe?.UnregisterInfinityPlan(owner: root); }
        m_infinityRoots.Clear();
        m_infinityEntries.Clear();
        m_infinityEntriesMoved = false;
        ClearInfinityOutputs();
    }
    private readonly List<InfinityEntry> m_infinityEntries = [];
    private bool m_infinityEntriesMoved;

    // Enumerated by many presentation queries. Entry creation and retirement invalidate the traversal in one place.
    private List<InfinityEntry> InfinityEntries() {
        if (!m_infinityEntriesMoved) { return m_infinityEntries; }
        m_infinityEntries.Clear();
        m_infinityEntries.AddRange(collection: m_infinityContents.Values);
        m_infinityEntriesMoved = false;
        return m_infinityEntries;
    }

    private sealed class InfinityRoot(WorldSessionMirror mirror, string instance, int depth, string name) {
        public WorldSessionMirror Mirror { get; } = mirror;
        public string Instance { get; } = instance;
        public int Depth { get; } = depth;
        public string Name { get; } = name;

        public int Epoch { get; set; }
        // What the root's world is handed through its mirror (RootAccessOf), as the latest reconcile set it and as the
        // plan was made at.
        public WorldSessionAccess Access { get; set; } = WorldSessionAccess.Everything;
        public WorldSessionAccess PlannedAccess { get; set; } = WorldSessionAccess.Everything;
        public SessionFeed? Delivery { get; set; }
        public WorldSessionAccess MirrorAccess { get; set; }
        public WorldSessionAccess PlannedMirrorAccess { get; set; }
        public object? PlannedAdmission { get; set; }

        public int NestingDepth { get; set; } = -1;
        // A world named by this plan's FarWants changed a source, a store answer or a product.
        public bool FarInputsMoved { get; set; }
        public WorldInfinityViewPlan Plan { get; set; } = WorldInfinityViewPlan.Empty;
        // The sky section of each mirror the plan was resolved from: the only part of a definition the plan reads.
        public List<(WorldSessionMirror Mirror, WorldRenderSky? Sky)> Skies { get; } = [];
        public List<InfinityObservation> Observations { get; } = [];
        // The worlds the plan draws from their far product, each with the session it observes the world through (none
        // for a far layer of the root's own world).
        public Dictionary<string, WorldObservedSession?> FarWants { get; } = new(comparer: StringComparer.Ordinal);
        // What each view asking for its world's far product was last told to show, by the view's name.
        public Dictionary<string, FarShown> FarAnswers { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, InfinityEntry> Entries { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, InfinityConsumer> Consumers { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, WorldInfinityViewPlan> Subplans { get; } = new(comparer: StringComparer.Ordinal);

        // The fit's per-frame questions about this root's entries, as delegates built once.
        public Func<string, bool> Available => (m_available ??= Entries.ContainsKey);
        public Func<string, IReadOnlyList<string>?> ReadsOf => (m_readsOf ??= name => Entries.GetValueOrDefault(key: name)?.Screens?.Reads);

        private Func<string, bool>? m_available;
        private Func<string, IReadOnlyList<string>?>? m_readsOf;

        public WorldInfinityViewPlan PlanOf(string? parent) {
            if (parent is null) { return Plan; }
            if (!Subplans.TryGetValue(key: parent, value: out var plan)) { Subplans.Add(key: parent, value: plan = Plan.Below(parent: parent)); }
            return plan;
        }
    }
    private sealed class InfinityEntry(WorldInfinityView planned, WorldSessionMirror mirror, string instance,
        WorldObservedSession? hosted, string name, IReadOnlyList<string> prototypes,
        Func<WorldObservedSession?, WorldObservedSession?> current, WorldSessionAccess ownerAccess) {
        // A current root supplies the nested camera plan as long as the entry has readers.
        public InfinityRoot Root => Roots[0];
        public List<InfinityRoot> Roots { get; } = [];
        public InfinityContent Identity { get; set; }
        public WorldInfinityView Planned { get; } = planned;
        public WorldSessionMirror Mirror { get; } = mirror;
        public string Instance { get; } = instance;
        // The layer's session as the last collect published it.
        public WorldObservedSession? Hosted => current(arg: hosted);
        public string Name { get; } = name;
        public WorldSessionSceneEmitter? Emitter { get; set; }
        public long FrameSharedAt = -1L;
        public bool FrameShared;
        public WorldAuthorityEndpoint? Endpoint { get; init; }
        public Dictionary<int, WorldRoutedWindow> Windows { get; } = [];
        public Dictionary<int, int> HostIndices { get; } = [];
        public IReadOnlyList<string> Prototypes { get; } = prototypes;
        public List<SdfViewSnapshot> Views { get; } = [];
        // Where the first consuming camera stands in the shown world, or null before a consumer fits the layer.
        public System.Numerics.Vector3? FirstViewPoint() => ((Views.Count > 0) ? Views[0].Camera.Position : null);
        public Dictionary<InfinityConsumer, int> Indices { get; } = new(comparer: ReferenceEqualityComparer.Instance);

        public IDisposable? Envelope { get; set; }
        public SdfWorldResidency? Residency { get; set; }
        // The far product the entry draws, or null for an entry that draws its world whole or its prototypes.
        public SdfFarProduct? Far { get; init; }
        // The layer's access to its destination and what its residency may render (ContentAccess), both settled once a
        // frame (SettleSessionRoutes) and first as the entry is made.
        public WorldSessionAccess AccessLevel => InheritedAccess(Hosted, ownerAccess);
        public WorldViewerAccess Access { get; } = SettledAccess(hosted, ownerAccess);
        public ContentAccess Content { get; } = new(level: InheritedAccess(hosted, ownerAccess), mirror: mirror);
        public WorldNestedScreens<SessionFeed>? Screens { get; set; }
        public SdfCompositionFrameSource? Source { get; set; }
        // The dresser Source composes through, whose frames claim their programs until the entry is released.
        public WorldInfinityViewScene? Scene { get; set; }

        public QualityTier Tier { get; set; } = QualityTier.High;
    }
    private sealed class InfinityConsumer(string name, string? parent, object target, WorldInfinityViewPlan plan) {
        public WorldInfinityViews Fit { get; } = Create(name: name, plan: plan);
        public WorldViewSet Views { get; } = new();
        public string? Parent { get; } = parent;
        public object Target { get; set; } = target;

        public uint Height { get; set; }
        public bool Seen { get; set; }
        // When its target last fitted it (FitInfinity), on the stopwatch: a consumer is made at its first fit.
        public long FittedAt { get; set; } = System.Diagnostics.Stopwatch.GetTimestamp();
        public QualityTier Tier { get; set; }
        public SdfViewSnapshot Viewer { get; set; } = SdfViewSnapshot.None;
        public uint Width { get; set; }

        public GpuWorkSample Sample { get; } = new();

        // The nested viewer tier the fit asks of the root that holds this consumer, built on its first fit.
        public Func<string, QualityTier>? TierOf { get; set; }

        private static WorldInfinityViews Create(string name, WorldInfinityViewPlan plan) {
            var fit = new WorldInfinityViews(consumer: name);

            fit.Apply(plan: plan);
            return fit;
        }
    }
    // What a view asking for its world's far product shows: the product, its fallback until the product is built, the
    // world whole until then, or the world as a session handed less than its whole scene delivers it.
    private enum FarShown : byte {
        Product,
        // Its fallback while the store has not answered for the version, and while a residency the presentation holds
        // anyway derives the product (FarWaits).
        Waits,
        WaitsResident,
        Whole,
        Delivered,
    }
    // Owner: what the declaring world's mirror is handed, which gates a far layer's product; Everything for a layer that
    // opens a session of its own, whose session gates it (Hosted).
    private readonly record struct InfinitySource(WorldSessionMirror? Mirror, string? Instance, WorldObservedSession? Hosted, WorldSessionAccess Owner = WorldSessionAccess.Everything);
    private readonly record struct InfinityObservation(string Owner, string Layer, WorldObservedSession? Hosted,
        WorldObservationAdmission? Observation, bool Available, bool Whole, WorldAuthorityEndpoint? Endpoint);
    private readonly record struct InfinityOutput(InfinityEntry Entry, int Index);
    private readonly record struct InfinityContent(SdfFarProduct? Far, WorldSessionMirror Mirror, object? Hosted, InfinityViewSpec Spec,
        WorldSessionAccess RootAccess, InfinityRoot? Viewer,
        WorldAuthorityEndpoint? Endpoint, string Prototypes, string Path, int ScreenDepth);
    private sealed class InfinityScreenSources(InfinityEntry entry) : ISdfScreenSources {
        public IReadOnlyList<int> Screens => ScreensOf(definition: entry.Mirror.Definition);

        public bool Emits(int screen) => WorldScreenBinder.Emits(entry.Screens, screen);
        public SdfScreenBrightness BrightnessOf(int screen) => WorldScreenBinder.BrightnessOf(row: entry.Screens?.RowOf(screen: screen));
        public SdfScreenFace FaceOf(int screen) => WorldScreenBinder.FaceOf(row: entry.Screens?.RowOf(screen: screen));
        public SdfScreenTreatment TreatmentOf(int screen) => WorldScreenBinder.TreatmentOf(material: entry.Screens?.MaterialOf(screen: screen));
        public SourceMapping? MappingOf(int screen) => (((entry.Screens is { } screens) && screens.Mappings.TryGet(mapping: out var mapping, screen: screen)) ? mapping : null);
        public string? ReadOf(int view, int screen) => entry.Screens?.InstanceOf(screen: screen);
    }
}
