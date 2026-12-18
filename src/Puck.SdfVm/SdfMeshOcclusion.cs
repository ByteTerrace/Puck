using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// One raster pass's GPU selection and counted indirect commands. All passes cull boxes and choose levels from the
/// residency's retained mesh records. Opaque occlusion draws the previous visible set, builds a conservative depth
/// pyramid, and draws newly visible records in a second phase. A shadow entry (<see cref="SdfWorldShadows"/>) draws one
/// entry phase, its back-face-culled twin, its exit lists and its glass extinction list, each from box classification
/// alone; glass uses one entry phase. A view draws a draw whose mesh is drawn in clusters (<see cref="SdfMeshClusters"/>)
/// cluster by cluster wherever its box asks a clustered level, each cluster a command of its own in the phase's compact
/// list, so each phase's list holds one command a draw plus <see cref="SdfWorldTables.MeshClusterCommands"/>.
/// Level and surface generation persist per draw within
/// one table owner, including across buffer growth;
/// changing owners clears selection history, and a capture ignores prior levels.
/// Each phase preserves staged draw order. A coplanar tie across phases can depend on the prior visible set.
/// One stage in <see cref="SdfWorldTables.SelectionMarkFrames"/> marks the phases selecting each draw. A diagnostic
/// reading also asks for each draw's triangle counts and opaque coverage. The marks return with the portal sight verdicts once the node proves the slot complete
/// (<see cref="SdfWorldTables.ObserveSelectionMarks"/>). KEEP IN SYNC with
/// sdf-mesh-selection.hlsli and the occlusion kernel.
/// </summary>
internal sealed class SdfMeshOcclusion : IRenderGraphSlotObserver, IDisposable {
    // The kernel's steps, pushed from SdfKernelInterfaces.MeshLevelShift up.
    // Controls only; bounds and level metadata live in the shared mesh region. Paired with sdf-mesh-selection.hlsli:
    // one header row, three detail rows, ten cull rows, the command row, then the compaction row.
    private const int HeaderWords = (SdfKernelInterfaces.MeshSightRow * 4);

    // Every pass reserves early/late entry; cascades also reserve exit, extinction and compact culled entry.
    private readonly uint m_argumentPhases;
    private readonly bool m_optical;
    // Whether every stage reads back the vertices its phases drew (Measured), and the tag the stage being recorded
    // carries to its measurement.
    private readonly bool m_measures;

    private long m_tag;

    // The counts' draw phases and portal sight verdicts; the selection marks follow from MeshMarkBase, which the
    // unsigned constant keeps past the verdicts at compile time.
    private const int SightWords = (SdfKernelInterfaces.MeshSightCountBase + SdfPortalSight.Capacity);
    private const ulong CountsBytes = (SightWords * sizeof(uint));
    private const uint MarkRoom = ((uint)(SdfKernelInterfaces.MeshMarkBase - SightWords));
    // The bytes of the counts a measured stage reads back: through the vertex and folded-command words under the marks,
    // which the sight verdicts must end before (the constant's conversion fails to compile otherwise).
    private const ulong MeasuredBytes = (((SightWords + ((uint)(SdfKernelInterfaces.MeshFoldedCountBase - SightWords))) + SdfKernelInterfaces.MeshShadowPhases) * sizeof(uint));

    // Each depth group reduces a square of level-one texels through its one root.
    private static readonly int DepthGroupBits = (System.Numerics.BitOperations.Log2(value: SdfKernelInterfaces.MeshSelectionGroupSize) / 2);

    // The most shares one staged draw list splits into (Stage): eight bits of the controls' fourth word.
    public const int MaxSlices = 256;

    private readonly string m_owner;
    private readonly string m_part;
    private readonly GpuFittedBuffer[] m_candidates;
    private readonly List<IGpuBuffer>[] m_retired;

    // The most bytes one index buffer view spans on Direct3D 12 (D3D12_INDEX_BUFFER_VIEW's 32-bit size), whole indices.
    private const ulong MaxIndexViewBytes = uint.MaxValue & ~3U;

    // The mesh region buffer the staged frame's sets bind, which the raster phases read as their index buffer.
    private IGpuBuffer? m_indices;

    // The device buffers the selection writes, its own or shared with the other selections of one shadow entry (Storage),
    // and whether it disposes them.
    private readonly Storage m_storage;
    private readonly bool m_ownsStorage;

    // The tables the selection marks were staged under (ForgetSelectionMarks names this selection).
    private SdfWorldTables? m_historyOwner;
    private uint m_count;
    // The commands each phase's compact list holds: one a candidate, and for a view, one more for every cluster past a
    // draw's first that the staged draws' meshes are drawn in (SdfWorldTables.MeshClusterCommands).
    private uint m_commands;
    private uint m_levels;
    private uint m_width;
    private uint m_height;
    private bool m_cascade;
    private int m_slot;

    private readonly SdfPortalSight? m_sight;

    // One past the last slab this stage tests. A stage with no reader only builds the farthest depth chain.
    private uint m_sightLimit;

    private readonly ReadbackSlot[] m_readbackSlots;
    // Each slot's copy of the counts (sight verdicts, selection marks or both), read only once the node proves that
    // slot complete, which precedes the slot's next Stage.
    private readonly RenderGraphSlotResults<ReadbackSlot> m_readbacks;

    // The stages since the last marked one and the exact tables, consumer and rows its marks name.
    private int m_stagesSinceMark;
    private bool m_marking;
    private SdfSelectionBatch m_batch;

    // The opaque target must have its last raster before the selection can read back its marks.
    internal bool SurveysCoverage { get; private set; }

