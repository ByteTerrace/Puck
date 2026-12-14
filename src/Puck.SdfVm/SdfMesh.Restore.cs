using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

// A published mesh's planes (positions, indices, normals and triangle materials, its own and its coarser levels') are
// read to write the mesh's words into a mesh region (SdfMeshRegion.WriteMesh), which then draws from the region, and
// otherwise only by builds and queries that read them for a moment (the irradiance scene's build, the far product, the
// trace judge, a renumbering). A mesh the library published from its store therefore lets them go once nothing needs
// them, and takes them back from the store when something does: a relocation, a grown draw reserve, another residency's
// region, a renumbered variant landing, a region copy whose runs coarsened over the mesh's words, or a build's read.
//
// Invariant: a mesh's planes are read only under a hold (Held), and freed only when no need is held. Enforced in two
// places: the planes are private to the mesh and to its levels' storage, and Held, which only Hold makes (holding a need
// and waiting for or running the restore), is the one door that hands them out, so a reader cannot reach a plane
// without a need; and Restorable counts needs, frees at zero and reports resident only after a restore's copy, under
// one gate. A view kept past its hold reads a freed plane and throws, since each is an OwnedBuffer whose memory views
// read past its zero length; a view taken by a chunk or a renumbered variant reads the restored storage again, the
// buffer being the view's memory manager. The members, vertex members and influences are kept for the mesh's
// lifetime and need no hold.
public sealed partial record SdfMesh {
    // A remapped mesh can share geometry with another paint. Its palette belongs to that mesh and level
    // and survives streaming of the triangle planes. The weak key follows the lifetime of the mesh header.
    // Keep this read-side cache out of the mesh type initializer, which runs in the contouring bake.
    private static class Palettes {
        internal static readonly CodeDerivedTable<SdfMesh, uint[][]> Levels = new();
    }

    internal ReadOnlySpan<uint> MaterialOffsets(int level) {
        if (!HasTriangleMaterials || Lost) { return [0u]; }
        var levels = Palettes.Levels.GetValue(this, static mesh => new uint[mesh.Levels.Count + 1][]);
        if (Volatile.Read(ref levels[level]) is { } cached) { return cached; }

        using var held = Hold();
        var triangles = held.LevelMaterials(level).Span;
        if (triangles.IsEmpty) { return [0u]; }
        var offsets = new HashSet<uint>();
        var last = triangles[0];
        offsets.Add(last);
        foreach (var material in triangles[1..]) {
            if (material != last) { offsets.Add(material); last = material; }
        }
        var palette = offsets.ToArray();
        return Interlocked.CompareExchange(ref levels[level], palette, null) ?? palette;
    }

    // Shading reads the palette on the frame thread, possibly long after a landing.
    // Compute it while publication still owns the planes. A later read needs no restore.
    private void KeepPalette() {
        if (!HasTriangleMaterials) { return; }
        for (var level = 0; level <= Levels.Count; level++) { _ = MaterialOffsets(level: level); }
    }

    private Restorable? m_restorable;

    // A mesh prints its counts: its joined indices may be absent and its planes let go.
    private bool PrintMembers(System.Text.StringBuilder builder) {
        _ = builder.Append(provider: CultureInfo.InvariantCulture, handler: $"Vertices = {VertexCount}, Triangles = {TriangleCount}, Levels = {Levels.Count}, Chunks = {Chunks.Count}, Resident = {Resident}");
        return true;
    }

    /// <summary>Gets whether the mesh's planes are in memory: always, unless the library published it from its store and
    /// nothing has held it since they landed.</summary>
    internal bool Resident => (m_restorable?.Resident ?? true);
    /// <summary>Gets whether the store could not restore the mesh's planes, so the mesh can never be read again and its
    /// group bakes again (<see cref="SdfMeshLibrary.LostRevision"/>).</summary>
    internal bool Lost => (m_restorable?.Lost ?? false);
    /// <summary>Gets whether the mesh's planes can be let go and restored, which a plane read through a hold must not
    /// outlive; a mesh that cannot keeps its planes for as long as anything references them.</summary>
    internal bool LetsGoPlanes => (m_restorable is not null);

    /// <summary>Holds a need for the mesh's planes: they stay in memory, or come back from the store off the caller's
    /// thread, until the matching <see cref="Unneed"/>. A need reads nothing; a reader takes a hold.</summary>
    internal void Need() => m_restorable?.Need();
    /// <summary>Releases a need <see cref="Need"/> took; the last one lets the planes go.</summary>
    internal void Unneed() => m_restorable?.Unneed();
    /// <summary>Holds a need on the mesh's planes. A host pump only requests missing planes. Other callers can
    /// help a restore, but leave a deferred read to pool admission. Check <see cref="Held.Readable"/> before use.</summary>
    /// <returns>The hold, which releases its need when disposed.</returns>
    public Held Hold() {
        m_restorable?.NeedResident();
        return new Held(mesh: this);
    }

