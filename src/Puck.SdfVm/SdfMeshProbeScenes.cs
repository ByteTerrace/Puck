using Puck.Maths;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Channels;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The probe trace's scene words of every residency attached to one presentation mesh region
/// (<see cref="SdfMeshRegionStore.ProbeScenes"/>): one buffer and one arena, in which a trace geometry
/// (<see cref="SdfMeshIrradianceScene.Geometry"/>) any number of residencies' scenes hold is placed and written once, beside
/// each residency's own prefix and root words. A residency's probe client (its claimant) begins an upload of each scene
/// it publishes (<see cref="Begin"/>), and every residency's upload of a frame carries the words the uploads owe, a chunk
/// at a time, in the order they were begun (<see cref="RecordOwed"/>).
/// </summary>
/// <remarks>
/// <para>Invariant: a word a claimant's query reads was written by a completed copy. A claimant reads only through the
/// root words of an export it published, and it publishes an export only once the upload carrying that export's root
/// words has completed (<see cref="Upload.Rooted"/>). Every other word the export names was owed before the root words,
/// either by this export (Changed) or by another claimant's export whose words a completed copy wrote (the geometry's
/// written prefix), and the store records an upload's chunks before its root, in one queue order, so the root's
/// completion proves them. Enforced by <see cref="RecordOwed"/>, the one place the region's words are recorded, which
/// takes an upload's root only once its worker has handed over every chunk, and by <see cref="Upload.Rooted"/>, set only
/// from that slot's completion.</para>
/// <para>Invariant: no allocation a claimant's query may read is freed or written with other words. A claimant's prefix
/// is freed only as it publishes a replacement, which its client does with no query in flight, or as it lets go once its
/// submissions have completed (<see cref="Release"/>); a geometry is freed only when no claimant claims it
/// (<c>GpuArena</c>). A copy into a freed range lands, in queue order, before the copies of whatever is placed there
/// next, since chunks taken after a free are recorded in a later or the same upload, later in it.</para>
/// <para>The region's copies ride whichever residency's upload opens next (<see cref="SdfWorldTables.OpenUpload"/>),
/// which relies on every residency's upload of a frame reaching the queue before any work of that frame that reads the
/// region records, as the mesh region's owed copies do. Thread-safe: every member takes the store's gate; a claimant's
/// worker creates its export under it.</para>
/// </remarks>
internal sealed class SdfMeshProbeScenes : IDisposable {
    // The region's slots, each an upload's staging until that upload completes.
    private const int Slots = 4;
    private static readonly uint[] Zeros = new uint[(1 << 12)];

    private readonly Lock m_gate = new();
    private readonly IGpuDeviceContext m_device;
    private readonly GpuRegion m_region;
    private readonly MemoryAccount.Owner m_hostCopies = MemoryAccount.Shared.CreateOwner(name: "sdf.probe-scene.host-copies");
    private readonly SdfMeshIrradianceScene.GpuArena m_arena = new();
    private readonly GpuRetirementQueue<IDisposable> m_retired = new();
    private readonly Stack<int> m_freeSlots = new();
    // The uploads begun and not yet rooted or withdrawn, in the order their chunks are recorded.
    private readonly List<Upload> m_uploads = [];
    // The chunks the region owes and has not flushed: those the latest take moved here, kept across a refused flush.
    private readonly List<Chunk> m_staged = [];
    private int m_unsubmitted;
    // Whether an upload recorded and not yet submitted carries the region into a buffer that replaced its old one.
    private bool m_carryUnsubmitted;
    private bool m_disposed;
    // Whether an allocation was made or freed since the region's chunks were last fitted to the live allocations (Cover),
    // and which chunks the latest fit found covered.
    private bool m_coverOwed;
    private bool[] m_covered = [];
    private long m_unmappedBytes;
    private long m_begun;
    private long m_rooted;
    private long m_withdrawn;
    private long m_faulted;
    private long m_recorded;
    private long m_landed;
    private long m_recordedBytes;
    // The most chunk bytes one residency's upload took (RecordOwed).
    private long m_largestTake;
    private long m_slotMisses;
    private long m_refusals;

