using Puck.Abstractions;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Jobs;
using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>The residency and the view of its frame one <c>sdf.world</c> instance renders.</summary>
/// <param name="Residency">The residency whose tables the instance's passes read.</param>
/// <param name="View">The view's index in the residency's frames (<see cref="SdfFrame.Views"/>).</param>
public readonly record struct SdfWorldView(SdfWorldResidency Residency, int View) {
    // Entry.Fit resolves the requested index before a picker, signature or recorder sees it.
    internal ref readonly SdfViewSnapshot SnapshotIn(SdfFrame frame) => ref frame.ViewAt(index: View);
}
/// <summary>
/// The <c>sdf.world</c> package's recorders: each instance of the package is a view of a residency's frame, run as the
/// package's fragment (<see cref="SdfWorldPackage.NativeFragment"/>) — the shadow
/// cascades, the mesh pass, the surface pass, shading, the sky and the composite into the view's color — every
/// pass recorded into its instance's submission with the barriers the planner planned, over scratch the instance
/// allocates once, counted by the residency (<see cref="SdfWorldResidency.CountsAt"/>). The host names the residency and
/// view each instance renders (<c>resolve</c>), and the package keeps every residency it has resolved or a recorder
/// holds: it starts their frames, asks them whether a view is unchanged, and tells them of a device loss.
/// <para>
/// A pass installs only once its residency's tables exist (its build waits for them), and the frame's preparation
/// (<see cref="PrepareRender"/>) submits the residency's upload before any pass records. The screens a view shows are its
/// instance's reads its graph binds to no version (<see cref="SamplesReads"/>): each pass binds the image of every
/// screen, the first taking its lease into the frame's lease list.
/// </para>
/// </summary>
public sealed partial class SdfWorldPasses : IRenderGraphPackageFactory {
    private readonly Func<string, SdfWorldView?> m_resolve;

    // Each instance the runtime asks about: the view it renders, resolved on the frame thread at most once a frame, and
    // its counter, whose revision moves when its passes cannot follow the resolved view. An entry stays while anything
    // holds it: a recorder of its passes (whose installed graph holds the entry as its counter, Entry.Recorders), a
    // residency it resolved, or a resolution this frame. One nothing holds is retired (BeginFrame), so the entries
    // follow the instances the runtime runs, not every instance a client has ever seen.
    private readonly Dictionary<string, Entry> m_entries = new(comparer: StringComparer.Ordinal);
    // The entries BeginFrame retires this frame.
    private readonly List<string> m_retiredEntries = [];
    // Guards the entries, which a pass's build reads on the thread pool.
    private readonly Lock m_gate = new();
    // Every residency an entry resolves or a recorder holds, with its holds.
    private readonly Dictionary<SdfWorldResidency, int> m_residencies = new(comparer: ReferenceEqualityComparer.Instance);
    // The frame the package started last, which each residency's frame is started for once.
    private long m_frame = 1;

    // The context the package's frame was started with, which a residency an instance first resolves this frame is
    // prepared with before the instance decides whether its passes follow it in place.
    private FrameContext m_context;
    // The cache and device a resolve pass was built from, which a residency a view follows into leases the resolve from.
    private OnDemandSource? m_onDemandSource;

    /// <summary>Initializes a new instance of the <see cref="SdfWorldPasses"/> class.</summary>
    /// <param name="resolve">Returns the view an instance renders, or <see langword="null"/> when the host renders no view
    /// of that name. It runs on the frame thread.</param>
    /// <param name="host">The residency whose frame the host's other residencies film, or <see langword="null"/>: the
    /// package holds it for its lifetime, so its frame is started and captured every frame whether or not any instance
    /// renders a view of it; it is prepared while a render or the sight wants it, and parks like any other residency
    /// when neither has for a while.</param>
    /// <exception cref="ArgumentNullException"><paramref name="resolve"/> is <see langword="null"/>.</exception>
    public SdfWorldPasses(Func<string, SdfWorldView?> resolve, SdfWorldResidency? host = null) {
        ArgumentNullException.ThrowIfNull(argument: resolve);

        m_resolve = resolve;
        m_host = host;

        if (host is not null) {
            Hold(residency: host);
            // The sight judges the host from its first frame (SdfWorldResidency.Want, which the presentation calls for
            // every residency a view it displays resolves to, and for what reads it), so whether it stays resident never
            // depends on the order its seats arrived in: one nothing displays or reads lets it go like any other world.
            host.JudgeBySight();
        }
    }

    // The residency whose capture places the frame's cameras, prepared first every frame (BeginFrame).
    private readonly SdfWorldResidency? m_host;

    /// <inheritdoc/>
    /// <remarks>A view's screens sample them.</remarks>
    public bool SamplesReads => true;

