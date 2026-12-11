using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// GPU-only history: before overwriting this frame's tables, copy the rows changed in the preceding consumed frame.
// One settle copy after motion stops is owed; later still frames copy nothing, and a still upload of a frame held under
// the motion view owes it on until the hold ends (HoldsFrame). A row with no previous pose of its own
// is seeded from this frame's after the ordinary copies, so it reads as still: every row on the first upload and after
// a program geometry change or a frame owing every row, a range whose owner changed (SdfMovedTransforms.Reseat), and a mesh
// draw whose observed surface incarnation at its index changed (SdfMeshHistory.Observe). The previous mesh table holds
// only each draw's pose words (SdfMeshRecord.PoseWords): a draw riding its frame slot keeps its scale there and takes its
// previous pose from its slot's previous row, so a cut of its pose history (SdfMeshObservation.PoseCut) reseats that
// row (ReseatRiddenSlot). The shared region-copy kernel gathers changed rows from the mesh region in one dispatch, so
// GpuRegion's CPU-shadow contract holds and only copy requests, never a second matrix, cross the host bus.
public sealed partial class SdfWorldTables {
    private const int MeshPoseBytes = (SdfMeshRecord.PoseWords * sizeof(float));
    // The stages a view's passes read the tables in: what a writer of a table the World set binds hands it to.
    internal const GpuStage TableReaders = GpuStage.ComputeShader | GpuStage.VertexShader | GpuStage.FragmentShader;

    private readonly GpuFittedBuffer m_previousDynamicTransforms;
    private readonly GpuFittedBuffer m_previousMeshTransforms;
    // The still words (SdfMeshStill): what the records and the previous tables say of every staged draw's motion, which the
    // still kernel writes once an upload has copied and seeded the previous tables (RecordStill), so a reader compares
    // nothing itself.
    private readonly GpuFittedBuffer m_meshDrawStill;
    // The still kernel's set of each ring slot, allocated at its first use, and what each binds.
    private readonly nint[] m_stillKernelSets = new nint[FrameRingSize];
    private readonly IGpuBuffer?[][] m_stillKernelBound = [.. Enumerable.Range(start: 0, count: FrameRingSize).Select(selector: static _ => new IGpuBuffer?[MeshSetBuffers])];
    // What the still words were last written from: their buffer, the records' revision and the staged draws.
    private IGpuBuffer? m_stillBuffer;
    private long m_stillMeshRevision = -1L;
    private uint m_stillDrawCount;
    // Whether the open upload changes what the still words compare: the records, a pose or the draw count (PosesMoved), the
    // previous tables, which take the preceding frame's changed rows unless the upload keeps the motion history
    // (KeepsMotion), or the words' own buffer. Read ahead of the upload's previous tables, whose copies it counts.
    private bool StillOwed(bool keepsMotion) => (
        !ReferenceEquals(objA: m_meshDrawStill.Buffer, objB: m_stillBuffer) || (m_meshRevision != m_stillMeshRevision) || (m_meshDrawCount != m_stillDrawCount) ||
        (!keepsMotion && (PosesMoved || (m_previousTransformCopies.Count > 0) || (m_previousMeshCopies.Count > 0)))
    );

    // Separate requests for the pre-upload advance and post-upload seeds, per retired upload slot.
    private readonly GpuBufferStridedCopy m_meshHistoryCopies;

    private readonly GpuUploadRuns m_changedTransforms = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_previousTransformCopies = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_reseatedTransforms = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_changedMeshMatrices = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_previousMeshCopies = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_seededMeshDraws = new(capacity: GpuRegion.MaxCopyRuns);
    // Whether the next upload seeds a whole previous table from the current one.
    private bool m_seedDynamicHistory = true;
    private bool m_seedMeshHistory = true;

    private uint m_previousMeshDrawCount;

