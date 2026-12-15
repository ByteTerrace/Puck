using System.Diagnostics;
using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SdfVm;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

// What each world shows of itself to a far viewer (SdfFarProduct), one product per world a sky view asks for
// (InfinityViewSpec.FarProduct) or a window may draw while its glass is small (FarWindowOf), answered once per version of
// that world's definition and shared by every sky view and window that asks for it. The mesh library's store keeps a product under the name of the world's plan (SdfFarProduct.Take), so each
// version is first named and read: from the frame of a residency the presentation holds of the world anyway, or, for a
// world none holds, from a probe that composes the world's frame on the CPU and makes no residency. A stored product is
// installed straight away, with no bake and no far tier, and the log line of each says whether it was stored or derived.
//
// Only a version the store misses is derived. A product is then taken from one residency of its world, its source, found
// at one door (FarSourceOf): the boot world's own residency, or the residency of the scene the presentation renders that
// world's endpoint with (a door's glass onto it, or a seat presented there), so a world resident anyway makes no second
// residency for its product. While the product is owed the source's bake demands the world's far tier
// (SdfMeshPathBake.FarDemand) beside what its views demand, and the product is taken once that tier has landed, so a
// world's residency demand is the union of its views' and a sky view demands only that world's far tier. A sky view of a
// world with a source draws its fallback until the product is built. A sky view of a world no residency holds draws its
// fallback while the store is read, and on a miss is drawn by its own residency until the product is built; that
// residency demands the far tier alone (its views see the world a few pixels wide), so it is the product's source; it
// goes once the view draws the product. A layer that draws its world whole by joining that world's scene (an endpoint)
// holds the scene's routed residency as its own source, never as one the presentation holds anyway (HeldBeyondFarLayers):
// counted so, its view would wait on the residency it makes, which goes as it waits, every frame. A world nothing views
// from afar and whose document offers none builds no product.
// A world the store misses is drawn whole by one consumer at a time: a sky layer fitted to a camera before a window
// (FarSkyDraws), so only one whole residency stands while the product is derived.
//
// Invariant: a far product is drawn only for a viewer whose session its authority proves is handed the shown world's
// whole scene now, and is named and derived only from such a session's content, since it holds every static placement of
// the world. Enforced at ContentAccess, the door every residency a sky layer or a window draws through is made at
// (InfinityResidencyOf, SessionResidencyOf): a source composing a product is charged as content delivered under
// Everything, so none is made for a viewer handed less, and the settle releases one whose viewer's access narrows. The
// plan routes by the same proof (SeesWhole, in ReplanInfinity and FarWindowOf), so a viewer handed less draws its world
// as its own session delivers it. A far layer opens no session: it shows the world whose sky declares it, so it is gated
// by what that world's mirror is handed (InfinitySource.Owner: its root's access, RootAccessOf, or the session a nested
// world is reached through), and the sky of a world handed less never draws the product, which is keyed by instance and
// may be built from a whole residency. The product's sources take the proof too (FarSourceOf, FarLayerSourceOf, the probe
// ReadFarProduct makes). A world held only by another host's authority has no session here to prove it (a window or a
// sky view onto one opens none, WorldInstanceHost.TryResolveObservedDestination), so it draws no product.
//
// Invariant: a far entry draws only a product built from the document version its source's world holds now. Enforced at
// the one door that hands a product to the plan, FarProductOf, which answers only a product whose version is its source
// mirror's current one; the plan replaces an entry whose product is no longer that answer (ReplanInfinity,
// InfinityInputsMoved). The viewer's own mirror of the world is not asked: two mirrors of one world receive an install
// at different moments, and the product follows the residency it is built from.
//
// Invariant: a bake carries far demand only while a product is derived from it. Enforced by HoldFarTier, the only writer
// of SdfMeshPathBake.FarDemand, which PublishFarProduct calls with options only for a version the store missed.
//
// Invariant: a product's claim on its mesh is released once, after the last plan that draws it has let it go. A product
// leaves its state only through Retire, and ReleaseRetiredFarProducts, run each reconcile, disposes a retired product
// only when no infinity content names it; a draw that still names the mesh holds it through its own rows' claims.
public sealed partial class WorldScreenBinder {
    // The seconds a product waits to be asked again after the account refused its workspace, doubling to the ceiling.
    private const int FarRetrySeconds = 2;
    private const int FarRetryCeilingSeconds = 64;