    /// <summary>A need on a mesh's planes, released when disposed: the one door to the mesh's positions, indices, normals
    /// and triangle materials and its levels' (<see cref="SdfMeshRegion.WriteMesh"/>). Only <see cref="Hold"/> creates
    /// one. Read a memory view only while its hold stands.</summary>
    public readonly ref struct Held {
        internal Held(SdfMesh mesh) => (Mesh, Readable) = (mesh, mesh.Resident);

        /// <summary>Gets the held mesh.</summary>
        public SdfMesh Mesh { get; }
        /// <summary>Gets whether the planes were resident when this hold began. A pending or lost mesh reads empty
        /// for the whole hold, even if an asynchronous restore finishes meanwhile.</summary>
        public bool Readable { get; }

        /// <summary>Gets the object-space vertex positions.</summary>
        public ReadOnlyMemory<Vector3> Positions => (Readable ? Mesh.m_positions : default);
        /// <summary>Gets three vertex indices per triangle.</summary>
        /// <exception cref="InvalidOperationException">The mesh is a published chunked mesh, which keeps no joined
        /// indices: its chunks hold its triangles, and only they are drawn, traced and stored.</exception>
        public ReadOnlyMemory<uint> Indices => (Readable ? Mesh.JoinedIndices : default);
        /// <summary>Gets one object-space normal per vertex, or none.</summary>
        public ReadOnlyMemory<Vector3> Normals => (Readable ? Mesh.m_normals : default);
        /// <summary>Gets one palette entry per triangle, added to its draw's material, or none.</summary>
        public ReadOnlyMemory<uint> TriangleMaterials => (Readable ? Mesh.m_triangleMaterials : default);

        /// <summary>Returns a level's indices: the mesh's own for level zero, else those of
        /// <see cref="SdfMesh.Levels"/> at one less.</summary>
        /// <param name="level">The level, from zero to <see cref="SdfMesh.Levels"/>' count.</param>
        /// <returns>The level's indices.</returns>
        public ReadOnlyMemory<uint> LevelIndices(int level) => ((level == 0) ? Indices : (Readable ? Mesh.Levels[(level - 1)].UnheldIndices : default));
        /// <summary>Returns a level's triangle materials, as <see cref="LevelIndices"/> numbers levels.</summary>
        /// <param name="level">The level, from zero to <see cref="SdfMesh.Levels"/>' count.</param>
        /// <returns>The level's triangle materials, or none for a mesh without them.</returns>
        public ReadOnlyMemory<uint> LevelMaterials(int level) => ((level == 0) ? TriangleMaterials : (Readable ? Mesh.Levels[(level - 1)].UnheldMaterials : default));

        /// <summary>Releases the need.</summary>
        public void Dispose() => Mesh.Unneed();
    }

    /// <summary>Describes the process's restorable mesh storage: the parts let go and taken back, their bytes, and the
    /// restores the store could not answer.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public static string DescribeRestores() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"mesh-releases={Interlocked.Read(location: ref Releases)} mesh-released-bytes={Interlocked.Read(location: ref ReleasedBytes)}B mesh-restores={Interlocked.Read(location: ref Restores)} mesh-restored-bytes={Interlocked.Read(location: ref RestoredBytes)}B mesh-restore-deferrals={Interlocked.Read(location: ref RestoreDeferrals)} mesh-frame-restore-requests={Interlocked.Read(location: ref FrameRequests)} mesh-frame-restore-waits={Interlocked.Read(location: ref FrameWaits)} mesh-restore-misses={Interlocked.Read(location: ref RestoreMisses)} mesh-released-now={Interlocked.Read(location: ref ReleasedNow)}B");

    /// <summary>The seconds a published mesh's planes stand resident with no need before they go
    /// (<see cref="ReleaseIdle"/>): long enough for the reads that follow a landing to find them resident.</summary>
    public const double IdleSeconds = 5.0;

    // First deadlines arrive in clock order and take constant time to enqueue. Only a deadline extended by a
    // later reader needs ordered reinsertion. Across both queues a storage has at most one pending timer.
    private static readonly Queue<(Restorable Storage, long Stamp)> Idle = new();
    private static readonly Lock IdleGate = new();
    private static class Renewed {
        internal static readonly PriorityQueue<Restorable, long> Due = new();
    }

    /// <summary>Lets go of the planes of every published mesh that has stood unneeded for <see cref="IdleSeconds"/>, or of
    /// every unneeded one when <paramref name="all"/> is set: a residency calls it once a frame, with the window. Memory
    /// pressure never shortens the window, since the reads that follow a landing restore what it lets go early. The
    /// planes come back from the store when next held.</summary>
    /// <param name="all">Whether to let go of every unneeded mesh's planes, however recently it idled: a law that makes
    /// the next hold restore them.</param>
    public static void ReleaseIdle(bool all = false) {
        var cutoff = (all ? long.MaxValue : (System.Diagnostics.Stopwatch.GetTimestamp() - ((long)(IdleSeconds * System.Diagnostics.Stopwatch.Frequency))));

        SdfMeshIrradianceScene.TraceRows.ReleaseIdle(cutoff);
        while (true) {
            Restorable next;

            lock (IdleGate) {
                if (Idle.TryPeek(out var first) && first.Stamp <= cutoff) {
                    next = Idle.Dequeue().Storage;
                } else if (Renewed.Due.TryPeek(out _, out var stamp) && stamp <= cutoff) {
                    next = Renewed.Due.Dequeue();
                } else { return; }
            }
            next.FreeIfIdle(cutoff);
        }
    }

    private static long Releases;
    private static long ReleasedBytes;
    private static long Restores;
    private static long RestoredBytes;
    private static long RestoreMisses;
    private static long RestoreDeferrals;
    private static long FrameRequests;
    private static long FrameWaits;
    private static long ReleasedNow;

    // The parts one NativeCopy of a store-published mesh may let go, shared by its chunks and every renumbered variant,
    // which view the same buffers, the store entry that restores them, and the material ids, by place, its triangle
    // materials were first written in (SdfMeshStorage.WritesMaterialsIn; null for the entry's own ids).
    // Invariant: a restored plane holds the words it held before it was let go. The entry's triangle materials are in its
    // canonical ids, which a decode for a taking group and a bake's published copy both renumber, so a restore writes them
    // in `materials` again (SdfMeshStoreDecoder.TryDecode's restoring mode, SdfMeshMaterials.RemapOf), or every reader of the restored planes (the
    // region's landing, the irradiance scene's copies) reads the entry's place numbers as program material ids. Enforced
    // here, the one place a restore decodes.
    private sealed class Restorable(SdfMeshLibrary library, UInt128 identity, SdfMeshGeometry geometry, int[]? materials) {
        private readonly Lock m_gate = new();
        // Each block with its plane, the piece and level it holds, the payload that owns it and the length it holds while
        // resident, which a restore must find again. A block leaves its list when its payload's last claim goes
        // (Detach), before the payload disposes it.
        private readonly List<Entry<Vector3>> m_vectors = [];
        private readonly List<Entry<uint>> m_words = [];