    internal SdfMeshProbeScenes(IGpuDeviceContext device, IGpuComputePipeline copyPipeline) {
        m_device = device;

        var services = device.Services;
        var first = ((services.BufferFactory.MappedChunkBytes is var chunk and > 0UL) ? ((long)chunk) : ((long)SdfGpuWork.UploadChunkBytes));

        m_region = new GpuRegion(
            bindings: services.Bindings,
            buffers: services.BufferFactory,
            byteCount: first,
            copyPipeline: copyPipeline,
            memory: GpuResidency.RingMemory(profile: device.MemoryProfile),
            // The lighting's storage, which each residency's lighting reservation counts its traced meshes' words in.
            name: new GpuObjectName(owner: SdfResidencySelector.LightingOwner, part: "probe-scene"),
            policy: GpuResidencyPolicy.Staged,
            recorder: services.Recorder,
            slotCount: Slots,
            hostCopies: m_hostCopies,
            // Grows in place where the device backs a buffer a chunk at a time, so a growing scene never holds two copies.
            mapped: true,
            // Every word comes from an upload's chunks, so the region keeps none of them on the host.
            hostCopyBytes: 0L
        );
        for (var slot = (Slots - 1); (slot >= 0); slot--) { m_freeSlots.Push(item: slot); }
    }

    /// <summary>Gets the buffer every probe client binds at the scene's member. A region that grows by replacement answers
    /// another buffer once it has grown; a client reads it as it records each job.</summary>
    internal IGpuBuffer Buffer { get { lock (m_gate) { return m_region.Buffer(slot: 0); } } }

    /// <summary>Gets whether the region grew into a buffer whose carry has not reached the queue: it is owed, or recorded
    /// into an upload not yet submitted. A probe job recorded meanwhile would bind the new buffer before the words it
    /// holds were copied into it, so a client takes no query while this holds.</summary>
    internal bool Carrying { get { lock (m_gate) { return (!m_disposed && (m_region.OwesCarry || m_carryUnsubmitted)); } } }

    /// <summary>Gets a count that moves whenever the store moves any upload forward: a chunk or root taken into a
    /// residency's upload, or an upload's slot completed. A claimant whose upload waits while this stands still waits on
    /// nothing that is coming. Safe to read from any thread.</summary>
    internal long Progress { get { lock (m_gate) { return (m_recorded + m_landed); } } }

    /// <summary>Gets the device bytes the region holds. Safe to read from any thread.</summary>
    internal GpuMemoryBytes OwnedBytes { get { lock (m_gate) { return (m_disposed ? default : m_region.OwnedBytes); } } }

    /// <summary>Gets whether the region owes copies only a residency's upload carries (<see cref="RecordOwed"/>): a begun
    /// upload's chunk or root, chunks a refused flush kept staged, or the region's carry. Its claimant takes no query until
    /// they land, so while this holds some residency's upload must open, whether or not any view renders. Safe to read from
    /// any thread.</summary>
    internal bool OwesCopies { get { lock (m_gate) { return (!m_disposed && ((m_staged.Count > 0) || HasOwed() || m_region.OwesCarry)); } } }