    private readonly Dictionary<string, FarProductState> m_farProducts = new(comparer: StringComparer.Ordinal);
    private readonly List<SdfFarProduct> m_retiredFarProducts = [];
    // Count detached work until it exits, so rapid changes of destination cannot queue a history of jobs: the store's
    // reads, I/O on the runtime's pool, and the builds, background jobs of the bake's class on the presentation's pool
    // whose channel the reconcile drains (PublishFarProducts).
    private const int FarOperations = 2;
    private readonly List<Task> m_farOperations = new(capacity: FarOperations);
    private WorldClientJobs<FarBuild>? m_farBuildJobs;
    private WorldClientJobs<FarBuild> FarBuildJobs => (m_farBuildJobs ??= new(discard: static build => build.Drop(), jobClass: Puck.Abstractions.Jobs.JobClass.Bake, kind: "world-far-product", pool: m_stamps.Jobs));
    // The reads and builds in flight, which FarOperations bounds.
    private int FarOperationsInFlight => (m_farOperations.Count + (m_farBuildJobs?.InFlight ?? 0));
    // Only roots that may draw this world's product depend on its state. FarWants includes those
    // waiting for a store result or a build, even before they have a view. Replanning an unrelated
    // root would withdraw its fitted outputs and release their residencies between films.
    private void InvalidateFarReaders(string instance) {
        foreach (var root in m_infinityRoots.Values) {
            if (root.FarWants.ContainsKey(instance)) { root.FarInputsMoved = true; }
        }
    }
    // The store reads and builds started; of the products kept, how many this process derived and how many the store
    // answered; and how many reads the store missed.
    private long m_farReads;
    private long m_farBuilds;
    private long m_farDerived;
    private long m_farStored;
    private long m_farMisses;
    // The worlds the current plans draw from their far product, each with the session its latest plan observes it
    // through (InfinityRoot.FarWants), and the worlds windows may draw from theirs (WantWindowFarProducts), gathered each
    // reconcile. The boot world builds its product only when it declares
    // render.farProduct or is among them: a world nothing views from afar builds none.
    private readonly Dictionary<string, WorldObservedSession?> m_farWanted = new(comparer: StringComparer.Ordinal);
    // Of those, the worlds a sky layer asks for in a plan some camera is fitted to (InfinityRoot.Consumers), gathered with
    // them: a layer whose world the store missed draws that world whole to derive its product (FarWaits), so a window
    // wanting the same product waits for it rather than drawing a second whole residency (FarSkyDraws).
    private readonly HashSet<string> m_farSkyFitted = new(comparer: StringComparer.Ordinal);

    // Whether the boot world's residency builds the boot world's product: its document offers one (render.farProduct),
    // or a planned view asks for it, taking the product's defaults.
    private bool BootOffersFarProduct(WorldSessionMirror mirror) =>
        ((mirror.Definition.Render?.FarProduct is not null) || m_farWanted.ContainsKey(key: WorldDefinitionLoader.BootInstanceName));

