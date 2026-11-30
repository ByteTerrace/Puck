using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

// The posed vertices (SdfMeshPosed): every posed draw's vertices (a draw whose record skins or displaces its mesh) under
// the frame's transforms, which each upload poses once a pose set into its ring slot's buffer (passes/sdf-mesh-pose.comp.hlsl)
// ahead of its shadows and of every view that binds the slot, so a raster stage or a shaded pixel fetches a posed draw's
// vertex (sdfMeshWorldVertexOf) instead of skinning or displacing it, three times a pixel and once a glass layer.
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

    // A posed row's vertex count and the slots the kernel reads for it (PoseSlotsOf; a zero count names none).
    private readonly record struct PosedRow(int Vertices, int FirstSlot, int SlotCount);
    // The pose table as the next write sends it, and what it was laid out for: the staged draws, the jobs, the vertices
    // one set holds and the sets; whether a row's posed run changed since.
    private uint[] m_poseTableWords = [];
    private int m_posedDraws = -1;
    private uint m_poseJobs;
    private uint m_posedVertices;
    private int m_poseSets = 1;
    private bool m_posedOwed = true;
    // The pose table's region, and each ring slot's posed vertices and the pose kernel's set that writes them.
    private readonly GpuRegion m_poseTableRegion;
    private readonly GpuFittedBuffer[] m_posed = new GpuFittedBuffer[FrameRingSize];
    private readonly nint[] m_poseKernelSets = new nint[FrameRingSize];
    // What each ring slot's posed vertices were last posed from, as a published upload left it (m_poseStood), and what the
    // open upload's posing read (m_poseRecorded), which PublishUpload keeps once the upload has reached the queue.
    private readonly SdfPoseStanding[] m_poseStood = new SdfPoseStanding[FrameRingSize];
    private readonly SdfPoseStanding[] m_poseRecorded = new SdfPoseStanding[FrameRingSize];
    private readonly IGpuBuffer?[][] m_poseKernelBound =[.. Enumerable.Range(start: 0, count: FrameRingSize).Select(selector: static _ => new IGpuBuffer?[MeshSetBuffers])];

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
    // pose kernel runs (sdfMeshDeformedVertexOf).
    private static bool Posed(ReadOnlySpan<uint> record) =>
        ((record[SdfMeshRecord.SelectionWord + 3] & SdfMeshRecord.AbsentFlag) == 0u) &&
        (((record[SdfMeshRecord.FlagsWord] & SdfMeshRecord.SkinFlag) != 0u) || (record[SdfMeshRecord.DisplacementWord] != SdfFrameSampled.None));

    // Notes a staged row's record: a row that starts or stops being posed, or whose mesh's vertex count changed, owes the
    // layout again, and a posed row whose record words changed moves the revision the pose stamp folds for the records
    // (a record no posed draw owns, a body's matrix, leaves the posed vertices standing).
    private void NotePosedRow(int row, ReadOnlySpan<uint> record, in SdfMeshDraw draw, bool recordChanged) {
        var mesh = draw.Mesh;
        var posed = ((mesh is not null) && Posed(record: record));
        var held = m_posedRows.TryGetValue(key: row, value: out var before);

        if (posed) {
            var (first, count) = PoseSlotsOf(draw: in draw);
            var now = new PosedRow(Vertices: mesh!.VertexCount, FirstSlot: first, SlotCount: count);

            if (!held || (before.Vertices != now.Vertices)) { m_posedOwed = true; }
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

            foreach (var row in m_posedOrder) {
                var count = m_posedRows[row].Vertices;

                jobs += ((count + (SdfMeshPosed.GroupSize - 1L)) / SdfMeshPosed.GroupSize);
                vertices += count;
            }

            m_poseJobs = checked((uint)jobs);
            m_posedVertices = checked((uint)vertices);
            m_posedDraws = draws;
            m_posedOwed = false;
        }

        var setRows = (draws + 1 + (SdfMeshPosed.JobWords * (int)m_poseJobs));
        var words = (setRows + (4 * sets));

        ArrayCapacity.EnsureLength(ref m_poseTableWords, words);

        var table = m_poseTableWords.AsSpan(length: words, start: 0);

        if (laid) {
            table[..draws].Fill(value: SdfMeshPosed.Unposed);
            table[draws] = m_poseJobs;

            var job = (draws + 1);
            var first = 0u;

            foreach (var row in m_posedOrder) {
                var count = (uint)m_posedRows[row].Vertices;

                table[row] = first;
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
            : m_poseTableRegion.Write(offset: (((long)setRows) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: table[setRows..])));
        m_poseSets = sets;

        var posedBytes = PosedBytes(sets: sets, vertices: m_posedVertices);

        if (m_posed[0].NeedsFit(bytes: posedBytes)) {
            m_retired.Reserve(count: FrameRingSize);
            foreach (var posed in m_posed) { _ = posed.Fit(bytes: posedBytes); }
            m_bindingRevision++;
        }
    }

    // Records the open upload's posing into its ring slot's posed vertices: one dispatch a set, a group a job, after the
    // region copies hand the pose table, the records and the transforms to the kernel and before the shadows' vertex
    // stages read the result. Every earlier reader of the slot's buffer finished before the upload opened (OpenUpload
    // waited its fence), so the first barrier orders nothing but the kernel's writes after them.
    private void RecordPosing(nint commandBuffer, int slot) {
        m_poseRecorded[slot] = default;
        if ((m_posedVertices == 0u) || !m_pipelines.IsBuilt(kernel: SdfKernel.MeshPose)) {
            m_work.SkipPass(pass: PosePass);
            return;
        }

        var pipeline = Pipeline(kernel: SdfKernel.MeshPose);
        var posed = m_posed[slot].Buffer!;
        var reads = new SdfPoseStanding(
            Draws: ((uint)m_posedDraws),
            Placement: m_meshStore.Version,
            Pipeline: pipeline.Handle,
            Posed: posed,
            Program: m_programRevision,
            Records: m_poseRecordRevision,
            Sampled: m_displacementRevision,
            Sets: m_poseSets,
            Store: m_meshStore.Buffer,
            Table: m_poseTableRegion.ContentRevision,
            Transforms: m_poseSlotRevision
        );

        // A landing in flight writes mesh words no record names yet, so nothing stands until the store is quiet.
        m_poseRecorded[slot] = ((m_meshStore.LandingCount == 0) ? reads : default);
        if (reads.Stands(posed: m_poseStood[slot]) && (m_meshStore.LandingCount == 0)) {
            m_work.SkipPass(pass: PosePass);
            SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.PoseStood, amount: m_poseSets);
            return;
        }
        m_work.EnterPass(pass: PosePass);
        SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.PoseDispatches, amount: m_poseSets);
        if (m_meshStore.LandingCount > 0) { SdfCadenceMoves.Note(input: "pose.landing"); } else { reads.NoteMoves(posed: m_poseStood[slot]); }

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
            recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer,
                index: (((uint)m_posedDraws) | (((uint)poseSet) << SdfKernelInterfaces.MeshLevelShift)),
                pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
            recorder.Dispatch(commandBufferHandle: commandBuffer, groupCountX: Math.Min(val1: m_poseJobs, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow),
                groupCountY: rows, groupCountZ: 1u);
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

    // The posed vertices' bytes, every ring slot's.
    private ulong PosedBufferBytes {
        get {
            var bytes = 0UL;

            foreach (var posed in m_posed) { bytes += (posed.Buffer?.SizeBytes ?? 0UL); }
            return bytes;
        }
    }

    /// <summary>Describes the posed vertices for <c>world.residency</c>: the posed draws, the vertices one pose set holds,
    /// the sets the latest frame's views read, the pose kernel's jobs, and the bytes every ring slot's buffer
    /// holds.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribePosedVertices() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
        handler: $"posed draws={m_posedRows.Count} vertices={m_posedVertices} sets={m_poseSets} jobs={m_poseJobs} bytes={PosedBufferBytes} (each ring slot's {SdfMeshPosed.VertexWords * sizeof(uint)} bytes a vertex a set)");
}