    /// <summary>Reads the installed view's temporal cycle without resolving or preparing the view.</summary>
    /// <param name="instance">The graph instance to inspect.</param>
    /// <returns>Its live jitter period and render count, or null before the temporal pass runs or while off.</returns>
    public (uint Period, uint Frames)? TemporalStatus(string instance) {
        lock (m_gate) {
            if (!m_entries.TryGetValue(key: instance, value: out var entry) || !entry.InstalledTemporal ||
                !entry.Temporal.Epoch.Temporal || (entry.Temporal.Frames == 0)) { return null; }
            return (entry.Temporal.Period, entry.Temporal.Frames);
        }
    }
    /// <summary>Describes every distinct residency this package holds, including views resolved after the host's bake.</summary>
    /// <param name="describe">The description of one residency, its lines in order; called under the package's gate, so
    /// it must not call back into this package.</param>
    /// <returns>The residencies' lines, one residency's after another's.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="describe"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<string> DescribeResidencies(Func<SdfWorldResidency, IEnumerable<string>> describe) {
        ArgumentNullException.ThrowIfNull(argument: describe);
        lock (m_gate) {
            var lines = new List<string>();

            foreach (var residency in m_residencies.Keys) {
                lines.AddRange(collection: describe(arg: residency));
            }
            return lines;
        }
    }
    /// <summary>Finds the first reported view residency still preparing or baking its geometry. A newly held view
    /// owes its first program before its GPU work has asked the bake for anything. Read on the host pump.</summary>
    /// <returns>The pending view residency, or <see langword="null"/> once all reported views settle.</returns>
    public SdfWorldResidency? FirstPendingViewBake(RenderGraphRuntime runtime) {
        ArgumentNullException.ThrowIfNull(runtime);
        lock (m_gate) {
            try {
                CollectReaders(readers: m_readers, runtime: runtime);
                foreach (var residency in m_readers) {
                    if (ReferenceEquals(objA: residency, objB: m_host)) { continue; }
                    if ((residency.SourceWaiting is not null) || residency.BakeUnsettled || residency.MeshPathBake.Filling) {
                        return residency;
                    }
                }
                return null;
            } finally {
                m_readers.Clear();
            }
        }
    }

    // The host asks on every pump. Keep only the set's storage between polls, never a released world.
    private readonly HashSet<SdfWorldResidency> m_readers = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Enumerates active residencies shown by the schedule or served in the background before a view reads them.</summary>
    public IReadOnlyList<SdfWorldResidency> ReadResidencies(RenderGraphRuntime runtime) {
        ArgumentNullException.ThrowIfNull(runtime);
        var readers = new HashSet<SdfWorldResidency>(comparer: ReferenceEqualityComparer.Instance);

        lock (m_gate) { CollectReaders(readers: readers, runtime: runtime); }
        return [.. readers];
    }

    private void CollectReaders(RenderGraphRuntime runtime, HashSet<SdfWorldResidency> readers) {
        if (runtime.Latest is { } schedule) {
            for (var index = 0; (index < schedule.Instances.Count); index++) {
                var row = schedule.Instances[index];

                if (row.Status is RenderGraphInstanceStatus.Unread or RenderGraphInstanceStatus.Unnamed) { continue; }
                if (!row.IsRoot && (row.LatestFrame < 0) && (row.Status == RenderGraphInstanceStatus.Waiting)) { continue; }
                if (m_entries.TryGetValue(key: row.Instance, value: out var entry) && (entry.Residency is { IsReleased: false, StandsParked: false } residency)) {
                    readers.Add(item: residency);
                }
            }
        }
        foreach (var residency in m_residencies.Keys) {
            if (residency.IsReleased || residency.StandsParked || residency.SightLetGo) { continue; }
            if (residency.OwesPreparation) { readers.Add(item: residency); }
        }
    }

    /// <summary>Lists held worlds without admitted work, separately from the geometry a wait fences.</summary>
    public IReadOnlyList<string> UnloadedWorlds() {
        lock (m_gate) {
            return [.. m_residencies.Keys.Where(predicate: static world => !world.HasAdmittedDemand)
                .Select(selector: static world => world.Name).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)];
        }
    }
    /// <summary>Names geometry still owed by any held residency with admitted demand, including
    /// an arrival no instance renders. Read on the host pump.</summary>
    /// <param name="runtime">The render graph with the latest schedule.</param>
    /// <returns>A pending residency's reason, or null when all required geometry is resident.</returns>
    public string? PendingMeshesIn(RenderGraphRuntime runtime) {
        ArgumentNullException.ThrowIfNull(runtime);
        if (runtime.Latest is null) { return "the render graph has no schedule"; }
        lock (m_gate) {
            foreach (var residency in m_residencies.Keys) {
                if (!residency.HasAdmittedDemand) { continue; }
                if ((residency.SourceWaiting is not null) || residency.BakeUnsettled || residency.MeshPathBake.Filling) {
                    return $"residency '{residency.Name}' is baking its admitted meshes";
                }
                if (residency.MeshResidencyPending is { } pending) { return $"residency '{residency.Name}': {pending}"; }
            }
        }
        return null;
    }
    /// <inheritdoc/>
    public string? WaitingOf(string instance) {
        lock (m_gate) {
            if (!m_entries.TryGetValue(key: instance, value: out var entry) || (entry.Residency is not { } residency)) { return null; }
            if (residency.MeshesPending) { return $"residency '{residency.Name}' is completing its meshes"; }
            return HeldOf(residency: residency);
        }
    }
    /// <inheritdoc/>
    /// <remarks>A view of a residency whose frame source waits on work off the frame's thread
    /// (<see cref="SdfWorldResidency.SourceWaiting"/>, a program still building), or that holds its frame for its lighting
    /// (<see cref="SdfWorldResidency.LightingPending"/>): the work runs on the pool or through the residency's background
    /// GPU work, which its staging drives (<see cref="SdfWorldResidency.Stage"/>), so a recording of the held frame would
    /// only take the GPU from it.</remarks>
    public string? WithheldOf(string instance, bool published) {
        lock (m_gate) {
            // A session can be read before its host films it. Keep the request pending without building passes
            // for another camera. Once resolved, the first recording still advances source and lighting work.
            if (!m_entries.TryGetValue(key: instance, value: out var entry) || (entry.View is not { Residency.IsReleased: false } view)) {
                return "the host has not resolved the requested SDF view";
            }
            return (published ? HeldOf(residency: view.Residency) : null);
        }
    }

    // The one reason a residency's views wait on work outside their recording: the frame source's first, then lighting.
    private static string? HeldOf(SdfWorldResidency residency) => ((residency.SourceWaiting is { } source)
        ? $"residency '{residency.Name}' holds its frame while {source}"
        : (residency.HoldingCut ? $"residency '{residency.Name}' keeps the previous image until the visible floors land"
        : ((residency.Waking is { } waking) ? $"residency '{residency.Name}' keeps its views' last images while {waking}" : LightingWaitOf(residency: residency))));
    // Names the part of the convergence still waited for (SdfMeshIrradiance.Convergence) while one stands.
    private static string? LightingWaitOf(SdfWorldResidency residency) => (residency.LightingPending
        ? ((residency.MeshIrradiance.Convergence is { Stage: not SdfMeshConvergenceStage.None } convergence)
            ? $"residency '{residency.Name}' is converging its probe lighting ({convergence}) and exposure"
            : $"residency '{residency.Name}' is converging its probe lighting and exposure")
        : null);

    /// <inheritdoc/>
    /// <remarks>The refusal of the residency the instance's view renders from (<see cref="SdfWorldResidency.Refusal"/>):
    /// its tables' build or its views kernel, refused by name, which only a change to what they are built from
    /// retries.</remarks>
    public string? RefusalOf(string instance) {
        lock (m_gate) {
            return ((m_entries.TryGetValue(
                key: instance,
                value: out var entry
            ) && (entry.Residency is { } residency))
                ? residency.Refusal
                : null);
        }
    }
    /// <inheritdoc/>
    /// <remarks>Awaits, holding no thread, until the instance's residency has built its tables, and holds the residency
    /// for the recorder.</remarks>
    public async ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var generation = context.Generation.Current;
        Entry? entry;

        lock (m_gate) {
            _ = m_entries.TryGetValue(
                key: context.Instance,
                value: out entry
            );
        }

        if (entry?.View is not { } view) { throw Pending(); }
        try { view.Residency.Retain(); } catch (ObjectDisposedException) when (view.Residency.IsReleased) { throw Pending(); }

        SdfWorldTables ready;

        try {
            // The pass's on-demand pipelines, once the tables exist. A node builds its passes only once the residency is
            // ready, after the whole up-front set, so a binned view's kernels, the largest of these, are leased earlier by
            // the residency while its frame waits on that set (BinnedViewsKernels), and this joins their translation.
            if (OnDemandKernelsOf(context: context) is { Length: > 0 } kernels) {
                var tables = await view.Residency.WaitTablesAsync(cancellationToken: cancellationToken).OnJobs();

                Volatile.Write(location: ref m_onDemandSource, value: new OnDemandSource(Cache: context.Pipelines, Device: context.Device));
                await tables.Pipelines.BuildOnDemandAsync(cache: context.Pipelines, device: context.Device, kernels: kernels, cancellationToken: cancellationToken).OnJobs();
            }
            ready = await view.Residency.WaitReadyTablesAsync(cancellationToken: cancellationToken).OnJobs();
            // A late build can outlive its binding or its delivery span. Never install passes for a departed
            // residency. A camera moving within the same residency is fitted again before recording.
            if ((generation != context.Generation.Current) || !ReferenceEquals(objA: entry.View?.Residency, objB: view.Residency)) { throw Pending(); }
        } catch {
            view.Residency.Release();
            throw;
        }
        return new Built(tables: ready, view: view);

        RenderGraphPackagePendingException Pending() => new(message: $"Instance '{context.Instance}' awaits its host's SDF view.");
    }

    // Whether a views pass shades in bins: its fragment gave it the filter record to read (SdfWorldPackage.WithBins).
    internal static bool ShadesInBins(RenderGraphPackageRecorderContext context) =>
        ((context.Part == SdfWorldPackage.Parts.Views) &&
            context.Inputs.Any(predicate: static input => input.Name.EndsWith(comparisonType: StringComparison.Ordinal, value: FilterSuffix)));

    private static readonly string FilterSuffix = RenderGraphPackageFragment.Spliced(name: SdfWorldPackage.Parts.Filter, pass: string.Empty);

    // The on-demand pipelines a pass records with (SdfWorldPipelines.AcquiredOnDemand), which its build waits for.
    private static SdfKernel[] OnDemandKernelsOf(RenderGraphPackageRecorderContext context) => context.Part switch {
        SdfWorldPackage.Resolve => [SdfResolveRecorder.KernelOf(context: context)],
        SdfWorldPackage.Parts.ViewsReflections => [SdfKernel.ViewsReflectionsTiles, SdfKernel.ViewsReflections, SdfKernel.ViewsReflectionsAnswer],
        SdfWorldPackage.Parts.ViewsFilter => [SdfKernel.ViewsFilter],
        SdfWorldPackage.Parts.ViewsBins => [SdfKernel.ViewsBins],
        SdfWorldPackage.Parts.Field => [SdfKernel.FieldView],
        SdfWorldPackage.Parts.Views when ShadesInBins(context: context) => [.. BinnedViewsKernels],
        _ => [],
    };

    /// <summary>The on-demand kernels a views pass that shades in bins records with: the binned shade kernel, which
    /// interprets the programs no specialization covers yet, and its plain counterpart. A residency whose frame waits on its
    /// up-front set leases them early (<see cref="SdfWorldResidency"/>), since the pass's build asks for them only once the
    /// residency is ready.</summary>
    internal static IReadOnlyList<SdfKernel> BinnedViewsKernels { get; } = [SdfKernel.ViewsShade, SdfKernel.ViewsShadePlain];

    /// <inheritdoc/>
    public IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: groups);

        var objects = ((built as Built) ?? throw new ArgumentException(message: "An sdf.world pass is created from its own build.", paramName: nameof(built)));
        var view = objects.Take();
        // The recorders lay out their sets against the build's tables, never the residency's current ones, which a park
        // since the build has given back.
        var tables = objects.Tables;

        Hold(residency: view.Residency);

        IRenderGraphPackageRecorder recorder;

        try {
            recorder = (((context.Part == SdfWorldPackage.Display) || (context.Part?.StartsWith(comparisonType: StringComparison.Ordinal, value: "bloom-") == true))
                ? new SdfOpticsRecorder(context: context, groups: groups, owner: this, tables: tables, view: view)
                : ((context.Part == SdfWorldPackage.Resolve)
                    ? new SdfResolveRecorder(context: context, groups: groups, owner: this, tables: tables, view: view)
                    : ((context.Part is SdfWorldPackage.Parts.Sky or SdfWorldPackage.Parts.Composite or SdfWorldPackage.Parts.CompositeSurvey)
                        ? new SdfSkyRecorder(context: context, groups: groups, owner: this, tables: tables, view: view)
                        : ((context.Part == SdfWorldPackage.Parts.GlassShade)
                            ? new SdfGlassRecorder(context: context, groups: groups, owner: this, tables: tables, view: view)
                            : ((context.Part is SdfWorldPackage.Parts.GlassClear or SdfWorldPackage.Parts.GlassTiles)
                                ? new SdfGlassTilesRecorder(context: context, groups: groups, owner: this, tables: tables, view: view)
                                : new SdfWorldPassRecorder(context: context, groups: groups, owner: this, tables: tables, view: view))))));
        } catch {
            Leave(view: view);

            throw;
        }
        // The recorder holds its instance's entry until it leaves its view (Leave), so the entry outlives no recorder and
        // retires once none is left (BeginFrame).
        var created = EntryOf(instance: context.Instance);

        created.Recorders++;
        // Another node's generation is a fresh cell: nothing the entry kept for the earlier node is kept for this one. The
        // first node adopts the entry as it stands, since nothing has recorded into it yet.
        if (!ReferenceEquals(objA: created.Generation, objB: context.Generation)) {
            created.Stamp = ((created.Generation is null) ? context.Generation.Current : -1L);
            created.Generation = context.Generation;
        }

        return recorder;
    }
    /// <inheritdoc/>
    public IShaderPipelineStorageCounter? CounterOf(string instance) => Refresh(instance: instance);
    /// <summary>Gets the presentation-only picker of one view instance. Requests and results belong to the presentation thread.</summary>
    /// <param name="instance">The view instance name.</param>
    /// <returns>The shared picker used by hover and editor clients.</returns>
    public SdfWorldPicker PickerOf(string instance) => Refresh(instance: instance).Picker;
    /// <summary>A dedicated asynchronous witness sampler; never replaces the pointer or console pick.</summary>
    /// <param name="instance">The rendered view instance.</param>
    /// <returns>The view's diagnostic sampler.</returns>
    public SdfWorldPicker DiagnosticPickerOf(string instance) => Refresh(instance: instance).DiagnosticPicker;
    /// <summary>Returns completed evidence that a consumer's depth hides a whole portal slab. Unknown or changed
    /// camera/slab observations retain demand; the result is presentation-only and arrives after its GPU fence.</summary>
    /// <param name="instance">The consumer view.</param>
    /// <param name="screen">The screen index in that consumer's world.</param>
    /// <param name="camera">The consumer's current composed camera.</param>
    /// <param name="center">The slab center.</param>
    /// <param name="halfX">The slab's horizontal half axis.</param>
    /// <param name="halfY">The slab's vertical half axis.</param>
    /// <param name="halfZ">The slab's depth half axis.</param>
    /// <returns>Whether a completed pyramid test hides the slab.</returns>
    public bool PortalOccluded(string instance, int screen, in Puck.Abstractions.Cameras.CameraSnapshot camera,
        System.Numerics.Vector3 center, System.Numerics.Vector3 halfX, System.Numerics.Vector3 halfY, System.Numerics.Vector3 halfZ) {
        if (!m_entries.TryGetValue(key: instance, value: out var entry) || (entry.Residency is not { IsReleased: false }) ||
            ((entry.Generation is { } generation) && (generation.Current != entry.Stamp))) { return false; }
        var query = new SdfPortalSight.Query(Camera: camera, Center: center, HalfX: halfX, HalfY: halfY, HalfZ: halfZ);

        entry.PortalSight.Request(query: in query, screen: screen);
        return entry.PortalSight.Occluded(query: in query, screen: screen);
    }

    internal SdfPortalSight PortalSightOf(string instance) => Refresh(instance: instance).PortalSight;
    internal SdfShadeLightPool LightPoolOf(string instance) => Refresh(instance: instance).LightPool;

    internal ulong DrawThinningFrame => unchecked((ulong)m_frame);

    /// <summary>Finds the picker of an instance whose SDF package the runtime has requested.</summary>
    /// <param name="instance">The rendered instance name.</param>
    /// <returns>The picker, or null when no SDF package is registered for the instance.</returns>
    public SdfWorldPicker? FindPicker(string instance) => (m_entries.ContainsKey(key: instance)
        ? Refresh(instance: instance).Picker
        : null);
    /// <inheritdoc/>
    /// <remarks>An instance stands only while a render taken now would feed its passes the temporal inputs its latest
    /// render fed them (<see cref="SdfTemporalHistory.Stands"/>): a sample jittered for a converging capture renders
    /// once more at the pixel center, the <c>motion</c> view renders until its previous view and previous poses
    /// settle, and a temporally resolved view renders one jitter period after its inputs or sample grid last changed, then
    /// stands converged. A view whose installed graph is not the one its temporal ask selects renders, and so does a
    /// temporal view shown again after frames nothing showed it (<paramref name="unreadFrames"/>), whose epoch starts
    /// anew. A view that samples another instance's image (a screen's source, an infinity image) stands only while each
    /// image stands with the publication its latest render sampled (<paramref name="reads"/>), so a still screen in a
    /// still view renders nothing.</remarks>
    public bool IsUnchanged(string instance, long unreadFrames, in FrameContext context, in RenderGraphReadStands reads) {
        var entry = Refresh(instance: instance);

        entry.UnreadFrames = unreadFrames;
        // A parked residency's view stands on the image it last rendered while that image is of the view it resolves at
        // the scale it asks; anything else renders, which wakes the residency (SdfWorldResidency.Stage).
        if (entry.View is { Residency.StandsParked: true }) {
            return ((entry.RenderedBindings == entry.Bindings) && (entry.RenderedScale == entry.CurrentScale));
        }
        if ((entry.Residency is not { } residency) || !residency.Prepare(context: in context) ||
            residency.MeshPathBake.DrawsPending || (residency.SourceWaiting is not null) ||
            (residency.Frame is not { EnableCadenceGate: true }) || (residency.Tables is not { } tables)) { return false; }

        entry.Fit();
        if (entry.View is not { } view) { return false; }
        UpdateSurfaceInputs(entry: entry, instance: instance, tables: tables, view: view, displayHertz: context.DisplayHertz);
        entry.ObserveDrawn(tables: tables);

        return (
            // A still view must get another upload to replace a missing layer and finish its redraw.
            tables.ShadowsStand &&
            !entry.Picker.Pending &&
            !entry.DiagnosticPicker.Pending &&
            (entry.RenderedBindings == entry.Bindings) &&
            (entry.RenderedScale == entry.CurrentScale) &&
            (entry.InstalledTemporal == entry.RequestsTemporal) &&
            PassesStand(entry: entry, reads: in reads, tables: tables, view: view) &&
            entry.Temporal.Stands(
                // Asked before any pass of the frame records, so no upload has advanced the tables this frame: the poses
                // the instance's scope holds now are the previous poses of a render taken this frame.
                epoch: EpochOf(
                    debug: tables.PassValues.DebugMode,
                    entry: entry,
                    height: entry.Temporal.Epoch.Height,
                    temporal: entry.InstalledTemporal,
                    unread: unreadFrames,
                    view: view,
                    width: entry.Temporal.Epoch.Width
                ),
                previousPoses: PosesOf(entry: entry, tables: tables).Poses,
                frame: m_frame
            )
        );
    }
    /// <inheritdoc/>
    public void BeginConvergence(string instance, RenderGraphConvergence convergence) {
        ArgumentNullException.ThrowIfNull(argument: convergence);

        var entry = Refresh(instance: instance);

        entry.Convergence = convergence;
        m_convergenceRunning = true;
        // An ordinary capture observes the next normal temporal sample. Explicit convergence starts a new sequence,
        // and retained tainted history must be discarded before a filled source can serve any capture.
        if (convergence.IsActive) {
            entry.Temporal.Reset();
        }
        _ = DiscardTaintedState(instance: instance);
        entry.Residency?.BeginConvergence(request: convergence.Request);
    }

    // Prepares an instance's history once a frame, after its residency's upload for the frame: the tables then hold this
    // render's poses as current and the preceding upload's as previous, which the instance reads as its own scope's
    // (PosesOf), so only a draw its view can show moving breaks its history. Temporal names whether the recording pass belongs
    // to the temporal fragment, which every pass of one installed graph agrees on; unread is the instance's unread frames
    // the recording carries; tables are the ones the recording staged (SdfWorldResidency.Staged).
    internal SdfTemporalHistory TemporalOf(string instance, SdfWorldTables tables, SdfWorldView view, uint width, uint height, int debug, bool temporal, long unread, uint renderWidth = 0, uint renderHeight = 0) {
        var entry = Refresh(instance: instance);

        if (entry.TemporalFrame != m_frame) {
            entry.TemporalFrame = m_frame;
            entry.InstalledTemporal = temporal;
            var poses = PosesOf(entry: entry, tables: tables);

            var frame = view.Residency.Frame!;
            var bends = frame.HasMeshBend;

            entry.Temporal.Prepare(
                camera: view.SnapshotIn(frame: view.Residency.Frame!).Camera,
                counted: ((entry.Convergence is { IsActive: true } convergence) ? convergence.Samples : null),
                currentPoses: poses.Poses,
                held: view.Residency.HoldsFrame,
                epoch: EpochOf(
                    debug: debug,
                    entry: entry,
                    height: height,
                    temporal: temporal,
                    unread: unread,
                    view: view,
                    width: width
                ),
                previousPoses: poses.PreviousPoses,
                renderHeight: renderHeight,
                renderWidth: renderWidth,
                time: frame.Time,
                flowClock: (bends ? SdfFrameBlock.FlowClockOf(frame: frame) : 0f),
                flowLanes: (bends ? SdfFrameBlock.WorldLanesOf(frame: frame) : default)
            );
        }
        return entry.Temporal;
    }

    private static SdfTemporalEpoch EpochOf(Entry entry, SdfWorldView view, uint width, uint height, int debug, bool temporal, long unread) {
        ref readonly var snapshot = ref view.SnapshotIn(frame: view.Residency.Frame!);

        return new SdfTemporalEpoch(
            Binding: entry.Bindings,
            // The ceiling the graph is allocated at: a ceiling asked below it moves the grid, which keeps history as the
            // dynamic resolution's grid does (SdfTemporalHistory.Prepare).
            Ceiling: ((float)entry.AllocatedCeiling),
            Cut: snapshot.CutRevision,
            Debug: (DebugViewModes.PreservesScene(mode: debug) ? 0 : debug),
            Enabled: (temporal || (entry.Convergence is { IsActive: true })),
            Height: height,
            // The fitted view also selects the exposure the pass block reads.
            LightScale: view.Residency.Exposures.LightScaleOf(view: view.View),
            Temporal: temporal,
            Unread: unread,
            ViewsRate: ((temporal && (view.Residency.Frame?.Settings.ViewsRate is { Interval: > 1 } rate)) ? rate : null),
            Width: width
        );
    }

    // The composite and the optical tail can each submit without the other. All decisions precede submission.
    internal void MarkRendered(string instance, in SdfWorldView view) {
        if (
            m_entries.TryGetValue(
                key: instance,
                value: out var entry
            ) &&
            (entry.View == view) && (entry.SubmittedFrame != m_frame) && (entry.CadenceFrame == m_frame) &&
            (view.Residency.Tables is { } tables)
        ) {
            (entry.Submitted, entry.Recording) = (entry.Recording, entry.Submitted);
            entry.SubmittedFrame = m_frame;
            entry.RenderedScope = PosesOf(entry: entry, tables: tables);
            entry.RenderedBindings = entry.Bindings;
            entry.RenderedScale = entry.CurrentScale;
            lock (m_imageWindowsGate) { entry.RenderedWindow = m_imageWindows.GetValueOrDefault(key: instance); }
            if (entry.SampleRenderedFrame == m_frame) { entry.Temporal.Rendered(); }
        }
    }

    /// <summary>Returns whether an instance's passes have rendered the view it resolves: false from the frame it resolves
    /// another until its passes record that one, whether they follow it in place or rebuild against it.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns><see langword="true"/> when the instance's latest render is of the view it resolves.</returns>
    public bool HasRenderedResolvedView(string instance) {
        lock (m_gate) {
            return (
                m_entries.TryGetValue(
                    key: instance,
                    value: out var entry
                ) &&
                (entry.RenderedBindings == entry.Bindings)
            );
        }
    }
    /// <summary>Returns the view an instance resolves this frame, which its passes follow in place when possible.</summary>
    public SdfWorldView? ViewOf(string instance) => Refresh(instance: instance).View;
    /// <inheritdoc/>
    public IReadOnlyList<RenderGraphRuntimeInput> InputsOf(string instance) =>
        (((ViewOf(instance: instance) is { } view) && m_environmentNames.TryGetValue(key: view.Residency, value: out var source)) ? source.Inputs : []);
    /// <inheritdoc/>
    /// <remarks>Clears the instance's picks, restarts its temporal history, forgets its view's metered exposure and marks
    /// its view unrendered, so it cannot stand for a frame until its passes render again. The entry's own generation
    /// stamp does the same at its next use (<see cref="Refresh"/>) if this call is missed.</remarks>
    public void DropGeneration(string instance, long generation) {
        if (m_entries.TryGetValue(key: instance, value: out var entry) && (entry.Stamp <= generation)) {
            ForgetRetained(entry: entry);
        }
    }

    // Drops everything an instance's entry kept from one recording to the next: its picks, temporal history, taint,
    // rendered binding and its view's metered exposure. The entry is a generation-owned cell: what it holds is the
    // instance's for the generation it is stamped with, and nothing of it survives into another.
    private static void ForgetRetained(Entry entry) {
        entry.PortalSight.Forget();
        entry.RenderedWindow = default;
        entry.Picker.Clear();
        entry.DiagnosticPicker.Clear();
        entry.Temporal.Reset();
        entry.TemporalFrame = -1;
        entry.RenderedBindings = -1;
        entry.Submitted.Clear();
        entry.RenderedScope = null;
        entry.HistoryTainted = false;
        entry.TaintedNow = false;
        entry.TaintCause = null;
        if ((entry.View is { } view) && (view.Residency.Frame is not null)) {
            view.Residency.Exposures.Forget(view: view.View);
        }
        entry.Stamp = (entry.Generation?.Current ?? 0L);
    }

    /// <inheritdoc/>
    /// <remarks>Discards every instance's temporal history: rebuilt tables number their pose revisions afresh.</remarks>
    public void OnDeviceLost() {
        ShadeReleases.DeviceLost();
        foreach (var entry in m_entries.Values) {
            entry.Picker.Clear();
            entry.DiagnosticPicker.Clear();
            entry.Temporal.Reset();
        }
        foreach (var residency in m_residencies.Keys) {
            residency.OnDeviceLost();
        }
    }
    /// <inheritdoc/>
    /// <remarks>Gives back the holds of instances whose residency its host has released, serves every held residency's
    /// upkeep whether or not anything reads it this frame (<see cref="SdfWorldResidency.Upkeep"/>), starts every held
    /// residency's frame, and captures the host residency's frame, whose capture places the cameras and windows the
    /// frame's roots and footprints name, then the minimum of the residencies that owe one
    /// (<see cref="SdfWorldResidency.OwesPreparation"/>): on a frame that rates views
    /// (<see cref="SdfUpdateRates.Views"/>, no locked tick, no converging capture, a host paced to a display) one
    /// residency, the one that has gone longest past the slowest tier's period without a capture, so the worlds nothing
    /// shows cost a frame at most one capture; on any other frame every owed residency. A residency whose packed frame a
    /// reader refused (<see cref="SdfWorldResidency.PackRefused"/>) is served on every frame. Each residency the minimum serves
    /// is staged once the frame's packs are done (<see cref="ReadsPrepared"/>), and so is the host while it owes its
    /// minimum, whether or not a view renders it. Every other residency is
    /// prepared only for an instance the frame reads (<see cref="PrepareRead"/>), or when a recording or a new binding
    /// reaches it.</remarks>
    public void BeginFrame(in FrameContext context, JobPool? jobs = null) {
        m_context = context;
        ShadeReleases.BeginFrame();

        foreach (var residency in m_residencies.Keys) { residency.PickPending = false; }
        foreach (var (instance, entry) in m_entries) {
            if ((entry.Residency is { } owner) && (entry.Picker.Pending || entry.DiagnosticPicker.Pending)) {
                owner.PickPending = true;
            }
            if (entry.Residency is { IsReleased: true } released) {
                Unhold(residency: released);
                entry.Residency = null;
            }
            if ((entry.Residency is null) && (entry.Recorders == 0) && (entry.Frame < m_frame) && (entry.Convergence is null or { Request.Completion.IsCompleted: true })) {
                m_retiredEntries.Add(item: instance);
            }
        }
        if (m_retiredEntries.Count > 0) {
            lock (m_gate) {
                foreach (var instance in m_retiredEntries) { _ = m_entries.Remove(key: instance); }
            }
            lock (m_imageWindowsGate) {
                foreach (var instance in m_retiredEntries) { _ = m_imageWindows.Remove(key: instance); }
            }
            m_retiredEntries.Clear();
        }

        // Sync the presenting session's active parking timings from the host frame before upkeep or parking reads them,
        // so a device-table change reaches already-parked residencies too.
        if (m_host?.Frame is { } hostFrame) {
            foreach (var residency in m_residencies.Keys) {
                residency.ApplyParking(parking: hostFrame.Settings.Parking);
            }
        }

        // Each residency's background GPU work answers what completed and submits more against its latest upload, before
        // any residency prepares a frame that moves what that upload's World set binds.
        foreach (var residency in m_residencies.Keys) {
            residency.Upkeep();
        }

        m_frame++;
        m_drive.Begin();

        // A routed residency captures its host while preparing, so every residency starts before any is prepared.
        foreach (var residency in m_residencies.Keys) {
            if (!residency.IsReleased) {
                Begin(residency: residency);
            }
        }
        SdfCaptureWork.ProcessWork.Add(kind: SdfCaptureWork.Held, amount: m_residencies.Count);
        // Parking reads the wants up to the last frame's; this frame's are made when the host's capture places the views
        // (the presentation's sight walk), after which a parked residency they want builds its tables below.
        ParkUnobserved();
        // A frame that ended before its readers were all prepared leaves captures of its own behind.
        m_approaches.Clear();
        m_packsPending.Clear();
        m_capturesPending.Clear();
        m_captureReaders.Clear();
        if (m_host is { IsReleased: false } host) {
            using (HostFrameWork.Attribute(cause: HostPrepareCause.Host)) { CaptureForPack(context: in context, residency: host); }
        }
        ResolveArrivals();
        // A parked residency the sight wanted, or a render asked for, builds its tables this frame whether or not anything
        // reads it, so its world and lighting stand before its glass is seen.
        using (HostFrameWork.Attribute(cause: HostPrepareCause.Wake)) {
            foreach (var residency in m_residencies.Keys) {
                if (residency is { IsReleased: false, IsParked: true, StandsParked: false }) { CaptureForPack(context: in context, residency: residency); }
            }
        }
        // A residency's minimum, after the host has placed the cameras its routes read: meshes arriving or lighting
        // settling is served whatever reads it. A residency a reader of this frame asks for is prepared for that reader
        // whether or not the minimum reached it.
        var rate = PresentationRate.Of(context: in context);
        var rated = (rate.IsPaced && (m_host?.Frame is { TickLocked: false, ConvergesLighting: false } shown) && shown.UpdateRates.HasFlag(flag: SdfUpdateRates.Views));
        var slowest = SdfUpdateRateTiers.Tiers[^1];
        SdfWorldResidency? due = null;
        var waited = 0d;
        var servingMinimum = false;
        var held = 0;

        m_minimumServed.Clear();
        foreach (var residency in m_residencies.Keys) {
            if (residency.IsReleased || ReferenceEquals(objA: residency, objB: m_host)) { continue; }
            if (residency.ArrivalDemand && !residency.StandsParked) {
                using (HostFrameWork.Attribute(cause: HostPrepareCause.Minimum)) { CaptureForPack(context: in context, residency: residency); }
                m_minimumServed.Add(item: residency);
                continue;
            }
            if (!residency.OwesPreparation) { continue; }
            // A residency whose packed frame a reader refused is withheld from that reader until its replacement is packed,
            // so it is not left waiting for its turn.
            if (!rated || residency.PackRefused || residency.OwesUpload) {
                SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.Minimum);
                using (HostFrameWork.Attribute(cause: HostPrepareCause.Minimum)) { _ = residency.Prepare(context: in context); }
                m_minimumServed.Add(item: residency);
                continue;
            }
            held++;

            var since = residency.SecondsSinceCapture;

            var minimum = (residency.Minimum != SdfResidencyMinimum.None);

            if (((minimum == servingMinimum) ? (since > waited) : minimum) && !SdfUpdateRateTiers.Holds(elapsedSeconds: since, frameSeconds: context.FrameDeltaSeconds, hertz: slowest, rate: rate)) {
                due = residency;
                servingMinimum = minimum;
                waited = since;
            }
        }
        if (due is not null) {
            held--;
            SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.Minimum);
            using (HostFrameWork.Attribute(cause: HostPrepareCause.Minimum)) { CaptureForPack(context: in context, residency: due); }
            m_minimumServed.Add(item: due);
        }
        SdfCaptureWork.ProcessWork.Add(amount: held, kind: SdfCaptureWork.MinimumHeld);
        // The host was captured above and packs below whatever reads it, but a host no view renders this frame (one the
        // sight woke ahead of a window onto it) is staged only as the minimum, so its bake and lighting bind their work.
        if (m_host is { IsReleased: false, OwesPreparation: true } owed) { m_minimumServed.Add(item: owed); }
        // The host's pack needs nothing the readers' rounds resolve: its screens' sources were published before the frame
        // and its views were filmed with its capture. So it begins here and runs as the frame's offload on a worker beside
        // the rounds, and the frame's pack (ReadsPrepared) joins it.
        if ((jobs is { Serial: false }) && (m_host is { IsReleased: false } packed) && packed.BeginPack(context: in context, jobs: jobs)) {
            _ = packed.PackAhead(jobs: jobs);
        }
    }

    // The selector persists even when the last tables park. It alone decides
    // forced releases and recovery. With room, the oldest unseen world can
    // park on its ordinary idle or out-of-sight timer. A routed seat protects
    // the world it now occupies, which can differ from the capturing host.
    private SdfResidencySelector? m_selector;

    private void ParkUnobserved() {
        SdfWorldTables? live = null;

        foreach (var residency in m_residencies.Keys) {
            if (residency.Tables is { } tables) { live = tables; break; }
        }
        if (live is not null) { m_selector = live.Grant.Selector; }
        if ((m_selector is null) || m_selector.RelievePressure(worlds: m_residencies.Keys, retiring: (live?.PendingRetiredBytes ?? 0L)) || (live is null)) { return; }
        SdfWorldResidency? candidate = null;
        var longest = 0d;

        foreach (var residency in m_residencies.Keys) {
            if (residency.IsReleased || residency.MeshPathBake.HasSharedDemand || (residency.Tables is null)) { continue; }

            // A world the sight has let go (SdfWorldResidency.SightLetGo) is behind glass no rendering view sees or is led
            // to: nothing will show it before a view's approach wants it again, which wakes it, so it parks on the pressed
            // wait whatever the pool holds, its arrival included (it owes no preparation, so its bake waits for the wake).
            if (residency.UnusedPrediction && residency.CanParkForPressure) {
                candidate = residency;
                longest = residency.UnobservedSeconds();
                break;
            }
            var letGo = residency.SightLetGo;

            // A world still making its arrival is not parked for idleness alone: a park stops its bake (a parked residency
            // owes no preparation), so the glance that comes for it would find holes. Pressure parks it all the same.
            if (residency.Occupied || (!letGo && residency.MeshesFirstArriving)) { continue; }

            var wait = (letGo ? residency.PressedParkAfter : residency.Parking.IdleSeconds);

            if (wait <= 0d) { continue; }

            var unobserved = residency.UnobservedSeconds();

            if ((unobserved >= wait) && (unobserved > longest)) {
                candidate = residency;
                longest = unobserved;
            }
        }
        if (candidate is null) { return; }

        var parked = candidate.ParkableBytes;

        if (candidate.Park()) {
            // A park hands the residency's tables to the device's retirement: named on stderr, so a frame that pays for the
            // release can be read against it.
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"[sdf.residency] park residency={candidate.Name} why={(candidate.UnusedPrediction ? "turn-away" : (candidate.SightLetGo ? "let-go" : "idle"))} unobserved={longest:0.0}s device-bytes={parked}"));
        }
    }

    // The residencies a reader or the minimum captured this frame whose frames are not packed yet (CaptureForPack),
    // packed together once the frame's readers are all known (ReadsPrepared).
    private readonly List<SdfWorldResidency> m_packsPending = [];
    private readonly List<SdfWorldResidency> m_capturesPending = [];
    private readonly List<Entry> m_captureReaders = [];
    private readonly HashSet<object> m_captureDomains = new(comparer: ReferenceEqualityComparer.Instance);

    // Captures a residency's frame for a reader and leaves its packing to ReadsPrepared, so the frame's residencies pack
    // side by side. A caller that needs the packed frame before then prepares the residency itself
    // (SdfWorldResidency.Prepare), which ReadsPrepared then finds done.
    private void CaptureForPack(SdfWorldResidency residency, in FrameContext context) {
        _ = residency.HostFrame(context: in context);
        if (!m_packsPending.Contains(item: residency)) { m_packsPending.Add(item: residency); }
    }

    internal void CaptureForReader(SdfWorldResidency residency, in FrameContext context) {
        if (m_packsPending.Contains(item: residency)) { return; }
        if ((residency.CapturePackingDomain is null) || (m_host?.Frame is not { TickLocked: false, ConvergesLighting: false })) {
            CaptureForPack(context: in context, residency: residency);
        } else {
            m_capturesPending.Add(item: residency);
            m_packsPending.Add(item: residency);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Resolves the instance's view and captures its residency's frame (a routed residency its host's first),
    /// once a frame whichever reader asks first; the frame is packed with the frame's other residencies'
    /// (<see cref="ReadsPrepared"/>).</remarks>
    public void PrepareRead(string instance, in FrameContext context) {
        var entry = Refresh(instance: instance);

        if (entry.View is not { } view) { return; }
        var residency = view.Residency;

        Begin(residency: residency);
        // A world behind glass is observed by the sight (SdfWorldResidency.Want), since its image is read every frame a
        // consumer binds it, and a parked one stands on its views' last images until a render or the sight wakes it.
        if (!residency.Sighted) { residency.Observe(reader: instance); }
        if (residency.StandsParked) { return; }
        CaptureForReader(context: in context, residency: residency);
        // Synchronous filming also assigns view indices during capture. Resolve
        // those readers again after the round, before a recorder sees a slot.
        m_captureReaders.Add(item: entry);
    }
    /// <inheritdoc/>
    public void ReadRoundPrepared(in FrameContext context, JobPool? jobs) {
        var fork = m_captureFork;
        var independent = true;

        try {
            foreach (var residency in m_capturesPending) {
                if (residency.IsReleased || !residency.BeginCapturePacking(context: in context)) { continue; }
                independent &= m_captureDomains.Add(item: residency.CapturePackingDomain!);
                fork.Add(residency: residency);
            }
            // A shared mirror can have mutable presentation caches. A round with overlapping domains packs in
            // request order on this thread. Independent packers read the presentation latched before the fork.
            fork.Run(jobs: (independent ? jobs : null));
            fork.Each(action: static residency => residency.EndCapturePacking());
            // Camera filming can change the view index. The residency identity was sufficient to collect the
            // capture, and the first schedule or recording lookup resolves the indices after cameras publish.
            foreach (var entry in m_captureReaders) { entry.Frame = -1; }
        } finally {
            fork.Clear();
            m_captureDomains.Clear();
            m_capturesPending.Clear();
            m_captureReaders.Clear();
        }
    }
    /// <inheritdoc/>
    /// <remarks>Packs every residency a reader or the minimum captured this frame. Each one's preparation begins and
    /// ends on the frame thread, in the order the residencies were captured; between the two, the residencies whose
    /// frames may pack beside others (<see cref="SdfWorldResidency.PacksBeside"/>) pack as the partitions of one fork of
    /// the pool's frame class, one residency a partition, and the rest pack here in turn. A partition touches only its
    /// own residency (<see cref="SdfWorldResidency.RunPack"/>), so the residencies' packed state is the same whichever
    /// thread ran each. Then stages every residency the frame's minimum served (<see cref="StageMinimum"/>), every one
    /// whose binding or program waits on an upload (<see cref="StageOwedUploads"/>), and one
    /// residency while the shared mesh region owes copies only an upload carries (<see cref="StageOwedCopies"/>).</remarks>
    public void ReadsPrepared(in FrameContext context, JobPool? jobs) {
        Span<long> marks = stackalloc long[(ReadsPreparedSteps.Length + 1)];
        var packs = m_packsPending.Count;

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (packs > 0) { PackPending(context: in context, jobs: jobs); }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        StageMinimum(context: in context, jobs: jobs);
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        StageOwedUploads(context: in context);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        StageOwedCopies(context: in context);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_drive.Run();
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: ReadsPreparedSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long frame", countName: "residencies", count: packs);
    }

    // The parts of the frame's pack its diagnostic line names: the residencies' packs, staging the minimum's residencies,
    // their owed uploads and the region's owed copies.
    private static readonly string[] ReadsPreparedSteps = ["packs", "minimum", "uploads", "copies", "drive"];
    // Withheld uploads have all reached the queue. A single wait now serves the work of every
    // held residency, including one whose pipeline wait caused its pack to submit before staging.
    private readonly SdfGpuWork.DriveBatch m_drive = new();
    // The residencies BeginFrame's minimum served this frame (SdfWorldResidency.OwesPreparation), staged once the packs
    // are done (StageMinimum).
    private readonly List<SdfWorldResidency> m_minimumServed = [];

    // Invariant: a residency whose meshes are arriving or whose lighting is settling gets background GPU turns whether or
    // not any view renders it, unless the sight has let it go (SdfWorldResidency.OwesPreparation), when it waits parked
    // for the approach that wants it again. Its bake samples and its probes trace only against an upload whose World set
    // binds the program the bake meshes (SdfWorldTables.BindsBackgroundWork), and a pack alone moves what that set binds
    // without uploading it, so a residency the minimum only packed (a routed scene seen through a sky or a portal, a world no
    // view shows yet) never bound its work and never sampled. Enforced here, for every residency the minimum serves:
    // each is staged (SdfWorldResidency.Stage, its upload submitted and its work pumped) after the packs and before any
    // render is scheduled, so its upload reaches the queue ahead of every view of the frame, as the shared mesh region's
    // owed copies require. Between minimums, each frame's upkeep (SdfWorldResidency.Upkeep) pumps the work against that
    // upload while no pack has moved its binding. A render later in the frame finds the residency staged.
    private void StageMinimum(in FrameContext context, JobPool? jobs) {
        var beside = ((jobs is { Serial: false }) && (m_minimumServed.Count > 1));
        using var cause = HostFrameWork.Attribute(cause: HostPrepareCause.Minimum);

        try {
            foreach (var residency in m_minimumServed) {
                if (residency is not { IsReleased: false, IsParked: false }) { continue; }
                if (beside && residency.BeginStage(context: in context)) {
                    m_stageFork.Add(residency: residency);
                    continue;
                }
                // A locked or withheld frame must submit in place. Finish the preceding run before it,
                // keeping upload order even when an early stage carries the shared mesh region's copies.
                if (beside) { SubmitStages(jobs: jobs); }
                _ = residency.Stage(context: in context);
            }
            if (beside) { SubmitStages(jobs: jobs); }
        } finally {
            m_stageFork.Clear();
            m_minimumServed.Clear();
        }
    }
    // An already captured reader can move the program or bindings even on a
    // frame held by cadence. Recheck after the pack fork, before recording.
    private void StageOwedUploads(in FrameContext context) {
        using var cause = HostFrameWork.Attribute(cause: HostPrepareCause.OwedUpload);

        foreach (var residency in m_residencies.Keys) {
            if (residency.IsReleased || !residency.NeedsStaging || (residency.Tables is not { } tables)) { continue; }
            var retirement = tables.RetirementOwesUpload;

            if (residency.Stage(context: in context) && retirement) {
                SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.RetirementsStaged);
            }
        }
    }
    // Invariant: the copies the shared mesh region owes that only an upload's opening records (a probe scene's chunks and
    // root, a compaction's moves, a grown region's carry; SdfMeshRegionStore.OwesUploadCopies) reach the queue within a
    // frame of being owed, whether or not any view renders. A probe client takes no query until its scene's root has
    // landed, and nothing a view's signature reads moves while it waits, so a frame whose views all stand would never
    // carry the root and the irradiance volume would never settle. Enforced here, the one place a frame opens an upload
    // for no render: once a frame, after the packs, one residency attached to the region (the host first, whose frame
    // every frame captures) is staged, and a render prepared later this frame finds it staged
    // (SdfWorldResidency.Stage). Any residency's upload carries the region's copies, so one a frame suffices.
    private void StageOwedCopies(in FrameContext context) {
        var staged = ((m_host is { IsReleased: false, IsParked: false, Tables: not null } host) ? host : null);

        if (staged is null) {
            foreach (var residency in m_residencies.Keys) {
                if (residency is { IsReleased: false, IsParked: false, Tables: not null }) { staged = residency; break; }
            }
        }
        using var cause = HostFrameWork.Attribute(cause: HostPrepareCause.OwedUpload);

        if ((staged?.Tables is not { OwesUploadCopies: true }) || !staged.Stage(context: in context)) { return; }
        SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.CopiesStaged);
    }
    private void PackPending(in FrameContext context, JobPool? jobs) {
        var fork = m_packFork;

        try {
            foreach (var residency in m_packsPending) {
                if (residency.IsReleased || !residency.BeginPack(context: in context, jobs: jobs)) { continue; }
                if ((jobs is { Serial: false }) && residency.PacksBeside) {
                    fork.Add(residency: residency);
                } else {
                    residency.RunPack();
                }
            }
            fork.Run(jobs: jobs);
            foreach (var residency in m_packsPending) {
                if (!residency.IsReleased) { residency.EndPack(); }
            }
        } finally {
            fork.Clear();
            m_packsPending.Clear();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Stages the residencies the scheduled instances render before the runtime prepares each render
    /// (<see cref="PrepareRender"/>, which then finds them staged). Each one's upload opens and is submitted on the
    /// frame thread, in the order the schedule names the residencies; between the two, the uploads record as the
    /// partitions of one fork of the pool's frame class, one residency a partition
    /// (<see cref="SdfWorldResidency.RecordStage"/>). A residency whose frame keeps its staging to the frame thread
    /// (<see cref="SdfWorldResidency.BeginStage"/>) is left to <see cref="PrepareRender"/>.</remarks>
    public void RendersScheduled(IReadOnlyList<string> instances, in FrameContext context, JobPool? jobs) {
        if ((jobs is not { Serial: false }) || (instances.Count < 2)) { return; }

        var fork = m_stageFork;

        try {
            for (var index = 0; (index < instances.Count); index++) {
                if ((BegunResidencyOf(instance: instances[index]) is { } residency) && !fork.Contains(residency: residency) && residency.BeginStage(context: in context)) {
                    fork.Add(residency: residency);
                }
            }
            SubmitStages(jobs: jobs);
        } finally {
            fork.Clear();
        }
    }

    // Both the minimum and scheduled renders use the same recording fork. Queue the uploads in opening
    // order before the first hand-off. Each publishes only after that, before a view may read its tables.
    private void SubmitStages(JobPool? jobs) {
        var fork = m_stageFork;

        fork.Run(jobs: jobs);
        fork.Each(action: static residency => residency.QueueStage());
        fork.Each(action: static residency => residency.EndStage());
        fork.Clear();
    }

    private readonly ResidencyFork m_captureFork = new(beside: SdfCaptureWork.CapturePacks, onWorker: SdfCaptureWork.CapturePacksOnWorker, run: static residency => residency.RunCapturePacking());
    private readonly ResidencyFork m_packFork = new(beside: SdfCaptureWork.PackedBeside, onWorker: SdfCaptureWork.PackedOnWorker, run: static residency => residency.RunPack());
    private readonly ResidencyFork m_stageFork = new(beside: SdfCaptureWork.UploadedBeside, onWorker: SdfCaptureWork.UploadedOnWorker, run: static residency => residency.RecordStage());

    // One step of a frame run for several residencies side by side: one residency a partition of one fork of the pool's
    // frame class. The step touches only its own residency, which is what lets the partitions run on any threads.
    private sealed class ResidencyFork(Action<SdfWorldResidency> run, Puck.Abstractions.Counting.WorkKind beside, Puck.Abstractions.Counting.WorkKind onWorker) : IJobPartitions {
        private readonly List<SdfWorldResidency> m_residencies = [];

        // The thread that forks, whose partitions are the frame thread's own share.
        private int m_forkingThread;

        public bool Contains(SdfWorldResidency residency) => m_residencies.Contains(item: residency);
        public void Add(SdfWorldResidency residency) => m_residencies.Add(item: residency);
        public void Clear() => m_residencies.Clear();
        public void Each(Action<SdfWorldResidency> action) {
            foreach (var residency in m_residencies) { action(obj: residency); }
        }
        // Runs the step for every residency added, on the pool when there is one and here otherwise.
        public void Run(JobPool? jobs) {
            if (m_residencies.Count == 0) { return; }
            m_forkingThread = Environment.CurrentManagedThreadId;
            if (jobs is null) {
                for (var partition = 0; (partition < m_residencies.Count); partition++) { Run(partition: partition); }
            } else {
                jobs.Fork(body: this, jobClass: JobClass.Frame, partitions: m_residencies.Count);
            }
        }
        public void Run(int partition) {
            run(obj: m_residencies[partition]);
            SdfCaptureWork.ProcessWork.Count(kind: beside);
            if (Environment.CurrentManagedThreadId != m_forkingThread) { SdfCaptureWork.ProcessWork.Count(kind: onWorker); }
        }
    }

    /// <inheritdoc/>
    /// <remarks>Stages the residency the instance renders this frame (<see cref="SdfWorldResidency.Stage"/>): its upload
    /// is submitted and its background GPU work pumped here, before any pass records, so no pass's recording pays for
    /// them. Then decides the frame's glass (<see cref="SdfGlassPool"/>), before the instance's node asks whether its
    /// installed glass pool holds the frame.</remarks>
    public void PrepareRender(string instance, in FrameContext context) {
        if (BegunResidencyOf(instance: instance) is not { } residency) { return; }
        residency.Observe(reader: instance);
        // The sight walk decides which worlds are wanted, including rate-held windows.
        var staged = residency.Stage(context: in context);

        if (staged) {
            NoteImageWindow(instance: instance, residency: residency);
            PrepareGlass(context: in context, instance: instance);
        }
    }

    // The part of its glass each instance's latest scheduled render spans (SdfViewSnapshot.ImageWindow), by instance.
    // Invariant: a view that samples an instance's image maps it by the window that image was rendered at. The window is
    // noted here, on the frame thread, as each render is prepared, before any node of the frame records, and read as the
    // sampling view records (ScreenWindowsOf), so a sampled image rendered this frame carries this frame's window and one
    // held from an earlier frame keeps the window it was rendered at, whatever the window has moved to since.
    private readonly record struct WindowImage(CameraSnapshot Camera, Vector4 Window, RenderGraphGeneration? Generation, long Stamp) {
        internal bool Current => ((Generation is null) || (Generation.Current == Stamp));
    }

    private readonly Dictionary<string, WindowImage> m_imageWindows = new(comparer: StringComparer.Ordinal);
    private readonly Lock m_imageWindowsGate = new();

    private void NoteImageWindow(string instance, SdfWorldResidency residency) {
        var entry = Refresh(instance: instance);

        if ((entry.View is not { } view) || (residency.Frame is not { Views.Count: > 0 } frame)) { return; }
        ref readonly var snapshot = ref view.SnapshotIn(frame: frame);
        var window = snapshot.ImageWindow;

        if ((window.Z == window.X) || (window.W <= window.Y)) { window = new(w: 1f, x: 0f, y: 0f, z: 1f); }
        lock (m_imageWindowsGate) {
            m_imageWindows[instance] = new(Camera: snapshot.Camera, Window: window, Generation: entry.Generation, Stamp: entry.Stamp);
        }
    }

    /// <summary>Reads a held image's camera and crop together, without resolving or waking its producer.</summary>
    /// <param name="instance">The producer name.</param>
    /// <param name="camera">The camera used for this image.</param>
    /// <param name="window">The glass rectangle the image covers, or the unit rectangle.</param>
    /// <returns>Whether the current generation has a recorded image.</returns>
    public bool TryWindowImage(string instance, out CameraSnapshot camera, out Vector4 window) {
        lock (m_imageWindowsGate) {
            if (m_entries.TryGetValue(key: instance, value: out var entry) && (entry.RenderedWindow is { Current: true } image)) {
                camera = image.Camera;
                window = image.Window;
                return true;
            }
        }
        camera = default;
        window = new(w: 1f, x: 0f, y: 0f, z: 1f);
        return false;
    }

    // Writes, for each slot a view of a residency samples, the window its screen's source's latest scheduled render spans
    // (NoteImageWindow), the unit rectangle for a slot whose screen shows no view's image or a free slot.
    internal void ScreenWindowsOf(SdfWorldResidency residency, SdfWorldTables tables, int view, Span<Vector4> windows) {
        windows.Fill(value: new Vector4(w: 1f, x: 0f, y: 0f, z: 1f));
        lock (m_imageWindowsGate) {
            foreach (var slot in BitWords.Members(mask: tables.ResidentScreens)) {
                var window = (((residency.ScreenProducerOf(screen: tables.ScreenOfSlot(slot: slot), view: view) is { } producer) && m_imageWindows.TryGetValue(key: producer, value: out var noted) && noted.Current) ? noted.Window : default);

                // A window whose left lies past its right is a mirror's, whose image runs the other way across.
                if ((window.Z != window.X) && (window.W > window.Y)) { windows[slot] = window; }
            }
        }
    }

    // The residency of the view an instance resolves this frame, its frame started; null for an instance that resolves none.
    private SdfWorldResidency? BegunResidencyOf(string instance) {
        if (Refresh(instance: instance).View is not { } view) { return null; }
        Begin(residency: view.Residency);
        return view.Residency;
    }

    // Starts a residency's frame the first time the package meets it in this frame.
    internal void Begin(SdfWorldResidency residency) {
        if (ConvergenceOf(residency: residency) is { } convergence) {
            residency.BeginConvergence(request: convergence.Request);
        }
        if (residency.PackageFrame != m_frame) {
            residency.PackageFrame = m_frame;
            residency.BeginFrame(frameSeconds: m_context.FrameDeltaSeconds);
            residency.FrameDrive = m_drive;
        }
    }
    // The plan a pass writes its jobs' indirect arguments for, made from the frame, the view's light mask and the passes'
    // common extent, priced for the residency's shading selection, and committed as the instance's plan for its kind: a
    // bins pass always commits a binned plan, including while the graph changes. Glass commits an unsplit
    // plan priced for every interface a pixel shades.
    internal SdfShadeDispatch CommitShadePlan(string instance, SdfFrame frame, uint width, uint height, int tableLights, int selectedLights, bool glass = false) {
        var entry = Refresh(instance: instance);
        var residency = entry.View?.Residency;
        var view = (entry.View?.View ?? 0);
        var glassPrograms = (glass ? residency?.Tables?.GlassShadePrograms(frame: frame, view: view) : null);
        var plan = SdfShadeDispatch.For(previous: (glass ? entry.GlassPlan : entry.ShadePlan), frame: frame, view: view, glass: glass, height: height, tableLights: tableLights,
            selectedLights: selectedLights, width: width, tier: (residency?.ShadeTier ?? SdfShadeTier.Neutral), binned: !glass,
            glassPrograms: glassPrograms);

        if (glass) { entry.GlassPlan = plan; } else { entry.ShadePlan = plan; }
        return plan;
    }
    // The plan a pass dispatching indirectly records with: the one whose arguments the pass before it last wrote, so it
    // advances by the widths the arguments hold even while that pass stands (a views or glass shading pass re-records alone
    // when only an input the arguments' writer does not read changed, and a publication changes the selection's pricing
    // without re-rendering either).
    internal SdfShadeDispatch ShadePlanOf(string instance, SdfFrame frame, uint width, uint height, int tableLights, int selectedLights, bool glass = false) =>
        ((glass ? Refresh(instance: instance).GlassPlan : Refresh(instance: instance).ShadePlan) ??
            CommitShadePlan(frame: frame, glass: glass, height: height, instance: instance, selectedLights: selectedLights, tableLights: tableLights, width: width));

    /// <summary>Gets the shading submissions of the package's released recorders, which its next frame completes unless
    /// a device loss comes first.</summary>
    public SdfShadeReleases ShadeReleases { get; } = new();

    // Holds a residency the package tells of a device loss.
    internal void Hold(SdfWorldResidency residency) =>
        m_residencies[residency] = (m_residencies.GetValueOrDefault(key: residency) + 1);
    // Moves a recorder to the view its instance resolved this frame, when that is another than the one it records: the
    // package decided the pass can record it as built (CanFollow). The retain and the hold move with the view to another
    // residency. Returns whether the residency changed, so the recorder rebinds what it declared for the old one.
    internal bool Follow(string instance, ref SdfWorldView view) {
        if ((ViewOf(instance: instance) is not { } current) || (current == view)) { return false; }
        RefuseInPartition(change: "follow another view", instance: instance);
        var previous = view.Residency;
        var moved = !ReferenceEquals(objA: previous, objB: current.Residency);

        if (moved) {
            current.Residency.Retain();
            Hold(residency: current.Residency);
            Unhold(residency: previous);
            previous.Release();
        }
        view = current;
        return moved;
    }
    // Prepares a recorder's frame on the frame thread before the recording forks (IRenderGraphPackageRecorder.PrepareRecord):
    // prepare the residency before following the view so the fit sees the captured cameras. A move to another residency
    // makes the recorder rebind what it declared for the old one.
    internal bool PrepareRecord(string instance, ref SdfWorldView view, in FrameContext context) {
        PrepareResidency(residency: (Refresh(instance: instance).Residency ?? view.Residency), context: in context);
        return Follow(instance: instance, view: ref view);
    }
    // Begins a residency's frame and stages it for a recording the frame's preparation did not reach, so a recording on
    // another thread finds both done (SdfWorldResidency.StageLate). A released residency is left for the recording to
    // refuse.
    internal void PrepareResidency(SdfWorldResidency residency, in FrameContext context) {
        if (residency.IsReleased) { return; }
        Begin(residency: residency);
        _ = residency.StageLate(context: in context);
    }

    // An instance's entry, made the first time the instance is named, without resolving its view.
    private Entry EntryOf(string instance) {
        lock (m_gate) {
            if (!m_entries.TryGetValue(key: instance, value: out var entry)) {
                entry = new Entry();
                m_entries.Add(key: instance, value: entry);
            }
            return entry;
        }
    }

    // Gives back the hold and the retain a recorder keeps on the view it records, and, for a recorder Create returned, its
    // hold on its instance's entry, as it is released.
    internal void Leave(SdfWorldView view, string? instance = null) {
        if (instance is not null) {
            lock (m_gate) {
                if (m_entries.TryGetValue(key: instance, value: out var entry)) { entry.Recorders--; }
            }
        }
        Unhold(residency: view.Residency);
        view.Residency.Release();
    }
    // Gives back a hold; the package forgets a residency no one holds.
    internal void Unhold(SdfWorldResidency residency) {
        if (!m_residencies.TryGetValue(
            key: residency,
            value: out var holds
        )) {
            return;
        }
        if (holds <= 1) {
            _ = m_residencies.Remove(key: residency);
        } else {
            m_residencies[residency] = (holds - 1);
        }
    }

    // Whether passes that record a view of one residency can record another in place, with no rebuild and so no frame
    // held: the same residency (another view index), or tables that exist and share every layout the passes were built
    // against, with the instance count their counted scratch is sized by.
    private static bool CanFollow(SdfWorldView from, SdfWorldView to) =>
        (
            !to.Residency.IsReleased &&
            (
                ReferenceEquals(
                    objA: from.Residency,
                    objB: to.Residency
                ) ||
                (
                    !from.Residency.IsReleased &&
                    (from.Residency.Tables is { } fromTables) &&
                    (to.Residency.Tables is { } toTables) &&
                    (from.Residency.CapacityRevision == to.Residency.CapacityRevision) &&
                    fromTables.SharesLayoutsWith(other: toTables)
                )
            )
        );
    // Leases the on-demand pipelines (a resolve, the binned views kernels) into the residency a view moves to when the
    // residency it leaves has them, so passes that record with them follow in place (CanFollow) rather than rebuilding and
    // holding the departed image: the destination takes the cache entries the departure built, ready at once.
    private void RequestOnDemand(SdfWorldView from, SdfWorldView to) {
        if (
            !ReferenceEquals(objA: from.Residency, objB: to.Residency) &&
            (from.Residency.Tables?.Pipelines.OnDemandBuilt() is { Count: > 0 } kernels) &&
            (to.Residency.Tables is { } tables) &&
            (Volatile.Read(location: ref m_onDemandSource) is { } source)
        ) {
            tables.Pipelines.RequestOnDemand(cache: source.Cache, device: source.Device, kernels: kernels);
        }
    }
    // Resolves the view an instance renders this frame, on the frame thread, once a frame. A residency the instance meets
    // for the first time is prepared at once, so its tables exist when the instance decides whether its passes follow it
    // in place or rebuild against it.
    private Entry Refresh(string instance) {
        var entry = EntryOf(instance: instance);

        if (entry.Frame == m_frame) {
            entry.Fit();
            return entry;
        }
        RefuseInPartition(change: "resolve its view", instance: instance);
        entry.Frame = m_frame;

        var view = m_resolve(arg: instance);

        if (view is { Residency.IsReleased: true }) {
            view = null;
        }

        if (!ReferenceEquals(
            objA: view?.Residency,
            objB: entry.Residency
        )) {
            if (entry.Residency is { } previous) {
                Unhold(residency: previous);
            }
            if (view is { } resolved) {
                Hold(residency: resolved.Residency);
            }

            entry.Residency = view?.Residency;
        }
        if (view is { } current) {
            Begin(residency: current.Residency);

            if (
                (entry.Followed is { } followed) &&
                !ReferenceEquals(
                    objA: followed.Residency,
                    objB: current.Residency
                )
            ) {
                _ = current.Residency.Prepare(context: in m_context);
            }
        }
        if ((entry.Followed is { } departed) && (view is { } arrived)) {
            RequestOnDemand(from: departed, to: arrived);
        }
        // An instance that resolves no view keeps the passes it follows: its host renders nothing of it then (a view its
        // viewer may not see is paused and withdrawn), so no rebuild is owed until it resolves one again.
        if ((view is not null) && (entry.Followed != view)) {
            if (
                (entry.Followed is not { } from) ||
                (view is not { } to) ||
                !CanFollow(
                    from: from,
                    to: to
                )
            ) {
                entry.Switches++;
            }

            entry.Followed = view;
        }

        entry.Requested = view;
        entry.Fit(resolved: true);
        // The stamp checked at use: an entry kept under a generation its node has since ended holds nothing for the new
        // one, whether or not the runtime's DropGeneration reached this factory.
        if ((entry.Generation is { } generation) && (generation.Current != entry.Stamp)) {
            ForgetRetained(entry: entry);
        }

        return entry;
    }
    // A recording forked onto the job pool reads only its instance's entry and its view's residency; resolving a view or
    // following another changes the holds every residency shares, which only the frame thread may (PrepareRecord does it
    // before the fork).
    private static void RefuseInPartition(string instance, string change) {
        if (JobPool.InPartition) {
            throw new InvalidOperationException(message: $"Instance '{instance}' asked to {change} from a forked recording; only the frame thread's preparation may.");
        }
    }

    // Where an on-demand pass's pipelines came from.
    private sealed record OnDemandSource(GpuPassPipelineCache Cache, IGpuDeviceContext Device);
    // What a pass's build hands its recorder: the view, whose residency the build holds until the recorder takes it.
    // A pass's build: the view it renders, held, and the tables its residency held when it was ready, whose pipelines lay
    // out the recorder's sets. A park retires the tables but never the residency's pipelines (SdfWorldTables takes them
    // from the residency and disposes none), so a recorder created after a park still lays out against valid layouts.
    private sealed class Built(SdfWorldView view, SdfWorldTables tables) : IDisposable {
        public SdfWorldTables Tables => tables;

        private bool m_taken;

        public void Dispose() {
            if (!m_taken) {
                m_taken = true;
                view.Residency.Release();
            }
        }
        public SdfWorldView Take() {
            m_taken = true;

            return view;
        }
    }
    // One instance: the view it renders this frame, and the counter its passes' scratch is sized by. The view is written
    // on the frame thread and read by a pass's build on the thread pool.
    private sealed partial class Entry : IShaderPipelineStorageCounter, IShaderPipelineRenderExtent {
        public SdfWorldPicker Picker { get; } = new();
        public SdfWorldPicker DiagnosticPicker { get; } = new();
        public SdfPortalSight PortalSight { get; } = new();

        public WindowImage? RenderedWindow { get; set; }

        private readonly Lock m_gate = new();

        private long m_revision;
        private long m_revisionCapacity;
        private long m_revisionSwitches;
        private int m_drawMaskWords;
        private long m_drawMaskRevision;
        private SdfWorldView? m_view;
        private int m_viewCount;

        public SdfWorldView? Requested { get; set; }

        // The host can resolve the instance before its residency films. Keep the request so a frame that
        // regains a camera restores it. Only the fitted binding is published to the passes and pickers.
        public void Fit(bool resolved = false) {
            var frame = Residency?.Frame;
            var count = (frame?.Views.Count ?? 0);

            if (!resolved && (m_viewCount == count)) {
                PortalSight.Follow(view: View);
                return;
            }
            m_viewCount = count;
            var view = Requested;

            if ((frame is not null) && (view is { } requested)) {
                view = requested with { View = frame.ViewIndex(view: requested.View) };
            }
            if (View != view) {
                Bindings++;
                View = view;
            }
            Picker.Follow(view: view);
            DiagnosticPicker.Follow(view: view);
            PortalSight.Follow(view: view);
        }

        // The frame the entry was last resolved in.
        public long Frame { get; set; }
        // The generation of the node whose recorders this entry serves (RenderGraphPackageRecorderContext.Generation), and
        // the value of it the entry's retained state was kept under; Refresh forgets that state when they differ.
        public RenderGraphGeneration? Generation { get; set; }
        public long Stamp { get; set; }
        // The live recorders of the instance's passes (Create, Leave), on the frame thread.
        public int Recorders { get; set; }

        public long TemporalFrame { get; set; } = -1;
        public SdfTemporalHistory Temporal { get; } = new();

        // Whether the installed graph's passes run the temporal fragment, as the latest prepared render's recorders said.
        public bool InstalledTemporal { get; set; }
        public RenderGraphConvergence? Convergence { get; set; }
        // The residency last resolved.
        public SdfWorldResidency? Residency { get; set; }
        // The view the instance's passes follow, and how often a change of it could not be followed in place, which
        // moves the revision and so rebuilds the passes.
        public SdfWorldView? Followed { get; set; }
        // The counts move with the resolved residency's capacity. An instance that resolves no residency for a while (its
        // world released or not yet routed, as at a crossing) keeps the capacity it was last counted at, so it neither
        // rebuilds for the gap nor counts its scratch at zero viewports and instances, which no buffer can be sized by.
        public long Revision {
            get {
                lock (m_gate) {
                    var capacity = (Residency?.CapacityRevision ?? m_revisionCapacity);

                    if ((m_revisionCapacity != capacity) || (m_revisionSwitches != Switches)) {
                        m_revisionCapacity = capacity;
                        m_revisionSwitches = Switches;
                        m_revision++;
                    }
                    return m_revision;
                }
            }
        }
        public long Switches { get; set; }
        // How often the resolved view changed at all, and the binding the instance last rendered.
        public long Bindings { get; set; }

        public long RenderedBindings { get; set; } = -1;

        public SdfWorldView? View {
            get {
                lock (m_gate) {
                    return m_view;
                }
            }
            private set {
                lock (m_gate) {
                    m_view = value;
                }
            }
        }

        public ShaderPipelineStorageCounts CountsAt(uint width, uint height) => (Residency?.CountsAt(
            height: height,
            width: width
        ) ?? SdfWorldResidency.CountsFor(
            height: height,
            instances: ((int)Math.Clamp(value: Volatile.Read(location: ref m_revisionCapacity), min: 1L, max: int.MaxValue)),
            width: width
        )) with {
            GlassTiles = Glass.CapacityAt(height: height, width: width),
            ShadeLightPool = LightPool.CapacityAt(height: height, width: width),
        };

        // Preferred storage changes rebuild beside the installed graph. The draw mask's capacity can fall. Count each
        // change so the sum of the three revisions moves whenever any of them does.
        public long PreferredRevision {
            get {
                lock (m_gate) {
                    var words = (Residency?.DrawMaskWords ?? 0);

                    if (words != m_drawMaskWords) {
                        m_drawMaskWords = words;
                        m_drawMaskRevision++;
                    }
                    return ((Glass.PreferredRevision + LightPool.PreferredRevision) + m_drawMaskRevision);
                }
            }
        }

        // The view's shade bins' light-index pool, fitted to what its filter pass's tiles ask for.
        public SdfShadeLightPool LightPool { get; } = new();
    }
}