    // The product of a world's current version, or null while none is built.
    private SdfFarProduct? FarProductOf(string instance, WorldSessionMirror mirror) =>
        ((m_farProducts.TryGetValue(key: instance, value: out var state) && (state.Product is { } product) && (state.Source is { } source)
            && state.Revision == source.Document.Version && state.Revision.Activation == mirror.Document.Version.Activation)
            ? product
            : null);
    // The one door to the residency a world's product is taken from, of those the presentation holds anyway: the boot
    // world's own, or the residency of the scene its endpoint is rendered with, which a sky view observing it through a
    // session whose authority proves it shares that world's whole scene may read (the proof a session screen joins the
    // same scene on, WorldSessionRoute), with the mirror that residency draws. Null while the presentation holds neither.
    // A scene the far layers of its world alone hold, to draw that world whole until its product is built (a layer joined
    // to the world's scene, CreateInfinity's endpoint), is not one: it is the layers' own residency (FarLayerSourceOf), and
    // counting it would have the layers wait on the residency they make, which goes as they wait.
    private (WorldSessionMirror Mirror, SdfWorldResidency Residency)? FarSourceOf(string instance, WorldObservedSession? hosted) {
        if (instance == WorldDefinitionLoader.BootInstanceName) {
            return (((ViewHost is { IsReleased: false } host) && (Observations.BootEndpoint is { } boot)) ? (boot.Mirror, host) : null);
        }
        if ((hosted?.Observation is not { Ended: false, Window: { } endpoint } observation) || !SeesWhole(access: AccessOf(observation: observation))) { return null; }
        foreach (var (scene, residency) in m_routedResidencies) {
            if (ReferenceEquals(objA: scene.Endpoint, objB: endpoint) && !residency.IsReleased && HeldBeyondFarLayers(instance: instance, scene: scene)) { return (scene.Mirror, residency); }
        }
        return null;
    }
    // Whether the presentation holds a world's routed scene for more than the far layers drawing that world whole: a seat
    // presented there, or a window none of those layers made, its own or a route of a session its world's screens open
    // beneath it (CreateInfinity's nested screens), which goes with the layer.
    private bool HeldBeyondFarLayers(string instance, WorldRoutedScene scene) {
        if (scene.SeatViewCount != 0) { return true; }

        var layerWindows = 0;

        foreach (var entry in InfinityEntries()) {
            // A product window borrows a residency that has a reader of its own. It never keeps that residency
            // alive after the last such reader goes.
            if (!DrawsWholeForProduct(entry: entry, instance: instance) && entry.Far is null) { continue; }
            foreach (var window in entry.Windows.Values) {
                if (ReferenceEquals(objA: window.Scene, objB: scene)) { layerWindows++; }
            }
            if (entry.Screens is { } screens) { layerWindows += RouteWindowsBelow(level: screens, scene: scene); }
        }
        return (scene.WindowCount > layerWindows);
    }
    // The windows onto a scene that the routes of a level's sessions hold, and of every level beneath them.
    private static int RouteWindowsBelow(WorldNestedScreens<SessionFeed> level, WorldRoutedScene scene) {
        var windows = 0;

        foreach (var feed in level.Children.Values) {
            if ((feed.Route.Window is { } window) && ReferenceEquals(objA: window.Scene, objB: scene)) { windows++; }
            if (feed.Nested is { } nested) { windows += RouteWindowsBelow(level: nested, scene: scene); }
        }
        return windows;
    }
    // Who holds the routed scenes of the endpoint a session observes: each scene's seats, and its windows by holder (a far
    // layer drawing the world whole, another sky layer, a session's route, or none of those).
    private string DescribeHolders(WorldObservedSession? hosted) {
        if (hosted?.Observation?.Window is not { } endpoint) { return "no endpoint"; }

        var text = new System.Text.StringBuilder();

        foreach (var scene in m_routedResidencies.Keys) {
            if (!ReferenceEquals(objA: scene.Endpoint, objB: endpoint)) { continue; }
            int far = 0, beneath = 0, sky = 0, routes = 0;

            foreach (var entry in InfinityEntries()) {
                foreach (var window in entry.Windows.Values) {
                    if (!ReferenceEquals(objA: window.Scene, objB: scene)) { continue; }
                    if (entry.Planned.Spec.FarProduct && (entry.Far is null)) { far++; } else { sky++; }
                }
                if (entry.Planned.Spec.FarProduct && (entry.Far is null) && (entry.Screens is { } screens)) { beneath += RouteWindowsBelow(level: screens, scene: scene); }
            }
            foreach (var feed in m_feeds) {
                if ((feed.Route.Window is { } window) && ReferenceEquals(objA: window.Scene, objB: scene)) { routes++; }
            }
            _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{scene.Name} seats={scene.SeatViewCount} windows={scene.WindowCount} far-layers={far} beneath-far-layers={beneath} sky-layers={sky} routes={routes}; ");
        }
        return text.ToString();
    }
    // Whether a planned layer asks for a world's far product and draws that world whole until it is built.
    private static bool DrawsWholeForProduct(InfinityEntry entry, string instance) =>
        (entry.Planned.Spec.FarProduct && (entry.Far is null) && (entry.Instance == instance));
    // Whether a view of a world draws its fallback rather than the world whole until the world's product is built: a
    // residency the presentation holds anyway is its source (FarSourceOf), or no residency holds the world and the store
    // has not yet answered for the version its mirror holds, and no build has yet finished for that version, after which a
    // build that kept nothing leaves the view drawing the world whole. A sky view already drawing the world whole keeps
    // drawing it while a later version is read.
    private bool FarWaits(string instance, WorldObservedSession? hosted) {
        var resident = FarSourceOf(hosted: hosted, instance: instance);

        if ((resident?.Mirror ?? hosted?.Mirror) is not { } mirror) { return false; }

        var version = mirror.Document.Version;
        var state = m_farProducts.GetValueOrDefault(key: instance);

        if ((state is not null) && (state.BuiltFor == version)) { return false; }
        return ((resident is not null) || ((state?.MissedFor != version) && (FarLayerSourceOf(instance: instance) is null)));
    }
    // Sets the far demand a world's product owes on the bake of the residency it is taken from, letting go of the demand
    // it set on any other: the only writer of SdfMeshPathBake.FarDemand, so a residency demands the far tier only while a
    // product is derived from it. A null residency lets go of every demand the state set.
    private static void HoldFarTier(FarProductState state, SdfWorldResidency? residency, SdfFarProductOptions? options) {
        if (!ReferenceEquals(objA: state.Held, objB: residency) && (state.Held is { IsReleased: false } held)) { held.MeshPathBake.FarDemand = null; }
        state.Held = residency;
        if (residency is { IsReleased: false }) { residency.MeshPathBake.FarDemand = options; }
    }
    // The residency of a sky view that draws a world no other residency holds until its product is built, the product's
    // source then (CreateInfinity): the planned layer's own entry while it draws no product, and only while its session
    // is handed the world's whole scene, so a product is never named from less than that.
    // A layer joined to its world's scene (an endpoint) draws through that scene's routed residency, with the scene's
    // mirror, as FarSourceOf would read it.
    private (WorldSessionMirror Mirror, SdfWorldResidency Residency)? FarLayerSourceOf(string instance) {
        foreach (var entry in InfinityEntries()) {
            if (!DrawsWholeForProduct(entry: entry, instance: instance) || !SeesWhole(LayerAccessOf(entry.Hosted))) { continue; }
            if (entry.Endpoint is null) {
                if (entry.Residency is { IsReleased: false } residency) { return (entry.Mirror, residency); }
                continue;
            }
            foreach (var window in entry.Windows.Values) {
                if (m_routedResidencies.TryGetValue(key: window.Scene, value: out var routed) && !routed.IsReleased) { return (window.Scene.Mirror, routed); }
            }
        }
        return null;
    }
    // Whether a sky layer draws a world whole, or will once the store misses its version, to derive its product: the one
    // source a version the store missed is derived from while no residency holds the world anyway, so a window wanting
    // the product waits on it (FarWindowOf). A layer counts from the reconcile its plan asks for the product with a camera
    // fitted to it, before its own residency is made, so a window and a layer never both draw the world whole for it.
    private bool FarSkyDraws(string instance) => (m_farSkyFitted.Contains(item: instance) || (FarLayerSourceOf(instance: instance) is not null));

