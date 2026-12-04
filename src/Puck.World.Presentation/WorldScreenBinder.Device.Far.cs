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
// (InfinityViewSpec.FarProduct), answered once per version of that world's definition and shared by every sky view that
// asks for it. The mesh library's store keeps a product under the name of what it is derived from, so a product is derived
// (clustered and levelled) only where the store holds none, and the log line of each says which: a shipped cache or an
// earlier run on the machine makes it a read.
//
// A product is taken from one residency of its world, its source, found at one door (FarSourceOf): the boot world's own
// residency, or the residency of the scene the presentation renders that world's endpoint with (a door's glass onto it,
// or a seat presented there), so a world resident anyway makes no second residency for its product. While the product is
// owed the source's bake demands the world's far tier (SdfMeshPathBake.FarDemand) beside what its views demand, and the
// product is taken once that tier has landed, so a world's residency demand is the union of its views' and a sky view
// demands only that world's far tier. A sky view of a world with a source draws its fallback until the product is built.
// Only a world no residency here holds is drawn by the sky view's own residency until then, and that residency demands
// the far tier alone (its views see the world a few pixels wide), so it is the product's source; it goes once the view
// draws the product. A world nothing views from afar and whose document offers none builds no product.
//
// Invariant: a far entry draws only a product built from the document version its source residency's world holds now.
// Enforced at the one door that hands a product to the plan, FarProductOf, which answers only a product whose version is
// its source mirror's current one; the plan replaces an entry whose product is no longer that answer (ReplanInfinity,
// InfinityInputsMoved). The viewer's own mirror of the world is not asked: two mirrors of one world receive an install
// at different moments, and the product follows the residency it is built from.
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
    // Moves whenever any product installs, so a root planned before it replans once (InfinityInputsMoved).
    private long m_farVersion;
    // The builds started, and of those that kept a product, how many this process derived and how many the store answered.
    private long m_farBuilds;
    private long m_farDerived;
    private long m_farStored;
    // The worlds the current plans draw from their far product, each with the session its latest plan observes it
    // through (InfinityRoot.FarWants), gathered each reconcile. The boot world builds its product only when it declares
    // render.farProduct or is among them: a world nothing views from afar builds none.
    private readonly Dictionary<string, WorldObservedSession?> m_farWanted = new(comparer: StringComparer.Ordinal);

    // Whether the boot world's residency builds the boot world's product: its document offers one (render.farProduct),
    // or a planned view asks for it, taking the product's defaults.
    private bool BootOffersFarProduct(WorldSessionMirror mirror) =>
        ((mirror.Definition.Render?.FarProduct is not null) || m_farWanted.ContainsKey(key: WorldDefinitionLoader.BootInstanceName));

    // The product of a world's current version, or null while none is built.
    private SdfFarProduct? FarProductOf(string instance) =>
        ((m_farProducts.TryGetValue(key: instance, value: out var state) && (state.Product is { } product) && (state.Source is { } source)
            && (state.Revision == source.Document.Version))
            ? product
            : null);
    // The one door to the residency a world's product is taken from, of those the presentation holds anyway: the boot
    // world's own, or the residency of the scene its endpoint is rendered with, which a sky view observing it through a
    // session whose authority proves it shares that world's whole scene may read (the proof a session screen joins the
    // same scene on, WorldSessionRoute), with the mirror that residency draws. Null while the presentation holds neither.
    private (WorldSessionMirror Mirror, SdfWorldResidency Residency)? FarSourceOf(string instance, WorldObservedSession? hosted) {
        if (instance == WorldDefinitionLoader.BootInstanceName) {
            return (((ViewHost is { IsReleased: false } host) && (Observations.BootEndpoint is { } boot)) ? (boot.Mirror, host) : null);
        }
        if (hosted?.Observation is not { Ended: false, Window: { } endpoint, Proof.SharesAuthority: true }) { return null; }
        foreach (var (scene, residency) in m_routedResidencies) {
            if (ReferenceEquals(objA: scene.Endpoint, objB: endpoint) && !residency.IsReleased) { return (scene.Mirror, residency); }
        }
        return null;
    }
    // Whether a view of a world draws its fallback rather than the world whole until the world's product is built: a
    // residency the presentation holds anyway is its source (FarSourceOf), and no build has yet finished for the version
    // that residency's world holds, after which a build that kept nothing leaves the view drawing the world whole.
    private bool FarWaits(string instance, WorldObservedSession? hosted) =>
        ((FarSourceOf(hosted: hosted, instance: instance) is { } source)
            && !(m_farProducts.TryGetValue(key: instance, value: out var state) && (state.BuiltFor == source.Mirror.Document.Version)));
    // Sets the far demand a world's product owes on the bake of the residency it is taken from, letting go of the demand
    // it set on any other: the only writer of SdfMeshPathBake.FarDemand, so a residency demands the far tier only while a
    // product is owed from it. A null residency lets go of every demand the state set.
    private static void HoldFarTier(FarProductState state, SdfWorldResidency? residency, SdfFarProductOptions? options) {
        if (!ReferenceEquals(objA: state.Held, objB: residency) && (state.Held is { IsReleased: false } held)) { held.MeshPathBake.FarDemand = null; }
        state.Held = residency;
        if (residency is { IsReleased: false }) { residency.MeshPathBake.FarDemand = options; }
    }
    // The residency of a sky view that draws a world no other residency holds until its product is built, the product's
    // source then (CreateInfinity): the planned layer's own entry while it draws no product.
    private (WorldSessionMirror Mirror, SdfWorldResidency Residency)? FarLayerSourceOf(string instance) {
        foreach (var entry in InfinityEntries()) {
            if (entry.Planned.Spec.FarProduct && (entry.Far is null) && (entry.Instance == instance) && (entry.Residency is { IsReleased: false } residency)) {
                return (entry.Mirror, residency);
            }
        }
        return null;
    }

    // Builds each product whose source's far tier has landed and whose world's version it does not hold, installs each
    // build that finished, and lets go of the far demand of every world no plan asks for. Runs once a reconcile, on the
    // frame thread, before the roots follow their inputs.
    private void PublishFarProducts() {
        if ((m_renderProbe is { } probe) && (probe.FarProducts is null)) { probe.FarProducts = DescribeFarProducts; }
        ReleaseRetiredFarProducts();
        m_farWanted.Clear();
        foreach (var root in m_infinityRoots.Values) {
            foreach (var (instance, hosted) in root.FarWants) {
                m_farWanted[instance] = ((hosted is null) ? null : Observations.Current(token: hosted.Token));
            }
        }
        if ((Observations.BootEndpoint is { } boot) && BootOffersFarProduct(mirror: boot.Mirror)) {
            PublishFarProduct(instance: WorldDefinitionLoader.BootInstanceName, hosted: null);
        }
        foreach (var (instance, hosted) in m_farWanted) {
            if (instance != WorldDefinitionLoader.BootInstanceName) { PublishFarProduct(instance: instance, hosted: hosted); }
        }
        foreach (var (instance, state) in m_farProducts) {
            if (!m_farWanted.ContainsKey(key: instance) && (instance != WorldDefinitionLoader.BootInstanceName)) { HoldFarTier(options: null, residency: null, state: state); }
        }
    }
    private void PublishFarProduct(string instance, WorldObservedSession? hosted) {
        if (!m_farProducts.TryGetValue(key: instance, value: out var state)) {
            state = new FarProductState();
            m_farProducts.Add(key: instance, value: state);
        }

        var resident = FarSourceOf(hosted: hosted, instance: instance);
        var source = (resident ?? FarLayerSourceOf(instance: instance));

        // A residency of the world appearing or going changes whether its views wait for the product (FarWaits).
        if (state.Resident != (resident is not null)) {
            state.Resident = (resident is not null);
            m_farVersion++;
        }
        if (source is { } found) { state.Source = found.Mirror; }
        if (state.Building is { } building) {
            if (!building.IsCompleted) { return; }
            state.Building = null;
            if (building.IsCompletedSuccessfully) {
                state.RetrySeconds = 0;
                // The product of the version before is let go whether or not this version kept one.
                Retire(state: state);
                if (building.Result is { } built) {
                    state.Product = built;
                    state.Revision = state.BuildingRevision;
                    if (built.Derived) { m_farDerived++; } else { m_farStored++; }
                    Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.far: {instance} {built}]"));
                }
            } else if ((building.Exception is { } refusal) && (HostMemoryRefusedException.Of(exception: refusal) is { } refused)) {
                // The account had no room for the product's workspace: nothing was kept, and the product is asked again
                // after a wait, as a bake's group is readmitted, rather than marked built with nothing to show.
                state.RetrySeconds = ExponentialBackoff.Next(ceiling: FarRetryCeilingSeconds, current: state.RetrySeconds, first: FarRetrySeconds);
                state.RetryAt = (Stopwatch.GetTimestamp() + (state.RetrySeconds * Stopwatch.Frequency));
                EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.far: {instance} waits {state.RetrySeconds} s for memory: {refused.Message}]"));
                return;
            } else if (building.Exception is { } fault) {
                state.Fault = fault.GetBaseException().Message;
                EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.far: {instance} build failed: {state.Fault}]");
            }
            state.BuiltFor = state.BuildingRevision;
            // Every finished build moves the version, so a view waiting on it replans: to the product, or to the world
            // whole when the build kept nothing.
            m_farVersion++;
        }
        // One build a version: a version whose build failed or kept nothing is not built again until the world changes, and
        // its source demands nothing more for it.
        if ((source is not ({ } mirror, { } residency)) || (state.BuiltFor == mirror.Document.Version)) {
            HoldFarTier(options: null, residency: null, state: state);
            return;
        }
        var options = OptionsOf(render: mirror.Definition.Render?.FarProduct);

        HoldFarTier(options: options, residency: residency, state: state);
        if (Stopwatch.GetTimestamp() < state.RetryAt) { return; }
        // The product reads the residency until it is taken: one the sight judges, or one parked, is wanted meanwhile, so it
        // neither parks with its far tier unbaked nor stays parked while the product is owed.
        if (residency.Sighted || residency.IsParked) { residency.Want(consumer: instance, why: "far-product"); }
        // The product is taken from a settled residency whose far tier has landed only: one still bringing its meshes,
        // parked with its bake stopped, or holding a group under its far tier would leave out or coarsen what it owes.
        if (residency.IsParked || residency.MeshesArriving || (residency.Frame is not { } frame) || !residency.MeshPathBake.FarTierLanded()) { return; }
        var bake = residency.MeshPathBake;
        var inputs = SdfFarProduct.Take(bake: bake, frame: frame, options: options);

        if (inputs is null) { return; }

        var library = MeshLibrary;
        var identity = bake.Identity.Value;

        state.BuildingRevision = mirror.Document.Version;
        state.Building = Task.Run(function: () => SdfFarProduct.Build(identity: identity, inputs: inputs, library: library));
        m_farBuilds++;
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
            if (drawn) { continue; }
            m_retiredFarProducts.RemoveAt(index: at);
            product.Dispose();
        }
    }
    // Releases every product's claim, at the binder's end, after the residencies that drew them are gone.
    private void DisposeFarProducts() {
        foreach (var state in m_farProducts.Values) { Retire(state: state); }
        foreach (var product in m_retiredFarProducts) { product.Dispose(); }
        m_retiredFarProducts.Clear();
        m_farProducts.Clear();
    }
    private static SdfFarProductOptions OptionsOf(WorldFarProduct? render) => ((render is null)
        ? new SdfFarProductOptions()
        : new SdfFarProductOptions(Cell: render.Cell, MinimumSize: render.MinimumSize));
    private string DescribeFarProducts() {
        if (m_farProducts.Count == 0) { return $"far products: none, builds={m_farBuilds}"; }
        var lines = new List<string> { string.Create(provider: CultureInfo.InvariantCulture, handler: $"far products: {m_farProducts.Count}, builds={m_farBuilds} derived={m_farDerived} stored={m_farStored}") };

        foreach (var (instance, state) in m_farProducts.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)) {
            lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"  {instance}: version={state.Revision.Sequence} {(((object?)state.Product) ?? "none")}{((state.Building is null) ? string.Empty : " building")}{((state.Fault is null) ? string.Empty : $" fault={state.Fault}")}"));
        }
        return string.Join(separator: Environment.NewLine, values: lines);
    }
    private sealed class FarProductState {
        public SdfFarProduct? Product { get; set; }
        // The mirror of the world the source residency draws, whose document version the product is judged by.
        public WorldSessionMirror? Source { get; set; }
        // The residency whose bake holds the product's far demand (HoldFarTier), and whether the source is a residency
        // the presentation holds anyway rather than a sky view's own (FarSourceOf).
        public SdfWorldResidency? Held { get; set; }
        public bool Resident { get; set; }
        // The definition revision the product was built from, the one its build is building from, and the last one a
        // build finished for (whether or not it kept anything).
        public WorldDocumentVersion Revision { get; set; }
        public WorldDocumentVersion BuildingRevision { get; set; }
        public WorldDocumentVersion BuiltFor { get; set; }
        public Task<SdfFarProduct?>? Building { get; set; }
        public string? Fault { get; set; }
        // The wait after the account last refused the build's workspace, and the timestamp it ends at.
        public long RetrySeconds { get; set; }
        public long RetryAt { get; set; }
    }
}
