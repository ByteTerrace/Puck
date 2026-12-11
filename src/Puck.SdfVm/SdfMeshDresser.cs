using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>Reconciles a bake's owners into retained row allocations, reading its groups under its frame gate.</summary>
public sealed class SdfMeshDresser : IDisposable {
    private readonly SdfMeshPathBake m_bake;
    private readonly SdfMeshRows m_rows;
    private readonly SdfMeshRows.Writer m_writer;

    private sealed class OwnerState {
        public SdfMeshRows.Run Run;
        public SdfMesh? Mesh;
        // A group's placements in the order its run holds them: placement p draws the rows [p * Stride, (p + 1) * Stride)
        // of its run, one copy each, or the group once (copy -1) when nothing copies it. The run may hold rows past the
        // last placement, empty, so a placement that comes or goes moves no other (DressGroup).
        public readonly List<int> Placed = [];
        public readonly Dictionary<int, int> PlacementOf = [];
        public int Stride;
        // The tier the group's drawn mesh was baked at, which its rows carry (SdfMeshDraw.Tier).
        public int Tier = -1;
        // The mesh the irradiance volume traces in its place, which its rows carry (SdfMeshDraw.Trace).
        public SdfMesh? Trace;
        // The floor the group keeps beside its drawn mesh, which its band rows draw (SdfMeshBand), or null.
        public SdfMesh? Floor;
        // The material words the drawn mesh's rows and the floor's carry (SdfMeshPathBake.FrameAccess.MaterialOf).
        public int Material;
        public int FloorMaterial;
        public bool Seen;
    }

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

    internal SdfMeshRows.Run RowsFor(SdfMeshBakeGroup group, SdfMesh previous) =>
        m_groups.TryGetValue(group, out var state) && ReferenceEquals(state.Mesh, previous) ? state.Run : default;

    private SdfProgram? m_program;

