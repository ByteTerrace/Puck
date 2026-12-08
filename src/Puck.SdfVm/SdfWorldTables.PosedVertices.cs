using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The posed vertices (SdfMeshPosed): every posed draw's vertices (a draw whose record skins or displaces its mesh) under
// the frame's transforms, and every bent draw's lean, which each upload poses once a pose set into its ring slot's buffer
// (passes/sdf-mesh-pose.comp.hlsl) ahead of its shadows and of every view that binds the slot, so a raster stage or a
// shaded pixel fetches a posed draw's vertex or a bent draw's lean (sdfMeshWorldVertexOf) instead of skinning,
// displacing or sampling a flow itself, three times a pixel and once a glass layer.
//
// Invariant: a view reads the vertices posed from the transforms, draw records and overlay it reads itself. The posed
// vertices, the transforms and the records are one ring slot's, written by one upload (the pose table and the records
// by one pack, which the upload's copies carry before the kernel runs); and a view's pass block names the set posed
// through its own overlay (SdfPoseOverlay.SetOf over the packed frame's views, which the pose table's set rows and the
// frame block's poseOverlay.w both answer from). A rigid draw's pose table word is SDF_MESH_UNPOSED and its readers place
// its vertices themselves, so the upload poses only what deforms. An upload poses a ring slot only when what the kernel
// reads moved since the slot's vertices were last posed (SdfPoseStanding); otherwise they already hold the result.
public sealed partial class SdfWorldTables {
    private const int PoseTableRegionIndex = 15;

    // Each staged row the pose kernel poses, with its mesh's vertex count, and the rows in staged order, whose runs lie
    // in that order in every set.
    private readonly Dictionary<int, PosedRow> m_posedRows = [];
    private readonly List<int> m_posedOrder = [];
    // One more each time a posed row, its slots or a transform one reads moved (NotePoseSlotMoves), the revision the pose
    // stamp folds in place of the whole transform table's.
    private ulong m_poseSlotRevision;
    // One more each time a posed row's record words changed or a row began to be posed (NotePosedRow).
    private ulong m_poseRecordRevision;

    // A posed row's vertex count and the slots the kernel reads for it (PoseSlotsOf; a zero count names none). A bent row
    // poses one lean in place of its vertices (SdfMeshPosed.BendFlag).
    private readonly record struct PosedRow(int Vertices, int FirstSlot, int SlotCount, bool Bent = false);
    // The pose table as the next write sends it, and what it was laid out for: the staged draws, the jobs, the vertices
    // one set holds and the sets; whether a row's posed run changed since.
    private uint[] m_poseTableWords = [];
    private int m_posedDraws = -1;
    private uint m_poseJobs;
    private uint m_posedVertices;
    private int m_poseSets = 1;
    private bool m_posedOwed = true;
    // The pose table's region, the posed vertices' buffers and the pose kernel's set of each ring slot. The buffers are
    // shared while the posed vertices stand: the ring decides which holds which inputs and which each slot reads, and the
    // second is allocated at the first change and released once they have stood for PoseSharedFrames.
    private readonly GpuRegion m_poseTableRegion;
    private readonly GpuFittedBuffer[] m_posed = new GpuFittedBuffer[FrameRingSize];
    private readonly GpuStandingRing<SdfPoseStanding> m_posedRing = new(slots: FrameRingSize);
    private readonly nint[] m_poseKernelSets = new nint[FrameRingSize];
    // The unique value a stamp takes while the store owes copies of standing meshes' words, so none equals another.
    private long m_poseMovingSerial;
    private readonly IGpuBuffer?[][] m_poseKernelBound =[.. Enumerable.Range(start: 0, count: FrameRingSize).Select(selector: static _ => new IGpuBuffer?[MeshSetBuffers])];

    /// <summary>Gets the frames the posed vertices stand for before the second buffer is released: about a second at 60 Hz,
    /// longer than a held-rate pose step, so a body stepping at a reduced rate does not allocate and release at each
    /// step.</summary>
    public const int PoseSharedFrames = 60;

    // The buffer a ring slot's views and the pose kernel read: the posed vertices the ring bound the slot to.
    private IGpuBuffer PosedBufferOf(int slot) => m_posed[m_posedRing.PhysicalOf(slot: slot)].Buffer!;

