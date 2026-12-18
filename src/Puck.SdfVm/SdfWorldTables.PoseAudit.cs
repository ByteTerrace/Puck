using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The pose audit (world.mesh.posed). While armed, each upload copies two things its ring slot's views read into
// readbacks, after the upload's region copies and posing:
// - the slot's pose table (the per-row words below the header and the sets' rows), beside the words the frame thread
//   laid for it;
// - the stamps of every posed place the slot's posed vertices hold: the pose kernel, while armed, records at each place
//   of the first set the row that posed it and the upload (SdfMeshPosed.StampBaseWord), past every set's vertices.
// Once the slot's next upload has waited its fence the copies are complete, and the audit compares: a table word the
// frame thread did not lay, a place another row (or nothing) last posed, or a place its own row posed before the row
// took that place (an older layout). An upload that never reached publication is not compared. Diagnostic only: armed,
// it re-poses every row once, stamps every posed place, and copies the table and the stamps an upload.
public sealed partial class SdfWorldTables {
    // The most findings one report lists, and the most places one upload's stamps copy.
    private const int PoseAuditListed = 8;
    private const long PoseAuditMostPlaces = (4L << 20);

    private readonly PoseAuditSlot?[] m_poseAudits = new PoseAuditSlot?[FrameRingSize];
    // The check block's header word in the pose table the latest lay reserved, -1 while disarmed, and the check's jobs.
    private int m_poseCheckHeader = -1;
    private uint[] m_poseCheckJobWords = [];

    // A stored vertex lies this far from one posed now before the check counts it, in world units.
    private const float PoseCheckTolerance = 1e-3f;

    private int m_poseAuditArmed;
    private int m_poseAuditArming;

    private long[] m_poseRowPlaced = [];

    private PoseAuditCounts m_poseAuditCounts;

    private string m_poseAuditLatest = "none";

    private string? m_poseAuditFilter;

    // Whether the audit is armed, read on the frame thread by the posed vertices' lay.
    private bool PoseAuditArmed => (Volatile.Read(location: ref m_poseAuditArmed) != 0);

