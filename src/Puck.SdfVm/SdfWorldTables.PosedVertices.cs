using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The posed vertices (SdfMeshPosed): every posed draw's vertices (a draw whose record skins or displaces its mesh) under
// the frame's transforms, and every bent draw's lean, which an upload poses into its ring slot's buffer once a pose set
// (passes/sdf-mesh-pose.comp.hlsl) ahead of its shadows and of every view that binds the slot, so a raster stage or a
// shaded pixel fetches a posed draw's vertex or a bent draw's lean (sdfMeshWorldVertexOf) instead of skinning,
// displacing or sampling a flow itself, three times a pixel and once a glass layer.
//
// Invariant: a view reads vertices posed from the transforms, records, sampled values and overlay of its own ring slot.
// Each posed row has a lasting place and a revision that moves whenever anything the kernel reads for it moves
// (SdfMeshPosedRows), and each buffer keeps the revision it holds of each row. An upload poses into the buffer its slot
// reads only the rows whose revision that buffer does not hold, from its own slot's tables (the pose table, records and
// transforms its copies carried before the kernel runs); every other row's vertices in that buffer were posed from
// inputs that have not moved since, so they equal what posing them now gives. A row that moved in frame N and stood in
// N+1 is posed into frame N's buffer at N and into the other buffer at N+1, and stands in both after. A buffer that is
// new, replaced or was abandoned mid-write holds nothing valid (GpuStandingRing) and is posed whole. A rigid draw's
// pose table word is SDF_MESH_UNPOSED and its readers place its vertices themselves, so the upload poses only what
// deforms. The pose table's per-row words, header, flow and set rows are written by the pack; the jobs by the upload
// that dispatches them (PlanPosing), ahead of its copies.
public sealed partial class SdfWorldTables {
    private const int PoseTableRegionIndex = 15;
    // The pose table's header words at its header word: the open upload's job count, then the word its jobs start at.
    private const int PoseHeaderWords = 2;

    private readonly SdfMeshPosedRows m_posedRows = new(buffers: FrameRingSize);
    // The pose table: the word its header lies at (the draw capacity its per-row words were laid for, -1 before the
    // first), the sets and the stride laid, and what each lay compares to give the rows it reaches a new revision: the
    // flow and set words, the program revision the bent rows' flows read, and the buffers the kernel reads.
    private int m_poseHeader = -1;

    private int m_poseSets;
    private uint m_posedVertices;

    private uint[] m_poseTableWords = [];
    private uint[] m_poseSetWords = [];
    // The sets' rows this lay computes, compared with the last laid (m_poseSetWords) and written from; their own array, as
    // the per-row words' rewrite fills m_poseTableWords whole between the two.
    private uint[] m_poseSetLaid = [];
    private uint[] m_poseJobWords = [];
    private readonly uint[] m_poseFlowWords = new uint[SdfMeshPosed.FlowWords];
    private readonly uint[] m_consumedPoseFlow = new uint[SdfMeshPosed.FlowInputWords];
    private ulong m_poseProgramRevision = ulong.MaxValue;

    private IGpuBuffer? m_poseStore;
    private nint m_posePipeline;
    // The open upload's posing (PlanPosing): the jobs it dispatches a set, zero when none.
    private int m_posePlannedJobs;

    // The pose table's region, the posed vertices' buffers and the pose kernel's set of each ring slot. The buffers are
    // shared while the posed vertices stand: the ring decides which holds what and which each slot reads, and the second
    // is allocated at the first change and released once they have stood for PoseSharedFrames.
    private readonly GpuRegion m_poseTableRegion;

    private readonly GpuFittedBuffer[] m_posed = new GpuFittedBuffer[FrameRingSize];
    private readonly GpuStandingRing<SdfPoseStanding> m_posedRing = new(slots: FrameRingSize);
    private readonly nint[] m_poseKernelSets = new nint[FrameRingSize];

    // The unique value a stamp takes while the store owes copies of standing meshes' words, so none equals another.
    private long m_poseMovingSerial;

    private readonly IGpuBuffer?[][] m_poseKernelBound = [.. Enumerable.Range(count: FrameRingSize, start: 0).Select(selector: static _ => new IGpuBuffer?[MeshSetBuffers])];