    // The bake's copy layout revisions and product revision the last dress reconciled the groups at. The group walk
    // stands while all three do: the bake moves its product revision on every change to its group list, a group's drawn
    // mesh or the tier it was baked at (SdfMeshPathBake.Replace, Group.SetDraw, FinishReplacements), and its copy layout
    // revision on every change to a group's copies (IndexCopies), which are all a group's rows read. Every change but one
    // the bake cannot name touches its groups (FrameAccess.TouchedAt), so the dress reconciles those alone; a whole copy
    // layout change (CopyLayoutWholeRevision) or a whole list (FrameAccess.Whole) reconciles every group.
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
            LongSteps.Note(marks: marks, steps: DressSteps, source: "Puck.SdfVm", tag: (m_startedOver ? "[sdf.dress] long from empty" : "[sdf.dress] long"), countName: "groups", count: m_groupsVisited);
            if (!again) { return dressed; }
        }
    }

    private SdfFrame DressHeld(SdfFrame frame, ref SdfMeshPathBake.FrameAccess access, out bool again) {
        again = false;
        m_faultThisDress |= SdfRowChecks.TakeDressFault();
        var retry = m_pending;

        m_pending = true;
        var forced = SdfRowChecks.TakePack();
        // The rows free past what packing allows are the holes no run holds: the empty rows a group keeps past its last
        // placement are its own (DressGroup), bounded by its run's relay.
        var startOver = (retry || forced || ((m_rows.Count > 0) && ((m_rows.Count - m_rows.AllocatedCount) > (m_rows.Count / SdfMeshRows.PackingFreeDivisor))) ||
            (frame.TickLocked && (!m_rows.Canonical || CountsChange(access: access, frame: frame))));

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

        if (!startOver && !programChanged && (m_product == access.Revision) && (m_layout == access.CopyLayoutRevision)) {
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.DressGroupsStood);
        } else if (startOver || programChanged || access.Whole || (m_product < 0) || (m_layoutWhole != access.CopyLayoutWholeRevision)) {
            groupsVisited = access.GroupCount;
            DressGroups(access: in access, frame: frame, matrices: ref matrices, updated: ref updated, visited: ref visited);
        } else {
            // The bake names every group it changed since the last dress, its drawn product (SdfMeshPathBake.Touch) or its
            // copies (TouchCopies), so the rest stand.
            groupsVisited = access.TouchedCount;
            DressTouched(access: in access, frame: frame, matrices: ref matrices, updated: ref updated, visited: ref visited);
        }
        if (localized) { ForceTouched(access: in access); }
        // Every group read is done and the rows claim every mesh they draw: the rest of the dress (copies' own meshes,
        // poses, clips, publishing) reads no group, so the bake's workers publish meanwhile. The row checks read the
        // groups again at the end, and keep the gate.
        m_groupsVisited = groupsVisited;
        if (!SdfRowChecks.Enabled) { access.Release(); }
        // A copy's own mesh: read at every copy the journal names, and dropped where the list ended before it. Each of its
        // pieces takes one row, as a group's do (RowsOf), so a chunked mesh draws whole.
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
                    Bind(state.Run, piece, Binding(mesh: mesh.Piece(index: piece), group: null, copyIndex: i, piece: piece), frame, ref matrices);
                    visited++; updated++;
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
            if (!binding.Repose(frame: frame, matrices: ref matrices) && !programChanged && !m_forced.Contains(index: row)) { continue; }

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
    // Reconciles every group the bake lists with the mesh it draws, its copies and the tier its mesh was baked at,
    // rebinding a group's rows only where one of those changed, and frees the rows of groups the bake no longer lists.
    private void DressGroups(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        foreach (var state in m_groups.Values) { state.Seen = false; }
        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            DressGroup(access: in access, frame: frame, group: group, matrices: ref matrices, mesh: mesh, updated: ref updated, visited: ref visited);
        }
        m_removedGroups.Clear();
        foreach (var (group, state) in m_groups) { if (!state.Seen) { RemoveBindings(run: state.Run); m_writer.Free(run: state.Run); m_removedGroups.Add(item: group); } }
        foreach (var group in m_removedGroups) { _ = m_groups.Remove(key: group); }
    }
    // Marks the rows of every group the bake names changed since the last dress (every group, for a whole list) to be posed
    // and written again (m_forced), as a program that names no changes has every row: the rows of a program's changes.
    private void ForceTouched(in SdfMeshPathBake.FrameAccess access) {
        if (access.Whole) {
            foreach (var state in m_groups.Values) { ForceRows(run: state.Run); }
            return;
        }
        for (var t = 0; (t < access.TouchedCount); t++) {
            if (m_groups.TryGetValue(key: access.TouchedAt(index: t), value: out var state)) { ForceRows(run: state.Run); }
        }
    }
    private void ForceRows(SdfMeshRows.Run run) {
        for (var row = run.Start; (row < (run.Start + run.Count)); row++) {
            if ((row < m_bindings.Length) && (m_bindings[row] is not null)) { _ = m_forced.Add(index: row); }
        }
    }
    // The rows a localized program change poses and writes again whether or not their draws moved (ForceTouched).
    private readonly MarkedIndexSet m_forced = new();

    // Reconciles only the groups the bake names changed since the last dress (SdfMeshPathBake.FrameAccess.TouchedAt): a
    // group still listed with a mesh to draw as DressGroups does, and any other gives up the rows it held.
    private void DressTouched(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, ref int matrices, ref int visited, ref int updated) {
        for (var t = 0; (t < access.TouchedCount); t++) {
            var group = access.TouchedAt(index: t);

            if (access.Lists(group: group) && (access.MeshOf(group: group) is { } mesh)) {
                DressGroup(access: in access, frame: frame, group: group, matrices: ref matrices, mesh: mesh, updated: ref updated, visited: ref visited);
                continue;
            }
            if (m_groups.Remove(key: group, value: out var state)) {
                RemoveBindings(run: state.Run);
                m_writer.Free(run: state.Run);
            }
        }
    }
    // Rebinds a group's rows where its mesh, its floor, its copies, its tier or its trace changed. A copy that joins the
    // group takes the placement of one that left, and only past those does a leaver give its placement to the group's last
    // or a joiner take the placement past the last (Reseat), so a membership change rewrites the rows of the placements it
    // moved alone; the run is laid again (every placement
    // rebound) only once the placements outgrow it or fall to a third of it. A tick-locked frame is dressed in the
    // canonical layout instead, which a rebuild from empty gives: the copies' order, in a run of exactly their rows.
    private void DressGroup(in SdfMeshPathBake.FrameAccess access, SdfFrame frame, SdfMeshBakeGroup group, SdfMesh mesh, ref int matrices, ref int visited, ref int updated) {
        if (!m_groups.TryGetValue(key: group, value: out var state)) { m_groups.Add(key: group, value: state = new()); }
        state.Seen = true;
        var copies = access.CopiesOf(group: group);
        var look = LookOf(access: in access, copies: copies, group: group, mesh: mesh);
        var stride = look.Stride;
        var canonical = frame.TickLocked;
        var relook = (!ReferenceEquals(objA: mesh, objB: state.Mesh) || !ReferenceEquals(objA: look.Floor, objB: state.Floor) || (state.Tier != look.Tier) ||
            (state.Material != look.Material) || (state.FloorMaterial != look.FloorMaterial) || !ReferenceEquals(objA: look.Trace, objB: state.Trace) ||
            (state.Stride != stride) || ((copies is null) != ((state.Placed.Count == 1) && (state.Placed[0] < 0))));
        var fresh = (state.Placed.Count == 0);
        var membership = (!fresh && !relook && (m_layout != access.CopyLayoutRevision) && !SamePlacements(copies: copies, state: state, canonical: canonical));

        if (!fresh && !relook && !membership) { return; }
        // The rows the placements held, at the stride they were bound at.
        var held = (state.Placed.Count * state.Stride);
        var whole = (fresh || relook || canonical);

        m_dirtyPlacements.Clear();
        if (whole) {
            Place(copies: copies, state: state);
        } else {
            Reseat(copies: copies, state: state);
        }
        var rows = (state.Placed.Count * stride);
        var old = state.Run;
        var relay = (canonical
            ? (old.Count != rows)
            : ((rows > old.Count) || ((old.Count > (3 * rows)) && (old.Count > stride))));

        state.Mesh = mesh;
        state.Floor = look.Floor;
        state.Tier = look.Tier;
        state.Trace = look.Trace;
        state.Material = look.Material;
        state.FloorMaterial = look.FloorMaterial;
        state.Stride = stride;
        if (relay) {
            state.Run = m_writer.Allocate(count: (canonical ? rows : (rows + ((rows / (2 * stride)) * stride))));
            RemoveBindings(run: old);
        } else if (whole) {
            RemoveBindings(run: old);
        }
        if (relay || whole) {
            for (var placement = 0; (placement < state.Placed.Count); placement++) { BindPlacement(copy: state.Placed[placement], frame: frame, look: in look, matrices: ref matrices, placement: placement, run: state.Run, updated: ref updated, visited: ref visited); }
            // Rows past the placements, of a run laid again in place, held placements that have since left (or a longer
            // stride).
            for (var offset = rows; (!relay && (offset < held) && (offset < state.Run.Count)); offset++) { m_writer.Vacate(offset: offset, run: state.Run); }
        } else {
            foreach (var placement in m_dirtyPlacements) {
                if (placement >= state.Placed.Count) { continue; }
                RemoveBindings(run: state.Run, first: (placement * stride), count: stride);
                BindPlacement(copy: state.Placed[placement], frame: frame, look: in look, matrices: ref matrices, placement: placement, run: state.Run, updated: ref updated, visited: ref visited);
            }
            // The placements past the last that left: their rows draw nothing until a copy joins there.
            for (var offset = rows; (offset < held); offset++) {
                RemoveBindings(run: state.Run, first: offset, count: 1);
                m_writer.Vacate(offset: offset, run: state.Run);
            }
            // The placements stand in the order their moves left, not the copies' order a rebuild gives.
            m_writer.Reorder();
        }
        if (old != state.Run) { m_writer.Free(run: old); }
    }
    // Whether the group's placements hold exactly the copies: as a set, or, for the canonical layout, in their order.
    private bool SamePlacements(IReadOnlyList<int>? copies, OwnerState state, bool canonical) {
        if (copies is null) { return ((state.Placed.Count == 1) && (state.Placed[0] < 0)); }
        if (copies.Count != state.Placed.Count) { return false; }
        for (var index = 0; (index < copies.Count); index++) {
            if (canonical ? (state.Placed[index] != copies[index]) : !state.PlacementOf.ContainsKey(key: copies[index])) { return false; }
        }
        return true;
    }
    // Lays the placements out in the copies' order (or the group once), every one to be bound.
    private static void Place(IReadOnlyList<int>? copies, OwnerState state) {
        state.Placed.Clear();
        state.PlacementOf.Clear();
        if (copies is null) {
            state.Placed.Add(item: -1);
            return;
        }
        for (var index = 0; (index < copies.Count); index++) {
            state.Placed.Add(item: copies[index]);
            state.PlacementOf[copies[index]] = index;
        }
    }
    // Moves the placements to the copies: each copy that joined takes the placement of a copy that left, the lowest first,
    // so a copy that only moved to another position (a streamed copy taking a vacated one) rebinds its one placement;
    // the copies that left past those give their placements to the last placement, from the last, and the copies that
    // joined past those take the placement past the last. The placements whose copy changed are marked to bind
    // (m_dirtyPlacements).
    private void Reseat(IReadOnlyList<int>? copies, OwnerState state) {
        var wanted = m_wantedCopies;
        var leaving = m_leavingPlacements;

        wanted.Clear();
        leaving.Clear();
        if (copies is not null) { for (var index = 0; (index < copies.Count); index++) { _ = wanted.Add(item: copies[index]); } }
        for (var placement = 0; (placement < state.Placed.Count); placement++) {
            if (!wanted.Contains(item: state.Placed[placement])) { leaving.Add(item: placement); }
        }
        var paired = 0;

        if (copies is not null) {
            for (var index = 0; (index < copies.Count); index++) {
                var copy = copies[index];

                if (state.PlacementOf.ContainsKey(key: copy)) { continue; }
                if (paired < leaving.Count) {
                    var placement = leaving[paired++];

                    _ = state.PlacementOf.Remove(key: state.Placed[placement]);
                    state.Placed[placement] = copy;
                    state.PlacementOf[copy] = placement;
                    _ = m_dirtyPlacements.Add(item: placement);
                    continue;
                }
                state.PlacementOf[copy] = state.Placed.Count;
                _ = m_dirtyPlacements.Add(item: state.Placed.Count);
                state.Placed.Add(item: copy);
            }
        }
        // Copies joined past the leavers only once every leaver was paired, so the last placement each unpaired leaver
        // takes is never another unpaired one: those above it have gone already.
        for (var at = (leaving.Count - 1); (at >= paired); at--) {
            var placement = leaving[at];
            var last = (state.Placed.Count - 1);

            _ = state.PlacementOf.Remove(key: state.Placed[placement]);
            if (placement != last) {
                var moved = state.Placed[last];

                state.Placed[placement] = moved;
                state.PlacementOf[moved] = placement;
                _ = m_dirtyPlacements.Add(item: placement);
            }
            state.Placed.RemoveAt(index: last);
        }
    }
    // Binds one placement's rows in its group's run (OwnerState.Placed's layout).
    private void BindPlacement(in GroupLook look, SdfFrame frame, SdfMeshRows.Run run, int placement, int copy, ref int matrices, ref int visited, ref int updated) {
        PlacementBindings(copy: copy, into: m_groupBindings, look: in look, placement: placement, pooled: true, run: run);
        foreach (var (offset, binding) in m_groupBindings) {
            Bind(binding: binding, frame: frame, matrices: ref matrices, offset: offset, run: run);
            visited++; updated++;
        }
        m_groupBindings.Clear();
    }
    // What every placement of a group draws: its mesh and the floor kept beside it (SdfMeshPathBake.FrameAccess.FloorOf),
    // their tiers, materials and trace, and the band both share.
    private readonly record struct GroupLook(SdfMeshBakeGroup Group, SdfMesh Mesh, SdfMesh? Floor, int Tier, int FloorTier, SdfMesh? Trace,
        int Material, int FloorMaterial, SdfMeshBand Band, bool Chunked) {
        public int Stride => (Mesh.PieceCount + (Floor?.PieceCount ?? 0));
    }
    // Where the group keeps a floor, every row of a placement takes one band (SdfMeshBand): the sphere about the box holding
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
    // One placement's rows and the bindings they hold: the mesh's pieces, as the fine tier naming the placement's floor rows
    // where the group keeps a floor, then the floor's pieces. Appends to into; a dress draws its bindings from the kept ones
    // (pooled, Binding), the row checks' rebuild makes its own.
    private void PlacementBindings(in GroupLook look, int placement, int copy, SdfMeshRows.Run run, List<(int Offset, DrawBinding Binding)> into, bool pooled) {
        var mesh = look.Mesh;
        var floor = look.Floor;
        var pieces = mesh.PieceCount;
        var floorPieces = (floor?.PieceCount ?? 0);
        var first = (placement * look.Stride);
        var group = look.Group;

        for (var piece = 0; (piece < pieces); piece++) {
            var fine = ((floor is null) ? look.Band : (look.Band with { FloorRow = ((run.Start + first) + pieces), FloorRows = floorPieces, Role = SdfMeshBandRole.Fine }));

            into.Add(item: ((first + piece), Make(band: fine, chunked: look.Chunked, copyIndex: copy, material: look.Material, mesh: mesh.Piece(index: piece), piece: piece, tier: look.Tier, trace: look.Trace)));
        }
        for (var piece = 0; (piece < floorPieces); piece++) {
            into.Add(item: (((first + pieces) + piece), Make(band: (look.Band with { Role = SdfMeshBandRole.Floor }), chunked: (look.Chunked && (floor!.Chunks.Count > 0)), copyIndex: copy,
                material: look.FloorMaterial, mesh: floor!.Piece(index: piece), piece: piece, tier: look.FloorTier, trace: null)));
        }

        DrawBinding Make(SdfMesh mesh, int copyIndex, bool chunked, int tier, SdfMesh? trace, int piece, SdfMeshBand band, int material) => (pooled
            ? Binding(band: band, chunked: chunked, copyIndex: copyIndex, group: group, material: material, mesh: mesh, piece: piece, tier: tier, trace: trace)
            : new DrawBinding(band: band, chunked: chunked, copyIndex: copyIndex, group: group, material: material, mesh: mesh, piece: piece, tier: tier, trace: trace));
    }

    // The bindings a group dress binds, the placements a reseat moved, and the copies a group's placements are moved to,
    // kept across dresses so a dress allocates none.
    private readonly List<(int Offset, DrawBinding Binding)> m_groupBindings = [];
    private readonly HashSet<int> m_dirtyPlacements = [];
    private readonly HashSet<int> m_wantedCopies = [];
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
    private bool CountsChange(SdfFrame frame, SdfMeshPathBake.FrameAccess access) {
        if (m_host.Count != frame.MeshDraws.Count) { return true; }
        var finished = 0;

        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            finished++;
            // A tick-locked frame's runs hold exactly their placements' rows (DressGroup's canonical layout).
            var floor = access.FloorOf(group: group);
            var rows = ((mesh.PieceCount + (floor?.PieceCount ?? 0)) * (access.CopiesOf(group: group)?.Count ?? 1));

            if (!m_groups.TryGetValue(key: group, value: out var state) || (state.Run.Count != rows)) { return true; }
        }
        if (finished != m_groups.Count) { return true; }
        var own = 0;

        for (var i = 0; (i < frame.MeshInstances.Count); i++) { if (frame.MeshInstances[i].Mesh is not null) { own++; if (!m_own.ContainsKey(key: i)) { return true; } } }
        return (own != m_own.Count);
    }
    private void StartOver() {
        m_writer.StartOver();
        m_groups.Clear(); m_own.Clear(); m_bindingsByOwner.Clear();
        foreach (var binding in m_bindings) { if (binding is not null) { m_releasedBindings.Push(item: binding.Release()); } }
        Array.Clear(array: m_bindings);
        m_host = default; m_program = null; m_layout = -1; m_layoutWhole = -1; m_product = -1; m_slotEnd = 0;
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

    private DrawBinding Binding(SdfMesh mesh, SdfMeshBakeGroup? group, int copyIndex, bool chunked = false, int tier = -1, SdfMesh? trace = null, int piece = 0, SdfMeshBand band = default, int material = 0) =>
        (m_releasedBindings.TryPop(result: out var released)
            ? released.Reset(band: band, chunked: chunked, copyIndex: copyIndex, group: group, material: material, mesh: mesh, piece: piece, tier: tier, trace: trace)
            : new DrawBinding(band: band, chunked: chunked, copyIndex: copyIndex, group: group, material: material, mesh: mesh, piece: piece, tier: tier, trace: trace));
    private void Bind(SdfMeshRows.Run run, int offset, DrawBinding binding, SdfFrame frame, ref int matrices) {
        var row = (run.Start + offset);

        ArrayCapacity.EnsureLength(array: ref m_bindings, required: (row + 1));
        m_bindings[row] = binding;
        binding.Run = run;
        IndexBinding(binding: binding, row: row);
        _ = binding.Repose(frame: frame, matrices: ref matrices);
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
    private void CheckDress(SdfFrame frame, SdfMeshPathBake.FrameAccess access) {
        var expected = new List<SdfMeshDraw>(collection: frame.MeshDraws);
        var rebuilt = new List<(int Offset, DrawBinding Binding)>();
        var matrices = 0;

        for (var g = 0; (g < access.GroupCount); g++) {
            var group = access.GroupAt(index: g);

            if (access.MeshOf(group: group) is not { } mesh) { continue; }
            var copies = access.CopiesOf(group: group);
            var look = LookOf(access: in access, copies: copies, group: group, mesh: mesh);

            // A band's floor rows are named by where the group's placement stands, which the rebuild takes from the
            // placements the group holds, each checked against the copies the bake names.
            if (m_groups.TryGetValue(key: group, value: out var state) && SamePlacements(canonical: false, copies: copies, state: state)) {
                for (var placement = 0; (placement < state.Placed.Count); placement++) {
                    PlacementBindings(copy: state.Placed[placement], into: rebuilt, look: in look, placement: placement, pooled: false, run: state.Run);
                }
            } else {
                for (var placement = 0; (placement < (copies?.Count ?? 1)); placement++) {
                    PlacementBindings(copy: ((copies is null) ? -1 : copies[placement]), into: rebuilt, look: in look, placement: placement, pooled: false, run: default);
                }
            }
            foreach (var (_, binding) in rebuilt) {
                _ = binding.Repose(frame: frame, matrices: ref matrices);
                expected.Add(item: binding.Draw);
            }
            rebuilt.Clear();
        }
        for (var i = 0; (i < frame.MeshInstances.Count); i++) {
            if (frame.MeshInstances[i].Mesh is not { } mesh) { continue; }
            for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                var binding = new DrawBinding(mesh: mesh.Piece(index: piece), group: null, copyIndex: i, piece: piece);

                _ = binding.Repose(frame: frame, matrices: ref matrices);
                expected.Add(item: binding.Draw);
            }
        }
        SdfSlotClip.Apply(expected, frame.SlotClips);
        // The rebuilt draws by their mesh's identity and their object key, which two draws staging the same content share
        // (SdfMeshDraw.SameStagedContent compares the mesh by reference), so each live row is matched within its bucket and
        // the comparison costs the rows once rather than once for every pair.
        var buckets = new Dictionary<(int Mesh, uint ObjectKey), List<int>>();
        var unmatched = expected.Count;

        for (var at = 0; (at < expected.Count); at++) {
            var key = (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: expected[at].Mesh), expected[at].ObjectKey);

            if (!buckets.TryGetValue(key: key, value: out var bucket)) { buckets.Add(key: key, value: bucket = []); }
            bucket.Add(item: at);
        }
        foreach (var (row, draw) in m_rows.Live()) {
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Dress);
            var found = -1;

            if (buckets.TryGetValue(key: (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: draw.Mesh), draw.ObjectKey), value: out var bucket)) {
                for (var at = 0; ((found < 0) && (at < bucket.Count)); at++) { if (expected[bucket[at]].SameStagedContent(other: in draw)) { found = at; } }
            }
            if (found < 0) { SdfRowChecks.DressFailure(message: $"unexpected row {row}, owner {m_rows.OwnerOf(row: row)}"); continue; }
            bucket![found] = bucket[^1];
            bucket.RemoveAt(index: (bucket.Count - 1));
            unmatched--;
        }
        if (unmatched != 0) { SdfRowChecks.DressFailure(message: $"missing {unmatched} rebuilt rows"); }
    }

    /// <summary>Releases the row table's mesh claims.</summary>
    public void Dispose() { if (m_disposed) { return; } m_disposed = true; StartOver(); m_releasedBindings.Clear(); }

    // A row's draw: one piece of a group's mesh, or a copy's own mesh, the tier the group's drawn mesh was baked at, and
    // the mesh the irradiance volume traces in the placement's place with the piece the row draws. A moving group's and a
    // moving copy's draws are placed by their slots (SdfMeshDraw.PlacedBySlot): the draw keeps their scale, so the slot
    // moving leaves it standing.
    // A row is rebound whenever its group's mesh, tier, trace or copies move, which a retier does to many rows a frame,
    // so a binding a dress lets go of (Release) is kept and bound again (Reset) rather than allocated anew. Reset writes
    // every field, so a reused binding answers exactly as a new one would.
    private sealed class DrawBinding {
        private SdfMesh m_mesh = null!;
        private SdfMeshBakeGroup? m_group;
        private int m_copyIndex;
        private bool m_chunked;
        private int m_tier;
        private SdfMesh? m_trace;
        private int m_piece;
        // The detail band the row's draw stands in (SdfMeshBand).
        private SdfMeshBand m_band;
        // The material word a group's row carries: the offset that takes its mesh's triangle ids onto the group's own
        // (SdfMeshPathBake.FrameAccess.MaterialOf), read under the gate when the row is bound.
        private int m_material;

        public DrawBinding(SdfMesh mesh, SdfMeshBakeGroup? group, int copyIndex, bool chunked = false, int tier = -1, SdfMesh? trace = null, int piece = 0, SdfMeshBand band = default, int material = 0) =>
            Reset(band: band, chunked: chunked, copyIndex: copyIndex, group: group, material: material, mesh: mesh, piece: piece, tier: tier, trace: trace);

        // Makes this binding the one the constructor would make of the same arguments.
        public DrawBinding Reset(SdfMesh mesh, SdfMeshBakeGroup? group, int copyIndex, bool chunked = false, int tier = -1, SdfMesh? trace = null, int piece = 0, SdfMeshBand band = default, int material = 0) {
            (m_mesh, m_group, m_copyIndex, m_chunked, m_tier, m_trace, m_piece, m_band, m_material) = (mesh, group, copyIndex, chunked, tier, trace, piece, band, material);
            (m_motionSource, m_motionIdentity, m_copy, m_copyRevision, m_pickIdentity, m_draw, m_posed, m_scale, Run) = (null, null, null, 0L, null, default, false, 1f, default);
            (m_baseMaterialOrder, m_materialOffset, m_shiftedMaterialOrder) = (null, 0, null);
            return this;
        }
        // Lets go of every mesh, group and copy the binding names, so a kept binding holds nothing alive.
        public DrawBinding Release() {
            (m_mesh, m_group, m_trace, m_band) = (null!, null, null, default);
            (m_motionSource, m_motionIdentity, m_copy, m_pickIdentity, m_draw) = (null, null, null, null, default);
            (m_baseMaterialOrder, m_materialOffset, m_shiftedMaterialOrder) = (null, 0, null);
            return this;
        }

        private object? m_motionSource;
        private object? m_motionIdentity;
        private SdfMeshInstance? m_copy;
        private long m_copyRevision;
        private SdfMeshCopySurface? m_pickIdentity;
        private SdfMeshDraw m_draw;
        private bool m_posed;
        private float m_scale = 1f;
        private int[]? m_baseMaterialOrder;
        private int m_materialOffset;
        private int[]? m_shiftedMaterialOrder;

        public SdfMeshRows.Run Run;

        public int CopyIndex => m_copyIndex;
        public int FirstInstance => (m_group?.FirstInstance ?? -1);
        public int? Slot => ((m_group is { Dynamic: true }) ? m_group.Slot : null);
        // The draw the row holds as last posed (Repose); read in place, since an unchanged draw is never copied out.
        public ref readonly SdfMeshDraw Draw => ref m_draw;

        // Poses the row's draw for the frame, answering whether it differs from the draw last posed. A copy's draw changes
        // only with the copy's revision, which a moving copy's pose leaves standing (SdfMeshInstance.Revision), and a
        // moving group's only with its slot's scale.
        public bool Repose(SdfFrame frame, ref int matrices) {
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

                if (!Equals(objA: m_motionSource, objB: source)) {
                    m_motionSource = source;
                    m_motionIdentity = ((source, (((object?)m_group?.Selector) ?? "mesh")));
                }
                matrices++;
                int[]? materialIndices;

                if ((offset == 0) || (baseOrder is null)) {
                    m_shiftedMaterialOrder = null;
                    materialIndices = baseOrder;
                } else {
                    if (!ReferenceEquals(objA: m_baseMaterialOrder, objB: baseOrder) || (m_materialOffset != offset) || (m_shiftedMaterialOrder is null) || (m_shiftedMaterialOrder.Length != baseOrder.Length)) {
                        var shifted = (((m_shiftedMaterialOrder is not null) && (m_shiftedMaterialOrder.Length == baseOrder.Length))
                            ? m_shiftedMaterialOrder
                            : new int[baseOrder.Length]);

                        for (var i = 0; (i < baseOrder.Length); i++) {
                            shifted[i] = (baseOrder[i] + offset);
                        }

                        m_shiftedMaterialOrder = shifted;
                    }

                    materialIndices = m_shiftedMaterialOrder;
                }

                m_baseMaterialOrder = baseOrder;
                m_materialOffset = offset;
                m_draw = new SdfMeshDraw(identity: m_pickIdentity, material: (((m_group is null) ? copy.Material : m_material) + offset),
                    mesh: m_mesh, objectToWorld: copy.Matrix) {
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
                    Piece = m_piece,
                    Tier = ((m_group is null) ? -1 : m_tier),
                    Trace = m_trace,
                    Band = m_band,
                    UsesRootMaterialFrame = copy.UsesRootMaterialFrame,
                    Bend = copy.TemplateRange?.Bend ?? default,
                    Thin = copy.Thin,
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

            m_draw = new SdfMeshDraw(identity: (m_chunked ? m_mesh : m_group), material: m_material, mesh: m_mesh,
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
                Piece = m_piece,
                Tier = m_tier,
                Trace = m_trace,
                Band = m_band,
            };
            return true;
        }

    }

}
