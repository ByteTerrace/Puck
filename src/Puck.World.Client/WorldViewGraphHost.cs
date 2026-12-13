using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Maths;
using Puck.SdfVm;
using Puck.Shaders;

namespace Puck.World.Client;

/// <summary>A non-destructive pointer sample in client pixels, supplied by the host.</summary>
public readonly record struct WorldPipelinePointerSample(Vector2 ClientPosition, bool HasPosition, bool Pressed);
/// <summary>Hosts a world's <c>views.graphs</c> rows on its render-graph runtime: it composes the runtime's instance set
/// from the rows and the default graph it synthesizes, compiles each row's source in the background and installs the
/// graph on the row's instance, places the panes a layout shows and publishes their mappings. Clocks and history are
/// presentation state.</summary>
public sealed partial class WorldViewGraphHost : IRenderGraphPlacements, IDisposable {
    /// <summary>Gets the directory against which authored graph source paths resolve — the same directory the
    /// server's override gate resolves <c>views.graphs</c> rows against. See <see cref="Rebase"/>.</summary>
    public string DocumentDirectory { get; private set; }
    /// <summary>Every graph row with a source that the runtime runs, by its authored name.</summary>
    public IReadOnlyDictionary<string, Entry> Entries => m_entries;
    /// <summary>Gets this frame's footprints: the synthesized root showing the world, then each view and pane at its
    /// allocation envelope over the layout transition in flight. The render root reads this list, rewritten in place every
    /// frame.</summary>
    public IReadOnlyList<RenderGraphFootprint> Footprints => m_footprints;
    /// <summary>Gets the instances the host names whether or not the display shows them this frame: every camera and
    /// session view a screen, a HUD frame or a probe export is bound to, parked or not. A seat's view and a pane are named
    /// by the footprints the root shows them through, while their seat is presented or a layout slot places them; the
    /// runtime releases the graph of an instance nothing names (<see cref="RenderGraphFrame.Named"/>). The host rewrites
    /// the list in place whenever the set is composed again.</summary>
    public IReadOnlyList<string> Named => m_named;
    /// <summary>Gets the views the display shows directly beside the root, a HUD frame's or a probe export's camera, each
    /// at the fraction of the display its declared extent covers, and, while such a camera films the world, every view the
    /// world's screens show, at the camera's fraction times the view's declared extent: the camera reads those views at
    /// their previous frame, which demands nothing of them. The host rewrites the list in place whenever the set is
    /// composed again.</summary>
    public IReadOnlyList<RenderGraphRoot> Roots => m_roots;
    /// <summary>The source loader used by both boot and live authoring: a row naming a package directory loads through
    /// the package, and any other row through the ordinary pipeline loader.</summary>
    public ShaderPackager Packager { get; }
    /// <summary>Gets the synthesized root graph the runtime runs, which a live <c>views.post</c> or pane change recomposes,
    /// or <see langword="null"/> when the document names its own root or no runtime is attached.</summary>
    public WorldRootGraph? Synthesized => m_synthesized;
    /// <summary>A non-destructive pointer read; an offscreen host reports no hardware position or press.</summary>
    public Func<WorldPipelinePointerSample>? ReadPointer { get; set; }
    /// <summary>Completed compilation reports, delivered only from the presentation thread.</summary>
    public Action<string, string>? Report { get; set; }

    /// <summary>One instance's presentation controls, pending compilation, and dependency watch.</summary>
    public sealed partial class Entry {
        private readonly DependencyWatch<string, (DateTime Time, long Length)> m_watch = new(read: ReadStamp, comparer: PuckPaths.Comparer, directory: static path => Path.GetDirectoryName(path: path));

        /// <summary>The currently requested document-relative source.</summary>
        public string Source { get; internal set; } = string.Empty;

        /// <summary>Gets the quality tier the requested source compiles or loads at: the row's <see cref="WorldViewGraph.Tier"/>
        /// when the compilation was queued, or <see langword="null"/> for the variant no tier names.</summary>
        public QualityTier? Tier { get; internal set; }
        /// <summary>Gets or sets the non-negative rate the instance's time follows the presentation clock at. A change
        /// takes effect from the frame last presented, so the instance's time never jumps.</summary>
        public float ClockScale {
            get => m_clockScale;
            set {
                Rebase();
                m_clockScale = value;
            }
        }

        // The instance's time is a function of the host's one presentation clock, never a clock of its own:
        // m_clockBase + scale × (presented − m_clockAnchor) while running, m_clockBase while paused. Every control
        // re-anchors the mapping at the frame last presented, so a change never moves the time already shown.
        private double m_clockAnchor;
        private bool m_clockAnchored;
        private double m_clockBase;
        private bool m_clockPaused;

        private float m_clockScale = 1f;

        private double m_clockSeconds;
        private double m_presentedSeconds;

        // The row's compile, a job on the pool its host's compiler runs on, made with the first compile.
        internal BackgroundBuild<CompileOutcome> Compilation => (m_compilation ??= new BackgroundBuild<CompileOutcome>(jobs: Owner?.Packager.Compiler.Jobs));
        private BackgroundBuild<CompileOutcome>? m_compilation;

        // The graph the runtime was last given for the instance, its inputs as they were bound then.
        internal RenderGraphRuntimeGraph? Installed { get; set; }
        internal int PendingSteps { get; set; }
        internal Exception? ReportedSwapError { get; set; }

        /// <summary>The latest console capture awaiting a completion report on the presentation pump.</summary>
        public FrameCaptureRequest? Capture { get; private set; }
        /// <summary>The number of console captures requested since this instance was registered.</summary>
        public int CapturesRequested { get; private set; }
        /// <summary>The failure of the most recently reported capture, or <see langword="null"/> when it was written.</summary>
        public string? LastCaptureError { get; private set; }
        /// <summary>Gets or sets whether time and feedback advancement are paused.</summary>
        public bool ClockPaused {
            get => m_clockPaused;
            set {
                Rebase();
                m_clockPaused = value;
            }
        }
        /// <summary>Gets or sets the instance's time in seconds, the value its passes read as <c>frameGroup.time</c>:
        /// the host's presentation clock mapped through the instance's scale, pauses, steps and resets. Setting it
        /// moves the time the next frame presents from.</summary>
        public double ClockSeconds {
            get => m_clockSeconds;
            set {
                m_clockSeconds = value;
                Rebase();
            }
        }
        /// <summary>Whether a background compilation is still pending installation.</summary>
        public bool IsCompiling => Compilation.IsPending;
        /// <summary>The most recently completed compilation, including any diagnostics.</summary>
        public ShaderPipelineLoadResult? LastCompile { get; internal set; }
        /// <summary>The pointer's position during its most recent press over the instance, in the instance's pixels with
        /// the origin at the top-left corner, or zero before the first press.</summary>
        public Vector2 Pointer { get; set; }
        /// <summary>Whether the pointer was pressed in the previous frame.</summary>
        public bool PointerWasDown { get; set; }
        /// <summary>Gets the node the runtime renders the instance through, which the runtime owns.</summary>
        public required ShaderPipelineRenderNode Node { get; init; }
        /// <summary>Gets why the instance can show nothing, or <see langword="null"/> while it has a graph installed or on
        /// its way (a compilation pending, a candidate queued or building). It is its latest compilation's failure, or
        /// the refusal of the candidate its node was given. A slot showing a refused instance places nothing, so the
        /// root draws the world beneath it and a capture of the root never waits on it; a wait on the instance fails
        /// naming the refusal.</summary>
        public string? Refusal {
            get {
                if (
                    IsCompiling ||
                    (Node.Plan is not null) ||
                    Node.HasPendingCandidate ||
                    Node.IsBuildingCandidate
                ) {
                    return null;
                }

                return ((LastCompile is { Status: ShaderPipelineLoadStatus.Failed or ShaderPipelineLoadStatus.Unsupported } failed)
                    ? failed.Message
                    : Node.LastSwapError?.Message);
            }
        }
        /// <summary>The number of dependency changes observed.</summary>
        public int SourceChangeCount => m_watch.ChangeCount;
        /// <summary>The root source being watched, or null when watching is disabled.</summary>
        public string? WatchPath { get; private set; }

        internal bool PollWatch(long debounceTicks, long pollTicks) => m_watch.Poll(now: Stopwatch.GetTimestamp(), debounceTicks: debounceTicks, pollTicks: pollTicks);
        internal void RefreshDependencies() {
            if (WatchPath is not { } root) { return; }
            var retained = new HashSet<string>(comparer: PuckPaths.Comparer) { root };

            if (LastCompile is { } compiled) { retained.UnionWith(other: compiled.Dependencies); }
            m_watch.Refresh(dependencies: retained);
        }
        internal void ScheduleRetry() => m_watch.Retry(now: Stopwatch.GetTimestamp());

        // Re-anchors the time mapping at the frame last presented, holding the time it showed.
        private void Rebase() {
            m_clockBase = m_clockSeconds;
            m_clockAnchor = m_presentedSeconds;
        }
        private static (DateTime, long) ReadStamp(string path) {
            try {
                var info = new FileInfo(fileName: path);

                return (info.Exists
                    ? (info.LastWriteTimeUtc, info.Length)
                    : (DateTime.MinValue, -1L)
                );
            } catch (IOException) {
                return (DateTime.MinValue, -1L);
            } catch (UnauthorizedAccessException) {
                return (DateTime.MinValue, -1L);
            }
        }

        /// <summary>Presents this instance once for a produced host frame at the host's presentation clock and returns
        /// the seconds its time moved since the frame before. A running instance's time follows the clock at its scale;
        /// a paused one, or one not yet ready, holds, except that a pending step advances it by exactly one
        /// development frame.</summary>
        /// <param name="presentedSeconds">The presentation clock the frame presents at, in seconds: the host state
        /// mirror's presented engine tick.</param>
        /// <returns>The seconds the instance's time moved, which its passes read as <c>frameGroup.timeDelta</c>.</returns>
        public double AdvanceClock(double presentedSeconds) {
            var previous = m_clockSeconds;

            var available = (Owner?.ViewScenes?.AccessOf(view: Name).Available ?? true);

            ApplyPause(node: Node, entry: this, available: available);
            if (
                !m_clockAnchored ||
                (presentedSeconds < m_clockAnchor)
            ) {
                m_clockAnchor = presentedSeconds;
                m_clockBase = m_clockSeconds;
                m_clockAnchored = true;
            }
            if (!Node.IsReady || !available) {
                m_clockAnchor = presentedSeconds;
            } else if (PendingSteps > 0) {
                PendingSteps--;
                m_clockBase = (m_clockSeconds + StepSeconds);
                m_clockAnchor = presentedSeconds;
                m_clockSeconds = m_clockBase;
                Node.Step();
            } else if (Node.Paused) {
                m_clockAnchor = presentedSeconds;
            } else {
                m_clockSeconds = (m_clockBase + (m_clockScale * (presentedSeconds - m_clockAnchor)));
            }

            m_presentedSeconds = presentedSeconds;

            return (m_clockSeconds - previous);
        }
        /// <summary>Resets time, pending steps, and GPU feedback to their initial values.</summary>
        public void Reset() {
            ClockSeconds = 0;
            PendingSteps = 0;
            Node.Reset();
        }

        /// <summary>The seconds one <see cref="Step"/> advances the instance's time by: one frame at the standard
        /// development rate of 60 hertz.</summary>
        public const double StepSeconds = (1.0 / 60.0);

        /// <summary>Pauses and schedules exactly one logical frame at the standard development rate.</summary>
        public void Step() {
            ClockPaused = true;
            PendingSteps = checked((PendingSteps + 1));
        }
        /// <summary>Stops watching and discards any pending debounce event.</summary>
        public void Unwatch() {
            WatchPath = null;
            m_watch.Clear();
        }
        /// <summary>Watches the source and the last compilation's dependencies.</summary>
        public void Watch(string path) {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            Unwatch();
            WatchPath = path;
            RefreshDependencies();
        }
    }

    // One background compilation: the loader's result and, for a compiled candidate, the read of the source it was
    // compiled from, taken before and after the load so an edit during compilation retries instead of mislabeling.
    internal sealed record CompileOutcome(ShaderPipelineLoadResult Result, ShaderPipelineSource? Source);