    /// <summary>Gets the frames the posed vertices stand for before the second buffer is released: about a second at 60 Hz,
    /// longer than a held-rate pose step, so a body stepping at a reduced rate does not allocate and release at each
    /// step.</summary>
    public const int PoseSharedFrames = 60;

    // The buffer a ring slot's views and the pose kernel read: the posed vertices the ring bound the slot to.
    private IGpuBuffer PosedBufferOf(int slot) => m_posed[m_posedRing.PhysicalOf(slot: slot)].Buffer!;
    // What a buffer holding every row current holds. While the store owes the copies that move standing meshes' words, a
    // record may name words not yet written, so the stamp takes a value no other holds.
    private SdfPoseStanding PoseInputs() => new(
        Moving: (m_meshStore.OwesStandingCopies ? Interlocked.Increment(location: ref m_poseMovingSerial) : 0L),
        Rows: m_posedRows.Serial
    );

    /// <summary>Gets the most pose sets a frame's views may read: the shared rows' and one a distinct pose overlay, each
    /// named by the bits of the pose kernel's pushed index above the pose table's header word
    /// (<see cref="SdfKernelInterfaces.MeshLevelShift"/>).</summary>
    public const int MostPoseSets = (1 << (32 - SdfKernelInterfaces.MeshLevelShift));

    /// <summary>Gets the places one pose set holds, its stride in the posed vertices: at least the span of the posed rows'
    /// places (<see cref="SdfMeshPosedRows.Stride"/>) as the latest staging laid them out. Read on the frame thread.</summary>
    public uint PosedVertices => m_posedVertices;

