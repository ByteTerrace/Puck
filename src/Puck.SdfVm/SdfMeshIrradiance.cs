using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Waiting;
using Puck.Abstractions;
using Puck.Hosting;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>One level's window of the mesh path's irradiance volume (<see cref="SdfMeshIrradiance"/>).</summary>
/// <param name="Spacing">The distance between neighbouring probes along each axis, in metres; zero for a level not
/// published.</param>
/// <param name="Dims">The probes along each axis of the window.</param>
/// <param name="Low">The window's first cell: a probe of cell <c>c</c> sits at <c>(c + 0.5) * Spacing</c>, per axis.</param>
public readonly record struct SdfMeshIrradianceWindow(Vector3 Spacing, (int X, int Y, int Z) Dims, (int X, int Y, int Z) Low) {
    /// <summary>Gets whether the window holds probes views read.</summary>
    public bool Present => ((Spacing.X > 0f) && (Spacing.Y > 0f) && (Spacing.Z > 0f) && (Dims.X > 0) && (Dims.Y > 0) && (Dims.Z > 0));
    /// <summary>Gets the probes the window holds.</summary>
    public int Count => ((Dims.X * Dims.Y) * Dims.Z);
}
/// <summary>The pass-block parameters of the mesh path's irradiance volume (<see cref="SdfMeshIrradiance"/>): the finest
/// level's window, and the coarser levels' about it.</summary>
/// <param name="Enabled">Whether views read the volume; false until a level has measured probes to read.</param>
/// <param name="Finest">The finest level's window.</param>
/// <param name="Middle">The second level's window.</param>
/// <param name="Far">The coarsest level's window.</param>
/// <param name="Geometry">The serial of the published geometry: it moves with each publication that resizes, respaces or
/// withdraws a window, or that copies a retrace of a probe its slot already held or a republication of every slot; never
/// with a relight, a window's move, or a probe traced into a cell no slot held. Each step takes a serial no other
/// publication of any volume in the process holds, never zero (zero is the parameters' default, a volume that published
/// nothing), so a gather a history keeps stands only under the serial it was taken at, in the volume it was taken in
/// (<c>sdf-probe-history.hlsli</c>).</param>
/// <param name="Windows">The serial of the published windows' places: it moves with each publication that moves a window.
/// A kept gather outlives such a move only where the windows still hold its receiver the way they did.</param>
/// <param name="Floor">The lighting epoch below which no reader takes a probe, plus one; zero for none. The volume sets it
/// when it withdraws light made from a source a viewer may no longer see, so a probe not relit since reads as unwritten
/// (<c>sdfMeshIrradianceWritten</c>).</param>
public readonly record struct SdfMeshIrradianceParameters(bool Enabled, SdfMeshIrradianceWindow Finest, SdfMeshIrradianceWindow Middle = default, SdfMeshIrradianceWindow Far = default, uint Geometry = 0, uint Windows = 0, uint Floor = 0) {
    /// <summary>Returns a level's window, finest first.</summary>
    /// <param name="level">The level, from zero to <see cref="SdfMeshIrradianceProbe.Levels"/> less one.</param>
    /// <returns>The window; a default window for a level out of range.</returns>
    public SdfMeshIrradianceWindow Window(int level) => level switch {
        0 => Finest,
        1 => Middle,
        2 => Far,
        _ => default,
    };
}
/// <summary>
/// The baked-mesh path's indirect lighting: a volume of irradiance probes about the views' cameras, traced against the
/// frame's static meshes (<see cref="SdfMeshIrradianceScene"/>) by the residency's probe service on the device, or on the
/// CPU as a reference where none is attached, and read by the views pass, which performs no field query and traces
/// nothing.
/// <para>A probe sits at the centre of a world cell, one <see cref="SdfMeshIrradianceWindow.Spacing"/> wide. Its
/// geometry is one hit buffer (<see cref="SdfMeshProbeDepth"/>): a closest hit per octahedral texel at full reach,
/// traced once per scene, from which come the share of the sky each of its six cube axes sees, the octahedral map of
/// first-hit surface support receivers are tested against, and whether the probe stands inside geometry. Its light is a
/// relight of those hits under the frame's lighting: the radiance the static geometry sends each axis (the directional
/// lights and the static point and spot lights under traced shadows, emission, and the light the geometry reflects from
/// the probes around each hit, its sky included) and which static point or spot lights (<see cref="SdfLight.IsTraced"/>)
/// its centre sees. A lighting change (a light, the sky, a gain, a material) costs a relight; only a change of the static
/// draws, the window or the tier costs a trace. The views pass multiplies the sky shares by the live sky irradiance, so
/// the sky term itself follows the sky at once. Each level's window is toroidal: a cell's probe lives in the slot its
/// coordinates name modulo the window's size, keyed by its cell, so the views pass rejects a slot holding another cell's
/// probe, and a move of the camera rewrites only the slots of cells it brings in.</para>
/// <para>The volume has <see cref="SdfMeshIrradianceProbe.Levels"/> nested levels about the camera, each window a
/// coarser lattice over a wider reach (<see cref="LevelsOf"/>), traced alike against the same scene. A receiver
/// reads the finest level whose window holds it, the coarsest past every window; where none of that level's probes
/// measured it, the same probes answer past their measured reach, blocked only by the surfaces they measured, so no
/// surface the camera sees reads the absence of a measurement as darkness.</para>
/// <para>Probes are traced and relit on the thread pool in batches, untraced probes first (finest level and nearest
/// the camera first), then the probes whose lighting is oldest. A relight reflects the light the volume holds about each
/// hit, so bounce accumulates over successive relights; a probe is relit until it has taken one relight a sweep under
/// the current lighting, and a lighting that changes every frame (a day's sun) keeps the relight cycling over the
/// window at the count the budget grants each staged frame (<see cref="SdfFrame.IndirectBudget"/>). Overload lengthens the
/// lighting's age, never the frame, and is reported as an <c>[sdf.mesh-gi] behind</c> line. A lighting-converged frame relights its
/// window from no bounce through every sweep before it renders, so its light depends on its scene, lighting and window
/// alone. The dynamic draws (moving bodies) receive the volume's light and do not cast into it; an anchored light, which
/// moves, is neither traced nor occluded.</para>
/// </summary>
public sealed partial class SdfMeshIrradiance : IDisposable {
    private SdfMeshProbeGpuWork? m_gpuTrace;
    private SdfMeshProbeGpuWork? m_nextGpuTrace;
    private bool m_gpuReattach;

    /// <summary>Gets whether the latest staged frame asks the volume's rays to take the ray hardware where the device runs
    /// the probe kernels' ray-query variants (<see cref="SdfFrame.RayQueries"/>).</summary>
    public bool RayQueries { get => Volatile.Read(location: ref m_rayQueries); private set => Volatile.Write(location: ref m_rayQueries, value: value); }
    private bool m_rayQueries;
    internal SdfMeshProbeGpuWork? GpuTrace {
        get => m_gpuTrace;
        set { lock (m_gate) { m_nextGpuTrace = value; m_gpuReattach = true; } }
    }

    // A query of a scene the volume has since trimmed (TrimRetained) still asks for the volume's scene: both export the
    // same GPU words.
    internal bool KeepsGpuScene(SdfMeshIrradianceScene scene) {
        lock (m_gate) { return (!m_disposed && SdfMeshIrradianceScene.SameGpuContent(first: m_scene, second: scene)); }
    }
    // Whether a job that reads the volume's publication (a relight, a selection, a camera sample, a record read) asked
    // under `publication` may still run: its scene is the installed one and the publication stands (m_publication). A
    // window move or a new geometry leaves it standing: Accept takes a relight's answer row by row, and a reading answers
    // for the cells and positions it named, which every reader checks by the cell tag or position.
    internal bool KeepsGpuCommit(SdfMeshIrradianceScene scene, int publication) {
        lock (m_gate) { return (!m_disposed && SdfMeshIrradianceScene.SameGpuContent(first: m_scene, second: scene) && (m_publication == publication)); }
    }
    // Whether a publish step accepted under `publication` may still run: the publication stands. It asks no scene, since
    // the step copies what the volume already accepted, whatever scene is installed since.
    internal bool KeepsGpuPublication(int publication) {
        lock (m_gate) { return (!m_disposed && (m_publication == publication)); }
    }
    // Whether the installed scene names a mesh its residency no longer places or whose words no longer stand, so no query
    // of it can be admitted (SdfWorldTables.TryProbeScene): a scene is built only from meshes that stand (TraceDraws), and
    // the region can take one back after (a retier, a refusal under its limit, a forgotten floor). The probe service is
    // the one writer (NoteScenePlacement), since only an admission reads the placements; Install clears it with the
    // scene. ScenePendingDue and RefreshScene read it: the trace's progress paces a rebuild only while the installed scene
    // can be traced, and the rebuild runs even when the draws' key is unchanged, so it leaves out what no longer stands
    // and a head is never cancelled and listed again on the same scene for good.
    private volatile bool m_sceneUnplaced;
    /// <summary>Records whether a query's scene could be bound when the probe service last tried to admit it, for the
    /// scene the volume holds installed: a scene that stayed unbound past the service's admission wait makes the next
    /// scene build due whatever the trace still owes (<see cref="ScenePendingDue"/>).</summary>
    /// <param name="scene">The scene the query asked for.</param>
    /// <param name="placed">Whether the residency places every mesh the scene names.</param>
    internal void NoteScenePlacement(SdfMeshIrradianceScene scene, bool placed) {
        if (m_sceneUnplaced == !placed) { return; }
        lock (m_gate) {
            if (m_disposed || !SdfMeshIrradianceScene.SameGpuContent(first: m_scene, second: scene)) { return; }
            m_sceneUnplaced = !placed;
        }
        if (!placed) { Counters.Add(SceneUnplaced, 1); }
    }

    private bool m_disposed;
    private bool m_trimListening;
    private TimeProvider m_time = TimeProvider.System;

    /// <summary>Gets or sets the clock that meters the volume's work: the budget's grants, the intervals between its
    /// scene builds and lighting captures, and the ages of its probes' light. It is the device's
    /// (<see cref="Puck.Abstractions.Gpu.IGpuDeviceContext.Time"/>), which the residency hands over before its first
    /// frame stages; a wait on the volume's trace is bounded in real time whatever it reads. Set before the first frame
    /// stages.</summary>
    public TimeProvider Time {
        get => Volatile.Read(location: ref m_time);
        set => Volatile.Write(location: ref m_time, value: (value ?? throw new ArgumentNullException(paramName: nameof(value))));
    }

    // Name the probe caches' tables (managed) and the blocks their entries name (native when the volume has an
    // allocator) in their rows of the process account, read when the account is measured. Disposed outside m_gate, which
    // their reads take while the account holds its sample gate.
    private readonly IDisposable m_cacheOwner;
    private readonly IDisposable m_blockOwner;
    private readonly Puck.Hosting.Jobs.MemoryAccount.Owner m_volumeOwner = Puck.Hosting.Jobs.MemoryAccount.Shared.CreateOwner(
        name: "sdf.mesh-gi.volume", memoryClass: MemoryClass.Elastic);
    // The allocator the volume's slot words, the batches' hit and light blocks and the hit words a batch passes through
    // take their storage from, so none of them lives on the large object heap; null (offline callers) takes the
    // process's (ProcessAllocator).
    private readonly IAllocator? m_allocator;

    /// <summary>Registers the probe cache's sampled storage in the process account.</summary>
    /// <param name="allocator">The native allocator the volume's large storage comes from (the residency's mesh library's),
    /// or null for the process's.</param>
    /// <param name="eraBits">The bits of a lighting epoch below its era (<see cref="DefaultEraBits"/> when null); a law that drives the
    /// epoch past an era's end without millions of lighting jumps passes a smaller one.</param>
    public SdfMeshIrradiance(IAllocator? allocator = null, int? eraBits = null) {
        m_eraBits = (eraBits ?? DefaultEraBits);
        m_allocator = allocator;
        m_levels = CreateLevels(allocator: (allocator ?? ProcessAllocator.Current), blocks: m_blocks, counters: Counters);
        m_cacheOwner = Puck.Hosting.Jobs.MemoryAccount.Shared.CreateSampledOwner(backing: MemoryBacking.NativeAllocator, memoryClass: MemoryClass.Cached, name: "sdf.mesh-gi.probe-cache", read: CacheTableBytes);
        m_blockOwner = Puck.Hosting.Jobs.MemoryAccount.Shared.CreateSampledOwner(backing: MemoryBacking.NativeAllocator, memoryClass: MemoryClass.Cached, name: "sdf.mesh-gi.probe-blocks", read: () => Interlocked.Read(location: ref m_blockBytes));
    }

    // Drops the geometry the scene retained for a later build. The GPU client still holds the untrimmed scene it uploaded,
    // whose claim alone keeps that geometry alive, so it adopts the trimmed one, which exports the same words, without an
    // upload. The client's gate is taken after this one is left: its admission reads this gate under its own.
    private void TrimRetained() {
        SdfMeshIrradianceScene? trimmed;
        SdfMeshProbeGpuWork? client;

        lock (m_gate) {
            if (m_disposed || (m_scene is null)) { return; }
            var previous = m_scene;

            m_scene = previous.WithoutRetained();
            previous.Dispose();
            trimmed = m_scene.Acquire();
            client = m_gpuTrace;
        }
        try {
            client?.Adopt(scene: trimmed);
        } finally {
            trimmed.Dispose();
        }
    }

    /// <summary>Stops new work and returns at once; the last scene is released once the scene and trace jobs still
    /// borrowing it finish, on the thread pool, so a caller on the frame thread never waits on background work.</summary>
    public void Dispose() {
        Task[] jobs;

        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
            if (m_trimListening) { Puck.Hosting.Jobs.MemoryAccount.Shared.TrimRequested -= TrimRetained; m_trimListening = false; }
            m_owed = m_traceOwed = m_refillOwed = m_captureWaiting = false;
            // A scene waiting for a trace unit to end is dropped, so its build ends with the jobs below.
            if (m_pendingInstall is { } install) {
                m_pendingInstall = null;
                install.Scene.Dispose();
                install.Done.TrySetResult();
            }
            jobs = new[] { m_build, m_refill, m_cacheUpkeep, m_worker, m_drawnBuild, m_volumeBuild, m_queryTask }.OfType<Task>().ToArray();
        }
        m_cacheOwner.Dispose();
        if (jobs.Length == 0) { ReleaseScene(); return; }
        _ = Task.WhenAll(jobs).ContinueWith(continuationAction: _ => ReleaseScene(), scheduler: TaskScheduler.Default);
    }

    private void ReleaseScene() {
        lock (m_gate) {
            m_scene?.Dispose();
            m_scene = null;
            m_drawnScene?.Dispose();
            m_drawnScene = null;
            m_drawnDraws = [];
            m_drawnClaims.Dispose();
            m_materialsScene = null;
            RentedArrays.Return(array: m_diagnosticDraws);
            RentedArrays.Return(array: m_snapshotDraws);
            (m_diagnosticDraws, m_diagnosticCount, m_snapshotDraws) = ([], 0, []);
            m_snapshotClaims.Dispose();
            // Native storage has no collector to fall back on: every block an entry names and the volume's words go to
            // the reader epochs, which free them once no reader's hold can reach them.
            foreach (var level in m_levels) {
                level.Cache.Clear();
                level.Cache.Settle();
                level.Cache.Close();
            }
            if (!ReferenceEquals(objA: m_volume, objB: VolumeWords.None)) {
                m_blocks.Retire(item: m_volume);
                m_volume = VolumeWords.None;
            }
            ReleaseCpuQuery();
            m_preparedVolume?.Reclaim();
            m_preparedVolume = null;
            m_volumeOwner.Dispose();
            m_gpuAnswer?.Dispose();
            m_gpuAnswer = null;
        }
        ReclaimReleased(attempt: 0);
    }
    // Frees what the reader epochs still hold after the release. A hold a reader opened before it may still be open; what
    // that hold could read is freed by a later attempt, on a timer rather than a wait, once it has closed.
    private void ReclaimReleased(int attempt) {
        _ = m_blocks.Reclaim(release: static item => item.Reclaim());
        if (m_blocks.Pending == 0) {
            m_blockOwner.Dispose();
            return;
        }
        if (attempt < ReleaseAttempts) {
            _ = Task.Delay(millisecondsDelay: 50).ContinueWith(continuationAction: _ => ReclaimReleased(attempt: (attempt + 1)), scheduler: TaskScheduler.Default);
        }
    }
    private const int ReleaseAttempts = 200;

    // Each tier's levels, finest first. The finest is the tier's own; the middle level holds 32 by 24 by 32 probes at the
    // world's authored spacing (SdfIndirectWindow.Middle); the 32 m level reaches past it. The probe counts are the tier's,
    // whatever the spacing, so the memory a tier takes stands.
    private static readonly SdfMeshIrradianceLevel FarLevel = new(Dims: (32, 12, 32), Sheets: true, Spacing: new Vector3(value: 32f));
    private static readonly SdfMeshIrradianceLevel[] HighLevels = [new(Dims: (48, 16, 48), Sheets: false, Spacing: new Vector3(value: SdfMeshIrradianceProbe.FinestSpacing)), MiddleLevel(spacing: default), FarLevel];
    private static readonly SdfMeshIrradianceLevel[] MediumLevels = [new(Dims: (32, 12, 32), Sheets: false, Spacing: new Vector3(value: 2f)), MiddleLevel(spacing: default), FarLevel];
    private static SdfMeshIrradianceLevel MiddleLevel(SdfIndirectWindow spacing) => new(Dims: (32, 24, 32), Sheets: true, Spacing: spacing.Middle);
    // The levels of each tier and middle spacing asked for, kept so one policy's layout is one array, which layouts compare
    // by.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(SdfIndirectTier Tier, Vector3 Middle), SdfMeshIrradianceLevel[]> LevelSets = new();

    /// <summary>Returns a tier's levels under the neutral window policy, finest first: each one's cell size and its
    /// window's probes along each axis.</summary>
    /// <param name="tier">The indirect tier.</param>
    /// <returns><see cref="SdfMeshIrradianceProbe.Levels"/> levels.</returns>
    public static ReadOnlySpan<SdfMeshIrradianceLevel> LevelsOf(SdfIndirectTier tier) => ((tier == SdfIndirectTier.High) ? HighLevels : MediumLevels);
    // A tier's levels with the middle level at a world's authored spacing.
    private static SdfMeshIrradianceLevel[] AuthoredLevels(SdfIndirectTier tier, SdfIndirectWindow window) {
        var neutral = ((tier == SdfIndirectTier.High) ? HighLevels : MediumLevels);

        if (window.Middle == neutral[1].Spacing) { return neutral; }
        return LevelSets.GetOrAdd(key: (tier, window.Middle), valueFactory: static (key, levels) => [levels[0], MiddleLevel(spacing: new SdfIndirectWindow(LookAhead: 0f, MiddleSpacing: key.Middle)), levels[2]], factoryArgument: neutral);
    }

    /// <summary>The most probes a volume holds, over every tier's levels.</summary>
    public static readonly int MaxProbes = Math.Max(val1: HighLevels.Sum(selector: static level => level.Count), val2: MediumLevels.Sum(selector: static level => level.Count));

    /// <summary>The most, in metres, a traced surface stands from a static mesh's own triangles: the trace scene takes each
    /// mesh's coarsest level within it (<see cref="SdfMeshIrradianceScene.Build"/>). It is the receiver's normal bias
    /// (<see cref="SdfMeshIrradianceProbe.NormalBias"/>), a twentieth of the finest probe spacing: a surface moved less
    /// than the offset a receiver already stands off its own surface changes no side a probe sees it from, while the
    /// coarser levels hold a fraction of the triangles every bottom, hierarchy and probe-scene word is sized by.</summary>
    public const float TraceError = SdfMeshIrradianceProbe.NormalBias;
    /// <summary>The counter source's name.</summary>
    public const string SourceName = "sdf.mesh-gi";
    /// <summary>The probe slots a gather fills: the chosen stage's eight corners, then the remainder stage's eight.</summary>
    public const int GatherSlots = 16;

    // Declaring a kind is what lists it in the counters: the kinds below initialize in textual order after this field.
    private static readonly WorkKindRegistry Registry = new();

    /// <summary>Counts each trace scene built for a change of the static draws.</summary>
    public static readonly WorkKind Scenes = Registry.Declare(name: "sdf.mesh-gi.scenes", unit: "scenes", workClass: WorkClass.Pacing);
    /// <summary>Counts each geometry a scene build built: one no earlier scene held.</summary>
    public static readonly WorkKind GeometriesBuilt = Registry.Declare(name: "sdf.mesh-gi.geometries-built", unit: "geometries", workClass: WorkClass.Pacing);
    /// <summary>Counts each geometry a scene build took from the scene it replaced.</summary>
    public static readonly WorkKind GeometriesReused = Registry.Declare(name: "sdf.mesh-gi.geometries-reused", unit: "geometries", workClass: WorkClass.Pacing);
    /// <summary>Counts the triangles of the geometries scene builds built.</summary>
    public static readonly WorkKind TrianglesBuilt = Registry.Declare(name: "sdf.mesh-gi.triangles-built", unit: "triangles", workClass: WorkClass.Pacing);
    /// <summary>Counts each probe whose hits were traced: its placement and its hit buffer.</summary>
    public static readonly WorkKind Traced = Registry.Declare(name: "sdf.mesh-gi.traced", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts each probe relight: its radiance cubes and light visibility shaded from its cached hits.</summary>
    public static readonly WorkKind Relit = Registry.Declare(name: "sdf.mesh-gi.relit", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts landed traces whose interpolation support lay outside every camera in the selection snapshot.</summary>
    public static readonly WorkKind OutsideTraced = Registry.Declare(name: "sdf.mesh-gi.outside-traced", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts changed probe placements that must retrace without testing old hits on the device.</summary>
    public static readonly WorkKind ChangedPlacements = Registry.Declare(name: "sdf.mesh-gi.changed-placements", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts published hit sets reused because every change missed their recorded reach.</summary>
    public static readonly WorkKind UnchangedReach = Registry.Declare(name: "sdf.mesh-gi.unchanged-reach", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts landed relights whose interpolation support lay outside every camera in the selection snapshot.
    /// Other probes can still read their bounce.</summary>
    public static readonly WorkKind OutsideRelit = Registry.Declare(name: "sdf.mesh-gi.outside-relit", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts landed traces with neither a possible camera receiver nor a possible bounce receiver.</summary>
    public static readonly WorkKind UnreadTraced = Registry.Declare(name: "sdf.mesh-gi.unread-traced", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts landed relights with neither a possible camera receiver nor a possible bounce receiver.</summary>
    public static readonly WorkKind UnreadRelit = Registry.Declare(name: "sdf.mesh-gi.unread-relit", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts candidate visits dropped before live scheduling because neither a camera nor a bounced ray can read them.</summary>
    public static readonly WorkKind UnreadDeferred = Registry.Declare(name: "sdf.mesh-gi.unread-deferred", unit: "candidate-visits", workClass: WorkClass.Pacing);
    /// <summary>Counts each relight of a probe relit before under another geometry that kept the cube its point and
    /// spot lights send, since no change since reached the shadow segments of its hits.</summary>
    public static readonly WorkKind LocalKept = Registry.Declare(name: "sdf.mesh-gi.local-kept", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts each directional light a device relight took its hits' visibility of from the probe's cache rather
    /// than tracing its shadow rays again, since the light had not turned and the probe's hits, geometry and materials
    /// stood (<see cref="SdfMeshProbeRelight.KeptWord"/>): a shadow ray from each hit that faces the light.</summary>
    public static readonly WorkKind VisibilityKept = Registry.Declare(name: "sdf.mesh-gi.visibility-kept", unit: "lights", workClass: WorkClass.Pacing);
    /// <summary>Counts reaching traced lights past a probe's <see cref="SdfMeshIrradianceProbe.TracedLights"/> list, which
    /// evaluate unoccluded at that probe rather than dropping silently.</summary>
    public static readonly WorkKind TracedLightsOverflow = Registry.Declare(name: "sdf.mesh-gi.traced-lights-overflow", unit: "lights", workClass: WorkClass.Pacing);
    /// <summary>Counts rays in completed GPU trace jobs, including placement trials and subsequently invalidated batches.</summary>
    public static readonly WorkKind GpuRays = Registry.Declare(name: "sdf.mesh-gi.gpu-rays", unit: "rays", workClass: WorkClass.Pacing);
    /// <summary>Measured GPU time of completed trace submissions, including their hierarchy upload and readback copy.</summary>
    public static readonly WorkKind GpuTraceNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-trace-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Measured GPU time of completed relight submissions and feedback updates.</summary>
    public static readonly WorkKind GpuRelightNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-relight-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Counts the rays of <see cref="GpuRays"/> a ray query traced through the scene's acceleration structures;
    /// the rest took the software walk.</summary>
    public static readonly WorkKind GpuQueryRays = Registry.Declare(name: "sdf.mesh-gi.gpu-query-rays", unit: "rays", workClass: WorkClass.Pacing);
    /// <summary>The share of <see cref="GpuTraceNanoseconds"/> spent by trace submissions whose rays a ray query traced:
    /// rays a second for each walk are <see cref="GpuQueryRays"/> over this, and the remainders over the remainder.</summary>
    public static readonly WorkKind GpuQueryTraceNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-query-trace-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>The share of <see cref="GpuRelightNanoseconds"/> spent by relights whose shadow rays a ray query traced.</summary>
    public static readonly WorkKind GpuQueryRelightNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-query-relight-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Measured GPU time of the scene's acceleration-structure builds and compactions.</summary>
    public static readonly WorkKind GpuStructureNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-structure-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Counts the bottom-level acceleration structures built, one a geometry each published scene lacked.</summary>
    public static readonly WorkKind StructuresBuilt = Registry.Declare(name: "sdf.mesh-gi.structures-built", unit: "structures", workClass: WorkClass.Pacing);
    /// <summary>Counts the answered probe jobs of each kind, indexed trace, relight, select, camera sample.</summary>
    public static readonly WorkKind[] GpuJobs = DeclareJobKinds(measure: "jobs", unit: "jobs");
    /// <summary>Counts the units the answered probe jobs of each kind held (a relight's predicted rays,
    /// a selection's tests, any other kind's origins), indexed as <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobUnits = DeclareJobKinds(measure: "job-units", unit: "units");
    /// <summary>Counts the wall time, in nanoseconds, from a worker's submission of each answered probe job to its
    /// answer, indexed as <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobWaitNanoseconds = DeclareJobKinds(measure: "job-wait-nanoseconds", unit: "nanoseconds");
    /// <summary>Counts the wall time, in nanoseconds, from a worker's submission of each answered probe job to the probe
    /// service's take of it, which records and submits it to the queue: the round trip's wait for admission, indexed as
    /// <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobTakeNanoseconds = DeclareJobKinds(measure: "job-take-nanoseconds", unit: "nanoseconds");
    /// <summary>Counts the wall time, in nanoseconds, from the probe service's take of each answered probe job to its
    /// answer, read back once its fence signaled: the round trip's flight, whose GPU time the kind's GPU counter holds,
    /// indexed as <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobFlightNanoseconds = DeclareJobKinds(measure: "job-flight-nanoseconds", unit: "nanoseconds");
    /// <summary>Counts the frames the presentation passed (<see cref="SdfGpuWork.FramesPassed"/>) between a worker's
    /// submission of each answered probe job and its take, indexed as <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobTakeFrames = DeclareJobKinds(measure: "job-take-frames", unit: "frames");
    /// <summary>Counts the frames the presentation passed between the take of each answered probe job and its answer,
    /// indexed as <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobFlightFrames = DeclareJobKinds(measure: "job-flight-frames", unit: "frames");
    /// <summary>Counts the GPU time, in nanoseconds, each answered probe job was priced at as it was taken (its kind's
    /// rate, <see cref="SdfGpuWorkRate.SecondsOf(long)"/>), which the kind's GPU counter measures against, indexed as
    /// <see cref="GpuJobs"/>.</summary>
    public static readonly WorkKind[] GpuJobPriceNanoseconds = DeclareJobKinds(measure: "job-price-nanoseconds", unit: "nanoseconds");
    private static WorkKind[] DeclareJobKinds(string measure, string unit) =>
        [.. ((string[])["trace", "relight", "select", "camera-sample"]).Select(kind => Registry.Declare(name: $"sdf.mesh-gi.gpu-{measure}.{kind}", unit: unit, workClass: WorkClass.Pacing))];
    /// <summary>Measured GPU time spent selecting probes owing work.</summary>
    public static readonly WorkKind GpuSelectNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-select-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Queued trace jobs cancelled because their scene was replaced before admission.</summary>
    public static readonly WorkKind GpuCancelled = Registry.Declare(name: "sdf.mesh-gi.gpu-cancelled", unit: "jobs", workClass: WorkClass.Pacing);
    /// <summary>The times the probe service found the installed scene naming a mesh its residency no longer places
    /// (<see cref="NoteScenePlacement"/>), each of which makes the next scene build due.</summary>
    public static readonly WorkKind SceneUnplaced = Registry.Declare(name: "sdf.mesh-gi.scene-unplaced", unit: "scenes", workClass: WorkClass.Pacing);
    /// <summary>Counts the faults of the volume's background work (its trace worker, its camera sample) the volume
    /// contained: each ended that work, was reported on the error stream and made the volume rebuild.</summary>
    public static readonly WorkKind Faults = Registry.Declare(name: "sdf.mesh-gi.faults", unit: "faults", workClass: WorkClass.Pacing);
    /// <summary>Counts background admission checks that walk a scene's mesh placements.</summary>
    public static readonly WorkKind PlacementChecks = Registry.Declare(name: "sdf.mesh-gi.placement-checks", unit: "checks", workClass: WorkClass.Pacing);
    /// <summary>Counts admissions that reuse a successful check of the scene's current placements and backing.</summary>
    public static readonly WorkKind PlacementChecksReused = Registry.Declare(name: "sdf.mesh-gi.placement-checks-reused", unit: "checks", workClass: WorkClass.Pacing);
    /// <summary>Traversal stack or step-limit assertions; valid scenes must leave this at zero.</summary>
    public static readonly WorkKind TraversalFaults = Registry.Declare(name: "sdf.mesh-gi.traversal-faults", unit: "walks", workClass: WorkClass.Pacing);
    /// <summary>CPU sky captures for probe lighting: each renders the sky map and averages it over the hit texels.</summary>
    public static readonly WorkKind SkyCaptures = Registry.Declare(name: "sdf.mesh-gi.sky-captures", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts each time the relight fell behind while something moves: a probe a reader can read passed its
    /// level's age bound still owing a relight (<see cref="SdfLightingReadiness.Behind"/>).</summary>
    public static readonly WorkKind Behind = Registry.Declare(name: "sdf.mesh-gi.behind", unit: "cycles", workClass: WorkClass.Pacing);
    /// <summary>Counts camera hit traces, including rejected samples inside opaque geometry.</summary>
    public static readonly WorkKind CameraTraces = Registry.Declare(name: "sdf.mesh-gi.camera-traces", unit: "samples", workClass: WorkClass.Pacing);
    /// <summary>Counts relights of a cached camera sample's hits under a changed lighting.</summary>
    public static readonly WorkKind CameraRelights = Registry.Declare(name: "sdf.mesh-gi.camera-relights", unit: "samples", workClass: WorkClass.Pacing);
    /// <summary>Counts each camera sample asked of the volume (<see cref="TrySampleCamera"/>).</summary>
    public static readonly WorkKind CameraSamples = Registry.Declare(name: "sdf.mesh-gi.camera-samples", unit: "samples", workClass: WorkClass.Pacing);
    /// <summary>Device time spent gathering or tracing exposure meter samples.</summary>
    public static readonly WorkKind GpuCameraSampleNanoseconds = Registry.Declare(name: "sdf.mesh-gi.gpu-camera-sample-nanoseconds", unit: "nanoseconds", workClass: WorkClass.Pacing);
    /// <summary>Counts the static draws scene builds took into their trace scenes.</summary>
    public static readonly WorkKind StaticDraws = Registry.Declare(name: "sdf.mesh-gi.static-draws", unit: "draws", workClass: WorkClass.Pacing);
    /// <summary>Counts the top-level entries scene builds made: one a braid of a static draw.</summary>
    public static readonly WorkKind Entries = Registry.Declare(name: "sdf.mesh-gi.entries", unit: "entries", workClass: WorkClass.Pacing);
    /// <summary>Counts the bytes of the prefix each scene export packs on the host (the top level's nodes, its entries
    /// and one record an instance), which its upload sends whole.</summary>
    public static readonly WorkKind PrefixBytes = Registry.Declare(name: "sdf.mesh-gi.prefix-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts the entries of a frame's staging into the volume's gate that found it held by the volume's
    /// background work or another reader, so the staging thread waited.</summary>
    public static readonly WorkKind GateWaits = Registry.Declare(name: "sdf.mesh-gi.gate-waits", unit: "entries", workClass: WorkClass.Pacing);
    /// <summary>Counts probe records explicitly read from the device for CPU queries, including reference diagnostics.</summary>
    public static readonly WorkKind QueryReadbackRecords = Registry.Declare(name: "sdf.mesh-gi.query-readback-records", unit: "records", workClass: WorkClass.Pacing);
    /// <summary>Counts the cells the windows' refills read for whether their slots hold them, outside the gate.</summary>
    public static readonly WorkKind RefillCells = Registry.Declare(name: "sdf.mesh-gi.refill-cells", unit: "cells", workClass: WorkClass.Pacing);
    /// <summary>Counts the holds of the gate the refills' commits took, each writing a bounded run of slots.</summary>
    public static readonly WorkKind RefillSteps = Registry.Declare(name: "sdf.mesh-gi.refill-steps", unit: "holds", workClass: WorkClass.Pacing);
    /// <summary>Counts the table slots the probe caches' upkeep visited (moving a retained or grown table's entries into
    /// its successor, or releasing an unlinked table's), outside the frame.</summary>
    public static readonly WorkKind CacheSlots = Registry.Declare(name: "sdf.mesh-gi.cache-slots", unit: "slots", workClass: WorkClass.Pacing);
    /// <summary>Counts the holds of the gate the probe caches' upkeep took, each visiting a bounded run of slots.</summary>
    public static readonly WorkKind CacheSteps = Registry.Declare(name: "sdf.mesh-gi.cache-steps", unit: "holds", workClass: WorkClass.Pacing);
    /// <summary>Counts the times a probe cache had no room for entries asked of it: a request ahead of a batch, or a
    /// write refused as it landed. Each leaves its demand with the cache's upkeep, which publishes a table that holds it,
    /// and stays zero while the upkeep grows each cache before a landing needs the room.</summary>
    public static readonly WorkKind CacheRoomRefused = Registry.Declare(name: "sdf.mesh-gi.cache-room-refused", unit: "requests", workClass: WorkClass.Pacing);
    /// <summary>Counts the rows of relight batches the volume did not accept: a probe whose relight failed, a cell that
    /// left its window, a cache with no room, or a batch whose publication had ended. No such row is published, and each
    /// stays owed.</summary>
    public static readonly WorkKind RowsRefused = Registry.Declare(name: "sdf.mesh-gi.rows-refused", unit: "probes", workClass: WorkClass.Pacing);
    /// <summary>Counts the publish steps the device completed: each made one accepted relight batch's records visible
    /// (<see cref="SdfMeshProbePublishStep"/>).</summary>
    public static readonly WorkKind PublishSteps = Registry.Declare(name: "sdf.mesh-gi.publish-steps", unit: "steps", workClass: WorkClass.Pacing);
    /// <summary>Counts the publications ended because a publish step the volume had accepted could not run on the device:
    /// the volume lays itself out again and lights from nothing.</summary>
    public static readonly WorkKind PublicationsLost = Registry.Declare(name: "sdf.mesh-gi.publications-lost", unit: "publications", workClass: WorkClass.Pacing);
    /// <summary>Gets the most top-level entries one scene build made since the peaks were last cleared.</summary>
    public static readonly WorkKind PeakEntries = Registry.DeclarePeak(name: "sdf.mesh-gi.peak.entries", unit: "entries", workClass: WorkClass.Pacing);
    /// <summary>Gets the most prefix bytes one scene export packed since the peaks were last cleared.</summary>
    public static readonly WorkKind PeakPrefixBytes = Registry.DeclarePeak(name: "sdf.mesh-gi.peak.prefix-bytes", unit: "bytes", workClass: WorkClass.Pacing);

    /// <summary>Gets the kinds the counters count, in report order, for a reader that registers the source before a
    /// volume exists.</summary>
    public static ReadOnlySpan<WorkKind> Kinds => Registry.Kinds;

    /// <summary>Gets the volume's counts: its scene builds, the geometry and entries they built and reused, the prefix
    /// bytes their exports pack, its probe traces and relights, and its behind cycles.</summary>
    public WorkCounterSet Counters { get; } = new(kinds: Kinds, name: SourceName);

    private static readonly Vector3[] PlacementDirections = BuildDirections(count: 32);

    private static Vector3[] BuildDirections(int count) {
        var directions = new Vector3[count];

        for (var ray = 0; (ray < count); ray++) { directions[ray] = LowDiscrepancy.SphericalFibonacci(count: count, index: ray); }
        return directions;
    }

    // Each cube axis's cosine-weighted share of the sphere under the hit buffer's quadrature: the normalisation of a cube
    // axis's sky share and radiance.
    // The cube axes, in the order a cube stores them: +X, -X, +Y, -Y, +Z, -Z.
    private static readonly Vector3[] Axes = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
    private static readonly float[] AxisTotals = BuildAxisTotals();

    private static float[] BuildAxisTotals() {
        var totals = new float[6];
        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;

        for (var texel = 0; (texel < directions.Length); texel++) {
            for (var axis = 0; (axis < 6); axis++) { totals[axis] += (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: directions[texel], vector2: Axes[axis]))); }
        }
        return totals;
    }

    // The probes one trace batch takes before it looks again at the camera, the lighting and the budget while bakes land:
    // a scene change drops the batch in flight, so a trace batch then stays small. Once the bake owes no opaque static
    // mesh (m_bakeSettled) the scene stands, and a trace batch takes DrainBatchProbes as a relight's does: a batch is one
    // round trip through the probe service whatever its size, so the trace's rate is the batch over that round trip, and a
    // small batch leaves the GPU idle between them.
    private const int BatchProbes = 384;
    // Whether the latest staged frame's bake owed no opaque static mesh; under the gate.
    private bool m_bakeSettled;
    // The probes a relight batch takes at most, within the frame's relight credit, and a converged frame's batch. A batch
    // is one round trip through the probe service, which cuts it into jobs within the live allowance, so a batch's size
    // bounds probes per round trip, not GPU time per frame: a batch smaller than the frame's credit leaves the GPU idle
    // between round trips and the authored relightPerFrame unspent. Larger bounded batches amortize completion/pump
    // latency without submitting the entire High window as one long-running dispatch. CPU reference uses the same
    // boundaries. An arrival's fill is round-trip bound, its GPU work a small part of each trip, so a batch holds a
    // sizeable share of a lab's window: the probe service still cuts it into jobs within the live allowance.
    private const int DrainBatchProbes = 8192;

    // The trace's workers: a lighting-converged frame waits for its window traced to the end, so it traces on all but two of the
    // machine's processors; a trace behind rendered frames takes a quarter of them, so the frame thread keeps a core of
    // its own and the memory bandwidth it packs and uploads with.
    private static readonly int DrainWorkers = Math.Max(val1: 1, val2: (Environment.ProcessorCount - 2));
    private static readonly int BackgroundWorkers = Math.Max(val1: 1, val2: (Environment.ProcessorCount / 4));
    // The least wall time between two scene builds of frames that do not converge lighting (ScenePendingDue), so the
    // trace measures what has landed without restarting on every arrival. Presentation only: the scene a frame lights by
    // is never simulation state.
    private static readonly TimeSpan PendingSceneInterval = TimeSpan.FromSeconds(value: 4d);
    // Continuous asynchronous captures are throttled because they render and project the sky on the frame thread.
    private static readonly TimeSpan LightingInterval = TimeSpan.FromSeconds(value: 0.1d);

    // The most relights a probe takes under one lighting while its bounce converges, and the change a relight may make
    // to an axis's luminance, as a share of it plus a floor in nits, for the bounce to count as converged.
    private const int MaxSweeps = 32;
    // The geometry changes the volume remembers; a probe traced before the oldest traces again.
    private const int MaxChanges = 16;
    // The lighting versions whose capture times the volume remembers.
    private const int MaxVersionTimes = 4096;
    private const float ConvergedShare = SdfMeshProbeRelight.ConvergedShare;
    private const float ConvergedFloor = SdfMeshProbeRelight.ConvergedFloor;
    // Continuous asynchronous skies keep the preceding capture while every sky texel's channel is within this share of
    // its own value in either capture, so no probe's sky light moves past it, however few rays reach the sky.
    private const float SkyTolerance = 1.0e-3f;
    private readonly Lock m_gate = new();
    private readonly Level[] m_levels;
    // The holds every read of the probe caches takes, and the blocks their entries dropped, which return to the pool
    // once no hold that could read them is open (ProbeStorage).
    private readonly ReaderEpochs<Reclaimable> m_blocks = new();

    private static Level[] CreateLevels(IAllocator allocator, ReaderEpochs<Reclaimable> blocks, WorkCounterSet counters) {
        var levels = new Level[SdfMeshIrradianceProbe.Levels];

        for (var index = 0; (index < levels.Length); index++) { levels[index] = new Level(allocator: allocator, index: index, blocks: blocks, counters: counters); }
        return levels;
    }

    /// <summary>Describes the probe caches the volume keeps across window moves, over every level: their probes, their
    /// tables' capacity and bytes, and the bytes of the hit and light blocks their entries hold. Safe to read from any
    /// thread; accounting holds the volume gate while walking retained slots.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribeCache() {
        var (table, blocks, capacity, count) = CacheFigures();

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"probe-cache-probes={count} probe-cache-capacity={capacity} probe-cache-table={table}B probe-cache-blocks={blocks}B probe-cache-bytes={(table + blocks)}B trace-scene-cpu-array-bytes={(m_scene?.HierarchyBytes ?? 0)} {GpuTrace?.DescribeMemory()}");
    }

    // The probe caches' table bytes over every level; the blocks their entries name are read apart (m_blockOwner), since
    // they lie in another row.
    private long CacheTableBytes() => CacheFigures().Table;
    // Every level's probe cache: its table bytes, capacity and probes, summed, and the bytes of the hit and light blocks
    // the volume holds (ProbeStorage.Charge): every block not yet returned, named by an entry, a batch in flight or a
    // retired table a reader may still hold.
    private (long Table, long Blocks, int Capacity, int Count) CacheFigures() {
        long table = 0;
        int capacity = 0, count = 0;

        lock (m_gate) {
            foreach (var level in m_levels) {
                var (levelTable, levelCapacity) = level.Cache.Bytes();

                table += levelTable;
                capacity += levelCapacity;
                count += level.Cache.Count;
            }
        }

        return (table, Interlocked.Read(location: ref m_blockBytes), capacity, count);
    }
    // The bytes of the hit and light blocks the volume holds, kept as they are charged and returned (ProbeStorage).
    private long m_blockBytes;

    // The worker's candidates, kept across batches: one worker runs at a time.
    private readonly List<Candidate> m_candidates = [];
    // A drain's probes with no front hit, which its bounce passes skip and its fill passes take (Drain); the drain's alone.
    private readonly List<Candidate> m_restingCandidates = [];
    // The worker's batches whose relight is on the device and whose landing waits, oldest first (Batch, LandAhead), and the
    // batches' storage not in use, kept across batches; the worker's alone. At most RelightsAhead batches wait, so with the
    // one the worker builds, the probe service holds a batch's relight in each of its stages
    // (SdfMeshProbeGpuWork.Stages), and a batch's index names its stage. The queue holds its most from the start, so
    // adding a batch to it allocates nothing.
    private const int RelightsAhead = (SdfMeshProbeGpuWork.Stages - 1);
    private readonly Queue<BatchState> m_ahead = new(capacity: SdfMeshProbeGpuWork.Stages);
    private readonly Stack<BatchState> m_freeBatches = new(capacity: SdfMeshProbeGpuWork.Stages);
    private int m_batchesMade;
    // The publish steps the worker submitted whose completion it has not waited out, oldest first. The worker's alone.
    private readonly Queue<(SdfMeshProbeGpuWork Service, SdfMeshProbeGpuWork.Call Call)> m_publishing = new();

    private int m_selectionLighting;
    private int m_selectionSweep;
    private bool m_interleaving;

    private SdfDisplayDemand m_demand = SdfDisplayDemand.Empty;

    // The geometry, windows, layout, sweep and lighting the worker's list was made for; where its traces end and the
    // overdue or lighting-stale relights after them end; where the worker stands in its traces and in its relights; and
    // the time it spent on each since listing (Work). The worker's alone, as the list is.
    private bool m_listed;
    private int m_listGeometry;
    private int m_listWindow;
    private Layout m_listLayout;
    private int m_listSweep;
    private int m_listLighting;
    private float m_listAgeTarget;
    private int m_listPublication;
    private int m_listTraces;
    private int m_listUrgent;
    private int m_listTraceCursor;
    private int m_listRelightCursor;
    private long m_listTraceTicks;
    private long m_listRelightTicks;

    // The worker's store of a batch's landed probes (StoreLanded): the cells that landed, the window cells they restore,
    // and the slot words composed for those.
    private readonly List<(int Level, (int X, int Y, int Z) Cell)> m_landed = [];
    private readonly List<(int Level, (int X, int Y, int Z) Cell)> m_restoreCells = [];
    // The volume's slot words. A reader outside the gate takes the reference under the gate inside an open hold of
    // m_blocks, which a replacement retires the old words to (RetireVolume), so they are freed only once it ends.
    private VolumeWords m_volume = VolumeWords.None;
    // The publication's serial, which EndPublication alone moves: whenever what the volume accepted stops standing (new
    // volume words, a device that lost what it showed, an era's start), never with a window move or a geometry. A job's
    // result is accepted only under the serial it was asked under (Accept, KeepsGpuCommit). Under the gate.
    private int m_publication;
    // The publication's generations, each from zero as a publication begins: the batches Accept has accepted under it
    // (m_generation), and the last of them the device has shown (m_shown, NotePublished). A volume traced on the host
    // shows a generation once the worker has written its records into the words (StoreLanded). Under the gate.
    private long m_generation;
    private long m_shown;
    private readonly Stopwatch m_clock = new();
    // When the latest scene build began, a timestamp of Time; zero before the first.
    private long m_sceneStartedAt;
    private long? m_sceneRefusedAt;
    private long? m_diagnosticRefusedAt;

    private SdfWorldTables? m_writeTables;
    private Action<ReadOnlyMemory<uint>>? m_write;
    private SdfMeshIrradianceScene? m_scene;

    /// <summary>Acquires an opaque static BVH of the supplied frame's exact drawn static meshes: the trace scene where it
    /// holds them, and otherwise, where the trace scene holds groups' floors in their place (<see cref="SdfMeshDraw.Trace"/>),
    /// a scene of the drawn meshes this call builds on the thread pool and keeps while they stand.</summary>
    /// <param name="frame">The retained rendered frame.</param>
    /// <returns>The matching scene under a claim the caller disposes, or null while absent or building.</returns>
    public SdfMeshIrradianceScene? DiagnosticScene(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(frame);
        lock (m_gate) {
            if (m_disposed) { return null; }
            if (Draws(draws: m_diagnosticDraws, count: m_diagnosticCount, frame: frame)) { return m_scene?.Acquire(); }
            if ((m_drawnScene is { } drawn) && Draws(draws: m_drawnDraws, count: m_drawnDraws.Length, frame: frame)) { return drawn.Acquire(); }
            if (m_drawnBuild is { IsCompleted: false } || WaitingForMemory(m_diagnosticRefusedAt)) { return null; }

            var rows = frame.DrawRows;
            var input = new List<SdfMeshDraw>();

            // The draws Draws compares a scene against: a group's floor beside its finer tier stands outside it.
            for (var row = 0; (row < rows.Count); row++) {
                if (rows[row] is { InStaticScene: true } draw) { input.Add(item: draw); }
            }
            m_drawnClaims.Update(draws: input);

            var previous = (m_drawnScene ?? m_scene)?.Acquire();

            m_drawnBuild = Task.Run(action: () => {
                SdfMeshIrradianceScene? scene;

                using (previous) { scene = TryBuildScene(input, previous); }
                lock (m_gate) {
                    if (scene is null) {
                        m_diagnosticRefusedAt = Time.GetTimestamp();
                        m_drawnClaims.Update(draws: Array.Empty<SdfMeshDraw>());
                        return;
                    }
                    m_diagnosticRefusedAt = null;
                    if (m_disposed) { scene.Dispose(); return; }
                    m_drawnScene?.Dispose();
                    (m_drawnScene, m_drawnDraws) = (scene, [.. input]);
                }
            });
            return null;
        }
    }
    // Whether a frame's static draws, as drawn, are the given draws, counted as multisets of their mesh, transform and
    // material. Under the gate.
    private static bool Draws(SdfMeshDraw[] draws, int count, SdfFrame frame) {
        var counts = new Dictionary<(ByReference<SdfMesh> Mesh, Matrix4x4 ObjectToWorld, int Material), int>();

        for (var i = 0; (i < count); i++) {
            var draw = draws[i];
            if (!HasComparableTransform(in draw)) { return false; }
            (ByReference<SdfMesh>, Matrix4x4, int) key = (draw.Mesh, draw.FixedPlacement, draw.Material);

            counts[key] = (counts.GetValueOrDefault(key: key) + 1);
        }
        var rows = frame.DrawRows;

        for (var row = 0; (row < rows.Count); row++) {
            var draw = rows[row];

            if (!draw.InStaticScene) { continue; }
            if (!HasComparableTransform(in draw)) { return false; }
            (ByReference<SdfMesh>, Matrix4x4, int) key = (draw.Mesh, draw.FixedPlacement, draw.Material);

            if (!counts.TryGetValue(key: key, value: out var left)) { return false; }
            if (left == 1) { counts.Remove(key: key); } else { counts[key] = (left - 1); }
        }
        return (counts.Count == 0);
    }
    // The diagnostics' scene of the drawn static meshes (DiagnosticScene), its draws, the meshes its build reads, claimed
    // as it starts, and the build. Under the gate.
    private SdfMeshIrradianceScene? m_drawnScene;
    private SdfMeshDraw[] m_drawnDraws = [];
    private readonly SdfMeshClaims m_drawnClaims = new();
    private Task? m_drawnBuild;

    // The static draws the installed scene was built from (the first m_diagnosticCount of the array), and the array the
    // next build's snapshot is written into, both rented. Builds run one at a time and swap the two as one installs, so
    // the spare is read by nobody: the build that read it as its previous draws finished before the next one starts.
    private SdfMeshDraw[] m_diagnosticDraws = [];

    private int m_diagnosticCount;

    private SdfMeshDraw[] m_snapshotDraws = [];
    // The meshes the latest snapshot names, claimed from the frame thread as the snapshot is taken and held until the
    // next snapshot moves them, so a build reads only claimed meshes; a snapshot naming the meshes the last one named
    // takes no claim.
    private readonly SdfMeshClaims m_snapshotClaims = new();
    // A build's count of the static draws the scene it replaces held, kept across builds (one runs at a time).
    private readonly Dictionary<(ByReference<SdfMesh> Mesh, Matrix4x4 ObjectToWorld, int Material), int> m_changeCounts = new();
    private readonly List<Box> m_changeBoxes = [];

    // The static-draw digests of the installed scene and of the build in flight; null for none.
    private MultisetDigest? m_sceneKey;
    private MultisetDigest? m_buildingKey;

    // The static-draw key as StaticKey last folded it, and what it read: the list and its journal, the journal serial and
    // list revision, and per draw whether it was static and its own digest. A frame whose journal names only rows that
    // are and were not static, or that digest as they did, keeps the key without reading the rest of the list. A row's
    // element reads its look (its trace, mesh and piece), so the key follows the entry journal too (CollectResolved): a
    // change of look re-keys the rows naming its entries, and a tier swap under one trace keeps each row's element.
    private readonly Puck.Abstractions.Gpu.GpuRowCursor m_keyCursor = new();
    private readonly Puck.Abstractions.Gpu.GpuRowCursor m_keyEntryCursor = new();
    private readonly Puck.Abstractions.Gpu.GpuUploadRuns m_keyEntryRuns = new(capacity: Puck.Abstractions.Gpu.GpuRegion.MaxCopyRuns);

    private MultisetDigest m_keyValue;
    private int m_keyStatic;
    private int m_keyExtent;
    private long m_skipKeyThrough;

    private ulong[] m_drawKeys = [];
    private bool[] m_drawStatic = [];
    private readonly HashSet<int> m_staticRows = [];
    private readonly Puck.Abstractions.Gpu.GpuUploadRuns m_keyRuns = new(capacity: Puck.Abstractions.Gpu.GpuRegion.MaxCopyRuns);

    private Task? m_build;
    private Lighting? m_lighting;
    private ulong m_lightingKey;
    // Whether the latest frame found the lighting changed from the capture's and left it waiting out the capture
    // interval: the volume owes the change a relight it has not yet counted, so it is not at rest (SettlingTerms). Under
    // the gate.
    private bool m_captureWaiting;
    // The geometry the latest capture was taken under (m_geometry at its capture); under the gate.
    private int m_capturedGeometry;
    // The sky reading the latest capture was taken under (SdfWorldTables.SkyReading), null for none, and the packed sky
    // it was taken for. A procedural sky captures again only when its light changed (SdfSkyEnvironment.SameLight: a
    // cloud deck's drift is the same light); a sky holding images, whose pack never sees them, when its reading
    // changed; and either when the door's reading appears or goes. Under the gate.
    private SdfSkyReading? m_lightingSkyReading;
    private SdfSkyBlock m_lightingSky;
    private readonly SdfSkyLayer[] m_lightingSkyLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    // Whether the latest staging found the sky lighting the volume and its latest projection's map still owed from the
    // device: the sky the probes are relit under may not be the one shown, so the volume is not at rest (SettlingTerms)
    // and a converging frame waits for it. Under the gate.
    private bool m_skyReadingOwed;

    private ulong m_localKey;
    private int m_localVersion;
    private ulong m_lightsKey;
    private int m_lightsVersion;
    private long m_lightingCheckedAt;
    private int m_lightingVersion;
    private SdfAppearance? m_materialsAppearance;
    private SdfMeshIrradianceScene? m_materialsScene;
    private ulong m_materialsKey;

    private readonly SdfSkyLayer[] m_skyLayers = new SdfSkyLayer[SdfSky.MaxLayers];
    private readonly SdfSkyDetails m_skyDetails = new();

    // The volume's geometry: advanced by a scene build, a layout change or a change of the rays' reach, so every probe
    // traced before it that the change may reach traces again; the latest changes, each with the boxes of the static
    // draws it added or removed, null for every probe.
    private int m_geometry;

    private readonly List<(int Geometry, ChangeTree? Tree)> m_changes = [];
    // The snapshots' copy of m_changes, made again only once the source changes.
    private (int Geometry, ChangeTree? Tree)[]? m_changesSnapshot;
    // The held demand's guard band bounds where the listing admits probes. A submitted batch can finish after it moves.
    private SdfDisplayDemand m_readerDemand = SdfDisplayDemand.Empty;
    private SdfDisplayDemand? m_listReaders;
    private bool m_readersFilled;
    // When each recent lighting version was captured, from the version m_versionBase on: a probe's lighting has been
    // stale since the version after its own was captured.
    // A window of append-only storage (AppendOnlyWindows), so a worker's snapshot holds it as published without a copy.
    private ReadOnlyMemory<long> m_versionTimes;
    private long[]? m_versionStorage;
    private int m_versionEnd;
    private int m_versionBase = 1;

    private Layout m_layout;
    private SdfMeshIrradianceParameters m_published;
    private SdfIndirectBudget m_budget;
    // The budget's grants not yet spent: probes the worker may relight and trace before the next frame grants more.
    private double m_relightCredits;
    private double m_traceCredits;
    // The windows' refill and the probe caches' upkeep (Refill, Upkeep): the windows' version, which a move of any level
    // advances, whether a refill is owed, the refill in flight on the thread pool, whether it and the caches' upkeep
    // still run, and the cells a refill lists.
    private int m_windowVersion;
    private bool m_refillOwed;
    private bool m_refillRunning;
    private bool m_upkeepRunning;
    private Task? m_refill;

    private readonly List<(int Level, (int X, int Y, int Z) Cell)> m_refillCells = [];
    private CameraSample?[] m_cameraSamples = [];

    private int m_nextCameraSample;
    // Whether the windows have been laid out; every reader reads WindowsStand, which also asks the words' era.
    private bool m_windowValid;
    private Task? m_worker;
    // Whether the windows may hold probes the worker has not yet traced or relit under the current lighting: set when the
    // scene, the lighting or a window changes, cleared when the worker finds nothing left to do. m_traceOwed is the part
    // a geometry change owes: probes not yet traced against the current scene.
    private bool m_owed;
    private bool m_traceOwed;
    // The correction histories' fill (SdfMeshProbeRelight.HistoryLimit): whether a relight landed a probe whose history is
    // still short of its limit, and whether the running worker was started only to fill them. A fill relights those
    // probes at the background share once nothing else is owed, and never holds the volume settling: the volume
    // converges on the cubes without their corrections, and a young correction only weighs less until it fills. Under
    // the gate. m_fillList is the listing worker's own: whether its current listing takes the young probes; m_drainFill the
    // drain's: whether its passes fill the histories, which it starts once the bounce has converged. m_sweepYoung: whether
    // a relight of the drain's pass left a history young.
    private bool m_historyOwed;
    private bool m_filling;
    private bool m_fillList;
    private bool m_drainFill;
    private bool m_sweepYoung;

    // The bounce iteration: the sweep the worker is relighting the windows in (every probe once a sweep), whether a
    // probe of this sweep moved past the convergence bound, the sweeps since the inputs last changed, and whether a
    // lockstep frame waits for the worker to yield. Under the gate.
    private int m_sweep = 1;

    private bool m_sweepMoved;
    // Whether a probe landed since the last publication moved past the convergence bound. A publication of probes that
    // all stayed within it (a history fill's relights) changes the light below what a still view shows, so it leaves the
    // views' signature alone (m_publishStands). Under the gate.
    private bool m_landedMoved;
    private bool m_publishStands;
    // Whether the latest publication was held back, so a view still shows the light before it.
    private bool m_publishHeld;
    private int m_sweepsSince;
    private bool m_yield;
    private bool m_unconvergedReported;
    // The state the cache's light was drained for, cleared once asynchronous work relights any of it: a lighting-converged frame
    // whose state differs drains, so its light never carries the bounce asynchronous frames left.
    private (int Geometry, int Lighting, int Windows, Layout Layout) m_drained;

    // Whether the views have yet to be shown something the volume accepted: the device has not run every publish step
    // (m_shown), or a level holds slots changed since the tables' last publication.
    private bool Dirty {
        get {
            if (m_shown != m_generation) { return true; }
            foreach (var level in m_levels) {
                if (level.Changed.Count > 0) { return true; }
            }
            return false;
        }
    }

    // Whether the latest Stage wrote the volume table: the frame it prepared must render even once the work is done.
    // m_geometryWrote is the part of that write a trace or a window move made; m_tracedLanded marks traced probes the
    // device shows and the tables have not yet published, and m_tracesPublishing counts the accepted batches holding a
    // trace whose publish step the device has not yet run.
    private bool m_wrote;
    private bool m_geometryWrote;
    private bool m_tracedLanded;
    private int m_tracesPublishing;
    // The published geometry's serial (SdfMeshIrradianceParameters.Geometry), and whether a landed retrace or a
    // republication owes it a step at the next publication that copies slots. It steps there and nowhere else, so a
    // gather kept under a serial never saw the slots a later step published.
    private uint m_geometrySerial = NextGeometrySerial();
    private bool m_geometryOwed;
    // The geometry serials taken across the process, so no two publications of any volumes share one.
    private static uint GeometrySerials;
    // The published windows' serial (SdfMeshIrradianceParameters.Windows): it steps with each publication that moves a
    // window without laying its slots out again.
    private uint m_windowSerial;
    private bool m_reported;
    private long m_traced;
    private long m_relit;
    private long m_rays;

    /// <summary>Gets the brightest luminance, in nits, of the sky the probes' lighting sees over its environment map;
    /// zero while no lighting is captured or the sky is no source of it.</summary>
    public float SkyPeakLuminance {
        get {
            lock (m_gate) {
                return ((m_lighting is null) ? 0f : m_skyPeak);
            }
        }
    }

    private float m_skyPeak;

    /// <summary>Gets whether probes are being traced or relit or wait to reach the volume table, or a camera sample is in
    /// flight: true throughout a lighting that changes every frame. A frame converging its lighting waits this out; a view
    /// does not, since what the volume publishes reaches it through its signature (each publication, and its exposures'
    /// air light and camera light).</summary>
    public bool Settling {
        get {
            lock (m_gate) {
                return (SettlingTerms(names: null) != SdfMeshSettling.None);
            }
        }
    }
    /// <summary>Gets each term that keeps the volume settling now (<see cref="Settling"/> holds while any does), so a
    /// reader timing a wait for the volume's light names the work it waited on. Safe to read from any thread; allocates
    /// nothing.</summary>
    public SdfMeshSettling SettlingNow {
        get {
            lock (m_gate) {
                return SettlingTerms(names: null);
            }
        }
    }
    // The terms that keep the volume settling, naming each into `names` when given; under the gate. A faulted worker,
    // camera sample or scene build settles nothing: the next Stage reports it. The readiness verdict passes `verdict`, which
    // leaves out a steady camera sample (CameraSampleSteady); a converging frame still waits one out, so its light never
    // depends on asynchronous progress.
    private SdfMeshSettling SettlingTerms(List<string>? names, bool verdict = false) {
        var settling = SdfMeshSettling.None;

        void Term(bool holds, SdfMeshSettling term, string name) {
            if (!holds) { return; }
            settling |= term;
            names?.Add(item: name);
        }
        Term(holds: ((m_gpuCameraSampleTask is { IsFaulted: true }) || ((m_gpuCameraSampleTask is { IsCompleted: false }) && !(verdict && CameraSampleSteady))), term: SdfMeshSettling.CameraSample, name: Named(task: m_gpuCameraSampleTask, name: "camera-sample"));
        Term(holds: ((m_worker is { IsFaulted: true }) || ((m_worker is { IsCompleted: false }) && (m_owed || !m_filling))), term: SdfMeshSettling.Worker, name: Named(task: m_worker, name: ((names is not null) ? DescribeWorker() : "worker")));
        Term(holds: (m_build is { IsCompleted: false } or { IsFaulted: true }), term: SdfMeshSettling.Build, name: Named(task: m_build, name: "build"));
        Term(holds: RecoveringFromFault, term: SdfMeshSettling.Recovering, name: ((names is null) ? "recovering" : $"recovering-from-{m_fault}"));
        Term(holds: ((m_scene is not null) && m_owed), term: SdfMeshSettling.Owed, name: "owed");
        Term(holds: m_refillOwed, term: SdfMeshSettling.Refill, name: "refill");
        Term(holds: m_volumeReplacementOwed, term: SdfMeshSettling.VolumeAllocation, name: "volume-allocation");
        Term(holds: Dirty, term: SdfMeshSettling.Unpublished, name: ((m_shown != m_generation) ? "publishing" : "unpublished"));
        Term(holds: m_wrote, term: SdfMeshSettling.Wrote, name: "wrote");
        Term(holds: m_captureWaiting, term: SdfMeshSettling.Capture, name: "capture-waiting");
        Term(holds: m_skyReadingOwed, term: SdfMeshSettling.SkyReading, name: "sky-reading-owed");
        return settling;

        // A task's term, naming its fault where it faulted; only a description asks.
        string Named(Task? task, string name) => (((names is not null) && (task is { IsFaulted: true } faulted))
            ? $"{name}-faulted:{faulted.Exception?.GetBaseException().GetType().Name}:{faulted.Exception?.GetBaseException().Message}"
            : name);
    }
    // The worker's settling term by name: what its current list still owes, its traces and its relights left (`owed=`, a
    // moment's state the worker writes outside the gate, bounded by the windows' probes), and while its probe service
    // holds it, what the device waits on (SdfMeshProbeGpuWork.DescribeWait). Under the gate.
    private string DescribeWorker() {
        var owed = (Volatile.Read(location: ref m_listed)
            ? FormattableString.Invariant($"-owed={Math.Max(val1: 0, val2: (Volatile.Read(location: ref m_listTraces) - Volatile.Read(location: ref m_listTraceCursor)))}t/{Math.Max(val1: 0, val2: (m_candidates.Count - Volatile.Read(location: ref m_listRelightCursor)))}r")
            : string.Empty);

        return ((m_gpuTrace?.DescribeWait() is { } wait) ? $"worker{owed}-{wait}" : $"worker{owed}");
    }
    // Whether the camera sample in flight is the steady state of motion: asked only because what it samples moved (a
    // camera, or a medium riding a moving shape) under the light, scene and client its standing answer read, which was
    // asked within the motion span and an interval of now. A moving sampled position re-asks one each LightingInterval for
    // as long as it moves, so the verdict reads it as recurring work within its bound, as a walking camera's owed probes
    // are; an answer that falls further behind holds the verdict. Under the gate.
    private bool CameraSampleSteady => m_gpuCameraSampleSteady && (m_gpuCameraSample is { } answered) &&
        (Time.GetElapsedTime(startingTimestamp: answered.AskedAt) <= (MotionSpan + LightingInterval));
    // The settling terms that hold, by name, or none; under the gate.
    private string DescribeSettling() {
        var names = new List<string>();

        return ((SettlingTerms(names: names) != SdfMeshSettling.None) ? string.Join(separator: ',', values: names) : "none");
    }
    /// <summary>Gets whether the volume's background work is computing on the host: a scene build runs, or the worker runs
    /// while its probe service waits on no answer from the device, or a scene upload's worker cuts the scene before any
    /// of it can be carried, or a camera sample the device has answered is being copied and published on the pool. A
    /// frame driven while this holds advances nothing the work waits for, so a device-free driver waits this out before
    /// its next frame. A built scene held back until the trace unit running on the
    /// installed scene ends computes nothing, and the unit waits on the device, so it is not host work. Safe to read
    /// from any thread.</summary>
    public bool HostWorking {
        get {
            lock (m_gate) {
                return ((m_volumeBuild is { IsCompleted: false }) ||
                    ((m_build is { IsCompleted: false }) && (m_pendingInstall is null)) ||
                    ((m_worker is { IsCompleted: false }) && !(m_gpuTrace?.AwaitsDevice ?? false)) ||
                    ((m_gpuCameraSampleTask is { IsCompleted: false }) && (m_gpuCameraSampleAnswer is { Answered: true })) ||
                    (m_gpuTrace?.CutsScene ?? false));
            }
        }
    }
    // The arrival's test, stricter than the lit verdict's: at rest, or under a moving lighting with the geometry settled and
    // the relight within its age bound, so the unbudgeted first fill runs until the geometry has none owed. A volume with no
    // bound (Bounded) ends its arrival under a moving lighting once its geometry has settled: its relight has no bound to
    // meet, and the first fill's allowance would otherwise outlast the arrival for as long as the lighting moves. Under the
    // gate.
    private bool ConvergedTerms =>
        (AtRestUnder(movingLighting: MovingLighting, movingWindows: false, terms: SettlingTerms(names: null), relightBehind: IsDue(RelightDeadline(), Time.GetTimestamp())) ||
            (!Bounded && MovingLighting && !RecoveringFromFault && HasDebtListing && !GeometrySettling));
    // The lit verdict (SdfLightingReadiness.Lit, ReadinessOf): at rest with no readable probe past its relight deadline
    // (one a listing deferred by phase holds the verdict until its relight lands, though no term holds),
    // or, while something moves (a lighting whose directionals or sky map moved with the presented clock, or windows the
    // views' cameras moved across cells, twice within the motion span, the later within it of now), no fault held, a
    // listing made, no readable probe past its relight deadline, and the geometry either settled or, while the windows
    // move, its oldest unpaid event within the finest level's bound. A probe no view or bounce can read is relit once a
    // reader can, and is not judged. `terms` and `relightBehind` are the caller's one read of SettlingTerms and of
    // the deadline, so a verdict that also names them reads the same ones it decided by, though a task or a deadline
    // turns between two reads.
    // Invariant: geometry work owed is steady state only while the windows move, since only moving windows make it recur.
    // A moving lighting alone owes relights, never geometry: the geometry a single jump owes (a posed camera's window, a
    // changed scene) ends given time however the lighting moves, so it is work still settling, never the device's standing
    // state. And owed work under motion is steady state only within a bound, which the budget's age target sets
    // (Bounded): with none, nothing owed is within its bound, so the volume is lit only at rest. This test is the one
    // place that admits owed work, and ReadinessOf names it as it decides. Under the gate.
    private bool AtRestUnder(bool movingLighting, bool movingWindows, SdfMeshSettling terms, bool relightBehind) =>
        !relightBehind && ((!movingLighting && !movingWindows) ? terms == SdfMeshSettling.None :
            Bounded && (terms == SdfMeshSettling.None || (!RecoveringFromFault && HasDebtListing &&
                (movingWindows ? m_worker is not { IsFaulted: true } && !GeometryBehind : !GeometrySettling))));
    // Whether the budget bounds how far the light may trail what moves (its age target): only then can owed work under
    // motion be within its bound, or past it. Under the gate.
    private bool Bounded => (m_budget.Age > 0f);

    // Whether the published geometry is still changing: a scene build, a trace or a window's refill owed. A relight in
    // progress leaves the probes' cells, origins and surface maps as they stand. Under the gate.
    private bool GeometrySettling => GeometryTerms(names: null);
    // GeometrySettling's terms, naming each that holds into `names` when given (joined by '+'), so a moving lighting's
    // pending measurement says what keeps its geometry changing. Under the gate.
    private bool GeometryTerms(List<string>? names) {
        var settling = false;

        void Term(bool holds, string name) {
            if (!holds) { return; }
            settling = true;
            names?.Add(item: name);
        }
        Term(holds: m_volumeReplacementOwed, name: "volume-allocation");
        Term(holds: (m_worker is { IsFaulted: true }), name: "worker-faulted");
        Term(holds: (m_build is { IsCompleted: false } or { IsFaulted: true }), name: "scene-build");
        Term(holds: ((m_scene is not null) && m_traceOwed), name: "trace-owed");
        Term(holds: m_refillOwed, name: "refill");
        Term(holds: (!m_readersFilled && Unwritten), name: "unwritten");
        Term(holds: (m_tracedLanded || (m_tracesPublishing > 0)), name: "traced-unpublished");
        Term(holds: m_geometryWrote, name: "geometry-wrote");
        return settling;
    }
    private bool Unwritten {
        get {
            foreach (var level in m_levels) {
                if (level.Unwritten > 0) { return true; }
            }
            return false;
        }
    }

    /// <summary>Advances the volume for a frame of the mesh path before the frame's upload: rebuilds the scene when what
    /// it holds for the static draws changed (each draw's trace mesh, <see cref="SdfMeshDraw.Trace"/>, else its drawn
    /// mesh), paced by the installed scene's trace progress and installed between the worker's batches, captures a
    /// changed lighting, grants the frame's budget, moves each level's window with the views' cameras, starts the worker
    /// on the probes the windows lack or whose lighting is stale, and publishes the probes that landed: the tables bind
    /// the probe service's feedback table they were committed into. First it sizes the residency's lighting reservation
    /// (<see cref="SdfWorldTables.Lighting"/>) from the layout the frame asks for and the trace words its static draws
    /// need, so the reservation stands before the bake fills the mesh region.</summary>
    /// <param name="frame">The frame, its baked draws dressed in.</param>
    /// <param name="demand">The residency's immutable display demand.</param>
    /// <param name="tables">The residency's tables.</param>
    /// <param name="tier">The indirect tier the views asked for: High measures the fine volume, Medium and Off the coarse
    /// one (Off applies none of its light, <see cref="SdfIndirectTier.Off"/>).</param>
    /// <param name="bakePending">Whether the mesh bake still owes opaque static meshes: a lighting-converged frame then builds no
    /// scene, and a frame whose bake has landed nothing builds none.</param>
    /// <returns>The parameters the views pass reads, disabled while the tables bind no table.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="tables"/> is
    /// <see langword="null"/>.</exception>
    public SdfMeshIrradianceParameters Stage(SdfFrame frame, SdfDisplayDemand demand, SdfWorldTables tables, SdfIndirectTier tier, bool bakePending) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: demand);
        ArgumentNullException.ThrowIfNull(argument: tables);

        // The writer is one delegate to a method of this instance, so a steady frame allocates nothing here.
        m_writeTables = tables;
        m_write ??= WriteToTables;
        // A table the probe service retired since the last preparation stops being bound before anything stages.
        tables.SettleMeshIrradiance();

        // The media the tables hold are the ones whose light the camera sample reads (SdfVolumeLight). The reservation
        // counts every medium the table could hold of the frame's, so one whose lane takes it in or out moves no layout.
        var media = tables.HeldVolumesOf(frame: frame);
        var (heldTier, heldLevels) = Reserve(frame: frame, origins: (demand.RenderedCount + Math.Min(val1: frame.Volumes.Count, val2: SdfWorldTables.MaxVolumes)), hold: tables.Lighting, tier: tier);
        // Before anything of the frame reads the volume: light made from an opening the frame's latch refuses is withdrawn.
        using (EnterStaging()) { SettleLight(latch: tables.SettledLatch); }
        m_openingTables = tables;
        SdfMeshIrradianceParameters parameters;
        // The sky the device last projected and copied back, read after the settle that judged its label.
        var skyReading = tables.SkyReading(owed: out var skyOwed);

        try {
            parameters = Stage(bakePending: bakePending, frame: frame, demand: demand, media: media, levels: heldLevels, lights: tables.Lights, tier: heldTier, write: m_write, sky: new SkyInput(Owed: skyOwed, Reading: skyReading));
        } finally {
            m_openingTables = null;
        }

        // The views read the volume only through a bound table, which none is while a relayout replaces the feedback.
        return (tables.BindsMeshIrradiance ? parameters : (parameters with { Enabled = false }));
    }

    // The residency attaches its probe service before it stages (EnsureTables, then Stage's reattach), so the slots a
    // volume publishes into tables lie in the service's feedback table, which a publication binds. A relayout leaves the
    // service no table until its next relight makes one, and publishes nothing meanwhile.
    private void WriteToTables(ReadOnlyMemory<uint> words) {
        var gpu = (GpuTrace ?? throw new InvalidOperationException(message: "The irradiance volume publishes into a residency's tables only through its probe service."));

        if (gpu.FeedbackBuffer is { } feedback) { m_writeTables!.PublishMeshIrradiance(feedback: feedback, moved: !m_publishStands); }
    }
    // A frame staging's entry into the gate: at once when it is free; otherwise the wait is counted (GateWaits) and timed
    // as the frame thread's lighting wait, so host.frames names a frame the volume's background work or another reader
    // held. Every hold the upkeep and the worker take is bounded (Upkeep), so the wait is too.
    private GateScope EnterStaging() {
        if (!m_gate.TryEnter()) {
            Counters.Count(kind: GateWaits);
            using (HostFrameWork.Measure(HostFrameWorkPart.LightingWait)) { m_gate.Enter(); }
        }
        return new GateScope(gate: m_gate);
    }
    // A hold of the volume's gate that EnterStaging took, released once.
    private readonly ref struct GateScope(Lock gate) {
        public void Dispose() => gate.Exit();
    }

    /// <summary>Advances the volume for a frame as <see cref="Stage(SdfFrame, SdfDisplayDemand, SdfWorldTables, SdfIndirectTier, bool)"/>
    /// does, writing the volume table through a delegate rather than a residency's tables. With no tables to hold the
    /// frame's bounded media, its camera sample reads the light about none of them.</summary>
    /// <param name="frame">The frame, its baked draws dressed in.</param>
    /// <param name="tier">The indirect tier the views asked for: High measures the fine volume, Medium and Off the coarse
    /// one (Off applies none of its light, <see cref="SdfIndirectTier.Off"/>).</param>
    /// <param name="bakePending">Whether the mesh bake still owes opaque static meshes.</param>
    /// <param name="write">Receives the volume's probe slots, <see cref="SdfMeshIrradianceProbe.ProbeWords"/> words each,
    /// every level's after the finer level's, whenever a frame publishes a change to them.</param>
    /// <param name="lights">The lights the volume traces and bounces: a residency's shaded lights
    /// (<see cref="SdfWorldTables.Lights"/>, the frame's and its screens' face lights), or <see langword="null"/> for the
    /// frame's own.</param>
    /// <param name="sky">The sky the probes' open rays carry where the sky is one of the frame's indirect sources: a map
    /// of the frame's sky (<see cref="SdfSkyReading.FromMap"/>), the same reading for as long as the sky is the same; or
    /// <see langword="null"/> for none. A residency's staging reads its tables' instead.</param>
    /// <returns>The parameters the views pass reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="write"/> is
    /// <see langword="null"/>.</exception>
    public SdfMeshIrradianceParameters Stage(SdfFrame frame, SdfIndirectTier tier, bool bakePending, Action<ReadOnlyMemory<uint>> write, SdfLights? lights = null, SdfSkyReading? sky = null) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: write);

        return Stage(bakePending: bakePending, frame: frame, demand: frame.CaptureDemandIfNeeded(height: 1, previous: m_demand),
            media: default, levels: frame.IndirectLevels, lights: lights, tier: tier, write: write, sky: new SkyInput(Owed: false, Reading: sky));
    }
    // The sky a staging lights the open rays by: the reading, null for none, and whether a newer one is owed
    // (SdfWorldTables.SkyReading).
    private readonly record struct SkyInput(SdfSkyReading? Reading, bool Owed);

    // Stages at the levels the residency's lighting reservation holds (Reserve), which may be fewer than the frame's views
    // read where the pool had no room for them; a direct caller reads the frame's own. The media are the indices of the
    // frame's bounded media whose centres the camera sample reads beside the views' cameras.
    private SdfMeshIrradianceParameters Stage(SdfFrame frame, SdfDisplayDemand demand, ReadOnlySpan<int> media, SdfIndirectTier tier, int levels, bool bakePending, Action<ReadOnlyMemory<uint>> write, SdfLights? lights, SkyInput sky) {

        RayQueries = frame.RayQueries;
        using (EnterStaging()) {
            if (m_gpuReattach) {
                // A replaced device stops its jobs first. Let their coordinator unwind before resetting its allocations.
                if ((m_worker is { IsCompleted: false }) || (m_gpuCameraSampleTask is { IsCompleted: false })) { return default; }
                m_gpuTrace = m_nextGpuTrace;
                m_gpuReattach = false;
                // The old device's camera sample is complete; a fault it left belonged to that device.
                m_gpuCameraSampleTask = null;
                m_gpuCameraSampleAnswer = null;
                m_gpuCameraSample = null;
                m_gpuCameraSampleAskedOf = null;
                // The new tables hold no table and the new service no feedback: nothing accepted for the old ones stands.
                EndPublication();
            }
            // With no observer, keep the windows and publication for the next reader.
            if (demand.Observers.IsEmpty) { return m_published; }
        }

        // A lighting-converged frame's own work (its scene, its windows' refill, the background trace's yield and the
        // drain) runs on the thread pool, and the frame waits for each through the wait door under one deadline counted
        // from the convergence's first wait. On the host loop's pump the door clips every wait to what the iteration's
        // allowance has left, so a frame whose work outlasts it returns at once, Settling, and its residency answers
        // waiting with Convergence while the loop holds the tick; the next frame resumes the same work. Elsewhere the
        // frame waits for its work up to the deadline.
        var converging = frame.ConvergesLighting;
        var deadline = (converging ? ConvergenceDeadline() : default);

        // A lighting-converged frame must trace its own scene, not whichever asynchronous build happened to land first.
        if (converging && !bakePending && !AwaitScene(deadline: deadline, frame: frame)) {
            return Converging(stage: SdfMeshConvergenceStage.Scene);
        }

        var layout = Layout.Of(tier: tier, bounces: frame.IndirectBounces, levels: levels, reach: MathF.Max(x: 1f, y: frame.FarDistance), window: frame.IndirectWindow);
        bool drain;
        bool skyOwed;

        // Its volume too: a replacement is prepared on the pool (TryReplaceVolume), which the frame waits for here.
        if (converging && !AwaitVolume(deadline: deadline, layout: layout)) {
            return Converging(stage: SdfMeshConvergenceStage.Refill);
        }

        using (EnterStaging()) {
            m_wrote = false;
            m_geometryWrote = false;
            m_bakeSettled = !bakePending;
            var (resizing, relaid, deferred) = VolumeChangeOf(layout: layout);

            if (deferred) { layout = (layout with { Finest = m_layout.Finest }); }
            if ((resizing || relaid) && !TryReplaceVolume(layout.TotalCount * SdfMeshIrradianceProbe.ProbeWords)) {
                return Converging(stage: converging ? SdfMeshConvergenceStage.Refill : SdfMeshConvergenceStage.None);
            }
            if (!resizing && !relaid) {
                m_volumeReplacementOwed = false;
                if (m_preparedVolume is not null && m_volumeBuild is null or { IsCompleted: true }) { m_volumeBuild = Task.Run(action: PrepareVolume); }
            }
            if (ScenePendingDue(bakePending: bakePending, frame: frame)) { _ = RefreshScene(bakePending: bakePending, frame: frame); }
            RefreshLighting(frame: frame, layout: layout, lights: (lights ?? frame.Lights), sky: sky);
            // A capture that started an era (StartEra) leaves words of the last one, which stage nothing more: the next
            // staging lays the era's own out (VolumeChangeOf), and until then the views read nothing.
            if (m_volume.Era != m_era) { return Converging(stage: converging ? SdfMeshConvergenceStage.Refill : SdfMeshConvergenceStage.None); }
            Grant(budget: frame.IndirectBudget);
            if (!m_owed && m_nextLightCheck != 0 && Time.GetTimestamp() >= m_nextLightCheck) { Owe(cause: "light-check"); }
            var sampleSlots = Math.Max(1, demand.RenderedCount);
            if (m_cameraSamples.Length != sampleSlots) {
                m_cameraSamples = new CameraSample?[sampleSlots];
                m_nextCameraSample = 0;
            }

            if (resizing) {
                // The words just installed hold no key (TryReplaceVolume), so nothing a cache held is published: each
                // level starts empty, and one the layout measures asks for the room its window takes, so its first
                // table stands before the first batch lands in it.
                foreach (var level in m_levels) {
                    level.Cache.Clear();
                    _ = level.Cache.Request(count: layout.CountOf(level: level.Index));
                }
            }
            var reachChanged = layout.Reach != m_layout.Reach;
            if (resizing || reachChanged) { AdvanceGeometry(); }

            // A level the views come to read is refilled and listed as a moved window is: its slots may hold another
            // cell's probe, or none.
            var moved = resizing || relaid;
            var guardChanged = moved || reachChanged;
            var camerasChanged = demand.CameraRevision != m_demand.CameraRevision;
            var readersMoved = !guardChanged && camerasChanged && !CoversReaders(layout, demand);
            var placeWindows = guardChanged || camerasChanged || demand.PrimaryIndex != m_demand.PrimaryIndex ||
                frame.IndirectWindow.LookAhead != m_lookAhead;
            var followed = readersMoved;
            m_lookAhead = frame.IndirectWindow.LookAhead;
            m_demand = demand;
            m_layout = layout;
            if (resizing || relaid) { m_layoutGeneration++; }
            // A drain lights every probe of the windows, in an order the windows alone set (CompareDrainOrder), so while
            // its key stands a converging frame whose readers alone moved owes nothing: another drain would make the
            // same light, a whole volume's relight for each tick a riding camera moves. The guard still follows the
            // readers, so the next frame is measured against where they now are.
            if (readersMoved && converging && !m_owed && (m_drained == DrainKey())) {
                m_readerDemand = demand;
                readersMoved = false;
                followed = false;
            }

            if (guardChanged || readersMoved) {
                m_readerDemand = demand;
                m_readersFilled = false;
                m_traceOwed = true;
                if (!m_owed) { Owe(cause: (guardChanged ? "guard" : "readers")); }
            }

            foreach (var level in m_levels) {
                if (!placeWindows) { break; }
                var low = WindowLow(current: level.Low, layout: layout, level: level.Index, resizing: resizing);

                if (resizing || (low != level.Low)) {
                    // A window laid out again (a resize, a respacing, the first layout) has moved with no camera: it owes
                    // its geometry once, which ends given time, so it is no window motion (MovingWindows).
                    followed |= !guardChanged && camerasChanged;
                    level.Low = low;
                    moved = true;

                    var (residentLow, residentHigh) = Resident(dims: layout.DimsOf(level: level.Index), low: low);

                    // The window publishes at once; the cache forgets the probes outside the box on its upkeep (OweUpkeep
                    // below starts it), a bounded run of slots a hold, never in this staging.
                    level.Cache.AskRetain(high: residentHigh, low: residentLow);
                }
            }
            if ((moved || readersMoved) && !resizing && !reachChanged) { NoteGeometryEvent(); }
            if (moved) {
                m_windowValid = true;
                m_readersFilled = false;
                Owe(cause: "windows");
                m_traceOwed = true;
                OweRefill();
            }
            if (followed) { NoteWindowsMoved(); }
            // A retention asked or a cache cleared above runs on the caches' upkeep.
            OweUpkeep();
            // A drain waits for the sky it relights under: one started while the sky's map is owed would only be drained
            // again once it lands.
            skyOwed = m_skyReadingOwed;
            drain = (converging && !skyOwed && (m_scene is not null) && (m_lighting is not null) && (m_owed || (m_drained != DrainKey())));
        }

        // A lighting-converged frame renders the window refilled, then traced and relit to the end, so its indirect light
        // and its views' exposure meters never depend on how far asynchronous work had got by the time the frame was
        // asked for, nor on the bounce earlier frames left in the cache. Every wait runs outside the gate, which the work
        // waited for takes to land.
        var stage = SdfMeshConvergenceStage.None;

        if (converging && !AwaitRefill(deadline: deadline)) { stage = SdfMeshConvergenceStage.Refill; }
        if (converging && skyOwed && (stage == SdfMeshConvergenceStage.None)) { stage = SdfMeshConvergenceStage.SkyReading; }
        if (drain && (stage == SdfMeshConvergenceStage.None) && !AwaitYield(deadline: deadline)) { stage = SdfMeshConvergenceStage.Yield; }

        Task? draining = null;

        using (EnterStaging()) {
            if (m_worker is { IsFaulted: true } faulted) {
                m_worker = null;
                ContainFault(part: "trace", exception: faulted.Exception!);
            }
            if (m_gpuCameraSampleTask is { IsFaulted: true } cameraSampleFault) {
                m_gpuCameraSampleTask = null;
                m_gpuCameraSampleAnswer = null;
                m_gpuCameraSampleAskedOf = null;
                ContainFault(part: "camera-sample", exception: cameraSampleFault.Exception!);
            }
            Rebuild();
            // A converging frame still waiting for its refill or the yield starts no worker: the drain takes over the
            // background trace's work, and starts only from the windows it renders.
            if (!converging || (stage == SdfMeshConvergenceStage.None)) {
                if (drain && !m_draining) { m_yield = true; }
                // Once arrived and owed nothing else, the worker fills the young correction histories at the background share.
                // A lighting-converged frame's light is its drain's alone, histories included: a fill's acceptance would end
                // the drain's key (AcceptRows), and the next converging frame would drain again from no history.
                var fill = (!converging && !m_owed && !drain && m_historyOwed && !m_arriving);

                if ((m_owed || drain || fill) && (m_scene is not null) && (m_lighting is not null) && (m_worker is null or { IsCompleted: true }) && (Granted || drain) && !RecoveringFromFault && !m_sceneUnplaced) {
                    m_yield = false;
                    m_draining = drain;
                    m_filling = fill;
                    if (drain) { (m_drainPass, m_drainDone, m_drainTotal) = (0, 0, 0); }
                    m_worker = StartWorker(drain: drain);
                }
                if (drain && m_draining) { draining = m_worker; }
            }
        }
        if ((draining is not null) && !AwaitWorker(deadline: deadline, reason: in DrainWait, worker: draining)) { stage = SdfMeshConvergenceStage.Drain; }
        using (EnterStaging()) {
            // A drain that stopped for a change of what it drew from leaves the frame's drain owed, which the next
            // frame starts afresh.
            if (drain && (stage == SdfMeshConvergenceStage.None) && (m_owed || (m_drained != DrainKey()))) { stage = SdfMeshConvergenceStage.Drain; }
            Publish(layout: layout, write: write);
            SettleGeometry();
            ReportBehind();
            // An arrival ends at the volume's first convergence: from then on its light only trails the lighting.
            if (m_arriving && ConvergedTerms) { m_arriving = false; }
            Volatile.Write(location: ref m_owesFirstLight, value: OwesFirstLightOf(layout: layout, seen: (demand.RenderedCount > 0 && frame.DisplayShare > 0f && tier != SdfIndirectTier.Off)));
        }
        ScheduleGpuCameraSamples(frame: frame, demand: demand, media: media);
        // A frame that does not converge lighting ends any convergence one left behind.
        return Converging(stage: stage);
    }

    // Contains a fault of the volume's background work (its trace worker or camera sample): the work it was doing ends,
    // the fault is reported by name and counted (Faults), and the volume rebuilds what the device holds of it once
    // nothing of its work still runs (Rebuild), after FaultRetry, rather than failing the frame that finds it and with it
    // the host. Under the gate.
    private void ContainFault(string part, Exception exception) {
        Counters.Count(kind: Faults);
        m_fault = part;
        m_faultAt = Time.GetTimestamp();
        m_rebuildOwed = true;
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] {part} failed; the volume's work stops and rebuilds in {FaultRetry.TotalSeconds:0} s: {exception.GetBaseException()}"));
    }
    // Ends the publication once a contained fault left a rebuild owed and neither the worker nor a camera sample still
    // runs, as a new probe service's attach does: the fault may have stopped the worker between what it accepted and what
    // it published, so the next staging lays the volume out again and the listing measures from nothing. Under the gate.
    private void Rebuild() {
        if (!m_rebuildOwed || (m_worker is { IsCompleted: false }) || (m_gpuCameraSampleTask is { IsCompleted: false })) { return; }
        m_rebuildOwed = false;
        EndPublication();
    }
    // Whether a contained fault still holds the worker back: its rebuild is owed or FaultRetry has not passed since it.
    private bool RecoveringFromFault => (m_rebuildOwed || ((m_faultAt != 0L) && (Time.GetElapsedTime(startingTimestamp: m_faultAt) < FaultRetry)));
    // The wall time a contained fault holds the worker back, so a fault that recurs on every listing reports once a retry.
    private static readonly TimeSpan FaultRetry = TimeSpan.FromSeconds(value: 4d);
    // The part whose fault was last contained, when, and whether the rebuild it owes is still to run. Under the gate.
    private string? m_fault;
    private long m_faultAt;
    private bool m_rebuildOwed;

    // The one door a publication ends through, and the one writer of m_publication. Under the gate, from any thread.
    //
    // Invariant: nothing the volume accepted under a publication outlives it. Everything a publication's acceptance
    // wrote is the publication's own, so it goes with the serial, without this door clearing any of it in place:
    // - the slot keys lie in words made for one publication (VolumeWords.Publication). Words of another do not stand
    //   (WindowsStand), so the next staging lays the volume out in fresh words, and nothing is accepted into words that do
    //   not stand (PublicationStands);
    // - a device volume's probe caches are cleared by the staging that installs those words, in the same hold (Stage).
    //   A volume traced on the host that only comes to measure another finest level keeps its caches: their entries hold
    //   their own hits, and the refill writes them into the new words;
    // - the hit slots and their owners are the worker's, kept for the publication it listed under (FitGpuHits);
    // - the device's table is made for one publication (SdfMeshProbeGpuWork.HoldsFeedbackOf), and every job asked under
    //   one that ended is cancelled as it is taken.
    // The views read no level until the next publication has shown them a generation (Publish).
    private void EndPublication() {
        m_publication++;
        m_generation = 0L;
        m_shown = 0L;
        ForgetPublicationDebt();
        m_tracesPublishing = 0;
        m_tracedLanded = false;
        m_landedMoved = false;
        m_drained = default;
        foreach (var level in m_levels) { level.Published = default; level.Changed.Clear(); }
        m_published = default;
        Owe(cause: "publication");
        m_traceOwed = true;
    }
    // Ends the publication a publish step that could not run was accepted under (SdfMeshProbeGpuWork.Lose): the volume
    // accepted a generation the device will never show, so nothing accepted under the publication may stand. Nothing where
    // the publication has already ended. Called on the recording thread, under the probe service's gate.
    internal void LosePublication(int publication) {
        lock (m_gate) {
            if (m_disposed || (publication != m_publication)) { return; }
            Counters.Count(kind: PublicationsLost);
            EndPublication();
        }
    }
    // Records that the device ran a publish step: it shows the step's generation, and the views are owed what the step
    // changed (each level's changed slots, and with a retrace of a held cell a step of the geometry serial), which the
    // next staging publishes to the tables (Publish). Nothing for a step of a publication since ended. Called on the
    // recording thread as the step completes, before the worker that waits on it goes on.
    internal void NotePublished(SdfMeshProbePublishStep step) {
        lock (m_gate) {
            if (m_disposed || (step.Publication != m_publication)) { return; }
            // Steps run on the device in order, and two in flight may be answered out of it: the later one's answer
            // already proves the earlier ran.
            ShowGeneration(step.Generation);
            for (var row = 0; (row < step.Count); row++) {
                var slot = step.Destinations[row];

                if (slot < 0) { continue; }

                var level = (SdfMeshIrradianceProbe.Levels - 1);

                while ((level > 0) && (slot < step.LevelFirst[level])) { level--; }
                _ = m_levels[level].Changed.Add(index: slot);
            }
            m_landedMoved |= step.Moved;
            m_geometryOwed |= step.Retraced;
            if (step.Traced) {
                m_tracedLanded = true;
                m_tracesPublishing--;
            }
        }
        // Nothing reads a completed step again: it goes back for a later batch (StepOf).
        m_steps.Return(item: step);
    }
    private Task? m_volumeBuild;
    private VolumeWords? m_preparedVolume;
    private int m_requestedVolumeWords;
    private bool m_volumeReplacementOwed;
    private long m_volumeRefusedAt;
    // Under the gate. Allocation and zero fill run on the pool; staging exchanges only a complete buffer. Until then
    // Converging returns the installed parameters, so the old table remains drawable. Only one build may run.
    private bool TryReplaceVolume(int words) {
        m_requestedVolumeWords = words;
        m_volumeReplacementOwed = true;
        if (m_preparedVolume is { } ready && Fits(volume: ready, words: words)) {
            m_preparedVolume = null;
            RetireVolume(next: ready);
            m_volumeReplacementOwed = false;
            return true;
        }
        if (m_volumeRefusedAt != 0 && Time.GetElapsedTime(m_volumeRefusedAt) < SdfGpuWork.DeferralRetry) { return false; }
        if (m_volumeBuild is null or { IsCompleted: true }) { m_volumeBuild = Task.Run(action: PrepareVolume); }
        return false;
    }
    // Under the gate: whether words prepared for a volume serve as its `words` words now: of that length, where the trace
    // runs (host or device), and made for the current era (StartEra).
    private bool Fits(VolumeWords volume, int words) => ((volume.Length == words) && (volume.Device == (GpuTrace is not null)) && (volume.Era == m_era));
    // Under the gate: how a frame laid out as `layout` changes the volume. Another finest level count, windows not yet
    // standing (unlaid, or over words of an earlier era, WindowsStand) or the trace moving between host and device lay it
    // out again (Resizing), since only the measured levels hold slots; another finest level relays it (Relaid), and the
    // levels both layouts measure keep their caches, which the refill writes into their new slots. A trace or a camera sample in flight reads the slots of the layout it was
    // listed under, so a relayout waits until they land (Deferred: the frame keeps the standing finest level).
    private (bool Resizing, bool Relaid, bool Deferred) VolumeChangeOf(Layout layout) {
        // On the device another finest level is a resize: its probes' hits and records lie in the device's tables, which
        // are the publication's, so nothing of them is carried into the new words.
        var device = (GpuTrace is not null);
        var resizing = (!WindowsStand || (layout.Levels != m_layout.Levels) || (m_volume.Device != device) || (device && (layout.Finest != m_layout.Finest)));
        var relaid = (!resizing && (layout.Finest != m_layout.Finest));
        var deferred = (relaid && ((m_worker is { IsCompleted: false }) || (m_gpuCameraSampleTask is { IsCompleted: false })));

        return (resizing, (relaid && !deferred), deferred);
    }
    // Whether the volume a lighting-converged frame lays out stands or is prepared, waiting for its preparation on the
    // pool (TryReplaceVolume) as the frame waits for its scene; the staging that follows installs it. False past the
    // deadline, or while the account refuses the words and the retry has not come round, so the frame answers waiting
    // until they land.
    private bool AwaitVolume(Layout layout, WaitDeadline deadline) {
        var words = (layout.TotalCount * SdfMeshIrradianceProbe.ProbeWords);

        while (true) {
            Task build;

            using (EnterStaging()) {
                var (resizing, relaid, _) = VolumeChangeOf(layout: layout);

                if ((!resizing && !relaid) || ((m_preparedVolume is { } ready) && Fits(volume: ready, words: words))) { return true; }
                // No prepared volume matches, so this only starts its preparation, or leaves a refused one to its retry.
                _ = TryReplaceVolume(words: words);
                if (m_volumeBuild is not { IsCompleted: false } running) { return false; }
                build = running;
            }
            if (HostWaits.Wait(deadline: deadline, reason: in VolumeWait, task: build) == WaitOutcome.DeadlinePassed) { return false; }
        }
    }
    private void PrepareVolume() {
        int words;
        bool device;
        int era;
        bool needed;
        VolumeWords? discarded;
        lock (m_gate) {
            if (m_disposed) { return; }
            words = m_requestedVolumeWords;
            device = GpuTrace is not null;
            era = m_era;
            needed = m_volumeReplacementOwed;
            discarded = m_preparedVolume;
            m_preparedVolume = null;
        }
        discarded?.Reclaim();
        if (!needed) { return; }
        VolumeWords next;
        try { next = new VolumeWords(allocator: m_allocator, owner: m_volumeOwner, words: words, device: device, era: era); }
        catch (HostMemoryRefusedException) { lock (m_gate) { m_volumeRefusedAt = Time.GetTimestamp(); } return; }
        lock (m_gate) {
            m_volumeRefusedAt = 0;
            if (!m_disposed && m_volumeReplacementOwed && (words == m_requestedVolumeWords) && Fits(volume: next, words: words)) {
                m_preparedVolume = next;
                return;
            }
        }
        next.Reclaim();
    }
    // Under the gate: ends the publication and installs the next one's words, which hold no key and are the new
    // publication's alone, retiring the replaced ones to the reader epochs, so a reader that took them under a hold keeps
    // reading them until it ends.
    private void RetireVolume(VolumeWords next) {
        var old = m_volume;

        EndPublication();
        next.Publication = m_publication;
        m_volume = next;
        if (!ReferenceEquals(objA: old, objB: VolumeWords.None)) { m_blocks.Retire(item: old); }
    }
    // Starts the trace worker: the drain of a lighting-converged frame, or the budgeted background work. Apart from
    // Stage, whose every call would otherwise allocate the closure over `drain`.
    private Task StartWorker(bool drain) => Task.Run(action: () => {
        try { if (drain) { Drain(); } else { Work(); } } catch (OperationCanceledException) when ((GpuTrace is not null)) { m_listed = false; }
    });

    private static readonly WaitReason SceneWait = new(Subsystem: SourceName, WaitsFor: "a converging frame's trace scene");
    private static readonly WaitReason VolumeWait = new(Subsystem: SourceName, WaitsFor: "a converging frame's volume");
    private static readonly WaitReason RefillWait = new(Subsystem: SourceName, WaitsFor: "a converging frame's window refill");
    private static readonly WaitReason YieldWait = new(Subsystem: SourceName, WaitsFor: "the background trace yielding to a converging frame");
    private static readonly WaitReason DrainWait = new(Subsystem: SourceName, WaitsFor: "a converging frame's drain");
    // How long a lighting-converged frame's waits may take in all, counted from its convergence's first wait and never
    // restarted by a later frame: off the pump, the longest a caller blocks for one convergence. Its expiry gives up
    // nothing: a frame past it answers waiting at once until its work lands, and a debug world's whole convergence on
    // the pump can outlast it. Presentation only.
    private static readonly TimeSpan ConvergenceStall = TimeSpan.FromMinutes(value: 2d);

    // The convergence's first wait as a Stopwatch timestamp, zero while none stands, the frame thread's; and where it
    // stands, as Convergence reports it, under the gate.
    private long m_convergingSince;
    private SdfMeshConvergenceStage m_convergence;
    // The drain's progress: its pass, the probes the pass has landed and the probes a pass takes. The drain's, under the gate.
    private int m_drainPass;
    private int m_drainDone;
    private int m_drainTotal;
    // Whether the latest worker started is a drain, so a frame that asks for one does not ask the drain to yield.
    private bool m_draining;

    /// <summary>Gets where the latest lighting-converged frame's own work stands: the part its held frame still waits
    /// for and the drain's progress; <see cref="SdfMeshConvergenceStage.None"/> once it has landed, and for a frame
    /// that does not converge lighting. Safe to read from any thread.</summary>
    public SdfMeshConvergence Convergence {
        get {
            lock (m_gate) {
                return ((m_convergence == SdfMeshConvergenceStage.Drain)
                    ? new SdfMeshConvergence(Done: m_drainDone, Pass: m_drainPass, Stage: m_convergence, Total: m_drainTotal)
                    : new SdfMeshConvergence(Done: 0, Pass: 0, Stage: m_convergence, Total: 0));
            }
        }
    }

    // The deadline of the standing convergence's waits, starting one when none stands.
    private WaitDeadline ConvergenceDeadline() {
        if (m_convergingSince == 0L) { m_convergingSince = Stopwatch.GetTimestamp(); }
        return WaitDeadline.At(timestamp: m_convergingSince.AddSaturating(right: WaitDeadline.TicksOf(budget: ConvergenceStall)));
    }
    // Records where a converging frame's work stands, ending the convergence once it has landed, and returns the
    // published parameters.
    private SdfMeshIrradianceParameters Converging(SdfMeshConvergenceStage stage) {
        using (EnterStaging()) { m_convergence = stage; }
        if (stage == SdfMeshConvergenceStage.None) { m_convergingSince = 0L; }
        return m_published;
    }
    // Whether this frame's static draws are the installed scene, waiting for a build in flight. A build already in flight
    // may belong to an older frame, so the frame resolves again after it lands until its own draws are installed; a build
    // that faulted fails the frame as it resolves (RefreshScene).
    private bool AwaitScene(SdfFrame frame, WaitDeadline deadline) {
        while (true) {
            Task? build;

            lock (m_gate) {
                if (m_disposed) { return true; }
                build = RefreshScene(frame: frame);
                // A converging frame traces the scene its draws name, so a mesh its scene left out while it lands holds the
                // frame until it stands and the scene that holds it is built; a mesh the region refuses holds nothing.
                if (build is null) { return (!WaitingForMemory(m_sceneRefusedAt) && !OmittedStands(landing: true)); }
            }
            if (HostWaits.Wait(deadline: deadline, reason: in SceneWait, task: build) == WaitOutcome.DeadlinePassed) { return false; }
        }
    }
    // Whether the windows' refill has landed, waiting for the one in flight. A refill that faulted leaves its refill
    // owed, so Settling holds the frame and every converging frame fails with it here.
    private bool AwaitRefill(WaitDeadline deadline) {
        Task? refill;

        lock (m_gate) { refill = (m_refillOwed ? m_refill : null); }
        if (refill is null) { return true; }
        if (HostWaits.Wait(deadline: deadline, reason: in RefillWait, task: refill) == WaitOutcome.DeadlinePassed) { return false; }
        if (refill.IsFaulted) { throw new InvalidOperationException(message: "The irradiance volume's window refill failed.", innerException: refill.Exception); }
        return true;
    }
    // Whether no background trace runs, asking the one in flight to return at its next batch and waiting for it, so the
    // drain takes over whatever budgeted work it had left. A faulted worker is reported as any frame reports it.
    private bool AwaitYield(WaitDeadline deadline) {
        Task? worker;

        lock (m_gate) {
            if (m_draining || (m_worker is not { IsCompleted: false } running)) { return true; }
            m_yield = true;
            worker = running;
        }
        return AwaitWorker(deadline: deadline, reason: in YieldWait, worker: worker);
    }
    // Whether a worker has finished, waiting for a CPU trace's. A GPU trace's jobs advance only as the frame pumps its
    // residency's GPU work, after this staging, so the frame never waits for that worker: it reads whether it finished.
    private bool AwaitWorker(Task worker, in WaitReason reason, WaitDeadline deadline) =>
        ((GpuTrace is null) ? (HostWaits.Wait(deadline: deadline, reason: in reason, task: worker) == WaitOutcome.Completed) : worker.IsCompleted);
    // What a drain's light is a function of: the geometry, the lighting, the windows and the layout.
    private (int Geometry, int Lighting, int Windows, Layout Layout) DrainKey() => (m_geometry, m_lightingVersion, m_windowVersion, m_layout);

    // Whether the worker may do any work this frame: an unbounded part of the budget, or a whole probe's credit left in
    // either part.
    private bool Granted => (m_arriving || (m_budget.RelightPerFrame <= 0) || (m_budget.TracePerFrame <= 0) || (m_relightCredits >= 1.0) || (m_traceCredits >= 1.0));

    /// <summary>The frames of a part's grant the worker may hold unspent: a quarter second at 60 Hz, so a worker that
    /// falls behind banks no burst past it.</summary>
    public const int MostBankedFrames = 15;

    // Grants the budget once for each frame the volume stages: each bounded part gains its count a frame and holds at most
    // MostBankedFrames of it. The grant is the frame's, never the wall time's, so a frame that runs long owes no more
    // probe work than a short one and a slow device does less work a second, which is the direction that lets it catch
    // up. Presentation only: the drain of a lighting-converged frame ignores the budget, so its light never depends on
    // the frame count.
    private void Grant(SdfIndirectBudget budget) {
        budget.Validate();
        if (budget.Age != m_budget.Age && m_scene is not null) { Owe(cause: "age-budget"); }
        m_budget = budget;

        if (budget.RelightPerFrame > 0) { m_relightCredits = Banked(credits: m_relightCredits, perFrame: budget.RelightPerFrame); }
        if (budget.TracePerFrame > 0) { m_traceCredits = Banked(credits: m_traceCredits, perFrame: budget.TracePerFrame); }
    }
    // A part's credits after one frame's grant: at most MostBankedFrames of it, and never less than a whole probe's worth of
    // room, so a count that leaves a fraction of a probe still reaches one.
    private static double Banked(double credits, int perFrame) =>
        Math.Min(val1: (credits + perFrame), val2: Math.Max(val1: 1.0, val2: (((double)perFrame) * MostBankedFrames)));
    // Charges the trace bank for the check entries a relight batch's device selection turned into traces: the one price
    // a listing could not know (ClassifyHits). A trace's price includes the relight that makes its record. The bank may go
    // into debt by at most one batch, which later grants repay before the trace segment runs again. The bank is the
    // publication's the selection was asked under: one hold tests that it stands and debits, so a selection whose
    // publication ended stops its batch and takes nothing from the next one's grant.
    private void ChargeTraces(int traces, int publication, int era) {
        lock (m_gate) {
            if (!PublicationStands(publication: publication, era: era)) { throw new OperationCanceledException(); }
            if (m_arriving || (m_budget.TracePerFrame <= 0)) { return; }
            m_traceCredits = Math.Max(val1: (m_traceCredits - traces), val2: -DrainBatchProbes);
        }
    }
    // Owes the worker work; the clock the done line reports starts when the volume leaves its settled state, and `cause`
    // names what took it out of that state, which the done line reports (owed-by): the first cause since it settled.
    private void Owe(string cause) {
        m_nextLightCheck = 0;
        m_sweepsSince = 0;
        m_unconvergedReported = false;
        if (!m_owed) {
            m_owedBy = cause;
            m_clock.Restart();
            m_traced = 0;
            m_relit = 0;
            m_rays = 0;
        }
        m_owed = true;
        m_reported = false;
    }
    // A new geometry: the probes it may change trace again, each keeping its previous measurement for views until its
    // trace lands. `changed` holds the hierarchy of the world boxes of the static draws the new scene added or removed;
    // null changes every probe (a layout or reach change, or a draw with no box).
    private void AdvanceGeometry(ChangeTree? changed = null) {
        m_geometry++;
        NoteGeometryEvent();
        m_readersFilled = false;
        m_changes.Add(item: (m_geometry, changed));
        if (m_changes.Count > MaxChanges) { m_changes.RemoveAt(index: 0); }
        m_changesSnapshot = null;
        Owe(cause: "geometry");
        m_traceOwed = true;
    }
    // The hierarchy over the world boxes of the static draws one static draw list holds and the other does not, counted
    // as multisets of their mesh, transform and material (ChangeTree); null when one of them has no box. The build's
    // alone: it counts in workspace kept across builds.
    private ChangeTree? ChangedBoxes(ReadOnlySpan<SdfMeshDraw> before, ReadOnlySpan<SdfMeshDraw> after) {
        var counts = m_changeCounts;
        var changed = m_changeBoxes;

        try {
            foreach (ref readonly var draw in before) {
                if (!HasComparableTransform(in draw)) { return null; }
                ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary: counts, key: (draw.Mesh, draw.FixedPlacement, draw.Material), exists: out _);

                count++;
            }
            foreach (ref readonly var draw in after) {
                if (!HasComparableTransform(in draw)) { return null; }
                ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(dictionary: counts, key: (draw.Mesh, draw.FixedPlacement, draw.Material));

                if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(source: ref count) && (count > 0)) {
                    count--;
                    continue;
                }
                if (!TryBox(box: out var box, draw: in draw)) { return null; }
                changed.Add(item: box);
            }
            foreach (ref readonly var draw in before) {
                ref var count = ref CollectionsMarshal.GetValueRefOrNullRef(dictionary: counts, key: (draw.Mesh, draw.FixedPlacement, draw.Material));

                if (count <= 0) { continue; }
                count--;
                if (!TryBox(box: out var box, draw: in draw)) { return null; }
                changed.Add(item: box);
            }
            return ChangeTree.Of(boxes: changed);
        } finally {
            counts.Clear();
            changed.Clear();
        }
    }
    // Matrix4x4.Equals groups NaN entries. Invalid transforms cannot certify unchanged geometry.
    private static bool HasComparableTransform(in SdfMeshDraw draw) {
        var transform = draw.FixedPlacement;
        return transform == draw.FixedPlacement;
    }

    private static bool TryBox(in SdfMeshDraw draw, out Box box) {
        if (!SdfMeshBox.TryOfFixed(box: out var oriented, draw: in draw)) {
            box = default;
            return false;
        }

        var extent = oriented.AxisHalf;

        box = new Box(High: ((oriented.Center + extent) + new Vector3(value: SdfMeshIrradianceProbe.BoxMargin)), Low: ((oriented.Center - extent) - new Vector3(value: SdfMeshIrradianceProbe.BoxMargin)));
        return true;
    }
    // Publish completed slots together. Full cell coordinates reject old owners as soon as a window moves.
    // A level is first published once the device has shown a slot of it changed (NotePublished), so after a publication
    // ends nothing publishes until a publish step of the next one has run on the device.
    // A level the frame's views do not read (Layout.Measures) is withdrawn: its slots stay, and the views stop reading it.
    private void Publish(Layout layout, Action<ReadOnlyMemory<uint>> write) {
        var copied = false;

        foreach (var level in m_levels) {
            if (!layout.Measures(level: level.Index)) {
                level.Changed.Clear();
                if (level.Published.Present) {
                    level.Published = default;
                    m_wrote = true;
                }
                continue;
            }

            var window = layout.WindowOf(level: level.Index, low: level.Low);

            if ((level.Changed.Count == 0) && (!level.Published.Present || (level.Published == window))) { continue; }
            m_geometryWrote |= (m_tracedLanded || (level.Published != window));
            copied |= (level.Changed.Count > 0);
            level.Changed.Clear();
            level.Published = window;
            m_wrote = true;
        }
        // A publication held back (m_publishStands) leaves the corrected light it carried unshown by a view that stands; the
        // first publication after the worker has gone idle carries the final one, which moves the revision once.
        var flush = (m_publishHeld && (m_worker is null or { IsCompleted: true }));

        if (copied || flush) {
            if (copied) { m_tracedLanded = false; }
            m_publishStands = (copied && !m_landedMoved && !flush);
            m_publishHeld = m_publishStands;
            m_landedMoved = false;
            write(obj: GpuTrace is null ? m_volume.Memory[..(layout.TotalCount * SdfMeshIrradianceProbe.ProbeWords)] : ReadOnlyMemory<uint>.Empty);
        }

        var enabled = false;

        foreach (var level in m_levels) { enabled |= level.Published.Present; }

        var published = new SdfMeshIrradianceParameters(Enabled: enabled, Far: PublishedOf(layout: layout, level: 2), Finest: PublishedOf(layout: layout, level: 0),
            Middle: PublishedOf(layout: layout, level: 1), Geometry: m_geometrySerial, Windows: m_windowSerial);

        // A resized, respaced or withdrawn window lays every slot out again, and a copied retrace changes a held probe:
        // either steps the geometry serial with the publication that shows it. A window that only moved steps the window
        // serial alone: the slots of the cells it kept still hold them.
        var relaid = false;
        var moved = false;

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var now = published.Window(level: level);
            var before = m_published.Window(level: level);

            relaid |= ((now.Spacing != before.Spacing) || (now.Dims != before.Dims) || (now.Present != before.Present));
            moved |= (now.Low != before.Low);
        }
        relaid |= (published.Enabled != m_published.Enabled);
        if (relaid || (copied && m_geometryOwed)) {
            m_geometryOwed = (m_geometryOwed && !copied);
            m_geometrySerial = NextGeometrySerial();
        }
        if (moved) { m_windowSerial++; }
        m_published = published with { Geometry = m_geometrySerial, Windows = m_windowSerial, Floor = m_floor };
    }
    // A geometry serial no publication of any volume has held, never zero.
    private static uint NextGeometrySerial() {
        uint serial;

        do {
            serial = Interlocked.Increment(location: ref GeometrySerials);
        } while (serial == 0u);
        return serial;
    }
    // Where a level's window centres: the anchoring view's camera, the finest window led along its level gaze by the
    // world's look-ahead (SdfIndirectWindow.LookAhead), none by default, so the finest probes cover what the view looks
    // across; a view looking straight up or down keeps its camera. A coarser level centres on the camera: its window
    // already reaches past the finest one's on every side. The frame thread's, as Stage is.
    private float m_lookAhead;
    private Vector3 WindowAnchor(Layout layout, int level) {
        var camera = m_demand.Observers[m_demand.PrimaryIndex].Camera;

        if ((level != 0) || (m_lookAhead <= 0f)) { return camera.Position; }

        var ahead = new Vector3(x: camera.Forward.X, y: 0f, z: camera.Forward.Z);
        var length = ahead.Length();

        if (!(length > 1e-3f) || !float.IsFinite(f: length)) { return camera.Position; }

        var extent = (layout.SpacingOf(level: level) * new Vector3(x: layout.DimsOf(level: level).X, y: 0f, z: layout.DimsOf(level: level).Z));

        return (camera.Position + ((ahead / length) * (m_lookAhead * MathF.Min(x: extent.X, y: extent.Z))));
    }
    /// <summary>Whether a displayed view still lacks a published cell at its camera during refill. The probe service
    /// takes the budget's owed allowance until the camera cells arrive, then refines under the regular display share.</summary>
    public bool OwesFirstLight => Volatile.Read(location: ref m_owesFirstLight);

    private bool m_owesFirstLight;
    // Whether the volume is arriving: its first scene installed (Install) and it has not converged since (Stage). A seen
    // arrival owes its views their whole first light, not only the cells at their cameras: until it converges every
    // probe it shows lacks its bounce, which is work a shown view displays missing, so it takes the GPU the frame leaves
    // idle (SdfGpuWorkBudget's owed allowance) rather than the background share. Under the gate.
    private bool m_arriving;

    // A view outside all three windows uses its camera sample. No available trace could fill that cell for it.
    private bool OwesFirstLightOf(Layout layout, bool seen) {
        if (!seen || m_scene is null) { return false; }
        if (m_arriving) { return true; }
        if (!Unwritten) { return false; }
        foreach (var observer in m_demand.Observers.AsSpan()[..m_demand.RenderedCount]) {
            var missing = false;
            for (var level = layout.Finest; level < m_levels.Length; level++) {
                var cell = SdfMeshLattice.CellOf(cell: layout.SpacingOf(level), point: observer.Camera.Position);
                if (!InWindow(level, cell)) { continue; }
                if (m_levels[level].Published.Present && Holds(level, cell)) { missing = false; break; }
                missing = true;
            }
            if (missing) { return true; }
        }
        return false;
    }
    // A level's published window; one not yet published carries its probe counts at zero spacing, so the views pass skips
    // it yet places the coarser levels' slots after its own.
    private SdfMeshIrradianceWindow PublishedOf(Layout layout, int level) => (m_levels[level].Published.Present
        ? m_levels[level].Published
        : new SdfMeshIrradianceWindow(Dims: layout.StoredDimsOf(level: level), Low: default, Spacing: Vector3.Zero));
    // The first cell of a level's window. It centres on the box of observer cells, with the primary observer taken
    // at its anchor (WindowAnchor). When the box and the primary camera cannot both fit, the level follows the primary
    // and a coarser level can cover the other observers. The primary camera itself is always kept
    // in the middle, an eighth of the window short of each face: the window keeps its place only while every point it
    // keeps (the first camera, its anchor and the views that fit) stands in the current middle, and a recentred window
    // is shifted, where the centre leaves one out, until all stand in its middle. So a camera that moves back and forth
    // across a cell (a body falling through a floor painting and out of the ceiling's), or turns, keeps one window as
    // long as its anchor stays in the middle (a turn in place never moves the camera), and a camera walking backward
    // recentres before it nears the back face. The anchor and the camera always fit together: the anchor stands a
    // quarter of the horizontal extent ahead, inside the middle's three quarters.
    private (int X, int Y, int Z) WindowLow(int level, Layout layout, (int X, int Y, int Z) current, bool resizing) {
        var spacing = layout.SpacingOf(level: level);
        var dims = layout.DimsOf(level: level);
        var anchor = SdfMeshLattice.CellOf(cell: spacing, point: WindowAnchor(layout: layout, level: level));
        var observers = m_demand.Observers;
        var primary = m_demand.PrimaryIndex;
        var camera = SdfMeshLattice.CellOf(cell: spacing, point: observers[primary].Camera.Position);
        // The box the window centres on, and the box it keeps in its middle: the same with the first camera.
        var low = anchor;
        var high = anchor;
        var keptLow = Min(a: anchor, b: camera);
        var keptHigh = Max(a: anchor, b: camera);

        for (var index = 0; index < observers.Length; index++) {
            if (index == primary) { continue; }
            var position = observers[index].Camera.Position;

            if (!float.IsFinite(f: position.X) || !float.IsFinite(f: position.Y) || !float.IsFinite(f: position.Z)) { continue; }

            var cell = SdfMeshLattice.CellOf(cell: spacing, point: position);

            low = Min(a: low, b: cell);
            high = Max(a: high, b: cell);
        }
        if (Fits(dims: dims.X, high: Math.Max(val1: high.X, val2: keptHigh.X), low: Math.Min(val1: low.X, val2: keptLow.X)) &&
            Fits(dims: dims.Y, high: Math.Max(val1: high.Y, val2: keptHigh.Y), low: Math.Min(val1: low.Y, val2: keptLow.Y)) &&
            Fits(dims: dims.Z, high: Math.Max(val1: high.Z, val2: keptHigh.Z), low: Math.Min(val1: low.Z, val2: keptLow.Z))) {
            keptLow = Min(a: keptLow, b: low);
            keptHigh = Max(a: keptHigh, b: high);
        } else {
            low = anchor;
            high = anchor;
        }
        if (!resizing && InMiddle(cell: keptLow, dims: dims, low: current) && InMiddle(cell: keptHigh, dims: dims, low: current)) {
            return current;
        }

        return (Centre(dims: dims.X, high: high.X, keptHigh: keptHigh.X, keptLow: keptLow.X, low: low.X),
            Centre(dims: dims.Y, high: high.Y, keptHigh: keptHigh.Y, keptLow: keptLow.Y, low: low.Y),
            Centre(dims: dims.Z, high: high.Z, keptHigh: keptHigh.Z, keptLow: keptLow.Z, low: low.Z));
    }
    // A window's first cell along one axis centred on cells low to high, then shifted the least that puts keptLow to
    // keptHigh in its middle (Middle); a kept box that fits (Fits) always has such a place, so the window then stands.
    private static int Centre(int low, int high, int keptLow, int keptHigh, int dims) {
        var margin = MarginOf(dims: dims);

        return Math.Min(val1: Math.Max(val1: (((low + high) >> 1) - (dims / 2)), val2: (((keptHigh - dims) + margin) + 1)), val2: (keptLow - margin));
    }
    private static (int X, int Y, int Z) Min((int X, int Y, int Z) a, (int X, int Y, int Z) b) =>
        (Math.Min(val1: a.X, val2: b.X), Math.Min(val1: a.Y, val2: b.Y), Math.Min(val1: a.Z, val2: b.Z));
    private static (int X, int Y, int Z) Max((int X, int Y, int Z) a, (int X, int Y, int Z) b) =>
        (Math.Max(val1: a.X, val2: b.X), Math.Max(val1: a.Y, val2: b.Y), Math.Max(val1: a.Z, val2: b.Z));
    // Whether cells from low to high fit in a window's middle along one axis.
    private static bool Fits(int low, int high, int dims) => ((high - low) < (dims - (2 * MarginOf(dims: dims))));

    /// <summary>Samples the volume at a camera, as one probe there: the light the probes about the camera see along each
    /// of their six axes, as last relit under any lighting epoch (as the views read them), the light the surfaces about it
    /// reflect and emit under every traced light and the sky through the openings it sees, blended by the camera's place
    /// among the visible probes. When no visible lattice probe answers, reads a camera sample's hits, traced once per cell
    /// and geometry and relit when the lighting changes. Reuse within a cell requires visibility from the sample's origin.
    /// On a device the sample is its camera sample's latest answer for the view's current cut. The camera's own trace on
    /// the built scene stands in for it only for a reader holding no sample, or before the device first answers: a reader
    /// that holds one keeps it until the device answers its cut, so a cut never shows a frame-thread estimate the device's
    /// answer then replaces. An anchored light and the screens are no part of the sample. The views read it for a surface
    /// no probe answers and for the sky the air about the camera sees; the exposure meters the view's image, never this
    /// sample.</summary>
    /// <param name="position">The camera's position, in world units.</param>
    /// <param name="holding">Whether the reader holds a sample of its own it keeps showing while this returns
    /// <see langword="false"/> (<see cref="SdfViewExposures"/> holds a view's last sample).</param>
    /// <param name="skyVisibility">The share of the sky the probes about the camera see open, alike in every direction,
    /// in [0, 1], when the method returns <see langword="true"/>: one on open ground, whose probes see the sky over the
    /// upper half of their directions, near zero in a closed room.</param>
    /// <param name="source">Whether the sample came from lattice probes, a camera trace, or neither.</param>
    /// <param name="reach">The camera samples' reach the sample was read under (<see cref="CameraSampleReach"/>), which a
    /// reader that keeps what it derives from the sample stamps it with (<see cref="SdfCameraSampleHold{T}"/>).</param>
    /// <param name="fresh">Whether the sample must be the camera's own: at a camera cut, a camera sample is reused only
    /// from this very position, never from elsewhere in its cell, so the sample depends on where the camera stands and
    /// not on where it stood before.</param>
    /// <param name="light">Receives, when not empty and the method returns <see langword="true"/>, the light the sample
    /// receives along each of its six axes (+X, -X, +Y, -Y, +Z, -Z), RGB in nits: the radiance and sky-light cubes summed,
    /// as one probe's indirect light. At least six long when not empty.</param>
    /// <returns><see langword="false"/> while no scene is available, the camera lies inside opaque geometry, or the volume's
    /// own work holds its state this moment, which a caller keeps its held sample through and asks again.</returns>
    public bool TrySampleCamera(Vector3 position, bool holding, out float skyVisibility, out SdfCameraSampleSource source, out long reach, bool fresh = false, Span<Vector3> light = default) {
        skyVisibility = 1f;
        source = SdfCameraSampleSource.None;
        Counters.Count(kind: CameraSamples);
        // The frame thread samples the camera while it records; the volume's workers hold the gate for long stretches
        // (placing and relighting an arrival's probes), and waiting on them stalled a portal's first frames by tens of
        // milliseconds. A sample the gate refuses answers nothing this frame, and the caller keeps its held one.
        if (!m_gate.TryEnter()) {
            reach = 0L;
            return false;
        }
        try {
            reach = m_cameraSampleReach;
            // The capture a withdrawal refused lights no sample, traced or read from the probes, until its own lands.
            if (m_withdrawOwed) { return false; }
            if (GpuTrace is { } gpu) {
                if (TryGpuCameraSample(light: light, position: position, skyVisibility: out skyVisibility, source: out source)) { return true; }
                // Once the device answers, only the device replaces a sample a reader holds, a cut's included: the frame
                // thread's trace reads none of the device's bounce, so it is another estimate of the light, never a step
                // toward the device's. A reader with nothing to hold is seeded from its own position.
                if ((holding || !fresh) && (m_gpuCameraSample is { } answered) && ReferenceEquals(objA: answered.Client, objB: gpu)) { return false; }
                if ((m_lighting is not { } early) || !WindowsStand) { return false; }
                return TryTraceCamera(fresh: fresh, light: light, lighting: early, position: position, skyVisibility: out skyVisibility, source: out source);
            }
            if ((m_lighting is not { } lighting) || !WindowsStand) {
                return false;
            }

            var spacing = m_layout.SpacingOf(m_layout.Finest);
            var cache = m_levels[m_layout.Finest].Cache;
            using var hold = m_blocks.Enter();
            var sample = ((position / spacing) - new Vector3(value: 0.5f));
            var floor = new Vector3(x: MathF.Floor(x: sample.X), y: MathF.Floor(x: sample.Y), z: MathF.Floor(x: sample.Z));
            var fraction = (sample - floor);
            Span<Vector3> axes = stackalloc Vector3[6];
            var open = 0f;
            var total = 0f;

            for (var corner = 0; (corner < 8); corner++) {
                var offset = new Vector3(x: corner & 1, y: (corner >> 1) & 1, z: (corner >> 2) & 1);
                var cell = (((int)(floor.X + offset.X)), ((int)(floor.Y + offset.Y)), ((int)(floor.Z + offset.Z)));

                // Every written probe at or past the views' floor, as the views read them (sdfMeshIrradianceWritten in the
                // device's camera sample).
                if (!cache.TryGetValue(key: cell, value: out var probe, hold: in hold) || probe.Invalid || !Current(epoch: AnyEpoch, probe: in probe)) {
                    continue;
                }

                var probePoint = ((new Vector3(x: (cell.Item1 + 0.5f), y: (cell.Item2 + 0.5f), z: (cell.Item3 + 0.5f)) * spacing) + probe.Offset);
                var toward = (probePoint - position);
                var distance = toward.Length();

                if ((distance > SdfMeshIrradianceProbe.CameraSampleCoincident) && (m_scene is { } scene) && !scene.Unblocked(direction: (toward / distance), maximum: distance, origin: position)) { continue; }

                var weight = ((((offset.X > 0f) ? fraction.X : (1f - fraction.X)) * ((offset.Y > 0f) ? fraction.Y : (1f - fraction.Y))) * ((offset.Z > 0f) ? fraction.Z : (1f - fraction.Z)));

                if (weight <= 0f) {
                    continue;
                }

                var sky = probe.Sky;
                var radiance = probe.Radiance;
                var skyLight = probe.SkyLight;

                for (var axis = 0; (axis < 6); axis++) {
                    axes[axis] += ((radiance[axis] + skyLight[axis]) * weight);
                    open += ((sky[axis] * weight) / 6f);
                }
                total += weight;
            }

            if (total <= 0f) { return TryTraceCamera(fresh: fresh, light: light, lighting: lighting, position: position, skyVisibility: out skyVisibility, source: out source); }
            for (var axis = 0; (axis < 6); axis++) { axes[axis] /= total; }
            skyVisibility = Math.Clamp(max: 1f, min: 0f, value: ((SdfMeshIrradianceProbe.OpenGroundShare * open) / total));
            if (!light.IsEmpty) { axes.CopyTo(destination: light); }
            source = SdfCameraSampleSource.Probes;

            return true;
        } finally {
            m_gate.Exit();
        }
    }

    // Samples the camera by its own hits on the volume's scene (CameraRadiance), as one probe at the camera, which needs no
    // lattice probe and no device; under the gate. False before the scene is built or inside opaque geometry.
    private bool TryTraceCamera(Vector3 position, Lighting lighting, bool fresh, Span<Vector3> light, out float skyVisibility, out SdfCameraSampleSource source) {
        skyVisibility = 1f;
        source = SdfCameraSampleSource.None;
        if (m_scene is not { } scene) { return false; }

        var sample = CameraRadiance(fresh: fresh, lighting: lighting, position: position, scene: scene);

        if (sample.Invalid) { return false; }

        var open = 0f;

        for (var axis = 0; (axis < 6); axis++) {
            if (!light.IsEmpty) { light[axis] = (sample.Radiance[axis] + sample.SkyLight[axis]); }
            open += (sample.Sky[axis] / 6f);
        }
        skyVisibility = Math.Clamp(max: 1f, min: 0f, value: (SdfMeshIrradianceProbe.OpenGroundShare * open));
        source = SdfCameraSampleSource.CameraTrace;

        return true;
    }
    // A camera sample's hits are traced once per cell and geometry, at the camera's own position; its cubes are relit
    // from them when the lighting changes or the volume settles, whose bounce they read. A cell can straddle a partition:
    // a sample belongs to its actual origin, never an assumed open cell centre, and is never written into the volume.
    private CameraSample CameraRadiance(Vector3 position, SdfMeshIrradianceScene scene, Lighting lighting, bool fresh) {
        var cell = SdfMeshLattice.CellOf(cell: m_layout.Spacing, point: position);
        var lows = Lows();

        foreach (var sample in m_cameraSamples) {
            if ((sample is null) || (sample.Geometry != m_geometry) || (sample.Cell != cell)) { continue; }

            var reuse = (sample.Position == position);

            if (!reuse && !fresh && !sample.Invalid) {
                var toward = (position - sample.Position);
                var distance = toward.Length();

                reuse = scene.Unblocked(direction: (toward / distance), maximum: distance, origin: sample.Position);
            }
            if (!reuse) { continue; }
            if (!sample.Invalid && ((sample.Lighting != lighting.Version) || (sample.Settled != !m_owed))) {
                // The hits were traced from the sample's own origin, so it is relit there, however far within its cell the
                // camera now stands.
                RelightCameraSample(lighting: lighting, lows: lows, reuseLocal: (sample.LocalVersion == lighting.LocalVersion), sample: sample, scene: scene);
                sample.Lighting = lighting.Version;
                sample.LocalVersion = lighting.LocalVersion;
                sample.Settled = !m_owed;
                Counters.Count(kind: CameraRelights);
            }
            return sample;
        }

        var traced = new CameraSample(Cell: cell, Geometry: m_geometry, Position: position);
        var valid = TraceHits(hits: traced.Hits, inside: out _, layout: m_layout, origin: position, scene: scene, sky: traced.Sky);

        traced.Invalid = !valid;
        if (valid) { RelightCameraSample(lighting: lighting, lows: lows, reuseLocal: false, sample: traced, scene: scene); }
        traced.Lighting = lighting.Version;
        traced.LocalVersion = lighting.LocalVersion;
        traced.Settled = !m_owed;
        Counters.Count(kind: CameraTraces);
        m_cameraSamples[m_nextCameraSample] = traced;
        m_nextCameraSample = ((m_nextCameraSample + 1) % m_cameraSamples.Length);
        return traced;
    }
    // Relights a camera sample's hits from its own origin and closes them (CloseCameraSample).
    private void RelightCameraSample(CameraSample sample, Lighting lighting, (int X, int Y, int Z)[] lows, SdfMeshIrradianceScene scene, bool reuseLocal) {
        Span<Vector3> open = stackalloc Vector3[SdfMeshProbeDepth.HitCount];
        using var hold = m_blocks.Enter();

        Relight(feedback: (lighting.Feedback && m_layout.Bounce), hits: sample.Hits, layout: m_layout, lighting: lighting, lights: default, local: sample.Local,
            lows: lows, origin: sample.Position, radiance: sample.Radiance, reuseLocal: reuseLocal, scene: scene, sky: sample.SkyLight, open: open, hold: in hold);
        CloseCameraSample(hits: sample.Hits, open: open, radiance: sample.Radiance, sky: sample.SkyLight);
    }
    // KEEP IN SYNC with the closure in sdf-probe-camera-sample-stage.hlsli. A camera sample stands for every surface no probe
    // answers (sdfMeshIndirectSeen), so a hit of its own that no probe answers reflects the light the sample receives about
    // the hit's normal: one probe's interreflection, iterated CameraSampleClosurePasses times from the relit cube. Without
    // it, before the volume measures a room, its walls carry only the fixtures' direct light while an opening shows the
    // daylit ground outside at full strength, and every unanswered surface in the room takes the opening's colour. `open`
    // is each texel's reflectance its bounce leaves open (Shade's Open); `sky` stays as relit.
    private static void CloseCameraSample(ReadOnlySpan<uint> hits, ReadOnlySpan<Vector3> open, Span<Vector3> radiance, ReadOnlySpan<Vector3> sky) {
        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;
        Span<Vector3> relit = stackalloc Vector3[6];
        Span<Vector3> light = stackalloc Vector3[6];
        Span<Vector3> added = stackalloc Vector3[6];

        radiance[..6].CopyTo(destination: relit);
        for (var pass = 0; (pass < SdfMeshIrradianceProbe.CameraSampleClosurePasses); pass++) {
            for (var axis = 0; (axis < 6); axis++) { light[axis] = (radiance[axis] + sky[axis]); }
            added.Clear();
            for (var texel = 0; (texel < SdfMeshProbeDepth.HitCount); texel++) {
                if ((open[texel] == Vector3.Zero) || !SdfMeshProbeDepth.TryHit(backFace: out _, distance: out _, hits: hits, material: out _, normal: out var normal, texel: texel)) { continue; }

                var reflected = (open[texel] * Cube(cube: light, normal: normal, squared: (normal * normal)));

                for (var axis = 0; (axis < 6); axis++) {
                    added[axis] += (reflected * (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: directions[texel], vector2: Axes[axis]))));
                }
            }
            for (var axis = 0; (axis < 6); axis++) { radiance[axis] = (relit[axis] + (added[axis] / AxisTotals[axis])); }
        }
    }

    /// <summary>Describes the volume: its tier's layout, the static scene, the lights it traces, the probes cached, the
    /// work done since it last settled, whether its lighting moves, its budget and its lighting's age.</summary>
    /// <returns>One line.</returns>
    public string Describe() {
        lock (m_gate) {
            var buffers = (m_writeTables?.MeshIrradianceBufferBytes ?? default);

            var cached = 0;

            foreach (var level in m_levels) { cached += level.Cache.Count; }

            var readiness = ReadinessOf();
            var verdict = $"lit={readiness.Lit} settled={readiness.Settled} behind={readiness.Behind} camera-revision={readiness.CameraRevision} pending={readiness.Pending ?? "none"}";

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] {DescribeLayout()} {verdict} first-light-owed={(OwesFirstLight ? "yes" : "no")} settling={DescribeSettling()} {DescribeMotion()} history-fill={(m_filling && (m_worker is { IsCompleted: false }) ? "running" : (m_historyOwed ? "owed" : "none"))} rays={SdfMeshProbeDepth.HitCount} bounce={(m_layout.Bounce ? "on" : "off")} triangles={(m_scene?.TriangleCount ?? 0)} scene-omitted={m_sceneOmitted.Length} faults={Counters.Read(kind: Faults)} lights={(m_lighting?.Points.Length ?? 0)} emitters={(m_lighting?.Emitters.Length ?? 0)}/{(m_scene?.Emitters.Length ?? 0)} cached={cached} lighting-version={m_lightingVersion} local-version={m_localVersion} lighting-epoch={(m_lighting?.Epoch ?? 0)} floor={m_floor} withdrawals={m_withdrawals} seen-relights-owed={(OwesSeenRelight ? "yes" : "no")} publication={m_publication} generation={m_generation} shown={m_shown} traced={m_traced} relit={m_relit} traced-rays={m_rays} {DescribeAge()} record-bytes={(SdfMeshIrradianceProbe.ProbeWords * sizeof(uint))} volume-bytes={m_volume.Bytes} table-device-bytes={buffers.DeviceLocal}");
        }
    }

    // The layout as key=value pairs, or none before the first frame lays the volume out; under the gate.
    private string DescribeLayout() => ((m_layout.Levels is null) ? "layout=none" : string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"spacing={SpacingText(spacing: m_layout.Spacing)} dims={m_layout.Dims.X}x{m_layout.Dims.Y}x{m_layout.Dims.Z} levels={string.Join(separator: ',', values: m_layout.Levels.Select(selector: static level => SpacingText(spacing: level.Spacing)))} measured-from={m_layout.Finest}"));
    // The budget and the lighting's age, as key=value pairs; under the gate.
    private string DescribeAge() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"budget-relight-per-frame={((m_budget.RelightPerFrame > 0) ? m_budget.RelightPerFrame.ToString(provider: CultureInfo.InvariantCulture) : "unbounded")} budget-trace-per-frame={((m_budget.TracePerFrame > 0) ? m_budget.TracePerFrame.ToString(provider: CultureInfo.InvariantCulture) : "unbounded")} age-target={((m_budget.Age > 0f) ? m_budget.Age.ToString(format: "0.##", provider: CultureInfo.InvariantCulture) : "none")} {DescribeDebt()} {DescribeLevelAges()}");
    // Sample at the diagnostic read, rather than reporting the ages from the last work-list rebuild.
    private string DescribeLevelAges() {
        if (m_lighting is null || m_scene is null) { return ""; }
        var now = Time.GetTimestamp();
        var descriptions = new List<string>();
        var comparisons = new Dictionary<LightInputs, LightDelta>(ReferenceEqualityComparer.Instance);
        using var hold = m_blocks.Enter();

        for (var level = 0; (level < m_levels.Length); level++) {
            var low = m_levels[level].Low;
            var dims = m_layout.DimsOf(level: level);
            var ages = new List<float>();
            var visible = new List<float>();
            var outside = new List<float>();

            for (var z = low.Z; (z < (low.Z + dims.Z)); z++) {
                for (var y = low.Y; (y < (low.Y + dims.Y)); y++) {
                    for (var x = low.X; (x < (low.X + dims.X)); x++) {
                        if (!m_levels[level].Cache.TryGetValue(key: (x, y, z), value: out var probe, hold: in hold)) { continue; }
                        var center = (new Vector3(x: (x + .5f), y: (y + .5f), z: (z + .5f)) * m_layout.SpacingOf(level: level));
                        var age = (ChangeOf(in probe, m_lighting, m_layout.SpacingOf(level), center, m_scene, comparisons) == InputChange.None ? 0 : (float)Time.GetElapsedTime(StaleSince(lighting: probe.Lighting, versionBase: m_versionBase, versionTimes: m_versionTimes), now).TotalSeconds);

                        ages.Add(item: age);

                        ((m_demand.Observers.IsEmpty || InView(observer: m_demand.Observers[m_demand.PrimaryIndex], center: center, far: m_layout.Reach, reach: 0f, spacing: m_layout.SpacingOf(level))) ? visible : outside).Add(item: age);
                    }
                }
            }
            ages.Sort();
            visible.Sort();
            outside.Sort();
            descriptions.Add(item: FormattableString.Invariant(formattable: $"level-{level}-interleave={SdfMeshProbeRelight.InterleaveOf(level: level)} level-{level}-age-bound={SdfMeshProbeRelight.AgeBoundOf(level: level, target: m_budget.Age):0.###} level-{level}-age-p50={Median(values: ages):0.###} level-{level}-age-max={Oldest(values: ages):0.###} level-{level}-first-view-count={visible.Count} level-{level}-first-view-age-p50={Median(values: visible):0.###} level-{level}-first-view-age-max={Oldest(values: visible):0.###} level-{level}-outside-count={outside.Count} level-{level}-outside-age-p50={Median(values: outside):0.###} level-{level}-outside-age-max={Oldest(values: outside):0.###}"));
        }
        return string.Join(separator: ' ', values: descriptions);

        static float Median(List<float> values) => ((values.Count == 0) ? 0 : OrderStatistics.Quantile(ascending: CollectionsMarshal.AsSpan(list: values), fraction: 0.5));
        static float Oldest(List<float> values) => ((values.Count == 0) ? 0 : values[^1]);
    }
    // Whether a view camera may read a probe: its frustum, every plane moved out by `reach` metres, meets the probe's
    // trilinear support, the box a spacing about its centre each way, in which lies every receiver whose gather weighs it.
    // The centre alone is not enough: the view reads the probes about the eye and along the frustum's sides.
    private static bool InView(SdfDisplayObserver observer, Vector3 center, Vector3 spacing, float far, float reach) =>
        observer.Camera.MaySee(center: center, halfX: new Vector3(x: spacing.X, y: 0f, z: 0f), halfY: new Vector3(x: 0f, y: spacing.Y, z: 0f), halfZ: new Vector3(x: 0f, y: 0f, z: spacing.Z),
            margin: 0f, far: MathF.Min(far, observer.FarDistance), reach: reach);
    private static bool InAnyView(Vector3 center, Vector3 spacing, float reach, in Snapshot snapshot) {
        foreach (var observer in snapshot.Demand.Observers) {
            if (InView(observer: observer, center: center, far: snapshot.Layout.Reach, reach: reach, spacing: spacing)) { return true; }
        }
        return false;
    }
    private static float ReaderMargin(Layout layout) => 2f / Math.Max(1, Math.Min(layout.DimsOf(layout.Finest).X, layout.DimsOf(layout.Finest).Z));

    // A cell of guard at the finest window's edge and one finest spacing around the eye. The old expanded
    // frustum is convex. It still covers the new frustum if it contains the eye and all four far corners.
    private bool CoversReaders(Layout layout, SdfDisplayDemand demand) {
        var readers = m_readerDemand.Observers;
        var current = demand.Observers;
        // Each current observer is tested against the guard held at its place in the snapshot.
        if (readers.Length != current.Length) { return false; }
        var reach = layout.SpacingOf(layout.Finest).Length();
        var margin = ReaderMargin(layout);
        for (var i = 0; i < current.Length; i++) {
            var camera = current[i].Camera;
            var far = MathF.Min(layout.Reach, current[i].FarDistance);
            var heldFar = MathF.Min(layout.Reach, readers[i].FarDistance);
            if (camera == readers[i].Camera && far <= heldFar) { continue; }
            var held = readers[i].Camera with { Near = 0f };
            if (!held.MaySee(camera.Position, default, default, default, margin, heldFar, reach)) { return false; }
            for (var corner = 0; corner < 4; corner++) {
                var ray = camera.RayThrough(new Vector2((corner & 1) * 2 - 1, (corner >> 1) * 2 - 1));
                if (!held.MaySee(camera.Position + ray * far, default, default, default, margin, heldFar, reach)) { return false; }
            }
        }
        return true;
    }

    // The pixel's gather looks up its normal-biased receiver. So do the shadow bits it reads from that gather,
    // and the gather at every bounced ray's front hit. A boundary corner can also answer outside the window.
    private static bool HasReceiver(bool visible, int level, (int X, int Y, int Z) cell, Vector3 center, Vector3 spacing, in Snapshot snapshot) {
        if (visible) { return true; }
        var low = snapshot.Lows[level];
        var dims = snapshot.Layout.DimsOf(level);
        if (cell.X == low.X || cell.Y == low.Y || cell.Z == low.Z ||
            cell.X == low.X + dims.X - 1 || cell.Y == low.Y + dims.Y - 1 || cell.Z == low.Z + dims.Z - 1) { return true; }
        var support = spacing + new Vector3(SdfMeshIrradianceProbe.NormalBias);
        if (snapshot.Scene.MayContainReceiver(center - support, center + support)) { return true; }
        foreach (var observer in snapshot.Readers.Observers) {
            var held = observer.Camera with { Near = 0f };
            if (held.MaySee(center, new Vector3(support.X, 0, 0), new Vector3(0, support.Y, 0), new Vector3(0, 0, support.Z),
                ReaderMargin(snapshot.Layout), MathF.Min(snapshot.Layout.Reach, observer.FarDistance), snapshot.Layout.SpacingOf(snapshot.Layout.Finest).Length())) { return true; }
        }
        return false;
    }
    // The relights a probe owes the views after a lighting jump, the first after it included: each reads the
    // bounce the probes about its hits hold by then, so the light the views read converges past the jump on the owed
    // allowance (OwesSeenRelight) rather than on the age budget, which an overloaded volume stretches to minutes. Three
    // relights leave a surface of albedo one half short of its converged bounce by about an eighth.
    private const int JumpRelights = 3;
    // Whether a probe owes the views a relight after a lighting jump (Candidate.Seen): a view may read it or the probes
    // about the surfaces near what it shows (its support within its level's surface reach of a frustum, InAnyView), and it
    // has not been relit since the latest jump (Lighting.Jump), or has, with the bounce on, fewer than JumpRelights times.
    // A volume that never jumped owes none.
    private static bool OwedAfterJump(in ProbeData probe, bool present, Vector3 center, Vector3 spacing, in Snapshot snapshot) {
        var lighting = snapshot.Lighting;

        if (!present || probe.Invalid || (lighting.Jump == 0)) { return false; }
        var owed = ((probe.Lighting < lighting.Jump) || (lighting.Feedback && snapshot.Layout.Bounce && probe.ReceivesSurface && (probe.JumpRelights < JumpRelights)));

        return (owed && InAnyView(center: center, reach: SurfaceReachOf(spacing: spacing), snapshot: in snapshot, spacing: spacing));
    }

    /// <summary>Describes the volume's cost sheet for <c>world.budget</c>: its probes per level, the bytes a probe takes in
    /// the table and in the CPU cache, the budget each frame grants, and the lighting age the current scene settles
    /// at.</summary>
    /// <returns>One clause, without brackets.</returns>
    public string DescribeBudget() {
        lock (m_gate) {
            if (!WindowsStand) { return "indirect volume not staged"; }

            var counts = string.Join(separator: '+', values: Enumerable.Range(count: SdfMeshIrradianceProbe.Levels, start: 0).Select(selector: level => m_layout.CountOf(level: level).ToString(provider: CultureInfo.InvariantCulture)));
            var cpuBytes = GpuTrace is null ? ((ProbeBlock.FloatsPerProbe + LightBlock.FloatsPerProbe) * sizeof(float)) : SdfMeshIrradianceProbe.LightWords * sizeof(uint);

            return string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"indirect volume {counts} probe(s) over {SdfMeshIrradianceProbe.Levels} level(s) at {string.Join(separator: '/', values: m_layout.Levels.Select(selector: static level => SpacingText(spacing: level.Spacing)))} m, {(SdfMeshIrradianceProbe.ProbeWords * sizeof(uint))} byte(s) a probe in the table and {cpuBytes} retained payload byte(s) in the CPU cache; cpu-slot-bytes={m_volume.Bytes} cpu-block-bytes={Interlocked.Read(ref m_blockBytes)} cpu-query-limit={SdfMeshProbeGpuWork.ReadRecordLimit} gpu-history-bytes={(GpuTrace is null ? 0L : (long)GpuHitCapacity * SdfMeshProbeRelight.OutputWords * sizeof(uint))}, {SdfMeshProbeDepth.HitCount} hit(s) a probe, bounce {(m_layout.Bounce ? "on" : "off")}; {DescribeAge()}");
        }
    }

    // A cell size as text: one number for a cube, else its three axes.
    private static string SpacingText(Vector3 spacing) => (((spacing.X == spacing.Y) && (spacing.Y == spacing.Z))
        ? spacing.X.ToString(format: "0.##", provider: CultureInfo.InvariantCulture)
        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{spacing.X:0.##}x{spacing.Y:0.##}x{spacing.Z:0.##}"));
    // Whether a frame that does not converge lighting may build a scene from its static draws: once no build runs, the
    // installed scene's traces are paid (none owed, or as many traced since it was installed as the windows hold, so a
    // camera that keeps the windows moving never holds a real change back) or cannot be paid at all (m_sceneUnplaced: the
    // residency no longer places a mesh the scene names, so the trace would wait on the rebuild that waits on it), and,
    // while the bake still owes opaque static meshes (bakePending), PendingSceneInterval has passed since the last build
    // began. The trace's progress and the interval pace a rebuild only while the bake owes such meshes, so the probes
    // finish measuring one scene before the next replaces it while the draws keep arriving; once the bake owes none, the
    // draws standing are the scene the probes are meant to measure, every probe still owed on the installed scene would
    // measure geometry the next build replaces, and the build starts at once rather than an interval after a build of
    // half-landed draws. A lighting-converged frame builds its own scene (AwaitScene), and a build that faulted is always
    // due, so RefreshScene reports it.
    private bool ScenePendingDue(SdfFrame frame, bool bakePending) =>
        ((m_build is { IsFaulted: true }) ||
        (!frame.ConvergesLighting && (m_build is null or { IsCompleted: true }) && ((m_scene is null) || !m_traceOwed || m_sceneUnplaced || !bakePending || (m_tracedSinceScene >= m_layout.TotalCount)) &&
        ((m_sceneStartedAt == 0L) || !bakePending || (Time.GetElapsedTime(startingTimestamp: m_sceneStartedAt) >= PendingSceneInterval))));
    // The probes traced since the installed scene was (Install, Batch).
    private long m_tracedSinceScene;
    // Rebuilds the scene on the thread pool when the static draws changed, from the scene it replaces so only geometry new
    // to it builds; the old scene traces until the new one lands. While the bake still owes opaque static meshes, a frame
    // with none landed builds nothing: an empty scene would measure open sky where the walls have yet to land.
    // Returns the build to wait for before this frame can use its scene, or null when it is already installed. A build
    // that faulted is reported here, the one door every build passes, so whichever frame resolves next fails with it,
    // whatever its draws; until then Settling holds the frame, and the next frame builds again.
    private Task? RefreshScene(SdfFrame frame, bool bakePending = false) {
        if (m_build is { IsFaulted: true } faulted) {
            (m_build, m_buildingKey) = (null, null);
            throw new InvalidOperationException(message: "The irradiance volume's scene build failed.", innerException: faulted.Exception);
        }

        var (key, draws) = StaticKey(frame: frame);

        // Even a frame matching the installed scene waits for an older build: that build could otherwise replace
        // the scene while this frame traces it. The lockstep caller resolves this frame again after it lands.
        if (m_build is { IsCompleted: false }) { return m_build; }
        // The draws' key alone does not decide: a scene the probe service could not bind (m_sceneUnplaced) is built again
        // from the meshes that stand now, and so is one that left out a mesh that has come to stand since, or one whose
        // materials emit otherwise under the frame's appearance than they did under its build's (EmittersStand).
        if ((key == m_sceneKey) && !m_sceneUnplaced && !OmittedStands() && EmittersStand(appearance: frame.Program.Appearance)) { m_sceneRefusedAt = null; return null; }
        if (WaitingForMemory(m_sceneRefusedAt)) { return null; }
        if (key == m_buildingKey) { return m_build; }
        if (bakePending && (draws == 0)) { return null; }

        return StartSceneBuild(draws: draws, frame: frame, key: key);
    }
    // An order-independent multiset digest, updated only for cursor-named rows; packing leaves the scene standing.
    private (MultisetDigest Key, int Draws) StaticKey(SdfFrame frame) {
        var draws = frame.DrawRows;
        var region = m_writeTables?.MeshStore;
        var whole = draws.CollectResolved(entries: m_keyEntryRuns, entryCursor: m_keyEntryCursor, rowCursor: m_keyCursor, rows: m_keyRuns);

        if (whole) {
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.SceneWhole);
            m_keyValue = MultisetDigest.Empty; m_keyStatic = 0;
            Array.Clear(array: m_drawStatic); Array.Clear(array: m_drawKeys);
            m_staticRows.Clear();
        }
        if (m_drawKeys.Length < draws.Count) { var size = ArrayCapacity.Grown(m_drawKeys.Length, draws.Count); Array.Resize(array: ref m_drawKeys, newSize: size); Array.Resize(array: ref m_drawStatic, newSize: size); }
        for (var row = draws.Count; (row < m_keyExtent); row++) {
            if (m_drawStatic[row]) { m_keyValue = m_keyValue.Remove(element: m_drawKeys[row]); m_keyStatic--; }
            m_drawStatic[row] = false; m_drawKeys[row] = 0;
            m_staticRows.Remove(item: row);
        }
        for (var run = 0; (run < m_keyRuns.Count); run++) {
            for (var row = m_keyRuns.Start(index: run); (row < (m_keyRuns.Start(index: run) + m_keyRuns.Length(index: run))); row++) {
                if (m_drawStatic[row]) { m_keyValue = m_keyValue.Remove(element: m_drawKeys[row]); m_keyStatic--; }
                var draw = draws[row];
                var isStatic = draw.InStaticScene;

                m_drawStatic[row] = isStatic;
                if (isStatic) { m_staticRows.Add(item: row); } else { m_staticRows.Remove(item: row); }
                m_drawKeys[row] = (isStatic ? DrawKey(draw: in draw, region: region) : 0);
                if (isStatic) { m_keyValue = m_keyValue.Add(element: m_drawKeys[row]); m_keyStatic++; }
            }
        }
        m_keyExtent = draws.Count;
        if (SdfRowChecks.SkipSceneRequested) { m_skipKeyThrough = ((draws.Serial + SdfMovedTransforms.History) + 2); SdfRowChecks.SkipSceneRequested = false; }
        if (draws.Serial <= m_skipKeyThrough) {
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.SceneSkipped);
            // Leave this consumer's cursor at its previous endpoint until its history expires.
        } else { m_keyCursor.Commit(); m_keyEntryCursor.Commit(); }
        return (m_keyValue, m_keyStatic);
    }
    // A static row's element of the scene key: what the scene holds for it (TraceDraws), so a row whose drawn mesh moves
    // to another tier while it traces its group's floor keeps the key. The mesh counts by reference, as the scene holds
    // it, the transform and material by their bits. Zero, which the digest's mix leaves out, stands for a row that
    // adds nothing to the scene.
    private static ulong DrawKey(in SdfMeshDraw draw, SdfMeshRegionStore? region) => ((draw.Trace is { } trace) &&
        ((region is null) || FloorStands(trace: trace, region: region, omitted: null)))
        ? ((draw.Piece == 0) ? DrawElement(material: draw.Material, mesh: trace, objectToWorld: draw.FixedPlacement) : 0UL)
        : DrawElement(material: draw.Material, mesh: draw.Mesh, objectToWorld: draw.FixedPlacement);
    private static ulong DrawElement(SdfMesh mesh, in Matrix4x4 objectToWorld, int material) {
        var hash = ProbeHash.Create();

        hash.Add(value: ReferenceSerial.Of(value: mesh));
        hash.AddBits(value: in objectToWorld);
        hash.Add(value: unchecked((uint)material));
        return hash.Value;
    }
    // Appends what the trace scene holds for one static row: its drawn mesh, or where the row's placement traces its
    // group's floor (SdfMeshDraw.Trace), every piece of that floor once, at the placement's first piece. With a region
    // (`region`, the residency's mesh store) it appends only meshes whose words stand there, which is all a probe job can
    // bind (SdfMeshRegionStore.TryProbeScene): a floor with a piece that does not stand gives way to the row's drawn mesh,
    // and a mesh left out is added to `omitted`, whose standing later makes the next scene build due (OmittedStands).
    private static int TraceDraws(in SdfMeshDraw draw, SdfMeshRegionStore? region, List<SdfMesh> omitted, ref SdfMeshDraw[] into, int count) {
        if ((draw.Trace is { } trace) && ((region is null) || FloorStands(trace: trace, region: region, omitted: (draw.Piece == 0) ? omitted : null))) {
            if (draw.Piece != 0) { return count; }
            for (var piece = 0; (piece < trace.PieceCount); piece++) {
                var traced = (draw with { Mesh = trace.Piece(index: piece), Piece = 0, Trace = null });

                if (!traced.IsStatic) { continue; }
                Append(draw: in traced, into: ref into, count: ref count);
            }
            return count;
        }
        if ((region is not null) && !region.Stands(mesh: draw.Mesh)) {
            omitted.Add(item: draw.Mesh);
            return count;
        }
        Append(draw: (draw with { Trace = null }), into: ref into, count: ref count);
        return count;

        static void Append(in SdfMeshDraw draw, ref SdfMeshDraw[] into, ref int count) {
            if (count == into.Length) { into = RentedArrays.Grow(array: into, keep: count, minimumLength: Math.Max(val1: 16, val2: (2 * count))); }
            into[count++] = draw;
        }
    }
    // Whether every static piece of a floor stands in the region; the placement's first row records the pieces that do not.
    private static bool FloorStands(SdfMesh trace, SdfMeshRegionStore region, List<SdfMesh>? omitted) {
        var stands = true;

        for (var piece = 0; (piece < trace.PieceCount); piece++) {
            var mesh = trace.Piece(index: piece);

            if (region.Stands(mesh: mesh)) { continue; }
            stands = false;
            if (omitted is null) { break; }
            omitted.Add(item: mesh);
        }
        return stands;
    }
    // Whether a mesh the installed scene left out (m_sceneOmitted) now stands, or, for a converging frame's own scene
    // (`landing`), is still landing; under the gate.
    private bool OmittedStands(bool landing = false) {
        if ((m_sceneOmitted.Length == 0) || (m_writeTables?.MeshStore is not { } region)) { return false; }
        foreach (var mesh in m_sceneOmitted) {
            if (region.Stands(mesh: mesh) || (landing && region.Lands(mesh: mesh))) { return true; }
        }
        return false;
    }
    // A scene's identity is its draws' key and which of its materials emit (SdfMeshIrradianceScene.Emits), since the build
    // gathers emitting patches only from those: a material that comes to emit, or stops, with its draws unchanged makes
    // the next build due. That build reuses every geometry and changes no box, so the edit costs a relight and no trace.
    // The digest of the emitting materials among a scene's, by id.
    private static ulong EligibilityOf(SdfAppearance appearance, int[] materials) {
        var hash = ProbeHash.Create();

        foreach (var id in materials) {
            if (SdfMeshIrradianceScene.Emits(appearance: appearance, material: id)) { hash.Add(value: unchecked((uint)id)); }
        }
        return hash.Value;
    }
    // Whether the installed scene's materials emit under `appearance` as they did under its build's, the digest read again
    // only when the appearance or the scene changes. Under the gate.
    private bool EmittersStand(SdfAppearance appearance) {
        if (m_scene is not { } scene) { return true; }
        if (!ReferenceEquals(objA: appearance, objB: m_eligibilityAppearance) || !ReferenceEquals(objA: scene, objB: m_eligibilityScene)) {
            (m_eligibility, m_eligibilityAppearance, m_eligibilityScene) = (EligibilityOf(appearance: appearance, materials: scene.Materials), appearance, scene);
        }
        return (m_eligibility == m_sceneEligibility);
    }
    // The installed scene's emitting materials as its build saw them, and the frame's as EmittersStand last read them, with
    // what they were read from. Under the gate.
    private ulong m_sceneEligibility;
    private ulong m_eligibility;
    private SdfAppearance? m_eligibilityAppearance;
    private SdfMeshIrradianceScene? m_eligibilityScene;
    // The meshes the installed scene left out because their words did not stand when it was built (TraceDraws), and the
    // list a build being started fills. Under the gate.
    private SdfMesh[] m_sceneOmitted = [];
    private readonly List<SdfMesh> m_omitting = [];
    // Apart from RefreshScene, since the build's closure is made on entry to the method holding it, and nearly every frame
    // matches the installed scene.
    private Task StartSceneBuild(SdfFrame frame, MultisetDigest key, int draws) {
        lock (m_gate) { if (m_disposed) { return Task.CompletedTask; } }
        if (!m_trimListening) { Puck.Hosting.Jobs.MemoryAccount.Shared.TrimRequested += TrimRetained; m_trimListening = true; }

        // What the scene holds for the frame's static draws, its whole input, into the spare array (indexed: an interface
        // list's enumerator is an allocation). Its tail past them is cleared, so the pooled array keeps no earlier draw's
        // mesh.
        var meshDraws = frame.DrawRows;
        var snapshot = ((m_snapshotDraws.Length < draws) ? RentedArrays.Grow(array: m_snapshotDraws, keep: 0, minimumLength: draws) : m_snapshotDraws);
        var count = 0;
        var floors = 0;
        // A volume that publishes into a residency's tables traces only what that residency's mesh region holds standing.
        var region = m_writeTables?.MeshStore;

        m_omitting.Clear();
        foreach (var index in m_staticRows) {
            var draw = meshDraws[index];

            if (!draw.InStaticScene) { continue; }
            if ((draw.Trace is not null) && (draw.Piece == 0)) { floors++; }
            count = TraceDraws(count: count, draw: in draw, into: ref snapshot, omitted: m_omitting, region: region);
        }
        var omitted = m_omitting.ToArray();

        snapshot.AsSpan(start: count).Clear();
        m_snapshotDraws = snapshot;

        var input = new ArraySegment<SdfMeshDraw>(array: snapshot, count: count, offset: 0);

        m_snapshotClaims.Update(draws: input);

        var previous = m_scene?.Acquire();
        var appearance = frame.Program.Appearance;

        var (previousDraws, previousCount) = (m_diagnosticDraws, m_diagnosticCount);
        var hadScene = (m_scene is not null);
        var since = ((m_sceneStartedAt == 0L) ? 0d : Time.GetElapsedTime(startingTimestamp: m_sceneStartedAt).TotalSeconds);

        m_buildingKey = key;
        m_sceneStartedAt = Time.GetTimestamp();
        m_build = Task.Run(function: async () => {
            var clock = Stopwatch.StartNew();
            SdfMeshIrradianceScene? scene;
            ChangeTree? changed;

            using (previous) {
                scene = TryBuildScene(input, previous, appearance, Counters);
                if (scene is null) {
                    lock (m_gate) {
                        m_sceneRefusedAt = Time.GetTimestamp();
                        m_buildingKey = null;
                        m_snapshotClaims.Update(draws: Array.Empty<SdfMeshDraw>());
                        Array.Clear(snapshot);
                    }
                    return;
                }
                changed = (hadScene ? ChangedBoxes(after: snapshot.AsSpan(length: count, start: 0), before: previousDraws.AsSpan(length: previousCount, start: 0)) : null);
            }
            Counters.Count(kind: Scenes);
            Counters.Add(amount: scene.GeometriesBuilt, kind: GeometriesBuilt);
            Counters.Add(amount: scene.GeometriesReused, kind: GeometriesReused);
            Counters.Add(amount: scene.TrianglesBuilt, kind: TrianglesBuilt);
            Counters.Add(amount: scene.DrawCount, kind: StaticDraws);
            Counters.Add(amount: scene.EntryCount, kind: Entries);
            Counters.Raise(kind: PeakEntries, value: scene.EntryCount);

            var install = new SceneInstall(Changed: changed, Count: count, Draws: snapshot, Key: key, Omitted: omitted, Scene: scene, Eligibility: EligibilityOf(appearance: appearance, materials: scene.Materials));
            var held = false;

            lock (m_gate) {
                if (m_disposed) { scene.Dispose(); return; }
                // A trace unit running on the installed scene lands first, then the scene changes (EndUnit).
                if (m_units > 0) {
                    m_pendingInstall = install;
                    held = true;
                } else {
                    Install(install: install);
                }
            }
            var built = clock.Elapsed.TotalSeconds;

            if (held) { await install.Done.Task.ConfigureAwait(continueOnCapturedContext: false); }
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] scene draws={count} floors={floors} omitted={omitted.Length} triangles={scene.TriangleCount} geometries={scene.GeometryCount} built={scene.GeometriesBuilt} built-triangles={scene.TrianglesBuilt} reused={scene.GeometriesReused} retained-triangles={scene.TrianglesRetained} prefix-words={scene.PrefixWords} emitters={scene.Emitters.Length} changed={((changed is null) ? "all" : changed.Boxes.ToString(provider: CultureInfo.InvariantCulture))} change-nodes={(changed?.Nodes.Length ?? 0)} since={since:0.0} seconds={built:0.000} held={(clock.Elapsed.TotalSeconds - built):0.000}"));
        });
        return m_build;
    }
    private bool WaitingForMemory(long? refusedAt) => refusedAt is { } at && Time.GetElapsedTime(at) < PendingSceneInterval;

    // Parallel hierarchy workers can report several refusals together. Other build faults still reach the caller.
    // The trace scene gathers its emitters (SdfMeshIrradianceScene.Emitters) by the materials of the program its draws
    // came from; a diagnostic scene, given no appearance, gathers none.
    private SdfMeshIrradianceScene? TryBuildScene(IReadOnlyList<SdfMeshDraw> draws, SdfMeshIrradianceScene? previous, SdfAppearance? appearance = null, WorkCounterSet? counters = null) {
        Func<int, bool>? emits = ((appearance is null) ? null : material => SdfMeshIrradianceScene.Emits(appearance: appearance, material: material));

        try { return SdfMeshIrradianceScene.Build(draws, previous, counters, traceError: TraceError, allocator: m_allocator, emits: emits); }
        catch (Exception exception) when (HostMemoryRefusedException.Of(exception: exception) is not null) { return null; }
    }
    // A built scene waiting to replace the installed one: its input, its key, the meshes it left out for not standing
    // and the change it makes; Done completes once it is installed, or dropped by a disposed volume.
    private sealed record SceneInstall(SdfMeshIrradianceScene Scene, MultisetDigest Key, SdfMeshDraw[] Draws, int Count, SdfMesh[] Omitted, ChangeTree? Changed, ulong Eligibility) {
        public TaskCompletionSource Done { get; } = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    }
    // The trace units in flight (BeginUnit): a listing or a batch the worker runs on the snapshot it took. A scene built
    // while one runs waits in m_pendingInstall and replaces the installed scene once the last ends, so a rebuild never
    // drops a batch traced or relit against the scene it replaces, nor cancels its queued GPU jobs: the batch lands with
    // the geometry it measured, and the next listing decides from the change what traces again. Under the gate.
    private int m_units;
    private SceneInstall? m_pendingInstall;

    private void BeginUnit() {
        lock (m_gate) { m_units++; }
    }
    private void EndUnit() {
        lock (m_gate) {
            m_units--;
            if ((m_units > 0) || (m_pendingInstall is not { } install)) { return; }
            m_pendingInstall = null;
            if (m_disposed) { install.Scene.Dispose(); } else { Install(install: install); }
            install.Done.TrySetResult();
        }
    }
    // Installs a built scene as the one the probes trace: the one place the trace scene changes. Under the gate.
    private void Install(SceneInstall install) {
        var oldScene = m_scene;

        m_scene = install.Scene;
        // The volume's first scene begins its arrival; a later one replaces geometry the views already show lit.
        m_arriving |= (oldScene is null);
        oldScene?.Dispose();
        // The replaced draws' array becomes the next snapshot's.
        (m_snapshotDraws, m_diagnosticDraws, m_diagnosticCount) = (m_diagnosticDraws, install.Draws, install.Count);
        m_sceneKey = install.Key;
        m_sceneEligibility = install.Eligibility;
        m_sceneOmitted = install.Omitted;
        m_sceneRefusedAt = null;
        m_buildingKey = null;
        m_tracedSinceScene = 0L;
        m_sceneUnplaced = false;
        AdvanceGeometry(changed: install.Changed);
    }

    // Captures the lighting the probes are relit under, and owes a relight when it changes: the directional lights and the
    // static point and spot lights, whole, so a fixture switched off relights the bounce it cast; the sky the bounce
    // reflects; the gains, the sources, the sweeps and what the scene's materials reflect and emit. Nonconverged
    // captures are rate-limited because a capture renders the sky. An authored grid snaps the capture inputs and
    // radiance independently of history. A sky capture is kept or replaced by the sky texels the relight reads
    // (Lighting.SkyMatches), exactly under a converged frame or a grid.
    private readonly SdfLights m_captureLights = new();
    // The openings the residency's tables found this frame (SdfWorldTables.OpeningLights), set while Prepare stages; none
    // for a stage no tables drive.
    private SdfWorldTables? m_openingTables;
    // The openings' patches the latest refresh keyed, which its capture holds (Lighting.Capture).
    private readonly List<TracedEmitter> m_openingEmitters = [];

    // Fills m_openingEmitters with each opening that lights the room under the screens source, its picture's mean snapped
    // on the authored openings grid (SdfIndirectLightingGrid.SnapOpening) so a playing picture recaptures the lighting only
    // where its mean crosses a line, times the screens gain, its range sized as an emitting patch's at the world's
    // brightest exposure; and returns their digest, which joins the local key: an opening that brightens, dims, comes or
    // goes relights the probes it reaches without starting an epoch, as a scene's emitting patch does.
    private ulong OpeningEmitters(SdfFrame frame, SdfIndirectLightingGrid grid) {
        var hash = ProbeHash.Create();
        var gain = frame.IndirectGains.Screens;

        m_openingEmitters.Clear();
        m_openingLabel = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);
        if ((m_openingTables is null) || ((frame.IndirectSources & SdfIndirectSources.Screens) == 0) || !(gain > 0f)) { return hash.Value; }
        m_openingLabel = m_openingTables.OpeningLightsLabel;
        foreach (var opening in m_openingTables.OpeningLights) {
            var radiance = (grid.SnapOpening(value: opening.Radiance) * gain);
            var range = SdfPhotometry.RangeOf(exposure: frame.Exposure.BrightestGain, weight: ((SdfPhotometry.LuminanceOf(color: radiance) * opening.Patch.MostProjectedArea) / MathF.PI));

            if (!(range > 0f)) { continue; }
            m_openingEmitters.Add(item: new TracedEmitter(Patch: opening.Patch, Radiance: radiance, Range: range));
            hash.AddBits(value: opening.Patch.Centroid.X); hash.AddBits(value: opening.Patch.Centroid.Y); hash.AddBits(value: opening.Patch.Centroid.Z);
            hash.AddBits(value: opening.Patch.Normal.X); hash.AddBits(value: opening.Patch.Normal.Y); hash.AddBits(value: opening.Patch.Normal.Z);
            hash.AddBits(value: radiance.X); hash.AddBits(value: radiance.Y); hash.AddBits(value: radiance.Z);
        }
        return hash.Value;
    }

    private void RefreshLighting(SdfFrame frame, Layout layout, SdfLights lights, SkyInput sky) {
        var grid = frame.IndirectLightingGrid;

        grid.Validate();
        var captureLights = lights;

        if (grid.Enabled) {
            m_captureLights.CopyFrom(source: lights);
            for (var index = 0; (index < lights.Count); index++) { m_captureLights.Set(index: index, light: grid.Snap(light: lights[index])); }
            captureLights = m_captureLights;
        }
        // Every key is a 64-bit digest of every input bit it names: equal keys stand for unchanged lighting. The lights'
        // key leaves the scene's materials out, so it moves only for a light switched, dimmed or edited, a gain or a
        // source, which starts a lighting epoch (Lighting.Epoch); the local key adds the materials, so a recolour or a
        // group bringing new materials moves it, and the jump it makes (Lighting.Jump), but not the epoch. A traced face
        // (SdfLightKind.Face) bounces nothing, so its place, index and reach, which are all its visibility bits read, join
        // the local key: a screen's face that comes, goes or moves owes the probes a relight for their bits without starting
        // an epoch, as an emitting patch the scene lands does.
        var lit = ProbeHash.Create();
        var faces = ProbeHash.Create();
        var gains = frame.IndirectGains;

        lit.AddBits(value: gains.Lights); lit.AddBits(value: gains.Emission); lit.AddBits(value: gains.Screens);
        lit.AddBits(value: gains.Sky); lit.AddBits(value: gains.Feedback);
        lit.Add(value: (uint)frame.IndirectSources);
        lit.Add(value: layout.Bounce ? 1U : 0U);

        var sameSky = true;
        var skyBlock = default(SdfSkyBlock);
        var records = captureLights.Records;
        var roles = MultisetDigest.Empty;

        for (var index = 0; (index < captureLights.Count); index++) {
            var light = records[index];

            if (light.Kind == SdfLightKind.Directional && light.Weight > 0f) {
                roles = roles.Add(((ulong)index << 1) | (light.CastsShadow ? 1UL : 0UL));
            }
            if (light.Kind == SdfLightKind.Face) {
                if (light.IsTraced) {
                    // Its place, index and reach are all its visibility bits read: the reach picks which levels' masks key
                    // it (LightTablesOf) and which probes select it (SelectProbeLights).
                    faces.Add(value: unchecked((uint)index));
                    faces.AddBits(value: light.Direction.X); faces.AddBits(value: light.Direction.Y); faces.AddBits(value: light.Direction.Z);
                    faces.AddBits(value: light.Param);
                }
            } else if (light.IsTraced && (light.Kind != SdfLightKind.Directional)) {
                AddLight(hash: ref lit, index: index, light: in light);
            }
        }

        // Local cube reuse also copies visibility bits. A directional leaving its slot must clear its old bit.
        lit.Add(value: roles.Value);
        var lightsKey = lit.Value;
        var local = ProbeHash.Create();

        local.Add(value: lightsKey);
        local.Add(value: MaterialsKey(program: frame.Program));
        // The scene's emitting patches and the exposure their ranges are sized at (Lighting.Emitters): a scene that lands
        // another emitter, or loses one, moves the local key as a recolour does.
        local.Add(value: (m_scene?.EmitterDigest ?? 0UL));
        local.AddBits(value: frame.Exposure.BrightestGain);
        local.Add(value: faces.Value);
        local.Add(value: OpeningEmitters(frame: frame, grid: grid));
        var localKey = local.Value;
        // The directionals as the capture keys them, on the grid, and as the frame gives them, which tell whether the
        // lighting moves (ObserveMotion).
        var directionals = DirectionalsDigest(lights: captureLights);
        var given = (ReferenceEquals(objA: captureLights, objB: lights) ? directionals : DirectionalsDigest(lights: lights));
        var whole = ProbeHash.Create();

        whole.Add(value: localKey);
        whole.AddBits(value: grid.DirectionDegrees); whole.AddBits(value: grid.Radiance);
        whole.Add(value: (frame.ConvergesLighting ? 1U : 0U));
        whole.Add(value: directionals);

        var key = whole.Value;
        var skyLit = ((frame.IndirectSources & SdfIndirectSources.Sky) != 0);
        SdfSkyReading? skyReading = null;

        m_skyReadingOwed = false;
        if (skyLit) {
            // The pack names what the sky draws, which tells whether it moves (ObserveMotion) and whether its map has any
            // light at all; its radiance is the device's map alone (SkyInput), never rendered here. A sky whose map draws
            // no layer is black, so it owes no reading.
            frame.Sky.Pack(captureLights, frame.FarDistance, m_skyDetails, out skyBlock, m_skyLayers);
            if (SdfSkyEnvironment.DrawsAny(block: in skyBlock, layers: m_skyLayers)) {
                skyReading = sky.Reading;
                m_skyReadingOwed = sky.Owed;
            }
            sameSky = ((skyReading is null) == (m_lightingSkyReading is null)) && (SdfSkyEnvironmentRefresh.HasImages(block: in skyBlock, layers: m_skyLayers)
                ? ReferenceEquals(objA: skyReading, objB: m_lightingSkyReading)
                : SdfSkyEnvironment.SameLight(block: skyBlock, layers: m_skyLayers, otherBlock: m_lightingSky, otherLayers: m_lightingSkyLayers));
        }
        // Every frame, whatever the capture below decides.
        ObserveMotion(clock: frame.Clock, directionals: given, layers: m_skyLayers, reading: skyReading, sky: in skyBlock, skyLit: skyLit);
        // A withdrawal's capture is taken at once, whatever the keys and the interval say (Withdraw).
        if ((key == m_lightingKey) && sameSky && (m_lighting is not null) && !m_withdrawOwed) {
            m_captureWaiting = false;
            m_capturedGeometry = m_geometry;
            Interlocked.Increment(location: ref m_lightingMatches);
            return;
        }
        // The interval paces captures under a light that keeps moving. A capture also holds the installed scene's materials
        // and emitters (MaterialsKey, Lighting.Capture), so a geometry the capture predates is captured at once: a relight
        // under a capture taken before its scene shades every hit with materials the scene does not hold, and its light is
        // thrown away by the capture that follows.
        m_captureWaiting = (!frame.ConvergesLighting && !m_withdrawOwed && (m_lighting is not null) && (m_capturedGeometry == m_geometry) && (Time.GetElapsedTime(startingTimestamp: m_lightingCheckedAt) < LightingInterval));
        if (m_captureWaiting) { return; }

        var skyOnly = ((key == m_lightingKey) && (m_lighting is not null) && !m_withdrawOwed);

        if ((localKey != m_localKey) || (m_lighting is null)) {
            m_localKey = localKey;
            m_localVersion++;
        }
        if ((lightsKey != m_lightsKey) || (m_lighting is null)) {
            m_lightsKey = lightsKey;
            m_lightsVersion++;
        }

        var captured = Lighting.Capture(roles: roles, captureLights: captureLights, frame: frame, lightsVersion: m_lightsVersion, localVersion: m_localVersion, previous: m_lighting, scratch: m_captureScratch, capturedAt: Time.GetTimestamp(), version: (m_lightingVersion + 1), patches: (m_scene?.Emitters ?? []), openings: CollectionsMarshal.AsSpan(list: m_openingEmitters), sky: skyReading);

        if ((frame.IndirectSources & SdfIndirectSources.Sky) != 0) { Counters.Count(kind: SkyCaptures); }
        // Exposure reads the current capture's bound even when its irradiance stays in the same grid cell.
        m_skyPeak = captured.SkyPeak;

        m_lightingCheckedAt = Time.GetTimestamp();
        m_capturedGeometry = m_geometry;
        m_lightingKey = key;
        m_lightingSkyReading = skyReading;
        m_lightingSky = skyBlock;
        m_skyLayers.CopyTo(array: m_lightingSkyLayers, index: 0);
        Interlocked.Increment(location: ref m_lightingMatches);
        if (skyOnly && captured.SkyMatches(other: m_lighting!, exact: (frame.ConvergesLighting || grid.Enabled))) { return; }
        Volatile.Write(location: ref m_lightingVersion, value: (m_lightingVersion + 1));
        m_lighting = captured;
        NoteCapture(captured: captured);
        m_versionTimes = AppendOnlyWindows.Append(end: ref m_versionEnd, item: captured.CapturedAt, least: MaxVersionTimes, storage: ref m_versionStorage, window: m_versionTimes);
        if (m_versionTimes.Length > MaxVersionTimes) {
            m_versionTimes = m_versionTimes[(MaxVersionTimes / 2)..];
            m_versionBase += (MaxVersionTimes / 2);
        }
        Owe(cause: "lighting");
    }
    private long m_lightingMatches;
    /// <summary>Gets how many staged frames the volume's lighting answered: each frame whose lighting it had captured
    /// already, or captured then. A frame whose changed lighting waits for the capture interval is not counted, so a
    /// count past one read at a frame that carried an edit says the volume holds the lighting of that edit or a later one.
    /// Safe to read from any thread.</summary>
    public long LightingMatches => Interlocked.Read(location: ref m_lightingMatches);
    /// <summary>Gets how many lightings the volume has captured and relights under, counting from one. Safe to read from any
    /// thread.</summary>
    public int LightingCaptures => Volatile.Read(location: ref m_lightingVersion);
    // The part of a program's materials the relight reads (Shade: what each reflects and emits), hashed once per program
    // and scene: the materials the static scene's triangles carry (SdfMeshIrradianceScene.Materials), by id. A program
    // rebuilt with one of them changed in place (a bound color's move, a placement showing another creation over the same
    // meshes) leaves the static draws as they were, so only this key relights it; a body's palette coming or going, which
    // no probe ray meets, leaves it alone.
    private ulong MaterialsKey(SdfProgram program) {
        if (ReferenceEquals(objA: program.Appearance, objB: m_materialsAppearance) && ReferenceEquals(objA: m_scene, objB: m_materialsScene)) { return m_materialsKey; }

        var hash = ProbeHash.Create();
        var materials = program.Appearance.Materials;

        foreach (var id in (m_scene?.Materials ?? [])) {
            hash.Add(value: unchecked((uint)id));
            if ((id < 0) || (id >= materials.Count)) {
                hash.Add(value: 0U);
                continue;
            }

            var material = materials[id];

            hash.Add(value: 1U);
            hash.AddBits(value: material.Albedo);
            hash.AddBits(value: material.Emissive);
            hash.AddBits(value: material.EmissiveAdaptation);
            hash.AddBits(value: material.Metal);
            hash.AddBits(value: material.Wrap);
            hash.Add(value: (material.Bleed.HasValue ? 1U : 0U));
            hash.AddBits(value: material.Bleed.GetValueOrDefault());
            hash.Add(value: (material.EmissiveLane.HasValue ? 1U : 0U));
            hash.Add(value: unchecked((uint)material.EmissiveLane.GetValueOrDefault()));
        }
        m_materialsAppearance = program.Appearance;
        m_materialsScene = m_scene;
        m_materialsKey = hash.Value;

        return m_materialsKey;
    }
    // Folds a light whole, with its index: its explicit 64-byte record has no padding, so its bytes are its fields.
    private static void AddLight(ref ProbeHash hash, int index, in SdfLight light) {
        hash.Add(value: unchecked((uint)index));
        hash.Add(values: MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfLight>(reference: in light)));
    }
    // The part of a directional light a relight reads (the GPU relight's light rows and the CPU Shade): its unit direction,
    // colour, weight, bounce and whether it casts, and nothing for one that sends no light, which a capture leaves out. The
    // lighting key hashes it and a capture stores nothing else (Lighting.Lights), so a value only the views read, such as
    // the penumbra slope a sourced star's distance sets every tick, or the direction of a moon below the horizon, neither
    // recaptures the lighting nor reaches a relight. A field the relight comes to read is added here.
    private static SdfLight RelitDirectional(in SdfLight light) => (!(light.Weight > 0f) ? default : new(
        Bounce: light.Bounce,
        Color: light.Color,
        Direction: SdfLights.UnitDirection(direction: light.Direction),
        Kind: SdfLightKind.Directional,
        Param: 0f,
        Shadows: light.CastsShadow,
        Weight: light.Weight
    ));
    // The digest of the part of each directional a relight reads (RelitDirectional), by slot.
    private static ulong DirectionalsDigest(SdfLights lights) {
        var hash = ProbeHash.Create();

        for (var index = 0; (index < lights.Count); index++) {
            var light = lights[index];

            if (light.Kind == SdfLightKind.Directional) { AddLight(hash: ref hash, index: index, light: RelitDirectional(light: in light)); }
        }

        return hash.Value;
    }
    // Whether a cell lies in a window's middle: an eighth of the window, at least one cell, short of each face.
    private static bool InMiddle((int X, int Y, int Z) cell, (int X, int Y, int Z) dims, (int X, int Y, int Z) low) =>
        (Middle(cell: cell.X, dims: dims.X, low: low.X) && Middle(cell: cell.Y, dims: dims.Y, low: low.Y) && Middle(cell: cell.Z, dims: dims.Z, low: low.Z));
    private static bool Middle(int cell, int low, int dims) {
        var margin = MarginOf(dims: dims);

        return ((cell >= (low + margin)) && (cell < ((low + dims) - margin)));
    }
    // The cells along one axis of a window's band: a camera inside the window short of it keeps the window where it stands
    // (InMiddle), and a level's cache keeps the probes this far past its window (Resident).
    private static int MarginOf(int dims) => Math.Max(val1: 1, val2: (dims / 8));
    // The cells a level's cache may hold about its window: the window grown by its band on every side, so a camera that
    // moves the window back across that band finds its probes still measured. Every probe outside it is forgotten once the
    // cache holds more probes than the box has cells, which bounds the cache by the box whatever the camera has visited.
    private static ((int X, int Y, int Z) Low, (int X, int Y, int Z) High) Resident((int X, int Y, int Z) low, (int X, int Y, int Z) dims) {
        var margin = (MarginOf(dims: dims.X), MarginOf(dims: dims.Y), MarginOf(dims: dims.Z));

        return (((low.X - margin.Item1), (low.Y - margin.Item2), (low.Z - margin.Item3)), (((low.X + dims.X) + margin.Item1), ((low.Y + dims.Y) + margin.Item2), ((low.Z + dims.Z) + margin.Item3)));
    }
    private bool InWindow(int level, (int X, int Y, int Z) cell) {
        var low = m_levels[level].Low;
        var dims = m_layout.DimsOf(level: level);

        return ((cell.X >= low.X) && (cell.X < (low.X + dims.X)) && (cell.Y >= low.Y) && (cell.Y < (low.Y + dims.Y)) &&
            (cell.Z >= low.Z) && (cell.Z < (low.Z + dims.Z)));
    }
    // Each level's window's first cell, as the worker reads them outside the gate.
    // The array is never written after it is returned, so a worker may hold it while a later call replaces it; a window
    // that has not moved answers the array it answered last.
    private (int X, int Y, int Z)[] Lows() {
        var held = m_lows;
        var same = (held.Length == m_levels.Length);

        for (var level = 0; (same && (level < m_levels.Length)); level++) { same = (held[level] == m_levels[level].Low); }
        if (same) { return held; }

        var lows = new (int X, int Y, int Z)[m_levels.Length];

        for (var level = 0; (level < m_levels.Length); level++) { lows[level] = m_levels[level].Low; }
        return (m_lows = lows);
    }
    private (int X, int Y, int Z)[] m_lows = [];
    // Composes each listed cell's slot words from the cache, outside the gate, into consecutive rows of the words, and
    // keeps the cells that composed at the front of the list in the same order: the count of them. A refill and a landed
    // batch's store both write those rows under the gate once a window has not moved meanwhile.
    private int ComposeCells(List<(int Level, (int X, int Y, int Z) Cell)> cells, OwnedBuffer<uint> words) {
        var composed = 0;
        using var hold = m_blocks.Enter();

        for (var index = 0; (index < cells.Count); index++) {
            var entry = cells[index];

            if (Compose(cell: entry.Cell, level: entry.Level, words: words.AsSpan(length: SdfMeshIrradianceProbe.ProbeWords, start: (composed * SdfMeshIrradianceProbe.ProbeWords)), hold: in hold)) {
                cells[composed++] = entry;
            }
        }
        return composed;
    }
    // The slot a level's cell takes in the volume: its level's first slot plus its slot in the level's window.
    private int VolumeSlot(int level, (int X, int Y, int Z) cell) =>
        (m_layout.OffsetOf(level: level) + SlotOf(dims: m_layout.DimsOf(level: level), x: cell.X, y: cell.Y, z: cell.Z));
    // Whether a level's cell's slot holds that cell's probe.
    private bool Holds(int level, (int X, int Y, int Z) cell) =>
        m_volume.Holds(VolumeSlot(cell: cell, level: level), cell);

    private static bool Holds(ReadOnlySpan<uint> words, (int X, int Y, int Z) cell) =>
        (words[0] & SdfMeshIrradianceProbe.WrittenFlag) != 0 &&
        words[SdfMeshIrradianceProbe.CellWord] == (uint)cell.X &&
        words[SdfMeshIrradianceProbe.CellWord + 1] == (uint)cell.Y &&
        words[SdfMeshIrradianceProbe.CellWord + 2] == (uint)cell.Z;
    // A level's cell's slot words in the volume, marked changed for the level's next publication.
    private Span<uint> SlotWords(int level, (int X, int Y, int Z) cell) {
        var slot = VolumeSlot(cell: cell, level: level);

        _ = m_levels[level].Changed.Add(index: slot);
        return m_volume.Words.Slice(length: SdfMeshIrradianceProbe.ProbeWords, start: (slot * SdfMeshIrradianceProbe.ProbeWords));
    }
    // Composes a level's cached cell's slot words from its own sky shares, relit cubes, surface map and light visibility;
    // false, writing nothing, when the cache holds no probe of it. It reads the cache alone, so it runs outside the gate.
    private bool Compose(int level, (int X, int Y, int Z) cell, Span<uint> words, in ReaderEpochs<Reclaimable>.Hold hold) {
        if (!m_levels[level].Cache.TryGetValue(key: cell, value: out var probe, hold: in hold)) { return false; }
        Compose(cell: cell, probe: in probe, words: words);
        return true;
    }
    private static void Compose(in ProbeData probe, (int X, int Y, int Z) cell, Span<uint> words) {

        var sky = probe.Sky;
        Span<Vector3> empty = stackalloc Vector3[6];
        empty.Clear();
        var radiance = probe.Shading is { Device: true } ? empty : probe.Radiance;
        var skyLight = probe.Shading is { Device: true } ? empty : probe.SkyLight;

        words[0] = SdfMeshIrradianceProbe.WrittenFlag | (probe.Invalid ? SdfMeshIrradianceProbe.InvalidFlag : 0u) | ((uint)probe.Epoch & SdfMeshIrradianceProbe.EpochMask);
        words[SdfMeshIrradianceProbe.CellWord] = (uint)cell.X;
        words[SdfMeshIrradianceProbe.CellWord + 1] = (uint)cell.Y;
        words[SdfMeshIrradianceProbe.CellWord + 2] = (uint)cell.Z;
        for (var pair = 0; (pair < 3); pair++) {
            words[(SdfMeshIrradianceProbe.SkyWord + pair)] = VectorFunctions.PackHalf2x16(low: sky[(2 * pair)], high: sky[((2 * pair) + 1)]);
        }
        for (var pair = 0; (pair < 9); pair++) {
            words[(SdfMeshIrradianceProbe.RadianceWord + pair)] = VectorFunctions.PackHalf2x16(low: Channel(cube: radiance, index: (2 * pair)), high: Channel(cube: radiance, index: ((2 * pair) + 1)));
            words[(SdfMeshIrradianceProbe.SkyLightWord + pair)] = VectorFunctions.PackHalf2x16(low: Channel(cube: skyLight, index: (2 * pair)), high: Channel(cube: skyLight, index: ((2 * pair) + 1)));
        }
        // KEEP IN SYNC with sdfMeshProbeOffset.
        words[SdfMeshIrradianceProbe.OffsetWord] = VectorFunctions.PackHalf2x16(high: probe.Offset.Y, low: probe.Offset.X);
        words[(SdfMeshIrradianceProbe.OffsetWord + 1)] = VectorFunctions.PackHalf2x16(high: probe.Inside, low: probe.Offset.Z);
        probe.Depth.CopyTo(destination: words[SdfMeshIrradianceProbe.DepthWord..]);

    }
    private static float Channel(ReadOnlySpan<Vector3> cube, int index) {
        var value = cube[(index / 3)];

        return ((index % 3) switch { 0 => value.X, 1 => value.Y, _ => value.Z });
    }

    /// <summary>Returns the slot a cell's probe takes in a volume: its coordinates modulo the volume's size. KEEP IN SYNC
    /// with <c>sdfMeshIrradianceSlot</c>.</summary>
    /// <param name="x">The cell's first coordinate.</param>
    /// <param name="y">The cell's second coordinate.</param>
    /// <param name="z">The cell's third coordinate.</param>
    /// <param name="dims">The volume's probes along each axis.</param>
    /// <returns>The slot.</returns>
    public static int SlotOf(int x, int y, int z, (int X, int Y, int Z) dims) =>
        (x.FloorModulo(modulus: dims.X) + (dims.X * (y.FloorModulo(modulus: dims.Y) + (dims.Y * z.FloorModulo(modulus: dims.Z)))));

    // The state a worker reads under the gate before it lists or processes probes: with the views' floor its device reads
    // take (SdfMeshIrradianceParameters.Floor), the withdrawals made before it (Withdraw) and its lighting's era.
    private readonly record struct Snapshot(SdfMeshIrradianceScene Scene, Lighting Lighting, Layout Layout, (int X, int Y, int Z)[] Lows, int Geometry, int WindowVersion,
        (int Geometry, ChangeTree? Tree)[] Changes, ReadOnlyMemory<long> VersionTimes, int VersionBase, int Sweep, float AgeTarget, SdfDisplayDemand Demand, SdfDisplayDemand Readers,
        uint Floor, int Withdrawals, int Era, int Publication, int GeometryEvent);
    // (Snapshot.Era is the epoch era of the lighting the snapshot lists under: a result asked under it stands only while
    // it is the volume's (StartEra).)

    private Snapshot? TakeSnapshot() {
        lock (m_gate) {
            // Words that do not stand (an ended publication's, an earlier era's) take no acceptance: the worker leaves, and
            // the staging that lays the volume out again starts it.
            if (m_disposed || (m_scene is null) || (m_lighting is null) || !WindowsStand) { return null; }
            // Each array a snapshot holds is immutable and shared until its source changes, so a snapshot of unchanged
            // inputs allocates nothing.
            return new Snapshot(Changes: (m_changesSnapshot ??= [.. m_changes]), Geometry: m_geometry, Layout: m_layout, Lighting: m_lighting, Lows: Lows(), Scene: m_scene.Acquire(),
                Sweep: m_sweep, VersionBase: m_versionBase, VersionTimes: m_versionTimes, WindowVersion: m_windowVersion, AgeTarget: m_budget.Age, Demand: m_demand, Readers: m_readerDemand,
                Floor: m_floor, Withdrawals: m_withdrawals, Era: EraOf(epoch: m_lighting.Epoch), Publication: m_publication, GeometryEvent: m_geometryEvent);
        }
    }
    // Whether the windows, the layout and the geometry a worker listed its probes for still stand.
    private bool Stands(in Snapshot snapshot) =>
        ((snapshot.Geometry == m_geometry) && (snapshot.WindowVersion == m_windowVersion) && (snapshot.Layout == m_layout));
    // Whether everything a drain's light is a function of (DrainKey) still stands as the drain snapshot it, on a volume
    // not disposed: the one test a drain's every batch and its record of what it drained pass.
    // Whether what a job asked under `publication` and lit in `era` would be accepted into still stands (m_publication,
    // the era, and the volume's words made for both): the one test Accept and every reader of a device answer pass. Under
    // the gate.
    private bool PublicationStands(int publication, int era) => ((publication == m_publication) && (era == m_era) && (m_volume.Era == era) && (m_volume.Publication == publication));
    private bool DrainStands(in Snapshot snapshot) => (!m_disposed && Stands(snapshot: in snapshot) && snapshot.Readers == m_readerDemand &&
        (snapshot.Lighting.Version == m_lightingVersion) && (snapshot.Publication == m_publication));
    // The background worker. Stable lighting takes whole-window bounce sweeps; changing lighting interleaves coarse
    // phases, with overdue probes forced. Its list holds trace demand, then the relights in order of overdue, lighting
    // stale, relative age, view/change weight and spatial bands, each probe reading the volume about its hits as it
    // stands. The worker shares its time evenly between the traces and the relights that are overdue or lighting-stale
    // (Next), so a lighting change is relit while a window's first fill still traces, and takes the other relights once
    // the traces are done; another sweep starts while any probe of it moved past the convergence bound or was relit under
    // a lighting since replaced, so a change anywhere in what a probe reads wakes it through the next sweep, and the
    // iteration stops only when a whole sweep under unchanged inputs moved nothing (or after MaxSweeps). The worker works
    // through its list a batch at a time while the frames' budget grants it, taking the latest lighting for each batch,
    // and lists again once the lighting changes; it returns once the budget is spent (a probe whose trace the budget
    // cannot fund waits for the next grant), when a lighting-converged frame asks it to yield, or once nothing is left to
    // do.
    private void Work() {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = BackgroundWorkers };

        while (true) {
            lock (m_gate) {
                if (m_yield) { return; }
                m_drainFill = false;
            }
            if (TakeSnapshot() is not { } snapshot) { return; }
            using var sceneBorrow = snapshot.Scene;
            var candidates = m_candidates;

            // A list the budget interrupted resumes where it stopped while its geometry, windows, sweep and lighting
            // stand: listing and ordering a window's probes is itself work a frame's grant should not repeat, but a list
            // made under replaced lighting holds none of the probes it left stale.
            if (!m_listed || m_listReaders != snapshot.Readers || (m_listGeometry != snapshot.Geometry) || (m_listWindow != snapshot.WindowVersion) || (m_listLayout != snapshot.Layout) ||
                (m_listSweep != snapshot.Sweep) || (m_listLighting != snapshot.Lighting.Version) || (m_listPublication != snapshot.Publication) ||
                m_listAgeTarget != snapshot.AgeTarget) {
                bool stale;

                BeginUnit();
                try { stale = List(all: false, candidates: candidates, snapshot: snapshot); } finally { EndUnit(); }

                lock (m_gate) {
                    if (!Stands(snapshot: in snapshot) || snapshot.Readers != m_readerDemand || snapshot.AgeTarget != m_budget.Age ||
                        snapshot.Sweep != m_sweep || snapshot.Publication != m_publication) { continue; }
                    m_nextLightCheck = m_listingLightCheck;
                    if (candidates.Count == 0) {
                        m_readersFilled = true;
                        m_listed = false;
                        NoteSeenRelights(cursor: 0, end: 0);
                        // A fill's relights refine corrections the bounce already converged under; they never start a sweep,
                        // which would owe every probe a relight.
                        if (m_fillList) { m_sweepMoved = false; }
                        if (!m_fillList && (stale || m_sweepMoved || (snapshot.Lighting.Version != m_lightingVersion))) {
                            // A partial interleaved sweep cannot certify bounce convergence or spend a full-sweep limit.
                            if (m_interleaving || (m_sweepsSince < MaxSweeps)) {
                                m_sweep++;
                                if (!m_interleaving) { m_sweepsSince++; }
                                m_sweepMoved = false;
                                continue;
                            }
                            if (!m_unconvergedReported) {
                                m_unconvergedReported = true;
                                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] unconverged sweeps={m_sweepsSince}: the bounce still moved past its bound; the volume stops until its inputs change"));
                            }
                        }
                        m_owed = false;
                        m_traceOwed = false;
                        if (m_fillList) { m_historyOwed = false; }
                        ClearDebt(in snapshot);
                        PayGeometry(serial: snapshot.GeometryEvent);
                        Report(snapshot: in snapshot);
                        return;
                    }
                    // A check (ClassifyHits) may still turn into a trace (SelectBatch): a listing that holds one pays its
                    // geometry only once a later listing finds nothing owed.
                    m_listChecks = candidates.Exists(match: static candidate => candidate.ValidateHits);
                    if (!candidates[0].Trace && !m_listChecks) {
                        m_traceOwed = false;
                        // Every cell a reader can read holds a probe traced against this geometry (a listing puts traces
                        // first), so what stays unwritten no reader reads. A lighting that moves never lets a listing come
                        // up empty, so this, not the empty listing alone, is what clears the unwritten term under motion.
                        m_readersFilled = true;
                        PayGeometry(serial: snapshot.GeometryEvent);
                    }
                }
                m_refusedRows = 0L;
                m_listed = true;
                m_listPublication = snapshot.Publication;
                m_listReaders = snapshot.Readers;
                m_listGeometry = snapshot.Geometry;
                m_listWindow = snapshot.WindowVersion;
                m_listLayout = snapshot.Layout;
                m_listSweep = snapshot.Sweep;
                m_listLighting = snapshot.Lighting.Version;
                m_listAgeTarget = snapshot.AgeTarget;
                m_listTraces = 0;
                while ((m_listTraces < candidates.Count) && candidates[m_listTraces].Trace) { m_listTraces++; }
                m_listUrgent = m_listTraces;
                while ((m_listUrgent < candidates.Count) && (candidates[m_listUrgent].Seen || candidates[m_listUrgent].ValidateHits || candidates[m_listUrgent].Overdue || candidates[m_listUrgent].Stale)) { m_listUrgent++; }
                var seen = m_listTraces;
                while ((seen < candidates.Count) && candidates[seen].Seen) { seen++; }
                m_listTraceCursor = 0;
                m_listRelightCursor = m_listTraces;
                NoteSeenRelights(cursor: m_listRelightCursor, end: seen);
                m_listTraceTicks = 0L;
                m_listRelightTicks = 0L;
                ListDebt(candidates: candidates, traces: m_listTraces, snapshot: in snapshot);
            }

            var faulted = false;
            bool leave;

            // The list's relights go to the device several batches ahead of their landing (Batch), and every one waiting
            // lands before the worker lists again or leaves (FinishAhead).
            try { leave = WorkList(candidates: candidates, parallel: parallel, snapshot: in snapshot); } catch {
                faulted = true;
                throw;
            } finally {
                FinishAhead(faulted: faulted);
            }
            if (leave) { return; }
            m_listed = false;
            NoteSeenRelights(cursor: 0, end: 0);
        }
    }
    // Works through the worker's list a batch at a time while the frames' budget grants it (Work). Answers whether the
    // worker leaves: it yields, or what is left waits for the next grant; false when the list is done or no longer stands,
    // so the worker lists again.
    private bool WorkList(List<Candidate> candidates, ParallelOptions parallel, in Snapshot snapshot) {
        while (true) {
            Lighting lighting;
            int index;
            int take;
            bool trace;

            LandForInstall();
            lock (m_gate) {
                if (m_disposed || snapshot.Readers != m_readerDemand || snapshot.AgeTarget != m_budget.Age ||
                    !Stands(snapshot: in snapshot) || snapshot.Publication != m_publication) { return false; }
                if (m_yield) {
                    m_listed = false;
                    NoteSeenRelights(cursor: 0, end: 0);
                    return true;
                }
                lighting = m_lighting!;

                // A part's whole probes of credit; a part probe waits for the next grant. An arriving volume spends no
                // credit: the per-frame counts bound what a settled volume's upkeep takes from frames, and an arrival's
                // work is metered by the GPU time the frame leaves idle instead (OwesFirstLightOf), as a drain's is by
                // its frame's wait.
                var traceCredits = (((m_budget.TracePerFrame > 0) && !m_arriving) ? ((long)m_traceCredits) : long.MaxValue);
                var relightCredits = (((m_budget.RelightPerFrame > 0) && !m_arriving) ? ((long)m_relightCredits) : long.MaxValue);
                var traces = ((m_listTraceCursor < m_listTraces) && (traceCredits > 0));
                var relights = ((m_listRelightCursor < candidates.Count) && (relightCredits > 0));

                if (!traces && !relights) {
                    // Both parts are done, or what is left waits for the next grant, where the list resumes.
                    return !((m_listTraceCursor >= m_listTraces) && (m_listRelightCursor >= candidates.Count));
                }
                // A relight the share does not take yet waits behind the traces: one overdue or lighting-stale takes
                // half the worker's time while traces are owed, and any other follows them.
                trace = traces && (!relights || ((m_listRelightCursor >= m_listUrgent) ? true : (m_listTraceTicks <= m_listRelightTicks)));
                if (!trace && (m_listRelightCursor >= m_listUrgent) && (m_listTraceCursor < m_listTraces)) { return true; }
                index = (trace ? m_listTraceCursor : m_listRelightCursor);

                var end = (trace ? m_listTraces : candidates.Count);
                var credits = (trace ? traceCredits : relightCredits);

                take = 0;
                var most = ((trace && !m_bakeSettled) ? BatchProbes : DrainBatchProbes);

                while (((index + take) < end) && (take < most) && (take < credits)) { take++; }
                // A trace adds its cell to its level's cache: the batch is begun only once each level has room for the
                // cells it would add, so no trace is spent on a row the cache then refuses. A level without it leaves its
                // demand with the upkeep, and the list resumes here at the next grant.
                if (trace && !RoomFor(candidates: candidates, count: take, first: index)) { return true; }
                if (!m_arriving && trace && (m_budget.TracePerFrame > 0)) {
                    m_traceCredits -= take;
                } else if (!m_arriving && !trace && (m_budget.RelightPerFrame > 0)) {
                    m_relightCredits -= take;
                }
            }

            var began = Stopwatch.GetTimestamp();

            // A relight batch publishes the relight cursor as it lands (EndBatch), so the views stay owed what has not.
            Batch(ahead: !trace, candidates: candidates, count: take, first: index, lighting: lighting, parallel: parallel, pass: -1, seen: !trace, snapshot: in snapshot);
            if (trace) {
                m_listTraceCursor += take;
                m_listTraceTicks += (Stopwatch.GetTimestamp() - began);
                // The list's traces have all landed, each accepted (no row of the listing refused), and no check can still
                // become a trace: every geometry event it was listed under is paid, unless a refill is owed (PayGeometry).
                if (m_listTraceCursor >= m_listTraces) {
                    lock (m_gate) {
                        if (Stands(snapshot: in snapshot) && snapshot.Readers == m_readerDemand && snapshot.Publication == m_publication &&
                            !m_listChecks && m_refusedRows == 0L) { PayGeometry(serial: snapshot.GeometryEvent); }
                    }
                }
            } else {
                m_listRelightCursor += take;
                m_listRelightTicks += (Stopwatch.GetTimestamp() - began);
            }
            PublishDebt();
        }
    }
    // Whether each level's probe cache has room for the cells a run of the list would add to it: the run's traces of cells
    // the cache would take a place for (ProbeCache.Adds), the one rule its write admits by (TrySet), so a retrace of a
    // held cell asks no room. A level without room is left its demand (ProbeCache.Request) and the upkeep is started, so
    // the room is made while the worker is away. Under the gate.
    private bool RoomFor(List<Candidate> candidates, int first, int count) {
        Span<int> adds = stackalloc int[SdfMeshIrradianceProbe.Levels];
        var room = true;

        for (var index = first; (index < (first + count)); index++) {
            var candidate = candidates[index];

            if (candidate.Trace && m_levels[candidate.Level].Cache.Adds(key: candidate.Cell)) { adds[candidate.Level]++; }
        }
        for (var level = 0; (level < adds.Length); level++) {
            if (m_levels[level].Cache.Request(count: adds[level])) { continue; }
            room = false;
            Counters.Count(kind: CacheRoomRefused);
        }
        if (!room) { OweUpkeep(); }
        return room;
    }
    // The span of the worker's list that holds the probes the views are owed after a lighting jump (Candidate.Seen, ordered
    // first among the relights), and the relight cursor within it; written by the worker alone.
    private int m_seenRelightCursor;
    private int m_seenRelightEnd;
    private void NoteSeenRelights(int cursor, int end) {
        Volatile.Write(location: ref m_seenRelightEnd, value: end);
        Volatile.Write(location: ref m_seenRelightCursor, value: cursor);
    }
    /// <summary>Gets whether the volume owes its views probes they see that a lighting jump left showing the light before
    /// it: a clock scrubbed or jumped, a lamp a rule switches, a light an author edits. The probe service then takes the
    /// budget's owed allowance for them, as for a view's first light (<see cref="OwesFirstLight"/>), until the worker has
    /// relit every such probe, so what the camera sees relights within frames and the rest follows on the age budget.
    /// Safe to read from any thread.</summary>
    public bool OwesSeenRelight => (Volatile.Read(location: ref m_seenRelightCursor) < Volatile.Read(location: ref m_seenRelightEnd));
    /// <summary>Gets whether the volume owes its views light they show wrongly or not at all: their first light
    /// (<see cref="OwesFirstLight"/>) or the probes a lighting jump left stale (<see cref="OwesSeenRelight"/>).</summary>
    public bool OwesViews => (OwesFirstLight || OwesSeenRelight);
    // A lighting-converged frame's work: every probe of the windows traced against the current geometry where it is not already,
    // then the whole window relit from no bounce, each later pass relighting every probe from the bounce the one before
    // left, until a whole pass moves no probe past the convergence bound (or MaxSweeps passes), so the light it renders
    // is a function of its scene, lighting and windows alone and never of the bounce earlier frames left in the cache.
    // The drain keeps the geometry, lighting, windows, layout and publication it snapshot as it started. When any of them
    // changes it stops at its next batch and records nothing drained, so the next converging frame drains again from the
    // new ones; that drain's first pass relights from no bounce, so nothing this one landed reaches its light.
    //
    // Invariant: a drain certifies its key only once every row every pass listed was accepted and the device shows every
    // generation it accepted. Enforced by counting, not by naming the ways a row can go missing: Accept is the one door a
    // row is accepted through, and every row a batch held that did not pass it is counted (m_refusedRows, NoteRefused),
    // whatever refused it; a pass with one counted stops before it prunes or keys anything. Each pass ends only after
    // its publish steps completed (FinishAhead), and throws where one was lost.
    // A drain that stops for room does not spin: it stops before it relights anything where a level's cache lacks room
    // for the cells the listing adds (RoomFor), the demand it leaves stands until the upkeep has published a table that
    // holds it (ProbeCache), and the drain waits for that upkeep before it returns.
    private void Drain() {
        if (TakeSnapshot() is not { } snapshot) { return; }
        using var sceneBorrow = snapshot.Scene;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = DrainWorkers };
        var candidates = m_candidates;

        m_listed = false;
        NoteSeenRelights(cursor: 0, end: 0);

        BeginUnit();
        try { _ = List(all: true, candidates: candidates, snapshot: snapshot); } finally { EndUnit(); }
        var filling = false;
        var fillPasses = 0;
        bool room;

        lock (m_gate) { room = RoomFor(candidates: candidates, count: candidates.Count, first: 0); }
        if (!room) {
            AwaitRoom();
            return;
        }
        // The probes with no front hit, set aside after the first pass for the fill passes (m_restingCandidates), and
        // whether the last pass left a correction history young.
        var resting = m_restingCandidates;
        var young = true;

        resting.Clear();
        for (var pass = 0; (filling ? (fillPasses < SdfMeshProbeRelight.HistoryLimit) : (pass < MaxSweeps)); pass++) {
            bool moved;

            m_refusedRows = 0L;
            lock (m_gate) {
                m_sweepMoved = false;
                m_sweepYoung = false;
                m_drainFill = filling;
                (m_drainPass, m_drainDone, m_drainTotal) = (pass, 0, candidates.Count);
            }
            // A pass's batches go to the device ahead of their landing (Batch), and every one lands before the pass ends.
            var faulted = false;

            try {
                for (var index = 0; (index < candidates.Count); index += DrainBatchProbes) {
                    LandForInstall();
                    lock (m_gate) {
                        if (!DrainStands(snapshot: in snapshot)) { return; }
                        m_drainDone = index;
                    }
                    Batch(ahead: true, candidates: candidates, count: Math.Min(val1: DrainBatchProbes, val2: (candidates.Count - index)), first: index, lighting: snapshot.Lighting, parallel: parallel, pass: pass, snapshot: in snapshot);
                }
            } catch {
                faulted = true;
                throw;
            } finally {
                FinishAhead(faulted: faulted);
            }
            // A pass that accepted fewer rows than it listed certifies nothing: the drain stops before it prunes or keys
            // anything, waits for the upkeep where a cache refused a row for room, and the volume stays owed, so the next
            // drain lists every cell again and a cold drain lights what a warm one would.
            if (m_refusedRows != 0L) {
                AwaitRoom();
                return;
            }
            // A probe with no front hit reads no neighbour, so its first pass already computed its bounce: the bounce passes
            // skip it, and the fill passes take it with the rest (resting) where its history is young. An invalid probe
            // takes no relight.
            if (pass == 0) {
                var hold = m_blocks.Enter();

                try {
                    var kept = 0;

                    for (var index = 0; (index < candidates.Count); index++) {
                        var candidate = (candidates[index] with { Trace = false });

                        if (!m_levels[candidate.Level].Cache.TryGetValue(candidate.Cell, out var probe, hold: in hold)) { continue; }
                        if (probe.ReceivesSurface) {
                            candidates[kept++] = candidate;
                        } else if (Young(probe: in probe)) {
                            resting.Add(item: candidate);
                        }
                    }
                    candidates.RemoveRange(index: kept, count: (candidates.Count - kept));
                } finally {
                    hold.Dispose();
                }
            }
            lock (m_gate) { (moved, young) = (m_sweepMoved, m_sweepYoung); }
            if (filling) { fillPasses++; }
            // A drained frame's light carries full correction histories: once the bounce has converged without sampling
            // (or reached MaxSweeps, or holds no probe to move), the drain's further passes fill them, the resting probes'
            // included, and a fill pass's corrections never restart the bounce.
            if (filling || (candidates.Count == 0) || !(snapshot.Lighting.Feedback && snapshot.Layout.Bounce) || ((pass > 0) && !moved) || (pass == (MaxSweeps - 1))) {
                if (!filling) {
                    young |= (resting.Count > 0);
                    candidates.AddRange(collection: resting);
                    resting.Clear();
                    // Back in the drain's one order, which the fill passes' batches read each other by.
                    candidates.Sort(comparison: CompareDrainOrder);
                }
                if (!young || (candidates.Count == 0)) { break; }
                filling = true;
            }
        }
        lock (m_gate) {
            m_sweepMoved = false;
            if (!DrainStands(snapshot: in snapshot)) { return; }
            m_drained = DrainKey();
            // The drain lit every probe of the windows and filled every history its passes could: what the last pass left
            // young is all the fill owes, and every cell a reader can read is written.
            m_historyOwed = young;
            m_readersFilled = true;
            m_nextLightCheck = 0;
            m_owed = false;
            m_traceOwed = false;
            BeginDebt();
            ClearDebt(in snapshot);
            PayGeometry(serial: snapshot.GeometryEvent);
            Report(snapshot: in snapshot);
        }
    }
    // Starts the caches' upkeep where one owes work and waits it out: a drain that stopped for room returns only once the
    // upkeep has answered the demand it left, so the drain that follows finds the room or a new demand, never the same
    // refusal. The upkeep waits on no worker and no device, and its own fault is reported where the volume reads its
    // task. On the drain's worker, outside the gate.
    private void AwaitRoom() {
        Task? upkeep;

        lock (m_gate) {
            OweUpkeep();
            upkeep = (m_upkeepRunning ? m_cacheUpkeep : null);
        }
        try { upkeep?.Wait(); } catch (AggregateException) { }
    }
    private void Report(in Snapshot snapshot) {
        if (m_reported) { return; }

        var probes = 0;

        foreach (var level in m_levels) { probes += level.Cache.Count; }
        m_reported = true;
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] done probes={probes} traced={m_traced} relit={m_relit} rays={m_rays} triangles={snapshot.Scene.TriangleCount} lights={snapshot.Lighting.Points.Length} owed-by={m_owedBy} seconds={m_clock.Elapsed.TotalSeconds:0.000}"));
    }
    // Lists eligible probes, every one for a drain. The shared order puts trace demand first, then the probes the views
    // are owed after a lighting jump (Candidate.Seen), then relight age relative to its bound with view/change weights,
    // level, capture age and Morton bands. Returns whether lighting or a
    // deferred phase still owes work, preventing a partial sweep from declaring convergence.
    private bool List(in Snapshot snapshot, bool all, List<Candidate> candidates) {
        // Keep one phase for the entire sweep. An empty listing or a later lighting capture must not fill
        // the deferred coarse phases before the finest level can begin its next sweep.
        if (all) {
            m_selectionSweep = 0;
            m_selectionLighting = snapshot.Lighting.Version;
            m_interleaving = false;
        } else if (m_selectionSweep != snapshot.Sweep) {
            m_interleaving = (m_selectionLighting != snapshot.Lighting.Version);
            m_selectionLighting = snapshot.Lighting.Version;
            m_selectionSweep = snapshot.Sweep;
        } else if (m_selectionLighting != snapshot.Lighting.Version) {
            // Lighting replaced within a sweep makes its stale probes due at once, the coarse levels by phase; the sweep
            // keeps the lighting it started under, so the next one interleaves too.
            m_interleaving = true;
        }
        var interleave = m_interleaving;
        lock (m_gate) { m_fillList = (!all && !m_owed); }
        m_inputChanges.Clear();
        m_listingLightCheck = 0;

        m_listDeferred = 0;
        BeginDebt();
        var stale = false;
        var layout = snapshot.Layout;
        var lighting = snapshot.Lighting;
        // On the device a probe's hits live in the hit cache, usable only while it owns its slot, and a check is answered
        // by the batch's device selection (SelectBatch); on the CPU they live in the probe's block and a check is answered
        // here (Affected).
        var device = (GpuTrace is not null);
        // The hold opens before the words are taken, so a replacement cannot free them while this list reads them.
        using var hold = m_blocks.Enter();
        VolumeWords records;
        lock (m_gate) {
            if (!Stands(snapshot)) { throw new OperationCanceledException(); }
            records = m_volume;
        }
        if (device) {
            FitGpuHits(layout: layout, publication: snapshot.Publication);
            TrimGpuHits(layout: layout, lows: snapshot.Lows);
        }
        var now = Time.GetTimestamp();
        var placements = 0;
        var untouched = 0;

        candidates.Clear();
        for (var level = layout.Finest; (level < m_levels.Length); level++) {
            var cache = m_levels[level].Cache;
            var low = snapshot.Lows[level];
            var dims = layout.DimsOf(level: level);
            var spacing = layout.SpacingOf(level: level);
            var bound = SdfMeshProbeRelight.AgeBoundOf(level: level, target: snapshot.AgeTarget);

            for (var z = low.Z; (z < (low.Z + dims.Z)); z++) {
                for (var y = low.Y; (y < (low.Y + dims.Y)); y++) {
                    for (var x = low.X; (x < (low.X + dims.X)); x++) {
                        var present = cache.TryGetValue(key: (x, y, z), value: out var probe, hold: in hold);
                        var written = records.Holds(slot: (layout.OffsetOf(level) + SlotOf(x, y, z, dims)), cell: (x, y, z));
                        // On the device only a probe published into the current slot can carry its hits into a relight; on
                        // the CPU its block holds them whether or not its record is written.
                        var usable = (present && (!device || (written && m_hitOwners.TryGetValue(key: (level, (x, y, z)), value: out var owner) && (owner.Token == probe.GpuToken))));
                        var center = (new Vector3(x: (x + 0.5f), y: (y + 0.5f), z: (z + 0.5f)) * spacing);
                        var change = ChangeOf(in probe, lighting, spacing, center, snapshot.Scene, m_inputChanges);
                        var current = (change == InputChange.None);
                        var age = ((!present || current) ? 0 : (float)Time.GetElapsedTime(StaleSince(lighting: probe.Lighting, snapshot: in snapshot), now).TotalSeconds);
                        var (visible, read) = Readable(cell: (x, y, z), center: center, level: level, snapshot: in snapshot, spacing: spacing);
                        var deadline = (read ? DeadlineOf(changed: !current, level: level, lighting: probe.Lighting, present: present, snapshot: in snapshot) : long.MaxValue);
                        var required = (!usable || !written || (probe.Geometry != snapshot.Geometry));
                        var owed = (!all && OwedAfterJump(center: center, present: present, probe: in probe, snapshot: in snapshot, spacing: spacing));
                        if (!required && !owed && !OwesRelight(in probe, change, in snapshot, all, interleave, level, age, bound, ProbePhase(x, y, z), now, ref stale)) {
                            NoteDeferred(deadline: deadline);
                            continue;
                        }
                        if (DefersUnread(all: all, read: read)) { continue; }
                        var (trace, check) = ClassifyHits(center: center, placements: ref placements, probe: in probe, snapshot: in snapshot, spacing: spacing, untouched: ref untouched, usable: usable);
                        if (check && !device) {
                            trace = Affected(cell: (x, y, z), layout: layout, probe: in probe, snapshot: in snapshot, spacing: spacing);
                            check = false;
                        }
                        var priority = ProbePriority((x, y, z), low, center, snapshot.Demand, spacing);
                        candidates.Add(item: new Candidate(Cell: (x, y, z), Band: priority.Band, Morton: priority.Morton, Level: level, LitAt: (present ? probe.LitAt : 0L), Trace: trace,
                            ValidateHits: check, Overdue: ((bound > 0) && (age >= bound)), Stale: (present && !current), Urgency: AgePriority(age, bound, visible, probe.Moved),
                            Visible: visible, Seen: owed, Unread: !read, Deadline: deadline));
                    }
                }
            }
        }
        Counters.Add(kind: ChangedPlacements, amount: placements);
        Counters.Add(kind: UnchangedReach, amount: untouched);
        OrderCandidates(all: all, candidates: candidates);
        return stale;
    }
    // Classifies a listed cell's hits before anything is charged for it: a trace where it has no hits it can use, or a
    // change since its geometry meets the region its placement searches; a relight where its hits are current, or no
    // change since reaches their recorded reach; otherwise a check, which asks whether a change meets one of its rays
    // before its recorded hit (Affected on the CPU, the batch's device selection on the device, priced as a relight until
    // it answers).
    private static (bool Trace, bool Check) ClassifyHits(bool usable, in ProbeData probe, Vector3 center, Vector3 spacing, in Snapshot snapshot, ref int placements, ref int untouched) {
        if (!usable) { return (true, false); }
        if (probe.Geometry == snapshot.Geometry) { return (false, false); }

        var placement = ((1.5f * spacing) + new Vector3(value: SdfMeshIrradianceProbe.Clearance));

        if (MeetsChange(changes: snapshot.Changes, high: (center + placement), low: (center - placement), since: probe.Geometry)) {
            placements++;
            return (true, false);
        }

        var origin = (center + probe.Offset);
        var reach = new Vector3(value: Extended(reach: probe.Reach));

        if (!MeetsChange(changes: snapshot.Changes, high: (origin + reach), low: (origin - reach), since: probe.Geometry)) {
            untouched++;
            return (false, false);
        }
        return (false, true);
    }
    private void OrderCandidates(List<Candidate> candidates, bool all) {
        Counters.Add(kind: UnreadDeferred, amount: m_listDeferred);
        m_listDeferred = 0;
        // A drain's order is a function of its windows alone (level, then Morton order relative to the window's low), never
        // of the camera's place within them: within a pass a batch reads the batches before it, so the order is part of
        // the light, and its key (DrainKey) holds the windows but not the camera.
        if (all) {
            candidates.Sort(comparison: CompareDrainOrder);
            return;
        }
        candidates.Sort(comparison: static (a, b) => {
            if (a.Trace != b.Trace) { return a.Trace ? -1 : 1; }
            if (a.Trace && a.Visible != b.Visible) { return a.Visible ? -1 : 1; }
            if (!a.Trace) {
                if (a.Seen != b.Seen) { return a.Seen ? -1 : 1; }
                // A check (ClassifyHits) shows light from before a change near it: it goes ahead of other relights.
                if (a.ValidateHits != b.ValidateHits) { return a.ValidateHits ? -1 : 1; }
                if (a.Overdue != b.Overdue) { return a.Overdue ? -1 : 1; }
                if (a.Stale != b.Stale) { return a.Stale ? -1 : 1; }
                if (a.Urgency != b.Urgency) { return b.Urgency.CompareTo(a.Urgency); }
                if (!a.Overdue && a.Visible != b.Visible) { return a.Visible ? -1 : 1; }
            }
            if (a.Level != b.Level) { return a.Level.CompareTo(b.Level); }
            if (!a.Trace && a.LitAt != b.LitAt) { return a.LitAt.CompareTo(b.LitAt); }
            return CompareSpatial(a, b);
        });
    }
    private static int AgePriority(float age, float bound, bool inView, bool changed) {
        var relative = ((bound > 0) ? (age / bound) : age);
        // Overdue probes ignore view/change weights. Below the bound these weights only reorder work; none retires.
        var weight = (((bound > 0) && (age >= bound)) ? 1 : ((inView ? 1 : .25f) * (changed ? 1.25f : 1)));

        return ((int)Math.Clamp(Math.Floor(d: ((((double)relative) * weight) * 8)), 0, int.MaxValue));
    }
    // Whether a view shows a probe, and whether a reader can read it (HasReceiver).
    // Invariant: the readiness verdict judges exactly the probes the worker relights outside a drain: a listing gives a
    // deadline (DeadlineOf) only to a probe a reader can read, since it relights no other (DefersUnread), whose age grows
    // with the wall clock until a reader comes and would call the volume behind while every probe a view reads is within
    // its bound. The listing (List) decides readability here.
    private static (bool Visible, bool Read) Readable(in Snapshot snapshot, int level, (int X, int Y, int Z) cell, Vector3 center, Vector3 spacing) {
        var visible = InAnyView(center: center, reach: 0f, snapshot: in snapshot, spacing: spacing);

        return (visible, HasReceiver(visible: visible, level: level, cell: cell, center: center, spacing: spacing, snapshot: in snapshot));
    }
    // Whether a listing passes over a probe owed work because no reader can read it: never in a drain, which lights every
    // probe, and otherwise counted (UnreadDeferred, added once a listing as it is ordered). A reader coming back lists it
    // again, overdue, ahead of the rest.
    private bool DefersUnread(bool all, bool read) {
        if (all || read) { return false; }
        m_listDeferred++;
        return true;
    }
    // The owed probes the latest listing passed over because no reader can read them (DefersUnread); the worker's alone.
    private int m_listDeferred;
    private static int ProbePhase(int x, int y, int z) => (x & 1) | ((y & 1) << 1) | ((z & 1) << 2);
    private static int CompareSpatial(Candidate a, Candidate b) => ((a.Band != b.Band) ? a.Band.CompareTo(value: b.Band) : a.Morton.CompareTo(value: b.Morton));
    // A drain's order: level, then Morton order relative to the window's low, a function of the windows alone.
    private static int CompareDrainOrder(Candidate a, Candidate b) => ((a.Level != b.Level) ? a.Level.CompareTo(value: b.Level) : a.Morton.CompareTo(value: b.Morton));
    // Eight-cell radial bands retain near-first demand while adjacent probes share hierarchy cache lines.
    // Relative window coordinates avoid signed-cell wrap at zero; the existing Maths interleave supplies Morton order.
    private static (int Band, uint Morton) ProbePriority((int X, int Y, int Z) cell, (int X, int Y, int Z) low, Vector3 center, SdfDisplayDemand demand, Vector3 spacing) {
        var nearest = float.PositiveInfinity;
        foreach (var observer in demand.Observers) {
            nearest = MathF.Min(nearest, ((center - observer.Camera.Position) / spacing).LengthSquared());
        }
        return ((int)(MathF.Sqrt(nearest) / 8), BinaryIntegerFunctions.BitwiseTriple<uint, uint>(second: ((uint)(cell.Y - low.Y)), third: ((uint)(cell.Z - low.Z)), value: ((uint)(cell.X - low.X))));
    }
    // When a probe's lighting went stale: the capture of the version after its own, or the oldest capture remembered.
    private long StaleSince(int lighting, in Snapshot snapshot) => StaleSince(lighting: lighting, versionBase: snapshot.VersionBase, versionTimes: snapshot.VersionTimes);
    private long StaleSince(int lighting, int versionBase, ReadOnlyMemory<long> versionTimes) {
        var index = ((lighting + 1) - versionBase);

        return ((versionTimes.Length == 0) ? Time.GetTimestamp() : versionTimes.Span[Math.Clamp(value: index, min: 0, max: (versionTimes.Length - 1))]);
    }
    // Traces and relights one batch of the listed probes on the pool, then lands it. The batch reads the cache as it stood
    // before the batch, so its probes' bounce does not depend on the order the pool runs them in. A pass of zero or more
    // is a drain's: zero relights with no bounce. Its results become the record only through Accept, row by row. The batch
    // is a trace unit (BeginUnit) until it ends (EndBatch), so no scene is installed under a relight still queued.
    // With `ahead`, a batch that traces nothing and relights on the device lands later (m_ahead, LandAhead): the worker lists
    // and submits the next batches of the same listing while its relight is in flight, keeping up to RelightsAhead of them
    // on the device, so a relight's round trip through the probe service overlaps the next batches' instead of pacing them.
    // Invariant: a batch whose landing waits shares nothing it writes with the batches built while it waits. Its probes are
    // its own cells of one listing, since its caller lands every waiting batch before it lists again (FinishAhead) and
    // passes `ahead` only for the relights of one listing; it traces nothing, since a batch that traces lands every waiting
    // batch first (BatchHeld), a trace moving the hit cache's owners; every array its relight reads until it lands is its
    // own (BatchState); and on the device its relight writes a stage of its own, which no later batch is begun into before
    // its publish step is submitted (EndBatch follows Accept). This method is the one door: m_ahead is filled only here.
    // Invariant: what a batch's relight reads of the device's volume is a function of the batches begun before it alone.
    // A batch is landed, and its publish step begun, only at fixed points of the worker's own order (here, once more than
    // RelightsAhead wait; before a batch that traces; as a listing or a pass ends; and where a scene waits to install,
    // which ends a drain), never because an answer happened to arrive, and the probe service runs each call's parts
    // after exactly the calls begun before it (SdfMeshProbeGpuWork.Begin). So within a drain's pass a batch reads the
    // steps of the batches that had landed when it was begun, the same ones in every run.
    // With `seen`, the batch's end moves the relight cursor of the probes the views are owed (m_seenRelightCursor) past it.
    private void Batch(List<Candidate> candidates, int first, int count, Lighting lighting, ParallelOptions parallel, int pass, in Snapshot snapshot, bool ahead = false, bool seen = false) {
        if (!ahead) { LandAhead(keep: 0); }
        // The words of blocks no reader can still reach go back to the pool before this batch rents its own.
        _ = m_blocks.Reclaim(release: static item => item.Reclaim());

        var batch = (m_freeBatches.TryPop(out var free) ? free : new BatchState(index: m_batchesMade++));
        var deferred = false;

        (batch.Candidates, batch.First, batch.Count, batch.Pass, batch.Snapshot, batch.Seen, batch.Era) = (candidates, first, count, pass, snapshot, seen, EraOf(epoch: lighting.Epoch));
        batch.Deadline = long.MaxValue;
        for (var index = first; (index < (first + count)); index++) { batch.Deadline = Math.Min(val1: batch.Deadline, val2: candidates[index].Deadline); }
        BeginUnit();
        batch.Hold = m_blocks.Enter();
        try {
            deferred = BatchHeld(ahead: (ahead && (GpuTrace is not null)), batch: batch, lighting: lighting, parallel: parallel);
        } finally {
            if (!deferred) { EndBatch(batch: batch); }
        }
        if (!deferred) { return; }
        // The queue holds its most from the start, so this allocates nothing; a batch it could not take still ends.
        try {
            m_ahead.Enqueue(item: batch);
        } catch {
            EndBatch(batch: batch);
            throw;
        }
        LandAhead(keep: RelightsAhead);
    }
    // Lands every batch that waits on the device while a scene waits for the worker's units to end (m_pendingInstall,
    // EndUnit): the batches waiting hold their units until they land, so without this the scene would wait the whole
    // listing out rather than installing between two batches, where the worker's next check finds its list no longer
    // standing and lists again under the new geometry.
    private void LandForInstall() {
        if (m_ahead.Count == 0) { return; }

        bool waits;

        lock (m_gate) { waits = (m_pendingInstall is not null); }
        if (waits) { LandAhead(keep: 0); }
    }
    // Lands the oldest batches whose relight is on the device until at most `keep` wait: each waits out its relight and
    // lands as a batch that did not wait does. Every batch dequeued ends (EndBatch), whatever its landing throws.
    private void LandAhead(int keep) {
        while (m_ahead.Count > keep) {
            var batch = m_ahead.Dequeue();

            try { LandRelit(batch: batch); } finally {
                EndBatch(batch: batch);
                PublishDebt();
            }
        }
    }
    // Lands every batch still waiting as the worker leaves a listing, waits out the publish steps it began, and gives back
    // the GPU answers' arrays its batches' selections, traces, relights and steps reused, so a volume whose lighting has
    // settled holds none. So the worker leaves a listing only once the device shows everything it accepted, or the
    // publication that held it has ended. When the worker leaves on a failure, or a landing here fails, each batch left
    // waits out its relight and lands if it can, each step is waited out, and the failure that is leaving stands.
    private void FinishAhead(bool faulted) {
        try {
            if (!faulted) {
                LandAhead(keep: 0);
                FinishPublishing(faulted: false);
            }
        } finally {
            while (m_ahead.TryDequeue(out var batch)) {
                try { LandRelit(batch: batch); } catch (Exception) { } finally { EndBatch(batch: batch); }
            }
            FinishPublishing(faulted: true);
            PublishDebt();
            m_gpuAnswer?.Free();
        }
    }
    // Waits out every publish step the worker began, oldest first: each ran on the device, or was cancelled with its
    // publication, which throws here unless the worker is already leaving on a failure.
    // Invariant: the worker leaves a listing with the device showing every generation the volume accepted, or with the
    // publication ended. Once no step is left to wait for, a generation accepted and not shown is one whose step never
    // ran, however that came about, and the publication ends here (EndPublication); only this worker accepts, so nothing
    // is in flight to explain the difference.
    private void FinishPublishing(bool faulted) {
        try {
            while (m_publishing.TryDequeue(out var step)) {
                try {
                    _ = step.Service.Answer(call: step.Call);
                } catch (Exception) when (faulted) {
                }
            }
        } finally {
            if (m_publishing.Count == 0) {
                lock (m_gate) {
                    if (m_shown != m_generation) {
                        Counters.Count(kind: PublicationsLost);
                        EndPublication();
                    }
                }
            }
        }
    }
    // Begins the publish step of a batch's accepted rows, after every call the worker began before it. A step that could
    // not be begun leaves the volume holding a generation the device will never show, so its publication ends.
    private void PublishAccepted(BatchState batch, SdfMeshProbePublishStep step) {
        try {
            // The steps already waited out are forgotten here, so the queue holds the few in flight.
            while (m_publishing.TryPeek(out var done) && done.Call.Done) { _ = m_publishing.Dequeue(); }

            var service = batch.Service!;

            m_publishing.Enqueue(item: (service, service.Publish(answer: GpuAnswer, scene: batch.Snapshot.Scene, step: step)));
        } catch {
            LosePublication(publication: step.Publication);
            throw;
        }
    }
    // Ends a batch, landed or not: a relight it began and nobody waited out is waited out first, since its jobs read the
    // batch's arrays; then its hold and its own references to the blocks it rented go, its unit ends and its storage goes
    // back to the free batches.
    private void EndBatch(BatchState batch) {
        try {
            if (batch.Call is { } call) {
                batch.Call = null;
                try { _ = batch.Service!.Answer(call: call); } catch (Exception) { }
            }
            batch.Hold.Dispose();
            if ((batch.Hits is not null) || (batch.Lights is not null)) {
                lock (m_gate) {
                    batch.Hits?.Release(epochs: m_blocks);
                    batch.Lights?.Release(epochs: m_blocks);
                }
            }
        } finally {
            if (batch.Seen) { Volatile.Write(location: ref m_seenRelightCursor, value: (batch.First + batch.Count)); }
            (batch.Hits, batch.Lights, batch.Service, batch.Candidates, batch.Snapshot, batch.LightTables) = (null, null, null, null, default, null);
            m_freeBatches.Push(item: batch);
            EndUnit();
        }
    }
    // Lands a batch whose relight waited on the device: its answer, then its acceptance (Accept).
    private void LandRelit(BatchState batch) {
        EndRelightGpu(batch: batch);
        Accept(batch: batch);
    }
    // One batch's storage, from its listing to its end (Batch, EndBatch): the batch, its reader hold and the blocks it
    // rented, its results, and on the device the rows its relight reads and the call that answers it, which stay unchanged
    // until the call is waited out. Kept across batches (m_freeBatches); `Index` names the answer rows it reads its relight
    // into (SdfMeshProbeGpuWork.Answers.BatchRows) and the device stage its relight fills (SdfMeshProbeGpuWork.Stages).
    private sealed class BatchState(int index) {
        public readonly int Index = index;
        public List<Candidate>? Candidates;
        public int First;
        public int Count;
        public int Pass;
        public bool Seen;
        // The epoch era of the lighting the batch was relit under, which Accept requires to stand.
        public int Era;
        // The earliest deadline among its probes, which the readiness verdict holds while the batch waits on the device.
        public long Deadline;
        // What the batch's publish step needs of the device as its relight was begun (BeginRelightGpu): the volume's record
        // words, the hit cache's slots, and the tables its masks are keyed under.
        public int VolumeWords;
        public uint HitCapacity;
        public SdfMeshProbeLightTables? LightTables;
        public Snapshot Snapshot;
        public ReaderEpochs<Reclaimable>.Hold Hold;
        public ProbeBlock? Hits;
        public LightBlock? Lights;
        public ProbeData[] Results = [];
        public Vector4[] Origins = [];
        public uint[] Input = [];
        public long[] Rays = [];
        public Vector4[]? LightingRows;
        public SdfMeshProbeGpuWork? Service;
        public SdfMeshProbeGpuWork.Call? Call;
    }
    // Answers whether the batch's relight waits on the device for its landing (`ahead` granted and the batch traces
    // nothing); otherwise the batch has landed or been dropped.
    private bool BatchHeld(BatchState batch, Lighting lighting, ParallelOptions parallel, bool ahead) {
        var (candidates, first, count, pass) = (batch.Candidates!, batch.First, batch.Count, batch.Pass);

        if (batch.Results.Length < count) { batch.Results = new ProbeData[Math.Max(val1: DrainBatchProbes, val2: count)]; }
        if (GpuTrace is not null && pass <= 0) {
            var made = SelectBatch(candidates, first, count, in batch.Snapshot, in batch.Hold);

            if ((made > 0) && (pass < 0)) { ChargeTraces(era: batch.Era, publication: batch.Snapshot.Publication, traces: made); }
        }
        var traces = false;

        for (var index = 0; (index < count); index++) { traces |= candidates[(first + index)].Trace; }
        // A trace adopts and frees the hit cache's slots, which a waiting batch's relight names.
        if (traces) { LandAhead(keep: 0); }

        // A whole batch's hit block even for a short batch. On the GPU the hit words only pass through the batch
        // (ReleaseHits), so the block borrows a buffer allocated for the batch alone and freed when it ends, as the GPU
        // answers' arrays are given back as the worker leaves its listing (FinishAhead): a volume whose lighting has settled
        // holds neither.
        var blockProbes = Math.Max(val1: BatchProbes, val2: count);
        var borrowed = (traces && (GpuTrace is not null));
        var rentedHits = (borrowed ? ProbeBlock.HitBuffer(allocator: m_allocator, count: blockProbes) : null);

        try {
            return BatchTraced(ahead: (ahead && !traces), batch: batch, blockProbes: blockProbes, lighting: lighting, parallel: parallel, rentedHits: rentedHits, traces: traces);
        } finally {
            if (rentedHits is not null) {
                batch.Hits?.ReleaseHits();
                rentedHits.Dispose();
            }
        }
    }
    private bool BatchTraced(BatchState batch, Lighting lighting, ParallelOptions parallel, bool traces, int blockProbes, OwnedBuffer<uint>? rentedHits, bool ahead) {
        var (candidates, first, count, pass, snapshot, results, hold) = (batch.Candidates!, batch.First, batch.Count, batch.Pass, batch.Snapshot, batch.Results, batch.Hold);
        var borrowed = (rentedHits is not null);
        var hits = batch.Hits = (traces ? new ProbeBlock(allocator: m_allocator, count: blockProbes, hits: rentedHits) : null);
        var lights = batch.Lights = new LightBlock(allocator: m_allocator, count: count, inputs: lighting.Inputs, device: GpuTrace is not null);

        hits?.Charge(volume: this);
        lights.Charge(volume: this);
        var feedback = (lighting.Feedback && snapshot.Layout.Bounce && (pass != 0));
        var layout = snapshot.Layout;
        var lows = snapshot.Lows;
        var scene = snapshot.Scene;
        var geometry = snapshot.Geometry;
        var changes = snapshot.Changes;
        var sweep = snapshot.Sweep;

        ArrayCapacity.EnsureScratch(ref m_gpuFresh, count);
        var fresh = m_gpuFresh;
        var prepared = (traces ? PlaceBatch(block: hits!, candidates: candidates, count: count, first: first, fresh: fresh, geometry: geometry, layout: layout, lows: lows, parallel: parallel, scene: scene) : null);

        // A placed probe's fresh hit slot becomes its cell's only at Accept; the finally frees every one Accept did not
        // take (a refused cell, a refused batch, or a failure before it).
        try {
            _ = Parallel.For(fromInclusive: 0, toExclusive: count, parallelOptions: parallel, body: index => {
                var candidate = candidates[(first + index)];

                results[index] = Process(candidate: candidate, changes: changes, feedback: feedback, geometry: geometry, hits: hits, index: index, layout: layout, lighting: lighting,
                    lights: lights, lows: lows, pass: pass, prepared: prepared?[index], scene: scene, sweep: sweep, hold: in hold);
            });

            if (GpuTrace is not null) {
                // A relight not begun (its publication ended) lands nothing: every row of the batch is refused.
                if (!BeginRelightGpu(batch: batch, feedback: feedback, lighting: lighting)) {
                    hits?.ReleaseHits();
                    NoteRefused(deadline: batch.Deadline, rows: count);
                    Array.Clear(array: results, index: 0, length: count);
                    return false;
                }
                // A batch that waits traced nothing (BatchHeld), so no hit words pass through it to release.
                if (ahead) { return true; }
                EndRelightGpu(batch: batch);
            }
            if (borrowed || (GpuTrace is not null)) { hits?.ReleaseHits(); }
            Accept(batch: batch);
        } finally {
            if (traces && (GpuTrace is not null)) { FreeUnadoptedGpuHits(candidates: candidates, first: first, fresh: fresh.AsSpan(length: count, start: 0)); }
        }
        return false;
    }
    // The rows the worker's batches listed and Accept did not accept, since the worker's listing or its drain's pass
    // began: a listing that holds one pays no geometry, and a drain's pass that holds one certifies nothing. And whether
    // the latest listing holds a check entry. The worker's alone.
    private long m_refusedRows;
    private bool m_listChecks;
    // Counts rows of a batch that were not accepted, and keeps the earliest deadline among them for the readiness verdict
    // until the next listing lists them again (m_listRefusedDeadline). On the worker.
    private void NoteRefused(int rows, long deadline) {
        if (rows <= 0) { return; }
        m_refusedRows += rows;
        if (deadline < m_listRefusedDeadline) { m_listRefusedDeadline = deadline; }
        Counters.Add(amount: rows, kind: RowsRefused);
    }
    // The publish steps not in use, kept across batches: a step goes out at Accept and comes back once the device ran it
    // (NotePublished); one lost with its publication is left to the collector.
    private readonly SharedPool<SdfMeshProbePublishStep> m_steps = new(create: static () => new SdfMeshProbePublishStep());
    // A publish step for a batch relit on the device, every row refused until Accept accepts it.
    private SdfMeshProbePublishStep StepOf(BatchState batch) {
        ref readonly var snapshot = ref batch.Snapshot;
        var step = m_steps.Rent();

        (step.Publication, step.Generation, step.Stage, step.Count, step.VolumeWords, step.HitCapacity, step.LightTables) = (snapshot.Publication, 0L, batch.Index, batch.Count, batch.VolumeWords, batch.HitCapacity, batch.LightTables);
        (step.Moved, step.Traced, step.Retraced) = (false, false, false);
        ArrayCapacity.EnsureLength(ref step.Destinations, batch.Count);
        ArrayCapacity.EnsureLength(ref step.HitSlots, batch.Count);
        step.Destinations.AsSpan(start: 0, length: batch.Count).Fill(value: -1);
        for (var level = 0; (level <= SdfMeshIrradianceProbe.Levels); level++) { step.LevelFirst[level] = snapshot.Layout.OffsetOf(level: level); }
        return step;
    }
    // The one door a job's results become the volume's record through, and the one place a generation begins.
    //
    // Invariant: the views, the relights, the readback and the volume's own bookkeeping all name the same accepted
    // generation of every record. Nothing a reader can reach changes before this door has accepted it, and what it
    // accepts reaches every reader whole, in order:
    // - A relight's device results lie in a stage no reader binds (SdfMeshProbeGpuWork.Relight), so until this door runs
    //   a batch has changed nothing a view, a relight or a read can find.
    // - Here, in one hold of the gate, each row is accepted or refused, and an accepted row's cache entry, slot key and,
    //   for a trace, hit slot owner change together. Every step of a row that can fail (the cache's write, TrySet) comes
    //   before the row's first change and changes nothing where it fails; what follows it allocates nothing. The rows
    //   accepted take the next generation (m_generation), which each entry carries (ProbeData.Generation).
    // - The accepted rows, and no others, are published by one step (SdfMeshProbeGpuWork.Publish), begun after the hold,
    //   by this worker, before it begins any other call. The probe service runs every call after exactly the calls begun
    //   before it, so each job the worker builds from the volume's state reads a device that shows that state's
    //   generation, and a view reads one the volume had already accepted. A refused row's stage rows are never copied.
    // - A step that cannot run ends the publication (LosePublication), and a publication's end leaves nothing accepted
    //   under it standing (EndPublication). A failure inside the hold still publishes the rows accepted before it.
    // Where it stops: a view reads the device's generation, which trails the volume's by the steps in flight; the views'
    // signature moves only once the device has run the step (NotePublished), and the volume reads as unsettled until then
    // (Dirty). A volume traced on the host has no device to trail and shows a generation once its records are in its
    // words (StoreLanded).
    private void Accept(BatchState batch) {
        var (count, results) = (batch.Count, batch.Results);
        var step = ((batch.Service is not null) ? StepOf(batch: batch) : null);
        var accepted = 0;
        var refusedDeadline = long.MaxValue;

        m_landed.Clear();
        try {
            lock (m_gate) { AcceptRows(accepted: ref accepted, batch: batch, refusedDeadline: ref refusedDeadline, step: step); }
        } finally {
            NoteRefused(deadline: refusedDeadline, rows: (count - accepted));
            Array.Clear(array: results, index: 0, length: count);
            if ((step is not null) && (accepted > 0)) { PublishAccepted(batch: batch, step: step); }
        }
        StoreLanded();
    }
    // Accepts a batch's rows under the gate (Accept): `accepted` counts the rows accepted, and `refusedDeadline` takes the
    // earliest deadline among the rest. A row is refused where its relight produced nothing, its cell has left its
    // level's window (its slot is another cell's), or its level's cache has no room for it (ProbeCache.TrySet, which
    // leaves the demand with the upkeep); every row is, where the batch's publication no longer stands.
    private void AcceptRows(BatchState batch, SdfMeshProbePublishStep? step, ref int accepted, ref long refusedDeadline) {
        var (candidates, first, count, pass, results) = (batch.Candidates!, batch.First, batch.Count, batch.Pass, batch.Results);
        ref readonly var snapshot = ref batch.Snapshot;

        if (!PublicationStands(publication: snapshot.Publication, era: batch.Era)) {
            refusedDeadline = batch.Deadline;
            return;
        }
        // What a row's acceptance may add to is given its room before the first row, so no row is half accepted.
        if (step is null) { _ = m_landed.EnsureCapacity(capacity: count); }
        if (m_refillScanning) { _ = m_landedDuringScan.EnsureCapacity(capacity: (m_landedDuringScan.Count + count)); }
        if (batch.Deadline != long.MaxValue) { _ = m_publishingDebt.EnsureCapacity(m_publishingDebt.Count + 1); }

        var generation = (m_generation + 1L);
        var acceptedDeadline = long.MaxValue;
        var traced = 0;
        var outsideTraced = 0;
        var outsideRelit = 0;
        var unreadTraced = 0;
        var unreadRelit = 0;
        var moved = false;
        var young = false;
        var retraced = false;

        try {
            for (var index = 0; (index < count); index++) {
                var candidate = candidates[(first + index)];
                var result = (results[index] with { Generation = generation });

                if ((result.Geometry == 0) || !InWindow(level: candidate.Level, cell: candidate.Cell) ||
                    !m_levels[candidate.Level].Cache.TrySet(key: candidate.Cell, value: in result)) {
                    refusedDeadline = Math.Min(val1: refusedDeadline, val2: candidate.Deadline);
                    continue;
                }

                // The row is accepted. A trace of a cell its slot already holds changes a published probe's surface map,
                // offset or validity: the publication that shows it moves the geometry serial (Publish). A cell no slot
                // held answered no gather yet.
                var held = Holds(level: candidate.Level, cell: candidate.Cell);

                retraced |= (candidate.Trace && held);
                if (step is not null) {
                    var slot = VolumeSlot(level: candidate.Level, cell: candidate.Cell);

                    if (candidate.Trace) { AdoptGpuHits(candidate: candidate, slot: result.GpuSlot, token: result.GpuToken); }
                    if (!held) { NoteLanded(level: candidate.Level, slot: slot); }
                    m_volume.StoreKey(slot, candidate.Cell);
                    step.Destinations[index] = slot;
                    step.HitSlots[index] = result.GpuSlot;
                } else {
                    m_landed.Add(item: (candidate.Level, candidate.Cell));
                }
                accepted++;
                acceptedDeadline = Math.Min(acceptedDeadline, candidate.Deadline);
                if (!candidate.Visible) {
                    outsideRelit++;
                    if (candidate.Trace) { outsideTraced++; }
                }
                if (candidate.Unread) {
                    unreadRelit++;
                    if (candidate.Trace) { unreadTraced++; }
                }
                if (candidate.Trace) { traced++; }
                moved |= result.Moved;
                young |= Young(probe: in result);
            }
        } finally {
            // The rows accepted are a generation whatever stopped the loop: the volume says so in this hold, and the
            // step that shows them follows it.
            if (accepted > 0) {
                m_generation = generation;
                if (traced > 0) { m_traceGeneration = generation; }
                if (acceptedDeadline != long.MaxValue) { m_publishingDebt.Enqueue((generation, acceptedDeadline, snapshot.AgeTarget)); }
                if (pass < 0) { m_drained = default; }
                if (step is not null) {
                    (step.Generation, step.Moved, step.Traced, step.Retraced) = (generation, moved, (traced > 0), retraced);
                    if (traced > 0) { m_tracesPublishing++; }
                } else {
                    // A volume traced on the host shows the generation once its records are in its words (StoreLanded).
                    m_landedMoved |= moved;
                    m_geometryOwed |= retraced;
                    m_tracedLanded |= (traced > 0);
                }
            }
            m_traced += traced;
            m_tracedSinceScene += traced;
            m_sweepMoved |= moved;
            m_sweepYoung |= young;
            m_historyOwed |= young;
            m_relit += accepted;
            m_rays += (((long)traced) * SdfMeshProbeDepth.HitCount);
            Counters.Add(amount: traced, kind: Traced);
            Counters.Add(amount: accepted, kind: Relit);
            Counters.Add(amount: outsideTraced, kind: OutsideTraced);
            Counters.Add(amount: unreadTraced, kind: UnreadTraced);
            Counters.Add(amount: unreadRelit, kind: UnreadRelit);
            Counters.Add(amount: outsideRelit, kind: OutsideRelit);
            // A landing that filled a cache past its reserve, or was refused for room, leaves the upkeep work.
            OweUpkeep();
        }
    }
    // Writes the CPU volume's landed probes into its words, with no borrowing from neighbours. The worker composes them
    // outside the gate, from the cache, so the frame that publishes the volume composes nothing, and writes them under it
    // unless the window moved meanwhile, when it composes the cells the moved window holds again, or the volume's
    // publication changed, when what landed belongs to a volume no longer published. The hold that writes them shows the
    // generation Accept began (m_shown), so the volume reads unpublished (Dirty) while its cache holds rows its words do
    // not; a failure before it leaves the generation unshown, which ends the publication as the worker leaves
    // (FinishPublishing). A device volume's keys are written by Accept itself.
    private void StoreLanded() {
        if (m_landed.Count == 0) { return; }

        while (true) {
            int version;
            int publication;

            m_restoreCells.Clear();
            lock (m_gate) {
                version = m_windowVersion;
                publication = m_publication;
                foreach (var (level, cell) in m_landed) {
                    if (InWindow(cell: cell, level: level) && m_levels[level].Cache.ContainsKey(key: cell)) { m_restoreCells.Add(item: (level, cell)); }
                }
            }

            var cells = m_restoreCells.Count;
            // Native, for this round alone, as the refill's words are.
            using var words = OwnedBuffer<uint>.OfLength(allocator: m_allocator, clear: false, length: (cells * SdfMeshIrradianceProbe.ProbeWords));
            var composed = ComposeCells(cells: m_restoreCells, words: words);

            lock (m_gate) {
                if (publication != m_publication) {
                    m_landed.Clear();
                    return;
                }
                if (version != m_windowVersion) { continue; }

                for (var index = 0; (index < composed); index++) {
                    var (level, cell) = m_restoreCells[index];

                    if (!Holds(cell: cell, level: level)) { NoteLanded(level: level, slot: VolumeSlot(cell: cell, level: level)); }
                    words.AsSpan(length: SdfMeshIrradianceProbe.ProbeWords, start: (index * SdfMeshIrradianceProbe.ProbeWords)).CopyTo(destination: SlotWords(cell: cell, level: level));
                }
                m_landed.Clear();
                // Only this worker accepts, and a publication's end would have returned above, so the generation is the
                // one the landing's Accept began.
                ShowGeneration(m_generation);

                return;
            }
        }
    }
    // One probe of a batch: its placement and hit buffer, when it lacks a trace against the current geometry, then its
    // relight under the batch's lighting. An invalid probe takes no relight: no view reads it.
    private ProbeData Process(in Candidate candidate, int geometry, (int Geometry, ChangeTree? Tree)[] changes, Layout layout, Lighting lighting, (int X, int Y, int Z)[] lows,
        SdfMeshIrradianceScene scene, bool feedback, ProbeBlock? hits, LightBlock lights, int index, int sweep, int pass, ProbeData? prepared, in ReaderEpochs<Reclaimable>.Hold hold) {
        var cache = m_levels[candidate.Level].Cache;
        ProbeData probe;

        if (candidate.Trace) {
            var spacing = layout.SpacingOf(level: candidate.Level);
            var cell = candidate.Cell;
            var centre = (new Vector3(x: (cell.X + 0.5f), y: (cell.Y + 0.5f), z: (cell.Z + 0.5f)) * spacing);

            probe = prepared!.Value;

            if (!probe.Invalid) {
                // The farthest in-window receiver is a spacing diagonal plus relocation and the normal bias.
                SdfMeshProbeDepth.Surfaces(hits: hits!.Hits(index: index), origin: (centre + probe.Offset), reach: SurfaceReachOf(spacing: spacing), scene: scene,
                    sheets: layout.Levels[candidate.Level].Sheets, surfaces: hits.Depth(index: index));
            }
        } else if (!cache.TryGetValue(key: candidate.Cell, value: out probe, hold: in hold)) {
            // Only a drain whose first pass was dropped can list a relight of an untraced probe; nothing lands.
            return default;
        }

        var passes = ((probe.Lighting == lighting.Version) ? (probe.Passes + 1) : 1);
        // A probe never relit before (a fresh trace) owes no jump anything: it read no light from before one.
        var jumpRelights = ((probe.Lighting == 0) ? JumpRelights : ((probe.Lighting >= lighting.Jump) ? Math.Min(val1: (probe.JumpRelights + 1), val2: JumpRelights) : 1));
        var previous = probe;
        // The radiance history starts afresh on a trace, on a probe never relit, and past a lighting jump (a directional
        // turned or changed in power, or a sky texel recoloured, past Jumps' bounds, or the local version moved): a sun or
        // sky the clock moves smoothly keeps it, so the history converges while the light moves. A reset clears the correction it held, which
        // was measured under geometry or lighting that no longer stands.
        // The correction the cubes carry is the history's samples summed over HistoryLimit (SdfMeshProbeRelight.BlendOf),
        // never their mean, so a sample weighs one HistoryLimit-th from the first and a full history weighs its mean.
        // One quarter's sample is four times each of its texels' jittered-less-centre light, tens of percent of a cube
        // where a texel straddles a shadow or a roof's edge, and each probe draws its own: carried at full weight, a
        // young history's error differs from cell to cell by that much.
        // A relight samples its draw's quarter only in a history fill (m_fillList, m_drainFill) or as the first relight
        // under a lighting the clock moved, which keeps a moving light's correction tracking it; every other relight
        // holds the correction, so the bounce iteration under one lighting reads no sampling noise and converges as the
        // fixed rays alone do.
        // A drain's first pass (pass == 0) starts every probe from no correction, history or draw count, as a fresh
        // trace does, so a lighting-converged frame's light never depends on the sky, bounce or history earlier frames
        // left in the cache.
        var freshCorrection = (candidate.Trace || (pass == 0));
        var reset = (freshCorrection || (previous.Lighting == 0) || (previous.Lighting < lighting.Jump));
        var sampled = (m_fillList || m_drainFill || (!reset && (previous.Lighting != lighting.Version)));
        var held = (reset ? 0 : previous.History);
        var history = (sampled ? Math.Min(val1: (held + 1), val2: SdfMeshProbeRelight.HistoryLimit) : held);
        var draws = (freshCorrection ? 0u : (sampled ? unchecked(previous.Draws + 1u) : previous.Draws));

        // A listed probe either traced against this geometry or holds hits no change since its own geometry reaches.
        probe = (probe with { Geometry = geometry, LightIndex = index, Moved = false, Sweep = sweep, Lighting = lighting.Version, LocalVersion = lighting.LocalVersion, LitAt = lighting.CapturedAt, Passes = passes, ShadingBlock = lights.Index,
            Epoch = lighting.Epoch, JumpRelights = jumpRelights, History = history, Draws = draws, Blend = SdfMeshProbeRelight.BlendOf(sampled: sampled, held: held), ClearsCorrection = reset });
        if (!probe.Invalid && (GpuTrace is null)) {
            var origin = ((new Vector3(x: (candidate.Cell.X + 0.5f), y: (candidate.Cell.Y + 0.5f), z: (candidate.Cell.Z + 0.5f)) * layout.SpacingOf(level: candidate.Level)) + probe.Offset);

            var reuseLocal = ReusesLocal(changes: changes, geometry: geometry, lighting: lighting, origin: origin, previous: in previous, trace: candidate.Trace);

            if (reuseLocal && (previous.Geometry != geometry)) { Counters.Count(kind: LocalKept); }

            if (reuseLocal) {
                previous.Local.CopyTo(destination: lights.Local(index: index));
                previous.Lights.CopyTo(destination: lights.Lights(index: index));
            }
            var spacing = layout.SpacingOf(level: candidate.Level);
            Relight(feedback: feedback, hits: probe.HitWords, layout: layout, lighting: lighting, lights: lights.Lights(index: index), local: lights.Local(index: index),
                lows: lows, origin: origin, radiance: lights.Radiance(index: index), reuseLocal: reuseLocal, scene: scene, sky: lights.SkyLight(index: index), hold: in hold,
                receiverReach: SurfaceReachOf(spacing: spacing), draw: probe.Draws, blend: probe.Blend,
                correction: lights.Correction(index: index), skyCorrection: lights.SkyCorrection(index: index),
                previous: (reset || (previous.Shading is null)) ? null : previous);
            probe = (probe with { Moved = Moves(trace: candidate.Trace, previous: previous, radiance: lights.Radiance(index: index), sky: lights.SkyLight(index: index),
                correction: lights.Correction(index: index), skyCorrection: lights.SkyCorrection(index: index)) });
        }
        return probe;
    }
    // Whether a relight keeps the bounce iteration going (Work, Drain): a fresh trace, a probe with no earlier relight, or
    // a change past the convergence bound in either cube a later relight reads about its hits (Incoming: the radiance and
    // the sky light). Convergence is a fixed point of everything a relight reads, so a sweep that changes a sky-light
    // cube alone (an open probe under a new sky, whose radiance has no hit to move) still owes the sweep in which the
    // probes that gather it relight. It reads the cubes without their corrections (SdfMeshProbeRelight.HistoryLimit), so a
    // young correction history never holds the iteration open; the history fill finishes it (Young). The one rule for the
    // CPU and the GPU relight.
    private static bool Moves(bool trace, ProbeData? previous, ReadOnlySpan<Vector3> radiance, ReadOnlySpan<Vector3> sky, ReadOnlySpan<Vector3> correction,
        ReadOnlySpan<Vector3> skyCorrection) =>
        (trace || (previous is not { Shading: not null } before) ||
            !Settled(after: radiance, afterCorrection: correction, before: before.Radiance, beforeCorrection: before.Correction) ||
            !Settled(after: sky, afterCorrection: skyCorrection, before: before.SkyLight, beforeCorrection: before.SkyCorrection));
    // Whether a probe's correction history is still short of its limit, which owes the history fill (m_historyOwed).
    private static bool Young(in ProbeData probe) =>
        (!probe.Invalid && (probe.History < SdfMeshProbeRelight.HistoryLimit));
    // Whether a relight left a cube, less its correction, within ConvergedShare of the one before it in every colour
    // channel of every axis, or within ConvergedFloor nits where a channel is dark: a change of colour at one luminance
    // still moves it.
    private static bool Settled(ReadOnlySpan<Vector3> after, ReadOnlySpan<Vector3> afterCorrection, ReadOnlySpan<Vector3> before, ReadOnlySpan<Vector3> beforeCorrection) {
        for (var axis = 0; (axis < 6); axis++) {
            var now = (after[axis] - afterCorrection[axis]);
            var then = (before[axis] - beforeCorrection[axis]);
            var bound = ((ConvergedShare * Vector3.Max(value1: Vector3.Abs(value: now), value2: Vector3.Abs(value: then))) + new Vector3(value: ConvergedFloor));
            var change = Vector3.Abs(value: (now - then));

            if ((change.X > bound.X) || (change.Y > bound.Y) || (change.Z > bound.Z)) { return false; }
        }
        return true;
    }
    // Reject a buried candidate with a few local rays before tracing its full hit buffer.
    private static bool Blocked(Vector3 origin, SdfMeshIrradianceScene scene, float reach) {
        const int Rays = 32;
        var backFaces = 0;

        for (var ray = 0; (ray < Rays); ray++) {
            var direction = PlacementDirections[ray];

            if (!scene.Intersect(direction: direction, distance: out _, material: out _, maximum: reach, normal: out var normal, origin: origin)) { continue; }
            if (Vector3.Dot(vector1: normal, vector2: direction) > 0f) { backFaces++; }
        }

        return (backFaces > (SdfMeshIrradianceProbe.InsideShare * Rays));
    }
    // A probe's or a camera sample's hit buffer at full reach, and each cube axis's share of the sky its misses see under
    // the hit buffer's quadrature. `inside` receives the share of the rays that met back faces; the measurement is valid
    // while it is at most SdfMeshIrradianceProbe.InsideShare.
    private static bool TraceHits(Vector3 origin, Layout layout, SdfMeshIrradianceScene scene, Span<uint> hits, Span<float> sky, out float inside) {
        _ = SdfMeshProbeDepth.TraceHits(backFaces: out _, hits: hits, maximum: layout.Reach, origin: origin, scene: scene);
        return SummarizeHits(hits: hits, inside: out inside, sky: sky);
    }
    private static bool SummarizeHits(ReadOnlySpan<uint> hits, Span<float> sky, out float inside) {
        var backFaces = 0;

        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;

        sky.Clear();
        for (var texel = 0; (texel < SdfMeshProbeDepth.HitCount); texel++) {
            if (BitConverter.UInt32BitsToSingle(value: hits[(2 * texel)]) < 0) { backFaces++; }
            if (!float.IsPositiveInfinity(f: BitConverter.UInt32BitsToSingle(value: hits[(2 * texel)]))) { continue; }
            for (var axis = 0; (axis < 6); axis++) {
                sky[axis] += (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: directions[texel], vector2: Axes[axis])));
            }
        }
        for (var axis = 0; (axis < 6); axis++) { sky[axis] /= AxisTotals[axis]; }
        inside = (backFaces / ((float)SdfMeshProbeDepth.HitCount));

        return (inside <= SdfMeshIrradianceProbe.InsideShare);
    }
    // Shades a probe's or a camera sample's hits under a lighting into its radiance cube. The part the static point and
    // spot lights and emission send (`local`) depends only on the lighting's local version, so a relight whose probe
    // holds that cube for the current local version (`reuseLocal`) reads it and traces no shadow ray toward a point
    // light; otherwise it shades it into `local` and, when `lights` is not empty, marks which traced lights its origin
    // sees. The directional lights and the bounce are shaded every relight, and every ray that misses carries the sky's
    // radiance about it into `sky`. The same quadrature weighs the cubes as weighed its sky shares. When `open` is not
    // empty it receives each texel's reflectance its bounce leaves open (Shade's Open, zero for a miss or a back face).
    private void Relight(Vector3 origin, ReadOnlySpan<uint> hits, Layout layout, Lighting lighting, (int X, int Y, int Z)[] lows, SdfMeshIrradianceScene scene,
        bool feedback, Span<Vector3> radiance, Span<Vector3> local, Span<Vector3> sky, bool reuseLocal, Span<uint> lights, in ReaderEpochs<Reclaimable>.Hold hold, Span<Vector3> open = default, ReadOnlySpan<FeedbackRead> readback = default, float receiverReach = 0f, bool countOverflow = true,
        uint? draw = null, int blend = 0, Span<Vector3> correction = default, Span<Vector3> skyCorrection = default, ProbeData? previous = null) {
        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;
        // Each texel's fixed light, its varying light for a hit and its sky for a miss, which a draw's quarter subtracts.
        Span<Vector3> fixedLights = stackalloc Vector3[SdfMeshProbeDepth.HitCount];
        Span<bool> fixedHits = stackalloc bool[SdfMeshProbeDepth.HitCount];

        radiance.Clear();
        sky.Clear();
        open.Clear();
        fixedLights.Clear();
        fixedHits.Clear();
        if (!reuseLocal) { local.Clear(); }
        for (var texel = 0; (texel < SdfMeshProbeDepth.HitCount); texel++) {
            if (!SdfMeshProbeDepth.TryHit(backFace: out var back, distance: out var distance, hits: hits, material: out var material, normal: out var normal, texel: texel)) {
                fixedLights[texel] = lighting.SkyTexels[texel];
                for (var axis = 0; (axis < 6); axis++) {
                    sky[axis] += (lighting.SkyTexels[texel] * (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: directions[texel], vector2: Axes[axis]))));
                }
                continue;
            }
            if (back) { continue; }

            var direction = directions[texel];

            var (varying, fixedLight, texelOpen) = Shade(feedback: feedback, layout: layout, lighting: lighting, local: !reuseLocal, lows: lows, material: material, normal: normal,
                point: (origin + (direction * distance)), scene: scene, hold: in hold, readback: readback.IsEmpty ? null : readback[texel]);

            (fixedLights[texel], fixedHits[texel]) = (varying, true);
            if (!open.IsEmpty) { open[texel] = texelOpen; }
            if ((varying == Vector3.Zero) && (fixedLight == Vector3.Zero)) { continue; }
            for (var axis = 0; (axis < 6); axis++) {
                var weight = (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: direction, vector2: Axes[axis])));

                if (weight <= 0f) { continue; }
                radiance[axis] += (varying * weight);
                if (!reuseLocal) { local[axis] += (fixedLight * weight); }
            }
        }
        for (var axis = 0; (axis < 6); axis++) {
            if (!reuseLocal) { local[axis] /= AxisTotals[axis]; }
        }
        if (!reuseLocal) { AddEmitters(lighting: lighting, local: local, origin: origin, scene: scene); }
        for (var axis = 0; (axis < 6); axis++) {
            radiance[axis] = ((radiance[axis] / AxisTotals[axis]) + local[axis]);
            sky[axis] /= AxisTotals[axis];
        }
        if ((draw is { } index) && !correction.IsEmpty) {
            Correct(correction: correction, draw: index, feedback: feedback, fixedHits: fixedHits, fixedLights: fixedLights, blend: blend, hold: in hold, layout: layout,
                lighting: lighting, lows: lows, origin: origin, previous: previous, radiance: radiance, scene: scene, sky: sky, skyCorrection: skyCorrection);
        } else {
            correction.Clear();
            skyCorrection.Clear();
        }
        if (lights.IsEmpty) { return; }

        Span<uint> selectedRows = stackalloc uint[SdfMeshIrradianceProbe.LightWords];
        _ = SelectProbeLights(lighting: lighting, origin: origin, receiverReach: receiverReach, reuseLocal: reuseLocal, selectedRows: selectedRows, countOverflow: countOverflow);
        if (!reuseLocal) { lights.Clear(); }
        var dirTotal = lighting.Lights.Length;

        for (var slot = 0; (slot < SdfMeshIrradianceProbe.LightWords); slot++) {
            var ordinalPlusOne = selectedRows[slot];

            if (ordinalPlusOne == 0u) { continue; }
            var ordinal = ((int)ordinalPlusOne - 1);

            if (ordinal < dirTotal) {
                var dir = lighting.Lights[ordinal];
                var visible = (!dir.CastsShadow || scene.Unblocked(direction: dir.Direction, maximum: layout.Reach, origin: origin));

                lights[slot] = SdfMeshIrradianceProbe.PackLight(lightIndex: lighting.LightIndices[ordinal], visible: visible);
            } else {
                var point = lighting.Points[ordinal - dirTotal];
                var toward = (point.Position - origin);
                var length = toward.Length();
                var visible = (!(length > SdfMeshIrradianceProbe.LightBias) || scene.ReachesLight(direction: (toward / length), maximum: (length - SdfMeshIrradianceProbe.LightBias), origin: origin));

                lights[slot] = SdfMeshIrradianceProbe.PackLight(lightIndex: point.Index, visible: visible);
            }
        }
    }
    // Estimates a probe's radiance correction from its draw's quarter (SdfMeshProbeRelight.HistoryLimit): each sampled
    // texel's light along a ray jittered inside its cell less its fixed light, over the quarter's share of the quadrature,
    // added into the correction at its blend's shares (SdfMeshProbeRelight.BlendOf; from none without `previous`), then
    // adds the corrections to the radiance and sky-light cubes. KEEP IN SYNC with sdf-probe-relight-stage and
    // sdf-probe-combine.
    private void Correct(uint draw, int blend, ReadOnlySpan<Vector3> fixedLights, ReadOnlySpan<bool> fixedHits, Vector3 origin, Layout layout, Lighting lighting,
        (int X, int Y, int Z)[] lows, SdfMeshIrradianceScene scene, bool feedback, in ReaderEpochs<Reclaimable>.Hold hold, ProbeData? previous, Span<Vector3> radiance,
        Span<Vector3> sky, Span<Vector3> correction, Span<Vector3> skyCorrection) {
        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;
        Span<uint> drawn = stackalloc uint[2];

        correction.Clear();
        skyCorrection.Clear();
        for (var sample = 0; ((blend != 0) && (sample < SdfMeshProbeDepth.QuarterCount)); sample++) {
            var texel = SdfMeshProbeDepth.QuarterTexel(draw: draw, index: sample);
            var direction = SdfMeshProbeDepth.RadianceDirection(draw: draw, texel: texel);
            var jittered = Vector3.Zero;
            var hit = false;

            _ = SdfMeshProbeDepth.TraceHit(direction: direction, hits: drawn, maximum: layout.Reach, origin: origin, scene: scene, texel: 0);
            if (!SdfMeshProbeDepth.TryHit(backFace: out var back, distance: out var distance, hits: drawn, material: out var material, normal: out var normal, texel: 0)) {
                jittered = lighting.SkyTexels[texel];
            } else if (!back) {
                (jittered, _, _) = Shade(feedback: feedback, layout: layout, lighting: lighting, local: false, lows: lows, material: material, normal: normal,
                    point: (origin + (direction * distance)), scene: scene, hold: in hold, readback: null);
                hit = true;
            }
            for (var axis = 0; (axis < 6); axis++) {
                var weight = (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: direction, vector2: Axes[axis])));
                var fixedWeight = (weights[texel] * MathF.Max(x: 0f, y: Vector3.Dot(vector1: directions[texel], vector2: Axes[axis])));

                if (hit) { correction[axis] += (jittered * weight); } else { skyCorrection[axis] += (jittered * weight); }
                if (fixedHits[texel]) { correction[axis] -= (fixedLights[texel] * fixedWeight); } else { skyCorrection[axis] -= (fixedLights[texel] * fixedWeight); }
            }
        }
        var keep = SdfMeshProbeRelight.KeptShareOf(blend: blend);
        var add = SdfMeshProbeRelight.SampleShareOf(blend: blend);

        for (var axis = 0; (axis < 6); axis++) {
            var scale = ((SdfMeshProbeRelight.RadianceQuarters * add) / AxisTotals[axis]);

            correction[axis] = ((((previous is { } before) ? before.Correction[axis] : Vector3.Zero) * keep) + (correction[axis] * scale));
            skyCorrection[axis] = ((((previous is { } kept) ? kept.SkyCorrection[axis] : Vector3.Zero) * keep) + (skyCorrection[axis] * scale));
            radiance[axis] = Vector3.Max(value1: (radiance[axis] + correction[axis]), value2: Vector3.Zero);
            sky[axis] = Vector3.Max(value1: (sky[axis] + skyCorrection[axis]), value2: Vector3.Zero);
        }
    }
    // Selects up to SdfMeshIrradianceProbe.LightWords light rows for a probe at `origin`: directionals first in table
    // order, then every traced positional/face light when they fit, else the nearest of those whose reach covers a
    // receiver the probe answers (ReachesProbeReceivers), by squared distance tie-broken by light index, sorted into
    // ascending light-index order. Any reaching light past the list increments TracedLightsOverflow and evaluates
    // unoccluded at this probe. Returns the number of centre shadow rays the selected entries trace.
    private int SelectProbeLights(Lighting lighting, Vector3 origin, float receiverReach, bool reuseLocal, Span<uint> selectedRows, bool countOverflow = true) {
        selectedRows.Clear();
        var dirTotal = lighting.Lights.Length;
        var dirCount = Math.Min(val1: dirTotal, val2: SdfMeshIrradianceProbe.LightWords);
        var centreRays = 0;

        for (var d = 0; (d < dirCount); d++) {
            selectedRows[d] = (uint)(d + 1);
            if (lighting.Lights[d].CastsShadow) { centreRays++; }
        }

        var overflow = 0;

        for (var d = dirCount; (d < dirTotal); d++) {
            if (lighting.Lights[d].CastsShadow) { overflow++; }
        }

        if (!reuseLocal) {
            var pointCap = (SdfMeshIrradianceProbe.LightWords - dirCount);
            var points = lighting.Points;

            if (points.Length <= pointCap) {
                for (var p = 0; (p < points.Length); p++) {
                    selectedRows[dirCount + p] = (uint)(dirTotal + p + 1);
                    centreRays++;
                }
            } else {
                Span<(float DistSq, int PointOrdinal, int LightIndex)> best = stackalloc (float, int, int)[SdfMeshIrradianceProbe.LightWords];
                var kept = 0;

                for (var p = 0; (p < points.Length); p++) {
                    var toward = (points[p].Position - origin);
                    var distSq = ((toward.X * toward.X) + (toward.Y * toward.Y) + (toward.Z * toward.Z));

                    // Past the cap only a light that reaches a receiver the probe answers competes for a slot: a closer
                    // light that reaches none changes nothing a reader sees, and would push out a farther one that does.
                    if (!ReachesProbeReceivers(point: in points[p], distSq: distSq, receiverReach: receiverReach)) { continue; }
                    if (kept < pointCap) {
                        best[kept++] = (distSq, p, points[p].Index);
                        continue;
                    }
                    if (pointCap == 0) {
                        if (ReachesProbeReceivers(point: in points[p], distSq: distSq, receiverReach: receiverReach)) { overflow++; }
                        continue;
                    }

                    var worstSlot = 0;

                    for (var s = 1; (s < kept); s++) {
                        if ((best[s].DistSq > best[worstSlot].DistSq) ||
                            ((best[s].DistSq == best[worstSlot].DistSq) && (best[s].LightIndex > best[worstSlot].LightIndex))) {
                            worstSlot = s;
                        }
                    }

                    if ((distSq < best[worstSlot].DistSq) ||
                        ((distSq == best[worstSlot].DistSq) && (points[p].Index < best[worstSlot].LightIndex))) {
                        var evicted = best[worstSlot];

                        if (ReachesProbeReceivers(point: in points[evicted.PointOrdinal], distSq: evicted.DistSq, receiverReach: receiverReach)) { overflow++; }
                        best[worstSlot] = (distSq, p, points[p].Index);
                    } else if (ReachesProbeReceivers(point: in points[p], distSq: distSq, receiverReach: receiverReach)) {
                        overflow++;
                    }
                }

                // Insertion sort the selected <= 16 entries by LightIndex ascending.
                for (var i = 1; (i < kept); i++) {
                    var current = best[i];
                    var j = (i - 1);

                    while ((j >= 0) && (best[j].LightIndex > current.LightIndex)) {
                        best[j + 1] = best[j];
                        j--;
                    }
                    best[j + 1] = current;
                }
                for (var i = 0; (i < kept); i++) {
                    selectedRows[dirCount + i] = (uint)(dirTotal + best[i].PointOrdinal + 1);
                    centreRays++;
                }
            }
        }

        if (countOverflow && (overflow > 0)) {
            Counters.Add(kind: TracedLightsOverflow, amount: overflow);
        }

        return centreRays;
    }
    private static bool ReachesProbeReceivers(in TracedLight point, float distSq, float receiverReach) {
        if (!(point.VisibilityReach > 0f)) { return false; }
        if (float.IsPositiveInfinity(f: point.VisibilityReach)) { return true; }
        var limit = (point.VisibilityReach + receiverReach);

        return (distSq < (limit * limit));
    }
    // Adds the light the scene's emitting patches send the probe's centre to its local cube, in the cube's units (the
    // light a surface facing each axis receives, over pi). A patch is sampled where it stands rather than met by the
    // probe's rays, whose solid angle a bulb is a fraction of: each patch within its range that the centre sees
    // (ReachesLight, so the solid holding it never hides it) lights the centre as a Lambertian face of the area it shows
    // toward it (SdfMeshEmitter.ProjectedArea) does, E = L * P * cos / (d^2 + P / pi), exact on the axis of a disc and
    // bounded near it, as a screen's face lights (sdfLightResponse), eased to zero at its range (SdfPhotometry.Window);
    // the cosine is each axis's with the direction toward the patch. The bounce of that light reaches the probe through
    // the probes about its hits, as every bounce does. KEEP IN SYNC with sdfProbeEmitters in shade/sdf-probe-lighting.hlsli.
    private static void AddEmitters(Vector3 origin, Lighting lighting, SdfMeshIrradianceScene scene, Span<Vector3> local) {
        foreach (var emitter in lighting.Emitters) {
            var toward = (emitter.Patch.Centroid - origin);
            var distanceSquared = toward.LengthSquared();

            if (distanceSquared >= (emitter.Range * emitter.Range)) { continue; }

            var distance = MathF.Sqrt(x: distanceSquared);

            if (!(distance > SdfMeshIrradianceProbe.LightBias)) { continue; }

            var direction = (toward / distance);
            var shown = emitter.Patch.ProjectedArea(direction: -direction);

            if (!(shown > 0f) || !scene.ReachesLight(direction: direction, maximum: (distance - SdfMeshIrradianceProbe.LightBias), origin: origin)) { continue; }

            var light = (emitter.Radiance * ((shown * SdfPhotometry.Window(distance: distance, range: emitter.Range)) / ((MathF.PI * distanceSquared) + shown)));

            for (var axis = 0; (axis < 6); axis++) { local[axis] += (light * MathF.Max(x: 0f, y: Vector3.Dot(vector1: direction, vector2: Axes[axis]))); }
        }
    }
    // The radiance a hit sends back along its ray, in the views pass's units (albedo times the light a surface receives),
    // in two parts. Varying: the directional lights' bounce under a traced shadow and, with feedback, the reflected light
    // of the probes about it. Local, when asked for: the traced point and spot lights' bounce under their windowed
    // falloff, cone and a traced shadow. Open: with feedback, the reflectance (times the bounce gain) a
    // hit no probe answers leaves without its bounce, zero where the volume answers (sdfProbeShade's `unanswered`).
    private (Vector3 Varying, Vector3 Local, Vector3 Open) Shade(Lighting lighting, Vector3 point, Vector3 normal, int material, bool feedback, bool local, Layout layout, (int X, int Y, int Z)[] lows, SdfMeshIrradianceScene scene, in ReaderEpochs<Reclaimable>.Hold hold, FeedbackRead? readback = null) {
        var surface = lighting.MaterialAt(index: material);
        var reflected = ((surface.Albedo * (1f - surface.Metal)) * (surface.Bleed ?? Vector3.One));
        var varying = Vector3.Zero;
        var fixedLight = Vector3.Zero;
        var lifted = (point + (normal * 1.0e-3f));

        if (lighting.Direct && (reflected != Vector3.Zero)) {
            var direct = Vector3.Zero;

            foreach (var light in lighting.Lights) {
                var lambert = MathF.Max(x: 0f, y: ((Vector3.Dot(vector1: normal, vector2: light.Direction) + surface.Wrap) / (1f + surface.Wrap)));

                if (lambert <= 0f) { continue; }
                if (light.CastsShadow && !scene.Unblocked(direction: light.Direction, maximum: layout.Reach, origin: lifted)) { continue; }
                direct += (light.Color * ((light.Weight * lambert) * light.Bounce));
            }
            varying += ((reflected * direct) * lighting.Gains.Lights);
            if (local) {
                var points = Vector3.Zero;

                foreach (var light in lighting.Points) {
                    var toward = (light.Position - point);
                    var distanceSquared = toward.LengthSquared();

                    if (distanceSquared >= (light.Range * light.Range)) { continue; }

                    var distance = MathF.Sqrt(x: distanceSquared);
                    var direction = (toward / MathF.Max(x: distance, y: 1.0e-4f));
                    var lambert = MathF.Max(x: 0f, y: ((Vector3.Dot(vector1: normal, vector2: direction) + surface.Wrap) / (1f + surface.Wrap)));

                    if (lambert <= 0f) { continue; }

                    var cone = Math.Clamp(value: (Vector3.Dot(vector1: -direction, vector2: light.SpotAxis) + light.SpotOffset), min: 0f, max: 1f);

                    if (cone <= 0f) { continue; }
                    if ((distance > SdfMeshIrradianceProbe.LightBias) && !scene.ReachesLight(direction: direction, maximum: (distance - SdfMeshIrradianceProbe.LightBias), origin: lifted)) { continue; }
                    points += (light.Color * ((((light.Weight * SdfPhotometry.Falloff(distance: distance, range: light.Range)) * (cone * cone)) * lambert) * light.Bounce));
                }
                fixedLight += ((reflected * points) * lighting.Gains.Lights);
            }
        }
        // A hit's own emission adds nothing here: every emitting triangle the scene traces is a patch the relight samples
        // from the probe's centre (AddEmitters), which a ray meeting it would count again.
        var open = Vector3.Zero;

        if (feedback && (reflected != Vector3.Zero)) {
            var incoming = readback.GetValueOrDefault().Light;
            if (readback is { } reading ? reading.Answers : TryIncoming(epoch: lighting.Epoch, layout: layout, lows: lows, normal: normal, point: point, hold: in hold, light: out incoming)) {
                varying += ((reflected * incoming) * lighting.Gains.Feedback);
            } else {
                open = (reflected * lighting.Gains.Feedback);
            }
        }

        return (varying, fixedLight, open);
    }
    // The light a surface receives from the cached probes about it, as the views pass reads the volume
    // (sdfMeshProbesAt, shade/sdf-mesh-irradiance.hlsli): the probes Select chooses, each weighted as Gather weighs it.
    // It reads each probe's own cubes, exactly as the published volume does, taking only the probes relit under `epoch`.
    private bool TryIncoming(Vector3 point, Vector3 normal, Layout layout, (int X, int Y, int Z)[] lows, int epoch, in ReaderEpochs<Reclaimable>.Hold hold, out Vector3 light) {
        var (sky, bounce, answers) = IncomingParts(epoch: epoch, layout: layout, lows: lows, normal: normal, point: point, hold: in hold);

        light = (sky + bounce);
        return answers;
    }
    // TryIncoming's two terms apart: the sky light and the surfaces' radiance the probes' cubes hold, and whether any probe
    // answers the receiver (sdfMeshAnswers), both terms zero where none does. A probe of another epoch than `epoch`
    // answers nothing, as an unwritten one does; AnyEpoch takes every probe, as the views do.
    private (Vector3 Sky, Vector3 Bounce, bool Answers) IncomingParts(Vector3 point, Vector3 normal, Layout layout, (int X, int Y, int Z)[] lows, int epoch, in ReaderEpochs<Reclaimable>.Hold hold,
        IReadOnlyDictionary<(int Level, (int X, int Y, int Z) Cell), ProbeData>? readback = null) {
        var squared = (normal * normal);
        Span<float> cornerWeights = stackalloc float[GatherSlots];
        Span<(int X, int Y, int Z)> cornerCells = stackalloc (int X, int Y, int Z)[GatherSlots];
        var cornerProbes = new Corners();

        _ = Select(cells: cornerCells, cornerProbes: ref cornerProbes, cornerWeights: cornerWeights, epoch: epoch, layout: layout, lows: lows, normal: normal, point: point, hold: in hold, readback: readback);

        var sky = Vector3.Zero;
        var bounce = Vector3.Zero;
        var total = 0f;

        for (var corner = 0; (corner < GatherSlots); corner++) {
            if (cornerWeights[corner] <= 0f) { continue; }

            var probe = cornerProbes[corner];

            sky += (Cube(cube: probe.SkyLight, normal: normal, squared: squared) * cornerWeights[corner]);
            bounce += (Cube(cube: probe.Radiance, normal: normal, squared: squared) * cornerWeights[corner]);
            total += cornerWeights[corner];
        }

        if (total <= 0f) {
            return (Vector3.Zero, Vector3.Zero, false);
        }

        return ((sky / total), (bounce / total), true);
    }

    /// <summary>Reads the probes about a receiver as the views pass gathers them (<c>sdfMeshProbesAt</c>): the chosen
    /// stage's eight corners, then the remainder stage's eight, each corner's cell and its weight after facing and depth
    /// visibility scaled by its stage's share, so the weights sum to one, zero for a corner that does not answer. Each
    /// stage's lookup clamps to its level's window's boundary cells, and the visibility tests the receiver pushed
    /// <see cref="SdfMeshIrradianceProbe.NormalBias"/> metres off its surface.</summary>
    /// <param name="point">The receiver's position, in world units.</param>
    /// <param name="normal">The receiver's unit surface normal.</param>
    /// <param name="cells">Receives the slots' cells, corner <c>c</c> of a cage at offset <c>(c &amp; 1, c &gt;&gt; 1 &amp; 1,
    /// c &gt;&gt; 2)</c> from its lookup's first cell; at least <see cref="GatherSlots"/> long.</param>
    /// <param name="weights">Receives the slots' weights; at least <see cref="GatherSlots"/> long.</param>
    /// <returns><see langword="false"/> while the volume's published geometry is changing or a bounded device readback
    /// for this receiver is pending. Repeating the query after presentation advances reads the completed answer.</returns>
    public bool TryGather(Vector3 point, Vector3 normal, Span<(int X, int Y, int Z)> cells, Span<float> weights) =>
        TryGather(cells: cells, normal: normal, point: point, reports: default, selection: out _, weights: weights);
    /// <summary>Reads the probes about a receiver as <see cref="TryGather(Vector3, Vector3, Span{ValueTuple{int, int, int}}, Span{float})"/>
    /// does, and reports each slot's record and the terms of its weight, and which stages answer.</summary>
    /// <param name="point">The receiver's position, in world units.</param>
    /// <param name="normal">The receiver's unit surface normal.</param>
    /// <param name="cells">Receives the slots' cells; at least <see cref="GatherSlots"/> long.</param>
    /// <param name="weights">Receives the slots' weights; at least <see cref="GatherSlots"/> long.</param>
    /// <param name="reports">Receives each slot's report, or empty for none; otherwise at least <see cref="GatherSlots"/> long.</param>
    /// <param name="selection">Receives the stages that answer.</param>
    /// <returns><see langword="false"/> while the volume's published geometry is changing or its receiver readback is pending.</returns>
    public bool TryGather(Vector3 point, Vector3 normal, Span<(int X, int Y, int Z)> cells, Span<float> weights, Span<SdfMeshProbeReport> reports, out SdfMeshProbeSelection selection) {
        selection = default;
        // The reading is judged in the hold that gathers from it, so a publication that ends between the two cannot leave
        // the gather reading what it read.
        lock (m_gate) {
            if ((m_lighting is null) || !WindowsStand || GeometrySettling || Dirty || !CpuQueryReady(point, normal)) { return false; }
            var probes = new Corners();
            using var hold = m_blocks.Enter();

            selection = Select(cells: cells, cornerProbes: ref probes, cornerWeights: weights, layout: m_layout, lows: Lows(), normal: normal, point: point, reports: reports, hold: in hold);

            return true;
        }
    }
    /// <summary>Reads a traced static light's or a shadowing directional's visibility using the published gather, as the
    /// views shader does (a directional's only in a view with no cascade): the
    /// weight of the slots read bounded by their probes' measured reach whose probe sees the light, so it scales with
    /// the measured share of the answer and is zero where no measured probe answers. It reads each probe's traced-light
    /// list, where the views read its occluded-light mask (<see cref="SdfMeshProbeLightMasks"/>): the two agree for every
    /// light the probe's level keys, which is every light that can reach a receiver the probe answers.</summary>
    /// <param name="point">The receiver position.</param>
    /// <param name="normal">The receiver's unit normal.</param>
    /// <param name="lightIndex">The lights-table index.</param>
    /// <returns>The weighted visible share, or zero while the receiver's bounded readback is pending.</returns>
    public float LightVisibility(Vector3 point, Vector3 normal, int lightIndex) {
        if (lightIndex < 0) { return 1f; }
        // Judged in the hold that gathers, as TryGather judges it.
        lock (m_gate) {
            if (!CpuQueryReady(point, normal)) { return 0f; }
            Span<(int X, int Y, int Z)> cells = stackalloc (int, int, int)[GatherSlots];
            Span<float> weights = stackalloc float[GatherSlots];
            var probes = new Corners();
            using var hold = m_blocks.Enter();
            var selection = Select(point: point, normal: normal, layout: m_layout, lows: Lows(),
                cells: cells, cornerWeights: weights, cornerProbes: ref probes, hold: in hold);
            var visible = 0f;

            for (var corner = 0; (corner < GatherSlots); corner++) {
                if ((weights[corner] <= 0f) || !((corner < 8) ? selection.Measured : selection.RemainderMeasured)) { continue; }
                if (SdfMeshIrradianceProbe.SeesLight(probeLights: probes[corner].Lights, lightIndex: lightIndex)) { visible += weights[corner]; }
            }
            return visible;
        }
    }
    /// <summary>Picks the answering probe with the largest gather weight at a named receiver, using the exact same
    /// <see cref="Select"/> gather as shading and <see cref="TryGather(Vector3, Vector3, Span{ValueTuple{int, int, int}}, Span{float}, Span{SdfMeshProbeReport}, out SdfMeshProbeSelection)"/>.
    /// Ties are broken deterministically by stage and corner order (finest stage first).</summary>
    /// <param name="point">The receiver's position, in world units.</param>
    /// <param name="normal">The receiver's unit surface normal.</param>
    /// <param name="picked">Receives the highest-weight probe's report when an answering probe exists.</param>
    /// <param name="selection">Receives the stages chosen for the receiver.</param>
    /// <returns><see langword="true"/> when the volume holds a settled window and at least one probe answers with
    /// positive weight; otherwise <see langword="false"/>.</returns>
    public bool TryPickProbe(Vector3 point, Vector3 normal, out SdfMeshProbeReport picked, out SdfMeshProbeSelection selection) {
        picked = default;
        selection = default;
        // Judged in the hold that gathers, as TryGather judges it.
        lock (m_gate) {
            if ((m_lighting is null) || !WindowsStand || GeometrySettling || Dirty || !CpuQueryReady(point, normal)) { return false; }

            Span<(int X, int Y, int Z)> cells = stackalloc (int, int, int)[GatherSlots];
            Span<float> weights = stackalloc float[GatherSlots];
            Span<SdfMeshProbeReport> reports = stackalloc SdfMeshProbeReport[GatherSlots];
            var probes = new Corners();
            using var hold = m_blocks.Enter();

            selection = Select(cells: cells, cornerProbes: ref probes, cornerWeights: weights, layout: m_layout, lows: Lows(), normal: normal, point: point, reports: reports, hold: in hold);
            var slotCount = ((selection.RemainderLevel >= 0) ? GatherSlots : 8);
            var best = PickSlotByWeight(reports: reports[..slotCount]);

            if (best < 0) { return false; }
            picked = reports[best];
            return true;
        }
    }

    /// <summary>Describes the gather about a receiver for <c>world.probe</c>: one summary line naming the picked
    /// highest-weight probe, the volume's own line, then either every corner ordered by descending weight or (when
    /// <paramref name="pickedOnly"/> holds) only the highest-weight probe and its six cube faces. The cubes a relight
    /// in progress has not reached yet read as they were last relit.</summary>
    /// <param name="point">The receiver's position, in world units.</param>
    /// <param name="normal">The receiver's unit surface normal.</param>
    /// <param name="pickedOnly">When <see langword="true"/>, emits only the highest-weight probe at the receiver and
    /// its six directional cube faces.</param>
    /// <param name="measurementStamp">Optional measurement settled stamp appended to the header line.</param>
    /// <returns>The lines; one line while the volume holds no window to read or its geometry is still changing.</returns>
    public IReadOnlyList<string> DescribeProbes(Vector3 point, Vector3 normal, bool pickedOnly = false, string? measurementStamp = null) {
        var cells = new (int X, int Y, int Z)[GatherSlots];
        var weights = new float[GatherSlots];
        var reports = new SdfMeshProbeReport[GatherSlots];
        Layout layout;
        (int X, int Y, int Z) low;
        SdfMeshProbeSelection selection;

        // The reading is judged in the hold that gathers from it, as TryGather judges it.
        lock (m_gate) {
            if (!CpuQueryReady(point, normal, references: true)) { return ["[world.probe: pending bounded device readback; repeat the query after presentation advances]"]; }
            if (GeometrySettling) {
                var live = m_levels[0].Low;

                return [string.Create(CultureInfo.InvariantCulture,
                    $"[world.probe: unsettled; published-window=({m_published.Finest.Low.X}, {m_published.Finest.Low.Y}, {m_published.Finest.Low.Z})+{m_published.Finest.Dims.X}x{m_published.Finest.Dims.Y}x{m_published.Finest.Dims.Z} live-window=({live.X}, {live.Y}, {live.Z}); {Describe()}]")];
            }
            if ((m_lighting is null) || !WindowsStand) {
                return [$"[world.probe: no volume at {new VectorText(decimals: 2, value: point)}; {Describe()}]"];
            }
            layout = m_layout;

            var probes = new Corners();
            using var hold = m_blocks.Enter();

            selection = Select(cells: cells, cornerProbes: ref probes, cornerWeights: weights, layout: layout, lows: Lows(), normal: normal, point: point, reports: reports, hold: in hold);
            low = m_levels[selection.Level].Low;

            var slotCount = ((selection.RemainderLevel >= 0) ? GatherSlots : 8);
            var pickedSlot = PickSlotByWeight(reports: reports.AsSpan(start: 0, length: slotCount));
            var pickedText = ((pickedSlot >= 0)
                ? string.Create(provider: CultureInfo.InvariantCulture, $"level{reports[pickedSlot].Level}:({reports[pickedSlot].Cell.X}, {reports[pickedSlot].Cell.Y}, {reports[pickedSlot].Cell.Z})@{reports[pickedSlot].Weight:0.####}")
                : "none");
            var stampText = (string.IsNullOrEmpty(value: measurementStamp) ? string.Empty : $" {measurementStamp}");
            var lines = new List<string>(capacity: (2 + (pickedOnly ? 7 : slotCount)));
            var total = 0f;
            var answering = 0;

            for (var slot = 0; (slot < slotCount); slot++) {
                if (weights[slot] > 0f) {
                    total += weights[slot];
                    answering++;
                }
            }
            var level = selection.Level;

            var (sky, bounce, _) = IncomingParts(epoch: AnyEpoch, layout: layout, lows: Lows(), normal: normal, point: point, hold: in hold);

            lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture,
                $"[world.probe: point={new VectorText(decimals: 3, value: point)} normal={new VectorText(decimals: 2, value: normal)} level={level} measured={(selection.Measured ? 1 : 0)} share={selection.Share:0.####} remainder-level={selection.RemainderLevel} remainder-measured={(selection.RemainderMeasured ? 1 : 0)} spacing={SpacingText(spacing: layout.SpacingOf(level: level))} window=({low.X}, {low.Y}, {low.Z})+{layout.DimsOf(level: level).X}x{layout.DimsOf(level: level).Y}x{layout.DimsOf(level: level).Z} answering={answering} weight={total:0.####} picked={pickedText} relighting={(m_owed ? 1 : 0)} indirect-sky={new VectorText(decimals: 1, value: sky)} indirect-bounce={new VectorText(decimals: 1, value: bounce)}{stampText}]"));
            lines.Add(item: Describe());
            // The device generation the corners below were read at, beside the volume's own (Describe's `generation`): a
            // corner is described only from an entry accepted at or before it (ReadCpuQuery).
            if (GpuTrace is not null) { lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture, $"[world.probe: reading publication={m_queryReadingPublication} generation={m_queryReadingKey.Generation}]")); }

            if (pickedOnly) {
                if (pickedSlot < 0) {
                    lines.Add(item: "[world.probe: picked=none (no probe carries positive weight at this receiver)]");
                } else {
                    lines.Add(item: FormatCornerReport(point: point, normal: normal, report: reports[pickedSlot]));
                    AppendProbeFaces(lines: lines, probe: in probes[pickedSlot]);
                }
                return lines;
            }

            Span<int> order = stackalloc int[slotCount];
            for (var slot = 0; (slot < slotCount); slot++) { order[slot] = slot; }
            for (var i = 1; (i < slotCount); i++) {
                var slot = order[i];
                var weight = reports[slot].Weight;
                var j = (i - 1);

                while ((j >= 0) && (reports[order[j]].Weight < weight)) {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = slot;
            }
            for (var i = 0; (i < slotCount); i++) {
                lines.Add(item: FormatCornerReport(point: point, normal: normal, report: reports[order[i]]));
            }

            return lines;
        }
    }

    private string FormatCornerReport(Vector3 point, Vector3 normal, SdfMeshProbeReport report) {
        var description = report.Describe();

        if (report.Present && !report.Invalid && (m_scene is { } scene)) {
            var toward = ((point + (normal * SdfMeshIrradianceProbe.NormalBias)) - report.Position);
            var distance = toward.Length();
            var clear = ((distance <= 1e-3f) || scene.Unblocked(report.Position, (toward / distance), (distance - 1e-3f)));

            description = description.Insert(startIndex: (description.Length - 1), value: $" reference-clear={(clear ? 1 : 0)}");
            if ((GpuTrace is not null) && !m_owed && m_queryReferences.TryGetValue((report.Level, report.Cell), out var reference)) {
                description = description.Insert(startIndex: (description.Length - 1), value: reference);
            }
        }
        return description;
    }

    private static void AppendProbeFaces(List<string> lines, in ProbeData probe) {
        ReadOnlySpan<string> faceNames = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];

        for (var axis = 0; (axis < 6); axis++) {
            var sky = probe.Sky[axis];
            var skyLight = probe.SkyLight[axis];
            var local = probe.Local[axis];
            var radiance = probe.Radiance[axis];

            lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture,
                $"[world.probe: face={faceNames[axis]} sky={sky:0.###} sky-light={new VectorText(decimals: 2, value: skyLight)} local={new VectorText(decimals: 2, value: local)} radiance={new VectorText(decimals: 2, value: radiance)}]"));
        }
    }

    private static int PickSlotByWeight(ReadOnlySpan<SdfMeshProbeReport> reports) {
        var best = -1;
        var bestWeight = 0f;

        for (var slot = 0; (slot < reports.Length); slot++) {
            var weight = reports[slot].Weight;

            if (weight > bestWeight) {
                bestWeight = weight;
                best = slot;
            }
        }
        return best;
    }

    // KEEP IN SYNC with sdfMeshProbesAt. Chooses the probes a receiver reads from a chain of stages, finest first: each
    // finer level whose boundary probes' surface maps reach the receiver past its window (SurfaceReachOf), then the level
    // whose window holds it (the finest such, the coarsest past every window) bounded by its probes' measured reach, the
    // same probes unbounded, blocked only by the surfaces they measured, and last the finest level's boundary probes
    // unbounded. A coarser level never answers inside a finer window, where its metres-wide angular support would see
    // through a thin wall a finer probe measured.
    // The first stage whose probes answer is chosen, and it answers only in its share: its corners' weight over the same
    // cage's front weight before visibility, clamped to one. An 8 m level has a probe plane in every other storey, so a
    // single corner it measured across a slab, normalized to the whole, would light a room with another's light. The rest
    // of the answer comes from the next stage over another cage (a later stage of the chosen level reads the same probes,
    // so it adds nothing a share would want), with its weights normalized to that rest; where none answers, the chosen
    // stage's weights are normalized to the whole, the finest level's reads within its window among them. A finer level's
    // stage past its window answers in its share times its reach share (ReachShareOf), so the next stage takes over across
    // the outer half of its reach. Each slot's weight is pre-scaled by its stage's share, so the slots' weights sum to one.
    // A probe of another epoch than `epoch` reads as missing (Current), so a relight's bounce takes none relit before the
    // latest jump; the views' readings pass AnyEpoch.
    private SdfMeshProbeSelection Select(Vector3 point, Vector3 normal, Layout layout, ReadOnlySpan<(int X, int Y, int Z)> lows,
        Span<(int X, int Y, int Z)> cells, Span<float> cornerWeights, ref Corners cornerProbes, in ReaderEpochs<Reclaimable>.Hold hold, Span<SdfMeshProbeReport> reports = default, int epoch = AnyEpoch,
        IReadOnlyDictionary<(int Level, (int X, int Y, int Z) Cell), ProbeData>? readback = null) {
        var held = (m_levels.Length - 1);

        for (var level = layout.Finest; (level < held); level++) {
            if (Beyond(layout: layout, level: level, low: lows[level], normal: normal, point: point) <= 0f) {
                held = level;
                break;
            }
        }
        cells[..GatherSlots].Clear();
        cornerWeights[..GatherSlots].Clear();
        if (!reports.IsEmpty) { reports[..GatherSlots].Clear(); }

        var chosen = -1;
        var chosenMeasured = false;
        var chosenTotal = 0f;
        var share = 0f;
        var remainder = -1;
        var remainderMeasured = false;

        var cold = false;
        for (var stage = layout.Finest; stage <= m_levels.Length + 1; stage++) {
            var bounded = stage < m_levels.Length;
            if (bounded && stage > held && !cold) { continue; }
            var level = bounded ? stage : (stage == m_levels.Length ? held : 0);

            if (!layout.Measures(level) || (stage > m_levels.Length && held == 0)) { continue; }

            var reachShare = 1f;

            if (stage < held) {
                var beyond = Beyond(layout: layout, level: level, low: lows[level], normal: normal, point: point);
                var reach = SurfaceReachOf(spacing: layout.SpacingOf(level: level));

                if (beyond > reach) { continue; }
                reachShare = ReachShareOf(beyond: beyond, reach: reach);
            }
            if ((chosen >= 0) && (level == chosen)) { continue; }

            var slot = ((chosen >= 0) ? 8 : 0);
            var total = Gather(cells: cells, cornerProbes: ref cornerProbes, cornerWeights: cornerWeights, depth: bounded, epoch: epoch, front: out var front, missing: out var missing, layout: layout, level: level,
                low: lows[level], normal: normal, point: point, reports: reports, slot: slot, hold: in hold, readback: readback);
            if (bounded && level >= held) { cold = missing > 0f; }
            front += missing;

            if (!(total > 0f)) { continue; }
            if (chosen < 0) {
                chosen = level;
                chosenMeasured = bounded;
                chosenTotal = total;
                share = (((front > total) ? (total / front) : 1f) * reachShare);
                if (share >= 1f) { break; }
                continue;
            }
            remainder = level;
            remainderMeasured = bounded;
            Scale(reports: reports, scale: ((1f - share) / total), slot: 8, weights: cornerWeights);
            break;
        }
        if (chosen < 0) { return new SdfMeshProbeSelection(Level: 0, Measured: false, Share: 0f); }
        if (remainder < 0) { share = 1f; }
        Scale(reports: reports, scale: (share / chosenTotal), slot: 0, weights: cornerWeights);
        return new SdfMeshProbeSelection(Level: chosen, Measured: chosenMeasured, RemainderLevel: remainder, RemainderMeasured: remainderMeasured, Share: share);

        static void Scale(int slot, float scale, Span<float> weights, Span<SdfMeshProbeReport> reports) {
            for (var corner = slot; (corner < (slot + 8)); corner++) {
                weights[corner] *= scale;
                if (!reports.IsEmpty) { reports[corner] = (reports[corner] with { Weight = weights[corner] }); }
            }
        }
    }

    // The epoch a reading that takes every probe at or past the views' floor passes: the views' gather and its diagnostics.
    private const int AnyEpoch = -1;
    // Whether a reading of `epoch` takes a probe: every probe at or past the views' floor for AnyEpoch (AtOrPastFloor), else
    // one relit under that epoch, compared in the key word's bits. KEEP IN SYNC with sdfMeshIrradianceHolds
    // (shade/sdf-mesh-irradiance.hlsli).
    private bool Current(in ProbeData probe, int epoch) =>
        ((epoch == AnyEpoch) ? AtOrPastFloor(epoch: probe.Epoch, floor: Volatile.Read(location: ref m_floor)) : (((((uint)probe.Epoch) ^ ((uint)epoch)) & SdfMeshIrradianceProbe.EpochMask) == 0u));

    /// <summary>Returns the farthest receiver from a probe its surface map measured, in metres: its reach
    /// (<see cref="SdfMeshIrradianceProbe.SurfaceReach"/> cell diagonals) plus the receiver's normal bias.</summary>
    /// <param name="spacing">The probe spacing of the probe's level along each axis, in metres.</param>
    /// <returns>The reach, in metres.</returns>
    public static float SurfaceReachOf(Vector3 spacing) => ((SdfMeshIrradianceProbe.SurfaceReach * spacing.Length()) + SdfMeshIrradianceProbe.NormalBias);

    // The share a finer level's stage keeps of its answer past its window: whole up to SurfaceReachFadeStart of its reach,
    // easing to none at the reach, so the next stage takes the receiver over across that band rather than at a line one
    // probe row tall. KEEP IN SYNC with sdfMeshIrradianceReachShare.
    private static float ReachShareOf(float beyond, float reach) {
        var start = (SdfMeshIrradianceProbe.SurfaceReachFadeStart * reach);
        var eased = Math.Clamp(max: 1f, min: 0f, value: ((beyond - start) / (reach - start)));

        return (1f - ((eased * eased) * (3f - (2f * eased))));
    }
    // How far past a level's boundary probes a receiver pushed along its normal stands, in metres; zero within them.
    private static float Beyond(Layout layout, int level, (int X, int Y, int Z) low, Vector3 normal, Vector3 point) {
        var (unclamped, sample) = Lattice(layout: layout, level: level, low: low, normal: normal, point: point);

        return ((unclamped - sample) * layout.SpacingOf(level: level)).Length();
    }
    // A receiver's lattice coordinate in a level's window, pushed along its normal, unclamped and clamped to the window's
    // boundary probes.
    private static (Vector3 Unclamped, Vector3 Sample) Lattice(Layout layout, int level, (int X, int Y, int Z) low, Vector3 normal, Vector3 point) {
        var spacing = layout.SpacingOf(level: level);
        var dims = layout.DimsOf(level: level);
        var pushed = (point + (normal * SdfMeshIrradianceProbe.NormalBias));
        var unclamped = ((pushed / spacing) - new Vector3(value: 0.5f));
        var sample = Vector3.Clamp(
            value1: unclamped,
            min: new Vector3(x: low.X, y: low.Y, z: low.Z),
            max: new Vector3(x: ((low.X + dims.X) - 1), y: ((low.Y + dims.Y) - 1), z: ((low.Z + dims.Z) - 1))
        );

        return (unclamped, sample);
    }
    // The eight probes of a level about a receiver, into the eight slots from `slot`: each corner's cell, probe and weight
    // after facing and angular surface visibility, bounded by each probe's measured reach when `depth`, zero where the
    // corner does not answer. Returns the corners' total weight, and in `front` the same cage's weight before visibility
    // with the facing fade alone (no behind floor), over every present probe, invalid ones included: the support a share
    // is measured against. A nonempty `reports` receives each corner's record and the terms of its weight.
    private float Gather(int level, Vector3 point, Vector3 normal, Layout layout, (int X, int Y, int Z) low, bool depth, int slot, int epoch, Span<(int X, int Y, int Z)> cells, Span<float> cornerWeights, ref Corners cornerProbes, out float front, out float missing, in ReaderEpochs<Reclaimable>.Hold hold, Span<SdfMeshProbeReport> reports = default,
        IReadOnlyDictionary<(int Level, (int X, int Y, int Z) Cell), ProbeData>? readback = null) {
        var spacing = layout.SpacingOf(level: level);
        var dims = layout.DimsOf(level: level);
        var cache = m_levels[level].Cache;
        var pushed = (point + (normal * SdfMeshIrradianceProbe.NormalBias));

        var (unclamped, sample) = Lattice(layout: layout, level: level, low: low, normal: normal, point: point);
        // How far past the boundary probes the receiver stands, in cells, at most one: the facing term eases to one over
        // that cell, since every boundary probe lies on the window's side of a receiver outside it.
        var outside = Math.Clamp(value: (unclamped - sample).Length(), min: 0f, max: 1f);
        var floor = new Vector3(x: MathF.Floor(x: sample.X), y: MathF.Floor(x: sample.Y), z: MathF.Floor(x: sample.Z));
        var fraction = (sample - floor);
        var total = 0f;

        front = 0f;
        missing = 0f;
        for (var corner = 0; (corner < 8); corner++) {
            var offset = new Vector3(x: corner & 1, y: (corner >> 1) & 1, z: (corner >> 2) & 1);
            var cell = (((int)(floor.X + offset.X)), ((int)(floor.Y + offset.Y)), ((int)(floor.Z + offset.Z)));
            var index = (slot + corner);

            cells[index] = cell;
            cornerWeights[index] = 0f;
            if (!reports.IsEmpty) { reports[index] = new SdfMeshProbeReport(Cell: cell, Position: ((new Vector3(x: (cell.Item1 + 0.5f), y: (cell.Item2 + 0.5f), z: (cell.Item3 + 0.5f)) * spacing)), Level: level); }
            if (
                (cell.Item1 < low.X) || (cell.Item1 >= (low.X + dims.X)) ||
                (cell.Item2 < low.Y) || (cell.Item2 >= (low.Y + dims.Y)) ||
                (cell.Item3 < low.Z) || (cell.Item3 >= (low.Z + dims.Z))
            ) {
                continue;
            }

            var weights = new Vector3(
                x: ((offset.X > 0f) ? fraction.X : (1f - fraction.X)),
                y: ((offset.Y > 0f) ? fraction.Y : (1f - fraction.Y)),
                z: ((offset.Z > 0f) ? fraction.Z : (1f - fraction.Z))
            );
            var trilinear = ((weights.X * weights.Y) * weights.Z);
            var present = readback is not null ? readback.TryGetValue((level, cell), out var probe) :
                GpuTrace is null ? cache.TryGetValue(key: cell, value: out probe, hold: in hold) : m_queryProbes.TryGetValue((level, cell), out probe);
            if (!present || !Current(epoch: epoch, probe: in probe)) { missing += trilinear; continue; }
            // KEEP IN SYNC with sdfMeshProbesAt: continuous positive-hemisphere weight, then depth visibility.
            var probePoint = ((new Vector3(x: (cell.Item1 + 0.5f), y: (cell.Item2 + 0.5f), z: (cell.Item3 + 0.5f)) * spacing) + probe.Offset);
            var toward = (probePoint - point);
            // A distance fade turns down probes behind the receiver without the angular pole that a close, relocated
            // probe's squared cosine stamped into flat floors; at the finest level they keep BehindShare, so a receiver
            // whose every visible probe lies behind its plane still reads them. A coarser level's depth test cannot
            // resolve the receiver's own wall, so a probe behind its plane there takes no part. Irradiance is already
            // evaluated along the normal.
            // The fade runs over half the cell's extent along the normal, half the spacing for a cube.
            var ahead = Math.Clamp((Vector3.Dot(vector1: toward, vector2: normal) / (0.5f * (spacing * normal).Length())), 0f, 1f);
            var fade = ((ahead * ahead) * (3f - (2f * ahead)));
            var facing = float.Lerp(amount: outside, value1: MathF.Max(x: fade, y: ((level == 0) ? SdfMeshIrradianceProbe.BehindShare : 0f)), value2: 1f);
            var visibility = (probe.Invalid ? 0f : SdfMeshProbeDepth.Visibility(bounded: depth, finest: (level == 0), surfaces: probe.Depth, toward: (pushed - probePoint)));
            var weight = ((trilinear * facing) * visibility);

            front += (trilinear * float.Lerp(amount: outside, value1: fade, value2: 1f));

            if (!reports.IsEmpty) {
                var sky = 0f;
                var luminance = 0f;

                for (var axis = 0; (axis < 6); axis++) {
                    sky += (probe.Sky[axis] / 6f);
                    luminance += (SdfPhotometry.LuminanceOf(color: probe.Radiance[axis]) / 6f);
                }
                reports[index] = new SdfMeshProbeReport(Cell: cell, Facing: facing, Front: (ahead > 0f), Inside: probe.Inside, Invalid: probe.Invalid, Luminance: luminance,
                    Offset: probe.Offset, Position: probePoint, Present: true, Sky: sky, Passes: probe.Passes, Trilinear: trilinear, Visibility: visibility, Level: level);
            }
            if (probe.Invalid || (weight <= 0f)) { continue; }

            cornerProbes[index] = probe;
            cornerWeights[index] = weight;
            total += weight;
        }

        if (!reports.IsEmpty) {
            for (var corner = slot; (corner < (slot + 8)); corner++) {
                reports[corner] = (reports[corner] with { Weight = cornerWeights[corner] });
            }
        }
        return total;
    }
    private static Vector3 Cube(ReadOnlySpan<Vector3> cube, Vector3 normal, Vector3 squared) =>
        (((squared.X * cube[((normal.X >= 0f) ? 0 : 1)]) + (squared.Y * cube[((normal.Y >= 0f) ? 2 : 3)])) + (squared.Z * cube[((normal.Z >= 0f) ? 4 : 5)]));

    // Where a probe may stand in its cell apart from its centre, as shares of the spacing: a lattice a quarter of the
    // spacing apart out to the cell's faces, nearest the centre first (Place).
    private static readonly Vector3[] Candidates = BuildCandidates();

    private static Vector3[] BuildCandidates() {
        var candidates = new List<Vector3>(capacity: 124);

        for (var x = -2; (x <= 2); x++) {
            for (var y = -2; (y <= 2); y++) {
                for (var z = -2; (z <= 2); z++) {
                    if ((x == 0) && (y == 0) && (z == 0)) { continue; }
                    candidates.Add(item: new Vector3(x: (0.25f * x), y: (0.25f * y), z: (0.25f * z)));
                }
            }
        }
        // A stable sort: equal lengths keep their lexicographic order.
        return [.. candidates.OrderBy(keySelector: static candidate => candidate.LengthSquared())];
    }
    // An axis-aligned world box.
    private readonly record struct Box(Vector3 Low, Vector3 High);
    // A probe the worker lists: its level and cell, whether it lacks a trace against the current geometry, the capture
    // time of the lighting it was last relit under (zero for none), the relights it holds under the current lighting,
    // and its radial priority band and Morton cell order within that band. Seen: a view may read it, or the probes about
    // its hits, and a lighting jump left it owing the views a relight (OwedAfterJump, OwesSeenRelight).
    // Deadline: when its light leaves its level's age bound (DeadlineOf), long.MaxValue for none, which the readiness
    // verdict holds until it lands.
    private readonly record struct Candidate(int Level, (int X, int Y, int Z) Cell, bool Trace, long LitAt, int Band, uint Morton, bool Overdue, bool Stale, int Urgency, bool Visible, bool Seen = false, bool ValidateHits = false, bool Unread = false,
        long Deadline = long.MaxValue);
    // One probe: its geometry (where it stands relative to its cell's centre, the share of its rays that met back faces,
    // whether it lies inside geometry, the geometry it was traced against, its hit buffer, sky shares and surface map
    // in a trace batch's ProbeBlock, and the farthest its rays travelled, which every hit lies within), and its light (its radiance and sky-light cubes and traced-light visibility in a relight batch's
    // LightBlock, the lighting version and capture time it was relit under, and the relights it holds under that
    // version, the sweep it was last relit in and whether that relight moved it past the convergence bound, and the
    // lighting epoch it was relit under and how many relights it holds since the latest jump, at most JumpRelights, and its
    // radiance history: the quarters of fresh rays its cubes weigh, at most SdfMeshProbeRelight.HistoryLimit, and its
    // latest draw, which names the quarter a relight draws and the R2 index it jitters their rays by), and the generation
    // of the publication it was accepted in (Accept, m_generation), by which a reading of the device tells whether the
    // words it read are this entry's. A batch
    // allocates one block of each rather than arrays a probe; a landed block is never written again, so
    // readers outside the gate read it whole. The blocks are named by their registry indices (ProbeStorage.Index), so a
    // probe holds no reference and the probe cache keeps its entries natively.
    private readonly record struct ProbeData(int Geometry, int HitsBlock, int HitIndex, bool Invalid, Vector3 Offset, float Inside,
        int ShadingBlock = 0, int LightIndex = 0, int Lighting = 0, long LitAt = 0L, int Passes = 0, int Sweep = 0, bool Moved = false, int LocalVersion = 0, uint GpuSlot = 0, ulong GpuToken = 0,
        float Reach = 0f, bool ReceivesSurface = false, ulong OpenSkyGroups = 0, int Epoch = 0, int JumpRelights = 0, int History = 0, uint Draws = 0, int Blend = 0,
        bool ClearsCorrection = false, uint RelightRevision = 0, long Generation = 0L) {
        // Whether the latest relight drew its quarter (Blend, SdfMeshProbeRelight.HistoryShift).
        public bool Sampled => (Blend != 0);
        public ProbeBlock? Hits => ProbeStorage.Find<ProbeBlock>(index: HitsBlock);
        public LightBlock? Shading => ProbeStorage.Find<LightBlock>(index: ShadingBlock);
        public ReadOnlySpan<float> Sky => Hits!.Sky(index: HitIndex);
        public ReadOnlySpan<uint> HitWords => Hits!.Hits(index: HitIndex);
        public ReadOnlySpan<uint> Depth => Hits!.Depth(index: HitIndex);
        public ReadOnlySpan<Vector3> Radiance => Shading!.Radiance(index: LightIndex);
        public ReadOnlySpan<Vector3> Local => Shading!.Local(index: LightIndex);
        public ReadOnlySpan<uint> Lights => Shading!.Lights(index: LightIndex);
        public ReadOnlySpan<Vector3> SkyLight => Shading!.SkyLight(index: LightIndex);
        public ReadOnlySpan<Vector3> Correction => Shading!.Correction(index: LightIndex);
        public ReadOnlySpan<Vector3> SkyCorrection => Shading!.SkyCorrection(index: LightIndex);
    }

    // A batch's block storage: words rented from RentedArrays, zeroed, which a batch writes once and the probe cache's
    // entries then name. Its count is the entries of the current tables that name it, plus one its batch holds until it
    // lands; every change of the count is made under the volume's gate. At zero no table the volume publishes names it,
    // so it is retired to the volume's reader epochs, which return its words to the pool only once every hold that could
    // still read it (a reader that took an entry, from a table current then, before the last entry went) has closed: a
    // reader never sees a block's words rewritten by another batch while it reads them.
    // Storage the volume's reader epochs hand back once no hold that could read it is open: a block's words, or a probe
    // cache table no cache publishes any more.
    private abstract class Reclaimable : EpochRetired<Reclaimable> {
        public abstract void Reclaim();
    }
    // The volume's slot words, zeroed, charged to the volume's owner in the row their storage lies in (OwnedBuffer names
    // it), made for one epoch era (StartEra) and installed for one publication (RetireVolume), whose probes alone they
    // hold. Its words are read only while the volume publishes it or under a hold entered before it was retired.
    private sealed class VolumeWords : Reclaimable {
        public static readonly VolumeWords None = new(allocator: null, owner: null, words: 0);

        // The publication the words were installed for (m_publication then), or a negative value before any: the gate's.
        public int Publication = -1;

        private readonly OwnedBuffer<uint> m_words;

        private readonly bool m_device;
        public VolumeWords(IAllocator? allocator, IAllocationObserver? owner, int words, bool device = false, int era = 0) {
            m_device = device;
            Length = words;
            Era = era;
            m_words = OwnedBuffer<uint>.OfLength(allocator: allocator, clear: true,
                length: device ? (words / SdfMeshIrradianceProbe.ProbeWords) * 4 : words, observer: owner);
        }

        public int Length { get; }
        public int Era { get; }
        public bool Device => m_device;
        public long Bytes => (((long)m_words.Capacity) * sizeof(uint));
        public Span<uint> Words => !m_device ? m_words.GetSpan() : throw new InvalidOperationException("Device irradiance has no host payload.");
        public ReadOnlyMemory<uint> Memory => !m_device ? m_words.Memory : throw new InvalidOperationException("Device irradiance has no host payload.");
        public bool Holds(int slot, (int X, int Y, int Z) cell) {
            if (!m_device) { return SdfMeshIrradiance.Holds(Words[(slot * SdfMeshIrradianceProbe.ProbeWords)..], cell); }
            var key = m_words.GetSpan().Slice(slot * 4, 4);
            return key[0] != 0 && key[1] == (uint)cell.X && key[2] == (uint)cell.Y && key[3] == (uint)cell.Z;
        }
        public void StoreKey(int slot, (int X, int Y, int Z) cell) {
            if (!m_device) { throw new InvalidOperationException("Host irradiance stores complete records."); }
            var key = m_words.GetSpan().Slice(slot * 4, 4);
            key[1] = (uint)cell.X; key[2] = (uint)cell.Y; key[3] = (uint)cell.Z;
            Volatile.Write(ref key[0], 1);
        }

        public override void Reclaim() => m_words.Dispose();
    }
    //
    // Every block is registered by an index while its words live, so a probe names its blocks by index (ProbeData) and is
    // a value of no references, which the probe cache's arenas hold natively. Invariant: an index names one block from its
    // registration until the reader epochs reclaim it, and is reused only after: a reader that took a probe under a hold
    // finds the block the probe named, whatever registered since. Enforced: the one door that frees an index is Reclaim,
    // which the epochs call once no hold that could have read the block is open.
    private abstract class ProbeStorage : Reclaimable {
        // The registered blocks by index; zero names none. Readers index it without a lock: a growth publishes a copy, and
        // an entry a reader may still read is never cleared before its block's reclamation.
        private static ProbeStorage?[] Registered = new ProbeStorage?[256];
        private static readonly Stack<int> FreeIndices = new();
        private static readonly Lock RegistryGate = new();
        private static int NextIndex = 1;

        private int m_references = 1;

        protected ProbeStorage(int length, IAllocator? allocator) {
            m_floats = OwnedBuffer<float>.OfLength(allocator: allocator, clear: true, length: length);
            Index = Register(block: this);
        }

        // The block's index in the registry, which the probes that name it carry.
        public int Index { get; }

        // The block an index names, or null for zero.
        public static T? Find<T>(int index) where T : ProbeStorage => ((index == 0) ? null : (T?)Volatile.Read(location: ref Registered)[index]);
        private static int Register(ProbeStorage block) {
            lock (RegistryGate) {
                var index = ((FreeIndices.Count > 0) ? FreeIndices.Pop() : NextIndex++);
                var registered = Registered;

                if (index >= registered.Length) {
                    var grown = new ProbeStorage?[(registered.Length * 2)];

                    registered.CopyTo(array: grown, index: 0);
                    registered = grown;
                }
                registered[index] = block;
                Volatile.Write(location: ref Registered, value: registered);
                return index;
            }
        }
        private void Unregister() {
            lock (RegistryGate) {
                Registered[Index] = null;
                FreeIndices.Push(item: Index);
            }
        }

        protected readonly OwnedBuffer<float> m_floats;
        // The volume whose block bytes this block is counted in (Charge), until it returns its words.
        private SdfMeshIrradiance? m_volume;

        // The bytes the block holds: its object, its words and any hit words it owns.
        public abstract long Bytes { get; }

        // Counts the block's bytes in the volume's running figure (CacheFigures) until it returns its words, so no
        // figure walks the caches' entries.
        public void Charge(SdfMeshIrradiance volume) {
            m_volume = volume;
            _ = Interlocked.Add(location1: ref volume.m_blockBytes, value: Bytes);
        }
        // Moves the volume's figure by a change of the block's bytes made after it was charged.
        protected void Recharge(long change) {
            if (m_volume is { } volume) { _ = Interlocked.Add(location1: ref volume.m_blockBytes, value: change); }
        }

        // Names the block from one more entry; false once it has been retired, when nothing may name it again.
        public bool TryAddReference() {
            if (m_references <= 0) { return false; }
            m_references++;
            return true;
        }
        // Drops one entry's (or the batch's) reference, retiring the block at the last.
        public void Release(ReaderEpochs<Reclaimable> epochs) {
            m_references--;
            if (m_references == 0) { epochs.Retire(item: this); }
        }
        // Returns the words to the pool and the index to the registry; the reader epochs call it once no hold can still read
        // them.
        public override void Reclaim() {
            Recharge(change: -Bytes);
            m_volume = null;
            m_floats.Dispose();
            Unregister();
        }
        // A borrow of the block's floats, which ends when the block is reclaimed.
        protected Span<float> Floats(int start, int length) => m_floats.GetSpan().Slice(start: start, length: length);
        protected Span<uint> Words(int start, int length) => MemoryMarshal.Cast<float, uint>(Floats(start, length));
        // The bytes of the block's floats' storage.
        protected long FloatBytes => (((long)m_floats.Capacity) * sizeof(float));
        public static void Release(in ProbeData probe, ReaderEpochs<Reclaimable> epochs) {
            probe.Hits?.Release(epochs: epochs);
            probe.Shading?.Release(epochs: epochs);
        }
        // Names every block of a probe from one more entry, or none when one of them was retired.
        public static bool TryAddReferences(in ProbeData probe, ReaderEpochs<Reclaimable> epochs) {
            if ((probe.Hits is { } hits) && !hits.TryAddReference()) { return false; }
            if ((probe.Shading is { } shading) && !shading.TryAddReference()) {
                probe.Hits?.Release(epochs: epochs);
                return false;
            }
            return true;
        }
    }

    // The geometry words of one trace batch's probes, each probe's at its index: six sky shares, the packed octahedral
    // surface map and curvature, then the hit buffer, held as the floats' bits so a batch is one allocation.
    // `hits`, when given, is a buffer of at least count * HitWords words the block borrows until ReleaseHits; its words
    // are read only after the batch wrote them. Otherwise the block owns its hit words, from the volume's allocator.
    private sealed class ProbeBlock(int count, IAllocator? allocator, OwnedBuffer<uint>? hits = null, bool payloadHits = true) : ProbeStorage(length: (count * FloatsPerProbe), allocator: allocator) {
        public const int FloatsPerProbe = (6 + SdfMeshIrradianceProbe.DepthWords);

        private readonly bool m_borrowed = (hits is not null);
        private OwnedBuffer<uint>? m_hits = (hits ?? (payloadHits ? HitBuffer(allocator: allocator, count: count) : null));

        public override long Bytes => (FloatBytes + ((m_hits is { } hits) ? (((long)hits.Capacity) * sizeof(uint)) : 0L));

        // Hit words for `count` probes, unwritten.
        public static OwnedBuffer<uint> HitBuffer(IAllocator? allocator, int count) => OwnedBuffer<uint>.OfLength(allocator: allocator, clear: false, length: (count * SdfMeshProbeDepth.HitWords));
        public void ReleaseHits() {
            var before = Bytes;

            if (!m_borrowed) { m_hits?.Dispose(); }
            m_hits = null;
            Recharge(change: (Bytes - before));
        }
        public override void Reclaim() {
            ReleaseHits();
            base.Reclaim();
        }
        public Span<float> Sky(int index) => Floats(length: 6, start: (index * FloatsPerProbe));
        public Span<uint> Depth(int index) => Words(length: SdfMeshIrradianceProbe.DepthWords, start: ((index * FloatsPerProbe) + 6));
        public Span<uint> Hits(int index) => (m_hits ?? throw new InvalidOperationException(message: "Runtime hit words are resident on the GPU.")).GetSpan().Slice(length: SdfMeshProbeDepth.HitWords, start: (index * SdfMeshProbeDepth.HitWords));
    }
    // The light words of one relight batch's probes, each probe's at its index: the radiance cube (18 floats), the part of
    // it the point and spot lights and emission send (18 floats), its traced-light visibility words, then its sky-light
    // cube (18 floats).
    private sealed class LightBlock(int count, LightInputs inputs, IAllocator? allocator, bool device = false) : ProbeStorage(length: (count * (device ? SdfMeshIrradianceProbe.LightWords : FloatsPerProbe)), allocator: allocator) {
        public LightInputs Inputs { get; } = inputs;
        public bool Device { get; } = device;
        public const int FloatsPerProbe = (90 + SdfMeshIrradianceProbe.LightWords);

        public override long Bytes => FloatBytes;

        public Span<Vector3> Radiance(int index) => Cube(index, 0);
        public Span<Vector3> Local(int index) => Cube(index, 18);
        public Span<uint> Lights(int index) => Words(length: SdfMeshIrradianceProbe.LightWords,
            start: Device ? index * SdfMeshIrradianceProbe.LightWords : ((index * FloatsPerProbe) + 36));
        public Span<Vector3> SkyLight(int index) => Cube(index, 36 + SdfMeshIrradianceProbe.LightWords);
        public Span<Vector3> Correction(int index) => Cube(index, 54 + SdfMeshIrradianceProbe.LightWords);
        public Span<Vector3> SkyCorrection(int index) => Cube(index, 72 + SdfMeshIrradianceProbe.LightWords);
        private Span<Vector3> Cube(int index, int offset) {
            if (Device) { throw new InvalidOperationException("Device lighting requires an explicit readback."); }
            return MemoryMarshal.Cast<float, Vector3>(Floats(index * FloatsPerProbe + offset, 18));
        }
    }
    // One level of the volume: its probes by cell, its window's first cell, the slots of its window still lacking a
    // measurement of their own cell, the slots composed since its last publication, and the window views read. Its
    // state is the volume's gate's, except the cache, which readers take through its published entries.
    private sealed class Level(int index, ReaderEpochs<Reclaimable> blocks, IAllocator allocator, WorkCounterSet counters) {
        public int Index { get; } = index;
        public ProbeCache Cache { get; } = new(allocator: allocator, blocks: blocks, counters: counters);
        public MarkedIndexSet Changed { get; } = new();

        public (int X, int Y, int Z) Low;
        public int Unwritten;
        public SdfMeshIrradianceWindow Published;
    }
    // A camera's sample: its hit buffer and sky shares, traced once per cell and geometry, and its radiance cube as last
    // relit; bounded by the frame's view count, not by how far the camera has travelled. Its mutable parts change under
    // the volume's gate.
    private sealed class CameraSample((int X, int Y, int Z) Cell, int Geometry, Vector3 Position) {
        public (int X, int Y, int Z) Cell { get; } = Cell;
        public int Geometry { get; } = Geometry;
        public Vector3 Position { get; } = Position;
        public uint[] Hits { get; } = new uint[SdfMeshProbeDepth.HitWords];
        public float[] Sky { get; } = new float[6];
        public Vector3[] Radiance { get; } = new Vector3[6];
        public Vector3[] Local { get; } = new Vector3[6];
        public Vector3[] SkyLight { get; } = new Vector3[6];

        public bool Invalid { get; set; }
        public int Lighting { get; set; }
        public int LocalVersion { get; set; }
        public bool Settled { get; set; }
    }
    // The probes a read gathers (GatherSlots), held without an allocation on the hot path.
    [System.Runtime.CompilerServices.InlineArray(GatherSlots)]
    private struct Corners {
        private ProbeData m_first;
    }
    // A static point or spot light the probes trace: its index in the lights table, and its record's position, colour,
    // intensity over pi, range, cone and bounce gain.
    private readonly record struct TracedLight(int Index, Vector3 Position, Vector3 Color, float Weight, float Range, float VisibilityReach, Vector3 SpotAxis, float SpotOffset, float Bounce);
    // An emitting patch of the scene under a lighting: the patch, the radiance it emits in nits (its material's albedo
    // times emissive and bleed, times the emission gain), and its range, past which it gives a white surface facing it
    // less than SdfPhotometry.RangeThreshold of display white at the world's brightest exposure, as a point light's and a
    // screen's range are sized.
    private readonly record struct TracedEmitter(SdfMeshEmitter Patch, Vector3 Radiance, float Range);
    // Everything a lighting's emitters are computed from: the scene's patches and the program's materials (by array, which a
    // capture never writes), the gain on the radiance they emit, and the exposure gain their ranges are sized at. Equal
    // inputs give equal emitters in equal order.
    private readonly record struct EmitterInputs(SdfMeshEmitter[] Patches, SdfMaterial[] Materials, float Emission, float Range);
    // A tier's volume: its levels (LevelsOf), each measured level's slots after the finer measured levels' in the volume,
    // whether hits reflect the bounce the volume holds about them (any bounce the frame asks for), the reach of its rays
    // (the frame's far distance), and the finest level it measures (SdfFrame.IndirectLevels). A finer level holds no
    // slot: the volume, its device tables and its hit cache hold the measured levels alone, so a world behind a small
    // glass that reads its coarse levels stores those. Such a level is never listed, refilled or published, and the
    // views and the relight read it as unpublished, with no dims (StoredDimsOf) and zero spacing, so the kernels' level
    // base (sdfMeshIrradianceBase) and OffsetOf agree.
    private readonly record struct Layout(SdfMeshIrradianceLevel[] Levels, bool Bounce, float Reach, int Finest) {
        public Vector3 Spacing => Levels[0].Spacing;
        public (int X, int Y, int Z) Dims => Levels[0].Dims;

        // Whether the volume measures a level: one the frame's views read.
        public bool Measures(int level) => (level >= Finest);
        public Vector3 SpacingOf(int level) => Levels[level].Spacing;
        // A level's window size, measured or not: where its window would stand.
        public (int X, int Y, int Z) DimsOf(int level) => Levels[level].Dims;
        // A level's window size as the volume stores and publishes it: none for a level it does not measure.
        public (int X, int Y, int Z) StoredDimsOf(int level) => (Measures(level: level) ? Levels[level].Dims : default);
        // The slots a level holds in the volume: none for a level it does not measure.
        public int CountOf(int level) => (Measures(level: level) ? Levels[level].Count : 0);
        public int OffsetOf(int level) {
            var offset = 0;

            for (var finer = 0; (finer < level); finer++) { offset += CountOf(level: finer); }
            return offset;
        }

        public int TotalCount => OffsetOf(level: SdfMeshIrradianceProbe.Levels);

        public SdfMeshIrradianceWindow WindowOf(int level, (int X, int Y, int Z) low) =>
            new(Dims: DimsOf(level: level), Low: low, Spacing: SpacingOf(level: level));
        // The layout a frame asks for; `levels` is how many levels its views read from the coarsest, zero for every one.
        public static Layout Of(SdfIndirectTier tier, int? bounces, float reach, int levels, SdfIndirectWindow window) => new(
            Bounce: ((bounces ?? 1) > 0),
            Finest: FinestOf(levels: levels),
            Levels: AuthoredLevels(tier: tier, window: window),
            Reach: reach
        );
    }

    /// <summary>Returns the finest level a volume measures for a frame whose views read <paramref name="levels"/> of its
    /// levels counted from the coarsest (<see cref="SdfFrame.IndirectLevels"/>).</summary>
    /// <param name="levels">The levels read, counted from the coarsest; zero or less, or past
    /// <see cref="SdfMeshIrradianceProbe.Levels"/>, reads every level.</param>
    /// <returns>The finest level measured, zero (the finest of all) for every level.</returns>
    public static int FinestOf(int levels) => (((levels <= 0) || (levels >= SdfMeshIrradianceProbe.Levels)) ? 0 : (SdfMeshIrradianceProbe.Levels - levels));
    // Lighting.Capture's workspace: the frame thread's lists, which every capture refills.
    private sealed class CaptureScratch {
        public List<SdfLight> Lights { get; } = [];
        public List<int> Indices { get; } = [];
        public List<TracedLight> Points { get; } = [];
        public List<TracedEmitter> Emitters { get; } = [];
    }

    private readonly CaptureScratch m_captureScratch = new();

    // The lighting the probes are relit under: its version and when it was captured, the directional lights, the static
    // point and spot lights, the program's materials, the gains and sources, and the radiance the sky sends along each
    // hit texel's ray.
    private sealed class Lighting {
        public required int Version { get; init; }
        // The version of the part of the lighting the point and spot lights and emission make; it advances only when
        // that part changes, so a relight reuses each probe's local cube across a moving sun.
        public required int LocalVersion { get; init; }
        // The version of the lights' part of the local lighting: the local part without the scene's materials.
        public required int LightsVersion { get; init; }
        // The version of the latest capture, this one or an earlier, that replaced the one before it in a jump (its
        // directionals or its sky jumped, Jumps, or its local version moved, a recolour included); zero for none. A probe
        // relit before it owes the views relights where they may read it (OwedAfterJump, OwesSeenRelight).
        public int Jump { get; init; }
        // How many captures jumped in the light itself (their directionals jumped or their lights' version moved), this one
        // included; zero for none. A probe relit under another epoch holds light from before such a jump: it is due
        // (ChangeOf), and no relight's bounce or camera sample reads it (SdfMeshIrradianceProbe.EpochMask, Current).
        public int Epoch { get; init; }
        public required long CapturedAt { get; init; }
        public bool Direct { get; init; }
        public bool Emission { get; init; }
        public bool Feedback { get; init; }
        public required SdfIndirectGains Gains { get; init; }
        public required LightInputs Inputs { get; init; }
        public SdfLight[] Lights => Inputs.Directions;
        // Each directional light's index in the frame's lights table, beside it in Lights.
        public required int[] LightIndices { get; init; }
        public required SdfMaterial[] Materials { get; init; }
        public required TracedLight[] Points { get; init; }
        // The emitting patches every relight samples from the probe's centre (AddEmitters): the scene's that emit under the
        // capture (MaterialEmitters), then the openings' (SdfWorldTables.OpeningLights) under the screens source.
        public required TracedEmitter[] Emitters { get; init; }
        // The emitting patches of the scene installed at the capture (SdfMeshIrradianceScene.Emitters) that emit under it;
        // none with the emission source off.
        public required TracedEmitter[] MaterialEmitters { get; init; }
        // What MaterialEmitters were made from, which a capture of equal inputs reads MaterialEmitters again as.
        public required EmitterInputs EmitterInputs { get; init; }
        // The appearance the materials were copied from, which a later capture of the same appearance reuses. Never the
        // program: a capture outlives it in pending reads (a camera sample's), and would keep its words alive.
        public required SdfAppearance Appearance { get; init; }
        public bool Sky { get; init; }
        // The sky's radiance about each hit texel's ray, gain applied (SdfMeshProbeDepth.SkyRadiance) and snapped on the
        // authored grid, zero with the sky source off: what a probe's open ray carries, and the only sky a relight or a
        // meter reads, so it is also the capture's identity (SkyMatches).
        public Vector3[] SkyTexels => Inputs.Sky;
        public float SkyPeak { get; init; }
        // The label of the sources the sky reading the capture holds was projected from; public for a capture holding none.
        public DeliveryLabel SkyLabel { get; init; } = DeliveryLabel.ForSource(source: DeliveryPublicSource.Host);

        public SdfMaterial MaterialAt(int index) =>
            (((index >= 0) && (index < Materials.Length)) ? Materials[index] : new SdfMaterial(Albedo: new Vector3(value: 0.5f)));
        // Whether another capture's sky lights the probes as this one's does. Exact: every sky texel equal, so a kept
        // capture relights exactly as the replacement would. Otherwise every texel's every channel within SkyTolerance of
        // its own value in either capture: the relight sums texels with non-negative weights, so no probe's sky light moves
        // by more than that share, even a probe that sees the sky through a few rays, and a dim channel counts however
        // bright the others are.
        public bool SkyMatches(Lighting other, bool exact) {
            if (Sky != other.Sky) { return false; }
            if (exact) { return SkyTexels.AsSpan().SequenceEqual(other: other.SkyTexels); }
            for (var index = 0; (index < SkyTexels.Length); index++) {
                var bound = (Vector3.Max(value1: Vector3.Abs(value: SkyTexels[index]), value2: Vector3.Abs(value: other.SkyTexels[index])) * SkyTolerance);
                var difference = Vector3.Abs(value: (SkyTexels[index] - other.SkyTexels[index]));

                if ((difference.X > bound.X) || (difference.Y > bound.Y) || (difference.Z > bound.Z)) { return false; }
            }
            return true;
        }
        // A directional's turn between two captures that is a jump: the squared chord of five degrees.
        private static readonly float JumpChordSquared = MathF.Pow(x: (2f * MathF.Sin(x: float.DegreesToRadians(degrees: 2.5f))), y: 2f);
        // A directional's, or a lit sky texel's, relative change of light in one channel between two captures that is a jump.
        private const float JumpShare = 0.25f;

        // Whether a capture's lights replace the previous capture's in one step past what steady motion brings between two
        // captures. The directionals jump when one came, went or changed its shadow role, the grid changed, or one turned
        // past JumpChordSquared or changed its light by more than JumpShare (a clock scrubbed or jumped); the sky jumps when
        // a lit texel's channel changed by more than JumpShare (a sky recoloured or switched). A sun or sky the clock moves
        // changes a fraction of that between captures, so its relight stays on the age budget. A capture jumps when either
        // does or its local lighting changed (a lamp a rule switches, a dimmer, an edit), and a jump clears every relit
        // probe's correction, which was measured under the light it replaced; only the directionals' jump and the lights'
        // key start an epoch.
        private static (bool Directionals, bool Sky) Jumps(LightInputs before, LightInputs after) {
            if ((before.Roles != after.Roles) || (before.Grid != after.Grid)) { return (Directionals: true, Sky: true); }

            var delta = LightDelta.Between(after: after, before: before);

            return (Directionals: ((delta.DirectionSquared > JumpChordSquared) || (delta.EnergyShare > JumpShare)), Sky: (delta.SkyShare > JumpShare));
        }
        // Captures a frame's lighting; the materials are the previous capture's while the program is the same one.
        // The workspace is the caller's, refilled by every capture; a capture keeps only copies of what it holds. `openings`
        // are the openings' patches as RefreshLighting keyed them (OpeningEmitters).
        // `sky` is the device's map of the frame's sky as the staging read it (RefreshLighting), null for none, read when the
        // sky lights the volume.
        public static Lighting Capture(MultisetDigest roles, SdfFrame frame, SdfLights captureLights, Lighting? previous, int version, int localVersion, int lightsVersion, CaptureScratch scratch, long capturedAt, SdfMeshEmitter[] patches, ReadOnlySpan<TracedEmitter> openings,
            SdfSkyReading? sky) {
            var lights = scratch.Lights;
            var indices = scratch.Indices;
            var points = scratch.Points;

            lights.Clear();
            indices.Clear();
            points.Clear();
            var records = captureLights.Records;

            for (var index = 0; (index < captureLights.Count); index++) {
                var light = records[index];

                if ((light.Kind == SdfLightKind.Directional) && (light.Weight > 0f)) {
                    lights.Add(item: RelitDirectional(light: in light));
                    indices.Add(item: index);
                } else if (light.IsTraced && (light.Kind == SdfLightKind.Face)) {
                    // A face is traced for its visibility entry alone: no bounce range, weight or bounce, so no hit is shaded by
                    // it (Shade, sdfProbeShade) and its visibility entry is the probe's view of its center (Relight).
                    points.Add(item: new TracedLight(Bounce: 0f, Color: Vector3.Zero, Index: index, Position: light.Direction, Range: 0f, VisibilityReach: light.Param, SpotAxis: Vector3.Zero, SpotOffset: 1f, Weight: 0f));
                } else if (light.IsTraced) {
                    // Every traced light, a dark one included: its visibility entry is the geometry's (Relight), and its
                    // range, zero while it is dark, bounds only its bounce. A line is traced as a point at its midpoint
                    // carrying its whole intensity, shining alike every way, its range widened by its half length so the
                    // point's sphere holds the line's capsule (SdfLightKind.Line).
                    var lineReach = (light.Param + (0.5f * light.LineLength));

                    points.Add(item: ((light.Kind == SdfLightKind.Line)
                        ? new TracedLight(Bounce: light.Bounce, Color: light.Color, Index: index, Position: light.Direction, Range: lineReach, VisibilityReach: lineReach, SpotAxis: Vector3.Zero, SpotOffset: 1f, Weight: (light.Weight * light.LineLength))
                        : new TracedLight(Bounce: light.Bounce, Color: light.Color, Index: index, Position: light.Direction, Range: light.Param, VisibilityReach: light.Param, SpotAxis: light.SpotAxis, SpotOffset: light.SpotOffset, Weight: light.Weight)));
                }
            }

            var skyTexels = new Vector3[SdfMeshProbeDepth.HitCount];
            var sources = frame.IndirectSources;
            var skyPeak = 0f;

            if (((sources & SdfIndirectSources.Sky) != 0) && (sky is not null)) {
                var radiance = sky.Radiance;

                for (var texel = 0; (texel < skyTexels.Length); texel++) { skyTexels[texel] = (radiance[texel] * frame.IndirectGains.Sky); }
                frame.IndirectLightingGrid.SnapRadiance(values: skyTexels);
                skyPeak = frame.IndirectLightingGrid.SnapScalar(value: sky.PeakLuminance);
            }

            var materials = (ReferenceEquals(objA: previous?.Appearance, objB: frame.Program.Appearance) ? previous!.Materials : [.. frame.Program.Appearance.Materials]);
            var emits = (((sources & SdfIndirectSources.Emission) != 0) && (frame.IndirectGains.Emission > 0f));
            // The emitters are a function of the patches, the materials they read and the two gains, so a capture made from
            // the same values as the one before (a sun that moved, a sky that changed) has the same emitters: the array the
            // earlier capture published, which is never written, stands for them.
            var emitted = new EmitterInputs(Emission: (emits ? frame.IndirectGains.Emission : 0f), Materials: (emits ? materials : []), Patches: (emits ? patches : []), Range: (emits ? frame.Exposure.BrightestGain : 0f));
            TracedEmitter[] emitters;

            if ((previous is not null) && (previous.EmitterInputs == emitted)) {
                emitters = previous.MaterialEmitters;
            } else {
                var traced = scratch.Emitters;

                traced.Clear();
                if (emits) {
                    foreach (var patch in patches) {
                        if (((uint)patch.Material) >= ((uint)materials.Length)) { continue; }

                        var material = materials[patch.Material];
                        // A display's glass casts what it shows (SdfPhotometry.AdaptedLuminance), taken at the world's
                        // brightest exposure, where the light it casts is seen: the volume holds one answer for every view.
                        var shown = SdfPhotometry.AdaptedLuminance(adaptation: material.EmissiveAdaptation, exposure: emitted.Range, luminance: material.Emissive);
                        var radiance = (((material.Albedo * shown) * (material.Bleed ?? Vector3.One)) * frame.IndirectGains.Emission);
                        var range = SdfPhotometry.RangeOf(exposure: emitted.Range, weight: ((SdfPhotometry.LuminanceOf(color: radiance) * patch.MostProjectedArea) / MathF.PI));

                        if (range > 0f) { traced.Add(item: new TracedEmitter(Patch: patch, Radiance: radiance, Range: range)); }
                    }
                }
                emitters = [.. traced];
            }

            var inputs = new LightInputs([.. lights], roles, skyTexels, frame.IndirectLightingGrid);
            var (directionals, skyJumps) = ((previous is not null) ? Jumps(after: inputs, before: previous.Inputs) : (Directionals: false, Sky: false));
            var jumps = ((previous is not null) && (directionals || skyJumps || (localVersion != previous.LocalVersion)));
            var lightJumps = ((previous is not null) && (directionals || (lightsVersion != previous.LightsVersion)));

            return new Lighting {
                Version = version,
                LocalVersion = localVersion,
                LightsVersion = lightsVersion,
                Jump = (jumps ? version : (previous?.Jump ?? 0)),
                Epoch = (lightJumps ? (previous!.Epoch + 1) : (previous?.Epoch ?? 0)),
                CapturedAt = capturedAt,
                SkyPeak = skyPeak,
                Direct = ((sources & SdfIndirectSources.Direct) != 0),
                Emission = ((sources & SdfIndirectSources.Emission) != 0),
                Feedback = ((sources & SdfIndirectSources.Feedback) != 0),
                Gains = frame.IndirectGains,
                Inputs = inputs,
                LightIndices = [.. indices],
                Appearance = frame.Program.Appearance,
                Materials = materials,
                Points = [.. points],
                Emitters = (openings.IsEmpty ? emitters : [.. emitters, .. openings]),
                MaterialEmitters = emitters,
                EmitterInputs = emitted,
                Sky = ((sources & SdfIndirectSources.Sky) != 0),
                SkyLabel = ((((sources & SdfIndirectSources.Sky) != 0) && (sky is not null)) ? sky.Label : DeliveryLabel.ForSource(source: DeliveryPublicSource.Host)),
            };
        }
    }
}
