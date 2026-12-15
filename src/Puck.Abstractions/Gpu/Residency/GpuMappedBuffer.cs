using System.Diagnostics;
using Puck.Maths;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// A reserved buffer whose placement and page leases move together. The caller holds the device while placing chunks.
/// A mapping is published before a recorder can take a lease. Revocation ends leases at once, but the release waits
/// for readers and then for the queue operation that removed the old binding.
/// </summary>
/// <typeparam name="TPlacement">One chunk's allocation in a device block.</typeparam>
/// <typeparam name="TBinding">A native binding prepared on the placing thread.</typeparam>
public abstract class GpuMappedBuffer<TPlacement, TBinding> : IGpuMappedBuffer where TPlacement : struct {
    private static readonly string[] MapSteps = ["place", "prepare"];
    private readonly Lock m_gate = new();
    private readonly TPlacement?[] m_chunks;
    private readonly GpuBufferMappings<TBinding> m_mappings;
    /// <summary>The address-space workspace follows the native buffer through
    /// deferred release, including a failed generation's teardown.</summary>
    protected IDisposable? AddressWorkspace { get; init; }
    private ulong m_mapped;
    private readonly List<GpuPageMove<TPlacement>> m_moves = [];
    private TPlacement? m_retiring;
    private GpuPageWorkspace? m_copy;
    private int m_releases;

    /// <summary>Owns a native buffer with no chunks bound.</summary>
    /// <param name="buffer">The nonzero handle.</param>
    /// <param name="sizeBytes">The logical length in bytes.</param>
    /// <param name="chunkBytes">Bytes per page.</param>
    /// <param name="mappings">The device generation's queue of prepared bindings.</param>
    protected GpuMappedBuffer(nint buffer, ulong sizeBytes, int chunkBytes, GpuBufferMappings<TBinding> mappings) {
        ArgumentOutOfRangeException.ThrowIfZero(buffer);
        BufferHandle = buffer;
        SizeBytes = sizeBytes;
        ChunkBytes = checked((ulong)chunkBytes);
        Pages = new GpuBufferPages(bytes: checked((long)sizeBytes), pageBytes: chunkBytes, writable: false);
        m_chunks = new TPlacement?[checked((int)sizeBytes.CeilingDivide(divisor: ChunkBytes))];
        m_mappings = mappings;
    }

    /// <inheritdoc/>
    public nint BufferHandle { get; private set; }
    /// <inheritdoc/>
    public ulong SizeBytes { get; }
    /// <inheritdoc/>
    public ulong ChunkBytes { get; }
    /// <inheritdoc/>
    public GpuBufferPages Pages { get; }
    /// <inheritdoc/>
    public ulong MappedBytes => m_mapped;
    /// <inheritdoc/>
    public abstract ulong SpareBytes { get; }
    /// <inheritdoc/>
    public abstract void EnsureRoom(ulong bytes);
    /// <inheritdoc/>
    public abstract void Map(ulong offset, ulong bytes);

    /// <summary>Places and publishes all missing chunks while the caller holds the original device.</summary>
    /// <param name="offset">First byte.</param>
    /// <param name="bytes">Range length in bytes.</param>
    protected void MapHeld(ulong offset, ulong bytes) {
        lock (m_gate) {
            CheckRange(offset, bytes);
            if (bytes == 0) { return; }
            var (first, last) = GpuMappedChunks.Touched(offset: offset, bytes: bytes, chunkBytes: ChunkBytes);
            var wanted = 0UL;
            var missing = 0;
            for (var chunk = first; chunk <= last; chunk++) {
                if (m_chunks[chunk] is null) { wanted += BytesOf(chunk); missing++; }
            }
            if (wanted == 0) { return; }
            Span<long> marks = stackalloc long[3];
            marks[0] = Stopwatch.GetTimestamp();
            EnsureRoom(wanted);
            var taken = new List<(int Chunk, TPlacement Backing)>(missing);
            try {
                for (var chunk = first; chunk <= last; chunk++) {
                    if (m_chunks[chunk] is null) { taken.Add((chunk, Place(BytesOf(chunk)))); }
                }
                marks[1] = Stopwatch.GetTimestamp();
                m_mappings.Enqueue(BufferHandle, Prepare(taken, unbind: false));
            } catch {
                foreach (var (_, placement) in taken) { Return(placement); }
                throw;
            }
            foreach (var (chunk, placement) in taken) {
                m_chunks[chunk] = placement;
                Pages.SetWritable(firstPage: chunk, count: 1, writable: true);
            }
            m_mapped += wanted;
            marks[2] = Stopwatch.GetTimestamp();
            LongSteps.Note(marks, MapSteps, "Puck.Gpu", "[gpu.mapped] long map", "chunks", taken.Count);
        }
    }

    /// <inheritdoc/>
    public GpuMappedRelease Unmap(ulong offset, ulong bytes) {
        lock (m_gate) {
            CheckRange(offset, bytes);
            var (first, stop) = GpuMappedChunks.Inside(sizeBytes: SizeBytes, chunkCount: m_chunks.Length, offset: offset, bytes: bytes, chunkBytes: ChunkBytes);
            List<(int Chunk, TPlacement Backing)>? revoked = null;
            var released = 0UL;
            for (var chunk = first; chunk < stop; chunk++) {
                if (m_chunks[chunk] is not { } placement) { continue; }
                (revoked ??= []).Add((chunk, placement));
                Pages.SetWritable(firstPage: chunk, count: 1, writable: false);
                m_chunks[chunk] = null;
                released += BytesOf(chunk);
            }
            m_mapped -= released;
            if (revoked is not null) { Interlocked.Increment(ref m_releases); }
            return revoked is null ? GpuMappedRelease.None : new GpuMappedRelease(released, () => Release(revoked));
        }
    }