        private int m_needs;
        // When the planes last stood resident with no need, which names their entry in the idle queue.
        private long m_idleSince;
        private bool m_idleQueued;
        // Written under the gate; read without it, so the frame thread never waits on a restore's copy. The write that
        // makes it Resident follows the copy, so a reader that sees Resident sees the restored parts.
        private volatile State m_state;
        // The bytes the blocks hold while resident.
        private long m_bytes;
        // Whether a job's attempt or a NeedResident caller has claimed the restore, the attempt while a job's holds it, and
        // the event the others wait on: set as the restore ends, and as an attempt's turn comes free or its bytes come in.
        private bool m_running;
        // A refused caller must not steal the read again before pool admission.
        private bool m_deferred;
        private Attempt? m_attempt;
        private ManualResetEventSlim? m_done;

        public bool Lost => (m_state == State.Lost);
        public bool Resident => (m_state == State.Resident);

        // A piece of -1 names a chunked mesh's joined plane (its positions, normals or triangle materials), which its chunks
        // view in order; a level counts from zero among the mesh's coarser levels.
        public void Add(Plane plane, int piece, Payload owner, OwnedBuffer<Vector3>? block) {
            if (block is null) { return; }
            m_vectors.Add(item: new(Plane: plane, Piece: piece, Level: 0, Block: block, Length: block.Length, Owner: owner));
            m_bytes += (((long)block.Length) * (3 * sizeof(float)));
            owner.Restorable = this;
        }
        public void Add(Plane plane, int piece, int level, Payload owner, OwnedBuffer<uint>? block) {
            if (block is null) { return; }
            m_words.Add(item: new(Plane: plane, Piece: piece, Level: level, Block: block, Length: block.Length, Owner: owner));
            m_bytes += (((long)block.Length) * sizeof(uint));
            owner.Restorable = this;
        }
        // Gives a published mesh and its chunks their restorable storage, or none when it holds nothing to let go.
        public static SdfMesh Attach(Restorable? restorable, SdfMesh mesh) {
            var kept = (((restorable is not null) && (restorable.m_bytes > 0)) ? restorable : null);

            if (kept is not null) { mesh.KeepPalette(); }
            mesh.m_restorable = kept;
            foreach (var chunk in mesh.Chunks) {
                if (kept is not null) { chunk.KeepPalette(); }
                chunk.m_restorable = kept;
            }
            return mesh;
        }
        // Forgets a payload's blocks as its last claim goes, before it disposes them.
        public void Detach(Payload owner) {
            lock (m_gate) {
                var freed = (m_state is State.Released or State.Restoring or State.Lost);
                var bytes = (Detach(entries: m_vectors, owner: owner) * (3 * sizeof(float))) + (Detach(entries: m_words, owner: owner) * sizeof(uint));

                m_bytes -= bytes;
                if (freed) { _ = Interlocked.Add(location1: ref ReleasedNow, value: -bytes); }
            }
        }
        // Takes a need; the first on planes let go queues their restore on the job pool its library names (RestoreQueue),
        // off the caller's thread, or ends it lost where no pool takes jobs any more.
        public void Need() {
            lock (m_gate) {
                m_needs++;
                if (m_state != State.Released) { return; }
                m_state = State.Restoring;
            }
            Enqueue();
        }
        private void Enqueue() {
            if (RestoreQueue.Of(library: library) is { } queue) {
                queue.Enqueue(restorable: this);
            } else {
                Unclaimed(queue: null);
            }
        }
        public void Unneed() {
            lock (m_gate) {
                if (m_needs <= 0) { throw new InvalidOperationException(message: "A mesh need was released twice."); }
                if ((--m_needs == 0) && (m_state == State.Resident) && (m_bytes > 0)) { IdleUnderGate(); }
            }
        }
        // The first deadline has passed. Release, cancel an active reader's timer, or arm its latest idle time.
        public void FreeIfIdle(long cutoff) {
            lock (m_gate) {
                m_idleQueued = false;
                if (m_needs != 0 || m_state != State.Resident || m_bytes == 0) { return; }
                if (m_idleSince <= cutoff) { FreeUnderGate(); }
                else {
                    lock (IdleGate) { Renewed.Due.Enqueue(element: this, priority: m_idleSince); }
                    m_idleQueued = true;
                }
            }
        }
        // Under the gate, with no need held: queues the planes to go once they have stood unneeded for IdleSeconds, so the
        // reads that follow a landing (the irradiance scene's build, the trace judge) find them resident.
        private void IdleUnderGate() {
            if (m_idleQueued) {
                m_idleSince = System.Diagnostics.Stopwatch.GetTimestamp();
                return;
            }
            lock (IdleGate) {
                m_idleSince = System.Diagnostics.Stopwatch.GetTimestamp();
                Idle.Enqueue((this, m_idleSince));
            }
            m_idleQueued = true;
        }
        // Takes a need and returns once the parts are resident or lost: a restore no job has claimed runs on the caller.
        // One a job's attempt holds is never waited on behind a queue: the caller takes over the attempt's next step (a
        // read waiting for its admission, a decode waiting for a worker or between its units), cancelling the job queued
        // for it, and runs the rest itself; it waits only while the attempt's bytes are being fetched or a unit (or another
        // caller) holds its turn, each of which ends without the pool.
        public void NeedResident() {
            Need();
            if (m_state != State.Restoring) { return; }
            if (HostWaits.PumpAllowance is not null) {
                _ = Interlocked.Increment(location: ref FrameRequests);
                return;
            }
            while (true) {
                ManualResetEventSlim? waits = null;
                Attempt? helps = null;
                RestoreJob? stale = null;
                var runs = false;

                lock (m_gate) {
                    if ((m_state != State.Restoring) || m_deferred) { return; }
                    if (!m_running) {
                        m_running = true;
                        runs = true;
                    } else if (m_attempt is { Turn: false, Step: AttemptStep.Fetch or AttemptStep.Decode } attempt) {
                        attempt.Turn = true;
                        stale = attempt.Next;
                        attempt.Next = null;
                        helps = attempt;
                    } else {
                        waits = (m_done ??= new ManualResetEventSlim(initialState: false));
                        waits.Reset();
                    }
                }
                if (runs) {
                    RunClaimed();
                    return;
                }
                if (helps is not null) {
                    stale?.Cancel();
                    Help(attempt: helps);
                    return;
                }
                // The fetch or the turn another holds ends without the pool: the caller settles for it through the door.
                if (HostWaits.PumpAllowance is not null) { _ = Interlocked.Increment(location: ref FrameWaits); }
                HostWaits.Settle(reason: in RestoreTurnReason, signal: waits!, source: "Puck.SdfVm");
            }
        }