    // Reads each product whose world's version the store has not answered for, builds each the store missed whose source's
    // far tier has landed, installs each read or build that finished, and lets go of the far demand and the probe of every
    // world no plan asks for. Runs once a reconcile, on the frame thread, before the roots follow their inputs.
    private void PublishFarProducts() {
        if ((m_renderProbe is { } probe) && (probe.FarProducts is null)) { probe.FarProducts = DescribeFarProducts; }
        ReleaseRetiredFarProducts();
        _ = m_farOperations.RemoveAll(static task => task.IsCompleted);
        // The builds' install point: a build that settled before the reconcile installs in it (InstallBuild).
        m_farBuildJobs?.Drain(land: static result => result.Job.Land(fault: result.Fault));
        m_farWanted.Clear();
        m_farSkyFitted.Clear();
        foreach (var root in m_infinityRoots.Values) {
            foreach (var (instance, hosted) in root.FarWants) {
                var current = hosted is null ? null : Observations.Current(token: hosted.Token);
                if (hosted is not null && !SeesWhole(AccessOf(current?.Observation))) { continue; }
                m_farWanted[instance] = current;
                if (root.Consumers.Count != 0) { _ = m_farSkyFitted.Add(item: instance); }
            }
        }
        WantWindowFarProducts();
        if ((Observations.BootEndpoint is { } boot) && BootOffersFarProduct(mirror: boot.Mirror)) {
            m_farWanted[WorldDefinitionLoader.BootInstanceName] = null;
        }
        foreach (var (instance, state) in m_farProducts) {
            if (m_farWanted.ContainsKey(key: instance)) { continue; }
            ReleaseFarState(state: state);
            _ = m_farProducts.Remove(key: instance);
            InvalidateFarReaders(instance);
        }
        foreach (var (instance, hosted) in m_farWanted) {
            PublishFarProduct(instance: instance, hosted: hosted);
        }
    }
    private void PublishFarProduct(string instance, WorldObservedSession? hosted) {
        if (!m_farProducts.TryGetValue(key: instance, value: out var state)) {
            state = new FarProductState();
            m_farProducts.Add(key: instance, value: state);
        }

        var resident = FarSourceOf(hosted: hosted, instance: instance);
        var source = (resident ?? FarLayerSourceOf(instance: instance));
        var mirror = (source?.Mirror ?? hosted?.Mirror);

        // A residency of the world appearing or going changes whether its views wait for the product (FarWaits).
        if (state.Resident != (resident is not null)) {
            state.Resident = (resident is not null);
            InvalidateFarReaders(instance);
            EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.far: '{instance}' {((resident is null) ? "has no residency the presentation holds anyway" : $"is held anyway: {DescribeHolders(hosted: hosted)}")}]");
        }
        if (mirror is not null) { state.Source = mirror; }
        var currentIdentity = ViewHost?.MeshPathBake.Identity.Value;
        if (state.KernelIdentity != currentIdentity) {
            ReleaseFarRequests(state: state);
            state.KernelIdentity = currentIdentity;
            state.BuiltFor = default;
            state.MissedFor = default;
            state.Fault = null;
            InvalidateFarReaders(instance);
        }
        if (!InstallRead(instance: instance, state: state) || !InstallBuild(instance: instance, state: state)) { return; }
        // One answer a version: a version read or built, whether or not it kept anything, is not asked again until the
        // world changes, and nothing is demanded for it.
        if ((mirror is null) || !mirror.Document.Version.IsDelivered || (state.BuiltFor == mirror.Document.Version)) {
            HoldFarTier(options: null, residency: null, state: state);
            state.ReleaseProbe();
            return;
        }
        if (Stopwatch.GetTimestamp() < state.RetryAt) { return; }