    // The inputs the pose kernel reads now, which a buffer holds the vertices of or does not. While the store owes the
    // copies that move standing meshes' words, a record may name words not yet written, so the stamp takes a value no
    // other holds; a mesh landing elsewhere in the store writes no word a posed draw reads.
    private SdfPoseStanding PoseInputs(IGpuComputePipeline? pipeline) => new(
        Draws: ((uint)m_posedDraws),
        Moving: (m_meshStore.OwesStandingCopies ? Interlocked.Increment(location: ref m_poseMovingSerial) : 0L),
        Pipeline: (pipeline?.Handle ?? 0),
        Program: m_programRevision,
        Records: m_poseRecordRevision,
        Sampled: m_displacementRevision,
        Sets: m_poseSets,
        Store: m_meshStore.Buffer,
        Table: m_poseTableRegion.ContentRevision,
        Transforms: m_poseSlotRevision
    );

    /// <summary>Gets the most pose sets a frame's views may read: the shared rows' and one a distinct pose overlay, each
    /// named by the bits of the pose kernel's pushed index above the draws (<see cref="SdfKernelInterfaces.MeshLevelShift"/>).</summary>
    public const int MostPoseSets = (1 << (32 - SdfKernelInterfaces.MeshLevelShift));

    /// <summary>Gets the vertices one pose set holds: every posed draw's (<see cref="SdfMeshPosed"/>) as the latest staging
    /// laid them out. Read on the frame thread.</summary>
    public uint PosedVertices => m_posedVertices;

    // The bytes a ring slot's posed vertices hold for the sets and vertices laid out: at least one vertex, so every set
    // that binds them binds a buffer.
    private static ulong PosedBytes(int sets, uint vertices) =>
        (((ulong)Math.Max(val1: 1L, val2: ((long)sets) * vertices)) * (SdfMeshPosed.VertexWords * sizeof(uint)));

    // Whether a staged record is posed: live (not absent), and skinning or displacing its mesh, the two deformations the
    // pose kernel runs (sdfMeshDeformedVertexOf), or bending it, whose lean the kernel samples (sdfMeshBendOf).
    private static bool Live(ReadOnlySpan<uint> record) => ((record[SdfMeshRecord.SelectionWord + 3] & SdfMeshRecord.AbsentFlag) == 0u);
    private static bool Deformed(ReadOnlySpan<uint> record) =>
        (((record[SdfMeshRecord.FlagsWord] & SdfMeshRecord.SkinFlag) != 0u) || (record[SdfMeshRecord.DisplacementWord] != SdfFrameSampled.None));
    private static bool Bent(ReadOnlySpan<uint> record) => ((record[SdfMeshRecord.FlagsWord] & SdfMeshRecord.BendFlag) != 0u);

    // Notes a staged row's record: a row that starts or stops being posed, or whose mesh's vertex count changed, owes the
    // layout again, and a posed row whose record words changed moves the revision the pose stamp folds for the records
    // (a record no posed draw owns, a body's matrix, leaves the posed vertices standing).
    private void NotePosedRow(int row, ReadOnlySpan<uint> record, in SdfMeshDraw draw, bool recordChanged) {
        var mesh = draw.Mesh;
        var live = ((mesh is not null) && Live(record: record));
        var deformed = (live && Deformed(record: record));
        var bent = (live && !deformed && Bent(record: record));
        var held = m_posedRows.TryGetValue(key: row, value: out var before);

        if (deformed || bent) {
            var (first, count) = PoseSlotsOf(draw: in draw);
            var now = new PosedRow(Vertices: (bent ? 1 : mesh!.VertexCount), FirstSlot: first, SlotCount: count, Bent: bent);

            if (!held || (before.Vertices != now.Vertices) || (before.Bent != now.Bent)) { m_posedOwed = true; }
            if (!held || (before != now)) { m_posedRows[row] = now; }
            if (recordChanged || !held) { m_poseRecordRevision++; }
        } else if (held) {
            ForgetPosedRow(row: row);
        }
    }
    private void ForgetPosedRow(int row) {
        if (m_posedRows.Remove(key: row)) { m_posedOwed = true; }
    }

