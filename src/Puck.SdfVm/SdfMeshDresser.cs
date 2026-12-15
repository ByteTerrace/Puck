using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>Reconciles a bake's owners into retained row allocations and look entries, reading its groups under its frame
/// gate.</summary>
/// <remarks>
/// A bake group's look (the mesh and floor it shows, their tiers, materials and trace, and the band both share) lives in
/// its look entries, one per piece slot (<see cref="SdfMeshEntry"/>), which every placement of the group names; its
/// placements' rows hold what each copy alone decides. A change of look rewrites the group's entries, at most its stride
/// of them, and no row. The group's stride is the most pieces any of its looks has had: it grows with a look of more
/// pieces, which binds the group's rows again, and shrinks to its look's pieces once its looks have stayed under it for
/// <see cref="StrideShrinkDresses"/> dresses; a slot past its look's pieces names an empty entry.
/// <para>
/// A group's placements lie in pages, each a run of placements at the group's stride, so a placement that joins past the
/// pages' room adds a page and moves no other placement, and a page left empty is freed. A tick-locked frame is dressed in
/// the canonical layout a rebuild from empty gives: the copies' order, in one page of exactly their rows, at a stride of
/// the look's pieces, with entries and pages allocated in group order.
/// </para>
/// <para>
/// The look a group's entries hold is the look the bake shows (<c>SdfMeshPathBake.FrameAccess.MeshOf</c>): the bake alone
/// decides when a group's draws move to another product (its ahead products, their exchange and their yield, a floor's
/// fallback), so the entries switch when it publishes, and an entry whose mesh does not stand is drawn absent by the tables
/// in the staging that names it, as a row was.
/// </para>
/// </remarks>
public sealed class SdfMeshDresser : IDisposable {
    private readonly SdfMeshPathBake m_bake;
    private readonly SdfMeshRows m_rows;
    private readonly SdfMeshRows.Writer m_writer;

    /// <summary>The dresses a group's looks must stay under its stride before the stride shrinks to its look's pieces
    /// (one relay of its placements): about ten seconds of frames, so a floor that comes and goes with the view keeps its
    /// slots, and a group that dropped one for good gives them back.</summary>
    public const int StrideShrinkDresses = 600;

    private sealed class OwnerState {
        // A copy's own mesh's rows (m_own), one a piece, each holding its own look.
        public SdfMeshRows.Run Run;
        public SdfMesh? Mesh;
        // A group's look entries, Stride of them, and the pages its placements lie in: page i holds the placements from
        // PageStarts[i] on, Stride rows each, placement p's slot k at its page's row (p - PageStarts[i]) * Stride + k.
        public SdfMeshRows.Run Entries;
        public readonly List<SdfMeshRows.Run> Pages = [];
        public readonly List<int> PageStarts = [];
        public int Capacity;
        // A group's placements in the order its pages hold them: placement p draws one copy each, or the group once (copy
        // -1) when nothing copies it. The placements stay dense from zero, so a placement that comes or goes moves no
        // other (Reseat).
        public readonly List<int> Placed = [];
        public int Stride;
        // The look the group's entries hold, once it has one.
        public GroupLook Look;
        public bool HasLook;
        public bool Seen;
        // The dress at which the group's look last used its whole stride (StrideShrinkDresses).
        public long FullStrideDress;
        // The rows of empty slots the group's placements hold: (Stride - Look.Pieces) * Placed.Count.
        public long Slack;
        // The dress at which the group's stride is due to shrink to its look's pieces, queued in m_shrinkDue; zero while
        // its look uses its whole stride.
        public long ShrinkDue;
        // For the row checks' failure lines: the dress that last visited the group and the path that visited it, the
        // dress that last wrote it (one that passed the unchanged return), and the dress it was adopted at.
        public long VisitedDress;
        public string VisitedBy = "none";
        public long WrittenDress;
        public long AdoptedDress;
    }
    // The path dressing groups now, which a visit records (OwnerState.VisitedBy): whole, touched or shrink-due.
    private string m_dressPath = "none";
    // The groups whose stride holds empty slots, by the dress their shrink is due (OwnerState.ShrinkDue): a group that
    // stands unchanged past it is visited then, so its slack goes without a walk of every group. An entry whose group
    // is gone or due at another dress is stale and skipped.
    private readonly PriorityQueue<SdfMeshBakeGroup, long> m_shrinkDue = new();

    private readonly Dictionary<SdfMeshBakeGroup, OwnerState> m_groups = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, OwnerState> m_own = [];
    private readonly List<SdfMeshBakeGroup> m_removedGroups = [];
    private readonly List<int> m_removedOwn = [];
    private readonly GpuRowIndex<(bool Copy, int Index)> m_bindingsByOwner = new();
    private DrawBinding?[] m_bindings = [];
    // The rows whose owner moved this dress, visited in row order so their writes coalesce (SdfMeshRows.Writer.Set).
    private readonly MarkedIndexSet m_candidates = new();
    // Each slot's units (SdfMeshGeometryBuilder.UnitsOf) as every binding riding it was last posed at, NaN once a row is
    // bound to it (ForgetSlotUnits) until its next walk: a slot's rows read the slot's units alone, so a slot that moved
    // at the recorded units reposes nothing and is never walked.
    private float[] m_slotUnits = [];
    private readonly GpuUploadRuns m_slots = new(GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_hostChanges = new(GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_copyRuns = new(GpuRegion.MaxCopyRuns);
    private readonly GpuRowCursor m_slotCursor = new();
    private readonly GpuRowCursor m_hostCursor = new();
    private readonly GpuRowCursor m_copyCursor = new();
    // The copies as the last dress read them, with the revision and frame slot each had, at the copy journal's endpoint
    // m_copyCursor committed.
    private SdfMeshInstance[] m_copies = [];
    private int[] m_copyFrames = [];
    private long[] m_copyRevisions = [];

    // The look entries of a group whose entries name `previous`, or none. The mesh exchange asks this of a group whose
    // mesh it may reclaim (SdfMeshRegionStore.TryExchange, which takes back the storage of a mesh only the named entries
    // name, trusting the next pack to replace them); a group's entries all hold the one look it shows, so the next change
    // of look rewrites every entry that names the reclaimed mesh.
    internal SdfMeshRows.Run EntriesFor(SdfMeshBakeGroup group, SdfMesh previous) =>
        ((m_groups.TryGetValue(group, out var state) && state.HasLook && ReferenceEquals(state.Look.Mesh, previous)) ? state.Entries : default);

    // The material orders a copy's palette offset shifts its group's onto, shared by every row drawing them.
    private readonly ShiftedOrders m_orders = new();

    // A group's material order shifted by a palette offset (SdfMeshDraw.MaterialIndices of a copy's row), one array for
    // each order and offset, which no one writes once made: every row drawing that pair shares it, so a bind makes none
    // once the pair has been drawn. Keyed by the order's identity, since a group keeps one order for as long as it stands;
    // emptied past MostOrders, which a run of retired groups' orders reaches, and by a start over.
    private sealed class ShiftedOrders {
        private const int MostOrders = 4096;
        private readonly Dictionary<(ByReference<int[]> Order, int Offset), int[]> m_orders = [];

        public int[] Of(int[] order, int offset) {
            if (m_orders.TryGetValue(key: (order, offset), value: out var shifted)) { return shifted; }
            if (m_orders.Count >= MostOrders) { m_orders.Clear(); }
            shifted = new int[order.Length];
            for (var index = 0; (index < order.Length); index++) { shifted[index] = (order[index] + offset); }
            m_orders.Add(key: (order, offset), value: shifted);
            return shifted;
        }
        public void Clear() => m_orders.Clear();
    }
    // What the latest dress wrote, by cause: the entries a change of look wrote, and the records it bound for a group laid
    // from empty, a change of stride, pages laid again, a change of copies and copies' own meshes.
    private int m_relooked;
    private int m_laid;
    private int m_restrided;
    private int m_relaid;
    private int m_reseated;
    private int m_ownBound;
    private string m_dressTag = "[sdf.dress] long";
    // One more every dress, the clock StrideShrinkDresses counts by.
    private long m_dress;
    // The rows of empty slots every group's placements hold (OwnerState.Slack, summed).
    private long m_slack;

    private SdfProgram? m_program;

    // The bake's copy layout revisions and product revision the last dress reconciled the groups at. The group walk
    // stands while all three do: the bake moves its product revision on every change to its group list, a group's drawn
    // mesh or the tier it was baked at (SdfMeshPathBake.Replace, Group.SetDraw, FinishReplacements), and its copy layout
    // revision on every change to a group's copies (IndexCopies), which are all a group's rows and entries read. Every
    // change but one the bake cannot name touches its groups (FrameAccess.TouchedAt), so the dress reconciles those
    // alone; a whole copy layout change (CopyLayoutWholeRevision) or a whole list (FrameAccess.Whole) reconciles every
    // group.
    private long m_layout = -1;
    private long m_layoutWhole = -1;
    private long m_product = -1;

    private SdfMeshRows.Run m_host;
    private bool m_pending;
    private bool m_disposed;
    private bool m_faultThisDress;
    private SdfDressedPickMap? m_map;
    private long m_skipHostThrough;
    // One past the highest slot a group binding rides (DrawBinding.Slot): a moved slot at or past it (a rigid copy's root,
    // which no group binding names) poses no row, so the slot walk stops there.
    private int m_slotEnd;

    // Whether the latest dress reconciled from empty, and the groups it read: what its diagnostic line names.
    private bool m_startedOver;
    private int m_groupsVisited;
    // The steps a long dress's diagnostic line names: preparing the bake's frame (which waits for its demand measure)
    // and the dress itself.
    private static readonly string[] DressSteps = ["bake-frame", "dress"];
    // The counts a long dress's line names: the groups it walked, the records it bound, the entries a change of look
    // wrote, the records a group laid from empty, a change of stride, pages laid again and a change of copies bound, and
    // the replacements it set in their predecessors' places.
    private static readonly string[] DressCounts = ["groups", "records", "relooked", "laid", "restrided", "relaid", "reseated", "adopted"];

    /// <summary>Creates a dresser and its private write capability.</summary>
    public SdfMeshDresser(SdfMeshPathBake bake) {
        m_bake = (bake ?? throw new ArgumentNullException(paramName: nameof(bake)));
        (m_rows, m_writer) = SdfMeshRows.Create();
    }

    /// <summary>Gets logical retained scratch and index bytes.</summary>
    public long ScratchBytes => ((((((((m_rows.ClipIndexBytes + m_bindingsByOwner.StorageBytes) + (m_candidates.StorageBytes + m_forced.StorageBytes)) + (((long)m_slotUnits.Length) * sizeof(float))) + m_slots.StorageBytes) + m_hostChanges.StorageBytes) + m_copyRuns.StorageBytes) + (((long)m_bindings.Length) * IntPtr.Size)) + (((long)m_copies.Length) * ((IntPtr.Size + sizeof(int)) + sizeof(long))));

    /// <summary>Reconciles products, copy membership and poses without moving unrelated owners.</summary>
    /// <param name="frame">The frame to dress, which answers with the dresser's rows.</param>
    /// <param name="mayHoldOver">Whether the dress may stand on the groups and copies it read last rather than wait for
    /// the bake (<see cref="SdfMeshPathBake.TryPrepareFrame"/>): a frame the host loop's pump films, whose groups and
    /// copies may land a frame later, as opposed to a dress that must show what the bake holds now (a second dress of
    /// a frame after an exchange).</param>
    /// <returns>The dressed frame: <paramref name="frame"/>.</returns>
    /// <exception cref="ObjectDisposedException">The dresser is disposed.</exception>
    public SdfFrame Dress(SdfFrame frame, bool mayHoldOver = false) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        // A dress that must reconcile from empty (DressHeld's `again`) gives its access back before the next: the next
        // prepares the bake's frame again, which waits for the bake's demand measure, and that takes the gate the access
        // holds. The second dress starts over, so a frame is dressed at most twice.
        Span<long> marks = stackalloc long[(DressSteps.Length + 1)];

        while (true) {
            // A mutable local, not a using variable: the dress releases the access part way (Release), which a using
            // variable's defensive copy would do to the copy alone.
            marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();

            SdfMeshPathBake.FrameAccess access;

            if (mayHoldOver && MayHoldOver(frame: frame)) {
                if (!m_bake.TryPrepareFrame(access: out access, frame: frame)) {
                    m_heldOver++;
                    SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DressesHeldOver);
                    marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();

                    var held = DressHeldOver(frame: frame);

                    marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
                    LongSteps.Note(marks: marks, steps: DressSteps, source: "Puck.SdfVm", tag: "[sdf.dress] long held over", countName: "groups", count: 0L);
                    return held;
                }
            } else {
                access = m_bake.PrepareFrame(frame: frame);
            }
            m_heldOver = 0;
            bool again;
            SdfFrame dressed;

            marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
            mayHoldOver = false;
            try {
                dressed = DressHeld(access: ref access, again: out again, frame: frame);
            } finally {
                access.Dispose();
            }
            marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
            LongSteps.Note(marks: marks, steps: DressSteps, source: "Puck.SdfVm", tag: m_dressTag, countNames: DressCounts,
                counts: [m_groupsVisited, (m_laid + m_restrided + m_relaid + m_reseated + m_ownBound), m_relooked, m_laid, m_restrided, m_relaid, m_reseated, m_adopted]);
            if (!again) { return dressed; }
        }
    }

