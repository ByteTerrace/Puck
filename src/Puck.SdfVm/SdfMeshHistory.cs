using System.Numerics;
using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>The observed incarnation of one staged surface: its nonzero generation and whether its previous
/// matrix must start at the current matrix. The same generation validates GPU visibility and detail history.</summary>
/// <param name="Generation">The observed cell generation, never zero and never reused by that cell.</param>
/// <param name="Seed">Whether this observation starts a new surface incarnation at its index.</param>
/// <param name="PoseCut">Whether the incarnation's pose history starts over too: a seed for any cause but glass or a
/// material frame at the same placement. A draw riding its frame slot takes its previous pose from the slot's previous
/// row, which such a cut seeds.</param>
public readonly record struct SdfMeshObservation(uint Generation, bool Seed, bool PoseCut = false);
/// <summary>One staged draw table's history owner. Indices are transient addresses; changing an occupant or surface
/// frame starts a new nonzero generation. A change of the surface a row's look shows is its look entry's generation's
/// (<see cref="SdfMeshRecord.EntryGenerationWord"/>), which every GPU history compares beside this one, so a tier swap
/// keeps the row's generation and its pose moving continuously. Retirement releases keys but preserves generations, so a
/// later grow/reuse cannot adopt the GPU history still stored for a former occupant.</summary>
public sealed class SdfMeshHistory {
    // Declaring a kind is what lists it in ProcessWork: the static properties below initialize in textual order after
    // this field, and ProcessWork reads the closed list last.
    private static readonly WorkKindRegistry Registry = new();