        var version = mirror.Document.Version;
        var options = OptionsOf(render: mirror.Definition.Render);

        if (state.MissedFor != version) {
            // The version is named and read before anything is baked for it, so a stored product costs no bake.
            HoldFarTier(options: null, residency: null, state: state);
            ReadFarProduct(hosted: hosted, instance: instance, mirror: mirror, options: options, source: source?.Residency, state: state);
            return;
        }
        state.ReleaseProbe();
        if (source is not ({ } sourceMirror, { } residency)) {
            HoldFarTier(options: null, residency: null, state: state);
            return;
        }
        HoldFarTier(options: options, residency: residency, state: state);
        // The product reads the residency until it is taken: one the sight judges, or one parked, is wanted meanwhile, so it
        // neither parks with its far tier unbaked nor stays parked while the product is owed.
        if (residency.Sighted || residency.IsParked) { residency.Want(consumer: instance, why: "far-product"); }
        if ((FarOperationsInFlight >= FarOperations) || residency.Frame is not { } frame) { return; }
        var bake = residency.MeshPathBake;
        if (currentIdentity is { } current && bake.Identity.Value != current) { return; }
        var readiness = bake.FarReadiness();

        if (readiness is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused) {
            state.Fault = readiness == SdfProductOutcome.Failed ? "a required far mesh failed" : "a required far mesh was refused";
            state.BuiltFor = version;
            HoldFarTier(options: null, residency: null, state: state);
            InvalidateFarReaders(instance);
            return;
        }
        if (readiness is not (SdfProductOutcome.Ready or SdfProductOutcome.Empty)) { return; }

        if (SdfFarProduct.Take(bake: bake, frame: frame, options: options) is not { } inputs) { return; }

        var library = MeshLibrary;
        var identity = bake.Identity.Value;