        private static readonly WaitReason RestoreTurnReason = new(Subsystem: "sdf", WaitsFor: "a mesh restore's fetch or another holder's turn");

        // Drops a payload's entries, answering the elements they held.
        private static long Detach<T>(List<Entry<T>> entries, Payload owner) where T : unmanaged {
            var elements = 0L;

            for (var index = (entries.Count - 1); (index >= 0); index--) {
                if (!ReferenceEquals(objA: entries[index].Owner, objB: owner)) { continue; }
                elements += entries[index].Length;
                entries.RemoveAt(index: index);
            }
            return elements;
        }
        private void FreeUnderGate() {
            foreach (var entry in m_vectors) { entry.Block.Free(); }
            foreach (var entry in m_words) { entry.Block.Free(); }
            m_state = State.Released;
            _ = Interlocked.Increment(location: ref Releases);
            _ = Interlocked.Add(location1: ref ReleasedBytes, value: m_bytes);
            _ = Interlocked.Add(location1: ref ReleasedNow, value: m_bytes);
        }
        // A restore runs one of two ways, each claiming it (m_running) and reading the store entry the mesh was published
        // from, then decoding the planes back into their blocks with the gate open: while the state is Restoring nothing
        // reads the blocks (readers need Resident) and nothing frees them (Free needs Resident), and a claim on each owning
        // payload keeps its blocks from being disposed. The decode skips every plane the storage did not let go (the members,
        // vertex members and influences) and checks the entry's counts against the blocks' before it writes any (Refill).
        // The store answers what it answered at publication (the published mesh and its entry both hold what its vertex grid
        // decodes, SdfMeshVertexGrid), so the words a region writes again are the words it wrote first. Workspace pressure
        // returns the read to admission. Only a terminal failure loses the geometry.
        //
        // A NeedResident caller that finds the restore unclaimed runs it on its own thread (RunClaimed), reading and
        // decoding the entry as TryReadInto does. Otherwise a job of the restores' owner on the library's job pool claims it
        // (RestoreQueue, Open) and runs it as an attempt (Attempt): the opening unit opens the entry for asynchronous reads,
        // sizes and reserves its bytes without waiting, and starts their fetch, which completes off every thread and queues
        // the job that decodes them, admitted for the decode's peak, a bounded unit at a time (Decode); an entry whose bytes
        // the account has no room for waits for a job the pool admits for them (Fetch). No unit waits on the file or for
        // room, and a NeedResident caller takes over whatever step an attempt waits to run (Help).
        private const string NoEntry = "the store holds no entry";
        private const string Cancelled = "its restore was cancelled before it ran";

        // Runs a restore a NeedResident caller claimed, on the caller's thread.
        private void RunClaimed() {
            var claimed = new List<Payload>();
            var filled = false;
            string? failure;

            try {
                var refill = Claim(claimed: claimed);

                if (library.Disk is { } disk) {
                    // A declined entry says why: its parts no longer fit these blocks, or the read found no workspace memory.
                    filled = disk.TryReadInto(declined: out _, geometry: geometry, identity: identity, materials: out _, mesh: out _, refusal: out var refusal, storage: refill, taking: materials, restoring: true);
                    failure = (filled ? null : (refusal ?? NoEntry));
                } else {
                    failure = NoEntry;
                }
            } catch (Exception exception) {
                filled = false;
                failure = Described(exception: exception);
            }
            Publish(attempt: null, claimed: claimed, failure: failure, filled: filled);
        }
        // Claims each payload that owns a let-go block, into `claimed`, and returns the storage the decode refills: the
        // blocks the claimed payloads hold.
        private Refill Claim(List<Payload> claimed) {
            var owners = new List<Payload>();

            lock (m_gate) {
                foreach (var entry in m_vectors) { if (!owners.Contains(item: entry.Owner)) { owners.Add(item: entry.Owner); } }
                foreach (var entry in m_words) { if (!owners.Contains(item: entry.Owner)) { owners.Add(item: entry.Owner); } }
            }
            foreach (var owner in owners) {
                try {
                    owner.Acquire(cached: false);
                    claimed.Add(item: owner);
                } catch (ObjectDisposedException) {
                    // Its last claim went: Detach drops its blocks, and nothing reads them.
                }
            }
            lock (m_gate) {
                return new Refill(
                    vectors: [.. m_vectors.Where(predicate: entry => claimed.Contains(item: entry.Owner))],
                    words: [.. m_words.Where(predicate: entry => claimed.Contains(item: entry.Owner))]
                );
            }
        }
        // A sound entry that lacked workspace is still the backing for every claim. Release the failed
        // attempt's scratch and let the queue admit a fresh read. One queued attempt covers all needs.
        private void Publish(Attempt? attempt, List<Payload> claimed, bool filled, string? failure) {
            var deferred = !filled && (failure?.EndsWith(SdfMeshStore.WorkspaceRefusal, StringComparison.Ordinal) == true);
            var retry = false;

            lock (m_gate) {
                if (attempt is not null) {
                    attempt.Step = AttemptStep.Ended;
                    attempt.Turn = false;
                    attempt.Next = null;
                    m_attempt = null;
                }
                m_running = false;
                retry = deferred && (m_needs != 0) && (m_bytes > 0);
                m_deferred = retry;
                if (filled) {
                    m_state = State.Resident;
                    _ = Interlocked.Increment(location: ref Restores);
                    _ = Interlocked.Add(location1: ref RestoredBytes, value: m_bytes);
                    _ = Interlocked.Add(location1: ref ReleasedNow, value: -m_bytes);
                    if ((m_needs == 0) && (m_bytes > 0)) { IdleUnderGate(); }
                } else if (deferred) {
                    m_state = retry ? State.Restoring : State.Released;
                    _ = Interlocked.Increment(location: ref RestoreDeferrals);
                } else {
                    m_state = State.Lost;
                }
                m_done?.Set();
            }
            foreach (var owner in claimed) { owner.Release(cached: false); }
            if (retry) { Enqueue(); }
            if (!filled && !deferred) { Missed(failure: (failure ?? "unknown")); }
        }
        // Counts a restore that ended lost and loses its geometry, whose groups bake again.
        private void Missed(string failure) {
            _ = Interlocked.Increment(location: ref RestoreMisses);
            library.Lose(geometry: geometry, identity: identity, reason: failure);
        }
        private static string Described(Exception exception) => $"{exception.GetType().Name}: {exception.Message}";

