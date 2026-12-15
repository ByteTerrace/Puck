using System.Globalization;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

// The store's landing: every placed mesh's words reach the region through a residency's background GPU work
// (SdfGpuWork), in jobs of what that service's upload budget allows (at most SdfGpuWork.MostUploadJobBytes), never through
// a frame's upload. The owed meshes a draw of any residency names are taken in the order the residencies' views see them
// largest (SdfMeshDemand), so the scenes fill in from the cameras outward, and after them the meshes named ahead of the
// draws, which no draw waits on; a large mesh lands in several jobs. A worker packs each job's words from the meshes'
// own arrays into a host-visible buffer of the store's ahead of the take (TryTakePackedLanding), so the frame thread
// writes no mesh word; the job's recording gathers them from it into the region (GpuRegion.TryOweGather) in a slot of
// the store's own, after any move the region owes.
//
// Invariant: a mesh leaves the owed set, and so may be named by a staged draw record, only once every word of it at its
// current placement has been copied by a completed submission: CompleteLanding, on the fence the service observed, or
// the recorded move of a standing mesh (MoveMesh), which every upload records ahead of its passes. A plan that moves a
// mesh or forgets a placement drops that mesh's progress, so a job taken for its old words records none of them, and
// one already in flight completes into a progress no longer kept (LandingProgress identity) and lands nothing; its
// words were queued before any later job's, which rewrites them for the mesh the arena gave them to.
public sealed partial class SdfMeshRegionStore {
    /// <summary>The stages that read the region: what a region copy hands its buffer to. The raster passes' indexed draws
    /// read its indices at the vertex input (<see cref="SdfMeshOcclusion.RecordDraws"/>), so a copy hands it to their index
    /// reads too (<see cref="GpuRegion.ReaderAccess"/>).</summary>
    internal const GpuStage Readers = GpuStage.ComputeShader | GpuStage.VertexShader | GpuStage.FragmentShader | GpuStage.VertexInput;

    // The placed meshes whose words the region still owes.
    private readonly OwedMeshes m_owed;
    // Each owed mesh whose words a job has taken, with how many have been taken and how many have landed.
    private readonly Dictionary<SdfMesh, LandingProgress> m_landing = new(comparer: ReferenceEqualityComparer.Instance);
    // The landing order: the owed meshes a draw row of any residency names, each with its rank, those the views see
    // largest first, and the first that may still have words to take.
    //
    // Invariant: m_landingRanks holds exactly the meshes the owed set holds that a row names, and each residency's owed
    // words are the sum of the ranked meshes its rows name. Every change to either side reaches m_landingTouched,
    // through the owed set's one door (OwedMeshes) and the two places a row's name changes (Name, Unname); RankLanding
    // settles each touched mesh before any take, and CompleteLanding settles the mesh it lands at once. The ranks
    // themselves may be a few stagings behind the views: a mesh is ranked when it joins, when a row's name of it
    // changes, while it is among the first the order takes (LandingHeadRanks), and otherwise in turn under the sweep's
    // budget (LandingSweepRows). Order never changes a mesh, only when it lands.
    private readonly Dictionary<SdfMesh, LandingRank> m_landingRanks = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<SdfMesh> m_landingTouched = [];
    // The ranks in landing order as of the last merge, any that left since included (LandingRank.Staged false), which
    // the takes walk; the list the next merge writes; and the ranks a measure moved since the last merge.
    private List<LandingRank> m_landingRanked = [];
    private List<LandingRank> m_landingMerged = [];
    private readonly List<LandingRank> m_landingMoved = [];
    // The ranks in the order they were last measured, each with the measure it was queued at, so the sweep measures the
    // stalest first and passes over an entry a later measure made stale.
    private readonly Queue<(LandingRank Rank, long Measure)> m_landingStalest = new();

    private int m_landingCursor;
    private int m_landingLeft;
    // One more for every RankLanding: a rank whose LandingRank.Pass is the current one was measured in it.
    private long m_landingPass;

    // The meshes the order holds first, measured again every staging, and the most rows the sweep measures a staging.
    private const int LandingHeadRanks = 16;
    private const int LandingSweepRows = 256;

    // The owed meshes named ahead of the draws that the order above does not hold, and the first that may still have
    // words to take: listed again before a take once the set named ahead, or the owed set, changed.
    private readonly List<SdfMesh> m_landingAhead = [];

    private int m_landingAheadCursor;
    private bool m_landingAheadStale = true;
    // The landing jobs submitted and the bytes they carried, the largest one, and those that landed nothing because a
    // plan dropped their progress while they were in flight; the meshes set aside because their words could not be
    // written (SetAside), and the failure last written whole (EngineDiagnostics.Destination.WriteFailure).
    private long m_landingJobs;
    private long m_landingBytes;
    private long m_landingMostBytes;
    private long m_landingStale;
    private long m_landingSetAside;
    private string? m_setAsideFor;
    private long m_landingRefusals;
    private long m_landingDeferrals;
    private long m_landingRequest;
    private int m_landingCeiling = SdfGpuWork.MostUploadJobBytes;

    // Read from the selector without entering the store gate.
    internal long HostLandingRequest => Volatile.Read(ref m_landingRequest);

    // The most slices one landing job carries: half the runs a region copy keeps apart.
    private const int LandingSlices = (GpuRegion.MaxCopyRuns / 2);

    /// <summary>Gets how many meshes have a landing job's words taken and not yet landed.</summary>
    internal int LandingCount { get { lock (m_gate) { return m_landing.Count; } } }
    /// <summary>Gets how many placed meshes the region still owes.</summary>
    internal int OwedCount { get { lock (m_gate) { return m_owed.Count; } } }

