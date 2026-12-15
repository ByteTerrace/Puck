using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

// The first vertex at each position in vertex order, in an open-addressed table over native storage (linear probing,
// kept at most half full, doubled by a rehash) so a weld never reaches the collector. Two positions are one place when
// every component is equal as float.Equals reads it (zeros of either sign, NaNs of any payload), and the hash agrees.
// Only the vertex index lives here. Each call borrows the current position span, which may grow or
// move between calls. Published vertices must keep their positions until the last lookup.
internal sealed class SdfMeshWeld : IDisposable {
    private const int Empty = -1;

    private readonly IAllocationObserver? m_observer;
    private readonly IAllocator? m_allocator;
    private OwnedBuffer<int> m_entries;
    private int m_count;
    private int m_mask;

    public SdfMeshWeld(int capacity, IAllocator? allocator = null, IAllocationObserver? owner = null) {
        m_allocator = allocator;
        m_observer = owner;
        m_entries = Table(slots: ArrayCapacity.TableSlots(count: capacity));
        m_mask = (m_entries.Length - 1);
    }

    public int Site(ReadOnlySpan<Vector3> positions, int vertex) {
        if (2 * (m_count + 1) > m_mask + 1) { Grow(positions); }

        var entries = m_entries.GetSpan();
        ref var found = ref entries[Find(positions, positions[vertex], entries)];
        if (found != Empty) { return found; }
        found = vertex;
        m_count++;
        return vertex;
    }

    public bool TryFind(ReadOnlySpan<Vector3> positions, Vector3 position, out int vertex) {
        var entries = m_entries.GetSpan();
        vertex = entries[Find(positions, position, entries)];
        return vertex != Empty;
    }

    private int Find(ReadOnlySpan<Vector3> positions, Vector3 position, ReadOnlySpan<int> entries) {
        for (var slot = Home(position); ; slot = (slot + 1) & m_mask) {
            var entry = entries[slot];
            if (entry == Empty || Same(positions[entry], position)) { return slot; }
        }
    }

    public void Dispose() => m_entries.Dispose();

    public static int[] Sites(ReadOnlySpan<Vector3> positions) {
        using var weld = new SdfMeshWeld(positions.Length);
        var sites = new int[positions.Length];

        for (var vertex = 0; vertex < sites.Length; vertex++) { sites[vertex] = weld.Site(positions, vertex); }

        return sites;
    }

    private static bool Same(Vector3 a, Vector3 b) => (a.X.Equals(obj: b.X) && a.Y.Equals(obj: b.Y) && a.Z.Equals(obj: b.Z));
    // A component's bits with every equal value on one pattern: negative zero as zero, every NaN as one.
    private static uint Bits(float value) => (float.IsNaN(value) ? 0x7FC00000u : BitConverter.SingleToUInt32Bits(value: (value + 0f)));
    private int Home(Vector3 position) =>
        (int)(InvertibleBitMix.Mix64(value: (InvertibleBitMix.Mix64(value: ((((ulong)Bits(value: position.X)) << 32) | Bits(value: position.Y))) ^ Bits(value: position.Z))) & ((ulong)m_mask));
    private OwnedBuffer<int> Table(int slots) {
        var table = OwnedBuffer<int>.OfLength(allocator: m_allocator, clear: false, length: slots, observer: m_observer);

        table.GetSpan().Fill(Empty);

        return table;
    }
    private void Grow(ReadOnlySpan<Vector3> positions) {
        var held = m_entries;
        var slots = checked(2 * (m_mask + 1));

        m_entries = Table(slots: slots);
        m_mask = (slots - 1);
        m_count = 0;
        try {
            foreach (var entry in held.GetSpan()) {
                if (entry != Empty) { _ = Site(positions, entry); }
            }
        } finally {
            held.Dispose();
        }
    }
}