    // The flow header and the bytes a ring slot's posed vertices hold for the sets and stride laid, and while the pose
    // audit is armed its stamps past them, a pair a place of the first set, then its check's, a pair a place again.
    private static ulong PosedBytes(int sets, uint vertices, bool stamped = false) =>
        ((((2UL * SdfMeshPosed.PosedHeaderPairs) + ((((ulong)sets) * vertices) * SdfMeshPosed.VertexWords)) + (stamped ? (4UL * vertices) : 0UL)) * sizeof(uint));
    // Whether a staged draw is posed: live (its entry shows its mesh), and skinning or displacing its mesh, the two
    // deformations the pose kernel runs (sdfMeshDeformedVertexOf), or bending it, whose lean the kernel samples
    // (sdfMeshBendOf).
    private static bool Deformed(in SdfMeshDraw draw, ReadOnlySpan<uint> record) =>
        ((draw.Mesh is { Members.IsEmpty: false }) || (record[SdfMeshRecord.DisplacementWord] != SdfFrameSampled.None));
    private static bool Bent(ReadOnlySpan<uint> record) => ((record[SdfMeshRecord.FlagsWord] & SdfMeshRecord.BendFlag) != 0u);
    // Notes a staged row's record or look: a row that starts being posed, or whose vertex count changed, takes a new place;
    // a posed row whose record or entry words changed takes a new revision (a record no posed draw owns, a body's matrix,
    // leaves every posed row standing); a row that stops being posed frees its place. `draw` is the row resolved through
    // its entry, and `live` whether that entry shows its mesh.
    private void NotePosedRow(int row, ReadOnlySpan<uint> record, in SdfMeshDraw draw, bool live, bool recordChanged) {
        var mesh = draw.Mesh;

        live &= (mesh is not null);
        var deformed = (live && Deformed(draw: in draw, record: record));
        var bent = (live && !deformed && Bent(record: record));

        if (deformed || bent) {
            var (first, count) = PoseSlotsOf(draw: in draw);

            if (!m_posedRows.Place(bent: bent, firstSlot: first, row: row, slotCount: count, vertices: mesh!.VertexCount) && recordChanged) {
                m_posedRows.Touch(cause: SdfPoseCauses.Records, row: row);
            }
        } else {
            _ = m_posedRows.Remove(row: row);
        }
    }
    private void ForgetPosedRow(int row) => _ = m_posedRows.Remove(row: row);
    // The dynamic-transform slots the pose kernel reads for a posed draw: a skinned draw's root and members, a draw riding
    // its frame slot's one row, and none for a draw placed by its record's matrix, which a displacement alone deforms.
    private static (int First, int Count) PoseSlotsOf(in SdfMeshDraw draw) => ((draw.Mesh is { Members.IsEmpty: false })
        ? SkinSlotsOf(draw: in draw)
        : ((draw.FrameSlot is >= 0 and { } slot) ? (slot, 1) : (0, 0)));
    // Gives a new revision to each posed row that reads a transform the frame's packs changed, or a view's overlay row that
    // replaces one: a transform no posed draw reads (a body breathing across the room) leaves every posed row standing,
    // and one a body's skin reads poses that skin alone. A previous table seeded whole names no row, so every row that
    // reads a slot takes one.
    private void NotePoseSlotMoves() {
        if (m_posedRows.Count == 0) { return; }
        if (m_seedDynamicHistory || m_overlaysChanged) {
            m_posedRows.TouchAll(cause: SdfPoseCauses.Slots, rows: SdfPosedRowKind.Slotted);
            return;
        }
        foreach (var row in m_posedRows.Rows) {
            var (first, count) = m_posedRows.SlotsOf(row: row);

            if ((count > 0) && SkinSlotsMoved(count: count, first: first)) { m_posedRows.Touch(cause: SdfPoseCauses.Slots, row: row); }
        }
    }
    // Lays the pose table out for a staging, on the frame thread, in the work of what changed: the per-row words of the
    // rows whose place changed (every row's only when the draw capacity moved the header), the header's job start, the
    // flow and the sets' rows; and gives a new revision to the rows a changed flow, set row, set count or stride reaches.
    // Each ring slot's posed vertices grow to hold every set.
    private void LayPosedVertices(SdfFrame frame) {
        var sets = SdfPoseOverlay.SetCount(views: frame.Views);
        var header = Math.Min(val1: m_meshDrawCapacity, val2: (SdfMeshRegion.MaxDraws - 1));

        NotePoseBuffers(pipeline: null);
        NotePoseAuditArming();
        if (m_posedRows.Fit() && (sets > 1)) { m_posedRows.TouchAll(cause: SdfPoseCauses.Layout); }
        if (sets != m_poseSets) { m_posedRows.TouchAll(cause: SdfPoseCauses.Layout); }
        m_posedVertices = m_posedRows.Stride;

        // The flow the leans are posed under: the frame's while any draw bends (SdfFrame.HasMeshBend), else zero, which
        // stands from staging to staging. A bent row's lean also reads its material's flow from the program words.
        Span<uint> flow = stackalloc uint[SdfMeshPosed.FlowInputWords];

        var (clock, lanes) = (frame.HasMeshBend ? (SdfFrameBlock.FlowClockOf(frame: frame), SdfFrameBlock.WorldLanesOf(frame: frame)) : default);

        WritePoseFlow(clock: clock, lanes: lanes, words: flow);
        if (!flow.SequenceEqual(other: m_poseFlowWords.AsSpan(length: SdfMeshPosed.FlowInputWords, start: 0)) || (m_programRevision != m_poseProgramRevision)) {
            m_posedRows.TouchAll(cause: SdfPoseCauses.Flow, rows: SdfPosedRowKind.Bent);
            flow.CopyTo(destination: m_poseFlowWords);
            m_poseProgramRevision = m_programRevision;
        }

        // The sets' rows: each set's overlay and its first place.
        var setWordCount = (4 * sets);

        ArrayCapacity.EnsureLength(array: ref m_poseSetLaid, required: setWordCount);

        var setWords = m_poseSetLaid.AsSpan(length: setWordCount, start: 0);

        for (var set = 0; (set < sets); set++) {
            var overlay = SdfPoseOverlay.OverlayOf(views: frame.Views, set: set);
            var row = (4 * set);

            setWords[row] = ((uint)overlay.FirstSlot);
            setWords[(row + 1)] = ((uint)overlay.SlotCount);
            setWords[(row + 2)] = ((uint)overlay.OverlaySlot);
            setWords[(row + 3)] = (((uint)set) * m_posedVertices);
        }
        if ((sets == m_poseSets) && !setWords.SequenceEqual(other: m_poseSetWords.AsSpan(start: 0, length: Math.Min(val1: setWordCount, val2: m_poseSetWords.Length)))) {
            m_posedRows.TouchAll(cause: SdfPoseCauses.Slots, rows: SdfPosedRowKind.Slotted);
        }
        ArrayCapacity.EnsureLength(array: ref m_poseSetWords, required: setWordCount);
        setWords.CopyTo(destination: m_poseSetWords);
        m_poseSets = sets;

        // The region: the per-row words, the header, the flow, the sets' rows, then room for one posing of every row.
        var flowWord = (header + PoseHeaderWords);
        var setWord = (flowWord + SdfMeshPosed.FlowWords);
        var jobWord = (setWord + setWordCount);
        var jobEnd = checked((jobWord + ((int)(SdfMeshPosed.JobWords * m_posedRows.JobCapacity))));
        var words = checked((jobEnd + LayPoseCheck(jobEnd: jobEnd, setWords: setWords, sets: sets)));

        if ((((long)words) * sizeof(uint)) > m_poseTableRegion.ByteCount) {
            var grown = GpuCapacity.Grown(current: (m_poseTableRegion.ByteCount / sizeof(uint)), required: words, ceiling: (m_poseTableRegion.MostBytes / sizeof(uint)), divisor: 2);

            m_retired.Reserve();
            Retire(replaced: m_poseTableRegion.Grow(byteCount: (grown * sizeof(uint))), carryingRegion: m_poseTableRegion);
            m_bindingRevision++;
        }
        WritePoseRowWords(header: header);

        Span<uint> jobStart = [((uint)jobWord)];

        _ = m_poseTableRegion.Write(offset: ((((long)header) + 1) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: jobStart));
        // The pose audit's stamps start past every set's vertices: a pair a place of the first set (SdfMeshPosed.StampBaseWord).
        m_poseFlowWords[SdfMeshPosed.StampBaseWord] = (PoseAuditArmed ? (uint)(SdfMeshPosed.PosedHeaderPairs + ((2L * sets) * m_posedVertices)) : 0u);
        m_poseFlowWords[(SdfMeshPosed.StampBaseWord + 1)] = (PoseAuditArmed ? ((uint)m_uploads) : 0u);
        _ = m_poseTableRegion.Write(offset: (((long)flowWord) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: m_poseFlowWords.AsSpan()));
        _ = m_poseTableRegion.Write(offset: (((long)setWord) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: setWords));
        WritePoseCheckLay(setWords: setWords);

        var posedBytes = PosedBytes(sets: sets, vertices: m_posedVertices, stamped: PoseAuditArmed);

        // Every allocated buffer holds every set; one the layout outgrew is replaced and holds nothing until posed.
        for (var physical = 0; (physical < m_posed.Length); physical++) {
            if (!m_posedRing.IsAllocated(physical: physical) || !m_posed[physical].NeedsFit(bytes: posedBytes)) { continue; }
            m_retired.Reserve(count: FrameRingSize);
            _ = m_posed[physical].Fit(bytes: posedBytes);
            m_posedRing.Invalidate(physical: physical);
            m_bindingRevision++;
        }
        PlacePosedBuffers(posedBytes: posedBytes);
    }
    private static void WritePoseFlow(Span<uint> words, float clock, System.Numerics.Vector4 lanes) {
        words[0] = BitConverter.SingleToUInt32Bits(value: clock);
        words[1] = BitConverter.SingleToUInt32Bits(value: lanes.X);
        words[2] = BitConverter.SingleToUInt32Bits(value: lanes.Y);
        words[3] = BitConverter.SingleToUInt32Bits(value: lanes.Z);
        words[4] = BitConverter.SingleToUInt32Bits(value: lanes.W);
    }
    // Advance flow with the previous transforms. The consumed flow advances only after the upload reaches the queue.
    // A held motion frame keeps both previous inputs. A pose or a previous-table advance can independently change
    // the lean, even when the current flow stands.
    private void PlanPreviousLeans(bool keepsMotion, bool stillOwed) {
        if (keepsMotion || (m_poseHeader < 0)) { return; }

        var previous = m_poseFlowWords.AsSpan(length: SdfMeshPosed.FlowInputWords, start: SdfMeshPosed.FlowInputWords);

        if (!previous.SequenceEqual(other: m_consumedPoseFlow)) {
            m_consumedPoseFlow.CopyTo(destination: previous);
            var first = ((m_poseHeader + PoseHeaderWords) + SdfMeshPosed.FlowInputWords);

            _ = m_poseTableRegion.Write(offset: (((long)first) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: previous));
            m_posedRows.TouchAll(cause: SdfPoseCauses.Flow, rows: SdfPosedRowKind.Bent);
        } else if (stillOwed) {
            m_posedRows.TouchAll(cause: SdfPoseCauses.Slots, rows: SdfPosedRowKind.Bent);
        }
    }
    // Writes the pose table's per-row words: every one below the header when it moved (the words past the old header held
    // the old header, flow, sets and jobs), else those of the rows whose place changed since the last write.
    private void WritePoseRowWords(int header) {
        var owed = m_posedRows.OwedWords;

        if ((header != m_poseHeader) || (owed.Length > (header / 8))) {
            ArrayCapacity.EnsureLength(array: ref m_poseTableWords, required: header);

            var table = m_poseTableWords.AsSpan(length: header, start: 0);

            table.Fill(value: SdfMeshPosed.Unposed);
            foreach (var row in m_posedRows.Rows) {
                if (row < header) { table[row] = m_posedRows.WordOf(row: row); }
            }
            _ = m_poseTableRegion.Write(offset: 0, bytes: MemoryMarshal.AsBytes(span: table));
            m_poseHeader = header;
        } else {
            Span<uint> word = stackalloc uint[1];

            foreach (var row in owed) {
                if (row >= header) { continue; }
                word[0] = m_posedRows.WordOf(row: row);
                _ = m_poseTableRegion.Write(offset: (((long)row) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: word));
            }
        }
        NotePoseRowsPlaced(rows: owed);
        m_posedRows.ClearOwed();
    }
    // Gives every posed row a new revision when a buffer the kernel reads was replaced: the mesh store's, or the pose
    // kernel's pipeline (a shader reload), when the caller has it.
    private void NotePoseBuffers(IGpuComputePipeline? pipeline) {
        var store = m_meshStore.Buffer;
        var handle = (pipeline?.Handle ?? m_posePipeline);

        if (ReferenceEquals(objA: store, objB: m_poseStore) && (handle == m_posePipeline)) { return; }
        m_posedRows.TouchAll(cause: SdfPoseCauses.Buffers);
        m_poseStore = store;
        m_posePipeline = handle;
    }
    // The second buffer is allocated when a posing is due and every buffer is read, so the write lands where no frame in
    // flight reads, and released once the rows have stood for PoseSharedFrames and no slot reads it. The frame thread
    // makes no device memory block for it (GpuMemoryProvisioning): while its block is being made the posing goes into the
    // buffer in place, which the posing's barrier orders after the earlier readers.
    private void PlacePosedBuffers(ulong posedBytes) {
        var inputs = PoseInputs();

        m_posedRing.Frame(inputs: inputs);
        if (m_posedRows.Count == 0) { return; }
        if (m_posedRing.SpareWanted(inputs: inputs) is (>= 0 and var wanted)) {
            m_retired.Reserve(count: FrameRingSize);
            var made = GpuMemoryProvisioning.TryDeferred(state: (Buffer: m_posed[wanted], Bytes: posedBytes), create: static state => {
                _ = state.Buffer.Fit(bytes: state.Bytes);
                return state.Buffer;
            });

            if (made is null) { return; }
            m_posedRing.Allocated(physical: wanted);
            m_bindingRevision++;
        } else if (m_posedRing.SpareDue(frames: PoseSharedFrames) is (>= 0 and var spare)) {
            m_retired.Reserve(count: FrameRingSize);
            m_posed[spare].Release();
            m_posedRing.Released(physical: spare);
            m_bindingRevision++;
        }
    }
    // Plans the open upload's posing, before its region copies so they carry its jobs: the ring decides which buffer the
    // slot reads and whether it is current; a buffer that is not is brought current by the jobs of the rows it does not
    // hold (every row's when it holds nothing valid), written to the pose table after its header.
    private void PlanPosing(int slot) {
        m_posePlannedJobs = 0;
        m_posedRows.Stood();
        m_posedRing.Abandon(slot: slot);
        if ((m_posedRows.Count == 0) || (m_poseHeader < 0) || !m_pipelines.IsBuilt(kernel: SdfKernel.MeshPose)) { return; }

        NotePoseBuffers(pipeline: Pipeline(kernel: SdfKernel.MeshPose));

        var reads = PoseInputs();
        Span<bool> valid = stackalloc bool[FrameRingSize];

        for (var physical = 0; (physical < FrameRingSize); physical++) { valid[physical] = m_posedRing.TryContentOf(inputs: out _, physical: physical); }

        var plan = m_posedRing.Plan(inputs: reads, slot: slot);

        // A slot that reads another buffer than it did binds it in its sets.
        if (plan.Rebound) { m_bindingRevision++; }
        if (!plan.Dispatch) { return; }

        ArrayCapacity.EnsureLength(array: ref m_poseJobWords, required: ((int)(SdfMeshPosed.JobWords * m_posedRows.JobCapacity)));

        var whole = !valid[plan.Physical];
        var jobs = m_posedRows.PlanJobs(buffer: plan.Physical, jobs: m_poseJobWords, tentative: (reads.Moving != 0L), whole: whole);
        var causes = m_posedRows.TakeCauses();

        if (jobs == 0) { return; }
        if (whole) { m_cadenceMoves.Note(input: "pose.whole"); }
        if (reads.Moving != 0L) { m_cadenceMoves.Note(input: "pose.moving"); }
        if ((causes & SdfPoseCauses.Records) != 0) { m_cadenceMoves.Note(input: "pose.records"); }
        if ((causes & SdfPoseCauses.Slots) != 0) { m_cadenceMoves.Note(input: "pose.slots"); }
        if ((causes & SdfPoseCauses.Displacements) != 0) { m_cadenceMoves.Note(input: "pose.displacements"); }
        if ((causes & SdfPoseCauses.Layout) != 0) { m_cadenceMoves.Note(input: "pose.layout"); }
        if ((causes & SdfPoseCauses.Flow) != 0) { m_cadenceMoves.Note(input: "pose.flow"); }
        if ((causes & SdfPoseCauses.Buffers) != 0) { m_cadenceMoves.Note(input: "pose.buffers"); }

        var jobWord = (((m_poseHeader + PoseHeaderWords) + SdfMeshPosed.FlowWords) + (4 * m_poseSets));
        Span<uint> count = [((uint)jobs)];

        _ = m_poseTableRegion.Write(offset: (((long)jobWord) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: m_poseJobWords.AsSpan(length: (jobs * SdfMeshPosed.JobWords), start: 0)));
        _ = m_poseTableRegion.Write(offset: (((long)m_poseHeader) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: count));
        m_posePlannedJobs = jobs;
        NotePoseAuditPosed(physical: plan.Physical);
    }
    // Records the open upload's posing into its ring slot's posed vertices: one dispatch a set, a group a job of the jobs
    // PlanPosing wrote, after the region copies hand the pose table, the records and the transforms to the kernel and
    // before the shadows' vertex stages read the result. Every earlier reader of the slot's buffer finished before the
    // upload opened (OpenUpload waited its fence), so the first barrier orders nothing but the kernel's writes after them.
    private void RecordPosing(nint commandBuffer, int slot) {
        if (m_posePlannedJobs == 0) {
            m_work.SkipPass(pass: PosePass);
            if (m_posedRows.Count > 0) { SdfCadenceWork.ProcessWork.Add(amount: m_poseSets, kind: SdfCadenceWork.PoseStood); }
            return;
        }
        m_work.EnterPass(pass: PosePass);
        SdfCadenceWork.ProcessWork.Add(amount: m_poseSets, kind: SdfCadenceWork.PoseDispatches);
        SdfCadenceWork.ProcessWork.Add(amount: (((long)m_posePlannedJobs) * m_poseSets), kind: SdfCadenceWork.PoseJobs);
        SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.PoseRows, amount: (((long)m_posedRows.LatestRows) * m_poseSets));