    private SdfFrame DressHeld(SdfFrame frame, ref SdfMeshPathBake.FrameAccess access, out bool again) {
        again = false;
        m_faultThisDress |= SdfRowChecks.TakeDressFault();
        m_dress++;
        var retry = m_pending;

        m_pending = true;
        var forced = SdfRowChecks.TakePack();
        // The rows free past what packing allows are the holes no run holds: the empty rows a group keeps past its last
        // placement are its own, bounded by its pages' relay, and so are its empty slots, bounded by its stride's shrink;
        // past half the allocated rows, empty slots lay every group again at its look's pieces.
        var startOver = (retry || forced || ((m_rows.Count > 0) && ((m_rows.Count - m_rows.AllocatedCount) > (m_rows.Count / SdfMeshRows.PackingFreeDivisor))) ||
            (m_slack > (m_rows.AllocatedCount / 2)) || (frame.TickLocked && (!m_rows.Canonical || CountsChange(access: access, frame: frame))));

        m_startedOver = startOver;
        if (startOver) {
            StartOver();
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.DressTopologyBuilds);
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.TopologyBuildsOf(reason: (retry ? SdfMeshTopologyReason.Retry : (forced ? SdfMeshTopologyReason.Forced : (frame.TickLocked ? SdfMeshTopologyReason.Locked : SdfMeshTopologyReason.FreeShare)))));
            SdfRowChecks.ProcessWork.Count(kind: (retry ? SdfRowChecks.Retry : (frame.TickLocked ? SdfRowChecks.Locked : SdfRowChecks.Packs)));
        }
        // A program sharing the dressed one's field has its groups, slots and copies: only its appearance moved. One whose
        // delta names what it changed from the dressed one (SdfProgramDelta.TryChangesFrom) moved only what the bake
        // touched for those changes: every other group's rows read nothing that differs between the two, the object key
        // of a group's first instance included (SdfProgramChanges, SdfMeshObjectKeys.HeadOf), so the touched groups' rows
        // alone are posed again (m_forced). Any other program poses every row again.
        var sharesField = frame.Program.SharesField(other: m_program);
        var localized = (!sharesField && !startOver && (m_program is not null) && (frame.ProgramDelta is { } delta) && delta.TryChangesFrom(changes: out _, program: m_program));
        var programChanged = (!sharesField && !localized);

        m_forced.Clear();
        WriteHostDraws(frame: frame, force: startOver);
        _ = m_slotCursor.Collect(frame.MovedTransforms?.Changes, frame.MovedTransformsSerial, frame.DynamicTransforms,
            frame.DynamicTransforms.Count, 0, m_slots, force: (startOver || programChanged));
        // The copies the producer's journal names changed since the last dress, or every copy when it cannot prove that
        // window: m_copyRuns holds the runs to read either way. The journal's rows are stable across a change of the copy
        // count (SdfFrame.MeshCopyChanges): it names the positions the list grew into, and the positions past a smaller
        // count are dropped below by extent.
        var copiesWhole = m_copyCursor.Collect(frame.MeshCopyChanges, frame.MeshCopyChangesSerial, frame.MeshInstances,
            frame.MeshInstances.Count, 0, m_copyRuns, force: (startOver || programChanged || (frame.MeshCopyChanges is null)));
        var matrices = 0;
        var visited = 0;
        var updated = 0;
        var groupsVisited = 0;
        var copiesVisited = 0;

        (m_relooked, m_laid, m_restrided, m_relaid, m_reseated, m_ownBound, m_adopted) = (0, 0, 0, 0, 0, 0, 0);
        m_sameProgram = (!startOver && ReferenceEquals(objA: frame.Program, objB: m_program));
        m_dressTag = (startOver ? "[sdf.dress] long from empty" : "[sdf.dress] long");
        if (!startOver && !programChanged && (m_product == access.Revision) && (m_layout == access.CopyLayoutRevision)) {
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.DressGroupsStood);
        } else if (startOver || programChanged || access.Whole || (m_product < 0) || (m_layoutWhole != access.CopyLayoutWholeRevision)) {
            // The line of a long dress that walked every group names what asked it to.
            if (!startOver) {
                m_dressTag = (programChanged ? "[sdf.dress] long whole program" : (access.Whole ? "[sdf.dress] long whole list"
                    : ((m_product < 0) ? "[sdf.dress] long whole first" : "[sdf.dress] long whole copies")));
            }
            groupsVisited = access.GroupCount;
            DressGroups(access: in access, frame: frame, matrices: ref matrices, updated: ref updated, visited: ref visited);
        } else {
            // The bake names every group it changed since the last dress, its drawn product (SdfMeshPathBake.Touch) or its
            // copies (TouchCopies), so the rest stand.
            groupsVisited = access.TouchedCount;
            DressTouched(access: in access, frame: frame, matrices: ref matrices, updated: ref updated, visited: ref visited);
        }
        groupsVisited += DressShrinksDue(access: in access, frame: frame, matrices: ref matrices, updated: ref updated, visited: ref visited);
        if (localized) { ForceTouched(access: in access); }
        // Every group read is done and the rows and entries claim every mesh they draw: the rest of the dress (copies' own
        // meshes, poses, clips, publishing) reads no group, so the bake's workers publish meanwhile. The row checks read
        // the groups again at the end, and keep the gate.
        m_groupsVisited = groupsVisited;
        if (!SdfRowChecks.Enabled) { access.Release(); }
        // A copy's own mesh: read at every copy the journal names, and dropped where the list ended before it. Each of its
        // pieces takes one row, holding its own look.
        if (copiesWhole || (frame.MeshInstances.Count < m_copies.Length)) {
            m_removedOwn.Clear();
            foreach (var i in m_own.Keys) { if (i >= frame.MeshInstances.Count) { m_removedOwn.Add(item: i); } }
            foreach (var i in m_removedOwn) { DropOwn(index: i); }
        }
        for (var run = 0; (run < m_copyRuns.Count); run++) {
            for (var i = m_copyRuns.Start(index: run); (i < (m_copyRuns.Start(index: run) + m_copyRuns.Length(index: run))); i++) {
                copiesVisited++;
                if (frame.MeshInstances[i].Mesh is not { } mesh) { DropOwn(index: i); continue; }
                if (!m_own.TryGetValue(key: i, value: out var state)) { m_own.Add(key: i, value: state = new()); }
                if (ReferenceEquals(objA: mesh, objB: state.Mesh)) { continue; }
                var old = state.Run;

                if (old.Count != mesh.PieceCount) { state.Run = m_writer.Allocate(count: mesh.PieceCount); }
                RemoveBindings(run: old);
                state.Mesh = mesh;
                for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                    Bind(state.Run, piece, Binding(group: null, copyIndex: i, entry: -1, ownMesh: mesh.Piece(index: piece), piece: piece), frame, ref matrices);
                    visited++; updated++; m_ownBound++;
                }
                if (old != state.Run) { m_writer.Free(run: old); }
            }
        }
        var slotsSpared = PoseMoved(frame: frame, copies: true, matrices: ref matrices, programChanged: programChanged, startOver: startOver, visited: ref visited);

        m_writer.SetClips(clips: frame.SlotClips);
        // If clip-copy reconciliation allocated or freed
        // rows on an otherwise canonical locked frame, reconcile once from empty before publishing it.
        if (frame.TickLocked && !startOver && (m_program is not null) && !m_rows.Canonical) {
            m_pending = false;
            again = true;
            return frame;
        }
        if (SdfRowChecks.Enabled) { CheckDress(access: access, frame: frame); }
        PublishDressed(cause: (startOver ? (retry ? SdfMeshStagingCause.Retry : SdfMeshStagingCause.Rebuild) : null), frame: frame);

        // The record keeps the positions both lists hold and takes the list's count, and every answer rewrites the copies
        // its runs name (the positions the list grew into among them), so m_copies is the list at the endpoint the cursor
        // commits.
        if (m_copies.Length != frame.MeshInstances.Count) {
            Array.Resize(array: ref m_copies, newSize: frame.MeshInstances.Count);
            Array.Resize(array: ref m_copyFrames, newSize: m_copies.Length);
            Array.Resize(array: ref m_copyRevisions, newSize: m_copies.Length);
        }
        for (var run = 0; (run < m_copyRuns.Count); run++) {
            for (var i = m_copyRuns.Start(index: run); (i < (m_copyRuns.Start(index: run) + m_copyRuns.Length(index: run))); i++) { m_copies[i] = frame.MeshInstances[i]; m_copyFrames[i] = m_copies[i].FrameSlot; m_copyRevisions[i] = m_copies[i].Revision; }
        }
        CommitPoses();
        m_copyCursor.Commit();
        (m_copyChangesSeen, m_copyChangesSerialSeen) = (frame.MeshCopyChanges, frame.MeshCopyChangesSerial);
        m_program = frame.Program;
        m_layout = access.CopyLayoutRevision;
        m_layoutWhole = access.CopyLayoutWholeRevision;
        m_product = access.Revision;
        m_pending = false;
        access.Acknowledge();

        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressBindingsVisited, visited);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressMatricesComputed, matrices);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressedRecordsUpdated, updated);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressGroupsVisited, groupsVisited);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressCopiesVisited, copiesVisited);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressSlotsSpared, slotsSpared);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressEntriesRelooked, m_relooked);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressRecordsLaid, m_laid);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressRecordsRestrided, m_restrided);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressRecordsRelaid, m_relaid);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressRecordsReseated, m_reseated);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressRecordsOwn, m_ownBound);
        return frame;
    }

    // The most dresses in a row that stand on the groups and copies the dresser read last (DressHeldOver): the bake's frame
    // is prepared at least once in this many frames however its workers hold its gate, waiting then if it must.
    private const int MostHeldOver = 3;
    // The dresses in a row that stood on what the dresser read last.
    private int m_heldOver;
    // The copy journal and its serial the latest full dress committed its copy cursor at, which a dress that stands on
    // its copies must still name (MayHoldOver).
    private object? m_copyChangesSeen;
    private long m_copyChangesSerialSeen;

    // Whether a dress may stand on the groups and copies it read last rather than wait for the bake's demand measure or
    // its gate. Invariant: such a dress reads no group and draws only meshes its rows already claim, and the copies it
    // poses are the ones its rows were bound to. Enforced here: only a frame of the host loop's pump (never a tick-locked
    // or lighting-converged frame, whose draws must not depend on how far the bake had got), of the program the last dress
    // read, whose copy journal names no change since the last full dress committed it and whose copy count stands, with
    // no reconcile owed (a retry, the row checks) and fewer than MostHeldOver such dresses in a row.
    private bool MayHoldOver(SdfFrame frame) =>
        !frame.TickLocked && !frame.ConvergesLighting && (Puck.Abstractions.Waiting.HostWaits.PumpAllowance is not null) && !m_pending &&
        !SdfRowChecks.Enabled && (m_heldOver < MostHeldOver) && (m_program is not null) && ReferenceEquals(objA: frame.Program, objB: m_program) &&
        (frame.MeshCopyChanges is { } changes) && ReferenceEquals(objA: changes, objB: m_copyChangesSeen) &&
        (frame.MeshCopyChangesSerial == m_copyChangesSerialSeen) && (frame.MeshInstances.Count == m_copies.Length);

    // Dresses a frame without the bake (MayHoldOver): the host's draws and the moved slots' poses, as a full dress does,
    // over the groups' and copies' rows as the latest full dress left them. What the bake changed meanwhile, and the
    // bake's own preparation of the frame, wait for the next full dress, which the cursors left uncommitted here bring
    // in: the copy cursor and the product and layout revisions stand.
    private SdfFrame DressHeldOver(SdfFrame frame) {
        var matrices = 0;
        var visited = 0;

        m_pending = true;
        m_startedOver = false;
        m_groupsVisited = 0;
        m_forced.Clear();
        WriteHostDraws(frame: frame, force: false);
        _ = m_slotCursor.Collect(frame.MovedTransforms?.Changes, frame.MovedTransformsSerial, frame.DynamicTransforms,
            frame.DynamicTransforms.Count, 0, m_slots, force: false);

        var slotsSpared = PoseMoved(frame: frame, copies: false, matrices: ref matrices, programChanged: false, startOver: false, visited: ref visited);

        m_writer.SetClips(clips: frame.SlotClips);
        PublishDressed(cause: null, frame: frame);
        CommitPoses();
        m_pending = false;
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressBindingsVisited, visited);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressMatricesComputed, matrices);
        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.DressSlotsSpared, slotsSpared);
        return frame;
    }
    // Writes the host's draws the draw journal names changed since the last commit (every draw when `force`, or when their
    // count moved, which lays their run again).
    private void WriteHostDraws(SdfFrame frame, bool force) {
        var hostNew = (m_host.Count != frame.MeshDraws.Count);

        if (m_hostCursor.Collect(frame.MeshDrawChanges, frame.MeshDrawChangesSerial, frame.MeshDraws, frame.MeshDraws.Count, frame.MeshDrawsRevision, m_hostChanges, force: (force || hostNew))) {
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.HostWhole);
        }
        if (hostNew) {
            var old = m_host;

            m_host = m_writer.Allocate(count: frame.MeshDraws.Count);
            m_writer.Free(run: old);
        }
        for (var r = 0; (r < m_hostChanges.Count); r++) {
            for (var i = m_hostChanges.Start(index: r); (i < (m_hostChanges.Start(index: r) + m_hostChanges.Length(index: r))); i++) {
                Write(m_host, i, frame.MeshDraws[i], new(Host: i));
            }
        }
    }
    // Poses again the rows whose placement moved: every bound row for a changed program, the rows m_forced names, the rows
    // riding a slot the slot cursor collected whose units moved, and (`copies`) the rows of the copies the copy cursor
    // collected that changed; writes those whose draw changed. Answers the slots spared.
    private int PoseMoved(SdfFrame frame, bool copies, bool programChanged, bool startOver, ref int matrices, ref int visited) {
        m_candidates.Clear();
        if (programChanged) {
            for (var row = 0; (row < m_bindings.Length); row++) { if (m_bindings[row] is not null) { _ = m_candidates.Add(index: row); } }
        }
        foreach (var row in m_forced.Members) { _ = m_candidates.Add(index: row); }
        var slotsSpared = 0;

        for (var run = 0; (run < m_slots.Count); run++) {
            var end = Math.Min(val1: (m_slots.Start(index: run) + m_slots.Length(index: run)), val2: m_slotEnd);

            for (var slot = m_slots.Start(index: run); (slot < end); slot++) {
                // A row placed by its slot reads the slot's units and nothing else of it (DrawBinding.Repose): a slot that
                // moved at the units its bindings were posed at leaves every one of them standing.
                var units = ((slot < frame.DynamicTransforms.Count) ? SdfMeshGeometryBuilder.UnitsOf(transform: frame.DynamicTransforms[slot]) : float.NaN);

                if (!programChanged && !startOver && (m_slotUnits[slot] == units)) {
                    slotsSpared++;
                    continue;
                }
                m_slotUnits[slot] = units;
                AddCandidates(key: (false, slot));
            }
        }
        if (copies) {
            for (var run = 0; (run < m_copyRuns.Count); run++) {
                for (var i = m_copyRuns.Start(index: run); (i < (m_copyRuns.Start(index: run) + m_copyRuns.Length(index: run))); i++) {
                    if (programChanged || (i >= m_copies.Length) || !ReferenceEquals(objA: m_copies[i], objB: frame.MeshInstances[i]) || (m_copyRevisions[i] != frame.MeshInstances[i].Revision) || (m_copyFrames[i] != frame.MeshInstances[i].FrameSlot)) { AddCandidates(key: (true, i)); }
                }
            }
        }
        m_candidates.Sort();
        foreach (var row in m_candidates.Members) {
            if ((row >= m_bindings.Length) || (m_bindings[row] is not { } binding)) { continue; }
            visited++;
            // A draw placed by its slot whose slot only moved poses as it did: its row stands, and the kernels and
            // every CPU reader place it from the slot's row (SdfMeshDraw.PlacementIn).
            if (!binding.Repose(frame: frame, matrices: ref matrices, orders: m_orders) && !programChanged && !m_forced.Contains(index: row)) { continue; }

            var (run, offset) = BindingRun(row: row);
            Write(run, offset, in binding.Draw, OwnerOf(binding: binding));
        }
        return slotsSpared;
    }
    // Publishes the rows and answers the frame with them and the dressed pick map.
    private void PublishDressed(SdfFrame frame, SdfMeshStagingCause? cause) {
        m_writer.Publish(cause: cause);
        if ((m_map is null) || !ReferenceEquals(objA: m_map.Inner, objB: frame.HostPickMap)) { m_map = ((frame.HostPickMap is { } inner) ? new SdfDressedPickMap(inner: inner, rows: m_rows) : null); }
        // The frame answers with this dresser's rows and map by reference, so the frame handed in is the frame answered
        // and no copy is made. A frame is dressed by one dresser: a residency dresses the copy its own writer holds, which
        // carries no dressing (SdfFrame.Writer.CopyFrom).
        frame.AdoptDressing(picks: m_map, rows: m_rows);
    }
    // Commits the host draw and slot cursors at the frame just dressed; the host cursor stands while the row checks ask
    // the host's draws skipped.
    private void CommitPoses() {
        if (SdfRowChecks.SkipHostRequested) { m_skipHostThrough = ((m_rows.Serial + SdfMovedTransforms.History) + 2); SdfRowChecks.SkipHostRequested = false; }
        if (m_rows.Serial <= m_skipHostThrough) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.HostSkipped); } else { m_hostCursor.Commit(); }
        m_slotCursor.Commit();
    }
    // Reconciles every group the bake lists with the look it shows and its copies, and lets go of the groups the bake no
    // longer lists.
    private void DressGroups(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        m_dressPath = "whole";
        foreach (var state in m_groups.Values) { state.Seen = false; }
        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            DressGroup(access: in access, frame: frame, group: group, matrices: ref matrices, mesh: mesh, updated: ref updated, visited: ref visited);
        }
        m_removedGroups.Clear();
        foreach (var (group, state) in m_groups) { if (!state.Seen) { m_removedGroups.Add(item: group); } }
        foreach (var group in m_removedGroups) { if (m_groups.Remove(key: group, value: out var state)) { Forget(group: group); Release(state: state); } }
    }
    // Marks the rows of every group the bake names changed since the last dress (every group, for a whole list) to be posed
    // and written again (m_forced), as a program that names no changes has every row: the rows of a program's changes.
    private void ForceTouched(in SdfMeshPathBake.FrameAccess access) {
        if (access.Whole) {
            foreach (var state in m_groups.Values) { ForceRows(state: state); }
            return;
        }
        for (var t = 0; (t < access.TouchedCount); t++) {
            if (m_groups.TryGetValue(key: access.TouchedAt(index: t), value: out var state)) { ForceRows(state: state); }
        }
    }
    private void ForceRows(OwnerState state) {
        foreach (var page in state.Pages) {
            for (var row = page.Start; (row < (page.Start + page.Count)); row++) {
                if ((row < m_bindings.Length) && (m_bindings[row] is not null)) { _ = m_forced.Add(index: row); }
            }
        }
    }
    // The rows a localized program change poses and writes again whether or not their draws moved (ForceTouched).
    private readonly MarkedIndexSet m_forced = new();

    // Reconciles only the groups the bake names changed since the last dress (SdfMeshPathBake.FrameAccess.TouchedAt): a
    // group still listed with a mesh to draw as DressGroups does, and any other gives up its rows and entries.
    // The groups that give up their rows are let go of after every group that draws is reconciled, so a replacement takes
    // its predecessor's state (Adopt) whichever of the two the bake touched first.
    private void DressTouched(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        m_dressPath = "touched";
        for (var t = 0; (t < access.TouchedCount); t++) {
            var group = access.TouchedAt(index: t);

            if (access.Lists(group: group) && (access.MeshOf(group: group) is { } mesh)) {
                DressGroup(access: in access, frame: frame, group: group, matrices: ref matrices, mesh: mesh, updated: ref updated, visited: ref visited);
            }
        }
        for (var t = 0; (t < access.TouchedCount); t++) {
            var group = access.TouchedAt(index: t);

            if (access.Lists(group: group) && (access.MeshOf(group: group) is not null)) { continue; }
            if (m_groups.Remove(key: group, value: out var state)) {
                Forget(group: group);
                Release(state: state);
            }
        }
    }
    // Lets go of a group's rows, then of the entries they named.
    private void Release(OwnerState state) {
        foreach (var page in state.Pages) { RemoveBindings(run: page); m_writer.Free(run: page); }
        state.Pages.Clear();
        state.PageStarts.Clear();
        state.Capacity = 0;
        m_writer.FreeEntries(run: state.Entries);
        state.Entries = default;
        m_slack -= state.Slack;
        state.Slack = 0;
    }

    // Reconciles a group with the look it shows and its copies.
    //
    // A change of look at the stride the group holds writes its entries alone: every placement's rows name the same
    // entries, so the change costs the group's stride, however many copies draw it. A copy that joins the group takes the
    // placement of one that left, and only past those does a leaver give its placement to the group's last or a joiner
    // take the placement past the last (Reseat), so a change of copies binds the rows of the placements it moved alone; a
    // placement past the pages' room adds a page. The group's rows are bound whole only when it is laid from empty (new,
    // canonical, or drawn once where it was copied or the other way about), when its stride changes, or when its pages are
    // laid again into one. A group drawn once rebinds its one placement with a change of look, since a group drawn once in
    // pieces names each piece as its rows' identity.
    //
    // Invariant: every row of the group's placements names the group's entry of its slot, and every entry holds the look
    // the bake shows for the group (EntryOf), so a row's draw resolved through its entry is the draw a rebuild from empty
    // binds. Enforced here: DressGroup is the one writer of a group's entries and rows, it writes every entry whenever the
    // look moves, and it binds a placement's rows only to the group's entries; the row checks (CheckDress) rebuild both
    // from the bake's groups.
    private void DressGroup(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, SdfMeshBakeGroup group, SdfMesh mesh, ref int matrices, ref int visited, ref int updated) {
        var adopted = false;

        if (!m_groups.TryGetValue(key: group, value: out var state)) { state = Adopt(access: in access, adopted: out adopted, group: group); }
        state.Seen = true;
        (state.VisitedDress, state.VisitedBy) = (m_dress, m_dressPath);
        var copies = access.CopiesOf(group: group);
        var look = LookOf(access: in access, copies: copies, group: group, mesh: mesh);
        var canonical = frame.TickLocked;
        var copyless = (copies is null);
        var wasCopyless = ((state.Placed.Count == 1) && (state.Placed[0] < 0));
        var relook = (!state.HasLook || adopted || !look.SameAs(other: in state.Look));
        var moved = (state.HasLook && ((m_layout != access.CopyLayoutRevision) || adopted) && !SamePlacements(copies: copies, state: state, canonical: canonical));
        var pieces = look.Pieces;
        // The stride grows with a look of more pieces and holds while the looks stay under it, until they have stayed
        // under it for StrideShrinkDresses dresses, read before an unchanged group returns, so a group that settled with
        // empty slots gives them back when its shrink comes due (m_shrinkDue); a canonical dress lays the group at its
        // look's pieces, as a rebuild from empty does.
        var expired = (state.HasLook && (pieces < state.Stride) && ((m_dress - state.FullStrideDress) >= StrideShrinkDresses));

        if (!relook && !moved && !expired) {
            // A group a due visit found unchanged keeps its shrink queued.
            QueueShrink(group: group, state: state);
            return;
        }
        state.WrittenDress = m_dress;
        var stride = ((!state.HasLook || canonical || (pieces > state.Stride) || expired) ? pieces : state.Stride);
        var restride = (state.HasLook && (stride != state.Stride));
        // A canonical dress whose group already lies as a rebuild lays it (one page of exactly its placements' rows, in
        // the copies' order) changes its look as any dress does: in its entries alone.
        var canonicalLaid = (canonical && !moved && (state.Pages.Count == 1) && (state.Pages[0].Count == (state.Placed.Count * stride)));
        var whole = (!state.HasLook || (canonical && !canonicalLaid) || restride || (copyless != wasCopyless) || (look.Skinned != state.Look.Skinned));
        // The placements bound before this dress, whose rows past the new count a change of copies vacates.
        var before = state.Placed.Count;

        if (pieces >= stride) { state.FullStrideDress = m_dress; }
        m_dirtyPlacements.Clear();
        if (whole) {
            Place(copies: copies, state: state);
        } else if (moved) {
            Reseat(copies: copies, state: state);
        }
        var count = state.Placed.Count;
        // The entries: written in place at the stride they hold, laid again at another; empty while no placement draws
        // the group, so its look names no mesh in the store that no row draws.
        var heldEntries = state.Entries;
        var entries = ((heldEntries.Count == stride) ? heldEntries : m_writer.AllocateEntries(count: stride));

        for (var slot = 0; (slot < stride); slot++) {
            var entry = ((count > 0) ? EntryOf(entries: entries.Start, look: in look, slot: slot) : SdfMeshEntry.Empty);

            if (m_writer.SetEntry(look: in entry, offset: slot, run: entries)) { m_relooked++; }
        }
        state.Entries = entries;
        state.Look = look;
        state.HasLook = true;

        if (whole) {
            // Canonical: one page of exactly the placements' rows, rebound in place where the page already is that.
            var inPlace = (canonical && (state.Pages.Count == 1) && (state.Stride == stride) && (state.Pages[0].Count == (count * stride)));
            var held = m_heldPages;

            held.Clear();
            held.AddRange(collection: state.Pages);
            foreach (var page in held) { RemoveBindings(run: page); }
            state.Stride = stride;
            if (!inPlace) {
                state.Pages.Clear();
                state.PageStarts.Clear();
                state.Capacity = 0;
                AddPage(placements: (canonical ? count : (count + (count / 2))), state: state);
            }
            var bound = 0;

            for (var placement = 0; (placement < count); placement++) { bound += BindPlacement(frame: frame, matrices: ref matrices, placement: placement, state: state, updated: ref updated, visited: ref visited); }
            if (restride) { m_restrided += bound; } else { m_laid += bound; }
            if (!inPlace) { foreach (var page in held) { m_writer.Free(run: page); } }
            held.Clear();
        } else {
            if (moved) {
                GrowPages(count: count, state: state);
                // In placement order, so the rows written run upward through the pages and their journal coalesces.
                m_dirtyPlacements.Sort();
                foreach (var placement in m_dirtyPlacements.Members) {
                    if (placement >= count) { continue; }
                    m_reseated += BindPlacement(frame: frame, matrices: ref matrices, placement: placement, state: state, updated: ref updated, visited: ref visited);
                }
                // The placements that left past the last: their rows draw nothing until a copy joins there.
                for (var placement = count; (placement < before); placement++) { VacatePlacement(placement: placement, state: state); }
                ShrinkPages(count: count, frame: frame, matrices: ref matrices, state: state, updated: ref updated, visited: ref visited);
                // The placements stand in the order their moves left, not the copies' order a rebuild gives.
                m_writer.Reorder();
            }
            if (relook && copyless && (count == 1) && !m_dirtyPlacements.Contains(index: 0)) {
                // A group drawn once rebinds its placement with its look: a group drawn once in pieces names each piece.
                m_laid += BindPlacement(frame: frame, matrices: ref matrices, placement: 0, state: state, updated: ref updated, visited: ref visited);
            }
        }
        if ((heldEntries.Count > 0) && (heldEntries != state.Entries)) { m_writer.FreeEntries(run: heldEntries); }
        var slack = (((long)(state.Stride - pieces)) * count);

        m_slack += (slack - state.Slack);
        state.Slack = slack;
        QueueShrink(group: group, state: state);
    }
    // Queues a group whose stride holds empty slots for the dress its shrink is due, StrideShrinkDresses after its look
    // last used the whole stride, and never this dress or before, so a due visit that finds nothing to shrink queues the
    // group again rather than visiting it twice. Every exit of DressGroup passes here, so a group with slack is always
    // queued (OwnerState.ShrinkDue names its live queue entry; zero while it has none to wait for).
    private void QueueShrink(SdfMeshBakeGroup group, OwnerState state) {
        var due = ((state.HasLook && (state.Look.Pieces < state.Stride)) ? Math.Max(val1: (state.FullStrideDress + StrideShrinkDresses), val2: (m_dress + 1L)) : 0L);

        if (due == state.ShrinkDue) { return; }
        state.ShrinkDue = due;
        if (due > 0L) { m_shrinkDue.Enqueue(element: group, priority: due); }
    }
    // Visits the groups whose stride's shrink is due by this dress (m_shrinkDue) and still drawn, as a dress that touched
    // them would.
    private int DressShrinksDue(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        var dressed = 0;

        m_dressPath = "shrink-due";
        while (m_shrinkDue.TryPeek(element: out var group, priority: out var due) && (due <= m_dress)) {
            _ = m_shrinkDue.Dequeue();
            if (!m_groups.TryGetValue(key: group, value: out var state) || (state.ShrinkDue != due)) { continue; }
            if (!access.Lists(group: group) || (access.MeshOf(group: group) is not { } mesh)) { continue; }
            state.ShrinkDue = 0L;
            DressGroup(access: in access, frame: frame, group: group, matrices: ref matrices, mesh: mesh, updated: ref updated, visited: ref visited);
            dressed++;
        }
        return dressed;
    }
    // The pages a whole dress lays again, kept across dresses so a dress allocates none.
    private readonly List<SdfMeshRows.Run> m_heldPages = [];

    // Adds a page of `placements` placements past the pages a group holds, at its stride.
    private void AddPage(OwnerState state, int placements) {
        if (placements <= 0) { return; }
        state.Pages.Add(item: m_writer.Allocate(count: (placements * state.Stride)));
        state.PageStarts.Add(item: state.Capacity);
        state.Capacity += placements;
    }
    // Adds a page when a group's placements outgrow its pages: half again the room they hold, so the pages a group's growth
    // adds number about the logarithm of its placements, and no placement moves.
    private static int GrowthOf(int capacity, int count) => Math.Max(val1: (count - capacity), val2: Math.Max(val1: 1, val2: (capacity / 2)));
    private void GrowPages(OwnerState state, int count) {
        if (count > state.Capacity) { AddPage(placements: GrowthOf(capacity: state.Capacity, count: count), state: state); }
    }
    // Frees the group's last page while no placement lies in it and the pages before it keep at least its room of slack, so
    // a group whose copies come and go about a page's edge allocates and frees nothing; lays the pages again into one when
    // they hold more than three times its placements.
    private void ShrinkPages(OwnerState state, int count, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        while (state.Pages.Count > 0) {
            var last = (state.Pages.Count - 1);
            var start = state.PageStarts[last];
            var size = (state.Capacity - start);

            if ((count > start) || ((start - count) < size)) { break; }
            RemoveBindings(run: state.Pages[last]);
            m_writer.Free(run: state.Pages[last]);
            state.Pages.RemoveAt(index: last);
            state.PageStarts.RemoveAt(index: last);
            state.Capacity = start;
        }
        if ((state.Pages.Count <= 1) || (state.Capacity <= (3 * count))) { return; }
        var held = m_heldPages;

        held.Clear();
        held.AddRange(collection: state.Pages);
        foreach (var page in held) { RemoveBindings(run: page); }
        state.Pages.Clear();
        state.PageStarts.Clear();
        state.Capacity = 0;
        AddPage(placements: (count + (count / 2)), state: state);
        for (var placement = 0; (placement < count); placement++) { m_relaid += BindPlacement(frame: frame, matrices: ref matrices, placement: placement, state: state, updated: ref updated, visited: ref visited); }
        foreach (var page in held) { m_writer.Free(run: page); }
        held.Clear();
    }
    // The page and the row offset in it of a placement's first slot.
    private static (SdfMeshRows.Run Page, int Offset) RowOf(OwnerState state, int placement) {
        var page = (state.Pages.Count - 1);

        while (state.PageStarts[page] > placement) { page--; }
        return (state.Pages[page], ((placement - state.PageStarts[page]) * state.Stride));
    }
    // Empties a placement's rows, which then draw nothing until a copy joins there.
    private void VacatePlacement(OwnerState state, int placement) {
        if (placement >= state.Capacity) { return; }
        var (page, offset) = RowOf(placement: placement, state: state);

        RemoveBindings(count: state.Stride, first: offset, run: page);
        for (var slot = 0; (slot < state.Stride); slot++) { m_writer.Vacate(offset: (offset + slot), run: page); }
    }
    // Binds one placement's rows, each naming its group's entry of its slot (OwnerState's layout), and answers how many. A
    // row that holds a binding has it reset where it stands (Binding), so a row rebound for the copy it named derives
    // nothing of that copy again; any other takes a released binding.
    private int BindPlacement(OwnerState state, int placement, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        var (page, offset) = RowOf(placement: placement, state: state);
        var copy = state.Placed[placement];
        var look = state.Look;
        DrawBinding? first = null;

        for (var slot = 0; (slot < state.Stride); slot++) {
            var row = ((page.Start + offset) + slot);
            var binding = Binding(copyIndex: copy, entry: (state.Entries.Start + slot), group: look.Group, identity: ((copy < 0) ? IdentityOf(look: in look, slot: slot) : null), row: row);

            // Every row of a placement draws one copy of one group, so they share what their poses derive of the pair.
            if (first is null) { first = binding; } else { binding.ShareDerived(other: first); }
            Bind(binding: binding, frame: frame, matrices: ref matrices, offset: (offset + slot), run: page);
            visited++; updated++;
        }
        return state.Stride;
    }

    // What every placement of a group draws: its mesh and the floor kept beside it (SdfMeshPathBake.FrameAccess.FloorOf),
    // their tiers, materials and trace, and the band both share.
    private readonly record struct GroupLook(SdfMeshBakeGroup Group, SdfMesh Mesh, SdfMesh? Floor, int Tier, int FloorTier, SdfMesh? Trace,
        int Material, int FloorMaterial, SdfMeshBand Band, bool Chunked) {
        // The pieces the look draws: its mesh's, then its floor's.
        public int Pieces => (Mesh.PieceCount + (Floor?.PieceCount ?? 0));
        // Whether the look's mesh has members, which every look of one group agrees on (its tiers and floor bake one
        // shape's slots); a group that changed it is laid again whole, since its rows' records depend on it.
        public bool Skinned => !Mesh.Piece(index: 0).Members.IsEmpty;
        // Whether two looks draw alike: the same meshes by reference, tiers, materials, trace and band.
        public bool SameAs(in GroupLook other) =>
            ReferenceEquals(objA: Group, objB: other.Group) && ReferenceEquals(objA: Mesh, objB: other.Mesh) && ReferenceEquals(objA: Floor, objB: other.Floor) &&
            (Tier == other.Tier) && (FloorTier == other.FloorTier) && ReferenceEquals(objA: Trace, objB: other.Trace) && (Material == other.Material) &&
            (FloorMaterial == other.FloorMaterial) && (Band == other.Band) && (Chunked == other.Chunked);
    }
    // Where the group keeps a floor, every entry of its look takes one band (SdfMeshBand): the sphere about the box holding
    // both meshes and the floor's cell.
    private static GroupLook LookOf(in SdfMeshPathBake.FrameAccess access, SdfMeshBakeGroup group, SdfMesh mesh, IReadOnlyList<int>? copies) {
        var floor = access.FloorOf(group: group);
        var tier = access.TierOf(group: group);
        var band = ((floor is null) ? SdfMeshBand.None : SdfMeshBand.Of(
            floor: floor,
            floorTier: access.FloorTierOf(group: group),
            high: Vector3.Max(value1: mesh.PositionHigh, value2: floor.PositionHigh),
            low: Vector3.Min(value1: mesh.PositionLow, value2: floor.PositionLow)
        ));

        return new(Band: band, Chunked: ((copies is null) && (mesh.Chunks.Count > 0)), Floor: floor, FloorMaterial: ((floor is null) ? 0 : access.FloorMaterialOf(group: group)),
            FloorTier: ((floor is null) ? tier : access.FloorTierOf(group: group)), Group: group, Material: access.MaterialOf(group: group), Mesh: mesh, Tier: tier,
            Trace: access.TraceOf(group: group));
    }
    // The entry a look gives a slot of a group whose entries start at `entries`: a piece of its mesh as the fine tier,
    // naming the look's floor entries where it keeps a floor, then a piece of its floor, then empty past its pieces.
    private static SdfMeshEntry EntryOf(in GroupLook look, int slot, int entries) {
        var pieces = look.Mesh.PieceCount;
        var floorPieces = (look.Floor?.PieceCount ?? 0);

        if (slot < pieces) {
            var band = ((look.Floor is null) ? look.Band : (look.Band with { FloorEntry = (entries + pieces), FloorEntries = floorPieces, Role = SdfMeshBandRole.Fine }));

            return new(band: band, material: look.Material, mesh: look.Mesh.Piece(index: slot), piece: slot, tier: look.Tier, trace: look.Trace);
        }
        if (slot < (pieces + floorPieces)) {
            return new(band: (look.Band with { Role = SdfMeshBandRole.Floor }), material: look.FloorMaterial, mesh: look.Floor!.Piece(index: (slot - pieces)),
                piece: (slot - pieces), tier: look.FloorTier, trace: null);
        }
        return SdfMeshEntry.Empty;
    }
    // The picking identity of a row of a group drawn once: the piece its slot draws, for a group drawn in pieces, and the
    // group otherwise.
    private static object IdentityOf(in GroupLook look, int slot) {
        if (!look.Chunked) { return look.Group; }
        var pieces = look.Mesh.PieceCount;

        if (slot < pieces) { return look.Mesh.Piece(index: slot); }
        if ((look.Floor is { } floor) && (floor.Chunks.Count > 0) && (slot < (pieces + floor.PieceCount))) { return floor.Piece(index: (slot - pieces)); }
        return look.Group;
    }

    // The state a group new to the dresser starts from: the state of the group it replaces, where the bake set it in the
    // place of a group bound where it is (SdfMeshBakeGroup.SameBinding: the same selector, kind, slot and instances, so
    // the same copies and rows), which the bake no longer lists; otherwise an empty one. A retier sets a new group in its
    // predecessor's place, so taking the predecessor's entries, pages, placements and stride makes the retier a change of
    // look of the entries, rather than a group drawn from empty in one frame. The predecessor's own removal (DressTouched,
    // DressGroups) then finds no state to free. Its rows' bindings are retargeted to the replacement, whose plan (instances,
    // slot, materials, flags) a binding reads and which it shares, so no row is written for them; the adoption counts as a
    // change of look (DressGroup), which writes every entry and rebinds a group drawn once, whose rows name the group. Only
    // within the program the dresser last dressed (m_sameProgram): another program's group of the same binding may read
    // other materials.
    private OwnerState Adopt(in SdfMeshPathBake.FrameAccess access, SdfMeshBakeGroup group, out bool adopted) {
        var key = (group.Selector, group.Dynamic);

        adopted = (m_sameProgram && m_bySelector.TryGetValue(key: key, value: out var predecessor) && !ReferenceEquals(objA: predecessor, objB: group) &&
            m_groups.ContainsKey(key: predecessor) && !access.Lists(group: predecessor) && predecessor.SameBinding(other: group));
        if (adopted) {
            _ = m_groups.Remove(key: m_bySelector[key], value: out var held);
            m_groups.Add(key: group, value: held!);
            m_bySelector[key] = group;
            m_adopted++;
            held!.AdoptedDress = m_dress;
            // The predecessor's queued shrink is keyed by it: the dress that adopts queues the replacement's again.
            held!.ShrinkDue = 0L;
            foreach (var page in held.Pages) {
                for (var row = page.Start; (row < (page.Start + page.Count)); row++) {
                    if ((row < m_bindings.Length) && (m_bindings[row] is { } binding)) { binding.Retarget(group: group); }
                }
            }
            return held;
        }
        var state = new OwnerState();

        m_groups.Add(key: group, value: state);
        m_bySelector[key] = group;
        return state;
    }
    // Whether this dress dresses the program the last dress did, from rows it holds: only then may it hand a predecessor's
    // state to its replacement (Adopt).
    private bool m_sameProgram;
    // The group each state was last keyed by, by selector and kind, which a replacement finds its predecessor through
    // (Adopt); an entry may name a group the dresser has since let go of, which Adopt then passes over.
    private readonly Dictionary<(int Selector, bool Dynamic), SdfMeshBakeGroup> m_bySelector = [];
    // The groups a dress set in their predecessors' places (Adopt).
    private int m_adopted;

    // Lets go of a group's selector entry when the dresser lets go of its state, so the map holds no group it dropped.
    private void Forget(SdfMeshBakeGroup group) => _ = m_bySelector.Unlist(key: (group.Selector, group.Dynamic), listed: group);

    // Whether the group's placements hold exactly the copies: as a set, or, for the canonical layout, in their order. A
    // group's copies (FrameAccess.CopiesOf) and its placements each name a copy at most once, so equal counts and every
    // copy placed are the same set.
    private bool SamePlacements(IReadOnlyList<int>? copies, OwnerState state, bool canonical) {
        if (copies is null) { return ((state.Placed.Count == 1) && (state.Placed[0] < 0)); }
        if (copies.Count != state.Placed.Count) { return false; }
        if (canonical) {
            for (var index = 0; (index < copies.Count); index++) { if (state.Placed[index] != copies[index]) { return false; } }
            return true;
        }
        MarkPlaced(state: state);
        for (var index = 0; (index < copies.Count); index++) { if (!m_placedCopies.Contains(index: copies[index])) { return false; } }
        return true;
    }
    // Marks the copies a group's placements draw (m_placedCopies), the group drawn once marking none.
    private void MarkPlaced(OwnerState state) {
        m_placedCopies.Clear();
        foreach (var copy in state.Placed) { if (copy >= 0) { _ = m_placedCopies.Add(index: copy); } }
    }
    // Lays the placements out in the copies' order (or the group once), every one to be bound.
    private static void Place(IReadOnlyList<int>? copies, OwnerState state) {
        state.Placed.Clear();
        if (copies is null) {
            state.Placed.Add(item: -1);
            return;
        }
        for (var index = 0; (index < copies.Count); index++) { state.Placed.Add(item: copies[index]); }
    }
    // Moves the placements to the copies: each copy that joined takes the placement of a copy that left, the lowest first,
    // so a copy that only moved to another position (a streamed copy taking a vacated one) rebinds its one placement;
    // the copies that left past those give their placements to the last placement, from the last, and the copies that
    // joined past those take the placement past the last. The placements whose copy changed are marked to bind
    // (m_dirtyPlacements). The copies and the placements are compared through marks indexed by copy (m_wantedCopies,
    // m_placedCopies), so a reseat costs two passes of array reads over the group, and no hashing.
    private void Reseat(IReadOnlyList<int>? copies, OwnerState state) {
        var wanted = m_wantedCopies;
        var leaving = m_leavingPlacements;

        wanted.Clear();
        leaving.Clear();
        MarkPlaced(state: state);
        if (copies is not null) { for (var index = 0; (index < copies.Count); index++) { _ = wanted.Add(index: copies[index]); } }
        for (var placement = 0; (placement < state.Placed.Count); placement++) {
            if (!wanted.Contains(index: state.Placed[placement])) { leaving.Add(item: placement); }
        }
        var paired = 0;

        if (copies is not null) {
            for (var index = 0; (index < copies.Count); index++) {
                var copy = copies[index];

                if (m_placedCopies.Contains(index: copy)) { continue; }
                if (paired < leaving.Count) {
                    var placement = leaving[paired++];

                    state.Placed[placement] = copy;
                    _ = m_dirtyPlacements.Add(index: placement);
                    continue;
                }
                _ = m_dirtyPlacements.Add(index: state.Placed.Count);
                state.Placed.Add(item: copy);
            }
        }
        // Copies joined past the leavers only once every leaver was paired, so the last placement each unpaired leaver
        // takes is never another unpaired one: those above it have gone already.
        for (var at = (leaving.Count - 1); (at >= paired); at--) {
            var placement = leaving[at];
            var last = (state.Placed.Count - 1);

            if (placement != last) {
                state.Placed[placement] = state.Placed[last];
                _ = m_dirtyPlacements.Add(index: placement);
            }
            state.Placed.RemoveAt(index: last);
        }
        m_placedCopies.Clear();
        wanted.Clear();
    }

    // The placements a reseat moved, and the copies a group's placements draw and are moved to, kept across dresses so a
    // dress allocates none.
    private readonly MarkedIndexSet m_dirtyPlacements = new();
    private readonly MarkedIndexSet m_placedCopies = new();
    private readonly MarkedIndexSet m_wantedCopies = new();
    private readonly List<int> m_leavingPlacements = [];

    // Lets go of the rows a copy's own mesh held at an index, if any.
    private void DropOwn(int index) {
        if (!m_own.Remove(key: index, value: out var state)) { return; }
        RemoveBindings(run: state.Run);
        m_writer.Free(run: state.Run);
    }
    private void Write(SdfMeshRows.Run run, int offset, in SdfMeshDraw draw, SdfMeshRows.Owner owner) {
        m_writer.Set(draw: draw, offset: offset, owner: owner, run: run);
        if (m_faultThisDress) { m_faultThisDress = false; throw new SdfDressFaultException(); }
    }
    // Whether a tick-locked frame's groups, copies and host draws differ from the canonical layout the rows hold: a group
    // in exactly one page of its placements' rows at a stride of its look's pieces.
    private bool CountsChange(SdfFrame frame, SdfMeshPathBake.FrameAccess access) {
        if (m_host.Count != frame.MeshDraws.Count) { return true; }
        var finished = 0;

        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            finished++;
            var floor = access.FloorOf(group: group);
            var pieces = (mesh.PieceCount + (floor?.PieceCount ?? 0));
            var rows = (pieces * (access.CopiesOf(group: group)?.Count ?? 1));

            if (!m_groups.TryGetValue(key: group, value: out var state) || (state.Stride != pieces) || (state.Entries.Count != pieces) ||
                ((rows == 0) ? (state.Pages.Count != 0) : ((state.Pages.Count != 1) || (state.Pages[0].Count != rows)))) { return true; }
        }
        if (finished != m_groups.Count) { return true; }
        var own = 0;

        for (var i = 0; (i < frame.MeshInstances.Count); i++) { if (frame.MeshInstances[i].Mesh is not null) { own++; if (!m_own.ContainsKey(key: i)) { return true; } } }
        return (own != m_own.Count);
    }
    private void StartOver() {
        m_writer.StartOver();
        m_groups.Clear(); m_own.Clear(); m_bindingsByOwner.Clear(); m_orders.Clear(); m_bySelector.Clear(); m_shrinkDue.Clear();
        foreach (var binding in m_bindings) { if (binding is not null) { m_releasedBindings.Push(item: binding.Release()); } }
        Array.Clear(array: m_bindings);
        m_host = default; m_program = null; m_layout = -1; m_layoutWhole = -1; m_product = -1; m_slotEnd = 0; m_slack = 0;
    }
    private void RemoveBindings(SdfMeshRows.Run run) => RemoveBindings(count: run.Count, first: 0, run: run);
    // Releases the bindings of `count` rows of a run from its row `first`.
    private void RemoveBindings(SdfMeshRows.Run run, int first, int count) {
        for (var row = (run.Start + first); (row < (run.Start + first + count)); row++) {
            if (row >= m_bindings.Length) { continue; }
            if (m_bindings[row] is { } released) { m_releasedBindings.Push(item: released.Release()); }
            m_bindings[row] = null;
            m_bindingsByOwner.Remove(row: row);
        }
    }

    // The bindings rows let go of, which only this stack holds once removed: the next bind takes one and resets it.
    private readonly Stack<DrawBinding> m_releasedBindings = new();

    // A binding for a row: the one the row holds, reset where it stands, when `row` names a row bound now; otherwise one a
    // row let go of, or a new one.
    private DrawBinding Binding(SdfMeshBakeGroup? group, int copyIndex, int entry, object? identity = null, SdfMesh? ownMesh = null, int piece = 0, int row = -1) {
        if ((row >= 0) && (row < m_bindings.Length) && (m_bindings[row] is { } held)) {
            return held.Reset(copyIndex: copyIndex, entry: entry, group: group, identity: identity, ownMesh: ownMesh, piece: piece);
        }
        return (m_releasedBindings.TryPop(result: out var released)
            ? released.Reset(copyIndex: copyIndex, entry: entry, group: group, identity: identity, ownMesh: ownMesh, piece: piece)
            : new DrawBinding(copyIndex: copyIndex, entry: entry, group: group, identity: identity, ownMesh: ownMesh, piece: piece));
    }
    private void Bind(SdfMeshRows.Run run, int offset, DrawBinding binding, SdfFrame frame, ref int matrices) {
        var row = (run.Start + offset);

        ArrayCapacity.EnsureLength(array: ref m_bindings, required: (row + 1));
        m_bindings[row] = binding;
        binding.Run = run;
        IndexBinding(binding: binding, row: row);
        _ = binding.Repose(frame: frame, matrices: ref matrices, orders: m_orders);
        Write(run, offset, in binding.Draw, OwnerOf(binding: binding));
    }
    private static SdfMeshRows.Owner OwnerOf(DrawBinding binding) => new(Instance: binding.FirstInstance, RigidCopy: (binding.CopyIndex >= 0));
    private void IndexBinding(int row, DrawBinding binding) {
        m_bindingsByOwner.Remove(row: row);
        if (binding.CopyIndex >= 0) { m_bindingsByOwner.Set(row, (true, binding.CopyIndex)); } else if (binding.Slot is { } slot) { m_bindingsByOwner.Set(key: (false, slot), row: row); m_slotEnd = Math.Max(val1: m_slotEnd, val2: (slot + 1)); ForgetSlotUnits(slot: slot); }
    }
    // A row bound to a slot is posed at the slot's units as they are now, which the slot's record (m_slotUnits) may not
    // hold: the record is forgotten, so the slot's next move walks its rows once and records its units again.
    private void ForgetSlotUnits(int slot) {
        if (slot >= m_slotUnits.Length) {
            var grown = m_slotUnits.Length;

            Array.Resize(array: ref m_slotUnits, newSize: ArrayCapacity.Grown(grown, (slot + 1)));
            m_slotUnits.AsSpan(start: grown).Fill(value: float.NaN);
        }
        m_slotUnits[slot] = float.NaN;
    }
    private void AddCandidates((bool Copy, int Index) key) {
        for (var row = m_bindingsByOwner.First(key: key); (row >= 0); row = m_bindingsByOwner.Next(row: row)) { _ = m_candidates.Add(index: row); }
    }
    private (SdfMeshRows.Run Run, int Offset) BindingRun(int row) => (m_bindings[row]!.Run, (row - m_bindings[row]!.Run.Start));
    // Rebuilds the frame's rows and entries from first principles and compares them with the table: every listed group's
    // entries from the look the bake shows for it (EntryOf), compared entry by entry, then every row resolved through the
    // entries a rebuild from empty would name, compared as staged content, matched within buckets of mesh and object key.
    // A group's rows are rebuilt at the placements it holds (each checked against the copies the bake names), and through
    // the entries it holds, whose run a rebuild would lay elsewhere; their contents are what the first comparison checked.
    // The row checks' failure lines name a mesh by its identity hash and size, an entry and a look by every field the
    // comparison reads, and a group's state by what dressed it last.
    private static string Describe(SdfMesh? mesh) =>
        ((mesh is null) ? "none" : $"#{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: mesh):x8}({mesh.TriangleCount}t,{mesh.PieceCount}p)");
    private static string Describe(in SdfMeshEntry entry) =>
        $"mesh {Describe(mesh: entry.Mesh)} piece {entry.Piece} tier {entry.Tier} trace {Describe(mesh: entry.Trace)} material {entry.Material} band {entry.Band}";
    private static string Describe(in GroupLook look) =>
        $"mesh {Describe(mesh: look.Mesh)} floor {Describe(mesh: look.Floor)} tier {look.Tier} floor-tier {look.FloorTier} trace {Describe(mesh: look.Trace)} " +
        $"material {look.Material} floor-material {look.FloorMaterial} band {look.Band} chunked {look.Chunked} pieces {look.Pieces}";
    private string DescribeState(in GroupLook look, OwnerState state) =>
        $"stride {state.Stride} pieces {look.Pieces} entries {state.Entries.Start}+{state.Entries.Count} placements {state.Placed.Count} " +
        $"shrink-due {state.ShrinkDue} full-stride-dress {state.FullStrideDress} dress {m_dress} visited {state.VisitedDress} by {state.VisitedBy} " +
        $"written {state.WrittenDress} adopted {state.AdoptedDress}";
    private void CheckDress(SdfFrame frame, SdfMeshPathBake.FrameAccess access) {
        var expected = new List<SdfMeshDraw>(collection: frame.MeshDraws);
        var matrices = 0;

        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            var copies = access.CopiesOf(group: group);
            var look = LookOf(access: in access, copies: copies, group: group, mesh: mesh);

            if (!m_groups.TryGetValue(key: group, value: out var state) || !state.HasLook) {
                SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.EntryMismatch);
                SdfRowChecks.DressFailure(message: $"group {group.Selector} listed with no entries");
                continue;
            }
            if (state.Stride < look.Pieces) { SdfRowChecks.DressFailure(message: $"group {group.Selector} stride {state.Stride} under its look's {look.Pieces} pieces; {DescribeState(look: in look, state: state)}"); }
            var drawn = ((copies?.Count ?? 1) > 0);

            for (var slot = 0; (slot < state.Entries.Count); slot++) {
                SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Entries);
                var held = m_rows.Entry(entry: (state.Entries.Start + slot));
                var rebuilt = (drawn ? EntryOf(entries: state.Entries.Start, look: in look, slot: slot) : SdfMeshEntry.Empty);

                if (held != rebuilt) {
                    SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.EntryMismatch);
                    SdfRowChecks.DressFailure(message:
                        $"group {group.Selector} entry {slot} holds another look: held [{Describe(entry: in held)}], rebuilt [{Describe(entry: in rebuilt)}]; " +
                        $"held look [{Describe(look: in state.Look)}], rebuilt look [{Describe(look: in look)}]; drawn={drawn}; {DescribeState(look: in look, state: state)}");
                }
            }
            var placements = (SamePlacements(canonical: false, copies: copies, state: state) ? state.Placed.Count : 0);

            if (placements != (copies?.Count ?? 1)) { SdfRowChecks.DressFailure(message: $"group {group.Selector} places {state.Placed.Count} copies of {(copies?.Count ?? 1)}; {DescribeState(look: in look, state: state)}"); }
            for (var placement = 0; (placement < placements); placement++) {
                var copy = state.Placed[placement];

                for (var slot = 0; (slot < state.Stride); slot++) {
                    var binding = new DrawBinding(copyIndex: copy, entry: (state.Entries.Start + slot), group: group, identity: ((copy < 0) ? IdentityOf(look: in look, slot: slot) : null));

                    _ = binding.Repose(frame: frame, matrices: ref matrices, orders: m_orders);
                    expected.Add(item: binding.Draw.WithLook(look: EntryOf(entries: state.Entries.Start, look: in look, slot: slot)));
                }
            }
        }
        for (var i = 0; (i < frame.MeshInstances.Count); i++) {
            if (frame.MeshInstances[i].Mesh is not { } mesh) { continue; }
            for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                var binding = new DrawBinding(copyIndex: i, entry: -1, group: null, ownMesh: mesh.Piece(index: piece), piece: piece);

                _ = binding.Repose(frame: frame, matrices: ref matrices, orders: m_orders);
                expected.Add(item: binding.Draw);
            }
        }
        SdfSlotClip.Apply(expected, frame.SlotClips);
        // The rebuilt draws by their mesh's identity and their object key, which two draws staging the same content share
        // (SdfMeshDraw.SameStagedContent compares the mesh by reference); a row naming an empty entry has no mesh and keys
        // on none. A row owning its entry reads as its own look (the rows' indexer), which the rebuild names by no index.
        var buckets = new Dictionary<(int Mesh, uint ObjectKey), List<int>>();
        var unmatched = 0;

        for (var at = 0; (at < expected.Count); at++) {
            var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: expected[at].Mesh), expected[at].ObjectKey);

            if (!buckets.TryGetValue(key: key, value: out var bucket)) { buckets.Add(key: key, value: bucket = []); }
            bucket.Add(item: at);
            unmatched++;
        }
        foreach (var (row, live) in m_rows.Live()) {
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Dress);
            var found = -1;

            if (buckets.TryGetValue(key: (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: live.Mesh), live.ObjectKey), value: out var bucket)) {
                for (var at = 0; ((found < 0) && (at < bucket.Count)); at++) { if (expected[bucket[at]].SameStagedContent(other: in live)) { found = at; } }
            }
            if (found < 0) {
                SdfRowChecks.DressFailure(message: $"unexpected row {row}, owner {m_rows.OwnerOf(row: row)}, identity {live.Identity}, entry {live.Entry} " +
                    $"[{Describe(entry: m_rows.Entry(entry: m_rows.RecordOf(row: row).Entry))}], slot {(live.FrameSlot ?? -1)}, material {live.Material}, object key {live.ObjectKey}");
                continue;
            }
            bucket![found] = bucket[^1];
            bucket.RemoveAt(index: (bucket.Count - 1));
            unmatched--;
        }
        if (unmatched != 0) { SdfRowChecks.DressFailure(message: $"missing {unmatched} rebuilt rows"); }
    }

    /// <summary>Releases the row table's mesh claims.</summary>
    public void Dispose() { if (m_disposed) { return; } m_disposed = true; StartOver(); m_releasedBindings.Clear(); }

    // A row's draw without its look: a placement of a group, naming the group's entry of its slot, or one piece of a
    // copy's own mesh, holding its own look. A moving group's and a moving copy's draws are placed by their slots
    // (SdfMeshDraw.PlacedBySlot): the draw keeps their scale, so the slot moving leaves it standing.
    // A row is rebound whenever its group's copies move or its group is laid again, so a binding a dress lets go of
    // (Release) is kept and bound again (Reset) rather than allocated anew. Reset writes every field a draw is made of, so
    // a reused binding answers exactly as a new one would; what it derived of the copy it named (its pick surface and
    // motion identity) it keeps, since Repose takes each only where it still matches the copy, so a row rebound in place
    // for the copy it named allocates nothing. Release lets go of those too.
    private sealed class DrawBinding {
        private SdfMeshBakeGroup? m_group;
        private int m_copyIndex;
        // The group's entry the row names, or -1 for a copy's own mesh's row, which holds its own look.
        private int m_entry;
        // A group drawn once's picking identity (the group, or the piece a group drawn in pieces draws).
        private object? m_identity;
        // A copy's own mesh's piece and its index.
        private SdfMesh? m_ownMesh;
        private int m_piece;

        public DrawBinding(SdfMeshBakeGroup? group, int copyIndex, int entry, object? identity = null, SdfMesh? ownMesh = null, int piece = 0) =>
            Reset(copyIndex: copyIndex, entry: entry, group: group, identity: identity, ownMesh: ownMesh, piece: piece);

        // Makes this binding the one the constructor would make of the same arguments.
        public DrawBinding Reset(SdfMeshBakeGroup? group, int copyIndex, int entry, object? identity = null, SdfMesh? ownMesh = null, int piece = 0) {
            (m_group, m_copyIndex, m_entry, m_identity, m_ownMesh, m_piece) = (group, copyIndex, entry, identity, ownMesh, piece);
            (m_copy, m_copyRevision, m_draw, m_posed, m_scale, Run) = (null, 0L, default, false, 1f, default);
            (m_baseMaterialOrder, m_materialOffset) = (null, 0);
            return this;
        }
        // Lets go of every mesh, group and copy the binding names, so a kept binding holds nothing alive.
        public DrawBinding Release() {
            (m_group, m_identity, m_ownMesh) = (null, null, null);
            (m_motionSource, m_motionGroup, m_motionIdentity, m_copy, m_pickIdentity, m_draw) = (null, null, null, null, null, default);
            (m_baseMaterialOrder, m_materialOffset) = (null, 0);
            return this;
        }
        // Takes a replacement in its predecessor's place (Adopt): the replacement shares the plan the binding reads, so
        // the draw it posed stands, and the next pose reads the replacement.
        public void Retarget(SdfMeshBakeGroup group) => m_group = group;
        // Takes what another binding's pose derived of its copy (its pick surface and motion identity), which this one's
        // pose keeps only where it matches this binding's copy and group (Repose): the rows of one placement then make
        // one of each between them rather than one a row.
        public void ShareDerived(DrawBinding other) {
            if (other.m_pickIdentity is { } surface) { m_pickIdentity = surface; }
            if (other.m_motionIdentity is { } motion) { (m_motionSource, m_motionGroup, m_motionIdentity) = (other.m_motionSource, other.m_motionGroup, motion); }
        }

        // The motion identity's source and the group whose selector it was made with (Repose), which it is made again only
        // when either differs from.
        private object? m_motionSource;
        private SdfMeshBakeGroup? m_motionGroup;
        private object? m_motionIdentity;
        private SdfMeshInstance? m_copy;
        private long m_copyRevision;
        private SdfMeshCopySurface? m_pickIdentity;
        private SdfMeshDraw m_draw;
        private bool m_posed;
        private float m_scale = 1f;
        private int[]? m_baseMaterialOrder;
        private int m_materialOffset;

        public SdfMeshRows.Run Run;

        public int CopyIndex => m_copyIndex;
        public int FirstInstance => (m_group?.FirstInstance ?? -1);
        public int? Slot => ((m_group is { Dynamic: true }) ? m_group.Slot : null);
        // The draw the row holds as last posed (Repose); read in place, since an unchanged draw is never copied out.
        public ref readonly SdfMeshDraw Draw => ref m_draw;

        // Poses the row's draw for the frame, answering whether it differs from the draw last posed. A copy's draw changes
        // only with the copy's revision, which a moving copy's pose leaves standing (SdfMeshInstance.Revision), and a
        // moving group's only with its slot's scale.
        public bool Repose(SdfFrame frame, ShiftedOrders orders, ref int matrices) {
            if (m_copyIndex >= 0) {
                var copy = frame.MeshInstances[m_copyIndex];
                var firstInstance = (m_group?.FirstInstance ?? -1);

                var baseOrder = m_group?.MaterialOrder;
                var offset = copy.MaterialOffset;

                if (ReferenceEquals(objA: copy, objB: m_copy) && (m_copyRevision == copy.Revision) && (m_draw.FrameSlot == copy.FrameSlot) && (m_pickIdentity?.FirstInstance == firstInstance) && (m_materialOffset == offset) && ReferenceEquals(objA: m_baseMaterialOrder, objB: baseOrder) &&
                    (m_draw.Glass == (m_group?.Glass ?? false)) && (m_draw.CastsNoShadow == (copy.Preview || (m_group?.CastsNoShadow ?? false)))) {
                    return false;
                }
                m_copy = copy;
                m_copyRevision = copy.Revision;
                if ((m_pickIdentity is null) || !Equals(objA: m_pickIdentity.Identity, objB: copy.Identity) || (m_pickIdentity.FirstInstance != firstInstance)) {
                    m_pickIdentity = new SdfMeshCopySurface(copy.Identity, firstInstance);
                }
                var source = (copy.MotionIdentity ?? copy.Identity);

                if ((m_motionIdentity is null) || !Equals(objA: m_motionSource, objB: source) || !ReferenceEquals(objA: m_motionGroup, objB: m_group)) {
                    m_motionSource = source;
                    m_motionGroup = m_group;
                    m_motionIdentity = ((source, (((object?)m_group?.Selector) ?? "mesh")));
                }
                matrices++;
                // A palette offset shifts the group's order onto one array every row of that order and offset shares, and
                // none writes: a row's draw keeps the array it was posed with.
                var materialIndices = (((offset == 0) || (baseOrder is null)) ? baseOrder : orders.Of(offset: offset, order: baseOrder));

                m_baseMaterialOrder = baseOrder;
                m_materialOffset = offset;
                // A group's copy's material word is its palette offset, which its entry's material is offset by; a copy's
                // own mesh's is its whole material.
                // A moving copy's slot supplies the rotation. Recovering SlotScale from the rotated matrix would round it
                // differently as the copy turns, even though the copy's scale and revision stand.
                m_draw = new SdfMeshDraw(identity: m_pickIdentity, material: (((m_group is null) ? copy.Material : 0) + offset),
                    mesh: m_ownMesh!, objectToWorld: (copy.IsDynamic ? Matrix4x4.CreateScale(scale: copy.Scale) : copy.Matrix)) {
                    Audience = copy.Audience,
                    MaterialIndices = materialIndices,
                    FrameSlot = copy.FrameSlot,
                    Glass = (m_group?.Glass ?? false),
                    CastsNoShadow = (copy.Preview || (m_group?.CastsNoShadow ?? false)),
                    Preview = copy.Preview,
                    IsDynamic = copy.IsDynamic,
                    MotionIdentity = m_motionIdentity,
                    // Every group and piece of one placed copy is one object.
                    ObjectKey = SdfMeshObjectKeys.OfCopy(copy: m_copyIndex),
                    EdgeKey = SdfMeshObjectKeys.OfCopy(copy: m_copyIndex),
                    Piece = ((m_group is null) ? m_piece : 0),
                    UsesRootMaterialFrame = copy.UsesRootMaterialFrame,
                    Bend = copy.TemplateRange?.Bend ?? default,
                    Thin = copy.Thin,
                    Entry = ((m_group is null) ? -1 : m_entry),
                };
                return true;
            }
            var scale = (((m_group!.Dynamic) && (m_group.Slot < frame.DynamicTransforms.Count)) ? SdfMeshGeometryBuilder.UnitsOf(transform: frame.DynamicTransforms[m_group.Slot]) : m_scale);
            // Every piece and tier of one bake group is one object, and so is every group of one object the program
            // declares (SdfInstanceRange.JoinsPreviousObject); separately baked groups take their own edge keys so part
            // junctions report an edge.object seam without splitting the object in field proximity. The keys are read from
            // the frame's program and compared with the posed draw's, as every other input of the draw is, so a program
            // that moved the group's object head poses the row again.
            var objectKey = SdfMeshObjectKeys.OfGroup(head: SdfMeshObjectKeys.HeadOf(instances: frame.Program.Instances, instance: m_group.FirstInstance));
            var edgeKey = SdfMeshObjectKeys.OfGroup(head: SdfMeshObjectKeys.HeadOf(instances: frame.Program.Instances, instance: m_group.FirstInstance, separateGroups: true));

            if (m_posed && (m_scale == scale) && ReferenceEquals(objA: m_draw.MaterialIndices, objB: m_group.MaterialOrder) && (m_draw.FrameSlot == (m_group.Dynamic ? m_group.Slot : null)) && (m_draw.Glass == m_group.Glass) &&
                (m_draw.CastsNoShadow == m_group.CastsNoShadow) && (m_draw.Displacement == m_group.Displacement) && (m_draw.ObjectKey == objectKey) && (m_draw.EdgeKey == edgeKey)) {
                return false;
            }
            m_scale = scale;
            m_posed = true;
            if (m_group.Dynamic) { matrices++; }

            m_draw = new SdfMeshDraw(identity: (m_identity ?? m_group), material: 0, mesh: null!,
                objectToWorld: (m_group.Dynamic ? Matrix4x4.CreateScale(scale: scale) : Matrix4x4.Identity)) {
                MaterialIndices = m_group.MaterialOrder,
                FrameSlot = (m_group.Dynamic ? m_group.Slot : null),
                Glass = m_group.Glass,
                CastsNoShadow = m_group.CastsNoShadow,
                // A displaced surface is never static (SdfMeshDraw.IsStatic), whatever its placement does.
                Displacement = m_group.Displacement,
                IsDynamic = m_group.Dynamic,
                ObjectKey = objectKey,
                EdgeKey = edgeKey,
                Entry = m_entry,
            };
            return true;
        }
    }
}