        // An opening job's unit (RestoreJob): claims the restore for an attempt unless it already ran (on a NeedResident
        // caller) or another job or caller claimed it, which gives back the job's slot; a job cancelled before it claims
        // leaves the restore to its discard (Unclaimed). The attempt claims the payloads, opens the entry for asynchronous
        // reads and measures it, reserves its bytes without waiting and starts their fetch, or, where the account has no
        // room for them, queues a job the pool admits for them (Fetch); either way its turn comes free.
        private JobStep Open(RestoreJob job, JobUnit unit) {
            Attempt? attempt = null;

            lock (m_gate) {
                if ((m_state == State.Restoring) && !m_running) {
                    if (unit.CancellationRequested) { return JobStep.Done; }
                    m_running = true;
                    attempt = m_attempt = new Attempt(queue: job.Queue) { Step = AttemptStep.Open, Turn = true };
                }
            }
            // The job's slot passes to the attempt, which gives it back as it ends; one with nothing to claim gives it back now.
            if (job.TryEnd() && (attempt is null)) { job.Queue.Free(); }
            if (attempt is null) { return JobStep.Done; }

            JobAdmission admission = default;
            RestoreJob? fetch = null;
            string? failure = null;

            try {
                var refill = Claim(claimed: attempt.Claimed);

                if (library.Disk is not { } disk) {
                    failure = NoEntry;
                } else {
                    var read = attempt.Read = disk.BeginRead(geometry: geometry, identity: identity, restoring: true, storage: refill, taking: materials);

                    if (!read.Open(asynchronous: true)) {
                        failure = (read.Refusal ?? NoEntry);
                    } else if (!read.TryReserveEntry(patience: TimeSpan.Zero)) {
                        fetch = RestoreJob.Fetching(attempt: attempt, restorable: this);
                        admission = new JobAdmission(memory: read.Owner, peak: read.EntryBytes) { KeepsReservation = true };
                    }
                }
            } catch (Exception exception) {
                failure = Described(exception: exception);
            }
            if (failure is not null) {
                Finish(attempt: attempt, failure: failure, filled: false);
                return JobStep.Done;
            }
            // The fetching job holds the read before it is the attempt's, so a caller that takes its step over and ends the
            // attempt first leaves the owner its admission names alive.
            if (fetch is not null) { attempt.Hold(); }
            lock (m_gate) {
                attempt.Turn = false;
                attempt.Step = ((fetch is null) ? AttemptStep.Fetching : AttemptStep.Fetch);
                attempt.Next = fetch;
                m_done?.Set();
            }
            if (fetch is null) {
                _ = FetchThenDecode(attempt: attempt);
            } else {
                attempt.Queue.Submit(admission: admission, job: fetch);
            }
            return JobStep.Done;
        }
        // A fetching job's unit, run once the pool admitted the entry's bytes: reserves them (the admission holds them) and
        // starts their fetch. Nothing for a job whose step a NeedResident caller took over, or an attempt that ended.
        private JobStep Fetch(Attempt attempt, RestoreJob job, JobUnit unit) {
            if (!TryTakeTurn(attempt: attempt, job: job, step: AttemptStep.Fetch, unit: unit, done: out var step)) { return step; }

            string? failure = null;

            try {
                if (!attempt.Read!.TryReserveEntry(patience: TimeSpan.Zero)) { failure = $"its entry {SdfMeshStore.WorkspaceRefusal}"; }
            } catch (Exception exception) {
                failure = Described(exception: exception);
            }
            if (failure is not null) {
                Finish(attempt: attempt, failure: failure, filled: false);
            } else {
                lock (m_gate) {
                    attempt.Turn = false;
                    attempt.Step = AttemptStep.Fetching;
                    attempt.Next = null;
                    m_done?.Set();
                }
                _ = FetchThenDecode(attempt: attempt);
            }
            if (job.TryEnd()) { attempt.Unhold(); }
            return JobStep.Done;
        }
        // Waits, off every thread, for an attempt's bytes to come in (SdfMeshStore.EntryRead.FetchAsync), then queues the
        // job that decodes them, admitted for the decode's whole peak (the entry and the payload its header states), which
        // the reservation the read holds afterwards keeps.
        private async Task FetchThenDecode(Attempt attempt) {
            var read = attempt.Read!;

            await read.FetchAsync().ConfigureAwait(continueOnCapturedContext: false);

            JobAdmission admission;

            try {
                admission = (read.Ended ? default : new JobAdmission(memory: read.Owner, peak: read.DecodePeak) { KeepsReservation = true });
            } catch (Exception exception) {
                Abandoned(attempt: attempt, failure: Described(exception: exception));
                return;
            }

            var decode = RestoreJob.Decoding(attempt: attempt, restorable: this);

            // The decoding job holds the read before it is the attempt's, as a fetching job does (Open).
            attempt.Hold();
            lock (m_gate) {
                attempt.Step = AttemptStep.Decode;
                attempt.Next = decode;
                m_done?.Set();
            }
            attempt.Queue.Submit(admission: admission, job: decode);
        }
        // A decoding job's unit: decodes the entry's bytes into the blocks until the unit's budget is spent, then gives the
        // turn back, and once the read has ended publishes what it answered. Nothing for a job whose step a NeedResident
        // caller took over, or an attempt that ended.
        private JobStep Decode(Attempt attempt, RestoreJob job, JobUnit unit) {
            if (!TryTakeTurn(attempt: attempt, job: job, step: AttemptStep.Decode, unit: unit, done: out var step)) { return step; }

            var ended = true;
            var filled = false;
            string? failure;

            try {
                var read = attempt.Read!;

                ended = read.Advance(budget: unit.Budget);
                filled = (ended && read.Found);
                failure = (filled ? null : (read.Refusal ?? NoEntry));
            } catch (Exception exception) {
                failure = Described(exception: exception);
            }
            if (!ended) {
                lock (m_gate) {
                    attempt.Turn = false;
                    m_done?.Set();
                }
                return JobStep.Continue;
            }
            Finish(attempt: attempt, failure: failure, filled: filled);
            if (job.TryEnd()) { attempt.Unhold(); }
            return JobStep.Done;
        }
        // Takes an attempt's turn for the job queued to run its step: false, with the answer its unit gives, for a job no
        // longer the attempt's (a caller took the step over, or the attempt ended), which lets go of its hold, and for a
        // cancelled one, whose discard ends the attempt.
        private bool TryTakeTurn(Attempt attempt, RestoreJob job, AttemptStep step, JobUnit unit, out JobStep done) {
            done = JobStep.Done;
            lock (m_gate) {
                if (ReferenceEquals(objA: attempt.Next, objB: job) && !attempt.Turn && (attempt.Step == step)) {
                    if (unit.CancellationRequested) { return false; }
                    attempt.Turn = true;
                    return true;
                }
            }
            if (job.TryEnd()) { attempt.Unhold(); }
            return false;
        }
        // Runs the rest of an attempt whose turn a NeedResident caller took (NeedResident) on the caller's thread: the
        // entry's reservation with the store's patience and its bytes read synchronously where the attempt waited for them,
        // then the decode to its end, and publishes what it answered.
        private void Help(Attempt attempt) {
            var filled = false;
            string? failure;

            try {
                var read = attempt.Read!;

                while (!read.Advance(budget: WorkBudget.Unbounded)) { }
                filled = read.Found;
                failure = (filled ? null : (read.Refusal ?? NoEntry));
            } catch (Exception exception) {
                failure = Described(exception: exception);
            }
            Finish(attempt: attempt, failure: failure, filled: filled);
        }
        // Ends an attempt whose turn the caller holds: a read cut short abandons what it wrote into the blocks, the restore
        // publishes, and the attempt lets go of its hold on its read and gives back its slot.
        private void Finish(Attempt attempt, bool filled, string? failure) {
            try {
                if (!filled) { attempt.Read?.Abandon(); }
            } finally {
                Publish(attempt: attempt, claimed: attempt.Claimed, failure: failure, filled: filled);
                attempt.Unhold();
                attempt.Queue.Free();
            }
        }
        // Ends an attempt whose fetch met a failure outside any unit, unless a NeedResident caller holds its turn or it ended.
        private void Abandoned(Attempt attempt, string failure) {
            RestoreJob? stale;

            lock (m_gate) {
                if (attempt.Turn || (attempt.Step == AttemptStep.Ended)) { return; }
                attempt.Turn = true;
                stale = attempt.Next;
                attempt.Next = null;
            }
            stale?.Cancel();
            Finish(attempt: attempt, failure: failure, filled: false);
        }
        // Ends a restore no job will claim (its opening job discarded before it ran, or no pool to queue it on): lost, unless
        // it already ran or a caller or another job claimed it; and gives back the slot the job held.
        private void Unclaimed(RestoreQueue? queue) {
            var lost = false;

            lock (m_gate) {
                if ((m_state == State.Restoring) && !m_running) {
                    m_state = State.Lost;
                    m_done?.Set();
                    lost = true;
                }
            }
            if (lost) { Missed(failure: Cancelled); }
            queue?.Free();
        }
        // Ends the attempt a discarded fetching or decoding job was queued to run the next step of, lost, unless a caller
        // took the step over or it ended; and lets go of the job's hold.
        private void Dropped(Attempt attempt, RestoreJob job) {
            var ends = false;

            lock (m_gate) {
                if (ReferenceEquals(objA: attempt.Next, objB: job) && !attempt.Turn && (attempt.Step is AttemptStep.Fetch or AttemptStep.Decode)) {
                    attempt.Turn = true;
                    attempt.Next = null;
                    ends = true;
                }
            }
            if (ends) { Finish(attempt: attempt, failure: Cancelled, filled: false); }
            attempt.Unhold();
        }