    // The dynamic-transform slots the pose kernel reads for a posed draw: a skinned draw's root and members, a draw riding
    // its frame slot's one row, and none for a draw placed by its record's matrix, which a displacement alone deforms.
    private static (int First, int Count) PoseSlotsOf(in SdfMeshDraw draw) => ((draw.Mesh is { Members.IsEmpty: false })
        ? SkinSlotsOf(draw: in draw)
        : ((draw.FrameSlot is >= 0 and { } slot) ? (slot, 1) : (0, 0)));

    // Moves the revision the pose stamp folds for the transforms when a row the frame's packs changed, or a view's overlay
    // row that replaces one, is a slot some posed draw reads: a transform no posed draw reads (a body breathing across the
    // room) leaves the posed vertices standing. A previous table seeded whole names no row, so it moves it.
    private void NotePoseSlotMoves() {
        if (m_posedRows.Count == 0) { return; }

        var moved = (m_seedDynamicHistory || m_overlaysChanged);

        if (!moved) {
            foreach (var row in m_posedRows.Values) {
                if ((row.SlotCount > 0) && SkinSlotsMoved(count: row.SlotCount, first: row.FirstSlot)) { moved = true; break; }
            }
        }
        if (moved) { m_poseSlotRevision++; }
    }

    // Lays the posed vertices out for a staging, on the frame thread: when a row's run or the staged draws changed, each
    // posed row's run in staged order and the pose table's draw words and jobs; on every staging, the frame's sets' rows
    // (SdfPoseOverlay.SetOf). The region owes only the words that differ, and each ring slot's posed vertices grow to hold
    // every set.
    private void LayPosedVertices(SdfFrame frame) {
        var draws = (int)m_meshDrawCount;
        var sets = SdfPoseOverlay.SetCount(views: frame.Views);
        var laid = (m_posedOwed || (draws != m_posedDraws));

        if (laid) {
            m_posedOrder.Clear();
            m_posedOrder.AddRange(collection: m_posedRows.Keys);
            m_posedOrder.Sort();

            var jobs = 0L;
            var vertices = 0L;
            var bentRun = 0u;
            var lastBent = -2;

            foreach (var row in m_posedOrder) {
                var posed = m_posedRows[row];

                if (posed.Bent) {
                    // Consecutive bent rows share a job, up to a group of them.
                    if ((row != (lastBent + 1)) || (bentRun == SdfMeshPosed.GroupSize)) { jobs++; bentRun = 0u; }
                    bentRun++;
                    lastBent = row;
                } else {
                    jobs += ((posed.Vertices + (SdfMeshPosed.GroupSize - 1L)) / SdfMeshPosed.GroupSize);
                    lastBent = -2;
                }
                vertices += posed.Vertices;
            }

            m_poseJobs = checked((uint)jobs);
            m_posedVertices = checked((uint)vertices);
            m_posedDraws = draws;
            m_posedOwed = false;
        }

        // The words every staging writes: the flow the leans are posed under, then the sets' rows.
        var flowRow = (draws + 1 + (SdfMeshPosed.JobWords * (int)m_poseJobs));
        var setRows = (flowRow + SdfMeshPosed.FlowWords);
        var words = (setRows + (4 * sets));

        ArrayCapacity.EnsureLength(ref m_poseTableWords, words);

        var table = m_poseTableWords.AsSpan(length: words, start: 0);

        if (laid) {
            table[..draws].Fill(value: SdfMeshPosed.Unposed);
            table[draws] = m_poseJobs;

            var job = (draws + 1);
            var first = 0u;
            var bentJob = -1;
            var lastBent = -2;

            foreach (var row in m_posedOrder) {
                var posed = m_posedRows[row];
                var count = (uint)posed.Vertices;

                if (posed.Bent) {
                    table[row] = (first | SdfMeshPosed.BendFlag);
                    if ((row == (lastBent + 1)) && (bentJob >= 0) && (table[bentJob + 2] < SdfMeshPosed.GroupSize)) {
                        table[bentJob + 2]++;
                    } else {
                        bentJob = job;
                        table[job] = (uint)row;
                        table[job + 1] = SdfMeshPosed.BendJob;
                        table[job + 2] = 1u;
                        table[job + 3] = first;
                        job += SdfMeshPosed.JobWords;
                    }
                    lastBent = row;
                    first++;
                    continue;
                }
                table[row] = first;
                lastBent = -2;
                for (var vertex = 0u; (vertex < count); vertex += SdfMeshPosed.GroupSize) {
                    table[job] = (uint)row;
                    table[job + 1] = vertex;
                    table[job + 2] = Math.Min(val1: SdfMeshPosed.GroupSize, val2: (count - vertex));
                    table[job + 3] = (first + vertex);
                    job += SdfMeshPosed.JobWords;
                }
                first += count;
            }
        }
        // The flow the leans are posed under: the frame's while any draw bends (SdfFrame.HasMeshBend), else zero, which
        // stands from staging to staging.
        var (clock, lanes) = (frame.HasMeshBend ? (SdfFrameBlock.FlowClockOf(frame: frame), SdfFrameBlock.WorldLanesOf(frame: frame)) : default);

        table[flowRow] = BitConverter.SingleToUInt32Bits(value: clock);
        table[flowRow + 1] = BitConverter.SingleToUInt32Bits(value: lanes.X);
        table[flowRow + 2] = BitConverter.SingleToUInt32Bits(value: lanes.Y);
        table[flowRow + 3] = BitConverter.SingleToUInt32Bits(value: lanes.Z);
        table[flowRow + 4] = BitConverter.SingleToUInt32Bits(value: lanes.W);
        table.Slice(start: (flowRow + 5), length: (SdfMeshPosed.FlowWords - 5)).Clear();
        for (var set = 0; (set < sets); set++) {
            var overlay = SdfPoseOverlay.OverlayOf(views: frame.Views, set: set);
            var row = (setRows + (4 * set));

            table[row] = (uint)overlay.FirstSlot;
            table[row + 1] = (uint)overlay.SlotCount;
            table[row + 2] = (uint)overlay.OverlaySlot;
            table[row + 3] = ((uint)set * m_posedVertices);
        }

        if ((((long)words) * sizeof(uint)) > m_poseTableRegion.ByteCount) {
            var grown = GpuCapacity.Grown(current: (m_poseTableRegion.ByteCount / sizeof(uint)), required: words, ceiling: (m_poseTableRegion.MostBytes / sizeof(uint)), divisor: 2);

            m_retired.Reserve();
            Retire(replaced: m_poseTableRegion.Grow(byteCount: (grown * sizeof(uint))), carryingRegion: m_poseTableRegion);
            m_bindingRevision++;
        }
        _ = (laid
            ? m_poseTableRegion.Write(offset: 0, bytes: MemoryMarshal.AsBytes(span: table))
            : m_poseTableRegion.Write(offset: (((long)flowRow) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: table[flowRow..])));
        m_poseSets = sets;

        var posedBytes = PosedBytes(sets: sets, vertices: m_posedVertices);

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

    // The second buffer is allocated when the posed vertices are due to be written and every buffer is read, so the write
    // lands where no frame in flight reads; it is released once they have stood for PoseSharedFrames and no slot reads it.
    private void PlacePosedBuffers(ulong posedBytes) {
        var inputs = PoseInputs(pipeline: (m_pipelines.IsBuilt(kernel: SdfKernel.MeshPose) ? Pipeline(kernel: SdfKernel.MeshPose) : null));

        m_posedRing.Frame(inputs: inputs);
        if (m_posedVertices == 0u) { return; }
        if (m_posedRing.SpareWanted(inputs: inputs) is (>= 0 and var wanted)) {
            m_retired.Reserve(count: FrameRingSize);
            _ = m_posed[wanted].Fit(bytes: posedBytes);
            m_posedRing.Allocated(physical: wanted);
            m_bindingRevision++;
        } else if (m_posedRing.SpareDue(frames: PoseSharedFrames) is (>= 0 and var spare)) {
            m_retired.Reserve(count: FrameRingSize);
            m_posed[spare].Release();
            m_posedRing.Released(physical: spare);
            m_bindingRevision++;
        }
    }

    // Records the open upload's posing into its ring slot's posed vertices: one dispatch a set, a group a job, after the
    // region copies hand the pose table, the records and the transforms to the kernel and before the shadows' vertex
    // stages read the result. Every earlier reader of the slot's buffer finished before the upload opened (OpenUpload
    // waited its fence), so the first barrier orders nothing but the kernel's writes after them.
    private void RecordPosing(nint commandBuffer, int slot) {
        m_posedRing.Abandon(slot: slot);
        if ((m_posedVertices == 0u) || !m_pipelines.IsBuilt(kernel: SdfKernel.MeshPose)) {
            m_work.SkipPass(pass: PosePass);
            return;
        }

        var pipeline = Pipeline(kernel: SdfKernel.MeshPose);
        var reads = PoseInputs(pipeline: pipeline);
        var hadContent = m_posedRing.TryContentOf(physical: m_posedRing.PhysicalOf(slot: slot), inputs: out var held);
        var plan = m_posedRing.Plan(slot: slot, inputs: reads);

        // A slot that reads another buffer than it did binds it in its sets.
        if (plan.Rebound) { m_bindingRevision++; }
        if (!plan.Dispatch) {
            m_work.SkipPass(pass: PosePass);
            SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.PoseStood, amount: m_poseSets);
            return;
        }
        m_work.EnterPass(pass: PosePass);
        SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.PoseDispatches, amount: m_poseSets);
        if (reads.Moving != 0L) { m_cadenceMoves.Note(input: "pose.moving"); }
        else if (hadContent) { reads.NoteMoves(held: in held, moves: m_cadenceMoves); }
        else { m_cadenceMoves.Note(input: "pose.first"); }