    /// <summary>Counts staging observations; unchanged incremental records need none.</summary>
    public static WorkKind Observed { get; } = Registry.Declare(name: "sdf.instances.observed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts draw rows scanned only when transform cuts or unknown provenance may invalidate mesh history.</summary>
    public static WorkKind ReseatDrawsScanned { get; } = Registry.Declare(name: "sdf.instances.reseat.draws-scanned", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts root/member slot dependency tests while resolving transform cuts.</summary>
    public static WorkKind ReseatDependenciesChecked { get; } = Registry.Declare(name: "sdf.instances.reseat.dependencies-checked", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts vertex-member bytes submitted to membership searches for a potentially cut skin member.</summary>
    public static WorkKind ReseatMemberBytesChecked { get; } = Registry.Declare(name: "sdf.instances.reseat.member-bytes-checked", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts transform windows with unknown/full provenance, conservatively cutting dependent draws.</summary>
    public static WorkKind ReseatFallbacks { get; } = Registry.Declare(name: "sdf.instances.reseat.fallbacks", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts staged observations forced to a new generation by a root or used member transform cut.</summary>
    public static WorkKind Reseated { get; } = Registry.Declare(name: "sdf.instances.reseated", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts observations starting a new surface incarnation.</summary>
    public static WorkKind Seeded { get; } = Registry.Declare(name: "sdf.instances.seeded", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts live cells retired by absence or a vanished suffix.</summary>
    public static WorkKind Retired { get; } = Registry.Declare(name: "sdf.instances.retired", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts continuous observations whose object-to-world matrix changed.</summary>
    public static WorkKind MatricesChanged { get; } = Registry.Declare(name: "sdf.instances.matrices.changed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts matrix bytes changed by continuous motion, excluding newly seeded history.</summary>
    public static WorkKind MatrixBytesChanged { get; } = Registry.Declare(name: "sdf.instances.matrix-bytes.changed", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts mesh matrix rows copied on the GPU, including bounded run coarsening and seeds.</summary>
    public static WorkKind HistoryRowsCopied { get; } = Registry.Declare(name: "sdf.instances.history.rows-copied", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts mesh-history payload bytes read and written on the GPU, once per copied byte, excluding requests.</summary>
    public static WorkKind HistoryBytesCopied { get; } = Registry.Declare(name: "sdf.instances.history.bytes-copied", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts copy-request bytes written by the host; no matrix payload is uploaded for history.</summary>
    public static WorkKind HistoryRequestBytes { get; } = Registry.Declare(name: "sdf.instances.history.request-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts batched mesh-history copy dispatches.</summary>
    public static WorkKind HistoryDispatches { get; } = Registry.Declare(name: "sdf.instances.history.dispatches", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts records packed by full or incremental staging, independently of GPU transfer coalescing.</summary>
    public static WorkKind RecordsPacked { get; } = Registry.Declare(name: "sdf.instances.records.packed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts bytes assigned by full or dependency-aware record packing, not device transfer bytes.</summary>
    public static WorkKind RecordBytesPacked { get; } = Registry.Declare(name: "sdf.instances.record-bytes.packed", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts skinned draws' placed bounds the tables derived as their members moved, the only boxes a staging
    /// computes: every other draw's box is its look entry's placed by its record (<see cref="SdfMeshRegion.ReadBox"/>).</summary>
    public static WorkKind SkinBoundsComputed { get; } = Registry.Declare(name: "sdf.instances.skin-bounds.computed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts look entries a staging wrote: an entry whose look, standing or placement changed.</summary>
    public static WorkKind EntriesWritten { get; } = Registry.Declare(name: "sdf.instances.entries.written", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts look entries a staging switched to another surface (another mesh, or a return from absent or
    /// empty): each takes a new generation, which resets every history of every draw naming it with no write to
    /// those draws.</summary>
    public static WorkKind EntriesSwitched { get; } = Registry.Declare(name: "sdf.instances.entries.switched", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the rows naming a changed entry that a staging visited for what their look feeds besides the GPU:
    /// motion scopes, shadow damage, static casters, bent and posed rows. A change of a static look's surface owes its
    /// damage at every placement, which this bounds.</summary>
    public static WorkKind EntryRowsVisited { get; } = Registry.Declare(name: "sdf.instances.entries.rows-visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts incremental draw comparisons, including records whose packed bytes stand unchanged.</summary>
    public static WorkKind RecordsCompared { get; } = Registry.Declare(name: "sdf.instances.records.compared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts incremental draws whose pose, host metadata or history cut required packing.</summary>
    public static WorkKind RecordsChanged { get; } = Registry.Declare(name: "sdf.instances.records.changed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts changed records packed as poses: a draw whose matrix alone moved, written without an
    /// observation or a placement lookup (a share of <see cref="RecordsChanged"/>).</summary>
    public static WorkKind RecordsPosed { get; } = Registry.Declare(name: "sdf.instances.records.posed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts incremental packed words that differ, before upload-run merging and coarsening.</summary>
    public static WorkKind PackedWordsChanged { get; } = Registry.Declare(name: "sdf.instances.packed-words.changed", unit: "words", workClass: WorkClass.Pacing);
    /// <summary>Counts changes to the geometry/copy correspondence used to dress a frame.</summary>
    public static WorkKind DressTopologyBuilds { get; } = Registry.Declare(name: "sdf.instances.dress.topology-builds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts retained dressed records rewritten by pose or metadata changes.</summary>
    public static WorkKind DressedRecordsUpdated { get; } = Registry.Declare(name: "sdf.instances.dress.records-updated", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts retained bindings available to a dress call's pose update, including unchanged bindings.</summary>
    public static WorkKind DressPoseCandidates { get; } = Registry.Declare(name: "sdf.instances.dress.pose-candidates", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts retained bindings actually visited to update their draw pose.</summary>
    public static WorkKind DressBindingsVisited { get; } = Registry.Declare(name: "sdf.instances.dress.bindings-visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts moved slots a dress left unwalked because they moved at the units their bindings were posed at,
    /// so none of the rows riding them could change.</summary>
    public static WorkKind DressSlotsSpared { get; } = Registry.Declare(name: "sdf.instances.dress.slots-spared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts object-to-world matrix constructions while dressing, before reuse by surfaces or chunks.</summary>
    public static WorkKind DressMatricesComputed { get; } = Registry.Declare(name: "sdf.instances.dress.matrices-computed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts bake groups a dress walked to reconcile their drawn meshes and copies; a dress whose bake
    /// product and copy layout stand walks none.</summary>
    public static WorkKind DressGroupsVisited { get; } = Registry.Declare(name: "sdf.instances.dress.groups-visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts dresses that kept every group's rows because the bake's product and copy layout stood.</summary>
    public static WorkKind DressGroupsStood { get; } = Registry.Declare(name: "sdf.instances.dress.groups-stood", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts rigid copies the dresser and the bake read to find the copies that changed: every copy when the
    /// copy journal cannot prove an incremental window, otherwise the journal's changed runs.</summary>
    public static WorkKind DressCopiesVisited { get; } = Registry.Declare(name: "sdf.instances.dress.copies-visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts rebuilds of a bake's whole copy index, each of which has its dresser reconcile every group: a frame
    /// whose template ranges or asset slots moved, whose copy journal lost its window across a change of the count, whose
    /// program no longer shares the field, or that changed most of its copies.</summary>
    public static WorkKind DressCopyIndexWhole { get; } = Registry.Declare(name: "sdf.instances.dress.copy-index-whole", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts updates of a bake's copy index confined to the copies the journal named, each of which has its
    /// dresser reconcile only the groups whose copies changed.</summary>
    public static WorkKind DressCopyIndexNarrow { get; } = Registry.Declare(name: "sdf.instances.dress.copy-index-narrow", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the look entries a dress wrote because a group's look moved (its mesh, floor, tier, material or
    /// trace) or its entries were laid out: at most a group's stride a change of look, however many placements it
    /// has.</summary>
    public static WorkKind DressEntriesRelooked { get; } = Registry.Declare(name: "sdf.instances.dress.entries-relooked", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the records a dress bound because a group was laid out from empty (new, canonical, adopted from a
    /// group drawn otherwise, or a group drawn once in pieces whose rows carry each piece's identity): a share of
    /// <see cref="DressedRecordsUpdated"/>.</summary>
    public static WorkKind DressRecordsLaid { get; } = Registry.Declare(name: "sdf.instances.dress.records-laid", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the records a dress bound because a group's stride changed (it grew to a look with more pieces
    /// than any before, or shrank after its looks stayed under it): a share of <see cref="DressedRecordsUpdated"/>.</summary>
    public static WorkKind DressRecordsRestrided { get; } = Registry.Declare(name: "sdf.instances.dress.records-restrided", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the records a dress bound because a group's pages were laid again into one (they held more than
    /// three times its placements): a share of <see cref="DressedRecordsUpdated"/>. A group whose placements grow adds a
    /// page and binds only the placements that joined.</summary>
    public static WorkKind DressRecordsRelaid { get; } = Registry.Declare(name: "sdf.instances.dress.records-relaid", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the records a dress bound for the placements a change of a group's copies moved: a share of
    /// <see cref="DressedRecordsUpdated"/>.</summary>
    public static WorkKind DressRecordsReseated { get; } = Registry.Declare(name: "sdf.instances.dress.records-reseated", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the records a dress bound for copies that draw a mesh of their own: a share of
    /// <see cref="DressedRecordsUpdated"/>.</summary>
    public static WorkKind DressRecordsOwn { get; } = Registry.Declare(name: "sdf.instances.dress.records-own", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts draw rows walked to refresh the staging owner's mesh claims.</summary>
    public static WorkKind StagingClaimRecords { get; } = Registry.Declare(name: "sdf.instances.staging.claim-records", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts draw rows submitted to the mesh placement planner.</summary>
    public static WorkKind StagingPlanRecords { get; } = Registry.Declare(name: "sdf.instances.staging.plan-records", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts changed-run rows checked for mesh replacement before reusing the placement plan.</summary>
    public static WorkKind StagingMeshChecks { get; } = Registry.Declare(name: "sdf.instances.staging.mesh-checks", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the rows a dress changed the owner of, whole: every row of a bake group whose mesh, piece count or
    /// copies changed, of the host's list when its count changed, and each host row or instance mesh that names another
    /// mesh. It is what a table whose owners keep their rows would write for the frame.</summary>
    public static WorkKind RowsOwnedChanged { get; } = Registry.Declare(name: "sdf.instances.rows.owned.changed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts live rows yielded by the table's whole-table enumeration.</summary>
    public static WorkKind RowsWalkedWhole { get; } = Registry.Declare(name: "sdf.instances.rows.walked-whole", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the passes that resolve hits from a target recorded under another revision of its writer's
    /// motion scope than the scope now holds (<see cref="SdfMotionScope.Revision"/>), so a record the target may name
    /// changed since: a surface pass reading a mesh target, a views or resolve pass reading visibility records, a glass
    /// shading pass reading a glass target. Zero on a correct run; the hit door bounds such a read, but cannot tell an
    /// occupant that is in bounds from the one the target named.</summary>
    public static WorkKind TargetsStale { get; } = Registry.Declare(name: "sdf.instances.targets.stale", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the times the mesh region ordered its owed meshes for landing.</summary>
    public static WorkKind LandingOrders { get; } = Registry.Declare(name: "sdf.instances.landing.orders", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the draw rows whose demand priority the landing order measured.</summary>
    public static WorkKind LandingRowsOrdered { get; } = Registry.Declare(name: "sdf.instances.landing.rows-ordered", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Counts the owed meshes a staging visited to order or account the landing.</summary>
    public static WorkKind LandingMeshesVisited { get; } = Registry.Declare(name: "sdf.instances.landing.meshes-visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the most rows one staging submitted to the mesh placement planner since the peaks were last
    /// cleared.</summary>
    public static WorkKind PeakRowsPlanned { get; } = Registry.DeclarePeak(name: "sdf.instances.peak.rows.planned", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the most rows one staging's draw list held since the peaks were last cleared.</summary>
    public static WorkKind PeakRowsExtent { get; } = Registry.DeclarePeak(name: "sdf.instances.peak.rows.extent", unit: "count", workClass: WorkClass.Pacing);

    private static readonly WorkKind[] RowsPackedKinds = DeclareCauses(peak: false, prefix: "sdf.instances.rows.packed");
    private static readonly WorkKind[] FramesKinds = DeclareCauses(peak: false, prefix: "sdf.instances.frames");
    private static readonly WorkKind[] FramesOverChunkKinds = DeclareCauses(peak: false, prefix: "sdf.instances.frames.over-chunk");
    private static readonly WorkKind[] PeakRowsPackedKinds = DeclareCauses(peak: true, prefix: "sdf.instances.peak.rows.packed");
    private static readonly WorkKind[] TopologyBuildKinds = DeclareTopologyReasons();
    private static readonly WorkKind[] RowsWrittenKinds = DeclareOwners(prefix: "sdf.instances.rows.written", carried: true);
    private static readonly WorkKind[] RowsClippedKinds = DeclareOwners(prefix: "sdf.instances.rows.clipped", carried: false);
    private static readonly WorkKind[] RowsRestoredKinds = DeclareOwners(prefix: "sdf.instances.rows.restored", carried: false);

    /// <summary>Gets process-lifetime observations from every staged table. These counts never enter simulation state.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.instances", kinds: Registry.Kinds);

    /// <summary>Gets actual staged writes by source owner kind, with carried rows counted separately.</summary>
    public static WorkKind RowsWrittenOf(SdfMeshRows.Owner owner) => RowsWrittenKinds[OwnerKind(owner: owner)];
    /// <summary>Gets rows derived under a clip by source owner kind.</summary>
    public static WorkKind RowsClippedOf(SdfMeshRows.Owner owner) => RowsClippedKinds[OwnerKind(owner: owner)];
    /// <summary>Gets rows whose ended clip restored their author's base draw, by source owner kind.</summary>
    public static WorkKind RowsRestoredOf(SdfMeshRows.Owner owner) => RowsRestoredKinds[OwnerKind(owner: owner)];

    private static int OwnerKind(SdfMeshRows.Owner owner) => ((owner.CopiedRow >= 0) ? 3 : ((owner.Host >= 0) ? 0 : (owner.RigidCopy ? 1 : 2)));
    private static WorkKind[] DeclareOwners(string prefix, bool carried) {
        string[] names = ["host", "copy", "in-place", "carried"];

        return names.Take(count: (carried ? 4 : 3)).Select(selector: name => Registry.Declare(name: $"{prefix}.{name}", unit: "count", workClass: WorkClass.Pacing)).ToArray();
    }

    /// <summary>The records one staging packs past which it counts as over one chunk: one background upload chunk of
    /// records (<see cref="SdfGpuWork.UploadChunkBytes"/> over <see cref="SdfMeshRegion.DrawBytes"/>), more record bytes
    /// on the frame thread and in the frame's own upload than the background upload allots one slot in one frame.</summary>
    public const int ChunkRecords = (SdfGpuWork.UploadChunkBytes / SdfMeshRegion.DrawBytes);

    /// <summary>Returns the kind counting the records stagings packed under a cause, on either staging path. The seven
    /// causes' totals sum to <see cref="RecordsPacked"/>.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The <c>sdf.instances.rows.packed.&lt;cause&gt;</c> kind.</returns>
    public static WorkKind RowsPackedOf(SdfMeshStagingCause cause) => RowsPackedKinds[((int)cause)];
    /// <summary>Returns the kind counting the stagings whose records under a cause number more than
    /// <see cref="ChunkRecords"/>.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The <c>sdf.instances.frames.over-chunk.&lt;cause&gt;</c> kind.</returns>
    public static WorkKind FramesOverChunkOf(SdfMeshStagingCause cause) => FramesOverChunkKinds[((int)cause)];
    /// <summary>Returns the peak kind holding the most records one staging packed under a cause since the peaks were
    /// last cleared.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The <c>sdf.instances.peak.rows.packed.&lt;cause&gt;</c> kind.</returns>
    public static WorkKind PeakRowsPackedOf(SdfMeshStagingCause cause) => PeakRowsPackedKinds[((int)cause)];
    /// <summary>Returns the kind counting the dresser's topology rebuilds for which a reason was the first that fired.
    /// The six reasons' totals sum to <see cref="DressTopologyBuilds"/>.</summary>
    /// <param name="reason">The reason.</param>
    /// <returns>The <c>sdf.instances.dress.topology-builds.&lt;reason&gt;</c> kind.</returns>
    public static WorkKind TopologyBuildsOf(SdfMeshTopologyReason reason) => TopologyBuildKinds[((int)reason)];

    /// <summary>Publishes the records one staging packed under each cause: each cause's total, its staging count, its
    /// over-chunk count and its peak. <paramref name="records"/> is indexed by <see cref="SdfMeshStagingCause"/>, and its
    /// sum is what the same staging adds to <see cref="RecordsPacked"/>.</summary>
    /// <param name="records">The staging's packed records by cause.</param>
    internal static void PublishCauses(ReadOnlySpan<long> records) {
        for (var cause = 0; (cause < records.Length); cause++) {
            var packed = records[cause];

            if (packed == 0L) { continue; }
            ProcessWork.Add(kind: RowsPackedKinds[cause], amount: packed);
            ProcessWork.Count(kind: FramesKinds[cause]);
            if (packed > ChunkRecords) { ProcessWork.Count(kind: FramesOverChunkKinds[cause]); }
            ProcessWork.Raise(kind: PeakRowsPackedKinds[cause], value: packed);
        }
    }

    private static WorkKind[] DeclareCauses(string prefix, bool peak) {
        var kinds = new WorkKind[SdfMeshStagingCauses.Count];

        for (var cause = 0; (cause < kinds.Length); cause++) {
            var name = $"{prefix}.{SdfMeshStagingCauses.NameOf(cause: ((SdfMeshStagingCause)cause))}";

            kinds[cause] = (peak
                ? Registry.DeclarePeak(name: name, unit: "count", workClass: WorkClass.Pacing)
                : Registry.Declare(name: name, unit: "count", workClass: WorkClass.Pacing));
        }

        return kinds;
    }
    private static WorkKind[] DeclareTopologyReasons() {
        string[] names = ["retry", "free-share", "locked", "forced"];
        var kinds = new WorkKind[names.Length];

        for (var reason = 0; (reason < kinds.Length); reason++) {
            kinds[reason] = Registry.Declare(name: $"sdf.instances.dress.topology-builds.{names[reason]}", unit: "count", workClass: WorkClass.Pacing);
        }

        return kinds;
    }

    private struct Cell {
        public ulong Occupancy;
        public object? Table;
        public object? Key;
        public uint Generation;
        public int Entry;
        public int? FrameSlot;
        public bool Dynamic;
        public bool Glass;
        public bool UsesRootMaterialFrame;
        public Vector4 Clip;
        public Quaternion CarryRotation;
        public Vector3 CarryTranslation;
        public float CarryScale;
    }

    private Cell[] m_cells = [];
    private int m_activeCount;

    /// <summary>Gets the prefix that may contain live observed cells. Capacity and retired generation storage do not shrink.</summary>
    public int ActiveCount => m_activeCount;

    /// <summary>Retires one row without reusing its generation lifetime. Its next observation seeds even if the
    /// returning draw has the same identity.</summary>
    /// <param name="index">The nonnegative row.</param>
    public void Retire(int index) {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if ((index >= m_cells.Length) || (m_cells[index].Key is null)) { return; }
        m_cells[index].Key = null;
        m_cells[index].Table = null;
        ProcessWork.Count(kind: Retired);
    }
    /// <summary>Observes a surface at its staged index. Ordinary matrix motion and a change of its entry's look retain
    /// its generation; changes to stable motion key, slot interpretation, clipping/carry or semantic flags, the entry
    /// index it names, and explicit transform cuts, seed both CPU and GPU history. A seed steps the generation by one,
    /// and a change of entry index by <paramref name="surfaceShift"/> more.</summary>
    /// <param name="index">The staged draw index.</param>
    /// <param name="draw">The surface, with a stable motion key or a stable picking identity.</param>
    /// <param name="reseat">Whether a root or used skin-member transform starts a new history interpretation, even
    /// when the surface's packed pose and metadata are unchanged.</param>
    /// <param name="occupancy">The row allocation's incarnation, zero for an undressed host list.</param>
    /// <param name="table">The producer table owning the occupancy sequence.</param>
    /// <param name="surfaceShift">The steps past one a change of the entry index the draw names adds, below
    /// <see cref="SdfMeshRecord.SurfaceTagPeriod"/>: those that keep the draw's surface generation (its generation plus
    /// its entry's) one past the one it drew, modulo the period.</param>
    /// <returns>The generation to write into that exact record and its matrix seed decision.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the draw representation, or
    /// <paramref name="surfaceShift"/> is not below <see cref="SdfMeshRecord.SurfaceTagPeriod"/>.</exception>
    /// <exception cref="ArgumentException">The draw names no identity.</exception>
    /// <exception cref="InvalidOperationException">This cell exhausted its uint generation lifetime.</exception>
    public SdfMeshObservation Observe(int index, in SdfMeshDraw draw, bool reseat = false, ulong occupancy = 0, object? table = null, uint surfaceShift = 0u) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(surfaceShift, SdfMeshRecord.SurfaceTagPeriod);
        if ((index < 0) || (index >= SdfMeshRegion.MaxDraws)) { throw new ArgumentOutOfRangeException(paramName: nameof(index)); }
        var key = ((draw.MotionIdentity ?? draw.Identity) ?? throw new ArgumentException(message: "A mesh draw needs a stable surface identity.", paramName: nameof(draw)));

        if (index >= m_cells.Length) { Array.Resize(array: ref m_cells, newSize: Math.Max(val1: (index + 1), val2: Math.Max(val1: 4, val2: (2 * m_cells.Length)))); }
        ref var cell = ref m_cells[index];
        var poseCut = (reseat || !ReferenceEquals(objA: cell.Table, objB: table) || (cell.Occupancy != occupancy) || !Equals(objA: cell.Key, objB: key) ||
            (cell.FrameSlot != draw.FrameSlot) || (cell.Dynamic != draw.IsDynamic) ||
            (cell.Clip != draw.ClipPlane) || (cell.CarryRotation != draw.CarryRotation) ||
            (cell.CarryTranslation != draw.CarryTranslation) || (cell.CarryScale != draw.CarryScale));
        // Another entry index is another surface at this row, though no pose cut: the copy kept its place.
        var rebound = (cell.Entry != draw.Entry);
        var seed = (poseCut || rebound || (cell.UsesRootMaterialFrame != draw.UsesRootMaterialFrame) || (cell.Glass != draw.Glass));

        if (seed) {
            var step = (1u + (rebound ? surfaceShift : 0u));

            if (cell.Generation > (uint.MaxValue - step)) { throw new InvalidOperationException(message: "A staged mesh cell exhausted its generation lifetime; its GPU history cannot safely reuse a token."); }
            cell.Generation += step;
            cell.Entry = draw.Entry;
            cell.Occupancy = occupancy;
            cell.Table = table;
            cell.Key = key;
            cell.FrameSlot = draw.FrameSlot;
            cell.UsesRootMaterialFrame = draw.UsesRootMaterialFrame;
            cell.Dynamic = draw.IsDynamic;
            cell.Glass = draw.Glass;
            cell.Clip = draw.ClipPlane;
            cell.CarryRotation = draw.CarryRotation;
            cell.CarryTranslation = draw.CarryTranslation;
            cell.CarryScale = draw.CarryScale;
            ProcessWork.Count(kind: Seeded);
            if (reseat) { ProcessWork.Count(kind: Reseated); }
        }
        m_activeCount = Math.Max(val1: m_activeCount, val2: (index + 1));
        ProcessWork.Count(kind: Observed);
        return new(Generation: cell.Generation, PoseCut: poseCut, Seed: seed);
    }
    /// <summary>Retires a vanished suffix without reusing its generations. Passing zero retires an empty draw list.</summary>
    /// <param name="count">The staged table's current extent, including absent rows with no observed cell.</param>
    public void RetireAfter(int count) {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        count = Math.Min(val1: count, val2: m_activeCount);
        var retired = 0;

        for (var index = count; (index < m_activeCount); index++) {
            ref var cell = ref m_cells[index];

            if (cell.Key is null) { continue; }
            cell.Key = null;
            cell.Table = null;
            retired++;
        }
        m_activeCount = count;
        ProcessWork.Add(kind: Retired, amount: retired);
    }
}