    private bool m_lateFollows;
    private uint[] m_readWords = [];

    private sealed class ReadbackSlot {
        // Taken by the first capture of portal sight, so an occlusion without it holds none.
        internal SdfPortalSight.Sighting?[] Sightings => (m_sightings ??= new SdfPortalSight.Sighting?[SdfPortalSight.Capacity]);

        private SdfPortalSight.Sighting?[]? m_sightings;

        internal required GpuFittedBuffer Buffer;
        internal long Epoch;
        internal bool Sight;
        internal long NearestDepthBytes;
        internal bool Marks;
        internal SdfSelectionBatch Batch;
        internal ulong Bytes;
        internal bool Measured;
        internal long Tag;
    }

    /// <summary>The device buffers a selection writes and its draws read: the visible set (each draw's level and surface
    /// history), the emitted and compacted indirect commands, the counts and the depth pyramid, each created on the first
    /// frame that needs it. Several selections recorded one after another into one command buffer, whose recordings never
    /// interleave (each drawing stages, selects and draws before the next stages), may share one: every selection's
    /// early step waits on the draws before it (<see cref="RecordEarly"/>'s barrier) and writes its own commands and counts
    /// before its draws read them, and the visible history it shares is the one entry's, at one texel size.
    /// <para>Invariant: a buffer a selection's growth replaces is disposed only once the ring slot it was replaced in has
    /// completed, which every selection sharing the storage reaches through <see cref="Completed"/>.</para></summary>
    internal sealed class Storage : IDisposable {
        private readonly List<IGpuBuffer>[] m_retired;

        /// <summary>Initializes a new instance of the <see cref="Storage"/> class.</summary>
        /// <param name="buffers">The factory the buffers are created by.</param>
        /// <param name="slots">The ring slots its recordings rotate through.</param>
        /// <param name="owner">The owner its buffers are named for.</param>
        /// <param name="part">The part its buffers are named for.</param>
        public Storage(IGpuBufferFactory buffers, int slots, string owner, string part) {
            m_retired = Enumerable.Range(count: slots, start: 0).Select(selector: static _ => new List<IGpuBuffer>()).ToArray();
            void Retire(IGpuBuffer buffer) => m_retired[Slot].Add(item: buffer);
            GpuObjectName Name(string detail) => new(detail: detail, index: 0, owner: owner, part: part);
            Visible = new(buffers, Name(detail: "occlusion visible"), sizing: GpuBufferSizing.Fit, retire: Retire);
            Draws = new(buffers, Name(detail: "occlusion draws"), GpuBufferUsage.Storage | GpuBufferUsage.Indirect, GpuBufferSizing.Fit, Retire);
            Counts = new(buffers, Name(detail: "occlusion counts"), GpuBufferUsage.Storage | GpuBufferUsage.Indirect, retire: Retire);
            Depth = new(buffers, Name(detail: "occlusion depth"), retire: Retire);
        }

        public GpuFittedBuffer Counts { get; }
        public GpuFittedBuffer Depth { get; }
        public GpuFittedBuffer Draws { get; }
        public GpuFittedBuffer Visible { get; }

        // The visible set a growth replaced, copied into its successor by the next early step; whether the visible set
        // holds history; the draws the buffers are sized for; the tables the history belongs to; and the ring slot the
        // latest staging records into, where a replaced buffer waits.
        public IGpuBuffer? SeedVisible;
        public bool VisibleCleared;
        public uint Capacity;
        // The commands each phase's compact list holds, at least Capacity.
        public uint Commands;
        public SdfWorldTables? HistoryOwner;
        public int Slot;

        // Disposes the buffers replaced in a slot once the slot completed; a second selection of the storage finds none.
        public void Completed(int slot) {
            foreach (var buffer in m_retired[slot]) {
                // A recording that never submitted left its seed uncopied; the visible set starts cleared instead.
                if (ReferenceEquals(objA: buffer, objB: SeedVisible)) { SeedVisible = null; }
                buffer.Dispose();
            }
            m_retired[slot].Clear();
        }
        public void Dispose() {
            Visible.Dispose();
            Draws.Dispose();
            Counts.Dispose();
            Depth.Dispose();
            foreach (var slot in m_retired) { foreach (var buffer in slot) { buffer.Dispose(); } }
        }
    }

    // Creates a view's occlusion state; every buffer is created on the first frame that needs it. A selection given a
    // storage shares it (Storage) and leaves its disposal to the caller.
    // A readback completes only under the generation it was recorded in (RenderGraphSlotResults): a view's pass gives its
    // instance's, and the residency's shadows one that never advances.
    public SdfMeshOcclusion(IGpuBufferFactory buffers, int slots, string owner, string part, bool cascade, RenderGraphGeneration generation, bool optical = false, SdfPortalSight? sight = null, bool measures = false, Storage? storage = null) {
        m_argumentPhases = (cascade ? SdfKernelInterfaces.MeshShadowPhases : 2u);
        m_optical = optical;
        m_measures = measures;
        m_retired = Enumerable.Range(count: slots, start: 0).Select(selector: static _ => new List<IGpuBuffer>()).ToArray();
        m_owner = owner;
        m_part = part;
        m_sight = sight;
        void Retire(IGpuBuffer buffer) => m_retired[m_slot].Add(item: buffer);
        m_candidates = Enumerable.Range(count: slots, start: 0).Select(selector: slot => new GpuFittedBuffer(
            bytes => buffers.CreateHostVisible(bytes, GpuBufferUsage.Storage, Name(detail: "occlusion candidates", index: slot)))).ToArray();
        m_readbackSlots = Enumerable.Range(count: slots, start: 0).Select(selector: slot => new ReadbackSlot {
            Buffer = new(bytes => buffers.CreateReadback(bytes, Name(detail: "selection readback", index: slot)), retire: Retire),
        }).ToArray();
        m_ownsStorage = (storage is null);
        m_storage = (storage ?? new Storage(buffers: buffers, owner: owner, part: part, slots: slots));
        m_readbacks = new RenderGraphSlotResults<ReadbackSlot>(slots: slots, generation: generation, complete: ReadCounts, discard: DropCounts);
        sight?.Attach(reader: this);
    }