        var posed = PosedBufferOf(slot: slot);
        var recorder = m_gpu.Recorder;
        var set = PoseKernelSet(pipeline: pipeline, slot: slot);
        var rows = (uint)m_poseJobs.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupsPerRow);

        recorder.BeginDebugGroup(commandBufferHandle: commandBuffer, label: "pose");
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: posed.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: TableReaders,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: set,
            group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
        for (var poseSet = 0; (poseSet < m_poseSets); poseSet++) {
            recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle,
                index: (((uint)m_posedDraws) | (((uint)poseSet) << SdfKernelInterfaces.MeshLevelShift)),
                groupCountX: Math.Min(val1: m_poseJobs, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow), groupCountY: rows);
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
            m_poseKernelSets[slot] = m_bindings.AllocateSet(
                descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)],
                name: NameOf(detail: "pose group", index: slot, part: "tables"),
                poolHandle: m_pool
            );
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

    /// <summary>Describes the posed vertices for <c>world.residency</c>: the posed draws, the vertices one pose set holds,
    /// the sets the latest frame's views read, the pose kernel's jobs, the bytes the allocated buffers hold, how many are
    /// allocated (one while every slot shares the posed vertices, two from a change until they have stood for
    /// <see cref="PoseSharedFrames"/>), the frames they have stood, and the draws and vertices of each kind of posing: a
    /// skin's members, a draw riding its slot, a draw a displacement alone deforms, and a bent draw's one lean.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribePosedVertices() {
        var (skinned, skinnedVertices, ridden, riddenVertices, displaced, displacedVertices, bent) = (0, 0L, 0, 0L, 0, 0L, 0);

        foreach (var (row, posed) in m_posedRows) {
            if (posed.Bent) { bent++; continue; }
            if ((row < m_stagedDraws.Length) && (m_stagedDraws[row].Mesh is { Members.IsEmpty: false })) { skinned++; skinnedVertices += posed.Vertices; }
            else if (posed.SlotCount > 0) { ridden++; riddenVertices += posed.Vertices; }
            else { displaced++; displacedVertices += posed.Vertices; }
        }
        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"posed draws={m_posedRows.Count} vertices={m_posedVertices} sets={m_poseSets} jobs={m_poseJobs} bytes={PosedBufferBytes} buffers={m_posedRing.AllocatedCount} standing={m_posedRing.Standing} ({SdfMeshPosed.VertexWords * sizeof(uint)} bytes a vertex a set) kinds=[skinned:{skinned}/{skinnedVertices},ridden:{ridden}/{riddenVertices},displaced:{displaced}/{displacedVertices},bent:{bent}]");
    }
}