        // The storage a restore decodes into: the blocks the storage let go that live payloads hold, each sized to the
        // length it held while resident. It takes no other plane, so the decode skips them by their stated lengths.
        private sealed class Refill(Entry<Vector3>[] vectors, Entry<uint>[] words) : SdfMeshStorage {
            private SdfMeshShape? m_shape;

            public override bool Begin(SdfMeshShape shape) {
                Abandon();
                foreach (var entry in vectors) {
                    if (Expected(level: entry.Level, piece: entry.Piece, plane: entry.Plane, shape: shape) != entry.Length) { return false; }
                }
                foreach (var entry in words) {
                    if (Expected(level: entry.Level, piece: entry.Piece, plane: entry.Plane, shape: shape) != entry.Length) { return false; }
                }
                // Once any resize can run, the codec's Abandon must be able to free the partially refilled planes.
                m_shape = shape;
                foreach (var entry in vectors) { entry.Block.Resize(clear: false, length: entry.Length, preserve: false); }
                foreach (var entry in words) { entry.Block.Resize(clear: false, length: entry.Length, preserve: false); }

                return true;
            }
            public override bool Positions(int piece, out Span<Vector3> destination) => Take(destination: out destination, entries: vectors, level: 0, piece: piece, plane: Plane.Positions);
            public override bool Normals(int piece, out Span<Vector3> destination) => Take(destination: out destination, entries: vectors, level: 0, piece: piece, plane: Plane.Normals);
            public override bool Indices(int piece, out Span<uint> destination) => Take(destination: out destination, entries: words, level: 0, piece: piece, plane: Plane.Indices);
            public override bool Materials(int piece, out Span<uint> destination) => Take(destination: out destination, entries: words, level: 0, piece: piece, plane: Plane.Materials);
            public override bool LevelIndices(int piece, int level, out Span<uint> destination) => Take(destination: out destination, entries: words, level: level, piece: piece, plane: Plane.LevelIndices);
            public override bool LevelMaterials(int piece, int level, out Span<uint> destination) => Take(destination: out destination, entries: words, level: level, piece: piece, plane: Plane.LevelMaterials);
            public override bool Members(int piece, out Span<SdfMeshMember> destination) { destination = default; return false; }
            public override bool VertexMembers(int piece, out Span<byte> destination) { destination = default; return false; }
            public override bool Influences(int piece, out Span<SdfMeshInfluence> destination) { destination = default; return false; }
            public override SdfMesh? Finish() { m_shape = null; return null; }
            // The blocks a failed decode sized hold nothing, so they are freed rather than kept while the storage is lost.
            public override void Abandon() {
                if (m_shape is null) { return; }
                m_shape = null;
                foreach (var entry in vectors) { entry.Block.Free(); }
                foreach (var entry in words) { entry.Block.Free(); }
            }