    // The pass part the occlusion selects for, which the selection marks are reported under.
    public string Part => m_part;
    // The candidates staged for the frame.
    public uint CandidateCount => m_count;
    // Receives, once the node proves a measured stage's slot complete, the tag the stage was staged with and the vertices
    // every phase of it rasterized together.
    public Action<long, ulong>? Measured { get; set; }

    public void Submitted(int slot) => m_readbacks.Submitted(slot: slot);
    // The node proved the slot's previous submission complete: one queue completed every earlier submission too, so the
    // buffers a recording into this slot replaced are read by nothing left and are disposed, and its sight copy is read.
    public void Completed(int slot) {
        foreach (var buffer in m_retired[slot]) { buffer.Dispose(); }
        m_retired[slot].Clear();
        m_storage.Completed(slot: slot);
        m_readbacks.Completed(slot: slot);
    }
    // The slot's previous submission never reached the queue: its counts copy is dropped unread, and the buffers a
    // recording into the slot replaced stay held for the slot's next completion, since nothing proved the queue passed
    // the submissions that may read them.
    public void Abandoned(int slot) => m_readbacks.Abandoned(slot: slot);

    private static void DropCounts(ReadbackSlot slot) {
        if (slot.Marks) { slot.Batch.Tables.DropSelectionMarks(batch: slot.Batch); }
        slot.Batch = default;
    }
    private void ReadCounts(ReadbackSlot slot) {
        var words = ((int)(slot.Bytes / sizeof(uint)));

        ArrayCapacity.EnsureScratch(ref m_readWords, words);

        var read = m_readWords.AsSpan(length: words, start: 0);

        ((IGpuReadbackBuffer)slot.Buffer.Buffer!).Read(System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: read));
        if (slot.Sight) {
            m_sight!.Complete(slot.Epoch, slot.Sightings, read.Slice(length: SdfPortalSight.Capacity, start: SdfKernelInterfaces.MeshSightCountBase),
                nearestDepthBytes: slot.NearestDepthBytes, sightOnlyReadbackBytes: ((slot.Marks || slot.Measured) ? 0L : (long)slot.Bytes));
        }
        if (slot.Marks) {
            var batch = slot.Batch;

            slot.Batch = default;
            var levels = read.Slice(length: SdfKernelInterfaces.MeshLevelTriangleWords, start: SdfKernelInterfaces.MeshLevelTriangleBase);

            batch.Tables.ObserveSelectionMarks(this, Part, batch, read[SdfKernelInterfaces.MeshMarkBase..], levels);
        }

        // The commands the stage's rasters drew and those their instanced commands folded, wherever its counts came back:
        // a view's two entry phases on a marked frame, and every phase of a measured cascade.
        var drawnPhases = ((slot.Marks && !m_cascade) ? 2 : (slot.Measured ? SdfKernelInterfaces.MeshShadowPhases : 0));