    // A remap already took the old pages out. Unbinding that chunk would remove its new backing.
    private void Release(List<(int Chunk, TPlacement Backing)> revoked) {
        lock (m_gate) {
            var unbound = BufferHandle == 0 ? null : revoked.FindAll(run => m_chunks[run.Chunk] is null);
            m_mappings.Enqueue(BufferHandle, unbound is { Count: > 0 } ? Prepare(unbound, unbind: true) : null, release: () => {
                foreach (var (_, placement) in revoked) { Return(placement); }
                Interlocked.Decrement(ref m_releases);
            }, firstAccess: GpuStage.None);
        }
    }

    /// <summary>Reserves enough existing holes to empty a complete physical block.</summary>
    protected virtual GpuPagePacking ReserveHoles(ReadOnlySpan<TPlacement?> pages, List<GpuPageMove<TPlacement>> moves) =>
        GpuPagePacking.LiveTails;

    /// <summary>Transfers placement attribution once a rebind is queued. The
    /// old ticket is returned only after the copy-back checkpoint completes.</summary>
    protected virtual (TPlacement Retiring, TPlacement Active) Transfer(TPlacement old, TPlacement destination) => (old, destination);

    /// <inheritdoc/>
    public virtual GpuPagePacking Compact(GpuPageWorkspace? workspace) {
        lock (m_gate) {
            ObjectDisposedException.ThrowIf(BufferHandle == 0, this);
            if (m_retiring is { } old) {
                if (!m_copy!.Ready) { return GpuPagePacking.Waiting; }
                Return(old);
                m_retiring = null;
                m_copy = null;
            }
            if (workspace is null || workspace.Bytes < ChunkBytes) { return GpuPagePacking.NoWorkspace; }
            if (!workspace.Ready) { return GpuPagePacking.Waiting; }
            // Deal with any bindings, retired pages and deferred readers ahead of
            // the first copy before deciding which block is worth evacuating.
            if (Volatile.Read(ref m_releases) != 0) {
                if (m_mappings.Pending) { workspace.Seal(); }
                else { m_mappings.PollRetired(); }
                if (Volatile.Read(ref m_releases) != 0) { return GpuPagePacking.Waiting; }
            }
            if (m_moves.Count == 0) {
                var result = ReserveHoles(m_chunks, m_moves);
                if (result != GpuPagePacking.Reserved) { return result; }
            }
            while (m_moves.Count > 0) {
                var move = m_moves[^1];
                if (m_chunks[move.Index] is not { } page || !EqualityComparer<TPlacement>.Default.Equals(move.Source, page)) {
                    Return(move.Destination);
                    m_moves.RemoveAt(m_moves.Count - 1);
                    continue;
                }
                var bindings = Prepare([(move.Index, move.Destination)], unbind: false);
                try {
                    workspace.Move(BufferHandle, (ulong)move.Index * ChunkBytes, BytesOf(move.Index), () => {
                        m_mappings.Enqueue(BufferHandle, bindings, firstAccess: GpuStage.Transfer);
                        m_mappings.Issue();
                    });
                    var (retiring, active) = Transfer(page, move.Destination);
                    m_retiring = retiring;
                    m_copy = workspace;
                    m_chunks[move.Index] = active;
                    m_moves.RemoveAt(m_moves.Count - 1);
                    // The entire page was copied. The address, lease revision and
                    // published content all survive the physical move.
                    return GpuPagePacking.Submitted;
                } catch (Exception error) {
                    // Never release an ambiguous binding via a later checkpoint.
                    // A failed generation can relinquish both placements only at teardown.
                    m_mappings.Fail();
                    if (error is DeviceLostException) { throw; }
                    throw new DeviceLostException("A sparse page transfer could not certify its copy-back.", innerException: error);
                }
            }
            return GpuPagePacking.Packed;
        }
    }

    /// <summary>Gets whether a teardown kept the device with queue work still outstanding. In that case
    /// the mappings and the physical pages must remain in place.</summary>
    protected virtual bool KeepMappings => false;

    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (BufferHandle == 0 || KeepMappings) { return; }
            var buffer = BufferHandle;
            BufferHandle = 0;
            m_mapped = 0;
            Pages.Revoke();
            m_mappings.Enqueue(buffer, null, release: () => {
                try { Destroy(buffer); }
                finally { AddressWorkspace?.Dispose(); }
                foreach (var move in m_moves) { Return(move.Destination); }
                if (m_retiring is { } old) { Return(old); }
                foreach (var chunk in m_chunks) {
                    if (chunk is { } placement) { Return(placement); }
                }
            });
        }
        GC.SuppressFinalize(this);
    }

    private void CheckRange(ulong offset, ulong bytes) {
        ObjectDisposedException.ThrowIf(BufferHandle == 0, this);
        GpuMappedChunks.RequireRange(SizeBytes, offset, bytes);
    }

    /// <summary>Returns the physical bytes in a chunk, including any final page padding.</summary>
    protected virtual ulong BytesOf(int chunk) => ChunkBytes;
    /// <summary>Takes a run of the given byte length from the arena.</summary>
    protected abstract TPlacement Place(ulong bytes);
    /// <summary>Returns a run no queue operation can still name.</summary>
    protected abstract void Return(TPlacement placement);
    /// <summary>Prepares the native bindings for the listed chunks. An unbind leaves them without backing.</summary>
    protected abstract TBinding[] Prepare(List<(int Chunk, TPlacement Backing)> runs, bool unbind);
    /// <summary>Destroys the native reservation once its last binding has completed.</summary>
    protected abstract void Destroy(nint buffer);
}