            // The span a piece's plane decodes into: its own block, or its run of a chunked mesh's joined block.
            private bool Take<T>(Entry<T>[] entries, Plane plane, int piece, int level, out Span<T> destination) where T : unmanaged {
                foreach (var entry in entries) {
                    if ((entry.Plane == plane) && (entry.Piece == piece) && (entry.Level == level)) {
                        destination = entry.Block.GetSpan();

                        return true;
                    }
                }
                foreach (var entry in entries) {
                    if ((entry.Plane == plane) && (entry.Piece < 0)) {
                        var first = 0;

                        for (var index = 0; (index < piece); index++) { first += Expected(level: level, piece: index, plane: plane, shape: m_shape!); }
                        destination = entry.Block.GetSpan().Slice(length: Expected(level: level, piece: piece, plane: plane, shape: m_shape!), start: first);

                        return true;
                    }
                }
                destination = default;

                return false;
            }
        }

        // The elements a shape gives a piece's plane, or all its pieces' together for a piece of -1.
        private static int Expected(SdfMeshShape shape, Plane plane, int piece, int level) {
            if (piece < 0) {
                var sum = 0;

                for (var index = 0; (index < shape.Pieces.Length); index++) { sum += Expected(level: level, piece: index, plane: plane, shape: shape); }
                return sum;
            }
            if (piece >= shape.Pieces.Length) { return 0; }

            var counts = shape.Pieces[piece];

            return plane switch {
                Plane.Positions => counts.Vertices,
                Plane.Normals => counts.Normals,
                Plane.Indices => counts.Indices,
                Plane.Materials => counts.Materials,
                Plane.LevelIndices => ((level < counts.Levels.Length) ? counts.Levels[level].Indices : 0),
                Plane.LevelMaterials => ((level < counts.Levels.Length) ? counts.Levels[level].Materials : 0),
                _ => 0,
            };
        }

        private enum State { Resident, Released, Restoring, Lost }

        // Where a job's attempt at a restore stands: opening its entry, waiting for a job the pool admits for the entry's
        // bytes, fetching them off every thread, decoding them, or ended.
        private enum AttemptStep : byte { Open, Fetch, Fetching, Decode, Ended }

        // One restore a job claimed (Open), from its payload claims to its publication (Finish): the claims, the store read
        // that decodes into their blocks, the step it stands at, whether a unit or a NeedResident caller holds its turn (the
        // one thread that touches the read, but for the fetch, which no thread waits on), and the job queued to run its next
        // step, all under its storage's gate; the queue whose slot it holds; and the holds on its read, its own and that of
        // each job admitted under the read's owner, the last of which disposes the read, so no admission meets a disposed
        // owner.
        private sealed class Attempt(RestoreQueue queue) {
            private int m_holds = 1;

            public RestoreQueue Queue { get; } = queue;
            public List<Payload> Claimed { get; } = [];
            public SdfMeshStore.EntryRead? Read { get; set; }
            public AttemptStep Step { get; set; }
            public bool Turn { get; set; }
            public RestoreJob? Next { get; set; }

            // Takes a hold on the read for a job admitted under its owner.
            public void Hold() => _ = Interlocked.Increment(location: ref m_holds);
            // Lets go of a hold; the last disposes the read and the owner its scratch and admissions are charged to.
            public void Unhold() {
                if (Interlocked.Decrement(location: ref m_holds) == 0) { Read?.Dispose(); }
            }
        }

        // One step of a restore as a background job of the restores' owner (RestoreQueue): the opening that claims it, a
        // fetch the pool admits the entry's bytes for, or the decode the pool admits the decode's peak for, a bounded unit
        // at a time. Each ends its claim on what it holds once (TryEnd): an opening job its slot, until it passes it to the
        // attempt it claims for; a later step its hold on its attempt's read. A job the pool discards (cancelled, or faulted
        // past its own handling) ends what it was queued for as lost (Discard).
        private sealed class RestoreJob : BackgroundJob {
            private readonly Restorable m_restorable;
            private readonly Attempt? m_attempt;
            private readonly AttemptStep m_step;
            private int m_ended;

            private RestoreJob(RestoreQueue queue, Restorable restorable, Attempt? attempt, AttemptStep step) {
                Queue = queue;
                m_restorable = restorable;
                m_attempt = attempt;
                m_step = step;
            }

            // The queue the job's restore holds a slot of.
            public RestoreQueue Queue { get; }

            public static RestoreJob Opening(RestoreQueue queue, Restorable restorable) => new(attempt: null, queue: queue, restorable: restorable, step: AttemptStep.Open);
            public static RestoreJob Fetching(Attempt attempt, Restorable restorable) => new(attempt: attempt, queue: attempt.Queue, restorable: restorable, step: AttemptStep.Fetch);
            public static RestoreJob Decoding(Attempt attempt, Restorable restorable) => new(attempt: attempt, queue: attempt.Queue, restorable: restorable, step: AttemptStep.Decode);

            // Ends the job's claim on what it holds: true for the one call that ends it.
            public bool TryEnd() => (Interlocked.Exchange(location1: ref m_ended, value: 1) == 0);
            // Ends a job the pool will not run to its end: an opening job that never claimed its restore ends the restore
            // lost (Unclaimed), and a later step ends the attempt it was queued for lost (Dropped); nothing for a job that
            // ended in its unit.
            public void Discard() {
                if (!TryEnd()) { return; }
                if (m_attempt is { } attempt) {
                    m_restorable.Dropped(attempt: attempt, job: this);
                } else {
                    m_restorable.Unclaimed(queue: Queue);
                }
            }