    /// <summary>Begins the upload of a claimant's scene: its worker creates the export in the store's arena, claiming each
    /// geometry it names, and cuts the words the arena does not hold yet into chunks, which residencies' uploads record in
    /// the order uploads were begun.</summary>
    /// <param name="claimant">The probe client the export is published for.</param>
    /// <param name="scene">The scene; the upload holds a claim on it until it is disposed.</param>
    /// <param name="placements">The mesh placements the export's instance records address.</param>
    /// <param name="placementVersion">The placements' version.</param>
    /// <param name="rooted">Called on the frame thread once the upload's root words have landed.</param>
    /// <param name="jobs">The pool and owner the upload's cut runs its jobs under: the claimant's irradiance volume's
    /// (<see cref="SdfMeshIrradiance.UploadJobs"/>).</param>
    /// <returns>The upload, which the claimant publishes (<see cref="Publish"/>) or withdraws (<see cref="Withdraw"/>),
    /// then disposes.</returns>
    internal Upload Begin(object claimant, SdfMeshIrradianceScene scene, IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> placements, long placementVersion, Action rooted, (JobPool Pool, JobOwner Owner) jobs) {
        var upload = new Upload(store: this, claimant: claimant, jobs: jobs, scene: scene, placements: placements, placementVersion: placementVersion, rooted: rooted);

        lock (m_gate) {
            m_uploads.Add(item: upload);
            m_begun++;
        }
        upload.Start();
        return upload;
    }
    // Creates an upload's export under the gate, refusing one withdrawn first, so a withdrawn upload never holds an
    // allocation.
    private SdfMeshIrradianceScene.GpuExport CreateExport(Upload upload) {
        lock (m_gate) {
            if (upload.Withdrawn || m_disposed) { throw new OperationCanceledException(); }
            m_coverOwed = true;
            return upload.Export = upload.Scene.CreateGpuExport(placements: upload.Placements, arena: m_arena, claimant: upload.Claimant);
        }
    }
    /// <summary>Publishes a rooted upload's export for its claimant in place of the export it published before: frees
    /// that one's prefix and lets go of the geometries only it named. The claimant has no query in flight.</summary>
    /// <param name="upload">The rooted upload.</param>
    /// <param name="previous">The export the claimant published before, or <see langword="null"/>.</param>
    internal void Publish(Upload upload, SdfMeshIrradianceScene.GpuExport? previous) {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_arena.Publish(claimant: upload.Claimant, export: upload.Export!, previous: previous);
            m_rooted++;
            m_coverOwed = true;
        }
    }
    /// <summary>Withdraws an upload its claimant will not publish: no chunk of it is taken again, and its prefix is freed.
    /// A chunk already owed in the region still lands. The claimant keeps its claims on the geometries.</summary>
    /// <param name="upload">The upload.</param>
    /// <param name="published">The last complete export to retain if the next export failed.</param>
    internal void Withdraw(Upload upload, SdfMeshIrradianceScene.GpuExport? published = null) {
        lock (m_gate) {
            if (upload.Withdrawn) { return; }
            upload.Withdrawn = true;
            upload.Cancel();
            m_withdrawn++;
            _ = m_uploads.Remove(item: upload);
            if (!m_disposed && (upload.Export is { } export)) { m_arena.Abandon(export: export); m_coverOwed = true; }
            if (!m_disposed && upload.Work.IsFaulted) {
                m_arena.Unclaim(upload.Claimant, published);
                m_coverOwed = true;
            }
        }
    }
    /// <summary>Lets go of everything a claimant holds: its published prefix and its claims. Called once its
    /// submissions have completed.</summary>
    /// <param name="claimant">The claimant.</param>
    /// <param name="published">The export it published, or <see langword="null"/>.</param>
    internal void Release(object claimant, SdfMeshIrradianceScene.GpuExport? published) {
        lock (m_gate) {
            if (!m_disposed) { m_arena.Release(claimant: claimant, published: published); m_coverOwed = true; }
        }
    }

    /// <summary>Records the words the begun uploads owe into a residency's upload, ahead of its passes: about
    /// <paramref name="mostBytes"/> of chunks (the presentation's upload allowance, so a scene lands at the rate background
    /// payload is staged at rather than a chunk a frame), taken in the order the uploads were begun, an upload's root
    /// words after its last chunk. Records nothing when nothing is owed or no slot is free.</summary>
    /// <param name="recorder">The recorder the upload records through.</param>
    /// <param name="commandBuffer">The upload's command buffer.</param>
    /// <param name="readers">The shader stages that read the region.</param>
    /// <param name="mostBytes">The chunk bytes the upload takes at most, overdrawn by at most one chunk; at least one chunk
    /// is taken whatever its value.</param>
    /// <param name="takenBytes">The chunk bytes taken, which the caller charges to the upload allowance.</param>
    /// <returns>Whether a copy was recorded, so the residency reports the upload's submission
    /// (<see cref="SubmittedOwed"/>).</returns>
    internal bool RecordOwed(IGpuRecorder recorder, nint commandBuffer, GpuStage readers, long mostBytes, out long takenBytes) {
        takenBytes = 0L;
        lock (m_gate) {
            if (m_disposed) { return false; }
            if (m_retired.Count > 0) { m_retired.Poll(timeline: m_device.Services.QueueSubmitter.Timeline, release: static item => item.Dispose()); }
            // A region that owes its carry (a fresh destination's clear, a grown one's carry) records it whether or not
            // a chunk is ready: no claimant takes a query while it is owed (Carrying).
            if ((m_staged.Count == 0) && !HasOwed() && !m_region.OwesCarry) { return false; }
            if (!m_freeSlots.TryPop(result: out var slot)) {
                m_slotMisses++;
                return false;
            }
            // The upload opens on the frame thread, which never makes a block: a growth or a chunk the pool lacks a block
            // for is made on the provisioning thread and refused as deferred, and the next upload tries again.
            using var deferral = GpuMemoryProvisioning.Defer();

            try {
                if (m_staged.Count == 0) {
                    // Grown first, so every word an export allocated lies inside the region before any is owed.
                    var need = ((long)m_arena.Words * sizeof(uint));

                    if (need > m_region.ByteCount) {
                        var replaced = m_region.Grow(byteCount: (sizeof(uint) * GpuCapacity.Headroom(required: m_arena.Words, ceiling: (m_region.MostBytes / sizeof(uint)), divisor: 8)));

                        // The carry out of the replaced buffer is recorded below into an upload that is submitted only
                        // at its residency's CloseUpload, after other residencies' uploads have opened and polled this
                        // queue (SdfWorldPasses.RendersScheduled opens every upload before it closes any), so the
                        // replaced buffer is held until that upload is submitted, not only until the carry is recorded.
                        m_retired.Hold(item: replaced, pendingUse: () => (m_region.OwesCarry || (m_unsubmitted > 0)));
                        m_coverOwed = true;
                    }
                    if (m_coverOwed) { Cover(); }
                    // The region let the exact source go when its last copy left nothing owed.
                    m_region.Shadow(source: new Source(owner: this), shadowBytes: 0L, exact: true);
                    takenBytes = TakeChunks(mostBytes: mostBytes);
                    m_largestTake = Math.Max(val1: m_largestTake, val2: takenBytes);
                }
                m_region.Flush(slot: slot);
            } catch (GpuMemoryRefusedException) {
                // What the region owes stays owed, and the staged chunks stay staged, so the next upload flushes them
                // again rather than completing chunks no copy carried.
                takenBytes = 0L;
                m_freeSlots.Push(item: slot);
                m_refusals++;
                return false;
            }

            m_carryUnsubmitted |= m_region.OwesCarry;
            GpuRegionCopyRecording.RecordFlushed(commandBuffer: commandBuffer, readers: readers, recorder: recorder, region: m_region, slot: slot);

            var carried = m_staged.ToArray();

            m_staged.Clear();
            m_unsubmitted++;
            m_retired.Hold(item: new SlotUse(store: this, slot: slot, chunks: carried), pendingUse: () => (m_unsubmitted > 0));
            return true;
        }
    }
    // Fits a mapped region's chunks to the arena's live allocations: gives back every whole chunk no allocation touches,
    // which no query reads and whose owed words the region drops, then backs every chunk an allocation touches, so a
    // freed prefix or geometry costs no device memory once its chunks hold nothing live. A chunk given back is released
    // once the uploads recorded before now have been submitted and completed. Throws GpuMemoryRefusedException, leaving
    // the fit owed, when the device refuses a chunk. Under the gate.
    private void Cover() {
        if (!m_region.Mapped) { m_coverOwed = false; return; }

        var chunk = m_region.MappedChunkBytes;
        var size = m_region.ByteCount;
        var chunks = ((int)size.CeilingDivide(divisor: chunk));
        var chunkWords = (chunk / sizeof(uint));

        if (m_covered.Length < chunks) { m_covered = new bool[chunks]; }
        Array.Clear(array: m_covered, index: 0, length: chunks);
        foreach (var (start, words) in m_arena.Live) {
            var last = Math.Min(val1: (chunks - 1), val2: ((int)((start + words - 1L) / chunkWords)));

            for (var index = ((int)(start / chunkWords)); (index <= last); index++) { m_covered[index] = true; }
        }
        for (var index = 0; (index < chunks); index++) {
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if (m_covered[index] || (bytes != chunk) || !m_region.IsBacked(bytes: bytes, offset: offset)) { continue; }
            var release = m_region.UnmapRange(bytes: bytes, offset: offset);

            m_unmappedBytes += ((long)release.Bytes);
            m_retired.Hold(item: release, pendingUse: () => (m_unsubmitted > 0));
        }
        // The backing every chunk to back needs is asked for once, so a deferring thread's missing blocks are made at once.
        var backing = 0L;

        for (var index = 0; (index < chunks); index++) {
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if (m_covered[index] && !m_region.IsBacked(bytes: bytes, offset: offset)) { backing += chunk; }
        }
        m_region.EnsureMappedRoom(bytes: backing);
        for (var index = 0; (index < chunks); index++) {
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if (m_covered[index] && !m_region.IsBacked(bytes: bytes, offset: offset)) { m_region.MapRange(bytes: bytes, offset: offset); }
        }
        m_coverOwed = false;
    }
    // Whether a begun upload has a chunk or its root ready to take.
    private bool HasOwed() {
        foreach (var upload in m_uploads) {
            if (upload.Ready) { return true; }
        }
        return false;
    }
    // Moves chunks from the begun uploads, in order, into the region's owed words, until about `mostBytes` (at least one
    // chunk's); answers the bytes moved.
    private long TakeChunks(long mostBytes) {
        var bytes = 0L;
        var most = Math.Max(val1: mostBytes, val2: SdfGpuWork.UploadChunkBytes);

        for (var index = 0; (index < m_uploads.Count) && (bytes < most);) {
            var upload = m_uploads[index];

            if (!upload.TryTake(chunk: out var chunk)) {
                index++;
                continue;
            }
            m_region.OweSourced(offset: (chunk.Word * 4L), length: (chunk.Count * 4L));
            m_staged.Add(item: chunk);
            bytes += (chunk.Count * 4L);
            upload.Bytes += (chunk.Count * 4L);
            m_recorded++;
            m_recordedBytes += (chunk.Count * 4L);
            // An upload whose root is taken owes nothing more.
            if (chunk.IsRoot) { m_uploads.RemoveAt(index: index); }
        }
        return bytes;
    }
    /// <summary>Reports that the upload a residency recorded the region's owed copies into has been submitted.</summary>
    internal void SubmittedOwed() {
        lock (m_gate) {
            if (m_unsubmitted > 0) { m_unsubmitted--; }
            if (m_unsubmitted == 0) { m_carryUnsubmitted = false; }
        }
    }
    /// <summary>Releases what the device has finished reading, on the frame thread: the slots of completed uploads, which
    /// land their chunks and root the uploads whose root words they carried.</summary>
    internal void Service() {
        if (!m_gate.TryEnter()) { return; }
        try {
            if (m_disposed) { return; }
            if (m_retired.Count > 0) { m_retired.Poll(timeline: m_device.Services.QueueSubmitter.Timeline, release: static item => item.Dispose()); }
            // Gives back the chunks frees left uncovered; a chunk the device refuses is backed at the next upload's fit.
            if (m_coverOwed) {
                using var deferral = GpuMemoryProvisioning.Defer();

                try { Cover(); } catch (GpuMemoryRefusedException) { m_refusals++; }
            }
        } finally {
            m_gate.Exit();
        }
    }

    /// <summary>Describes the store for <c>world.residency</c>: its region's bytes, its arena's words and geometries, the
    /// geometries more than one claimant holds, and its uploads, chunks and refusals.</summary>
    /// <returns>One line.</returns>
    internal string Describe() {
        lock (m_gate) {
            if (m_disposed) { return "probe-scenes disposed"; }

            var bytes = m_region.OwnedBytes;
            var shared = 0;
            var sharedWords = 0L;

            foreach (var (geometry, placement) in m_arena.Geometries) {
                if (placement.Claims.Count < 2) { continue; }
                shared++;
                sharedWords += geometry.GpuWords;
            }
            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"probe-scenes device-bytes={bytes.DeviceLocal} upload-bytes={bytes.HostVisible} words={m_arena.Words} live-bytes={m_arena.LiveWords * sizeof(uint)} unmapped-bytes={m_unmappedBytes} geometries={m_arena.Geometries.Count} geometries-shared={shared} shared-bytes={sharedWords * sizeof(uint)} uploads={m_begun} rooted={m_rooted} withdrawn={m_withdrawn} faulted={Interlocked.Read(ref m_faulted)} pending={m_uploads.Count} chunks={m_recorded} recorded-bytes={m_recordedBytes} largest-take={m_largestTake} slot-misses={m_slotMisses} refusals={m_refusals}");
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
            m_retired.Release(completed: ulong.MaxValue, release: static item => item.Dispose());
            foreach (var chunk in m_staged) { chunk.Dispose(); }
            m_staged.Clear();
            m_uploads.Clear();
            m_region.Dispose();
            m_hostCopies.Dispose();
        }
    }

    // An upload slot coming back once the upload that recorded into it has completed: its chunks have landed.
    private sealed class SlotUse(SdfMeshProbeScenes store, int slot, Chunk[] chunks) : IDisposable {
        public void Dispose() {
            foreach (var chunk in chunks) {
                var upload = chunk.Upload;

                if (!store.m_disposed) {
                    if (!chunk.IsRoot) {
                        store.m_arena.Complete(export: upload.Export!, word: chunk.Word, count: chunk.Count);
                    } else if (!upload.Withdrawn) {
                        upload.Rooted = true;
                        upload.Wake();
                    }
                }
                chunk.Dispose();
            }
            if (store.m_disposed) { return; }
            store.m_landed++;
            store.m_region.Retire(slot: slot);
            store.m_freeSlots.Push(item: slot);
        }
    }

    // The region's exact source while a flush stages the owed chunks: it answers each run from the chunks that owe it.
    // Two claimants' chunks may owe the same geometry words, which hold the same values, so either answers.
    private sealed class Source(SdfMeshProbeScenes owner) : IGpuRegionSource {
        public void WriteWords(IGpuStorageBuffer buffer, ulong destinationOffsetBytes, int word, int count) {
            var chunks = owner.m_staged;

            while (count > 0) {
                Chunk? covering = null;
                var next = int.MaxValue;

                foreach (var chunk in chunks) {
                    if ((chunk.Word <= word) && (word < (chunk.Word + chunk.Count))) { covering = chunk; break; }
                    if (chunk.Word > word) { next = Math.Min(val1: next, val2: chunk.Word); }
                }
                // An exact region asks only for words a chunk owed; a word no chunk holds is written zero.
                var take = ((covering is null)
                    ? Math.Min(val1: Math.Min(val1: count, val2: (next - word)), val2: Zeros.Length)
                    : Math.Min(val1: count, val2: ((covering.Word + covering.Count) - word)));

                buffer.Write<uint>(data: ((covering is null) ? Zeros.AsSpan(start: 0, length: take) : covering.Words.Slice(start: (word - covering.Word), length: take)), destinationOffsetBytes: destinationOffsetBytes);
                destinationOffsetBytes += (((ulong)take) * sizeof(uint));
                word += take;
                count -= take;
            }
        }
    }

    /// <summary>One claimant's scene on its way into the store: its export, created by its cut, the chunks the cut makes
    /// of the words the arena does not hold yet, and its root words last. The cut runs as background jobs of its
    /// claimant's irradiance volume (<see cref="CutJob"/>, <see cref="JobClass.Lighting"/>), a unit at a time, and hands
    /// its chunks over through a bounded channel the store's take drains; a cut that finds the channel full parks, holding
    /// no worker, and the take that makes room submits it again.</summary>
    internal sealed class Upload : IDisposable {
        private const int ChunkCapacity = (SdfGpuWork.MostUploadJobBytes / SdfGpuWork.UploadChunkBytes);
        // Whether a cut job owns the cut (Owned: queued or running, the one writer of the cut's state) or none does
        // (Parked: the channel was full), so exactly one side wakes a parked cut: the take that makes room, or the
        // cancellation that ends it.
        private const int Owned = 0;
        private const int Parked = 1;

        private readonly SdfMeshProbeScenes m_store;
        private readonly Action m_rooted;
        // Bounded at the chunks one residency's upload may take (RecordOwed's most, at most SdfGpuWork.MostUploadJobBytes),
        // so the cut has made a whole upload's worth ahead of each take.
        private readonly Channel<Chunk> m_chunks = Channel.CreateBounded<Chunk>(new BoundedChannelOptions(ChunkCapacity) { SingleReader = true, SingleWriter = true });
        private readonly CancellationTokenSource m_cancel = new();
        private readonly JobPool m_pool;
        private readonly JobOwner m_owner;
        // Completes as the cut ends: with every chunk and the root handed over, cancelled, or with the fault that ended it.
        private static readonly Puck.Abstractions.Waiting.WaitReason CutEndReason = new(Subsystem: "sdf", WaitsFor: "a canceled probe scene upload's cut to end");

        private readonly TaskCompletionSource m_work = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        private Chunk? m_root;
        // The cut's state, the owning job's alone: the run of the export's changed words it cuts next, the word within it,
        // and a chunk made that the full channel did not take yet.
        private int m_run;
        private int m_offset;
        private Chunk? m_pending;
        private int m_cut = Owned;
        // The job that owns the cut or last did, which a cancellation cancels.
        private CutJob? m_job;

        internal Upload(SdfMeshProbeScenes store, object claimant, SdfMeshIrradianceScene scene, IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> placements, long placementVersion, Action rooted, (JobPool Pool, JobOwner Owner) jobs) {
            m_store = store;
            m_rooted = rooted;
            (m_pool, m_owner) = jobs;
            Claimant = claimant;
            Scene = scene.Acquire();
            PlacementVersion = placementVersion;
            Placements = scene.CaptureGpuPlacements(placements);
        }

        internal object Claimant { get; }
        internal SdfMeshIrradianceScene Scene { get; }
        internal long PlacementVersion { get; }
        internal IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> Placements { get; }
        internal SdfMeshIrradianceScene.GpuExport? Export { get; set; }
        // The bytes recorded for the upload, under the store's gate.
        internal long Bytes { get; set; }
        // Whether the claimant withdrew it, under the store's gate.
        internal bool Withdrawn { get; set; }
        /// <summary>Gets whether the upload's root words have landed: the claimant may publish it.</summary>
        internal bool Rooted { get => Volatile.Read(ref m_rootedFlag); set => Volatile.Write(ref m_rootedFlag, value); }
        private bool m_rootedFlag;
        internal Task Work => m_work.Task;
        internal bool Cancelled => m_cancel.IsCancellationRequested;
        // Whether a chunk or the root is ready to take, under the store's gate.
        internal bool Ready => (m_chunks.Reader.Count > 0) || (m_work.Task.IsCompletedSuccessfully && m_chunks.Reader.Completion.IsCompleted && (Volatile.Read(ref m_root) is not null));
        // Whether the cut is still making the scene's chunks with nothing handed over to take: the upload waits on host
        // work, not on a residency's upload to carry it. A moment's state, read from any thread.
        internal bool Cutting => (!m_work.Task.IsCompleted && !Ready);

        // Submits the cut's first job: it creates the export, then cuts.
        internal void Start() => Resume();

        // One unit of the cut, on a pool worker, by the job that owns it: the export first, then chunks until the unit's
        // bound has passed, the channel is full (the cut parks) or every chunk and the root are handed over.
        private JobStep Cut(JobUnit unit) {
            try {
                m_cancel.Token.ThrowIfCancellationRequested();
                if (Export is null) {
                    _ = m_store.CreateExport(upload: this);
                    if (unit.Spent) { return JobStep.Continue; }
                }

                var export = Export!;

                while (true) {
                    m_cancel.Token.ThrowIfCancellationRequested();
                    if (m_pending is { } pending) {
                        if (!m_chunks.Writer.TryWrite(item: pending)) { return Park(); }
                        m_pending = null;
                    }
                    if (m_run == export.Changed.Count) {
                        // Every byte the device still needs is now owned by a chunk. The arena
                        // retains placement descriptors, not a second copy of the traversal tables.
                        Scene.ReleaseHierarchy();
                        Volatile.Write(ref m_root, new Chunk(upload: this, word: export.Prefix, root: [export.Root, export.Instances]));
                        m_chunks.Writer.Complete();
                        _ = m_work.TrySetResult();
                        return JobStep.Done;
                    }
                    if (unit.Spent) { return JobStep.Continue; }

                    var (word, count) = export.Changed[m_run];
                    var take = Math.Min(count - m_offset, SdfGpuWork.UploadChunkBytes / sizeof(uint));
                    var chunk = new Chunk(upload: this, word: word + m_offset, words: OwnedBuffer<uint>.OfLength(allocator: null, clear: false, length: take));

                    try {
                        if (!export.TryRead(word + m_offset, chunk.Written)) {
                            chunk.Dispose();
                            return JobStep.Continue;
                        }
                    } catch {
                        chunk.Dispose();
                        throw;
                    }
                    m_pending = chunk;
                    m_offset += take;
                    if (m_offset >= count) {
                        m_run++;
                        m_offset = 0;
                    }
                }
            } catch (OperationCanceledException cancelled) when (cancelled.CancellationToken == m_cancel.Token) {
                End(fault: null);
                return JobStep.Done;
            } catch (Exception exception) {
                End(fault: (exception is OperationCanceledException && m_cancel.IsCancellationRequested) ? null : exception);
                return JobStep.Done;
            }
        }
        // Parks the cut behind a full channel: no job owns it until a take makes room and wakes it (Woken) or a cancellation
        // ends it (Cancel), unless either came as it parked, when this job keeps it and its next unit goes on or ends.
        // Answers the unit's step.
        private JobStep Park() {
            _ = Interlocked.Exchange(location1: ref m_cut, value: Parked);
            if (((m_chunks.Reader.Count < ChunkCapacity) || m_cancel.IsCancellationRequested) && (Interlocked.CompareExchange(location1: ref m_cut, value: Owned, comparand: Parked) == Parked)) {
                return JobStep.Continue;
            }
            return JobStep.Done;
        }
        // Submits a job that owns the cut: its first, or the one a parked cut wakes with. A pool or owner that no longer
        // takes jobs ends the cut cancelled.
        private void Resume() {
            var job = new CutJob(upload: this);

            Volatile.Write(location: ref m_job, value: job);
            try {
                m_pool.Submit(channel: null, job: job, owner: m_owner);
            } catch (ObjectDisposedException) {
                End(fault: null);
                return;
            }
            // A pool that settles cancels a job submitted to it at once, and it runs no unit.
            if (job.Status == JobStatus.Cancelled) { End(fault: null); }
        }
        // Ends the cut, cancelled or with a fault: the chunk it held goes, and the work completes.
        private void End(Exception? fault) {
            Interlocked.Exchange(ref m_pending, null)?.Dispose();
            if (fault is null) { _ = m_work.TrySetCanceled(cancellationToken: m_cancel.Token); }
            else if (m_work.TrySetException(exception: fault)) { _ = Interlocked.Increment(ref m_store.m_faulted); }
        }
        // Wakes a cut parked behind the full channel once a take has made room.
        private void Woken() {
            if (Interlocked.CompareExchange(location1: ref m_cut, value: Owned, comparand: Parked) == Parked) { Resume(); }
        }

        // Takes the next chunk, then the root once the cut has handed over every chunk. Under the store's gate.
        internal bool TryTake([NotNullWhen(true)] out Chunk? chunk) {
            if (m_chunks.Reader.TryRead(out chunk)) {
                Woken();
                return true;
            }
            // The cut's completion alone can race an empty TryRead: the writer may have queued its last item since it.
            chunk = ((m_work.Task.IsCompletedSuccessfully && m_chunks.Reader.Completion.IsCompleted) ? Interlocked.Exchange(ref m_root, null) : null);
            return chunk is not null;
        }
        internal void Wake() => m_rooted();
        // Cancels the cut: a parked one ends here; one whose job no worker has taken ends as the pool settles that job,
        // which then runs no unit; one a worker runs ends at its next chunk.
        internal void Cancel() {
            m_cancel.Cancel();
            if (Interlocked.CompareExchange(location1: ref m_cut, value: Owned, comparand: Parked) == Parked) {
                End(fault: null);
                return;
            }
            if (Volatile.Read(location: ref m_job) is { } job) {
                job.Cancel();
                if (job.IsSettled && (Volatile.Read(location: ref m_job) == job)) { End(fault: null); }
            }
        }

        // One job of the cut, in its volume's order at the upload's rank: each unit is the cut's (Cut).
        private sealed class CutJob(Upload upload) : BackgroundJob, ISdfRankedJob {
            public int Rank => SdfMeshIrradiance.UploadRank;

            protected override JobStep RunUnit(JobUnit unit) => upload.Cut(unit: unit);
        }

        public void Dispose() {
            Cancel();
            // The canceled cut ends at its next chunk or as the pool settles its job, however it ends (the claimant
            // reports a packing fault; teardown still releases): the disposal settles for it through the door.
            try { Puck.Abstractions.Waiting.HostWaits.Settle(reason: in CutEndReason, source: "Puck.SdfVm", task: m_work.Task); }
            finally { Release(); }
        }
        /// <summary>Lets go of an upload whose cut has ended (its <see cref="Work"/> completed: a rooted upload's has,
        /// since its root is taken only after), with nothing to settle, so a gate may stand around it.</summary>
        internal void Retire() {
            if (!m_work.Task.IsCompleted) {
                throw new InvalidOperationException(message: "a scene upload retires only once its cut has ended; dispose one still cutting");
            }

            Release();
        }
        private void Release() {
            while (m_chunks.Reader.TryRead(out var chunk)) { chunk.Dispose(); }
            Interlocked.Exchange(ref m_pending, null)?.Dispose();
            Interlocked.Exchange(ref m_root, null)?.Dispose();
            Scene.Dispose();
            m_cancel.Dispose();
        }
    }

    /// <summary>A run of an upload's words, read from its export on the upload's worker, or its root words.</summary>
    // A run of the scene's words an upload copies: a part of the export, in native storage the chunk owns, or the root
    // words, which hold no storage of their own.
    internal sealed class Chunk : IDisposable {
        private readonly OwnedBuffer<uint>? m_words;
        private readonly uint[]? m_root;
        private int m_disposed;

        internal Chunk(Upload upload, int word, OwnedBuffer<uint> words) {
            Upload = upload;
            Word = word;
            m_words = words;
            Count = words.Length;
        }
        internal Chunk(Upload upload, int word, uint[] root) {
            Upload = upload;
            Word = word;
            m_root = root;
            Count = root.Length;
        }

        internal Upload Upload { get; }
        internal int Word { get; }
        internal int Count { get; }
        internal bool IsRoot => (m_root is not null);
        internal ReadOnlySpan<uint> Words => ((m_root is not null) ? m_root : m_words!.GetSpan());
        // The export's words land here once, on the upload's worker, before the chunk is handed over.
        internal Span<uint> Written => m_words!.GetSpan();

        public void Dispose() {
            if (Interlocked.Exchange(ref m_disposed, 1) == 0) { m_words?.Dispose(); }
        }
    }
}