        var pipeline = Pipeline(kernel: SdfKernel.MeshPose);
        var posed = PosedBufferOf(slot: slot);
        var recorder = m_gpu.Recorder;
        var set = PoseKernelSet(pipeline: pipeline, slot: slot);
        var jobs = ((uint)m_posePlannedJobs);
        var rows = jobs.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupsPerRow);

        recorder.BeginDebugGroup(commandBufferHandle: commandBuffer, label: "pose");
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: TableReaders,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: set,
            group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
        for (var poseSet = 0; (poseSet < m_poseSets); poseSet++) {
            recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle,
                index: ((uint)m_poseHeader) | (((uint)poseSet) << SdfKernelInterfaces.MeshLevelShift),
                groupCountX: Math.Min(val1: jobs, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow), groupCountY: rows);
        }
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: TableReaders);
        recorder.EndDebugGroup(commandBufferHandle: commandBuffer);
        m_work.LeavePass();
    }
    // The pose kernel's set of a ring slot, allocated from the tables' pool at its first use and binding what the kernel
    // reads (the mesh tables, the pose table) and the slot's posed vertices at its writable binding alone.
    private nint PoseKernelSet(IGpuComputePipeline pipeline, int slot) {
        if (m_poseKernelSets[slot] == 0) {
            m_poseKernelSets[slot] = AllocateTableKernelSet(detail: "pose group", pipeline: pipeline, slot: slot);
        }

        var set = m_poseKernelSets[slot];

        WriteMeshTables(bound: m_poseKernelBound[slot], set: set, slot: slot, posing: true);
        return set;
    }

    // The posed vertices' bytes, every allocated buffer's.
    private ulong PosedBufferBytes {
        get {
            var bytes = 0UL;

            foreach (var posed in m_posed) { bytes += (posed.Buffer?.SizeBytes ?? 0UL); }
            return bytes;
        }
    }

    /// <summary>Describes the posed vertices for <c>world.residency</c>: the posed draws, the places they take and the
    /// stride one pose set holds, the sets the latest frame's views read, the jobs one posing of every row takes, the
    /// bytes the allocated buffers hold, how many are allocated (one while every slot shares the posed vertices, two from
    /// a change until they have stood for <see cref="PoseSharedFrames"/>), the frames they have stood; the latest posing's
    /// rows and jobs a set, whether it posed every row, and the rows it left standing; and the draws and vertices of each
    /// kind of posing: a skin's members, a draw riding its slot, a draw a displacement alone deforms, and a bent draw's
    /// one lean.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribePosedVertices() {
        var (skinned, skinnedVertices, ridden, riddenVertices, displaced, displacedVertices, bent) = (0, 0L, 0, 0L, 0, 0L, 0);

        foreach (var row in m_posedRows.Rows) {
            if (m_posedRows.IsBent(row: row)) { bent++; continue; }

            var places = m_posedRows.PlacesOf(row: row);

            if ((row < m_stagedCount) && (StagedDraw(row: row).Mesh is { Members.IsEmpty: false })) { skinned++; skinnedVertices += places; } else if (m_posedRows.SlotsOf(row: row).Count > 0) { ridden++; riddenVertices += places; } else { displaced++; displacedVertices += places; }
        }
        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"posed draws={m_posedRows.Count} vertices={m_posedRows.Vertices} stride={m_posedVertices} sets={m_poseSets} jobs={m_posedRows.JobCapacity} bytes={PosedBufferBytes} buffers={m_posedRing.AllocatedCount} standing={m_posedRing.Standing} latest=[rows:{m_posedRows.LatestRows},jobs:{m_posedRows.LatestJobs},whole:{(m_posedRows.LatestWhole ? "yes" : "no")},stood:{(m_posedRows.Count - m_posedRows.LatestRows)}] ({(SdfMeshPosed.VertexWords * sizeof(uint))} bytes a vertex a set) kinds=[skinned:{skinned}/{skinnedVertices},ridden:{ridden}/{riddenVertices},displaced:{displaced}/{displacedVertices},bent:{bent}]");
    }
}
