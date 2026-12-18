using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Presentation;
using Puck.Assets;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>One screen surface's world-space sampling frame for one frame — the polled counterpart of
/// <see cref="SdfWorldTables.SetScreenSurface"/>'s parameters, bundled so a transform provider returns one value.</summary>
/// <param name="Origin">The front face's world-space center this frame.</param>
/// <param name="Right">The world-space axis the UV's U increases along this frame (need not be pre-normalized).</param>
/// <param name="Up">The world-space axis the UV's V increases against this frame (need not be pre-normalized).</param>
/// <param name="HalfWidth">The half-extent along <paramref name="Right"/> this frame.</param>
/// <param name="HalfHeight">The half-extent along <paramref name="Up"/> this frame.</param>
public readonly record struct SdfScreenSurfaceTransform(Vector3 Origin, Vector3 Right, Vector3 Up, float HalfWidth, float HalfHeight);
/// <summary>
/// One SDF frame source made resident on the render graph's device: the world a host renders, a camera view filming
/// it, or a session. Its views are <c>sdf.world</c> instances of the render graph, each running the package's passes
/// (<see cref="SdfWorldPasses"/>) against the tables the residency holds (<see cref="SdfWorldTables"/>): once a frame it
/// captures the frame source's frame, binds its screens, uploads a changed program and packs the frame into the tables,
/// and the render graph's preparation stages it (<see cref="Stage"/>), submitting the tables' upload before any pass
/// records. Fully backend-neutral: it resolves the shared
/// device from <see cref="FrameContext.Host"/> and builds its tables once its pipeline set, leased from the composition's
/// cache and built off the frame thread, is ready.
/// <para>
/// Diegetic screens ride a separate, shading-only seam: a program declares any number of screen surfaces (see
/// <see cref="SdfProgramBuilder"/>'s screen-surface <c>ScreenSlab</c> overload), each frame the residency holds a slot
/// (<see cref="SdfWorldTables.SettleScreenSlots"/>, <see cref="SdfWorldTables.MaxScreenSurfaces"/> at once, the nearest
/// first) for each that shows a source or a glyph grid, and it binds (or unbinds) each one as its
/// <see cref="ISdfScreenSources"/> says: the image the render graph hands a view's passes for the instance the screen
/// reads, the mapping its face is drawn from and the light it casts. A screen riding a dynamic transform supplies a
/// <c>ScreenSurfaceTransforms</c> provider on its frame source, polled every frame, so its sampling frame tracks the
/// geometry the dynamic transform already moved.
/// </para>
/// <para>
/// The residency is shared by its holders: the host that created it and every view's recorder
/// (<see cref="Retain"/>). Its tables are released once the last holder releases it, after the device has finished every
/// submission that reads them.
/// </para>
/// </summary>
public sealed partial class SdfWorldResidency : IDisposable {
    private readonly int m_dynamicTransformCapacity;
    private readonly ISdfFrameSource m_frameSource;
    /// <summary>Gets the frame source the residency films: the composition of the world or scene it renders.</summary>
    public ISdfFrameSource FrameSource => m_frameSource;
    private readonly int m_instanceCapacity;
    private readonly int m_programWordCapacity;
    private readonly Func<FrameContext, bool>? m_film;
    private readonly ISdfScreenSources? m_screenSources;
    private readonly Dictionary<int, Func<SdfScreenSurfaceTransform?>> m_screenSurfaceTransforms;
    // The screens wanted resident this frame (BindScreens), the set that keeps each once, the nearness order past the
    // slots, and each glyph-grid provider's answer this frame; all reused, so a steady frame allocates nothing.
    private readonly List<int> m_wantedScreens = [];
    private readonly HashSet<int> m_wantedSeen = [];
    // The screens that show a source this frame (ShowsSource), decided once by BindScreens' walk of the sources and read
    // again when it binds the resident slots.
    private readonly HashSet<int> m_showingSources = [];
    private (float Distance, int Screen)[] m_wantedOrder = [];
    private readonly List<(int Screen, SdfScreenDecalFrame? Decal)> m_screenDecalFrames = [];

    // Completed while the residency is ready, which a view's passes await before they install (SdfWorldPasses.BuildAsync). A
    // reset replaces only a completed source, so every wait begun before the next build sees it complete; its
    // continuations never run on the frame thread that completes it: a build's await resumes as a step of its job pool
    // (JobSteps.OnJobs).
    private TaskCompletionSource m_ready = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    // Completed while the residency holds tables (EnsureTables), reset when it lets them go (ReleaseDeviceObjects).
    private TaskCompletionSource m_tablesBuilt = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    // The image-view handle each screen index was bound to by the latest recorded frame.
    // The image each screen identity was last bound to, grown on the pack thread (BindScreens) to every identity it
    // wanted, before any recording of the frame writes it.
    private nint[] m_boundScreenSources = new nint[SdfWorldTables.MaxScreenSurfaces];
    // Owned here rather than by the tables, so submission identities keep increasing across a device-loss rebuild.
    private readonly GpuWorkLedger m_work = new(
        framesInFlight: SdfWorldTables.FrameRingSize,
        name: "gpu.sdf-tables"
    );

    // The lease on the pipeline set the views record with, shared through the composition's pipeline cache, built off
    // the frame thread and kept across rebuilds until a device loss or disposal releases it.
    private readonly SdfWorldPipelineSource m_pipelines;
    private readonly SdfSkyDetails m_skyDetails;

    private SdfKernelSet m_kernels;
    /// <summary>Gets the kernels the residency records with: those it was created with, or the last set a kernel reload
    /// installed. Read on the frame thread.</summary>
    public SdfKernelSet Kernels => m_kernels;
    /// <summary>Gets this residency's per-residency change ledger (<see cref="SdfCadenceMoves"/>), isolated from every
    /// other residency in the process.</summary>
    public SdfCadenceMoves CadenceMoves { get; } = new();
    private IGpuDeviceContext? m_deviceContext;
    private SdfWorldTables? m_tables;
    // The latest captured frame, which every view of the residency renders, and whether this frame captured or packed
    // it and submitted its upload yet.
    private SdfFrame? m_frame;
    private bool m_captured;
    private bool m_submitted;
    // The capture extent: the largest extent a view asked for, which a frame source composes its regions at.
    private uint m_width;
    private uint m_height;

    private int m_holds = 1;

    private int m_debugMode;
    private DebugViewOptions m_debugOptions = DebugViewOptions.Default;
    private bool m_disposed;
    // The last captured frame's mesh draw count, which MeshDrawCount reads from another thread: the count, never the list,
    // which its producer may rewrite in place for the next frame; and how many of those draws are glass.
    private int m_meshDrawCount;
    private int m_glassDrawCount;

    // Concrete Dictionary<,> (not the read-only interface) so the per-frame foreach binds the struct enumerator instead
    // of boxing IEnumerator on the render thread every frame; the ctor copies the caller's map to match.
    private static readonly Dictionary<int, Func<SdfScreenSurfaceTransform?>> EmptyScreenSurfaceTransforms = new();

    /// <summary>Initializes a new instance of the <see cref="SdfWorldResidency"/> class, held by its creator.</summary>
    /// <param name="pipelines">The composition's pipeline catalog the residency leases its pipelines from. The device,
    /// and the services the tables record through, come from the host context each frame.</param>
    /// <param name="frameSource">The per-frame source of the scene, cameras, and viewport regions.</param>
    /// <param name="kernels">The compiled world kernel set (SPIR-V for Vulkan, DXIL for Direct3D 12).</param>
    /// <param name="name">The residency's name, which labels its uploads in a GPU capture and names its counted work.</param>
    /// <param name="width">The extent, in pixels, the frame source composes its first frame's regions at; the widest view
    /// asked for widens it (<see cref="RequestExtent"/>).</param>
    /// <param name="height">The extent's height, in pixels.</param>
    /// <param name="screenSources">What each program-declared <see cref="SdfScreenSurface.ScreenIndex"/> shows and the
    /// light it casts, read once per screen per frame, or <see langword="null"/> for a residency that binds no screen.
    /// Every image is a same-device, shader-readable image view, sampled unresampled: the one the render graph hands a
    /// view's passes for the instance a screen reads, whose lease the pass holds until its submission has finished.</param>
    /// <param name="film">Prepares the frame source for the frame's capture, returning <see langword="false"/> when it
    /// films nothing this frame, as a camera whose anchor did not resolve; the latest frame then stands. <see langword="null"/>
    /// captures every frame.</param>
    /// <param name="dynamicTransformCapacity">An optional floor on the tables' dynamic-transform slot capacity. The tables
    /// always provision at least the first frame's transform count; a host whose moving-entity population grows over the
    /// run passes its peak here so the table is sized once.</param>
    /// <param name="programWordCapacity">An optional floor on the program's packed-word capacity (see
    /// <see cref="SdfWorldTablesOptions"/>): a frame source that hot-swaps programs declares its envelope here.</param>
    /// <param name="instanceCapacity">An optional floor on the instance count the bake's instance masks are sized
    /// for.</param>
    /// <param name="meshLibrary">The library the residency's bake shares meshes through with every other residency
    /// holding it (<see cref="SdfMeshPathBake.Library"/>), or <see langword="null"/> for a library of its own.</param>
    /// <param name="capturePackingDomain">Enables worker packing for a composition whose transform and draw packers
    /// share presentation state only within this identity. Only one worker may pack a domain at a time.</param>
    /// <param name="irradianceEraBits">The bits of a lighting epoch below its era for the residency's irradiance volume
    /// (<see cref="SdfMeshIrradiance.DefaultEraBits"/> when <see langword="null"/>); a law that drives an era's rollover
    /// in a few lighting jumps narrows it.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A dimension is zero.</exception>
    public SdfWorldResidency(SdfWorldPipelineCatalog pipelines, ISdfFrameSource frameSource, SdfKernelSet kernels, string name, uint width, uint height, ISdfScreenSources? screenSources = null, Func<FrameContext, bool>? film = null, int dynamicTransformCapacity = 0, int programWordCapacity = 0, int instanceCapacity = 0, SdfMeshLibrary? meshLibrary = null, object? capturePackingDomain = null, int? irradianceEraBits = null) {
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(frameSource);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if ((capturePackingDomain is not null) && (frameSource is not SdfCompositionFrameSource)) {
            throw new ArgumentException(message: "Worker packing requires a composition frame source.", paramName: nameof(frameSource));
        }
        m_capturePackingDomain = capturePackingDomain;

        if (
            (0 == width) ||
            (0 == height)
        ) {
            throw new ArgumentException(message: "An SDF residency's extent must be non-zero.");
        }

        m_dynamicTransformCapacity = dynamicTransformCapacity;
        m_film = film;
        m_frameSource = frameSource;
        if (frameSource is SdfCompositionFrameSource composition) { composition.CadenceMoves = CadenceMoves; }
        m_height = height;
        m_instanceCapacity = instanceCapacity;
        m_kernels = kernels;
        m_pipelines = new SdfWorldPipelineSource(catalog: pipelines);
        m_reloadBuild = new BackgroundBuild<SdfWorldPipelineReload>(jobs: pipelines.Jobs);
        // Each unit weighs one, so the budget, which follows the wanted identities (ParkShadeUnit), counts units.
        m_shadeParked = new ContentAddressedLruCache<string, SdfShadePipelines>(capacity: int.MaxValue, getWeight: static _ => 1L, onEvicted: m_shadeRetired.Add);
        m_skyDetails = pipelines.SkyDetails;
        m_programWordCapacity = programWordCapacity;
        m_screenSources = screenSources;
        m_screenSurfaceTransforms = ((frameSource.ScreenSurfaceTransforms is { } transforms)
            ? new Dictionary<int, Func<SdfScreenSurfaceTransform?>>(collection: transforms)
            : EmptyScreenSurfaceTransforms);
        m_width = width;
        Name = name;
        m_ownedLibrary = ((meshLibrary is null) ? new SdfMeshLibrary() : null);
        var library = meshLibrary ?? m_ownedLibrary!;
        // An emitting group traces what it draws (SdfMeshPathBake.Emitting), by the test the volume samples emitters with.
        MeshPathBake = new SdfMeshPathBake {
            Demand = MeshDemand,
            Emitting = static (program, material) => SdfMeshIrradianceScene.Emits(appearance: program.Appearance, material: material),
            HostAccount = library.Account,
            Identity = SdfMeshStore.IdentityOf(kernels: kernels),
            LandsAhead = true,
            Library = library,
            Residency = name,
        };
        m_meshDresser = new SdfMeshDresser(bake: MeshPathBake);
        m_irradianceEraBits = irradianceEraBits;
        MeshIrradiance = CreateIrradiance();
        // A program built in the background plans its bake before the frame that adopts it, at the plan distance of the
        // frames before it (or the source's own far distance before the first frame), which a restart at another plans
        // again. The capturing thread that starts the build takes the bake's snapshot under its gate, and the build plans
        // from it and publishes the plan without the gate (SdfMeshPathBake.PlanAhead).
        frameSource.ObserveBuilds(observe: () => {
            FollowRunningCode();
            return MeshPathBake.PlanAhead(farDistance: (Volatile.Read(location: ref m_frame)?.PlanDistance ?? m_frameSource.FarDistance));
        });
        // A program the tables have no room for is wanted, and the pack that follows makes the room without making a
        // device block on the frame's thread (PrepareTables), so the source hands the program over once it fits.
        frameSource.AdmitBuilds(admits: program => {
            if ((m_tables is not { } tables) || tables.FitsProgram(program: program)) { return true; }
            Volatile.Write(location: ref m_programWanted, value: program);
            return false;
        });
    }
    // The built program the source holds back until the tables have room for it (AdmitBuilds), or null.
    private SdfProgram? m_programWanted;

    /// <summary>Gets the packs that asked for the room a built program needs and found its memory still being made.</summary>
    public long ProgramRoomWaits { get; private set; }

    // A hot-reload update applied to code the bake runs keys the meshes it bakes and stores from then on apart from the
    // build's (SdfMeshBakeIdentity.UnderRunningCode); an update elsewhere leaves the identity, and the store, as they are.
    private void FollowRunningCode() {
        var identity = MeshPathBake.Identity;
        var running = identity.UnderRunningCode(code: SdfMeshBakeClosure.Current);

        if (!ReferenceEquals(objA: identity, objB: running)) {
            MeshPathBake.Identity = running;
        }
    }

    /// <summary>Gets the residency's name.</summary>
    public string Name { get; }

    /// <summary>Gets the demand points the residency's mesh residency follows: every view of its latest captured frame,
    /// observed before the frame is dressed.</summary>
    public SdfMeshDemand MeshDemand { get; } = new();

