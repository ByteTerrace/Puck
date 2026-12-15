using Puck.Abstractions.Gpu;
using Puck.Maths;

namespace Puck.SdfVm;

// The region's device memory: its limits from the grant before a plan, its growth to what a plan placed, and, for a
// mapped region, the chunks its placements cover.
public sealed partial class SdfMeshRegionStore {
    // Reserves room for the region to grow before a plan places meshes, and holds the arena to what was reserved, so no
    // mesh is placed in words the region could not be grown to hold. A mapped region's grant reserves the chunks it
    // backs; the chunks inside its size that an earlier fit gave back (Cover) hold no device bytes, so they widen the
    // words the arena may place without widening the reservation, and backing one again is admitted by the ledger when a
    // placement needs it. While a held growth holds (HoldsGrowth), the arena is held to what the region holds instead,
    // so no plan places a mesh the region has no room for yet; when memory was refused rather than only deferred, the
    // grant also presses the bakes' budgets to it.
    private void PrepareLimit() {
        // A plan that may owe no upload-carried copy (Plan) places nothing past what the region holds, so it grows nothing.
        if (!m_mayOweCopies) {
            SetArenaLimit(limitBytes: m_region.ByteCount);
            return;
        }
        if (HoldsGrowth()) {
            if (m_heldGrowthDeferred) {
                SetArenaLimit(limitBytes: m_region.ByteCount);
                return;
            }
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.RefusalHolds);
            SetArenaLimit(limitBytes: m_grant.HoldStanding(limitBytes: m_region.ByteCount));
            return;
        }

        var held = ((long)m_region.DestinationBytes);
        var holes = (m_region.Mapped ? Math.Max(val1: 0L, val2: ((m_region.ByteCount.CeilingDivide(divisor: m_region.MappedChunkBytes) * m_region.MappedChunkBytes) - held)) : 0L);