        state.BuildingRevision = sourceMirror.Document.Version;
        state.Building = new FarBuild(identity: identity, inputs: inputs, library: library);
        FarBuildJobs.Submit(job: state.Building);
        m_farBuilds++;
    }
    // Names a world's product from a frame of it and reads it from the store, on a worker: the frame of the residency the
    // product would be taken from, or, for a world no residency holds, of the state's probe, which composes the world on
    // the CPU and makes no residency. A world observed through a session that may show it nothing is not probed. The read
    // is the store's I/O, on the runtime's thread pool beside the job pool.
    [OffPool(reason: OffPoolReason.Io)]
    private void ReadFarProduct(string instance, WorldObservedSession? hosted, WorldSessionMirror mirror, SdfFarProductOptions options, SdfWorldResidency? source, FarProductState state) {
        if (FarOperationsInFlight >= FarOperations) { return; }
        if ((MeshLibrary is not { } library) || (m_viewPipelines is null)) {
            // Nothing could be read: the version is derived, as a miss is.
            Missed(instance: instance, key: null, state: state, version: mirror.Document.Version);
            return;
        }

        SdfFrame? frame;

        if (source is not null) {
            state.ReleaseProbe();
            frame = source.Frame;
        } else {
            if ((hosted is null) || !SeesWhole(access: AccessOf(observation: hosted.Observation))) { return; }
            state.Probe ??= new FarProbe(emitter: new WorldSessionSceneEmitter(clock: m_client.Presentation, mirror: mirror, effectiveCameraName: null, domains: m_domains, jobs: m_stamps.Jobs) {
                SkyLayers = SkyLayers,
                Session = Settings,
            }, jobs: m_stamps.Jobs);
            frame = state.Probe.Capture();
        }
        if ((frame is null) || (SdfFarProduct.Take(frame: frame, options: options) is not { } inputs)) { return; }

        // The identity the product is kept under: its source's bake's, or for a world no residency holds, the one the
        // residency a miss makes would bake under (InfinityResidencyOf starts it from the same kernels).
        var kernels = ((source is not null) ? null : ViewKernels());
        var identity = state.KernelIdentity ?? source?.MeshPathBake.Identity.Value;

        state.ReadingRevision = mirror.Document.Version;
        state.Reading = Task.Run(function: () => {
            var key = inputs.Key;
            var held = SdfFarProduct.Read(identity: (identity ?? SdfMeshStore.IdentityOf(kernels: kernels!).Value),
                inputs: inputs, library: library, product: out var product);

            return new FarRead(Held: held, Key: key, Product: product);
        });
        m_farOperations.Add(item: state.Reading);
        m_farReads++;
    }
    // Installs the store's answer once its read finished: a stored product, or a version the store holds no product for
    // (Missed). Returns whether the state may go on to its next step: no read is in flight, and the account refused none
    // whose wait still runs.
    private bool InstallRead(string instance, FarProductState state) {
        if (state.Reading is not { } reading) { return true; }
        if (!reading.IsCompleted) { return false; }
        state.Reading = null;
        state.ReleaseProbe();
        if (reading.IsCompletedSuccessfully) {
            var read = reading.Result;

            state.RetrySeconds = 0;
            if (!read.Held) {
                Missed(instance: instance, key: read.Key, state: state, version: state.ReadingRevision);
                return true;
            }
            Retire(state: state);
            if (read.Product is { } product) { Install(instance: instance, product: product, revision: state.ReadingRevision, state: state); }
            state.BuiltFor = state.ReadingRevision;
            InvalidateFarReaders(instance);
            return true;
        }
        if (Refused(fault: reading.Exception, instance: instance, state: state)) { return false; }
        // A read that failed is answered as a miss: the version is derived.
        Missed(instance: instance, key: null, state: state, version: state.ReadingRevision);
        return true;
    }
    // Installs a build once it landed (the reconcile's drain, PublishFarProducts). Returns whether the state may go on to
    // its next step, as InstallRead does.
    private bool InstallBuild(string instance, FarProductState state) {
        if (state.Building is not { } building) { return true; }
        if (!building.Landed) { return false; }
        state.Building = null;
        if (building.Failure is null) {
            state.RetrySeconds = 0;
            // The product of the version before is let go whether or not this version kept one.
            Retire(state: state);
            if (building.Take() is { } built) { Install(instance: instance, product: built, revision: state.BuildingRevision, state: state); }
        } else if (Refused(fault: building.Failure, instance: instance, state: state)) {
            return false;
        } else {
            state.Fault = building.Failure.Message;
            EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.far: {instance} build failed: {state.Fault}]");
        }
        state.BuiltFor = state.BuildingRevision;
        // Every finished build moves the version, so a view waiting on it replans: to the product, or to the world
        // whole when the build kept nothing.
        InvalidateFarReaders(instance);
        return true;
    }
    private void Install(string instance, SdfFarProduct product, WorldDocumentVersion revision, FarProductState state) {
        state.Product = product;
        state.Revision = revision;
        if (product.Derived) { m_farDerived++; } else { m_farStored++; }
        Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.far: {instance} {product}]"));
    }
    // Records that the store holds no product of a version, which is then derived; views waiting on the read replan.
    private void Missed(string instance, UInt128? key, FarProductState state, WorldDocumentVersion version) {
        state.MissedFor = version;
        m_farMisses++;
        InvalidateFarReaders(instance);
        Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.far: {instance} {((key is { } named) ? $"key={named:x32} " : string.Empty)}missed: derived from its far tier]"));
    }
    // Whether a read or build failed because the account had no room for it: nothing was kept, and it is asked again after
    // a wait, rather than marked answered with nothing to show.
    private static bool Refused(Exception? fault, string instance, FarProductState state) {
        if ((fault is null) || (HostMemoryRefusedException.Of(exception: fault) is not { } refused)) { return false; }
        state.RetrySeconds = ExponentialBackoff.Next(ceiling: FarRetryCeilingSeconds, current: state.RetrySeconds, first: FarRetrySeconds);
        state.RetryAt = (Stopwatch.GetTimestamp() + (state.RetrySeconds * Stopwatch.Frequency));
        EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.far: {instance} waits {state.RetrySeconds} s for memory: {refused.Message}]"));
        return true;
    }
    // Takes a state's product out of it, to be released once no plan draws it.
    private void Retire(FarProductState state) {
        if (state.Product is { } product) { m_retiredFarProducts.Add(item: product); }
        state.Product = null;
    }
    private void ReleaseRetiredFarProducts() {
        for (var at = (m_retiredFarProducts.Count - 1); (at >= 0); at--) {
            var product = m_retiredFarProducts[at];
            var drawn = false;

            foreach (var content in m_infinityContents.Keys) {
                if (ReferenceEquals(objA: content.Far, objB: product)) {
                    drawn = true;
                    break;
                }
            }
            if (drawn || WindowDraws(product: product)) { continue; }
            m_retiredFarProducts.RemoveAt(index: at);
            product.Dispose();
        }
    }
    // Releases every product's claim, at the binder's end, after the residencies that drew them are gone: a read or build
    // still running releases the product it answers when it finishes.
    private void DisposeFarProducts() {
        foreach (var state in m_farProducts.Values) { ReleaseFarState(state: state); }
        foreach (var product in m_retiredFarProducts) { product.Dispose(); }
        m_retiredFarProducts.Clear();
        m_farProducts.Clear();
        m_farOperations.Clear();
        m_farBuildJobs?.Close();
    }
    private void ReleaseFarState(FarProductState state) {
        HoldFarTier(options: null, residency: null, state: state);
        Retire(state: state);
        state.ReleaseProbe();
        ReleaseFarRequests(state: state);
    }
    private static void ReleaseFarRequests(FarProductState state) {
        _ = state.Reading?.ContinueWith(continuationAction: static read => {
            if (read.IsCompletedSuccessfully) { read.Result.Product?.Dispose(); } else { _ = read.Exception; }
        }, continuationOptions: TaskContinuationOptions.ExecuteSynchronously);
        state.Building?.Orphan();
        state.Reading = null;
        state.Building = null;
    }
    // What a world's product keeps, as its document offers it, at the far distance the world is planned at: its own, never
    // a viewer's (SdfFarProductOptions.FarDistance).
    private static SdfFarProductOptions OptionsOf(WorldRenderDefaults? render) {
        var far = ((render is null) ? SdfFrame.DefaultFarDistance : WorldRenderFarDistance.Resolve(defaults: render));

        return ((render?.FarProduct is not { } offered)
            ? new SdfFarProductOptions(FarDistance: far)
            : new SdfFarProductOptions(Cell: offered.Cell, FarDistance: far, MinimumSize: offered.MinimumSize));
    }
    private string DescribeFarProducts() {
        if (m_farProducts.Count == 0) { return $"far products: none, reads={m_farReads} builds={m_farBuilds}"; }
        var lines = new List<string> { string.Create(provider: CultureInfo.InvariantCulture, handler: $"far products: {m_farProducts.Count}, reads={m_farReads} missed={m_farMisses} builds={m_farBuilds} derived={m_farDerived} stored={m_farStored}") };

        foreach (var (instance, state) in m_farProducts.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)) {
            lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"  {instance}: version={state.Revision.Sequence} {(((object?)state.Product) ?? "none")}{((state.Reading is null) ? string.Empty : " reading")}{((state.Probe is null) ? string.Empty : " probing")}{((state.Building is null) ? string.Empty : " building")}{((state.Fault is null) ? string.Empty : $" fault={state.Fault}")}"));
            if (state.Product is not { } product) { continue; }
            foreach (var entry in InfinityEntries()) {
                if (!ReferenceEquals(product, entry.Far)) { continue; }
                if (entry.Endpoint is null) {
                    _ = InfinityEndpointOf(entry.Planned, entry.Hosted, entry.Far, out var reason);
                    lines.Add($"    dedicated={entry.Name} reason={reason ?? "replanning"}");
                    continue;
                }
                foreach (var window in entry.Windows.Values) {
                    var residency = m_routedResidencies.GetValueOrDefault(window.Scene);
                    var captured = residency?.CapturedFrame is { } frame && window.DrawsProduct(frame, product);
                    var packed = residency?.PackedFrame is { } held && window.DrawsProduct(held, product);
                    lines.Add($"    overlay={entry.Name} residency={RoutedViewName(window.Scene)} view={window.Index} captured={captured} packed={packed}");
                }
            }
        }
        return string.Join(separator: Environment.NewLine, values: lines);
    }
    // The store's answer for a version: whether it holds the product, and the product when it holds one with triangles.
    private readonly record struct FarRead(UInt128 Key, bool Held, SdfFarProduct? Product);
    // One product's build (SdfFarProduct.Build), a background job of the bake's class: one unit, its derivation's parts
    // forking on the pool. What it built is the job's until the reconcile installs it (Take); one the binder let go of
    // (Orphan) disposes what it built once it lands or the pool drops it, and one the pool drops before it ran releases its
    // inputs' claims, which a build releases whatever happens.
    private sealed class FarBuild(SdfFarProduct.Inputs inputs, SdfMeshLibrary? library, UInt128 identity) : Puck.Hosting.Jobs.BackgroundJob {
        private SdfFarProduct? m_result;
        private bool m_ran;
        private bool m_taken;
        private bool m_orphaned;

        // On the frame thread: whether the build landed, and the exception it settled with.
        public bool Landed { get; private set; }
        public Exception? Failure { get; private set; }

        protected override Puck.Hosting.Jobs.JobStep RunUnit(Puck.Hosting.Jobs.JobUnit unit) {
            m_ran = true;
            m_result = SdfFarProduct.Build(identity: identity, inputs: inputs, library: library);
            return Puck.Hosting.Jobs.JobStep.Done;
        }
        // The reconcile's drain: lands the build, or disposes what an orphan built.
        public void Land(System.Runtime.ExceptionServices.ExceptionDispatchInfo? fault) {
            if (m_orphaned) {
                m_result?.Dispose();
                m_result = null;
                return;
            }
            Failure = fault?.SourceException;
            Landed = true;
        }
        // Takes what a landed build made.
        public SdfFarProduct? Take() {
            m_taken = true;
            return m_result;
        }
        // Lets go of the build: a landed one's product is disposed now; one in flight is cancelled and disposes what it
        // built as it lands or is dropped.
        public void Orphan() {
            m_orphaned = true;
            if (Landed) {
                if (!m_taken) { m_result?.Dispose(); }
                m_result = null;
                return;
            }
            Cancel();
        }
        // The channel's discard action, every unit returned: a build that never ran releases its inputs' claims, and what
        // one built is disposed.
        public void Drop() {
            if (!m_ran) { inputs.Dispose(); }
            m_result?.Dispose();
            m_result = null;
        }
    }
    // A composition of a world no residency holds, made only to name its far product: its frames are composed on the CPU
    // and drawn by nothing, so it bakes and uploads nothing. What its emission would derive (a relieved ground's source
    // tiles) is prepared on the pool first (ISdfSceneEmitter.TryPrepareEmission), and a capture names nothing meanwhile,
    // so the frame thread that captures it never derives them.
    private sealed class FarProbe(WorldSessionSceneEmitter emitter, Puck.Hosting.Jobs.JobPool? jobs) : IDisposable {
        private readonly SdfCompositionFrameSource m_source = new(dresser: emitter, emitters: [emitter], jobs: jobs, storage: SdfCompositionFrameSource.ProcessStorage);

        // The world's frame once its program is built for its content, or null while it builds.
        public SdfFrame? Capture() {
            var frame = m_source.CaptureFrame(deltaSeconds: 0f, height: 1u, interpolationAlpha: 0f, width: 1u);

            return ((!m_source.Building && (m_source.Waiting is null)) ? frame : null);
        }
        public void Dispose() {
            m_source.Dispose();
            emitter.Dispose();
        }
    }
    private sealed class FarProductState {
        public UInt128? KernelIdentity { get; set; }
        public SdfFarProduct? Product { get; set; }
        // The mirror of the world the product is named from, whose document version the product is judged by.
        public WorldSessionMirror? Source { get; set; }
        // The residency whose bake holds the product's far demand (HoldFarTier), and whether the source is a residency
        // the presentation holds anyway rather than a sky view's own (FarSourceOf).
        public SdfWorldResidency? Held { get; set; }
        public bool Resident { get; set; }
        // The composition that names the product of a world no residency holds, while its read is owed.
        public FarProbe? Probe { get; set; }
        // The definition revision the product was built from, the one its read and its build are answering for, the last
        // one a read or build finished for (whether or not it kept anything), and the last one the store missed.
        public WorldDocumentVersion Revision { get; set; }
        public WorldDocumentVersion ReadingRevision { get; set; }
        public WorldDocumentVersion BuildingRevision { get; set; }
        public WorldDocumentVersion BuiltFor { get; set; }
        public WorldDocumentVersion? MissedFor { get; set; }
        public Task<FarRead>? Reading { get; set; }
        public FarBuild? Building { get; set; }
        public string? Fault { get; set; }
        // The wait after the account last refused a read or build, and the timestamp it ends at.
        public long RetrySeconds { get; set; }
        public long RetryAt { get; set; }

        public void ReleaseProbe() {
            Probe?.Dispose();
            Probe = null;
        }
    }
}