        if (drawnPhases > 0) {
            var commands = 0L;
            var folded = 0L;

            for (var phase = 0; (phase < drawnPhases); phase++) {
                commands += read[phase];
                folded += read[(SdfKernelInterfaces.MeshFoldedCountBase + phase)];
            }
            SdfResidencyWork.ProcessWork.Add(amount: commands, kind: SdfResidencyWork.MeshCommands);
            SdfResidencyWork.ProcessWork.Add(amount: folded, kind: SdfResidencyWork.MeshFolded);
        }
        if (slot.Measured && (Measured is { } measured)) {
            var vertices = 0UL;

            foreach (var phase in read.Slice(length: SdfKernelInterfaces.MeshShadowPhases, start: SdfKernelInterfaces.MeshVertexCountBase)) { vertices += phase; }
            measured(arg1: slot.Tag, arg2: vertices);
        }
    }

    // The GPU identifies each row even when no phase drew it. A diagnostic view appends three counts per row.
    private ulong MarkedBytes => (((((ulong)SightWords) + MarkRoom) + ((ulong)m_batch.Words)) * sizeof(uint));

    // Each pass uploads constant-sized controls. The residency already uploaded each changed draw once.
    // A cascade that draws one layer of a split refresh (skipsDepth, skipsExit) emits and counts commands for that layer
    // alone, so its counted draws and vertices are the work it draws. A pass staged with a motion filter keeps the static
    // scene's draws alone (SdfMeshRecord.DynamicFlag clear: the distant map, a far cascade's static layer) or the moving
    // draws and every glass draw alone (the far cascade over a copy of its static layer); a draw the filter leaves out keeps
    // its visibility history, so a static and a dynamic staging of one list do not erase each other's. A pass staged with a share of `slices` (a
    // distant map redraw spread over several frames) keeps only the draws whose index leaves that share's remainder, so the
    // shares of one draw list draw each of its draws exactly once. The kernel reads the count and the share from eight bits
    // each of the controls' fourth word (MaxSlices). The audience is the view audience whose draws the pass may select
    // besides the neutral ones (SdfMeshAudience): the one door a view's disclosure reaches its selection through, so it
    // has no default; a cascade passes its residency's caster audience (SdfWorldShadows.Decide). A cascade that stops
    // what falls rather than what shines (the cover entry, glassCasts) draws every glass draw into its depth as an opaque
    // caster, since a pane keeps the rain off as a slate does, and draws no extinction.
    public void Stage(SdfWorldTables tables, int slot, uint count, uint width, uint height, in SdfMeshCull cull, in SdfMeshDetail detail, bool held, bool glass, bool occlude, byte audience, bool splitExit = false, bool skipsDepth = false, bool skipsExit = false, Puck.Abstractions.Cameras.CameraSnapshot camera = default, SdfMeshMotion motion = SdfMeshMotion.Any, int slice = 0, int slices = 1, long tag = 0L, bool glassCasts = false, bool farOverlay = false) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: slices, other: 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: slices, other: MaxSlices);
        ArgumentOutOfRangeException.ThrowIfNegative(value: slice);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: slice, other: slices);
        // The node completed this slot before its recording (Completed): replacements made here retire at its next
        // completion, after this slot's history copy and every preceding submission.
        m_readbacks.Withdraw(slot: slot);
        m_slot = slot;
        m_storage.Slot = slot;
        m_count = count;
        // Only a view draws clusters (sdf-mesh-occlusion.comp.hlsl); every command a phase can emit has a place.
        m_commands = checked((count + (splitExit ? 0u : tables.MeshClusterCommands)));
        m_tag = tag;
        // The draws' indices are the mesh region's own words, read from the buffer the pass's sets bind at the region
        // (SdfWorldTables.WriteMeshTables reads the same store buffer, which only staging replaces).
        m_indices = tables.MeshRegionBuffer;
        m_width = Math.Max(val1: width, val2: 1u);
        m_height = Math.Max(val1: height, val2: 1u);
        m_levels = LevelsOf(height: m_height, width: m_width);
        m_cascade = splitExit;
        m_lateFollows = (occlude && !skipsDepth);
        var markDue = (++m_stagesSinceMark >= SdfWorldTables.SelectionMarkFrames);

        if (markDue) { m_stagesSinceMark = 0; }
        m_marking = (markDue && (count != 0));
        var consumer = (splitExit ? SdfSelectionConsumer.Shadow : (glass ? SdfSelectionConsumer.Glass : SdfSelectionConsumer.Opaque));

        m_batch = (m_marking ? new(consumer: consumer, draws: count, farOverlay: farOverlay, tables: tables) : default);
        var sightSlot = m_readbackSlots[slot];
        Span<System.Numerics.Vector4> rows = stackalloc System.Numerics.Vector4[(SdfKernelInterfaces.MeshSightRow + (4 * SdfPortalSight.Capacity))];

        rows.Clear();
        m_sightLimit = 0;
        if (m_lateFollows && (m_sight is not null)) {
            sightSlot.Epoch = m_sight.Capture(rows[SdfKernelInterfaces.MeshSightRow..], sightSlot.Sightings, in camera, out m_sightLimit);
        }
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<System.Numerics.Vector4, uint>(span: rows);

        words[0] = count;
        words[1] = m_levels;
        words[2] = (occlude ? 1u : 0u) | (splitExit ? 2u : 0u) | (m_argumentPhases << 2) | ((splitExit && glassCasts) ? SdfKernelInterfaces.MeshSelectionGlassCastsFlag : 0u);
        words[3] = (glass ? 1u : 0u) | (skipsDepth ? 2u : 0u) | (skipsExit ? 4u : 0u) | ((motion == SdfMeshMotion.Static) ? 16u : 0u) | ((motion == SdfMeshMotion.Dynamic) ? 32u : 0u) | (m_optical ? 64u : 0u) |
            ((m_sightLimit > 0) ? 128u : 0u) | (((uint)(slices - 1)) << 8) | (((uint)slice) << 16) | (((uint)audience) << SdfMeshAudience.ControlShift);
        detail.WriteGpu(rows: rows[1..4], held: held);
        cull.WriteGpu(rows: rows[4..]);
        var chainWords = (occlude ? checked((uint)DepthWords(height: m_height, levels: m_levels, width: m_width)) : 0u);

        EnsureBuffers(chainWords: chainWords, commands: m_commands, draws: count);
        // Feedback is optional even under hard memory pressure. A refused readback is a dropped observation.
        // Keep the ordinary counts and any required sight or measurement readback working in that case.
        if (m_marking) {
            try {
                m_storage.Counts.Fit(MarkedBytes);
                sightSlot.Buffer.Fit(MarkedBytes);
                words[3] |= 8u;
                if (m_batch.SurveyWords != 0) {
                    words[((SdfKernelInterfaces.MeshCommandRow * 4) + 2)] = (SdfKernelInterfaces.MeshMarkBase + (3u * count));
                }
            } catch (GpuMemoryRefusedException) {
                tables.DropSelectionMarks(batch: m_batch);
                m_marking = false;
                m_batch = default;
            }
        }
        SurveysCoverage = (m_marking && m_batch.Surveyed);
        var compact = (SdfKernelInterfaces.MeshCompactRow * 4);

        words[(SdfKernelInterfaces.MeshCommandRow * 4)] = m_storage.Commands;
        words[((SdfKernelInterfaces.MeshCommandRow * 4) + 1)] = chainWords;
        words[((SdfKernelInterfaces.MeshCommandRow * 4) + 3)] = (farOverlay ? SdfMeshRecord.FarOverlayFlag : 0u);
        words[compact] = m_storage.Capacity;
        words[(compact + 1)] = CompactFirstWord;
        words[(compact + 2)] = GroupFirstWord;
        words[(compact + 3)] = GroupsOf(capacity: m_storage.Capacity);
        // Generations are table-local. Follow can preserve this pass while changing its tables, whose first cells
        // can carry the same tokens as the previous owner. Reset after growth so its seed cannot restore old history.
        if (!ReferenceEquals(objA: m_historyOwner, objB: tables)) {
            m_historyOwner?.ForgetSelectionMarks(source: this);
            m_historyOwner = tables;
        }
        if (!ReferenceEquals(objA: m_storage.HistoryOwner, objB: tables)) {
            m_storage.HistoryOwner = tables;
            m_storage.SeedVisible = null;
            m_storage.VisibleCleared = false;
        }
        ((IGpuStorageBuffer)m_candidates[slot].Buffer!).Write(data: words);
    }
    // Writes the occlusion's members of the mesh interface into a mesh set: the frame slot's candidates, the visible set,
    // both phases' draws and counts, the pyramid and the view's mesh target, each only when the set binds another.
    public void Bind(SdfWorldTables tables, nint set, IGpuBuffer?[] bound, int first, ref nint boundTarget, nint target) {
        tables.WriteMeshBuffer(bound: ref bound[(first + 0)], buffer: m_candidates[m_slot].Buffer!, member: SdfKernelInterfaces.MeshOcclusionCandidates, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 1)], buffer: m_storage.Visible.Buffer!, member: SdfKernelInterfaces.MeshOcclusionVisibleWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 2)], buffer: m_storage.Draws.Buffer!, member: SdfKernelInterfaces.MeshOcclusionDrawsWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 3)], buffer: m_storage.Counts.Buffer!, member: SdfKernelInterfaces.MeshOcclusionCountsWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 4)], buffer: (m_storage.Depth.Buffer ?? tables.DummyBuffer), member: SdfKernelInterfaces.MeshOcclusionDepthWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 5)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshIndirectCommands, set: set);
        tables.WriteMeshTarget(bound: ref boundTarget, set: set, view: target);
    }
    // The raster set binds dummies at compute-only members; BindDraws supplies its read-only command alias.
    public static void Unbind(SdfWorldTables tables, nint set, IGpuBuffer?[] bound, int first, ref nint boundTarget) {
        tables.WriteMeshBuffer(bound: ref bound[(first + 0)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshOcclusionCandidates, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 1)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshOcclusionVisibleWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 2)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshOcclusionDrawsWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 3)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshOcclusionCountsWritten, set: set);
        tables.WriteMeshBuffer(bound: ref bound[(first + 4)], buffer: tables.DummyBuffer, member: SdfKernelInterfaces.MeshOcclusionDepthWritten, set: set);
        tables.WriteMeshTarget(bound: ref boundTarget, set: set, view: tables.SampledFiller.ImageViewHandle);
    }
    // The raster set reads the exact command identity on Vulkan; no optional first-instance feature is needed.
    public void BindDraws(SdfWorldTables tables, nint set, IGpuBuffer?[] bound) =>
        tables.WriteMeshBuffer(bound: ref bound[5], buffer: m_storage.Draws.Buffer!, member: SdfKernelInterfaces.MeshIndirectCommands, set: set);
    // Records selection before rasterization: clear counts, choose kept draws and their levels, then emit the first
    // phase (the previous visible set for opaque occlusion, every kept draw otherwise). The barrier orders prior draws, test and
    // pyramid before this frame's writes, as the buffers are the view's across frames.
    public void RecordEarly(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set) {
        recorder.MemoryBarrier(
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite | GpuAccess.TransferRead | GpuAccess.TransferWrite,
            destinationStageMask: GpuStage.ComputeShader | GpuStage.Transfer,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite | GpuAccess.IndirectCommandRead,
            sourceStageMask: GpuStage.ComputeShader | GpuStage.VertexShader | GpuStage.DrawIndirect
        );
        // The verdicts and phase counts start at zero every frame. Only a marked stage touches the per-draw tail.
        recorder.ClearStorageBuffer(commandBufferHandle: commandBuffer, bufferHandle: m_storage.Counts.Buffer!.BufferHandle, sizeBytes: (m_marking ? MarkedBytes : MeasuredBytes));
        Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.TransferWrite, sourceStage: GpuStage.Transfer);
        // Every phase's compact list starts empty: compaction writes a phase's first `count` commands, and a counted
        // draw executes those alone, but a backend without counted draws executes every record up to the list's length
        // (IGpuRecorder.DrawIndirectCount), so a record past the count must be an empty draw, never last frame's command or
        // a never-written buffer's bytes. The count lives on the device, so the lists are cleared rather than bounded.
        recorder.ClearStorageBuffer(commandBufferHandle: commandBuffer, bufferHandle: m_storage.Draws.Buffer!.BufferHandle,
            offsetBytes: (((ulong)CompactFirstWord) * sizeof(uint)), sizeBytes: (((ulong)(GroupFirstWord - CompactFirstWord)) * sizeof(uint)));
        Ready(buffer: m_storage.Draws.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.TransferWrite, sourceStage: GpuStage.Transfer);

        if (!m_storage.VisibleCleared) {
            var copied = (m_storage.SeedVisible is not null);

            recorder.ClearStorageBuffer(commandBufferHandle: commandBuffer, bufferHandle: m_storage.Visible.Buffer!.BufferHandle, sizeBytes: m_storage.Visible.Buffer!.SizeBytes);
            if (m_storage.SeedVisible is { } previous) {
                // The old buffer's only use in this recording is the copy, and the global barrier above makes its
                // prior compute writes visible to transfer reads on both backends; it needs no transition of its own.
                recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: m_storage.Visible.Buffer!.BufferHandle,
                    sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
                    destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer);
                recorder.CopyBuffer(commandBufferHandle: commandBuffer, sourceBufferHandle: previous.BufferHandle,
                    destinationBufferHandle: m_storage.Visible.Buffer!.BufferHandle, sizeBytes: previous.SizeBytes);
                m_storage.SeedVisible = null;
            }
            Ready(buffer: m_storage.Visible.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: (copied ? GpuAccess.CopyWrite : GpuAccess.TransferWrite), sourceStage: GpuStage.Transfer);
            m_storage.VisibleCleared = true;
        }

        Bind(commandBuffer: commandBuffer, pipeline: pipeline, recorder: recorder, set: set);
        Dispatch(commandBuffer: commandBuffer, invocations: m_count, level: 0u, pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionEarlyStep);
        Compact(commandBuffer: commandBuffer, late: false, pipeline: pipeline, recorder: recorder);
        if (!m_lateFollows && !SurveysCoverage) { RecordReadback(commandBuffer: commandBuffer, recorder: recorder, sight: false); }
        ToIndirect(commandBuffer: commandBuffer, recorder: recorder);
    }

    internal void RecordOpticalClear(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set, uint side) {
        Bind(commandBuffer: commandBuffer, pipeline: pipeline, recorder: recorder, set: set);
        Dispatch(commandBuffer: commandBuffer, invocations: (SdfWorldPackage.ShadowOpticalBitmapWords(side: side) * SdfKernelInterfaces.MeshSelectionGroupSize),
            level: side, pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshShadowOpticalClearStep);
    }

    // Copies the counts after the frame's last selection step into the slot's readback, when the step computed portal
    // sight verdicts or the frame marks its selection; the node delivers the copy once it proves the slot complete.
    private void RecordReadback(IGpuRecorder recorder, nint commandBuffer, bool sight) {
        if (!sight && !m_marking && !m_measures) { return; }

        var slot = m_readbackSlots[m_slot];
        var bytes = (m_marking ? MarkedBytes : (m_measures ? MeasuredBytes : CountsBytes));

        slot.Buffer.Fit(Math.Max(val1: bytes, val2: CountsBytes));
        GpuReadbackCopy.Record(commandBuffer: commandBuffer, destination: ((IGpuReadbackBuffer)slot.Buffer.Buffer!), recorder: recorder, sizeBytes: bytes,
            source: m_storage.Counts.Buffer!, sourceAccess: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.TransferRead, sourceStage: GpuStage.Transfer);
        slot.Sight = sight;
        slot.Marks = m_marking;
        slot.Batch = m_batch;
        slot.Measured = m_measures;
        slot.Tag = m_tag;
        slot.Bytes = bytes;
        m_readbacks.Record(result: slot, slot: m_slot);
    }

    // Records one phase's counted indirect draw inside the mesh pass's render pass, its graphics pipeline and set bound.
    // The pushed index is zero, so the record's identity alone names the draw (sdfMeshRasterDraw). Each record draws its
    // level's indices where the mesh region holds them (sdfOcclusionEmit), so the region is the index buffer, bound from
    // its first word.
    public void RecordDraws(IGpuRecorder recorder, nint commandBuffer, IGpuPipeline pipeline, int phase) {
        if ((m_count == 0u) || (m_indices is not { } indices)) {
            return;
        }

        recorder.BindIndexBuffer(
            bufferHandle: indices.BufferHandle,
            commandBufferHandle: commandBuffer,
            format: GpuIndexFormat.UInt32,
            offsetBytes: 0UL,
            sizeBytes: Math.Min(val1: indices.SizeBytes, val2: MaxIndexViewBytes)
        );
        recorder.PushIndex(
            bindPoint: GpuBindPoint.Graphics,
            commandBufferHandle: commandBuffer,
            index: 0u,
            pipelineLayoutHandle: pipeline.LayoutHandle,
            stageFlags: SdfWorldTables.PipelineLayouts.MeshStages
        );
        recorder.DrawIndirectCount(
            argumentBufferHandle: m_storage.Draws.Buffer!.BufferHandle,
            argumentBufferOffset: ((((ulong)CompactFirstWord) * sizeof(uint)) + ((((ulong)phase) * m_storage.Commands) * GpuDrawIndirectCommand.StrideBytes)),
            commandBufferHandle: commandBuffer,
            countBufferHandle: m_storage.Counts.Buffer!.BufferHandle,
            countBufferOffset: (((ulong)phase) * sizeof(uint)),
            maxDrawCount: m_commands,
            pipelineLayoutHandle: pipeline.LayoutHandle
        );
    }

    // Each step reading the mesh target returns it to the attachment layout the render graph expects.
    private void FromRaster(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set, nint target) {
        recorder.TransitionImageLayout(
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead,
            destinationStageMask: GpuStage.ComputeShader,
            imageHandle: target,
            newLayout: GpuImageLayout.ShaderReadOnly,
            oldLayout: (m_cascade ? GpuImageLayout.DepthAttachment : GpuImageLayout.RenderTarget),
            sourceAccessMask: (m_cascade ? GpuAccess.DepthAttachmentWrite : GpuAccess.ColorAttachmentWrite),
            sourceStageMask: (m_cascade ? GpuStage.FragmentTests : GpuStage.ColorAttachmentOutput)
        );
        Bind(commandBuffer: commandBuffer, pipeline: pipeline, recorder: recorder, set: set);
    }

    // The test between the two opaque phases. Each group writes a disjoint subtree, so only the root levels
    // that feed another dispatch need a device barrier. The last barrier publishes the whole chain to selection.
    public void RecordLate(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set, nint target) {
        FromRaster(commandBuffer: commandBuffer, pipeline: pipeline, recorder: recorder, set: set, target: target);
        Ready(buffer: m_storage.Depth.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        for (var level = 1u; (level <= m_levels); level += ((uint)(DepthGroupBits + 1))) {
            var root = (level + ((uint)DepthGroupBits));

            recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle,
                index: (SdfKernelInterfaces.MeshOcclusionDepthStep << SdfKernelInterfaces.MeshLevelShift) | level,
                groupCountX: Extent(level: root, size: m_width), groupCountY: Extent(level: root, size: m_height));
            Ready(buffer: m_storage.Depth.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        }

        Ready(buffer: m_storage.Visible.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        recorder.BeginBarriers(commandBufferHandle: commandBuffer);
        Ready(buffer: m_storage.Draws.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.IndirectCommandRead | GpuAccess.ShaderRead, sourceStage: GpuStage.DrawIndirect | GpuStage.VertexShader);
        Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.IndirectCommandRead, sourceStage: GpuStage.DrawIndirect);
        recorder.EndBarriers(commandBufferHandle: commandBuffer);
        Dispatch(commandBuffer: commandBuffer, invocations: m_count, level: 0u, pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionLateStep);
        Compact(commandBuffer: commandBuffer, late: true, pipeline: pipeline, recorder: recorder);
        if (m_sightLimit > 0) {
            Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
            Dispatch(commandBuffer: commandBuffer, invocations: m_sightLimit, level: 0u, pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionSightStep);
        }
        if (!SurveysCoverage) { RecordReadback(commandBuffer: commandBuffer, recorder: recorder, sight: (m_sightLimit > 0)); }
        ToIndirect(commandBuffer: commandBuffer, recorder: recorder);
        ToRaster(commandBuffer: commandBuffer, recorder: recorder, target: target);
    }
    // Level zero of the depth step surveys the completed visibility target, including the second phase's wins.
    public void RecordCoverage(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set, nint target) {
        FromRaster(commandBuffer: commandBuffer, pipeline: pipeline, recorder: recorder, set: set, target: target);
        Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.IndirectCommandRead, sourceStage: GpuStage.DrawIndirect);
        Dispatch(commandBuffer: commandBuffer, invocations: (m_width * m_height), level: 0u, pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionDepthStep);
        RecordReadback(commandBuffer: commandBuffer, recorder: recorder, sight: (m_sightLimit > 0));
        ToRaster(commandBuffer: commandBuffer, recorder: recorder, target: target);
    }

    private void ToRaster(IGpuRecorder recorder, nint commandBuffer, nint target) {
        recorder.TransitionImageLayout(
            commandBufferHandle: commandBuffer,
            destinationAccessMask: (m_cascade ? GpuAccess.DepthAttachmentRead | GpuAccess.DepthAttachmentWrite : GpuAccess.ColorAttachmentRead | GpuAccess.ColorAttachmentWrite),
            destinationStageMask: (m_cascade ? GpuStage.FragmentTests : GpuStage.ColorAttachmentOutput),
            imageHandle: target,
            newLayout: (m_cascade ? GpuImageLayout.DepthAttachment : GpuImageLayout.RenderTarget),
            oldLayout: GpuImageLayout.ShaderReadOnly,
            sourceAccessMask: GpuAccess.ShaderRead,
            sourceStageMask: GpuStage.ComputeShader
        );
    }

    public void Dispose() {
        m_readbacks.Release(unproven: DropCounts);
        m_sight?.Detach(reader: this);
        m_historyOwner?.ForgetSelectionMarks(source: this);
        foreach (var slot in m_readbackSlots) { slot.Buffer.Dispose(); }
        foreach (var candidates in m_candidates) {
            candidates.Dispose();
        }
        if (m_ownsStorage) { m_storage.Dispose(); }
        foreach (var slot in m_retired) { foreach (var buffer in slot) { buffer.Dispose(); } }
    }

    // The pyramid's levels for a render extent: halved, rounded up, until a level is 1x1.
    private static uint LevelsOf(uint width, uint height) {
        var levels = 1u;

        while ((Extent(level: levels, size: width) > 1u) || (Extent(level: levels, size: height) > 1u)) {
            levels++;
        }

        return levels;
    }
    private static uint Extent(uint size, uint level) =>
        Math.Max(val1: ((size + ((1u << ((int)level)) - 1u)) >> ((int)level)), val2: 1u);
    // The words every level of the pyramid takes together for a render extent.
    private static ulong DepthWords(uint width, uint height, uint levels) {
        var words = 0UL;

        for (var level = 1u; (level <= levels); level++) {
            words += (((ulong)Extent(level: level, size: width)) * Extent(level: level, size: height));
        }

        return words;
    }
    // Grows the buffers to the frame's draws, the commands a phase can emit and the render extent. History is copied; the
    // new tail starts empty, so its first opaque occlusion frame tests every new candidate in the second phase.
    private void EnsureBuffers(uint draws, uint commands, uint chainWords) {
        var capacity = Math.Max(val1: draws, val2: 1u);
        var candidateBytes = ((ulong)((HeaderWords + (16 * SdfPortalSight.Capacity)) * sizeof(uint)));

        m_candidates[m_slot].Fit(candidateBytes);
        var grown = ((uint)GpuCapacity.Grown(m_storage.Capacity, capacity, uint.MaxValue, divisor: 1));
        var previous = m_storage.Visible.Buffer;
        // Each draw's two state rows (MeshOcclusionVisibleWritten): its own and its clusters'.
        if (m_storage.Visible.Fit(((((ulong)grown) * 8) * sizeof(uint)))) {
            m_storage.SeedVisible = previous;
            m_storage.VisibleCleared = false;
        }
        m_storage.Capacity = grown;
        m_storage.Commands = Math.Max(val1: grown, val2: ((uint)GpuCapacity.Grown(m_storage.Commands, Math.Max(val1: commands, val2: capacity), uint.MaxValue, divisor: 1)));
        m_storage.Draws.Fit(((((ulong)GroupFirstWord) + (m_argumentPhases * GroupsOf(capacity: grown))) * sizeof(uint)));
        m_storage.Counts.Fit(MeasuredBytes);

        if (chainWords == 0) { return; }
        var chainBytes = (((ulong)chainWords) * sizeof(uint));
        var nearBytes = ((m_sightLimit > 0) ? chainBytes : 0UL);

        m_readbackSlots[m_slot].NearestDepthBytes = ((long)nearBytes);

        m_storage.Depth.Fit((chainBytes + nearBytes));
    }
    private GpuObjectName Name(string detail, int index = 0) => new(detail: detail, index: index, owner: m_owner, part: m_part);
    private static void Bind(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint set) {
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(
            bindPoint: GpuBindPoint.Compute,
            commandBufferHandle: commandBuffer,
            descriptorSetHandle: set,
            group: ((uint)ShaderInterfaceGroup.Pass),
            pipelineLayoutHandle: pipeline.LayoutHandle
        );
    }
    private void Dispatch(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, uint step, uint level, uint invocations) {
        if (invocations == 0u) {
            return;
        }

        var groups = invocations.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupSize);

        recorder.DispatchStep(commandBufferHandle: commandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: (step << SdfKernelInterfaces.MeshLevelShift) | level,
            groupCountX: Math.Min(val1: groups, val2: SdfKernelInterfaces.MeshSelectionGroupsPerRow),
            groupCountY: groups.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupsPerRow));
    }

    // The first word of each phase's compact list in the draws buffer, past every phase's slots, and of the group counts,
    // past every compact list, each the commands a phase can emit long (sdfOcclusionCompact).
    // Only the compact lists are indirect commands. A staging slot holds the identity, index count
    // and first index (SdfOcclusionSlotWords in sdf-mesh-occlusion.comp.hlsl).
    private const uint SlotWords = 3;

    private uint CompactFirstWord => checked(((m_argumentPhases * m_storage.Capacity) * SlotWords));
    private uint GroupFirstWord => checked((CompactFirstWord + (((m_argumentPhases * m_storage.Commands) * GpuDrawIndirectCommand.StrideBytes) / sizeof(uint))));

    private static uint GroupsOf(uint capacity) => capacity.CeilingDivide(divisor: SdfKernelInterfaces.MeshSelectionGroupSize);
    // Compacts the phases the step just recorded emitted (the early step's, or the late step's second phase) into their
    // compact lists and draw counts, in staged order: each group counts its emitted commands, then copies them past the
    // counts of the groups before it (sdfOcclusionCompact).
    private void Compact(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, bool late) {
        Ready(buffer: m_storage.Draws.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        Dispatch(commandBuffer: commandBuffer, invocations: m_count, level: (late ? 1u : 0u), pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionCountStep);
        Ready(buffer: m_storage.Draws.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
        Dispatch(commandBuffer: commandBuffer, invocations: m_count, level: (late ? 1u : 0u), pipeline: pipeline, recorder: recorder, step: SdfKernelInterfaces.MeshOcclusionCompactStep);
        Ready(buffer: m_storage.Counts.Buffer!, commandBuffer: commandBuffer, recorder: recorder, source: GpuAccess.ShaderWrite, sourceStage: GpuStage.ComputeShader);
    }
    // Readies a buffer a kernel wrote or read for the next kernel's reads and writes.
    private static void Ready(IGpuRecorder recorder, nint commandBuffer, IGpuBuffer buffer, GpuAccess source, GpuStage sourceStage) =>
        recorder.TransitionBuffer(
            bufferHandle: buffer.BufferHandle,
            commandBufferHandle: commandBuffer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite,
            destinationStageMask: GpuStage.ComputeShader,
            sourceAccessMask: source,
            sourceStageMask: sourceStage
        );
    // Hands a phase's draws and counts from the kernel that wrote them to the counted indirect draw that reads them.
    private void ToIndirect(IGpuRecorder recorder, nint commandBuffer) {
        recorder.BeginBarriers(commandBufferHandle: commandBuffer);

        foreach (var buffer in ((ReadOnlySpan<IGpuBuffer>)[m_storage.Draws.Buffer!, m_storage.Counts.Buffer!])) {
            recorder.TransitionBuffer(
                bufferHandle: buffer.BufferHandle,
                commandBufferHandle: commandBuffer,
                destinationAccessMask: GpuAccess.IndirectCommandRead | GpuAccess.ShaderRead,
                destinationStageMask: GpuStage.DrawIndirect | GpuStage.VertexShader,
                sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite,
                sourceStageMask: GpuStage.ComputeShader
            );
        }

        recorder.EndBarriers(commandBufferHandle: commandBuffer);
    }
}
/// <summary>Which draws a staging of the selection keeps by whether they can move (<see cref="SdfMeshRecord.DynamicFlag"/>).</summary>
internal enum SdfMeshMotion : byte {
    /// <summary>Every draw.</summary>
    Any,
    /// <summary>The static scene's draws alone.</summary>
    Static,
    /// <summary>The draws that can move, and every glass draw.</summary>
    Dynamic,
}