        // The arena places nothing past what the region holds on its device, whose every view a kernel can size.
        SetArenaLimit(limitBytes: m_grant.ReserveGrowth(capacityBytes: held, mostBytes: m_region.MostBytes, spareBytes: m_region.MappedSpareBytes, unbackedBytes: holes));
    }
    // Hands the arena the grant's two limits: the address range it may place meshes in, and the bytes the region may
    // hold, which is the residencies' share of the elastic budget and can be less than the region holds now.
    private void SetArenaLimit(long limitBytes) {
        var held = m_grant.HeldLimitBytes;

        m_arena.SetLimit(heldBytes: ((held == long.MaxValue) ? null : ((ulong)held)), limitBytes: ((ulong)limitBytes));
    }
    // A growth the account or the device refused, or deferred for blocks the provisioning thread is making
    // (EnsureCapacity, GpuMemoryProvisioning): the bytes the region held then, the pool's room, the grant's releases and
    // the device's spare chunk bytes at the time, and the plans prepared since. Asking again for room just refused costs
    // a refused allocation, a clip and the meshes' placements every plan, so the region holds what it has until
    // something that could make room happens: the region changed size, a replaced buffer was released, the pool's room
    // or the spare chunk bytes grew (a deferred growth's blocks landed), a trim ran, or the hold's plans passed (memory
    // another owner gave back reaches no event here). A deferred hold is short: past it the growth is asked again, and a
    // provision the device refused meanwhile turns into an ordinary refusal.
    private long m_heldGrowthBytes = -1L;
    private bool m_heldGrowthDeferred;
    private long m_heldGrowthRoom;
    private long m_heldGrowthReleases;
    private long m_heldGrowthSpare;
    private int m_heldGrowthPlans;
    private const int RefusedGrowthPlans = 240;
    private const int DeferredGrowthPlans = 30;

    private void HoldGrowth(bool deferred) {
        m_heldGrowthBytes = m_region.ByteCount;
        m_heldGrowthDeferred = deferred;
        m_heldGrowthRoom = m_grant.Room;
        m_heldGrowthReleases = m_grant.Releases;
        m_heldGrowthSpare = m_region.MappedSpareBytes;
        m_heldGrowthPlans = 0;
    }
    private bool HoldsGrowth() {
        if (m_heldGrowthBytes < 0L) { return false; }
        if ((m_region.ByteCount != m_heldGrowthBytes) || (m_grant.Releases != m_heldGrowthReleases) || (m_grant.Room > m_heldGrowthRoom) ||
            (m_region.MappedSpareBytes > m_heldGrowthSpare) || (++m_heldGrowthPlans > (m_heldGrowthDeferred ? DeferredGrowthPlans : RefusedGrowthPlans))) {
            m_heldGrowthBytes = -1L;
            return false;
        }
        return true;
    }

    // A region buffer a growth or a shrink replaced, which leaves the grant's reservation when its readers finish and
    // it is released.
    private sealed class ReplacedRegion(IDisposable replaced, long bytes, SdfResidencyGrant grant) : IDisposable {
        public void Dispose() {
            replaced.Dispose();
            grant.Released(bytes: bytes);
        }
    }

    /// <summary>Returns the size the region grows to when its meshes need <paramref name="needBytes"/>: for a region that
    /// grows by replacement, the need plus an eighth rounded up to <see cref="GranuleBytes"/>; for a mapped one
    /// (<see cref="GpuRegion.Mapped"/>), whose growth copies nothing, the need alone rounded up to its chunk. Either is
    /// capped at <paramref name="mostBytes"/>, never below the need and a whole number of words.</summary>
    /// <param name="needBytes">The bytes the placed meshes use; at most <paramref name="mostBytes"/>.</param>
    /// <param name="mostBytes">The most bytes the region may hold, a whole number of words; at most
    /// <see cref="MostBytes"/>.</param>
    /// <param name="mappedChunkBytes">The chunk a mapped region backs (<see cref="GpuRegion.MappedChunkBytes"/>), a whole
    /// number of words; zero for a region that grows by replacement.</param>
    /// <returns>The region's new size in bytes.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="needBytes"/> is past <paramref name="mostBytes"/>.</exception>
    public static ulong GrownBytes(ulong needBytes, ulong mostBytes = MostBytes, long mappedChunkBytes = 0L) {
        if (needBytes > mostBytes) {
            throw new InvalidOperationException(message: $"The baked meshes need {needBytes} bytes of mesh region, past the {mostBytes} the region may hold.");
        }

        return ((ulong)((mappedChunkBytes > 0L)
            ? GpuCapacity.Headroom(ceiling: ((long)mostBytes), divisor: long.MaxValue, granule: mappedChunkBytes, required: ((long)needBytes))
            : GpuCapacity.Headroom(ceiling: ((long)mostBytes), divisor: 8L, granule: ((long)GranuleBytes), required: ((long)needBytes))));
    }

    // Only a mesh with a current source generation before replacement can
    // follow the device copy. A stale page, an unfinished landing and a new
    // placement still owe their original bytes. The old lease itself stays
    // revoked, so a callback for that generation cannot publish a new row.
    private readonly List<(SdfMesh Mesh, int Word)> m_carried = [];
    private long m_carriedWords;
    private long m_pendingCarryWords;
    private long m_recordedCarryWords;

    private void BeforeReplacement() {
        m_carried.Clear();
        if (m_region.Mapped) { return; }
        foreach (var (mesh, lease) in m_pages) {
            if (!lease.IsCurrent || m_owed.Contains(mesh) || !m_placements.TryGetValue(mesh, out var placed)) { continue; }
            m_carried.Add((mesh, mesh.GeometrySource is null ? placed.VertexWord : placed.MaterialWord));
        }
    }

    private void FollowCarry() {
        // Several replacements can collapse into one copy before the next
        // upload. Count only the last destination's surviving placements.
        m_pendingCarryWords = 0L;
        foreach (var (mesh, word) in m_carried) {
            var length = SdfMeshRegion.PlacedWordsOf(mesh);
            var offset = (long)word * sizeof(uint);
            var bytes = (long)length * sizeof(uint);
            if (offset + bytes > m_region.CarryBytes || m_region.TryLease(offset, bytes) is not { } destination) { continue; }
            m_pages[mesh] = destination;
            m_pendingCarryWords += length;
        }
        m_carried.Clear();
    }

    // Shrinks the region to GrownBytes of the need: a mapped region whenever its size passes the need, giving its chunks
    // past it back behind their readers with nothing allocated, so a full pool gets its bytes back; any other only when
    // it holds more than half as much again and the pool has room for the smaller buffer beside it, which carries the
    // words below its size on the GPU.
    private void Fit(ulong bytes) {
        var need = Math.Max(val1: bytes, val2: sizeof(uint));
        var fitted = GrownBytes(mappedChunkBytes: m_region.MappedChunkBytes, mostBytes: Math.Max(val1: need, val2: ((ulong)(m_arena.LimitWords * sizeof(uint)))), needBytes: need);
        var held = m_region.ByteCount;

        if (m_region.Mapped) {
            if (((ulong)held) <= fitted) { return; }
            Replaced(newBytes: fitted, replaced: m_region.Shrink(byteCount: ((long)fitted)));
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Shrinks);

            return;
        }
        // A shrink holds both buffers until the old one's readers finish: one the pool has no room for waits for a
        // later plan, and the region keeps what it holds.
        if ((((ulong)held) <= (fitted + (fitted / 2UL))) || !m_grant.TryReserveReplacement(newBytes: ((long)fitted))) { return; }

        IDisposable replaced;

        try {
            BeforeReplacement();
            replaced = m_region.Shrink(byteCount: ((long)fitted));
        } catch (GpuMemoryRefusedException) {
            m_carried.Clear();
            m_grant.Kept(refused: true);

            return;
        }

        // The replacement carries every word below its size on the GPU (GpuRegion.Shrink), so each placed mesh stands
        // where it was written; its page lease follows the new buffer (RefreshPages).
        Replaced(newBytes: fitted, replaced: replaced);
        SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Shrinks);
    }
    // The placement version the mapped region's chunks were last fitted to, and the size and chunk they were fitted at.
    private long m_coveredVersion = -1L;
    private long m_coveredBytes = -1L;
    private long m_coveredChunk = -1L;
    // The chunks a fit visits: those the arena's counts crossed since the last fit, and those a fit could not back.
    private readonly List<int> m_coverCandidates = [];
    private readonly List<int> m_refusedChunks = [];
    // Whether the latest fit left a covered chunk unbacked, which the fit is tried again for at every service, and whether
    // that was only a wait for blocks the provisioning thread is making. A mesh named ahead in such a chunk is refused
    // ahead (RefusesAhead) only when memory was refused; while the backing is only deferred the mesh it replaces keeps
    // its draws.
    private bool m_backingRefused;
    private bool m_backingDeferred;

    // Fits a mapped region's chunks to its placements, the one place its interior backing follows the arena: a chunk
    // that holds a placed mesh's words is backed, and one that holds none is given back behind its readers, so a
    // forgotten mesh's device bytes leave the pool wherever it lay, not only at the region's end.
    // Invariant: every word a draw or a landing may name lies in a backed chunk. The arena places a mesh only inside the
    // region's virtual size. This supplies backing for new placements and restores an interior chunk an earlier
    // fit gave back before any landing leases its words (a landing leases only backed pages, GpuRegion.TryLease). A chunk
    // the device refuses to back leaves the meshes there owed, their rows absent: the fit then forgets the meshes no
    // name holds, whose chunks go back, and is tried again at every service until it backs them, since the chunks it
    // gave back leave the pool only once their readers retire.
    // A chunk the pool has no block for is not backed on the frame thread: the block is made on the provisioning thread
    // and the chunk is tried again at the next service (m_backingDeferred), with nothing forgotten for it.
    private void Cover(bool releaseOnly = false) {
        if (!m_region.Mapped || (m_coveredVersion == m_version)) { return; }

        using var deferral = GpuMemoryProvisioning.Defer();

        if (!TryCover(releaseOnly) && !releaseOnly && !m_backingDeferred && ForgetUnused()) { _ = TryCover(false); }
    }
    // One fit of the chunks to the placements, giving back every chunk no placement covers before backing any it now
    // covers; false when the device refused a chunk. A fit visits only the chunks whose count crossed zero since the
    // last fit and those it could not back, so it costs what the placements changed; a new size or chunk, or counts
    // taken afresh, visits every chunk once.
    private bool TryCover(bool releaseOnly) {
        m_coveredVersion = m_version;

        var chunk = m_region.MappedChunkBytes;
        var size = m_region.ByteCount;
        var chunks = ((int)size.CeilingDivide(divisor: chunk));
        var refused = false;
        var candidates = m_coverCandidates;

        m_arena.TrackChunks(chunkWords: (chunk / sizeof(uint)));
        candidates.Clear();
        var whole = (m_arena.ChunksRecounted || (m_coveredBytes < 0L) || (m_coveredChunk != chunk));

        m_arena.TakeCrossedChunks(crossed: candidates);
        if (whole) {
            candidates.Clear();
            for (var index = 0; (index < chunks); index++) { candidates.Add(item: index); }
        } else {
            candidates.AddRange(collection: m_refusedChunks);
            // A new size changes only the chunks past the shorter size, and the last chunk of either, which may turn
            // whole or partial. Growth alone has not backed any of them.
            if (m_coveredBytes != size) {
                var held = ((int)m_coveredBytes.CeilingDivide(divisor: chunk));

                for (var index = Math.Max(val1: 0, val2: (Math.Min(val1: held, val2: chunks) - 1)); (index < chunks); index++) { candidates.Add(item: index); }
            }
        }
        // A page may be crossed by several placements, retried after refusal and
        // also lie on the old size boundary. Reserve and map it exactly once.
        if (!whole && candidates.Count > 1) {
            candidates.Sort();
            var kept = 1;
            for (var at = 1; at < candidates.Count; at++) {
                if (candidates[at] != candidates[kept - 1]) { candidates[kept++] = candidates[at]; }
            }
            candidates.RemoveRange(kept, candidates.Count - kept);
        }
        m_refusedChunks.Clear();
        m_coveredBytes = size;
        m_coveredChunk = chunk;
        SdfRowChecks.ProcessWork.Add(kind: SdfRowChecks.CoverChunks, amount: candidates.Count);
        foreach (var index in candidates) {
            if ((index >= chunks) || Covered(index: index)) { continue; }
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if ((bytes == chunk) && m_region.IsBacked(bytes: bytes, offset: offset)) {
                Replaced(newBytes: ((ulong)size), replaced: m_region.UnmapRange(bytes: bytes, offset: offset));
            }
        }
        // The backing every chunk to back needs is asked for once, so blocks a deferring thread lacks are made all at once
        // rather than one each service.
        var backing = 0L;

        foreach (var index in candidates) {
            if ((index >= chunks) || !Covered(index: index)) { continue; }
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if (!m_region.IsBacked(bytes: bytes, offset: offset)) { backing += chunk; }
        }
        // Once the room is refused, or a chunk's backing waits for a block, the chunks left wait for the next service.
        var waiting = backing > 0 && (releaseOnly || !m_grant.ReservePages(backing, m_region.MappedSpareBytes));
        refused = waiting;

        m_backingDeferred = false;
        try {
            if (!waiting) { m_region.EnsureMappedRoom(bytes: backing); }
        } catch (GpuMemoryRefusedException refusal) {
            m_grant.Kept(refused: !refusal.Deferred);
            m_backingDeferred = refusal.Deferred;
            refused = waiting = true;
        }
        foreach (var index in candidates) {
            if ((index >= chunks) || !Covered(index: index)) { continue; }
            var offset = (index * chunk);
            var bytes = Math.Min(val1: chunk, val2: (size - offset));

            if (m_region.IsBacked(bytes: bytes, offset: offset)) { continue; }
            if (waiting) {
                m_refusedChunks.Add(item: index);
                continue;
            }
            try {
                m_region.MapRange(bytes: bytes, offset: offset);
            } catch (GpuMemoryRefusedException refusal) {
                refused = true;
                m_refusedChunks.Add(item: index);
                if (!refusal.Deferred) { m_grant.Selector.CountGrowthRefusal(); }
                m_backingDeferred = refusal.Deferred;
                waiting = true;
                continue;
            }
        }
        // One promise covers the whole batch. An interrupted placement keeps
        // the successful prefix and releases the rest of that promise.
        if (backing != 0) { m_grant.Grown(oldBytes: 0L, newBytes: (long)m_region.DestinationBytes); }
        if (refused) { m_coveredVersion = -1L; }
        m_backingRefused = refused;
        return !refused;

        // The first chunk stays backed, so the buffer every set binds always holds memory.
        bool Covered(int index) => ((index == 0) || (m_arena.ChunkCount(chunk: index) > 0));
    }
    // The region changed size. The device bytes it gave up (a replaced buffer, or a mapped region's chunks past its new
    // size) wait behind every submission that may read them and leave the grant's reservation when they are released.
    // A replaced buffer is carried by the next recorded copy and every residency binds the new one (RefreshPages); a
    // mapped region keeps its buffer, its bindings and its words. Invariant: a replaced buffer is released only after
    // every submission recorded with a set that names it, enforced here, the one place a replacement is held: it stays
    // pending while a residency's sets may still name it (SdfWorldTables.NamesReplacedStoreBuffer), and the checkpoint
    // its release waits on is queued only once none does, behind everything those sets were recorded into.
    private void Replaced(IDisposable replaced, ulong newBytes) {
        FollowCarry();
        var released = ((replaced is GpuMappedRelease release) ? ((long)release.Bytes) : (m_region.Mapped ? 0L : m_grant.Capacity));

        m_retired.Hold(item: new ReplacedRegion(bytes: released, grant: m_grant, replaced: replaced), pendingUse: () => (m_region.OwesCarry || (m_unsubmitted > 0) || ClientsNameReplacedBuffer()));
        m_grant.Grown(newBytes: ((long)m_region.DestinationBytes), oldBytes: released);
        Volatile.Write(location: ref m_bytes, value: ((long)newBytes));
    }
    // Whether an attached residency's sets may still name a buffer the region replaced. Under the gate.
    private bool ClientsNameReplacedBuffer() {
        foreach (var client in m_clients) {
            if (client.NamesReplacedStoreBuffer) { return true; }
        }
        return false;
    }
    // The growth is reserved before the plan that asks for it (PrepareLimit), so the ledger admits the new backing
    // against the grant. A growth refused all the same (the pool had no room for it, or the device said no) leaves the
    // region as it is: the placements past what it holds are taken back and refused (SdfMeshRegionArena.Clip), their
    // draws wait, and nothing throws.
    private void EnsureCapacity(ulong bytes, SdfWorldTables? planner) {
        var current = ((ulong)m_region.ByteCount);

        if (bytes <= current) {
            m_grant.Kept();

            return;
        }

        var grown = GrownBytes(mappedChunkBytes: m_region.MappedChunkBytes, mostBytes: Math.Max(val1: bytes, val2: ((ulong)(m_arena.LimitWords * sizeof(uint)))), needBytes: bytes);
        if (m_region.Mapped) {
            m_region.ExtendMappedAddress((long)grown);
            m_coveredVersion = -1L;
            Volatile.Write(ref m_bytes, (long)grown);
            return;
        }
        IDisposable replaced;

        try {
            // The plan runs on the frame thread, which never makes a block: one the pool lacks is made on the
            // provisioning thread, and the growth waits for it (HoldGrowth).
            BeforeReplacement();
            using (GpuMemoryProvisioning.Defer()) { replaced = m_region.Grow(byteCount: ((long)grown)); }
        } catch (GpuMemoryRefusedException refusal) {
            m_carried.Clear();
            m_grant.Kept(refused: !refusal.Deferred);
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Clips);
            m_arena.Clip(limitBytes: current);
            ForgetArenaMeshes(except: null);
            HoldGrowth(deferred: refusal.Deferred);

            return;
        }

        Replaced(newBytes: grown, replaced: replaced);
    }
}