    /// <summary>Settles the touched meshes into the landing order and measures the ranks it owes a measure: a mesh that
    /// joined or a row's name of which changed, and with <paramref name="sweep"/> (a residency's staging) the first the
    /// order takes and in turn the stalest, under the sweep's budget. A measure reads the rows of
    /// <paramref name="client"/> alone, on the thread that holds its tables, and ranks the mesh by that and by what every
    /// other residency last measured.</summary>
    /// <param name="sweep">Whether a residency staged its draws, so the head of the order and the stalest ranks are
    /// measured again.</param>
    /// <param name="client">The residency whose staging or service asks, whose rows a measure may read; none ranks by
    /// what the residencies last measured.</param>
    internal void RankLanding(bool sweep, SdfWorldTables? client) {
        lock (m_gate) {
            var rows = 0;
            var visited = m_landingTouched.Count;

            m_landingPass++;
            if (sweep) {
                m_landingCursor = 0;
                m_landingAheadCursor = 0;
            }
            foreach (var mesh in m_landingTouched) { rows += SettleLanding(client: client, mesh: mesh); }
            m_landingTouched.Clear();
            if (sweep && (m_landingRanks.Count > 0)) {
                for (var index = 0; ((index < m_landingRanked.Count) && (index < LandingHeadRanks)); index++) {
                    if ((m_landingRanked[index] is { Staged: true } head) && (head.Pass != m_landingPass)) {
                        rows += MeasureLanding(client: client, rank: head);
                        visited++;
                    }
                }
                var swept = 0;

                while ((swept < LandingSweepRows) && m_landingStalest.TryPeek(result: out var stalest)) {
                    var current = ((stalest.Rank.Measures == stalest.Measure) && stalest.Rank.Staged);

                    // A queued rank measured in this pass was queued after every entry still ahead of it, so the entries
                    // left were all measured in it.
                    if (current && (stalest.Rank.Pass == m_landingPass)) { break; }
                    _ = m_landingStalest.Dequeue();
                    if (!current) { continue; }
                    swept += Math.Max(val1: 1, val2: MeasureLanding(client: client, rank: stalest.Rank));
                    visited++;
                }
                rows += swept;
            }
            if ((m_landingMoved.Count > 0) || (m_landingLeft > m_landingRanks.Count)) { MergeLanding(); }
            if (visited > 0) {
                SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.LandingMeshesVisited, amount: visited);
                SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.LandingRowsOrdered, amount: rows);
            }
        }
    }
    // Brings one touched mesh's place in the landing order to what the owed set and the rows say: an owed mesh a row
    // names joins and is measured, one measured already in this pass is not measured again, and one no row names or no
    // longer owed leaves. The rows it measured.
    private int SettleLanding(SdfMesh mesh, SdfWorldTables? client) {
        var staged = LandsOne(mesh) && !HasNoBacking(mesh) && m_uses.ContainsKey(mesh);

        if (!m_landingRanks.TryGetValue(key: mesh, value: out var rank)) {
            if (!staged) {
                // Ahead-only meshes never join the draw ranks. A new placement or backing change still changes
                // the owed subset of their order, even when the names and every draw rank stand.
                m_landingAheadStale |= m_arena.NamesAhead(mesh);
                return 0;
            }
            rank = new LandingRank(mesh: mesh, words: SdfMeshRegion.PlacedWordsOf(mesh: mesh));
            m_landingRanks.Add(key: mesh, value: rank);
            m_landingAheadStale = true;
            AddOwedWords(mesh: mesh, words: rank.Words);
        } else if (!staged) {
            _ = LeaveLanding(mesh: mesh);
            return 0;
        }

        return ((rank.Pass == m_landingPass) ? 0 : MeasureLanding(client: client, rank: rank));
    }
    // Adds a ranked mesh's words to, or takes them from, the owed words of every residency whose rows name it.
    private void AddOwedWords(SdfMesh mesh, long words) {
        if (!m_uses.TryGetValue(key: mesh, value: out var use)) { return; }
        for (var index = 0; (index < use.Count); index++) { use.Clients[index].AddOwedWords(delta: words); }
    }
    // Takes a mesh out of the landing order, its words out of the residencies' owed counts; false when the order did not
    // hold it.
    private bool LeaveLanding(SdfMesh mesh) {
        if (!m_landingRanks.Remove(key: mesh, value: out var rank)) { return false; }
        rank.Staged = false;
        m_landingLeft++;
        m_landingAheadStale = true;
        AddOwedWords(mesh: mesh, words: -rank.Words);
        return true;
    }
    // Measures a rank by the store's one measure (MeasureUse): the asking residency measures its own rows naming the
    // mesh unless its staging has already, and the rank takes the highest priority any residency last measured. A rank
    // that joined, or whose priority or row the measure changed, moves at the next merge; every one is queued to be
    // measured again in turn. The rows it measured.
    private int MeasureLanding(LandingRank rank, SdfWorldTables? client) {
        var best = 0f;
        var first = -1;
        var rows = (m_uses.TryGetValue(key: rank.Mesh, value: out var use) ? MeasureUse(best: out best, client: client, first: out first, mesh: rank.Mesh, use: use) : 0);

        if (((rank.Measures == 0) || (best != rank.Priority) || (first != rank.Row)) && !rank.Moved) {
            rank.Moved = true;
            m_landingMoved.Add(item: rank);
        }
        rank.Priority = best;
        rank.Row = first;
        rank.Pass = m_landingPass;
        rank.Measures++;
        // Entries a later measure made stale wait in the queue until the sweep reaches them; past a few per rank the
        // queue is listed again from the ranks themselves, those measured in this pass last.
        if (m_landingStalest.Count > ((4 * m_landingRanks.Count) + LandingSweepRows)) {
            m_landingStalest.Clear();
            foreach (var held in m_landingRanks.Values) {
                if (held.Pass != m_landingPass) { m_landingStalest.Enqueue(item: (held, held.Measures)); }
            }
            foreach (var held in m_landingRanks.Values) {
                if ((held.Pass == m_landingPass) && !ReferenceEquals(objA: held, objB: rank)) { m_landingStalest.Enqueue(item: (held, held.Measures)); }
            }
        }
        m_landingStalest.Enqueue(item: (rank, rank.Measures));
        return rows;
    }
    // Merges the ranks a measure moved since the last merge, sorted, into the order the rest keep, leaving out those
    // that left.
    private void MergeLanding() {
        var moved = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_landingMoved);
        var order = new SdfMeshPriorityOrder();
        var next = 0;

        moved.Sort(comparison: static (left, right) => new SdfMeshPriorityOrder().Compare(x: (left.Priority, left.Row), y: (right.Priority, right.Row)));
        m_landingMerged.Clear();
        foreach (var rank in m_landingRanked) {
            if (!rank.Staged || rank.Moved) { continue; }
            for (; ((next < moved.Length) && (order.Compare(x: (moved[next].Priority, moved[next].Row), y: (rank.Priority, rank.Row)) < 0)); next++) {
                if (moved[next].Staged) { m_landingMerged.Add(item: moved[next]); }
            }
            m_landingMerged.Add(item: rank);
        }
        for (; (next < moved.Length); next++) {
            if (moved[next].Staged) { m_landingMerged.Add(item: moved[next]); }
        }
        foreach (var rank in moved) { rank.Moved = false; }
        m_landingMoved.Clear();
        (m_landingRanked, m_landingMerged) = (m_landingMerged, m_landingRanked);
        m_landingMerged.Clear();
        m_landingLeft = 0;
        m_landingCursor = 0;
        SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.LandingOrders);
    }
    /// <summary>Notes that a residency's draw of a mesh changed, so its place in the landing order may have.</summary>
    /// <param name="mesh">The mesh, or <see langword="null"/> for none.</param>
    internal void TouchLanding(SdfMesh? mesh) {
        if (mesh is null) { return; }
        lock (m_gate) { if (m_landingRanks.Count > 0) { m_landingTouched.Add(item: mesh); } }
    }
    // Lists the owed meshes named ahead after the landing order, when the set named ahead or the order changed since:
    // a draw with a hole in the frame lands before a mesh whose draws still read the one it replaces.
    private void ListLandingAhead() {
        if (!m_landingAheadStale) { return; }
        m_landingAheadStale = false;
        m_landingAhead.Clear();
        m_landingAheadCursor = 0;
        m_scratch.Clear();
        m_arena.ListAhead(meshes: m_scratch);
        foreach (var mesh in m_scratch) {
            if (m_owed.Contains(mesh: mesh) && !m_landingRanks.ContainsKey(key: mesh)) { m_landingAhead.Add(item: mesh); }
        }
        m_scratch.Clear();
    }
    // Drops the progress of a mesh whose words a plan moved or forgot: its next words land from the start, at its
    // current placement.
    private void ForgetLanding(SdfMesh mesh) {
        _ = m_landing.Remove(key: mesh);
        m_landingCursor = 0;
        m_landingAheadCursor = 0;
    }
    // Takes the next owed words in landing order, up to one chunk, from as many meshes as fit and at most LandingSlices of
    // them, each slice one run of the region's copy; none when every ordered mesh's words are taken.
    private bool TryTakeLanding(int uploadBytes, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out LandingJob? job) {
        job = null;
        if (m_landingTouched.Count > 0) { RankLanding(client: null, sweep: false); }
        if (m_owed.Count == 0) { return false; }
        ListLandingAhead();

        var budget = (uploadBytes / sizeof(uint));
        var taken = 0;

        TakeLanding(budget: budget, cursor: ref m_landingCursor, job: ref job, order: new RankedLandingOrder(Ranks: m_landingRanked), taken: ref taken);
        TakeLanding(budget: budget, cursor: ref m_landingAheadCursor, job: ref job, order: new MeshLandingOrder(Meshes: m_landingAhead), taken: ref taken);
        if (job is not null) { job.Words = taken; }
        return (job is not null);
    }
    // Takes owed words from one order, from its cursor, into a job that may hold slices already.
    private void TakeLanding<TOrder>(TOrder order, ref int cursor, int budget, ref int taken, ref LandingJob? job) where TOrder : struct, ILandingOrder {
        // A mesh whose storage is still coming back from the store (SdfMesh.Resident) is passed over, and the cursor stays
        // at the first such mesh so a later take finds it restored.
        var waiting = -1;

        while ((cursor < order.Count) && (taken < budget) && ((job?.Slices.Count ?? 0) < LandingSlices)) {
            var mesh = order.MeshAt(index: cursor);

            if (!m_owed.Contains(mesh: mesh) || m_owed.IsSetAside(mesh: mesh) || !m_arena.Names(mesh: mesh) || !m_arena.Placements.TryGetValue(key: mesh, value: out var own)) { cursor++; continue; }
            if (!mesh.Resident) {
                if (waiting < 0) { waiting = cursor; }
                cursor++;
                continue;
            }
            if (!m_landing.TryGetValue(key: mesh, value: out var progress)) {
                progress = new LandingProgress(words: SdfMeshRegion.PlacedWordsOf(mesh: mesh));
                m_landing.Add(key: mesh, value: progress);
            }

            if (progress.Pages is { IsCurrent: false }) {
                // Already visiting this mesh: do not rewind the whole order for every stale page lease.
                _ = m_landing.Remove(key: mesh);
                continue;
            }
            if (progress.Pages is null) {
                progress.Pages = m_region.TryLease((((long)own) * sizeof(uint)), (((long)progress.Words) * sizeof(uint)));
                if (progress.Pages is null) {
                    if (waiting < 0) { waiting = cursor; }
                    cursor++;
                    continue;
                }
            }
            var take = Math.Min(val1: (progress.Words - progress.Taken), val2: (budget - taken));

            if (take > 0) {
                // The job's words are packed one slice after another, each from the word the slices before it end at.
                (job ??= new LandingJob(store: this)).Slices.Add(item: new LandingSlice(Mesh: mesh, Progress: progress, Word: progress.Taken, Count: take,
                    Source: taken, Own: own));
                progress.Taken += take;
                taken += take;
            }
            if (progress.Taken == progress.Words) { cursor++; }
        }
        if (waiting >= 0) { cursor = Math.Min(val1: cursor, val2: waiting); }
    }
    /// <summary>Records a packed job's copy into the job's slot of the region: each slice whose words still belong where
    /// they were packed for is gathered from the job's buffer, after any move the region owes, in one recording of the
    /// region. A slice whose progress a plan dropped since the take, or whose mesh no longer lies where its words were
    /// packed for, owes nothing.</summary>
    /// <param name="job">The job a take handed over.</param>
    /// <param name="recording">The service's recording.</param>
    /// <exception cref="InvalidOperationException">The recording submits on another queue than the device's.</exception>
    internal void RecordLanding(object job, in SdfGpuWorkRecording recording) {
        lock (m_gate) {
            var landing = ((LandingJob)job);

            if (!ReferenceEquals(objA: recording.Queue, objB: m_device.Services.QueueSubmitter)) {
                throw new InvalidOperationException(message: "Mesh landing must submit on the device's frame queue; row reuse requires its order.");
            }

            var words = 0;

            for (var index = 0; (index < landing.Slices.Count); index++) {
                var slice = landing.Slices[index];

                if (!m_landing.TryGetValue(key: slice.Mesh, value: out var progress) || !ReferenceEquals(objA: progress, objB: slice.Progress) ||
                    !m_arena.Placements.TryGetValue(key: slice.Mesh, value: out var own) || (own != slice.Own) ||
                    (progress.Pages is not { IsCurrent: true }) || !landing.PackedSlices[index]) { continue; }
                if (!m_region.TryOweGather(destinationOffset: ((((long)own) + slice.Word) * sizeof(uint)), source: landing.Buffer!,
                    sourceWord: slice.Source, words: slice.Count)) { continue; }
                landing.Slices[index] = slice with { Recorded = true };
                words += slice.Count;
            }
            recording.CopyRegion(readers: Readers, region: m_region, regionSlot: landing.Slot);

            var bytes = (((long)words) * sizeof(uint));

            m_wordsWritten += words;
            m_landingJobs++;
            m_landingBytes += bytes;
            m_landingMostBytes = Math.Max(val1: m_landingMostBytes, val2: bytes);
        }
    }
    /// <summary>Takes the job the pool packed when it is ready and fits what the service allows now, and starts packing
    /// the next, so one job packs while the one before it is recorded and copied. While a job packs, none is owed, or no
    /// slot of the region is free, it hands over none. A ready job priced past what is left while work is queued waits,
    /// its price held. A mesh whose words the pack could not write is set aside and named in the log, its draws left
    /// absent, and the job lands the rest. The install point of the store's packs: it drains their channel first, so a
    /// pack that settled before the take is taken by it.</summary>
    /// <param name="uploadBytes">The most bytes the next job may carry.</param>
    /// <param name="allowance">What the service allows the job.</param>
    /// <param name="wake">The service a finished packing wakes.</param>
    /// <param name="jobs">The pool the taking residency's frame runs on, which the store's packs run on from the first
    /// (<see cref="SdfWorldTables.Jobs"/>), or <see langword="null"/> for the process's offline pool.</param>
    /// <param name="job">The job, when this returns <see langword="true"/>.</param>
    /// <param name="estimatedSeconds">The job's price, or the price of one the service should hold room for.</param>
    /// <returns><see langword="true"/> when a job was handed over.</returns>
    internal bool TryTakePackedLanding(int uploadBytes, SdfGpuWorkAllowance allowance, SdfGpuWork wake, JobPool? jobs, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out object? job, out double estimatedSeconds) {
        lock (m_gate) {
            job = null;
            estimatedSeconds = 0d;
            if (m_disposed) { return false; }
            LandPacks();
            if (m_landingPacking is { } packing) {
                if (!packing.Settled) { return false; }
                // A pack the pool dropped (cancelled as it settles) lands nothing, and its meshes' words are taken again.
                if (packing.Unreadable || (packing.Dropped && !packing.Packed)) {
                    m_landingPacking = null;
                    ReleasePackClaims(job: packing);
                    UndoTake(packing);
                    ReturnLandingBuffer(buffer: packing.Buffer, used: false);
                    return false;
                }
                if (m_freeLandingSlots.Count == 0) { return false; }

                var bytes = (((long)packing.Words) * sizeof(uint));
                var price = SdfGpuWork.UploadSecondsOf(bytes: bytes);

                // The job was cut to the upload bytes its packing began under; the budget's credit carries what it takes
                // past what is allowed now.
                if (allowance.Queued && !allowance.Admits(seconds: price)) {
                    estimatedSeconds = price;
                    return false;
                }
                m_landingPacking = null;
                ReleasePackClaims(job: packing);
                // A packer that faulted outside a mesh's words (the packed buffer's write) lands nothing, and its meshes'
                // words are taken again; the fault reaches the service, whose residency renews its tables.
                if (packing.PackFault is { } fault) {
                    UndoTake(packing);
                    ReleaseLandingBuffer(packing.Buffer!);
                    if (PackingRefused(fault.SourceException, packing.Words)) { return false; }
                    fault.Throw();
                }
                if (packing.Failures is { } failures) { SetAside(failures: failures); }
                packing.Slot = m_freeLandingSlots.Pop();
                job = packing;
                estimatedSeconds = price;
                StartPackingLanding(jobs: jobs, uploadBytes: uploadBytes, wake: wake);
                return true;
            }
            StartPackingLanding(jobs: jobs, uploadBytes: uploadBytes, wake: wake);
            return false;
        }
    }
    // Takes the next owed words in landing order and hands them to a job of the store's pool that packs them into a
    // host-visible buffer of the landing's own, from the meshes' own arrays. Each slice's mesh is claimed until the packing
    // ends, so its storage stays while the pack reads it; a mesh whose storage was already released lands nothing and is
    // taken again.
    private void StartPackingLanding(int uploadBytes, SdfGpuWork wake, JobPool? jobs) {
        if ((m_landingPacking is not null) || m_disposed) { return; }
        if (m_owed.Count > 0) {
            // A pending copy can use the very last buffer the pool affords. Wait for its fence
            // before asking for any additional room, and size the next take to reusable storage.
            var room = m_staging.Room;
            foreach (var free in m_landingFree) { room = Math.Max(room, (long)free.SizeBytes); }
            if (room < sizeof(uint)) {
                if (m_freeLandingSlots.Count < LandingSlots || m_staging.Retiring != 0) { return; }
                // The arena's slack still owns cached claims on products a previous dress gave
                // back. Retire only unnamed ranges before deciding whether the minimum can land.
                if (ForgetUnused()) { room = m_staging.Room; }
            }
            uploadBytes = (int)Math.Clamp(room, sizeof(uint), Math.Min(uploadBytes, m_landingCeiling));
        }
        if (!TryTakeLanding(job: out var job, uploadBytes: uploadBytes)) {
            Volatile.Write(ref m_landingRequest, 0L);
            if (m_owed.Count == 0) { m_landingCeiling = SdfGpuWork.MostUploadJobBytes; }
            while (m_landingFree.TryPop(out var free)) { ReleaseLandingBuffer(free); }
            return;
        }

        job.PackedSlices = new bool[job.Slices.Count];
        for (var index = 0; (index < job.Slices.Count); index++) {
            var mesh = job.Slices[index].Mesh;

            if (job.Claimed.Contains(item: mesh)) { job.PackedSlices[index] = true; continue; }
            if (!mesh.TryAcquire(cached: false)) { ForgetLanding(mesh: mesh); continue; }
            _ = job.Claimed.Add(item: mesh);
            job.PackedSlices[index] = true;
        }
        try {
            job.Buffer = TakeLandingBuffer((ulong)job.Words * sizeof(uint));
            Volatile.Write(ref m_landingRequest, 0L);
            job.Wake = wake;
            SubmitPack(job: job, jobs: jobs);
            m_landingPacking = job;
        } catch (Exception error) {
            ReleasePackClaims(job: job);
            UndoTake(job);
            ReturnLandingBuffer(job.Buffer, used: false);
            if (!PackingRefused(error, job.Words)) { throw; }
        }
    }

    // No later landing has been taken yet. The previous slices may already be in the queue or
    // complete. Dropping their progress here would copy the prefix forever under a one-buffer cap.
    private void UndoTake(LandingJob job) {
        for (var index = job.Slices.Count - 1; index >= 0; index--) {
            var slice = job.Slices[index];
            if (!m_landing.TryGetValue(slice.Mesh, out var progress) || !ReferenceEquals(progress, slice.Progress)) { continue; }
            progress.Taken = slice.Word;
            if (slice.Word == 0) { _ = m_landing.Remove(slice.Mesh); }
        }
        m_landingCursor = m_landingAheadCursor = 0;
    }

    // A provisioning thread owns a deferred request. On an actual refusal, try a smaller
    // slice before asking the residency to shed anything. A gather can copy a single word.
    private bool PackingRefused(Exception error, int words) {
        if (error is GpuMemoryRefusedException { Deferred: true }) {
            m_landingDeferrals++;
            Volatile.Write(ref m_landingRequest, 0L);
            return true;
        }
        if (error is not (GpuMemoryRefusedException or HostMemoryRefusedException)) { return false; }
        m_landingRefusals++;
        m_refusals++;
        if (words > 1) {
            m_landingCeiling = Math.Max(1, words / 2) * sizeof(uint);
        } else if (m_freeLandingSlots.Count == LandingSlots) {
            Volatile.Write(ref m_landingRequest, sizeof(uint));
        }
        return true;
    }
    // Lets go of the claims a packing job held on its meshes, once its pack has settled or been stopped.
    private void ReleasePackClaims(LandingJob job) {
        foreach (var mesh in job.Claimed) { mesh.Release(cached: false); }
        job.Claimed.Clear();
    }
    // The landing's packed buffers: the free ones, and every one it holds, which its dispose releases once no job reads
    // them. A buffer comes back free only when the job that read it has completed.
    private readonly Stack<IGpuStorageBuffer> m_landingFree = new();
    private readonly List<IGpuStorageBuffer> m_landingBuffers = [];
    private LandingJob? m_landingPacking;

    /// <summary>Gets whether the next landing's words are being packed on the pool: until the packing ends no service
    /// takes it, so a frame that pumps the background work meanwhile lands nothing.</summary>
    internal bool LandingPacks { get { lock (m_gate) { return (m_landingPacking is { IsSettled: false }); } } }
    // The most free packed buffers the landing keeps between jobs.
    private const int LandingFreeBuffers = 2;

    // The headers are fixed. Under the store gate every other byte is promised at the
    // allocation that sizes it and returned with its buffer, including retired readers.
    private sealed class Staging : IAllocationObserver, IDisposable {
        private const long Headers = (LandingSlots + UploadSlots) * GpuRegion.RunCopyStagingBytesPerSlot;
        private readonly MemoryAccount.DeviceReservation m_hold;

        public Staging(MemoryAccount.DeviceReservation hold) {
            m_hold = hold;
            _ = hold.TryReserve(Headers, Headers);
        }

        public string Name => m_hold.Owner;
        public long Reserved => m_hold.Peak;
        public long Room => m_hold.Room;
        public long Retiring { get; private set; }
        public long Released { get; private set; }
        public void Retire(long bytes) {
            Retiring += bytes;
            m_hold.Retiring(Retiring);
        }
        public bool TryAcquire(long bytes, MemoryBacking backing) => m_hold.TryReserve(checked(m_hold.Peak + bytes), Headers);
        public void Change(long bytes, MemoryBacking backing) {
            if (!TryAcquire(bytes, backing)) { throw new GpuMemoryRefusedException(bytes, "host", Name, byDevice: false); }
        }
        public void Dispose() => m_hold.Dispose();

        public void Release(IGpuStorageBuffer buffer) {
            var bytes = (long)buffer.SizeBytes;
            buffer.Dispose();
            Change(-bytes, MemoryBacking.DeviceBlocks);
            Released += bytes;
        }
    }

    private sealed class RetiredLanding(Staging staging, IGpuStorageBuffer buffer) : IDisposable {
        public void Dispose() {
            staging.Retire(-(long)buffer.SizeBytes);
            staging.Release(buffer);
        }
    }

    private IGpuStorageBuffer TakeLandingBuffer(ulong size) {
        while (m_landingFree.TryPop(result: out var free)) {
            if (free.SizeBytes >= size) { return free; }
            ReleaseLandingBuffer(free);
        }

        // The take runs on the frame thread, which never makes a device memory block: a buffer whose block is not made yet
        // is refused as deferred (GpuMemoryRefusedException.Deferred), and the words stay owed until a later take finds
        // the block the provisioning thread made.
        IGpuStorageBuffer buffer;

        m_staging.Change((long)size, MemoryBacking.DeviceBlocks);
        try {
            using (GpuMemoryProvisioning.Defer()) {
                buffer = m_device.Services.BufferFactory.CreateHostVisible(name: new GpuObjectName(owner: m_staging.Name, part: "mesh-landing"), sizeBytes: size, usage: GpuBufferUsage.Storage);
            }
        } catch {
            m_staging.Change(-(long)size, MemoryBacking.DeviceBlocks);
            throw;
        }
        m_landingBuffers.Add(item: buffer);
        return buffer;
    }
    // Returns a job's packed buffer: free again once its copy has completed (used, the job answered) or was never
    // recorded; one a submission may still read waits for the device's timeline behind the store's retirement.
    private void ReturnLandingBuffer(IGpuStorageBuffer? buffer, bool used, bool retire = false) {
        if (buffer is null) { return; }
        if (retire || (m_landingFree.Count >= LandingFreeBuffers)) {
            ReleaseLandingBuffer(buffer, pending: retire && used);
            return;
        }
        m_landingFree.Push(item: buffer);
    }

    private void ReleaseLandingBuffer(IGpuStorageBuffer buffer, bool pending = false) {
        _ = m_landingBuffers.Remove(buffer);
        if (pending) {
            m_staging.Retire((long)buffer.SizeBytes);
            m_retired.Hold(new RetiredLanding(m_staging, buffer));
        }
        else { m_staging.Release(buffer); }
    }

    // Stops the pack of a job, if any, waiting for the unit writing it at most, and releases what the landing holds:
    // called as the store goes, after the last residency's service has waited and handed back every job in flight, so no
    // submission reads a buffer.
    private void DisposeLanding() {
        if (m_landingPacking is { } packing) {
            packing.Stop();
            ReleasePackClaims(job: packing);
            m_landingPacking = null;
        }
        foreach (var buffer in m_landingBuffers) { m_staging.Release(buffer); }
        m_landingBuffers.Clear();
        m_landingFree.Clear();
    }
    /// <summary>Lands each slice of a completed job whose progress is still the mesh's: a mesh all of whose words have
    /// completed leaves the owed set, and every residency whose rows name it is told to stage them.</summary>
    /// <param name="job">The job whose submission completed.</param>
    internal void CompleteLanding(object job) {
        lock (m_gate) {
            var landing = ((LandingJob)job);

            if (m_disposed) { return; }
            ReturnLandingSlot(job: landing);
            foreach (var slice in landing.Slices) {
                if (!m_landing.TryGetValue(key: slice.Mesh, value: out var progress) || !ReferenceEquals(objA: progress, objB: slice.Progress)) {
                    m_landingStale++;
                    continue;
                }
                if (!slice.Recorded || (progress.Pages is not { IsCurrent: true } pages)) {
                    m_landingStale++;
                    ForgetLanding(mesh: slice.Mesh);
                    continue;
                }
                progress.Landed += slice.Count;
                if (progress.Landed < progress.Words) { continue; }
                m_pages[slice.Mesh] = pages;
                _ = m_landing.Remove(key: slice.Mesh);
                if (m_owed.Remove(mesh: slice.Mesh)) {
                    _ = LeaveLanding(mesh: slice.Mesh);
                    Notify(mesh: slice.Mesh);
                }
            }
            ReturnLandingBuffer(buffer: landing.Buffer, used: true);
        }
    }
    /// <summary>Hands back a job a service could not answer: it lands nothing, its meshes' words are taken again from the
    /// start, and its buffer, which a submission may still read, waits for the device's timeline.</summary>
    /// <param name="job">The job.</param>
    internal void AbandonLanding(object job) {
        lock (m_gate) {
            var landing = ((LandingJob)job);

            if (m_disposed) { return; }
            ReturnLandingSlot(job: landing);
            AbandonLandingJob(job: landing);
            ReturnLandingBuffer(buffer: landing.Buffer, retire: true, used: true);
        }
    }
    private void ReturnLandingSlot(LandingJob job) {
        if (job.Slot < 0) { return; }
        m_freeLandingSlots.Push(item: job.Slot);
        job.Slot = -1;
    }
    private void AbandonLandingJob(LandingJob job) {
        foreach (var slice in job.Slices) {
            if (m_landing.TryGetValue(key: slice.Mesh, value: out var progress) && ReferenceEquals(objA: progress, objB: slice.Progress)) {
                ForgetLanding(mesh: slice.Mesh);
            }
        }
    }
    // Sets aside each owed mesh whose words the pack could not write (LandingJob.RunUnit): its slice lands
    // nothing, no later take packs it (OwedMeshes.SetAside), and its draws stay absent as an owed mesh's do until no name
    // holds it, so one mesh's failure neither stalls the landing nor faults the residency whose service takes the job.
    // Each such mesh is named once, owed still or not, and a new failure is written whole once, its stack included.
    private void SetAside(List<(SdfMesh Mesh, Exception Failure)> failures) {
        var diagnostics = EngineDiagnostics.For(source: "Puck.SdfVm");

        foreach (var (mesh, failure) in failures) {
            // A second slice of a mesh already set aside.
            if (m_owed.IsSetAside(mesh: mesh)) { continue; }

            var setAside = m_owed.SetAside(mesh: mesh);
            if (setAside) { _ = LeaveLanding(mesh); }

            if (setAside) { m_landingSetAside++; }
            diagnostics?.WriteFailure(failure: failure, line: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"[sdf.mesh-region] unwritable mesh=[{mesh}] {(setAside ? "set-aside: its draws stay absent" : "no longer owed")}"), written: ref m_setAsideFor);
        }
    }
    /// <summary>Returns the store a landing job belongs to, which records, completes or abandons it.</summary>
    /// <param name="job">The job a take handed over.</param>
    /// <returns>The store.</returns>
    internal static SdfMeshRegionStore StoreOf(object job) => ((LandingJob)job).Store;
    /// <summary>Returns the bytes a landing job stages.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The bytes.</returns>
    internal static int UploadBytes(object job) => (((LandingJob)job).Words * sizeof(uint));
    // The landing's counts for Describe.
    private string DescribeLandingJobs() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"staging-reserved={m_staging.Reserved}B landing-jobs={m_landingJobs} landing-bytes={m_landingBytes}B landing-most={m_landingMostBytes}B landing-stale={m_landingStale} landing-set-aside={m_landingSetAside} landing-job-most={SdfGpuWork.MostUploadJobBytes}B landing-refusals={m_landingRefusals} landing-deferrals={m_landingDeferrals} landing-blocked={HostLandingRequest}B landing-retiring={m_staging.Retiring}B landing-released={m_staging.Released}B exchange-packs={m_exchanges.Count} exchange-packed={m_exchanges.Values.Count(static upload => upload.Submitted && upload.IsSettled)} exchange-refusals={m_exchangeRefusals} exchange-deferrals={m_exchangeDeferrals} exchange-submissions={m_exchangeSubmissions}");
    /// <summary>Describes what keeps a residency's named meshes from standing, for its residency line: the meshes in
    /// landing, those waiting on a restore from the mesh store, and the meshes the arena refuses.</summary>
    /// <returns>A few <c>key=value</c> pairs.</returns>
    internal string DescribePending() {
        lock (m_gate) {
            var restoring = 0;

            foreach (var mesh in m_landingRanks.Keys) { if (!mesh.Resident) { restoring++; } }
            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{m_landingRanks.Count} ranked meshes ({restoring} restoring from the store, {m_landing.Count} in landing) moved={m_moved} refused={m_arena.Refused.Count}");
        }
    }

    // The placed meshes whose words the region owes. An owed mesh the arena names (a draw of any residency, or ahead of
    // the draws: SdfMeshRegionArena.Names) holds a need on its storage (SdfMesh.Need), so its normals and coarser levels
    // stay in memory, or come back from the store off the frame thread, until its words land; an owed mesh every name
    // let go of lets its need go, and takes it again when one names it (Sync). Landing takes only named meshes, and none
    // set aside because its words could not be written (SetAside), which stays owed and leaves the set as any other does.
    // Every mesh that joins or leaves the set is listed in touched, for the landing order to settle (RankLanding).
    private sealed class OwedMeshes(SdfMeshRegionArena arena, List<SdfMesh> touched) {
        private readonly HashSet<SdfMesh> m_set = new(comparer: ReferenceEqualityComparer.Instance);
        // The owed meshes holding a need: those a name holds.
        private readonly HashSet<SdfMesh> m_needed = new(comparer: ReferenceEqualityComparer.Instance);
        // The owed meshes no landing takes, their words having failed to be written.
        private readonly HashSet<SdfMesh> m_setAside = new(comparer: ReferenceEqualityComparer.Instance);
        private readonly List<SdfMesh> m_changes = [];

        public int Count => m_set.Count;
        public IReadOnlySet<SdfMesh> Set => m_set;

        public bool Contains(SdfMesh mesh) => m_set.Contains(item: mesh);
        public bool HasSetAside => m_setAside.Count != 0;
        public bool IsSetAside(SdfMesh mesh) => m_setAside.Contains(item: mesh);
        // Sets an owed mesh aside; false for a mesh not owed, or set aside already.
        public bool SetAside(SdfMesh mesh) => (m_set.Contains(item: mesh) && m_setAside.Add(item: mesh));
        public void Add(SdfMesh mesh) {
            if (!m_set.Add(item: mesh)) { return; }
            touched.Add(item: mesh);
            if (arena.Names(mesh: mesh) && m_needed.Add(item: mesh)) { mesh.Need(); }
        }
        public bool Remove(SdfMesh mesh) {
            if (!m_set.Remove(item: mesh)) { return false; }
            _ = m_setAside.Remove(item: mesh);
            touched.Add(item: mesh);
            if (m_needed.Remove(item: mesh)) { mesh.Unneed(); }
            return true;
        }
        // Takes a need for each owed mesh a name holds and lets go of each one no name holds any more, new needs first.
        public void Sync() {
            m_changes.Clear();
            foreach (var mesh in m_set) {
                if (arena.Names(mesh: mesh) && m_needed.Add(item: mesh)) { mesh.Need(); }
            }
            foreach (var mesh in m_needed) {
                if (!m_set.Contains(item: mesh) || !arena.Names(mesh: mesh)) { m_changes.Add(item: mesh); }
            }
            foreach (var mesh in m_changes) {
                _ = m_needed.Remove(item: mesh);
                mesh.Unneed();
            }
            m_changes.Clear();
        }
        public void Clear() {
            foreach (var mesh in m_needed) { mesh.Unneed(); }
            m_needed.Clear();
            touched.AddRange(collection: m_set);
            m_set.Clear();
            m_setAside.Clear();
        }
    }
    // One owed mesh's place in the landing order: its priority and first row as last measured, how many times it was
    // measured and in which pass (RankLanding), whether a measure moved it since the order was last merged, and whether
    // it is still ranked.
    private sealed class LandingRank(SdfMesh mesh, int words) {
        public SdfMesh Mesh { get; } = mesh;
        public int Words { get; } = words;
        public float Priority { get; set; }
        public int Row { get; set; }
        public long Measures { get; set; }
        public long Pass { get; set; }
        public bool Moved { get; set; }
        public bool Staged { get; set; } = true;
    }
    // An order the takes walk (TakeLanding): the ranked order, or the meshes named ahead after it.
    private interface ILandingOrder {
        int Count { get; }
        SdfMesh MeshAt(int index);
    }
    private readonly record struct RankedLandingOrder(List<LandingRank> Ranks) : ILandingOrder {
        public int Count => Ranks.Count;
        public SdfMesh MeshAt(int index) => Ranks[index].Mesh;
    }
    private readonly record struct MeshLandingOrder(List<SdfMesh> Meshes) : ILandingOrder {
        public int Count => Meshes.Count;
        public SdfMesh MeshAt(int index) => Meshes[index];
    }
    private sealed class LandingProgress(int words) {
        public int Landed { get; set; }
        public GpuBufferPages.Lease? Pages { get; set; }
        public int Taken { get; set; }
        public int Words { get; } = words;
    }
    // A slice of one mesh's placed words: from its word Word, Count words, packed into its job's buffer from word Source,
    // for the first word the mesh lay at when it was taken (Own).
    private readonly record struct LandingSlice(SdfMesh Mesh, LandingProgress Progress, int Word, int Count, int Source, int Own) {
        public bool Recorded { get; init; }
    }
    // A landing job: its slices and words, the region slot it records into, the buffer a worker packs them into and the
    // packing, the meshes it claims while the worker reads them, which slices were packed, and the meshes whose words
    // the worker could not write, each with its failure. Its packing is a background job of the store's pool
    // (SdfMeshRegionStore.Packs.cs), a few slices a unit.
    //
    // Invariant: the pool's units own the buffer, the scratch they pack through (Packer), the packed slices' flags and
    // the failures from the job's submission until it settles, and read only the slices and the claimed meshes; the store
    // touches the job again only once its pack has landed or been dropped (Settled, TryTakePackedLanding), or once it has
    // stopped it (Stop), and the buffer is free again only once the copy that reads it has completed (CompleteLanding), or
    // was never recorded.
    private sealed class LandingJob(SdfMeshRegionStore store) : BackgroundJob {
        // Taken by each unit around its writes, and by Stop, so a store that stops the pack waits for the unit writing at
        // most, and no later unit writes.
        private readonly Lock m_writing = new();
        private bool m_stopped;
        // The next slice a unit packs.
        private int m_next;

        public SdfMeshRegionStore Store { get; } = store;
        public List<LandingSlice> Slices { get; } = [];
        public int Words { get; set; }
        public int Slot { get; set; } = -1;
        public HashSet<SdfMesh> Claimed { get; } = new(comparer: ReferenceEqualityComparer.Instance);
        public bool[] PackedSlices { get; set; } = [];
        public IGpuStorageBuffer? Buffer { get; set; }
        public bool Unreadable { get; private set; }
        public SdfGpuWork? Wake { get; set; }
        public List<(SdfMesh Mesh, Exception Failure)>? Failures { get; private set; }
        // Under the store's gate: whether the pack was submitted, whether the store's drain took it as settled, and the
        // fault it settled with.
        public bool Submitted { get; set; }
        public bool Packed { get; set; }
        public System.Runtime.ExceptionServices.ExceptionDispatchInfo? PackFault { get; set; }
        // Set by the channel's discard action once the pool dropped the pack unfinished (cancelled), every unit returned.
        public volatile bool Dropped;

        // Whether the pack has ended, its words written or its job dropped: the store may take or release the job. Under
        // the gate, after a drain.
        public bool Settled => (Packed || Dropped);

        // Packs the claimed slices' words into the buffer from their source words, a few slices a unit, then wakes the
        // work so the job is taken. A mesh whose words cannot be written is that mesh's failure, not the job's: its slice
        // packs nothing, and the store sets the mesh aside (SetAside). A refusal of memory is the job's, as any fault
        // writing the buffer is. A pack the store stopped writes nothing more.
        protected override JobStep RunUnit(JobUnit unit) {
            if (!m_writing.TryEnter()) { return JobStep.Done; }
            try {
                if (m_stopped) { return JobStep.Done; }
                while (m_next < Slices.Count) {
                    // A cancelled pack settles as dropped whatever it answers, so it writes nothing more.
                    if (unit.CancellationRequested) { return JobStep.Done; }
                    PackSlice(index: m_next++);
                    if (unit.Spent && (m_next < Slices.Count)) { return JobStep.Continue; }
                }
            } catch {
                Wake?.Wake();
                throw;
            } finally {
                m_writing.Exit();
            }
            Wake?.Wake();
            return JobStep.Done;
        }
        // Stops the pack for a store that lets go of the job unsettled: waits for the unit writing, if any, and no later
        // unit writes, so the buffer and the claims are the store's again.
        public void Stop() {
            Cancel();
            lock (m_writing) { m_stopped = true; }
        }

        private void PackSlice(int index) {
            if (!PackedSlices[index]) { return; }

            var slice = Slices[index];
            var placement = PlacementAt(slice.Mesh, 0);
            var first = slice.Word + (slice.Mesh.GeometrySource is null ? 0 : placement.MaterialWord);
            using var held = slice.Mesh.Hold();
            if (!held.Readable) { Unreadable = true; return; }

            // Encoding an entire second mesh would cost more host storage than the slice
            // that was admitted. Stream bounded blocks straight into the owned landing buffer.
            Span<uint> block = stackalloc uint[4096];
            for (var written = 0; written < slice.Count; written += block.Length) {
                var words = block[..Math.Min(block.Length, slice.Count - written)];
                try {
                    SdfMeshRegion.WriteMeshSlice(in held, placement, first + written, words);
                } catch (Exception failure) when (failure is not (OutOfMemoryException or HostMemoryRefusedException or GpuMemoryRefusedException)) {
                    PackedSlices[index] = false;
                    (Failures ??= []).Add((slice.Mesh, failure));
                    return;
                }
                Buffer!.Write<uint>(words, (ulong)(slice.Source + written) * sizeof(uint));
            }
        }
    }
}