    /// <summary>Describes the residency's mesh residency for <c>world.residency</c>: the latest bake's landing from its
    /// start, near the primary seat's eye and everywhere (<see cref="SdfMeshPathBake.DescribeResidency"/>), where the
    /// bake's work and waits go (<see cref="SdfMeshPathBake.DescribeWork"/>), its floors
    /// (<see cref="SdfMeshPathBake.DescribeFloors"/>), the store's reads, the mesh region's landing
    /// (<see cref="SdfWorldTables.DescribeLanding"/>), what the latest upload flushed of each table
    /// (<see cref="SdfWorldTables.DescribeRegionFlushes"/>), what the raster passes selected of it
    /// (<see cref="SdfWorldTables.DescribeSelection"/>), the motion scopes its passes sign with and why each last moved
    /// (<see cref="SdfWorldTables.DescribeMotion"/>), its presentation's selector
    /// (<see cref="SdfResidencySelector.Describe"/>) with the background work's one budget, the tables' fixed cost (<see cref="SdfWorldTables.DescribeFixedCost"/>), the lighting's reservation (<see cref="SdfLightingHold.Describe"/>), which buffer each shared lighting publication binds (<see cref="SdfWorldTables.DescribeLightingBind"/>), its parking and its captures (<see cref="DescribeCaptures"/>), the background GPU work's buffers
    /// (<see cref="SdfGpuWork.DescribeBytes"/>), the frame's sampled table (<see cref="SdfWorldTables.DescribeFrameSampled"/>),
    /// the latest program's emission, build and size, and the irradiance
    /// volume's probe cache.</summary>
    /// <param name="radius">The distance, in metres, from the primary seat's eye within which a group counts as near.</param>
    /// <param name="composition">The composed frame source whose programs the residency draws, when its frame source
    /// wraps one; <see langword="null"/> reads the frame source itself.</param>
    /// <returns>The description, one part a line.</returns>
    public IReadOnlyList<string> DescribeResidency(float radius, SdfCompositionFrameSource? composition = null) {
        composition ??= (m_frameSource as SdfCompositionFrameSource);
        var program = m_frame?.Program;

        return [
            MeshPathBake.DescribeResidency(radius: radius) + $" minimum={Minimum}",
            MeshPathBake.DescribeWork(),
            $"{MeshPathBake.DescribeFloors()} floor-hold={(HoldingCut ? 1 : 0)} floor-held-frames={m_heldFloorFrames}",
            $"{(MeshPathBake.Library.Disk?.DescribeReads() ?? "store=none")} {SdfMesh.DescribeRestores()}",
            (m_tables?.DescribeLanding() ?? "region=none"),
            (m_tables?.DescribeRegionFlushes() ?? "region-flushes=none"),
            (m_tables?.DescribeSelection() ?? "selection=none"),
            (m_tables?.DescribeMotion() ?? "motion-scopes=none"),
            $"shadows {(m_tables?.DescribeShadows() is { Length: > 0 } shadows ? shadows : "none")}",
            ((m_tables is { } tables) ? $"{tables.Grant.Selector.Describe()}{tables.Grant.Selector.Work.Describe()}" : "selector=none"),
            (m_tables?.DescribeFixedCost() ?? "fixed-cost=none"),
            (m_tables?.DescribePosedVertices() ?? "posed=none"),
            (m_tables?.Lighting.Describe() ?? "lighting=none"),
            (m_tables?.DescribeLightingBind() ?? "lighting-bind=none"),
            DescribeParking(),
            .. DescribeTextGrids(),
            DescribeCaptures(),
            $"{(m_tables?.GpuWork.DescribeBytes() ?? "gpu-work=none")} late-stagings={LateStagings}{(m_tables?.GpuWork.Describe() ?? string.Empty)}",
            (m_tables?.DescribeFrameSampled() ?? "frame-sampled=none"),
            $"change-history-logical-bytes transforms={(m_frame?.MovedTransforms?.StorageBytes ?? 0)} draws={(m_frame?.DrawRows.Changes?.StorageBytes ?? 0)} dresser-scratch={m_meshDresser.ScratchBytes} staging-runs={(m_tables?.DrawChangeScratchBytes ?? 0)} (array payload; headers excluded)",
            string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"program-instances={(program?.Instances.Count ?? 0)} program-words={(program?.WordCount ?? 0)} program-builds={(composition?.ProgramBuilds ?? 0)} emit-ms={(composition?.EmitMilliseconds ?? 0d):0.0} build-ms={(composition?.BuildMilliseconds ?? 0d):0.0}"),
            LightingSource is { } source ? $"lighting-follower={source.LightingName} trace-hits-device-bytes={m_probeWork?.HitBytes ?? 0}" : MeshIrradiance.DescribeCache(),
            .. MeshPathBake.DescribeDemand(),
        ];
    }

    private IEnumerable<string> DescribeTextGrids() {
        if (m_tables is not { } tables) { yield break; }
        foreach (var (screen, decal) in m_screenDecalFrames) {
            if (decal is not null) { yield return tables.DescribeTextGrid(screen); }
        }
    }

    // The package frame the residency's frame was last started for (SdfWorldPasses.Begin).
    internal long PackageFrame { get; set; }
    internal SdfGpuWork.DriveBatch? FrameDrive { private get; set; }

    /// <summary>Gets the residency's tables, or <see langword="null"/> before its pipeline set is built and its first
    /// frame captured, and after a device loss until they are rebuilt.</summary>
    public SdfWorldTables? Tables => m_tables;
    /// <summary>The mapped display inputs of the latest captured scene.</summary>
    public SdfDisplayDemand DisplayDemand => MeshDemand.Display;
    private SdfDisplayDemand m_lastDisplayDemand = SdfDisplayDemand.Empty;
    private bool m_cutPending;
    private bool m_coveredView;
    private long m_heldFloorFrames;
    internal bool HoldingCut { get; private set; }
    /// <summary>Reads readiness on the frame thread, including the dependency used by static lighting.</summary>
    public SdfResidencyReadiness Readiness {
        get {
            var device = m_tables?.MeshReadiness ?? default;
            var geometry = MeshPathBake.GeometryOutcome;
            return new(TablesGeneration: TablesGeneration,
                KernelGeneration: ShaderBatchesInstalled,
                StaticGeometryPending: StaticGeometryPending,
                BakePending: geometry == SdfProductOutcome.Pending,
                DeviceRowsPending: device.Outcome == SdfProductOutcome.Pending,
                Parked: StandsParked) {
                GeometryOutcome = geometry,
                Device = device,
                Lighting = MeasuredLighting.Readiness,
            };
        }
    }
    private bool StaticGeometryPending => MeshPathBake.KernelIdentityPending || MeshPathBake.IrradiancePending;
    /// <summary>Whether a current bake dependency prevents this scene from settling.</summary>
    public bool BakeUnsettled => MeshPathBake.GeometryOutcome == SdfProductOutcome.Pending;
    /// <summary>Names what keeps the meshes from being resident (<see cref="SdfWorldTables.MeshResidencyPending"/>),
    /// or <see langword="null"/> once resident. Read on the frame thread; never waits.</summary>
    public string? MeshResidencyPending => OwesUpload ? "its program or bindings await upload" :
        m_tables is { } tables ? tables.MeshResidencyPending() ??
            (tables.Grant.Demand.Observers.IsEmpty ? null : MeasuredLighting.ResidencyPending) : "its tables are not built";

    // The schedule can lose its last reader before a requested product lands.
    // A reservation with no capture, or one we let go, has no admitted geometry.
    internal bool HasAdmittedDemand => !IsReleased && !StandsParked &&
        (OwesPreparation || (!SightLetGo && CapturedFrame is not null));
    /// <summary>Gets whether the residency's meshes are still arriving: its bake owes the frame a mesh
    /// (<see cref="SdfMeshPathBake.Pending"/>), or its tables still owe the staged meshes' words or their upload
    /// (<see cref="SdfWorldTables.MeshesArriving"/>). Both proceed only against an upload that binds the bake's program,
    /// which a frame that renders one of its views stages, and which the presentation's minimum stages for a residency
    /// nobody renders (<see cref="OwesPreparation"/>, <see cref="SdfWorldPasses.BeginFrame"/>). A parked residency
    /// (<see cref="IsParked"/>) has nothing arriving until a reader wakes it. Read on the frame thread; never
    /// waits.</summary>
    public bool MeshesArriving => (!m_parked && (MeshPathBake.Pending || (m_tables?.MeshesArriving ?? false)));
    /// <summary>Gets whether the first visible draw still needs a mesh or its placement. An
    /// unobserved world can park once it has delivered this minimum.</summary>
    public bool MeshesFirstArriving => (!m_parked && ((MeshPathBake.OwedGroups > 0) || DrawsAwaitMeshes));
    /// <summary>Gets whether a view is still waiting for its first drawable shape. An intentionally empty
    /// world and a field view need no mesh. A single staged mesh suffices even while others keep arriving.</summary>
    public bool AwaitingFirstDraw => !m_parked && !ShowsField && (OwesFirstFrame ||
        ((MeshesFirstArriving || MeshPathBake.DressOwed()) && (m_tables is not { HasDrawableMesh: true })));
    /// <summary>Gets whether the residency owes work its preparation serves whether or not anything reads it this frame
    /// (its minimum): its source still owes a capture, its first frame has yet to show (<see cref="OwesFirstFrame"/>),
    /// its bake owes the current kernels, its meshes are arriving (<see cref="MeshesArriving"/>), whose bake plans and lands through a prepared
    /// frame, a far product is owed from it (<see cref="SdfMeshPathBake.FarDemand"/>), whose far tier lands the same way,
    /// or its lighting is settling (<see cref="SdfMeshIrradiance.Settling"/>), whose trace a prepared frame stages,
    /// so a world becomes resident and lit before its glass shows. False once all are done, when only a reader prepares
    /// it; while it is parked (<see cref="IsParked"/>), when only a reader wakes it; and while the presentation's sight
    /// has let it go (<see cref="SightLetGo"/>): no rendering view sees its glass or is led to it, so nothing shows it
    /// soon and it parks (<see cref="SdfWorldPasses.BeginFrame"/>) rather than being captured, packed and staged for a
    /// glass nobody approaches. Read on the frame thread; never waits.</summary>
    public bool OwesPreparation => MeshPathBake.HasSharedDemand || (KernelReloadOwed && m_kernelPublisher is null) ||
        (!m_parked && !SightLetGo && ((m_wantedBy is not null && CapturedFrame is null) || SourceWaiting is not null || OwesFirstFrame || HoldingCut || OwesUpload || PackRefused || MeshPathBake.KernelIdentityPending ||
            MeshesArriving || (MeshPathBake.FarDemand is not null) || MeshIrradiance.Settling));
    internal bool PickPending { get; set; }
    internal SdfResidencyMinimum Minimum {
        get {
            var need = SdfResidencyMinimum.None;
            if (PickPending) { need |= SdfResidencyMinimum.Picking; }
            if (MeshIrradiance.OwesViews) { need |= SdfResidencyMinimum.Lighting; }
            if (HoldingCut || MeshPathBake.MissingVisibleMeshes || MeshPathBake.HasSharedDemand ||
                (MeshPathBake.FarDemand is not null && MeshPathBake.OwedGroups > 0)) { need |= SdfResidencyMinimum.Coverage; }
            if (OwesFirstFrame || MeshesFirstArriving || OwesUpload || SourceWaiting is not null) {
                if (float.IsFinite(m_wantedMetres) || DisplayDemand.Observers.Length > DisplayDemand.RenderedCount) {
                    need |= SdfResidencyMinimum.Arrival;
                }
                if (LiveEmitterFaces != 0 || (m_tables?.EmitterScreens ?? 0) != 0) { need |= SdfResidencyMinimum.Emitter; }
            }
            return need;
        }
    }

    // A reader can keep the capture clock fresh without ever submitting it.
    // A producer with shared work must also wake when its waiter changes,
    // even when its own view has no pixels or has been let go.
    internal bool NeedsStaging => !m_submitted && !m_parked && (OwesUpload ||
        MeshPathBake.HasSharedDemand || (m_captured && !SightLetGo && MeshesArriving));

    // A pack can change the binding even when no draw changed. Read again after
    // the reader and minimum packs have joined on the frame thread.
    internal bool OwesUpload => !m_parked && (m_programPending || m_drainingLight ||
        m_tables is { NeedsUpload: true } or { Grant.WaitingForLight: true });
    /// <summary>Gets whether a reader refused the frame the tables hold (<see cref="RefusePackedFrame"/>) and no frame has
    /// replaced it yet. Such a residency owes a preparation whatever reads it, at once on every frame
    /// (<see cref="SdfWorldPasses.BeginFrame"/>), since its only reader may be withholding its views until the
    /// replacement is packed. Read on the frame thread.</summary>
    public bool PackRefused { get; private set; }
    /// <summary>Refuses the frame the tables hold (<see cref="PackedFrame"/>) for a reader that may not draw it while it
    /// may draw the captured one (<see cref="Frame"/>): the content hold lets go of it, so the next capture composes its
    /// world afresh rather than answering from it, and the residency owes a preparation (<see cref="OwesPreparation"/>)
    /// until a pack replaces it, so the replacement reaches the tables while the reader draws nothing. Call on the frame
    /// thread.</summary>
    public void RefusePackedFrame() {
        if (m_packedFrame is null) { return; }
        PackRefused = true;
        ForgetContent();
    }
    /// <summary>Gets whether the latest staging held a draw out of the frame because its mesh had not landed
    /// (<see cref="SdfWorldTables.DrawsAwaitMeshes"/>); <see langword="false"/> before the tables are built.</summary>
    public bool DrawsAwaitMeshes => (m_tables?.DrawsAwaitMeshes ?? false);
    /// <summary>Gets the residency's copy of its latest captured frame, which every view of the residency renders, or
    /// <see langword="null"/> before the first. The residency writes its frames again at later captures, so a reader keeps
    /// no reference past the frame it read it in.</summary>
    public SdfFrame? Frame => m_frame;
    /// <summary>The latest capture, including one waiting to be packed.</summary>
    public SdfFrame? CapturedFrame => m_pendingFrame ?? m_frame;
    /// <summary>Gets the frame the tables last packed, which the views render in place of <see cref="Frame"/> while a
    /// pipeline a newer frame records with still builds; <see langword="null"/> before the first pack. A reader that must
    /// know every frame the views may draw this frame reads both. Read on the frame thread.</summary>
    public SdfFrame? PackedFrame => m_packedFrame;
    /// <summary>Gets the screens the residency binds, or <see langword="null"/> for none.</summary>
    public ISdfScreenSources? ScreenSources => m_screenSources;



    /// <summary>Gets the last uploaded program's packed word count, or 0 before the first upload — the live half of the
    /// <c>world.budget</c> cost sheet against <see cref="ProgramWordCapacity"/>.</summary>
    public int LiveProgramWords { get; private set; }
    /// <summary>Gets the number of programs the tables have uploaded and the words those uploads wrote on the frame
    /// thread (<see cref="SdfWorldTables.ProgramWordsWritten"/>); zeros while no tables stand.</summary>
    public (long Uploads, long Words) ProgramUploads => ((m_tables is { } tables) ? (tables.ProgramUploads, tables.ProgramWordsWritten) : (0L, 0L));
    /// <summary>Gets the last uploaded program's instance count, or 0 before the first upload.</summary>
    public int LiveProgramInstances { get; private set; }
    public int LiveProgramMaterials => (m_frame?.Program.MaterialCount ?? 0);
    public int LiveDynamicTransforms => (m_frame?.DynamicTransforms.Count ?? 0);
    /// <summary>Gets the emitter faces the latest bound frame lights: each face its program declares
    /// (<see cref="SdfAppearance.EmitterFaces"/>) outside a mesh template, and each one inside a template once for every
    /// copy that draws it; 0 before the first bind.</summary>
    public int LiveEmitterFaces => m_litEmitterFaces.Count;
    /// <summary>Gets the screen slots the tables hold now (<see cref="SdfWorldTables.ResidentScreens"/>), emitter faces
    /// among them (<see cref="SdfWorldTables.EmitterScreens"/>), and the screens wanted past the slots
    /// (<see cref="SdfWorldTables.DegradedScreens"/>); zeros while no tables stand.</summary>
    public (int Resident, int Emitters, int Degraded) ScreenSlots => ((m_tables is { } tables)
        ? ((int)UInt128.PopCount(value: tables.ResidentScreens), (int)UInt128.PopCount(value: tables.EmitterScreens), tables.DegradedScreens)
        : (0, 0, 0));
    /// <summary>Gets the bounded media the latest packed frame's volume table holds (<see cref="SdfWorldTables.HeldVolumes"/>),
    /// at most <see cref="SdfWorldTables.MaxVolumes"/>, before per-ray rejection.</summary>
    public int LiveVolumes { get; private set; }
    /// <summary>Gets the latest packed frame's media whose lane held them at zero, which are not there
    /// (<see cref="SdfWorldTables.IdleVolumes"/>).</summary>
    public int IdleVolumes { get; private set; }
    /// <summary>Gets the latest packed frame's live media past the volume table, which it did not draw
    /// (<see cref="SdfWorldTables.DroppedVolumes"/>).</summary>
    public int DroppedVolumes { get; private set; }
    /// <summary>Gets the last uploaded program's residual CPU query multiplier, or 0 before the first upload.</summary>
    public float LiveProgramStepScale { get; private set; }
    /// <summary>Gets the last uploaded program's step-scale binder (see <see cref="SdfProgram.StepScaleBinder"/>), or
    /// <see langword="null"/> before the first upload and whenever nothing unscoped binds the step scale.</summary>
    public SdfStepScaleBinder? LiveProgramStepScaleBinder { get; private set; }

    /// <summary>Gets the last uploaded program's non-unit field-scope clamps, or an empty list before upload. These
    /// candidate-local bounds remain active when <see cref="LiveProgramStepScale"/> is one.</summary>
    public IReadOnlyList<SdfFieldScopeClamp> LiveProgramFieldScopeClamps { get; private set; } = [];

    /// <summary>Gets the last uploaded program's directory segment count, or 0 before the first upload.</summary>
    public int LiveProgramSegments { get; private set; }
    /// <summary>Gets how many of the last uploaded program's directory segments carry a rigid-leaf plan, or 0 before the
    /// first upload.</summary>
    public int LiveProgramRigidSegments { get; private set; }
    /// <summary>Gets the current program-word capacity, or the initial reserve before the tables are built.</summary>
    public int ProgramWordCapacity => (m_tables?.ProgramWordCapacity ?? m_programWordCapacity);
    /// <summary>Gets the bytes the tables' mesh region holds (<see cref="SdfWorldTables.MeshRegionBytes"/>), or zero before
    /// the tables are built.</summary>
    public ulong MeshRegionBytes => (m_tables?.MeshRegionBytes ?? 0UL);
    /// <summary>Gets the bytes the latest staged frame's draw records and meshes take of the mesh region
    /// (<see cref="SdfWorldTables.MeshRegionUsedBytes"/>), or zero before the tables are built.</summary>
    public ulong MeshRegionUsedBytes => (m_tables?.MeshRegionUsedBytes ?? 0UL);
    /// <summary>Gets the most bytes the mesh region places (<see cref="SdfWorldTables.MeshRegionLimitBytes"/>), or zero
    /// before the tables are built.</summary>
    public ulong MeshRegionLimitBytes => (m_tables?.MeshRegionLimitBytes ?? 0UL);
    /// <summary>Gets the bytes the tables' regions hold, by the memory they live in (<see cref="SdfWorldTables.TableBytes"/>),
    /// or none before the tables are built.</summary>
    public GpuMemoryBytes TableBytes => (m_tables?.TableBytes ?? default);
    /// <summary>Gets the mesh draws of the last captured frame, the ones the mesh region holds once the frame
    /// renders.</summary>
    public int MeshDrawCount => Volatile.Read(location: ref m_meshDrawCount);
    /// <summary>Gets how many of <see cref="MeshDrawCount"/> are glass draws (<see cref="SdfMeshDraw.Glass"/>), which
    /// the glass pass draws over the opaque image.</summary>
    public int GlassDrawCount => Volatile.Read(location: ref m_glassDrawCount);
    /// <summary>Gets whether the residency renders its current frame: its tables are built from its pipeline set, its
    /// first frame captured and packed, and every pipeline its views record with built. It is false again after a device
    /// loss until the rebuilt tables are, and while a captured frame waits for a pipeline that is still building or was
    /// refused, during which the residency holds the frame it last packed and its bake samples meanwhile. A refused
    /// kernel is built again only on a kernel reload (<see cref="RequestShaderReload"/>) or a device loss
    /// (<see cref="OnDeviceLost"/>), a refused pass pipeline on a device loss.</summary>
    public bool IsReady => ((m_tables is not null) && (m_pipelineWaiting is null) && Volatile.Read(location: ref m_ready).Task.IsCompletedSuccessfully);
    /// <summary>Gets whether every hold on the residency has been released (<see cref="Release"/>), after which it renders
    /// nothing.</summary>
    public bool IsReleased => m_disposed;
    /// <summary>Gets why the residency is not <see cref="IsReady"/>, naming its pipeline build and how far it has come,
    /// the refusal of its tables' latest build, which is retried when its inputs change, or the pipeline its frame
    /// waits on and, when that pipeline was refused, its failure, or <see langword="null"/> once it
    /// is ready. It builds a new string on each read, so a caller polls <see cref="IsReady"/> and reads this only to
    /// report.</summary>
    public string? NotReadyReason => (IsReady
        ? null
        : ((m_frame is null)
            ? ((SourceWaiting is { } waiting) ? $"residency '{Name}' has captured no frame: {waiting}" : $"residency '{Name}' has captured no frame")
            : (((m_tables is not null) && (m_pipelineWaiting is { } pipeline))
                ? ((pipeline.Refusal is { } refusal)
                    ? $"residency '{Name}' holds its frame: the '{pipeline.Name}' pipeline was refused and is built again on a kernel reload or a device loss: {refusal.Message}"
                    : $"residency '{Name}' holds its frame until the '{pipeline.Name}' pipeline is built: {m_pipelines.Describe()}")
                : (((m_tables is null) && StandsParked)
                    ? $"residency '{Name}' is parked: it gave its tables back and builds them again when a render or the sight wants it"
                    : m_pipelines.Describe()))));
    /// <summary>Gets what the residency's views wait on, coarsely, for a host to tell its player while nothing current
    /// shows: the pipelines a cold driver is still translating, with how many are built; the frame's content (its source's
    /// capture or program, or its tables); the visible floors of its meshes, with how many groups still owe the frame;
    /// its waking; or its lighting. Read on the frame thread; never waits.</summary>
    public SdfResidencyWait Wait {
        get {
            var (built, total) = m_pipelines.Progress;

            if (((m_tables is null) && (built < total)) || ((m_tables is not null) && (m_pipelineWaiting is not null))) {
                return new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shaders, Built: built, Total: total);
            }
            if ((m_frame is null) || (m_tables is null) || (SourceWaiting is not null)) {
                return new SdfResidencyWait(Kind: SdfResidencyWaitKind.Content);
            }
            if (HoldingCut || MeshesFirstArriving) {
                return SdfResidencyWait.ForShapes(owed: MeshPathBake.OwedGroups, geometry: MeshPathBake.GeometryOutcome, placement: m_tables.MeshReadiness.Outcome);
            }

            return new SdfResidencyWait(Kind: ((Waking is not null)
                ? SdfResidencyWaitKind.Waking
                : (LightingPending ? SdfResidencyWaitKind.Lighting : SdfResidencyWaitKind.Content)));
        }
    }
    /// <summary>Gets why the residency cannot become ready until something it is built from changes, or
    /// <see langword="null"/> while it is ready or what it waits on is still building: the refused build of its tables
    /// (the device, the kernels, its options or a reload retries it) or a refused pipeline its frame waits on (a kernel reload or a device loss builds it again), naming the failure. A refusal is never waited out:
    /// <see cref="SdfWorldPasses"/> reports it as its instances' refusal (<see cref="SdfWorldPasses.RefusalOf"/>), the one
    /// channel a host reads, while <see cref="NotReadyReason"/> describes the wait.</summary>
    public string? Refusal {
        get {
            if (IsReady) {
                return null;
            }
            if (m_pipelines.Refusal is not null) {
                return $"residency '{Name}': {m_pipelines.Describe()}";
            }

            return (((m_tables is not null) && (m_pipelineWaiting is { Refusal: { } refusal } waiting))
                ? $"residency '{Name}': the '{waiting.Name}' pipeline was refused and is built again on a kernel reload or a device loss: {refusal.Message}"
                : null);
        }
    }
    /// <summary>Gets the GPU work the residency's uploads recorded (<see cref="SdfWorldTables.Work"/>), published by the
    /// first <see cref="Prepare"/> of a frame that finds the upload's fence signaled; submission identities keep
    /// increasing across a device-loss rebuild.</summary>
    public IGpuWorkSource Work => m_work;
    /// <summary>Gets the GPU objects the residency's tables have created, over its whole life.</summary>
    public IWorkCounterSource WorkLifetime => m_work;
    /// <summary>Gets or sets the SDF debug view mode every view's pass block carries from the next frame.</summary>
    public int DebugMode {
        get => m_debugMode;
        set {
            m_debugMode = value;

            if (m_tables is not null) {
                m_tables.DebugMode = value;
            }
        }
    }
    /// <summary>Gets or sets what the debug view reads beside its mode (<see cref="DebugMode"/>), which every view's pass
    /// block carries from the next frame.</summary>
    public DebugViewOptions DebugOptions {
        get => m_debugOptions;
        set {
            m_debugOptions = value;

            if (m_tables is not null) {
                m_tables.DebugOptions = value;
            }
        }
    }

    /// <summary>Copies the currently uploaded packed program for inspection, or returns an empty array before the tables
    /// are built. The caller owns the copy; editing it cannot change the renderer.</summary>
    /// <returns>The live program's 32-bit words, excluding reserved capacity and per-frame transform/grid buffers.</returns>
    /// <remarks>Call on the render pump thread, as with the live console diagnostics. This performs a CPU copy, not a GPU
    /// readback. The packed format follows <see cref="SdfProgram"/> and is not a durable asset format.</remarks>
    public uint[] CopyLiveProgramWords() => (m_tables?.CopyLiveProgramWords() ?? []);
    /// <summary>Returns the image-view handle a screen was bound to by the latest recorded frame.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The handle, or zero for a screen bound to nothing (one holding no slot included), before the first frame
    /// and after a device loss.</returns>
    public nint BoundScreenSource(int screen) {
        var bound = m_boundScreenSources;

        return ((((uint)screen) < ((uint)bound.Length)) ? bound[screen] : 0);
    }
    /// <summary>Takes another hold on the residency, which <see cref="Release"/> gives back.</summary>
    /// <exception cref="ObjectDisposedException">Every hold has been released.</exception>
    public void Retain() {
        var holds = Volatile.Read(location: ref m_holds);

        while (true) {
            ObjectDisposedException.ThrowIf(condition: (holds <= 0), instance: this);

            var observed = Interlocked.CompareExchange(comparand: holds, location1: ref m_holds, value: (holds + 1));

            if (observed == holds) {
                return;
            }

            holds = observed;
        }
    }
    /// <summary>Gives back a hold; the last one hands the residency's tables, irradiance, meshes and pipeline set to the
    /// device's retirement (<see cref="GpuDeviceRetirement"/>), which releases them once the device has finished every
    /// submission that reads them, so releasing a residency with views still in flight never waits for the queue. A
    /// residency with no device, before its first frame or after a loss, releases them at once.</summary>
    public void Release() {
        if (Interlocked.Decrement(location: ref m_holds) != 0) {
            return;
        }

        m_disposed = true;
        // The bake's groups end from here as the release lets them go, which is no bake finishing.
        MeshPathBake.EndReports();
        // The tables wait in the retirement from here, and their background work's service leaves the host's waits now
        // rather than keeping them reachable until it drains.
        if (m_tables is { } retiring) { retiring.Grant.Selector.ForgetLighting(retiring.Grant); }
        m_tables?.GpuWork.Unregister();
        if (m_deviceContext is { } device) {
            device.Services.Retirement.Retire(item: new Puck.Abstractions.DisposeOnce(action: () => ReleaseDeviceObjects(deviceLost: false)));
        } else {
            ReleaseDeviceObjects(deviceLost: false);
        }
    }

    // The one release of the residency's device objects: its tables, its pipeline set and specializations, and a kernel
    // reload in flight. A final release runs once, after the last hold: at once without a device, otherwise from the
    // device's retirement once no submission reads the objects (GpuDeviceRetirement.Poll, on the frame thread), or at its
    // drain after a loss or at teardown; it also lets go of the residency's bake, lighting and meshes. A loss keeps those,
    // reports every shading submission as unproven and readies the residency to rebuild on the recreated device.
    //
    // Nothing here waits for a build: a pipeline lease still being taken, a last lease whose creation is still in the
    // driver, a specialization's compile and a reload's builds are each retired into the catalog's table, which outlives
    // the residency and discards each on the pool as it finishes, and a reload's kernel compiles are canceled without
    // waiting. A loss alone then drains that table, since no lease of the lost device may outlive its recovery; the host's
    // teardown drains it before the device goes.
    private void ReleaseDeviceObjects(bool deviceLost) {
        JoinPack();
        if (deviceLost) {
            LoseShade();
            Array.Clear(array: m_boundScreenSources);
            m_frameSource.NotifyDeviceLost();
        } else {
            MeshIrradiance.Dispose();
        }
        // The signals reset before the tables go, as a park's do (Park).
        ResetReady();
        Reset(source: ref m_tablesBuilt);
        if (m_tables is { } tables) {
            if (deviceLost) {
                MeshPathBake.ForgetTables(tables);
                HoldingCut = m_cutPending = m_coveredView = false;
                m_heldFloorFrames = 0;
            }
            tables.Dispose();
        }
        Volatile.Write(location: ref m_tables, value: null);
        m_probeTables = null;
        m_probeWork = null;
        m_drainingLight = false;
        ForgetContent();
        CancelShaderReload(reason: (deviceLost ? "the device was lost" : "the residency was released"));
        ReleaseShadePipelines();
        m_pipelines.Release(retired: m_pipelines.Catalog.RetiredBuilds);
        if (deviceLost) {
            m_pipelines.Catalog.RetiredBuilds.Drain();
            m_work.Invalidate();
            m_deviceContext = null;
        } else {
            m_meshDresser.Dispose();
            MeshPathBake.Retire();
            m_ownedLibrary?.Dispose();
            // Its frames' claims on their programs go last, after every holder that reads them through a frame.
            foreach (var capture in m_captures) { capture.Release(); }
            m_frozen.Release();
            m_frameSource.ReleaseFrames();
        }
    }

    // The library the residency made for itself when its host shared none, which it disposes on its last release.
    private readonly SdfMeshLibrary? m_ownedLibrary;

    /// <summary>Gives back the creator's hold (<see cref="Release"/>).</summary>
    public void Dispose() => Release();
    /// <summary>Returns a task that completes once the residency is ready (<see cref="IsReady"/>), for a build on the thread
    /// pool, which awaits it and holds no thread meanwhile. It never completes on the frame thread's stack.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The task, canceled with <paramref name="cancellationToken"/>.</returns>
    public Task WaitReadyAsync(CancellationToken cancellationToken) =>
        Volatile.Read(location: ref m_ready).Task.WaitAsync(cancellationToken: cancellationToken);
    /// <summary>Returns the residency's tables (<see cref="Tables"/>) once it holds them, which is once the bake's kernels
    /// are built and before the frame's other pipelines are, so a build that adds pipelines of its own starts them beside
    /// the rest rather than after them. A park between the tables' build and the continuation waits for the next tables.
    /// It never completes on the frame thread's stack.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The tables, or a task canceled with <paramref name="cancellationToken"/>.</returns>
    public Task<SdfWorldTables> WaitTablesAsync(CancellationToken cancellationToken) =>
        TablesAfterAsync(cancellationToken: cancellationToken, signal: static residency => Volatile.Read(location: ref residency.m_tablesBuilt));
    /// <summary>Returns the residency's tables once it is ready (<see cref="IsReady"/>), for a build on the job pool. A
    /// park between readiness and the continuation waits for the next readiness. It never completes on the frame thread's
    /// stack.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The tables, or a task canceled with <paramref name="cancellationToken"/>.</returns>
    public Task<SdfWorldTables> WaitReadyTablesAsync(CancellationToken cancellationToken) =>
        TablesAfterAsync(cancellationToken: cancellationToken, signal: static residency => Volatile.Read(location: ref residency.m_ready));

    // Waits on a signal the tables complete, then takes the tables. A park or release resets its signals before it lets
    // the tables go (Park, ReleaseDeviceObjects), so tables missing behind the signal the wait completed on mean a newer
    // signal stands, which the wait takes in turn; missing behind the same signal is a broken invariant, refused by name
    // rather than waited on in a loop.
    private async Task<SdfWorldTables> TablesAfterAsync(Func<SdfWorldResidency, TaskCompletionSource> signal, CancellationToken cancellationToken) {
        while (true) {
            var awaited = signal(arg: this);

            await awaited.Task.WaitAsync(cancellationToken: cancellationToken).OnJobs();
            if (Volatile.Read(location: ref m_tables) is { } tables) { return tables; }
            if (ReferenceEquals(objA: awaited, objB: signal(arg: this))) {
                throw new InvalidOperationException(message: $"Residency '{Name}' completed a tables signal without holding tables.");
            }
        }
    }
    /// <summary>Blocks, on the frame thread between frames, until the pipeline builds the residency's frames started have
    /// finished, successfully or not: its pipeline set's, its region-copy and mesh pass pipelines', and a kernel reload's.
    /// It takes nothing and starts nothing, so the next frame (<see cref="Prepare"/>) builds the tables, refuses a failed
    /// build or installs the reload as it would had frames been produced meanwhile. It serves a host that produces frames
    /// on its own thread and has nothing to present until the builds finish, such as an offscreen capture, which would
    /// otherwise produce empty frames while it waits.</summary>
    /// <param name="cancellationToken">The token that ends the wait; the builds keep running.</param>
    /// <returns><see langword="true"/> when a build was in flight, which has finished since; <see langword="false"/> when
    /// none was: the tables are built, their build was refused, or no frame has started a build, so only another frame
    /// can change what the residency presents.</returns>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public bool WaitPipelineBuilds(CancellationToken cancellationToken) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        var waited = m_pipelines.WaitFinished(cancellationToken: cancellationToken);

        if (!m_reloadBuild.IsPending && (m_reloadLoad is { IsCompleted: false } load)) {
            // A failed load is reported by the next frame, which finishes the request.
            load.WaitFinished(cancellationToken: cancellationToken);

            return true;
        }

        return m_reloadBuild.WaitFinished(cancellationToken: cancellationToken) | waited;
    }
    /// <summary>Starts a frame: forgets the frame captured, packed and uploaded in the previous one, so the frame's first
    /// read of the residency captures the current one. The render graph's package calls it once per produced frame, before
    /// the frame is scheduled, for every residency it holds whether or not the frame reads it.</summary>
    /// <param name="frameSeconds">The presentation interval the frame spans, in seconds, or zero when the caller keeps no
    /// presentation clock. A frame that captured nothing hands its interval to the next capture, so a residency nothing
    /// read for several frames advances its source by all of them when it is read again.</param>
    public void BeginFrame(double frameSeconds = 0) {
        JoinPack();
        BeginObservation();
        BeginArrivals();
        if (m_begun && !m_captured) {
            m_skippedSeconds += m_frameSeconds;
            // A frame nothing read shows the player nothing of the residency: its background work takes the least weight.
            // Its demand stands: a view read on a cadence (a rated window, a held glass, a sky at its tier's refresh) still
            // shows the image it last rendered, so its readers still count. The demand leaves with its views or a park
            // (ParkDemand); dropping it on every unread frame would list each reader as gone and back again, and its tiers
            // would be planned again with nothing moving.
            m_tables?.GpuWork.Weigh(share: 0d);
        }
        m_begun = true;
        m_tables?.ForgetViewInputs();
        m_tables?.BeginShadowFrame();
        m_frameSeconds = Math.Max(val1: frameSeconds, val2: 0);
        m_captured = false;
        m_captureCause = HostPrepareCause.Other;
        m_capturePacking = default;
        m_pack = PackStage.None;
        m_packFrame = null;
        m_packDevice = null;
        m_submitted = false;
        FrameDrive = null;
    }

    /// <summary>Gets the presentation time, in seconds, from the frame the residency last captured to the frame it has
    /// started: the started frame's span and the spans of the frames before it that captured nothing. The minimum of a
    /// residency nothing reads is rated by it (<see cref="SdfWorldPasses.BeginFrame"/>).</summary>
    internal double SecondsSinceCapture => (m_skippedSeconds + m_frameSeconds);

    // Whether a frame has started, the interval the current frame spans, and the intervals of the frames since the last
    // capture that captured nothing (BeginFrame), which the next capture's source advances by beside its own.
    private bool m_begun;
    private double m_frameSeconds;
    private double m_skippedSeconds;
    /// <summary>Widens the extent the frame source composes its frames at to cover a view's.</summary>
    /// <param name="width">The view's width, in pixels.</param>
    /// <param name="height">The view's height, in pixels.</param>
    public void RequestExtent(uint width, uint height) {
        m_width = Math.Max(val1: m_width, val2: width);
        m_height = Math.Max(val1: m_height, val2: height);
    }
    /// <summary>Returns the frame the residency renders this frame, capturing it from the frame source now when it has not
    /// captured it yet: a routed residency takes its host's frame before capturing its own, so both render with the
    /// same presentation clock and latched routes.</summary>
    /// <param name="context">The host's frame context, whose presentation delta and interpolation fraction the capture
    /// reads.</param>
    /// <returns>The frame, or <see langword="null"/> when the residency has filmed none yet.</returns>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    public SdfFrame? HostFrame(in FrameContext context) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if (!m_captured) { Capture(context: in context); }

        return m_frame;
    }
    /// <summary>Prepares the frame: captures it, builds the tables once the pipeline set is ready, applies a pending kernel
    /// reload and the glyph atlas, binds the screens, uploads a changed program and packs the frame into the tables. It
    /// runs once a frame, whichever of the residency's views asks first.</summary>
    /// <param name="context">The host's frame context, which resolves the device.</param>
    /// <returns><see langword="true"/> when the tables hold a frame the views can render.</returns>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    public bool Prepare(in FrameContext context) {
        JoinPack();
        _ = HostFrame(context: in context);
        _ = BeginPack(context: in context);
        RunPack();
        EndPack();

        return m_renders;
    }

    // The frame's one preparation in three steps, whose answer Prepare repeats for the rest of the frame. BeginPack and
    // EndPack run on the frame thread; RunPack runs on whichever thread holds the residency between them, the frame
    // thread or one partition of a fork the frame thread joins before it ends the pack (SdfWorldPasses.ReadsPrepared).
    //
    // Invariant: RunPack reads and writes only this residency, its tables, bake, lighting and exposures, the frame it
    // packs and the device, never another residency or the host that filmed the frame. It holds because everything of
    // the preparation that asks the host (the screens' sources, surfaces, decals and texts) or changes the device's
    // programs is done in BeginPack, and the upload is submitted in EndPack; a step added to the preparation that reads
    // outside the residency belongs in BeginPack. Nothing checks it but SubmitOnce's refusal inside a partition.
    private enum PackStage : byte {
        None,
        Begun,
        Ran,
        Ended,
    }

    private PackStage m_pack;
    // What BeginPack resolved for RunPack: the frame the tables take and the device they are on.
    private SdfFrame? m_packFrame;
    private IGpuDeviceContext? m_packDevice;
    private FrameContext m_packContext;

    /// <summary>Gets whether the frame's packing may run beside other residencies' as a partition of a fork: it has
    /// begun, and the frame neither locks presentation to a tick nor converges its lighting, both of which settle
    /// their work inside the preparation and wait for it there.</summary>
    internal bool PacksBeside => ((m_pack == PackStage.Begun) && (m_packFrame is { TickLocked: false, ConvergesLighting: false }) && !HoldsFrame);

    /// <summary>Begins the frame's preparation on the frame thread, once a frame: publishes the uploads whose fences
    /// signaled, builds the tables once their pipelines are ready, applies a pending reload and the glyph atlas, binds
    /// the screens, and uploads a changed program.</summary>
    /// <param name="context">The host's frame context, which resolves the device.</param>
    /// <param name="jobs">The pool the pack forks its moved slots' judgements across, or <see langword="null"/> to
    /// judge them on the packing thread.</param>
    /// <returns><see langword="true"/> when the frame is left to <see cref="RunPack"/>; <see langword="false"/> when the
    /// preparation has already begun this frame or settled its answer here (no frame, no tables, or a frame held while
    /// a pipeline builds), or the residency stands parked (<see cref="StandsParked"/>), which settles nothing for the
    /// frame.</returns>
    internal bool BeginPack(in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs = null) {
        if (m_pack != PackStage.None) { return false; }
        // The ledger publishes an upload once a frame finds its fence signaled, standing frames included, so the one
        // upload a still view renders from is read back even though no later upload follows it.
        Span<long> marks = stackalloc long[(BeginPackSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_work.Poll();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!PrepareTables(context: in context, device: out var device, frame: out var frame)) {
            m_renders = false;
            // A preparation that finds the residency standing parked builds nothing and settles nothing, so a render the
            // frame asks for later (Stage, BeginStage) wakes it and prepares it whole in this same frame.
            if (!StandsParked) { m_pack = PackStage.Ran; }
            return false;
        }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_packExchanged = MeshPathBake.ExchangeAhead(m_tables!, m_meshDresser);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (m_packExchanged) {
            MeshPathBake.JoinDemandMeasure();
            DressCaptured(frame);
        }
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_packDevice = device;
        m_packFrame = frame;
        m_packContext = context;
        m_tables!.Jobs = jobs;
        // Before any view of the frame binds the World set: shared lighting reduced from a withdrawn source binds neutral.
        m_tables.SettleLightingPublications(latch: (context.Latch.IsLatched ? context.Latch : DeliveryLatch.Capture()));
        m_pack = PackStage.Begun;
        NotePrepared();
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: BeginPackSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long begin");
        return true;
    }
    // The door whose ask opened this frame's capture (HostFrameWork.CurrentCause at the capture), which a preparation no
    // door names (the frame's packing round, SdfWorldPasses.ReadsPrepared) counts under; Other before any capture.
    private HostPrepareCause m_captureCause;

    // Counts a capture opened past the film gate under the door that asked for it, in the iteration produce measures and
    // process-wide (SdfCaptureWork.Opened).
    private void NoteOpened() {
        HostFrameWork.NoteCapture(cause: m_captureCause);
        SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.Opened(cause: m_captureCause));
    }
    // Counts a preparation begun under the door that asked for it, or the cause of the frame's capture when none names
    // itself (SdfCaptureWork.Prepared).
    private void NotePrepared() {
        var cause = HostFrameWork.CurrentCause;

        if (cause == HostPrepareCause.Other) { cause = m_captureCause; }
        HostFrameWork.NotePrepare(cause: cause);
        SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.Prepared(cause: cause));
    }

    // The steps a long preparation's diagnostic line names, in the order BeginPack runs them: publishing the uploads
    // whose fences signaled, preparing the tables (a changed program's upload among it), exchanging the products that
    // wait ahead of the draws, dressing again after an exchange, and settling the lighting publications.
    private static readonly string[] BeginPackSteps = ["poll", "tables", "exchange", "dress", "settle"];
    /// <summary>Packs the frame <see cref="BeginPack"/> left into the tables and stages its meshes, shading, lighting
    /// and exposure. It runs on one thread, which need not be the frame thread, and touches only the residency's own
    /// state. A pack already running beside the frame thread (<see cref="PackAhead"/>) is joined instead.</summary>
    internal void RunPack() {
        JoinPack();
        RunPackHeld();
    }

    // The pack run beside the frame thread (PackAhead), as an offload of the pool at the frame's class (a fork of one
    // partition, JobPool.Open), until a door joins it (JoinPack).
    //
    // Invariant: while the pack runs on its offload, the frame thread changes nothing the pack reads or writes of this
    // residency. The pack keeps to the residency (the RunPack invariant above), so the frame thread can go on with other
    // residencies' captures; every member of this residency that steps its frame or reads what the pack writes joins
    // the offload first: BeginFrame, Upkeep, Prepare (and through it Stage, BeginStage and SdfWorldPasses.IsUnchanged), RunPack, EndPack,
    // Park and the release of the device objects. Frame and Tables stand while the pack runs: BeginPack set both, and
    // the pack replaces neither. Nothing checks a new member that reads pack state without joining; review holds that.
    private JobPool? m_packPool;
    private JobPool.ForkOperation m_packFork;
    private PackAheadUnit? m_packAheadUnit;
    private bool m_packPosted;
    // Whether the calling thread runs a residency's pack ahead, where the frame's submission is refused as it is in any
    // partition (SubmitOnce) and the pack's own doors join nothing.
    [ThreadStatic] private static bool PackingAhead;

    private sealed class PackAheadUnit(SdfWorldResidency owner) : Puck.Abstractions.Jobs.IJobPartitions {
        public void Run(int partition) {
            PackingAhead = true;
            try { owner.RunPackHeld(); } finally { PackingAhead = false; }
        }
    }

    /// <summary>Hands the frame's pack, once <see cref="BeginPack"/> left it, to a worker of the frame's pool as an
    /// offload at the frame's class, where it runs beside the frame thread until a door of the residency joins it; the
    /// frame thread goes on meanwhile with work that touches no state of this residency (other residencies' captures). A
    /// frame whose pack keeps to the frame thread (<see cref="PacksBeside"/>) is left to <see cref="RunPack"/>, and so is
    /// every pack where the pool is serial.</summary>
    /// <param name="jobs">The frame's pool, the one <see cref="BeginPack"/> was given.</param>
    /// <returns><see langword="true"/> when the pack was handed to the pool.</returns>
    internal bool PackAhead(JobPool jobs) {
        ArgumentNullException.ThrowIfNull(argument: jobs);
        if (m_packPosted || !PacksBeside || jobs.Serial) { return false; }
        m_packPool = jobs;
        m_packPosted = true;
        try {
            jobs.Open(body: (m_packAheadUnit ??= new PackAheadUnit(owner: this)), fork: ref m_packFork, jobClass: JobClass.Frame, partitions: 1);
        } catch {
            // A pack run here (every frame fork's slot held) that threw is joined at once: the throw reaches the caller.
            m_packPosted = false;
            m_packFork = default;
            throw;
        }
        SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.PackedAhead);
        return true;
    }
    // Joins the pack PackAhead posted, if any, and takes it: what it wrote may be read, and what it read may change, once
    // this returns; a pack no worker has started runs here. Rethrows what the pack threw. The frame thread's door; the
    // pack's own partition never joins itself.
    private void JoinPack() {
        if (!m_packPosted || PackingAhead) { return; }

        var pool = m_packPool!;

        if (!pool.HasRun(fork: in m_packFork)) { SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.PackAheadWaits); }
        // The pack works on this residency's state, so the door returns only once it has finished. A pack that threw is
        // joined too, and the throw reaches the caller.
        try {
            pool.Join(fork: ref m_packFork);
        } finally {
            m_packPosted = false;
            m_packFork = default;
        }
    }
    private bool m_packExchanged;

    private void RunPackHeld() {
        if (m_pack != PackStage.Begun) { return; }
        try {
            m_renders = PackPrepared(context: in m_packContext, device: m_packDevice!, frame: m_packFrame!);
        } finally {
            m_packFrame = null;
            m_packDevice = null;
            m_pack = PackStage.Ran;
        }
    }
    /// <summary>Ends the frame's preparation on the frame thread: weighs the background work by the share of the display
    /// the frame is shown over, and submits the upload of tables whose frame waits on a pipeline.</summary>
    internal void EndPack() {
        JoinPack();
        if (m_pack != PackStage.Ran) { return; }
        m_pack = PackStage.Ended;
        RefreshLightOverlay();
        // The background work draws on the presentation's budget by the share of the display the frame is shown over, and
        // the bake's work is ordered against other residencies' by it on the workers and the memory room they share.
        if (m_frame is { } shown) {
            // Give an approaching seat full background weight without changing
            // the window area that pressure and presentation actually see.
            var share = shown.DisplayDemand.HasArrival ? 1f : shown.DisplayAreaShare;
            MeshPathBake.Weight = share;
            if (m_tables is { } weighed) {
                weighed.Grant.Minimum = Minimum;
                weighed.GpuWork.Weigh(share: share);
                weighed.GpuWork.AwaitedShare = shown.AwaitedWorkShare;
            }
        }
        // Tables whose frame waits on a pipeline still serve their background work: the upload is what lets the bake
        // bind the program the construction uploaded, so it samples while the driver compiles the rest.
        if (!m_renders && (m_tables is { } tables) && (m_pipelineWaiting is not null)) { SubmitOnce(tables: tables); }
    }

    // Binds one screen slot's glyph-cell grid, or clears the slot when its provider shows no dense text this frame.
    private static void BindScreenDecal(SdfWorldTables tables, int screenIndex, SdfScreenDecalFrame? frame) {
        if (frame is { } decal) {
            tables.SetScreenDecal(
                screenIndex: screenIndex,
                columns: decal.Columns,
                rows: decal.Rows,
                distanceRange: decal.DistanceRange,
                cellWords: decal.Cells.Span
            );
        } else {
            tables.ClearScreenDecal(screenIndex: screenIndex);
        }
    }
    // The preparation's first half (BeginPack): everything that asks the host or changes what the device holds beside the
    // tables' own regions. Returns false when the residency has no frame, device or tables, or holds its packed frame
    // while a pipeline builds.
    private bool PrepareTables(in FrameContext context, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out IGpuDeviceContext? device, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfFrame? frame) {
        frame = (m_pendingFrame ?? m_frame);
        device = null;
        if (m_tables is null && m_kernelPublisher is not null) { ApplyFollowedShaderReload(); }
        if (
            (frame is null) ||
            !context.Host.TryResolveCapability<IGpuDeviceContext>(capability: out var resolved) ||
            !EnsureTables(
                device: resolved,
                frame: frame
            )
        ) {
            return false;
        }
        device = resolved;

        var tables = m_tables!;
        Span<long> marks = stackalloc long[(PrepareTablesSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Volatile.Read(location: ref m_programWanted) is { } wanted) {
            if (tables.TryReserveProgram(program: wanted)) { Volatile.Write(location: ref m_programWanted, value: null); } else { ProgramRoomWaits++; }
        }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        ApplyPendingShaderReload();
        tables.ReconcileGlyphAtlas(atlas: m_frameSource.GlyphAtlas);
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        tables.DebugMode = m_debugMode;
        tables.DebugOptions = m_debugOptions;
        tables.DebugLabel = Name;
        tables.MeshDemand = MeshDemand;
        tables.Grant.Demand = DisplayDemand;
        tables.Grant.Minimum = Minimum;
        BindScreens(
            frame: frame,
            tables: tables
        );

        // Screen DECALS (the material-level text tier): a resident screen showing dense reading text this frame binds its
        // glyph-cell grid, asked of its provider once in BindScreens; a null result clears the slot back to the image or
        // unbound-glass path.
        foreach (var (screenIndex, decal) in m_screenDecalFrames) {
            BindScreenDecal(frame: decal, screenIndex: screenIndex, tables: tables);
        }
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();

        // Surface texts (text paints): the slots whose glyphs changed since the tables last wrote them.
        if (m_frameSource.SurfaceTexts is { } surfaceTexts) {
            surfaceTexts.Refresh();
            tables.SyncSurfaceTexts(source: surfaceTexts);
        }
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();

        if (!ReferenceEquals(
            objA: frame,
            objB: m_packedFrame
        )) {
            // A frame waits while a pipeline its views record with still builds.
            if (tables.FrameWaiting() is { } waiting) {
                m_pipelineWaiting = waiting;
                m_pendingFrame = frame;
                m_frame = (m_packedFrame ?? frame);
                ResetReady();
                StartShadeWaiting(device: resolved, frame: frame);
                return false;
            }
            if (m_programPending) {
                // A program whose pipelines are still building, or were refused, is not uploaded: the residency holds the
                // frame it last packed, which the live program's views render, until they are built, as any rebuild does.
                m_programPending = false;
                UploadProgram(
                    delta: frame.ProgramDelta,
                    program: frame.Program,
                    tables: tables
                );
            }
            // The frame the pack takes is the residency's frame from here, on the frame thread, so a pack running beside
            // it (PackAhead) leaves Frame standing.
            m_frame = frame;
            m_pendingFrame = null;
        }
        marks[5] = System.Diagnostics.Stopwatch.GetTimestamp();

        // UploadProgram installs the authored local faces. Place them after it, including on the first presented frame.
        var localSurfaces = frame.Program.Appearance.ScreenSurfaces;

        for (var index = 0; (index < localSurfaces.Count); index++) {
            var local = localSurfaces[index];

            if (local.TransformSlot < 0) { continue; }
            var face = PlaceSurface(frame, local);
            tables.SetScreenSurface(face.ScreenIndex, face.Origin, face.Right, face.Up, face.HalfWidth, face.HalfHeight);
        }
        foreach (var (screenIndex, provider) in m_screenSurfaceTransforms) {
            if (provider() is { } transform) {
                tables.SetScreenSurface(
                    screenIndex: screenIndex,
                    origin: transform.Origin,
                    right: transform.Right,
                    up: transform.Up,
                    halfWidth: transform.HalfWidth,
                    halfHeight: transform.HalfHeight
                );
            }
        }
        marks[6] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: PrepareTablesSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long tables");

        return true;
    }
    // The steps a long table preparation's diagnostic line names, in the order PrepareTables runs them: reserving a wanted
    // program's room, a pending reload and the glyph atlas, the screens and their decals, the surface texts, a new frame's
    // pipeline check and program upload, and the screen surfaces' faces.
    private static readonly string[] PrepareTablesSteps = ["reserve", "reload", "screens", "texts", "program", "surfaces"];
    // The preparation's second half (RunPack), which keeps to the residency's own state: packs the frame, or stages the
    // meshes that landed for a frame that stands, then stages shading, the bake's view of the tables, lighting and
    // exposure. Returns whether the tables hold a frame the views can render.
    [HotPath]
    private bool PackPrepared(in FrameContext context, IGpuDeviceContext device, SdfFrame frame) {
        var tables = m_tables!;

        // A frame the tables packed already, as when the frame source filmed nothing this frame, stands as it was.
        if (m_packExchanged || m_packedReach != tables.Grant.ResidentReach || !ReferenceEquals(
            objA: frame,
            objB: m_packedFrame
        )) {
            using (HostFrameWork.Measure(HostFrameWorkPart.Pack)) { tables.Pack(frame: frame); }
            m_packedReach = tables.Grant.ResidentReach;
            SignContent(frame: frame, tables: tables);
            m_packedFrame = frame;
            PackRefused = false;
            (LiveVolumes, IdleVolumes, DroppedVolumes) = (tables.HeldVolumes, tables.IdleVolumes, tables.DroppedVolumes);
        } else {
            // The frame stands, but meshes its draws name can have landed since it was packed.
            tables.StageLandedMeshes(frame: frame);
        }
        tables.AdvanceHitBound();
        tables.StageFieldView(view: FieldView, frame: frame, shows: ShowsField);

        // The shading selection follows the frame the passes record (the one the tables hold), never a pending one.
        PrepareShade(device: device, frame: m_frame!);
        FollowRunningCode();
        MeshPathBake.ObserveResidency(tables: tables);
        // A moving eye can outpace its prediction, just as a hard cut can.
        // Preserve the last complete view in either case. A first binding
        // has no such image and can still follow a warm residency in place.
        var rendered = MeshDemand.Display.RenderedCount > 0;
        var missing = MeshPathBake.MissingVisibleMeshes;
        HoldingCut = rendered && ((m_coveredView && missing) ||
            ((m_cutPending || HoldingCut) && (missing || MeshPathBake.DressOwed() || tables.DrawsAwaitMeshes)));
        if (HoldingCut) { m_heldFloorFrames++; }
        else if (rendered && !missing && !tables.DrawsAwaitMeshes && MeshPathBake.Program is not null) { m_coveredView = true; }
        m_cutPending = false;
        using (HostFrameWork.Measure(HostFrameWorkPart.Lighting)) {
            // Only a frame whose lighting converges waits for the bake's gate to read its static meshes exactly; any other
            // reads a held gate as meshes still owed, which paces a scene refresh rather than the frame.
            var bakePending = (m_frame!.ConvergesLighting || m_frame.TickLocked)
                ? StaticGeometryPending
                : (MeshPathBake.KernelIdentityPending || MeshPathBake.IrradiancePendingUnlessHeld);

            StageLighting(tables, m_frame, bakePending);
        }
        // Latch readiness for this whole frame. A worker finishing after preparation cannot make an image whose
        // exposure was held stand for converged lighting. The next preparation publishes and meters that result.
        LightingPending = (m_frame!.ConvergesLighting && MeasuredLighting.Settling);
        // A locked tick adapts once its complete geometry supplies the meter, not over partial mesh arrivals.
        if ((!m_frame.TickLocked || !MeshPathBake.Pending) && !LightingPending) {
            using (HostFrameWork.Measure(HostFrameWorkPart.Exposure)) {
                Exposures.Stage(frame: m_frame, irradiance: MeasuredLighting, seconds: ExposureSeconds(context: in context, frame: m_frame));
            }
        } else {
            Exposures.Hold();
        }
        tables.ViewExposures = Exposures;
        VolumeLight.Stage(frame: m_frame, held: tables.HeldVolumesOf(frame: m_frame), irradiance: MeasuredLighting);
        tables.VolumeLight = VolumeLight;

        tables.UpdateTablesSignature();
        // The views render once every pipeline they record with is built; the residency is ready then.
        m_pipelineWaiting = tables.FrameWaiting();

        if (m_pipelineWaiting is not null) {
            ResetReady();
            return false;
        }

        MeshPathBake.ObserveCoverage(tables.PassValues.LandingReach, HoldingCut || FrameWithheld || SourceWaiting is not null || Waking is not null);
        NoteFrameShown();
        _ = Volatile.Read(location: ref m_ready).TrySetResult();

        return true;
    }

    /// <summary>Stages the frame: prepares it (<see cref="Prepare"/>), then submits its upload and pumps the tables'
    /// background GPU work against it (<see cref="SdfGpuWork.Pump"/>), or drives it while the graph withholds the frame
    /// (<see cref="FrameWithheld"/>, <see cref="SdfGpuWork.Drive"/>), once a frame, whoever asks first. The render graph's
    /// preparation asks for every scheduled render that reads the residency, inside the frame's open batch and before any
    /// node records (<see cref="SdfWorldPasses.PrepareRender"/>), so no node's recording pays for the frame's shared work.
    /// A frame that waits on a pipeline is staged by its preparation instead, which no render may ask for.</summary>
    /// <param name="context">The host's frame context.</param>
    /// <returns><see langword="true"/> when the residency has tables, whose frame is staged; <see langword="false"/> before
    /// they are built.</returns>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    public bool Stage(in FrameContext context) {
        ClaimWake();
        _ = Prepare(context: in context);

        if (m_tables is not { } tables) { return false; }
        SubmitOnce(tables: tables);

        return true;
    }
    // Submits the frame's upload and pumps the tables' background work against it, once a frame: the one place the
    // frame's upload is submitted, which only the frame thread may reach. A recording forked onto the job pool finds it
    // done (SdfWorldPasses.PrepareResidency) and refuses rather than submit from another thread.
    private void SubmitOnce(SdfWorldTables tables) {
        Span<long> marks = stackalloc long[SubmitSteps.Length + 1];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!OpenSubmit(tables: tables)) { return; }
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        tables.RecordUpload();
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        tables.CloseUpload();
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        ServeSubmitted(tables: tables);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: SubmitSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long submit");
    }
    // The parts of a residency's frame submission its diagnostic line names: opening the upload, recording it, closing
    // (submitting) it and pumping the background work against it.
    private static readonly string[] SubmitSteps = ["open", "record", "close", "serve"];
    // The steps a publish's diagnostic line names, in the order PublishCaptured runs them.
    private static readonly string[] PublishSteps = ["demand", "observe", "dress"];
    // Opens the frame's one submission on the frame thread (SdfWorldTables.OpenUpload); false when the frame's upload is
    // already submitted. The upload's recording then runs on whichever thread holds the tables
    // (SdfWorldTables.RecordUpload), and SubmitOnce closes it on the frame thread.
    private bool OpenSubmit(SdfWorldTables tables) {
        if (m_submitted) { return false; }
        if (JobPool.InPartition || PackingAhead) {
            throw new InvalidOperationException(message: $"Residency '{Name}' was asked to stage its frame from a forked recording; only the frame thread's preparation may.");
        }
        m_submitted = true;
        tables.HoldsFrame = HoldsFrame;
        tables.OpenUpload();
        return true;
    }
    // Pumps the tables' background work against the upload just published. A withheld frame presents nothing, so the work
    // it waits on, its meshes or its lighting, is driven at the GPU's pace.
    private void ServeSubmitted(SdfWorldTables tables) => ServeWork(drive: FrameWithheld, tables: tables, withheld: false);

    /// <summary>Opens the frame's staging for a caller that records several residencies' uploads side by side
    /// (<see cref="SdfWorldPasses.RendersScheduled"/>): prepares the frame, then opens its upload on the frame thread.
    /// The caller then runs <see cref="RecordStage"/> on any one thread and <see cref="EndStage"/> on the frame
    /// thread.</summary>
    /// <param name="context">The host's frame context.</param>
    /// <returns><see langword="true"/> when the upload is open and waits to be recorded; <see langword="false"/> when the
    /// residency has no tables, its frame is already staged, or the frame is one whose staging keeps to the frame thread
    /// (a locked tick, a converging capture or a withheld frame), which <see cref="Stage"/> stages.</returns>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    internal bool BeginStage(in FrameContext context) {
        ClaimWake();
        _ = Prepare(context: in context);
        if ((m_tables is not { } tables) || m_submitted || FrameWithheld || HoldsFrame || (m_frame is not { TickLocked: false, ConvergesLighting: false })) { return false; }
        return OpenSubmit(tables: tables);
    }
    /// <summary>Records the upload <see cref="BeginStage"/> opened (<see cref="SdfWorldTables.RecordUpload"/>), touching
    /// only the residency's tables.</summary>
    internal void RecordStage() => m_tables!.RecordUpload();
    /// <summary>Submits the upload <see cref="RecordStage"/> recorded, deferred in the frame's open batch, on the frame
    /// thread; <see cref="EndStage"/> then hands it to the queue and publishes it.</summary>
    internal void QueueStage() => m_tables!.QueueUpload();
    /// <summary>Hands the upload <see cref="QueueStage"/> submitted to the queue, with every upload queued before it,
    /// publishes it and pumps the tables' background work, on the frame thread.</summary>
    internal void EndStage() {
        var tables = m_tables!;

        tables.HandOffUpload();
        tables.PublishUpload();
        ServeSubmitted(tables: tables);
    }
    /// <summary>Returns the tables the frame is staged in (<see cref="Stage"/>), for a pass that records against them,
    /// staging it late (<see cref="StageLate"/>) when nothing has yet.</summary>
    /// <param name="context">The host's frame context.</param>
    /// <returns>The tables, which hold the frame the pass renders.</returns>
    /// <exception cref="InvalidOperationException">The residency has no tables, since a pass records only once its
    /// residency is ready, or it is asked to stage from a forked recording.</exception>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    public SdfWorldTables Staged(in FrameContext context) => (StageLate(context: in context)
        ? m_tables!
        : throw new InvalidOperationException(message: $"Residency '{Name}' has no tables to render: {NotReadyReason}"));
    /// <summary>Stages a frame the render graph's preparation did not reach (a graph that installed during the frame with
    /// a package the schedule did not name), counting it (<see cref="LateStagings"/>); does nothing to a staged frame. A
    /// recorder asks it as it prepares its recording on the frame thread, before the recording forks.</summary>
    /// <param name="context">The host's frame context.</param>
    /// <returns><see langword="true"/> when the frame is staged; <see langword="false"/> before the tables are
    /// built.</returns>
    /// <exception cref="InvalidOperationException">The frame is unstaged and this is a forked recording.</exception>
    /// <exception cref="ObjectDisposedException">The residency is released.</exception>
    public bool StageLate(in FrameContext context) {
        if (m_submitted) { return true; }
        using (HostFrameWork.Attribute(cause: HostPrepareCause.Late)) {
            if (!Stage(context: in context)) { return false; }
        }
        LateStagings++;
        return true;
    }

    /// <summary>Gets the frames a recording staged because the frame's preparation had not (<see cref="StageLate"/>); zero
    /// while every recording finds the frame's shared work done before it begins.</summary>
    public long LateStagings { get; private set; }

    /// <summary>Serves the residency's upkeep, whether or not anything reads it this frame: pumps the tables' background GPU
    /// work (<see cref="SdfGpuWork.Pump"/>), which answers the jobs that completed and runs their callbacks, then submits
    /// the next while the budget allows, among them the bake's sampling (the work of a frame the residency withholds,
    /// <see cref="FrameWithheld"/>, is that frame's own, which the budget does not meter); publishes the uploads whose
    /// fences have signaled; and polls retired device objects and answers a memory trim the process account asked for.
    /// Tables whose background work failed (<see cref="SdfGpuWork.Faulted"/>), whether in this pump, in a staging's or
    /// in a step inside the host's wait, are given back and built again at the next preparation, the failure reported:
    /// the failure is the residency's, and the frame and every other residency go on. Called on the frame thread at the
    /// top of each frame, before any residency prepares; a residency with no tables keeps nothing to serve, beyond giving
    /// back the lighting of one parked past <see cref="SdfResidencyParking.ForgetLightingSeconds"/>.</summary>
    /// <exception cref="DeviceLostException">The device was lost.</exception>
    public void Upkeep() {
        JoinPack();
        if (m_disposed) { return; }
        if (MeshPathBake.HasSharedDemand || (KernelReloadOwed && m_kernelPublisher is null) || PickPending) {
            if (PressureFallback) { RestorePressure(); }
            ClaimWake();
        }
        if (m_kernelPublisher is not null && KernelReloadOwed && (StandsParked || SightLetGo)) { m_deferredReloads++; }
        ForgetParkedLighting();
        if (m_tables is not { } tables) { return; }
        // A binding revision needs an upload before another background job can
        // use the tables. A stored device loss must still reach the host pump.
        if (tables.BindsBackgroundWork || tables.GpuWork.Faulted) {
            ServeWork(drive: false, tables: tables, withheld: FrameWithheld);
        }
        if (tables.GpuWork.Faulted) {
            RenewFaultedTables(tables: tables);
            return;
        }
        m_work.Poll();
        if (tables.ServiceMemoryTrim()) { m_upkeepTrims++; }
        else { m_quietPolls++; }
    }
    // The one door the residency serves its tables' background work through (Upkeep, ServeSubmitted): pumps it, or drives
    // it for a withheld frame. A failure of that work is the residency's outcome, not the host's, as a failed recording is
    // its render node's (ShaderPipelineRenderNode.ContainsRecordFailure): the service is left faulted (SdfGpuWork.Fail),
    // the residency's next upkeep gives its tables back and names the failure (RenewFaultedTables), and the frame, every
    // other residency and the host go on. A device loss is the host's to recover from and passes, the one a step inside
    // the host's wait kept among them, which the faulted service's pump throws; a service faulted by anything else is not
    // served again.
    private void ServeWork(SdfWorldTables tables, bool drive, bool withheld) {
        var work = tables.GpuWork;

        if (work.Faulted && (work.Failure is not DeviceLostException)) { return; }
        try {
            if (!drive) { work.Pump(tables: tables, withheld: withheld); }
            else if (FrameDrive is { Gathering: true } batch) { batch.Add(tables); }
            else { work.Drive(tables); }
        } catch (Exception error) when (error is not DeviceLostException) {
            work.Fail(exception: error);
        }
    }
    /// <summary>Returns the image a screen samples this frame from the images a view's render graph hands its pass, taking
    /// the image's lease into the frame's lease list the first time a pass of the frame samples it.</summary>
    /// <param name="view">The view's index in the residency's frame, whose own read the screen samples
    /// (<see cref="ISdfScreenSources.ReadOf"/>).</param>
    /// <param name="screen">The program-declared screen index.</param>
    /// <param name="reads">The images the pass's instance reads that its graph binds to no version, or
    /// <see langword="null"/>.</param>
    /// <param name="latch">The frame's delivery latch.</param>
    /// <param name="leases">The frame's lease list, which retires the lease after the frame's submission.</param>
    /// <param name="publication">The publication of the acquired view, or default for an unknown image.</param>
    /// <returns>The image view, or zero when the screen shows nothing this frame.</returns>
    public nint ScreenImage(int view, int screen, RenderGraphExternalReads? reads, in DeliveryLatch latch, LeaseRetireList leases, out ReferenceRevision publication) {
        ArgumentNullException.ThrowIfNull(argument: leases);
        publication = default;

        var handle = (((ScreenRead(reads: reads, screen: screen, view: view) is var index and >= 0) &&
            (reads is not null) &&
            reads.TrySample(imageViewHandle: out var sampled, publication: out publication, index: index, latch: in latch, leases: leases))
            ? sampled
            : 0);

        if (((uint)screen) < ((uint)m_boundScreenSources.Length)) { m_boundScreenSources[screen] = handle; }

        return handle;
    }
    /// <summary>Returns the instance a screen shows in one view (<see cref="ISdfScreenSources.ReadOf"/>), whose image
    /// the screen samples.</summary>
    /// <param name="view">The view's index in the residency's frame.</param>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The instance's name, or <see langword="null"/> for a screen that shows none.</returns>
    public string? ScreenProducerOf(int view, int screen) => ScreenReadOf(m_screenSources, m_packedFrame, view, screen);

    private static string? ScreenReadOf(ISdfScreenSources? sources, SdfFrame? frame, int view, int screen) =>
        frame is not null && (uint)view < (uint)frame.Views.Count && frame.Views[view].ScreenBindings is { } bindings
            ? bindings.InstanceOf(screen)
            : sources?.ReadOf(screen: screen, view: view);
    /// <summary>Returns where the read a screen samples in one view lies among the images a view's render graph hands
    /// its pass: the instance the screen shows in that view (<see cref="ScreenProducerOf"/>). The image, its lease and
    /// its publication are that read's (<see cref="RenderGraphExternalReads"/>).</summary>
    /// <param name="view">The view's index in the residency's frame.</param>
    /// <param name="screen">The program-declared screen index.</param>
    /// <param name="reads">The images the pass's instance reads that its graph binds to no version, or
    /// <see langword="null"/>.</param>
    /// <returns>The read's position in <paramref name="reads"/>, or -1 when the screen samples none of them.</returns>
    public int ScreenRead(int view, int screen, RenderGraphExternalReads? reads) => (
        ((reads is not null) && (ScreenProducerOf(view, screen) is { } producer))
            ? reads.IndexOf(producer: producer)
            : -1
    );

    /// <summary>Gets the detail rows the residency's sky counts its runs and layers in, the composition's one set
    /// (<see cref="SdfWorldPipelineCatalog.SkyDetails"/>).</summary>
    public SdfSkyDetails SkyDetails => m_skyDetails;

    /// <summary>Returns the counts a view of the residency allocates its counted scratch by at an extent: one viewport,
    /// and the provisioned instances and their mask words (<see cref="CapacityRevision"/>).</summary>
    /// <param name="width">The view's width, in pixels.</param>
    /// <param name="height">The view's height, in pixels.</param>
    /// <returns>The counts.</returns>
    public ShaderPipelineStorageCounts CountsAt(uint width, uint height) => CountsFor(height: height, instances: CountedInstances, width: width) with {
        MeshDrawMaskWords = (ulong)DrawMaskWords,
    };

    internal int DrawMaskWords => (m_tables?.MeshDrawCapacity ?? 0).CeilingDivide(divisor: 32);
    /// <summary>Returns the counts a view of a residency allocates its counted scratch by: one viewport, and the
    /// instances it is provisioned for and their mask words.</summary>
    /// <param name="width">The view's width, in pixels.</param>
    /// <param name="height">The view's height, in pixels.</param>
    /// <param name="instances">The provisioned instances.</param>
    /// <returns>The counts.</returns>
    public static ShaderPipelineStorageCounts CountsFor(uint width, uint height, int instances) => new(
        Height: height,
        Width: width
    ) {
        InstanceMaskWords = ((ulong)SdfProgram.InstanceMaskStorageWordCountFor(instanceCount: instances)),
        Instances = ((ulong)instances),
        Viewports = 1,
    };

    /// <summary>Gets a revision that moves whenever <see cref="CountsAt"/> would return another value at an unchanged
    /// extent: the provisioned instance count. Before the tables exist, it is the capacity they will receive for that
    /// captured frame.</summary>
    public long CapacityRevision => CountedInstances;

    // The instances a view's counted scratch is sized for: the tables' capacity, or before they are built the one they are
    // built with, the larger of the captured program's instances and the residency's floor.
    private int CountedInstances => (m_tables?.InstanceCapacity ?? Math.Max(
        val1: (m_frame?.Program.Instances.Count ?? 1),
        val2: m_instanceCapacity
    ));

    /// <summary>Releases every device object after the device was lost, without waiting for any submission; the next
    /// frame rebuilds the tables on the recreated device, and every view renders again.</summary>
    public void OnDeviceLost() => ReleaseDeviceObjects(deviceLost: true);

    /// <summary>Gets the bake of the residency's program into the meshes its views draw.</summary>
    public SdfMeshPathBake MeshPathBake { get; }
    /// <summary>Gets the residency's field views' settings: the slicing plane its views draw (<c>world.slice.live</c>) and the
    /// pointer a pointer plane follows. They outlive the tables, so a parked residency shows them again when it
    /// wakes.</summary>
    public SdfFieldView FieldView { get; } = new();
    /// <summary>Gets the capture a console may arm of the residency's next mesh bake batch with gradients
    /// (<see cref="SdfMeshBakeCapture"/>).</summary>
    public SdfMeshBakeCaptureArm BakeCapture { get; } = new();
    /// <summary>Gets whether the residency's views show a field view: a slicing plane is set, or the debug mode is the
    /// proximity view. Only then do its views run the field pass and its tables stage the field entries.</summary>
    public bool ShowsField => ((FieldView.Plane is not null) || (DebugMode == DebugViewModes.Proximity));

    private readonly SdfMeshDresser m_meshDresser;

    /// <summary>Gets the residency's indirect lighting, the irradiance volume its views read while its frame asks for
    /// indirect light.</summary>
    public SdfMeshIrradiance MeshIrradiance { get; private set; }
    // The era bits every irradiance volume the residency makes takes, a forgotten one's replacement included.
    private readonly int? m_irradianceEraBits;
    // Probe storage and trace scenes use the same host allocator and account as the meshes they trace.
    private SdfMeshIrradiance CreateIrradiance() =>
        new(allocator: MeshPathBake.Library.Allocator, eraBits: m_irradianceEraBits, account: MeshPathBake.HostAccount);
    /// <summary>Gets the exposure each view of the residency's latest frame maps the luminance it shades by.</summary>
    public SdfViewExposures Exposures { get; } = new();
    /// <summary>Gets the scene's light about each bounded medium of the residency's latest frame, read once for the world
    /// from its irradiance volume.</summary>
    public SdfVolumeLight VolumeLight { get; } = new();

    /// <summary>Gets the irradiance volume the latest prepared frame's views read; disabled with indirect light
    /// off.</summary>
    public SdfMeshIrradianceParameters MeshIrradianceParameters { get; private set; }
    /// <summary>Gets whether this prepared frame still awaits its requested lighting and exposure convergence.
    /// Background GPU work continues while the graph marks this frame's image as waiting.</summary>
    public bool LightingPending { get; private set; }
    /// <summary>Gets whether the prepared frame is a locked tick that waits for its meshes: its bake still owes a mesh, or
    /// a draw waits for one to land. The graph withholds the frame's image until they arrive
    /// (<see cref="SdfWorldPasses.WaitingOf"/>), as it does for <see cref="LightingPending"/>.</summary>
    public bool MeshesPending => ((m_frame is { TickLocked: true }) && (MeshPathBake.Pending || DrawsAwaitMeshes));
    /// <summary>Gets whether the graph withholds the prepared frame's image (<see cref="MeshesPending"/> or
    /// <see cref="LightingPending"/>). Such a frame presents nothing for background work to delay, so its staging drives
    /// that work at the GPU's pace (<see cref="SdfGpuWork.Drive"/>) instead of pumping it under the budgets that protect a
    /// presented frame.</summary>
    public bool FrameWithheld => (MeshesPending || LightingPending);
    /// <summary>Gets why the frame source's latest capture filmed nothing, or a frame that does not yet show what its
    /// content calls for (<see cref="ISdfFrameSource.Waiting"/>), or <see langword="null"/>. While it stands the graph
    /// withholds the residency's views and answers waiting with it (<see cref="SdfWorldPasses.WithheldOf"/>), so a
    /// lockstep host holds its tick; a frame the source films nothing for leaves the frame captured before
    /// standing.</summary>
    public string? SourceWaiting { get; private set; }

    // The frame the tables last packed, which a frame that films nothing leaves standing, and whether a frame captured
    // since the tables last uploaded a program carries another one.
    private SdfFrame? m_packedFrame;
    // A captured frame waiting for its shadow or views kernel. It survives a frame whose film gate captures nothing,
    // while m_frame exposes the packed frame the views render; a newer capture replaces it.
    private SdfFrame? m_pendingFrame;
    private Puck.Abstractions.Presentation.FrameCaptureRequest? m_convergence;
    private SdfFrame? m_frozenFrame;
    // The residency's own frames: a capture is copied into the one the tables do not hold (Capture), and a converging
    // capture's first frame into the frozen one, so the frame the views render is never the source's, which its next
    // capture may write again, and capturing allocates nothing.
    private readonly SdfFrame.Writer[] m_captures = [new(), new()];
    private readonly SdfFrame.Writer m_frozen = new();

    /// <summary>Gets whether the residency holds its frame for a capture (<see cref="BeginConvergence"/>): until the
    /// capture completes, every frame renders the frame the capture's first frame took.</summary>
    public bool HoldsFrame => (m_convergence is { Completion.IsCompleted: false });

    // The presentation time of the frame the exposure last adapted to, for a lockstep frame's own interval.
    private float m_exposureTime = float.NaN;

    // The seconds the views' exposure adapts over this staging (SdfViewExposures.SecondsOf).
    private double ExposureSeconds(in FrameContext context, SdfFrame frame) {
        var previous = m_exposureTime;

        m_exposureTime = frame.Time;

        return SdfViewExposures.SecondsOf(frame: frame, frameSeconds: context.FrameDeltaSeconds, previousTime: previous);
    }

    /// <summary>Freezes the presentation source for a capture.</summary>
    /// <param name="request">The request whose completion releases the snapshot.</param>
    public void BeginConvergence(Puck.Abstractions.Presentation.FrameCaptureRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);
        if (!ReferenceEquals(objA: m_convergence, objB: request)) {
            m_convergence = request;
            m_frozenFrame = null;
            m_frameSource.BeginConvergence(request: request);
        }
    }

    private bool m_programPending;
    // Whether a capture skipped while the residency stood parked (Capture) carried a program change, which the capture
    // that wakes it publishes.
    private bool m_programChangedParked;
    // The pipeline the residency waits on while it holds its last packed frame (SdfWorldTables.FrameWaiting).
    private SdfPipelineWait? m_pipelineWaiting;
    // Whether the frame's preparation left the tables holding a frame the views can render.
    private bool m_renders;

    private readonly object? m_capturePackingDomain;
    internal object? CapturePackingDomain => m_capturePackingDomain is Func<object> current ? current() : m_capturePackingDomain;
    private readonly record struct CapturePacking(float Delta, float Alpha, bool Rebuilt);
    private CapturePacking m_capturePacking;

    // Opens a capture on the frame thread, including the host's camera fitting callback. Holding a frame runs
    // the ordinary capture path so convergence does not borrow composition state across a fork.
    internal bool BeginCapturePacking(in FrameContext context) {
        if (HoldsFrame) { _ = HostFrame(context: in context); return false; }
        using var work = HostFrameWork.Measure(HostFrameWorkPart.Capture);
        if (!OpenCapture(context: in context) || TryHoldContent(context: in context)) { return false; }

        m_frozenFrame = null;
        var source = (SdfCompositionFrameSource)m_frameSource;
        var delta = CaptureInterval(context: in context, converging: false);
        var alpha = (float)context.InterpolationAlpha;
        var ready = source.PrepareCapture(interpolationAlpha: alpha, rebuilt: out var rebuilt);

        SourceWaiting = source.Waiting;
        m_capturePacking = new CapturePacking(Delta: delta, Alpha: alpha, Rebuilt: rebuilt);
        return ready;
    }

    internal void RunCapturePacking() {
        using var work = HostFrameWork.Measure(HostFrameWorkPart.Capture);
        ((SdfCompositionFrameSource)m_frameSource).PackCapture(rebuilt: m_capturePacking.Rebuilt);
    }

    internal void EndCapturePacking() {
        using var work = HostFrameWork.Measure(HostFrameWorkPart.Capture);
        var job = m_capturePacking;
        var frame = ((SdfCompositionFrameSource)m_frameSource).FinishCapture(width: m_width, height: m_height,
            deltaSeconds: job.Delta, interpolationAlpha: job.Alpha);

        PublishCaptured(frame: CaptureWriter().CopyFrom(source: frame), full: true);
    }

    private bool OpenCapture(in FrameContext context) {
        if (m_captured) { return false; }
        m_captured = true;
        m_captureCause = HostFrameWork.CurrentCause;
        if (!(m_film?.Invoke(arg: context) ?? true)) {
            return false;
        }
        NoteOpened();
        // The source's capture may write what the frames these tables hold borrow.
        m_tables?.ForgetViewInputs();
        return true;
    }

    private float CaptureInterval(in FrameContext context, bool converging) {
        // A residency read again after frames nothing read advances by those frames too, so a time-keyed timeline
        // shows the presented time rather than the phase it was last seen at.
        var seconds = (converging ? 0f : ((float)(context.FrameDeltaSeconds + m_skippedSeconds)));

        m_skippedSeconds = 0;
        SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.Run);
        return seconds;
    }

    // Write into the residency's own frame that the tables do not hold.
    private SdfFrame.Writer CaptureWriter() => ReferenceEquals(objA: m_captures[0].Frame, objB: m_packedFrame) ? m_captures[1] : m_captures[0];

    private void Capture(in FrameContext context) {
        using var work = HostFrameWork.Measure(HostFrameWorkPart.Capture);
        if (!OpenCapture(context: in context) || TryHoldContent(context: in context)) { return; }

        var converging = HoldsFrame;
        var capture = CaptureWriter();
        SdfFrame frame;
        var full = true;

        if (converging && (m_frozenFrame is { } frozen)) {
            frame = capture.CopyFrom(content: (frozen.Content with { ProgramChanged = false }), source: frozen);
            SourceWaiting = null;
            m_frameSource.PresentHeldFrame();
            full = false;
        } else {
            if (!converging) {
                m_frozenFrame = null;
            }

            var captured = m_frameSource.CaptureFrame(
                width: m_width,
                height: m_height,
                deltaSeconds: CaptureInterval(context: in context, converging: converging),
                interpolationAlpha: ((float)context.InterpolationAlpha)
            );

            SourceWaiting = m_frameSource.Waiting;
            // A source that films nothing leaves the frame captured last standing, packed or pending as it was.
            if (captured is null) {
                return;
            }
            // A residency still standing parked once its source has placed this frame's views (the host's, whose sight
            // wants it from inside this capture) shows nothing of the frame: its copy, mesh demand and dress wait for the
            // capture that wakes it, which carries a program change made meanwhile.
            if (StandsParked) {
                m_programChangedParked |= captured.ProgramChanged;
                return;
            }
            // The source's frame is borrowed until its next capture, which may write it again: the residency renders its
            // own copy.
            frame = ((m_programChangedParked && !captured.ProgramChanged)
                ? capture.CopyFrom(content: (captured.Content with { ProgramChanged = true }), source: captured)
                : capture.CopyFrom(source: captured));
            m_programChangedParked = false;
            if (converging && (SourceWaiting is null)) {
                // Freeze the authored frame, while derived meshes can still finish under the capture's hold. A frame the
                // source says is incomplete is never frozen; a later one is.
                m_frozenFrame = m_frozen.CopyFrom(source: frame);
            }
        }
        PublishCaptured(frame: frame, full: full);
    }

    // Publishes a frame the residency's views render from: a full capture of its source (full), or a frame of content it
    // held (a converging capture's frozen frame, the content hold's fitted views).
    private void PublishCaptured(SdfFrame frame, bool full) {
        Span<long> marks = stackalloc long[(PublishSteps.Length + 1)];

        // Every view draws the program's baked meshes, landed first where its views stand.
        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        var demand = CaptureDemand(frame);
        if (demand.UnpredictedCutFrom(m_lastDisplayDemand)) { m_cutPending = true; }
        m_lastDisplayDemand = demand;
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        var rows = frame.Settings.Tolerance.BakeRows;

        if (!ReferenceEquals(demand, DisplayDemand) || (rows != MeshDemand.Rows)) {
            MeshDemand.Observe(demand: demand, rows: rows);
        }
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        // The capture never waits for the bake: a dress that would stands on the groups it read last (SdfMeshDresser.Dress).
        DressCaptured(frame: frame, mayHoldOver: true);
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: PublishSteps, source: "Puck.SdfVm", tag: "[sdf.capture] long publish");

        m_frame = frame;
        m_pendingFrame = null;
        m_programPending |= frame.ProgramChanged;
        NoteHeldContent(frame: frame, full: full);

        var glass = (frame.MeshRows?.GlassCount ?? 0);

        if (frame.MeshRows is null) { foreach (var draw in frame.MeshDraws) { if (draw.Glass) { glass++; } } }
        Volatile.Write(location: ref m_meshDrawCount, value: (frame.MeshRows?.LiveCount ?? frame.MeshDraws.Count));
        Volatile.Write(location: ref m_glassDrawCount, value: glass);
    }
    private void DressCaptured(SdfFrame frame, bool mayHoldOver = false) {
        try { _ = m_meshDresser.Dress(frame: frame, mayHoldOver: mayHoldOver); } catch (SdfDressFaultException) {
            _ = m_meshDresser.Dress(frame: frame);
        }
    }

    // Builds the tables once the pipelines are ready. The first call starts the pipeline build on the thread pool; until
    // it completes this returns false and no view renders, so a cold driver cache delays the first frame rather than
    // freezing the pump. A refused build has no previous tables to fall back to: NotReadyReason names the refusal, which
    // includes tables the device's descriptor heap cannot admit (GPU_DESCRIPTOR_HEAP). It is tried again only when its
    // inputs change (SdfWorldPipelineSource.TryBuild).
    private bool EnsureTables(IGpuDeviceContext device, SdfFrame frame) {
        if (m_tables is not null) {
            return true;
        }
        // A parked residency builds its tables only for a render or for the sight's want (StandsParked).
        if (StandsParked) {
            return false;
        }

        m_deviceContext = device;
        m_tables = m_pipelines.TryBuild(
            construct: static (pipelines, passes, inputs) => new SdfWorldTables(
                device: inputs.Device,
                options: inputs.Options,
                passes: passes,
                pipelines: pipelines
            ),
            device: device,
            hostsOnDirectX: false,
            inputsOf: static state => (
                state.Residency,
                state.Device,
                Options: state.Residency.TablesOptions(frame: state.Frame),
                ReloadRequest: state.Residency.ShaderReloadStatus.RequestId
            ),
            kernels: m_kernels,
            label: Name,
            state: (Residency: this, Frame: frame, Device: device)
        );

        if (m_tables is not { } tables) {
            return false;
        }

        m_lostShadeIdentities = [];
        // The bake samples through the tables' background GPU work, which owns its jobs' slots and the tables' lifetime;
        // the tables exist once its kernels are built, so it starts while the rest compile. The probes join once every
        // pipeline is (EnsureProbeWork).
        tables.Grant.Name = MeshPathBake.Residency;
        MeshIrradiance.Time = tables.Grant.Selector.Time;
        // A residency built for a reader counts as observed from now, and one the sight judges but has not yet wanted on
        // this clock (a want made before the residency had a clock, or none) counts as wanted from now, so its wait to be
        // let go (SightLetGo) starts here; a park's wake withholds the views until what the park took is back (Waking).
        m_clock = tables.Grant.Selector.Time;
        m_observedAt = m_clock.GetTimestamp();
        if (m_wantedAt == 0L) { m_wantedAt = m_observedAt; }
        // New tables owe their first frame again (OwesFirstFrame).
        Volatile.Write(location: ref m_shownAt, value: 0L);
        Wake();
        var bakeWork = new SdfMeshBakeGpuWork(bake: MeshPathBake, capture: BakeCapture, tables: tables);

        tables.GpuWork.Add(client: bakeWork);
        // The done line reports the dispatches and how the bake's client priced them. This method captures no local in a
        // lambda: the closure would be allocated on every entry, on frames that find the tables built.
        MeshPathBake.DispatchReport = bakeWork.DescribeDispatches;
        // A lattice a worker readies is taken when it is ready, not at the next frame.
        MeshPathBake.Offered = tables.GpuWork.Wake;
        // The construction uploaded the frame's program; the frame is packed afresh.
        NoteProgram(program: frame.Program);
        m_packedFrame = null;
        PackRefused = false;
        m_programPending = false;
        ForgetContent();
        _ = Volatile.Read(location: ref m_tablesBuilt).TrySetResult();

        return true;
    }
    // Adds the irradiance probes' background work to the tables once every kernel of their set is built, the probe
    // kernels among them, whose layouts its construction reads: the tables are built before them (SdfWorldPipelines
    // .PollRequired), and lighting has nothing to light before a frame renders. Tables built again (a device loss) are
    // given work of their own.
    private void EnsureProbeWork(SdfWorldTables tables) {
        if (ReferenceEquals(objA: m_probeTables, objB: tables) || (tables.Pipelines.FirstUnbuilt() is not null)) { return; }

        var probeWork = new SdfMeshProbeGpuWork(tables: tables, volume: MeshIrradiance);
        m_probeWork = probeWork;

        tables.GpuWork.Add(client: probeWork);
        MeshIrradiance.GpuTrace = probeWork;
        m_probeTables = tables;
    }

    // The tables the probes' background work was last added to (EnsureProbeWork).
    private SdfWorldTables? m_probeTables;
    private SdfMeshProbeGpuWork? m_probeWork;

    private void ResetReady() => Reset(source: ref m_ready);
    private static void Reset(ref TaskCompletionSource source) {
        var current = Volatile.Read(location: ref source);

        if (current.Task.IsCompleted) {
            _ = Interlocked.CompareExchange(
                comparand: current,
                location1: ref source,
                value: new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously)
            );
        }
    }
    private SdfWorldTablesOptions TablesOptions(SdfFrame frame) =>
        new(
            CadenceMoves: CadenceMoves,
            DynamicTransformCapacity: Math.Max(
                val1: Math.Max(
                    val1: 1,
                    val2: m_dynamicTransformCapacity
                ),
                val2: frame.DynamicTransforms.Count
            ),
            InstanceCapacity: m_instanceCapacity,
            Program: frame.Program,
            ProgramWordCapacity: m_programWordCapacity,
            ShadeDefault: frame.ShadeDefault,
            SkyDetails: m_skyDetails,
            WorkLedger: m_work
        );
    // Settles which screens hold a slot this frame, then binds each resident screen's mapping, emission policy and bound
    // flag. A screen is resident while it shows a source (it names an instance some view of the frame reads, whose image
    // each view's pass binds from the images its render graph hands it, ScreenImage) or a glyph grid this frame; past the
    // slots, the nearest to the frame's first camera hold them (SdfWorldTables.SettleScreenSlots), and the rest shade as
    // screens with no source until a nearer one leaves. A screen that is neither shows nothing and holds no slot. Every
    // emitter face the program declares is wanted too, under an identity past every screen the residency binds
    // (m_emitterBase), and competes for the slots by nearness as the screens do.
    private void BindScreens(SdfWorldTables tables, SdfFrame frame) {
        var appearance = frame.Program.Appearance;
        var emitterBase = appearance.ScreenIdentitySpan;

        m_wantedScreens.Clear();
        m_wantedSeen.Clear();
        m_showingSources.Clear();
        m_screenDecalFrames.Clear();
        if (m_screenSources is { } sources) {
            var sourceScreens = sources.Screens;

            for (var index = 0; (index < sourceScreens.Count); index++) {
                var screen = sourceScreens[index];

                emitterBase = Math.Max(val1: emitterBase, val2: (screen + 1));
                if (ShowsSource(sources: sources, screen: screen, frame: frame)) {
                    _ = m_showingSources.Add(item: screen);
                    if (m_wantedSeen.Add(item: screen)) { m_wantedScreens.Add(item: screen); }
                }
            }
        }
        // A provider is asked once a frame; a dictionary is walked through its own enumerator, which the interface's would
        // box every frame.
        if (m_frameSource.ScreenDecals is Dictionary<int, Func<SdfScreenDecalFrame?>> decals) {
            foreach (var (screen, provider) in decals) { emitterBase = Math.Max(val1: emitterBase, val2: (screen + 1)); NoteDecal(screen: screen, decal: provider()); }
        } else if (m_frameSource.ScreenDecals is { } screenDecals) {
            foreach (var (screen, provider) in screenDecals) { emitterBase = Math.Max(val1: emitterBase, val2: (screen + 1)); NoteDecal(screen: screen, decal: provider()); }
        }
        m_emitterBase = emitterBase;
        CollectEmitterFaces(appearance: appearance, emitterBase: emitterBase, frame: frame);
        for (var face = 0; (face < m_litEmitterFaces.Count); face++) {
            if (m_wantedSeen.Add(item: (emitterBase + face))) { m_wantedScreens.Add(item: (emitterBase + face)); }
        }
        if (m_wantedScreens.Count > SdfWorldTables.MaxScreenSurfaces) { OrderByNearness(frame: frame, tables: tables); }
        foreach (var screen in m_wantedScreens) {
            if (screen >= m_boundScreenSources.Length) {
                Array.Resize(array: ref m_boundScreenSources, newSize: (int)Math.Min(val1: SdfProgramBuilder.MaxScreenIdentities, val2: (2L * (screen + 1))));
            }
        }
        tables.SettleScreenSlots(emitterBase: emitterBase, emitterFaces: m_litEmitterFaces, wanted: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_wantedScreens));
        if (m_screenSources is not { } bound) {
            return;
        }
        bound.BeginBind();
        // An emitter face's slot holds the state its claim wrote (SdfWorldTables.WriteDeclaredSurface): no source binds it.
        foreach (var slot in BitWords.Members(mask: (tables.ResidentScreens & ~tables.EmitterScreens))) {
            var screen = tables.ScreenOfSlot(slot: slot);

            tables.SetScreenBound(
                bound: m_showingSources.Contains(item: screen),
                screenIndex: screen
            );
            tables.SetScreenMapping(
                face: bound.FaceOf(screen: screen),
                mapping: bound.MappingOf(screen: screen),
                screenIndex: screen,
                treatment: bound.TreatmentOf(screen: screen)
            );
            tables.SetScreenBrightness(
                brightness: bound.BrightnessOf(screen: screen),
                screenIndex: screen
            );
            tables.SetScreenRate(
                code: ((DebugViewModes.ShowsRates(mode: m_debugMode) && (screen < frame.ScreenRateCodes.Length)) ? ((SdfUpdateRateCode)frame.ScreenRateCodes.Span[screen]) : SdfUpdateRateCode.None),
                screenIndex: screen
            );
            tables.SetScreenRipple(
                ripple: (bound.TryRippleOf(
                    ripple: out var ripple,
                    screen: screen
                )
                    ? ripple
                    : null
                ),
                screenIndex: screen
            );
        }
    }
    // Whether a screen shows a source this frame: some view of the frame reads the instance it names.
    private static bool ShowsSource(ISdfScreenSources sources, int screen, SdfFrame frame) {
        for (var view = 0; (view < frame.Views.Count); view++) {
            if (ScreenReadOf(sources, frame, view, screen) is not null) { return true; }
        }
        return false;
    }
    // The identity this frame's first emitter face takes (BindScreens), past every screen the residency binds.
    private int m_emitterBase = int.MaxValue;
    // The emitter faces this frame lights, emitter face k under identity m_emitterBase + k (CollectEmitterFaces).
    private readonly List<SdfScreenSurface> m_litEmitterFaces = [];

    // Collects the emitter faces this frame lights. A face lights where its surface is drawn: one declared outside every
    // mesh template (SdfFrame.MeshTemplateRanges) where it was declared, and one declared in a template's instances once
    // for every copy that draws that template, carried by the copy's root matrix, since a template draws only through
    // its copies. A copy disclosed to one audience brings none, as it brings no light or medium: the presentation's own
    // copy of the row lights every view. Identities past SdfProgramBuilder.MaxScreenIdentities are left out.
    private void CollectEmitterFaces(SdfAppearance appearance, int emitterBase, SdfFrame frame) {
        m_litEmitterFaces.Clear();

        var faces = appearance.EmitterFaces;

        if (faces.Count == 0) { return; }

        var ranges = frame.MeshTemplateRanges;
        var copies = frame.MeshInstances;
        var room = (SdfProgramBuilder.MaxScreenIdentities - (long)emitterBase);
        var grouped = false;
        var templated = TemplatedFaces(faces: faces, ranges: ranges);

        for (var index = 0; (index < faces.Count); index++) {
            var face = faces[index];

            if (!templated[index]) {
                AddLitFace(face: face, room: room);
                continue;
            }
            // The copies drawing each template, grouped at the first templated face, so a face walks only the copies of
            // the template holding it, in copy order as a walk of every copy would meet them.
            if (!grouped) {
                GroupCopiesByTemplate(frame: frame);
                grouped = true;
            }
            foreach (var (span, members) in m_copiesOfTemplate) {
                if (!Holds(instance: face.Instance, first: span.First, count: span.Count)) { continue; }
                for (var member = 0; (member < members.Count); member++) {
                    AddLitFace(face: face.CarriedBy(objectToWorld: copies[members[member]].Matrix), room: room);
                }
            }
        }
    }
    // Whether each emitter face lies in a mesh template's instances, decided once for a pair of face and range lists: both
    // are the program's, which a frame that builds no program carries over by reference.
    private bool[] TemplatedFaces(IReadOnlyList<SdfScreenSurface> faces, IReadOnlyList<SdfMeshTemplateRange> ranges) {
        if (ReferenceEquals(objA: faces, objB: m_templatedFacesOf) && ReferenceEquals(objA: ranges, objB: m_templatedRangesOf)) { return m_templatedFaces; }
        if (m_templatedFaces.Length < faces.Count) { m_templatedFaces = new bool[faces.Count]; }
        for (var index = 0; (index < faces.Count); index++) {
            var instance = faces[index].Instance;
            var inside = false;

            for (var range = 0; (!inside && (range < ranges.Count)); range++) {
                inside = Holds(instance: instance, first: ranges[range].FirstInstance, count: ranges[range].InstanceCount);
            }
            m_templatedFaces[index] = inside;
        }
        (m_templatedFacesOf, m_templatedRangesOf) = (faces, ranges);
        return m_templatedFaces;
    }
    private bool[] m_templatedFaces = [];
    private IReadOnlyList<SdfScreenSurface>? m_templatedFacesOf;
    private IReadOnlyList<SdfMeshTemplateRange>? m_templatedRangesOf;
    private static bool Holds(int instance, int first, int count) => ((instance >= first) && (instance < (first + count)));
    // The copies the frame draws for each template span (first instance, instances), in copy order, each copy disclosed to
    // every view (an audience at most Own): CollectEmitterFaces' grouping. A copy's membership reads only its template
    // range and audience, which change only at positions the producer's copy journal names (SdfFrame.MeshCopyChanges), so
    // the grouping stands while the journal names no position since the grouping's frame, and is rebuilt from the frame's
    // copies otherwise. A moving copy keeps its position and membership; its matrix is read from the frame's copies.
    private readonly Dictionary<(int First, int Count), List<int>> m_copiesOfTemplate = [];
    private readonly Stack<List<int>> m_spareCopyGroups = [];
    private readonly GpuRowCursor m_copyGroupCursor = new();
    private readonly GpuUploadRuns m_copyGroupRuns = new(capacity: GpuRegion.MaxCopyRuns);
    private int m_copyGroupRows = -1;
    private void GroupCopiesByTemplate(SdfFrame frame) {
        var copies = frame.MeshInstances;
        var whole = m_copyGroupCursor.Collect(reader: frame.MeshCopyChanges, through: frame.MeshCopyChangesSerial, table: copies, rows: copies.Count, revision: 0L, into: m_copyGroupRuns, force: (frame.MeshCopyChanges is null));

        m_copyGroupCursor.Commit();
        // The journal's rows are stable across a change of the count, so a smaller list names no position: the count is
        // compared here.
        if (!whole && (m_copyGroupRuns.Count == 0) && (copies.Count == m_copyGroupRows)) {
            SdfCaptureWork.ProcessWork.Count(kind: SdfCaptureWork.EmitterGroupsKept);
            return;
        }
        m_copyGroupRows = copies.Count;
        SdfCaptureWork.ProcessWork.Add(kind: SdfCaptureWork.EmitterCopiesGrouped, amount: copies.Count);
        foreach (var members in m_copiesOfTemplate.Values) {
            members.Clear();
            m_spareCopyGroups.Push(item: members);
        }
        m_copiesOfTemplate.Clear();
        for (var copy = 0; (copy < copies.Count); copy++) {
            var instance = copies[copy];

            if ((instance.TemplateRange is not { } range) || (instance.Audience > SdfMeshAudience.Own)) { continue; }
            var span = (range.FirstInstance, range.InstanceCount);

            if (!m_copiesOfTemplate.TryGetValue(key: span, value: out var members)) {
                members = ((m_spareCopyGroups.Count > 0) ? m_spareCopyGroups.Pop() : []);
                m_copiesOfTemplate.Add(key: span, value: members);
            }
            members.Add(item: copy);
        }
    }
    private void AddLitFace(SdfScreenSurface face, long room) {
        if (m_litEmitterFaces.Count < room) { m_litEmitterFaces.Add(item: face with { ScreenIndex = m_litEmitterFaces.Count }); }
    }
    // Holds a screen's glyph grid for this frame, which makes the screen resident while it has one.
    private void NoteDecal(int screen, SdfScreenDecalFrame? decal) {
        m_screenDecalFrames.Add(item: (screen, decal));
        if ((decal is not null) && m_wantedSeen.Add(item: screen)) { m_wantedScreens.Add(item: screen); }
    }
    private static SdfScreenSurface PlaceSurface(SdfFrame frame, SdfScreenSurface face) {
        if ((uint)face.TransformSlot >= (uint)frame.DynamicTransforms.Count) { return face; }
        var pose = frame.DynamicTransforms[face.TransformSlot];
        return face.CarriedBy(pose.ToMatrix(pose.Scale));
    }
    // The mesh demand's projected priority gives every observer a say in which glass gets a slot; a screen holding a slot
    // ranks as a holder (SdfMeshDemand.HeldShare), as the bounded media's table does, so screens at the boundary keep
    // their slots rather than trading them frame by frame.
    private void OrderByNearness(SdfFrame frame, SdfWorldTables tables) {
        var count = m_wantedScreens.Count;

        if (m_wantedOrder.Length < count) { Array.Resize(array: ref m_wantedOrder, newSize: count); }
        for (var index = 0; (index < count); index++) {
            var screen = m_wantedScreens[index];
            var emitter = (screen - m_emitterBase);
            SdfScreenSurface? face = (uint)emitter < (uint)m_litEmitterFaces.Count ? m_litEmitterFaces[emitter]
                : m_screenSurfaceTransforms.TryGetValue(key: screen, value: out var provider) && provider() is { } transform
                ? new SdfScreenSurface(transform.Origin, transform.Right, transform.Up, transform.HalfWidth, transform.HalfHeight, screen)
                : frame.Program.Appearance.TryGetScreenSurface(screenIndex: screen, surface: out var surface) ? PlaceSurface(frame, surface) : null;
            var priority = 0f;
            if (face is { } placed) {
                var half = Vector3.Abs(placed.Right) * placed.HalfWidth + Vector3.Abs(placed.Up) * placed.HalfHeight;
                priority = MeshDemand.Priority(center: placed.Origin, half: half, held: (tables.SlotOfScreen(screen: screen) >= 0));
            }
            m_wantedOrder[index] = (-priority, screen);
        }
        m_wantedOrder.AsSpan(start: 0, length: count).Sort();
        for (var index = 0; (index < count); index++) {
            m_wantedScreens[index] = m_wantedOrder[index].Screen;
        }
    }
    private void UploadProgram(SdfWorldTables tables, SdfProgram program, SdfProgramDelta? delta) {
        tables.UploadProgram(delta: delta, program: program);
        NoteProgram(program: program);
    }
    private void NoteProgram(SdfProgram program) {
        LiveProgramWords = program.WordCount;
        LiveProgramInstances = program.Instances.Count;
        LiveProgramStepScale = program.StepScale;
        LiveProgramStepScaleBinder = program.StepScaleBinder;
        LiveProgramFieldScopeClamps = program.FieldScopeClamps;
        LiveProgramSegments = program.SkipSegmentCount;
        LiveProgramRigidSegments = program.RigidSegmentCount;
    }
}