    /// <summary>Arms or disarms the pose audit; arming clears its counts and has every posed row posed again with stamps.
    /// Disarming keeps the counts, and the copies recorded before it still complete.</summary>
    /// <param name="armed">Whether each upload copies its slot's pose table and posed stamps for comparison.</param>
    /// <param name="filter">Text a posed row's draw identity contains for its stamps to be audited, or null for every row
    /// up to the places one upload copies.</param>
    public void ArmPoseAudit(bool armed, string? filter = null) {
        lock (m_poseAudits) {
            m_poseAuditFilter = filter;
            if (armed) {
                m_poseAuditCounts = default;
                m_poseAuditLatest = "none";
            }
        }
        if (armed) { Volatile.Write(location: ref m_poseAuditArming, value: 1); }
        Volatile.Write(location: ref m_poseAuditArmed, value: (armed ? 1 : 0));
    }
    /// <summary>Describes the pose audit: whether it is armed, the uploads compared, the table words not laid, the posed
    /// places another row or nothing last posed, those posed under an older layout, and the latest findings.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribePoseAudit() {
        lock (m_poseAudits) {
            var counts = m_poseAuditCounts;

            return string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"armed={PoseAuditArmed} filter={(m_poseAuditFilter ?? "none")} uploads={counts.Uploads} table-words-not-laid={counts.TableWords} places-checked={counts.Places} places-foreign={counts.Foreign} places-unwritten={counts.Unwritten} places-older-layout={counts.OlderLayout} rows-audited={counts.Rows} stamp-age-max={counts.AgeMax} places-older-than-2={counts.Aged} rows-inputs-moved={counts.InputsMoved} check-jobs={counts.CheckJobs} checked-after-posing={counts.CheckedAfterPosing} off-after-posing={counts.OffAfterPosing} checked-after-views={counts.CheckedAfterViews} off-after-views={counts.OffAfterViews} worst-off={counts.WorstOff} uploads-with-findings={counts.Findings} posed-rows={m_posedRows.Count} sample={SampleIdentities()} places={AuditedPlaces()} latest={m_poseAuditLatest}");
        }
    }

    // Notes the upload a row took its place at, from the rows whose pose table words a lay writes.
    private void NotePoseRowsPlaced(ReadOnlySpan<int> rows) {
        foreach (var row in rows) {
            ArrayCapacity.EnsureLength(array: ref m_poseRowPlaced, required: (row + 1));
            m_poseRowPlaced[row] = ((long)m_uploads);
        }
    }

    // What a row's posing read, as the frame thread staged it when the row was posed into a buffer: the mesh its look
    // shows and its entry's section and generation words.
    private readonly record struct PoseAuditInputs(SdfMesh? Mesh, uint Index, uint IndexCount, uint Vertex, uint Levels, uint Generation, int Entry, ulong Upload,
        ulong Record = 0UL, ulong Transforms = 0UL, int SlotCount = 0, ulong Flow = 0UL, ulong Program = 0UL);

    private readonly Dictionary<(int Physical, int Row), PoseAuditInputs> m_poseAuditInputs = [];

    // Notes what each row the open upload poses into a buffer reads, while armed.
    private void NotePoseAuditPosed(int physical) {
        if (!PoseAuditArmed) { return; }
        foreach (var row in m_posedRows.LatestPosed) { m_poseAuditInputs[(physical, row)] = PoseInputsOf(row: row); }
    }
    // A staged row's posing inputs as they stand now.
    private PoseAuditInputs PoseInputsOf(int row) {
        if (((uint)row) >= ((uint)m_stagedCount)) { return default; }

        ref readonly var staged = ref m_stagedDraws[row];
        var entry = (staged.NamesEntry ? staged.Entry : -1);
        var draw = (staged.NamesEntry ? staged.WithLook(look: StagedLook(entry: entry)) : staged);
        var words = ((entry >= 0) ? EntryWordsOf(entry: entry) : default);

        var record = HashOf(bytes: MemoryMarshal.AsBytes(span: ((ReadOnlySpan<uint>)RecordWordsOf(row: row))));

        var (first, slotCount) = (m_posedRows.IsPosed(row: row) ? m_posedRows.SlotsOf(row: row) : (0, 0));
        var slots = ((int)Math.Min(val1: Math.Min(val1: ((long)slotCount), val2: 64L), val2: Math.Max(val1: 0L, val2: ((m_dynamicTransformRegion.ByteCount / DynamicTransformByteLength) - first))));
        var flow = HashOf(bytes: MemoryMarshal.AsBytes(span: m_poseFlowWords.AsSpan(length: SdfMeshPosed.StampBaseWord, start: 0)));
        var transforms = ((slots > 0) ? HashOf(bytes: m_dynamicTransformRegion.ContentsAt(length: (slots * DynamicTransformByteLength), offset: (((long)first) * DynamicTransformByteLength))) : 0UL);

        return ((words.Length < SdfMeshRecord.EntryWords)
            ? new PoseAuditInputs(Mesh: draw.Mesh, 0u, 0u, 0u, 0u, 0u, Entry: entry, Upload: m_uploads, Record: record, Transforms: transforms, SlotCount: slotCount, Flow: flow, Program: m_programRevision)
            : new PoseAuditInputs(Mesh: draw.Mesh, Index: words[SdfMeshRecord.EntryIndexWord], IndexCount: words[SdfMeshRecord.EntryIndexCountWord],
                Vertex: words[SdfMeshRecord.EntryVertexWord], Levels: words[SdfMeshRecord.EntryLevelTableWord], Generation: words[SdfMeshRecord.EntryGenerationWord], Entry: entry, Upload: m_uploads,
                Record: record, Transforms: transforms, SlotCount: slotCount, Flow: flow, Program: m_programRevision));
    }
    private static ulong HashOf(ReadOnlySpan<byte> bytes) => System.IO.Hashing.XxHash3.HashToUInt64(source: bytes);
    // The audited rows whose inputs moved since they were posed into the buffer the slot reads.
    private (long Moved, string? First) CompareInputs(PoseAuditSlot audit) {
        var (moved, first) = (0L, ((string?)null));

        foreach (var run in audit.Rows) {
            if (!m_poseAuditInputs.TryGetValue(key: (audit.Physical, run.Row), value: out var posed)) { continue; }

            var now = PoseInputsOf(row: run.Row);
            var differs = new StringBuilder();

            if (!ReferenceEquals(objA: posed.Mesh, objB: now.Mesh)) { _ = differs.Append(value: "mesh,"); }
            if (posed.Entry != now.Entry) { _ = differs.Append(value: "entry,"); }
            if (posed.Index != now.Index) { _ = differs.Append(value: "index,"); }
            if (posed.IndexCount != now.IndexCount) { _ = differs.Append(value: "index-count,"); }
            if (posed.Vertex != now.Vertex) { _ = differs.Append(value: "vertex,"); }
            if (posed.Levels != now.Levels) { _ = differs.Append(value: "levels,"); }
            if (posed.Generation != now.Generation) { _ = differs.Append(value: "generation,"); }
            if (posed.Record != now.Record) { _ = differs.Append(value: "record,"); }
            if (posed.Flow != now.Flow) { _ = differs.Append(value: "flow,"); }
            if (posed.Program != now.Program) { _ = differs.Append(value: "program,"); }
            if (posed.Transforms != now.Transforms) { _ = differs.Append(value: $"transforms(slots {now.SlotCount}),"); }
            if (differs.Length == 0) { continue; }
            moved++;
            first ??= string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"inputs-moved row={run.Row} ({IdentityOf(row: run.Row)}) posed-upload={posed.Upload} differs={differs} vertex {posed.Vertex:x}->{now.Vertex:x} index {posed.Index:x}->{now.Index:x} generation {posed.Generation:x}->{now.Generation:x} vertices {posed.Mesh?.VertexCount}->{now.Mesh?.VertexCount}; ");
        }
        return (moved, first);
    }
    // On the frame thread before a lay: the first lay after arming poses every row again, so every place holds a stamp.
    private void NotePoseAuditArming() {
        if (Volatile.Read(location: ref m_poseAuditArming) == 0) { return; }
        Volatile.Write(location: ref m_poseAuditArming, value: 0);
        m_posedRows.TouchAll(cause: SdfPoseCauses.Buffers);
    }
    // Records the copies of the slot's pose table and posed stamps the views of this upload read, after its region
    // copies and its posing, with what the frame thread expects of them.
    private void RecordPoseAudit(nint commandBuffer, int slot) {
        if (!PoseAuditArmed || (m_poseHeader < 0)) { return; }

        var audit = (m_poseAudits[slot] ??= NewPoseAuditSlot(slot: slot));
        var setWord = ((m_poseHeader + PoseHeaderWords) + SdfMeshPosed.FlowWords);
        var words = (setWord + (4 * m_poseSets));

        if ((((long)words) * sizeof(uint)) > m_poseTableRegion.ByteCount) { return; }
        ArrayCapacity.EnsureLength(array: ref audit.Expected, required: words);

        var expected = audit.Expected.AsSpan(length: words, start: 0);

        expected.Clear();
        for (var row = 0; (row < m_poseHeader); row++) { expected[row] = m_posedRows.WordOf(row: row); }
        m_poseSetWords.AsSpan(length: (4 * m_poseSets), start: 0).CopyTo(destination: expected[setWord..]);
        audit.Header = m_poseHeader;
        audit.SetWord = setWord;
        audit.Words = words;
        audit.Upload = m_uploads;
        audit.Published = false;
        audit.Recorded = true;
        _ = audit.Table.Fit(bytes: (((ulong)words) * sizeof(uint)));
        GpuReadbackCopy.Record(commandBuffer: commandBuffer, destination: ((IGpuReadbackBuffer)audit.Table.Buffer!), recorder: m_gpu.Recorder,
            sizeBytes: (((ulong)words) * sizeof(uint)), source: m_poseTableRegion.Buffer(slot: slot), sourceAccess: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        RecordPoseStampAudit(audit: audit, commandBuffer: commandBuffer, slot: slot);
    }
    // A slot's readbacks, made at its first armed upload; apart, so RecordPoseAudit allocates nothing while disarmed.
    private PoseAuditSlot NewPoseAuditSlot(int slot) => new(
        stamps: new GpuFittedBuffer(allocate: bytes => m_gpu.BufferFactory.CreateReadback(bytes, NameOf(index: slot, part: "pose-audit-stamps")), retire: buffer => Retire(buffer)),
        table: new GpuFittedBuffer(allocate: bytes => m_gpu.BufferFactory.CreateReadback(bytes, NameOf(index: slot, part: "pose-audit")), retire: buffer => Retire(buffer)),
        checkAfterPosing: new GpuFittedBuffer(allocate: bytes => m_gpu.BufferFactory.CreateReadback(bytes, NameOf(index: slot, part: "pose-audit-check-a")), retire: buffer => Retire(buffer)),
        checkAfterViews: new GpuFittedBuffer(allocate: bytes => m_gpu.BufferFactory.CreateReadback(bytes, NameOf(index: slot, part: "pose-audit-check-b")), retire: buffer => Retire(buffer)));
    // Before the open upload's region copies carry the pose table: chooses the rows the audit reads (posed, unbent, the
    // filter's, up to the places one upload copies) and writes the check's jobs, every place of each, and its header into
    // the check block the lay reserved past the posing's jobs (m_poseCheckHeader).
    private void PlanPoseCheck(int slot) {
        if (!PoseAuditArmed || (m_poseHeader < 0)) { return; }

        var audit = (m_poseAudits[slot] ??= NewPoseAuditSlot(slot: slot));

        audit.Rows.Clear();
        audit.CheckJobs = 0;
        audit.Places = 0L;
        if (m_poseFlowWords[SdfMeshPosed.StampBaseWord] == 0u) { return; }

        var places = 0L;
        var jobs = 0;
        var filter = m_poseAuditFilter;

        ArrayCapacity.EnsureLength(array: ref m_poseCheckJobWords, required: ((int)(SdfMeshPosed.JobWords * m_posedRows.JobCapacity)));
        foreach (var row in m_posedRows.Rows) {
            var (place, count, bent) = m_posedRows.LayoutOf(row: row);

            if (bent || (count <= 0)) { continue; }
            if ((filter is not null) && !IdentityOf(row: row).Contains(comparisonType: StringComparison.Ordinal, value: filter)) { continue; }
            if ((places + count) > PoseAuditMostPlaces) { break; }
            audit.Rows.Add(item: new PoseAuditRow(Row: row, Place: place, Count: count, Offset: places, Placed: ArrayCapacity.ElementOr(array: m_poseRowPlaced, fallback: -1L, index: row)));
            places += count;
            for (var vertex = 0u; (vertex < ((uint)count)); vertex += SdfMeshPosed.GroupSize) {
                if (((jobs + 1) * SdfMeshPosed.JobWords) > m_poseCheckJobWords.Length) { break; }

                var at = (jobs * SdfMeshPosed.JobWords);

                m_poseCheckJobWords[at] = ((uint)row);
                m_poseCheckJobWords[(at + 1)] = vertex;
                m_poseCheckJobWords[(at + 2)] = Math.Min(val1: SdfMeshPosed.GroupSize, val2: (((uint)count) - vertex));
                m_poseCheckJobWords[(at + 3)] = (place + vertex);
                jobs++;
            }
        }
        audit.Places = places;
        if ((jobs == 0) || (m_poseCheckHeader < 0)) { return; }

        var jobWord = (((m_poseCheckHeader + PoseHeaderWords) + SdfMeshPosed.FlowWords) + (4 * m_poseSets));
        Span<uint> header = [((uint)jobs), ((uint)jobWord)];

        _ = m_poseTableRegion.Write(offset: (((long)jobWord) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: m_poseCheckJobWords.AsSpan(length: (jobs * SdfMeshPosed.JobWords), start: 0)));
        _ = m_poseTableRegion.Write(offset: (((long)m_poseCheckHeader) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: header));
        audit.CheckJobs = jobs;
        audit.CheckHeader = m_poseCheckHeader;
    }
    // Lays the check block past the posing's jobs while armed: its header, the flow with the check bit on the stamp
    // word, and the sets' rows; the words it holds, zero while disarmed.
    private int LayPoseCheck(int jobEnd, int sets, ReadOnlySpan<uint> setWords) {
        if (!PoseAuditArmed) {
            m_poseCheckHeader = -1;
            return 0;
        }
        m_poseCheckHeader = jobEnd;
        return (((PoseHeaderWords + SdfMeshPosed.FlowWords) + (4 * sets)) + ((int)(SdfMeshPosed.JobWords * m_posedRows.JobCapacity)));
    }
    private void WritePoseCheckLay(ReadOnlySpan<uint> setWords) {
        if (m_poseCheckHeader < 0) { return; }

        Span<uint> flow = stackalloc uint[SdfMeshPosed.FlowWords];

        m_poseFlowWords.AsSpan().CopyTo(destination: flow);
        // The check stamps its own area, a stride past the posing's stamps, so they keep the row and upload that posed.
        flow[SdfMeshPosed.StampBaseWord] = ((flow[SdfMeshPosed.StampBaseWord] == 0u) ? 0u : (flow[SdfMeshPosed.StampBaseWord] + m_posedVertices));
        flow[(SdfMeshPosed.StampBaseWord + 1)] |= 0x80000000u;

        Span<uint> empty = [0u, 0u];

        _ = m_poseTableRegion.Write(offset: (((long)m_poseCheckHeader) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: empty));
        _ = m_poseTableRegion.Write(offset: (((long)(m_poseCheckHeader + PoseHeaderWords)) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: ((ReadOnlySpan<uint>)flow)));
        _ = m_poseTableRegion.Write(offset: (((long)((m_poseCheckHeader + PoseHeaderWords) + SdfMeshPosed.FlowWords)) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: setWords));
    }
    // Records the check: the pose kernel in its check mode over the check block's jobs, through the slot's pose kernel set
    // (written already: a set an earlier upload used is not written again), stamping each audited place with its row and
    // how far its stored vertex lies from one posed now.
    private void RecordPoseCheck(PoseAuditSlot audit, nint commandBuffer, int slot, bool writeSet) {
        if ((audit.CheckJobs == 0) || !m_pipelines.IsBuilt(kernel: SdfKernel.MeshPose)) { return; }

        var pipeline = Pipeline(kernel: SdfKernel.MeshPose);

        if (writeSet) { _ = PoseKernelSet(pipeline: pipeline, slot: slot); }
        if (m_poseKernelSets[slot] == 0) { return; }
        var posed = m_posed[audit.Physical].Buffer!;
        var recorder = m_gpu.Recorder;
        var jobs = ((uint)audit.CheckJobs);

        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite | GpuAccess.TransferRead, sourceStageMask: TableReaders | GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: m_poseKernelSets[slot],
            group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: ((uint)audit.CheckHeader),
            groupCountX: Math.Min(val1: jobs, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow), groupCountY: jobs.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupsPerRow));
    }
    // Copies the audited rows' stamps, their places of the first set, from a posed buffer into a readback, one run a row,
    // and hands the buffer back to its readers.
    private void CopyPoseStamps(PoseAuditSlot audit, nint commandBuffer, GpuFittedBuffer destination, bool check = false) {
        var stampBase = ((audit.StampBase == 0u) ? 0UL : (((ulong)audit.StampBase) + (check ? (ulong)audit.Stride : 0UL)));

        if ((audit.Places == 0L) || (stampBase == 0UL)) { return; }

        var posed = m_posed[audit.Physical].Buffer!;
        var pairBytes = (2UL * sizeof(uint));

        _ = destination.Fit(bytes: (((ulong)audit.Places) * pairBytes));

        var readback = destination.Buffer!;

        m_gpu.Recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
        foreach (var run in audit.Rows) {
            m_gpu.Recorder.CopyBuffer(commandBufferHandle: commandBuffer, sourceBufferHandle: posed.BufferHandle, destinationBufferHandle: readback.BufferHandle,
                sizeBytes: (((ulong)run.Count) * pairBytes), sourceOffsetBytes: ((stampBase + run.Place) * pairBytes), destinationOffsetBytes: (((ulong)run.Offset) * pairBytes));
        }
        m_gpu.Recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: readback.BufferHandle,
            sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.HostRead, destinationStageMask: GpuStage.Host);
        m_gpu.Recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: TableReaders);
    }
    // After the upload's posing: the stamps as posed, then the check right after posing (point A) and its stamps.
    private void RecordPoseStampAudit(PoseAuditSlot audit, nint commandBuffer, int slot) {
        audit.Physical = m_posedRing.PhysicalOf(slot: slot);
        audit.StampBase = m_poseFlowWords[SdfMeshPosed.StampBaseWord];
        audit.CheckedAfterViews = false;

        var posed = m_posed[audit.Physical].Buffer;
        var pairBytes = (2UL * sizeof(uint));

        audit.Stride = m_posedVertices;
        if ((posed is null) || (((((ulong)audit.StampBase) + (2UL * m_posedVertices)) * pairBytes) > posed.SizeBytes)) {
            audit.Rows.Clear();
            audit.Places = 0L;
            audit.CheckJobs = 0;
            return;
        }
        CopyPoseStamps(audit: audit, commandBuffer: commandBuffer, destination: audit.Stamps);
        RecordPoseCheck(audit: audit, commandBuffer: commandBuffer, slot: slot, writeSet: true);
        if (audit.CheckJobs > 0) { CopyPoseStamps(audit: audit, check: true, commandBuffer: commandBuffer, destination: audit.CheckAfterPosing); }
    }
    // At the start of the next upload, which follows the previous frame's views on the queue and precedes every write
    // this upload makes: the check of the previous slot's audited places (point B) and its stamps.
    private void RecordPoseCheckAfterViews(nint commandBuffer, int previousSlot) {
        if (!PoseAuditArmed || (m_poseAudits[previousSlot] is not { Recorded: true, CheckJobs: > 0 } audit)) { return; }
        RecordPoseCheck(audit: audit, commandBuffer: commandBuffer, slot: previousSlot, writeSet: false);
        CopyPoseStamps(audit: audit, check: true, commandBuffer: commandBuffer, destination: audit.CheckAfterViews);
        audit.CheckedAfterViews = true;
    }
    // Notes that the slot's upload reached publication, so its copies will complete.
    private void PublishPoseAudit(int slot) {
        if (m_poseAudits[slot] is { Recorded: true } audit) { audit.Published = true; }
    }
    // Compares a slot's published copies once its upload's fence has been waited (the slot's next upload opens after
    // it), and forgets them either way.
    private void CompletePoseAudit(int slot) {
        if (m_poseAudits[slot] is not { Recorded: true } audit) { return; }
        audit.Recorded = false;
        if (!audit.Published || (audit.Table.Buffer is not IGpuReadbackBuffer table)) { return; }

        var listed = new StringBuilder();
        var found = 0;
        var tableWords = CompareTable(audit: audit, found: ref found, listed: listed, table: table);

        var (places, foreign, unwritten, older) = CompareStamps(audit: audit, found: ref found, listed: listed);
        var (ageMax, aged) = StampAges(audit: audit);
        var (moved, firstMoved) = CompareInputs(audit: audit);
        var afterPosing = CompareCheck(audit: audit, check: audit.CheckAfterPosing, point: "after-posing", listed: listed, found: ref found);
        var afterViews = (audit.CheckedAfterViews ? CompareCheck(audit: audit, check: audit.CheckAfterViews, point: "after-views", listed: listed, found: ref found) : default);

        if (firstMoved is not null) { found++; _ = listed.Insert(index: 0, value: firstMoved); }

        lock (m_poseAudits) {
            m_poseAuditCounts.Uploads++;
            m_poseAuditCounts.TableWords += tableWords;
            m_poseAuditCounts.Places += places;
            m_poseAuditCounts.Foreign += foreign;
            m_poseAuditCounts.Unwritten += unwritten;
            m_poseAuditCounts.OlderLayout += older;
            m_poseAuditCounts.Rows += audit.Rows.Count;
            m_poseAuditCounts.AgeMax = Math.Max(val1: m_poseAuditCounts.AgeMax, val2: ageMax);
            m_poseAuditCounts.Aged += aged;
            m_poseAuditCounts.InputsMoved += moved;
            m_poseAuditCounts.CheckJobs += audit.CheckJobs;
            m_poseAuditCounts.CheckedAfterPosing += afterPosing.Places;
            m_poseAuditCounts.OffAfterPosing += afterPosing.Off;
            m_poseAuditCounts.CheckedAfterViews += afterViews.Places;
            m_poseAuditCounts.OffAfterViews += afterViews.Off;
            m_poseAuditCounts.WorstOff = Math.Max(val1: m_poseAuditCounts.WorstOff, val2: Math.Max(val1: afterPosing.Worst, val2: afterViews.Worst));
            if (found == 0) { return; }
            m_poseAuditCounts.Findings++;
            m_poseAuditLatest = string.Create(provider: CultureInfo.InvariantCulture, handler: $"upload {audit.Upload} slot {slot}: {listed}");
        }
    }
    // The table words the device held that the frame thread did not lay (the header and flow, the upload's own, aside).
    private static long CompareTable(PoseAuditSlot audit, IGpuReadbackBuffer table, StringBuilder listed, ref int found) {
        ArrayCapacity.EnsureLength(array: ref audit.Read, required: audit.Words);

        var read = audit.Read.AsSpan(length: audit.Words, start: 0);
        var expected = audit.Expected.AsSpan(length: audit.Words, start: 0);
        var mismatched = 0L;

        table.Read(destination: MemoryMarshal.AsBytes(span: read));
        for (var word = 0; (word < audit.Words); word++) {
            if ((word >= audit.Header) && (word < audit.SetWord)) { continue; }
            if (read[word] == expected[word]) { continue; }
            mismatched++;
            if (found++ < PoseAuditListed) {
                _ = listed.Append(provider: CultureInfo.InvariantCulture, handler: $"table {((word < audit.Header) ? "row" : "set-word")}={((word < audit.Header) ? word : (word - audit.SetWord))} device={read[word]:x} laid={expected[word]:x}; ");
            }
        }
        return mismatched;
    }
    // Each audited row's places: stamped by another row (foreign), by nothing (unwritten), or by the row itself at an
    // upload before it took its place (older layout).
    private (long Places, long Foreign, long Unwritten, long Older) CompareStamps(PoseAuditSlot audit, StringBuilder listed, ref int found) {
        if ((audit.Rows.Count == 0) || (audit.Stamps.Buffer is not IGpuReadbackBuffer stamps)) { return default; }
        ArrayCapacity.EnsureLength(array: ref audit.StampWords, required: ((int)(2L * audit.Places)));

        var words = audit.StampWords.AsSpan(length: ((int)(2L * audit.Places)), start: 0);

        var (foreign, unwritten, older) = (0L, 0L, 0L);

        stamps.Read(destination: MemoryMarshal.AsBytes(span: words));
        foreach (var run in audit.Rows) {
            for (var vertex = 0; (vertex < run.Count); vertex++) {
                var at = ((int)(2L * (run.Offset + vertex)));

                var (row, upload) = (words[at], words[(at + 1)]);

                if ((row == ((uint)run.Row)) && (upload >= ((uint)Math.Max(val1: 0L, val2: run.Placed)))) { continue; }

                var kind = (((row == 0u) && (upload == 0u) && (run.Row != 0)) ? "unwritten" : ((row != ((uint)run.Row)) ? "foreign" : "older-layout"));

                if (kind == "unwritten") { unwritten++; } else if (kind == "foreign") { foreign++; } else { older++; }
                if (found++ < PoseAuditListed) {
                    _ = listed.Append(provider: CultureInfo.InvariantCulture,
                        handler: $"{kind} row={run.Row} ({IdentityOf(row: run.Row)}) place={run.Place}+{vertex} of {run.Count} placed-upload={run.Placed} stamp-row={row} ({IdentityOf(row: ((int)row))}) stamp-upload={upload}; ");
                }
            }
        }
        return (audit.Places, foreign, unwritten, older);
    }
    // A check's stamps: each audited place's row (its own, or the place was not checked) and how far its stored vertex lay
    // from one posed at the check; the places farther than the tolerance, and the farthest.
    private (long Places, long Off, float Worst) CompareCheck(PoseAuditSlot audit, GpuFittedBuffer check, string point, StringBuilder listed, ref int found) {
        if ((audit.CheckJobs == 0) || (audit.Rows.Count == 0) || (check.Buffer is not IGpuReadbackBuffer readback)) { return default; }
        ArrayCapacity.EnsureLength(array: ref audit.StampWords, required: ((int)(2L * audit.Places)));

        var words = audit.StampWords.AsSpan(length: ((int)(2L * audit.Places)), start: 0);

        var (off, worst, places) = (0L, 0f, 0L);

        readback.Read(destination: MemoryMarshal.AsBytes(span: words));
        foreach (var run in audit.Rows) {
            for (var vertex = 0; (vertex < run.Count); vertex++) {
                var at = ((int)(2L * (run.Offset + vertex)));

                if (words[at] != ((uint)run.Row)) { continue; }
                places++;

                var distance = BitConverter.UInt32BitsToSingle(value: words[(at + 1)]);

                if (!(distance <= PoseCheckTolerance)) {
                    off++;
                    worst = (float.IsFinite(f: distance) ? Math.Max(val1: worst, val2: distance) : float.PositiveInfinity);
                    if (found++ < PoseAuditListed) {
                        _ = listed.Append(provider: CultureInfo.InvariantCulture,
                            handler: $"off-{point} row={run.Row} ({IdentityOf(row: run.Row)}) place={run.Place}+{vertex} of {run.Count} off={distance}; ");
                    }
                }
            }
        }
        return (places, off, worst);
    }
    // The oldest stamp among the audited places, in uploads before the audited one, and how many are older than two.
    private static (long Max, long Aged) StampAges(PoseAuditSlot audit) {
        if (audit.Rows.Count == 0) { return default; }

        var words = audit.StampWords.AsSpan(length: ((int)(2L * audit.Places)), start: 0);

        var (max, aged) = (0L, 0L);

        for (var at = 1; (at < words.Length); at += 2) {
            var age = (((long)((uint)audit.Upload)) - words[at]);

            max = Math.Max(val1: max, val2: age);
            if (age > 2L) { aged++; }
        }
        return (max, aged);
    }
    // The audited rows' places, row:place:count:identity, from a slot's latest planned audit, so a pick's draw row can be
    // matched to its posed place.
    private string AuditedPlaces() {
        var text = new StringBuilder();

        foreach (var audit in m_poseAudits) {
            if (audit is null) { continue; }
            foreach (var run in audit.Rows) { _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"{run.Row}:{run.Place}:{run.Count}:{IdentityOf(row: run.Row).Replace(newChar: '_', oldChar: ' ')},"); }
            break;
        }
        return text.ToString();
    }
    // The first posed rows' identities and types, for a report.
    private string SampleIdentities() {
        var rows = m_posedRows.Rows;
        var sample = new StringBuilder();

        for (var index = 0; (index < Math.Min(val1: 3, val2: rows.Length)); index++) {
            var row = rows[index];

            _ = sample.Append(provider: CultureInfo.InvariantCulture, handler: $"[{row}:{IdentityOf(row: row)}]");
        }
        return sample.ToString();
    }
    // A staged row's draw identity, for a report: a baked group's selector (as world.residency groups names it), and
    // whether a displacement moves it.
    private string IdentityOf(int row) {
        var identity = ((((uint)row) < ((uint)m_stagedCount)) ? m_stagedDraws[row].Identity : null);

        return identity switch {
            SdfMeshBakeGroup group => string.Create(provider: CultureInfo.InvariantCulture, handler: $"group {group.Selector}{((group.Displacement is null) ? string.Empty : " displaced")}"),
            null => "unstaged",
            _ => (identity.ToString() ?? "none"),
        };
    }
    // Releases the audit's readbacks with the tables.
    private void DisposePoseAudits() {
        for (var slot = 0; (slot < m_poseAudits.Length); slot++) {
            m_poseAudits[slot]?.Table.Dispose();
            m_poseAudits[slot]?.Stamps.Dispose();
            m_poseAudits[slot]?.CheckAfterPosing.Dispose();
            m_poseAudits[slot]?.CheckAfterViews.Dispose();
            m_poseAudits[slot] = null;
        }
    }

    private struct PoseAuditCounts {
        public long Uploads;
        public long TableWords;
        public long Places;
        public long Foreign;
        public long Unwritten;
        public long OlderLayout;
        public long Findings;
        public long Rows;
        public long AgeMax;
        public long Aged;
        public long InputsMoved;
        public long CheckJobs;
        public long CheckedAfterPosing;
        public long OffAfterPosing;
        public long CheckedAfterViews;
        public long OffAfterViews;
        public float WorstOff;
    }
    private readonly record struct PoseAuditRow(int Row, uint Place, int Count, long Offset, long Placed);
    private sealed class PoseAuditSlot(GpuFittedBuffer table, GpuFittedBuffer stamps, GpuFittedBuffer checkAfterPosing, GpuFittedBuffer checkAfterViews) {
        public GpuFittedBuffer Table { get; } = table;
        public GpuFittedBuffer Stamps { get; } = stamps;
        public GpuFittedBuffer CheckAfterPosing { get; } = checkAfterPosing;
        public GpuFittedBuffer CheckAfterViews { get; } = checkAfterViews;

        public int CheckJobs;
        public int CheckHeader;
        public uint StampBase;
        public uint Stride;
        public bool CheckedAfterViews;

        public List<PoseAuditRow> Rows { get; } = [];
        public uint[] Expected = [];
        public uint[] Read = [];
        public uint[] StampWords = [];

        public long Places;
        public int Physical;
        public int Header;
        public int SetWord;
        public int Words;
        public ulong Upload;
        public bool Recorded;
        public bool Published;
    }
}
