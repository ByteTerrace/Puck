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
    private ulong m_mapped;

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
            return revoked is null ? GpuMappedRelease.None : new GpuMappedRelease(released, () => Release(revoked));
        }
    }

    // A remap already took the old pages out. Unbinding that chunk would remove its new backing.
    private void Release(List<(int Chunk, TPlacement Backing)> revoked) {
        lock (m_gate) {
            var unbound = BufferHandle == 0 ? null : revoked.FindAll(run => m_chunks[run.Chunk] is null);
            m_mappings.Enqueue(BufferHandle, unbound is { Count: > 0 } ? Prepare(unbound, unbind: true) : null, release: () => {
                foreach (var (_, placement) in revoked) { Return(placement); }
            });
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
                Destroy(buffer);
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