    /// <summary>The name <see cref="Report"/> gives a report about the instance set as a whole.</summary>
    public const string SetReportName = "render-graph";
    /// <summary>The source watch's quiet period before requesting compilation: every source watch's
    /// (<see cref="Puck.Hosting.CompileInputWatch.DebounceMilliseconds"/>).</summary>
    public const int WatchDebounceMilliseconds = Puck.Hosting.CompileInputWatch.DebounceMilliseconds;
    /// <summary>The minimum interval between dependency metadata polls, independent of presentation cadence: every source
    /// watch's (<see cref="Puck.Hosting.CompileInputWatch.PollMilliseconds"/>).</summary>
    public const int WatchPollMilliseconds = Puck.Hosting.CompileInputWatch.PollMilliseconds;

    private readonly Dictionary<string, Entry> m_entries = new(comparer: StringComparer.Ordinal);
    // Superseded and removed rows' compilations, let go of without waiting and joined at disposal.
    private readonly RetiredBuilds m_canceledCompilations = new();
    private readonly List<RenderGraphFootprint> m_footprints = [];
    private readonly List<string> m_named = [];
    private readonly Dictionary<string, RenderGraphPlacement> m_placements = new(comparer: StringComparer.Ordinal);

    // Ordinal side tables for BindAccess, rebuilt only when the instance set or m_entries changes so steady frames
    // index by ordinal and never hash instance names.
    private RenderGraphInstanceSet? m_accessSet;

    private WorldViewAccess[] m_accessScratch = [];
    private Entry?[] m_entriesByIndex = [];

    private int m_entriesVersion;

    private int m_accessEntriesVersion = -1;

    private int m_portalsVersion;
    // Whether this frame's lone whole-display view is shown only so its place pass applies its matte: the
    // display shows the world itself, as it does when the root stands for the view, so no pane is published for it.
    private bool m_loneThroughItsPass;
    // Whether this frame's one view covers the whole display, shown or not: the display then is that view, which a
    // display walk starts from beneath every pane (WorldViewGraphHost.Panes.cs).
    private bool m_lone;
    private Func<IReadOnlyList<string>, int, IReadOnlyList<WorldViewPostPass>?, WorldRootGraph>? m_compose;
    private bool m_disposed;
    // The source and view instances the running set was composed with, the footprints its screen-rendering instance shows
    // them through, and the views the display shows directly.
    private WorldSourceInstances? m_lastSources;
    private WorldViewInstances? m_lastRendered;

    // The frame's roots: the views the running set roots on their own demand (m_viewRoots), then each view a root camera
    // among them films (m_filmedViews) while that camera's image shows it (RootFilmedViews).
    private readonly List<RenderGraphRoot> m_roots = [];
    private readonly List<RenderGraphRoot> m_viewRoots = [];
    private readonly List<(WorldView Camera, WorldView Filmed)> m_filmedViews = [];
    private List<RenderGraphFootprint> m_screenFootprints = [];
    // The session views of the running set, whose footprints follow what their consumers see (ResetFootprints), and the
    // power-of-two fraction each one's glass last held on each axis (WorldPortalVisibility.Octave).
    private readonly HashSet<string> m_portals = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, (double Width, double Height)> m_portalExtents = new(comparer: StringComparer.Ordinal);

    private WorldViewDefaults? m_lastViews;
    // The last refusal Reconcile reported, so a section it keeps retrying reports each refusal once.
    private string? m_refusal;
    private IRenderGraphInstances? m_runtime;
    private WorldRootGraph? m_synthesized;