            /// <inheritdoc/>
            protected override JobStep RunUnit(JobUnit unit) {
                Queue.Drain();
                try {
                    return m_step switch {
                        AttemptStep.Open => m_restorable.Open(job: this, unit: unit),
                        AttemptStep.Fetch => m_restorable.Fetch(attempt: m_attempt!, job: this, unit: unit),
                        _ => m_restorable.Decode(attempt: m_attempt!, job: this, unit: unit),
                    };
                } finally {
                    // What the unit freed sits in this worker's heap until the worker returns it.
                    MemoryAccount.Shared.ReturnThreadMemory();
                }
            }
        }

        // The restores of every library on one job pool (SdfMeshJobs.Of): one owner at JobClass.Bake, since a restore brings
        // back planes the frame shows when they land (a region's landing, a renumbered variant's) and that builds and
        // judges in the bake wait on, awaited (JobUrgency.Awaited), so a cold bake's backlog never queues it; and one
        // channel, whose discard action ends
        // what a cancelled job was queued for (RestoreJob.Discard), so a pool that settles, or an owner whose jobs are
        // cancelled, ends every restore it holds lost rather than leave it restoring. Its completed jobs carry nothing, and
        // each unit drains them (Drain). At most `m_bound` restores are in flight at once, from their opening job's
        // submission to their attempt's end (the rest wait their turn here, in the order they came), so the reads at the
        // disk keep it busy while decodes run, and what the byte account admits alone stays bounded.
        private sealed class RestoreQueue {
            // Completed restore jobs the channel holds before a job settling behind them parks with it.
            private const int ResultCapacity = 64;

            [SideTable(reason: "attaches each pool's owner and channel for restores, which hold jobs, not products of code")]
            private static readonly ConditionalWeakTable<JobPool, RestoreQueue> ByPool = new();

            private readonly JobPool m_pool;
            private readonly JobOwner m_owner;
            private readonly JobChannel<RestoreJob> m_results;
            private readonly int m_bound;
            private readonly Lock m_gate = new();
            private readonly Lock m_draining = new();
            // Under the gate: the restores waiting for a slot, the slots in flight, and the slots given back that the loop
            // handing them on (Free) has yet to hand on; and the calls to that loop, the first of which runs it.
            private readonly Queue<Restorable> m_waiting = new();
            private int m_inFlight;
            private int m_freed;
            private int m_freeing;

            private RestoreQueue(JobPool pool) {
                m_pool = pool;
                m_owner = pool.CreateOwner(jobClass: JobClass.Bake, name: "mesh restores", urgency: JobUrgency.Awaited);
                m_results = pool.CreateChannel<RestoreJob>(capacity: ResultCapacity, discard: static job => job.Discard(), name: "mesh restores");
                m_bound = Math.Max(val1: 1, val2: (pool.WorkerThreads / 2));
            }

            // The queue of the pool a library's restores run on, made at first use; null once the pool takes no owners.
            public static RestoreQueue? Of(SdfMeshLibrary library) {
                try {
                    return ByPool.GetValue(createValueCallback: static pool => new RestoreQueue(pool: pool), key: SdfMeshJobs.Of(library: library));
                } catch (ObjectDisposedException) {
                    return null;
                }
            }

            // Queues a restore: its opening job is submitted at once while a slot is free, or once one comes free.
            public void Enqueue(Restorable restorable) {
                lock (m_gate) {
                    if (m_inFlight >= m_bound) {
                        m_waiting.Enqueue(item: restorable);
                        return;
                    }
                    m_inFlight++;
                }
                Submit(job: RestoreJob.Opening(queue: this, restorable: restorable));
            }
            // Submits a restore job under the restores' owner, into the channel; a pool that refuses it (disposed) discards
            // it here, ending what it was queued for.
            public void Submit(RestoreJob job, JobAdmission admission = default) {
                try {
                    m_pool.Submit(admission: admission, channel: m_results, job: job, owner: m_owner);
                } catch (Exception exception) when ((exception is ObjectDisposedException or InvalidOperationException)) {
                    job.Discard();
                }
            }
            // Gives back a restore's slot: the restore waiting longest takes it, or it is freed. A submission to a settling
            // pool is discarded at once, inside it, and gives its slot back there, so the slots are handed on by one loop
            // rather than by recursion: a call while the loop runs leaves its slot to it.
            public void Free() {
                lock (m_gate) { m_freed++; }
                if (Interlocked.Increment(location: ref m_freeing) != 1) { return; }
                do {
                    while (true) {
                        Restorable? next;

                        lock (m_gate) {
                            if (m_freed == 0) { break; }
                            m_freed--;
                            if (!m_waiting.TryDequeue(result: out next)) {
                                m_inFlight--;
                                continue;
                            }
                        }
                        Submit(job: RestoreJob.Opening(queue: this, restorable: next));
                    }
                } while (Interlocked.Decrement(location: ref m_freeing) != 0);
            }
            // Takes the completed jobs the channel holds, which carry nothing, and discards a faulted one; on whichever
            // thread runs a restore's unit, one at a time, handing the channel's reading on as it ends.
            public void Drain() {
                if (!m_draining.TryEnter()) { return; }
                try {
                    while (m_results.TryRead(result: out var result)) {
                        if (result.Faulted) { result.Job.Discard(); }
                    }
                } finally {
                    m_results.ReleaseReader();
                    m_draining.Exit();
                }
            }
        }
    }

    // A plane a published mesh may let go and restore (Restorable).
    private enum Plane : byte { Positions, Normals, Indices, Materials, LevelIndices, LevelMaterials }

    // One block a published mesh may let go: its plane, the piece (-1 for a chunked mesh's joined plane) and level it
    // holds, the block, the length it holds while resident and the payload that owns it.
    private readonly record struct Entry<T>(Plane Plane, int Piece, int Level, OwnedBuffer<T> Block, int Length, Payload Owner) where T : unmanaged;
}