    // One observation door supplies both matrix seed decisions and the GPU history generation.
    private readonly SdfMeshHistory m_meshHistory = new();
    // Mesh history consumes the transform journal independently of the dynamic-table and draw-journal cursors.
    // A successful stage commits this endpoint, while GPU seed runs remain pending until Upload consumes them.
    private readonly GpuRowCursor m_meshTransformCursor = new();
    private readonly GpuUploadRuns m_meshTransformChanges = new(capacity: GpuRegion.MaxCopyRuns);

    private int m_meshCutTransformCount;
    // The slots a program geometry change cut whose draws the next committed mesh staging has yet to cut (UploadProgram).
    private readonly GpuUploadRuns m_programSlotCuts = new(capacity: GpuRegion.MaxCopyRuns);
    private bool m_meshTransformCutsAll;

    private readonly GpuUploadRuns m_meshTransformReseats = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_reseatedDraws = new(capacity: GpuRegion.MaxCopyRuns);

    private void PrepareMeshTransformCuts(SdfFrame frame) {
        m_meshTransformReseats.Clear();
        m_reseatedDraws.Clear();
        m_namedRowCuts.Clear();
        m_meshCutTransformCount = frame.DynamicTransforms.Count;
        var moved = frame.MovedTransforms;

        m_meshTransformCutsAll = m_meshTransformCursor.Collect(moved?.Changes, frame.MovedTransformsSerial,
            frame.DynamicTransforms, m_meshCutTransformCount, 0, m_meshTransformChanges, m_meshTransformReseats);
        // A program geometry change cuts the slots the program reads (UploadProgram), never the copies' roots past them.
        if (!m_meshTransformCutsAll) { m_meshTransformReseats.Append(source: m_programSlotCuts, limit: m_meshCutTransformCount); }

        if (m_meshTransformCutsAll) { SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.ReseatFallbacks); }
        if (!m_meshTransformCutsAll && (m_meshTransformReseats.Count == 0)) { return; }

        // A roster walk is needed only on a cut, never for ordinary continuous movement. These indices are used only
        // with the producer roster, whose row indices are also the staged indices.
        var draws = frame.DrawRows;

        SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.ReseatDrawsScanned, draws.Count);
        for (var index = 0; (index < draws.Count); index++) {
            var draw = draws[index];

            if (MeshTransformWasReseated(draw: in draw)) { m_reseatedDraws.Add(length: 1, start: index); }
        }
    }
    private void CommitMeshTransformCuts(SdfFrame frame) {
        m_meshTransformCursor.Commit();
        m_programSlotCuts.Clear();
    }
    private bool MeshTransformWasReseated(in SdfMeshDraw draw) {
        if (!m_meshTransformCutsAll && (m_meshTransformReseats.Count == 0)) { return false; }
        // FrameSlot -1 is a sentinel, not a base from which a positive member offset can make a valid dependency.
        if ((draw.FrameSlot is not { } root) || (root < 0) || (root >= m_meshCutTransformCount)) { return false; }
        SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.ReseatDependenciesChecked);
        // Every member also uses the root matrix's scale, so the root is a dependency even for fully skinned meshes.
        if (m_meshTransformCutsAll || m_meshTransformReseats.Contains(value: root)) { return true; }
        if (draw.Mesh.VertexMembers.IsEmpty) { return false; }

        var members = draw.Mesh.Members.Span;

        for (var index = 0; (index < members.Length); index++) {
            var slot = (((long)root) + members[index].SlotOffset);

            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.ReseatDependenciesChecked);
            if ((slot < 0) || (slot >= m_meshCutTransformCount) || !m_meshTransformReseats.Contains(value: ((int)slot))) { continue; }
            // Members may contain unused entries. Only a member named by a vertex can affect this draw's history.
            SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.ReseatMemberBytesChecked, draw.Mesh.VertexMembers.Length);
            if (draw.Mesh.VertexMembers.Span.Contains(value: ((byte)index))) { return true; }
            foreach (var influence in draw.Mesh.Influences.Span) { if ((influence.Share > 0) && (influence.Second == index)) { return true; } }
        }
        return false;
    }

    /// <summary>Gets the revision of the poses the current dynamic-transform and mesh-matrix tables hold as of the latest
    /// upload, for the whole residency. It moves on every upload that changes a pose or seeds a previous row, and never
    /// otherwise. A view's history follows its own scope's poses instead (<see cref="SdfMotionScope.Poses"/>), which
    /// move only for the draws the view can show.</summary>
    public long PoseRevision { get; private set; }
    /// <summary>Gets the revision of the poses the previous tables were advanced from as of the latest upload: the
    /// <see cref="PoseRevision"/> before that upload.</summary>
    public long PreviousPoseRevision { get; private set; }
    /// <summary>Gets or sets whether the frame the tables hold is held for a capture (<see cref="SdfWorldResidency.HoldsFrame"/>),
    /// which the residency sets before each upload. While it is held and the <c>motion</c> debug view is shown, an upload
    /// that moves no pose leaves the previous tables, both pose revisions and every scope's poses
    /// (<see cref="SdfMotionScope.Poses"/>) as they stand, so every render of the held
    /// frame reads the motion it was presented with rather than settling to still. A pose that moves still advances them.
    /// Any other view settles as usual: a temporal view's history accumulates over the held frame's renders, whose poses
    /// do not move between them.</summary>
    public bool HoldsFrame { get; set; }

    // Whether the latest pack owes a pose: a row it changed or seeds, or a mesh draw it moved, seeds or adds or drops.
    private bool PosesMoved => (
        m_seedDynamicHistory ||
        m_seedMeshHistory ||
        (m_changedTransforms.Count > 0) ||
        (m_reseatedTransforms.Count > 0) ||
        (m_changedMeshMatrices.Count > 0) ||
        (m_seededMeshDraws.Count > 0) ||
        (m_meshDrawCount != m_previousMeshDrawCount)
    );
    // Whether this upload keeps the motion history as it stands (HoldsFrame).
    private bool KeepsMotion => (HoldsFrame && (DebugMode == DebugViewModes.Motion) && !PosesMoved);

    private void RecordPreviousTables(nint commandBuffer, int previousSlot) {
        if (!m_seedDynamicHistory && (m_previousTransformCopies.Count > 0)) {
            CopyTransformHistory(commandBuffer: commandBuffer, copies: m_previousTransformCopies, slot: previousSlot);
        }
        if (!m_seedMeshHistory && (m_previousMeshCopies.Count > 0)) {
            CopyMeshHistory(commandBuffer: commandBuffer, slot: previousSlot, copies: m_previousMeshCopies,
                limit: Math.Min(val1: m_previousMeshDrawCount, val2: m_meshDrawCount), recording: 0);
        }
    }
    private void CompletePreviousTables(nint commandBuffer) {
        var moved = PosesMoved;

        PreviousPoseRevision = PoseRevision;
        if (moved) {
            PoseRevision++;
        }
        UploadedMotion();

        var seedTransforms = m_seedDynamicHistory;

        if (seedTransforms) {
            m_reseatedTransforms.Clear();
            m_reseatedTransforms.Add(length: ((int)(m_previousDynamicTransforms.Buffer!.SizeBytes / DynamicTransformByteLength)), start: 0);
        }
        if (m_reseatedTransforms.Count > 0) {
            CopyTransformHistory(commandBuffer: commandBuffer, copies: m_reseatedTransforms, slot: m_currentSlot);
        }
        m_reseatedTransforms.Clear();
        m_previousTransformCopies.Clear();
        if (!seedTransforms) {
            m_previousTransformCopies.Append(source: m_changedTransforms);
        }
        m_changedTransforms.Clear();
        m_seedDynamicHistory = false;

        var seedMesh = m_seedMeshHistory;

        if (seedMesh) {
            m_seededMeshDraws.Clear();
            m_seededMeshDraws.Add(length: ((int)m_meshDrawCount), start: 0);
        }
        CopyMeshHistory(commandBuffer: commandBuffer, copies: m_seededMeshDraws, limit: m_meshDrawCount, recording: 1, slot: m_currentSlot);
        m_seededMeshDraws.Clear();
        m_previousMeshCopies.Clear();
        if (!seedMesh) {
            m_previousMeshCopies.Append(source: m_changedMeshMatrices);
        }
        m_changedMeshMatrices.Clear();
        m_seedMeshHistory = false;
        m_previousMeshDrawCount = m_meshDrawCount;
    }
    private void CopyTransformHistory(nint commandBuffer, GpuUploadRuns copies, int slot) {
        var source = m_dynamicTransformRegion.Buffer(slot: slot);
        var rows = ((int)(m_previousDynamicTransforms.Buffer!.SizeBytes / DynamicTransformByteLength));

        BeginHistoryCopy(commandBuffer: commandBuffer, destination: m_previousDynamicTransforms.Buffer!, source: source);
        for (var run = 0; (run < copies.Count); run++) {
            var start = copies.Start(index: run);
            var end = Math.Min(val1: (start + copies.Length(index: run)), val2: rows);

            if (end > start) {
                var offset = (((ulong)start) * DynamicTransformByteLength);

                CopyHistoryRange(bytes: (((ulong)(end - start)) * DynamicTransformByteLength), commandBuffer: commandBuffer, destination: m_previousDynamicTransforms.Buffer!,
                    destinationOffset: offset, source: source, sourceOffset: offset);
            }
        }
        FinishHistoryCopy(commandBuffer: commandBuffer, destination: m_previousDynamicTransforms.Buffer!, source: source);
    }
    private void CopyMeshHistory(nint commandBuffer, int slot, GpuUploadRuns copies, uint limit, int recording) {
        if ((copies.Count == 0) || (limit == 0)) {
            return;
        }
        var source = m_meshRegion.Buffer(slot: slot);

        m_gpu.Recorder.BeginDebugGroup(commandBufferHandle: commandBuffer, label: ((recording == 0) ? "mesh history advance" : "mesh history seed"));
        BeginHistoryCopy(commandBuffer: commandBuffer, compute: true, destination: m_previousMeshTransforms.Buffer!, source: source);
        var work = m_meshHistoryCopies.Record(commandBuffer: commandBuffer, slot: m_currentSlot, recording: recording,
            source: source, destination: m_previousMeshTransforms.Buffer!, rows: copies, rowLimit: limit,
            rowWords: SdfMeshRecord.PoseWords, sourceStrideWords: SdfMeshRecord.DrawWords, destinationStrideWords: SdfMeshRecord.PoseWords);

        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.HistoryRowsCopied, amount: work.Rows);
        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.HistoryBytesCopied, amount: (((long)work.Words) * sizeof(uint)));
        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.HistoryRequestBytes, amount: work.RequestBytes);
        if (work.Words > 0) { SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.HistoryDispatches); }
        FinishHistoryCopy(commandBuffer: commandBuffer, compute: true, destination: m_previousMeshTransforms.Buffer!, source: source);
        m_gpu.Recorder.EndDebugGroup(commandBufferHandle: commandBuffer);
    }
    private void CopyHistoryRange(nint commandBuffer, IGpuBuffer source, IGpuBuffer destination, ulong sourceOffset, ulong destinationOffset, ulong bytes) =>
        m_gpu.Recorder.CopyBuffer(commandBufferHandle: commandBuffer, sourceBufferHandle: source.BufferHandle,
            destinationBufferHandle: destination.BufferHandle, sizeBytes: bytes, sourceOffsetBytes: sourceOffset, destinationOffsetBytes: destinationOffset);
    private void BeginHistoryCopy(nint commandBuffer, IGpuBuffer source, IGpuBuffer destination, bool compute = false) {
        // An unread routed world can copy history again without an intervening shader reader. Order earlier copies
        // as well as readers and region-upload shader writes. The buffer transitions below declare no prior access:
        // the global barrier is what orders it.
        m_gpu.Recorder.MemoryBarrier(commandBufferHandle: commandBuffer,
            destinationAccessMask: (compute ? GpuAccess.ShaderRead | GpuAccess.ShaderWrite : GpuAccess.TransferRead | GpuAccess.CopyWrite),
            destinationStageMask: (compute ? GpuStage.ComputeShader : GpuStage.Transfer),
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite | GpuAccess.CopyWrite, sourceStageMask: TableReaders | GpuStage.Transfer);
        m_gpu.Recorder.TransitionBuffer(bufferHandle: source.BufferHandle, commandBufferHandle: commandBuffer,
            sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
            destinationAccessMask: (compute ? GpuAccess.ShaderRead : GpuAccess.TransferRead), destinationStageMask: (compute ? GpuStage.ComputeShader : GpuStage.Transfer));
        m_gpu.Recorder.TransitionBuffer(bufferHandle: destination.BufferHandle, commandBufferHandle: commandBuffer,
            sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
            destinationAccessMask: (compute ? GpuAccess.ShaderWrite : GpuAccess.CopyWrite), destinationStageMask: (compute ? GpuStage.ComputeShader : GpuStage.Transfer));
    }
    private void FinishHistoryCopy(nint commandBuffer, IGpuBuffer source, IGpuBuffer destination, bool compute = false) {
        m_gpu.Recorder.TransitionBuffer(bufferHandle: source.BufferHandle, commandBufferHandle: commandBuffer,
            sourceAccessMask: (compute ? GpuAccess.ShaderRead : GpuAccess.TransferRead), sourceStageMask: (compute ? GpuStage.ComputeShader : GpuStage.Transfer),
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: TableReaders);
        m_gpu.Recorder.TransitionBuffer(bufferHandle: destination.BufferHandle, commandBufferHandle: commandBuffer,
            sourceAccessMask: (compute ? GpuAccess.ShaderWrite : GpuAccess.CopyWrite), sourceStageMask: (compute ? GpuStage.ComputeShader : GpuStage.Transfer),
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
    }
    // Observes and packs one record through the same door for full and incremental staging. A posed row (the caller saw
    // the same roster and occupancy, and a draw that differs from the staged one in its matrix alone) whose record
    // stood live, whose mesh still stands at the same placement and whose transforms were not reseated takes StagePose.
    private ulong StageMeshDraw(int index, in SdfMeshDraw draw, Span<uint> record, ref StagingTally tally, bool posed) {
        var absent = ((draw.Mesh is null) || !MeshStands(mesh: draw.Mesh));
        var wasAbsent = m_absentRows.Contains(item: index);

        posed = (posed && !absent && !wasAbsent && !MeshMoved(mesh: draw.Mesh!) &&
            !MeshTransformWasReseated(draw: in draw));
        if (posed) {
            return StagePose(draw: in draw, index: index, record: record, tally: ref tally);
        }
        Span<uint> before = stackalloc uint[SdfMeshRecord.DrawWords];

        if ((absent || wasAbsent)) { record.CopyTo(destination: before); }
        var observation = default(SdfMeshObservation);
        var packedWords = SdfMeshRecord.DrawWords;
        var changedWords = 0UL;

        if (absent) {
            m_meshHistory.Retire(index: index);
            SdfMeshRegion.WriteAbsent(record: record);
            if (draw.Mesh is not null) { _ = m_absentRows.Add(item: index); } else { _ = m_absentRows.Remove(item: index); }
            if ((draw.Mesh is not null) && m_meshStore.Refuses(mesh: draw.Mesh)) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.RefusedAbsent); }
        } else {
            var reseat = MeshTransformWasReseated(draw: in draw);

            if (reseat) { _ = m_namedRowCuts.Add(item: index); }
            observation = m_meshHistory.Observe(draw: in draw, index: index, reseat: reseat, occupancy: m_currentDrawRows.Occupancy(row: index), table: m_currentDrawRows.Rows);
            if (observation.PoseCut) { ReseatRiddenSlot(draw: in draw); }
            _ = m_absentRows.Remove(item: index);
            if (!wasAbsent) {
                // Both ordinary edits and landing use the store's current placement, never an absent record's zeros.
                _ = m_meshStore.TryPlacement(mesh: draw.Mesh!, placement: out var placement);
                var work = SdfMeshRegion.WriteDrawIncremental(draw: in draw, previous: in m_stagedDraws[index],
                    placement: placement, generation: observation.Generation, record: record);

                packedWords = work.PackedWords;
                changedWords = work.ChangedWords;
                if (work.SelectionComputed) { tally.Selections++; }
            } else {
                _ = m_meshStore.TryPlacement(mesh: draw.Mesh!, placement: out var placed);
                SdfMeshRegion.WriteDraw(draw: in draw, placement: placed, generation: observation.Generation, record: record);
                tally.Selections++;
            }
        }
        if ((absent || wasAbsent)) {
            for (var word = 0; (word < record.Length); word++) { if (record[word] != before[word]) { changedWords |= (1UL << word); } }
        }
        if (!absent && draw.Glass) { _ = m_glassIndices.Add(item: index); } else { _ = m_glassIndices.Remove(item: index); }
        m_glassDrawCount = ((uint)m_glassIndices.Count);
        m_meshRevision++;
        tally.Records++;
        if (wasAbsent && !absent) { tally.Landings++; } else if (!ReferenceEquals(objA: draw.Mesh, objB: m_stagedDraws[index].Mesh)) { tally.HandOvers++; }
        tally.RecordBytes += (packedWords * sizeof(uint));
        if (absent) { return changedWords; }
        if (observation.Seed) {
            m_seededMeshDraws.Add(length: 1, start: index);
            if (wasAbsent) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.ReturnedLive); }
            return changedWords;
        }
        if ((changedWords & ((1UL << SdfMeshRecord.PoseWords) - 1)) != 0) {
            m_changedMeshMatrices.Add(length: 1, start: index);
            tally.Matrices++;
        }
        return changedWords;
    }

    // Seeds the previous row of the slot a draw rides, after this upload, so its previous pose is its current one: the
    // pose history of a draw riding its slot is that row's, and a cut of it (SdfMeshObservation.PoseCut: a teleport, a
    // slot handed to another body, a new occupant) would otherwise read the row's earlier owner or place as motion. Every
    // draw riding the slot reads still for that frame.
    private void ReseatRiddenSlot(in SdfMeshDraw draw) {
        if ((draw.FrameSlot is { } slot) && (slot >= 0) && (slot < m_packedTransformCount)) { m_reseatedTransforms.Add(length: 1, start: slot); }
    }

    // Packs a posed row: only its matrix moved, so its record's placement words, glass membership and live state stand,
    // and its history cell's observation would neither seed nor move its generation (SdfMeshHistory.Observe keys on
    // none of the matrix), so the row is neither observed nor looked up again. Only the pose words are written
    // (SdfMeshRegion.WriteDrawPose), leaving the record as the full incremental packing would. A draw riding its slot
    // never comes here: its pose moving changes no record (SdfMeshDrawDifference.Slot).
    private ulong StagePose(int index, in SdfMeshDraw draw, Span<uint> record, ref StagingTally tally) {
        var work = SdfMeshRegion.WriteDrawPose(draw: in draw, previous: in m_stagedDraws[index], record: record);

        if (work.SelectionComputed) { tally.Selections++; }
        m_meshRevision++;
        tally.Records++;
        tally.Posed++;
        tally.RecordBytes += (work.PackedWords * sizeof(uint));
        if ((work.ChangedWords & ((1UL << SdfMeshRecord.PoseWords) - 1)) != 0) {
            m_changedMeshMatrices.Add(length: 1, start: index);
            tally.Matrices++;
        }
        return work.ChangedWords;
    }

    // The staging work of one pass over draw records, counted locally and published once: an interlocked count per
    // record and kind was a measurable share of staging thousands of records a frame. One staging packs through one
    // tally, so its records reach RecordsPacked and their causes together: under the staging's one cause, or, when it
    // took the draw journal (Cause null), split between a hand-over (a record naming another mesh than it last staged)
    // and a pose.
    private struct StagingTally(SdfMeshStagingCause? cause) {
        public long Selections;
        public long Records;
        public long HandOvers;
        public long Landings;
        public long RecordBytes;
        public long Matrices;
        public long Posed;

        public readonly void Publish() {
            var work = SdfMeshHistory.ProcessWork;
            Span<long> causes = stackalloc long[SdfMeshStagingCauses.Count];

            if (cause is { } single) {
                causes[((int)single)] = Records;
            } else {
                causes[((int)SdfMeshStagingCause.HandOver)] = HandOvers;
                causes[((int)SdfMeshStagingCause.Landing)] = Landings;
                causes[((int)SdfMeshStagingCause.Pose)] = ((Records - HandOvers) - Landings);
            }
            work.Add(kind: SdfMeshHistory.SelectionBoxesComputed, amount: Selections);
            work.Add(kind: SdfMeshHistory.RecordsPacked, amount: Records);
            work.Add(kind: SdfMeshHistory.RecordsPosed, amount: Posed);
            SdfMeshHistory.PublishCauses(records: causes);
            work.Add(kind: SdfMeshHistory.RecordBytesPacked, amount: RecordBytes);
            work.Add(kind: SdfMeshHistory.MatricesChanged, amount: Matrices);
            work.Add(kind: SdfMeshHistory.MatrixBytesChanged, amount: (Matrices * MeshPoseBytes));
        }
    }

    private void EnsurePreviousMeshCapacity(int count) {
        var bytes = (((ulong)Math.Max(val1: 1, val2: count)) * MeshPoseBytes);

        // The still words hold as many draws as the previous table, a buffer the World sets bind.
        if (m_meshDrawStill.Fit(((ulong)SdfMeshStill.WordsOf(draws: Math.Max(val1: 1, val2: count))) * sizeof(uint))) { m_bindingRevision++; }
        if (!m_previousMeshTransforms.Fit(bytes)) { return; }
        m_bindingRevision++;
        m_seedMeshHistory = true;
    }
    // Records the open upload's still words: one dispatch over the staged draws, after the region copies and the previous
    // tables' copies and seeds (RecordUpload), so the words compare what every pass of the frame reads, and before any of
    // them reads the words. Every earlier reader finished before the upload opened (OpenUpload waited its fence), so the
    // first barrier orders nothing but the kernel's writes after them. An upload that changes nothing they compare
    // (StillOwed) leaves them standing.
    private void RecordStill(nint commandBuffer, int slot, bool owed) {
        if (!owed || (m_meshDrawCount == 0u) || !m_pipelines.IsBuilt(kernel: SdfKernel.MeshStill)) {
            m_work.SkipPass(pass: StillPass);
            return;
        }
        m_stillBuffer = m_meshDrawStill.Buffer;
        m_stillMeshRevision = m_meshRevision;
        m_stillDrawCount = m_meshDrawCount;
        m_work.EnterPass(pass: StillPass);

        var pipeline = Pipeline(kernel: SdfKernel.MeshStill);
        var recorder = m_gpu.Recorder;
        var still = m_meshDrawStill.Buffer!;
        var words = SdfMeshStill.WordsOf(draws: (int)m_meshDrawCount);

        if (m_stillKernelSets[slot] == 0) {
            m_stillKernelSets[slot] = m_bindings.AllocateSet(
                descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)],
                name: NameOf(detail: "still group", index: slot, part: "tables"),
                poolHandle: m_pool
            );
        }
        WriteMeshTables(bound: m_stillKernelBound[slot], set: m_stillKernelSets[slot], slot: slot, stilling: true);
        recorder.BeginDebugGroup(commandBufferHandle: commandBuffer, label: "still");
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: still.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: TableReaders,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: m_stillKernelSets[slot],
            group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: m_meshDrawCount,
            groupCountX: (uint)words.CeilingDivide(divisor: 64), groupCountY: 1u);
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: still.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: TableReaders);
        recorder.EndDebugGroup(commandBufferHandle: commandBuffer);
        m_work.LeavePass();
    }
}