    /// <summary>Creates a host using the shared source loader and the world's document directory.</summary>
    public WorldViewGraphHost(ShaderPackager packager, string documentDirectory) {
        ArgumentNullException.ThrowIfNull(packager);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentDirectory);
        Packager = packager;
        DocumentDirectory = Path.GetFullPath(path: documentDirectory);
    }

    /// <summary>Composes a runtime's instance set from a document's <c>views</c> section, the source instances its
    /// screens read and the views the world renders beside its own: the sources, then the views, then the synthesized
    /// default graph (the world producer, then every row, then the root that reads the world and the panes) when the
    /// section names no <c>views.root</c>, or the rows alone, rooted where <c>views.root</c> says, when it does. Every
    /// instance that renders a view of the world (each synthesized world producer, or every <c>sdf.world</c> row of an
    /// authored root) reads every source and every view a screen shows, so its screens sample them.</summary>
    /// <param name="views">The document's <c>views</c> section.</param>
    /// <param name="synthesized">The default graph, or <see langword="null"/> when the section names its own root.</param>
    /// <param name="sourceSet">The source instances the world's screens and HUD frames read
    /// (<see cref="WorldScreenMappingSet.Sources"/>); the overlay reads the frames' (<see cref="WorldSourceInstances.Frames"/>).</param>
    /// <param name="rendered">The views the world renders beside its own (<see cref="WorldScreenMappingSet.Views"/>).</param>
    /// <param name="passes">The passes one render of a row's graph records.</param>
    /// <param name="comparison">The editor's held frames, whose active comparisons are composed over the scene
    /// (<see cref="WorldComparisonGraph"/>), or <see langword="null"/> for a host with none.</param>
    /// <param name="set">The instances, when this returns <see langword="true"/>.</param>
    /// <param name="graphs">Each instance's graph, parallel to <paramref name="set"/>: the synthesized root's, the
    /// comparison's and the overlay's, and <see langword="null"/> for every source, the world producer and every row.</param>
    /// <param name="root">The instance the display shows: the overlay's when the synthesized graph draws it, over the
    /// comparison when one is active, over the scene.</param>
    /// <param name="scene">The instance holding the world image before any comparison or the overlay, which an editor
    /// hold or measurement captures.</param>
    /// <param name="reason">Why the instances were refused.</param>
    /// <returns><see langword="true"/> when the instances form a valid set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="views"/>, <paramref name="sourceSet"/>,
    /// <paramref name="rendered"/> or <paramref name="passes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="synthesized"/> is <see langword="null"/> and the section names
    /// no root.</exception>
    public static bool TryCompose(WorldViewDefaults views, WorldRootGraph? synthesized, WorldSourceInstances sourceSet, WorldViewInstances rendered, Func<WorldViewGraph, int> passes, WorldFrameComparison? comparison, [NotNullWhen(returnValue: true)] out RenderGraphInstanceSet? set, out IReadOnlyList<RenderGraphRuntimeGraph?> graphs, out string root, out string scene, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: views);
        ArgumentNullException.ThrowIfNull(argument: sourceSet);
        ArgumentNullException.ThrowIfNull(argument: rendered);
        ArgumentNullException.ThrowIfNull(argument: passes);

        var sources = sourceSet.Instances;
        var rows = WorldViewGraphs.Instances(
            graphs: (views.Graphs ?? []),
            passes: passes
        );
        var viewInstances = rendered.Instances(sources: sources);
        List<RenderGraphInstance> instances;
        var composed = new List<RenderGraphRuntimeGraph?>();

        composed.AddRange(collection: Enumerable.Repeat<RenderGraphRuntimeGraph?>(count: (sources.Count + viewInstances.Count), element: null));

        if (views.Root is { } authored) {
            instances = [
                .. sources,
                .. viewInstances,
                .. rows.Select(selector: row => ReadingScreens(
                    instance: row,
                    rendered: rendered,
                    sources: sources
                )),
            ];
            composed.AddRange(collection: Enumerable.Repeat<RenderGraphRuntimeGraph?>(count: rows.Count, element: null));
            root = authored;
        } else {
            if (synthesized is null) {
                throw new ArgumentException(
                    message: "A section that names no root renders the synthesized default graph, and none was given.",
                    paramName: nameof(synthesized)
                );
            }

            var synthesizedGraphs = synthesized.Graphs();

            // The world producers first, so the runtime renders the one that renders every view before the ones that hand
            // out later views' outputs.
            var producers = synthesized.Producers.Count;

            instances = [
                .. sources,
                .. viewInstances,
                .. synthesized.Producers.Select(selector: producer => ReadingScreens(
                    instance: producer,
                    rendered: rendered,
                    sources: sources
                )),
                .. rows,
                .. synthesized.Instances.Skip(count: producers),
            ];
            composed.AddRange(collection: synthesizedGraphs.Take(count: producers));
            composed.AddRange(collection: Enumerable.Repeat<RenderGraphRuntimeGraph?>(count: rows.Count, element: null));
            composed.AddRange(collection: synthesizedGraphs.Skip(count: producers));
            root = synthesized.Scene;
        }

        graphs = composed;
        scene = root;

        if (!RenderGraphInstanceSet.TryCreate(
            instances: instances,
            nestingDepth: views.NestingDepth,
            refusal: out var refusal,
            set: out var composedSet
        )) {
            set = null;
            reason = refusal.Message;

            return false;
        }

        // An editor comparison is composed over the scene, and the overlay over whatever the display shows then, so the
        // comparison sits under the HUD, the console and the cursor, and a hold captures the scene without them.
        try {
            if (comparison is not null) {
                WorldComparisonGraph.Append(
                    comparison: comparison,
                    graphs: ref graphs,
                    root: ref root,
                    set: ref composedSet
                );
            }
            synthesized?.AppendOverlay(
                frames: sourceSet.Frames,
                views: rendered.Views,
                graphs: ref graphs,
                root: ref root,
                set: ref composedSet
            );
        } catch (WorldRootGraphRefusedException exception) {
            set = null;
            reason = exception.Message;

            return false;
        }

        set = composedSet;
        reason = string.Empty;

        return true;
    }

    // Whether an instance renders a view of the world, whose screens sample the sources and the views: an sdf.world
    // instance that is no camera or session view of its own.
    private static bool RendersScreens(RenderGraphInstance instance, WorldViewInstances rendered) => (
        string.Equals(
            a: instance.ExternalPackage,
            b: RenderGraphPackageCatalog.SdfWorld,
            comparisonType: StringComparison.Ordinal
        ) &&
        !rendered.Contains(name: instance.Name)
    );
    // The instance with a read of every source and every view a screen shows added, within the frame, when the SDF engine
    // renders its screens through it.
    private static RenderGraphInstance ReadingScreens(RenderGraphInstance instance, IReadOnlyList<RenderGraphInstance> sources, WorldViewInstances rendered) => ((((sources.Count == 0) && (rendered.Views.Count == 0)) || !RendersScreens(instance: instance, rendered: rendered))
        ? instance
        : (instance with {
            Reads = [
                .. instance.Reads,
                .. sources.Select(selector: static source => new RenderGraphRead(Producer: source.Name)),
                .. rendered.Views.Where(predicate: view => (WorldViewInstances.IsShownDirectly(view: in view) || WorldViewInstances.IsShownBySky(view: in view, consumer: instance.Name))).Select(selector: static view => new RenderGraphRead(Producer: view.Name)),
            ],
        }));
    // A camera the display shows directly that films the world reads every view the world's screens show at its previous
    // frame, and a previous-frame read demands nothing of its producer. So while the camera is a root, each view it films
    // is rooted too, as the camera's footprint of it would have demanded it (RootFilmedViews) and at the camera's refresh,
    // so a filmed view renders no more often than the camera can consume it. The rooting ends with the camera's root.
    private void AddFilmedRoots(in WorldView camera, WorldViewInstances rendered) {
        if (!camera.FilmsWorld) {
            return;
        }
        foreach (var filmed in rendered.Views) {
            if (
                WorldViewInstances.IsShownDirectly(view: in filmed) &&
                !string.Equals(a: filmed.Name, b: camera.Name, comparisonType: StringComparison.Ordinal)
            ) {
                m_filmedViews.Add(item: (camera, filmed));
            }
        }
    }
    // The root a filming camera roots a view it films at, the given fractions of the camera's own extent.
    private static RenderGraphRoot FilmedRoot(in WorldView camera, in WorldView filmed, double width, double height) => new(
        Height: (camera.Height * height),
        Instance: filmed.Name,
        Width: (camera.Width * width)
    ) {
        Refresh = camera.Refresh,
    };
    // The footprints a screen-rendering instance, or a view whose screens show something, shows its reads through: a
    // source renders at its producer's negotiated extent, so any fraction demands it without sizing it, and a view a
    // screen shows at the fraction of the display its declared extent covers.
    private static List<RenderGraphFootprint> ScreenFootprints(RenderGraphInstanceSet set, WorldViewInstances rendered) {
        var footprints = new List<RenderGraphFootprint>();

        foreach (var instance in set.Instances) {
            if (instance.ExternalPackage == RenderGraphPackageCatalog.SkyEnvironment) {
                foreach (var read in instance.Reads) {
                    footprints.Add(item: new RenderGraphFootprint(Consumer: instance.Name, Producer: read.Producer, Width: 1.0, Height: 1.0));
                }
                continue;
            }
            if (
                !RendersScreens(instance: instance, rendered: rendered) &&
                !rendered.Contains(name: instance.Name)
            ) {
                continue;
            }

            foreach (var read in instance.Reads) {
                if (set.Instances[set.IndexOf(name: read.Producer)].IsSource) {
                    footprints.Add(item: new RenderGraphFootprint(
                        Consumer: instance.Name,
                        Height: 1.0,
                        Producer: read.Producer,
                        Width: 1.0
                    ));
                }

                foreach (var view in rendered.Views) {
                    if (
                        (view.Demand.HasFlag(flag: WorldViewDemand.Screen) || view.Demand.HasFlag(flag: WorldViewDemand.SkySeen)) &&
                        string.Equals(
                            a: view.Name,
                            b: read.Producer,
                            comparisonType: StringComparison.Ordinal
                        )
                    ) {
                        footprints.Add(item: new RenderGraphFootprint(
                            Consumer: instance.Name,
                            Height: view.Height,
                            Producer: view.Name,
                            Width: view.Width
                        ));
                    }
                }
            }
        }

        return footprints;
    }

    /// <summary>Drives a runtime from here on: the next <see cref="Reconcile"/> composes the document's instance set
    /// onto it.</summary>
    /// <param name="runtime">The runtime, built from the set <see cref="TryCompose"/> composed for the booted
    /// document.</param>
    /// <param name="compose">Synthesizes the default graph over the panes a document's layouts place, the views they
    /// compose (<see cref="WorldRootGraph.ViewsOf"/>) and the document's current <c>views.post</c> passes.</param>
    /// <param name="synthesized">The default graph the runtime was built with, or <see langword="null"/> when the booted
    /// document names its own root.</param>
    /// <param name="scene">The instance holding the scene in the set the runtime was built with (<see cref="TryCompose"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="runtime"/>, <paramref name="compose"/> or
    /// <paramref name="scene"/> is <see langword="null"/>.</exception>
    public void Attach(IRenderGraphInstances runtime, Func<IReadOnlyList<string>, int, IReadOnlyList<WorldViewPostPass>?, WorldRootGraph> compose, WorldRootGraph? synthesized, string scene) {
        ArgumentNullException.ThrowIfNull(argument: runtime);
        ArgumentNullException.ThrowIfNull(argument: compose);
        ArgumentNullException.ThrowIfNull(argument: scene);

        m_compose = compose;
        ResetEnvironment();
        m_lastSources = null;
        m_lastRendered = null;
        m_lastViews = null;
        m_runtime = runtime;
        m_accessSet = null;
        m_accessScratch = [];
        m_entriesByIndex = [];
        m_accessEntriesVersion = -1;
        m_comparisonLiveRoot = scene;
        m_lastComparisonRevision = 0;
        m_synthesized = synthesized;
        // The first Reconcile composes the set again and derives the screens' footprints and the views' roots from it; until
        // then the display's own reads over the scene hold.
        m_screenFootprints = DisplayFootprints(scene: scene);
        m_viewRoots.Clear();
        m_filmedViews.Clear();
        m_roots.Clear();
        ResetFootprints();
    }
    /// <summary>Returns the frame values every graph instance presents at a frame before its own pointer, camera and
    /// clock, read from the state mirror, the one presentation clock: the mirror's delivered engine tick as
    /// <c>tick</c>, and its presented engine tick at the frame's interpolation fraction, in seconds, as <c>time</c>,
    /// with the seconds it moved since the frame before as <c>timeDelta</c>. Nothing here reads a wall clock, so a
    /// frame at a given delivered tick and fraction presents the same bytes on every run.</summary>
    /// <param name="mirror">The state mirror the frame presents.</param>
    /// <param name="fraction">The frame's interpolation fraction in <c>[0, 1]</c>; an offscreen presentation passes
    /// one.</param>
    /// <param name="previousSeconds">The time the frame before presented, in seconds; a later time never reads a
    /// negative delta.</param>
    /// <returns>The frame values, with no pointer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public static ShaderFrameValues PresentedFrame(WorldStateMirror mirror, float fraction, double previousSeconds) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        var seconds = (mirror.PresentedEngineTick(fraction: fraction) / FixedTickConversion.TicksPerSecond);

        return new ShaderFrameValues(
            Pointer: Vector2.Zero,
            PointerDown: false,
            StateTick: mirror.Tick,
            Tick: mirror.EngineTick,
            Time: seconds,
            TimeDelta: Math.Max(
                val1: 0d,
                val2: (seconds - previousSeconds)
            )
        );
    }
    /// <summary>Hands every instance the runtime renders on a node the frame values the frame presents: the synthesized
    /// root, every SDF view and each row. A pane the frame shows is handed its own pointer and clock over them
    /// afterwards. Does nothing before a runtime is attached.</summary>
    /// <param name="frame">The frame values: the presented tick and presentation time, with no pointer.</param>
    public void Present(in ShaderFrameValues frame) {
        if (m_runtime is not { } runtime) {
            return;
        }

        // Every instance that renders on a node presents the frame: the synthesized root, every SDF view, and each
        // views.graphs row, which PrepareGraph then hands its own pointer and time.
        var nodes = runtime.Nodes;

        for (var index = 0; (index < nodes.Length); index++) {
            if (nodes[index] is { } node) {
                node.Frame = frame;
            }
        }
    }
    /// <summary>Starts a frame before the runtime schedules it: reconciles the accepted <c>views</c> section, installs
    /// complete candidates and polls dependency watches, and clears the previous frame's placements and cameras, leaving
    /// the footprints the synthesized root always shows. The panes published last stay published until
    /// <see cref="PublishPanes"/> replaces them.</summary>
    /// <param name="views">The accepted document's <c>views</c> section.</param>
    /// <param name="rate">The frame's presentation rate; the <c>world.rates</c> levers rate footprints only on a host paced
    /// to a display.</param>
    public void BeginFrame(WorldViewDefaults views, PresentationRate rate = default) {
        m_presentationRate = rate;
        MeasureRatedRenders();
        Reconcile(views: views);
        if (m_runtime is { } runtime) {
            BindAccess(runtime: runtime);
        }
        PumpWatches();
        ResetFootprints();
        m_placements.Clear();
        m_framing.Clear();
        m_cameras.Clear();
    }

    // Rebuilds BindAccess's ordinal side tables when the instance set or m_entries changed.
    private void EnsureAccessTables(RenderGraphInstanceSet set) {
        var count = set.Instances.Count;

        if (!ReferenceEquals(objA: set, objB: m_accessSet)) {
            m_accessSet = set;
            if (m_accessScratch.Length < count) {
                m_accessScratch = new WorldViewAccess[count];
            }
            m_accessEntriesVersion = -1;
        }
        if (m_accessEntriesVersion != m_entriesVersion) {
            if (m_entriesByIndex.Length != count) {
                m_entriesByIndex = new Entry?[count];
            }

            var instances = set.Instances;

            for (var index = 0; (index < count); index++) {
                _ = m_entries.TryGetValue(
                    key: instances[index].Name,
                    value: out m_entriesByIndex[index]
                );
            }
            m_accessEntriesVersion = m_entriesVersion;
        }
    }
    // The one place a view's access reaches the runtime, once a frame before it schedules, after the screens settled
    // their sessions' access (WorldScreenBinder.Publish). Each view renders under the route its access names
    // (IRenderGraphInstances.SetRoute); a route whose span ended resets the view's node, and every node that read it, at
    // the runtime's next frame latch, so no reader binds a picture made under the old access. An unavailable view is
    // paused as well, so its node renders nothing while it publishes nothing.
    private void BindAccess(IRenderGraphInstances runtime) {
        var set = runtime.Instances;
        var count = set.Instances.Count;

        EnsureAccessTables(set: set);

        var access = m_accessScratch.AsSpan(length: count, start: 0);

        if (ViewScenes is { } scenes) {
            scenes.ReadAccess(access: access, set: set);
        } else {
            access.Fill(value: WorldViewAccess.Open);
        }

        var nodes = runtime.Nodes;
        var entries = m_entriesByIndex;

        for (var index = 0; (index < count); index++) {
            var current = access[index];

            runtime.SetRoute(instance: index, route: current.Route);
            if (nodes[index] is { } node) {
                ApplyPause(available: current.Available, entry: entries[index], node: node);
            }
        }
    }
    private static void ApplyPause(ShaderPipelineRenderNode node, Entry? entry, bool available) =>
        node.Paused = (!available || ((entry is not null) && (entry.ClockPaused || (entry.ClockScale == 0f))));

    /// <summary>Places a pane this frame: the synthesized root shows the instance inside a normalized rect of the display,
    /// renders it at its allocation envelope, and reconstructs it at the given sharpness. An instance the root does not place
    /// is ignored, and so is a refused one (<see cref="Entry.Refusal"/>): the root draws the world beneath its slot, and
    /// nothing the root shows waits on it.</summary>
    /// <param name="instance">The <c>views.graphs</c> instance the slot names.</param>
    /// <param name="region">The slot's normalized rect.</param>
    /// <param name="sharpness">The reconstruction's sharpness, from 0 (bilinear) to 1 (clamped Catmull-Rom).</param>
    /// <param name="envelope">The extent the root reads the instance at, as fractions of the display
    /// (<see cref="WorldViewOutputRegions.Pane"/>), or <see langword="null"/> for the rect's own.</param>
    /// <returns><see langword="true"/> when the root places the instance this frame.</returns>
    public bool Place(string instance, NormalizedRect region, float sharpness, NormalizedRect? envelope = null) {
        if (
            (m_synthesized is not { Plan: not null } synthesized) ||
            !synthesized.Panes.Contains(value: instance) ||
            m_placements.ContainsKey(key: instance) ||
            (m_entries.TryGetValue(
                key: instance,
                value: out var entry
            ) && (entry.Refusal is not null))
        ) {
            return false;
        }

        m_placements.Add(
            key: instance,
            value: new RenderGraphPlacement(
                Height: region.Height,
                Left: region.X,
                Sharpness: sharpness,
                Shown: true,
                Top: region.Y,
                Width: region.Width
            )
        );
        var output = (envelope ?? region);

        m_footprints.Add(item: new RenderGraphFootprint(
            Consumer: WorldViewGraphs.MainInstance,
            Height: output.Height,
            Producer: instance,
            Width: output.Width
        ));

        return true;
    }
    /// <summary>Places a view of the world this frame: the synthesized root reads the view's producer at its rect's
    /// output extent, shown or not, so the view renders before the root first shows it, and, when the view
    /// is shown, reconstructs its output into the rect at the given sharpness. The first view is also the base the root
    /// draws everything over. A view the synthesized root does not place (one past its <see cref="WorldRootGraph.Views"/>, or any view under a
    /// graph that places none) is ignored.</summary>
    /// <param name="view">The 0-based view.</param>
    /// <param name="region">The view's normalized rect.</param>
    /// <param name="sharpness">The reconstruction's sharpness, from 0 (bilinear) to 1 (clamped Catmull-Rom).</param>
    /// <param name="shown">Whether the root draws the view's output into its rect this frame.</param>
    /// <param name="uncovered">Whether part of the display lies outside everything the root shows this frame, so the
    /// first view's place pass, when the view is not shown, writes the letterbox color everywhere rather than standing
    /// for its base (<see cref="RenderGraphPlacement.Uncovered"/>).</param>
    /// <param name="outputRegion">The stable allocation envelope, independent of the current placement.</param>
    /// <param name="letterboxColor">The working-image RGBA color the first view's pass writes where nothing is shown
    /// (<see cref="RenderGraphPlacement.LetterboxColor"/>), or <see langword="null"/> for the default.</param>
    /// <param name="crop">The part of the view's output the rect shows, as fractions of the output: left, top, width and
    /// height (<see cref="RenderGraphPlacement.Crop"/>); zero shows the whole output.</param>
    /// <returns><see langword="true"/> when the root places the view this frame.</returns>
    public bool PlaceView(int view, NormalizedRect region, float sharpness, bool shown, bool uncovered, NormalizedRect outputRegion, Vector4? letterboxColor = null, Vector4 crop = default) {
        if (
            (m_synthesized is not { Plan: not null } synthesized) ||
            (((uint)view) >= ((uint)synthesized.ViewPasses.Count))
        ) {
            return false;
        }

        m_placements[synthesized.ViewPasses[view]] = new RenderGraphPlacement(
            Crop: crop,
            Uncovered: uncovered,
            Height: region.Height,
            Left: region.X,
            LetterboxColor: letterboxColor,
            Sharpness: sharpness,
            Shown: shown,
            Top: region.Y,
            Width: region.Width
        );

        m_footprints.Add(item: new RenderGraphFootprint(
            Consumer: WorldViewGraphs.MainInstance,
            Height: outputRegion.Height,
            Producer: synthesized.Producers[view].Name,
            Width: outputRegion.Width
        ));

        return true;
    }
    /// <summary>Places every view a composed frame of the world rendered (<see cref="PlaceView"/>), each in its output rect, and records each view's camera for its producer (<see cref="SetCamera"/>). A view is shown once the world has rendered it, except a lone view covering the whole display at
    /// any render scale with no matte, which is never shown, so the root stands for the world itself: its own graph
    /// already converted it for the display. Before the world has composed a frame
    /// there are no views, but the world must still be scheduled, since it composes inside its own frame, so the first
    /// view is placed, not shown, over the whole display at native scale, which it renders at until its first frame names
    /// its views. The display counts as covered only when one rect covers it whole: a lone view standing for the world, a shown
    /// view over the whole display, or a pane that covers it (<paramref name="panesCover"/>); otherwise pixels no rect
    /// covers show the letterbox color, even while the first view is not shown.</summary>
    /// <param name="views">The views of the world's current composed frame, in view order.</param>
    /// <param name="sharpness">The reconstruction's sharpness, from 0 (bilinear) to 1 (clamped Catmull-Rom).</param>
    /// <param name="rendered">Whether the world has rendered a view into its output, by 0-based view, or
    /// <see langword="null"/> when no view has an output yet.</param>
    /// <param name="panesCover">Whether a pane the root shows this frame covers the whole display.</param>
    /// <param name="envelopes">The extent the root reads each view at, by view, as fractions of the display
    /// (<see cref="WorldViewOutputRegions.Views"/>), or <see langword="null"/> for each view's own rect; a view past
    /// the list also reads at its own rect.</param>
    /// <param name="letterboxColor">The linear RGBA color pixels no view or pane covers show, such as the matte around
    /// an engaged screen's framed view, or <see langword="null"/> for the default letterbox color.</param>
    /// <param name="mattes">The matte the root shows of each view, by view, in normalized display coordinates inside the
    /// view's rect, or <see langword="null"/> for the whole view: a seat framing the screen it engaged shows only the
    /// picture's part of its view, copied one for one (<see cref="RenderGraphPlacement.Crop"/>), and the rest of its
    /// rect is the letterbox.</param>
    /// <exception cref="ArgumentNullException"><paramref name="views"/> is <see langword="null"/>.</exception>
    public void PlaceViews(IReadOnlyList<SdfViewSnapshot> views, float sharpness, Func<int, bool>? rendered, bool panesCover, IReadOnlyList<NormalizedRect>? envelopes = null, Vector4? letterboxColor = null, Func<int, NormalizedRect?>? mattes = null) {
        ArgumentNullException.ThrowIfNull(argument: views);

        var whole = new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f);

        m_loneThroughItsPass = false;
        m_lone = false;
        if (views.Count == 0) {
            _ = PlaceView(
                letterboxColor: letterboxColor,
                outputRegion: whole,
                region: whole,
                sharpness: sharpness,
                shown: false,
                uncovered: !panesCover,
                view: 0
            );

            return;
        }

        var lone = (
            (views.Count == 1) &&
            (views[0].Region == whole)
        );
        // The lone view stands for the world itself, unshown, unless its place pass has a matte to apply, so a matted lone
        // view is shown like any other.
        var standsFor = (
            lone &&
            (mattes?.Invoke(arg: 0) is null)
        );
        var covered = (panesCover || standsFor);

        m_loneThroughItsPass = (lone && !standsFor);
        m_lone = lone;

        for (var view = 0; (view < views.Count); view++) {
            covered |= (
                ((mattes?.Invoke(arg: view) ?? views[view].Region) == whole) &&
                Shows(
                    rendered: rendered,
                    standsFor: standsFor,
                    view: view
                )
            );
        }
        for (var view = 0; (view < views.Count); view++) {
            var snapshot = views[view];

            if (
                (m_synthesized is { } synthesized) &&
                (view < synthesized.Producers.Count)
            ) {
                SetCamera(
                    camera: snapshot.Camera,
                    instance: synthesized.Producers[view].Name
                );
            }

            var matte = mattes?.Invoke(arg: view);

            _ = PlaceView(
                crop: ((matte is { } shownPart)
                    ? CropOf(part: shownPart, whole: snapshot.Region)
                    : default),
                letterboxColor: letterboxColor,
                uncovered: !covered,
                outputRegion: (((envelopes is not null) && (view < envelopes.Count))
                    ? envelopes[view]
                    : snapshot.Region),
                region: (matte ?? snapshot.Region),
                sharpness: sharpness,
                shown: Shows(
                    rendered: rendered,
                    standsFor: standsFor,
                    view: view
                ),
                view: view
            );
        }
    }

    // The part of a view's output a rect inside the view shows, as fractions of the output: left, top, width, height.
    private static Vector4 CropOf(NormalizedRect part, NormalizedRect whole) => (((whole.Width > 0f) && (whole.Height > 0f))
        ? new Vector4(
            w: (part.Height / whole.Height),
            x: ((part.X - whole.X) / whole.Width),
            y: ((part.Y - whole.Y) / whole.Height),
            z: (part.Width / whole.Width)
        )
        : default);
    // Whether a view of a composed frame is shown: once rendered, unless it stands for the world itself.
    private static bool Shows(bool standsFor, Func<int, bool>? rendered, int view) => (!standsFor && (rendered?.Invoke(arg: view) ?? false));

    /// <inheritdoc/>
    /// <remarks>A pane or view of the synthesized root the host did not place this frame is not shown, so its pass
    /// draws nothing.</remarks>
    public bool TryGet(string instance, string pass, out RenderGraphPlacement placement) {
        if (TryComparisonPlacement(instance: instance, pass: pass, placement: out placement)) { return true; }
        if (
            !string.Equals(
                a: instance,
                b: WorldViewGraphs.MainInstance,
                comparisonType: StringComparison.Ordinal
            ) ||
            (m_synthesized is not { } synthesized) ||
            (!synthesized.Panes.Contains(value: pass) && !synthesized.ViewPasses.Contains(value: pass))
        ) {
            placement = default;

            return false;
        }

        if (!m_placements.TryGetValue(
            key: pass,
            value: out placement
        )) {
            placement = default;
        }

        return true;
    }
    /// <summary>Rebases every future relative source resolution onto a newly loaded document's own directory — a
    /// <c>world.load</c>/<c>world.reload</c> that installs a document from another directory moves what a row's
    /// relative <c>source</c> resolves against, the same directory the server's override gate begins reading rows
    /// from at that same moment. Does not retroactively re-resolve an already-compiled instance; a live
    /// <see cref="QueueCompile"/> after this call is what reads the new directory.</summary>
    /// <param name="documentDirectory">The newly loaded document's directory.</param>
    public void Rebase(string documentDirectory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentDirectory);
        DocumentDirectory = Path.GetFullPath(path: documentDirectory);
    }
    /// <summary>Cancels compilations and waits for them and earlier superseded compilations to stop, so nothing this
    /// host started writes under the compiler's cache after disposal. The runtime owns the GPU instances.</summary>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        ResetEnvironment();
        Environment?.Dispose();
        foreach (var entry in m_entries.Values) {
            CancelPending(entry: entry);
        }
        m_canceledCompilations.Drain();
    }

    // Supersession and row removal never wait on the frame thread. Their canceled builds finish on their own, and
    // disposal joins them before the owner releases the compiler's directory.
    private void CancelPending(Entry entry) =>
        m_canceledCompilations.Retire(build: entry.Compilation.Detach(), discard: null);

    /// <summary>Installs complete candidates and polls dependency watches before this host frame renders.</summary>
    public void PumpWatches() {
        if (m_disposed) { return; }
        var debounce = ((Stopwatch.Frequency * WatchDebounceMilliseconds) / 1000);
        var poll = ((Stopwatch.Frequency * WatchPollMilliseconds) / 1000);

        foreach (var (name, entry) in m_entries) {
            if ((entry.Capture is { } capture) && capture.Completion.IsCompleted) {
                var result = capture.Completion.GetAwaiter().GetResult();

                entry.CompleteCapture(error: (result.Succeeded
                    ? null
                    : result.Error!.Message));
                Report?.Invoke(
                    name,
                    (result.Succeeded
                    ? $"captured {result.Path}"
                    : $"capture failed: {result.Error!.Message}")
                );
            }
            if (!ReferenceEquals(
                objA: entry.ReportedSwapError,
                objB: entry.Node.LastSwapError
            )) {
                entry.ReportedSwapError = entry.Node.LastSwapError;
                if (entry.ReportedSwapError is { } error) {
                    Report?.Invoke(
                    name,
                    $"GPU candidate refused: {error.Message}"
                );
                }
            }
            if (entry.Compilation.TryTake(
                error: out var compileError,
                result: out var compiled
            )) {
                var result = (compiled?.Result ?? new ShaderPipelineLoadResult(
                    Dependencies: [],
                    Message: compileError!.Message,
                    Pipeline: null,
                    Status: ShaderPipelineLoadStatus.Failed
                ));

                entry.LastCompile = result;
                if (result.Pipeline is { } pipeline) {
                    // A compiled candidate not yet installed — queued for the next frame, or still building — is replaced
                    // by a newer one.
                    var held = entry.Node.HasPendingCandidate;

                    try {
                        if (!Install(
                            name: name,
                            pipeline: pipeline,
                            reason: out var refused
                        )) {
                            result = result with { Message = refused, Pipeline = null, Status = ShaderPipelineLoadStatus.Failed };
                            entry.LastCompile = result;
                        } else {
                            entry.Candidate = ((compiled?.Source is { } source)
                                ? (pipeline.Plan, source)
                                : null);
                            if (held) {
                                Report?.Invoke(
                                    name,
                                    "superseded: compiled candidate"
                                );
                            }
                        }
                    } catch (Exception exception) when ((exception is InvalidOperationException or ArgumentException or NotSupportedException or InvalidDataException)) {
                        result = result with { Message = exception.Message, Pipeline = null, Status = ShaderPipelineLoadStatus.Failed };
                        entry.LastCompile = result;
                    }
                }
                entry.RefreshDependencies();
                if (result.Status == ShaderPipelineLoadStatus.Retry) { entry.ScheduleRetry(); }
                Report?.Invoke(
                    name,
                    ((result.Status == ShaderPipelineLoadStatus.Unsupported)
                    ? $"unsupported: {result.Message}"
                    : result.Message)
                );
            }
            entry.Synchronize();
            if (entry.PollWatch(
                debounceTicks: debounce,
                pollTicks: poll
            )) {
                QueueCompile(
                name: name,
                source: entry.Source
            );
            }
        }
    }
    /// <summary>Schedules a complete candidate compilation. A newer request supersedes an older result: a compilation
    /// still pending is canceled and never installed, and <see cref="Report"/> says so as <c>superseded: compilation</c>.
    /// A compiled candidate not yet installed, queued for the next frame or with its pipelines still building, is
    /// likewise replaced when the newer one compiles (<c>superseded: compiled candidate</c>). The source compiles or
    /// loads at the tier the instance's row names (<see cref="WorldViewGraph.Tier"/>).</summary>
    /// <param name="name">The instance.</param>
    /// <param name="source">The document-relative source.</param>
    public void QueueCompile(string name, string source) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        var entry = m_entries[name];
        var superseded = entry.IsCompiling;

        CancelPending(entry: entry);
        if (superseded) {
            Report?.Invoke(
                name,
                "superseded: compilation"
            );
        }
        entry.Source = source;
        entry.Tier = entry.Row?.Tier;

        var tier = entry.Tier;

        if (!WorldDocumentPaths.TryResolve(
            documentDirectory: DocumentDirectory,
            path: source,
            reason: out var unresolved,
            resolved: out var resolved
        )) {
            entry.LastCompile = new ShaderPipelineLoadResult(
                Dependencies: [],
                Message: unresolved,
                Pipeline: null,
                Status: ShaderPipelineLoadStatus.Failed
            );
            Report?.Invoke(
                name,
                unresolved
            );
            return;
        }
        if (
            (entry.WatchPath is { } watched) &&
            !string.Equals(
            a: watched,
            b: resolved,
            comparisonType: PuckPaths.Comparison
        )
        ) { entry.Watch(path: resolved); }
        entry.Compilation.Start(build: token => {
            try {
                _ = ShaderPipelineSource.TryRead(
                    name: name,
                    path: resolved,
                    reason: out _,
                    source: out var before
                );

                var loaded = Packager.LoadSource(
                    cancellationToken: token,
                    name: name,
                    path: resolved,
                    tier: tier
                );

                if (loaded.Status != ShaderPipelineLoadStatus.Compiled) {
                    return new CompileOutcome(
                        Result: loaded,
                        Source: null
                    );
                }
                // The identity a commit carries is the source this candidate was compiled from; a source that moved
                // while the loader ran retries the whole pipeline, as the loader's own source check does.
                if (
                    !ShaderPipelineSource.TryRead(
                    name: name,
                    path: resolved,
                    reason: out _,
                    source: out var after
                ) ||
                    !string.Equals(
                    a: before?.SourceIdentity,
                    b: after.SourceIdentity,
                    comparisonType: StringComparison.Ordinal
                )
                ) {
                    return new CompileOutcome(
                        Result: new ShaderPipelineLoadResult(
                            Dependencies: loaded.Dependencies,
                            Message: "Source changed during compilation; retrying the complete pipeline.",
                            Pipeline: null,
                            Status: ShaderPipelineLoadStatus.Retry
                        ),
                        Source: null
                    );
                }

                return new CompileOutcome(
                    Result: loaded,
                    Source: after
                );
            } catch (OperationCanceledException) {
                return Failed(
                    message: "compilation superseded",
                    status: ShaderPipelineLoadStatus.Failed
                );
            } catch (ShaderToolMissingException exception) {
                return Failed(
                    message: exception.Message,
                    status: ShaderPipelineLoadStatus.Unsupported
                );
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)) {
                return Failed(
                    message: exception.Message,
                    status: ShaderPipelineLoadStatus.Failed
                );
            }

            CompileOutcome Failed(string message, ShaderPipelineLoadStatus status) => new(
                Result: new ShaderPipelineLoadResult(
                    Dependencies: [resolved],
                    Message: message,
                    Pipeline: null,
                    Status: status
                ),
                Source: null
            );
        });
    }
    /// <summary>Reconciles the accepted <c>views</c> section onto the runtime before it schedules a frame: the instance
    /// set follows the section's rows and the panes its layouts place, every surviving instance keeps its node and
    /// graph, a row with a new source compiles, and a removed row's instance retires. A row whose inputs moved keeps its
    /// installed graph, rebound to them, only while it stays a graph instance and that graph declares exactly the
    /// versions the new inputs name; otherwise its source compiles anew. The set also follows the source instances the
    /// screens read (<see cref="Screens"/>), and runs when either moves. Refused mutations never reach here, and a set
    /// the runtime refuses leaves the running one in place, reported by name once, and is tried again on the next call.
    /// Does nothing before a runtime is attached.</summary>
    /// <param name="views">The accepted document's <c>views</c> section.</param>
    public void Reconcile(WorldViewDefaults views) {
        ArgumentNullException.ThrowIfNull(argument: views);

        if (m_disposed || (m_runtime is not { } runtime)) { return; }
        if (!EnvironmentChanged() && (m_lastComparisonRevision == (Comparison?.Revision ?? 0UL)) &&
            ReferenceEquals(m_lastViews, views) && ReferenceEquals(m_lastSources, Screens?.Sources)) {
            var rendered = Screens?.Views;

            if (ReferenceEquals(m_lastRendered, rendered)) { return; }
            if (m_lastRendered is { } previous && rendered is not null && m_comparisonLiveRoot is { } scene &&
                rendered.OnlySkySightChanged(previous)) {
                // A hidden layer is still read at its last image. Only its demand edge changes.
                RebuildScreenFootprints(runtime.Instances, rendered, scene);
                m_lastRendered = rendered;
                return;
            }
        }

        ReconcileChanged(
            runtime: runtime,
            views: views
        );
    }
    /// <summary>Looks up an instance the host runs without creating one.</summary>
    public bool TryGet(string name, out Entry entry) => m_entries.TryGetValue(
        key: name,
        value: out entry!
    );

    // Reconciles a views section that differs from the one last accepted. Apart from Reconcile, so the closures its
    // rebinding captures are allocated only when the section moved, never on a steady frame.
    private void ReconcileChanged(IRenderGraphInstances runtime, WorldViewDefaults views) {
        var synthesized = m_synthesized;
        var sources = Screens?.Sources;
        var rendered = (Screens?.Views ?? WorldViewInstances.Empty);

        if (views.Root is null) {
            var panes = WorldRootGraph.PanesOf(views: views);
            var composedViews = WorldRootGraph.ViewsOf(views: views);

            if (
                (synthesized is null) ||
                (synthesized.Views != composedViews) ||
                !synthesized.Panes.SequenceEqual(second: panes, comparer: StringComparer.Ordinal) ||
                !synthesized.Post.SequenceEqual(second: (views.Post ?? []))
            ) {
                try {
                    synthesized = m_compose!(arg1: panes, arg2: composedViews, arg3: views.Post);
                } catch (WorldRootGraphRefusedException exception) {
                    ReportRefusal(reason: exception.Message);

                    return;
                }
            }
        } else {
            synthesized = null;
        }

        if (!TryCompose(
            graphs: out var graphs,
            passes: PassesOf,
            reason: out var reason,
            rendered: rendered,
            comparison: Comparison,
            root: out var root,
            scene: out var scene,
            set: out var set,
            sourceSet: (sources ?? WorldSourceInstances.Empty),
            synthesized: synthesized,
            views: views
        )) {
            ReportRefusal(reason: reason);

            return;
        }

        AppendEnvironment(graphs: ref graphs, set: ref set);

        // A synthesized root this host already runs keeps the graph it has installed.
        if (ReferenceEquals(
            objA: synthesized,
            objB: m_synthesized
        )) {
            graphs = [.. graphs.Select(selector: (graph, index) => (((synthesized is not null) && string.Equals(
                a: set.Instances[index].Name,
                b: WorldViewGraphs.MainInstance,
                comparisonType: StringComparison.Ordinal
            ))
                ? null
                : graph))];
        }

        // A row whose inputs moved rebinds its installed graph to them in this same reconfiguration, whether or not its
        // source moved too: the set's reads follow the inputs, so the bindings it has may name a producer the instance no
        // longer reads. The runtime rebinds a kept pipeline without building it again. Only a graph instance whose
        // installed graph declares exactly the versions the new inputs bind is rebound: an instance that became a
        // package, or inputs naming a version the installed graph lacks, leave the slot empty for the new source.
        graphs = [.. graphs.Select(selector: (graph, index) => (((graph is null) &&
            (set.Instances[index].Kind == RenderGraphInstanceKind.Graph) &&
            m_entries.TryGetValue(
                key: set.Instances[index].Name,
                value: out var entry
            ) &&
            (entry.Installed is { } installed) &&
            (WorldDefinitionRows.FindGraph(
                graphs: views.Graphs,
                name: entry.Name
            ) is { } row) &&
            !installed.Inputs.SequenceEqual(second: InputsOf(row: row)) &&
            DeclaresExactly(
                graph: installed,
                inputs: InputsOf(row: row)
            ))
            ? (installed with { Inputs = InputsOf(row: row) })
            : graph))];

        if (!runtime.TryReconfigure(
            graphs: graphs,
            refusal: out var refusal,
            root: root,
            set: set
        )) {
            ReportRefusal(reason: $"{refusal.Code}: {refusal.Message}");

            return;
        }

        m_lastSources = sources;
        m_lastRendered = Screens?.Views;
        m_lastViews = views;
        m_comparisonLiveRoot = scene;
        m_lastComparisonRevision = (Comparison?.Revision ?? 0UL);
        m_refusal = null;
        m_synthesized = synthesized;
        RebuildScreenFootprints(set, rendered, scene);
        m_named.Clear();
        m_portals.Clear();
        m_portalsVersion++;

        foreach (var view in rendered.Views) {
            m_named.Add(item: view.Name);

            if (!view.FilmsWorld) {
                _ = m_portals.Add(item: view.Name);
            }
        }

        foreach (var portal in m_portalExtents.Keys) {
            if (!m_portals.Contains(item: portal)) {
                _ = m_portalExtents.Remove(key: portal);
            }
        }
        foreach (var portal in m_shrinking.Keys) {
            if (!m_portals.Contains(item: portal)) {
                _ = m_shrinking.Remove(key: portal);
            }
        }

        m_viewRoots.Clear();
        m_filmedViews.Clear();
        m_portalsRendered.IntersectWith(other: m_portals);

        foreach (var view in rendered.Views) {
            if (view.Demand.HasFlag(flag: WorldViewDemand.Root)) {
                m_viewRoots.Add(item: new RenderGraphRoot(
                    Height: view.Height,
                    Instance: view.Name,
                    Width: view.Width
                ));
                AddFilmedRoots(camera: in view, rendered: rendered);
            }
        }

        // Until the next frame decides what each filming camera sees, every view it films is rooted at its declared
        // extent, so the roots never name an instance the new set dropped.
        m_roots.Clear();
        m_roots.AddRange(collection: m_viewRoots);
        foreach (var (camera, filmed) in m_filmedViews) {
            m_roots.Add(item: FilmedRoot(camera: in camera, filmed: in filmed, width: filmed.Width, height: filmed.Height));
        }

        for (var index = 0; (index < graphs.Count); index++) {
            if (
                (graphs[index] is { } rebound) &&
                m_entries.TryGetValue(
                    key: set.Instances[index].Name,
                    value: out var entry
                ) &&
                (entry.Installed is not null)
            ) {
                entry.Installed = rebound;
            }
        }

        var rows = (views.Graphs ?? []);
        var desiredNames = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            if (
                (row.Source is null) ||
                (runtime.NodeOf(instance: row.Name) is not { } node)
            ) {
                continue;
            }

            desiredNames.Add(item: row.Name);

            if (
                !m_entries.TryGetValue(
                    key: row.Name,
                    value: out var entry
                ) ||
                !ReferenceEquals(
                    objA: entry.Node,
                    objB: node
                )
            ) {
                if (entry is not null) { CancelPending(entry: entry); }
                entry = new Entry { Name = row.Name, Node = node, Owner = this };
                m_entries[row.Name] = entry;
                m_entriesVersion++;
            }

            entry.Adopt(row: row);

            if (
                !string.Equals(
                a: entry.Source,
                b: row.Source,
                comparisonType: StringComparison.Ordinal
            ) ||
                (entry.Tier != row.Tier)
            ) {
                QueueCompile(
                    name: row.Name,
                    source: row.Source
                );
            }
        }

        foreach (var name in m_entries.Keys.ToArray()) {
            if (desiredNames.Contains(item: name)) { continue; }
            CancelPending(entry: m_entries[name]);
            m_entries.Remove(key: name);
            m_entriesVersion++;
        }
    }
    // Installs a compiled graph on its row's instance, binding each input the row declares to the instance it names.
    private bool Install(string name, CompiledShaderPipeline pipeline, out string reason) {
        if (
            (m_runtime is not { } runtime) ||
            (WorldDefinitionRows.FindGraph(
                graphs: m_lastViews?.Graphs,
                name: name
            ) is not { } row)
        ) {
            reason = $"no views.graphs row named '{name}' runs on the render graph";

            return false;
        }

        var graph = new RenderGraphRuntimeGraph(
            Inputs: InputsOf(row: row),
            Pipeline: pipeline
        );

        if (!runtime.TryInstall(
            graph: graph,
            instance: name,
            refusal: out var refusal
        )) {
            reason = $"{refusal.Code}: {refusal.Message}";

            return false;
        }

        m_entries[name].Installed = graph;
        reason = string.Empty;

        return true;
    }
    private static RenderGraphRuntimeInput[] InputsOf(WorldViewGraph row) => [.. (row.Inputs ?? []).Select(selector: static input => new RenderGraphRuntimeInput(
        Producer: input.Instance,
        Version: input.Resource
    ))];
    // The passes a row's instance is priced at: its compiled graph's, or one before it has compiled.
    private int PassesOf(WorldViewGraph row) => ((m_entries.TryGetValue(
        key: row.Name,
        value: out var entry
    ) && (entry.LastCompile?.Pipeline is { } pipeline))
        ? pipeline.Plan.Passes.Count
        : 1);
    // Whether a graph's external versions are exactly the ones a list of inputs binds, so the runtime can rebind it to
    // them.
    private static bool DeclaresExactly(RenderGraphRuntimeGraph graph, IReadOnlyList<RenderGraphRuntimeInput> inputs) {
        var external = graph.Pipeline.Plan.Storages
            .Where(predicate: static storage => storage.IsExternal)
            .Select(selector: static storage => storage.Name)
            .ToHashSet(comparer: StringComparer.Ordinal);
        var bound = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var input in inputs) {
            if (
                (input.Version is not { } version) ||
                !external.Contains(item: version) ||
                !bound.Add(item: version)
            ) {
                return false;
            }
        }

        return (bound.Count == external.Count);
    }
    // Reports a refused section once: Reconcile tries the section again on every call until it is accepted or replaced.
    private void ReportRefusal(string reason) {
        if (string.Equals(
            a: reason,
            b: m_refusal,
            comparisonType: StringComparison.Ordinal
        )) {
            return;
        }

        m_refusal = reason;
        Report?.Invoke(
            SetReportName,
            $"refused: {reason}"
        );
    }
    private void RebuildScreenFootprints(RenderGraphInstanceSet set, WorldViewInstances rendered, string scene) {
        m_screenFootprints = ScreenFootprints(
            rendered: rendered,
            set: set
        );
        m_screenFootprints.AddRange(collection: DisplayFootprints(scene: scene));
        if (m_synthesized is { Overlays: true }) {
            var beneath = ((Comparison is { Active: true }) ? WorldComparisonGraph.Root : scene);

            foreach (var view in rendered.Views) {
                if (view.Demand.HasFlag(flag: WorldViewDemand.Overlay) && (view.Name != beneath)) {
                    m_screenFootprints.Add(item: new RenderGraphFootprint(Consumer: WorldRootGraph.OverlayInstance,
                        Height: view.Height, Producer: view.Name, Width: view.Width));
                }
            }
        }
    }

    // The reads composed over the scene show at the whole display's extent: an active comparison's of the scene and its
    // holds, and the overlay's of whatever it draws over.
    private List<RenderGraphFootprint> DisplayFootprints(string scene) {
        var footprints = new List<RenderGraphFootprint>();
        var beneath = scene;

        if (Comparison is { Active: true } comparison) {
            footprints.AddRange(collection: WorldComparisonGraph.Footprints(
                comparison: comparison,
                liveRoot: scene
            ));
            beneath = WorldComparisonGraph.Root;
        }
        if (m_synthesized is { Overlays: true }) {
            footprints.Add(item: WorldRootGraph.OverlayFootprint(beneath: beneath));
        }

        return footprints;
    }
    // The frame's footprints and roots: the synthesized root's footprints, then every screen's, and the roots
    // (RootFilmedViews). A session's footprint holds only while its consumer sees the glass it shows on large enough to
    // render (PortalSightOf), so a portal face out of view or too small schedules no level beneath it, and spans the
    // fraction of its consumer's image that holds the glass (WorldPortalVisibility.Coverage), quantized against the
    // extent it held by the render graph's one footprint rule (RenderGraphExtent.Quantize), so a window renders at the
    // extent it is seen at and reallocates only when its need leaves the held step's shrink band.
    private void ResetFootprints() {
        MeasureDisplayShares(rates: FrameRates);
        m_footprints.Clear();
        m_heldViews.Clear();
        m_roots.Clear();
        m_roots.AddRange(collection: m_viewRoots);

        if (m_synthesized is { } synthesized) {
            m_footprints.AddRange(collection: synthesized.Footprints);
        }
    }

    // The frame's search for the windows that render while a world's meshes arrive (ReserveArrivals), by topology id:
    // the arriving worlds it has given a window, the windows it keeps (each such world's one window and every window on
    // the way to it), each view it has reached with the consumer it was reached from (-1 for a seed), the views reached in
    // the last pass and in this one, and a pass's edges.
    private readonly HashSet<object> m_arrivingWorlds = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly MarkedIndexSet m_arrivalKept = new();
    private readonly StampedIndexTable<int> m_arrivalReached = new();
    private MarkedIndexSet m_arrivalFrontier = new();
    private MarkedIndexSet m_arrivalNext = new();
    private readonly List<int> m_levelEdges = [];

    // Whether a window its consumer does not render for its own sake (out of sight, too small or occluded) renders
    // at the least share this frame so a world's meshes arrive (ReserveArrivals).
    private bool RendersForArrival(int view) => m_arrivalKept.Contains(index: view);
    // Whether such a window renders at the least share this frame: for an arrival, or to give back the storage of the
    // extent it was last seen at (ReserveShrinks).
    private bool RendersAtLeastShare(int view) => (m_arrivalKept.Contains(index: view) || m_shrinkKept.Contains(index: view));

    /// <summary>The consecutive frames a session view renders nothing before the host shrinks the storage it holds to
    /// its least share.</summary>
    public const int ParkedShrinkFrames = 120;
    /// <summary>The pixels a session view's image holds at or above which shrinking its storage is worth the rebuild.</summary>
    public const long ParkedShrinkPixels = (512L * 512L);
    /// <summary>The frames a session view may render at its least share for a shrink before the host stops asking, until
    /// the view is seen again.</summary>
    public const int ParkedShrinkLimit = 240;

    // The session views shrinking their storage, each with the frames it has rendered at its least share for it, or
    // ShrinkAbandoned once the limit passed; and the views this frame renders at their least share for one (each
    // shrinking view and every window on the way to it), by topology id.
    private readonly Dictionary<string, int> m_shrinking = new(comparer: StringComparer.Ordinal);
    private readonly MarkedIndexSet m_shrinkKept = new();

    private const int ShrinkAbandoned = -1;

    // Chooses the session views that render at their least share this frame so their storage follows what is shown. A
    // view's per-pixel storage is allocated at the extent its glass was last seen at, and a view no footprint asks for
    // renders nothing, so it would keep that extent for good: a window the player walked up to, or through, holds a
    // display's worth of storage from then on. A view no schedule rendered for ParkedShrinkFrames whose installed image
    // holds ParkedShrinkPixels or more renders at its least share (WorldPortalVisibility.ArrivalShare) until its node
    // installs that extent, which retires the larger graph as any resize does and leaves a small image for the light
    // its face emits and for the frame it is next seen in. The node's installed extent decides, never the schedule's,
    // which names the extent last asked for. A view on the way to a shrinking one renders with it, since a nested view
    // renders only when its consumer does. Only the sights that ask no footprint read the choice (RendersAtLeastShare),
    // so a window in sight that stands on an unchanged scene keeps its extent however long it renders nothing.
    private void ReserveShrinks(FootprintTopology topology) {
        m_shrinkKept.Clear();
        if (
            (m_runtime is not { } runtime) ||
            !ReferenceEquals(objA: m_portalIndexSet, objB: runtime.Instances) ||
            (m_portalIndexVersion != m_portalsVersion)
        ) {
            return;
        }

        var nodes = runtime.Nodes;
        var leastWidth = RenderGraphExtent.Pixels(display: m_displayWidth, fraction: WorldPortalVisibility.ArrivalShare);
        var leastHeight = RenderGraphExtent.Pixels(display: m_displayHeight, fraction: WorldPortalVisibility.ArrivalShare);

        for (var position = 0; (position < m_portalIndices.Length); position++) {
            var (portal, index) = m_portalIndices[position];

            if ((index < 0) || (index >= nodes.Length) || (nodes[index] is not { } node)) {
                continue;
            }

            var (width, height) = node.Extent;
            var large = (((((long)width) * height) >= ParkedShrinkPixels) && ((width > leastWidth) || (height > leastHeight)));

            if (m_shrinking.TryGetValue(key: portal, value: out var frames)) {
                if (!large) {
                    _ = m_shrinking.Remove(key: portal);
                    continue;
                }
                if (frames == ShrinkAbandoned) {
                    continue;
                }
                if (frames >= ParkedShrinkLimit) {
                    m_shrinking[portal] = ShrinkAbandoned;
                    continue;
                }
                m_shrinking[portal] = (frames + 1);
            } else if (large && (m_portalParked[position] >= ParkedShrinkFrames)) {
                m_shrinking.Add(key: portal, value: 0);
            } else {
                continue;
            }

            for (var kept = topology.IdOf(name: portal); ((kept >= 0) && m_shrinkKept.Add(index: kept)); kept = topology.ConsumingPortal[kept]) { }
        }
    }
    // Chooses the windows that render at the least share this frame so the worlds behind them show an image of their own
    // as they become resident (SdfWorldResidency.MeshesFirstArriving). Their bake and landing do not wait on it: the
    // presentation stages every residency whose meshes are arriving whether or not a view renders it
    // (SdfWorldPasses.StageMinimum). Each world whose meshes are still arriving keeps one rendered view until they are
    // resident, and a window onto it renders only if its consumer does. The search walks outward from the views that
    // render whatever the windows do (the main instance, the roots, and every producer the root reads this frame: the
    // synthesized footprint, each placed view and each pane, which m_footprints holds before the screens are decided),
    // through session windows only, a pass a level and each pass's edges in footprint order, the filming cameras after:
    // the first window reached onto an arriving world its consumer does not render is that world's one window, and it and
    // every window on the way back to a view that renders are kept. So a world behind a chain of hidden windows becomes
    // resident, a window no rendered view leads to never takes a world's place, a world many windows show keeps one of
    // them rendering, the nearest, and a resident world keeps none. A pass visits only the edges out of the views the last
    // pass reached.
    private void ReserveArrivals(FootprintTopology topology, in FootprintFrame frame) {
        m_arrivingWorlds.Clear();
        m_arrivalKept.Clear();
        m_arrivalReached.Clear();
        m_arrivalFrontier.Clear();
        m_arrivalNext.Clear();
        if (ViewScenes is not { } scenes) { return; }

        AddRenderingSeeds(topology: topology, views: m_arrivalFrontier);
        foreach (var seed in m_arrivalFrontier.Members) { m_arrivalReached.Set(index: seed, value: -1); }
        while (m_arrivalFrontier.Count > 0) {
            LevelEdges(frontier: m_arrivalFrontier, level: m_levelEdges, topology: topology);
            foreach (var edge in m_levelEdges) {
                ReachForArrival(edge: edge, frame: in frame, scenes: scenes, topology: topology);
            }
            (m_arrivalFrontier, m_arrivalNext) = (m_arrivalNext, m_arrivalFrontier);
            m_arrivalNext.Clear();
        }
    }
    // Reaches a session window from a consumer the search has reached, once: a window whose glass stands in another
    // world than its consumer's is no way onward, and one onto an arriving world no window has yet is kept with the
    // windows it was reached through.
    private void ReachForArrival(int edge, FootprintTopology topology, IWorldViewScenes scenes, in FootprintFrame frame) {
        var producer = topology.Producer[edge];

        if (!topology.Portal[producer] || m_arrivalReached.TryGetValue(index: producer, value: out _)) { return; }
        if (frame.PortalCoverage(coverage: out _, edge: edge, glass: out _) == PortalSight.Hidden) { return; }

        var consumer = topology.Consumer[edge];

        m_arrivalReached.Set(index: producer, value: consumer);
        _ = m_arrivalNext.Add(index: producer);
        if ((scenes.ArrivingWorld(consumer: topology.Names[consumer], view: topology.Names[producer]) is not { } world) || !m_arrivingWorlds.Add(item: world)) { return; }
        for (var kept = producer; ((kept >= 0) && m_arrivalKept.Add(index: kept)); kept = (m_arrivalReached.TryGetValue(index: kept, value: out var from) ? from : -1)) { }
    }

    private WorldPortalReach m_portalReach = new(senses: null);

    /// <summary>Gets or sets how a glass out of its consumer's sight is judged near enough to keep the world behind it
    /// resident (<see cref="WorldPortalReach"/>): by the walk from the consumer's seat where the seats are read, by line
    /// otherwise.</summary>
    public WorldPortalReach PortalReach {
        get => m_portalReach;
        set => m_portalReach = (value ?? throw new ArgumentNullException(paramName: nameof(value)));
    }

    // Adds the views that render whatever the windows do: the main instance, the roots, and every producer the root reads
    // this frame (the synthesized footprint, each placed view and each pane, which m_footprints holds before the screens
    // are decided). Both walks over the windows start from these; a seed no edge names leads nowhere and is left out.
    private void AddRenderingSeeds(FootprintTopology topology, MarkedIndexSet views) {
        AddSeed(name: WorldViewGraphs.MainInstance, topology: topology, views: views);
        foreach (var root in m_viewRoots) { AddSeed(name: root.Instance, topology: topology, views: views); }
        foreach (var footprint in m_footprints) { AddSeed(name: footprint.Producer, topology: topology, views: views); }
    }
    private static void AddSeed(string name, FootprintTopology topology, MarkedIndexSet views) {
        if (topology.IdOf(name: name) is >= 0 and var id) { _ = views.Add(index: id); }
    }

    // The consumers whose image this frame renders, as WantSightedWorlds walks them, and its frontier.
    private readonly MarkedIndexSet m_sightRendering = new();
    private MarkedIndexSet m_sightFrontier = new();
    private MarkedIndexSet m_sightNext = new();

    // Tells each world the frame displays or sees through glass that it is wanted this frame (IWorldViewScenes.Want): the
    // world each view the frame displays renders (the seeds: seats, operator and named cameras, panes, roots), whatever
    // its render's cadence, and each world behind a session's glass a view that renders sees, too small to render or
    // not, or whose sight is not known yet, or whose glass leads out of its sight (WorldPortalReach). A world nothing
    // displays and no rendering view wants gives its residency's tables back, and a wanted one that gave them back builds
    // them again before it shows (SdfWorldResidency.Want). This is the one door by which the presentation keeps a world
    // resident; a render observes its residency but never wants it, so a window kept rendering only for an arrival keeps
    // nothing wanted. Runs inside the host's capture, after the frame's routes are dressed, so a seat's world is the one
    // it is presented in this frame.
    //
    // Invariant: only a consumer whose image this frame renders judges the glasses in its world. The walk starts from the
    // views that render whatever the windows do (ReserveArrivals' seeds) and the windows ReserveArrivals keeps rendering
    // for an arrival, and passes on only through a window whose consumer sees it or whose sight is unknown (WantIfSighted's
    // answer), never through one out of sight, held small or merely leading: that window's camera stands where its viewer
    // would look through it, and judging its glasses from there would keep every world behind every painting in a world
    // wanted wherever the viewer stands. Runs after ReserveArrivals.
    private void WantSightedWorlds(FootprintTopology topology, in FootprintFrame frame) {
        if (ViewScenes is not { } scenes) { return; }

        m_portalReach.Sweep();
        m_sightFrontier.Clear();
        m_sightNext.Clear();
        foreach (var displayed in m_sightRendering.Members) {
            var name = topology.Names[displayed];

            scenes.Want(consumer: name, metres: float.NaN, view: name, why: "displayed");
        }
        foreach (var kept in m_arrivalKept.Members) { _ = m_sightRendering.Add(index: kept); }
        foreach (var rendering in m_sightRendering.Members) { _ = m_sightFrontier.Add(index: rendering); }
        while (m_sightFrontier.Count > 0) {
            LevelEdges(frontier: m_sightFrontier, level: m_levelEdges, topology: topology);
            foreach (var edge in m_levelEdges) {
                var producer = topology.Producer[edge];

                // A screen footprint passes the walk on only through a session window; a filming camera's view through any.
                if (((edge >= topology.ScreenCount) || topology.Portal[producer])
                    && WantIfSighted(edge: edge, frame: in frame, scenes: scenes, topology: topology)
                    && m_sightRendering.Add(index: producer)) {
                    _ = m_sightNext.Add(index: producer);
                }
            }
            (m_sightFrontier, m_sightNext) = (m_sightNext, m_sightFrontier);
            m_sightNext.Clear();
        }
    }
    // Wants the world a session view renders when its consumer sees the glass it shows on (an occluded glass is not seen,
    // PortalSightOf), its sight is not known, or the glass leads (WorldPortalReach); a view that is no portal is wanted
    // whenever its consumer renders. A glass seen too small to render (PortalSight.Small) is wanted only as it leads: it
    // shows its latest image whether or not its world holds tables (SdfWorldResidency.StandsParked), and grows into a seen
    // glass, which wakes the world while its views keep that image (SdfWorldResidency.Waking), before it shows more. Returns
    // whether the view renders with its consumer: one that is no portal, or whose glass is seen or of unknown sight.
    private bool WantIfSighted(int edge, FootprintTopology topology, IWorldViewScenes scenes, in FootprintFrame frame) {
        var consumer = topology.Names[topology.Consumer[edge]];
        var producer = topology.Names[topology.Producer[edge]];

        if (!topology.Portal[topology.Producer[edge]]) {
            scenes.Want(consumer: consumer, metres: float.NaN, view: producer, why: "rendered");
            return true;
        }
        var coverage = frame.PortalCoverage(coverage: out _, edge: edge, glass: out _);

        switch (m_edgeSights[edge].PresentedSight ?? coverage) {
            case PortalSight.Seen:
                scenes.Want(consumer: consumer, metres: float.NaN, view: producer, why: "seen");
                return true;
            case PortalSight.Unknown:
                scenes.Want(consumer: consumer, metres: float.NaN, view: producer, why: "unknown");
                return true;
        }
        if ((scenes.PortalGlass(consumer: consumer, glass: out var glass, producer: producer, world: out var world) == WorldPortalGlass.Found)
            && (m_cameras.TryGetValue(key: consumer, value: out var camera) || scenes.TryVisibilityCamera(camera: out camera, view: consumer))) {
            var lead = m_portalReach.Judge(camera: in camera, consumer: consumer, glass: glass!, seated: !topology.Portal[topology.Consumer[edge]], world: world);

            if (lead.Leads) { scenes.Want(consumer: consumer, metres: lead.Metres, view: producer, why: lead.Why); }
        }
        return false;
    }

    // The edge each screen footprint m_footprints holds from the first screen on came from (CompleteFootprints), in the
    // same order.
    private readonly List<int> m_screenEdges = [];
    // Producers requested solely to land meshes or shrink storage. A second consumer, including an explicit
    // root, can request the same producer for display. Subtract those before counting the completed schedule.
    private readonly MarkedIndexSet m_maintenanceRequests = new();
    private readonly MarkedIndexSet m_displayRequests = new();

    private FootprintTopology? m_requestTopology;

    // Finish only after this frame's cameras and placements have been composed. First form the visible graph without
    // rate holds, then measure its display shares before deciding which glass is small. Measuring last frame's pruned
    // graph would delay wake-up when a consumer grows or a portal becomes visible again.
    private void CompleteFootprints() {
        var topology = Topology;
        var frame = new FootprintFrame(host: this);

        ReserveArrivals(frame: in frame, topology: topology);
        // Preserve the seats, panes and explicit roots before provisional screen edges are added.
        m_sightRendering.Clear();
        AddRenderingSeeds(topology: topology, views: m_sightRendering);
        ReserveShrinks(topology: topology);
        m_requestTopology = topology;
        m_maintenanceRequests.Clear();
        m_displayRequests.Clear();
        AddRenderingSeeds(topology: topology, views: m_displayRequests);
        RootFilmedViews(frame: in frame, topology: topology);
        var firstScreen = m_footprints.Count;

        m_screenEdges.Clear();
        for (var edge = 0; (edge < topology.ScreenCount); edge++) {
            var footprint = m_screenFootprints[edge];
            var producer = topology.Producer[edge];

            if (!topology.Portal[producer]) {
                m_footprints.Add(item: footprint);
                m_screenEdges.Add(item: edge);
                continue;
            }

            switch (frame.PortalCoverage(
                coverage: out var coverage,
                edge: edge,
                glass: out _
            )) {
                case PortalSight.Unknown:
                    m_footprints.Add(item: footprint);
                    m_screenEdges.Add(item: edge);

                    break;
                case PortalSight.Seen:
                    var held = m_portalExtents.GetValueOrDefault(key: footprint.Producer);

                    held = (
                        Width: RenderGraphExtent.Quantize(allocated: held.Width, fraction: coverage.Width),
                        Height: RenderGraphExtent.Quantize(allocated: held.Height, fraction: coverage.Height)
                    );
                    m_portalExtents[footprint.Producer] = held;
                    m_footprints.Add(item: (footprint with {
                        Height = held.Height,
                        Width = held.Width,
                    }));
                    m_screenEdges.Add(item: edge);

                    break;
                // A window out of its consumer's sight, or too small in it, renders at the least share while a world's
                // meshes arrive through it (RendersForArrival): its world, or one behind it, then becomes resident
                // before the glass comes into view. It renders there too while its storage shrinks (ReserveShrinks).
                case PortalSight.Unseen or PortalSight.Small when RendersAtLeastShare(view: producer):
                    m_footprints.Add(item: (footprint with {
                        Height = WorldPortalVisibility.ArrivalShare,
                        Width = WorldPortalVisibility.ArrivalShare,
                    }));
                    m_screenEdges.Add(item: edge);

                    break;
                case PortalSight.Unseen:
                case PortalSight.Small:
                case PortalSight.Hidden:
                    break;
            }
        }

        MeasureDisplayShares(rates: frame.Rates);
        DecideScreenFootprints(firstScreen: firstScreen, frame: in frame, topology: topology);
        WantSightedWorlds(frame: in frame, topology: topology);
        RateEnvironmentReads();
        PublishRateReadings();
        MeasureDisplayShares(rates: frame.Rates);
        m_visiblePortals.Clear();
        for (var index = 0; (index < m_footprints.Count); index++) {
            var footprint = m_footprints[index];
            var portal = ((index >= firstScreen) ? topology.Portal[topology.Producer[m_screenEdges[(index - firstScreen)]]] : m_portals.Contains(item: footprint.Producer));

            if (portal && m_displayShares.ContainsKey(key: footprint.Consumer)) {
                _ = m_visiblePortals.Add(item: footprint.Producer);
            }
        }
        foreach (var root in m_roots) {
            if (m_portals.Contains(item: root.Instance)) {
                _ = m_visiblePortals.Add(item: root.Instance);
            }
        }
    }
    // Decides the footprints from firstScreen on (a session's glass held, rendered at the arrival share or rated; a
    // source's screens rated), each only after the footprint that shows its consumer: a consumer whose own glass is held
    // as too small renders nothing, so the footprints it would show are neither rated, counted nor listed by
    // world.rates. The display shares were measured before this pruning: a consumer they reach that no kept footprint
    // reaches keeps its footprints as they stood (never decided), and a consumer they never reach decides at once, as
    // it does with no lever on, without demanding its producer.
    private void DecideScreenFootprints(int firstScreen, FootprintTopology topology, in FootprintFrame frame) {
        ForgetSights();
        m_pending.Clear();
        m_pendingState.Clear();
        m_pendingShared.Clear();
        for (var index = firstScreen; (index < m_footprints.Count); index++) {
            m_pending.Add(item: m_footprints[index]);
            m_pendingState.Add(item: FootprintState.Waiting);
            m_pendingShared.Add(item: m_displayShares.ContainsKey(key: m_footprints[index].Consumer));
        }

        m_footprints.RemoveRange(index: firstScreen, count: (m_footprints.Count - firstScreen));
        m_demanded.Clear();
        AddSeed(name: WorldViewGraphs.MainInstance, topology: topology, views: m_demanded);
        foreach (var root in m_roots) {
            AddSeed(name: root.Instance, topology: topology, views: m_demanded);
        }
        foreach (var footprint in m_footprints) {
            AddSeed(name: footprint.Producer, topology: topology, views: m_demanded);
        }

        // Each consumer's pending footprints, threaded in pending order.
        var views = topology.Portal.Length;

        if (m_consumerHead.Length < views) { m_consumerHead = new int[views]; }
        m_consumerHead.AsSpan(start: 0, length: views).Fill(value: -1);
        CollectionsMarshal.SetCount(list: m_pendingNext, count: m_pending.Count);
        for (var index = (m_pending.Count - 1); (index >= 0); index--) {
            var consumer = topology.Consumer[m_screenEdges[index]];

            m_pendingNext[index] = m_consumerHead[consumer];
            m_consumerHead[consumer] = index;
        }
        // A footprint whose consumer has no display share decides at once, demanded or not. Then each demanded view, in the
        // order it was demanded, decides the footprints waiting on it, and every kept footprint that shows it demands its
        // producer: a producer is demanded exactly when a chain of kept footprints reaches it from a seed, each footprint
        // is decided once, and the walk is linear in the footprints.
        for (var index = 0; (index < m_pending.Count); index++) {
            if (!m_pendingShared[index]) { DecidePending(index: index, frame: in frame, topology: topology); }
        }
        for (var walked = 0; (walked < m_demanded.Count); walked++) {
            var consumer = m_demanded.Members[walked];

            if (((uint)consumer) >= ((uint)views)) { continue; }
            for (var index = m_consumerHead[consumer]; (index >= 0); index = m_pendingNext[index]) {
                if (m_pendingState[index] == FootprintState.Waiting) { DecidePending(index: index, frame: in frame, topology: topology); }
                if (m_pendingState[index] == FootprintState.Kept) { _ = m_demanded.Add(index: topology.Producer[m_screenEdges[index]]); }
            }
        }

        // The kept footprints, with their edges kept beside them in the same order (m_screenEdges).
        var keptCount = 0;

        for (var index = 0; (index < m_pending.Count); index++) {
            if (m_pendingState[index] != FootprintState.Dropped) {
                if (m_pendingState[index] == FootprintState.Waiting) {
                    _ = m_displayRequests.Add(index: topology.Producer[m_screenEdges[index]]);
                }
                m_footprints.Add(item: m_pending[index]);
                m_screenEdges[keptCount++] = m_screenEdges[index];
            }
        }
        m_screenEdges.RemoveRange(index: keptCount, count: (m_screenEdges.Count - keptCount));
    }
    // Decides one pending footprint (DecideFootprint) and records whether it was kept.
    private void DecidePending(int index, FootprintTopology topology, in FootprintFrame frame) {
        var footprint = m_pending[index];
        var kept = DecideFootprint(edge: m_screenEdges[index], footprint: ref footprint, frame: in frame, topology: topology);

        m_pending[index] = footprint;
        m_pendingState[index] = (kept ? FootprintState.Kept : FootprintState.Dropped);
    }
    // One footprint's demand: a source's screens rated, a session's glass dropped (false) when too small to render, at
    // its least share while a world's meshes arrive through it, or rated by the views lever.
    private bool DecideFootprint(int edge, ref RenderGraphFootprint footprint, FootprintTopology topology, in FootprintFrame frame) {
        var producer = topology.Producer[edge];

        if (!topology.Portal[producer]) {
            footprint = footprint with { Refresh = ScreenRefresh(footprint: in footprint, rates: frame.Rates) };

            return true;
        }

        var pixels = (m_displayShares.TryGetValue(key: footprint.Consumer, value: out var share)
            ? (Width: (share.Width * m_displayWidth), Height: (share.Height * m_displayHeight))
            : (Width: double.PositiveInfinity, Height: double.PositiveInfinity));

        switch (PortalSightOf(coverage: out var coverage, edge: edge, frame: in frame, glass: out var glass, pixels: pixels)) {
            case PortalSight.Small or PortalSight.Hidden when RendersAtLeastShare(view: producer):
                _ = m_maintenanceRequests.Add(index: producer);
                footprint = footprint with { Width = WorldPortalVisibility.ArrivalShare, Height = WorldPortalVisibility.ArrivalShare };

                return true;
            case PortalSight.Small:
            case PortalSight.Hidden:
                return false;
            case PortalSight.Seen:
                // A view seen again renders at what its glass spans, which ends a shrink and one the host gave up.
                _ = m_displayRequests.Add(index: producer);
                if (m_shrinking.Count != 0) {
                    _ = m_shrinking.Remove(key: footprint.Producer);
                }
                footprint = footprint with { Refresh = ViewRefresh(consumer: footprint.Consumer, coverage: coverage.Height, producer: footprint.Producer, glass: glass, rates: frame.Rates) };

                return true;
            case PortalSight.Unseen:
                _ = m_maintenanceRequests.Add(index: producer);
                return true;
            default:
                _ = m_displayRequests.Add(index: producer);
                return true;
        }
    }
    // Roots the views the running set roots on their own demand, then each view a root camera among them films: a
    // session only while the camera's image shows its glass large enough to render (PortalSightOf, measured in the
    // camera's own pixels), at the share of that image the glass spans, so a probe camera facing away from a portal roots
    // nothing beneath it; any other filmed view, or a session whose glass the camera's world cannot place, at the
    // camera's extent times the view's declared one.
    private void RootFilmedViews(FootprintTopology topology, in FootprintFrame frame) {
        m_roots.Clear();
        m_roots.AddRange(collection: m_viewRoots);

        for (var filmedIndex = 0; (filmedIndex < m_filmedViews.Count); filmedIndex++) {
            var (camera, filmed) = m_filmedViews[filmedIndex];
            var edge = (topology.ScreenCount + filmedIndex);

            var (width, height) = (filmed.Width, filmed.Height);

            if (topology.Portal[topology.Producer[edge]]) {
                switch (PortalSightOf(
                    frame: in frame,
                    glass: out _,
                    edge: edge,
                    coverage: out var coverage,
                    pixels: ((camera.Width * m_displayWidth), (camera.Height * m_displayHeight))
                )) {
                    case PortalSight.Seen:
                        _ = m_displayRequests.Add(index: topology.Producer[edge]);
                        (width, height) = coverage;

                        break;
                    case PortalSight.Unseen or PortalSight.Small or PortalSight.Hidden when RendersForArrival(view: topology.Producer[edge]):
                        _ = m_maintenanceRequests.Add(index: topology.Producer[edge]);
                        (width, height) = (WorldPortalVisibility.ArrivalShare, WorldPortalVisibility.ArrivalShare);

                        break;
                    case PortalSight.Unseen:
                    case PortalSight.Small:
                    case PortalSight.Hidden:
                        continue;
                    default:
                        _ = m_displayRequests.Add(index: topology.Producer[edge]);
                        break;
                }
            }

            var root = FilmedRoot(camera: in camera, filmed: in filmed, height: height, width: width);

            m_roots.Add(item: ((m_portalsRendered.Contains(item: filmed.Name) && !m_visiblePortals.Contains(item: filmed.Name))
                ? root with { Refresh = RenderGraphRefresh.EveryFrame }
                : root));
        }
    }
    // The one decision whether a consumer's image shows a session's glass this frame (PortalCoverage), and whether that
    // glass is large enough to render: a glass within its authored hold threshold is Small and holds its latest image (HoldsGlass). Every footprint and every filming camera's root of a session
    // takes its demand from here. The occlusion answer is read once an edge a frame.
    private PortalSight PortalSightOf(int edge, (double Width, double Height) pixels, out (double Width, double Height) coverage, out int glass, in FootprintFrame frame) {
        var sight = frame.PortalCoverage(
            coverage: out coverage,
            edge: edge,
            glass: out glass
        );
        var topology = frame.Topology;
        var consumer = topology.Names[topology.Consumer[edge]];
        var producer = topology.Names[topology.Producer[edge]];

        if ((sight == PortalSight.Seen) && (m_runtime?.SettledCapturePath is null) &&
            (RenderSettings is { Cull: SdfMeshCullLevel.Occlusion or SdfMeshCullLevel.Camera }) && (Pickers is { } passes) && (ViewScenes is { } scenes)) {
            ref var reading = ref m_edgeSights[edge];

            if (reading.Occlusion == 0) {
                reading.Occlusion = 1;
                if ((scenes.PortalGlass(consumer: consumer, glass: out var screen, producer: producer) == WorldPortalGlass.Found) &&
                    (m_cameras.TryGetValue(key: consumer, value: out var camera) || scenes.TryVisibilityCamera(camera: out camera, view: consumer))) {
                    var slab = WorldPortalVisibility.Slab(glass: screen!);

                    if (passes.PortalOccluded(consumer, screen!.Index, in camera, slab.Origin, slab.Right, slab.Up, slab.Thickness)) {
                        reading.Occlusion = 2;
                    }
                }
            }
            if (reading.Occlusion == 2) {
                reading.PresentedSight = PortalSight.Hidden;
                return PortalSight.Hidden;
            }
        }

        var result = (((sight == PortalSight.Seen) && HoldsGlass(rates: frame.Rates, pixels: Math.Max(val1: (pixels.Width * coverage.Width), val2: (pixels.Height * coverage.Height)), producer: producer))
            ? PortalSight.Small
            : sight);

        m_edgeSights[edge].PresentedSight = result;
        return result;
    }
    // Whether a consumer sees the glass a session it reads shows on, from its current composed camera, and how much
    // of its image the glass spans: a consumer in another world than the glass's sees none of it, and one whose camera or
    // glass is not known yet is taken to see it at the session's declared extent.
    private PortalSight ReadPortalCoverage(string consumer, string producer, out (double Width, double Height) coverage, out int glassIndex) {
        coverage = default;
        glassIndex = -1;

        if (ViewScenes is not { } scenes) {
            return PortalSight.Unknown;
        }

        switch (scenes.PortalGlass(
            consumer: consumer,
            glass: out var glass,
            producer: producer
        )) {
            case WorldPortalGlass.Elsewhere:
                return PortalSight.Hidden;
            case WorldPortalGlass.Found when (
                m_cameras.TryGetValue(
                    key: consumer,
                    value: out var camera
                ) ||
                scenes.TryVisibilityCamera(
                    camera: out camera,
                    view: consumer
                )
            ):
                if (!WorldPortalVisibility.Sees(
                    camera: in camera,
                    glass: glass!
                )) {
                    return PortalSight.Unseen;
                }

                coverage = WorldPortalVisibility.Coverage(
                    camera: in camera,
                    glass: glass!
                );
                // The glass a tier view tints: one of the boot world's screens, which its residency's tables hold.
                glassIndex = (scenes.TryPlacements(placements: out _, view: consumer) ? -1 : glass!.Index);

                return PortalSight.Seen;
            default:
                return PortalSight.Unknown;
        }
    }

    // What a consumer sees of a session's glass this frame.
    private enum PortalSight : byte {
        Unknown = 0,
        Hidden = 1,
        Seen = 2,
        // The consumer's world shows the glass, out of its camera's sight.
        Unseen = 3,
        // The consumer's camera sees the glass, too small in its image to render (PortalSightOf).
        Small = 4,
    }
}
